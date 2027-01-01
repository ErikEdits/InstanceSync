using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using InstanceSync.Core;

namespace InstanceSync.App;

public partial class SettingsWindow : Window
{
    readonly SyncService _svc;

    public SettingsWindow(SyncService svc)
    {
        InitializeComponent();
        Ui.UseDarkTitleBar(this);
        _svc = svc;
        var cfg = svc.Config;
        LangDe.IsChecked = cfg.Language != "en";
        LangEn.IsChecked = cfg.Language == "en";
        AutostartBox.IsChecked = Autostart.IsEnabled();
        TrashDaysBox.Text = cfg.TrashDays.ToString();
        ConfirmBigBox.Text = cfg.ConfirmAboveMb.ToString();
        NotifyBox.IsChecked = cfg.Notify;
        PacksMatchBox.IsChecked = cfg.PacksMatchVersion;
        OwnPacksBox.IsChecked = cfg.OwnPacksAnyVersion;
        OwnPacksBox.IsEnabled = cfg.PacksMatchVersion;
        FixWrongBox.IsChecked = cfg.FixWrongPacks;
        FixWrongBox.IsEnabled = cfg.PacksMatchVersion;
        PackUpdatesBox.IsChecked = cfg.PackUpdates;
        AboutText.Text = Loc.T("settings.about", Ui.Version) + " · github.com/ErikEdits/InstanceSync";
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _svc.Config;
        cfg.Language = LangEn.IsChecked == true ? "en" : "de";
        if (int.TryParse(TrashDaysBox.Text.Trim(), out var days)) cfg.TrashDays = Math.Clamp(days, 1, 365);
        if (int.TryParse(ConfirmBigBox.Text.Trim(), out var mb)) cfg.ConfirmAboveMb = Math.Clamp(mb, 0, 1_000_000);
        cfg.Notify = NotifyBox.IsChecked == true;
        cfg.PacksMatchVersion = PacksMatchBox.IsChecked == true;
        cfg.OwnPacksAnyVersion = OwnPacksBox.IsChecked == true;
        cfg.FixWrongPacks = FixWrongBox.IsChecked == true;
        cfg.PackUpdates = PackUpdatesBox.IsChecked == true;
        try { Autostart.Set(AutostartBox.IsChecked == true); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Warning); }
        _svc.ApplyConfig(cfg);
        DialogResult = true;
    }

    void PacksMatch_Click(object sender, RoutedEventArgs e) => OwnPacksBox.IsEnabled = FixWrongBox.IsEnabled = PacksMatchBox.IsChecked == true;

    void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.Home);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Home}\"") { UseShellExecute = true });
    }
}
