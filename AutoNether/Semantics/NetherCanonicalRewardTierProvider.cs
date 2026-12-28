#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Route-value adapter for a typed canonical reward-tier provider. It validates the exact visible
/// row identity but never derives rank-five or colour from native MItems type/rarity fields.
/// </summary>
internal static class NetherCanonicalRewardTierProvider
{
    internal static bool TryGetTypedRewardEvidence(
        NetherStrategyVisibleContentRow? row,
        out NetherEventRewardEvidence evidence
    )
    {
        evidence = null!;
        if (row == null
            || row.Kind != NetherStrategyVisibleContentKind.Item
            || !row.IsKnown
            || row.ContentId <= 0
            || row.MasterRowId <= 0
            || row.ItemType != 91
            || row.Amount <= 0)
        {
            return false;
        }
        NetherRewardRarity expectedRarity = row.CanonicalRewardTier switch
        {
            NetherCanonicalRewardTier.GoldRankFive => NetherRewardRarity.Gold,
            NetherCanonicalRewardTier.Nether2GoldBag => NetherRewardRarity.Gold,
            NetherCanonicalRewardTier.RedRankFive => NetherRewardRarity.Red,
            NetherCanonicalRewardTier.UncolouredRankFive => NetherRewardRarity.UniqueWeapon,
            _ => NetherRewardRarity.NoEffect,
        };
        if (expectedRarity == NetherRewardRarity.NoEffect || row.ItemRarity != (int)expectedRarity)
            return false;
        evidence = new NetherEventRewardEvidence(
            row.ContentId,
            row.MasterRowId,
            (int)row.ItemType,
            expectedRarity,
            row.Amount
        );
        return evidence.IsKnown;
    }

    internal static bool IsCanonicalGoldRankFiveShopContent(NetherShopContent content) =>
        IsEligibleBagShopContentForTier(content, NetherCanonicalRewardTier.GoldRankFive);

    internal static bool IsEligibleNether2GoldBagShopContent(NetherShopContent content) =>
        IsEligibleBagShopContentForTier(content, NetherCanonicalRewardTier.Nether2GoldBag);

    internal static bool IsEligibleBagShopContent(NetherShopContent content, NetherRunKind runKind) =>
        IsEligibleBagShopContentForTier(
            content,
            runKind == NetherRunKind.Nether2
                ? NetherCanonicalRewardTier.Nether2GoldBag
                : NetherCanonicalRewardTier.GoldRankFive
        );

    private static bool IsEligibleBagShopContentForTier(
        NetherShopContent content,
        NetherCanonicalRewardTier expectedTier
    ) => content.Known
        && content.ContentId > 0
        && content.ItemId > 0
        && content.ItemType == 91
        && content.Amount > 0
        && content.UsesNetherGold
        && content.Price == 300
        && content.CanonicalRewardTier == expectedTier;

    internal static bool IsCanonicalGoldRankFiveShopRow(NetherStrategyVisibleContentRow? row) =>
        IsEligibleBagShopRowForTier(row, NetherCanonicalRewardTier.GoldRankFive);

    internal static bool IsEligibleNether2GoldBagShopRow(NetherStrategyVisibleContentRow? row) =>
        IsEligibleBagShopRowForTier(row, NetherCanonicalRewardTier.Nether2GoldBag);

    internal static bool IsEligibleBagShopRow(NetherStrategyVisibleContentRow? row, NetherRunKind runKind) =>
        IsEligibleBagShopRowForTier(
            row,
            runKind == NetherRunKind.Nether2
                ? NetherCanonicalRewardTier.Nether2GoldBag
                : NetherCanonicalRewardTier.GoldRankFive
        );

    private static bool IsEligibleBagShopRowForTier(
        NetherStrategyVisibleContentRow? row,
        NetherCanonicalRewardTier expectedTier
    ) => row != null
        && row.Kind == NetherStrategyVisibleContentKind.ShopInventory
        && row.IsKnown
        && row.MasterRowId > 0
        && row.ContentId > 0
        && row.ItemType == 91
        && row.Amount > 0
        && row.Cost == 300
        && row.UsesNetherGold
        && row.CanonicalRewardTier == expectedTier;

    internal static bool IsAuthoritativeShopKeyRow(NetherStrategyVisibleContentRow? row) =>
        row != null
        && row.Kind == NetherStrategyVisibleContentKind.ShopInventory
        && row.IsKnown
        && row.IsTreasureKey
        && row.ShopKeyIdentity > 0
        && row.ContentId > 0
        && row.ContentType == 166
        && row.ItemType >= 0
        && row.Amount > 0
        && row.Cost >= 0
        && row.UsesNetherGold;

    internal static bool TryGetRankFiveTier(
        NetherStrategyVisibleContentRow? row,
        long treasureNodeId,
        long treasureEventId,
        out NetherCanonicalRewardTier tier
    )
    {
        tier = NetherCanonicalRewardTier.Unknown;
        if (row == null
            || row.Kind != NetherStrategyVisibleContentKind.Item
            || !row.IsKnown
            || row.NodeId != treasureNodeId
            || row.EventId != treasureEventId
            || row.EventPartId <= 0
            || row.ContentId <= 0
            || row.ItemType != 91
            || row.Amount <= 0)
        {
            return false;
        }
        if (row.CanonicalRewardTier is not (
                NetherCanonicalRewardTier.GoldRankFive
                or NetherCanonicalRewardTier.Nether2GoldBag
                or NetherCanonicalRewardTier.RedRankFive
                or NetherCanonicalRewardTier.UncolouredRankFive
            ))
        {
            return false;
        }
        tier = row.CanonicalRewardTier;
        return true;
    }
}
