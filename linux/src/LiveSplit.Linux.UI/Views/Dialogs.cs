using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiveSplit.Linux.Native.Input;
using LiveSplit.Linux.Native.Process;
using LiveSplit.Linux.UI.Bridge;
using LiveSplit.Linux.UI.Core;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Drawing;
using System.Linq;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Views;

public sealed class MessageBoxWindow : Window
{
    public MessageBoxWindow(string caption, string text, WF.MessageBoxButtons buttons)
    {
        Title = string.IsNullOrEmpty(caption) ? "LiveSplit" : L10n.T(caption);
        Width = 420;
        SizeToContent = SizeToContent.Height;
        MinHeight = 140;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0)
        };

        void AddBtn(string label, WF.DialogResult res, bool isDefault = false)
        {
            var b = new Button { Content = L10n.T(label), MinWidth = 76, IsDefault = isDefault };
            b.Click += (_, _) => Close(res);
            btnBar.Children.Add(b);
        }

        switch (buttons)
        {
            case WF.MessageBoxButtons.OKCancel:
                AddBtn("OK", WF.DialogResult.OK, true);
                AddBtn("Cancel", WF.DialogResult.Cancel);
                break;
            case WF.MessageBoxButtons.YesNo:
                AddBtn("Yes", WF.DialogResult.Yes, true);
                AddBtn("No", WF.DialogResult.No);
                break;
            case WF.MessageBoxButtons.YesNoCancel:
                AddBtn("Yes", WF.DialogResult.Yes, true);
                AddBtn("No", WF.DialogResult.No);
                AddBtn("Cancel", WF.DialogResult.Cancel);
                break;
            default:
                AddBtn("OK", WF.DialogResult.OK, true);
                break;
        }

        DockPanel.SetDock(btnBar, Dock.Bottom);
        root.Children.Add(btnBar);
        root.Children.Add(new TextBlock { Text = text ?? string.Empty, TextWrapping = TextWrapping.Wrap });
        Content = root;
    }
}

/// <summary>
/// Upstream EditHistoryDialog: the recent files, newest first; "Remove Selected", OK keeps what is left.
/// Closes with the remaining paths (oldest first, like the settings store them) or null on Cancel.
/// </summary>
public sealed class EditHistoryWindow : Window
{
    public EditHistoryWindow(System.Collections.Generic.IEnumerable<string> history)
    {
        Title = L10n.T("Edit History");
        Width = 520;
        Height = 360;
        MinWidth = 320;
        MinHeight = 200;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var items = new System.Collections.ObjectModel.ObservableCollection<string>(
            history.Reverse().Where(x => !string.IsNullOrEmpty(x)).Distinct());
        var list = new ListBox { ItemsSource = items, SelectionMode = SelectionMode.Multiple };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Auto);

        var remove = new Button { Content = L10n.T("Remove Selected"), MinWidth = 120 };
        remove.Click += (_, _) =>
        {
            foreach (string item in list.SelectedItems?.Cast<string>().ToList() ?? [])
                items.Remove(item);
        };
        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        ok.Click += (_, _) => Close(items.Reverse().ToList());
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(remove, Dock.Left);
        buttons.Children.Add(remove);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(ok);
        right.Children.Add(cancel);
        buttons.Children.Add(right);

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(list);
        Content = root;
    }
}

/// <summary>Upstream InputBox (one or two prompts). Closes with the values, or null on Cancel.</summary>
public sealed class InputBoxWindow : Window
{
    public InputBoxWindow(string title, string[] prompts, string[] values)
    {
        Title = string.IsNullOrEmpty(title) ? "LiveSplit" : L10n.T(title);
        Width = 400;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var boxes = new TextBox[prompts.Length];
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 6 };
        for (int i = 0; i < prompts.Length; i++)
        {
            stack.Children.Add(new TextBlock { Text = L10n.T(prompts[i] ?? string.Empty), TextWrapping = TextWrapping.Wrap });
            boxes[i] = new TextBox { Text = i < values.Length ? values[i] : string.Empty };
            stack.Children.Add(boxes[i]);
        }

        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };
        ok.Click += (_, _) => Close(boxes.Select(b => b.Text ?? string.Empty).ToArray());
        cancel.Click += (_, _) => Close(null);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);
        Content = stack;
        Opened += (_, _) => boxes.FirstOrDefault()?.Focus();
    }
}

