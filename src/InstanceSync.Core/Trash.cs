using System.Text.Json;

namespace InstanceSync.Core;

public sealed class TrashEntry
{
    public string Id { get; set; } = "";
    public DateTime DeletedAt { get; set; }
    public string InstanceName { get; set; } = "";
    public string Launcher { get; set; } = "";
    public string ItemId { get; set; } = "";
    public string RelPath { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public string TrashPath { get; set; } = "";
    /// <summary>"deleted" (removed in another instance) or "replaced" (replaced by a newer version).</summary>
    public string Reason { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
}

/// <summary>InstanceSync's own recycle bin: nothing the sync removes is lost for <see cref="AppConfig.TrashDays"/> days.</summary>
public sealed class Trash
{
    readonly object _lock = new();
    List<TrashEntry> _entries;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public Trash()
    {
        _entries = Load();
    }

    public event Action? Changed;

    public IReadOnlyList<TrashEntry> Entries
    {
        get { lock (_lock) return _entries.OrderByDescending(e => e.DeletedAt).ToList(); }
    }

    public long TotalSize
    {
        get { lock (_lock) return _entries.Sum(e => e.Size); }
    }

    static List<TrashEntry> Load()
    {
        try
        {
            if (File.Exists(AppPaths.TrashIndex))
                return JsonSerializer.Deserialize<List<TrashEntry>>(File.ReadAllText(AppPaths.TrashIndex), Json) ?? [];
        }
        catch { /* start fresh */ }
        return [];
    }

    void Save() => PathUtil.AtomicWriteText(AppPaths.TrashIndex, JsonSerializer.Serialize(_entries, Json));

    public TrashEntry? Find(string id)
    {
        lock (_lock) return _entries.FirstOrDefault(e => e.Id == id);
    }

    /// <summary>Moves a file or folder into the trash.</summary>
    public TrashEntry Put(string path, Instance inst, string itemId, string relPath, string reason) =>
        Put(path, inst.Name, inst.Launcher, itemId, relPath, reason);

    public TrashEntry Put(string path, string instanceName, string launcher, string itemId, string relPath, string reason)
    {
        var isDir = Directory.Exists(path);
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];
        var target = Path.Combine(AppPaths.TrashDir, id, Path.GetFileName(path));
        var size = isDir ? PathUtil.DirectorySize(path) : new FileInfo(path).Length;
        if (isDir) PathUtil.MoveDirectory(path, target); else PathUtil.MoveFile(path, target);

        var e = new TrashEntry
        {
            Id = id, DeletedAt = DateTime.Now, InstanceName = instanceName, Launcher = launcher, ItemId = itemId,
            RelPath = relPath, OriginalPath = path, TrashPath = target, Reason = reason, IsDirectory = isDir, Size = size,
        };
        lock (_lock)
        {
            _entries.Add(e);
            Save();
        }
        Changed?.Invoke();
        return e;
    }

    /// <summary>Puts an entry back where it came from. If that name is taken, " (restored)" is added.</summary>
    public string Restore(TrashEntry e)
    {
        var dest = e.OriginalPath;
        if (File.Exists(dest) || Directory.Exists(dest))
        {
            var dir = Path.GetDirectoryName(dest)!;
            var name = e.IsDirectory ? Path.GetFileName(dest) : Path.GetFileNameWithoutExtension(dest);
            var ext = e.IsDirectory ? "" : Path.GetExtension(dest);
            var suffix = Loc.T("trash.restoredSuffix");
            int n = 1;
            do
            {
                dest = Path.Combine(dir, $"{name} ({suffix}{(n > 1 ? " " + n : "")}){ext}");
                n++;
            } while (File.Exists(dest) || Directory.Exists(dest));
        }
        if (e.IsDirectory) PathUtil.MoveDirectory(e.TrashPath, dest); else PathUtil.MoveFile(e.TrashPath, dest);
        Remove(e, deleteFiles: true);
        return dest;
    }

    public void DeleteForever(TrashEntry e) => Remove(e, deleteFiles: true);

    void Remove(TrashEntry e, bool deleteFiles)
    {
        if (deleteFiles)
        {
            try
            {
                var folder = Path.Combine(AppPaths.TrashDir, e.Id);
                if (Directory.Exists(folder)) PathUtil.DeleteDirectory(folder);
            }
            catch { /* leave leftovers */ }
        }
        lock (_lock)
        {
            _entries.RemoveAll(x => x.Id == e.Id);
            Save();
        }
        Changed?.Invoke();
    }

    /// <summary>Deletes entries older than <paramref name="days"/> days for good.</summary>
    public int Purge(int days)
    {
        var limit = DateTime.Now.AddDays(-Math.Max(1, days));
        var old = Entries.Where(e => e.DeletedAt < limit).ToList();
        foreach (var e in old) DeleteForever(e);
        return old.Count;
    }

    public void Clear()
    {
        foreach (var e in Entries) DeleteForever(e);
    }
}
