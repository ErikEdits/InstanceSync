using System.Security.Cryptography;
using System.Text;

namespace InstanceSync.Core;

/// <summary>Where InstanceSync keeps its own data (config, state, trash, backups).</summary>
public static class AppPaths
{
    public static string Home { get; private set; } = ResolveHome();

    static string ResolveHome()
    {
        var env = Environment.GetEnvironmentVariable("INSTANCESYNC_HOME");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InstanceSync");
    }

    /// <summary>Used by tests to point everything at a scratch folder.</summary>
    public static void OverrideHome(string path) => Home = Path.GetFullPath(path);

    public static string ConfigFile => Path.Combine(Home, "config.json");
    public static string StateFile => Path.Combine(Home, "state.json");
    public static string TrashDir => Path.Combine(Home, "trash");
    public static string TrashIndex => Path.Combine(TrashDir, "index.json");
    public static string BackupDir => Path.Combine(Home, "backups");
    public static string LogFile => Path.Combine(Home, "log.txt");
    public static string JournalDir => Path.Combine(Home, "journal");

    /// <summary>Short stable id of the data folder, used to name the single-instance mutex.</summary>
    public static string HomeHash => PathUtil.ShortHash(Home.ToLowerInvariant());
}

/// <summary>The Windows user folders that launchers live in. Can be redirected to a fake root for tests.</summary>
public sealed record SystemDirs(string AppData, string LocalAppData, string UserProfile)
{
    public static SystemDirs Current()
    {
        var fake = Environment.GetEnvironmentVariable("INSTANCESYNC_FAKE_ROOT");
        if (!string.IsNullOrWhiteSpace(fake)) return FromFakeRoot(fake);
        return new SystemDirs(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    public static SystemDirs FromFakeRoot(string root)
    {
        var f = Path.GetFullPath(root);
        return new SystemDirs(Path.Combine(f, "AppData", "Roaming"), Path.Combine(f, "AppData", "Local"), f);
    }

    public bool IsFake => Environment.GetEnvironmentVariable("INSTANCESYNC_FAKE_ROOT") is { Length: > 0 };
}

public static class PathUtil
{
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return full.Length > 3 ? full.TrimEnd('\\', '/') : full;
    }

    /// <summary>Case-insensitive identity of a folder (Windows paths ignore case).</summary>
    public static string Key(string path) => Normalize(path).ToLowerInvariant();

    public static string RelKey(string rel) => rel.Replace('\\', '/').Trim('/').ToLowerInvariant();

    /// <summary>Modification time in 2-second steps (FAT/exFAT precision), so copies compare equal everywhere.</summary>
    public static long MtimeKey(DateTime utc) => utc.Ticks / (TimeSpan.TicksPerSecond * 2);

    public static string ShortHash(string s)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(bytes, 0, 4).ToLowerInvariant();
    }

    public static string SafeName(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s) sb.Append(Path.GetInvalidFileNameChars().Contains(c) ? '_' : c);
        var r = sb.ToString().Trim();
        return r.Length == 0 ? "_" : (r.Length > 60 ? r[..60] : r);
    }

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static void ClearReadOnly(string file)
    {
        try
        {
            var attr = File.GetAttributes(file);
            if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, attr & ~FileAttributes.ReadOnly);
        }
        catch { /* best effort */ }
    }

    public static void AtomicWriteBytes(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".isync-tmp";
        File.WriteAllBytes(tmp, data);
        if (File.Exists(path)) ClearReadOnly(path);
        File.Move(tmp, path, overwrite: true);
    }

    public static void AtomicWriteText(string path, string text) =>
        AtomicWriteBytes(path, new UTF8Encoding(false).GetBytes(text));

    public static void MoveFile(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        ClearReadOnly(src);
        if (SameVolume(src, dst)) { File.Move(src, dst, overwrite: true); return; }
        File.Copy(src, dst, overwrite: true);
        File.Delete(src);
    }

    public static void MoveDirectory(string src, string dst)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (SameVolume(src, dst)) { Directory.Move(src, dst); return; }
        CopyDirectory(src, dst);
        DeleteDirectory(src);
    }

    public static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dst, Path.GetRelativePath(src, file)), overwrite: true);
    }

    public static void DeleteDirectory(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) ClearReadOnly(f);
        Directory.Delete(dir, recursive: true);
    }

    public static long DirectorySize(string dir)
    {
        long total = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) total += f.Length;
        }
        catch { /* ignore */ }
        return total;
    }

    /// <summary>Removes empty folders from <paramref name="dir"/> upwards, but never <paramref name="stopAt"/> itself.</summary>
    public static void RemoveEmptyParents(string dir, string stopAt)
    {
        var stop = Key(stopAt);
        var cur = dir;
        while (!string.IsNullOrEmpty(cur) && Key(cur) != stop && Key(cur).StartsWith(stop, StringComparison.Ordinal))
        {
            try
            {
                if (!Directory.Exists(cur) || Directory.EnumerateFileSystemEntries(cur).Any()) return;
                Directory.Delete(cur);
            }
            catch { return; }
            cur = Path.GetDirectoryName(cur);
        }
    }

    /// <summary>Resolves junctions/symlinks so two instances that share one folder are treated as one.</summary>
    public static string PhysicalKey(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            if (info.Exists && info.LinkTarget != null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true);
                if (target != null) return Key(target.FullName);
            }
        }
        catch { /* fall through */ }
        return Key(dir);
    }

    /// <summary>Free bytes on the drive of <paramref name="path"/>; long.MaxValue if that cannot be read (network paths).</summary>
    public static long FreeSpace(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return long.MaxValue;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return long.MaxValue; }
    }

    /// <summary>Drive of a path as shown to the user, e.g. "C:".</summary>
    public static string DriveOf(string path)
    {
        try { return (Path.GetPathRoot(Path.GetFullPath(path)) ?? path).TrimEnd('\\'); }
        catch { return path; }
    }

    public static string FormatBytes(long bytes)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : $"{v:0.#} {u[i]}";
    }
}
