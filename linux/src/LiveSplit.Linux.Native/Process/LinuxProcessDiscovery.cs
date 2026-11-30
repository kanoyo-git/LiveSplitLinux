using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace LiveSplit.Linux.Native.Process;

public sealed class LinuxProcessInfo
{
    public int Pid { get; init; }
    public string Comm { get; init; }
    public string DisplayName { get; init; }
    public string ExecutableName { get; init; }
    public string LinuxExePath { get; init; }
    public string WindowsExePath { get; init; }
    public string CommandLine { get; init; }
    public bool IsWineOrProton { get; init; }
    public string WinePrefix { get; init; }

    /// <summary>
    /// Normalized name without .exe extension (matches Windows Process.ProcessName convention for ASL scripts).
    /// </summary>
    public string NormalizedName
    {
        get
        {
            string n = ExecutableName ?? Comm ?? string.Empty;
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return n[..^4];
            return n;
        }
    }
}

public static class LinuxProcessDiscovery
{
    private static readonly HashSet<string> WrapperBinaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "reaper", "steam-launch-wrapper", "pressure-vessel-wrap", "pv-bwrap", "srt-bwrap",
        "proton", "umu-run", "python", "python3", "sh", "bash", "zsh", "env", "gamemoderun",
        "mangohud", "gamescope", "wineserver", "winedbg"
    };

    private static readonly HashSet<string> WineHelperExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "wineboot.exe", "services.exe", "winedevice.exe", "plugplay.exe", "svchost.exe",
        "rpcss.exe", "explorer.exe", "conhost.exe", "tabtip.exe", "start.exe",
        "steam.exe", "winemenubuilder.exe", "rundll32.exe", "mscorsvw.exe", "crashhandler.exe"
    };

    public static bool IsWineHelperExecutable(string exeName) =>
        !string.IsNullOrEmpty(exeName) && WineHelperExes.Contains(exeName);

    public static List<LinuxProcessInfo> ListAllProcesses()
    {
        var results = new List<LinuxProcessInfo>(256);
        try
        {
            foreach (string dir in Directory.EnumerateDirectories("/proc"))
            {
                string name = Path.GetFileName(dir);
                if (!int.TryParse(name, out int pid) || pid <= 0)
                    continue;

                var info = InspectProcess(pid);
                if (info != null)
                {
                    results.Add(info);
                }
            }
        }
        catch { }

        return results;
    }

    public static LinuxProcessInfo InspectProcess(int pid)
    {
        string procDir = $"/proc/{pid}";
        if (!Directory.Exists(procDir)) return null;

        try
        {
            string comm = ReadTextTrimmed($"{procDir}/comm");
            if (string.IsNullOrEmpty(comm)) return null;

            string[] argv = ReadCmdlineArgv($"{procDir}/cmdline");
            string cmdline = string.Join(' ', argv);
            string exeLink = TryReadExeLink(pid);
            string exeBase = !string.IsNullOrEmpty(exeLink) ? Path.GetFileName(exeLink) : null;

            // Check if this is a wrapper script/launcher (e.g. python3 .../proton run Game.exe) rather than the actual process
            bool isLauncherWrapper = !string.IsNullOrEmpty(exeBase) && WrapperBinaries.Contains(exeBase);

            string winExePath = null;
            bool isWine = false;

            if (!isLauncherWrapper)
            {
                // Check if wine binary or Windows .exe in argv[0]
                bool exeIsWine = !string.IsNullOrEmpty(exeBase)
                    && (exeBase.StartsWith("wine", StringComparison.OrdinalIgnoreCase)
                        || exeBase.Equals("ntdll.so", StringComparison.OrdinalIgnoreCase));

                if (argv.Length > 0 && LooksLikeWindowsExe(argv[0]))
                {
                    winExePath = argv[0];
                    isWine = true;
                }
                else if (exeIsWine)
                {
                    isWine = true;
                    // Look for first .exe argument (skip wine/wine64 itself)
                    for (int i = 0; i < argv.Length; i++)
                    {
                        if (LooksLikeWindowsExe(argv[i]))
                        {
                            winExePath = argv[i];
                            break;
                        }
                    }
                }
            }

            string winePrefix = null;
            if (isWine)
            {
                winePrefix = ReadEnvVar($"{procDir}/environ", "WINEPREFIX");
                if (string.IsNullOrEmpty(winePrefix))
                {
                    string compat = ReadEnvVar($"{procDir}/environ", "STEAM_COMPAT_DATA_PATH");
                    if (!string.IsNullOrEmpty(compat))
                    {
                        winePrefix = Path.Combine(compat, "pfx");
                    }
                }
            }

            string executableName;
            if (isWine && !string.IsNullOrEmpty(winExePath))
            {
                executableName = ExtractFileName(winExePath);
            }
            else if (!string.IsNullOrEmpty(exeBase))
            {
                executableName = exeBase;
            }
            else if (argv.Length > 0 && !string.IsNullOrEmpty(argv[0]))
            {
                executableName = ExtractFileName(argv[0]);
            }
            else
            {
                executableName = comm;
            }

            string displayName = isWine
                ? $"{executableName} [Proton/Wine]"
                : executableName;

            return new LinuxProcessInfo
            {
                Pid = pid,
                Comm = comm,
                DisplayName = displayName,
                ExecutableName = executableName,
                LinuxExePath = exeLink,
                WindowsExePath = winExePath,
                CommandLine = cmdline,
                IsWineOrProton = isWine,
                WinePrefix = winePrefix
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Finds running native Linux AND Proton/Wine processes matching an ASL/LiveSplit process name.
    /// E.g. "Hollow Knight" matches "Hollow Knight.exe" under Proton even when /proc/pid/comm is truncated to 15 chars!
    /// </summary>
    public static System.Diagnostics.Process[] FindProcessesByName(string requestedName)
    {
        if (string.IsNullOrWhiteSpace(requestedName)) return [];

        string cleanTarget = requestedName.Trim();
        string targetNoExe = cleanTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? cleanTarget[..^4]
            : cleanTarget;

        var matched = new List<System.Diagnostics.Process>();
        bool targetIsHelper = WineHelperExes.Contains(cleanTarget) || WineHelperExes.Contains(targetNoExe + ".exe");

        foreach (var info in ListAllProcesses())
        {
            if (WrapperBinaries.Contains(info.ExecutableName) && !string.Equals(info.ExecutableName, cleanTarget, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!targetIsHelper && info.IsWineOrProton && WineHelperExes.Contains(info.ExecutableName))
                continue;

            if (MatchesName(info, cleanTarget, targetNoExe))
            {
                try
                {
                    var p = System.Diagnostics.Process.GetProcessById(info.Pid);
                    if (!p.HasExited)
                    {
                        matched.Add(p);
                    }
                }
                catch { }
            }
        }

        // Order most recently started first (matches LiveSplit ASLScript.TryConnect behavior)
        return [.. matched.OrderByDescending(p =>
        {
            try { return p.StartTime; }
            catch { return DateTime.MinValue; }
        })];
    }

    public static bool MatchesName(LinuxProcessInfo info, string rawTarget, string targetNoExe)
    {
        if (string.Equals(info.ExecutableName, rawTarget, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(info.NormalizedName, targetNoExe, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(info.Comm, rawTarget, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(info.Comm, targetNoExe, StringComparison.OrdinalIgnoreCase)) return true;

        // Linux /proc/<pid>/comm truncates to 15 chars; match against full executable basename
        if (!string.IsNullOrEmpty(info.LinuxExePath))
        {
            string exeBase = Path.GetFileName(info.LinuxExePath);
            if (string.Equals(exeBase, rawTarget, StringComparison.OrdinalIgnoreCase)) return true;
            // Native Linux binaries like "Celeste.bin.x86_64" matching "Celeste"
            string withoutArchSuffix = StripNativeSuffix(exeBase);
            if (string.Equals(withoutArchSuffix, targetNoExe, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static string StripNativeSuffix(string name)
    {
        foreach (string suffix in new[] { ".bin.x86_64", ".bin.x86", ".x86_64", ".x86", "_linux64", "_linux32", "_linux", ".linux", ".elf" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^suffix.Length];
        }
        return name;
    }

    public static bool LooksLikeWindowsExe(string arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return false;
        string trimmed = arg.Trim().Trim('"');
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    public static string ExtractFileName(string path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        string trimmed = path.Trim().Trim('"');
        int idx = trimmed.LastIndexOfAny(['/', '\\']);
        return idx >= 0 ? trimmed[(idx + 1)..] : trimmed;
    }

    private static string[] ReadCmdlineArgv(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) return [];
            var parts = new List<string>();
            int start = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] == 0)
                {
                    if (i > start) parts.Add(Encoding.UTF8.GetString(bytes, start, i - start));
                    start = i + 1;
                }
            }
            if (start < bytes.Length) parts.Add(Encoding.UTF8.GetString(bytes, start, bytes.Length - start));
            return [.. parts];
        }
        catch
        {
            return [];
        }
    }

    private static string ReadEnvVar(string environPath, string varName)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(environPath);
            string prefix = varName + "=";
            int start = 0;
            for (int i = 0; i <= bytes.Length; i++)
            {
                if (i == bytes.Length || bytes[i] == 0)
                {
                    if (i > start)
                    {
                        string entry = Encoding.UTF8.GetString(bytes, start, i - start);
                        if (entry.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            return entry[prefix.Length..];
                        }
                    }
                    start = i + 1;
                }
            }
        }
        catch { }
        return null;
    }

    private static string ReadTextTrimmed(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch { return null; }
    }

    private static string TryReadExeLink(int pid)
    {
        try { return File.ResolveLinkTarget($"/proc/{pid}/exe", true)?.FullName; }
        catch { return null; }
    }
}
