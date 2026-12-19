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

public sealed class ItemVm : Vm
{
    readonly MainVm _owner;
    bool _enabled;
    string _stats = "";

    public ItemVm(MainVm owner, SyncItemDef def, bool enabled, IEnumerable<string> categories)
    {
        _owner = owner;
        Def = def;
        _enabled = enabled;
        if (IsOptions)
            foreach (var c in OptionCategories.All)
                Categories.Add(new OptionCatVm(owner, c, categories.Contains(c)));
    }

    public SyncItemDef Def { get; }
    public string Name => ItemSync.ItemName(Def);
    public string Description => Def.Custom ? Loc.T("itemdesc.custom") : Loc.T("itemdesc." + Def.Id);
    public bool IsOptions => Def.Kind == ItemKind.Options;
    public bool IsCustom => Def.Custom;
    public Brush DescBrush => Def.Risky ? Ui.Res<Brush>("Warn") : Ui.Res<Brush>("Sub");
    public ObservableCollection<OptionCatVm> Categories { get; } = [];
    public bool ShowCategories => IsOptions && Enabled;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (!Set(ref _enabled, value)) return;
            Raise(nameof(ShowCategories));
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
    public Visibility SecondaryVisibility => SecondaryText == null ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class LogVm
{
    public required string Time { get; init; }
    public required string Text { get; init; }
    public required Brush Brush { get; init; }
}

public sealed class MainVm : Vm
{
    readonly SyncService _svc;
    AppConfig _saved;
    bool _loading;
    bool _hasPending;
    bool _noInstances;
    string _statusText = "", _lastSyncText = "", _pauseText = "";
    Brush _statusBrush = Brushes.Gray, _statusSoft = Brushes.Transparent;
    CancellationTokenSource? _statsCts;
    readonly Dictionary<string, string> _summaryCache = new();

    public MainVm(SyncService svc)
    {
        _svc = svc;
        _saved = svc.Config;
        foreach (var e in svc.RecentLog) AddLog(e);
        Reload();
        Loc.I.PropertyChanged += (_, _) => Reload(BuildDraft(), clearSummaries: true);
    }

    public ObservableCollection<GroupVm> Groups { get; } = [];
    public ObservableCollection<ItemVm> Items { get; } = [];
    public ObservableCollection<ExtraVm> Extras { get; } = [];
    public ObservableCollection<BannerVm> Banners { get; } = [];
    public ObservableCollection<LogVm> Log { get; } = [];

    public bool HasPending { get => _hasPending; private set => Set(ref _hasPending, value); }
    public bool NoInstances { get => _noInstances; private set => Set(ref _noInstances, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    public Brush StatusSoft { get => _statusSoft; private set => Set(ref _statusSoft, value); }
    public string LastSyncText { get => _lastSyncText; private set => Set(ref _lastSyncText, value); }
    public string PauseText { get => _pauseText; private set => Set(ref _pauseText, value); }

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
            Items.Add(new ItemVm(this, def, cfg.EnabledItems.Contains(def.Id), cfg.OptionCategories));

        RebuildExtras();
        _loading = false;
        HasPending = !BuildDraft().SameSyncSetup(_saved);
        UpdateBanners();
        RefreshStatus();
        ScheduleStats();
    }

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
        Items.Add(new ItemVm(this, def, true, []));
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

    /// <summary>Counts what each instance has (in the background, the disk can be slow).</summary>
    void ScheduleStats()
    {
        _statsCts?.Cancel();
        var cts = _statsCts = new CancellationTokenSource();
        var instances = AllInstances.ToList();
        var items = Items.ToList();
        var selected = instances.Where(i => i.Selected).Select(i => i.Model).ToList();
        var needSummary = instances.Where(i => !_summaryCache.ContainsKey(i.Id)).Select(i => i.Model).ToList();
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
            await dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested) return;
                foreach (var (id, s) in summaries) _summaryCache[id] = s;
                foreach (var vm in AllInstances)
                    if (_summaryCache.TryGetValue(vm.Id, out var s)) vm.Summary = s;
                foreach (var (item, s) in stats) item.Stats = s;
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
