#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <wrl/client.h>

#define XR_USE_PLATFORM_WIN32
#define XR_USE_GRAPHICS_API_D3D11
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>
#include "Shared.h"

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <vector>

using Microsoft::WRL::ComPtr;

namespace {

constexpr auto stereo = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
constexpr int eyeCount = 2;
using Clock = std::chrono::steady_clock;

using transport::FrameData;
struct Swapchain {
    XrSwapchain handle{};
    uint32_t width{}, height{};
    DXGI_FORMAT format{};
    std::vector<XrSwapchainImageD3D11KHR> images;

    void Reset() {
        if (handle) xrDestroySwapchain(handle);
        handle = XR_NULL_HANDLE;
        images.clear();
    }
};

enum class Layer { Empty, Stereo, Screen };

struct PendingFrame {
    XrFrameState state{XR_TYPE_FRAME_STATE};
    XrView views[eyeCount]{{XR_TYPE_VIEW}, {XR_TYPE_VIEW}};
    int32_t token{};
    int32_t unityFrame{};
    Layer layer{};
    Clock::time_point waitCompleted{};
    double waitMs{};
    XrPosef quadPose{};
    bool canRender{}, begun{};
    ComPtr<ID3D11Texture2D> source[eyeCount];
};

class Runtime {
public:
    bool Open(ID3D11Device* device, const wchar_t* logPath, uint32_t scale);
    int Wait(FrameData& frame);
    void Begin(int32_t token);
    void Queue(int32_t token, int32_t firstFrame, int32_t secondFrame,
               ID3D11Texture2D* left, ID3D11Texture2D* right, const XrPosef* pose);
    void Render(int32_t token);
    void Stop();

private:
    bool OpenSession(ID3D11Device* device, uint32_t scale);
    bool Poll();
    bool BeginFrame();
    void Reset();
    bool Check(XrResult result, const char* operation);
    bool Prepare(const D3D11_TEXTURE2D_DESC& d, Swapchain& chain);
    bool Copy(ID3D11Texture2D* source, Swapchain& chain);
    void SetQuad(XrCompositionLayerQuad& quad, const Swapchain& chain,
                 const XrPosef& pose, float height);


    std::ofstream log_;
    XrInstance instance_{};
    XrSystemId system_{};
    XrSession session_{};
    XrSpace localSpace_{};
    ComPtr<ID3D11Device> device_;
    ComPtr<ID3D11DeviceContext> context_;
    std::vector<int64_t> formats_;
    Swapchain eyes_[eyeCount], screen_;
    PendingFrame pending_;
    int32_t token_{}, lastUnityFrame_{-1};
    uint32_t width_{}, height_{};
    uint64_t stereoFrames_{}, screenFrames_{};
    unsigned measuredPairs_{};
    Clock::time_point measurementStart_{};
    double waitMs_{}, recordMs_{}, submitMs_{};
    bool running_{}, terminal_{}, imageCopyFailed_{};
};

bool Runtime::Check(XrResult result, const char* operation) {
    if (XR_SUCCEEDED(result)) return true;
    log_ << operation << " failed with XrResult " << result << std::endl;
    if (result == XR_ERROR_SESSION_LOST || result == XR_ERROR_INSTANCE_LOST)
        terminal_ = true;
    return false;
}

bool Runtime::Open(ID3D11Device* device, const wchar_t* logPath, uint32_t scale) {
    if (session_) return true;
    if (!log_.is_open()) log_.open(std::filesystem::path(logPath), std::ios::trunc);
    terminal_ = false;
    if (OpenSession(device, scale)) return true;
    Reset();
    return false;
}

bool Runtime::OpenSession(ID3D11Device* device, uint32_t scale) {
    device_ = device;
    if (!device_) return false;
    device_->GetImmediateContext(&context_);

    // Keep the game device, matching the adapter requirements of the XR runtime.
    const char* extensions[] = {XR_KHR_D3D11_ENABLE_EXTENSION_NAME};
    XrInstanceCreateInfo create{XR_TYPE_INSTANCE_CREATE_INFO};
    strcpy_s(create.applicationInfo.applicationName, "Obra Dinn VR");
    strcpy_s(create.applicationInfo.engineName, "Unity");
    create.applicationInfo.applicationVersion = 1;
    create.applicationInfo.apiVersion = XR_MAKE_VERSION(1, 0, 0);
    create.enabledExtensionCount = 1;
    create.enabledExtensionNames = extensions;
    if (!Check(xrCreateInstance(&create, &instance_), "xrCreateInstance")) return false;

    XrInstanceProperties properties{XR_TYPE_INSTANCE_PROPERTIES};
    if (Check(xrGetInstanceProperties(instance_, &properties), "xrGetInstanceProperties"))
        log_ << "OpenXR runtime " << properties.runtimeName << std::endl;
    XrSystemGetInfo systemInfo{XR_TYPE_SYSTEM_GET_INFO};
    systemInfo.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
    if (!Check(xrGetSystem(instance_, &systemInfo, &system_), "xrGetSystem")) return false;
    log_ << "64-bit host, headset present" << std::endl;

    PFN_xrVoidFunction address{};
    if (!Check(xrGetInstanceProcAddr(instance_, "xrGetD3D11GraphicsRequirementsKHR", &address),
               "xrGetInstanceProcAddr") || !address) return false;
    auto getRequirements = reinterpret_cast<PFN_xrGetD3D11GraphicsRequirementsKHR>(address);
    XrGraphicsRequirementsD3D11KHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_D3D11_KHR};
    if (!Check(getRequirements(instance_, system_, &requirements), "D3D11 graphics requirements")) return false;

