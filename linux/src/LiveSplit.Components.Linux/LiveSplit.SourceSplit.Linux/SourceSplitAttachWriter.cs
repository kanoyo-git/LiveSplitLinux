using LiveSplit.Linux.Native.Process;
using LiveSplit.Options;
using System;
using System.Buffers.Binary;
using System.Text;

namespace LiveSplit.SourceSplit.Linux;

/// <summary>
/// The LiveSplit side of Ghosting Mod: Renewed's attach handshake (game: <c>sp/src/game/shared/gh_livesplit_attach.h</c>).
/// <para>
/// On Windows the game sees SourceSplit attached because LiveSplit.exe holds a PROCESS_VM_READ handle to it. Reading
/// with process_vm_readv leaves no such trace, so while SourceSplit is hooked to the game it rewrites the block the
/// game exports as <c>GhostingLiveSplitAttach</c> about once a second: LiveSplit's pid, the game's pid, LiveSplit's
/// folder and a wall-clock heartbeat. Only a process with ptrace access to the game can write there, which is what
/// tells the game that LiveSplit reads it. On detach the heartbeat is cleared.
/// </para>
/// Layout (288 bytes, packed, little-endian): u32 version (the game's, never written here), u32 seq (odd while
/// writing), u32 lsPid, u32 gamePid, u64 heartbeatMs, u32 flags, u32 reserved, char component[32], char lsDir[224].
/// </summary>
internal sealed class SourceSplitAttachWriter
{
    public const string ExportName = "GhostingLiveSplitAttach";
    public const uint Version = 1;
    public const int BlockSize = 288;
    public const uint FlagSourceSplit = 1;
    public const string ComponentName = "LiveSplit.SourceSplit.Linux";

    private const int OffsetSeq = 4;
    private const int OffsetPayload = 8;     // lsPid .. lsDir
    private const int ComponentSize = 32;
    private const int DirSize = 224;
    private static readonly TimeSpan WriteInterval = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan ResolveInterval = TimeSpan.FromMilliseconds(2000);

    private readonly int _pid;
    private readonly LinuxProcessInfo _proc;
    private readonly Func<LinuxModuleInfo[]> _modules;
    private readonly uint _lsPid = (uint)Environment.ProcessId;
    private readonly string _lsDir;
    private ulong _address;
    private uint _seq;
    private DateTime _nextResolveUtc = DateTime.MinValue;
    private DateTime _nextWriteUtc = DateTime.MinValue;
    private bool _loggedFound;

    public SourceSplitAttachWriter(int pid, LinuxProcessInfo proc, Func<LinuxModuleInfo[]> modules = null, string lsDir = null)
    {
        _pid = pid;
        _proc = proc;
        _modules = modules ?? (() => LinuxModuleEnumerator.EnumerateModules(pid, proc));
        _lsDir = lsDir ?? AppContext.BaseDirectory;
    }

    /// <summary>The block's address in the game, 0 while it is not found (no Ghosting server module loaded yet).</summary>
    public ulong Address => _address;

    /// <summary>Called on every sampler iteration; does work only when a resolve or a heartbeat is due.</summary>
    public void Tick(DateTime nowUtc)
    {
        if (_address == 0)
        {
            if (nowUtc < _nextResolveUtc)
                return;
            _nextResolveUtc = nowUtc + ResolveInterval;
            if (!TryResolve())
                return;
        }

        if (nowUtc < _nextWriteUtc)
            return;
        _nextWriteUtc = nowUtc + WriteInterval;
        if (!Write(new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds()))
        {
            _address = 0; // the module went away or is another build: look again
            _nextResolveUtc = nowUtc + ResolveInterval;
        }
    }

    /// <summary>LiveSplit lets go of the game: clear the heartbeat so the game stops counting it at once.</summary>
    public void Release()
    {
        if (_address == 0)
            return;
        try { Write(0); } catch { }
        _address = 0;
    }

    private bool TryResolve()
    {
        LinuxModuleInfo[] mods;
        try { mods = _modules(); }
        catch { return false; }
        if (mods == null)
            return false;

        foreach (LinuxModuleInfo module in mods)
        {
            if (!string.Equals(module.ModuleName, "server.so", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(module.ModuleName, "server.dll", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!ExportSymbolResolver.TryResolveExport(_pid, module, ExportName, out ulong address) || address == 0)
                continue;
            if (ReadVersion(address) != Version)
                continue;
            _address = address;
            if (!_loggedFound)
            {
                _loggedFound = true;
                Log.Info($"[SourceSplit.Linux] Ghosting attach block {ExportName} @ 0x{address:X} in {module.ModuleName}: announcing SourceSplit to the game");
            }
            return true;
        }
        return false;
    }

    private uint ReadVersion(ulong address)
    {
        Span<byte> buf = stackalloc byte[4];
        return LinuxProcessMemory.ReadMemory(_pid, address, buf, out int read) && read == 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(buf)
            : 0;
    }

    private bool Write(long heartbeatMs)
    {
        if (ReadVersion(_address) != Version)
            return false;

        Span<byte> seq = stackalloc byte[4];
        uint writing = (_seq + 1) | 1u;
        BinaryPrimitives.WriteUInt32LittleEndian(seq, writing);
        if (!LinuxProcessMemory.WriteMemory(_pid, _address + OffsetSeq, seq, out int w1) || w1 != 4)
            return false;

        byte[] payload = BuildPayload(_lsPid, (uint)_pid, heartbeatMs, _lsDir);
        bool ok = LinuxProcessMemory.WriteMemory(_pid, _address + OffsetPayload, payload, out int w2) && w2 == payload.Length;

        _seq = writing + 1;
        BinaryPrimitives.WriteUInt32LittleEndian(seq, _seq);
        ok &= LinuxProcessMemory.WriteMemory(_pid, _address + OffsetSeq, seq, out int w3) && w3 == 4;
        return ok;
    }

    /// <summary>Bytes 8..288 of the block (lsPid .. lsDir).</summary>
    internal static byte[] BuildPayload(uint lsPid, uint gamePid, long heartbeatMs, string lsDir)
    {
        byte[] payload = new byte[BlockSize - OffsetPayload];
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), lsPid);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), gamePid);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(8), (ulong)Math.Max(0, heartbeatMs));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16), FlagSourceSplit);
        // reserved (20..24) stays 0
        CopyZ(payload.AsSpan(24, ComponentSize), ComponentName);
        CopyZ(payload.AsSpan(24 + ComponentSize, DirSize), lsDir ?? string.Empty);
        return payload;
    }

    private static void CopyZ(Span<byte> dest, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int len = Math.Min(bytes.Length, dest.Length - 1);
        bytes.AsSpan(0, len).CopyTo(dest);
        dest[len..].Clear();
    }
}
