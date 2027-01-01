using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using InstanceSync.Core;

namespace InstanceSync.App;

public sealed class DupRowVm : Vm
{
    bool _checked;
    readonly Action _changed;

    readonly bool _newer;

    readonly bool _worseFit;

    public DupRowVm(DupFile f, bool newerThanKept, Action changed, bool worseFit = false)
    {
        File = f;
        _newer = newerThanKept;
        _worseFit = worseFit;
        _changed = changed;
        _checked = !f.Keep;
    }

    public DupFile File { get; }
    public string Name => File.Name;
    public string Path => File.Path;
    public string Tag =>
        File.Active ? Loc.T("dups.active")
        : File.Keep && File.ModrinthWants ? Loc.T("dups.modrinth")
        : File.Keep && File.Fit == 3 ? Loc.T("dups.fits", File.Instance.McVersion ?? "")
        : File.Keep ? Loc.T("dups.newest")
        : _worseFit ? Loc.T("dups.otherMc")
        : Loc.T(_newer ? "dups.newerInactive" : "dups.old");
    public Brush TagBrush => Ui.Res<Brush>(File.Keep ? "Accent" : "Faint");
    public string Date => File.Modified.ToString(Loc.I.Language == "en" ? "MM'/'dd'/'yyyy" : "dd.MM.yyyy");
    public string Size => PathUtil.FormatBytes(File.Size);
    public bool Checked
    {
        get => _checked;
        set
        {
            Set(ref _checked, value);
            _changed();
        }
    }
}

/// <summary>A pack for another Minecraft version and the version that replaces it.</summary>
public sealed class WrongRowVm : Vm
{
    bool _checked;
    readonly Action _changed;

    public WrongRowVm(WrongPack p, Action changed)
    {
        Pack = p;
        _changed = changed;
        _checked = p.Fit != null;
    }

    public WrongPack Pack { get; }
    public bool CanReplace => Pack.Fit != null;
    public string Instance => Pack.Instance.Name;
    public string Name => System.IO.Path.Combine(Pack.Folder, Pack.Name);
    public string Path => Pack.Path;
    public string NewName => Pack.Fit != null ? "→ " + (Pack.NewName ?? Pack.Fit.File.FileName) : Loc.T("wrong.noFit", Pack.Instance.McVersion ?? "?");
    public string Tag => Pack.Fit != null
        ? Loc.T("wrong.tag", Versions(Pack.Current.GameVersions), Pack.Instance.McVersion ?? "?")
        : Loc.T("dups.fits", Versions(Pack.Current.GameVersions));
    public Brush TagBrush => Ui.Res<Brush>(Pack.Fit != null ? "Accent" : "Faint");
    public string Size => Pack.Fit != null ? PathUtil.FormatBytes(Pack.Fit.File.Size) : "";
    public bool Checked
    {
        get => _checked;
        set
        {
            Set(ref _checked, value && CanReplace);
            _changed();
        }
    }

    static string Versions(List<string> v) => v.Count == 0 ? "?" : v.Count <= 2 ? string.Join(", ", v) : v[0] + "–" + v[^1];
}

public sealed class DupGroupVm
{
    public required DupGroup Group { get; init; }
    public required List<DupRowVm> Rows { get; init; }
    public string Instance => Group.Instance.Name;
    public string Kind => " · " + Loc.T("dups.folder." + Group.Folder) + " · " + Group.Files.Count;
}

/// <summary>Instances with several versions of one pack: pick the old ones and move them to the tool trash.</summary>
public partial class DuplicatesWindow : Window
{
    readonly SyncService _svc;
    List<DupGroupVm> _groups = [];
    List<WrongRowVm> _wrong = [];
    bool _showNoFit;
    WrongScan? _scan;

    public DuplicatesWindow(SyncService svc)
    {
        InitializeComponent();
        Ui.UseDarkTitleBar(this);
        _svc = svc;
        Load();
        WrongSearch = SearchWrong();
    }

    public IReadOnlyList<DupGroupVm> Groups => _groups;
    public IReadOnlyList<WrongRowVm> WrongRows => _wrong;
    /// <summary>The rows shown: packs without a fitting version only after "show".</summary>
    public IReadOnlyList<WrongRowVm> WrongShown => (IReadOnlyList<WrongRowVm>?)WrongList.ItemsSource ?? [];
    /// <summary>The search for packs of other Minecraft versions (asks Modrinth, so it runs in the background).</summary>
    public Task WrongSearch { get; private set; }

    async Task SearchWrong()
    {
        ReplaceBtn.IsEnabled = false;
        WrongInfo.Text = Loc.T("wrong.searching", 0, "…");
        void Progress(int done, int total) => Dispatcher.BeginInvoke(() =>
        {
            if (_wrong.Count == 0) WrongInfo.Text = Loc.T("wrong.searching", done, total);
        });
        WrongScan scan;
        try { scan = await Task.Run(() => _svc.FindWrongVersions(Progress)); }
        catch (Exception ex) { WrongInfo.Text = ex.Message; return; }
        _scan = scan;
        _wrong = scan.Packs.Select(p => new WrongRowVm(p, UpdateSum)).ToList();
        ShowWrong();
        UpdateSum();
    }

