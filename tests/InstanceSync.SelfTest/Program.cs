using System.Diagnostics;
using System.Text;
using InstanceSync.Core;

// Self test: builds fake launcher folders in a scratch directory and runs every sync case against them.
// It never looks at the real Minecraft folders: INSTANCESYNC_FAKE_ROOT and INSTANCESYNC_HOME point into the scratch dir.

if (args.Length > 0 && args[0] == "--scan-real")
{
    // Read-only: lists what the scanner finds on this PC. Nothing is written.
    Console.OutputEncoding = Encoding.UTF8;
    foreach (var i in LauncherScanner.Scan(SystemDirs.Current()))
        Console.WriteLine($"{i.Launcher,-22} {i.Name,-26} {i.VersionText,-20} {(i.SharedWith ?? ""),-12} {i.GameDir}");
    return 0;
}

if (args.Length > 0 && args[0] == "--modrinth-real")
{
    // Read-only: what "Repair Modrinth" and the clean-up would do on this PC. Nothing is written.
    Console.OutputEncoding = Encoding.UTF8;
    var found = LauncherScanner.Scan(SystemDirs.Current()).Where(i => ModrinthDb.DbOf(i) != null).ToList();
    var errs = new List<string>();
    var sw = Stopwatch.StartNew();
    var deadRows = ModrinthDb.FindDead(found, null, errs);
    Console.WriteLine($"dead records: {deadRows.Count} in {sw.ElapsedMilliseconds} ms, errors: {string.Join("; ", errs)}");
    foreach (var g in deadRows.GroupBy(r => r.Instance.Name))
        Console.WriteLine($"  {g.Key,-22} {g.Count(),5}  with content entry: {g.Count(r => r.EntryId != null)}  " +
                          string.Join(", ", g.GroupBy(r => r.Rel.Split('/')[0]).Select(x => $"{x.Key} {x.Count()}")));
    foreach (var r in deadRows.Where(r => r.EntryId != null)) Console.WriteLine($"    entry: {r.Instance.Name}: {r.Rel}");
    var name = args.Length > 1 ? args[1] : null;
    foreach (var grp in PackCleanup.Find(found.Where(i => name == null || i.Name == name)))
        Console.WriteLine($"  dup {grp.Instance.Name} ({grp.Instance.McVersion}): " +
                          string.Join(" | ", grp.Files.Select(f => (f.Keep ? "KEEP " : "") + f.Name + (f.ModrinthWants ? " [modrinth]" : "") + $" fit{f.Fit}")));
    return 0;
}

if (args.Length > 0 && args[0] == "--packs-real")
{
    // Read-only: what the Minecraft version check would do with the real setup (a preview, no cache file, nothing written).
    Console.OutputEncoding = Encoding.UTF8;
    var cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile))!;
    var all = LauncherScanner.Scan(SystemDirs.Current(), cfg.CustomInstanceDirs);
    var chosen = all.Where(i => cfg.SelectedInstances.Contains(i.Id)).ToList();
    foreach (var i in chosen) Console.WriteLine($"  {i.Launcher,-20} {i.Name,-28} {i.McVersion,-10} {(i.McFixed ? "fixed" : "any")}");
    var look = new PackLookup(new ModrinthHttp(), null);
    var ctx = new SyncContext
    {
        State = SyncState.Load(AppPaths.StateFile), Trash = null!, DryRun = true, MatchMc = true, Modrinth = look,
        OwnPacksAnyVersion = args.Contains("--own"), PackUpdates = cfg.PackUpdates, FixWrongPacks = cfg.FixWrongPacks,
    };
    var sw = Stopwatch.StartNew();
    foreach (var item in new[] { SyncItemDef.ResourcePacks, SyncItemDef.ShaderPacks }.Where(x => cfg.EnabledItems.Contains(x.Id)))
        foreach (var r in ItemSync.Run(ctx, item, chosen, cfg))
        {
            Console.WriteLine($"\n{item.Id}: {r.Copies} copies ({r.Downloads} from Modrinth), {r.Replaced} replaced, {r.OtherVersion} other version there, {r.OtherMc} not for that version, {r.McWaiting} waiting, {r.Deletes} deletes, {r.Bytes / 1024 / 1024} MB");
            foreach (var l in r.Lines.Where(l => args.Contains("--all") || !l.Contains(" → ") || l.Contains("Modrinth"))) Console.WriteLine("  " + l);
        }
    Console.WriteLine($"\n{sw.ElapsedMilliseconds} ms, Modrinth offline: {look.Offline}");
    return 0;
}

if (args.Length > 0 && args[0] == "--wrong-real")
{
    // Read-only: what the clean-up window would list as "for another Minecraft version" with the real setup
    // (asks Modrinth with the pack hashes, no cache file, nothing replaced or written).
    Console.OutputEncoding = Encoding.UTF8;
    var cfg = System.Text.Json.JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(AppPaths.ConfigFile))!;
    var all = LauncherScanner.Scan(SystemDirs.Current(), cfg.CustomInstanceDirs);
    var chosen = all.Where(i => cfg.SelectedInstances.Contains(i.Id)).ToList();
    var look = new PackLookup(new ModrinthHttp(), null);
    var sw = Stopwatch.StartNew();
    var scan = PackCleanup.FindWrong(chosen, look);
    foreach (var w in scan.Packs)
        Console.WriteLine($"  {w.Instance.Name,-14} {w.Instance.McVersion,-8} {w.Folder}\\{w.Name}  [{string.Join(",", w.Current.GameVersions)}]  → " +
                          (w.Fit != null ? $"{w.Fit.File.FileName} ({w.Fit.File.Size / 1024} KB)" : "none on Modrinth") + (w.Active ? "  (active)" : ""));
    Console.WriteLine($"\n{scan.Packs.Count} listed ({scan.Packs.Count(w => w.Fit != null)} replaceable) of {scan.Checked} zip files, {sw.ElapsedMilliseconds} ms, offline: {scan.Offline}");
    return 0;
}

if (args.Length > 0 && args[0] == "--modrinth-api")
{
    // The real Modrinth API with one public pack (Better Lanterns v1.3.1 for 1.21.11), nothing from this PC.
    Console.OutputEncoding = Encoding.UTF8;
    var http = new ModrinthHttp();
    const string lanterns = "bf50990b6e4716c88c1d5bf3096cdf113abe1bfb";
    var id = http.Identify([lanterns, "0000000000000000000000000000000000000000"]);
    Console.WriteLine($"identify: {id.Count} found, {(id.TryGetValue(lanterns, out var v) ? $"{v.ProjectId} {v.Name} [{string.Join(",", v.GameVersions)}] {v.File.FileName} {v.File.Size} B" : "-")}");
    var up = http.Latest([lanterns], v?.Loaders ?? ["minecraft"], "26.3");
    Console.WriteLine($"for 26.3: {(up.TryGetValue(lanterns, out var u) ? $"{u.Name} {u.File.FileName} {u.File.Size} B {u.File.Url}" : "none")}");
    var none = http.Latest([lanterns], ["minecraft"], "1.8.9");
    Console.WriteLine($"for 1.8.9: {(none.Count == 0 ? "none (correct)" : "unexpected")}");
    if (u != null)
    {
        var dst = Path.Combine(Path.GetTempPath(), "isync-mr-" + Guid.NewGuid().ToString("N") + ".zip");
        http.Download(u.File, dst);
        var ok = new FileInfo(dst).Length == u.File.Size && ModrinthApis.Sha1Of(dst) == u.File.Sha1 && ModrinthApis.Sha512Of(dst) == u.File.Sha512;
        Console.WriteLine($"download: {new FileInfo(dst).Length} B, hashes {(ok ? "match" : "DO NOT MATCH")}; pack.mcmeta {PackFormats.Read(dst)}");
        File.Delete(dst);
    }
    return 0;
}

if (args.Length > 1 && args[0] == "--modrinth-try")
{
    // Runs "Repair Modrinth" on a copy: <fake root> must hold AppData\Roaming\ModrinthApp\app.db (a copy) and the profiles.
    Console.OutputEncoding = Encoding.UTF8;
    Environment.SetEnvironmentVariable("INSTANCESYNC_FAKE_ROOT", args[1]);
    var found = LauncherScanner.Scan(SystemDirs.FromFakeRoot(args[1])).Where(i => ModrinthDb.DbOf(i) != null).ToList();
    ModrinthDb.RunningOverride = () => false;
    var rowsBefore = ModrinthDb.FindDead(found);
    var sw = Stopwatch.StartNew();
    var res = ModrinthDb.RemoveDead(rowsBefore, Path.Combine(args[1], "backup"));
    Console.WriteLine($"instances {found.Count}, dead {rowsBefore.Count}, removed {res.Removed}, entries {res.Entries}, {sw.ElapsedMilliseconds} ms, errors: {string.Join("; ", res.Errors)}");
    Console.WriteLine("dead afterwards: " + ModrinthDb.FindDead(found).Count);
    return 0;
}

