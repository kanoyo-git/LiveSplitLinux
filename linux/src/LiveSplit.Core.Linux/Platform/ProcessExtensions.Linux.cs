using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using LiveSplit.Linux.Native.Process;

using SizeT = System.UIntPtr;

namespace LiveSplit.ComponentUtil;

public class ProcessModuleWow64Safe
{
    public IntPtr BaseAddress { get; set; }
    public IntPtr EntryPointAddress { get; set; }
    public string FileName { get; set; }
    public int ModuleMemorySize { get; set; }
    public string ModuleName { get; set; }
    public FileVersionInfo FileVersionInfo => !string.IsNullOrEmpty(FileName) && File.Exists(FileName)
        ? FileVersionInfo.GetVersionInfo(FileName)
        : null;

    public override string ToString() => ModuleName ?? base.ToString();
}

public enum ReadStringType
{
    AutoDetect,
    ASCII,
    UTF8,
    UTF16
}

public static class ExtensionMethods
{
    private sealed record CachedModules(DateTime FetchedAt, ProcessModuleWow64Safe[] Modules, bool Is64Bit);

    private static readonly ConcurrentDictionary<int, CachedModules> ModuleCache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(1.5);

    public static void ClearModuleCache() => ModuleCache.Clear();

    public static ProcessModuleWow64Safe MainModuleWow64Safe(this Process p)
    {
        var mods = p.ModulesWow64Safe();
        if (mods.Length == 0)
        {
            throw new InvalidOperationException($"No modules found for process PID {p.Id}.");
        }
        return mods[0];
    }

    public static ProcessModuleWow64Safe[] ModulesWow64Safe(this Process p)
    {
        if (p == null) throw new ArgumentNullException(nameof(p));

        if (ModuleCache.Count > 100)
        {
            ModuleCache.Clear();
        }

        int pid = p.Id;
        DateTime now = DateTime.UtcNow;

        if (ModuleCache.TryGetValue(pid, out var cached) && (now - cached.FetchedAt) < CacheTtl)
        {
            return cached.Modules;
        }

        var nativeMods = LinuxModuleEnumerator.EnumerateModules(pid);
        var mapped = new ProcessModuleWow64Safe[nativeMods.Length];
        for (int i = 0; i < nativeMods.Length; i++)
        {
            var m = nativeMods[i];
            mapped[i] = new ProcessModuleWow64Safe
            {
                BaseAddress = m.BaseAddress,
                EntryPointAddress = m.EntryPointAddress,
                FileName = m.FileName,
                ModuleMemorySize = m.ModuleMemorySize,
                ModuleName = m.ModuleName
            };
        }

        bool is64 = nativeMods.Length > 0 ? nativeMods[0].Is64Bit : LinuxModuleEnumerator.IsProcess64Bit(pid);
        ModuleCache[pid] = new CachedModules(now, mapped, is64);

        return mapped;
    }

    public static IEnumerable<MemoryBasicInformation> MemoryPages(this Process process, bool all = false)
    {
        if (process == null) yield break;

        var maps = LinuxProcessMemory.ReadMemoryMaps(process.Id);
        foreach (var r in maps)
        {
            if (r.Size == 0) continue;

            var type = (MemPageType)r.ToWin32Type();
            var protect = (MemPageProtect)r.ToWin32Protect();

            if (!all && !r.Readable)
                continue;

            if (!all && type != MemPageType.MEM_PRIVATE)
                continue;

            yield return new MemoryBasicInformation
            {
                BaseAddress = unchecked((IntPtr)r.StartAddress),
                AllocationBase = unchecked((IntPtr)r.StartAddress),
                AllocationProtect = protect,
                Protect = protect,
                RegionSize = (SizeT)r.Size,
                State = MemPageState.MEM_COMMIT,
                Type = type
            };
        }
    }

    public static bool Is64Bit(this Process process)
    {
        if (process == null) return Environment.Is64BitOperatingSystem;

        int pid = process.Id;
        if (ModuleCache.TryGetValue(pid, out var cached) && (DateTime.UtcNow - cached.FetchedAt) < CacheTtl)
        {
            return cached.Is64Bit;
        }

        return LinuxModuleEnumerator.IsProcess64Bit(pid);
    }

