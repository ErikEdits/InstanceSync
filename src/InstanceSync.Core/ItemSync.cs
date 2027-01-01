using System.Security.Cryptography;

namespace InstanceSync.Core;

public enum LogLevel { Info, Success, Warn, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Text);

public sealed class SyncContext
{
    /// <summary>This much space always stays free on a drive; a sync that would need more waits.</summary>
    public const long SpaceReserve = 2L * 1024 * 1024 * 1024;

    public required SyncState State { get; init; }
    public required Trash Trash { get; init; }
    public bool DryRun { get; init; }
    public Func<Instance, bool> IsRunning { get; init; } = _ => false;
    /// <summary>(state key, instance id) → user confirmed a mass deletion.</summary>
    public Func<string, string, bool> AllowMassDelete { get; init; } = (_, _) => false;
    public Action<LogLevel, string>? Log { get; init; }
    /// <summary>True the first time a notice key is seen (the service uses it to avoid repeating the same message).</summary>
    public Func<string, bool> FirstNotice { get; init; } = _ => true;
    /// <summary>Records every change so the run can be taken back. Null in the preview.</summary>
    public RunWriter? Journal { get; init; }
    public RunProgress? Progress { get; init; }
    /// <summary>Set by "pause": the run stops after the file it is working on.</summary>
    public CancellationToken Cancel { get; init; }
    /// <summary>Free bytes on the drive of a path (tests replace it).</summary>
    public Func<string, long> FreeSpace { get; init; } = PathUtil.FreeSpace;
    /// <summary>Set when a drive ran full: nothing more is written in this run.</summary>
    public bool Halted { get; set; }
    public bool Stopping => Halted || Cancel.IsCancellationRequested;
    /// <summary>More than this many bytes in one run wait for the user's OK (long.MaxValue = never ask).</summary>
    public long BigLimit { get; init; } = long.MaxValue;
    /// <summary>A file was taken out of an instance (instance, path below the game folder).</summary>
    public Action<Instance, string>? Removed { get; init; }
    /// <summary>Bytes this run already copies (or is allowed to copy).</summary>
    public long BigUsed { get; set; }
    /// <summary>Resource and shader packs for instances with another Minecraft version are checked (see
    /// <see cref="AppConfig.PacksMatchVersion"/>).</summary>
    public bool MatchMc { get; init; }
    public bool OwnPacksAnyVersion { get; init; }
    /// <summary>See <see cref="AppConfig.PackUpdates"/>.</summary>
    public bool PackUpdates { get; init; }
    /// <summary>See <see cref="AppConfig.FixWrongPacks"/> (only with <see cref="MatchMc"/>).</summary>
    public bool FixWrongPacks { get; init; }
    /// <summary>Asks Modrinth which version fits (null: no pack counts as known on Modrinth).</summary>
    public PackLookup? Modrinth { get; init; }
}

/// <summary>What one sync (or preview) of one item did.</summary>
public sealed class ItemResult
{
    public required SyncItemDef Item { get; init; }
    public string StateKey { get; init; } = "";
    public int Copies { get; set; }
    public int Deletes { get; set; }
    public int Replaced { get; set; }
    /// <summary>Same content already there: only the time stamp was aligned, nothing copied.</summary>
    public int Touched { get; set; }
    public int Failed { get; set; }
    public int Waiting { get; set; }
    /// <summary>Bytes (and copies) that wait for the user's OK because the run would copy a lot at once.</summary>
    public long BigWaiting { get; set; }
    public int BigWaitingFiles { get; set; }
    /// <summary>Packs not copied because the instance already has another version of them.</summary>
    public int OtherVersion { get; set; }
    /// <summary>Packs not copied because they do not fit the instance's Minecraft version.</summary>
    public int OtherMc { get; set; }
    /// <summary>Packs for another Minecraft version that wait because Modrinth could not be asked.</summary>
    public int McWaiting { get; set; }
    /// <summary>Of the copies: loaded from Modrinth in the version for the instance's Minecraft version.</summary>
    public int Downloads { get; set; }
    public long Bytes { get; set; }
    /// <summary>Stopped by "pause" before everything was done.</summary>
    public bool Stopped { get; set; }
    /// <summary>Set when a drive has too little free space for this item (nothing was copied then).</summary>
    public string? NoSpace { get; set; }
    /// <summary>Bytes that would be written per drive ("C:").</summary>
    public Dictionary<string, long> BytesByDrive { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<HeldDeletion> Held { get; } = [];
    public List<string> Lines { get; } = [];
    /// <summary>One line that says what changed (server list), used instead of the counts in the log.</summary>
    public string? Summary { get; set; }
    /// <summary>Instance id → files that a running game keeps open; retried when that game is closed.</summary>
    public Dictionary<string, (Instance Instance, int Count)> InUse { get; } = new(StringComparer.Ordinal);
    public bool HasChanges => Copies + Deletes + Replaced + Touched > 0;

    public readonly record struct Mark(int Copies, int Deletes, int Replaced, int Touched, long Bytes, int Lines, int Downloads);
    public Mark Snapshot() => new(Copies, Deletes, Replaced, Touched, Bytes, Lines.Count, Downloads);
    /// <summary>Takes back the counts and lines of an operation that did not happen after all.</summary>
    public void Rollback(Mark m)
    {
        Copies = m.Copies; Deletes = m.Deletes; Replaced = m.Replaced; Touched = m.Touched; Bytes = m.Bytes; Downloads = m.Downloads;
        if (Lines.Count > m.Lines) Lines.RemoveRange(m.Lines, Lines.Count - m.Lines);
    }

    public void Line(string s)
    {
        if (Lines.Count < 400) Lines.Add(s);
        else if (Lines.Count == 400) Lines.Add("…");
    }

    internal void Need(string targetDir, long bytes)
    {
        var drive = PathUtil.DriveOf(targetDir);
        BytesByDrive[drive] = BytesByDrive.GetValueOrDefault(drive) + bytes;
    }
}

/// <summary>A single-player world found in one or more instances.</summary>
public sealed record WorldInfo(string Key, string Name, IReadOnlyList<string> Instances, long Size, DateTime LastPlayed);

/// <summary>The four kinds of sync: plain folders, the server list, options.txt and single-player worlds.</summary>
public static partial class ItemSync
{
    public static List<ItemResult> Run(SyncContext ctx, SyncItemDef item, IReadOnlyList<Instance> instances, AppConfig cfg)
    {
        var list = new List<ItemResult>();
        switch (item.Kind)
        {
            case ItemKind.Folder:
                foreach (var p in item.Paths)
                {
                    if (ctx.Stopping) break;
                    list.Add(RunFolder(ctx, item, p, instances));
                }
                break;
            case ItemKind.Servers:
                list.Add(RunServers(ctx, item, instances));
                break;
            case ItemKind.Options:
                list.Add(RunOptions(ctx, item, instances, cfg.OptionCategories));
                break;
            case ItemKind.Worlds:
                list.Add(RunWorlds(ctx, item, instances, cfg));
                break;
        }
        foreach (var r in list)
            foreach (var (inst, n) in r.InUse.Values)
            {
                var text = Loc.T("log.waitInUse", ItemName(item), n, inst.Name);
                ctx.Journal?.Note(text, error: false);
                if (ctx.FirstNotice("wait|" + inst.Id + "|" + r.StateKey)) ctx.Log?.Invoke(LogLevel.Info, text);
            }
        return list;
    }

    public static string ItemName(SyncItemDef item) =>
        item.Custom ? Loc.T("item.custom", item.Paths[0]) : Loc.T("item." + item.Id);

    public static string ItemName(string itemId) =>
        itemId.StartsWith("custom:", StringComparison.Ordinal) ? Loc.T("item.custom", itemId[7..]) : Loc.T("item." + itemId);

    static JournalOp NewOp(SyncItemDef item, string stateKey, string key, Instance inst, string path, string rel) => new()
    {
        Item = item.Id, StateKey = stateKey, Key = key, Instance = inst.Name, Path = path, Rel = rel,
    };

    /// <summary>
    /// Checks that every drive keeps <see cref="SyncContext.SpaceReserve"/> free after this item.
    /// If not, the item is not synced at all (and nothing is committed), so it is tried again later.
    /// </summary>
    static bool CheckSpace(SyncContext ctx, ItemResult result)
    {
        foreach (var (drive, bytes) in result.BytesByDrive)
        {
            var free = ctx.FreeSpace(drive + "\\");
            if (free == long.MaxValue || free - bytes >= SyncContext.SpaceReserve) continue;
            result.NoSpace = Loc.T("log.noSpace", ItemName(result.Item), drive, PathUtil.FormatBytes(bytes),
                PathUtil.FormatBytes(Math.Max(0, free)), PathUtil.FormatBytes(SyncContext.SpaceReserve));
            if (ctx.DryRun) return true; // the preview still shows what would happen
            ctx.Journal?.Note(result.NoSpace, error: true);
            if (ctx.FirstNotice("space|" + result.StateKey + "|" + drive)) ctx.Log?.Invoke(LogLevel.Error, result.NoSpace);
            return false;
        }
        return true;
    }

    /// <summary>
    /// A run that would copy more than <see cref="SyncContext.BigLimit"/> waits for the user's OK. Nothing of this item
    /// is done or committed then, so it is all still there for the next run.
    /// </summary>
    static bool CheckBig(SyncContext ctx, ItemResult result, long bytes, int files)
    {
        if (ctx.DryRun || bytes <= 0) return true;
        if (ctx.BigUsed + bytes <= ctx.BigLimit)
        {
            ctx.BigUsed += bytes;
            return true;
        }
        result.BigWaiting = bytes;
        result.BigWaitingFiles = files;
        return false;
    }

    // ============================================================================================ folders

    sealed class FileEntry
    {
        public required string Rel { get; init; }
        public long Size { get; init; }
        public DateTime Mtime { get; init; }
        public string Value => $"{Size}:{PathUtil.MtimeKey(Mtime)}";
    }