if (args.Length > 1 && args[0] == "--make-demo")
{
    // Builds a fake PC with several launchers for UI checks. Use with INSTANCESYNC_FAKE_ROOT=<dir>\pc, INSTANCESYNC_HOME=<dir>\home.
    var root = Path.GetFullPath(args[1]);
    if (Directory.Exists(root)) Directory.Delete(root, true);
    var pc = Path.Combine(root, "pc");
    var home = Path.Combine(root, "home");
    Environment.SetEnvironmentVariable("INSTANCESYNC_FAKE_ROOT", pc);
    Environment.SetEnvironmentVariable("INSTANCESYNC_HOME", home);
    AppPaths.OverrideHome(home);
    var dd = SystemDirs.FromFakeRoot(pc);
    var now = DateTime.UtcNow;
    void W(string path, string content, int minutesAgo = 600)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, now.AddMinutes(-minutesAgo));
    }
    void Servers(string dir, int minutesAgo, params (string Name, string Ip)[] list)
    {
        var l = new NbtList(NbtType.Compound);
        foreach (var (n, ip) in list) { var c = new NbtCompound(); c["ip"] = NbtValue.Str(ip); c["name"] = NbtValue.Str(n); l.Items.Add(c); }
        var r = new NbtCompound(); r["servers"] = l;
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "servers.dat"), NbtIO.Write(r));
        File.SetLastWriteTimeUtc(Path.Combine(dir, "servers.dat"), now.AddMinutes(-minutesAgo));
    }
    void Instance(string dir, string log, int schem, int worlds, int packs, int minutesAgo, params string[] extras)
    {
        W(Path.Combine(dir, "options.txt"), "version:4671\nfov:0.5\nrenderDistance:12\nkey_key.jump:key.keyboard.space\n", minutesAgo);
        if (log.Length > 0) W(Path.Combine(dir, "logs", "latest.log"), log + "\n");
        for (int i = 0; i < schem; i++) W(Path.Combine(dir, "schematics", $"build_{minutesAgo}_{i}.litematic"), new string('s', 200 + i), minutesAgo + i);
        for (int i = 0; i < worlds; i++)
        {
            W(Path.Combine(dir, "saves", $"World {minutesAgo}-{i}", "level.dat"), "lvl", minutesAgo);
            W(Path.Combine(dir, "saves", $"World {minutesAgo}-{i}", "region", "r.0.0.mca"), new string('r', 4000), minutesAgo);
        }
        for (int i = 0; i < packs; i++) W(Path.Combine(dir, "resourcepacks", $"Pack{i}.zip"), new string('p', 1000), minutesAgo);
        foreach (var x in extras) W(Path.Combine(dir, x, "data.json"), "{}", minutesAgo);
    }
    string Fab(string v) => $"[12:00:00] [main/INFO]: Loading Minecraft {v} with Fabric Loader 0.18.1";
    var mc = Path.Combine(dd.AppData, ".minecraft");
    Instance(mc, "", 3, 2, 4, 900, "axiom");
    Servers(mc, 900, ("OPSUCHT", "opsucht.net"), ("Hypixel", "mc.hypixel.net"));
    W(Path.Combine(dd.AppData, "LabyMod", "instances.json"), "{\"instances\":[{\"uid\":\"a\",\"name\":\"Default\",\"separateGameDirectory\":false},{\"uid\":\"b\",\"name\":\"OPSUCHT\",\"separateGameDirectory\":false}]}");
    var mr = Path.Combine(dd.AppData, "ModrinthApp", "profiles");
    Instance(Path.Combine(mr, "OPSUCHT (4)"), Fab("1.21.11"), 4, 3, 10, 30, "axiom", "replay_recordings");
    Servers(Path.Combine(mr, "OPSUCHT (4)"), 30, ("OPSUCHT", "opsucht.net"), ("Test-Server", "localhost"), ("Freunde", "play.example.org"));
    Instance(Path.Combine(mr, "OPSUCHT (6)"), Fab("1.21.11"), 27, 2, 6, 300);
    Servers(Path.Combine(mr, "OPSUCHT (6)"), 300, ("OPSUCHT", "opsucht.net"));
    Instance(Path.Combine(mr, "OPSUCHT (10)"), Fab("26.3"), 41, 1, 12, 120, "replay_recordings");
    Instance(Path.Combine(mr, "All Of Create"), "[main/INFO]: ModLauncher running: args [--fml.mcVersion, 1.21.1, --fml.neoForgeVersion, 21.1.77]", 0, 1, 0, 2000, "kubejs");
    Instance(Path.Combine(dd.AppData, "norisk", "NoRiskClientV3", "data", "profiles", "mc pack"), Fab("1.21.11"), 2, 0, 1, 5000);
    var cfi = Path.Combine(pc, "curseforge", "minecraft", "Instances", "Create Above and Beyond");
    Instance(cfi, "", 5, 1, 2, 9000, "kubejs");
    W(Path.Combine(cfi, "minecraftinstance.json"), "{\"name\":\"Create: Above and Beyond\",\"gameVersion\":\"1.16.5\",\"baseModLoader\":{\"name\":\"forge-36.2.39\"}}");
    var prism = Path.Combine(dd.AppData, "PrismLauncher", "instances", "Survival");
    W(Path.Combine(prism, "instance.cfg"), "name=Survival mit Freunden\n");
    W(Path.Combine(prism, "mmc-pack.json"), "{\"components\":[{\"uid\":\"net.minecraft\",\"version\":\"1.21.11\"},{\"uid\":\"net.fabricmc.fabric-loader\",\"version\":\"0.18.1\"}]}");
    Instance(Path.Combine(prism, "minecraft"), "", 1, 1, 0, 7000);
    // Several versions of one pack in the same instance (for the clean-up list).
    var o6 = Path.Combine(mr, "OPSUCHT (6)");
    W(Path.Combine(o6, "shaderpacks", "LIGHT-Shaders-1.9.0.zip"), new string('l', 3000), 4000);
    W(Path.Combine(o6, "shaderpacks", "LIGHT-Shaders-1.9.1.zip"), new string('l', 3100), 2000);
    W(Path.Combine(o6, "shaderpacks", "LIGHT-Shaders-1.9.2.zip"), new string('l', 3200), 300);
    W(Path.Combine(o6, "config", "iris.properties"), "enableShaders=true\nshaderPack=LIGHT-Shaders-1.9.1.zip\n", 300);
    W(Path.Combine(mr, "OPSUCHT (10)", "resourcepacks", "Faithful 32x - 1.21.4.zip"), new string('f', 2000), 5000);
    W(Path.Combine(mr, "OPSUCHT (10)", "resourcepacks", "Faithful 32x - 1.21.5.zip"), new string('f', 2100), 600);
    // A conflict so the trash has something: same schematic name, different content.
    W(Path.Combine(mr, "OPSUCHT (6)", "schematics", "Basis.litematic"), "old base", 400);
    W(Path.Combine(mr, "OPSUCHT (4)", "schematics", "Basis.litematic"), "new base v2", 20);

    // a Modrinth App database with three records of packs that are gone (for the "Repair Modrinth" banner)
    using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(Path.GetDirectoryName(mr)!, "app.db")};Pooling=False"))
    {
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE instances (id TEXT NOT NULL PRIMARY KEY, path TEXT NOT NULL UNIQUE, applied_content_set_id TEXT NULL, name TEXT NOT NULL);
            CREATE TABLE instance_content_sets (id TEXT NOT NULL PRIMARY KEY, instance_id TEXT NOT NULL, game_version TEXT NOT NULL, loader TEXT NOT NULL);
            CREATE TABLE instance_files (id TEXT NOT NULL PRIMARY KEY, instance_id TEXT NOT NULL, relative_path TEXT NOT NULL, file_name TEXT NOT NULL,
                enabled INTEGER NOT NULL, sha1 TEXT NOT NULL, size INTEGER NOT NULL, missing INTEGER NOT NULL DEFAULT 0, added_at INTEGER NOT NULL, modified_at INTEGER NOT NULL);
            CREATE TABLE instance_content_entries (id TEXT NOT NULL PRIMARY KEY, instance_id TEXT NOT NULL, content_set_id TEXT NOT NULL, file_id TEXT NULL,
                project_type TEXT NOT NULL, project_id TEXT NULL, version_id TEXT NULL, source_kind TEXT NOT NULL, added_at INTEGER NOT NULL, modified_at INTEGER NOT NULL);
            CREATE TABLE instance_content_update_checks (content_entry_id TEXT NOT NULL PRIMARY KEY, update_channel TEXT NOT NULL, update_version_id TEXT NULL, checked_at INTEGER NOT NULL);
            INSERT INTO instances VALUES ('legacy:OPSUCHT (4)', 'OPSUCHT (4)', NULL, 'BUilding'), ('legacy:OPSUCHT (6)', 'OPSUCHT (6)', NULL, 'OPSUCHT'),
                ('legacy:OPSUCHT (10)', 'OPSUCHT (10)', 'set:10', 'OPSUCHT 26');
            INSERT INTO instance_content_sets VALUES ('set:10', 'legacy:OPSUCHT (10)', '26.3', 'fabric');
            INSERT INTO instance_files VALUES
                ('f1', 'legacy:OPSUCHT (4)', 'resourcepacks/Better Lanterns v1.3.1 - 1.21.11.zip', 'Better Lanterns v1.3.1 - 1.21.11.zip', 1, 's', 1, 1, 0, 0),
                ('f2', 'legacy:OPSUCHT (4)', 'shaderpacks/VertaLuxV7.zip', 'VertaLuxV7.zip', 1, 's', 1, 1, 0, 0),
                ('f3', 'legacy:OPSUCHT (6)', 'resourcepacks/Old Pack.zip', 'Old Pack.zip', 1, 's', 1, 1, 0, 0);
            INSERT INTO instance_content_entries VALUES ('e1', 'legacy:OPSUCHT (4)', 'set', 'f1', 'resourcepack', 'p', 'v', 'local', 0, 0);
            """;
        cmd.ExecuteNonQuery();
    }

    // a fake Modrinth for the demo PC (used by the app because it lies in the fake root): OPSUCHT (10) plays 26.3 but has
    // two 1.21.11 packs, one of them has a 26.3 version
    {
        var fakeMr = Path.Combine(pc, "modrinth-fake");
        Directory.CreateDirectory(fakeMr);
        var cat = new List<string>();
        void Pub(string project, string file, string[] mcs, int daysAgo)
        {
            var path = Path.Combine(fakeMr, file);
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(file + new string('#', 30000 + file.Length * 97)));
            cat.Add(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["id"] = project + daysAgo, ["project_id"] = project, ["name"] = file, ["game_versions"] = mcs, ["loaders"] = new[] { "minecraft" },
                ["date_published"] = now.AddDays(-daysAgo).ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["files"] = new[] { new Dictionary<string, object> { ["url"] = file, ["filename"] = file, ["primary"] = true, ["size"] = new FileInfo(path).Length,
                    ["hashes"] = new Dictionary<string, string> { ["sha1"] = ModrinthApis.Sha1Of(path), ["sha512"] = ModrinthApis.Sha512Of(path) } } },
            }));
        }
        Pub("lant", "Better Lanterns v1.3.1 - 1.21.11.zip", ["1.21.11"], 40);
        Pub("lant", "Better Lanterns v1.4.0 - 26.2+26.3.zip", ["26.2", "26.3"], 6);
        Pub("ladders", "3D Ladders v1.2.1 - 1.21.11.zip", ["1.21.9", "1.21.10", "1.21.11"], 50);
        File.WriteAllText(Path.Combine(fakeMr, "catalog.json"), "[" + string.Join(",", cat) + "]");
        foreach (var f in new[] { "Better Lanterns v1.3.1 - 1.21.11.zip", "3D Ladders v1.2.1 - 1.21.11.zip" })
        {
            var dst = Path.Combine(mr, "OPSUCHT (10)", "resourcepacks", f);
            File.Copy(Path.Combine(fakeMr, f), dst);
            File.SetLastWriteTimeUtc(dst, now.AddDays(-9));
        }
    }

    var sel = new[] { mc, Path.Combine(mr, "OPSUCHT (4)"), Path.Combine(mr, "OPSUCHT (6)"), Path.Combine(mr, "OPSUCHT (10)") };
    var cfg0 = new AppConfig { SelectedInstances = sel.Select(PathUtil.Key).ToList(), EnabledItems = ["schematics", "servers", "options", "worlds"], Worlds = ["world 30-0", "world 300-1"] };
    if (args.Contains("--en")) cfg0.Language = "en";
    Directory.CreateDirectory(home);
    cfg0.Save();
    var demo = new SyncService(cfg0) { RunningOverride = () => new HashSet<string>(), UseLogFallback = false };
    demo.Rescan();
    demo.RunNow(["schematics", "servers"]);
    // Leave worlds and options for the preview: write the config but keep the state from the first run.
    Console.WriteLine("demo ready: " + root);
    return 0;
}

var baseDir = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Path.GetTempPath(), "instancesync-selftest");
if (Directory.Exists(baseDir))
{
    // rmdir removes junctions without following them
    Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir /s /q \"{baseDir}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
}
Directory.CreateDirectory(baseDir);
Console.OutputEncoding = Encoding.UTF8;

int failures = 0, passes = 0;
void Check(bool ok, string what)
{
    if (ok) { passes++; Console.WriteLine("  ok   " + what); }
    else { failures++; Console.ForegroundColor = ConsoleColor.Red; Console.WriteLine("  FAIL " + what); Console.ResetColor(); }
}

var t0 = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
int envCounter = 0;

(string Fake, SystemDirs Dirs) NewEnv(string name)
{
    var root = Path.Combine(baseDir, $"{++envCounter:00}-{name}");
    var fake = Path.Combine(root, "pc");
    var home = Path.Combine(root, "home");
    Directory.CreateDirectory(fake);
    Environment.SetEnvironmentVariable("INSTANCESYNC_FAKE_ROOT", fake);
    Environment.SetEnvironmentVariable("INSTANCESYNC_HOME", home);
    AppPaths.OverrideHome(home);
    return (fake, SystemDirs.FromFakeRoot(fake));
}

void Write(string path, string content, DateTime? mtime = null)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllText(path, content);
    File.SetLastWriteTimeUtc(path, mtime ?? t0);
}

string? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

SyncService NewService(SystemDirs d, string[] instanceDirs, string[] items, Action<AppConfig>? tweak = null)
{
    var cfg = new AppConfig
    {
        SelectedInstances = instanceDirs.Select(PathUtil.Key).ToList(),
        EnabledItems = items.ToList(),
    };
    tweak?.Invoke(cfg);
    Directory.CreateDirectory(AppPaths.Home);
    cfg.Save();
    var svc = new SyncService(cfg) { RunningOverride = () => new HashSet<string>(), UseLogFallback = false };
    svc.Logged += e => Console.WriteLine($"         [{e.Level}] {e.Text}");
    svc.Rescan();
    return svc;
}

string[] Modrinth(SystemDirs d, params string[] names) =>
    names.Select(n => { var p = Path.Combine(d.AppData, "ModrinthApp", "profiles", n); Directory.CreateDirectory(p); return p; }).ToArray();

// =================================================================================================== 1 detection
Console.WriteLine("\n[1] Launcher detection");
{
    var (fake, d) = NewEnv("detect");
    var mc = Path.Combine(d.AppData, ".minecraft");
    Write(Path.Combine(mc, "options.txt"), "version:4189\n");
    var customGame = Path.Combine(fake, "games", "vanillaCustom");
    Write(Path.Combine(customGame, "options.txt"), "version:3955\n");
    Write(Path.Combine(mc, "launcher_profiles.json"),
        "{\"profiles\":{\"abc\":{\"name\":\"Custom Profile\",\"gameDir\":\"" + customGame.Replace("\\", "\\\\") + "\",\"lastVersionId\":\"1.21.1\"},\"def\":{\"name\":\"Latest\",\"lastVersionId\":\"latest-release\"}}}");
    Write(Path.Combine(mc, "versions", "1.20.1-iso", "options.txt"), "version:3465\n");
    Write(Path.Combine(mc, "versions", "1.21", "1.21.json"), "{}");
    var alpha = Modrinth(d, "Alpha", "Beta", "Gamma")[0];
    Write(Path.Combine(alpha, "logs", "latest.log"), "[12:00:00] [main/INFO]: Loading Minecraft 1.21.11 with Fabric Loader 0.18.1\n");
    var cf = Path.Combine(fake, "curseforge", "minecraft", "Instances", "CF Pack");
    Write(Path.Combine(cf, "minecraftinstance.json"), "{\"name\":\"CF Pack Nice\",\"gameVersion\":\"1.20.1\",\"baseModLoader\":{\"name\":\"forge-47.2.0\"}}");
    var prism = Path.Combine(d.AppData, "PrismLauncher", "instances", "PrismInst");
    Write(Path.Combine(prism, "instance.cfg"), "[General]\nname=Prism Name\n");
    Write(Path.Combine(prism, "mmc-pack.json"), "{\"components\":[{\"uid\":\"net.minecraft\",\"version\":\"1.21.1\"},{\"uid\":\"net.neoforged\",\"version\":\"21.1.1\"}]}");
    Write(Path.Combine(prism, "minecraft", "options.txt"), "version:3955\n");
    Directory.CreateDirectory(Path.Combine(d.AppData, "norisk", "NoRiskClientV3", "data", "profiles", "NRC 1.21"));
    var laby = Path.Combine(d.AppData, "LabyMod");
    Write(Path.Combine(laby, "instances.json"),
        "{\"instances\":[{\"uid\":\"u1\",\"name\":\"OPSUCHT\",\"separateGameDirectory\":false},{\"uid\":\"u2\",\"name\":\"Laby Separate\",\"separateGameDirectory\":true}]}");
    Write(Path.Combine(laby, "instances", "u1", "overlay", "options.txt"), "stale overlay\n");
    Write(Path.Combine(laby, "instances", "u2", "game", "options.txt"), "version:4671\n");
    Directory.CreateDirectory(Path.Combine(fake, ".lunarclient"));
    var nf = Path.Combine(d.LocalAppData, "neoforge-thing", "game");
    Write(Path.Combine(nf, "options.txt"), "x:1\n");

    var list = LauncherScanner.Scan(d, [nf]);
    foreach (var i in list) Console.WriteLine($"         {i.Launcher,-36} {i.Name,-18} {i.VersionText,-18} {i.GameDir}");
    Instance? Find(string launcher, string name) => list.FirstOrDefault(i => i.Launcher == launcher && i.Name == name);
    var dot = Find("Minecraft Launcher", ".minecraft");
    Check(dot != null, ".minecraft found");
    Check(dot?.SharedWith?.Contains("Lunar") == true, ".minecraft notes Lunar Client");
    Check(Find("Minecraft Launcher", "Custom Profile") != null, "launcher profile with own gameDir found");
    Check(list.Any(i => i.Name == "1.20.1-iso"), "isolated version folder found");
    Check(!list.Any(i => i.Name == "1.21"), "plain version folder ignored");
    Check(Find("Modrinth App", "Alpha")?.VersionText == "1.21.11 · Fabric", "Modrinth instance + version from latest.log");
    Check(Find("Modrinth App", "Gamma") != null, "empty Modrinth profile found");
    var cfi = Find("CurseForge", "CF Pack Nice");
    Check(cfi?.VersionText == "1.20.1 · Forge", "CurseForge name + version from minecraftinstance.json");
    var pi = Find("Prism Launcher", "Prism Name");
    Check(pi != null && pi.GameDir.EndsWith("minecraft") && pi.VersionText == "1.21.1 · NeoForge", "Prism instance (minecraft subfolder, mmc-pack)");
    Check(Find("NoRisk Client", "NRC 1.21") != null, "NoRisk Client profile found");
    Check(dot?.SharedWith?.Contains("LabyMod (OPSUCHT)") == true, ".minecraft notes the LabyMod instances that play in it");
    Check(Find("LabyMod", "Laby Separate")?.GameDir.EndsWith(@"u2\game") == true, "LabyMod instance with its own game folder found");
    Check(!list.Any(i => i.GameDir.Contains("overlay")), "LabyMod's temporary overlay folder is not an instance");
    Check(list.Any(i => i.IsCustom && i.Name == "neoforge-thing"), "own folder added (name from parent of 'game')");
    Check(list.Select(i => i.Id).Distinct().Count() == list.Count, "no duplicates");
}

// =================================================================================================== 2 folders
Console.WriteLine("\n[2] Folder sync (schematics)");
{
    var (_, d) = NewEnv("folders");
    var dirs = Modrinth(d, "A", "B", "C");
    string S(int i, string rel) => Path.Combine(dirs[i], "schematics", rel);
    Write(S(0, "house.litematic"), "A-house", t0.AddMinutes(10));
    Write(S(0, @"sub\tower.nbt"), "tower", t0);
    Write(S(1, "house.litematic"), "B-house-old", t0);
    Write(S(1, "bridge.litematic"), "bridge", t0);
    var svc = NewService(d, dirs, ["schematics"]);

    var r = svc.RunNow();
    Check(Enumerable.Range(0, 3).All(i => ReadOrNull(S(i, "house.litematic")) == "A-house"), "union: newest house everywhere");
    Check(Enumerable.Range(0, 3).All(i => ReadOrNull(S(i, @"sub\tower.nbt")) == "tower"), "sub folder copied");
    Check(Enumerable.Range(0, 3).All(i => ReadOrNull(S(i, "bridge.litematic")) == "bridge"), "bridge copied");
    Check(svc.Trash.Entries.Count == 1 && svc.Trash.Entries[0].Reason == "replaced" && File.ReadAllText(svc.Trash.Entries[0].TrashPath) == "B-house-old",
        "older conflicting house of B is in the trash");
    Check(File.GetLastWriteTimeUtc(S(2, "house.litematic")) == t0.AddMinutes(10), "copy keeps the modification time");

    Write(S(2, "new.litematic"), "new", t0.AddMinutes(20));
    svc.RunNow();
    Check(ReadOrNull(S(0, "new.litematic")) == "new" && ReadOrNull(S(1, "new.litematic")) == "new", "file added in C arrives in A and B");

    File.Delete(S(1, "bridge.litematic"));
    svc.RunNow();
    Check(!File.Exists(S(0, "bridge.litematic")) && !File.Exists(S(2, "bridge.litematic")), "file deleted in B disappears everywhere");
    Check(svc.Trash.Entries.Count(e => e.RelPath.EndsWith("bridge.litematic")) == 1, "only one copy of the deleted file in the trash");

    Write(S(0, @"sub\tower.nbt"), "tower v2", t0.AddMinutes(30));
    svc.RunNow();
    Check(ReadOrNull(S(1, @"sub\tower.nbt")) == "tower v2" && ReadOrNull(S(2, @"sub\tower.nbt")) == "tower v2", "changed file updates everywhere");
    Check(svc.Trash.Entries.Count == 2, "a normal update does not fill the trash");

    Write(S(0, "house.litematic"), "A2", t0.AddMinutes(40));
    Write(S(2, "house.litematic"), "C2", t0.AddMinutes(41));
    svc.RunNow();
    Check(Enumerable.Range(0, 3).All(i => ReadOrNull(S(i, "house.litematic")) == "C2"), "conflict: newest change wins");
    Check(svc.Trash.Entries.Any(e => e.Reason == "replaced" && File.ReadAllText(e.TrashPath) == "A2"), "conflict: losing version in the trash");

    r = svc.RunNow();
    Check(r.All(x => !x.HasChanges), "second run changes nothing");

    for (int i = 0; i < 6; i++) Write(S(0, $"bulk{i}.nbt"), "bulk" + i, t0.AddMinutes(50));
    svc.RunNow();
    Check(File.Exists(S(1, "bulk5.nbt")), "bulk files spread");
    Directory.Delete(Path.Combine(dirs[0], "schematics"), true);
    r = svc.RunNow();
    Check(svc.Held.Count == 1 && svc.Held[0].Instance.Name == "A", "mass deletion is held");
    Check(File.Exists(S(1, "bulk5.nbt")) && File.Exists(S(2, "house.litematic")), "held: nothing deleted in other instances");
    Check(!File.Exists(S(0, "house.litematic")), "held: nothing copied back yet");
    svc.ResolveHeld(svc.Held[0], deleteEverywhere: false);
    svc.RunNow();
    Check(File.Exists(S(0, "bulk5.nbt")) && ReadOrNull(S(0, "house.litematic")) == "C2", "'bring back' restores the folder");

    Directory.Delete(Path.Combine(dirs[0], "schematics"), true);
    svc.RunNow();
    var trashBefore = svc.Trash.Entries.Count;
    Check(svc.Held.Count == 1, "second mass deletion held again");
    svc.ResolveHeld(svc.Held[0], deleteEverywhere: true);
    svc.RunNow();
    Check(!Directory.EnumerateFiles(Path.Combine(dirs[1], "schematics"), "*", SearchOption.AllDirectories).Any(), "'delete everywhere' empties B");
    Check(svc.Trash.Entries.Count - trashBefore == 9, "every deleted file is once in the trash (9 files)");

    // restore from trash → comes back and spreads again
    var entry = svc.Trash.Entries.First(e => e.RelPath.EndsWith("new.litematic"));
    var restored = svc.Trash.Restore(entry);
    Check(File.Exists(restored), "trash restore puts the file back");
    svc.RunNow();
    Check(Enumerable.Range(0, 3).All(i => File.Exists(S(i, "new.litematic"))), "restored file spreads to all instances");

    // live: the background watcher picks up a new file
    svc.Start();
    Thread.Sleep(2500);
    Write(S(1, "live.litematic"), "live!", DateTime.UtcNow);
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed < TimeSpan.FromSeconds(15) && !(File.Exists(S(0, "live.litematic")) && File.Exists(S(2, "live.litematic")))) Thread.Sleep(200);
    Check(ReadOrNull(S(0, "live.litematic")) == "live!" && ReadOrNull(S(2, "live.litematic")) == "live!", $"live sync by watcher ({sw.Elapsed.TotalSeconds:0.0} s)");
    File.Delete(S(2, "live.litematic"));
    sw.Restart();
    while (sw.Elapsed < TimeSpan.FromSeconds(15) && (File.Exists(S(0, "live.litematic")) || File.Exists(S(1, "live.litematic")))) Thread.Sleep(200);
    Check(!File.Exists(S(0, "live.litematic")) && !File.Exists(S(1, "live.litematic")), $"live deletion by watcher ({sw.Elapsed.TotalSeconds:0.0} s)");
    svc.Dispose();
}

// =================================================================================================== 2b files a running game keeps open
Console.WriteLine("\n[2b] Files a running game keeps open (resource packs)");
{
    var (_, d) = NewEnv("inuse");
    var dirs = Modrinth(d, "A", "B");
    string R(int i, string rel) => Path.Combine(dirs[i], "resourcepacks", rel);
    Write(R(0, "pack.zip"), "pack v1", t0);
    Write(R(1, "pack.zip"), "pack v1", t0);
    Write(R(0, "other.zip"), "other", t0);
    var svc = NewService(d, dirs, ["resourcepacks"]);
    var logs = new System.Collections.Concurrent.ConcurrentQueue<LogEntry>();
    svc.Logged += logs.Enqueue;
    svc.RunNow();
    Check(ReadOrNull(R(1, "other.zip")) == "other", "start: packs in sync");

    // B "runs" and keeps pack.zip open the way Minecraft does (reading, no delete sharing)
    svc.RunningOverride = () => new HashSet<string> { PathUtil.Key(dirs[1]) };
    svc.RefreshRunning();
    Write(R(0, "pack.zip"), "pack v2", t0.AddMinutes(10));
    var held = new FileStream(R(1, "pack.zip"), FileMode.Open, FileAccess.Read, FileShare.Read);
    logs.Clear();
    var r1 = svc.RunNow();
    Check(ReadOrNull(R(1, "pack.zip")) == "pack v1", "the open file in the running instance is left alone");
    Check(r1.Sum(x => x.Waiting) == 1 && r1.Sum(x => x.Failed) == 0, "counted as waiting, not as an error");
    Check(r1.All(x => x.Copies == 0 && x.Lines.Count == 0), "nothing is reported as copied");
    Check(!logs.Any(e => e.Level >= LogLevel.Warn), "no warning in the log");
    var waitText = Loc.T("log.waitInUse", ItemSync.ItemName(SyncItemDef.ResourcePacks), 1, "B");
    Check(logs.Count(e => e.Text == waitText) == 1, "one calm note: waits until the game is closed");
    logs.Clear();
    svc.RunNow();
    svc.RunNow();
    Check(logs.IsEmpty, "the retries stay quiet");

    svc.Start();
    Thread.Sleep(2500); // the first background run happens while the game still runs
    held.Dispose();     // the game is closed: Minecraft lets go of the file …
    svc.RunningOverride = () => new HashSet<string>();
    svc.RefreshRunning(); // … and InstanceSync notices that B stopped
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed < TimeSpan.FromSeconds(15) && ReadOrNull(R(1, "pack.zip")) != "pack v2") Thread.Sleep(200);
    Check(ReadOrNull(R(1, "pack.zip")) == "pack v2", $"synced right after the game closed ({sw.Elapsed.TotalSeconds:0.0} s)");
    Check(svc.Trash.Entries.Count == 0, "a normal update after waiting does not fill the trash");

    // not running, but another program has a file open: warned once, not on every retry
    var held2 = new FileStream(R(0, "other.zip"), FileMode.Open, FileAccess.Read, FileShare.Read);
    Write(R(1, "other.zip"), "other v2", t0.AddMinutes(20));
    logs.Clear();
    svc.RunNow();
    svc.RunNow();
    Thread.Sleep(3000); // the watcher's own run as well
    Check(logs.Count(e => e.Level == LogLevel.Warn) == 1, "a file open in another program: one warning, not one per retry");
    held2.Dispose();
    svc.RunNow();
    Check(ReadOrNull(R(0, "other.zip")) == "other v2", "and it is synced once the file is free");
    svc.Dispose();
}

// =================================================================================================== 3 servers
Console.WriteLine("\n[3] Server list");
{
    var (_, d) = NewEnv("servers");
    var dirs = Modrinth(d, "A", "B", "C");
    string P(int i) => Path.Combine(dirs[i], "servers.dat");
    NbtCompound Server(string name, string ip, string? icon = null, byte? accept = null)
    {
        var c = new NbtCompound();
        if (icon != null) c["icon"] = NbtValue.Str(icon);
        c["ip"] = NbtValue.Str(ip);
        c["name"] = NbtValue.Str(name);
        if (accept != null) c["acceptTextures"] = NbtValue.Byte(accept.Value);
        return c;
    }
    void WriteServers(int i, DateTime mtime, params NbtCompound[] servers)
    {
        var list = new NbtList(NbtType.Compound);
        list.Items.AddRange(servers);
        var root = new NbtCompound();
        root["servers"] = list;
        File.WriteAllBytes(P(i), NbtIO.Write(root));
        File.SetLastWriteTimeUtc(P(i), mtime);
    }
    List<NbtCompound> ReadServers(int i) =>
        File.Exists(P(i)) && NbtIO.Read(File.ReadAllBytes(P(i)), out _)["servers"] is NbtList l ? l.Items.OfType<NbtCompound>().ToList() : [];
    string Names(int i) => string.Join("|", ReadServers(i).Select(c => c.GetString("name")));

    WriteServers(0, t0.AddMinutes(10), Server("Hypixel", "mc.hypixel.net", "AAA"), Server("Ä Server 🙂", "play.ä.de"));
    WriteServers(1, t0, Server("Hypixel", "mc.hypixel.net"), Server("Local", "localhost:25565", accept: 1));
    var svc = NewService(d, dirs, ["servers"]);
    svc.RunNow();
    Console.WriteLine("         A: " + Names(0) + "   B: " + Names(1) + "   C: " + Names(2));
    Check(Names(0) == "Hypixel|Ä Server 🙂|Local" && Names(1) == Names(0) && Names(2) == Names(0), "union of server lists, order of newest list");
    Check(ReadServers(0)[0].GetString("icon") == "AAA", "own server icon kept");
    Check(ReadServers(2).First(c => c.GetString("ip") == "localhost:25565").GetByte("acceptTextures") == 1, "extra server fields kept");
    Check(Directory.Exists(AppPaths.BackupDir) && Directory.GetFiles(AppPaths.BackupDir, "servers.dat.*", SearchOption.AllDirectories).Length == 2, "one-time backup of the existing server lists");

    var b = ReadServers(1).Where(c => c.GetString("name") != "Local").ToArray();
    WriteServers(1, t0.AddMinutes(20), b);
    svc.RunNow();
    Check(Names(0) == "Hypixel|Ä Server 🙂" && Names(2) == Names(0), "server removed in B is removed everywhere");

    svc.RunningOverride = () => new HashSet<string> { PathUtil.Key(dirs[1]) };
    svc.RefreshRunning();
    var a = ReadServers(0); a.Add(Server("New One", "new.example.org"));
    WriteServers(0, t0.AddMinutes(30), [.. a]);
    var res = svc.RunNow();
    Check(Names(2).Contains("New One") && !Names(1).Contains("New One"), "running instance B is not written");
    Check(res.Sum(x => x.Waiting) == 1, "B is reported as waiting");
    var bl = ReadServers(1); bl[0]["name"] = NbtValue.Str("Hypixel Main");
    WriteServers(1, t0.AddMinutes(40), [.. bl]);
    svc.RunNow();
    Check(Names(0).StartsWith("Hypixel Main") && Names(2).StartsWith("Hypixel Main"), "rename inside the running instance spreads");
    svc.RunningOverride = () => new HashSet<string>();
    svc.RefreshRunning();
    svc.RunNow();
    Check(Names(1) == Names(0) && Names(1).Contains("New One") && Names(1).StartsWith("Hypixel Main"), "B catches up after the game closed");

    var ra = ReadServers(0); ra.Reverse();
    WriteServers(0, t0.AddMinutes(50), [.. ra]);
    svc.RunNow();
    Check(Names(1) == Names(0) && Names(2) == Names(0) && Names(0).StartsWith("New One"), "new order spreads");
    var again = svc.RunNow();
    Check(again.All(x => !x.HasChanges), "second run changes nothing");
}

// =================================================================================================== 4 options
Console.WriteLine("\n[4] options.txt");
{
    var (_, d) = NewEnv("options");
    var dirs = Modrinth(d, "A", "B", "C");
    string P(int i) => Path.Combine(dirs[i], "options.txt");
    string? Val(int i, string key) => File.ReadAllLines(P(i)).Select(l => l.Split(':', 2)).Where(p => p[0] == key).Select(p => p[1]).FirstOrDefault();
    Write(P(0), "version:4189\nfov:0.5\nkey_key.jump:key.keyboard.space\nlang:de_de\nrenderDistance:12\nmaxFps:120\nresourcePacks:[\"vanilla\",\"file/Faithful.zip\"]\n", t0.AddMinutes(50));
    Write(P(1), "version:3955\nfov:0.0\nkey_key.jump:key.keyboard.j\nlang:en_us\nrenderDistance:8\nsomethingModded:1\n", t0);
    var svc = NewService(d, dirs, ["options"], c => c.OptionCategories = ["keys", "video", "packs"]);
    svc.RunNow();
    Check(Val(1, "fov") == "0.5" && Val(1, "key_key.jump") == "key.keyboard.space" && Val(1, "renderDistance") == "12", "newer values copied to B");
    Check(Val(1, "maxFps") == "120", "missing key appended");
    Check(Val(1, "resourcePacks") == "[\"vanilla\",\"file/Faithful.zip\"]", "value with ':' and quotes kept intact");
    Check(Val(1, "lang") == "en_us" && Val(0, "lang") == "de_de", "unselected category (language) untouched");
    Check(Val(1, "version") == "3955", "version line never synced");
    Check(Val(1, "somethingModded") == "1" && Val(0, "somethingModded") == null, "unknown keys stay in their instance");
    Check(!File.Exists(P(2)), "instance without options.txt is left alone");

    Write(P(1), File.ReadAllText(P(1)).Replace("renderDistance:12", "renderDistance:16"), t0.AddMinutes(60));
    svc.RunNow();
    Check(Val(0, "renderDistance") == "16", "change in B goes to A");

    svc.RunningOverride = () => new HashSet<string> { PathUtil.Key(dirs[1]) };
    svc.RefreshRunning();
    Write(P(0), File.ReadAllText(P(0)).Replace("fov:0.5", "fov:1.0"), t0.AddMinutes(70));
    svc.RunNow();
    Check(Val(1, "fov") == "0.5", "running B is not written");
    svc.RunningOverride = () => new HashSet<string>();
    svc.RefreshRunning();
    svc.RunNow();
    Check(Val(1, "fov") == "1.0", "B gets the change after closing");
    Check(svc.RunNow().All(x => !x.HasChanges), "second run changes nothing");
}

// =================================================================================================== 5 worlds
Console.WriteLine("\n[5] Worlds");
{
    var (_, d) = NewEnv("worlds");
    var dirs = Modrinth(d, "A", "B", "C");
    string W(int i, string world, string rel = "") => Path.Combine(dirs[i], "saves", world, rel);
    Write(W(0, "World1", "level.dat"), "lvl1", t0);
    Write(W(0, "World1", @"region\r.0.0.mca"), "region1", t0);
    Write(W(0, "World1", "session.lock"), "☃", t0);
    Write(W(1, "World2", "level.dat"), "lvl2", t0);
    Write(W(1, "World2", @"region\r.0.0.mca"), "region2", t0);
    Write(W(1, "NotAWorld", "readme.txt"), "x", t0);
    var svc = NewService(d, dirs, ["worlds"], c => c.SyncAllWorlds = true);
    svc.RunNow();
    Check(Enumerable.Range(0, 3).All(i => File.Exists(W(i, "World1", @"region\r.0.0.mca")) && File.Exists(W(i, "World2", "level.dat"))), "worlds spread to all instances");
    Check(!Directory.Exists(W(0, "NotAWorld")), "folders without level.dat are ignored");
    Check(!File.Exists(W(1, "World1", "session.lock")), "session.lock is not copied");

    // A world that is open (session.lock locked) blocks its instance.
    Write(W(1, "World2", @"region\r.1.0.mca"), "more", t0.AddMinutes(5));
    Write(W(0, "World1", "session.lock"), "☃", t0);
    using (var lockStream = new FileStream(W(0, "World1", "session.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
    {
        lockStream.Lock(0, long.MaxValue);
        Check(RunningDetector.IsWorldLocked(W(0, "World1")), "locked world detected");
        var res = svc.RunNow();
        Check(!File.Exists(W(0, "World2", @"region\r.1.0.mca")) && File.Exists(W(2, "World2", @"region\r.1.0.mca")), "instance with an open world is skipped");
        Check(res.Sum(x => x.Waiting) == 1, "skipped instance reported as waiting");
        lockStream.Unlock(0, long.MaxValue);
    }
    svc.RunNow();
    Check(File.Exists(W(0, "World2", @"region\r.1.0.mca")), "after closing the world the instance catches up");

    svc.RunningOverride = () => new HashSet<string> { PathUtil.Key(dirs[2]) };
    svc.RefreshRunning();
    Write(W(0, "World1", "level.dat"), "lvl1-v2", t0.AddMinutes(9));
    svc.RunNow();
    Check(File.ReadAllText(W(1, "World1", "level.dat")) == "lvl1-v2" && File.ReadAllText(W(2, "World1", "level.dat")) == "lvl1", "running instance C untouched");
    svc.RunningOverride = () => new HashSet<string>();
    svc.RefreshRunning();
    svc.RunNow();
    Check(File.ReadAllText(W(2, "World1", "level.dat")) == "lvl1-v2", "C updated after closing");

    Directory.Delete(W(2, "World2"), true);
    svc.RunNow();
    Check(!Directory.Exists(W(0, "World2")) && !Directory.Exists(W(1, "World2")), "deleted world disappears everywhere");
    Check(svc.Trash.Entries.Count(e => e.IsDirectory) == 1, "one copy of the deleted world in the trash");
    Check(svc.RunNow().All(x => !x.HasChanges), "second run changes nothing");
}

// =================================================================================================== 6 preview
Console.WriteLine("\n[6] Preview changes nothing");
{
    var (_, d) = NewEnv("preview");
    var dirs = Modrinth(d, "A", "B", "D");
    Write(Path.Combine(dirs[0], "schematics", "a.nbt"), "a", t0);
    Write(Path.Combine(dirs[2], "schematics", "d.nbt"), "d", t0);
    var svc = NewService(d, dirs.Take(2).ToArray(), ["schematics"]);
    svc.RunNow();
    var cfg = svc.Config;
    cfg.SelectedInstances.Add(PathUtil.Key(dirs[2]));
    var preview = svc.Preview(cfg);
    var copies = preview.Sum(p => p.Copies);
    Check(copies == 3, $"preview counts 3 copies (got {copies})");
    Check(!File.Exists(Path.Combine(dirs[2], "schematics", "a.nbt")) && !File.Exists(Path.Combine(dirs[0], "schematics", "d.nbt")), "preview wrote nothing");
    svc.ApplyConfig(cfg);
    svc.RunNow();
    Check(File.Exists(Path.Combine(dirs[2], "schematics", "a.nbt")) && File.Exists(Path.Combine(dirs[1], "schematics", "d.nbt")), "after applying, the new instance joins (union)");
}

// =================================================================================================== 7 shared folder (junction)
Console.WriteLine("\n[7] Two instances sharing one folder (junction)");
{
    var (_, d) = NewEnv("junction");
    var dirs = Modrinth(d, "A", "B", "J");
    Write(Path.Combine(dirs[0], "schematics", "x.nbt"), "x", t0);
    var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(dirs[2], "schematics")}\" \"{Path.Combine(dirs[0], "schematics")}\"")
    { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
    mk.WaitForExit();
    if (mk.ExitCode == 0)
    {
        var svc = NewService(d, dirs, ["schematics"]);
        var res = svc.RunNow();
        Check(res.Sum(r => r.Copies) == 1 && res.Sum(r => r.Failed) == 0, "shared folder counted once, no errors");
        Check(File.Exists(Path.Combine(dirs[1], "schematics", "x.nbt")), "normal instance still gets the file");
        Directory.Delete(Path.Combine(dirs[2], "schematics")); // removes only the junction
    }
    else Console.WriteLine("         (mklink not available, skipped)");
}

// Everything below the folder (content + modification time), to compare "before" and "after".
Dictionary<string, string> Snapshot(string dir)
{
    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (!Directory.Exists(dir)) return map;
    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        map[Path.GetRelativePath(dir, f)] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))[..12] + "@" + File.GetLastWriteTimeUtc(f).Ticks;
    foreach (var d2 in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
        map[Path.GetRelativePath(dir, d2) + "\\"] = "dir";
    return map;
}
bool SameSnapshot(Dictionary<string, string> a, Dictionary<string, string> b, string label)
{
    var diff = a.Keys.Union(b.Keys).Where(k => a.GetValueOrDefault(k) != b.GetValueOrDefault(k)).ToList();
    foreach (var k in diff.Take(8)) Console.WriteLine($"         {label}: {k}  before={a.GetValueOrDefault(k) ?? "-"}  after={b.GetValueOrDefault(k) ?? "-"}");
    return diff.Count == 0;
}

// =================================================================================================== 9 journal + undo (folders)
Console.WriteLine("\n[9] Journal and undo (folders)");
{
    var (_, d) = NewEnv("undo");
    var dirs = Modrinth(d, "A", "B", "C");
    string S(int i, string rel) => Path.Combine(dirs[i], "schematics", rel);
    Write(S(0, "a.nbt"), "A-a", t0.AddMinutes(10));
    Write(S(0, @"sub\x.nbt"), "x1", t0);
    Write(S(0, "keep.nbt"), "keep", t0);
    Write(S(1, "a.nbt"), "B-a", t0);
    Write(S(1, "keep.nbt"), "keep", t0.AddMinutes(5));
    Write(Path.Combine(dirs[2], "options.txt"), "version:1\n", t0); // C has no schematics folder at all
    var before = Enumerable.Range(0, 3).Select(i => Snapshot(dirs[i])).ToList();
    var keepCreated = File.GetCreationTimeUtc(S(0, "keep.nbt"));
    var svc = NewService(d, dirs, ["schematics"]);

    Thread.Sleep(30);
    svc.RunNow();
    var run1 = svc.Journal.Runs.Single();
    Console.WriteLine($"         run 1: {run1.Copies} copied, {run1.Replaced} replaced, {run1.Touched} touched, status {run1.Status}, trigger {run1.Trigger}");
    Check(run1.Copies == 4 && run1.Replaced == 1 && run1.Touched == 1 && run1.Status == "done", "run 1 recorded: 4 copies, 1 replaced, 1 time stamp aligned");
    Check(File.GetLastWriteTimeUtc(S(0, "keep.nbt")) == t0.AddMinutes(5) && File.GetCreationTimeUtc(S(0, "keep.nbt")) == keepCreated,
        "same content is not copied again, only the time stamp is aligned");
    Check(svc.Journal.ReadOps(run1).Count == run1.Ops && run1.PerInstance.ContainsKey("C") && run1.Biggest.Count > 0, "ops file, per-instance numbers and biggest files are there");

    Write(S(0, @"sub\x.nbt"), "x2 (newer)", t0.AddMinutes(20)); // the user changes x in A
    File.Delete(S(0, "keep.nbt"));                              // and deletes keep in A
    Thread.Sleep(30);
    svc.RunNow();
    var run2 = svc.Journal.Runs.First();
    Check(run2 != run1 && run2.Updates == 2 && run2.Deleted == 2 && run2.BackupBytes > 0, "run 2: 2 updates (old versions kept), 2 deletions");
    Check(svc.Trash.Entries.Count(e => e.RelPath.EndsWith("keep.nbt")) == 1, "a deleted file is only once in the trash");
    Write(S(2, @"sub\x.nbt"), "edited by the user after the sync", t0.AddMinutes(30));

    var res = svc.Undo(svc.Journal.Runs);
    Console.WriteLine("         " + res.Summary());
    var after = Enumerable.Range(0, 3).Select(i => Snapshot(dirs[i])).ToList();
    // A keeps the user's own changes (x2, keep deleted); B and C are exactly as before
    Check(ReadOrNull(S(0, @"sub\x.nbt")) == "x2 (newer)" && !File.Exists(S(0, "keep.nbt")) && ReadOrNull(S(0, "a.nbt")) == "A-a",
        "A: the user's own changes stay");
    Check(SameSnapshot(before[1], after[1], "B"), "B is exactly as before (replaced and deleted files back, copies gone)");
    Check(SameSnapshot(before[2], after[2], "C"), "C is exactly as before (even the created folders are gone)");
    Check(res.KeptChanged == 1 && svc.Trash.Entries.Any(e => e.Reason == "undo" && File.ReadAllText(e.TrashPath) == "edited by the user after the sync"),
        "a copy the user changed afterwards is not deleted but kept in the trash");
    Check(svc.Journal.Runs.All(r => r.Status == "undone"), "both runs marked as undone");
    Check(svc.Config.Paused, "the sync is paused after undoing");
    Check(!Directory.Exists(Path.Combine(AppPaths.JournalDir, run2.Id, "store")), "kept old versions went back (store folder removed)");

    // Resuming with the same setup copies again, but never deletes anything that came back.
    svc.SetPaused(false);
    var trashBefore = svc.Trash.Entries.Count(e => e.Reason == "deleted");
    svc.RunNow();
    Check(ReadOrNull(S(1, "keep.nbt")) == "keep" && ReadOrNull(S(1, "a.nbt")) != null && svc.Trash.Entries.Count(e => e.Reason == "deleted") == trashBefore,
        "after resuming nothing that came back is deleted");
}

// =================================================================================================== 10 pause stops a running sync
Console.WriteLine("\n[10] Pause stops a running sync at once");
{
    var (_, d) = NewEnv("stop");
    var dirs = Modrinth(d, "A", "B");
    var payload = new string('p', 16 * 1024);
    for (int i = 0; i < 2500; i++) Write(Path.Combine(dirs[0], "resourcepacks", $"pack{i:0000}.zip"), payload + i, t0);
    var svc = NewService(d, dirs, ["resourcepacks"]);
    var task = Task.Run(() => svc.RunNow());
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed < TimeSpan.FromSeconds(20) && (svc.Progress?.Done ?? 0) < 50) Thread.Sleep(5);
    var live = svc.Progress;
    Check(live != null && live.Total == 2500 && live.BytesTotal > 0 && live.Current != null, $"live progress: {live?.Done}/{live?.Total} files, current file known");
    svc.SetPaused(true);
    var stopWatch = Stopwatch.StartNew();
    task.Wait();
    var copied = Directory.GetFiles(Path.Combine(dirs[1], "resourcepacks")).Length;
    Console.WriteLine($"         stopped after {copied} files in {stopWatch.ElapsedMilliseconds} ms");
    Check(copied < 2500 && stopWatch.ElapsedMilliseconds < 3000, "the run stops right away, not after all 2500 files");
    Check(svc.Journal.Runs.First().Status == "stopped", "the run is marked as stopped");
    Check(!Directory.EnumerateFiles(Path.Combine(dirs[1], "resourcepacks"), "*.isync-tmp").Any(), "no half-copied temp file left");
    svc.SetPaused(false);
    svc.RunNow();
    Check(Directory.GetFiles(Path.Combine(dirs[1], "resourcepacks")).Length == 2500 && svc.Trash.Entries.Count == 0, "resuming copies the rest, nothing twice, nothing in the trash");
    Check(svc.RunNow().All(x => !x.HasChanges), "then everything is the same");
}

// =================================================================================================== 11 free space
Console.WriteLine("\n[11] Not enough free space");
{
    var (_, d) = NewEnv("space");
    var dirs = Modrinth(d, "A", "B");
    Write(Path.Combine(dirs[0], "shaderpacks", "big.zip"), new string('s', 4000), t0);
    var svc = NewService(d, dirs, ["shaderpacks"]);
    var logs = new List<LogEntry>();
    svc.Logged += logs.Add;
    svc.FreeSpaceOverride = _ => SyncContext.SpaceReserve + 1000; // 1000 bytes above the reserve, the file has 4000
    var preview = svc.Preview(svc.Config);
    Check(preview.Any(r => r.NoSpace != null) && preview.Sum(r => r.BytesByDrive.Values.Sum()) == 4000, "the preview shows the space problem and the bytes per drive");
    var r1 = svc.RunNow();
    Check(!File.Exists(Path.Combine(dirs[1], "shaderpacks", "big.zip")) && r1.Any(r => r.NoSpace != null), "nothing is copied when the drive would get too full");
    Check(svc.SpaceProblems.Count == 1 && logs.Count(e => e.Level == LogLevel.Error) == 1, "one clear error message and a banner text");
    svc.FreeSpaceOverride = null;
    svc.RunNow();
    Check(File.Exists(Path.Combine(dirs[1], "shaderpacks", "big.zip")) && svc.SpaceProblems.Count == 0, "with enough space it is copied and the message goes away");
}

// =================================================================================================== 12 pick single worlds
Console.WriteLine("\n[12] Picking single worlds");
{
    var (_, d) = NewEnv("pickworlds");
    var dirs = Modrinth(d, "A", "B");
    string W(int i, string world, string rel) => Path.Combine(dirs[i], "saves", world, rel);
    foreach (var w in new[] { "Survival", "Creative", "Test World" })
    {
        Write(W(0, w, "level.dat"), "lvl " + w, t0);
        Write(W(0, w, @"region\r.0.0.mca"), "region " + w, t0);
    }
    var worldList = ItemSync.ListWorlds(LauncherScanner.Scan(d).Where(i => dirs.Select(PathUtil.Key).Contains(i.Id)));
    Check(worldList.Count == 3 && worldList.All(w => w.Size > 0 && w.Instances.Count == 1), "the world picker lists all 3 worlds with size and instances");
    var svc = NewService(d, dirs, ["worlds"], c => c.Worlds = ["survival"]);
    svc.RunNow();
    Check(Directory.Exists(W(1, "Survival", "")) && !Directory.Exists(W(1, "Creative", "")) && !Directory.Exists(W(1, "Test World", "")), "only the ticked world is copied");
    var cfg = svc.Config; cfg.Worlds = ["survival", "creative"]; svc.ApplyConfig(cfg);
    svc.RunNow();
    Check(Directory.Exists(W(1, "Creative", "")), "ticking a second world copies it too");
    cfg = svc.Config; cfg.Worlds = ["creative"]; svc.ApplyConfig(cfg);
    Directory.Delete(W(0, "Survival", ""), true);
    svc.RunNow();
    Check(Directory.Exists(W(1, "Survival", "")), "an unticked world is never deleted elsewhere");
    Write(W(0, "Test World", "session.lock"), "☃", t0);
    using (var lockStream = new FileStream(W(0, "Test World", "session.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
    {
        lockStream.Lock(0, long.MaxValue);
        Write(W(0, "Creative", @"region\r.1.0.mca"), "more", t0.AddMinutes(3));
        svc.RunNow();
        Check(File.Exists(W(1, "Creative", @"region\r.1.0.mca")), "an open world that is not ticked does not block the others");
        lockStream.Unlock(0, long.MaxValue);
    }
    cfg = svc.Config; cfg.SyncAllWorlds = true; svc.ApplyConfig(cfg);
    svc.RunNow();
    Check(Directory.Exists(W(1, "Test World", "")), "\"all worlds\" takes every world");
}

// =================================================================================================== 13 undo of server list, options and worlds
Console.WriteLine("\n[13] Undo of server list, settings and worlds");
{
    var (_, d) = NewEnv("undo2");
    var dirs = Modrinth(d, "A", "B");
    NbtCompound Srv(string name, string ip) { var c = new NbtCompound(); c["ip"] = NbtValue.Str(ip); c["name"] = NbtValue.Str(name); return c; }
    void Servers(int i, DateTime mtime, params NbtCompound[] s)
    {
        var l = new NbtList(NbtType.Compound); l.Items.AddRange(s);
        var r = new NbtCompound(); r["servers"] = l;
        File.WriteAllBytes(Path.Combine(dirs[i], "servers.dat"), NbtIO.Write(r));
        File.SetLastWriteTimeUtc(Path.Combine(dirs[i], "servers.dat"), mtime);
    }
    Servers(0, t0.AddMinutes(5), Srv("OPSUCHT", "opsucht.net"));
    Servers(1, t0, Srv("Hypixel", "mc.hypixel.net"));
    Write(Path.Combine(dirs[0], "options.txt"), "version:1\nfov:0.7\n", t0.AddMinutes(5));
    Write(Path.Combine(dirs[1], "options.txt"), "version:1\nfov:0.1\n", t0);
    Write(Path.Combine(dirs[0], "saves", "W", "level.dat"), "lvl A", t0.AddMinutes(5));
    Write(Path.Combine(dirs[1], "saves", "W", "level.dat"), "lvl B", t0);
    Write(Path.Combine(dirs[0], "saves", "Only A", "level.dat"), "lvl", t0);
    var before = Enumerable.Range(0, 2).Select(i => Snapshot(dirs[i])).ToList();
    var svc = NewService(d, dirs, ["servers", "options", "worlds"], c => c.SyncAllWorlds = true);
    svc.RunNow();
    Check(File.ReadAllText(Path.Combine(dirs[1], "options.txt")).Contains("fov:0.7") && Directory.Exists(Path.Combine(dirs[1], "saves", "Only A")),
        "synced: settings, server lists, worlds");
    var run = svc.Journal.Runs.Single();
    Check(run.Written == 3 && run.Copies == 1 && run.Replaced == 1, "recorded: 3 written files, 1 world copied, 1 world replaced");
    svc.Undo([run]);
    var after = Enumerable.Range(0, 2).Select(i => Snapshot(dirs[i])).ToList();
    Check(SameSnapshot(before[0], after[0], "A") && SameSnapshot(before[1], after[1], "B"), "servers.dat, options.txt and worlds are exactly as before");
}

// =================================================================================================== 14 one version per pack
Console.WriteLine("\n[14] Only one version of a pack per instance");
{
    string? Fam(string n) => PackVersions.Of(n)?.Name;
    bool SameFam(string a, string b) => Fam(a) != null && Fam(a) == Fam(b);
    Check(SameFam("LIGHT-Shaders-1.9.1.zip", "LIGHT-Shaders-1.9.2.zip") && Fam("LIGHT-Shaders-1.9.2.zip") == "light shaders", "LIGHT-Shaders 1.9.1 and 1.9.2 are one pack");
    Check(SameFam("ComplementaryReimagined_r5.5.1.zip", "ComplementaryReimagined_r5.6.zip"), "Complementary r5.5.1 / r5.6");
    Check(SameFam("BSL_v10.0.zip", "BSL_v8.2.09.zip"), "BSL v10.0 / v8.2.09");
    Check(SameFam("Bliss_v2.1.2_(Chocapic13_Shaders_edit).zip", "Bliss_v2.1.1_(Chocapic13_Shaders_edit).zip"), "Bliss with a name after the version");
    Check(SameFam("§6Alya Pack 1.0.1.zip", "Alya Pack 1.0.2.zip.disabled"), "colour codes and .disabled are ignored");
    Check(SameFam("MakeUp-UltraFast-9.1c.zip", "MakeUp-UltraFast-9.2b.zip"), "letter after the version");
    Check(!SameFam("TrueLightFX v5.2.zip", "TrueLightFX Lite v5.6.4.zip"), "TrueLightFX and TrueLightFX Lite stay two packs");
    Check(!SameFam("Faithful 32x - 1.21.5.zip", "Faithful 64x - 1.21.5.zip"), "32x and 64x stay two packs");
    Check(Fam("Anime Waifu Pack.zip") == null && Fam("Big Pack 0001.zip") == null && Fam("pack0001.zip") == null && Fam("1.21.zip") == null,
        "names without a version number are always their own pack");
    Check(PackVersions.Compare([1, 9, 10], [1, 9, 2]) > 0 && PackVersions.Compare([2, 0], [2]) == 0, "1.9.10 is newer than 1.9.2");

    var (_, d) = NewEnv("oneversion");
    var dirs = Modrinth(d, "A", "B", "C", "D");
    string P(int i, string rel) => Path.Combine(dirs[i], "shaderpacks", rel);
    Write(P(0, "LIGHT-Shaders-1.9.1.zip"), "light 1.9.1", t0);
    Write(P(1, "LIGHT-Shaders-1.9.0.zip"), "light 1.9.0", t0.AddMinutes(9)); // newest file time, but the oldest version
    Write(P(2, "LIGHT-Shaders-1.9.2.zip"), "light 1.9.2", t0);
    Write(P(2, "Other-Pack 2.0.zip"), "other", t0);
    Write(P(2, @"Folder Pack 1.2\shaders\a.fsh"), "folder pack", t0);
    Directory.CreateDirectory(Path.Combine(dirs[3], "shaderpacks"));
    var svc = NewService(d, dirs, ["shaderpacks"]);
    var preview = svc.Preview(svc.Config);
    Check(preview.Sum(r => r.OtherVersion) == 8 && preview.SelectMany(r => r.Lines).Any(l => l.Contains("LIGHT-Shaders-1.9.0.zip") && l.Contains("LIGHT-Shaders-1.9.1.zip")),
        $"preview: {preview.Sum(r => r.OtherVersion)} × other version left out, with a line that names both versions");
    svc.RunNow();
    string Light(int i) => string.Join(" ", Directory.GetFiles(Path.Combine(dirs[i], "shaderpacks"), "LIGHT*").Select(Path.GetFileName).Order());
    Console.WriteLine($"         A: {Light(0)} | B: {Light(1)} | C: {Light(2)} | D: {Light(3)}");
    Check(Light(0) == "LIGHT-Shaders-1.9.1.zip" && Light(1) == "LIGHT-Shaders-1.9.0.zip" && Light(2) == "LIGHT-Shaders-1.9.2.zip",
        "every instance keeps its own version, no second one is added");
    Check(Light(3) == "LIGHT-Shaders-1.9.2.zip", "an instance without the pack gets only the newest version (1.9.2, not the newer file 1.9.0)");
    Check(Enumerable.Range(0, 4).All(i => File.Exists(P(i, "Other-Pack 2.0.zip")) && File.Exists(P(i, @"Folder Pack 1.2\shaders\a.fsh"))),
        "other packs (and pack folders) are copied as usual");
    Check(svc.RunNow().All(x => !x.HasChanges) && svc.Trash.Entries.Count == 0, "next run: nothing to do, nothing deleted");

    // A updates its pack: 1.9.1 goes, 1.9.3 comes. The others get the update instead of a second version.
    File.Delete(P(0, "LIGHT-Shaders-1.9.1.zip"));
    Write(P(0, "LIGHT-Shaders-1.9.3.zip"), "light 1.9.3", t0.AddMinutes(20));
    svc.RunNow();
    Check(Enumerable.Range(0, 4).All(i => Light(i) == "LIGHT-Shaders-1.9.3.zip"),
        "an update in one instance replaces the older versions in the others (no second version is added)");
    Check(svc.Trash.Entries.Count == 3 && svc.Trash.Entries.All(e => e.Reason == "updated"), "the 3 old versions are in the trash");
    Check(svc.RunNow().All(x => !x.HasChanges), "the next run does nothing");

    // C removes its pack: it goes from the others too (normal deletion)
    File.Delete(P(2, "LIGHT-Shaders-1.9.3.zip"));
    svc.RunNow();
    Console.WriteLine($"         after C removed 1.9.3 → A: {Light(0)} | B: {Light(1)} | C: {Light(2)} | D: {Light(3)}");
    Check(Enumerable.Range(0, 4).All(i => Light(i) == ""), "a pack taken out of one instance goes from all of them");
    Check(svc.RunNow().All(x => !x.HasChanges), "then everything is stable");
}

// =================================================================================================== 15 big syncs wait for an OK
Console.WriteLine("\n[15] Big background syncs wait for an OK");
{
    var (_, d) = NewEnv("bigsync");
    var dirs = Modrinth(d, "A", "B", "C");
    var big = new string('x', 700 * 1024);
    for (int i = 0; i < 3; i++) Write(Path.Combine(dirs[0], "resourcepacks", $"Huge {i}.zip"), big, t0);
    Write(Path.Combine(dirs[0], "schematics", "small.litematic"), "small", t0);
    var svc = NewService(d, dirs, ["schematics", "resourcepacks"], c => c.ConfirmAboveMb = 1);
    var summaries = new List<RunSummary>();
    svc.RunFinished += summaries.Add;
    svc.RunNow(null, "change");
    Check(File.Exists(Path.Combine(dirs[1], "schematics", "small.litematic")), "a small item is synced in the background as usual");
    Check(!Directory.Exists(Path.Combine(dirs[1], "resourcepacks")) && !Directory.Exists(Path.Combine(dirs[2], "resourcepacks")), "the big item is not copied without an OK");
    var wait = svc.BigWaiting;
    Check(wait != null && wait.Files == 6 && wait.Bytes == 6L * big.Length && wait.Items.Count == 1, $"it waits: {wait?.Files} files, {PathUtil.FormatBytes(wait?.Bytes ?? 0)}");
    Check(svc.RecentLog.Count(e => e.Text.Contains(PathUtil.FormatBytes(wait?.Bytes ?? 0))) == 1, "one log line about it");
    svc.RunNow(null, "periodic");
    Check(svc.BigWaiting != null && !Directory.Exists(Path.Combine(dirs[1], "resourcepacks")), "still waiting after the next background run");
    Check(svc.RecentLog.Count(e => e.Text.Contains(PathUtil.FormatBytes(wait?.Bytes ?? 0))) == 1, "and the message is not repeated");
    Check(svc.Preview(svc.Config).Sum(r => r.Copies) == 6, "the preview shows what waits");
    svc.ApproveBig();
    Check(svc.BigWaiting == null, "OK given: nothing waits any more");
    svc.RunNow(null, "bigOk");
    Check(Enumerable.Range(1, 2).All(i => Directory.GetFiles(Path.Combine(dirs[i], "resourcepacks")).Length == 3), "after the OK all packs are copied");
    Check(svc.Journal.Runs.Any(r => r.Trigger == "bigOk" && r.Copies == 6), "the run shows up as \"big sync confirmed\"");
    Check(summaries.Count == 3 && summaries[0].Copies == 2 && summaries[2].Copies == 6 && summaries[2].Items.Count == 1, "every run reports what it changed (for notifications)");

    // the button "sync now" and "apply" copy without asking; 0 = never ask
    for (int i = 0; i < 3; i++) Write(Path.Combine(dirs[0], "resourcepacks", $"Huge2 {i}.zip"), big, t0);
    svc.RunNow();
    Check(svc.BigWaiting == null && File.Exists(Path.Combine(dirs[2], "resourcepacks", "Huge2 2.zip")), "\"Sync now\" does not ask");
    var c2 = svc.Config;
    c2.ConfirmAboveMb = 0;
    svc.ApplyConfig(c2);
    for (int i = 0; i < 3; i++) Write(Path.Combine(dirs[0], "resourcepacks", $"Huge3 {i}.zip"), big, t0);
    svc.RunNow(null, "change");
    Check(svc.BigWaiting == null && File.Exists(Path.Combine(dirs[2], "resourcepacks", "Huge3 2.zip")), "with 0 MB it never asks");
}

// =================================================================================================== 16 double pack versions
Console.WriteLine("\n[16] Clean up double pack versions");
{
    var (_, d) = NewEnv("dups");
    var dirs = Modrinth(d, "A", "B", "C");
    string S(int i, string n) => Path.Combine(dirs[i], "shaderpacks", n);
    string R(int i, string n) => Path.Combine(dirs[i], "resourcepacks", n);
    // like before the one-version rule: every instance got every version
    foreach (var i in new[] { 0, 1 })
    {
        Write(S(i, "LIGHT-Shaders-1.9.0.zip"), "light 1.9.0", t0);
        Write(S(i, "LIGHT-Shaders-1.9.1.zip"), "light 1.9.1", t0.AddMinutes(1));
        Write(S(i, "LIGHT-Shaders-1.9.2.zip"), "light 1.9.2", t0.AddMinutes(2));
    }
    Write(S(2, "LIGHT-Shaders-1.9.0.zip"), "light 1.9.0", t0);
    Write(Path.Combine(dirs[1], "config", "iris.properties"), "enableShaders=true\nshaderPack=LIGHT-Shaders-1.9.1.zip\n", t0);
    Write(R(0, "Faithful 32x - 1.21.4.zip"), "f4", t0);
    Write(R(0, "Faithful 32x - 1.21.5.zip"), "f5", t0.AddMinutes(1));
    Write(R(0, "Faithful 64x - 1.21.5.zip"), "f64", t0);
    Write(Path.Combine(dirs[0], "options.txt"), "version:4671\nresourcePacks:[\"vanilla\",\"file/Faithful 32x - 1.21.4.zip\"]\n", t0);
    Directory.CreateDirectory(Path.Combine(dirs[0], "shaderpacks", "Folder Pack 2.0", "shaders"));
    Write(Path.Combine(dirs[0], "shaderpacks", "Folder Pack 2.0", "shaders", "a.fsh"), "folder 2.0", t0);
    Write(Path.Combine(dirs[0], "shaderpacks", "Folder Pack 2.1", "shaders", "a.fsh"), "folder 2.1", t0.AddMinutes(3));

    var svc = NewService(d, dirs, ["shaderpacks", "resourcepacks"]);
    svc.RunNow();
    Check(File.Exists(S(2, "LIGHT-Shaders-1.9.0.zip")) && !File.Exists(S(2, "LIGHT-Shaders-1.9.2.zip")), "C keeps its only version and gets no other one");
    svc.RefreshDuplicates();
    var groups = svc.Duplicates;
    Console.WriteLine("         " + string.Join(" | ", groups.Select(g => $"{g.Instance.Name}/{g.Folder}: " + string.Join(", ", g.Files.Select(f => f.Name + (f.Keep ? "*" : ""))))));
    var a = groups.FirstOrDefault(g => g.Instance.Name == "A" && g.Folder == "shaderpacks" && g.Pack == "light shaders");
    var b = groups.FirstOrDefault(g => g.Instance.Name == "B" && g.Folder == "shaderpacks");
    var af = groups.FirstOrDefault(g => g.Instance.Name == "A" && g.Folder == "resourcepacks");
    var folderPack = groups.FirstOrDefault(g => g.Instance.Name == "A" && g.Pack == "folder pack");
    Check(groups.Count == 4 && groups.All(g => g.Instance.Name != "C"), "found: A (LIGHT, Faithful 32x, folder pack) and B (LIGHT), not C");
    Check(a != null && a.Files.Count(f => f.Keep) == 1 && a.Files.Single(f => f.Keep).Name == "LIGHT-Shaders-1.9.2.zip", "nothing active: the newest version stays");
    Check(b != null && b.Files.Single(f => f.Keep).Name == "LIGHT-Shaders-1.9.1.zip" && b.Files.Single(f => f.Keep).Active, "the shader set in iris.properties stays");
    Check(af != null && af.Files.Count == 2 && af.Files.Single(f => f.Keep).Name == "Faithful 32x - 1.21.4.zip", "the resource pack switched on in options.txt stays, 64x is no version of it");
    Check(folderPack != null && folderPack.Files.Single(f => f.Keep).Name == "Folder Pack 2.1" && folderPack.Files.All(f => f.IsDirectory), "pack folders are found too");

    var res = svc.RemoveDuplicates(groups.SelectMany(g => g.Files).Where(f => !f.Keep));
    Check(res.Done == 6 && res.Errors.Count == 0, $"6 old versions moved to the trash ({PathUtil.FormatBytes(res.Bytes)})");
    string Light(int i) => string.Join(" ", Directory.GetFiles(Path.Combine(dirs[i], "shaderpacks"), "LIGHT*").Select(Path.GetFileName).Order());
    Check(Light(0) == "LIGHT-Shaders-1.9.2.zip" && Light(1) == "LIGHT-Shaders-1.9.1.zip" && Light(2) == "LIGHT-Shaders-1.9.0.zip", "each instance keeps one version");
    Check(svc.Trash.Entries.Count(e => e.Reason == "oldVersion") == 6 && svc.Duplicates.Count == 0, "they are in the trash, the list is empty");
    Check(svc.Journal.Runs.Any(r => r.Trigger == "cleanup" && r.Deleted == 6 && r.CanUndo), "the clean-up is in the history and can be undone");
    var after = svc.RunNow();
    Check(after.All(r => !r.HasChanges), "next sync: the removed versions are not deleted elsewhere and do not come back");
    Check(after.Sum(r => r.Failed) == 0, $"… and no errors for versions no instance has any more ({after.Sum(r => r.Failed)} failed)");
    var stPacks = SyncState.Load(AppPaths.StateFile).Items[SyncItemDef.ShaderPacks.StateKey(SyncItemDef.ShaderPacks.Paths[0])];

    Check(Light(2) == "LIGHT-Shaders-1.9.0.zip" && File.Exists(Path.Combine(dirs[0], "shaderpacks", "Folder Pack 2.1", "shaders", "a.fsh")), "C still has 1.9.0, the folder pack stays");

    // undo the clean-up: the old versions come back, nothing else changes
    var undo = svc.Undo(svc.Journal.Runs.Where(r => r.Trigger == "cleanup"));
    Check(undo.Restored == 6 && File.Exists(S(0, "LIGHT-Shaders-1.9.0.zip")) && Directory.Exists(Path.Combine(dirs[0], "shaderpacks", "Folder Pack 2.0")), "undo brings the old versions back");
    svc.SetPaused(false);
    var again = svc.RunNow();
    Check(again.All(r => r.Copies == 0 && r.Deletes == 0) && Light(2) == "LIGHT-Shaders-1.9.0.zip", "and the sync does not spread them");
    svc.RefreshDuplicates();
    var keepGroup = svc.Duplicates.First(g => g.Instance.Name == "B");
    svc.KeepDuplicates(keepGroup);
    Check(svc.Duplicates.All(g => g.Key != keepGroup.Key) && svc.Config.KeepDuplicates.Contains(keepGroup.Key), "\"keep all\" hides that pack for good");
}
{
    // every instance cleans up the same old version: the sync must not try to bring it back from nowhere
    var (_, d) = NewEnv("cleanup-all");
    var dirs = Modrinth(d, "A", "B", "C");
    string R(int i, string rel) => Path.Combine(dirs[i], "resourcepacks", rel);
    Write(R(0, "Pack_v3.5.1.zip.disabled"), "pack 3.5.1", t0);
    Write(R(0, "Pack_v3.6.zip"), "pack 3.6 new", t0.AddMinutes(5));
    var svc = NewService(d, dirs, ["resourcepacks"], c => c.PacksMatchVersion = false);
    svc.RunNow();
    // the other instances got the new version only; give them the old one too, like an older InstanceSync did
    foreach (var i in new[] { 1, 2 }) { File.Copy(R(0, "Pack_v3.5.1.zip.disabled"), R(i, "Pack_v3.5.1.zip.disabled")); File.SetLastWriteTimeUtc(R(i, "Pack_v3.5.1.zip.disabled"), t0); }
    svc.RunNow();
    svc.RefreshDuplicates();
    var old = svc.Duplicates.SelectMany(g => g.Files).Where(f => !f.Keep).ToList();
    Check(old.Count == 3 && old.All(f => f.Name == "Pack_v3.5.1.zip.disabled"), $"the old version is found in all three ({old.Count})");
    svc.RemoveDuplicates(old);
    var runs = svc.RunNow();
    Check(runs.Sum(r => r.Failed) == 0 && runs.All(r => !r.HasChanges), $"next sync: no errors, nothing copied ({runs.Sum(r => r.Failed)} failed)");
    var st = SyncState.Load(AppPaths.StateFile).Items[SyncItemDef.ResourcePacks.StateKey(SyncItemDef.ResourcePacks.Paths[0])];
    Check(!st.Base.TryGetValue("pack_v3.5.1.zip.disabled", out var gone) || gone == null, "a version no instance has any more counts as removed (and is forgotten)");
    Check(svc.RunNow().All(r => !r.HasChanges && r.Failed == 0) && dirs.All(x => File.Exists(Path.Combine(x, "resourcepacks", "Pack_v3.6.zip"))),
        "and it stays quiet, the new version stays everywhere");
    // put it back by hand in one instance: it is a new pack again and is synced as usual
    File.Copy(svc.Trash.Entries.First(e => e.RelPath.Contains("3.5.1")).TrashPath, R(1, "Pack_v3.5.1.zip.disabled"));
    svc.RunNow();
    Check(File.Exists(R(1, "Pack_v3.5.1.zip.disabled")), "put back by hand: it stays in that instance");
}

// =================================================================================================== 17 notifications
Console.WriteLine("\n[17] Windows notifications");
{
    var (_, d) = NewEnv("notify");
    var dirs = Modrinth(d, "A", "B");
    var svc = NewService(d, dirs, ["schematics"]);
    var shown = new List<(string Title, string Text, bool Warn)>();
    var active = false;
    var n = new Notifier(() => svc.Config, (t, x, w) => shown.Add((t, x, w)), () => active);
    Check(!n.Add(new RunSummary("change", 0, 0, 0, 0, 0, [], false)), "a run without changes brings no message");
    n.Add(new RunSummary("change", 2, 0, 0, 0, 2048, ["Schematics"], false));
    n.Add(new RunSummary("change", 1, 1, 1, 0, 1024, ["Schematics", "Resource packs"], false));
    n.Flush();
    Console.WriteLine("         " + string.Join(" / ", shown.Select(s => s.Title + ": " + s.Text.Replace("\n", " | "))));
    Check(shown.Count == 1 && shown[0].Text.Contains("3 ") && shown[0].Text.Contains("Schematics, Resource packs") && !shown[0].Warn, "runs close together become one message");
    active = true;
    n.Add(new RunSummary("manual", 1, 0, 0, 0, 10, ["Schematics"], false));
    n.Flush();
    Check(shown.Count == 1, "no message while the window is open in front");
    n.Add(new RunSummary("change", 0, 0, 0, 2, 0, [], false));
    n.Flush();
    Check(shown.Count == 2 && shown[1].Warn, "errors always get a message");
    var c = svc.Config;
    c.Notify = false;
    svc.ApplyConfig(c);
    active = false;
    n.Add(new RunSummary("change", 5, 0, 0, 1, 10, ["Schematics"], false));
    n.Flush();
    Check(shown.Count == 2, "switched off: no messages at all");
}

// =================================================================================================== 18 server list: NoRisk advert, messages
Console.WriteLine("\n[18] Server list: NoRisk advert and clear messages");
{
    var (_, d) = NewEnv("noriskads");
    var dirs = Modrinth(d, "A", "B").ToList();
    var nr = Path.Combine(d.AppData, "norisk", "NoRiskClientV3", "data", "profiles", "mc pack");
    Directory.CreateDirectory(nr);
    dirs.Add(nr);
    string P(int i) => Path.Combine(dirs[i], "servers.dat");
    NbtCompound Srv(string name, string ip)
    {
        var c = new NbtCompound();
        c["ip"] = NbtValue.Str(ip);
        c["name"] = NbtValue.Str(name);
        return c;
    }
    void Put(int i, DateTime mtime, params NbtCompound[] servers)
    {
        var list = new NbtList(NbtType.Compound);
        list.Items.AddRange(servers);
        var root = new NbtCompound();
        root["servers"] = list;
        File.WriteAllBytes(P(i), NbtIO.Write(root));
        File.SetLastWriteTimeUtc(P(i), mtime);
    }
    string Ips(int i) => NbtIO.Read(File.ReadAllBytes(P(i)), out _)["servers"] is NbtList l
        ? string.Join("|", l.Items.OfType<NbtCompound>().Select(c => c.GetString("ip"))) : "";
    var ad = Srv("§f§lNoRisk§b§l.Host", "advert.norisk.space");
    Put(2, t0.AddMinutes(5), ad, Srv("Minecraft Server", "mc.hypixel.net"), Srv("Frost", "play.frostsmp.net"));
    Put(0, t0, ad, Srv("Minecraft Server", "mc.hypixel.net"));   // got the advert from an older sync
    Put(1, t0, Srv("Minecraft Server", "mc.hypixel.net"));
    var svc = NewService(d, dirs.ToArray(), ["servers"]);
    Check(svc.Instances.Single(i => i.GameDir == PathUtil.Normalize(nr)).Launcher.StartsWith("NoRisk"), "the NoRisk instance is found");
    svc.RunNow();
    Console.WriteLine($"         A: {Ips(0)}   B: {Ips(1)}   mc pack: {Ips(2)}");
    Check(Ips(0) == "mc.hypixel.net|play.frostsmp.net" && Ips(1) == Ips(0), "the NoRisk advert does not reach other instances and is taken out of A");
    Check(Ips(2) == "advert.norisk.space|mc.hypixel.net|play.frostsmp.net", "NoRisk keeps its advert at the top");
    Check(svc.RunNow().All(r => !r.HasChanges), "then nothing changes any more");

    // a server moved to the top in A: NoRisk gets the new order, its advert stays first
    Put(0, t0.AddMinutes(20), Srv("Frost", "play.frostsmp.net"), Srv("Minecraft Server", "mc.hypixel.net"));
    var moved = svc.RunNow();
    Check(Ips(2) == "advert.norisk.space|play.frostsmp.net|mc.hypixel.net" && Ips(1) == "play.frostsmp.net|mc.hypixel.net", "order change: advert still first in NoRisk only");
    var movedLine = svc.RecentLog.Last(e => e.Text.StartsWith(ItemSync.ItemName(SyncItemDef.Servers))).Text;
    Console.WriteLine("         " + movedLine);
    Check(movedLine.Contains(Loc.T("servers.order")) && movedLine.Contains(Loc.T("servers.summary", "", 2).Trim(' ', '–').Trim()), "the log says: order changed, in 2 instances");

    // NoRisk puts its advert back to the top after the user moved it: nothing spreads
    Put(2, t0.AddMinutes(30), Srv("Frost", "play.frostsmp.net"), ad, Srv("Minecraft Server", "mc.hypixel.net"));
    svc.RunNow();
    Put(2, t0.AddMinutes(31), ad, Srv("Frost", "play.frostsmp.net"), Srv("Minecraft Server", "mc.hypixel.net"));
    Check(svc.RunNow().All(r => !r.HasChanges) && Ips(0) == "play.frostsmp.net|mc.hypixel.net", "moving the advert around in NoRisk changes nothing elsewhere");

    // one server removed in NoRisk: "1 removed", not "2 deleted"
    Put(2, t0.AddMinutes(40), ad, Srv("Frost", "play.frostsmp.net"));
    var rm = svc.RunNow().Single(r => r.Item.Id == "servers");
    var rmLine = svc.RecentLog.Last(e => e.Text.StartsWith(ItemSync.ItemName(SyncItemDef.Servers))).Text;
    Console.WriteLine("         " + rmLine);
    Check(rm.Deletes == 1 && rm.Copies == 0 && rmLine.Contains("mc.hypixel.net") && Ips(0) == "play.frostsmp.net" && Ips(1) == "play.frostsmp.net",
        "one server removed: counted once, named in the log");
    Put(0, t0.AddMinutes(50), Srv("Frost", "play.frostsmp.net"), Srv("Freunde", "play.example.org"));
    var addLine = "";
    svc.RunNow();
    addLine = svc.RecentLog.Last(e => e.Text.StartsWith(ItemSync.ItemName(SyncItemDef.Servers))).Text;
    Console.WriteLine("         " + addLine);
    Check(addLine.Contains("Freunde (play.example.org)") && Ips(2) == "advert.norisk.space|play.frostsmp.net|play.example.org", "a new server is named with its name and address");

    // the same old list in 2 instances is kept once, and undo still brings back both
    var (_, d2) = NewEnv("serverkeep");
    var dirs2 = Modrinth(d2, "A", "B", "C");
    string P2(int i) => Path.Combine(dirs2[i], "servers.dat");
    void Put2(int i, DateTime mtime, params NbtCompound[] servers)
    {
        var list = new NbtList(NbtType.Compound);
        list.Items.AddRange(servers);
        var root = new NbtCompound();
        root["servers"] = list;
        File.WriteAllBytes(P2(i), NbtIO.Write(root));
        File.SetLastWriteTimeUtc(P2(i), mtime);
    }
    foreach (var i in new[] { 0, 1, 2 }) Put2(i, t0, Srv("Frost", "play.frostsmp.net"), Srv("Freunde", "play.example.org"));
    var svc2 = NewService(d2, dirs2, ["servers"]);
    svc2.RunNow();
    Put2(0, t0.AddMinutes(10), Srv("Frost", "play.frostsmp.net"));
    var old = Enumerable.Range(0, 3).Select(i => File.ReadAllBytes(P2(i))).ToArray();
    svc2.RunNow();
    var run = svc2.Journal.Runs.First();
    var writes = svc2.Journal.ReadOps(run).Where(o => o.Type == JournalOpType.FileWrite).ToList();
    var kept = Directory.GetFiles(Path.Combine(Journal.DirOf(run), "store")).Length;
    Console.WriteLine($"         {writes.Count} lists written, {kept} old version kept");
    Check(writes.Count == 2 && kept == 1 && writes[0].Backup == writes[1].Backup, "the same old list of 2 instances is kept only once");
    var undo = svc2.Undo([run]);
    Check(undo.Failed == 0 && undo.Missing == 0 && undo.Restored == 2 &&
          Enumerable.Range(0, 3).All(i => File.ReadAllBytes(P2(i)).AsSpan().SequenceEqual(old[i])),
        $"undo brings back both lists from that one copy ({undo.Summary()})");
}

// =================================================================================================== 19 same content, new time stamp
Console.WriteLine("\n[19] A new time stamp on the same packs does not ask about a big copy");
{
    var (_, d) = NewEnv("touchbig");
    var dirs = Modrinth(d, "A", "B", "C");
    var big = new string('y', 900 * 1024);
    foreach (var i in new[] { 0, 1, 2 })
        for (int k = 0; k < 3; k++) Write(Path.Combine(dirs[i], "resourcepacks", $"Same {k}.zip"), big, t0);
    var svc = NewService(d, dirs, ["resourcepacks"], c => c.ConfirmAboveMb = 1);
    svc.RunNow(null, "change");
    for (int k = 0; k < 3; k++) File.SetLastWriteTimeUtc(Path.Combine(dirs[0], "resourcepacks", $"Same {k}.zip"), t0.AddDays(10)); // a launcher rewrote them
    var res = svc.RunNow(null, "change").Single();
    Check(svc.BigWaiting == null && res.Copies == 0 && res.Touched == 6, $"no question, only time stamps aligned ({res.Touched})");
    Check(File.GetLastWriteTimeUtc(Path.Combine(dirs[2], "resourcepacks", "Same 2.zip")) == t0.AddDays(10), "the time stamps match now");
    Write(Path.Combine(dirs[0], "resourcepacks", "Same 0.zip"), new string('z', 900 * 1024), t0.AddDays(11)); // really new content, same size
    Write(Path.Combine(dirs[0], "resourcepacks", "Same 1.zip"), new string('z', 900 * 1024), t0.AddDays(11));
    svc.RunNow(null, "change");
    Check(svc.BigWaiting is { Files: 4 }, $"real new content of the same size still asks ({svc.BigWaiting?.Files} files)");
}

// =================================================================================================== 20 Modrinth App database
Console.WriteLine("\n[20] Modrinth App database: old records, repair, version switch");
{
    var (_, d) = NewEnv("modrinthdb");
    var dirs = Modrinth(d, "A", "B", "C");
    var db = Path.Combine(d.AppData, "ModrinthApp", "app.db");
    using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
    {
        con.Open();
        using var cmd = con.CreateCommand();
        // the tables of the real Modrinth App (only those InstanceSync touches), no real data
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE instances (id TEXT NOT NULL, path TEXT NOT NULL, applied_content_set_id TEXT NULL, name TEXT NOT NULL, PRIMARY KEY (id), UNIQUE (path));
            CREATE TABLE instance_content_sets (id TEXT NOT NULL, instance_id TEXT NOT NULL, game_version TEXT NOT NULL, loader TEXT NOT NULL, PRIMARY KEY (id),
                FOREIGN KEY (instance_id) REFERENCES instances(id) ON DELETE CASCADE);
            CREATE TABLE instance_files (id TEXT NOT NULL, instance_id TEXT NOT NULL, relative_path TEXT NOT NULL, file_name TEXT NOT NULL, enabled INTEGER NOT NULL,
                sha1 TEXT NOT NULL, size INTEGER NOT NULL, missing INTEGER NOT NULL DEFAULT 0, added_at INTEGER NOT NULL, modified_at INTEGER NOT NULL,
                PRIMARY KEY (id), UNIQUE (instance_id, relative_path), FOREIGN KEY (instance_id) REFERENCES instances(id) ON DELETE CASCADE);
            CREATE TABLE instance_content_entries (id TEXT NOT NULL, instance_id TEXT NOT NULL, content_set_id TEXT NOT NULL, file_id TEXT NULL, project_type TEXT NOT NULL,
                project_id TEXT NULL, version_id TEXT NULL, source_kind TEXT NOT NULL, added_at INTEGER NOT NULL, modified_at INTEGER NOT NULL, PRIMARY KEY (id),
                FOREIGN KEY (instance_id) REFERENCES instances(id) ON DELETE CASCADE, FOREIGN KEY (content_set_id) REFERENCES instance_content_sets(id) ON DELETE CASCADE,
                FOREIGN KEY (file_id) REFERENCES instance_files(id) ON DELETE SET NULL);
            CREATE TABLE instance_content_update_checks (content_entry_id TEXT NOT NULL, update_channel TEXT NOT NULL, update_version_id TEXT NULL, checked_at INTEGER NOT NULL,
                PRIMARY KEY (content_entry_id), FOREIGN KEY (content_entry_id) REFERENCES instance_content_entries(id) ON DELETE CASCADE);
            CREATE TABLE instance_content_locks (file_id TEXT NOT NULL, PRIMARY KEY (file_id), FOREIGN KEY (file_id) REFERENCES instance_files(id) ON DELETE CASCADE);
            CREATE TABLE store_blobs (sha512 TEXT PRIMARY KEY NOT NULL);
            CREATE TABLE store_instance_files (file_id TEXT PRIMARY KEY NOT NULL REFERENCES instance_files(id) ON DELETE CASCADE,
                blob_sha512 TEXT NOT NULL REFERENCES store_blobs(sha512) ON DELETE RESTRICT, materialization_kind TEXT NOT NULL);
            INSERT INTO instances VALUES ('local:a', 'A', 'set:a', 'Alpha'), ('local:b', 'B', 'set:b', 'Beta'), ('legacy:C', 'C', 'set:c', 'Gamma');
            INSERT INTO instance_content_sets VALUES ('set:a', 'local:a', '1.21.11', 'fabric'), ('set:b', 'local:b', '26.3', 'fabric'), ('set:c', 'legacy:C', '1.21.11', 'fabric');
            INSERT INTO store_blobs VALUES ('blob1');
            """;
        cmd.ExecuteNonQuery();
    }
    int rowNo = 0;
    string Row(string inst, string rel, bool missing = false, string? version = null, string? updateTo = null, bool file = true, string content = "x")
    {
        var id = "instance-file:" + ++rowNo;
        var dir = dirs["ABC".IndexOf(inst[^1] == 'a' ? 'A' : inst[^1] == 'b' ? 'B' : 'C')];
        if (file) Write(Path.Combine(dir, rel.Replace('/', '\\')), content);
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "INSERT INTO instance_files VALUES ($id, $inst, $rel, $name, 1, 'sha', 1, $miss, 0, 0)";
        cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$inst", inst); cmd.Parameters.AddWithValue("$rel", rel);
        cmd.Parameters.AddWithValue("$name", rel.Split('/')[^1]); cmd.Parameters.AddWithValue("$miss", missing ? 1 : 0);
        cmd.ExecuteNonQuery();
        if (version != null)
        {
            cmd.Parameters.Clear();
            var set = inst == "local:a" ? "set:a" : inst == "local:b" ? "set:b" : "set:c";
            cmd.CommandText = $"INSERT INTO instance_content_entries VALUES ('entry:{rowNo}', $inst, '{set}', $id, 'resourcepack', 'proj', $v, 'local', 0, 0)";
            cmd.Parameters.AddWithValue("$inst", inst); cmd.Parameters.AddWithValue("$id", id); cmd.Parameters.AddWithValue("$v", version);
            cmd.ExecuteNonQuery();
            if (updateTo != null)
            {
                cmd.CommandText = $"INSERT INTO instance_content_update_checks VALUES ('entry:{rowNo}', 'release', '{updateTo}', 0)";
                cmd.ExecuteNonQuery();
            }
        }
        if (missing || !file)
        {
            using var c2 = con.CreateCommand();
            c2.CommandText = $"INSERT INTO store_instance_files VALUES ('{id}', 'blob1', 'copy')";
            c2.ExecuteNonQuery();
        }
        return id;
    }
    long Count(string sql)
    {
        using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False;Mode=ReadOnly");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
    bool HasRow(string inst, string rel) => Count($"select count(*) from instance_files where instance_id = '{inst}' and relative_path = '{rel}'") > 0;

    // what a wrong clean-up left: the 1.21.11 version Modrinth had installed is gone, its record is not
    Row("local:a", "resourcepacks/Lanterns v1.3.1 - 1.21.11.zip", missing: true, version: "L121", file: false);
    Row("local:a", "resourcepacks/Lanterns v1.4.0 - 26.2+26.3.zip", version: "L263", updateTo: "L121");
    Row("local:a", "shaderpacks/Gone.zip", missing: true, file: false);
    Row("local:a", "resourcepacks/Fresh.zip", file: false);            // removed while the Modrinth App was closed
    Row("local:a", "mods/some-mod.jar", missing: true, file: false);   // mods are never touched
    Row("local:a", "resourcepacks/Here.zip", content: "here");
    Row("local:a", "resourcepacks/Off.zip", file: false);
    Write(Path.Combine(dirs[0], "resourcepacks", "Off.zip.disabled"), "off"); // switched off in the Modrinth App: not dead
    Row("local:b", "resourcepacks/Here.zip", content: "here");
    Row("legacy:C", "resourcepacks/Here.zip", content: "here");

    var svc = NewService(d, dirs, ["resourcepacks"]);
    var a = svc.Instances.Single(i => i.Name == "A");
    Check(a.McVersion == "1.21.11" && a.Loader == "Fabric" && svc.Instances.Single(i => i.Name == "B").McVersion == "26.3",
        $"Minecraft version and loader come from the Modrinth database ({a.VersionText})");
    var dead = svc.FindModrinthDead();
    Console.WriteLine("         dead: " + string.Join(", ", dead.Select(x => x.Rel)));
    Check(dead.Count == 3 && dead.Any(x => x.Rel.Contains("1.21.11") && x.EntryId != null) && dead.Any(x => x.Rel == "shaderpacks/Gone.zip")
          && dead.Any(x => x.Rel == "resourcepacks/Fresh.zip"), "records of vanished packs are found (with and without content entry)");
    Check(!dead.Any(x => x.Rel.StartsWith("mods/")) && !dead.Any(x => x.Rel.Contains("Off.zip")) && !dead.Any(x => x.Rel.Contains("Here")),
        "mods, switched-off packs and existing files are left alone");
    svc.RefreshModrinth();
    Check(svc.ModrinthDead == 3, "the count for the banner");

    ModrinthDb.RunningOverride = () => true;
    var refused = svc.RepairModrinth();
    Check(refused.Removed == 0 && refused.Errors.Count == 1 && Count("select count(*) from instance_files") == 9, "nothing is changed while the Modrinth App is open");
    ModrinthDb.RunningOverride = () => false;
    var fixedRes = svc.RepairModrinth();
    Check(fixedRes.Removed == 3 && fixedRes.Entries == 1 && fixedRes.Errors.Count == 0, $"repair: {fixedRes.Removed} records, {fixedRes.Entries} content entry removed");
    Check(!HasRow("local:a", "resourcepacks/Lanterns v1.3.1 - 1.21.11.zip") && HasRow("local:a", "resourcepacks/Lanterns v1.4.0 - 26.2+26.3.zip")
          && HasRow("local:a", "mods/some-mod.jar") && HasRow("local:a", "resourcepacks/Off.zip")
          && Count("select count(*) from instance_content_update_checks") == 1 && Count("select count(*) from store_instance_files") == 2,
        "only those records went, the update check of the remaining version stays");
    Check(fixedRes.Backups.Count == 1 && File.ReadAllText(fixedRes.Backups[0]).Contains("Lanterns v1.3.1 - 1.21.11.zip"), "a copy of the removed records is kept");
    using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False;Mode=ReadOnly"))
    {
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "pragma integrity_check";
        Check(cmd.ExecuteScalar() as string == "ok", "the database is intact afterwards");
    }
    svc.RefreshModrinth();
    Check(svc.ModrinthDead == 0, "no banner any more");

    // clean-up: keeps what the Modrinth App wants, then what is made for this Minecraft version
    Row("local:a", "resourcepacks/Crops v1.3.zip", version: "C13", content: "c13");
    Row("local:a", "resourcepacks/Crops v1.4.zip", version: "C14", updateTo: "C13", content: "c14");
    Write(Path.Combine(dirs[2], "resourcepacks", "Ladders v1.2.1 - 1.21.11.zip"), "l121", t0);
    Write(Path.Combine(dirs[2], "resourcepacks", "Ladders v1.2.2 - 26.3.zip"), "l263", t0.AddDays(1));
    var groups = PackCleanup.Find(svc.Instances);
    var crops = groups.Single(g => g.Pack.StartsWith("crops", StringComparison.OrdinalIgnoreCase));
    var ladders = groups.Single(g => g.Instance.Name == "C" && g.Pack.StartsWith("ladders", StringComparison.OrdinalIgnoreCase));
    Console.WriteLine($"         keep: {crops.Files.Single(f => f.Keep).Name} | {ladders.Files.Single(f => f.Keep).Name}");
    Check(crops.Files.Single(f => f.Keep).Name == "Crops v1.3.zip" && crops.Files.Single(f => f.Keep).ModrinthWants, "clean-up keeps the version the Modrinth App wants, even if older");
    Check(ladders.Files.Single(f => f.Keep).Name == "Ladders v1.2.1 - 1.21.11.zip" && ladders.Files.Single(f => !f.Keep).Fit == 0,
        "clean-up keeps the version made for the instance's Minecraft version");
    foreach (var f in new[] { "Crops v1.3.zip", "Crops v1.4.zip" }) File.Delete(Path.Combine(dirs[0], "resourcepacks", f));
    foreach (var f in new[] { "Ladders v1.2.1 - 1.21.11.zip", "Ladders v1.2.2 - 26.3.zip" }) File.Delete(Path.Combine(dirs[2], "resourcepacks", f));
    svc.RepairModrinth();

    // a version switch in one instance (what a Modrinth update does) stays there
    foreach (var i in new[] { 0, 1, 2 }) Write(Path.Combine(dirs[i], "resourcepacks", "Duck Totem v3.0 26.2.zip"), "duck3", t0);
    svc.RunNow();
    File.Delete(Path.Combine(dirs[0], "resourcepacks", "Duck Totem v3.0 26.2.zip"));
    Write(Path.Combine(dirs[0], "resourcepacks", "Duck totem 1.21.5 v2.0.zip"), "duck2", t0.AddDays(2));
    var sw = svc.RunNow().Single();
    bool Has(int i, string n) => File.Exists(Path.Combine(dirs[i], "resourcepacks", n));
    Check(sw.Deletes == 0 && Has(1, "Duck Totem v3.0 26.2.zip") && Has(2, "Duck Totem v3.0 26.2.zip") && !Has(1, "Duck totem 1.21.5 v2.0.zip")
          && !Has(0, "Duck Totem v3.0 26.2.zip"), "a version switch in A deletes nothing in B and C, and its new version does not spread");
    Check(svc.RunNow().All(r => !r.HasChanges) && !Has(0, "Duck Totem v3.0 26.2.zip"), "stays like that");

    // a normal deletion still spreads, and the records in B and C go with it
    File.Delete(Path.Combine(dirs[0], "resourcepacks", "Here.zip"));
    svc.RunNow();
    Check(!Has(1, "Here.zip") && !Has(2, "Here.zip") && !HasRow("local:b", "resourcepacks/Here.zip") && !HasRow("legacy:C", "resourcepacks/Here.zip"),
        "InstanceSync removes the Modrinth records of the packs it deleted");
    Check(HasRow("local:a", "resourcepacks/Here.zip"), "the record of the instance where you deleted it yourself is only repaired by the button");

    // while the Modrinth App is open: later
    Row("local:b", "resourcepacks/Later.zip", content: "later");
    Row("legacy:C", "resourcepacks/Later.zip", content: "later");
    Write(Path.Combine(dirs[0], "resourcepacks", "Later.zip"), "later");
    svc.RunNow();
    ModrinthDb.RunningOverride = () => true;
    File.Delete(Path.Combine(dirs[0], "resourcepacks", "Later.zip"));
    svc.RunNow();
    Check(!Has(1, "Later.zip") && HasRow("local:b", "resourcepacks/Later.zip"), "while the Modrinth App is open its database is not touched");
    ModrinthDb.RunningOverride = () => false;
    svc.RunNow();
    Check(!HasRow("local:b", "resourcepacks/Later.zip") && !HasRow("legacy:C", "resourcepacks/Later.zip"), "done after it is closed");
    ModrinthDb.RunningOverride = null;
}

