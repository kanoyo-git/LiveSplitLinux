using LiveSplit.Linux.Native.Input;
using LiveSplit.Options;
using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace LiveSplit.Model.Input;

public delegate void EventHandlerT<T>(object sender, T value);

public struct GamepadButton
{
    public string GamepadName;
    public string Button;

    public GamepadButton(string gamepadName, string button)
    {
        GamepadName = gamepadName;
        Button = button;
    }

    public static bool operator ==(GamepadButton a, GamepadButton b)
        => a.GamepadName == b.GamepadName && a.Button == b.Button;

    public static bool operator !=(GamepadButton a, GamepadButton b) => !(a == b);

    public override readonly bool Equals(object obj)
        => obj is GamepadButton button && this == button;

    public override readonly int GetHashCode()
        => (GamepadName?.GetHashCode() ?? 0) ^ (Button?.GetHashCode() ?? 0);
}

public class KeyOrButton
{
    public bool IsButton { get; protected set; }
    public bool IsKey { get => !IsButton; set => IsButton = !value; }

    public Keys Key { get; protected set; }
    public GamepadButton Button { get; protected set; }

    public KeyOrButton(Keys key)
    {
        Key = key;
        IsKey = true;
    }

    public KeyOrButton(GamepadButton button)
    {
        Button = button;
        IsButton = true;
    }

    public KeyOrButton(string stringRepresentation)
    {
        if (stringRepresentation.Contains(' ') && !stringRepresentation.Contains(", "))
        {
            string[] split = stringRepresentation.Split([' '], 2);
            Button = new GamepadButton(split[1], split[0]);
            IsButton = true;
        }
        else
        {
            Key = (Keys)Enum.Parse(typeof(Keys), stringRepresentation, true);
            IsKey = true;
        }
    }

    public override string ToString()
        => IsKey ? Key.ToString() : Button.Button + " " + Button.GamepadName;

    public static bool operator ==(KeyOrButton a, KeyOrButton b)
    {
        if (a is null && b is null) return true;
        if (a is null || b is null) return false;
        if (a.IsKey && b.IsKey) return a.Key == b.Key;
        if (a.IsButton && b.IsButton) return a.Button == b.Button;
        return false;
    }

    public static bool operator !=(KeyOrButton a, KeyOrButton b) => !(a == b);
    public override bool Equals(object obj) => obj is KeyOrButton other && this == other;
    public override int GetHashCode() => IsKey ? Key.GetHashCode() : Button.GetHashCode();
}

public class KeyboardHook
{
    public event KeyEventHandler KeyPressed;
    public void RegisterHotKey(Keys key) => LinuxInputManager.Instance.RegisterHotkey(key);
    public void UnregisterAllHotkeys() => LinuxInputManager.Instance.UnregisterAllHotkeys();
    public void Poll() { }
    internal void Raise(Keys k) => KeyPressed?.Invoke(this, new KeyEventArgs(k));
}

[Flags]
public enum ModifierKeys : uint
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}

public class HotkeyHook
{
    public static HotkeyHook Instance { get; } = new();
    public event KeyEventHandler KeyPressed;
    public void RegisterHotKey(Keys key) => LinuxInputManager.Instance.RegisterHotkey(key);
    public void RegisterHotKey(ModifierKeys modifier, Keys key)
    {
        Keys combined = key;
        if (modifier.HasFlag(ModifierKeys.Control)) combined |= Keys.Control;
        if (modifier.HasFlag(ModifierKeys.Alt)) combined |= Keys.Alt;
        if (modifier.HasFlag(ModifierKeys.Shift)) combined |= Keys.Shift;
        LinuxInputManager.Instance.RegisterHotkey(combined);
    }
    public void UnregisterAllHotkeys() => LinuxInputManager.Instance.UnregisterAllHotkeys();
    internal void Raise(Keys k) => KeyPressed?.Invoke(this, new KeyEventArgs(k));
}

public class LowLevelKeyboardHook
{
    public int HookState { get; set; }
    public event KeyEventHandler KeyPressed;

    private readonly HashSet<Keys> _registeredKeys = [];

