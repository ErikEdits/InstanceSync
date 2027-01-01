using System.Text;

namespace InstanceSync.Core;

// Pack updates: a newer version of a pack in one instance goes to the instances that have an older version of it
// (the file itself for the same Minecraft version, else the version for theirs), and a pack for another Minecraft
// version is swapped for the right one. The old file goes to the tool trash, a switched-on pack stays switched on,
// and the run can be taken back like any other.
public static partial class ItemSync
{
    /// <summary>One pack file in one instance that is swapped for another version of the same pack.</summary>
    sealed class PackSwap
    {
        public required Replica Target { get; init; }
        public required string OldKey { get; init; }
        /// <summary>The old file name in the pack folder.</summary>
        public required string OldName { get; init; }
        /// <summary>The new file name.</summary>
        public required string Name { get; init; }
        public string Key => PathUtil.RelKey(Name);
        /// <summary>Copied from here (the new version in another instance, or the same Modrinth file there).</summary>
        public string? CopyFrom { get; init; }
        public string? FromName { get; init; }
        /// <summary>Else loaded from Modrinth; a copy of a Modrinth file is checked against it too.</summary>
        public MrVersion? Download { get; init; }
        public required long Size { get; init; }
        /// <summary>Key of the new version it follows (an update); null for a pack for another Minecraft version.</summary>
        public string? Leader { get; init; }
        /// <summary>The target's own version for its Minecraft version (it stays there), not the file of the leader.</summary>
        public bool Variant { get; init; }
        public bool Ok { get; set; }
        public string? NewValue { get; set; }
    }

    static bool IsZipTop(string key) => key.EndsWith(".zip", StringComparison.Ordinal) && !key.Contains('/');

    /// <summary>
    /// true: <paramref name="b"/> is a newer version of the pack than <paramref name="a"/>; false: it is not; null: cannot
    /// tell. On Modrinth by release date (a version for an older Minecraft version is no update: that is the launcher
    /// picking the version for its own), else by the version numbers in the names.
    /// </summary>
    static bool? Newer(MrVersion? mb, string b, MrVersion? ma, string a)
    {
        if (mb != null && ma != null && mb.ProjectId == ma.ProjectId)
        {
            if (mb.Id == ma.Id) return false;
            if (McMax(mb) is { } xb && McMax(ma) is { } xa && PackVersions.Compare(xb, xa) < 0) return false;
            if (mb.Published == default || ma.Published == default) return null;
            return mb.Published > ma.Published;
        }
        if (PackVersions.Of(b) is { } fb && PackVersions.Of(a) is { } fa && fb.Name == fa.Name)
        {
            var c = PackVersions.Compare(fb.Version, fa.Version);
            return c == 0 ? null : c > 0;
        }
        return null;
    }

    /// <summary>The newest release of Minecraft a Modrinth version is for (snapshots are left out).</summary>
    static int[]? McMax(MrVersion v)
    {
        int[]? best = null;
        foreach (var g in v.GameVersions)
        {
            var parts = g.Split('.');
            if (parts.Length < 2 || !parts.All(p => p.Length is > 0 and < 6 && p.All(char.IsAsciiDigit))) continue;
            var n = parts.Select(int.Parse).ToArray();
            if (best == null || PackVersions.Compare(n, best) > 0) best = n;
        }
        return best;
    }

    /// <summary>Remembers that <paramref name="newKey"/> replaced these older versions in this instance.</summary>
    static void AddReplaced(KeyedState st, string id, string newKey, IEnumerable<string> olds,
        Dictionary<string, Dictionary<string, FileEntry>> scans)
    {
        if (!st.Replaced.TryGetValue(id, out var reps)) st.Replaced[id] = reps = new Dictionary<string, List<string>>();
        var list = reps.TryGetValue(newKey, out var have) ? have : [];
        foreach (var k in olds)
            if (k != newKey && !list.Contains(k, StringComparer.Ordinal)) list.Add(k);
        // only what the sync still knows (old versions it forgot cannot come back anyway)
        list.RemoveAll(k => !(st.Base.TryGetValue(k, out var b) && b != null) && !scans.Values.Any(s => s.ContainsKey(k)));
        if (list.Count > 0) reps[newKey] = list;
        else reps.Remove(newKey);
        if (reps.Count == 0) st.Replaced.Remove(id);
    }

