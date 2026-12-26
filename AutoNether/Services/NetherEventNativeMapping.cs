#nullable enable

using System;
using System.Collections.Generic;

namespace AutoNether.Services;

/// <summary>
/// One fail-closed interpretation of the raw fields exposed by
/// <c>MNetherFloorEventParts</c>.  The packaged client exposes target type and select parameter,
/// but does not prove a selectable code ID for target type 7.  Keeping this mapping in one seam
/// prevents the production bridge, pre-entry safety, and visible evidence from disagreeing.
/// </summary>
internal static class NetherEventNativeMapping
{
    public static bool TryMapTargetType(
        int rawType,
        long parameter,
        out NetherEffectKind kind,
        out int amount,
        out string detail
    )
    {
        kind = NetherEffectKind.Unknown;
        amount = 0;
        detail = string.Empty;

        if (rawType == 0)
        {
            if (parameter != 0)
            {
                detail = "unsupported-event-target-parameter:" + parameter;
                return false;
            }
            return true;
        }

        if (rawType is < 1 or > 18 || parameter < 0 || parameter > int.MaxValue)
        {
            detail = "unsupported-event-target-type-or-parameter:" + rawType;
            return false;
        }

        kind = rawType switch
        {
            <= 8 => (NetherEffectKind)rawType,
            9 => NetherEffectKind.AddHappeningCode,
            10 => NetherEffectKind.SubHappeningCode,
            11 => NetherEffectKind.SubNetherGoldRatio,
            12 => NetherEffectKind.SellCode,
            13 => NetherEffectKind.LimitHp,
            14 => NetherEffectKind.AddRandomCode,
            15 => NetherEffectKind.ToRoulette,
            16 => NetherEffectKind.ToDamageCheckBattle,
            17 => NetherEffectKind.ToTimeAttackBattle,
            18 => NetherEffectKind.ChangeRoute,
            _ => NetherEffectKind.Unknown,
        };
        if (kind == NetherEffectKind.AbyssCodeTransform && parameter != 0)
        {
            // Fresh native evidence proves only the raw integer fields and the target_type=7
            // flow flag; it does not prove that select_parameter_1 is a code identity.
            detail = "unsupported-event-target-parameter:type=7:" + parameter;
            kind = NetherEffectKind.Unknown;
            return false;
        }

        amount = kind == NetherEffectKind.AbyssCodeTransform
            ? 0
            : checked((int)parameter);
        return true;
    }

    public static bool IsCodeOfferContentId(long contentId) => contentId == 0;

    public static bool IsShopCodeContentId(long contentId) => contentId >= 0;

    public static bool IsZeroEffectPart(NetherFloorEventPartMasterRow part) =>
        part.TargetType1 == 0 && part.SelectParameter1 == 0
        && part.TargetType2 == 0 && part.SelectParameter2 == 0
        && part.TargetType3 == 0 && part.SelectParameter3 == 0
        && part.ContentType == 0 && part.ContentId == 0 && part.Amount == 0
        && part.LotteryContentId == 0 && part.LotteryAmount == 0;

    /// <summary>
    /// Coalesces duplicate additive scalar target effects (e.g., live parts 20232 two
    /// ErosionHeal(40) slots and 50063 two Heal(400) slots) while preserving first-seen order
    /// and leaving non-scalar/reward effects untouched.
    /// </summary>
    public static IReadOnlyList<NetherEffect> CoalesceAdditiveScalarEffects(
        IReadOnlyList<NetherEffect> effects
    )
    {
        if (effects == null || effects.Count <= 1)
            return effects ?? Array.Empty<NetherEffect>();

        var result = new List<NetherEffect>(effects.Count);
        var scalarIndexByKind = new Dictionary<NetherEffectKind, int>();
        foreach (NetherEffect effect in effects)
        {
            if (effect != null && IsAdditiveScalarKind(effect.Kind))
            {
                if (scalarIndexByKind.TryGetValue(effect.Kind, out int existingIndex))
                {
                    NetherEffect existing = result[existingIndex];
                    result[existingIndex] = existing with
                    {
                        Amount = checked(existing.Amount + effect.Amount),
                        Known = existing.Known && effect.Known,
                        ContentKnown = existing.ContentKnown && effect.ContentKnown,
                    };
                    continue;
                }
                scalarIndexByKind[effect.Kind] = result.Count;
            }
            result.Add(effect!);
        }
        return result;
    }

