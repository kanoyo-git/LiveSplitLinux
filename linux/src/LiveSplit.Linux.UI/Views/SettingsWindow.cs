using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LiveSplit.Linux.Native.Input;
using LiveSplit.Linux.UI.Bridge;
using LiveSplit.Linux.UI.Core;
using LiveSplit.Localization;
using LiveSplit.Model.Input;
using LiveSplit.Options;
using LiveSplit.Server;
using System;
using System.Collections.Generic;
using System.Linq;
using WF = System.Windows.Forms;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Windows-aligned Settings dialog with grouped cards: Hotkeys + Hotkey Profiles + Linux Input Backend,
/// General (UI Language, Auto-Activation, Warnings, Refresh Rate), and LiveSplit Control Server.
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly LiveSplitAppController _controller;
    private readonly ISettings _settings;
    private readonly ComboBox _profileBox;
    private readonly Button _removeProfileBtn;
    private readonly List<Action> _refreshHotkeyButtons = [];
    private Action<KeyOrButton> _pendingCapture;
    private Button _pendingCaptureButton;
    private string _selectedProfile;

    private CheckBox _globalCb;
    private CheckBox _deactivateOtherCb;
    private CheckBox _doubleTapCb;
    private CheckBox _gamepadCb;
    private NumericUpDown _delayBox;

    public SettingsWindow(LiveSplitAppController controller)
    {
        _controller = controller;
        _settings = controller.State.Settings;
        _selectedProfile = controller.State.CurrentHotkeyProfile;

        // Snapshot for Cancel rollback
        string origLanguage = _settings.UILanguage;
        bool origAutoAct = controller.AutoActivateAutoSplitters;
        bool origWarnReset = _settings.WarnOnReset;
        bool origSimpleSob = _settings.SimpleSumOfBest;
        int origRefresh = _settings.RefreshRate;
        int origPort = _settings.ServerPort;
        var origSrvStartup = _settings.ServerStartup;
        var origBackend = LinuxInputManager.Instance.BackendMode;

        Title = L10n.T("Settings");
        Width = 660;
        Height = 720;
        MinWidth = 600;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        HotkeyProfile CurrentProfile() => _settings.HotkeyProfiles[_selectedProfile];

        var mainStack = new StackPanel { Spacing = 12, Margin = new Thickness(14) };

        // =========================================================================
        // 1. HOTKEYS GROUP (matching Windows SettingsDialog groupBox1)
        // =========================================================================
        var hotkeyStack = new StackPanel { Spacing = 6 };
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Start / Split:"), () => CurrentProfile().SplitKey, v => CurrentProfile().SplitKey = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Reset:"), () => CurrentProfile().ResetKey, v => CurrentProfile().ResetKey = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Undo Split:"), () => CurrentProfile().UndoKey, v => CurrentProfile().UndoKey = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Skip Split:"), () => CurrentProfile().SkipKey, v => CurrentProfile().SkipKey = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Pause:"), () => CurrentProfile().PauseKey, v => CurrentProfile().PauseKey = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Switch Comparison (Previous):"), () => CurrentProfile().SwitchComparisonPrevious, v => CurrentProfile().SwitchComparisonPrevious = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Switch Comparison (Next):"), () => CurrentProfile().SwitchComparisonNext, v => CurrentProfile().SwitchComparisonNext = v));
        hotkeyStack.Children.Add(MakeHotkeyRow(L10n.T("Toggle Global Hotkeys:"), () => CurrentProfile().ToggleGlobalHotkeys, v => CurrentProfile().ToggleGlobalHotkeys = v));

        // 2-column checkboxes matching Windows SettingsDialog
        _globalCb = new CheckBox { Content = L10n.T("Global Hotkeys") };
        _deactivateOtherCb = new CheckBox { Content = L10n.T("Deactivate For Other Programs") };
        _doubleTapCb = new CheckBox { Content = L10n.T("Double Tap Prevention") };
        _gamepadCb = new CheckBox { Content = L10n.T("Allow Gamepads as Hotkeys") };
        _delayBox = new NumericUpDown { Minimum = 0, Maximum = 10, Increment = 0.1m, FormatString = "F1", MinWidth = 130 };   // 90 left no room for the value beside the spinner buttons

        _globalCb.IsCheckedChanged += (_, _) =>
        {
            CurrentProfile().GlobalHotkeysEnabled = _globalCb.IsChecked == true;
            _deactivateOtherCb.IsEnabled = _globalCb.IsChecked == true;
        };
        _deactivateOtherCb.IsCheckedChanged += (_, _) => CurrentProfile().DeactivateHotkeysForOtherPrograms = _deactivateOtherCb.IsChecked == true;
        _doubleTapCb.IsCheckedChanged += (_, _) => CurrentProfile().DoubleTapPrevention = _doubleTapCb.IsChecked == true;
        _gamepadCb.IsCheckedChanged += (_, _) => CurrentProfile().AllowGamepadsAsHotkeys = _gamepadCb.IsChecked == true;
        _delayBox.ValueChanged += (_, _) => CurrentProfile().HotkeyDelay = (float)(_delayBox.Value ?? 0m);

        var cbGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto"),
            Margin = new Thickness(0, 6, 0, 2)
        };
        Grid.SetRow(_globalCb, 0); Grid.SetColumn(_globalCb, 0);
        Grid.SetRow(_deactivateOtherCb, 0); Grid.SetColumn(_deactivateOtherCb, 1);
        Grid.SetRow(_doubleTapCb, 1); Grid.SetColumn(_doubleTapCb, 0);

        var delayRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        delayRow.Children.Add(new TextBlock { Text = L10n.T("Hotkey Delay (Seconds):"), VerticalAlignment = VerticalAlignment.Center });
        delayRow.Children.Add(_delayBox);
        Grid.SetRow(delayRow, 1); Grid.SetColumn(delayRow, 1);

        Grid.SetRow(_gamepadCb, 2); Grid.SetColumn(_gamepadCb, 0); Grid.SetColumnSpan(_gamepadCb, 2);
        cbGrid.Children.Add(_globalCb);
        cbGrid.Children.Add(_deactivateOtherCb);
        cbGrid.Children.Add(_doubleTapCb);
        cbGrid.Children.Add(delayRow);
        cbGrid.Children.Add(_gamepadCb);
        hotkeyStack.Children.Add(cbGrid);

        // Hotkey Profiles sub-group (matching Windows grpHotkeyProfiles)
        _profileBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var newProfBtn = new Button { Content = L10n.T("New"), MinWidth = 72 };
        var renProfBtn = new Button { Content = L10n.T("Rename"), MinWidth = 86 };
        _removeProfileBtn = new Button { Content = L10n.T("Remove"), MinWidth = 76 };

        void RefreshProfiles(string selectName)
        {
            var keys = _settings.HotkeyProfiles.Keys.ToList();
            _profileBox.ItemsSource = keys;
            int idx = keys.IndexOf(selectName);
            _profileBox.SelectedIndex = idx >= 0 ? idx : 0;
            _removeProfileBtn.IsEnabled = keys.Count > 1;
        }

        _profileBox.SelectionChanged += (_, _) =>
        {
            if (_profileBox.SelectedItem is string name && _settings.HotkeyProfiles.ContainsKey(name))
            {
                _selectedProfile = name;
                _controller.State.CurrentHotkeyProfile = name;
                SyncProfileFields();
            }
        };

        newProfBtn.Click += async (_, _) =>
        {
            var dlg = new TextInputWindow(L10n.T("New Hotkey Profile"), L10n.T("Hotkey Profile Name:"), string.Empty);
            string name = await dlg.ShowDialog<string>(this);
            if (!string.IsNullOrWhiteSpace(name))
            {
                name = name.Trim();
                if (!_settings.HotkeyProfiles.ContainsKey(name))
                {
                    _settings.HotkeyProfiles[name] = (HotkeyProfile)CurrentProfile().Clone();
                    _selectedProfile = name;
                    RefreshProfiles(name);
                    SyncProfileFields();
                }
            }
        };

        renProfBtn.Click += async (_, _) =>
        {
            var dlg = new TextInputWindow(L10n.T("Rename Hotkey Profile"), L10n.T("Hotkey Profile Name:"), _selectedProfile);
            string newName = await dlg.ShowDialog<string>(this);
            if (!string.IsNullOrWhiteSpace(newName))
            {
                newName = newName.Trim();
                if (newName != _selectedProfile && !_settings.HotkeyProfiles.ContainsKey(newName))
                {
                    var p = CurrentProfile();
                    _settings.HotkeyProfiles.Remove(_selectedProfile);
                    _settings.HotkeyProfiles[newName] = p;
                    _selectedProfile = newName;
                    _controller.State.CurrentHotkeyProfile = newName;
                    RefreshProfiles(newName);
                }
            }
        };

        _removeProfileBtn.Click += (_, _) =>
        {
            if (_settings.HotkeyProfiles.Count <= 1) return;
            _settings.HotkeyProfiles.Remove(_selectedProfile);
            _selectedProfile = _settings.HotkeyProfiles.Keys.First();
            _controller.State.CurrentHotkeyProfile = _selectedProfile;
            RefreshProfiles(_selectedProfile);
            SyncProfileFields();
        };

        var profGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"),
            Margin = new Thickness(0, 4, 0, 0)
        };
        var profLbl = new TextBlock { Text = L10n.T("Profile:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        _profileBox.Margin = new Thickness(0, 0, 6, 0);
        newProfBtn.Margin = new Thickness(0, 0, 4, 0);
        renProfBtn.Margin = new Thickness(0, 0, 4, 0);
        Grid.SetColumn(profLbl, 0);
        Grid.SetColumn(_profileBox, 1);
        Grid.SetColumn(newProfBtn, 2);
        Grid.SetColumn(renProfBtn, 3);
        Grid.SetColumn(_removeProfileBtn, 4);
        profGrid.Children.Add(profLbl);
        profGrid.Children.Add(_profileBox);
        profGrid.Children.Add(newProfBtn);
        profGrid.Children.Add(renProfBtn);
        profGrid.Children.Add(_removeProfileBtn);
        hotkeyStack.Children.Add(MakeSubCard(L10n.T("Hotkey Profiles"), profGrid));

        // Linux Global Input Backend sub-block
        var backendBox = new ComboBox
        {
            ItemsSource = Enum.GetNames<LinuxHotkeyBackendMode>(),
            SelectedIndex = (int)LinuxInputManager.Instance.BackendMode,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        backendBox.SelectionChanged += (_, _) =>
        {
            if (backendBox.SelectedIndex >= 0)
                LinuxInputManager.Instance.BackendMode = (LinuxHotkeyBackendMode)backendBox.SelectedIndex;
        };
        string evdevNote = LinuxInputManager.Instance.EvdevPermissionDenied
            ? "evdev permission denied on /dev/input/event*. sudo usermod -aG input $USER"
            : $"{L10n.T("Active backends:")} {LinuxInputManager.Instance.ActiveBackendsSummary}";

        var linuxInputStack = new StackPanel { Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        linuxInputStack.Children.Add(MakeLabeledRow(L10n.T("Input Backend:"), backendBox));
        linuxInputStack.Children.Add(new TextBlock { Text = evdevNote, FontSize = 11.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap });
        hotkeyStack.Children.Add(linuxInputStack);

        mainStack.Children.Add(MakeCard(L10n.T("Hotkeys"), hotkeyStack));

        // =========================================================================
        // 2. GENERAL & LANGUAGE GROUP (matching Windows general settings)
        // =========================================================================
        var generalStack = new StackPanel { Spacing = 8 };

        // Language selector (Follow System / English / Русский / 简体中文)
        var langs = L10n.GetSelectableLanguages();
        var langBox = new ComboBox
        {
            ItemsSource = langs.Select(L10n.GetLanguageDisplayName).ToList(),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        int curLangIdx = 0;
        if (!LanguageResolver.IsAuto(_settings.UILanguage))
        {
            var resolved = LanguageResolver.Resolve(_settings.UILanguage);
            for (int i = 1; i < langs.Count; i++)
            {
                if (langs[i].Equals(resolved)) { curLangIdx = i; break; }
            }
        }
        langBox.SelectedIndex = curLangIdx;
        langBox.SelectionChanged += (_, _) =>
        {
            if (langBox.SelectedIndex >= 0 && langBox.SelectedIndex < langs.Count)
            {
                string val = LanguageResolver.ToSettingValue(langs[langBox.SelectedIndex]);
                _controller.SetUILanguage(val);
            }
        };
        generalStack.Children.Add(MakeLabeledRow(L10n.T("Language:"), langBox));

        var autoActivateCb = new CheckBox
        {
            Content = L10n.T("Auto-activate Auto-Splitter when opening splits"),
            IsChecked = _controller.AutoActivateAutoSplitters
        };
        autoActivateCb.IsCheckedChanged += (_, _) => _controller.AutoActivateAutoSplitters = autoActivateCb.IsChecked == true;
        generalStack.Children.Add(autoActivateCb);

        var genCheckGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var simpleSobCb = new CheckBox { Content = L10n.T("Simple Sum of Best Calculation"), IsChecked = _settings.SimpleSumOfBest };
        simpleSobCb.IsCheckedChanged += (_, _) => _settings.SimpleSumOfBest = simpleSobCb.IsChecked == true;
        var warnResetCb = new CheckBox { Content = L10n.T("Warn On Reset If Better Times"), IsChecked = _settings.WarnOnReset };
        warnResetCb.IsCheckedChanged += (_, _) => _settings.WarnOnReset = warnResetCb.IsChecked == true;
        Grid.SetColumn(simpleSobCb, 0);
        Grid.SetColumn(warnResetCb, 1);
        genCheckGrid.Children.Add(simpleSobCb);
        genCheckGrid.Children.Add(warnResetCb);
        generalStack.Children.Add(genCheckGrid);

        var refreshBox = new NumericUpDown
        {
            Minimum = 20,
            Maximum = 300,
            Increment = 10,
            Value = Math.Clamp(_settings.RefreshRate, 20, 300),
            FormatString = "F0"
        };
        refreshBox.ValueChanged += (_, _) => _settings.RefreshRate = Math.Clamp((int)(refreshBox.Value ?? 60), 20, 300);
        generalStack.Children.Add(MakeLabeledRow(L10n.T("Refresh Rate (Hz):"), refreshBox));

        mainStack.Children.Add(MakeCard(L10n.T("General"), generalStack));

        // =========================================================================
        // 3. LIVESPLIT SERVER GROUP (matching Windows grpServerSettings)
        // =========================================================================
        var serverStack = new StackPanel { Spacing = 8 };
        var startupBox = new ComboBox
        {
            ItemsSource = new[]
            {
                L10n.T("Don't start the Server"),
                L10n.T("Start TCP Server"),
                L10n.T("Start WebSocket Server"),
                L10n.T("Restore Previous State")
            },
            SelectedIndex = Math.Clamp((int)_settings.ServerStartup, 0, 3),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        startupBox.SelectionChanged += (_, _) =>
        {
            if (startupBox.SelectedIndex >= 0)
                _settings.ServerStartup = (ServerStartupType)startupBox.SelectedIndex;
        };
        serverStack.Children.Add(MakeLabeledRow(L10n.T("Startup Behavior:"), startupBox));

        var portBox = new NumericUpDown
        {
            Minimum = 1024,
            Maximum = 65535,
            Value = Math.Clamp(_settings.ServerPort, 1024, 65535),
            FormatString = "F0"
        };
        portBox.ValueChanged += (_, _) => _settings.ServerPort = (ushort)(portBox.Value ?? 16834);
        serverStack.Children.Add(MakeLabeledRow(L10n.T("Server Port:"), portBox));

        mainStack.Children.Add(MakeCard(L10n.T("LiveSplit Server"), serverStack));

        // =========================================================================
        // FOOTER: OK / Cancel (matching Windows SettingsDialog)
        // =========================================================================
        var okBtn = new Button { Content = L10n.T("OK"), MinWidth = 84, IsDefault = true };
        var cancelBtn = new Button { Content = L10n.T("Cancel"), MinWidth = 84, IsCancel = true };

        okBtn.Click += (_, _) =>
        {
            _controller.RegisterHotkeys();
            _controller.SaveSettings();
            Close(true);
        };

        cancelBtn.Click += (_, _) =>
        {
            _settings.UILanguage = origLanguage;
            L10n.ApplyLanguage(origLanguage);
            _controller.AutoActivateAutoSplitters = origAutoAct;
            _settings.WarnOnReset = origWarnReset;
            _settings.SimpleSumOfBest = origSimpleSob;
            _settings.RefreshRate = origRefresh;
            _settings.ServerPort = origPort;
            _settings.ServerStartup = origSrvStartup;
            LinuxInputManager.Instance.BackendMode = origBackend;
            Close(false);
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(14, 8, 14, 14)
        };
        footer.Children.Add(okBtn);
        footer.Children.Add(cancelBtn);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = mainStack });
        Content = root;

        RefreshProfiles(_selectedProfile);
        SyncProfileFields();

        KeyDown += OnCaptureKeyDown;
        LinuxInputManager.Instance.GamepadButtonPressed += OnCaptureGamepadButton;
        Closed += (_, _) => LinuxInputManager.Instance.GamepadButtonPressed -= OnCaptureGamepadButton;
    }

    private void SyncProfileFields()
    {
        var p = _settings.HotkeyProfiles[_selectedProfile];
        _globalCb.IsChecked = p.GlobalHotkeysEnabled;
        _deactivateOtherCb.IsChecked = p.DeactivateHotkeysForOtherPrograms;
        _deactivateOtherCb.IsEnabled = p.GlobalHotkeysEnabled;
        _doubleTapCb.IsChecked = p.DoubleTapPrevention;
        _gamepadCb.IsChecked = p.AllowGamepadsAsHotkeys;
        _delayBox.Value = (decimal)Math.Clamp(p.HotkeyDelay, 0f, 10f);

        foreach (var refresh in _refreshHotkeyButtons)
            refresh();
    }

    private Control MakeHotkeyRow(string label, Func<KeyOrButton> getter, Action<KeyOrButton> setter)
    {
        var btn = new Button
        {
            Content = getter()?.ToString() ?? L10n.T("None"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var clearBtn = new Button { Content = L10n.T("Clear"), MinWidth = 70, Margin = new Thickness(6, 0, 0, 0) };

        _refreshHotkeyButtons.Add(() => btn.Content = getter()?.ToString() ?? L10n.T("None"));

        btn.Click += (_, _) =>
        {
            _pendingCaptureButton = btn;
            btn.Content = L10n.T("Press a key or gamepad button... (Esc cancels)");
            _pendingCapture = kb =>
            {
                setter(kb);
                btn.Content = kb?.ToString() ?? L10n.T("None");
            };
        };

        clearBtn.Click += (_, _) =>
        {
            setter(null);
            btn.Content = L10n.T("None");
        };

        var right = new DockPanel();
        DockPanel.SetDock(clearBtn, Dock.Right);
        right.Children.Add(clearBtn);
        right.Children.Add(btn);
        return MakeLabeledRow(label, right);
    }

    private void OnCaptureKeyDown(object sender, KeyEventArgs e)
    {
        if (_pendingCapture == null) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            _pendingCaptureButton.Content = L10n.T("Cancelled");
            _pendingCapture = null;
            return;
        }
        var wf = AvaloniaKeyMapper.ToWinFormsKeys(e.Key, e.KeyModifiers);
        if (wf != WF.Keys.None && wf is not (WF.Keys.ControlKey or WF.Keys.Menu or WF.Keys.ShiftKey))
        {
            var cb = _pendingCapture;
            _pendingCapture = null;
            cb(new KeyOrButton(wf));
        }
    }

    private void OnCaptureGamepadButton(string dev, string btnName)
    {
        if (_pendingCapture == null) return;
        var cb = _pendingCapture;
        _pendingCapture = null;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => cb(new KeyOrButton(new GamepadButton(dev, btnName))));
    }

    private static Control MakeCard(string header, Control content)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = header, FontWeight = FontWeight.SemiBold, FontSize = 13.5 });
        stack.Children.Add(content);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(28, 30, 38)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(64, 68, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(12, 10),
            Child = stack
        };
    }

    private static Control MakeSubCard(string header, Control content)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock { Text = header, FontWeight = FontWeight.Medium, FontSize = 12, Opacity = 0.85 });
        stack.Children.Add(content);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(22, 24, 30)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(54, 58, 70)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Margin = new Thickness(0, 4, 0, 0),
            Child = stack
        };
    }

    private static Control MakeLabeledRow(string label, Control ctrl)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("215,*") };
        var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(tb, 0);
        Grid.SetColumn(ctrl, 1);
        g.Children.Add(tb);
        g.Children.Add(ctrl);
        return g;
    }
}
