using LiveSplit.Model;
using LiveSplit.UI.Components;
using System;

[assembly: ComponentFactory(typeof(LiveSplit.BunnySplit.Linux.BunnySplitLinuxFactory))]

namespace LiveSplit.BunnySplit.Linux;

public sealed class BunnySplitLinuxFactory : IComponentFactory
{
    public string ComponentName => "BunnySplit / GoldSrc (Linux & Proton)";
    public string Description => "Native Linux (hl_linux hw.so / BXT) and Proton/Wine (hl.exe hw.dll WON & SteamPipe) auto-splitter for Half-Life 1, Opposing Force, and Blue Shift.";
    public ComponentCategory Category => ComponentCategory.Control;
    public string UpdateName => ComponentName;
    public string XMLURL => string.Empty;
    public string UpdateURL => string.Empty;
    public Version Version => new(1, 0, 0);

    public IComponent Create(LiveSplitState state) => new BunnySplitLinuxComponent(state);
}