    /// <summary>Takes what a pack file stood for out of the instance's variants and replaced lists.</summary>
    internal static List<string> TakeOrigins(KeyedState st, string id, string key)
    {
        var old = new List<string>();
        if (st.Variants.TryGetValue(id, out var vars))
        {
            if (vars.Remove(key, out var o)) old.AddRange(o);
            if (vars.Count == 0) st.Variants.Remove(id);
        }
        if (st.Replaced.TryGetValue(id, out var reps))
        {
            if (reps.Remove(key, out var o)) old.AddRange(o);
            if (reps.Count == 0) st.Replaced.Remove(id);
        }
        return old;
    }

    /// <summary>
    /// Before the sync: pack versions an instance swapped for another version of the same pack since the last run (the
    /// launcher updated it, or the player did). Linked by the name (LIGHT-Shaders 1.9.1 → 1.9.2) or by the Modrinth
    /// project. Such a switch deletes nothing in the other instances (see <see cref="SwitchStaysLocal"/>) and the old
    /// version does not come back there. When the new version is newer, the other instances with an older version of
    /// the pack get it: that is written to <see cref="KeyedState.Updates"/> and done by <see cref="PlanSwaps"/>.
    /// Returns (instance id, old key) of every switch.
    /// </summary>
    static HashSet<(string, string)> FindSwitches(SyncContext ctx, KeyedState st, Dictionary<string, string> roots,
        Dictionary<string, Dictionary<string, FileEntry>> scans)
    {
        var found = new HashSet<(string, string)>();
        var events = new List<(string Id, List<string> Gone, List<string> Added)>();
        foreach (var (id, scan) in scans)
        {
            if (!st.Seen.TryGetValue(id, out var seen) || seen.Count == 0) continue;
            var gone = seen.Keys.Where(k => IsZipTop(k) && !scan.ContainsKey(k)).ToList();
            if (gone.Count == 0) continue;
            var added = scan.Keys.Where(k => IsZipTop(k) && !seen.ContainsKey(k)).ToList();
            if (added.Count > 0) events.Add((id, gone, added));
        }
        if (events.Count == 0) return found;

        var look = ctx.Modrinth;
        string? PathOf(string id, string key) => scans[id].TryGetValue(key, out var e) ? Path.Combine(roots[id], e.Rel) : null;
        MrVersion? Known(string id, string key) =>
            look != null && PathOf(id, key) is { } p && look.Sha1(p) is { } h && look.TryKnown(h, out var v) ? v : null;
        void Identify(IEnumerable<(string Id, string Key)> files)
        {
            if (look == null) return;
            var hashes = files.Select(f => PathOf(f.Id, f.Key)).OfType<string>().Select(look.Sha1).OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (hashes.Count > 0) look.Identify(hashes);
        }
        // a gone version: a copy of it in another instance, or a version that stands for it there
        (string Id, string Key)? CopyOf(string key, string not) =>
            scans.Where(s => s.Key != not && s.Value.ContainsKey(key)).Select(s => ((string, string)?)(s.Key, key)).FirstOrDefault();
        IEnumerable<(string Id, string Key)> StandIns(string key) =>
            st.Variants.Concat(st.Replaced)
                .Where(m => scans.ContainsKey(m.Key))
                .SelectMany(m => m.Value.Where(v => v.Value.Contains(key, StringComparer.Ordinal) && scans[m.Key].ContainsKey(v.Key))
                    .Select(v => (m.Key, v.Key)));

        Identify(events.SelectMany(e => e.Added.Select(k => (e.Id, k))
            .Concat(e.Gone.SelectMany(k => CopyOf(k, e.Id) is { } c ? [c] : StandIns(k)))));

        var updates = new List<(string Id, string Old, string New, MrVersion? Mr, List<string> Olds)>();
        foreach (var (id, gone, added) in events)
            foreach (var x in gone)
            {
                var fx = PackVersions.Of(x);
                var mx = CopyOf(x, id) is { } xc ? Known(xc.Id, xc.Key) : null;
                var px = mx?.ProjectId ?? StandIns(x).Select(s => Known(s.Id, s.Key)?.ProjectId).FirstOrDefault(p => p != null);
                string? lead = null;
                MrVersion? mlead = null;
                foreach (var y in added)
                {
                    var my = Known(id, y);
                    var same = (fx is { } a && PackVersions.Of(y) is { } b && a.Name == b.Name) || (px != null && my?.ProjectId == px);
                    if (!same) continue;
                    if (lead == null || Newer(my, y, mlead, lead) == true) { lead = y; mlead = my; }
                }
                if (lead == null) continue;
                found.Add((id, x));
                // the old version (and what it stood for) does not come back into this instance
                var olds = new List<string> { x };
                olds.AddRange(TakeOrigins(st, id, x));
                AddReplaced(st, id, lead, olds, scans);
                if (ctx.PackUpdates && Newer(mlead, lead, mx, x) != false) updates.Add((id, x, lead, mlead, olds));
            }
        if (updates.Count == 0) return found;

        // the instances with another version of the pack get the new one
        Identify(scans.SelectMany(s => s.Value.Keys.Where(IsZipTop).Select(k => (s.Key, k))));
        foreach (var (id, _, y, my, olds) in updates)
        {
            var fy = PackVersions.Of(y);
            foreach (var (tid, scan) in scans)
            {
                if (tid == id || scan.ContainsKey(y)) continue;
                foreach (var z in scan.Keys.Where(IsZipTop))
                {
                    bool StandsFor(Dictionary<string, Dictionary<string, List<string>>> map) =>
                        map.TryGetValue(tid, out var m) && m.TryGetValue(z, out var o) && o.Any(olds.Contains);
                    var linked = olds.Contains(z) || StandsFor(st.Variants) || StandsFor(st.Replaced) ||
                                 (fy is { } f && PackVersions.Of(z) is { } fz && fz.Name == f.Name) ||
                                 (my != null && Known(tid, z)?.ProjectId == my.ProjectId);
                    if (!linked) continue;
                    if (!st.Updates.TryGetValue(tid, out var map)) st.Updates[tid] = map = new Dictionary<string, string>(StringComparer.Ordinal);
                    map[z] = y;
                }
            }
        }
        return found;
    }

