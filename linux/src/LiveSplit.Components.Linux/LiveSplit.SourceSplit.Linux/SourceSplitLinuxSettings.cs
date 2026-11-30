using LiveSplit.Linux.Native.Process;
using LiveSplit.UI;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Xml;

namespace LiveSplit.SourceSplit.Linux;

public sealed class SourceSplitLinuxSettings : UserControl
{
    public bool AutoStartEnabled { get; set; } = true;
    public bool AutoSplitEnabled { get; set; } = true;
    public bool AutoStopEnabled { get; set; } = true;
    public bool AutoResetEnabled { get; set; } = true;
    public bool FirstMapAutoReset { get; set; } = true;
    public bool AutoSplitOnLevelTrans { get; set; } = true;
    public bool AutoSplitOnGenericMap { get; set; } = false;
    public bool AutoSplitOnSpecial { get; set; } = true;
    public bool UseMTL { get; set; } = false;
    public string MTLModeSetting { get; set; } = "Allow"; // "Allow" or "Block"
    public int SplitInterval { get; set; } = 1;
    public bool UseSplitInterval { get; set; } = true;
    public bool ResetMapTransitions { get; set; } = false;
    public bool HoldUntilPause { get; set; } = true;
    public bool ServerInitialTicks { get; set; } = false;
    public int SLPenalty { get; set; } = 1;
    public bool CountEngineTicks { get; set; } = true;
    public bool CountPauses { get; set; } = true;
    public bool CountDisconnects { get; set; } = false;
    public bool CountInactive { get; set; } = false;
    public bool CountAutomatic { get; set; } = true;
    public bool SetGameTimeOnLaunch { get; set; } = true;
    public bool SplitInstead { get; set; } = false;
    public bool AllowAdditionalAutoStart { get; set; } = false;
    public string AddAutoStartType { get; set; } = "NewGame"; // "NewGame", "Save", "Transition"
    public string StartMap { get; set; } = string.Empty;
    public List<(string From, string To)> MapTransitions { get; set; } = [];

    // Preserve any extra Windows SourceSplit XML tags untouched for round-trip .lss compatibility
    private readonly Dictionary<string, string> _preservedXml = new(StringComparer.OrdinalIgnoreCase);

    // Live UI controls (rendered natively in Avalonia via WinFormsControlHost)
    private readonly Label _statusLabel;
    private readonly Label _permissionLabel;
    private readonly CheckBox _chkAutoStart;
    private readonly CheckBox _chkAutoSplit;
    private readonly CheckBox _chkAutoStop;
    private readonly CheckBox _chkAutoReset;
    private readonly CheckBox _chkFirstMapReset;
    private readonly CheckBox _chkUseMtl;
    private readonly CheckBox _chkCountPauses;
    private readonly CheckBox _chkResetTransitions;
    private readonly CheckBox _chkSetGameTime;
    private readonly TextBox _txtStartMap;
    private readonly TextBox _txtMtl;

