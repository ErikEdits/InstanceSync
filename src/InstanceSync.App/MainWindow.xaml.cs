using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using InstanceSync.Core;

namespace InstanceSync.App;

public partial class MainWindow : Window
{
    readonly SyncService _svc;
    readonly MainVm _vm;

    public MainWindow(SyncService svc)
    {
        InitializeComponent();
        Ui.UseDarkTitleBar(this);
        _svc = svc;
        _vm = new MainVm(svc);
        DataContext = _vm;
        svc.Logged += e => Dispatcher.BeginInvoke(() => _vm.AddLog(e));
        svc.Changed += () => Dispatcher.BeginInvoke(_vm.OnServiceChanged);
    }

    void SyncNow_Click(object sender, RoutedEventArgs e) => _svc.SyncNow();

    void Pause_Click(object sender, RoutedEventArgs e) => _svc.SetPaused(!_svc.Config.Paused);

    void Trash_Click(object sender, RoutedEventArgs e) => new TrashWindow(_svc) { Owner = this }.ShowDialog();

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var draft = _vm.BuildDraft();
        if (new SettingsWindow(_svc) { Owner = this }.ShowDialog() == true)
        {
            draft.Language = _svc.Config.Language;
            draft.TrashDays = _svc.Config.TrashDays;
            _vm.Reload(draft, clearSummaries: true);
        }
    }

    void Rescan_Click(object sender, RoutedEventArgs e) => Task.Run(_svc.Rescan);

    void AddInstance_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("dlg.addFolderTitle") };
        if (dlg.ShowDialog(this) != true) return;
        var dir = PathUtil.Normalize(dlg.FolderName);
        if (!LauncherScanner.IsGameDir(dir) &&
            MessageBox.Show(this, Loc.T("dlg.notGameDir"), "InstanceSync", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var draft = _vm.BuildDraft();
        var saved = _svc.Config;
        if (!saved.CustomInstanceDirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) saved.CustomInstanceDirs.Add(dir);
        _svc.ApplyConfig(saved); // only adds the folder to the list; selecting it still needs "apply"
        draft.CustomInstanceDirs = saved.CustomInstanceDirs;
        if (!draft.SelectedInstances.Contains(PathUtil.Key(dir))) draft.SelectedInstances.Add(PathUtil.Key(dir));
        _vm.Reload(draft);
    }

    void RemoveInstance_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not InstanceVm inst) return;
        var draft = _vm.BuildDraft();
        var saved = _svc.Config;
        saved.CustomInstanceDirs.RemoveAll(d => PathUtil.Key(d) == inst.Id);
        saved.SelectedInstances.Remove(inst.Id);
        _svc.ApplyConfig(saved);
        draft.CustomInstanceDirs = saved.CustomInstanceDirs;
        draft.SelectedInstances.Remove(inst.Id);
        _vm.Reload(draft);
    }

    void AddExtra_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ExtraVm extra) _vm.AddCustomFolder(extra.Name);
    }

    void AddCustomFolder_Click(object sender, RoutedEventArgs e)
    {
        var first = _vm.AllInstances.FirstOrDefault(i => i.Selected) ?? _vm.AllInstances.FirstOrDefault();
        var dlg = new OpenFolderDialog { Title = Loc.T("dlg.customFolderTitle"), InitialDirectory = first?.Path ?? "" };
        if (dlg.ShowDialog(this) != true) return;
        var picked = PathUtil.Key(dlg.FolderName);
        var owner = _vm.AllInstances
            .Where(i => picked.StartsWith(i.Id + "\\", StringComparison.Ordinal))
            .OrderByDescending(i => i.Id.Length)
            .FirstOrDefault();
        if (owner == null)
        {
            MessageBox.Show(this, Loc.T("dlg.customNotInInstance"), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var rel = Path.GetRelativePath(owner.Path, dlg.FolderName).Replace('\\', '/');
        if (FolderRules.IsForbidden(rel) || rel.StartsWith("saves", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, Loc.T("dlg.customForbidden", rel), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _vm.AddCustomFolder(rel);
    }

    void RemoveCustomFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ItemVm item) _vm.RemoveCustomFolder(item);
    }

    void Apply_Click(object sender, RoutedEventArgs e)
    {
        var draft = _vm.BuildDraft();
        var preview = new PreviewWindow(_svc, draft) { Owner = this };
        if (preview.ShowDialog() != true) return;
        _svc.ApplyConfig(draft);
        _vm.Reload();
    }

    void Discard_Click(object sender, RoutedEventArgs e) => _vm.Reload();

    void BannerPrimary_Click(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.Tag as BannerVm)?.Primary?.Invoke();

    void BannerSecondary_Click(object sender, RoutedEventArgs e) => ((sender as FrameworkElement)?.Tag as BannerVm)?.Secondary?.Invoke();

    void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(AppPaths.LogFile))
            Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (App.Exiting) return;
        if (_vm.HasPending &&
            MessageBox.Show(this, Loc.T("dlg.unsaved"), Loc.T("dlg.unsavedTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        // Closing the window keeps the sync running in the tray.
        e.Cancel = true;
        _vm.Reload();
        Hide();
        var cfg = _svc.Config;
        if (!cfg.TrayHintShown)
        {
            App.TrayIcon?.ShowHint(Loc.T("tray.hintTitle"), Loc.T("tray.hintText"));
            cfg.TrayHintShown = true;
            _svc.ApplyConfig(cfg);
        }
    }
}
