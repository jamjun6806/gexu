#include "ViewThread.h"
#include <atomic>
#include <memory>
#include <mutex>
#include <unordered_map>

namespace organizer {
namespace {
struct binding {
    HWND target{};
    IStream* stream{};
    HRESULT (*bind)(IShellView*){};
    std::atomic<HRESULT> result{E_PENDING};
    ~binding() {
        // An expired request has not consumed its normal marshal packet.
        if (stream) { CoReleaseMarshalData(stream); stream->Release(); }
    }
};
std::mutex gate;
std::unordered_map<ULONG_PTR, std::shared_ptr<binding>> requests;
std::atomic<ULONG_PTR> next_token{1};
std::atomic<UINT> bind_message{};
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
std::atomic<bool> paused{};
#endif

LRESULT CALLBACK rendezvous(int code, WPARAM w, LPARAM l) {
    if (code >= 0 && l) {
        try {
            const auto* message = reinterpret_cast<const CWPSTRUCT*>(l);
            if (message->message == bind_message.load()) {
                std::shared_ptr<binding> request;
                IStream* stream{};
                {
                    std::lock_guard lock(gate);
                    auto found = requests.find(message->wParam);
                    if (found != requests.end() && found->second->target == message->hwnd) {
                        request = found->second;
                        stream = request->stream; request->stream = nullptr;
                    }
                }
                if (stream) {
                    IShellView* view{};
                    auto result = CoGetInterfaceAndReleaseStream(stream, IID_IShellView, reinterpret_cast<void**>(&view));
                    if (SUCCEEDED(result)) {
                        try { result = request->bind(view); } catch (...) { result = E_FAIL; }
                        view->Release();
                    }
                    request->result.store(result, std::memory_order_release);
                }
            }
        } catch (...) { /* No C++ exception may escape an Explorer callback. */ }
    }
    return CallNextHookEx(nullptr, code, w, l);
}
}

HRESULT on_view_thread(HINSTANCE module, IShellView* view, HRESULT (*bind)(IShellView*)) {
    if (!view || !bind) return E_INVALIDARG;
    auto message = RegisterWindowMessageW(L"Gexu.NativeDesktop.BindView.v10");
    if (!message) return HRESULT_FROM_WIN32(GetLastError());
    bind_message.store(message);
    HWND target{}; auto result = view->GetWindow(&target);
    if (FAILED(result)) return result;
    DWORD pid{}; auto thread = GetWindowThreadProcessId(target, &pid);
    if (!thread || pid != GetCurrentProcessId()) return E_NOINTERFACE;
    if (thread == GetCurrentThreadId()) return bind(view);

    auto request = std::make_shared<binding>(); request->target = target; request->bind = bind;
    result = CoMarshalInterThreadInterfaceInStream(IID_IShellView, view, &request->stream);
    if (FAILED(result)) return result;
    HMODULE pinned{};
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&rendezvous), &pinned)) return HRESULT_FROM_WIN32(GetLastError());
    auto token = next_token.fetch_add(1);
    { std::lock_guard lock(gate); requests.emplace(token, request); }
    // Exact in-process view thread only; removed before returning, including timeout.
    auto hook = SetWindowsHookExW(WH_CALLWNDPROC, rendezvous, module, thread);
    if (hook) {
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
        auto until = GetTickCount64() + 1000;
        while (paused.load() && GetTickCount64() < until) Sleep(1);
#endif
        DWORD_PTR ignored{};
        SendMessageTimeoutW(target, message, token, 0, SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, 1500, &ignored);
        UnhookWindowsHookEx(hook);
        result = request->result.load(std::memory_order_acquire);
        if (result == E_PENDING) result = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    } else result = HRESULT_FROM_WIN32(GetLastError());
    { std::lock_guard lock(gate); requests.erase(token); }
    return result;
}
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
unsigned pending_view_bindings() { std::lock_guard lock(gate); return static_cast<unsigned>(requests.size()); }
void pause_view_binding(bool pause) { paused.store(pause); }
#endif
}
