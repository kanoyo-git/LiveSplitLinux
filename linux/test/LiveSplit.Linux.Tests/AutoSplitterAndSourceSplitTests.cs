using LiveSplit.BunnySplit.Linux;
using LiveSplit.Linux.Native.Process;
using LiveSplit.Localization;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;
using LiveSplit.Options.SettingsFactories;
using LiveSplit.Server;
using LiveSplit.SourceSplit.Linux;
using LiveSplit.UI.Components;
using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using Xunit;

namespace LiveSplit.Linux.Tests;

public class AutoSplitterAndSourceSplitTests
{
    private const string SampleAutoSplittersXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <AutoSplitters>
          <AutoSplitter>
            <Games>
              <Game>Half-Life 2</Game>
              <Game>Half-Life 2 Category Extensions</Game>
              <Game>Half-Life 2: Ghosting Mod</Game>
              <Game>Portal</Game>
            </Games>
            <URLs>
              <URL>https://raw.githubusercontent.com/thisis2838/SourceSplit/master/update/Components/LiveSplit.SourceSplit.dll</URL>
            </URLs>
            <Type>Component</Type>
            <ShowInLayoutEditor />
            <Description>Game Time and Auto Splitting are available. (By Fatalis and 2838)</Description>
            <Website>https://github.com/thisis2838/SourceSplit/blob/master/README.md</Website>
          </AutoSplitter>
          <AutoSplitter>
            <Games>
              <Game>Celeste</Game>
            </Games>
            <URLs>
              <URL>https://example.com/celeste.asl</URL>
            </URLs>
            <Type>Script</Type>
            <Description>Celeste Auto Splitter</Description>
            <AutoSplittingRuntime>
              <URL>https://example.com/celeste.wasm</URL>
              <Description>Celeste WASM Auto Splitter</Description>
              <Website>https://example.com/celeste</Website>
            </AutoSplittingRuntime>
          </AutoSplitter>
        </AutoSplitters>
        """;

    [Fact]
    public void AutoSplitterFactory_ResolvesHalfLife2AndWasmRuntimeFromXml()
    {
        var doc = new XmlDocument();
        doc.LoadXml(SampleAutoSplittersXml);
        AutoSplitterFactory.Instance.LoadFromXmlDocument(doc);

        AutoSplitter hl2 = AutoSplitterFactory.Instance.Create("Half-Life 2");
        Assert.NotNull(hl2);
        Assert.Equal(AutoSplitterType.Component, hl2.Type);
        Assert.Equal("LiveSplit.SourceSplit.dll", hl2.FileName);
        Assert.Contains("Fatalis", hl2.Description);

        // Case-insensitive + whitespace-trimmed matching
        AutoSplitter ghosting = AutoSplitterFactory.Instance.Create("  half-life 2: ghosting mod ");
        Assert.NotNull(ghosting);
        Assert.Equal("LiveSplit.SourceSplit.dll", ghosting.FileName);

        // Separate clones per Create call
        Assert.NotSame(hl2, ghosting);

        AutoSplitter celeste = AutoSplitterFactory.Instance.Create("Celeste");
        Assert.NotNull(celeste);
        Assert.Equal(AutoSplitterType.Script, celeste.Type);
        Assert.NotNull(celeste.AutoSplittingRuntime);
        Assert.Equal("https://example.com/celeste.wasm", celeste.AutoSplittingRuntime.URL);
    }

    [Fact]
    public void AutoSplitter_ActivatesNativeSourceSplitLinuxOverride()
    {
        var doc = new XmlDocument();
        doc.LoadXml(SampleAutoSplittersXml);
        AutoSplitterFactory.Instance.LoadFromXmlDocument(doc);

        ComponentManager.EnsureFactoriesLoaded();
        ComponentManager.ComponentFactories[AutoSplitter.NativeSourceSplitComponentDll] = new SourceSplitLinuxFactory();

        AutoSplitter hl2 = AutoSplitterFactory.Instance.Create("Half-Life 2");
        Assert.NotNull(hl2);
        Assert.True(hl2.HasNativeLinuxOverride);

        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "Any%" };
        run.AddSegment("Point Insertion");
        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());

        hl2.Activate(state);
        Assert.True(hl2.IsActivated);
        Assert.IsType<SourceSplitLinuxComponent>(hl2.Component);
        Assert.Contains("SourceSplit", hl2.Component.ComponentName);

        hl2.Deactivate();
        Assert.False(hl2.IsActivated);
    }

    [Fact]
    public void SourceSplitLinuxSettings_RoundTripsWindowsSourceSplitXmlAndMapTransitionList()
    {
        const string xmlText = """
            <AutoSplitterSettings gameName="Half-Life 2">
              <Version>3.3.4.5</Version>
              <AutoSplitEnabled>True</AutoSplitEnabled>
              <SplitInterval>1</SplitInterval>
              <UseSplitInterval>True</UseSplitInterval>
              <UseMTL>True</UseMTL>
              <MTLModeSetting>Allow</MTLModeSetting>
              <AutoSplitOnLevelTrans>True</AutoSplitOnLevelTrans>
              <AutoStartEnabled>True</AutoStartEnabled>
              <AutoStopEnabled>True</AutoStopEnabled>
              <AutoResetEnabled>True</AutoResetEnabled>
              <FirstMapAutoReset>True</FirstMapAutoReset>
              <CountEngineTicks>True</CountEngineTicks>
              <CountPauses>True</CountPauses>
              <SLPenalty>1</SLPenalty>
              <MapTransitionList>d1_trainstation_04,d1_trainstation_05|d1_trainstation_06,d1_canals_01|d3_citadel_05,d3_breen_01</MapTransitionList>
            </AutoSplitterSettings>
            """;

        var doc = new XmlDocument();
        doc.LoadXml(xmlText);

        var settings = new SourceSplitLinuxSettings();
        settings.SetSettings(doc.DocumentElement);

        Assert.True(settings.UseMTL);
        Assert.Equal("Allow", settings.MTLModeSetting);
        Assert.Equal(3, settings.MapTransitions.Count);
        Assert.True(settings.ShouldSplitTransition("d1_trainstation_04", "d1_trainstation_05"));
        Assert.True(settings.ShouldSplitTransition("maps/d1_trainstation_06.bsp", "d1_canals_01"));
        Assert.False(settings.ShouldSplitTransition("d1_trainstation_01", "d1_trainstation_02"));
        Assert.False(settings.ShouldSplitTransition("background01", "d1_trainstation_01"));

        // Block mode inverts the transition list
        settings.MTLModeSetting = "Block";
        Assert.False(settings.ShouldSplitTransition("d1_trainstation_04", "d1_trainstation_05"));
        Assert.True(settings.ShouldSplitTransition("d1_trainstation_01", "d1_trainstation_02"));

        // Round-trip preserves extra Windows SourceSplit tags like SLPenalty
        var outDoc = new XmlDocument();
        XmlNode saved = settings.GetSettings(outDoc);
        Assert.Equal("1", saved["SLPenalty"]?.InnerText);
        Assert.Contains("d1_trainstation_04,d1_trainstation_05", saved["MapTransitionList"]?.InnerText);
    }

    [Fact]
    public void SourceSplitLinuxComponent_ChangeLevelSplitsExactlyOncePerMap()
    {
        // Regression: on ChangeLevelSP the engine reports HostStateLevelName = next map while MapName still holds
        // the old one for a tick. That used to split "01 -> 02" and then, in the same tick, "02 -> 01" again.
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2 Category Extensions", CategoryName = "Every Map" };
        run.AddSegment("d1_trainstation_01");
        run.AddSegment("d1_trainstation_02");
        run.AddSegment("d1_trainstation_03");
        run.AddSegment("d1_trainstation_04");

        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        var model = new TimerModel { CurrentState = state };
        state.RegisterTimerModel(model);

        using var comp = new SourceSplitLinuxComponent(state);

        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.NewGame, 0, 0f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.5f, 0.015f, -9419f, -2483f, 68f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 2000, 30f, 0.015f, -5000f, -1000f, 80f, true), state);
        Assert.Equal(0, state.CurrentSplitIndex);

        // Trigger changelevel: HostState flips while MapName is still the old map.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.ChangeLevelSP, 2010, 30.15f, 0.015f, -5000f, -1000f, 80f, true, "d1_trainstation_02", ""), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // Loading, then gameplay on the new map: no extra split.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.ChangeLevelSP, 0, 0f, 0.015f, 0f, 0f, 0f, true, "d1_trainstation_02", ""), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 10, 0.15f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 200, 3f, 0.015f, 100f, 100f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // Next changelevel splits once more, again exactly once.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.ChangeLevelSP, 210, 3.15f, 0.015f, 100f, 100f, 0f, true, "d1_trainstation_03", ""), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_03", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.ChangeLevelSP, 0, 0f, 0.015f, 0f, 0f, 0f, true, "d1_trainstation_03", ""), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_03", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 10, 0.15f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(2, state.CurrentSplitIndex);
    }

    [Fact]
    public void SourceSplitLinuxComponent_ChangeLevelRightAfterSaveLoadUsesEngineMapLikeUpstream()
    {
        // Save deletion / saves made on a changelevel trigger: the loaded save goes straight into a changelevel before
        // the player is ever fully in game on the loaded map. Upstream takes the "from" map from the engine
        // (d1_canals_07), so "07 -> 08" is caught by the MTL Disallow rule. Using the map from before the load
        // (d1_canals_06) produced "06 -> 08" and an extra split.
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2 Category Extensions", CategoryName = "Maps" };
        foreach (string m in new[] { "d1_trainstation_01", "d1_canals_06", "d1_canals_07", "d1_canals_08", "d1_canals_09" })
            run.AddSegment(m);

        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        var model = new TimerModel { CurrentState = state };
        state.RegisterTimerModel(model);

        using var comp = new SourceSplitLinuxComponent(state);
        comp.Settings.UseMTL = true;
        comp.Settings.MTLModeSetting = "Disallow";
        comp.Settings.MapTransitions = [("d1_canals_07", "d1_canals_08")];

        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.NewGame, 0, 0f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.5f, 0.015f, -9419f, -2483f, 68f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 300, 4.5f, 0.015f, -5000f, -1000f, 80f, true), state);

        // Changelevel into d1_canals_06 and play there.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.ChangeLevelSP, 310, 4.65f, 0.015f, -5000f, -1000f, 80f, true, "d1_canals_06", ""), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_06", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.ChangeLevelSP, 0, 0f, 0.015f, 0f, 0f, 0f, true, "d1_canals_06", ""), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_06", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 10, 0.15f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_06", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 200, 3f, 0.015f, 10f, 10f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // Load save 'x' located in d1_canals_07, which goes straight into a changelevel to d1_canals_08.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_07", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.015f, 0f, 0f, 0f, true, "", "x"), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_07", "hl2", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.ChangeLevelSP, 0, 0f, 0.015f, 0f, 0f, 0f, true, "d1_canals_08", ""), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_08", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 10, 0.15f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // Leaving d1_canals_08 normally splits as usual.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_08", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 200, 3f, 0.015f, 10f, 10f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_canals_08", "hl2", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.ChangeLevelSP, 210, 3.15f, 0.015f, 10f, 10f, 0f, true, "d1_canals_09", ""), state);
        Assert.Equal(2, state.CurrentSplitIndex);
    }

    [Fact]
    public void SourceSplitLinuxComponent_AutoStartsTracksGameTimeSplitsOnMtlAndAutoResets()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "Chapters" };
        run.AddSegment("Point Insertion");
        run.AddSegment("A Red Letter Day");
        run.AddSegment("Route Canal");

        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        var model = new TimerModel { CurrentState = state };
        state.RegisterTimerModel(model);

        using var comp = new SourceSplitLinuxComponent(state);
        comp.Settings.UseMTL = true;
        comp.Settings.MTLModeSetting = "Allow";
        comp.Settings.MapTransitions =
        [
            ("d1_trainstation_04", "d1_trainstation_05"),
            ("d1_trainstation_06", "d1_canals_01")
        ];

        // 1. In menu / loading -> timer stays NotRunning
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.NewGame, 0, 0f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(TimerPhase.NotRunning, state.CurrentPhase);

        // 2. Player hits HL2 train start coordinates (-9419, -2483, 22) -> auto-starts!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.5f, 0.015f, -9419f, -2483f, 22f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(TimingMethod.GameTime, state.CurrentTimingMethod);
        Assert.Equal(0, state.CurrentSplitIndex);

        // 3. Advance 100 ticks at 0.015s = 1.500s GameTime
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 200, 3.0f, 0.015f, -8000f, -2100f, 80f, true), state);
        Assert.True(state.CurrentTime.GameTime.HasValue);
        Assert.InRange(state.CurrentTime.GameTime.Value.TotalSeconds, 1.49, 1.51);

        // 4. Transition NOT in MTL (d1_trainstation_01 -> d1_trainstation_04) -> should NOT split
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 210, 3.15f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(0, state.CurrentSplitIndex);

        // 5. Transition IN MTL (d1_trainstation_04 -> d1_trainstation_05) -> MUST split!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_05", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 220, 3.30f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // 6. Quickload back to d1_trainstation_04 and re-enter d1_trainstation_05 -> must NOT double-split!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 225, 3.375f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_05", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 230, 3.45f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // 7. Return to first map (d1_trainstation_01) -> FirstMapAutoReset resets timer!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 10, 0.15f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(TimerPhase.NotRunning, state.CurrentPhase);
    }

    [Fact]
    public void SourceEngineScanner_ScansSyntheticLinuxElfAndWindowsPeEngineImages()
    {
        // Build a synthetic relocated Linux ELF engine.so image at base 0xE8000000
        const ulong elfBase = 0xE8000000UL;
        byte[] elf = new byte[0x4000];

        uint WriteStr(byte[] buf, ulong baseAddr, int off, string s)
        {
            byte[] b = Encoding.ASCII.GetBytes(s + "\0");
            Buffer.BlockCopy(b, 0, buf, off, b.Length);
            return (uint)(baseAddr + (ulong)off);
        }

        uint saveVa = WriteStr(elf, elfBase, 0x2000, "%s/save/%s.sav");
        uint dedVa = WriteStr(elf, elfBase, 0x2040, "Dedicated Server");
        uint mapFmtVa = WriteStr(elf, elfBase, 0x2080, "map     : %s at: %d x, %d y, %d z\n");
        uint svFrameVa = WriteStr(elf, elfBase, 0x20C0, "SV_Frame");
        uint hrfVa = WriteStr(elf, elfBase, 0x2100, "_Host_RunFrame");

        uint gameDirGlobal = (uint)(elfBase + 0xB25480);
        uint signOnGlobal = (uint)(elfBase + 0xAEC33C);
        uint clientLvlGlobal = (uint)(elfBase + 0xAEC3B4);
        uint svStateGlobal = (uint)(elfBase + 0xC95324);
        uint svTickGlobal = (uint)(elfBase + 0xC9532C);
        uint svMapGlobal = (uint)(elfBase + 0xC95331);
        uint posXGlobal = (uint)(elfBase + 0xB2EF30);
        uint hostIptGlobal = (uint)(elfBase + 0xC32B78);
        uint frametimeGlobal = (uint)(elfBase + 0xC952D0);
        uint hostNextGlobal = (uint)(elfBase + 0xC36104);
        uint hostTickGlobal = (uint)(elfBase + 0xC32F40);
        uint hostCurFrameTickGlobal = (uint)(elfBase + 0xC32F38);

        using (var ms = new MemoryStream(elf))
        using (var bw = new BinaryWriter(ms))
        {
            // 1. %s/save/%s.sav xref
            ms.Position = 0x100;
            bw.Write([0xC7, 0x44, 0x24, 0x0C]); bw.Write(gameDirGlobal);
            bw.Write([0xC7, 0x44, 0x24, 0x08]); bw.Write(saveVa);

            // 2. Dedicated Server xref
            ms.Position = 0x200;
            bw.Write((byte)0xB8); bw.Write(dedVa);
            bw.Write([0x83, 0x3D]); bw.Write(signOnGlobal); bw.Write((byte)0x01);
            bw.Write((byte)0xBA); bw.Write(clientLvlGlobal);

            // 3. status map fmt + r_origin
            ms.Position = 0x300;
            bw.Write([0xF3, 0x0F, 0x2C, 0x05]); bw.Write(posXGlobal + 8);
            bw.Write([0xC7, 0x44, 0x24, 0x04]); bw.Write(svMapGlobal);
            bw.Write([0xC7, 0x04, 0x24]); bw.Write(mapFmtVa);
            bw.Write([0xF3, 0x0F, 0x2C, 0x05]); bw.Write(posXGlobal + 4);
            bw.Write([0xF3, 0x0F, 0x2C, 0x05]); bw.Write(posXGlobal);

            // 4. SV_Frame
            ms.Position = 0x400;
            bw.Write([0xC7, 0x44, 0x24, 0x2C]); bw.Write(svFrameVa);
            bw.Write([0x83, 0x3D]); bw.Write(svStateGlobal); bw.Write((byte)0x01);
            bw.Write((byte)0xA1); bw.Write(hostIptGlobal);
            bw.Write((byte)0xA3); bw.Write(frametimeGlobal);
            bw.Write((byte)0xA1); bw.Write(svTickGlobal);
            bw.Write([0x83, 0xC0, 0x01, 0xA3]); bw.Write(svTickGlobal);

            // 5. HostState_Restart
            ms.Position = 0x500;
            bw.Write([0x55, 0xC7, 0x05]); bw.Write(hostNextGlobal); bw.Write(7);
            bw.Write([0x89, 0xE5, 0x5D, 0xC3]);

            // 6. _Host_RunFrame -> host_currentframetick = 0; ... host_tickcount++; host_currentframetick++;
            ms.Position = 0x600;
            bw.Write([0xC7, 0x44, 0x24, 0x04]); bw.Write(hrfVa);
            bw.Write([0xC7, 0x05]); bw.Write(hostCurFrameTickGlobal); bw.Write(0);
            bw.Write([0x83, 0x05]); bw.Write(hostTickGlobal); bw.Write((byte)0x01);
            bw.Write([0x83, 0x05]); bw.Write(hostCurFrameTickGlobal); bw.Write((byte)0x01);
        }

        SourceEnginePointers ptrs = SourceEngineScanner.ScanEngineImage(elf, elfBase, isElf: true);
        Assert.True(ptrs.IsUsable);
        Assert.Equal(gameDirGlobal, ptrs.GameDirAddr);
        Assert.Equal(signOnGlobal, ptrs.SignOnStateAddr);
        Assert.Equal(clientLvlGlobal, ptrs.ClientLevelNameAddr);
        Assert.Equal(svMapGlobal, ptrs.CurMapAddr);
        Assert.Equal(svStateGlobal, ptrs.ServerStateAddr);
        Assert.Equal(svTickGlobal, ptrs.ServerTickCountAddr);
        Assert.Equal(posXGlobal, ptrs.PlayerPosAddr);
        Assert.Equal(frametimeGlobal - 4, ptrs.CurTimeAddr);
        Assert.Equal(frametimeGlobal + 8, ptrs.GlobalTickCountAddr);
        Assert.Equal(frametimeGlobal + 12, ptrs.IntervalPerTickAddr);
        Assert.Equal(hostNextGlobal - 4, ptrs.HostStateAddr);
        Assert.Equal(hostNextGlobal - 4 + 0x20, ptrs.HostStateLevelNameAddr);
        Assert.Equal(hostNextGlobal - 4 + 0x220, ptrs.HostStateSaveNameAddr);
        Assert.Equal(hostTickGlobal, ptrs.HostTickCountAddr);
    }

    [Fact]
    public void SourceSplitLinuxComponent_CatchesLoadStartNewGameAndFastReloadRestartsWithoutFalseQuickloadResets()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "Chapters" };
        run.AddSegment("Point Insertion");
        run.AddSegment("A Red Letter Day");

        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        int resetCount = 0;
        state.OnReset += (_, _) => resetCount++;

        using var comp = new SourceSplitLinuxComponent(state);
        comp.Settings.UseMTL = true;
        comp.Settings.MTLModeSetting = "Allow";
        comp.Settings.MapTransitions = [("d1_trainstation_04", "d1_trainstation_05")];

        // --- Attempt 1: Initial start on d1_trainstation_01 at (-9419, -2483) ---
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.015f, 0f, 0f, 0f, true, "", "start"), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 50, 0.75f, 0.015f, -9419f, -2483f, 68.5f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(1, run.AttemptCount);

        // Staying on the same tick at (-9419, -2483) must NOT double-trigger reset/start
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 50, 0.75f, 0.015f, -9419f, -2483f, 68.5f, true), state);
        Assert.Equal(1, run.AttemptCount);
        Assert.Equal(0, resetCount);

        // Move away from train start (+100 ticks = 1.50s)
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 150, 2.25f, 0.015f, -5000f, -1000f, 80f, true), state);
        Assert.InRange(state.CurrentTime.GameTime!.Value.TotalSeconds, 1.49, 1.51);

        // --- Mid-level quickload on d1_trainstation_01 (`load quick` at -5000,-1000) ---
        // Must NOT reset timer, must apply exact 1-tick HL2 SLPenalty (+0.015s), and must NOT add fake 400-tick jump!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.015f, -5000f, -1000f, 80f, true, "", "quick"), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 400, 6.0f, 0.015f, -5000f, -1000f, 80f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(0, resetCount);
        Assert.Equal(TimeSpan.FromMilliseconds(1515), state.CurrentTime.GameTime); // 100 active + 1 SLPenalty tick

        // Advance +10 ticks = 1.665s
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 410, 6.15f, 0.015f, -4900f, -1000f, 80f, true), state);
        Assert.Equal(TimeSpan.FromMilliseconds(1665), state.CurrentTime.GameTime);

        // --- Attempt 2: User presses `bind p "load start;sv_cheats 0"` while STILL on d1_trainstation_01! ---
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.015f, -4900f, -1000f, 80f, true, "", "start"), state);
        // Right after load, before train teleport (G-Man fade)
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 20, 0.30f, 0.015f, -14000f, -3000f, 100f, true), state);
        // Player teleports onto train at (-9419, -2483) -> MUST auto-reset & auto-start at 0.00!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 50, 0.75f, 0.015f, -9419f, -2483f, 68.5f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(1, resetCount);
        Assert.Equal(2, run.AttemptCount);
        Assert.Equal(TimeSpan.Zero, state.CurrentTime.GameTime);

        // Advance +100 ticks = 1.50s and split d1_trainstation_04 -> d1_trainstation_05
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 150, 2.25f, 0.015f, -5000f, -1000f, 80f, true), state);
        Assert.InRange(state.CurrentTime.GameTime!.Value.TotalSeconds, 1.49, 1.51);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 160, 2.40f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_05", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 170, 2.55f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);

        // --- Attempt 3: User clicks New Game / `map d1_trainstation_01` (HostState.NewGame) ---
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_05", "ghostingmod", SourceSignOnState.None, SourceServerState.Loading, SourceHostState.NewGame, 0, 0f, 0.015f, 0f, 0f, 0f, true, "d1_trainstation_01", ""), state);
        Assert.Equal(TimerPhase.NotRunning, state.CurrentPhase);
        Assert.Equal(2, resetCount);

        // G-Man intro plays -> timer stays NotRunning until (-9419, -2483)
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.5f, 0.015f, -14000f, -3000f, 100f, true), state);
        Assert.Equal(TimerPhase.NotRunning, state.CurrentPhase);

        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 200, 3.0f, 0.015f, -9419f, -2483f, 68.5f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(3, run.AttemptCount);
        Assert.Equal(0, state.CurrentSplitIndex);

        // Move away, then simulate ultra-fast gh_optimize_load where LoadGame & SignOn!=Full frames were missed completely!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 350, 5.25f, 0.015f, -7000f, -2000f, 80f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 45, 0.675f, 0.015f, -9419f, -2483f, 68.5f, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(3, resetCount);
        Assert.Equal(4, run.AttemptCount);
        Assert.Equal(TimeSpan.Zero, state.CurrentTime.GameTime);

        // Verify completed transitions were cleared on reset so d1_trainstation_04 -> d1_trainstation_05 splits again!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.50f, 0.015f, 0f, 0f, 0f, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_05", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 110, 1.65f, 0.015f, 0f, 0f, 0f, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);
    }

    [Fact]
    public void SourceSplitLinuxComponent_MatchesWindowsSourceSplitPauseAndSlPenaltyTickForTick()
    {
        // Replays the exact event stream recorded by Windows SourceSplit 3.3.4.5 (2026-11-24.csv, 100-tick Ghosting Mod):
        // - Session 1: 58 active ticks + 583 paused ticks (ESC / Alt-Tab while sv.m_nTickCount freezes at 58!) = EXACTLY 641 ticks (00:00:06.4100000)
        // - Load screen: 285 host ticks excluded during loading
        // - Session 2 (bhoptutorial): SLPenalty=1 + initial tick 0 skipped + 393 active ticks = 394 ticks (00:00:03.9400000)
        // - Cumulative total: EXACTLY 1035 ticks = 00:00:10.3500000 (0.0000000s diff vs Windows SourceSplit!)
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "HL1 Movement Fun%" };
        run.AddSegment("Point Insertion");
        run.AddSegment("A Red Letter Day");

        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        using var comp = new SourceSplitLinuxComponent(state);
        comp.Settings.UseMTL = true;
        comp.Settings.MTLModeSetting = "Allow";
        comp.Settings.MapTransitions = [("d1_trainstation_04", "d1_trainstation_05")];

        // Start on d1_trainstation_01 at (-9419, -2483), 100-tick (0.01f), HostTickCount = 1000
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 114, 1.14f, 0.01f, -9419f, -2483f, 68.5f, true, "", "", 1000, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(TimeSpan.Zero, state.CurrentTime.GameTime);

        // 58 active ticks -> sv.tick=172, host_tick=1058 -> 0.580s
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 172, 1.72f, 0.01f, -8500f, -2300f, 70f, true, "", "", 1058, true), state);
        Assert.Equal(TimeSpan.FromSeconds(0.58), state.CurrentTime.GameTime);

        // Player presses ESC / pauses / Alt-Tabs for 5.83 seconds!
        // sv.m_nTickCount stays FROZEN at 172, while host_tickcount keeps advancing +583 ticks to 1641!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Paused, SourceHostState.Run, 172, 1.72f, 0.01f, -8500f, -2300f, 70f, true, "", "", 1641, true), state);
        Assert.Equal(TimeSpan.FromSeconds(6.41), state.CurrentTime.GameTime); // NEVER pauses in HL2!

        // Load screen into bhoptutorial: 285 host ticks pass during loading -> MUST NOT be added!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.None, SourceServerState.Dead, SourceHostState.GameShutdown, 172, 1.72f, 0.01f, -8500f, -2300f, 70f, true, "", "", 1700, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.01f, 0f, 0f, 0f, true, "", "bhoptutorial", 1925, true), state);
        Assert.Equal(TimeSpan.FromSeconds(6.41), state.CurrentTime.GameTime);

        // Session 2 starts on bhoptutorial (TickBase = 8300, SLPenalty = 1):
        // Initial tick (sessionTick == 0, host_tick=1926) is NOT counted, SLPenalty adds +1 tick = 6.42s
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 8300, 83.0f, 0.01f, 0f, 0f, 0f, true, "", "", 1926, true), state);
        Assert.Equal(TimeSpan.FromSeconds(6.42), state.CurrentTime.GameTime);

        // 393 active ticks pass -> 641 + (1 + 393) = 1035 ticks = EXACTLY 00:00:10.3500000!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 8693, 86.93f, 0.01f, 100f, 100f, 0f, true, "", "", 2319, true), state);
        Assert.Equal(TimeSpan.FromSeconds(10.35), state.CurrentTime.GameTime);

        // Loading quick01 from d1_trainstation_02 back into d1_trainstation_01 (NOT at start pos!) must NOT reset the run!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_02", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.01f, 0f, 0f, 0f, true, "", "quick01", 2350, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 5000, 50.0f, 0.01f, -3000f, -1000f, 64f, true, "", "", 2351, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(1, run.AttemptCount);

        // Now `load start` -> hits (-9419, -2483) 28 ticks later -> resets & restarts cleanly at 0.00!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.01f, 0f, 0f, 0f, true, "", "start", 2400, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 6217, 62.17f, 0.01f, -14000f, -3000f, 100f, true, "", "", 2401, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 6245, 62.45f, 0.01f, -9419f, -2483f, 68.5f, true, "", "", 2429, true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(2, run.AttemptCount);
        Assert.Equal(TimeSpan.Zero, state.CurrentTime.GameTime);

        // Verify exact ChangeLevelSP split timestamp parity vs Windows SourceSplit:
        // Advance 4000 ticks (40.0000000s) on d1_trainstation_04, trigger ChangeLevelSP -> d1_trainstation_05:
        // Split MUST fire immediately at ChangeLevelSP with 00:00:40.0000000 (BEFORE next session's +1 SLPenalty!),
        // and the new session on d1_trainstation_05 receives +1 SLPenalty -> 00:00:40.0100000.
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 6246, 62.46f, 0.01f, 0f, 0f, 0f, true, "", "", 2430, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 10245, 102.45f, 0.01f, 0f, 0f, 0f, true, "", "", 6429, true), state);
        Assert.Equal(TimeSpan.FromMilliseconds(40000), state.CurrentTime.GameTime);
        Assert.Equal(0, state.CurrentSplitIndex);

        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_04", "ghostingmod", SourceSignOnState.None, SourceServerState.Loading, SourceHostState.ChangeLevelSP, 10245, 102.45f, 0.01f, 0f, 0f, 0f, true, "d1_trainstation_05", "", 6430, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);
        Assert.Equal(TimeSpan.FromMilliseconds(40000), run[0].SplitTime.GameTime);

        // After loading d1_trainstation_05, SLPenalty (+1 tick) applies to segment 2 (not segment 1!) and does NOT double-split
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_05", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 102, 1.02f, 0.01f, 0f, 0f, 0f, true, "", "", 6550, true), state);
        Assert.Equal(1, state.CurrentSplitIndex);
        Assert.Equal(TimeSpan.FromMilliseconds(40000), run[0].SplitTime.GameTime);
        Assert.Equal(TimeSpan.FromMilliseconds(40010), state.CurrentTime.GameTime);
    }

    [Fact]
    public void LinuxProcessMemory_BuildsCorrectPkexecElevationCommands()
    {
        Assert.True(LinuxProcessMemory.TryBuildPkexecPermissionCommand(
            "/opt/LiveSplit/LiveSplit",
            "/usr/bin/setcap",
            "/usr/bin/sysctl",
            out string[] args1,
            out bool relaunch1));
        Assert.True(relaunch1);
        Assert.Equal(["/usr/bin/setcap", "cap_sys_ptrace=eip", "/opt/LiveSplit/LiveSplit"], args1);

        // Never setcap system `dotnet` binary; fall back to sysctl
        Assert.True(LinuxProcessMemory.TryBuildPkexecPermissionCommand(
            "/home/user/.dotnet/dotnet",
            "/usr/bin/setcap",
            "/usr/bin/sysctl",
            out string[] args2,
            out bool relaunch2));
        Assert.False(relaunch2);
        Assert.Equal(["/usr/bin/sysctl", "-w", "kernel.yama.ptrace_scope=0"], args2);
    }

    [Fact]
    public void CommandServer_TcpMirrorProtocolHandlesRapidImmediateQueriesWithoutDroppingCommands()
    {
        // Pick an ephemeral free port
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "Chapters" };
        run.AddSegment("Point Insertion");
        run.AddSegment("A Red Letter Day");
        var settings = new StandardSettingsFactory().Create();
        settings.ServerPort = (ushort)port;

        var state = new LiveSplitState(run, null, null, null, settings)
        {
            CurrentComparison = Run.PersonalBestComparisonName,
            CurrentTimingMethod = TimingMethod.GameTime
        };
        var model = new TimerModel { CurrentState = state };
        model.Start();
        model.InitializeGameTime();
        state.IsGameTimePaused = true;
        state.SetGameTime(TimeSpan.FromSeconds(12.345));

        var server = new CommandServer(state, () => { }, () => null, _ => false, (_, _) => false, (_, _) => false, (_, _) => false);
        server.StartTcp();
        try
        {
            // Simulate 25 rapid Ghosting Mod `gh_lsmirror` connect + immediate-send cycles
            // (regression test for the Connection constructor ReaderThread race and ThreadPool accept starvation!)
            for (int i = 0; i < 25; i++)
            {
                using var client = new TcpClient { NoDelay = true };
                client.Connect(IPAddress.Loopback, port);
                client.ReceiveTimeout = 2000;
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8);

                static string Query(NetworkStream s, StreamReader r, string cmd)
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(cmd + "\r\n");
                    s.Write(bytes, 0, bytes.Length);
                    s.Flush();
                    return r.ReadLine();
                }

                string curTime = Query(stream, reader, "getcurrenttime");
                string delta = Query(stream, reader, "getdelta");
                string goldDelta = Query(stream, reader, "getdelta Best Segments");
                string splitIdx = Query(stream, reader, "getsplitindex");

                Assert.Equal("00:00:12.3450000", curTime);
                Assert.Equal("-", delta);
                Assert.Equal("-", goldDelta);
                Assert.Equal("0", splitIdx);
            }
        }
        finally
        {
            server.StopAll();
        }
    }

    [Fact]
    public void LinuxProcessDiscovery_MatchesHl2LinuxAndWmiProcShimReadsSelf()
    {
        var hl2LinuxInfo = new LinuxProcessInfo
        {
            Pid = 12345,
            Comm = "hl2_linux",
            ExecutableName = "hl2_linux",
            LinuxExePath = "/games/ghosting-renewed-linux/hl2_linux",
            IsWineOrProton = false
        };
        Assert.True(LinuxProcessDiscovery.MatchesName(hl2LinuxInfo, "hl2", "hl2"));
        Assert.True(SourceEngineScanner.IsSupportedProcess(hl2LinuxInfo));

        var hl2ProtonInfo = new LinuxProcessInfo
        {
            Pid = 12346,
            Comm = "hl2.exe",
            ExecutableName = "hl2.exe",
            WindowsExePath = @"Z:\games\ghosting-renewed\hl2.exe",
            IsWineOrProton = true
        };
        Assert.True(LinuxProcessDiscovery.MatchesName(hl2ProtonInfo, "hl2", "hl2"));
        Assert.True(SourceEngineScanner.IsSupportedProcess(hl2ProtonInfo));

        // Verify System.Management Win32_Process Linux /proc shim returns current process
        var mc = new ManagementClass("Win32_Process");
        using var instances = mc.GetInstances();
        bool foundSelf = instances.Cast<ManagementObject>().Any(o => (uint)o["ProcessId"] == (uint)Environment.ProcessId);
        Assert.True(foundSelf);
    }

    [Fact]
    public void RussianLocalization_LoadsFromCatalogAndTranslatesCoreAndLinuxUi()
    {
        UiTextCatalog.Initialize(AppContext.BaseDirectory);

        AppLanguage ru = UiTextCatalog.FindLanguage("ru-RU");
        Assert.NotNull(ru);
        Assert.Equal("Русский", ru.DisplayName);
        Assert.True(ru.RequiresLocalization);

        Assert.Equal("Настройки", UiLocalizer.Translate("Settings", ru));
        Assert.Equal("Редактировать сплиты...", UiLocalizer.Translate("Edit Splits...", ru));
        Assert.Equal("Редактировать макет...", UiLocalizer.Translate("Edit Layout...", ru));
        Assert.Equal("Настройки макета", UiLocalizer.Translate("Layout Settings", ru));
        Assert.Equal("Старт / Сплит:", UiLocalizer.Translate("Start / Split:", ru));
        Assert.Equal("Язык", UiLocalizer.TranslateKey(LocalizationKeys.LanguageMenu, "Language", ru));
        Assert.Equal("Как в системе", UiLocalizer.TranslateKey(LocalizationKeys.LanguageFollowSystem, "Follow System", ru));
    }

    [Fact]
    public void BunnySplitLinux_OverridesHalfLife1AndRunsGoldSrcAndBxtProtocols()
    {
        const string hl1Xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <AutoSplitters>
              <AutoSplitter>
                <Games>
                  <Game>Half-Life</Game>
                  <Game>Half-Life: Opposing Force</Game>
                  <Game>Half-Life: Blue Shift</Game>
                </Games>
                <URLs>
                  <URL>http://play.sourceruns.org/BunnySplit/Components/LiveSplit.BunnySplit.dll</URL>
                </URLs>
                <Type>Component</Type>
                <Description>Game Time and Auto Splitting are available. Requires Bunnymod XT. (By YaLTeR)</Description>
              </AutoSplitter>
            </AutoSplitters>
            """;

