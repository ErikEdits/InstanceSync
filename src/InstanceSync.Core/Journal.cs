using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InstanceSync.Core;

public enum JournalOpType
{
    Copy, Touch, Update, Replace, Delete, DeleteDup,
    WorldCopy, WorldUpdate, WorldReplace, WorldDelete, WorldDeleteDup,
    FileWrite,
}

/// <summary>One change InstanceSync made, with everything needed to take it back.</summary>
public sealed class JournalOp
{
    [JsonPropertyName("t")] public JournalOpType Type { get; set; }
    [JsonPropertyName("at")] public DateTime Time { get; set; }
    [JsonPropertyName("i")] public string Item { get; set; } = "";
    [JsonPropertyName("sk")] public string StateKey { get; set; } = "";
    /// <summary>Key inside the item's state ("" = the whole file, e.g. servers.dat).</summary>
    [JsonPropertyName("k")] public string Key { get; set; } = "";
    [JsonPropertyName("in")] public string Instance { get; set; } = "";
    [JsonPropertyName("p")] public string Path { get; set; } = "";
    [JsonPropertyName("r")] public string Rel { get; set; } = "";
    [JsonPropertyName("f")] public string? From { get; set; }
    [JsonPropertyName("s")] public long Size { get; set; }
    [JsonPropertyName("os")] public long OldSize { get; set; }
    /// <summary>Modification time (UTC ticks) of what InstanceSync wrote.</summary>
    [JsonPropertyName("m")] public long Mtime { get; set; }
    /// <summary>Touch: the modification time before.</summary>
    [JsonPropertyName("om")] public long OldMtime { get; set; }
    /// <summary>Worlds: fingerprint after copying. Written files: SHA-256 of the written bytes.</summary>
    [JsonPropertyName("fp")] public string? Fingerprint { get; set; }
    /// <summary>Where the previous version was kept (Update, WorldUpdate, FileWrite).</summary>
    [JsonPropertyName("b")] public string? Backup { get; set; }
    [JsonPropertyName("tr")] public string? TrashId { get; set; }
    /// <summary>The top-most folder this change had to create.</summary>
    [JsonPropertyName("cd")] public string? CreatedDir { get; set; }

    public bool IsWorld => Type is JournalOpType.WorldCopy or JournalOpType.WorldUpdate or JournalOpType.WorldReplace
        or JournalOpType.WorldDelete or JournalOpType.WorldDeleteDup;

    /// <summary>Bytes this change wrote to disk.</summary>
    public long WrittenBytes => Type is JournalOpType.Copy or JournalOpType.Update or JournalOpType.Replace
        or JournalOpType.WorldCopy or JournalOpType.WorldUpdate or JournalOpType.WorldReplace or JournalOpType.FileWrite ? Size : 0;
}

public sealed class InstanceTally
{
    public int Files { get; set; }
    public long Bytes { get; set; }
}

public sealed class BigFile
{
    public string Rel { get; set; } = "";
    public string Instance { get; set; } = "";
    public long Size { get; set; }
}

/// <summary>One sync run in the history.</summary>
public sealed class RunRecord
{
    public string Id { get; set; } = "";
    public DateTime Start { get; set; }
    public DateTime? End { get; set; }
    public string Trigger { get; set; } = "";
    /// <summary>running, done, stopped, aborted, undone, undoPartial</summary>
    public string Status { get; set; } = "running";
    public int Ops { get; set; }
    public int Copies { get; set; }
    public int Updates { get; set; }
    public int Touched { get; set; }
    public int Replaced { get; set; }
    public int Deleted { get; set; }
    public int Written { get; set; }
    public int Waiting { get; set; }
    public int Failed { get; set; }
    public long Bytes { get; set; }
    public long BackupBytes { get; set; }
    public List<string> Items { get; set; } = [];
    public List<string> InstanceIds { get; set; } = [];
    public List<string> Notes { get; set; } = [];
    public Dictionary<string, InstanceTally> PerInstance { get; set; } = new();
    public List<BigFile> Biggest { get; set; } = [];
    public Dictionary<string, long> FreeBefore { get; set; } = new();
    public Dictionary<string, long> FreeAfter { get; set; } = new();
    public DateTime? UndoneAt { get; set; }
    public string? UndoSummary { get; set; }

