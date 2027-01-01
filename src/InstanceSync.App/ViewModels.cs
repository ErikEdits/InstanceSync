using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using InstanceSync.Core;

namespace InstanceSync.App;

public abstract class Vm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name!);
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Fmt
{
    public static string Duration(TimeSpan t)
    {
        if (t.TotalSeconds < 60) return $"{Math.Max(0, (int)t.TotalSeconds)} s";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min {t.Seconds} s";
        return $"{(int)t.TotalHours} h {t.Minutes} min";
    }

    public static string RunTime(DateTime t) => t.ToString(Loc.I.Language == "en" ? "MM'/'dd HH:mm:ss" : "dd.MM. HH:mm:ss");
}

public sealed class InstanceVm(MainVm owner, Instance model, bool selected) : Vm
{
    bool _selected = selected;
    bool _running;
    string _summary = "";

    public Instance Model { get; } = model;
    public string Id => Model.Id;
    public string Name => Model.Name;
    public string Path => Model.GameDir;
    public string VersionText => Model.VersionText;
    public bool IsCustom => Model.IsCustom;
    public string SharedText => Model.SharedWith == null ? "" : Loc.T("inst.sharedWith", Model.SharedWith);

    public bool Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) owner.OnDraftChanged(); }
    }

    public bool IsRunning { get => _running; set => Set(ref _running, value); }
    public string Summary { get => _summary; set => Set(ref _summary, value); }
}

public sealed class GroupVm
{
    public required string Launcher { get; init; }
    public ObservableCollection<InstanceVm> Instances { get; } = [];
}

public sealed class OptionCatVm(MainVm owner, string id, bool enabled) : Vm
{
    bool _enabled = enabled;
    public string Id { get; } = id;
    public string Name => Loc.T("opt." + Id);

    public bool Enabled
    {
        get => _enabled;
        set { if (Set(ref _enabled, value)) owner.OnDraftChanged(); }
    }
}

/// <summary>One world in the world picker.</summary>
public sealed class WorldVm(ItemVm owner, WorldInfo info, bool selected) : Vm
{
    bool _selected = selected;
    public string Key => info.Key;
    public string Name => info.Name;
    public string Info => Loc.T("worlds.in", string.Join(", ", info.Instances), PathUtil.FormatBytes(info.Size));

    public bool Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) owner.OnWorldToggled(this); }
    }
}

public sealed class ItemVm : Vm
{
    readonly MainVm _owner;
    bool _enabled;
    bool _allWorlds;
    string _stats = "";
    string _worldsHint = "";

    public ItemVm(MainVm owner, SyncItemDef def, bool enabled, AppConfig cfg)
    {
        _owner = owner;
        Def = def;
        _enabled = enabled;
        if (IsOptions)
            foreach (var c in OptionCategories.All)
                Categories.Add(new OptionCatVm(owner, c, cfg.OptionCategories.Contains(c)));
        if (IsWorlds)
        {
            _allWorlds = cfg.SyncAllWorlds;
            SelectedWorlds.UnionWith(cfg.Worlds);
            _worldsHint = Loc.T("worlds.loading");
        }
    }

    public SyncItemDef Def { get; }
    public string Name => ItemSync.ItemName(Def);
    public string Description => Def.Custom ? Loc.T("itemdesc.custom") : Loc.T("itemdesc." + Def.Id);
    public bool IsOptions => Def.Kind == ItemKind.Options;
    public bool IsWorlds => Def.Kind == ItemKind.Worlds;
    public bool IsCustom => Def.Custom;
    public Brush DescBrush => Def.Risky ? Ui.Res<Brush>("Warn") : Ui.Res<Brush>("Sub");
    public ObservableCollection<OptionCatVm> Categories { get; } = [];
    public bool ShowCategories => IsOptions && Enabled;

    // ---- world picker
    public ObservableCollection<WorldVm> Worlds { get; } = [];
    /// <summary>The ticked worlds (also those not found right now, so they are not lost).</summary>
    public HashSet<string> SelectedWorlds { get; } = new(StringComparer.Ordinal);
    public bool ShowWorlds => IsWorlds && Enabled;
    public bool WorldsEditable => !AllWorlds;
    public string WorldsHint { get => _worldsHint; set => Set(ref _worldsHint, value); }

