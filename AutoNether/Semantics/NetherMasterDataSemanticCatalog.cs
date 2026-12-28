#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>Pure MasterData <c>m_items</c> input row for deterministic bag classification.</summary>
internal readonly record struct NetherMasterItemCatalogRow(
    long ItemId,
    int ItemType,
    int Rarity,
    int Value
);

/// <summary>Pure MasterData <c>m_nether_floor_shop_contents</c> input row for Shop key classification.</summary>
internal readonly record struct NetherMasterShopContentCatalogRow(
    long ShopContentId,
    int ConsumeContentType,
    long ConsumeContentId,
    int Price,
    int ContentType,
    long ContentId,
    int Amount
);

/// <summary>Pure MasterData <c>m_nether_floor_battles</c> input row for battle tier classification.</summary>
internal readonly record struct NetherMasterFloorBattleCatalogRow(
    long BattleId,
    long MapFloorMasterId,
    int BattleType,
    long BattleStageId,
    int CodeDropRatio
);

/// <summary>Snapshot-scoped Event Battle option input (<c>target_type == 8</c>) for route-safety evidence.</summary>
internal sealed record NetherMasterEventBattleOptionInput(
    long EventId,
    long EventPartId,
    int OptionNumber,
    long FloorId,
    long NodeId,
    long TargetMapFloorMasterId,
    int ProjectedEntryErosion,
    int PriorOptionHpDeltaPermille,
    IReadOnlyList<long> LivingActiveCombatCharacterIds
);

/// <summary>
/// Pure L2 deterministic semantic catalog mapping verified fresh MasterData row shapes
/// (<c>m_items</c>, <c>m_nether_floor_shop_contents</c>, <c>m_nether_floor_battles</c>, and
/// snapshot-scoped <c>target_type == 8</c> Event Battle options) into
/// <see cref="NetherStrategyTypedSemanticProviderEvidence"/>. Zero engine/IL2CPP/Project dependencies.
/// </summary>
internal static class NetherMasterDataSemanticCatalog
{
    internal const int EquipmentBagItemType = 91;
    internal const int NetherGoldContentType = 165;
    internal const int TreasureKeyContentType = 166;
    internal const int EventBattleTargetType = 8;

    private static readonly int[] ValidEquipmentBagValues =
    {
        1010, 1020, 1030, 1040, 1050, 1060, 1070, 1080,
    };

