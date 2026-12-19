#import <Metal/Metal.h>
#import <Foundation/Foundation.h>
#import <AppKit/AppKit.h>
#import <QuartzCore/CAMetalLayer.h>
#import <GameController/GameController.h>

#define XR_USE_GRAPHICS_API_METAL
#include <openxr/openxr.h>
#include <openxr/openxr_platform.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <mutex>
#include <string>
#include <vector>

namespace {

struct UnityInterfaceGUID {
    uint64_t m_GUIDHigh;
    uint64_t m_GUIDLow;
};

struct IUnityInterfaces {
    void* (*GetInterface)(const UnityInterfaceGUID* guid);
    void (*RegisterInterface)(const UnityInterfaceGUID* guid, void* ptr);
    void* (*GetInterfaceSplit)(uint64_t guidHigh, uint64_t guidLow);
    void (*RegisterInterfaceSplit)(uint64_t guidHigh, uint64_t guidLow, void* ptr);
};

// Unity 2017.4 IUnityGraphicsMetal interface
struct IUnityGraphicsMetal {
    NSBundle* (*MetalBundle)();
    id<MTLDevice> (*MetalDevice)();
    id<MTLCommandBuffer> (*CurrentCommandBuffer)();
    id<MTLCommandEncoder> (*CurrentCommandEncoder)();
    void (*EndCurrentCommandEncoder)();
};

constexpr UnityInterfaceGUID kUnityGraphicsMetalGUID = {
    0x992C8EAEA95811E5ULL, 0x9A62C4B5B9876117ULL
};

IUnityGraphicsMetal* g_unityMetal = nullptr;
id<MTLCommandQueue> g_unityQueue = nil;

constexpr int kAbiVersion = 4;
constexpr auto kStereo = XR_VIEW_CONFIGURATION_TYPE_PRIMARY_STEREO;
constexpr int kEyeCount = 2;
using Clock = std::chrono::steady_clock;

struct EyeData {
    XrVector3f position;
    XrQuaternionf rotation;
    XrFovf fov;
};

struct FrameData {
    int32_t token, canRender, width, height;
    EyeData eyes[2];
};

struct GamepadState {
    float lx, ly, rx, ry, lt, rt;
    uint32_t buttons;
    uint32_t connected;
};

static_assert(sizeof(EyeData) == 44 && sizeof(FrameData) == 104 && sizeof(XrPosef) == 28,
              "ABI struct layout mismatch");
static_assert(sizeof(GamepadState) == 32, "GamepadState layout mismatch");

void DisableDesktopWindowDisplaySync() {
    dispatch_async(dispatch_get_main_queue(), ^{
        @autoreleasepool {
            if (@available(macOS 11.3, *)) {
                GCController.shouldMonitorBackgroundEvents = YES;
            }
            [GCController startWirelessControllerDiscoveryWithCompletionHandler:nil];
            for (NSWindow* win in [NSApp windows]) {
                NSView* content = win.contentView;
                if ([content.layer isKindOfClass:[CAMetalLayer class]]) {
                    ((CAMetalLayer*)content.layer).displaySyncEnabled = NO;
                }
                for (NSView* sub in content.subviews) {
                    if ([sub.layer isKindOfClass:[CAMetalLayer class]]) {
                        ((CAMetalLayer*)sub.layer).displaySyncEnabled = NO;
                    }
                }
            }
        }
    });
}

struct Swapchain {
    XrSwapchain handle = XR_NULL_HANDLE;
    uint32_t width = 0, height = 0;
    MTLPixelFormat format = MTLPixelFormatInvalid;
    std::vector<XrSwapchainImageMetalKHR> images;