    public bool CanUndo => Status is not ("undone" or "running") && Ops > 0;
    public TimeSpan Duration => (End ?? DateTime.Now) - Start;
}

/// <summary>Live numbers of the run in progress. The window reads them a few times a second.</summary>
public sealed class RunProgress
{
    public string Title = "";
    public string? Current;
    public int Step, Steps, Done, Total;
    public long BytesDone, BytesTotal;
    public bool Undo;
    public DateTime ItemStarted = DateTime.Now;

    public void BeginItem(string title, int total, long bytes)
    {
        Title = title;
        Total = total;
        BytesTotal = bytes;
        Done = 0;
        BytesDone = 0;
        Current = null;
        ItemStarted = DateTime.Now;
    }

    public void Next(string current) => Current = current;

    public void Finished(long bytes)
    {
        Done++;
        BytesDone += bytes;
    }

    /// <summary>Bytes per second in the current step.</summary>
    public double Speed
    {
        get
        {
            var s = (DateTime.Now - ItemStarted).TotalSeconds;
            return s < 0.5 ? 0 : BytesDone / s;
        }
    }

    public TimeSpan? Eta
    {
        get
        {
            var elapsed = (DateTime.Now - ItemStarted).TotalSeconds;
            if (elapsed < 2) return null;
            double part = BytesTotal > 0 ? (double)BytesDone / BytesTotal : Total > 0 ? (double)Done / Total : 0;
            if (part <= 0.001) return null;
            return TimeSpan.FromSeconds(elapsed / part - elapsed);
        }
    }

    public double Fraction => BytesTotal > 0 ? Math.Min(1, (double)BytesDone / BytesTotal) : Total > 0 ? Math.Min(1, (double)Done / Total) : 0;
}

public sealed class UndoResult
{
    public int Removed { get; set; }
    public int Restored { get; set; }
    public int KeptChanged { get; set; }
    public int Missing { get; set; }
    public int Failed { get; set; }
    public int Runs { get; set; }
    public List<string> Errors { get; } = [];
    public HashSet<(string StateKey, string Key)> Keys { get; } = [];

    public void Add(UndoResult o)
    {
        Removed += o.Removed; Restored += o.Restored; KeptChanged += o.KeptChanged; Missing += o.Missing; Failed += o.Failed; Runs += o.Runs;
        foreach (var e in o.Errors) if (Errors.Count < 50) Errors.Add(e);
        Keys.UnionWith(o.Keys);
    }

    public string Summary() => Loc.T("undo.summary", Removed, Restored, KeptChanged, Missing + Failed);
}

