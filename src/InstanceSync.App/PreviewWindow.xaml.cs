using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using InstanceSync.Core;

namespace InstanceSync.App;

public sealed class ChipVm
{
    public required string Text { get; init; }
    public required Brush Soft { get; init; }
    public required Brush Strong { get; init; }
}

public sealed class PreviewRowVm
{
    public required string Name { get; init; }
    public List<ChipVm> Chips { get; } = [];
}

/// <summary>Shows what applying a new selection will copy, delete or replace before anything happens.</summary>
public partial class PreviewWindow : Window
{
    readonly SyncService _svc;
    readonly AppConfig _draft;

    public PreviewWindow(SyncService svc, AppConfig draft)
    {
        InitializeComponent();
        Ui.UseDarkTitleBar(this);
        _svc = svc;
        _draft = draft;
        NoteText.Text = Loc.T("preview.trashNote", draft.TrashDays);
        Loaded += async (_, _) => await LoadAsync();
    }

    async Task LoadAsync()
    {
        List<ItemResult> results;
        try { results = await Task.Run(() => _svc.Preview(_draft)); }
        catch (Exception ex)
        {
            LoadingText.Text = ex.Message;
            return;
        }
        LoadingText.Visibility = Visibility.Collapsed;
        ApplyButton.IsEnabled = true;

        if (_draft.ActiveItems().Count == 0 || _draft.SelectedInstances.Count < 2)
        {
            NothingText.Text = Loc.T(_draft.ActiveItems().Count == 0 ? "preview.none" : "banner.needTwo");
            NothingText.Visibility = Visibility.Visible;
            return;
        }

        var rows = new List<PreviewRowVm>();
        var details = new List<string>();
        foreach (var group in results.GroupBy(r => r.Item.Id))
        {
            var item = group.First().Item;
            var name = ItemSync.ItemName(item);
            var copies = group.Sum(r => r.Copies - r.Replaced);
            var replaced = group.Sum(r => r.Replaced);
            var deletes = group.Sum(r => r.Deletes);
            var waiting = group.Max(r => r.Waiting);
            var held = group.Sum(r => r.Held.Sum(h => h.Count));
            var bytes = group.Sum(r => r.Bytes);
            var touched = group.Sum(r => r.Touched);
            var otherVersion = group.Sum(r => r.OtherVersion);
            var otherMc = group.Sum(r => r.OtherMc);
            var downloads = group.Sum(r => r.Downloads);
            var mcWaiting = group.Sum(r => r.McWaiting);
            var row = new PreviewRowVm { Name = name };
            if (copies > 0) row.Chips.Add(Chip(Loc.T("preview.copy", copies, PathUtil.FormatBytes(bytes)), "Accent"));
            if (touched > 0) row.Chips.Add(Chip(Loc.T("preview.touch", touched), "Faint"));
            if (downloads > 0) row.Chips.Add(Chip(Loc.T("preview.downloads", downloads), "Accent"));
            if (otherVersion > 0) row.Chips.Add(Chip(Loc.T("preview.otherVersion", otherVersion), "Faint"));
            if (otherMc > 0) row.Chips.Add(Chip(Loc.T("preview.otherMc", otherMc), "Faint"));
            if (mcWaiting > 0) row.Chips.Add(Chip(Loc.T("preview.mcWaiting", mcWaiting), "Info"));
            if (replaced > 0) row.Chips.Add(Chip(Loc.T("preview.replace", replaced), "Warn"));
            if (deletes > 0) row.Chips.Add(Chip(Loc.T("preview.delete", deletes), "Danger"));
            if (held > 0) row.Chips.Add(Chip(Loc.T("preview.held", held), "Danger"));
            if (waiting > 0) row.Chips.Add(Chip(Loc.T("preview.waiting", waiting), "Info"));
            if (row.Chips.Count == 0) row.Chips.Add(Chip(Loc.T("preview.nothing"), "Faint"));
            rows.Add(row);
            foreach (var r in group)
                foreach (var l in r.Lines) details.Add(name + ": " + l);
        }
        SummaryList.ItemsSource = rows;
        ShowTotals(results);
        DetailList.ItemsSource = details.Count > 0 ? details : [Loc.T("preview.nothing")];
    }

    /// <summary>Total amount, what each drive needs against what is free, and a warning for very big syncs.</summary>
    void ShowTotals(List<ItemResult> results)
    {
        var copies = results.Sum(r => r.Copies);
        var bytes = results.Sum(r => r.Bytes);
        if (copies == 0 && bytes == 0) return;
        TotalText.Text = Loc.T("preview.total", copies, PathUtil.FormatBytes(bytes));
        var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in results)
            foreach (var (drive, b) in r.BytesByDrive)
                need[drive] = need.GetValueOrDefault(drive) + b;
        var free = _svc.FreeSpaces(_svc.Instances.Where(i => _draft.SelectedInstances.Contains(i.Id)));
        var lines = new List<ChipVm>();
        foreach (var (drive, b) in need.OrderBy(kv => kv.Key))
        {
            if (b <= 0) continue;
            var f = free.TryGetValue(drive, out var x) ? x : long.MaxValue;
            var low = f != long.MaxValue && b + SyncContext.SpaceReserve > f;
            var freeText = f == long.MaxValue ? "?" : PathUtil.FormatBytes(f);
            lines.Add(Chip(Loc.T(low ? "preview.driveLow" : "preview.drive", drive, PathUtil.FormatBytes(b), freeText), low ? "Danger" : "Sub"));
        }
        DriveList.ItemsSource = lines;
        if (bytes > 1L << 30)
        {
            BigText.Text = Loc.T("preview.big");
            BigText.Visibility = Visibility.Visible;
        }
        TotalPanel.Visibility = Visibility.Visible;
    }

    static ChipVm Chip(string text, string color) => new()
    {
        Text = text,
        Strong = Ui.Res<Brush>(color),
        Soft = Ui.Res<Brush>(color switch { "Accent" => "AccentSoft", "Warn" => "WarnSoft", "Danger" => "DangerSoft", "Info" => "InfoSoft", _ => "Chip" }),
    };

    void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
