namespace InstanceSync.Core;

/// <summary>
/// Runs in the background: watches the selected instances, syncs changes a moment after they happen,
/// waits with servers/options/worlds until the game is closed, and keeps a log.
/// </summary>
public sealed class SyncService : IDisposable
{
    readonly object _lock = new();     // config, instances, running set, held list, log
    readonly object _runLock = new();  // only one sync at a time; protects the state
    AppConfig _config;
    readonly SyncState _state;
    List<Instance> _instances = [];
    HashSet<string> _running = new(StringComparer.Ordinal);
    readonly Dictionary<string, HeldDeletion> _held = new();
    readonly HashSet<string> _allowMass = new();
    readonly Dictionary<string, DateTime> _notices = new(StringComparer.Ordinal);            // messages already shown
    readonly Dictionary<string, HashSet<string>> _waitingItems = new(StringComparer.Ordinal); // instance id → items to redo when it closes
    readonly Dictionary<string, DateTime> _due = new();
    readonly AutoResetEvent _wake = new(false);
    readonly List<FileSystemWatcher> _watchers = [];
    readonly List<LogEntry> _log = [];
    Thread? _worker;
    Timer? _pollTimer;
    volatile bool _stopped;
    int _pollCount;
    DateTime _lastFolders = DateTime.UtcNow, _lastWorlds = DateTime.UtcNow, _lastRescan = DateTime.UtcNow, _lastPurge = DateTime.MinValue;

    public const string All = "*";

    public SyncService(AppConfig config)
    {
        _config = config.Clone();
        _state = SyncState.Load(AppPaths.StateFile);
        Trash = new Trash();
        Loc.I.Language = _config.Language;
    }

    public Trash Trash { get; }
    public event Action<LogEntry>? Logged;
    public event Action? Changed;

    /// <summary>Tests replace the process scan with a fixed set of running game folders.</summary>
    public Func<HashSet<string>>? RunningOverride { get; set; }
    /// <summary>Tests switch off the latest.log check.</summary>
    public bool UseLogFallback { get; set; } = true;

    public AppConfig Config { get { lock (_lock) return _config.Clone(); } }
    public IReadOnlyList<Instance> Instances { get { lock (_lock) return _instances.ToList(); } }
    public IReadOnlyList<HeldDeletion> Held { get { lock (_lock) return _held.Values.ToList(); } }
    public IReadOnlyList<LogEntry> RecentLog { get { lock (_lock) return _log.ToList(); } }
    public bool IsInstanceRunning(Instance i) { lock (_lock) return _running.Contains(i.Id); }
    public DateTime? LastSync { get; private set; }
    public bool Busy { get; private set; }

    // ------------------------------------------------------------------------------------------- lifecycle