    void Reset() {
        if (handle != XR_NULL_HANDLE) {
            xrDestroySwapchain(handle);
        }
        handle = XR_NULL_HANDLE;
        width = height = 0;
        format = MTLPixelFormatInvalid;
        images.clear();
    }
};

enum class Layer { Empty, Stereo, Screen };

struct PendingFrame {
    XrFrameState state{XR_TYPE_FRAME_STATE};
    XrView views[kEyeCount]{{XR_TYPE_VIEW}, {XR_TYPE_VIEW}};
    int32_t token = 0;
    int32_t unityFrame = -1;
    Layer layer = Layer::Empty;
    Clock::time_point waitCompleted{};
    double waitMs = 0.0;
    XrPosef quadPose{};
    bool canRender = false;
    bool begun = false;
    id<MTLTexture> source[kEyeCount] = {nil, nil};
};

class MetalOpenXR {
public:
    bool Open(void* probeTexPtr, const char* logPath, uint32_t scale);
    int Wait(FrameData& frame);
    void Queue(int32_t token, int32_t firstFrame, int32_t secondFrame,
               void* leftTex, void* rightTex, const XrPosef* pose);
    void Render(int32_t token);
    void Stop();

private:
    bool OpenSession(id<MTLTexture> probeTex, uint32_t scale);
    bool Poll();
    bool BeginFrame();
    void ResetLocked();
    bool Check(XrResult result, const char* operation);
    MTLPixelFormat PickFormat(MTLPixelFormat srcFmt);
    bool PrepareSize(uint32_t w, uint32_t h, MTLPixelFormat srcFmt, Swapchain& chain);
    bool CopySingle(id<MTLTexture> src, Swapchain& chain);
    bool CopyStereoPair(id<MTLTexture> leftSrc, id<MTLTexture> rightSrc);
    void SetQuad(XrCompositionLayerQuad& quad, const Swapchain& chain,
                 const XrPosef& pose, float height);

    std::mutex mutex_;
    std::condition_variable cv_;
    std::ofstream log_;

    XrInstance instance_ = XR_NULL_HANDLE;
    XrSystemId system_ = XR_NULL_SYSTEM_ID;
    XrSession session_ = XR_NULL_HANDLE;
    XrSpace localSpace_ = XR_NULL_HANDLE;

    id<MTLDevice> device_ = nil;
    id<MTLCommandQueue> queue_ = nil;

    std::vector<int64_t> formats_;
    Swapchain eyes_[kEyeCount];
    Swapchain screen_;
    PendingFrame pending_;

    int32_t token_ = 0;
    int32_t lastUnityFrame_ = -1;
    uint32_t width_ = 0, height_ = 0;
    uint64_t stereoFrames_ = 0, screenFrames_ = 0;
    unsigned measuredPairs_ = 0;
    Clock::time_point measurementStart_{};
    double waitMs_ = 0.0, recordMs_ = 0.0, submitMs_ = 0.0;
    bool running_ = false;
    bool terminal_ = false;
    bool imageCopyFailed_ = false;
};

bool MetalOpenXR::Check(XrResult result, const char* operation) {
    if (XR_SUCCEEDED(result)) return true;
    log_ << operation << " failed with XrResult " << result << std::endl;
    if (result == XR_ERROR_SESSION_LOST || result == XR_ERROR_INSTANCE_LOST) {
        terminal_ = true;
    }
    return false;
}

bool MetalOpenXR::Open(void* probeTexPtr, const char* logPath, uint32_t scale) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (session_ != XR_NULL_HANDLE) return true;
    if (logPath && !log_.is_open()) {
        log_.open(logPath, std::ios::trunc);
    }
    if (!probeTexPtr) {
        log_ << "ODVR_Open: null probe texture" << std::endl;
        return false;
    }
    DisableDesktopWindowDisplaySync();
    id<MTLTexture> probeTex = (__bridge id<MTLTexture>)probeTexPtr;
    terminal_ = false;
    if (OpenSession(probeTex, scale)) return true;
    ResetLocked();
    return false;
}

