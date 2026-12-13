using System;
using System.Linq;
using System.Numerics;
using AutoFurnish.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace AutoFurnish.Windows;

public sealed class LogWindow : Window
{
    private readonly ActionLog log;
    private bool autoScroll = true;

    public LogWindow(ActionLog log) : base("AutoFurnish Log###AutoFurnishLog")
    {
        this.log = log;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(400, 200), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public override void Draw()
    {
        if (ImGui.Button("Clear")) log.Clear();
        ImGui.SameLine();
        if (ImGui.Button("Copy"))
            ImGui.SetClipboardText(string.Join(Environment.NewLine, log.Snapshot().Select(e => $"{e.Time:HH:mm:ss.fff} [{e.Level}] {e.Message}")));
        ImGui.SameLine();
        ImGui.Checkbox("Auto-scroll", ref autoScroll);

        using var child = ImRaii.Child("##log", new Vector2(-1, -1), true);
        foreach (var e in log.Snapshot())
        {
            var colour = e.Level switch
            {
                LogLevel.Error => new Vector4(1f, 0.4f, 0.4f, 1f),
                LogLevel.Warning => new Vector4(1f, 0.8f, 0.3f, 1f),
                LogLevel.Action => new Vector4(0.5f, 0.85f, 1f, 1f),
                _ => new Vector4(0.85f, 0.85f, 0.85f, 1f),
            };
            ImGui.TextColored(colour, $"{e.Time:HH:mm:ss.fff} {e.Message}");
        }

        if (autoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY())
            ImGui.SetScrollHereY(1f);
    }
}
