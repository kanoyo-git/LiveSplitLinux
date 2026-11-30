using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LiveSplit.AutoSplittingRuntime;

public class ASRLoader
{
    private static bool _resolverRegistered;
    private static IntPtr _loadedHandle;

    static ASRLoader()
    {
        EnsureResolver();
    }

    private static void EnsureResolver()
    {
        if (_resolverRegistered) return;
        _resolverRegistered = true;

        NativeLibrary.SetDllImportResolver(typeof(ASRLoader).Assembly, (libraryName, assembly, searchPath) =>
        {
            if (libraryName == "asr_capi")
            {
                if (_loadedHandle != IntPtr.Zero) return _loadedHandle;
                _loadedHandle = LoadNativeLibrary();
                return _loadedHandle;
            }
            return IntPtr.Zero;
        });
    }

    public static void LoadASR()
    {
        EnsureResolver();
        if (_loadedHandle == IntPtr.Zero)
        {
            _loadedHandle = LoadNativeLibrary();
        }
        if (_loadedHandle == IntPtr.Zero)
        {
            throw new DllNotFoundException("Unable to load native libasr_capi.so.");
        }
    }

    private static IntPtr LoadNativeLibrary()
    {
        string baseDir = AppContext.BaseDirectory;
        string asmDir = Path.GetDirectoryName(typeof(ASRLoader).Assembly.Location) ?? baseDir;
        string rid = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";

        string[] candidates =
        [
            Path.Combine(asmDir, "libasr_capi.so"),
            Path.Combine(baseDir, "Components", "libasr_capi.so"),
            Path.Combine(baseDir, "libasr_capi.so"),
            Path.Combine(baseDir, "native", rid, "libasr_capi.so"),
            "libasr_capi.so"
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
