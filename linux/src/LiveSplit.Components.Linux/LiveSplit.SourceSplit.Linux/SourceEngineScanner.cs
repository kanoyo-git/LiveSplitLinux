using LiveSplit.Linux.Native.Process;
using LiveSplit.Options;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LiveSplit.SourceSplit.Linux;

public enum SourceSignOnState
{
    None = 0,
    Challenge = 1,
    Connected = 2,
    New = 3,
    PreSpawn = 4,
    Spawn = 5,
    Full = 6,
    ChangeLevel = 7
}

public enum SourceHostState
{
    NewGame = 0,
    LoadGame = 1,
    ChangeLevelSP = 2,
    ChangeLevelMP = 3,
    Run = 4,
    GameShutdown = 5,
    Shutdown = 6,
    Restart = 7
}

public enum SourceServerState
{
    Dead = 0,
    Loading = 1,
    Active = 2,
    Paused = 3
}

public sealed class SourceEnginePointers
{
    public bool IsElf { get; init; }
    public ulong EngineBase { get; init; }
    public int EngineSize { get; init; }
    public string EngineModuleName { get; init; }

    public ulong GameDirAddr { get; set; }
    public ulong SignOnStateAddr { get; set; }
    public ulong ClientLevelNameAddr { get; set; }
    public ulong CurMapAddr { get; set; }
    public ulong ServerStateAddr { get; set; }
    public ulong ServerTickCountAddr { get; set; }
    public ulong HostTickCountAddr { get; set; }
    public ulong HostStateAddr { get; set; }
    public ulong HostStateLevelNameAddr { get; set; }
    public ulong HostStateSaveNameAddr { get; set; }
    public ulong CurTimeAddr { get; set; }
    public ulong GlobalTickCountAddr { get; set; }
    public ulong IntervalPerTickAddr { get; set; }
    public ulong HostIntervalPerTickAddr { get; set; }
    public ulong PlayerPosAddr { get; set; }

    // Client module (client.so / client.dll) local-player state for end-of-game auto-stop (e.g. HL2 d3_breen_01)
    public string ClientModuleName { get; set; }
    public ulong ClientBase { get; set; }
    public ulong ClientLocalPlayerPtrAddr { get; set; }
    public int ActiveWeaponOffset { get; set; } = -1;
    public int HealthOffset { get; set; } = -1;
    public int LifeStateOffset { get; set; } = -1;
    public int VehicleOffset { get; set; } = -1;
    public int FlagsOffset { get; set; } = -1;
    public int ObserverModeOffset { get; set; } = -1;

    // Server module (server.so / server.dll) CEventQueue state for exact Windows SourceSplit parity
    // (e.g. HL2 d3_breen_01 reactor explosion: sprite_end_final_explosion_1 / ShowSprite)
    public string ServerModuleName { get; set; }
    public ulong ServerBase { get; set; }
    public ulong EventQueueHeadPtrAddr { get; set; } // &g_EventQueue.m_Events.m_pNext

    public bool IsUsable => SignOnStateAddr != 0 && (CurMapAddr != 0 || ClientLevelNameAddr != 0);
    public bool HasClientPlayerState => ClientLocalPlayerPtrAddr != 0 && ActiveWeaponOffset >= 0;
    public bool HasEventQueue => EventQueueHeadPtrAddr != 0;
}

public readonly record struct SourceGameSnapshot(
    string MapName,
    string GameDir,
    SourceSignOnState SignOnState,
    SourceServerState ServerState,
    SourceHostState HostState,
    int TickCount,
    float CurTime,
    float IntervalPerTick,
    float PosX,
    float PosY,
    float PosZ,
    bool HasPlayerPos,
    string HostStateLevelName = "",
    string HostStateSaveName = "",
    int HostTickCount = 0,
    bool HasHostTickCount = false,
    bool HasPlayerState = false,
    bool HasActiveWeapon = false,
    int PlayerHealth = 0,
    byte PlayerLifeState = 0,
    bool InVehicle = false,
    int ObserverMode = 0,
    bool HasEventQueue = false,
    float Hl2EndOutputFireTime = 0f);

