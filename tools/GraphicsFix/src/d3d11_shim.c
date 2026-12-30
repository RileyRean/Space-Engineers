/* GraphicsFix for Space Engineers 1: less video memory overflow on any graphics card, and a game that starts with
 * NVIDIA Smooth Motion turned on.
 *
 * This d3d11.dll sits next to SpaceEngineers.exe and passes every call on to the real d3d11.dll in System32.
 * It changes these things, in memory only:
 *   vram       any card. The game plans its texture pool from ALL the video memory Windows offers, without a margin, so
 *              it overflows. It is told there is 10 % less.
 *   aftermath  NVIDIA only. GFSDK_Aftermath_DX11_Initialize (crash reporting library from 2017) answers "failed", so
 *              Aftermath never starts; the game carries on without it.
 *   overlay    NVIDIA only. The game creates a second, throwaway device "for the Steam overlay"; it gets its first
 *              device back instead.
 * Settings, in %APPDATA%\\SpaceEngineers\\GraphicsFix.ini:
 *   [fix]
 *   vramReserveMB=1500   a fixed amount instead of 10 %; 0 = off
 *   aftermath=0          leave Aftermath alone
 *   overlay=0            leave the throwaway device alone
 *   vramLog=0            do not write GraphicsFix.vram.csv
 * In any program other than SpaceEngineers.exe it only passes calls on. */
#define COBJMACROS
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_4.h>
#include <stdio.h>
#include <stdarg.h>
#include "version.h"

static HMODULE g_real;
static INIT_ONCE g_once = INIT_ONCE_STATIC_INIT;
static WCHAR g_log[MAX_PATH];
static int g_active, g_overlay, g_aftermath, g_reserve, g_vramlog, g_cut;
/* PCI vendor of the card the game renders with. */
static volatile UINT g_vendor;
#define NVIDIA 0x10DE
static WCHAR g_csv[MAX_PATH];
/* The device the game created last, the thread it did that on, and when. */
static ID3D11Device *g_main;
static DWORD g_tid;
static ULONGLONG g_tick;

static void Log(DWORD how, const char *f, ...) {
    char b[600]; SYSTEMTIME t; DWORD w; va_list a; int n, m;
    GetLocalTime(&t);
    n = snprintf(b, 64, "%04d-%02d-%02d %02d:%02d:%02d ", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond);
    va_start(a, f); m = vsnprintf(b + n, sizeof b - n - 3, f, a); va_end(a);
    if (m < 0) m = 0;
    if (m > (int)sizeof b - n - 4) m = sizeof b - n - 4;
    n += m; b[n++] = '\r'; b[n++] = '\n';
    HANDLE h = CreateFileW(g_log, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, how, 0, 0);
    if (h != INVALID_HANDLE_VALUE) { WriteFile(h, b, n, &w, 0); CloseHandle(h); }
}

static BOOL CALLBACK Init(PINIT_ONCE o, void *p, void **c) {
    WCHAR sys[MAX_PATH], exe[MAX_PATH], ad[MAX_PATH], ini[MAX_PATH];
    UINT n = GetSystemDirectoryW(sys, MAX_PATH - 16);
    lstrcpyW(sys + n, L"\\d3d11.dll");
    g_real = LoadLibraryW(sys);
    GetModuleFileNameW(0, exe, MAX_PATH);
    WCHAR *name = wcsrchr(exe, L'\\');
    DWORD k = GetEnvironmentVariableW(L"APPDATA", ad, MAX_PATH);
    if (!name || lstrcmpiW(name + 1, L"SpaceEngineers.exe") || !k || k >= 200) return TRUE;
    wsprintfW(g_log, L"%s\\SpaceEngineers\\GraphicsFix.log", ad);
    wsprintfW(ini, L"%s\\SpaceEngineers\\GraphicsFix.ini", ad);
    g_overlay = GetPrivateProfileIntW(L"fix", L"overlay", 1, ini) != 0;
    g_aftermath = GetPrivateProfileIntW(L"fix", L"aftermath", 1, ini) != 0;
    g_reserve = GetPrivateProfileIntW(L"fix", L"vramReserveMB", -1, ini); /* -1 = automatic */
    if (g_reserve < -1) g_reserve = 0;
    if (g_reserve > 8192) g_reserve = 8192;
    g_vramlog = GetPrivateProfileIntW(L"fix", L"vramLog", 1, ini) != 0;
    wsprintfW(g_csv, L"%s\\SpaceEngineers\\GraphicsFix.vram.csv", ad);
    g_active = 1;
    Log(CREATE_ALWAYS, "GraphicsFix " FIX_VERSION ", overlay=%d aftermath=%d vramReserveMB=%d", g_overlay, g_aftermath, g_reserve);
    return TRUE;
}
static void Ensure(void) { InitOnceExecuteOnce(&g_once, Init, 0, 0); }

