using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LiveSplit.Linux.Native.Process;

public sealed class LinuxModuleInfo
{
    public IntPtr BaseAddress { get; init; }
    public IntPtr EntryPointAddress { get; init; }
    public string FileName { get; init; }
    public int ModuleMemorySize { get; init; }
    public string ModuleName { get; init; }
    public bool IsPeModule { get; init; }
    public bool Is64Bit { get; init; }

    public override string ToString() => ModuleName ?? base.ToString();
}

public static class LinuxModuleEnumerator
{
    /// <summary>
    /// Enumerates modules for BOTH native Linux ELF processes and Proton/Wine (32-bit WoW64 &amp; 64-bit) PE processes.
    /// Guarantees that index 0 is the main game module (the Windows .exe for Proton/Wine, or the main ELF binary for native).
    /// </summary>
    public static LinuxModuleInfo[] EnumerateModules(int pid, LinuxProcessInfo procInfo = null)
    {
        procInfo ??= LinuxProcessDiscovery.InspectProcess(pid);
        var maps = LinuxProcessMemory.ReadMemoryMaps(pid);
        if (maps.Count == 0)
        {
            return [];
        }

        bool isWine = procInfo?.IsWineOrProton ?? false;
        string winePrefix = procInfo?.WinePrefix;

        return isWine
            ? EnumerateWineProtonModules(pid, maps, procInfo, winePrefix)
            : EnumerateNativeElfModules(pid, maps, procInfo);
    }

    public static bool IsProcess64Bit(int pid, LinuxProcessInfo procInfo = null)
    {
        procInfo ??= LinuxProcessDiscovery.InspectProcess(pid);
        if (procInfo != null && procInfo.IsWineOrProton)
        {
            var mods = EnumerateModules(pid, procInfo);
            if (mods.Length > 0 && mods[0].IsPeModule)
            {
                return mods[0].Is64Bit;
            }
        }

        // Check /proc/<pid>/exe ELF header
        try
        {
            string exePath = $"/proc/{pid}/exe";
            byte[] buf = new byte[64];
            using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int n = fs.Read(buf, 0, buf.Length);
            if (n >= 52 && PeElfParsers.TryParseElfHeader(buf.AsSpan(0, n), out var elf))
            {
                return elf.Is64Bit;
            }
        }
        catch { }

        return Environment.Is64BitOperatingSystem;
    }

