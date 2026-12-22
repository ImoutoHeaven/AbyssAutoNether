#nullable enable

using System;
using System.Collections.Generic;

namespace AutoNether.Services;

/// <summary>
/// Single source of truth for Nether2 floor-entry difficulty erosion bounds applied by
/// <c>/nether/floor/select</c> before an owned interactive popup opens.  Nether1 never adds
/// generic floor-entry erosion on interactive floors and therefore always requires exact
/// equality between the pre-click snapshot and popup-entry erosion.
/// </summary>
internal static class Nether2FloorEntryErosionPolicy
{
    public static bool TrySumAdditionModifierDelta(
        IReadOnlyList<NetherErosionModifier>? modifiers,
        out int additionDelta
    )
    {
        additionDelta = 0;
        if (modifiers == null || modifiers.Count == 0)
            return true;

        try
        {
            int sum = 0;
            foreach (NetherErosionModifier modifier in modifiers)
            {
                if (!modifier.Known
                    || !modifier.OrderKnown
                    || modifier.Amount < 0
                    || modifier.Operation != NetherErosionOperation.Addition)
                {
                    additionDelta = 0;
                    return false;
                }

                sum = modifier.IsIncrease
                    ? checked(sum + modifier.Amount)
                    : checked(sum - modifier.Amount);
            }
            additionDelta = sum;
            return true;
        }
        catch (OverflowException)
        {
            additionDelta = 0;
            return false;
        }
    }

    public static bool TryGetValidEntryErosionBounds(
        NetherRunKind runKind,
        int preFloorErosion,
        int difficultyErosionBonus,
        int? activeAdditionModifierDelta,
        out int minEntryErosion,
        out int maxEntryErosion
    )
    {
        minEntryErosion = 0;
        maxEntryErosion = 0;
        if (preFloorErosion < 0 || difficultyErosionBonus < 0)
            return false;

        if (runKind != NetherRunKind.Nether2 || difficultyErosionBonus == 0)
        {
            minEntryErosion = preFloorErosion;
            maxEntryErosion = preFloorErosion;
            return true;
        }

        if (!activeAdditionModifierDelta.HasValue)
            return false;

        try
        {
            int rawEntry = checked(preFloorErosion + difficultyErosionBonus);
            int modifiedDelta = checked(difficultyErosionBonus + activeAdditionModifierDelta.Value);
            int modifiedEntry = Math.Max(0, checked(preFloorErosion + modifiedDelta));
            minEntryErosion = Math.Min(preFloorErosion, Math.Min(rawEntry, modifiedEntry));
            maxEntryErosion = Math.Max(preFloorErosion, Math.Max(rawEntry, modifiedEntry));
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    public static bool IsValidEntryErosion(
        NetherRunKind runKind,
        int preFloorErosion,
        int difficultyErosionBonus,
        int? activeAdditionModifierDelta,
        int observedEntryErosion
    )
    {
        if (preFloorErosion < 0 || difficultyErosionBonus < 0 || observedEntryErosion < 0)
            return false;
        if (observedEntryErosion == preFloorErosion)
            return true;

        return TryGetValidEntryErosionBounds(
                runKind,
                preFloorErosion,
                difficultyErosionBonus,
                activeAdditionModifierDelta,
                out int minEntryErosion,
                out int maxEntryErosion
            )
            && observedEntryErosion >= minEntryErosion
            && observedEntryErosion <= maxEntryErosion;
    }
}
