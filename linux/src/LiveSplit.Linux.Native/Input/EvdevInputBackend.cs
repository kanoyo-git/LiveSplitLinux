using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LiveSplit.Linux.Native.Input;

/// <summary>
/// Reads global keyboard, mouse wheel/extra buttons, and gamepad events directly from
/// Linux /dev/input/event* devices (evdev). Works identically on Wayland, X11, and
/// fullscreen Proton/Wine games when the user belongs to the 'input' group (or has ACL access).
/// </summary>
public sealed class EvdevInputBackend : IDisposable
{
    private const ushort EV_KEY = 0x01;
    private const ushort EV_REL = 0x02;
    private const ushort EV_ABS = 0x03;
    private const ushort REL_WHEEL = 0x08;
    private const ushort ABS_HAT0X = 0x10;
    private const ushort ABS_HAT0Y = 0x11;

    private const int O_RDONLY = 0x0000;
    private const int O_NONBLOCK = 0x0800;
    private const short POLLIN = 0x0001;

    // ioctl numbers on Linux x86_64/arm64
    private const nuint EVIOCGNAME_256 = 0x81004506; // _IOC(_IOC_READ, 'E', 0x06, 256)
    private const nuint EVIOCGBIT_EV_8 = 0x80084520; // _IOC(_IOC_READ, 'E', 0x20, 8)
    private const nuint EVIOCGBIT_KEY_96 = 0x80604521; // _IOC(_IOC_READ, 'E', 0x21, 96)

