using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiquidDock;

public sealed class AppEntry : INotifyPropertyChanged
{
    public string Name { get; set; } public Pin Pin { get; set; } ImageSource icon; internal bool Asked;
    public event PropertyChangedEventHandler PropertyChanged;
    public ImageSource Icon
    {
        get { if (!Asked) { Asked = true; SettingsWindow.LoadIcon(Pin, 64, i => { icon = i; PropertyChanged?.Invoke(this, new(nameof(Icon))); }); } return icon; }   // solo los visibles
    }
}

public partial class SettingsWindow : Window
{
    static Config C => Hub.Cfg;
    readonly List<Action> syncs = new(); bool syncing; StackPanel pinBox; List<Pin> shownPins; List<AppEntry> apps; bool? dark;

    public SettingsWindow()
    {
        InitializeComponent(); Theme(); BuildPage(); Sync();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { if (Sheet.Visibility == Visibility.Visible) OnCancel(null, null); else Close(); e.Handled = true; } };
        SourceInitialized += (_, _) => { int round = 2; Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, ref round, 4); };
    }

    void Theme()
    {
        bool d = Hub.IsDark; if (dark == d) return; dark = d;
        void B(string k, string c) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze(); Resources[k] = b; }
        B("Bg", d ? "#1F1F21" : "#F2F2F6"); B("Card", d ? "#2B2B2E" : "#FFFFFF"); B("Line", d ? "#18FFFFFF" : "#14000000"); B("Ink", d ? "#F2F2F4" : "#1C1C1E");
        B("Sub", d ? "#A3A3AA" : "#6B6B72"); B("Track", d ? "#55555B" : "#D3D3D9"); B("Push", d ? "#3E3E43" : "#E3E3E8"); B("PushHot", d ? "#4B4B51" : "#D7D7DD");
    }

    // ------------------------------------------------------------ piezas
    StackPanel Group(string title)
    {
        if (title != null) Page.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new(8, 18, 0, 8) });
        var p = new StackPanel(); var b = new Border { CornerRadius = new(11), BorderThickness = new(1), Child = p, Padding = new(14, 0, 14, 0) };
        b.SetResourceReference(Border.BackgroundProperty, "Card"); b.SetResourceReference(Border.BorderBrushProperty, "Line"); Page.Children.Add(b); return p;
    }
    static void Add(StackPanel g, FrameworkElement row)
    {
        if (g.Children.Count > 0) { var l = new Border { Height = 1 }; l.SetResourceReference(Border.BackgroundProperty, "Line"); g.Children.Add(l); }
        g.Children.Add(row);
    }
    static Grid Row(string text, string note, FrameworkElement ctl)
    {
        var g = new Grid { MinHeight = 44 }; g.ColumnDefinitions.Add(new()); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 8, 16, 8) }; t.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        if (note != null) { var n = new TextBlock { Text = note, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) }; n.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); t.Children.Add(n); }
        g.Children.Add(t); ctl.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(ctl, 1); g.Children.Add(ctl);
        System.Windows.Automation.AutomationProperties.SetName(ctl, text); return g;
    }
    void Toggle(StackPanel g, string text, string note, Func<bool> get, Action<bool> set, Func<bool> enabled = null)
    {
        var c = new CheckBox { Style = (Style)Resources["Switch"] };
        c.Click += (_, _) => { set(c.IsChecked == true); Hub.Changed(); };
        syncs.Add(() => { c.IsChecked = get(); c.IsEnabled = enabled?.Invoke() ?? true; }); Add(g, Row(text, note, c));
    }
    void Slide(StackPanel g, string text, string lo, string hi, double min, double max, Func<double> get, Action<double> set, Func<bool> enabled = null)
    {
        var s = new Slider { Minimum = min, Maximum = max, Width = 210, LargeChange = 8, SmallChange = 2 };
        s.ValueChanged += (_, e) => { if (syncing) return; set(e.NewValue); Hub.Changed(); };
        TextBlock L(string t) { var b = new TextBlock { Text = t, FontSize = 11.5, Margin = new(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; b.SetResourceReference(TextBlock.ForegroundProperty, "Sub"); return b; }
        var p = new StackPanel { Orientation = Orientation.Horizontal }; p.Children.Add(L(lo)); p.Children.Add(s); p.Children.Add(L(hi));
        syncs.Add(() => { if (!s.IsMouseCaptureWithin) s.Value = get(); s.IsEnabled = enabled?.Invoke() ?? true; });
        Add(g, Row(text, null, p)); System.Windows.Automation.AutomationProperties.SetName(s, text);
    }
    void Choice(StackPanel g, string text, string note, (string key, string label)[] opts, Func<string> get, Action<string> set)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal }; var b = new Border { CornerRadius = new(8), Padding = new(2), Child = p }; b.SetResourceReference(Border.BackgroundProperty, "Push");
        var name = "g" + syncs.Count;
        foreach (var (key, label) in opts)
        {
            var rb = new RadioButton { Content = label, GroupName = name, Style = (Style)Resources["Segment"] }; rb.Click += (_, _) => { set(key); Hub.Changed(); };
            p.Children.Add(rb); syncs.Add(() => rb.IsChecked = get() == key);
        }
        Add(g, Row(text, note, b));
    }

    // ------------------------------------------------------------ contenido
    void BuildPage()
    {
        var g = Group(null);
        Slide(g, "Tamaño", "Pequeño", "Grande", 32, 110, () => C.TileSize, v => { C.TileSize = (float)v; C.MagnifiedSize = Math.Max(C.MagnifiedSize, C.TileSize); });
        Toggle(g, "Ampliación", null, () => C.Magnify, v => C.Magnify = v);
        Slide(g, "Tamaño ampliado", "Mín.", "Máx.", 40, 200, () => C.MagnifiedSize, v => C.MagnifiedSize = Math.Max((float)v, C.TileSize), () => C.Magnify);
        Choice(g, "Posición en la pantalla", null, new[] { ("left", "Izquierda"), ("bottom", "Abajo"), ("right", "Derecha") }, () => C.Position, v => C.Position = v);
        Choice(g, "Mostrar en", null, new[] { ("all", "Todas las pantallas"), ("main", "Solo la principal") }, () => C.AllScreens ? "all" : "main", v => C.AllScreens = v == "all");

        g = Group("Comportamiento");
        Toggle(g, "Ocultar y mostrar el Dock automáticamente", null, () => C.AutoHide, v => C.AutoHide = v);
        Toggle(g, "Mantenerlo visible en el escritorio", "Solo se oculta cuando una ventana lo tapa.", () => C.ShowOnDesktop, v => C.ShowOnDesktop = v, () => C.AutoHide);
        Toggle(g, "Animar al abrir apps", null, () => C.Bounce, v => C.Bounce = v);
        Toggle(g, "Mostrar indicadores de apps abiertas", null, () => C.Indicators, v => C.Indicators = v);
        Toggle(g, "Mostrar miniaturas de las ventanas", "Al hacer clic en una app con varias ventanas abiertas.", () => C.Previews, v => C.Previews = v);
        Toggle(g, "Minimizar al hacer clic en la app activa", null, () => C.MinimizeOnClick, v => C.MinimizeOnClick = v);

        g = Group("Apariencia");
        Choice(g, "Aspecto", null, new[] { ("auto", "Automático"), ("light", "Claro"), ("dark", "Oscuro") }, () => C.Theme, v => C.Theme = v);
        Choice(g, "Liquid Glass", null, new[] { ("clear", "Transparente"), ("tint", "Tintado") }, () => C.Tinted ? "tint" : "clear", v => C.Tinted = v == "tint");

        Choice(g, "Rendimiento", "Ahorro usa un vidrio más sencillo y menos fotogramas. Automático lo activa en equipos modestos o con ahorro de batería.", new[] { ("auto", "Automático"), ("high", "Calidad"), ("low", "Ahorro") }, () => C.Performance, v => C.Performance = v);

        g = Group("Elementos del Dock");
        Toggle(g, "Aplicaciones", "Abre el menú Inicio.", () => C.ShowApps, v => C.ShowApps = v);
        Toggle(g, "Descargas", null, () => C.ShowDownloads, v => C.ShowDownloads = v);
        Toggle(g, "Papelera", null, () => C.ShowTrash, v => C.ShowTrash = v);

        g = Group("Apps ancladas"); pinBox = new StackPanel(); Add(g, pinBox);
        var add = new Button { Content = "Añadir app…", Style = (Style)Resources["PushBtn"] }; add.Click += (_, _) => OpenSheet(); Add(g, Row("Para cambiar el orden, arrastra los iconos en el propio Dock.", null, add));

        g = Group("Actualizaciones"); UpdateRow(g);
        Toggle(g, "Buscar actualizaciones automáticamente", "Consulta GitHub cada pocas horas y avisa con un icono en el Dock.", () => C.CheckUpdates, v => C.CheckUpdates = v);

        g = Group("Sistema");
        Toggle(g, "Abrir al iniciar sesión", null, () => C.AutoStart, Hub.SetAutoStart);
        Toggle(g, "Ocultar la barra de tareas de Windows", null, () => C.HideWindowsTaskbar, Hub.SetTaskbarHidden);

        var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 16, 0, 0) };
        var reset = new Button { Content = "Restablecer ajustes", Style = (Style)Resources["PushBtn"], Margin = new(0, 0, 8, 0), ToolTip = "Conserva tus apps ancladas" }; reset.Click += (_, _) => Reset();
        var quit = new Button { Content = "Salir de LiquidDock", Style = (Style)Resources["PushBtn"] }; quit.Click += (_, _) => Hub.Quit();
        foot.Children.Add(reset); foot.Children.Add(quit); Page.Children.Add(foot);
    }
    void UpdateRow(StackPanel g)
    {
        var b = new Button { Style = (Style)Resources["PushBtn"] }; var row = Row("LiquidDock " + Updater.Current, " ", b); var note = (TextBlock)((StackPanel)row.Children[0]).Children[1];
        b.Click += (_, _) => { if (Updater.HasNew) _ = Task.Run(Updater.Install); else _ = Task.Run(() => Updater.Check(false)); };
        syncs.Add(() =>
        {
            note.Text = Updater.State switch
            {
                Updater.St.Checking => "Buscando…", Updater.St.Latest => "Tienes la última versión.", Updater.St.Downloading => $"Descargando la versión {Updater.New}… {Updater.Percent / 10 * 10} %",
                Updater.St.Installing => "Instalando… el Dock se reiniciará solo.", Updater.St.Failed => Updater.Error, _ => Updater.HasNew ? $"Hay una versión nueva: {Updater.New}." : "Las versiones nuevas se descargan de GitHub."
            };
            b.Content = Updater.HasNew ? "Actualizar" : "Buscar actualizaciones"; b.IsEnabled = !Updater.Working; System.Windows.Automation.AutomationProperties.SetName(b, (string)b.Content);
        });
        Add(g, row);
    }
    static void Reset()
    {
        var d = new Config(); bool bar = C.HideWindowsTaskbar;
        foreach (var p in typeof(Config).GetProperties().Where(p => p.CanWrite && p.Name is not (nameof(Config.Pins) or nameof(Config.HideWindowsTaskbar) or nameof(Config.AutoStart)))) p.SetValue(C, p.GetValue(d));
        if (bar != d.HideWindowsTaskbar) Hub.SetTaskbarHidden(d.HideWindowsTaskbar);
        if (C.AutoStart != d.AutoStart) Hub.SetAutoStart(d.AutoStart);
        Hub.Changed();
    }

    public void Sync()
    {
        syncing = true; Theme(); foreach (var s in syncs) s(); syncing = false;
        if (shownPins != null && shownPins.SequenceEqual(C.Pins)) return;
        shownPins = C.Pins.ToList(); pinBox.Children.Clear();
        foreach (var p in shownPins)
        {
            var row = new Grid { MinHeight = 40 }; row.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new()); row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var img = new Image { Width = 34, Height = 34, Margin = new(-3, 0, 7, 0) }; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality); LoadIcon(p, 72, i => img.Source = i, true);
            var name = new TextBlock { Text = p.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var del = new Button { Content = "Quitar", Style = (Style)Resources["PushBtn"], VerticalAlignment = VerticalAlignment.Center }; System.Windows.Automation.AutomationProperties.SetName(del, "Quitar " + p.Name); del.Click += (_, _) => Hub.RemovePin(p);
            Grid.SetColumn(name, 1); Grid.SetColumn(del, 2); row.Children.Add(img); row.Children.Add(name); row.Children.Add(del); pinBox.Children.Add(row);
        }
    }

    internal static void LoadIcon(Pin p, int size, Action<ImageSource> done, bool tile = false)
    {
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        Icons.Queue(() =>
        {
            using var b = (p.Aumid != null ? Icons.FromShell("shell:AppsFolder\\" + p.Aumid) : null) ?? Icons.FromShell(p.Path) ?? Icons.FromShell(p.Exe); if (b == null) return;
            using var t = tile ? Icons.ToBitmap(Icons.Bake(b), Icons.Tile, Icons.Tile) : null;
            using var s = new System.Drawing.Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = System.Drawing.Graphics.FromImage(s)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(t ?? b, 0, 0, size, size); }
            var src = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, Icons.Bytes(s), size * 4); src.Freeze(); ui.BeginInvoke(() => done(src));
        });
    }

    // ------------------------------------------------------------ añadir app
    void OpenSheet()
    {
        Sheet.Visibility = Visibility.Visible; Search.Text = ""; Search.Focus(); if (apps != null) { OnSearch(null, null); return; }
        var t = new Thread(() =>
        {
            var l = new List<AppEntry>();
            try
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                foreach (dynamic it in sh.NameSpace("shell:AppsFolder").Items())
                {
                    string name = it.Name, id = it.Path; if (string.IsNullOrEmpty(id) || id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                    string exe = null; bool store = id.Contains('!'); if (!store) try { exe = it.ExtendedProperty("System.Link.TargetParsingPath") as string; } catch { }
                    if (!store && exe != null && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;       // manuales, enlaces...
                    l.Add(new AppEntry { Name = name, Pin = new Pin { Name = name, Path = "shell:AppsFolder\\" + id, Aumid = store ? id : null, Exe = exe } });
                }
            }
            catch (Exception e) { Program.Log(e.ToString()); }
            Dispatcher.BeginInvoke(() => { apps = l.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); OnSearch(null, null); });
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    void OnSearch(object s, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        if (apps != null) AppList.ItemsSource = apps.Where(a => a.Name.Contains(Search.Text, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }
    void OnPick(object s, SelectionChangedEventArgs e) => AddBtn.IsEnabled = AppList.SelectedItem != null;
    void OnAdd(object s, RoutedEventArgs e) { if (AppList.SelectedItem is AppEntry a) { Hub.AddPin(a.Pin); OnCancel(null, null); } }
    void OnCancel(object s, RoutedEventArgs e) => Sheet.Visibility = Visibility.Collapsed;

    void OnClose(object s, RoutedEventArgs e) => Close();
    void OnMin(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMax(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>Diagnóstico: página completa y selector de apps, en dos imágenes.</summary>
    internal void SaveShot(string path)
    {
        void Save(string f, FrameworkElement root)
        {
            UpdateLayout(); double h = Math.Max(root.ActualHeight, 1);
            var rt = new RenderTargetBitmap((int)root.ActualWidth, (int)h, 96, 96, PixelFormats.Pbgra32); var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) { dc.DrawRectangle(Background, null, new(0, 0, root.ActualWidth, h)); dc.DrawRectangle(new VisualBrush(root), null, new(0, 0, root.ActualWidth, h)); }
            rt.Render(dv); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rt)); using var fs = File.Create(f); enc.Save(fs);
        }
        Save(path, Page);
        if (Hub.Opt.Menu >= 0) { OpenSheet(); var end = DateTime.Now.AddSeconds(6); while (DateTime.Now < end) { Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background); Thread.Sleep(20); } Save(Path.ChangeExtension(path, ".apps.png"), (FrameworkElement)Content); }
    }
}
