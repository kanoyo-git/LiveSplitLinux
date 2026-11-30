using System;
using System.ComponentModel;
using System.Drawing;

namespace System.Windows.Forms
{
    [Flags]
    public enum Keys
    {
        KeyCode = 0xFFFF,
        Modifiers = -65536,
        None = 0,
        LButton = 1,
        RButton = 2,
        Cancel = 3,
        MButton = 4,
        XButton1 = 5,
        XButton2 = 6,
        Back = 8,
        Tab = 9,
        LineFeed = 10,
        Clear = 12,
        Return = 13,
        Enter = 13,
        ShiftKey = 16,
        ControlKey = 17,
        Menu = 18,
        Pause = 19,
        Capital = 20,
        CapsLock = 20,
        Escape = 27,
        Space = 32,
        Prior = 33,
        PageUp = 33,
        Next = 34,
        PageDown = 34,
        End = 35,
        Home = 36,
        Left = 37,
        Up = 38,
        Right = 39,
        Down = 40,
        Select = 41,
        Print = 42,
        Execute = 43,
        Snapshot = 44,
        PrintScreen = 44,
        Insert = 45,
        Delete = 46,
        Help = 47,
        D0 = 48,
        D1 = 49,
        D2 = 50,
        D3 = 51,
        D4 = 52,
        D5 = 53,
        D6 = 54,
        D7 = 55,
        D8 = 56,
        D9 = 57,
        A = 65,
        B = 66,
        C = 67,
        D = 68,
        E = 69,
        F = 70,
        G = 71,
        H = 72,
        I = 73,
        J = 74,
        K = 75,
        L = 76,
        M = 77,
        N = 78,
        O = 79,
        P = 80,
        Q = 81,
        R = 82,
        S = 83,
        T = 84,
        U = 85,
        V = 86,
        W = 87,
        X = 88,
        Y = 89,
        Z = 90,
        LWin = 91,
        RWin = 92,
        Apps = 93,
        Sleep = 95,
        NumPad0 = 96,
        NumPad1 = 97,
        NumPad2 = 98,
        NumPad3 = 99,
        NumPad4 = 100,
        NumPad5 = 101,
        NumPad6 = 102,
        NumPad7 = 103,
        NumPad8 = 104,
        NumPad9 = 105,
        Multiply = 106,
        Add = 107,
        Separator = 108,
        Subtract = 109,
        Decimal = 110,
        Divide = 111,
        F1 = 112,
        F2 = 113,
        F3 = 114,
        F4 = 115,
        F5 = 116,
        F6 = 117,
        F7 = 118,
        F8 = 119,
        F9 = 120,
        F10 = 121,
        F11 = 122,
        F12 = 123,
        F13 = 124,
        F14 = 125,
        F15 = 126,
        F16 = 127,
        F17 = 128,
        F18 = 129,
        F19 = 130,
        F20 = 131,
        F21 = 132,
        F22 = 133,
        F23 = 134,
        F24 = 135,
        NumLock = 144,
        Scroll = 145,
        LShiftKey = 160,
        RShiftKey = 161,
        LControlKey = 162,
        RControlKey = 163,
        LMenu = 164,
        RMenu = 165,
        BrowserBack = 166,
        BrowserForward = 167,
        BrowserRefresh = 168,
        BrowserStop = 169,
        BrowserSearch = 170,
        BrowserFavorites = 171,
        BrowserHome = 172,
        VolumeMute = 173,
        VolumeDown = 174,
        VolumeUp = 175,
        MediaNextTrack = 176,
        MediaPreviousTrack = 177,
        MediaStop = 178,
        MediaPlayPause = 179,
        OemSemicolon = 186,
        Oem1 = 186,
        Oemplus = 187,
        Oemcomma = 188,
        OemMinus = 189,
        OemPeriod = 190,
        OemQuestion = 191,
        Oem2 = 191,
        Oemtilde = 192,
        Oem3 = 192,
        OemOpenBrackets = 219,
        Oem4 = 219,
        OemPipe = 220,
        Oem5 = 220,
        OemCloseBrackets = 221,
        Oem6 = 221,
        OemQuotes = 222,
        Oem7 = 222,
        Oem8 = 223,
        OemBackslash = 226,
        Oem102 = 226,
        Shift = 0x10000,
        Control = 0x20000,
        Alt = 0x40000
    }