bool MetalOpenXR::OpenSession(id<MTLTexture> probeTex, uint32_t scale) {
    @autoreleasepool {
        device_ = [probeTex device];
        if (!device_) {
            log_ << "Could not get MTLDevice from Unity texture" << std::endl;
            return false;
        }
        if (g_unityQueue) {
            queue_ = g_unityQueue;
        } else {
            queue_ = [device_ newCommandQueue];
        }
        if (!queue_) {
            log_ << "Could not create MTLCommandQueue" << std::endl;
            return false;
        }
        log_ << "Metal device: " << [[device_ name] UTF8String]
             << " probeFormat=" << static_cast<unsigned long>(probeTex.pixelFormat)
             << " unityMetal=" << (g_unityMetal ? "yes" : "no")
             << " unityQueue=" << (g_unityQueue ? "yes" : "no") << std::endl;

        const char* extensions[] = {XR_KHR_METAL_ENABLE_EXTENSION_NAME};
        XrInstanceCreateInfo create{XR_TYPE_INSTANCE_CREATE_INFO};
        std::strncpy(create.applicationInfo.applicationName, "Obra Dinn VR",
                     sizeof(create.applicationInfo.applicationName) - 1);
        std::strncpy(create.applicationInfo.engineName, "Unity",
                     sizeof(create.applicationInfo.engineName) - 1);
        create.applicationInfo.applicationVersion = 1;
        create.applicationInfo.apiVersion = XR_MAKE_VERSION(1, 0, 0);
        create.enabledExtensionCount = 1;
        create.enabledExtensionNames = extensions;
        if (!Check(xrCreateInstance(&create, &instance_), "xrCreateInstance")) return false;

        XrInstanceProperties properties{XR_TYPE_INSTANCE_PROPERTIES};
        if (Check(xrGetInstanceProperties(instance_, &properties), "xrGetInstanceProperties")) {
            log_ << "OpenXR runtime: " << properties.runtimeName << std::endl;
        }

        XrSystemGetInfo systemInfo{XR_TYPE_SYSTEM_GET_INFO};
        systemInfo.formFactor = XR_FORM_FACTOR_HEAD_MOUNTED_DISPLAY;
        if (!Check(xrGetSystem(instance_, &systemInfo, &system_), "xrGetSystem")) return false;
        log_ << "macOS x86_64 in-process Metal host, headset present" << std::endl;

        PFN_xrVoidFunction address = nullptr;
        if (!Check(xrGetInstanceProcAddr(instance_, "xrGetMetalGraphicsRequirementsKHR", &address),
                   "xrGetInstanceProcAddr") || !address) {
            return false;
        }
        auto getRequirements = reinterpret_cast<PFN_xrGetMetalGraphicsRequirementsKHR>(address);
        XrGraphicsRequirementsMetalKHR requirements{XR_TYPE_GRAPHICS_REQUIREMENTS_METAL_KHR};
        if (!Check(getRequirements(instance_, system_, &requirements), "Metal graphics requirements")) {
            return false;
        }
        if (requirements.metalDevice) {
            id<MTLDevice> reqDev = (__bridge id<MTLDevice>)requirements.metalDevice;
            log_ << "OpenXR required Metal device: " << [[reqDev name] UTF8String]
                 << " (same=" << (reqDev == device_ ? "yes" : "no") << ")" << std::endl;
        }

        XrGraphicsBindingMetalKHR binding{XR_TYPE_GRAPHICS_BINDING_METAL_KHR};
        binding.commandQueue = (__bridge void*)queue_;
        XrSessionCreateInfo sessionInfo{XR_TYPE_SESSION_CREATE_INFO};
        sessionInfo.next = &binding;
        sessionInfo.systemId = system_;
        log_ << "Creating Metal OpenXR session" << std::endl;
        if (!Check(xrCreateSession(instance_, &sessionInfo, &session_), "xrCreateSession")) return false;

        XrReferenceSpaceCreateInfo reference{XR_TYPE_REFERENCE_SPACE_CREATE_INFO};
        reference.poseInReferenceSpace.orientation.w = 1.f;
        reference.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
        if (!Check(xrCreateReferenceSpace(session_, &reference, &localSpace_), "local reference space")) {
            return false;
        }

        XrViewConfigurationView sizes[kEyeCount]{
            {XR_TYPE_VIEW_CONFIGURATION_VIEW}, {XR_TYPE_VIEW_CONFIGURATION_VIEW}};
        uint32_t count = 0;
        if (!Check(xrEnumerateViewConfigurationViews(instance_, system_, kStereo, kEyeCount, &count, sizes),
                   "xrEnumerateViewConfigurationViews") || count != kEyeCount) {
            return false;
        }
        const uint32_t factor = std::clamp(scale, 25u, 150u);
        width_ = std::min(std::min(sizes[0].maxImageRectWidth, sizes[1].maxImageRectWidth),
                          std::max(sizes[0].recommendedImageRectWidth, sizes[1].recommendedImageRectWidth) * factor / 100);
        height_ = std::min(std::min(sizes[0].maxImageRectHeight, sizes[1].maxImageRectHeight),
                           std::max(sizes[0].recommendedImageRectHeight, sizes[1].recommendedImageRectHeight) * factor / 100);
        if (!width_ || !height_) return false;
        log_ << "Runtime recommended " << sizes[0].recommendedImageRectWidth << "x"
             << sizes[0].recommendedImageRectHeight << " / " << sizes[1].recommendedImageRectWidth
             << "x" << sizes[1].recommendedImageRectHeight << std::endl;
        log_ << "Eye targets " << width_ << "x" << height_ << " at " << factor << "%" << std::endl;

        if (!Check(xrEnumerateSwapchainFormats(session_, 0, &count, nullptr), "swapchain format count")) {
            return false;
        }
        formats_.resize(count);
        if (!Check(xrEnumerateSwapchainFormats(session_, count, &count, formats_.data()), "swapchain formats")) {
            return false;
        }
        log_ << "Supported Metal swapchain formats:";
        for (int64_t f : formats_) log_ << " " << f;
        log_ << std::endl;

        // Pre-allocate eye swapchains before the first 3D frame.
        return PrepareSize(width_, height_, probeTex.pixelFormat, eyes_[0]) &&
               PrepareSize(width_, height_, probeTex.pixelFormat, eyes_[1]);
    }
}