/// <summary>
/// Upstream TwitchGameResolveDialog: search, pick a result or "No Game". Closes with the picked index
/// (-1 for "No Game"), or null on Cancel.
/// </summary>
public sealed class SearchChoiceWindow : Window
{
    public SearchChoiceWindow(string title, string query, Func<string, System.Collections.Generic.IList<string>> search, bool allowNone)
    {
        Title = L10n.T(title);
        Width = 440;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var box = new TextBox { Text = query ?? string.Empty };
        var list = new ListBox();
        var searchButton = new Button { Content = L10n.T("Search"), MinWidth = 76 };
        void Run()
        {
            list.ItemsSource = search(box.Text) ?? [];
            if (list.ItemCount > 0) list.SelectedIndex = 0;
        }
        searchButton.Click += (_, _) => Run();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { Run(); e.Handled = true; }
        };

        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76 };
        ok.Click += (_, _) => { if (list.SelectedIndex >= 0) Close((int?)list.SelectedIndex); };
        list.DoubleTapped += (_, _) => { if (list.SelectedIndex >= 0) Close((int?)list.SelectedIndex); };
        var none = new Button { Content = L10n.T("No Game"), MinWidth = 76, IsVisible = allowNone };
        none.Click += (_, _) => Close((int?)-1);
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(searchButton, Dock.Right);
        searchButton.Margin = new Thickness(8, 0, 0, 0);
        top.Children.Add(searchButton);
        top.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(none);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(list);
        Content = root;
        Opened += (_, _) => Run();
    }
}

/// <summary>Upstream LoginBox: user name, password, "Remember". Closes with the result, or null on Cancel.</summary>
public sealed class LoginBoxWindow : Window
{
    public sealed record Result(string User, string Password, bool Remember);

    public LoginBoxWindow(string title, string userPrompt, string passwordPrompt, string user, string password, bool remember)
    {
        Title = string.IsNullOrEmpty(title) ? "LiveSplit" : L10n.T(title);
        Width = 420;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var userBox = new TextBox { Text = user ?? string.Empty };
        var passwordBox = new TextBox { Text = password ?? string.Empty, PasswordChar = '•' };
        var rememberBox = new CheckBox { Content = L10n.T("Remember"), IsChecked = remember };
        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };
        ok.Click += (_, _) => Close(new Result(userBox.Text ?? string.Empty, passwordBox.Text ?? string.Empty, rememberBox.IsChecked == true));
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 6 };
        stack.Children.Add(new TextBlock { Text = L10n.T(userPrompt ?? string.Empty), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(userBox);
        stack.Children.Add(new TextBlock { Text = L10n.T(passwordPrompt ?? string.Empty), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(passwordBox);
        stack.Children.Add(rememberBox);
        stack.Children.Add(buttons);
        Content = stack;
        Opened += (_, _) => userBox.Focus();
    }
}

public sealed class TextInputWindow : Window
{
    public TextInputWindow(string title, string prompt, string initialText)
    {
        Title = title;
        Width = 360;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var box = new TextBox { Text = initialText ?? string.Empty };
        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };

        ok.Click += (_, _) => Close(box.Text);
        cancel.Click += (_, _) => Close(null);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);

        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(box);
        stack.Children.Add(btns);
        Content = stack;
    }
}

public sealed class ColorPickerWindow : Window
{
    private readonly Slider _r, _g, _b, _a;
    private readonly TextBox _hex;
    private readonly Border _preview;
    private bool _syncing;

    public ColorPickerWindow(System.Drawing.Color initial)
    {
        Title = L10n.T("Color Picker");
        Width = 360;
        Height = 310;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _preview = new Border
        {
            Height = 42,
            CornerRadius = new CornerRadius(4),
            BorderBrush = Avalonia.Media.Brushes.Gray,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 8)
        };

        _r = MakeSlider(initial.R);
        _g = MakeSlider(initial.G);
        _b = MakeSlider(initial.B);
        _a = MakeSlider(initial.A);
        _hex = new TextBox { Watermark = "#AARRGGBB" };

        void SyncFromSliders()
        {
            if (_syncing) return;
            _syncing = true;
            byte a = (byte)_a.Value, r = (byte)_r.Value, g = (byte)_g.Value, b = (byte)_b.Value;
            _preview.Background = new SolidColorBrush(Avalonia.Media.Color.FromArgb(a, r, g, b));
            _hex.Text = $"#{a:X2}{r:X2}{g:X2}{b:X2}";
            _syncing = false;
        }

