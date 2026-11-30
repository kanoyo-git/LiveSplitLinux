using System;
using System.IO;
using System.Text;

namespace LiveSplit.Linux.Native.Process;

/// <summary>
/// Finds the address of an exported (dynamic) symbol in a module of another process:
/// ELF shared objects through <c>.dynsym</c> of the file on disk, PE DLLs (Proton / Wine) through the export
/// directory in the process's memory. The Linux counterpart of <c>GetProcAddress</c> on a remote module.
/// </summary>
public static class ExportSymbolResolver
{
    private const uint SHT_DYNSYM = 11;
    private const uint PT_LOAD = 1;

    /// <summary>Address of <paramref name="symbol"/> exported by <paramref name="module"/> in process <paramref name="pid"/>.</summary>
    public static bool TryResolveExport(int pid, LinuxModuleInfo module, string symbol, out ulong address)
    {
        address = 0;
        if (module == null || string.IsNullOrEmpty(symbol))
            return false;

        ulong baseAddress = (ulong)module.BaseAddress.ToInt64();
        if (module.IsPeModule)
            return TryResolvePeExport(pid, baseAddress, symbol, out address);

        if (string.IsNullOrEmpty(module.FileName) || !TryFindElfExport(module.FileName, symbol, out ulong value, out ulong firstLoadVaddr))
            return false;

        // The lowest mapping of the file corresponds to its first PT_LOAD segment, page aligned.
        address = baseAddress + value - (firstLoadVaddr & ~0xFFFUL);
        return true;
    }

    /// <summary>
    /// <c>st_value</c> of a defined dynamic symbol of an ELF file, and the virtual address of its first PT_LOAD segment
    /// (the load bias is <c>base - (firstLoadVaddr &amp; ~0xFFF)</c>).
    /// </summary>
    public static bool TryFindElfExport(string filePath, string symbol, out ulong value, out ulong firstLoadVaddr)
    {
        value = 0;
        firstLoadVaddr = 0;
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream);

            byte[] ident = reader.ReadBytes(16);
            if (ident.Length < 16 || ident[0] != 0x7F || ident[1] != (byte)'E' || ident[2] != (byte)'L' || ident[3] != (byte)'F')
                return false;
            bool is64 = ident[4] == 2;
            if (ident[4] is not (1 or 2) || ident[5] != 1) // little-endian only (x86 / x86-64)
                return false;

            ulong phoff, shoff;
            ushort phentsize, phnum, shentsize, shnum;
            if (is64)
            {
                stream.Position = 0x20; phoff = reader.ReadUInt64(); shoff = reader.ReadUInt64();
                stream.Position = 0x36; phentsize = reader.ReadUInt16(); phnum = reader.ReadUInt16();
                shentsize = reader.ReadUInt16(); shnum = reader.ReadUInt16();
            }
            else
            {
                stream.Position = 0x1C; phoff = reader.ReadUInt32(); shoff = reader.ReadUInt32();
                stream.Position = 0x2A; phentsize = reader.ReadUInt16(); phnum = reader.ReadUInt16();
                shentsize = reader.ReadUInt16(); shnum = reader.ReadUInt16();
            }

            bool haveLoad = false;
            for (int i = 0; i < phnum && !haveLoad; i++)
            {
                stream.Position = (long)phoff + (long)i * phentsize;
                uint type = reader.ReadUInt32();
                if (type != PT_LOAD) continue;
                if (is64) { stream.Position += 4 + 8; firstLoadVaddr = reader.ReadUInt64(); }
                else { stream.Position += 4; firstLoadVaddr = reader.ReadUInt32(); }
                haveLoad = true;
            }
            if (!haveLoad || shoff == 0 || shnum == 0)
                return false;

