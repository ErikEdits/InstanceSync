using System.Diagnostics;
using System.Runtime.InteropServices;

namespace InstanceSync.Core;

/// <summary>Finds out which instances are being played right now.</summary>
public static class RunningDetector
{
    /// <summary>Game folders (as <see cref="PathUtil.Key"/>) of all running Minecraft processes found by command line.</summary>
    public static HashSet<string> RunningGameDirs()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        Process[] procs;
        try { procs = Process.GetProcesses(); } catch { return set; }
        foreach (var p in procs)
        {
            try
            {
                var name = p.ProcessName;
                if (!name.Contains("java", StringComparison.OrdinalIgnoreCase) &&
                    !name.Contains("minecraft", StringComparison.OrdinalIgnoreCase)) continue;
                var cmd = GetCommandLine(p.Id);
                if (cmd == null) continue;
                var gd = ExtractGameDir(cmd);
                if (gd != null) set.Add(PathUtil.Key(gd));
            }
            catch { /* process ended or no access */ }
            finally { p.Dispose(); }
        }
        return set;
    }

    /// <summary>
    /// Fallback for launchers that do not pass --gameDir (Prism, MultiMC): Minecraft keeps logs/latest.log open
    /// for writing while it runs. Opening it without write sharing fails exactly then.
    /// </summary>
    public static bool IsLogInUse(string gameDir)
    {
        var log = Path.Combine(gameDir, "logs", "latest.log");
        if (!File.Exists(log)) return false;
        try
        {
            using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33) { return true; }
        catch { return false; }
    }

    /// <summary>A world is open in a game exactly when its session.lock is locked.</summary>
    public static bool IsWorldLocked(string worldDir)
    {
        var lockFile = Path.Combine(worldDir, "session.lock");
        if (!File.Exists(lockFile)) return false;
        try
        {
            using var fs = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            fs.Lock(0, 1);
            fs.Unlock(0, 1);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static string? ExtractGameDir(string commandLine)
    {
        var args = SplitArgs(commandLine);
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--gameDir", StringComparison.OrdinalIgnoreCase))
            {
                var dir = args[i + 1];
                if (Path.IsPathRooted(dir)) return dir;
            }
        }
        // Some launchers (LabyMod) only set the working folder.
        foreach (var a in args)
            if (a.StartsWith("-Duser.dir=", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(a[11..]))
                return a[11..];
        return null;
    }

    /// <summary>
    /// LabyMod plays in a temporary overlay and writes back to .minecraft when the game closes, so a running
    /// LabyMod game means .minecraft is busy too.
    /// </summary>
    public static void AddSharedFolders(HashSet<string> running, SystemDirs d)
    {
        var labyInstances = PathUtil.Key(Path.Combine(d.AppData, "LabyMod", "instances")) + "\\";
        if (running.Any(k => k.StartsWith(labyInstances, StringComparison.Ordinal)))
            running.Add(PathUtil.Key(Path.Combine(d.AppData, ".minecraft")));
    }

    public static string[] SplitArgs(string commandLine)
    {
        var ptr = CommandLineToArgvW(commandLine, out var count);
        if (ptr == IntPtr.Zero) return [];
        try
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
                result[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(ptr, i * IntPtr.Size)) ?? "";
            return result;
        }
        finally { LocalFree(ptr); }
    }

    static string? GetCommandLine(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            int size = 4096;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var buf = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQueryInformationProcess(h, 60 /* ProcessCommandLineInformation */, buf, size, out var needed);
                    if (status == 0)
                    {
                        // UNICODE_STRING { ushort Length; ushort MaximumLength; IntPtr Buffer; }
                        var len = (ushort)Marshal.ReadInt16(buf);
                        var strPtr = Marshal.ReadIntPtr(buf, IntPtr.Size);
                        return len == 0 || strPtr == IntPtr.Zero ? null : Marshal.PtrToStringUni(strPtr, len / 2);
                    }
                    if (needed <= size) return null;
                    size = needed + 64;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr h, int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("shell32.dll", SetLastError = true)]
    static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string cmdLine, out int numArgs);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr mem);
}
