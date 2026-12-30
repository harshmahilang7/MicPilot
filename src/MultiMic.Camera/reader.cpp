// MultiMic.Camera.exe: hands the picture of the real camera to "MultiMic Camera".
//   --run          while an app uses MultiMic Camera; ends by itself afterwards
//   --install      adds MultiMic Camera to Windows (administrator)
//   --uninstall    removes it (administrator)
//   --off, --on    turns the real cameras off or on (administrator; run by a scheduled task)
//   --modes        looks at what the real camera can do, for the source to offer
//   --status       0 when it is installed
//   --test <dll>   checks the source without installing it; --watch <seconds> looks at the installed camera
#include "shared.h"
#include <mfreadwrite.h>
#include <shlobj.h>
#include <cfgmgr32.h>
#include <setupapi.h>
#include <winioctl.h>
#include <usbiodef.h>
#include <usbioctl.h>
#include <stdio.h>
#include <wchar.h>

struct IVirtualCamera : IMFAttributes // mfvirtualcamera.h
{
    virtual HRESULT STDMETHODCALLTYPE AddDeviceSourceInfo(LPCWSTR) = 0;
    virtual HRESULT STDMETHODCALLTYPE AddProperty(const void *, ULONG, const BYTE *, ULONG) = 0;
    virtual HRESULT STDMETHODCALLTYPE AddRegistryEntry(LPCWSTR, LPCWSTR, DWORD, const BYTE *, ULONG) = 0;
    virtual HRESULT STDMETHODCALLTYPE Start(IMFAsyncCallback *) = 0;
    virtual HRESULT STDMETHODCALLTYPE Stop() = 0;
    virtual HRESULT STDMETHODCALLTYPE Remove() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetMediaSource(IMFMediaSource **) = 0;
    virtual HRESULT STDMETHODCALLTYPE SendCameraProperty(REFGUID, ULONG, ULONG, void *, ULONG, void *, ULONG, ULONG *) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateSyncEvent(REFGUID, ULONG, ULONG, HANDLE, IUnknown **) = 0;
    virtual HRESULT STDMETHODCALLTYPE CreateSyncSemaphore(REFGUID, ULONG, ULONG, HANDLE, LONG, IUnknown **) = 0;
    virtual HRESULT STDMETHODCALLTYPE Shutdown() = 0;
};
typedef HRESULT(WINAPI *CreateVirtualCamera)(int type, int lifetime, int access, LPCWSTR name, LPCWSTR source, const GUID *categories, ULONG count, IVirtualCamera **camera);

static int Failed(const wchar_t *what, HRESULT hr)
{
    fwprintf(stderr, L"%ls: 0x%08lx\n", what, (unsigned long)hr);
    return 1;
}

/// The first real camera, or with `own` MultiMic Camera itself.
static HRESULT Open(bool own, IMFMediaSource **source, UINT32 *id = nullptr, UINT32 *usb = nullptr)
{
    IMFAttributes *a = nullptr;
    IMFActivate **all = nullptr;
    UINT32 count = 0;
    HRESULT hr = MFCreateAttributes(&a, 1);
    if (SUCCEEDED(hr)) hr = a->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
    if (SUCCEEDED(hr)) hr = MFEnumDeviceSources(a, &all, &count);
    Drop(a);
    if (FAILED(hr)) return hr;
    hr = HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
    for (UINT32 i = 0; i < count; i++)
    {
        wchar_t name[200] = L"";
        all[i]->GetString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, name, 200, nullptr);
        if (FAILED(hr) && (own ? wcsstr(name, CAMERA_NAME) != nullptr : !wcsstr(name, CAMERA_NAME) && !wcsstr(name, FORMER_NAME)))
        {
            hr = all[i]->ActivateObject(IID_IMFMediaSource, (void **)source);
            wchar_t link[500] = L"";
            all[i]->GetString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, link, 500, nullptr);
            wchar_t *v = wcsstr(link, L"vid_"), *p = wcsstr(link, L"pid_");
            if (usb) *usb = v && p ? wcstoul(v + 4, nullptr, 16) << 16 | wcstoul(p + 4, nullptr, 16) : 0;
            if (id) { *id = 2166136261u; for (wchar_t *c = link; *c; c++) *id = (*id ^ *c) * 16777619u; if (!*id) *id = 1; }
        }
        all[i]->Release();
    }
    CoTaskMemFree(all);
    return hr;
}