    static bool IsIgnoredFile(string name) =>
        name.EndsWith(".isync-tmp", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".ds_store", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("~$", StringComparison.Ordinal);

    static readonly EnumerationOptions Recurse = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    static Dictionary<string, FileEntry> ScanFolder(string root)
    {
        var map = new Dictionary<string, FileEntry>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        foreach (var fi in new DirectoryInfo(root).EnumerateFiles("*", Recurse))
        {
            if (IsIgnoredFile(fi.Name)) continue;
            var rel = Path.GetRelativePath(root, fi.FullName);
            map[PathUtil.RelKey(rel)] = new FileEntry { Rel = rel, Size = fi.Length, Mtime = fi.LastWriteTimeUtc };
        }
        return map;
    }

    static ItemResult RunFolder(SyncContext ctx, SyncItemDef item, string relRoot, IReadOnlyList<Instance> instances)
    {
        var stateKey = item.StateKey(relRoot);
        var result = new ItemResult { Item = item, StateKey = stateKey };
        var st = ctx.State.For(stateKey);
        var roots = new Dictionary<string, string>();
        var scans = new Dictionary<string, Dictionary<string, FileEntry>>();
        var replicas = new List<Replica>();
        var physical = new HashSet<string>();

        foreach (var inst in instances)
        {
            if (ctx.Stopping) { result.Stopped = true; return result; }
            if (!Directory.Exists(inst.GameDir)) continue;
            var root = Path.Combine(inst.GameDir, relRoot);
            if (!physical.Add(PathUtil.PhysicalKey(root))) continue; // shares this folder with another instance already
            Dictionary<string, FileEntry> scan;
            try { scan = ScanFolder(root); }
            catch (Exception ex)
            {
                ctx.Log?.Invoke(LogLevel.Warn, Loc.T("log.readFailed", ItemName(item), inst.Name, ex.Message));
                continue;
            }
            roots[inst.Id] = root;
            scans[inst.Id] = scan;
            replicas.Add(new Replica
            {
                Instance = inst,
                Current = scan.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal),
                CanWrite = true,
                TimeOf = k => scan.TryGetValue(k, out var e) ? e.Mtime : DateTime.MinValue,
            });
        }
        if (replicas.Count < 2) return result;
        var packs = item.Id is "resourcepacks" or "shaderpacks";
        HashSet<(string, string)>? switches = null;
        if (packs)
        {
            switches = FindSwitches(ctx, st, roots, scans);
            VariantsGone(st, scans);
            ReplacedGone(st, scans);
        }

        // (instance, key) → same content as the winning version; remembered so it is not hashed twice
        var same = new Dictionary<(string, string), bool>();
        var res = Reconciler.Decide(stateKey, st, replicas, new ReconcileOptions
        {
            SameContent = (a, b, k) =>
            {
                var v = SameFile(Path.Combine(roots[a.Id], scans[a.Id][k].Rel), Path.Combine(roots[b.Id], scans[b.Id][k].Rel));
                same[(a.Id, k)] = v;
                return v;
            },
            AllowMassDelete = r => ctx.AllowMassDelete(stateKey, r.Id),
        });
        result.Held.AddRange(res.Held);
        DropSourceless(res, replicas);
        var downloads = packs ? KeepOneVersion(ctx, result, item, relRoot, res, replicas, roots, scans, st, switches) : [];
        var swaps = packs ? PlanSwaps(ctx, result, item, relRoot, res, replicas, roots, scans, st, downloads) : [];

        int opsTotal = 0, copyFiles = 0;
        long bytesTotal = 0, copyBytes = 0;
        var maybeSame = new List<(string Target, string Key, string Src, string Dst, long Size)>();
        foreach (var d in res.Decisions)
            foreach (var op in d.Ops)
            {
                opsTotal++;
                if (op.Type != OpType.Write || d.Source == null || !scans[d.Source.Id].TryGetValue(d.Key, out var se)) continue;
                bytesTotal += se.Size;
                result.Need(roots[op.Target.Id], se.Size);
                if (scans[op.Target.Id].TryGetValue(d.Key, out var te) && !op.TrashOld && te.Size == se.Size)
                {
                    // the same content is only a new time stamp, that is no copy
                    if (same.TryGetValue((op.Target.Id, d.Key), out var isSame))
                    {
                        if (isSame) continue;
                    }
                    else maybeSame.Add((op.Target.Id, d.Key, Path.Combine(roots[d.Source.Id], se.Rel), Path.Combine(roots[op.Target.Id], te.Rel), se.Size));
                }
                copyBytes += se.Size;
                copyFiles++;
            }
        foreach (var dl in downloads)
        {
            opsTotal++;
            bytesTotal += dl.Version.File.Size;
            copyBytes += dl.Version.File.Size;
            copyFiles++;
            result.Need(roots[dl.Target.Id], dl.Version.File.Size);
        }
        foreach (var s in swaps)
        {
            opsTotal++;
            bytesTotal += s.Size;
            copyBytes += s.Size;
            copyFiles++;
            result.Need(roots[s.Target.Id], s.Size);
        }
        if (!CheckSpace(ctx, result)) return result;
        if (!ctx.DryRun && maybeSame.Count > 0 && ctx.BigUsed + copyBytes > ctx.BigLimit)
        {
            // Before asking about a big copy, look which of these files are already the same (common after a
            // launcher rewrote its packs). The answer is kept, so the copy below does not compare them again.
            var srcHash = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase); // one source, many targets
            foreach (var m in maybeSame)
            {
                if (ctx.Stopping) break;
                if (!srcHash.TryGetValue(m.Src, out var hs)) srcHash[m.Src] = hs = HashOf(m.Src);
                var hd = hs == null ? null : HashOf(m.Dst);
                var isSame = hs != null && hd != null && hs.AsSpan().SequenceEqual(hd);
                same[(m.Target, m.Key)] = isSame;
                if (!isSame) continue;
                copyBytes -= m.Size;
                copyFiles--;
            }
        }
        if (!CheckBig(ctx, result, copyBytes, copyFiles)) return result;
        ctx.Progress?.BeginItem(ItemName(item), opsTotal, bytesTotal);

        foreach (var d in res.Decisions)
        {
            if (d.Ops.Count == 0) continue;
            var trashed = new Dictionary<string, string>(); // value → trash entry of the first deleted copy
            foreach (var op in d.Ops)
            {
                if (ctx.Stopping) { result.Stopped = true; break; }
                var t = op.Target;
                var troot = roots[t.Id];
                scans[t.Id].TryGetValue(d.Key, out var tEntry);
                var mark = result.Snapshot();
                if (op.Type == OpType.Delete)
                {
                    var rel = tEntry!.Rel;
                    var shown = Path.Combine(relRoot, rel);
                    var path = Path.Combine(troot, rel);
                    result.Deletes++;
                    result.Line(Loc.T("line.delete", shown, t.Instance.Name));
                    if (ctx.DryRun) continue;
                    ctx.Progress?.Next(path);
                    try
                    {
                        var jop = NewOp(item, stateKey, d.Key, t.Instance, path, shown);
                        jop.Size = tEntry.Size;
                        if (trashed.TryGetValue(tEntry.Value, out var firstId))
                        {
                            PathUtil.ClearReadOnly(path);
                            File.Delete(path);
                            jop.Type = JournalOpType.DeleteDup;
                            jop.TrashId = firstId;
                        }
                        else
                        {
                            var e = ctx.Trash.Put(path, t.Instance, item.Id, shown, "deleted");
                            trashed[tEntry.Value] = e.Id;
                            jop.Type = JournalOpType.Delete;
                            jop.TrashId = e.Id;
                        }
                        ctx.Removed?.Invoke(t.Instance, shown);
                        PathUtil.RemoveEmptyParents(Path.GetDirectoryName(path)!, troot);
                        ctx.Journal?.Add(jop, t.Id);
                        op.Ok = true;
                    }
                    catch (Exception ex) { Fail(ctx, result, mark, item, rel, t.Instance, ex); }
                    ctx.Progress?.Finished(0);
                    continue;
                }

                if (d.Source == null || !scans[d.Source.Id].TryGetValue(d.Key, out var sEntry))
                {
                    NoSource(ctx, result, item, Path.Combine(relRoot, d.Key), t.Instance);
                    continue;
                }
                {
                    var rel = tEntry?.Rel ?? sEntry.Rel;
                    var shown = Path.Combine(relRoot, rel);
                    var src = Path.Combine(roots[d.Source.Id], sEntry.Rel);
                    var dst = Path.Combine(troot, rel);

                    // The same content is already there, only the time stamp differs: nothing to copy.
                    var identical = tEntry != null && !op.TrashOld && tEntry.Size == sEntry.Size &&
                                    (same.TryGetValue((t.Id, d.Key), out var known) ? known : !ctx.DryRun && SameFile(dst, src));
                    if (identical)
                    {
                        result.Touched++;
                        result.Line(Loc.T("line.touch", shown, t.Instance.Name));
                        if (ctx.DryRun) continue;
                        ctx.Progress?.Next(dst);
                        try
                        {
                            File.SetLastWriteTimeUtc(dst, sEntry.Mtime);
                            var jop = NewOp(item, stateKey, d.Key, t.Instance, dst, shown);
                            jop.Type = JournalOpType.Touch;
                            jop.From = d.Source.Instance.Name;
                            jop.Size = sEntry.Size;
                            jop.Mtime = sEntry.Mtime.Ticks;
                            jop.OldMtime = tEntry!.Mtime.Ticks;
                            ctx.Journal?.Add(jop, t.Id);
                            op.Ok = true;
                        }
                        catch (Exception ex) { Fail(ctx, result, mark, item, rel, t.Instance, ex); }
                        ctx.Progress?.Finished(sEntry.Size);
                        continue;
                    }

                    if (op.TrashOld)
                    {
                        result.Replaced++;
                        result.Line(Loc.T("line.replace", shown, t.Instance.Name, d.Source.Instance.Name));
                    }
                    else result.Line(Loc.T("line.copy", shown, d.Source.Instance.Name, t.Instance.Name));
                    result.Copies++;
                    result.Bytes += sEntry.Size;
                    if (ctx.DryRun) continue;
                    ctx.Progress?.Next(dst);
                    try
                    {
                        var jop = NewOp(item, stateKey, d.Key, t.Instance, dst, shown);
                        jop.From = d.Source.Instance.Name;
                        jop.Size = sEntry.Size;
                        jop.Mtime = sEntry.Mtime.Ticks;
                        if (op.TrashOld && File.Exists(dst))
                        {
                            var e = ctx.Trash.Put(dst, t.Instance, item.Id, shown, "replaced");
                            try { jop.CreatedDir = CopyFile(src, dst, sEntry.Mtime); }
                            catch
                            {
                                try { ctx.Trash.Restore(e); } catch { /* it stays in the trash */ }
                                throw;
                            }
                            jop.Type = JournalOpType.Replace;
                            jop.TrashId = e.Id;
                            jop.OldSize = e.Size;
                        }
                        else if (File.Exists(dst))
                        {
                            // An older version that was not changed here: kept so the run can be taken back.
                            jop.Type = JournalOpType.Update;
                            jop.OldSize = tEntry?.Size ?? 0;
                            jop.Backup = ctx.Journal?.NewStorePath(Path.GetFileName(dst));
                            jop.CreatedDir = CopyFile(src, dst, sEntry.Mtime, jop.Backup);
                        }
                        else
                        {
                            jop.Type = JournalOpType.Copy;
                            jop.CreatedDir = CopyFile(src, dst, sEntry.Mtime);
                        }
                        ctx.Journal?.Add(jop, t.Id);
                        op.Ok = true;
                    }
                    catch (Exception ex) { Fail(ctx, result, mark, item, rel, t.Instance, ex); }
                    ctx.Progress?.Finished(sEntry.Size);
                }
            }
            if (result.Stopped) break;
        }
        if (!result.Stopped) LoadDownloads(ctx, result, item, stateKey, relRoot, downloads, roots, scans, st);
        if (!result.Stopped) DoSwaps(ctx, result, item, stateKey, relRoot, swaps, roots);

