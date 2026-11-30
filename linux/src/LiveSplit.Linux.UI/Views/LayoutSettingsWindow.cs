using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiveSplit.Linux.UI.Bridge;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Options;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Collections.Generic;
using System.Xml;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Windows-aligned tabbed Layout Settings dialog:
/// Tab 0 = Layout (Background, Colors, Fonts, Window &amp; Rendering options),
/// Tabs 1..N = individual settings tabs for every component in the current layout!
/// </summary>
public sealed class LayoutSettingsWindow : Window
{
    private readonly LiveSplitAppController _controller;

    public LayoutSettingsWindow(LiveSplitAppController controller, int initialTabIndex = 0)
    {
        _controller = controller;
        var layout = controller.State.Layout;
        var s = layout.Settings;

        // Snapshot layout settings + every component's XML so Cancel cleanly reverts
        var origSettings = (LayoutSettings)s.Clone();
        var compSnapshots = new List<(IComponent Comp, XmlNode Xml)>();
        var doc = new XmlDocument();
        foreach (var lc in layout.LayoutComponents)
        {
            if (lc.Component != null)
            {
                try { compSnapshots.Add((lc.Component, lc.Component.GetSettings(doc))); } catch { }
            }
        }

        Title = L10n.T("Layout Settings");
        Width = 560;
        Height = 660;
        MinWidth = 480;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var tabs = new List<TabItem>
        {
            new()
            {
                Header = L10n.T("Layout"),
                Content = new ScrollViewer { Content = BuildLayoutSettingsTab(s), Padding = new Thickness(12) }
            }
        };

        foreach (var lc in layout.LayoutComponents)
        {
            if (lc.Component == null) continue;
            var wfCtrl = lc.Component.GetSettingsControl(layout.Mode);
            if (wfCtrl == null) continue;

            tabs.Add(new TabItem
            {
                Header = L10n.T(lc.Component.ComponentName),
                Content = WinFormsControlHost.BuildAvaloniaView(wfCtrl)
            });
        }

        var tabControl = new TabControl
        {
            ItemsSource = tabs,
            SelectedIndex = Math.Clamp(initialTabIndex, 0, tabs.Count - 1)
        };

        var okBtn = new Button { Content = L10n.T("OK"), MinWidth = 84, IsDefault = true };
        var cancelBtn = new Button { Content = L10n.T("Cancel"), MinWidth = 84, IsCancel = true };

        okBtn.Click += (_, _) =>
        {
            layout.HasChanged = true;
            _controller.RefreshRendererComponents();
            Close(true);
        };

        cancelBtn.Click += (_, _) =>
        {
            layout.Settings = origSettings;
            _controller.State.LayoutSettings = origSettings;
            foreach (var (comp, xml) in compSnapshots)
            {
                try { if (xml != null) comp.SetSettings(xml); } catch { }
            }
            _controller.RefreshRendererComponents();
            Close(false);
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(12, 8, 12, 12)
        };
        footer.Children.Add(okBtn);
        footer.Children.Add(cancelBtn);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(tabControl);
        Content = root;
    }

    private Control BuildLayoutSettingsTab(LayoutSettings s)
    {
        var stack = new StackPanel { Spacing = 10 };

        // 1. Background card
        var bgTypes = new[]
        {
            L10n.T("Solid Color"),
            L10n.T("Vertical Gradient"),
            L10n.T("Horizontal Gradient"),
            L10n.T("Image")
        };
        var bgTypeBox = new ComboBox
        {
            ItemsSource = bgTypes,
            SelectedIndex = Math.Clamp((int)s.BackgroundType, 0, bgTypes.Length - 1),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        bgTypeBox.SelectionChanged += (_, _) =>
        {
            if (bgTypeBox.SelectedIndex >= 0) s.BackgroundType = (BackgroundType)bgTypeBox.SelectedIndex;
            _controller.RefreshRendererComponents();
        };

        var opacitySlider = new Slider { Minimum = 0.2, Maximum = 1.0, Value = Math.Clamp(s.Opacity, 0.2, 1.0) };
        opacitySlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty) { s.Opacity = (float)opacitySlider.Value; _controller.RefreshRendererComponents(); }
        };

