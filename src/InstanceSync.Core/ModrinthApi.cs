using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InstanceSync.Core;

public sealed record MrFile(string Url, string FileName, string Sha1, string? Sha512, long Size);

/// <summary>One version of a project on Modrinth, with its main file.</summary>
public sealed record MrVersion(string Id, string ProjectId, string Name, List<string> GameVersions, List<string> Loaders,
    DateTime Published, MrFile File);

/// <summary>The three things InstanceSync asks Modrinth. Throws when Modrinth cannot be reached.</summary>
public interface IModrinthApi
{
    /// <summary>File hash (sha1) → the version this file belongs to. Hashes that are not on Modrinth are missing.</summary>
    Dictionary<string, MrVersion> Identify(IReadOnlyList<string> sha1s);

    /// <summary>File hash → the newest version of the same project for this Minecraft version and loaders
    /// (missing = there is none).</summary>
    Dictionary<string, MrVersion> Latest(IReadOnlyList<string> sha1s, IReadOnlyList<string> loaders, string mc);

    void Download(MrFile file, string dst);
}

public static class ModrinthApis
{
    /// <summary>
    /// The real Modrinth API. INSTANCESYNC_MODRINTH_FAKE points at a folder with a catalog.json instead (tests), and
    /// with INSTANCESYNC_FAKE_ROOT nothing is sent anywhere (its modrinth-fake folder, else Modrinth counts as not reachable).
    /// </summary>
    public static IModrinthApi Create()
    {
        var fake = Environment.GetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE");
        if (!string.IsNullOrWhiteSpace(fake)) return new ModrinthFolderApi(fake);
        var root = Environment.GetEnvironmentVariable("INSTANCESYNC_FAKE_ROOT");
        if (!string.IsNullOrWhiteSpace(root))
        {
            // a demo PC can bring its own fake Modrinth (<fake root>\modrinth-fake\catalog.json)
            var demo = Path.Combine(root, "modrinth-fake");
            return Directory.Exists(demo) ? new ModrinthFolderApi(demo) : new ModrinthOffline();
        }
        return new ModrinthHttp();
    }

    /// <summary>Reads a version object of the Modrinth API (v2).</summary>
    public static MrVersion? ParseVersion(JsonElement v)
    {
        try
        {
            if (v.ValueKind != JsonValueKind.Object) return null;
            var files = v.GetProperty("files").EnumerateArray().ToList();
            if (files.Count == 0) return null;
            var f = files.FirstOrDefault(x => x.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True);
            if (f.ValueKind != JsonValueKind.Object) f = files[0];
            var hashes = f.GetProperty("hashes");
            var file = new MrFile(
                f.GetProperty("url").GetString() ?? "",
                f.GetProperty("filename").GetString() ?? "",
                (hashes.GetProperty("sha1").GetString() ?? "").ToLowerInvariant(),
                hashes.TryGetProperty("sha512", out var s5) ? s5.GetString()?.ToLowerInvariant() : null,
                f.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var size) ? size : -1);
            var published = v.TryGetProperty("date_published", out var dp) && dp.TryGetDateTime(out var t)
                ? t.ToUniversalTime() : new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return new MrVersion(
                v.GetProperty("id").GetString() ?? "",
                v.GetProperty("project_id").GetString() ?? "",
                v.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Strings(v, "game_versions"),
                Strings(v, "loaders"),
                published,
                file);
        }
        catch { return null; }
    }

    static List<string> Strings(JsonElement o, string name) =>
        o.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : [];

    /// <summary>{ "hash": version, … } as the version_files endpoints answer.</summary>
    public static Dictionary<string, MrVersion> ParseHashMap(string json)
    {
        var map = new Dictionary<string, MrVersion>(StringComparer.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
        foreach (var p in doc.RootElement.EnumerateObject())
            if (ParseVersion(p.Value) is { } v) map[p.Name.ToLowerInvariant()] = v;
        return map;
    }

    public static string Sha1Of(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA1.HashData(f)).ToLowerInvariant();
    }

    public static string Sha512Of(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA512.HashData(f)).ToLowerInvariant();
    }
}

