#include <d3d11.h>
#include <wrl/client.h>
#include <mutex>
#include <filesystem>
#include <fstream>
#include "Shared.h"

using Microsoft::WRL::ComPtr;
using namespace transport;
namespace {
static_assert(sizeof(void*) == 4);

struct Output {
    ComPtr<ID3D11Texture2D> texture;
    ComPtr<IDXGIKeyedMutex> key;
    Surface shared{};
    uint32_t width{}, height{};
    DXGI_FORMAT format{};

    bool Send(ID3D11Device* device, ID3D11DeviceContext* context, ID3D11Texture2D* source) {
        D3D11_TEXTURE2D_DESC d{};
        source->GetDesc(&d);
        if (d.SampleDesc.Count != 1 || d.ArraySize != 1 || !d.Width || !d.Height) return false;
        switch (d.Format) {
        case DXGI_FORMAT_R8G8B8A8_UNORM:
        case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
        case DXGI_FORMAT_R8G8B8A8_TYPELESS: d.Format=DXGI_FORMAT_R8G8B8A8_UNORM; break;
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:
        case DXGI_FORMAT_B8G8R8A8_TYPELESS: d.Format=DXGI_FORMAT_B8G8R8A8_UNORM; break;
        default: return false;
        }
        if (!texture || d.Width != width || d.Height != height || d.Format != format) {
            key.Reset();
            texture.Reset();
            d.MipLevels=1;
            d.Usage=D3D11_USAGE_DEFAULT;
            d.BindFlags=D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
            d.MiscFlags=D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
            d.CPUAccessFlags=0;
            ComPtr<IDXGIResource> shareable;
            HANDLE handle{};
            if (FAILED(device->CreateTexture2D(&d,nullptr,&texture)) ||
                FAILED(texture.As(&shareable)) || FAILED(texture.As(&key)) ||
                FAILED(shareable->GetSharedHandle(&handle))) { texture.Reset(); return false; }
            width=d.Width;
            height=d.Height;
            format=d.Format;
            shared.handle=reinterpret_cast<uintptr_t>(handle);
            ++shared.generation;
        }
        if (!key || key->AcquireSync(0,40) != S_OK) return false;
        context->CopySubresourceRegion(texture.Get(),0,0,0,0,source,0,nullptr);
        return key->ReleaseSync(1)==S_OK;
    }
};

struct Producer {
    Link link;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    Output surfaces[3]; // left, right, 2D screen
    ComPtr<ID3D11Texture2D> source[2];
    Packet packet{};
    std::mutex lock;
    bool requested{}, failed{};
    int32_t lastFrame{-1};
    std::ofstream log;

    void Reset() {
        if (link.stop) SetEvent(link.stop);
        link.Close();
        for (auto& s : surfaces) s={};
        for (auto& s : source) s.Reset();
        packet={};
        requested=failed=false;
        lastFrame=-1;
        context.Reset();
        device.Reset();
    }

    bool Open(ID3D11Resource* resource, const wchar_t* path, uint32_t percent) {
        std::lock_guard guard(lock);
        Reset();
        if (!log.is_open()) log.open(std::filesystem::path(path).parent_path() / L"Transport.log",std::ios::trunc);
        resource->GetDevice(&device);
        if (!device) return false;
        device->GetImmediateContext(&context);
        ComPtr<IDXGIDevice> dxgi;
        ComPtr<IDXGIAdapter> adapter;
        DXGI_ADAPTER_DESC desc{};
        if (FAILED(device.As(&dxgi)) || FAILED(dxgi->GetAdapter(&adapter)) || FAILED(adapter->GetDesc(&desc))) return false;
        const DWORD pid = GetCurrentProcessId();
        auto key = L"Local\\DinnVR-" + std::to_wstring(pid) + L"-" + std::to_wstring(GetTickCount64());
        if (!link.Attach(key,true)) { log << "Could not create mailbox" << std::endl; Reset(); return false; }
        *link.box = {magic,version,pid,percent,desc.AdapterLuid};
        wchar_t exe[MAX_PATH]{};
        if (!GetModuleFileNameW(nullptr,exe,MAX_PATH)) { Reset(); return false; }
        auto directory=std::filesystem::path(exe).parent_path();
        auto host=directory/L"DinnVRHost.exe";
        auto command=L"\"" + host.wstring() + L"\" " + key;
        STARTUPINFOW startup{sizeof(STARTUPINFOW)};
        PROCESS_INFORMATION pi{};
        if (!CreateProcessW(host.c_str(),command.data(),nullptr,nullptr,FALSE,CREATE_NO_WINDOW,nullptr,
                            directory.c_str(),&startup,&pi)) {
            log << "Could not start host, win32=" << GetLastError() << std::endl;
            Reset(); return false;
        }
        CloseHandle(pi.hThread);
        link.peer=pi.hProcess;
        log << "Transport " << version << " game=" << pid << " host=" << pi.dwProcessId << std::endl;
        return true;
    }

