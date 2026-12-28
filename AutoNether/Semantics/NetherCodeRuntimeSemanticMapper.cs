#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>
/// Decodes the independent category and effect-type axes of one MNetherCodes row.  Native
/// CreateModel uses p1 as the ability asset ID and p2 as its level for effect types 1/2.
/// Unpublished raw effect values remain unknown rather than receiving inferred semantics.
/// </summary>
internal static class NetherCodeRuntimeSemanticMapper
{
    public static NetherCodeCandidate MapCandidate(
        long codeId,
        int rawCategory,
        int effectType,
        long effectParameter1,
        long effectParameter2,
        long effectParameter3,
        int rarity,
        int power,
        bool isHappening = false,
        int maxLevel = 1
    )
    {
        NetherCodeMasterSemantic semantic = NetherCodeCategorySemantics.Resolve(
            codeId,
            rawCategory
        );
        DecodeEffect(
            effectType,
            effectParameter1,
            effectParameter2,
            out int abilityLevel,
            out long abilityAssetId,
            out bool effectShapeKnown
        );
        return new NetherCodeCandidate(codeId, semantic.Family, abilityLevel)
        {
            IsKnown = semantic.IsKnown,
            EffectSemanticsKnown = effectShapeKnown,
            Category = semantic.Category,
            Rarity = rarity,
            Power = power,
            MasterEffectType = (NetherCodeMasterEffectType)effectType,
            EffectParameter1 = effectParameter1,
            EffectParameter2 = effectParameter2,
            EffectParameter3 = effectParameter3,
            AbilityAssetId = abilityAssetId,
            PartyCoverageKnown = false,
            PartyCoverage = 0,
            IsHappening = isHappening,
            MaxLevel = maxLevel < 1 ? 1 : maxLevel,
        };
    }

    public static NetherCodeState MapState(
        long codeId,
        int rawCategory,
        int effectType,
        long effectParameter1,
        long effectParameter2,
        long effectParameter3,
        int rarity,
        int power,
        int possessionAmount,
        bool isHappening = false,
        int maxLevel = 1
    )
    {
        NetherCodeMasterSemantic semantic = NetherCodeCategorySemantics.Resolve(
            codeId,
            rawCategory
        );
        DecodeEffect(
            effectType,
            effectParameter1,
            effectParameter2,
            out int abilityLevel,
            out long abilityAssetId,
            out bool effectShapeKnown
        );
        return new NetherCodeState(codeId, semantic.Family, abilityLevel)
        {
            IsKnown = semantic.IsKnown && possessionAmount >= 0,
            EffectSemanticsKnown = effectShapeKnown,
            Category = semantic.Category,
            Rarity = rarity,
            Power = power,
            MasterEffectType = (NetherCodeMasterEffectType)effectType,
            EffectParameter1 = effectParameter1,
            EffectParameter2 = effectParameter2,
            EffectParameter3 = effectParameter3,
            AbilityAssetId = abilityAssetId,
            PossessionAmount = possessionAmount,
            PartyCoverageKnown = false,
            PartyCoverage = 0,
            IsHappening = isHappening,
            MaxLevel = maxLevel < 1 ? 1 : maxLevel,
        };
    }

    /// <summary>
    /// Resolves a Nether code's authoritative playable maximum level via native
    /// <c>Project.Nether.NetherUtility.GetNetherCodeMaxLevel</c>. As of the Dec 25 build
    /// (RVA 0x5326DA0), <c>m_nether_code_level_effects</c> contains an extra sentinel row at
    /// <c>M+1</c> for every code and native <c>GetNetherCodeMaxLevel</c> returns
    /// <c>Math.Max(1, MNetherCodeLevelEffectsExtensions.GetMaxLevel(rows, codeId) - 1)</c>.
    /// When level-effect rows exist for <paramref name="codeId"/>, any missing, non-positive,
    /// or throwing native result fails closed rather than guessing from raw master rows.
    /// </summary>
    public static bool TryResolveMaxLevel(
        long codeId,
        bool hasLevelEffectRows,
        Func<long, int>? nativeGetMaxLevel,
        out int maxLevel,
        out string error
    )
    {
        maxLevel = 0;
        error = string.Empty;
        if (codeId <= 0)
        {
            error = "invalid-nether-code-id";
            return false;
        }
        if (!hasLevelEffectRows)
        {
            maxLevel = 1;
            return true;
        }
        if (nativeGetMaxLevel == null)
        {
            error = "missing-native-code-max-level-resolver:" + codeId;
            return false;
        }
        try
        {
            int resolved = nativeGetMaxLevel(codeId);
            if (resolved < 1)
            {
                error = "invalid-native-code-max-level:" + codeId + ":" + resolved;
                return false;
            }
            maxLevel = resolved;
            return true;
        }
        catch (Exception ex)
        {
            error = "native-code-max-level-exception:" + codeId + ":" + ex.GetType().Name;
            return false;
        }
    }