    void ShowWrong()
    {
        var scan = _scan!;
        var fit = _wrong.Count(r => r.CanReplace);
        var noFit = _wrong.Count - fit;
        WrongList.ItemsSource = _showNoFit ? _wrong : _wrong.Where(r => r.CanReplace).ToList();
        NoFitBtn.Visibility = noFit > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoFitBtn.Content = _showNoFit ? Loc.T("wrong.hideNoFit") : Loc.T("wrong.showNoFit", noFit);
        WrongInfo.Text = scan.Offline && _wrong.Count == 0 ? Loc.T("wrong.offline")
            : _wrong.Count == 0 ? Loc.T("wrong.none", scan.Checked)
            : fit == 0 ? Loc.T("wrong.onlyNoFit", noFit)
            : Loc.T("wrong.info") + (scan.Offline ? "  " + Loc.T("wrong.offline") : "");
    }

    void NoFit_Click(object sender, RoutedEventArgs e)
    {
        if (_scan == null) return;
        _showNoFit = !_showNoFit;
        ShowWrong();
    }

    void Load()
    {
        _groups = _svc.Duplicates.Select(g => new DupGroupVm
        {
            Group = g,
            Rows = g.Files.Select(f => new DupRowVm(f, !f.Keep && g.Files.Where(k => k.Keep).All(k => PackVersions.Compare(f.Version, k.Version) > 0), UpdateSum,
                worseFit: !f.Keep && g.Files.Where(k => k.Keep).All(k => k.Fit > f.Fit))).ToList(),
        }).ToList();
        List.ItemsSource = _groups;
        EmptyText.Visibility = _groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InfoText.Text = Loc.T("dups.intro");
        DupInfo.Text = _groups.Count == 0 ? "" : Loc.T("dups.info", _groups.Count);
        UpdateSum();
    }

    List<DupRowVm> Selected => _groups.SelectMany(g => g.Rows).Where(r => r.Checked).ToList();
    List<WrongRowVm> SelectedWrong => _wrong.Where(r => r.Checked && r.CanReplace).ToList();

    void UpdateSum()
    {
        var sel = Selected;
        var wrong = SelectedWrong;
        var parts = new List<string>();
        if (wrong.Count > 0) parts.Add(Loc.T("wrong.sum", wrong.Count, PathUtil.FormatBytes(wrong.Sum(r => r.Pack.Fit!.File.Size))));
        if (sel.Count > 0) parts.Add(Loc.T("dups.sum", sel.Count, PathUtil.FormatBytes(sel.Sum(r => r.File.Size))));
        SumText.Text = string.Join("  ·  ", parts);
        RemoveBtn.IsEnabled = sel.Count > 0;
        ReplaceBtn.IsEnabled = wrong.Count > 0;
    }

    async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        await Task.Run(_svc.RefreshDuplicates);
        IsEnabled = true;
        Load();
        await (WrongSearch = SearchWrong());
    }

    async void Replace_Click(object sender, RoutedEventArgs e)
    {
        var sel = SelectedWrong;
        if (sel.Count == 0) return;
        var bytes = PathUtil.FormatBytes(sel.Sum(r => r.Pack.Fit!.File.Size));
        if (MessageBox.Show(this, Loc.T("wrong.confirm", sel.Count, bytes), "InstanceSync", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        IsEnabled = false;
        var res = await Task.Run(() => _svc.ReplaceWrong(sel.Select(r => r.Pack)));
        IsEnabled = true;
        Load();
        await (WrongSearch = SearchWrong());
        InfoText.Text = Loc.T("wrong.done", res.Done);
        if (res.Errors.Count > 0)
            MessageBox.Show(this, string.Join("\n", res.Errors.Take(8)), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    async void Modrinth_Click(object sender, RoutedEventArgs e)
    {
        await ModrinthRepair.Run(this, _svc);
        Load();
    }

    void KeepAll_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DupGroupVm g) return;
        _svc.KeepDuplicates(g.Group);
        Load();
    }

    async void Remove_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        var bytes = PathUtil.FormatBytes(sel.Sum(r => r.File.Size));
        if (MessageBox.Show(this, Loc.T("dups.removeConfirm", sel.Count, bytes), "InstanceSync", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        IsEnabled = false;
        var res = await Task.Run(() => _svc.RemoveDuplicates(sel.Select(r => r.File)));
        IsEnabled = true;
        Load();
        InfoText.Text = Loc.T("dups.removed", res.Done, PathUtil.FormatBytes(res.Bytes));
        if (res.Errors.Count > 0)
            MessageBox.Show(this, string.Join("\n", res.Errors.Take(8)), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
