using LiveSplit.Linux.Native.Process;
using LiveSplit.UI;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Xml;

namespace LiveSplit.BunnySplit.Linux;

public sealed class BunnySplitLinuxSettings : UserControl
{
    public static readonly HashSet<string> Hl1ChapterMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "c1a0", "c1a1", "c1a2", "c1a3", "c1a4",
        "c2a1", "c2a2", "c2a3", "c2a4", "c2a4d", "c2a5",
        "c3a1", "c3a2e", "c3a2",
        "c4a1", "c4a1a", "c4a2", "c4a3"
    };

    public static readonly HashSet<string> Op4ChapterMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "of1a1", "of1a5", "of2a1", "of2a4", "of3a1", "of3a4", "of4a1", "of4a4", "of5a1", "of6a1", "of6a4"
    };

    public static readonly HashSet<string> BsChapterMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "ba_security1", "ba_canal1", "ba_yard1", "ba_xen1", "ba_power1", "ba_teleport2"
    };

    public bool EnableAutoSplit { get; set; } = true;
    public bool AutoStartEnabled { get; set; } = true;
    public bool AutoResetEnabled { get; set; } = true;
    public bool SplitOnHL1Chapters { get; set; } = true;
    public bool SplitOnOP4Chapters { get; set; } = false;
    public bool SplitOnBSChapters { get; set; } = false;
    public bool SplitOnEveryMap { get; set; } = false;
    public bool SplitOnGameEnd { get; set; } = true;
    public bool SplitOnMaps { get; set; } = false;
    public List<string> CustomMaps { get; set; } = [];

    private readonly Label _statusLabel;
    private readonly Label _permLabel;
    private readonly CheckBox _chkEnable;
    private readonly CheckBox _chkAutoStart;
    private readonly CheckBox _chkAutoReset;
    private readonly CheckBox _chkHl1;
    private readonly CheckBox _chkOp4;
    private readonly CheckBox _chkBs;
    private readonly CheckBox _chkEveryMap;
    private readonly TextBox _txtCustomMaps;

    public BunnySplitLinuxSettings()
    {
        Size = new Size(500, 380);
        int y = 8;

        _statusLabel = new Label
        {
            Text = "Waiting for Half-Life 1 (hl.exe / hl_linux) or Bunnymod XT...",
            Location = new Point(10, y),
            Size = new Size(475, 34)
        };
        Controls.Add(_statusLabel);
        y += 38;

        _permLabel = new Label
        {
            Text = BuildPermissionText(),
            Location = new Point(10, y),
            Size = new Size(475, 34)
        };
        Controls.Add(_permLabel);
        y += 38;

        _chkEnable = AddCheck("Enable Auto-Split", EnableAutoSplit, ref y, v => EnableAutoSplit = v);
        _chkAutoStart = AddCheck("Auto-Start on First Map (c0a0 / of0a0 / ba_tram1)", AutoStartEnabled, ref y, v => AutoStartEnabled = v);
        _chkAutoReset = AddCheck("Auto-Reset on New Game / First Map", AutoResetEnabled, ref y, v => AutoResetEnabled = v);
        _chkHl1 = AddCheck("Split on Half-Life chapters", SplitOnHL1Chapters, ref y, v => SplitOnHL1Chapters = v);
        _chkOp4 = AddCheck("Split on Opposing Force chapters", SplitOnOP4Chapters, ref y, v => SplitOnOP4Chapters = v);
        _chkBs = AddCheck("Split on Blue Shift chapters", SplitOnBSChapters, ref y, v => SplitOnBSChapters = v);
        _chkEveryMap = AddCheck("Split on every map change", SplitOnEveryMap, ref y, v => SplitOnEveryMap = v);

        var lblCustom = new Label { Text = "Custom Split Maps (comma-separated, optional):", Location = new Point(10, y + 4), Size = new Size(470, 20) };
        y += 24;
        _txtCustomMaps = new TextBox { Text = string.Join(", ", CustomMaps), Location = new Point(10, y), Size = new Size(470, 48), Multiline = true };
        _txtCustomMaps.TextChanged += (_, _) =>
        {
            CustomMaps = (_txtCustomMaps.Text ?? string.Empty)
                .Split([',', '\n', '\r', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToLowerInvariant())
                .Distinct()
                .ToList();
            SplitOnMaps = CustomMaps.Count > 0;
        };
        Controls.Add(lblCustom);
        Controls.Add(_txtCustomMaps);
    }

    private CheckBox AddCheck(string text, bool initial, ref int y, Action<bool> setter)
    {
        var cb = new CheckBox { Text = text, Checked = initial, Location = new Point(10, y), Size = new Size(470, 22) };
        cb.CheckedChanged += (_, _) => setter(cb.Checked);
        Controls.Add(cb);
        y += 25;
        return cb;
    }

    private static string BuildPermissionText() =>
        LinuxProcessMemory.HasMemoryReadPermission()
            ? "Memory Access: OK (ready for native Linux hl_linux & Proton hl.exe)"
            : $"Memory Access BLOCKED (ptrace_scope={LinuxProcessMemory.GetPtraceScope()}): run {LinuxProcessMemory.GetPtraceFixCommand()}";

    public void UpdateStatus(string text)
    {
        _statusLabel.Text = text ?? string.Empty;
        _permLabel.Text = BuildPermissionText();
    }

    public bool ShouldSplitMap(string newMap)
    {
        if (!EnableAutoSplit || string.IsNullOrWhiteSpace(newMap)) return false;
        string m = newMap.Trim().ToLowerInvariant();
        if (SplitOnEveryMap) return true;
        if (SplitOnHL1Chapters && Hl1ChapterMaps.Contains(m)) return true;
        if (SplitOnOP4Chapters && Op4ChapterMaps.Contains(m)) return true;
        if (SplitOnBSChapters && BsChapterMaps.Contains(m)) return true;
        if (SplitOnMaps && CustomMaps.Contains(m, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    public XmlNode GetSettings(XmlDocument doc)
    {
        XmlElement root = doc.CreateElement("AutoSplitterSettings");
        SettingsHelper.CreateSetting(doc, root, "EnableAutoSplit", EnableAutoSplit);
        SettingsHelper.CreateSetting(doc, root, "AutoStartEnabled", AutoStartEnabled);
        SettingsHelper.CreateSetting(doc, root, "AutoResetEnabled", AutoResetEnabled);
        SettingsHelper.CreateSetting(doc, root, "SplitOnHL1Chapters", SplitOnHL1Chapters);
        SettingsHelper.CreateSetting(doc, root, "SplitOnOP4Chapters", SplitOnOP4Chapters);
        SettingsHelper.CreateSetting(doc, root, "SplitOnBSChapters", SplitOnBSChapters);
        SettingsHelper.CreateSetting(doc, root, "SplitOnEveryMap", SplitOnEveryMap);
        SettingsHelper.CreateSetting(doc, root, "SplitOnGameEnd", SplitOnGameEnd);
        SettingsHelper.CreateSetting(doc, root, "SplitOnMaps", SplitOnMaps);
        SettingsHelper.CreateSetting(doc, root, "SplitOnMapsList", string.Join(",", CustomMaps));
        return root;
    }

    public void SetSettings(XmlNode settings)
    {
        if (settings == null) return;
        EnableAutoSplit = ReadBool(settings, "EnableAutoSplit", EnableAutoSplit);
        AutoStartEnabled = ReadBool(settings, "AutoStartEnabled", AutoStartEnabled);
        AutoResetEnabled = ReadBool(settings, "AutoResetEnabled", AutoResetEnabled);
        SplitOnHL1Chapters = ReadBool(settings, "SplitOnHL1Chapters", SplitOnHL1Chapters);
        SplitOnOP4Chapters = ReadBool(settings, "SplitOnOP4Chapters", SplitOnOP4Chapters);
        SplitOnBSChapters = ReadBool(settings, "SplitOnBSChapters", SplitOnBSChapters);
        SplitOnEveryMap = ReadBool(settings, "SplitOnEveryMap", SplitOnEveryMap);
        SplitOnGameEnd = ReadBool(settings, "SplitOnGameEnd", SplitOnGameEnd);
        SplitOnMaps = ReadBool(settings, "SplitOnMaps", SplitOnMaps);

        string rawMaps = settings["SplitOnMapsList"]?.InnerText ?? string.Empty;
        CustomMaps = rawMaps
            .Split([',', '|', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .Distinct()
            .ToList();

        _chkEnable.Checked = EnableAutoSplit;
        _chkAutoStart.Checked = AutoStartEnabled;
        _chkAutoReset.Checked = AutoResetEnabled;
        _chkHl1.Checked = SplitOnHL1Chapters;
        _chkOp4.Checked = SplitOnOP4Chapters;
        _chkBs.Checked = SplitOnBSChapters;
        _chkEveryMap.Checked = SplitOnEveryMap;
        _txtCustomMaps.Text = string.Join(", ", CustomMaps);
    }

    private static bool ReadBool(XmlNode parent, string name, bool fallback)
    {
        string txt = parent[name]?.InnerText?.Trim();
        return bool.TryParse(txt, out bool v) ? v : fallback;
    }
}