/// <summary>
/// Remembers every change of every sync run on disk (journal\&lt;run&gt;\ops.jsonl, written while the run goes on),
/// so a run can be looked at afterwards and taken back, even after a crash.
/// </summary>
public sealed class Journal
{
    internal static readonly JsonSerializerOptions OpJson = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };
    static readonly JsonSerializerOptions RunJson = new() { WriteIndented = true };

    readonly object _lock = new();
    readonly List<RunRecord> _runs = [];
    DateTime _lastRaise = DateTime.MinValue;
    int _raisePending;

    public Journal()
    {
        Load();
    }

    public event Action? Changed;

    public IReadOnlyList<RunRecord> Runs
    {
        get
        {
            List<RunRecord> list;
            lock (_lock) list = _runs.OrderByDescending(r => r.Start).ToList();
            // a running run is still being filled by the sync thread: hand out a copy
            for (int i = 0; i < list.Count; i++)
                if (list[i].Status == "running")
                    lock (list[i]) list[i] = JsonSerializer.Deserialize<RunRecord>(JsonSerializer.Serialize(list[i], RunJson), RunJson)!;
            return list;
        }
    }

    public static string DirOf(RunRecord r) => Path.Combine(AppPaths.JournalDir, r.Id);

    public RunWriter Begin(string trigger, Dictionary<string, long> freeBefore) => new(this, trigger, freeBefore);

    void Load()
    {
        if (!Directory.Exists(AppPaths.JournalDir)) return;
        foreach (var dir in Directory.GetDirectories(AppPaths.JournalDir))
        {
            try
            {
                var file = Path.Combine(dir, "run.json");
                if (!File.Exists(file)) continue;
                var r = JsonSerializer.Deserialize<RunRecord>(File.ReadAllText(file), RunJson);
                if (r == null) continue;
                if (r.Status == "running")
                {
                    // The program ended in the middle of this run: count what really happened.
                    var ops = ReadOps(r);
                    Recount(r, ops);
                    r.Status = "aborted";
                    r.End ??= ops.Count > 0 ? ops[^1].Time : r.Start;
                    Save(r);
                }
                _runs.Add(r);
            }
            catch { /* skip a broken entry */ }
        }
    }

    internal void Register(RunRecord r)
    {
        lock (_lock) _runs.Add(r);
    }

    internal void Save(RunRecord r)
    {
        try { PathUtil.AtomicWriteText(Path.Combine(DirOf(r), "run.json"), JsonSerializer.Serialize(r, RunJson)); }
        catch { /* the ops file still has everything */ }
    }

    /// <summary>Tells the window that something changed, at most twice a second.</summary>
    internal void RaiseChanged(bool force = false)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastRaise < TimeSpan.FromMilliseconds(500))
        {
            if (Interlocked.Exchange(ref _raisePending, 1) == 0)
                Task.Delay(500).ContinueWith(_ =>
                {
                    Interlocked.Exchange(ref _raisePending, 0);
                    _lastRaise = DateTime.UtcNow;
                    Changed?.Invoke();
                });
            return;
        }
        _lastRaise = now;
        Changed?.Invoke();
    }

    public List<JournalOp> ReadOps(RunRecord r)
    {
        var list = new List<JournalOp>();
        var file = Path.Combine(DirOf(r), "ops.jsonl");
        if (!File.Exists(file)) return list;
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0) continue;
            try
            {
                var op = JsonSerializer.Deserialize<JournalOp>(line, OpJson);
                if (op != null) list.Add(op);
            }
            catch { /* a half written last line after a crash */ }
        }
        return list;
    }

    internal static void Tally(RunRecord r, JournalOp op)
    {
        r.Ops++;
        switch (op.Type)
        {
            case JournalOpType.Copy or JournalOpType.WorldCopy: r.Copies++; break;
            case JournalOpType.Update or JournalOpType.WorldUpdate: r.Updates++; break;
            case JournalOpType.Touch: r.Touched++; break;
            case JournalOpType.Replace or JournalOpType.WorldReplace: r.Replaced++; break;
            case JournalOpType.Delete or JournalOpType.DeleteDup or JournalOpType.WorldDelete or JournalOpType.WorldDeleteDup: r.Deleted++; break;
            case JournalOpType.FileWrite: r.Written++; break;
        }
        r.Bytes += op.WrittenBytes;
        if (op.Backup != null) r.BackupBytes += op.OldSize;
        if (!r.Items.Contains(op.Item)) r.Items.Add(op.Item);
        if (!r.PerInstance.TryGetValue(op.Instance, out var t)) r.PerInstance[op.Instance] = t = new InstanceTally();
        t.Files++;
        t.Bytes += op.WrittenBytes;
        if (op.WrittenBytes > 0 && op.Type != JournalOpType.FileWrite &&
            (r.Biggest.Count < 5 || op.Size > r.Biggest[^1].Size))
        {
            r.Biggest.Add(new BigFile { Rel = op.Rel, Instance = op.Instance, Size = op.Size });
            r.Biggest.Sort((a, b) => b.Size.CompareTo(a.Size));
            if (r.Biggest.Count > 5) r.Biggest.RemoveAt(5);
        }
    }

    static void Recount(RunRecord r, List<JournalOp> ops)
    {
        r.Ops = r.Copies = r.Updates = r.Touched = r.Replaced = r.Deleted = r.Written = 0;
        r.Bytes = r.BackupBytes = 0;
        r.PerInstance.Clear();
        r.Biggest.Clear();
        foreach (var op in ops) Tally(r, op);
    }

    /// <summary>Deletes runs older than <paramref name="days"/> days together with their kept old versions.</summary>
    public int Purge(int days)
    {
        var limit = DateTime.Now.AddDays(-Math.Max(1, days));
        List<RunRecord> old;
        lock (_lock)
        {
            old = _runs.Where(r => r.Start < limit && r.Status != "running").ToList();
            // never more than 500 runs in the list
            old.AddRange(_runs.Where(r => r.Status != "running").OrderByDescending(r => r.Start).Skip(500).Except(old));
            foreach (var r in old) _runs.Remove(r);
        }
        foreach (var r in old)
        {
            try { if (Directory.Exists(DirOf(r))) PathUtil.DeleteDirectory(DirOf(r)); } catch { /* next time */ }
        }
        if (old.Count > 0) RaiseChanged(force: true);
        return old.Count;
    }

    /// <summary>Space used by kept old versions (what undo needs to restore).</summary>
    public long StoreBytes
    {
        get { lock (_lock) return _runs.Where(r => r.Status is not ("undone" or "undoPartial")).Sum(r => r.BackupBytes); }
    }

    // ============================================================================================ undo

    /// <summary>
    /// Takes back one run, last change first. Copies InstanceSync made are deleted; replaced and deleted files come back
    /// from the trash or the kept old versions. A file that was changed again since then is not deleted but moved to the trash.
    /// </summary>
    public UndoResult UndoRun(RunRecord run, Trash trash, RunProgress? progress)
    {
        var res = new UndoResult { Runs = 1 };
        var ops = ReadOps(run);
        // one kept version can belong to several written files (the same server list in 7 instances)
        var shared = ops.Where(o => o.Type == JournalOpType.FileWrite && o.Backup != null)
            .GroupBy(o => o.Backup!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        progress?.BeginItem(Loc.T("undo.progress", run.Start), ops.Count, 0);
        for (int i = ops.Count - 1; i >= 0; i--)
        {
            var op = ops[i];
            progress?.Next(op.Path);
            try { UndoOp(op, trash, res, shared); }
            catch (Exception ex)
            {
                res.Failed++;
                if (res.Errors.Count < 50) res.Errors.Add($"{op.Rel} ({op.Instance}): {ex.Message}");
            }
            res.Keys.Add((op.StateKey, op.Key));
            progress?.Finished(0);
        }

        run.Status = res.Failed > 0 ? "undoPartial" : "undone";
        run.UndoneAt = DateTime.Now;
        run.UndoSummary = res.Summary();
        foreach (var e in res.Errors.Take(20)) run.Notes.Add(e);
        var store = Path.Combine(DirOf(run), "store");
        try
        {
            // every kept old version went back: the folder only has empty leftovers
            if (Directory.Exists(store) && !Directory.EnumerateFiles(store, "*", SearchOption.AllDirectories).Any())
                PathUtil.DeleteDirectory(store);
        }
        catch { /* leave it */ }
        Save(run);
        RaiseChanged(force: true);
        return res;
    }

    static void UndoOp(JournalOp op, Trash trash, UndoResult res, Dictionary<string, int> shared)
    {
        switch (op.Type)
        {
            case JournalOpType.Copy:
                TakeAway(op, trash, res, File.Exists(op.Path) && SameAsWritten(op.Path, op));
                RemoveIfEmptyTree(op.CreatedDir);
                break;

            case JournalOpType.Touch:
                if (File.Exists(op.Path) && SameAsWritten(op.Path, op))
                {
                    File.SetLastWriteTimeUtc(op.Path, new DateTime(op.OldMtime, DateTimeKind.Utc));
                    res.Restored++;
                }
                else res.Missing++;
                break;

            case JournalOpType.Update:
                if (op.Backup == null || !File.Exists(op.Backup)) { res.Missing++; break; }
                TakeAway(op, trash, res, File.Exists(op.Path) && SameAsWritten(op.Path, op), count: false);
                PathUtil.MoveFile(op.Backup, op.Path);
                res.Restored++;
                break;

            case JournalOpType.Replace:
            case JournalOpType.WorldReplace:
            {
                var e = op.TrashId == null ? null : trash.Find(op.TrashId);
                if (e == null) { res.Missing++; break; }
                var ours = op.IsWorld ? Directory.Exists(op.Path) && SameWorld(op) : File.Exists(op.Path) && SameAsWritten(op.Path, op);
                TakeAway(op, trash, res, ours, dir: op.IsWorld, count: false);
                trash.Restore(e);
                res.Restored++;
                break;
            }

            case JournalOpType.Delete:
            case JournalOpType.WorldDelete:
            {
                var e = op.TrashId == null ? null : trash.Find(op.TrashId);
                if (e == null) { res.Missing++; break; }
                trash.Restore(e);
                res.Restored++;
                break;
            }

            case JournalOpType.DeleteDup:
            case JournalOpType.WorldDeleteDup:
            {
                // Same content as an earlier deleted copy: that copy in the trash is the source.
                var e = op.TrashId == null ? null : trash.Find(op.TrashId);
                if (e == null || File.Exists(op.Path) || Directory.Exists(op.Path)) { res.Missing++; break; }
                if (e.IsDirectory) PathUtil.CopyDirectory(e.TrashPath, op.Path);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(op.Path)!);
                    File.Copy(e.TrashPath, op.Path);
                }
                res.Restored++;
                break;
            }

            case JournalOpType.WorldCopy:
                TakeAway(op, trash, res, Directory.Exists(op.Path) && SameWorld(op), dir: true);
                RemoveIfEmptyTree(op.CreatedDir);
                break;

            case JournalOpType.WorldUpdate:
                if (op.Backup == null || !Directory.Exists(op.Backup)) { res.Missing++; break; }
                TakeAway(op, trash, res, Directory.Exists(op.Path) && SameWorld(op), dir: true, count: false);
                PathUtil.MoveDirectory(op.Backup, op.Path);
                res.Restored++;
                break;

            case JournalOpType.FileWrite:
            {
                var ours = File.Exists(op.Path) && Sha(op.Path) == op.Fingerprint;
                if (op.Backup != null)
                {
                    if (!File.Exists(op.Backup)) { res.Missing++; break; }
                    TakeAway(op, trash, res, ours, count: false);
                    if (shared.TryGetValue(op.Backup, out var n) && n > 1)
                    {
                        // still needed by another file of this run
                        shared[op.Backup] = n - 1;
                        var tmp = op.Path + ".isync-tmp";
                        File.Copy(op.Backup, tmp, overwrite: true);
                        File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(op.Backup));
                        File.Move(tmp, op.Path, overwrite: true);
                    }
                    else PathUtil.MoveFile(op.Backup, op.Path);
                    res.Restored++;
                }
                else TakeAway(op, trash, res, ours);
                break;
            }
        }
    }

    /// <summary>Removes what InstanceSync put at op.Path. If it was changed since, it goes to the trash instead.</summary>
    static void TakeAway(JournalOp op, Trash trash, UndoResult res, bool ours, bool dir = false, bool count = true)
    {
        var exists = dir ? Directory.Exists(op.Path) : File.Exists(op.Path);
        if (!exists) { if (count) res.Missing++; return; }
        if (ours)
        {
            if (dir) PathUtil.DeleteDirectory(op.Path);
            else { PathUtil.ClearReadOnly(op.Path); File.Delete(op.Path); }
            if (count) res.Removed++;
        }
        else
        {
            trash.Put(op.Path, op.Instance, "", op.Item, op.Rel, "undo");
            res.KeptChanged++;
        }
    }

    static bool SameAsWritten(string path, JournalOp op)
    {
        var fi = new FileInfo(path);
        return fi.Exists && fi.Length == op.Size &&
               PathUtil.MtimeKey(fi.LastWriteTimeUtc) == PathUtil.MtimeKey(new DateTime(op.Mtime, DateTimeKind.Utc));
    }

    static bool SameWorld(JournalOp op)
    {
        try { return ItemSync.WorldFingerprint(op.Path).Value == op.Fingerprint; }
        catch { return false; }
    }

    internal static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    static string Sha(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    static void RemoveIfEmptyTree(string? dir)
    {
        if (dir == null || !Directory.Exists(dir)) return;
        try
        {
            if (Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any()) return;
            Directory.Delete(dir, recursive: true);
        }
        catch { /* leave it */ }
    }
}