        _r.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) SyncFromSliders(); };
        _g.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) SyncFromSliders(); };
        _b.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) SyncFromSliders(); };
        _a.PropertyChanged += (_, e) => { if (e.Property == Slider.ValueProperty) SyncFromSliders(); };

        _hex.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            string s = (_hex.Text ?? "").Trim().TrimStart('#');
            if (s.Length == 8 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint argb))
            {
                _syncing = true;
                _a.Value = (argb >> 24) & 0xFF;
                _r.Value = (argb >> 16) & 0xFF;
                _g.Value = (argb >> 8) & 0xFF;
                _b.Value = argb & 0xFF;
                _preview.Background = new SolidColorBrush(Avalonia.Media.Color.FromUInt32(argb));
                _syncing = false;
            }
        };

        SyncFromSliders();

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("60,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto") };
        AddRow(grid, 0, "R", _r);
        AddRow(grid, 1, "G", _g);
        AddRow(grid, 2, "B", _b);
        AddRow(grid, 3, "A", _a);
        AddRow(grid, 4, "Hex", _hex);

        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };
        ok.Click += (_, _) => Close(System.Drawing.Color.FromArgb((byte)_a.Value, (byte)_r.Value, (byte)_g.Value, (byte)_b.Value));
        cancel.Click += (_, _) => Close(null);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 6 };
        stack.Children.Add(_preview);
        stack.Children.Add(grid);
        stack.Children.Add(buttons);
        Content = stack;
    }

    private static Slider MakeSlider(byte val) => new() { Minimum = 0, Maximum = 255, Value = val };

    private static void AddRow(Grid grid, int row, string label, Control ctrl)
    {
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(tb, row); Grid.SetColumn(tb, 0);
        Grid.SetRow(ctrl, row); Grid.SetColumn(ctrl, 1);
        grid.Children.Add(tb);
        grid.Children.Add(ctrl);
    }
}

public sealed class FontPickerWindow : Window
{
    public FontPickerWindow(System.Drawing.Font initial)
    {
        Title = L10n.T("Font Picker");
        Width = 420;
        Height = 250;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var families = System.Drawing.FontFamily.Families.Select(f => f.Name).ToList();
        var familyBox = new ComboBox { ItemsSource = families, HorizontalAlignment = HorizontalAlignment.Stretch };
        string initName = initial?.Name ?? "Noto Sans";
        int idx = families.FindIndex(f => string.Equals(f, initName, StringComparison.OrdinalIgnoreCase));
        familyBox.SelectedIndex = idx >= 0 ? idx : 0;

        var sizeBox = new NumericUpDown { Minimum = 6, Maximum = 144, Increment = 1, Value = (decimal)(initial?.Size ?? 12f), FormatString = "F1" };
        var boldCb = new CheckBox { Content = L10n.T("Bold"), IsChecked = initial?.Bold == true };
        var italicCb = new CheckBox { Content = L10n.T("Italic"), IsChecked = initial?.Italic == true };

        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };

        ok.Click += (_, _) =>
        {
            string fam = familyBox.SelectedItem?.ToString() ?? "Noto Sans";
            float size = (float)(sizeBox.Value ?? 12m);
            var style = System.Drawing.FontStyle.Regular;
            if (boldCb.IsChecked == true) style |= System.Drawing.FontStyle.Bold;
            if (italicCb.IsChecked == true) style |= System.Drawing.FontStyle.Italic;
            Close(new System.Drawing.Font(fam, size, style, System.Drawing.GraphicsUnit.Point));
        };
        cancel.Click += (_, _) => Close(null);

        var stylesRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        stylesRow.Children.Add(boldCb);
        stylesRow.Children.Add(italicCb);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);

        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = L10n.T("Font Family:") });
        stack.Children.Add(familyBox);
        stack.Children.Add(new TextBlock { Text = L10n.T("Size (pt):") });
        stack.Children.Add(sizeBox);
        stack.Children.Add(stylesRow);
        stack.Children.Add(btns);
        Content = stack;
    }
}