    public bool AllWorlds
    {
        get => _allWorlds;
        set
        {
            if (!Set(ref _allWorlds, value)) return;
            Raise(nameof(WorldsEditable));
            _owner.OnDraftChanged();
        }
    }

    internal void OnWorldToggled(WorldVm w)
    {
        if (w.Selected) SelectedWorlds.Add(w.Key); else SelectedWorlds.Remove(w.Key);
        _owner.OnDraftChanged();
    }

    public void SetWorlds(IReadOnlyList<WorldInfo> list)
    {
        Worlds.Clear();
        foreach (var w in list) Worlds.Add(new WorldVm(this, w, SelectedWorlds.Contains(w.Key)));
        WorldsHint = list.Count == 0 ? Loc.T("worlds.none") : "";
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (!Set(ref _enabled, value)) return;
            Raise(nameof(ShowCategories));
            Raise(nameof(ShowWorlds));
            _owner.OnDraftChanged();
        }
    }

    public string Stats { get => _stats; set => Set(ref _stats, value); }
}

public sealed class ExtraVm
{
    public required string Name { get; init; }
    public required int Count { get; init; }
    public string CountText => Loc.T("extras.in", Count);
}

public sealed class BannerVm
{
    public required string Text { get; init; }
    public string? PrimaryText { get; init; }
    public string? SecondaryText { get; init; }
    public Action? Primary { get; init; }
    public Action? Secondary { get; init; }
    public required Brush Soft { get; init; }
    public required Brush Strong { get; init; }
    public Visibility PrimaryVisibility => PrimaryText == null ? Visibility.Collapsed : Visibility.Visible;
    /// <summary>Show the second button in the accent colour instead of red.</summary>
    public bool SecondaryAccent { get; init; }
    public Visibility SecondaryVisibility => SecondaryText == null || SecondaryAccent ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SecondaryAccentVisibility => SecondaryText != null && SecondaryAccent ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class LogVm
{
    public required string Time { get; init; }
    public required string Text { get; init; }
    public required Brush Brush { get; init; }
}

/// <summary>One change inside a run, as a row of the list.</summary>
public sealed class OpVm
{
    public required string Time { get; init; }
    public required string Kind { get; init; }
    public required Brush Brush { get; init; }
    public required string Rel { get; init; }
    public required string Where { get; init; }
    public required string SizeText { get; init; }
    public required string Path { get; init; }
}

/// <summary>One run in the history: a line that opens to show the details and every changed file.</summary>
public sealed class RunVm(MainVm owner, RunRecord record) : Vm
{
    bool _expanded;
    IReadOnlyList<OpVm>? _ops;
    string _moreText = "";
    DateTime _opsLoaded = DateTime.MinValue;

    public RunRecord Record { get; private set; } = record;
    public string Id => Record.Id;
    public string Chevron => _expanded ? "▾" : "▸";
    public string TimeText => Fmt.RunTime(Record.Start);
    public string TriggerText => Loc.T("trig." + Record.Trigger);
    public string SummaryText => MainVm.RunSummary(Record);
    public string StatusText => Loc.T("run." + Record.Status);
    public Brush StatusBrush => Ui.Res<Brush>(Record.Status switch
    {
        "running" => "Info",
        "done" => Record.Failed > 0 ? "Warn" : "Accent",
        "undone" => "Sub",
        _ => "Warn",
    });
    public string DurationText => Fmt.Duration(Record.Duration);
    public bool CanUndo => Record.CanUndo && !owner.Busy;
    public IReadOnlyList<string> Details => MainVm.RunDetails(Record);
    public IReadOnlyList<string> Notes => Record.Notes.ToList();
    public bool HasNotes => Record.Notes.Count > 0;
    public string OpsHeader => Loc.T("proto.runs") + " · " + Record.Ops.ToString("N0");
    public IReadOnlyList<OpVm>? Ops { get => _ops; set => Set(ref _ops, value); }
    public string MoreText { get => _moreText; set => Set(ref _moreText, value); }
    public DateTime OpsLoaded { get => _opsLoaded; set => _opsLoaded = value; }

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (!Set(ref _expanded, value)) return;
            Raise(nameof(Chevron));
            if (value) owner.LoadOps(this);
        }
    }

    public void Refresh(RunRecord r)
    {
        Record = r;
        Raise(string.Empty);
    }
}

public sealed class MainVm : Vm
{
    const int MaxOpRows = 20000;