bool MetalOpenXR::Poll() {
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
                    begin.primaryViewConfigurationType = kStereo;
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
                default:
                    break;
                }
            }
        } else if (event.type == XR_TYPE_EVENT_DATA_INSTANCE_LOSS_PENDING) {
            terminal_ = true;
        }
        event = {XR_TYPE_EVENT_DATA_BUFFER};
    }
    return Check(result, "xrPollEvent") && !terminal_;
}

bool MetalOpenXR::BeginFrame() {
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

int MetalOpenXR::Wait(FrameData& frame) {
    std::unique_lock<std::mutex> lock(mutex_);
    if (session_ == XR_NULL_HANDLE) return 0;

    if (pending_.token != 0) {
        cv_.wait_for(lock, std::chrono::milliseconds(500), [this] { return pending_.token == 0; });
        if (pending_.token != 0) return 0;
    }

    if (imageCopyFailed_ || terminal_ || !Poll()) {
        const int status = imageCopyFailed_ ? -2 : -1;
        ResetLocked();
        return status;
    }
    if (!running_) return 0;

    XrSession session = session_;
    XrSpace localSpace = localSpace_;
    lock.unlock();

    XrFrameWaitInfo waitInfo{XR_TYPE_FRAME_WAIT_INFO};
    XrFrameState state{XR_TYPE_FRAME_STATE};
    const auto waitStarted = Clock::now();
    XrResult waitRes = xrWaitFrame(session, &waitInfo, &state);
    const auto waitCompleted = Clock::now();

    lock.lock();
    if (session_ != session) return 0;
    if (!Check(waitRes, "xrWaitFrame")) return 0;

    pending_ = {};
    pending_.state = state;
    pending_.waitCompleted = waitCompleted;
    pending_.waitMs = std::chrono::duration<double, std::milli>(waitCompleted - waitStarted).count();
    token_ = (token_ == INT32_MAX) ? 1 : token_ + 1;
    pending_.token = token_;
    frame = {token_, 0, static_cast<int32_t>(width_), static_cast<int32_t>(height_), {}};

    if (!BeginFrame()) return -1;
    if (!pending_.state.shouldRender) return 1;

    XrViewLocateInfo locate{XR_TYPE_VIEW_LOCATE_INFO};
    locate.viewConfigurationType = kStereo;
    locate.displayTime = pending_.state.predictedDisplayTime;
    locate.space = localSpace;
    XrViewState viewState{XR_TYPE_VIEW_STATE};
    uint32_t count = 0;
    const auto valid = XR_VIEW_STATE_ORIENTATION_VALID_BIT | XR_VIEW_STATE_POSITION_VALID_BIT;
    if (Check(xrLocateViews(session_, &locate, &viewState, kEyeCount, &count, pending_.views), "xrLocateViews") &&
        count == kEyeCount && (viewState.viewStateFlags & valid) == valid) {
        pending_.canRender = true;
        frame.canRender = 1;
        for (int eye = 0; eye < kEyeCount; ++eye) {
            const auto& view = pending_.views[eye];
            frame.eyes[eye] = {view.pose.position, view.pose.orientation, view.fov};
        }
    }
    return 1;
}

void MetalOpenXR::Queue(int32_t token, int32_t firstFrame, int32_t secondFrame,
                        void* leftTex, void* rightTex, const XrPosef* pose) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (pending_.token != token || !pending_.canRender || !leftTex || !pose ||
        (rightTex && (firstFrame != secondFrame || firstFrame == lastUnityFrame_ || leftTex == rightTex))) {
        return;
    }
    pending_.source[0] = (__bridge id<MTLTexture>)leftTex;
    pending_.source[1] = rightTex ? (__bridge id<MTLTexture>)rightTex : nil;
    pending_.unityFrame = firstFrame;
    pending_.layer = rightTex ? Layer::Stereo : Layer::Screen;
    pending_.quadPose = *pose;
}

