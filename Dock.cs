using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace LiquidDock;

enum Kind { App, Finder, Apps, Sep, Update, Downloads, Trash }

sealed class DockItem
{
    public Kind Kind; public string Name; public Pin Pin; public bool Pinned, Removing;
    public List<WinInfo> Wins = new();
    public Tex Icon, IconAlt;                         // IconAlt: papelera llena
    public float Appear, Rest, Cell, X, Wd, Scale = 1, Shift, Lift, Dot, Press;
    public double BounceStart = -1; public bool Launching; public int BounceCount;
    public bool Movable => Kind == Kind.App;
}
sealed class Row { public string Text; public Action Act; public bool Check, Sep, Off; }
sealed class Poof { public Tex T; public float X, Y, Size; public double Start; }

sealed class Options { public bool Test; public string Shot; public int Hover = -1, Menu = -1; public bool Dark, Light; public double Delay = 1.6; public bool Stats; public string Bg, SettingsShot, Pos, Perf; public bool Sim, All, Empty, Bench, Visible, Update; public bool? AutoHide; public int Monitor = -1; }

sealed partial class Dock
{
    [ThreadStatic] static Dock me; static readonly WndProc proc = (h, m, w, l) => me.Proc(h, m, w, l);
    readonly Config cfg; readonly Options opt; readonly List<DockItem> items = new(); readonly List<Poof> poofs = new();
    Renderer r; nint vis, inp, mon; RECT mr; float S = 1; int W, H; float inset;
    volatile bool quit; bool releasing, dirty = true, hovered, forceHidden, shown = true, reattach, appbar, trashFull;
    double now, last, lastHover, reattachAt; float mx, my, mag, hideT; int hot = -1;
    float barL, barR, barN, barF, T, labelA; string labelText; float labelAt, labelC; int pos; readonly int index; bool covered; double appBarAt = double.MaxValue;
    DockItem press, drag; float pressX, pressY, pressD, grab; bool dragOut, resizing; float resizeStart;
    List<Row> menu; float menuA, menuX, menuY, menuW, menuH, menuTip; int menuHot = -1; bool menuClosing; DockItem menuItem;
    readonly Dictionary<string, Tex> texts = new(); readonly System.Collections.Concurrent.ConcurrentQueue<Action> post = new();
    uint msgShell, msgTaskbar; const uint WM_APPBAR = 0x8001; int tick; RECT inRect; readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    long frames;

    public Dock(Config c, Options o, int n) { cfg = c; opt = o; index = n; }
    public void Post(Action a) { post.Enqueue(a); try { r?.Wake.Set(); } catch { } }
    public void Stop() { quit = true; Post(() => { }); }
    static bool Dark => Hub.IsDark;
    bool dark;

    // =============================================================== arranque
    public void Run(nint monitor)
    {
        me = this; nint inst = Native.GetModuleHandleW(null);
        var wc = new WNDCLASSEX { cb = Marshal.SizeOf<WNDCLASSEX>(), proc = Marshal.GetFunctionPointerForDelegate(proc), inst = inst, name = "LiquidDock", cursor = Native.LoadCursorW(0, 32512) };
        Native.RegisterClassExW(ref wc);      // el segundo dock reutiliza la misma clase
        msgShell = Native.RegisterWindowMessageW("SHELLHOOK"); msgTaskbar = Native.RegisterWindowMessageW("TaskbarCreated");
        SyncItems(); foreach (var i in items) i.Appear = 1;
        Attach(monitor);
        try { Loop(); } finally { Detach(); }
    }

    /// <summary>Ajusta los iconos a la configuración compartida (anclados, orden y elementos fijos).</summary>
    void SyncItems()
    {
        var want = new List<DockItem>();
        void Fixed(Kind k, string name, bool on) { if (on) want.Add(items.Find(i => i.Kind == k && !i.Removing) ?? New(new() { Kind = k, Name = name })); }
        DockItem New(DockItem i) { if (r != null) LoadIcon(i); return i; }
        Fixed(Kind.Finder, "Explorador de archivos", true); Fixed(Kind.Apps, "Aplicaciones", cfg.ShowApps);
        foreach (var p in cfg.Pins)
        {
            var it = items.Find(i => i.Kind == Kind.App && !i.Removing && !want.Contains(i) && i.Pin.Same(p)) ?? New(new() { Kind = Kind.App, Name = p.Name });
            it.Pin = p; it.Pinned = true; want.Add(it);
        }
        foreach (var i in items) if (i.Kind == Kind.App && !i.Removing && !want.Contains(i) && i.Wins.Count > 0) { i.Pinned = false; want.Add(i); }
        bool up = Updater.HasNew; Fixed(Kind.Sep, null, cfg.ShowDownloads || cfg.ShowTrash || up); Fixed(Kind.Update, null, up);
        if (up) want.Find(i => i.Kind == Kind.Update).Name = UpdateLabel;
        Fixed(Kind.Downloads, "Descargas", cfg.ShowDownloads); Fixed(Kind.Trash, "Papelera", cfg.ShowTrash);
        for (int k = 0; k < items.Count; k++) if (!want.Contains(items[k])) { items[k].Removing = true; items[k].Pinned = false; want.Insert(Math.Min(k, want.Count), items[k]); }
        if (items.Count > 0 && !want.SequenceEqual(items))
        {
            var was = items.ToDictionary(i => i, i => i.X + i.Shift); items.Clear(); items.AddRange(want); Layout();
            foreach (var i in items) if (was.TryGetValue(i, out float x)) i.Shift = x - i.X;
        }
        else if (items.Count == 0) items.AddRange(want);
        dirty = true;
    }
    static string UpdateLabel => Updater.State switch
    {
        Updater.St.Downloading => $"Descargando… {Updater.Percent / 10 * 10} %", Updater.St.Installing => "Instalando…",
        Updater.St.Failed => "No se pudo actualizar: reintentar", _ => $"Actualizar a la versión {Updater.New}"
    };
    public void ConfigChanged()
    {
        if (drag != null) return;
        dark = Dark; SyncItems(); Refresh(); appBarAt = now + .45; dirty = true;
        if (PosOf(cfg.Position) != pos) { CloseMenu(true); Reattach(0); }
    }
    static int PosOf(string s) => s switch { "left" => 1, "right" => 2, _ => 0 };

