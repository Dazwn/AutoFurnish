using System;
using System.IO;
using System.Linq;
using System.Numerics;
using AutoFurnish.Layout;
using AutoFurnish.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace AutoFurnish.Windows;

public sealed class MainWindow : Window
{
    private static readonly Vector4 Green = new(0.4f, 0.9f, 0.4f, 1f);
    private static readonly Vector4 Blue = new(0.5f, 0.85f, 1f, 1f);
    private static readonly Vector4 Yellow = new(1f, 0.8f, 0.3f, 1f);
    private static readonly Vector4 Red = new(1f, 0.4f, 0.4f, 1f);

    private enum RowFilter { All, NeedsAction, NotOwned }

    private readonly Plugin plugin;
    private readonly FileDialogManager fileDialog = new();
    private string pathInput;
    private bool clearDiscard;
    private string discardConfirm = "";
    private RowFilter filter = RowFilter.All;

    public MainWindow(Plugin plugin) : base("AutoFurnish###AutoFurnishMain")
    {
        this.plugin = plugin;
        pathInput = plugin.Configuration.LastLayoutPath;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(640, 420), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    public override void OnOpen()
    {
        plugin.Comparison.WindowOpen = true;
        plugin.ClearHouse.WindowOpen = true;
        plugin.Placement.WindowOpen = true;
    }

    public override void OnClose()
    {
        plugin.Comparison.WindowOpen = false;
        plugin.ClearHouse.WindowOpen = false;
        plugin.Placement.WindowOpen = false;
    }

    public override void Draw()
    {
        fileDialog.Draw();

        using (var tabs = ImRaii.TabBar("##tabs"))
        {
            if (tabs)
            {
                using (var tab = ImRaii.TabItem("Layout"))
                    if (tab) DrawLayoutTab();
                using (var tab = ImRaii.TabItem("Place from bags"))
                    if (tab) DrawPlaceFromBags();
                using (var tab = ImRaii.TabItem("Clear house"))
                    if (tab) DrawClearHouse();
                using (var tab = ImRaii.TabItem("Recorder"))
                    if (tab) DrawRecorder();
                using (var tab = ImRaii.TabItem("Settings"))
                    if (tab) DrawSettings();
            }
        }
    }

    private void DrawLayoutTab()
    {
        // --- file selection ---
        ImGui.SetNextItemWidth(-180);
        ImGui.InputTextWithHint("##path", "Path to MakePlace / Re:MakePlace .json", ref pathInput, 1024);
        ImGui.SameLine();
        if (ImGui.Button("Browse"))
        {
            var start = File.Exists(pathInput) ? Path.GetDirectoryName(pathInput) : null;
            fileDialog.OpenFileDialog("Open layout", "Layout{.json}", (ok, paths) =>
            {
                if (!ok || paths.Count == 0) return;
                pathInput = paths[0];
                LoadLayout();
            }, 1, start);
        }
        ImGui.SameLine();
        if (ImGui.Button("Load")) LoadLayout();

        var layouts = plugin.Layouts;
        if (!layouts.HasLayout)
        {
            ImGui.TextUnformatted("No layout loaded.");
            return;
        }

        ImGui.TextUnformatted($"{Path.GetFileName(layouts.LoadedPath)}  ·  house size: {(layouts.HouseSize.Length > 0 ? layouts.HouseSize : "?")}");
        if (layouts.Warnings.Count > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Yellow, $"{layouts.Warnings.Count} warning(s)");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join("\n", layouts.Warnings.Take(30)) + (layouts.Warnings.Count > 30 ? "\n…see log" : ""));
        }

        // --- scope / refresh ---
        var cmp = plugin.Comparison;
        var mode = (int)cmp.ScopeMode;
        ImGui.SetNextItemWidth(140);
        if (ImGui.Combo("Scope", ref mode, "Auto\0Interior\0Exterior\0"))
        {
            cmp.ScopeMode = (ScopeMode)mode;
            cmp.RequestRefresh();
        }
        ImGui.SameLine();
        var auto = cmp.AutoRefresh;
        if (ImGui.Checkbox("Auto-refresh", ref auto)) { cmp.AutoRefresh = auto; cmp.RequestRefresh(); }
        ImGui.SameLine();
        if (ImGui.Button("Rescan")) cmp.RequestRefresh();

        var snap = cmp.Snapshot;
        if (snap == null)
        {
            ImGui.TextUnformatted("Scanning…");
            return;
        }

