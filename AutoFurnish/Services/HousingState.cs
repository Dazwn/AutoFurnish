using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace AutoFurnish.Services;

// Struct layout from MakePlace / BDTH / TargetFurniture (all maintained against current patches).
// ClientStructs does not map LayoutWorld+0x40 yet.

public enum HousingLayoutMode
{
    None = 0,
    Move = 1,
    Rotate = 2,
    Store = 3,
    Place = 4,
    Remove = 6,
}

public enum HousingItemState
{
    None = 0,
    Hover = 1,
    SoftSelect = 2,
    Active = 3,
}

[StructLayout(LayoutKind.Explicit)]
public struct HousingStructure
{
    [FieldOffset(0x00)] public HousingLayoutMode Mode;
    [FieldOffset(0x04)] public HousingLayoutMode LastMode;
    [FieldOffset(0x08)] public HousingItemState State;
    [FieldOffset(0x10)] public nint HoverItem;
    [FieldOffset(0x18)] public nint ActiveItem;
}

public static unsafe class HousingState
{
    private const int HousingStructOffset = 0x40;

    /// <summary>The furnishing-mode state, or null when not available.</summary>
    public static HousingStructure* Get()
    {
        var world = LayoutWorld.Instance();
        if (world == null) return null;
        return *(HousingStructure**)((byte*)world + HousingStructOffset);
    }

    public static HousingLayoutMode Mode
    {
        get
        {
            var s = Get();
            return s == null ? HousingLayoutMode.None : s->Mode;
        }
    }
}