    readonly SyncService _svc;
    AppConfig _saved;
    bool _loading;
    bool _hasPending;
    bool _noInstances;
    bool _showRuns = true;
    string _statusText = "", _lastSyncText = "", _pauseText = "";
    Brush _statusBrush = Brushes.Gray, _statusSoft = Brushes.Transparent;
    CancellationTokenSource? _statsCts;
    readonly Dictionary<string, string> _summaryCache = new();
    (string Key, IReadOnlyList<WorldInfo> List)? _worldCache;
    readonly DispatcherTimer _liveTimer;
    bool _liveVisible, _liveCanStop;
    string _liveTitle = "", _liveStats = "", _liveCurrent = "", _liveFree = "", _storeInfo = "";
    double _livePercent;
    DateTime _lastFreeCheck = DateTime.MinValue;

    public MainVm(SyncService svc)
    {
        _svc = svc;
        _saved = svc.Config;
        foreach (var e in svc.RecentLog) AddLog(e);
        Reload();
        RefreshRuns();
        Loc.I.PropertyChanged += (_, _) =>
        {
            Reload(BuildDraft(), clearSummaries: true);
            foreach (var r in Runs) r.Refresh(r.Record);
        };
        _liveTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateLive(), Dispatcher.CurrentDispatcher);
        _liveTimer.Start();
    }

    public ObservableCollection<GroupVm> Groups { get; } = [];
    public ObservableCollection<ItemVm> Items { get; } = [];
    public ObservableCollection<ExtraVm> Extras { get; } = [];
    public ObservableCollection<BannerVm> Banners { get; } = [];
    public ObservableCollection<LogVm> Log { get; } = [];
    public ObservableCollection<RunVm> Runs { get; } = [];

    public bool HasPending { get => _hasPending; private set => Set(ref _hasPending, value); }
    public bool NoInstances { get => _noInstances; private set => Set(ref _noInstances, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public Brush StatusSoft { get => _statusSoft; private set => Set(ref _statusSoft, value); }
    public string LastSyncText { get => _lastSyncText; private set => Set(ref _lastSyncText, value); }
    public string PauseText { get => _pauseText; private set => Set(ref _pauseText, value); }
    string _dupsText = Loc.T("btn.dups");
    public string DupsText { get => _dupsText; private set => Set(ref _dupsText, value); }
    /// <summary>Set by the window: opens the double-version list.</summary>
    public Action? ShowDuplicates { get; init; }
    public Action? RepairModrinth { get; init; }
    /// <summary>Set by the window: preview of the big copy that waits.</summary>
    public Action? PreviewBig { get; init; }

    // ---- protocol
    public bool ShowRuns
    {
        get => _showRuns;
        set
        {
            if (!Set(ref _showRuns, value)) return;
            Raise(nameof(ShowMessages));
        }
    }
    public bool ShowMessages { get => !_showRuns; set => ShowRuns = !value; }
    public bool NoRuns => Runs.Count == 0;
    public bool Busy => _svc.Busy;
    public bool CanUndoAll => !_svc.Busy && Runs.Any(r => r.Record.CanUndo);
    public string StoreInfo { get => _storeInfo; private set => Set(ref _storeInfo, value); }

    // ---- live strip
    public bool LiveVisible { get => _liveVisible; private set => Set(ref _liveVisible, value); }
    public bool LiveCanStop { get => _liveCanStop; private set => Set(ref _liveCanStop, value); }
    public string LiveTitle { get => _liveTitle; private set => Set(ref _liveTitle, value); }
    public string LiveStats { get => _liveStats; private set => Set(ref _liveStats, value); }
    public string LiveCurrent { get => _liveCurrent; private set => Set(ref _liveCurrent, value); }
    public string LiveFree { get => _liveFree; private set => Set(ref _liveFree, value); }
    public double LivePercent { get => _livePercent; private set => Set(ref _livePercent, value); }

    public IEnumerable<InstanceVm> AllInstances => Groups.SelectMany(g => g.Instances);

    /// <summary>Rebuilds every list. <paramref name="draft"/> keeps a selection that is not applied yet.</summary>
    public void Reload(AppConfig? draft = null, bool clearSummaries = false)
    {
        _loading = true;
        _saved = _svc.Config;
        var cfg = draft ?? _saved;
        if (clearSummaries) _summaryCache.Clear();

        Groups.Clear();
        GroupVm? group = null;
        foreach (var inst in _svc.Instances)
        {
            if (group == null || group.Launcher != inst.Launcher)
            {
                group = new GroupVm { Launcher = inst.Launcher };
                Groups.Add(group);
            }
            group.Instances.Add(new InstanceVm(this, inst, cfg.SelectedInstances.Contains(inst.Id))
            {
                IsRunning = _svc.IsInstanceRunning(inst),
                Summary = _summaryCache.GetValueOrDefault(inst.Id, ""),
            });
        }
        NoInstances = Groups.Count == 0;

        Items.Clear();
        foreach (var def in cfg.AllItems())
            Items.Add(new ItemVm(this, def, cfg.EnabledItems.Contains(def.Id), cfg));
        var worlds = Items.FirstOrDefault(i => i.IsWorlds);
        if (worlds != null && _worldCache is { } wc && wc.Key == WorldKey()) worlds.SetWorlds(wc.List);

        RebuildExtras();
        _loading = false;
        HasPending = !BuildDraft().SameSyncSetup(_saved);
        UpdateBanners();
        RefreshStatus();
        ScheduleStats();
    }

    string WorldKey() => string.Join("|", AllInstances.Where(i => i.Selected).Select(i => i.Id).Order());

    void RebuildExtras()
    {
        Extras.Clear();
        var custom = Items.Where(i => i.IsCustom).Select(i => i.Def.Paths[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, count) in FolderRules.DetectExtraFolders(_svc.Instances))
            if (!custom.Contains(name)) Extras.Add(new ExtraVm { Name = name, Count = count });
    }

    public AppConfig BuildDraft()
    {
        var c = _svc.Config;
        var shown = AllInstances.Select(i => i.Id).ToHashSet();
        c.SelectedInstances = AllInstances.Where(i => i.Selected).Select(i => i.Id)
            .Concat(_saved.SelectedInstances.Where(id => !shown.Contains(id))) // keep instances that are missing right now
            .Distinct().ToList();
        c.EnabledItems = Items.Where(i => i.Enabled).Select(i => i.Def.Id).ToList();
        c.CustomFolders = Items.Where(i => i.IsCustom).Select(i => i.Def.Paths[0]).ToList();
        var opt = Items.FirstOrDefault(i => i.IsOptions);
        if (opt != null) c.OptionCategories = opt.Categories.Where(x => x.Enabled).Select(x => x.Id).ToList();
        var worlds = Items.FirstOrDefault(i => i.IsWorlds);
        if (worlds != null)
        {
            c.SyncAllWorlds = worlds.AllWorlds;
            c.Worlds = worlds.SelectedWorlds.Order(StringComparer.Ordinal).ToList();
        }
        return c;
    }

    public void OnDraftChanged()
    {
        if (_loading) return;
        HasPending = !BuildDraft().SameSyncSetup(_saved);
        UpdateBanners();
        ScheduleStats();
    }

    public void AddCustomFolder(string rel)
    {
        var def = SyncItemDef.CustomFolder(rel);
        if (Items.Any(i => i.Def.Id == def.Id)) { Items.First(i => i.Def.Id == def.Id).Enabled = true; return; }
        Items.Add(new ItemVm(this, def, true, BuildDraft()));
        RebuildExtras();
        OnDraftChanged();
    }

    public void RemoveCustomFolder(ItemVm item)
    {
        Items.Remove(item);
        RebuildExtras();
        OnDraftChanged();
    }

    /// <summary>Called when the background service reports a change.</summary>
    public void OnServiceChanged()
    {
        var current = AllInstances.Select(i => i.Id).ToList();
        var fresh = _svc.Instances.Select(i => i.Id).ToList();
        if (!current.SequenceEqual(fresh))
        {
            Reload(BuildDraft());
            return;
        }
        foreach (var vm in AllInstances) vm.IsRunning = _svc.IsInstanceRunning(vm.Model);
        _saved = _svc.Config;
        HasPending = !BuildDraft().SameSyncSetup(_saved);
        UpdateBanners();
        RefreshStatus();
        foreach (var r in Runs) r.Refresh(r.Record); // "undo" buttons follow the busy state
        Raise(nameof(CanUndoAll));
        Raise(nameof(Busy));
    }

    public void RefreshStatus()
    {
        var cfg = _svc.Config;
        string key; string color;
        if (cfg.Paused) { key = "status.paused"; color = "Warn"; }
        else if (cfg.SelectedInstances.Count < 2 || cfg.EnabledItems.Count == 0) { key = "status.off"; color = "Faint"; }
        else if (_svc.Busy) { key = "status.busy"; color = "Info"; }
        else { key = "status.active"; color = "Accent"; }
        StatusText = Loc.T(key);
        StatusBrush = Ui.Res<Brush>(color);
        StatusSoft = Ui.Res<Brush>(color switch { "Warn" => "WarnSoft", "Info" => "InfoSoft", "Accent" => "AccentSoft", _ => "Chip" });
        LastSyncText = _svc.LastSync is { } t ? Loc.T("status.last", t) : "";
        PauseText = Loc.T(cfg.Paused ? "btn.resume" : "btn.pause");
    }

    public void UpdateBanners()
    {
        Banners.Clear();
        var draft = BuildDraft();
        foreach (var h in _svc.Held)
        {
            var itemId = h.StateKey.Split('|')[0];
            var def = _saved.AllItems().FirstOrDefaultById(itemId);
            var held = h;
            Banners.Add(new BannerVm
            {
                Text = Loc.T("banner.held", def != null ? ItemSync.ItemName(def) : itemId, h.Instance.Name, h.Count, h.Total),
                PrimaryText = Loc.T("banner.heldRestore"),
                Primary = () => Task.Run(() => _svc.ResolveHeld(held, deleteEverywhere: false)),
                SecondaryText = Loc.T("banner.heldDelete"),
                Secondary = () => Task.Run(() => _svc.ResolveHeld(held, deleteEverywhere: true)),
                Soft = Ui.Res<Brush>("DangerSoft"),
                Strong = Ui.Res<Brush>("Danger"),
            });
        }
        foreach (var text in _svc.SpaceProblems)
            Banners.Add(new BannerVm { Text = text, Soft = Ui.Res<Brush>("DangerSoft"), Strong = Ui.Res<Brush>("Danger") });
        if (_svc.BigWaiting is { } big)
            Banners.Add(new BannerVm
            {
                Text = Loc.T("banner.big", PathUtil.FormatBytes(big.Bytes), big.Files, string.Join(", ", big.Items)),
                PrimaryText = Loc.T("banner.bigPreview"),
                Primary = () => PreviewBig?.Invoke(),
                SecondaryText = Loc.T("banner.bigOk"),
                Secondary = _svc.ApproveBig,
                SecondaryAccent = true,
                Soft = Ui.Res<Brush>("WarnSoft"),
                Strong = Ui.Res<Brush>("Warn"),
            });
        var dups = _svc.Duplicates;
        DupsText = dups.Count == 0 ? Loc.T("btn.dups") : $"{Loc.T("btn.dups")} ({dups.Sum(g => g.Files.Count(f => !f.Keep))})";
        if (dups.Count > 0)
        {
            var old = dups.SelectMany(g => g.Files).Where(f => !f.Keep).ToList();
            Banners.Add(new BannerVm
            {
                Text = Loc.T("banner.dups", dups.Select(g => g.Instance.Id).Distinct().Count(), old.Count, PathUtil.FormatBytes(old.Sum(f => f.Size))),
                PrimaryText = Loc.T("banner.dupsShow"),
                Primary = () => ShowDuplicates?.Invoke(),
                Soft = Ui.Res<Brush>("InfoSoft"),
                Strong = Ui.Res<Brush>("Info"),
            });
        }
        var dead = _svc.ModrinthDead;
        if (dead > 0)
            Banners.Add(new BannerVm
            {
                Text = Loc.T("banner.modrinth", dead),
                PrimaryText = Loc.T("banner.modrinthFix"),
                Primary = () => RepairModrinth?.Invoke(),
                Soft = Ui.Res<Brush>("WarnSoft"),
                Strong = Ui.Res<Brush>("Warn"),
            });
        if (_saved.Paused)
            Banners.Add(new BannerVm
            {
                Text = Loc.T("banner.paused"),
                PrimaryText = Loc.T("btn.resume"),
                Primary = () => _svc.SetPaused(false),
                Soft = Ui.Res<Brush>("WarnSoft"),
                Strong = Ui.Res<Brush>("Warn"),
            });
        var selected = AllInstances.Where(i => i.Selected).ToList();
        if (draft.EnabledItems.Count > 0 && selected.Count < 2)
            Banners.Add(new BannerVm { Text = Loc.T("banner.needTwo"), Soft = Ui.Res<Brush>("InfoSoft"), Strong = Ui.Res<Brush>("Info") });
        if (draft.EnabledItems.Contains(SyncItemDef.Worlds.Id))
        {
            var versions = selected.Select(i => i.Model.McVersion).Where(v => v != null).Distinct().ToList();
            if (versions.Count > 1)
                Banners.Add(new BannerVm { Text = Loc.T("banner.versions", string.Join(", ", versions)), Soft = Ui.Res<Brush>("WarnSoft"), Strong = Ui.Res<Brush>("Warn") });
        }
    }

    public void AddLog(LogEntry e)
    {
        var brush = e.Level switch
        {
            LogLevel.Success => "Accent",
            LogLevel.Warn => "Warn",
            LogLevel.Error => "Danger",
            _ => "Faint",
        };
        Log.Insert(0, new LogVm { Time = e.Time.ToString("HH:mm:ss"), Text = e.Text, Brush = Ui.Res<Brush>(brush) });
        while (Log.Count > 300) Log.RemoveAt(Log.Count - 1);
    }

    // ============================================================================================ protocol

    /// <summary>Brings the run list in line with the journal (new runs on top, changed ones updated).</summary>
    public void RefreshRuns()
    {
        var fresh = _svc.Journal.Runs;
        var byId = Runs.ToDictionary(r => r.Id);
        var ids = fresh.Select(r => r.Id).ToHashSet();
        foreach (var gone in Runs.Where(r => !ids.Contains(r.Id)).ToList()) Runs.Remove(gone);
        for (int i = 0; i < fresh.Count; i++)
        {
            var rec = fresh[i];
            if (byId.TryGetValue(rec.Id, out var vm))
            {
                vm.Refresh(rec);
                var at = Runs.IndexOf(vm);
                if (at != i) Runs.Move(at, i);
                // a running run that is open: show new files every few seconds
                if (vm.IsExpanded && rec.Status == "running" && DateTime.Now - vm.OpsLoaded > TimeSpan.FromSeconds(3)) LoadOps(vm);
                else if (vm.IsExpanded && rec.Status != "running" && vm.Ops != null && vm.Ops.Count < Math.Min(rec.Ops, MaxOpRows)) LoadOps(vm);
            }
            else Runs.Insert(i, new RunVm(this, rec));
        }
        Raise(nameof(NoRuns));
        Raise(nameof(CanUndoAll));
        StoreInfo = Runs.Count == 0 ? "" : Loc.T("proto.storeInfo", Runs.Count, PathUtil.FormatBytes(_svc.Journal.StoreBytes));
    }

    /// <summary>Reads the changed files of a run in the background (the list can be very long).</summary>
    public void LoadOps(RunVm run)
    {
        run.OpsLoaded = DateTime.Now;
        if (run.Ops == null) run.MoreText = Loc.T("proto.loading");
        var brushes = new Dictionary<string, Brush>
        {
            ["Accent"] = Ui.Res<Brush>("Accent"), ["Warn"] = Ui.Res<Brush>("Warn"), ["Danger"] = Ui.Res<Brush>("Danger"),
            ["Info"] = Ui.Res<Brush>("Info"), ["Faint"] = Ui.Res<Brush>("Faint"),
        };
        var record = run.Record;
        Task.Run(() =>
        {
            try { FillOps(run, record, brushes); }
            catch (Exception ex)
            {
                // never stay at "Loading …": say what went wrong
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    run.Ops ??= [];
                    run.MoreText = Loc.T("proto.loadFailed", ex.Message);
                });
            }
        });
    }

    void FillOps(RunVm run, RunRecord record, Dictionary<string, Brush> brushes)
    {
        {
            var ops = _svc.Journal.ReadOps(record);
            var rows = new List<OpVm>(Math.Min(ops.Count, MaxOpRows));
            foreach (var op in ops.Take(MaxOpRows))
            {
                var color = op.Type switch
                {
                    JournalOpType.Copy or JournalOpType.Update or JournalOpType.WorldCopy or JournalOpType.WorldUpdate => "Accent",
                    JournalOpType.Replace or JournalOpType.WorldReplace => "Warn",
                    JournalOpType.Delete or JournalOpType.DeleteDup or JournalOpType.WorldDelete or JournalOpType.WorldDeleteDup => "Danger",
                    JournalOpType.FileWrite => "Info",
                    _ => "Faint",
                };
                rows.Add(new OpVm
                {
                    Time = op.Time.ToString("HH:mm:ss"),
                    Kind = Loc.T("op." + op.Type),
                    Brush = brushes[color],
                    Rel = op.Rel,
                    Where = op.From != null ? $"{op.Instance}  ←  {op.From}" : op.Instance,
                    SizeText = op.Size > 0 ? PathUtil.FormatBytes(op.Size) : "",
                    Path = op.Path,
                });
            }
            var more = ops.Count > MaxOpRows ? Loc.T("proto.more", ops.Count - MaxOpRows) : "";
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                run.Ops = rows;
                run.MoreText = more;
            });
        }
    }

    public static string RunSummary(RunRecord r)
    {
        var parts = new List<string>();
        void Add(int n, string key) { if (n > 0) parts.Add(Loc.T(key, n)); }
        Add(r.Copies, "rs.copied");
        Add(r.Updates, "rs.updated");
        Add(r.Replaced, "rs.replaced");
        Add(r.Deleted, "rs.deleted");
        Add(r.Written, "rs.written");
        Add(r.Touched, "rs.touched");
        Add(r.Waiting, "rs.waiting");
        Add(r.Failed, "rs.failed");
        if (r.Bytes > 0) parts.Add(PathUtil.FormatBytes(r.Bytes));
        return parts.Count == 0 ? Loc.T("rs.nothing") : string.Join("  ·  ", parts);
    }

    /// <summary>The detail lines of a run (trigger, duration, speed, items, per instance, biggest files, free space, …).</summary>
    public static IReadOnlyList<string> RunDetails(RunRecord r)
    {
        var list = new List<string>();
        var secs = Math.Max(1, r.Duration.TotalSeconds);
        list.Add(Loc.T("info.trigger", Loc.T("trig." + r.Trigger)) + "   ·   " +
                 Loc.T("info.duration", Fmt.Duration(r.Duration), PathUtil.FormatBytes((long)(r.Bytes / secs))));
        if (r.Items.Count > 0)
            list.Add(Loc.T("info.items", string.Join(", ", r.Items.Select(ItemSync.ItemName))));
        if (r.PerInstance.Count > 0)
            list.Add(Loc.T("info.perInstance", string.Join("   ", r.PerInstance.OrderByDescending(kv => kv.Value.Files)
                .Select(kv => Loc.T("info.perInstanceItem", kv.Key, kv.Value.Files, PathUtil.FormatBytes(kv.Value.Bytes))))));
        if (r.Biggest.Count > 0)
            list.Add(Loc.T("info.biggest", string.Join("   ", r.Biggest.Take(3)
                .Select(b => $"{Path.GetFileName(b.Rel)} {PathUtil.FormatBytes(b.Size)} ({b.Instance})"))));
        var drives = r.FreeBefore.Keys.Union(r.FreeAfter.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (drives.Count > 0)
            list.Add(Loc.T("info.free", string.Join("   ", drives.Select(dv => Loc.T("info.freeDrive", dv,
                r.FreeBefore.TryGetValue(dv, out var b) ? PathUtil.FormatBytes(b) : "?",
                r.FreeAfter.TryGetValue(dv, out var a) ? PathUtil.FormatBytes(a) : "…")))));
        if (r.BackupBytes > 0 && r.Status is not ("undone" or "undoPartial"))
            list.Add(Loc.T("info.backup", PathUtil.FormatBytes(r.BackupBytes)));
        if (r.Waiting > 0) list.Add(Loc.T("info.waiting", r.Waiting));
        if (r.UndoneAt is { } u) list.Add(Loc.T("info.undone", u, r.UndoSummary));
        return list;
    }

    /// <summary>Fills the live strip from the running sync (called 4 × per second).</summary>
    void UpdateLive()
    {
        var p = _svc.Progress;
        LiveVisible = p != null;
        if (p == null) return;
        LiveCanStop = !p.Undo;
        LiveTitle = p.Undo ? $"{p.Title}  ({p.Step}/{p.Steps})" : Loc.T("live.step", p.Title, p.Step, p.Steps);
        var parts = new List<string>();
        if (p.Total == 0 && !p.Undo) parts.Add(Loc.T("live.scanning"));
        else
        {
            parts.Add(Loc.T("live.files", p.Done, p.Total));
            if (p.BytesTotal > 0) parts.Add(Loc.T("live.bytes", PathUtil.FormatBytes(p.BytesDone), PathUtil.FormatBytes(p.BytesTotal)));
            if (p.Speed > 0) parts.Add(Loc.T("live.speed", PathUtil.FormatBytes((long)p.Speed)));
            if (p.Eta is { } eta) parts.Add(Loc.T("live.eta", Fmt.Duration(eta)));
        }
        LiveStats = string.Join("   ·   ", parts);
        LivePercent = p.Fraction * 100;
        LiveCurrent = p.Current ?? "";
        if (DateTime.Now - _lastFreeCheck > TimeSpan.FromSeconds(2))
        {
            _lastFreeCheck = DateTime.Now;
            var selected = _svc.Instances.Where(i => _saved.SelectedInstances.Contains(i.Id));
            LiveFree = string.Join("   ", _svc.FreeSpaces(selected).Select(kv => Loc.T("live.free", kv.Key, PathUtil.FormatBytes(kv.Value))));
        }
    }

    // ============================================================================================ background counting

    /// <summary>Counts what each instance has and lists the worlds (in the background, the disk can be slow).</summary>
    void ScheduleStats()
    {
        _statsCts?.Cancel();
        var cts = _statsCts = new CancellationTokenSource();
        var instances = AllInstances.ToList();
        var items = Items.ToList();
        var selected = instances.Where(i => i.Selected).Select(i => i.Model).ToList();
        var needSummary = instances.Where(i => !_summaryCache.ContainsKey(i.Id)).Select(i => i.Model).ToList();
        var worldsItem = items.FirstOrDefault(i => i.IsWorlds);
        var worldKey = WorldKey();
        var loadWorlds = worldsItem != null && _worldCache?.Key != worldKey;
        if (loadWorlds) worldsItem!.WorldsHint = Loc.T("worlds.loading");
        var dispatcher = Application.Current.Dispatcher;
        Task.Run(async () =>
        {
            await Task.Delay(250, cts.Token);
            var summaries = new Dictionary<string, string>();
            foreach (var inst in needSummary)
            {
                if (cts.IsCancellationRequested) return;
                summaries[inst.Id] = Summarize(inst);
            }
            var stats = new Dictionary<ItemVm, string>();
            foreach (var item in items)
            {
                if (cts.IsCancellationRequested) return;
                if (selected.Count == 0) { stats[item] = ""; continue; }
                var have = selected.Count(i => ItemSync.Count(i, item.Def) is > 0);
                stats[item] = Loc.T("items.presentIn", have, selected.Count);
            }
            List<WorldInfo>? worldList = loadWorlds ? ItemSync.ListWorlds(selected, cts.Token) : null;
            await dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                foreach (var (id, s) in summaries) _summaryCache[id] = s;
                foreach (var vm in AllInstances)
                    if (_summaryCache.TryGetValue(vm.Id, out var s)) vm.Summary = s;
                foreach (var (item, s) in stats) item.Stats = s;
                if (worldList != null)
                {
                    _worldCache = (worldKey, worldList);
                    Items.FirstOrDefault(i => i.IsWorlds)?.SetWorlds(worldList);
                }
            });
        }, cts.Token);
    }

    static string Summarize(Instance inst)
    {
        var parts = new List<string>();
        void Add(int? n, string key) { if (n is > 0) parts.Add(Loc.T(key, n)); }
        Add(ItemSync.Count(inst, SyncItemDef.Schematics), "sum.schematics");
        Add(ItemSync.Count(inst, SyncItemDef.Servers), "sum.servers");
        Add(ItemSync.Count(inst, SyncItemDef.Worlds), "sum.worlds");
        try
        {
            var rp = Path.Combine(inst.GameDir, "resourcepacks");
            if (Directory.Exists(rp)) Add(Directory.EnumerateFileSystemEntries(rp).Count(), "sum.packs");
        }
        catch { /* ignore */ }
        return string.Join(" · ", parts);
    }
}
