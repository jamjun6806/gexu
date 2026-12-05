#pragma once
#include <windows.h>
#include <shlobj.h>
#include <string>
#include <vector>
#include <unordered_set>
#include <unordered_map>

namespace organizer {
template<class T> struct com_ptr {
    T* value{};
    ~com_ptr() { if (value) value->Release(); }
    com_ptr() = default; com_ptr(const com_ptr&) = delete; com_ptr& operator=(const com_ptr&) = delete;
    T** put() { if (value) value->Release(); value = nullptr; return &value; }
    T* operator->() const { return value; }
    explicit operator bool() const { return value != nullptr; }
};
// Deprecated API is deliberately confined to this compatibility boundary.
struct native_folder_view : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE Rearrange(LPARAM) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetArrangeParam(LPARAM*) = 0;
    virtual HRESULT STDMETHODCALLTYPE ArrangeGrid() = 0;
    virtual HRESULT STDMETHODCALLTYPE AutoArrange() = 0;
    virtual HRESULT STDMETHODCALLTYPE GetAutoArrange() = 0;
    virtual HRESULT STDMETHODCALLTYPE AddObject(PUITEMID_CHILD, UINT*) = 0;
    virtual HRESULT STDMETHODCALLTYPE GetObject(PITEMID_CHILD*, UINT) = 0;
    virtual HRESULT STDMETHODCALLTYPE RemoveObject(PUITEMID_CHILD, UINT*) = 0;
};
inline constexpr GUID native_view_id{0x37A378C0,0xF82D,0x11CE,{0xAE,0x65,0x08,0x00,0x2B,0x2E,0x12,0x62}};
struct desktop_entry { std::wstring id, location; std::vector<BYTE> pidl; POINT point{}; bool has_point{}; };

class desktop_projection {
    com_ptr<IShellView> view_;
    com_ptr<IFolderView> folder_view_;
    com_ptr<IShellFolder> folder_;
    com_ptr<native_folder_view> native_;
    std::vector<BYTE> root_;
    std::unordered_map<std::wstring, desktop_entry> removed_;
    std::unordered_map<std::wstring, desktop_entry> known_;
    std::unordered_set<std::wstring> desired_;
    bool describe(PCUITEMID_CHILD pidl, desktop_entry& result);
    HRESULT restore_entries(const std::unordered_set<std::wstring>& present);
    HRESULT remove_entries(std::vector<desktop_entry>& items);
public:
    unsigned bind_stage{};
    unsigned scan_count{};
    HRESULT bind(IShellView* view);
    HRESULT reconcile(const std::unordered_set<std::wstring>& desired, bool unchanged_view = false);
    HRESULT refresh();
    HRESULT restore();
    size_t removed_count() const { return removed_.size(); }
    HWND view_window() const;
};
}
