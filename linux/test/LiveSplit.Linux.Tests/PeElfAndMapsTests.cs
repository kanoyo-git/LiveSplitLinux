using LiveSplit.Linux.Native.Process;
using System;
using Xunit;

namespace LiveSplit.Linux.Tests;

public class PeElfAndMapsTests
{
    [Fact]
    public void TryParsePeHeader_ParsesPe32_32BitWoW64Correctly()
    {
        byte[] hdr = new byte[512];
        // DOS header: "MZ"
        hdr[0] = (byte)'M'; hdr[1] = (byte)'Z';
        int lfanew = 0x80;
        BitConverter.TryWriteBytes(hdr.AsSpan(0x3C), lfanew);

        // PE\0\0
        hdr[lfanew] = (byte)'P'; hdr[lfanew + 1] = (byte)'E';
        // Machine = i386 (0x014C)
        BitConverter.TryWriteBytes(hdr.AsSpan(lfanew + 4), (ushort)0x014C);
        // SizeOfOptionalHeader = 0xE0
        BitConverter.TryWriteBytes(hdr.AsSpan(lfanew + 20), (ushort)0xE0);

        int opt = lfanew + 24;
        // Optional header magic = PE32 (0x010B)
        BitConverter.TryWriteBytes(hdr.AsSpan(opt), (ushort)0x010B);
        // AddressOfEntryPoint
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x10), 0x00012340u);
        // SizeOfImage
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x38), 0x00450000u);
        // Export dir RVA & size at opt + 0x60
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x60), 0x00020000u);
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x64), 0x00000100u);

        Assert.True(PeElfParsers.TryParsePeHeader(hdr, out PeImageInfo pe));
        Assert.False(pe.Is64Bit);
        Assert.Equal((ushort)0x014C, pe.Machine);
        Assert.Equal(0x00450000u, pe.SizeOfImage);
        Assert.Equal(0x00012340u, pe.AddressOfEntryPoint);
        Assert.Equal(0x00020000u, pe.ExportDirRva);
    }

    [Fact]
    public void TryParsePeHeader_ParsesPe32Plus_64BitProtonGameCorrectly()
    {
        byte[] hdr = new byte[512];
        hdr[0] = (byte)'M'; hdr[1] = (byte)'Z';
        int lfanew = 0x80;
        BitConverter.TryWriteBytes(hdr.AsSpan(0x3C), lfanew);

        hdr[lfanew] = (byte)'P'; hdr[lfanew + 1] = (byte)'E';
        // Machine = AMD64 (0x8664)
        BitConverter.TryWriteBytes(hdr.AsSpan(lfanew + 4), (ushort)0x8664);
        BitConverter.TryWriteBytes(hdr.AsSpan(lfanew + 20), (ushort)0xF0);

        int opt = lfanew + 24;
        // Optional header magic = PE32+ (0x020B)
        BitConverter.TryWriteBytes(hdr.AsSpan(opt), (ushort)0x020B);
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x10), 0x00056780u);
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x38), 0x01A20000u);
        // Export dir RVA & size at opt + 0x70
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x70), 0x00100000u);
        BitConverter.TryWriteBytes(hdr.AsSpan(opt + 0x74), 0x00000200u);

        Assert.True(PeElfParsers.TryParsePeHeader(hdr, out PeImageInfo pe));
        Assert.True(pe.Is64Bit);
        Assert.Equal((ushort)0x8664, pe.Machine);
        Assert.Equal(0x01A20000u, pe.SizeOfImage);
        Assert.Equal(0x00056780u, pe.AddressOfEntryPoint);
        Assert.Equal(0x00100000u, pe.ExportDirRva);
    }

    [Fact]
    public void TryParseElfHeader_DistinguishesElf32AndElf64()
    {
        byte[] elf64 = new byte[64];
        elf64[0] = 0x7F; elf64[1] = (byte)'E'; elf64[2] = (byte)'L'; elf64[3] = (byte)'F';
        elf64[4] = 2; // ELFCLASS64
        BitConverter.TryWriteBytes(elf64.AsSpan(16), (ushort)3); // ET_DYN
        BitConverter.TryWriteBytes(elf64.AsSpan(24), 0x0000000000004050UL);

        Assert.True(PeElfParsers.TryParseElfHeader(elf64, out ElfImageInfo info64));
        Assert.True(info64.Is64Bit);
        Assert.Equal(0x4050UL, info64.EntryPoint);

        byte[] elf32 = new byte[52];
        elf32[0] = 0x7F; elf32[1] = (byte)'E'; elf32[2] = (byte)'L'; elf32[3] = (byte)'F';
        elf32[4] = 1; // ELFCLASS32
        BitConverter.TryWriteBytes(elf32.AsSpan(16), (ushort)2); // ET_EXEC
        BitConverter.TryWriteBytes(elf32.AsSpan(24), 0x08048100u);

        Assert.True(PeElfParsers.TryParseElfHeader(elf32, out ElfImageInfo info32));
        Assert.False(info32.Is64Bit);
        Assert.Equal(0x08048100UL, info32.EntryPoint);
    }

    [Fact]
    public void TryParseMapLine_HandlesSpacesDeletedAndAnonymous()
    {
        string protonLine = "140000000-1402a5000 r-xp 00001000 00:34 998123   /home/user/.steam/steam/steamapps/common/Hollow Knight/hollow_knight.exe";
        Assert.True(LinuxProcessMemory.TryParseMapLine(protonLine, out var r1));
        Assert.Equal(0x140000000UL, r1.StartAddress);
        Assert.Equal(0x1402a5000UL, r1.EndAddress);
        Assert.True(r1.Readable && r1.Executable && !r1.Writable);
        Assert.Equal(LinuxMemProtect.ExecuteRead, r1.ToWin32Protect());
        Assert.Equal(LinuxMemType.Image, r1.ToWin32Type());
        Assert.EndsWith("Hollow Knight/hollow_knight.exe", r1.PathName);

        string anonLine = "7f8b2c000000-7f8b2c021000 rw-p 00000000 00:00 0 ";
        Assert.True(LinuxProcessMemory.TryParseMapLine(anonLine, out var r2));
        Assert.Equal(LinuxMemProtect.ReadWrite, r2.ToWin32Protect());
        Assert.Equal(LinuxMemType.Private, r2.ToWin32Type());
        Assert.Equal(string.Empty, r2.PathName);

        string deletedLine = "00400000-00410000 r--p 00000000 08:01 12345 /tmp/test.dll (deleted)";
        Assert.True(LinuxProcessMemory.TryParseMapLine(deletedLine, out var r3));
        Assert.Equal("/tmp/test.dll", r3.PathName);
    }

    [Fact]
    public void ProcessDiscovery_MatchesProtonAndNativeLongNames()
    {
        var protonGame = new LinuxProcessInfo
        {
            Pid = 12345,
            Comm = "Hollow Knight.e", // 15-char Linux comm truncation!
            ExecutableName = "Hollow Knight.exe",
            WindowsExePath = @"Z:\home\user\Hollow Knight\Hollow Knight.exe",
            IsWineOrProton = true
        };

        Assert.True(LinuxProcessDiscovery.MatchesName(protonGame, "Hollow Knight", "Hollow Knight"));
        Assert.True(LinuxProcessDiscovery.MatchesName(protonGame, "Hollow Knight.exe", "Hollow Knight"));
        Assert.True(LinuxProcessDiscovery.MatchesName(protonGame, "hollow knight", "hollow knight"));

        var nativeGame = new LinuxProcessInfo
        {
            Pid = 23456,
            Comm = "Celeste.bin.x86", // 15-char truncation
            ExecutableName = "Celeste.bin.x86_64",
            LinuxExePath = "/home/user/Games/Celeste/Celeste.bin.x86_64",
            IsWineOrProton = false
        };

        Assert.True(LinuxProcessDiscovery.MatchesName(nativeGame, "Celeste", "Celeste"));
        Assert.True(LinuxProcessDiscovery.MatchesName(nativeGame, "Celeste.bin.x86_64", "Celeste.bin.x86_64"));
        Assert.True(LinuxProcessDiscovery.MatchesName(nativeGame, "Celeste.bin.x86", "Celeste.bin.x86"));

        Assert.True(LinuxProcessDiscovery.IsWineHelperExecutable("winedevice.exe"));
        Assert.False(LinuxProcessDiscovery.IsWineHelperExecutable("Hollow Knight.exe"));
    }
}
