namespace InstanceSync.Core;

/// <summary>
/// Runs in the background: watches the selected instances, syncs changes a moment after they happen,
/// waits with servers/options/worlds until the game is closed, records every change and keeps a log.
/// </summary>
public sealed class SyncService : IDisposable
{
    readonly object _lock = new();     // config, instances, running set, held list, log
    readonly object _runLock = new();  // only one sync (or undo) at a time; protects the state
    AppConfig _config;
    readonly SyncState _state;
    List<Instance> _instances = [];
    HashSet<string> _running = new(StringComparer.Ordinal);
    readonly Dictionary<string, HeldDeletion> _held = new();
    readonly Dictionary<string, string> _space = new(StringComparer.Ordinal);                // state key → "not enough space" text
    readonly HashSet<string> _allowMass = new();
    readonly Dictionary<string, DateTime> _notices = new(StringComparer.Ordinal);            // messages already shown
    readonly Dictionary<string, HashSet<string>> _waitingItems = new(StringComparer.Ordinal); // instance id → items to redo when it closes
    readonly Dictionary<string, (DateTime Due, string Trigger)> _due = new();
    readonly Dictionary<string, BigItem> _big = new(StringComparer.Ordinal);                 // state key → copies waiting for an OK
    List<DupGroup> _dups = [];
    int _modrinthDead;
    readonly AutoResetEvent _wake = new(false);
    readonly List<FileSystemWatcher> _watchers = [];
    readonly List<LogEntry> _log = [];
    CancellationTokenSource _runCts = new();
    Thread? _worker;
    Timer? _pollTimer;
    volatile bool _stopped;
    int _pollCount;
    DateTime _lastFolders = DateTime.UtcNow, _lastWorlds = DateTime.UtcNow, _lastRescan = DateTime.UtcNow, _lastPurge = DateTime.MinValue;

    public const string All = "*";

    // What started a run, most important first (shown in the history).
    static readonly string[] TriggerOrder = ["manual", "bigOk", "setup", "resume", "held", "gameClosed", "change", "start", "periodic"];

    /// <summary>Runs the user started directly. They copy everything at once, the others ask before a big copy.</summary>
    static readonly HashSet<string> UserTriggers = ["manual", "bigOk", "setup"];

    public SyncService(AppConfig config)
    {
        _config = config.Clone();
        _state = SyncState.Load(AppPaths.StateFile);
        Trash = new Trash();
        Journal = new Journal();
        Loc.I.Language = _config.Language;
        PackFormats.JarFolders = () => PackFormats.DefaultJarFolders(SystemDirs.Current());
        PackFormats.Reset();
        Modrinth = new PackLookup(ModrinthApis.Create(), Path.Combine(AppPaths.Home, "modrinth-cache.json"));
    }

    /// <summary>Asks Modrinth which pack version fits which Minecraft version (tests put in a fake).</summary>
    public PackLookup Modrinth { get; set; }

    public Trash Trash { get; }
    public Journal Journal { get; }
    public event Action<LogEntry>? Logged;
    public event Action? Changed;
    /// <summary>After every run (for the Windows notifications).</summary>
    public event Action<RunSummary>? RunFinished;

    /// <summary>Tests replace the process scan with a fixed set of running game folders.</summary>
    public Func<HashSet<string>>? RunningOverride { get; set; }
    /// <summary>Tests replace the free space of the drives.</summary>
    public Func<string, long>? FreeSpaceOverride { get; set; }
    /// <summary>Tests switch off the latest.log check.</summary>
    public bool UseLogFallback { get; set; } = true;

    public AppConfig Config { get { lock (_lock) return _config.Clone(); } }
    public IReadOnlyList<Instance> Instances { get { lock (_lock) return _instances.ToList(); } }
    public IReadOnlyList<HeldDeletion> Held { get { lock (_lock) return _held.Values.ToList(); } }
    public IReadOnlyList<string> SpaceProblems { get { lock (_lock) return _space.Values.ToList(); } }
    /// <summary>Copies a background run did not start because they are big; null if nothing waits.</summary>
    public BigWait? BigWaiting
    {
        get
        {
            lock (_lock)
                return _big.Count == 0 ? null : new BigWait(_big.Values.Sum(b => b.Bytes), _big.Values.Sum(b => b.Files), _big.Values.Select(b => b.Item).Distinct().ToList());
        }
    }
    /// <summary>Instances that hold several versions of one pack (without the ones the user chose to keep).</summary>
    public IReadOnlyList<DupGroup> Duplicates { get { lock (_lock) return _dups.ToList(); } }
    /// <summary>Records of vanished pack files in the Modrinth App database (they can block Modrinth updates).</summary>
    public int ModrinthDead { get { lock (_lock) return _modrinthDead; } }
    public IReadOnlyList<LogEntry> RecentLog { get { lock (_lock) return _log.ToList(); } }
    public bool IsInstanceRunning(Instance i) { lock (_lock) return _running.Contains(i.Id); }
    public DateTime? LastSync { get; private set; }
    public bool Busy { get; private set; }
    /// <summary>Live numbers of the run (or undo) in progress, null when idle.</summary>
    public RunProgress? Progress { get; private set; }

    long Free(string path) => FreeSpaceOverride?.Invoke(path) ?? PathUtil.FreeSpace(path);

    // ------------------------------------------------------------------------------------------- lifecycle