/// <summary>Writes one run to the journal. Nothing is created on disk until the run really changes something.</summary>
public sealed class RunWriter : IDisposable
{
    readonly Journal _journal;
    readonly string _trigger;
    readonly Dictionary<string, long> _freeBefore;
    readonly object _lock = new();
    RunRecord? _run;
    StreamWriter? _ops;
    string _dir = "";
    int _store;
    readonly Dictionary<string, string> _keptBySha = new(StringComparer.Ordinal);
    DateTime _lastSave = DateTime.MinValue;

    readonly DateTime _start = DateTime.Now;
    readonly string _id;

    internal RunWriter(Journal journal, string trigger, Dictionary<string, long> freeBefore)
    {
        _journal = journal;
        _trigger = trigger;
        _freeBefore = freeBefore;
        _id = _start.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..4];
        _dir = Path.Combine(AppPaths.JournalDir, _id);
    }

    public RunRecord? Run => _run;

    RunRecord Ensure()
    {
        if (_run != null) return _run;
        _run = new RunRecord { Id = _id, Start = _start, Trigger = _trigger, Status = "running", FreeBefore = new(_freeBefore) };
        Directory.CreateDirectory(_dir);
        _ops = new StreamWriter(new FileStream(Path.Combine(_dir, "ops.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        _journal.Save(_run);
        _journal.Register(_run);
        _lastSave = DateTime.Now;
        return _run;
    }

    /// <summary>A free place in this run's folder to keep a previous version.</summary>
    public string NewStorePath(string name)
    {
        lock (_lock)
        {
            // Only the folder: the run itself appears once a change is really recorded.
            var dir = Path.Combine(_dir, "store");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, $"{++_store:D6}-{PathUtil.SafeName(name)}");
        }
    }

    /// <summary>
    /// Keeps the current version of a small file before it is overwritten. The same content is kept only once per
    /// run: a server list written to 7 instances needs one copy, not 7.
    /// </summary>
    public string KeepCopy(string path)
    {
        var data = File.ReadAllBytes(path);
        var sha = Journal.Sha(data);
        lock (_lock)
            if (_keptBySha.TryGetValue(sha, out var known) && File.Exists(known)) return known;
        var dst = NewStorePath(Path.GetFileName(path));
        File.WriteAllBytes(dst, data);
        File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(path));
        lock (_lock) _keptBySha[sha] = dst;
        return dst;
    }

    public void Add(JournalOp op, string instanceId)
    {
        lock (_lock)
        {
            var r = Ensure();
            op.Time = DateTime.Now;
            _ops!.WriteLine(JsonSerializer.Serialize(op, Journal.OpJson));
            _ops.Flush();
            lock (r)
            {
                Journal.Tally(r, op);
                if (!r.InstanceIds.Contains(instanceId)) r.InstanceIds.Add(instanceId);
            }
            if ((DateTime.Now - _lastSave).TotalSeconds >= 2)
            {
                _journal.Save(r);
                _lastSave = DateTime.Now;
            }
        }
        _journal.RaiseChanged();
    }

    /// <summary>An error always gets a run entry; a plain note only if the run changed something.</summary>
    public void Note(string text, bool error)
    {
        lock (_lock)
        {
            if (!error && _run == null) return;
            var r = Ensure();
            lock (r)
            {
                if (error) r.Failed++;
                if (r.Notes.Count < 100 && !r.Notes.Contains(text)) r.Notes.Add(text);
            }
        }
        _journal.RaiseChanged();
    }

    public void Finish(string status, int waiting, Dictionary<string, long> freeAfter)
    {
        lock (_lock)
        {
            if (_run == null) return;
            lock (_run)
            {
                _run.End = DateTime.Now;
                _run.Waiting = waiting;
                _run.FreeAfter = freeAfter;
                _run.Status = status;
            }
            _ops?.Dispose();
            _ops = null;
            _journal.Save(_run);
        }
        _journal.RaiseChanged(force: true);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_run is { Status: "running" })
            {
                _run.Status = "aborted";
                _run.End = DateTime.Now;
                _journal.Save(_run);
            }
            _ops?.Dispose();
            _ops = null;
            if (_run == null)
            {
                // nothing changed: remove a reserved but unused backup folder
                try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
            }
        }
    }
}
