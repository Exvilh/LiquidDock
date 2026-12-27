using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace LiquidDock;

/// <summary>Busca versiones nuevas en GitHub, las descarga, las verifica y sustituye el programa.</summary>
static class Updater
{
    public enum St { Idle, Checking, Latest, Available, Downloading, Installing, Failed }
#if UPDATE_TEST
    const string Api = "http://127.0.0.1:48765/latest.json", Assets = "http://127.0.0.1:48765/";       // solo en compilaciones de prueba
#else
    const string Api = "https://api.github.com/repos/Exvilh/LiquidDock/releases/latest", Assets = "https://github.com/Exvilh/LiquidDock/releases/download/";
#endif
    const string Asset = "LiquidDock.exe"; const long MaxSize = 400L << 20;

    public static readonly Version Current = Norm(typeof(Updater).Assembly.GetName().Version);
    public static St State { get; private set; } public static Version New { get; private set; } public static int Percent { get; private set; } public static string Error { get; private set; }
    /// <summary>La versión nueva ya está en su sitio: al cerrar hay que cederle el paso.</summary>
    public static bool Installed { get; private set; }
    public static bool HasNew => New != null;
    public static bool Working => State is St.Checking or St.Downloading or St.Installing;

    static string url, sha; static long size; static int busy;
    static Version Norm(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));
    static void Set(St s, string error = null) { State = s; Error = error; Hub.UpdateChanged(); }

    static HttpClient Client()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) }; c.DefaultRequestHeaders.UserAgent.ParseAdd("LiquidDock"); return c;      // sin ningún dato del equipo
    }

    /// <param name="quiet">Comprobación de fondo: un fallo de red no se muestra.</param>
    public static async Task Check(bool quiet)
    {
        if (Installed || Interlocked.Exchange(ref busy, 1) == 1) return;
        try
        {
            if (!quiet) Set(St.Checking);
            using var c = Client(); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var res = await c.GetAsync(Api, limit.Token).ConfigureAwait(false);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) { New = null; Set(St.Latest); return; }       // aún no hay ninguna publicada
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false)); var root = doc.RootElement;
            if (!Version.TryParse(root.GetProperty("tag_name").GetString().TrimStart('v', 'V'), out var v)) throw new InvalidDataException("Versión no reconocida");
            v = Norm(v); if (v <= Current) { New = null; Set(St.Latest); return; }
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != Asset) continue;
                string u = a.GetProperty("browser_download_url").GetString(), d = a.TryGetProperty("digest", out var q) ? q.GetString() : null; long n = a.GetProperty("size").GetInt64();
                if (!u.StartsWith(Assets, StringComparison.Ordinal) || d == null || !d.StartsWith("sha256:") || d.Length != 71 || n <= 0 || n > MaxSize) break;
                (url, sha, size) = (u, d[7..], n); New = v; Set(St.Available); return;
            }
            New = null; Set(St.Latest);       // la publicación todavía no tiene un programa válido
        }
        catch (Exception e)
        {
            if (!quiet) Set(St.Failed, "No se ha podido conectar con GitHub."); if (!quiet) Program.Log(e.ToString());
        }
        finally { busy = 0; }
    }

    public static async Task Install()
    {
        if (New == null || Installed || Interlocked.Exchange(ref busy, 1) == 1) return;
        string dir = Path.Combine(Config.Dir, "actualizacion"), tmp = Path.Combine(dir, Asset);
        try
        {
            Percent = 0; Set(St.Downloading); Directory.CreateDirectory(dir);
            using (var c = Client()) using (var res = await c.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                res.EnsureSuccessStatusCode(); using var src = await res.Content.ReadAsStreamAsync().ConfigureAwait(false); using var dst = File.Create(tmp); using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buf = new byte[1 << 16]; long got = 0; int n;
                while ((n = await src.ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false)) > 0)
                {
                    if ((got += n) > size) throw new InvalidDataException("Tamaño inesperado");
                    hash.AppendData(buf, 0, n); dst.Write(buf, 0, n);
                    int p = (int)(got * 100 / size); if (p / 10 != Percent / 10) { Percent = p; Set(St.Downloading); }
                }
                if (got != size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("La descarga no coincide con la publicada");
            }
            if (FileVersion(tmp) != New) throw new InvalidDataException("El programa descargado no es la versión anunciada");
            Set(St.Installing); Swap(tmp); Installed = true; Hub.Quit();
        }
        catch (Exception e)
        {
            Program.Log(e.ToString());
            Set(St.Failed, e switch { InvalidDataException => "La descarga no era válida y se ha descartado.", UnauthorizedAccessException => "No hay permiso para escribir en la carpeta del programa.", HttpRequestException or TimeoutException => "Se ha cortado la descarga.", _ => "No se ha podido instalar." });
        }
        finally { try { File.Delete(tmp); } catch { } busy = 0; }
    }

    public static Version FileVersion(string f) { try { var i = FileVersionInfo.GetVersionInfo(f); return new(i.FileMajorPart, i.FileMinorPart, i.FileBuildPart); } catch { return null; } }

    // ------------------------------------------------------------ sustitución (Windows deja renombrar un programa en marcha)
    static string Exe => Environment.ProcessPath; static string Old => Exe + ".anterior";
    static void Swap(string from)
    {
        if (typeof(Updater).Assembly.Location != "") throw new InvalidOperationException("Solo se actualiza el programa publicado en un archivo");
        string next = Exe + ".nuevo"; File.Copy(from, next, true);      // primero al mismo disco: así el cambio es inmediato
        File.Move(Exe, Old, true);
        try { File.Move(next, Exe); } catch { File.Move(Old, Exe); throw; }
    }
    /// <summary>Abre la versión nueva y vigila que arranque; si se cae enseguida, vuelve la anterior.</summary>
    public static void Handover()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Exe, "--actualizado") { UseShellExecute = false });
            if (!p.WaitForExit(10000)) return;
            Program.Log($"La versión {New} se cerró al arrancar (código {p.ExitCode}); se recupera la {Current}");
        }
        catch (Exception e) { Program.Log(e.ToString()); }
        try { Thread.Sleep(900); File.Move(Old, Exe, true); string home = Path.Combine(Config.Dir, Asset); if (File.Exists(home) && !home.Equals(Exe, StringComparison.OrdinalIgnoreCase)) File.Copy(Exe, home, true); Process.Start(new ProcessStartInfo(Exe, "--actualizado") { UseShellExecute = false }); } catch (Exception e) { Program.Log(e.ToString()); }
    }
    public static void Clean() { try { File.Delete(Old); } catch { } }
}
