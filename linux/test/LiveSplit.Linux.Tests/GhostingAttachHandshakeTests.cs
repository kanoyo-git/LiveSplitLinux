using LiveSplit.Linux.Native.Process;
using LiveSplit.SourceSplit.Linux;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace LiveSplit.Linux.Tests;

/// <summary>
/// Ghosting Mod: Renewed's LiveSplit attach handshake (game side: sp/src/game/shared/gh_livesplit_attach.h).
/// A stand-in game is built from C with the same 288-byte block exported from a "server.so"; SourceSplit's writer
/// finds it by name and writes it with process_vm_writev (a parent may write its child even with ptrace_scope 1),
/// and the stand-in reads its own block back through the game's seqlock rule and prints what it saw.
/// </summary>
public class GhostingAttachHandshakeTests
{
    private const string BlockC = """
        #include <stdint.h>
        #pragma pack(push, 1)
        struct GhLiveSplitAttach {
            uint32_t version, seq, lsPid, gamePid;
            uint64_t heartbeatMs;
            uint32_t flags, reserved;
            char component[32];
            char lsDir[224];
        };
        #pragma pack(pop)
        _Static_assert(sizeof(struct GhLiveSplitAttach) == 288, "layout");
        __attribute__((visibility("default"), aligned(8))) volatile struct GhLiveSplitAttach GhostingLiveSplitAttach = { 1 };
        int ghosting_server_dummy(void) { return 42; }
        /* The game reads its block from inside server.so, as the real server.so does (an executable referencing
           the variable directly would get a copy relocation and read its own copy instead). */
        const volatile struct GhLiveSplitAttach* ghosting_block(void) { return &GhostingLiveSplitAttach; }
        """;

    private const string MainC = """
        #include <stdint.h>
        #include <stdio.h>
        #include <string.h>
        #include <unistd.h>
        #pragma pack(push, 1)
        struct GhLiveSplitAttach {
            uint32_t version, seq, lsPid, gamePid;
            uint64_t heartbeatMs;
            uint32_t flags, reserved;
            char component[32];
            char lsDir[224];
        };
        #pragma pack(pop)
        const volatile struct GhLiveSplitAttach* ghosting_block(void);
        int ghosting_server_dummy(void);
        static int read_block(struct GhLiveSplitAttach* out) {
            const volatile struct GhLiveSplitAttach* b = ghosting_block();
            for (int i = 0; i < 4; ++i) {
                uint32_t before = b->seq;
                if (before & 1u) continue;
                __sync_synchronize();
                memcpy(out, (const void*)b, sizeof(*out));
                __sync_synchronize();
                if (b->seq == before) return 1;
            }
            return 0;
        }
        int main(void) {
            printf("ready %d %d\n", (int)getpid(), ghosting_server_dummy());
            fflush(stdout);
            struct GhLiveSplitAttach b;
            int waited = 0;
            while (!(read_block(&b) && b.heartbeatMs) && waited++ < 1000) usleep(10000);
            printf("attached %u %u %u %llu %u %s|%s\n", b.version, b.lsPid, b.gamePid, (unsigned long long)b.heartbeatMs,
                b.flags, b.component, b.lsDir);
            fflush(stdout);
            waited = 0;
            while (!(read_block(&b) && !b.heartbeatMs) && waited++ < 1000) usleep(10000);
            printf("released %llu\n", (unsigned long long)b.heartbeatMs);
            fflush(stdout);
            return 0;
        }
        """;

    [Theory]
    [InlineData("64")]
    [InlineData("32")]
    public void WriterAnnouncesSourceSplitToTheGameBlock(string bits)
    {
        string gcc = LinuxProcessMemory.FindExecutableOnSystem("gcc");
        if (string.IsNullOrEmpty(gcc))
            return; // no compiler here: nothing to build the stand-in game with

        string dir = Directory.CreateTempSubdirectory("ghls-attach-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "block.c"), BlockC);
            File.WriteAllText(Path.Combine(dir, "main.c"), MainC);
            string arch = "-m" + bits;
            if (!Run(gcc, $"{arch} -shared -fPIC -O1 -o server.so block.c", dir)
                || !Run(gcc, $"{arch} -O1 -o game main.c ./server.so -Wl,-rpath,$ORIGIN", dir))
            {
                if (bits == "32")
                    return; // no 32-bit multilib here
                Assert.Fail("could not build the stand-in game");
            }

            var psi = new ProcessStartInfo(Path.Combine(dir, "game")) { RedirectStandardOutput = true, WorkingDirectory = dir };
            using var game = Process.Start(psi)!;
            try
            {
                string ready = game.StandardOutput.ReadLine();
                Assert.StartsWith("ready ", ready);
                int pid = game.Id;

                var writer = new SourceSplitAttachWriter(pid, null, lsDir: "/opt/LiveSplitLinux/");
                DateTime t = DateTime.UtcNow;
                writer.Tick(t);                  // resolve + first heartbeat
                Assert.NotEqual(0UL, writer.Address);

                var module = LinuxModuleEnumerator.EnumerateModules(pid).First(m => m.ModuleName == "server.so");
                Assert.True(ExportSymbolResolver.TryResolveExport(pid, module, "ghosting_server_dummy", out ulong fn));
                Assert.NotEqual(writer.Address, fn);

                string attached = game.StandardOutput.ReadLine();
                string[] parts = attached.Split(' ', 7);
                Assert.Equal("attached", parts[0]);
                Assert.Equal("1", parts[1]);                                   // the game's version left alone
                Assert.Equal(Environment.ProcessId.ToString(), parts[2]);       // lsPid
                Assert.Equal(pid.ToString(), parts[3]);                         // gamePid
                long heartbeat = long.Parse(parts[4]);
                Assert.InRange(heartbeat, new DateTimeOffset(t).ToUnixTimeMilliseconds() - 1, new DateTimeOffset(t).ToUnixTimeMilliseconds() + 1);
                Assert.Equal("1", parts[5]);                                   // flags: SourceSplit
                Assert.Equal("LiveSplit.SourceSplit.Linux|/opt/LiveSplitLinux/", parts[6]);

                writer.Release();
                Assert.Equal("released 0", game.StandardOutput.ReadLine());
                Assert.True(game.WaitForExit(5000));
            }
            finally
            {
                if (!game.HasExited)
                    game.Kill();
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void PayloadMatchesTheGameLayout()
    {
        byte[] payload = SourceSplitAttachWriter.BuildPayload(1234, 5678, 0x0102030405060708, new string('x', 300));
        Assert.Equal(SourceSplitAttachWriter.BlockSize - 8, payload.Length);
        Assert.Equal(1234u, BitConverter.ToUInt32(payload, 0));
        Assert.Equal(5678u, BitConverter.ToUInt32(payload, 4));
        Assert.Equal(0x0102030405060708UL, BitConverter.ToUInt64(payload, 8));
        Assert.Equal(1u, BitConverter.ToUInt32(payload, 16));
        Assert.Equal(0u, BitConverter.ToUInt32(payload, 20));
        Assert.Equal((byte)'L', payload[24]);
        Assert.Equal(0, payload[24 + 31]);               // component NUL-terminated
        Assert.Equal((byte)'x', payload[56 + 222]);      // lsDir cut to 223 bytes
        Assert.Equal(0, payload[56 + 223]);
    }

    private static bool Run(string exe, string args, string dir)
    {
        var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }
}
