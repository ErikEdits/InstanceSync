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
    // A conflict so the trash has something: same schematic name, different content.
    W(Path.Combine(mr, "OPSUCHT (6)", "schematics", "Basis.litematic"), "old base", 400);
    W(Path.Combine(mr, "OPSUCHT (4)", "schematics", "Basis.litematic"), "new base v2", 20);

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

// =================================================================================================== 8 small helpers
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