/* Whether the call comes from a graphics driver or the Steam overlay instead of the game. */
static int Foreign(void *caller) {
    HMODULE m = 0; char n[MAX_PATH] = "";
    if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)caller, &m)) return 0;
    GetModuleFileNameA(m, n, MAX_PATH);
    char *s = strrchr(n, '\\'); s = s ? s + 1 : n;
    return !_strnicmp(s, "nv", 2) || !_strnicmp(s, "amd", 3) || !_strnicmp(s, "ati", 3) || !_strnicmp(s, "gameoverlay", 11);
}

static void SkipAftermath(void) {
    /* mov eax, 0xBAD00000 (GFSDK_Aftermath_Result_Fail) ; ret */
    static const BYTE code[6] = {0xB8, 0x00, 0x00, 0xD0, 0xBA, 0xC3};
    static int done; DWORD old;
    if (done) return;
    done = 1;
    HMODULE m = LoadLibraryA("GFSDK_Aftermath_Lib.x64.dll");
    void *f = m ? (void *)GetProcAddress(m, "GFSDK_Aftermath_DX11_Initialize") : 0;
    if (!f || !VirtualProtect(f, sizeof code, PAGE_EXECUTE_READWRITE, &old)) { Log(OPEN_ALWAYS, "aftermath: not found, nothing changed"); return; }
    memcpy(f, code, sizeof code);
    VirtualProtect(f, sizeof code, old, &old);
    FlushInstructionCache(GetCurrentProcess(), f, sizeof code);
    Log(OPEN_ALWAYS, "aftermath: turned off");
}

/* ---------- video memory ---------- */
#define MB(x) ((unsigned)((x) >> 20))
typedef HRESULT (WINAPI *PFN_QVMI)(IDXGIAdapter3 *, UINT, DXGI_MEMORY_SEGMENT_GROUP, DXGI_QUERY_VIDEO_MEMORY_INFO *);
static PFN_QVMI g_qvmi;
static IDXGIAdapter3 *volatile g_adapter;

