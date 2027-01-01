namespace InstanceSync.Core;

/// <summary>One version of a pack inside an instance that has more than one version of it.</summary>
public sealed class DupFile
{
    public required Instance Instance { get; init; }
    /// <summary>"resourcepacks" or "shaderpacks".</summary>
    public required string Folder { get; init; }
    /// <summary>File or folder name inside <see cref="Folder"/>.</summary>
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required bool IsDirectory { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public int[] Version { get; init; } = [];
    /// <summary>Switched on in the game (options.txt / shader settings).</summary>
    public bool Active { get; init; }
    /// <summary>The Modrinth App wants this version for the instance (another version's update points at it).</summary>
    public bool ModrinthWants { get; init; }
    /// <summary>How well the name fits the instance's Minecraft version (see <see cref="PackVersions.McFit"/>).</summary>
    public int Fit { get; init; } = 1;
    /// <summary>The version that stays: active, else the one the Modrinth App wants, else the one made for this
    /// Minecraft version, else the newest.</summary>
    public bool Keep { get; init; }
}

/// <summary>Several versions of the same pack in one instance.</summary>
public sealed class DupGroup
{
    public required Instance Instance { get; init; }
    public required string Folder { get; init; }
    public required string Pack { get; init; }
    public required List<DupFile> Files { get; init; }
    /// <summary>Key used to remember "keep these" (instance id|folder|pack).</summary>
    public string Key => Instance.Id + "|" + Folder + "|" + Pack;
    public long RemovableBytes => Files.Where(f => !f.Keep).Sum(f => f.Size);
}

/// <summary>A pack from Modrinth that is made for another Minecraft version than its instance plays.</summary>
public sealed class WrongPack
{
    public required Instance Instance { get; init; }
    /// <summary>"resourcepacks" or "shaderpacks".</summary>
    public required string Folder { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public long Size { get; init; }
    public required string Sha1 { get; init; }
    /// <summary>The Modrinth version this file is.</summary>
    public required MrVersion Current { get; init; }
    /// <summary>The version for the instance's Minecraft version; null = Modrinth has none.</summary>
    public MrVersion? Fit { get; init; }
    /// <summary>The name the new version gets (Modrinth's; with the Minecraft version if the old one has that name).</summary>
    public string? NewName { get; init; }
    /// <summary>Switched on in the game: the new version is switched on instead.</summary>
    public bool Active { get; init; }
}

public sealed class WrongScan
{
    public List<WrongPack> Packs { get; } = [];
    /// <summary>Modrinth could not be asked (the list is then empty or not complete).</summary>
    public bool Offline { get; set; }
    public int Checked { get; set; }
}

/// <summary>Finds instances that hold several versions of the same resource or shader pack.</summary>
public static class PackCleanup
{
    public static readonly string[] Folders = ["resourcepacks", "shaderpacks"];

