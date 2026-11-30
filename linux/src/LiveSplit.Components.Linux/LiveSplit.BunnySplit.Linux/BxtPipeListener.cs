using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LiveSplit.BunnySplit.Linux;

public enum BxtEventType : byte
{
    GameEnd = 0,
    MapChange = 1,
    TimerReset = 2,
    TimerStart = 3,
    BlueShiftALeapOfFaith = 4
}

public readonly record struct BxtMessage(
    bool IsEvent,
    TimeSpan Time,
    BxtEventType EventType,
    string MapName);

/// <summary>
/// Decodes Bunnymod XT's binary BunnySplit IPC protocol over named pipe "BunnymodXT-BunnySplit".
/// </summary>
public sealed class BxtPipeListener : IDisposable
{
    public const string PipeName = "BunnymodXT-BunnySplit";

    private readonly CancellationTokenSource _cts = new();
    private Task _listenTask;
    public bool IsClientConnected { get; private set; }

    public event Action<BxtMessage> MessageReceived;

    public void Start()
    {
        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    public static bool TryParsePacket(ReadOnlySpan<byte> payload, out BxtMessage message)
    {
        message = default;
        if (payload.Length < 1) return false;

        byte msgType = payload[0];
        if (msgType == 0x00) // TIME: [type:1][hours:4][min:1][sec:1][ms:2] = 9 bytes
        {
            if (payload.Length < 9) return false;
            TimeSpan t = ReadBxtTime(payload[1..9]);
            message = new BxtMessage(false, t, default, string.Empty);
            return true;
        }

        if (msgType == 0x01) // EVENT: [type:1][eventType:1][time:8][optional mapLen:4 + mapBytes]
        {
            if (payload.Length < 10) return false;
            var evt = (BxtEventType)payload[1];
            TimeSpan t = ReadBxtTime(payload[2..10]);
            string map = string.Empty;
            if (evt == BxtEventType.MapChange && payload.Length >= 14)
            {
                int mapLen = BitConverter.ToInt32(payload[10..14]);
                if (mapLen > 0 && payload.Length >= 14 + mapLen)
                {
                    map = Encoding.UTF8.GetString(payload.Slice(14, mapLen)).Trim().ToLowerInvariant();
                }
            }
            message = new BxtMessage(true, t, evt, map);
            return true;
        }

        return false;
    }

    private static TimeSpan ReadBxtTime(ReadOnlySpan<byte> span)
    {
        uint hours = BitConverter.ToUInt32(span[0..4]);
        byte minutes = span[4];
        byte seconds = span[5];
        ushort ms = BitConverter.ToUInt16(span[6..8]);
        return new TimeSpan(0, (int)hours, minutes, seconds, ms);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        byte[] lenBuf = new byte[4];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                IsClientConnected = true;

                while (server.IsConnected && !ct.IsCancellationRequested)
                {
                    int gotLen = await ReadExactAsync(server, lenBuf, 0, 4, ct).ConfigureAwait(false);
                    if (gotLen < 4) break;

                    int packetLen = BitConverter.ToInt32(lenBuf, 0);
                    if (packetLen <= 0 || packetLen > 4096) break;

                    byte[] payload = new byte[packetLen];
                    int gotBody = await ReadExactAsync(server, payload, 0, packetLen, ct).ConfigureAwait(false);
                    if (gotBody < packetLen) break;

                    if (TryParsePacket(payload, out var msg))
                    {
                        MessageReceived?.Invoke(msg);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await Task.Delay(500, ct).ConfigureAwait(false); } catch { break; }
            }
            finally
            {
                IsClientConnected = false;
            }
        }
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buf, int offset, int count, CancellationToken ct)
    {
        int total = 0;
        while (total < count)
        {
            int n = await stream.ReadAsync(buf.AsMemory(offset + total, count - total), ct).ConfigureAwait(false);
            if (n <= 0) return total;
            total += n;
        }
        return total;
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
    }
}
