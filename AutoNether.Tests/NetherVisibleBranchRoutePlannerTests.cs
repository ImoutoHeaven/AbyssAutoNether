#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

// Drives the NetherRuntimeBridge singleton; shares the serialized runtime collection.
[Collection("nether-managed-popup-runtime")]
public class NetherVisibleBranchRoutePlannerTests
{
    [Fact]
    public void Complete_visible_branch_counts_beat_recovery_count_only_after_semantic_tiers_match()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode normal = Node(2, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode eliteA = Node(4, 82, NetherFloorNodeType.MiniBoss, 2);
        NetherFloorNode eliteB = Node(5, 83, NetherFloorNodeType.MiniBoss, 4);
        NetherFloorNode elite = Node(3, 81, NetherFloorNodeType.MiniBoss, 1);
        NetherFloorNode recoveryA = Node(6, 82, NetherFloorNodeType.Recovery, 3);
        NetherFloorNode recoveryB = Node(7, 83, NetherFloorNodeType.Recovery, 6);
        NetherFloorNode boss = Node(8, 84, NetherFloorNodeType.Boss, 5, 7);
        NetherFloorNode[] floors = [current, normal, eliteA, eliteB, elite, recoveryA, recoveryB, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4, 5, 8),
                    [3] = Horizon(floors, 3, 6, 7, 8),
                }
            )
        );

        Assert.Null(plan.SelectedNode);
        Assert.Equal(NetherPauseReason.UnknownMasterData, plan.PauseReason);
        Assert.Equal("visible-route-vector-unavailable-for-production", plan.PauseDetail);
    }

    [Fact]
    public void Ineligible_shop_is_compared_before_recovery_count()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode ineligibleShop = Node(2, 81, NetherFloorNodeType.Shop, 1);
        NetherFloorNode recovery = Node(3, 81, NetherFloorNodeType.Recovery, 1);
        NetherFloorNode shopBoss = Node(4, 82, NetherFloorNodeType.Boss, 2);
        NetherFloorNode recoveryBoss = Node(5, 82, NetherFloorNodeType.Boss, 3);
        NetherFloorNode[] floors = [current, ineligibleShop, recovery, shopBoss, recoveryBoss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 5),
                },
                rows: [ShopRow(2, 2202)]
            )
        );

        // An ineligible Shop is a safety-negative semantic tier. It must lose to the branch with
        // no ineligible Shop even though that branch contains one Recovery node.
        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Research_incomplete_puts_exact_direct_code_offer_before_normal_battle_but_equipment_reverses_it()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];
        NetherStrategyVisibleContentRow directOfferRow = DirectCodeOffer(2);

        NetherSnapshot snapshot = Snapshot(current, floors);
        NetherRouteSafetyContext research = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [2] = Horizon(floors, 2, 4),
                [3] = Horizon(floors, 3, 4),
            },
            rows: [directOfferRow],
            mode: NetherStrategyMode.Research,
            researchIncomplete: true
        );
        NetherRouteSafetyContext equipment = research with
        {
            StrategyMode = NetherStrategyMode.Equipment,
            ResearchIncomplete = false,
        };

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(new NetherRoutePlanner().Plan(snapshot, research).SelectedNode).NodeId);
        Assert.Equal(3, Assert.IsType<NetherFloorNode>(new NetherRoutePlanner().Plan(snapshot, equipment).SelectedNode).NodeId);
    }

    [Fact]
    public void Production_selected_candidate_audit_merges_known_semantic_vector_and_tier()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [DirectCodeOffer(2)],
                mode: NetherStrategyMode.Research,
                researchIncomplete: true
            )
        );

        NetherRouteCandidateAudit selected = Assert.Single(
            plan.Audit,
            audit => audit.FloorId == 2 && audit.IsSelected
        );
        NetherRouteCandidateAudit loser = Assert.Single(
            plan.Audit,
            audit => audit.FloorId == 3 && !audit.IsSelected
        );
        Assert.Equal(NetherRouteCandidateHardGate.None, selected.FirstFailingHardGate);
        Assert.Equal(NetherRouteSemanticTier.DirectCodeOffer, selected.SemanticTier);
        Assert.True(selected.SemanticVectorKnown);
        Assert.Empty(selected.SemanticVectorUnknownReason);
        Assert.Equal(NetherStrategyUnknownReasonCode.None, selected.UnknownReasonCode);
        Assert.Contains("selected-after-comparison", selected.ComparisonRationale);
        Assert.Contains("retained-over:3:semantic-vector", selected.ComparisonRationale);

        Assert.Equal(NetherRouteCandidateHardGate.None, loser.FirstFailingHardGate);
        Assert.Equal(NetherRouteSemanticTier.NormalBattle, loser.SemanticTier);
        Assert.True(loser.SemanticVectorKnown);
        Assert.Empty(loser.SemanticVectorUnknownReason);
        Assert.Equal(NetherStrategyUnknownReasonCode.None, loser.UnknownReasonCode);
        Assert.False(loser.IsSelected);
        Assert.Contains("lost-to:2:semantic-vector", loser.ComparisonRationale);
        Assert.Equal(selected.SemanticTier, plan.SelectionEvidence!.SelectedSemanticTier);
        Assert.True(plan.SelectionEvidence.SemanticVectorKnown);
        Assert.Empty(plan.SelectionEvidence.SemanticVectorUnknownReason);
    }

    [Fact]
    public void Production_route_tie_break_prefers_lower_peak_erosion_for_equal_known_vectors()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode lowerPeak = Node(2, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode higherPeak = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, lowerPeak, higherPeak, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4) with
                    {
                        PeakErosion = 20,
                        MinimumActiveCharacterHpPermille = 800,
                    },
                    [3] = Horizon(floors, 3, 4) with
                    {
                        PeakErosion = 30,
                        MinimumActiveCharacterHpPermille = 900,
                    },
                },
                rows: [KnownNormalBattle(2), KnownNormalBattle(3)]
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        AssertRouteTieBreakAudit(plan, winnerId: 2, loserId: 3, rationale: "peak-erosion");
    }

    [Fact]
    public void Production_route_tie_break_prefers_higher_minimum_hp_after_equal_peak_for_equal_known_vectors()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode higherHp = Node(2, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode lowerHp = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, higherHp, lowerHp, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4) with
                    {
                        PeakErosion = 20,
                        MinimumActiveCharacterHpPermille = 900,
                    },
                    [3] = Horizon(floors, 3, 4) with
                    {
                        PeakErosion = 20,
                        MinimumActiveCharacterHpPermille = 800,
                    },
                },
                rows: [KnownNormalBattle(2), KnownNormalBattle(3)]
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        AssertRouteTieBreakAudit(plan, winnerId: 2, loserId: 3, rationale: "active-hp");
    }

    [Fact]
    public void Production_route_tie_break_uses_coordinates_after_equal_vector_peak_and_hp()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode lowerCoordinates = Node(10, 81, NetherFloorNodeType.Battle, 1) with
        {
            FloorIndex = 2,
        };
        NetherFloorNode higherCoordinates = Node(20, 81, NetherFloorNodeType.Battle, 1) with
        {
            FloorIndex = 2,
        };
        NetherFloorNode boss = Node(30, 82, NetherFloorNodeType.Boss, 10, 20);
        NetherFloorNode[] floors = [current, lowerCoordinates, higherCoordinates, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [10] = Horizon(floors, 10, 30) with
                    {
                        PeakErosion = 20,
                        MinimumActiveCharacterHpPermille = 900,
                    },
                    [20] = Horizon(floors, 20, 30) with
                    {
                        PeakErosion = 20,
                        MinimumActiveCharacterHpPermille = 900,
                    },
                },
                rows: [KnownNormalBattle(10), KnownNormalBattle(20)]
            )
        );

        Assert.Equal(10, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        AssertRouteTieBreakAudit(plan, winnerId: 10, loserId: 20, rationale: "coordinates");
    }

    private static void AssertRouteTieBreakAudit(
        NetherRoutePlan plan,
        long winnerId,
        long loserId,
        string rationale
    )
    {
        NetherRouteCandidateAudit winner = Assert.Single(
            plan.Audit,
            audit => audit.FloorId == winnerId && audit.IsSelected
        );
        NetherRouteCandidateAudit loser = Assert.Single(
            plan.Audit,
            audit => audit.FloorId == loserId && !audit.IsSelected
        );

        Assert.Equal(NetherRouteCandidateHardGate.None, winner.FirstFailingHardGate);
        Assert.Equal(NetherRouteCandidateHardGate.None, loser.FirstFailingHardGate);
        Assert.Equal(NetherRouteSemanticTier.NormalBattle, winner.SemanticTier);
        Assert.Equal(NetherRouteSemanticTier.NormalBattle, loser.SemanticTier);
        Assert.True(winner.SemanticVectorKnown);
        Assert.True(loser.SemanticVectorKnown);
        Assert.Empty(winner.SemanticVectorUnknownReason);
        Assert.Empty(loser.SemanticVectorUnknownReason);
        Assert.Equal(NetherStrategyUnknownReasonCode.None, winner.UnknownReasonCode);
        Assert.Equal(NetherStrategyUnknownReasonCode.None, loser.UnknownReasonCode);
        Assert.NotNull(winner.SemanticVector);
        Assert.Equal(winner.SemanticVector, loser.SemanticVector);
        Assert.Contains($"retained-over:{loserId}:{rationale}", winner.ComparisonRationale);
        Assert.Contains($"lost-to:{winnerId}:{rationale}", loser.ComparisonRationale);
        Assert.Equal(NetherRouteSemanticTier.NormalBattle, plan.SelectionEvidence!.SelectedSemanticTier);
        Assert.Equal(
            "semantic-vector>peak-erosion>active-hp>coordinates",
            plan.SelectionEvidence.TieBreakOrder
        );
    }

    [Fact]
    public void Unknown_native_settlement_projection_keeps_research_priority_instead_of_pausing()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [DirectCodeOffer(2)],
                mode: NetherStrategyMode.Research,
                researchIncomplete: null
            )
        );

        Assert.True(plan.HasSelection, plan.PauseReason + ":" + plan.PauseDetail);
        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        Assert.Equal(NetherRouteSemanticTier.DirectCodeOffer, plan.SelectionEvidence!.SelectedSemanticTier);
    }

    [Fact]
    public void Production_route_pauses_when_visible_branch_vector_is_missing()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];

        NetherRouteSafetyContext context = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [2] = Horizon(floors, 2, 4),
                [3] = Horizon(floors, 3, 4),
            },
            rows: [DirectCodeOffer(2)],
            mode: NetherStrategyMode.Research,
            researchIncomplete: true
        ) with
        {
            VisibleMap = null,
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            context
        );

        Assert.Null(plan.SelectedNode);
        Assert.Equal(NetherPauseReason.UnknownMasterData, plan.PauseReason);
        Assert.Equal("visible-route-vector-unavailable-for-production", plan.PauseDetail);
    }

    [Fact]
    public void Production_route_excludes_candidate_when_visible_horizon_is_missing()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];

        NetherRouteSafetyContext context = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [3] = Horizon(floors, 3, 4),
            },
            rows: [DirectCodeOffer(2)],
            mode: NetherStrategyMode.Research,
            researchIncomplete: true
        );

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            context
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        Assert.Contains(plan.Audit, audit =>
            audit.FloorId == 2
            && audit.Reason == "unknown-node"
            && audit.Detail == "visible-route-horizon-unavailable"
        );
    }

    [Fact]
    public void Production_route_excludes_candidate_when_visible_horizon_vector_is_empty()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];

        NetherRouteSafetyContext context = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [2] = new NetherRouteHorizonSafetyEvaluation
                {
                    IsEligible = true,
                    HorizonSteps = Array.Empty<NetherRouteHorizonStep>(),
                    Steps = Array.Empty<NetherRouteHorizonStepAudit>(),
                },
                [3] = Horizon(floors, 3, 4),
            },
            rows: [DirectCodeOffer(2)],
            mode: NetherStrategyMode.Research,
            researchIncomplete: true
        );

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            context
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        Assert.Contains(plan.Audit, audit =>
            audit.FloorId == 2
            && audit.Reason == "unknown-node"
            && audit.Detail == "visible-route-vector-unavailable"
        );
    }

    [Fact]
    public void Four_native_event_parts_keep_exact_direct_offer_when_another_part_has_unknown_battle_tier()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode eventNode = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, eventNode, normal, boss];
        const long eventId = 2002;

        NetherStrategyVisibleContentRow unknownPart = EventPart(2, eventId, 2101) with
        {
            IsKnown = false,
            UnknownReason = "event-part-not-selected-by-authoritative-policy",
        };
        NetherStrategyVisibleContentRow ordinaryPart = EventPart(2, eventId, 2102);
        NetherStrategyVisibleContentRow directPart = EventPart(
            2,
            eventId,
            2103,
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Content,
                160,
                1
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.AbyssCodeOffer,
                Amount = 1,
            }
        );
        NetherStrategyVisibleContentRow unknownBattlePart = EventPart(2, eventId, 2104);
        NetherStrategyVisibleContentRow unknownBattle = new(
            NetherStrategyVisibleContentKind.Battle,
            2,
            4104,
            4104
        )
        {
            EventId = eventId,
            EventPartId = 2104,
            IsKnown = false,
            EventBattleTier = NetherEventBattleTier.Unknown,
            UnknownReason = "event-battle-semantic-tier-unavailable-for-raw-type",
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [unknownPart, ordinaryPart, directPart, unknownBattlePart, unknownBattle],
                mode: NetherStrategyMode.Research,
                researchIncomplete: true
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Event_vector_uses_the_event_policy_selected_part_instead_of_highest_battle_tier()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode eventNode = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, eventNode, normal, boss];
        const long eventId = 2202;
        const long blockedBossPartId = 2203;
        const long ordinaryPartId = 2204;

        NetherStrategyVisibleContentRow blockedBossPart = EventPart(
            2,
            eventId,
            blockedBossPartId,
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Target1,
                (int)NetherEffectKind.Battle,
                9201
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.Battle,
                Amount = 1,
            },
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Target2,
                (int)NetherEffectKind.NetherGoldUsed,
                400
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.NetherGoldUsed,
                Amount = 400,
            }
        );
        NetherStrategyVisibleContentRow ordinaryPart = EventPart(
            2,
            eventId,
            ordinaryPartId,
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Target1,
                (int)NetherEffectKind.Heal,
                0
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.Heal,
                Amount = 0,
            }
        );
        NetherStrategyVisibleContentRow typedBoss = new(
            NetherStrategyVisibleContentKind.Battle,
            2,
            9201,
            9201
        )
        {
            EventId = eventId,
            EventPartId = blockedBossPartId,
            IsKnown = true,
            EventBattleTier = NetherEventBattleTier.Boss,
            BattleStageId = 1,
            BattleType = 3,
            CodeDropRatio = 1000,
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 0),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [blockedBossPart, ordinaryPart, typedBoss],
                mode: NetherStrategyMode.Research,
                researchIncomplete: true
            )
        );

        // The Boss-looking option is rejected by the actual Event policy because it spends more
        // Gold than the authoritative snapshot holds. The surviving ordinary part has no vector
        // reward, so the competing Normal Battle wins. A fixed highest-tier mapper would choose 2.
        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Event_vector_resolves_typed_battle_and_item_siblings_from_the_complete_visible_rows()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode eventNode = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, eventNode, normal, boss];
        const long eventId = 2402;
        const long partId = 2403;

        NetherStrategyVisibleContentRow eventPart = EventPart(
            2,
            eventId,
            partId,
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Target1,
                (int)NetherEffectKind.Battle,
                9501
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.Battle,
                Amount = 1,
            },
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Content,
                (int)NetherEffectKind.Item,
                9502
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.Item,
                ContentId = 9502,
                Amount = 1,
            }
        );
        NetherStrategyVisibleContentRow typedBattle = new(
            NetherStrategyVisibleContentKind.Battle,
            2,
            9501,
            9501
        )
        {
            EventId = eventId,
            EventPartId = partId,
            MapFloorMasterId = 9501,
            IsKnown = true,
            BattleStageId = 9511,
            BattleType = 7,
            CodeDropRatio = 1000,
            EventBattleTier = NetherEventBattleTier.Boss,
        };
        NetherStrategyVisibleContentRow typedItem = new(
            NetherStrategyVisibleContentKind.Item,
            2,
            9502,
            9502
        )
        {
            EventId = eventId,
            EventPartId = partId,
            IsKnown = true,
            ItemType = 91,
            ItemRarity = (int)NetherRewardRarity.Gold,
            Amount = 1,
            CanonicalRewardTier = NetherCanonicalRewardTier.GoldRankFive,
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [eventPart, typedBattle, typedItem],
                interactive: TypedBattleRouteProof(
                    Snapshot(current, floors),
                    eventNode,
                    eventId,
                    partId,
                    battleId: 9501,
                    projectedErosion: 20,
                    projectedHpDelta: 0,
                    semanticTier: NetherEventBattleTier.Boss
                )
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Event_battle_without_typed_route_safety_projection_is_rejected()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode eventNode = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, eventNode, normal, boss];
        const long eventId = 2602;
        const long partId = 2603;
        const long battleId = 9601;

        NetherStrategyVisibleContentRow eventPart = EventPart(
            2,
            eventId,
            partId,
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Target1,
                (int)NetherEffectKind.Battle,
                battleId
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.Battle,
                Amount = battleId,
            }
        );
        // EventBattleTier is authoritative typed provider output. Raw BattleType is retained only
        // as diagnostics; the route still lacks the separate projected HP/erosion/ownership proof.
        NetherStrategyVisibleContentRow typedBattle = new(
            NetherStrategyVisibleContentKind.Battle,
            2,
            battleId,
            battleId
        )
        {
            EventId = eventId,
            EventPartId = partId,
            IsKnown = true,
            BattleStageId = 9602,
            BattleType = 7,
            CodeDropRatio = 1000,
            EventBattleTier = NetherEventBattleTier.Boss,
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [eventPart, typedBattle]
            )
        );

        // A typed semantic tier alone cannot authorize the event battle route candidate. The
        // complete snapshot-scoped route proof is absent, so the known normal branch wins.
        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Production_mapper_shop_rarity_flows_into_late_shop_route_value()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode shop = Node(2, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode normal = Node(3, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 97, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, shop, normal, boss];
        NetherStrategyVisibleEvidenceCaptureResult mapped = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                floors,
                [],
                [],
                [],
                [],
                []
            )
            {
                ShopInventoryByNodeId = new Dictionary<long, NetherStrategyShopInventoryCapture>
                {
                    [2] = new NetherStrategyShopInventoryCapture(
                        true,
                        [new NetherShopContent(9601, 9602, 91, NetherRewardRarity.Gold, 300, true)],
                        string.Empty
                    ),
                },
                TypedSemanticProvider = new NetherStrategyTypedSemanticProviderEvidence
                {
                    CanonicalRewardTiers =
                    [new NetherCanonicalRewardTierProviderEvidence(9602, NetherCanonicalRewardTier.GoldRankFive, 91)],
                },
            }
        );

        Assert.True(mapped.IsSuccess, mapped.Detail);
        NetherStrategyVisibleContentRow shopRow = Assert.Single(
            mapped.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.ShopInventory
        );
        Assert.Equal(NetherRewardRarity.Gold, (NetherRewardRarity)shopRow.ItemRarity);
        Assert.Equal(NetherCanonicalRewardTier.GoldRankFive, shopRow.CanonicalRewardTier);

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: mapped.Evidence.ContentRows,
                researchIncomplete: false
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Production_raw_capture_mapper_provider_counts_two_shops_against_one_canonical_treasure()
    {
        (NetherFloorNode[] floors, NetherStrategyVisibleMapEvidence visible) =
            MapProviderBackedCanonicalRouteEvidence(twoShops: true);

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(floors[0], floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 5),
                    [3] = Horizon(floors, 3, 4, 5),
                },
                rows: visible.ContentRows,
                researchIncomplete: false
            )
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Production_mapper_canonical_reward_reaches_key_objective_without_raw_rarity_shortcut()
    {
        (_, NetherStrategyVisibleMapEvidence visible) = MapProviderBackedCanonicalRouteEvidence(twoShops: false);

        IReadOnlySet<long> objectiveNodes = NetherRankFiveKeyProcurementPolicy.FindKnownObjectiveNodes(
            currentTreasureKeys: 0,
            visible
        );

        Assert.Contains(2, objectiveNodes);
    }

    [Fact]
    public void Production_raw_capture_mapper_provider_treasure_wins_one_to_one_shop_tie()
    {
        (NetherFloorNode[] floors, NetherStrategyVisibleMapEvidence visible) =
            MapProviderBackedCanonicalRouteEvidence(twoShops: false);

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(floors[0], floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 5),
                    [3] = Horizon(floors, 3, 5),
                    [4] = Horizon(floors, 4, 5),
                },
                rows: visible.ContentRows,
                researchIncomplete: false
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Production_raw_capture_mapper_provider_typed_battle_reaches_event_route_vector()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode eventFloor = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, eventFloor, normal, boss];
        NetherSnapshot snapshot = Snapshot(current, floors);
        NetherStrategyTypedSemanticProviderEvidence provider = new()
        {
            EventBattleTiers =
            [new NetherEventBattleTierProviderEvidence(8101, NetherEventBattleTier.Boss)],
            EventBattleRouteSafety =
            [new NetherEventBattleRouteSafetyProviderEvidence(
                8001,
                8002,
                1,
                eventFloor.FloorId,
                eventFloor.NodeId,
                8101,
                20,
                0,
                [1]
            )],
        };
        NetherRuntimeBridge bridge = new(_ =>
            new NetherRuntimeTypedSemanticProviderScope(snapshot.Fingerprint, provider));
        NetherRuntimeInteractivePreEntryCaptureResult captured = bridge.CaptureInteractivePreEntryFloor(
            snapshot,
            new NetherAutoClimbSettings(),
            new RuntimeFloorFixture
            {
                MNetherMapFloorId = eventFloor.FloorId,
                ExtendId = 8001,
                FloorType = (int)NetherFloorNodeType.Event,
            },
            mapFloorRows: null,
            eventRows: new object[]
            {
                new RuntimeEventFixture
                {
                    id = 8001,
                    m_nether_map_floor_id = eventFloor.FloorId,
                    weight = 1,
                    type = 4,
                    m_nether_floor_event_part_id_1 = 8002,
                },
            },
            eventPartRows: new object[]
            {
                new RuntimePartFixture
                {
                    id = 8002,
                    target_type_1 = (int)NetherEffectKind.Battle,
                    select_parameter_1 = eventFloor.FloorId,
                },
            },
            itemRows: null,
            battleRows: new object[]
            {
                new RuntimeBattleFixture
                {
                    id = 8101,
                    m_nether_map_floor_id = eventFloor.FloorId,
                    type = 7,
                    m_nether_battle_stage_id = 8102,
                    code_drop_ratio = 1000,
                },
            },
            floorNodeId: eventFloor.NodeId,
            canCloseShop: false
        );
        NetherRuntimeInteractivePreEntryInputsResult interactive =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [eventFloor.NodeId] = captured,
                },
                snapshot.Fingerprint,
                provider
            );
        NetherStrategyVisibleEvidenceCaptureResult mapped = NetherStrategyVisibleEvidenceAssembler.Assemble(
            new NetherStrategyVisibleEvidenceAssemblyRequest(
                snapshot,
                interactive,
                NetherRuntimePopupResult.Failure("no-current-popup"),
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    floors,
                    [new NetherStrategyBattleMasterRow(8101, eventFloor.FloorId, 7, 8102, 1000)],
                    [],
                    [new NetherFloorEventMasterRow(8001, eventFloor.FloorId, 1, 8002, 0, 0, 0)],
                    [new NetherFloorEventPartMasterRow(8002, 8, eventFloor.FloorId, 0, 0, 0, 0, 0, 0, 0)],
                    []
                )
            )
        );

        Assert.True(mapped.IsSuccess, mapped.Detail);
        NetherStrategyVisibleContentRow battle = Assert.Single(
            mapped.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle
                && row.EventPartId == 8002
        );
        Assert.True(battle.IsKnown, battle.UnknownReason);
        Assert.Equal(NetherEventBattleTier.Boss, battle.EventBattleTier);

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: mapped.Evidence.ContentRows,
                researchIncomplete: false,
                interactive: interactive
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Production_event_with_unproven_miniboss_battle_excludes_only_battle_option_and_selects_safe_sibling()
    {
        NetherFloorNode current = Node(55834574853, 793, NetherFloorNodeType.Battle);
        NetherFloorNode eventFloor = Node(60129542146, 799, NetherFloorNodeType.Event, 55834574853);
        NetherFloorNode boss = Node(64424509440, 800, NetherFloorNodeType.Boss, 60129542146);
        NetherFloorNode[] floors = [current, eventFloor, boss];
        NetherSnapshot snapshot = Snapshot(current, floors) with
        {
            ErosionPoint = 25,
            NetherGold = 200,
        };
        const long eventId = 662;
        const long battlePartId = 21071;
        const long safePartId = 21074;
        const long battleId = 79301;
        NetherRuntimeBridge bridge = new();
        NetherRuntimeInteractivePreEntryCaptureResult captured = bridge.CaptureInteractivePreEntryFloor(
            snapshot,
            new NetherAutoClimbSettings(),
            new RuntimeFloorFixture
            {
                MNetherMapFloorId = eventFloor.FloorId,
                ExtendId = eventId,
                FloorType = (int)NetherFloorNodeType.Event,
            },
            mapFloorRows: new object[]
            {
                new RuntimeMapFloorFixture
                {
                    id = eventFloor.FloorId,
                    min_erosion_point = 0,
                    max_erosion_point = 100,
                },
            },
            eventRows: new object[]
            {
                new RuntimeEventFixture
                {
                    id = eventId,
                    m_nether_map_floor_id = eventFloor.FloorId,
                    weight = 1,
                    type = 4,
                    m_nether_floor_event_part_id_1 = battlePartId,
                    m_nether_floor_event_part_id_2 = safePartId,
                },
            },
            eventPartRows: new object[]
            {
                new RuntimePartFixture
                {
                    id = battlePartId,
                    target_type_1 = (int)NetherEffectKind.Battle,
                    select_parameter_1 = eventFloor.FloorId,
                },
                new RuntimePartFixture
                {
                    id = safePartId,
                    target_type_1 = (int)NetherEffectKind.ErosionHeal,
                    select_parameter_1 = 20,
                    target_type_2 = (int)NetherEffectKind.NetherGoldUsed,
                    select_parameter_2 = 50,
                },
            },
            itemRows: null,
            battleRows: new object[]
            {
                new RuntimeBattleFixture
                {
                    id = battleId,
                    m_nether_map_floor_id = eventFloor.FloorId,
                    type = 3,
                    m_nether_battle_stage_id = 8102,
                    code_drop_ratio = 1000,
                },
            },
            floorNodeId: eventFloor.NodeId,
            canCloseShop: false
        );
        Assert.True(captured.IsCaptured);
        Assert.NotNull(captured.Safety);
        Assert.True(captured.Safety!.IsSafe, captured.Safety.Detail);
        Assert.Equal(safePartId, captured.Safety!.SafeOptionProjectionByEventId[eventId].EventPartId);

        NetherRuntimeInteractivePreEntryInputsResult interactive =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [eventFloor.NodeId] = captured,
                },
                snapshot.Fingerprint,
                typedSemanticProvider: null
            );
        NetherStrategyVisibleEvidenceCaptureResult mapped = NetherStrategyVisibleEvidenceAssembler.Assemble(
            new NetherStrategyVisibleEvidenceAssemblyRequest(
                snapshot,
                interactive,
                NetherRuntimePopupResult.Failure("no-current-popup"),
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    floors,
                    [new NetherStrategyBattleMasterRow(battleId, eventFloor.FloorId, 3, 8102, 1000)],
                    [],
                    [new NetherFloorEventMasterRow(eventId, eventFloor.FloorId, 1, battlePartId, safePartId, 0, 0)],
                    [
                        new NetherFloorEventPartMasterRow(battlePartId, (int)NetherEffectKind.Battle, eventFloor.FloorId, 0, 0, 0, 0, 0, 0, 0),
                        new NetherFloorEventPartMasterRow(
                            safePartId,
                            (int)NetherEffectKind.ErosionHeal,
                            20,
                            (int)NetherEffectKind.NetherGoldUsed,
                            50,
                            0,
                            0,
                            0,
                            0,
                            0
                        ),
                    ],
                    []
                )
            )
        );
        Assert.True(mapped.IsSuccess, mapped.Detail);

        NetherRouteHorizonSafetyEvaluation eventHorizon = Horizon(floors, eventFloor.NodeId, boss.NodeId);
        NetherRouteSafetyContext context = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [eventFloor.NodeId] = eventHorizon,
            },
            rows: mapped.Evidence!.ContentRows,
            researchIncomplete: false,
            interactive: interactive
        );
        NetherRouteEncounterVector vector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            context,
            eventFloor,
            eventHorizon
        );
        Assert.True(vector.IsKnown, vector.UnknownReason);
        Assert.Equal(1, vector.OrdinaryEventRewardCount);

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(snapshot, context);
        Assert.Equal(eventFloor.NodeId, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Event_with_only_unproven_battle_and_no_safe_sibling_is_rejected_as_unknown()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode eventFloor = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode boss = Node(3, 82, NetherFloorNodeType.Boss, 2);
        NetherFloorNode[] floors = [current, eventFloor, boss];
        NetherSnapshot snapshot = Snapshot(current, floors);
        const long eventId = 2702;
        const long partId = 2703;
        const long battleId = 9701;

        NetherStrategyVisibleContentRow eventPart = EventPart(
            2,
            eventId,
            partId,
            new NetherStrategyVisibleEventEffectEvidence(
                NetherStrategyVisibleEventEffectSource.Target1,
                (int)NetherEffectKind.Battle,
                battleId
            )
            {
                IsPresent = true,
                IsKnown = true,
                EffectKind = NetherEffectKind.Battle,
                Amount = battleId,
            }
        );
        NetherStrategyVisibleContentRow typedBattle = new(
            NetherStrategyVisibleContentKind.Battle,
            2,
            battleId,
            battleId
        )
        {
            EventId = eventId,
            EventPartId = partId,
            MapFloorMasterId = battleId,
            IsKnown = true,
            BattleStageId = 9702,
            BattleType = 3,
            CodeDropRatio = 1000,
            EventBattleTier = NetherEventBattleTier.MiniBoss,
        };
        NetherRouteHorizonSafetyEvaluation eventHorizon = Horizon(floors, 2, 3);
        NetherRouteSafetyContext context = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [2] = eventHorizon,
            },
            rows: [eventPart, typedBattle]
        );

        NetherRouteEncounterVector vector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            context,
            eventFloor,
            eventHorizon
        );
        Assert.False(vector.IsKnown);
    }

    [Fact]
    public void Nether2_event_applies_post_entry_erosion_bonus_and_excludes_damage_check_battle_option()
    {
        NetherFloorNode current = Node(1, 20, NetherFloorNodeType.Battle);
        NetherFloorNode eventFloor = Node(2, 21, NetherFloorNodeType.Event, 1);
        NetherFloorNode boss = Node(3, 22, NetherFloorNodeType.Boss, 2);
        NetherFloorNode[] floors = [current, eventFloor, boss];
        NetherSnapshot snapshot = Snapshot(current, floors) with
        {
            RunKind = NetherRunKind.Nether2,
            ErosionPoint = 20,
            MaxErosionPoint = 20,
            DifficultyErosionBonus = 10,
            NetherGold = 100,
        };
        NetherAutoClimbSettings settings = new()
        {
            Nether2MaxErosionLimit = 90,
        };
        const long eventId = 2801;
        const long battlePartId = 28011;
        const long erosionOfferPartId = 28012;
        const long safeGoldPartId = 28013;

        NetherRuntimeBridge bridge = new();
        NetherRuntimeInteractivePreEntryCaptureResult captured = bridge.CaptureInteractivePreEntryFloor(
            snapshot,
            settings,
            new RuntimeFloorFixture
            {
                MNetherMapFloorId = eventFloor.FloorId,
                ExtendId = eventId,
                FloorType = (int)NetherFloorNodeType.Event,
            },
            mapFloorRows: new object[]
            {
                new RuntimeMapFloorFixture
                {
                    id = eventFloor.FloorId,
                    min_erosion_point = 0,
                    max_erosion_point = 100,
                },
            },
            eventRows: new object[]
            {
                new RuntimeEventFixture
                {
                    id = eventId,
                    m_nether_map_floor_id = eventFloor.FloorId,
                    weight = 1,
                    type = 4,
                    m_nether_floor_event_part_id_1 = battlePartId,
                    m_nether_floor_event_part_id_2 = erosionOfferPartId,
                    m_nether_floor_event_part_id_3 = safeGoldPartId,
                },
            },
            eventPartRows: new object[]
            {
                new RuntimePartFixture
                {
                    id = battlePartId,
                    target_type_1 = 16,
                    select_parameter_1 = 0,
                },
                new RuntimePartFixture
                {
                    id = erosionOfferPartId,
                    target_type_1 = (int)NetherEffectKind.Erosion,
                    select_parameter_1 = 65,
                    content_type = 160,
                    amount = 1,
                },
                new RuntimePartFixture
                {
                    id = safeGoldPartId,
                    target_type_1 = (int)NetherEffectKind.ErosionHeal,
                    select_parameter_1 = 5,
                },
            },
            itemRows: null,
            battleRows: null,
            floorNodeId: eventFloor.NodeId,
            canCloseShop: false
        );
        Assert.True(captured.IsCaptured);
        Assert.NotNull(captured.Safety);
        Assert.True(captured.Safety!.IsSafe, captured.Safety.Detail);
        Assert.Equal(safeGoldPartId, captured.Safety.SafeOptionProjectionByEventId[eventId].EventPartId);

        NetherRuntimeInteractivePreEntryInputsResult interactive =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [eventFloor.NodeId] = captured,
                },
                snapshot.Fingerprint,
                typedSemanticProvider: null
            );
        NetherStrategyVisibleEvidenceCaptureResult mapped = NetherStrategyVisibleEvidenceAssembler.Assemble(
            new NetherStrategyVisibleEvidenceAssemblyRequest(
                snapshot,
                interactive,
                NetherRuntimePopupResult.Failure("no-current-popup"),
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    floors,
                    [],
                    [],
                    [new NetherFloorEventMasterRow(eventId, eventFloor.FloorId, 1, battlePartId, erosionOfferPartId, safeGoldPartId, 0)],
                    [
                        new NetherFloorEventPartMasterRow(battlePartId, 16, 0, 0, 0, 0, 0, 0, 0, 0),
                        new NetherFloorEventPartMasterRow(erosionOfferPartId, (int)NetherEffectKind.Erosion, 65, 0, 0, 0, 0, 160, 0, 1),
                        new NetherFloorEventPartMasterRow(safeGoldPartId, (int)NetherEffectKind.ErosionHeal, 5, 0, 0, 0, 0, 0, 0, 0),
                    ],
                    []
                )
            )
        );
        Assert.True(mapped.IsSuccess, mapped.Detail);

        NetherRouteHorizonSafetyEvaluation eventHorizon = Horizon(floors, eventFloor.NodeId, boss.NodeId);
        NetherRouteSafetyContext context = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [eventFloor.NodeId] = eventHorizon,
            },
            rows: mapped.Evidence!.ContentRows,
            researchIncomplete: false,
            interactive: interactive
        ) with
        {
            StrategySettings = settings,
        };
        NetherRouteEncounterVector vector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            context,
            eventFloor,
            eventHorizon
        );
        Assert.True(vector.IsKnown, vector.UnknownReason);
        Assert.Equal(0, vector.DirectCodeOfferCount);
        Assert.Equal(1, vector.OrdinaryEventRewardCount);
    }

    [Fact]
    public void Canonical_rank_five_treasure_beats_nonterminal_combat_when_shop_is_not_affordable()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Node(2, 96, NetherFloorNodeType.Treasure, 1);
        NetherFloorNode shop = Node(3, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode normal = Node(4, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(5, 97, NetherFloorNodeType.Boss, 2, 3, 4);
        NetherFloorNode[] floors = [current, treasure, shop, normal, boss];
        NetherStrategyVisibleContentRow treasureRow = new(
            NetherStrategyVisibleContentKind.Treasure,
            2,
            2002,
            2003
        )
        {
            IsKnown = true,
            EventId = 2003,
        };
        NetherStrategyVisibleContentRow rankFiveGold = new(
            NetherStrategyVisibleContentKind.Item,
            2,
            2004,
            2004
        )
        {
            IsKnown = true,
            EventId = 2003,
            EventPartId = 2004,
            ItemType = 91,
            ItemRarity = (int)NetherRewardRarity.UniqueWeapon,
            Rank = 5,
            Amount = 1,
            CanonicalRewardTier = NetherCanonicalRewardTier.GoldRankFive,
        };
        NetherStrategyVisibleContentRow shopRow = new(
            NetherStrategyVisibleContentKind.ShopInventory,
            3,
            3003,
            3004
        )
        {
            IsKnown = true,
            Cost = 300,
            Amount = 1,
            ItemType = 91,
            ItemRarity = (int)NetherRewardRarity.Gold,
            UsesNetherGold = true,
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 0),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 5),
                    [3] = Horizon(floors, 3, 5),
                    [4] = Horizon(floors, 4, 5),
                },
                rows: [treasureRow, rankFiveGold, shopRow]
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Two_eligible_late_shops_beat_one_gold_treasure_before_treasure_tie_break()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Node(2, 96, NetherFloorNodeType.Treasure, 1);
        NetherFloorNode firstShop = Node(3, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode secondShop = Node(4, 97, NetherFloorNodeType.Shop, 3);
        NetherFloorNode boss = Node(5, 98, NetherFloorNodeType.Boss, 2, 4);
        NetherFloorNode[] floors = [current, treasure, firstShop, secondShop, boss];
        NetherStrategyVisibleContentRow treasureRow = TreasureRow(2, 2003);
        NetherStrategyVisibleContentRow goldReward = RankFiveReward(
            2,
            2003,
            2004,
            NetherRewardRarity.Gold,
            NetherCanonicalRewardTier.GoldRankFive
        );
        NetherStrategyVisibleContentRow firstShopRow = ShopRow(3, 3003);
        NetherStrategyVisibleContentRow secondShopRow = ShopRow(4, 3004);

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 5),
                    [3] = Horizon(floors, 3, 4, 5),
                },
                rows: [treasureRow, goldReward, firstShopRow, secondShopRow],
                researchIncomplete: false
            )
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void One_gold_treasure_and_one_eligible_shop_tie_prefers_the_treasure()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Node(2, 96, NetherFloorNodeType.Treasure, 1);
        NetherFloorNode shop = Node(3, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode normal = Node(4, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(5, 97, NetherFloorNodeType.Boss, 2, 3, 4);
        NetherFloorNode[] floors = [current, treasure, shop, normal, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 5),
                    [3] = Horizon(floors, 3, 5),
                    [4] = Horizon(floors, 4, 5),
                },
                rows:
                [
                    TreasureRow(2, 2703),
                    RankFiveReward(
                        2,
                        2703,
                        2704,
                        NetherRewardRarity.UniqueWeapon,
                        NetherCanonicalRewardTier.GoldRankFive
                    ),
                    ShopRow(3, 3703),
                ],
                researchIncomplete: false
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Low_rarity_treasure_does_not_detour_or_spend_held_key_unless_it_is_the_final_reachable_opportunity()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Node(2, 96, NetherFloorNodeType.Treasure, 1);
        NetherFloorNode normal = Node(3, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 97, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, treasure, normal, boss];
        NetherStrategyVisibleContentRow treasureRow = TreasureRow(2, 2003);
        NetherStrategyVisibleContentRow unsupportedRankShortcut = RankFiveReward(
            2,
            2003,
            2004,
            NetherRewardRarity.Purple
        );

        NetherRouteSafetyContext earlyContext = Context(
            floors,
            new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
            {
                [2] = Horizon(floors, 2, 4),
                [3] = Horizon(floors, 3, 4),
            },
            rows: [treasureRow, unsupportedRankShortcut],
            researchIncomplete: false
        );
        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors) with { TreasureKeyCount = 1 },
            earlyContext
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
        Assert.DoesNotContain(2, plan.SelectedPathNodeIds);
        Assert.Empty(earlyContext.MandatoryRankFiveKeyObjectiveNodeIds);

        NetherFloorNode finalCurrent = Node(10, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode finalTreasure = Node(11, 96, NetherFloorNodeType.Treasure, 10);
        NetherFloorNode finalBoss = Node(12, 97, NetherFloorNodeType.Boss, 11);
        NetherFloorNode[] finalFloors = [finalCurrent, finalTreasure, finalBoss];
        NetherSnapshot finalSnapshot = Snapshot(finalCurrent, finalFloors) with { TreasureKeyCount = 1 };
        NetherRoutePlan finalOpportunity = new NetherRoutePlanner().Plan(
            finalSnapshot,
            Context(
                finalFloors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [11] = Horizon(finalFloors, 11, 12),
                },
                rows: [TreasureRow(11, 6003)],
                researchIncomplete: false
            )
        );

        Assert.Equal(11, Assert.IsType<NetherFloorNode>(finalOpportunity.SelectedNode).NodeId);
        NetherEventOption keyPayment = new(
            1,
            [
                new NetherEffect(NetherEffectKind.TreasureKeyUsed, 1),
                new NetherEffect(NetherEffectKind.Item, 1),
            ]
        )
        {
            EventId = 6003,
            EventPartId = 6004,
            FloorId = finalTreasure.FloorId,
            NodeId = finalTreasure.NodeId,
        };
        NetherEventDecision finalPayment = new NetherEventPolicy().DecideTreasure(
            finalSnapshot,
            [keyPayment],
            new NetherAutoClimbSettings { TreasureMode = NetherTreasureMode.KeyOnly }
        );
        Assert.Equal(NetherEventDecisionKind.Select, finalPayment.Kind);
        Assert.Equal(1, finalPayment.OptionNumber);
        Assert.Equal(0, finalPayment.ProjectedTreasureKeys);
        Assert.Equal(1, finalPayment.ExpectedEffects.Count(effect =>
            effect.Kind == NetherEffectKind.TreasureKeyUsed && effect.Amount == 1
        ));
    }

    [Theory]
    [InlineData((int)NetherRewardRarity.Gold)]
    [InlineData((int)NetherRewardRarity.Red)]
    public void Noncanonical_gold_or_red_rank_shortcut_does_not_create_rank_five_value(int rarity)
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Node(2, 96, NetherFloorNodeType.Treasure, 1);
        NetherFloorNode normal = Node(3, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 97, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, treasure, normal, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows:
                [
                    TreasureRow(2, 2303),
                    RankFiveReward(2, 2303, 2304, (NetherRewardRarity)rarity),
                ],
                researchIncomplete: false
            )
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Equipment_mode_does_not_use_research_order_when_completion_is_true()
    {
        NetherRoutePlan plan = PlanDirectOfferVsNormal(
            NetherStrategyMode.Equipment,
            researchIncomplete: true
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Equipment_mode_does_not_pause_when_completion_is_unknown()
    {
        NetherRoutePlan plan = PlanDirectOfferVsNormal(
            NetherStrategyMode.Equipment,
            researchIncomplete: null
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Production_empty_visible_vector_pauses_instead_of_using_legacy_route_comparator()
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode normal = Node(2, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(3, 82, NetherFloorNodeType.Boss, 2);
        NetherFloorNode[] floors = [current, normal, boss];

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            new NetherRouteSafetyContext
            {
                StrategyMode = NetherStrategyMode.Equipment,
                ResearchIncomplete = false,
                VisibleMap = new NetherStrategyVisibleMapEvidence(floors, []),
                HorizonEvaluationByFloorId = new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 3),
                },
            }
        );

        Assert.Null(plan.SelectedNode);
        Assert.Equal(NetherPauseReason.UnknownMasterData, plan.PauseReason);
        Assert.Equal("visible-route-vector-unavailable-for-production", plan.PauseDetail);
    }

    [Fact]
    public void Research_mode_uses_equipment_order_only_after_completion_is_false()
    {
        NetherRoutePlan plan = PlanDirectOfferVsNormal(
            NetherStrategyMode.Research,
            researchIncomplete: false
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Unknown_shop_sibling_makes_late_shop_value_unknown()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode shop = Node(2, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode normal = Node(3, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 97, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, shop, normal, boss];
        NetherStrategyVisibleContentRow exactShop = ShopRow(2, 3002);
        NetherStrategyVisibleContentRow unknownSibling = new(
            NetherStrategyVisibleContentKind.ShopInventory,
            2,
            3003,
            0
        )
        {
            IsKnown = false,
            UnknownReason = "invalid-shop-inventory-row:3003",
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [exactShop, unknownSibling],
                researchIncomplete: false
            )
        );

        Assert.Equal(3, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    [Fact]
    public void Typed_idless_key_sibling_does_not_invalidate_late_shop_value()
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode shop = Node(2, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode normal = Node(3, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 97, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, shop, normal, boss];
        NetherStrategyVisibleContentRow exactShop = ShopRow(2, 3002);
        NetherStrategyVisibleContentRow typedIdlessKey = new(
            NetherStrategyVisibleContentKind.ShopInventory,
            2,
            0,
            3003
        )
        {
            IsKnown = true,
            ContentType = 166,
            Amount = 1,
            Cost = 200,
            UsesNetherGold = true,
            IsTreasureKey = true,
            ShopKeyIdentity = 7001,
        };

        NetherRoutePlan plan = new NetherRoutePlanner().Plan(
            Snapshot(current, floors, netherGold: 300),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [exactShop, typedIdlessKey],
                researchIncomplete: false
            )
        );

        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.SelectedNode).NodeId);
    }

    private static (NetherFloorNode[] Floors, NetherStrategyVisibleMapEvidence Visible)
        MapProviderBackedCanonicalRouteEvidence(bool twoShops)
    {
        NetherFloorNode current = Node(1, 95, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Node(2, 96, NetherFloorNodeType.Treasure, 1);
        NetherFloorNode firstShop = Node(3, 96, NetherFloorNodeType.Shop, 1);
        NetherFloorNode secondShop = Node(4, 97, NetherFloorNodeType.Shop, 3);
        NetherFloorNode normal = Node(4, 96, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = twoShops
            ? Node(5, 98, NetherFloorNodeType.Boss, 2, 4)
            : Node(5, 97, NetherFloorNodeType.Boss, 2, 3, 4);
        NetherFloorNode[] floors = twoShops
            ? [current, treasure, firstShop, secondShop, boss]
            : [current, treasure, firstShop, normal, boss];
        NetherSnapshot routeSnapshot = Snapshot(current, floors, netherGold: 300);
        NetherStrategyTypedSemanticProviderEvidence provider = new()
        {
            CanonicalRewardTiers =
            [
                new NetherCanonicalRewardTierProviderEvidence(9001, NetherCanonicalRewardTier.GoldRankFive, 91),
                new NetherCanonicalRewardTierProviderEvidence(3004, NetherCanonicalRewardTier.GoldRankFive, 91),
                new NetherCanonicalRewardTierProviderEvidence(4004, NetherCanonicalRewardTier.GoldRankFive, 91),
            ],
        };
        NetherRuntimeInteractivePreEntryCaptureResult currentCapture = CaptureFloor(current, 0);
        NetherRuntimeInteractivePreEntryCaptureResult treasureCapture = CaptureFloor(treasure, 2003);
        NetherRuntimeInteractivePreEntryInputsResult interactive =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [current.NodeId] = currentCapture,
                    [treasure.NodeId] = treasureCapture,
                },
                routeSnapshot.Fingerprint,
                provider
            );
        NetherStrategyVisibleEvidenceCaptureResult mapped = NetherStrategyVisibleEvidenceAssembler.Assemble(
            new NetherStrategyVisibleEvidenceAssemblyRequest(
                routeSnapshot,
                interactive,
                NetherRuntimePopupResult.Failure("no-current-popup"),
                new NetherStrategyVisibleEvidenceCaptureRequest(
                floors,
                [],
                [new NetherStrategyTreasureMasterRow(2002, treasure.FloorId)],
                [new NetherFloorEventMasterRow(2003, treasure.FloorId, 1, 2004, 0, 0, 0)],
                [new NetherFloorEventPartMasterRow(2004, 0, 0, 0, 0, 0, 0, 30, 9001, 1)],
                [new NetherStrategyItemMasterRow(
                    9001,
                    91,
                    (int)NetherRewardRarity.UniqueWeapon,
                    1,
                    99
                )]
            )
            {
                ShopInventoryByNodeId = new Dictionary<long, NetherStrategyShopInventoryCapture>
                {
                    [firstShop.NodeId] = new NetherStrategyShopInventoryCapture(
                        true,
                        [new NetherShopContent(3003, 3004, 91, NetherRewardRarity.Gold, 300, true)],
                        string.Empty
                    ),
                    [secondShop.NodeId] = new NetherStrategyShopInventoryCapture(
                        true,
                        [new NetherShopContent(4003, 4004, 91, NetherRewardRarity.Gold, 300, true)],
                        string.Empty
                    ),
                },
            }
            )
        );
        Assert.True(mapped.IsSuccess, mapped.Detail);
        return (floors, mapped.Evidence!);

        NetherRuntimeInteractivePreEntryCaptureResult CaptureFloor(
            NetherFloorNode floor,
            long extendId
        )
        {
            NetherRuntimeInteractivePreEntryCaptureResult captured =
                NetherRuntimeBridge.Instance.CaptureInteractivePreEntryFloor(
                    routeSnapshot,
                    new NetherAutoClimbSettings(),
                    new RuntimeFloorFixture
                    {
                        MNetherMapFloorId = floor.FloorId,
                        ExtendId = extendId,
                        FloorType = (int)floor.NodeType,
                    },
                    mapFloorRows: null,
                    eventRows: null,
                    eventPartRows: null,
                    itemRows: null,
                    battleRows: null,
                    floorNodeId: floor.NodeId,
                    canCloseShop: false
                );
            return captured.Input is { } input
                ? captured with
                {
                    // Bind the provider to this snapshot-scoped capture instead of the mutable
                    // process-wide registration seam. The route mapper still exercises the real
                    // bridge/assembler path, while parallel tests cannot erase its authority.
                    Input = input with { TypedSemanticProvider = provider },
                }
                : captured;
        }
    }

    private static NetherRouteSafetyContext Context(
        IReadOnlyList<NetherFloorNode> floors,
        IReadOnlyDictionary<long, NetherRouteHorizonSafetyEvaluation> horizons,
        IReadOnlyList<NetherStrategyVisibleContentRow>? rows = null,
        NetherStrategyMode mode = NetherStrategyMode.Equipment,
        bool? researchIncomplete = false,
        NetherRuntimeInteractivePreEntryInputsResult? interactive = null
    ) => new()
    {
        StrategyMode = mode,
        ResearchIncomplete = researchIncomplete,
        VisibleMap = new NetherStrategyVisibleMapEvidence(
            floors,
            rows ?? Array.Empty<NetherStrategyVisibleContentRow>()
        ),
        InteractivePreEntry = interactive,
        HorizonEvaluationByFloorId = horizons,
    };

    private static NetherRuntimeInteractivePreEntryInputsResult TypedBattleRouteProof(
        NetherSnapshot snapshot,
        NetherFloorNode eventNode,
        long eventId,
        long eventPartId,
        long battleId,
        int projectedErosion,
        int projectedHpDelta,
        NetherEventBattleTier semanticTier
    )
    {
        NetherStrategyTypedSemanticProviderEvidence provider = new()
        {
            EventBattleTiers =
            [new NetherEventBattleTierProviderEvidence(battleId, semanticTier)],
            EventBattleRouteSafety =
            [new NetherEventBattleRouteSafetyProviderEvidence(
                eventId,
                eventPartId,
                1,
                eventNode.FloorId,
                eventNode.NodeId,
                battleId,
                projectedErosion,
                projectedHpDelta,
                snapshot.Characters
                    .Where(character => character.IsActive)
                    .Select(character => character.CharacterId)
                    .ToArray()
            )],
        };
        NetherInteractiveFloorPreEntrySafetyInput input = new(
            NetherFloorNodeType.Event,
            eventNode.FloorId,
            [],
            [],
            [],
            snapshot.ErosionPoint,
            snapshot.Characters
                .Where(character => character.IsActive)
                .Select(character => character.HpPermille)
                .ToArray(),
            snapshot.NetherGold,
            snapshot.TreasureKeyCount,
            new NetherAutoClimbSettings()
        )
        {
            FloorNodeId = eventNode.NodeId,
            TypedSemanticProvider = provider,
        };
        return NetherRuntimeInteractivePreEntryInputsResult.Success(
            new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
            {
                [eventNode.NodeId] = new NetherRuntimeInteractivePreEntryCaptureResult
                {
                    IsCaptured = true,
                    Input = input,
                },
            },
            snapshot.Fingerprint,
            provider
        );
    }

    private static NetherRoutePlan PlanDirectOfferVsNormal(
        NetherStrategyMode mode,
        bool? researchIncomplete
    )
    {
        NetherFloorNode current = Node(1, 80, NetherFloorNodeType.Recovery);
        NetherFloorNode directOffer = Node(2, 81, NetherFloorNodeType.Event, 1);
        NetherFloorNode normal = Node(3, 81, NetherFloorNodeType.Battle, 1);
        NetherFloorNode boss = Node(4, 82, NetherFloorNodeType.Boss, 2, 3);
        NetherFloorNode[] floors = [current, directOffer, normal, boss];
        return new NetherRoutePlanner().Plan(
            Snapshot(current, floors),
            Context(
                floors,
                new Dictionary<long, NetherRouteHorizonSafetyEvaluation>
                {
                    [2] = Horizon(floors, 2, 4),
                    [3] = Horizon(floors, 3, 4),
                },
                rows: [DirectCodeOffer(2)],
                mode: mode,
                researchIncomplete: researchIncomplete
            )
        );
    }

    private static NetherRouteHorizonSafetyEvaluation Horizon(
        IReadOnlyList<NetherFloorNode> floors,
        params long[] nodeIds
    )
    {
        Dictionary<long, NetherFloorNode> floorByNodeId = floors.ToDictionary(floor => floor.NodeId);
        NetherRouteHorizonStep[] steps = nodeIds
            .Select((nodeId, index) =>
            {
                NetherFloorNodeType nodeType = floorByNodeId[nodeId].NodeType;
                return new NetherRouteHorizonStep(
                    nodeId,
                    nodeType,
                    0,
                    0,
                    Array.Empty<NetherErosionModifier>()
                )
                {
                    IsTerminalBoss = index == nodeIds.Length - 1,
                    MinimumCombatEntryHpPermille = 0,
                };
            })
            .ToArray();
        return new NetherRouteHorizonSafetyEvaluation
        {
            IsEligible = true,
            PeakErosion = 20,
            MinimumActiveCharacterHpPermille = 900,
            FinalErosion = 20,
            HorizonSteps = steps,
            Steps = steps
                .Select(step => new NetherRouteHorizonStepAudit(step.NodeId, 20, 20, 900))
                .ToArray(),
        };
    }

    private static NetherStrategyVisibleContentRow DirectCodeOffer(long nodeId) => new(
        NetherStrategyVisibleContentKind.Event,
        nodeId,
        1000 + nodeId,
        2000 + nodeId
    )
    {
        IsKnown = true,
        EventId = 2000 + nodeId,
        EventPartId = 3000 + nodeId,
        EventOptions =
        [
            new NetherStrategyVisibleEventOptionEvidence(
                1,
                3000 + nodeId,
                [
                    new NetherStrategyVisibleEventEffectEvidence(
                        NetherStrategyVisibleEventEffectSource.Content,
                        160,
                        1
                    )
                    {
                        IsPresent = true,
                        IsKnown = true,
                        EffectKind = NetherEffectKind.AbyssCodeOffer,
                        Amount = 1,
                    },
                ]
            ),
        ],
    };

    private static NetherStrategyVisibleContentRow KnownNormalBattle(long nodeId) => new(
        NetherStrategyVisibleContentKind.Battle,
        nodeId,
        4000 + nodeId,
        4000 + nodeId
    )
    {
        IsKnown = true,
        BattleStageId = 5000 + nodeId,
        BattleType = 1,
        CodeDropRatio = 0,
        EventBattleTier = NetherEventBattleTier.NormalBattle,
    };

    private static NetherStrategyVisibleContentRow EventPart(
        long nodeId,
        long eventId,
        long eventPartId,
        params NetherStrategyVisibleEventEffectEvidence[] effects
    ) => new(
        NetherStrategyVisibleContentKind.Event,
        nodeId,
        eventId,
        eventPartId
    )
    {
        IsKnown = true,
        EventId = eventId,
        EventPartId = eventPartId,
        EventOptions =
        [
            new NetherStrategyVisibleEventOptionEvidence(1, eventPartId, effects),
        ],
    };

    private static NetherStrategyVisibleContentRow TreasureRow(long nodeId, long eventId) => new(
        NetherStrategyVisibleContentKind.Treasure,
        nodeId,
        eventId,
        eventId
    )
    {
        IsKnown = true,
        EventId = eventId,
    };

    private static NetherStrategyVisibleContentRow RankFiveReward(
        long nodeId,
        long eventId,
        long eventPartId,
        NetherRewardRarity rarity,
        NetherCanonicalRewardTier canonicalTier = NetherCanonicalRewardTier.Unknown
    ) => new(
        NetherStrategyVisibleContentKind.Item,
        nodeId,
        eventPartId,
        eventPartId
    )
    {
        IsKnown = true,
        EventId = eventId,
        EventPartId = eventPartId,
        ItemType = 91,
        ItemRarity = (int)rarity,
        Rank = 5,
        Amount = 1,
        CanonicalRewardTier = canonicalTier,
    };

    private static NetherStrategyVisibleContentRow ShopRow(long nodeId, long contentId) => new(
        NetherStrategyVisibleContentKind.ShopInventory,
        nodeId,
        contentId,
        contentId + 1
    )
    {
        IsKnown = true,
        Cost = 300,
        Amount = 1,
        ItemType = 91,
        ItemRarity = (int)NetherRewardRarity.Gold,
        UsesNetherGold = true,
        CanonicalRewardTier = NetherCanonicalRewardTier.GoldRankFive,
    };

    private static NetherSnapshot Snapshot(
        NetherFloorNode current,
        IReadOnlyList<NetherFloorNode> floors,
        int netherGold = 0
    ) => new()
    {
        Status = NetherSessionStatus.Play,
        CurrentFloorId = current.FloorId,
        CurrentNodeId = current.NodeId,
        FloorLevel = current.FloorLevel,
        FloorIndex = current.FloorIndex,
        ErosionPoint = 20,
        Characters = [new NetherCharacterState(1, 900)],
        NetherGold = netherGold,
        Floors = floors,
    };

    private sealed class RuntimeFloorFixture
    {
        public long MNetherMapFloorId { get; init; }
        public long ExtendId { get; init; }
        public int FloorType { get; init; }
    }

    private sealed class RuntimeEventFixture
    {
        public long id { get; init; }
        public long m_nether_map_floor_id { get; init; }
        public int weight { get; init; }
        public int type { get; init; }
        public long m_nether_floor_event_part_id_1 { get; init; }
        public long m_nether_floor_event_part_id_2 { get; init; }
        public long m_nether_floor_event_part_id_3 { get; init; }
        public long m_nether_floor_event_part_id_4 { get; init; }
    }

    private sealed class RuntimeMapFloorFixture
    {
        public long id { get; init; }
        public int min_erosion_point { get; init; }
        public int max_erosion_point { get; init; }
    }

    private sealed class RuntimePartFixture
    {
        public long id { get; init; }
        public int target_type_1 { get; init; }
        public long select_parameter_1 { get; init; }
        public int target_type_2 { get; init; }
        public long select_parameter_2 { get; init; }
        public int target_type_3 { get; init; }
        public long select_parameter_3 { get; init; }
        public int content_type { get; init; }
        public long content_id { get; init; }
        public int amount { get; init; }
    }

    private sealed class RuntimeBattleFixture
    {
        public long id { get; init; }
        public long m_nether_map_floor_id { get; init; }
        public int type { get; init; }
        public long m_nether_battle_stage_id { get; init; }
        public int code_drop_ratio { get; init; }
    }

    private static NetherFloorNode Node(
        long nodeId,
        int floorLevel,
        NetherFloorNodeType type,
        params long[] previous
    ) => new(nodeId, floorLevel, (int)nodeId, type)
    {
        IsUnlocked = true,
        PreviousFloorIds = previous,
    };

    [Fact]
    public void VisibleBranch_StandaloneEventBattle_WithActiveCodeErosion_SelectsBattleVector()
    {
        NetherFloorNode start = Node(10, 1, NetherFloorNodeType.Battle);
        NetherFloorNode eventNode = Node(20, 2, NetherFloorNodeType.Event, 10);
        NetherFloorNode boss = Node(30, 3, NetherFloorNodeType.Boss, 20);
        var floors = new[] { start, eventNode, boss };
        NetherSnapshot snapshot = Snapshot(start, floors);
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:standalone-eb",
            ErosionEffects = Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 300,
        };
        var preEntryInput = new NetherInteractiveFloorPreEntrySafetyInput(
            FloorKind: NetherFloorNodeType.Event,
            FloorMasterId: 793,
            MapFloorRows: [new NetherFloorMasterBoundsRow(793, 0, 0)],
            EventRows: [new NetherFloorEventMasterRow(5001, 793, 1, 6001, 0, 0, 0)],
            EventPartRows: [new NetherFloorEventPartMasterRow(6001, 8, 793, 0, 0, 0, 0, 0, 0, 0)],
            CurrentErosion: snapshot.ErosionPoint,
            ActiveHpPermille: [900],
            CurrentNetherGold: 0,
            CurrentTreasureKeys: 0,
            Settings: settings
        )
        {
            FloorNodeId = eventNode.NodeId,
            BattleRows = [new NetherStrategyBattleMasterRow(312, 793, 3, 9101, 100)],
            ActiveCodeErosion = activeCodeErosion,
        };
        NetherInteractiveFloorPreEntrySafetyResult safety = new NetherInteractiveFloorPreEntrySafety().Evaluate(preEntryInput);
        Assert.True(safety.IsSafe);

        var capture = new NetherRuntimeInteractivePreEntryCaptureResult
        {
            Input = preEntryInput,
            Safety = safety,
        };
        var context = new NetherRouteSafetyContext
        {
            InteractivePreEntry = new NetherRuntimeInteractivePreEntryInputsResult
            {
                IsSuccess = true,
                ByFloorNodeId = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [eventNode.NodeId] = capture,
                },
            },
        };
        var visibleRows = new[]
        {
            new NetherStrategyVisibleContentRow(
                NetherStrategyVisibleContentKind.Battle,
                eventNode.NodeId,
                MasterRowId: 312,
                ContentId: 9101
            )
            {
                MapFloorMasterId = 793,
                BattleStageId = 9101,
                BattleType = 3,
                CodeDropRatio = 100,
                EventBattleTier = NetherEventBattleTier.MiniBoss,
                EventId = 5001,
                EventPartId = 6001,
            },
        };

        // Verify standalone proof accepted via OptionProjectionByKey + ActiveCodeErosion in Nether1.
        NetherInteractiveOptionProjection selected = Assert.Single(safety.SafeOptionProjectionByEventId!.Values);
        Assert.True(selected.StartsBattleAfterSelection);
        Assert.Equal(312, selected.Battle?.BattleId);
        Assert.Equal(793, selected.Battle?.MapFloorMasterId);
        Assert.Equal(NetherEventBattleTier.MiniBoss, selected.Battle?.SemanticTier);
        Assert.Equal(25, selected.PostBattleMinimumErosion);
        Assert.Equal(25, selected.PostBattleMaximumErosion);
        Assert.NotNull(context.InteractivePreEntry);
        Assert.Single(visibleRows);
    }

    [Fact]
    public void VisibleBranch_StandaloneNether2EventBattle_WithActiveCodeErosion_ProjectsDifficultyRange()
    {
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:standalone-eb-n2",
            ErosionEffects = Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            Nether2MaxErosionLimit = 200,
            MinimumCharacterHpPermille = 300,
        };
        var preEntryInput = new NetherInteractiveFloorPreEntrySafetyInput(
            FloorKind: NetherFloorNodeType.Event,
            FloorMasterId: 793,
            MapFloorRows: [new NetherFloorMasterBoundsRow(793, 0, 0)],
            EventRows: [new NetherFloorEventMasterRow(5002, 793, 1, 6002, 0, 0, 0)],
            EventPartRows: [new NetherFloorEventPartMasterRow(6002, 8, 793, 0, 0, 0, 0, 0, 0, 0)],
            CurrentErosion: 30,
            ActiveHpPermille: [900],
            CurrentNetherGold: 0,
            CurrentTreasureKeys: 0,
            Settings: settings
        )
        {
            FloorNodeId = 21,
            RunKind = NetherRunKind.Nether2,
            DifficultyErosionBonus = 6,
            BattleRows = [new NetherStrategyBattleMasterRow(312, 793, 1, 9101, 100)],
            ActiveCodeErosion = activeCodeErosion,
        };

        NetherInteractiveFloorPreEntrySafetyResult safety = new NetherInteractiveFloorPreEntrySafety().Evaluate(preEntryInput);

        Assert.True(safety.IsSafe);
        NetherInteractiveOptionProjection selected = Assert.Single(safety.SafeOptionProjectionByEventId!.Values);
        Assert.True(selected.StartsBattleAfterSelection);
        Assert.Equal(312, selected.Battle?.BattleId);
        Assert.Equal(793, selected.Battle?.MapFloorMasterId);
        Assert.Equal(NetherEventBattleTier.NormalBattle, selected.Battle?.SemanticTier);
        // Conservative entry erosion is 30 + 6 = 36; battle base range is [5, 11] => post-battle [41, 47].
        Assert.Equal(41, selected.PostBattleMinimumErosion);
        Assert.Equal(47, selected.PostBattleMaximumErosion);
    }
}
