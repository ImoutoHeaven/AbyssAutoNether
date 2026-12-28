#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

/// <summary>
/// Standalone Wave 2 end-to-end integration tests grounded in Dec 28 MasterData fixtures:
/// Nether1 Rank-5 Treasure + 200G/150G Key + F95+ 300G Shop + target_type=8 Event Battle,
/// Nether2 100G Shop Key + 300G 210421 Nether2GoldBag + BattleResult 360s Boss duration fallback,
/// and EffectiveInteractivePreEntry bridge handoff.
/// </summary>
public sealed class NetherStandaloneEndToEndOverhaulTests
{
    private static readonly NetherMasterItemCatalogRow[] Dec28Items =
    [
        new(110001, 1, 3, 0),         // 鑑定レンズ「装備」 (non-bag, sold at 300G)
        new(210021, 91, 3, 1010),     // N1 Rank-3 Gold bag (excluded)
        new(210121, 91, 3, 1010),     // N1 Rank-4 Gold bag (excluded)
        new(210221, 91, 3, 1010),     // N1 Rank-5 Gold bag
        new(210231, 91, 4, 1010),     // N1 Rank-5 Red bag
        new(210321, 91, 3, 1010),     // N1 Eroded Rank-5 Gold bag
        new(210331, 91, 4, 1010),     // N1 Eroded Rank-5 Red bag
        new(210421, 91, 3, 1010),     // N2 Dynamic Gold bag
        new(210431, 91, 4, 1010),     // N2 Dynamic Red bag
    ];

    private static readonly NetherMasterShopContentCatalogRow[] Dec28ShopContents =
    [
        new(9001, 165, 0, 200, 166, 0, 1),    // N1 200G Shop Key
        new(9002, 165, 0, 100, 166, 0, 1),    // N2 100G Shop Key
        new(9101, 165, 0, 300, 1, 110001, 1), // 300G lens (must NOT match)
        new(9102, 165, 0, 300, 1, 210021, 1), // 300G Rank-3 bag (must NOT match)
        new(9103, 165, 0, 300, 1, 210121, 1), // 300G Rank-4 bag (must NOT match)
        new(9104, 165, 0, 300, 1, 210221, 1), // N1 300G Rank-5 Gold bag
        new(9105, 165, 0, 300, 1, 210421, 1), // N2 300G Dynamic Gold bag
    ];

    private static readonly NetherMasterFloorBattleCatalogRow[] Dec28Battles =
    [
        new(5001, 8001, 3, 3001, 100), // MiniBoss
        new(5002, 8002, 2, 3002, 100), // Boss
        new(5003, 8003, 1, 3003, 50),  // NormalBattle
    ];

    [Fact]
    public void CreateScope_returns_null_safely_outside_Unity_runtime()
    {
        Assert.Null(NetherMasterDataSemanticProvider.CreateScope(null!));

        NetherSnapshot snapshot = BaseSnapshot(NetherRunKind.Nether1, mapId: 1, floorLevel: 100, gold: 500, keys: 0);
        Assert.Null(NetherMasterDataSemanticProvider.CreateScope(snapshot));
    }

