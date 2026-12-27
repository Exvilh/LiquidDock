using System.Runtime.InteropServices;

namespace LiquidDock;

/// <summary>Oculta la barra de Windows y garantiza que vuelva, incluso si el dock se cierra de golpe.</summary>
static class Taskbar
{
    const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10; const int ABS_AUTOHIDE = 1;
    static string StateFile => Path.Combine(Config.Dir, "barra-original.txt");
    public static bool Hidden { get; private set; }

    static IEnumerable<nint> Bars()
    {
        nint h = Native.FindWindowW("Shell_TrayWnd", null); if (h != 0) yield return h;
        for (nint s = 0; (s = Native.FindWindowExW(0, s, "Shell_SecondaryTrayWnd", null)) != 0;) yield return s;
    }
    static int State { get { var d = New(); return (int)Native.SHAppBarMessage(ABM_GETSTATE, ref d); } set { var d = New(); d.l = value; Native.SHAppBarMessage(ABM_SETSTATE, ref d); } }
    static APPBARDATA New() => new() { cb = Marshal.SizeOf<APPBARDATA>(), hwnd = Native.FindWindowW("Shell_TrayWnd", null) };

    public static void Hide()
    {
        if (!File.Exists(StateFile)) File.WriteAllText(StateFile, State.ToString());   // si existe, un cierre anterior no la restauró
        Hidden = true;
        State = ABS_AUTOHIDE;
        Enforce();
    }
    public static void Enforce() { if (Hidden) foreach (var h in Bars()) if (Native.IsWindowVisible(h)) Native.ShowWindow(h, 0); }
    public static void Restore()
    {
        Hidden = false;
        if (!File.Exists(StateFile)) return;
        int.TryParse(File.ReadAllText(StateFile), out int st);
        foreach (var h in Bars()) Native.ShowWindow(h, 5);
        State = st;
        try { File.Delete(StateFile); } catch { }
    }
}
