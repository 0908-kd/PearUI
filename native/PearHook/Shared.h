// What PearUI and the hook DLL agree on. PearUI.exe (C#) mirrors PearBlock in WindowHookInjector.cs: keep them in step.
#pragma once
#include <windows.h>

// A small block of settings that PearUI publishes as a named file mapping. The DLL (inside other apps) only reads it.
#define PEAR_BLOCK_NAME   L"Local\\PearUI.WindowControls.v1"
// Posted to a hooked thread (PostThreadMessage) to make the DLL look at the block again: attach to new windows,
// or let go of everything when the feature was switched off.
#define PEAR_REFRESH_MSG  L"PearUI.WindowControls.Refresh"
// Set on every window that already has our buttons. PearUI's own overlay hides itself for such a window.
#define PEAR_LIGHTS_PROP  L"PearUI.Lights"
// Posted by the DLL's own watchdog to a window when PearUI is gone: the window takes its buttons away on its own thread.
// (An old copy of the DLL stays in an app after PearUI is updated, and nothing else would ever remove its buttons.)
#define PEAR_DETACH_MSG   L"PearUI.WindowControls.Detach"
// Posted by the DLL (PostThreadMessage to PearUI's UI thread, see PearBlock::animThread) when a close or minimise button is pressed:
// wParam = the window, lParam = 0 close / 1 minimise. PearUI plays the animation and then does the close or minimise itself.
// If the post fails (PearUI is not running), the DLL does the action directly, as it always did.
#define PEAR_ANIMATE_MSG  L"PearUI.WindowControls.Animate"
// Title of every strip window. PearUI closes strips with another title: they belong to an older copy of the DLL that is still loaded
// in an app (a loaded DLL cannot be replaced) and that would keep the app on the old behaviour. Change it when behaviour changes.
#define PEAR_OVERLAY_TITLE L"PearUI Window Buttons v16"

#define PEAR_BLOCK_VERSION 1

struct PearBlock
{
    DWORD   size;        // sizeof(PearBlock); a different size means a different version, so the DLL stays out
    DWORD   version;
    LONG    enabled;     // 0 = off: every overlay lets go
    LONG    position;    // 0 = left, like macOS; 1 = right, in place of the Windows buttons
    DWORD   ownerPid;    // PearUI's process: when it is gone the overlays hide themselves
    wchar_t excluded[512]; // ";name.exe;other.exe;" in lower case: apps the user wants left alone
    DWORD   animThread;  // PearUI's UI thread: receives PEAR_ANIMATE_MSG. 0 = PearUI does not animate, so the DLL acts on its own
};
