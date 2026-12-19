using System.Security.Cryptography;

namespace InstanceSync.Core;

public enum LogLevel { Info, Success, Warn, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Text);

public sealed class SyncContext
{
    public required SyncState State { get; init; }
    public required Trash Trash { get; init; }
    public bool DryRun { get; init; }
    public Func<Instance, bool> IsRunning { get; init; } = _ => false;
    /// <summary>(state key, instance id) → user confirmed a mass deletion.</summary>
    public Func<string, string, bool> AllowMassDelete { get; init; } = (_, _) => false;
    public Action<LogLevel, string>? Log { get; init; }
    /// <summary>True the first time a notice key is seen (the service uses it to avoid repeating the same message).</summary>
    public Func<string, bool> FirstNotice { get; init; } = _ => true;
}

/// <summary>What one sync (or preview) of one item did.</summary>
public sealed class ItemResult
{
    public required SyncItemDef Item { get; init; }
    public string StateKey { get; init; } = "";
    public int Copies { get; set; }
    public int Deletes { get; set; }
    public int Replaced { get; set; }
    public int Failed { get; set; }
    public int Waiting { get; set; }
    public long Bytes { get; set; }
    public List<HeldDeletion> Held { get; } = [];
    public List<string> Lines { get; } = [];
    /// <summary>Instance id → files that a running game keeps open; retried when that game is closed.</summary>
    public Dictionary<string, (Instance Instance, int Count)> InUse { get; } = new(StringComparer.Ordinal);
    public bool HasChanges => Copies + Deletes + Replaced > 0;

    public readonly record struct Mark(int Copies, int Deletes, int Replaced, long Bytes, int Lines);
    public Mark Snapshot() => new(Copies, Deletes, Replaced, Bytes, Lines.Count);
    /// <summary>Takes back the counts and lines of an operation that did not happen after all.</summary>
    public void Rollback(Mark m)
    {
        Copies = m.Copies; Deletes = m.Deletes; Replaced = m.Replaced; Bytes = m.Bytes;
        if (Lines.Count > m.Lines) Lines.RemoveRange(m.Lines, Lines.Count - m.Lines);
    }

    public void Line(string s)
    {
        if (Lines.Count < 400) Lines.Add(s);
        else if (Lines.Count == 400) Lines.Add("…");
    }
}

/// <summary>The four kinds of sync: plain folders, the server list, options.txt and single-player worlds.</summary>
public static class ItemSync
{
    public static List<ItemResult> Run(SyncContext ctx, SyncItemDef item, IReadOnlyList<Instance> instances, AppConfig cfg)
    {
        var list = new List<ItemResult>();
        switch (item.Kind)
        {
            case ItemKind.Folder:
                foreach (var p in item.Paths) list.Add(RunFolder(ctx, item, p, instances));
                break;
            case ItemKind.Servers:
                list.Add(RunServers(ctx, item, instances));
                break;
            case ItemKind.Options:
                list.Add(RunOptions(ctx, item, instances, cfg.OptionCategories));
                break;
            case ItemKind.Worlds:
                list.Add(RunWorlds(ctx, item, instances));
                break;
        }
        foreach (var r in list)
            foreach (var (inst, n) in r.InUse.Values)
                if (ctx.FirstNotice("wait|" + inst.Id + "|" + r.StateKey))
                    ctx.Log?.Invoke(LogLevel.Info, Loc.T("log.waitInUse", ItemName(item), n, inst.Name));
        return list;
    }

    public static string ItemName(SyncItemDef item) =>
        item.Custom ? Loc.T("item.custom", item.Paths[0]) : Loc.T("item." + item.Id);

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

        var res = Reconciler.Decide(stateKey, st, replicas, new ReconcileOptions
        {
            SameContent = (a, b, k) => SameFile(Path.Combine(roots[a.Id], scans[a.Id][k].Rel), Path.Combine(roots[b.Id], scans[b.Id][k].Rel)),
            AllowMassDelete = r => ctx.AllowMassDelete(stateKey, r.Id),
        });
        result.Held.AddRange(res.Held);

