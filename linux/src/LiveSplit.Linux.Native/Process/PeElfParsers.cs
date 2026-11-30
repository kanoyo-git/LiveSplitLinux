using System;
using System.Text;

namespace LiveSplit.Linux.Native.Process;

public readonly record struct PeImageInfo(
    bool Is64Bit,
    ushort Machine,
    uint SizeOfImage,
    uint AddressOfEntryPoint,
    uint ExportDirRva,
    uint ExportDirSize);

public readonly record struct ElfImageInfo(
    bool Is64Bit,
    ushort Type,
    ulong EntryPoint,
    ulong MappedSpan);

public static class PeElfParsers
{
    public const ushort IMAGE_DOS_SIGNATURE = 0x5A4D; // "MZ"
    public const uint IMAGE_NT_SIGNATURE = 0x00004550; // "PE\0\0"
    public const ushort IMAGE_NT_OPTIONAL_HDR32_MAGIC = 0x010B;
    public const ushort IMAGE_NT_OPTIONAL_HDR64_MAGIC = 0x020B;

    /// <summary>
    /// Parses a Windows PE32 or PE32+ header directly from memory bytes (at least 4096 bytes recommended).
    /// Works identically for 64-bit PE32+ and 32-bit WoW64 PE32 games under Proton/Wine.
    /// </summary>
    public static bool TryParsePeHeader(ReadOnlySpan<byte> headerBytes, out PeImageInfo info)
    {
        info = default;
        if (headerBytes.Length < 0x80) return false;

        ushort dosMagic = BitConverter.ToUInt16(headerBytes[..2]);
        if (dosMagic != IMAGE_DOS_SIGNATURE) return false;

        int lfanew = BitConverter.ToInt32(headerBytes.Slice(0x3C, 4));
        if (lfanew < 0x40 || lfanew > headerBytes.Length - 0x78) return false;

        uint peSig = BitConverter.ToUInt32(headerBytes.Slice(lfanew, 4));
        if (peSig != IMAGE_NT_SIGNATURE) return false;

        int fileHeaderOff = lfanew + 4;
        ushort machine = BitConverter.ToUInt16(headerBytes.Slice(fileHeaderOff, 2));
        ushort sizeOfOpt = BitConverter.ToUInt16(headerBytes.Slice(fileHeaderOff + 16, 2));

        int optOff = fileHeaderOff + 20;
        if (sizeOfOpt < 0x60 || optOff + 0x60 > headerBytes.Length) return false;

        ushort optMagic = BitConverter.ToUInt16(headerBytes.Slice(optOff, 2));
        bool is64Bit;
        int exportDirOff;

        if (optMagic == IMAGE_NT_OPTIONAL_HDR32_MAGIC)
        {
            is64Bit = false;
            exportDirOff = optOff + 0x60; // DataDirectory[0] in PE32
        }
        else if (optMagic == IMAGE_NT_OPTIONAL_HDR64_MAGIC)
        {
            is64Bit = true;
            exportDirOff = optOff + 0x70; // DataDirectory[0] in PE32+
        }
        else
        {
            return false;
        }

        uint entryPointRva = BitConverter.ToUInt32(headerBytes.Slice(optOff + 0x10, 4));
        uint sizeOfImage = BitConverter.ToUInt32(headerBytes.Slice(optOff + 0x38, 4));

        if (sizeOfImage == 0 || sizeOfImage > 0x7FFFFFFF) return false;

        uint exportRva = 0, exportSize = 0;
        if (exportDirOff + 8 <= headerBytes.Length && exportDirOff - optOff + 8 <= sizeOfOpt)
        {
            exportRva = BitConverter.ToUInt32(headerBytes.Slice(exportDirOff, 4));
            exportSize = BitConverter.ToUInt32(headerBytes.Slice(exportDirOff + 4, 4));
        }

        info = new PeImageInfo(is64Bit, machine, sizeOfImage, entryPointRva, exportRva, exportSize);
        return true;
    }

    /// <summary>
    /// Reads the Export Directory module name (e.g. "UnityPlayer.dll") from a remote process's PE module.
    /// Useful for Wine/Proton DLLs mapped anonymously without a pathname in /proc/pid/maps.
    /// </summary>
    public static string TryReadPeExportModuleName(int pid, ulong baseAddress, PeImageInfo pe)
    {
        if (pe.ExportDirRva == 0 || pe.ExportDirSize < 40 || pe.ExportDirRva >= pe.SizeOfImage)
            return null;

        Span<byte> exportDir = stackalloc byte[40];
        if (!LinuxProcessMemory.ReadMemory(pid, baseAddress + pe.ExportDirRva, exportDir, out _))
            return null;

        uint nameRva = BitConverter.ToUInt32(exportDir.Slice(12, 4));
        if (nameRva == 0 || nameRva >= pe.SizeOfImage)
            return null;

        Span<byte> nameBuf = stackalloc byte[256];
        if (!LinuxProcessMemory.ReadMemory(pid, baseAddress + nameRva, nameBuf, out int read) || read == 0)
            return null;

        int nullIdx = nameBuf[..read].IndexOf((byte)0);
        int len = nullIdx >= 0 ? nullIdx : read;
        if (len <= 0 || len > 255) return null;

        string name = Encoding.ASCII.GetString(nameBuf[..len]);
        // Validate printable filename chars
        foreach (char c in name)
        {
            if (c < 0x20 || c > 0x7E) return null;
        }
        return name;
    }

    /// <summary>
    /// Parses an ELF32 or ELF64 header from memory bytes (at least 64 bytes).
    /// </summary>
    public static bool TryParseElfHeader(ReadOnlySpan<byte> headerBytes, out ElfImageInfo info)
    {
        info = default;
        if (headerBytes.Length < 52) return false;
        if (headerBytes[0] != 0x7F || headerBytes[1] != (byte)'E' || headerBytes[2] != (byte)'L' || headerBytes[3] != (byte)'F')
            return false;

        byte eiClass = headerBytes[4]; // 1 = 32-bit, 2 = 64-bit
        if (eiClass is not (1 or 2)) return false;

        bool is64Bit = eiClass == 2;
        if (is64Bit && headerBytes.Length < 64) return false;

        ushort eType = BitConverter.ToUInt16(headerBytes.Slice(16, 2));
        ulong entry = is64Bit
            ? BitConverter.ToUInt64(headerBytes.Slice(24, 8))
            : BitConverter.ToUInt32(headerBytes.Slice(24, 4));

        info = new ElfImageInfo(is64Bit, eType, entry, 0);
        return true;
    }
}