static HRESULT ReaderFor(IMFMediaSource *source, IMFSourceReader **reader)
{
    IMFAttributes *a = nullptr;
    HRESULT hr = MFCreateAttributes(&a, 2);
    if (SUCCEEDED(hr)) hr = a->SetUINT32(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, TRUE);
    if (SUCCEEDED(hr)) hr = MFCreateSourceReaderFromMediaSource(source, a, reader);
    Drop(a);
    return hr;
}

static Mode ModeOf(IMFMediaType *type)
{
    UINT32 w = 0, h = 0, n = 0, d = 1;
    MFGetAttributeSize(type, MF_MT_FRAME_SIZE, &w, &h);
    MFGetAttributeRatio(type, MF_MT_FRAME_RATE, &n, &d);
    return { w, h, d ? (n + d / 2) / d : 0 };
}

static int Add(Mode *all, int count, Mode m)
{
    if (!m.sound() || m.rate < 15) return count;
    if (m.rate > 60) m.rate = 60; // more only costs, no meeting shows it
    auto before = [](const Mode &a, const Mode &b) { UINT64 x = (UINT64)a.width * a.height, y = (UINT64)b.width * b.height; return x != y ? x > y : a.width != b.width ? a.width > b.width : a.rate > b.rate; };
    int at = 0;
    while (at < count && before(all[at], m)) at++;
    if (at == MostModes || (at < count && all[at] == m)) return count;
    for (int k = count < MostModes ? count : MostModes - 1; k > at; k--) all[k] = all[k - 1];
    all[at] = m;
    return count < MostModes ? count + 1 : count;
}