        if (!ctx.DryRun)
        {
            Reconciler.Commit(st, replicas, res);
            SwapState(st, swaps);
        }
        return result;
    }

    /// <summary>Loads the packs for other Minecraft versions from Modrinth (or copies the same file from an instance
    /// that has it already) and checks every file against its hash.</summary>
    static void LoadDownloads(SyncContext ctx, ItemResult result, SyncItemDef item, string stateKey, string relRoot,
        List<PackDownload> downloads, Dictionary<string, string> roots, Dictionary<string, Dictionary<string, FileEntry>> scans, KeyedState st)
    {
        foreach (var dl in downloads)
        {
            if (ctx.Stopping) { result.Stopped = true; break; }
            var t = dl.Target;
            var f = dl.Version.File;
            var shown = Path.Combine(relRoot, dl.Name);
            var dst = Path.Combine(roots[t.Id], dl.Name);
            var mark = result.Snapshot();
            result.Copies++;
            result.Downloads++;
            result.Bytes += f.Size;
            result.Line(Loc.T("line.download", shown, t.Instance.Name, t.Instance.McVersion ?? "?", dl.OriginShown));
            if (ctx.DryRun) continue;
            ctx.Progress?.Next(dst);
            var tmp = dst + ".isync-tmp";
            string? created = null;
            try
            {
                if (File.Exists(dst)) throw new IOException(Loc.T("log.downloadExists"));
                created = EnsureDir(Path.GetDirectoryName(dst)!);
                // the same file in another instance (a second instance with this Minecraft version): no download
                var local = scans.Where(s => s.Key != t.Id && s.Value.TryGetValue(dl.Key, out var e) && e.Size == f.Size)
                    .Select(s => Path.Combine(roots[s.Key], s.Value[dl.Key].Rel))
                    .FirstOrDefault(p => ctx.Modrinth?.Sha1(p) == f.Sha1);
                if (local != null) File.Copy(local, tmp, overwrite: true);
                else ctx.Modrinth!.Api.Download(f, tmp);
                var len = new FileInfo(tmp).Length;
                if (len != f.Size || !ModrinthApis.Sha1Of(tmp).Equals(f.Sha1, StringComparison.OrdinalIgnoreCase) ||
                    (f.Sha512 != null && !ModrinthApis.Sha512Of(tmp).Equals(f.Sha512, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(Loc.T("log.downloadBad"));
                // a copy keeps the date of the file it comes from (the same file everywhere), a download Modrinth's date
                var when = local != null ? File.GetLastWriteTimeUtc(local) : dl.Version.Published;
                File.SetLastWriteTimeUtc(tmp, when);
                File.Move(tmp, dst);
                var jop = NewOp(item, stateKey, dl.Key, t.Instance, dst, shown);
                jop.Type = JournalOpType.Copy;
                jop.From = "Modrinth";
                jop.Size = f.Size;
                jop.Mtime = when.Ticks;
                jop.CreatedDir = created;
                ctx.Journal?.Add(jop, t.Id);
                if (!st.Variants.TryGetValue(t.Id, out var vars)) st.Variants[t.Id] = vars = new Dictionary<string, List<string>>();
                vars[dl.Key] = [.. dl.Origins];
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
                try { if (created != null && !Directory.EnumerateFileSystemEntries(created, "*", SearchOption.AllDirectories).Any(File.Exists)) Directory.Delete(created, true); }
                catch { /* ignore */ }
                Fail(ctx, result, mark, item, dl.Name, t.Instance, ex);
            }
            ctx.Progress?.Finished(f.Size);
        }
    }

    static string TopOf(string key)
    {
        var i = key.IndexOf('/');
        return i < 0 ? key : key[..i];
    }

    static string FirstPart(string rel) => rel.Replace('\\', '/').Split('/')[0];

    /// <summary>A pack that comes from Modrinth in the version for the target's Minecraft version.</summary>
    sealed class PackDownload
    {
        public required Replica Target { get; init; }
        public required MrVersion Version { get; init; }
        /// <summary>Keys of the packs it stands for (their version for another Minecraft version).</summary>
        public required List<string> Origins { get; init; }
        public required string OriginShown { get; init; }
        /// <summary>The file name it gets (Modrinth's, or with the Minecraft version when that name is taken).</summary>
        public required string Name { get; init; }
        public string Key => PathUtil.RelKey(Name);
    }

    /// <summary>
    /// The name a loaded version gets: Modrinth's file name, or with the Minecraft version added ("Pack (26.3).zip")
    /// when another version of the pack has that name somewhere. Two versions under one name would look like one
    /// file that was changed, and the sync would copy one over the other.
    /// </summary>
    static string DownloadName(SyncContext ctx, MrFile f, string? mc, IEnumerable<string> origins,
        Dictionary<string, string> roots, Dictionary<string, Dictionary<string, FileEntry>> scans)
    {
        var key = PathUtil.RelKey(f.FileName);
        var clash = origins.Contains(key, StringComparer.Ordinal);
        foreach (var (id, scan) in scans)
        {
            if (clash) break;
            if (scan.TryGetValue(key, out var e))
                clash = e.Size != f.Size || ctx.Modrinth?.Sha1(Path.Combine(roots[id], e.Rel)) != f.Sha1;
        }
        return clash ? PackCleanup.VersionedName(f.FileName, mc) : f.FileName;
    }

    /// <summary>A pack (top-level entry) that would come into an instance that does not have it yet.</summary>
    sealed class Candidate
    {
        public required Replica Target { get; init; }
        public required string Top { get; init; }
        public required string Shown { get; init; }
        public required Replica Source { get; init; }
        /// <summary>The pack in the source instance (a .zip or a pack folder).</summary>
        public required string SourcePath { get; init; }
        public PackVersions.Family? Family { get; init; }
        public DateTime Time { get; set; }
        public List<(Decision D, Op Op)> Ops { get; } = [];
        public string? Sha1 { get; set; }
        /// <summary>The Modrinth version the source file is.</summary>
        public MrVersion? Known { get; set; }
        /// <summary>Load this instead of copying the source file.</summary>
        public MrVersion? Download { get; set; }
        /// <summary>2 = known to fit the target's Minecraft version, 1 = nobody can tell, 0 = copied against its pack.mcmeta.</summary>
        public int Rank { get; set; } = 1;
        /// <summary>Why it does not come (shown in the preview).</summary>
        public string? Skip { get; set; }
        /// <summary>The target has another version of it already.</summary>
        public string? Other { get; set; }
        /// <summary>Modrinth could not be asked: tried again next run.</summary>
        public bool Wait { get; set; }
        public string Name => Download?.File.FileName ?? Shown;
    }

    /// <summary>
    /// Resource and shader packs: an instance that already has some version of a pack gets no other version of it
    /// (it keeps LIGHT-Shaders 1.9.1; 1.9.0 and 1.9.2 from other instances are not added). An instance without any
    /// version gets only one: with <see cref="SyncContext.MatchMc"/> the one for its Minecraft version (from Modrinth
    /// if needed), else the newest. These rules never delete or replace anything. A skipped copy is simply
    /// not done, so the next run skips it again and nothing is ever deleted because of it.
    /// </summary>
    static List<PackDownload> KeepOneVersion(SyncContext ctx, ItemResult result, SyncItemDef item, string relRoot, DecideResult res,
        IReadOnlyList<Replica> replicas, Dictionary<string, string> roots, Dictionary<string, Dictionary<string, FileEntry>> scans, KeyedState st,
        HashSet<(string, string)>? switches)
    {
        SwitchStaysLocal(res, scans, st, switches);
        KeepVariantsLocal(res, scans, st);
        KeepOriginsOut(res, scans, st);
        DropOrphanVariants(res, replicas, scans, st);
        var deleted = new HashSet<(string, string)>();
        foreach (var d in res.Decisions)
            foreach (var op in d.Ops)
                if (op.Type == OpType.Delete) deleted.Add((op.Target.Id, d.Key));

        // what each instance has (top-level entries) and which pack families stay there after this run's deletions
        var present = new Dictionary<string, HashSet<string>>();
        var stays = new Dictionary<string, Dictionary<string, List<string>>>();
        foreach (var (id, scan) in scans)
        {
            var tops = new HashSet<string>(StringComparer.Ordinal);
            var fams = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (key, entry) in scan)
            {
                var top = TopOf(key);
                tops.Add(top);
                if (deleted.Contains((id, key))) continue;
                if (PackVersions.Of(top) is not { } f) continue;
                if (!fams.TryGetValue(f.Name, out var names)) fams[f.Name] = names = [];
                var shown = FirstPart(entry.Rel);
                if (!names.Contains(shown)) names.Add(shown);
            }
            present[id] = tops;
            stays[id] = fams;
        }

        // copies that would bring a pack into an instance that does not have this entry yet
        var cands = new Dictionary<(string Target, string Top), Candidate>();
        foreach (var d in res.Decisions)
            foreach (var op in d.Ops)
            {
                if (op.Type != OpType.Write || d.Source == null) continue;
                var top = TopOf(d.Key);
                if (present[op.Target.Id].Contains(top)) continue; // the same pack is there already: normal update
                if (!scans[d.Source.Id].TryGetValue(d.Key, out var e)) continue;
                if (!cands.TryGetValue((op.Target.Id, top), out var c))
                {
                    var shown = FirstPart(e.Rel);
                    cands[(op.Target.Id, top)] = c = new Candidate
                    {
                        Target = op.Target, Top = top, Shown = shown, Source = d.Source,
                        SourcePath = Path.Combine(roots[d.Source.Id], shown), Family = PackVersions.Of(top),
                    };
                }
                if (e.Mtime > c.Time) c.Time = e.Mtime;
                c.Ops.Add((d, op));
            }
        if (cands.Count == 0) return [];

        foreach (var c in cands.Values)
            if (c.Family is { } f && stays[c.Target.Id].TryGetValue(f.Name, out var have) && have.Count > 0)
                c.Other = string.Join(", ", have);
        if (ctx.MatchMc) CheckVersions(ctx, item, cands.Values.Where(c => c.Other == null).ToList(), roots, scans);

        // one version per pack and instance (the same family by name, or the same Modrinth project)
        var byVersion = Comparer<int[]>.Create(PackVersions.Compare);
        var downloads = new List<PackDownload>();
        foreach (var list in PackGroups(cands.Values))
        {
            var mc = list[0].Target.Instance.McVersion;
            var keep = list.Where(c => c.Other == null && c.Skip == null && !c.Wait)
                .OrderByDescending(c => c.Rank)
                .ThenByDescending(c => PackVersions.McFit(c.Name, mc))
                .ThenByDescending(c => PackVersions.Of(c.Name)?.Version ?? c.Family?.Version ?? [], byVersion)
                .ThenByDescending(c => c.Time)
                .FirstOrDefault();
            foreach (var c in list)
            {
                if (c == keep && c.Download == null) continue;
                foreach (var (d, op) in c.Ops) d.Ops.Remove(op);
                if (c == keep)
                {
                    // the version for this Minecraft version comes from Modrinth instead
                    var name = DownloadName(ctx, c.Download!.File, c.Target.Instance.McVersion, [c.Top], roots, scans);
                    var dl = downloads.FirstOrDefault(x => x.Target == c.Target && x.Key == PathUtil.RelKey(name));
                    if (dl != null) { if (!dl.Origins.Contains(c.Top)) dl.Origins.Add(c.Top); continue; }
                    if (present[c.Target.Id].Contains(PathUtil.RelKey(name)))
                    {
                        result.OtherVersion++;
                        if (ctx.DryRun) result.Line(Loc.T("line.hasMatch", Path.Combine(relRoot, c.Shown), c.Target.Instance.Name, name));
                        continue;
                    }
                    downloads.Add(new PackDownload { Target = c.Target, Version = c.Download, Origins = [c.Top], OriginShown = c.Shown, Name = name });
                    continue;
                }
                var shown = Path.Combine(relRoot, c.Shown);
                if (c.Wait)
                {
                    result.McWaiting++;
                    if (ctx.DryRun) result.Line(Loc.T("line.modrinthWait", shown, c.Target.Instance.Name));
                }
                else if (c.Skip != null)
                {
                    result.OtherMc++;
                    if (ctx.DryRun) result.Line(c.Skip);
                }
                else
                {
                    result.OtherVersion++;
                    if (ctx.DryRun) result.Line(Loc.T("line.otherVersion", shown, c.Target.Instance.Name, c.Other ?? keep?.Name ?? ""));
                }
            }
        }
        if (ctx.Modrinth is { Offline: true } && result.McWaiting > 0 && !ctx.DryRun)
        {
            var text = Loc.T("log.modrinthOffline", result.McWaiting);
            if (ctx.FirstNotice("modrinth-offline")) ctx.Log?.Invoke(LogLevel.Info, text);
        }
        return downloads;
    }

    /// <summary>Candidates per target that are the same pack: linked by family name or by Modrinth project.</summary>
    static IEnumerable<List<Candidate>> PackGroups(IEnumerable<Candidate> all)
    {
        foreach (var perTarget in all.GroupBy(c => c.Target.Id))
        {
            var list = perTarget.ToList();
            var parent = Enumerable.Range(0, list.Count).ToArray();
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            var first = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
                foreach (var link in new[] { list[i].Family is { } f ? "f\n" + f.Name : null, list[i].Known is { } k ? "p\n" + k.ProjectId : null })
                {
                    if (link == null) continue;
                    if (first.TryGetValue(link, out var j)) parent[Find(i)] = Find(j);
                    else first[link] = i;
                }
            foreach (var g in Enumerable.Range(0, list.Count).GroupBy(Find))
                yield return g.Select(i => list[i]).ToList();
        }
    }

    /// <summary>
    /// The Minecraft version check. A pack that goes into an instance with another (known) Minecraft version:
    /// on Modrinth → the version for that Minecraft version (the same file if it fits, else loaded from Modrinth;
    /// none → it does not come). Not on Modrinth → its pack.mcmeta decides (copied if it allows that version or
    /// cannot tell; with <see cref="SyncContext.OwnPacksAnyVersion"/> always).
    /// </summary>
    static void CheckVersions(SyncContext ctx, SyncItemDef item, List<Candidate> list, Dictionary<string, string> roots,
        Dictionary<string, Dictionary<string, FileEntry>> scans)
    {
        // .minecraft and co. play every version: they get everything as it is
        var fixedOnes = list.Where(c => c.Target.Instance.McFixed && !string.IsNullOrWhiteSpace(c.Target.Instance.McVersion)).ToList();
        if (fixedOnes.Count == 0) return;
        bool SameVersion(Candidate c) => c.Source.Instance.McFixed &&
                                         string.Equals(c.Source.Instance.McVersion, c.Target.Instance.McVersion, StringComparison.OrdinalIgnoreCase);
        var need = fixedOnes.Where(c => !SameVersion(c)).ToList();
        var look = ctx.Modrinth;

        // which Modrinth project each pack is (also for the same version: one project comes only once)
        foreach (var c in fixedOnes)
        {
            if (ctx.Stopping) return;
            if (look != null && c.SourcePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(c.SourcePath))
                c.Sha1 = look.Sha1(c.SourcePath);
        }
        look?.Identify(fixedOnes.Select(c => c.Sha1).OfType<string>());
        foreach (var c in fixedOnes.Where(SameVersion))
        {
            c.Rank = 2; // it is used in an instance with this version
            if (c.Sha1 != null && look!.TryKnown(c.Sha1, out var v)) c.Known = v;
        }

        foreach (var c in need)
        {
            var mc = c.Target.Instance.McVersion!;
            var shown = Path.Combine(item.Paths[0], c.Shown);
            if (c.Sha1 != null)
            {
                if (!look!.TryKnown(c.Sha1, out var mr)) { c.Wait = true; continue; }
                c.Known = mr;
                if (mr != null) continue;
            }
            // not on Modrinth: an own pack
            var fmt = PackFormats.For(mc, data: false);
            var range = item.Id == "resourcepacks" ? PackFormats.Read(c.SourcePath) : null; // shaders have no pack.mcmeta
            if (fmt == null || range == null) c.Rank = 1;
            else if (range.Value.Allows(fmt.Value)) c.Rank = 2;
            else if (ctx.OwnPacksAnyVersion) c.Rank = 0;
            else c.Skip = Loc.T("line.mcmetaNo", shown, c.Target.Instance.Name, mc, range.Value.ToString(), fmt.Value.ToString());
        }

        // the version for each Minecraft version (asked together per Minecraft version and loader)
        var known = need.Where(c => c.Known != null && !c.Wait).ToList();
        foreach (var g in known.GroupBy(c => (c.Target.Instance.McVersion!, string.Join(",", c.Known!.Loaders.Order(StringComparer.Ordinal)))))
            look!.Latest(g.Select(c => c.Sha1!), g.First().Known!.Loaders, g.Key.Item1);
        foreach (var c in known)
        {
            var mc = c.Target.Instance.McVersion!;
            var shown = Path.Combine(item.Paths[0], c.Shown);
            if (!look!.TryLatest(c.Sha1!, c.Known!.Loaders, mc, out var fit)) { c.Wait = true; continue; }
            if (fit == null) { c.Skip = Loc.T("line.noMcVersion", shown, c.Target.Instance.Name, mc); continue; }
            if (fit.File.Sha1.Equals(c.Sha1, StringComparison.OrdinalIgnoreCase)) { c.Rank = 2; continue; }
            if (!SafePackName(fit.File.FileName) || fit.File.Size <= 0) { c.Skip = Loc.T("line.noMcVersion", shown, c.Target.Instance.Name, mc); continue; }
            c.Download = fit;
            c.Rank = 2;
        }

        // the same Modrinth project under another name already in the target
        foreach (var g in fixedOnes.Where(c => c.Known != null && c.Skip == null && !c.Wait).GroupBy(c => c.Target.Id))
        {
            var files = scans[g.Key].Values.Select(e => FirstPart(e.Rel)).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .Select(n => (Name: n, Sha1: look!.Sha1(Path.Combine(roots[g.Key], n))))
                .Where(x => x.Sha1 != null).ToList();
            look!.Identify(files.Select(x => x.Sha1!));
            var projects = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (name, sha1) in files)
                if (look.TryKnown(sha1!, out var v) && v != null) projects.TryAdd(v.ProjectId, name);
            foreach (var c in g)
                if (projects.TryGetValue(c.Known!.ProjectId, out var have)) c.Other = have;
        }
    }

    static bool SafePackName(string name) =>
        name.Length is > 4 and < 200 && name == Path.GetFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !IsIgnoredFile(name) && name.Trim() == name && !name.EndsWith('.');

    /// <summary>A pack loaded from Modrinth for one instance stays there: it is not copied into the others (they
    /// have or get their own version).</summary>
    static void KeepVariantsLocal(DecideResult res, Dictionary<string, Dictionary<string, FileEntry>> scans, KeyedState st)
    {
        if (st.Variants.Count == 0) return;
        foreach (var d in res.Decisions)
        {
            if (!d.Ops.Any(o => o.Type == OpType.Write)) continue;
            var holders = scans.Where(s => s.Value.ContainsKey(d.Key)).Select(s => s.Key).ToList();
            if (holders.Count == 0) continue;
            if (!holders.All(h => st.Variants.TryGetValue(h, out var v) && v.ContainsKey(d.Key))) continue;
            d.Ops.RemoveAll(o => o.Type == OpType.Write);
        }
    }

    /// <summary>An instance that holds its own version of a pack (loaded or replaced for its Minecraft version) does
    /// not get the pack that version stands for.</summary>
    static void KeepOriginsOut(DecideResult res, Dictionary<string, Dictionary<string, FileEntry>> scans, KeyedState st)
    {
        if (st.Variants.Count == 0 && st.Replaced.Count == 0) return;
        static bool StandsFor(Dictionary<string, Dictionary<string, List<string>>> map, string id, Dictionary<string, FileEntry> scan, string key) =>
            map.TryGetValue(id, out var vars) && vars.Any(v => scan.ContainsKey(v.Key) && v.Value.Contains(key, StringComparer.Ordinal));
        foreach (var d in res.Decisions)
            d.Ops.RemoveAll(o => o.Type == OpType.Write && scans.TryGetValue(o.Target.Id, out var scan) &&
                                 (StandsFor(st.Variants, o.Target.Id, scan, d.Key) || StandsFor(st.Replaced, o.Target.Id, scan, d.Key)));
    }

    /// <summary>
    /// Before the sync: a pack loaded from Modrinth that is gone from its instance counts as removing the packs it
    /// stands for, so they go from the other instances too (unless that instance still has another version).
    /// </summary>
    static void VariantsGone(KeyedState st, Dictionary<string, Dictionary<string, FileEntry>> scans)
    {
        foreach (var (id, vars) in st.Variants.ToList())
        {
            if (!scans.TryGetValue(id, out var scan)) continue; // not read this time
            foreach (var (key, origins) in vars.ToList())
            {
                if (scan.ContainsKey(key)) continue;
                vars.Remove(key);
                if (!st.Seen.TryGetValue(id, out var seen)) st.Seen[id] = seen = new Dictionary<string, string>();
                foreach (var o in origins)
                    if (st.Base.TryGetValue(o, out var b) && b != null && !seen.ContainsKey(o)) seen[o] = b;
            }
            if (vars.Count == 0) st.Variants.Remove(id);
        }
    }

    /// <summary>A pack removed everywhere takes its loaded versions for other Minecraft versions with it.</summary>
    static void DropOrphanVariants(DecideResult res, IReadOnlyList<Replica> replicas, Dictionary<string, Dictionary<string, FileEntry>> scans, KeyedState st)
    {
        if (st.Variants.Count == 0) return;
        var byKey = res.Decisions.ToDictionary(d => d.Key, StringComparer.Ordinal);
        bool GoesNow(string k) => byKey.TryGetValue(k, out var d) && d.NewValue == null && st.Base.TryGetValue(k, out var b) && b != null;
        bool StillThere(string k) => !GoesNow(k) && scans.Values.Any(s => s.ContainsKey(k));
        foreach (var vars in st.Variants.Values)
            foreach (var (key, origins) in vars)
            {
                if (!origins.Any(GoesNow) || origins.Any(StillThere)) continue;
                if (!byKey.TryGetValue(key, out var d) || d.NewValue == null) continue;
                d.NewValue = null;
                d.Source = null;
                d.Ops.Clear();
                foreach (var r in replicas)
                    if (r.Current != null && r.CanWrite && !res.IsHeld(r, key) && r.Current.ContainsKey(key))
                        d.Ops.Add(new Op { Target = r, Type = OpType.Delete, TrashOld = true });
            }
    }

    /// <summary>
    /// A pack version that disappears from an instance which still has another version of the same pack (an update
    /// in the launcher, for example the Modrinth App switching "Pack 26.3" to "Pack 1.21.11") is a change of that
    /// instance only: the other instances keep their version, nothing is deleted there.
    /// </summary>
    static void SwitchStaysLocal(DecideResult res, Dictionary<string, Dictionary<string, FileEntry>> scans, KeyedState st,
        HashSet<(string, string)>? switches)
    {
        // pack families each instance has now (top-level entries)
        var families = new Dictionary<string, Dictionary<string, HashSet<string>>>();
        foreach (var (id, scan) in scans)
        {
            var fams = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var key in scan.Keys)
            {
                var top = TopOf(key);
                if (PackVersions.Of(top) is not { } f) continue;
                if (!fams.TryGetValue(f.Name, out var tops)) fams[f.Name] = tops = new(StringComparer.Ordinal);
                tops.Add(top);
            }
            families[id] = fams;
        }
        foreach (var d in res.Decisions)
        {
            if (d.NewValue != null || !d.Ops.Any(o => o.Type == OpType.Delete)) continue;
            if (!st.Base.TryGetValue(d.Key, out var baseVal) || baseVal == null) continue;
            var top = TopOf(d.Key);
            var fam = PackVersions.Of(top);
            if (fam == null && (switches == null || switches.Count == 0)) continue;
            // the instances that deleted it: had it last time, do not have it now
            var deleters = scans.Keys.Where(id => !scans[id].ContainsKey(d.Key) &&
                                                  st.Seen.TryGetValue(id, out var seen) && seen.ContainsKey(d.Key)).ToList();
            if (deleters.Count == 0) continue;
            // by the name, or found by FindSwitches (the same Modrinth project)
            var switched = deleters.All(id => switches?.Contains((id, top)) == true ||
                                              (fam is { } f && families[id].TryGetValue(f.Name, out var tops) && tops.Any(t => t != top)));
            if (!switched) continue;
            d.NewValue = baseVal;
            d.Source = d.Ops.Select(o => o.Target).FirstOrDefault(t => t.Current!.TryGetValue(d.Key, out var v) && v == baseVal);
            d.Ops.Clear();
        }
    }