    /// <summary>
    /// A pack version that replaced older ones and is gone from its instance now (and was not swapped for yet another
    /// version, see <see cref="FindSwitches"/>): the pack was taken out there, so the older versions count as taken
    /// out too and go from the other instances as well.
    /// </summary>
    static void ReplacedGone(KeyedState st, Dictionary<string, Dictionary<string, FileEntry>> scans)
    {
        foreach (var (id, reps) in st.Replaced.ToList())
        {
            if (!scans.TryGetValue(id, out var scan)) continue; // not read this time
            foreach (var (key, olds) in reps.ToList())
            {
                if (scan.ContainsKey(key)) continue;
                reps.Remove(key);
                if (!st.Seen.TryGetValue(id, out var seen)) st.Seen[id] = seen = new Dictionary<string, string>();
                foreach (var o in olds)
                    if (st.Base.TryGetValue(o, out var b) && b != null && !seen.ContainsKey(o) && !scan.ContainsKey(o)) seen[o] = b;
            }
            if (reps.Count == 0) st.Replaced.Remove(id);
        }
    }

    /// <summary>
    /// What is swapped this run: the updates still to pass on (<see cref="KeyedState.Updates"/>) and, with
    /// <see cref="SyncContext.FixWrongPacks"/>, packs for another Minecraft version. Copies the normal sync would make of
    /// the same packs into those instances are left out (the swap does them).
    /// </summary>
    static List<PackSwap> PlanSwaps(SyncContext ctx, ItemResult result, SyncItemDef item, string relRoot, DecideResult res,
        IReadOnlyList<Replica> replicas, Dictionary<string, string> roots, Dictionary<string, Dictionary<string, FileEntry>> scans,
        KeyedState st, List<PackDownload> downloads)
    {
        var swaps = new List<PackSwap>();
        var look = ctx.Modrinth;
        // files this run deletes or overwrites anyway are left alone; so are new versions that are deleted now
        var busy = new HashSet<(string, string)>();
        var going = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in res.Decisions)
        {
            if (d.NewValue == null) going.Add(d.Key);
            foreach (var op in d.Ops) busy.Add((op.Target.Id, d.Key));
        }
        Replica? R(string id) => replicas.FirstOrDefault(r => r.Id == id);
        MrVersion? Known(string path) => look != null && look.Sha1(path) is { } h && look.TryKnown(h, out var v) ? v : null;
        bool FixedMc(Instance i) => ctx.MatchMc && i.McFixed && !string.IsNullOrWhiteSpace(i.McVersion);
        bool Taken(Replica t, string oldKey, string newKey) =>
            swaps.Any(s => s.Target == t && (s.OldKey == oldKey || s.Key == newKey)) || busy.Contains((t.Id, oldKey));
        // a file with this content in some instance: copied instead of loaded
        string? LocalCopy(MrFile f, params string[] names)
        {
            foreach (var (id, scan) in scans)
                foreach (var n in names)
                    if (scan.TryGetValue(PathUtil.RelKey(n), out var e) && e.Size == f.Size &&
                        look?.Sha1(Path.Combine(roots[id], e.Rel)) is { } h && h.Equals(f.Sha1, StringComparison.OrdinalIgnoreCase))
                        return Path.Combine(roots[id], e.Rel);
            return null;
        }
        void Skip(string text)
        {
            if (ctx.DryRun) result.Line(text);
        }