/// <summary>api.modrinth.com. Only file hashes, Minecraft versions and loader names are sent.</summary>
public sealed class ModrinthHttp : IModrinthApi
{
    const int Chunk = 300;
    const long MaxDownload = 2L * 1024 * 1024 * 1024;

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        })
        {
            BaseAddress = new Uri("https://api.modrinth.com/v2/"),
            Timeout = TimeSpan.FromMinutes(10),
        };
        var ver = typeof(ModrinthHttp).Assembly.GetName().Version;
        // the form Modrinth asks for ("user/project/version (contact)"), which .NET's header parser does not accept
        h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"ErikEdits/InstanceSync/{ver?.ToString(3) ?? "1"} (github.com/ErikEdits/InstanceSync)");
        return h;
    }

    public Dictionary<string, MrVersion> Identify(IReadOnlyList<string> sha1s)
    {
        var all = new Dictionary<string, MrVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in sha1s.Chunk(Chunk))
            foreach (var (k, v) in Post("version_files", new { hashes = part, algorithm = "sha1" })) all[k] = v;
        return all;
    }

    public Dictionary<string, MrVersion> Latest(IReadOnlyList<string> sha1s, IReadOnlyList<string> loaders, string mc)
    {
        var all = new Dictionary<string, MrVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in sha1s.Chunk(Chunk))
            foreach (var (k, v) in Post("version_files/update", new { hashes = part, algorithm = "sha1", loaders, game_versions = new[] { mc } }))
                all[k] = v;
        return all;
    }

    static Dictionary<string, MrVersion> Post(string path, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var resp = Http.Send(req, cts.Token);
        // 404 on older servers means "none of these hashes"
        if (resp.StatusCode == HttpStatusCode.NotFound) return new(StringComparer.OrdinalIgnoreCase);
        resp.EnsureSuccessStatusCode();
        using var sr = new StreamReader(resp.Content.ReadAsStream(cts.Token));
        return ModrinthApis.ParseHashMap(sr.ReadToEnd());
    }

    public void Download(MrFile file, string dst)
    {
        // only files from Modrinth's own download server
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.Equals("cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected download address: " + file.Url);
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        using var resp = Http.Send(req, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        using var src = resp.Content.ReadAsStream();
        using var fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None);
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > MaxDownload) throw new IOException("Download too big");
            fs.Write(buf, 0, n);
        }
    }
}

/// <summary>Used in test mode: Modrinth counts as not reachable.</summary>
public sealed class ModrinthOffline : IModrinthApi
{
    public Dictionary<string, MrVersion> Identify(IReadOnlyList<string> sha1s) => throw new HttpRequestException("offline (test mode)");
    public Dictionary<string, MrVersion> Latest(IReadOnlyList<string> sha1s, IReadOnlyList<string> loaders, string mc) => throw new HttpRequestException("offline (test mode)");
    public void Download(MrFile file, string dst) => throw new HttpRequestException("offline (test mode)");
}

/// <summary>
/// A fake Modrinth for tests: &lt;folder&gt;\catalog.json is a list of version objects in the API's format; a file's
/// "url" is a file name in that folder. An "offline" file in the folder makes every call fail.
/// </summary>
public sealed class ModrinthFolderApi(string folder) : IModrinthApi
{
    public int Calls { get; private set; }
    /// <summary>What was asked (for the self test).</summary>
    public List<string> History { get; } = [];

    List<MrVersion> Catalog()
    {
        Calls++;
        if (File.Exists(Path.Combine(folder, "offline"))) throw new HttpRequestException("offline (fake)");
        var file = Path.Combine(folder, "catalog.json");
        if (!File.Exists(file)) return [];
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        return doc.RootElement.EnumerateArray().Select(ModrinthApis.ParseVersion).OfType<MrVersion>().ToList();
    }

