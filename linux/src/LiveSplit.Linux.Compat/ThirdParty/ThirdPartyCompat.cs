using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using LiveSplit.Linux.Compat;

namespace System.Drawing
{
    public static class SystemIcons
    {
        private static Icon CreateDefaultIcon() => new Icon(new Bitmap(32, 32));
        public static Icon Application => CreateDefaultIcon();
        public static Icon Asterisk => CreateDefaultIcon();
        public static Icon Error => CreateDefaultIcon();
        public static Icon Exclamation => CreateDefaultIcon();
        public static Icon Hand => CreateDefaultIcon();
        public static Icon Information => CreateDefaultIcon();
        public static Icon Question => CreateDefaultIcon();
        public static Icon Shield => CreateDefaultIcon();
        public static Icon Warning => CreateDefaultIcon();
        public static Icon WinLogo => CreateDefaultIcon();
    }
}

namespace System.Windows.Forms
{
    public interface IMessageFilter
    {
        bool PreFilterMessage(ref Message m);
    }

    public sealed class WindowsFormsSynchronizationContext : SynchronizationContext, IDisposable
    {
        public static bool AutoInstall { get; set; } = true;

        public override void Post(SendOrPostCallback d, object state)
        {
            if (d == null) return;
            LinuxUiBridge.PostToUiThread(() => d(state));
        }

        public override void Send(SendOrPostCallback d, object state)
        {
            if (d == null) return;
            LinuxUiBridge.InvokeOnUiThread(() => { d(state); return (object)null; });
        }

        public override SynchronizationContext CreateCopy() => new WindowsFormsSynchronizationContext();

        public void Dispose() { }
    }

    public enum View { LargeIcon = 0, Details = 1, SmallIcon = 2, List = 3, Tile = 4 }
    public enum ColumnHeaderStyle { None = 0, Nonclickable = 1, Clickable = 2 }

    public class ColumnWidthChangingEventArgs : CancelEventArgs
    {
        public int ColumnIndex { get; }
        public int NewWidth { get; set; }
        public ColumnWidthChangingEventArgs(int columnIndex, int newWidth, bool cancel = false) : base(cancel)
        {
            ColumnIndex = columnIndex;
            NewWidth = newWidth;
        }
    }

    public delegate void ColumnWidthChangingEventHandler(object sender, ColumnWidthChangingEventArgs e);

    public class ListViewItem
    {
        public sealed class ListViewSubItem
        {
            public string Text { get; set; } = string.Empty;
            public Color ForeColor { get; set; } = SystemColors.WindowText;
            public Color BackColor { get; set; } = SystemColors.Window;
            public Font Font { get; set; }
            public object Tag { get; set; }
            public ListViewSubItem() { }
            public ListViewSubItem(ListViewItem owner, string text) { Text = text ?? string.Empty; }
        }

        public sealed class ListViewSubItemCollection : List<ListViewSubItem>
        {
            private readonly ListViewItem _owner;
            public ListViewSubItemCollection(ListViewItem owner) { _owner = owner; }
            public ListViewSubItem Add(string text)
            {
                var item = new ListViewSubItem(_owner, text);
                base.Add(item);
                return item;
            }
            public void AddRange(string[] items)
            {
                if (items == null) return;
                foreach (var s in items) Add(s);
            }
        }

        public ListViewSubItemCollection SubItems { get; }
        public string Text
        {
            get => SubItems.Count > 0 ? SubItems[0].Text : string.Empty;
            set
            {
                if (SubItems.Count == 0) SubItems.Add(value ?? string.Empty);
                else SubItems[0].Text = value ?? string.Empty;
            }
        }
        public object Tag { get; set; }
        public bool Selected { get; set; }
        public bool Checked { get; set; }
        public Color ForeColor { get; set; } = SystemColors.WindowText;
        public Color BackColor { get; set; } = SystemColors.Window;

        public ListViewItem()
        {
            SubItems = new ListViewSubItemCollection(this);
            SubItems.Add(string.Empty);
        }

        public ListViewItem(string text) : this()
        {
            Text = text;
        }

        public ListViewItem(string[] items) : this()
        {
            SubItems.Clear();
            if (items != null && items.Length > 0) SubItems.AddRange(items);
            else SubItems.Add(string.Empty);
        }
    }

    public class Menu : Component
    {
        public sealed class MenuItemCollection : List<MenuItem>
        {
            public void AddRange(MenuItem[] items) { if (items != null) base.AddRange(items); }
            public MenuItem Add(string caption, EventHandler onClick = null)
            {
                var mi = new MenuItem(caption, onClick);
                base.Add(mi);
                return mi;
            }
        }

        public MenuItemCollection MenuItems { get; } = [];
        public string Name { get; set; } = string.Empty;
        public object Tag { get; set; }
    }