    ComPtr<IDXGIDevice> dxgi;
    ComPtr<IDXGIAdapter> adapter;
    DXGI_ADAPTER_DESC description{};
    if (FAILED(device_.As(&dxgi)) || FAILED(dxgi->GetAdapter(&adapter)) ||
        FAILED(adapter->GetDesc(&description)) ||
        std::memcmp(&description.AdapterLuid, &requirements.adapterLuid, sizeof(LUID)) ||
        device_->GetFeatureLevel() < requirements.minFeatureLevel) {
        log_ << "Game device does not meet OpenXR D3D11 adapter requirements" << std::endl;
        return false;
    }

    XrGraphicsBindingD3D11KHR binding{XR_TYPE_GRAPHICS_BINDING_D3D11_KHR};
    binding.device = device_.Get();
    XrSessionCreateInfo sessionInfo{XR_TYPE_SESSION_CREATE_INFO};
    sessionInfo.next = &binding;
    sessionInfo.systemId = system_;
    log_ << "Creating D3D11 session" << std::endl;
    if (!Check(xrCreateSession(instance_, &sessionInfo, &session_), "xrCreateSession")) return false;

    XrReferenceSpaceCreateInfo reference{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
    reference.poseInReferenceSpace.orientation.w = 1.f;
    reference.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    if (!Check(xrCreateReferenceSpace(session_, &reference, &localSpace_), "local reference space")) return false;

    XrViewConfigurationView sizes[eyeCount]{{XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
    uint32_t count{};
    if (!Check(xrEnumerateViewConfigurationViews(instance_, system_, stereo, eyeCount, &count, sizes),
               "xrEnumerateViewConfigurationViews") || count != eyeCount) return false;
    const auto factor = std::clamp(scale, 25u, 150u);
    width_ = std::min(std::min(sizes[0].maxImageRectWidth, sizes[1].maxImageRectWidth),
                      std::max(sizes[0].recommendedImageRectWidth, sizes[1].recommendedImageRectWidth) * factor / 100);
    height_ = std::min(std::min(sizes[0].maxImageRectHeight, sizes[1].maxImageRectHeight),
                       std::max(sizes[0].recommendedImageRectHeight, sizes[1].recommendedImageRectHeight) * factor / 100);
    if (!width_ || !height_) return false;
    log_ << "Runtime recommended " << sizes[0].recommendedImageRectWidth << "x"
         << sizes[0].recommendedImageRectHeight << " / " << sizes[1].recommendedImageRectWidth
         << "x" << sizes[1].recommendedImageRectHeight << std::endl;
    log_ << "Eye targets " << width_ << 'x' << height_ << " at " << factor << "%" << std::endl;

    if (!Check(xrEnumerateSwapchainFormats(session_, 0, &count, nullptr), "swapchain format count")) return false;
    formats_.resize(count);
    if (!Check(xrEnumerateSwapchainFormats(session_, count, &count, formats_.data()), "swapchain formats")) return false;
    // Allocate before the first scene so the first tracked frame doesn't pay the cost.
    D3D11_TEXTURE2D_DESC d{};
    d.Width=width_;
    d.Height=height_;
    d.SampleDesc.Count=1;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    return Prepare(d,eyes_[0]) && Prepare(d,eyes_[1]);
}

bool Runtime::Poll() {
    XrEventDataBuffer event{XR_TYPE_EVENT_DATA_BUFFER};
    XrResult result;
    while ((result = xrPollEvent(instance_, &event)) == XR_SUCCESS) {
        if (event.type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED) {
            auto& changed = reinterpret_cast<const XrEventDataSessionStateChanged&>(event);
            if (changed.session == session_) {
                log_ << "OpenXR session state " << changed.state << std::endl;
                switch (changed.state) {
                case XR_SESSION_STATE_READY: {
                    XrSessionBeginInfo begin{XR_TYPE_SESSION_BEGIN_INFO};
                    begin.primaryViewConfigurationType = stereo;
                    running_ = Check(xrBeginSession(session_, &begin), "xrBeginSession");
                    break;
                }
                case XR_SESSION_STATE_STOPPING:
                    running_ = false;
                    Check(xrEndSession(session_), "xrEndSession");
                    break;
                case XR_SESSION_STATE_EXITING:
                case XR_SESSION_STATE_LOSS_PENDING:
                    terminal_ = true;
                    break;
                default: break;
                }
            }
        } else if (event.type == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) {
            terminal_ = true;
        }
        event = {XR_TYPE_EVENT_DATA_BUFFER};
    }
    return Check(result, "xrPollEvent") && !terminal_;
}

int Runtime::Wait(FrameData& frame) {
    if (!session_ || pending_.token) return 0;
    if (imageCopyFailed_ || terminal_ || !Poll()) {
        const int status = imageCopyFailed_ ? -2 : -1;
        Reset();
        return status;
    }
    if (!running_) return 0;

    XrFrameWaitInfo wait{XR_TYPE_FRAME_WAIT_INFO};
    const auto waitStarted = Clock::now();
    if (!Check(xrWaitFrame(session_, &wait, &pending_.state), "xrWaitFrame")) return 0;
    pending_.waitCompleted = Clock::now();
    pending_.waitMs = std::chrono::duration<double, std::milli>(pending_.waitCompleted - waitStarted).count();
    token_ = token_ == INT32_MAX ? 1 : token_ + 1;
    pending_.token = token_;
    frame = {token_, 0, static_cast<int32_t>(width_), static_cast<int32_t>(height_), {}};
    if (!pending_.state.shouldRender) return 1;

    XrViewLocateInfo locate{XR_TYPE_VIEW_LOCATE_INFO};
    locate.viewConfigurationType = stereo;
    locate.displayTime = pending_.state.predictedDisplayTime;
    locate.space = localSpace_;
    XrViewState state{XR_TYPE_VIEW_STATE};
    uint32_t count{};
    const auto valid = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    if (Check(xrLocateViews(session_, &locate, &state, eyeCount, &count, pending_.views), "xrLocateViews") &&
        count == eyeCount && (state.viewStateFlags & valid) == valid) {
        pending_.canRender = true;
        frame.canRender = 1;
        for (int eye = 0; eye < eyeCount; ++eye) {
            const auto& view = pending_.views[eye];
            frame.eyes[eye] = {view.pose.position, view.pose.orientation, view.fov};
        }
    }
    return 1;
}

bool Runtime::BeginFrame() {
    if (pending_.begun) return true;
    XrFrameBeginInfo begin{XR_TYPE_FRAME_BEGIN_INFO};
    if (Check(xrBeginFrame(session_, &begin), "xrBeginFrame")) {
        pending_.begun = true;
        return true;
    }
    pending_ = {};
    terminal_ = true;
    return false;
}

void Runtime::Begin(int32_t token) {
    if (token > 0 && token == pending_.token) BeginFrame();
}

void Runtime::Queue(int32_t token, int32_t firstFrame, int32_t secondFrame,
                    ID3D11Texture2D* left, ID3D11Texture2D* right, const XrPosef* pose) {
    if (pending_.token != token || !pending_.canRender || !left || !pose ||
        (right && (firstFrame != secondFrame || firstFrame == lastUnityFrame_ || left == right))) return;
    pending_.source[0]=left;
    pending_.source[1]=right;
    pending_.unityFrame = firstFrame;
    pending_.layer = right ? Layer::Stereo : Layer::Screen;
    pending_.quadPose = *pose;
}

bool Runtime::Prepare(const D3D11_TEXTURE2D_DESC& d, Swapchain& chain) {
    DXGI_FORMAT format = DXGI_FORMAT_UNKNOWN;
    switch (d.Format) {
    case DXGI_FORMAT_R8G8B8A8_TYPELESS:
    case DXGI_FORMAT_R8G8B8A8_UNORM:
    case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB: format = DXGI_FORMAT_R8G8B8A8_UNORM_SRGB; break;
    case DXGI_FORMAT_B8G8R8A8_TYPELESS:
    case DXGI_FORMAT_B8G8R8A8_UNORM:
    case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB: format = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB; break;
    default: break;
    }
    if (!format || d.SampleDesc.Count != 1 ||
        std::find(formats_.begin(), formats_.end(), format) == formats_.end()) {
        log_ << "Unsupported source texture format " << d.Format << std::endl;
        return false;
    }

    if (chain.handle && (chain.width != d.Width || chain.height != d.Height || chain.format != format))
        chain.Reset();
    if (!chain.handle) {
        XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO};
        info.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT;
        info.format = format;
        info.sampleCount = info.faceCount = info.arraySize = info.mipCount = 1;
        chain.width = info.width = d.Width;
        chain.height = info.height = d.Height;
        chain.format = format;
        if (!Check(xrCreateSwapchain(session_, &info, &chain.handle), "xrCreateSwapchain")) return false;
        uint32_t count{};
        if (Check(xrEnumerateSwapchainImages(chain.handle, 0, &count, nullptr), "swapchain image count")) {
            chain.images.resize(count, {XR_TYPE_SWAPCHAIN_IMAGE_D3D11_KHR});
            if (!Check(xrEnumerateSwapchainImages(chain.handle, count, &count,
                            reinterpret_cast<XrSwapchainImageBaseHeader*>(chain.images.data())),
                       "swapchain images")) chain.images.clear();
        }
        if (chain.images.empty()) return false;
        log_ << "Swapchain " << d.Width << 'x' << d.Height << " source=" << d.Format
             << " XR=" << format << std::endl;
    }

    return true;
}

bool Runtime::Copy(ID3D11Texture2D* source, Swapchain& chain) {
    D3D11_TEXTURE2D_DESC d{};
    source->GetDesc(&d);
    if (!Prepare(d,chain)) return false;
    XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
    uint32_t index{};
    if (!Check(xrAcquireSwapchainImage(chain.handle, &acquire, &index), "xrAcquireSwapchainImage")) return false;
    XrSwapchainImageWaitInfo wait{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
    wait.timeout = XR_INFINITE_DURATION;
    if (xrWaitSwapchainImage(chain.handle, &wait) != XR_SUCCESS) {
        log_ << "xrWaitSwapchainImage failed" << std::endl;
        return false;
    }
    // The D3D11 resource belongs to Unity. Hold its key for just the copy, never an XR wait.
    ComPtr<IDXGIKeyedMutex> key;
    bool valid = index < chain.images.size() && SUCCEEDED(source->QueryInterface(IID_PPV_ARGS(&key))) &&
                 key->AcquireSync(1,250)==S_OK;
    if (valid) {
        context_->CopySubresourceRegion(chain.images[index].texture,0,0,0,0,source,0,nullptr);
        valid = key->ReleaseSync(0)==S_OK;
    }
    if (!valid) log_ << "Shared surface synchronization failed" << std::endl;
    XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
    const bool released = Check(xrReleaseSwapchainImage(chain.handle, &release), "xrReleaseSwapchainImage");
    return valid && released;
}

void Runtime::SetQuad(XrCompositionLayerQuad& quad, const Swapchain& chain,
                      const XrPosef& pose, float height) {
    quad.space = localSpace_;
    quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
    quad.pose = pose;
    quad.size = {height * static_cast<float>(chain.width) / chain.height, height};
    quad.subImage = {chain.handle, {{0, 0}, {
        static_cast<int32_t>(chain.width), static_cast<int32_t>(chain.height)}}, 0};
}

void Runtime::Render(int32_t token) {
    if (token == -1) {
        Reset();
        return;
    }
    if (!token || token != pending_.token) return;
    const auto submitStarted = Clock::now();
    const bool beganBeforeSubmit = pending_.begun;
    if (!BeginFrame()) return;

    XrCompositionLayerProjectionView views[eyeCount]{
        {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}, {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}};
    XrCompositionLayerProjection projection{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    XrCompositionLayerQuad quad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader* layers[2]{};
    uint32_t layerCount{};
    Layer submitted = Layer::Empty;
    if (pending_.layer == Layer::Stereo &&
        Copy(pending_.source[0].Get(), eyes_[0]) && Copy(pending_.source[1].Get(), eyes_[1])) {
        for (int eye = 0; eye < eyeCount; ++eye) {
            const auto& view = pending_.views[eye];
            views[eye].pose = view.pose;
            views[eye].fov = view.fov;
            views[eye].subImage = {eyes_[eye].handle, {{0, 0}, {
                static_cast<int32_t>(eyes_[eye].width), static_cast<int32_t>(eyes_[eye].height)}}, 0};
        }
        projection.space = localSpace_;
        projection.viewCount = eyeCount;
        projection.views = views;
        layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&projection);
        submitted = Layer::Stereo;
    } else if (pending_.layer == Layer::Screen && Copy(pending_.source[0].Get(), screen_)) {
        SetQuad(quad, screen_, pending_.quadPose, 0.95f);
        layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&quad);
        submitted = Layer::Screen;
    } else if (pending_.layer != Layer::Empty) {
        imageCopyFailed_ = true;
    }

    XrFrameEndInfo end{XR_TYPE_FRAME_END_INFO};
    end.displayTime = pending_.state.predictedDisplayTime;
    end.environmentBlendMode = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    end.layerCount = layerCount;
    end.layers = layers;
    const auto result = xrEndFrame(session_, &end);
    if (Check(result, "xrEndFrame")) {
        if (submitted == Layer::Stereo) {
            const auto finished = Clock::now();
            lastUnityFrame_ = pending_.unityFrame;
            ++stereoFrames_;
            if (measuredPairs_++ == 0) measurementStart_ = finished;
            waitMs_ += pending_.waitMs;
            recordMs_ += std::chrono::duration<double, std::milli>(submitStarted - pending_.waitCompleted).count();
            submitMs_ += std::chrono::duration<double, std::milli>(finished - submitStarted).count();
            if (stereoFrames_ == 1)
                log_ << "xrBeginFrame timing " << (beganBeforeSubmit ? "before eye rendering" : "at submission") << std::endl;
            if (stereoFrames_ == 1 || stereoFrames_ % 300 == 0) {
                const auto& l = pending_.views[0].pose.position;
                const auto& r = pending_.views[1].pose.position;
                const auto dx = r.x - l.x, dy = r.y - l.y, dz = r.z - l.z;
                log_ << "Stereo pairs=" << stereoFrames_ << " xr=" << token << " unity=" << lastUnityFrame_
                     << " IPD=" << std::sqrt(dx * dx + dy * dy + dz * dz) << "m"
                     << " fresh L+R" << std::endl;
            }
            if (measuredPairs_ == 300) {
                const double seconds = std::chrono::duration<double>(finished - measurementStart_).count();
                log_ << "Stereo frame timing (wall ms): XR wait=" << waitMs_ / measuredPairs_
                     << " wait return to submission=" << recordMs_ / measuredPairs_
                     << " submission=" << submitMs_ / measuredPairs_
                     << " new pairs/sec=" << (measuredPairs_ - 1) / seconds << std::endl;
                measuredPairs_ = 0;
                waitMs_ = recordMs_ = submitMs_ = 0;
            }
        } else {
            measuredPairs_ = 0;
            waitMs_ = recordMs_ = submitMs_ = 0;
            if (submitted == Layer::Screen && ++screenFrames_ == 1)
                log_ << "First virtual screen submitted at Unity frame " << pending_.unityFrame << std::endl;
        }
    }
    pending_ = {};
}

void Runtime::Reset() {
    pending_ = {};
    measuredPairs_ = 0;
    waitMs_ = recordMs_ = submitMs_ = 0;
    for (auto& eye : eyes_) eye.Reset();
    screen_.Reset();
    lastUnityFrame_ = -1;
    stereoFrames_ = screenFrames_ = 0;
    if (localSpace_) xrDestroySpace(localSpace_);
    if (session_) xrDestroySession(session_);
    if (instance_) xrDestroyInstance(instance_);
    localSpace_ = XR_NULL_HANDLE;
    session_ = XR_NULL_HANDLE;
    instance_ = XR_NULL_HANDLE;
    system_ = XR_NULL_SYSTEM_ID;
    context_.Reset();
    device_.Reset();
    formats_.clear();
    running_ = false;
    imageCopyFailed_ = false;
}

void Runtime::Stop() {
    if (pending_.token) Render(pending_.token);
    Reset();
}

} // namespace

namespace {
static_assert(sizeof(void*) == 8);
struct Input {
    transport::Surface surface{};
    ComPtr<ID3D11Texture2D> texture;
    bool Open(ID3D11Device* device, const transport::Surface& src) {
        if (!src.handle || !src.generation) return false;
        if (surface.generation!=src.generation || surface.handle!=src.handle) {
            texture.Reset();
            HANDLE handle=reinterpret_cast<HANDLE>(static_cast<uintptr_t>(src.handle));
            if (FAILED(device->OpenSharedResource(handle,IID_PPV_ARGS(&texture)))) return false;
            surface=src;
        }
        return true;
    }
};

int Run(transport::Link& link) {
    auto& box=*link.box;
    ComPtr<IDXGIFactory1> factory;
    ComPtr<IDXGIAdapter1> adapter;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return 11;
    for (UINT i=0;;++i) {
        adapter.Reset();
        if (FAILED(factory->EnumAdapters1(i,&adapter))) return 12;
        DXGI_ADAPTER_DESC1 d{};
        if (SUCCEEDED(adapter->GetDesc1(&d)) && !memcmp(&box.adapter,&d.AdapterLuid,sizeof(LUID))) break;
    }
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    if (FAILED(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
             nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&context))) return 13;
    Runtime xr;
    if (!xr.Open(device.Get(),L"..\\logs\\OpenXR.log",box.percent)) return 15;
    Input inputs[3];
    int status=0;
    while (link.Wait(link.request,INFINITE)==WAIT_OBJECT_0+2) {
        FrameData views{};
        int ok=xr.Wait(views);
        if (ok<0) { status=16; break; }
        if (!ok) {
            Sleep(8);
            box.offer={};
            SetEvent(link.located);
            continue;
        }
        xr.Begin(views.token);
        box.offer=views;
        SetEvent(link.located);
        // Keep exactly these XR poses until Unity returns the pair or abandons it.
        DWORD result=link.Wait(link.finished,5000);
        if (result!=WAIT_OBJECT_0+2) {
            xr.Render(views.token);
            if (result==WAIT_TIMEOUT) status=17;
            break;
        }
        const auto packet=box.reply;
        if (packet.token!=views.token || packet.count<0 || packet.count>2 ||
            (packet.count==2 && (packet.first!=packet.second || packet.surfaces[0].handle==packet.surfaces[1].handle))) {
            status=18;
            xr.Render(views.token);
            break;
        }
        ID3D11Texture2D* textures[2]{};
        for (int i=0; i<packet.count; ++i) {
            auto& in=inputs[packet.count==1 ? 2 : i];
            if (!in.Open(device.Get(),packet.surfaces[i])) { status=19; break; }
            textures[i]=in.texture.Get();
        }
        if (!status && packet.count>0 && views.canRender)
            xr.Queue(views.token,packet.first,packet.second,textures[0],textures[1],&packet.panel);
        xr.Render(views.token);
        if (status) break;
    }
    xr.Stop();
    return status;
}
}
int wmain(int argc, wchar_t** argv) {
    if (argc!=2 || std::wstring(argv[1]).find(L"Local\\DinnVR-")!=0) return 1;
    transport::Link link;
    if (!link.Attach(argv[1],false)) return 2;
    if (link.box->signature!=transport::magic || link.box->protocol!=transport::version) return 3;
    link.peer=OpenProcess(SYNCHRONIZE,FALSE,link.box->gamePid);
    if (!link.peer) return 4;
    return Run(link);
}
