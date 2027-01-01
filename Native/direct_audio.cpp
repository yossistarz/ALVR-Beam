#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <wrl.h>
#include <algorithm>
#include <array>
#include <new>

using namespace Microsoft::WRL;

namespace {
// LLVM-MinGW supplies ComPtr but not WRL RuntimeClass. This callback is agile:
// it owns only a kernel event, including after a timed-out activation.
class Activation final : public IActivateAudioInterfaceCompletionHandler, public IAgileObject {
    LONG references = 1;
public:
    HANDLE ready = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    ~Activation() { if (ready) CloseHandle(ready); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void **out) override {
        if (!out) return E_POINTER;
        if (iid == __uuidof(IUnknown) || iid == __uuidof(IActivateAudioInterfaceCompletionHandler))
            *out = static_cast<IActivateAudioInterfaceCompletionHandler *>(this);
        else if (iid == __uuidof(IAgileObject)) *out = static_cast<IAgileObject *>(this);
        else { *out = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&references); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG count = InterlockedDecrement(&references);
        if (!count) delete this;
        return count;
    }
    HRESULT STDMETHODCALLTYPE ActivateCompleted(IActivateAudioInterfaceAsyncOperation *) override {
        SetEvent(ready);
        return S_OK;
    }
};

// With a microphone return, exclude the companion's VB-CABLE playback as well.
HRESULT activate(IAudioClient **client, DWORD excluded) {
    ComPtr<Activation> receiver;
    receiver.Attach(new (std::nothrow) Activation());
    if (!receiver || !receiver->ready) return E_OUTOFMEMORY;
    AUDIOCLIENT_ACTIVATION_PARAMS params{};
    params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    params.ProcessLoopbackParams = {excluded, PROCESS_LOOPBACK_MODE_EXCLUDE_TARGET_PROCESS_TREE};
    PROPVARIANT value{};
    value.vt = VT_BLOB;
    value.blob = {sizeof(params), reinterpret_cast<BYTE *>(&params)};
    ComPtr<IActivateAudioInterfaceAsyncOperation> operation;
    HRESULT hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient),
                                            &value, receiver.Get(), &operation);
    if (FAILED(hr)) return hr;
    if (WaitForSingleObject(receiver->ready, 5000) != WAIT_OBJECT_0) return E_FAIL;
    ComPtr<IUnknown> result;
    HRESULT status;
    hr = operation->GetActivateResult(&status, &result);
    if (FAILED(hr)) return hr;
    if (FAILED(status)) return status;
    return result.CopyTo(client);
}

bool send(HANDLE pipe, const BYTE *data, DWORD length) {
    while (length > 0) {
        DWORD written = 0;
        if (!WriteFile(pipe, data, length, &written, nullptr) || !written) return false;
        data += written;
        length -= written;
    }
    return true;
}

int capture(HANDLE pipe, HANDLE wake, DWORD excluded) {
    ComPtr<IAudioClient> client;
    if (FAILED(activate(&client, excluded))) return 2;
    WAVEFORMATEX format{WAVE_FORMAT_PCM, 2, 48000, 192000, 4, 16, 0};
    if (FAILED(client->Initialize(AUDCLNT_SHAREMODE_SHARED,
            AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
            0, 0, &format, nullptr)) || FAILED(client->SetEventHandle(wake))) return 3;
    ComPtr<IAudioCaptureClient> stream;
    if (FAILED(client->GetService(IID_PPV_ARGS(&stream))) || FAILED(client->Start())) return 4;
    std::array<BYTE, 512 * 4> silence{};
    for (;;) {
        DWORD wait = WaitForSingleObject(wake, 250);
        if (wait == WAIT_TIMEOUT) {
            if (!send(pipe, silence.data(), sizeof(silence))) return 0;
            continue;
        }
        if (wait != WAIT_OBJECT_0) return 5;
        for (;;) {
            UINT32 frames = 0;
            BYTE *data = nullptr;
            DWORD flags = 0;
            HRESULT hr = stream->GetBuffer(&data, &frames, &flags, nullptr, nullptr);
            if (hr == AUDCLNT_S_BUFFER_EMPTY) break;
            if (FAILED(hr)) return 6;
            DWORD bytes = frames * format.nBlockAlign;
            bool ok = true;
            if (flags & AUDCLNT_BUFFERFLAGS_SILENT) {
                while (bytes && ok) {
                    DWORD chunk = (std::min)(bytes, static_cast<DWORD>(silence.size()));
                    ok = send(pipe, silence.data(), chunk);
                    bytes -= chunk;
                }
            } else {
                ok = send(pipe, data, bytes);
            }
            if (FAILED(stream->ReleaseBuffer(frames))) return 7;
            if (!ok) return 0;
        }
    }
}
}

int main(int argc, char **argv) {
    DWORD excluded = argc == 2 ? strtoul(argv[1], nullptr, 10) : GetCurrentProcessId();
    if (!excluded || argc > 2) return 1;
    HANDLE pipe = GetStdHandle(STD_OUTPUT_HANDLE);
    if (GetFileType(pipe) != FILE_TYPE_PIPE || FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return 1;
    HANDLE wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    int status = wake ? capture(pipe, wake, excluded) : 1;
    if (wake) CloseHandle(wake);
    CoUninitialize();
    return status;
}
