using LiveSplit.Linux.Native.Process;
using LiveSplit.Model;
using LiveSplit.Options;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.Linq;

namespace LiveSplit.ASL;

public class ASLScript
{
    public class Methods : IEnumerable<ASLMethod>
    {
        private static readonly ASLMethod no_op = new("");

        public ASLMethod startup = no_op;
        public ASLMethod shutdown = no_op;
        public ASLMethod init = no_op;
        public ASLMethod exit = no_op;
        public ASLMethod update = no_op;
        public ASLMethod start = no_op;
        public ASLMethod split = no_op;
        public ASLMethod reset = no_op;
        public ASLMethod isLoading = no_op;
        public ASLMethod gameTime = no_op;
        public ASLMethod onStart = no_op;
        public ASLMethod onSplit = no_op;
        public ASLMethod onReset = no_op;

        public ASLMethod[] GetMethods() =>
        [
            startup, shutdown, init, exit, update, start, split, reset,
            isLoading, gameTime, onStart, onSplit, onReset
        ];

        public IEnumerator<ASLMethod> GetEnumerator() => ((IEnumerable<ASLMethod>)GetMethods()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetMethods().GetEnumerator();
    }

    public event EventHandler<double> RefreshRateChanged;
    public event EventHandler<string> GameVersionChanged;

    public string GameVersion
    {
        get;
        set
        {
            if (value != field) GameVersionChanged?.Invoke(this, value);
            field = value;
        }
    } = string.Empty;

    public double RefreshRate
    {
        get;
        set
        {
            if (Math.Abs(value - field) > 0.01) RefreshRateChanged?.Invoke(this, value);
            field = value;
        }
    } = 1000 / 15d;

    public ASLState State { get; private set; }
    public ASLState OldState { get; private set; }
    public ExpandoObject Vars { get; }

    private readonly bool _uses_game_time;
    private bool _init_completed;
    private readonly ASLSettings _settings;
    private Process _game;
    private string _matchedStateKey;
    private TimerModel _timer;
    private readonly Dictionary<string, List<ASLState>> _states;
    private readonly Methods _methods;
    private DateTime _lastScanTime = DateTime.MinValue;

    public ASLScript(Methods methods, Dictionary<string, List<ASLState>> states)
    {
        _methods = methods;
        _states = states;

        _settings = new ASLSettings();
        Vars = new ExpandoObject();

        if (!_methods.start.IsEmpty) _settings.AddBasicSetting("start");
        if (!_methods.split.IsEmpty) _settings.AddBasicSetting("split");
        if (!_methods.reset.IsEmpty) _settings.AddBasicSetting("reset");

        _uses_game_time = !_methods.isLoading.IsEmpty || !_methods.gameTime.IsEmpty;
    }

    public void Update(LiveSplitState state)
    {
        if (_game == null)
        {
            _timer ??= new TimerModel() { CurrentState = state };
            TryConnect(state);
        }
        else if (_game.HasExited)
        {
            DoExit(state);
        }
        else
        {
            if (!_init_completed) DoInit(state);
            else DoUpdate(state);
        }
    }

    public ASLSettings RunStartup(LiveSplitState state)
    {
        Debug("Running startup");
        RunNoProcessMethod(_methods.startup, state, true);

        if (!_methods.onStart.IsEmpty) state.OnStart += RunOnStart;
        if (!_methods.onSplit.IsEmpty) state.OnSplit += RunOnSplit;
        if (!_methods.onReset.IsEmpty) state.OnReset += RunOnReset;

        return _settings;
    }

    private void RunOnStart(object sender, EventArgs e) => RunMethod(_methods.onStart, (LiveSplitState)sender);
    private void RunOnSplit(object sender, EventArgs e) => RunMethod(_methods.onSplit, (LiveSplitState)sender);
    private void RunOnReset(object sender, TimerPhase e) => RunMethod(_methods.onReset, (LiveSplitState)sender);

    public void RunShutdown(LiveSplitState state)
    {
        Debug("Running shutdown");

        if (!_methods.onStart.IsEmpty) state.OnStart -= RunOnStart;
        if (!_methods.onSplit.IsEmpty) state.OnSplit -= RunOnSplit;
        if (!_methods.onReset.IsEmpty) state.OnReset -= RunOnReset;

        RunMethod(_methods.shutdown, state);
    }