    public static bool ReadValue<T>(this Process process, IntPtr addr, out T val) where T : struct
    {
        Type type = typeof(T);
        type = type.IsEnum ? Enum.GetUnderlyingType(type) : type;

        val = default;
        if (!ReadValue(process, addr, type, out object val2))
        {
            return false;
        }

        val = (T)val2;
        return true;
    }

    public static bool ReadValue(Process process, IntPtr addr, Type type, out object val)
    {
        val = null;
        int size = type == typeof(bool) ? 1 : Marshal.SizeOf(type);
        if (!ReadBytes(process, addr, size, out byte[] bytes))
        {
            return false;
        }

        val = ResolveToType(bytes, type);
        return true;
    }

    public static bool ReadBytes(this Process process, IntPtr addr, int count, out byte[] val)
    {
        val = null;
        if (process == null || count < 0) return false;
        if (count == 0) { val = []; return true; }

        byte[] bytes = new byte[count];
        if (!LinuxProcessMemory.ReadMemory(process.Id, unchecked((ulong)addr.ToInt64()), bytes, out int read)
            || read != count)
        {
            return false;
        }

        val = bytes;
        return true;
    }

    public static bool ReadPointer(this Process process, IntPtr addr, out IntPtr val)
        => ReadPointer(process, addr, process.Is64Bit(), out val);

    public static bool ReadPointer(this Process process, IntPtr addr, bool is64Bit, out IntPtr val)
    {
        val = IntPtr.Zero;
        if (process == null) return false;

        Span<byte> bytes = stackalloc byte[is64Bit ? 8 : 4];
        if (!LinuxProcessMemory.ReadMemory(process.Id, unchecked((ulong)addr.ToInt64()), bytes, out int read)
            || read != bytes.Length)
        {
            return false;
        }

        val = is64Bit
            ? (IntPtr)BitConverter.ToInt64(bytes)
            : (IntPtr)BitConverter.ToUInt32(bytes);
        return true;
    }

    public static bool ReadString(this Process process, IntPtr addr, int numBytes, out string str)
        => ReadString(process, addr, ReadStringType.AutoDetect, numBytes, out str);

    public static bool ReadString(this Process process, IntPtr addr, ReadStringType type, int numBytes, out string str)
    {
        var sb = new StringBuilder(numBytes);
        if (!ReadString(process, addr, type, sb))
        {
            str = string.Empty;
            return false;
        }

        str = sb.ToString();
        return true;
    }

    public static bool ReadString(this Process process, IntPtr addr, StringBuilder sb)
        => ReadString(process, addr, ReadStringType.AutoDetect, sb);

    public static bool ReadString(this Process process, IntPtr addr, ReadStringType type, StringBuilder sb)
    {
        if (process == null || sb == null) return false;
        byte[] bytes = new byte[sb.Capacity];
        if (!LinuxProcessMemory.ReadMemory(process.Id, unchecked((ulong)addr.ToInt64()), bytes, out int read)
            || read != bytes.Length)
        {
            return false;
        }

        if (type == ReadStringType.AutoDetect)
        {
            if (read >= 2 && bytes[1] == 0)
                sb.Append(Encoding.Unicode.GetString(bytes));
            else
                sb.Append(Encoding.UTF8.GetString(bytes));
        }
        else if (type == ReadStringType.UTF8)
        {
            sb.Append(Encoding.UTF8.GetString(bytes));
        }
        else if (type == ReadStringType.UTF16)
        {
            sb.Append(Encoding.Unicode.GetString(bytes));
        }
        else
        {
            sb.Append(Encoding.ASCII.GetString(bytes));
        }

        for (int i = 0; i < sb.Length; i++)
        {
            if (sb[i] == '\0')
            {
                sb.Remove(i, sb.Length - i);
                break;
            }
        }

        return true;
    }

    public static T ReadValue<T>(this Process process, IntPtr addr, T default_ = default) where T : struct
        => process.ReadValue(addr, out T val) ? val : default_;

