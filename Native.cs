using System.Runtime.InteropServices;
using System.Text;

namespace LiquidDock;

[StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
[StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; public readonly int W => R - L; public readonly int H => B - T; }
[StructLayout(LayoutKind.Sequential)] struct MSG { public nint hwnd; public uint message; public nint w, l; public uint time; public POINT pt; }
[StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cb; public RECT mon, work; public uint flags; }
[StructLayout(LayoutKind.Sequential)] struct APPBARDATA { public int cb; public nint hwnd; public uint msg, edge; public RECT rc; public nint l; }
[StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cb; public uint flags; public nint hwnd; public uint hover; }
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct WNDCLASSEX { public int cb; public uint style; public nint proc; public int ce, we; public nint inst, icon, cursor, brush; public string menu, name; public nint iconSm; }
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
struct SHFILEOPSTRUCT { public nint hwnd; public uint func; public string from, to; public ushort flags; public int aborted; public nint map; public string title; }
[StructLayout(LayoutKind.Sequential)] struct SHQUERYRBINFO { public int cb; public long size, count; }
[StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int size, w, h; public short planes, bpp; public int comp, img, xp, yp, used, imp; public int pad0, pad1, pad2; }
[StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmt; public uint pid; }
[StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public nint p, p2; }

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItemImageFactory { [PreserveSig] int GetImage(long size, int flags, out nint hbm); }
[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItem
{
    void BindToHandler(nint a, ref Guid b, ref Guid c, out nint d); void GetParent(out IShellItem p);
    [PreserveSig] int GetDisplayName(uint sigdn, out nint name); void GetAttributes(uint m, out uint a); void Compare(IShellItem i, uint h, out int o);
}
[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    void GetCount(out uint c); void GetAt(uint i, out PROPERTYKEY k);
    [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v); void SetValue(ref PROPERTYKEY k, ref PROPVARIANT v); void Commit();
}

delegate nint WndProc(nint h, uint m, nint w, nint l);
delegate bool EnumProc(nint h, nint l);
delegate bool MonProc(nint m, nint dc, nint r, nint l);

static class Native
{
    const string U = "user32", K = "kernel32", S = "shell32", G = "gdi32";
    [DllImport(U, CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WNDCLASSEX c);
    [DllImport(U, CharSet = CharSet.Unicode, SetLastError = true)] public static extern nint CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint p);
    [DllImport(U)] public static extern bool DestroyWindow(nint h);
    [DllImport(U)] public static extern nint DefWindowProcW(nint h, uint m, nint w, nint l);
    [DllImport(U)] public static extern bool PeekMessageW(out MSG m, nint h, uint a, uint b, uint r);
    [DllImport(U)] public static extern nint DispatchMessageW(ref MSG m);
    [DllImport(U)] public static extern bool TranslateMessage(ref MSG m);
    [DllImport(U)] public static extern uint MsgWaitForMultipleObjectsEx(uint n, nint[] h, uint ms, uint mask, uint flags);
    [DllImport(U)] public static extern bool SetLayeredWindowAttributes(nint h, uint key, byte a, uint f);
    [DllImport(U)] public static extern bool SetWindowDisplayAffinity(nint h, uint a);
    [DllImport(U)] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int hh, uint f);
    [DllImport(U)] public static extern bool ShowWindow(nint h, int c);
    [DllImport(U)] public static extern bool ShowWindowAsync(nint h, int c);
    [DllImport(U)] public static extern bool IsWindowVisible(nint h);
    [DllImport(U)] public static extern bool IsWindow(nint h);
    [DllImport(U)] public static extern bool IsIconic(nint h);
    [DllImport(U)] public static extern bool IsZoomed(nint h);
    [DllImport(U)] public static extern bool SetForegroundWindow(nint h);
    [DllImport(U)] public static extern nint GetForegroundWindow();
    [DllImport(U)] public static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport(U)] public static extern nint GetWindow(nint h, uint c);
    [DllImport(U)] public static extern nint GetWindowLongPtrW(nint h, int i);
    [DllImport(U)] public static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport(U)] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint h, StringBuilder s, int n);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern nint FindWindowW(string c, string t);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern nint FindWindowExW(nint p, nint after, string c, string t);
    [DllImport(U)] public static extern bool PostMessageW(nint h, uint m, nint w, nint l);
    [DllImport(U)] public static extern bool GetCursorPos(out POINT p);
    [DllImport(U)] public static extern short GetAsyncKeyState(int k);
    [DllImport(U)] public static extern void keybd_event(byte k, byte s, uint f, nint e);
    [DllImport(U)] public static extern nint SetCapture(nint h);
    [DllImport(U)] public static extern bool ReleaseCapture();
    [DllImport(U)] public static extern nint LoadCursorW(nint i, nint n);
    [DllImport(U)] public static extern nint SetCursor(nint c);
    [DllImport(U)] public static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
    [DllImport(U)] public static extern nint MonitorFromPoint(POINT p, uint f);
    [DllImport(U)] public static extern nint MonitorFromWindow(nint h, uint f);
    [DllImport(U)] public static extern bool GetMonitorInfoW(nint m, ref MONITORINFO i);
    [DllImport(U)] public static extern nint SetTimer(nint h, nint id, uint ms, nint p);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string s);
    [DllImport(U)] public static extern bool RegisterShellHookWindow(nint h);
    [DllImport(U, CharSet = CharSet.Unicode)] public static extern uint PrivateExtractIconsW(string f, int idx, int cx, int cy, nint[] icons, uint[] ids, uint n, uint flags);
    [DllImport(U)] public static extern bool DestroyIcon(nint h);
    [DllImport("shcore")] public static extern int GetDpiForMonitor(nint m, int t, out uint x, out uint y);
    [DllImport(U)] public static extern bool EnumDisplayMonitors(nint dc, nint clip, MonProc p, nint l);
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint h, int a, out RECT v, int cb);
    [DllImport("dwmapi")] public static extern int DwmSetWindowAttribute(nint h, int a, ref int v, int cb);
    [DllImport("dwmapi")] public static extern int DwmGetWindowAttribute(nint h, int a, out int v, int cb);
    [DllImport(K)] public static extern uint WaitForSingleObject(nint h, uint ms);
    [DllImport(K)] public static extern bool CloseHandle(nint h);
    [DllImport(K)] public static extern nint OpenProcess(uint a, bool i, uint pid);
    [DllImport(K, CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageNameW(nint h, uint f, StringBuilder s, ref uint n);
    [DllImport(K, CharSet = CharSet.Unicode)] public static extern int GetApplicationUserModelId(nint h, ref uint n, StringBuilder s);
    [DllImport(K, CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string n);
    [DllImport(G)] public static extern bool DeleteObject(nint h);
    [DllImport(G, CharSet = CharSet.Unicode)] public static extern nint CreateDCW(string drv, string dev, string port, nint dm);
    [DllImport(G)] public static extern int GetDeviceCaps(nint dc, int i);
    [DllImport(G)] public static extern bool DeleteDC(nint dc);
    [DllImport(K)] public static extern bool GetSystemPowerStatus([Out] byte[] s);
    [DllImport(G)] public static extern int GetDIBits(nint dc, nint hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport(U)] public static extern nint GetDC(nint h);
    [DllImport(U)] public static extern int ReleaseDC(nint h, nint dc);
    [DllImport(S, CharSet = CharSet.Unicode)] public static extern int SHCreateItemFromParsingName(string p, nint bc, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [DllImport(S)] public static extern int SHGetPropertyStoreForWindow(nint h, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [DllImport(S)] public static extern nint SHAppBarMessage(uint m, ref APPBARDATA d);
    [DllImport(S)] public static extern void DragAcceptFiles(nint h, bool a);
    [DllImport(S, CharSet = CharSet.Unicode)] public static extern uint DragQueryFileW(nint h, uint i, StringBuilder s, uint n);
    [DllImport(S)] public static extern bool DragQueryPoint(nint h, out POINT p);
    [DllImport(S)] public static extern void DragFinish(nint h);
    [DllImport(S, CharSet = CharSet.Unicode)] public static extern int SHFileOperationW(ref SHFILEOPSTRUCT o);
    [DllImport(S, CharSet = CharSet.Unicode)] public static extern int SHQueryRecycleBinW(string r, ref SHQUERYRBINFO i);
    [DllImport(S, CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBinW(nint h, string r, uint f);
    [DllImport("ole32")] public static extern int PropVariantClear(ref PROPVARIANT v);

    public static string Text(nint h) { var s = new StringBuilder(260); GetWindowTextW(h, s, 260); return s.ToString(); }
    public static string Class(nint h) { var s = new StringBuilder(128); GetClassNameW(h, s, 128); return s.ToString(); }
}
