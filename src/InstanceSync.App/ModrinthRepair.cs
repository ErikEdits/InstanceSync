using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using InstanceSync.Core;

namespace InstanceSync.App;

/// <summary>"Repair Modrinth": removes records of vanished packs from the Modrinth App database.</summary>
public static class ModrinthRepair
{
    public static async Task Run(Window owner, SyncService svc)
    {
        owner.IsEnabled = false;
        try
        {
            var rows = await Task.Run(svc.FindModrinthDead);
            if (rows.Count == 0)
            {
                MessageBox.Show(owner, Loc.T("modrinth.none"), Loc.T("modrinth.title"), MessageBoxButton.OK, MessageBoxImage.Information);
                svc.RefreshModrinth();
                return;
            }
            var per = rows.GroupBy(r => r.Instance.Name).OrderByDescending(g => g.Count()).ToList();
            var lines = per.Take(8).Select(g => $"• {g.Key}: {g.Count()}").ToList();
            if (per.Count > 8) lines.Add(Loc.T("modrinth.more", per.Count - 8));
            if (MessageBox.Show(owner, Loc.T("modrinth.confirm", rows.Count, string.Join("\n", lines)), Loc.T("modrinth.title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            // the app must be closed: InstanceSync never ends it by itself
            while (await Task.Run(ModrinthDb.AppRunning))
                if (MessageBox.Show(owner, Loc.T("modrinth.running"), Loc.T("modrinth.title"), MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                    return;
            var res = await Task.Run(svc.RepairModrinth);
            if (res.Errors.Count > 0)
                MessageBox.Show(owner, string.Join("\n", res.Errors.Take(6)), Loc.T("modrinth.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(owner, Loc.T("modrinth.done", res.Removed), Loc.T("modrinth.title"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, Loc.T("modrinth.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { owner.IsEnabled = true; }
    }
}