/// Asks the USB hub for the camera's own description of itself. Unlike Windows' answer it is complete
/// also while another app has the camera. Changes nothing and does not open the camera.
static int AddFromUsb(UINT32 usb, Mode *all, int count)
{
    static const GUID hubs = { 0xf18a0e88, 0xc30c, 0x11d0, { 0x88, 0x15, 0x00, 0xa0, 0xc9, 0x06, 0xbe, 0xd8 } };
    if (!usb) return count;
    HDEVINFO list = SetupDiGetClassDevsW(&hubs, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (list == INVALID_HANDLE_VALUE) return count;
    constexpr DWORD most = 16000;
    BYTE *room = new BYTE[sizeof(USB_DESCRIPTOR_REQUEST) + most];
    SP_DEVICE_INTERFACE_DATA found = { sizeof(found) };
    for (DWORD i = 0; SetupDiEnumDeviceInterfaces(list, nullptr, &hubs, i, &found); i++)
    {
        BYTE space[2000];
        auto *detail = (SP_DEVICE_INTERFACE_DETAIL_DATA_W *)space;
        detail->cbSize = sizeof(*detail);
        if (!SetupDiGetDeviceInterfaceDetailW(list, &found, detail, sizeof(space), nullptr, nullptr)) continue;
        HANDLE hub = CreateFileW(detail->DevicePath, GENERIC_WRITE, FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
        if (hub == INVALID_HANDLE_VALUE) continue;
        for (ULONG port = 1; port <= 32; port++)
        {
            BYTE at[sizeof(USB_NODE_CONNECTION_INFORMATION_EX) + 30 * sizeof(USB_PIPE_INFO)] = {};
            auto *there = (USB_NODE_CONNECTION_INFORMATION_EX *)at;
            there->ConnectionIndex = port;
            DWORD n = 0;
            if (!DeviceIoControl(hub, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, at, sizeof(at), at, sizeof(at), &n, nullptr)) continue;
            if (((UINT32)there->DeviceDescriptor.idVendor << 16 | there->DeviceDescriptor.idProduct) != usb) continue;
            memset(room, 0, sizeof(USB_DESCRIPTOR_REQUEST) + most);
            auto *ask = (USB_DESCRIPTOR_REQUEST *)room;
            ask->ConnectionIndex = port;
            ask->SetupPacket.wValue = USB_CONFIGURATION_DESCRIPTOR_TYPE << 8;
            ask->SetupPacket.wLength = most;
            if (!DeviceIoControl(hub, IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION, room, sizeof(USB_DESCRIPTOR_REQUEST) + most, room, sizeof(USB_DESCRIPTOR_REQUEST) + most, &n, nullptr)) continue;
            const BYTE *d = ask->Data;
            DWORD total = d[2] | d[3] << 8;
            if (total > most) total = most;
            bool video = false;
            for (DWORD o = 0; o + 3 <= total && d[o] >= 3 && o + d[o] <= total; o += d[o])
            {
                const BYTE *e = d + o;
                if (e[1] == 4 && e[0] >= 9) video = e[5] == 14 && e[6] == 2; // interface: video streaming
                if (!video || e[1] != 0x24 || (e[2] != 5 && e[2] != 7 && e[2] != 0x11) || e[0] < 30) continue; // a frame: plain, MJPEG, or H.264 and the like
                int rates = e[e[2] == 0x11 ? 21 : 25];
                for (int k = 0; k < (rates ? rates : 1) && 30 + 4 * k <= e[0]; k++)
                {
                    UINT32 every = e[26 + 4 * k] | e[27 + 4 * k] << 8 | e[28 + 4 * k] << 16 | (UINT32)e[29 + 4 * k] << 24;
                    if (every) count = Add(all, count, { (UINT32)(e[5] | e[6] << 8), (UINT32)(e[7] | e[8] << 8), (10000000 + every / 2) / every });
                }
            }
        }
        CloseHandle(hub);
    }
    delete[] room;
    SetupDiDestroyDeviceInfoList(list);
    return count;
}

/// Writes down what the camera can do, the largest picture first, so that apps are offered exactly that.
/// While another app has the camera, Windows only tells the size that app uses; so what was known of
/// the same camera is kept.
static int NoteModes(IMFSourceReader *reader, UINT32 camera, UINT32 usb, bool show = false)
{
    Mode all[MostModes], known[MostModes];
    UINT32 former = 0;
    int count = 0, old = LoadModes(known, &former);
    if (former == camera) for (int i = 0; i < old; i++) count = Add(all, count, known[i]);
    int before = count;
    IMFMediaType *type = nullptr;
    for (DWORD i = 0; SUCCEEDED(reader->GetNativeMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, i, &type)); i++)
    {
        count = Add(all, count, ModeOf(type));
        type->Release();
    }
    count = AddFromUsb(usb, all, count);
    char text[MostModes * 20 + 20];
    int n = sprintf(text, "#%u\n", camera);
    for (int i = 0; i < count; i++) n += sprintf(text + n, "%u %u %u\n", all[i].width, all[i].height, all[i].rate);
    if (show) printf("%s", text);
    if (!count || (former == camera && count == before)) return count; // nothing new
    wchar_t path[MAX_PATH];
    HANDLE f = ModesFile(path, true) ? CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_ALWAYS, 0, nullptr) : INVALID_HANDLE_VALUE;
    if (f == INVALID_HANDLE_VALUE) return count;
    DWORD done;
    WriteFile(f, text, n, &done, nullptr);
    CloseHandle(f);
    return count;
}