    public class MenuItem : Menu
    {
        public string Text { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public bool Visible { get; set; } = true;
        public bool Checked { get; set; }
        public int Index { get; set; }
        public event EventHandler Click;

        public MenuItem() { }
        public MenuItem(string text) { Text = text ?? string.Empty; }
        public MenuItem(string text, EventHandler onClick) : this(text)
        {
            if (onClick != null) Click += onClick;
        }
        public MenuItem(string text, MenuItem[] items) : this(text)
        {
            MenuItems.AddRange(items);
        }

        public void PerformClick() => Click?.Invoke(this, EventArgs.Empty);
    }

    public class ContextMenu : Menu
    {
        public ContextMenu() { }
        public ContextMenu(MenuItem[] menuItems) { MenuItems.AddRange(menuItems); }
        public void Show(Control control, Point pos) { }
    }

    public class BaseCollection : MarshalByRefObject, ICollection
    {
        protected ArrayList InnerList { get; } = [];
        public virtual int Count => InnerList.Count;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public void CopyTo(Array array, int index) => InnerList.CopyTo(array, index);
        public IEnumerator GetEnumerator() => InnerList.GetEnumerator();
        public void Clear() => InnerList.Clear();
    }

    public class TableLayoutColumnStyleCollection : List<ColumnStyle>
    {
        public new int Add(ColumnStyle columnStyle)
        {
            base.Add(columnStyle);
            return Count - 1;
        }
    }

    public class TableLayoutRowStyleCollection : List<RowStyle>
    {
        public new int Add(RowStyle rowStyle)
        {
            base.Add(rowStyle);
            return Count - 1;
        }
    }

    public enum DataGridViewTriState { NotSet = 0, True = 1, False = 2 }
    public enum DataGridViewAutoSizeColumnMode { NotSet = 0, None = 1, ColumnHeader = 2, AllCellsExceptHeader = 4, AllCells = 6, DisplayedCellsExceptHeader = 8, DisplayedCells = 10, Fill = 16 }
    public enum DataGridViewAutoSizeColumnsMode { None = 1, ColumnHeader = 2, AllCellsExceptHeader = 4, AllCells = 6, DisplayedCellsExceptHeader = 8, DisplayedCells = 10, Fill = 16 }
    public enum DataGridViewAutoSizeRowsMode { None = 0, AllHeaders = 5, AllCellsExceptHeaders = 6, AllCells = 7, DisplayedHeaders = 9, DisplayedCellsExceptHeaders = 10, DisplayedCells = 11 }
    public enum DataGridViewCellBorderStyle { Custom = 0, Single = 1, Raised = 2, Sunken = 3, None = 4, SingleVertical = 5, RaisedVertical = 6, SunkenVertical = 7, SingleHorizontal = 8, RaisedHorizontal = 9, SunkenHorizontal = 10 }
    public enum DataGridViewColumnHeadersHeightSizeMode { EnableResizing = 0, DisableResizing = 1, AutoSize = 2 }
    public enum DataGridViewSelectionMode { CellSelect = 0, FullRowSelect = 1, FullColumnSelect = 2, RowHeaderSelect = 3, ColumnHeaderSelect = 4 }
    public enum DataGridViewContentAlignment { NotSet = 0, TopLeft = 1, TopCenter = 2, TopRight = 4, MiddleLeft = 16, MiddleCenter = 32, MiddleRight = 64, BottomLeft = 256, BottomCenter = 512, BottomRight = 1024 }

    public class DataGridViewCellStyle : ICloneable
    {
        public Color BackColor { get; set; } = SystemColors.Window;
        public Color ForeColor { get; set; } = SystemColors.ControlText;
        public Color SelectionBackColor { get; set; } = SystemColors.Highlight;
        public Color SelectionForeColor { get; set; } = SystemColors.HighlightText;
        public Font Font { get; set; }
        public DataGridViewContentAlignment Alignment { get; set; } = DataGridViewContentAlignment.MiddleLeft;
        public DataGridViewTriState WrapMode { get; set; } = DataGridViewTriState.NotSet;
        public Padding Padding { get; set; }
        public string Format { get; set; } = string.Empty;
        public object NullValue { get; set; } = string.Empty;
        public object Clone() => MemberwiseClone();
    }

    public class DataGridViewBand : IDisposable
    {
        public int Index { get; internal set; } = -1;
        public bool ReadOnly { get; set; }
        public bool Visible { get; set; } = true;
        public bool Frozen { get; set; }
        public bool Selected { get; set; }
        public DataGridViewTriState Resizable { get; set; } = DataGridViewTriState.NotSet;
        public DataGridViewCellStyle DefaultCellStyle { get; set; } = new();
        public object Tag { get; set; }
        public virtual void Dispose() { }
    }