    /// <summary>
    /// Classifies an <c>m_items</c> row strictly by <c>ItemType == 91</c>, valid equipment-slot
    /// <c>Value</c> (<c>1010..1080</c>), exact <c>ItemId</c> whitelist, and exact <c>Rarity</c>.
    /// Never classifies by shop price.
    /// </summary>
    internal static bool TryClassifyEquipmentBag(
        NetherMasterItemCatalogRow row,
        out NetherCanonicalRewardTier tier
    )
    {
        tier = NetherCanonicalRewardTier.Unknown;
        if (row.ItemId <= 0
            || row.ItemType != EquipmentBagItemType
            || Array.BinarySearch(ValidEquipmentBagValues, row.Value) < 0)
        {
            return false;
        }

        if (row.Rarity == 3 && (
                row.ItemId is >= 210221 and <= 210228
                || row.ItemId is >= 210321 and <= 210328))
        {
            tier = NetherCanonicalRewardTier.GoldRankFive;
            return true;
        }

        if (row.Rarity == 3 && row.ItemId is >= 210421 and <= 210428)
        {
            tier = NetherCanonicalRewardTier.Nether2GoldBag;
            return true;
        }

        if (row.Rarity == 4 && (
                row.ItemId is >= 210231 and <= 210238
                || row.ItemId is >= 210331 and <= 210338
                || row.ItemId is >= 210431 and <= 210438))
        {
            tier = NetherCanonicalRewardTier.RedRankFive;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Classifies an <c>m_nether_floor_shop_contents</c> row as an authoritative Treasure Key
    /// strictly when paid with NetherGold (<c>165/0</c>), granting <c>166/0</c> x1 at <c>100G</c> or <c>200G</c>.
    /// </summary>
    internal static bool TryClassifyShopTreasureKey(
        NetherMasterShopContentCatalogRow row,
        out NetherShopKeyProviderEvidence evidence
    )
    {
        evidence = default;
        if (row.ShopContentId <= 0
            || row.ConsumeContentType != NetherGoldContentType
            || row.ConsumeContentId != 0
            || row.ContentType != TreasureKeyContentType
            || row.ContentId != 0
            || row.Amount != 1
            || row.Price is not (100 or 200))
        {
            return false;
        }

        evidence = new NetherShopKeyProviderEvidence(
            ShopContentId: row.ShopContentId,
            RawContentType: TreasureKeyContentType,
            ItemId: 0,
            Amount: 1,
            KeyIdentity: row.ShopContentId
        );
        return true;
    }

    /// <summary>
    /// Maps <c>MNetherFloorBattles.type</c> strictly via verified <c>NetherFloorType</c> values:
    /// <c>1 -&gt; NormalBattle</c>, <c>2 -&gt; Boss</c>, <c>3 -&gt; MiniBoss</c>. Any other value fails closed.
    /// </summary>
    internal static bool TryClassifyBattleType(
        int battleType,
        out NetherEventBattleTier tier
    )
    {
        tier = battleType switch
        {
            1 => NetherEventBattleTier.NormalBattle,
            2 => NetherEventBattleTier.Boss,
            3 => NetherEventBattleTier.MiniBoss,
            _ => NetherEventBattleTier.Unknown,
        };
        return tier != NetherEventBattleTier.Unknown;
    }

    /// <summary>
    /// Builds an unambiguous lookup from <c>MapFloorMasterId</c> to valid battle catalog row.
    /// Excludes any non-positive, duplicate/ambiguous <c>MapFloorMasterId</c>, invalid row IDs,
    /// negative <c>CodeDropRatio</c>, or unmapped <c>BattleType</c>.
    /// </summary>
    internal static IReadOnlyDictionary<long, NetherMasterFloorBattleCatalogRow> BuildUnambiguousBattlesByMapFloor(
        IReadOnlyList<NetherMasterFloorBattleCatalogRow>? battles
    )
    {
        var result = new Dictionary<long, NetherMasterFloorBattleCatalogRow>();
        if (battles == null || battles.Count == 0)
            return result;

        foreach (IGrouping<long, NetherMasterFloorBattleCatalogRow> group in battles
            .Where(row => row.MapFloorMasterId > 0)
            .GroupBy(row => row.MapFloorMasterId))
        {
            if (group.Count() != 1)
                continue;
            NetherMasterFloorBattleCatalogRow row = group.Single();
            if (row.BattleId <= 0
                || row.BattleStageId <= 0
                || row.CodeDropRatio < 0
                || !TryClassifyBattleType(row.BattleType, out _))
            {
                continue;
            }
            result[row.MapFloorMasterId] = row;
        }
        return result;
    }

    /// <summary>
    /// Resolves a snapshot-scoped Event Battle option (<c>target_type == 8</c>) against
    /// unambiguous <c>MNetherFloorBattles</c> rows keyed by <c>MapFloorMasterId</c>.
    /// </summary>
    internal static bool TryBuildEventBattleRouteSafetyEvidence(
        NetherMasterEventBattleOptionInput? option,
        IReadOnlyDictionary<long, NetherMasterFloorBattleCatalogRow> battlesByMapFloor,
        out NetherEventBattleRouteSafetyProviderEvidence evidence
    )
    {
        evidence = default;
        if (option == null
            || battlesByMapFloor == null
            || option.EventId <= 0
            || option.EventPartId <= 0
            || option.OptionNumber <= 0
            || option.FloorId <= 0
            || option.NodeId <= 0
            || option.TargetMapFloorMasterId <= 0
            || option.ProjectedEntryErosion is < 0 or > 999
            || option.LivingActiveCombatCharacterIds == null
            || option.LivingActiveCombatCharacterIds.Count == 0
            || option.LivingActiveCombatCharacterIds.Any(id => id <= 0)
            || option.LivingActiveCombatCharacterIds.Distinct().Count() != option.LivingActiveCombatCharacterIds.Count)
        {
            return false;
        }

        if (!battlesByMapFloor.TryGetValue(option.TargetMapFloorMasterId, out NetherMasterFloorBattleCatalogRow battle))
            return false;

        NetherEventBattleRouteSafetyProviderEvidence candidate = new(
            EventId: option.EventId,
            EventPartId: option.EventPartId,
            OptionNumber: option.OptionNumber,
            FloorId: option.FloorId,
            NodeId: option.NodeId,
            BattleId: battle.BattleId,
            ProjectedErosion: option.ProjectedEntryErosion,
            ProjectedHpDelta: option.PriorOptionHpDeltaPermille,
            CurrentCombatCharacterIds: option.LivingActiveCombatCharacterIds.ToArray()
        );
        if (!candidate.IsValid)
            return false;

        evidence = candidate;
        return true;
    }

    /// <summary>
    /// Builds a complete typed semantic provider evidence package from pure MasterData catalog rows.
    /// </summary>
    internal static NetherStrategyTypedSemanticProviderEvidence BuildProviderEvidence(
        IReadOnlyList<NetherMasterItemCatalogRow>? items,
        IReadOnlyList<NetherMasterShopContentCatalogRow>? shopContents,
        IReadOnlyList<NetherMasterFloorBattleCatalogRow>? battles,
        IReadOnlyList<NetherMasterEventBattleOptionInput>? eventBattleOptions = null
    )
    {
        var rewardTiers = new List<NetherCanonicalRewardTierProviderEvidence>();
        if (items != null)
        {
            foreach (NetherMasterItemCatalogRow item in items)
            {
                if (TryClassifyEquipmentBag(item, out NetherCanonicalRewardTier tier))
                {
                    rewardTiers.Add(new NetherCanonicalRewardTierProviderEvidence(
                        ItemId: item.ItemId,
                        Tier: tier,
                        ItemType: item.ItemType
                    ));
                }
            }
        }

        var shopKeys = new List<NetherShopKeyProviderEvidence>();
        if (shopContents != null)
        {
            foreach (NetherMasterShopContentCatalogRow shopRow in shopContents)
            {
                if (TryClassifyShopTreasureKey(shopRow, out NetherShopKeyProviderEvidence keyEvidence))
                    shopKeys.Add(keyEvidence);
            }
        }

        IReadOnlyDictionary<long, NetherMasterFloorBattleCatalogRow> battlesByMapFloor =
            BuildUnambiguousBattlesByMapFloor(battles);
        var battleTiers = new List<NetherEventBattleTierProviderEvidence>(battlesByMapFloor.Count);
        foreach (NetherMasterFloorBattleCatalogRow battle in battlesByMapFloor.Values)
        {
            if (TryClassifyBattleType(battle.BattleType, out NetherEventBattleTier tier))
                battleTiers.Add(new NetherEventBattleTierProviderEvidence(battle.BattleId, tier));
        }

        var routeSafety = new List<NetherEventBattleRouteSafetyProviderEvidence>();
        if (eventBattleOptions != null)
        {
            foreach (NetherMasterEventBattleOptionInput option in eventBattleOptions)
            {
                if (TryBuildEventBattleRouteSafetyEvidence(
                        option,
                        battlesByMapFloor,
                        out NetherEventBattleRouteSafetyProviderEvidence safetyEvidence))
                {
                    routeSafety.Add(safetyEvidence);
                }
            }
        }

        return new NetherStrategyTypedSemanticProviderEvidence
        {
            CanonicalRewardTiers = rewardTiers,
            ShopKeyIdentities = shopKeys,
            EventBattleTiers = battleTiers,
            EventBattleRouteSafety = routeSafety,
        };
    }
}
