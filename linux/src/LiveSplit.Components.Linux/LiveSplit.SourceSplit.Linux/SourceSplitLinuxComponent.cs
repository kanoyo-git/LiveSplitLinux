using LiveSplit.Linux.Native.Process;
using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Xml;

namespace LiveSplit.SourceSplit.Linux;

/// <summary>
/// Mirrors upstream SourceSplit's per-session tick accounting (Session.cs):
/// TotalTicks = ActiveTicks + PausedTicks + OffsetTicks - StartTick.
/// </summary>
public sealed class SourceSplitSession
{
    public string MapName { get; }
    public float TickRate { get; }
    public long ActiveTicks { get; set; }
    public long PausedTicks { get; set; }
    public long OffsetTicks { get; set; }
    public long StartTick { get; set; }
    public bool Ended { get; set; }

    public long TotalTicks => ActiveTicks + PausedTicks + OffsetTicks - StartTick;

    public SourceSplitSession(string mapName, float tickRate)
    {
        MapName = mapName ?? string.Empty;
        TickRate = tickRate > 0f ? tickRate : 0.015f;
    }
}

/// <summary>
/// Native Linux + Proton Source Engine Auto-Splitter component (Half-Life 2, Ghosting Mod, EP1, EP2, Portal, Portal 2, Black Mesa, etc.).
/// Matches Windows SourceSplit timing rules tick-for-tick:
/// - Uses `host_tickcount` (which continues incrementing during ESC/pause/Alt-Tab) so pauses are counted when CountPauses is active.
/// - Implements exact per-session accounting, TickBase rebasing, SLPenalty (1 tick/session on HL2), HoldUntilPause, and ServerInitialTicks.
/// - Runs a dedicated 125 Hz (~8 ms) background sampler when attached to a live process while updating LiveSplitState safely on the UI thread.
/// </summary>
public sealed class SourceSplitLinuxComponent : LogicComponent
{
    // Known Source game first maps & HL2 train start coordinates (from SourceSplit HL2.cs)
    private const float Hl2StartX = -9419f;
    private const float Hl2StartY = -2483f;
    private const float Hl2StartRadiusSq = 9.0f;       // 3 units XY tolerance (r_origin matches player XY closely)
    private const float Hl2LeftStartRadiusSq = 900.0f; // 30 units XY away = player left the train start position

    // HL2 d3_breen_01 reactor explosion ending exclusion zone (Breen's office pod confiscation coords,
    // matching Ghosting Mod CStripWeapons::InputStripWeapons and Windows SourceSplit HL2.cs)
    private const float Hl2EndExcludeX = -2449.5f;
    private const float Hl2EndExcludeY = -1380.2f;
    private const float Hl2EndExcludeZ = -446.0f;
    private const float Hl2EndExcludeRadiusSq = 256.0f * 256.0f;

    private const int SamplerIntervalMs = 8;           // ~125 Hz (> 100 Hz Ghosting Mod / 66.7 Hz vanilla HL2 tickrate)
    private const int ClientRefreshIntervalMs = 2000;
    private const int MaxQueuedSnapshots = 256;