/// <summary>
/// Dynamic signature scanner and memory reader for Source Engine games running either natively on Linux (engine.so ELF)
/// or via Proton/Wine (engine.dll PE). Finds engine state variables via invariant string xrefs and opcode patterns
/// with zero hardcoded offsets.
/// </summary>
public static class SourceEngineScanner
{
    private static readonly HashSet<string> SupportedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "hl2", "hl2_linux", "hl2_osx",
        "portal", "portal_linux", "portal2", "portal2_linux",
        "bms", "bms_linux",
        "dearesther", "mm", "eye", "infra", "stanley", "hdtf",
        "beginnersguide", "synergy", "sinepisodes", "ep2", "episodic"
    };

    public static bool IsSupportedProcess(LinuxProcessInfo info)
    {
        if (info == null) return false;
        if (SupportedProcessNames.Contains(info.NormalizedName)) return true;
        if (SupportedProcessNames.Contains(info.ExecutableName)) return true;

        string stripped = StripLinuxSuffix(info.NormalizedName);
        if (SupportedProcessNames.Contains(stripped)) return true;

        return false;
    }

    private static string StripLinuxSuffix(string name)
    {
        if (string.IsNullOrEmpty(name)) return string.Empty;
        foreach (string suffix in new[] { "_linux64", "_linux32", "_linux", ".linux", ".x86_64", ".x86" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^suffix.Length];
        }
        return name;
    }

    public static LinuxProcessInfo FindRunningSourceGame()
    {
        foreach (var proc in LinuxProcessDiscovery.ListAllProcesses())
        {
            if (IsSupportedProcess(proc))
            {
                return proc;
            }
        }
        return null;
    }

    public static bool TryAttach(LinuxProcessInfo proc, out SourceEnginePointers pointers, out string error)
    {
        pointers = null;
        error = null;

        if (proc == null)
        {
            error = "No Source Engine process running.";
            return false;
        }

        var mods = LinuxModuleEnumerator.EnumerateModules(proc.Pid, proc);
        LinuxModuleInfo engineMod = mods.FirstOrDefault(m =>
            string.Equals(m.ModuleName, "engine.so", StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.ModuleName, "engine.dll", StringComparison.OrdinalIgnoreCase));

        if (engineMod == null)
        {
            if (!LinuxProcessMemory.HasMemoryReadPermission())
            {
                error = $"Memory read blocked (ptrace_scope={LinuxProcessMemory.GetPtraceScope()}). Run: {LinuxProcessMemory.GetPtraceFixCommand()}";
                return false;
            }
            error = $"Process '{proc.ExecutableName}' (PID {proc.Pid}) found, waiting for engine.so / engine.dll to load...";
            return false;
        }

        ulong engineBase = unchecked((ulong)engineMod.BaseAddress.ToInt64());
        int scanLen = Math.Clamp(engineMod.ModuleMemorySize, 0x1000, 32 * 1024 * 1024);

        byte[] image = ReadModuleImageChunked(proc.Pid, engineBase, scanLen, out bool readAny, out bool permDenied);
        if (permDenied)
        {
            error = LinuxProcessMemory.LastPermissionErrorMessage ?? $"Memory read blocked (ptrace_scope={LinuxProcessMemory.GetPtraceScope()}). Run: {LinuxProcessMemory.GetPtraceFixCommand()}";
            return false;
        }

        if (!readAny || image == null)
        {
            error = $"Failed to read {engineMod.ModuleName} memory from PID {proc.Pid}.";
            return false;
        }

        bool isElf = !engineMod.IsPeModule && engineMod.ModuleName.EndsWith(".so", StringComparison.OrdinalIgnoreCase);
        pointers = ScanEngineImage(image, engineBase, isElf, engineMod.ModuleName);
        if (!pointers.IsUsable)
        {
            error = $"Scanned {engineMod.ModuleName} ({scanLen / 1024} KB), but could not locate Source Engine state signatures.";
            return false;
        }

        TryRefreshClientPointers(proc.Pid, proc, pointers, mods);
        TryRefreshServerPointers(proc.Pid, proc, pointers, mods);

        Log.Info(
            $"[SourceSplit.Linux] Attached to {proc.DisplayName} (PID {proc.Pid}, {engineMod.ModuleName} @ 0x{engineBase:X}): " +
            $"SignOn=0x{pointers.SignOnStateAddr:X} Map=0x{pointers.CurMapAddr:X} ServerState=0x{pointers.ServerStateAddr:X} " +
            $"HostState=0x{pointers.HostStateAddr:X} Tick=0x{pointers.ServerTickCountAddr:X} HostTick=0x{pointers.HostTickCountAddr:X} " +
            $"CurTime=0x{pointers.CurTimeAddr:X} Pos=0x{pointers.PlayerPosAddr:X} " +
            $"ClientPlayerPtr=0x{pointers.ClientLocalPlayerPtrAddr:X} ActiveWepOff=0x{pointers.ActiveWeaponOffset:X} " +
            $"EventQueueHead=0x{pointers.EventQueueHeadPtrAddr:X}");
        return true;
    }

    public static bool TryRefreshClientPointers(
        int pid,
        LinuxProcessInfo proc,
        SourceEnginePointers pointers,
        LinuxModuleInfo[] preEnumeratedModules = null)
    {
        if (pointers == null || pointers.HasClientPlayerState)
            return pointers?.HasClientPlayerState ?? false;

        var mods = preEnumeratedModules ?? LinuxModuleEnumerator.EnumerateModules(pid, proc);
        LinuxModuleInfo clientMod = mods.FirstOrDefault(m =>
            string.Equals(m.ModuleName, "client.so", StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.ModuleName, "client.dll", StringComparison.OrdinalIgnoreCase));

        if (clientMod == null)
            return false;

        ulong clientBase = unchecked((ulong)clientMod.BaseAddress.ToInt64());
        bool isClientElf = !clientMod.IsPeModule && clientMod.ModuleName.EndsWith(".so", StringComparison.OrdinalIgnoreCase);
        int scanLen = GetModuleScanLengthWithBss(pid, clientBase, clientMod.ModuleMemorySize, isClientElf);

        byte[] clientImage = ReadModuleImageChunked(pid, clientBase, scanLen, out bool readAny, out _);
        if (!readAny || clientImage == null)
            return false;

        bool ExternalReader(ulong addr, byte[] buf)
            => LinuxProcessMemory.ReadMemory(pid, addr, buf, out int n) && n == buf.Length;

        if (ScanClientImage(clientImage, clientBase, isClientElf, pointers, clientMod.ModuleName, ExternalReader))
        {
            Log.Info(
                $"[SourceSplit.Linux] Resolved {clientMod.ModuleName} @ 0x{clientBase:X} (scan {scanLen / 1024} KB): " +
                $"LocalPlayerPtr=0x{pointers.ClientLocalPlayerPtrAddr:X} m_hActiveWeapon=0x{pointers.ActiveWeaponOffset:X} " +
                $"m_iHealth=0x{pointers.HealthOffset:X} m_lifeState=0x{pointers.LifeStateOffset:X} " +
                $"m_hVehicle=0x{pointers.VehicleOffset:X} m_iObserverMode=0x{pointers.ObserverModeOffset:X}");
            return true;
        }

        return false;
    }

    public static bool TryRefreshServerPointers(
        int pid,
        LinuxProcessInfo proc,
        SourceEnginePointers pointers,
        LinuxModuleInfo[] preEnumeratedModules = null)
    {
        if (pointers == null || pointers.HasEventQueue)
            return pointers?.HasEventQueue ?? false;

        var mods = preEnumeratedModules ?? LinuxModuleEnumerator.EnumerateModules(pid, proc);
        LinuxModuleInfo serverMod = mods.FirstOrDefault(m =>
            string.Equals(m.ModuleName, "server.so", StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.ModuleName, "server.dll", StringComparison.OrdinalIgnoreCase));

        if (serverMod == null)
            return false;

        ulong serverBase = unchecked((ulong)serverMod.BaseAddress.ToInt64());
        bool isServerElf = !serverMod.IsPeModule && serverMod.ModuleName.EndsWith(".so", StringComparison.OrdinalIgnoreCase);
        int scanLen = GetModuleScanLengthWithBss(pid, serverBase, serverMod.ModuleMemorySize, isServerElf);

        byte[] serverImage = ReadModuleImageChunked(pid, serverBase, scanLen, out bool readAny, out _);
        if (!readAny || serverImage == null)
            return false;

        if (ScanServerImage(serverImage, serverBase, isServerElf, pointers, serverMod.ModuleName))
        {
            Log.Info(
                $"[SourceSplit.Linux] Resolved {serverMod.ModuleName} @ 0x{serverBase:X} (scan {scanLen / 1024} KB): " +
                $"EventQueueHead=0x{pointers.EventQueueHeadPtrAddr:X}");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Scans a server.so (Linux ELF) or server.dll (Windows PE) image to dynamically locate
    /// g_EventQueue.m_Events.m_pNext (offset +0x30 of CEventQueue) via CEventQueue::Dump / CC_DumpEventQueue
    /// with zero hardcoded offsets — exact parity with Windows SourceSplit's GameEngine.GetOutputFireTime().
    /// </summary>
    public static bool ScanServerImage(
        byte[] image,
        ulong imageBase,
        bool isElf,
        SourceEnginePointers pointers,
        string moduleName = null)
    {
        if (image == null || image.Length < 64 || pointers == null)
            return false;

        const ulong EventQueueNextOffset = 0x30UL;
        ulong eventQueueAddr = isElf
            ? FindLinuxElfEventQueue(image, imageBase)
            : FindWindowsPeEventQueue(image, imageBase);

        if (eventQueueAddr == 0)
            return false;

        pointers.ServerModuleName = moduleName ?? (isElf ? "server.so" : "server.dll");
        pointers.ServerBase = imageBase;
        pointers.EventQueueHeadPtrAddr = eventQueueAddr + EventQueueNextOffset;
        return true;
    }

    private static ulong FindLinuxElfEventQueue(byte[] img, ulong baseAddr)
    {
        // Locate CEventQueue::Dump() via invariant format string "Dumping event queue. Current time is: %.2f\n"
        var strVas = FindExactStringVas(img, baseAddr, "Dumping event queue. Current time is: %.2f\n");
        if (strVas.Count == 0)
            strVas = FindExactStringVas(img, baseAddr, "Dumping event queue. Current time is: %.2f");

        foreach (uint dumpStrVa in strVas)
        {
            // Find GCC 32-bit PIC thunk setup + LEA referencing dumpStrVa inside CEventQueue::Dump()
            int limit = img.Length - 16;
            for (int i = 0; i < limit; i++)
            {
                if (!TryDecodePicGotSetup(img, baseAddr, i, out int gotReg, out uint gotAddr, out int afterGot))
                    continue;

                int leaEnd = Math.Min(img.Length - 6, afterGot + 0x50);
                bool refsDumpStr = false;
                for (int j = afterGot; j < leaEnd; j++)
                {
                    if (img[j] == 0x8D && (img[j + 1] & 0xC0) == 0x80 && (img[j + 1] & 7) == gotReg)
                    {
                        uint target = unchecked(gotAddr + ReadU32(img, j + 2));
                        if (target == dumpStrVa)
                        {
                            refsDumpStr = true;
                            break;
                        }
                    }
                }
                if (!refsDumpStr) continue;

                // Walk back <= 0x30 bytes to CEventQueue::Dump() prologue (push ebp; ...; mov esp, ebp)
                int dumpFnOff = FindFunctionPrologueBack(img, i, 0x30);
                if (dumpFnOff < 0) continue;

                // Find CC_DumpEventQueue caller(s): E8 <rel32> calling dumpFnOff
                for (int c = 8; c < img.Length - 5; c++)
                {
                    if (img[c] != 0xE8) continue;
                    int rel = BitConverter.ToInt32(img, c + 1);
                    if (c + 5 + rel != dumpFnOff) continue;

                    // Inside CC_DumpEventQueue, find PIC GOT setup and LEA loading &g_EventQueue right before call
                    int backStart = Math.Max(0, c - 0x48);
                    for (int g = backStart; g < c - 6; g++)
                    {
                        if (!TryDecodePicGotSetup(img, baseAddr, g, out int cGotReg, out uint cGotAddr, out int cAfterGot))
                            continue;

                        uint lastGlobal = 0;
                        for (int k = cAfterGot; k <= c - 6; k++)
                        {
                            if (img[k] == 0x8D && (img[k + 1] & 0xC0) == 0x80 && (img[k + 1] & 7) == cGotReg)
                            {
                                uint cand = unchecked(cGotAddr + ReadU32(img, k + 2));
                                if (IsPlausibleClientGlobal(cand, baseAddr, img.Length))
                                    lastGlobal = cand;
                            }
                        }
                        if (lastGlobal != 0)
                            return lastGlobal;
                    }
                }
            }
        }

        // Secondary Linux fallback: "ServiceEventQueue()" -> LEA &g_EventQueue; call CEventQueue::ServiceEvents
        foreach (uint svcStrVa in FindExactStringVas(img, baseAddr, "ServiceEventQueue()"))
        {
            int limit = img.Length - 16;
            for (int i = 0; i < limit; i++)
            {
                if (!TryDecodePicGotSetup(img, baseAddr, i, out int gotReg, out uint gotAddr, out int afterGot))
                    continue;

                int refPos = -1;
                int scanEnd = Math.Min(img.Length - 6, afterGot + 0x160);
                for (int j = afterGot; j < scanEnd; j++)
                {
                    if (img[j] == 0x8D && (img[j + 1] & 0xC0) == 0x80 && (img[j + 1] & 7) == gotReg
                        && unchecked(gotAddr + ReadU32(img, j + 2)) == svcStrVa)
                    {
                        refPos = j;
                        break;
                    }
                }
                if (refPos < 0) continue;

                int afterRefEnd = Math.Min(img.Length - 10, refPos + 0x60);
                for (int k = refPos + 6; k < afterRefEnd; k++)
                {
                    if (img[k] == 0x8D && (img[k + 1] & 0xC0) == 0x80 && (img[k + 1] & 7) == gotReg)
                    {
                        uint cand = unchecked(gotAddr + ReadU32(img, k + 2));
                        if (IsPlausibleClientGlobal(cand, baseAddr, img.Length) && cand != svcStrVa)
                        {
                            // Verify a call follows within 16 bytes
                            int callLimit = Math.Min(img.Length - 5, k + 20);
                            for (int m = k + 6; m < callLimit; m++)
                            {
                                if (img[m] == 0xE8)
                                    return cand;
                            }
                        }
                    }
                }
            }
        }

        return 0;
    }

    private static ulong FindWindowsPeEventQueue(byte[] img, ulong baseAddr)
    {
        // Path A: "Dumping event queue. Current time is: %.2f\n" -> CEventQueue::Dump -> caller CC_DumpEventQueue (mov ecx, &g_EventQueue; call/jmp Dump)
        var strVas = FindExactStringVas(img, baseAddr, "Dumping event queue. Current time is: %.2f\n");
        if (strVas.Count == 0)
            strVas = FindExactStringVas(img, baseAddr, "Dumping event queue. Current time is: %.2f");

        foreach (uint dumpStrVa in strVas)
        {
            foreach (int xref in FindAllUInt32(img, dumpStrVa))
            {
                if (xref < 1 || img[xref - 1] != 0x68) continue;
                int dumpFnOff = FindFunctionPrologueBack(img, xref - 1, 0x48);
                if (dumpFnOff < 0) continue;

                for (int c = 6; c < img.Length - 5; c++)
                {
                    if (img[c] != 0xE8 && img[c] != 0xE9) continue;
                    int rel = BitConverter.ToInt32(img, c + 1);
                    if (c + 5 + rel != dumpFnOff) continue;

                    // Look back up to 16 bytes for `B9 <g_EventQueue:4>` (mov ecx, &g_EventQueue)
                    for (int k = c - 5; k >= Math.Max(0, c - 16); k--)
                    {
                        if (img[k] == 0xB9)
                        {
                            uint cand = ReadU32(img, k + 1);
                            if (IsPlausibleClientGlobal(cand, baseAddr, img.Length))
                                return cand;
                        }
                    }
                }
            }
        }

        // Path B: "dumpeventqueue" ConCommand registration -> push CC_DumpEventQueue; push "dumpeventqueue"
        foreach (uint cmdStrVa in FindExactStringVas(img, baseAddr, "dumpeventqueue"))
        {
            foreach (int xref in FindAllUInt32(img, cmdStrVa))
            {
                if (xref < 6 || img[xref - 1] != 0x68 || img[xref - 6] != 0x68) continue;
                uint ccDumpVa = ReadU32(img, xref - 5);
                if (ccDumpVa < baseAddr || ccDumpVa + 16UL > baseAddr + (ulong)img.Length) continue;
                int fnOff = (int)(ccDumpVa - baseAddr);
                int fnEnd = Math.Min(img.Length - 10, fnOff + 0x30);
                for (int k = fnOff; k < fnEnd; k++)
                {
                    if (img[k] == 0xB9 && (img[k + 5] == 0xE8 || img[k + 5] == 0xE9))
                    {
                        uint cand = ReadU32(img, k + 1);
                        if (IsPlausibleClientGlobal(cand, baseAddr, img.Length))
                            return cand;
                    }
                }
            }
        }

        return 0;
    }

    private static bool TryDecodePicGotSetup(byte[] img, ulong baseAddr, int pos, out int gotReg, out uint gotAddr, out int afterPos)
    {
        gotReg = -1;
        gotAddr = 0;
        afterPos = pos;
        if (pos < 0 || pos + 11 > img.Length || img[pos] != 0xE8)
            return false;

        uint pcAfterCall = unchecked((uint)(baseAddr + (ulong)(pos + 5)));
        int q = pos + 5;
        if (img[q] == 0x05)
        {
            gotReg = 0;
            gotAddr = unchecked(pcAfterCall + ReadU32(img, q + 1));
            afterPos = q + 5;
            return true;
        }
        if (img[q] == 0x81 && img[q + 1] >= 0xC0 && img[q + 1] <= 0xC7)
        {
            gotReg = img[q + 1] & 7;
            gotAddr = unchecked(pcAfterCall + ReadU32(img, q + 2));
            afterPos = q + 6;
            return true;
        }
        return false;
    }

    private static int FindFunctionPrologueBack(byte[] img, int pos, int maxBack)
    {
        int start = Math.Max(0, pos - maxBack);
        for (int p = pos; p >= start; p--)
        {
            if (img[p] != 0x55) continue;
            // Standard `push ebp; mov ebp, esp` (55 89 E5 / 55 8B EC) or `push ebp; pxor xmm0,xmm0; mov ebp, esp` (55 66 0F EF C0 89 E5)
            if (p + 2 < img.Length && ((img[p + 1] == 0x89 && img[p + 2] == 0xE5) || (img[p + 1] == 0x8B && img[p + 2] == 0xEC)))
                return p;
            if (p + 6 < img.Length && img[p + 1] == 0x66 && img[p + 2] == 0x0F && img[p + 3] == 0xEF && img[p + 5] == 0x89 && img[p + 6] == 0xE5)
                return p;
        }
        return -1;
    }

    /// <summary>
    /// Computes the full mapped virtual span of a module including ELF anonymous .bss mappings
    /// (which hold Source Engine globals like s_EntityList, InterfaceReg nodes, and RecvTables).
    /// </summary>
    internal static int GetModuleScanLengthWithBss(int pid, ulong moduleBase, int reportedSize, bool isElf)
    {
        const int MaxClientScanBytes = 48 * 1024 * 1024;
        ulong span = (ulong)Math.Max(reportedSize, 0x1000);

        if (isElf)
        {
            // 1. Parse ELF32/ELF64 PT_LOAD program headers to get exact virtual span including .bss
            byte[] hdr = new byte[4096];
            if (LinuxProcessMemory.ReadMemory(pid, moduleBase, hdr, out int read) && read >= 64)
            {
                if (TryComputeElfVirtualSpan(hdr.AsSpan(0, read), out ulong elfSpan) && elfSpan > span)
                {
                    span = elfSpan;
                }
            }

            // 2. Also extend across immediately contiguous anonymous rw-p .bss regions in /proc/<pid>/maps
            var maps = LinuxProcessMemory.ReadMemoryMaps(pid);
            ulong curEnd = moduleBase + span;
            foreach (var r in maps)
            {
                if (r.EndAddress <= curEnd) continue;
                if (r.StartAddress == curEnd && string.IsNullOrEmpty(r.PathName) && r.Readable && r.Writable && !r.Executable)
                {
                    curEnd = r.EndAddress;
                    if (curEnd - moduleBase >= MaxClientScanBytes)
                        break;
                }
                else if (r.StartAddress > curEnd)
                {
                    break;
                }
            }
            if (curEnd > moduleBase + span)
            {
                span = curEnd - moduleBase;
            }
        }

        return (int)Math.Clamp(span, 0x1000UL, (ulong)MaxClientScanBytes);
    }

    public static bool TryComputeElfVirtualSpan(ReadOnlySpan<byte> hdr, out ulong virtualSpan)
    {
        virtualSpan = 0;
        if (hdr.Length < 52 || hdr[0] != 0x7F || hdr[1] != (byte)'E' || hdr[2] != (byte)'L' || hdr[3] != (byte)'F')
            return false;

        byte elfClass = hdr[4];
        byte elfData = hdr[5];
        if (elfData != 1) // little-endian only
            return false;

        if (elfClass == 1) // ELF32
        {
            uint phOff = BitConverter.ToUInt32(hdr[28..32]);
            ushort phEntSize = BitConverter.ToUInt16(hdr[42..44]);
            ushort phNum = BitConverter.ToUInt16(hdr[44..46]);
            if (phEntSize < 32 || phNum == 0 || phOff + (ulong)phEntSize * phNum > (ulong)hdr.Length)
                return false;

            ulong minVaddr = ulong.MaxValue;
            ulong maxEnd = 0;
            for (int i = 0; i < phNum; i++)
            {
                int off = (int)phOff + i * phEntSize;
                uint pType = BitConverter.ToUInt32(hdr[off..(off + 4)]);
                if (pType != 1u) continue; // PT_LOAD
                uint pVaddr = BitConverter.ToUInt32(hdr[(off + 8)..(off + 12)]);
                uint pMemsz = BitConverter.ToUInt32(hdr[(off + 20)..(off + 24)]);
                if (pMemsz == 0) continue;
                if (pVaddr < minVaddr) minVaddr = pVaddr;
                ulong segEnd = (ulong)pVaddr + pMemsz;
                if (segEnd > maxEnd) maxEnd = segEnd;
            }

            if (maxEnd > minVaddr)
            {
                virtualSpan = ((maxEnd - minVaddr) + 0xFFFUL) & ~0xFFFUL;
                return true;
            }
        }
        else if (elfClass == 2 && hdr.Length >= 64) // ELF64
        {
            ulong phOff = BitConverter.ToUInt64(hdr[32..40]);
            ushort phEntSize = BitConverter.ToUInt16(hdr[54..56]);
            ushort phNum = BitConverter.ToUInt16(hdr[56..58]);
            if (phEntSize < 56 || phNum == 0 || phOff + (ulong)phEntSize * phNum > (ulong)hdr.Length)
                return false;

            ulong minVaddr = ulong.MaxValue;
            ulong maxEnd = 0;
            for (int i = 0; i < phNum; i++)
            {
                int off = (int)phOff + i * phEntSize;
                uint pType = BitConverter.ToUInt32(hdr[off..(off + 4)]);
                if (pType != 1u) continue; // PT_LOAD
                ulong pVaddr = BitConverter.ToUInt64(hdr[(off + 16)..(off + 24)]);
                ulong pMemsz = BitConverter.ToUInt64(hdr[(off + 40)..(off + 48)]);
                if (pMemsz == 0) continue;
                if (pVaddr < minVaddr) minVaddr = pVaddr;
                ulong segEnd = pVaddr + pMemsz;
                if (segEnd > maxEnd) maxEnd = segEnd;
            }

            if (maxEnd > minVaddr)
            {
                virtualSpan = ((maxEnd - minVaddr) + 0xFFFUL) & ~0xFFFUL;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Scans a client.so (Linux ELF) or client.dll (Windows PE) image (including .bss) to dynamically locate
    /// the local C_BasePlayer* slot in CClientEntityList (VClientEntityList003) and resolve C_BasePlayer netvar
    /// offsets from DT_BasePlayer / DT_BaseCombatCharacter RecvTables with zero hardcoded offsets.
    /// </summary>
    public static bool ScanClientImage(
        byte[] image,
        ulong imageBase,
        bool isElf,
        SourceEnginePointers pointers,
        string moduleName = null,
        Func<ulong, byte[], bool> externalReader = null)
    {
        if (image == null || image.Length < 64 || pointers == null)
            return false;

        bool ReadRemoteBytes(ulong addr, Span<byte> dst)
        {
            if (addr >= imageBase && addr + (ulong)dst.Length <= imageBase + (ulong)image.Length)
            {
                image.AsSpan((int)(addr - imageBase), dst.Length).CopyTo(dst);
                return true;
            }
            if (externalReader != null)
            {
                byte[] tmp = new byte[dst.Length];
                if (externalReader(addr, tmp))
                {
                    tmp.CopyTo(dst);
                    return true;
                }
            }
            return false;
        }

        bool TryReadU32At(ulong addr, out uint val)
        {
            Span<byte> b = stackalloc byte[4];
            if (!ReadRemoteBytes(addr, b))
            {
                val = 0;
                return false;
            }
            val = BitConverter.ToUInt32(b);
            return true;
        }

        string ReadAsciiZAt(ulong addr, int maxLen)
        {
            if (addr < 0x00010000UL) return string.Empty;
            if (addr >= imageBase && addr < imageBase + (ulong)image.Length)
            {
                int start = (int)(addr - imageBase);
                int avail = Math.Min(maxLen, image.Length - start);
                int end = Array.IndexOf(image, (byte)0, start, avail);
                int len = end >= 0 ? end - start : avail;
                return len > 0 ? Encoding.ASCII.GetString(image, start, len) : string.Empty;
            }
            if (externalReader != null)
            {
                byte[] buf = new byte[maxLen];
                if (externalReader(addr, buf))
                {
                    int end = Array.IndexOf(buf, (byte)0);
                    int len = end >= 0 ? end : buf.Length;
                    return len > 0 ? Encoding.ASCII.GetString(buf, 0, len) : string.Empty;
                }
            }
            return string.Empty;
        }

        // 1. Locate CClientEntityList::m_EntPtrArray[1].m_pEntity (C_BasePlayer*) via "VClientEntityList003" InterfaceReg
        ulong localPlayerPtrAddr = 0;
        foreach (uint entListStrVa in FindExactStringVas(image, imageBase, "VClientEntityList003"))
        {
            foreach (int off in FindAllUInt32(image, entListStrVa))
            {
                // InterfaceReg layout (12 bytes): +0x00 m_CreateFn, +0x04 m_pName, +0x08 m_pNext
                if (off < 4 || off + 8 > image.Length) continue;
                uint createFn = ReadU32(image, off - 4);
                uint nextReg = ReadU32(image, off + 4);

                if (createFn < imageBase || createFn >= imageBase + (ulong)image.Length)
                    continue;
                if (nextReg != 0 && !IsPlausibleClientGlobal(nextReg, imageBase, image.Length))
                    continue;

                if (TryDecodeInterfaceCreatorAddress(image, imageBase, createFn, isElf, TryReadU32At, out uint ifaceAddr))
                {
                    ulong entArray0Addr = ResolveEntityListArray0Addr(ifaceAddr, image, imageBase, TryReadU32At);
                    if (entArray0Addr > 0x00010000UL)
                    {
                        // Entity index 1 is always the local player in HL2/SP Source Engine (sizeof(CEntInfo) == 16)
                        localPlayerPtrAddr = entArray0Addr + 0x10UL;
                        break;
                    }
                }
            }
            if (localPlayerPtrAddr != 0) break;
        }

        if (localPlayerPtrAddr == 0)
            return false;

        // 2. Dynamically resolve C_BasePlayer netvar offsets via DT_BasePlayer / DT_BaseCombatCharacter RecvTables
        int activeWeaponOff = -1;
        int healthOff = -1;
        int lifeStateOff = -1;
        int vehicleOff = -1;
        int flagsOff = -1;
        int observerModeOff = -1;

        void WalkRecvTable(ulong tableAddr, int baseOffset, int depth, HashSet<ulong> visited)
        {
            if (depth > 8 || tableAddr < 0x00010000UL || !visited.Add(tableAddr))
                return;

            Span<byte> tblHdr = stackalloc byte[16];
            if (!ReadRemoteBytes(tableAddr, tblHdr))
                return;

            uint propsPtr = BitConverter.ToUInt32(tblHdr[0..4]);
            int nProps = BitConverter.ToInt32(tblHdr[4..8]);
            if (propsPtr < 0x00010000u || nProps <= 0 || nProps > 512)
                return;

            Span<byte> propBuf = stackalloc byte[0x3C]; // sizeof(RecvProp) == 60 bytes on 32-bit Linux & Windows
            for (int i = 0; i < nProps; i++)
            {
                ulong propAddr = propsPtr + (ulong)(i * 0x3C);
                if (!ReadRemoteBytes(propAddr, propBuf))
                    break;

                uint varNamePtr = BitConverter.ToUInt32(propBuf[0..4]);
                int recvType = BitConverter.ToInt32(propBuf[4..8]);
                uint dataTablePtr = BitConverter.ToUInt32(propBuf[0x28..0x2C]);
                int propOffset = BitConverter.ToInt32(propBuf[0x2C..0x30]);

                int totalOffset = baseOffset + propOffset;
                if (recvType == 6 && dataTablePtr >= 0x00010000u) // DPT_DataTable == 6
                {
                    WalkRecvTable(dataTablePtr, totalOffset, depth + 1, visited);
                    continue;
                }

                if (totalOffset < 0 || totalOffset >= 0x10000)
                    continue;

                string propName = ReadAsciiZAt(varNamePtr, 64);
                if (string.IsNullOrEmpty(propName))
                    continue;

                if (activeWeaponOff < 0 && propName == "m_hActiveWeapon") activeWeaponOff = totalOffset;
                else if (healthOff < 0 && propName == "m_iHealth") healthOff = totalOffset;
                else if (lifeStateOff < 0 && propName == "m_lifeState") lifeStateOff = totalOffset;
                else if (vehicleOff < 0 && propName == "m_hVehicle") vehicleOff = totalOffset;
                else if (flagsOff < 0 && propName == "m_fFlags") flagsOff = totalOffset;
                else if (observerModeOff < 0 && propName == "m_iObserverMode") observerModeOff = totalOffset;
            }
        }

        void ScanRecvTableByName(string tableName)
        {
            foreach (uint nameVa in FindExactStringVas(image, imageBase, tableName))
            {
                foreach (int off in FindAllUInt32(image, nameVa))
                {
                    // RecvTable layout (20 bytes): +0x00 m_pProps, +0x04 m_nProps, +0x08 m_pDecoder, +0x0C m_pNetTableName
                    int tableOff = off - 0x0C;
                    if (tableOff < 0 || tableOff + 0x10 > image.Length) continue;

                    uint propsPtr = ReadU32(image, tableOff);
                    int nProps = BitConverter.ToInt32(image, tableOff + 4);
                    if (propsPtr < 0x00010000u || nProps <= 0 || nProps > 512)
                        continue;

                    // Sanity-check that first RecvProp's m_pVarName is a valid ASCII identifier
                    if (!TryReadU32At(propsPtr, out uint firstVarNamePtr))
                        continue;
                    string firstName = ReadAsciiZAt(firstVarNamePtr, 64);
                    if (!IsPlausibleNetvarName(firstName))
                        continue;

                    WalkRecvTable(imageBase + (ulong)tableOff, 0, 0, new HashSet<ulong>());
                    if (activeWeaponOff >= 0)
                        return;
                }
            }
        }

        ScanRecvTableByName("DT_BasePlayer");
        if (activeWeaponOff < 0)
        {
            // Fallback: C_BasePlayer inherits C_BaseCombatCharacter at offset 0
            ScanRecvTableByName("DT_BaseCombatCharacter");
        }

        if (activeWeaponOff < 0)
            return false;

        // Publish offsets before setting ClientLocalPlayerPtrAddr so HasClientPlayerState sees consistent state
        pointers.ClientModuleName = moduleName ?? (isElf ? "client.so" : "client.dll");
        pointers.ClientBase = imageBase;
        pointers.ActiveWeaponOffset = activeWeaponOff;
        pointers.HealthOffset = healthOff;
        pointers.LifeStateOffset = lifeStateOff;
        pointers.VehicleOffset = vehicleOff;
        pointers.FlagsOffset = flagsOff;
        pointers.ObserverModeOffset = observerModeOff;
        pointers.ClientLocalPlayerPtrAddr = localPlayerPtrAddr;
        return true;
    }

    private delegate bool TryReadU32Delegate(ulong addr, out uint value);

    private static bool TryDecodeInterfaceCreatorAddress(
        byte[] img,
        ulong baseAddr,
        uint createFnVa,
        bool isElf,
        TryReadU32Delegate tryReadU32,
        out uint ifaceAddr)
    {
        ifaceAddr = 0;
        if (createFnVa < baseAddr) return false;
        long relFn = (long)(createFnVa - baseAddr);
        if (relFn < 0 || relFn + 5 >= img.Length) return false;

        int pos = (int)relFn;
        // Skip optional standard x86 function prologue: push ebp; mov ebp, esp; [push ebx]; [sub esp, imm8]
        if (pos + 3 < img.Length && img[pos] == 0x55
            && ((img[pos + 1] == 0x89 && img[pos + 2] == 0xE5) || (img[pos + 1] == 0x8B && img[pos + 2] == 0xEC)))
        {
            pos += 3;
        }
        if (pos + 1 < img.Length && img[pos] == 0x53) pos += 1;
        if (pos + 3 < img.Length && img[pos] == 0x83 && img[pos + 1] == 0xEC) pos += 3;

        // Pattern A (Windows MSVC / non-PIC 32-bit): B8 <imm32> ... C3  (mov eax, &g_ClientEntityList; ret)
        if (pos + 5 < img.Length && img[pos] == 0xB8)
        {
            uint cand = ReadU32(img, pos + 1);
            bool hasRet = false;
            int retLimit = Math.Min(img.Length, pos + 12);
            for (int r = pos + 5; r < retLimit; r++)
            {
                if (img[r] == 0xC3) { hasRet = true; break; }
            }
            if (hasRet && IsPlausibleClientGlobal(cand, baseAddr, img.Length))
            {
                ifaceAddr = cand;
                return true;
            }
        }

        // Pattern B (Linux GCC/Clang 32-bit PIC):
        //   E8 <rel32>            ; call __x86.get_pc_thunk.<reg>
        //   05 <got_disp:4>       ; add $got_disp, %eax   (or 81 C0..C7 <got_disp:4>)
        //   8D 80..87 <disp:4>    ; lea disp(%reg), %eax  (or 8B 80..87 <disp:4> via GOT)
        //   C3                    ; ret
        int scanLimit = Math.Min(img.Length - 12, pos + 12);
        for (int p = pos; p < scanLimit; p++)
        {
            if (img[p] != 0xE8) continue;

            uint pcAfterCall = unchecked((uint)(baseAddr + (ulong)(p + 5)));
            int q = p + 5;
            int gotReg = -1;
            uint gotAddr = 0;

            if (q + 5 <= img.Length && img[q] == 0x05)
            {
                gotReg = 0; // eax
                gotAddr = unchecked(pcAfterCall + ReadU32(img, q + 1));
                q += 5;
            }
            else if (q + 6 <= img.Length && img[q] == 0x81 && img[q + 1] >= 0xC0 && img[q + 1] <= 0xC7)
            {
                gotReg = img[q + 1] & 7;
                gotAddr = unchecked(pcAfterCall + ReadU32(img, q + 2));
                q += 6;
            }

            if (gotReg < 0) continue;

            int leaLimit = Math.Min(img.Length - 6, q + 8);
            for (int r = q; r <= leaLimit; r++)
            {
                byte op = img[r];
                byte modrm = img[r + 1];
                if ((op == 0x8D || op == 0x8B)
                    && (modrm & 0xC0) == 0x80
                    && (modrm & 7) == gotReg
                    && ((modrm >> 3) & 7) == 0) // destination register = eax
                {
                    uint disp = ReadU32(img, r + 2);
                    uint target = unchecked(gotAddr + disp);
                    if (op == 0x8D)
                    {
                        if (IsPlausibleClientGlobal(target, baseAddr, img.Length))
                        {
                            ifaceAddr = target;
                            return true;
                        }
                    }
                    else if (tryReadU32(target, out uint deref) && IsPlausibleClientGlobal(deref, baseAddr, img.Length))
                    {
                        ifaceAddr = deref;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static ulong ResolveEntityListArray0Addr(
        uint ifaceAddr,
        byte[] img,
        ulong baseAddr,
        TryReadU32Delegate tryReadU32)
    {
        // Standard Source 2007/2009/2013 layout:
        //   (IClientEntityList*)(&s_EntityList) == &s_EntityList + 0x10014
        //   m_EntPtrArray[0].m_pEntity          == &s_EntityList + 0x00004 == ifaceAddr - 0x10010
        // Dynamically inspect IClientEntityList::GetClientEntity (vtable[3]) when available so forks with
        // different NUM_ENT_ENTRIES also resolve cleanly.
        if (tryReadU32(ifaceAddr, out uint vtable) && vtable >= 0x00010000u
            && tryReadU32((ulong)vtable + 12UL, out uint getEntFn)
            && getEntFn >= baseAddr && getEntFn + 16UL <= baseAddr + (ulong)img.Length)
        {
            int fnOff = (int)(getEntFn - baseAddr);
            int limit = Math.Min(img.Length - 7, fnOff + 64);

            // MSVC non-virtual thunk: 81 E9 <imm32> (sub ecx, 0x10014)
            int thunkLimit = Math.Min(img.Length - 6, fnOff + 16);
            for (int i = fnOff; i < thunkLimit; i++)
            {
                if (img[i] == 0x81 && img[i + 1] == 0xE9)
                {
                    uint subAmt = ReadU32(img, i + 2);
                    if (subAmt >= 0x4000u && subAmt <= 0x40020u && (subAmt & 0x3u) == 0 && ifaceAddr > subAmt)
                    {
                        return (ulong)ifaceAddr - subAmt + 4UL;
                    }
                }
            }

            // GCC/Clang thunk body: 8B <modrm:Mod=10,RM=100> <sib> <neg_disp32>
            // e.g. 8B 84 01 F0 FF FE FF -> mov -0x10010(%ecx,%eax,1), %eax
            for (int i = fnOff; i < limit; i++)
            {
                if (img[i] == 0x8B && (img[i + 1] & 0xC7) == 0x84)
                {
                    int disp = BitConverter.ToInt32(img, i + 3);
                    if (disp <= -0x4000 && disp >= -0x40020 && (disp & 0xF) == 0 && (long)ifaceAddr + disp > 0x00010000L)
                    {
                        return (ulong)((long)ifaceAddr + disp);
                    }
                }
            }
        }

        return ifaceAddr > 0x10010u ? (ulong)ifaceAddr - 0x10010UL : 0UL;
    }

    private static List<uint> FindExactStringVas(byte[] image, ulong baseAddr, string text)
    {
        var results = new List<uint>();
        byte[] needle = Encoding.ASCII.GetBytes(text + "\0");
        ReadOnlySpan<byte> span = image;
        int offset = 0;
        while (offset <= span.Length - needle.Length)
        {
            int found = span[offset..].IndexOf(needle);
            if (found < 0) break;
            int abs = offset + found;
            if (abs == 0 || image[abs - 1] == 0)
            {
                results.Add(unchecked((uint)(baseAddr + (ulong)abs)));
            }
            offset = abs + 1;
        }
        return results;
    }

    private static bool IsPlausibleClientGlobal(uint candidate, ulong clientBase, int imageLength)
    {
        ulong maxSpan = Math.Max((ulong)imageLength + 0x01000000UL, 0x03000000UL);
        return candidate >= clientBase && candidate < clientBase + maxSpan;
    }

    private static bool IsPlausibleNetvarName(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length > 96) return false;
        char first = s[0];
        if (!((first >= 'a' && first <= 'z') || (first >= 'A' && first <= 'Z') || first == '_'))
            return false;
        foreach (char c in s)
        {
            if (c < 0x20 || c > 0x7E) return false;
        }
        return true;
    }

    private static byte[] ReadModuleImageChunked(int pid, ulong moduleBase, int scanLen, out bool readAny, out bool permDenied)
    {
        readAny = false;
        permDenied = false;

        var maps = LinuxProcessMemory.ReadMemoryMaps(pid);
        byte[] image = new byte[scanLen];
        ulong moduleEnd = moduleBase + (ulong)scanLen;
        const int ChunkSize = 65536;

        foreach (var r in maps)
        {
            if (!r.Readable || r.EndAddress <= moduleBase || r.StartAddress >= moduleEnd)
                continue;

            ulong start = Math.Max(r.StartAddress, moduleBase);
            ulong end = Math.Min(r.EndAddress, moduleEnd);

            for (ulong addr = start; addr < end; addr += ChunkSize)
            {
                int toRead = (int)Math.Min((ulong)ChunkSize, end - addr);
                int dstOff = (int)(addr - moduleBase);
                if (LinuxProcessMemory.ReadMemory(pid, addr, image.AsSpan(dstOff, toRead), out int n) && n > 0)
                {
                    readAny = true;
                }
                else if (LinuxProcessMemory.HasPtracePermissionError)
                {
                    permDenied = true;
                    return null;
                }
            }
        }

        return image;
    }

    /// <summary>
    /// Scans an in-memory (or relocated) engine.so / engine.dll image for all Source Engine state pointers.
    /// Pure function suitable for offline unit tests as well as live memory scanning.
    /// </summary>
    public static SourceEnginePointers ScanEngineImage(byte[] image, ulong imageBase, bool isElf, string moduleName = null)
    {
        var p = new SourceEnginePointers
        {
            IsElf = isElf,
            EngineBase = imageBase,
            EngineSize = image.Length,
            EngineModuleName = moduleName ?? (isElf ? "engine.so" : "engine.dll")
        };

        if (isElf)
        {
            ScanLinuxElfEngine(image, imageBase, p);
        }
        else
        {
            ScanWindowsPeEngine(image, imageBase, p);
        }

        // Cross-fill derived CBaseServer fields if one was found:
        // In Source 2007/2009/2013 CBaseServer: m_szMapname = m_State + 0x0D, m_nTickCount = m_State + 0x08
        if (p.ServerStateAddr == 0 && p.CurMapAddr > 0x0D)
        {
            p.ServerStateAddr = p.CurMapAddr - 0x0D;
        }
        if (p.ServerTickCountAddr == 0 && p.ServerStateAddr != 0)
        {
            p.ServerTickCountAddr = p.ServerStateAddr + 0x08;
        }

        // CHostState layout (verified identically on Linux ELF engine.so and Windows PE engine.dll):
        // +0x00 m_currentState, +0x04 m_nextState, +0x08 m_vecLocation (12), +0x14 m_angLocation (12),
        // +0x20 m_levelName[256], +0x120 m_landmarkName[256], +0x220 m_saveName[256]
        if (p.HostStateAddr != 0)
        {
            if (p.HostStateLevelNameAddr == 0) p.HostStateLevelNameAddr = p.HostStateAddr + 0x20;
            if (p.HostStateSaveNameAddr == 0) p.HostStateSaveNameAddr = p.HostStateAddr + 0x220;
        }

        return p;
    }

    private static void ScanLinuxElfEngine(byte[] img, ulong baseAddr, SourceEnginePointers p)
    {
        // 1. com_gamedir via "%s/save/%s.sav"
        //    c7 44 24 0c <gamedir:4>  ; mov [esp+0xc], com_gamedir
        //    c7 44 24 08 <strVa:4>    ; mov [esp+0x8], "%s/save/%s.sav"
        if (TryFindStringVa(img, baseAddr, "%s/save/%s.sav", out uint saveStrVa))
        {
            foreach (int xref in FindAllUInt32(img, saveStrVa))
            {
                if (xref >= 12 && img[xref - 4] == 0xC7 && img[xref - 3] == 0x44 && img[xref - 2] == 0x24)
                {
                    // Search back up to 24 bytes for preceding mov [esp+0xc], <imm32>
                    for (int back = xref - 12; back >= Math.Max(0, xref - 28); back--)
                    {
                        if (img[back] == 0xC7 && img[back + 1] == 0x44 && img[back + 2] == 0x24 && img[back + 3] == 0x0C)
                        {
                            uint cand = ReadU32(img, back + 4);
                            if (IsPlausibleEngineGlobal(cand, baseAddr))
                            {
                                p.GameDirAddr = cand;
                                break;
                            }
                        }
                    }
                    if (p.GameDirAddr != 0) break;
                }
            }
        }

        // 2. cl.m_nSignonState + cl.m_szLevelFileName via "Dedicated Server"
        //    b8 <strVa:4>                ; mov eax, "Dedicated Server"
        //    ...
        //    83 3d <signon:4> 01|02      ; cmp cl.m_nSignonState, 1|2
        //    b8 <empty:4>                ; mov eax, ""
        //    ba <levelName:4>            ; mov edx, cl.m_szLevelFileName
        if (TryFindStringVa(img, baseAddr, "Dedicated Server", out uint dedStrVa))
        {
            foreach (int xref in FindAllUInt32(img, dedStrVa))
            {
                if (xref < 1 || img[xref - 1] != 0xB8) continue;

                int scanEnd = Math.Min(img.Length - 8, xref + 64);
                for (int i = xref + 4; i < scanEnd; i++)
                {
                    if (img[i] == 0x83 && img[i + 1] == 0x3D && (img[i + 6] == 0x01 || img[i + 6] == 0x02))
                    {
                        uint signon = ReadU32(img, i + 2);
                        if (!IsPlausibleEngineGlobal(signon, baseAddr)) continue;
                        p.SignOnStateAddr = signon;

                        // Look for mov edx, <levelName> (BA <imm32>) or mov ecx, <levelName> (B9 <imm32>) right after
                        for (int j = i + 7; j < Math.Min(img.Length - 5, i + 28); j++)
                        {
                            if (img[j] is 0xBA or 0xB9)
                            {
                                uint lvl = ReadU32(img, j + 1);
                                if (IsPlausibleEngineGlobal(lvl, baseAddr) && lvl != signon)
                                {
                                    p.ClientLevelNameAddr = lvl;
                                    break;
                                }
                            }
                        }
                        break;
                    }
                }
                if (p.SignOnStateAddr != 0) break;
            }
        }

        // 3. sv.m_szMapname + player r_origin (X, Y, Z) via "map     : %s at: %d x, %d y, %d z\n"
        if (TryFindStringVa(img, baseAddr, "map     : %s at: %d x, %d y, %d z\n", out uint mapStatusVa))
        {
            foreach (int xref in FindAllUInt32(img, mapStatusVa))
            {
                // mov [esp+4], <sv.m_szMapname> (c7 44 24 04 <imm32>) shortly before xref
                for (int back = Math.Max(0, xref - 32); back < xref; back++)
                {
                    if (back + 8 <= img.Length && img[back] == 0xC7 && img[back + 1] == 0x44 && img[back + 2] == 0x24 && img[back + 3] == 0x04)
                    {
                        uint mapAddr = ReadU32(img, back + 4);
                        if (IsPlausibleEngineGlobal(mapAddr, baseAddr))
                        {
                            p.CurMapAddr = mapAddr;
                            break;
                        }
                    }
                }

                // cvttss2si eax, dword ptr [r_origin.x/y/z] (f3 0f 2c 05 <imm32>) around xref
                var posCandidates = new List<uint>();
                int posStart = Math.Max(0, xref - 48);
                int posEnd = Math.Min(img.Length - 8, xref + 48);
                for (int i = posStart; i < posEnd; i++)
                {
                    if (img[i] == 0xF3 && img[i + 1] == 0x0F && img[i + 2] == 0x2C && img[i + 3] == 0x05)
                    {
                        uint addr = ReadU32(img, i + 4);
                        if (IsPlausibleEngineGlobal(addr, baseAddr))
                            posCandidates.Add(addr);
                    }
                }
                if (posCandidates.Count >= 2)
                {
                    posCandidates.Sort();
                    // Verify consecutive floats (4 bytes apart)
                    for (int i = 0; i + 1 < posCandidates.Count; i++)
                    {
                        if (posCandidates[i + 1] - posCandidates[i] == 4)
                        {
                            p.PlayerPosAddr = posCandidates[i];
                            break;
                        }
                    }
                }

                if (p.CurMapAddr != 0) break;
            }
        }

        // 4. SV_Frame -> sv.m_State, g_ServerGlobalVariables (curtime/frametime/tickcount/interval_per_tick), host_state.interval_per_tick, sv.m_nTickCount
        if (TryFindStringVa(img, baseAddr, "SV_Frame", out uint svFrameVa))
        {
            foreach (int xref in FindAllUInt32(img, svFrameVa))
            {
                int scanEnd = Math.Min(img.Length - 12, xref + 0x220);
                for (int i = xref + 4; i < scanEnd; i++)
                {
                    // cmp dword ptr [sv.m_State], 1 (83 3d <addr> 01)
                    if (p.ServerStateAddr == 0 && img[i] == 0x83 && img[i + 1] == 0x3D && img[i + 6] == 0x01)
                    {
                        uint svState = ReadU32(img, i + 2);
                        if (IsPlausibleEngineGlobal(svState, baseAddr))
                            p.ServerStateAddr = svState;
                    }

                    // mov eax, [host_state.interval_per_tick]; mov [g_ServerGlobalVariables.frametime], eax
                    // a1 <hostInterval:4> a3 <frametime:4>
                    if (p.CurTimeAddr == 0 && img[i] == 0xA1 && img[i + 5] == 0xA3)
                    {
                        uint hostIpt = ReadU32(img, i + 1);
                        uint frameTime = ReadU32(img, i + 6);
                        if (IsPlausibleEngineGlobal(hostIpt, baseAddr) && IsPlausibleEngineGlobal(frameTime, baseAddr) && frameTime > 4)
                        {
                            p.HostIntervalPerTickAddr = hostIpt;
                            p.CurTimeAddr = frameTime - 4;          // CGlobalVarsBase::curtime (+0x0C)
                            p.GlobalTickCountAddr = frameTime + 8;  // CGlobalVarsBase::tickcount (+0x18)
                            p.IntervalPerTickAddr = frameTime + 12; // CGlobalVarsBase::interval_per_tick (+0x1C)
                        }
                    }

                    // sv.m_nTickCount++: a1 <tick:4> 83 c0 01 a3 <tick:4>
                    if (p.ServerTickCountAddr == 0
                        && i + 13 < img.Length
                        && img[i] == 0xA1
                        && img[i + 5] == 0x83 && img[i + 6] == 0xC0 && img[i + 7] == 0x01
                        && img[i + 8] == 0xA3)
                    {
                        uint t1 = ReadU32(img, i + 1);
                        uint t2 = ReadU32(img, i + 9);
                        if (t1 == t2 && IsPlausibleEngineGlobal(t1, baseAddr))
                        {
                            p.ServerTickCountAddr = t1;
                        }
                    }
                }
                if (p.CurTimeAddr != 0) break;
            }
        }

        // 5. g_HostState.m_currentState via HostState_Restart()
        //    55 c7 05 <m_nextState:4> 07 00 00 00 89 e5 5d c3  (GCC -O2)
        //    or 55 89 e5 c7 05 <m_nextState:4> 07 00 00 00 5d c3
        for (int i = 0; i < img.Length - 15; i++)
        {
            if (img[i] == 0xC7 && img[i + 1] == 0x05
                && img[i + 6] == 0x07 && img[i + 7] == 0x00 && img[i + 8] == 0x00 && img[i + 9] == 0x00)
            {
                bool matchesGcc1 = i >= 1 && img[i - 1] == 0x55
                    && img[i + 10] == 0x89 && img[i + 11] == 0xE5 && img[i + 12] == 0x5D && img[i + 13] == 0xC3;
                bool matchesGcc2 = i >= 3 && img[i - 3] == 0x55 && img[i - 2] == 0x89 && img[i - 1] == 0xE5
                    && img[i + 10] == 0x5D && img[i + 11] == 0xC3;
                bool matchesBare = img[i + 10] == 0xC3;

                if (matchesGcc1 || matchesGcc2 || matchesBare)
                {
                    uint nextState = ReadU32(img, i + 2);
                    if (IsPlausibleEngineGlobal(nextState, baseAddr) && nextState > 4)
                    {
                        p.HostStateAddr = nextState - 4;
                        break;
                    }
                }
            }
        }

        // 6. host_tickcount via _Host_RunFrame tick loop:
        //    In Source SDK host.cpp: `host_tickcount++; host_currentframetick++;`
        //    GCC emits two consecutive `83 05 <addr:4> 01` (addl $1, [addr]) or `FF 05 <addr:4>` (incl [addr])
        //    for two globals <= 8 bytes apart, while `host_currentframetick` is zeroed (`C7 05 <addr:4> 00 00 00 00`) before the loop.
        //    host_tickcount keeps ticking during ESC/pause/Alt-Tab so GameTime matches Windows SourceSplit!
        if (TryFindStringVa(img, baseAddr, "_Host_RunFrame", out uint hrfVa))
        {
            foreach (int xref in FindAllUInt32(img, hrfVa))
            {
                int scanEnd = Math.Min(img.Length - 14, xref + 0x500);
                for (int i = xref + 4; i < scanEnd; i++)
                {
                    uint a1 = 0, a2 = 0;
                    if (img[i] == 0x83 && img[i + 1] == 0x05 && img[i + 6] == 0x01
                        && img[i + 7] == 0x83 && img[i + 8] == 0x05 && img[i + 13] == 0x01)
                    {
                        a1 = ReadU32(img, i + 2);
                        a2 = ReadU32(img, i + 9);
                    }
                    else if (img[i] == 0xFF && img[i + 1] == 0x05
                        && img[i + 6] == 0xFF && img[i + 7] == 0x05)
                    {
                        a1 = ReadU32(img, i + 2);
                        a2 = ReadU32(img, i + 8);
                    }

                    if (a1 != 0 && a2 != 0 && a1 != a2
                        && IsPlausibleEngineGlobal(a1, baseAddr) && IsPlausibleEngineGlobal(a2, baseAddr)
                        && (a1 > a2 ? a1 - a2 : a2 - a1) <= 8)
                    {
                        // Check if a1 is explicitly zeroed right before the loop (which would mean a1 is host_currentframetick)
                        bool a1Zeroed = HasZeroStoreInRange(img, Math.Max(0, i - 0x200), i, a1);
                        bool a2Zeroed = HasZeroStoreInRange(img, Math.Max(0, i - 0x200), i, a2);
                        p.HostTickCountAddr = (a1Zeroed && !a2Zeroed) ? a2 : a1;
                        break;
                    }
                }
                if (p.HostTickCountAddr != 0) break;
            }
        }
    }

    private static bool HasZeroStoreInRange(byte[] img, int start, int end, uint addr)
    {
        int limit = Math.Min(end, img.Length - 10);
        for (int i = start; i < limit; i++)
        {
            if (img[i] == 0xC7 && img[i + 1] == 0x05
                && ReadU32(img, i + 2) == addr
                && img[i + 6] == 0 && img[i + 7] == 0 && img[i + 8] == 0 && img[i + 9] == 0)
            {
                return true;
            }
        }
        return false;
    }

    private static void ScanWindowsPeEngine(byte[] img, ulong baseAddr, SourceEnginePointers p)
    {
        // 1. com_gamedir via "%s/save/%s.sav": 68 <gamedir:4> 68 <strVa:4>
        if (TryFindStringVa(img, baseAddr, "%s/save/%s.sav", out uint saveStrVa))
        {
            foreach (int xref in FindAllUInt32(img, saveStrVa))
            {
                if (xref >= 6 && img[xref - 1] == 0x68 && img[xref - 6] == 0x68)
                {
                    uint cand = ReadU32(img, xref - 5);
                    if (IsPlausibleEngineGlobal(cand, baseAddr))
                    {
                        p.GameDirAddr = cand;
                        break;
                    }
                }
            }
        }

        // 2. "Dedicated Server" -> cl.m_nSignonState, plus sv.m_State and sv.m_szMapname
        if (TryFindStringVa(img, baseAddr, "Dedicated Server", out uint dedStrVa))
        {
            foreach (int xref in FindAllUInt32(img, dedStrVa))
            {
                if (xref < 1 || img[xref - 1] != 0xB8) continue;

                int scanEnd = Math.Min(img.Length - 8, xref + 48);
                for (int i = xref + 4; i < scanEnd; i++)
                {
                    if (img[i] == 0x83 && img[i + 1] == 0x3D)
                    {
                        uint addr = ReadU32(img, i + 2);
                        byte cmpVal = img[i + 6];
                        if (!IsPlausibleEngineGlobal(addr, baseAddr)) continue;

                        if (p.SignOnStateAddr == 0 && cmpVal is 0x01 or 0x02)
                        {
                            p.SignOnStateAddr = addr;
                        }
                        else if (p.ServerStateAddr == 0 && cmpVal == 0x01 && addr != p.SignOnStateAddr)
                        {
                            p.ServerStateAddr = addr;
                            // Following b8 <sv.m_szMapname>
                            for (int j = i + 7; j < Math.Min(img.Length - 5, i + 16); j++)
                            {
                                if (img[j] == 0xB8)
                                {
                                    uint mapAddr = ReadU32(img, j + 1);
                                    if (IsPlausibleEngineGlobal(mapAddr, baseAddr))
                                    {
                                        p.CurMapAddr = mapAddr;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        // 3. "map     : %s at: %d x, %d y, %d z\n" -> sv.m_szMapname + player r_origin (X, Y, Z)
        if (TryFindStringVa(img, baseAddr, "map     : %s at: %d x, %d y, %d z\n", out uint mapStatusVa))
        {
            foreach (int xref in FindAllUInt32(img, mapStatusVa))
            {
                if (p.CurMapAddr == 0 && xref >= 6 && img[xref - 1] == 0x68 && img[xref - 6] == 0x68)
                {
                    uint mapAddr = ReadU32(img, xref - 5);
                    if (IsPlausibleEngineGlobal(mapAddr, baseAddr))
                        p.CurMapAddr = mapAddr;
                }

                var posCandidates = new List<uint>();
                int posStart = Math.Max(0, xref - 48);
                int posEnd = Math.Min(img.Length - 8, xref + 24);
                for (int i = posStart; i < posEnd; i++)
                {
                    if (img[i] == 0xF3 && img[i + 1] == 0x0F && img[i + 2] == 0x2C && img[i + 3] == 0x05)
                    {
                        uint addr = ReadU32(img, i + 4);
                        if (IsPlausibleEngineGlobal(addr, baseAddr))
                            posCandidates.Add(addr);
                    }
                }
                if (posCandidates.Count >= 2)
                {
                    posCandidates.Sort();
                    for (int i = 0; i + 1 < posCandidates.Count; i++)
                    {
                        if (posCandidates[i + 1] - posCandidates[i] == 4)
                        {
                            p.PlayerPosAddr = posCandidates[i];
                            break;
                        }
                    }
                }
            }
        }

        // 4. curtime (Source 2013 / HL2 2014+ / Orange Box / Portal 2)
        //    Pattern A (HL2 2014+ / Source 2013): A3 ?? ?? ?? ?? 89 15 ?? ?? ?? ?? E8 ?? ?? ?? ?? D9 1D <curtime:4>
        //    Pattern B (OB / Source 2007):        A3 ?? ?? ?? ?? B9 ?? ?? ?? ?? A3 ?? ?? ?? ?? E8 ?? ?? ?? ?? D9 1D <curtime:4>
        for (int i = 0; i < img.Length - 28; i++)
        {
            if (img[i] == 0xA3 && img[i + 5] == 0x89 && img[i + 6] == 0x15
                && img[i + 11] == 0xE8 && img[i + 16] == 0xD9 && img[i + 17] == 0x1D)
            {
                uint curtime = ReadU32(img, i + 18);
                if (IsPlausibleEngineGlobal(curtime, baseAddr))
                {
                    p.CurTimeAddr = curtime;
                    p.GlobalTickCountAddr = curtime + 12;
                    p.IntervalPerTickAddr = curtime + 16;
                    break;
                }
            }
            if (img[i] == 0xA3 && img[i + 5] == 0xB9 && img[i + 10] == 0xA3
                && img[i + 15] == 0xE8 && img[i + 20] == 0xD9 && img[i + 21] == 0x1D)
            {
                uint curtime = ReadU32(img, i + 22);
                if (IsPlausibleEngineGlobal(curtime, baseAddr))
                {
                    p.CurTimeAddr = curtime;
                    p.GlobalTickCountAddr = curtime + 12;
                    p.IntervalPerTickAddr = curtime + 16;
                    break;
                }
            }
        }

        // 5. g_HostState.m_currentState via HostState_Restart: C7 05 <m_nextState:4> 07 00 00 00 C3
        for (int i = 0; i < img.Length - 11; i++)
        {
            if (img[i] == 0xC7 && img[i + 1] == 0x05
                && img[i + 6] == 0x07 && img[i + 7] == 0x00 && img[i + 8] == 0x00 && img[i + 9] == 0x00
                && img[i + 10] == 0xC3)
            {
                uint nextState = ReadU32(img, i + 2);
                if (IsPlausibleEngineGlobal(nextState, baseAddr) && nextState > 4)
                {
                    p.HostStateAddr = nextState - 4;
                    break;
                }
            }
        }

        // 6. host_tickcount via "_Host_RunFrame (top):  _heapchk() != _HEAPOK\n" (matches upstream SourceSplit GameMemory.cs)
        if (TryFindStringVa(img, baseAddr, "_Host_RunFrame (top):  _heapchk() != _HEAPOK\n", out uint winHrfVa))
        {
            foreach (int xref in FindAllUInt32(img, winHrfVa))
            {
                if (xref < 1 || img[xref - 1] != 0x68) continue;
                int searchEnd = Math.Min(img.Length - 6, xref + 0x700);
                for (int j = xref + 4; j < searchEnd; j++)
                {
                    if (img[j] == 0x0F && img[j + 1] == 0x8C && img[j + 5] == 0xFF)
                    {
                        int rel = BitConverter.ToInt32(img, j + 2);
                        int loopTo = j + 6 + rel;
                        if (loopTo < 0 || loopTo >= j) continue;

                        for (int k = loopTo; k < j - 10; k++)
                        {
                            uint a1 = 0, a2 = 0;
                            if (img[k] == 0xFF && img[k + 1] == 0x05 && img[k + 6] == 0xFF && img[k + 7] == 0x05)
                            {
                                a1 = ReadU32(img, k + 2);
                                a2 = ReadU32(img, k + 8);
                            }
                            else if (img[k] == 0x83 && img[k + 1] == 0x05 && img[k + 6] == 0x01
                                && img[k + 7] == 0x83 && img[k + 8] == 0x05 && img[k + 13] == 0x01)
                            {
                                a1 = ReadU32(img, k + 2);
                                a2 = ReadU32(img, k + 9);
                            }

                            if (a1 != 0 && a2 != 0 && a1 != a2
                                && IsPlausibleEngineGlobal(a1, baseAddr) && IsPlausibleEngineGlobal(a2, baseAddr)
                                && (a1 > a2 ? a1 - a2 : a2 - a1) <= 8)
                            {
                                bool a1Zeroed = HasZeroStoreInRange(img, Math.Max(0, k - 0x200), k, a1);
                                bool a2Zeroed = HasZeroStoreInRange(img, Math.Max(0, k - 0x200), k, a2);
                                p.HostTickCountAddr = (a1Zeroed && !a2Zeroed) ? a2 : a1;
                                break;
                            }
                        }
                        if (p.HostTickCountAddr != 0) break;
                    }
                }
                if (p.HostTickCountAddr != 0) break;
            }
        }
    }

    public static bool TryReadSnapshot(int pid, SourceEnginePointers p, out SourceGameSnapshot snapshot)
    {
        snapshot = default;
        if (p == null || !p.IsUsable) return false;

        if (!TryReadInt32(pid, p.SignOnStateAddr, out int signonRaw))
            return false;

        int serverStateRaw = p.ServerStateAddr != 0 && TryReadInt32(pid, p.ServerStateAddr, out int s) ? s : (int)SourceServerState.Active;
        int hostStateRaw = (int)SourceHostState.Run;
        if (p.HostStateAddr != 0)
        {
            Span<byte> hsBuf = stackalloc byte[8];
            if (LinuxProcessMemory.ReadMemory(pid, p.HostStateAddr, hsBuf, out int hsRead) && hsRead >= 4)
            {
                int curHs = BitConverter.ToInt32(hsBuf[0..4]);
                int nextHs = hsRead >= 8 ? BitConverter.ToInt32(hsBuf[4..8]) : curHs;
                // Source Engine writes m_levelName/m_saveName and sets m_nextState before HostState_Frame advances m_currentState.
                // Exposing pending transition states widens the detection window so fast loads/restarts are never missed.
                hostStateRaw = (curHs == (int)SourceHostState.Run && nextHs >= 0 && nextHs <= (int)SourceHostState.Restart && nextHs != (int)SourceHostState.Run)
                    ? nextHs
                    : curHs;
            }
        }
        var hostState = (SourceHostState)hostStateRaw;

        string hostLevelName = string.Empty;
        string hostSaveName = string.Empty;
        if (hostState != SourceHostState.Run)
        {
            if (p.HostStateLevelNameAddr != 0
                && hostState is SourceHostState.NewGame or SourceHostState.ChangeLevelSP or SourceHostState.ChangeLevelMP or SourceHostState.Restart)
            {
                hostLevelName = NormalizeMapName(ReadAsciiZ(pid, p.HostStateLevelNameAddr, 128));
            }
            if (p.HostStateSaveNameAddr != 0 && hostState == SourceHostState.LoadGame)
            {
                hostSaveName = NormalizeSaveName(ReadAsciiZ(pid, p.HostStateSaveNameAddr, 128));
            }
        }

        string mapName = p.CurMapAddr != 0 ? ReadAsciiZ(pid, p.CurMapAddr, 128) : string.Empty;
        if (string.IsNullOrWhiteSpace(mapName) && p.ClientLevelNameAddr != 0)
        {
            mapName = NormalizeMapName(ReadAsciiZ(pid, p.ClientLevelNameAddr, 128));
        }
        else
        {
            mapName = NormalizeMapName(mapName);
        }

        string gameDir = p.GameDirAddr != 0 ? ExtractGameDirName(ReadAsciiZ(pid, p.GameDirAddr, 260)) : string.Empty;

        int tickCount = 0;
        if (p.ServerTickCountAddr != 0 && TryReadInt32(pid, p.ServerTickCountAddr, out int svTick))
        {
            tickCount = svTick;
        }
        else if (p.GlobalTickCountAddr != 0 && TryReadInt32(pid, p.GlobalTickCountAddr, out int gTick))
        {
            tickCount = gTick;
        }

        float curTime = p.CurTimeAddr != 0 && TryReadSingle(pid, p.CurTimeAddr, out float ct) ? ct : 0f;
        float ipt = 0.015f;
        if (p.IntervalPerTickAddr != 0 && TryReadSingle(pid, p.IntervalPerTickAddr, out float rIpt) && rIpt > 0.001f && rIpt < 0.25f)
        {
            ipt = rIpt;
        }
        else if (p.HostIntervalPerTickAddr != 0 && TryReadSingle(pid, p.HostIntervalPerTickAddr, out float hIpt) && hIpt > 0.001f && hIpt < 0.25f)
        {
            ipt = hIpt;
        }

        float px = 0f, py = 0f, pz = 0f;
        bool hasPos = false;
        if (p.PlayerPosAddr != 0)
        {
            Span<byte> posBuf = stackalloc byte[12];
            if (LinuxProcessMemory.ReadMemory(pid, p.PlayerPosAddr, posBuf, out int n) && n == 12)
            {
                px = BitConverter.ToSingle(posBuf[0..4]);
                py = BitConverter.ToSingle(posBuf[4..8]);
                pz = BitConverter.ToSingle(posBuf[8..12]);
                hasPos = float.IsFinite(px) && float.IsFinite(py) && float.IsFinite(pz);
            }
        }

        int hostTickCount = 0;
        bool hasHostTickCount = p.HostTickCountAddr != 0 && TryReadInt32(pid, p.HostTickCountAddr, out hostTickCount);

        bool hasPlayerState = false;
        bool hasActiveWeapon = false;
        int playerHealth = 100;
        byte playerLifeState = 0;
        bool inVehicle = false;
        int observerMode = 0;

        if (p.HasClientPlayerState && TryReadUInt32(pid, p.ClientLocalPlayerPtrAddr, out uint playerPtr) && playerPtr >= 0x00010000u)
        {
            if (TryReadUInt32(pid, (ulong)playerPtr + (ulong)p.ActiveWeaponOffset, out uint weaponHandle))
            {
                hasPlayerState = true;
                hasActiveWeapon = weaponHandle != 0u && weaponHandle != 0xFFFFFFFFu;

                if (p.HealthOffset >= 0 && TryReadInt32(pid, (ulong)playerPtr + (ulong)p.HealthOffset, out int hp))
                {
                    playerHealth = hp;
                }

                if (p.LifeStateOffset >= 0 && TryReadByte(pid, (ulong)playerPtr + (ulong)p.LifeStateOffset, out byte ls))
                {
                    playerLifeState = ls;
                }

                if (p.VehicleOffset >= 0 && TryReadUInt32(pid, (ulong)playerPtr + (ulong)p.VehicleOffset, out uint vehHandle))
                {
                    inVehicle = vehHandle != 0u && vehHandle != 0xFFFFFFFFu;
                }

                if (p.ObserverModeOffset >= 0 && TryReadInt32(pid, (ulong)playerPtr + (ulong)p.ObserverModeOffset, out int obs))
                {
                    observerMode = obs;
                }
            }
        }

        bool hasEventQueue = p.HasEventQueue;
        float hl2EndOutputFireTime = 0f;
        if (hasEventQueue
            && string.Equals(mapName, "d3_breen_01", StringComparison.OrdinalIgnoreCase)
            && (SourceSignOnState)signonRaw == SourceSignOnState.Full)
        {
            hl2EndOutputFireTime = QueryEventQueueFireTime(pid, p.EventQueueHeadPtrAddr, "sprite_end_final_explosion_1", "ShowSprite");
        }

        snapshot = new SourceGameSnapshot(
            mapName,
            gameDir,
            (SourceSignOnState)signonRaw,
            (SourceServerState)serverStateRaw,
            hostState,
            tickCount,
            curTime,
            ipt,
            px,
            py,
            pz,
            hasPos,
            hostLevelName,
            hostSaveName,
            hostTickCount,
            hasHostTickCount,
            hasPlayerState,
            hasActiveWeapon,
            playerHealth,
            playerLifeState,
            inVehicle,
            observerMode,
            hasEventQueue,
            hl2EndOutputFireTime);
        return true;
    }

    /// <summary>
    /// Walks Source Engine's server-side CEventQueue linked list (EventQueuePrioritizedEvent_t)
    /// and returns m_flFireTime for the first matching (target, input) entry, or 0f if not queued.
    /// Exact equivalent of Windows SourceSplit's GameEngine.GetOutputFireTime().
    /// </summary>
    private static float QueryEventQueueFireTime(int pid, ulong eventQueueHeadPtrAddr, string targetName, string targetInput)
    {
        if (eventQueueHeadPtrAddr == 0 || !TryReadUInt32(pid, eventQueueHeadPtrAddr, out uint node))
            return 0f;

        Span<byte> evBuf = stackalloc byte[0x34];
        HashSet<uint> visited = null;
        for (int steps = 0; steps < 128 && node >= 0x00010000u; steps++)
        {
            if (steps > 0)
            {
                visited ??= new HashSet<uint>();
                if (!visited.Add(node))
                    break;
            }

            if (!LinuxProcessMemory.ReadMemory(pid, node, evBuf, out int n) || n < 0x34)
                break;

            float fireTime = BitConverter.ToSingle(evBuf[0..4]);
            uint targetPtr = BitConverter.ToUInt32(evBuf[4..8]);
            uint inputPtr = BitConverter.ToUInt32(evBuf[8..12]);
            uint nextPtr = BitConverter.ToUInt32(evBuf[0x30..0x34]);

            if (fireTime > 0f && float.IsFinite(fireTime) && targetPtr >= 0x00010000u && inputPtr >= 0x00010000u)
            {
                string tgt = ReadAsciiZ(pid, targetPtr, 64);
                if (string.Equals(tgt, targetName, StringComparison.OrdinalIgnoreCase))
                {
                    string inp = ReadAsciiZ(pid, inputPtr, 48);
                    if (string.Equals(inp, targetInput, StringComparison.OrdinalIgnoreCase))
                    {
                        return fireTime;
                    }
                }
            }

            node = nextPtr;
        }

        return 0f;
    }

    public static string NormalizeSaveName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim().Replace('\\', '/');
        int slash = s.LastIndexOf('/');
        if (slash >= 0) s = s[(slash + 1)..];
        if (s.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s.ToLowerInvariant();
    }

    public static string NormalizeMapName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim().Replace('\\', '/');
        if (s.StartsWith("maps/", StringComparison.OrdinalIgnoreCase))
            s = s[5..];
        if (s.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s.ToLowerInvariant();
    }

    private static string ExtractGameDirName(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string trimmed = path.Trim().TrimEnd('/', '\\');
        int idx = trimmed.LastIndexOfAny(['/', '\\']);
        return (idx >= 0 ? trimmed[(idx + 1)..] : trimmed).ToLowerInvariant();
    }

    private static bool TryReadInt32(int pid, ulong addr, out int value)
    {
        value = 0;
        Span<byte> buf = stackalloc byte[4];
        if (!LinuxProcessMemory.ReadMemory(pid, addr, buf, out int n) || n != 4) return false;
        value = BitConverter.ToInt32(buf);
        return true;
    }

    private static bool TryReadUInt32(int pid, ulong addr, out uint value)
    {
        value = 0;
        Span<byte> buf = stackalloc byte[4];
        if (!LinuxProcessMemory.ReadMemory(pid, addr, buf, out int n) || n != 4) return false;
        value = BitConverter.ToUInt32(buf);
        return true;
    }

    private static bool TryReadByte(int pid, ulong addr, out byte value)
    {
        value = 0;
        Span<byte> buf = stackalloc byte[1];
        if (!LinuxProcessMemory.ReadMemory(pid, addr, buf, out int n) || n != 1) return false;
        value = buf[0];
        return true;
    }

    private static bool TryReadSingle(int pid, ulong addr, out float value)
    {
        value = 0f;
        Span<byte> buf = stackalloc byte[4];
        if (!LinuxProcessMemory.ReadMemory(pid, addr, buf, out int n) || n != 4) return false;
        value = BitConverter.ToSingle(buf);
        return true;
    }

    private static string ReadAsciiZ(int pid, ulong addr, int maxLen)
    {
        byte[] buf = new byte[maxLen];
        if (!LinuxProcessMemory.ReadMemory(pid, addr, buf, out int n) || n <= 0)
            return string.Empty;
        int end = Array.IndexOf(buf, (byte)0, 0, n);
        if (end < 0) end = n;
        return Encoding.UTF8.GetString(buf, 0, end);
    }

    private static bool TryFindStringVa(byte[] image, ulong baseAddr, string text, out uint va)
    {
        va = 0;
        byte[] needle = Encoding.ASCII.GetBytes(text + "\0");
        int idx = image.AsSpan().IndexOf(needle);
        if (idx < 0) return false;
        va = unchecked((uint)(baseAddr + (ulong)idx));
        return true;
    }

    private static List<int> FindAllUInt32(byte[] image, uint value)
    {
        var results = new List<int>();
        Span<byte> needle = stackalloc byte[4];
        BitConverter.TryWriteBytes(needle, value);

        ReadOnlySpan<byte> span = image;
        int offset = 0;
        while (offset <= span.Length - 4)
        {
            int found = span[offset..].IndexOf(needle);
            if (found < 0) break;
            results.Add(offset + found);
            offset += found + 1;
        }
        return results;
    }

    private static uint ReadU32(byte[] data, int offset)
        => BitConverter.ToUInt32(data, offset);

    private static bool IsPlausibleEngineGlobal(uint candidate, ulong engineBase)
    {
        // ELF .bss extends up to ~16 MB past file-backed image; PE .data/.bss is within SizeOfImage (~32 MB max)
        return candidate >= engineBase && candidate < engineBase + 0x02000000UL;
    }
}
