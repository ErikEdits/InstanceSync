namespace InstanceSync.Core;

/// <summary>
/// Decides which Windows notifications to show. Runs that end close together are put into one message
/// (<see cref="Add"/> collects, <see cref="Flush"/> shows). Warnings (decision needed, big sync, no space) come once each.
/// The tray icon shows them; the self test passes its own <c>show</c>.
/// </summary>
public sealed class Notifier(Func<AppConfig> config, Action<string, string, bool> show, Func<bool> windowActive)
{
    int _copies, _replaced, _deletes, _failed;
    long _bytes;
    readonly List<string> _items = [];
    readonly HashSet<string> _shown = new(StringComparer.Ordinal);

    /// <summary>True when something was collected and a <see cref="Flush"/> should follow.</summary>
    public bool Add(RunSummary s)
    {
        if (s.Changes == 0 && s.Failed == 0) return false;
        _copies += s.Copies;
        _replaced += s.Replaced;
        _deletes += s.Deletes;
        _failed += s.Failed;
        _bytes += s.Bytes;
        foreach (var i in s.Items) if (!_items.Contains(i)) _items.Add(i);
        return true;
    }

    public void Flush()
    {
        var (copies, replaced, deletes, failed, bytes, items) = (_copies, _replaced, _deletes, _failed, _bytes, _items.ToList());
        _copies = _replaced = _deletes = _failed = 0;
        _bytes = 0;
        _items.Clear();
        if (!config().Notify) return;
        if (failed > 0)
        {
            show(Loc.T("notify.errorTitle"), Loc.T("notify.errorText", failed), true);
            return;
        }
        if (copies + replaced + deletes == 0 || windowActive()) return; // the open window shows it already
        var parts = new List<string>();
        if (copies > 0) parts.Add(Loc.T("notify.copied", copies));
        if (replaced > 0) parts.Add(Loc.T("notify.replaced", replaced));
        if (deletes > 0) parts.Add(Loc.T("notify.deleted", deletes));
        var text = string.Join(" · ", parts) + (bytes > 0 ? " · " + PathUtil.FormatBytes(bytes) : "");
        if (items.Count > 0) text += "\n" + string.Join(", ", items);
        show(Loc.T("notify.syncTitle"), text, false);
    }

    /// <summary>Things that wait for the user: each one is shown once.</summary>
    public void CheckWaiting(SyncService svc)
    {
        var cfg = config();
        foreach (var h in svc.Held)
        {
            if (!_shown.Add("held|" + h.StateKey + "|" + h.Instance.Id + "|" + h.Count) || !cfg.Notify) continue;
            var itemId = h.StateKey.Split('|')[0];
            show(Loc.T("tray.heldTitle"), Loc.T("banner.held", ItemSync.ItemName(itemId), h.Instance.Name, h.Count, h.Total), true);
        }
        if (svc.BigWaiting is { } big && _shown.Add("big|" + big.Bytes) && cfg.Notify)
            show(Loc.T("notify.bigTitle"), Loc.T("notify.bigText", PathUtil.FormatBytes(big.Bytes), big.Files, string.Join(", ", big.Items)), true);
        foreach (var text in svc.SpaceProblems)
            if (_shown.Add("space|" + text) && cfg.Notify) show(Loc.T("notify.spaceTitle"), text, true);
    }
}