    public SourceSplitLinuxSettings()
    {
        Size = new Size(520, 440);

        int y = 8;
        _statusLabel = new Label
        {
            Text = "Status: Waiting for Source Engine game (hl2_linux / hl2.exe / portal / bms)...",
            Location = new Point(10, y),
            Size = new Size(495, 36)
        };
        Controls.Add(_statusLabel);
        y += 40;

        _permissionLabel = new Label
        {
            Text = BuildPermissionStatusText(),
            Location = new Point(10, y),
            Size = new Size(495, 36)
        };
        Controls.Add(_permissionLabel);
        y += 42;

        _chkAutoStart = AddCheck("Auto-Start (HL2 train start / Start Map)", AutoStartEnabled, 10, ref y, v => AutoStartEnabled = v);
        _chkAutoSplit = AddCheck("Auto-Split on Map Transitions", AutoSplitEnabled, 10, ref y, v => AutoSplitEnabled = v);
        _chkUseMtl = AddCheck("Use Map Transition List (MTL from splits)", UseMTL, 10, ref y, v => UseMTL = v);
        _chkAutoStop = AddCheck("Auto-Stop on Final Map Ending", AutoStopEnabled, 10, ref y, v => AutoStopEnabled = v);
        _chkAutoReset = AddCheck("Auto-Reset on New Game", AutoResetEnabled, 10, ref y, v => AutoResetEnabled = v);
        _chkFirstMapReset = AddCheck("Auto-Reset when Returning to First Map", FirstMapAutoReset, 10, ref y, v => FirstMapAutoReset = v);
        _chkCountPauses = AddCheck("Count Pauses in Game Time", CountPauses, 10, ref y, v => CountPauses = v);
        _chkResetTransitions = AddCheck("Allow Re-splitting Same Transition on Reload", ResetMapTransitions, 10, ref y, v => ResetMapTransitions = v);
        _chkSetGameTime = AddCheck("Switch Timing Method to Game Time on Attach", SetGameTimeOnLaunch, 10, ref y, v => SetGameTimeOnLaunch = v);

        var lblStart = new Label { Text = "Custom Start Map (optional, e.g. d1_trainstation_01):", Location = new Point(10, y + 4), Size = new Size(280, 20) };
        _txtStartMap = new TextBox { Text = StartMap, Location = new Point(295, y), Size = new Size(205, 24) };
        _txtStartMap.TextChanged += (_, _) => StartMap = (_txtStartMap.Text ?? string.Empty).Trim().ToLowerInvariant();
        Controls.Add(lblStart);
        Controls.Add(_txtStartMap);
        y += 32;

        var lblMtl = new Label { Text = "Map Transition List (from,to|from,to):", Location = new Point(10, y), Size = new Size(495, 20) };
        y += 22;
        _txtMtl = new TextBox { Text = FormatMapTransitionList(), Location = new Point(10, y), Size = new Size(490, 56), Multiline = true };
        _txtMtl.TextChanged += (_, _) => MapTransitions = ParseMapTransitionList(_txtMtl.Text);
        Controls.Add(lblMtl);
        Controls.Add(_txtMtl);
    }

    private CheckBox AddCheck(string text, bool initial, int x, ref int y, Action<bool> setter)
    {
        var chk = new CheckBox { Text = text, Checked = initial, Location = new Point(x, y), Size = new Size(490, 22) };
        chk.CheckedChanged += (_, _) => setter(chk.Checked);
        Controls.Add(chk);
        y += 25;
        return chk;
    }

    private static string BuildPermissionStatusText()
    {
        if (LinuxProcessMemory.HasMemoryReadPermission())
        {
            return "Memory Access: OK (ready for native Linux & Proton games)";
        }
        return $"Memory Access BLOCKED (ptrace_scope={LinuxProcessMemory.GetPtraceScope()}): run {LinuxProcessMemory.GetPtraceFixCommand()}";
    }

    public void UpdateLiveStatus(string statusText)
    {
        _statusLabel.Text = statusText ?? string.Empty;
        _permissionLabel.Text = BuildPermissionStatusText();
    }