    public class DataGridViewColumn : DataGridViewBand
    {
        public string HeaderText { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string DataPropertyName { get; set; } = string.Empty;
        public string ToolTipText { get; set; } = string.Empty;
        public int Width { get; set; } = 100;
        public int MinimumWidth { get; set; } = 5;
        public float FillWeight { get; set; } = 100f;
        public DataGridViewAutoSizeColumnMode AutoSizeMode { get; set; } = DataGridViewAutoSizeColumnMode.NotSet;
        public DataGridViewColumnSortMode SortMode { get; set; } = DataGridViewColumnSortMode.NotSortable;
    }

    public enum DataGridViewColumnSortMode { NotSortable = 0, Automatic = 1, Programmatic = 2 }

    public class DataGridViewTextBoxColumn : DataGridViewColumn
    {
        public int MaxInputLength { get; set; } = 32767;
    }

    public class DataGridViewCell : IDisposable
    {
        public int RowIndex { get; internal set; } = -1;
        public int ColumnIndex { get; internal set; } = -1;
        public object Value { get; set; }
        public object FormattedValue => Value?.ToString() ?? string.Empty;
        public bool ReadOnly { get; set; }
        public bool Selected { get; set; }
        public string ToolTipText { get; set; } = string.Empty;
        public object Tag { get; set; }
        public DataGridViewCellStyle Style { get; set; } = new();
        public DataGridViewRow OwningRow { get; internal set; }
        public void Dispose() { }
    }

    public class DataGridViewCellCollection : BaseCollection
    {
        private readonly DataGridViewRow _owner;
        public DataGridViewCellCollection(DataGridViewRow owner = null) { _owner = owner; }
        public DataGridViewCell this[int index]
        {
            get
            {
                while (InnerList.Count <= index)
                {
                    InnerList.Add(new DataGridViewCell { ColumnIndex = InnerList.Count, OwningRow = _owner });
                }
                return (DataGridViewCell)InnerList[index];
            }
            set => InnerList[index] = value;
        }
        public int Add(DataGridViewCell cell)
        {
            cell.ColumnIndex = InnerList.Count;
            cell.OwningRow = _owner;
            return InnerList.Add(cell);
        }
    }

    public class DataGridViewRow : DataGridViewBand
    {
        public DataGridViewCellCollection Cells { get; }
        public int Height { get; set; } = 22;
        public int MinimumHeight { get; set; } = 3;
        public bool IsNewRow { get; internal set; }

        public DataGridViewRow()
        {
            Cells = new DataGridViewCellCollection(this);
        }
    }

    public class DataGridViewColumnCollection : BaseCollection
    {
        public DataGridViewColumn this[int index] => (DataGridViewColumn)InnerList[index];
        public int Add(DataGridViewColumn col) { col.Index = InnerList.Count; return InnerList.Add(col); }
        public int Add(string columnName, string headerText) => Add(new DataGridViewTextBoxColumn { Name = columnName, HeaderText = headerText });
        public void AddRange(params DataGridViewColumn[] columns) { if (columns != null) foreach (var c in columns) Add(c); }
        public void Remove(DataGridViewColumn col) => InnerList.Remove(col);
        public void RemoveAt(int index) => InnerList.RemoveAt(index);
    }

    public class DataGridViewRowCollection : BaseCollection
    {
        public DataGridViewRow this[int index] => (DataGridViewRow)InnerList[index];
        public int Add() => Add(new DataGridViewRow());
        public int Add(params object[] values)
        {
            var row = new DataGridViewRow { Index = InnerList.Count };
            if (values != null)
            {
                for (int i = 0; i < values.Length; i++)
                {
                    row.Cells.Add(new DataGridViewCell { Value = values[i], RowIndex = row.Index, ColumnIndex = i, OwningRow = row });
                }
            }
            return InnerList.Add(row);
        }
        public int Add(DataGridViewRow row)
        {
            row.Index = InnerList.Count;
            return InnerList.Add(row);
        }
        public void Insert(int rowIndex, DataGridViewRow row) => InnerList.Insert(rowIndex, row);
        public void Remove(DataGridViewRow row) => InnerList.Remove(row);
        public void RemoveAt(int index) => InnerList.RemoveAt(index);
    }

    public class DataGridViewSelectedCellCollection : BaseCollection
    {
        public DataGridViewCell this[int index] => (DataGridViewCell)InnerList[index];
    }

    public class DataGridViewSelectedRowCollection : BaseCollection
    {
        public DataGridViewRow this[int index] => (DataGridViewRow)InnerList[index];
    }

    public class DataGridViewRowsAddedEventArgs(int rowIndex, int rowCount) : EventArgs
    {
        public int RowIndex { get; } = rowIndex;
        public int RowCount { get; } = rowCount;
    }
    public delegate void DataGridViewRowsAddedEventHandler(object sender, DataGridViewRowsAddedEventArgs e);

