using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using LiveSplit.Linux.UI.Core;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Windows-aligned Layout Editor matching LayoutEditorDialog.Designer.cs:
/// Left narrow + / - / ▲ / ▼ toolbar, center component list (double-click jumps to that component's tab in Layout Settings),
/// bottom bar with Layout Settings, Set Size, Horizontal/Vertical radios, OK / Cancel.
/// </summary>
public sealed class LayoutEditorWindow : Window
{
    private readonly LiveSplitAppController _controller;
    private readonly ListBox _listBox;

    public LayoutEditorWindow(LiveSplitAppController controller)
    {
        _controller = controller;
        Title = L10n.T("Layout Editor");
        Width = 580;
        Height = 400;
        MinWidth = 500;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _listBox = new ListBox { MinHeight = 220 };
        _listBox.DoubleTapped += async (_, _) => await OpenSelectedComponentSettingsAsync();

        // Left compact icon toolbar (matching Windows LayoutEditorDialog)
        var addBtn = new Button { Content = "+", FontSize = 18, FontWeight = Avalonia.Media.FontWeight.Bold, Width = 38, Height = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        var removeBtn = new Button { Content = "−", FontSize = 18, FontWeight = Avalonia.Media.FontWeight.Bold, Width = 38, Height = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        var upBtn = new Button { Content = "▲", FontSize = 13, Width = 38, Height = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        var downBtn = new Button { Content = "▼", FontSize = 13, Width = 38, Height = 36, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(addBtn, L10n.T("Add"));
        ToolTip.SetTip(removeBtn, L10n.T("Remove"));
        ToolTip.SetTip(upBtn, L10n.T("Move Up"));
        ToolTip.SetTip(downBtn, L10n.T("Move Down"));

        var leftToolbar = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 10, 0) };
        leftToolbar.Children.Add(addBtn);
        leftToolbar.Children.Add(removeBtn);
        leftToolbar.Children.Add(upBtn);
        leftToolbar.Children.Add(downBtn);

        // Bottom control bar matching Windows LayoutEditorDialog row 6
        var layoutSettingsBtn = new Button { Content = L10n.T("Layout Settings"), MinWidth = 110 };
        var setSizeBtn = new Button { Content = L10n.T("Set Size"), MinWidth = 84 };
        var rdoHorizontal = new RadioButton
        {
            Content = L10n.T("Horizontal"),
            GroupName = "LayoutModeGroup",
            IsChecked = _controller.State.Layout.Mode == LayoutMode.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var rdoVertical = new RadioButton
        {
            Content = L10n.T("Vertical"),
            GroupName = "LayoutModeGroup",
            IsChecked = _controller.State.Layout.Mode == LayoutMode.Vertical,
            VerticalAlignment = VerticalAlignment.Center
        };

        var okBtn = new Button { Content = L10n.T("OK"), MinWidth = 78, IsDefault = true };
        var cancelBtn = new Button { Content = L10n.T("Cancel"), MinWidth = 78, IsCancel = true };

        var bottomLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        bottomLeft.Children.Add(layoutSettingsBtn);
        bottomLeft.Children.Add(setSizeBtn);

        // The orientation on a row of its own: beside the buttons it ran into OK at the default width (and more
        // so with longer translations).
        var orientationRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(48, 8, 0, 0) };
        orientationRow.Children.Add(rdoHorizontal);
        orientationRow.Children.Add(rdoVertical);

        var bottomRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        bottomRight.Children.Add(okBtn);
        bottomRight.Children.Add(cancelBtn);

        var bottomBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(bottomRight, Dock.Right);
        bottomBar.Children.Add(bottomRight);
        bottomBar.Children.Add(bottomLeft);

        var hintText = new TextBlock
        {
            Text = L10n.T("Double-click a component to open its settings."),
            FontSize = 11.5,
            Opacity = 0.65,
            Margin = new Thickness(48, 4, 0, 0)
        };

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        DockPanel.SetDock(orientationRow, Dock.Bottom);
        DockPanel.SetDock(hintText, Dock.Bottom);
        DockPanel.SetDock(leftToolbar, Dock.Left);
        root.Children.Add(bottomBar);
        root.Children.Add(orientationRow);
        root.Children.Add(hintText);
        root.Children.Add(leftToolbar);
        root.Children.Add(new Border
        {
            BorderBrush = Avalonia.Media.Brushes.DimGray,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Child = _listBox
        });
        Content = root;

        addBtn.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            var factories = ComponentManager.ComponentFactories ?? new Dictionary<string, IComponentFactory>();

            foreach (var group in factories.GroupBy(kv => kv.Value.Category).OrderBy(g => g.Key.ToString()))
            {
                var catItem = new MenuItem { Header = L10n.T(group.Key.ToString()) };
                foreach (var kv in group.OrderBy(x => x.Value.ComponentName))
                {
                    string dllName = kv.Key;
                    var item = new MenuItem { Header = L10n.T(kv.Value.ComponentName) };
                    item.Click += (_, _) =>
                    {
                        var lc = ComponentManager.LoadLayoutComponent(dllName, _controller.State);
                        if (lc != null)
                        {
                            _controller.State.Layout.LayoutComponents.Add(lc);
                            _controller.State.Layout.HasChanged = true;
                            _controller.RefreshRendererComponents();
                            RefreshList(_controller.State.Layout.LayoutComponents.Count - 1);
                        }
                    };
                    catItem.Items.Add(item);
                }
                menu.Items.Add(catItem);
            }

            var sepItem = new MenuItem { Header = L10n.T("Line Separator") };
            sepItem.Click += (_, _) =>
            {
                var lc = ComponentManager.LoadLayoutComponent("", _controller.State);
                _controller.State.Layout.LayoutComponents.Add(lc);
                _controller.State.Layout.HasChanged = true;
                _controller.RefreshRendererComponents();
                RefreshList(_controller.State.Layout.LayoutComponents.Count - 1);
            };
            menu.Items.Add(new Separator());
            menu.Items.Add(sepItem);
            menu.Open(addBtn);
        };

        removeBtn.Click += (_, _) =>
        {
            int idx = _listBox.SelectedIndex;
            var list = _controller.State.Layout.LayoutComponents;
            if (idx < 0 || idx >= list.Count) return;
            try { list[idx].Component?.Dispose(); } catch { }
            list.RemoveAt(idx);
            _controller.State.Layout.HasChanged = true;
            _controller.RefreshRendererComponents();
            RefreshList(Math.Min(idx, list.Count - 1));
        };

        upBtn.Click += (_, _) =>
        {
            int idx = _listBox.SelectedIndex;
            var list = _controller.State.Layout.LayoutComponents;
            if (idx <= 0 || idx >= list.Count) return;
            var item = list[idx];
            list.RemoveAt(idx);
            list.Insert(idx - 1, item);
            _controller.State.Layout.HasChanged = true;
            _controller.RefreshRendererComponents();
            RefreshList(idx - 1);
        };

        downBtn.Click += (_, _) =>
        {
            int idx = _listBox.SelectedIndex;
            var list = _controller.State.Layout.LayoutComponents;
            if (idx < 0 || idx >= list.Count - 1) return;
            var item = list[idx];
            list.RemoveAt(idx);
            list.Insert(idx + 1, item);
            _controller.State.Layout.HasChanged = true;
            _controller.RefreshRendererComponents();
            RefreshList(idx + 1);
        };

        layoutSettingsBtn.Click += async (_, _) =>
        {
            var dlg = new LayoutSettingsWindow(_controller, 0);
            await dlg.ShowDialog(this);
            _controller.RefreshRendererComponents();
        };

        setSizeBtn.Click += async (_, _) =>
        {
            var layout = _controller.State.Layout;
            int w = layout.Mode == LayoutMode.Vertical ? layout.VerticalWidth : layout.HorizontalWidth;
            int h = layout.Mode == LayoutMode.Vertical ? layout.VerticalHeight : layout.HorizontalHeight;
            var dlg = new SetSizeWindow(w > 0 ? w : 290, h > 0 ? h : 520);
            var res = await dlg.ShowDialog<(int W, int H)?>(this);
            if (res.HasValue)
            {
                if (layout.Mode == LayoutMode.Vertical)
                {
                    layout.VerticalWidth = res.Value.W;
                    layout.VerticalHeight = res.Value.H;
                }
                else
                {
                    layout.HorizontalWidth = res.Value.W;
                    layout.HorizontalHeight = res.Value.H;
                }
                layout.HasChanged = true;
                _controller.SetLayout(layout);
            }
        };

        rdoHorizontal.IsCheckedChanged += (_, _) =>
        {
            if (rdoHorizontal.IsChecked == true)
            {
                _controller.State.Layout.Mode = LayoutMode.Horizontal;
                _controller.State.Layout.HasChanged = true;
                _controller.RefreshRendererComponents();
            }
        };

        rdoVertical.IsCheckedChanged += (_, _) =>
        {
            if (rdoVertical.IsChecked == true)
            {
                _controller.State.Layout.Mode = LayoutMode.Vertical;
                _controller.State.Layout.HasChanged = true;
                _controller.RefreshRendererComponents();
            }
        };

        okBtn.Click += (_, _) => Close(true);
        cancelBtn.Click += (_, _) => Close(false);

        RefreshList(0);
    }

    private async System.Threading.Tasks.Task OpenSelectedComponentSettingsAsync()
    {
        int idx = _listBox.SelectedIndex;
        var list = _controller.State.Layout.LayoutComponents;
        if (idx < 0 || idx >= list.Count || list[idx].Component == null) return;

        // Calculate corresponding tab index inside LayoutSettingsWindow (Tab 0 = Layout, Tabs 1..N = configurable components)
        int tabIdx = 0;
        for (int i = 0; i <= idx; i++)
        {
            if (list[i].Component?.GetSettingsControl(_controller.State.Layout.Mode) != null)
            {
                tabIdx++;
            }
        }

        var dlg = new LayoutSettingsWindow(_controller, tabIdx);
        await dlg.ShowDialog(this);
        _controller.RefreshRendererComponents();
    }

    private void RefreshList(int selectIdx)
    {
        var comps = _controller.State.Layout.LayoutComponents;
        _listBox.ItemsSource = comps.Select(c => L10n.T(c.Component?.ComponentName ?? c.Path ?? "Separator")).ToList();
        if (selectIdx >= 0 && selectIdx < comps.Count) _listBox.SelectedIndex = selectIdx;
    }
}