/* Only the game itself is told about less memory, never the driver, Windows or an overlay. */
static int GameCaller(void *caller) {
    HMODULE m = 0; char n[MAX_PATH] = "";
    if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)caller, &m)) return 1; /* .NET code compiled at run time */
    GetModuleFileNameA(m, n, MAX_PATH);
    char *s = strrchr(n, '\\'); s = s ? s + 1 : n;
    return !_strnicmp(s, "SharpDX", 7) || !_strnicmp(s, "VRage", 5) || !_strnicmp(s, "SpaceEngineers", 14);
}
static HRESULT WINAPI MyQuery(IDXGIAdapter3 *a, UINT node, DXGI_MEMORY_SEGMENT_GROUP g, DXGI_QUERY_VIDEO_MEMORY_INFO *i) {
    HRESULT hr = g_qvmi(a, node, g, i);
    if (SUCCEEDED(hr) && i && g == DXGI_MEMORY_SEGMENT_GROUP_LOCAL && GameCaller(__builtin_return_address(0))) {
        /* 10 % is about what the game's own plan is over by (it forgets its generated textures). */
        UINT64 real = i->Budget, cut = g_reserve < 0 ? real / 10 : (UINT64)g_reserve << 20;
        /* Never below half of what there is, and nothing on graphics without much memory of their own. */
        if (cut > real / 2) cut = real / 2;
        if (real < ((UINT64)3 << 30)) cut = 0;
        i->Budget = real - cut;
        g_cut = MB(cut);
        Log(OPEN_ALWAYS, "vram: Windows offers %u MB, the game is told %u MB", MB(real), MB(i->Budget));
    }
    return hr;
}
/* One line every 30 s: what this process really uses. "shared" is what did not fit and lives in normal RAM. */
static DWORD CALLBACK VramLog(void *u) {
    for (;;) {
        Sleep(VRAM_LOG_MS);
        IDXGIAdapter3 *a = g_adapter; DXGI_QUERY_VIDEO_MEMORY_INFO l = {0}, s = {0};
        if (!a || FAILED(g_qvmi(a, 0, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &l)) || FAILED(g_qvmi(a, 0, DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL, &s))) continue;
        char b[160]; SYSTEMTIME t; DWORD w; GetLocalTime(&t);
        HANDLE h = CreateFileW(g_csv, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_ALWAYS, 0, 0);
        if (h == INVALID_HANDLE_VALUE) continue;
        int n = 0;
        if (GetFileSize(h, 0) > 2000000) { CloseHandle(h); DeleteFileW(g_csv); continue; } /* start over */
        if (GetFileSize(h, 0) == 0) n = snprintf(b, sizeof b, "time,reserve_mb,used_mb,budget_mb,shared_mb\r\n");
        n += snprintf(b + n, sizeof b - n, "%04d-%02d-%02d %02d:%02d:%02d,%d,%u,%u,%u\r\n", t.wYear, t.wMonth, t.wDay, t.wHour, t.wMinute, t.wSecond, g_cut, MB(l.CurrentUsage), MB(l.Budget), MB(s.CurrentUsage));
        WriteFile(h, b, n, &w, 0); CloseHandle(h);
    }
}
/* Called for every device the game creates; the last one is the one it renders with. */
static void WatchAdapter(IDXGIAdapter *ad) {
    IDXGIAdapter3 *a3 = 0; DWORD old; DXGI_ADAPTER_DESC d = {0};
    IDXGIAdapter_GetDesc(ad, &d);
    g_vendor = d.VendorId;
    if (FAILED(IDXGIAdapter_QueryInterface(ad, &IID_IDXGIAdapter3, (void **)&a3))) return;
    if (!g_qvmi) {
        void **slot = (void **)&a3->lpVtbl->QueryVideoMemoryInfo;
        g_qvmi = (PFN_QVMI)*slot;
        if (g_reserve && VirtualProtect(slot, sizeof *slot, PAGE_EXECUTE_READWRITE, &old)) {
            *slot = (void *)MyQuery;
            VirtualProtect(slot, sizeof *slot, old, &old);
        }
        HANDLE t = g_vramlog ? CreateThread(0, 0, VramLog, 0, 0, 0) : 0;
        if (t) CloseHandle(t);
    }
    g_adapter = a3; /* the reference is kept: the log thread may still be using the one before */
}

__declspec(dllexport) HRESULT WINAPI D3D11CreateDevice(IDXGIAdapter *ad, D3D_DRIVER_TYPE ty, HMODULE sw, UINT fl, const D3D_FEATURE_LEVEL *lv, UINT nl, UINT sdk, ID3D11Device **dev, D3D_FEATURE_LEVEL *out, ID3D11DeviceContext **ctx) {
    void *caller = __builtin_return_address(0);
    Ensure();
    PFN_D3D11_CREATE_DEVICE real = g_real ? (PFN_D3D11_CREATE_DEVICE)(void *)GetProcAddress(g_real, "D3D11CreateDevice") : 0;
    if (!real) return E_FAIL;
    if (!g_active || Foreign(caller)) return real(ad, ty, sw, fl, lv, nl, sdk, dev, out, ctx);

    /* The throwaway device (only matters for Smooth Motion): asked for without an adapter, right after the real one, on the same thread. */
    if (!ad && ty == D3D_DRIVER_TYPE_HARDWARE && dev && g_main && g_vendor == NVIDIA && GetCurrentThreadId() == g_tid && GetTickCount64() - g_tick < 5000) {
        if (g_aftermath) SkipAftermath();
        if (g_overlay) {
            ID3D11Device_AddRef(g_main);
            *dev = g_main;
            if (out) *out = ID3D11Device_GetFeatureLevel(g_main);
            if (ctx) ID3D11Device_GetImmediateContext(g_main, ctx);
            g_main = 0;
            Log(OPEN_ALWAYS, "overlay: reused the game's device");
            return S_OK;
        }
    }
    HRESULT hr = real(ad, ty, sw, fl, lv, nl, sdk, dev, out, ctx);
    if (SUCCEEDED(hr) && ad && dev && *dev) { g_main = *dev; g_tid = GetCurrentThreadId(); g_tick = GetTickCount64(); WatchAdapter(ad); }
    return hr;
}