    private void TryConnect(LiveSplitState state)
    {
        // Throttle /proc scanning while disconnected so idle CPU usage stays minimal
        if ((DateTime.UtcNow - _lastScanTime).TotalMilliseconds < 250)
        {
            return;
        }
        _lastScanTime = DateTime.UtcNow;

        _game = null;
        _matchedStateKey = null;

        // Uses LinuxProcessDiscovery so BOTH native Linux ELF games and Proton/Wine .exe games match seamlessly!
        var stateProcess = _states.Keys.Select(processName => new
        {
            Key = processName,
            State = _states[processName].FirstOrDefault(s => s.GameVersion == "") ?? _states[processName].First(),
            Process = LinuxProcessDiscovery.FindProcessesByName(processName).FirstOrDefault(x => !x.HasExited)
        }).FirstOrDefault(x => x.Process != null);

        if (stateProcess == null)
        {
            return;
        }

        _init_completed = false;
        _game = stateProcess.Process;
        _matchedStateKey = stateProcess.Key;
        State = stateProcess.State;

        var procInfo = LinuxProcessDiscovery.InspectProcess(_game.Id);
        string procDesc = procInfo != null ? $"{procInfo.DisplayName} (PID {_game.Id})" : $"{_game.ProcessName} (PID {_game.Id})";

        if (State.GameVersion == "")
            Debug("Connected to game: {0} (using default state descriptor)", procDesc);
        else
            Debug("Connected to game: {0} (state descriptor for version '{1}' chosen as default)", procDesc, State.GameVersion);

        DoInit(state);
    }

    private void DoInit(LiveSplitState state)
    {
        Debug("Initializing");

        State.RefreshValues(_game);
        OldState = State;
        GameVersion = string.Empty;

        string ver = string.Empty;
        RunMethod(_methods.init, state, ref ver);

        if (ver != GameVersion)
        {
            GameVersion = ver;

            // Match by the actual state key we connected with (safe even when Linux comm is truncated to 15 chars!)
            ASLState versionState = null;
            if (!string.IsNullOrEmpty(_matchedStateKey) && _states.TryGetValue(_matchedStateKey, out var stateList))
            {
                versionState = stateList.FirstOrDefault(s => s.GameVersion == ver);
            }
            else
            {
                versionState = _states
                    .Where(kv => string.Equals(kv.Key, _game.ProcessName, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(kv => kv.Value)
                    .FirstOrDefault(s => s.GameVersion == ver);
            }

            if (versionState != null)
            {
                if (versionState != State)
                {
                    State = versionState;
                    State.RefreshValues(_game);
                    OldState = State;
                    Debug($"Switched to state descriptor for version '{GameVersion}'");
                }
            }
            else
            {
                Debug($"No state descriptor for version '{GameVersion}' (will keep using default one)");
            }
        }

        _init_completed = true;
        Debug("Init completed, running main methods");
    }

    private void DoExit(LiveSplitState state)
    {
        Debug("Running exit");
        _game = null;
        _matchedStateKey = null;
        RunNoProcessMethod(_methods.exit, state);
    }

    private void DoUpdate(LiveSplitState state)
    {
        OldState = State.RefreshValues(_game);

        if (!(RunMethod(_methods.update, state) ?? true))
            return;

        if (state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused)
        {
            if (_uses_game_time && !state.IsGameTimeInitialized)
                _timer.InitializeGameTime();

            dynamic isPaused = RunMethod(_methods.isLoading, state);
            if (isPaused != null) state.IsGameTimePaused = isPaused;

            dynamic gameTime = RunMethod(_methods.gameTime, state);
            if (gameTime != null) state.SetGameTime(gameTime);

            if (RunMethod(_methods.reset, state) ?? false)
            {
                if (_settings.GetBasicSettingValue("reset")) _timer.Reset();
            }
            else if (RunMethod(_methods.split, state) ?? false)
            {
                if (_settings.GetBasicSettingValue("split")) _timer.Split();
            }
        }

        if (state.CurrentPhase == TimerPhase.NotRunning)
        {
            if (RunMethod(_methods.start, state) ?? false)
            {
                if (_settings.GetBasicSettingValue("start")) _timer.Start();
            }
        }
    }

    private dynamic RunMethod(ASLMethod method, LiveSplitState state, ref string version)
    {
        double refreshRate = RefreshRate;
        dynamic result = method.Call(state, Vars, ref version, ref refreshRate, _settings.Reader,
            OldState?.Data, State?.Data, _game);
        RefreshRate = refreshRate;
        return result;
    }

    private dynamic RunMethod(ASLMethod method, LiveSplitState state)
    {
        string version = GameVersion;
        return RunMethod(method, state, ref version);
    }

    private void RunNoProcessMethod(ASLMethod method, LiveSplitState state, bool isStartup = false)
    {
        double refreshRate = RefreshRate;
        string version = GameVersion;
        method.Call(state, Vars, ref version, ref refreshRate,
            isStartup ? _settings.Builder : (object)_settings.Reader);
        RefreshRate = refreshRate;
    }

    private void Debug(string output, params object[] args)
    {
        Log.Info(string.Format("[ASL/{1}] {0}",
            args.Length > 0 ? string.Format(output, args) : output,
            GetHashCode()));
    }
}
