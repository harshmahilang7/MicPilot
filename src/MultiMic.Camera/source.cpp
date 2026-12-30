// The camera other apps see. Windows' camera service loads this DLL. It shows what the reader puts
// into shared memory, and black when there is nothing fresh: the camera is off, or not started yet.
#include "shared.h"
#include <sddl.h>
#include <new>

static HMODULE g_module;
static volatile LONG g_objects;

struct Lock
{
    CRITICAL_SECTION s;
    Lock() { InitializeCriticalSection(&s); }
    ~Lock() { DeleteCriticalSection(&s); }
};
struct Hold
{
    Lock &l;
    explicit Hold(Lock &x) : l(x) { EnterCriticalSection(&l.s); }
    ~Hold() { LeaveCriticalSection(&l.s); }
};

struct Counted
{
    volatile LONG refs = 1;
    Counted() { InterlockedIncrement(&g_objects); }
    virtual ~Counted() { InterlockedDecrement(&g_objects); }
};
#define COUNTING \
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); } \
    ULONG STDMETHODCALLTYPE Release() override { LONG n = InterlockedDecrement(&refs); if (!n) delete this; return n; }

#define EVENTS \
    HRESULT STDMETHODCALLTYPE GetEvent(DWORD f, IMFMediaEvent **e) override { IMFMediaEventQueue *q = Queue(); if (!q) return MF_E_SHUTDOWN; HRESULT hr = q->GetEvent(f, e); q->Release(); return hr; } \
    HRESULT STDMETHODCALLTYPE BeginGetEvent(IMFAsyncCallback *c, IUnknown *s) override { IMFMediaEventQueue *q = Queue(); if (!q) return MF_E_SHUTDOWN; HRESULT hr = q->BeginGetEvent(c, s); q->Release(); return hr; } \
    HRESULT STDMETHODCALLTYPE EndGetEvent(IMFAsyncResult *r, IMFMediaEvent **e) override { IMFMediaEventQueue *q = Queue(); if (!q) return MF_E_SHUTDOWN; HRESULT hr = q->EndGetEvent(r, e); q->Release(); return hr; } \
    HRESULT STDMETHODCALLTYPE QueueEvent(MediaEventType t, REFGUID g, HRESULT h, const PROPVARIANT *v) override { IMFMediaEventQueue *q = Queue(); if (!q) return MF_E_SHUTDOWN; HRESULT hr = q->QueueEventParamVar(t, g, h, v); q->Release(); return hr; } \
    IMFMediaEventQueue *Queue() { Hold hold(lock); if (queue) queue->AddRef(); return queue; }

class Stream final : public Counted, public IStream2, public IKsControl
{
public:
    Lock lock;
    IMFMediaEventQueue *queue = nullptr;
    IMFMediaSource *source = nullptr; // not counted: the source owns the stream
    IMFStreamDescriptor *descriptor = nullptr;
    IMFAttributes *attributes = nullptr;
    HANDLE wake = nullptr, thread = nullptr, mapping = nullptr, pictures = nullptr;
    Shared *shared = nullptr;
    BYTE *picture = nullptr;
    Mode mode = {};
    IUnknown *tokens[64] = {};
    int waiting = 0, state = 0;
    bool stop = false;

