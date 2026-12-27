using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace LiquidDock;

sealed class WinInfo { public nint H; public string Exe, Aumid, Title; public string Key => Aumid ?? Exe; }

static class Apps
{
    [ThreadStatic] static Dictionary<nint, (uint pid, string exe, string aumid)> cache;   // cada dock vive en su hilo
    static readonly HashSet<string> ignore = new(StringComparer.OrdinalIgnoreCase) { "TextInputHost.exe", "NVIDIA Overlay.exe", "ShellExperienceHost.exe", "SearchHost.exe", "StartMenuExperienceHost.exe", "LockApp.exe", "LiquidDock.exe", "GameBar.exe", "GameBarFTServer.exe" };
    // Programas cuya ventana pertenece a un ejecutable distinto del que se lanza
    static readonly Dictionary<string, string> alias = new(StringComparer.OrdinalIgnoreCase) { ["steamwebhelper.exe"] = "steam.exe", ["Battle.net Launcher.exe"] = "Battle.net.exe" };

    public static string FileKey(string exe) { if (string.IsNullOrEmpty(exe)) return null; var n = Path.GetFileName(exe); return (alias.TryGetValue(n, out var a) ? a : n).ToLowerInvariant(); }

    /// <summary>Ventanas de aplicación en orden Z (las mismas que muestra Alt+Tab).</summary>
    public static List<WinInfo> Windows()
    {
        cache ??= new(); var list = new List<WinInfo>(); var seen = new HashSet<nint>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            long ex = Native.GetWindowLongPtrW(h, -20); bool app = (ex & 0x40000) != 0;
            if (!app && ((ex & 0x80) != 0 || (ex & 0x08000000) != 0 || Native.GetWindow(h, 4) != 0)) return true;
            if ((ex & 0x80000) != 0 && (ex & 0x20) != 0) return true;             // superposiciones que dejan pasar el ratón
            if (Native.DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var title = Native.Text(h); if (title.Length == 0) return true;
            seen.Add(h);
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (!cache.TryGetValue(h, out var c) || c.pid != pid || c.exe == null) { var r = Resolve(h, pid); cache[h] = c = (pid, r.exe, r.aumid); }
            if (c.exe == null || ignore.Contains(Path.GetFileName(c.exe))) return true;
            if (Path.GetFileName(c.exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && Native.Class(h) is not ("CabinetWClass" or "ExploreWClass")) return true;
            list.Add(new WinInfo { H = h, Exe = c.exe, Aumid = c.aumid, Title = title });
            return true;
        }, 0);
        foreach (var k in cache.Keys.Where(k => !seen.Contains(k)).ToList()) cache.Remove(k);
        return list;
    }

    static (string exe, string aumid) Resolve(nint h, uint pid)
    {
        var (exe, aumid) = Process_(pid);
        if (exe != null && Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            nint core = Native.FindWindowExW(h, 0, "Windows.UI.Core.CoreWindow", null);
            if (core != 0) { Native.GetWindowThreadProcessId(core, out uint p2); (exe, aumid) = Process_(p2); }
            aumid ??= WindowAumid(h);
            if (aumid == null && core == 0) return (null, null);   // todavía cargando
        }
        return (exe, aumid);
    }
    static (string, string) Process_(uint pid)
    {
        nint p = Native.OpenProcess(0x1000, false, pid); if (p == 0) return (null, null);
        try
        {
            var sb = new StringBuilder(1024); uint n = 1024; string exe = Native.QueryFullProcessImageNameW(p, 0, sb, ref n) ? sb.ToString() : null;
            var a = new StringBuilder(256); uint m = 256; string au = Native.GetApplicationUserModelId(p, ref m, a) == 0 ? a.ToString() : null;
            return (exe, au);
        }
        finally { Native.CloseHandle(p); }
    }
    static string WindowAumid(nint h)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (Native.SHGetPropertyStoreForWindow(h, ref iid, out var o) != 0) return null;
        var key = new PROPERTYKEY { fmt = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
        try { if (((IPropertyStore)o).GetValue(ref key, out var v) != 0) return null; var s = v.vt == 31 ? Marshal.PtrToStringUni(v.p) : null; Native.PropVariantClear(ref v); return s; }
        finally { Marshal.ReleaseComObject(o); }
    }