/// Sets the camera to what the app asked for. It was offered what the camera can do, so nothing has to
/// be scaled, unless another camera is plugged in by now.
static HRESULT Choose(IMFSourceReader *reader, const Mode &wanted)
{
    const DWORD video = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM;
    IMFMediaType *best = nullptr, *type = nullptr;
    double least = 1e18, area = (double)wanted.width * wanted.height;
    for (DWORD i = 0; SUCCEEDED(reader->GetNativeMediaType(video, i, &type)); i++)
    {
        Mode m = ModeOf(type);
        if (m.width && m.height)
        {
            double here = (double)m.width * m.height, shape = (double)m.width / m.height - (double)wanted.width / wanted.height;
            double cost = here >= area ? here / area - 1 : 20 * (area / here - 1) + 5;
            cost += 40 * (shape < 0 ? -shape : shape); // no squeezed picture
            cost += m.rate < wanted.rate ? wanted.rate - m.rate : (m.rate - wanted.rate) / 30.0;
            GUID kind = GUID_NULL;
            type->GetGUID(MF_MT_SUBTYPE, &kind);
            if (kind != MFVideoFormat_NV12) cost += 0.01; // of two alike, the one that needs no conversion
            if (cost < least) { least = cost; Drop(best); best = type; best->AddRef(); }
        }
        type->Release();
    }
    if (!best) return MF_E_INVALIDMEDIATYPE;
    HRESULT hr = reader->SetCurrentMediaType(video, nullptr, best);
    Drop(best);
    if (SUCCEEDED(hr)) hr = MFCreateMediaType(&type);
    if (FAILED(hr)) return hr;
    type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    MFSetAttributeSize(type, MF_MT_FRAME_SIZE, wanted.width, wanted.height);
    MFSetAttributeRatio(type, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    hr = reader->SetCurrentMediaType(video, nullptr, type);
    Drop(type);
    return hr;
}

/// One picture as rows without gaps.
static HRESULT Copy(IMFSample *sample, BYTE *to, const Mode &m)
{
    IMFMediaBuffer *buffer = nullptr;
    IMF2DBuffer2 *rows = nullptr;
    HRESULT hr = sample->ConvertToContiguousBuffer(&buffer);
    if (FAILED(hr)) return hr;
    BYTE *data = nullptr, *start = nullptr;
    LONG pitch = 0;
    DWORD length = 0;
    if (SUCCEEDED(buffer->QueryInterface(__uuidof(IMF2DBuffer2), (void **)&rows)) && SUCCEEDED(rows->Lock2DSize(MF2DBuffer_LockFlags_Read, &data, &pitch, &start, &length)))
    {
        // Some decoders pad the height (1088 rows for 1080); the colours begin after that.
        UINT32 bright = pitch > 0 ? length / pitch * 2 / 3 : 0;
        if (pitch < (LONG)m.width || bright < m.height) hr = MF_E_BUFFERTOOSMALL;
        else if (pitch == (LONG)m.width && bright == m.height) memcpy(to, data, m.bytes());
        else
        {
            for (UINT32 y = 0; y < m.height; y++) memcpy(to + (size_t)y * m.width, data + (size_t)y * pitch, m.width);
            for (UINT32 y = 0; y < m.height / 2; y++) memcpy(to + (size_t)(m.height + y) * m.width, data + (size_t)(bright + y) * pitch, m.width);
        }
        rows->Unlock2D();
    }
    else if (SUCCEEDED(hr = buffer->Lock(&data, nullptr, &length)))
    {
        if (length >= m.bytes()) memcpy(to, data, m.bytes()); else hr = MF_E_BUFFERTOOSMALL;
        buffer->Unlock();
    }
    Drop(rows);
    Drop(buffer);
    return hr;
}

static int Run(const wchar_t *name = SHARED_NAME)
{
    HANDLE one = CreateMutexW(nullptr, TRUE, L"Local\\MultiMic.Camera");
    if (GetLastError() == ERROR_ALREADY_EXISTS) return 0;
    HANDLE mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name);
    Shared *shared = mapping ? (Shared *)MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(Shared)) : nullptr;
    if (!shared || shared->magic != (LONG)Magic) return 2; // no app uses it
    // This view would keep the memory alive after the app is gone; the age of the last wish tells.
    auto wanted = [&] { return (LONG64)GetTickCount64() - shared->wantedAt < 2000; };
    while (wanted())
    {
        LONG session = shared->session;
        Mode mode = shared->mode;
        wchar_t called[100];
        swprintf(called, 100, L"%ls.%ld", name, session);
        HANDLE pictures = mode.sound() ? OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, called) : nullptr;
        BYTE *picture = pictures ? (BYTE *)MapViewOfFile(pictures, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, (SIZE_T)mode.bytes() * 3) : nullptr;
        if (!picture) { if (pictures) CloseHandle(pictures); Sleep(50); continue; } // just being changed
        IMFMediaSource *source = nullptr;
        IMFSourceReader *reader = nullptr;
        UINT32 id = 0, usb = 0;
        HRESULT hr = Open(false, &source, &id, &usb);
        if (SUCCEEDED(hr)) hr = ReaderFor(source, &reader);
        if (SUCCEEDED(hr)) { NoteModes(reader, id, usb); hr = Choose(reader, mode); }
        while (SUCCEEDED(hr) && wanted() && shared->session == session)
        {
            DWORD flags = 0;
            IMFSample *sample = nullptr;
            hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, nullptr, &sample);
            if (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM)) hr = E_FAIL;
            if (SUCCEEDED(hr) && sample)
            {
                LONG next = (shared->newest + 1) % 3;
                if (next < 0) next = 0;
                if (SUCCEEDED(Copy(sample, picture + (size_t)mode.bytes() * next, mode)) && shared->session == session)
                {
                    InterlockedExchange(&shared->newest, next);
                    InterlockedExchange64(&shared->writtenAt, (LONG64)GetTickCount64());
                }
            }
            Drop(sample);
        }
        if (FAILED(hr)) Failed(L"camera", hr);
        Drop(reader);
        if (source) source->Shutdown();
        Drop(source);
        UnmapViewOfFile(picture);
        CloseHandle(pictures);
        if (FAILED(hr)) Sleep(1000); // unplugged, or turned off for all of Windows: try again
    }
    UnmapViewOfFile(shared);
    CloseHandle(mapping);
    CloseHandle(one);
    return 0;
}