// =================================================================================================== 8 small helpers
Console.WriteLine("\n[21] Packs for other Minecraft versions: right version from Modrinth, pack.mcmeta for own packs");
{
    // pack formats and pack.mcmeta
    var f26 = new PackFormat(97, 1);
    Check(PackFormats.For("1.21.11") == new PackFormat(75, 0) && PackFormats.For("26.3") == f26 && PackFormats.For("1.21.1") == new PackFormat(34, 0),
        "pack formats: 1.21.1 = 34, 1.21.11 = 75, 26.3 = 97.1");
    Check(PackFormats.Parse("{\"pack\":{\"pack_format\":15,\"supported_formats\":[15,999],\"description\":\"x\"}}")!.Value.Allows(f26), "supported_formats [15, 999] allows 26.3");
    Check(PackFormats.Parse("{\"pack\":{\"min_format\":[93],\"max_format\":[97]}}")!.Value.Allows(f26), "max_format [97] allows 97.1 (any minor)");
    Check(!PackFormats.Parse("{\"pack\":{\"pack_format\":15,\"supported_formats\":{\"min_inclusive\":15,\"max_inclusive\":75},\"min_format\":15,\"max_format\":75}}")!.Value.Allows(f26),
        "15–75 does not allow 26.3");
    Check(!PackFormats.Parse("{\"pack\":{\"min_format\":[97,2],\"max_format\":[100]}}")!.Value.Allows(f26), "min_format [97, 2] does not allow 97.1");
    Check(PackFormats.Parse("{\"pack\":{\"pack_format\":34}}")!.Value.Allows(new PackFormat(34, 0)) &&
          !PackFormats.Parse("{\"pack\":{\"pack_format\":34}}")!.Value.Allows(new PackFormat(42, 0)), "plain pack_format 34 allows only 34");
    Check(PackFormats.Parse("{ \"pack\": { \"pack_format\": 46, }, // comment\n }") != null && PackFormats.Parse("not json") == null && PackFormats.Parse("{}") == null,
        "lenient with trailing commas and comments, null for unreadable files");
    var api = ModrinthApis.ParseHashMap("""
        {"AbC": {"id":"v1","project_id":"p1","name":"X 1.0","game_versions":["1.21.11"],"loaders":["minecraft"],"date_published":"2026-11-01T10:00:00.000Z",
          "files":[{"url":"https://cdn.modrinth.com/data/p1/versions/v1/x2.zip","filename":"x2.zip","primary":false,"size":5,"hashes":{"sha1":"22","sha512":"bb"}},
                   {"url":"https://cdn.modrinth.com/data/p1/versions/v1/x.zip","filename":"x.zip","primary":true,"size":10,"hashes":{"sha1":"AA11","sha512":"CC"}}]}}
        """);
    Check(api.TryGetValue("abc", out var pv) && pv.File.FileName == "x.zip" && pv.File.Sha1 == "aa11" && pv.File.Size == 10 && pv.ProjectId == "p1" &&
          pv.Published == new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc), "Modrinth answer: the primary file, hashes in lower case, publish time");

    var (fake, d) = NewEnv("mcversions");
    var dirs = Modrinth(d, "A", "B", "C", "D", "E");
    using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(d.AppData, "ModrinthApp", "app.db")};Pooling=False"))
    {
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE instances (id TEXT NOT NULL, path TEXT NOT NULL, applied_content_set_id TEXT NULL, name TEXT NOT NULL, PRIMARY KEY (id));
            CREATE TABLE instance_content_sets (id TEXT NOT NULL, instance_id TEXT NOT NULL, game_version TEXT NOT NULL, loader TEXT NOT NULL, PRIMARY KEY (id));
            INSERT INTO instances VALUES ('local:a', 'A', 'set:a', 'A'), ('local:b', 'B', 'set:b', 'B'), ('local:c', 'C', 'set:c', 'C'), ('local:e', 'E', 'set:e', 'E');
            INSERT INTO instance_content_sets VALUES ('set:a', 'local:a', '1.21.11', 'fabric'), ('set:b', 'local:b', '26.3', 'fabric'),
                ('set:c', 'local:c', '26.3', 'fabric'), ('set:e', 'local:e', '26.3', 'fabric');
            """;
        cmd.ExecuteNonQuery();
    }
    // D is not in the database: its version only comes from its last log, so it plays any version (like .minecraft)
    Write(Path.Combine(dirs[3], "logs", "latest.log"), "[12:00:00] [main/INFO]: Loading Minecraft 1.21.11 with Fabric Loader 0.18.1\n");

    // a fake Modrinth: catalog.json + the files
    var mr = Path.Combine(fake, "modrinth");
    Directory.CreateDirectory(mr);
    var catalog = new List<string>();
    byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s + new string('.', 40));
    void Publish(string project, string id, string file, string content, string[] mcs, string loader, DateTime published)
    {
        var path = Path.Combine(mr, file);
        File.WriteAllBytes(path, Bytes(content));
        catalog.Add(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = id, ["project_id"] = project, ["name"] = id, ["game_versions"] = mcs, ["loaders"] = new[] { loader },
            ["date_published"] = published.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["files"] = new[] { new Dictionary<string, object> { ["url"] = file, ["filename"] = file, ["primary"] = true, ["size"] = new FileInfo(path).Length,
                ["hashes"] = new Dictionary<string, string> { ["sha1"] = ModrinthApis.Sha1Of(path), ["sha512"] = ModrinthApis.Sha512Of(path) } } },
        }));
    }
    Publish("lant", "lant-1.21.5", "Better Lanterns v1.2.0 - 1.21.5.zip", "lanterns 1.21.5", ["1.21.5"], "minecraft", t0.AddDays(-60));
    Publish("lant", "lant-1.21.11", "Better Lanterns v1.3.1 - 1.21.11.zip", "lanterns 1.21.11", ["1.21.11"], "minecraft", t0.AddDays(-30));
    Publish("lant", "lant-26.3", "Better Lanterns v1.4.0 - 26.2+26.3.zip", "lanterns 26.3", ["26.2", "26.3"], "minecraft", t0.AddDays(-5));
    Publish("wide", "wide-2", "Wide Pack 2.0.zip", "wide", ["1.21.11", "26.3"], "minecraft", t0.AddDays(-20));
    Publish("old", "old-1", "Old Pack 1.0 - 1.21.11.zip", "old", ["1.21.11"], "minecraft", t0.AddDays(-20));
    Publish("shiny", "shiny-1.0", "Shiny Shader 1.0.zip", "shiny 1.0", ["1.21.11"], "iris", t0.AddDays(-20));
    Publish("shiny", "shiny-1.1", "Shiny Shader 1.1.zip", "shiny 1.1", ["26.3"], "iris", t0.AddDays(-3));
    Publish("newp", "newp-1.0", "New Pack 1.0.zip", "new 1.0", ["1.21.11"], "minecraft", t0.AddDays(-2));
    Publish("newp", "newp-1.1", "New Pack 1.1.zip", "new 1.1", ["26.3"], "minecraft", t0.AddDays(-1));
    File.WriteAllText(Path.Combine(mr, "catalog.json"), "[" + string.Join(",", catalog) + "]");
    Environment.SetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE", mr);

    string RP(int i, string rel = "") => Path.Combine(dirs[i], "resourcepacks", rel);
    void Zip(string path, string? mcmeta, DateTime? mtime = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var z = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            if (mcmeta != null) using (var w = new StreamWriter(z.CreateEntry("pack.mcmeta").Open())) w.Write(mcmeta);
            using (var w = new StreamWriter(z.CreateEntry("assets/x.txt").Open())) w.Write(Path.GetFileName(path));
        }
        File.SetLastWriteTimeUtc(path, mtime ?? t0);
    }
    void Copy(string file, string dst) { Directory.CreateDirectory(Path.GetDirectoryName(dst)!); File.Copy(Path.Combine(mr, file), dst); File.SetLastWriteTimeUtc(dst, t0); }
    Copy("Better Lanterns v1.3.1 - 1.21.11.zip", RP(0, "Better Lanterns v1.3.1 - 1.21.11.zip"));
    Copy("Wide Pack 2.0.zip", RP(0, "Wide Pack 2.0.zip"));
    Copy("Old Pack 1.0 - 1.21.11.zip", RP(0, "Old Pack 1.0 - 1.21.11.zip"));
    Copy("Shiny Shader 1.0.zip", Path.Combine(dirs[0], "shaderpacks", "Shiny Shader 1.0.zip"));
    Zip(RP(0, "Own Fit.zip"), "{\"pack\":{\"pack_format\":15,\"supported_formats\":[15,999],\"description\":\"fits all\"}}");
    Zip(RP(0, "Own Old.zip"), "{\"pack\":{\"pack_format\":34,\"description\":\"1.21.1 only\"}}");
    Zip(RP(0, "Own NoMeta.zip"), null);
    Write(RP(0, @"Own Folder\pack.mcmeta"), "{\"pack\":{\"pack_format\":15,\"supported_formats\":[15,80]}}");
    Write(RP(0, @"Own Folder\assets\a.txt"), "folder pack");
    Directory.CreateDirectory(RP(1)); Directory.CreateDirectory(RP(2)); Directory.CreateDirectory(RP(3));
    Copy("Better Lanterns v1.2.0 - 1.21.5.zip", RP(4, "bl custom.zip")); // E: the same project under a name without a version
    Directory.CreateDirectory(Path.Combine(dirs[1], "shaderpacks"));

    var svc = NewService(d, dirs, ["resourcepacks", "shaderpacks"], c => c.FixWrongPacks = false);
    var fakeApi = (ModrinthFolderApi)svc.Modrinth.Api;
    var inst = svc.Instances.Where(i => dirs.Contains(i.GameDir, StringComparer.OrdinalIgnoreCase)).ToDictionary(i => Path.GetFileName(i.GameDir));
    Check(inst["A"].McFixed && inst["A"].McVersion == "1.21.11" && inst["B"].McFixed && inst["B"].McVersion == "26.3" &&
          inst["D"].McVersion == "1.21.11" && !inst["D"].McFixed, "versions: A 1.21.11 and B 26.3 from the Modrinth App, D only guessed from its log");

    var preview = svc.Preview(svc.Config);
    var lines = preview.SelectMany(r => r.Lines).ToList();
    foreach (var l in lines.Where(l => l.Contains("→ B") || l.Contains("nach B") || l.Contains("into B"))) Console.WriteLine("         " + l);
    Check(lines.Any(l => l.Contains("Better Lanterns v1.4.0 - 26.2+26.3.zip") && l.Contains("Modrinth") && l.Contains(" B ")),
        "preview: B gets the 26.3 version of Better Lanterns from Modrinth");
    Check(lines.Any(l => l.Contains("Old Pack 1.0 - 1.21.11.zip") && l.Contains("26.3") && l.Contains("Modrinth")), "preview: Old Pack has no 26.3 version → stays out");
    Check(lines.Any(l => l.Contains("Own Old.zip") && l.Contains("pack.mcmeta")) && lines.Any(l => l.Contains("Own Folder") && l.Contains("pack.mcmeta")),
        "preview: own packs whose pack.mcmeta names older versions stay out");
    Check(preview.Sum(r => r.Downloads) == 5 && preview.Sum(r => r.OtherMc) == 9,
        $"preview counts: {preview.Sum(r => r.Downloads)} from Modrinth (lanterns for B, C; shader for B, C, E), {preview.Sum(r => r.OtherMc)} left out for the version (3 packs × B, C, E)");
    Check(!Directory.EnumerateFiles(RP(1)).Any(), "the preview changes nothing");

    svc.RunNow();
    string Names(int i, string folder = "resourcepacks") =>
        string.Join(" | ", Directory.EnumerateFileSystemEntries(Path.Combine(dirs[i], folder)).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
    for (int i = 0; i < 5; i++) Console.WriteLine($"         {"ABCDE"[i]}: {Names(i)}");
    Console.WriteLine($"         shaders B: {Names(1, "shaderpacks")}");
    var b = Names(1);
    Check(b == "Better Lanterns v1.4.0 - 26.2+26.3.zip | Own Fit.zip | Own NoMeta.zip | Wide Pack 2.0.zip",
        "B (26.3): lanterns for 26.3 from Modrinth, Wide Pack as it is (it fits both), own packs that allow 26.3 or cannot tell; no Old Pack, no 1.21.1 packs");
    Check(Names(2) == b, "C (26.3): the same");
    Check(File.ReadAllBytes(RP(1, "Better Lanterns v1.4.0 - 26.2+26.3.zip")).SequenceEqual(File.ReadAllBytes(Path.Combine(mr, "Better Lanterns v1.4.0 - 26.2+26.3.zip"))) &&
          File.GetLastWriteTimeUtc(RP(1, "Better Lanterns v1.4.0 - 26.2+26.3.zip")) == t0.AddDays(-5), "the loaded file is exactly Modrinth's, dated like the version");
    Check(Names(1, "shaderpacks") == "Shiny Shader 1.1.zip", "shaders too: B gets Shiny Shader 1.1 for 26.3 (iris), not 1.0");
    Check(Names(3) == "Better Lanterns v1.3.1 - 1.21.11.zip | bl custom.zip | Old Pack 1.0 - 1.21.11.zip | Own Fit.zip | Own Folder | Own NoMeta.zip | Own Old.zip | Wide Pack 2.0.zip",
        "D (no fixed version): gets every pack as it is");
    Check(Names(4) == "bl custom.zip | Own Fit.zip | Own NoMeta.zip | Wide Pack 2.0.zip", "E: has Better Lanterns under another name (same Modrinth project) → no second one");
    Check(Names(0) == "Better Lanterns v1.3.1 - 1.21.11.zip | Old Pack 1.0 - 1.21.11.zip | Own Fit.zip | Own Folder | Own NoMeta.zip | Own Old.zip | Wide Pack 2.0.zip",
        "A keeps its packs, the 26.3 version does not come back into A");
    var run = svc.Journal.Runs.First();
    Check(svc.Journal.ReadOps(run).Count(o => o.From == "Modrinth") == 5, "the journal has the 5 loaded files (from \"Modrinth\"), so they can be taken back");

    var again = svc.RunNow();
    Check(again.All(r => !r.HasChanges), "next run: nothing to do (the loaded versions stay in their instances)");
    var calls = fakeApi.Calls;
    Check(svc.RunNow().All(r => !r.HasChanges) && fakeApi.Calls == calls,
        $"and after that Modrinth is not asked at all (everything cached): {fakeApi.Calls - calls} calls {string.Join(" / ", fakeApi.History.Skip(calls))}");
    Check(!Names(0).Contains("26.3") && !Names(3).Contains("26.3") && !Names(0, "shaderpacks").Contains("1.1"), "A and D did not get the 26.3 files");
    // E removes its renamed copy: it goes from D too
    File.Delete(RP(4, "bl custom.zip"));
    svc.RunNow();
    Check(!File.Exists(RP(3, "bl custom.zip")) && File.Exists(RP(4, "Better Lanterns v1.4.0 - 26.2+26.3.zip")),
        "E removes \"bl custom.zip\": gone from D, and E now gets the 26.3 version like B and C");

    // offline: a new Modrinth pack waits for 26.3, the instance without fixed version gets it at once
    File.WriteAllText(Path.Combine(mr, "offline"), "");
    Copy("New Pack 1.0.zip", RP(0, "New Pack 1.0.zip"));
    var off = svc.RunNow();
    Check(!File.Exists(RP(1, "New Pack 1.0.zip")) && !File.Exists(RP(1, "New Pack 1.1.zip")) && File.Exists(RP(3, "New Pack 1.0.zip")) &&
          off.Sum(r => r.McWaiting) == 3, "Modrinth not reachable: B, C, E wait (no wrong version), D gets it");
    File.Delete(Path.Combine(mr, "offline"));
    svc.RunNow();
    Check(File.Exists(RP(1, "New Pack 1.1.zip")) && File.Exists(RP(2, "New Pack 1.1.zip")) && File.Exists(RP(4, "New Pack 1.1.zip")) &&
          !File.Exists(RP(1, "New Pack 1.0.zip")), "reachable again: B, C, E get New Pack 1.1 for 26.3");

    // the switch: own packs also for other versions
    var cfg2 = svc.Config.Clone();
    cfg2.OwnPacksAnyVersion = true;
    svc.ApplyConfig(cfg2);
    svc.RunNow();
    Check(File.Exists(RP(1, "Own Old.zip")) && File.Exists(RP(1, @"Own Folder\pack.mcmeta")) && !File.Exists(RP(1, "Old Pack 1.0 - 1.21.11.zip")),
        "switch on: own packs come despite their pack.mcmeta, Modrinth packs without a 26.3 version still do not");

    // removing the loaded version in B removes Better Lanterns everywhere (also the 1.21.11 one in A and D)
    File.Delete(RP(1, "Better Lanterns v1.4.0 - 26.2+26.3.zip"));
    svc.RunNow();
    Check(!File.Exists(RP(0, "Better Lanterns v1.3.1 - 1.21.11.zip")) && !File.Exists(RP(3, "Better Lanterns v1.3.1 - 1.21.11.zip")) &&
          !File.Exists(RP(2, "Better Lanterns v1.4.0 - 26.2+26.3.zip")), "removing the 26.3 version in B removes the pack in A, C and D too");
    Check(svc.Trash.Entries.Any(e => e.RelPath.Contains("Better Lanterns v1.3.1")), "… into the InstanceSync trash");
    Check(svc.RunNow().All(r => !r.HasChanges) && !File.Exists(RP(1, "Better Lanterns v1.4.0 - 26.2+26.3.zip")), "then stable: it does not come back");

    // removing the original in A removes the loaded versions
    File.Delete(RP(0, "New Pack 1.0.zip"));
    svc.RunNow();
    Check(!File.Exists(RP(1, "New Pack 1.1.zip")) && !File.Exists(RP(2, "New Pack 1.1.zip")) && !File.Exists(RP(4, "New Pack 1.1.zip")) && !File.Exists(RP(3, "New Pack 1.0.zip")),
        "removing New Pack in A removes its 26.3 versions in B, C, E and the copy in D");

    // a new version in B (Modrinth App update) stays in B
    Copy("Shiny Shader 1.0.zip", Path.Combine(dirs[1], "shaderpacks", "Shiny Shader 1.0.zip"));
    File.Delete(Path.Combine(dirs[1], "shaderpacks", "Shiny Shader 1.1.zip"));
    svc.RunNow();
    Check(File.Exists(Path.Combine(dirs[0], "shaderpacks", "Shiny Shader 1.0.zip")), "a version switch in B takes nothing away in A");

    // undo of a run with a loaded file deletes nothing elsewhere
    Copy("New Pack 1.0.zip", RP(0, "New Pack 1.0.zip"));
    svc.RunNow();
    var dlRun = svc.Journal.Runs.First();
    Check(File.Exists(RP(1, "New Pack 1.1.zip")), "New Pack loaded again");
    svc.Undo([dlRun]);
    svc.SetPaused(false);
    svc.RunNow();
    Check(File.Exists(RP(0, "New Pack 1.0.zip")), "taking back that run does not count as removing the pack in A");

    // a version only found in a game jar
    var jarDir = Path.Combine(d.AppData, ".minecraft", "versions", "26.9");
    Directory.CreateDirectory(jarDir);
    using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(jarDir, "26.9.jar"), System.IO.Compression.ZipArchiveMode.Create))
    using (var w = new StreamWriter(z.CreateEntry("version.json").Open()))
        w.Write("{\"id\":\"26.9\",\"pack_version\":{\"resource_major\":120,\"resource_minor\":0,\"data_major\":150,\"data_minor\":0}}");
    PackFormats.Reset();
    Check(PackFormats.For("26.9") == new PackFormat(120, 0) && PackFormats.For("26.9", data: true) == new PackFormat(150, 0),
        "pack format of a version that is not in the table: read from its game jar");
    Environment.SetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE", null);
}

Console.WriteLine("\n[22] Clean-up: packs for another Minecraft version replaced by the right one from Modrinth");
{
    // the pack list of options.txt, written like Minecraft (Gson)
    Check(PackCleanup.PackListJson(["vanilla", "file/A & B = C's <x>.zip", "file/Ä \"q\""]) ==
          "[\"vanilla\",\"file/A \\u0026 B \\u003d C\\u0027s \\u003cx\\u003e.zip\",\"file/Ä \\\"q\\\"\"]", "pack list written with Minecraft's escapes");

    var (fake, d) = NewEnv("wrongmc");
    var dirs = Modrinth(d, "A", "B", "C");
    using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(d.AppData, "ModrinthApp", "app.db")};Pooling=False"))
    {
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE instances (id TEXT NOT NULL, path TEXT NOT NULL, applied_content_set_id TEXT NULL, name TEXT NOT NULL, PRIMARY KEY (id));
            CREATE TABLE instance_content_sets (id TEXT NOT NULL, instance_id TEXT NOT NULL, game_version TEXT NOT NULL, loader TEXT NOT NULL, PRIMARY KEY (id));
            INSERT INTO instances VALUES ('local:a', 'A', 'set:a', 'A'), ('local:b', 'B', 'set:b', 'B'), ('local:c', 'C', 'set:c', 'C');
            INSERT INTO instance_content_sets VALUES ('set:a', 'local:a', '1.21.11', 'fabric'), ('set:b', 'local:b', '26.3', 'fabric'), ('set:c', 'local:c', '26.3', 'fabric');
            """;
        cmd.ExecuteNonQuery();
    }
    var mr = Path.Combine(fake, "modrinth");
    Directory.CreateDirectory(mr);
    var catalog = new List<string>();
    void Publish(string project, string id, string file, string content, string[] mcs, string loader, DateTime published, string? stored = null)
    {
        var path = Path.Combine(mr, stored ?? file);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(content + new string('.', 40)));
        catalog.Add(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = id, ["project_id"] = project, ["name"] = id, ["game_versions"] = mcs, ["loaders"] = new[] { loader },
            ["date_published"] = published.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["files"] = new[] { new Dictionary<string, object> { ["url"] = stored ?? file, ["filename"] = file, ["primary"] = true, ["size"] = new FileInfo(path).Length,
                ["hashes"] = new Dictionary<string, string> { ["sha1"] = ModrinthApis.Sha1Of(path), ["sha512"] = ModrinthApis.Sha512Of(path) } } },
        }));
    }
    const string L1 = "Better Lanterns v1.3.1 - 1.21.11.zip", L2 = "Better Lanterns v1.4.0 - 26.2+26.3.zip", O1 = "Only Pack 1.0 - 1.21.11.zip";
    const string S0 = "Shiny Shader 1.0.zip", S1 = "Shiny Shader 1.1.zip";
    Publish("lant", "lant-1.21.11", L1, "lanterns 1.21.11", ["1.21.11"], "minecraft", t0.AddDays(-30));
    Publish("lant", "lant-26.3", L2, "lanterns 26.3", ["26.2", "26.3"], "minecraft", t0.AddDays(-5));
    Publish("only", "only-1", O1, "only", ["1.21.11"], "minecraft", t0.AddDays(-20));
    Publish("shiny", "shiny-1.0", S0, "shiny 1.0", ["1.21.11"], "iris", t0.AddDays(-20));
    Publish("shiny", "shiny-1.1", S1, "shiny 1.1", ["26.3"], "iris", t0.AddDays(-3));
    // two versions under the same file name
    const string LS = "Low Shield.zip", LS26 = "Low Shield (26.3).zip";
    Publish("low", "low-1.21", LS, "low shield for 1.21", ["1.21.11"], "minecraft", t0.AddDays(-40), stored: "low-1.21.zip");
    Publish("low", "low-26", LS, "low shield for 26", ["26.3"], "minecraft", t0.AddDays(-4), stored: "low-26.zip");
    File.WriteAllText(Path.Combine(mr, "catalog.json"), "[" + string.Join(",", catalog) + "]");
    Environment.SetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE", mr);

    string P(int i, string folder, string name = "") => Path.Combine(dirs[i], folder, name);
    void Put(string file, int i, string folder = "resourcepacks", string? stored = null)
    {
        Directory.CreateDirectory(P(i, folder));
        File.Copy(Path.Combine(mr, stored ?? file), P(i, folder, file));
        File.SetLastWriteTimeUtc(P(i, folder, file), t0);
    }
    // what an older InstanceSync left: B (26.3) got the 1.21.11 files of A; C has both lantern versions
    Put(L1, 0); Put(O1, 0); Put(S0, 0, "shaderpacks");
    Put(L1, 1); Put(O1, 1); Put(S0, 1, "shaderpacks");
    Put(L1, 2); Put(L2, 2);
    Put(LS, 0, stored: "low-1.21.zip"); Put(LS, 1, stored: "low-1.21.zip");
    var packLines = $"resourcePacks:[\"vanilla\",\"file/{L1}\",\"file/{O1}\"]\nincompatibleResourcePacks:[\"file/{L1}\"]\n";
    Write(P(0, "", "options.txt"), "version:4671\n" + packLines + "fov:0.5\n", t0);
    Write(P(1, "", "options.txt"), "version:4671\n" + packLines + "fov:0.5\n", t0);
    Write(P(1, "config", "iris.properties"), "enableShaders=true\nshaderPack=Shiny Shader 1.0.zip\n", t0);

    var svc = NewService(d, dirs, ["resourcepacks", "options"], c => c.FixWrongPacks = false);
    var fakeApi = (ModrinthFolderApi)svc.Modrinth.Api;
    var inst = svc.Instances.Where(i => dirs.Contains(i.GameDir, StringComparer.OrdinalIgnoreCase)).ToDictionary(i => Path.GetFileName(i.GameDir));
    svc.RunNow();
    string Names(int i, string folder = "resourcepacks") =>
        string.Join(" | ", Directory.EnumerateFileSystemEntries(P(i, folder)).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
    Check(Names(1) == $"{L1} | {LS} | {O1}", "the sync leaves files that are already there alone (B keeps its 1.21.11 files)");
    Check(Names(2) == $"{L1} | {L2} | {LS26}" && File.ReadAllBytes(P(2, "resourcepacks", LS26)).SequenceEqual(File.ReadAllBytes(Path.Combine(mr, "low-26.zip"))),
        "C (26.3) gets Low Shield for 26.3: same name as the 1.21.11 version, so it is saved as \"Low Shield (26.3).zip\"");

    var scan = svc.FindWrongVersions();
    foreach (var w in scan.Packs) Console.WriteLine($"         {w.Instance.Name}: {w.Folder}\\{w.Name} → {w.Fit?.File.FileName ?? "(none)"}{(w.Active ? " (active)" : "")}");
    Check(!scan.Offline && scan.Packs.Count == 4 && scan.Packs.All(w => w.Instance.Name == "B"),
        "found: only B's four 1.21.11 packs (A plays 1.21.11, C has the 26.3 lanterns as well = a double version)");
    Check(scan.Packs.Single(w => w.Name == LS).NewName == LS26, "Low Shield for 26.3 has the same name: it will be \"Low Shield (26.3).zip\"");
    var wl = scan.Packs.Single(w => w.Name == L1);
    var wo = scan.Packs.Single(w => w.Name == O1);
    var ws = scan.Packs.Single(w => w.Name == S0);
    Check(wl.Fit?.File.FileName == L2 && wl.Active && wo.Fit == null && ws.Fit?.File.FileName == S1 && ws.Active,
        "lanterns → 26.3 version, Only Pack has none on Modrinth, shader → 1.1; lanterns and shader are switched on");

    // the game of B is running: nothing happens
    svc.RunningOverride = () => new HashSet<string> { inst["B"].Id };
    svc.RefreshRunning();
    var r0 = svc.ReplaceWrong(scan.Packs);
    Check(r0.Done == 0 && r0.Errors.Count == 3 && File.Exists(P(1, "resourcepacks", L1)) && !File.Exists(P(1, "resourcepacks", L2)), "game running: refused, nothing changed");
    svc.RunningOverride = () => new HashSet<string>();
    svc.RefreshRunning();

    // a download that does not match Modrinth's hashes is thrown away
    var good = File.ReadAllBytes(Path.Combine(mr, S1));
    File.WriteAllBytes(Path.Combine(mr, S1), Encoding.UTF8.GetBytes("tampered file"));
    var r1 = svc.ReplaceWrong([ws]);
    Check(r1.Done == 0 && r1.Errors.Count == 1 && Names(1, "shaderpacks") == S0 && File.ReadAllText(P(1, "config", "iris.properties")).Contains("Shiny Shader 1.0.zip"),
        "a file with wrong hashes is not used: old shader stays, nothing left over");
    File.WriteAllBytes(Path.Combine(mr, S1), good);

    var calls = fakeApi.Calls;
    var r2 = svc.ReplaceWrong(scan.Packs);
    Check(r2.Done == 3 && r2.Errors.Count == 0, $"replaced 3 (Only Pack has no version to replace it): {string.Join(" / ", r2.Errors)}");
    Check(Names(1) == $"{L2} | {LS26} | {O1}" && Names(1, "shaderpacks") == S1, "B now has the 26.3 lanterns, Low Shield and Shiny Shader 1.1, no 1.21.11 versions");
    Check(File.ReadAllBytes(P(1, "resourcepacks", LS26)).SequenceEqual(File.ReadAllBytes(Path.Combine(mr, "low-26.zip"))), "B's new Low Shield is the 26.3 one");
    Check(File.ReadAllBytes(P(1, "resourcepacks", L2)).SequenceEqual(File.ReadAllBytes(Path.Combine(mr, L2))) &&
          File.GetLastWriteTimeUtc(P(1, "resourcepacks", L2)) == File.GetLastWriteTimeUtc(P(2, "resourcepacks", L2)) &&
          File.ReadAllBytes(P(1, "shaderpacks", S1)).SequenceEqual(good) && File.GetLastWriteTimeUtc(P(1, "shaderpacks", S1)) == t0.AddDays(-3),
          "exactly Modrinth's files: the download dated like the version, the copy like C's file");
    Check(fakeApi.Calls - calls == 1, $"only the shader was downloaded (lanterns and Low Shield came from C's copies): {fakeApi.Calls - calls} downloads");
    var optB = File.ReadAllText(P(1, "", "options.txt"));
    Check(optB.Contains($"resourcePacks:[\"vanilla\",\"file/{L2}\",\"file/{O1}\"]") && optB.Contains("incompatibleResourcePacks:[]") && optB.Contains("fov:0.5"),
        "options.txt: the new lanterns are switched on at the same place, no longer \"incompatible\"");
    Check(File.ReadAllText(P(1, "config", "iris.properties")) == "enableShaders=true\nshaderPack=Shiny Shader 1.1.zip\n", "Iris: the new shader is switched on");
    Check(svc.Trash.Entries.Count(e => e.Reason == "otherMc") == 3, "the old files are in the InstanceSync trash");
    Check(Names(0) == $"{L1} | {LS} | {O1}" && Names(2) == $"{L1} | {L2} | {LS26}" && Names(0, "shaderpacks") == S0, "A and C are not touched");
    var cleanup = svc.Journal.Runs.First();
    Check(cleanup.Trigger == "cleanup" && svc.Journal.ReadOps(cleanup).Count == 8, $"recorded as one clean-up: {svc.Journal.ReadOps(cleanup).Count} steps");

    var after = svc.RunNow();
    Check(after.Single(r => r.Item.Id == "resourcepacks").HasChanges == false, "next sync: no pack is copied or deleted");
    Check(Names(0) == $"{L1} | {LS} | {O1}" && Names(1) == $"{L2} | {LS26} | {O1}" && Names(2) == $"{L1} | {L2} | {LS26}" &&
          File.ReadAllBytes(P(0, "resourcepacks", LS)).SequenceEqual(File.ReadAllBytes(Path.Combine(mr, "low-1.21.zip"))),
        "the old versions are not deleted in A or C, do not come back into B, and A keeps its own Low Shield");
    var optA = File.ReadAllText(P(0, "", "options.txt"));
    Check(optA.Contains($"resourcePacks:[\"vanilla\",\"file/{L1}\",\"file/{O1}\"]") && File.ReadAllText(P(1, "", "options.txt")).Contains($"\"file/{L2}\""),
        "synced settings: A keeps its lanterns switched on, B its new ones (they count as the same pack)");
    Check(svc.RunNow().All(r => !r.HasChanges), "then nothing to do");

    // A changes the pack order: B gets the order with its own version
    Write(P(0, "", "options.txt"), $"version:4671\nresourcePacks:[\"vanilla\",\"file/{O1}\",\"file/{L1}\"]\nincompatibleResourcePacks:[]\nfov:0.5\n", t0.AddHours(5));
    svc.RunNow();
    Check(File.ReadAllText(P(1, "", "options.txt")).Contains($"resourcePacks:[\"vanilla\",\"file/{O1}\",\"file/{L2}\"]"), "A moves a pack: B gets the new order with its 26.3 lanterns");
    Check(svc.RunNow().All(r => !r.HasChanges), "and it stays that way");

    // undo the clean-up: B has its old files again, nothing goes elsewhere
    svc.Undo([cleanup]);
    svc.SetPaused(false);
    svc.RunNow();
    Check(Names(1) == $"{L1} | {LS} | {O1}" && Names(1, "shaderpacks") == S0 && File.ReadAllText(P(1, "config", "iris.properties")).Contains("Shiny Shader 1.0.zip"),
        "undo: B has the 1.21.11 files back, the old shader is switched on again");
    Check(Names(0) == $"{L1} | {LS} | {O1}" && Names(2) == $"{L1} | {L2} | {LS26}", "… and A and C still have all their packs");
    Environment.SetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE", null);
}

