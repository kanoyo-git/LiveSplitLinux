using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace LiveSplit.Linux.Native.Input;

public static class LinuxKeyMap
{
    // Linux input-event-codes.h KEY_* -> System.Windows.Forms.Keys
    private static readonly Dictionary<ushort, Keys> EvdevToKeys = new()
    {
        [1] = Keys.Escape,
        [2] = Keys.D1, [3] = Keys.D2, [4] = Keys.D3, [5] = Keys.D4, [6] = Keys.D5,
        [7] = Keys.D6, [8] = Keys.D7, [9] = Keys.D8, [10] = Keys.D9, [11] = Keys.D0,
        [12] = Keys.OemMinus, [13] = Keys.Oemplus, [14] = Keys.Back, [15] = Keys.Tab,
        [16] = Keys.Q, [17] = Keys.W, [18] = Keys.E, [19] = Keys.R, [20] = Keys.T,
        [21] = Keys.Y, [22] = Keys.U, [23] = Keys.I, [24] = Keys.O, [25] = Keys.P,
        [26] = Keys.OemOpenBrackets, [27] = Keys.OemCloseBrackets, [28] = Keys.Enter,
        [29] = Keys.LControlKey,
        [30] = Keys.A, [31] = Keys.S, [32] = Keys.D, [33] = Keys.F, [34] = Keys.G,
        [35] = Keys.H, [36] = Keys.J, [37] = Keys.K, [38] = Keys.L,
        [39] = Keys.OemSemicolon, [40] = Keys.OemQuotes, [41] = Keys.Oemtilde,
        [42] = Keys.LShiftKey, [43] = Keys.OemPipe,
        [44] = Keys.Z, [45] = Keys.X, [46] = Keys.C, [47] = Keys.V, [48] = Keys.B,
        [49] = Keys.N, [50] = Keys.M, [51] = Keys.Oemcomma, [52] = Keys.OemPeriod, [53] = Keys.OemQuestion,
        [54] = Keys.RShiftKey, [55] = Keys.Multiply, [56] = Keys.LMenu, [57] = Keys.Space, [58] = Keys.CapsLock,
        [59] = Keys.F1, [60] = Keys.F2, [61] = Keys.F3, [62] = Keys.F4, [63] = Keys.F5,
        [64] = Keys.F6, [65] = Keys.F7, [66] = Keys.F8, [67] = Keys.F9, [68] = Keys.F10,
        [69] = Keys.NumLock, [70] = Keys.Scroll,
        [71] = Keys.NumPad7, [72] = Keys.NumPad8, [73] = Keys.NumPad9, [74] = Keys.Subtract,
        [75] = Keys.NumPad4, [76] = Keys.NumPad5, [77] = Keys.NumPad6, [78] = Keys.Add,
        [79] = Keys.NumPad1, [80] = Keys.NumPad2, [81] = Keys.NumPad3,
        [82] = Keys.NumPad0, [83] = Keys.Decimal,
        [86] = Keys.OemBackslash, [87] = Keys.F11, [88] = Keys.F12,
        [96] = Keys.Enter, [97] = Keys.RControlKey, [98] = Keys.Divide, [99] = Keys.PrintScreen,
        [100] = Keys.RMenu, [102] = Keys.Home, [103] = Keys.Up, [104] = Keys.PageUp,
        [105] = Keys.Left, [106] = Keys.Right, [107] = Keys.End, [108] = Keys.Down,
        [109] = Keys.PageDown, [110] = Keys.Insert, [111] = Keys.Delete,
        [113] = Keys.VolumeMute, [114] = Keys.VolumeDown, [115] = Keys.VolumeUp,
        [119] = Keys.Pause,
        [125] = Keys.LWin, [126] = Keys.RWin, [127] = Keys.Apps,
        [163] = Keys.MediaNextTrack, [164] = Keys.MediaPlayPause, [165] = Keys.MediaPreviousTrack, [166] = Keys.MediaStop,
        [183] = Keys.F13, [184] = Keys.F14, [185] = Keys.F15, [186] = Keys.F16,
        [187] = Keys.F17, [188] = Keys.F18, [189] = Keys.F19, [190] = Keys.F20,
        [191] = Keys.F21, [192] = Keys.F22, [193] = Keys.F23, [194] = Keys.F24,
    };

    private static readonly Dictionary<ushort, string> EvdevGamepadButtons = new()
    {
        [0x130] = "Buttons0",  // BTN_SOUTH / A
        [0x131] = "Buttons1",  // BTN_EAST / B
        [0x132] = "Buttons2",  // BTN_C
        [0x133] = "Buttons3",  // BTN_NORTH / Y
        [0x134] = "Buttons4",  // BTN_WEST / X
        [0x135] = "Buttons5",  // BTN_Z
        [0x136] = "Buttons6",  // BTN_TL / LB
        [0x137] = "Buttons7",  // BTN_TR / RB
        [0x138] = "Buttons8",  // BTN_TL2 / LT
        [0x139] = "Buttons9",  // BTN_TR2 / RT
        [0x13A] = "Buttons10", // BTN_SELECT
        [0x13B] = "Buttons11", // BTN_START
        [0x13C] = "Buttons12", // BTN_MODE
        [0x13D] = "Buttons13", // BTN_THUMBL
        [0x13E] = "Buttons14", // BTN_THUMBR
        [0x220] = "POV_0_Up",    // BTN_DPAD_UP
        [0x221] = "POV_0_Down",  // BTN_DPAD_DOWN
        [0x222] = "POV_0_Left",  // BTN_DPAD_LEFT
        [0x223] = "POV_0_Right", // BTN_DPAD_RIGHT
        // Mouse buttons (beyond left/right)
        [0x112] = "Middle",    // BTN_MIDDLE
        [0x113] = "Buttons3",  // BTN_SIDE
        [0x114] = "Buttons4",  // BTN_EXTRA
    };