    public bool ShouldSplitTransition(string fromMap, string toMap)
    {
        if (!AutoSplitEnabled || !AutoSplitOnLevelTrans) return false;
        if (string.IsNullOrWhiteSpace(fromMap) || string.IsNullOrWhiteSpace(toMap)) return false;

        string f = SourceEngineScanner.NormalizeMapName(fromMap);
        string t = SourceEngineScanner.NormalizeMapName(toMap);
        if (string.IsNullOrEmpty(f) || string.IsNullOrEmpty(t) || f == t) return false;

        // Ignore background menu maps
        if (f.StartsWith("background", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("background", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!UseMTL || MapTransitions.Count == 0)
        {
            return true;
        }

        bool matched = MapTransitions.Any(pair =>
            (pair.From == "*" || string.Equals(pair.From, f, StringComparison.OrdinalIgnoreCase))
            && (pair.To == "*" || string.Equals(pair.To, t, StringComparison.OrdinalIgnoreCase)));

        bool isBlock = string.Equals(MTLModeSetting, "Block", StringComparison.OrdinalIgnoreCase)
            || string.Equals(MTLModeSetting, "Disallow", StringComparison.OrdinalIgnoreCase);
        return isBlock ? !matched : matched;
    }

    public static List<(string From, string To)> ParseMapTransitionList(string raw)
    {
        var list = new List<(string From, string To)>();
        if (string.IsNullOrWhiteSpace(raw)) return list;

        foreach (string entry in raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = entry.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && !string.IsNullOrEmpty(parts[0]) && !string.IsNullOrEmpty(parts[1]))
            {
                list.Add((parts[0].ToLowerInvariant(), parts[1].ToLowerInvariant()));
            }
        }
        return list;
    }

    public string FormatMapTransitionList()
        => string.Join("|", MapTransitions.Select(p => $"{p.From},{p.To}"));

    public XmlNode GetSettings(XmlDocument doc)
    {
        XmlElement root = doc.CreateElement("AutoSplitterSettings");

        // Write preserved unknown SourceSplit elements first so .lss stays 100% compatible with Windows SourceSplit
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AutoSplitEnabled", "SplitInterval", "UseSplitInterval", "UseMTL", "MTLModeSetting",
            "AutoSplitOnLevelTrans", "AutoSplitOnGenericMap", "AutoSplitOnSpecial",
            "AutoStartEnabled", "AutoStopEnabled", "AutoResetEnabled", "FirstMapAutoReset",
            "StartMap", "AddAutoStartType", "AllowAdditionalAutoStart", "SplitInstead",
            "ResetMapTransitions", "HoldUntilPause", "ServerInitialTicks", "SLPenalty",
            "CountEngineTicks", "CountPauses", "CountDisconnects", "CountInactive", "CountAutomatic",
            "SetGameTimeOnLaunch", "MapTransitionList"
        };

        SettingsHelper.CreateSetting(doc, root, "Version", _preservedXml.TryGetValue("Version", out var v) ? v : "3.3.4.5");
        SettingsHelper.CreateSetting(doc, root, "AutoSplitEnabled", AutoSplitEnabled);
        SettingsHelper.CreateSetting(doc, root, "SplitInterval", SplitInterval);
        SettingsHelper.CreateSetting(doc, root, "UseSplitInterval", UseSplitInterval);
        SettingsHelper.CreateSetting(doc, root, "UseMTL", UseMTL);
        SettingsHelper.CreateSetting(doc, root, "MTLModeSetting", MTLModeSetting);
        SettingsHelper.CreateSetting(doc, root, "AutoSplitOnLevelTrans", AutoSplitOnLevelTrans);
        SettingsHelper.CreateSetting(doc, root, "AutoSplitOnGenericMap", AutoSplitOnGenericMap);
        SettingsHelper.CreateSetting(doc, root, "AutoSplitOnSpecial", AutoSplitOnSpecial);
        SettingsHelper.CreateSetting(doc, root, "AutoStartEnabled", AutoStartEnabled);
        SettingsHelper.CreateSetting(doc, root, "AutoStopEnabled", AutoStopEnabled);
        SettingsHelper.CreateSetting(doc, root, "AutoResetEnabled", AutoResetEnabled);
        SettingsHelper.CreateSetting(doc, root, "FirstMapAutoReset", FirstMapAutoReset);
        SettingsHelper.CreateSetting(doc, root, "StartMap", StartMap ?? string.Empty);
        SettingsHelper.CreateSetting(doc, root, "AddAutoStartType", AddAutoStartType ?? "NewGame");
        SettingsHelper.CreateSetting(doc, root, "AllowAdditionalAutoStart", AllowAdditionalAutoStart);
        SettingsHelper.CreateSetting(doc, root, "SplitInstead", SplitInstead);
        SettingsHelper.CreateSetting(doc, root, "ResetMapTransitions", ResetMapTransitions);
        SettingsHelper.CreateSetting(doc, root, "HoldUntilPause", HoldUntilPause);
        SettingsHelper.CreateSetting(doc, root, "ServerInitialTicks", ServerInitialTicks);
        SettingsHelper.CreateSetting(doc, root, "SLPenalty", SLPenalty);
        SettingsHelper.CreateSetting(doc, root, "CountEngineTicks", CountEngineTicks);
        SettingsHelper.CreateSetting(doc, root, "CountPauses", CountPauses);
        SettingsHelper.CreateSetting(doc, root, "CountDisconnects", CountDisconnects);
        SettingsHelper.CreateSetting(doc, root, "CountInactive", CountInactive);
        SettingsHelper.CreateSetting(doc, root, "CountAutomatic", CountAutomatic);
        SettingsHelper.CreateSetting(doc, root, "SetGameTimeOnLaunch", SetGameTimeOnLaunch);
        SettingsHelper.CreateSetting(doc, root, "MapTransitionList", FormatMapTransitionList());

        foreach (var kv in _preservedXml)
        {
            if (kv.Key.Equals("Version", StringComparison.OrdinalIgnoreCase) || known.Contains(kv.Key))
                continue;
            var el = doc.CreateElement(kv.Key);
            el.InnerXml = kv.Value;
            root.AppendChild(el);
        }

        return root;
    }