        foreach (var d in res.Decisions)
        {
            if (d.Ops.Count == 0) continue;
            var trashedValues = new HashSet<string>();
            foreach (var op in d.Ops)
            {
                var t = op.Target;
                var troot = roots[t.Id];
                scans[t.Id].TryGetValue(d.Key, out var tEntry);
                var mark = result.Snapshot();
                if (op.Type == OpType.Delete)
                {
                    var rel = tEntry!.Rel;
                    result.Deletes++;
                    result.Line(Loc.T("line.delete", Path.Combine(relRoot, rel), t.Instance.Name));
                    if (ctx.DryRun) continue;
                    try
                    {
                        var path = Path.Combine(troot, rel);
                        if (trashedValues.Add(tEntry.Value)) ctx.Trash.Put(path, t.Instance, item.Id, Path.Combine(relRoot, rel), "deleted");
                        else { PathUtil.ClearReadOnly(path); File.Delete(path); }
                        PathUtil.RemoveEmptyParents(Path.GetDirectoryName(path)!, troot);
                        op.Ok = true;
                    }
                    catch (Exception ex) { Fail(ctx, result, mark, item, rel, t.Instance, ex); }
                }
                else
                {
                    if (d.Source == null || !scans[d.Source.Id].TryGetValue(d.Key, out var sEntry)) { result.Failed++; continue; }
                    var rel = tEntry?.Rel ?? sEntry.Rel;
                    if (op.TrashOld)
                    {
                        result.Replaced++;
                        result.Line(Loc.T("line.replace", Path.Combine(relRoot, rel), t.Instance.Name, d.Source.Instance.Name));
                    }
                    else result.Line(Loc.T("line.copy", Path.Combine(relRoot, rel), d.Source.Instance.Name, t.Instance.Name));
                    result.Copies++;
                    result.Bytes += sEntry.Size;
                    if (ctx.DryRun) continue;
                    try
                    {
                        var src = Path.Combine(roots[d.Source.Id], sEntry.Rel);
                        var dst = Path.Combine(troot, rel);
                        if (op.TrashOld && File.Exists(dst)) ctx.Trash.Put(dst, t.Instance, item.Id, Path.Combine(relRoot, rel), "replaced");
                        CopyFile(src, dst, sEntry.Mtime);
                        op.Ok = true;
                    }
                    catch (Exception ex) { Fail(ctx, result, mark, item, rel, t.Instance, ex); }
                }
            }
        }