MTLPixelFormat MetalOpenXR::PickFormat(MTLPixelFormat srcFmt) {
    auto hasFormat = [this](MTLPixelFormat f) {
        return std::find(formats_.begin(), formats_.end(), static_cast<int64_t>(f)) != formats_.end();
    };
    switch (srcFmt) {
    case MTLPixelFormatRGBA8Unorm:
    case MTLPixelFormatRGBA8Unorm_sRGB:
        if (hasFormat(MTLPixelFormatRGBA8Unorm_sRGB)) return MTLPixelFormatRGBA8Unorm_sRGB;
        if (hasFormat(MTLPixelFormatRGBA8Unorm)) return MTLPixelFormatRGBA8Unorm;
        break;
    case MTLPixelFormatBGRA8Unorm:
    case MTLPixelFormatBGRA8Unorm_sRGB:
        if (hasFormat(MTLPixelFormatBGRA8Unorm_sRGB)) return MTLPixelFormatBGRA8Unorm_sRGB;
        if (hasFormat(MTLPixelFormatBGRA8Unorm)) return MTLPixelFormatBGRA8Unorm;
        break;
    default:
        break;
    }
    if (hasFormat(srcFmt)) return srcFmt;
    return MTLPixelFormatInvalid;
}

bool MetalOpenXR::PrepareSize(uint32_t w, uint32_t h, MTLPixelFormat srcFmt, Swapchain& chain) {
    const MTLPixelFormat format = PickFormat(srcFmt);
    if (format == MTLPixelFormatInvalid || w == 0 || h == 0) {
        log_ << "Unsupported Metal source texture format " << static_cast<unsigned long>(srcFmt)
             << " (" << w << "x" << h << ")" << std::endl;
        return false;
    }

    if (chain.handle != XR_NULL_HANDLE &&
        (chain.width != w || chain.height != h || chain.format != format)) {
        chain.Reset();
    }
    if (chain.handle == XR_NULL_HANDLE) {
        XrSwapchainCreateInfo info{XR_TYPE_SWAPCHAIN_CREATE_INFO};
        info.usageFlags = XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT | XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT;
        info.format = static_cast<int64_t>(format);
        info.sampleCount = info.faceCount = info.arraySize = info.mipCount = 1;
        chain.width = info.width = w;
        chain.height = info.height = h;
        chain.format = format;
        if (!Check(xrCreateSwapchain(session_, &info, &chain.handle), "xrCreateSwapchain")) return false;
        uint32_t count = 0;
        if (Check(xrEnumerateSwapchainImages(chain.handle, 0, &count, nullptr), "swapchain image count")) {
            chain.images.resize(count, {XR_TYPE_SWAPCHAIN_IMAGE_METAL_KHR});
            if (!Check(xrEnumerateSwapchainImages(chain.handle, count, &count,
                                                  reinterpret_cast<XrSwapchainImageBaseHeader*>(chain.images.data())),
                       "swapchain images")) {
                chain.images.clear();
            }
        }
        if (chain.images.empty()) return false;
        log_ << "Swapchain " << w << "x" << h
             << " sourceFmt=" << static_cast<unsigned long>(srcFmt)
             << " xrFmt=" << static_cast<unsigned long>(format)
             << " images=" << chain.images.size() << std::endl;
    }
    return true;
}