    HRESULT Init(IMFMediaSource *owner)
    {
        source = owner;
        IMFMediaType *types[MostModes] = {};
        Mode modes[MostModes];
        int count = LoadModes(modes);
        mode = modes[0];
        IMFMediaTypeHandler *handler = nullptr;
        HRESULT hr = MFCreateEventQueue(&queue);
        if (SUCCEEDED(hr)) hr = MFCreateAttributes(&attributes, 4);
        if (SUCCEEDED(hr)) hr = attributes->SetGUID(MFDS_STREAM_CATEGORY, PINNAME_VIDEO_CAPTURE);
        if (SUCCEEDED(hr)) hr = attributes->SetUINT32(MFDS_STREAM_ID, 0);
        if (SUCCEEDED(hr)) hr = attributes->SetUINT32(MFDS_FRAMESERVER_SHARED, 1);
        if (SUCCEEDED(hr)) hr = attributes->SetUINT32(MFDS_FRAMESOURCE_TYPES, 1); // colour
        for (int i = 0; SUCCEEDED(hr) && i < count; i++)
        {
            IMFMediaType *&type = types[i];
            hr = MFCreateMediaType(&type);
            if (FAILED(hr)) break;
            const Mode &m = modes[i];
            UINT64 bits = (UINT64)m.bytes() * 8 * m.rate;
            type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
            type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            type->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE);
            type->SetUINT32(MF_MT_FIXED_SIZE_SAMPLES, TRUE);
            type->SetUINT32(MF_MT_SAMPLE_SIZE, m.bytes());
            type->SetUINT32(MF_MT_DEFAULT_STRIDE, m.width);
            type->SetUINT32(MF_MT_AVG_BITRATE, bits > 0xFFFFFFFF ? 0xFFFFFFFF : (UINT32)bits);
            MFSetAttributeSize(type, MF_MT_FRAME_SIZE, m.width, m.height);
            MFSetAttributeRatio(type, MF_MT_FRAME_RATE, m.rate, 1);
            MFSetAttributeRatio(type, MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
        }
        if (SUCCEEDED(hr)) hr = MFCreateStreamDescriptor(0, count, types, &descriptor);
        if (SUCCEEDED(hr)) hr = descriptor->GetMediaTypeHandler(&handler);
        if (SUCCEEDED(hr)) hr = handler->SetCurrentMediaType(types[0]);
        Drop(handler);
        for (int i = 0; i < count; i++) Drop(types[i]);
        wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        return hr;
    }

    ~Stream() override
    {
        Close();
        if (wake) CloseHandle(wake);
    }