/// Looks at what the camera can do, without taking a picture.
static int Modes()
{
    IMFMediaSource *source = nullptr;
    IMFSourceReader *reader = nullptr;
    UINT32 id = 0, usb = 0;
    HRESULT hr = Open(false, &source, &id, &usb);
    if (SUCCEEDED(hr)) hr = ReaderFor(source, &reader);
    int count = SUCCEEDED(hr) ? NoteModes(reader, id, usb, true) : 0;
    Drop(reader);
    if (source) source->Shutdown();
    Drop(source);
    return FAILED(hr) ? Failed(L"camera", hr) : count ? 0 : 1;
}

static HRESULT Camera(IVirtualCamera **camera, const wchar_t *name = CAMERA_NAME)
{
    HMODULE group = LoadLibraryW(L"mfsensorgroup.dll");
    auto create = group ? (CreateVirtualCamera)(void *)GetProcAddress(group, "MFCreateVirtualCamera") : nullptr;
    if (!create) return E_NOTIMPL; // before Windows 11
    return create(0, 1, 0, name, CLSID_TEXT, nullptr, 0, camera); // stays until removed, for this user
}

/// Adds the camera for this user, and takes away the one with the former name.
static HRESULT Create()
{
    IVirtualCamera *former = nullptr, *camera = nullptr;
    if (SUCCEEDED(Camera(&former, FORMER_NAME))) former->Remove();
    Drop(former);
    HRESULT hr = Camera(&camera);
    if (SUCCEEDED(hr)) hr = camera->Start(nullptr);
    Drop(camera);
    return hr;
}

static const wchar_t *Key = L"Software\\Classes\\CLSID\\" CLSID_TEXT;

