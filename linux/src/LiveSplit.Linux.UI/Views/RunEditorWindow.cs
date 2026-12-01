using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LiveSplit.Linux.Native.Process;
using LiveSplit.Linux.UI.Bridge;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Model;
using LiveSplit.TimeFormatters;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Windows-aligned Splits Editor matching RunEditorDialog.Designer.cs:
/// Top-left Game Icon box, top-right Game/Category/Offset/Attempts fields,
/// Auto-Splitter bar (Activate/Deactivate, Settings, Website, WASM ASR, Load Local + Linux ptrace hint),
/// left segment action buttons, right Real Time / Game Time TabControl with split table, OK / Cancel footer.
/// </summary>
public sealed class RunEditorWindow : Window
{
    private readonly LiveSplitAppController _controller;
    private readonly IRun _run;
    private readonly TextBox _gameBox;
    private readonly TextBox _categoryBox;
    private readonly TextBox _offsetBox;
    private readonly NumericUpDown _attemptsBox;
    private readonly Image _gameIconImage;
    private readonly TextBlock _noIconLabel;
    private readonly StackPanel _segmentsPanel;
    private readonly TextBlock _autoSplitterStatus;
    private readonly Button _activateAutoBtn;
    private readonly Button _activateWasmBtn;
    private readonly Button _autoSettingsBtn;
    private readonly Button _websiteBtn;
    private readonly RegularTimeFormatter _fmt = new(TimeAccuracy.Hundredths);
    private TimingMethod _editingMethod;
    private int _selectedIndex = -1;