    private static LinuxModuleInfo[] EnumerateNativeElfModules(int pid, List<LinuxMemoryRegion> maps, LinuxProcessInfo procInfo)
    {
        string mainExePath = procInfo?.LinuxExePath ?? TryReadExeLink(pid);

        // Group file-backed mappings by path
        var grouped = new Dictionary<string, (ulong MinAddr, ulong MaxAddr, ulong FirstOffset)>(StringComparer.Ordinal);
        foreach (var r in maps)
        {
            if (string.IsNullOrEmpty(r.PathName) || r.PathName.StartsWith('['))
                continue;

            if (grouped.TryGetValue(r.PathName, out var existing))
            {
                grouped[r.PathName] = (
                    Math.Min(existing.MinAddr, r.StartAddress),
                    Math.Max(existing.MaxAddr, r.EndAddress),
                    r.StartAddress < existing.MinAddr ? r.FileOffset : existing.FirstOffset);
            }
            else
            {
                grouped[r.PathName] = (r.StartAddress, r.EndAddress, r.FileOffset);
            }
        }

        var result = new List<LinuxModuleInfo>(grouped.Count);
        byte[] headerBuf = new byte[64];

        foreach (var kv in grouped)
        {
            string path = kv.Key;
            var (minAddr, maxAddr, _) = kv.Value;

            bool isMain = !string.IsNullOrEmpty(mainExePath) && string.Equals(path, mainExePath, StringComparison.Ordinal);
            bool looksLikeElf = isMain || path.EndsWith(".so", StringComparison.OrdinalIgnoreCase) || path.Contains(".so.", StringComparison.OrdinalIgnoreCase);

            bool parsedElf = false;
            ElfImageInfo elf = default;
            if (LinuxProcessMemory.ReadMemory(pid, minAddr, headerBuf, out int read) && read >= 52)
            {
                parsedElf = PeElfParsers.TryParseElfHeader(headerBuf.AsSpan(0, read), out elf);
            }

            if (!parsedElf && !looksLikeElf)
                continue;

            ulong span = maxAddr > minAddr ? maxAddr - minAddr : 0;
            int memSize = span > int.MaxValue ? int.MaxValue : (int)span;
            ulong entryAddr = parsedElf
                ? (elf.Type == 3 /* ET_DYN PIE */ ? minAddr + elf.EntryPoint : elf.EntryPoint)
                : minAddr;

            result.Add(new LinuxModuleInfo
            {
                BaseAddress = unchecked((IntPtr)minAddr),
                EntryPointAddress = unchecked((IntPtr)entryAddr),
                FileName = path,
                ModuleMemorySize = memSize,
                ModuleName = Path.GetFileName(path),
                IsPeModule = false,
                Is64Bit = parsedElf ? elf.Is64Bit : Environment.Is64BitOperatingSystem
            });
        }

        // Ensure main executable is index 0
        if (!string.IsNullOrEmpty(mainExePath))
        {
            int idx = result.FindIndex(m => string.Equals(m.FileName, mainExePath, StringComparison.Ordinal));
            if (idx > 0)
            {
                var main = result[idx];
                result.RemoveAt(idx);
                result.Insert(0, main);
            }
        }

        return [.. result];
    }