    public void Start()
    {
        Rescan();
        UpdateRunning(raise: false);
        RebuildWatchers();
        var cfg = Config;
        Log(LogLevel.Info, Loc.T("log.started", SelectedInstances(cfg).Count, cfg.ActiveItems().Count));
        PurgeTrash();
        Queue(All, 1500);
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "InstanceSync worker" };
        _worker.Start();
        _pollTimer = new Timer(_ => Poll(), null, 3000, 3000);
    }

    public void Dispose()
    {
        _stopped = true;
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
            Rescan();
            RebuildWatchers();
            Log(LogLevel.Info, Loc.T("log.setupSaved", SelectedInstances(cfg).Count, cfg.ActiveItems().Count));
            Queue(All, 200);
        }
        Changed?.Invoke();
    }

    public void SyncNow() => Queue(All, 0);

    /// <summary>Checks right now which instances are running (normally done every 3 seconds).</summary>
    public void RefreshRunning() => UpdateRunning(raise: true);

    public void SetPaused(bool paused)
    {
        var cfg = Config;
        cfg.Paused = paused;
        lock (_lock) { _config = cfg; _config.Save(); }
        Log(LogLevel.Info, Loc.T(paused ? "log.paused" : "log.resumed"));
        if (!paused) Queue(All, 0);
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
        Queue(h.StateKey.Split('|')[0], 0);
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
            };
            var instances = SelectedInstances(cfg);
            var results = new List<ItemResult>();
            if (instances.Count < 2) return results;
            foreach (var item in cfg.ActiveItems())
                results.AddRange(ItemSync.Run(ctx, item, instances, cfg));
            return results;
        }
    }

    /// <summary>Runs a sync now on the calling thread. <paramref name="itemIds"/> null = all enabled items.</summary>
    public List<ItemResult> RunNow(IEnumerable<string>? itemIds = null)
    {
        var results = new List<ItemResult>();
        lock (_runLock)
        {
            var cfg = Config;
            if (cfg.Paused) return results;
            var instances = SelectedInstances(cfg);
            var wanted = itemIds?.ToHashSet();
            var items = cfg.ActiveItems().Where(i => wanted == null || wanted.Contains(All) || wanted.Contains(i.Id)).ToList();
            if (items.Count == 0) return results;

            Busy = true;
            Changed?.Invoke();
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
                };
                foreach (var item in items)
                {
                    if (instances.Count < 2) break;
                    List<ItemResult> itemResults;
                    try { itemResults = ItemSync.Run(ctx, item, instances, cfg); }
                    catch (Exception ex)
                    {
                        Log(LogLevel.Error, Loc.T("log.itemError", ItemSync.ItemName(item), ex.Message));
                        continue;
                    }
                    foreach (var r in itemResults)
                    {
                        results.Add(r);
                        UpdateHeld(r);
                        _allowMass.RemoveWhere(x => x.StartsWith(r.StateKey + "|", StringComparison.Ordinal));
                        Report(r);
                        lock (_lock)
                            foreach (var id in r.InUse.Keys)
                            {
                                if (!_waitingItems.TryGetValue(id, out var set)) _waitingItems[id] = set = new(StringComparer.Ordinal);
                                set.Add(r.Item.Id);
                            }
                    }
                }
                _state.Save(AppPaths.StateFile);
                LastSync = DateTime.Now;
            }
            finally
            {
                Busy = false;
            }
        }
        Changed?.Invoke();
        return results;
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
        if (r.Lines.Count <= 6)
            foreach (var l in r.Lines) Log(LogLevel.Success, name + ": " + l);
        else
            Log(LogLevel.Success, Loc.T("log.summary", name, r.Copies, r.Deletes, r.Replaced, PathUtil.FormatBytes(r.Bytes)));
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

    void Queue(string itemId, int delayMs)
    {
        lock (_due) _due[itemId] = DateTime.UtcNow.AddMilliseconds(delayMs);
        _wake.Set();
    }

    void WorkerLoop()
    {
        while (!_stopped)
        {
            var due = new List<string>();
            TimeSpan wait;
            lock (_due)
            {
                var now = DateTime.UtcNow;
                foreach (var (k, t) in _due.ToList())
                    if (t <= now) { due.Add(k); _due.Remove(k); }
                wait = _due.Count == 0 ? TimeSpan.FromSeconds(1) : _due.Values.Min() - now;
            }
            if (due.Count > 0)
            {
                try { RunNow(due.Contains(All) ? null : due); }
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
                    foreach (var item in cfg.ActiveItems().Where(i => i.Kind != ItemKind.Worlds)) Queue(item.Id, 0);
                }
                if (now - _lastWorlds > TimeSpan.FromMinutes(15))
                {
                    _lastWorlds = now;
                    Queue(SyncItemDef.Worlds.Id, 0);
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
            var n = Trash.Purge(Config.TrashDays);
            if (n > 0) Log(LogLevel.Info, Loc.T("log.trashPurged", n));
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
                foreach (var item in cfg.ActiveItems().Where(x => x.WaitsForClosedGame || retry?.Contains(x.Id) == true)) Queue(item.Id, 4000);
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
                    w.Error += (_, _) => Queue(All, 3000);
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
                    Queue(item.Id, 2000);
                    break;
                case ItemKind.Worlds when first == "saves":
                    if (!IsInstanceRunning(inst)) Queue(item.Id, 5000); // a running game is synced when it closes
                    break;
                case ItemKind.Folder:
                    foreach (var p in item.Paths)
                    {
                        var pl = PathUtil.RelKey(p);
                        if (lower == pl || lower.StartsWith(pl + "/", StringComparison.Ordinal)) { Queue(item.Id, 2000); break; }
                    }
                    break;
            }
        }
    }
}