        var bgStack = new StackPanel { Spacing = 6 };
        bgStack.Children.Add(MakeRow(L10n.T("Background Type:"), bgTypeBox));
        bgStack.Children.Add(MakeColorRow(L10n.T("Background Color 1:"), () => s.BackgroundColor, c => s.BackgroundColor = c));
        bgStack.Children.Add(MakeColorRow(L10n.T("Background Color 2:"), () => s.BackgroundColor2, c => s.BackgroundColor2 = c));
        bgStack.Children.Add(MakeRow(L10n.T("Opacity:"), opacitySlider));
        stack.Children.Add(MakeCard(L10n.T("Background"), bgStack));

        // 2. Colors card (2-column compact layout matching Windows LayoutSettingsControl)
        var colorGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto")
        };
        void AddColorCell(int row, int col, string label, Func<System.Drawing.Color> getter, Action<System.Drawing.Color> setter)
        {
            var ctrl = MakeCompactColorRow(label, getter, setter);
            ctrl.Margin = new Thickness(col == 0 ? 0 : 8, 2, col == 0 ? 8 : 0, 2);
            Grid.SetRow(ctrl, row);
            Grid.SetColumn(ctrl, col);
            colorGrid.Children.Add(ctrl);
        }

        AddColorCell(0, 0, L10n.T("Text:"), () => s.TextColor, c => s.TextColor = c);
        AddColorCell(0, 1, L10n.T("Shadows:"), () => s.ShadowsColor, c => s.ShadowsColor = c);
        AddColorCell(1, 0, L10n.T("Ahead (Gaining Time):"), () => s.AheadGainingTimeColor, c => s.AheadGainingTimeColor = c);
        AddColorCell(1, 1, L10n.T("Ahead (Losing Time):"), () => s.AheadLosingTimeColor, c => s.AheadLosingTimeColor = c);
        AddColorCell(2, 0, L10n.T("Behind (Losing Time):"), () => s.BehindLosingTimeColor, c => s.BehindLosingTimeColor = c);
        AddColorCell(2, 1, L10n.T("Behind (Gaining Time):"), () => s.BehindGainingTimeColor, c => s.BehindGainingTimeColor = c);
        AddColorCell(3, 0, L10n.T("Best Segment:"), () => s.BestSegmentColor, c => s.BestSegmentColor = c);
        AddColorCell(3, 1, L10n.T("Not Running:"), () => s.NotRunningColor, c => s.NotRunningColor = c);
        AddColorCell(4, 0, L10n.T("Paused:"), () => s.PausedColor, c => s.PausedColor = c);
        AddColorCell(4, 1, L10n.T("Separators:"), () => s.SeparatorsColor, c => s.SeparatorsColor = c);
        AddColorCell(5, 0, L10n.T("Thin Separators:"), () => s.ThinSeparatorsColor, c => s.ThinSeparatorsColor = c);
        stack.Children.Add(MakeCard(L10n.T("Colors"), colorGrid));

        // 3. Fonts card
        var fontStack = new StackPanel { Spacing = 6 };
        fontStack.Children.Add(MakeFontRow(L10n.T("Timer Font:"), () => s.TimerFont, f => s.TimerFont = f));
        fontStack.Children.Add(MakeFontRow(L10n.T("Times Font:"), () => s.TimesFont, f => s.TimesFont = f));
        fontStack.Children.Add(MakeFontRow(L10n.T("Text Font:"), () => s.TextFont, f => s.TextFont = f));
        stack.Children.Add(MakeCard(L10n.T("Fonts"), fontStack));

        // 4. Options card (2-column checkboxes matching Windows)
        var optGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto")
        };
        void AddOpt(int r, int c, string text, bool initial, Action<bool> setter)
        {
            var cb = new CheckBox { Content = text, IsChecked = initial, Margin = new Thickness(0, 2) };
            cb.IsCheckedChanged += (_, _) => { setter(cb.IsChecked == true); _controller.RefreshRendererComponents(); };
            Grid.SetRow(cb, r); Grid.SetColumn(cb, c);
            optGrid.Children.Add(cb);
        }

        AddOpt(0, 0, L10n.T("Always on Top"), s.AlwaysOnTop, v => s.AlwaysOnTop = v);
        AddOpt(0, 1, L10n.T("Anti-Aliasing"), s.AntiAliasing, v => s.AntiAliasing = v);
        AddOpt(1, 0, L10n.T("Allow Moving"), s.AllowMoving, v => s.AllowMoving = v);
        AddOpt(1, 1, L10n.T("Drop Shadows"), s.DropShadows, v => s.DropShadows = v);
        AddOpt(2, 0, L10n.T("Allow Resizing"), s.AllowResizing, v => s.AllowResizing = v);
        AddOpt(2, 1, L10n.T("Show Best Segments"), s.ShowBestSegments, v => s.ShowBestSegments = v);
        AddOpt(3, 0, L10n.T("Use Rainbow Best Segment Color"), s.UseRainbowColor, v => s.UseRainbowColor = v);
        stack.Children.Add(MakeCard(L10n.T("Options"), optGrid));

        return stack;
    }

    private Control MakeColorRow(string label, Func<System.Drawing.Color> getter, Action<System.Drawing.Color> setter)
    {
        var btn = CreateColorButton(getter, setter);
        return MakeRow(label, btn);
    }

    private Control MakeCompactColorRow(string label, Func<System.Drawing.Color> getter, Action<System.Drawing.Color> setter)
    {
        var dock = new DockPanel();
        var btn = CreateColorButton(getter, setter);
        btn.Width = 48;
        DockPanel.SetDock(btn, Dock.Right);
        dock.Children.Add(btn);
        dock.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 6, 0) });
        return dock;
    }

    private Button CreateColorButton(Func<System.Drawing.Color> getter, Action<System.Drawing.Color> setter)
    {
        var c = getter();
        var btn = new Button
        {
            Width = 64,
            Height = 24,
            Background = new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B)),
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1)
        };
        btn.Click += async (_, _) =>
        {
            var dlg = new ColorPickerWindow(getter());
            var res = await dlg.ShowDialog<System.Drawing.Color?>(this);
            if (res.HasValue)
            {
                setter(res.Value);
                btn.Background = new SolidColorBrush(Color.FromArgb(res.Value.A, res.Value.R, res.Value.G, res.Value.B));
                _controller.RefreshRendererComponents();
            }
        };
        return btn;
    }

    private Control MakeFontRow(string label, Func<System.Drawing.Font> getter, Action<System.Drawing.Font> setter)
    {
        var f = getter();
        var btn = new Button { Content = $"{f.Name} {f.Size:F0}pt {f.Style}", HorizontalAlignment = HorizontalAlignment.Stretch };
        btn.Click += async (_, _) =>
        {
            var dlg = new FontPickerWindow(getter());
            var chosen = await dlg.ShowDialog<System.Drawing.Font>(this);
            if (chosen != null)
            {
                setter(chosen);
                btn.Content = $"{chosen.Name} {chosen.Size:F0}pt {chosen.Style}";
                _controller.RefreshRendererComponents();
            }
        };
        return MakeRow(label, btn);
    }

    private static Control MakeCard(string header, Control content)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = header, FontWeight = FontWeight.SemiBold, FontSize = 13 });
        stack.Children.Add(content);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(28, 30, 38)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 68, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(11, 9),
            Child = stack
        };
    }

    private static Control MakeRow(string label, Control ctrl)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("190,*") };
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tb, 0);
        Grid.SetColumn(ctrl, 1);
        g.Children.Add(tb);
        g.Children.Add(ctrl);
        return g;
    }
}