    public static bool TryMapEvdevKey(ushort code, out Keys key) => EvdevToKeys.TryGetValue(code, out key);

    public static bool TryMapEvdevButton(ushort code, out string buttonName)
    {
        if (EvdevGamepadButtons.TryGetValue(code, out buttonName)) return true;
        if (code >= 0x120 && code <= 0x12F)
        {
            buttonName = $"Buttons{code - 0x120}";
            return true;
        }
        buttonName = null;
        return false;
    }

    public static uint KeysToX11KeySym(Keys keyCode) => keyCode switch
    {
        >= Keys.A and <= Keys.Z => (uint)('a' + (keyCode - Keys.A)),
        >= Keys.D0 and <= Keys.D9 => (uint)('0' + (keyCode - Keys.D0)),
        >= Keys.F1 and <= Keys.F24 => (uint)(0xFFBE + (keyCode - Keys.F1)),
        >= Keys.NumPad0 and <= Keys.NumPad9 => (uint)(0xFFB0 + (keyCode - Keys.NumPad0)),
        Keys.Multiply => 0xFFAA,
        Keys.Add => 0xFFAB,
        Keys.Subtract => 0xFFAD,
        Keys.Decimal => 0xFFAE,
        Keys.Divide => 0xFFAF,
        Keys.Space => 0x0020,
        Keys.Enter => 0xFF0D,
        Keys.Escape => 0xFF1B,
        Keys.Tab => 0xFF09,
        Keys.Back => 0xFF08,
        Keys.Insert => 0xFF63,
        Keys.Delete => 0xFFFF,
        Keys.Home => 0xFF50,
        Keys.End => 0xFF57,
        Keys.PageUp => 0xFF55,
        Keys.PageDown => 0xFF56,
        Keys.Left => 0xFF51,
        Keys.Up => 0xFF52,
        Keys.Right => 0xFF53,
        Keys.Down => 0xFF54,
        Keys.Pause => 0xFF13,
        Keys.OemMinus => 0x002D,
        Keys.Oemplus => 0x003D,
        Keys.Oemcomma => 0x002C,
        Keys.OemPeriod => 0x002E,
        Keys.OemQuestion => 0x002F,
        Keys.OemSemicolon => 0x003B,
        Keys.OemQuotes => 0x0027,
        Keys.Oemtilde => 0x0060,
        Keys.OemOpenBrackets => 0x005B,
        Keys.OemCloseBrackets => 0x005D,
        Keys.OemPipe => 0x005C,
        _ => 0
    };

    /// <summary>
    /// Converts a System.Windows.Forms.Keys value to an XDG GlobalShortcuts preferred_trigger string
    /// (e.g. "CTRL+SHIFT+KP_1" or "F5").
    /// </summary>
    public static string KeysToXdgTrigger(Keys keyData)
    {
        var parts = new List<string>();
        if (keyData.HasFlag(Keys.Control)) parts.Add("CTRL");
        if (keyData.HasFlag(Keys.Alt)) parts.Add("ALT");
        if (keyData.HasFlag(Keys.Shift)) parts.Add("SHIFT");

        Keys code = keyData & Keys.KeyCode;
        string keyName = code switch
        {
            >= Keys.NumPad0 and <= Keys.NumPad9 => $"KP_{code - Keys.NumPad0}",
            >= Keys.D0 and <= Keys.D9 => $"{code - Keys.D0}",
            >= Keys.A and <= Keys.Z => code.ToString().ToLowerInvariant(),
            >= Keys.F1 and <= Keys.F24 => code.ToString(),
            Keys.Add => "KP_Add",
            Keys.Subtract => "KP_Subtract",
            Keys.Multiply => "KP_Multiply",
            Keys.Divide => "KP_Divide",
            Keys.Decimal => "KP_Decimal",
            Keys.Space => "space",
            Keys.Enter => "Return",
            Keys.Escape => "Escape",
            Keys.Tab => "Tab",
            Keys.Back => "BackSpace",
            Keys.Insert => "Insert",
            Keys.Delete => "Delete",
            Keys.Home => "Home",
            Keys.End => "End",
            Keys.PageUp => "Page_Up",
            Keys.PageDown => "Page_Down",
            Keys.Left => "Left",
            Keys.Up => "Up",
            Keys.Right => "Right",
            Keys.Down => "Down",
            Keys.Pause => "Pause",
            _ => code.ToString()
        };

        parts.Add(keyName);
        return string.Join('+', parts);
    }
}
