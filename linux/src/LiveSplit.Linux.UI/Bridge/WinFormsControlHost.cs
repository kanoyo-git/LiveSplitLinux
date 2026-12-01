using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Localization;
using System;
using System.Collections.Generic;
using System.Linq;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Bridge;

/// <summary>
/// Translates any upstream LiveSplit WinForms component settings Control tree
/// (TimerSettings, SplitsSettings, TitleSettings, ASL TreeView, ASR dynamic widgets, etc.)
/// into live, interactive native Avalonia controls.
/// </summary>
public static class WinFormsControlHost
{
    public static Control BuildAvaloniaView(WF.Control root)
    {
        if (root == null)
        {
            return new TextBlock
            {
                Text = L10n.T("This component has no configurable settings."),
                Margin = new Thickness(12),
                Opacity = 0.7
            };
        }

        root.TriggerLoadRecursive();
        root.RefreshBindings();

        // Apply upstream UiLocalizer (ru-RU / zh-CN / en-US) to all component controls
        if (L10n.CurrentLanguage.RequiresLocalization)
        {
            ApplyLocalizationRecursive(root, L10n.CurrentLanguage);
        }

        return new ScrollViewer
        {
            Content = ConvertControl(root),
            Padding = new Thickness(10)
        };
    }

    private static void ApplyLocalizationRecursive(WF.Control control, AppLanguage lang)
    {
        if (control == null) return;

        if (control is not WF.TextBoxBase and not WF.ComboBox and not WF.ListBox and not WF.NumericUpDown and not WF.DomainUpDown and not WF.DateTimePicker
            && !string.IsNullOrWhiteSpace(control.Text))
        {
            control.Text = UiLocalizer.Translate(control.Text, lang);
        }

        if (control is WF.ComboBox cmb)
        {
            cmb.FormattingEnabled = true;
            cmb.Format += (_, e) =>
            {
                if (e.Value is string s) e.Value = UiLocalizer.Translate(s, lang);
                else if (e.ListItem is string raw) e.Value = UiLocalizer.Translate(raw, lang);
            };
        }

        foreach (WF.Control child in control.Controls)
        {
            ApplyLocalizationRecursive(child, lang);
        }
    }

    private static Control ConvertControl(WF.Control c)
    {
        Control av = c switch
        {
            WF.CheckBox cb => BuildCheckBox(cb),
            WF.RadioButton rb => BuildRadioButton(rb),
            WF.Button btn => BuildButton(btn),
            WF.TextBoxBase tb => BuildTextBox(tb),
            WF.ComboBox cmb => BuildComboBox(cmb),
            WF.NumericUpDown nud => BuildNumericUpDown(nud),
            WF.TrackBar trk => BuildTrackBar(trk),
            WF.TreeView tv => BuildTreeView(tv),
            WF.ListBox lb => BuildListBox(lb),
            WF.LinkLabel ll => BuildLinkLabel(ll),
            WF.Label lbl => BuildLabel(lbl),
            WF.GroupBox gb => BuildGroupBox(gb),
            WF.TabControl tc => BuildTabControl(tc),
            WF.TableLayoutPanel tlp => BuildTableLayout(tlp),
            WF.FlowLayoutPanel flp => BuildFlowLayout(flp),
            _ => BuildContainer(c)
        };

        av.IsVisible = c.Visible;
        av.IsEnabled = c.Enabled;

        c.VisibleChanged += (_, _) => Dispatcher.UIThread.Post(() => av.IsVisible = c.Visible);
        c.EnabledChanged += (_, _) => Dispatcher.UIThread.Post(() => av.IsEnabled = c.Enabled);

        return av;
    }

