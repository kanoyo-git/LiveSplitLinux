using LiveSplit.Options;
using SkiaSharp;
using System;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;

namespace LiveSplit.Linux.UI.Core;

/// <summary>
/// Publishes rendered LiveSplit timer frames into a lock-free seqlock shared-memory buffer
/// (<c>/dev/shm/hlsr-livesplit-frame-&lt;uid&gt;</c>) so external Linux/Proton overlays such as HLSR
/// can capture LiveSplit cleanly on both Wayland and X11 with zero offscreen rendering overhead
/// while no reader is active.
/// </summary>
internal sealed class LinuxOverlayFramePublisher : IDisposable
{
    public const uint Magic = 0x32534C48u; // "HLS2" (little-endian)
    public const int HeaderBytes = 64;
    public const int MaxSide = 2048;
    public const long TotalBytes = HeaderBytes + (long)MaxSide * MaxSide * 4;

    private const int OffsetMagic = 0;
    private const int OffsetSeq = 4;
    private const int OffsetWidth = 8;
    private const int OffsetHeight = 12;
    private const int OffsetWriteMs = 16;
    private const int OffsetReadMs = 24;
    private const int OffsetPid = 32;
    private const int OffsetFormat = 36;

    private const long PublishIntervalMs = 33;      // ~30 FPS while a reader is active
    private const long ReaderActiveWindowMs = 3000; // stop rendering 3s after last reader poll

    private readonly object _lock = new();
    private readonly uint _pid = (uint)Environment.ProcessId;
    private readonly string _path;

    private MemoryMappedFile _mmf;
    private MemoryMappedViewAccessor _accessor;
    private SKBitmap _bitmap;
    private byte[] _pixelScratch;

    private uint _seq;
    private int _lastWidth;
    private int _lastHeight;
    private long _lastPublishMs;
    private long _lastSeenReadMs;
    private bool _publishedOnce;
    private bool _initFailed;
    private bool _disposed;

    [DllImport("libc")]
    private static extern uint geteuid();

    public LinuxOverlayFramePublisher()
    {
        _path = ResolveFramePath();
    }

    public static string ResolveFramePath()
    {
        string overridePath = Environment.GetEnvironmentVariable("HLSR_LIVESPLIT_NATIVE_FRAME");
        if (!string.IsNullOrWhiteSpace(overridePath))
            return overridePath.Trim();

        uint uid = 0;
        try { uid = geteuid(); } catch { }

        string dir = Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath();
        return Path.Combine(dir, $"hlsr-livesplit-frame-{uid}");
    }

