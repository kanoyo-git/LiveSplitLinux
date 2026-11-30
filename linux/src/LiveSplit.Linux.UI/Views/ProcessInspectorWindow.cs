using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiveSplit.Linux.Native.Process;
using LiveSplit.Linux.UI.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace LiveSplit.Linux.UI.Views;

/// <summary>
/// Live diagnostic inspector for Native Linux (ELF) and Proton/Wine (PE32/PE32+ WoW64) games.
/// Lets speedrunners verify process matching, architecture detection, and module addresses/sizes for ASL/ASR scripts.
/// </summary>
public sealed class ProcessInspectorWindow : Window
{
    private readonly TextBox _searchBox;
    private readonly CheckBox _protonOnlyCheck;
    private readonly ListBox _processList;
    private readonly ListBox _moduleList;
    private readonly TextBlock _detailsText;
    private List<LinuxProcessInfo> _allProcesses = [];
    private List<LinuxProcessInfo> _filtered = [];

    public ProcessInspectorWindow()
    {
        Title = L10n.T("Linux & Proton Process / Module Inspector");
        Width = 860;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _searchBox = new TextBox { Watermark = L10n.T("Filter processes (e.g. hl2_linux, hl.exe, Hollow Knight)..."), Width = 360 };
        _protonOnlyCheck = new CheckBox { Content = L10n.T("Proton / Wine only"), VerticalAlignment = VerticalAlignment.Center };
        var refreshBtn = new Button { Content = L10n.T("Refresh") };

        _processList = new ListBox { FontFamily = new FontFamily("Monospace"), FontSize = 12 };
        _moduleList = new ListBox { FontFamily = new FontFamily("Monospace"), FontSize = 12 };
        _detailsText = new TextBlock { FontFamily = new FontFamily("Monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };

        bool hasPerm = LinuxProcessMemory.HasMemoryReadPermission();
        int ptraceScope = LinuxProcessMemory.GetPtraceScope();
        var banner = new Border
        {
            Background = hasPerm
                ? new SolidColorBrush(Color.FromRgb(26, 62, 38))
                : new SolidColorBrush(Color.FromRgb(82, 54, 24)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(0, 0, 0, 8),
            Child = new SelectableTextBlock
            {
                Text = hasPerm
                    ? $"Memory access OK ({(LinuxProcessMemory.HasCapSysPtrace() ? "CAP_SYS_PTRACE enabled" : "ptrace_scope = 0")}) — process_vm_readv ready for native & Proton games"
                    : $"Warning: kernel.yama.ptrace_scope = {ptraceScope}. To read memory of games for auto-splitters, run: {LinuxProcessMemory.GetPtraceFixCommand()}  (or sudo sysctl -w kernel.yama.ptrace_scope=0)",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12
            }
        };

        var topBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 8) };
        topBar.Children.Add(_searchBox);
        topBar.Children.Add(_protonOnlyCheck);
        topBar.Children.Add(refreshBtn);

        var splitGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1*,1.4*"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };

        var leftHeader = new TextBlock { Text = L10n.T("Detected Processes"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 8, 4) };
        var rightHeader = new TextBlock { Text = L10n.T("Loaded Modules (ELF / PE32 / PE32+)"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 0, 0, 4) };
        Grid.SetRow(leftHeader, 0); Grid.SetColumn(leftHeader, 0);
        Grid.SetRow(rightHeader, 0); Grid.SetColumn(rightHeader, 1);

        var leftBorder = new Border { BorderBrush = Brushes.DimGray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0), Child = _processList };
        var rightBorder = new Border { BorderBrush = Brushes.DimGray, BorderThickness = new Thickness(1), Margin = new Thickness(6, 0, 0, 0), Child = _moduleList };
        Grid.SetRow(leftBorder, 1); Grid.SetColumn(leftBorder, 0);
        Grid.SetRow(rightBorder, 1); Grid.SetColumn(rightBorder, 1);

        var detailsBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(28, 30, 36)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 8, 0, 0),
            Child = _detailsText
        };
        Grid.SetRow(detailsBorder, 2); Grid.SetColumnSpan(detailsBorder, 2);

        splitGrid.Children.Add(leftHeader);
        splitGrid.Children.Add(rightHeader);
        splitGrid.Children.Add(leftBorder);
        splitGrid.Children.Add(rightBorder);
        splitGrid.Children.Add(detailsBorder);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(banner, Dock.Top);
        DockPanel.SetDock(topBar, Dock.Top);
        root.Children.Add(banner);
        root.Children.Add(topBar);
        root.Children.Add(splitGrid);
        Content = root;

        refreshBtn.Click += (_, _) => RefreshProcesses();
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        _protonOnlyCheck.IsCheckedChanged += (_, _) => ApplyFilter();
        _processList.SelectionChanged += (_, _) => InspectSelectedProcess();

        RefreshProcesses();
    }

    private void RefreshProcesses()
    {
        _allProcesses = LinuxProcessDiscovery.ListAllProcesses()
            .OrderByDescending(p => p.IsWineOrProton)
            .ThenBy(p => p.ExecutableName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string q = (_searchBox.Text ?? string.Empty).Trim();
        bool protonOnly = _protonOnlyCheck.IsChecked == true;

        _filtered = _allProcesses
            .Where(p => (!protonOnly || p.IsWineOrProton)
                     && (string.IsNullOrEmpty(q)
                         || p.ExecutableName.Contains(q, StringComparison.OrdinalIgnoreCase)
                         || (p.CommandLine?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();

        _processList.ItemsSource = _filtered
            .Select(p => $"{p.Pid,7}  {(p.IsWineOrProton ? "[PROTON]" : "[NATIVE]")}  {p.ExecutableName}")
            .ToList();
    }

    private void InspectSelectedProcess()
    {
        int idx = _processList.SelectedIndex;
        if (idx < 0 || idx >= _filtered.Count) return;

        var p = _filtered[idx];
        var mods = LinuxModuleEnumerator.EnumerateModules(p.Pid, p);
        bool is64 = LinuxModuleEnumerator.IsProcess64Bit(p.Pid, p);

        _detailsText.Text =
            $"PID: {p.Pid}   ASL State Name: \"{p.NormalizedName}\"   Type: {(p.IsWineOrProton ? "Proton/Wine (PE)" : "Native Linux (ELF)")}   Arch: {(is64 ? "64-bit" : "32-bit (WoW64/x86)")}\n" +
            $"Executable: {p.WindowsExePath ?? p.LinuxExePath ?? p.Comm}\n" +
            (p.IsWineOrProton ? $"WinePrefix: {p.WinePrefix ?? "(default)"}\n" : string.Empty) +
            (LinuxProcessMemory.HasPtracePermissionError ? $"Note: {LinuxProcessMemory.LastPermissionErrorMessage}" : $"Modules Found: {mods.Length}");

        _moduleList.ItemsSource = mods
            .Select(m => $"{(m.IsPeModule ? "[PE]" : "[ELF]"),5} {(m.Is64Bit ? "64" : "32")}b  0x{m.BaseAddress.ToInt64():X12}  Size: 0x{m.ModuleMemorySize:X8}  {m.ModuleName}")
            .ToList();
    }
}