        foreach (var (tid, map) in st.Updates.ToList())
        {
            if (!scans.TryGetValue(tid, out var tscan) || R(tid) is not { } t) continue; // not read this time: later
            var tMc = t.Instance.McVersion;
            foreach (var (z, y) in map.ToList())
            {
                if (!tscan.TryGetValue(z, out var ze) || tscan.ContainsKey(y)) { map.Remove(z); continue; } // done another way
                var holders = scans.Where(s => s.Key != tid && s.Value.ContainsKey(y)).Select(s => R(s.Key)).OfType<Replica>().ToList();
                if (holders.Count == 0 || going.Contains(y)) { map.Remove(z); continue; } // the new version is gone again
                var zPath = Path.Combine(roots[tid], ze.Rel);
                var zShown = Path.Combine(relRoot, ze.Rel);
                var tFixed = FixedMc(t.Instance);
                // the same Minecraft version, or an instance that plays every version: the new file itself
                var same = holders.FirstOrDefault(h => !tFixed ||
                    (h.Instance.McFixed && string.Equals(h.Instance.McVersion, tMc, StringComparison.OrdinalIgnoreCase)));
                var ye0 = scans[(same ?? holders[0]).Id][y];
                if (same != null && !tFixed && Known(Path.Combine(roots[same.Id], ye0.Rel)) is { } my0 && Known(zPath) is { } mz0 &&
                    my0.ProjectId == mz0.ProjectId && !my0.GameVersions.Intersect(mz0.GameVersions, StringComparer.OrdinalIgnoreCase).Any())
                {
                    // an instance that plays any version, but the new file is only for other Minecraft versions than its
                    // old one: the version for the one it played last, if that is known
                    if (ctx.MatchMc && !string.IsNullOrWhiteSpace(tMc)) same = null;
                    else { map.Remove(z); continue; }
                }
                var src = same ?? holders[0];
                var ye = scans[src.Id][y];
                var yPath = Path.Combine(roots[src.Id], ye.Rel);
                PackSwap Copy() => new()
                {
                    Target = t, OldKey = z, OldName = ze.Rel, Name = ye.Rel, CopyFrom = yPath, FromName = src.Instance.Name,
                    Size = ye.Size, Leader = y,
                };
                PackSwap? swap = null;
                if (same != null)
                {
                    if (Newer(Known(yPath), y, Known(zPath), z) == true) swap = Copy();
                    else map.Remove(z);
                }
                else if (look?.Sha1(yPath) is not { } ySha) map.Remove(z);
                else if (!look.TryKnown(ySha, out var my))
                {
                    result.McWaiting++;
                    Skip(Loc.T("line.packUpdateWait", zShown, t.Instance.Name));
                    continue;
                }
                else if (my == null)
                {
                    // an own pack: its pack.mcmeta decides
                    var fmt = PackFormats.For(tMc, data: false);
                    var range = item.Id == "resourcepacks" ? PackFormats.Read(yPath) : null;
                    if (fmt != null && range != null && !range.Value.Allows(fmt.Value) && !ctx.OwnPacksAnyVersion)
                    {
                        map.Remove(z);
                        Skip(Loc.T("line.packUpdateMcmeta", zShown, t.Instance.Name, ye.Rel, tMc!));
                    }
                    else if (Newer(null, y, Known(zPath), z) == true) swap = Copy();
                    else map.Remove(z);
                }
                else
                {
                    // another Minecraft version: the new version's version for this one
                    look.Latest([ySha], my.Loaders, tMc!);
                    if (!look.TryLatest(ySha, my.Loaders, tMc!, out var fit))
                    {
                        result.McWaiting++;
                        Skip(Loc.T("line.packUpdateWait", zShown, t.Instance.Name));
                        continue;
                    }
                    var mz = Known(zPath);
                    var zSha = look.Sha1(zPath);
                    bool older;
                    if (fit == null || fit.File.Sha1.Equals(zSha, StringComparison.OrdinalIgnoreCase)) older = false;
                    else if (mz != null && mz.ProjectId == fit.ProjectId)
                        // a version for another Minecraft version is swapped anyway, else only for a newer one
                        older = !mz.GameVersions.Contains(tMc!, StringComparer.OrdinalIgnoreCase) || fit.Published > mz.Published;
                    else older = Newer(null, fit.File.FileName, null, z) != false;
                    if (fit == null) Skip(Loc.T("line.packNoUpdate", zShown, t.Instance.Name, tMc!));
                    if (!older) map.Remove(z);
                    else if (fit!.File.Sha1.Equals(ySha, StringComparison.OrdinalIgnoreCase)) swap = Copy();
                    else if (!SafePackName(fit.File.FileName) || fit.File.Size <= 0) map.Remove(z);
                    else
                    {
                        var name = DownloadName(ctx, fit.File, tMc, [z, y], roots, scans);
                        if (tscan.ContainsKey(PathUtil.RelKey(name))) map.Remove(z);
                        else
                        {
                            var local = LocalCopy(fit.File, name, fit.File.FileName);
                            swap = new PackSwap
                            {
                                Target = t, OldKey = z, OldName = ze.Rel, Name = name, CopyFrom = local, Download = fit,
                                Size = fit.File.Size, Leader = y, Variant = true,
                            };
                        }
                    }
                }
                if (swap != null && !Taken(t, z, swap.Key)) swaps.Add(swap);
            }
            if (map.Count == 0) st.Updates.Remove(tid);
        }

