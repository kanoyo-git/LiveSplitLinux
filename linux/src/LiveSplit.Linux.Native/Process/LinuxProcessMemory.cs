using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace LiveSplit.Linux.Native.Process;

[Flags]
public enum LinuxMemProtect : uint
{
    NoAccess = 0x01,
    ReadOnly = 0x02,
    ReadWrite = 0x04,
    WriteCopy = 0x08,
    Execute = 0x10,
    ExecuteRead = 0x20,
    ExecuteReadWrite = 0x40,
    ExecuteWriteCopy = 0x80,
}

public enum LinuxMemType : uint
{
    Private = 0x20000,
    Mapped = 0x40000,
    Image = 0x1000000,
}

public readonly record struct LinuxMemoryRegion(
    ulong StartAddress,
    ulong EndAddress,
    bool Readable,
    bool Writable,
    bool Executable,
    bool IsPrivate,
    ulong FileOffset,
    ulong Inode,
    string PathName)
{
    public ulong Size => EndAddress > StartAddress ? EndAddress - StartAddress : 0;

    public LinuxMemProtect ToWin32Protect()
    {
        if (Executable)
        {
            if (Writable) return LinuxMemProtect.ExecuteReadWrite;
            if (Readable) return LinuxMemProtect.ExecuteRead;
            return LinuxMemProtect.Execute;
        }
        if (Writable) return LinuxMemProtect.ReadWrite;
        if (Readable) return LinuxMemProtect.ReadOnly;
        return LinuxMemProtect.NoAccess;
    }

    public LinuxMemType ToWin32Type()
    {
        if (!string.IsNullOrEmpty(PathName) && !PathName.StartsWith('['))
        {
            string lower = PathName.ToLowerInvariant();
            if (lower.EndsWith(".exe") || lower.EndsWith(".dll") || lower.EndsWith(".so") || lower.Contains(".so."))
            {
                return LinuxMemType.Image;
            }
            return LinuxMemType.Mapped;
        }
        return LinuxMemType.Private;
    }
}

public static class LinuxProcessMemory
{
    private const int SIGSTOP = 19;
    private const int SIGCONT = 18;
    private const int EPERM = 1;
    private const int EACCES = 13;

    [StructLayout(LayoutKind.Sequential)]
    private struct IoVec
    {
        public IntPtr iov_base;
        public nuint iov_len;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern nint process_vm_readv(
        int pid,
        ref IoVec local_iov,
        nuint liovcnt,
        ref IoVec remote_iov,
        nuint riovcnt,
        nuint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern nint process_vm_writev(
        int pid,
        ref IoVec local_iov,
        nuint liovcnt,
        ref IoVec remote_iov,
        nuint riovcnt,
        nuint flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    public static bool HasPtracePermissionError { get; private set; }
    public static string LastPermissionErrorMessage { get; private set; }

    public static int GetPtraceScope()
    {
        try
        {
            const string path = "/proc/sys/kernel/yama/ptrace_scope";
            if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out int val))
            {
                return val;
            }
        }
        catch { }
        return 0;
    }

