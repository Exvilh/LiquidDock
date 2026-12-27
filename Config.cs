using System.Text.Json;

namespace LiquidDock;

public sealed class Pin
{
    public string Name { get; set; } public string Path { get; set; } public string Exe { get; set; } public string Aumid { get; set; }
    public bool Same(Pin o) => o != null && (ReferenceEquals(this, o) || Aumid != null && Aumid == o.Aumid || Path != null && string.Equals(Path, o.Path, StringComparison.OrdinalIgnoreCase));
}

public sealed class Config
{
    public float TileSize { get; set; } = 60;           // tamaño en reposo (unidades a 100 %)
    public float MagnifiedSize { get; set; } = 112;     // tamaño máximo con ampliación
    public bool Magnify { get; set; } = true;
    public string Position { get; set; } = "bottom";    // bottom | left | right
    public bool AllScreens { get; set; } = true;
    public bool AutoHide { get; set; } = false;
    public bool ShowOnDesktop { get; set; } = true;     // con ocultación: visible mientras ninguna ventana lo tape
    public bool Bounce { get; set; } = true;
    public bool Previews { get; set; } = true;          // miniaturas al hacer clic si hay varias ventanas
    public bool Indicators { get; set; } = true;
    public bool ShowApps { get; set; } = true;
    public bool ShowDownloads { get; set; } = true;
    public bool ShowTrash { get; set; } = true;
    public bool HideWindowsTaskbar { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public bool MinimizeOnClick { get; set; } = false;
    public bool Tinted { get; set; } = false;           // vidrio transparente / tintado
    public string Theme { get; set; } = "auto";         // auto | light | dark
    public string Performance { get; set; } = "auto";  // auto | high | low
    public bool CheckUpdates { get; set; } = true;
    public List<Pin> Pins { get; set; }

    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".liquiddock");
    static string File_ => Path.Combine(Dir, "config.json");
    static readonly JsonSerializerOptions opt = new() { WriteIndented = true };
    static readonly object gate = new();
    public static bool ReadOnly;

    public static Config Load()
    {
        Directory.CreateDirectory(Dir);
        try { if (File.Exists(File_)) return JsonSerializer.Deserialize<Config>(File.ReadAllText(File_)) ?? new(); }
        catch { try { File.Copy(File_, File_ + ".roto", true); } catch { } }
        return new();
    }
    public void Save()
    {
        if (ReadOnly) return;
        lock (gate) try { var t = File_ + ".tmp"; File.WriteAllText(t, JsonSerializer.Serialize(this, opt)); File.Move(t, File_, true); } catch { }
    }
}
