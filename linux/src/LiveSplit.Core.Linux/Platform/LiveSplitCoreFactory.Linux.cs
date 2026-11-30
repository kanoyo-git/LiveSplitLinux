using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace LiveSplit;

public class LiveSplitCoreFactory
{
    private static bool _resolverRegistered;
    private static IntPtr _loadedHandle;

    static LiveSplitCoreFactory()
    {
        EnsureResolver();
    }

    private static void EnsureResolver()
    {
        if (_resolverRegistered) return;
        _resolverRegistered = true;

        NativeLibrary.SetDllImportResolver(typeof(LiveSplitCoreFactory).Assembly, (libraryName, assembly, searchPath) =>
        {
            if (libraryName == "livesplit_core")
            {
                if (_loadedHandle != IntPtr.Zero) return _loadedHandle;
                _loadedHandle = LoadNativeLibrary();
                return _loadedHandle;
            }
            return IntPtr.Zero;
        });
    }

    public static void LoadLiveSplitCore()
    {
        EnsureResolver();
        if (_loadedHandle == IntPtr.Zero)
        {
            _loadedHandle = LoadNativeLibrary();
        }
        if (_loadedHandle == IntPtr.Zero)
        {
            throw new DllNotFoundException("Unable to load native liblivesplit_core.so.");
        }
    }

    private static IntPtr LoadNativeLibrary()
    {
        string baseDir = AppContext.BaseDirectory;
        string rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";

        string[] candidates =
        [
            Path.Combine(baseDir, "liblivesplit_core.so"),
            Path.Combine(baseDir, "runtimes", rid, "native", "liblivesplit_core.so"),
            Path.Combine(baseDir, "native", rid, "liblivesplit_core.so"),
            Path.Combine(Environment.CurrentDirectory, "liblivesplit_core.so"),
            "liblivesplit_core.so"
        ];

        foreach (string candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, out IntPtr handle))
            {
                return handle;
            }
        }

        return IntPtr.Zero;
    }
}