    static void Fail(SyncContext ctx, ItemResult result, ItemResult.Mark mark, SyncItemDef item, string rel, Instance inst, Exception ex)
    {
        result.Rollback(mark);
        var code = ex is IOException io ? io.HResult & 0xFFFF : 0;
        var sharing = code is 32 or 33; // sharing / lock violation
        if ((sharing || ex is UnauthorizedAccessException) && ctx.IsRunning(inst))
        {
            // A running game keeps files open (resource packs, for example) and Windows then refuses to replace them.
            // Not an error: it is synced again as soon as that game is closed.
            result.Waiting++;
            var n = result.InUse.TryGetValue(inst.Id, out var w) ? w.Count : 0;
            result.InUse[inst.Id] = (inst, n + 1);
            return;
        }
        result.Failed++;
        if (code is 39 or 112) // disk full: stop writing at once
        {
            ctx.Halted = true;
            result.NoSpace = Loc.T("log.diskFull", ItemName(item), inst.Name);
            ctx.Journal?.Note(result.NoSpace, error: true);
            ctx.Log?.Invoke(LogLevel.Error, result.NoSpace);
            return;
        }
        var text = sharing
            ? Loc.T("log.inUse", ItemName(item), rel, inst.Name)
            : Loc.T("log.failed", ItemName(item), rel, inst.Name, ex.Message);
        ctx.Journal?.Note(text, error: true);
        if (ctx.FirstNotice("fail|" + text)) ctx.Log?.Invoke(LogLevel.Warn, text);
    }

