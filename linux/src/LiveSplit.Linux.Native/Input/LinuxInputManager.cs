using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LiveSplit.Linux.Native.Input;

public enum LinuxHotkeyBackendMode
{
    Auto,
    Evdev,
    XdgPortal,
    X11,
    WindowOnly
}

/// <summary>
/// Coordinates Linux global hotkeys and gamepads across Wayland (xdg-desktop-portal),
/// Linux evdev (/dev/input/event*), and X11 (libX11), with automatic deduplication.
/// </summary>
public sealed class LinuxInputManager : IDisposable
{
    public static LinuxInputManager Instance { get; } = new();

    private readonly object _lock = new();
    private readonly HashSet<Keys> _registeredKeys = [];
    private readonly Dictionary<Keys, DateTime> _lastFired = [];

    private EvdevInputBackend _evdev;
    private XdgGlobalShortcutsBackend _portal;
    private X11HotkeyBackend _x11;
    private bool _started;
    private bool _disposed;

    public LinuxHotkeyBackendMode BackendMode { get; set; } = LinuxHotkeyBackendMode.Auto;
    public bool AllowGamepads { get; set; }

    public bool IsWaylandSession =>
        string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
        || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    public bool EvdevAvailable => _evdev?.IsAvailable ?? false;
    public bool EvdevPermissionDenied => _evdev?.PermissionDenied ?? false;
    public bool PortalAvailable => _portal?.IsAvailable ?? false;
    public bool X11Available => _x11?.IsAvailable ?? false;

    public string ActiveBackendsSummary
    {
        get
        {
            var active = new List<string>();
            if (EvdevAvailable) active.Add($"evdev ({_evdev.OpenDeviceCount} devices)");
            if (PortalAvailable) active.Add("xdg-portal GlobalShortcuts");
            if (X11Available) active.Add("X11 XGrabKey");
            if (active.Count == 0) active.Add("Window-only (focused)");
            return string.Join(" + ", active);
        }
    }

    public event Action<Keys> GlobalKeyPressed;
    public event Action<Keys> RegisteredKeyPressed;
    public event Action<string, string> GamepadButtonPressed;

    public void EnsureStarted()
    {
        lock (_lock)
        {
            if (_started || _disposed) return;
            _started = true;
        }

        // 1. Evdev (best for keyboards + gamepads + fullscreen Proton games if /dev/input readable)
        if (BackendMode is LinuxHotkeyBackendMode.Auto or LinuxHotkeyBackendMode.Evdev)
        {
            _evdev = new EvdevInputBackend();
            _evdev.KeyPressed += OnBackendKeyPressed;
            _evdev.GamepadButtonPressed += OnBackendGamepadPressed;
            _evdev.Start();
        }

        // 2. XDG Desktop Portal GlobalShortcuts (native Wayland without elevated perms)
        if (BackendMode is LinuxHotkeyBackendMode.Auto or LinuxHotkeyBackendMode.XdgPortal)
        {
            if (IsWaylandSession || BackendMode == LinuxHotkeyBackendMode.XdgPortal)
            {
                _portal = new XdgGlobalShortcutsBackend();
                _portal.KeyPressed += OnBackendKeyPressed;
                _ = Task.Run(async () =>
                {
                    if (await _portal.InitializeAsync().ConfigureAwait(false))
                    {
                        await SyncPortalBindingsAsync().ConfigureAwait(false);
                    }
                });
            }
        }

        // 3. X11 XGrabKey (native X11 session, or explicit X11 mode)
        if (BackendMode == LinuxHotkeyBackendMode.X11 || (BackendMode == LinuxHotkeyBackendMode.Auto && !IsWaylandSession))
        {
            _x11 = new X11HotkeyBackend();
            _x11.KeyPressed += OnBackendKeyPressed;
            _x11.Start();
        }
    }

    public void RegisterHotkey(Keys key)
    {
        if (key == Keys.None) return;
        EnsureStarted();
        lock (_lock)
        {
            _registeredKeys.Add(key);
        }
        _x11?.RegisterHotkey(key);
        if (_portal?.IsAvailable == true)
        {
            _ = SyncPortalBindingsAsync();
        }
    }

    public void UnregisterAllHotkeys()
    {
        lock (_lock)
        {
            _registeredKeys.Clear();
        }
        _x11?.UnregisterAll();
    }

    /// <summary>
    /// Allows the Avalonia window to forward key presses when focused (fallback when global backends unavailable).
    /// </summary>
    public void InjectWindowKeyPress(Keys key)
    {
        OnBackendKeyPressed(key);
    }

    private async Task SyncPortalBindingsAsync()
    {
        if (_portal == null || !_portal.IsAvailable) return;
        List<(string, string, Keys)> list;
        lock (_lock)
        {
            list = _registeredKeys
                .Select((k, idx) => ($"livesplit_key_{(int)k}", $"LiveSplit Hotkey ({k})", k))
                .ToList();
        }
        if (list.Count > 0)
        {
            await _portal.BindHotkeysAsync(list).ConfigureAwait(false);
        }
    }

    private void OnBackendKeyPressed(Keys key)
    {
        // Deduplicate if multiple backends (e.g. evdev + portal or evdev + window) fire within 35ms
        lock (_lock)
        {
            DateTime now = DateTime.UtcNow;
            if (_lastFired.TryGetValue(key, out DateTime prev) && (now - prev).TotalMilliseconds < 35)
                return;
            _lastFired[key] = now;
        }

        GlobalKeyPressed?.Invoke(key);

        bool isRegistered;
        lock (_lock) { isRegistered = _registeredKeys.Contains(key); }
        if (isRegistered)
        {
            RegisteredKeyPressed?.Invoke(key);
        }
    }

    private void OnBackendGamepadPressed(string deviceName, string buttonName)
    {
        if (!AllowGamepads) return;
        GamepadButtonPressed?.Invoke(deviceName, buttonName);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _evdev?.Dispose();
        _portal?.Dispose();
        _x11?.Dispose();
    }
}