    public Dictionary<string, MrVersion> Identify(IReadOnlyList<string> sha1s)
    {
        History.Add("identify " + string.Join(",", sha1s.Select(h => h[..6])));
        var cat = Catalog();
        var map = new Dictionary<string, MrVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in sha1s)
            if (cat.FirstOrDefault(v => v.File.Sha1.Equals(h, StringComparison.OrdinalIgnoreCase)) is { } v) map[h] = v;
        return map;
    }

    public Dictionary<string, MrVersion> Latest(IReadOnlyList<string> sha1s, IReadOnlyList<string> loaders, string mc)
    {
        History.Add("latest " + mc + " " + string.Join(",", sha1s.Select(h => h[..6])));
        var cat = Catalog();
        var map = new Dictionary<string, MrVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in sha1s)
        {
            if (cat.FirstOrDefault(v => v.File.Sha1.Equals(h, StringComparison.OrdinalIgnoreCase)) is not { } own) continue;
            var best = cat.Where(v => v.ProjectId == own.ProjectId && v.GameVersions.Contains(mc) && v.Loaders.Any(loaders.Contains))
                .OrderByDescending(v => v.Published).FirstOrDefault();
            if (best != null) map[h] = best;
        }
        return map;
    }

    public void Download(MrFile file, string dst)
    {
        Calls++;
        if (File.Exists(Path.Combine(folder, "offline"))) throw new HttpRequestException("offline (fake)");
        File.Copy(Path.Combine(folder, Path.GetFileName(file.Url)), dst, overwrite: true);
    }
}

/// <summary>
/// Asks Modrinth with a cache in %APPDATA%\InstanceSync\modrinth-cache.json: file hashes by path, size and time,
/// which file is which version (30 days, "not on Modrinth" 3 days) and the right version per Minecraft version (1 day).
/// A failed call marks Modrinth as not reachable for the rest of the run.
/// </summary>
public sealed class PackLookup(IModrinthApi api, string? cacheFile, Func<DateTime>? now = null)
{
    sealed class HashEntry { public string Sha1 { get; set; } = ""; public DateTime Used { get; set; } }
    sealed class Found { public MrVersion? V { get; set; } public DateTime At { get; set; } }
    sealed class CacheData
    {
        public Dictionary<string, HashEntry> Hashes { get; set; } = new();
        public Dictionary<string, Found> Known { get; set; } = new();
        public Dictionary<string, Found> Latest { get; set; } = new();
    }

    readonly object _lock = new();
    readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    CacheData? _c;
    bool _dirty;

    public IModrinthApi Api => api;
    /// <summary>A call failed in this run: everything else that needs Modrinth waits for the next run.</summary>
    public bool Offline { get; private set; }

    public void BeginRun()
    {
        lock (_lock) Offline = false;
    }

    CacheData C
    {
        get
        {
            if (_c != null) return _c;
            try
            {
                if (cacheFile != null && File.Exists(cacheFile))
                    _c = JsonSerializer.Deserialize<CacheData>(File.ReadAllText(cacheFile));
            }
            catch { /* start empty */ }
            return _c ??= new CacheData();
        }
    }

    /// <summary>sha1 of a file (lower-case hex), null if it cannot be read.</summary>
    public string? Sha1(string path)
    {
        FileInfo fi;
        try { fi = new FileInfo(path); if (!fi.Exists) return null; }
        catch { return null; }
        var key = PathUtil.Key(path) + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        lock (_lock)
        {
            if (C.Hashes.TryGetValue(key, out var h))
            {
                if (_now() - h.Used > TimeSpan.FromDays(1)) { h.Used = _now(); _dirty = true; }
                return h.Sha1;
            }
        }
        string sha1;
        try { sha1 = ModrinthApis.Sha1Of(path); }
        catch { return null; }
        lock (_lock)
        {
            C.Hashes[key] = new HashEntry { Sha1 = sha1, Used = _now() };
            _dirty = true;
        }
        return sha1;
    }

