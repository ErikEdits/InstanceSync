using System.IO.Compression;
using System.Text.Json;

namespace InstanceSync.Core;

/// <summary>A resource or data pack format, for example 75.0 (Minecraft 1.21.11) or 97.1 (26.3).</summary>
public readonly record struct PackFormat(int Major, int Minor) : IComparable<PackFormat>
{
    public int CompareTo(PackFormat o) => Major != o.Major ? Major.CompareTo(o.Major) : Minor.CompareTo(o.Minor);
    public static bool operator <(PackFormat a, PackFormat b) => a.CompareTo(b) < 0;
    public static bool operator >(PackFormat a, PackFormat b) => a.CompareTo(b) > 0;
    public static bool operator <=(PackFormat a, PackFormat b) => a.CompareTo(b) <= 0;
    public static bool operator >=(PackFormat a, PackFormat b) => a.CompareTo(b) >= 0;
    public override string ToString() => Minor is 0 or int.MaxValue ? Major.ToString() : $"{Major}.{Minor}";
}

/// <summary>The formats a pack says it works with (from its pack.mcmeta).</summary>
public readonly record struct PackRange(PackFormat Min, PackFormat Max)
{
    public bool Allows(PackFormat f) => f >= Min && f <= Max;
    public override string ToString() => Min.Major == Max.Major ? Min.ToString() : $"{Min}–{Max}";
}

/// <summary>
/// Which pack format a Minecraft version reads, and which formats a pack allows. The formats come from the game
/// files on this PC (version.json in the version jars) and, for versions that are not installed, from a table.
/// </summary>
public static class PackFormats
{
    // Releases: version → (resource pack format, data pack format). Newer versions are read from the game jars.
    static readonly Dictionary<string, (PackFormat Res, PackFormat Data)> Table = BuildTable();

    static Dictionary<string, (PackFormat Res, PackFormat Data)> BuildTable()
    {
        var t = new Dictionary<string, (PackFormat Res, PackFormat Data)>(StringComparer.OrdinalIgnoreCase);
        void Add(int res, int resMinor, int data, int dataMinor, params string[] versions)
        {
            foreach (var v in versions) t[v] = (new PackFormat(res, resMinor), new PackFormat(data, dataMinor));
        }
        Add(1, 0, 0, 0, "1.6.1", "1.6.2", "1.6.4", "1.7.2", "1.7.4", "1.7.5", "1.7.6", "1.7.7", "1.7.8", "1.7.9", "1.7.10",
            "1.8", "1.8.1", "1.8.2", "1.8.3", "1.8.4", "1.8.5", "1.8.6", "1.8.7", "1.8.8", "1.8.9");
        Add(2, 0, 0, 0, "1.9", "1.9.1", "1.9.2", "1.9.3", "1.9.4", "1.10", "1.10.1", "1.10.2");
        Add(3, 0, 0, 0, "1.11", "1.11.1", "1.11.2", "1.12", "1.12.1", "1.12.2");
        Add(4, 0, 4, 0, "1.13", "1.13.1", "1.13.2", "1.14", "1.14.1", "1.14.2", "1.14.3", "1.14.4");
        Add(5, 0, 5, 0, "1.15", "1.15.1", "1.15.2", "1.16", "1.16.1");
        Add(6, 0, 6, 0, "1.16.2", "1.16.3", "1.16.4", "1.16.5");
        Add(7, 0, 7, 0, "1.17", "1.17.1");
        Add(8, 0, 8, 0, "1.18", "1.18.1");
        Add(8, 0, 9, 0, "1.18.2");
        Add(9, 0, 10, 0, "1.19", "1.19.1", "1.19.2");
        Add(12, 0, 10, 0, "1.19.3");
        Add(13, 0, 12, 0, "1.19.4");
        Add(15, 0, 15, 0, "1.20", "1.20.1");
        Add(18, 0, 18, 0, "1.20.2");
        Add(22, 0, 26, 0, "1.20.3", "1.20.4");
        Add(32, 0, 41, 0, "1.20.5", "1.20.6");
        Add(34, 0, 48, 0, "1.21", "1.21.1");
        Add(42, 0, 57, 0, "1.21.2", "1.21.3");
        Add(46, 0, 61, 0, "1.21.4");
        Add(55, 0, 71, 0, "1.21.5");
        Add(63, 0, 80, 0, "1.21.6");
        Add(64, 0, 81, 0, "1.21.7", "1.21.8");
        Add(69, 0, 88, 0, "1.21.9", "1.21.10");
        Add(75, 0, 94, 1, "1.21.11");
        Add(97, 1, 121, 0, "26.3");
        return t;
    }

    /// <summary>Folders with version jars (set by the service; the self test points it at fake folders).</summary>
    public static Func<IEnumerable<string>> JarFolders { get; set; } = () => DefaultJarFolders(SystemDirs.Current());

    public static IEnumerable<string> DefaultJarFolders(SystemDirs d) =>
    [
        Path.Combine(d.AppData, ".minecraft", "versions"),
        Path.Combine(d.AppData, "ModrinthApp", "meta", "versions"),
        Path.Combine(d.AppData, "com.modrinth.theseus", "meta", "versions"),
        Path.Combine(d.AppData, "PrismLauncher", "libraries", "com", "mojang", "minecraft"),
        Path.Combine(d.UserProfile, "curseforge", "minecraft", "Install", "versions"),
    ];

    static readonly object Gate = new();
    static Dictionary<string, (PackFormat Res, PackFormat Data)>? _found;
    static DateTime _foundAt;

    /// <summary>Forget what was read from the jars (the self test switches folders).</summary>
    public static void Reset()
    {
        lock (Gate) _found = null;
    }

