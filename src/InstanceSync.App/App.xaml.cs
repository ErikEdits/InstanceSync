using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InstanceSync.Core;

namespace InstanceSync.App;

public partial class App : Application
{
    public static SyncService Service { get; private set; } = null!;
    public static Tray? TrayIcon { get; private set; }
    public static bool Exiting { get; private set; }

    MainWindow? _window;
    Mutex? _single;
    Mutex? _installerMutex;
    EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUiException;
        var args = e.Args;

        var renderIdx = Array.IndexOf(args, "--render");
        if (renderIdx >= 0 && renderIdx + 1 < args.Length)
        {
            RenderForDevelopment(args[renderIdx + 1], args);
            return;
        }

        var hash = AppPaths.HomeHash;
        _single = new Mutex(true, @"Local\InstanceSync_" + hash, out var first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\InstanceSync_Show_" + hash);
        if (!first)
        {
            _showEvent.Set(); // bring the running copy to the front
            Shutdown();
            return;
        }
        _installerMutex = new Mutex(false, "InstanceSync_Running"); // the installer waits for this to disappear
        new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(ShowMain);
        }) { IsBackground = true, Name = "show listener" }.Start();

        var cfg = AppConfig.Load();
        Loc.I.Language = cfg.Language;
        Service = new SyncService(cfg);
        TrayIcon = new Tray(Service, () => Dispatcher.BeginInvoke(ShowMain), () => Dispatcher.BeginInvoke(ExitApp));
        Service.Changed += () => Dispatcher.BeginInvoke(() => TrayIcon?.Refresh());
        Task.Run(Service.Start);

        if (!args.Contains("--minimized")) ShowMain();
    }

    public void ShowMain()
    {
        _window ??= new MainWindow(Service);
        if (!_window.IsVisible) _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;
        _window.Topmost = false;
        _window.Focus();
    }

    public void ExitApp()
    {
        Exiting = true;
        TrayIcon?.Dispose();
        try { Service.Dispose(); } catch { /* ignore */ }
        _window?.Close();
        Shutdown();
    }

    void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Home);
            File.AppendAllText(Path.Combine(AppPaths.Home, "crash.txt"), $"{DateTime.Now:u}\n{e.Exception}\n\n");
        }
        catch { /* ignore */ }
        MessageBox.Show(e.Exception.Message, "InstanceSync", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    /// <summary>
    /// Development helper: renders windows to PNG files and exits (checks the layout without touching the screen).
    /// Usage: InstanceSync.exe --render out.png [--view main|preview|trash|settings|flow] [--lang en]
    /// "flow" ticks an extra instance like a user would, renders the pending bar and the preview, applies,
    /// and writes out.png.txt with OK/FAIL lines.
    /// </summary>
    async void RenderForDevelopment(string png, string[] args)
    {
        var view = args.SkipWhile(a => a != "--view").Skip(1).FirstOrDefault() ?? "main";
        var lang = args.SkipWhile(a => a != "--lang").Skip(1).FirstOrDefault();
        var cfg = AppConfig.Load();
        if (lang != null) cfg.Language = lang;
        Service = new SyncService(cfg) { UseLogFallback = false };
        Service.Rescan();
        Service.RefreshRunning();
        if (view != "flow")
        {
            Service.Log(LogLevel.Info, Loc.T("log.started", cfg.SelectedInstances.Count, cfg.ActiveItems().Count));
            Service.Log(LogLevel.Success, ItemSync.ItemName(SyncItemDef.Schematics) + ": " + Loc.T("line.copy", "schematics\\base.litematic", "OPSUCHT (6)", "OPSUCHT (10)"));
            Service.Log(LogLevel.Warn, Loc.T("log.failed", ItemSync.ItemName(SyncItemDef.ResourcePacks), "Faithful.zip", "OPSUCHT (2)", "in use"));
        }

        var report = new System.Text.StringBuilder();
        void Check(bool ok, string what) => report.AppendLine((ok ? "OK   " : "FAIL ") + what);
        try
        {
            if (view == "flow")
            {
                var main = new MainWindow(Service);
                ShowOffscreen(main);
                await Task.Delay(2500);
                var vm = (MainVm)main.DataContext;
                Check(!vm.HasPending, "no pending bar at start");
                var extra = vm.AllInstances.First(i => i.Name == "All Of Create");
                extra.Selected = true;
                vm.Items.First(i => i.Def.Id == "resourcepacks").Enabled = true;
                await Task.Delay(800);
                Check(vm.HasPending, "ticking an instance shows the pending bar");
                RenderToPng(main, png.Replace(".png", "-1-pending.png"));
                var draft = vm.BuildDraft();
                Check(draft.SelectedInstances.Contains(extra.Id) && draft.EnabledItems.Contains("resourcepacks"), "draft contains the new choices");
                Check(!Service.Config.SelectedInstances.Contains(extra.Id), "nothing saved before applying");
                var preview = new PreviewWindow(Service, draft);
                ShowOffscreen(preview);
                await Task.Delay(4000);
                RenderToPng(preview, png.Replace(".png", "-2-preview.png"));
                preview.Close();
                var basis = System.IO.Path.Combine(extra.Path, "schematics", "Basis.litematic");
                Check(!File.Exists(basis), "preview copied nothing");
                Service.ApplyConfig(draft);
                await Task.Run(() => Service.RunNow());
                vm.Reload();
                await Task.Delay(1500);
                Check(File.Exists(basis), "after applying, the schematic arrived in the new instance");
                Check(Directory.GetFiles(System.IO.Path.Combine(extra.Path, "resourcepacks")).Length >= 12, "resource packs arrived in the new instance");
                Check(!vm.HasPending, "pending bar gone after applying");
                Check(Service.Config.SelectedInstances.Contains(extra.Id), "selection saved");
                Loc.I.Language = "en";
                await Task.Delay(800);
                Check(vm.Items.First(i => i.Def.Id == "servers").Name == "Server list", "language switch updates the lists");
                RenderToPng(main, png.Replace(".png", "-3-applied-en.png"));
            }
            else
            {
                Window w = view switch
                {
                    "preview" => new PreviewWindow(Service, cfg),
                    "trash" => new TrashWindow(Service),
                    "settings" => new SettingsWindow(Service),
                    _ => new MainWindow(Service),
                };
                ShowOffscreen(w);
                await Task.Delay(view == "preview" ? 6000 : 4000);
                RenderToPng(w, png);
            }
        }
        catch (Exception ex) { Check(false, ex.ToString()); }
        File.WriteAllText(png + ".txt", report.ToString());
        Exiting = true;
        foreach (Window w in Windows) w.Close();
        Shutdown();
    }

    static void ShowOffscreen(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -20000;
        w.Top = -20000;
        w.ShowInTaskbar = false;
        w.Show();
    }

    void RenderToPng(Window w, string png)
    {
        var content = (FrameworkElement)w.Content;
        content.UpdateLayout();
        var width = w.ActualWidth;
        var height = w.ActualHeight;
        var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((Brush)Resources["Bg"], null, new Rect(0, 0, width, height));
            var m = content.Margin;
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(m.Left, m.Top, content.ActualWidth, content.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(png);
        enc.Save(fs);
    }
}