    [Fact]
    public void Nether1_standalone_provider_classifies_bags_keys_event_battles_and_enforces_F95_shop_filter()
    {
        var eventBattleOption = new NetherMasterEventBattleOptionInput(
            EventId: 655,
            EventPartId: 65501,
            OptionNumber: 1,
            FloorId: 894,
            NodeId: 2,
            TargetMapFloorMasterId: 8001,
            ProjectedEntryErosion: 20,
            PriorOptionHpDeltaPermille: 0,
            LivingActiveCombatCharacterIds: [101, 102, 103, 104]
        );

        NetherSnapshot snapshot = BaseSnapshot(
            NetherRunKind.Nether1,
            mapId: 1,
            floorLevel: 100,
            gold: 500,
            keys: 0
        );
        NetherRuntimeTypedSemanticProviderScope? scope =
            NetherMasterDataSemanticProvider.CreateScopeFromRows(
                snapshot,
                Dec28Items,
                Dec28ShopContents,
                Dec28Battles,
                [eventBattleOption]
            );

        Assert.NotNull(scope);
        Assert.Equal(snapshot.Fingerprint, scope!.SnapshotFingerprint);
        NetherStrategyTypedSemanticProviderEvidence evidence = scope.Evidence;

        Assert.Equal(6, evidence.CanonicalRewardTiers.Count);
        Assert.DoesNotContain(evidence.CanonicalRewardTiers, row => row.ItemId is 110001 or 210021 or 210121);
        Assert.Contains(evidence.CanonicalRewardTiers, row => row.ItemId == 210221 && row.Tier == NetherCanonicalRewardTier.GoldRankFive);
        Assert.Contains(evidence.CanonicalRewardTiers, row => row.ItemId == 210231 && row.Tier == NetherCanonicalRewardTier.RedRankFive);
        Assert.Contains(evidence.CanonicalRewardTiers, row => row.ItemId == 210421 && row.Tier == NetherCanonicalRewardTier.Nether2GoldBag);
        Assert.Contains(evidence.CanonicalRewardTiers, row => row.ItemId == 210431 && row.Tier == NetherCanonicalRewardTier.RedRankFive);

        Assert.Equal(2, evidence.ShopKeyIdentities.Count);
        Assert.Contains(evidence.ShopKeyIdentities, k => k.ShopContentId == 9001 && k.RawContentType == 166 && k.Amount == 1);
        Assert.Contains(evidence.ShopKeyIdentities, k => k.ShopContentId == 9002 && k.RawContentType == 166 && k.Amount == 1);

        Assert.Contains(evidence.EventBattleTiers, b => b.BattleId == 5001 && b.Tier == NetherEventBattleTier.MiniBoss);
        Assert.Contains(evidence.EventBattleTiers, b => b.BattleId == 5002 && b.Tier == NetherEventBattleTier.Boss);
        Assert.Single(evidence.EventBattleRouteSafety);
        Assert.Equal(5001, evidence.EventBattleRouteSafety[0].BattleId);

        // Nether1 key procurement: 150G Event Key is preferred over 200G Shop Key.
        var floors = new[]
        {
            new NetherFloorNode(1, 95, 0, NetherFloorNodeType.Battle) { NodeId = 1 },
            new NetherFloorNode(10, 96, 0, NetherFloorNodeType.Shop) { NodeId = 10 },
            new NetherFloorNode(11, 97, 0, NetherFloorNodeType.Event) { NodeId = 11 },
            new NetherFloorNode(12, 98, 0, NetherFloorNodeType.Treasure) { NodeId = 12 },
            new NetherFloorNode(13, 99, 0, NetherFloorNodeType.Boss) { NodeId = 13 },
        };
        var contentRows = new[]
        {
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, 10, 9001, 9001)
            {
                IsKnown = true,
                Cost = 200,
                UsesNetherGold = true,
                ContentType = 166,
                Amount = 1,
                IsTreasureKey = true,
                ShopKeyIdentity = 9001,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Event, 11, 715, 715)
            {
                IsKnown = true,
                EventId = 715,
                EventOptions =
                [
                    new NetherStrategyVisibleEventOptionEvidence(
                        OptionNumber: 1,
                        EventPartId: 71501,
                        Effects:
                        [
                            new NetherStrategyVisibleEventEffectEvidence(NetherStrategyVisibleEventEffectSource.Target1, 0, 150) { EffectKind = NetherEffectKind.NetherGoldUsed, Amount = 150, IsPresent = true, IsKnown = true },
                            new NetherStrategyVisibleEventEffectEvidence(NetherStrategyVisibleEventEffectSource.Target2, 0, 1) { EffectKind = NetherEffectKind.TreasureKeyGain, Amount = 1, IsPresent = true, IsKnown = true },
                        ]
                    ),
                ],
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Treasure, 12, 720, 0)
            {
                IsKnown = true,
                EventId = 720,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Item, 12, 72001, 210231)
            {
                IsKnown = true,
                EventId = 720,
                EventPartId = 72001,
                Amount = 1,
                CanonicalRewardTier = NetherCanonicalRewardTier.RedRankFive,
                ItemType = 91,
                ItemRarity = (int)NetherRewardRarity.Red,
            },
        };
        NetherRankFiveKeyProcurementDecision keyDecision = new NetherRankFiveKeyProcurementPolicy().Evaluate(
            new NetherRankFiveKeyProcurementInput(
                CurrentNetherGold: 500,
                CurrentTreasureKeys: 0,
                ActiveHpPermille: [1000, 1000, 1000, 1000],
                SelectedPathNodeIds: [1, 10, 11, 12, 13],
                HardSafeNodeIds: new HashSet<long> { 1, 10, 11, 12, 13 },
                Floors: floors,
                ContentRows: contentRows
            )
            {
                AlreadyEnteredNodeId = 1,
                MaximumBattleEntryErosionPoint = 20,
            }
        );
        Assert.True(keyDecision.IsKnown);
        Assert.NotNull(keyDecision.Commitment);
        Assert.Equal(NetherKeyProcurementSourceKind.EventGold150, keyDecision.Commitment!.SourceKind);
        Assert.Equal(150, keyDecision.Commitment.GoldCost);