        DrawStatus(snap);
        DrawSummary(cmp);
        DrawApplyLayout();
        DrawTable(cmp);
    }

    private static void DrawStatus(InventorySnapshot snap)
    {
        switch (snap.Location)
        {
            case HouseLocation.NotInHousing:
                ImGui.TextColored(Yellow, "You are not in a house: placed/storeroom counts are unavailable, only your bags are counted.");
                break;
            case HouseLocation.Indoors or HouseLocation.Outdoors when !snap.HasPermissions:
                ImGui.TextColored(Yellow, "You don't have furnishing permissions here.");
                break;
        }

        if ((snap.Location == HouseLocation.Outdoors) != (snap.Scope == LayoutScope.Exterior) && snap.Location != HouseLocation.NotInHousing)
            ImGui.TextColored(Yellow, $"Showing {snap.Scope.ToString().ToLowerInvariant()} items but you are {snap.Location.ToString().ToLowerInvariant()}: placed/storeroom counts are not available.");
        else if (snap.Location != HouseLocation.NotInHousing && !snap.StoreroomLoaded)
            ImGui.TextColored(Yellow, "Storeroom not loaded yet: open Housing → Furnishings → Storeroom tab once, counts update automatically.");
    }

    private void DrawApplyLayout()
    {
        var pl = plugin.Placement;
        var cfg = plugin.Configuration;
        var plan = plugin.Planner.Plan();
        if (plan == null) return;

        ImGui.Separator();
        var floorName = plan.IsApartment ? "apartment" : plan.Floor.ToString().ToLowerInvariant() + " floor";
        ImGui.TextUnformatted($"On this {floorName}: {plan.MissingOnFloor} layout item(s) not placed yet, " +
                              $"{plan.Requests.Count} of them in your bags.");
        if (plan.NotInBags > 0)
        {
            ImGui.SameLine();
            ImGui.TextColored(Yellow, $"{plan.NotInBags} not in bags");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Take them out of the storeroom (or buy them) to include them.");
        }
        if (plan.OnOtherFloors > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled($"(+{plan.OnOtherFloors} on other floors)");
        }

        var problem = pl.CheckPreconditions();
        if (!pl.Running && problem != null) ImGui.TextColored(Yellow, problem);

        using (ImRaii.Disabled(pl.Running || plugin.ClearHouse.Running || problem != null || plan.Requests.Count == 0))
        {
            if (ImGui.Button(cfg.DryRun ? "Place missing items from bags (dry run)" : $"Place {plan.Requests.Count} missing item(s) from bags"))
            {
                plugin.LogWindow.IsOpen = true;
                pl.Start(plan.Requests, "Apply layout");
            }
        }
        ImGui.SameLine();
        var dry = cfg.DryRun;
        if (ImGui.Checkbox("Dry run##layout", ref dry)) { cfg.DryRun = dry; cfg.Save(); }

        if (pl.Running)
        {
            if (pl.Phase == PlacePhase.Paused) { if (ImGui.Button("Resume##layout")) pl.Resume(); }
            else if (ImGui.Button("Pause##layout")) pl.Pause();
            ImGui.SameLine();
            if (ImGui.Button("Stop##layout")) pl.Stop("stopped by you.");
            ImGui.SameLine();
            ImGui.TextColored(Blue, $"{pl.Label} {pl.Phase}: placed {pl.Placed}, {pl.Remaining} to go");
        }
        if (pl.Status.Length > 0) ImGui.TextWrapped(pl.Status);
        ImGui.Separator();
    }

    private static void DrawSummary(ComparisonService cmp)
    {
        var rows = cmp.Rows;
        int needed = rows.Sum(r => r.Needed), placed = rows.Sum(r => Math.Min(r.Placed, r.Needed));
        int fromStore = rows.Sum(r => r.FromStoreroom), fromInv = rows.Sum(r => r.FromInventory), missing = rows.Sum(r => r.Missing);

        ImGui.TextUnformatted($"{needed} items in layout:");
        ImGui.SameLine(); ImGui.TextColored(Green, $"{placed} placed");
        ImGui.SameLine(); ImGui.TextColored(Blue, $"{fromStore} from storeroom");
        ImGui.SameLine(); ImGui.TextColored(Blue, $"{fromInv} from inventory");
        ImGui.SameLine(); ImGui.TextColored(missing > 0 ? Red : Green, $"{missing} missing");
    }

    private void DrawTable(ComparisonService cmp)
    {
        var f = (int)filter;
        ImGui.SetNextItemWidth(160);
        if (ImGui.Combo("Show", ref f, "All\0Needs placing\0Not owned\0")) filter = (RowFilter)f;
        ImGui.SameLine();
        if (ImGui.Button("Copy missing list"))
            ImGui.SetClipboardText(string.Join("\n", cmp.Rows.Where(r => r.Missing > 0).Select(r => $"{r.Missing}x {r.Name}")));

        var rows = cmp.Rows.Where(r => filter switch
        {
            RowFilter.NeedsAction => r.Status != ItemStatus.Placed,
            RowFilter.NotOwned => r.Missing > 0,
            _ => true,
        });

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable;
        using var table = ImRaii.Table("##cmp", 8, flags, new Vector2(-1, -1));
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        foreach (var col in new[] { "Need", "Placed", "Storeroom", "Bags", "→ Store", "→ Bags", "Missing" })
            ImGui.TableSetupColumn(col, ImGuiTableColumnFlags.WidthFixed, 62);
        ImGui.TableHeadersRow();

        foreach (var r in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(r.Status switch
            {
                ItemStatus.Placed => Green,
                ItemStatus.Ready => Blue,
                ItemStatus.Partial => Yellow,
                _ => Red,
            }, r.Name);
            if (r.ExtraPlaced > 0 && ImGui.IsItemHovered())
                ImGui.SetTooltip($"{r.ExtraPlaced} more placed than the layout uses");

            Cell(r.Needed); Cell(r.Placed); Cell(r.Storeroom); Cell(r.Inventory);
            Cell(r.FromStoreroom); Cell(r.FromInventory); Cell(r.Missing);
        }

        static void Cell(int v)
        {
            ImGui.TableNextColumn();
            if (v == 0) ImGui.TextDisabled("-");
            else ImGui.TextUnformatted(v.ToString());
        }
    }

    private void LoadLayout()
    {
        var path = pathInput.Trim().Trim('"');
        if (!plugin.Layouts.Load(path)) return;
        plugin.Configuration.LastLayoutPath = path;
        plugin.Configuration.Save();
        plugin.Comparison.RequestRefresh();
    }

    private void DrawPlaceFromBags()
    {
        var pb = plugin.Placement;
        var cfg = plugin.Configuration;

        ImGui.TextWrapped("Places every indoor furnishing in your bags at a random spot around where you stand, one at a time, " +
                          "the same way right-click → Place → click does. Wall-mounted items stay in your bags. " +
                          "Move to another room and run it again to spread things out.");
        ImGui.TextWrapped("Before starting: stand in your house, open Housing → Indoor Furnishings, and open your inventory. " +
                          "Keep this window open: closing it pauses the run.");
        ImGui.TextColored(Yellow, "Placing makes tradeable items untradeable (the game asks; the plugin answers Yes).");
        ImGui.Spacing();

        var problem = pb.CheckPreconditions();
        if (problem != null) ImGui.TextColored(Yellow, problem);
        else ImGui.TextColored(Green, "Ready.");

        var items = pb.EligibleItems();
        var wall = pb.WallMountedInBags();
        ImGui.TextUnformatted($"Furniture in bags: {items.Count}" + (wall > 0 ? $"  (+{wall} wall-mounted, skipped)" : ""));

        using (ImRaii.Disabled(pb.Running))
        {
            var dry = cfg.DryRun;
            if (ImGui.Checkbox("Dry run (only list what would happen)", ref dry)) { cfg.DryRun = dry; cfg.Save(); }
            var radius = pb.Radius;
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderFloat("Scatter radius (yalms)", ref radius, 1f, 10f, "%.1f")) pb.Radius = radius;
            var delay = cfg.ActionDelayMs;
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderInt("Delay between actions (ms)", ref delay, 250, 5000)) { cfg.ActionDelayMs = delay; cfg.Save(); }

            if (plugin.ClearHouse.Running) ImGui.TextColored(Yellow, "Clear house is running.");
            using (ImRaii.Disabled(problem != null || items.Count == 0 || plugin.ClearHouse.Running))
            {
                if (ImGui.Button(cfg.DryRun ? "Start (dry run)" : $"Start: place {items.Count} item(s)"))
                {
                    plugin.LogWindow.IsOpen = true;
                    pb.Start(pb.RandomRequests(), "Place from bags");
                }
            }
        }

        if (pb.Running)
        {
            ImGui.SameLine();
            if (pb.Phase == PlacePhase.Paused) { if (ImGui.Button("Resume")) pb.Resume(); }
            else if (ImGui.Button("Pause")) pb.Pause();
            ImGui.SameLine();
            if (ImGui.Button("Stop")) pb.Stop("stopped by you.");
            ImGui.TextColored(Blue, $"{pb.Label} {pb.Phase}: placed {pb.Placed}, {pb.Remaining} to go");
        }

        if (pb.Status.Length > 0) ImGui.TextWrapped(pb.Status);
    }

    private void DrawClearHouse()
    {
        var ch = plugin.ClearHouse;
        var cfg = plugin.Configuration;

        ImGui.TextWrapped("Picks up every placed indoor item, one at a time, the same way clicking it in Store mode does. " +
                          "Optionally discards the items it picked up. Items already in your bags are never touched.");
        ImGui.TextWrapped("Before starting: stand in your house, open Housing → Indoor Furnishings and switch to Store mode. " +
                          "Keep your inventory window open if you discard. Keep this window open: closing it pauses the run.");
        ImGui.Spacing();

        var problem = ch.CheckPreconditions();
        if (problem != null) ImGui.TextColored(Yellow, problem);
        else ImGui.TextColored(Green, "Ready.");

        ImGui.TextUnformatted($"Placed items loaded: {ClearHouseService.PlacedObjects().Count}   ·   free bag slots: {ClearHouseService.FreeBagSlots()}");
        ImGui.Spacing();

        using (ImRaii.Disabled(ch.Running))
        {
            if (ImGui.Checkbox("Discard the picked-up items (permanent!)", ref clearDiscard)) discardConfirm = "";
            var dry = cfg.DryRun;
            if (ImGui.Checkbox("Dry run (only list what would happen)", ref dry)) { cfg.DryRun = dry; cfg.Save(); }
            var delay = cfg.ActionDelayMs;
            ImGui.SetNextItemWidth(200);
            if (ImGui.SliderInt("Delay between actions (ms)", ref delay, 250, 5000)) { cfg.ActionDelayMs = delay; cfg.Save(); }

            var needsConfirm = clearDiscard && !cfg.DryRun;
            if (needsConfirm)
            {
                ImGui.TextColored(Red, "Discarded items are gone for good. Type DISCARD to enable Start:");
                ImGui.SetNextItemWidth(160);
                ImGui.InputText("##confirm", ref discardConfirm, 16);
            }

            if (plugin.Placement.Running) ImGui.TextColored(Yellow, "Place from bags is running.");
            var canStart = problem == null && !plugin.Placement.Running && (!needsConfirm || discardConfirm == "DISCARD");
            using (ImRaii.Disabled(!canStart))
            {
                if (ImGui.Button(cfg.DryRun ? "Start (dry run)" : clearDiscard ? "Start: pick up AND discard" : "Start: pick up"))
                {
                    plugin.LogWindow.IsOpen = true;
                    ch.Start(clearDiscard);
                    discardConfirm = "";
                }
            }
        }

        if (ch.Running)
        {
            ImGui.SameLine();
            if (ch.Phase == ClearPhase.Paused) { if (ImGui.Button("Resume")) ch.Resume(); }
            else if (ImGui.Button("Pause")) ch.Pause();
            ImGui.SameLine();
            if (ImGui.Button("Stop")) ch.Stop("stopped by you.");

            ImGui.TextColored(Blue, $"{ch.Phase}: picked up {ch.PickedUp}, discarded {ch.Discarded}, waiting to discard {ch.PendingDiscard}");
        }

        if (ch.Status.Length > 0) ImGui.TextWrapped(ch.Status);
    }

    private void DrawRecorder()
    {
        var rec = plugin.Recorder;
        ImGui.TextWrapped(
            "Read-only capture of what the game does while YOU do something by hand. It changes nothing. " +
            "Use it to record one manual pickup and one manual discard so they can be automated:");
        ImGui.TextWrapped("1. Stand in your house, open Housing → Indoor Furnishings.");
        ImGui.TextWrapped("2. Press Start recording.");
        ImGui.TextWrapped("3. Do the action ONCE by hand, start to finish (e.g. place one item from your bags into the house, " +
                          "including clicking to drop it and any confirm dialog).");
        ImGui.TextWrapped("4. If asked, also do the other variant (e.g. place one item from the storeroom).");
        ImGui.TextWrapped("5. Move the mouse as little as possible while the item follows the cursor (keeps the log short).");
        ImGui.TextWrapped("6. Press Stop, then Copy, and paste the text to the developer.");
        ImGui.Spacing();

        if (!rec.Recording)
        {
            if (ImGui.Button("Start recording")) rec.Start();
        }
        else
        {
            ImGui.TextColored(Red, "● Recording");
            ImGui.SameLine();
            if (ImGui.Button("Stop")) rec.Stop();
        }
        ImGui.SameLine();
        if (ImGui.Button("Copy")) ImGui.SetClipboardText(string.Join("\n", rec.Snapshot()));
        ImGui.SameLine();
        if (ImGui.Button("Clear")) rec.Clear();
        ImGui.SameLine();
        ImGui.TextDisabled($"{rec.LineCount} lines");

        using var child = ImRaii.Child("##rec", new Vector2(-1, -1), true, ImGuiWindowFlags.HorizontalScrollbar);
        foreach (var line in rec.Snapshot())
            ImGui.TextUnformatted(line);
        if (rec.Recording && ImGui.GetScrollY() >= ImGui.GetScrollMaxY())
            ImGui.SetScrollHereY(1f);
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

        if (ImGui.Button("Open log")) plugin.LogWindow.IsOpen = true;
    }
}
