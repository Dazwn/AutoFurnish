using System;
using Dalamud.Configuration;

namespace AutoFurnish;

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    /// <summary>Delay between two game actions, in milliseconds.</summary>
    public int ActionDelayMs { get; set; } = 750;

    /// <summary>When true, the queue only logs what it would do.</summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Last layout file loaded, to pre-fill the path box.</summary>
    public string LastLayoutPath { get; set; } = string.Empty;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