    public void Start()
    {
        Rescan();
        UpdateRunning(raise: false);
        RebuildWatchers();
        var cfg = Config;
        Log(LogLevel.Info, Loc.T("log.started", SelectedInstances(cfg).Count, cfg.ActiveItems().Count));
        Task.Run(RefreshDuplicates); // reads packs and the Modrinth database: not on the window's thread
        PurgeTrash();
        Queue(All, 1500, "start");
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "InstanceSync worker" };
        _worker.Start();
        _pollTimer = new Timer(_ => Poll(), null, 3000, 3000);
    }

    public void Dispose()
    {
        _stopped = true;
        _runCts.Cancel();
        _pollTimer?.Dispose();
        _wake.Set();
        lock (_watchers)
        {
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
        }
        _worker?.Join(TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------------------------------- public actions

    public void Rescan()
    {
        AppConfig cfg = Config;
        var list = LauncherScanner.Scan(SystemDirs.Current(), cfg.CustomInstanceDirs);
        lock (_lock) _instances = list;
        Changed?.Invoke();
    }

    /// <summary>Saves a new setup (instances / items) and syncs right away.</summary>
    public void ApplyConfig(AppConfig cfg)
    {
        var setupChanged = false;
        lock (_lock)
        {
            setupChanged = !_config.SameSyncSetup(cfg) || !_config.CustomInstanceDirs.SequenceEqual(cfg.CustomInstanceDirs);
            _config = cfg.Clone();
            _config.Save();
        }
        Loc.I.Language = cfg.Language;
        if (setupChanged)
        {
            lock (_lock) { _space.Clear(); _big.Clear(); }
            Rescan();
            RebuildWatchers();
            Log(LogLevel.Info, Loc.T("log.setupSaved", SelectedInstances(cfg).Count, cfg.ActiveItems().Count));
            Queue(All, 200, "setup");
            RefreshDuplicates();
        }
        Changed?.Invoke();
    }

    /// <summary>The user said yes to the big copy that waits.</summary>
    public void ApproveBig()
    {
        var big = BigWaiting;
        if (big == null) return;
        lock (_lock) _big.Clear();
        Log(LogLevel.Info, Loc.T("log.bigApproved", PathUtil.FormatBytes(big.Bytes)));
        Queue(All, 0, "bigOk");
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------------------------------- double pack versions

    /// <summary>Looks again for instances with several versions of one pack.</summary>
    public void RefreshDuplicates()
    {
        var cfg = Config;
        var keep = cfg.KeepDuplicates.ToHashSet(StringComparer.Ordinal);
        List<DupGroup> found;
        try { found = PackCleanup.Find(SelectedInstances(cfg)).Where(g => !keep.Contains(g.Key)).ToList(); }
        catch (Exception ex) { Log(LogLevel.Warn, ex.Message); return; }
        bool changed;
        lock (_lock)
        {
            changed = found.Count != _dups.Count || found.Zip(_dups).Any(p => p.First.Key != p.Second.Key || p.First.Files.Count != p.Second.Files.Count);
            _dups = found;
        }
        if (changed) Changed?.Invoke();
        RefreshModrinth();
    }

    // ------------------------------------------------------------------------------------------- Modrinth App database

    /// <summary>Counts the records of vanished pack files in the Modrinth App database.</summary>
    public void RefreshModrinth()
    {
        int n;
        try { n = ModrinthDb.FindDead(Instances).Count; }
        catch { return; }
        bool changed;
        lock (_lock) { changed = n != _modrinthDead; _modrinthDead = n; }
        if (changed) Changed?.Invoke();
    }

    public List<ModrinthDeadRow> FindModrinthDead() => ModrinthDb.FindDead(Instances);

    /// <summary>
    /// Removes the records of vanished pack files from the Modrinth App database, in every Modrinth instance.
    /// Only while the Modrinth App is closed; what is removed is kept as JSON in the backups folder.
    /// </summary>
    public ModrinthFixResult RepairModrinth()
    {
        ModrinthFixResult res;
        lock (_runLock)
        {
            if (ModrinthDb.AppRunning())
            {
                res = new ModrinthFixResult();
                res.Errors.Add(Loc.T("modrinth.running"));
                return res;
            }
            res = ModrinthDb.RemoveDead(ModrinthDb.FindDead(Instances), ModrinthBackupDir);
            lock (_lock) _state.ModrinthGone.Clear();
            _state.Save(AppPaths.StateFile);
        }
        foreach (var e in res.Errors) Log(LogLevel.Warn, Loc.T("log.modrinthFailed", e));
        if (res.Removed > 0)
            Log(LogLevel.Success, Loc.T("log.modrinthFixed", res.Removed,
                string.Join(", ", res.PerInstance.OrderByDescending(p => p.Value).Select(p => $"{p.Key} ({p.Value})"))));
        RefreshModrinth();
        Changed?.Invoke();
        return res;
    }

    static string ModrinthBackupDir => Path.Combine(AppPaths.BackupDir, "modrinth");

    /// <summary>Remembers a pack file InstanceSync took out of a Modrinth instance, for <see cref="TidyModrinth"/>.</summary>
    void NoteRemoved(Instance inst, string relFromGameDir)
    {
        if (!ModrinthDb.Tracks(inst, relFromGameDir)) return;
        var rel = relFromGameDir.Replace('\\', '/').ToLowerInvariant();
        lock (_lock)
        {
            if (!_state.ModrinthGone.TryGetValue(inst.Id, out var list)) _state.ModrinthGone[inst.Id] = list = [];
            if (!list.Contains(rel)) list.Add(rel);
        }
    }

    /// <summary>
    /// Removes the Modrinth App records of pack files InstanceSync took out, so a later update in the Modrinth App
    /// does not fail with "the updated filename belongs to another content item". Waits while the app is open.
    /// </summary>
    void TidyModrinth(RunWriter? writer)
    {
        Dictionary<string, HashSet<string>> gone;
        lock (_lock)
        {
            if (_state.ModrinthGone.Count == 0) return;
            gone = _state.ModrinthGone.ToDictionary(kv => kv.Key, kv => kv.Value.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        }
        if (ModrinthDb.AppRunning())
        {
            var n = gone.Values.Sum(v => v.Count);
            if (FirstNotice("modrinthWait|" + n)) Log(LogLevel.Info, Loc.T("log.modrinthWait", n));
            return;
        }
        var rows = ModrinthDb.FindDead(Instances, (i, rel) => gone.TryGetValue(i.Id, out var set) && set.Contains(rel));
        var res = ModrinthDb.RemoveDead(rows, ModrinthBackupDir);
        if (res.Errors.Count > 0)
        {
            foreach (var e in res.Errors) Log(LogLevel.Warn, Loc.T("log.modrinthFailed", e));
            return; // try again after the next run
        }
        lock (_lock) _state.ModrinthGone.Clear();
        if (res.Removed > 0)
        {
            var text = Loc.T("log.modrinthTidy", res.Removed, string.Join(", ", res.PerInstance.Keys));
            writer?.Note(text, error: false);
            Log(LogLevel.Info, text);
        }
    }

    /// <summary>
    /// Moves these old pack versions to the tool trash. Only in their own instance: the sync forgets them there,
    /// so the other instances keep their copies (and the one-version rule does not bring them back).
    /// </summary>
    public (int Done, long Bytes, List<string> Errors) RemoveDuplicates(IEnumerable<DupFile> files)
    {
        var done = 0;
        long bytes = 0;
        var errors = new List<string>();
        lock (_runLock)
        {
            var cfg = Config;
            var list = files.ToList();
            using var writer = Journal.Begin("cleanup", FreeSpaces(list.Select(f => f.Instance).DistinctBy(i => i.Id)));
            foreach (var f in list)
            {
                var item = f.Folder == "shaderpacks" ? SyncItemDef.ShaderPacks : SyncItemDef.ResourcePacks;
                var shown = Path.Combine(f.Folder, f.Name);
                try
                {
                    var e = Trash.Put(f.Path, f.Instance, item.Id, shown, "oldVersion");
                    var top = PathUtil.RelKey(f.Name);
                    var stateKey = item.StateKey(item.Paths[0]);
                    var jop = new JournalOp
                    {
                        Type = JournalOpType.Delete, Item = item.Id, StateKey = stateKey, Key = top, Instance = f.Instance.Name,
                        Path = f.Path, Rel = shown, Size = f.Size, TrashId = e.Id,
                    };
                    writer.Add(jop, f.Instance.Id);
                    NoteRemoved(f.Instance, shown);
                    // forget it only for this instance (and instances in the same folder)
                    if (_state.Items.TryGetValue(stateKey, out var st))
                    {
                        var phys = PathUtil.PhysicalKey(f.Instance.GameDir);
                        foreach (var inst in Instances.Where(i => i.Id == f.Instance.Id || PathUtil.PhysicalKey(i.GameDir) == phys))
                            if (st.Seen.TryGetValue(inst.Id, out var seen))
                                foreach (var k in seen.Keys.Where(k => k == top || k.StartsWith(top + "/", StringComparison.Ordinal)).ToList())
                                    seen.Remove(k);
                    }
                    done++;
                    bytes += f.Size;
                    Log(LogLevel.Success, Loc.T("log.dupRemoved", shown, f.Instance.Name));
                }
                catch (Exception ex)
                {
                    var text = Loc.T("log.dupFailed", shown, f.Instance.Name, ex.Message);
                    errors.Add(text);
                    writer.Note(text, error: true);
                    Log(LogLevel.Warn, text);
                }
            }
            TidyModrinth(writer);
            _state.Save(AppPaths.StateFile);
            writer.Finish("done", 0, FreeSpaces(list.Select(f => f.Instance).DistinctBy(i => i.Id)));
        }
        RefreshDuplicates();
        Changed?.Invoke();
        return (done, bytes, errors);
    }

    /// <summary>Packs from Modrinth made for another Minecraft version than their instance (asks Modrinth).</summary>
    public WrongScan FindWrongVersions(Action<int, int>? progress = null)
    {
        var cfg = Config;
        Modrinth.BeginRun();
        var res = PackCleanup.FindWrong(SelectedInstances(cfg), Modrinth, progress);
        Modrinth.Save();
        return res;
    }

    /// <summary>
    /// Replaces packs made for another Minecraft version by the version for the instance's Minecraft version: the new
    /// file comes from Modrinth (checked against its hashes), the old one goes to the trash, a pack that was switched on
    /// stays switched on. Only in that instance; the others keep theirs. Recorded as one clean-up that can be undone.
    /// </summary>
    public (int Done, List<string> Errors) ReplaceWrong(IEnumerable<WrongPack> packs)
    {
        var done = 0;
        var errors = new List<string>();
        lock (_runLock)
        {
            var list = packs.Where(p => p.Fit != null).ToList();
            var cfg = Config;
            var selected = SelectedInstances(cfg);
            using var writer = Journal.Begin("cleanup", FreeSpaces(list.Select(p => p.Instance).DistinctBy(i => i.Id)));
            foreach (var p in list)
            {
                var fit = p.Fit!;
                var item = p.Folder == "shaderpacks" ? SyncItemDef.ShaderPacks : SyncItemDef.ResourcePacks;
                var stateKey = item.StateKey(item.Paths[0]);
                var oldShown = Path.Combine(p.Folder, p.Name);
                var root = Path.GetDirectoryName(p.Path)!;
                bool Same(string x) => File.Exists(x) && new FileInfo(x).Length == fit.File.Size && Modrinth.Sha1(x) == fit.File.Sha1;
                // another version of the pack under the same name (here or in another instance): the new one gets the
                // Minecraft version in its name, so the sync can tell the two apart
                var name = p.NewName ?? fit.File.FileName;
                if (PathUtil.RelKey(name) == PathUtil.RelKey(p.Name) ||
                    selected.Any(i => File.Exists(Path.Combine(i.GameDir, p.Folder, name)) && !Same(Path.Combine(i.GameDir, p.Folder, name))))
                    name = PackCleanup.VersionedName(name, p.Instance.McVersion);
                var newShown = Path.Combine(p.Folder, name);
                var dst = Path.Combine(root, name);
                var tmp = dst + ".isync-tmp";
                TrashEntry? trashed = null;
                try
                {
                    if (IsInstanceRunning(p.Instance)) throw new IOException(Loc.T("log.wrongRunning"));
                    if (Path.GetFileName(name) != name || File.Exists(dst)) throw new IOException(Loc.T("log.downloadExists"));
                    // the same file in another instance: no download
                    var local = selected.SelectMany(i => new[] { Path.Combine(i.GameDir, p.Folder, fit.File.FileName), Path.Combine(i.GameDir, p.Folder, name) })
                        .FirstOrDefault(Same);
                    if (local != null) File.Copy(local, tmp, overwrite: true);
                    else Modrinth.Api.Download(fit.File, tmp);
                    if (new FileInfo(tmp).Length != fit.File.Size || !ModrinthApis.Sha1Of(tmp).Equals(fit.File.Sha1, StringComparison.OrdinalIgnoreCase) ||
                        (fit.File.Sha512 != null && !ModrinthApis.Sha512Of(tmp).Equals(fit.File.Sha512, StringComparison.OrdinalIgnoreCase)))
                        throw new IOException(Loc.T("log.downloadBad"));
                    var when = local != null ? File.GetLastWriteTimeUtc(local) : fit.Published;
                    File.SetLastWriteTimeUtc(tmp, when);

                    trashed = Trash.Put(p.Path, p.Instance, item.Id, oldShown, "otherMc");
                    try { File.Move(tmp, dst); }
                    catch
                    {
                        Trash.Restore(trashed);
                        trashed = null;
                        throw;
                    }
                    writer.Add(new JournalOp
                    {
                        Type = JournalOpType.Delete, Item = item.Id, StateKey = stateKey, Key = PathUtil.RelKey(p.Name), Instance = p.Instance.Name,
                        Path = p.Path, Rel = oldShown, Size = p.Size, TrashId = trashed.Id,
                    }, p.Instance.Id);
                    writer.Add(new JournalOp
                    {
                        Type = JournalOpType.Copy, Item = item.Id, StateKey = stateKey, Key = PathUtil.RelKey(name), Instance = p.Instance.Name,
                        Path = dst, Rel = newShown, From = "Modrinth", Size = fit.File.Size, Mtime = when.Ticks,
                    }, p.Instance.Id);
                    NoteRemoved(p.Instance, oldShown);

                    // the old version only leaves this instance; the new one stays here and stands for the old one
                    var st = _state.For(stateKey);
                    var oldKey = PathUtil.RelKey(p.Name);
                    var phys = PathUtil.PhysicalKey(p.Instance.GameDir);
                    foreach (var inst in Instances.Where(i => i.Id == p.Instance.Id || PathUtil.PhysicalKey(i.GameDir) == phys))
                    {
                        if (st.Seen.TryGetValue(inst.Id, out var seen)) seen.Remove(oldKey);
                        // a version loaded earlier passes on what it stood for (else its going would delete that)
                        var olds = new List<string> { oldKey };
                        olds.AddRange(ItemSync.TakeOrigins(st, inst.Id, oldKey));
                        if (!st.Variants.TryGetValue(inst.Id, out var vars)) st.Variants[inst.Id] = vars = new Dictionary<string, List<string>>();
                        vars[PathUtil.RelKey(name)] = olds.Distinct(StringComparer.Ordinal).ToList();
                    }

                    // switched on in the game: the new version is switched on instead
                    if (p.Active)
                        foreach (var (file, text) in PackCleanup.SwitchActive(p.Instance.GameDir, p.Folder, p.Name, name))
                        {
                            var data = new System.Text.UTF8Encoding(false).GetBytes(text);
                            var jop = new JournalOp
                            {
                                Type = JournalOpType.FileWrite, Item = item.Id, StateKey = "cleanup|" + Path.GetFileName(file), Key = "",
                                Instance = p.Instance.Name, Path = file, Rel = Path.GetFileName(file),
                                Backup = writer.KeepCopy(file), OldSize = new FileInfo(file).Length,
                            };
                            PathUtil.AtomicWriteBytes(file, data);
                            jop.Size = data.Length;
                            jop.Fingerprint = Journal.Sha(data);
                            writer.Add(jop, p.Instance.Id);
                        }
                    done++;
                    Log(LogLevel.Success, Loc.T("log.wrongReplaced", oldShown, p.Instance.Name, name, p.Instance.McVersion ?? "?"));
                }
                catch (Exception ex)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                    var text = Loc.T("log.wrongFailed", oldShown, p.Instance.Name, ex.Message);
                    errors.Add(text);
                    writer.Note(text, error: true);
                    Log(LogLevel.Warn, text);
                }
            }
            TidyModrinth(writer);
            _state.Save(AppPaths.StateFile);
            Modrinth.Save();
            writer.Finish("done", 0, FreeSpaces(list.Select(p => p.Instance).DistinctBy(i => i.Id)));
        }
        RefreshDuplicates();
        Changed?.Invoke();
        return (done, errors);
    }

    /// <summary>"Keep these versions": no banner for this pack in this instance any more.</summary>
    public void KeepDuplicates(DupGroup g)
    {
        var cfg = Config;
        if (!cfg.KeepDuplicates.Contains(g.Key)) cfg.KeepDuplicates.Add(g.Key);
        lock (_lock) { _config = cfg; _config.Save(); }
        RefreshDuplicates();
        Changed?.Invoke();
    }

    public void SyncNow() => Queue(All, 0, "manual");

    /// <summary>Checks right now which instances are running (normally done every 3 seconds).</summary>
    public void RefreshRunning() => UpdateRunning(raise: true);

    /// <summary>Pausing also stops a run that is going on, right after the file it is working on.</summary>
    public void SetPaused(bool paused)
    {
        var cfg = Config;
        if (cfg.Paused == paused)
        {
            if (paused) _runCts.Cancel();
            return;
        }
        cfg.Paused = paused;
        lock (_lock) { _config = cfg; _config.Save(); }
        if (paused)
        {
            _runCts.Cancel();
            Log(LogLevel.Info, Loc.T(Busy ? "log.pausedStop" : "log.paused"));
        }
        else
        {
            Log(LogLevel.Info, Loc.T("log.resumed"));
            Queue(All, 0, "resume");
        }
        Changed?.Invoke();
    }

    /// <summary>Answers the "many files suddenly gone" question.</summary>
    public void ResolveHeld(HeldDeletion h, bool deleteEverywhere)
    {
        lock (_runLock)
        {
            if (deleteEverywhere) _allowMass.Add(h.StateKey + "|" + h.Instance.Id);
            else
            {
                var st = _state.For(h.StateKey);
                if (st.Seen.TryGetValue(h.Instance.Id, out var seen))
                    foreach (var k in h.Keys) seen.Remove(k);
                _state.Save(AppPaths.StateFile);
            }
            lock (_lock) _held.Remove(h.StateKey + "|" + h.Instance.Id);
        }
        Log(LogLevel.Info, Loc.T(deleteEverywhere ? "log.heldDelete" : "log.heldRestore", h.Instance.Name));
        Queue(h.StateKey.Split('|')[0], 0, "held");
        Changed?.Invoke();
    }

    /// <summary>What would happen with this setup, without changing anything.</summary>
    public List<ItemResult> Preview(AppConfig cfg)
    {
        lock (_runLock)
        {
            var ctx = new SyncContext
            {
                State = _state.DeepClone(),
                Trash = Trash,
                DryRun = true,
                IsRunning = IsInstanceRunning,
                FreeSpace = Free,
                MatchMc = cfg.PacksMatchVersion,
                OwnPacksAnyVersion = cfg.OwnPacksAnyVersion,
                PackUpdates = cfg.PackUpdates,
                FixWrongPacks = cfg.FixWrongPacks,
                Modrinth = Modrinth,
            };
            Modrinth.BeginRun();
            var instances = SelectedInstances(cfg);
            var results = new List<ItemResult>();
            if (instances.Count < 2) return results;
            foreach (var item in cfg.ActiveItems())
                results.AddRange(ItemSync.Run(ctx, item, instances, cfg));
            Modrinth.Save();
            return results;
        }
    }

    /// <summary>Free space per drive of these instances ("C:" → bytes).</summary>
    public Dictionary<string, long> FreeSpaces(IEnumerable<Instance> instances)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in instances)
        {
            var drive = PathUtil.DriveOf(i.GameDir);
            if (map.ContainsKey(drive)) continue;
            var free = Free(drive + "\\");
            if (free != long.MaxValue) map[drive] = free;
        }
        return map;
    }

    /// <summary>Runs a sync now on the calling thread. <paramref name="itemIds"/> null = all enabled items.</summary>
    public List<ItemResult> RunNow(IEnumerable<string>? itemIds = null, string trigger = "manual")
    {
        var results = new List<ItemResult>();
        lock (_runLock)
        {
            if (_runCts.IsCancellationRequested && !_stopped) _runCts = new CancellationTokenSource(); // before reading "paused"
            var cfg = Config;
            if (cfg.Paused) return results;
            var instances = SelectedInstances(cfg);
            var wanted = itemIds?.ToHashSet();
            var items = cfg.ActiveItems().Where(i => wanted == null || wanted.Contains(All) || wanted.Contains(i.Id)).ToList();
            if (items.Count == 0 || instances.Count < 2) return results;

            var progress = new RunProgress { Steps = items.Count };
            Progress = progress;
            Busy = true;
            Changed?.Invoke();
            var writer = Journal.Begin(trigger, FreeSpaces(instances));
            var stopped = false;
            var itemErrors = 0;
            try
            {
                var ctx = new SyncContext
                {
                    State = _state,
                    Trash = Trash,
                    IsRunning = IsInstanceRunning,
                    AllowMassDelete = (sk, id) => _allowMass.Contains(sk + "|" + id),
                    Log = Log,
                    FirstNotice = FirstNotice,
                    Journal = writer,
                    Progress = progress,
                    Cancel = _runCts.Token,
                    FreeSpace = Free,
                    BigLimit = UserTriggers.Contains(trigger) || cfg.ConfirmAboveMb <= 0 ? long.MaxValue : cfg.ConfirmAboveMb * 1024L * 1024L,
                    Removed = NoteRemoved,
                    MatchMc = cfg.PacksMatchVersion,
                    OwnPacksAnyVersion = cfg.OwnPacksAnyVersion,
                    PackUpdates = cfg.PackUpdates,
                    FixWrongPacks = cfg.FixWrongPacks,
                    Modrinth = Modrinth,
                };
                Modrinth.BeginRun();
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (ctx.Stopping) { stopped = true; break; }
                    progress.Step = i + 1;
                    progress.BeginItem(ItemSync.ItemName(item), 0, 0);
                    List<ItemResult> itemResults;
                    try { itemResults = ItemSync.Run(ctx, item, instances, cfg); }
                    catch (Exception ex)
                    {
                        var text = Loc.T("log.itemError", ItemSync.ItemName(item), ex.Message);
                        writer.Note(text, error: true);
                        Log(LogLevel.Error, text);
                        itemErrors++;
                        continue;
                    }
                    foreach (var r in itemResults)
                    {
                        results.Add(r);
                        UpdateHeld(r);
                        _allowMass.RemoveWhere(x => x.StartsWith(r.StateKey + "|", StringComparison.Ordinal));
                        Report(r);
                        lock (_lock)
                        {
                            if (r.NoSpace != null) _space[r.StateKey] = r.NoSpace; else _space.Remove(r.StateKey);
                            if (r.BigWaiting > 0) _big[r.StateKey] = new BigItem(r.BigWaiting, r.BigWaitingFiles, ItemSync.ItemName(r.Item));
                            else if (!r.Stopped) _big.Remove(r.StateKey);
                            foreach (var id in r.InUse.Keys)
                            {
                                if (!_waitingItems.TryGetValue(id, out var set)) _waitingItems[id] = set = new(StringComparer.Ordinal);
                                set.Add(r.Item.Id);
                            }
                        }
                        if (r.Stopped) stopped = true;
                    }
                    _state.Save(AppPaths.StateFile); // after every item, so a stop or crash keeps what is done
                }
                if (ctx.Halted) stopped = true;
                Modrinth.Save();
                try { TidyModrinth(writer); }
                catch (Exception ex) { Log(LogLevel.Warn, Loc.T("log.modrinthFailed", ex.Message)); }
                _state.Save(AppPaths.StateFile);
                LastSync = DateTime.Now;
            }
            finally
            {
                writer.Finish(stopped ? "stopped" : "done", results.Sum(r => r.Waiting), FreeSpaces(instances));
                writer.Dispose();
                if (stopped && writer.Run != null) Log(LogLevel.Warn, Loc.T("log.runStopped"));
                Busy = false;
                Progress = null;
            }
            var big = BigWaiting;
            if (big != null && FirstNotice("big|" + big.Bytes))
                Log(LogLevel.Warn, Loc.T("log.bigWaiting", PathUtil.FormatBytes(big.Bytes), big.Files, string.Join(", ", big.Items)));
            if (items.Any(i => i.Id is "resourcepacks" or "shaderpacks")) RefreshDuplicates();
            RunFinished?.Invoke(new RunSummary(trigger, results.Sum(r => r.Copies), results.Sum(r => r.Deletes), results.Sum(r => r.Replaced),
                results.Sum(r => r.Failed) + itemErrors, results.Sum(r => r.Bytes),
                results.Where(r => r.Copies + r.Deletes + r.Replaced > 0).Select(r => ItemSync.ItemName(r.Item)).Distinct().ToList(), stopped));
        }
        Changed?.Invoke();
        return results;
    }

    /// <summary>Names of running instances that these runs changed (they must be closed before undoing).</summary>
    public List<string> RunningAmong(IEnumerable<RunRecord> runs)
    {
        var ids = runs.SelectMany(r => r.InstanceIds).ToHashSet(StringComparer.Ordinal);
        lock (_lock) return _instances.Where(i => ids.Contains(i.Id) && _running.Contains(i.Id)).Select(i => i.Name).Distinct().ToList();
    }

    /// <summary>
    /// Takes back these runs, newest first, and pauses the sync so it does not copy everything again right away.
    /// What was taken back is forgotten by the sync, so nothing that came back is deleted elsewhere later.
    /// </summary>
    public UndoResult Undo(IEnumerable<RunRecord> runs)
    {
        SetPaused(true);
        var total = new UndoResult();
        lock (_runLock)
        {
            var progress = new RunProgress { Undo = true, Steps = 1 };
            Progress = progress;
            Busy = true;
            Changed?.Invoke();
            try
            {
                var list = runs.Where(r => r.CanUndo).OrderByDescending(r => r.Start).ToList();
                progress.Steps = list.Count;
                for (int i = 0; i < list.Count; i++)
                {
                    progress.Step = i + 1;
                    total.Add(Journal.UndoRun(list[i], Trash, progress));
                }
                foreach (var (sk, k) in total.Keys) ForgetKey(sk, k);
                lock (_lock)
                {
                    foreach (var key in _held.Keys.Where(h => total.Keys.Any(x => h.StartsWith(x.StateKey + "|", StringComparison.Ordinal))).ToList())
                        _held.Remove(key);
                }
                _state.Save(AppPaths.StateFile);
            }
            finally
            {
                Busy = false;
                Progress = null;
            }
        }
        Log(total.Failed > 0 ? LogLevel.Warn : LogLevel.Success, Loc.T("log.undone", total.Runs, total.Summary()));
        foreach (var e in total.Errors.Take(5)) Log(LogLevel.Warn, e);
        Changed?.Invoke();
        return total;
    }

    void ForgetKey(string stateKey, string key)
    {
        if (!_state.Items.TryGetValue(stateKey, out var st)) return;
        if (key.Length == 0)
        {
            _state.Items.Remove(stateKey);
            return;
        }
        st.Base.Remove(key);
        st.Payload.Remove(key);
        foreach (var seen in st.Seen.Values) seen.Remove(key);
        foreach (var v in st.Variants.Values) v.Remove(key); // a loaded pack that was taken back is no removal
        foreach (var v in st.Updates.Values) v.Remove(key);
    }

    // ------------------------------------------------------------------------------------------- internals

    /// <summary>
    /// True the first time a message is shown. "wait|…" notices stay quiet until that game is closed,
    /// other repeated warnings come back at most every 30 minutes.
    /// </summary>
    bool FirstNotice(string key)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            if (_notices.TryGetValue(key, out var t) && (key.StartsWith("wait|", StringComparison.Ordinal) || now - t < TimeSpan.FromMinutes(30)))
                return false;
            _notices[key] = now;
            return true;
        }
    }

    List<Instance> SelectedInstances(AppConfig cfg)
    {
        lock (_lock)
            return _instances.Where(i => cfg.SelectedInstances.Contains(i.Id) && Directory.Exists(i.GameDir)).ToList();
    }

    void UpdateHeld(ItemResult r)
    {
        lock (_lock)
        {
            foreach (var k in _held.Keys.Where(k => k.StartsWith(r.StateKey + "|", StringComparison.Ordinal)).ToList()) _held.Remove(k);
            foreach (var h in r.Held)
            {
                var key = h.StateKey + "|" + h.Instance.Id;
                _held[key] = h;
            }
        }
        foreach (var h in r.Held)
            Log(LogLevel.Warn, Loc.T("log.held", ItemSync.ItemName(r.Item), h.Instance.Name, h.Count, h.Total));
    }

    void Report(ItemResult r)
    {
        if (!r.HasChanges) return;
        var name = ItemSync.ItemName(r.Item);
        if (r.Summary != null)
            Log(LogLevel.Success, name + ": " + r.Summary);
        else if (r.Lines.Count <= 6)
            foreach (var l in r.Lines) Log(LogLevel.Success, name + ": " + l);
        else
            Log(LogLevel.Success, Loc.T("log.summary", name, r.Copies, r.Deletes, r.Replaced, PathUtil.FormatBytes(r.Bytes)) +
                                  (r.Touched > 0 ? Loc.T("log.summaryTouched", r.Touched) : ""));
    }

    public void Log(LogLevel level, string text)
    {
        var e = new LogEntry(DateTime.Now, level, text);
        lock (_lock)
        {
            _log.Add(e);
            if (_log.Count > 500) _log.RemoveRange(0, _log.Count - 500);
        }
        try
        {
            Directory.CreateDirectory(AppPaths.Home);
            var fi = new FileInfo(AppPaths.LogFile);
            if (fi.Exists && fi.Length > 1_000_000) File.Move(AppPaths.LogFile, AppPaths.LogFile + ".old", overwrite: true);
            File.AppendAllText(AppPaths.LogFile, $"{e.Time:yyyy-MM-dd HH:mm:ss} [{level}] {text}{Environment.NewLine}");
        }
        catch { /* logging must never break syncing */ }
        Logged?.Invoke(e);
    }

    void Queue(string itemId, int delayMs, string trigger)
    {
        lock (_due)
        {
            var due = DateTime.UtcNow.AddMilliseconds(delayMs);
            if (_due.TryGetValue(itemId, out var old) && Rank(old.Trigger) < Rank(trigger)) trigger = old.Trigger;
            _due[itemId] = (due, trigger);
        }
        _wake.Set();
    }

    static int Rank(string trigger)
    {
        var i = Array.IndexOf(TriggerOrder, trigger);
        return i < 0 ? TriggerOrder.Length : i;
    }

    void WorkerLoop()
    {
        while (!_stopped)
        {
            var due = new List<string>();
            var trigger = "";
            TimeSpan wait;
            lock (_due)
            {
                var now = DateTime.UtcNow;
                foreach (var (k, v) in _due.ToList())
                    if (v.Due <= now)
                    {
                        due.Add(k);
                        _due.Remove(k);
                        if (trigger.Length == 0 || Rank(v.Trigger) < Rank(trigger)) trigger = v.Trigger;
                    }
                wait = _due.Count == 0 ? TimeSpan.FromSeconds(1) : _due.Values.Min(v => v.Due) - now;
            }
            if (due.Count > 0)
            {
                try { RunNow(due.Contains(All) ? null : due, trigger); }
                catch (Exception ex) { Log(LogLevel.Error, ex.Message); }
                continue;
            }
            if (wait < TimeSpan.FromMilliseconds(30)) wait = TimeSpan.FromMilliseconds(30);
            if (wait > TimeSpan.FromSeconds(1)) wait = TimeSpan.FromSeconds(1);
            _wake.WaitOne(wait);
        }
    }

    void Poll()
    {
        if (_stopped) return;
        try
        {
            _pollCount++;
            UpdateRunning(raise: true);
            var now = DateTime.UtcNow;
            var cfg = Config;
            if (!cfg.Paused)
            {
                if (now - _lastFolders > TimeSpan.FromMinutes(2))
                {
                    _lastFolders = now;
                    foreach (var item in cfg.ActiveItems().Where(i => i.Kind != ItemKind.Worlds)) Queue(item.Id, 0, "periodic");
                }
                if (now - _lastWorlds > TimeSpan.FromMinutes(15))
                {
                    _lastWorlds = now;
                    Queue(SyncItemDef.Worlds.Id, 0, "periodic");
                }
            }
            if (now - _lastRescan > TimeSpan.FromMinutes(10))
            {
                _lastRescan = now;
                var before = Instances.Select(i => i.Id).ToHashSet();
                Rescan();
                if (!before.SetEquals(Instances.Select(i => i.Id))) RebuildWatchers();
            }
            if (now - _lastPurge > TimeSpan.FromHours(6)) PurgeTrash();
        }
        catch (Exception ex) { Log(LogLevel.Error, ex.Message); }
    }

    void PurgeTrash()
    {
        _lastPurge = DateTime.UtcNow;
        try
        {
            var days = Config.TrashDays;
            var n = Trash.Purge(days);
            if (n > 0) Log(LogLevel.Info, Loc.T("log.trashPurged", n));
            Journal.Purge(days);
        }
        catch { /* ignore */ }
    }

    void UpdateRunning(bool raise)
    {
        var cfg = Config;
        var found = RunningOverride?.Invoke() ?? RunningDetector.RunningGameDirs();
        if (RunningOverride == null) RunningDetector.AddSharedFolders(found, SystemDirs.Current());
        var selected = SelectedInstances(cfg);
        if (RunningOverride == null && UseLogFallback && _pollCount % 3 == 0)
        {
            // Prism / MultiMC / own folders do not show the game folder in the command line.
            foreach (var i in selected)
                if (!found.Contains(i.Id) && (i.IsCustom || i.Launcher is "Prism Launcher" or "PolyMC" or "MultiMC") && RunningDetector.IsLogInUse(i.GameDir))
                    found.Add(i.Id);
        }
        else if (RunningOverride == null && UseLogFallback)
        {
            lock (_lock)
                foreach (var i in selected)
                    if (_running.Contains(i.Id) && !found.Contains(i.Id) && (i.IsCustom || i.Launcher is "Prism Launcher" or "PolyMC" or "MultiMC"))
                        found.Add(i.Id); // keep the last fallback result until the next check
        }

        HashSet<string> before;
        lock (_lock) { before = _running; _running = found; }
        if (!raise || before.SetEquals(found)) return;

        foreach (var i in selected)
        {
            var was = before.Contains(i.Id);
            var now = found.Contains(i.Id);
            if (!was && now) Log(LogLevel.Info, Loc.T("log.instanceStarted", i.Name));
            if (was && !now)
            {
                Log(LogLevel.Info, Loc.T("log.instanceStopped", i.Name));
                HashSet<string>? retry;
                lock (_lock)
                {
                    _waitingItems.Remove(i.Id, out retry);
                    foreach (var k in _notices.Keys.Where(k => k.StartsWith("wait|" + i.Id + "|", StringComparison.Ordinal)).ToList()) _notices.Remove(k);
                }
                foreach (var item in cfg.ActiveItems().Where(x => x.WaitsForClosedGame || retry?.Contains(x.Id) == true)) Queue(item.Id, 4000, "gameClosed");
            }
        }
        Changed?.Invoke();
    }

    void RebuildWatchers()
    {
        lock (_watchers)
        {
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            var cfg = Config;
            if (cfg.ActiveItems().Count == 0) return;
            foreach (var inst in SelectedInstances(cfg))
            {
                try
                {
                    var w = new FileSystemWatcher(inst.GameDir)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 64 * 1024,
                    };
                    var captured = inst;
                    w.Created += (_, e) => OnFsEvent(captured, e.FullPath);
                    w.Changed += (_, e) => OnFsEvent(captured, e.FullPath);
                    w.Deleted += (_, e) => OnFsEvent(captured, e.FullPath);
                    w.Renamed += (_, e) => { OnFsEvent(captured, e.OldFullPath); OnFsEvent(captured, e.FullPath); };
                    w.Error += (_, _) => Queue(All, 3000, "change");
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch (Exception ex) { Log(LogLevel.Warn, Loc.T("log.watchFailed", inst.Name, ex.Message)); }
            }
        }
    }

    void OnFsEvent(Instance inst, string fullPath)
    {
        if (_stopped || fullPath.EndsWith(".isync-tmp", StringComparison.OrdinalIgnoreCase)) return;
        var rel = Path.GetRelativePath(inst.GameDir, fullPath).Replace('\\', '/');
        if (rel.StartsWith("..", StringComparison.Ordinal)) return;
        var lower = rel.ToLowerInvariant();
        var first = lower.Split('/')[0];
        foreach (var item in Config.ActiveItems())
        {
            switch (item.Kind)
            {
                case ItemKind.Servers when first == "servers.dat":
                case ItemKind.Options when first == "options.txt":
                    Queue(item.Id, 2000, "change");
                    break;
                case ItemKind.Worlds when first == "saves":
                    if (!IsInstanceRunning(inst)) Queue(item.Id, 5000, "change"); // a running game is synced when it closes
                    break;
                case ItemKind.Folder:
                    foreach (var p in item.Paths)
                    {
                        var pl = PathUtil.RelKey(p);
                        if (lower == pl || lower.StartsWith(pl + "/", StringComparison.Ordinal)) { Queue(item.Id, 2000, "change"); break; }
                    }
                    break;
            }
        }
    }
}