    /// <summary>
    /// The agreed version of a file that no instance has any more: there is nothing to copy from. That happens when
    /// each instance that had it removed it in a way that stays local (the clean-up, a version switch in the launcher).
    /// Gone everywhere → it counts as removed; otherwise the instances keep what they have.
    /// </summary>
    static void DropSourceless(DecideResult res, IReadOnlyList<Replica> replicas)
    {
        foreach (var d in res.Decisions)
        {
            if (d.NewValue == null || d.Source != null || !d.Ops.Any(o => o.Type == OpType.Write)) continue;
            d.Ops.RemoveAll(o => o.Type == OpType.Write);
            if (replicas.All(r => r.Current != null && !r.Current.ContainsKey(d.Key))) d.NewValue = null;
        }
    }

    /// <summary>A file that should be copied but whose source is gone: counted and written to the log.</summary>
    static void NoSource(SyncContext ctx, ItemResult result, SyncItemDef item, string shown, Instance target)
    {
        result.Failed++;
        var text = Loc.T("log.noSource", ItemName(item), shown, target.Name);
        ctx.Journal?.Note(text, error: true);
        if (ctx.FirstNotice("fail|" + text)) ctx.Log?.Invoke(LogLevel.Warn, text);
    }

    /// <summary>Creates a folder and returns the top-most folder that did not exist before (null if none).</summary>
    static string? EnsureDir(string dir)
    {
        string? top = null;
        var d = dir;
        while (!string.IsNullOrEmpty(d) && !Directory.Exists(d))
        {
            top = d;
            d = Path.GetDirectoryName(d);
        }
        Directory.CreateDirectory(dir);
        return top;
    }

    /// <summary>
    /// Copies via a temporary file. With <paramref name="backup"/> the old file is moved there first (for undo).
    /// Returns the top-most folder that had to be created.
    /// </summary>
    static string? CopyFile(string src, string dst, DateTime mtimeUtc, string? backup = null)
    {
        var created = EnsureDir(Path.GetDirectoryName(dst)!);
        var tmp = dst + ".isync-tmp";
        try
        {
            File.Copy(src, tmp, overwrite: true);
            File.SetLastWriteTimeUtc(tmp, mtimeUtc);
            if (File.Exists(dst))
            {
                PathUtil.ClearReadOnly(dst);
                if (backup != null)
                {
                    PathUtil.MoveFile(dst, backup);
                    try { File.Move(tmp, dst); }
                    catch
                    {
                        PathUtil.MoveFile(backup, dst);
                        throw;
                    }
                    return created;
                }
            }
            File.Move(tmp, dst, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            try { if (created != null && !Directory.EnumerateFileSystemEntries(created, "*", SearchOption.AllDirectories).Any(File.Exists)) Directory.Delete(created, true); }
            catch { /* ignore */ }
            throw;
        }
        return created;
    }

    static byte[]? HashOf(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SHA256.HashData(f);
        }
        catch { return null; }
    }

