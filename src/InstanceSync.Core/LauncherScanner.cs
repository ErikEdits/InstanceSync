using System.Text.Json;
using System.Text.RegularExpressions;

namespace InstanceSync.Core;

/// <summary>Finds Minecraft instances of all common launchers and clients on this PC.</summary>
public static class LauncherScanner
{
    // Folders that never contain an instance, skipped by the generic search.
    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets", "libraries", "meta", "cache", ".cache", "caches", "java", "jre", "jdk", "jvm", "runtime", "runtimes",
        "natives", "mods", "config", "saves", "logs", "crash-reports", "resourcepacks", "shaderpacks", "screenshots",
        "schematics", "node_modules", "temp", "tmp", "downloads", "icons", "skins", "webcache", "gpucache",
        "code cache", "blob_storage", "local storage", "indexeddb", "session storage", "crashpad", "updates",
        "backups", "trash", "journeymap", "xaero", "xaeroworldmap", "xaerowaypoints", "server-resource-packs",
        "overlay", // LabyMod's temporary launch folder

    };

    public static List<Instance> Scan(SystemDirs d, IEnumerable<string>? customDirs = null)
    {
        var found = new Dictionary<string, Instance>();
        void Add(Instance inst)
        {
            if (!Directory.Exists(inst.GameDir)) return;
            if (!found.ContainsKey(inst.Id)) found[inst.Id] = inst;
        }

        var dotMinecraft = Path.Combine(d.AppData, ".minecraft");

        // --- LabyMod launcher: its instances play in .minecraft unless "separate game folder" is on. -----
        // While the game runs it uses a temporary "overlay" folder and writes everything back afterwards.
        var labyRoot = Path.Combine(d.AppData, "LabyMod");
        var labyShared = new List<string>();
        foreach (var (uid, name, separate) in ReadLabyInstances(Path.Combine(labyRoot, "instances.json")))
        {
            if (!separate) { labyShared.Add(name); continue; }
            var baseDir = Path.Combine(labyRoot, "instances", uid);
            foreach (var sub in new[] { "game", "gameDirectory", "minecraft", ".minecraft", "" })
            {
                var p = sub.Length == 0 ? baseDir : Path.Combine(baseDir, sub);
                if (Directory.Exists(p) && IsGameDir(p)) { Add(new Instance { Launcher = "LabyMod", Name = name, GameDir = p }); break; }
            }
        }

        // --- Minecraft Launcher (.minecraft) and clients that play in it -------------------------------
        if (Directory.Exists(dotMinecraft))
        {
            var shared = SharedClients(d, dotMinecraft);
            if (labyShared.Count > 0)
            {
                var laby = "LabyMod (" + string.Join(", ", labyShared) + ")";
                shared = shared == null ? laby : shared.Replace("LabyMod", laby);
                if (!shared.Contains(laby)) shared += ", " + laby;
            }
            Add(new Instance
            {
                Launcher = "Minecraft Launcher",
                Name = ".minecraft",
                GameDir = dotMinecraft,
                SharedWith = shared,
            });
            foreach (var file in new[] { "launcher_profiles.json", "launcher_profiles_microsoft_store.json" })
                foreach (var (name, dir) in ReadVanillaProfiles(Path.Combine(dotMinecraft, file)))
                    Add(new Instance { Launcher = "Minecraft Launcher", Name = name, GameDir = dir });

            // HMCL / TLauncher / SKLauncher "version isolation": .minecraft\versions\<v> is its own game folder.
            foreach (var v in SafeDirs(Path.Combine(dotMinecraft, "versions")))
                if (IsGameDir(v)) Add(new Instance { Launcher = Loc.T("launcher.isolated"), Name = Path.GetFileName(v), GameDir = v });
        }

        // --- Modrinth App -------------------------------------------------------------------------------
        foreach (var root in new[] { Path.Combine(d.AppData, "ModrinthApp", "profiles"), Path.Combine(d.AppData, "com.modrinth.theseus", "profiles") })
        {
            var dirs = SafeDirs(root).ToList();
            var db = Path.Combine(Path.GetDirectoryName(root)!, "app.db");
            var versions = dirs.Count > 0 && File.Exists(db) ? ModrinthDb.GameVersions(db) : [];
            foreach (var dir in dirs)
            {
                var inst = new Instance { Launcher = "Modrinth App", Name = Path.GetFileName(dir), GameDir = dir };
                if (versions.TryGetValue(inst.Name, out var v))
                {
                    inst.McVersion = v.Mc;
                    inst.Loader = v.Loader?.ToLowerInvariant() switch
                    {
                        "fabric" => "Fabric", "neoforge" => "NeoForge", "forge" => "Forge", "quilt" => "Quilt", null or "" or "vanilla" => null,
                        var other => char.ToUpperInvariant(other[0]) + other[1..],
                    };
                }
                Add(inst);
            }
        }

        // --- CurseForge ---------------------------------------------------------------------------------
        foreach (var root in new[]
                 {
                     Path.Combine(d.UserProfile, "curseforge", "minecraft", "Instances"),
                     Path.Combine(d.UserProfile, "Documents", "Curse", "Minecraft", "Instances"),
                 })
            foreach (var dir in SafeDirs(root))
            {
                var inst = new Instance { Launcher = "CurseForge", Name = Path.GetFileName(dir), GameDir = dir };
                ReadCurseForgeMeta(dir, inst, out var nice);
                Add(nice == null ? inst : new Instance { Launcher = inst.Launcher, Name = nice, GameDir = dir, McVersion = inst.McVersion, Loader = inst.Loader });
            }

        // --- Prism Launcher / PolyMC / MultiMC ----------------------------------------------------------
        var mmcRoots = new List<(string Label, string Root, string Cfg)>
        {
            ("Prism Launcher", Path.Combine(d.AppData, "PrismLauncher"), "prismlauncher.cfg"),
            ("PolyMC", Path.Combine(d.AppData, "PolyMC"), "polymc.cfg"),
            ("MultiMC", Path.Combine(d.UserProfile, "MultiMC"), "multimc.cfg"),
            ("MultiMC", Path.Combine(d.UserProfile, "Desktop", "MultiMC"), "multimc.cfg"),
            ("MultiMC", Path.Combine(d.UserProfile, "Downloads", "MultiMC"), "multimc.cfg"),
        };
        foreach (var (label, root, cfg) in mmcRoots)
        {
            if (!Directory.Exists(root)) continue;
            var instDir = ReadIni(Path.Combine(root, cfg), "InstanceDir") ?? "instances";
            if (!Path.IsPathRooted(instDir)) instDir = Path.Combine(root, instDir);
            foreach (var dir in SafeDirs(instDir))
            {
                var dn = Path.GetFileName(dir);
                if (dn.StartsWith('_') || dn.StartsWith('.')) continue;
                var game = Directory.Exists(Path.Combine(dir, "minecraft")) ? Path.Combine(dir, "minecraft")
                         : Directory.Exists(Path.Combine(dir, ".minecraft")) ? Path.Combine(dir, ".minecraft") : null;
                if (game == null) continue;
                var inst = new Instance { Launcher = label, Name = ReadIni(Path.Combine(dir, "instance.cfg"), "name") ?? dn, GameDir = game };
                ReadMmcPack(Path.Combine(dir, "mmc-pack.json"), inst);
                Add(inst);
            }
        }

        // --- ATLauncher ---------------------------------------------------------------------------------
        foreach (var dir in SafeDirs(Path.Combine(d.AppData, "ATLauncher", "instances")))
        {
            var inst = new Instance { Launcher = "ATLauncher", Name = ReadJsonString(Path.Combine(dir, "instance.json"), "launcher", "name") ?? Path.GetFileName(dir), GameDir = dir };
            inst.McVersion = ReadJsonString(Path.Combine(dir, "instance.json"), "id");
            inst.Loader = ReadJsonString(Path.Combine(dir, "instance.json"), "launcher", "loaderVersion", "type");
            Add(inst);
        }

        // --- GDLauncher (old + Carbon) ------------------------------------------------------------------
        foreach (var dir in SafeDirs(Path.Combine(d.AppData, "gdlauncher_next", "instances")))
        {
            var inst = new Instance { Launcher = "GDLauncher", Name = Path.GetFileName(dir), GameDir = dir };
            inst.McVersion = ReadJsonString(Path.Combine(dir, "config.json"), "loader", "mcVersion");
            inst.Loader = ReadJsonString(Path.Combine(dir, "config.json"), "loader", "loaderType");
            Add(inst);
        }
        foreach (var dir in SafeDirs(Path.Combine(d.AppData, "gdlauncher_carbon", "data", "instances")))
        {
            var game = Path.Combine(dir, "instance");
            Add(new Instance { Launcher = "GDLauncher", Name = ReadJsonString(Path.Combine(dir, "instance.json"), "name") ?? Path.GetFileName(dir), GameDir = Directory.Exists(game) ? game : dir });
        }

        // --- FTB App ------------------------------------------------------------------------------------
        foreach (var root in new[] { Path.Combine(d.LocalAppData, ".ftba", "instances"), Path.Combine(d.UserProfile, ".ftba", "instances") })
            foreach (var dir in SafeDirs(root))
            {
                var json = Path.Combine(dir, "instance.json");
                var inst = new Instance { Launcher = "FTB App", Name = ReadJsonString(json, "name") ?? Path.GetFileName(dir), GameDir = dir };
                inst.McVersion = ReadJsonString(json, "mcVersion");
                inst.Loader = ReadJsonString(json, "modLoader");
                Add(inst);
            }

        // --- Technic ------------------------------------------------------------------------------------
        foreach (var dir in SafeDirs(Path.Combine(d.AppData, ".technic", "modpacks")))
            Add(new Instance { Launcher = "Technic", Name = Path.GetFileName(dir), GameDir = dir });

        // --- NoRisk Client (V3 launcher) ----------------------------------------------------------------
        foreach (var dir in SafeDirs(Path.Combine(d.AppData, "norisk", "NoRiskClientV3", "data", "profiles")))
            Add(new Instance { Launcher = "NoRisk Client", Name = Path.GetFileName(dir), GameDir = dir });

        // --- XMCL ---------------------------------------------------------------------------------------
        foreach (var root in new[] { Path.Combine(d.AppData, "xmcl", "instances"), Path.Combine(d.UserProfile, ".xmcl", "instances") })
            foreach (var dir in SafeDirs(root))
                Add(new Instance { Launcher = "XMCL", Name = Path.GetFileName(dir), GameDir = dir });

        // --- Generic search in the folders of other clients ---------------------------------------------
        var generic = new List<(string Launcher, string Root)>
        {
            ("NoRisk Client", Path.Combine(d.AppData, "norisk")),
            ("NoRisk Client", Path.Combine(d.AppData, ".noriskclient")),
            ("LabyMod", Path.Combine(d.AppData, "LabyMod")),
            ("LabyMod", Path.Combine(d.AppData, ".labymod")),
            ("LabyMod", Path.Combine(d.AppData, "labymod-launcher")),
            ("LabyMod", Path.Combine(d.LocalAppData, "labymodlauncher")),
            ("LabyMod", Path.Combine(d.LocalAppData, "LabyMod")),
            ("LabyMod", Path.Combine(dotMinecraft, "labymod-neo")),
            ("Lunar Client", Path.Combine(d.UserProfile, ".lunarclient")),
            ("Feather Client", Path.Combine(d.AppData, ".feather")),
            ("Badlion Client", Path.Combine(d.AppData, "Badlion Client")),
            ("Salwyrr", Path.Combine(d.AppData, ".salwyrr")),
            ("TLauncher", Path.Combine(d.AppData, ".tlauncher")),
            ("SKLauncher", Path.Combine(d.AppData, ".sklauncher")),
            ("HMCL", Path.Combine(d.AppData, ".hmcl")),
            ("XMCL", Path.Combine(d.AppData, "xmcl")),
            ("Modrinth App", Path.Combine(d.AppData, "ModrinthApp")),
            ("CurseForge", Path.Combine(d.UserProfile, "curseforge", "minecraft")),
            ("PCL", Path.Combine(d.AppData, "PCL")),
        };
        foreach (var (launcher, root) in generic)
            foreach (var dir in FindGameDirs(root, 5))
                Add(new Instance { Launcher = launcher, Name = NiceName(dir), GameDir = dir });

        // --- Folders the user added by hand -------------------------------------------------------------
        if (customDirs != null)
            foreach (var dir in customDirs)
                if (Directory.Exists(dir))
                    Add(new Instance { Launcher = Loc.T("launcher.custom"), Name = NiceName(dir), GameDir = PathUtil.Normalize(dir), IsCustom = true });

        foreach (var inst in found.Values)
        {
            inst.McFixed = inst.McVersion != null;
            if (inst.McVersion == null || inst.Loader == null) GuessVersionFromLog(inst);
        }

        return found.Values
            .OrderBy(i => i.IsCustom ? 99 : LauncherOrder(i.Launcher)).ThenBy(i => i.Launcher, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    static int LauncherOrder(string l) => l switch
    {
        "Minecraft Launcher" => 0, "Modrinth App" => 1, "CurseForge" => 2, "Prism Launcher" => 3,
        "NoRisk Client" => 4, "LabyMod" => 5, _ => 10,
    };

    /// <summary>A folder is a game folder if Minecraft has written its typical files there.</summary>
    public static bool IsGameDir(string dir)
    {
        try
        {
            if (File.Exists(Path.Combine(dir, "options.txt")) || File.Exists(Path.Combine(dir, "servers.dat"))) return true;
            return Directory.Exists(Path.Combine(dir, "saves")) &&
                   (Directory.Exists(Path.Combine(dir, "mods")) || Directory.Exists(Path.Combine(dir, "resourcepacks")) || Directory.Exists(Path.Combine(dir, "config")));
        }
        catch { return false; }
    }

    static IEnumerable<string> FindGameDirs(string root, int maxDepth)
    {
        if (!Directory.Exists(root)) yield break;
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        int visited = 0;
        while (queue.Count > 0 && visited < 5000)
        {
            var (dir, depth) = queue.Dequeue();
            visited++;
            if (IsGameDir(dir)) { yield return dir; continue; }
            if (depth >= maxDepth) continue;
            foreach (var sub in SafeDirs(dir))
            {
                var name = Path.GetFileName(sub);
                if (SkipDirs.Contains(name)) continue;
                try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                queue.Enqueue((sub, depth + 1));
            }
        }
    }

    static string NiceName(string dir)
    {
        var name = Path.GetFileName(dir);
        if (name is ".minecraft" or "minecraft" or "instance" or "game" or "gameDir")
            return Path.GetFileName(Path.GetDirectoryName(dir)) ?? name;
        return name;
    }

    static string? SharedClients(SystemDirs d, string dotMinecraft)
    {
        var list = new List<string>();
        if (Directory.Exists(Path.Combine(d.UserProfile, ".lunarclient"))) list.Add("Lunar Client");
        if (Directory.Exists(Path.Combine(d.AppData, ".feather"))) list.Add("Feather");
        if (Directory.Exists(Path.Combine(d.AppData, "Badlion Client"))) list.Add("Badlion");
        if (Directory.Exists(Path.Combine(dotMinecraft, "labymod-neo")) || Directory.Exists(Path.Combine(dotMinecraft, "LabyMod"))) list.Add("LabyMod");
        if (Directory.Exists(Path.Combine(d.AppData, ".tlauncher"))) list.Add("TLauncher");
        if (Directory.Exists(Path.Combine(d.AppData, ".sklauncher")) || Directory.Exists(Path.Combine(dotMinecraft, "sklauncher"))) list.Add("SKLauncher");
        return list.Count == 0 ? null : string.Join(", ", list);
    }

    static IEnumerable<string> SafeDirs(string root)
    {
        try { return Directory.Exists(root) ? Directory.GetDirectories(root) : []; }
        catch { return []; }
    }

    static IEnumerable<(string Name, string Dir)> ReadVanillaProfiles(string file)
    {
        var list = new List<(string, string)>();
        try
        {
            if (!File.Exists(file)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("profiles", out var profiles)) return list;
            foreach (var p in profiles.EnumerateObject())
            {
                if (!p.Value.TryGetProperty("gameDir", out var gd) || gd.ValueKind != JsonValueKind.String) continue;
                var dir = gd.GetString();
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var name = p.Value.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s ? s
                         : p.Value.TryGetProperty("lastVersionId", out var lv) ? lv.GetString() ?? p.Name : p.Name;
                list.Add((name, Path.GetFullPath(dir)));
            }
        }
        catch { /* broken file: ignore */ }
        return list;
    }

    static List<(string Uid, string Name, bool Separate)> ReadLabyInstances(string file)
    {
        var list = new List<(string, string, bool)>();
        try
        {
            if (!File.Exists(file)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("instances", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var i in arr.EnumerateArray())
            {
                var uid = i.TryGetProperty("uid", out var u) ? u.GetString() : null;
                if (string.IsNullOrEmpty(uid)) continue;
                var name = i.TryGetProperty("name", out var n) ? n.GetString() ?? uid : uid;
                var sep = i.TryGetProperty("separateGameDirectory", out var s) && s.ValueKind == JsonValueKind.True;
                list.Add((uid, name, sep));
            }
        }
        catch { /* ignore */ }
        return list;
    }

    static void ReadCurseForgeMeta(string dir, Instance inst, out string? name)
    {
        name = null;
        var file = Path.Combine(dir, "minecraftinstance.json");
        try
        {
            if (!File.Exists(file)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var r = doc.RootElement;
            if (r.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString();
            if (r.TryGetProperty("gameVersion", out var gv) && gv.ValueKind == JsonValueKind.String) inst.McVersion = gv.GetString();
            if (r.TryGetProperty("baseModLoader", out var bml) && bml.ValueKind == JsonValueKind.Object &&
                bml.TryGetProperty("name", out var ln) && ln.GetString() is { } loader)
                inst.Loader = Capitalize(loader.Split('-')[0]);
        }
        catch { /* ignore */ }
    }

    static void ReadMmcPack(string file, Instance inst)
    {
        try
        {
            if (!File.Exists(file)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("components", out var comps)) return;
            foreach (var c in comps.EnumerateArray())
            {
                var uid = c.TryGetProperty("uid", out var u) ? u.GetString() : null;
                var ver = c.TryGetProperty("version", out var v) ? v.GetString() : null;
                switch (uid)
                {
                    case "net.minecraft": inst.McVersion = ver; break;
                    case "net.fabricmc.fabric-loader": inst.Loader = "Fabric"; break;
                    case "org.quiltmc.quilt-loader": inst.Loader = "Quilt"; break;
                    case "net.neoforged": inst.Loader = "NeoForge"; break;
                    case "net.minecraftforge": inst.Loader = "Forge"; break;
                }
            }
        }
        catch { /* ignore */ }
    }

    static string? ReadIni(string file, string key)
    {
        try
        {
            if (!File.Exists(file)) return null;
            foreach (var line in File.ReadLines(file))
            {
                var i = line.IndexOf('=');
                if (i > 0 && line[..i].Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    var v = line[(i + 1)..].Trim();
                    return v.Length == 0 ? null : v;
                }
            }
        }
        catch { /* ignore */ }
        return null;
    }

    static string? ReadJsonString(string file, params string[] path)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var cur = doc.RootElement;
            foreach (var p in path)
            {
                if (cur.ValueKind != JsonValueKind.Object || !cur.TryGetProperty(p, out cur)) return null;
            }
            return cur.ValueKind == JsonValueKind.String ? cur.GetString() : null;
        }
        catch { return null; }
    }

    static readonly Regex FabricLine = new(@"Loading Minecraft (\S+) with (Fabric|Quilt) Loader", RegexOptions.Compiled);
    static readonly Regex FmlVersion = new(@"--fml\.mcVersion,\s*([0-9][^,\]\s]*)", RegexOptions.Compiled);
    static readonly Regex FmlNeo = new(@"--fml\.neoForgeVersion", RegexOptions.Compiled);
    static readonly Regex FmlForge = new(@"--fml\.forgeVersion", RegexOptions.Compiled);
    static readonly Regex VersionArg = new(@"--version,\s*([0-9][^,\]\s]*)", RegexOptions.Compiled);

    /// <summary>Reads the start of logs/latest.log to find the Minecraft version and loader.</summary>
    public static void GuessVersionFromLog(Instance inst)
    {
        var log = Path.Combine(inst.GameDir, "logs", "latest.log");
        try
        {
            if (!File.Exists(log)) return;
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            for (int i = 0; i < 300; i++)
            {
                var line = sr.ReadLine();
                if (line == null) break;
                var m = FabricLine.Match(line);
                if (m.Success) { inst.McVersion ??= m.Groups[1].Value; inst.Loader ??= m.Groups[2].Value; return; }
                m = FmlVersion.Match(line);
                if (m.Success)
                {
                    inst.McVersion ??= m.Groups[1].Value;
                    inst.Loader ??= FmlNeo.IsMatch(line) ? "NeoForge" : FmlForge.IsMatch(line) ? "Forge" : null;
                    return;
                }
                m = VersionArg.Match(line);
                if (m.Success && inst.McVersion == null) inst.McVersion = m.Groups[1].Value;
            }
        }
        catch { /* ignore */ }
    }

    static string Capitalize(string s) => s.Length == 0 ? s : s.ToLowerInvariant() switch
    {
        "neoforge" => "NeoForge",
        _ => char.ToUpperInvariant(s[0]) + s[1..],
    };
}