    public LowLevelKeyboardHook()
    {
        LinuxInputManager.Instance.RegisteredKeyPressed += OnRegisteredKeyPressed;
    }

    private void OnRegisteredKeyPressed(Keys key)
    {
        if (_registeredKeys.Contains(key))
        {
            KeyPressed?.Invoke(this, new KeyEventArgs(key));
        }
    }

    public void RegisterHotKey(Keys key)
    {
        _registeredKeys.Add(key);
        LinuxInputManager.Instance.RegisterHotkey(key);
    }

    public void UnregisterAllHotkeys()
    {
        _registeredKeys.Clear();
        LinuxInputManager.Instance.UnregisterAllHotkeys();
    }

    public void Poll() { }
}

public class GamepadHook
{
    public event EventHandlerT<GamepadButton> ButtonPressed;

    public GamepadHook()
    {
        LinuxInputManager.Instance.GamepadButtonPressed += (dev, btn) =>
        {
            ButtonPressed?.Invoke(this, new GamepadButton(dev, btn));
        };
    }

    public object GetMouse() => null;
    public void Poll() { }
}

public class CompositeHook
{
    protected LowLevelKeyboardHook KeyboardHook { get; set; }
    protected GamepadHook GamepadHook { get; set; }
    protected List<GamepadButton> RegisteredButtons { get; set; }

    private bool _allowGamepads;
    private bool _initializeEventCalled;

    public bool AllowGamepads
    {
        get => _allowGamepads;
        set
        {
            _allowGamepads = value;
            LinuxInputManager.Instance.AllowGamepads = value;
            if (value && GamepadHook == null)
            {
                GamepadHook = new GamepadHook();
                GamepadHook.ButtonPressed += GamepadHook_ButtonPressed;
                LinuxInputManager.Instance.EnsureStarted();
            }
            CallInitializeEvent();
        }
    }

    public event KeyEventHandler KeyPressed;
    public event EventHandlerT<GamepadButton> ButtonPressed;
    public event EventHandlerT<GamepadButton> AnyGamepadButtonPressed;
    public event EventHandlerT<KeyOrButton> KeyOrButtonPressed;
    public event EventHandler GamepadHookInitialized;

    public CompositeHook() : this(false) { }

    public CompositeHook(bool allowGamepads)
    {
        KeyboardHook = new LowLevelKeyboardHook();
        RegisteredButtons = [];
        KeyboardHook.KeyPressed += KeyboardHook_KeyPressed;
        AllowGamepads = allowGamepads;
    }

    public object GetMouse() => null;

    private void CallInitializeEvent()
    {
        if (!_initializeEventCalled && GamepadHookInitialized != null)
        {
            _initializeEventCalled = true;
            GamepadHookInitialized.Invoke(this, EventArgs.Empty);
        }
    }

    private void KeyboardHook_KeyPressed(object sender, KeyEventArgs e)
    {
        KeyPressed?.Invoke(this, e);
        KeyOrButtonPressed?.Invoke(this, new KeyOrButton(e.KeyCode | e.Modifiers));
    }

    private void GamepadHook_ButtonPressed(object sender, GamepadButton e)
    {
        AnyGamepadButtonPressed?.Invoke(this, e);

        if (RegisteredButtons.Contains(e))
        {
            ButtonPressed?.Invoke(this, e);
            KeyOrButtonPressed?.Invoke(this, new KeyOrButton(e));
        }
    }

    public void RegisterHotKey(Keys key) => KeyboardHook.RegisterHotKey(key);
    public void RegisterGamepadButton(string gamePadName, string button) => RegisterGamepadButton(new GamepadButton(gamePadName, button));
    public void RegisterGamepadButton(GamepadButton button) => RegisteredButtons.Add(button);

    public void RegisterHotKey(KeyOrButton keyOrButton)
    {
        if (keyOrButton == null) return;
        if (keyOrButton.IsKey) RegisterHotKey(keyOrButton.Key);
        else RegisterGamepadButton(keyOrButton.Button);
    }

    public void Poll() => KeyboardHook.Poll();

    public void UnregisterAllHotkeys()
    {
        RegisteredButtons.Clear();
        KeyboardHook.UnregisterAllHotkeys();
    }
}