    /// <summary>
    /// Resolves a Nether code's playable maximum level directly from the raw
    /// <c>m_nether_code_level_effects</c> maximum row level via <see cref="NetherCodeLevelSemantics"/>.
    /// Returns <c>1</c> when <paramref name="maxTableRowLevel"/> is <c>0</c> (no level-effect rows)
    /// and fails closed for non-positive <paramref name="codeId"/> or negative row levels.
    /// </summary>
    public static bool TryResolveMaxLevelFromTable(
        long codeId,
        int maxTableRowLevel,
        out int maxLevel,
        out string error
    )
    {
        maxLevel = 0;
        error = string.Empty;
        if (codeId <= 0)
        {
            error = "invalid-nether-code-id";
            return false;
        }
        if (maxTableRowLevel < 0)
        {
            error = "invalid-nether-code-max-table-row-level:" + codeId + ":" + maxTableRowLevel;
            return false;
        }
        if (maxTableRowLevel == 0)
        {
            maxLevel = 1;
            return true;
        }
        maxLevel = NetherCodeLevelSemantics.ResolveEffectiveMaxLevel(maxTableRowLevel);
        return maxLevel >= 1;
    }

    /// <summary>
    /// Resolves the preview grant level shown for a code at <paramref name="currentLevel"/> with
    /// effective maximum level <paramref name="effectiveMaxLevel"/>, delegating to
    /// <see cref="NetherCodeLevelSemantics.ResolvePreviewGrantLevel"/>.
    /// </summary>
    public static int ResolvePreviewGrantLevel(int currentLevel, int effectiveMaxLevel) =>
        NetherCodeLevelSemantics.ResolvePreviewGrantLevel(currentLevel, effectiveMaxLevel);

    public static bool RequiresBoundedSemanticAudit(NetherCodeCandidate candidate) =>
        candidate != null
        && (!candidate.IsKnown
            || !candidate.EffectSemanticsKnown
            || candidate.MasterEffectType is NetherCodeMasterEffectType.NetherAbility
                or NetherCodeMasterEffectType.CommonAbility);

    private static void DecodeEffect(
        int rawEffectType,
        long p1,
        long p2,
        out int abilityLevel,
        out long abilityAssetId,
        out bool isKnown
    )
    {
        abilityLevel = 0;
        abilityAssetId = 0;
        isKnown = NetherCodeCategorySemantics.IsKnownEffectType(rawEffectType);
        if (!isKnown)
            return;

        switch ((NetherCodeMasterEffectType)rawEffectType)
        {
            case NetherCodeMasterEffectType.NetherAbility:
            case NetherCodeMasterEffectType.CommonAbility:
                isKnown = p1 > 0 && p2 is > 0 and <= int.MaxValue;
                if (isKnown)
                {
                    abilityAssetId = p1;
                    abilityLevel = checked((int)p2);
                }
                return;
            case NetherCodeMasterEffectType.ResearchPointBonus:
                // Non-combat research bonus code (Nether1 10028..40027, Nether2 110026..140027).
                isKnown = true;
                return;
            case NetherCodeMasterEffectType.ErosionAdditionUp:
            case NetherCodeMasterEffectType.ErosionAdditionDown:
            case NetherCodeMasterEffectType.ErosionRateUp:
            case NetherCodeMasterEffectType.ErosionRateDown:
                // Current-client code preserves these parameters but never consumes them.  The
                // enum proves only the effect identity, not an amount slot, sign, or unit.
                isKnown = false;
                return;
            default:
                isKnown = false;
                return;
        }
    }
}