    public enum DialogResult
    {
        None = 0,
        OK = 1,
        Cancel = 2,
        Abort = 3,
        Retry = 4,
        Ignore = 5,
        Yes = 6,
        No = 7
    }

    public enum MessageBoxButtons
    {
        OK = 0,
        OKCancel = 1,
        AbortRetryIgnore = 2,
        YesNoCancel = 3,
        YesNo = 4,
        RetryCancel = 5
    }

    public enum MessageBoxIcon
    {
        None = 0,
        Hand = 16,
        Stop = 16,
        Error = 16,
        Question = 32,
        Exclamation = 48,
        Warning = 48,
        Asterisk = 64,
        Information = 64
    }

    public enum MessageBoxDefaultButton
    {
        Button1 = 0,
        Button2 = 256,
        Button3 = 512
    }

    [Flags]
    public enum MouseButtons
    {
        None = 0,
        Left = 0x100000,
        Right = 0x200000,
        Middle = 0x400000,
        XButton1 = 0x800000,
        XButton2 = 0x1000000
    }

    [Flags]
    public enum TextFormatFlags
    {
        Default = 0,
        Top = 0,
        Left = 0,
        HorizontalCenter = 1,
        Right = 2,
        VerticalCenter = 4,
        Bottom = 8,
        WordBreak = 16,
        SingleLine = 32,
        ExpandTabs = 64,
        NoClipping = 256,
        NoPrefix = 2048,
        NoPadding = 0x10000000
    }

    public enum DockStyle { None = 0, Top = 1, Bottom = 2, Left = 3, Right = 4, Fill = 5 }

    [Flags]
    public enum AnchorStyles { None = 0, Top = 1, Bottom = 2, Left = 4, Right = 8 }

    public enum FlatStyle { Flat = 0, Popup = 1, Standard = 2, System = 3 }
    public enum BorderStyle { None = 0, FixedSingle = 1, Fixed3D = 2 }
    public enum AutoSizeMode { GrowAndShrink = 0, GrowOnly = 1 }
    public enum AutoScaleMode { None = 0, Font = 1, Dpi = 2, Inherit = 3 }
    public enum CheckState { Unchecked = 0, Checked = 1, Indeterminate = 2 }
    public enum ComboBoxStyle { Simple = 0, DropDown = 1, DropDownList = 2 }
    public enum FlowDirection { LeftToRight = 0, TopDown = 1, RightToLeft = 2, BottomUp = 3 }
    public enum SizeType { AutoSize = 0, Absolute = 1, Percent = 2 }
    public enum HorizontalAlignment { Left = 0, Right = 1, Center = 2 }
    public enum ScrollBars { None = 0, Horizontal = 1, Vertical = 2, Both = 3 }
    public enum SortOrder { None = 0, Ascending = 1, Descending = 2 }
    public enum SelectionMode { None = 0, One = 1, MultiSimple = 2, MultiExtended = 3 }
    public enum PictureBoxSizeMode { Normal = 0, StretchImage = 1, AutoSize = 2, CenterImage = 3, Zoom = 4 }
    public enum TickStyle { None = 0, TopLeft = 1, BottomRight = 2, Both = 3 }
    public enum FormBorderStyle { None = 0, FixedSingle = 1, Fixed3D = 2, FixedDialog = 3, Sizable = 4, FixedToolWindow = 5, SizableToolWindow = 6 }
    public enum FormStartPosition { Manual = 0, CenterScreen = 1, WindowsDefaultLocation = 2, WindowsDefaultBounds = 3, CenterParent = 4 }
    public enum FormWindowState { Normal = 0, Minimized = 1, Maximized = 2 }
    public enum DataSourceUpdateMode { OnValidation = 0, OnPropertyChanged = 1, Never = 2 }
    public enum TreeViewAction { Unknown = 0, ByKeyboard = 1, ByMouse = 2, Collapse = 3, Expand = 4 }
    public enum Appearance { Normal = 0, Button = 1 }
    public enum RightToLeft { No = 0, Yes = 1, Inherit = 2 }
    public enum ImeMode { Inherit = -1, NoControl = 0, On = 1, Off = 2, Disable = 3 }
    public enum ImageLayout { None = 0, Tile = 1, Center = 2, Stretch = 3, Zoom = 4 }
    public enum RichTextBoxScrollBars { None = 0, Horizontal = 1, Vertical = 2, Both = 3, ForcedHorizontal = 17, ForcedVertical = 18, ForcedBoth = 19 }
    public enum AutoCompleteMode { None = 0, Suggest = 1, Append = 2, SuggestAppend = 3 }
    public enum AutoCompleteSource { None = 128, FileSystem = 1, HistoryList = 2, RecentlyUsedList = 4, AllUrl = 6, AllSystemSources = 7, FileSystemDirectories = 32, CustomSource = 64 }
    public enum TabAlignment { Top = 0, Bottom = 1, Left = 2, Right = 3 }
    public enum DrawMode { Normal = 0, OwnerDrawFixed = 1, OwnerDrawVariable = 2 }
    public enum CharacterCasing { Normal = 0, Upper = 1, Lower = 2 }

