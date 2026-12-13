using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace AutoFurnish.Windows;

public sealed class MainWindow : Window
{
    private readonly Plugin plugin;

    public MainWindow(Plugin plugin) : base("AutoFurnish###AutoFurnishMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 360), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public override void Draw()
    {
        using var tabs = ImRaii.TabBar("##tabs");
        if (!tabs) return;

        using (var tab = ImRaii.TabItem("Layout"))
        {
            if (tab) ImGui.TextUnformatted("Layout loading and comparison: coming in the next step.");
        }

        using (var tab = ImRaii.TabItem("Settings"))
        {
            if (tab) DrawSettings();
        }

        if (ImGui.Button("Open log")) plugin.LogWindow.IsOpen = true;
    }

    private void DrawSettings()
    {
        var cfg = plugin.Configuration;

        var dryRun = cfg.DryRun;
        if (ImGui.Checkbox("Dry run (log only, change nothing)", ref dryRun))
        {
            cfg.DryRun = dryRun;
            cfg.Save();
        }

        var delay = cfg.ActionDelayMs;
        if (ImGui.SliderInt("Delay between actions (ms)", ref delay, 250, 5000))
        {
            cfg.ActionDelayMs = delay;
            cfg.Save();
        }
    }
}
