#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal readonly record struct NetherSafetyErosionModifiers(
    IReadOnlyList<NetherErosionModifier> ConservativeUpper,
    IReadOnlyList<NetherErosionModifier> OptimisticLower,
    IReadOnlyList<NetherErosionModifier> Confirmed,
    IReadOnlyList<NetherErosionModifier> OptionalCategory
);

internal readonly record struct NetherInteractiveErosionModifiers(
    IReadOnlyList<NetherErosionModifier> Primary,
    IReadOnlyList<NetherErosionModifier>? Alternate,
    int? ConfirmedAdditionDelta,
    int? OptionalAdditionDelta
);

/// <summary>
/// Single source of truth for Nether2 floor-entry difficulty erosion bounds applied by
/// <c>/nether/floor/select</c> before an owned interactive popup opens, and for reconciling
/// client-active Nether2 category-skill erosion effects whose server-side activation condition
/// may diverge from the client's level-sum calculation.  Nether1 never adds generic floor-entry
/// erosion on interactive floors and therefore always requires exact equality between the
/// pre-click snapshot and popup-entry erosion.
/// </summary>
internal static class Nether2FloorEntryErosionPolicy
{
    public static bool TryResolveSafetyModifiers(
        NetherActiveCodeErosionProjection? activeCodeErosion,
        out NetherSafetyErosionModifiers resolved,
        out string error
    )
    {
        resolved = default;
        if (activeCodeErosion == null || !activeCodeErosion.ErosionProjectionKnown)
        {
            error = activeCodeErosion?.Detail ?? "missing";
            return false;
        }

        return TryResolveSafetyModifiers(
            activeCodeErosion.ErosionEffects,
            activeCodeErosion.OptionalCategoryErosionEffects,
            out resolved,
            out error
        );
    }

    public static bool TryResolveSafetyModifiers(
        IReadOnlyList<NetherCodeEffect>? confirmedEffects,
        IReadOnlyList<NetherCodeEffect>? optionalCategoryEffects,
        out NetherSafetyErosionModifiers resolved,
        out string error
    )
    {
        resolved = default;
        if (!NetherBattleRouteProjectionBuilder.TryMapModifiers(
                confirmedEffects,
                out IReadOnlyList<NetherErosionModifier>? mappedConfirmed,
                out error
            ))
        {
            return false;
        }

        if (optionalCategoryEffects == null)
        {
            error = "missing-optional-category-nether-code-effects";
            return false;
        }

        if (!NetherBattleRouteProjectionBuilder.TryMapModifiers(
                optionalCategoryEffects,
                out IReadOnlyList<NetherErosionModifier>? mappedOptional,
                out error
            ))
        {
            return false;
        }

        IReadOnlyList<NetherErosionModifier> confirmed = mappedConfirmed!;
        IReadOnlyList<NetherErosionModifier> optional = mappedOptional!;
        if (optional.Count > 1)
        {
            error = "multiple-optional-category-erosion-modifiers";
            return false;
        }
        foreach (NetherErosionModifier modifier in optional)
        {
            if (modifier.Operation != NetherErosionOperation.Addition)
            {
                error = "non-addition-optional-category-erosion-modifier";
                return false;
            }
        }

        if (optional.Count == 0)
        {
            resolved = new NetherSafetyErosionModifiers(confirmed, confirmed, confirmed, optional);
            return true;
        }

        IReadOnlyList<NetherErosionModifier> conservativeUpper = confirmed
            .Concat(optional.Where(modifier => modifier.IsIncrease))
            .ToArray();
        IReadOnlyList<NetherErosionModifier> optimisticLower = confirmed
            .Concat(optional.Where(modifier => !modifier.IsIncrease))
            .ToArray();
        resolved = new NetherSafetyErosionModifiers(
            conservativeUpper,
            optimisticLower,
            confirmed,
            optional
        );
        return true;
    }