    static bool SameFile(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            if (fa.Length != fb.Length) return false;
            using var sa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SHA256.HashData(sa).AsSpan().SequenceEqual(SHA256.HashData(sb));
        }
        catch { return false; }
    }

    static void BackupOnce(SyncContext ctx, Instance inst, string file)
    {
        var key = inst.Id + "|" + Path.GetFileName(file).ToLowerInvariant();
        if (ctx.DryRun || ctx.State.BackedUp.ContainsKey(key) || !File.Exists(file)) return;
        var dir = Path.Combine(AppPaths.BackupDir, PathUtil.SafeName(inst.Name) + "-" + PathUtil.ShortHash(inst.Id));
        Directory.CreateDirectory(dir);
        File.Copy(file, Path.Combine(dir, Path.GetFileName(file) + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss")), overwrite: true);
        ctx.State.BackedUp[key] = DateTime.Now;
    }

    /// <summary>Writes a small file (servers.dat, options.txt) and records the old version for undo.</summary>
    static void WriteRecorded(SyncContext ctx, SyncItemDef item, string stateKey, Instance inst, string path, byte[] data)
    {
        var name = Path.GetFileName(path);
        var jop = NewOp(item, stateKey, "", inst, path, name);
        jop.Type = JournalOpType.FileWrite;
        if (ctx.Journal != null && File.Exists(path))
        {
            jop.Backup = ctx.Journal.KeepCopy(path);
            jop.OldSize = new FileInfo(path).Length;
        }
        PathUtil.AtomicWriteBytes(path, data);
        jop.Size = data.Length;
        jop.Fingerprint = Journal.Sha(data);
        ctx.Journal?.Add(jop, inst.Id);
    }

    // ============================================================================================ servers

    public const string OrderKey = "__order__";

    /// <summary>
    /// Entries a client puts into its own server list by itself, like the advert of the NoRisk Client. They are never
    /// synced: the client that adds them keeps them where they are, every other instance loses them.
    /// </summary>
    static readonly string[] InjectedServers = ["advert.norisk.space"];

    public static bool IsInjectedServer(string key)
    {
        foreach (var h in InjectedServers)
            if (key == h || key.StartsWith(h + ":", StringComparison.Ordinal) || key.StartsWith(h + "#", StringComparison.Ordinal)) return true;
        return false;
    }

    static bool KeepsInjected(Instance i) => i.Launcher.StartsWith("NoRisk", StringComparison.OrdinalIgnoreCase);

    /// <summary>"name (ip)", or only the ip when the name is the default "Minecraft Server".</summary>
    static string ServerLabel(NbtCompound? c, string key)
    {
        var ip = c?.GetString("ip") ?? key;
        var name = System.Text.RegularExpressions.Regex.Replace(c?.GetString("name") ?? "", "§.", "").Trim();
        return name.Length == 0 || name.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase) || name.Equals(ip, StringComparison.OrdinalIgnoreCase)
            ? ip : $"{name} ({ip})";
    }

    sealed class ServerFile
    {
        public NbtCompound? Root { get; init; }
        public Dictionary<string, NbtCompound> Entries { get; } = new(StringComparer.Ordinal);
        public List<string> Order { get; } = [];
        public DateTime Mtime { get; init; }
    }

    public static string ServerValue(NbtCompound c) =>
        $"{c.GetString("name") ?? ""}\u0001{c.GetByte("acceptTextures")?.ToString() ?? "-"}\u0001{c.GetByte("hidden")?.ToString() ?? "-"}";

    static ServerFile ReadServers(string path)
    {
        if (!File.Exists(path)) return new ServerFile();
        var root = NbtIO.Read(File.ReadAllBytes(path), out _);
        var sf = new ServerFile { Root = root, Mtime = File.GetLastWriteTimeUtc(path) };
        if (root["servers"] is NbtList list)
        {
            foreach (var t in list.Items.OfType<NbtCompound>())
            {
                var ip = (t.GetString("ip") ?? "").Trim().ToLowerInvariant();
                var key = ip.Length > 0 ? ip : "name:" + (t.GetString("name") ?? "");
                var k = key; int n = 2;
                while (sf.Entries.ContainsKey(k)) k = key + "#" + n++;
                sf.Entries[k] = t;
                sf.Order.Add(k);
            }
        }
        return sf;
    }

    static ItemResult RunServers(SyncContext ctx, SyncItemDef item, IReadOnlyList<Instance> instances)
    {
        var stateKey = item.StateKey("servers.dat");
        var result = new ItemResult { Item = item, StateKey = stateKey };
        var st = ctx.State.For(stateKey);
        var files = new Dictionary<string, ServerFile>();
        var replicas = new List<Replica>();
        var physical = new HashSet<string>();

        foreach (var inst in instances)
        {
            if (!Directory.Exists(inst.GameDir)) continue;
            var path = Path.Combine(inst.GameDir, "servers.dat");
            if (!physical.Add(PathUtil.Key(path))) continue;
            ServerFile sf;
            try { sf = ReadServers(path); }
            catch (Exception ex)
            {
                ctx.Log?.Invoke(LogLevel.Warn, Loc.T("log.readFailed", ItemName(item), inst.Name, ex.Message));
                continue;
            }
            files[inst.Id] = sf;
            var cur = sf.Entries.Where(kv => !IsInjectedServer(kv.Key)).ToDictionary(kv => kv.Key, kv => ServerValue(kv.Value), StringComparer.Ordinal);
            cur[OrderKey] = string.Join("\n", sf.Order.Where(k => !IsInjectedServer(k)));
            replicas.Add(new Replica { Instance = inst, Current = cur, CanWrite = !ctx.IsRunning(inst), TimeOf = _ => sf.Mtime });
        }
        if (replicas.Count < 2) return result;

        var res = Reconciler.Decide(stateKey, st, replicas, new ReconcileOptions
        {
            AllowMassDelete = r => ctx.AllowMassDelete(stateKey, r.Id),
            MassDeleteMin = 3,
            IsMetaKey = k => k == OrderKey,
        });
        result.Held.AddRange(res.Held);
        var heldReplicas = res.Held.Select(h => h.Instance.Id).ToHashSet();

        // Final list: every key with a value, in the order of the newest change.
        var final = res.Decisions.Where(d => d.Key != OrderKey && d.NewValue != null).ToDictionary(d => d.Key, d => d, StringComparer.Ordinal);
        var orderDecision = res.Decisions.FirstOrDefault(d => d.Key == OrderKey);
        var order = new List<string>();
        foreach (var k in (orderDecision?.NewValue ?? "").Split('\n'))
            if (final.ContainsKey(k) && !order.Contains(k)) order.Add(k);
        foreach (var r in replicas)
            foreach (var k in files[r.Id].Order)
                if (final.ContainsKey(k) && !order.Contains(k)) order.Add(k);
        foreach (var k in final.Keys.OrderBy(k => k, StringComparer.Ordinal))
            if (!order.Contains(k)) order.Add(k);
        var orderValue = string.Join("\n", order);

        if (orderDecision != null)
        {
            orderDecision.NewValue = orderValue;
            orderDecision.Ops.Clear();
            foreach (var t in replicas)
                if (t.CanWrite && !heldReplicas.Contains(t.Id) && t.Current![OrderKey] != orderValue)
                    orderDecision.Ops.Add(new Op { Target = t, Type = OpType.Write });
        }

        // Content for each final key.
        var payload = new Dictionary<string, NbtCompound>(StringComparer.Ordinal);
        foreach (var (k, d) in final)
        {
            NbtCompound? c = null;
            if (d.Source != null && files[d.Source.Id].Entries.TryGetValue(k, out var sc)) c = sc;
            c ??= replicas.Select(r => files[r.Id].Entries.GetValueOrDefault(k)).FirstOrDefault(x => x != null && ServerValue(x) == d.NewValue);
            if (c == null && st.Payload.TryGetValue(k, out var b64))
            {
                try { c = NbtIO.Read(Convert.FromBase64String(b64), out _); } catch { /* ignore */ }
            }
            if (c != null) payload[k] = c;
        }

        // an advert that reached other instances earlier is taken out of them
        bool Clean(Replica t) => !KeepsInjected(t.Instance) && files[t.Id].Order.Any(IsInjectedServer);
        var targets = replicas.Where(t => !heldReplicas.Contains(t.Id) && t.CanWrite &&
                                          (Clean(t) || res.Decisions.Any(d => d.Ops.Any(o => o.Target == t)))).ToList();
        ctx.Progress?.BeginItem(ItemName(item), targets.Count, 0);
        var added = new HashSet<string>(StringComparer.Ordinal);
        var changedKeys = new HashSet<string>(StringComparer.Ordinal);
        var removedKeys = new HashSet<string>(StringComparer.Ordinal);
        var reordered = false;
        var cleaned = false;
        var written = 0;
        foreach (var t in replicas)
        {
            if (heldReplicas.Contains(t.Id)) continue;
            if (ctx.Stopping) { result.Stopped = true; break; }
            var tOps = res.Decisions.SelectMany(d => d.Ops.Where(o => o.Target == t)).ToList();
            var clean = Clean(t);
            if (!t.CanWrite)
            {
                if (clean || res.Decisions.Any(d => d.NewValue != t.Current!.GetValueOrDefault(d.Key))) result.Waiting++;
                continue;
            }
            if (tOps.Count == 0 && !clean) continue;

            var sf = files[t.Id];
            var entryOps = res.Decisions.Where(d => d.Key != OrderKey)
                .SelectMany(d => d.Ops.Where(o => o.Target == t).Select(o => (d.Key, o.Type))).ToList();
            var changed = entryOps.Count(x => x.Type == OpType.Write);
            var removed = entryOps.Count(x => x.Type == OpType.Delete);
            var mark = result.Snapshot();
            result.Line(changed + removed == 0
                ? Loc.T(clean && tOps.Count == 0 ? "line.serversAdvert" : "line.serversOrder", t.Instance.Name)
                : Loc.T("line.servers", t.Instance.Name, changed, removed));
            void Count()
            {
                written++;
                foreach (var (k, type) in entryOps)
                    if (type == OpType.Delete) removedKeys.Add(k);
                    else if (t.Current!.ContainsKey(k)) changedKeys.Add(k);
                    else added.Add(k);
                if (tOps.Any(o => res.Decisions.Any(d => d.Key == OrderKey && d.Ops.Contains(o)))) reordered = true;
                if (clean) cleaned = true;
            }
            if (ctx.DryRun) { Count(); continue; }

            var path = Path.Combine(t.Instance.GameDir, "servers.dat");
            ctx.Progress?.Next(path);
            try
            {
                var list = new NbtList(NbtType.Compound);
                foreach (var k in order)
                {
                    var want = final[k].NewValue;
                    if (sf.Entries.TryGetValue(k, out var own) && ServerValue(own) == want) { list.Items.Add(own); continue; }
                    if (!payload.TryGetValue(k, out var p)) continue;
                    var c = (NbtCompound)p.Clone();
                    if (sf.Entries.TryGetValue(k, out var old) && old["icon"] != null && c["icon"] == null) c["icon"] = old["icon"]!.Clone();
                    list.Items.Add(c);
                }
                // the client that adds the advert keeps it at its place
                if (KeepsInjected(t.Instance))
                    for (int i = 0; i < sf.Order.Count; i++)
                        if (IsInjectedServer(sf.Order[i])) list.Items.Insert(Math.Min(i, list.Items.Count), sf.Entries[sf.Order[i]]);
                var root = (NbtCompound?)sf.Root?.Clone() ?? new NbtCompound();
                root["servers"] = list;
                BackupOnce(ctx, t.Instance, path);
                WriteRecorded(ctx, item, stateKey, t.Instance, path, NbtIO.Write(root));
                foreach (var o in tOps) o.Ok = true;
                Count();
            }
            catch (Exception ex) { Fail(ctx, result, mark, item, "servers.dat", t.Instance, ex); }
            ctx.Progress?.Finished(0);
        }

        // count servers, not instances: "1 removed" and not "7 deleted" when one server goes from 7 lists
        if (written > 0)
        {
            result.Copies += added.Count + changedKeys.Count + (added.Count + changedKeys.Count + removedKeys.Count == 0 ? 1 : 0);
            result.Deletes += removedKeys.Count;
            string Names(IEnumerable<string> keys)
            {
                var labels = keys.Select(k => ServerLabel(payload.GetValueOrDefault(k) ??
                    replicas.Select(r => files[r.Id].Entries.GetValueOrDefault(k)).FirstOrDefault(x => x != null), k)).ToList();
                var shown = string.Join(", ", labels.Take(3).Select(l => Loc.T("servers.q", l)));
                return labels.Count > 3 ? Loc.T("servers.andMore", shown, labels.Count - 3) : shown;
            }
            var parts = new List<string>();
            if (added.Count > 0) parts.Add(Loc.T("servers.added", Names(added)));
            if (changedKeys.Count > 0) parts.Add(Loc.T("servers.changed", Names(changedKeys)));
            if (removedKeys.Count > 0) parts.Add(Loc.T("servers.removed", Names(removedKeys)));
            if (reordered) parts.Add(Loc.T("servers.order"));
            if (cleaned) parts.Add(Loc.T("servers.advert"));
            result.Summary = Loc.T("servers.summary", string.Join(" · ", parts), written);
        }

        if (!ctx.DryRun)
        {
            Reconciler.Commit(st, replicas, res);
            foreach (var (k, c) in payload) st.Payload[k] = Convert.ToBase64String(NbtIO.Write(c));
        }
        return result;
    }

    // ============================================================================================ options

    static ItemResult RunOptions(SyncContext ctx, SyncItemDef item, IReadOnlyList<Instance> instances, IReadOnlyCollection<string> categories)
    {
        var stateKey = item.StateKey("options.txt");
        var result = new ItemResult { Item = item, StateKey = stateKey };
        var st = ctx.State.For(stateKey);
        bool Wanted(string key) => OptionCategories.Categorize(key) is { } c && categories.Contains(c);

        // Keys of categories that were switched off are forgotten, so they are not written any more.
        foreach (var k in st.Base.Keys.Where(k => !Wanted(k)).ToList()) st.Base.Remove(k);
        foreach (var seen in st.Seen.Values)
            foreach (var k in seen.Keys.Where(k => !Wanted(k)).ToList()) seen.Remove(k);

        var lines = new Dictionary<string, List<string>>();
        var newline = new Dictionary<string, string>();
        var replicas = new List<Replica>();
        var names = categories.Contains("packs") ? PackNames(ctx, instances) : [];
        foreach (var inst in instances)
        {
            var path = Path.Combine(inst.GameDir, "options.txt");
            if (!File.Exists(path)) continue; // never started: Minecraft writes it on first start
            string text;
            try { text = File.ReadAllText(path); }
            catch (Exception ex)
            {
                ctx.Log?.Invoke(LogLevel.Warn, Loc.T("log.readFailed", ItemName(item), inst.Name, ex.Message));
                continue;
            }
            newline[inst.Id] = text.Contains("\r\n") ? "\r\n" : "\n";
            var ls = text.Replace("\r\n", "\n").Split('\n').ToList();
            if (ls.Count > 0 && ls[^1].Length == 0) ls.RemoveAt(ls.Count - 1);
            lines[inst.Id] = ls;
            var cur = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var l in ls)
            {
                var i = l.IndexOf(':');
                if (i <= 0) continue;
                var key = l[..i];
                if (!Wanted(key)) continue;
                cur[key] = l[(i + 1)..];
                // another version of a pack (loaded for this Minecraft version) counts as the pack it stands for
                if (key is "resourcePacks" or "incompatibleResourcePacks" && names.TryGetValue(inst.Id, out var nm))
                    cur[key] = MapPackList(cur[key], n => nm.ToCanon.GetValueOrDefault(PathUtil.RelKey(n)));
            }
            var mtime = File.GetLastWriteTimeUtc(path);
            replicas.Add(new Replica { Instance = inst, Current = cur, CanWrite = !ctx.IsRunning(inst), TimeOf = _ => mtime });
        }
        if (replicas.Count < 2) return result;

        var res = Reconciler.Decide(stateKey, st, replicas, new ReconcileOptions { IgnoreDeletions = true });

        ctx.Progress?.BeginItem(ItemName(item), replicas.Count(t => t.CanWrite && res.Decisions.Any(d => d.Ops.Any(o => o.Target == t))), 0);
        foreach (var t in replicas)
        {
            if (ctx.Stopping) { result.Stopped = true; break; }
            var tOps = res.Decisions.SelectMany(d => d.Ops.Where(o => o.Target == t).Select(o => (d, o))).ToList();
            if (!t.CanWrite)
            {
                if (res.Decisions.Any(d => d.NewValue != null && d.NewValue != t.Current!.GetValueOrDefault(d.Key))) result.Waiting++;
                continue;
            }
            if (tOps.Count == 0) continue;
            var mark = result.Snapshot();
            result.Copies += tOps.Count;
            result.Line(Loc.T("line.options", t.Instance.Name, tOps.Count, string.Join(", ", tOps.Take(4).Select(x => x.d.Key)) + (tOps.Count > 4 ? ", …" : "")));
            if (ctx.DryRun) continue;
            var path = Path.Combine(t.Instance.GameDir, "options.txt");
            ctx.Progress?.Next(path);
            try
            {
                var ls = lines[t.Id];
                foreach (var (d, _) in tOps)
                {
                    if (d.NewValue == null) continue;
                    var idx = ls.FindIndex(l => l.StartsWith(d.Key + ":", StringComparison.Ordinal));
                    var value = d.NewValue;
                    if (d.Key is "resourcePacks" or "incompatibleResourcePacks" && names.TryGetValue(t.Id, out var nm))
                        value = MapPackList(value, n => nm.Has.Contains(PathUtil.RelKey(n)) ? null : nm.FromCanon.GetValueOrDefault(PathUtil.RelKey(n)));
                    var line = d.Key + ":" + value;
                    if (idx >= 0) ls[idx] = line; else ls.Add(line);
                }
                BackupOnce(ctx, t.Instance, path);
                var nl = newline[t.Id];
                WriteRecorded(ctx, item, stateKey, t.Instance, path, new System.Text.UTF8Encoding(false).GetBytes(string.Join(nl, ls) + nl));
                foreach (var (_, o) in tOps) o.Ok = true;
            }
            catch (Exception ex) { Fail(ctx, result, mark, item, "options.txt", t.Instance, ex); }
            ctx.Progress?.Finished(0);
        }

        if (!ctx.DryRun) Reconciler.Commit(st, replicas, res);
        return result;
    }

    sealed class PackNameMap
    {
        /// <summary>Key of a loaded version → the name of the pack it stands for.</summary>
        public Dictionary<string, string> ToCanon { get; } = new(StringComparer.Ordinal);
        /// <summary>Key of the pack it stands for → the name of the loaded version here.</summary>
        public Dictionary<string, string> FromCanon { get; } = new(StringComparer.Ordinal);
        /// <summary>Keys of the packs in this instance.</summary>
        public HashSet<string> Has { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Per instance: the packs that are a version loaded for its Minecraft version, with the pack they stand for. The
    /// synced pack list then names the pack the same way everywhere, and each instance gets its own version switched on.
    /// </summary>
    static Dictionary<string, PackNameMap> PackNames(SyncContext ctx, IReadOnlyList<Instance> instances)
    {
        var res = new Dictionary<string, PackNameMap>(StringComparer.Ordinal);
        var rp = SyncItemDef.ResourcePacks;
        if (!ctx.State.Items.TryGetValue(rp.StateKey(rp.Paths[0]), out var st) || st.Variants.Count == 0) return res;
        var real = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var anyReal = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var inst in instances)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var dir = Path.Combine(inst.GameDir, "resourcepacks");
                if (Directory.Exists(dir))
                    foreach (var e in Directory.EnumerateFileSystemEntries(dir))
                    {
                        var n = Path.GetFileName(e);
                        map.TryAdd(PathUtil.RelKey(n), n);
                        anyReal.TryAdd(PathUtil.RelKey(n), n);
                    }
            }
            catch { /* not readable */ }
            real[inst.Id] = map;
        }
        foreach (var inst in instances)
        {
            if (!st.Variants.TryGetValue(inst.Id, out var vars) || vars.Count == 0) continue;
            var here = real[inst.Id];
            var m = new PackNameMap();
            m.Has.UnionWith(here.Keys);
            foreach (var (vkey, origins) in vars)
            {
                if (!here.TryGetValue(vkey, out var vname)) continue;
                var origin = origins.Select(o => anyReal.GetValueOrDefault(o)).FirstOrDefault(n => n != null);
                if (origin == null) continue;
                m.ToCanon[vkey] = origin;
                foreach (var o in origins) m.FromCanon.TryAdd(o, vname);
            }
            if (m.ToCanon.Count > 0) res[inst.Id] = m;
        }
        return res;
    }

    /// <summary>Renames the "file/…" packs of an options.txt pack list; unchanged text if nothing is renamed.</summary>
    static string MapPackList(string value, Func<string, string?> rename)
    {
        var list = PackCleanup.ParsePackList(value);
        if (list == null) return value;
        var any = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list[i].StartsWith("file/", StringComparison.Ordinal)) continue;
            var to = rename(list[i][5..]);
            if (to == null || to == list[i][5..]) continue;
            list[i] = "file/" + to;
            any = true;
        }
        return any ? PackCleanup.PackListJson(list) : value;
    }

    // ============================================================================================ worlds

    sealed class WorldEntry
    {
        public required string Name { get; init; }
        public required string Value { get; init; }
        public DateTime Mtime { get; init; }
        public long Size { get; init; }
    }

    public static (string Value, DateTime Max, long Size) WorldFingerprint(string dir)
    {
        long count = 0, size = 0;
        var max = DateTime.MinValue;
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Recurse))
        {
            if (f.Name.Equals("session.lock", StringComparison.OrdinalIgnoreCase) || IsIgnoredFile(f.Name)) continue;
            count++;
            size += f.Length;
            if (f.LastWriteTimeUtc > max) max = f.LastWriteTimeUtc;
        }
        return ($"{count}:{size}:{PathUtil.MtimeKey(max)}", max, size);
    }

    static ItemResult RunWorlds(SyncContext ctx, SyncItemDef item, IReadOnlyList<Instance> instances, AppConfig cfg)
    {
        var stateKey = item.StateKey("saves");
        var result = new ItemResult { Item = item, StateKey = stateKey };
        var st = ctx.State.For(stateKey);

        // Worlds that are not ticked (any more) are forgotten: never copied and never deleted elsewhere.
        foreach (var k in st.Base.Keys.Where(k => !cfg.WorldWanted(k)).ToList()) { st.Base.Remove(k); st.Payload.Remove(k); }
        foreach (var seen in st.Seen.Values)
            foreach (var k in seen.Keys.Where(k => !cfg.WorldWanted(k)).ToList()) seen.Remove(k);

        var worlds = new Dictionary<string, Dictionary<string, WorldEntry>>();
        var replicas = new List<Replica>();
        var physical = new HashSet<string>();

        foreach (var inst in instances)
        {
            if (!Directory.Exists(inst.GameDir)) continue;
            if (ctx.IsRunning(inst)) { result.Waiting++; continue; } // only while the game is closed
            var saves = Path.Combine(inst.GameDir, "saves");
            if (!physical.Add(PathUtil.PhysicalKey(saves))) continue;
            var map = new Dictionary<string, WorldEntry>(StringComparer.Ordinal);
            var locked = false;
            try
            {
                if (Directory.Exists(saves))
                {
                    foreach (var dir in Directory.GetDirectories(saves))
                    {
                        var name = Path.GetFileName(dir);
                        if (name.EndsWith(".isync-tmp", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!cfg.WorldWanted(name.ToLowerInvariant())) continue;
                        if (!File.Exists(Path.Combine(dir, "level.dat"))) continue;
                        if (RunningDetector.IsWorldLocked(dir)) { locked = true; break; }
                        var (value, max, size) = WorldFingerprint(dir);
                        map[name.ToLowerInvariant()] = new WorldEntry { Name = name, Value = value, Mtime = max, Size = size };
                    }
                }
            }
            catch (Exception ex)
            {
                ctx.Log?.Invoke(LogLevel.Warn, Loc.T("log.readFailed", ItemName(item), inst.Name, ex.Message));
                continue;
            }
            if (locked) { result.Waiting++; continue; }
            worlds[inst.Id] = map;
            replicas.Add(new Replica
            {
                Instance = inst,
                Current = map.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.Ordinal),
                CanWrite = true,
                TimeOf = k => map.TryGetValue(k, out var w) ? w.Mtime : DateTime.MinValue,
            });
        }
        if (replicas.Count < 2) return result;

        var res = Reconciler.Decide(stateKey, st, replicas, new ReconcileOptions
        {
            AllowMassDelete = r => ctx.AllowMassDelete(stateKey, r.Id),
            MassDeleteMin = 3,
        });
        result.Held.AddRange(res.Held);
        DropSourceless(res, replicas);

        int opsTotal = 0;
        long bytesTotal = 0;
        foreach (var d in res.Decisions)
            foreach (var op in d.Ops)
            {
                opsTotal++;
                if (op.Type != OpType.Write || d.Source == null || !worlds[d.Source.Id].TryGetValue(d.Key, out var sw0)) continue;
                bytesTotal += sw0.Size;
                result.Need(op.Target.Instance.GameDir, sw0.Size);
            }
        if (!CheckSpace(ctx, result)) return result;
        if (!CheckBig(ctx, result, bytesTotal, res.Decisions.Sum(d => d.Ops.Count(o => o.Type == OpType.Write)))) return result;
        ctx.Progress?.BeginItem(ItemName(item), opsTotal, bytesTotal);

        foreach (var d in res.Decisions)
        {
            if (d.Ops.Count == 0) continue;
            var trashed = new Dictionary<string, string>();
            foreach (var op in d.Ops)
            {
                if (ctx.Stopping) { result.Stopped = true; break; }
                var t = op.Target;
                var saves = Path.Combine(t.Instance.GameDir, "saves");
                worlds[t.Id].TryGetValue(d.Key, out var tw);
                var mark = result.Snapshot();
                if (op.Type == OpType.Delete)
                {
                    result.Deletes++;
                    result.Line(Loc.T("line.worldDelete", tw!.Name, t.Instance.Name));
                    if (ctx.DryRun) continue;
                    var path = Path.Combine(saves, tw.Name);
                    ctx.Progress?.Next(path);
                    try
                    {
                        var jop = NewOp(item, stateKey, d.Key, t.Instance, path, Path.Combine("saves", tw.Name));
                        jop.Size = tw.Size;
                        if (trashed.TryGetValue(tw.Value, out var firstId))
                        {
                            PathUtil.DeleteDirectory(path);
                            jop.Type = JournalOpType.WorldDeleteDup;
                            jop.TrashId = firstId;
                        }
                        else
                        {
                            var e = ctx.Trash.Put(path, t.Instance, item.Id, Path.Combine("saves", tw.Name), "deleted");
                            trashed[tw.Value] = e.Id;
                            jop.Type = JournalOpType.WorldDelete;
                            jop.TrashId = e.Id;
                        }
                        ctx.Journal?.Add(jop, t.Id);
                        op.Ok = true;
                    }
                    catch (Exception ex) { Fail(ctx, result, mark, item, tw.Name, t.Instance, ex); }
                    ctx.Progress?.Finished(0);
                    continue;
                }

                if (d.Source == null || !worlds[d.Source.Id].TryGetValue(d.Key, out var sw)) { NoSource(ctx, result, item, d.Key, t.Instance); continue; }
                var name = tw?.Name ?? sw.Name;
                result.Copies++;
                result.Bytes += sw.Size;
                if (op.TrashOld)
                {
                    result.Replaced++;
                    result.Line(Loc.T("line.worldReplace", name, t.Instance.Name, d.Source.Instance.Name));
                }
                else result.Line(Loc.T("line.worldCopy", name, d.Source.Instance.Name, t.Instance.Name));
                if (ctx.DryRun) continue;
                var src = Path.Combine(d.Source.Instance.GameDir, "saves", sw.Name);
                var dst = Path.Combine(saves, name);
                ctx.Progress?.Next(dst);
                try
                {
                    var jop = NewOp(item, stateKey, d.Key, t.Instance, dst, Path.Combine("saves", name));
                    jop.From = d.Source.Instance.Name;
                    jop.Size = sw.Size;
                    if (op.TrashOld && Directory.Exists(dst))
                    {
                        var e = ctx.Trash.Put(dst, t.Instance, item.Id, Path.Combine("saves", name), "replaced");
                        try { jop.CreatedDir = CopyWorld(src, dst); }
                        catch
                        {
                            try { ctx.Trash.Restore(e); } catch { /* stays in the trash */ }
                            throw;
                        }
                        jop.Type = JournalOpType.WorldReplace;
                        jop.TrashId = e.Id;
                        jop.OldSize = e.Size;
                    }
                    else if (Directory.Exists(dst))
                    {
                        jop.Type = JournalOpType.WorldUpdate;
                        jop.OldSize = tw?.Size ?? 0;
                        if (ctx.Journal != null)
                        {
                            jop.Backup = ctx.Journal.NewStorePath(name);
                            CopyWorld(src, dst, jop.Backup);
                        }
                        else MirrorDirectory(src, dst);
                    }
                    else
                    {
                        jop.Type = JournalOpType.WorldCopy;
                        jop.CreatedDir = CopyWorld(src, dst);
                    }
                    op.ResultValue = jop.Fingerprint = WorldFingerprint(dst).Value;
                    ctx.Journal?.Add(jop, t.Id);
                    op.Ok = true;
                }
                catch (Exception ex) { Fail(ctx, result, mark, item, name, t.Instance, ex); }
                ctx.Progress?.Finished(sw.Size);
            }
            if (result.Stopped) break;
        }

        if (!ctx.DryRun) Reconciler.Commit(st, replicas, res);
        return result;
    }

    /// <summary>
    /// Copies a world into a temporary folder and moves it in place. With <paramref name="backup"/> the old world
    /// is moved there first (for undo). Returns the top-most folder that had to be created.
    /// </summary>
    static string? CopyWorld(string src, string dst, string? backup = null)
    {
        var created = EnsureDir(Path.GetDirectoryName(dst)!);
        var tmp = dst + ".isync-tmp";
        if (Directory.Exists(tmp)) PathUtil.DeleteDirectory(tmp);
        try
        {
            MirrorDirectory(src, tmp);
            if (backup != null && Directory.Exists(dst))
            {
                PathUtil.MoveDirectory(dst, backup);
                try { Directory.Move(tmp, dst); }
                catch
                {
                    PathUtil.MoveDirectory(backup, dst);
                    throw;
                }
            }
            else Directory.Move(tmp, dst);
        }
        catch
        {
            try { if (Directory.Exists(tmp)) PathUtil.DeleteDirectory(tmp); } catch { /* ignore */ }
            throw;
        }
        return created;
    }

    /// <summary>Makes <paramref name="dst"/> an exact copy of <paramref name="src"/>, copying only what differs.</summary>
    static void MirrorDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        var srcFiles = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in new DirectoryInfo(src).EnumerateFiles("*", Recurse))
        {
            if (f.Name.Equals("session.lock", StringComparison.OrdinalIgnoreCase) || IsIgnoredFile(f.Name)) continue;
            srcFiles[Path.GetRelativePath(src, f.FullName)] = f;
        }
        foreach (var (rel, f) in srcFiles)
        {
            var target = new FileInfo(Path.Combine(dst, rel));
            if (target.Exists && target.Length == f.Length && PathUtil.MtimeKey(target.LastWriteTimeUtc) == PathUtil.MtimeKey(f.LastWriteTimeUtc)) continue;
            CopyFile(f.FullName, target.FullName, f.LastWriteTimeUtc);
        }
        foreach (var f in new DirectoryInfo(dst).EnumerateFiles("*", Recurse).ToList())
        {
            if (f.Name.Equals("session.lock", StringComparison.OrdinalIgnoreCase)) continue;
            if (!srcFiles.ContainsKey(Path.GetRelativePath(dst, f.FullName)))
            {
                PathUtil.ClearReadOnly(f.FullName);
                f.Delete();
            }
        }
        foreach (var dir in Directory.GetDirectories(dst, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any() && !Directory.Exists(Path.Combine(src, Path.GetRelativePath(dst, dir))))
                Directory.Delete(dir);
    }

    /// <summary>All worlds in these instances (for the world picker), biggest copy and newest play time per world.</summary>
    public static List<WorldInfo> ListWorlds(IEnumerable<Instance> instances, CancellationToken ct = default)
    {
        var map = new Dictionary<string, (string Name, List<string> Inst, long Size, DateTime Played)>(StringComparer.Ordinal);
        foreach (var inst in instances)
        {
            var saves = Path.Combine(inst.GameDir, "saves");
            if (!Directory.Exists(saves)) continue;
            try
            {
                foreach (var dir in Directory.GetDirectories(saves))
                {
                    ct.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(dir);
                    var level = Path.Combine(dir, "level.dat");
                    if (name.EndsWith(".isync-tmp", StringComparison.OrdinalIgnoreCase) || !File.Exists(level)) continue;
                    var key = name.ToLowerInvariant();
                    var size = PathUtil.DirectorySize(dir);
                    var played = File.GetLastWriteTime(level);
                    if (map.TryGetValue(key, out var w))
                    {
                        w.Inst.Add(inst.Name);
                        map[key] = (w.Name, w.Inst, Math.Max(w.Size, size), played > w.Played ? played : w.Played);
                    }
                    else map[key] = (name, [inst.Name], size, played);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* unreadable instance */ }
        }
        return map.Select(kv => new WorldInfo(kv.Key, kv.Value.Name, kv.Value.Inst, kv.Value.Size, kv.Value.Played))
            .OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ============================================================================================ stats

    /// <summary>How many entries an instance has for an item (for the overview), or null if it has none.</summary>
    public static int? Count(Instance inst, SyncItemDef item)
    {
        try
        {
            switch (item.Kind)
            {
                case ItemKind.Folder:
                {
                    int n = 0; bool any = false;
                    foreach (var p in item.Paths)
                    {
                        var dir = Path.Combine(inst.GameDir, p);
                        if (!Directory.Exists(dir)) continue;
                        any = true;
                        foreach (var _ in Directory.EnumerateFiles(dir, "*", Recurse)) if (++n >= 9999) return n;
                    }
                    return any ? n : null;
                }
                case ItemKind.Servers:
                {
                    var path = Path.Combine(inst.GameDir, "servers.dat");
                    return File.Exists(path) ? ReadServers(path).Entries.Count : null;
                }
                case ItemKind.Options:
                    return File.Exists(Path.Combine(inst.GameDir, "options.txt")) ? 1 : null;
                case ItemKind.Worlds:
                {
                    var saves = Path.Combine(inst.GameDir, "saves");
                    if (!Directory.Exists(saves)) return null;
                    return Directory.GetDirectories(saves).Count(d => File.Exists(Path.Combine(d, "level.dat")));
                }
            }
        }
        catch { /* unreadable */ }
        return null;
    }
}
