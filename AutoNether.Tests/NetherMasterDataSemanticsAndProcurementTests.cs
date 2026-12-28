#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherMasterDataSemanticsAndProcurementTests
{
    private static readonly int[] EquipmentSlotValues =
    {
        1010, 1020, 1030, 1040, 1050, 1060, 1070, 1080,
    };

    private static IReadOnlyList<NetherMasterItemCatalogRow> BuildAll161Type91Items()
    {
        var rows = new List<NetherMasterItemCatalogRow>(161)
        {
            // Non-bag box (rank6武器BOX, value=53)
            new(190049, 91, 3, 53),
        };

        int[] decades =
        {
            210000, 210010, 210020, 210030,
            210100, 210110, 210120, 210130,
            210200, 210210, 210220, 210230,
            210300, 210310, 210320, 210330,
            210400, 210410, 210420, 210430,
        };
        foreach (int decade in decades)
        {
            int rarity = ((decade / 10) % 10) + 1;
            for (int slot = 1; slot <= 8; slot++)
            {
                rows.Add(new NetherMasterItemCatalogRow(
                    decade + slot,
                    91,
                    rarity,
                    EquipmentSlotValues[slot - 1]
                ));
            }
        }
        return rows;
    }

    [Fact]
    public void EquipmentBags_ClassifiesExact48TargetsAcrossAll161Type91Rows()
    {
        IReadOnlyList<NetherMasterItemCatalogRow> items = BuildAll161Type91Items();
        Assert.Equal(161, items.Count);

        var goldN1 = new List<long>();
        var goldN2 = new List<long>();
        var red = new List<long>();
        var rejected = new List<long>();

        foreach (NetherMasterItemCatalogRow row in items)
        {
            bool matched = NetherMasterDataSemanticCatalog.TryClassifyEquipmentBag(
                row,
                out NetherCanonicalRewardTier tier
            );
            if (!matched)
            {
                Assert.Equal(NetherCanonicalRewardTier.Unknown, tier);
                rejected.Add(row.ItemId);
                continue;
            }
            switch (tier)
            {
                case NetherCanonicalRewardTier.GoldRankFive:
                    goldN1.Add(row.ItemId);
                    break;
                case NetherCanonicalRewardTier.Nether2GoldBag:
                    goldN2.Add(row.ItemId);
                    break;
                case NetherCanonicalRewardTier.RedRankFive:
                    red.Add(row.ItemId);
                    break;
                default:
                    Assert.Fail($"Unexpected tier {tier} for item {row.ItemId}");
                    break;
            }
        }

        Assert.Equal(16, goldN1.Count);
        Assert.Equal(8, goldN2.Count);
        Assert.Equal(24, red.Count);
        Assert.Equal(113, rejected.Count);

        Assert.Contains(190049L, rejected);
        Assert.DoesNotContain(210021L, goldN1);
        Assert.DoesNotContain(210121L, goldN1);
        Assert.DoesNotContain(210201L, goldN1);
        Assert.DoesNotContain(210211L, goldN1);
        Assert.Contains(210221L, goldN1);
        Assert.Contains(210228L, goldN1);
        Assert.Contains(210321L, goldN1);
        Assert.Contains(210328L, goldN1);
        Assert.Contains(210421L, goldN2);
        Assert.Contains(210428L, goldN2);
        Assert.Contains(210231L, red);
        Assert.Contains(210338L, red);
        Assert.Contains(210431L, red);
        Assert.Contains(210438L, red);
    }

    [Theory]
    [InlineData(110001, 31, 3, 1010)] // lens
    [InlineData(210221, 91, 2, 1010)] // wrong rarity
    [InlineData(210221, 91, 4, 1010)] // wrong rarity
    [InlineData(210221, 31, 3, 1010)] // wrong item type
    [InlineData(210221, 91, 3, 53)]   // wrong value
    [InlineData(210421, 91, 2, 1010)] // wrong rarity for N2 gold bag
    [InlineData(210431, 91, 3, 1010)] // wrong rarity for N2 red bag
    public void EquipmentBags_RejectsInvalidOrMismatchedTuples(
        long itemId,
        int itemType,
        int rarity,
        int value
    )
    {
        bool matched = NetherMasterDataSemanticCatalog.TryClassifyEquipmentBag(
            new NetherMasterItemCatalogRow(itemId, itemType, rarity, value),
            out NetherCanonicalRewardTier tier
        );
        Assert.False(matched);
        Assert.Equal(NetherCanonicalRewardTier.Unknown, tier);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(200, true)]
    [InlineData(150, false)]
    [InlineData(300, false)]
    [InlineData(0, false)]
    public void ShopTreasureKey_AcceptsOnlyExact100Or200GoldKeys(int price, bool expected)
    {
        bool matched = NetherMasterDataSemanticCatalog.TryClassifyShopTreasureKey(
            new NetherMasterShopContentCatalogRow(
                ShopContentId: 777,
                ConsumeContentType: 165,
                ConsumeContentId: 0,
                Price: price,
                ContentType: 166,
                ContentId: 0,
                Amount: 1
            ),
            out NetherShopKeyProviderEvidence evidence
        );
        Assert.Equal(expected, matched);
        if (expected)
        {
            Assert.Equal(777L, evidence.ShopContentId);
            Assert.Equal(166, evidence.RawContentType);
            Assert.Equal(0L, evidence.ItemId);
            Assert.Equal(1, evidence.Amount);
            Assert.Equal(777L, evidence.KeyIdentity);
        }
    }

    [Fact]
    public void ShopTreasureKey_RejectsNonZeroContentIdOrWrongAmountOrNonGoldCurrency()
    {
        Assert.False(NetherMasterDataSemanticCatalog.TryClassifyShopTreasureKey(
            new NetherMasterShopContentCatalogRow(1, 165, 1, 100, 166, 0, 1), out _));
        Assert.False(NetherMasterDataSemanticCatalog.TryClassifyShopTreasureKey(
            new NetherMasterShopContentCatalogRow(1, 165, 0, 100, 166, 210421, 1), out _));
        Assert.False(NetherMasterDataSemanticCatalog.TryClassifyShopTreasureKey(
            new NetherMasterShopContentCatalogRow(1, 165, 0, 100, 166, 0, 2), out _));
        Assert.False(NetherMasterDataSemanticCatalog.TryClassifyShopTreasureKey(
            new NetherMasterShopContentCatalogRow(1, 31, 0, 200, 166, 0, 1), out _));
        Assert.False(NetherMasterDataSemanticCatalog.TryClassifyShopTreasureKey(
            new NetherMasterShopContentCatalogRow(0, 165, 0, 100, 166, 0, 1), out _));
    }

    [Fact]
    public void Battles_ExcludesAmbiguousMapFloorsAndMapsVerifiedBattleTypes()
    {
        var battles = new[]
        {
            new NetherMasterFloorBattleCatalogRow(10, 100, 1, 1, 300),
            new NetherMasterFloorBattleCatalogRow(11, 101, 2, 2, 0),
            new NetherMasterFloorBattleCatalogRow(12, 102, 3, 3, 1000),
            // Duplicate MapFloorMasterId -> excluded
            new NetherMasterFloorBattleCatalogRow(13, 200, 1, 4, 300),
            new NetherMasterFloorBattleCatalogRow(14, 200, 3, 5, 300),
            // Invalid battle type -> excluded
            new NetherMasterFloorBattleCatalogRow(15, 300, 9, 6, 300),
            // Non-positive MapFloorMasterId -> excluded
            new NetherMasterFloorBattleCatalogRow(16, 0, 1, 7, 300),
        };

        IReadOnlyDictionary<long, NetherMasterFloorBattleCatalogRow> map =
            NetherMasterDataSemanticCatalog.BuildUnambiguousBattlesByMapFloor(battles);
        Assert.Equal(3, map.Count);
        Assert.True(NetherMasterDataSemanticCatalog.TryClassifyBattleType(map[100].BattleType, out NetherEventBattleTier t1));
        Assert.Equal(NetherEventBattleTier.NormalBattle, t1);
        Assert.True(NetherMasterDataSemanticCatalog.TryClassifyBattleType(map[101].BattleType, out NetherEventBattleTier t2));
        Assert.Equal(NetherEventBattleTier.Boss, t2);
        Assert.True(NetherMasterDataSemanticCatalog.TryClassifyBattleType(map[102].BattleType, out NetherEventBattleTier t3));
        Assert.Equal(NetherEventBattleTier.MiniBoss, t3);

        NetherStrategyTypedSemanticProviderEvidence provider =
            NetherMasterDataSemanticCatalog.BuildProviderEvidence(
                BuildAll161Type91Items(),
                new[]
                {
                    new NetherMasterShopContentCatalogRow(501, 165, 0, 100, 166, 0, 1),
                    new NetherMasterShopContentCatalogRow(502, 165, 0, 200, 166, 0, 1),
                    new NetherMasterShopContentCatalogRow(503, 165, 0, 300, 31, 110001, 1),
                },
                battles,
                new[]
                {
                    new NetherMasterEventBattleOptionInput(
                        EventId: 678,
                        EventPartId: 6781,
                        OptionNumber: 1,
                        FloorId: 12,
                        NodeId: 1200,
                        TargetMapFloorMasterId: 102,
                        ProjectedEntryErosion: 40,
                        PriorOptionHpDeltaPermille: 0,
                        LivingActiveCombatCharacterIds: new long[] { 101, 102 }
                    ),
                    // Out-of-range erosion -> excluded
                    new NetherMasterEventBattleOptionInput(
                        EventId: 678,
                        EventPartId: 6782,
                        OptionNumber: 2,
                        FloorId: 12,
                        NodeId: 1200,
                        TargetMapFloorMasterId: 102,
                        ProjectedEntryErosion: 1000,
                        PriorOptionHpDeltaPermille: 0,
                        LivingActiveCombatCharacterIds: new long[] { 101 }
                    ),
                    // Ambiguous target map floor -> excluded
                    new NetherMasterEventBattleOptionInput(
                        EventId: 679,
                        EventPartId: 6791,
                        OptionNumber: 1,
                        FloorId: 13,
                        NodeId: 1300,
                        TargetMapFloorMasterId: 200,
                        ProjectedEntryErosion: 30,
                        PriorOptionHpDeltaPermille: 0,
                        LivingActiveCombatCharacterIds: new long[] { 101 }
                    ),
                    // Empty party -> excluded
                    new NetherMasterEventBattleOptionInput(
                        EventId: 680,
                        EventPartId: 6801,
                        OptionNumber: 1,
                        FloorId: 14,
                        NodeId: 1400,
                        TargetMapFloorMasterId: 100,
                        ProjectedEntryErosion: 20,
                        PriorOptionHpDeltaPermille: 0,
                        LivingActiveCombatCharacterIds: Array.Empty<long>()
                    ),
                }
            );

        Assert.Equal(48, provider.CanonicalRewardTiers.Count);
        Assert.Equal(2, provider.ShopKeyIdentities.Count);
        Assert.Equal(3, provider.EventBattleTiers.Count);
        NetherEventBattleRouteSafetyProviderEvidence safety = Assert.Single(provider.EventBattleRouteSafety);
        Assert.Equal(12L, safety.BattleId);
        Assert.True(safety.IsValid);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)] // 142 codes in fresh 586-row table
    [InlineData(4, 3)] // 18 codes in fresh 586-row table
    [InlineData(5, 4)] // 46 codes in fresh 586-row table
    public void CodeLevelSemantics_MatchesSentinelRowRule(int rawMaxTableLevel, int expectedEffectiveMax)
    {
        Assert.Equal(
            expectedEffectiveMax,
            NetherCodeLevelSemantics.ResolveEffectiveMaxLevel(rawMaxTableLevel)
        );
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 3, 2)]
    [InlineData(3, 3, 3)]
    [InlineData(4, 4, 4)]
    [InlineData(2, 0, 3)]
    [InlineData(0, 3, 1)]
    public void CodeLevelSemantics_PreviewGrantLevelClampsToEffectiveMax(
        int currentLevel,
        int effectiveMaxLevel,
        int expectedPreviewLevel
    )
    {
        Assert.Equal(
            expectedPreviewLevel,
            NetherCodeLevelSemantics.ResolvePreviewGrantLevel(currentLevel, effectiveMaxLevel)
        );
        Assert.Equal(
            expectedPreviewLevel,
            NetherCodeRuntimeSemanticMapper.ResolvePreviewGrantLevel(currentLevel, effectiveMaxLevel)
        );
    }

    [Theory]
    [InlineData(10000, 0, true, 1)]
    [InlineData(10000, 2, true, 1)]
    [InlineData(10000, 4, true, 3)]
    [InlineData(10000, 5, true, 4)]
    [InlineData(10000, -1, false, 0)]
    [InlineData(0, 4, false, 0)]
    public void CodeRuntimeSemanticMapper_TryResolveMaxLevelFromTable_MatchesSentinelRule(
        long codeId,
        int maxTableRowLevel,
        bool expectedOk,
        int expectedMaxLevel
    )
    {
        bool ok = NetherCodeRuntimeSemanticMapper.TryResolveMaxLevelFromTable(
            codeId,
            maxTableRowLevel,
            out int maxLevel,
            out string error
        );
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedMaxLevel, maxLevel);
        if (expectedOk)
            Assert.Equal(string.Empty, error);
        else
            Assert.NotEmpty(error);
    }

    [Fact]
    public void CanonicalRewardTierProvider_RecognizesNether2GoldBagAsGoldRankFiveObjective()
    {
        var row = new NetherStrategyVisibleContentRow(
            NetherStrategyVisibleContentKind.Item,
            NodeId: 20,
            MasterRowId: 210421,
            ContentId: 210421
        )
        {
            IsKnown = true,
            EventId = 715,
            EventPartId = 7151,
            ItemType = 91,
            ItemRarity = (int)NetherRewardRarity.Gold,
            Amount = 1,
            CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
        };

        Assert.True(NetherCanonicalRewardTierProvider.TryGetTypedRewardEvidence(
            row,
            out NetherEventRewardEvidence evidence
        ));
        Assert.Equal(NetherRewardRarity.Gold, evidence.Rarity);
        Assert.Equal(210421L, evidence.ItemId);

        Assert.True(NetherCanonicalRewardTierProvider.TryGetRankFiveTier(
            row,
            treasureNodeId: 20,
            treasureEventId: 715,
            out NetherCanonicalRewardTier tier
        ));
        Assert.Equal(NetherCanonicalRewardTier.Nether2GoldBag, tier);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(200, true)]
    [InlineData(150, false)]
    [InlineData(300, false)]
    [InlineData(0, false)]
    public void Commitments_Accept100Or200KeyCostOnly(int keyCost, bool expectedValid)
    {
        var objective = new NetherRankFiveTreasureIdentity(30, 715, 7151);

        var shopCommitment = new NetherShopProcurementCommitment
        {
            IsKnown = true,
            RequiresRankFiveKey = true,
            Objective = objective,
            KeyContentId = 901,
            KeyCost = keyCost,
        };
        Assert.Equal(expectedValid, shopCommitment.IsValid);

        var rankFiveCommitment = new NetherRankFiveKeyProcurementCommitment
        {
            Objective = objective,
            SourceKind = NetherKeyProcurementSourceKind.ShopGold200,
            SourceNodeId = 10,
            SourceContentId = 901,
            GoldCost = keyCost,
        };
        Assert.Equal(expectedValid, rankFiveCommitment.IsValid);
    }

    [Fact]
    public void RankFiveKeyProcurement_SelectsMinimumCostAcross100G_150G_200G()
    {
        var policy = new NetherRankFiveKeyProcurementPolicy();
        var floors = new[]
        {
            new NetherFloorNode(1, 0, 0, NetherFloorNodeType.Battle),
            new NetherFloorNode(10, 1, 0, NetherFloorNodeType.Shop),
            new NetherFloorNode(15, 2, 0, NetherFloorNodeType.Event),
            new NetherFloorNode(20, 3, 0, NetherFloorNodeType.Treasure),
            new NetherFloorNode(30, 4, 0, NetherFloorNodeType.Boss),
        };
        long[] path = { 1, 10, 15, 20, 30 };
        var hardSafe = new HashSet<long> { 10, 15, 20, 30 };

        NetherStrategyVisibleContentRow[] BuildRows(int shopKeyCost) => new[]
        {
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Treasure, 20, 715, 715)
            {
                IsKnown = true,
                EventId = 715,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Item, 20, 210421, 210421)
            {
                IsKnown = true,
                EventId = 715,
                EventPartId = 7151,
                ItemType = 91,
                ItemRarity = (int)NetherRewardRarity.Gold,
                Amount = 1,
                CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, 10, 501, 501)
            {
                IsKnown = true,
                IsTreasureKey = true,
                ShopKeyIdentity = 501,
                ContentType = 166,
                ItemType = 0,
                Amount = 1,
                Cost = shopKeyCost,
                UsesNetherGold = true,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Event, 15, 601, 601)
            {
                IsKnown = true,
                EventId = 601,
                EventPartId = 6011,
                EventOptions = new[]
                {
                    new NetherStrategyVisibleEventOptionEvidence(
                        1,
                        6011,
                        new[]
                        {
                            new NetherStrategyVisibleEventEffectEvidence(
                                NetherStrategyVisibleEventEffectSource.Target1, 0, 150)
                            {
                                IsPresent = true,
                                IsKnown = true,
                                EffectKind = NetherEffectKind.NetherGoldUsed,
                                Amount = 150,
                            },
                            new NetherStrategyVisibleEventEffectEvidence(
                                NetherStrategyVisibleEventEffectSource.Target2, 0, 1)
                            {
                                IsPresent = true,
                                IsKnown = true,
                                EffectKind = NetherEffectKind.TreasureKeyGain,
                                Amount = 1,
                            },
                        }
                    ),
                },
            },
        };

        // Nether2: 100G Shop Key beats 150G Event Key
        NetherRankFiveKeyProcurementDecision n2Decision = policy.Evaluate(
            new NetherRankFiveKeyProcurementInput(
                CurrentNetherGold: 200,
                CurrentTreasureKeys: 0,
                ActiveHpPermille: new[] { 1000 },
                SelectedPathNodeIds: path,
                HardSafeNodeIds: hardSafe,
                Floors: floors,
                ContentRows: BuildRows(shopKeyCost: 100)
            )
            {
                AlreadyEnteredNodeId = 1,
            }
        );
        Assert.True(n2Decision.IsKnown);
        Assert.Equal(NetherKeyProcurementSourceKind.ShopGold200, n2Decision.SourceKind);
        Assert.Equal(100, n2Decision.GoldCost);
        Assert.Equal(100, n2Decision.Commitment!.GoldCost);
        Assert.True(n2Decision.Commitment.IsValid);

        // BindRankFiveShopCommitment preserves 100G KeyCost (not hardcoded 200)
        var shopPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Shop,
        };
        NetherRuntimePopupContext bound = NetherEventProductionEvidenceBinding.BindRankFiveShopCommitment(
            shopPopup,
            n2Decision,
            NetherRunKind.Nether2
        );
        Assert.NotNull(bound.ShopProcurementCommitment);
        Assert.Equal(100, bound.ShopProcurementCommitment!.KeyCost);
        Assert.True(bound.ShopProcurementCommitment.IsValid);

        // Nether1: 150G Event Key beats 200G Shop Key
        NetherRankFiveKeyProcurementDecision n1Decision = policy.Evaluate(
            new NetherRankFiveKeyProcurementInput(
                CurrentNetherGold: 250,
                CurrentTreasureKeys: 0,
                ActiveHpPermille: new[] { 1000 },
                SelectedPathNodeIds: path,
                HardSafeNodeIds: hardSafe,
                Floors: floors,
                ContentRows: BuildRows(shopKeyCost: 200)
            )
            {
                AlreadyEnteredNodeId = 1,
            }
        );
        Assert.True(n1Decision.IsKnown);
        Assert.Equal(NetherKeyProcurementSourceKind.EventGold150, n1Decision.SourceKind);
        Assert.Equal(150, n1Decision.GoldCost);
        Assert.True(n1Decision.Commitment!.IsValid);
    }
}