    public static bool HasCapSysPtrace()
    {
        try
        {
            const ulong CAP_SYS_PTRACE_BIT = 1UL << 19;
            foreach (string line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("CapEff:", StringComparison.Ordinal))
                {
                    string hex = line["CapEff:".Length..].Trim();
                    if (ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong capEff))
                    {
                        return (capEff & CAP_SYS_PTRACE_BIT) != 0;
                    }
                    break;
                }
            }
        }
        catch { }
        return false;
    }

    public static bool HasMemoryReadPermission() => GetPtraceScope() == 0 || HasCapSysPtrace();

    public static string GetPtraceFixCommand()
    {
        string exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath) && !Path.GetFileName(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return $"sudo setcap cap_sys_ptrace=eip \"{exePath}\"";
        }
        return "sudo sysctl -w kernel.yama.ptrace_scope=0";
    }

    public static string FindExecutableOnSystem(string name, params string[] preferredPaths)
    {
        if (preferredPaths != null)
        {
            foreach (string candidate in preferredPaths)
            {
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
                    return candidate;
            }
        }

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            string full = Path.Combine(dir, name);
            if (File.Exists(full))
                return full;
        }
        return null;
    }

    /// <summary>
    /// Builds the pkexec argument vector needed to grant memory-read access to LiveSplit.
    /// Uses `setcap cap_sys_ptrace=eip <LiveSplit>` for the native apphost (persists across runs,
    /// requires relaunching the binary so CapEff takes effect), or `sysctl -w kernel.yama.ptrace_scope=0`
    /// when hosted under `dotnet`.
    /// </summary>
    public static bool TryBuildPkexecPermissionCommand(
        string processPath,
        string setcapPath,
        string sysctlPath,
        out string[] pkexecArgs,
        out bool needsRelaunch)
    {
        pkexecArgs = null;
        needsRelaunch = false;

        bool isLiveSplitApphost = !string.IsNullOrWhiteSpace(processPath)
            && !Path.GetFileName(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);

        if (isLiveSplitApphost && !string.IsNullOrWhiteSpace(setcapPath))
        {
            pkexecArgs = [setcapPath, "cap_sys_ptrace=eip", processPath];
            needsRelaunch = true;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(sysctlPath))
        {
            pkexecArgs = [sysctlPath, "-w", "kernel.yama.ptrace_scope=0"];
            needsRelaunch = false;
            return true;
        }

        return false;
    }

    /// <summary>
    /// If Yama ptrace_scope restricts cross-process memory reads and CAP_SYS_PTRACE is not set,
    /// prompts the user via the desktop Polkit password dialog (`pkexec`) to grant `cap_sys_ptrace=eip`
    /// and seamlessly relaunches LiveSplit with the new capability active.
    /// </summary>
    public static bool TryRequestMemoryReadPermissionViaPkexec(string[] originalArgs, out bool relaunched, bool ignoreAttemptGuard = false)
    {
        relaunched = false;

        if (HasMemoryReadPermission())
            return true;

        if (string.Equals(Environment.GetEnvironmentVariable("LIVESPLIT_NO_ELEVATE"), "1", StringComparison.Ordinal))
            return false;

        if (!ignoreAttemptGuard && string.Equals(Environment.GetEnvironmentVariable("LIVESPLIT_ELEVATION_ATTEMPTED"), "1", StringComparison.Ordinal))
            return false;

        bool hasDisplay = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
        if (!hasDisplay)
            return false;

        string pkexec = FindExecutableOnSystem("pkexec", "/usr/bin/pkexec", "/bin/pkexec");
        if (string.IsNullOrEmpty(pkexec))
            return false;

        string setcap = FindExecutableOnSystem("setcap", "/usr/bin/setcap", "/usr/sbin/setcap", "/sbin/setcap");
        string sysctl = FindExecutableOnSystem("sysctl", "/usr/bin/sysctl", "/usr/sbin/sysctl", "/sbin/sysctl");
        string exePath = Environment.ProcessPath;

        if (!TryBuildPkexecPermissionCommand(exePath, setcap, sysctl, out string[] pkexecArgs, out bool needsRelaunch))
            return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = pkexec,
                UseShellExecute = false
            };
            foreach (string arg in pkexecArgs)
            {
                psi.ArgumentList.Add(arg);
            }

            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null) return false;
            proc.WaitForExit();
            if (proc.ExitCode != 0)
            {
                return false;
            }

            if (needsRelaunch && !string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var relaunchPsi = new ProcessStartInfo
                {
                    FileName = exePath,
                    UseShellExecute = false
                };
                if (originalArgs != null)
                {
                    foreach (string a in originalArgs)
                        relaunchPsi.ArgumentList.Add(a);
                }
                relaunchPsi.Environment["LIVESPLIT_ELEVATION_ATTEMPTED"] = "1";

                using var child = System.Diagnostics.Process.Start(relaunchPsi);
                if (child != null)
                {
                    relaunched = true;
                    return true;
                }
            }

            return HasMemoryReadPermission();
        }
        catch
        {
            return false;
        }
    }

    public static unsafe bool ReadMemory(int pid, ulong address, Span<byte> buffer, out int bytesRead)
    {
        bytesRead = 0;
        if (pid <= 0 || address == 0 || buffer.IsEmpty)
        {
            return false;
        }

        fixed (byte* ptr = buffer)
        {
            var local = new IoVec { iov_base = (IntPtr)ptr, iov_len = (nuint)buffer.Length };
            var remote = new IoVec { iov_base = unchecked((IntPtr)address), iov_len = (nuint)buffer.Length };

            nint res = process_vm_readv(pid, ref local, 1, ref remote, 1, 0);
            if (res == buffer.Length)
            {
                bytesRead = (int)res;
                return true;
            }

            if (res > 0)
            {
                bytesRead = (int)res;
                // Partial read across region boundary; try /proc/<pid>/mem fallback to see if rest is readable
            }
            else
            {
                int err = Marshal.GetLastPInvokeError();
                if (err is EPERM or EACCES)
                {
                    RecordPermissionError(pid, err);
                }
            }
        }

        // Fallback to /proc/<pid>/mem
        return ReadMemoryViaProcMem(pid, address, buffer, out bytesRead);
    }

    public static bool ReadMemory(int pid, ulong address, byte[] buffer, out int bytesRead)
        => ReadMemory(pid, address, buffer.AsSpan(), out bytesRead);

    public static unsafe bool WriteMemory(int pid, ulong address, ReadOnlySpan<byte> buffer, out int bytesWritten)
    {
        bytesWritten = 0;
        if (pid <= 0 || address == 0 || buffer.IsEmpty)
        {
            return false;
        }

        fixed (byte* ptr = buffer)
        {
            var local = new IoVec { iov_base = (IntPtr)ptr, iov_len = (nuint)buffer.Length };
            var remote = new IoVec { iov_base = unchecked((IntPtr)address), iov_len = (nuint)buffer.Length };

            nint res = process_vm_writev(pid, ref local, 1, ref remote, 1, 0);
            if (res == buffer.Length)
            {
                bytesWritten = (int)res;
                return true;
            }

            if (res < 0)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err is EPERM or EACCES)
                {
                    RecordPermissionError(pid, err);
                }
            }
        }

        return WriteMemoryViaProcMem(pid, address, buffer, out bytesWritten);
    }

    private static bool ReadMemoryViaProcMem(int pid, ulong address, Span<byte> buffer, out int bytesRead)
    {
        bytesRead = 0;
        if (address > long.MaxValue) return false;
        try
        {
            using var handle = File.OpenHandle($"/proc/{pid}/mem", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int total = 0;
            while (total < buffer.Length)
            {
                int n = RandomAccess.Read(handle, buffer[total..], (long)address + total);
                if (n <= 0) break;
                total += n;
            }
            bytesRead = total;
            return total == buffer.Length;
        }
        catch (UnauthorizedAccessException)
        {
            RecordPermissionError(pid, EPERM);
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool WriteMemoryViaProcMem(int pid, ulong address, ReadOnlySpan<byte> buffer, out int bytesWritten)
    {
        bytesWritten = 0;
        if (address > long.MaxValue) return false;
        try
        {
            using var handle = File.OpenHandle($"/proc/{pid}/mem", FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            RandomAccess.Write(handle, buffer, (long)address);
            bytesWritten = buffer.Length;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            RecordPermissionError(pid, EPERM);
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void RecordPermissionError(int pid, int errno)
    {
        HasPtracePermissionError = true;
        int scope = GetPtraceScope();
        LastPermissionErrorMessage =
            $"Permission denied (errno={errno}) reading memory of PID {pid}. " +
            $"Linux Yama ptrace_scope={scope}. " +
            $"Grant CAP_SYS_PTRACE (sudo setcap cap_sys_ptrace=eip <LiveSplit>) or temporarily set kernel.yama.ptrace_scope=0.";
    }

    public static bool SuspendProcess(int pid) => pid > 0 && kill(pid, SIGSTOP) == 0;
    public static bool ResumeProcess(int pid) => pid > 0 && kill(pid, SIGCONT) == 0;

    public static List<LinuxMemoryRegion> ReadMemoryMaps(int pid)
    {
        var regions = new List<LinuxMemoryRegion>(256);
        string mapsPath = $"/proc/{pid}/maps";
        if (!File.Exists(mapsPath))
        {
            return regions;
        }

        try
        {
            foreach (string line in File.ReadLines(mapsPath))
            {
                if (TryParseMapLine(line, out LinuxMemoryRegion region))
                {
                    regions.Add(region);
                }
            }
        }
        catch { }

        return regions;
    }

    public static bool TryParseMapLine(string line, out LinuxMemoryRegion region)
    {
        region = default;
        if (string.IsNullOrWhiteSpace(line)) return false;

        // Format: 00400000-00452000 r-xp 00000000 08:02 173521      /usr/bin/dbus-daemon
        int dash = line.IndexOf('-');
        if (dash <= 0) return false;

        int sp1 = line.IndexOf(' ', dash + 1);
        if (sp1 <= dash + 1) return false;

        if (!ulong.TryParse(line.AsSpan(0, dash), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong start))
            return false;
        if (!ulong.TryParse(line.AsSpan(dash + 1, sp1 - dash - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong end))
            return false;

        int pos = SkipSpaces(line, sp1);
        int sp2 = line.IndexOf(' ', pos);
        if (sp2 <= pos) return false;
        ReadOnlySpan<char> perms = line.AsSpan(pos, sp2 - pos);
        bool r = perms.Length > 0 && perms[0] == 'r';
        bool w = perms.Length > 1 && perms[1] == 'w';
        bool x = perms.Length > 2 && perms[2] == 'x';
        bool isPrivate = perms.Length <= 3 || perms[3] == 'p';

        pos = SkipSpaces(line, sp2);
        int sp3 = line.IndexOf(' ', pos);
        if (sp3 <= pos) return false;
        ulong.TryParse(line.AsSpan(pos, sp3 - pos), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong offset);

        // dev
        pos = SkipSpaces(line, sp3);
        int sp4 = line.IndexOf(' ', pos);
        if (sp4 <= pos) return false;

        // inode
        pos = SkipSpaces(line, sp4);
        int sp5 = line.IndexOf(' ', pos);
        ulong inode = 0;
        string pathName = string.Empty;
        if (sp5 < 0)
        {
            ulong.TryParse(line.AsSpan(pos), NumberStyles.Integer, CultureInfo.InvariantCulture, out inode);
        }
        else
        {
            ulong.TryParse(line.AsSpan(pos, sp5 - pos), NumberStyles.Integer, CultureInfo.InvariantCulture, out inode);
            int pathStart = SkipSpaces(line, sp5);
            if (pathStart < line.Length)
            {
                pathName = line[pathStart..].TrimEnd();
                if (pathName.EndsWith(" (deleted)", StringComparison.Ordinal))
                {
                    pathName = pathName[..^" (deleted)".Length];
                }
            }
        }

        region = new LinuxMemoryRegion(start, end, r, w, x, isPrivate, offset, inode, pathName);
        return true;
    }

    private static int SkipSpaces(string s, int index)
    {
        while (index < s.Length && s[index] == ' ') index++;
        return index;
    }
}