    public void SetSettings(XmlNode settings)
    {
        if (settings == null) return;

        _preservedXml.Clear();
        foreach (XmlNode child in settings.ChildNodes)
        {
            if (child is XmlElement el)
            {
                _preservedXml[el.Name] = el.InnerXml;
            }
        }

        AutoSplitEnabled = ReadBool(settings, "AutoSplitEnabled", AutoSplitEnabled);
        SplitInterval = Math.Max(1, ReadInt(settings, "SplitInterval", SplitInterval));
        UseSplitInterval = ReadBool(settings, "UseSplitInterval", UseSplitInterval);
        UseMTL = ReadBool(settings, "UseMTL", UseMTL);
        MTLModeSetting = ReadString(settings, "MTLModeSetting", MTLModeSetting);
        AutoSplitOnLevelTrans = ReadBool(settings, "AutoSplitOnLevelTrans", AutoSplitOnLevelTrans);
        AutoSplitOnGenericMap = ReadBool(settings, "AutoSplitOnGenericMap", AutoSplitOnGenericMap);
        AutoSplitOnSpecial = ReadBool(settings, "AutoSplitOnSpecial", AutoSplitOnSpecial);
        AutoStartEnabled = ReadBool(settings, "AutoStartEnabled", AutoStartEnabled);
        AutoStopEnabled = ReadBool(settings, "AutoStopEnabled", AutoStopEnabled);
        AutoResetEnabled = ReadBool(settings, "AutoResetEnabled", AutoResetEnabled);
        FirstMapAutoReset = ReadBool(settings, "FirstMapAutoReset", FirstMapAutoReset);
        StartMap = ReadString(settings, "StartMap", StartMap).Trim().ToLowerInvariant();
        AddAutoStartType = ReadString(settings, "AddAutoStartType", AddAutoStartType).Trim();
        AllowAdditionalAutoStart = ReadBool(settings, "AllowAdditionalAutoStart", AllowAdditionalAutoStart);
        SplitInstead = ReadBool(settings, "SplitInstead", SplitInstead);
        ResetMapTransitions = ReadBool(settings, "ResetMapTransitions", ResetMapTransitions);
        HoldUntilPause = ReadBool(settings, "HoldUntilPause", HoldUntilPause);
        ServerInitialTicks = ReadBool(settings, "ServerInitialTicks", ServerInitialTicks);
        SLPenalty = Math.Max(0, ReadInt(settings, "SLPenalty", SLPenalty));
        CountEngineTicks = ReadBool(settings, "CountEngineTicks", CountEngineTicks);
        CountPauses = ReadBool(settings, "CountPauses", CountPauses);
        CountDisconnects = ReadBool(settings, "CountDisconnects", CountDisconnects);
        CountInactive = ReadBool(settings, "CountInactive", CountInactive);
        CountAutomatic = ReadBool(settings, "CountAutomatic", CountAutomatic);
        SetGameTimeOnLaunch = ReadBool(settings, "SetGameTimeOnLaunch", SetGameTimeOnLaunch);
        MapTransitions = ParseMapTransitionList(ReadString(settings, "MapTransitionList", string.Empty));

        SyncControlsFromProperties();
    }

    private void SyncControlsFromProperties()
    {
        _chkAutoStart.Checked = AutoStartEnabled;
        _chkAutoSplit.Checked = AutoSplitEnabled;
        _chkAutoStop.Checked = AutoStopEnabled;
        _chkAutoReset.Checked = AutoResetEnabled;
        _chkFirstMapReset.Checked = FirstMapAutoReset;
        _chkUseMtl.Checked = UseMTL;
        _chkCountPauses.Checked = CountPauses;
        _chkResetTransitions.Checked = ResetMapTransitions;
        _chkSetGameTime.Checked = SetGameTimeOnLaunch;
        _txtStartMap.Text = StartMap ?? string.Empty;
        _txtMtl.Text = FormatMapTransitionList();
    }

    private static bool ReadBool(XmlNode parent, string name, bool fallback)
    {
        string txt = parent[name]?.InnerText?.Trim();
        return bool.TryParse(txt, out bool v) ? v : fallback;
    }

    private static int ReadInt(XmlNode parent, string name, int fallback)
    {
        string txt = parent[name]?.InnerText?.Trim();
        return int.TryParse(txt, out int v) ? v : fallback;
    }

    private static string ReadString(XmlNode parent, string name, string fallback)
        => parent[name]?.InnerText ?? fallback;
}