static bool Place(wchar_t *folder, wchar_t *file)
{
    if (FAILED(SHGetFolderPathW(nullptr, CSIDL_PROGRAM_FILES, nullptr, 0, folder))) return false;
    wcscat(folder, L"\\MultiMic");
    swprintf(file, MAX_PATH, L"%ls\\MultiMic.CameraSource.dll", folder);
    return true;
}

/// Asks Windows politely: when a program holds the camera open and will not let go, nothing is
/// changed. (The usual way, as pnputil does it, then leaves the camera unusable until a restart.)
/// Not remembered over a restart of the PC, so no camera stays off for good.
static int Turn(bool on)
{
    const wchar_t *cameras = L"{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}";
    ULONG size = 0;
    if (CM_Get_Device_ID_List_SizeW(&size, cameras, CM_GETIDLIST_FILTER_CLASS | CM_GETIDLIST_FILTER_PRESENT) != CR_SUCCESS || size < 2) return 3;
    wchar_t *all = new wchar_t[size];
    int result = CM_Get_Device_ID_ListW(cameras, all, size, CM_GETIDLIST_FILTER_CLASS | CM_GETIDLIST_FILTER_PRESENT) == CR_SUCCESS ? 0 : 3;
    for (wchar_t *id = all; !result && *id; id += wcslen(id) + 1)
    {
        if (!_wcsnicmp(id, L"SWD\\", 4) || !_wcsnicmp(id, L"ROOT\\", 5)) continue; // cameras made of software
        DEVINST device;
        CONFIGRET r = CM_Locate_DevNodeW(&device, id, CM_LOCATE_DEVNODE_NORMAL);
        if (r == CR_SUCCESS) r = on ? CM_Enable_DevNode(device, 0) : CM_Disable_DevNode(device, CM_DISABLE_POLITE | CM_DISABLE_UI_NOT_OK);
        if (r != CR_SUCCESS) result = r == CR_REMOVE_VETOED ? 5 : 4;
    }
    delete[] all;
    return result;
}

