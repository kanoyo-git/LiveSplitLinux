using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace LiveSplit.Video;

/// <summary>
/// Upstream VideoComponent: a video (usually a PB or WR run) that plays muted, in sync with the timer's real time
/// plus the offset. Hidden until the timer starts, paused with it, stopped on reset; while it drifts more than
/// half a second it is put back in place once a second. Upstream hosts the VLC ActiveX plugin; here libvlc
/// (VLC 3 from the system) decodes into memory and the frames are drawn into the layout like any component.
/// </summary>
public sealed class VideoComponent : IComponent
{
    private const int MaxFrameWidth = 1280;

    private readonly object _frameLock = new();
    private readonly LibVlc.LockCallback _lock;
    private readonly LibVlc.UnlockCallback _unlock;
    private readonly LibVlc.DisplayCallback _display;
    private readonly LibVlc.FormatCallback _format;
    private readonly LibVlc.CleanupCallback _cleanup;
    private IntPtr _instance;
    private IntPtr _player;
    private IntPtr _buffer;
    private int _frameWidth;
    private int _frameHeight;
    private Bitmap _frame;
    private bool _hasFrame;
    private bool _visible;
    private string _loadedMedia;
    private System.Timers.Timer _synchronizeTimer;
    private static bool _vlcMissingShown;

    public VideoSettings Settings { get; set; }
    public LiveSplitState State { get; set; }

    public string ComponentName => "Video";
    public float HorizontalWidth => Settings.Width;
    public float MinimumHeight => 10;
    public float VerticalHeight => Settings.Height;
    public float MinimumWidth => 10;
    public float PaddingTop => 0;
    public float PaddingBottom => 0;
    public float PaddingLeft => 0;
    public float PaddingRight => 0;
    public IDictionary<string, Action> ContextMenuControls => null;

    public VideoComponent(LiveSplitState state)
    {
        Settings = new VideoSettings();
        State = state;
        _lock = OnLock;
        _unlock = OnUnlock;
        _display = OnDisplay;
        _format = OnFormat;
        _cleanup = OnCleanup;
        state.OnReset += State_OnReset;
        state.OnStart += State_OnStart;
        state.OnPause += State_OnPause;
        state.OnResume += State_OnResume;
    }