            for (int i = 0; i < shnum; i++)
            {
                ReadSection(reader, shoff, shentsize, i, is64, out uint shType, out ulong symOff, out ulong symSize, out uint link, out ulong entSize);
                if (shType != SHT_DYNSYM || link >= shnum)
                    continue;
                ReadSection(reader, shoff, shentsize, (int)link, is64, out _, out ulong strOff, out ulong strSize, out _, out _);
                if (entSize == 0) entSize = is64 ? 24UL : 16UL;

                byte[] wanted = Encoding.ASCII.GetBytes(symbol);
                ulong count = symSize / entSize;
                for (ulong s = 1; s < count; s++)
                {
                    stream.Position = (long)(symOff + s * entSize);
                    uint nameOff;
                    ulong symValue;
                    ushort shndx;
                    if (is64)
                    {
                        nameOff = reader.ReadUInt32(); reader.ReadByte(); reader.ReadByte();
                        shndx = reader.ReadUInt16(); symValue = reader.ReadUInt64();
                    }
                    else
                    {
                        nameOff = reader.ReadUInt32(); symValue = reader.ReadUInt32();
                        reader.ReadUInt32(); reader.ReadByte(); reader.ReadByte(); shndx = reader.ReadUInt16();
                    }
                    if (shndx == 0 || nameOff >= strSize || !NameMatches(stream, reader, strOff + nameOff, wanted))
                        continue;
                    value = symValue;
                    return true;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>Address of a named export of a PE module mapped at <paramref name="baseAddress"/> in process <paramref name="pid"/>.</summary>
    public static bool TryResolvePeExport(int pid, ulong baseAddress, string symbol, out ulong address)
    {
        address = 0;
        byte[] header = new byte[4096];
        if (!LinuxProcessMemory.ReadMemory(pid, baseAddress, header, out int headerRead) || headerRead < 0x200)
            return false;
        if (!PeElfParsers.TryParsePeHeader(header.AsSpan(0, headerRead), out PeImageInfo pe)
            || pe.ExportDirRva == 0 || pe.ExportDirSize < 40 || pe.ExportDirRva >= pe.SizeOfImage)
            return false;

        Span<byte> dir = stackalloc byte[40];
        if (!LinuxProcessMemory.ReadMemory(pid, baseAddress + pe.ExportDirRva, dir, out int dirRead) || dirRead < 40)
            return false;
        uint numberOfFunctions = BitConverter.ToUInt32(dir.Slice(20, 4));
        uint numberOfNames = BitConverter.ToUInt32(dir.Slice(24, 4));
        uint functionsRva = BitConverter.ToUInt32(dir.Slice(28, 4));
        uint namesRva = BitConverter.ToUInt32(dir.Slice(32, 4));
        uint ordinalsRva = BitConverter.ToUInt32(dir.Slice(36, 4));
        if (numberOfNames == 0 || numberOfNames > 65536 || numberOfFunctions > 65536)
            return false;

        byte[] names = new byte[numberOfNames * 4];
        byte[] ordinals = new byte[numberOfNames * 2];
        if (!LinuxProcessMemory.ReadMemory(pid, baseAddress + namesRva, names, out int namesRead) || namesRead < names.Length
            || !LinuxProcessMemory.ReadMemory(pid, baseAddress + ordinalsRva, ordinals, out int ordRead) || ordRead < ordinals.Length)
            return false;

        byte[] wanted = Encoding.ASCII.GetBytes(symbol);
        byte[] nameBuf = new byte[wanted.Length + 1];
        for (int i = 0; i < numberOfNames; i++)
        {
            uint nameRva = BitConverter.ToUInt32(names, i * 4);
            if (nameRva == 0 || nameRva >= pe.SizeOfImage)
                continue;
            if (!LinuxProcessMemory.ReadMemory(pid, baseAddress + nameRva, nameBuf, out int read) || read < nameBuf.Length)
                continue;
            if (nameBuf[wanted.Length] != 0 || !nameBuf.AsSpan(0, wanted.Length).SequenceEqual(wanted))
                continue;

            ushort ordinal = BitConverter.ToUInt16(ordinals, i * 2);
            if (ordinal >= numberOfFunctions)
                return false;
            byte[] rvaBuf = new byte[4];
            if (!LinuxProcessMemory.ReadMemory(pid, baseAddress + functionsRva + (ulong)ordinal * 4, rvaBuf, out int rvaRead) || rvaRead < 4)
                return false;
            uint rva = BitConverter.ToUInt32(rvaBuf, 0);
            // A forwarder points back into the export directory: it names another DLL's export, not data here.
            if (rva == 0 || rva >= pe.SizeOfImage || (rva >= pe.ExportDirRva && rva < pe.ExportDirRva + pe.ExportDirSize))
                return false;
            address = baseAddress + rva;
            return true;
        }
        return false;
    }

    private static void ReadSection(BinaryReader reader, ulong shoff, ushort shentsize, int index, bool is64,
        out uint type, out ulong offset, out ulong size, out uint link, out ulong entSize)
    {
        reader.BaseStream.Position = (long)shoff + (long)index * shentsize;
        reader.ReadUInt32(); // sh_name
        type = reader.ReadUInt32();
        if (is64)
        {
            reader.ReadUInt64(); reader.ReadUInt64(); // flags, addr
            offset = reader.ReadUInt64(); size = reader.ReadUInt64();
            link = reader.ReadUInt32(); reader.ReadUInt32(); reader.ReadUInt64();
            entSize = reader.ReadUInt64();
        }
        else
        {
            reader.ReadUInt32(); reader.ReadUInt32(); // flags, addr
            offset = reader.ReadUInt32(); size = reader.ReadUInt32();
            link = reader.ReadUInt32(); reader.ReadUInt32(); reader.ReadUInt32();
            entSize = reader.ReadUInt32();
        }
    }

    private static bool NameMatches(Stream stream, BinaryReader reader, ulong offset, byte[] wanted)
    {
        stream.Position = (long)offset;
        byte[] got = reader.ReadBytes(wanted.Length + 1);
        return got.Length == wanted.Length + 1 && got[wanted.Length] == 0 && got.AsSpan(0, wanted.Length).SequenceEqual(wanted);
    }
}
