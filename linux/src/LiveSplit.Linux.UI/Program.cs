using Avalonia;
using LiveSplit.Linux.Native.Process;
using LiveSplit.Options;
using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace LiveSplit.Linux.UI;

internal static class Program
{
    public static string InitialSplitsPath { get; private set; }
    public static string InitialLayoutPath { get; private set; }
    public static string InitialAutoSplitterPath { get; private set; }
    public static string[] LaunchArgs { get; private set; } = [];

    [STAThread]
    public static void Main(string[] args)
    {
        LaunchArgs = args ?? [];

        // If ptrace_scope blocks game memory reading for auto-splitters and CAP_SYS_PTRACE is not set,
        // invoke the desktop Polkit password dialog (pkexec setcap cap_sys_ptrace=eip) and seamlessly relaunch.
        if (!LinuxProcessMemory.HasMemoryReadPermission())
        {
            LinuxProcessMemory.TryRequestMemoryReadPermissionViaPkexec(LaunchArgs, out bool relaunched);
            if (relaunched)
            {
                return;
            }
        }

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-s" && i + 1 < args.Length)
                InitialSplitsPath = args[++i];
            else if (args[i] == "-l" && i + 1 < args.Length)
                InitialLayoutPath = args[++i];
            else if (args[i] == "-a" && i + 1 < args.Length)
                InitialAutoSplitterPath = args[++i];
            else if (args[i].EndsWith(".lss", StringComparison.OrdinalIgnoreCase))
                InitialSplitsPath = args[i];
            else if (args[i].EndsWith(".lsl", StringComparison.OrdinalIgnoreCase))
                InitialLayoutPath = args[i];
            else if (args[i].EndsWith(".asl", StringComparison.OrdinalIgnoreCase) || args[i].EndsWith(".wasm", StringComparison.OrdinalIgnoreCase))
                InitialAutoSplitterPath = args[i];
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Log.Error(ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception);
            e.SetObserved();
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions
            {
                // xdg-desktop-portal rejects every request from a process that holds file capabilities
                // (setcap cap_sys_ptrace=eip makes it non-dumpable, so the portal cannot open /proc/<pid>/root
                // and answers "AccessDenied: Portal operation not allowed"). Use the in-process GTK picker then.
                UseDBusFilePicker = !HasFileCapabilities()
            })
            .LogToTrace();

    /// <summary>True when the process runs with any permitted capability (e.g. granted via setcap on the binary).</summary>
    private static bool HasFileCapabilities()
    {
        try
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("CapPrm:", StringComparison.Ordinal))
                {
                    return ulong.TryParse(line["CapPrm:".Length..].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong caps)
                        && caps != 0;
                }
            }
        }
        catch { }
        return false;
    }
}