    public static bool TryResolveInteractiveModifiers(
        NetherRunKind runKind,
        int? preFloorErosion,
        int difficultyErosionBonus,
        int livePopupErosion,
        NetherActiveCodeErosionProjection? activeCodeErosion,
        out NetherInteractiveErosionModifiers resolved,
        out string error
    )
    {
        resolved = default;
        if (!TryResolveSafetyModifiers(
                activeCodeErosion,
                out NetherSafetyErosionModifiers safety,
                out error
            ))
        {
            return false;
        }

        int? confirmedAdditionDelta = TrySumAdditionModifierDelta(safety.Confirmed, out int confirmedDelta)
            ? confirmedDelta
            : null;
        int? optionalAdditionDelta = TrySumAdditionModifierDelta(safety.OptionalCategory, out int optionalDelta)
            ? optionalDelta
            : null;
        if (safety.OptionalCategory.Count == 0)
        {
            resolved = new NetherInteractiveErosionModifiers(
                safety.Confirmed,
                null,
                confirmedAdditionDelta,
                optionalAdditionDelta
            );
            return true;
        }

        IReadOnlyList<NetherErosionModifier> allModifiers =
            safety.Confirmed.Concat(safety.OptionalCategory).ToArray();
        if (runKind == NetherRunKind.Nether2
            && preFloorErosion is int pre
            && pre >= 0
            && difficultyErosionBonus > 0
            && livePopupErosion >= 0
            && confirmedAdditionDelta.HasValue
            && optionalAdditionDelta.HasValue)
        {
            try
            {
                int entryWithoutOptional = Math.Max(
                    0,
                    checked(pre + checked(difficultyErosionBonus + confirmedAdditionDelta.Value))
                );
                int entryWithOptional = Math.Max(
                    0,
                    checked(pre + checked(difficultyErosionBonus + checked(confirmedAdditionDelta.Value + optionalAdditionDelta.Value)))
                );
                if (entryWithoutOptional != entryWithOptional && livePopupErosion != pre)
                {
                    if (livePopupErosion == entryWithoutOptional)
                    {
                        resolved = new NetherInteractiveErosionModifiers(
                            safety.Confirmed,
                            null,
                            confirmedAdditionDelta,
                            optionalAdditionDelta
                        );
                        return true;
                    }
                    if (livePopupErosion == entryWithOptional)
                    {
                        resolved = new NetherInteractiveErosionModifiers(
                            allModifiers,
                            null,
                            confirmedAdditionDelta,
                            optionalAdditionDelta
                        );
                        return true;
                    }
                }
            }
            catch (OverflowException)
            {
                error = "nether2-entry-erosion-overflow";
                return false;
            }
        }

        resolved = new NetherInteractiveErosionModifiers(
            safety.Confirmed,
            allModifiers,
            confirmedAdditionDelta,
            optionalAdditionDelta
        );
        return true;
    }

    public static bool TryGetValidEntryErosionBounds(
        NetherRunKind runKind,
        int preFloorErosion,
        int difficultyErosionBonus,
        IReadOnlyList<NetherErosionModifier>? confirmedModifiers,
        IReadOnlyList<NetherErosionModifier>? optionalCategoryModifiers,
        out int minEntryErosion,
        out int maxEntryErosion
    )
    {
        minEntryErosion = 0;
        maxEntryErosion = 0;
        if (!TrySumAdditionModifierDelta(confirmedModifiers, out int confirmedDelta)
            || !TrySumAdditionModifierDelta(optionalCategoryModifiers, out int optionalDelta))
        {
            return false;
        }

        return TryGetValidEntryErosionBounds(
            runKind,
            preFloorErosion,
            difficultyErosionBonus,
            confirmedDelta,
            out minEntryErosion,
            out maxEntryErosion,
            optionalDelta
        );
    }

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
        out int maxEntryErosion,
        int? optionalCategoryAdditionModifierDelta = 0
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

        if (!activeAdditionModifierDelta.HasValue || !optionalCategoryAdditionModifierDelta.HasValue)
            return false;

        try
        {
            int rawEntry = checked(preFloorErosion + difficultyErosionBonus);
            int modifiedDelta = checked(difficultyErosionBonus + activeAdditionModifierDelta.Value);
            int modifiedEntry = Math.Max(0, checked(preFloorErosion + modifiedDelta));
            int withOptionalDelta = checked(modifiedDelta + optionalCategoryAdditionModifierDelta.Value);
            int withOptionalEntry = Math.Max(0, checked(preFloorErosion + withOptionalDelta));
            minEntryErosion = Math.Min(
                preFloorErosion,
                Math.Min(rawEntry, Math.Min(modifiedEntry, withOptionalEntry))
            );
            maxEntryErosion = Math.Max(
                preFloorErosion,
                Math.Max(rawEntry, Math.Max(modifiedEntry, withOptionalEntry))
            );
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
        int observedEntryErosion,
        int? optionalCategoryAdditionModifierDelta = 0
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
                out int maxEntryErosion,
                optionalCategoryAdditionModifierDelta
            )
            && observedEntryErosion >= minEntryErosion
            && observedEntryErosion <= maxEntryErosion;
    }
}