    private bool EnsurePlayer()
    {
        if (_player != IntPtr.Zero) return true;
        try
        {
            _instance = LibVlc.libvlc_new(3, ["--no-audio", "--no-video-title-show", "--quiet"]);
            if (_instance == IntPtr.Zero) return false;
            _player = LibVlc.libvlc_media_player_new(_instance);
            LibVlc.libvlc_video_set_format_callbacks(_player, _format, _cleanup);
            LibVlc.libvlc_video_set_callbacks(_player, _lock, _unlock, _display, IntPtr.Zero);
            return _player != IntPtr.Zero;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Error(ex);
            if (!_vlcMissingShown)
            {
                _vlcMissingShown = true;
                MessageBox.Show("VLC media player 3.0.x (libvlc) needs to be installed for the Video component to work.",
                    "Video Component Could Not Be Loaded", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return false;
        }
    }

    private void LoadMedia()
    {
        string path = Settings.VideoPath;
        if (string.IsNullOrEmpty(path) || path == _loadedMedia || !EnsurePlayer()) return;
        _loadedMedia = path;
        IntPtr media = File.Exists(path)
            ? LibVlc.libvlc_media_new_path(_instance, Utf8(path))
            : LibVlc.libvlc_media_new_location(_instance, Utf8(path));
        if (media == IntPtr.Zero)
        {
            Log.Warning($"Video: cannot open {path}");
            return;
        }
        LibVlc.libvlc_media_player_set_media(_player, media);
        LibVlc.libvlc_media_release(media);
    }

    private void State_OnStart(object sender, EventArgs e)
    {
        LoadMedia();
        if (_player == IntPtr.Zero) return;
        LibVlc.libvlc_media_player_play(_player);
        _visible = true;
        Synchronize();
    }

    private void State_OnPause(object sender, EventArgs e)
    {
        if (_player != IntPtr.Zero) LibVlc.libvlc_media_player_set_pause(_player, 1);
    }

    private void State_OnResume(object sender, EventArgs e)
    {
        if (_player != IntPtr.Zero) LibVlc.libvlc_media_player_set_pause(_player, 0);
    }

    private void State_OnReset(object sender, TimerPhase e)
    {
        _synchronizeTimer?.Stop();
        if (_player != IntPtr.Zero) LibVlc.libvlc_media_player_stop(_player);
        _visible = false;
        lock (_frameLock) _hasFrame = false;
    }

    private TimeSpan Target() => (State.CurrentTime[TimingMethod.RealTime] ?? TimeSpan.Zero) + Settings.Offset;

    // Upstream Synchronize: jump to the timer's time, then check once a second until playing within 0.5 s.
    public void Synchronize()
    {
        _synchronizeTimer?.Dispose();
        if (_player == IntPtr.Zero) return;
        LibVlc.libvlc_media_player_set_time(_player, (long)Target().TotalMilliseconds);
        _synchronizeTimer = new System.Timers.Timer(1000);
        _synchronizeTimer.Elapsed += (_, _) =>
        {
            if (_player == IntPtr.Zero) return;
            int state = LibVlc.libvlc_media_player_get_state(_player);
            if (state == LibVlc.Playing)
            {
                double target = Target().TotalMilliseconds;
                double delta = LibVlc.libvlc_media_player_get_time(_player) - target;
                if (Math.Abs(delta) > 500)
                    LibVlc.libvlc_media_player_set_time(_player, (long)(target + Math.Max(0, -delta)));
                else
                    _synchronizeTimer?.Stop();
            }
            else if (state is LibVlc.Stopped or LibVlc.Ended or LibVlc.Error)
            {
                _synchronizeTimer?.Stop();
            }
        };
        _synchronizeTimer.Start();
    }

    // --- libvlc video output into memory ---

    private uint OnFormat(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, IntPtr pitches, IntPtr lines)
    {
        // Native size, scaled down past MaxFrameWidth; BGRA with opaque alpha, what the compat Bitmap holds.
        if (width > MaxFrameWidth)
        {
            height = (uint)Math.Max(1, height * MaxFrameWidth / width);
            width = MaxFrameWidth;
        }
        Marshal.Copy(Encoding.ASCII.GetBytes("BGRA"), 0, chroma, 4);
        int pitch = (int)width * 4;
        Marshal.WriteInt32(pitches, pitch);
        Marshal.WriteInt32(lines, (int)height);
        lock (_frameLock)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = Marshal.AllocHGlobal(pitch * (int)height);
            _frameWidth = (int)width;
            _frameHeight = (int)height;
            _frame?.Dispose();
            _frame = new Bitmap(_frameWidth, _frameHeight);
            _hasFrame = false;
        }
        return 1;
    }

    private void OnCleanup(IntPtr opaque) { }

    private IntPtr OnLock(IntPtr opaque, IntPtr planes)
    {
        Marshal.WriteIntPtr(planes, _buffer);
        return IntPtr.Zero;
    }

    private void OnUnlock(IntPtr opaque, IntPtr picture, IntPtr planes) { }

    private unsafe void OnDisplay(IntPtr opaque, IntPtr picture)
    {
        lock (_frameLock)
        {
            if (_frame == null || _buffer == IntPtr.Zero) return;
            BitmapData data = _frame.LockBits(new Rectangle(0, 0, _frameWidth, _frameHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int row = _frameWidth * 4;
                for (int y = 0; y < _frameHeight; y++)
                {
                    uint* src = (uint*)(_buffer + y * row);
                    uint* dst = (uint*)(data.Scan0 + y * data.Stride);
                    for (int x = 0; x < _frameWidth; x++) dst[x] = src[x] | 0xFF000000u;
                }
            }
            finally
            {
                _frame.UnlockBits(data);
            }
            _hasFrame = true;
        }
    }

    // --- IComponent ---

    private void Draw(Graphics g, float width, float height)
    {
        if (!_visible) return;
        using (var black = new SolidBrush(Color.Black)) g.FillRectangle(black, 0, 0, width, height);
        lock (_frameLock)
        {
            if (!_hasFrame || _frame == null) return;
            float scale = Math.Min(width / _frameWidth, height / _frameHeight);
            float w = _frameWidth * scale, h = _frameHeight * scale;
            g.DrawImage(_frame, new RectangleF((width - w) / 2, (height - h) / 2, w, h));
        }
    }

    public void DrawVertical(Graphics g, LiveSplitState state, float width, Region clipRegion) => Draw(g, width, VerticalHeight);

    public void DrawHorizontal(Graphics g, LiveSplitState state, float height, Region clipRegion) => Draw(g, HorizontalWidth, height);

    public void Update(IInvalidator invalidator, LiveSplitState state, float width, float height, LayoutMode mode)
    {
        if (!string.IsNullOrEmpty(Settings.VideoPath) && Settings.VideoPath != _loadedMedia) LoadMedia();
        if (_visible) invalidator?.Invalidate(0, 0, width, height);
    }

    public Control GetSettingsControl(LayoutMode mode)
    {
        Settings.Mode = mode;
        return Settings;
    }

    public XmlNode GetSettings(XmlDocument document) => Settings.GetSettings(document);

    public void SetSettings(XmlNode settings) => Settings.SetSettings(settings);

    public int GetSettingsHashCode() => Settings.GetSettingsHashCode();

    public void Dispose()
    {
        State.OnReset -= State_OnReset;
        State.OnStart -= State_OnStart;
        State.OnPause -= State_OnPause;
        State.OnResume -= State_OnResume;
        _synchronizeTimer?.Dispose();
        if (_player != IntPtr.Zero)
        {
            LibVlc.libvlc_media_player_stop(_player);
            LibVlc.libvlc_media_player_release(_player);
            _player = IntPtr.Zero;
        }
        if (_instance != IntPtr.Zero)
        {
            LibVlc.libvlc_release(_instance);
            _instance = IntPtr.Zero;
        }
        lock (_frameLock)
        {
            if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
            _buffer = IntPtr.Zero;
            _frame?.Dispose();
            _frame = null;
        }
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");
}

/// <summary>The libvlc 3 calls the Video component uses (libvlc.so.5).</summary>
internal static class LibVlc
{
    private const string Lib = "libvlc.so.5";
    public const int Playing = 3, Stopped = 5, Ended = 6, Error = 7;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr LockCallback(IntPtr opaque, IntPtr planes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void UnlockCallback(IntPtr opaque, IntPtr picture, IntPtr planes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DisplayCallback(IntPtr opaque, IntPtr picture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate uint FormatCallback(ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, IntPtr pitches, IntPtr lines);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void CleanupCallback(IntPtr opaque);

    [DllImport(Lib)] public static extern IntPtr libvlc_new(int argc, string[] argv);
    [DllImport(Lib)] public static extern void libvlc_release(IntPtr instance);
    [DllImport(Lib)] public static extern IntPtr libvlc_media_new_path(IntPtr instance, byte[] path);
    [DllImport(Lib)] public static extern IntPtr libvlc_media_new_location(IntPtr instance, byte[] mrl);
    [DllImport(Lib)] public static extern void libvlc_media_release(IntPtr media);
    [DllImport(Lib)] public static extern IntPtr libvlc_media_player_new(IntPtr instance);
    [DllImport(Lib)] public static extern void libvlc_media_player_set_media(IntPtr player, IntPtr media);
    [DllImport(Lib)] public static extern void libvlc_media_player_release(IntPtr player);
    [DllImport(Lib)] public static extern int libvlc_media_player_play(IntPtr player);
    [DllImport(Lib)] public static extern void libvlc_media_player_stop(IntPtr player);
    [DllImport(Lib)] public static extern void libvlc_media_player_set_pause(IntPtr player, int pause);
    [DllImport(Lib)] public static extern void libvlc_media_player_set_time(IntPtr player, long milliseconds);
    [DllImport(Lib)] public static extern long libvlc_media_player_get_time(IntPtr player);
    [DllImport(Lib)] public static extern int libvlc_media_player_get_state(IntPtr player);
    [DllImport(Lib)] public static extern void libvlc_video_set_callbacks(IntPtr player, LockCallback lockCb, UnlockCallback unlockCb, DisplayCallback displayCb, IntPtr opaque);
    [DllImport(Lib)] public static extern void libvlc_video_set_format_callbacks(IntPtr player, FormatCallback setup, CleanupCallback cleanup);
}
