#pragma once
#include <shlobj.h>

namespace organizer {
// The view, broker and subclass must all live in the Shell view's apartment.
HRESULT on_view_thread(HINSTANCE module, IShellView* view, HRESULT (*bind)(IShellView*));
#ifdef ORGANIZER_BRIDGE_TEST_EXPORTS
unsigned pending_view_bindings();
void pause_view_binding(bool pause);
#endif
}
