#include "DesktopProjection.h"
#include <algorithm>
#include <cwctype>
#include <cstdio>

namespace organizer {
static std::wstring file_id(const std::wstring& path) {
    HANDLE file = CreateFileW(path.c_str(), 0, FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS|FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE) return {};
    BY_HANDLE_FILE_INFORMATION info{}; bool valid = GetFileInformationByHandle(file, &info); CloseHandle(file);
    if (!valid) return {};
    wchar_t id[96]{};
    swprintf(id, 96, L"file:%08X:%08X%08X:%08X%08X", info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow, info.ftCreationTime.dwHighDateTime, info.ftCreationTime.dwLowDateTime);
    return id;
}
static void copy_pidl(PCUIDLIST_RELATIVE pidl, std::vector<BYTE>& result) {
    auto size = ILGetSize(pidl); result.assign(reinterpret_cast<const BYTE*>(pidl), reinterpret_cast<const BYTE*>(pidl) + size);
}
HRESULT desktop_projection::bind(IShellView* view) {
    if (!view) return E_INVALIDARG;
    bind_stage = 1;
    auto result = view->QueryInterface(IID_IShellView, reinterpret_cast<void**>(view_.put()));
    if (SUCCEEDED(result)) { bind_stage = 2; result = view->QueryInterface(IID_IFolderView, reinterpret_cast<void**>(folder_view_.put())); }
    if (SUCCEEDED(result)) { bind_stage = 3; result = view->QueryInterface(native_view_id, reinterpret_cast<void**>(native_.put())); }
    if (SUCCEEDED(result)) { bind_stage = 4; result = folder_view_->GetFolder(IID_IShellFolder, reinterpret_cast<void**>(folder_.put())); }
    com_ptr<IPersistFolder2> persist;
    if (SUCCEEDED(result)) { bind_stage = 5; result = folder_->QueryInterface(IID_IPersistFolder2, reinterpret_cast<void**>(persist.put())); }
    PIDLIST_ABSOLUTE root{};
    if (SUCCEEDED(result)) { bind_stage = 6; result = persist->GetCurFolder(&root); }
    if (root) { copy_pidl(root, root_); CoTaskMemFree(root); }
    return result;
}
bool desktop_projection::describe(PCUITEMID_CHILD pidl, desktop_entry& result) {
    auto absolute = ILCombine(reinterpret_cast<PCIDLIST_ABSOLUTE>(root_.data()), pidl);
    if (!absolute) return false;
    PWSTR name{}; auto status = SHGetNameFromIDList(absolute, SIGDN_DESKTOPABSOLUTEPARSING, &name); CoTaskMemFree(absolute);
    if (FAILED(status) || !name) return false;
    result.location = name; CoTaskMemFree(name);
    SFGAOF flags = SFGAO_FILESYSTEM;
    if (FAILED(folder_->GetAttributesOf(1, &pidl, &flags))) return false;
    if (flags & SFGAO_FILESYSTEM) result.id = file_id(result.location);
    else { result.id = L"shell:" + result.location; std::transform(result.id.begin()+6, result.id.end(), result.id.begin()+6, [](wchar_t c){return std::towupper(c);}); }
    if (result.id.empty()) return false;
    return true;
}
HRESULT desktop_projection::restore_entries(const std::unordered_set<std::wstring>& present) {
    for (auto entry = removed_.begin(); entry != removed_.end();) {
        if (desired_.contains(entry->first)) { ++entry; continue; }
        const auto& item = entry->second;
        bool exists = item.id.starts_with(L"shell:") || file_id(item.location) == item.id;
        if (exists && !present.contains(item.id)) {
            auto pidl = reinterpret_cast<PUITEMID_CHILD>(const_cast<BYTE*>(item.pidl.data())); UINT index{};
            int before{}, after{};
            auto status = folder_view_->ItemCount(SVGIO_ALLVIEW, &before); if (FAILED(status)) return status;
            auto result = native_->AddObject(pidl, &index); if (FAILED(result)) return result;
            status = folder_view_->ItemCount(SVGIO_ALLVIEW, &after);
            if (FAILED(status) || after != before + 1) return E_FAIL;
            if (item.has_point) { PCUITEMID_CHILD children[]{pidl}; auto point = item.point; folder_view_->SelectAndPositionItems(1, children, &point, SVSI_POSITIONITEM); }
            known_.insert_or_assign(item.id, item);
        }
        entry = removed_.erase(entry);
    }
    return S_OK;
}
HRESULT desktop_projection::reconcile(const std::unordered_set<std::wstring>& desired, bool unchanged_view) {
    if (!folder_view_ || !native_) return E_NOINTERFACE;
    if (unchanged_view) {
        std::vector<desktop_entry> additions;
        bool valid = true;
        for (const auto& id : desired) {
            if (removed_.contains(id)) continue;
            auto found = known_.find(id);
            if (found == known_.end() || (!id.starts_with(L"shell:") && file_id(found->second.location) != id)) { valid = false; break; }
            auto item = found->second;
            auto pidl = reinterpret_cast<PCUITEMID_CHILD>(item.pidl.data());
            item.has_point = SUCCEEDED(folder_view_->GetItemPosition(pidl, &item.point));
            additions.push_back(std::move(item));
        }
        if (valid) {
            std::unordered_set<std::wstring> present;
            for (const auto& [id, entry] : known_) present.insert(id);
            desired_ = desired;
            auto result = restore_entries(present);
            return FAILED(result) ? result : remove_entries(additions);
        }
    }
    ++scan_count;
    int count{}; auto result = folder_view_->ItemCount(SVGIO_ALLVIEW, &count); if (FAILED(result)) return result;
    std::vector<desktop_entry> items; std::unordered_set<std::wstring> present;
    known_.clear();
    for (int i = 0; i < count; ++i) {
        PITEMID_CHILD pidl{};
        if (SUCCEEDED(folder_view_->Item(i, &pidl)) && pidl) {
            desktop_entry item;
            if (describe(pidl, item)) {
                present.insert(item.id);
                copy_pidl(pidl, item.pidl);
                item.has_point = SUCCEEDED(folder_view_->GetItemPosition(pidl, &item.point));
                known_.insert_or_assign(item.id, item);
                if (desired.contains(item.id)) {
                    items.push_back(std::move(item));
                }
            }
            CoTaskMemFree(pidl);
        }
    }
    desired_ = desired;
    if (FAILED(result = restore_entries(present))) return result;
    return remove_entries(items);
}
HRESULT desktop_projection::remove_entries(std::vector<desktop_entry>& items) {
    HRESULT result;
    for (auto& item : items) {
        auto old = removed_.find(item.id);
        if (old != removed_.end() && old->second.has_point) { item.point = old->second.point; item.has_point = true; }
        removed_.insert_or_assign(item.id, item); // Refresh renamed PIDLs while retaining the original position.
        UINT index{};
        auto pidl = reinterpret_cast<PUITEMID_CHILD>(item.pidl.data());
        int before{}, after{};
        if (FAILED(result = folder_view_->ItemCount(SVGIO_ALLVIEW, &before))) return result;
        if (FAILED(result = native_->RemoveObject(pidl, &index))) return result;
        if (FAILED(result = folder_view_->ItemCount(SVGIO_ALLVIEW, &after))) return result;
        if (after != before - 1) return E_FAIL;
        known_.erase(item.id);
    }
    return S_OK;
}
HRESULT desktop_projection::refresh() {
    if (!folder_view_) return E_NOINTERFACE;
    int count{};
    auto result = folder_view_->ItemCount(SVGIO_ALLVIEW, &count);
    if (FAILED(result)) return result;
    // Shell also sends structural notifications for selection/menu/reorder work.
    // Compare the exact visible PIDLs before opening files or changing its model.
    // This cache only skips a no-op; new grouping still validates file identity.
    if (static_cast<size_t>(count) == known_.size()) {
        std::unordered_set<std::string> previous;
        for (const auto& [id, entry] : known_)
            previous.emplace(reinterpret_cast<const char*>(entry.pidl.data()), entry.pidl.size());
        bool same = true;
        for (int i = 0; i < count; ++i) {
            PITEMID_CHILD pidl{};
            result = folder_view_->Item(i, &pidl);
            if (FAILED(result) || !pidl) { if (pidl) CoTaskMemFree(pidl); same = false; break; }
            const auto key = std::string(reinterpret_cast<const char*>(pidl), ILGetSize(pidl));
            CoTaskMemFree(pidl);
            if (!previous.erase(key)) { same = false; break; }
        }
        if (same && previous.empty()) return S_OK;
    }
    return reconcile(desired_);
}
HRESULT desktop_projection::restore() { return reconcile({}); }
HWND desktop_projection::view_window() const { HWND window{}; if (view_) view_->GetWindow(&window); return window; }
}
