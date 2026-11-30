using LiveSplit.ASL;
using LiveSplit.AutoSplittingRuntime;
using LiveSplit.Linux.Native.Process;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;
using LiveSplit.Model.RunFactories;
using LiveSplit.Model.RunSavers;
using LiveSplit.Options.SettingsFactories;
using LiveSplit.UI;
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using Xunit;

namespace LiveSplit.Linux.Tests;

public class AslAndAsrIntegrationTests
{
    [Fact]
    public void AslScript_CompilesWithRoslynNet10_AttachesToNativeLinuxProcess_AndDrivesTimer()
    {
        using var proc = Process.GetCurrentProcess();
        var procInfo = LinuxProcessDiscovery.InspectProcess(proc.Id);
        Assert.NotNull(procInfo);

        string targetName = procInfo.NormalizedName;

        string aslCode = $$"""
            state("{{targetName}}") {}

            startup
            {
                settings.Add("auto_split_test", true, "Auto split test setting");
                vars.step = 0;
            }

            init
            {
                var mainMod = modules.First();
                if (mainMod.ModuleMemorySize > 0)
                {
                    version = "linux-native-v1";
                }
            }

            update
            {
                vars.step++;
            }

            start
            {
                return vars.step == 1;
            }

            isLoading
            {
                return vars.step >= 2;
            }

            split
            {
                return vars.step == 3;
            }
            """;

        ASLScript script = ASLParser.Parse(aslCode);

        var run = new Run(new StandardComparisonGeneratorsFactory())
        {
            GameName = "Test Game",
            CategoryName = "Any%"
        };
        run.AddSegment("Split 1");
        run.AddSegment("Split 2");

        var state = new LiveSplitState(run, null, new Layout(), new StandardLayoutSettingsFactory().Create(), new StandardSettingsFactory().Create())
        {
            CurrentComparison = Run.PersonalBestComparisonName,
            CurrentTimingMethod = TimingMethod.GameTime
        };
        var model = new TimerModel { CurrentState = state };
        state.RegisterTimerModel(model);

        var aslSettings = script.RunStartup(state);
        Assert.True(aslSettings.Reader["auto_split_test"]);

        // Tick 1: connects to live Linux process, runs init (sets version), does NOT run update yet
        script.Update(state);
        Assert.Equal("linux-native-v1", script.GameVersion);

        // Tick 2: vars.step becomes 1 -> start() returns true -> timer starts!
        script.Update(state);
        Assert.Equal(TimerPhase.Running, state.CurrentPhase);
        Assert.Equal(0, state.CurrentSplitIndex);

        // Tick 3: vars.step becomes 2 -> isLoading() returns true -> game time pauses!
        script.Update(state);
        Assert.True(state.IsGameTimePaused);

        // Tick 4: vars.step becomes 3 -> split() returns true -> advances to split 1!
        script.Update(state);
        Assert.Equal(1, state.CurrentSplitIndex);

        script.RunShutdown(state);
    }

    [Fact]
    public void AsrNativeLibrary_LoadsSuccessfullyOnLinux()
    {
        // Verifies libasr_capi.so built from components/LiveSplit.AutoSplittingRuntime/src/asr-capi loads cleanly via NativeLibrary resolver
        ASRLoader.LoadASR();
    }

    [Fact]
    public void LiveSplitCoreNative_ParsesSavedLssWithIconsAndTimes()
    {
        LiveSplitCoreFactory.LoadLiveSplitCore();

        var run = new Run(new StandardComparisonGeneratorsFactory())
        {
            GameName = "Celeste",
            CategoryName = "Any%",
            AttemptCount = 42,
            Offset = TimeSpan.FromSeconds(-2.5),
            GameIcon = new Bitmap(16, 16)
        };
        ((Bitmap)run.GameIcon).SetPixel(4, 4, Color.FromArgb(255, 220, 40, 80));

        var seg1 = new Segment("Forsaken City", pbSplitTime: new Time(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(55)));
        var seg2 = new Segment("Old Site", pbSplitTime: new Time(TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2.5)));
        run.Add(seg1);
        run.Add(seg2);

        using var ms = new MemoryStream();
        new XMLRunSaver().Save(run, ms);
        ms.Position = 0;

        IRun loaded = new StandardFormatsRunFactory(ms, "celeste.lss").Create(new StandardComparisonGeneratorsFactory());
        Assert.Equal("Celeste", loaded.GameName);
        Assert.Equal("Any%", loaded.CategoryName);
        Assert.Equal(42, loaded.AttemptCount);
        Assert.Equal(2, loaded.Count);
        Assert.Equal("Forsaken City", loaded[0].Name);
        Assert.Equal(TimeSpan.FromMinutes(1), loaded[0].PersonalBestSplitTime.RealTime);
        Assert.NotNull(loaded.GameIcon);
        Assert.Equal(16, loaded.GameIcon.Width);
    }
}