bool MetalOpenXR::CopySingle(id<MTLTexture> src, Swapchain& chain) {
    @autoreleasepool {
        if (!src || !PrepareSize(static_cast<uint32_t>(src.width), static_cast<uint32_t>(src.height),
                                 src.pixelFormat, chain)) {
            return false;
        }
        XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
        uint32_t index = 0;
        if (!Check(xrAcquireSwapchainImage(chain.handle, &acquire, &index), "xrAcquireSwapchainImage")) {
            return false;
        }
        XrSwapchainImageWaitInfo waitInfo{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
        waitInfo.timeout = XR_INFINITE_DURATION;
        if (xrWaitSwapchainImage(chain.handle, &waitInfo) != XR_SUCCESS) {
            log_ << "xrWaitSwapchainImage failed" << std::endl;
            return false;
        }
        bool copied = false;
        if (index < chain.images.size() && chain.images[index].texture != nullptr) {
            id<MTLTexture> dst = (__bridge id<MTLTexture>)chain.images[index].texture;
            id<MTLCommandBuffer> cmd = [queue_ commandBuffer];
            id<MTLBlitCommandEncoder> blit = [cmd blitCommandEncoder];
            [blit copyFromTexture:src
                      sourceSlice:0
                      sourceLevel:0
                     sourceOrigin:MTLOriginMake(0, 0, 0)
                       sourceSize:MTLSizeMake(std::min(src.width, dst.width), std::min(src.height, dst.height), 1)
                        toTexture:dst
                 destinationSlice:0
                 destinationLevel:0
                destinationOrigin:MTLOriginMake(0, 0, 0)];
            [blit endEncoding];
            [cmd commit];
            copied = (cmd.status != MTLCommandBufferStatusError);
        }
        XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
        const bool released = Check(xrReleaseSwapchainImage(chain.handle, &release), "xrReleaseSwapchainImage");
        return copied && released;
    }
}

bool MetalOpenXR::CopyStereoPair(id<MTLTexture> leftSrc, id<MTLTexture> rightSrc) {
    @autoreleasepool {
        id<MTLTexture> srcs[kEyeCount] = {leftSrc, rightSrc};
        uint32_t indices[kEyeCount] = {0, 0};
        bool acquired[kEyeCount] = {false, false};
        for (int i = 0; i < kEyeCount; ++i) {
            if (!srcs[i] ||
                !PrepareSize(static_cast<uint32_t>(srcs[i].width), static_cast<uint32_t>(srcs[i].height),
                             srcs[i].pixelFormat, eyes_[i])) {
                return false;
            }
        }
        XrSwapchainImageAcquireInfo acquire{XR_TYPE_SWAPCHAIN_IMAGE_ACQUIRE_INFO};
        XrSwapchainImageWaitInfo waitInfo{XR_TYPE_SWAPCHAIN_IMAGE_WAIT_INFO};
        waitInfo.timeout = XR_INFINITE_DURATION;
        bool ready = true;
        for (int i = 0; i < kEyeCount; ++i) {
            if (!Check(xrAcquireSwapchainImage(eyes_[i].handle, &acquire, &indices[i]), "xrAcquireSwapchainImage")) {
                ready = false;
                break;
            }
            acquired[i] = true;
            if (xrWaitSwapchainImage(eyes_[i].handle, &waitInfo) != XR_SUCCESS) {
                log_ << "xrWaitSwapchainImage failed" << std::endl;
                ready = false;
                break;
            }
        }

        // Batch both eye blits into a single command buffer and single GPU wait.
        bool copied = false;
        if (ready) {
            id<MTLCommandBuffer> cmd = [queue_ commandBuffer];
            id<MTLBlitCommandEncoder> blit = [cmd blitCommandEncoder];
            bool ok = true;
            for (int i = 0; i < kEyeCount; ++i) {
                if (indices[i] >= eyes_[i].images.size() || !eyes_[i].images[indices[i]].texture) {
                    ok = false;
                    break;
                }
                id<MTLTexture> dst = (__bridge id<MTLTexture>)eyes_[i].images[indices[i]].texture;
                [blit copyFromTexture:srcs[i]
                          sourceSlice:0
                          sourceLevel:0
                         sourceOrigin:MTLOriginMake(0, 0, 0)
                           sourceSize:MTLSizeMake(std::min(srcs[i].width, dst.width),
                                                  std::min(srcs[i].height, dst.height), 1)
                            toTexture:dst
                     destinationSlice:0
                     destinationLevel:0
                    destinationOrigin:MTLOriginMake(0, 0, 0)];
            }
            [blit endEncoding];
            if (ok) {
                [cmd commit];
                copied = (cmd.status != MTLCommandBufferStatusError);
            }
        }

        XrSwapchainImageReleaseInfo release{XR_TYPE_SWAPCHAIN_IMAGE_RELEASE_INFO};
        bool released = true;
        for (int i = 0; i < kEyeCount; ++i) {
            if (acquired[i]) {
                released = Check(xrReleaseSwapchainImage(eyes_[i].handle, &release), "xrReleaseSwapchainImage") && released;
            }
        }
        return ready && copied && released;
    }
}

void MetalOpenXR::SetQuad(XrCompositionLayerQuad& quad, const Swapchain& chain,
                          const XrPosef& pose, float height) {
    quad.space = localSpace_;
    quad.eyeVisibility = XR_EYE_VISIBILITY_BOTH;
    quad.pose = pose;
    quad.size = {height * static_cast<float>(chain.width) / chain.height, height};
    quad.subImage = {chain.handle, {{0, 0}, {
        static_cast<int32_t>(chain.width), static_cast<int32_t>(chain.height)}}, 0};
}

void MetalOpenXR::Render(int32_t token) {
    std::lock_guard<std::mutex> lock(mutex_);
    if (session_ == XR_NULL_HANDLE || !token || token != pending_.token) return;

    const auto submitStarted = Clock::now();
    if (!BeginFrame()) {
        cv_.notify_all();
        return;
    }

    XrCompositionLayerProjectionView views[kEyeCount]{
        {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}, {XR_TYPE_COMPOSITION_LAYER_PROJECTION_VIEW}};
    XrCompositionLayerProjection projection{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
    XrCompositionLayerQuad quad{XR_TYPE_COMPOSITION_LAYER_QUAD};
    const XrCompositionLayerBaseHeader* layers[2]{};
    uint32_t layerCount = 0;
    Layer submitted = Layer::Empty;

    if (pending_.layer == Layer::Stereo && CopyStereoPair(pending_.source[0], pending_.source[1])) {
        for (int eye = 0; eye < kEyeCount; ++eye) {
            const auto& view = pending_.views[eye];
            views[eye].pose = view.pose;
            views[eye].fov = view.fov;
            views[eye].subImage = {eyes_[eye].handle, {{0, 0}, {
                static_cast<int32_t>(eyes_[eye].width), static_cast<int32_t>(eyes_[eye].height)}}, 0};
        }
        projection.space = localSpace_;
        projection.viewCount = kEyeCount;
        projection.views = views;
        layers[layerCount++] = reinterpret_cast<const XrCompositionLayerBaseHeader*>(&projection);
        submitted = Layer::Stereo;
    } else if (pending_.layer == Layer::Screen && CopySingle(pending_.source[0], screen_)) {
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
            if (stereoFrames_ == 1 || stereoFrames_ % 300 == 0) {
                const auto& l = pending_.views[0].pose.position;
                const auto& r = pending_.views[1].pose.position;
                const auto dx = r.x - l.x, dy = r.y - l.y, dz = r.z - l.z;
                log_ << "Stereo pairs=" << stereoFrames_ << " xr=" << token << " unity=" << lastUnityFrame_
                     << " IPD=" << std::sqrt(dx * dx + dy * dy + dz * dz) << "m" << std::endl;
            }
            if (measuredPairs_ == 300) {
                const double seconds = std::chrono::duration<double>(finished - measurementStart_).count();
                log_ << "Stereo frame timing (ms): XR wait=" << waitMs_ / measuredPairs_
                     << " record=" << recordMs_ / measuredPairs_
                     << " submit=" << submitMs_ / measuredPairs_
                     << " pairs/sec=" << (measuredPairs_ - 1) / seconds << std::endl;
                measuredPairs_ = 0;
                waitMs_ = recordMs_ = submitMs_ = 0.0;
            }
        } else {
            measuredPairs_ = 0;
            waitMs_ = recordMs_ = submitMs_ = 0.0;
            if (submitted == Layer::Screen && ++screenFrames_ == 1) {
                log_ << "First virtual screen submitted at Unity frame " << pending_.unityFrame << std::endl;
            }
        }
    }
    pending_ = {};
    cv_.notify_all();
}

void MetalOpenXR::ResetLocked() {
    pending_ = {};
    measuredPairs_ = 0;
    waitMs_ = recordMs_ = submitMs_ = 0.0;
    for (auto& eye : eyes_) eye.Reset();
    screen_.Reset();
    lastUnityFrame_ = -1;
    stereoFrames_ = screenFrames_ = 0;
    if (localSpace_ != XR_NULL_HANDLE) xrDestroySpace(localSpace_);
    if (session_ != XR_NULL_HANDLE) xrDestroySession(session_);
    if (instance_ != XR_NULL_HANDLE) xrDestroyInstance(instance_);
    localSpace_ = XR_NULL_HANDLE;
    session_ = XR_NULL_HANDLE;
    instance_ = XR_NULL_HANDLE;
    system_ = XR_NULL_SYSTEM_ID;
    queue_ = nil;
    device_ = nil;
    formats_.clear();
    running_ = false;
    imageCopyFailed_ = false;
    cv_.notify_all();
}

void MetalOpenXR::Stop() {
    std::lock_guard<std::mutex> lock(mutex_);
    if (session_ != XR_NULL_HANDLE) {
        log_ << "Stopped at Unity frame " << lastUnityFrame_ << std::endl;
    }
    ResetLocked();
}

MetalOpenXR& Bridge() {
    static auto* instance = new MetalOpenXR();
    return *instance;
}

void RenderEvent(int32_t token) {
    if (token == 0) {
        if (g_unityMetal && !g_unityQueue) {
            id<MTLCommandBuffer> cb = g_unityMetal->CurrentCommandBuffer();
            if (cb) {
                g_unityQueue = [cb commandQueue];
            }
        }
        return;
    }
    if (token > 0) Bridge().Render(token);
}

int PollNativeGamepad(GamepadState* out) {
    if (!out) return 0;
    *out = {};
    @autoreleasepool {
        GCController* controller = nil;
        if (@available(macOS 11.3, *)) {
            controller = [GCController current];
        }
        if (!controller || !controller.extendedGamepad) {
            for (GCController* c in [GCController controllers]) {
                if (c.extendedGamepad) {
                    controller = c;
                    break;
                }
            }
        }
        if (!controller || !controller.extendedGamepad) return 0;
        GCExtendedGamepad* gp = controller.extendedGamepad;
        out->connected = 1;
        out->lx = gp.leftThumbstick.xAxis.value;
        out->ly = gp.leftThumbstick.yAxis.value;
        out->rx = gp.rightThumbstick.xAxis.value;
        out->ry = gp.rightThumbstick.yAxis.value;
        out->lt = gp.leftTrigger.value;
        out->rt = gp.rightTrigger.value;

        uint32_t b = 0;
        if (gp.buttonA.pressed) b |= (1u << 0);
        if (gp.buttonB.pressed) b |= (1u << 1);
        if (gp.buttonX.pressed) b |= (1u << 2);
        if (gp.buttonY.pressed) b |= (1u << 3);
        if (gp.leftShoulder.pressed) b |= (1u << 4);
        if (gp.rightShoulder.pressed) b |= (1u << 5);
        if (gp.dpad.up.pressed) b |= (1u << 6);
        if (gp.dpad.down.pressed) b |= (1u << 7);
        if (gp.dpad.left.pressed) b |= (1u << 8);
        if (gp.dpad.right.pressed) b |= (1u << 9);
        if (gp.buttonMenu.pressed) b |= (1u << 10);
        if (gp.buttonOptions && gp.buttonOptions.pressed) b |= (1u << 11);
        if (gp.leftThumbstickButton && gp.leftThumbstickButton.pressed) b |= (1u << 12);
        if (gp.rightThumbstickButton && gp.rightThumbstickButton.pressed) b |= (1u << 13);
        out->buttons = b;
        return 1;
    }
}

} // namespace