    private bool EnsureMapped()
    {
        if (_accessor != null) return true;
        if (_initFailed || _disposed) return false;

        try
        {
            string dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var fs = new FileStream(
                _path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete);

            try
            {
                if (OperatingSystem.IsLinux())
                {
                    File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
            }
            catch { }

            if (fs.Length < TotalBytes)
            {
                fs.SetLength(TotalBytes);
            }

            _mmf = MemoryMappedFile.CreateFromFile(
                fs,
                mapName: null,
                capacity: TotalBytes,
                access: MemoryMappedFileAccess.ReadWrite,
                inheritability: HandleInheritability.None,
                leaveOpen: false);

            _accessor = _mmf.CreateViewAccessor(0, TotalBytes, MemoryMappedFileAccess.ReadWrite);

            uint prevSeq = _accessor.ReadUInt32(OffsetSeq);
            _seq = (prevSeq + 2u) & ~1u;
            if (_seq == 0) _seq = 2u;

            _accessor.Write(OffsetMagic, Magic);
            _accessor.Write(OffsetFormat, 0u);
            _accessor.Write(OffsetPid, _pid);
            Thread.MemoryBarrier();
            return true;
        }
        catch (Exception ex)
        {
            _initFailed = true;
            Log.Warning($"Overlay frame publisher unavailable ({_path}): {ex.Message}");
            CleanupMapping();
            return false;
        }
    }

    public void PublishIfNeeded(LiveSplitAppController controller, float logicalWidth, float logicalHeight, float renderScaling)
    {
        if (_disposed || controller == null || logicalWidth < 16f || logicalHeight < 16f)
            return;

        lock (_lock)
        {
            if (_disposed || !EnsureMapped())
                return;

            float scale = Math.Clamp(float.IsFinite(renderScaling) ? renderScaling : 1f, 1f, 4f);
            float maxScale = Math.Min(MaxSide / logicalWidth, MaxSide / logicalHeight);
            if (scale > maxScale) scale = maxScale;
            if (scale <= 0f) return;

            int pxW = Math.Clamp((int)Math.Round(logicalWidth * scale), 16, MaxSide);
            int pxH = Math.Clamp((int)Math.Round(logicalHeight * scale), 16, MaxSide);

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Thread.MemoryBarrier();
            long readMs = _accessor.ReadInt64(OffsetReadMs);

            bool readerActive = readMs > 0 && Math.Abs(nowMs - readMs) <= ReaderActiveWindowMs;
            bool freshRequest = readMs > _lastSeenReadMs && (nowMs - _lastPublishMs) >= 16;
            bool sizeChanged = pxW != _lastWidth || pxH != _lastHeight;

            if (_publishedOnce && !sizeChanged && !freshRequest && (!readerActive || (nowMs - _lastPublishMs) < PublishIntervalMs))
            {
                return;
            }

            _lastSeenReadMs = Math.Max(_lastSeenReadMs, readMs);

            try
            {
                EnsureBitmap(pxW, pxH);
                using (var canvas = new SKCanvas(_bitmap))
                {
                    canvas.Scale(scale, scale);
                    using var g = Graphics.FromCanvas(canvas);
                    controller.RenderOnly(g, logicalWidth, logicalHeight);
                    canvas.Flush();
                }

                int byteCount = pxW * pxH * 4;
                if (_pixelScratch == null || _pixelScratch.Length < byteCount)
                {
                    _pixelScratch = new byte[byteCount];
                }

                IntPtr pixelsPtr = _bitmap.GetPixels();
                if (pixelsPtr == IntPtr.Zero)
                    return;

                Marshal.Copy(pixelsPtr, _pixelScratch, 0, byteCount);

                // Seqlock write: odd seq -> payload & metadata -> barrier -> even seq.
                uint writingSeq = _seq + 1u;
                _accessor.Write(OffsetMagic, Magic);
                _accessor.Write(OffsetSeq, writingSeq);
                Thread.MemoryBarrier();

                _accessor.Write(OffsetWidth, (uint)pxW);
                _accessor.Write(OffsetHeight, (uint)pxH);
                _accessor.Write(OffsetWriteMs, nowMs);
                _accessor.Write(OffsetPid, _pid);
                _accessor.Write(OffsetFormat, 0u);
                _accessor.WriteArray(HeaderBytes, _pixelScratch, 0, byteCount);

                Thread.MemoryBarrier();
                _seq = writingSeq + 1u;
                if (_seq == 0) _seq = 2u;
                _accessor.Write(OffsetSeq, _seq);
                Thread.MemoryBarrier();

                _lastWidth = pxW;
                _lastHeight = pxH;
                _lastPublishMs = nowMs;
                _publishedOnce = true;
            }
            catch (Exception ex)
            {
                Log.Warning($"Overlay frame publish failed: {ex.Message}");
            }
        }
    }

    private void EnsureBitmap(int width, int height)
    {
        if (_bitmap != null && _bitmap.Width == width && _bitmap.Height == height)
            return;

        _bitmap?.Dispose();
        _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
    }

    private void CleanupMapping()
    {
        try { _accessor?.Dispose(); } catch { }
        try { _mmf?.Dispose(); } catch { }
        _accessor = null;
        _mmf = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (_accessor != null && _accessor.ReadUInt32(OffsetPid) == _pid)
                {
                    uint writingSeq = _seq + 1u;
                    _accessor.Write(OffsetSeq, writingSeq);
                    Thread.MemoryBarrier();
                    _accessor.Write(OffsetWidth, 0u);
                    _accessor.Write(OffsetHeight, 0u);
                    _accessor.Write(OffsetWriteMs, 0L);
                    _accessor.Write(OffsetPid, 0u);
                    Thread.MemoryBarrier();
                    _seq = writingSeq + 1u;
                    _accessor.Write(OffsetSeq, _seq);
                    Thread.MemoryBarrier();
                }
            }
            catch { }

            CleanupMapping();
            try { _bitmap?.Dispose(); } catch { }
            _bitmap = null;
            _pixelScratch = null;
        }
    }
}