        // packs for another Minecraft version: the right version from Modrinth (as the clean-up would do it)
        if (ctx.FixWrongPacks && ctx.MatchMc && look != null)
        {
            var fixedOnes = replicas.Where(r => scans.ContainsKey(r.Id) && FixedMc(r.Instance)).Select(r => r.Instance).ToList();
            var wrong = fixedOnes.Count == 0 ? null : PackCleanup.FindWrong(fixedOnes, look, folders: [relRoot]);
            foreach (var p in wrong?.Packs ?? [])
            {
                if (p.Fit == null || R(p.Instance.Id) is not { } t) continue;
                var key = PathUtil.RelKey(p.Name);
                if (!scans[t.Id].ContainsKey(key) || !SafePackName(p.Fit.File.FileName) || p.Fit.File.Size <= 0) continue;
                var name = DownloadName(ctx, p.Fit.File, p.Instance.McVersion, [key], roots, scans);
                if (scans[t.Id].ContainsKey(PathUtil.RelKey(name)) || Taken(t, key, PathUtil.RelKey(name))) continue;
                swaps.Add(new PackSwap
                {
                    Target = t, OldKey = key, OldName = p.Name, Name = name, CopyFrom = LocalCopy(p.Fit.File, name, p.Fit.File.FileName),
                    Download = p.Fit, Size = p.Fit.File.Size, Variant = true,
                });
            }
        }