        // F95+ Shop: buys 300G Rank-5 Gold bag (210221), ignores 300G lens (110001) and Rank-3/4 bags.
        var shopContents = new[]
        {
            new NetherShopContent(9101, 110001, 1, NetherRewardRarity.NoEffect, 300, true) { RawContentType = 1, CanonicalRewardTier = NetherCanonicalRewardTier.Unknown },
            new NetherShopContent(9102, 210021, 91, NetherRewardRarity.NoEffect, 300, true) { RawContentType = 1, CanonicalRewardTier = NetherCanonicalRewardTier.Unknown },
            new NetherShopContent(9103, 210121, 91, NetherRewardRarity.NoEffect, 300, true) { RawContentType = 1, CanonicalRewardTier = NetherCanonicalRewardTier.Unknown },
            new NetherShopContent(9104, 210221, 91, NetherRewardRarity.NoEffect, 300, true) { RawContentType = 1, CanonicalRewardTier = NetherCanonicalRewardTier.GoldRankFive },
        };
        NetherShopDecision shopDecision = new NetherEventPolicy().DecideShop(
            snapshot,
            shopContents,
            new NetherAutoClimbSettings { StrategyMode = NetherStrategyMode.Equipment, ShopMode = NetherShopMode.EquipmentBags }
        );
        Assert.Equal(NetherShopDecisionKind.Buy, shopDecision.Kind);
        Assert.Equal(9104, shopDecision.ContentId);
        Assert.Equal(210221, shopDecision.ItemId);
    }

    [Fact]
    public void Nether2_prefers_100G_shop_key_reserves_key_gold_for_300G_bag_and_resolves_360s_boss_duration()
    {
        NetherSnapshot snapshot350 = BaseSnapshot(
            NetherRunKind.Nether2,
            mapId: 2,
            floorLevel: 15,
            gold: 350,
            keys: 0
        );
        NetherRuntimeTypedSemanticProviderScope? scope =
            NetherMasterDataSemanticProvider.CreateScopeFromRows(
                snapshot350,
                Dec28Items,
                Dec28ShopContents,
                Dec28Battles
            );
        Assert.NotNull(scope);

        // N2 key procurement: 100G Shop Key is preferred over 150G Event Key for ev=716 Red Treasure (210431).
        var floors = new[]
        {
            new NetherFloorNode(1, 15, 0, NetherFloorNodeType.Battle) { NodeId = 1 },
            new NetherFloorNode(10, 16, 0, NetherFloorNodeType.Shop) { NodeId = 10 },
            new NetherFloorNode(11, 17, 0, NetherFloorNodeType.Event) { NodeId = 11 },
            new NetherFloorNode(12, 18, 0, NetherFloorNodeType.Treasure) { NodeId = 12 },
            new NetherFloorNode(13, 19, 0, NetherFloorNodeType.Boss) { NodeId = 13 },
        };
        var contentRows = new[]
        {
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, 10, 9002, 9002)
            {
                IsKnown = true,
                Cost = 100,
                UsesNetherGold = true,
                ContentType = 166,
                Amount = 1,
                IsTreasureKey = true,
                ShopKeyIdentity = 9002,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Event, 11, 716, 716)
            {
                IsKnown = true,
                EventId = 716,
                EventOptions =
                [
                    new NetherStrategyVisibleEventOptionEvidence(
                        OptionNumber: 1,
                        EventPartId: 71601,
                        Effects:
                        [
                            new NetherStrategyVisibleEventEffectEvidence(NetherStrategyVisibleEventEffectSource.Target1, 0, 150) { EffectKind = NetherEffectKind.NetherGoldUsed, Amount = 150, IsPresent = true, IsKnown = true },
                            new NetherStrategyVisibleEventEffectEvidence(NetherStrategyVisibleEventEffectSource.Target2, 0, 1) { EffectKind = NetherEffectKind.TreasureKeyGain, Amount = 1, IsPresent = true, IsKnown = true },
                        ]
                    ),
                ],
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Treasure, 12, 721, 0)
            {
                IsKnown = true,
                EventId = 721,
            },
            new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Item, 12, 72101, 210431)
            {
                IsKnown = true,
                EventId = 721,
                EventPartId = 72101,
                Amount = 1,
                CanonicalRewardTier = NetherCanonicalRewardTier.RedRankFive,
                ItemType = 91,
                ItemRarity = (int)NetherRewardRarity.Red,
            },
        };
        NetherRankFiveKeyProcurementDecision keyDecision = new NetherRankFiveKeyProcurementPolicy().Evaluate(
            new NetherRankFiveKeyProcurementInput(
                CurrentNetherGold: 350,
                CurrentTreasureKeys: 0,
                ActiveHpPermille: [1000, 1000, 1000, 1000],
                SelectedPathNodeIds: [1, 10, 11, 12, 13],
                HardSafeNodeIds: new HashSet<long> { 1, 10, 11, 12, 13 },
                Floors: floors,
                ContentRows: contentRows
            )
            {
                AlreadyEnteredNodeId = 1,
                MaximumBattleEntryErosionPoint = 20,
            }
        );
        Assert.True(keyDecision.IsKnown);
        Assert.NotNull(keyDecision.Commitment);
        Assert.Equal(NetherKeyProcurementSourceKind.ShopGold200, keyDecision.Commitment!.SourceKind);
        Assert.Equal(100, keyDecision.Commitment.GoldCost);

        // With 350G and 100G Key commitment: buys 100G Key only (reserving 100G for the key).
        var shopContents = new[]
        {
            new NetherShopContent(9002, 0, 0, NetherRewardRarity.NoEffect, 100, true) { RawContentType = 166, IsTreasureKey = true, ShopKeyIdentity = 9002 },
            new NetherShopContent(9105, 210421, 91, NetherRewardRarity.NoEffect, 300, true) { RawContentType = 1, CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag },
        };
        var settings = new NetherAutoClimbSettings { StrategyMode = NetherStrategyMode.Equipment, ShopMode = NetherShopMode.EquipmentBags };
        NetherShopDecision decision350 = new NetherEventPolicy().DecideShop(
            snapshot350,
            shopContents,
            settings,
            commitment: new NetherShopProcurementCommitment
            {
                IsKnown = true,
                RequiresRankFiveKey = true,
                Objective = new NetherRankFiveTreasureIdentity(12, 716, 71601),
                KeyContentId = 9002,
                KeyCost = 100,
                RequiresRankFiveBag = false,
            }
        );
        Assert.Equal(NetherShopDecisionKind.Buy, decision350.Kind);
        Assert.Equal(9002, decision350.ContentId);
        Assert.True(decision350.IsTreasureKey);

        // After buying the Key (keys=1, gold=400G -> buys 300G 210421 Nether2GoldBag).
        NetherSnapshot snapshot400 = snapshot350 with { NetherGold = 400, TreasureKeyCount = 1 };
        NetherShopDecision decision400 = new NetherEventPolicy().DecideShop(snapshot400, shopContents, settings);
        Assert.Equal(NetherShopDecisionKind.Buy, decision400.Kind);
        Assert.Equal(9105, decision400.ContentId);
        Assert.Equal(210421, decision400.ItemId);

        // BattleResult 360s Boss duration fallback when snapshot.Floors is empty.
        NetherSnapshot battleResultSnapshot = snapshot350 with { Floors = Array.Empty<NetherFloorNode>() };
        NetherCodePolicyRouteEvidence routeEvidence =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                battleResultSnapshot,
                [new NetherStrategyBattleMasterRow(5002, 8002, (int)NetherFloorNodeType.Boss, 3002, 100)],
                [new NetherCodePolicyBattleStageRow(3002, 360)],
                [new NetherCodePolicyBossFloorRow(2, 8002, 20)]
            );
        Assert.True(routeEvidence.BossDurationKnown);
        Assert.Equal(360, routeEvidence.BossDurationSeconds);
    }

    [Fact]
    public void TryExtractEventBattlePartDeltas_parses_HP_erosion_and_fails_closed_on_invalid_slots()
    {
        // Damage(200) + Battle(819) -> priorHpDeltaPermille = -200, directErosionDelta = 0
        Assert.True(NetherMasterDataSemanticProvider.TryExtractEventBattlePartDeltas(
            conditionType: 0,
            slot1: (2, 200),
            slot2: (8, 819),
            slot3: (0, 0),
            out long targetId,
            out int priorHpDelta,
            out int erosionDelta
        ));
        Assert.Equal(819, targetId);
        Assert.Equal(-200, priorHpDelta);
        Assert.Equal(0, erosionDelta);

        // Heal(150) + Erosion(15) + Battle(819) -> +150 HP, +15 erosion
        Assert.True(NetherMasterDataSemanticProvider.TryExtractEventBattlePartDeltas(
            conditionType: 0,
            slot1: (1, 150),
            slot2: (3, 15),
            slot3: (8, 819),
            out targetId,
            out priorHpDelta,
            out erosionDelta
        ));
        Assert.Equal(819, targetId);
        Assert.Equal(150, priorHpDelta);
        Assert.Equal(15, erosionDelta);

        // Duplicate target_type == 8 -> fail closed
        Assert.False(NetherMasterDataSemanticProvider.TryExtractEventBattlePartDeltas(
            conditionType: 0,
            slot1: (8, 819),
            slot2: (8, 820),
            slot3: (0, 0),
            out _,
            out _,
            out _
        ));

        // Unknown target_type == 99 -> fail closed
        Assert.False(NetherMasterDataSemanticProvider.TryExtractEventBattlePartDeltas(
            conditionType: 0,
            slot1: (99, 10),
            slot2: (8, 819),
            slot3: (0, 0),
            out _,
            out _,
            out _
        ));

        // Non-zero condition_type -> fail closed
        Assert.False(NetherMasterDataSemanticProvider.TryExtractEventBattlePartDeltas(
            conditionType: 1,
            slot1: (2, 200),
            slot2: (8, 819),
            slot3: (0, 0),
            out _,
            out _,
            out _
        ));
    }

    [Fact]
    public void Bridge_ApplyEffectiveInteractivePreEntry_binds_matching_refined_result_and_rejects_mismatch()
    {
        const long eventNodeId = 200;
        const long eventFloorMasterId = 894;
        NetherSnapshot snap = BaseSnapshot(NetherRunKind.Nether2, mapId: 2, floorLevel: 26, gold: 400, keys: 1) with
        {
            ErosionPoint = 55,
            MaxErosionPoint = 55,
        };
        NetherRuntimeBridge bridge = NetherRuntimeBridge.Instance;
        var floorModel = new { MNetherMapFloorId = eventFloorMasterId, ExtendId = 655L, FloorType = (int)NetherFloorNodeType.Event };
        var mapFloorRows = new[] { new { id = eventFloorMasterId, min_erosion_point = 0L, max_erosion_point = 999L } };
        var eventRows = new[]
        {
            new
            {
                id = 655L,
                m_nether_map_floor_id = eventFloorMasterId,
                weight = 100,
                type = 1,
                m_nether_floor_event_part_id_1 = 21001L,
                m_nether_floor_event_part_id_2 = 21002L,
                m_nether_floor_event_part_id_3 = 0L,
                m_nether_floor_event_part_id_4 = 0L,
            },
        };
        var partRows = new[]
        {
            new
            {
                id = 21001L,
                target_type_1 = 2,
                select_parameter_1 = 100L,
                target_type_2 = 0,
                select_parameter_2 = 0L,
                target_type_3 = 0,
                select_parameter_3 = 0L,
                content_type = 0,
                content_id = 0L,
                amount = 0L,
                condition_type = 0,
                condition_parameter = 0,
                success_event_part_id = 0L,
                failure_event_part_id = 0L,
                m_nether_floor_event_part_content_id = 1L,
                m_nether_floor_event_part_amount = 1,
            },
            new
            {
                id = 21002L,
                target_type_1 = 3,
                select_parameter_1 = 40L,
                target_type_2 = 0,
                select_parameter_2 = 0L,
                target_type_3 = 0,
                select_parameter_3 = 0L,
                content_type = 0,
                content_id = 0L,
                amount = 0L,
                condition_type = 0,
                condition_parameter = 0,
                success_event_part_id = 0L,
                failure_event_part_id = 0L,
                m_nether_floor_event_part_content_id = 0L,
                m_nether_floor_event_part_amount = 0,
            },
        };
        var settings = new NetherAutoClimbSettings { StrategyMode = NetherStrategyMode.Equipment };
        NetherRuntimeInteractivePreEntryInputsResult initial =
            bridge.CaptureManagedInteractivePreEntryFloor(
                snap,
                settings,
                floorModel,
                mapFloorRows,
                eventRows,
                partRows,
                itemRows: null,
                battleRows: null,
                floorNodeId: eventNodeId,
                canCloseShop: false,
                activeCodeErosion: new NetherActiveCodeErosionProjectionMapper().Map(
                    Array.Empty<NetherPossessionCodeErosionInput>(),
                    Array.Empty<NetherCodeErosionMasterInput>()
                )
            );
        Assert.True(initial.IsSuccess);

        // Build refined pre-entry downgrading event 655 to option 1 (horizon-safe).
        NetherRuntimeInteractivePreEntryCaptureResult originalCapture = initial.ByFloorNodeId[eventNodeId];
        NetherRuntimeInteractivePreEntryCaptureResult refinedCapture = originalCapture with
        {
            Safety = originalCapture.Safety with
            {
                SafeOptionNumberByEventId = new Dictionary<long, int> { [655] = 1 },
            },
        };
        NetherRuntimeInteractivePreEntryInputsResult refined =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult> { [eventNodeId] = refinedCapture },
                snap.Fingerprint
            );

        // Matching snapshot fingerprint is applied onto bridge state.
        bridge.ApplyEffectiveInteractivePreEntry(refined);
        Assert.Same(refined, bridge.LatestInteractivePreEntryInputsForTesting);
        Assert.Equal(
            1,
            bridge.LatestInteractivePreEntryInputsForTesting!.ByFloorNodeId[eventNodeId].Safety.SafeOptionNumberByEventId[655]
        );

        // Mismatched snapshot fingerprint is rejected and leaves bridge state unchanged.
        NetherSnapshot staleSnap = snap with { FloorLevel = 99, MapHash = "stale" };
        NetherRuntimeInteractivePreEntryInputsResult mismatched =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>(),
                staleSnap.Fingerprint
            );
        bridge.ApplyEffectiveInteractivePreEntry(mismatched);
        Assert.Same(refined, bridge.LatestInteractivePreEntryInputsForTesting);

        // Binding a live popup against bridge.LatestInteractivePreEntryInputsForTesting preserves option 1 binding.
        var rawPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Event,
            RawFloorType = (int)NetherFloorNodeType.Event,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 1,
            Sequence = 1,
            RouteOwnedNodeId = eventNodeId,
            FloorId = eventFloorMasterId,
            NodeId = eventNodeId,
            Options =
            [
                new NetherEventOption(
                    1,
                    [
                        new NetherEffect(NetherEffectKind.Damage, 100),
                        new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1) { ContentId = 1 },
                    ]
                )
                {
                    EventId = 655,
                    EventPartId = 21001,
                    RequiresExactBinding = true,
                },
                new NetherEventOption(
                    2,
                    [
                        new NetherEffect(NetherEffectKind.Erosion, 40),
                    ]
                )
                {
                    EventId = 655,
                    EventPartId = 21002,
                    RequiresExactBinding = true,
                },
            ],
        };
        NetherRuntimePopupContext boundPopup = NetherEventProductionEvidenceBinding.Bind(
            rawPopup,
            package: null,
            bridge.LatestInteractivePreEntryInputsForTesting,
            settings,
            new NetherActiveCodeErosionProjectionMapper().Map(
                Array.Empty<NetherPossessionCodeErosionInput>(),
                Array.Empty<NetherCodeErosionMasterInput>()
            ),
            liveErosionPoint: 55,
            liveMaxErosionPoint: 55
        );
        Assert.Equal(2, boundPopup.Options.Count);
        Assert.Equal(1, boundPopup.Options[0].OptionNumber);
        Assert.Equal(21001, boundPopup.Options[0].EventPartId);
    }

    [Fact]
    public void Standalone_Nether2_BattleResult_resolves_360s_boss_horizon_upgrades_owned_combat_code_over_research_bonus_and_allows_mixed_element_threshold_5()
    {
        NetherSnapshot battleResultSnapshot = BaseSnapshot(
            NetherRunKind.Nether2,
            mapId: 2,
            floorLevel: 15,
            gold: 400,
            keys: 1
        ) with
        {
            Floors = Array.Empty<NetherFloorNode>(),
            CodeCapacity = 5,
        };

        NetherCodePolicyRouteEvidence routeEvidence =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                battleResultSnapshot,
                [new NetherStrategyBattleMasterRow(5002, 8002, (int)NetherFloorNodeType.Boss, 3002, 100)],
                [new NetherCodePolicyBattleStageRow(3002, 360)],
                [new NetherCodePolicyBossFloorRow(2, 8002, 20)]
            );
        Assert.True(routeEvidence.BossDurationKnown);
        Assert.Equal(360, routeEvidence.BossDurationSeconds);

        // At capacity (5/5): 4 Rush codes (including Lv.1 120002) + 1 ResearchPointBonus (120026).
        // Mixed-element Nether2 party: Fire/Passion (2) + Light/Impact (1).
        var portfolio = new NetherCodePortfolio
        {
            Capacity = 5,
            ReloadCount = 0,
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            CurrentCodes =
            [
                new(120002, NetherCodeFamily.Rush, 1) { IsKnown = true, Power = 400, MaxLevel = 5, PartyCoverageKnown = true, PartyCoverage = 1 },
                new(120003, NetherCodeFamily.Rush, 1) { IsKnown = true, Power = 400, MaxLevel = 5, PartyCoverageKnown = true, PartyCoverage = 1 },
                new(120004, NetherCodeFamily.Rush, 1) { IsKnown = true, Power = 400, MaxLevel = 5, PartyCoverageKnown = true, PartyCoverage = 1 },
                new(120005, NetherCodeFamily.Rush, 1) { IsKnown = true, Power = 400, MaxLevel = 5, PartyCoverageKnown = true, PartyCoverage = 1 },
                new(120026, NetherCodeFamily.Rush, 1)
                {
                    IsKnown = true,
                    Power = 1000,
                    MaxLevel = 3,
                    MasterEffectType = NetherCodeMasterEffectType.ResearchPointBonus,
                    PartyCoverageKnown = true,
                    PartyCoverage = 1,
                },
            ],
        };
        NetherCodeCandidate rushUpgrade = new(120002, NetherCodeFamily.Rush, 2)
        {
            IsKnown = true,
            Power = 900,
            MaxLevel = 5,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodeCandidate researchCandidate = new(120027, NetherCodeFamily.Rush, 1)
        {
            IsKnown = true,
            Power = 5000,
            MaxLevel = 3,
            MasterEffectType = NetherCodeMasterEffectType.ResearchPointBonus,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        var evidence = new NetherCodePolicyEvidence
        {
            RunKind = NetherRunKind.Nether2,
            ActiveParty =
            [
                new NetherStrategyPartyMember(101, 0, NetherPartyPosition.Forward, ElementType: 2, NetherCrestIdentity.Passion, HpPermille: 1000, IsAlive: true, Level: 80, LimitBreakCount: 0),
                new NetherStrategyPartyMember(102, 1, NetherPartyPosition.Back, ElementType: 1, NetherCrestIdentity.Impact, HpPermille: 1000, IsAlive: true, Level: 80, LimitBreakCount: 0),
            ],
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [120002] = new() { IsKnown = true },
                [120027] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [120002] = NetherMechanismValue.ReachableUnquantified("combat-upgrade"),
                [120027] = NetherMechanismValue.ReachableUnquantified("research-only"),
            },
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            CodeReloadReserve = 1,
        };
        NetherCodeDecision decision = new NetherCodePolicy().Decide(
            portfolio,
            [rushUpgrade, researchCandidate],
            settings,
            evidence
        );
        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(120002, decision.SelectedCodeId);
        Assert.Equal(0, decision.RemoveCodeId);
    }

    private static NetherSnapshot BaseSnapshot(
        NetherRunKind runKind,
        long mapId,
        int floorLevel,
        int gold,
        int keys
    ) => new()
    {
        Status = NetherSessionStatus.Play,
        RunKind = runKind,
        MapId = mapId,
        FloorLevel = floorLevel,
        CurrentFloorId = 1,
        CurrentNodeId = 1,
        ErosionPoint = 20,
        MaxErosionPoint = 100,
        NetherGold = gold,
        TreasureKeyCount = keys,
        CodeCapacity = 10,
        Characters =
        [
            new NetherCharacterState(101, 1000, IsActive: true),
            new NetherCharacterState(102, 1000, IsActive: true),
            new NetherCharacterState(103, 1000, IsActive: true),
            new NetherCharacterState(104, 1000, IsActive: true),
        ],
    };
}