    public RunEditorWindow(LiveSplitAppController controller)
    {
        _controller = controller;
        _run = controller.State.Run;
        _editingMethod = controller.State.CurrentTimingMethod;

        Title = L10n.T("Splits Editor");
        Width = 800;
        Height = 640;
        MinWidth = 660;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Top-left Game Icon box (matching Windows picGameIcon)
        _gameIconImage = new Image { Width = 88, Height = 88, Stretch = Stretch.Uniform };
        _noIconLabel = new TextBlock
        {
            Text = L10n.T("No Icon"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.5,
            FontSize = 11
        };

        var iconGrid = new Grid();
        iconGrid.Children.Add(_noIconLabel);
        iconGrid.Children.Add(_gameIconImage);

        var iconBtn = new Button
        {
            Width = 104,
            Height = 104,
            Padding = new Thickness(4),
            Background = new SolidColorBrush(Color.FromRgb(26, 28, 34)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(72, 76, 92)),
            BorderThickness = new Thickness(1),
            Content = iconGrid,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        ToolTip.SetTip(iconBtn, L10n.T("Set Icon..."));
        RefreshGameIcon();

        iconBtn.Click += async (_, _) =>
        {
            string path = await FilePickers.OpenAsync(this, L10n.T("Set Icon..."), "Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All Files|*.*");
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    _run.GameIcon = System.Drawing.Image.FromFile(path);
                    _run.HasChanged = true;
                    RefreshGameIcon();
                }
                catch { }
            }
        };

        // Top-right metadata fields matching Windows RunEditorDialog rows 1..3
        _gameBox = new TextBox { Text = _run.GameName ?? string.Empty, Watermark = L10n.T("Game Name:") };
        _categoryBox = new TextBox { Text = _run.CategoryName ?? string.Empty, Watermark = L10n.T("Run Category:") };
        _offsetBox = new TextBox { Text = _fmt.Format(_run.Offset), Watermark = "0:00.00" };
        _attemptsBox = new NumericUpDown { Minimum = 0, Maximum = 1000000, Value = _run.AttemptCount, FormatString = "F0" };

        var fieldsGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("135,*,100,130"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto")
        };

        AddFieldSpan(fieldsGrid, 0, L10n.T("Game Name:"), _gameBox, 3);
        AddFieldSpan(fieldsGrid, 1, L10n.T("Run Category:"), _categoryBox, 3);
        AddField(fieldsGrid, 2, 0, L10n.T("Start Timer at:"), _offsetBox);
        AddField(fieldsGrid, 2, 2, L10n.T("Attempts:"), _attemptsBox);

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        DockPanel.SetDock(iconBtn, Dock.Left);
        headerDock.Children.Add(iconBtn);
        headerDock.Children.Add(fieldsGrid);

        // Auto-Splitter Panel (matching Windows lblDescription + btnActivate + btnSettings + btnWebsite + Linux controls)
        _autoSplitterStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        _activateAutoBtn = new Button { Content = L10n.T("Activate"), MinWidth = 105 };
        _autoSettingsBtn = new Button { Content = L10n.T("Settings"), MinWidth = 96 };
        _websiteBtn = new Button { Content = L10n.T("Website"), MinWidth = 84, IsVisible = false };
        _activateWasmBtn = new Button { Content = L10n.T("Activate WASM (ASR)"), MinWidth = 140, IsVisible = false };
        var loadLocalBtn = new Button { Content = L10n.T("Load Local..."), MinWidth = 120 };

        var autoPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(28, 32, 42)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 70, 88)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 8),
            Margin = new Thickness(0, 0, 0, 10)
        };

        var autoStack = new StackPanel { Spacing = 6 };
        var autoTopRow = new DockPanel();
        var autoBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        autoBtns.Children.Add(_activateAutoBtn);
        autoBtns.Children.Add(_autoSettingsBtn);
        autoBtns.Children.Add(_websiteBtn);
        autoBtns.Children.Add(_activateWasmBtn);
        autoBtns.Children.Add(loadLocalBtn);
        DockPanel.SetDock(autoBtns, Dock.Right);
        autoTopRow.Children.Add(autoBtns);
        autoTopRow.Children.Add(_autoSplitterStatus);
        autoStack.Children.Add(autoTopRow);

        if (!LinuxProcessMemory.HasMemoryReadPermission())
        {
            var permBanner = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(78, 52, 22)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(145, 98, 40)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5),
                Child = new SelectableTextBlock
                {
                    Text = $"Linux ptrace_scope={LinuxProcessMemory.GetPtraceScope()}: {L10n.T("to let auto splitters read game memory, run once:")}\n{LinuxProcessMemory.GetPtraceFixCommand()}",
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            autoStack.Children.Add(permBanner);
        }
        autoPanel.Child = autoStack;

        // Left action toolbar (matching Windows RunEditorDialog column 0)
        var segToolbar = new StackPanel { Spacing = 6, Width = 136, Margin = new Thickness(0, 28, 10, 0) };
        var insertAboveBtn = new Button { Content = L10n.T("Insert Above"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var insertBelowBtn = new Button { Content = L10n.T("Insert Below"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var removeBtn = new Button { Content = L10n.T("Remove Segment"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var moveUpBtn = new Button { Content = L10n.T("Move Up"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var moveDownBtn = new Button { Content = L10n.T("Move Down"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var clearTimesBtn = new Button { Content = L10n.T("Clear Times"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 12, 0, 0) };

        segToolbar.Children.Add(insertAboveBtn);
        segToolbar.Children.Add(insertBelowBtn);
        segToolbar.Children.Add(removeBtn);
        segToolbar.Children.Add(moveUpBtn);
        segToolbar.Children.Add(moveDownBtn);
        segToolbar.Children.Add(clearTimesBtn);

        // Right Real Time / Game Time Tabs + Segments Grid (matching Windows tabControl + runGrid)
        _segmentsPanel = new StackPanel { Spacing = 3 };
        var segScroll = new ScrollViewer
        {
            Content = _segmentsPanel,
            Padding = new Thickness(4)
        };
        var segBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(68, 70, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0, 4, 4, 4),
            Child = segScroll
        };

        // Three tabs in one row (the theme's tab headers are large).
        var rtTab = new TabItem { Header = L10n.T("Real Time"), FontSize = 17 };
        var gtTab = new TabItem { Header = L10n.T("Game Time"), FontSize = 17 };
        // Upstream RunEditorDialog's third tab: speedrun.com metadata (MetadataControl) in place of the segments.
        var infoTab = new TabItem { Header = L10n.T("Additional Info"), FontSize = 17 };
        var metadataPanel = new SpeedrunComMetadataPanel(_run, () => this) { IsVisible = false };
        bool metadataLoadedFor = false;
        string metadataGame = null;
        var timingTabs = new TabControl
        {
            ItemsSource = new[] { rtTab, gtTab, infoTab },
            SelectedIndex = _editingMethod == TimingMethod.GameTime ? 1 : 0,
            Padding = new Thickness(0)
        };
        timingTabs.SelectionChanged += (_, _) =>
        {
            bool info = timingTabs.SelectedIndex == 2;
            segBorder.IsVisible = !info;
            metadataPanel.IsVisible = info;
            if (info)
            {
                if (!metadataLoadedFor || metadataGame != _run.GameName)
                {
                    metadataLoadedFor = true;
                    metadataGame = _run.GameName;
                    metadataPanel.Refresh();
                }
                return;
            }
            _editingMethod = timingTabs.SelectedIndex == 1 ? TimingMethod.GameTime : TimingMethod.RealTime;
            RebuildSegmentsUi();
        };

        var rightGridDock = new DockPanel();
        DockPanel.SetDock(timingTabs, Dock.Top);
        rightGridDock.Children.Add(timingTabs);
        var tabBody = new Panel();
        tabBody.Children.Add(segBorder);
        tabBody.Children.Add(metadataPanel);
        rightGridDock.Children.Add(tabBody);

        var centerDock = new DockPanel();
        DockPanel.SetDock(segToolbar, Dock.Left);
        centerDock.Children.Add(segToolbar);
        centerDock.Children.Add(rightGridDock);

        // Footer OK / Cancel
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0)
        };
        var okBtn = new Button { Content = L10n.T("OK"), MinWidth = 84, IsDefault = true };
        var cancelBtn = new Button { Content = L10n.T("Cancel"), MinWidth = 84, IsCancel = true };
        footer.Children.Add(okBtn);
        footer.Children.Add(cancelBtn);

        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(headerDock, Dock.Top);
        DockPanel.SetDock(autoPanel, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(headerDock);
        root.Children.Add(autoPanel);
        root.Children.Add(footer);
        root.Children.Add(centerDock);
        Content = root;

        // Wire events
        _gameBox.TextChanged += (_, _) =>
        {
            _run.GameName = _gameBox.Text ?? string.Empty;
            _run.HasChanged = true;
            _controller.ResolveAutoSplitterForRun(_run, allowAutoActivate: false);
            RefreshAutoSplitterPanel();
        };
        _categoryBox.TextChanged += (_, _) => { _run.CategoryName = _categoryBox.Text ?? string.Empty; _run.HasChanged = true; };
        _attemptsBox.ValueChanged += (_, _) => { _run.AttemptCount = (int)(_attemptsBox.Value ?? 0); _run.HasChanged = true; };
        _offsetBox.LostFocus += (_, _) =>
        {
            try
            {
                TimeSpan? parsed = TimeSpanParser.ParseNullable(_offsetBox.Text);
                if (parsed.HasValue) { _run.Offset = parsed.Value; _run.HasChanged = true; }
            }
            catch { }
        };

        insertAboveBtn.Click += (_, _) =>
        {
            int idx = _selectedIndex >= 0 ? _selectedIndex : 0;
            _run.Insert(idx, new Segment("New Split"));
            _selectedIndex = idx;
            _run.HasChanged = true;
            RebuildSegmentsUi();
        };

        insertBelowBtn.Click += (_, _) =>
        {
            int idx = _selectedIndex >= 0 ? _selectedIndex + 1 : _run.Count;
            _run.Insert(idx, new Segment("New Split"));
            _selectedIndex = idx;
            _run.HasChanged = true;
            RebuildSegmentsUi();
        };

        removeBtn.Click += (_, _) =>
        {
            if (_run.Count <= 1 || _selectedIndex < 0 || _selectedIndex >= _run.Count) return;
            _run.RemoveAt(_selectedIndex);
            _selectedIndex = Math.Min(_selectedIndex, _run.Count - 1);
            _run.HasChanged = true;
            RebuildSegmentsUi();
        };

        moveUpBtn.Click += (_, _) =>
        {
            if (_selectedIndex <= 0 || _selectedIndex >= _run.Count) return;
            var seg = _run[_selectedIndex];
            _run.RemoveAt(_selectedIndex);
            _run.Insert(_selectedIndex - 1, seg);
            _selectedIndex--;
            _run.HasChanged = true;
            RebuildSegmentsUi();
        };

        moveDownBtn.Click += (_, _) =>
        {
            if (_selectedIndex < 0 || _selectedIndex >= _run.Count - 1) return;
            var seg = _run[_selectedIndex];
            _run.RemoveAt(_selectedIndex);
            _run.Insert(_selectedIndex + 1, seg);
            _selectedIndex++;
            _run.HasChanged = true;
            RebuildSegmentsUi();
        };

        clearTimesBtn.Click += (_, _) =>
        {
            foreach (var seg in _run)
            {
                seg.PersonalBestSplitTime = default;
                seg.BestSegmentTime = default;
                seg.SegmentHistory.Clear();
            }
            _run.AttemptHistory.Clear();
            _run.HasChanged = true;
            RebuildSegmentsUi();
        };

        _activateAutoBtn.Click += (_, _) =>
        {
            if (_controller.ActiveLocalAutoSplitter != null)
            {
                _controller.UnloadLocalAutoSplitter();
                RefreshAutoSplitterPanel();
                return;
            }

            if (_run.AutoSplitter != null)
            {
                if (_run.IsAutoSplitterActive()) _controller.DeactivateRunAutoSplitter(_run);
                else _controller.ActivateRunAutoSplitter(_run, preferWasm: false);
                RefreshAutoSplitterPanel();
            }
        };

        _activateWasmBtn.Click += (_, _) =>
        {
            if (_run.AutoSplitter != null)
            {
                _controller.ActivateRunAutoSplitter(_run, preferWasm: true);
                RefreshAutoSplitterPanel();
            }
        };

        _autoSettingsBtn.Click += async (_, _) =>
        {
            var comp = _run.IsAutoSplitterActive()
                ? _run.AutoSplitter.Component
                : _controller.ActiveLocalAutoSplitter;
            if (comp != null)
            {
                var dlg = new ComponentSettingsWindow(comp, _controller.State.Layout.Mode);
                await dlg.ShowDialog(this);
            }
        };

        _websiteBtn.Click += (_, _) =>
        {
            string url = _run.AutoSplitter?.Website;
            if (!string.IsNullOrWhiteSpace(url))
            {
                try { Process.Start(new ProcessStartInfo("xdg-open", url) { UseShellExecute = false }); } catch { }
            }
        };

        loadLocalBtn.Click += async (_, _) =>
        {
            string path = await FilePickers.OpenAsync(this, L10n.T("Load Local Auto-Splitter (.asl / .wasm / .dll)..."), "Auto-Splitters (*.asl;*.wasm;*.dll)|*.asl;*.wasm;*.dll|All Files (*.*)|*.*");
            if (!string.IsNullOrEmpty(path))
            {
                _controller.LoadLocalAutoSplitter(path);
                RefreshAutoSplitterPanel();
            }
        };

        okBtn.Click += (_, _) =>
        {
            _run.FixSplits();
            _controller.State.CallRunManuallyModified();
            Close(true);
        };
        cancelBtn.Click += (_, _) => Close(false);

        void OnRegistryLoaded() => Dispatcher.UIThread.Post(() =>
        {
            _controller.ResolveAutoSplitterForRun(_run, allowAutoActivate: true);
            RefreshAutoSplitterPanel();
        });

        void OnAutoSplitterChanged() => Dispatcher.UIThread.Post(RefreshAutoSplitterPanel);

        AutoSplitterFactory.Instance.RegistryLoaded += OnRegistryLoaded;
        _controller.AutoSplitterChanged += OnAutoSplitterChanged;
        Closed += (_, _) =>
        {
            AutoSplitterFactory.Instance.RegistryLoaded -= OnRegistryLoaded;
            _controller.AutoSplitterChanged -= OnAutoSplitterChanged;
        };

        if (AutoSplitterFactory.Instance.IsInitialized)
        {
            _controller.ResolveAutoSplitterForRun(_run, allowAutoActivate: true);
        }
        else if (!AutoSplitterFactory.Instance.IsLoading)
        {
            _ = Task.Run(() => AutoSplitterFactory.Instance.Init());
        }

        RebuildSegmentsUi();
        RefreshAutoSplitterPanel();
    }

    private void RefreshGameIcon()
    {
        if (_run.GameIcon != null)
        {
            try
            {
                using var ms = new MemoryStream();
                _run.GameIcon.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                ms.Position = 0;
                _gameIconImage.Source = new Bitmap(ms);
                _noIconLabel.IsVisible = false;
                return;
            }
            catch { }
        }
        _gameIconImage.Source = null;
        _noIconLabel.IsVisible = true;
    }

    private void RebuildSegmentsUi()
    {
        _segmentsPanel.Children.Clear();

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("32,*,125,125"), Margin = new Thickness(4, 3) };
        header.Children.Add(new TextBlock { Text = "#", FontWeight = FontWeight.Bold });
        var hName = new TextBlock { Text = L10n.T("Segment Name"), FontWeight = FontWeight.Bold }; Grid.SetColumn(hName, 1); header.Children.Add(hName);
        var hPb = new TextBlock { Text = L10n.T("Split Time"), FontWeight = FontWeight.Bold }; Grid.SetColumn(hPb, 2); header.Children.Add(hPb);
        var hBest = new TextBlock { Text = L10n.T("Best Segment"), FontWeight = FontWeight.Bold }; Grid.SetColumn(hBest, 3); header.Children.Add(hBest);
        _segmentsPanel.Children.Add(header);

        var method = _editingMethod;

        for (int i = 0; i < _run.Count; i++)
        {
            int idx = i;
            var seg = _run[idx];

            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("32,*,125,125"),
                Margin = new Thickness(2, 1),
                Background = idx == _selectedIndex ? new SolidColorBrush(Color.FromArgb(60, 60, 140, 255)) : Brushes.Transparent
            };

            var numLbl = new TextBlock { Text = (idx + 1).ToString(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
            var nameBox = new TextBox { Text = seg.Name ?? string.Empty, Margin = new Thickness(2, 0) };
            var pbBox = new TextBox { Text = seg.PersonalBestSplitTime[method].HasValue ? _fmt.Format(seg.PersonalBestSplitTime[method]) : string.Empty, Margin = new Thickness(2, 0) };
            var bestBox = new TextBox { Text = seg.BestSegmentTime[method].HasValue ? _fmt.Format(seg.BestSegmentTime[method]) : string.Empty, Margin = new Thickness(2, 0) };

            nameBox.GotFocus += (_, _) => _selectedIndex = idx;
            pbBox.GotFocus += (_, _) => _selectedIndex = idx;
            bestBox.GotFocus += (_, _) => _selectedIndex = idx;

            nameBox.TextChanged += (_, _) => { seg.Name = nameBox.Text ?? string.Empty; _run.HasChanged = true; };
            pbBox.LostFocus += (_, _) =>
            {
                try
                {
                    Time t = seg.PersonalBestSplitTime;
                    t[method] = string.IsNullOrWhiteSpace(pbBox.Text) ? null : TimeSpanParser.ParseNullable(pbBox.Text);
                    seg.PersonalBestSplitTime = t;
                    _run.HasChanged = true;
                }
                catch { }
            };
            bestBox.LostFocus += (_, _) =>
            {
                try
                {
                    Time t = seg.BestSegmentTime;
                    t[method] = string.IsNullOrWhiteSpace(bestBox.Text) ? null : TimeSpanParser.ParseNullable(bestBox.Text);
                    seg.BestSegmentTime = t;
                    _run.HasChanged = true;
                }
                catch { }
            };

            Grid.SetColumn(numLbl, 0);
            Grid.SetColumn(nameBox, 1);
            Grid.SetColumn(pbBox, 2);
            Grid.SetColumn(bestBox, 3);
            row.Children.Add(numLbl);
            row.Children.Add(nameBox);
            row.Children.Add(pbBox);
            row.Children.Add(bestBox);
            _segmentsPanel.Children.Add(row);
        }
    }

    private void RefreshAutoSplitterPanel()
    {
        if (_controller.ActiveLocalAutoSplitter != null)
        {
            _autoSplitterStatus.Text = $"{L10n.T("Auto-Splitter")}: {Path.GetFileName(_controller.ActiveLocalAutoSplitterPath)} ({_controller.ActiveLocalAutoSplitter.ComponentName}) — {L10n.T("Active")}";
            _activateAutoBtn.Content = L10n.T("Deactivate");
            _activateAutoBtn.IsEnabled = true;
            _activateWasmBtn.IsVisible = false;
            _websiteBtn.IsVisible = false;
            _autoSettingsBtn.IsEnabled = true;
            return;
        }

        if (_run.AutoSplitter != null)
        {
            bool active = _run.IsAutoSplitterActive();
            string runtimeTag = _run.AutoSplitter.ActiveRuntimeLabel
                ?? (_run.AutoSplitter.HasNativeLinuxOverride
                    ? (_run.AutoSplitter.NativeLinuxOverrideDll == AutoSplitter.NativeBunnySplitComponentDll
                        ? "GoldSrc / BunnySplit Linux"
                        : "SourceSplit Linux")
                    : _run.AutoSplitter.Type.ToString());

            _autoSplitterStatus.Text = $"{_run.AutoSplitter.Description}\n[{runtimeTag}] — {(active ? L10n.T("Active") : L10n.T("Available"))}";
            _activateAutoBtn.Content = active ? L10n.T("Deactivate") : L10n.T("Activate");
            _activateAutoBtn.IsEnabled = true;
            _autoSettingsBtn.IsEnabled = active;
            _websiteBtn.IsVisible = !string.IsNullOrWhiteSpace(_run.AutoSplitter.Website);

            bool hasWasmAlt = !string.IsNullOrWhiteSpace(_run.AutoSplitter.AutoSplittingRuntime?.URL)
                && (!active || !_run.AutoSplitter.IsUsingAutoSplittingRuntime);
            _activateWasmBtn.IsVisible = hasWasmAlt;
            return;
        }

        if (!AutoSplitterFactory.Instance.IsInitialized && AutoSplitterFactory.Instance.IsLoading)
        {
            _autoSplitterStatus.Text = L10n.T("Loading LiveSplit Auto-Splitters registry...");
        }
        else if (!AutoSplitterFactory.Instance.IsInitialized && !string.IsNullOrEmpty(AutoSplitterFactory.Instance.LastError))
        {
            _autoSplitterStatus.Text = $"{L10n.T("There is no Auto Splitter available for this game.")} ({AutoSplitterFactory.Instance.LastError})";
        }
        else
        {
            _autoSplitterStatus.Text = L10n.T("There is no Auto Splitter available for this game.");
        }

        _activateAutoBtn.Content = L10n.T("Activate");
        _activateAutoBtn.IsEnabled = false;
        _activateWasmBtn.IsVisible = false;
        _websiteBtn.IsVisible = false;
        _autoSettingsBtn.IsEnabled = false;
    }

    private static void AddField(Grid g, int row, int col, string label, Control ctrl)
    {
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 3) };
        ctrl.Margin = new Thickness(4, 3);
        Grid.SetRow(tb, row); Grid.SetColumn(tb, col);
        Grid.SetRow(ctrl, row); Grid.SetColumn(ctrl, col + 1);
        g.Children.Add(tb);
        g.Children.Add(ctrl);
    }

    private static void AddFieldSpan(Grid g, int row, string label, Control ctrl, int span)
    {
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 3) };
        ctrl.Margin = new Thickness(4, 3);
        Grid.SetRow(tb, row); Grid.SetColumn(tb, 0);
        Grid.SetRow(ctrl, row); Grid.SetColumn(ctrl, 1); Grid.SetColumnSpan(ctrl, span);
        g.Children.Add(tb);
        g.Children.Add(ctrl);
    }
}
