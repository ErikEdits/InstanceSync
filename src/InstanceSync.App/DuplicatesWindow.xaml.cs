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

    public DuplicatesWindow(SyncService svc)
    {
        InitializeComponent();
        Ui.UseDarkTitleBar(this);
        _svc = svc;
        Load();
    }

    public IReadOnlyList<DupGroupVm> Groups => _groups;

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
        InfoText.Text = _groups.Count == 0 ? "" : Loc.T("dups.info", _groups.Count);
        UpdateSum();
    }

    List<DupRowVm> Selected => _groups.SelectMany(g => g.Rows).Where(r => r.Checked).ToList();

    void UpdateSum()
    {
        var sel = Selected;
        SumText.Text = sel.Count == 0 ? "" : $"{sel.Count} · {PathUtil.FormatBytes(sel.Sum(r => r.File.Size))}";
        RemoveBtn.IsEnabled = sel.Count > 0;
    }

    async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        IsEnabled = false;
        await Task.Run(_svc.RefreshDuplicates);
        IsEnabled = true;
        Load();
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
        InfoText.Text = Loc.T("dups.removed", res.Done, PathUtil.FormatBytes(res.Bytes)) + (_groups.Count > 0 ? "  " + Loc.T("dups.info", _groups.Count) : "");
        if (res.Errors.Count > 0)
            MessageBox.Show(this, string.Join("\n", res.Errors.Take(8)), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