    void OpenShared()
    {
        if (shared) return;
        // The camera service may do everything, the user at this PC may read and write.
        SECURITY_ATTRIBUTES sa = { sizeof(sa), nullptr, FALSE };
        ConvertStringSecurityDescriptorToSecurityDescriptorW(L"D:P(A;;GA;;;SY)(A;;GA;;;LS)(A;;GA;;;BA)(A;;0x0006;;;IU)", SDDL_REVISION_1, &sa.lpSecurityDescriptor, nullptr);
        mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, 0, sizeof(Shared), SHARED_NAME);
        if (mapping) shared = (Shared *)MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(Shared));
        // A new name for each time: the reader may still hold the pictures of the last one, in another size.
        LONG session = (LONG)(GetTickCount64() & 0x7FFFFFFF);
        wchar_t name[80];
        wsprintfW(name, SHARED_NAME L".%ld", session);
        ULONG64 bytes = (ULONG64)mode.bytes() * 3;
        if (shared) pictures = CreateFileMappingW(INVALID_HANDLE_VALUE, &sa, PAGE_READWRITE, (DWORD)(bytes >> 32), (DWORD)bytes, name);
        if (pictures) picture = (BYTE *)MapViewOfFile(pictures, FILE_MAP_READ, 0, 0, 0);
        if (sa.lpSecurityDescriptor) LocalFree(sa.lpSecurityDescriptor);
        if (!shared) return;
        shared->writtenAt = 0;
        shared->mode = mode;
        InterlockedExchange(&shared->session, session);
        shared->magic = (LONG)Magic;
    }

    HRESULT Run(const Mode *wanted = nullptr)
    {
        if (wanted && !(*wanted == mode)) { Halt(); Hold hold(lock); mode = *wanted; }
        Hold hold(lock);
        if (!queue) return MF_E_SHUTDOWN;
        OpenShared();
        state = 2;
        stop = false;
        if (!thread) thread = CreateThread(nullptr, 0, [](void *p) -> DWORD { ((Stream *)p)->Work(); return 0; }, this, 0, nullptr);
        return thread ? S_OK : E_FAIL;
    }

    void Halt()
    {
        HANDLE t;
        {
            Hold hold(lock);
            stop = true;
            state = 0;
            t = thread;
            thread = nullptr;
        }
        if (t) { SetEvent(wake); WaitForSingleObject(t, 3000); CloseHandle(t); }
        Hold hold(lock);
        for (int i = 0; i < waiting; i++) if (tokens[i]) tokens[i]->Release();
        waiting = 0;
        if (picture) { UnmapViewOfFile(picture); picture = nullptr; }
        if (pictures) { CloseHandle(pictures); pictures = nullptr; }
        if (shared) { UnmapViewOfFile(shared); shared = nullptr; }
        if (mapping) { CloseHandle(mapping); mapping = nullptr; }
    }

    void Close()
    {
        Halt();
        Hold hold(lock);
        if (queue) queue->Shutdown();
        Drop(queue);
        Drop(descriptor);
        Drop(attributes);
    }

    void Work()
    {
        LARGE_INTEGER unit, now;
        QueryPerformanceFrequency(&unit);
        QueryPerformanceCounter(&now);
        LONGLONG step = unit.QuadPart / mode.rate, next = now.QuadPart;
        while (!stop)
        {
            if (shared) InterlockedExchange64(&shared->wantedAt, (LONG64)GetTickCount64());
            QueryPerformanceCounter(&now);
            if (now.QuadPart < next) { Sleep((DWORD)((next - now.QuadPart) * 1000 / unit.QuadPart) + 1); continue; }
            next = now.QuadPart - next > step * 4 ? now.QuadPart + step : next + step;
            IUnknown *token = nullptr;
            bool asked = false;
            {
                Hold hold(lock);
                if (waiting > 0)
                {
                    token = tokens[0];
                    asked = true;
                    for (int i = 1; i < waiting; i++) tokens[i - 1] = tokens[i];
                    waiting--;
                }
            }
            if (!asked) { WaitForSingleObject(wake, 100); continue; }
            Deliver(token);
            if (token) token->Release();
        }
    }

    void Deliver(IUnknown *token)
    {
        IMFSample *sample = nullptr;
        IMFMediaBuffer *buffer = nullptr;
        BYTE *data = nullptr;
        // A 2D buffer, because Windows and apps read video in rows.
        HRESULT hr = MFCreate2DMediaBuffer(mode.width, mode.height, MFVideoFormat_NV12.Data1, FALSE, &buffer);
        IMF2DBuffer *rows = nullptr;
        LONG pitch = 0;
        if (SUCCEEDED(hr)) hr = buffer->QueryInterface(IID_IMF2DBuffer, (void **)&rows);
        if (SUCCEEDED(hr)) hr = rows->Lock2D(&data, &pitch);
        if (SUCCEEDED(hr))
        {
            LONG64 age = shared ? (LONG64)GetTickCount64() - shared->writtenAt : 1000000;
            LONG newest = shared ? shared->newest : 0;
            const BYTE *from = picture && age >= 0 && age < 500 ? picture + (size_t)mode.bytes() * (newest < 0 || newest > 2 ? 0 : newest) : nullptr;
            if (from && pitch == (LONG)mode.width) memcpy(data, from, mode.bytes());
            else for (UINT32 y = 0; y < mode.height * 3 / 2; y++, data += pitch)
                if (from) memcpy(data, from + (size_t)y * mode.width, mode.width);
                else memset(data, y < mode.height ? 16 : 128, mode.width); // black
            rows->Unlock2D();
        }
        Drop(rows);
        if (SUCCEEDED(hr)) hr = buffer->SetCurrentLength(mode.bytes());
        if (SUCCEEDED(hr)) hr = MFCreateSample(&sample);
        if (SUCCEEDED(hr)) hr = sample->AddBuffer(buffer);
        if (SUCCEEDED(hr)) hr = sample->SetSampleTime(MFGetSystemTime());
        if (SUCCEEDED(hr)) hr = sample->SetSampleDuration(10000000 / mode.rate);
        if (SUCCEEDED(hr) && token) hr = sample->SetUnknown(MFSampleExtension_Token, token);
        IMFMediaEventQueue *q = Queue();
        if (q)
        {
            if (SUCCEEDED(hr)) q->QueueEventParamUnk(MEMediaSample, GUID_NULL, S_OK, sample);
            else q->QueueEventParamVar(MEError, GUID_NULL, hr, nullptr);
            q->Release();
        }
        Drop(sample);
        Drop(buffer);
    }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **p) override
    {
        if (!p) return E_POINTER;
        if (id == IID_IUnknown || id == IID_IMFMediaEventGenerator || id == IID_IMFMediaStream || id == IID_Stream2) *p = static_cast<IStream2 *>(this);
        else if (id == __uuidof(IKsControl)) *p = static_cast<IKsControl *>(this);
        else { *p = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    COUNTING
    EVENTS

    HRESULT STDMETHODCALLTYPE GetMediaSource(IMFMediaSource **p) override { Hold hold(lock); if (!queue) return MF_E_SHUTDOWN; *p = source; source->AddRef(); return S_OK; }
    HRESULT STDMETHODCALLTYPE GetStreamDescriptor(IMFStreamDescriptor **p) override { Hold hold(lock); if (!queue) return MF_E_SHUTDOWN; *p = descriptor; descriptor->AddRef(); return S_OK; }
    HRESULT STDMETHODCALLTYPE RequestSample(IUnknown *token) override
    {
        Hold hold(lock);
        if (!queue) return MF_E_SHUTDOWN;
        if (state != 2) return MF_E_INVALIDREQUEST;
        if (waiting == 64) return MF_E_NOTACCEPTING;
        if (token) token->AddRef();
        tokens[waiting++] = token;
        SetEvent(wake);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetStreamState(int s) override
    {
        if (s == 2) return Run();
        if (s == 0) { Halt(); return S_OK; }
        Hold hold(lock);
        if (state != 2) return MF_E_INVALID_STATE_TRANSITION;
        state = 1;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetStreamState(int *s) override { Hold hold(lock); *s = state; return S_OK; }
    HRESULT STDMETHODCALLTYPE KsProperty(PKSPROPERTY, ULONG, void *, ULONG, ULONG *) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    HRESULT STDMETHODCALLTYPE KsMethod(PKSMETHOD, ULONG, void *, ULONG, ULONG *) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    HRESULT STDMETHODCALLTYPE KsEvent(PKSEVENT, ULONG, void *, ULONG, ULONG *) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
};

class Source final : public Counted, public IMFMediaSourceEx, public IMFGetService, public IKsControl
{
public:
    Lock lock;
    IMFMediaEventQueue *queue = nullptr;
    IMFPresentationDescriptor *presentation = nullptr;
    IMFAttributes *attributes = nullptr;
    Stream *stream = nullptr;
    bool announced = false;

    HRESULT Init(IMFAttributes *given)
    {
        HRESULT hr = MFCreateEventQueue(&queue);
        if (SUCCEEDED(hr)) hr = MFCreateAttributes(&attributes, 4);
        if (SUCCEEDED(hr) && given) hr = given->CopyAllItems(attributes);
        stream = new (std::nothrow) Stream();
        if (!stream) return E_OUTOFMEMORY;
        if (SUCCEEDED(hr)) hr = stream->Init(this);
        if (SUCCEEDED(hr)) hr = MFCreatePresentationDescriptor(1, &stream->descriptor, &presentation);
        if (SUCCEEDED(hr)) hr = presentation->SelectStream(0);
        return hr;
    }
    ~Source() override { Shutdown(); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **p) override
    {
        if (!p) return E_POINTER;
        if (id == IID_IUnknown || id == IID_IMFMediaEventGenerator || id == IID_IMFMediaSource || id == __uuidof(IMFMediaSourceEx)) *p = static_cast<IMFMediaSourceEx *>(this);
        else if (id == IID_IMFGetService) *p = static_cast<IMFGetService *>(this);
        else if (id == __uuidof(IKsControl)) *p = static_cast<IKsControl *>(this);
        else { *p = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    COUNTING
    EVENTS

    HRESULT STDMETHODCALLTYPE GetCharacteristics(DWORD *c) override { *c = MFMEDIASOURCE_IS_LIVE; return queue ? S_OK : MF_E_SHUTDOWN; }
    HRESULT STDMETHODCALLTYPE CreatePresentationDescriptor(IMFPresentationDescriptor **p) override { Hold hold(lock); return presentation ? presentation->Clone(p) : MF_E_SHUTDOWN; }
    HRESULT STDMETHODCALLTYPE Start(IMFPresentationDescriptor *wanted, const GUID *format, const PROPVARIANT *) override
    {
        if (!wanted) return E_POINTER;
        if (format && *format != GUID_NULL) return MF_E_UNSUPPORTED_TIME_FORMAT;
        IMFMediaEventQueue *q = Queue();
        if (!q) return MF_E_SHUTDOWN;
        BOOL selected = FALSE;
        IMFStreamDescriptor *sd = nullptr;
        HRESULT hr = wanted->GetStreamDescriptorByIndex(0, &selected, &sd);
        // The size this app has chosen from those on offer.
        IMFMediaTypeHandler *handler = nullptr;
        IMFMediaType *type = nullptr;
        Mode mode = {};
        if (SUCCEEDED(hr) && SUCCEEDED(sd->GetMediaTypeHandler(&handler)) && SUCCEEDED(handler->GetCurrentMediaType(&type)))
        {
            UINT32 n = 0, d = 1;
            MFGetAttributeSize(type, MF_MT_FRAME_SIZE, &mode.width, &mode.height);
            MFGetAttributeRatio(type, MF_MT_FRAME_RATE, &n, &d);
            mode.rate = d ? (n + d / 2) / d : 0;
        }
        Drop(type);
        Drop(handler);
        Drop(sd);
        PROPVARIANT time;
        PropVariantInit(&time);
        time.vt = VT_I8;
        time.hVal.QuadPart = MFGetSystemTime();
        if (SUCCEEDED(hr) && selected)
        {
            hr = q->QueueEventParamUnk(announced ? MEUpdatedStream : MENewStream, GUID_NULL, S_OK, static_cast<IStream2 *>(stream));
            announced = true;
            if (SUCCEEDED(hr)) hr = stream->Run(mode.sound() ? &mode : nullptr);
            if (SUCCEEDED(hr)) hr = stream->QueueEvent(MEStreamStarted, GUID_NULL, S_OK, &time);
        }
        if (SUCCEEDED(hr)) hr = q->QueueEventParamVar(MESourceStarted, GUID_NULL, S_OK, &time);
        q->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE Stop() override
    {
        IMFMediaEventQueue *q = Queue();
        if (!q) return MF_E_SHUTDOWN;
        stream->Halt();
        PROPVARIANT time;
        PropVariantInit(&time);
        time.vt = VT_I8;
        time.hVal.QuadPart = MFGetSystemTime();
        stream->QueueEvent(MEStreamStopped, GUID_NULL, S_OK, &time);
        HRESULT hr = q->QueueEventParamVar(MESourceStopped, GUID_NULL, S_OK, &time);
        q->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE Pause() override { return MF_E_INVALID_STATE_TRANSITION; }
    HRESULT STDMETHODCALLTYPE Shutdown() override
    {
        IMFMediaEventQueue *q;
        Stream *s;
        {
            Hold hold(lock);
            q = queue; queue = nullptr;
            s = stream; stream = nullptr;
            Drop(presentation);
            Drop(attributes);
        }
        if (s) { s->Close(); s->Release(); }
        if (q) { q->Shutdown(); q->Release(); }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetSourceAttributes(IMFAttributes **p) override { Hold hold(lock); if (!attributes) return MF_E_SHUTDOWN; *p = attributes; attributes->AddRef(); return S_OK; }
    HRESULT STDMETHODCALLTYPE GetStreamAttributes(DWORD id, IMFAttributes **p) override
    {
        Hold hold(lock);
        if (!stream) return MF_E_SHUTDOWN;
        if (id != 0) return MF_E_INVALIDSTREAMNUMBER;
        *p = stream->attributes;
        (*p)->AddRef();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE SetD3DManager(IUnknown *) override { return S_OK; } // pictures stay in ordinary memory
    HRESULT STDMETHODCALLTYPE GetService(REFGUID, REFIID, void **p) override { if (p) *p = nullptr; return MF_E_UNSUPPORTED_SERVICE; }
    HRESULT STDMETHODCALLTYPE KsProperty(PKSPROPERTY, ULONG, void *, ULONG, ULONG *) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    HRESULT STDMETHODCALLTYPE KsMethod(PKSMETHOD, ULONG, void *, ULONG, ULONG *) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
    HRESULT STDMETHODCALLTYPE KsEvent(PKSEVENT, ULONG, void *, ULONG, ULONG *) override { return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND); }
};

#define PASS(name, params, args) HRESULT STDMETHODCALLTYPE name params override { return a->name args; }
class Activate final : public Counted, public IMFActivate
{
public:
    IMFAttributes *a = nullptr;
    Source *source = nullptr;
    HRESULT Init() { return MFCreateAttributes(&a, 4); }
    ~Activate() override { Drop(source); Drop(a); }

    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **p) override
    {
        if (!p) return E_POINTER;
        if (id == IID_IUnknown || id == IID_IMFAttributes || id == IID_IMFActivate) { *p = static_cast<IMFActivate *>(this); AddRef(); return S_OK; }
        *p = nullptr;
        return E_NOINTERFACE;
    }
    COUNTING

    HRESULT STDMETHODCALLTYPE ActivateObject(REFIID id, void **p) override
    {
        if (!source)
        {
            Source *s = new (std::nothrow) Source();
            if (!s) return E_OUTOFMEMORY;
            HRESULT hr = s->Init(a);
            if (FAILED(hr)) { s->Release(); return hr; }
            source = s;
        }
        return source->QueryInterface(id, p);
    }
    HRESULT STDMETHODCALLTYPE ShutdownObject() override { if (source) source->Shutdown(); Drop(source); return S_OK; }
    HRESULT STDMETHODCALLTYPE DetachObject() override { Drop(source); return S_OK; }

    PASS(GetItem, (REFGUID k, PROPVARIANT *v), (k, v))
    PASS(GetItemType, (REFGUID k, MF_ATTRIBUTE_TYPE *t), (k, t))
    PASS(CompareItem, (REFGUID k, REFPROPVARIANT v, WINBOOL *r), (k, v, r))
    PASS(Compare, (IMFAttributes *o, MF_ATTRIBUTES_MATCH_TYPE t, WINBOOL *r), (o, t, r))
    PASS(GetUINT32, (REFGUID k, UINT32 *v), (k, v))
    PASS(GetUINT64, (REFGUID k, UINT64 *v), (k, v))
    PASS(GetDouble, (REFGUID k, double *v), (k, v))
    PASS(GetGUID, (REFGUID k, GUID *v), (k, v))
    PASS(GetStringLength, (REFGUID k, UINT32 *n), (k, n))
    PASS(GetString, (REFGUID k, LPWSTR s, UINT32 z, UINT32 *n), (k, s, z, n))
    PASS(GetAllocatedString, (REFGUID k, LPWSTR *s, UINT32 *n), (k, s, n))
    PASS(GetBlobSize, (REFGUID k, UINT32 *n), (k, n))
    PASS(GetBlob, (REFGUID k, UINT8 *b, UINT32 z, UINT32 *n), (k, b, z, n))
    PASS(GetAllocatedBlob, (REFGUID k, UINT8 **b, UINT32 *n), (k, b, n))
    PASS(GetUnknown, (REFGUID k, REFIID i, LPVOID *p), (k, i, p))
    PASS(SetItem, (REFGUID k, REFPROPVARIANT v), (k, v))
    PASS(DeleteItem, (REFGUID k), (k))
    PASS(DeleteAllItems, (), ())
    PASS(SetUINT32, (REFGUID k, UINT32 v), (k, v))
    PASS(SetUINT64, (REFGUID k, UINT64 v), (k, v))
    PASS(SetDouble, (REFGUID k, double v), (k, v))
    PASS(SetGUID, (REFGUID k, REFGUID v), (k, v))
    PASS(SetString, (REFGUID k, LPCWSTR s), (k, s))
    PASS(SetBlob, (REFGUID k, const UINT8 *b, UINT32 n), (k, b, n))
    PASS(SetUnknown, (REFGUID k, IUnknown *u), (k, u))
    PASS(LockStore, (), ())
    PASS(UnlockStore, (), ())
    PASS(GetCount, (UINT32 *n), (n))
    PASS(GetItemByIndex, (UINT32 i, GUID *k, PROPVARIANT *v), (i, k, v))
    PASS(CopyAllItems, (IMFAttributes *to), (to))
};

class Factory final : public Counted, public IClassFactory
{
public:
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void **p) override
    {
        if (id == IID_IUnknown || id == IID_IClassFactory) { *p = static_cast<IClassFactory *>(this); AddRef(); return S_OK; }
        *p = nullptr;
        return E_NOINTERFACE;
    }
    COUNTING
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown *outer, REFIID id, void **p) override
    {
        if (outer) return CLASS_E_NOAGGREGATION;
        Activate *x = new (std::nothrow) Activate();
        if (!x) return E_OUTOFMEMORY;
        HRESULT hr = x->Init();
        if (SUCCEEDED(hr)) hr = x->QueryInterface(id, p);
        x->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(WINBOOL on) override { if (on) InterlockedIncrement(&g_objects); else InterlockedDecrement(&g_objects); return S_OK; }
};

extern "C" __declspec(dllexport) HRESULT STDMETHODCALLTYPE DllGetClassObject(REFCLSID c, REFIID id, void **p)
{
    if (c != CLSID_MultiMicCamera) return CLASS_E_CLASSNOTAVAILABLE;
    Factory *f = new (std::nothrow) Factory();
    if (!f) return E_OUTOFMEMORY;
    HRESULT hr = f->QueryInterface(id, p);
    f->Release();
    return hr;
}
extern "C" __declspec(dllexport) HRESULT STDMETHODCALLTYPE DllCanUnloadNow() { return g_objects == 0 ? S_OK : S_FALSE; }
extern "C" BOOL WINAPI DllMain(HINSTANCE h, DWORD why, void *) { if (why == DLL_PROCESS_ATTACH) { g_module = h; DisableThreadLibraryCalls(h); } return TRUE; }