static bool CopyTo(const wchar_t *from, const wchar_t *to)
{
    if (CopyFileW(from, to, FALSE)) return true;
    // In use: a file in use can be renamed, and goes with the next restart.
    wchar_t old[MAX_PATH + 16];
    swprintf(old, MAX_PATH + 16, L"%ls.%lu", to, (unsigned long)GetTickCount());
    MoveFileExW(to, old, 0);
    MoveFileExW(old, nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
    return CopyFileW(from, to, FALSE);
}

static int Install()
{
    wchar_t folder[MAX_PATH], to[MAX_PATH], from[MAX_PATH], sub[200];
    if (!Place(folder, to)) return 1;
    GetModuleFileNameW(nullptr, from, MAX_PATH);
    wcscpy(wcsrchr(from, L'\\') + 1, L"MultiMic.CameraSource.dll");
    // Program Files, because Windows' camera service cannot read the user's folders, and so that
    // only an administrator can change what that service loads.
    CreateDirectoryW(folder, nullptr);
    if (!CopyTo(from, to)) return Failed(L"copy", HRESULT_FROM_WIN32(GetLastError()));
    wchar_t program[MAX_PATH], own[MAX_PATH]; // this program too: the scheduled task runs it as administrator
    GetModuleFileNameW(nullptr, own, MAX_PATH);
    swprintf(program, MAX_PATH, L"%ls\\MultiMic.Camera.exe", folder);
    if (_wcsicmp(own, program) && !CopyTo(own, program)) return Failed(L"copy", HRESULT_FROM_WIN32(GetLastError()));
    swprintf(sub, 200, L"%ls\\InprocServer32", Key);
    HKEY key;
    LSTATUS r = RegCreateKeyExW(HKEY_LOCAL_MACHINE, sub, 0, nullptr, 0, KEY_WRITE, nullptr, &key, nullptr);
    if (r) return Failed(L"registry", HRESULT_FROM_WIN32(r));
    RegSetValueExW(key, nullptr, 0, REG_SZ, (const BYTE *)to, (DWORD)(wcslen(to) + 1) * 2);
    RegSetValueExW(key, L"ThreadingModel", 0, REG_SZ, (const BYTE *)L"Both", 10);
    RegCloseKey(key);
    HRESULT hr = Create();
    return FAILED(hr) ? Failed(L"camera", hr) : 0;
}

static int Uninstall()
{
    IVirtualCamera *camera = nullptr;
    HRESULT hr = Camera(&camera);
    if (SUCCEEDED(hr)) hr = camera->Remove();
    Drop(camera);
    RegDeleteTreeW(HKEY_LOCAL_MACHINE, Key);
    wchar_t folder[MAX_PATH], file[MAX_PATH];
    if (Place(folder, file) && !DeleteFileW(file)) MoveFileExW(file, nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
    return FAILED(hr) ? Failed(L"camera", hr) : 0;
}

/// Counts pictures and tells how bright they are; keeps none.
static int Look(IMFMediaSource *source, int seconds, Mode m = {})
{
    IMFSourceReader *reader = nullptr;
    HRESULT hr = ReaderFor(source, &reader);
    IMFMediaType *type = nullptr;
    if (SUCCEEDED(hr) && !m.sound() && SUCCEEDED(hr = reader->GetNativeMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &type))) m = ModeOf(type); // the first is the best
    Drop(type);
    if (SUCCEEDED(hr)) hr = Choose(reader, m);
    if (FAILED(hr)) return Failed(L"open", hr);
    printf("%u x %u, %u a second\n", m.width, m.height, m.rate);
    BYTE *picture = new BYTE[m.bytes()];
    ULONGLONG start = GetTickCount64();
    int count = 0;
    double light = 0;
    ULONGLONG shown = start;
    while (SUCCEEDED(hr) && GetTickCount64() - start < (ULONGLONG)seconds * 1000)
    {
        DWORD flags = 0;
        IMFSample *sample = nullptr;
        hr = reader->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, nullptr, &sample);
        if (sample && SUCCEEDED(Copy(sample, picture, m)))
        {
            double sum = 0;
            for (DWORD i = 0; i < m.width * m.height; i += 97) sum += picture[i];
            light = sum / (m.width * m.height / 97);
            count++;
        }
        Drop(sample);
        if (GetTickCount64() - shown >= 1000) { shown = GetTickCount64(); printf("%4.1f s: %d pictures, brightness %.0f\n", (shown - start) / 1000.0, count, light); fflush(stdout); }
    }
    delete[] picture;
    Drop(reader);
    source->Shutdown();
    return FAILED(hr) ? Failed(L"read", hr) : 0;
}

static int Test(const wchar_t *dll)
{
    HMODULE m = LoadLibraryW(dll);
    typedef HRESULT(STDMETHODCALLTYPE * Get)(REFCLSID, REFIID, void **);
    Get get = m ? (Get)(void *)GetProcAddress(m, "DllGetClassObject") : nullptr;
    if (!get) return Failed(L"load", HRESULT_FROM_WIN32(GetLastError()));
    IClassFactory *factory = nullptr;
    IMFActivate *activate = nullptr;
    IMFMediaSource *source = nullptr;
    HRESULT hr = get(CLSID_MultiMicCamera, IID_IClassFactory, (void **)&factory);
    if (SUCCEEDED(hr)) hr = factory->CreateInstance(nullptr, IID_IMFActivate, (void **)&activate);
    if (SUCCEEDED(hr)) hr = activate->ActivateObject(IID_IMFMediaSource, (void **)&source);
    if (FAILED(hr)) return Failed(L"create", hr);
    int result = Look(source, 3);
    Drop(source);
    Drop(activate);
    Drop(factory);
    typedef HRESULT(STDMETHODCALLTYPE * Can)();
    printf("everything released: %s\n", ((Can)(void *)GetProcAddress(m, "DllCanUnloadNow"))() == S_OK ? "yes" : "no");
    return result;
}

