// Lua 5.1 module for the Windows x64 portable player. Only the calling
// mpv instance's own top-level window can use this resize rule.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>

typedef struct lua_State lua_State;
typedef double (__cdecl *LuaNumber)(lua_State *, int);
typedef void (__cdecl *LuaPushNumber)(lua_State *, double);

static const WCHAR previous_key[] = L"SimpleMpv.Ratio.PreviousProc";
static const WCHAR ratio_key[] = L"SimpleMpv.Ratio.ClientSize";

static void adjust(HWND hwnd, UINT edge, RECT *rect, LONG rw, LONG rh)
{
    RECT outer, client;
    if (edge < WMSZ_LEFT || edge > WMSZ_BOTTOMRIGHT || !rect ||
        !GetWindowRect(hwnd, &outer) || !GetClientRect(hwnd, &client))
        return;

    // The drag rectangle includes borders and caption. The playback area
    // excludes them, including when Windows changes DPI or decorations.
    LONG frame_w = outer.right - outer.left - client.right;
    LONG frame_h = outer.bottom - outer.top - client.bottom;
    LONG w = rect->right - rect->left - frame_w;
    LONG h = rect->bottom - rect->top - frame_h;
    if (w < 1 || h < 1 || rw < 1 || rh < 1)
        return;

    double scale;
    if (edge == WMSZ_LEFT || edge == WMSZ_RIGHT)
        scale = (double)w / rw;
    else if (edge == WMSZ_TOP || edge == WMSZ_BOTTOM)
        scale = (double)h / rh;
    else
        // Project a corner drag onto the diagonal through the opposite corner.
        scale = ((double)w * rw + (double)h * rh) /
                ((double)rw * rw + (double)rh * rh);

    double min_w = (double)(GetSystemMetrics(SM_CXMINTRACK) - frame_w) / rw;
    double min_h = (double)(GetSystemMetrics(SM_CYMINTRACK) - frame_h) / rh;
    double max_w = (double)(GetSystemMetrics(SM_CXVIRTUALSCREEN) - frame_w) / rw;
    double max_h = (double)(GetSystemMetrics(SM_CYVIRTUALSCREEN) - frame_h) / rh;
    scale = max(scale, max(min_w, min_h));
    scale = min(scale, min(max_w, max_h));
    if (scale <= 0)
        return;
    w = max(1, (LONG)(rw * scale + 0.5)) + frame_w;
    h = max(1, (LONG)(rh * scale + 0.5)) + frame_h;
    if (edge == WMSZ_LEFT || edge == WMSZ_TOPLEFT || edge == WMSZ_BOTTOMLEFT)
        rect->left = rect->right - w;
    else
        rect->right = rect->left + w;
    if (edge == WMSZ_TOP || edge == WMSZ_TOPLEFT || edge == WMSZ_TOPRIGHT)
        rect->top = rect->bottom - h;
    else
        rect->bottom = rect->top + h;
}

static LRESULT CALLBACK ratio_proc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    WNDPROC previous = (WNDPROC)GetPropW(hwnd, previous_key);
    if (msg == WM_SIZING && !IsZoomed(hwnd) && !IsIconic(hwnd)) {
        uintptr_t value = (uintptr_t)GetPropW(hwnd, ratio_key);
        if (value) {
            adjust(hwnd, (UINT)wp, (RECT *)lp, (LONG)(value >> 32), (LONG)value);
            return TRUE;
        }
    }
    if (msg == WM_NCDESTROY) {
        RemovePropW(hwnd, ratio_key);
        RemovePropW(hwnd, previous_key);
    }
    return previous ? CallWindowProcW(previous, hwnd, msg, wp, lp)
                    : DefWindowProcW(hwnd, msg, wp, lp);
}

static BOOL attach(HWND hwnd)
{
    if (GetPropW(hwnd, previous_key))
        return TRUE;

    // The native window can outlive the Lua state. Keep this small module
    // resident until mpv exits, including if a script is reloaded.
    HMODULE self;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                            GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)ratio_proc, &self))
        return FALSE;

    WNDPROC old = (WNDPROC)GetWindowLongPtrW(hwnd, GWLP_WNDPROC);
    if (!old || !SetPropW(hwnd, previous_key, (HANDLE)old))
        return FALSE;
    LONG_PTR prior = SetWindowLongPtrW(hwnd, GWLP_WNDPROC, (LONG_PTR)ratio_proc);
    if (!prior) {
        RemovePropW(hwnd, previous_key);
        return FALSE;
    }
    if (prior != (LONG_PTR)old)
        SetPropW(hwnd, previous_key, (HANDLE)prior);
    return TRUE;
}

// set_ratio(window-id, width, height) returns the captured client size.
// A -1 pair captures it now. Positive values restore it on a new VO.
// A zero pair switches off the rule without disturbing other subclasses.
__declspec(dllexport) int __cdecl set_ratio(lua_State *L)
{
    HMODULE lua = GetModuleHandleW(L"lua51.dll");
    if (!lua)
        return 0;
    LuaNumber number = (LuaNumber)(void *)GetProcAddress(lua, "lua_tonumber");
    LuaPushNumber push = (LuaPushNumber)(void *)GetProcAddress(lua, "lua_pushnumber");
    if (!number || !push)
        return 0;
    HWND hwnd = (HWND)(uintptr_t)number(L, 1);
    DWORD pid = 0;
    if (!hwnd || !GetWindowThreadProcessId(hwnd, &pid) ||
        pid != GetCurrentProcessId() || GetAncestor(hwnd, GA_ROOT) != hwnd)
        return 0;

    LONG w = (LONG)number(L, 2), h = (LONG)number(L, 3);
    if (w == 0 && h == 0) {
        RemovePropW(hwnd, ratio_key);
    } else {
        if (w == -1 && h == -1) {
            RECT client;
            if (!GetClientRect(hwnd, &client))
                return 0;
            w = client.right;
            h = client.bottom;
        }
        if (w < 1 || h < 1 || !attach(hwnd))
            return 0;
        uintptr_t size = ((uintptr_t)(DWORD)w << 32) | (DWORD)h;
        if (!SetPropW(hwnd, ratio_key, (HANDLE)size))
            return 0;
    }
    push(L, w);
    push(L, h);
    return 2;
}
