using LiveSplit.ComponentUtil;
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace LiveSplit.Linux.Tests;

public class LiveLinuxProcessMemoryTests
{
    [Fact]
    public void CurrentNativeProcess_EnumeratesElfModulesAndMemoryPages()
    {
        using var proc = Process.GetCurrentProcess();

        var modules = proc.ModulesWow64Safe();
        Assert.NotEmpty(modules);

        var main = proc.MainModuleWow64Safe();
        Assert.NotEqual(IntPtr.Zero, main.BaseAddress);
        Assert.True(main.ModuleMemorySize > 0);
        Assert.False(string.IsNullOrWhiteSpace(main.ModuleName));
        Assert.True(proc.Is64Bit());

        var pages = proc.MemoryPages(all: true).ToList();
        Assert.NotEmpty(pages);
        Assert.Contains(pages, p => p.Type == MemPageType.MEM_PRIVATE && p.State == MemPageState.MEM_COMMIT);
    }

    [Fact]
    public unsafe void ProcessExtensions_ReadsWritesDeepPointersAndScansSignatures()
    {
        using var proc = Process.GetCurrentProcess();

        // Allocate unmanaged structs to simulate a live multi-level pointer chain in game memory
        IntPtr leafMem = Marshal.AllocHGlobal(64);
        IntPtr midPtrMem = Marshal.AllocHGlobal(16);
        IntPtr rootPtrMem = Marshal.AllocHGlobal(16);

        try
        {
            // Place values at leafMem + 0x10 (int) and leafMem + 0x20 (UTF-8 string)
            *(int*)(leafMem + 0x10) = 0x1337C0DE;
            byte[] strBytes = Encoding.UTF8.GetBytes("HollowKnight_Linux\0");
            Marshal.Copy(strBytes, 0, leafMem + 0x20, strBytes.Length);

            // midPtrMem + 0x08 -> leafMem
            *(IntPtr*)(midPtrMem + 0x08) = leafMem;
            // rootPtrMem + 0x00 -> midPtrMem
            *(IntPtr*)rootPtrMem = midPtrMem;

            // Direct ReadValue / ReadPointer / ReadString
            Assert.True(proc.ReadValue<int>(leafMem + 0x10, out int directVal));
            Assert.Equal(0x1337C0DE, directVal);

            Assert.True(proc.ReadString(leafMem + 0x20, ReadStringType.UTF8, 32, out string readStr));
            Assert.Equal("HollowKnight_Linux", readStr);

            // Multi-level DeepPointer dereference: *(*rootPtrMem + 0x08) + 0x10
            var dpInt = new DeepPointer(rootPtrMem, 0x08, 0x10);
            Assert.True(dpInt.Deref<int>(proc, out int derefVal));
            Assert.Equal(0x1337C0DE, derefVal);

            var dpStr = new DeepPointer(rootPtrMem, 0x08, 0x20);
            Assert.True(dpStr.DerefString(proc, ReadStringType.UTF8, 32, out string derefStr));
            Assert.Equal("HollowKnight_Linux", derefStr);

            // WriteValue back into memory & verify
            Assert.True(proc.WriteValue(leafMem + 0x10, unchecked((int)0xCAFEBABE)));
            Assert.Equal(unchecked((int)0xCAFEBABE), dpInt.Deref<int>(proc));

            // SignatureScanner with wildcard ??
            byte[] patternBuf = [0x90, 0x90, 0x48, 0x8B, 0x05, 0xAA, 0xBB, 0xCC, 0xDD, 0xC3];
            Marshal.Copy(patternBuf, 0, leafMem, patternBuf.Length);

            var scanner = new SignatureScanner(proc, leafMem, 64);
            var target = new SigScanTarget(2, "48 8B 05 ?? ?? ?? ?? C3");
            IntPtr found = scanner.Scan(target);
            Assert.Equal(leafMem + 2 + 2, found);
        }
        finally
        {
            Marshal.FreeHGlobal(leafMem);
            Marshal.FreeHGlobal(midPtrMem);
            Marshal.FreeHGlobal(rootPtrMem);
        }
    }
}
