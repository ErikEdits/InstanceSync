using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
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
        _vm = new MainVm(svc) { ShowDuplicates = ShowDuplicates, PreviewBig = PreviewBig, RepairModrinth = RepairModrinth };
        DataContext = _vm;
        svc.Logged += e => Dispatcher.BeginInvoke(() => _vm.AddLog(e));
        svc.Changed += () => Dispatcher.BeginInvoke(_vm.OnServiceChanged);
        svc.Journal.Changed += () => Dispatcher.BeginInvoke(_vm.RefreshRuns);
        UpdateProtoToggle();
        Loc.I.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(UpdateProtoToggle);
    }

    GridLength _protoHeight = new(270);
    public bool ProtocolBig { get; private set; }

    void ProtoToggle_Click(object sender, RoutedEventArgs e) => ShowProtocol(!ProtocolBig);

    /// <summary>Big: the log fills the whole window below the header. Small: back to the strip at the bottom.</summary>
    public void ShowProtocol(bool big)
    {
        if (big == ProtocolBig) return;
        ProtocolBig = big;
        if (big)
        {
            _protoHeight = ProtoRow.Height;
            ContentRow.Height = new GridLength(0);
            ProtoRow.Height = new GridLength(1, GridUnitType.Star);
            ProtoSplitter.Visibility = Visibility.Collapsed;
        }
        else
        {
            ContentRow.Height = new GridLength(1, GridUnitType.Star);
            ProtoRow.Height = _protoHeight;
            ProtoSplitter.Visibility = Visibility.Visible;
        }
        UpdateProtoToggle();
    }

    void UpdateProtoToggle()
    {
        ProtoToggleText.Text = (ProtocolBig ? "▼  " : "▲  ") + Loc.T("proto.header");
        ProtoToggle.ToolTip = Loc.T(ProtocolBig ? "proto.smallTip" : "proto.bigTip");
    }

    void SyncNow_Click(object sender, RoutedEventArgs e) => _svc.SyncNow();

    void Pause_Click(object sender, RoutedEventArgs e) => _svc.SetPaused(!_svc.Config.Paused);

    void Trash_Click(object sender, RoutedEventArgs e) => new TrashWindow(_svc) { Owner = this }.ShowDialog();

    void Dups_Click(object sender, RoutedEventArgs e) => ShowDuplicates();

    async void RepairModrinth()
    {
        await ModrinthRepair.Run(this, _svc);
        _vm.UpdateBanners();
    }

    void ShowDuplicates()
    {
        new DuplicatesWindow(_svc) { Owner = this }.ShowDialog();
        _vm.UpdateBanners();
    }

    /// <summary>The big copy that waits: show what it would do, "Apply" lets it run.</summary>
    void PreviewBig()
    {
        if (new PreviewWindow(_svc, _svc.Config) { Owner = this }.ShowDialog() == true) _svc.ApproveBig();
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var draft = _vm.BuildDraft();
        if (new SettingsWindow(_svc) { Owner = this }.ShowDialog() == true)
        {
            draft.Language = _svc.Config.Language;
            draft.TrashDays = _svc.Config.TrashDays;
            draft.ConfirmAboveMb = _svc.Config.ConfirmAboveMb;
            draft.Notify = _svc.Config.Notify;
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

    // ============================================================================================ protocol

    void Stop_Click(object sender, RoutedEventArgs e) => _svc.SetPaused(true);

    void RunHeader_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<System.Windows.Controls.Button>(d) != null) return; // the undo button
        if ((sender as FrameworkElement)?.Tag is RunVm run) run.IsExpanded = !run.IsExpanded;
    }

    static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        for (var cur = d; cur != null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur))
            if (cur is T t) return t;
        return null;
    }

    void RunUndo_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not RunVm run) return;
        StartUndo([run.Record], Loc.T("undo.confirmOne", run.Record.Start, run.SummaryText));
    }

    void UndoAll_Click(object sender, RoutedEventArgs e)
    {
        var runs = _svc.Journal.Runs.Where(r => r.CanUndo).ToList();
        StartUndo(runs, Loc.T("undo.confirmAll", runs.Count));
    }

    void StartUndo(IReadOnlyList<RunRecord> runs, string question)
    {
        if (runs.Count == 0 || _svc.Busy)
        {
            if (runs.Count == 0) MessageBox.Show(this, Loc.T("undo.nothing"), Loc.T("undo.title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _svc.RefreshRunning();
        var running = _svc.RunningAmong(runs);
        if (running.Count > 0)
        {
            MessageBox.Show(this, Loc.T("undo.closeFirst", string.Join(", ", running)), Loc.T("undo.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(this, question, Loc.T("undo.title"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        Task.Run(() => _svc.Undo(runs)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _vm.Reload(_vm.BuildDraft());
            var r = t.Exception == null ? t.Result : null;
            var text = r == null ? t.Exception!.GetBaseException().Message : Loc.T("undo.done", r.Summary());
            if (r is { Errors.Count: > 0 }) text += "\n\n" + string.Join("\n", r.Errors.Take(8));
            MessageBox.Show(this, text, Loc.T("undo.title"), MessageBoxButton.OK,
                r == null || r.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }));
    }

    void ExportRun_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not RunVm run) return;
        var dlg = new SaveFileDialog
        {
            FileName = $"InstanceSync-{run.Record.Start:yyyy-MM-dd_HH-mm-ss}.csv",
            Filter = "CSV (*.csv)|*.csv|Text (*.txt)|*.txt",
        };
        if (dlg.ShowDialog(this) != true) return;
        static string Cell(string? v) => v == null ? "" : v.IndexOfAny([';', '"', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("export.header"));
        foreach (var op in _svc.Journal.ReadOps(run.Record))
            sb.AppendLine(string.Join(";", Cell(op.Time.ToString("yyyy-MM-dd HH:mm:ss")), Cell(Loc.T("op." + op.Type)), Cell(ItemSync.ItemName(op.Item)),
                Cell(op.Instance), Cell(op.Rel), Cell(op.From), op.Size.ToString(), Cell(op.Path)));
        try { File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void OpenJournal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.JournalDir);
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { AppPaths.JournalDir }, UseShellExecute = false });
        }
        catch (Exception ex) { OpenFailed(AppPaths.JournalDir, ex); }
    }

    void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        var file = AppPaths.LogFile;
        if (!File.Exists(file))
        {
            MessageBox.Show(this, Loc.T("proto.noLogFile", file), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch
        {
            // no program is set for .txt files: Notepad is always there
            try { Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { file }, UseShellExecute = false }); }
            catch (Exception ex) { OpenFailed(file, ex); }
        }
    }

    void OpenFailed(string path, Exception ex) =>
        MessageBox.Show(this, Loc.T("proto.openFailed", path, ex.Message), "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Warning);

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
