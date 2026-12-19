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
    /// <summary>The version that stays (active, or else the newest).</summary>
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
                foreach (var (pack, list) in byFamily)
                {
                    if (list.Count < 2) continue;
                    var byVersion = Comparer<int[]>.Create(PackVersions.Compare);
                    var ordered = list.OrderByDescending(f => f.Version, byVersion).ThenByDescending(f => f.Modified).ToList();
                    // keep what is switched on in the game; if nothing is, keep the newest version
                    var keep = ordered.Any(f => f.Active) ? ordered.Where(f => f.Active).ToHashSet() : [ordered[0]];
                    groups.Add(new DupGroup
                    {
                        Instance = inst, Folder = folder, Pack = pack,
                        Files = ordered.Select(f => new DupFile
                        {
                            Instance = f.Instance, Folder = f.Folder, Name = f.Name, Path = f.Path, IsDirectory = f.IsDirectory,
                            Size = f.Size, Modified = f.Modified, Version = f.Version, Active = f.Active, Keep = keep.Contains(f),
                        }).ToList(),
                    });
                }
            }
        }
        return groups;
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
