using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoFurnish.Layout;

// This file has no Dalamud dependencies on purpose so it can be unit-tested on any OS.

public enum LayoutScope { Interior, Exterior }

/// <summary>One furniture entry from a layout file, converted to game coordinates.</summary>
/// <param name="Position">Game-space position (X, Y = up, Z).</param>
/// <param name="Yaw">Rotation around the game's up axis, radians (MakePlace convention).</param>
/// <param name="Color">Hex colour "RRGGBB" from properties.color, or null if undyed.</param>
/// <param name="ParentIndex">Index of the entry this one is attached to (tabletop/wall items), or -1.</param>
public sealed record LayoutEntry(
    int Index,
    LayoutScope Scope,
    string Name,
    uint ItemId,
    Vector3 Position,
    float Yaw,
    string? Color,
    uint MaterialItemId,
    int ParentIndex);

public sealed class ParsedLayout
{
    public string HouseSize { get; init; } = "";
    public List<LayoutEntry> Entries { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>Reads MakePlace / Re:MakePlace layout JSON (same format as MakePlacePlugin's SaveLayoutManager).</summary>
public static class MakePlaceLayout
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static ParsedLayout Parse(string json)
    {
        var dto = JsonSerializer.Deserialize<LayoutDto>(json, Options)
                  ?? throw new FormatException("Layout file is empty.");

        var result = new ParsedLayout { HouseSize = dto.HouseSize ?? "" };
        AddAll(result, LayoutScope.Interior, dto.InteriorFurniture, dto.InteriorScale);
        AddAll(result, LayoutScope.Exterior, dto.ExteriorFurniture, dto.ExteriorScale);
        return result;
    }

    private static void AddAll(ParsedLayout result, LayoutScope scope, List<FurnitureDto>? list, float scale)
    {
        if (list == null) return;
        if (!(scale > 0) || float.IsInfinity(scale))
        {
            result.Warnings.Add($"{scope}: invalid scale {scale}, using 1.");
            scale = 1;
        }

        foreach (var f in list)
        {
            var parent = Add(result, scope, f, scale, -1);
            if (f.Attachments == null) continue;
            foreach (var child in f.Attachments)
                Add(result, scope, child, scale, parent);
        }
    }

    private static int Add(ParsedLayout result, LayoutScope scope, FurnitureDto f, float scale, int parent)
    {
        var name = f.Name ?? "";
        var loc = f.Transform?.Location;
        if (loc == null || loc.Count < 3)
        {
            result.Warnings.Add($"'{name}' ({f.ItemId}): missing location, skipped.");
            return -1;
        }

        var rot = f.Transform!.Rotation;
        var q = rot is { Count: >= 4 } ? new Quaternion(rot[0], rot[1], rot[2], rot[3]) : Quaternion.Identity;

        var entry = new LayoutEntry(
            result.Entries.Count,
            scope,
            name,
            f.ItemId,
            ToGamePosition(loc[0], loc[1], loc[2], scale),
            -ZAngle(q),
            ReadColor(f.Properties),
            ReadMaterial(f.Properties),
            parent);
        result.Entries.Add(entry);
        return entry.Index;
    }

    /// <summary>MakePlace stores Z-up coordinates scaled by interior/exteriorScale; the game is Y-up.</summary>
    public static Vector3 ToGamePosition(float x, float y, float z, float scale)
        => new(x / scale, z / scale, y / scale);

    /// <summary>Yaw (rotation around Z) of a quaternion, radians. Same formula as MakePlace's ComputeZAngle.</summary>
    public static float ZAngle(Quaternion q)
    {
        var sinyCosp = 2 * (q.W * q.Z + q.X * q.Y);
        var cosyCosp = 1 - 2 * (q.Y * q.Y + q.Z * q.Z);
        return MathF.Atan2(sinyCosp, cosyCosp);
    }

    private static string? ReadColor(Dictionary<string, JsonElement>? props)
    {
        if (props == null || !props.TryGetValue("color", out var c) || c.ValueKind != JsonValueKind.String) return null;
        var s = c.GetString();
        return s is { Length: >= 6 } ? s[..6].ToUpperInvariant() : null;
    }

    private static uint ReadMaterial(Dictionary<string, JsonElement>? props)
    {
        if (props == null || !props.TryGetValue("material", out var m) || m.ValueKind != JsonValueKind.Object) return 0;
        foreach (var p in m.EnumerateObject())
            if (p.Name.Equals("itemId", StringComparison.OrdinalIgnoreCase) && p.Value.TryGetUInt32(out var id))
                return id;
        return 0;
    }

    private sealed class LayoutDto
    {
        public string? HouseSize { get; set; }
        public float InteriorScale { get; set; } = 1;
        public float ExteriorScale { get; set; } = 1;
        public List<FurnitureDto>? InteriorFurniture { get; set; }
        public List<FurnitureDto>? ExteriorFurniture { get; set; }
    }

    private sealed class FurnitureDto
    {
        public string? Name { get; set; }
        public uint ItemId { get; set; }
        public TransformDto? Transform { get; set; }
        public Dictionary<string, JsonElement>? Properties { get; set; }
        public List<FurnitureDto>? Attachments { get; set; }
    }

    private sealed class TransformDto
    {
        public List<float>? Location { get; set; }
        public List<float>? Rotation { get; set; }
    }
}
