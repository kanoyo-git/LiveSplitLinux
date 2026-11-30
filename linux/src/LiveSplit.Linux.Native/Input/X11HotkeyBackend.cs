using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LiveSplit.Linux.Native.Input;

/// <summary>
/// X11 global hotkey backend using libX11 XGrabKey/XNextEvent.
/// Active on X11 sessions (and as fallback under XWayland).
/// </summary>
public sealed class X11HotkeyBackend : IDisposable
{
    private const int KeyPress = 2;
    private const uint ShiftMask = 1 << 0;
    private const uint LockMask = 1 << 1;    // CapsLock
    private const uint ControlMask = 1 << 2;
    private const uint Mod1Mask = 1 << 3;    // Alt
    private const uint Mod2Mask = 1 << 4;    // NumLock

    [StructLayout(LayoutKind.Sequential)]
    private struct XKeyEvent
    {
        public int type;
        public ulong serial;
        public int send_event;
        public IntPtr display;
        public ulong window;
        public ulong root;
        public ulong subwindow;
        public ulong time;
        public int x, y;
        public int x_root, y_root;
        public uint state;
        public uint keycode;
        public int same_screen;
        // Padding for 192-byte XEvent union
        private unsafe fixed byte _pad[128];
    }

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(string display_name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern ulong XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")] private static extern byte XKeysymToKeycode(IntPtr display, ulong keysym);
    [DllImport("libX11.so.6")] private static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, ulong grab_window, int owner_events, int pointer_mode, int keyboard_mode);
    [DllImport("libX11.so.6")] private static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, ulong grab_window);
    [DllImport("libX11.so.6")] private static extern int XPending(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XNextEvent(IntPtr display, out XKeyEvent event_return);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);

    private IntPtr _display;
    private ulong _rootWindow;
    private Thread _thread;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _lock = new();
    private readonly List<(int KeyCode, uint ModMask, Keys Original)> _grabbed = [];
    private bool _disposed;

    public bool IsAvailable => _display != IntPtr.Zero;
    public event Action<Keys> KeyPressed;

    public bool Start()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return false;

        try
        {
            _display = XOpenDisplay(null);
            if (_display == IntPtr.Zero) return false;
            _rootWindow = XDefaultRootWindow(_display);

            _thread = new Thread(EventLoop)
            {
                Name = "LiveSplit X11 Hotkeys",
                IsBackground = true
            };
            _thread.Start();
            return true;
        }
        catch
        {
            _display = IntPtr.Zero;
            return false;
        }
    }

    public void RegisterHotkey(Keys keyData)
    {
        if (!IsAvailable || keyData == Keys.None) return;

        Keys code = keyData & Keys.KeyCode;
        uint keysym = LinuxKeyMap.KeysToX11KeySym(code);
        if (keysym == 0) return;

        uint mods = 0;
        if (keyData.HasFlag(Keys.Shift)) mods |= ShiftMask;
        if (keyData.HasFlag(Keys.Control)) mods |= ControlMask;
        if (keyData.HasFlag(Keys.Alt)) mods |= Mod1Mask;

        lock (_lock)
        {
            int keycode = XKeysymToKeycode(_display, keysym);
            if (keycode == 0) return;

            // Grab with all combinations of CapsLock/NumLock ignored
            foreach (uint lockCombo in new uint[] { 0, LockMask, Mod2Mask, LockMask | Mod2Mask })
            {
                XGrabKey(_display, keycode, mods | lockCombo, _rootWindow, 1, 1, 1);
            }
            XFlush(_display);
            _grabbed.Add((keycode, mods, keyData));
        }
    }

    public void UnregisterAll()
    {
        if (!IsAvailable) return;
        lock (_lock)
        {
            foreach (var (kc, mods, _) in _grabbed)
            {
                foreach (uint lockCombo in new uint[] { 0, LockMask, Mod2Mask, LockMask | Mod2Mask })
                {
                    XUngrabKey(_display, kc, mods | lockCombo, _rootWindow);
                }
            }
            _grabbed.Clear();
            XFlush(_display);
        }
    }

    private void EventLoop()
    {
        var token = _cts.Token;
        while (!token.IsCancellationRequested && _display != IntPtr.Zero)
        {
            try
            {
                bool hasEvent;
                lock (_lock) { hasEvent = _display != IntPtr.Zero && XPending(_display) > 0; }
                if (!hasEvent)
                {
                    Thread.Sleep(15);
                    continue;
                }

                XKeyEvent ev;
                lock (_lock)
                {
                    if (_display == IntPtr.Zero) break;
                    XNextEvent(_display, out ev);
                }

                if (ev.type == KeyPress)
                {
                    uint cleanMods = ev.state & (ShiftMask | ControlMask | Mod1Mask);
                    Keys matched = Keys.None;
                    lock (_lock)
                    {
                        foreach (var (kc, m, orig) in _grabbed)
                        {
                            if (kc == (int)ev.keycode && m == cleanMods)
                            {
                                matched = orig;
                                break;
                            }
                        }
                    }

                    if (matched != Keys.None)
                    {
                        KeyPressed?.Invoke(matched);
                    }
                }
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        UnregisterAll();
        try { _thread?.Join(300); } catch { }
        lock (_lock)
        {
            if (_display != IntPtr.Zero)
            {
                try { XCloseDisplay(_display); } catch { }
                _display = IntPtr.Zero;
            }
        }
        _cts.Dispose();
    }
}
