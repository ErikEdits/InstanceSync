using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Microsoft.Win32;
using InstanceSync.Core;

namespace InstanceSync.App;

public sealed class NotEmptyToVisibility : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string s && s.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolToVisibility : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>"Start with Windows" via the current user's Run key. Disabled while testing with a fake data folder.</summary>
public static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "InstanceSync";

    static bool Testing => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("INSTANCESYNC_HOME"));

    public static bool IsEnabled()
    {
        if (Testing) return false;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(ValueName) is string s && s.Length > 0;
        }
        catch { return false; }
    }

    public static void Set(bool enabled)
    {
        if (Testing) return;
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
        else k.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

public static class Ui
{
    public static T Res<T>(string key) where T : class => (T)Application.Current.Resources[key];

    public static string ReasonText(string reason) => Loc.T("trash.reason." + reason);

    public static string Version =>
        typeof(Ui).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Gives this window a dark title bar (Windows 10 2004+ / 11). Only affects this window.</summary>
    public static void UseDarkTitleBar(Window w)
    {
        w.SourceInitialized += (_, _) =>
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int)); // older Windows 10 builds
            }
            catch { /* cosmetic only */ }
        };
    }
}