/* everything else: plain jump to the system DLL */
#define NAMES X(0,D3D11CreateDeviceAndSwapChain) X(1,D3D11On12CreateDevice) X(2,D3D11CoreCreateDevice) X(3,D3D11CoreCreateLayeredDevice) \
 X(4,D3D11CoreGetLayeredDeviceSize) X(5,D3D11CoreRegisterLayers) X(6,CreateDirect3D11DeviceFromDXGIDevice) X(7,CreateDirect3D11SurfaceFromDXGISurface) \
 X(8,D3D11CreateDeviceForD3D12) X(9,D3DKMTCloseAdapter) X(10,D3DKMTCreateAllocation) X(11,D3DKMTCreateContext) X(12,D3DKMTCreateDevice) \
 X(13,D3DKMTCreateSynchronizationObject) X(14,D3DKMTDestroyAllocation) X(15,D3DKMTDestroyContext) X(16,D3DKMTDestroyDevice) X(17,D3DKMTDestroySynchronizationObject) \
 X(18,D3DKMTEscape) X(19,D3DKMTGetContextSchedulingPriority) X(20,D3DKMTGetDeviceState) X(21,D3DKMTGetDisplayModeList) X(22,D3DKMTGetMultisampleMethodList) \
 X(23,D3DKMTGetRuntimeData) X(24,D3DKMTGetSharedPrimaryHandle) X(25,D3DKMTLock) X(26,D3DKMTOpenAdapterFromHdc) X(27,D3DKMTOpenResource) X(28,D3DKMTPresent) \
 X(29,D3DKMTQueryAdapterInfo) X(30,D3DKMTQueryAllocationResidency) X(31,D3DKMTQueryResourceInfo) X(32,D3DKMTRender) X(33,D3DKMTSetAllocationPriority) \
 X(34,D3DKMTSetContextSchedulingPriority) X(35,D3DKMTSetDisplayMode) X(36,D3DKMTSetDisplayPrivateDriverFormat) X(37,D3DKMTSetGammaRamp) \
 X(38,D3DKMTSetVidPnSourceOwner) X(39,D3DKMTSignalSynchronizationObject) X(40,D3DKMTUnlock) X(41,D3DKMTWaitForSynchronizationObject) \
 X(42,D3DPerformance_BeginEvent) X(43,D3DPerformance_EndEvent) X(44,D3DPerformance_GetStatus) X(45,D3DPerformance_SetMarker) \
 X(46,EnableFeatureLevelUpgrade) X(47,OpenAdapter10) X(48,OpenAdapter10_2)
#define X(i,n) #n,
static const char *Names[] = { NAMES };
#undef X
static HRESULT WINAPI Missing(void) { return E_NOTIMPL; }
__attribute__((used)) void *shim_resolve(int i) { Ensure(); void *p = g_real ? (void *)GetProcAddress(g_real, Names[i]) : 0; return p ? p : (void *)Missing; }
__asm__(".text\nshim_go:\n push %rcx\n push %rdx\n push %r8\n push %r9\n sub $0x68,%rsp\n"
 " movups %xmm0,0x20(%rsp)\n movups %xmm1,0x30(%rsp)\n movups %xmm2,0x40(%rsp)\n movups %xmm3,0x50(%rsp)\n"
 " mov %eax,%ecx\n call shim_resolve\n"
 " movups 0x20(%rsp),%xmm0\n movups 0x30(%rsp),%xmm1\n movups 0x40(%rsp),%xmm2\n movups 0x50(%rsp),%xmm3\n"
 " add $0x68,%rsp\n pop %r9\n pop %r8\n pop %rdx\n pop %rcx\n jmp *%rax\n");
#define X(i,n) __asm__(".globl " #n "\n" #n ":\n mov $" #i ",%eax\n jmp shim_go\n .section .drectve\n .ascii \" -export:" #n "\"\n .text\n");
NAMES
#undef X
BOOL WINAPI DllMain(HINSTANCE h, DWORD r, void *p) { if (r == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(h); return TRUE; }