Console.WriteLine("\n[23] Updates: a new version of a pack in one instance goes to the others");
{
    var (fake, d) = NewEnv("updates");
    var dirs = Modrinth(d, "A", "B", "C", "D");
    using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(d.AppData, "ModrinthApp", "app.db")};Pooling=False"))
    {
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE instances (id TEXT NOT NULL, path TEXT NOT NULL, applied_content_set_id TEXT NULL, name TEXT NOT NULL, PRIMARY KEY (id));
            CREATE TABLE instance_content_sets (id TEXT NOT NULL, instance_id TEXT NOT NULL, game_version TEXT NOT NULL, loader TEXT NOT NULL, PRIMARY KEY (id));
            INSERT INTO instances VALUES ('local:a', 'A', 'set:a', 'A'), ('local:b', 'B', 'set:b', 'B'), ('local:c', 'C', 'set:c', 'C');
            INSERT INTO instance_content_sets VALUES ('set:a', 'local:a', '1.21.11', 'fabric'), ('set:b', 'local:b', '1.21.11', 'fabric'), ('set:c', 'local:c', '26.3', 'fabric');
            """;
        cmd.ExecuteNonQuery();
    }
    // D has no fixed version (it plays whatever was started last): it gets files as they are
    Write(Path.Combine(dirs[3], "logs", "latest.log"), "[12:00:00] [main/INFO]: Loading Minecraft 1.21.11 with Fabric Loader 0.18.1\n");
    var mr = Path.Combine(fake, "modrinth");
    Directory.CreateDirectory(mr);
    var catalog = new List<string>();
    void Publish(string project, string id, string file, string[] mcs, DateTime published)
    {
        var path = Path.Combine(mr, file);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes(file + new string('.', 40)));
        catalog.Add(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["id"] = id, ["project_id"] = project, ["name"] = id, ["game_versions"] = mcs, ["loaders"] = new[] { "minecraft" },
            ["date_published"] = published.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            ["files"] = new[] { new Dictionary<string, object> { ["url"] = file, ["filename"] = file, ["primary"] = true, ["size"] = new FileInfo(path).Length,
                ["hashes"] = new Dictionary<string, string> { ["sha1"] = ModrinthApis.Sha1Of(path), ["sha512"] = ModrinthApis.Sha512Of(path) } } },
        }));
        File.WriteAllText(Path.Combine(mr, "catalog.json"), "[" + string.Join(",", catalog) + "]");
    }
    const string C10 = "Cool Pack v1.0 - 1.21.11.zip", C10n = "Cool Pack v1.0 - 26.3.zip", C11 = "Cool Pack v1.1 - 1.21.11.zip", C11n = "Cool Pack v1.1 - 26.3.zip";
    const string M10 = "MyPack 1.0.zip", M11 = "MyPack 1.1.zip";
    // no version number in the names: only Modrinth knows they are the same pack
    const string F1 = "Faithful Night.zip", F2 = "Faithful Night Remastered.zip";
    const string G1 = "Glow 2.0 - 1.21.11.zip", G1n = "Glow 2.0 - 26.3.zip";
    Publish("cool", "c10", C10, ["1.21.11"], t0.AddDays(-30));
    Publish("cool", "c10n", C10n, ["26.3"], t0.AddDays(-29));
    Publish("faith", "f1", F1, ["1.21.11", "26.3"], t0.AddDays(-30));
    Publish("glow", "g1", G1, ["1.21.11"], t0.AddDays(-30));
    Publish("glow", "g1n", G1n, ["26.3"], t0.AddDays(-30));
    Environment.SetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE", mr);
    string RP(int i, string n = "") => Path.Combine(dirs[i], "resourcepacks", n);
    void Put(int i, string file, DateTime when)
    {
        Directory.CreateDirectory(RP(i));
        File.Copy(Path.Combine(mr, file), RP(i, file), overwrite: true);
        File.SetLastWriteTimeUtc(RP(i, file), when);
    }
    foreach (var i in new[] { 0, 1, 2, 3 }) Directory.CreateDirectory(RP(i));
    Put(0, C10, t0); Put(0, F1, t0);
    Write(RP(0, M10), "my pack 1.0", t0);
    var svc = NewService(d, dirs, ["resourcepacks"]);
    var inst = svc.Instances.Where(i => dirs.Contains(i.GameDir, StringComparer.OrdinalIgnoreCase)).ToDictionary(i => Path.GetFileName(i.GameDir));
    string Names(int i) => string.Join(" | ", Directory.EnumerateFileSystemEntries(RP(i)).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));
    void Show(string when) { Console.WriteLine("         " + when); for (int i = 0; i < 4; i++) Console.WriteLine($"           {"ABCD"[i]}: {Names(i)}"); }
    string Changes(List<ItemResult> r) => string.Join(", ", r.Where(x => x.HasChanges || x.Failed > 0)
        .Select(x => $"{x.Copies} copied ({x.Downloads} from Modrinth), {x.Replaced} replaced, {x.Deletes} deleted, {x.Failed} failed"));
    bool Same(int i, string name, string from) => File.ReadAllBytes(RP(i, name)).SequenceEqual(File.ReadAllBytes(Path.Combine(mr, from)));
    svc.RunNow();
    Show("start: A has the packs, then a sync");
    Check(Names(1) == $"{C10} | {F1} | {M10}" && Names(2) == $"{C10n} | {F1} | {M10}" && Names(3) == $"{C10} | {F1} | {M10}",
        "start: B and D get A's files, C (26.3) the Cool Pack for 26.3 from Modrinth");
    Write(Path.Combine(dirs[1], "options.txt"), $"version:4671\nresourcePacks:[\"vanilla\",\"file/{C10}\",\"file/{M10}\"]\nfov:0.5\n", t0);
    Write(Path.Combine(dirs[2], "options.txt"), $"version:4671\nresourcePacks:[\"vanilla\",\"file/{C10n}\"]\nfov:0.5\n", t0);

    // 1) new versions come out and A updates (the launcher swaps the files); B's game is running
    Publish("cool", "c11", C11, ["1.21.11"], t0.AddDays(-2));
    Publish("cool", "c11n", C11n, ["26.3"], t0.AddDays(-1));
    Publish("faith", "f2", F2, ["1.21.11", "26.3"], t0.AddDays(-1));
    File.Delete(RP(0, C10)); Put(0, C11, t0.AddHours(2));
    File.Delete(RP(0, F1)); Put(0, F2, t0.AddHours(2));
    File.Delete(RP(0, M10)); Write(RP(0, M11), "my pack 1.1", t0.AddHours(2));
    var off = svc.Config; off.PackUpdates = false;
    var previewOff = svc.Preview(off).SelectMany(r => r.Lines).ToList();
    var preview = svc.Preview(svc.Config).SelectMany(r => r.Lines).ToList();
    foreach (var l in preview) Console.WriteLine("         preview: " + l);
    Check(!previewOff.Any(l => l.Contains("Update")) && preview.Count(l => l.Contains("Update")) == 9,
        "the preview shows the 9 updates (3 packs × B, C, D), none with \"Pack-Updates weitergeben\" switched off");
    svc.RunningOverride = () => new HashSet<string> { inst["B"].Id };
    svc.RefreshRunning();
    var r1 = svc.RunNow();
    Show($"A updated, sync while B's game runs: {Changes(r1)}");
    Check(Names(0) == $"{C11} | {F2} | {M11}", "A keeps its new versions");
    Check(Names(1) == $"{C10} | {F1} | {M10}", "B (game running) keeps its files for now, nothing is half done");
    Check(Names(2) == $"{C11n} | {F2} | {M11}" && Same(2, C11n, C11n),
        "C (26.3): Cool Pack 1.1 for 26.3 from Modrinth, Faithful Night Remastered (fits 26.3 too) and MyPack 1.1 (own pack) copied");
    Check(Names(3) == $"{C11} | {F2} | {M11}", "D (any version) gets A's new files as they are");
    Check(r1.Sum(r => r.Deletes) == 0 && r1.Sum(r => r.Replaced) == 6 && r1.Sum(r => r.Downloads) == 1 && r1.Sum(r => r.Failed) == 0,
        "6 replaced (1 from Modrinth), nothing deleted, nothing failed");
    Check(File.ReadAllText(Path.Combine(dirs[2], "options.txt")).Contains($"\"file/{C11n}\"") &&
          !File.ReadAllText(Path.Combine(dirs[2], "options.txt")).Contains(C10n), "C: the new Cool Pack is switched on in place of the old one");
    Check(svc.Trash.Entries.Count(e => e.Reason == "updated") == 6, "the 6 old versions are in the InstanceSync trash (reason: update)");
    var updRun = svc.Journal.Runs.First();

    // 2) B's game is closed: the updates are done there now
    svc.RunningOverride = () => new HashSet<string>();
    svc.RefreshRunning();
    var r2 = svc.RunNow();
    Show($"B's game closed, sync: {Changes(r2)}");
    Check(Names(1) == $"{C11} | {F2} | {M11}" && File.ReadAllBytes(RP(1, C11)).SequenceEqual(File.ReadAllBytes(RP(0, C11))),
        "B (same Minecraft version as A) gets A's new files once its game is closed");
    Check(File.ReadAllText(Path.Combine(dirs[1], "options.txt")).Contains($"[\"vanilla\",\"file/{C11}\",\"file/{M11}\"]"),
        "B: the new versions are switched on where the old ones were, in the same order");
    var r3 = svc.RunNow();
    Check(r3.All(r => !r.HasChanges && r.Failed == 0), "the next sync copies, replaces and deletes nothing");
    var st = SyncState.Load(AppPaths.StateFile).Items.Values.First(v => v.Base.ContainsKey(PathUtil.RelKey(C11)));
    Check(st.Updates.Count == 0, "no update is left waiting");

    // 3) a step back in A (an older version) is not passed on
    File.Delete(RP(0, C11)); Put(0, C10, t0.AddHours(3));
    var r4 = svc.RunNow();
    Show($"A goes back to Cool Pack 1.0, sync: {Changes(r4)}");
    Check(Names(0).Contains(C10) && Names(1).Contains(C11) && Names(2).Contains(C11n) && Names(3).Contains(C11) && r4.All(r => r.Deletes == 0 && r.Replaced == 0),
        "an older version is no update: the others keep 1.1, nothing deleted or replaced");
    Check(svc.RunNow().All(r => !r.HasChanges), "and 1.1 does not come back into A, the next sync does nothing");
    File.Delete(RP(0, C10)); Put(0, C11, t0.AddHours(4));
    Check(svc.RunNow().All(r => r.Deletes == 0 && r.Replaced == 0) && Names(2).Contains(C11n), "A back on 1.1: everyone has it already");

    // 4) a pack for another Minecraft version (copied by an older InstanceSync) is swapped during the sync
    Put(0, G1, t0.AddHours(5)); Put(2, G1, t0.AddHours(5));
    var r5 = svc.RunNow();
    Show($"Glow for 1.21.11 in A and in C (26.3), sync: {Changes(r5)}");
    Check(Names(2).Contains(G1n) && !Names(2).Contains(G1) && Names(1).Contains(G1) && Names(3).Contains(G1) && Names(0).Contains(G1),
        "C's Glow for 1.21.11 is swapped for the one for 26.3; A, B and D have the 1.21.11 one");
    Check(svc.RunNow().All(r => !r.HasChanges), "the next sync does nothing (the 1.21.11 Glow does not come back into C)");
    // C updates its Glow (only for 26.3): A and B (1.21.11) have no such update, D played 1.21.11 last
    const string G2n = "Glow 2.1 - 26.3.zip";
    Publish("glow", "g2n", G2n, ["26.3"], t0.AddDays(-1));
    File.Delete(RP(2, G1n)); Put(2, G2n, t0.AddHours(6));
    var r5b = svc.RunNow();
    Show($"C updates Glow to 2.1 (only for 26.3), sync: {Changes(r5b)}");
    Check(Names(2).Contains(G2n) && new[] { 0, 1, 3 }.All(i => Names(i).Contains(G1) && !Names(i).Contains("2.1")) && r5b.All(r => r.Deletes == 0 && r.Replaced == 0),
        "an update only for 26.3 does not go to A, B or D (D played 1.21.11 last): they keep Glow 2.0 for 1.21.11");
    Check(svc.RunNow().All(r => !r.HasChanges), "and nothing happens at the next sync");

    // 5) taking the pack out of A still takes it out everywhere (C's own version for 26.3 too)
    File.Delete(RP(0, C11));
    var r6 = svc.RunNow();
    Show($"Cool Pack deleted in A, sync: {Changes(r6)}");
    Check(Enumerable.Range(0, 4).All(i => !Names(i).Contains("Cool Pack")), "Cool Pack is gone from every instance");

    // 6) the update run can be taken back
    svc.Undo([updRun]);
    Check(Names(2).Contains(C10n) && Names(2).Contains(F1) && Names(2).Contains(M10) && !Names(2).Contains(M11) &&
          File.ReadAllText(Path.Combine(dirs[2], "options.txt")).Contains($"\"file/{C10n}\""),
        "undo of the update run: C has its old versions back, switched on like before");
    Environment.SetEnvironmentVariable("INSTANCESYNC_MODRINTH_FAKE", null);
}

Console.WriteLine("\n[8] Helpers");
{
    var gd = RunningDetector.ExtractGameDir("\"C:\\Java\\javaw.exe\" -Xmx4G -cp a.jar net.minecraft.client.main.Main --username Steve --gameDir \"C:\\Users\\x\\AppData\\Roaming\\ModrinthApp\\profiles\\My Pack\" --assetsDir C:\\assets");
    Check(gd == @"C:\Users\x\AppData\Roaming\ModrinthApp\profiles\My Pack", "game folder read from a command line");
    Check(RunningDetector.ExtractGameDir("javaw.exe -cp x Main --gameDir .") == null, "relative game folder ignored");
    Check(RunningDetector.ExtractGameDir("java.exe \"-Duser.dir=C:\\L\\instances\\u1\\overlay\" -cp x Main") == @"C:\L\instances\u1\overlay", "LabyMod working folder read from -Duser.dir");
    var fakeDirs = new SystemDirs(@"C:\Fake\Roaming", @"C:\Fake\Local", @"C:\Fake");
    var running = new HashSet<string> { PathUtil.Key(@"C:\Fake\Roaming\LabyMod\instances\u1\overlay") };
    RunningDetector.AddSharedFolders(running, fakeDirs);
    Check(running.Contains(PathUtil.Key(@"C:\Fake\Roaming\.minecraft")), "running LabyMod game marks .minecraft as busy");
    var c = new NbtCompound();
    c["s"] = NbtValue.Str("nul\0char ünï 𝄞");
    c["l"] = new NbtValue(NbtType.LongArray, new long[] { long.MinValue, 42 });
    c["d"] = new NbtValue(NbtType.Double, 3.25);
    var back = NbtIO.Read(NbtIO.Write(c, gzip: true), out _);
    Check(back.GetString("s") == "nul\0char ünï 𝄞" && ((long[])((NbtValue)back["l"]!).Value)[0] == long.MinValue && (double)((NbtValue)back["d"]!).Value == 3.25,
        "NBT round trip (gzip, modified UTF-8, arrays)");
    Check(OptionCategories.Categorize("key_key.attack") == "keys" && OptionCategories.Categorize("soundCategory_music") == "sound" &&
          OptionCategories.Categorize("version") == null && OptionCategories.Categorize("fov") == "video", "option categories");
    Check(FolderRules.IsForbidden("mods") && FolderRules.IsForbidden("mods/sub") && !FolderRules.IsForbidden("kubejs"), "mods folder can never be synced");
}

Console.WriteLine();
Console.ForegroundColor = failures == 0 ? ConsoleColor.Green : ConsoleColor.Red;
Console.WriteLine(failures == 0 ? $"ALL {passes} CHECKS PASSED" : $"{failures} FAILED, {passes} passed");
Console.ResetColor();
return failures == 0 ? 0 : 1;
