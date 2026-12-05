#pragma once
#include <windows.h>
#include <cstdint>

namespace organizer {
inline constexpr ULONG_PTR protocol_magic = 0x47585231; // GXR1
inline constexpr wchar_t broker_class[] = L"Gexu.NativeDesktop.Broker.v10";
inline constexpr DWORD class_prefix = 0x47E7B601;
enum class command : uint32_t { capabilities = 1, reconcile = 2, restore = 3, shutdown = 4 };
struct request { uint32_t version, operation, owner_pid, count; };
inline constexpr LRESULT ok = 1;
inline constexpr LRESULT invalid = -1, unsupported = -2, busy = -3, failed = -4;
}