/// The reader with a source of its own, without installing anything.
static int TestReader(Mode mode)
{
    const wchar_t *name = L"Local\\MultiMicCameraTest";
    HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(Shared), name);
    Shared *shared = (Shared *)MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Shared));
    HANDLE pictures = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, mode.bytes() * 3, L"Local\\MultiMicCameraTest.7");
    BYTE *picture = (BYTE *)MapViewOfFile(pictures, FILE_MAP_READ, 0, 0, 0);
    shared->mode = mode;
    shared->session = 7;
    shared->magic = (LONG)Magic;
    shared->wantedAt = (LONG64)GetTickCount64();
    HANDLE t = CreateThread(nullptr, 0, [](void *p) -> DWORD { return (DWORD)Run((const wchar_t *)p); }, (void *)name, 0, nullptr);
    LONG64 last = 0, start = (LONG64)GetTickCount64(), first = 0;
    int count = 0;
    while ((LONG64)GetTickCount64() - start < 5000)
    {
        shared->wantedAt = (LONG64)GetTickCount64();
        if (shared->writtenAt != last) { last = shared->writtenAt; count++; if (!first) first = last - start; }
        Sleep(2);
    }
    double sum = 0;
    for (DWORD i = 0; i < mode.width * mode.height; i += 97) sum += picture[(size_t)mode.bytes() * shared->newest + i];
    FILETIME made, gone, kernel, user;
    GetProcessTimes(GetCurrentProcess(), &made, &gone, &kernel, &user);
    printf("%ux%u at %u: first picture after %d ms, %d pictures in 5 s, brightness %.0f, processor %.0f %% of one core\n", mode.width, mode.height, mode.rate, (int)first, count, sum / (mode.width * mode.height / 97),
        ((double)kernel.dwLowDateTime + user.dwLowDateTime) / 1e7 / 5 * 100);
    LONG64 asked = (LONG64)GetTickCount64();
    WaitForSingleObject(t, 8000);
    printf("ended by itself %d ms after nobody wanted it\n", (int)((LONG64)GetTickCount64() - asked));
    return 0;
}

int wmain(int n, wchar_t **a)
{
    if (n < 2) return 1;
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (SUCCEEDED(hr)) hr = MFStartup(MF_VERSION, MFSTARTUP_LITE);
    if (FAILED(hr)) return Failed(L"start", hr);
    int result = 1;
    if (!wcscmp(a[1], L"--run")) result = Run();
    else if (!wcscmp(a[1], L"--install")) result = Install();
    else if (!wcscmp(a[1], L"--create"))
    {
        hr = Create();
        result = FAILED(hr) ? Failed(L"create", hr) : 0;
    }
    else if (!wcscmp(a[1], L"--off")) result = Turn(false);
    else if (!wcscmp(a[1], L"--on")) result = Turn(true);
    else if (!wcscmp(a[1], L"--uninstall")) result = Uninstall();
    else if (!wcscmp(a[1], L"--test-reader") && n > 4) result = TestReader({ (UINT32)_wtoi(a[2]), (UINT32)_wtoi(a[3]), (UINT32)_wtoi(a[4]) });
    else if (!wcscmp(a[1], L"--modes")) result = Modes();
    else if (!wcscmp(a[1], L"--test") && n > 2) result = Test(a[2]);
    else if (!wcscmp(a[1], L"--watch") && n > 2)
    {
        IMFMediaSource *source = nullptr;
        hr = Open(true, &source);
        result = FAILED(hr) ? Failed(CAMERA_NAME, hr) : Look(source, _wtoi(a[2]), n > 5 ? Mode{ (UINT32)_wtoi(a[3]), (UINT32)_wtoi(a[4]), (UINT32)_wtoi(a[5]) } : Mode{});
        Drop(source);
    }
    else if (!wcscmp(a[1], L"--status"))
    {
        HKEY key;
        result = RegOpenKeyExW(HKEY_LOCAL_MACHINE, Key, 0, KEY_READ, &key) ? 1 : 0;
        if (!result) RegCloseKey(key);
    }
    MFShutdown();
    CoUninitialize();
    return result;
}
