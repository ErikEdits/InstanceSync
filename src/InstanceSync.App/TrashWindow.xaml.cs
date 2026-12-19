using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using InstanceSync.Core;

namespace InstanceSync.App;

public sealed class TrashRowVm(TrashEntry e) : Vm
{
    bool _checked;
    public TrashEntry Entry { get; } = e;
    public string Date => Entry.DeletedAt.ToString("dd.MM. HH:mm");
    public string Instance => Entry.InstanceName;
    public string Item
    {
        get
        {
            var def = SyncItemDef.BuiltIn.FirstOrDefaultById(Entry.ItemId);
            return def != null ? ItemSync.ItemName(def) : Entry.ItemId.Replace("custom:", "");
        }
    }
    public string Path => Entry.RelPath.Replace('/', '\\');
    public string FullPath => Entry.OriginalPath;
    public string Reason => Ui.ReasonText(Entry.Reason);
    public string Size => PathUtil.FormatBytes(Entry.Size);
    public bool Checked { get => _checked; set => Set(ref _checked, value); }
}

public partial class TrashWindow : Window
{
    readonly SyncService _svc;
    List<TrashRowVm> _rows = [];

    public TrashWindow(SyncService svc)
    {
        InitializeComponent();
        Ui.UseDarkTitleBar(this);
        _svc = svc;
        Load();
    }

    void Load()
    {
        _rows = _svc.Trash.Entries.Select(e => new TrashRowVm(e)).ToList();
        List.ItemsSource = _rows;
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        InfoText.Text = Loc.T("trash.info", _rows.Count, PathUtil.FormatBytes(_svc.Trash.TotalSize), _svc.Config.TrashDays);
        AllBox.IsChecked = false;
    }

    List<TrashRowVm> Selected => _rows.Where(r => r.Checked).ToList();

    void All_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Checked = AllBox.IsChecked == true;
    }

    void Restore_Click(object sender, RoutedEventArgs e)
    {
        var done = new List<string>();
        foreach (var r in Selected)
        {
            try { done.Add(_svc.Trash.Restore(r.Entry)); }
            catch (Exception ex) { _svc.Log(LogLevel.Warn, ex.Message); }
        }
        foreach (var path in done) _svc.Log(LogLevel.Success, Loc.T("trash.restored", path));
        if (done.Count > 0) _svc.SyncNow(); // the restored files spread to the other instances again
        Load();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        if (MessageBox.Show(this, Loc.T("trash.deleteConfirm", sel.Count), "InstanceSync", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        foreach (var r in sel) _svc.Trash.DeleteForever(r.Entry);
        Load();
    }

    void Empty_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0) return;
        if (MessageBox.Show(this, Loc.T("trash.emptyConfirm", _rows.Count), "InstanceSync", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        _svc.Trash.Clear();
        Load();
    }

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.TrashDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.TrashDir}\"") { UseShellExecute = true });
    }
}
