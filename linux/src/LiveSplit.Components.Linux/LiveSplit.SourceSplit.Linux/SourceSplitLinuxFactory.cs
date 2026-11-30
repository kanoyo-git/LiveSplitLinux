using LiveSplit.Model;
using LiveSplit.UI.Components;
using System;

[assembly: ComponentFactory(typeof(LiveSplit.SourceSplit.Linux.SourceSplitLinuxFactory))]

namespace LiveSplit.SourceSplit.Linux;

public sealed class SourceSplitLinuxFactory : IComponentFactory
{
    public string ComponentName => "SourceSplit (Linux & Proton)";
    public string Description => "Native Linux (ELF engine.so) and Proton/Wine (PE engine.dll) auto-splitter and game timer for Half-Life 2, Ghosting Mod, Portal, and Source Engine games.";
    public ComponentCategory Category => ComponentCategory.Control;
    public string UpdateName => ComponentName;
    public string XMLURL => string.Empty;
    public string UpdateURL => string.Empty;
    public Version Version => new(1, 0, 0);

    public IComponent Create(LiveSplitState state) => new SourceSplitLinuxComponent(state);
}