extern "C" {

__attribute__((visibility("default"))) void UnityPluginLoad(IUnityInterfaces* interfaces) {
    if (interfaces && interfaces->GetInterfaceSplit) {
        g_unityMetal = static_cast<IUnityGraphicsMetal*>(
            interfaces->GetInterfaceSplit(kUnityGraphicsMetalGUID.m_GUIDHigh,
                                          kUnityGraphicsMetalGUID.m_GUIDLow));
    }
}

__attribute__((visibility("default"))) void UnityPluginUnload() {
    g_unityMetal = nullptr;
    g_unityQueue = nil;
}

__attribute__((visibility("default"))) int ODVR_AbiVersion() {
    return kAbiVersion;
}

__attribute__((visibility("default"))) int ODVR_OpenUtf8(void* resource, const char* logPath, uint32_t percent) {
    return (resource && logPath && Bridge().Open(resource, logPath, percent)) ? 1 : 0;
}

__attribute__((visibility("default"))) int ODVR_Open(void* resource, const char* logPath, uint32_t percent) {
    return ODVR_OpenUtf8(resource, logPath, percent);
}

__attribute__((visibility("default"))) int ODVR_Wait(FrameData* frame) {
    return frame ? Bridge().Wait(*frame) : -1;
}

__attribute__((visibility("default"))) void ODVR_QueueFrame(
    int32_t token, int32_t first, int32_t second, void* left, void* right, const XrPosef* pose) {
    Bridge().Queue(token, first, second, left, right, pose);
}

__attribute__((visibility("default"))) void* ODVR_RenderEvent() {
    return reinterpret_cast<void*>(&RenderEvent);
}

__attribute__((visibility("default"))) void ODVR_Stop() {
    Bridge().Stop();
}

__attribute__((visibility("default"))) int ODVR_PollGamepad(GamepadState* out) {
    return PollNativeGamepad(out);
}

}
