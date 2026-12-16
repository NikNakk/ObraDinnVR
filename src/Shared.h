#pragma once
#include <windows.h>
#include <dxgi.h>
#include <openxr/openxr.h>
#include <cstdint>
#include <string>

namespace transport {
constexpr uint32_t version = 4;
constexpr uint32_t magic = 0x524E4944;
struct EyeData {
    XrVector3f position;
    XrQuaternionf rotation;
    XrFovf fov;
};
struct FrameData {
    int32_t token, canRender, width, height;
    EyeData eyes[2];
};
struct Surface { uint64_t handle, generation; };
struct Packet {
    int32_t token, first, second, count;
    XrPosef panel;
    uint32_t reserved;
    Surface surfaces[2];
};
struct Mailbox {
    uint32_t signature, protocol, gamePid, percent;
    LUID adapter;
    FrameData offer;
    Packet reply;
};
static_assert(sizeof(EyeData)==44 && sizeof(FrameData)==104 && sizeof(XrPosef)==28);
static_assert(sizeof(Packet)==80 && offsetof(Mailbox,reply)==128 && sizeof(Mailbox)==208);

// Single producer and consumer. request -> located views -> finished GPU pair.
// Only the event owner may write the corresponding half of the mailbox.
struct Link {
    HANDLE mapping{}, request{}, located{}, finished{}, stop{}, peer{};
    Mailbox* box{};

    bool Attach(const std::wstring& key, bool create) {
        mapping = create ? CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
                                               sizeof(Mailbox), key.c_str()) :
                           OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, key.c_str());
        if (!mapping || (create && GetLastError()==ERROR_ALREADY_EXISTS)) return false;
        box = static_cast<Mailbox*>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Mailbox)));
        auto event = [&](const wchar_t* suffix, bool manual=false) {
            const auto name = key + suffix;
            return create ? CreateEventW(nullptr,manual,FALSE,name.c_str()) :
                            OpenEventW(SYNCHRONIZE | EVENT_MODIFY_STATE, FALSE, name.c_str());
        };
        request = event(L"-request");
        located = event(L"-located");
        finished = event(L"-finished");
        stop = event(L"-stop",true);
        return box && request && located && finished && stop;
    }
    DWORD Wait(HANDLE event, DWORD timeout) const {
        HANDLE events[]{stop, peer, event};
        return WaitForMultipleObjects(3,events,FALSE,timeout);
    }
    void Close() {
        if (box) UnmapViewOfFile(box);
        box = nullptr;
        for (auto h : {&mapping,&request,&located,&finished,&stop,&peer}) {
            if (*h) CloseHandle(*h);
            *h = nullptr;
        }
    }
    ~Link() { Close(); }
};
}