    [StructLayout(LayoutKind.Sequential)]
    private struct InputEvent
    {
        public long tv_sec;
        public long tv_usec;
        public ushort type;
        public ushort code;
        public int value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int fd;
        public short events;
        public short revents;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open(string pathname, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern unsafe nint read(int fd, void* buf, nuint count);

    [DllImport("libc", SetLastError = true)]
    private static extern int poll([In, Out] PollFd[] fds, nuint nfds, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern unsafe int ioctl(int fd, nuint request, void* argp);

    private sealed class DeviceEntry
    {
        public int Fd;
        public string Path;
        public string Name;
        public bool IsKeyboard;
        public bool IsGamepad;
        public bool IsMouse;
        public int LastHatX;
        public int LastHatY;
    }

    private readonly List<DeviceEntry> _devices = [];
    private readonly CancellationTokenSource _cts = new();
    private Thread _thread;
    private Keys _modifiers;
    private bool _disposed;

    public bool IsAvailable { get; private set; }
    public bool PermissionDenied { get; private set; }
    public int OpenDeviceCount => _devices.Count;

    public event Action<Keys> KeyPressed;
    public event Action<string, string> GamepadButtonPressed;

    public void Start()
    {
        if (_thread != null || _disposed) return;

        ScanDevices();

        _thread = new Thread(PollLoop)
        {
            Name = "LiveSplit Evdev Input",
            IsBackground = true
        };
        _thread.Start();
    }

    private unsafe void ScanDevices()
    {
        CloseAllDevices();
        PermissionDenied = false;

        if (!Directory.Exists("/dev/input"))
        {
            IsAvailable = false;
            return;
        }

        int deniedCount = 0;
        byte* nameBuf = stackalloc byte[256];
        byte* evBits = stackalloc byte[8];
        byte* keyBits = stackalloc byte[96];

        foreach (string path in Directory.EnumerateFiles("/dev/input", "event*"))
        {
            int fd = open(path, O_RDONLY | O_NONBLOCK);
            if (fd < 0)
            {
                int err = Marshal.GetLastPInvokeError();
                if (err is 1 or 13) deniedCount++;
                continue;
            }

            try
            {
                string devName = Path.GetFileName(path);
                if (ioctl(fd, EVIOCGNAME_256, nameBuf) >= 0)
                {
                    int len = 0;
                    while (len < 255 && nameBuf[len] != 0) len++;
                    if (len > 0) devName = Encoding.UTF8.GetString(nameBuf, len);
                }

                for (int i = 0; i < 8; i++) evBits[i] = 0;
                ioctl(fd, EVIOCGBIT_EV_8, evBits);
                bool hasKey = (evBits[0] & (1 << EV_KEY)) != 0;
                bool hasRel = (evBits[0] & (1 << EV_REL)) != 0;
                bool hasAbs = (evBits[0] & (1 << EV_ABS)) != 0;

                if (!hasKey)
                {
                    close(fd);
                    continue;
                }

                for (int i = 0; i < 96; i++) keyBits[i] = 0;
                ioctl(fd, EVIOCGBIT_KEY_96, keyBits);

                bool isKeyboard = TestBit(keyBits, 30) && TestBit(keyBits, 57); // KEY_A & KEY_SPACE
                bool isMouse = hasRel && TestBit(keyBits, 0x110); // BTN_LEFT
                bool isGamepad = (TestBit(keyBits, 0x130) || TestBit(keyBits, 0x120)) && !isKeyboard; // BTN_SOUTH or BTN_TRIGGER

                if (!isKeyboard && !isMouse && !isGamepad)
                {
                    // Also include macro pads / numpads that have at least F1 or NumPad0 or Enter
                    if (TestBit(keyBits, 28) || TestBit(keyBits, 59) || TestBit(keyBits, 82))
                    {
                        isKeyboard = true;
                    }
                    else
                    {
                        close(fd);
                        continue;
                    }
                }

                _devices.Add(new DeviceEntry
                {
                    Fd = fd,
                    Path = path,
                    Name = devName,
                    IsKeyboard = isKeyboard,
                    IsGamepad = isGamepad,
                    IsMouse = isMouse
                });
            }
            catch
            {
                close(fd);
            }
        }

        IsAvailable = _devices.Count > 0;
        PermissionDenied = _devices.Count == 0 && deniedCount > 0;
    }

    private static unsafe bool TestBit(byte* bits, int bit)
    {
        int byteIdx = bit / 8;
        if (byteIdx < 0 || byteIdx >= 96) return false;
        return (bits[byteIdx] & (1 << (bit % 8))) != 0;
    }

    private unsafe void PollLoop()
    {
        var token = _cts.Token;
        var eventBuf = new InputEvent[64];
        DateTime lastRescan = DateTime.UtcNow;

        while (!token.IsCancellationRequested)
        {
            if (_devices.Count == 0)
            {
                Thread.Sleep(2000);
                if (!token.IsCancellationRequested) ScanDevices();
                continue;
            }

            if ((DateTime.UtcNow - lastRescan).TotalSeconds >= 10)
            {
                lastRescan = DateTime.UtcNow;
                // Only rescan if a device errored; hotplug check handled below
            }

            var fds = new PollFd[_devices.Count];
            for (int i = 0; i < _devices.Count; i++)
            {
                fds[i] = new PollFd { fd = _devices[i].Fd, events = POLLIN };
            }

            int ready = poll(fds, (nuint)fds.Length, 250);
            if (ready <= 0) continue;

            bool needRescan = false;
            fixed (InputEvent* pBuf = eventBuf)
            {
                int evSize = Marshal.SizeOf<InputEvent>();
                for (int i = 0; i < fds.Length; i++)
                {
                    if ((fds[i].revents & (0x0008 | 0x0010 | 0x0020)) != 0) // POLLERR|POLLHUP|POLLNVAL
                    {
                        needRescan = true;
                        continue;
                    }

                    if ((fds[i].revents & POLLIN) == 0) continue;

                    var dev = _devices[i];
                    while (true)
                    {
                        nint bytesRead = read(dev.Fd, pBuf, (nuint)(eventBuf.Length * evSize));
                        if (bytesRead <= 0) break;

                        int count = (int)bytesRead / evSize;
                        for (int e = 0; e < count; e++)
                        {
                            ProcessEvent(dev, in eventBuf[e]);
                        }
                    }
                }
            }

            if (needRescan && !token.IsCancellationRequested)
            {
                ScanDevices();
            }
        }
    }

    private void ProcessEvent(DeviceEntry dev, in InputEvent ev)
    {
        if (ev.type == EV_KEY)
        {
            bool pressed = ev.value == 1;
            bool released = ev.value == 0;
            if (!pressed && !released) return; // ignore key repeat (value == 2)

            if (LinuxKeyMap.TryMapEvdevKey(ev.code, out Keys key))
            {
                UpdateModifiers(key, pressed);

                if (pressed)
                {
                    Keys baseKey = key switch
                    {
                        Keys.LControlKey or Keys.RControlKey => Keys.ControlKey,
                        Keys.LMenu or Keys.RMenu => Keys.Menu,
                        Keys.LShiftKey or Keys.RShiftKey => Keys.ShiftKey,
                        _ => key
                    };
                    KeyPressed?.Invoke(baseKey | _modifiers);
                }
                return;
            }

            if (pressed && (dev.IsGamepad || dev.IsMouse) && LinuxKeyMap.TryMapEvdevButton(ev.code, out string btnName))
            {
                GamepadButtonPressed?.Invoke(dev.Name, btnName);
            }
        }
        else if (ev.type == EV_REL && ev.code == REL_WHEEL && dev.IsMouse && ev.value != 0)
        {
            GamepadButtonPressed?.Invoke(dev.Name, ev.value > 0 ? "Scroll_Up" : "Scroll_Down");
        }
        else if (ev.type == EV_ABS && dev.IsGamepad)
        {
            if (ev.code == ABS_HAT0X)
            {
                if (ev.value < 0 && dev.LastHatX >= 0) GamepadButtonPressed?.Invoke(dev.Name, "POV_0_Left");
                else if (ev.value > 0 && dev.LastHatX <= 0) GamepadButtonPressed?.Invoke(dev.Name, "POV_0_Right");
                dev.LastHatX = ev.value;
            }
            else if (ev.code == ABS_HAT0Y)
            {
                if (ev.value < 0 && dev.LastHatY >= 0) GamepadButtonPressed?.Invoke(dev.Name, "POV_0_Up");
                else if (ev.value > 0 && dev.LastHatY <= 0) GamepadButtonPressed?.Invoke(dev.Name, "POV_0_Down");
                dev.LastHatY = ev.value;
            }
        }
    }

    private void UpdateModifiers(Keys key, bool down)
    {
        Keys mod = key switch
        {
            Keys.LControlKey or Keys.RControlKey => Keys.Control,
            Keys.LMenu or Keys.RMenu => Keys.Alt,
            Keys.LShiftKey or Keys.RShiftKey => Keys.Shift,
            _ => Keys.None
        };

        if (mod == Keys.None) return;
        if (down) _modifiers |= mod;
        else _modifiers &= ~mod;
    }

    private void CloseAllDevices()
    {
        foreach (var d in _devices)
        {
            try { close(d.Fd); } catch { }
        }
        _devices.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _thread?.Join(500); } catch { }
        CloseAllDevices();
        _cts.Dispose();
    }
}