    private static Control BuildCheckBox(WF.CheckBox cb)
    {
        var av = new CheckBox
        {
            Content = cb.Text,
            IsChecked = cb.Checked,
            Margin = new Thickness(2, 3)
        };
        bool syncing = false;
        av.IsCheckedChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            cb.Checked = av.IsChecked == true;
            syncing = false;
        };
        cb.CheckedChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (syncing) return;
            syncing = true;
            av.IsChecked = cb.Checked;
            syncing = false;
        });
        cb.TextChanged += (_, _) => Dispatcher.UIThread.Post(() => av.Content = cb.Text);
        return av;
    }

    private static Control BuildRadioButton(WF.RadioButton rb)
    {
        var av = new RadioButton
        {
            Content = rb.Text,
            IsChecked = rb.Checked,
            GroupName = rb.Parent?.GetHashCode().ToString() ?? "grp",
            Margin = new Thickness(2, 3)
        };
        bool syncing = false;
        av.IsCheckedChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            rb.Checked = av.IsChecked == true;
            syncing = false;
        };
        rb.CheckedChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (syncing) return;
            syncing = true;
            av.IsChecked = rb.Checked;
            syncing = false;
        });
        return av;
    }

    private static Control BuildButton(WF.Button btn)
    {
        bool isColorSwatch = string.IsNullOrWhiteSpace(btn.Text) && btn.Width <= 60;
        var av = new Button
        {
            Content = string.IsNullOrWhiteSpace(btn.Text) ? "  " : btn.Text,
            MinWidth = isColorSwatch ? 44 : 70,
            MinHeight = 28,
            Margin = new Thickness(2, 3),
            Padding = new Thickness(10, 4)
        };

        void SyncColor()
        {
            if (isColorSwatch || btn.BackColor.A > 0 && btn.BackColor != System.Drawing.SystemColors.Control)
            {
                var c = btn.BackColor;
                av.Background = new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
                av.BorderBrush = Brushes.Gray;
                av.BorderThickness = new Thickness(1);
            }
        }

        SyncColor();
        av.Click += (_, _) => btn.PerformClick();
        btn.TextChanged += (_, _) => Dispatcher.UIThread.Post(() => av.Content = string.IsNullOrWhiteSpace(btn.Text) ? "  " : btn.Text);
        btn.BackColorChanged += (_, _) => Dispatcher.UIThread.Post(SyncColor);
        return av;
    }

    private static Control BuildTextBox(WF.TextBoxBase tb)
    {
        var av = new TextBox
        {
            Text = tb.Text,
            IsReadOnly = tb.ReadOnly,
            AcceptsReturn = tb.Multiline,
            TextWrapping = tb.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MinWidth = Math.Clamp(tb.Width, 120, 360),
            // A long value (a video path) scrolls inside the box instead of widening the settings grid.
            MaxWidth = tb.Multiline ? double.PositiveInfinity : 360,
            MinHeight = tb.Multiline ? 72 : 28,
            Margin = new Thickness(2, 3)
        };
        bool syncing = false;
        av.TextChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            tb.Text = av.Text ?? string.Empty;
            syncing = false;
        };
        av.LostFocus += (_, _) => tb.RaiseLeave();
        tb.TextChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (syncing) return;
            syncing = true;
            av.Text = tb.Text;
            syncing = false;
        });
        return av;
    }

    private static Control BuildComboBox(WF.ComboBox cmb)
    {
        var av = new ComboBox
        {
            MinWidth = Math.Clamp(cmb.Width, 140, 300),
            Margin = new Thickness(2, 3)
        };

        void ReloadItems()
        {
            av.ItemsSource = cmb.Items.Select(i => cmb.GetItemText(i)).ToList();
            if (cmb.SelectedIndex >= 0 && cmb.SelectedIndex < cmb.Items.Count)
            {
                av.SelectedIndex = cmb.SelectedIndex;
            }
            else if (!string.IsNullOrEmpty(cmb.Text))
            {
                for (int i = 0; i < cmb.Items.Count; i++)
                {
                    if (string.Equals(cmb.GetItemText(cmb.Items[i]), cmb.Text, StringComparison.OrdinalIgnoreCase))
                    {
                        av.SelectedIndex = i;
                        break;
                    }
                }
            }
        }

        ReloadItems();
        bool syncing = false;
        av.SelectionChanged += (_, _) =>
        {
            if (syncing || av.SelectedIndex < 0) return;
            syncing = true;
            cmb.SelectedIndex = av.SelectedIndex;
            syncing = false;
        };
        cmb.SelectedIndexChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (syncing) return;
            syncing = true;
            if (cmb.SelectedIndex >= 0 && cmb.SelectedIndex < cmb.Items.Count)
                av.SelectedIndex = cmb.SelectedIndex;
            syncing = false;
        });
        return av;
    }

    private static Control BuildNumericUpDown(WF.NumericUpDown nud)
    {
        var av = new NumericUpDown
        {
            Minimum = nud.Minimum,
            Maximum = nud.Maximum,
            Increment = nud.Increment,
            Value = nud.Value,
            FormatString = nud.DecimalPlaces > 0 ? $"F{nud.DecimalPlaces}" : "F0",
            MinWidth = 100,
            Margin = new Thickness(2, 3)
        };
        bool syncing = false;
        av.ValueChanged += (_, _) =>
        {
            if (syncing || !av.Value.HasValue) return;
            syncing = true;
            nud.Value = av.Value.Value;
            syncing = false;
        };
        nud.ValueChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (syncing) return;
            syncing = true;
            av.Value = nud.Value;
            syncing = false;
        });
        return av;
    }

    private static Control BuildTrackBar(WF.TrackBar trk)
    {
        var av = new Slider
        {
            Minimum = trk.Minimum,
            Maximum = trk.Maximum,
            Value = trk.Value,
            MinWidth = 140,
            Margin = new Thickness(2, 3)
        };
        av.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
                trk.Value = (int)Math.Round(av.Value);
        };
        return av;
    }

    private static Control BuildTreeView(WF.TreeView tv)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(4) };
        var border = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(70, 70, 80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            MinHeight = 160,
            MaxHeight = 320,
            Child = new ScrollViewer { Content = panel }
        };

        void Rebuild()
        {
            panel.Children.Clear();
            void AddNodes(IEnumerable<WF.TreeNode> nodes, int depth)
            {
                foreach (var n in nodes)
                {
                    if (tv.CheckBoxes)
                    {
                        var cb = new CheckBox
                        {
                            Content = n.Text,
                            IsChecked = n.Checked,
                            Margin = new Thickness(depth * 18, 1, 2, 1)
                        };
                        if (!string.IsNullOrEmpty(n.ToolTipText))
                            ToolTip.SetTip(cb, n.ToolTipText);

                        var captured = n;
                        cb.IsCheckedChanged += (_, _) =>
                        {
                            captured.Checked = cb.IsChecked == true;
                            tv.RaiseNodeMouseClick(captured);
                        };
                        panel.Children.Add(cb);
                    }
                    else
                    {
                        var tb = new TextBlock
                        {
                            Text = n.Text,
                            Margin = new Thickness(depth * 18, 2, 2, 2)
                        };
                        panel.Children.Add(tb);
                    }

                    if (n.Nodes.Count > 0)
                        AddNodes(n.Nodes, depth + 1);
                }
            }
            AddNodes(tv.Nodes, 0);
            if (panel.Children.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = "(No settings defined by script)", Opacity = 0.6, Margin = new Thickness(6) });
            }
        }

        Rebuild();
        tv.StructureChanged += (_, _) => Dispatcher.UIThread.Post(Rebuild);
        return border;
    }

    private static Control BuildListBox(WF.ListBox lb)
    {
        var av = new ListBox
        {
            ItemsSource = lb.Items.Select(x => lb.GetItemText(x)).ToList(),
            MinHeight = 80,
            MaxHeight = 200,
            Margin = new Thickness(2, 3)
        };
        if (lb.SelectedIndex >= 0 && lb.SelectedIndex < lb.Items.Count) av.SelectedIndex = lb.SelectedIndex;
        av.SelectionChanged += (_, _) => lb.SelectedIndex = av.SelectedIndex;
        return av;
    }

    private static Control BuildLabel(WF.Label lbl)
    {
        var av = new TextBlock
        {
            Text = lbl.Text,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 3)
        };
        lbl.TextChanged += (_, _) => Dispatcher.UIThread.Post(() => av.Text = lbl.Text);
        return av;
    }

    private static Control BuildLinkLabel(WF.LinkLabel ll)
    {
        var btn = new Button
        {
            Content = ll.Text,
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(90, 175, 255)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2)
        };
        btn.Click += (_, _) => ll.RaiseLinkClicked();
        return btn;
    }

    private static Control BuildGroupBox(WF.GroupBox gb)
    {
        var stack = new StackPanel { Spacing = 4 };
        if (!string.IsNullOrWhiteSpace(gb.Text))
        {
            stack.Children.Add(new TextBlock
            {
                Text = gb.Text,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            });
        }
        stack.Children.Add(BuildContainer(gb));

        return new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(70, 70, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4),
            Child = stack
        };
    }

    private static Control BuildTabControl(WF.TabControl tc)
    {
        var av = new TabControl();
        var items = new List<TabItem>();
        foreach (var page in tc.TabPages)
        {
            items.Add(new TabItem
            {
                Header = page.Text,
                Content = BuildContainer(page)
            });
        }
        av.ItemsSource = items;
        return av;
    }

    private static Control BuildTableLayout(WF.TableLayoutPanel tlp)
    {
        var grid = new Grid { Margin = new Thickness(2) };
        int cols = Math.Max(1, tlp.ColumnCount);
        int rows = Math.Max(1, tlp.RowCount);

        for (int c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        void Populate()
        {
            grid.Children.Clear();
            int autoIdx = 0;
            foreach (var child in tlp.Controls)
            {
                var pos = tlp.GetCellPosition(child);
                int col = pos.Column >= 0 ? pos.Column : autoIdx % cols;
                int row = pos.Row >= 0 ? pos.Row : autoIdx / cols;
                autoIdx++;

                while (grid.ColumnDefinitions.Count <= col) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                while (grid.RowDefinitions.Count <= row) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

                var avChild = ConvertControl(child);
                Grid.SetColumn(avChild, col);
                Grid.SetRow(avChild, row);
                int colSpan = tlp.GetColumnSpan(child);
                int rowSpan = tlp.GetRowSpan(child);
                if (colSpan > 1) Grid.SetColumnSpan(avChild, colSpan);
                if (rowSpan > 1) Grid.SetRowSpan(avChild, rowSpan);
                grid.Children.Add(avChild);
            }
        }

        Populate();
        tlp.ControlsChanged += (_, _) => Dispatcher.UIThread.Post(Populate);
        return grid;
    }

    private static Control BuildFlowLayout(WF.FlowLayoutPanel flp)
    {
        var panel = new StackPanel
        {
            Orientation = flp.FlowDirection is WF.FlowDirection.LeftToRight or WF.FlowDirection.RightToLeft
                ? Orientation.Horizontal
                : Orientation.Vertical,
            Spacing = 6
        };

        void Populate()
        {
            panel.Children.Clear();
            foreach (var child in flp.Controls)
                panel.Children.Add(ConvertControl(child));
        }

        Populate();
        flp.ControlsChanged += (_, _) => Dispatcher.UIThread.Post(Populate);
        return panel;
    }

    private static Control BuildContainer(WF.Control container)
    {
        var outer = new StackPanel { Spacing = 4 };

        void Populate()
        {
            outer.Children.Clear();
            // Group absolute-positioned WinForms children into logical horizontal rows by Top coordinate (~14px tolerance)
            var ordered = container.Controls
                .OrderBy(c => c.Top / 16)
                .ThenBy(c => c.Left)
                .ToList();

            int? currentBand = null;
            StackPanel row = null;

            foreach (var child in ordered)
            {
                int band = child.Top / 16;
                bool isFullWidth = child is WF.GroupBox or WF.TableLayoutPanel or WF.TreeView or WF.TabControl or WF.Panel;

                if (isFullWidth)
                {
                    currentBand = null;
                    row = null;
                    outer.Children.Add(ConvertControl(child));
                    continue;
                }

                if (row == null || currentBand != band)
                {
                    currentBand = band;
                    row = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    outer.Children.Add(row);
                }

                row.Children.Add(ConvertControl(child));
            }
        }

        Populate();
        container.ControlsChanged += (_, _) => Dispatcher.UIThread.Post(Populate);
        return outer;
    }
}
