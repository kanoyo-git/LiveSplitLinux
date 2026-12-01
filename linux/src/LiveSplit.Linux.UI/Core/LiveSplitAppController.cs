using Avalonia.Threading;
using LiveSplit.Linux.Compat;
using LiveSplit.Linux.Native.Input;
using LiveSplit.Linux.Native.Platform;
using LiveSplit.Localization;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;
using LiveSplit.Model.Input;
using LiveSplit.Model.RunFactories;
using LiveSplit.Model.RunSavers;
using LiveSplit.Options;
using LiveSplit.Options.SettingsFactories;
using LiveSplit.Options.SettingsSavers;
using LiveSplit.Server;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using LiveSplit.UI.LayoutFactories;
using LiveSplit.UI.LayoutSavers;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

namespace LiveSplit.Linux.UI.Core;

public sealed class LinuxHostForm : Form
{
    public event Action Invalidated;

    public override void Invalidate() => Invalidated?.Invoke();
    public override void Invalidate(Rectangle rc) => Invalidated?.Invoke();
    public override void Invalidate(Region region) => Invalidated?.Invoke();
}

public sealed class LiveSplitAppController : IDisposable
{
    public LiveSplitState State { get; private set; }
    public TimerModel TimerModel { get; private set; }
    public DoubleTapPrevention DoubleTapPrevention { get; private set; }
    public CompositeHook Hook { get; private set; }
    public CommandServer Server { get; private set; }
    public ComponentRenderer Renderer { get; private set; }
    public LinuxHostForm HostForm { get; private set; }
    public Invalidator Invalidator { get; private set; }
    public IComponent ActiveLocalAutoSplitter { get; private set; }
    public string ActiveLocalAutoSplitterPath { get; private set; }

    public event Action StateVisualChanged;
    public event Action LayoutMetricsChanged;
    public event Action LayoutReplaced;
    public event Action AutoSplitterChanged;
    public event Action LanguageChanged;
    public event Action SettingsChanged;

    public bool AutoActivateAutoSplitters { get; set; } = true;
    private readonly HashSet<string> _explicitlyDeactivatedGames = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _renderLock = new();
    private readonly LinuxOverlayFramePublisher _overlayPublisher = new();
    private bool _disposed;

    private sealed class LinuxPreferences
    {
        public bool AutoActivateAutoSplitters { get; set; } = true;
        public List<string> ExplicitlyDeactivatedGames { get; set; } = [];
        public string InputBackendMode { get; set; }
    }

    private static string LinuxPrefsPath => Path.Combine(LinuxPaths.ConfigDir, "linux-prefs.json");