    /// <summary>The pack format this Minecraft version reads, or null if it is not known.</summary>
    public static PackFormat? For(string? mc, bool data = false)
    {
        if (string.IsNullOrWhiteSpace(mc)) return null;
        var found = Found();
        if (found.TryGetValue(mc, out var f) || Table.TryGetValue(mc, out f)) return data ? f.Data : f.Res;
        return null;
    }

    static Dictionary<string, (PackFormat Res, PackFormat Data)> Found()
    {
        lock (Gate)
        {
            if (_found != null && DateTime.UtcNow - _foundAt < TimeSpan.FromMinutes(30)) return _found;
            var map = new Dictionary<string, (PackFormat Res, PackFormat Data)>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in JarFolders())
            {
                // <folder>\<version>\<file>.jar only (isolated version folders keep mods further down)
                List<string> jars;
                try
                {
                    jars = Directory.Exists(dir)
                        ? Directory.EnumerateDirectories(dir).SelectMany(v => Directory.EnumerateFiles(v, "*.jar")).Take(400).ToList()
                        : [];
                }
                catch { continue; }
                foreach (var jar in jars)
                    if (ReadJar(jar) is { } v) map.TryAdd(v.Id, (v.Res, v.Data));
            }
            _found = map;
            _foundAt = DateTime.UtcNow;
            return map;
        }
    }

    /// <summary>version.json of a Minecraft jar: its id and the pack formats it reads.</summary>
    static (string Id, PackFormat Res, PackFormat Data)? ReadJar(string jar)
    {
        try
        {
            using var z = ZipFile.OpenRead(jar);
            var e = z.GetEntry("version.json");
            if (e == null || e.Length > 64 * 1024) return null;
            using var s = e.Open();
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            if (!root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("pack_version", out var pv)) return null;
            PackFormat res, data;
            if (pv.ValueKind == JsonValueKind.Number) res = data = new PackFormat(pv.GetInt32(), 0);
            else if (pv.ValueKind == JsonValueKind.Object)
            {
                if (pv.TryGetProperty("resource_major", out var rm))
                {
                    res = new PackFormat(rm.GetInt32(), Int(pv, "resource_minor"));
                    data = new PackFormat(Int(pv, "data_major"), Int(pv, "data_minor"));
                }
                else
                {
                    res = new PackFormat(Int(pv, "resource"), 0);
                    data = new PackFormat(Int(pv, "data"), 0);
                }
            }
            else return null;
            return res.Major > 0 ? (id.GetString()!, res, data) : null;
        }
        catch { return null; }
    }

    static int Int(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;

    static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// The formats a pack allows, read from the pack.mcmeta in a .zip or a pack folder. Null if there is none or
    /// it cannot be read (then nobody can tell).
    /// </summary>
    public static PackRange? Read(string path)
    {
        try
        {
            string? text = null;
            if (Directory.Exists(path))
            {
                var f = Path.Combine(path, "pack.mcmeta");
                if (File.Exists(f) && new FileInfo(f).Length < 1024 * 1024) text = File.ReadAllText(f);
            }
            else if (File.Exists(path) && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var z = ZipFile.OpenRead(path);
                var e = z.Entries.FirstOrDefault(x => x.FullName.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase));
                if (e != null && e.Length < 1024 * 1024)
                {
                    using var sr = new StreamReader(e.Open(), detectEncodingFromByteOrderMarks: true);
                    text = sr.ReadToEnd();
                }
            }
            return text == null ? null : Parse(text);
        }
        catch { return null; }
    }

    /// <summary>
    /// pack.mcmeta: "min_format"/"max_format" (1.21.9 and newer), else "supported_formats", else "pack_format".
    /// </summary>
    public static PackRange? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'), Lenient);
            if (!doc.RootElement.TryGetProperty("pack", out var pack) || pack.ValueKind != JsonValueKind.Object) return null;
            if (Format(pack, "min_format", low: true) is { } min && Format(pack, "max_format", low: false) is { } max) return new PackRange(min, max);
            if (pack.TryGetProperty("supported_formats", out var sf))
            {
                switch (sf.ValueKind)
                {
                    case JsonValueKind.Number when sf.TryGetInt32(out var n):
                        return new PackRange(new PackFormat(n, 0), new PackFormat(n, int.MaxValue));
                    case JsonValueKind.Array when sf.GetArrayLength() >= 2 && sf[0].TryGetInt32(out var a) && sf[1].TryGetInt32(out var b):
                        return new PackRange(new PackFormat(a, 0), new PackFormat(b, int.MaxValue));
                    case JsonValueKind.Object:
                        var lo = Int(sf, "min_inclusive");
                        var hi = Int(sf, "max_inclusive");
                        if (hi > 0) return new PackRange(new PackFormat(lo, 0), new PackFormat(hi, int.MaxValue));
                        break;
                }
            }
            if (pack.TryGetProperty("pack_format", out var pf) && pf.TryGetInt32(out var p))
                return new PackRange(new PackFormat(p, 0), new PackFormat(p, int.MaxValue));
        }
        catch { /* not readable */ }
        return null;
    }

    // 75 · [75] · [75, 1]; a missing minor means "from .0" for min_format and "any" for max_format
    static PackFormat? Format(JsonElement pack, string name, bool low)
    {
        if (!pack.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return new PackFormat(n, low ? 0 : int.MaxValue);
        if (v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 1 && v[0].TryGetInt32(out var major))
        {
            var minor = v.GetArrayLength() >= 2 && v[1].TryGetInt32(out var m) ? m : (low ? 0 : int.MaxValue);
            return new PackFormat(major, minor);
        }
        return null;
    }
}
