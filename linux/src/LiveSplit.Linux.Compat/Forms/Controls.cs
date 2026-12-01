#pragma warning disable CS0067
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using SkiaSharp;

namespace LiveSplit.Linux.Compat
{
    /// <summary>
    /// Hooks set by the Avalonia Linux UI layer so upstream components calling
    /// MessageBox, OpenFileDialog, ColorPickerDialog, FontDialog, or Form.Invoke
    /// run seamlessly on the native Linux UI thread with native dialogs.
    /// </summary>
    public static class LinuxUiBridge
    {
        public static Func<bool> IsOnUiThread { get; set; } = () => true;
        public static Action<Action> PostToUiThread { get; set; } = a => a();
        public static Func<Func<object>, object> InvokeOnUiThread { get; set; } = f => f();

        public static Func<string, string, System.Windows.Forms.MessageBoxButtons, System.Windows.Forms.MessageBoxIcon, System.Windows.Forms.DialogResult> ShowMessageBox { get; set; }
            = (text, caption, buttons, icon) =>
            {
                Console.Error.WriteLine($"[MessageBox/{icon}] {caption}: {text}");
                return System.Windows.Forms.DialogResult.OK;
            };

        public static Func<string, string, bool, (System.Windows.Forms.DialogResult Result, string Path)> ShowOpenFileDialog { get; set; }
            = (_, _, _) => (System.Windows.Forms.DialogResult.Cancel, null);

        public static Func<string, string, string, (System.Windows.Forms.DialogResult Result, string Path)> ShowSaveFileDialog { get; set; }
            = (_, _, _) => (System.Windows.Forms.DialogResult.Cancel, null);

        public static Func<Color, (System.Windows.Forms.DialogResult Result, Color Color)> ShowColorDialog { get; set; }
            = c => (System.Windows.Forms.DialogResult.Cancel, c);

        public static Func<Font, (System.Windows.Forms.DialogResult Result, Font Font)> ShowFontDialog { get; set; }
            = f => (System.Windows.Forms.DialogResult.Cancel, f);

        /// <summary>InputBox: title, prompts (one or two lines), values → result and values.</summary>
        public static Func<string, string[], string[], (System.Windows.Forms.DialogResult Result, string[] Values)> ShowInputBox { get; set; }
            = (_, _, values) => (System.Windows.Forms.DialogResult.Cancel, values);

        /// <summary>LoginBox: title, user prompt, password prompt, user, password, remember.</summary>
        public static Func<string, string, string, string, string, bool, (System.Windows.Forms.DialogResult Result, string User, string Password, bool Remember)> ShowLoginBox { get; set; }
            = (_, _, _, user, password, remember) => (System.Windows.Forms.DialogResult.Cancel, user, password, remember);

        /// <summary>
        /// A search-and-pick list (upstream TwitchGameResolveDialog): title, first query, search(query) → names,
        /// "none" allowed. Result OK with the picked index into the last search, -1 for "none"; Cancel.
        /// </summary>
        public static Func<string, string, Func<string, System.Collections.Generic.IList<string>>, bool, (System.Windows.Forms.DialogResult Result, int Index)> ShowSearchChoice { get; set; }
            = (_, _, _, _) => (System.Windows.Forms.DialogResult.Cancel, -1);

        /// <summary>The desktop clipboard: text, and an image as PNG bytes.</summary>
        public static Action<string> SetClipboardText { get; set; } = _ => { };
        public static Action<byte[]> SetClipboardPng { get; set; } = _ => { };

        /// <summary>Opens a link or file in the desktop's default application (xdg-open).</summary>
        public static Action<string> OpenUrl { get; set; } = url =>
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(url);
                System.Diagnostics.Process.Start(psi)?.Dispose();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[OpenUrl] {url}: {ex.Message}");
            }
        };
    }
}

namespace System.Windows.Forms
{
    public sealed class Binding
    {
        public string PropertyName { get; }
        public object DataSource { get; }
        public string DataMember { get; }
        public bool FormattingEnabled { get; set; }
        public DataSourceUpdateMode DataSourceUpdateMode { get; set; }
        public Control Control { get; internal set; }

        public Binding(string propertyName, object dataSource, string dataMember, bool formattingEnabled = false, DataSourceUpdateMode dataSourceUpdateMode = DataSourceUpdateMode.OnValidation)
        {
            PropertyName = propertyName;
            DataSource = dataSource;
            DataMember = dataMember;
            FormattingEnabled = formattingEnabled;
            DataSourceUpdateMode = dataSourceUpdateMode;
        }

        public void ReadValue()
        {
            if (Control == null || DataSource == null || string.IsNullOrEmpty(DataMember)) return;
            try
            {
                PropertyInfo srcProp = FindProperty(DataSource.GetType(), DataMember);
                PropertyInfo dstProp = FindProperty(Control.GetType(), PropertyName);
                if (srcProp != null && dstProp != null && dstProp.CanWrite)
                {
                    object val = srcProp.GetValue(DataSource);
                    val = ConvertValue(val, dstProp.PropertyType);
                    dstProp.SetValue(Control, val);
                }
            }
            catch { }
        }

        public void WriteValue()
        {
            if (Control == null || DataSource == null || string.IsNullOrEmpty(DataMember)) return;
            try
            {
                PropertyInfo srcProp = FindProperty(DataSource.GetType(), DataMember);
                PropertyInfo dstProp = FindProperty(Control.GetType(), PropertyName);
                if (srcProp != null && srcProp.CanWrite && dstProp != null)
                {
                    object val = dstProp.GetValue(Control);
                    val = ConvertValue(val, srcProp.PropertyType);
                    srcProp.SetValue(DataSource, val);
                }
            }
            catch { }
        }

        // A property hidden with "new" (VideoSettings.Height hides Control.Height) makes GetProperty throw
        // AmbiguousMatchException; like WinForms, the binding uses the most derived one.
        internal static PropertyInfo FindProperty(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            return null;
        }

        private static object ConvertValue(object val, Type targetType)
        {
            if (val == null) return targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
            if (targetType.IsInstanceOfType(val)) return val;
            Type underlying = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (underlying == typeof(string)) return val.ToString();
            if (underlying.IsEnum)
            {
                if (val is string s) return Enum.Parse(underlying, s, true);
                return Enum.ToObject(underlying, val);
            }
            try { return Convert.ChangeType(val, underlying); }
            catch { return val; }
        }
    }

    public sealed class ControlBindingsCollection : List<Binding>
    {
        private readonly Control _control;
        public ControlBindingsCollection(Control control) { _control = control; }

        public new void Add(Binding binding)
        {
            binding.Control = _control;
            base.Add(binding);
            binding.ReadValue();
        }

        public Binding Add(string propertyName, object dataSource, string dataMember, bool formattingEnabled = false, DataSourceUpdateMode updateMode = DataSourceUpdateMode.OnValidation)
        {
            var b = new Binding(propertyName, dataSource, dataMember, formattingEnabled, updateMode);
            Add(b);
            return b;
        }
    }

    public class Control : Component, IWin32Window
    {
        public class ControlCollection : List<Control>
        {
            private readonly Control _owner;
            public ControlCollection(Control owner) { _owner = owner; }

            public new void Add(Control value)
            {
                if (value == null) return;
                value.Parent = _owner;
                base.Add(value);
                _owner.OnControlAdded(value);
            }

            public new void AddRange(IEnumerable<Control> controls)
            {
                foreach (var c in controls) Add(c);
            }

            public new void Remove(Control value)
            {
                if (base.Remove(value))
                {
                    value.Parent = null;
                    _owner.OnControlRemoved(value);
                }
            }

            public new void Clear()
            {
                foreach (var c in this) c.Parent = null;
                base.Clear();
                _owner.OnControlsChanged();
            }
        }