    public class DataGridViewRowEventArgs(DataGridViewRow row) : EventArgs
    {
        public DataGridViewRow Row { get; } = row;
    }
    public delegate void DataGridViewRowEventHandler(object sender, DataGridViewRowEventArgs e);

    public class DataGridViewCellEventArgs(int columnIndex, int rowIndex) : EventArgs
    {
        public int ColumnIndex { get; } = columnIndex;
        public int RowIndex { get; } = rowIndex;
    }
    public delegate void DataGridViewCellEventHandler(object sender, DataGridViewCellEventArgs e);

    public class DataGridViewCellCancelEventArgs(int columnIndex, int rowIndex) : CancelEventArgs
    {
        public int ColumnIndex { get; } = columnIndex;
        public int RowIndex { get; } = rowIndex;
    }
    public delegate void DataGridViewCellCancelEventHandler(object sender, DataGridViewCellCancelEventArgs e);

    public class DataGridViewCellMouseEventArgs(int columnIndex, int rowIndex, int localX, int localY, MouseEventArgs e)
        : MouseEventArgs(e?.Button ?? MouseButtons.None, e?.Clicks ?? 0, localX, localY, e?.Delta ?? 0)
    {
        public int ColumnIndex { get; } = columnIndex;
        public int RowIndex { get; } = rowIndex;
    }
    public delegate void DataGridViewCellMouseEventHandler(object sender, DataGridViewCellMouseEventArgs e);
}

namespace System.Management
{
    public class ManagementBaseObject : Component
    {
        protected readonly Dictionary<string, object> Properties = new(StringComparer.OrdinalIgnoreCase);

        public virtual object this[string propertyName]
        {
            get => propertyName != null && Properties.TryGetValue(propertyName, out var v) ? v : null;
            set { if (propertyName != null) Properties[propertyName] = value; }
        }
    }

    public class ManagementObject : ManagementBaseObject
    {
        public ManagementObject() { }
        public ManagementObject(string path) { }
    }

    public sealed class ManagementObjectCollection : IEnumerable, IDisposable
    {
        private readonly List<ManagementObject> _items;
        internal ManagementObjectCollection(List<ManagementObject> items) { _items = items; }
        public int Count => _items.Count;
        public IEnumerator GetEnumerator() => _items.GetEnumerator();
        public void Dispose() { }
    }

    /// <summary>
    /// Linux /proc-backed shim for Windows WMI System.Management.ManagementClass("Win32_Process").
    /// Allows third-party LiveSplit C# auto-splitters to query ExecutablePath, CommandLine, and ProcessId on Linux.
    /// </summary>
    public class ManagementClass : ManagementObject
    {
        private readonly string _className;

        public ManagementClass() { }
        public ManagementClass(string path) { _className = path; }

        public ManagementObjectCollection GetInstances()
        {
            var list = new List<ManagementObject>();
            if (string.Equals(_className, "Win32_Process", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (string dir in Directory.EnumerateDirectories("/proc"))
                    {
                        string name = Path.GetFileName(dir);
                        if (!int.TryParse(name, out int pid) || pid <= 0) continue;
                        try
                        {
                            string exe = null;
                            try { exe = File.ResolveLinkTarget($"/proc/{pid}/exe", true)?.FullName; } catch { }

                            byte[] raw = File.ReadAllBytes($"/proc/{pid}/cmdline");
                            var args = new List<string>();
                            int start = 0;
                            for (int i = 0; i <= raw.Length; i++)
                            {
                                if (i == raw.Length || raw[i] == 0)
                                {
                                    if (i > start)
                                    {
                                        string token = Encoding.UTF8.GetString(raw, start, i - start);
                                        args.Add(token.Contains(' ') ? $"\"{token}\"" : token);
                                    }
                                    start = i + 1;
                                }
                            }

                            var obj = new ManagementObject();
                            obj["ProcessId"] = (uint)pid;
                            obj["ExecutablePath"] = exe ?? string.Empty;
                            obj["CommandLine"] = string.Join(' ', args);
                            obj["Name"] = !string.IsNullOrEmpty(exe) ? Path.GetFileName(exe) : string.Empty;
                            list.Add(obj);
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return new ManagementObjectCollection(list);
        }
    }
}

namespace LiveSplit.View
{
    /// <summary>
    /// Compatibility shim for third-party components that reference LiveSplit.View.ComponentSettingsDialog.
    /// </summary>
    public class ComponentSettingsDialog : System.Windows.Forms.Form
    {
        public object Component { get; set; }
        public ComponentSettingsDialog() { }
        public ComponentSettingsDialog(object component) { Component = component; }
    }
}