    private static LinuxModuleInfo[] EnumerateWineProtonModules(int pid, List<LinuxMemoryRegion> maps, LinuxProcessInfo procInfo, string winePrefix)
    {
        var seenBases = new HashSet<ulong>();
        var peModules = new List<LinuxModuleInfo>();
        byte[] headerBuf = new byte[4096];

        // Pass 1: File-backed .exe and .dll regions in /proc/<pid>/maps
        // Group by path first to find each file's lowest base address
        var byPath = new Dictionary<string, List<LinuxMemoryRegion>>(StringComparer.Ordinal);
        foreach (var r in maps)
        {
            if (string.IsNullOrEmpty(r.PathName) || r.PathName.StartsWith('['))
                continue;

            if (!byPath.TryGetValue(r.PathName, out var list))
            {
                list = [];
                byPath[r.PathName] = list;
            }
            list.Add(r);
        }

        foreach (var kv in byPath)
        {
            string path = kv.Key;
            var segs = kv.Value;
            string fileName = Path.GetFileName(path);
            bool isPeExtension = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                              || fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

            // Check first mapping of this file (offset == 0 if available, else lowest start)
            ulong candidateBase = segs[0].StartAddress;
            foreach (var s in segs)
            {
                if (s.FileOffset == 0) { candidateBase = s.StartAddress; break; }
            }

            if (!isPeExtension)
            {
                // Skip Linux .so / fonts / data files unless they actually contain a PE header
                if (!segs[0].Readable || path.Contains("/usr/lib") || path.Contains("/lib64/") || path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            if (TryReadPeModuleAt(pid, candidateBase, headerBuf, out PeImageInfo pe))
            {
                if (seenBases.Add(candidateBase))
                {
                    peModules.Add(new LinuxModuleInfo
                    {
                        BaseAddress = unchecked((IntPtr)candidateBase),
                        EntryPointAddress = unchecked((IntPtr)(candidateBase + pe.AddressOfEntryPoint)),
                        FileName = path,
                        ModuleMemorySize = (int)pe.SizeOfImage,
                        ModuleName = fileName,
                        IsPeModule = true,
                        Is64Bit = pe.Is64Bit
                    });
                }
            }
            else if (isPeExtension)
            {
                // File-backed PE whose first page might be protected or partially read: fall back to file header on disk
                if (TryReadPeHeaderFromDisk(path, out PeImageInfo diskPe))
                {
                    if (seenBases.Add(candidateBase))
                    {
                        peModules.Add(new LinuxModuleInfo
                        {
                            BaseAddress = unchecked((IntPtr)candidateBase),
                            EntryPointAddress = unchecked((IntPtr)(candidateBase + diskPe.AddressOfEntryPoint)),
                            FileName = path,
                            ModuleMemorySize = (int)diskPe.SizeOfImage,
                            ModuleName = fileName,
                            IsPeModule = true,
                            Is64Bit = diskPe.Is64Bit
                        });
                    }
                }
            }
        }

        // Pass 2: Anonymous / Wine-mapped PE images (modern Wine/Proton often maps PE images via anonymous mmap!)
        // Look for page-aligned readable regions (4KB+ with MZ header at offset 0) that aren't already inside a known PE image.
        var knownRanges = peModules.Select(m => ((ulong)m.BaseAddress, (ulong)m.BaseAddress + (ulong)m.ModuleMemorySize)).ToList();

        string mainExeFromCmdline = procInfo?.ExecutableName;
        string mainHostPathFromCmdline = ResolveWineHostPath(procInfo?.WindowsExePath, winePrefix);

        Span<byte> mz = stackalloc byte[2];
        foreach (var r in maps)
        {
            if (!r.Readable || r.Size < 0x1000) continue;
            if (!string.IsNullOrEmpty(r.PathName)) continue; // already checked file-backed
            if (seenBases.Contains(r.StartAddress)) continue;

            // Skip if inside an already-discovered PE module
            bool insideExisting = false;
            foreach (var (s, e) in knownRanges)
            {
                if (r.StartAddress >= s && r.StartAddress < e) { insideExisting = true; break; }
            }
            if (insideExisting) continue;

            // Fast 2-byte MZ check before reading 4KB
            if (!LinuxProcessMemory.ReadMemory(pid, r.StartAddress, mz, out int n) || n < 2 || mz[0] != (byte)'M' || mz[1] != (byte)'Z')
                continue;

            if (!TryReadPeModuleAt(pid, r.StartAddress, headerBuf, out PeImageInfo pe))
                continue;

            if (!seenBases.Add(r.StartAddress))
                continue;

            string modName = PeElfParsers.TryReadPeExportModuleName(pid, r.StartAddress, pe);
            string modPath = modName ?? string.Empty;

            // If no export name and this looks like the main EXE (typical base 0x00400000 for 32-bit or 0x140000000 for 64-bit, or matches disk SizeOfImage)
            if (string.IsNullOrEmpty(modName) && !string.IsNullOrEmpty(mainExeFromCmdline))
            {
                bool matchesMainDisk = !string.IsNullOrEmpty(mainHostPathFromCmdline)
                    && TryReadPeHeaderFromDisk(mainHostPathFromCmdline, out PeImageInfo mainDiskPe)
                    && mainDiskPe.SizeOfImage == pe.SizeOfImage
                    && mainDiskPe.AddressOfEntryPoint == pe.AddressOfEntryPoint;

                if (matchesMainDisk || r.StartAddress == 0x00400000UL || r.StartAddress == 0x140000000UL)
                {
                    modName = mainExeFromCmdline;
                    modPath = mainHostPathFromCmdline ?? mainExeFromCmdline;
                }
            }

            if (string.IsNullOrEmpty(modName))
            {
                modName = $"module_0x{r.StartAddress:x}.dll";
            }

            peModules.Add(new LinuxModuleInfo
            {
                BaseAddress = unchecked((IntPtr)r.StartAddress),
                EntryPointAddress = unchecked((IntPtr)(r.StartAddress + pe.AddressOfEntryPoint)),
                FileName = modPath,
                ModuleMemorySize = (int)pe.SizeOfImage,
                ModuleName = modName,
                IsPeModule = true,
                Is64Bit = pe.Is64Bit
            });

            knownRanges.Add((r.StartAddress, r.StartAddress + pe.SizeOfImage));
        }

        // Order main game .exe at index 0!
        if (peModules.Count > 1)
        {
            int mainIdx = -1;
            if (!string.IsNullOrEmpty(mainExeFromCmdline))
            {
                mainIdx = peModules.FindIndex(m =>
                    string.Equals(m.ModuleName, mainExeFromCmdline, StringComparison.OrdinalIgnoreCase));
            }
            if (mainIdx < 0)
            {
                mainIdx = peModules.FindIndex(m =>
                    m.ModuleName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && !LinuxProcessDiscovery.IsWineHelperExecutable(m.ModuleName));
            }
            if (mainIdx > 0)
            {
                var main = peModules[mainIdx];
                peModules.RemoveAt(mainIdx);
                peModules.Insert(0, main);
            }
        }

        // If no PE modules found at all (e.g. before Wine finished loading), fall back to ELF modules
        if (peModules.Count == 0)
        {
            return EnumerateNativeElfModules(pid, maps, procInfo);
        }

        return [.. peModules];
    }

    private static bool TryReadPeModuleAt(int pid, ulong baseAddress, byte[] headerBuf, out PeImageInfo pe)
    {
        pe = default;
        if (!LinuxProcessMemory.ReadMemory(pid, baseAddress, headerBuf, out int read) || read < 0x100)
        {
            // Try smaller read (some headers are only 1 page or 512 bytes)
            Span<byte> small = stackalloc byte[512];
            if (!LinuxProcessMemory.ReadMemory(pid, baseAddress, small, out read) || read < 0x100)
                return false;
            return PeElfParsers.TryParsePeHeader(small[..read], out pe);
        }

        return PeElfParsers.TryParsePeHeader(headerBuf.AsSpan(0, read), out pe);
    }

    public static bool TryReadPeHeaderFromDisk(string filePath, out PeImageInfo pe)
    {
        pe = default;
        try
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;
            byte[] buf = new byte[4096];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int read = fs.Read(buf, 0, buf.Length);
            return read >= 0x100 && PeElfParsers.TryParsePeHeader(buf.AsSpan(0, read), out pe);
        }
        catch
        {
            return false;
        }
    }

    public static string ResolveWineHostPath(string windowsOrLinuxPath, string winePrefix)
    {
        if (string.IsNullOrWhiteSpace(windowsOrLinuxPath)) return null;
        if (windowsOrLinuxPath.StartsWith('/') && File.Exists(windowsOrLinuxPath))
            return windowsOrLinuxPath;

        // Z:\home\user\... -> /home/user/...
        if (windowsOrLinuxPath.Length >= 3 && windowsOrLinuxPath[1] == ':' && (windowsOrLinuxPath[2] == '\\' || windowsOrLinuxPath[2] == '/'))
        {
            char drive = char.ToLowerInvariant(windowsOrLinuxPath[0]);
            string rest = windowsOrLinuxPath[3..].Replace('\\', '/');
            if (drive == 'z')
            {
                string linuxPath = "/" + rest;
                if (File.Exists(linuxPath)) return linuxPath;
            }
            if (!string.IsNullOrEmpty(winePrefix))
            {
                string drivePath = Path.Combine(winePrefix, "dosdevices", $"{drive}:", rest);
                if (File.Exists(drivePath)) return Path.GetFullPath(drivePath);
                if (drive == 'c')
                {
                    string cPath = Path.Combine(winePrefix, "drive_c", rest);
                    if (File.Exists(cPath)) return Path.GetFullPath(cPath);
                }
            }
        }

        return null;
    }

    private static string TryReadExeLink(int pid)
    {
        try
        {
            var target = File.ResolveLinkTarget($"/proc/{pid}/exe", returnFinalTarget: true);
            return target?.FullName;
        }
        catch
        {
            return null;
        }
    }
}
