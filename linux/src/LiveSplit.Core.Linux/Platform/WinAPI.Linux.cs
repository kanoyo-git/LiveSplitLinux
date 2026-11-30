using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using LiveSplit.Linux.Native.Process;

using SizeT = System.UIntPtr;

namespace LiveSplit.ComponentUtil;

public enum MemPageState : uint
{
    MEM_COMMIT = 0x1000,
    MEM_RESERVE = 0x2000,
    MEM_FREE = 0x10000,
}

public enum MemPageType : uint
{
    MEM_PRIVATE = 0x20000,
    MEM_MAPPED = 0x40000,
    MEM_IMAGE = 0x1000000
}

[Flags]
public enum MemPageProtect : uint
{
    PAGE_NOACCESS = 0x01,
    PAGE_READONLY = 0x02,
    PAGE_READWRITE = 0x04,
    PAGE_WRITECOPY = 0x08,
    PAGE_EXECUTE = 0x10,
    PAGE_EXECUTE_READ = 0x20,
    PAGE_EXECUTE_READWRITE = 0x40,
    PAGE_EXECUTE_WRITECOPY = 0x80,
    PAGE_GUARD = 0x100,
    PAGE_NOCACHE = 0x200,
    PAGE_WRITECOMBINE = 0x400,
}

[StructLayout(LayoutKind.Sequential)]
public struct MemoryBasicInformation
{
    public IntPtr BaseAddress;
    public IntPtr AllocationBase;
    public MemPageProtect AllocationProtect;
    public SizeT RegionSize;
    public MemPageState State;
    public MemPageProtect Protect;
    public MemPageType Type;
}

/// <summary>
/// Linux compatibility facade for WinAPI so third-party C# components and auto-splitters
/// referencing LiveSplit.ComponentUtil.WinAPI compile and work on Linux.
/// </summary>
public static class WinAPI
{
    private static readonly ConcurrentDictionary<IntPtr, int> HandleToPid = new();

    internal static void RegisterHandle(IntPtr handle, int pid)
    {
        if (handle != IntPtr.Zero && pid > 0) HandleToPid[handle] = pid;
    }

    private static int ResolvePid(IntPtr hProcess)
    {
        if (HandleToPid.TryGetValue(hProcess, out int pid)) return pid;
        long raw = hProcess.ToInt64();
        return raw is > 0 and <= int.MaxValue ? (int)raw : -1;
    }

    public static bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, [Out] byte[] lpBuffer, SizeT nSize, out SizeT lpNumberOfBytesRead)
    {
        lpNumberOfBytesRead = SizeT.Zero;
        int pid = ResolvePid(hProcess);
        if (pid <= 0 || lpBuffer == null) return false;
        int count = (int)Math.Min((ulong)nSize, (ulong)lpBuffer.Length);
        if (LinuxProcessMemory.ReadMemory(pid, unchecked((ulong)lpBaseAddress.ToInt64()), lpBuffer.AsSpan(0, count), out int read))
        {
            lpNumberOfBytesRead = (SizeT)read;
            return true;
        }
        lpNumberOfBytesRead = (SizeT)read;
        return false;
    }

    public static bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, SizeT nSize, out SizeT lpNumberOfBytesWritten)
    {
        lpNumberOfBytesWritten = SizeT.Zero;
        int pid = ResolvePid(hProcess);
        if (pid <= 0 || lpBuffer == null) return false;
        int count = (int)Math.Min((ulong)nSize, (ulong)lpBuffer.Length);
        if (LinuxProcessMemory.WriteMemory(pid, unchecked((ulong)lpBaseAddress.ToInt64()), lpBuffer.AsSpan(0, count), out int written))
        {
            lpNumberOfBytesWritten = (SizeT)written;
            return true;
        }
        return false;
    }

    public static bool IsWow64Process(IntPtr hProcess, out bool wow64Process)
    {
        int pid = ResolvePid(hProcess);
        if (pid <= 0) { wow64Process = false; return false; }
        bool is64 = LinuxModuleEnumerator.IsProcess64Bit(pid);
        wow64Process = Environment.Is64BitOperatingSystem && !is64;
        return true;
    }

    public static SizeT VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MemoryBasicInformation lpBuffer, SizeT dwLength)
    {
        lpBuffer = default;
        int pid = ResolvePid(hProcess);
        if (pid <= 0) return SizeT.Zero;
        ulong addr = unchecked((ulong)lpAddress.ToInt64());
        var maps = LinuxProcessMemory.ReadMemoryMaps(pid);
        foreach (var r in maps)
        {
            if (r.EndAddress > addr)
            {
                ulong baseAddr = addr >= r.StartAddress ? addr : r.StartAddress;
                lpBuffer = new MemoryBasicInformation
                {
                    BaseAddress = unchecked((IntPtr)baseAddr),
                    AllocationBase = unchecked((IntPtr)r.StartAddress),
                    AllocationProtect = (MemPageProtect)r.ToWin32Protect(),
                    Protect = (MemPageProtect)r.ToWin32Protect(),
                    RegionSize = (SizeT)(r.EndAddress - baseAddr),
                    State = MemPageState.MEM_COMMIT,
                    Type = (MemPageType)r.ToWin32Type()
                };
                return (SizeT)Marshal.SizeOf<MemoryBasicInformation>();
            }
        }
        return SizeT.Zero;
    }

    public static IntPtr NtSuspendProcess(IntPtr hProcess)
    {
        int pid = ResolvePid(hProcess);
        if (pid > 0) LinuxProcessMemory.SuspendProcess(pid);
        return IntPtr.Zero;
    }

    public static IntPtr NtResumeProcess(IntPtr hProcess)
    {
        int pid = ResolvePid(hProcess);
        if (pid > 0) LinuxProcessMemory.ResumeProcess(pid);
        return IntPtr.Zero;
    }

    public static bool EnumProcessModulesEx(IntPtr hProcess, IntPtr[] lphModule, uint cb, out uint lpcbNeeded, uint dwFilterFlag)
    {
        lpcbNeeded = 0;
        return false;
    }

    public static uint GetModuleFileNameExW(IntPtr hProcess, IntPtr hModule, StringBuilder lpBaseName, uint nSize) => 0;
    public static bool GetModuleInformation(IntPtr hProcess, IntPtr hModule, out MODULEINFO lpmodinfo, uint cb) { lpmodinfo = default; return false; }
    public static uint GetModuleBaseNameW(IntPtr hProcess, IntPtr hModule, StringBuilder lpBaseName, uint nSize) => 0;
    public static IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, SizeT dwSize, uint flAllocationType, MemPageProtect flProtect) => IntPtr.Zero;
    public static bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, SizeT dwSize, uint dwFreeType) => false;
    public static bool VirtualProtectEx(IntPtr hProcess, IntPtr lpAddress, SizeT dwSize, MemPageProtect flNewProtect, out MemPageProtect lpflOldProtect) { lpflOldProtect = flNewProtect; return false; }
    public static IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, SizeT dwStackSize, IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out IntPtr lpThreadId) { lpThreadId = IntPtr.Zero; return IntPtr.Zero; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MODULEINFO
    {
        public IntPtr lpBaseOfDll;
        public uint SizeOfImage;
        public IntPtr EntryPoint;
    }
}
