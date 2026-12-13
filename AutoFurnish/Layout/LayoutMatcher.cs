using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AutoFurnish.Layout;

public readonly record struct PlacedObject(uint ItemId, Vector3 Position);

public static class LayoutMatcher
{
    /// <summary>
    /// Pairs layout entries with already-placed objects of the same item, closest pairs first (like
    /// MakePlace's nearest-match). Returns the indices (into <paramref name="wanted"/>) of entries that no
    /// placed object accounts for, i.e. the ones that still need placing.
    /// </summary>
    public static List<int> Unmatched(IReadOnlyList<(uint ItemId, Vector3 Position)> wanted, IReadOnlyList<PlacedObject> placed)
    {
        var pairs = new List<(float Dist, int Wanted, int Placed)>();
        for (var w = 0; w < wanted.Count; w++)
            for (var p = 0; p < placed.Count; p++)
                if (wanted[w].ItemId == placed[p].ItemId)
                    pairs.Add((Vector3.DistanceSquared(wanted[w].Position, placed[p].Position), w, p));

        var usedWanted = new HashSet<int>();
        var usedPlaced = new HashSet<int>();
        foreach (var (_, w, p) in pairs.OrderBy(x => x.Dist))
        {
            if (usedWanted.Contains(w) || usedPlaced.Contains(p)) continue;
            usedWanted.Add(w);
            usedPlaced.Add(p);
        }

        return Enumerable.Range(0, wanted.Count).Where(i => !usedWanted.Contains(i)).ToList();
    }

    /// <summary>
    /// Floor of an indoor position by height, same thresholds as MakePlace:
    /// below 0 = basement, 0–7 = ground floor, 7 and up = upstairs (only if the house has one).
    /// </summary>
    public static IndoorFloor FloorOf(float y, bool hasUpperFloor)
        => y < -0.001f ? IndoorFloor.Basement
         : y >= 6.999f && hasUpperFloor ? IndoorFloor.Upstairs
         : IndoorFloor.Ground;
}

public enum IndoorFloor { Ground, Upstairs, Basement }