        var doc = new XmlDocument();
        doc.LoadXml(hl1Xml);
        AutoSplitterFactory.Instance.LoadFromXmlDocument(doc);

        ComponentManager.EnsureFactoriesLoaded();
        ComponentManager.ComponentFactories[AutoSplitter.NativeBunnySplitComponentDll] = new BunnySplitLinuxFactory();

        AutoSplitter hl1 = AutoSplitterFactory.Instance.Create("Half-Life");
        Assert.NotNull(hl1);
        Assert.True(hl1.HasNativeLinuxOverride);
        Assert.True(hl1.IsLinuxAutoActivatable);
        Assert.Equal(AutoSplitter.NativeBunnySplitComponentDll, hl1.NativeLinuxOverrideDll);

        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life", CategoryName = "Won" };
        run.AddSegment("Black Mesa Inbound");
        run.AddSegment("Anomalous Materials");
        run.AddSegment("Unforeseen Consequences");
        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        var model = new TimerModel { CurrentState = state };
        state.RegisterTimerModel(model);

        hl1.Activate(state);
        Assert.True(hl1.IsActivated);
        var comp = Assert.IsType<BunnySplitLinuxComponent>(hl1.Component);

        // Direct GoldSrc memory snapshots: start on c0a0, tick 2.5s, ignore c0a0b, split on c1a0, reset on c0a0
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(false, false, 1, 0.0, ""), state);
        Assert.Equal(TimerPhase.NotRunning, state.CurrentPhase);

        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 1.0, "c0a0"), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(TimingMethod.GameTime, state.CurrentTimingMethod);

        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 1.5, "c0a0"), state);
        Assert.InRange(state.CurrentTime.GameTime!.Value.TotalSeconds, 0.49, 0.51);

        // Non-chapter transition -> does not split
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 1.6, "c0a0b"), state);
        Assert.Equal(0, state.CurrentSplitIndex);

        // HL1 chapter map c1a0 -> splits WITHOUT resetting a c0a0 run!
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 1.7, "c1a0"), state);
        Assert.Equal(1, state.CurrentSplitIndex);
        Assert.Equal(1, run.AttemptCount);

        // Same-map / first-map restart back to c0a0 -> resets and restarts cleanly at 0.00!
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(false, false, 1, 0.0, ""), state);
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 0.2, "c0a0"), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(2, run.AttemptCount);
        Assert.Equal(0, state.CurrentSplitIndex);
        Assert.Equal(TimeSpan.Zero, state.CurrentTime.GameTime);

        // Advance on c0a0 to 5.0s, then restart c0a0 ON THE SAME MAP (`map c0a0` / New Game) -> resets & restarts!
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 5.0, "c0a0"), state);
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(false, false, 1, 0.0, "c0a0"), state);
        comp.ProcessGoldSrcSnapshot(new GoldSrcSnapshot(true, false, 5, 0.3, "c0a0"), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(3, run.AttemptCount);
        Assert.Equal(TimeSpan.Zero, state.CurrentTime.GameTime);

        // BXT binary MapChange packet for c1a1 -> splits!
        byte[] mapBytes = Encoding.UTF8.GetBytes("c1a1");
        using var pktMs = new MemoryStream();
        using (var bw = new BinaryWriter(pktMs))
        {
            bw.Write((byte)0x01); // EVENT
            bw.Write((byte)BxtEventType.MapChange);
            bw.Write((uint)0); // hours
            bw.Write((byte)1); // minutes
            bw.Write((byte)23); // seconds
            bw.Write((ushort)456); // ms
            bw.Write(mapBytes.Length);
            bw.Write(mapBytes);
        }
        Assert.True(BxtPipeListener.TryParsePacket(pktMs.ToArray(), out var bxtMsg));
        Assert.Equal("c1a1", bxtMsg.MapName);
        Assert.Equal(new TimeSpan(0, 0, 1, 23, 456), bxtMsg.Time);
        comp.ProcessBxtMessage(bxtMsg, state);
        Assert.Equal(1, state.CurrentSplitIndex);

        hl1.Deactivate();
    }

    [Fact]
    public void GoldSrcScanner_FindsSvAndClsOnWindowsAndLinuxElfImages()
    {
        // 1. Synthetic Windows hw.dll Host_ValidSave signature
        byte[] pe = new byte[512];
        const uint svAddr = 0x02410000;
        const uint clsAddr = 0x02820000;
        using (var ms = new MemoryStream(pe))
        using (var bw = new BinaryWriter(ms))
        {
            ms.Position = 64;
            bw.Write((byte)0xA1); bw.Write(0x02000001u);
            bw.Write([0xB9, 0x01, 0x00, 0x00, 0x00, 0x3B, 0xC1, 0x0F, 0x85, 0x9F, 0x00, 0x00, 0x00]);
            bw.Write((byte)0xA1); bw.Write(svAddr);
            bw.Write([0x85, 0xC0, 0x75, 0x10, 0x68]); bw.Write(0x01D01234u);
            bw.Write((byte)0xE8); bw.Write(0x00001000u);
            ms.Position = 64 + 69;
            bw.Write(clsAddr);
        }

        GoldSrcPointers winPtrs = GoldSrcScanner.ScanWindowsGoldSrcImage(pe, 0x01D00000UL);
        Assert.True(winPtrs.IsUsable);
        Assert.Equal(svAddr, winPtrs.SvAddr);
        Assert.Equal(clsAddr, winPtrs.ClsAddr);

        // 2. Synthetic 32-bit ELF hw.so with .dynsym exporting "sv" and "cls"
        byte[] elf = new byte[512];
        byte[] dynstr = Encoding.ASCII.GetBytes("\0sv\0cls\0");
        const uint dynstrOff = 256;
        const uint dynsymOff = 300;
        const uint shOff = 360;
        Buffer.BlockCopy(dynstr, 0, elf, (int)dynstrOff, dynstr.Length);
        using (var ms = new MemoryStream(elf))
        using (var bw = new BinaryWriter(ms))
        {
            // ELF32 header
            bw.Write([0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 1, 1]);
            ms.Position = 32; bw.Write(shOff);
            ms.Position = 46; bw.Write((ushort)40); bw.Write((ushort)3);

            // .dynsym entries: [0]=null, [1]="sv" @ 0x120000, [2]="cls" @ 0x150000
            ms.Position = dynsymOff + 16;
            bw.Write(1u); bw.Write(0x120000u); bw.Write(0x100u); bw.Write(0u);
            bw.Write(4u); bw.Write(0x150000u); bw.Write(0x100u); bw.Write(0u);

            // Section headers: [0]=null, [1]=SHT_STRTAB (3), [2]=SHT_DYNSYM (11)
            ms.Position = shOff + 40;
            bw.Write(0u); bw.Write(3u); bw.Write(0u); bw.Write(0u); bw.Write(dynstrOff); bw.Write((uint)dynstr.Length);
            ms.Position = shOff + 80;
            bw.Write(0u); bw.Write(11u); bw.Write(0u); bw.Write(0u); bw.Write(dynsymOff); bw.Write(48u); bw.Write(1u); bw.Write(0u); bw.Write(4u); bw.Write(16u);
        }

        Assert.True(GoldSrcScanner.TryResolveElfDynamicSymbols(elf, 0xE0000000UL, out ulong elfSv, out ulong elfCls));
        Assert.Equal(0xE0120000UL, elfSv);
        Assert.Equal(0xE0150000UL, elfCls);
    }

    [Fact]
    public void SourceEngineScanner_ScansSyntheticLinuxElfAndWindowsPeClientImagesAndElfBssSpan()
    {
        // 0. Verify ELF32 PT_LOAD virtual span calculation includes .bss (p_memsz > p_filesz)
        byte[] elfHdr = new byte[128];
        using (var ms = new MemoryStream(elfHdr))
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write([0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 1, 1]);
            ms.Position = 28; bw.Write(52u); // e_phoff
            ms.Position = 42; bw.Write((ushort)32); bw.Write((ushort)2); // e_phentsize, e_phnum

            // PT_LOAD[0]: vaddr=0x0, memsz=0x900000
            ms.Position = 52;
            bw.Write(1u); bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0x900000u); bw.Write(0x900000u);
            // PT_LOAD[1]: vaddr=0x9CFDA0, filesz=0xDDAEC, memsz=0x1FF388 (.data + .bss -> end 0xBCF128 -> aligned 0xBD0000)
            ms.Position = 84;
            bw.Write(1u); bw.Write(0x9CFDA0u); bw.Write(0x9CFDA0u); bw.Write(0x9CFDA0u); bw.Write(0xDDAECu); bw.Write(0x1FF388u);
        }
        Assert.True(SourceEngineScanner.TryComputeElfVirtualSpan(elfHdr, out ulong elfSpan));
        Assert.Equal(0x00BD0000UL, elfSpan);

        static uint WriteStr(byte[] buf, ulong baseAddr, int off, string s)
        {
            byte[] b = Encoding.ASCII.GetBytes(s + "\0");
            Buffer.BlockCopy(b, 0, buf, off, b.Length);
            return (uint)(baseAddr + (ulong)off);
        }

        static void WriteRecvProp(BinaryWriter bw, int offset, uint nameVa, int recvType, uint dataTableVa, int propOffset)
        {
            bw.BaseStream.Position = offset;
            bw.Write(nameVa);
            bw.Write(recvType);
            bw.BaseStream.Position = offset + 0x28;
            bw.Write(dataTableVa);
            bw.Write(propOffset);
        }

        // 1. Synthetic Linux ELF client.so image (PIC thunk + GCC GetClientEntity thunk + DT_BasePlayer/DT_BaseCombatCharacter)
        const ulong linuxBase = 0xE2000000UL;
        byte[] linuxImg = new byte[0x24000];

        uint lEntListStr = WriteStr(linuxImg, linuxBase, 0x1000, "VClientEntityList003");
        uint lDtPlayerStr = WriteStr(linuxImg, linuxBase, 0x1030, "DT_BasePlayer");
        uint lDtBccStr = WriteStr(linuxImg, linuxBase, 0x1050, "DT_BaseCombatCharacter");
        uint lBaseClassStr = WriteStr(linuxImg, linuxBase, 0x1080, "baseclass");
        uint lWepStr = WriteStr(linuxImg, linuxBase, 0x1090, "m_hActiveWeapon");
        uint lHpStr = WriteStr(linuxImg, linuxBase, 0x10B0, "m_iHealth");
        uint lLifeStr = WriteStr(linuxImg, linuxBase, 0x10C0, "m_lifeState");
        uint lVehStr = WriteStr(linuxImg, linuxBase, 0x10D0, "m_hVehicle");
        uint lFlagsStr = WriteStr(linuxImg, linuxBase, 0x10E0, "m_fFlags");
        uint lObsStr = WriteStr(linuxImg, linuxBase, 0x10F0, "m_iObserverMode");

        const int lCreateFnOff = 0x2000;
        const int lGetEntThunkOff = 0x2100;
        const int lVtableOff = 0x3000;
        const int lRegOff = 0x12000;
        const int lIfaceOff = 0x18014; // s_EntityList @ +0x8000, IClientEntityList* @ +0x18014
        const int lGotOff = 0x10FF4;
        const int lDtPlayerOff = 0x19000;
        const int lDtBccOff = 0x19040;
        const int lPlayerPropsOff = 0x19100;
        const int lBccPropsOff = 0x19400;

        using (var ms = new MemoryStream(linuxImg))
        using (var bw = new BinaryWriter(ms))
        {
            // GCC 32-bit PIC creator: call get_pc_thunk.ax; add $gotDisp, %eax; lea disp(%eax), %eax; ret
            ms.Position = lCreateFnOff;
            bw.Write((byte)0xE8); bw.Write(0x00000100u);
            uint gotDisp = (uint)(lGotOff - (lCreateFnOff + 5));
            bw.Write((byte)0x05); bw.Write(gotDisp);
            uint leaDisp = (uint)(lIfaceOff - lGotOff);
            bw.Write([0x8D, 0x80]); bw.Write(leaDisp);
            bw.Write((byte)0xC3);

            // InterfaceReg for VClientEntityList003
            ms.Position = lRegOff;
            bw.Write((uint)(linuxBase + lCreateFnOff));
            bw.Write(lEntListStr);
            bw.Write(0u);

            // IClientEntityList vtable + GetClientEntity thunk: mov -0x10010(%ecx,%eax,1), %eax
            ms.Position = lIfaceOff;
            bw.Write((uint)(linuxBase + lVtableOff));
            ms.Position = lVtableOff + 12; // vtable[3] = GetClientEntity
            bw.Write((uint)(linuxBase + lGetEntThunkOff));
            ms.Position = lGetEntThunkOff;
            bw.Write([0xC1, 0xE0, 0x04, 0x8B, 0x84, 0x01]); bw.Write(-0x10010);
            bw.Write((byte)0xC3);

            // DT_BaseCombatCharacter RecvTable + 1 prop (m_hActiveWeapon @ 0xdd0)
            ms.Position = lDtBccOff;
            bw.Write((uint)(linuxBase + lBccPropsOff));
            bw.Write(1);
            bw.Write(0u);
            bw.Write(lDtBccStr);
            WriteRecvProp(bw, lBccPropsOff, lWepStr, 0, 0u, 0xDD0);

            // DT_BasePlayer RecvTable + 6 props (baseclass -> DT_BaseCombatCharacter, health, lifeState, vehicle, flags, observerMode)
            ms.Position = lDtPlayerOff;
            bw.Write((uint)(linuxBase + lPlayerPropsOff));
            bw.Write(6);
            bw.Write(0u);
            bw.Write(lDtPlayerStr);
            WriteRecvProp(bw, lPlayerPropsOff + 0 * 0x3C, lBaseClassStr, 6, (uint)(linuxBase + lDtBccOff), 0);
            WriteRecvProp(bw, lPlayerPropsOff + 1 * 0x3C, lHpStr, 0, 0u, 0x80);
            WriteRecvProp(bw, lPlayerPropsOff + 2 * 0x3C, lLifeStr, 0, 0u, 0x7F);
            WriteRecvProp(bw, lPlayerPropsOff + 3 * 0x3C, lVehStr, 0, 0u, 0x10BC);
            WriteRecvProp(bw, lPlayerPropsOff + 4 * 0x3C, lFlagsStr, 0, 0u, 0x33C);
            WriteRecvProp(bw, lPlayerPropsOff + 5 * 0x3C, lObsStr, 0, 0u, 0x108C);
        }

        var linuxPtrs = new SourceEnginePointers { IsElf = true, EngineBase = 0xE8000000UL, SignOnStateAddr = 1, CurMapAddr = 1 };
        Assert.True(SourceEngineScanner.ScanClientImage(linuxImg, linuxBase, isElf: true, linuxPtrs, "client.so"));
        Assert.True(linuxPtrs.HasClientPlayerState);
        Assert.Equal(linuxBase + (ulong)(lIfaceOff - 0x10000), linuxPtrs.ClientLocalPlayerPtrAddr);
        Assert.Equal(0xDD0, linuxPtrs.ActiveWeaponOffset);
        Assert.Equal(0x80, linuxPtrs.HealthOffset);
        Assert.Equal(0x7F, linuxPtrs.LifeStateOffset);
        Assert.Equal(0x10BC, linuxPtrs.VehicleOffset);
        Assert.Equal(0x33C, linuxPtrs.FlagsOffset);
        Assert.Equal(0x108C, linuxPtrs.ObserverModeOffset);

        // 2. Synthetic Windows PE client.dll image (MSVC mov eax, imm32; ret + sub ecx, 0x10014 thunk)
        const ulong winBase = 0x24000000UL;
        byte[] winImg = new byte[0x24000];
        uint wEntListStr = WriteStr(winImg, winBase, 0x1000, "VClientEntityList003");
        uint wDtPlayerStr = WriteStr(winImg, winBase, 0x1030, "DT_BasePlayer");
        uint wDtBccStr = WriteStr(winImg, winBase, 0x1050, "DT_BaseCombatCharacter");
        uint wBaseClassStr = WriteStr(winImg, winBase, 0x1080, "baseclass");
        uint wWepStr = WriteStr(winImg, winBase, 0x1090, "m_hActiveWeapon");
        uint wHpStr = WriteStr(winImg, winBase, 0x10B0, "m_iHealth");
        uint wLifeStr = WriteStr(winImg, winBase, 0x10C0, "m_lifeState");

        using (var ms = new MemoryStream(winImg))
        using (var bw = new BinaryWriter(ms))
        {
            // MSVC creator: mov eax, &iface; ret
            ms.Position = lCreateFnOff;
            bw.Write((byte)0xB8); bw.Write((uint)(winBase + lIfaceOff)); bw.Write((byte)0xC3);

            // InterfaceReg
            ms.Position = lRegOff;
            bw.Write((uint)(winBase + lCreateFnOff));
            bw.Write(wEntListStr);
            bw.Write(0u);

            // MSVC thunk: sub ecx, 0x10014; jmp ...
            ms.Position = lIfaceOff;
            bw.Write((uint)(winBase + lVtableOff));
            ms.Position = lVtableOff + 12;
            bw.Write((uint)(winBase + lGetEntThunkOff));
            ms.Position = lGetEntThunkOff;
            bw.Write([0x81, 0xE9]); bw.Write(0x10014u); bw.Write((byte)0xE9); bw.Write(0u);

            ms.Position = lDtBccOff;
            bw.Write((uint)(winBase + lBccPropsOff));
            bw.Write(1);
            bw.Write(0u);
            bw.Write(wDtBccStr);
            WriteRecvProp(bw, lBccPropsOff, wWepStr, 0, 0u, 0xDD4);

            ms.Position = lDtPlayerOff;
            bw.Write((uint)(winBase + lPlayerPropsOff));
            bw.Write(3);
            bw.Write(0u);
            bw.Write(wDtPlayerStr);
            WriteRecvProp(bw, lPlayerPropsOff + 0 * 0x3C, wBaseClassStr, 6, (uint)(winBase + lDtBccOff), 0);
            WriteRecvProp(bw, lPlayerPropsOff + 1 * 0x3C, wHpStr, 0, 0u, 0x90);
            WriteRecvProp(bw, lPlayerPropsOff + 2 * 0x3C, wLifeStr, 0, 0u, 0x8F);
        }

        var winPtrs = new SourceEnginePointers { IsElf = false, EngineBase = 0x20000000UL, SignOnStateAddr = 1, CurMapAddr = 1 };
        Assert.True(SourceEngineScanner.ScanClientImage(winImg, winBase, isElf: false, winPtrs, "client.dll"));
        Assert.True(winPtrs.HasClientPlayerState);
        Assert.Equal(winBase + (ulong)(lIfaceOff - 0x10000), winPtrs.ClientLocalPlayerPtrAddr);
        Assert.Equal(0xDD4, winPtrs.ActiveWeaponOffset);
        Assert.Equal(0x90, winPtrs.HealthOffset);
        Assert.Equal(0x8F, winPtrs.LifeStateOffset);
    }

    [Fact]
    public void SourceSplitLinuxComponent_AutoStopsOnHl2BreenReactorExplosionWithoutFalseTriggers()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "Any%" };
        run.AddSegment("Point Insertion");
        run.AddSegment("Our Benefactors");
        run.AddSegment("Dark Energy");

        var state = new LiveSplitState(run, null, null, null, new StandardSettingsFactory().Create());
        var model = new TimerModel { CurrentState = state };
        state.RegisterTimerModel(model);

        using var comp = new SourceSplitLinuxComponent(state);
        comp.Settings.AutoStopEnabled = true;
        comp.Settings.UseMTL = true;
        comp.Settings.MTLModeSetting = "Allow";
        comp.Settings.MapTransitions = [("d3_citadel_05", "d3_breen_01")];

        // 1. Auto-start on d1_trainstation_01 at (-9419, -2483)
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.0f, 0.01f, -9419f, -2483f, 68.5f, true, "", "", 1000, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 2. Arrive on d3_breen_01 in prisoner pod (InVehicle = true) -> no false stop
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 500, 5.0f, 0.01f, -2449.5f, -1380.2f, -446f, true, "", "", 1500, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 510, 5.1f, 0.01f, -2449.5f, -1380.2f, -446f, true, "", "", 1510, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: true), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 3. Weapon strip inside Breen's office pod exclusion zone (-2449.5, -1380.2, -446, radius 256) -> must NOT stop!
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 520, 5.2f, 0.01f, -2440f, -1380f, -400f, true, "", "", 1520, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 530, 5.3f, 0.01f, -2440f, -1380f, -400f, true, "", "", 1530, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 4. Player reaches reactor top armed with Super Gravity Gun, then DIES -> must NOT stop!
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 600, 6.0f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1600, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 610, 6.1f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1610, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 0, PlayerLifeState: 1, InVehicle: false), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 5. Armed at reactor top, then quickloads to a weaponless save -> must NOT stop!
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 620, 6.2f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1620, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.01f, 0f, 0f, 0f, true, "", "quick", 1640, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 400, 4.0f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1641, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 6. AutoStopEnabled = false -> must NOT stop even on reactor strip
        comp.Settings.AutoStopEnabled = false;
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 450, 4.5f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1691, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 460, 4.6f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1701, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 7. Re-enable AutoStopEnabled, hold Gravity Gun at reactor top, then weaponstrip_end_game strips weapon -> MUST STOP!
        comp.Settings.AutoStopEnabled = true;
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 500, 5.0f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1741, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 525, 5.25f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1766, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Ended, state.CurrentPhase);
        Assert.Equal(run.Count, state.CurrentSplitIndex);
        TimeSpan finalGameTime = comp.CurrentGameTime;
        Assert.Equal(finalGameTime, run[^1].SplitTime.GameTime);

        // Cutscene ticks after ending must NOT alter the finished GameTime
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 600, 6.0f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1841, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Ended, state.CurrentPhase);
        Assert.Equal(finalGameTime, run[^1].SplitTime.GameTime);

        // 8. Reset & start a second run -> Auto-Stop must re-arm cleanly and fire again!
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.01f, 0f, 0f, 0f, true, "", "start", 1900, true), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.0f, 0.01f, -9419f, -2483f, 68.5f, true, "", "", 1901, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(2, run.AttemptCount);

        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 300, 3.0f, 0.01f, -1056f, 300f, 1400f, true, "", "", 2101, true, HasPlayerState: true, HasActiveWeapon: true, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 310, 3.1f, 0.01f, -1056f, 300f, 1400f, true, "", "", 2111, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: false), state);
        Assert.Equal(TimerPhase.Ended, state.CurrentPhase);
    }

    [Fact]
    public void SourceEngineScanner_ScansSyntheticLinuxElfAndWindowsPeServerEventQueue()
    {
        // --- 1. Synthetic 32-bit Linux ELF server.so ---
        const ulong linBase = 0xC5000000UL;
        byte[] linImg = new byte[0x4000];
        const uint linGotVa = (uint)(linBase + 0x2000);
        const uint linEventQueueVa = (uint)(linBase + 0x3500);
        uint linDumpStrVa = WriteStr(linImg, linBase, 0x1800, "Dumping event queue. Current time is: %.2f\n");

        // CEventQueue::Dump() at 0x200
        int d = 0x200;
        linImg[d++] = 0x55; linImg[d++] = 0x89; linImg[d++] = 0xE5; // push ebp; mov ebp, esp
        linImg[d++] = 0xE8; BitConverter.TryWriteBytes(linImg.AsSpan(d), 0x100); d += 4; // call get_pc_thunk.bx
        uint pcDump = (uint)(linBase + (ulong)d);
        linImg[d++] = 0x81; linImg[d++] = 0xC3; BitConverter.TryWriteBytes(linImg.AsSpan(d), unchecked(linGotVa - pcDump)); d += 4; // add got_disp, %ebx
        linImg[d++] = 0x8D; linImg[d++] = 0x83; BitConverter.TryWriteBytes(linImg.AsSpan(d), unchecked(linDumpStrVa - linGotVa)); d += 4; // lea str(%ebx), %eax

        // CC_DumpEventQueue() at 0x400
        int c = 0x400;
        linImg[c++] = 0x55; linImg[c++] = 0x89; linImg[c++] = 0xE5;
        linImg[c++] = 0xE8; BitConverter.TryWriteBytes(linImg.AsSpan(c), 0x50); c += 4;
        uint pcCaller = (uint)(linBase + (ulong)c);
        linImg[c++] = 0x81; linImg[c++] = 0xC3; BitConverter.TryWriteBytes(linImg.AsSpan(c), unchecked(linGotVa - pcCaller)); c += 4;
        linImg[c++] = 0x8D; linImg[c++] = 0x83; BitConverter.TryWriteBytes(linImg.AsSpan(c), unchecked(linEventQueueVa - linGotVa)); c += 4; // lea g_EventQueue(%ebx), %eax
        linImg[c++] = 0x50; // push %eax
        linImg[c++] = 0xE8; BitConverter.TryWriteBytes(linImg.AsSpan(c), 0x200 - (c + 4)); // call CEventQueue::Dump

        var linPtrs = new SourceEnginePointers { IsElf = true };
        Assert.True(SourceEngineScanner.ScanServerImage(linImg, linBase, isElf: true, linPtrs, "server.so"));
        Assert.True(linPtrs.HasEventQueue);
        Assert.Equal((ulong)linEventQueueVa + 0x30UL, linPtrs.EventQueueHeadPtrAddr);

        // --- 2. Synthetic 32-bit Windows PE server.dll ---
        const ulong winBase = 0x10000000UL;
        byte[] winImg = new byte[0x4000];
        const uint winEventQueueVa = (uint)(winBase + 0x3600);
        uint winDumpStrVa = WriteStr(winImg, winBase, 0x1900, "Dumping event queue. Current time is: %.2f\n");

        // CEventQueue::Dump() at 0x300
        int wd = 0x300;
        winImg[wd++] = 0x55; winImg[wd++] = 0x8B; winImg[wd++] = 0xEC; // push ebp; mov ebp, esp
        winImg[wd++] = 0x8B; winImg[wd++] = 0x71; winImg[wd++] = 0x30; // mov esi, [ecx+0x30]
        winImg[wd++] = 0x68; BitConverter.TryWriteBytes(winImg.AsSpan(wd), winDumpStrVa); // push strVa

        // CC_DumpEventQueue() at 0x500: mov ecx, &g_EventQueue; jmp CEventQueue::Dump
        int wc = 0x500;
        winImg[wc++] = 0xB9; BitConverter.TryWriteBytes(winImg.AsSpan(wc), winEventQueueVa); wc += 4;
        winImg[wc++] = 0xE9; BitConverter.TryWriteBytes(winImg.AsSpan(wc), 0x300 - (wc + 4));

        var winPtrs = new SourceEnginePointers { IsElf = false };
        Assert.True(SourceEngineScanner.ScanServerImage(winImg, winBase, isElf: false, winPtrs, "server.dll"));
        Assert.True(winPtrs.HasEventQueue);
        Assert.Equal((ulong)winEventQueueVa + 0x30UL, winPtrs.EventQueueHeadPtrAddr);

        static uint WriteStr(byte[] buf, ulong baseAddr, int offset, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text + "\0");
            bytes.CopyTo(buf, offset);
            return unchecked((uint)(baseAddr + (ulong)offset));
        }
    }

    [Fact]
    public void SourceSplitLinuxComponent_AutoStopsOnHl2EventQueueSpriteExplosionMatchingWindowsSourceSplit()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "Half-Life 2", CategoryName = "Any%" };
        run.AddSegment("Point Insertion");
        run.AddSegment("Dark Energy");
        var state = new LiveSplitState(run, null, null, null, null);
        var comp = new SourceSplitLinuxComponent(state);
        comp.Settings.AutoStartEnabled = true;
        comp.Settings.AutoStopEnabled = true;
        comp.Settings.AutoSplitEnabled = true;
        comp.Settings.UseMTL = true;
        comp.Settings.MTLModeSetting = "Disallow";
        comp.Settings.MapTransitions = [("d1_canals_07", "d1_canals_08")];

        // Verify Windows "Disallow" MTL mode works identically to "Block"
        Assert.False(comp.Settings.ShouldSplitTransition("d1_canals_07", "d1_canals_08"));
        Assert.True(comp.Settings.ShouldSplitTransition("d3_citadel_05", "d3_breen_01"));

        // 1. Start on d1_trainstation_01
        comp.ProcessSnapshot(new SourceGameSnapshot("d1_trainstation_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 100, 1.0f, 0.01f, -9419f, -2483f, 68.5f, true, "", "", 1000, true, HasEventQueue: true, Hl2EndOutputFireTime: 0f), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 2. Load a save on d3_breen_01 where explosion output is ALREADY queued -> must NOT false-trigger!
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Spawn, SourceServerState.Loading, SourceHostState.LoadGame, 0, 0f, 0.01f, 0f, 0f, 0f, true, "", "post_explosion", 1500, true, HasEventQueue: true, Hl2EndOutputFireTime: 0f), state);
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 500, 5.0f, 0.01f, -1056f, 300f, 1400f, true, "", "", 1501, true, HasEventQueue: true, Hl2EndOutputFireTime: 5.10f), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        // 3. Normal d3_breen_01 session: sprite_end_final_explosion_1 ShowSprite transitions 0 -> 164.79f
        //    MUST stop even if player has no active weapon or is in vehicle (1:1 Windows SourceSplit HL2.cs parity)!
        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 600, 6.0f, 0.01f, -1966f, 589f, 652f, true, "", "", 1601, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: true, ObserverMode: 0, HasEventQueue: true, Hl2EndOutputFireTime: 0f), state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);

        comp.ProcessSnapshot(new SourceGameSnapshot("d3_breen_01", "ghostingmod", SourceSignOnState.Full, SourceServerState.Active, SourceHostState.Run, 610, 6.1f, 0.01f, -1966f, 589f, 652f, true, "", "", 1611, true, HasPlayerState: true, HasActiveWeapon: false, PlayerHealth: 100, PlayerLifeState: 0, InVehicle: true, ObserverMode: 0, HasEventQueue: true, Hl2EndOutputFireTime: 164.79f), state);
        Assert.Equal(TimerPhase.Ended, state.CurrentPhase);
        Assert.Equal(run.Count, state.CurrentSplitIndex);
    }
}
