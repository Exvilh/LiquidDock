using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace LiquidDock;

/// <summary>Coordina un dock por pantalla (cada uno en su hilo), los ajustes compartidos y la barra de Windows.</summary>
static class Hub
{
    public static Config Cfg; public static Options Opt;
    static Dispatcher ui; static DispatcherTimer timer, saveTimer;
    static readonly List<(Dock dock, Thread thread)> docks = new();
    static string signature; static DateTime rebuildAt = DateTime.MaxValue; static int failures; static DateTime failSince; static bool forceRebuild;
    static SettingsWindow settings; static EventWaitHandle openEvent;
    public const string OpenEventName = "Local\\LiquidDock.Ajustes";

    public static void Run(Config cfg, Options opt)
    {
        Cfg = cfg; Opt = opt;
        ui = Dispatcher.CurrentDispatcher;          // WPF completo solo se carga al abrir los ajustes
        ui.UnhandledException += (_, e) => { Program.Log(e.Exception.ToString()); e.Handled = true; };
        cfg.Pins ??= Apps.ImportTaskbarPins(); cfg.Save();
        if (!opt.Test) { if (cfg.HideWindowsTaskbar) Taskbar.Hide(); Program.ApplyAutoStart(cfg.AutoStart); }

        if (opt.SettingsShot != null)
        {
            var w = OpenSettings(); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
            t.Tick += (_, _) => { t.Stop(); w.SaveShot(opt.SettingsShot); ui.InvokeShutdown(); }; t.Start(); Dispatcher.Run(); return;
        }
        UpdateEco(); Build(); if (opt.Update) _ = Updater.Check(true);
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; timer.Tick += (_, _) => Tick(); timer.Start();
        if (!opt.Test)
        {
            openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, OpenEventName);
            ThreadPool.RegisterWaitForSingleObject(openEvent, (_, _) => ui.BeginInvoke(() => OpenSettings()), null, -1, false);
        }
        Dispatcher.Run();
        timer.Stop(); StopAll(); openEvent?.Dispose();
        if (!opt.Test) Taskbar.Restore();
    }

    // ------------------------------------------------------------ pantallas
    static List<nint> Monitors()
    {
        var l = new List<nint>(); Native.EnumDisplayMonitors(0, 0, (m, _, _, _) => { l.Add(m); return true; }, 0);
        nint main = Native.MonitorFromPoint(default, 1); l = l.OrderBy(m => m == main ? 0 : 1).ToList();
        if (Opt.Monitor >= 0) return l.Skip(Opt.Monitor).Take(1).ToList();
        return Cfg.AllScreens && Opt.Shot == null && (!Opt.Sim || Opt.All) ? l : l.Take(1).ToList();
    }
    static string Describe(List<nint> ms) => string.Join("|", ms.Select(m =>
    {
        var i = new MONITORINFO { cb = Marshal.SizeOf<MONITORINFO>() }; Native.GetMonitorInfoW(m, ref i); Native.GetDpiForMonitor(m, 0, out uint d, out _);
        return $"{m}:{i.mon.L},{i.mon.T},{i.mon.R},{i.mon.B}@{d}";
    }));

    static void Build()
    {
        var ms = Monitors(); signature = Describe(ms); int n = 0;
        foreach (var m in ms)
        {
            var d = new Dock(Cfg, Opt, n++);
            var t = new Thread(() =>
            {
                try { d.Run(m); }
                catch (Exception e) { Program.Log(e.ToString()); ui.BeginInvoke(Failed); }
            }) { IsBackground = true, Name = "dock " + n };
            t.SetApartmentState(ApartmentState.STA); docks.Add((d, t)); t.Start();
        }
    }
    static void StopAll() { foreach (var (d, _) in docks) d.Stop(); foreach (var (_, t) in docks) t.Join(4000); docks.Clear(); }

    static void Failed()
    {
        if ((DateTime.Now - failSince).TotalMinutes > 2) { failSince = DateTime.Now; failures = 0; }
        if (++failures > 5) { Quit(); return; }          // mejor devolver la barra de Windows que insistir sin fin
        forceRebuild = true; rebuildAt = DateTime.Now.AddSeconds(1);
    }
    /// <summary>Cambio de resolución, escala o número de pantallas: se comprueba y, si es real, se rehacen los docks.</summary>
    public static void RequestRebuild(bool force = false) => ui.BeginInvoke(() => { forceRebuild |= force; rebuildAt = DateTime.Now.AddMilliseconds(900); });

    static void Tick()
    {
        Taskbar.Enforce();
        if (++ticks % 40 == 1) UpdateEco();
        if (ticks == 60) GC.Collect(2, GCCollectionMode.Aggressive, true, true);      // devuelve la memoria usada al preparar los iconos
        if (!Opt.Test && Cfg.CheckUpdates && ticks % 144000 == 130) _ = Updater.Check(true);      // a los 20 s y cada 6 h
        if (!Opt.Test && ticks == 200) Updater.Clean();
        if (Opt.Shot != null && docks.All(d => !d.thread.IsAlive)) { ui.InvokeShutdown(); return; }
        if (DateTime.Now < rebuildAt) return;
        rebuildAt = DateTime.MaxValue;
        if (!forceRebuild && Describe(Monitors()) == signature) return;
        forceRebuild = false; StopAll(); Build();
    }

    // ------------------------------------------------------------ rendimiento
    static int ticks; static volatile bool eco, weakGpu, slowSeen;
    public static bool Eco => eco;
    static readonly bool weakPc = Environment.ProcessorCount <= 4 || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 8.6e9;
    static bool BatterySaver { get { var s = new byte[12]; return Native.GetSystemPowerStatus(s) && s[3] == 1; } }
    static void UpdateEco() => eco = Cfg.Performance switch { "high" => false, "low" => true, _ => weakPc || weakGpu && Environment.ProcessorCount <= 8 || slowSeen || BatterySaver };
    public static void ReportGpu(bool weak, bool software) { weakGpu |= weak; slowSeen |= software; UpdateEco(); }
    public static void ReportSlow() { slowSeen = true; UpdateEco(); }

    // ------------------------------------------------------------ ajustes compartidos
    static void Each(Action<Dock> a) { foreach (var (d, _) in docks) d.Post(() => a(d)); }

    /// <summary>Llamar tras modificar Cfg desde cualquier hilo.</summary>
    public static void Changed() => ui.BeginInvoke(() =>
    {
        UpdateEco(); Each(d => d.ConfigChanged());
        saveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => { saveTimer.Stop(); Cfg.Save(); }, ui); saveTimer.Stop(); saveTimer.Start();
        settings?.Sync();
        if (Describe(Monitors()) != signature) RequestRebuild();
    });
    public static void UpdateChanged() => ui.BeginInvoke(() => { Each(d => d.ConfigChanged()); settings?.Sync(); });
    public static void SetTaskbarHidden(bool hide) => ui.BeginInvoke(() =>
    {
        Cfg.HideWindowsTaskbar = hide; if (!Opt.Test) { if (hide) Taskbar.Hide(); else Taskbar.Restore(); }
        Changed(); RequestRebuild(true);
    });
    public static void SetAutoStart(bool on) { Cfg.AutoStart = on; if (!Opt.Test) Program.ApplyAutoStart(on); Changed(); }

    public static void AddPin(Pin p) { lock (Cfg) { if (Cfg.Pins.Any(x => x.Same(p))) return; Cfg.Pins = Cfg.Pins.Append(p).ToList(); } Changed(); }
    public static void RemovePin(Pin p) { lock (Cfg) Cfg.Pins = Cfg.Pins.Where(x => !x.Same(p)).ToList(); Changed(); }

    public static SettingsWindow OpenSettings()
    {
        if (settings == null) { settings = new SettingsWindow(); settings.Closed += (_, _) => settings = null; settings.Show(); }
        if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal;
        settings.Activate(); return settings;
    }
    public static void ShowSettings() => ui.BeginInvoke(() => OpenSettings());
    public static void Quit() => ui.BeginInvoke(() => { Cfg.Save(); ui.InvokeShutdown(); });

    public static bool IsDark => Opt.Dark || !Opt.Light && (Cfg.Theme == "dark" || Cfg.Theme == "auto" && Convert.ToInt32(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) ?? 1) == 0);
}
