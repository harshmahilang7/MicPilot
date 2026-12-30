// MultiMic Camera: what the camera source inside Windows and the reader of the real camera share.
#pragma once
#define WIN32_LEAN_AND_MEAN
#define COBJMACROS_NOT_USED
#include <windows.h>
#include <initguid.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mfobjects.h>
#include <ks.h>
#include <ksmedia.h>
#include <devicetopology.h>

/// One way in which the real camera can deliver pictures.
struct Mode
{
    UINT32 width, height, rate;
    DWORD bytes() const { return width * height * 3 / 2; } // NV12
    bool sound() const { return width >= 160 && width <= 8192 && height >= 120 && height <= 8192 && !(width & 1) && !(height & 1) && rate >= 1 && rate <= 120; }
    bool operator==(const Mode &o) const { return width == o.width && height == o.height && rate == o.rate; }
};
constexpr int MostModes = 24;
constexpr DWORD Magic = 0x32434D4D;

// Created by the source, which Windows runs as LocalService, while an app uses the camera.
// The pictures are in a mapping of their own, named after `session`, because their size changes.
struct Shared
{
    volatile LONG magic;
    volatile LONG newest;       // which of the three pictures is complete
    volatile LONG64 wantedAt;   // GetTickCount64 when an app last asked for a picture
    volatile LONG64 writtenAt;  // when the reader last delivered one; an old one is not shown
    volatile LONG session;      // changes when an app asks for another size
    Mode mode;
};

/// What the real camera can do, the best first. The reader writes it, the source offers it to apps.
/// Any user may write this file, so nothing in it is believed unless it is sound.
inline bool ModesFile(wchar_t *path, bool make, const wchar_t *name = L"\\camera.txt")
{
    if (!ExpandEnvironmentStringsW(L"%ProgramData%\\MicPilot", path, MAX_PATH - 20)) return false;
    if (make) CreateDirectoryW(path, nullptr);
    wcscat(path, name);
    return true;
}
/// `camera` tells which camera they belong to: a number made from its address.
inline int LoadModes(Mode *modes, UINT32 *camera = nullptr)
{
    int count = 0;
    wchar_t path[MAX_PATH];
    HANDLE f = ModesFile(path, false) ? CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr) : INVALID_HANDLE_VALUE;
    if (f != INVALID_HANDLE_VALUE)
    {
        char text[2048];
        DWORD n = 0;
        ReadFile(f, text, sizeof(text) - 1, &n, nullptr);
        CloseHandle(f);
        text[n] = 0;
        UINT32 v[3] = {};
        int at = 0;
        bool digits = false;
        char *c = text;
        if (*c == '#')
        {
            UINT32 id = 0;
            for (c++; *c >= '0' && *c <= '9'; c++) id = id * 10 + (*c - '0');
            if (camera) *camera = id;
        }
        for (; count < MostModes; c++)
        {
            if (*c >= '0' && *c <= '9') { v[at] = v[at] < 100000 ? v[at] * 10 + (*c - '0') : v[at]; digits = true; continue; }
            if (digits && ++at == 3)
            {
                Mode m = { v[0], v[1], v[2] };
                if (m.sound()) modes[count++] = m;
                at = 0;
            }
            if (digits) v[at] = 0;
            digits = false;
            if (!*c) break;
        }
    }
    if (camera) return count;
    // For apps that cannot take the largest, and for the time before the camera was ever looked at.
    const Mode usual[] = { { 1920, 1080, 30 }, { 1280, 720, 30 } };
    for (const Mode &u : usual)
    {
        bool there = count == MostModes || (count && modes[0].width * modes[0].height < u.width * u.height);
        for (int i = 0; i < count; i++) there = there || (modes[i].width == u.width && modes[i].height == u.height);
        if (!there) modes[count++] = u;
    }
    if (!count) modes[count++] = usual[1];

    // What the user chose in MicPilot: "width height rate", 0 for automatic. Without a match all stay on offer.
    f = ModesFile(path, false, L"\\choice.txt") ? CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr) : INVALID_HANDLE_VALUE;
    if (f == INVALID_HANDLE_VALUE) return count;
    char text[64] = "";
    DWORD n = 0;
    ReadFile(f, text, sizeof(text) - 1, &n, nullptr);
    CloseHandle(f);
    UINT32 want[3] = {};
    int at = 0;
    for (char *c = text; *c && at < 3; c++) if (*c >= '0' && *c <= '9' && want[at] < 100000) want[at] = want[at] * 10 + (*c - '0'); else at++;
    Mode kept[MostModes];
    int left = 0;
    for (int i = 0; i < count; i++)
        if ((!want[0] || (modes[i].width == want[0] && modes[i].height == want[1])) && (!want[2] || modes[i].rate == want[2])) kept[left++] = modes[i];
    if (left) { count = left; for (int i = 0; i < left; i++) modes[i] = kept[i]; }
    return count;
}
#define SHARED_NAME L"Global\\MultiMicCamera"
#define CAMERA_NAME L"MicPilot Camera"
#define FORMER_NAME L"MultiMic Camera"

// {6B0A5B0E-3C39-4C0B-9A0F-2F6C1D9B7E41}
DEFINE_GUID(CLSID_MultiMicCamera, 0x6b0a5b0e, 0x3c39, 0x4c0b, 0x9a, 0x0f, 0x2f, 0x6c, 0x1d, 0x9b, 0x7e, 0x41);
#define CLSID_TEXT L"{6B0A5B0E-3C39-4C0B-9A0F-2F6C1D9B7E41}"

// Not in these headers yet; from mfidl.h and mfvirtualcamera.h of the Windows SDK.
DEFINE_GUID(MFDS_STREAM_CATEGORY, 0x2939e7b8, 0xa62e, 0x4579, 0xb6, 0x74, 0xd4, 0x07, 0x3d, 0xfa, 0xbb, 0xba);
DEFINE_GUID(MFDS_STREAM_ID, 0x11bd5120, 0xd124, 0x446b, 0x88, 0xe6, 0x17, 0x06, 0x02, 0x57, 0xff, 0xf9);
DEFINE_GUID(MFDS_FRAMESERVER_SHARED, 0x1cb378e9, 0xb279, 0x41d4, 0xaf, 0x97, 0x34, 0xa2, 0x43, 0xe6, 0x83, 0x20);
DEFINE_GUID(MFDS_FRAMESOURCE_TYPES, 0x17145fd1, 0x1b2b, 0x423c, 0x80, 0x01, 0x2b, 0x68, 0x33, 0xed, 0x35, 0x88);
DEFINE_GUID(IID_Stream2, 0xc5bc37d6, 0x75c7, 0x46a1, 0xa1, 0x32, 0x81, 0xb5, 0xf7, 0x23, 0xc2, 0x0f);

struct IStream2 : IMFMediaStream
{
    virtual HRESULT STDMETHODCALLTYPE SetStreamState(int state) = 0; // 0 stopped, 1 paused, 2 running
    virtual HRESULT STDMETHODCALLTYPE GetStreamState(int *state) = 0;
};

template <class T> void Drop(T *&p) { if (p) { p->Release(); p = nullptr; } }