    private static readonly HashSet<string> KnownFirstMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "d1_trainstation_01", // HL2 / Ghosting Mod
        "ep1_citadel_00",     // HL2: Episode One
        "ep2_outland_01",     // HL2: Episode Two
        "testchmb_a_00",      // Portal
        "sp_a1_intro1",       // Portal 2
        "bm_c0a0a"            // Black Mesa
    };

    private readonly LiveSplitState _state;
    private readonly TimerModel _timer;
    private readonly SourceSplitLinuxSettings _settings = new();

    private LinuxProcessInfo _attachedProc;
    private Process _sysProcess;
    private SourceEnginePointers _pointers;
    private DateTime _lastScanAttemptUtc = DateTime.MinValue;
    private string _lastStatusText = string.Empty;

    // High-frequency background sampler -> UI thread queue
    private readonly ConcurrentQueue<SourceGameSnapshot> _snapshotQueue = new();
    private CancellationTokenSource _samplerCts;
    private Thread _samplerThread;
    private volatile string _samplerDetachReason;

    // Engine state tracking
    private bool _hasPrevSnapshot;
    private SourceGameSnapshot _prev;
    private string _lastGameplayMap = string.Empty;
    // Target level of a ChangeLevelSP/MP that was already split on. While the engine is still on the old map
    // (HostState flips before MapName changes) and once the new map arrives, the fallback map-change split below
    // must not fire again for that same transition.
    private string _changeLevelSplitTarget;
    private string _currentGameDir = string.Empty;
    private bool _inActiveSession;
    private SourceHostState _lastTransitionHostState = SourceHostState.Run;
    private bool _onceFlag;           // Matches upstream SourceSplit GameSupport.OnceFlag; cleared on every new session start
    private bool _leftHl2StartPos;    // True once player moves >30 units away from (-9419, -2483) on d1_trainstation_01
    private bool _sawNewGameOrRestart;
    private bool _prevWasLoadingOrDead;
    private bool _autoStopTriggered;
    private bool _hasPrevArmedWeapon;
    private float _prevHl2EndFireTime;

    // Upstream-exact tick & session timing state
    private readonly List<SourceSplitSession> _sessions = [];
    private long _completedSessionsTicks;
    private long _cumulativeTimeTicks; // preserved across tickrate changes (matches SourceSplitComponent._cumulativeTime)
    private float _intervalPerTick = 0.015f;
    private bool _gotTickRate;
    private int _tickBase = -1;
    private bool _hasPrevHostTickCount;
    private int _prevHostTickCount;
    private long _disconnectTicks;
    private TimeSpan _inactiveTime = TimeSpan.Zero;
    private TimeSpan _fallbackPauseTime = TimeSpan.Zero;
    private DateTime _lastUpdateUtc = DateTime.UtcNow;
    private bool _holdingFirstPause;
    private bool _hasGotSettings;
    private bool _hasDecidedForcingGameTime;

    private int _transitionCounter;
    private readonly HashSet<string> _completedTransitions = new(StringComparer.OrdinalIgnoreCase);

    public override string ComponentName => "SourceSplit (Linux & Proton)";
    public SourceSplitLinuxSettings Settings => _settings;
    public bool IsAttached => _attachedProc != null && _pointers != null;
    public string StatusSummary => _lastStatusText;
    public IReadOnlyList<SourceSplitSession> Sessions => _sessions;
    public long TotalSessionTicks => _completedSessionsTicks + (_sessions.Count > 0 ? _sessions[^1].TotalTicks : 0);

    // Matches upstream SourceSplitComponent._countEngineTicks / _countPauses / _countDisconnects / _countInactive
    private bool EffectiveCountEngineTicks => _settings.CountAutomatic ? true : _settings.CountEngineTicks;
    private bool EffectiveCountPauses => _settings.CountAutomatic ? true : _settings.CountPauses;
    private bool EffectiveCountDisconnects => _settings.CountAutomatic ? false : _settings.CountDisconnects;
    private bool EffectiveCountInactive => _settings.CountAutomatic ? false : _settings.CountInactive;

    private int EffectiveSLPenalty
    {
        get
        {
            if (IsHalfLife2Game())
            {
                // Upstream HL2.cs: SourceSplitComponent.Settings.SLPenalty.Lock(1) - exactly 1 tick per load for
                // HL2 / Ghosting whatever the setting or CountAutomatic says (exact "1 tick per load" rule).
                return 1;
            }
            return Math.Max(0, _settings.SLPenalty);
        }
    }

    private bool IsHalfLife2Game()
    {
        if (string.Equals(_currentGameDir, "hl2", StringComparison.OrdinalIgnoreCase)
            || string.Equals(_currentGameDir, "ghostingmod", StringComparison.OrdinalIgnoreCase))
            return true;

        string map = !string.IsNullOrEmpty(_lastGameplayMap) ? _lastGameplayMap : _prev.MapName;
        if (!string.IsNullOrEmpty(map)
            && (map.StartsWith("d1_", StringComparison.OrdinalIgnoreCase)
                || map.StartsWith("d2_", StringComparison.OrdinalIgnoreCase)
                || map.StartsWith("d3_", StringComparison.OrdinalIgnoreCase)))
            return true;

        string gameName = _state?.Run?.GameName;
        return !string.IsNullOrEmpty(gameName) && gameName.Contains("Half-Life 2", StringComparison.OrdinalIgnoreCase);
    }

    public TimeSpan CurrentGameTime
    {
        get
        {
            long ticks = TotalSessionTicks + _disconnectTicks;
            long timeSpanTicksPerTick = (long)(_intervalPerTick * TimeSpan.TicksPerSecond);
            return TimeSpan.FromTicks(ticks * timeSpanTicksPerTick + _cumulativeTimeTicks)
                + _inactiveTime
                + _fallbackPauseTime;
        }
    }

    public SourceSplitLinuxComponent(LiveSplitState state)
    {
        _state = state;
        _timer = new TimerModel { CurrentState = state };

        if (_state != null)
        {
            _state.OnReset += OnTimerReset;
            _state.OnStart += OnTimerStart;
        }

        UpdateStatus("Waiting for Source Engine game (hl2_linux / hl2.exe / portal / bms)...");
    }

    private void OnTimerStart(object sender, EventArgs e)
    {
        _sessions.Clear();
        _completedSessionsTicks = 0;
        _cumulativeTimeTicks = 0;
        _disconnectTicks = 0;
        _inactiveTime = TimeSpan.Zero;
        _fallbackPauseTime = TimeSpan.Zero;
        _transitionCounter = 0;
        _completedTransitions.Clear();
        _changeLevelSplitTarget = null;
        _autoStopTriggered = false;
        _hasPrevArmedWeapon = false;
        _prevHl2EndFireTime = 0f;

        // First session has OffsetTicks = 0 (matches upstream SourceSplitComponent.TimerResponses.cs state_OnStart)
        string curMap = !string.IsNullOrEmpty(_lastGameplayMap) ? _lastGameplayMap : (_hasPrevSnapshot ? _prev.MapName : string.Empty);
        _sessions.Add(new SourceSplitSession(curMap, _intervalPerTick) { OffsetTicks = 0 });

        // HoldUntilPause only holds if the game actually begins paused; active gameplay immediately counts any later pause
        _holdingFirstPause = _settings.HoldUntilPause && _hasPrevSnapshot && _prev.ServerState == SourceServerState.Paused;
        _timer.InitializeGameTime();
    }

    private void OnTimerReset(object sender, TimerPhase value)
    {
        _sessions.Clear();
        _completedSessionsTicks = 0;
        _cumulativeTimeTicks = 0;
        _disconnectTicks = 0;
        _inactiveTime = TimeSpan.Zero;
        _fallbackPauseTime = TimeSpan.Zero;
        _transitionCounter = 0;
        _completedTransitions.Clear();
        _changeLevelSplitTarget = null;
        _onceFlag = false;
        _leftHl2StartPos = false;
        _holdingFirstPause = false;
        _autoStopTriggered = false;
        _hasPrevArmedWeapon = false;
        _prevHl2EndFireTime = 0f;
    }

    public override void Update(IInvalidator invalidator, LiveSplitState state, float width, float height, LayoutMode mode)
    {
        if (state == null) return;

        // Exact upstream SourceSplitComponent.Update() IL_0000..IL_002A:
        // Apply SetGameTimeOnLaunch immediately once settings have been loaded (do not wait for game attach).
        if (!_hasDecidedForcingGameTime && _hasGotSettings)
        {
            if (_settings.SetGameTimeOnLaunch)
            {
                state.CurrentTimingMethod = TimingMethod.GameTime;
            }
            _hasDecidedForcingGameTime = true;
        }

        DateTime nowUtc = DateTime.UtcNow;
        TimeSpan wallElapsed = nowUtc - _lastUpdateUtc;
        if (wallElapsed < TimeSpan.Zero || wallElapsed > TimeSpan.FromSeconds(5))
            wallElapsed = TimeSpan.Zero;
        _lastUpdateUtc = nowUtc;

        if (!IsAttached)
        {
            if (state.CurrentPhase == TimerPhase.Running)
            {
                if (EffectiveCountInactive)
                {
                    _inactiveTime += wallElapsed;
                }

                // Exact upstream SourceSplitComponent.Update() IL_0075..IL_0088:
                // Always hold LiveSplit GameTime at the exact tick total even when the game is not attached.
                if (EffectiveCountEngineTicks)
                {
                    state.SetGameTime(CurrentGameTime);
                    state.IsGameTimePaused = true;
                }
            }

            // Throttle process scanning to once every 750ms
            if ((nowUtc - _lastScanAttemptUtc).TotalMilliseconds < 750)
                return;

            _lastScanAttemptUtc = nowUtc;
            TryAttachToRunningGame();
            return;
        }

        // Process all snapshots collected by the 125 Hz background sampler in strict chronological order
        bool processedAny = false;
        while (_snapshotQueue.TryDequeue(out SourceGameSnapshot queuedSnap))
        {
            processedAny = true;
            ProcessSnapshot(queuedSnap, state);
        }

        string detachReason = _samplerDetachReason;
        if (detachReason != null)
        {
            Detach(detachReason);
            return;
        }

        if (!processedAny)
        {
            // Keep LiveSplit state synchronized with exact tick time (matches SourceSplitComponent.Update)
            if (state.CurrentPhase == TimerPhase.Running && EffectiveCountEngineTicks)
            {
                // Fallback wall-clock pause counting only when HostTickCount is unavailable
                if (_hasPrevSnapshot && !_prev.HasHostTickCount
                    && _prev.SignOnState == SourceSignOnState.Full
                    && _prev.HostState == SourceHostState.Run
                    && _prev.ServerState == SourceServerState.Paused
                    && EffectiveCountPauses && !_holdingFirstPause)
                {
                    _fallbackPauseTime += wallElapsed;
                }

                state.SetGameTime(CurrentGameTime);
                state.IsGameTimePaused = true;
            }

            try
            {
                if (_sysProcess == null || _sysProcess.HasExited)
                {
                    Detach("Source Engine process exited. Waiting for game...");
                    return;
                }
            }
            catch
            {
                Detach("Source Engine process lost. Waiting for game...");
                return;
            }
        }
    }

    /// <summary>
    /// Processes one engine memory snapshot against timer state. Exposed publicly for deterministic unit testing.
    /// </summary>
    public void ProcessSnapshot(SourceGameSnapshot snap, LiveSplitState state)
    {
        if (!string.IsNullOrEmpty(snap.GameDir))
        {
            _currentGameDir = snap.GameDir;
        }

        // Update tickrate if game changed tickrate (e.g. 0.015f -> 0.01f in Ghosting Mod)
        if (snap.IntervalPerTick > 0.001f && snap.IntervalPerTick < 0.25f)
        {
            if (!_gotTickRate)
            {
                _intervalPerTick = snap.IntervalPerTick;
                _gotTickRate = true;
            }
            else if (Math.Abs(snap.IntervalPerTick - _intervalPerTick) > 0.0001f)
            {
                // Preserve accumulated time before switching tickrate (matches gameMemory_OnSetTickRate)
                if (state.CurrentPhase == TimerPhase.Running)
                {
                    _cumulativeTimeTicks = CurrentGameTime.Ticks - _inactiveTime.Ticks - _fallbackPauseTime.Ticks;
                    _sessions.Clear();
                    _completedSessionsTicks = 0;
                    _disconnectTicks = 0;
                    _sessions.Add(new SourceSplitSession(snap.MapName, snap.IntervalPerTick));
                }
                _intervalPerTick = snap.IntervalPerTick;
            }
        }

        bool isLoadingOrMenu =
            snap.SignOnState != SourceSignOnState.Full
            || snap.ServerState is SourceServerState.Dead or SourceServerState.Loading
            || snap.HostState is SourceHostState.NewGame or SourceHostState.LoadGame or SourceHostState.ChangeLevelSP or SourceHostState.ChangeLevelMP or SourceHostState.GameShutdown or SourceHostState.Shutdown or SourceHostState.Restart;

        bool isPaused = snap.ServerState == SourceServerState.Paused;
        bool shouldPauseWallGameTime = isLoadingOrMenu || (isPaused && !EffectiveCountPauses);

        bool isGameplayMap = !string.IsNullOrEmpty(snap.MapName)
            && !snap.MapName.StartsWith("background", StringComparison.OrdinalIgnoreCase);

        // NOTE: ServerState.Paused IS part of an active gameplay session (SignOn==Full && HostState==Run),
        // matching upstream SourceSplit GameMemory.Update.cs:46!
        bool isFullGameplaySession = snap.SignOnState == SourceSignOnState.Full
            && snap.HostState == SourceHostState.Run
            && snap.ServerState is not (SourceServerState.Dead or SourceServerState.Loading);

        if (snap.HostState != SourceHostState.Run)
        {
            _lastTransitionHostState = snap.HostState;
        }

        if (_attachedProc != null)
        {
            string modeTag = _attachedProc.IsWineOrProton ? "Proton/Wine" : "Native Linux";
            UpdateStatus(
                $"Attached: {_attachedProc.ExecutableName} [{modeTag}, PID {_attachedProc.Pid}] | " +
                $"Mod: {(string.IsNullOrEmpty(snap.GameDir) ? "?" : snap.GameDir)} | " +
                $"Map: {(string.IsNullOrEmpty(snap.MapName) ? "(menu)" : snap.MapName)} | " +
                $"SignOn: {snap.SignOnState} | Server: {snap.ServerState}");
        }

        // Compute host_tickcount delta before mutating _prevHostTickCount
        long hostDelta = 0;
        if (snap.HasHostTickCount)
        {
            if (_hasPrevHostTickCount)
            {
                long rawDelta = (long)snap.HostTickCount - _prevHostTickCount;
                if (rawDelta > 0 && rawDelta < 6000)
                {
                    hostDelta = rawDelta;
                }
            }
            _prevHostTickCount = snap.HostTickCount;
            _hasPrevHostTickCount = true;
        }

        // 0. Session lifecycle tracking (mirrors upstream SourceSplit OnSessionStart / OnSessionEnd)
        bool fastReloadDetected = _hasPrevSnapshot && isFullGameplaySession && _inActiveSession
            && (snap.TickCount < _prev.TickCount
                || (snap.CurTime > 0f && _prev.CurTime > 0f && snap.CurTime + 0.05f < _prev.CurTime)
                || !string.Equals(snap.MapName, _prev.MapName, StringComparison.OrdinalIgnoreCase));

        bool newSessionStarted = false;
        bool deferredBeginNewSession = false;
        if (!isFullGameplaySession)
        {
            if (_inActiveSession)
            {
                EndCurrentSession();
                _tickBase = -1;
            }
            _inActiveSession = false;
        }
        else if (!_inActiveSession || fastReloadDetected)
        {
            if (fastReloadDetected && _inActiveSession)
            {
                EndCurrentSession();
            }

            _inActiveSession = true;
            newSessionStarted = true;
            _onceFlag = false;
            _leftHl2StartPos = false;
            _tickBase = snap.TickCount;

            // Defer adding the new session's SLPenalty until after any fallback map-change split
            // (so a split timestamp never leaks the next session's +1 SLPenalty tick into the finished segment!)
            deferredBeginNewSession = state.CurrentPhase == TimerPhase.Running;
        }

        // Keep session tick rebase consistent if raw server tick wraps/drops mid-session
        if (isFullGameplaySession)
        {
            if (_tickBase < 0 || snap.TickCount - _tickBase < 0)
            {
                _tickBase = snap.TickCount;
            }
        }
        int sessionTick = isFullGameplaySession ? Math.Max(0, snap.TickCount - _tickBase) : 0;

        // Track unpause for HoldUntilPause (matches GameMemory.Update.cs:61)
        if (_hasPrevSnapshot && _prev.ServerState == SourceServerState.Paused && snap.ServerState != SourceServerState.Paused)
        {
            _holdingFirstPause = false;
        }

        // On HL2 d1_trainstation_01, track if the player moved away from the train start position (-9419, -2483).
        // If they later reappear at (-9419, -2483), re-arm _onceFlag so Auto-Reset + Auto-Start always fires.
        bool isHl2FirstMap = string.Equals(snap.MapName, "d1_trainstation_01", StringComparison.OrdinalIgnoreCase);
        bool atHl2StartPos = false;
        if (isHl2FirstMap && isFullGameplaySession && snap.HasPlayerPos)
        {
            float dx = snap.PosX - Hl2StartX;
            float dy = snap.PosY - Hl2StartY;
            float distSq = dx * dx + dy * dy;
            atHl2StartPos = distSq <= Hl2StartRadiusSq;
            if (distSq > Hl2LeftStartRadiusSq)
            {
                _leftHl2StartPos = true;
            }
            else if (atHl2StartPos && _leftHl2StartPos)
            {
                _onceFlag = false;
                _leftHl2StartPos = false;
            }
        }

        bool justStarted = false;

        // 1. HostState transition handling (matches upstream GameMemory.Update.cs CheckGameState)
        if (_hasPrevSnapshot && snap.HostState != _prev.HostState)
        {
            if (snap.HostState == SourceHostState.NewGame)
            {
                string targetLevel = !string.IsNullOrEmpty(snap.HostStateLevelName)
                    ? snap.HostStateLevelName
                    : snap.MapName;

                if (_settings.AllowAdditionalAutoStart
                    && string.Equals(_settings.AddAutoStartType, "NewGame", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(_settings.StartMap)
                    && string.Equals(targetLevel, _settings.StartMap, StringComparison.OrdinalIgnoreCase))
                {
                    justStarted = TriggerAutoStart(state, snap, $"additional new-game '{targetLevel}'");
                }
                else if (IsFirstMap(targetLevel))
                {
                    _sawNewGameOrRestart = true;
                    if (_settings.AutoStartEnabled && _settings.FirstMapAutoReset
                        && state.CurrentPhase != TimerPhase.NotRunning
                        && (state.CurrentPhase != TimerPhase.Running || _settings.AutoResetEnabled))
                    {
                        Log.Info($"[SourceSplit.Linux] Auto-reset triggered on HostState.NewGame ('{targetLevel}')");
                        ResetTimerAndState();
                    }
                }
            }
            else if (snap.HostState == SourceHostState.Restart)
            {
                string targetLevel = !string.IsNullOrEmpty(snap.HostStateLevelName)
                    ? snap.HostStateLevelName
                    : snap.MapName;

                if (IsFirstMap(targetLevel) || IsFirstMap(snap.MapName))
                {
                    _sawNewGameOrRestart = true;
                    if (_settings.AutoStartEnabled && _settings.FirstMapAutoReset
                        && state.CurrentPhase != TimerPhase.NotRunning
                        && (state.CurrentPhase != TimerPhase.Running || _settings.AutoResetEnabled))
                    {
                        Log.Info($"[SourceSplit.Linux] Auto-reset triggered on HostState.Restart ('{targetLevel}')");
                        ResetTimerAndState();
                    }
                }
            }
            else if (snap.HostState == SourceHostState.LoadGame)
            {
                if (!string.IsNullOrEmpty(snap.HostStateSaveName))
                {
                    Log.Info($"[SourceSplit.Linux] Loading save '{snap.HostStateSaveName}'");
                }

                // A load interrupts any pending changelevel (e.g. save deletion), so that target will never "arrive".
                _changeLevelSplitTarget = null;

                if (_settings.AllowAdditionalAutoStart
                    && string.Equals(_settings.AddAutoStartType, "Save", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(_settings.StartMap)
                    && string.Equals(snap.HostStateSaveName, _settings.StartMap, StringComparison.OrdinalIgnoreCase))
                {
                    justStarted = TriggerAutoStart(state, snap, $"additional save '{snap.HostStateSaveName}'");
                }
            }
            else if (snap.HostState is SourceHostState.ChangeLevelSP or SourceHostState.ChangeLevelMP)
            {
                if (_settings.AllowAdditionalAutoStart
                    && string.Equals(_settings.AddAutoStartType, "Transition", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrEmpty(_settings.StartMap)
                    && string.Equals(snap.HostStateLevelName, _settings.StartMap, StringComparison.OrdinalIgnoreCase))
                {
                    justStarted = TriggerAutoStart(state, snap, $"additional transition '{snap.HostStateLevelName}'");
                }
                else if (!justStarted && state.CurrentPhase == TimerPhase.Running && !string.IsNullOrEmpty(snap.HostStateLevelName))
                {
                    // Exact upstream GameMemory.Update.cs CheckGameState: split immediately on ChangeLevelSP/MP
                    // at the exact pre-load / pre-SLPenalty GameTime!
                    // Upstream uses the engine's *current* map (state.Map.Current) as the "from" map. _lastGameplayMap
                    // only updates once the player is fully in game, so after a save load that goes straight into a
                    // changelevel (save deletion, saves made on a trigger) it still names the map from before the load,
                    // producing a transition pair upstream never sees (bypassing MTL Disallow / already-split checks).
                    string engineMap = snap.MapName;
                    bool engineMapUsable = !string.IsNullOrEmpty(engineMap)
                        && !engineMap.StartsWith("background", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(engineMap, snap.HostStateLevelName, StringComparison.OrdinalIgnoreCase);
                    string prevMap = engineMapUsable
                        ? engineMap
                        : !string.IsNullOrEmpty(_lastGameplayMap) ? _lastGameplayMap : _prev.MapName;
                    Log.Info($"[SourceSplit.Linux] Changelevel {prevMap} -> {snap.HostStateLevelName} (engine map '{engineMap}', last gameplay map '{_lastGameplayMap}')");
                    if (!string.IsNullOrEmpty(prevMap)
                        && !string.Equals(prevMap, snap.HostStateLevelName, StringComparison.OrdinalIgnoreCase))
                    {
                        TryAutoSplitMapTransition(state, prevMap, snap.HostStateLevelName, isGeneric: false);
                        // Do NOT overwrite _lastGameplayMap here: MapName still reports the old level during this
                        // tick, so 2b would see "new -> old" and split a second time. Remember the handled target instead.
                        _changeLevelSplitTarget = snap.HostStateLevelName;
                        _leftHl2StartPos = false;
                    }
                }
            }
        }

        // 1b. Fallback Auto-Reset when returning to a first map from a different gameplay map
        //     ONLY when not coming via HostState.LoadGame (in Windows SourceSplit, loading `quick01`
        //     from d1_trainstation_02 back into d1_trainstation_01 must NOT wipe the run; `load start`
        //     resets & starts cleanly on hitting (-9419, -2483), while NewGame resets immediately).
        if (!justStarted && _hasPrevSnapshot && newSessionStarted
            && _lastTransitionHostState != SourceHostState.LoadGame
            && _settings.AutoResetEnabled && _settings.FirstMapAutoReset
            && state.CurrentPhase == TimerPhase.Running
            && isGameplayMap && IsFirstMap(snap.MapName)
            && !string.IsNullOrEmpty(_lastGameplayMap)
            && !string.Equals(_lastGameplayMap, snap.MapName, StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"[SourceSplit.Linux] Auto-reset triggered on returning to first map '{snap.MapName}' from '{_lastGameplayMap}'");
            ResetTimerAndState();
        }

        // 2. Auto-Start (and Reset+Start when already Running/Paused/Ended, matching upstream SourceSplit OnPlayerGainedControl!)
        //    This is what makes HL2 `bind p "load start;sv_cheats 0"` reset & restart cleanly at (-9419, -2483)
        //    while ignoring normal mid-level quickloads (`load quick` / `load quick01`).
        if (!justStarted && _settings.AutoStartEnabled && isGameplayMap && !isLoadingOrMenu && !_onceFlag)
        {
            bool shouldStart = false;
            string startReason = string.Empty;

            if (isHl2FirstMap)
            {
                if (snap.HasPlayerPos)
                {
                    if (atHl2StartPos)
                    {
                        shouldStart = true;
                        startReason = "HL2 train start";
                    }
                }
                else if (newSessionStarted && (state.CurrentPhase == TimerPhase.NotRunning || _sawNewGameOrRestart))
                {
                    shouldStart = true;
                    startReason = "HL2 first-map session start";
                }
            }
            else if (IsFirstMap(snap.MapName))
            {
                if (newSessionStarted && (state.CurrentPhase == TimerPhase.NotRunning || _sawNewGameOrRestart))
                {
                    shouldStart = true;
                    startReason = "first-map session start";
                }
            }

            if (shouldStart)
            {
                justStarted = TriggerAutoStart(state, snap, startReason);
                _sawNewGameOrRestart = false;
            }
        }

        // 2b. Fallback Auto-Split on Map Transition (when HostStateLevelName wasn't set on ChangeLevelSP/MP)
        //     Evaluated BEFORE BeginNewSession adds the new session's SLPenalty so split times remain tick-exact!
        if (isGameplayMap && snap.SignOnState == SourceSignOnState.Full)
        {
            if (!justStarted
                && !string.IsNullOrEmpty(_lastGameplayMap)
                && !string.Equals(_lastGameplayMap, snap.MapName, StringComparison.OrdinalIgnoreCase))
            {
                string prevMap = _lastGameplayMap;
                string newMap = snap.MapName;
                _leftHl2StartPos = false;

                bool alreadySplitViaChangeLevel = string.Equals(_changeLevelSplitTarget, newMap, StringComparison.OrdinalIgnoreCase);
                _changeLevelSplitTarget = null;

                if (!alreadySplitViaChangeLevel
                    && state.CurrentPhase == TimerPhase.Running && _lastTransitionHostState != SourceHostState.LoadGame)
                {
                    TryAutoSplitMapTransition(state, prevMap, newMap, isGeneric: _lastTransitionHostState == SourceHostState.NewGame);
                }
            }

            _lastGameplayMap = snap.MapName;
        }
        else if (!isGameplayMap && snap.SignOnState == SourceSignOnState.None)
        {
            _onceFlag = false;
            _leftHl2StartPos = false;
        }

        if (deferredBeginNewSession && !justStarted && state.CurrentPhase == TimerPhase.Running)
        {
            BeginNewSession(snap.MapName, EffectiveSLPenalty);
        }

        if (newSessionStarted)
        {
            if (!isHl2FirstMap) _sawNewGameOrRestart = false;
            _lastTransitionHostState = SourceHostState.Run;
        }

        // 3. Game Time accumulation (BEFORE Auto-Split so split time is tick-exact, matching upstream SourceSplit!)
        if (state.CurrentPhase == TimerPhase.Running)
        {
            bool usingTickTiming = EffectiveCountEngineTicks
                && (_pointers == null
                    || _pointers.HostTickCountAddr != 0
                    || _pointers.ServerTickCountAddr != 0
                    || _pointers.GlobalTickCountAddr != 0
                    || _pointers.CurTimeAddr != 0);

            if (usingTickTiming)
            {
                if (_sessions.Count == 0)
                {
                    _sessions.Add(new SourceSplitSession(snap.MapName, _intervalPerTick) { OffsetTicks = 0 });
                }

                if (!justStarted)
                {
                    if (isFullGameplaySession)
                    {
                        if (snap.HasHostTickCount)
                        {
                            // Exact upstream GameMemory.Update.cs lines 54-58:
                            // host_tickcount ticks during BOTH active gameplay AND pauses (ESC / pause / Alt-Tab)!
                            bool canCountTick = sessionTick > 0
                                || (sessionTick == 0 && isPaused)
                                || _settings.ServerInitialTicks;

                            if (canCountTick && hostDelta > 0)
                            {
                                var cur = _sessions[^1];
                                if (isPaused)
                                {
                                    if (EffectiveCountPauses && !_holdingFirstPause)
                                    {
                                        cur.PausedTicks += hostDelta;
                                    }
                                }
                                else
                                {
                                    cur.ActiveTicks += hostDelta;
                                    _holdingFirstPause = false;
                                }
                            }
                        }
                        else if (!newSessionStarted && !_prevWasLoadingOrDead && _hasPrevSnapshot)
                        {
                            // Legacy/synthetic snapshot fallback without HostTickCount
                            if (!isPaused)
                            {
                                int tickDelta = snap.TickCount - _prev.TickCount;
                                if (tickDelta > 0 && tickDelta < 600)
                                {
                                    _sessions[^1].ActiveTicks += tickDelta;
                                    _holdingFirstPause = false;
                                }
                                else
                                {
                                    float ctDelta = snap.CurTime - _prev.CurTime;
                                    if (ctDelta > 0f && ctDelta < 1.0f)
                                    {
                                        long estTicks = Math.Max(1L, (long)Math.Round(ctDelta / _intervalPerTick));
                                        _sessions[^1].ActiveTicks += estTicks;
                                        _holdingFirstPause = false;
                                    }
                                }
                            }
                        }
                    }
                    else if (snap.ServerState == SourceServerState.Dead && snap.HostState == SourceHostState.Run)
                    {
                        // Exact upstream GameMemory.Update.cs line 171: ClientDisconnectTime
                        if (EffectiveCountDisconnects && hostDelta > 0)
                        {
                            _disconnectTicks += hostDelta;
                        }
                    }
                }

                // Keep GameTime paused on LiveSplitState so it displays exact tick-computed GameTime without wall-clock flicker
                state.IsGameTimePaused = true;
                state.SetGameTime(CurrentGameTime);
            }
            else
            {
                state.IsGameTimePaused = shouldPauseWallGameTime;
            }
        }

        // 4. Auto-Stop on HL2 d3_breen_01 dark energy reactor explosion:
        //    Primary (exact Windows SourceSplit HL2.cs parity): watch server CEventQueue (`g_EventQueue`) for
        //    `sprite_end_final_explosion_1` / `ShowSprite` fire time transitioning from 0 -> >0 (queued on the exact
        //    same tick `lcs_al_end` fires `OnTrigger2`, regardless of weapon/vehicle/health state).
        //    Fallback (when server.so / server.dll EventQueue wasn't resolved): watch client `m_hActiveWeapon` strip
        //    outside Breen's office pod zone.
        bool isHl2EndMap = string.Equals(snap.MapName, "d3_breen_01", StringComparison.OrdinalIgnoreCase);
        if (isHl2EndMap && isFullGameplaySession)
        {
            if (snap.HasEventQueue)
            {
                if (newSessionStarted)
                {
                    // Exact match to Windows HL2.OnSessionStartInternal: seed watcher so loading a post-explosion save never false-triggers.
                    _prevHl2EndFireTime = snap.Hl2EndOutputFireTime;
                }
                else
                {
                    if (state.CurrentPhase == TimerPhase.Running
                        && _settings.AutoStopEnabled
                        && !_autoStopTriggered
                        && !justStarted
                        && snap.Hl2EndOutputFireTime > 0f
                        && _prevHl2EndFireTime == 0f)
                    {
                        TriggerAutoStop(state, snap, $"HL2 d3_breen_01 reactor explosion (sprite_end_final_explosion_1 @ {snap.Hl2EndOutputFireTime:F3}s)");
                    }
                    _prevHl2EndFireTime = snap.Hl2EndOutputFireTime;
                }
                _hasPrevArmedWeapon = false;
            }
            else if (snap.HasPlayerState)
            {
                _prevHl2EndFireTime = 0f;
                bool outsidePodZone = !snap.HasPlayerPos || IsOutsideHl2EndExcludeZone(snap.PosX, snap.PosY, snap.PosZ);
                bool eligibleForEndStrip = snap.PlayerHealth > 0
                    && snap.PlayerLifeState == 0
                    && !snap.InVehicle
                    && snap.ObserverMode == 0
                    && outsidePodZone;

                if (state.CurrentPhase == TimerPhase.Running
                    && _settings.AutoStopEnabled
                    && !_autoStopTriggered
                    && !newSessionStarted
                    && !justStarted
                    && eligibleForEndStrip
                    && _hasPrevArmedWeapon
                    && !snap.HasActiveWeapon)
                {
                    TriggerAutoStop(state, snap, "HL2 d3_breen_01 reactor explosion (weaponstrip fallback)");
                }

                _hasPrevArmedWeapon = eligibleForEndStrip && snap.HasActiveWeapon;
            }
            else
            {
                _prevHl2EndFireTime = 0f;
                _hasPrevArmedWeapon = false;
            }
        }
        else
        {
            _prevHl2EndFireTime = 0f;
            _hasPrevArmedWeapon = false;
        }

        _prev = snap;
        _prevWasLoadingOrDead = isLoadingOrMenu;
        _hasPrevSnapshot = true;
    }

    private static bool IsOutsideHl2EndExcludeZone(float x, float y, float z)
    {
        float dx = x - Hl2EndExcludeX;
        float dy = y - Hl2EndExcludeY;
        float dz = z - Hl2EndExcludeZ;
        return (dx * dx + dy * dy + dz * dz) > Hl2EndExcludeRadiusSq;
    }

    private void TriggerAutoStop(LiveSplitState state, SourceGameSnapshot snap, string reason)
    {
        if (state.CurrentPhase != TimerPhase.Running || _autoStopTriggered)
            return;

        _autoStopTriggered = true;
        EndCurrentSession();

        TimeSpan splitGameTime = CurrentGameTime;
        Log.Info(
            $"[SourceSplit.Linux] Auto-stop triggered on map '{snap.MapName}' ({reason}, " +
            $"GameTime={splitGameTime}, pos={snap.PosX:F1},{snap.PosY:F1},{snap.PosZ:F1})");

        state.IsGameTimePaused = true;
        state.SetGameTime(splitGameTime);

        if (state.Run != null)
        {
            while (state.CurrentPhase == TimerPhase.Running && state.CurrentSplitIndex < state.Run.Count - 1)
            {
                _timer.SkipSplit();
            }
        }

        if (state.CurrentPhase == TimerPhase.Running)
        {
            SplitBypassingDoubleTap(state);
        }

        state.SetGameTime(splitGameTime);
    }

    private void SplitBypassingDoubleTap(LiveSplitState state)
    {
        // Mirrors Windows SourceSplitComponent.DoSplit: temporarily disable DoubleTapPrevention
        // so LiveSplit never drops an auto-split or final auto-stop split.
        HotkeyProfile profile = null;
        bool prevDoubleTap = false;
        try
        {
            var profiles = state?.Settings?.HotkeyProfiles;
            string curProfile = state?.CurrentHotkeyProfile;
            if (profiles != null && !string.IsNullOrEmpty(curProfile) && profiles.TryGetValue(curProfile, out var p))
            {
                profile = p;
                prevDoubleTap = p.DoubleTapPrevention;
                p.DoubleTapPrevention = false;
            }
            _timer.Split();
        }
        finally
        {
            if (profile != null)
            {
                profile.DoubleTapPrevention = prevDoubleTap;
            }
        }
    }

    private void TryAutoSplitMapTransition(LiveSplitState state, string prevMap, string newMap, bool isGeneric)
    {
        if (state.CurrentPhase != TimerPhase.Running)
            return;

        bool allowedByType = isGeneric ? _settings.AutoSplitOnGenericMap : _settings.AutoSplitOnLevelTrans;
        if (!allowedByType || !_settings.ShouldSplitTransition(prevMap, newMap))
            return;

        string key = $"{prevMap}->{newMap}";
        bool alreadySplit = !_settings.ResetMapTransitions && _completedTransitions.Contains(key);
        if (alreadySplit)
            return;

        _completedTransitions.Add(key);
        _transitionCounter++;
        int interval = _settings.UseSplitInterval ? Math.Max(1, _settings.SplitInterval) : 1;
        if (_transitionCounter % interval == 0)
        {
            TimeSpan splitGameTime = CurrentGameTime;
            Log.Info($"[SourceSplit.Linux] Auto-split on map transition: {prevMap} -> {newMap} (GameTime={splitGameTime})");
            state.IsGameTimePaused = true;
            state.SetGameTime(splitGameTime);
            SplitBypassingDoubleTap(state);
            state.SetGameTime(splitGameTime);
        }
    }

    private void BeginNewSession(string mapName, int offsetTicks)
    {
        if (_sessions.Count > 0)
        {
            _sessions[^1].Ended = true;
            _completedSessionsTicks += _sessions[^1].TotalTicks;
        }
        _sessions.Add(new SourceSplitSession(mapName, _intervalPerTick)
        {
            OffsetTicks = offsetTicks
        });
    }

    private void EndCurrentSession()
    {
        if (_sessions.Count > 0)
        {
            _sessions[^1].Ended = true;
        }
    }

    private void ResetTimerAndState()
    {
        _sessions.Clear();
        _completedSessionsTicks = 0;
        _cumulativeTimeTicks = 0;
        _disconnectTicks = 0;
        _inactiveTime = TimeSpan.Zero;
        _fallbackPauseTime = TimeSpan.Zero;
        _transitionCounter = 0;
        _completedTransitions.Clear();
        _changeLevelSplitTarget = null;
        _onceFlag = false;
        _leftHl2StartPos = false;
        _holdingFirstPause = false;
        _autoStopTriggered = false;
        _hasPrevArmedWeapon = false;
        _prevHl2EndFireTime = 0f;
        _timer.Reset();
    }

    private bool TriggerAutoStart(LiveSplitState state, SourceGameSnapshot snap, string reason)
    {
        if (!_settings.AutoStartEnabled)
            return false;

        if (state.CurrentPhase == TimerPhase.Running)
        {
            if (_settings.SplitInstead)
            {
                _onceFlag = true;
                Log.Info($"[SourceSplit.Linux] SplitInstead triggered on map '{snap.MapName}' ({reason})");
                state.SetGameTime(CurrentGameTime);
                _timer.Split();
                return false;
            }

            if (!_settings.AutoResetEnabled)
                return false;
        }

        if (state.CurrentPhase != TimerPhase.NotRunning)
        {
            Log.Info($"[SourceSplit.Linux] Auto-reset before restart on map '{snap.MapName}' ({reason}, pos={snap.PosX:F1},{snap.PosY:F1},{snap.PosZ:F1})");
            _timer.Reset();
        }

        _onceFlag = true;
        _leftHl2StartPos = false;
        _lastGameplayMap = snap.MapName;
        _changeLevelSplitTarget = null;
        if (_tickBase < 0)
        {
            _tickBase = snap.TickCount;
        }

        if (_settings.SetGameTimeOnLaunch)
        {
            state.CurrentTimingMethod = TimingMethod.GameTime;
        }

        Log.Info($"[SourceSplit.Linux] Auto-start triggered on map '{snap.MapName}' ({reason}, pos={snap.PosX:F1},{snap.PosY:F1},{snap.PosZ:F1})");
        _timer.Start();
        state.IsGameTimePaused = true;
        state.SetGameTime(TimeSpan.Zero);
        return true;
    }

    private bool IsFirstMap(string mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName)) return false;
        if (!string.IsNullOrWhiteSpace(_settings.StartMap))
        {
            return string.Equals(mapName, _settings.StartMap, StringComparison.OrdinalIgnoreCase);
        }
        return KnownFirstMaps.Contains(mapName);
    }

    private void TryAttachToRunningGame()
    {
        var proc = SourceEngineScanner.FindRunningSourceGame();
        if (proc == null)
        {
            UpdateStatus("Waiting for Source Engine game (hl2_linux / hl2.exe / portal / bms)...");
            return;
        }

        if (!SourceEngineScanner.TryAttach(proc, out var ptrs, out string err))
        {
            UpdateStatus(err ?? $"Waiting to attach to {proc.ExecutableName}...");
            return;
        }

        try
        {
            _sysProcess = Process.GetProcessById(proc.Pid);
        }
        catch
        {
            return;
        }

        _attachedProc = proc;
        _pointers = ptrs;
        _hasPrevSnapshot = false;
        _lastGameplayMap = string.Empty;
        _changeLevelSplitTarget = null;
        _inActiveSession = false;
        _lastTransitionHostState = SourceHostState.Run;
        _onceFlag = false;
        _leftHl2StartPos = false;
        _sawNewGameOrRestart = false;
        _prevWasLoadingOrDead = false;
        _autoStopTriggered = false;
        _hasPrevArmedWeapon = false;
        _prevHl2EndFireTime = 0f;
        _tickBase = -1;
        _hasPrevHostTickCount = false;
        _gotTickRate = false;
        _samplerDetachReason = null;
        while (_snapshotQueue.TryDequeue(out _)) { }

        StartBackgroundSampler(proc, ptrs);

        if (_settings.SetGameTimeOnLaunch && _state != null && _state.CurrentPhase == TimerPhase.NotRunning)
        {
            _state.CurrentTimingMethod = TimingMethod.GameTime;
        }
    }

    private void StartBackgroundSampler(LinuxProcessInfo proc, SourceEnginePointers ptrs)
    {
        StopBackgroundSampler();

        int pid = proc.Pid;
        var cts = new CancellationTokenSource();
        _samplerCts = cts;
        var token = cts.Token;
        string procDir = $"/proc/{pid}";

        // Ghosting Mod's attach handshake: tells the game that SourceSplit reads it (see SourceSplitAttachWriter).
        var attachWriter = new SourceSplitAttachWriter(pid, proc);

        var thread = new Thread(() =>
        {
            DateTime lastClientRefreshUtc = DateTime.UtcNow;

            try
            {
            while (!token.IsCancellationRequested)
            {
                if (!Directory.Exists(procDir))
                {
                    _samplerDetachReason = "Source Engine process exited. Waiting for game...";
                    break;
                }

                // client.so / client.dll and server.so / server.dll may load shortly after engine.so
                // (server.so loads on first map start); retry resolution lazily on the sampler thread.
                if (!ptrs.HasClientPlayerState || !ptrs.HasEventQueue)
                {
                    DateTime nowUtc = DateTime.UtcNow;
                    if ((nowUtc - lastClientRefreshUtc).TotalMilliseconds >= ClientRefreshIntervalMs)
                    {
                        lastClientRefreshUtc = nowUtc;
                        var mods = LinuxModuleEnumerator.EnumerateModules(pid, proc);
                        if (!ptrs.HasClientPlayerState)
                            SourceEngineScanner.TryRefreshClientPointers(pid, proc, ptrs, mods);
                        if (!ptrs.HasEventQueue)
                            SourceEngineScanner.TryRefreshServerPointers(pid, proc, ptrs, mods);
                    }
                }

                if (SourceEngineScanner.TryReadSnapshot(pid, ptrs, out SourceGameSnapshot snap))
                {
                    while (_snapshotQueue.Count >= MaxQueuedSnapshots)
                    {
                        _snapshotQueue.TryDequeue(out _);
                    }
                    _snapshotQueue.Enqueue(snap);
                }
                else if (LinuxProcessMemory.HasPtracePermissionError)
                {
                    _samplerDetachReason = LinuxProcessMemory.LastPermissionErrorMessage ?? "Memory read permission denied.";
                    break;
                }

                try { attachWriter.Tick(DateTime.UtcNow); }
                catch (Exception ex) { Log.Warning($"[SourceSplit.Linux] attach heartbeat: {ex.Message}"); }

                if (token.WaitHandle.WaitOne(SamplerIntervalMs))
                    break;
            }
            }
            finally
            {
                attachWriter.Release();
            }
        })
        {
            IsBackground = true,
            Name = "SourceSplit.Linux.Sampler"
        };
        _samplerThread = thread;
        thread.Start();
    }

    private void StopBackgroundSampler()
    {
        var cts = _samplerCts;
        var thread = _samplerThread;
        _samplerCts = null;
        _samplerThread = null;

        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }
        if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
        {
            try { thread.Join(250); } catch { }
        }
        if (cts != null)
        {
            try { cts.Dispose(); } catch { }
        }
    }

    private void Detach(string reason)
    {
        StopBackgroundSampler();
        _attachedProc = null;
        _pointers = null;
        _hasPrevSnapshot = false;
        _inActiveSession = false;
        _onceFlag = false;
        _leftHl2StartPos = false;
        _sawNewGameOrRestart = false;
        _prevWasLoadingOrDead = false;
        _autoStopTriggered = false;
        _hasPrevArmedWeapon = false;
        _prevHl2EndFireTime = 0f;
        _hasPrevHostTickCount = false;
        _tickBase = -1;
        _samplerDetachReason = null;
        while (_snapshotQueue.TryDequeue(out _)) { }
        try { _sysProcess?.Dispose(); } catch { }
        _sysProcess = null;
        if (!string.IsNullOrWhiteSpace(reason))
        {
            UpdateStatus(reason);
        }
    }

    private void UpdateStatus(string text)
    {
        if (string.Equals(_lastStatusText, text, StringComparison.Ordinal)) return;
        _lastStatusText = text;
        _settings.UpdateLiveStatus(text);
    }

    public override Control GetSettingsControl(LayoutMode mode) => _settings;
    public override XmlNode GetSettings(XmlDocument document) => _settings.GetSettings(document);
    public override void SetSettings(XmlNode settings)
    {
        _hasGotSettings = true;
        _settings.SetSettings(settings);
    }

    public override void Dispose()
    {
        if (_state != null)
        {
            _state.OnReset -= OnTimerReset;
            _state.OnStart -= OnTimerStart;
        }
        Detach(null);
    }
}