    [Flags]
    public enum DragDropEffects { None = 0, Copy = 1, Move = 2, Link = 4, Scroll = int.MinValue, All = -2147483645 }

    public struct Padding : IEquatable<Padding>
    {
        public static readonly Padding Empty = new(0);
        public int Left { get; set; }
        public int Top { get; set; }
        public int Right { get; set; }
        public int Bottom { get; set; }

        public int All
        {
            get => Left == Top && Top == Right && Right == Bottom ? Left : -1;
            set => Left = Top = Right = Bottom = value;
        }

        public int Horizontal => Left + Right;
        public int Vertical => Top + Bottom;

        public Padding(int all) { Left = Top = Right = Bottom = all; }
        public Padding(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }

        public bool Equals(Padding other) => Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
        public override bool Equals(object obj) => obj is Padding p && Equals(p);
        public override int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);
        public static bool operator ==(Padding a, Padding b) => a.Equals(b);
        public static bool operator !=(Padding a, Padding b) => !a.Equals(b);
    }

    public class KeyEventArgs : EventArgs
    {
        public Keys KeyData { get; }
        public Keys KeyCode => KeyData & Keys.KeyCode;
        public int KeyValue => (int)KeyCode;
        public Keys Modifiers => KeyData & Keys.Modifiers;
        public bool Alt => (KeyData & Keys.Alt) == Keys.Alt;
        public bool Control => (KeyData & Keys.Control) == Keys.Control;
        public bool Shift => (KeyData & Keys.Shift) == Keys.Shift;
        public bool Handled { get; set; }
        public bool SuppressKeyPress { get; set; }

        public KeyEventArgs(Keys keyData) { KeyData = keyData; }
    }

    public delegate void KeyEventHandler(object sender, KeyEventArgs e);

    public class KeyPressEventArgs : EventArgs
    {
        public char KeyChar { get; set; }
        public bool Handled { get; set; }
        public KeyPressEventArgs(char keyChar) { KeyChar = keyChar; }
    }

    public delegate void KeyPressEventHandler(object sender, KeyPressEventArgs e);

    public class MouseEventArgs : EventArgs
    {
        public MouseButtons Button { get; }
        public int Clicks { get; }
        public int X { get; }
        public int Y { get; }
        public int Delta { get; }
        public Point Location => new(X, Y);

        public MouseEventArgs(MouseButtons button, int clicks, int x, int y, int delta)
        {
            Button = button; Clicks = clicks; X = x; Y = y; Delta = delta;
        }
    }

    public delegate void MouseEventHandler(object sender, MouseEventArgs e);

    public class PaintEventArgs : EventArgs, IDisposable
    {
        public Graphics Graphics { get; }
        public Rectangle ClipRectangle { get; }
        public PaintEventArgs(Graphics graphics, Rectangle clipRect) { Graphics = graphics; ClipRectangle = clipRect; }
        public void Dispose() { }
    }

    public delegate void PaintEventHandler(object sender, PaintEventArgs e);

    public class DragEventArgs : EventArgs
    {
        public IDataObject Data { get; }
        public int KeyState { get; }
        public int X { get; }
        public int Y { get; }
        public DragDropEffects AllowedEffect { get; }
        public DragDropEffects Effect { get; set; }

        public DragEventArgs(IDataObject data, int keyState, int x, int y, DragDropEffects allowedEffect, DragDropEffects effect)
        {
            Data = data; KeyState = keyState; X = x; Y = y; AllowedEffect = allowedEffect; Effect = effect;
        }
    }

    public delegate void DragEventHandler(object sender, DragEventArgs e);

    public interface IDataObject
    {
        object GetData(string format);
        object GetData(string format, bool autoConvert);
        object GetData(Type format);
        bool GetDataPresent(string format);
        bool GetDataPresent(Type format);
    }

    public struct Message
    {
        public IntPtr HWnd { get; set; }
        public int Msg { get; set; }
        public IntPtr WParam { get; set; }
        public IntPtr LParam { get; set; }
        public IntPtr Result { get; set; }
    }

    public static class DataFormats
    {
        public const string FileDrop = "FileDrop";
        public const string Text = "Text";
        public const string UnicodeText = "UnicodeText";
    }

    public class TreeViewEventArgs : EventArgs
    {
        public TreeNode Node { get; }
        public TreeViewAction Action { get; }
        public TreeViewEventArgs(TreeNode node, TreeViewAction action = TreeViewAction.Unknown) { Node = node; Action = action; }
    }

    public delegate void TreeViewEventHandler(object sender, TreeViewEventArgs e);

    public class TreeViewCancelEventArgs : CancelEventArgs
    {
        public TreeNode Node { get; }
        public TreeViewAction Action { get; }
        public TreeViewCancelEventArgs(TreeNode node, bool cancel, TreeViewAction action) : base(cancel) { Node = node; Action = action; }
    }

    public delegate void TreeViewCancelEventHandler(object sender, TreeViewCancelEventArgs e);

    public class TreeNodeMouseClickEventArgs : MouseEventArgs
    {
        public TreeNode Node { get; }
        public TreeNodeMouseClickEventArgs(TreeNode node, MouseButtons button, int clicks, int x, int y)
            : base(button, clicks, x, y, 0) { Node = node; }
    }

    public delegate void TreeNodeMouseClickEventHandler(object sender, TreeNodeMouseClickEventArgs e);

    public class ListControlConvertEventArgs : EventArgs
    {
        public object ListItem { get; }
        public object Value { get; set; }
        public Type DesiredType { get; }
        public ListControlConvertEventArgs(object value, Type desiredType, object listItem)
        {
            Value = value; DesiredType = desiredType; ListItem = listItem;
        }
    }

    public delegate void ListControlConvertEventHandler(object sender, ListControlConvertEventArgs e);

    public class ItemCheckEventArgs : EventArgs
    {
        public int Index { get; }
        public CheckState NewValue { get; set; }
        public CheckState CurrentValue { get; }
        public ItemCheckEventArgs(int index, CheckState newCheckValue, CheckState currentValue)
        {
            Index = index; NewValue = newCheckValue; CurrentValue = currentValue;
        }
    }

    public delegate void ItemCheckEventHandler(object sender, ItemCheckEventArgs e);

    public class LinkLabelLinkClickedEventArgs : EventArgs
    {
        public LinkLabel.Link Link { get; }
        public MouseButtons Button { get; }
        public LinkLabelLinkClickedEventArgs(LinkLabel.Link link, MouseButtons button = MouseButtons.Left) { Link = link; Button = button; }
    }

    public delegate void LinkLabelLinkClickedEventHandler(object sender, LinkLabelLinkClickedEventArgs e);

    public class FormClosingEventArgs : CancelEventArgs
    {
        public CloseReason CloseReason { get; }
        public FormClosingEventArgs(CloseReason closeReason, bool cancel) : base(cancel) { CloseReason = closeReason; }
    }

    public delegate void FormClosingEventHandler(object sender, FormClosingEventArgs e);

    public enum CloseReason { None = 0, WindowsShutDown = 1, MdiFormClosing = 2, UserClosing = 3, TaskManagerClosing = 4, FormOwnerClosing = 5, ApplicationExitCall = 6 }

    public class LayoutEventArgs : EventArgs
    {
        public Control AffectedControl { get; }
        public string AffectedProperty { get; }
        public LayoutEventArgs(Control affectedControl, string affectedProperty) { AffectedControl = affectedControl; AffectedProperty = affectedProperty; }
    }

    public delegate void LayoutEventHandler(object sender, LayoutEventArgs e);

    public interface IWin32Window
    {
        IntPtr Handle { get; }
    }
}
