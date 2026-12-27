using System.Diagnostics;

namespace LiquidDock;

static class Program
{
    static Mutex mutex;

    [STAThread]
    static int Main(string[] a)
    {
        Directory.CreateDirectory(Config.Dir);
        // Vigilante: espera a que el dock termine (como sea) y devuelve la barra de Windows
        if (a.Length == 2 && a[0] == "--vigilar") { try { Process.GetProcessById(int.Parse(a[1])).WaitForExit(); } catch { } Thread.Sleep(400); if (!Another()) Taskbar.Restore(); return 0; }
        if (a.Contains("--restaurar")) { Taskbar.Restore(); return 0; }

#if UPDATE_FAIL
        return 7;       // compilación de prueba: una versión que no arranca
#endif
        bool handed = a.Contains("--actualizado"); var o = new Options();
        for (int i = 0; i < a.Length; i++) switch (a[i])
            {
                case "--test": o.Test = true; break; case "--pos": o.Pos = a[++i]; break; case "--autohide": o.AutoHide = a[++i] == "1"; break; case "--all": o.All = true; break; case "--bench": o.Bench = o.Stats = o.Test = true; break; case "--rend": o.Perf = a[++i]; break; case "--software": Renderer.ForceSoftware = true; break; case "--visible": o.Visible = true; break; case "--buscar": o.Update = true; break; case "--vacio": o.Empty = true; break; case "--monitor": o.Monitor = int.Parse(a[++i]); break;
                case "--ajustes-shot": o.SettingsShot = Path.GetFullPath(a[++i]); o.Test = true; break;
                case "--sim": o.Sim = o.Test = true; break; case "--stats": o.Stats = true; break;
                case "--shot": o.Shot = Path.GetFullPath(a[++i]); o.Test = true; break;
                case "--hover": o.Hover = int.Parse(a[++i]); break; case "--menu": o.Menu = int.Parse(a[++i]); break;
                case "--bg": o.Bg = Path.GetFullPath(a[++i]); break; case "--dark": o.Dark = true; break; case "--light": o.Light = true; break;
            }
        Config.ReadOnly = o.Test;
        if (!o.Test)
        {
            // Segunda apertura: muestra los ajustes del dock que ya está en marcha
            if (!handed && EventWaitHandle.TryOpenExisting(Hub.OpenEventName, out var ev)) { ev.Set(); return 0; }
            mutex = new Mutex(false, "Local\\LiquidDock.Unica");
            try { if (!mutex.WaitOne(handed ? 20000 : 1500)) return 0; } catch (AbandonedMutexException) { }
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(e.ExceptionObject.ToString());
        try
        {
            if (!o.Test) Process.Start(new ProcessStartInfo(Environment.ProcessPath, $"--vigilar {Environment.ProcessId}") { UseShellExecute = false });
            var cfg = Config.Load(); if (o.Perf != null) cfg.Performance = o.Perf; if (o.Pos != null) cfg.Position = o.Pos; if (o.AutoHide is bool ah) cfg.AutoHide = ah; Hub.Run(cfg, o);
            if (Updater.Installed) { mutex.ReleaseMutex(); mutex.Dispose(); Updater.Handover(); }
            return 0;
        }
        catch (Exception e) { Log(e.ToString()); if (!o.Test) Taskbar.Restore(); return 1; }
    }
    static bool Another() { try { using var m = Mutex.OpenExisting("Local\\LiquidDock.Unica"); return true; } catch { return false; } }
    public static void Log(string s) { try { File.AppendAllText(Path.Combine(Config.Dir, "errores.log"), $"[{DateTime.Now}] {s}\n\n"); } catch { } }

    /// <summary>Arranque con Windows. El programa se copia a una carpeta fija para que siga valiendo aunque se mueva el original.</summary>
    public static void ApplyAutoStart(bool on)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (!on) { k.DeleteValue("LiquidDock", false); return; }
            string exe = Environment.ProcessPath, home = Path.Combine(Config.Dir, "LiquidDock.exe");
            if (typeof(Program).Assembly.Location == "" && !exe.Equals(home, StringComparison.OrdinalIgnoreCase) && !(Updater.FileVersion(home) > Updater.Current)) try { File.Copy(exe, home, true); } catch { }
            k.SetValue("LiquidDock", $"\"{(File.Exists(home) ? home : exe)}\"");
        }
        catch (Exception e) { Log(e.ToString()); }
    }
}
