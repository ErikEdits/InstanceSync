using System;
using System.Collections.Generic;
using System.Windows;
using InstanceSync.Core;
using Forms = System.Windows.Forms;

namespace InstanceSync.App;

/// <summary>The icon next to the clock. The app keeps running there when the window is closed.</summary>
public sealed class Tray : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly Forms.ToolStripMenuItem _open, _sync, _pause, _exit;
    readonly HashSet<string> _notifiedHeld = new();
    readonly SyncService _svc;

    public Tray(SyncService svc, Action open, Action exit)
    {
        _svc = svc;
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))!.Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream),
            Text = "InstanceSync",
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
        };
        _open = new Forms.ToolStripMenuItem("", null, (_, _) => open());
        _open.Font = new System.Drawing.Font(_open.Font, System.Drawing.FontStyle.Bold);
        _sync = new Forms.ToolStripMenuItem("", null, (_, _) => _svc.SyncNow());
        _pause = new Forms.ToolStripMenuItem("", null, (_, _) => _svc.SetPaused(!_svc.Config.Paused));
        _exit = new Forms.ToolStripMenuItem("", null, (_, _) => exit());
        _icon.ContextMenuStrip.Items.AddRange([_open, _sync, _pause, new Forms.ToolStripSeparator(), _exit]);
        _icon.ContextMenuStrip.Opening += (_, _) => UpdateTexts();
        _icon.DoubleClick += (_, _) => open();
        _icon.BalloonTipClicked += (_, _) => open();
        UpdateTexts();
    }

    void UpdateTexts()
    {
        _open.Text = Loc.T("tray.open");
        _sync.Text = Loc.T("btn.syncNow");
        _pause.Text = Loc.T(_svc.Config.Paused ? "btn.resume" : "btn.pause");
        _exit.Text = Loc.T("tray.exit");
        var status = _svc.Config.Paused ? Loc.T("status.paused") : Loc.T("status.active");
        var text = "InstanceSync – " + status;
        _icon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void Refresh()
    {
        UpdateTexts();
        foreach (var h in _svc.Held)
        {
            var key = h.StateKey + "|" + h.Instance.Id + "|" + h.Count;
            if (!_notifiedHeld.Add(key)) continue;
            var item = h.StateKey.Split('|')[0];
            var def = _svc.Config.AllItems().FirstOrDefaultById(item);
            var name = def != null ? ItemSync.ItemName(def) : item;
            _icon.ShowBalloonTip(8000, Loc.T("tray.heldTitle"), Loc.T("banner.held", name, h.Instance.Name, h.Count, h.Total), Forms.ToolTipIcon.Warning);
        }
    }

    public void ShowHint(string title, string text) => _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

public static class ItemDefExtensions
{
    public static SyncItemDef? FirstOrDefaultById(this IReadOnlyList<SyncItemDef> items, string id)
    {
        foreach (var i in items) if (i.Id == id) return i;
        return null;
    }
}
