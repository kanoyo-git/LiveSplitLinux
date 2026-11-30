using LiveSplit.Linux.Native.Process;
using LiveSplit.Model;
using LiveSplit.Options;
using LiveSplit.UI;
using LiveSplit.UI.Components;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;
using System.Xml;

namespace LiveSplit.BunnySplit.Linux;

/// <summary>
/// Native Linux + Proton GoldSrc / Half-Life 1 Auto-Splitter component.
/// Combines Bunnymod XT IPC (when connected) with direct GoldSrc memory scanning (hl.exe WON/SteamPipe + native Linux hl_linux).
/// </summary>
public sealed class BunnySplitLinuxComponent : LogicComponent
{
    private static readonly HashSet<string> PrimaryFirstMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "c0a0", "of0a0", "ba_tram1"
    };

    private static readonly HashSet<string> StartableMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "c0a0", "c1a0", "of0a0", "ba_tram1"
    };

    private readonly LiveSplitState _state;
    private readonly TimerModel _timer;
    private readonly BunnySplitLinuxSettings _settings = new();
    private readonly BxtPipeListener _pipe = new();
    private readonly ConcurrentQueue<BxtMessage> _bxtQueue = new();

    private LinuxProcessInfo _attachedProc;
    private Process _sysProcess;
    private GoldSrcPointers _pointers;
    private DateTime _lastScanUtc = DateTime.MinValue;
    private string _lastStatus = string.Empty;

    private bool _hasPrev;
    private GoldSrcSnapshot _prev;
    private string _lastMap = string.Empty;
    private string _runStartMap = string.Empty;
    private double _peakFirstMapServerTime;
    private bool _wasActiveLastFrame;
    private double _accumulatedSeconds;
    private readonly HashSet<string> _splitMaps = new(StringComparer.OrdinalIgnoreCase);

    public override string ComponentName => "BunnySplit / GoldSrc (Linux & Proton)";
    public BunnySplitLinuxSettings Settings => _settings;

    public BunnySplitLinuxComponent(LiveSplitState state)
    {
        _state = state;
        _timer = new TimerModel { CurrentState = state };

        if (_state != null)
        {
            _state.OnStart += OnStart;
            _state.OnReset += OnReset;
        }

        _pipe.MessageReceived += msg => _bxtQueue.Enqueue(msg);
        _pipe.Start();
    }

    private void OnStart(object sender, EventArgs e)
    {
        _accumulatedSeconds = 0;
        _splitMaps.Clear();
    }

    private void OnReset(object sender, TimerPhase value)
    {
        _accumulatedSeconds = 0;
        _splitMaps.Clear();
        _runStartMap = string.Empty;
        _peakFirstMapServerTime = 0;
    }

    public override void Update(IInvalidator invalidator, LiveSplitState state, float width, float height, LayoutMode mode)
    {
        if (state == null) return;

        // 1. Drain Bunnymod XT IPC messages (highest precision when connected)
        bool hadBxt = false;
        while (_bxtQueue.TryDequeue(out var msg))
        {
            hadBxt = true;
            ProcessBxtMessage(msg, state);
        }
        if (hadBxt || _pipe.IsClientConnected)
        {
            SetStatus("Connected to Bunnymod XT (IPC pipe)");
            return;
        }

        // 2. Direct GoldSrc memory scanning (works for Proton hl1-won hl.exe AND native Linux hl_linux)
        if (_attachedProc == null || _pointers == null)
        {
            if ((DateTime.UtcNow - _lastScanUtc).TotalMilliseconds < 750) return;
            _lastScanUtc = DateTime.UtcNow;

            var proc = GoldSrcScanner.FindRunningGoldSrcGame();
            if (proc == null)
            {
                SetStatus("Waiting for Half-Life 1 (hl.exe / hl_linux) or Bunnymod XT...");
                return;
            }

            if (!GoldSrcScanner.TryAttach(proc, out var ptrs, out string err))
            {
                SetStatus(err);
                return;
            }

            try { _sysProcess = Process.GetProcessById(proc.Pid); }
            catch { return; }

            _attachedProc = proc;
            _pointers = ptrs;
            _hasPrev = false;
            _lastMap = string.Empty;
            if (state.CurrentPhase == TimerPhase.NotRunning)
            {
                state.CurrentTimingMethod = TimingMethod.GameTime;
            }
            return;
        }

        try
        {
            if (_sysProcess == null || _sysProcess.HasExited)
            {
                Detach("Half-Life process exited. Waiting for game...");
                return;
            }
        }
        catch
        {
            Detach("Half-Life process lost. Waiting for game...");
            return;
        }

        if (!GoldSrcScanner.TryReadSnapshot(_attachedProc.Pid, _pointers, out var snap))
        {
            if (LinuxProcessMemory.HasPtracePermissionError)
                Detach(LinuxProcessMemory.LastPermissionErrorMessage);
            return;
        }

        ProcessGoldSrcSnapshot(snap, state);
    }

    public void ProcessBxtMessage(BxtMessage msg, LiveSplitState state)
    {
        if (state == null) return;
        state.IsGameTimePaused = true;

        if (!msg.IsEvent)
        {
            if (state.CurrentPhase == TimerPhase.Running)
            {
                state.SetGameTime(msg.Time);
            }
            return;
        }

        switch (msg.EventType)
        {
            case BxtEventType.TimerStart:
                if (state.CurrentPhase != TimerPhase.NotRunning)
                {
                    if (!_settings.AutoResetEnabled)
                        break;
                    _timer.Reset();
                }
                state.CurrentTimingMethod = TimingMethod.GameTime;
                _timer.Start();
                state.IsGameTimePaused = true;
                state.SetGameTime(msg.Time);
                break;

            case BxtEventType.TimerReset:
                if (_settings.AutoResetEnabled && state.CurrentPhase != TimerPhase.NotRunning)
                {
                    _timer.Reset();
                }
                break;

            case BxtEventType.MapChange:
                state.SetGameTime(msg.Time);
                if (state.CurrentPhase == TimerPhase.Running
                    && _settings.ShouldSplitMap(msg.MapName)
                    && _splitMaps.Add(msg.MapName))
                {
                    Log.Info($"[BunnySplit.Linux] BXT map split: {msg.MapName}");
                    _timer.Split();
                }
                break;

            case BxtEventType.GameEnd:
                state.SetGameTime(msg.Time);
                if (_settings.EnableAutoSplit && _settings.SplitOnGameEnd && state.CurrentPhase == TimerPhase.Running)
                {
                    _timer.Split();
                }
                break;
        }
    }

    public void ProcessGoldSrcSnapshot(GoldSrcSnapshot snap, LiveSplitState state)
    {
        bool isActiveGameplay = snap.ServerActive && !snap.ServerPaused && snap.ClientState == 5 && !string.IsNullOrEmpty(snap.MapName);

        if (_attachedProc != null)
        {
            string modeTag = _attachedProc.IsWineOrProton ? "Proton/Wine" : "Native Linux";
            SetStatus($"Attached: {_attachedProc.ExecutableName} [{modeTag}, PID {_attachedProc.Pid}] | Map: {(string.IsNullOrEmpty(snap.MapName) ? "(menu)" : snap.MapName)} | Active: {snap.ServerActive}");
        }

        bool isResetMap = PrimaryFirstMaps.Contains(snap.MapName)
            || (!string.IsNullOrEmpty(_runStartMap) && string.Equals(_runStartMap, snap.MapName, StringComparison.OrdinalIgnoreCase));

        bool enteredActive = isActiveGameplay && (!_hasPrev || !_wasActiveLastFrame || !string.Equals(_prev.MapName, snap.MapName, StringComparison.OrdinalIgnoreCase));

        // Auto-Reset on returning to first map OR restarting on the same first map (New Game / map c0a0)
        bool justResetForRestart = false;
        if (_hasPrev && _settings.AutoResetEnabled && state.CurrentPhase != TimerPhase.NotRunning
            && isActiveGameplay && isResetMap)
        {
            bool returnedFromLaterMap = !string.IsNullOrEmpty(_lastMap)
                && !string.Equals(_lastMap, snap.MapName, StringComparison.OrdinalIgnoreCase);

            bool sameMapRestarted = string.Equals(_lastMap, snap.MapName, StringComparison.OrdinalIgnoreCase)
                && ((enteredActive && snap.ServerTime < 1.5 && _peakFirstMapServerTime > 1.5)
                    || (snap.ServerTime + 1.0 < _prev.ServerTime && snap.ServerTime < 1.5));

            if (returnedFromLaterMap || sameMapRestarted)
            {
                Log.Info($"[BunnySplit.Linux] Auto-reset on GoldSrc first map '{snap.MapName}' (from='{_lastMap}', sv.time={snap.ServerTime:F2})");
                _timer.Reset();
                justResetForRestart = true;
            }
        }

        // Auto-Start on first map (including immediately after same-map/first-map restart)
        bool justStarted = false;
        if (_settings.AutoStartEnabled && state.CurrentPhase == TimerPhase.NotRunning && isActiveGameplay && StartableMaps.Contains(snap.MapName))
        {
            if (justResetForRestart || enteredActive)
            {
                justStarted = true;
                _accumulatedSeconds = 0;
                _splitMaps.Clear();
                _runStartMap = snap.MapName;
                _peakFirstMapServerTime = snap.ServerTime;
                state.CurrentTimingMethod = TimingMethod.GameTime;
                Log.Info($"[BunnySplit.Linux] Auto-start on GoldSrc map '{snap.MapName}'");
                _timer.Start();
                state.IsGameTimePaused = true;
                state.SetGameTime(TimeSpan.Zero);
            }
        }

        // Auto-Split on map change
        if (isActiveGameplay)
        {
            if (isResetMap && snap.ServerTime > _peakFirstMapServerTime)
            {
                _peakFirstMapServerTime = snap.ServerTime;
            }

            if (!justStarted && !string.IsNullOrEmpty(_lastMap) && !string.Equals(_lastMap, snap.MapName, StringComparison.OrdinalIgnoreCase))
            {
                if (state.CurrentPhase == TimerPhase.Running
                    && _settings.ShouldSplitMap(snap.MapName)
                    && _splitMaps.Add(snap.MapName))
                {
                    Log.Info($"[BunnySplit.Linux] Auto-split on map change: {_lastMap} -> {snap.MapName}");
                    _timer.Split();
                }
            }
            _lastMap = snap.MapName;
        }

        // Exact load-removed Game Time from sv.time deltas
        if (state.CurrentPhase == TimerPhase.Running)
        {
            state.IsGameTimePaused = true;
            if (!justStarted && !enteredActive && isActiveGameplay && _hasPrev && _wasActiveLastFrame)
            {
                double dt = snap.ServerTime - _prev.ServerTime;
                if (dt > 0.0 && dt < 1.0)
                {
                    _accumulatedSeconds += dt;
                }
            }
            state.SetGameTime(TimeSpan.FromSeconds(_accumulatedSeconds));
        }

        _prev = snap;
        _wasActiveLastFrame = isActiveGameplay;
        _hasPrev = true;
    }

    private void Detach(string reason)
    {
        _attachedProc = null;
        _pointers = null;
        _hasPrev = false;
        try { _sysProcess?.Dispose(); } catch { }
        _sysProcess = null;
        if (!string.IsNullOrWhiteSpace(reason)) SetStatus(reason);
    }

    private void SetStatus(string text)
    {
        if (string.Equals(_lastStatus, text, StringComparison.Ordinal)) return;
        _lastStatus = text;
        _settings.UpdateStatus(text);
    }

    public override Control GetSettingsControl(LayoutMode mode) => _settings;
    public override XmlNode GetSettings(XmlDocument document) => _settings.GetSettings(document);
    public override void SetSettings(XmlNode settings) => _settings.SetSettings(settings);

    public override void Dispose()
    {
        if (_state != null)
        {
            _state.OnStart -= OnStart;
            _state.OnReset -= OnReset;
        }
        _pipe.Dispose();
        Detach(null);
    }
}
