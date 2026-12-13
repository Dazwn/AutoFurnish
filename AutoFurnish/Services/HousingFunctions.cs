using System;
using System.Runtime.InteropServices;

namespace AutoFurnish.Services;

/// <summary>
/// The two game functions MakePlace/ReMakePlace call (signatures as of Nov 2026). The Recorder confirmed
/// the game itself calls SelectItem when a placement starts and PlaceItem(housing, 0) when you click to drop it.
/// </summary>
public static class HousingFunctions
{
    public const string SelectItemSig = "48 85 D2 0F 84 ?? ?? ?? ?? 53 41 56 48 83 EC ?? 48 89 6C 24";
    public const string PlaceItemSig = "48 89 5C 24 10 48 89 74 24 18 57 48 83 EC 20 4C 8B 41 18 33 FF 0F B6 F2";

    public delegate void HousingItemDelegate(nint housingStruct, nint arg);

    private static bool resolved;
    private static HousingItemDelegate? selectItem;
    private static HousingItemDelegate? placeItem;

    /// <summary>Finds both functions once. False (and logged) if a game patch broke the signatures.</summary>
    public static bool Resolve(ActionLog log)
    {
        if (resolved) return selectItem != null && placeItem != null;
        resolved = true;
        try
        {
            selectItem = Marshal.GetDelegateForFunctionPointer<HousingItemDelegate>(Plugin.SigScanner.ScanText(SelectItemSig));
            placeItem = Marshal.GetDelegateForFunctionPointer<HousingItemDelegate>(Plugin.SigScanner.ScanText(PlaceItemSig));
            return true;
        }
        catch (Exception ex)
        {
            log.Error("Could not find the game's housing functions (probably changed by a game patch); automation is disabled", ex);
            selectItem = placeItem = null;
            return false;
        }
    }

    /// <summary>Same as clicking a placed item in the current furnishing mode.</summary>
    public static void SelectItem(nint housingStruct, nint item) => selectItem!(housingStruct, item);

    /// <summary>Same as clicking to drop the active item at its current position.</summary>
    public static void PlaceItem(nint housingStruct) => placeItem!(housingStruct, 0);
}