    bool Fresh(Found f) => _now() - f.At < (f.V == null ? TimeSpan.FromDays(3) : TimeSpan.FromDays(30));

    /// <summary>Asks Modrinth about every hash it does not know (or only knows from long ago).</summary>
    public void Identify(IEnumerable<string> sha1s)
    {
        List<string> missing;
        lock (_lock)
        {
            if (Offline) return;
            missing = sha1s.Distinct(StringComparer.OrdinalIgnoreCase).Where(h => !C.Known.TryGetValue(h, out var f) || !Fresh(f)).ToList();
        }
        if (missing.Count == 0) return;
        Dictionary<string, MrVersion> got;
        try { got = api.Identify(missing); }
        catch { lock (_lock) Offline = true; return; }
        lock (_lock)
        {
            foreach (var h in missing) C.Known[h] = new Found { V = got.GetValueOrDefault(h), At = _now() };
            _dirty = true;
        }
    }

    /// <summary>False if nobody could ask yet. v = null: the file is not on Modrinth.</summary>
    public bool TryKnown(string sha1, out MrVersion? v)
    {
        lock (_lock)
        {
            if (C.Known.TryGetValue(sha1, out var f)) { v = f.V; return true; }
            v = null;
            return false;
        }
    }

    static string LatestKey(string sha1, IReadOnlyList<string> loaders, string mc) =>
        sha1 + "|" + mc + "|" + string.Join(",", loaders.Order(StringComparer.Ordinal));

    public void Latest(IEnumerable<string> sha1s, IReadOnlyList<string> loaders, string mc)
    {
        List<string> missing;
        lock (_lock)
        {
            if (Offline) return;
            missing = sha1s.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(h => !C.Latest.TryGetValue(LatestKey(h, loaders, mc), out var f) || _now() - f.At > TimeSpan.FromDays(1)).ToList();
        }
        if (missing.Count == 0) return;
        Dictionary<string, MrVersion> got;
        try { got = api.Latest(missing, loaders, mc); }
        catch { lock (_lock) Offline = true; return; }
        lock (_lock)
        {
            foreach (var h in missing) C.Latest[LatestKey(h, loaders, mc)] = new Found { V = got.GetValueOrDefault(h), At = _now() };
            // the answer also tells which version those files are (the loaded file is then known without asking)
            foreach (var v in got.Values)
                if (v.File.Sha1.Length > 0) C.Known[v.File.Sha1] = new Found { V = v, At = _now() };
            _dirty = true;
        }
    }

    /// <summary>False if nobody could ask yet. v = null: there is no version for this Minecraft version.</summary>
    public bool TryLatest(string sha1, IReadOnlyList<string> loaders, string mc, out MrVersion? v)
    {
        lock (_lock)
        {
            if (C.Latest.TryGetValue(LatestKey(sha1, loaders, mc), out var f)) { v = f.V; return true; }
            v = null;
            return false;
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            if (!_dirty || cacheFile == null || _c == null) return;
            var now = _now();
            foreach (var (k, h) in _c.Hashes.ToList()) if (now - h.Used > TimeSpan.FromDays(60)) _c.Hashes.Remove(k);
            foreach (var (k, f) in _c.Known.ToList()) if (now - f.At > TimeSpan.FromDays(60)) _c.Known.Remove(k);
            foreach (var (k, f) in _c.Latest.ToList()) if (now - f.At > TimeSpan.FromDays(7)) _c.Latest.Remove(k);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                PathUtil.AtomicWriteText(cacheFile, JsonSerializer.Serialize(_c));
                _dirty = false;
            }
            catch { /* next time */ }
        }
    }
}