public sealed class ComponentSettingsWindow : Window
{
    public ComponentSettingsWindow(IComponent component, LayoutMode mode)
    {
        Title = $"{L10n.T(component.ComponentName)} — {L10n.T("Settings")}";
        Width = 560;
        Height = 500;
        MinWidth = 420;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var doc = new System.Xml.XmlDocument();
        var originalXml = component.GetSettings(doc);

        var root = new DockPanel { Margin = new Thickness(12) };
        var btnBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var ok = new Button { Content = L10n.T("OK"), MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 80, IsCancel = true };

        ok.Click += (_, _) => Close(true);
        cancel.Click += (_, _) =>
        {
            if (originalXml != null)
            {
                try { component.SetSettings(originalXml); } catch { }
            }
            Close(false);
        };

        btnBar.Children.Add(ok);
        btnBar.Children.Add(cancel);
        DockPanel.SetDock(btnBar, Dock.Bottom);
        root.Children.Add(btnBar);

        WF.Control wfControl = null;
        try { wfControl = component.GetSettingsControl(mode); }
        catch (Exception ex)
        {
            root.Children.Add(new TextBlock { Text = $"Unable to load settings UI: {ex.Message}", TextWrapping = TextWrapping.Wrap });
            Content = root;
            return;
        }

        root.Children.Add(WinFormsControlHost.BuildAvaloniaView(wfControl));
        Content = root;
    }
}

public sealed class AboutWindow : Window
{
    public AboutWindow()
    {
        Title = L10n.T("About LiveSplit");
        Width = 480;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        int ptraceScope = LinuxProcessMemory.GetPtraceScope();
        bool hasPerm = LinuxProcessMemory.HasMemoryReadPermission();
        string session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "unknown";

        var stack = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        stack.Children.Add(new TextBlock { Text = "LiveSplit Linux (.NET 10 + Avalonia)", FontSize = 18, FontWeight = FontWeight.Bold });
        stack.Children.Add(new TextBlock
        {
            Text = "Native Linux port of LiveSplit supporting Native Linux (ELF) and Proton/Wine (PE32/PE32+ WoW64) games, ASL (Roslyn), ASR (WASM), SourceSplit Linux (HL2/Source), and BunnySplit Linux (HL1/GoldSrc).",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85
        });

        stack.Children.Add(new Border
        {
            Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(32, 34, 42)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Child = new TextBlock
            {
                Text = $"Session: {session}\n" +
                       $"Language: {L10n.CurrentLanguage.DisplayName} ({L10n.CurrentLanguage.Code})\n" +
                       $"Input Backends: {LinuxInputManager.Instance.ActiveBackendsSummary}\n" +
                       $"Yama ptrace_scope: {ptraceScope} ({(hasPerm ? "OK" : "CAP_SYS_PTRACE required")})\n" +
                       $"Runtime: .NET {Environment.Version}",
                FontFamily = new Avalonia.Media.FontFamily("Monospace"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            }
        });

        var closeBtn = new Button { Content = L10n.T("Close"), HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80, IsDefault = true };
        closeBtn.Click += (_, _) => Close();
        stack.Children.Add(closeBtn);
        Content = stack;
    }
}

public sealed class SetSizeWindow : Window
{
    public SetSizeWindow(int currentWidth, int currentHeight)
    {
        Title = L10n.T("Set Layout Size");
        Width = 300;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var wBox = new NumericUpDown { Minimum = 160, Maximum = 3840, Increment = 10, Value = currentWidth, FormatString = "F0" };
        var hBox = new NumericUpDown { Minimum = 40, Maximum = 2160, Increment = 10, Value = currentHeight, FormatString = "F0" };

        var ok = new Button { Content = L10n.T("OK"), MinWidth = 76, IsDefault = true };
        var cancel = new Button { Content = L10n.T("Cancel"), MinWidth = 76, IsCancel = true };
        ok.Click += (_, _) => Close(((int)(wBox.Value ?? currentWidth), (int)(hBox.Value ?? currentHeight)));
        cancel.Click += (_, _) => Close(null);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("90,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        var lw = new TextBlock { Text = L10n.T("Width:"), VerticalAlignment = VerticalAlignment.Center };
        var lh = new TextBlock { Text = L10n.T("Height:"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetRow(lw, 0); Grid.SetColumn(lw, 0);
        Grid.SetRow(wBox, 0); Grid.SetColumn(wBox, 1);
        Grid.SetRow(lh, 1); Grid.SetColumn(lh, 0);
        Grid.SetRow(hBox, 1); Grid.SetColumn(hBox, 1);
        wBox.Margin = new Thickness(0, 4);
        hBox.Margin = new Thickness(0, 4);
        grid.Children.Add(lw); grid.Children.Add(wBox);
        grid.Children.Add(lh); grid.Children.Add(hBox);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);

        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(grid);
        stack.Children.Add(btns);
        Content = stack;
    }
}
