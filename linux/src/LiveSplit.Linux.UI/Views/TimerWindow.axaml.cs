using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LiveSplit.Linux.UI.Bridge;
using LiveSplit.Linux.UI.Controls;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Localization;
using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.Server;
using LiveSplit.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Views;

public partial class TimerWindow : Window
{
    private readonly LiveSplitAppController _controller;
    private readonly DispatcherTimer _renderTimer;
    private const int ResizeEdgePx = 10;
    private bool _closeConfirmed;

    public TimerWindow() : this(null, null, null) { }

    public TimerWindow(string splitsPath, string layoutPath, string autoSplitterPath)
    {
        InitializeComponent();

        AvaloniaKeyMapper.InstallUiBridge(() => this);

        _controller = new LiveSplitAppController();
        _controller.Initialize(splitsPath, layoutPath, autoSplitterPath);
        _controller.StateVisualChanged += () => Dispatcher.UIThread.Post(RenderCanvas.InvalidateVisual);
        _controller.LayoutMetricsChanged += () => Dispatcher.UIThread.Post(() => ApplyLayoutWindowProperties(applySize: false));
        _controller.LayoutReplaced += () => Dispatcher.UIThread.Post(() => ApplyLayoutWindowProperties(applySize: true));
        _controller.SettingsChanged += () => Dispatcher.UIThread.Post(UpdateRenderTimerInterval);

        RenderCanvas.Controller = _controller;
        ApplyLayoutWindowProperties(applySize: true);
        float initW = (float)Math.Max(Width, 1);
        float initH = (float)Math.Max(Height, 1);
        _controller.TickUpdate(initW, initH);
        _controller.PublishOverlayFrame(initW, initH, (float)RenderScaling);

        // Update auto-splitters & layout logic directly on the timer tick (independent of Wayland paint occlusion),
        // then request a SkiaSharp frame repaint.
        _renderTimer = new DispatcherTimer(ComputeRefreshInterval(), DispatcherPriority.Normal, (_, _) =>
        {
            float w = (float)(RenderCanvas.Bounds.Width > 1 ? RenderCanvas.Bounds.Width : Math.Max(Width, 1));
            float h = (float)(RenderCanvas.Bounds.Height > 1 ? RenderCanvas.Bounds.Height : Math.Max(Height, 1));
            _controller.TickUpdate(w, h);
            _controller.PublishOverlayFrame(w, h, (float)RenderScaling);
            RenderCanvas.InvalidateVisual();
        });
        _renderTimer.Start();

        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerWheelChanged += OnPointerWheelChanged;
        SizeChanged += OnWindowSizeChanged;
        KeyDown += OnWindowKeyDown;
        Activated += (_, _) => _controller.HostForm.Focus();
        Closing += (_, e) =>
        {
            if (!_closeConfirmed && (_controller.State?.Run?.HasChanged == true || _controller.State?.Layout?.HasChanged == true))
            {
                // Like upstream TimerForm_FormClosing: offer to save updated splits/layout before quitting.
                // The prompts run after the Closing event returns, then the window is closed again.
                e.Cancel = true;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_controller.ConfirmSaveSplitsIfChanged() && _controller.ConfirmSaveLayoutIfChanged())
                    {
                        _closeConfirmed = true;
                        Close();
                    }
                });
                return;
            }

            _renderTimer.Stop();
            SaveWindowSizeToLayout();
            _controller.Dispose();
        };

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private TimeSpan ComputeRefreshInterval()
    {
        int hz = Math.Clamp(_controller.State?.Settings?.RefreshRate ?? 60, 20, 300);
        return TimeSpan.FromMilliseconds(1000.0 / hz);
    }

    private void UpdateRenderTimerInterval()
    {
        if (_renderTimer != null)
        {
            _renderTimer.Interval = ComputeRefreshInterval();
        }
    }

    private void ApplyLayoutWindowProperties(bool applySize)
    {
        if (_controller.State?.Layout == null) return;
        var layout = _controller.State.Layout;
        Topmost = layout.Settings.AlwaysOnTop;
        Opacity = Math.Clamp(layout.Settings.Opacity, 0.15, 1.0);
        CanResize = layout.Settings.AllowResizing;

        if (applySize)
        {
            if (layout.Mode == LayoutMode.Vertical)
            {
                if (layout.VerticalWidth > 0) Width = Math.Clamp(layout.VerticalWidth, 160, 2400);
                if (layout.VerticalHeight > 0) Height = Math.Clamp(layout.VerticalHeight, 80, 2400);
            }
            else
            {
                if (layout.HorizontalWidth > 0) Width = Math.Clamp(layout.HorizontalWidth, 250, 3200);
                if (layout.HorizontalHeight > 0) Height = Math.Clamp(layout.HorizontalHeight, 40, 1000);
            }
        }

        string game = _controller.State.Run?.GameName;
        Title = string.IsNullOrWhiteSpace(game) ? "LiveSplit" : $"LiveSplit - {game}";
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        SaveWindowSizeToLayout();
        RenderCanvas.InvalidateVisual();
    }

    private void SaveWindowSizeToLayout()
    {
        if (_controller.State?.Layout == null || double.IsNaN(Width) || double.IsNaN(Height)) return;
        if (_controller.State.Layout.Mode == LayoutMode.Vertical)
        {
            _controller.State.Layout.VerticalWidth = (int)Math.Round(Width);
            _controller.State.Layout.VerticalHeight = (int)Math.Round(Height);
        }
        else
        {
            _controller.State.Layout.HorizontalWidth = (int)Math.Round(Width);
            _controller.State.Layout.HorizontalHeight = (int)Math.Round(Height);
        }
    }

    private void OnPointerMoved(object sender, PointerEventArgs e)
    {
        if (!CanResize)
        {
            Cursor = Cursor.Default;
            return;
        }

        var edge = HitTestResizeEdge(e.GetPosition(this));
        Cursor = edge switch
        {
            WindowEdge.NorthWest or WindowEdge.SouthEast => new Cursor(StandardCursorType.TopLeftCorner),
            WindowEdge.NorthEast or WindowEdge.SouthWest => new Cursor(StandardCursorType.TopRightCorner),
            WindowEdge.West or WindowEdge.East => new Cursor(StandardCursorType.SizeWestEast),
            WindowEdge.North or WindowEdge.South => new Cursor(StandardCursorType.SizeNorthSouth),
            _ => Cursor.Default
        };
    }

    private void OnPointerPressed(object sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            BuildContextMenu().Open(this);
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed)
        {
            var pt = e.GetPosition(this);
            var edge = CanResize ? HitTestResizeEdge(pt) : null;
            if (edge.HasValue)
            {
                BeginResizeDrag(edge.Value, e);
            }
            else if (_controller.State?.LayoutSettings?.AllowMoving != false)
            {
                BeginMoveDrag(e);
            }
            e.Handled = true;
        }
    }

    private WindowEdge? HitTestResizeEdge(Point p)
    {
        bool left = p.X <= ResizeEdgePx;
        bool right = p.X >= Bounds.Width - ResizeEdgePx;
        bool top = p.Y <= ResizeEdgePx;
        bool bottom = p.Y >= Bounds.Height - ResizeEdgePx;

        if (top && left) return WindowEdge.NorthWest;
        if (top && right) return WindowEdge.NorthEast;
        if (bottom && left) return WindowEdge.SouthWest;
        if (bottom && right) return WindowEdge.SouthEast;
        if (left) return WindowEdge.West;
        if (right) return WindowEdge.East;
        if (top) return WindowEdge.North;
        if (bottom) return WindowEdge.South;
        return null;
    }

    private void OnPointerWheelChanged(object sender, PointerWheelEventArgs e)
    {
        if (e.Delta.Y > 0) _controller.TimerModel.ScrollUp();
        else if (e.Delta.Y < 0) _controller.TimerModel.ScrollDown();
        RenderCanvas.InvalidateVisual();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        var wfKey = AvaloniaKeyMapper.ToWinFormsKeys(e.Key, e.KeyModifiers);
        if (wfKey != WF.Keys.None)
        {
            LiveSplit.Linux.Native.Input.LinuxInputManager.Instance.InjectWindowKeyPress(wfKey);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files == null) return;
        foreach (var item in files)
        {
            string path = item.TryGetLocalPath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".lss") _controller.OpenRunFromFile(path);
            else if (ext == ".lsl") _controller.OpenLayoutFromFile(path);
            else if (ext is ".asl" or ".wasm" or ".dll") _controller.LoadLocalAutoSplitter(path);
        }
    }

    /// <summary>
    /// Windows LiveSplit TimerForm right-click menu order, fully localized via UiTextCatalog.
    /// </summary>
    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        var state = _controller.State;
        var timer = _controller.TimerModel;

        // 1. Splits (matches Windows TimerForm top items!)
        menu.Items.Add(MakeItem(L10n.T("Edit Splits..."), async () =>
        {
            var dlg = new RunEditorWindow(_controller);
            await dlg.ShowDialog(this);
            _controller.RefreshRendererComponents();
            ApplyLayoutWindowProperties(applySize: false);
        }));
        menu.Items.Add(MakeItem(L10n.T("Edit Layout..."), async () =>
        {
            var dlg = new LayoutEditorWindow(_controller);
            await dlg.ShowDialog(this);
            _controller.RefreshRendererComponents();
            ApplyLayoutWindowProperties(applySize: false);
        }));
        menu.Items.Add(new Separator());

        // Open Splits (+ Recent Splits)
        var openSplitsMenu = new MenuItem { Header = L10n.T("Open Splits") };
        openSplitsMenu.Items.Add(MakeItem(L10n.T("From File..."), async () =>
        {
            string path = await FilePickers.OpenAsync(this, L10n.T("Open Splits"), "LiveSplit Splits (*.lss)|*.lss|All Files (*.*)|*.*");
            if (!string.IsNullOrEmpty(path)) _controller.OpenRunFromFile(path);
        }));
        openSplitsMenu.Items.Add(MakeItem(L10n.T("From URL..."), async () =>
        {
            string url = await new TextInputWindow(L10n.T("Open Splits from URL"), L10n.T("URL:"), "").ShowDialog<string>(this);
            if (!string.IsNullOrWhiteSpace(url)) await _controller.OpenRunFromUrlAsync(url);
        }));
        var recentSplits = state.Settings.RecentSplits.Reverse().Where(x => !string.IsNullOrWhiteSpace(x.Path)).Take(8).ToList();
        if (recentSplits.Count > 0)
        {
            openSplitsMenu.Items.Add(new Separator());
            foreach (var recent in recentSplits)
            {
                string rPath = recent.Path;
                string label = !string.IsNullOrWhiteSpace(recent.GameName)
                    ? $"{recent.GameName} - {recent.CategoryName}"
                    : Path.GetFileName(rPath);
                openSplitsMenu.Items.Add(MakeItem(label, () => _controller.OpenRunFromFile(rPath)));
            }
        }
        openSplitsMenu.Items.Add(new Separator());
        openSplitsMenu.Items.Add(MakeItem(L10n.T("Edit History"), async () =>
        {
            var kept = await new EditHistoryWindow(state.Settings.RecentSplits.Select(x => x.Path)).ShowDialog<List<string>>(this);
            if (kept != null) _controller.SetRecentSplitsHistory(kept);
        }));
        menu.Items.Add(openSplitsMenu);

        menu.Items.Add(MakeItem(L10n.T("Save Splits"), () => _controller.SaveSplits(false)));
        menu.Items.Add(MakeItem(L10n.T("Save Splits As..."), () => _controller.SaveSplitsAs()));
        menu.Items.Add(MakeItem(L10n.T("Close Splits"), () =>
        {
            _controller.CloseSplits();
            ApplyLayoutWindowProperties(applySize: true);
        }));
        foreach (var raceProvider in _controller.RaceProviders)
            menu.Items.Add(BuildRaceMenu(raceProvider));
        menu.Items.Add(MakeItem(L10n.T("Share..."), async () =>
        {
            ShareRunWindow dlg = null;
            dlg = new ShareRunWindow((LiveSplitState)state.Clone(), state.Settings, _controller.CaptureScreenshot,
                _ => new SpeedrunComSharePlatform(() => (Window)dlg ?? this));
            await dlg.ShowDialog(this);
        }));
        menu.Items.Add(new Separator());

        // Open Layout (+ Recent Layouts)
        var openLayoutMenu = new MenuItem { Header = L10n.T("Open Layout") };
        openLayoutMenu.Items.Add(MakeItem(L10n.T("From File..."), async () =>
        {
            string path = await FilePickers.OpenAsync(this, L10n.T("Open Layout"), "LiveSplit Layout (*.lsl)|*.lsl|All Files (*.*)|*.*");
            if (!string.IsNullOrEmpty(path)) _controller.OpenLayoutFromFile(path);
        }));
        openLayoutMenu.Items.Add(MakeItem(L10n.T("From URL..."), async () =>
        {
            string url = await new TextInputWindow(L10n.T("Open Layout from URL"), L10n.T("URL:"), "").ShowDialog<string>(this);
            if (!string.IsNullOrWhiteSpace(url) && await _controller.OpenLayoutFromUrlAsync(url))
                ApplyLayoutWindowProperties(applySize: true);
        }));
        openLayoutMenu.Items.Add(MakeItem(L10n.T("Reset to Default Layout"), () =>
        {
            _controller.SetLayout(_controller.CreateDefaultLayout(state));
            ApplyLayoutWindowProperties(applySize: true);
        }));
        var recentLayouts = state.Settings.RecentLayouts.Reverse().Where(x => !string.IsNullOrWhiteSpace(x)).Take(8).ToList();
        if (recentLayouts.Count > 0)
        {
            openLayoutMenu.Items.Add(new Separator());
            foreach (string rPath in recentLayouts)
            {
                string captured = rPath;
                openLayoutMenu.Items.Add(MakeItem(Path.GetFileName(captured), () => _controller.OpenLayoutFromFile(captured)));
            }
        }
        openLayoutMenu.Items.Add(new Separator());
        openLayoutMenu.Items.Add(MakeItem(L10n.T("Edit History"), async () =>
        {
            var kept = await new EditHistoryWindow(state.Settings.RecentLayouts).ShowDialog<List<string>>(this);
            if (kept != null) _controller.SetRecentLayoutsHistory(kept);
        }));
        menu.Items.Add(openLayoutMenu);

        menu.Items.Add(MakeItem(L10n.T("Save Layout"), () => _controller.SaveLayout(false)));
        menu.Items.Add(MakeItem(L10n.T("Save Layout As..."), () =>
        {
            // Keep the current path if the dialog is cancelled or saving fails.
            string previous = state.Layout.FilePath;
            state.Layout.FilePath = null;
            if (!_controller.SaveLayout(false)) state.Layout.FilePath = previous;
        }));
        menu.Items.Add(new Separator());

        // 2. Compare Against (matches Windows TimerForm!)
        var compareMenu = new MenuItem { Header = L10n.T("Compare Against") };
        foreach (string comp in state.Run.Comparisons)
        {
            string captured = comp;
            compareMenu.Items.Add(MakeItem(
                (state.CurrentComparison == captured ? "● " : "   ") + L10n.T(captured),
                () => { state.CurrentComparison = captured; RenderCanvas.InvalidateVisual(); }));
        }
        compareMenu.Items.Add(new Separator());
        compareMenu.Items.Add(MakeItem(
            (state.CurrentTimingMethod == TimingMethod.RealTime ? "● " : "   ") + L10n.T("Real Time"),
            () => { state.CurrentTimingMethod = TimingMethod.RealTime; RenderCanvas.InvalidateVisual(); }));
        compareMenu.Items.Add(MakeItem(
            (state.CurrentTimingMethod == TimingMethod.GameTime ? "● " : "   ") + L10n.T("Game Time"),
            () => { state.CurrentTimingMethod = TimingMethod.GameTime; RenderCanvas.InvalidateVisual(); }));
        menu.Items.Add(compareMenu);

        // 3. Control (matches Windows TimerForm Control submenu: Timer + Control Server)
        var controlMenu = new MenuItem { Header = L10n.T("Control") };
        controlMenu.Items.Add(MakeItem(state.CurrentPhase == TimerPhase.NotRunning ? L10n.T("Start") : L10n.T("Split"), () =>
        {
            if (state.CurrentPhase == TimerPhase.NotRunning) timer.Start();
            else timer.Split();
        }));
        controlMenu.Items.Add(MakeItem(state.CurrentPhase == TimerPhase.Paused ? L10n.T("Resume") : L10n.T("Pause"), () => timer.Pause()));
        controlMenu.Items.Add(MakeItem(L10n.T("Undo All Pauses"), () => timer.UndoAllPauses()));
        controlMenu.Items.Add(MakeItem(L10n.T("Skip Split"), () => timer.SkipSplit()));
        controlMenu.Items.Add(MakeItem(L10n.T("Undo Split"), () => timer.UndoSplit()));
        controlMenu.Items.Add(MakeItem(L10n.T("Reset"), () => timer.Reset()));
        controlMenu.Items.Add(new Separator());
        if (state.Settings.HotkeyProfiles.TryGetValue(state.CurrentHotkeyProfile, out var hotkeyProfile))
        {
            controlMenu.Items.Add(MakeItem((hotkeyProfile.GlobalHotkeysEnabled ? "✓ " : "   ") + L10n.T("Global Hotkeys"), () =>
            {
                hotkeyProfile.GlobalHotkeysEnabled = !hotkeyProfile.GlobalHotkeysEnabled;
                _controller.RegisterHotkeys();
                _controller.SaveSettings();
            }));
            controlMenu.Items.Add(new Separator());
        }

        bool tcpOn = _controller.Server.ServerState == ServerStateType.TCP;
        bool wsOn = _controller.Server.ServerState == ServerStateType.Websocket;
        controlMenu.Items.Add(MakeItem(
            (tcpOn ? L10n.T("Stop TCP Server") : L10n.T("Start TCP Server")) + $" (:{state.Settings.ServerPort})",
            () =>
            {
                if (tcpOn)
                {
                    _controller.Server.StopTcp();
                }
                else
                {
                    if (wsOn) _controller.Server.StopWs();
                    _controller.Server.StartTcp();
                }
                state.Settings.ServerState = _controller.Server.ServerState;
                _controller.SaveSettings();
            }));
        controlMenu.Items.Add(MakeItem(
            (wsOn ? L10n.T("Stop WebSocket Server") : L10n.T("Start WebSocket Server")) + $" (:{state.Settings.ServerPort})",
            () =>
            {
                if (wsOn)
                {
                    _controller.Server.StopWs();
                }
                else
                {
                    if (tcpOn) _controller.Server.StopTcp();
                    _controller.Server.StartWs();
                }
                state.Settings.ServerState = _controller.Server.ServerState;
                _controller.SaveSettings();
            }));
        menu.Items.Add(controlMenu);

        // 4. Auto-Splitter (Linux & Proton)
        var autoMenu = new MenuItem { Header = L10n.T("Auto-Splitter") };
        if (state.Run?.AutoSplitter != null)
        {
            bool runAutoActive = state.Run.IsAutoSplitterActive();
            autoMenu.Items.Add(MakeItem(
                (runAutoActive ? L10n.T("Deactivate") : L10n.T("Activate")) + $" ({state.Run.GameName})",
                () =>
                {
                    if (runAutoActive) _controller.DeactivateRunAutoSplitter();
                    else _controller.ActivateRunAutoSplitter();
                }));

            if (runAutoActive && state.Run.AutoSplitter.Component != null)
            {
                autoMenu.Items.Add(MakeItem(
                    $"{L10n.T("Settings")} ({state.Run.AutoSplitter.Component.ComponentName})...",
                    async () =>
                    {
                        var dlg = new ComponentSettingsWindow(state.Run.AutoSplitter.Component, state.Layout.Mode);
                        await dlg.ShowDialog(this);
                    }));

                if (state.Run.AutoSplitter.Component.ContextMenuControls != null)
                {
                    foreach (var kv in state.Run.AutoSplitter.Component.ContextMenuControls)
                    {
                        var action = kv.Value;
                        autoMenu.Items.Add(MakeItem(L10n.T(kv.Key), () => action?.Invoke()));
                    }
                }
            }
            autoMenu.Items.Add(new Separator());
        }

        autoMenu.Items.Add(MakeItem(L10n.T("Load Local Auto-Splitter (.asl / .wasm / .dll)..."), async () =>
        {
            string path = await FilePickers.OpenAsync(this, L10n.T("Load Local Auto-Splitter (.asl / .wasm / .dll)..."), "Auto-Splitters (*.asl;*.wasm;*.dll)|*.asl;*.wasm;*.dll|All Files (*.*)|*.*");
            if (!string.IsNullOrEmpty(path)) _controller.LoadLocalAutoSplitter(path);
        }));
        if (_controller.ActiveLocalAutoSplitter != null)
        {
            autoMenu.Items.Add(MakeItem($"{L10n.T("Settings")} ({Path.GetFileName(_controller.ActiveLocalAutoSplitterPath)})...", async () =>
            {
                var dlg = new ComponentSettingsWindow(_controller.ActiveLocalAutoSplitter, state.Layout.Mode);
                await dlg.ShowDialog(this);
            }));
            autoMenu.Items.Add(MakeItem(L10n.T("Deactivate Local Auto-Splitter"), () => _controller.UnloadLocalAutoSplitter()));
        }
        autoMenu.Items.Add(new Separator());
        if (!LiveSplit.Linux.Native.Process.LinuxProcessMemory.HasMemoryReadPermission())
        {
            autoMenu.Items.Add(MakeItem(L10n.T("Grant Memory Access Permission (Password)..."), () =>
            {
                if (LiveSplit.Linux.Native.Process.LinuxProcessMemory.TryRequestMemoryReadPermissionViaPkexec(
                        Program.LaunchArgs, out bool relaunched, ignoreAttemptGuard: true) && relaunched)
                {
                    Close();
                }
            }));
        }
        autoMenu.Items.Add(MakeItem(L10n.T("Process & Module Inspector (Native / Proton)..."), async () =>
        {
            var dlg = new ProcessInspectorWindow();
            await dlg.ShowDialog(this);
        }));
        menu.Items.Add(autoMenu);

        // 5. Language (matches Windows TimerForm InitializeLanguageMenu — instant live switching!)
        var langMenu = new MenuItem { Header = L10n.TK(LocalizationKeys.LanguageMenu, "Language") };
        bool isAutoLang = LanguageResolver.IsAuto(state.Settings.UILanguage);
        var configuredLang = LanguageResolver.Resolve(state.Settings.UILanguage);

        langMenu.Items.Add(MakeItem(
            (isAutoLang ? "● " : "   ") + L10n.TK(LocalizationKeys.LanguageFollowSystem, "Follow System"),
            () => _controller.SetUILanguage(string.Empty)));
        langMenu.Items.Add(new Separator());

        foreach (AppLanguage lang in UiTextCatalog.Languages)
        {
            var captured = lang;
            bool selected = !isAutoLang && captured.Equals(configuredLang);
            langMenu.Items.Add(MakeItem(
                (selected ? "● " : "   ") + captured.DisplayName,
                () => _controller.SetUILanguage(captured.Code)));
        }
        menu.Items.Add(langMenu);
        menu.Items.Add(new Separator());

        // 6. Settings, Window size & chrome, Always on Top, About, Exit
        menu.Items.Add(MakeItem(L10n.T("Settings..."), async () =>
        {
            var dlg = new SettingsWindow(_controller);
            await dlg.ShowDialog(this);
        }));
        menu.Items.Add(MakeItem(L10n.T("Set Size..."), async () =>
        {
            var dlg = new SetSizeWindow((int)Math.Round(Width), (int)Math.Round(Height));
            var res = await dlg.ShowDialog<(int W, int H)?>(this);
            if (res.HasValue)
            {
                Width = res.Value.W;
                Height = res.Value.H;
                SaveWindowSizeToLayout();
            }
        }));
        bool hasFrame = SystemDecorations == SystemDecorations.Full;
        menu.Items.Add(MakeItem((hasFrame ? "✓ " : "   ") + L10n.T("Show Window Titlebar"), () =>
        {
            SystemDecorations = hasFrame ? SystemDecorations.None : SystemDecorations.Full;
        }));
        menu.Items.Add(MakeItem((Topmost ? "✓ " : "   ") + L10n.T("Always on Top"), () =>
        {
            state.Layout.Settings.AlwaysOnTop = !state.Layout.Settings.AlwaysOnTop;
            Topmost = state.Layout.Settings.AlwaysOnTop;
        }));
        menu.Items.Add(MakeItem(L10n.T("About"), async () =>
        {
            var dlg = new AboutWindow();
            await dlg.ShowDialog(this);
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem(L10n.T("Exit"), Close));

        return menu;
    }

    /// <summary>
    /// Upstream TimerForm.RacesRefreshed: "{provider} Races" with the open races (join), the started ones and
    /// "New Race...". The list is asked for again each time the submenu opens.
    /// </summary>
    private MenuItem BuildRaceMenu(LiveSplit.UI.Components.RaceProviderAPI provider)
    {
        var raceMenu = new MenuItem { Header = string.Format(L10n.T("{0} Races"), provider.ProviderName) };
        void Fill()
        {
            raceMenu.Items.Clear();
            var races = provider.GetRaces()?.ToList() ?? [];
            foreach (var race in races.Where(r => r.State == 1))
            {
                string id = race.Id;
                string title = $"{Shorten($"{race.GameName} - {race.Goal}")} ({race.NumEntrants} {(race.NumEntrants == 1 ? L10n.T("Entrant") : L10n.T("Entrants"))})";
                raceMenu.Items.Add(MakeItem(title, () => provider.JoinRace?.Invoke(_controller.TimerModel, id)));
            }
            if (raceMenu.Items.Count > 0) raceMenu.Items.Add(new Separator());
            int before = raceMenu.Items.Count;
            foreach (var race in races.Where(r => r.State == 3))
            {
                string id = race.Id;
                TimeSpan elapsed = DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(race.Starttime).UtcDateTime;
                string clock = (elapsed < TimeSpan.Zero ? "-" : "") + elapsed.Duration().ToString(@"h\:mm\:ss");
                raceMenu.Items.Add(MakeItem($"[{clock}] {Shorten($"{race.GameName} - {race.Goal}")} ({race.Finishes}/{race.NumEntrants - race.Forfeits})",
                    () => provider.JoinRace?.Invoke(_controller.TimerModel, id)));
            }
            if (raceMenu.Items.Count > before) raceMenu.Items.Add(new Separator());
            raceMenu.Items.Add(MakeItem(L10n.T("New Race..."), () => provider.CreateRace?.Invoke(_controller.TimerModel)));
        }
        provider.RacesRefreshedCallback = _ => Dispatcher.UIThread.Post(Fill);
        raceMenu.SubmenuOpened += (_, _) => provider.RefreshRacesListAsync();
        Fill();
        provider.RefreshRacesListAsync();
        return raceMenu;
    }

    private static string Shorten(string text) => text.Length > 50 ? text[..47] + "..." : text;

    private static MenuItem MakeItem(string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        return item;
    }
}