        private string _text = string.Empty;
        private bool _visible = true;
        private bool _enabled = true;
        private Color _backColor = SystemColors.Control;
        private Color _foreColor = SystemColors.ControlText;
        private Font _font = SystemFonts.DefaultFont;
        private Point _location;
        private Size _size;
        private bool _loaded;

        public string Name { get; set; } = string.Empty;
        public object Tag { get; set; }
        public Control Parent { get; internal set; }
        // TableLayoutPanel replaces it with its own collection (the same object behind both properties), so
        // whatever walks Control.Controls (bindings, Load, localization) also reaches the cells.
        public ControlCollection Controls { get; protected set; }
        public ControlBindingsCollection DataBindings { get; }
        public IntPtr Handle { get; protected set; } = (IntPtr)1;
        public bool IsHandleCreated => true;
        public bool IsDisposed { get; protected set; }
        public bool InvokeRequired => !LiveSplit.Linux.Compat.LinuxUiBridge.IsOnUiThread();

        public virtual string Text
        {
            get => _text;
            set
            {
                value ??= string.Empty;
                if (_text != value)
                {
                    _text = value;
                    OnTextChanged(EventArgs.Empty);
                    PushBinding(nameof(Text));
                }
            }
        }

        public bool Visible
        {
            get => _visible;
            set
            {
                if (_visible != value)
                {
                    _visible = value;
                    VisibleChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Visible));
                }
            }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled != value)
                {
                    _enabled = value;
                    EnabledChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Enabled));
                }
            }
        }

        public virtual Color BackColor
        {
            get => _backColor;
            set
            {
                if (_backColor != value)
                {
                    _backColor = value;
                    BackColorChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(BackColor));
                }
            }
        }

        public virtual Color ForeColor
        {
            get => _foreColor;
            set
            {
                if (_foreColor != value)
                {
                    _foreColor = value;
                    ForeColorChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(ForeColor));
                }
            }
        }

        public virtual Font Font
        {
            get => _font;
            set
            {
                _font = value ?? SystemFonts.DefaultFont;
                FontChanged?.Invoke(this, EventArgs.Empty);
                PushBinding(nameof(Font));
            }
        }

        public Point Location
        {
            get => _location;
            set { _location = value; LocationChanged?.Invoke(this, EventArgs.Empty); }
        }

        public Size Size
        {
            get => _size;
            set { _size = value; SizeChanged?.Invoke(this, EventArgs.Empty); Resize?.Invoke(this, EventArgs.Empty); }
        }

        public Size ClientSize { get => _size; set => Size = value; }
        public Rectangle ClientRectangle => new(0, 0, Width, Height);
        public Rectangle Bounds { get => new(_location, _size); set { _location = value.Location; _size = value.Size; } }
        public int Left { get => _location.X; set => _location = new Point(value, _location.Y); }
        public int Top { get => _location.Y; set => _location = new Point(_location.X, value); }
        public int Width { get => _size.Width; set => _size = new Size(value, _size.Height); }
        public int Height { get => _size.Height; set => _size = new Size(_size.Width, value); }
        public int Right => Left + Width;
        public int Bottom => Top + Height;
        public Size MinimumSize { get; set; }
        public Size MaximumSize { get; set; }
        public virtual bool AutoSize { get; set; }
        public DockStyle Dock { get; set; }
        public AnchorStyles Anchor { get; set; } = AnchorStyles.Top | AnchorStyles.Left;
        public Padding Margin { get; set; } = new(3);
        public Padding Padding { get; set; } = Padding.Empty;
        public int TabIndex { get; set; }
        public bool TabStop { get; set; } = true;
        public bool AllowDrop { get; set; }
        public ContextMenuStrip ContextMenuStrip { get; set; }
        public Cursor Cursor { get; set; } = Cursors.Default;
        public Image BackgroundImage { get; set; }
        public ImageLayout BackgroundImageLayout { get; set; }
        public RightToLeft RightToLeft { get; set; }
        public ImeMode ImeMode { get; set; }
        public bool UseWaitCursor { get; set; }
        public bool CausesValidation { get; set; } = true;
        public string AccessibleName { get; set; }
        public string AccessibleDescription { get; set; }
        public bool Focused { get; protected set; }
        public bool Created => true;

        public event EventHandler TextChanged;
        public event EventHandler HandleCreated;
        public event EventHandler Click;
        public event EventHandler DoubleClick;
        public event EventHandler VisibleChanged;
        public event EventHandler EnabledChanged;
        public event EventHandler BackColorChanged;
        public event EventHandler ForeColorChanged;
        public event EventHandler FontChanged;
        public event EventHandler LocationChanged;
        public event EventHandler SizeChanged;
        public event EventHandler Resize;
        public event EventHandler Enter;
        public event EventHandler Leave;
        public event EventHandler Validated;
        public event CancelEventHandler Validating;
        public event EventHandler ControlsChanged;
        public event KeyEventHandler KeyDown;
        public event KeyEventHandler KeyUp;
        public event KeyPressEventHandler KeyPress;
        public event MouseEventHandler MouseClick;
        public event MouseEventHandler MouseDown;
        public event MouseEventHandler MouseUp;
        public event MouseEventHandler MouseMove;
        public event MouseEventHandler MouseWheel;
        public event EventHandler MouseEnter;
        public event EventHandler MouseLeave;
        public event PaintEventHandler Paint;
        public event DragEventHandler DragDrop;
        public event DragEventHandler DragEnter;
        public event DragEventHandler DragOver;
        public event EventHandler DragLeave;
        public event LayoutEventHandler Layout;

        public Control()
        {
            Controls = new ControlCollection(this);
            DataBindings = new ControlBindingsCollection(this);
        }

        public static Keys ModifierKeys { get; set; } = Keys.None;
        public static Point MousePosition { get; set; } = Point.Empty;

        protected void PushBinding(string propertyName)
        {
            foreach (var b in DataBindings)
            {
                if (b.PropertyName == propertyName)
                {
                    b.WriteValue();
                }
            }
        }

        public void RefreshBindings()
        {
            foreach (var b in DataBindings) b.ReadValue();
            foreach (var c in Controls) c.RefreshBindings();
        }

        public void TriggerLoadRecursive()
        {
            if (!_loaded)
            {
                _loaded = true;
                OnLoad(EventArgs.Empty);
            }
            foreach (var c in Controls.ToArray())
            {
                c.TriggerLoadRecursive();
            }
        }

        protected virtual void OnLoad(EventArgs e) { }
        protected virtual void WndProc(ref Message m) { }
        protected virtual void OnTextChanged(EventArgs e) => TextChanged?.Invoke(this, e);
        protected virtual void OnClick(EventArgs e) => Click?.Invoke(this, e);
        protected virtual void OnControlAdded(Control c) => ControlsChanged?.Invoke(this, EventArgs.Empty);
        protected virtual void OnControlRemoved(Control c) => ControlsChanged?.Invoke(this, EventArgs.Empty);
        protected virtual void OnControlsChanged() => ControlsChanged?.Invoke(this, EventArgs.Empty);

        public void RaiseClick() => OnClick(EventArgs.Empty);
        public void RaiseDoubleClick() => DoubleClick?.Invoke(this, EventArgs.Empty);
        public void RaiseLeave() => Leave?.Invoke(this, EventArgs.Empty);
        public void RaiseKeyDown(KeyEventArgs e) => KeyDown?.Invoke(this, e);
        public void RaiseKeyPress(KeyPressEventArgs e) => KeyPress?.Invoke(this, e);

        public void CreateControl() { }
        public void SuspendLayout() { }
        public void ResumeLayout(bool performLayout = true) { }
        public void PerformLayout() => Layout?.Invoke(this, new LayoutEventArgs(this, string.Empty));
        public virtual void Invalidate() { }
        public virtual void Invalidate(Rectangle rc) { }
        public virtual void Invalidate(Region region) { }
        public virtual void Update() { }
        public virtual void Refresh() { Invalidate(); Update(); }
        public void Show() => Visible = true;
        public void Hide() => Visible = false;
        public bool Focus() { Focused = true; Enter?.Invoke(this, EventArgs.Empty); return true; }
        public void Select() => Focus();
        public void BringToFront() { }
        public void SendToBack() { }
        public Form FindForm()
        {
            Control cur = this;
            while (cur != null)
            {
                if (cur is Form f) return f;
                cur = cur.Parent;
            }
            return null;
        }

        public Point PointToScreen(Point p) => p;
        public Point PointToClient(Point p) => p;
        public Size GetPreferredSize(Size proposedSize) => _size;
        public void SetBounds(int x, int y, int width, int height)
        {
            _location = new Point(x, y);
            _size = new Size(width, height);
        }

        public object Invoke(Delegate method) => Invoke(method, Array.Empty<object>());
        public object Invoke(Delegate method, params object[] args) =>
            LiveSplit.Linux.Compat.LinuxUiBridge.InvokeOnUiThread(() => method.DynamicInvoke(args));
        public void Invoke(Action action) =>
            LiveSplit.Linux.Compat.LinuxUiBridge.InvokeOnUiThread(() => { action(); return null; });
        public T Invoke<T>(Func<T> func) =>
            (T)LiveSplit.Linux.Compat.LinuxUiBridge.InvokeOnUiThread(() => func());

        public IAsyncResult BeginInvoke(Delegate method) => BeginInvoke(method, Array.Empty<object>());
        public IAsyncResult BeginInvoke(Delegate method, params object[] args)
        {
            LiveSplit.Linux.Compat.LinuxUiBridge.PostToUiThread(() => method.DynamicInvoke(args));
            return null;
        }
        public IAsyncResult BeginInvoke(Action action)
        {
            LiveSplit.Linux.Compat.LinuxUiBridge.PostToUiThread(action);
            return null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var c in Controls.ToArray()) c.Dispose();
                IsDisposed = true;
            }
            base.Dispose(disposing);
        }
    }

    public class ScrollableControl : Control
    {
        public bool AutoScroll { get; set; }
        public Size AutoScrollMinSize { get; set; }
        public Size AutoScrollMargin { get; set; }
        public Point AutoScrollPosition { get; set; }
    }

    public class ContainerControl : ScrollableControl
    {
        public SizeF AutoScaleDimensions { get; set; }
        public AutoScaleMode AutoScaleMode { get; set; }
        public Control ActiveControl { get; set; }
        public bool Validate() => true;
        public bool ValidateChildren() => true;
    }

    public class UserControl : ContainerControl
    {
        public BorderStyle BorderStyle { get; set; }
        public AutoSizeMode AutoSizeMode { get; set; }
        public event EventHandler Load;
        protected override void OnLoad(EventArgs e) => Load?.Invoke(this, e);
    }

    public class Form : ContainerControl
    {
        public static Form ActiveForm { get; set; }
        public DialogResult DialogResult { get; set; }
        public FormBorderStyle FormBorderStyle { get; set; } = FormBorderStyle.Sizable;
        public FormStartPosition StartPosition { get; set; }
        public FormWindowState WindowState { get; set; }
        public bool TopMost { get; set; }
        public bool ShowInTaskbar { get; set; } = true;
        public bool MaximizeBox { get; set; } = true;
        public bool MinimizeBox { get; set; } = true;
        public bool ControlBox { get; set; } = true;
        public bool KeyPreview { get; set; }
        public double Opacity { get; set; } = 1.0;
        public Color TransparencyKey { get; set; }
        public Icon Icon { get; set; }
        public IButtonControl AcceptButton { get; set; }
        public IButtonControl CancelButton { get; set; }
        public Form Owner { get; set; }
        public MenuStrip MainMenuStrip { get; set; }
        public SizeF AutoScaleBaseSize { get; set; }
        public bool Modal { get; protected set; }

        public event EventHandler Load;
        public event EventHandler Shown;
        public event FormClosingEventHandler FormClosing;
        public event EventHandler FormClosed;
        public event EventHandler Activated;
        public event EventHandler Deactivate;

        protected override void OnLoad(EventArgs e) => Load?.Invoke(this, e);
        public void Show(IWin32Window owner) => Visible = true;
        public DialogResult ShowDialog() => ShowDialog(null);
        public virtual DialogResult ShowDialog(IWin32Window owner) => DialogResult;
        public void Close()
        {
            var e = new FormClosingEventArgs(CloseReason.UserClosing, false);
            FormClosing?.Invoke(this, e);
            if (!e.Cancel)
            {
                Visible = false;
                FormClosed?.Invoke(this, EventArgs.Empty);
            }
        }
        public void Activate() => Activated?.Invoke(this, EventArgs.Empty);
        public void CenterToScreen() { }
        public void CenterToParent() { }
    }

    public interface IButtonControl
    {
        DialogResult DialogResult { get; set; }
        void NotifyDefault(bool value);
        void PerformClick();
    }

    public class ButtonBase : Control
    {
        public FlatStyle FlatStyle { get; set; } = FlatStyle.Standard;
        public ContentAlignment TextAlign { get; set; } = ContentAlignment.MiddleCenter;
        public ContentAlignment ImageAlign { get; set; } = ContentAlignment.MiddleCenter;
        public Image Image { get; set; }
        public bool UseVisualStyleBackColor { get; set; } = true;
        public bool AutoEllipsis { get; set; }
        public FlatButtonAppearance FlatAppearance { get; } = new();
    }

    public sealed class FlatButtonAppearance
    {
        public Color BorderColor { get; set; }
        public int BorderSize { get; set; } = 1;
        public Color CheckedBackColor { get; set; }
        public Color MouseDownBackColor { get; set; }
        public Color MouseOverBackColor { get; set; }
    }

    public class Button : ButtonBase, IButtonControl
    {
        public DialogResult DialogResult { get; set; }
        public AutoSizeMode AutoSizeMode { get; set; }
        public void NotifyDefault(bool value) { }
        public void PerformClick() => RaiseClick();
    }

    public class CheckBox : ButtonBase
    {
        private bool _checked;
        private CheckState _checkState = CheckState.Unchecked;
        public ContentAlignment CheckAlign { get; set; } = ContentAlignment.MiddleLeft;
        public Appearance Appearance { get; set; }
        public bool ThreeState { get; set; }
        public bool AutoCheck { get; set; } = true;

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    _checkState = value ? CheckState.Checked : CheckState.Unchecked;
                    CheckedChanged?.Invoke(this, EventArgs.Empty);
                    CheckStateChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Checked));
                }
            }
        }

        public CheckState CheckState
        {
            get => _checkState;
            set
            {
                if (_checkState != value)
                {
                    _checkState = value;
                    _checked = value != CheckState.Unchecked;
                    CheckStateChanged?.Invoke(this, EventArgs.Empty);
                    CheckedChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Checked));
                }
            }
        }

        public event EventHandler CheckedChanged;
        public event EventHandler CheckStateChanged;
    }

    public class RadioButton : ButtonBase
    {
        private bool _checked;
        public ContentAlignment CheckAlign { get; set; } = ContentAlignment.MiddleLeft;
        public Appearance Appearance { get; set; }
        public bool AutoCheck { get; set; } = true;

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    if (value && Parent != null)
                    {
                        foreach (var sibling in Parent.Controls.OfType<RadioButton>())
                        {
                            if (sibling != this && sibling._checked)
                            {
                                sibling.Checked = false;
                            }
                        }
                    }
                    CheckedChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Checked));
                }
            }
        }

        public event EventHandler CheckedChanged;
    }

    public class Label : Control
    {
        public ContentAlignment TextAlign { get; set; } = ContentAlignment.TopLeft;
        public BorderStyle BorderStyle { get; set; }
        public FlatStyle FlatStyle { get; set; }
        public bool UseMnemonic { get; set; } = true;
        public bool AutoEllipsis { get; set; }
    }

    public class LinkLabel : Label
    {
        public sealed class Link
        {
            public int Start { get; set; }
            public int Length { get; set; }
            public object LinkData { get; set; }
        }

        public sealed class LinkCollection : List<Link>
        {
            public Link Add(int start, int length, object linkData = null)
            {
                var l = new Link { Start = start, Length = length, LinkData = linkData };
                base.Add(l);
                return l;
            }
        }

        public LinkCollection Links { get; } = [];
        public Color LinkColor { get; set; } = Color.DeepSkyBlue;
        public Color ActiveLinkColor { get; set; } = Color.SkyBlue;
        public Color VisitedLinkColor { get; set; } = Color.MediumPurple;
        public bool LinkVisited { get; set; }
        public event LinkLabelLinkClickedEventHandler LinkClicked;
        public void RaiseLinkClicked() => LinkClicked?.Invoke(this, new LinkLabelLinkClickedEventArgs(Links.FirstOrDefault() ?? new Link()));
    }

    public class TextBoxBase : Control
    {
        public bool ReadOnly { get; set; }
        public bool Multiline { get; set; }
        public bool WordWrap { get; set; } = true;
        public int MaxLength { get; set; } = 32767;
        public BorderStyle BorderStyle { get; set; } = BorderStyle.Fixed3D;
        public int SelectionStart { get; set; }
        public int SelectionLength { get; set; }
        public string SelectedText { get; set; } = string.Empty;
        public string[] Lines
        {
            get => Text.Split(["\r\n", "\n"], StringSplitOptions.None);
            set => Text = value != null ? string.Join(Environment.NewLine, value) : string.Empty;
        }
        public void AppendText(string text) => Text += text;
        public void Clear() => Text = string.Empty;
        public void SelectAll() { SelectionStart = 0; SelectionLength = Text.Length; }
        public void Select(int start, int length) { SelectionStart = start; SelectionLength = length; }
        public void ScrollToCaret() { }
    }

    public class TextBox : TextBoxBase
    {
        public HorizontalAlignment TextAlign { get; set; }
        public ScrollBars ScrollBars { get; set; }
        public char PasswordChar { get; set; }
        public bool UseSystemPasswordChar { get; set; }
        public CharacterCasing CharacterCasing { get; set; }
        public AutoCompleteMode AutoCompleteMode { get; set; }
        public AutoCompleteSource AutoCompleteSource { get; set; }
        public AutoCompleteStringCollection AutoCompleteCustomSource { get; set; } = [];
    }

    public sealed class AutoCompleteStringCollection : List<string> { }

    public class MaskedTextBox : TextBoxBase
    {
        public string Mask { get; set; }
    }

    public class RichTextBox : TextBoxBase
    {
        public RichTextBoxScrollBars ScrollBars { get; set; }
        public bool DetectUrls { get; set; } = true;
        public Color SelectionColor { get; set; }
        public Font SelectionFont { get; set; }
        public HorizontalAlignment SelectionAlignment { get; set; }
        public event EventHandler SelectionChanged;
    }

    public abstract class ListControl : Control
    {
        private object _dataSource;
        public virtual object DataSource
        {
            get => _dataSource;
            set { _dataSource = value; OnDataSourceChanged(); }
        }
        public string DisplayMember { get; set; } = string.Empty;
        public string ValueMember { get; set; } = string.Empty;
        public bool FormattingEnabled { get; set; }
        public abstract int SelectedIndex { get; set; }
        public object SelectedValue { get; set; }
        public event ListControlConvertEventHandler Format;
        protected virtual void OnDataSourceChanged() { }

        public string GetItemText(object item)
        {
            if (item == null) return string.Empty;
            if (!string.IsNullOrEmpty(DisplayMember))
            {
                var prop = item.GetType().GetProperty(DisplayMember);
                if (prop != null) return prop.GetValue(item)?.ToString() ?? string.Empty;
            }
            if (FormattingEnabled && Format != null)
            {
                var args = new ListControlConvertEventArgs(item, typeof(string), item);
                Format.Invoke(this, args);
                return args.Value?.ToString() ?? string.Empty;
            }
            return item.ToString() ?? string.Empty;
        }
    }

    public class ComboBox : ListControl
    {
        public sealed class ObjectCollection : List<object>
        {
            private readonly ComboBox _owner;
            public ObjectCollection(ComboBox owner) { _owner = owner; }
            public new int Add(object item) { base.Add(item); return Count - 1; }
            public void AddRange(object[] items) { if (items != null) base.AddRange(items); }
        }

        private int _selectedIndex = -1;
        public ObjectCollection Items { get; }
        public ComboBoxStyle DropDownStyle { get; set; } = ComboBoxStyle.DropDown;
        public int DropDownWidth { get; set; }
        public int DropDownHeight { get; set; } = 106;
        public int MaxDropDownItems { get; set; } = 8;
        public bool Sorted { get; set; }
        public bool IntegralHeight { get; set; } = true;
        public DrawMode DrawMode { get; set; }
        public AutoCompleteMode AutoCompleteMode { get; set; }
        public AutoCompleteSource AutoCompleteSource { get; set; }

        public ComboBox() { Items = new ObjectCollection(this); }

        protected override void OnDataSourceChanged()
        {
            Items.Clear();
            if (DataSource is IEnumerable enumerable)
            {
                foreach (object item in enumerable) Items.Add(item);
                if (Items.Count > 0 && _selectedIndex < 0) SelectedIndex = 0;
            }
        }

        public override int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (_selectedIndex != value)
                {
                    _selectedIndex = value;
                    if (_selectedIndex >= 0 && _selectedIndex < Items.Count)
                    {
                        Text = GetItemText(Items[_selectedIndex]);
                    }
                    SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
                    SelectedValueChanged?.Invoke(this, EventArgs.Empty);
                    SelectionChangeCommitted?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(SelectedItem));
                    PushBinding(nameof(SelectedIndex));
                }
            }
        }

        public object SelectedItem
        {
            get => _selectedIndex >= 0 && _selectedIndex < Items.Count ? Items[_selectedIndex] : null;
            set
            {
                int idx = value != null ? Items.IndexOf(value) : -1;
                if (idx >= 0) SelectedIndex = idx;
                else if (value != null)
                {
                    // Try matching by string
                    string s = value.ToString();
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (string.Equals(GetItemText(Items[i]), s, StringComparison.Ordinal))
                        {
                            SelectedIndex = i;
                            return;
                        }
                    }
                    Text = s;
                }
                else SelectedIndex = -1;
            }
        }

        public event EventHandler SelectedIndexChanged;
        public event EventHandler SelectedValueChanged;
        public event EventHandler SelectionChangeCommitted;
        public event EventHandler DropDown;
    }

    public class ListBox : ListControl
    {
        public sealed class ObjectCollection : List<object>
        {
            public new int Add(object item) { base.Add(item); return Count - 1; }
            public void AddRange(object[] items) { if (items != null) base.AddRange(items); }
        }

        private int _selectedIndex = -1;
        public ObjectCollection Items { get; } = [];
        public SelectionMode SelectionMode { get; set; } = SelectionMode.One;
        public bool IntegralHeight { get; set; } = true;
        public bool Sorted { get; set; }
        public int ItemHeight { get; set; } = 16;
        public BorderStyle BorderStyle { get; set; } = BorderStyle.Fixed3D;
        public DrawMode DrawMode { get; set; }
        public bool HorizontalScrollbar { get; set; }

        public override int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (_selectedIndex != value)
                {
                    _selectedIndex = value;
                    SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        public object SelectedItem
        {
            get => _selectedIndex >= 0 && _selectedIndex < Items.Count ? Items[_selectedIndex] : null;
            set => SelectedIndex = value != null ? Items.IndexOf(value) : -1;
        }

        public List<object> SelectedItems => SelectedItem != null ? [SelectedItem] : [];
        public List<int> SelectedIndices => _selectedIndex >= 0 ? [_selectedIndex] : [];

        public void BeginUpdate() { }
        public void EndUpdate() { }
        public void ClearSelected() => SelectedIndex = -1;
        public event EventHandler SelectedIndexChanged;
    }

    public class CheckedListBox : ListBox
    {
        private readonly HashSet<int> _checked = [];
        public bool CheckOnClick { get; set; }
        public event ItemCheckEventHandler ItemCheck;

        public bool GetItemChecked(int index) => _checked.Contains(index);
        public void SetItemChecked(int index, bool value)
        {
            var oldState = _checked.Contains(index) ? CheckState.Checked : CheckState.Unchecked;
            var newState = value ? CheckState.Checked : CheckState.Unchecked;
            var args = new ItemCheckEventArgs(index, newState, oldState);
            ItemCheck?.Invoke(this, args);
            if (args.NewValue == CheckState.Checked) _checked.Add(index);
            else _checked.Remove(index);
        }
    }

    public class NumericUpDown : Control, ISupportInitialize
    {
        private decimal _value;
        public decimal Minimum { get; set; } = 0;
        public decimal Maximum { get; set; } = 100;
        public decimal Increment { get; set; } = 1;
        public int DecimalPlaces { get; set; }
        public bool Hexadecimal { get; set; }
        public HorizontalAlignment TextAlign { get; set; }
        public bool ReadOnly { get; set; }
        public bool ThousandsSeparator { get; set; }

        public decimal Value
        {
            get => _value;
            set
            {
                decimal clamped = Math.Clamp(value, Minimum, Maximum);
                if (_value != clamped)
                {
                    _value = clamped;
                    Text = clamped.ToString();
                    ValueChanged?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Value));
                }
            }
        }

        public event EventHandler ValueChanged;
        public void BeginInit() { }
        public void EndInit() { }
    }

    public class TrackBar : Control, ISupportInitialize
    {
        private int _value;
        public int Minimum { get; set; }
        public int Maximum { get; set; } = 10;
        public int SmallChange { get; set; } = 1;
        public int LargeChange { get; set; } = 5;
        public int TickFrequency { get; set; } = 1;
        public TickStyle TickStyle { get; set; } = TickStyle.BottomRight;

        public int Value
        {
            get => _value;
            set
            {
                int clamped = Math.Clamp(value, Minimum, Maximum);
                if (_value != clamped)
                {
                    _value = clamped;
                    ValueChanged?.Invoke(this, EventArgs.Empty);
                    Scroll?.Invoke(this, EventArgs.Empty);
                    PushBinding(nameof(Value));
                }
            }
        }

        public event EventHandler ValueChanged;
        public event EventHandler Scroll;
        public void BeginInit() { }
        public void EndInit() { }
    }

    public class Panel : ScrollableControl
    {
        public BorderStyle BorderStyle { get; set; }
        public AutoSizeMode AutoSizeMode { get; set; }
    }

    public class GroupBox : Control
    {
        public FlatStyle FlatStyle { get; set; } = FlatStyle.Standard;
        public AutoSizeMode AutoSizeMode { get; set; }
    }

    public class FlowLayoutPanel : Panel
    {
        public FlowDirection FlowDirection { get; set; } = FlowDirection.LeftToRight;
        public bool WrapContents { get; set; } = true;
    }

    public class TableLayoutStyle
    {
        public SizeType SizeType { get; set; }
    }

    public class ColumnStyle : TableLayoutStyle
    {
        public float Width { get; set; }
        public ColumnStyle() { }
        public ColumnStyle(SizeType sizeType, float width = 0) { SizeType = sizeType; Width = width; }
    }

    public class RowStyle : TableLayoutStyle
    {
        public float Height { get; set; }
        public RowStyle() { }
        public RowStyle(SizeType sizeType, float height = 0) { SizeType = sizeType; Height = height; }
    }

    public class TableLayoutControlCollection : Control.ControlCollection
    {
        private readonly TableLayoutPanel _panel;
        public TableLayoutControlCollection(TableLayoutPanel owner) : base(owner) { _panel = owner; }

        public void Add(Control control, int column, int row)
        {
            base.Add(control);
            _panel.SetCellPosition(control, new TableLayoutPanelCellPosition(column, row));
        }
    }

    public readonly struct TableLayoutPanelCellPosition(int column, int row)
    {
        public int Column { get; } = column;
        public int Row { get; } = row;
    }

    public enum TableLayoutPanelGrowStyle { AddRows = 0, AddColumns = 1, FixedSize = 2 }
    public enum TableLayoutPanelCellBorderStyle { None = 0, Single = 1, Inset = 2, InsetDouble = 3, Outset = 4, OutsetDouble = 5, OutsetPartial = 6 }

    public class TableLayoutPanel : Panel
    {
        private readonly Dictionary<Control, TableLayoutPanelCellPosition> _positions = [];
        private readonly Dictionary<Control, int> _colSpans = [];
        private readonly Dictionary<Control, int> _rowSpans = [];

        public new TableLayoutControlCollection Controls { get; }
        public int ColumnCount { get; set; }
        public int RowCount { get; set; }
        public TableLayoutColumnStyleCollection ColumnStyles { get; } = [];
        public TableLayoutRowStyleCollection RowStyles { get; } = [];
        public TableLayoutPanelGrowStyle GrowStyle { get; set; }
        public TableLayoutPanelCellBorderStyle CellBorderStyle { get; set; }

        public TableLayoutPanel()
        {
            var cells = new TableLayoutControlCollection(this);
            base.Controls = cells;
            Controls = cells;
        }

        public void SetCellPosition(Control control, TableLayoutPanelCellPosition pos) => _positions[control] = pos;
        public TableLayoutPanelCellPosition GetCellPosition(Control control) => _positions.TryGetValue(control, out var p) ? p : new TableLayoutPanelCellPosition(-1, -1);
        public int GetColumn(Control control) => GetCellPosition(control).Column;
        public int GetRow(Control control) => GetCellPosition(control).Row;
        public void SetColumn(Control control, int column) => _positions[control] = new TableLayoutPanelCellPosition(column, GetRow(control));
        public void SetRow(Control control, int row) => _positions[control] = new TableLayoutPanelCellPosition(GetColumn(control), row);
        public void SetColumnSpan(Control control, int value) => _colSpans[control] = value;
        public int GetColumnSpan(Control control) => _colSpans.TryGetValue(control, out int v) ? v : 1;
        public void SetRowSpan(Control control, int value) => _rowSpans[control] = value;
        public int GetRowSpan(Control control) => _rowSpans.TryGetValue(control, out int v) ? v : 1;
        public Control GetControlFromPosition(int column, int row)
        {
            foreach (var kv in _positions)
            {
                if (kv.Value.Column == column && kv.Value.Row == row) return kv.Key;
            }
            return null;
        }
    }

    public class TabPage : Panel
    {
        public bool UseVisualStyleBackColor { get; set; } = true;
        public TabPage() { }
        public TabPage(string text) { Text = text; }
    }

    public class TabControl : Control
    {
        public List<TabPage> TabPages { get; } = [];
        private int _selectedIndex;
        public int SelectedIndex
        {
            get => _selectedIndex;
            set { _selectedIndex = value; SelectedIndexChanged?.Invoke(this, EventArgs.Empty); }
        }
        public TabPage SelectedTab
        {
            get => _selectedIndex >= 0 && _selectedIndex < TabPages.Count ? TabPages[_selectedIndex] : null;
            set => SelectedIndex = TabPages.IndexOf(value);
        }
        public TabAlignment Alignment { get; set; }
        public event EventHandler SelectedIndexChanged;
    }

    public sealed class TreeNodeCollection : List<TreeNode>
    {
        private readonly TreeView _treeView;
        private readonly TreeNode _parent;

        internal TreeNodeCollection(TreeView tv, TreeNode parent) { _treeView = tv; _parent = parent; }

        public new int Add(TreeNode node)
        {
            node.Parent = _parent;
            node.SetTreeViewRecursive(_treeView ?? _parent?.TreeView);
            base.Add(node);
            (_treeView ?? _parent?.TreeView)?.RaiseStructureChanged();
            return Count - 1;
        }

        public TreeNode Add(string text)
        {
            var n = new TreeNode(text);
            Add(n);
            return n;
        }

        public TreeNode Add(string key, string text)
        {
            var n = new TreeNode(text) { Name = key };
            Add(n);
            return n;
        }

        public void AddRange(TreeNode[] nodes)
        {
            if (nodes == null) return;
            foreach (var n in nodes) Add(n);
        }

        public new void Clear()
        {
            base.Clear();
            (_treeView ?? _parent?.TreeView)?.RaiseStructureChanged();
        }

        public TreeNode[] Find(string key, bool searchAllChildren)
        {
            var results = new List<TreeNode>();
            void Walk(IEnumerable<TreeNode> list)
            {
                foreach (var n in list)
                {
                    if (string.Equals(n.Name, key, StringComparison.OrdinalIgnoreCase))
                        results.Add(n);
                    if (searchAllChildren)
                        Walk(n.Nodes);
                }
            }
            Walk(this);
            return [.. results];
        }
    }

    public class TreeNode
    {
        private bool _checked;
        public string Name { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string ToolTipText { get; set; } = string.Empty;
        public object Tag { get; set; }
        public TreeNode Parent { get; internal set; }
        public TreeView TreeView { get; internal set; }
        public TreeNodeCollection Nodes { get; }
        public bool IsExpanded { get; private set; } = true;
        public Color ForeColor { get; set; } = SystemColors.ControlText;
        public Color BackColor { get; set; } = Color.Transparent;
        public Font NodeFont { get; set; }
        public ContextMenuStrip ContextMenuStrip { get; set; }

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked != value)
                {
                    if (TreeView != null)
                    {
                        var before = new TreeViewCancelEventArgs(this, false, TreeViewAction.Unknown);
                        TreeView.RaiseBeforeCheck(before);
                        if (before.Cancel) return;
                    }
                    _checked = value;
                    TreeView?.RaiseAfterCheck(new TreeViewEventArgs(this, TreeViewAction.Unknown));
                }
            }
        }

        public TreeNode() { Nodes = new TreeNodeCollection(null, this); }
        public TreeNode(string text) : this() { Text = text; }
        public TreeNode(string text, TreeNode[] children) : this(text) { Nodes.AddRange(children); }

        internal void SetTreeViewRecursive(TreeView tv)
        {
            TreeView = tv;
            foreach (var c in Nodes) c.SetTreeViewRecursive(tv);
        }

        public void Expand() => IsExpanded = true;
        public void ExpandAll() { IsExpanded = true; foreach (var n in Nodes) n.ExpandAll(); }
        public void Collapse() => IsExpanded = false;
        public void EnsureVisible() { }
        public void Remove() { Parent?.Nodes.Remove(this); TreeView?.Nodes.Remove(this); }
    }

    public class TreeView : Control
    {
        public TreeNodeCollection Nodes { get; }
        public bool CheckBoxes { get; set; }
        public bool ShowLines { get; set; } = true;
        public bool ShowPlusMinus { get; set; } = true;
        public bool ShowRootLines { get; set; } = true;
        public bool ShowNodeToolTips { get; set; }
        public bool HideSelection { get; set; } = true;
        public bool FullRowSelect { get; set; }
        public BorderStyle BorderStyle { get; set; } = BorderStyle.Fixed3D;
        public TreeNode SelectedNode { get; set; }
        public int Indent { get; set; } = 19;

        public event TreeViewCancelEventHandler BeforeCheck;
        public event TreeViewEventHandler AfterCheck;
        public event TreeViewEventHandler AfterSelect;
        public event TreeNodeMouseClickEventHandler NodeMouseClick;
        public event TreeNodeMouseClickEventHandler NodeMouseDoubleClick;
        public event EventHandler StructureChanged;

        public TreeView() { Nodes = new TreeNodeCollection(this, null); }

        internal void RaiseBeforeCheck(TreeViewCancelEventArgs e) => BeforeCheck?.Invoke(this, e);
        internal void RaiseAfterCheck(TreeViewEventArgs e) => AfterCheck?.Invoke(this, e);
        internal void RaiseStructureChanged() => StructureChanged?.Invoke(this, EventArgs.Empty);
        public void RaiseNodeMouseClick(TreeNode node, MouseButtons btn = MouseButtons.Left) =>
            NodeMouseClick?.Invoke(this, new TreeNodeMouseClickEventArgs(node, btn, 1, 0, 0));

        public void BeginUpdate() { }
        public void EndUpdate() => RaiseStructureChanged();
        public void ExpandAll() { foreach (var n in Nodes) n.ExpandAll(); }
        public void CollapseAll() { foreach (var n in Nodes) n.Collapse(); }
        public TreeNode GetNodeAt(Point pt) => null;
        public TreeViewHitTestInfo HitTest(Point pt) => new(null, TreeViewHitTestLocations.None);
        public int GetNodeCount(bool includeSubTrees)
        {
            int CountNodes(TreeNodeCollection col)
            {
                int total = col.Count;
                if (includeSubTrees) foreach (var n in col) total += CountNodes(n.Nodes);
                return total;
            }
            return CountNodes(Nodes);
        }
    }

    [Flags]
    public enum TreeViewHitTestLocations
    {
        None = 1,
        Image = 2,
        Label = 4,
        Indent = 8,
        PlusMinus = 16,
        RightOfLabel = 32,
        StateImage = 64,
        AboveClientArea = 256,
        BelowClientArea = 512,
        RightOfClientArea = 1024,
        LeftOfClientArea = 2048
    }

    public sealed class TreeViewHitTestInfo
    {
        public TreeNode Node { get; }
        public TreeViewHitTestLocations Location { get; }
        public TreeViewHitTestInfo(TreeNode hitNode, TreeViewHitTestLocations hitLocation)
        {
            Node = hitNode; Location = hitLocation;
        }
    }

    public class PictureBox : Control, ISupportInitialize
    {
        public Image Image { get; set; }
        public PictureBoxSizeMode SizeMode { get; set; }
        public BorderStyle BorderStyle { get; set; }
        public string ImageLocation { get; set; }
        public void BeginInit() { }
        public void EndInit() { }
        public void LoadAsync(string url) { ImageLocation = url; }
    }

    public sealed class ToolStripItemCollection : List<ToolStripItem>
    {
        public ToolStripItem Add(string text)
        {
            var item = new ToolStripMenuItem(text);
            base.Add(item);
            return item;
        }
        public void AddRange(ToolStripItem[] items) { if (items != null) base.AddRange(items); }
    }

    public class ToolStripItem : Component
    {
        public string Name { get; set; }
        public string Text { get; set; }
        public string ToolTipText { get; set; }
        public Size Size { get; set; }
        public bool Enabled { get; set; } = true;
        public bool Visible { get; set; } = true;
        public object Tag { get; set; }
        public Image Image { get; set; }
        public event EventHandler Click;
        public void PerformClick() => Click?.Invoke(this, EventArgs.Empty);
    }

    public class ToolStripDropDownItem : ToolStripItem
    {
        public ToolStripItemCollection DropDownItems { get; } = [];
    }

    public class ToolStripMenuItem : ToolStripDropDownItem
    {
        public bool Checked { get; set; }
        public bool CheckOnClick { get; set; }
        public ToolStripMenuItem() { }
        public ToolStripMenuItem(string text) { Text = text; }
        public ToolStripMenuItem(string text, Image image, EventHandler onClick) { Text = text; Image = image; if (onClick != null) Click += onClick; }
    }

    public class ToolStripSeparator : ToolStripItem { }
    public class ToolStripTextBox : ToolStripItem { public TextBox TextBox { get; } = new(); }
    public class ToolStripComboBox : ToolStripItem { public ComboBox ComboBox { get; } = new(); }

    public class ToolStrip : ScrollableControl
    {
        public ToolStripItemCollection Items { get; } = [];
    }

    public class MenuStrip : ToolStrip { }

    public class ContextMenuStrip : ToolStrip
    {
        public ContextMenuStrip() { }
        public ContextMenuStrip(IContainer container) { }
        public void Show(Control control, Point position) { }
        public void Show(Point screenLocation) { }
        public void Close() { }
    }

    public class ToolTip : Component
    {
        private readonly Dictionary<Control, string> _tips = [];
        public string ToolTipTitle { get; set; } = string.Empty;
        public bool ShowAlways { get; set; }
        public int AutoPopDelay { get; set; } = 5000;
        public int InitialDelay { get; set; } = 500;
        public int ReshowDelay { get; set; } = 100;
        public ToolTip() { }
        public ToolTip(IContainer container) { }
        public void SetToolTip(Control control, string caption) { if (control != null) _tips[control] = caption; }
        public string GetToolTip(Control control) => control != null && _tips.TryGetValue(control, out var s) ? s : string.Empty;
    }

    public abstract class CommonDialog : Component
    {
        public DialogResult ShowDialog() => ShowDialog(null);
        public abstract DialogResult ShowDialog(IWin32Window owner);
    }

    public abstract class FileDialog : CommonDialog
    {
        public string FileName { get; set; } = string.Empty;
        public string[] FileNames => string.IsNullOrEmpty(FileName) ? [] : [FileName];
        public string Filter { get; set; } = string.Empty;
        public int FilterIndex { get; set; } = 1;
        public string InitialDirectory { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string DefaultExt { get; set; } = string.Empty;
        public bool CheckFileExists { get; set; } = true;
        public bool CheckPathExists { get; set; } = true;
        public bool RestoreDirectory { get; set; }
        public bool AddExtension { get; set; } = true;
    }

    public class OpenFileDialog : FileDialog
    {
        public bool Multiselect { get; set; }
        public override DialogResult ShowDialog(IWin32Window owner)
        {
            var (res, path) = LiveSplit.Linux.Compat.LinuxUiBridge.ShowOpenFileDialog(Title, Filter, Multiselect);
            if (res == DialogResult.OK && !string.IsNullOrEmpty(path)) FileName = path;
            return res;
        }
    }

    public class SaveFileDialog : FileDialog
    {
        public bool OverwritePrompt { get; set; } = true;
        public override DialogResult ShowDialog(IWin32Window owner)
        {
            var (res, path) = LiveSplit.Linux.Compat.LinuxUiBridge.ShowSaveFileDialog(Title, Filter, FileName);
            if (res == DialogResult.OK && !string.IsNullOrEmpty(path)) FileName = path;
            return res;
        }
    }

    public class ColorDialog : CommonDialog
    {
        public Color Color { get; set; } = Color.Black;
        public bool AllowFullOpen { get; set; } = true;
        public bool FullOpen { get; set; }
        public override DialogResult ShowDialog(IWin32Window owner)
        {
            var (res, color) = LiveSplit.Linux.Compat.LinuxUiBridge.ShowColorDialog(Color);
            if (res == DialogResult.OK) Color = color;
            return res;
        }
    }

    public class FontDialog : CommonDialog
    {
        public Font Font { get; set; } = SystemFonts.DefaultFont;
        public bool ShowColor { get; set; }
        public Color Color { get; set; } = Color.Black;
        public override DialogResult ShowDialog(IWin32Window owner)
        {
            var (res, font) = LiveSplit.Linux.Compat.LinuxUiBridge.ShowFontDialog(Font);
            if (res == DialogResult.OK && font != null) Font = font;
            return res;
        }
    }

    public static class MessageBox
    {
        public static DialogResult Show(string text) => Show(null, text, string.Empty, MessageBoxButtons.OK, MessageBoxIcon.None);
        public static DialogResult Show(string text, string caption) => Show(null, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons) => Show(null, text, caption, buttons, MessageBoxIcon.None);
        public static DialogResult Show(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon) => Show(null, text, caption, buttons, icon);
        public static DialogResult Show(IWin32Window owner, string text) => Show(owner, text, string.Empty, MessageBoxButtons.OK, MessageBoxIcon.None);
        public static DialogResult Show(IWin32Window owner, string text, string caption) => Show(owner, text, caption, MessageBoxButtons.OK, MessageBoxIcon.None);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons) => Show(owner, text, caption, buttons, MessageBoxIcon.None);
        public static DialogResult Show(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            return LiveSplit.Linux.Compat.LinuxUiBridge.ShowMessageBox(text, caption, buttons, icon);
        }
    }

    public static class TextRenderer
    {
        public static Size MeasureText(string text, Font font) => MeasureText(null, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.Default);
        public static Size MeasureText(Graphics dc, string text, Font font) => MeasureText(dc, text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.Default);
        public static Size MeasureText(Graphics dc, string text, Font font, Size proposedSize, TextFormatFlags flags = TextFormatFlags.Default)
        {
            if (string.IsNullOrEmpty(text)) return Size.Empty;
            float dpi = dc?.DpiY ?? 96f;
            using var paint = new SKPaint
            {
                Typeface = font?.Typeface ?? SKTypeface.Default,
                TextSize = font?.GetPixelSize(dpi) ?? 12f,
                IsAntialias = true,
                SubpixelText = true
            };
            float w = paint.MeasureText(text);
            SKFontMetrics fm = paint.FontMetrics;
            float h = Math.Abs(fm.Ascent) + Math.Abs(fm.Descent) + Math.Abs(fm.Leading);
            return new Size((int)Math.Ceiling(w), (int)Math.Ceiling(h));
        }
    }

    public sealed class Cursor
    {
        public static readonly Cursor Default = new();
        public static Point Position { get; set; } = Point.Empty;
    }
    public static class Cursors
    {
        public static Cursor Default => Cursor.Default;
        public static Cursor Hand => Cursor.Default;
        public static Cursor WaitCursor => Cursor.Default;
        public static Cursor IBeam => Cursor.Default;
        public static Cursor SizeAll => Cursor.Default;
        public static Cursor SizeNS => Cursor.Default;
        public static Cursor SizeWE => Cursor.Default;
    }

    public sealed class Screen
    {
        public Rectangle Bounds { get; } = new(0, 0, 1920, 1080);
        public Rectangle WorkingArea { get; } = new(0, 0, 1920, 1040);
        public static Screen PrimaryScreen { get; } = new();
        public static Screen[] AllScreens { get; } = [PrimaryScreen];
        public static Screen FromControl(Control c) => PrimaryScreen;
        public static Screen FromPoint(Point p) => PrimaryScreen;
    }

    public static class Application
    {
        private static readonly List<IMessageFilter> MessageFilters = [];
        public static List<Form> OpenForms { get; } = [];
        public static string ExecutablePath => Environment.ProcessPath ?? AppContext.BaseDirectory;
        public static string StartupPath => AppContext.BaseDirectory;
        public static string ProductVersion => "1.8.36-linux";
        public static void EnableVisualStyles() { }
        public static void SetCompatibleTextRenderingDefault(bool defaultValue) { }
        public static void AddMessageFilter(IMessageFilter value) { if (value != null) MessageFilters.Add(value); }
        public static void RemoveMessageFilter(IMessageFilter value) { if (value != null) MessageFilters.Remove(value); }
        public static void DoEvents() { }
        public static void Run() { }
        public static void Run(Form mainForm) { }
        public static void Exit() { }
    }

    public static class Clipboard
    {
        // GetText answers what this process put there last; SetText/SetImage reach the desktop clipboard.
        private static string _text = string.Empty;
        public static void SetText(string text)
        {
            _text = text ?? string.Empty;
            LiveSplit.Linux.Compat.LinuxUiBridge.SetClipboardText(_text);
        }
        public static string GetText() => _text;
        public static bool ContainsText() => !string.IsNullOrEmpty(_text);
        public static void SetImage(Image image)
        {
            if (image == null) return;
            using var stream = new System.IO.MemoryStream();
            image.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
            LiveSplit.Linux.Compat.LinuxUiBridge.SetClipboardPng(stream.ToArray());
        }
        public static void SetDataObject(object data, bool copy = false)
        {
            if (data is string s) SetText(s);
            else if (data is Image image) SetImage(image);
        }
    }

    public class Timer : Component
    {
        private System.Timers.Timer _timer;
        private bool _enabled;
        private int _interval = 100;

        public int Interval
        {
            get => _interval;
            set { _interval = Math.Max(1, value); if (_timer != null) _timer.Interval = _interval; }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                if (value) Start(); else Stop();
            }
        }

        public event EventHandler Tick;

        public Timer() { }
        public Timer(IContainer container) { }

        public void Start()
        {
            _enabled = true;
            _timer ??= new System.Timers.Timer(_interval);
            _timer.Interval = _interval;
            _timer.Elapsed -= OnElapsed;
            _timer.Elapsed += OnElapsed;
            _timer.Start();
        }

        public void Stop()
        {
            _enabled = false;
            _timer?.Stop();
        }

        private void OnElapsed(object sender, System.Timers.ElapsedEventArgs e)
        {
            LiveSplit.Linux.Compat.LinuxUiBridge.PostToUiThread(() => Tick?.Invoke(this, EventArgs.Empty));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer?.Stop();
                _timer?.Dispose();
                _timer = null;
            }
            base.Dispose(disposing);
        }
    }

    public class KeysConverter : TypeConverter
    {
        public string ConvertToString(Keys key) => key.ToString();
        public new object ConvertFromString(string text) => Enum.Parse<Keys>(text, true);
    }

    public class DomainUpDown : Control { }
    public class DateTimePicker : Control { public DateTime Value { get; set; } = DateTime.Now; }
    public class ColumnHeader : Component
    {
        public string Name { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public int Width { get; set; } = 60;
        public HorizontalAlignment TextAlign { get; set; } = HorizontalAlignment.Left;
    }

    public class ListView : Control
    {
        public sealed class ColumnHeaderCollection : List<ColumnHeader>
        {
            public void AddRange(ColumnHeader[] values) { if (values != null) base.AddRange(values); }
            public ColumnHeader Add(string text, int width = -2)
            {
                var h = new ColumnHeader { Text = text, Width = width };
                base.Add(h);
                return h;
            }
        }

        public sealed class ListViewItemCollection : List<ListViewItem>
        {
            public void AddRange(ListViewItem[] items) { if (items != null) base.AddRange(items); }
            public ListViewItem Add(string text)
            {
                var item = new ListViewItem(text);
                base.Add(item);
                return item;
            }
        }

        public ColumnHeaderCollection Columns { get; } = [];
        public ListViewItemCollection Items { get; } = [];
        public View View { get; set; } = View.Details;
        public ColumnHeaderStyle HeaderStyle { get; set; } = ColumnHeaderStyle.Clickable;
        public bool FullRowSelect { get; set; }
        public bool GridLines { get; set; }
        public bool MultiSelect { get; set; } = true;
        public bool HideSelection { get; set; } = true;
        public bool UseCompatibleStateImageBehavior { get; set; }
        public BorderStyle BorderStyle { get; set; } = BorderStyle.Fixed3D;
        public event ColumnWidthChangingEventHandler ColumnWidthChanging;
        public event EventHandler SelectedIndexChanged;
        public void BeginUpdate() { }
        public void EndUpdate() { }
        public void AutoResizeColumns(ColumnHeaderAutoResizeStyle headerAutoResize) { }
    }

    public enum ColumnHeaderAutoResizeStyle { None = 0, ColumnContent = 1, HeaderSize = 2 }

    public class DataGridView : Control, ISupportInitialize
    {
        public DataGridViewColumnCollection Columns { get; } = [];
        public DataGridViewRowCollection Rows { get; } = [];
        public DataGridViewSelectedCellCollection SelectedCells { get; } = [];
        public DataGridViewSelectedRowCollection SelectedRows { get; } = [];
        public DataGridViewCell CurrentCell { get; set; }
        public DataGridViewRow CurrentRow { get; set; }
        public bool AllowUserToAddRows { get; set; } = true;
        public bool AllowUserToDeleteRows { get; set; } = true;
        public bool AllowUserToOrderColumns { get; set; }
        public bool AllowUserToResizeColumns { get; set; } = true;
        public bool AllowUserToResizeRows { get; set; } = true;
        public bool ReadOnly { get; set; }
        public bool RowHeadersVisible { get; set; } = true;
        public bool ColumnHeadersVisible { get; set; } = true;
        public bool MultiSelect { get; set; } = true;
        public int RowHeadersWidth { get; set; } = 41;
        public Color BackgroundColor { get; set; } = SystemColors.AppWorkspace;
        public Color GridColor { get; set; } = SystemColors.ControlDark;
        public BorderStyle BorderStyle { get; set; } = BorderStyle.FixedSingle;
        public DataGridViewCellBorderStyle CellBorderStyle { get; set; } = DataGridViewCellBorderStyle.Single;
        public DataGridViewSelectionMode SelectionMode { get; set; } = DataGridViewSelectionMode.RowHeaderSelect;
        public DataGridViewAutoSizeColumnsMode AutoSizeColumnsMode { get; set; } = DataGridViewAutoSizeColumnsMode.None;
        public DataGridViewAutoSizeRowsMode AutoSizeRowsMode { get; set; } = DataGridViewAutoSizeRowsMode.None;
        public DataGridViewColumnHeadersHeightSizeMode ColumnHeadersHeightSizeMode { get; set; } = DataGridViewColumnHeadersHeightSizeMode.EnableResizing;
        public DataGridViewCellStyle DefaultCellStyle { get; set; } = new();
        public DataGridViewCellStyle ColumnHeadersDefaultCellStyle { get; set; } = new();
        public DataGridViewCellStyle AlternatingRowsDefaultCellStyle { get; set; } = new();
        public DataGridViewRow RowTemplate { get; set; } = new();
        public ScrollBars ScrollBars { get; set; } = ScrollBars.Both;
        public int FirstDisplayedScrollingRowIndex { get; set; }

        public event DataGridViewRowsAddedEventHandler RowsAdded;
        public event DataGridViewRowEventHandler UserDeletedRow;
        public event DataGridViewCellEventHandler CellValueChanged;
        public event DataGridViewCellEventHandler CellEndEdit;
        public event DataGridViewCellCancelEventHandler CellBeginEdit;
        public event DataGridViewCellMouseEventHandler CellMouseDown;
        public event DataGridViewCellMouseEventHandler CellMouseClick;
        public event EventHandler SelectionChanged;

        public void BeginInit() { }
        public void EndInit() { }
        public void ClearSelection() { SelectedCells.Clear(); SelectedRows.Clear(); }
        public bool EndEdit() => true;
        public bool BeginEdit(bool selectAll) => true;
    }
}