        // the normal sync does not bring these packs into those instances as well
        foreach (var s in swaps)
        {
            foreach (var d in res.Decisions)
                if (d.Key == s.Key || d.Key == s.Leader) d.Ops.RemoveAll(o => o.Target == s.Target && o.Type == OpType.Write);
            downloads.RemoveAll(dl => dl.Target == s.Target && (dl.Key == s.Key || (s.Leader != null && dl.Origins.Contains(s.Leader))));
        }
        return swaps;
    }

    static void DoSwaps(SyncContext ctx, ItemResult result, SyncItemDef item, string stateKey, string relRoot, List<PackSwap> swaps,
        Dictionary<string, string> roots)
    {
        var active = new Dictionary<string, HashSet<string>>();
        foreach (var s in swaps)
        {
            if (ctx.Stopping) { result.Stopped = true; break; }
            var t = s.Target;
            var oldShown = Path.Combine(relRoot, s.OldName);
            var newShown = Path.Combine(relRoot, s.Name);
            if (ctx.IsRunning(t.Instance))
            {
                // the game has its packs open and writes its settings when it closes: done once it is closed
                result.Waiting++;
                result.InUse[t.Id] = (t.Instance, (result.InUse.TryGetValue(t.Id, out var w) ? w.Count : 0) + 1);
                if (ctx.DryRun) result.Line(Loc.T("line.packSwapWait", oldShown, t.Instance.Name, s.Name));
                continue;
            }
            var mark = result.Snapshot();
            result.Copies++;
            result.Replaced++;
            result.Bytes += s.Size;
            if (s.CopyFrom == null) result.Downloads++;
            var mc = t.Instance.McVersion ?? "?";
            result.Line(s.Leader == null ? Loc.T("line.packWrong", oldShown, t.Instance.Name, s.Name, mc)
                : s.Variant ? Loc.T("line.packUpdateMr", oldShown, t.Instance.Name, s.Name, mc)
                : Loc.T("line.packUpdate", oldShown, t.Instance.Name, s.Name, s.FromName ?? ""));
            if (ctx.DryRun) continue;
            var root = roots[t.Id];
            var oldPath = Path.Combine(root, s.OldName);
            var dst = Path.Combine(root, s.Name);
            var tmp = dst + ".isync-tmp";
            ctx.Progress?.Next(dst);
            try
            {
                if (Path.GetFileName(s.Name) != s.Name || File.Exists(dst)) throw new IOException(Loc.T("log.downloadExists"));
                if (s.CopyFrom != null) File.Copy(s.CopyFrom, tmp, overwrite: true);
                else ctx.Modrinth!.Api.Download(s.Download!.File, tmp);
                var len = new FileInfo(tmp).Length;
                var f = s.Download?.File;
                if (len != s.Size || (f != null && (!ModrinthApis.Sha1Of(tmp).Equals(f.Sha1, StringComparison.OrdinalIgnoreCase) ||
                                                    (f.Sha512 != null && !ModrinthApis.Sha512Of(tmp).Equals(f.Sha512, StringComparison.OrdinalIgnoreCase)))))
                    throw new IOException(Loc.T("log.downloadBad"));
                // a copy keeps the date of the file it comes from (the same file everywhere), a download Modrinth's date
                var when = s.CopyFrom != null ? File.GetLastWriteTimeUtc(s.CopyFrom) : s.Download!.Published;
                File.SetLastWriteTimeUtc(tmp, when);
                var oldSize = new FileInfo(oldPath).Length;
                var trashed = ctx.Trash.Put(oldPath, t.Instance, item.Id, oldShown, s.Leader != null ? "updated" : "otherMc");
                try { File.Move(tmp, dst); }
                catch
                {
                    try { ctx.Trash.Restore(trashed); } catch { /* it stays in the trash */ }
                    throw;
                }
                var del = NewOp(item, stateKey, s.OldKey, t.Instance, oldPath, oldShown);
                del.Type = JournalOpType.Delete;
                del.Size = oldSize;
                del.TrashId = trashed.Id;
                ctx.Journal?.Add(del, t.Id);
                var copy = NewOp(item, stateKey, s.Key, t.Instance, dst, newShown);
                copy.Type = JournalOpType.Copy;
                copy.From = s.CopyFrom != null ? s.FromName ?? "Modrinth" : "Modrinth";
                copy.Size = len;
                copy.Mtime = when.Ticks;
                ctx.Journal?.Add(copy, t.Id);
                ctx.Removed?.Invoke(t.Instance, oldShown);
                s.Ok = true;
                s.NewValue = new FileEntry { Rel = s.Name, Size = len, Mtime = File.GetLastWriteTimeUtc(dst) }.Value;
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                Fail(ctx, result, mark, item, s.OldName, t.Instance, ex);
                ctx.Progress?.Finished(s.Size);
                continue;
            }

            // switched on in the game: the new version is switched on instead
            try
            {
                if (!active.TryGetValue(t.Id, out var on)) active[t.Id] = on = PackCleanup.ActivePacks(t.Instance.GameDir);
                if (on.Contains(relRoot.Replace('\\', '/').ToLowerInvariant() + "/" + s.OldName.ToLowerInvariant()))
                    foreach (var (file, text) in PackCleanup.SwitchActive(t.Instance.GameDir, relRoot, s.OldName, s.Name))
                        WriteRecorded(ctx, item, "packswitch|" + Path.GetFileName(file), t.Instance, file, new UTF8Encoding(false).GetBytes(text));
            }
            catch (Exception ex)
            {
                var text = Loc.T("log.failed", ItemName(item), Path.GetFileName(t.Instance.GameDir), t.Instance.Name, ex.Message);
                ctx.Journal?.Note(text, error: true);
                ctx.Log?.Invoke(LogLevel.Warn, text);
            }
            ctx.Progress?.Finished(s.Size);
        }
    }

    /// <summary>After the commit: the old versions only left their instance (nothing to delete elsewhere), the new
    /// ones stand for them there, and the updates that are done are no longer waiting.</summary>
    static void SwapState(KeyedState st, List<PackSwap> swaps)
    {
        var scans = new Dictionary<string, Dictionary<string, FileEntry>>();
        foreach (var s in swaps)
        {
            if (!s.Ok) continue;
            var id = s.Target.Id;
            if (!st.Seen.TryGetValue(id, out var seen)) st.Seen[id] = seen = new Dictionary<string, string>();
            seen.Remove(s.OldKey);
            if (!s.Variant && s.NewValue != null) seen[s.Key] = s.NewValue;
            var olds = new List<string> { s.OldKey };
            olds.AddRange(TakeOrigins(st, id, s.OldKey));
            if (s.Variant)
            {
                if (!st.Variants.TryGetValue(id, out var vars)) st.Variants[id] = vars = new Dictionary<string, List<string>>();
                var origins = (s.Leader != null ? [s.Leader, .. olds] : olds).Distinct(StringComparer.Ordinal)
                    .Where(k => k == s.Leader || k == s.OldKey || (st.Base.TryGetValue(k, out var b) && b != null)).ToList();
                vars[s.Key] = origins;
            }
            else AddReplaced(st, id, s.Key, olds, scans);
            if (st.Updates.TryGetValue(id, out var map))
            {
                map.Remove(s.OldKey);
                if (map.Count == 0) st.Updates.Remove(id);
            }
        }
    }
}