        if (!ctx.DryRun) Reconciler.Commit(st, replicas, res);
        return result;
    }

    static void Fail(SyncContext ctx, ItemResult result, ItemResult.Mark mark, SyncItemDef item, string rel, Instance inst, Exception ex)
    {
        result.Rollback(mark);
        var sharing = ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33; // sharing / lock violation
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
        var text = sharing
            ? Loc.T("log.inUse", ItemName(item), rel, inst.Name)
            : Loc.T("log.failed", ItemName(item), rel, inst.Name, ex.Message);
        if (ctx.FirstNotice("fail|" + text)) ctx.Log?.Invoke(LogLevel.Warn, text);
    }

    static void CopyFile(string src, string dst, DateTime mtimeUtc)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var tmp = dst + ".isync-tmp";
        try
        {
            File.Copy(src, tmp, overwrite: true);
            File.SetLastWriteTimeUtc(tmp, mtimeUtc);
            if (File.Exists(dst)) PathUtil.ClearReadOnly(dst);
            File.Move(tmp, dst, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            throw;
        }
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

    // ============================================================================================ servers

    public const string OrderKey = "__order__";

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
            var cur = sf.Entries.ToDictionary(kv => kv.Key, kv => ServerValue(kv.Value), StringComparer.Ordinal);
            cur[OrderKey] = string.Join("\n", sf.Order);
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

        foreach (var t in replicas)
        {
            if (heldReplicas.Contains(t.Id)) continue;
            var tOps = res.Decisions.SelectMany(d => d.Ops.Where(o => o.Target == t)).ToList();
            if (!t.CanWrite)
            {
                if (res.Decisions.Any(d => d.NewValue != t.Current!.GetValueOrDefault(d.Key))) result.Waiting++;
                continue;
            }
            if (tOps.Count == 0) continue;

            var sf = files[t.Id];
            var entryOps = res.Decisions.Where(d => d.Key != OrderKey)
                .SelectMany(d => d.Ops.Where(o => o.Target == t).Select(o => (d.Key, o.Type))).ToList();
            var changed = entryOps.Count(x => x.Type == OpType.Write);
            var removed = entryOps.Count(x => x.Type == OpType.Delete);
            var mark = result.Snapshot();
            result.Copies += Math.Max(changed, removed == 0 ? 1 : 0); // a pure reorder counts as one change
            result.Deletes += removed;
            result.Line(changed + removed == 0
                ? Loc.T("line.serversOrder", t.Instance.Name)
                : Loc.T("line.servers", t.Instance.Name, changed, removed));
            if (ctx.DryRun) continue;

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
                var root = (NbtCompound?)sf.Root?.Clone() ?? new NbtCompound();
                root["servers"] = list;
                var path = Path.Combine(t.Instance.GameDir, "servers.dat");
                BackupOnce(ctx, t.Instance, path);
                PathUtil.AtomicWriteBytes(path, NbtIO.Write(root));
                foreach (var o in tOps) o.Ok = true;
            }
            catch (Exception ex) { Fail(ctx, result, mark, item, "servers.dat", t.Instance, ex); }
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
                if (Wanted(key)) cur[key] = l[(i + 1)..];
            }
            var mtime = File.GetLastWriteTimeUtc(path);
            replicas.Add(new Replica { Instance = inst, Current = cur, CanWrite = !ctx.IsRunning(inst), TimeOf = _ => mtime });
        }
        if (replicas.Count < 2) return result;

        var res = Reconciler.Decide(stateKey, st, replicas, new ReconcileOptions { IgnoreDeletions = true });

        foreach (var t in replicas)
        {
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
            try
            {
                var ls = lines[t.Id];
                foreach (var (d, _) in tOps)
                {
                    if (d.NewValue == null) continue;
                    var idx = ls.FindIndex(l => l.StartsWith(d.Key + ":", StringComparison.Ordinal));
                    var line = d.Key + ":" + d.NewValue;
                    if (idx >= 0) ls[idx] = line; else ls.Add(line);
                }
                var path = Path.Combine(t.Instance.GameDir, "options.txt");
                BackupOnce(ctx, t.Instance, path);
                var nl = newline[t.Id];
                PathUtil.AtomicWriteText(path, string.Join(nl, ls) + nl);
                foreach (var (_, o) in tOps) o.Ok = true;
            }
            catch (Exception ex) { Fail(ctx, result, mark, item, "options.txt", t.Instance, ex); }
        }

        if (!ctx.DryRun) Reconciler.Commit(st, replicas, res);
        return result;
    }

    // ============================================================================================ worlds

    sealed class WorldEntry
    {
        public required string Name { get; init; }
        public required string Value { get; init; }
        public DateTime Mtime { get; init; }
        public long Size { get; init; }
    }

    static (string Value, DateTime Max, long Size) WorldFingerprint(string dir)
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

    static ItemResult RunWorlds(SyncContext ctx, SyncItemDef item, IReadOnlyList<Instance> instances)
    {
        var stateKey = item.StateKey("saves");
        var result = new ItemResult { Item = item, StateKey = stateKey };
        var st = ctx.State.For(stateKey);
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

        foreach (var d in res.Decisions)
        {
            if (d.Ops.Count == 0) continue;
            var trashedValues = new HashSet<string>();
            foreach (var op in d.Ops)
            {
                var t = op.Target;
                var saves = Path.Combine(t.Instance.GameDir, "saves");
                worlds[t.Id].TryGetValue(d.Key, out var tw);
                var mark = result.Snapshot();
                if (op.Type == OpType.Delete)
                {
                    result.Deletes++;
                    result.Line(Loc.T("line.worldDelete", tw!.Name, t.Instance.Name));
                    if (ctx.DryRun) continue;
                    try
                    {
                        var path = Path.Combine(saves, tw.Name);
                        if (trashedValues.Add(tw.Value)) ctx.Trash.Put(path, t.Instance, item.Id, Path.Combine("saves", tw.Name), "deleted");
                        else PathUtil.DeleteDirectory(path);
                        op.Ok = true;
                    }
                    catch (Exception ex) { Fail(ctx, result, mark, item, tw.Name, t.Instance, ex); }
                    continue;
                }

                if (d.Source == null || !worlds[d.Source.Id].TryGetValue(d.Key, out var sw)) { result.Failed++; continue; }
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
                try
                {
                    var src = Path.Combine(d.Source.Instance.GameDir, "saves", sw.Name);
                    var dst = Path.Combine(saves, name);
                    if (op.TrashOld && Directory.Exists(dst)) ctx.Trash.Put(dst, t.Instance, item.Id, Path.Combine("saves", name), "replaced");
                    if (!Directory.Exists(dst))
                    {
                        var tmp = dst + ".isync-tmp";
                        if (Directory.Exists(tmp)) PathUtil.DeleteDirectory(tmp);
                        MirrorDirectory(src, tmp);
                        Directory.Move(tmp, dst);
                    }
                    else MirrorDirectory(src, dst);
                    op.ResultValue = WorldFingerprint(dst).Value;
                    op.Ok = true;
                }
                catch (Exception ex) { Fail(ctx, result, mark, item, name, t.Instance, ex); }
            }
        }

        if (!ctx.DryRun) Reconciler.Commit(st, replicas, res);
        return result;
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