    private void LoadLinuxPreferences()
    {
        try
        {
            if (!File.Exists(LinuxPrefsPath)) return;
            var prefs = JsonSerializer.Deserialize<LinuxPreferences>(File.ReadAllText(LinuxPrefsPath));
            if (prefs == null) return;
            AutoActivateAutoSplitters = prefs.AutoActivateAutoSplitters;
            _explicitlyDeactivatedGames.Clear();
            if (prefs.ExplicitlyDeactivatedGames != null)
            {
                foreach (var g in prefs.ExplicitlyDeactivatedGames)
                {
                    if (!string.IsNullOrWhiteSpace(g)) _explicitlyDeactivatedGames.Add(g.Trim());
                }
            }
            if (!string.IsNullOrWhiteSpace(prefs.InputBackendMode)
                && Enum.TryParse<LinuxHotkeyBackendMode>(prefs.InputBackendMode, true, out var mode))
            {
                LinuxInputManager.Instance.BackendMode = mode;
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not load linux-prefs.json: {ex.Message}");
        }
    }

    public void SaveLinuxPreferences()
    {
        try
        {
            var prefs = new LinuxPreferences
            {
                AutoActivateAutoSplitters = AutoActivateAutoSplitters,
                ExplicitlyDeactivatedGames = [.. _explicitlyDeactivatedGames],
                InputBackendMode = LinuxInputManager.Instance.BackendMode.ToString()
            };
            File.WriteAllText(LinuxPrefsPath, JsonSerializer.Serialize(prefs, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not save linux-prefs.json: {ex.Message}");
        }
    }

    public LiveSplitAppController()
    {
        HostForm = new LinuxHostForm();
        HostForm.Invalidated += () => StateVisualChanged?.Invoke();
        Invalidator = new Invalidator(HostForm);
        Renderer = new ComponentRenderer();
    }

    public void Initialize(string splitsPath = null, string layoutPath = null, string autoSplitterPath = null)
    {
        try
        {
            LiveSplitCoreFactory.LoadLiveSplitCore();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }

        try
        {
            UiTextCatalog.Initialize(AppContext.BaseDirectory);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }

        ComponentManager.BasePath = AppContext.BaseDirectory;
        ComponentManager.EnsureFactoriesLoaded();
        // Upstream TimerForm: race providers (racetime.gg) before the settings, which create their settings.
        ComponentManager.RaceProviderFactories = ComponentManager.LoadAllFactories<IRaceProviderFactory>();
        // Upstream TimerForm: speedrun.com submissions ask for the API key (stored in the credential store).
        LiveSplit.Web.Share.SpeedrunCom.Authenticator = new LiveSplit.Web.Share.SpeedrunComApiKeyPrompt();
        Log.Info($"Loaded {ComponentManager.ComponentFactories.Count} LiveSplit components from {ComponentManager.GetComponentsDirectory()}");

        LoadLinuxPreferences();
        ISettings settings = LoadSettings();
        L10n.ApplyLanguage(settings.UILanguage);

        IRun run = LoadInitialRun(splitsPath, settings);
        run.FixSplits();

        State = new LiveSplitState(run, HostForm, null, null, settings)
        {
            CurrentComparison = string.IsNullOrEmpty(settings.LastComparison)
                ? Run.PersonalBestComparisonName
                : settings.LastComparison,
            CurrentTimingMethod = TimingMethod.RealTime,
            CurrentHotkeyProfile = settings.HotkeyProfiles.Keys.FirstOrDefault() ?? "Default"
        };
        UpdateStateFromSplitsPath(run?.FilePath);
        SwitchComparisonGenerators();
        State.OnReset += (_, _) => RegenerateComparisons();
        State.RunManuallyModified += (_, _) => RegenerateComparisons();

        ILayout layout = LoadInitialLayout(layoutPath, settings, State);
        State.Layout = layout;
        State.LayoutSettings = layout.Settings;

        TimerModel = new TimerModel { CurrentState = State };
        DoubleTapPrevention = new DoubleTapPrevention(TimerModel);

        // Attach layout components into renderer
        RefreshRendererComponents();

        // Wire global hotkeys & gamepads
        Hook = new CompositeHook(settings.HotkeyProfiles[State.CurrentHotkeyProfile].AllowGamepadsAsHotkeys);
        Hook.KeyOrButtonPressed += Hook_KeyOrButtonPressed;
        RegisterHotkeys();

        // Command Server (TCP / WS / NamedPipe)
        Server = new CommandServer(
            State,
            RegisterHotkeys,
            CaptureScreenshot,
            silent => SaveLayout(silent),
            (prompt, silent) => SaveSplits(silent),
            (path, _) => OpenLayoutFromFile(path),
            (path, _) => OpenRunFromFile(path));

        // Upstream TimerForm always opens the "LiveSplit" named pipe at start, whatever ServerStartup says.
        // On Linux .NET serves it as the Unix socket <TMPDIR>/CoreFxPipe_LiveSplit (Ghosting's timer mirror and
        // LiveSplit-aware tools connect to it with no setup, as to \\.\pipe\LiveSplit on Windows).
        try
        {
            Server.StartNamedPipe();
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not start the LiveSplit named pipe: {ex.Message}");
        }

        try
        {
            if (settings.ServerStartup == ServerStartupType.TCP) Server.StartTcp();
            else if (settings.ServerStartup == ServerStartupType.Websocket) Server.StartWs();
            else if (settings.ServerStartup == ServerStartupType.PreviousState)
            {
                if (settings.ServerState == ServerStateType.TCP) Server.StartTcp();
                else if (settings.ServerState == ServerStateType.Websocket) Server.StartWs();
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not auto-start command server: {ex.Message}");
        }

        // Install WinForms SynchronizationContext backed by Avalonia UI thread for third-party C# components
        if (System.Threading.SynchronizationContext.Current is not WindowsFormsSynchronizationContext)
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        }

        // Load upstream AutoSplitterFactory in background so startup stays instant,
        // then resolve & auto-activate the current run's auto-splitter on the UI thread!
        if (AutoSplitterFactory.Instance.IsInitialized)
        {
            ResolveAutoSplitterForRun(State.Run, allowAutoActivate: true);
        }
        else
        {
            _ = Task.Run(() =>
            {
                try
                {
                    AutoSplitterFactory.Instance.Init();
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed && State?.Run != null)
                        {
                            ResolveAutoSplitterForRun(State.Run, allowAutoActivate: true);
                        }
                    });
                }
                catch (Exception ex)
                {
                    Log.Warning($"AutoSplitterFactory init warning: {ex.Message}");
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(autoSplitterPath) && File.Exists(autoSplitterPath))
        {
            LoadLocalAutoSplitter(autoSplitterPath);
        }
    }

    private static ISettings LoadSettings()
    {
        string path = LinuxPaths.SettingsFilePath;
        if (File.Exists(path))
        {
            try
            {
                using var fs = File.OpenRead(path);
                ISettings settings = new XMLSettingsFactory(fs).Create();
                NormalizeRecentPaths(settings);
                return settings;
            }
            catch (Exception ex)
            {
                Log.Warning($"Failed to load settings.cfg, using defaults: {ex.Message}");
            }
        }
        return new StandardSettingsFactory().Create();
    }

    /// <summary>
    /// Recent splits and layouts as Linux paths: settings.cfg may come from LiveSplit.exe under Wine (HLSR's folder,
    /// LIVESPLIT_CONFIG_DIR), which writes "splits\\maps\\maps.lss". Kept as one entry per file - the same file opened
    /// again would otherwise be listed twice, once in each spelling.
    /// </summary>
    private static void NormalizeRecentPaths(ISettings settings)
    {
        for (int i = 0; i < settings.RecentSplits.Count; i++)
        {
            RecentSplitsFile entry = settings.RecentSplits[i];
            entry.Path = LinuxPaths.FromWindowsPath(entry.Path);
            settings.RecentSplits[i] = entry;
        }
        // The newest entry is the last one: an older entry of the same file goes.
        for (int i = settings.RecentSplits.Count - 2; i >= 0; i--)
        {
            string p = settings.RecentSplits[i].Path;
            if (settings.RecentSplits.Skip(i + 1).Any(r => r.Path == p))
                settings.RecentSplits.RemoveAt(i);
        }
        for (int i = 0; i < settings.RecentLayouts.Count; i++)
            settings.RecentLayouts[i] = LinuxPaths.FromWindowsPath(settings.RecentLayouts[i]);
        for (int i = settings.RecentLayouts.Count - 2; i >= 0; i--)
        {
            string p = settings.RecentLayouts[i];
            if (settings.RecentLayouts.Skip(i + 1).Contains(p))
                settings.RecentLayouts.RemoveAt(i);
        }
    }

    public void SaveSettings()
    {
        try
        {
            if (State?.Settings != null)
            {
                State.Settings.LastComparison = State.CurrentComparison;
                if (!string.IsNullOrEmpty(State.Run?.FilePath))
                {
                    State.Settings.AddToRecentSplits(State.Run.FilePath, State.Run, State.CurrentTimingMethod, State.CurrentHotkeyProfile);
                }
            }
            using var fs = File.Create(LinuxPaths.SettingsFilePath);
            new XMLSettingsSaver().Save(State.Settings, fs);
            SaveLinuxPreferences();
            SwitchComparisonGenerators();
            SettingsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    private void UpdateStateFromSplitsPath(string filePath)
    {
        if (State?.Settings == null || string.IsNullOrWhiteSpace(filePath))
            return;

        string normalized = Path.GetFullPath(filePath);
        RecentSplitsFile recentSplitsFile = State.Settings.RecentSplits.LastOrDefault(sf =>
            !string.IsNullOrEmpty(sf.Path)
            && (string.Equals(sf.Path, filePath, StringComparison.Ordinal)
                || string.Equals(TryFullPath(sf.Path), normalized, StringComparison.Ordinal)));

        if (recentSplitsFile.Path != null)
        {
            State.CurrentTimingMethod = recentSplitsFile.LastTimingMethod;
            if (!string.IsNullOrEmpty(recentSplitsFile.LastHotkeyProfile)
                && State.Settings.HotkeyProfiles.ContainsKey(recentSplitsFile.LastHotkeyProfile))
            {
                State.CurrentHotkeyProfile = recentSplitsFile.LastHotkeyProfile;
            }
        }
    }

    private static string TryFullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    public void SetUILanguage(string settingValue)
    {
        if (State?.Settings == null) return;
        State.Settings.UILanguage = LiveSplit.Localization.LanguageResolver.NormalizeSettingValue(settingValue);
        L10n.ApplyLanguage(State.Settings.UILanguage);
        SaveSettings();
        LanguageChanged?.Invoke();
        StateVisualChanged?.Invoke();
    }

    private IRun LoadInitialRun(string splitsPath, ISettings settings)
    {
        string target = LinuxPaths.FromWindowsPath(splitsPath);
        // Closed with "Close Splits": the empty entry is the last one, start with empty splits (upstream timer-only mode).
        if (string.IsNullOrEmpty(target) && settings.RecentSplits.Count > 0 && string.IsNullOrEmpty(settings.RecentSplits[^1].Path))
            return CreateEmptyRun();
        if (string.IsNullOrEmpty(target) && settings.RecentSplits.Count > 0)
        {
            string last = LinuxPaths.FromWindowsPath(settings.RecentSplits[^1].Path);
            if (!string.IsNullOrEmpty(last) && File.Exists(last))
                target = last;
        }

        if (!string.IsNullOrEmpty(target) && File.Exists(target))
        {
            try
            {
                using var fs = File.OpenRead(target);
                return new StandardFormatsRunFactory(fs, target).Create(new StandardComparisonGeneratorsFactory());
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }

        return CreateDefaultRun();
    }

    public static IRun CreateDefaultRun()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory())
        {
            GameName = "LiveSplit Linux",
            CategoryName = "Any%"
        };
        run.AddSegment("Split 1");
        run.AddSegment("Split 2");
        run.AddSegment("Split 3");
        return run;
    }

    private ILayout LoadInitialLayout(string layoutPath, ISettings settings, LiveSplitState state)
    {
        string target = LinuxPaths.FromWindowsPath(layoutPath);
        // "Close Splits" switched to the timer-only layout and left an empty entry last.
        if (string.IsNullOrEmpty(target) && settings.RecentLayouts.Count > 0 && string.IsNullOrEmpty(settings.RecentLayouts[^1]))
            return CreateTimerOnlyLayout();
        if (string.IsNullOrEmpty(target) && settings.RecentLayouts.Count > 0)
        {
            string last = LinuxPaths.FromWindowsPath(settings.RecentLayouts[^1]);
            if (!string.IsNullOrEmpty(last) && File.Exists(last))
                target = last;
        }

        if (!string.IsNullOrEmpty(target) && File.Exists(target))
        {
            try
            {
                using var fs = File.OpenRead(target);
                var loaded = new XMLLayoutFactory(fs).Create(state);
                loaded.FilePath = target;
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }

        return CreateDefaultLayout(state);
    }

    public ILayout CreateDefaultLayout(LiveSplitState state = null)
    {
        string defaultLsl = Path.Combine(AppContext.BaseDirectory, "Resources", "DefaultLayout.lsl");
        if (File.Exists(defaultLsl))
        {
            try
            {
                using var fs = File.OpenRead(defaultLsl);
                var loaded = new XMLLayoutFactory(fs).Create(state ?? State);
                loaded.FilePath = null;
                return loaded;
            }
            catch (Exception ex)
            {
                Log.Warning($"Failed to load DefaultLayout.lsl, using programmatic fallback: {ex.Message}");
            }
        }

        var settings = new StandardLayoutSettingsFactory().Create();
        settings.BackgroundColor = Color.FromArgb(255, 15, 15, 15);
        settings.BackgroundColor2 = Color.FromArgb(255, 15, 15, 15);
        settings.BackgroundType = BackgroundType.SolidColor;

        var layout = new Layout
        {
            Settings = settings,
            Mode = LayoutMode.Vertical,
            VerticalWidth = 290,
            VerticalHeight = 520,
            HorizontalWidth = 650,
            HorizontalHeight = 45
        };

        string[] defaults =
        [
            "LiveSplit.Title.dll",
            "LiveSplit.Splits.dll",
            "LiveSplit.Timer.dll",
            "LiveSplit.PreviousSegment.dll"
        ];

        foreach (string dll in defaults)
        {
            layout.LayoutComponents.Add(new LayoutComponent(dll, null));
        }

        return layout;
    }

    public void RefreshRendererComponents()
    {
        lock (_renderLock)
        {
            var resolved = new List<ILayoutComponent>();
            foreach (var lc in State.Layout.LayoutComponents)
            {
                if (lc.Component == null)
                {
                    var loaded = ComponentManager.LoadLayoutComponent(lc.Path, State);
                    if (loaded != null)
                    {
                        if (lc is LayoutComponent concrete && loaded is LayoutComponent loadedConcrete)
                        {
                            loadedConcrete.FontOverrides = concrete.FontOverrides;
                        }
                        resolved.Add(loaded);
                    }
                }
                else
                {
                    resolved.Add(lc);
                }
            }

            State.Layout.LayoutComponents = resolved;
            State.LayoutSettings = State.Layout.Settings;

            var visible = new List<IComponent>();
            foreach (var c in State.Layout.Components)
            {
                if (c != null) visible.Add(c);
            }

            // Include active auto-splitter component in update loop
            if (State.Run.IsAutoSplitterActive() && !visible.Contains(State.Run.AutoSplitter.Component))
            {
                visible.Add(State.Run.AutoSplitter.Component);
            }
            if (ActiveLocalAutoSplitter != null && !visible.Contains(ActiveLocalAutoSplitter))
            {
                visible.Add(ActiveLocalAutoSplitter);
            }

            Renderer.VisibleComponents = visible;
            Renderer.CalculateOverallSize(State.Layout.Mode);
        }

        LayoutMetricsChanged?.Invoke();
        StateVisualChanged?.Invoke();
    }

    public void TickUpdate(float width, float height)
    {
        if (_disposed || State == null || Renderer == null)
            return;

        float w = Math.Max(width, 1f);
        float h = Math.Max(height, 1f);

        lock (_renderLock)
        {
            try
            {
                Renderer.CalculateOverallSize(State.Layout.Mode);
                Invalidator.Restart();
                Renderer.Update(Invalidator, State, w, h, State.Layout.Mode);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }
    }

    public void RenderOnly(Graphics g, float width, float height)
    {
        if (_disposed || State == null || Renderer == null || width <= 1 || height <= 1)
            return;

        lock (_renderLock)
        {
            try
            {
                Renderer.CalculateOverallSize(State.Layout.Mode);

                // Draw background
                DrawBackground(g, width, height);

                // Configure quality hints from LayoutSettings
                g.SmoothingMode = State.LayoutSettings.AntiAliasing
                    ? System.Drawing.Drawing2D.SmoothingMode.AntiAlias
                    : System.Drawing.Drawing2D.SmoothingMode.Default;
                g.TextRenderingHint = State.LayoutSettings.AntiAliasing
                    ? System.Drawing.Text.TextRenderingHint.AntiAlias
                    : System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;

                // Match upstream TimerForm.PaintForm uniform scaling exactly
                var savedTransform = g.Transform;
                float overall = Math.Max(Renderer.OverallSize, 1f);
                float scaleFactor = State.Layout.Mode == LayoutMode.Vertical
                    ? height / overall
                    : width / overall;

                g.ScaleTransform(scaleFactor, scaleFactor);
                float transformedWidth = State.Layout.Mode == LayoutMode.Vertical ? width / scaleFactor : width;
                float transformedHeight = State.Layout.Mode == LayoutMode.Horizontal ? height / scaleFactor : height;

                using var clipRegion = new Region(new RectangleF(0, 0, width, height));
                Renderer.Render(g, State, transformedWidth, transformedHeight, State.Layout.Mode, clipRegion);
                g.Transform = savedTransform;
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }
    }

    public void TickAndRender(Graphics g, float width, float height)
    {
        TickUpdate(width, height);
        RenderOnly(g, width, height);
    }

    public void PublishOverlayFrame(float width, float height, float renderScaling = 1f)
    {
        if (_disposed) return;
        _overlayPublisher.PublishIfNeeded(this, width, height, renderScaling);
    }

    private void DrawBackground(Graphics g, float width, float height)
    {
        var s = State.LayoutSettings;
        var rect = new RectangleF(0, 0, width, height);

        // Upstream TimerForm always has an opaque dark Form.BackColor base underneath layout background
        g.Clear(Color.FromArgb(255, 15, 15, 15));

        switch (s.BackgroundType)
        {
            case BackgroundType.SolidColor:
                if (s.BackgroundColor.A > 0)
                {
                    using var b = new SolidBrush(s.BackgroundColor);
                    g.FillRectangle(b, rect);
                }
                break;

            case BackgroundType.VerticalGradient:
                if (s.BackgroundColor.A > 0 || s.BackgroundColor2.A > 0)
                {
                    using var b = new System.Drawing.Drawing2D.LinearGradientBrush(rect, s.BackgroundColor, s.BackgroundColor2, System.Drawing.Drawing2D.LinearGradientMode.Vertical);
                    g.FillRectangle(b, rect);
                }
                break;

            case BackgroundType.HorizontalGradient:
                if (s.BackgroundColor.A > 0 || s.BackgroundColor2.A > 0)
                {
                    using var b = new System.Drawing.Drawing2D.LinearGradientBrush(rect, s.BackgroundColor, s.BackgroundColor2, System.Drawing.Drawing2D.LinearGradientMode.Horizontal);
                    g.FillRectangle(b, rect);
                }
                break;

            case BackgroundType.Image when s.BackgroundImage != null:
                g.DrawImage(s.BackgroundImage, rect);
                break;
        }
    }

    public Image CaptureScreenshot()
    {
        int w = Math.Max(200, (int)State.Layout.VerticalWidth);
        int h = Math.Max(200, (int)State.Layout.VerticalHeight);
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        TickAndRender(g, w, h);
        return bmp;
    }

    public void RegisterHotkeys()
    {
        if (Hook == null || State == null) return;
        State.Settings.UnregisterAllHotkeys(Hook);

        if (State.Settings.HotkeyProfiles.TryGetValue(State.CurrentHotkeyProfile, out var profile))
        {
            Hook.AllowGamepads = profile.AllowGamepadsAsHotkeys;
            if (profile.GlobalHotkeysEnabled)
            {
                State.Settings.RegisterHotkeys(Hook, State.CurrentHotkeyProfile);
            }
            else if (profile.ToggleGlobalHotkeys != null)
            {
                Hook.RegisterHotKey(profile.ToggleGlobalHotkeys);
            }
        }
    }

    private void Hook_KeyOrButtonPressed(object sender, KeyOrButton e)
    {
        Dispatcher.UIThread.Post(() => HandleKeyOrButton(e));
    }

    public void HandleKeyOrButton(KeyOrButton e)
    {
        if (State == null || e == null) return;
        if (!State.Settings.HotkeyProfiles.TryGetValue(State.CurrentHotkeyProfile, out var profile))
            return;

        if (profile.ToggleGlobalHotkeys == e)
        {
            profile.GlobalHotkeysEnabled = !profile.GlobalHotkeysEnabled;
            RegisterHotkeys();
            StateVisualChanged?.Invoke();
            return;
        }

        if (!profile.GlobalHotkeysEnabled && !HostForm.Focused)
        {
            return;
        }

        ITimerModel timer = profile.DoubleTapPrevention ? DoubleTapPrevention : TimerModel;

        if (profile.SplitKey == e)
        {
            if (State.CurrentPhase == TimerPhase.NotRunning) timer.Start();
            else if (State.CurrentPhase == TimerPhase.Running) timer.Split();
            else if (State.CurrentPhase == TimerPhase.Paused) timer.Pause();
        }
        else if (profile.ResetKey == e)
        {
            timer.Reset();
        }
        else if (profile.SkipKey == e)
        {
            timer.SkipSplit();
        }
        else if (profile.UndoKey == e)
        {
            timer.UndoSplit();
        }
        else if (profile.PauseKey == e)
        {
            timer.Pause();
        }
        else if (profile.SwitchComparisonPrevious == e)
        {
            timer.SwitchComparisonPrevious();
        }
        else if (profile.SwitchComparisonNext == e)
        {
            timer.SwitchComparisonNext();
        }

        StateVisualChanged?.Invoke();
    }

    private List<RaceProviderAPI> _raceProviders;

    /// <summary>Upstream TimerForm.UpdateRaceProviderIntegration: the enabled race providers (racetime.gg).</summary>
    public IReadOnlyList<RaceProviderAPI> RaceProviders
    {
        get
        {
            if (_raceProviders == null)
            {
                _raceProviders = [];
                foreach (var pair in ComponentManager.RaceProviderFactories)
                {
                    try
                    {
                        RaceProviderSettings providerSettings = State.Settings.RaceProvider.FirstOrDefault(x => x.Name == pair.Key);
                        if (providerSettings is { Enabled: false }) continue;
                        _raceProviders.Add(pair.Value.Create(TimerModel, providerSettings));
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex);
                    }
                }
            }
            return _raceProviders;
        }
    }

    public bool OpenRunFromFile(string path)
    {
        path = LinuxPaths.FromWindowsPath(path);   // recent entries written by LiveSplit.exe under Wine
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        if (!ConfirmSaveSplitsIfChanged()) return false;
        try
        {
            UpdateStateFromSplitsPath(path);
            using var fs = File.OpenRead(path);
            var run = new StandardFormatsRunFactory(fs, path).Create(new StandardComparisonGeneratorsFactory());
            SetRun(run);
            State.Settings.AddToRecentSplits(path, run, State.CurrentTimingMethod, State.CurrentHotkeyProfile);
            SaveSettings();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show($"Failed to open splits file:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    public void RegenerateComparisons()
    {
        if (State?.Run == null || State.Settings == null)
            return;

        foreach (IComparisonGenerator generator in State.Run.ComparisonGenerators)
        {
            try
            {
                generator.Generate(State.Settings);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
            }
        }
    }

    public void SwitchComparisonGenerators()
    {
        if (State?.Run == null || State.Settings == null)
            return;

        IEnumerable<IComparisonGenerator> allGenerators = new StandardComparisonGeneratorsFactory().GetAllGenerators(State.Run);
        foreach (IComparisonGenerator generator in allGenerators)
        {
            IComparisonGenerator existing = State.Run.ComparisonGenerators.FirstOrDefault(x => x.Name == generator.Name);
            if (existing != null)
            {
                State.Run.ComparisonGenerators.Remove(existing);
            }

            if (State.Settings.ComparisonGeneratorStates != null
                && State.Settings.ComparisonGeneratorStates.TryGetValue(generator.Name, out bool enabled)
                && enabled)
            {
                State.Run.ComparisonGenerators.Add(generator);
            }
        }

        if (!State.Run.Comparisons.Contains(State.CurrentComparison))
        {
            State.CurrentComparison = Run.PersonalBestComparisonName;
        }

        RegenerateComparisons();
    }

    public void SetRun(IRun run)
    {
        if (run == null) return;
        run.FixSplits();
        State.Run?.AutoSplitter?.Deactivate();
        State.Run = run;
        State.CurrentPhase = TimerPhase.NotRunning;
        State.CurrentSplitIndex = -1;
        SwitchComparisonGenerators();
        ResolveAutoSplitterForRun(run, allowAutoActivate: true);
        RefreshRendererComponents();
    }

    /// <summary>
    /// Resolves <see cref="IRun.AutoSplitter"/> from <see cref="AutoSplitterFactory"/> for the given run's GameName,
    /// matching upstream TimerForm.CreateAutoSplitter / RunEditorDialog behavior.
    /// </summary>
    public void ResolveAutoSplitterForRun(IRun run, bool allowAutoActivate = false)
    {
        if (run == null || !AutoSplitterFactory.Instance.IsInitialized)
            return;

        string gameKey = (run.GameName ?? string.Empty).Trim().ToLowerInvariant();
        bool alreadyMatches = run.AutoSplitter != null
            && !string.IsNullOrEmpty(gameKey)
            && run.AutoSplitter.Games != null
            && run.AutoSplitter.Games.Any(g => string.Equals(g, gameKey, StringComparison.OrdinalIgnoreCase));

        if (!alreadyMatches)
        {
            if (run.IsAutoSplitterActive())
            {
                run.AutoSplitter.Deactivate();
            }
            run.AutoSplitter = AutoSplitterFactory.Instance.Create(run.GameName);
        }

        if (allowAutoActivate
            && run.AutoSplitter != null
            && !run.IsAutoSplitterActive()
            && !string.IsNullOrWhiteSpace(run.GameName))
        {
            bool inActiveList = State?.Settings?.ActiveAutoSplitters != null
                && State.Settings.ActiveAutoSplitters.Any(g => string.Equals(g, run.GameName, StringComparison.OrdinalIgnoreCase));
            bool explicitlyOff = _explicitlyDeactivatedGames.Contains(run.GameName.Trim());
            bool hasSavedAutoSplitterSettings = run.AutoSplitterSettings is { ChildNodes.Count: > 0 };
            bool autoActivateLinuxReady = AutoActivateAutoSplitters && !explicitlyOff
                && (run.AutoSplitter.IsLinuxAutoActivatable || hasSavedAutoSplitterSettings);

            if (inActiveList || autoActivateLinuxReady)
            {
                Log.Info($"Auto-activating auto-splitter for '{run.GameName}' (inActiveList={inActiveList}, savedSettings={hasSavedAutoSplitterSettings}, linuxReady={run.AutoSplitter.IsLinuxAutoActivatable})");
                ActivateRunAutoSplitter(run, preferWasm: false, persistSetting: !inActiveList);
            }
        }

        RefreshRendererComponents();
        AutoSplitterChanged?.Invoke();
    }

    public bool ActivateRunAutoSplitter(IRun run = null, bool preferWasm = false, bool persistSetting = true)
    {
        run ??= State?.Run;
        if (run?.AutoSplitter == null || State == null) return false;

        if (!string.IsNullOrWhiteSpace(run.GameName))
        {
            _explicitlyDeactivatedGames.Remove(run.GameName.Trim());
        }

        if (run.IsAutoSplitterActive())
        {
            run.AutoSplitter.Deactivate();
        }

        if (preferWasm && !string.IsNullOrWhiteSpace(run.AutoSplitter.AutoSplittingRuntime?.URL))
        {
            run.AutoSplitter.ActivateAutoSplittingRuntime(State);
        }
        else
        {
            run.AutoSplitter.Activate(State);
        }

        if (run.IsAutoSplitterActive())
        {
            ApplyRunAutoSplitterSettings(run);

            if (persistSetting && !string.IsNullOrWhiteSpace(run.GameName))
            {
                if (!State.Settings.ActiveAutoSplitters.Any(g => string.Equals(g, run.GameName, StringComparison.OrdinalIgnoreCase)))
                {
                    State.Settings.ActiveAutoSplitters.Add(run.GameName);
                }
                SaveSettings();
            }

            RefreshRendererComponents();
            AutoSplitterChanged?.Invoke();
            return true;
        }

        AutoSplitterChanged?.Invoke();
        return false;
    }

    public void DeactivateRunAutoSplitter(IRun run = null, bool persistSetting = true)
    {
        run ??= State?.Run;
        if (run == null) return;

        if (run.IsAutoSplitterActive())
        {
            // Snapshot current component settings into run.AutoSplitterSettings before disposing
            try
            {
                var doc = new XmlDocument();
                XmlElement el = doc.CreateElement("AutoSplitterSettings");
                el.InnerXml = run.AutoSplitter.Component.GetSettings(doc).InnerXml;
                el.SetAttribute("gameName", run.GameName ?? string.Empty);
                run.AutoSplitterSettings = el;
            }
            catch { }

            run.AutoSplitter.Deactivate();
        }

        if (persistSetting && State?.Settings?.ActiveAutoSplitters != null && !string.IsNullOrWhiteSpace(run.GameName))
        {
            _explicitlyDeactivatedGames.Add(run.GameName.Trim());
            for (int i = State.Settings.ActiveAutoSplitters.Count - 1; i >= 0; i--)
            {
                if (string.Equals(State.Settings.ActiveAutoSplitters[i], run.GameName, StringComparison.OrdinalIgnoreCase))
                {
                    State.Settings.ActiveAutoSplitters.RemoveAt(i);
                }
            }
            SaveSettings();
        }

        RefreshRendererComponents();
        AutoSplitterChanged?.Invoke();
    }

    private static void ApplyRunAutoSplitterSettings(IRun run)
    {
        if (run?.AutoSplitter?.Component == null || run.AutoSplitterSettings == null)
            return;

        try
        {
            string savedGame = run.AutoSplitterSettings.GetAttribute("gameName");
            if (string.IsNullOrEmpty(savedGame) || string.Equals(savedGame, run.GameName, StringComparison.OrdinalIgnoreCase))
            {
                if (run.AutoSplitterSettings.ChildNodes.Count > 0)
                {
                    run.AutoSplitter.Component.SetSettings(run.AutoSplitterSettings);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not apply saved AutoSplitterSettings to '{run.AutoSplitter.Component.ComponentName}': {ex.Message}");
        }
    }

    public bool SaveSplits(bool silent = false)
    {
        if (string.IsNullOrEmpty(State.Run.FilePath))
        {
            if (silent) return false;
            return SaveSplitsAs();
        }

        return WriteSplits(State.Run.FilePath, silent);
    }

    public bool SaveSplitsAs()
    {
        string suggested = string.Join(" - ", new[] { State.Run.GameName, State.Run.CategoryName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var (res, path) = LinuxUiBridge.ShowSaveFileDialog(L10n.T("Save Splits As..."), "LiveSplit Splits (*.lss)|*.lss",
            (string.IsNullOrEmpty(suggested) ? "Splits" : suggested) + ".lss");
        if (res != DialogResult.OK || string.IsNullOrEmpty(path)) return false;
        if (!path.EndsWith(".lss", StringComparison.OrdinalIgnoreCase)) path += ".lss";
        return WriteSplits(path, silent: false);
    }

    /// <summary>
    /// Mirrors upstream TimerForm.SaveSplits: while an attempt is in progress or finished-but-not-reset, the times of that
    /// attempt (new PB, gold segments, attempt history) only reach the run on Reset. So we save a reset copy of the state,
    /// otherwise pressing "Save Splits" right after finishing a run would write the file without the new PB.
    /// </summary>
    private bool WriteSplits(string path, bool silent)
    {
        try
        {
            State.Run.FixSplits();

            IRun runToSave = State.Run;
            if (State.CurrentPhase != TimerPhase.NotRunning)
            {
                DialogResult result = DialogResult.No;
                TimingMethod method = State.CurrentTimingMethod;
                bool slowerThanPb = State.CurrentPhase == TimerPhase.Ended
                    && State.Run[^1].PersonalBestSplitTime[method] != null
                    && State.Run[^1].SplitTime[method] >= State.Run[^1].PersonalBestSplitTime[method];
                if (!silent && (slowerThanPb || State.CurrentPhase is TimerPhase.Running or TimerPhase.Paused))
                {
                    result = MessageBox.Show(
                        L10n.T("This run did not beat your current splits. Would you like to save this run as a Personal Best?"),
                        L10n.T("Save as Personal Best?"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (result == DialogResult.Cancel) return false;
                }

                if (result == DialogResult.Yes)
                {
                    TimerModel.ResetAndSetAttemptAsPB();
                    runToSave = State.Run;
                }
                else
                {
                    var stateCopy = (LiveSplitState)State.Clone();
                    new LiveSplit.Model.TimerModel { CurrentState = stateCopy }.Reset();
                    runToSave = stateCopy.Run;
                }
            }

            // Serialize fully before touching the file so a failure never leaves a truncated .lss behind.
            using var buffer = new MemoryStream();
            new XMLRunSaver().Save(runToSave, buffer);
            File.WriteAllBytes(path, buffer.ToArray());

            State.Run.FilePath = path;
            State.Run.HasChanged = false;
            State.Settings.AddToRecentSplits(path, State.Run, State.CurrentTimingMethod, State.CurrentHotkeyProfile);
            SaveSettings();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (!silent) MessageBox.Show($"Failed to save splits:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>Upstream "Your splits have been updated but not yet saved" prompt. Returns false if the user cancelled.</summary>
    public bool ConfirmSaveSplitsIfChanged()
    {
        if (State?.Run == null || !State.Run.HasChanged) return true;
        DialogResult result = MessageBox.Show(
            L10n.T("Your splits have been updated but not yet saved.\nDo you want to save your splits now?"),
            L10n.T("Save Splits?"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (result == DialogResult.Yes) return SaveSplits(false);
        return result == DialogResult.No;
    }

    /// <summary>Upstream "Your layout has been updated but not yet saved" prompt. Returns false if the user cancelled.</summary>
    public bool ConfirmSaveLayoutIfChanged()
    {
        if (State?.Layout == null || !State.Layout.HasChanged) return true;
        DialogResult result = MessageBox.Show(
            L10n.T("Your layout has been updated but not yet saved.\nDo you want to save your layout now?"),
            L10n.T("Save Layout?"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (result == DialogResult.Yes) return SaveLayout(false);
        return result == DialogResult.No;
    }

    private static readonly System.Net.Http.HttpClient UrlClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Upstream "Open Splits → From URL..." (URLRunImporter): the splits are not saved anywhere yet.</summary>
    public async Task<bool> OpenRunFromUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        IRun run;
        try
        {
            byte[] data = await UrlClient.GetByteArrayAsync(new Uri(url.Trim())).ConfigureAwait(true);
            try
            {
                using var stream = new MemoryStream(data);
                run = new StandardFormatsRunFactory(stream, "").Create(new StandardComparisonGeneratorsFactory());
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                MessageBox.Show(L10n.T("The selected file was not recognized as a splits file."), L10n.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(L10n.T("The splits file couldn't be downloaded."), L10n.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        if (!ConfirmSaveSplitsIfChanged()) return false;
        run.HasChanged = true;
        SetRun(run);
        State.CallRunManuallyModified();
        return true;
    }

    /// <summary>Upstream "Open Layout → From URL..." (ge.tt share links resolve to the file itself).</summary>
    public async Task<bool> OpenLayoutFromUrlAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        try
        {
            var uri = new Uri(url.Trim());
            if (uri.Host.Equals("ge.tt", StringComparison.OrdinalIgnoreCase)
                && uri.LocalPath.Length > 0 && !uri.LocalPath[1..].Contains('/'))
            {
                uri = new Uri($"http://ge.tt/api/1/files{uri.LocalPath}/0/blob?download");
            }

            byte[] data = await UrlClient.GetByteArrayAsync(uri).ConfigureAwait(true);
            ILayout layout;
            try
            {
                using var stream = new MemoryStream(data);
                layout = new XMLLayoutFactory(stream).Create(State);
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                MessageBox.Show(L10n.T("The selected file was not recognized as a layout file. (") + ex.Message + ")", L10n.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }

            if (!ConfirmSaveLayoutIfChanged()) return false;
            layout.HasChanged = true;
            SetLayout(layout);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(L10n.T("The layout file couldn't be downloaded."), L10n.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>Upstream TimerOnlyLayoutFactory: one Timer component, 252×50.</summary>
    private ILayout CreateTimerOnlyLayout(ILayout current = null)
    {
        var layout = new Layout
        {
            Settings = current?.Settings ?? new StandardLayoutSettingsFactory().Create(),
            Mode = current?.Mode ?? LayoutMode.Vertical,
            VerticalWidth = 252,
            VerticalHeight = 50,
            HorizontalWidth = 252,
            HorizontalHeight = 50,
            X = current?.X ?? 100,
            Y = current?.Y ?? 100,
        };
        layout.LayoutComponents.Add(new LayoutComponent("LiveSplit.Timer.dll", null));
        return layout;
    }

    /// <summary>Upstream StandardRunFactory: no game, no category, one unnamed segment.</summary>
    private static IRun CreateEmptyRun()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "", CategoryName = "" };
        run.AddSegment("");
        return run;
    }

    private bool IsTimerOnlyLayout =>
        State.Layout != null
        && State.Layout.LayoutComponents.Count == 1
        && string.Equals(Path.GetFileName(State.Layout.LayoutComponents[0].Path), "LiveSplit.Timer.dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>Upstream "Close Splits": empty splits and the timer-only layout; the next start opens them too.</summary>
    public void CloseSplits()
    {
        bool needToChangeLayout = !IsTimerOnlyLayout;
        if (!ConfirmSaveSplitsIfChanged()) return;
        if (needToChangeLayout && !ConfirmSaveLayoutIfChanged()) return;

        if (!string.IsNullOrEmpty(State.Run?.FilePath))
            State.Settings.AddToRecentSplits(State.Run.FilePath, State.Run, State.CurrentTimingMethod, State.CurrentHotkeyProfile);

        TimerModel.Reset();
        SetRun(CreateEmptyRun());
        State.Settings.AddToRecentSplits("", null, TimingMethod.RealTime, State.CurrentHotkeyProfile);

        if (needToChangeLayout)
        {
            SetLayout(CreateTimerOnlyLayout(State.Layout));
            State.Settings.AddToRecentLayouts("");
        }
        SaveSettings();
    }

    /// <summary>Upstream "Edit History": keeps only the recent splits files still in <paramref name="paths"/>.</summary>
    public void SetRecentSplitsHistory(IEnumerable<string> paths)
    {
        var keep = new HashSet<string>(paths);
        State.Settings.RecentSplits = [.. State.Settings.RecentSplits.Where(x => string.IsNullOrEmpty(x.Path) || keep.Contains(x.Path))];
        SaveSettings();
    }

    /// <summary>Upstream "Edit History" for layouts.</summary>
    public void SetRecentLayoutsHistory(IEnumerable<string> paths)
    {
        var keep = new HashSet<string>(paths);
        State.Settings.RecentLayouts = [.. State.Settings.RecentLayouts.Where(x => string.IsNullOrEmpty(x) || keep.Contains(x))];
        SaveSettings();
    }

    public bool OpenLayoutFromFile(string path)
    {
        path = LinuxPaths.FromWindowsPath(path);   // recent entries written by LiveSplit.exe under Wine
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            using var fs = File.OpenRead(path);
            var layout = new XMLLayoutFactory(fs).Create(State);
            layout.FilePath = path;
            SetLayout(layout);
            State.Settings.AddToRecentLayouts(path);
            SaveSettings();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show($"Failed to open layout file:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    public void SetLayout(ILayout layout)
    {
        if (layout == null) return;
        if (State.Layout != null)
        {
            foreach (var c in State.Layout.Components)
            {
                try { c?.Dispose(); } catch { }
            }
        }
        State.Layout = layout;
        State.LayoutSettings = layout.Settings;
        RefreshRendererComponents();
        LayoutReplaced?.Invoke();
    }

    public bool SaveLayout(bool silent = false)
    {
        if (string.IsNullOrEmpty(State.Layout.FilePath))
        {
            if (silent) return false;
            var (res, path) = LinuxUiBridge.ShowSaveFileDialog("Save Layout", "LiveSplit Layout (*.lsl)|*.lsl", "layout.lsl");
            if (res != DialogResult.OK || string.IsNullOrEmpty(path)) return false;
            State.Layout.FilePath = path.EndsWith(".lsl", StringComparison.OrdinalIgnoreCase) ? path : path + ".lsl";
        }

        try
        {
            using var fs = File.Create(State.Layout.FilePath);
            new XMLLayoutSaver().Save(State.Layout, fs);
            State.Layout.HasChanged = false;
            State.Settings.AddToRecentLayouts(State.Layout.FilePath);
            SaveSettings();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (!silent) MessageBox.Show($"Failed to save layout:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    /// <summary>
    /// Loads a local .asl (ScriptableAutoSplit), .wasm (AutoSplittingRuntime), or .dll component auto-splitter directly!
    /// Works seamlessly for both native Linux and Proton/Wine games.
    /// </summary>
    public bool LoadLocalAutoSplitter(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
            return false;

        try
        {
            UnloadLocalAutoSplitter();

            string ext = Path.GetExtension(scriptPath).ToLowerInvariant();
            IComponent comp;
            string runtimeDesc;

            if (ext == ".dll")
            {
                string fileName = Path.GetFileName(scriptPath);
                if (string.Equals(fileName, "LiveSplit.SourceSplit.dll", StringComparison.OrdinalIgnoreCase)
                    && ComponentManager.ComponentFactories.TryGetValue(AutoSplitter.NativeSourceSplitComponentDll, out var nativeSourceSplit))
                {
                    comp = nativeSourceSplit.Create(State);
                    runtimeDesc = AutoSplitter.NativeSourceSplitComponentDll;
                }
                else if (string.Equals(fileName, "LiveSplit.BunnySplit.dll", StringComparison.OrdinalIgnoreCase)
                    && ComponentManager.ComponentFactories.TryGetValue(AutoSplitter.NativeBunnySplitComponentDll, out var nativeBunnySplit))
                {
                    comp = nativeBunnySplit.Create(State);
                    runtimeDesc = AutoSplitter.NativeBunnySplitComponentDll;
                }
                else
                {
                    IComponentFactory dllFactory = ComponentManager.LoadFactory<IComponentFactory>(scriptPath);
                    if (dllFactory == null)
                    {
                        MessageBox.Show($"Component '{fileName}' does not expose a compatible LiveSplit IComponentFactory.", "Auto-Splitter Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return false;
                    }
                    ComponentManager.ComponentFactories[fileName] = dllFactory;
                    comp = dllFactory.Create(State);
                    runtimeDesc = fileName;
                }

                if (State?.Run?.AutoSplitterSettings is { ChildNodes.Count: > 0 })
                {
                    try { comp.SetSettings(State.Run.AutoSplitterSettings); } catch { }
                }
            }
            else
            {
                string factoryDll = ext == ".wasm"
                    ? "LiveSplit.AutoSplittingRuntime.dll"
                    : "LiveSplit.ScriptableAutoSplit.dll";

                if (!ComponentManager.ComponentFactories.TryGetValue(factoryDll, out var factory))
                {
                    MessageBox.Show($"Auto-splitter runtime '{factoryDll}' was not found in Components/.", "Auto-Splitter Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }

                comp = ((dynamic)factory).Create(State, scriptPath);
                runtimeDesc = factoryDll;
            }

            ActiveLocalAutoSplitter = comp;
            ActiveLocalAutoSplitterPath = scriptPath;
            RefreshRendererComponents();
            AutoSplitterChanged?.Invoke();
            Log.Info($"Activated local auto-splitter: {scriptPath} via {runtimeDesc}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show($"Failed to load auto-splitter '{Path.GetFileName(scriptPath)}':\n{ex.Message}", "Auto-Splitter Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    public void UnloadLocalAutoSplitter()
    {
        if (ActiveLocalAutoSplitter != null)
        {
            try { ActiveLocalAutoSplitter.Dispose(); } catch { }
            ActiveLocalAutoSplitter = null;
            ActiveLocalAutoSplitterPath = null;
            RefreshRendererComponents();
            AutoSplitterChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _overlayPublisher.Dispose(); } catch { }
        try { SaveSettings(); } catch { }
        try { Server?.StopAll(); } catch { }
        try { UnloadLocalAutoSplitter(); } catch { }
        try { State?.Run?.AutoSplitter?.Deactivate(); } catch { }
        try { LinuxInputManager.Instance.Dispose(); } catch { }
        if (State?.Layout != null)
        {
            foreach (var c in State.Layout.Components)
            {
                try { c?.Dispose(); } catch { }
            }
        }
    }
}
