using LiveSplit.Linux.Native.Process;
using LiveSplit.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LiveSplit.BunnySplit.Linux;

public sealed class GoldSrcPointers
{
    public bool IsElf { get; init; }
    public ulong ModuleBase { get; init; }
    public string ModuleName { get; init; }

    public ulong SvAddr { get; set; }
    public ulong ClsAddr { get; set; }
    public int SvTimeOffset { get; set; } = 0x10;
    public int SvMapNameOffset { get; set; } = 0x30;

    public bool IsUsable => SvAddr != 0;
}

public readonly record struct GoldSrcSnapshot(
    bool ServerActive,
    bool ServerPaused,
    int ClientState,
    double ServerTime,
    string MapName);

/// <summary>
/// Dynamic GoldSrc engine scanner for Half-Life 1 (WON &amp; SteamPipe, Opposing Force, Blue Shift).
/// Supports BOTH native Linux hl_linux (ELF hw.so .dynsym symbols "sv" &amp; "cls")
/// and Windows/Proton hl.exe (mapped hw.dll PE OR Valve-blob unpacked executable regions in RAM).
/// </summary>
public static class GoldSrcScanner
{
    private static readonly HashSet<string> SupportedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "hl", "hl_linux", "hl_osx", "cstrike", "bshift", "opfor", "svencoop"
    };

    public static bool IsSupportedProcess(LinuxProcessInfo info)
    {
        if (info == null) return false;
        if (SupportedProcesses.Contains(info.NormalizedName)) return true;
        if (SupportedProcesses.Contains(info.ExecutableName)) return true;
        return false;
    }

    public static LinuxProcessInfo FindRunningGoldSrcGame()
    {
        foreach (var proc in LinuxProcessDiscovery.ListAllProcesses())
        {
            if (IsSupportedProcess(proc))
                return proc;
        }
        return null;
    }

    public static bool TryAttach(LinuxProcessInfo proc, out GoldSrcPointers pointers, out string error)
    {
        pointers = null;
        error = null;

        if (proc == null)
        {
            error = "Waiting for Half-Life 1 (hl.exe / hl_linux) or Bunnymod XT...";
            return false;
        }

        if (!LinuxProcessMemory.HasMemoryReadPermission())
        {
            error = $"Memory read blocked (ptrace_scope={LinuxProcessMemory.GetPtraceScope()}). Run: {LinuxProcessMemory.GetPtraceFixCommand()}";
            return false;
        }

        var mods = LinuxModuleEnumerator.EnumerateModules(proc.Pid, proc);

        // 1. Native Linux ELF hw.so: resolve exported "sv" and "cls" symbols directly from ELF .dynsym!
        LinuxModuleInfo hwSo = mods.FirstOrDefault(m =>
            string.Equals(m.ModuleName, "hw.so", StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.ModuleName, "sw.so", StringComparison.OrdinalIgnoreCase));

        if (hwSo != null && !string.IsNullOrEmpty(hwSo.FileName) && File.Exists(hwSo.FileName))
        {
            ulong baseAddr = unchecked((ulong)hwSo.BaseAddress.ToInt64());
            if (TryResolveElfDynamicSymbols(File.ReadAllBytes(hwSo.FileName), baseAddr, out ulong svAddr, out ulong clsAddr))
            {
                pointers = new GoldSrcPointers
                {
                    IsElf = true,
                    ModuleBase = baseAddr,
                    ModuleName = hwSo.ModuleName,
                    SvAddr = svAddr,
                    ClsAddr = clsAddr,
                    SvTimeOffset = 0x0C,   // GCC 32-bit x86 double alignment = 4
                    SvMapNameOffset = 0x28 // sv.name[64] on Linux GCC
                };
                Log.Info($"[BunnySplit.Linux] Attached to {proc.DisplayName} (PID {proc.Pid}, {hwSo.ModuleName} @ 0x{baseAddr:X}): sv=0x{svAddr:X} cls=0x{clsAddr:X}");
                return true;
            }
        }

        // 2. Windows / Proton mapped hw.dll / sw.dll PE module
        LinuxModuleInfo hwDll = mods.FirstOrDefault(m =>
            string.Equals(m.ModuleName, "hw.dll", StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.ModuleName, "sw.dll", StringComparison.OrdinalIgnoreCase));

        if (hwDll != null)
        {
            ulong baseAddr = unchecked((ulong)hwDll.BaseAddress.ToInt64());
            int scanSize = Math.Clamp(hwDll.ModuleMemorySize, 0x1000, 16 * 1024 * 1024);
            byte[] img = ReadRegionChunked(proc.Pid, baseAddr, scanSize, out bool permDenied);
            if (permDenied)
            {
                error = LinuxProcessMemory.LastPermissionErrorMessage;
                return false;
            }

            if (img != null)
            {
                var p = ScanWindowsGoldSrcImage(img, baseAddr, hwDll.ModuleName);
                if (p.IsUsable)
                {
                    pointers = p;
                    Log.Info($"[BunnySplit.Linux] Attached to {proc.DisplayName} (PID {proc.Pid}, {hwDll.ModuleName} @ 0x{baseAddr:X}): sv=0x{p.SvAddr:X} cls=0x{p.ClsAddr:X}");
                    return true;
                }
            }
        }

        // 3. Classic Half-Life WON (hl1-won) Valve-blob unpacked hw.dll in executable anonymous memory (typically 0x01D00000..0x10000000)
        var maps = LinuxProcessMemory.ReadMemoryMaps(proc.Pid);
        foreach (var r in maps)
        {
            if (!r.Readable || !r.Executable) continue;
            if (r.StartAddress < 0x01000000UL || r.StartAddress > 0x70000000UL) continue;
            if (r.Size < 0x80000UL || r.Size > 16UL * 1024 * 1024) continue;

            byte[] buf = ReadRegionChunked(proc.Pid, r.StartAddress, (int)r.Size, out bool permDenied);
            if (permDenied)
            {
                error = LinuxProcessMemory.LastPermissionErrorMessage;
                return false;
            }
            if (buf == null) continue;

            var p = ScanWindowsGoldSrcImage(buf, r.StartAddress, "hw.dll (blob)");
            if (p.IsUsable)
            {
                pointers = p;
                Log.Info($"[BunnySplit.Linux] Attached to WON GoldSrc {proc.DisplayName} (PID {proc.Pid}, blob @ 0x{r.StartAddress:X}): sv=0x{p.SvAddr:X} cls=0x{p.ClsAddr:X}");
                return true;
            }
        }

        error = $"Process '{proc.ExecutableName}' (PID {proc.Pid}) found, waiting for GoldSrc hw.dll/hw.so to initialize...";
        return false;
    }

    /// <summary>
    /// Scans a Windows/Proton GoldSrc hw.dll (SteamPipe or WON Valve-blob) image using BunnymodXT's proven Host_ValidSave
    /// and Host_Changelevel2_f signatures. Pure function for unit testing.
    /// </summary>
    public static GoldSrcPointers ScanWindowsGoldSrcImage(byte[] img, ulong imageBase, string moduleName = "hw.dll")
    {
        var p = new GoldSrcPointers
        {
            IsElf = false,
            ModuleBase = imageBase,
            ModuleName = moduleName,
            SvTimeOffset = 0x10,    // MSVC 32-bit double alignment = 8
            SvMapNameOffset = 0x30  // sv.name[64] on Windows MSVC
        };

        // Pattern 1: Host_ValidSave (HL-SteamPipe & HL-WON)
        // A1 ?? ?? ?? ?? B9 01 00 00 00 3B C1 0F 85 ?? 00 00 00 A1 <sv:4> 85 C0 75 10 68 ?? ?? ?? ?? E8 ?? ?? ?? ?? 83 C4 04 33 C0 C3 39 0D
        for (int i = 0; i < img.Length - 80; i++)
        {
            if (img[i] == 0xA1
                && img[i + 5] == 0xB9 && img[i + 6] == 0x01 && img[i + 7] == 0x00 && img[i + 8] == 0x00 && img[i + 9] == 0x00
                && img[i + 10] == 0x3B && img[i + 11] == 0xC1
                && img[i + 12] == 0x0F && img[i + 13] == 0x85
                && img[i + 18] == 0xA1
                && img[i + 23] == 0x85 && img[i + 24] == 0xC0
                && img[i + 25] == 0x75 && img[i + 26] == 0x10
                && img[i + 27] == 0x68
                && img[i + 32] == 0xE8)
            {
                uint svAddr = BitConverter.ToUInt32(img, i + 19);
                uint clsAddr = BitConverter.ToUInt32(img, i + 69);
                if (svAddr > 0x00400000)
                {
                    p.SvAddr = svAddr;
                    if (clsAddr > 0x00400000) p.ClsAddr = clsAddr;
                    return p;
                }
            }
        }

        // Pattern 2: Host_Changelevel2_f (HL-WON & HL-SteamPipe)
        // 55 8B EC 81 EC C4 00 00 00 53 56 33 DB 57 89 5D FC C7 05 <cls_signon:4> 04 00 00 00 E8 ?? ?? ?? ?? 83 F8 02 7D 14 68 ?? ?? ?? ?? E8 ?? ?? ?? ?? 83 C4 04 5F 5E 5B 8B E5 5D C3 39 1D <sv.active:4>
        for (int i = 0; i < img.Length - 64; i++)
        {
            if (img[i] == 0x55 && img[i + 1] == 0x8B && img[i + 2] == 0xEC
                && img[i + 3] == 0x81 && img[i + 4] == 0xEC && img[i + 5] == 0xC4 && img[i + 6] == 0x00
                && img[i + 16] == 0xC7 && img[i + 17] == 0x05
                && img[i + 22] == 0x04 && img[i + 23] == 0x00 && img[i + 24] == 0x00 && img[i + 25] == 0x00
                && img[i + 56] == 0x39 && img[i + 57] == 0x1D)
            {
                uint svAddr = BitConverter.ToUInt32(img, i + 58);
                if (svAddr > 0x00400000)
                {
                    p.SvAddr = svAddr;
                    return p;
                }
            }
        }

        return p;
    }

    /// <summary>
    /// Parses a 32-bit ELF shared object (.dynsym + .dynstr) to locate exported "sv" and "cls" globals in Linux hw.so.
    /// </summary>
    public static bool TryResolveElfDynamicSymbols(byte[] elf, ulong moduleBase, out ulong svAddr, out ulong clsAddr)
    {
        svAddr = 0;
        clsAddr = 0;

        if (elf == null || elf.Length < 52) return false;
        if (elf[0] != 0x7F || elf[1] != (byte)'E' || elf[2] != (byte)'L' || elf[3] != (byte)'F') return false;
        if (elf[4] != 1) return false; // ELFCLASS32

        uint shoff = BitConverter.ToUInt32(elf, 32);
        ushort shentsize = BitConverter.ToUInt16(elf, 46);
        ushort shnum = BitConverter.ToUInt16(elf, 48);
        if (shoff == 0 || shentsize < 40 || shnum == 0 || shoff + (ulong)shnum * shentsize > (ulong)elf.Length)
            return false;

        // Find SHT_DYNSYM (11) or SHT_SYMTAB (2)
        for (int i = 0; i < shnum; i++)
        {
            int sh = (int)shoff + i * shentsize;
            uint shType = BitConverter.ToUInt32(elf, sh + 4);
            if (shType != 11 && shType != 2) continue;

            uint symOff = BitConverter.ToUInt32(elf, sh + 16);
            uint symSize = BitConverter.ToUInt32(elf, sh + 20);
            uint strSecIdx = BitConverter.ToUInt32(elf, sh + 24);
            uint symEntSize = BitConverter.ToUInt32(elf, sh + 36);
            if (symEntSize < 16 || strSecIdx >= shnum) continue;

            int strSh = (int)shoff + (int)strSecIdx * shentsize;
            uint strOff = BitConverter.ToUInt32(elf, strSh + 16);
            uint strSize = BitConverter.ToUInt32(elf, strSh + 20);
            if ((ulong)symOff + symSize > (ulong)elf.Length || (ulong)strOff + strSize > (ulong)elf.Length)
                continue;

            int count = (int)(symSize / symEntSize);
            for (int s = 0; s < count; s++)
            {
                int entry = (int)symOff + s * (int)symEntSize;
                uint nameIdx = BitConverter.ToUInt32(elf, entry);
                uint stValue = BitConverter.ToUInt32(elf, entry + 4);
                if (stValue == 0 || nameIdx >= strSize) continue;

                string symName = ReadCString(elf, (int)(strOff + nameIdx), (int)(strSize - nameIdx));
                if (symName == "sv") svAddr = moduleBase + stValue;
                else if (symName == "cls") clsAddr = moduleBase + stValue;

                if (svAddr != 0 && clsAddr != 0)
                    return true;
            }
        }

        return svAddr != 0;
    }

    public static bool TryReadSnapshot(int pid, GoldSrcPointers p, out GoldSrcSnapshot snapshot)
    {
        snapshot = default;
        if (p == null || !p.IsUsable) return false;

        byte[] svBuf = new byte[0x80];
        if (!LinuxProcessMemory.ReadMemory(pid, p.SvAddr, svBuf, out int n) || n < 0x70)
            return false;

        int active = BitConverter.ToInt32(svBuf, 0);
        int paused = BitConverter.ToInt32(svBuf, 4);
        double svTime = BitConverter.ToDouble(svBuf, p.SvTimeOffset);
        string mapName = ReadCString(svBuf, p.SvMapNameOffset, Math.Min(64, svBuf.Length - p.SvMapNameOffset)).Trim().ToLowerInvariant();

        int clsState = 5; // ca_active default if cls wasn't found
        if (p.ClsAddr != 0)
        {
            Span<byte> clsBuf = stackalloc byte[4];
            if (LinuxProcessMemory.ReadMemory(pid, p.ClsAddr, clsBuf, out int cn) && cn == 4)
            {
                clsState = BitConverter.ToInt32(clsBuf);
            }
        }

        snapshot = new GoldSrcSnapshot(active != 0, paused != 0, clsState, double.IsFinite(svTime) ? svTime : 0.0, mapName);
        return true;
    }

    private static byte[] ReadRegionChunked(int pid, ulong baseAddr, int len, out bool permDenied)
    {
        permDenied = false;
        byte[] buf = new byte[len];
        const int Chunk = 65536;
        bool readAny = false;
        for (int off = 0; off < len; off += Chunk)
        {
            int count = Math.Min(Chunk, len - off);
            if (LinuxProcessMemory.ReadMemory(pid, baseAddr + (ulong)off, buf.AsSpan(off, count), out int n) && n > 0)
            {
                readAny = true;
            }
            else if (LinuxProcessMemory.HasPtracePermissionError)
            {
                permDenied = true;
                return null;
            }
        }
        return readAny ? buf : null;
    }

    private static string ReadCString(byte[] data, int offset, int maxLen)
    {
        if (offset < 0 || offset >= data.Length || maxLen <= 0) return string.Empty;
        int limit = Math.Min(maxLen, data.Length - offset);
        int end = Array.IndexOf(data, (byte)0, offset, limit);
        int len = end >= 0 ? end - offset : limit;
        return Encoding.ASCII.GetString(data, offset, len);
    }
}