    public static string NameOf(string exe, string aumid)
    {
        if (aumid != null)
        {
            var iid = typeof(IShellItem).GUID;
            if (Native.SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, 0, ref iid, out var o) == 0 && ((IShellItem)o).GetDisplayName(0, out var p) == 0)
            { var s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); if (!string.IsNullOrWhiteSpace(s)) return s; }
        }
        try { var d = FileVersionInfo.GetVersionInfo(exe).FileDescription; if (!string.IsNullOrWhiteSpace(d)) return d.Trim(); } catch { }
        return Path.GetFileNameWithoutExtension(exe ?? aumid);
    }

    /// <summary>Primera vez: copia lo que ya estaba anclado en la barra de tareas.</summary>
    public static List<Pin> ImportTaskbarPins()
    {
        var res = new List<Pin>();
        var src = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        // El registro guarda el orden de los anclados y las apps de la Store, que no tienen acceso directo
        var texts = new List<(int off, string s)>();
        if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband", "Favorites", null) is byte[] b && b.Length > 2)
            for (int o = 0; o < 2; o++) texts.Add((o, Encoding.Unicode.GetString(b, o, (b.Length - o) & ~1)));
        var found = new List<(int at, Pin pin)>();
        if (Directory.Exists(src)) foreach (var f in Directory.GetFiles(src, "*.lnk")) if (FromShortcut(f) is { } p)
                    found.Add((texts.Select(t => t.s.IndexOf(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase) is var i && i < 0 ? int.MaxValue : i * 2 + t.off).DefaultIfEmpty(int.MaxValue).Min(), p));
        var ids = texts.SelectMany(t => System.Text.RegularExpressions.Regex.Matches(t.s, @"[A-Za-z0-9.\-]+_[a-z0-9]{13}![A-Za-z0-9._\-]+").Select(m => (at: m.Index * 2 + t.off, id: m.Value)));
        foreach (var g in ids.GroupBy(x => x.id))
            foreach (var id in new[] { g.Key, g.Key[..^1] })          // a veces el registro pega un byte extra al final
                if (NameOf(null, id) is { } name && !name.Contains('!')) { found.Add((g.Min(x => x.at), new Pin { Name = name, Aumid = id, Path = "shell:AppsFolder\\" + id })); break; }
        res.AddRange(found.OrderBy(x => x.at).Select(x => x.pin));
        return res;
    }
    public static Pin FromShortcut(string lnk)
    {
        try
        {
            dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic l = sh.CreateShortcut(lnk);
            string exe = l.TargetPath, args = l.Arguments;
            if (string.IsNullOrEmpty(exe)) return null;                                    // Explorador y apps de sistema: ya tienen su icono
            var m = System.Text.RegularExpressions.Regex.Match(args ?? "", "--processStart[= ]\"?([^\" ]+\\.exe)");   // Discord, Slack...
            if (m.Success) exe = m.Groups[1].Value;
            var dir = Path.Combine(Config.Dir, "anclados"); Directory.CreateDirectory(dir);
            var dst = Path.Combine(dir, Path.GetFileName(lnk)); File.Copy(lnk, dst, true);
            return new Pin { Name = Path.GetFileNameWithoutExtension(lnk), Path = dst, Exe = exe };
        }
        catch { return null; }
    }

    public static void Launch(string path, string args = null)
    {
        try
        {
            if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true });
            else
            {
                var i = new ProcessStartInfo(path) { UseShellExecute = true }; if (args != null) i.Arguments = args;
                if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) i.WorkingDirectory = Path.GetDirectoryName(path);
                Process.Start(i);
            }
        }
        catch { }
    }

    public static void Activate(nint h)
    {
        if (Native.IsIconic(h)) Native.ShowWindowAsync(h, 9);
        Native.SetForegroundWindow(h);
    }
}