    public static byte[] ReadBytes(this Process process, IntPtr addr, int count)
        => process.ReadBytes(addr, count, out byte[] bytes) ? bytes : null;

    public static IntPtr ReadPointer(this Process process, IntPtr addr, IntPtr default_ = default)
        => process.ReadPointer(addr, out IntPtr ptr) ? ptr : default_;

    public static string ReadString(this Process process, IntPtr addr, int numBytes, string default_ = null)
        => process.ReadString(addr, numBytes, out string str) ? str : default_;

    public static string ReadString(this Process process, IntPtr addr, ReadStringType type, int numBytes, string default_ = null)
        => process.ReadString(addr, type, numBytes, out string str) ? str : default_;

    public static bool WriteValue<T>(this Process process, IntPtr addr, T obj) where T : struct
    {
        int size = Marshal.SizeOf(obj);
        byte[] arr = new byte[size];
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(obj, ptr, true);
            Marshal.Copy(ptr, arr, 0, size);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return process.WriteBytes(addr, arr);
    }

    public static bool WriteBytes(this Process process, IntPtr addr, byte[] bytes)
    {
        if (process == null || bytes == null) return false;
        return LinuxProcessMemory.WriteMemory(process.Id, unchecked((ulong)addr.ToInt64()), bytes, out int written)
            && written == bytes.Length;
    }

    public static bool WriteJumpInstruction(this Process process, IntPtr addr, IntPtr dest) => false;
    public static bool WriteCallInstruction(this Process process, IntPtr addr, IntPtr dest) => false;
    public static IntPtr WriteDetour(this Process process, IntPtr src, int overwrittenBytes, IntPtr dest)
        => throw new PlatformNotSupportedException("Remote code injection detours are not supported on Linux.");

    public static IntPtr AllocateMemory(this Process process, int size) => IntPtr.Zero;
    public static bool FreeMemory(this Process process, IntPtr addr) => false;
    public static bool VirtualProtect(this Process process, IntPtr addr, int size, MemPageProtect protect, out MemPageProtect oldProtect)
    {
        oldProtect = protect;
        return false;
    }
    public static bool VirtualProtect(this Process process, IntPtr addr, int size, MemPageProtect protect) => false;
    public static IntPtr CreateThread(this Process process, IntPtr startAddress, IntPtr parameter) => IntPtr.Zero;
    public static IntPtr CreateThread(this Process process, IntPtr startAddress) => IntPtr.Zero;

    public static void Suspend(this Process process)
    {
        if (process != null) LinuxProcessMemory.SuspendProcess(process.Id);
    }

    public static void Resume(this Process process)
    {
        if (process != null) LinuxProcessMemory.ResumeProcess(process.Id);
    }

    public static float ToFloatBits(this uint i) => BitConverter.ToSingle(BitConverter.GetBytes(i), 0);
    public static uint ToUInt32Bits(this float f) => BitConverter.ToUInt32(BitConverter.GetBytes(f), 0);
    public static bool BitEquals(this float f, float o) => ToUInt32Bits(f) == ToUInt32Bits(o);

    private static object ResolveToType(byte[] bytes, Type type)
    {
        if (type == typeof(int)) return BitConverter.ToInt32(bytes, 0);
        if (type == typeof(uint)) return BitConverter.ToUInt32(bytes, 0);
        if (type == typeof(long)) return BitConverter.ToInt64(bytes, 0);
        if (type == typeof(ulong)) return BitConverter.ToUInt64(bytes, 0);
        if (type == typeof(float)) return BitConverter.ToSingle(bytes, 0);
        if (type == typeof(double)) return BitConverter.ToDouble(bytes, 0);
        if (type == typeof(byte)) return bytes[0];
        if (type == typeof(sbyte)) return unchecked((sbyte)bytes[0]);
        if (type == typeof(bool)) return bytes is [not 0, ..];
        if (type == typeof(short)) return BitConverter.ToInt16(bytes, 0);
        if (type == typeof(ushort)) return BitConverter.ToUInt16(bytes, 0);

        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return Marshal.PtrToStructure(handle.AddrOfPinnedObject(), type);
        }
        finally
        {
            handle.Free();
        }
    }
}
