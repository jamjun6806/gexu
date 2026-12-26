#include "Protocol.h"
#include "DesktopProjection.h"
#include "ViewThread.h"
#include <commctrl.h>
#include <servprov.h>
#include <exdisp.h>
#include <shlwapi.h>
#include <atomic>
#include <cstring>


namespace organizer {
static HINSTANCE module;
static std::atomic<long> references{};
struct broker;
struct broker_call { broker* value; explicit broker_call(broker*); ~broker_call(); };
static broker* active{};
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
static void (WINAPI* mutation_probe)(HWND);
static void probe_mutation(HWND window) { if (mutation_probe) mutation_probe(window); }
#else
static void probe_mutation(HWND) {}
#endif
static thread_local unsigned bind_stage{};
static LRESULT CALLBACK broker_proc(HWND, UINT, WPARAM, LPARAM);
static LRESULT CALLBACK icon_proc(HWND, UINT, WPARAM, LPARAM, UINT_PTR, DWORD_PTR);
static LRESULT CALLBACK view_proc(HWND, UINT, WPARAM, LPARAM, UINT_PTR, DWORD_PTR);
static LRESULT CALLBACK edit_proc(HWND, UINT, WPARAM, LPARAM, UINT_PTR, DWORD_PTR);


struct broker {
    desktop_projection projection;
    HWND window{}, icons{}, view{}, editor{};
    unsigned shell_calls{};
    HANDLE owner{}; DWORD owner_pid{}; HWINEVENTHOOK hook{}; bool pending{}, dirty{}, syncing{}, closing{};
    int filtered_count{-1};
    DWORD scan_started{}, scan_finished{};
    std::unordered_set<std::wstring> groups;
    bool has_groups{};
    unsigned active_calls{}; bool retired{};
    broker() { ++references; }
    ~broker() { if (editor) RemoveWindowSubclass(editor, edit_proc, 1); if (icons) RemoveWindowSubclass(icons, icon_proc, 1); if (view) RemoveWindowSubclass(view, view_proc, 1); if (hook) UnhookWinEvent(hook); if (owner) CloseHandle(owner); --references; }
    void remember_count() { if (icons) filtered_count = ListView_GetItemCount(icons); }
    HRESULT sync() {
        if (syncing) return S_OK;
        if (editing_label()) { dirty = true; pending = true; return E_PENDING; }
        syncing = true; HRESULT result = E_FAIL;
        scan_started = GetTickCount();
        try { result = projection.refresh(); } catch (...) { syncing = false; throw; }
        scan_finished = GetTickCount(); syncing = false; dirty = FAILED(result); if (SUCCEEDED(result) && !retired) remember_count();
        if (icons && !retired) InvalidateRect(icons, nullptr, FALSE); return retired ? E_ABORT : result;
    }
    HRESULT restore_guarded() {
        if (syncing || retired || editing_label()) return E_PENDING;
        syncing = true; scan_started = GetTickCount(); HRESULT result;
        try { result = projection.restore(); } catch (...) { syncing = false; throw; }
        scan_finished = GetTickCount(); syncing = false;
        if (!retired) { dirty = FAILED(result); if (SUCCEEDED(result)) { has_groups = false; groups.clear(); remember_count(); } if (icons) InvalidateRect(icons, nullptr, FALSE); }
        return retired ? E_ABORT : result;
    }
    bool owner_alive() const { return owner && WaitForSingleObject(owner, 0) == WAIT_TIMEOUT; }
    bool editing_label() const { return shell_calls || (icons && ListView_GetEditControl(icons) != nullptr); }
    void watch_editor() {
        auto edit = icons ? ListView_GetEditControl(icons) : nullptr;
        if (edit == editor) return;
        if (editor) RemoveWindowSubclass(editor, edit_proc, 1);
        editor = edit && SetWindowSubclass(edit, edit_proc, 1, reinterpret_cast<DWORD_PTR>(this)) ? edit : nullptr;
    }
    void queue_sync() {
        dirty = true;
        if (!pending) { pending = true; PostMessageW(window, WM_APP+1, 0, 0); }
    }
    HRESULT bind(IShellView* view) {
        auto result = projection.bind(view); bind_stage = projection.bind_stage; if (FAILED(result)) return result;
        bind_stage = 7;
        this->view = projection.view_window();
        icons = FindWindowExW(this->view, nullptr, L"SysListView32", nullptr);
        if (!icons || GetWindowThreadProcessId(icons, nullptr) != GetCurrentThreadId()) return E_NOINTERFACE;
        bind_stage = 8;
        if (!SetWindowSubclass(icons, icon_proc, 1, reinterpret_cast<DWORD_PTR>(this))) return E_FAIL;
        if (!SetWindowSubclass(this->view, view_proc, 1, reinterpret_cast<DWORD_PTR>(this))) return E_FAIL;
        remember_count();
        WNDCLASSEXW type{sizeof(type)}; type.lpfnWndProc = broker_proc; type.hInstance = module; type.lpszClassName = broker_class;
        if (!RegisterClassExW(&type) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) return HRESULT_FROM_WIN32(GetLastError());
        bind_stage = 9;
        window = CreateWindowExW(0, broker_class, L"", 0, 0,0,0,0, HWND_MESSAGE, nullptr, module, this);
        if (!window) return HRESULT_FROM_WIN32(GetLastError());
        SetTimer(window, 1, 500, nullptr);
        return S_OK;
    }
    LRESULT receive(const COPYDATASTRUCT* data) {
        if (!data || data->dwData != protocol_magic || !data->lpData || data->cbData < sizeof(request) || data->cbData > 4*1024*1024) return invalid;
        request message{}; memcpy(&message, data->lpData, sizeof(message));
        if (message.version != 1 || message.count > 4096) return invalid;
        auto operation = static_cast<command>(message.operation);
        if (operation == command::capabilities) return ok;
        if (syncing || retired || editing_label()) return busy; // Do not mutate Shell's model during inline rename.
        if (owner_alive() && owner_pid != message.owner_pid) return busy;
        if (operation == command::restore || operation == command::shutdown) {
            auto result = restore_guarded();
            if (SUCCEEDED(result) && operation == command::shutdown) {
                if (owner) CloseHandle(owner); owner = nullptr; owner_pid = 0;
                closing = true;
            }
            return SUCCEEDED(result) ? ok : failed;
        }
        if (operation != command::reconcile || !message.owner_pid) return invalid;
        const auto* cursor = static_cast<const BYTE*>(data->lpData) + sizeof(request);
        size_t remaining = data->cbData - sizeof(request); std::unordered_set<std::wstring> desired;
        for (uint32_t i=0; i<message.count; ++i) {
            if (remaining < sizeof(uint32_t)) return invalid;
            uint32_t length{}; memcpy(&length, cursor, sizeof(length)); cursor += sizeof(length); remaining -= sizeof(length);
            if (!length || length > 4096 || length > remaining/sizeof(wchar_t)) return invalid;
            std::wstring id(reinterpret_cast<const wchar_t*>(cursor), length);
            if (!id.starts_with(L"file:") && !id.starts_with(L"shell:") && !id.starts_with(L"path:")) return invalid;
            desired.insert(std::move(id)); cursor += length*sizeof(wchar_t); remaining -= length*sizeof(wchar_t);
        }
        if (remaining) return invalid;
        if (!owner || owner_pid != message.owner_pid || !owner_alive()) {
            if (owner && FAILED(restore_guarded())) return failed;
            if (owner) CloseHandle(owner);
            owner = OpenProcess(SYNCHRONIZE, FALSE, message.owner_pid); owner_pid = message.owner_pid;
            if (!owner) return failed;
        }
        if (has_groups && desired == groups && !dirty && !pending && icons && ListView_GetItemCount(icons) == filtered_count) return ok;
        const bool unchanged_view = has_groups && !dirty && !pending && icons && ListView_GetItemCount(icons) == filtered_count;
        syncing = true; scan_started = GetTickCount();
        HRESULT result;
        try { probe_mutation(window); result = retired ? E_ABORT : projection.reconcile(desired, unchanged_view); } catch (...) { syncing = false; throw; }
        scan_finished = GetTickCount(); syncing = false; dirty = FAILED(result);
        if (SUCCEEDED(result) && !retired) { remember_count(); groups = std::move(desired); has_groups = true; pending = false; }
        if (icons && !retired) {
            InvalidateRect(icons, nullptr, FALSE);
            // A successful reply is a presentation handoff: paint the filtered native
            // view before the app reveals newly grouped items. No message pumping.
            if (SUCCEEDED(result)) UpdateWindow(icons);
        }
       
        return SUCCEEDED(result) && !retired ? ok : failed;
    }
};
broker_call::broker_call(broker* instance) : value(instance) { ++value->active_calls; }
broker_call::~broker_call() { if (!--value->active_calls && value->retired) delete value; }
static LRESULT CALLBACK icon_proc(HWND window, UINT message, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data) {
    auto self = reinterpret_cast<broker*>(data);
    broker_call lifetime(self);
    try {
        if (message == WM_NCDESTROY) {
            RemoveWindowSubclass(window, icon_proc, id); self->icons = nullptr;
        } else if (message == WM_PAINT && self->owner_alive()) {
            // Reentrant paint during a model mutation waits for its invalidated final frame.
            if (self->syncing) { ValidateRect(window, nullptr); return 0; }
            if (self->dirty || self->pending || ListView_GetItemCount(window) != self->filtered_count) {
                // Preserve the last filtered frame while Shell is editing or
                // rebuilding. Never mutate its model inside a paint callback.
                self->queue_sync(); ValidateRect(window, nullptr); return 0;
            }
        } else if (message == LVM_SETITEMCOUNT && !self->syncing) self->dirty = true;
    } catch (...) { self->dirty = true; }
    if (self->retired || !IsWindow(window)) return 0;
    const bool context_menu = message == WM_CONTEXTMENU || message == WM_RBUTTONDOWN || message == WM_RBUTTONUP;
    if (context_menu) ++self->shell_calls;
    auto result = DefSubclassProc(window, message, w, l);
    if (context_menu && !--self->shell_calls && self->pending && self->window) PostMessageW(self->window, WM_APP+1, 0, 0);
    return result;
}
static LRESULT CALLBACK view_proc(HWND window, UINT message, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data) {
    auto self = reinterpret_cast<broker*>(data); broker_call lifetime(self);
    if (message == WM_NCDESTROY) { RemoveWindowSubclass(window, view_proc, id); self->view = nullptr; }
    const auto notice = message == WM_NOTIFY && l ? reinterpret_cast<NMHDR*>(l) : nullptr;
    const bool rename = notice && notice->hwndFrom == self->icons &&
        (notice->code == LVN_BEGINLABELEDITW || notice->code == LVN_ENDLABELEDITW ||
         notice->code == LVN_BEGINLABELEDITA || notice->code == LVN_ENDLABELEDITA);
    // Native Shell opens its icon menu from NM_RCLICK, without WM_CONTEXTMENU.
    const bool right_click = notice && notice->hwndFrom == self->icons &&
        (notice->code == NM_RCLICK || notice->code == NM_RDBLCLK);
    const bool shell_call = rename || right_click || message == WM_CONTEXTMENU || message == WM_INITMENUPOPUP;
    if (shell_call) ++self->shell_calls;
    if (rename) self->watch_editor();
    auto result = DefSubclassProc(window, message, w, l);
    if (rename && !self->retired) self->watch_editor();
    if (shell_call && !--self->shell_calls && self->pending && self->window) PostMessageW(self->window, WM_APP+1, 0, 0);
    return result;
}
static LRESULT CALLBACK edit_proc(HWND window, UINT message, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data) {
    auto self = reinterpret_cast<broker*>(data); broker_call lifetime(self);
    const bool destroyed = message == WM_NCDESTROY;
    if (destroyed) { RemoveWindowSubclass(window, edit_proc, id); self->editor = nullptr; }
    auto result = DefSubclassProc(window, message, w, l);
    // The end-label notification can run a nested message loop before Shell has
    // destroyed its editor. Wake again at destruction, without a polling delay.
    if (destroyed && !self->retired && self->window && (self->dirty || self->pending))
        PostMessageW(self->window, WM_APP+1, 0, 0);
    return result;
}
static void CALLBACK changed(HWINEVENTHOOK, DWORD event, HWND window, LONG, LONG child, DWORD, DWORD time) {
    if (event != EVENT_OBJECT_CREATE && event != EVENT_OBJECT_DESTROY && event != EVENT_OBJECT_REORDER && event != EVENT_OBJECT_NAMECHANGE) return;
    auto self = active;
    if (!self || self->retired || self->icons != window || self->pending || self->syncing || !self->owner_alive() || (!child && event != EVENT_OBJECT_REORDER)) return;
    broker_call lifetime(self);
    // A name change does not alter file identity or grouping. Scanning/removing
    // Shell items from WM_PAINT here can reenter its in-progress rename handler.
    // Structural changes still use count/dirty tracking and explicit reconciliation.
    if (event == EVENT_OBJECT_NAMECHANGE && ListView_GetItemCount(window) == self->filtered_count) return;
    if (ListView_GetItemCount(window) == self->filtered_count &&
        ((event != EVENT_OBJECT_NAMECHANGE && static_cast<LONG>(time - self->scan_started) <= 0) ||
         ((event == EVENT_OBJECT_CREATE || event == EVENT_OBJECT_DESTROY) && static_cast<LONG>(time - self->scan_finished) <= 0))) return;
    if (self->retired) return;
    self->dirty = true;
    self->pending = true; PostMessageW(self->window, WM_APP+1, 0, 0);
}
static LRESULT CALLBACK broker_proc(HWND window, UINT message, WPARAM w, LPARAM l) {
    auto self = reinterpret_cast<broker*>(GetWindowLongPtrW(window, GWLP_USERDATA));
    if (message == WM_NCCREATE) { self = static_cast<broker*>(reinterpret_cast<CREATESTRUCTW*>(l)->lpCreateParams); SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self)); }
    if (!self) return DefWindowProcW(window,message,w,l);
    broker_call lifetime(self);
    try {
        if (message == WM_COPYDATA) {
            auto result = self->receive(reinterpret_cast<const COPYDATASTRUCT*>(l));
            if (result == ok && self->closing && !self->retired) DestroyWindow(window);
            return result;
        }
        if (message == WM_TIMER && self->owner && !self->owner_alive()) {
            if (!self->syncing && !self->editing_label() && SUCCEEDED(self->restore_guarded()) && !self->retired) DestroyWindow(window); return 0;
        }
        if (message == WM_APP+1 || (message == WM_TIMER && (self->dirty || self->pending))) {
            if (self->editing_label()) return 0;
            auto needed = self->dirty || self->pending; self->pending = false;
            if (needed && self->owner_alive()) self->sync(); return 0;
        }
        if (message == WM_CLOSE) {
            if (!self->syncing && !self->owner_alive() && SUCCEEDED(self->restore_guarded()) && !self->retired) DestroyWindow(window); return 0;
        }
        if (message == WM_NCDESTROY) {
            KillTimer(window,1); if (active == self) active = nullptr; SetWindowLongPtrW(window,GWLP_USERDATA,0);
            self->retired = true; self->window = nullptr; UnregisterClassW(broker_class,module); return 0;
        }
    } catch (...) { return failed; }
    return DefWindowProcW(window,message,w,l);
}
static HRESULT start_broker(IShellView* view) {
    if (active) return S_OK;
    auto instance = new broker(); broker_call lifetime(instance); auto result = instance->bind(view);
    if (FAILED(result) || instance->retired) { instance->retired = true; return FAILED(result) ? result : E_ABORT; }
    active = instance;
    HMODULE pinned{}; GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_PIN,
        reinterpret_cast<LPCWSTR>(&broker_proc), &pinned); // Registered window callbacks live until Explorer exits.
    instance->hook = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_NAMECHANGE, nullptr, changed, GetCurrentProcessId(), 0, WINEVENT_OUTOFCONTEXT);
    return S_OK;
}
static HRESULT desktop_view(IShellView** result) {
    com_ptr<IShellWindows> windows;
    auto status = CoCreateInstance(CLSID_ShellWindows,nullptr,CLSCTX_LOCAL_SERVER,IID_IShellWindows,reinterpret_cast<void**>(windows.put()));
    if (FAILED(status)) return status;
    VARIANT location{},root{}; location.vt = VT_I4; location.lVal = 0;
    long handle{}; com_ptr<IDispatch> dispatch;
    status = windows->FindWindowSW(&location,&root,SWC_DESKTOP,&handle,SWFO_NEEDDISPATCH,dispatch.put());
    com_ptr<IServiceProvider> services; com_ptr<IShellBrowser> browser;
    if (SUCCEEDED(status) && dispatch) status = dispatch->QueryInterface(IID_IServiceProvider,reinterpret_cast<void**>(services.put()));
    if (SUCCEEDED(status) && services) status = services->QueryService(SID_STopLevelBrowser,IID_IShellBrowser,reinterpret_cast<void**>(browser.put()));
    return SUCCEEDED(status) && browser ? browser->QueryActiveShellView(result) : E_NOINTERFACE;
}
static UINT bootstrap_message(bool private_view) {
    static const auto live = RegisterWindowMessageW(L"Gexu.NativeDesktop.Bootstrap.v10");
    static const auto test = RegisterWindowMessageW(L"Gexu.NativeDesktop.PrivateBootstrap.v10");
    return private_view ? test : live;
}
struct pending_bootstrap { HWND target; ULONG_PTR token; bool test; };
static LRESULT CALLBACK bootstrap_dispatch(HWND window, UINT message, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data) {
    auto request = reinterpret_cast<pending_bootstrap*>(data);
    if (message == WM_APP+5) {
        if (reinterpret_cast<ULONG_PTR>(GetPropW(request->target, L"Gexu.NativeDesktop.InitToken.v10")) == request->token) {
            HRESULT status = E_FAIL;
            try {
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
                if (request->test) {
                    auto view = reinterpret_cast<IShellView*>(GetPropW(request->target, L"Gexu.PrivateTest.View"));
                    status = view ? start_broker(view) : E_NOINTERFACE;
                } else
#endif
                {
                    com_ptr<IShellView> view; HWND target{};
                    bind_stage = 100;
                    status = desktop_view(view.put());
                    if (SUCCEEDED(status)) { bind_stage = 101; status = view->GetWindow(&target); }
                    if (SUCCEEDED(status) && (target != request->target || GetWindowThreadProcessId(target, nullptr) != GetCurrentThreadId())) status = E_UNEXPECTED;
                    if (SUCCEEDED(status)) status = start_broker(view.value);
                }
            } catch (...) { status = E_FAIL; }
            if (reinterpret_cast<ULONG_PTR>(GetPropW(request->target, L"Gexu.NativeDesktop.InitToken.v10")) == request->token) {
                SetPropW(request->target, L"Gexu.NativeDesktop.InitStage.v10", reinterpret_cast<HANDLE>(static_cast<ULONG_PTR>(bind_stage)));
                SetPropW(request->target, L"Gexu.NativeDesktop.InitStatus.v10", reinterpret_cast<HANDLE>(static_cast<ULONG_PTR>(static_cast<DWORD>(status)) + 1));
            }
        }
        DestroyWindow(window); return 0;
    }
    if (message == WM_NCDESTROY) { RemoveWindowSubclass(window, bootstrap_dispatch, id); delete request; }
    return DefSubclassProc(window, message, w, l);
}
static LRESULT CALLBACK bootstrap_proc(int code, WPARAM w, LPARAM l) {
    if (code >= 0 && l) {
        auto message = reinterpret_cast<const CWPSTRUCT*>(l);
        bool production = message->message == bootstrap_message(false);
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
        bool test = message->message == bootstrap_message(true);
#else
        bool test = false;
#endif
        if ((production || test) && message->wParam == protocol_magic) {
            try {
                HMODULE pinned{};
                GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                    reinterpret_cast<LPCWSTR>(&bootstrap_proc), &pinned);
                // COM cannot make outgoing calls from a SendMessage hook (RPC_E_CANTCALLOUT_ININPUTSYNCCALL).
                // Post to a temporary window on this thread, then let the synchronous hook return.
                auto request = new pending_bootstrap{message->hwnd, static_cast<ULONG_PTR>(message->lParam), test};
                auto dispatch = CreateWindowExW(0, L"STATIC", L"", 0, 0,0,0,0, HWND_MESSAGE, nullptr, module, nullptr);
                if (!dispatch || !SetWindowSubclass(dispatch, bootstrap_dispatch, 1, reinterpret_cast<DWORD_PTR>(request))) {
                    if (dispatch) DestroyWindow(dispatch); delete request;
                } else if (!PostMessageW(dispatch, WM_APP+5, 0, 0)) {
                    DestroyWindow(dispatch);
                }
            } catch (...) { /* Failure leaves every native icon in its original view. */ }
        }
    }
    return CallNextHookEx(nullptr, code, w, l);
}
static HRESULT bootstrap(HWND target, bool private_view = false, unsigned* stage = nullptr) {
    DWORD pid{}, shell_pid{};
    auto thread = GetWindowThreadProcessId(target, &pid);
    GetWindowThreadProcessId(GetShellWindow(), &shell_pid);
    wchar_t name[64]{}; GetClassNameW(target, name, 64);
    if (!thread || (!private_view && pid != shell_pid) || wcscmp(name, L"SHELLDLL_DefView") ||
        !FindWindowExW(target, nullptr, L"SysListView32", nullptr)) return E_INVALIDARG;
    auto message = bootstrap_message(private_view);
    if (!message) return HRESULT_FROM_WIN32(GetLastError());
    RemovePropW(target, L"Gexu.NativeDesktop.InitStatus.v10"); RemovePropW(target, L"Gexu.NativeDesktop.InitStage.v10");
    auto token = (static_cast<ULONG_PTR>(GetCurrentProcessId()) << 32) ^ GetTickCount64();
    if (!SetPropW(target, L"Gexu.NativeDesktop.InitToken.v10", reinterpret_cast<HANDLE>(token))) return HRESULT_FROM_WIN32(GetLastError());
    constexpr ULONG_PTR pending = static_cast<ULONG_PTR>(static_cast<DWORD>(E_PENDING)) + 1;
    SetPropW(target, L"Gexu.NativeDesktop.InitStatus.v10", reinterpret_cast<HANDLE>(pending));
    auto hook = SetWindowsHookExW(WH_CALLWNDPROC, bootstrap_proc, module, thread);
    if (!hook) { auto error = GetLastError(); RemovePropW(target, L"Gexu.NativeDesktop.InitToken.v10"); return HRESULT_FROM_WIN32(error); }
    DWORD_PTR ignored{};
    auto deadline = GetTickCount64() + 1500;
    auto sent = SendMessageTimeoutW(target, message, protocol_magic, static_cast<LPARAM>(token), SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT, 1500, &ignored);
    auto error = GetLastError();
    auto removed = UnhookWindowsHookEx(hook);
    auto unhook_error = removed ? ERROR_SUCCESS : GetLastError();
    while (sent && reinterpret_cast<ULONG_PTR>(GetPropW(target, L"Gexu.NativeDesktop.InitStatus.v10")) == pending && GetTickCount64() < deadline) Sleep(5);
    auto status_value = reinterpret_cast<ULONG_PTR>(RemovePropW(target, L"Gexu.NativeDesktop.InitStatus.v10"));
    auto stage_value = reinterpret_cast<ULONG_PTR>(RemovePropW(target, L"Gexu.NativeDesktop.InitStage.v10"));
    if (stage) *stage = static_cast<unsigned>(stage_value);
    RemovePropW(target, L"Gexu.NativeDesktop.InitToken.v10");
    if (!removed) return HRESULT_FROM_WIN32(unhook_error);
    if (!sent) return HRESULT_FROM_WIN32(error ? error : ERROR_TIMEOUT);
    if (status_value == pending) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    auto window = FindWindowExW(HWND_MESSAGE, nullptr, broker_class, nullptr);
    DWORD owner{}; if (window) GetWindowThreadProcessId(window, &owner);
    return owner == pid ? S_OK : status_value ? static_cast<HRESULT>(static_cast<DWORD>(status_value - 1)) : E_NOINTERFACE;
}
static void launch_panel() {
    wchar_t executable[32768]{}, data[32768]{}; DWORD size=sizeof(executable);
    if (RegGetValueW(HKEY_CURRENT_USER,L"Software\\Gexu\\NativeBridge",L"Application",RRF_RT_REG_SZ,nullptr,executable,&size) != ERROR_SUCCESS) return;
    size=sizeof(data); RegGetValueW(HKEY_CURRENT_USER,L"Software\\Gexu\\NativeBridge",L"DataDirectory",RRF_RT_REG_SZ,nullptr,data,&size);
    std::wstring args=L"--new-panel --data-dir \""; args += data; args += L"\"";
    ShellExecuteW(nullptr,L"open",executable,args.c_str(),nullptr,SW_SHOWNORMAL);
}
class menu_handler final : public IContextMenu, public IShellExtInit {
    std::atomic<ULONG> count_{1};
public:
    menu_handler() { ++references; } ~menu_handler() { --references; }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** value) override {
        if (!value) return E_POINTER; *value=nullptr;
        if (iid==IID_IUnknown || iid==IID_IContextMenu) *value=static_cast<IContextMenu*>(this);
        else if(iid==IID_IShellExtInit) *value=static_cast<IShellExtInit*>(this);
        else return E_NOINTERFACE;
        AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++count_; }
    ULONG STDMETHODCALLTYPE Release() override { auto value=--count_; if(!value) delete this; return value; }
    HRESULT STDMETHODCALLTYPE Initialize(PCIDLIST_ABSOLUTE, IDataObject*, HKEY) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE QueryContextMenu(HMENU menu, UINT index, UINT first, UINT, UINT flags) override {
        if(flags & CMF_DEFAULTONLY) return MAKE_HRESULT(SEVERITY_SUCCESS,0,0);
        if(!InsertMenuW(menu,index,MF_BYPOSITION|MF_STRING,first,L"新建分区")) return HRESULT_FROM_WIN32(GetLastError());
        return MAKE_HRESULT(SEVERITY_SUCCESS,0,1);
    }
    HRESULT STDMETHODCALLTYPE InvokeCommand(CMINVOKECOMMANDINFO* info) override {
        if(!info || HIWORD(info->lpVerb) || LOWORD(info->lpVerb)) return E_INVALIDARG;
        launch_panel(); return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetCommandString(UINT_PTR id,UINT flags,UINT*,LPSTR text,UINT length) override {
        if(id || !text || !length) return E_INVALIDARG;
        if(flags & GCS_UNICODE) lstrcpynW(reinterpret_cast<LPWSTR>(text),L"gexu.newpanel",length);
        else lstrcpynA(text,"gexu.newpanel",length);
        return S_OK;
    }
};
class factory final : public IClassFactory {
    std::atomic<ULONG> count_{1};
public:
    factory() { ++references; } ~factory() { --references; }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid,void** value) override {
        if(!value) return E_POINTER; *value=nullptr;
        if(iid!=IID_IUnknown && iid!=IID_IClassFactory) return E_NOINTERFACE;
        *value=static_cast<IClassFactory*>(this); AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++count_; }
    ULONG STDMETHODCALLTYPE Release() override { auto value=--count_; if(!value) delete this; return value; }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer,REFIID iid,void** value) override {
        if(outer) return CLASS_E_NOAGGREGATION;
        try { auto object=new menu_handler(); auto result=object->QueryInterface(iid,value); object->Release(); return result; } catch (...) { return E_OUTOFMEMORY; }
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override { if(lock) ++references; else --references; return S_OK; }
};
}
extern "C" __declspec(dllexport) HRESULT WINAPI DllGetClassObject(REFCLSID clsid,REFIID iid,void** value) {
    if(clsid.Data1 != organizer::class_prefix) return CLASS_E_CLASSNOTAVAILABLE;
    try { auto object=new organizer::factory(); auto result=object->QueryInterface(iid,value); object->Release(); return result; } catch (...) { return E_OUTOFMEMORY; }
}
extern "C" __declspec(dllexport) HRESULT WINAPI DllCanUnloadNow() { return organizer::references.load() ? S_FALSE : S_OK; }
extern "C" __declspec(dllexport) HRESULT WINAPI OrganizerInitializeDesktop(HWND target, unsigned* stage) {
    try { return organizer::bootstrap(target, false, stage); } catch (...) { return E_FAIL; }
}
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
extern "C" __declspec(dllexport) void WINAPI OrganizerSetMutationProbe(void* callback) { organizer::mutation_probe = reinterpret_cast<void (WINAPI*)(HWND)>(callback); }
extern "C" __declspec(dllexport) void WINAPI OrganizerRetirePrivateBroker() { if (organizer::active) DestroyWindow(organizer::active->window); }
extern "C" __declspec(dllexport) unsigned WINAPI OrganizerProjectionScans() { return organizer::active ? organizer::active->projection.scan_count : 0; }
extern "C" __declspec(dllexport) unsigned WINAPI OrganizerQueryPrivateMenu() {
    auto menu = CreatePopupMenu(); if (!menu) return 0;
    organizer::menu_handler handler;
    auto result = handler.QueryContextMenu(menu, 0, 1, 0x6fff, 0);
    auto count = GetMenuItemCount(menu); DestroyMenu(menu);
    return SUCCEEDED(result) && count == 1 ? 1 : 0;
}
extern "C" __declspec(dllexport) HRESULT WINAPI OrganizerInitializePrivateView(HWND target) {
    try { return organizer::bootstrap(target, true); } catch (...) { return E_FAIL; }
}
extern "C" __declspec(dllexport) unsigned WINAPI OrganizerPendingViewBindings() { return organizer::pending_view_bindings(); }
extern "C" __declspec(dllexport) void WINAPI OrganizerPauseViewBinding(BOOL pause) { organizer::pause_view_binding(pause != FALSE); }
extern "C" __declspec(dllexport) HWND WINAPI OrganizerBindPrivateView(IShellView* view) {
    try { return SUCCEEDED(organizer::on_view_thread(organizer::module, view, organizer::start_broker))
        ? FindWindowExW(HWND_MESSAGE, nullptr, organizer::broker_class, nullptr) : nullptr; } catch (...) { return nullptr; }
}
#endif
extern "C" BOOL WINAPI DllMain(HINSTANCE instance,DWORD reason,LPVOID) { if(reason==DLL_PROCESS_ATTACH) { organizer::module=instance; DisableThreadLibraryCalls(instance); } return TRUE; }