    public static List<DupGroup> Find(IEnumerable<Instance> instances, CancellationToken ct = default)
    {
        var groups = new List<DupGroup>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var inst in instances)
        {
            if (ct.IsCancellationRequested) break;
            if (!seenDirs.Add(PathUtil.PhysicalKey(inst.GameDir))) continue; // shares its folder with another instance
            var active = ActivePacks(inst.GameDir);
            var modrinth = ModrinthDb.Versions(inst);
            foreach (var folder in Folders)
            {
                var root = System.IO.Path.Combine(inst.GameDir, folder);
                if (!Directory.Exists(root)) continue;
                var byFamily = new Dictionary<string, List<DupFile>>(StringComparer.Ordinal);
                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(root).ToList(); }
                catch { continue; }
                foreach (var path in entries)
                {
                    var name = System.IO.Path.GetFileName(path);
                    if (name.EndsWith(".isync-tmp", StringComparison.OrdinalIgnoreCase) || name.StartsWith('.')) continue;
                    if (PackVersions.Of(name) is not { } fam) continue;
                    var isDir = Directory.Exists(path);
                    var file = new DupFile
                    {
                        Instance = inst, Folder = folder, Name = name, Path = path, IsDirectory = isDir,
                        Size = isDir ? DirSize(path) : SafeLength(path),
                        Modified = isDir ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path),
                        Version = fam.Version,
                        Active = active.Contains(folder + "/" + name.ToLowerInvariant()),
                    };
                    if (!byFamily.TryGetValue(fam.Name, out var list)) byFamily[fam.Name] = list = [];
                    list.Add(file);
                }
                foreach (var (pack, found) in byFamily)
                {
                    if (found.Count < 2) continue;
                    // the Modrinth App's update of one version points at another version: it wants that one here
                    var info = found.ToDictionary(f => f, f => modrinth.GetValueOrDefault(folder + "/" + f.Name.ToLowerInvariant()));
                    var wanted = found.Where(f => info[f].Version is { } v && found.Any(o => o != f && info[o].UpdateTo == v)).ToHashSet();
                    var list = found.Select(f => new DupFile
                    {
                        Instance = f.Instance, Folder = f.Folder, Name = f.Name, Path = f.Path, IsDirectory = f.IsDirectory,
                        Size = f.Size, Modified = f.Modified, Version = f.Version, Active = f.Active,
                        ModrinthWants = wanted.Contains(f), Fit = PackVersions.McFit(f.Name, inst.McVersion),
                    }).ToList();
                    var byVersion = Comparer<int[]>.Create(PackVersions.Compare);
                    var ordered = list.OrderByDescending(f => f.Version, byVersion).ThenByDescending(f => f.Modified).ToList();
                    // keep what is switched on in the game; else what the Modrinth App wants, what is made for this
                    // Minecraft version, the newest version – in this order
                    var best = list.OrderByDescending(f => f.ModrinthWants).ThenByDescending(f => f.Fit)
                        .ThenByDescending(f => f.Version, byVersion).ThenByDescending(f => f.Modified).First();
                    var keep = ordered.Any(f => f.Active) ? ordered.Where(f => f.Active).ToHashSet() : [best];
                    groups.Add(new DupGroup
                    {
                        Instance = inst, Folder = folder, Pack = pack,
                        Files = ordered.Select(f => new DupFile
                        {
                            Instance = f.Instance, Folder = f.Folder, Name = f.Name, Path = f.Path, IsDirectory = f.IsDirectory,
                            Size = f.Size, Modified = f.Modified, Version = f.Version, Active = f.Active, Keep = keep.Contains(f),
                            ModrinthWants = f.ModrinthWants, Fit = f.Fit,
                        }).ToList(),
                    });
                }
            }
        }
        return groups;
    }

    /// <summary>
    /// Packs from Modrinth that are made for another Minecraft version than the instance plays (copied by an older
    /// InstanceSync, or by hand), with the version for the instance's Minecraft version. Only instances whose version
    /// is fixed (from the launcher's data); packs that are not on Modrinth are left alone.
    /// </summary>
    public static WrongScan FindWrong(IEnumerable<Instance> instances, PackLookup look, Action<int, int>? progress = null, CancellationToken ct = default,
        IReadOnlyList<string>? folders = null)
    {
        var scan = new WrongScan();
        var files = new List<(Instance Inst, string Folder, string Name, string Path, long Size)>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var inst in instances)
        {
            if (!inst.McFixed || string.IsNullOrWhiteSpace(inst.McVersion)) continue;
            if (!seenDirs.Add(PathUtil.PhysicalKey(inst.GameDir))) continue;
            foreach (var folder in folders ?? Folders)
            {
                var root = System.IO.Path.Combine(inst.GameDir, folder);
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (var fi in new DirectoryInfo(root).EnumerateFiles("*.zip"))
                        files.Add((inst, folder, fi.Name, fi.FullName, fi.Length));
                }
                catch { /* not readable */ }
            }
        }
        var sha = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Count; i++)
        {
            if (ct.IsCancellationRequested) return scan;
            progress?.Invoke(i, files.Count);
            if (look.Sha1(files[i].Path) is { } h) sha[files[i].Path] = h;
        }
        progress?.Invoke(files.Count, files.Count);
        scan.Checked = files.Count;
        look.Identify(sha.Values);

        var known = new Dictionary<string, MrVersion>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, h) in sha)
            if (look.TryKnown(h, out var v) && v != null) known[path] = v;
        var wrong = files.Where(f => known.TryGetValue(f.Path, out var v) &&
                                     !v.GameVersions.Contains(f.Inst.McVersion!, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var g in wrong.GroupBy(f => (f.Inst.McVersion!, string.Join(",", known[f.Path].Loaders.Order(StringComparer.Ordinal)))))
            look.Latest(g.Select(f => sha[f.Path]), known[g.First().Path].Loaders, g.Key.Item1);
        scan.Offline = look.Offline;

        var active = new Dictionary<string, HashSet<string>>();
        foreach (var f in wrong)
        {
            var v = known[f.Path];
            if (!look.TryLatest(sha[f.Path], v.Loaders, f.Inst.McVersion!, out var fit)) { scan.Offline = true; continue; }
            if (fit != null && fit.File.Sha1.Equals(sha[f.Path], StringComparison.OrdinalIgnoreCase)) continue; // fits after all
            // the instance already has a version that fits (under another name): that is a double version, not a wrong one
            var mine = files.Where(o => o.Inst == f.Inst && o.Folder == f.Folder && o.Path != f.Path).ToList();
            if (mine.Any(o => known.TryGetValue(o.Path, out var ov) && ov.ProjectId == v.ProjectId &&
                              ov.GameVersions.Contains(f.Inst.McVersion!, StringComparer.OrdinalIgnoreCase))) continue;
            if (fit != null && mine.Any(o => o.Name.Equals(fit.File.FileName, StringComparison.OrdinalIgnoreCase))) continue;
            if (!active.TryGetValue(f.Inst.Id, out var on)) active[f.Inst.Id] = on = ActivePacks(f.Inst.GameDir);
            scan.Packs.Add(new WrongPack
            {
                Instance = f.Inst, Folder = f.Folder, Name = f.Name, Path = f.Path, Size = f.Size, Sha1 = sha[f.Path],
                Current = v, Fit = fit, Active = on.Contains(f.Folder + "/" + f.Name.ToLowerInvariant()),
                NewName = fit == null ? null
                    : PathUtil.RelKey(fit.File.FileName) == PathUtil.RelKey(f.Name) ? VersionedName(fit.File.FileName, f.Inst.McVersion) : fit.File.FileName,
            });
        }
        scan.Packs.Sort((a, b) =>
        {
            var c = string.Compare(a.Instance.Name, b.Instance.Name, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
        return scan;
    }

    /// <summary>
    /// Switches on <paramref name="newName"/> where <paramref name="oldName"/> was switched on: returns the changed
    /// settings files (path → new content). options.txt for resource packs; Iris, Oculus, OptiFine for shaders.
    /// </summary>
    public static Dictionary<string, string> SwitchActive(string gameDir, string folder, string oldName, string newName)
    {
        var changed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (folder == "resourcepacks")
        {
            var options = System.IO.Path.Combine(gameDir, "options.txt");
            if (!File.Exists(options)) return changed;
            var text = File.ReadAllText(options);
            var nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            var any = false;
            for (int i = 0; i < lines.Count; i++)
            {
                var incompatible = lines[i].StartsWith("incompatibleResourcePacks:", StringComparison.Ordinal);
                if (!lines[i].StartsWith("resourcePacks:", StringComparison.Ordinal) && !incompatible) continue;
                var head = lines[i][..(lines[i].IndexOf(':') + 1)];
                var list = ParsePackList(lines[i][head.Length..]);
                if (list == null) continue;
                var idx = list.FindIndex(e => e.Equals("file/" + oldName, StringComparison.OrdinalIgnoreCase));
                if (idx < 0) continue;
                // the new version fits this Minecraft version: it is not "incompatible" any more
                if (incompatible) list.RemoveAt(idx);
                else list[idx] = "file/" + newName;
                lines[i] = head + PackListJson(list);
                any = true;
            }
            if (any) changed[options] = string.Join(nl, lines);
            return changed;
        }
        foreach (var (rel, escaped) in new[] { (@"config\iris.properties", true), (@"config\oculus.properties", true), ("optionsshaders.txt", false) })
        {
            var file = System.IO.Path.Combine(gameDir, rel);
            if (!File.Exists(file)) continue;
            var text = File.ReadAllText(file);
            var nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            var any = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (!lines[i].StartsWith("shaderPack=", StringComparison.Ordinal)) continue;
                var value = lines[i]["shaderPack=".Length..].Trim();
                if (!(escaped ? Unescape(value) : value).Equals(oldName, StringComparison.OrdinalIgnoreCase)) continue;
                lines[i] = "shaderPack=" + (escaped ? Escape(newName) : newName);
                any = true;
            }
            if (any) changed[file] = string.Join(nl, lines);
        }
        return changed;
    }

    /// <summary>"Pack.zip" → "Pack (26.3).zip": a second version of a pack that would get the same name.</summary>
    public static string VersionedName(string name, string? mc)
    {
        var tag = string.IsNullOrWhiteSpace(mc) ? "other" : string.Concat(mc.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'));
        return System.IO.Path.GetFileNameWithoutExtension(name) + " (" + tag + ")" + System.IO.Path.GetExtension(name);
    }

    /// <summary>The pack list of options.txt ("resourcePacks:[...]"), or null if it cannot be read.</summary>
    public static List<string>? ParsePackList(string json)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json); }
        catch { return null; }
    }

    /// <summary>A pack list written like Minecraft writes it (Gson: no spaces, &lt; &gt; &amp; = ' as \u escapes).</summary>
    public static string PackListJson(IEnumerable<string> list)
    {
        var sb = new System.Text.StringBuilder("[");
        var first = true;
        foreach (var s in list)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c is '<' or '>' or '&' or '=' or '\'' or '\u2028' or '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
        return sb.Append(']').ToString();
    }

    /// <summary>Java .properties value escapes.</summary>
    static string Escape(string s)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '\\' or '=' or ':' or '#' or '!') sb.Append('\\').Append(c);
            else if (c == ' ' && i == 0) sb.Append("\\ ");
            else if (c < 0x20 || c > 0x7e) sb.Append("\\u").Append(((int)c).ToString("X4"));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Packs that are switched on: "resourcepacks/name" from options.txt, "shaderpacks/name" from the Iris, Oculus
    /// or OptiFine shader settings. Lower case.
    /// </summary>
    public static HashSet<string> ActivePacks(string gameDir)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var options = System.IO.Path.Combine(gameDir, "options.txt");
            if (File.Exists(options))
                foreach (var line in File.ReadLines(options))
                {
                    if (!line.StartsWith("resourcePacks:", StringComparison.Ordinal) && !line.StartsWith("incompatibleResourcePacks:", StringComparison.Ordinal)) continue;
                    var json = line[(line.IndexOf(':') + 1)..];
                    try
                    {
                        foreach (var e in System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [])
                            if (e.StartsWith("file/", StringComparison.Ordinal)) set.Add("resourcepacks/" + e[5..].ToLowerInvariant());
                    }
                    catch { /* not a list */ }
                }
            foreach (var rel in new[] { @"config\iris.properties", @"config\oculus.properties", "optionsshaders.txt" })
            {
                var file = System.IO.Path.Combine(gameDir, rel);
                if (!File.Exists(file)) continue;
                foreach (var line in File.ReadLines(file))
                {
                    if (!line.StartsWith("shaderPack=", StringComparison.Ordinal)) continue;
                    var value = Unescape(line["shaderPack=".Length..].Trim());
                    if (value.Length > 0) set.Add("shaderpacks/" + value.ToLowerInvariant());
                }
            }
        }
        catch { /* settings that cannot be read: nothing counts as active */ }
        return set;
    }

    /// <summary>Java .properties escapes ("Name\ 1.2.zip", "\u00e4").</summary>
    static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i == s.Length - 1) { sb.Append(s[i]); continue; }
            var c = s[++i];
            if (c == 'u' && i + 4 < s.Length && int.TryParse(s.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
            {
                sb.Append((char)code);
                i += 4;
            }
            else sb.Append(c switch { 't' => '\t', 'n' => '\n', 'r' => '\r', _ => c });
        }
        return sb.ToString();
    }

    static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    static long DirSize(string path)
    {
        try { return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch { return 0; }
    }
}
