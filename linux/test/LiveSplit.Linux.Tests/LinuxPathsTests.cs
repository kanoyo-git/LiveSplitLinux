using LiveSplit.Linux.Native.Platform;
using System;
using System.IO;
using Xunit;

namespace LiveSplit.Linux.Tests;

// The settings folder HLSR gives LiveSplit (LIVESPLIT_CONFIG_DIR) and the paths Windows LiveSplit under Wine left in
// that folder's settings.cfg.
[Collection("Environment")]
public class LinuxPathsTests
{
    [Theory]
    [InlineData(@"splits\maps\maps.lss", "splits/maps/maps.lss")]
    [InlineData(@"splits\hlsr\hl1-won\scripted.lss", "splits/hlsr/hl1-won/scripted.lss")]
    [InlineData(@"Z:\home\me\Games\x.lss", "/home/me/Games/x.lss")]
    [InlineData(@"z:\tmp\y.lsl", "/tmp/y.lsl")]
    [InlineData(@"C:\users\steamuser\x.lss", @"C:\users\steamuser\x.lss")]   // inside the prefix: not reachable
    [InlineData("/home/me/x.lss", "/home/me/x.lss")]
    [InlineData("splits/maps/maps.lss", "splits/maps/maps.lss")]
    [InlineData("", "")]
    [InlineData(null, null)]
    public void FromWindowsPath_MapsWinePaths(string input, string expected)
    {
        Assert.Equal(expected, LinuxPaths.FromWindowsPath(input));
    }

    [Fact]
    public void FromWindowsPath_KeepsAFileWhoseNameHasABackslash()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ls-paths-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string odd = Path.Combine(dir, @"a\b.lss");
            File.WriteAllText(odd, "x");
            Assert.Equal(odd, LinuxPaths.FromWindowsPath(odd));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ConfigDir_FollowsLiveSplitConfigDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ls-config-" + Guid.NewGuid().ToString("N"));
        string before = Environment.GetEnvironmentVariable("LIVESPLIT_CONFIG_DIR");
        try
        {
            Environment.SetEnvironmentVariable("LIVESPLIT_CONFIG_DIR", dir);
            Assert.Equal(Path.GetFullPath(dir), LinuxPaths.ConfigDir);
            Assert.Equal(Path.Combine(Path.GetFullPath(dir), "settings.cfg"), LinuxPaths.SettingsFilePath);
            Assert.True(Directory.Exists(dir));

            Environment.SetEnvironmentVariable("LIVESPLIT_CONFIG_DIR", null);
            Assert.EndsWith(Path.DirectorySeparatorChar + "LiveSplit", LinuxPaths.ConfigDir);
        }
        finally
        {
            Environment.SetEnvironmentVariable("LIVESPLIT_CONFIG_DIR", before);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

// Tests that change the process environment run alone: other tests read LinuxPaths.ConfigDir meanwhile.
[CollectionDefinition("Environment", DisableParallelization = true)]
public class EnvironmentCollection
{
}