    int Wait(FrameData& frame) {
        // The graphics thread can still be copying the prior pair. Never wait for the host
        // while holding the lock it needs to publish that pair.
        {
            std::lock_guard guard(lock);
            if (!link.box) return -1;
            if (failed) { Reset(); return -2; }
            if (!requested) { SetEvent(link.request); requested=true; }
        }
        DWORD waited=link.Wait(link.located,50);
        if (waited==WAIT_TIMEOUT) return 0;
        std::lock_guard guard(lock);
        requested=false;
        if (waited != WAIT_OBJECT_0+2) {
            DWORD code{};
            GetExitCodeProcess(link.peer,&code);
            log << "Host ended, code=" << code << std::endl;
            Reset(); return -1;
        }
        frame=link.box->offer;
        if (frame.token <= 0) return 0;
        packet={};
        packet.token=frame.token;
        return 1;
    }

    void Queue(int32_t token, int32_t first, int32_t second, ID3D11Resource* left,
               ID3D11Resource* right, const XrPosef* pose) {
        std::lock_guard guard(lock);
        if (!link.box || packet.token!=token || !left || !pose || first==lastFrame ||
            (right && (first!=second || left==right))) return;
        if (FAILED(left->QueryInterface(IID_PPV_ARGS(&source[0]))) ||
            (right && FAILED(right->QueryInterface(IID_PPV_ARGS(&source[1]))))) return;
        packet.count=right ? 2 : 1;
        packet.first=first;
        packet.second=second;
        packet.panel=*pose;
        lastFrame=first;
    }

    void Render(int32_t token) {
        std::lock_guard guard(lock);
        if (!link.box || packet.token!=token) return;
        for (int i=0; i<packet.count; ++i) {
            auto& out=surfaces[packet.count==1 ? 2 : i];
            auto gen=out.shared.generation;
            if (!out.Send(device.Get(),context.Get(),source[i].Get())) {
                log << "GPU transfer failed, token=" << token << " index=" << i << std::endl;
                failed=true;
                packet.count=0;
                break;
            }
            if (gen!=out.shared.generation) log << "Shared " << (packet.count==1 ? "panel" : i ? "R" : "L")
                << " " << out.width << 'x' << out.height << " gen=" << out.shared.generation << std::endl;
            packet.surfaces[i]=out.shared;
        }
        for (auto& s : source) s.Reset();
        link.box->reply=packet;
        packet={};
        SetEvent(link.finished);
    }
    void Stop() {
        std::lock_guard guard(lock);
        if (link.box) log << "Stopped at Unity frame " << lastFrame << std::endl;
        Reset();
    }
};

Producer& Game() { static auto producer = new Producer; return *producer; }
void __stdcall RenderEvent(int32_t token) { if (token>0) Game().Render(token); }
}

extern "C" {
__declspec(dllexport) int ODVR_AbiVersion() { return version; }
__declspec(dllexport) int ODVR_Open(ID3D11Resource* resource, const wchar_t* logPath, uint32_t percent) {
    return resource && logPath && Game().Open(resource,logPath,percent);
}
__declspec(dllexport) int ODVR_Wait(FrameData* frame) { return Game().Wait(*frame); }
__declspec(dllexport) void ODVR_QueueFrame(int32_t token, int32_t first, int32_t second,
                                          ID3D11Resource* left, ID3D11Resource* right, const XrPosef* pose) {
    Game().Queue(token,first,second,left,right,pose);
}
__declspec(dllexport) void* ODVR_RenderEvent() { return reinterpret_cast<void*>(&RenderEvent); }
__declspec(dllexport) void ODVR_Stop() { Game().Stop(); }
}