    private static bool IsAdditiveScalarKind(NetherEffectKind kind) =>
        kind is NetherEffectKind.Heal
            or NetherEffectKind.Damage
            or NetherEffectKind.Erosion
            or NetherEffectKind.ErosionHeal
            or NetherEffectKind.NetherGoldUsed
            or NetherEffectKind.TreasureKeyUsed;

    /// <summary>
    /// Exact port of MNetherFloorEventPartsExtensions.IsChoiceSelectable (RVA 0x4AC3C90).
    /// ConditionType: 1=NetherGoldOver, 2=HasHappeningCode, 3=HasCode (normal only), 4=NetherKeyOver.
    /// Target SubHappeningCode(10) also requires happeningCodeCount >= select parameter.
    /// </summary>
    public static bool IsChoiceSelectable(
        NetherFloorEventPartMasterRow part,
        int gold,
        int key,
        int normalCodeCount,
        int happeningCodeCount
    ) => IsChoiceSelectable(
        part.ConditionType,
        part.ConditionParameter,
        part.TargetType1,
        part.SelectParameter1,
        part.TargetType2,
        part.SelectParameter2,
        part.TargetType3,
        part.SelectParameter3,
        gold,
        key,
        normalCodeCount,
        happeningCodeCount
    );

    public static bool IsChoiceSelectable(
        int conditionType,
        long conditionParameter,
        int targetType1,
        long selectParameter1,
        int targetType2,
        long selectParameter2,
        int targetType3,
        long selectParameter3,
        int gold,
        int key,
        int normalCodeCount,
        int happeningCodeCount
    )
    {
        bool conditionMet = conditionType switch
        {
            0 => true,
            1 => gold >= conditionParameter,
            2 => happeningCodeCount >= conditionParameter,
            3 => normalCodeCount >= conditionParameter,
            4 => key >= conditionParameter,
            _ => false,
        };
        if (!conditionMet)
            return false;

        if (targetType1 == 10 && happeningCodeCount < selectParameter1)
            return false;
        if (targetType2 == 10 && happeningCodeCount < selectParameter2)
            return false;
        if (targetType3 == 10 && happeningCodeCount < selectParameter3)
            return false;
        return true;
    }

    public static bool IsValidResourceContentId(long contentId) => contentId >= 0;

    public static bool IsValidResourceEffectContentId(NetherEffectKind kind, long contentId) =>
        kind is NetherEffectKind.NetherGoldGain or NetherEffectKind.TreasureKeyGain
            ? IsValidResourceContentId(contentId)
            : true;

    /// <summary>
    /// Maps the raw native MItems.type transport field without narrowing outside the
    /// repository's int-valued item evidence seam.  The native field is a long; no narrower
    /// closed item-type domain is proven, so values outside the int domain remain unknown.
    /// </summary>
    public static bool TryMapItemType(long rawType, out int itemType)
    {
        itemType = 0;
        if (rawType < int.MinValue || rawType > int.MaxValue)
            return false;
        itemType = (int)rawType;
        return true;
    }

    /// <summary>
    /// The current native DropRarityLevel enum is the closed range NoEffect(0) through
    /// UniqueWeapon(5). MItems.rarity is a raw int, so values outside that proven domain remain
    /// unknown instead of being normalized to the highest known rarity.
    /// </summary>
    public static bool TryMapRewardRarity(int rawRarity, out NetherRewardRarity rarity)
    {
        rarity = NetherRewardRarity.NoEffect;
        if (rawRarity < (int)NetherRewardRarity.NoEffect
            || rawRarity > (int)NetherRewardRarity.UniqueWeapon)
        {
            return false;
        }
        rarity = (NetherRewardRarity)rawRarity;
        return true;
    }

    public static bool IsKnownRewardRarity(NetherRewardRarity rarity) =>
        TryMapRewardRarity((int)rarity, out _);

    public static bool IsBattleTargetKind(NetherEffectKind kind) =>
        kind is NetherEffectKind.Battle
            or NetherEffectKind.ToDamageCheckBattle
            or NetherEffectKind.ToTimeAttackBattle;

    public static bool IsBattleTargetRawType(int rawType) =>
        rawType is 8 or 16 or 17;
}
