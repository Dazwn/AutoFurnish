using AutoFurnish.Services;
using AutoFurnish.Windows;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;

namespace AutoFurnish;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider GameInterop { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IGameInventory GameInventory { get; private set; } = null!;
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IObjectTable ObjectTable { get; private set; } = null!;

    private const string CommandName = "/autofurnish";

    public Configuration Configuration { get; }
    public ActionLog ActionLog { get; } = new();
    internal FurnitureCatalog Catalog { get; }
    internal LayoutService Layouts { get; }
    internal InventoryService Inventory { get; } = new();
    internal ComparisonService Comparison { get; }
    internal RecorderService Recorder { get; } = new();
    internal ClearHouseService ClearHouse { get; }
    internal PlacementService Placement { get; }
    internal LayoutPlanner Planner { get; }

    public readonly WindowSystem WindowSystem = new("AutoFurnish");
    internal MainWindow MainWindow { get; }
    internal LogWindow LogWindow { get; }

    public Plugin()
    {
        ECommonsMain.Init(PluginInterface, this);

        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        Catalog = new FurnitureCatalog();
        Layouts = new LayoutService(Catalog, ActionLog);
        Comparison = new ComparisonService(Layouts, Inventory);
        ClearHouse = new ClearHouseService(Configuration, ActionLog, Catalog);
        Placement = new PlacementService(Configuration, ActionLog, Catalog);
        Planner = new LayoutPlanner(Catalog, Layouts);

        MainWindow = new MainWindow(this);
        LogWindow = new LogWindow(ActionLog);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(LogWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the AutoFurnish window. '/autofurnish log' opens the log.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += ToggleMainUi;

        ActionLog.Info("AutoFurnish loaded.");
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleMainUi;
        WindowSystem.RemoveAllWindows();
        CommandManager.RemoveHandler(CommandName);
        Comparison.Dispose();
        Recorder.Dispose();
        ClearHouse.Dispose();
        Placement.Dispose();
        ECommonsMain.Dispose();
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("log", System.StringComparison.OrdinalIgnoreCase))
            LogWindow.Toggle();
        else
            MainWindow.Toggle();
    }

    private void ToggleMainUi() => MainWindow.Toggle();
}