    void Attach(nint monitor)
    {
        mon = monitor; pos = PosOf(cfg.Position); var mi = new MONITORINFO { cb = Marshal.SizeOf<MONITORINFO>() }; Native.GetMonitorInfoW(mon, ref mi); mr = mi.mon;
        Native.GetDpiForMonitor(mon, 0, out uint dpi, out _); S = dpi / 96f; dark = Dark;
        W = pos == 0 ? mr.W : Math.Min(mr.W, (int)(640 * S)); H = pos == 0 ? Math.Min(mr.H, (int)(640 * S)) : mr.H;
        ox = pos == 2 ? mr.R - W : mr.L; oy = mr.B - H;
        nint inst = Native.GetModuleHandleW(null);
        // Ventana visible: solo dibuja, el ratón la atraviesa
        vis = Native.CreateWindowExW(0x00200000 | 0x08000000 | 0x80 | 0x8 | 0x80000 | 0x20, "LiquidDock", "LiquidDock", 0x80000000, ox, oy, W, H, 0, 0, inst, 0);
        Native.SetLayeredWindowAttributes(vis, 0, 255, 2);
        if (!opt.Visible) Native.SetWindowDisplayAffinity(vis, 0x11);        // la captura ve lo que hay detrás del vidrio, no el propio dock
        // Ventana de entrada: prácticamente invisible, recibe clics
        inp = Native.CreateWindowExW(0x08000000 | 0x80 | 0x8 | 0x80000, "LiquidDock", "LiquidDock entrada", 0x80000000, ox, oy, 10, 2, 0, 0, inst, 0);
        Native.SetLayeredWindowAttributes(inp, 0, 1, 2);
        Native.SetWindowDisplayAffinity(inp, 0x11);
        Native.DragAcceptFiles(inp, true); Native.RegisterShellHookWindow(inp); Native.SetTimer(inp, 1, 120, 0);

        CreateHost(); r = new Renderer(); r.Attach(vis, mon, W, H, ox - mr.L, oy - mr.T, S); r.FullBackdrop = opt.Shot != null || opt.Sim; Hub.ReportGpu(r.Weak, r.Software); r.Eco = Hub.Eco; visOff = false;
        if (opt.Bg != null) { using var bg = new System.Drawing.Bitmap(opt.Bg); r.SetTestBackdrop(bg); }
        foreach (var i in items) LoadIcon(i);
        ComputeInset(); Layout(); AppBar(); Refresh(); inRect = default; dirty = true; shown = true;
        Native.ShowWindow(vis, 8); Native.ShowWindow(inp, 8);
    }
    void Detach()
    {
        if (appbar) { var d = new APPBARDATA { cb = Marshal.SizeOf<APPBARDATA>(), hwnd = inp }; Native.SHAppBarMessage(1, ref d); appbar = false; }
        foreach (var t in texts.Values) t.Dispose(); texts.Clear(); poofs.Clear();
        foreach (var i in items) { i.Icon?.Dispose(); i.IconAlt?.Dispose(); i.Icon = i.IconAlt = null; }
        ClearPreviews(); Native.DestroyWindow(host); r.Dispose(); Native.DestroyWindow(inp); Native.DestroyWindow(vis);
    }
    void ComputeInset()
    {
        inset = 0; if (Taskbar.Hidden || pos != 0) return;
        foreach (var c in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            for (nint h = 0; (h = Native.FindWindowExW(0, h, c, null)) != 0;)
                if (Native.IsWindowVisible(h) && Native.GetWindowRect(h, out var rc) && Native.MonitorFromWindow(h, 2) == mon && rc.T > mr.T + mr.H / 2) inset = Math.Max(0, mr.B - rc.T);
    }
    /// <summary>Reserva el espacio del dock para que las ventanas maximizadas no lo tapen.</summary>
    void AppBar()
    {
        if (opt.Test) return;
        var d = new APPBARDATA { cb = Marshal.SizeOf<APPBARDATA>(), hwnd = inp, msg = WM_APPBAR, edge = pos switch { 1 => 0u, 2 => 2u, _ => 3u } };
        bool want = !cfg.AutoHide;
        if (!want) { if (appbar) Native.SHAppBarMessage(1, ref d); appbar = false; return; }
        if (!appbar) { Native.SHAppBarMessage(0, ref d); appbar = true; }
        int hh = (int)((cfg.TileSize * 1.17f + 11) * S);
        void Side() { if (pos == 0) d.rc.T = d.rc.B - hh; else if (pos == 1) d.rc.R = d.rc.L + hh; else d.rc.L = d.rc.R - hh; }
        d.rc = mr; Side(); Native.SHAppBarMessage(2, ref d); Side(); Native.SHAppBarMessage(3, ref d);
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (byte[], byte[])> baked = new();
    void LoadIcon(DockItem it)
    {
        if (it.Kind == Kind.Sep) return;
        var owner = r;
        Icons.Queue(() =>
        {
            string key = $"{it.Kind}|{it.Pin?.Aumid}|{it.Pin?.Path}|{it.Pin?.Exe}"; byte[] a = null, b = null; if (baked.TryGetValue(key, out var hit)) (a, b) = hit;
            System.Drawing.Bitmap Src(params string[] p) { foreach (var s in p) if (Icons.FromShell(s) is { } x) return x; return Icons.FromResource(@"%SystemRoot%\System32\imageres.dll,-15"); }
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (a == null) switch (it.Kind)
            {
                case Kind.Finder: using (var s = Src(Path.Combine(win, "explorer.exe"))) a = Icons.Bake(s); break;
                case Kind.Apps: using (var s = Icons.AppsIcon()) a = Icons.Bake(s); break;
                case Kind.Update: using (var s = Icons.UpdateIcon()) a = Icons.Bake(s); break;
                case Kind.Downloads: using (var s = Src(DownloadsPath)) a = Icons.Bake(s, false); break;
                case Kind.Trash:
                    using (var s = Icons.FromResource(@"%SystemRoot%\System32\imageres.dll,-55")) a = Icons.Bake(s, false);
                    using (var s = Icons.FromResource(@"%SystemRoot%\System32\imageres.dll,-54")) b = Icons.Bake(s, false); break;
                default:
                    var au = it.Pin.Aumid != null ? "shell:AppsFolder\\" + it.Pin.Aumid : null;
                    using (var s = Src(au, it.Pin.Path, it.Pin.Exe)) a = Icons.Bake(s); break;
            }
            baked[key] = (a, b);
            post.Enqueue(() =>
            {
                if (r != owner) return;
                it.Icon?.Dispose(); it.Icon = r.CreateTexture(a, Icons.Tile, Icons.Tile, true);
                if (b != null) { it.IconAlt?.Dispose(); it.IconAlt = r.CreateTexture(b, Icons.Tile, Icons.Tile, true); }
                dirty = true;
            });
            try { owner.Wake.Set(); } catch { }
        });
    }
    static string DownloadsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    // =============================================================== bucle
    void Loop()
    {
        double start = clock.Elapsed.TotalSeconds, statAt = start + 1; last = start; long f0 = 0, c0 = 0; double cpu0 = 0;
        while (!quit)
        {
            while (Native.PeekMessageW(out var m, 0, 0, 0, 1)) { Native.TranslateMessage(ref m); Native.DispatchMessageW(ref m); }
            while (post.TryDequeue(out var a)) a();
            now = clock.Elapsed.TotalSeconds;
            if (reattach && now >= reattachAt) { reattach = false; CloseMenu(true); Detach(); Attach(mon); }
            if (opt.Bench) dirty = true;
            if (opt.Shot != null) SimulateInput(now - start);

            bool anim = Animating; r.Eco = Hub.Eco; r.Busy = anim || opt.Bench;
            bool frame = shown && (dirty || InActive() || anim);
            if (frame)
            {
                float dt = (float)Math.Clamp(now - last, 0.001, 0.05); dirty = false;
                Pace(now - last); last = now; Update(dt); if (visOff) { Thread.Sleep(8); continue; } Render(); frames++;
                if (opt.Shot != null && now - start > opt.Delay) { r.SaveShot(opt.Shot); quit = true; }
                if (!r.End()) throw new InvalidOperationException("Dispositivo gráfico perdido");
            }
            else
            {
                Native.MsgWaitForMultipleObjectsEx(1, new[] { r.Wake.SafeWaitHandle.DangerousGetHandle() }, 500, 0x4FF, 4);
                last = clock.Elapsed.TotalSeconds - 0.008; run = 0;
            }
            if (opt.Stats && now > statAt)
            {
                double cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;
                File.AppendAllText(Path.Combine(Config.Dir, $"stats{index}.txt"), $"fps={frames - f0} capturas={r.CapturedFrames - c0} despertadas={r.WokenFrames} cpu={(cpu - cpu0) * 100:0.0}% eco={r.Eco} oculto={forceHidden} anim={Animating} items={items.Count}\n");
                f0 = frames; c0 = r.CapturedFrames; cpu0 = cpu; statAt = now + 1;
            }
        }
    }
    // Si las animaciones no llegan a ~36 fps de forma sostenida, el equipo pasa solo al modo ahorro
    int run; double slow; bool visOff;
    void Pace(double dt) { if (++run < 4) { slow = 0; return; } slow = slow * .95 + dt * .05; if (run > 90 && slow > .028) { run = 0; Hub.ReportSlow(); } }

    long lastWoken; bool InActive() { long w = r.WokenFrames; bool c = w != lastWoken; lastWoken = w; return c; }

    static bool Near(float a, float b, float e = 0.004f) => Math.Abs(a - b) < e;
    float MagTarget => cfg.Magnify && hovered && drag == null && menu == null && !resizing ? 1 : 0;
    float HideTarget => forceHidden || cfg.AutoHide && (covered || !cfg.ShowOnDesktop) && !hovered && menu == null && drag == null && !resizing && now - lastHover > 0.45 ? 1 : 0;
    bool Animating
    {
        get
        {
            if (!Near(mag, MagTarget) || !Near(hideT, HideTarget) || poofs.Count > 0 || drag != null) return true;
            if (cfg.AutoHide && (covered || !cfg.ShowOnDesktop) && hideT < 0.5f && !hovered && menu == null) return true;
            if (menu != null && (menuClosing || menuA < 0.996f) || !Near(labelA, LabelTarget)) return true;
            foreach (var i in items)
                if (i.BounceStart >= 0 || !Near(i.Shift, 0, .3f) || !Near(i.Lift, 0, .3f) || !Near(i.Appear, i.Removing ? 0 : 1) || !Near(i.Dot, i.Wins.Count > 0 ? 1 : 0) || !Near(i.Press, i == press && drag == null ? 1 : 0)) return true;
            return false;
        }
    }
    float LabelTarget => (hot >= 0 && hovered && menu == null && !resizing && drag == null) || (drag != null && dragOut && drag.Pinned) ? 1 : 0;

    // =============================================================== lógica por fotograma
    static float To(float a, float b, float rate, float dt) { a += (b - a) * (1 - MathF.Exp(-rate * dt)); return Math.Abs(a - b) < 0.0035f ? b : a; }

    void Cursor()
    {
        if (opt.Shot != null || opt.Sim) return;
        if (opt.Bench) { (mx, my, _, _) = Box(Len / 2 + (barR - barL) * .42f * MathF.Sin((float)now * 1.6f), inset + Gap + T * .5f, 0, 0); return; }     // barrido continuo del cursor
        Native.GetCursorPos(out var p); mx = p.X - ox; my = p.Y - oy;
    }

    void Update(float dt)
    {
        Cursor();
        mag = To(mag, MagTarget, 17, dt); hideT = To(hideT, HideTarget, 13, dt);
        foreach (var i in items)
        {
            bool gone = i.Removing || i == drag && dragOut;
            i.Appear = To(i.Appear, gone ? 0 : 1, 15, dt); i.Shift = To(i.Shift, 0, 16, dt); i.Lift = To(i.Lift, 0, 16, dt);
            i.Dot = To(i.Dot, i.Wins.Count > 0 ? 1 : 0, 12, dt); i.Press = To(i.Press, i == press && drag == null ? 1 : 0, 30, dt);
        }
        for (int k = items.Count - 1; k >= 0; k--) if (items[k].Removing && items[k].Appear <= 0.004f) { items[k].Icon?.Dispose(); items.RemoveAt(k); }
        poofs.RemoveAll(p => now - p.Start > 0.28);
        Layout();
        if (drag != null) DragMove();
        UpdateHover();
        if (menu != null)
        {
            menuA = To(menuA, menuClosing ? 0 : 1, menuClosing ? 22 : 30, dt);
            menuHot = menuClosing ? menuHot : MenuHit();
            if (menuClosing && menuA <= 0.01f) { ClearPreviews(); menu = null; menuItem = null; }
        }
        labelA = To(labelA, LabelTarget, 24, dt);
        PlaceInput();
        // Escondido del todo: ni captura, ni dibuja, ni ocupa sitio en la composición de Windows
        bool off = !forceHidden && hideT > 0.99f && HideTarget == 1;
        if (off != visOff && !forceHidden)
        {
            visOff = off; r.PauseCapture(off);
            if (off) Native.ShowWindow(vis, 0); else Native.SetWindowPos(vis, -1, 0, 0, 0, 0, 0x53);
        }
        if (forceHidden && hideT > 0.99f && shown) { shown = false; Native.ShowWindow(vis, 0); Native.ShowWindow(inp, 0); r.PauseCapture(true); }
    }

    // =============================================================== dibujo
    Vector4 BarTint => dark ? new(.09f, .09f, .11f, cfg.Tinted ? .62f : .30f) : new(.97f, .975f, .99f, cfg.Tinted ? .60f : .20f);
    Glass Pane(float x, float y, float w, float h, float radius) => new()
    {
        X = x, Y = y, W = w, H = h, Radius = Math.Min(radius, h / 2), Opacity = 1, Saturation = 1.35f, Specular = dark ? .62f : .85f,
        ShadowRadius = 20 * S, ShadowAlpha = dark ? .40f : .24f, Tint = dark ? new(.13f, .13f, .15f, .66f) : new(.965f, .97f, .985f, .64f), Blur = 1, Bezel = 11 * S, Refraction = 22 * S
    };
    Vector4 Ink(float a) => dark ? new(a, a, a, a) : new(.05f * a, .05f * a, .06f * a, a);

    Tex Txt(string s, float size, bool semi = false)
    {
        string k = $"{size:0.0}{semi}{s}"; if (texts.TryGetValue(k, out var t)) return t;
        if (texts.Count > 150) { foreach (var v in texts.Values) v.Dispose(); texts.Clear(); }
        var (px, w, h) = Icons.Text(s, size, semi); return texts[k] = r.CreateTexture(px, w, h, false);
    }

    // =============================================================== menú contextual de vidrio
    float RowH(Row q) => (q.Sep ? 11 : 25) * S;
    void OpenMenu(DockItem it)
    {
        menu = it == null ? DockMenu() : ItemMenu(it); menuItem = it; menuClosing = false; menuA = 0; menuHot = -1; labelA = 0;
        ClearPreviews(); menuW = 170 * S; menuH = 12 * S; foreach (var q in menu) { menuH += RowH(q); if (!q.Sep) menuW = Math.Max(menuW, Txt(q.Text, 13.5f * S).W + 50 * S); }
        PlaceMenu(it?.X ?? Along);
    }
    void PlaceMenu(float tip)
    {
        dirty = true; float edge = inset + Gap + T * 1.17f + 12 * S; menuTip = tip;
        if (pos == 0) { menuX = Math.Clamp(menuTip - menuW / 2, 8 * S, W - menuW - 8 * S); menuY = Math.Max(4 * S, H - edge - menuH); }
        else { menuX = pos == 1 ? edge : W - edge - menuW; menuY = Math.Clamp(menuTip - menuH / 2, 8 * S, Math.Max(8 * S, H - menuH - 8 * S)); }
    }
    void CloseMenu(bool now_ = false) { if (menu == null) return; menuClosing = true; if (now_) { ClearPreviews(); menu = null; menuItem = null; menuClosing = false; } dirty = true; }
    int MenuHit()
    {
        if (cards != null) return CardHit();
        if (mx < menuX || mx > menuX + menuW) return -1; float y = menuY + 6 * S;
        for (int k = 0; k < menu.Count; k++) { float h = RowH(menu[k]); if (my >= y && my < y + h) return menu[k].Sep || menu[k].Off ? -1 : k; y += h; }
        return -1;
    }
    void DrawMenu()
    {
        float a = menuA, sl = (1 - a) * 5 * S; var g = Pane(menuX, menuY + (pos == 0 ? sl : 0), menuW, menuH, 13 * S); g.Opacity = a; g.ArrowW = 9 * S; g.ArrowDir = pos;
        if (pos == 0) { g.ArrowX = Math.Clamp(menuTip, menuX + 24 * S, menuX + menuW - 24 * S); g.ArrowY = g.Y + menuH + 9 * S; }
        else { g.ArrowY = Math.Clamp(menuTip, menuY + 24 * S, menuY + menuH - 24 * S); g.ArrowX = pos == 1 ? menuX - 9 * S : menuX + menuW + 9 * S; }
        r.DrawGlass(g);
        float y = g.Y + 6 * S;
        if (cards != null) { DrawCards(a, pos == 0 ? sl : 0); return; }
        for (int k = 0; k < menu.Count; k++)
        {
            var q = menu[k]; float h = RowH(q);
            if (q.Sep) r.DrawSolid(menuX + 16 * S, MathF.Round(y + h / 2), menuW - 32 * S, MathF.Max(1, MathF.Round(S * .8f)), 0, Ink(.16f * a));
            else
            {
                bool on = k == menuHot; if (on) r.DrawSolid(menuX + 6 * S, y, menuW - 12 * S, h, 8 * S, new Vector4(0, .478f, 1, 1) * a);
                var ink = on ? new Vector4(a, a, a, a) : Ink((q.Off ? .38f : .94f) * a); var t = Txt(q.Text, 13.5f * S);
                if (q.Check) { var c = Txt("✓", 12.5f * S, true); r.DrawImage(c, menuX + 13 * S, MathF.Round(y + (h - c.H) / 2), c.W, c.H, ink); }
                r.DrawImage(t, MathF.Round(menuX + 28 * S), MathF.Round(y + (h - t.H) / 2), t.W, t.H, ink);
            }
            y += h;
        }
    }
    static string Cut(string s, int n = 46) => s.Length > n ? s[..(n - 1)].TrimEnd() + "…" : s;

    List<Row> ItemMenu(DockItem it)
    {
        var m = new List<Row>(); nint fg = Native.GetForegroundWindow();
        foreach (var w in it.Wins.Take(10)) m.Add(new() { Text = Cut(w.Title), Check = w.H == fg, Act = () => Apps.Activate(w.H) });
        if (m.Count > 0) m.Add(new() { Sep = true });
        switch (it.Kind)
        {
            case Kind.Finder: m.Add(new() { Text = "Nueva ventana del Explorador", Act = () => Apps.Launch("explorer.exe") }); break;
            case Kind.Apps: m.Add(new() { Text = "Abrir Inicio", Act = StartMenu }); m.Add(new() { Text = "Configuración de Windows", Act = () => Apps.Launch("ms-settings:") }); break;
            case Kind.Update: m.Add(new() { Text = UpdateLabel, Off = Updater.Working, Act = () => _ = Updater.Install() }); m.Add(new() { Text = "Ajustes del Dock…", Act = Hub.ShowSettings }); break;
            case Kind.Downloads: m.Add(new() { Text = "Abrir «Descargas»", Act = () => Apps.Launch(DownloadsPath) }); break;
            case Kind.Trash:
                m.Add(new() { Text = "Abrir", Act = () => Apps.Launch("shell:RecycleBinFolder") });
                m.Add(new() { Text = "Vaciar papelera…", Off = !trashFull, Act = () => Icons.Queue(() => { Native.SHEmptyRecycleBinW(0, null, 0); QueryTrash(); }) }); break;   // Windows pide confirmación
            default:
                m.Add(it.Pinned ? new() { Text = "Eliminar del Dock", Act = () => Unpin(it) } : new() { Text = "Mantener en el Dock", Act = () => { it.Pinned = true; SavePins(); } });
                if (it.Pin.Exe != null && Path.IsPathRooted(it.Pin.Exe)) m.Add(new() { Text = "Mostrar en el Explorador", Act = () => Apps.Launch("explorer.exe", $"/select,\"{it.Pin.Exe}\"") });
                m.Add(new() { Sep = true });
                m.Add(new() { Text = it.Wins.Count > 0 ? "Nueva ventana" : "Abrir", Act = () => Launch(it) }); break;
        }
        if (it.Wins.Count > 0)
        {
            var ws = it.Wins.ToList();
            m.Add(new() { Text = "Ocultar", Act = () => { foreach (var w in ws) Native.ShowWindowAsync(w.H, 6); } });
            m.Add(new() { Text = it.Kind == Kind.Finder ? "Cerrar ventanas" : "Salir", Act = () => { foreach (var w in ws) Native.PostMessageW(w.H, 0x10, 0, 0); } });
        }
        return m;
    }
    static List<Row> DockMenu()
    {
        var c = Hub.Cfg; Row Set(string t, bool on, Action a) => new() { Text = t, Check = on, Act = () => { a(); Hub.Changed(); } };
        return new()
        {
            Set("Ocultar automáticamente", c.AutoHide, () => c.AutoHide = !c.AutoHide),
            Set("Ampliación", c.Magnify, () => c.Magnify = !c.Magnify),
            new() { Sep = true },
            Set("Posición: izquierda", c.Position == "left", () => c.Position = "left"),
            Set("Posición: abajo", c.Position == "bottom", () => c.Position = "bottom"),
            Set("Posición: derecha", c.Position == "right", () => c.Position = "right"),
            new() { Sep = true },
            new() { Text = "Ajustes del Dock…", Act = Hub.ShowSettings },
            new() { Sep = true },
            new() { Text = "Salir de LiquidDock", Act = Hub.Quit },
        };
    }

    // =============================================================== acciones
    static void StartMenu() { Native.keybd_event(0x5B, 0, 0, 0); Native.keybd_event(0x5B, 0, 2, 0); }
    void Launch(DockItem it)
    {
        if (it.Wins.Count == 0) { it.Launching = true; if (cfg.Bounce) it.BounceStart = now; }
        var p = it.Pin; Icons.Queue(() => Apps.Launch(p.Path ?? p.Exe)); dirty = true;
    }
    void Click(DockItem it)
    {
        switch (it.Kind)
        {
            case Kind.Apps: StartMenu(); return;
            case Kind.Update: if (!Updater.Working) { if (cfg.Bounce) it.BounceStart = now; _ = Task.Run(Updater.Install); } return;
            case Kind.Downloads: Apps.Launch(DownloadsPath); return;
            case Kind.Trash: Apps.Launch("shell:RecycleBinFolder"); return;
            case Kind.Finder when it.Wins.Count == 0: Apps.Launch("explorer.exe"); return;
        }
        Refresh();
        if (it.Wins.Count == 0) { Launch(it); return; }
        if (it.Wins.Count > 1 && cfg.Previews) { OpenPreviews(it); return; }
        nint fg = Native.GetForegroundWindow(); int k = it.Wins.FindIndex(w => w.H == fg);
        if (k < 0) Apps.Activate((it.Wins.Find(w => !Native.IsIconic(w.H)) ?? it.Wins[0]).H);
        else if (it.Wins.Count > 1) Apps.Activate(it.Wins[^1].H);                 // ya activa: pasa a la siguiente ventana
        else if (cfg.MinimizeOnClick) Native.ShowWindowAsync(fg, 6);
    }
    void Unpin(DockItem it)
    {
        it.Pinned = false; if (it.Wins.Count == 0) it.Removing = true; SavePins(); dirty = true;
    }
    void SavePins() { lock (cfg) cfg.Pins = items.Where(i => i.Pinned && !i.Removing).Select(i => i.Pin).ToList(); Hub.Changed(); }

    void DragMove()
    {
        bool wasOut = dragOut; dragOut = Depth > barF + T * .75f && drag.Pinned; if (wasOut != dragOut) dirty = true;
        if (dragOut) return;
        int k = items.IndexOf(drag);
        while (k > 0 && items[k - 1].Movable && Along - grab < items[k - 1].Rest) { Swap(k, k - 1); k--; }
        while (k < items.Count - 1 && items[k + 1].Movable && Along - grab > items[k + 1].Rest) { Swap(k, k + 1); k++; }
    }
    void Swap(int a, int b)
    {
        var other = items[b]; float was = other.X; (items[a], items[b]) = (items[b], items[a]); Layout(); other.Shift += was - other.X;
    }
    void EndDrag()
    {
        var it = drag; drag = null; press = null;
        if (dragOut && it.Pinned)
        {
            var (px, py, pw, ph) = Box(Along - grab, Depth, 0, 0); poofs.Add(new() { T = it.Icon, X = px, Y = py, Size = T, Start = now });
            it.Pinned = false;
            if (it.Wins.Count == 0) { items.Remove(it); }
        }
        else
        {
            Layout(); it.Shift = Along - grab - it.X; it.Lift = 0; it.Lift = Depth - T / 2 - TileN(it);
            if (!it.Pinned && items.Skip(items.IndexOf(it) + 1).Any(i => i.Pinned)) it.Pinned = true;      // colocada entre las fijas: se queda
        }
        dragOut = false; SavePins(); dirty = true;
    }

    void Drop(nint hd)
    {
        var files = new List<string>(); uint n = Native.DragQueryFileW(hd, 0xFFFFFFFF, null, 0);
        for (uint i = 0; i < n; i++) { var sb = new StringBuilder(1024); Native.DragQueryFileW(hd, i, sb, 1024); files.Add(sb.ToString()); }
        Native.DragFinish(hd); Cursor(); Layout();
        int at = items.FindIndex(i => i.Kind != Kind.Sep && Math.Abs(Along - i.X) <= i.Wd / 2); var it = at >= 0 ? items[at] : null;
        if (it?.Kind == Kind.Trash)
        {
            Icons.Queue(() => { var op = new SHFILEOPSTRUCT { func = 3, from = string.Join('\0', files) + "\0\0", flags = 0x40 }; Native.SHFileOperationW(ref op); QueryTrash(); });
            return;
        }
        var apps = files.Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ToList();
        if (apps.Count == 0) { if (it?.Kind == Kind.App && it.Pin.Exe != null && Path.IsPathRooted(it.Pin.Exe)) Apps.Launch(it.Pin.Exe, string.Join(' ', files.Select(f => $"\"{f}\""))); return; }
        int pos = Math.Clamp(at < 0 ? int.MaxValue : at, Math.Min(FirstApp, EndApps), EndApps);
        foreach (var f in apps)
        {
            var p = f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Apps.FromShortcut(f) : new Pin { Name = Apps.NameOf(f, null), Path = f, Exe = f };
            if (p == null || items.Any(i => i.Pinned && i.Pin?.Path == p.Path)) continue;
            var ni = new DockItem { Kind = Kind.App, Name = p.Name, Pin = p, Pinned = true }; items.Insert(pos++, ni); LoadIcon(ni);
        }
        SavePins(); Refresh(); dirty = true;
    }

    // =============================================================== estado del sistema
    static bool Match(DockItem i, WinInfo w)
    {
        if (i.Removing) return false;
        bool exp = Path.GetFileName(w.Exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
        if (i.Kind == Kind.Finder) return exp; if (i.Kind != Kind.App || exp) return false;
        if (i.Pin.Aumid != null || w.Aumid != null && i.Pin.Exe == null) return i.Pin.Aumid == w.Aumid;
        return Apps.FileKey(i.Pin.Exe) == Apps.FileKey(w.Exe);
    }
    void Refresh()
    {
        if (drag != null) return;
        var ws = Apps.Windows(); var by = new Dictionary<DockItem, List<WinInfo>>();
        foreach (var w in ws)
        {
            var it = items.Find(i => Match(i, w));
            if (it == null)
            {
                if (Path.GetFileName(w.Exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) continue;
                it = new DockItem { Kind = Kind.App, Name = Apps.NameOf(w.Exe, w.Aumid), Pin = new Pin { Exe = w.Exe, Aumid = w.Aumid, Path = w.Aumid != null ? "shell:AppsFolder\\" + w.Aumid : w.Exe } };
                it.Pin.Name = it.Name; items.Insert(EndApps, it); LoadIcon(it); dirty = true;
            }
            if (!by.TryGetValue(it, out var l)) by[it] = l = new(); l.Add(w);
        }
        foreach (var i in items)
        {
            var l = by.GetValueOrDefault(i) ?? new(); if (l.Count != i.Wins.Count) dirty = true; i.Wins = l;
            if (i.Kind == Kind.App && !i.Pinned && l.Count == 0 && !i.Removing) { i.Removing = true; dirty = true; }
        }
        zwins = opt.Empty ? new() : ws; Cover();
        SyncPreviews();
        // Pantalla completa (juegos, vídeo): el dock se retira y deja de capturar
        bool full = false;
        foreach (var w in ws)
        {
            if (Native.IsIconic(w.H) || Native.MonitorFromWindow(w.H, 2) != mon) continue;
            Native.GetWindowRect(w.H, out var q); long st = Native.GetWindowLongPtrW(w.H, -16);
            full = q.L <= mr.L && q.T <= mr.T && q.R >= mr.R && q.B >= mr.B && !(Native.IsZoomed(w.H) && (st & 0xC00000) == 0xC00000); break;
        }
        if (full != forceHidden && opt.Shot == null)
        {
            forceHidden = full; dirty = true; if (full) CloseMenu(true);
            else if (!shown) { shown = true; visOff = false; r.PauseCapture(false); Native.ShowWindow(vis, 8); Native.ShowWindow(inp, 8); inRect = default; }
        }
    }
    void QueryTrash()
    {
        var q = new SHQUERYRBINFO { cb = Marshal.SizeOf<SHQUERYRBINFO>() }; if (Native.SHQueryRecycleBinW(null, ref q) != 0) return;
        bool f = q.count > 0; if (f != trashFull) { trashFull = f; post.Enqueue(() => dirty = true); r.Wake.Set(); }
    }
    void Reattach(double delay) { reattach = true; reattachAt = now + delay; }

    void Tick()
    {
        tick++;
        if (now > appBarAt) { appBarAt = double.MaxValue; AppBar(); }
        if (tick % 2 == 0 && cfg.AutoHide) Cover();
        if (tick % 8 == 1) { Refresh(); bool d = Dark; if (d != dark) { dark = d; dirty = true; } if (shown && !visOff && tick % 40 == 1) { Native.SetWindowPos(vis, -1, 0, 0, 0, 0, 0x13); if (cards != null) Native.SetWindowPos(host, -1, 0, 0, 0, 0, 0x13); } }
        if (tick % 30 == 1) Icons.Queue(QueryTrash);
        if (hovered) dirty = true;
        if (menu != null && !menuClosing && !opt.Sim)
        {
            Native.GetCursorPos(out var c); bool inside = c.X >= inRect.L && c.X < inRect.R && c.Y >= inRect.T && c.Y < inRect.B;
            if (Native.GetAsyncKeyState(0x1B) < 0 || !inside && (Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0)) CloseMenu();
        }
    }

    // =============================================================== mensajes
    nint Proc(nint h, uint m, nint w, nint l)
    {
        if (h != inp || inp == 0) return m == 0x21 ? 3 : Native.DefWindowProcW(h, m, w, l);
        if (m == msgShell && msgShell != 0)
        {
            int code = (int)w & 0xFFFF;
            if (code == 0x8006) { var it = items.Find(i => i.Wins.Any(x => x.H == l)); if (it != null && it.BounceStart < 0 && l != Native.GetForegroundWindow()) { it.BounceStart = now; it.BounceCount = 1; dirty = true; } }
            else if (code is 1 or 2 or 4 or 0x8004 or 6) Refresh();
            return 0;
        }
        if (m == msgTaskbar && msgTaskbar != 0) { if (!opt.Test) { appbar = false; if (cfg.HideWindowsTaskbar) Taskbar.Hide(); Hub.RequestRebuild(true); } return 0; }
        if (opt.Sim)   // pruebas automáticas: las coordenadas llegan en el mensaje
        {
            if (m is >= 0x200 and <= 0x205) { mx = (short)(l & 0xFFFF); my = (short)(l >> 16 & 0xFFFF); }
            if (m == 0x8002) { r.Begin(); Render(); r.SaveShot(Path.Combine(Config.Dir, $"sim{w}.png")); r.End(); File.WriteAllLines(Path.Combine(Config.Dir, $"sim{w}.txt"), items.Select((i, k) => $"{k};{i.Kind};{i.Name};{Box(i.X, barN + T * .55f, 0, 0).x:0};{Box(i.X, barN + T * .55f, 0, 0).y:0};{i.Pinned};{i.Wins.Count};{i.Removing};{i.BounceStart >= 0}").Append($"menu;{menuX:0};{menuY:0};{menu?.Count};mx={mx:0};my={my:0};hov={hovered};fh={forceHidden};bar={barL:0}-{barR:0};N={barN:0};F={barF:0};W={W};H={H};pos={pos};cubierto={covered};hideT={hideT}")); return 0; }
        }
        switch (m)
        {
            case 0x21: return 3;                                                    // WM_MOUSEACTIVATE: nunca roba el foco
            case 0x113: Tick(); return 0;
            case 0x7E: case 0x2E0: Hub.RequestRebuild(); return 0;                          // cambio de resolución o escala
            case WM_APPBAR: if (w == 1 && appbar) AppBar(); return 0;
            case 0x233: Drop(w); return 0;
            case 0x20: Native.SetCursor(Native.LoadCursorW(0, menu == null && (resizing || SepAt() >= 0 && Depth < barF) ? (pos == 0 ? 32645 : 32644) : 32512)); return 1;
            case 0x2A3: dirty = true; return 0;
            case 0x200:
                {
                    var t = new TRACKMOUSEEVENT { cb = Marshal.SizeOf<TRACKMOUSEEVENT>(), flags = 2, hwnd = inp }; Native.TrackMouseEvent(ref t); Cursor(); dirty = true;
                    if (resizing) { cfg.TileSize = Math.Clamp(resizeStart + (Depth - pressD) / S * .8f, 32, 110); cfg.MagnifiedSize = Math.Max(cfg.MagnifiedSize, cfg.TileSize); }
                    else if (press is { Movable: true } && drag == null && MathF.Abs(mx - pressX) + MathF.Abs(my - pressY) > 8 * S) { drag = press; dragOut = false; }
                    return 0;
                }
            case 0x201:
                Cursor(); dirty = true;
                if (menu != null) { if (MenuHit() < 0 && !(mx >= menuX && mx <= menuX + menuW && my >= menuY && my <= menuY + menuH)) CloseMenu(); return 0; }
                UpdateHover(); pressX = mx; pressY = my; pressD = Depth;
                if (hot >= 0) { press = items[hot]; grab = Along - press.X; Native.SetCapture(inp); }
                else if (SepAt() >= 0) { resizing = true; resizeStart = cfg.TileSize; Native.SetCapture(inp); }
                return 0;
            case 0x202:
                {
                    Cursor(); dirty = true; releasing = true; Native.ReleaseCapture(); releasing = false;   // avisa con 0x215 en el acto
                    if (resizing) { resizing = false; Hub.Changed(); return 0; }
                    if (drag != null) { EndDrag(); return 0; }
                    if (menu != null) { int k = MenuHit(); if (k >= 0 && !menuClosing && !ClickClose(k)) { var a = menu[k].Act; CloseMenu(); a?.Invoke(); } press = null; return 0; }
                    UpdateHover(); var it = press; press = null; if (it != null && hot >= 0 && items[hot] == it) Click(it);
                    return 0;
                }
            case 0x205:
                Cursor(); if (menu != null) { CloseMenu(); return 0; }
                UpdateHover(); if (hovered) OpenMenu(hot >= 0 ? items[hot] : null); return 0;
            case 0x215: if (releasing) return 0; if (drag != null && l != inp) EndDrag(); press = null; resizing = false; return 0;
        }
        return Native.DefWindowProcW(h, m, w, l);
    }

    // Diagnóstico: coloca un cursor simulado sin tocar el ratón real
    void SimulateInput(double t)
    {
        dirty = true; int k = opt.Hover >= 0 ? opt.Hover : opt.Menu;
        if (k < 0 || k >= items.Count) { mx = -9999; my = 0; return; }
        (mx, my, _, _) = Box(items[k].Rest, inset + Gap + T * .5f, 0, 0);
        if (opt.Menu >= 0 && t > opt.Delay - .7 && menu == null) OpenMenu(items[k].Kind == Kind.Sep ? null : items[k]);
        if (menu != null) { mx = menuX + 60 * S; my = menuY + 6 * S + 12 * S; }
    }
}
