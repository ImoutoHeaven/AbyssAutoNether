#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherBellmanDagAndEventUtilityTests
{
    private static NetherAutoClimbSettings EquipmentSettings() => new()
    {
        StrategyMode = NetherStrategyMode.Equipment,
    };

    private static NetherSnapshot BaseSnapshot(int erosion = 20, int gold = 0, int keys = 0) => new()
    {
        RunKind = NetherRunKind.Nether2,
        Status = NetherSessionStatus.Play,
        ErosionPoint = erosion,
        MaxErosionPoint = 99,
        NetherGold = gold,
        TreasureKeyCount = keys,
        CurrentFloorId = 1,
        CurrentNodeId = 1,
        FloorLevel = 1,
        FloorIndex = 1,
        MasterMaxFloorLevel = 10,
        Characters = [new NetherCharacterState(101, 1000, true)],
        Codes = Array.Empty<NetherCodeState>(),
    };

    private static NetherRouteSafetyFloorInput SafeFloorInput(
        NetherFloorNode node,
        int erosionDelta = 0,
        int currentErosion = 20,
        int? hpDelta = 0,
        int? codeOpportunity = 0
    ) => new(
        ServerNode: node,
        EvaluationInput: new NetherFloorSafetyInput(
            CurrentErosion: currentErosion,
            FloorMinimumErosion: erosionDelta,
            FloorMaximumErosion: erosionDelta,
            KnownModifierDelta: 0,
            Kind: node.NodeType == NetherFloorNodeType.Boss
                ? NetherFloorSafetyKind.NecessaryTerminal
                : NetherFloorSafetyKind.Optional,
            NodeType: node.NodeType,
            CurrentHpPermille: [1000],
            MinimumHpPermille: 1,
            SoftErosionLimit: 90,
            HardErosionLimit: 99,
            AllInputsKnown: true
        ),
        ProjectedHpDelta: hpDelta,
        SafeCodeOpportunity: codeOpportunity
    )
    {
        HasExactPreEntryHpEvidence = true,
    };

    [Fact]
    public void Bellman_dag_context_retains_multiple_eligible_horizons_and_planner_evaluates_all_suffixes()
    {
        var start = new NetherFloorNode(1, 1, 1, NetherFloorNodeType.Battle) { NodeId = 1, IsUnlocked = true };
        var frontier = new NetherFloorNode(10, 2, 1, NetherFloorNodeType.Battle)
        {
            NodeId = 10,
            IsUnlocked = true,
            PreviousFloorIds = [1],
        };
        var lowErosionMid = new NetherFloorNode(20, 3, 1, NetherFloorNodeType.Battle)
        {
            NodeId = 20,
            IsUnlocked = true,
            PreviousFloorIds = [10],
        };
        var rewardShopMid = new NetherFloorNode(21, 3, 2, NetherFloorNodeType.Shop)
        {
            NodeId = 21,
            IsUnlocked = true,
            PreviousFloorIds = [10],
        };
        var boss = new NetherFloorNode(99, 4, 1, NetherFloorNodeType.Boss)
        {
            NodeId = 99,
            IsUnlocked = true,
            PreviousFloorIds = [20, 21],
        };

        NetherFloorNode[] floors = [start, frontier, lowErosionMid, rewardShopMid, boss];
        NetherSnapshot snapshot = BaseSnapshot(erosion: 20, gold: 300, keys: 0) with
        {
            CurrentFloorId = start.FloorId,
            CurrentNodeId = start.NodeId,
            Floors = floors,
        };

        var builder = new NetherRouteSafetyContextBuilder();
        NetherRouteSafetyContext built = builder.Build(new NetherRouteSafetyContextBuilderInput(
            [
                SafeFloorInput(start, erosionDelta: 0),
                SafeFloorInput(frontier, erosionDelta: 0),
                SafeFloorInput(lowErosionMid, erosionDelta: 0),
                SafeFloorInput(rewardShopMid, erosionDelta: 20),
                SafeFloorInput(boss, erosionDelta: 0),
            ],
            new HashSet<long> { boss.NodeId },
            floors.ToDictionary(f => f.NodeId, _ => true),
            MaximumFloorLevel: 4
        )
        {
            StrategyMode = NetherStrategyMode.Equipment,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPointPeak = 99,
        });

        Assert.True(built.EligibleHorizonsByFloorId.TryGetValue(frontier.NodeId, out IReadOnlyList<NetherRouteHorizonSafetyEvaluation>? eligible));
        Assert.Equal(2, eligible!.Count);
        // Default minimum-erosion horizon goes through lowErosionMid (node 20).
        Assert.Equal(lowErosionMid.NodeId, built.HorizonEvaluation(frontier.NodeId)!.Steps[1].NodeId);

        // Attach visible map where rewardShopMid (node 21) is an eligible 300G late shop.
        var visibleMap = new NetherStrategyVisibleMapEvidence(
            floors,
            [
                new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, rewardShopMid.NodeId, 21, 1001)
                {
                    Cost = 300,
                    Amount = 1,
                    ItemType = 91,
                    Rank = 5,
                    UsesNetherGold = true,
                    CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
                    IsKnown = true,
                },
            ]
        );

        NetherRouteSafetyContext contextWithVisible = built with { VisibleMap = visibleMap };
        NetherRoutePlan plan = new NetherRoutePlanner().Plan(snapshot, contextWithVisible);

        Assert.Equal(NetherPauseReason.None, plan.PauseReason);
        Assert.NotNull(plan.SelectedNode);
        Assert.Equal(frontier.NodeId, plan.SelectedNode!.NodeId);
        // Verify Bellman DAG picked the higher-reward safe suffix via node 21 rather than min-erosion node 20.
        Assert.Contains(rewardShopMid.NodeId, plan.SelectedPathNodeIds);
        Assert.DoesNotContain(lowErosionMid.NodeId, plan.SelectedPathNodeIds);
        Assert.True(plan.OptimalHorizonByFloorId.TryGetValue(frontier.NodeId, out NetherRouteHorizonSafetyEvaluation? optimal));
        Assert.Contains(optimal!.Steps, s => s.NodeId == rewardShopMid.NodeId);
    }

    [Fact]
    public void Conservative_gold_trajectory_counts_fixed_pre_combat_gold_only_and_ignores_random_or_post_battle_gold()
    {
        var eventNode = new NetherFloorNode(10, 2, 1, NetherFloorNodeType.Event) { NodeId = 10, IsUnlocked = true };
        var battleNode = new NetherFloorNode(15, 2, 2, NetherFloorNodeType.Battle) { NodeId = 15, IsUnlocked = true };
        var shopNode = new NetherFloorNode(20, 3, 1, NetherFloorNodeType.Shop) { NodeId = 20, IsUnlocked = true };
        var bossNode = new NetherFloorNode(99, 4, 1, NetherFloorNodeType.Boss) { NodeId = 99, IsUnlocked = true };

        NetherFloorNode[] floors = [eventNode, battleNode, shopNode, bossNode];
        NetherSnapshot snapshot = BaseSnapshot(erosion: 10, gold: 0, keys: 0) with
        {
            FloorLevel = 1,
            MasterMaxFloorLevel = 10,
            Floors = floors,
        };
        NetherAutoClimbSettings settings = EquipmentSettings();

        var goldGainOption = new NetherEventOption(
            1,
            [new NetherEffect(NetherEffectKind.NetherGoldGain, 300)]
        )
        {
            EventId = 500,
            EventPartId = 5001,
            ConditionType = 0,
        };

        var shopContent = new NetherStrategyVisibleContentRow(
            NetherStrategyVisibleContentKind.ShopInventory,
            shopNode.NodeId,
            20,
            1001
        )
        {
            Cost = 300,
            Amount = 1,
            ItemType = 91,
            Rank = 5,
            UsesNetherGold = true,
            CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
            IsKnown = true,
        };

        var eventContent = new NetherStrategyVisibleContentRow(
            NetherStrategyVisibleContentKind.Event,
            eventNode.NodeId,
            10,
            500
        )
        {
            EventId = 500,
            EventPartId = 5001,
            IsKnown = true,
            EventOptions =
            [
                new NetherStrategyVisibleEventOptionEvidence(
                    OptionNumber: 1,
                    EventPartId: 5001,
                    Effects:
                    [
                        new NetherStrategyVisibleEventEffectEvidence(
                            NetherStrategyVisibleEventEffectSource.Target1,
                            RawType: 1,
                            RawParameter: 300
                        )
                        {
                            Amount = 300,
                            EffectKind = NetherEffectKind.NetherGoldGain,
                            IsPresent = true,
                            IsKnown = true,
                        },
                    ]
                ),
            ],
        };

        var eventCaptureFixed = new NetherRuntimeInteractivePreEntryCaptureResult
        {
            IsCaptured = true,
            Input = new NetherInteractiveFloorPreEntrySafetyInput(
                NetherFloorNodeType.Event,
                10,
                [new NetherFloorMasterBoundsRow(10, 0, 10000000)],
                [new NetherFloorEventMasterRow(500, 1, 1, 5001, 0, 0, 0) { Type = 1 }],
                [new NetherFloorEventPartMasterRow(5001, 1, 300, 0, 0, 0, 0, 0, 0, 0)],
                10,
                [1000],
                0,
                0,
                settings
            )
            {
                FloorNodeId = eventNode.NodeId,
                FloorExtendId = 500,
                RunKind = NetherRunKind.Nether2,
            },
            Safety = new NetherInteractiveFloorPreEntrySafetyResult
            {
                IsSafe = true,
                SafeOptionNumberByEventId = new Dictionary<long, int> { [500] = 1 },
                OptionProjectionByKey = new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>
                {
                    [new NetherInteractiveEventOptionKey(500, 5001, 1)] = new(
                        OptionNumber: 1,
                        ErosionDelta: 0,
                        HpDelta: 0,
                        ExpectedEffects: goldGainOption.Effects
                    )
                    {
                        EventId = 500,
                        EventPartId = 5001,
                        IsSelected = true,
                    },
                },
            },
        };

        var eventCaptureRandom = eventCaptureFixed with
        {
            Input = eventCaptureFixed.Input with { FloorExtendId = 0 },
        };

        var visibleMap = new NetherStrategyVisibleMapEvidence(
            floors,
            [eventContent, shopContent]
        );

        NetherRouteSafetyContext MakeContext(NetherRuntimeInteractivePreEntryCaptureResult eventCapture) => new()
        {
            VisibleMap = visibleMap,
            InteractivePreEntry = NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [eventNode.NodeId] = eventCapture,
                },
                snapshot.Fingerprint
            ),
        };

        NetherRouteHorizonSafetyEvaluation MakeHorizon(params NetherFloorNode[] pathNodes) => new()
        {
            IsEligible = true,
            Steps = pathNodes.Select(n => new NetherRouteHorizonStepAudit(
                n.NodeId,
                10,
                10,
                1000
            )).ToArray(),
            HorizonSteps = pathNodes.Select(n => new NetherRouteHorizonStep(
                n.NodeId,
                n.NodeType,
                0,
                0,
                Array.Empty<NetherErosionModifier>()
            )
            {
                IsTerminalBoss = n.NodeType == NetherFloorNodeType.Boss,
            }).ToArray(),
        };

        // Case 1: Fixed pre-combat event grants +300G deterministically -> Shop is eligible.
        NetherRouteEncounterVector fixedVector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            MakeContext(eventCaptureFixed),
            eventNode,
            MakeHorizon(eventNode, shopNode, bossNode)
        );

        // Case 2: Random event (FloorExtendId == 0) grants +0 guaranteed Gold -> Shop is NOT eligible.
        NetherRouteEncounterVector randomVector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            MakeContext(eventCaptureRandom),
            eventNode,
            MakeHorizon(eventNode, shopNode, bossNode)
        );

        // Case 3: Battle BEFORE fixed Gold event marks combat unsettled -> +0 guaranteed Gold -> Shop is NOT eligible.
        NetherRouteEncounterVector postBattleVector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            MakeContext(eventCaptureFixed),
            battleNode,
            MakeHorizon(battleNode, eventNode, shopNode, bossNode)
        );

        Assert.True(fixedVector.IsKnown, fixedVector.UnknownReason);
        Assert.Equal(1, fixedVector.EligibleLateShopCount);
        Assert.True(randomVector.IsKnown, randomVector.UnknownReason);
        Assert.Equal(0, randomVector.EligibleLateShopCount);
        Assert.True(postBattleVector.IsKnown, postBattleVector.UnknownReason);
        Assert.Equal(0, postBattleVector.EligibleLateShopCount);
    }

    [Fact]
    public void Event_policy_orders_opaque_lottery_above_noop_above_gold_drain_above_key_drain()
    {
        var policy = new NetherEventPolicy();
        NetherSnapshot snapshot = BaseSnapshot(erosion: 20, gold: 200, keys: 2);
        NetherAutoClimbSettings settings = EquipmentSettings();

        var strategy = new NetherEventStrategyEvidence
        {
            IsKnown = true,
            Mode = NetherStrategyMode.Equipment,
            HasRouteEvidence = true,
            HasResourceEvidence = true,
            HasSemanticEvidence = true,
        };

        NetherEventOption Make(int optionNumber, params NetherEffect[] effects) => new(optionNumber, effects)
        {
            StrategyEvidence = strategy,
        };

        // 1. OpaqueLotteryReward beats NoOp.
        var decision1 = policy.DecideEvent(
            snapshot,
            [
                Make(1, new NetherEffect(NetherEffectKind.NoOp, 0)),
                Make(2, new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1) { ContentId = 2 }),
            ],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategy
        );
        Assert.Equal(NetherEventDecisionKind.Select, decision1.Kind);
        Assert.Equal(2, decision1.OptionNumber);

        // 2. NoOp beats pure Gold drain.
        var decision2 = policy.DecideEvent(
            snapshot,
            [
                Make(1, new NetherEffect(NetherEffectKind.NetherGoldUsed, 50)),
                Make(2, new NetherEffect(NetherEffectKind.NoOp, 0)),
            ],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategy
        );
        Assert.Equal(NetherEventDecisionKind.Select, decision2.Kind);
        Assert.Equal(2, decision2.OptionNumber);

        // 3. Pure Gold drain beats pure Key drain.
        var decision3 = policy.DecideEvent(
            snapshot,
            [
                Make(1, new NetherEffect(NetherEffectKind.TreasureKeyUsed, 1)),
                Make(2, new NetherEffect(NetherEffectKind.NetherGoldUsed, 50)),
            ],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategy
        );
        Assert.Equal(NetherEventDecisionKind.Select, decision3.Kind);
        Assert.Equal(2, decision3.OptionNumber);

        // 4. Tie-break between pure Gold drains picks smaller Gold loss.
        var decision4 = policy.DecideEvent(
            snapshot,
            [
                Make(1, new NetherEffect(NetherEffectKind.NetherGoldUsed, 100)),
                Make(2, new NetherEffect(NetherEffectKind.NetherGoldUsed, 25)),
            ],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategy
        );
        Assert.Equal(NetherEventDecisionKind.Select, decision4.Kind);
        Assert.Equal(2, decision4.OptionNumber);

        // 5. Tie-break between pure Key drains picks smaller Key loss.
        var decision5 = policy.DecideEvent(
            snapshot,
            [
                Make(1, new NetherEffect(NetherEffectKind.TreasureKeyUsed, 2)),
                Make(2, new NetherEffect(NetherEffectKind.TreasureKeyUsed, 1)),
            ],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategy
        );
        Assert.Equal(NetherEventDecisionKind.Select, decision5.Kind);
        Assert.Equal(2, decision5.OptionNumber);
    }

    [Fact]
    public void Pre_entry_phase_a_prefers_reward_event_option_over_gold_drain()
    {
        NetherAutoClimbSettings settings = EquipmentSettings();
        var evaluator = new NetherInteractiveFloorPreEntrySafety();

        // Event 678-style: option 1 burns 50 Gold for nothing; option 2 grants OpaqueLotteryReward.
        var input = new NetherInteractiveFloorPreEntrySafetyInput(
            NetherFloorNodeType.Event,
            678,
            [new NetherFloorMasterBoundsRow(678, 0, 10000000)],
            [new NetherFloorEventMasterRow(678, 678, 1, 67801, 67802, 0, 0) { Type = 1 }],
            [
                new NetherFloorEventPartMasterRow(67801, 5, 50, 0, 0, 0, 0, 0, 0, 0),
                new NetherFloorEventPartMasterRow(67802, 6, 1, 0, 0, 0, 0, 0, 0, 0) { LotteryContentId = 2, LotteryAmount = 1 },
            ],
            20,
            [1000],
            150,
            1,
            settings
        )
        {
            FloorNodeId = 678001,
            FloorExtendId = 678,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 99,
        };

        NetherInteractiveFloorPreEntrySafetyResult result = evaluator.Evaluate(input);
        Assert.True(result.IsSafe, result.Detail);
        Assert.Equal(2, result.SafeOptionNumberByEventId[678]);
    }

    [Fact]
    public void Context_builder_fails_closed_when_simple_paths_exceed_256_cap()
    {
        // Diamond chain of 9 layers (2^9 = 512 simple paths from start to boss) exceeds 256 cap.
        var floors = new List<NetherFloorNode>();
        var inputs = new List<NetherRouteSafetyFloorInput>();

        var start = new NetherFloorNode(1, 1, 1, NetherFloorNodeType.Battle) { NodeId = 1, IsUnlocked = true };
        floors.Add(start);
        inputs.Add(SafeFloorInput(start));

        var prevIds = new[] { start.NodeId };
        long nextId = 10;
        for (int layer = 2; layer <= 10; layer++)
        {
            var left = new NetherFloorNode(nextId, layer, 1, NetherFloorNodeType.Battle)
            {
                NodeId = nextId,
                IsUnlocked = true,
                PreviousFloorIds = prevIds,
            };
            nextId++;
            var right = new NetherFloorNode(nextId, layer, 2, NetherFloorNodeType.Battle)
            {
                NodeId = nextId,
                IsUnlocked = true,
                PreviousFloorIds = prevIds,
            };
            nextId++;
            floors.Add(left);
            floors.Add(right);
            inputs.Add(SafeFloorInput(left));
            inputs.Add(SafeFloorInput(right));
            prevIds = [left.NodeId, right.NodeId];
        }

        var boss = new NetherFloorNode(999, 11, 1, NetherFloorNodeType.Boss)
        {
            NodeId = 999,
            IsUnlocked = true,
            PreviousFloorIds = prevIds,
        };
        floors.Add(boss);
        inputs.Add(SafeFloorInput(boss));

        var builder = new NetherRouteSafetyContextBuilder();
        NetherRouteSafetyContext context = builder.Build(new NetherRouteSafetyContextBuilderInput(
            inputs,
            new HashSet<long> { boss.NodeId },
            floors.ToDictionary(f => f.NodeId, _ => true),
            MaximumFloorLevel: 11
        )
        {
            StrategyMode = NetherStrategyMode.Equipment,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPointPeak = 99,
        });

        NetherRouteHorizonSafetyEvaluation? startHorizon = context.HorizonEvaluation(start.NodeId);
        Assert.NotNull(startHorizon);
        Assert.False(startHorizon!.IsEligible);
        Assert.True(startHorizon.RequiresUserPause);
        Assert.Equal("route-horizon-path-cap-exceeded", startHorizon.RejectionDetail);
    }

    [Fact]
    public void Horizon_lookahead_fallback_downgrades_frontier_event_655_from_21002_to_21001_for_plan_and_binding()
    {
        const long prevNodeId = 2000;
        const long eventNodeId = 2001;
        const long bossNodeId = 2002;

        var prev = new NetherFloorNode(875, 25, 1, NetherFloorNodeType.Battle)
        {
            NodeId = prevNodeId,
            ApiFloorIndex = 1,
            IsUnlocked = true,
        };
        var eventFloor = new NetherFloorNode(894, 26, 1, NetherFloorNodeType.Event)
        {
            NodeId = eventNodeId,
            ApiFloorIndex = 1,
            IsUnlocked = true,
            PreviousFloorIds = [prevNodeId],
        };
        var boss = new NetherFloorNode(912, 30, 1, NetherFloorNodeType.Boss)
        {
            NodeId = bossNodeId,
            ApiFloorIndex = 1,
            IsUnlocked = true,
            PreviousFloorIds = [eventNodeId],
        };
        NetherFloorNode[] floors = [prev, eventFloor, boss];
        NetherAutoClimbSettings settings = new()
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MaxDepth = 150,
            SoftErosionLimit = 90,
            TreasureMode = NetherTreasureMode.KeyOnly,
            Nether2MaxDepth = 30,
            Nether2DifficultyLevel = 0,
            Nether2MaxErosionLimit = 99,
            Nether2TreasureMode = NetherTreasureMode.Avoid,
        };
        NetherActiveCodeErosionProjection activeCodeErosion = new()
        {
            ErosionProjectionKnown = true,
            CodeHash = "nether-codes:none",
            ErosionEffects = Array.Empty<NetherCodeEffect>(),
        };
        NetherSnapshot snapshot = BaseSnapshot(erosion: 50, gold: 1000, keys: 0) with
        {
            NetherId = 2,
            MapId = 2,
            CurrentFloorId = 875,
            CurrentNodeId = prevNodeId,
            FloorLevel = 25,
            MasterMaxFloorLevel = 30,
            AuthoritativeBossFloorLevels = [10, 20, 30],
            DifficultyLevel = 1,
            DifficultyErosionBonus = 5,
            CodeCapacity = 15,
            CodeHash = activeCodeErosion.CodeHash,
            Characters = [new NetherCharacterState(1300008, 1000, true)],
            Floors = floors,
        };

        NetherFloorEventMasterRow[] eventRows = [new(655, 9, 1, 21001, 21002, 0, 0) { Type = 1 }];
        NetherFloorEventPartMasterRow[] partRows =
        [
            new(21001, 2, 100, 0, 0, 0, 0, 0, 0, 0) { LotteryContentId = 1, LotteryAmount = 1 },
            new(21002, 3, 40, 0, 0, 0, 0, 160, 0, 1),
        ];
        NetherStrategyBattleMasterRow[] battleRows = [new(310, 912, 2, 171, 1000)];

        NetherStrategyVisibleEvidenceCaptureResult visibleCapture = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(floors, battleRows, [], eventRows, partRows, [])
            {
                EventRelationRows = [new NetherFloorEventRelationMasterRow(894, 655)],
            }
        );
        Assert.True(visibleCapture.IsSuccess, visibleCapture.Detail);

        NetherStrategyEvidenceMapResult mapped = NetherStrategyEvidenceMapper.Map(
            new NetherStrategyEvidenceMapRequest(
                new NetherStrategyEvidenceIdentity(2, 2, 2, snapshot.Fingerprint),
                snapshot
            )
            {
                StrategyMode = settings.StrategyMode,
                VisibleMap = visibleCapture.Evidence,
            }
        );
        Assert.True(mapped.IsMapped, mapped.Detail);

        var preEntryInput = new NetherInteractiveFloorPreEntrySafetyInput(
            NetherFloorNodeType.Event,
            894,
            [new NetherFloorMasterBoundsRow(894, 0, 10000000)],
            eventRows,
            partRows,
            snapshot.ErosionPoint,
            [1000],
            snapshot.NetherGold,
            snapshot.TreasureKeyCount,
            settings
        )
        {
            FloorNodeId = eventNodeId,
            FloorExtendId = 0,
            EventRelationRows = [new NetherFloorEventRelationMasterRow(894, 655)],
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = snapshot.MaxErosionPoint,
            DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
            ActiveCodeErosion = activeCodeErosion,
        };
        NetherInteractiveFloorPreEntrySafetyResult initialPreEntry =
            new NetherInteractiveFloorPreEntrySafety().Evaluate(preEntryInput);
        Assert.True(initialPreEntry.IsSafe, initialPreEntry.Detail);
        // Static pre-entry picks option 2 (21002: +40 erosion = 95 <= 99, AbyssCodeOffer).
        Assert.Equal(2, initialPreEntry.SafeOptionNumberByEventId[655]);

        var interactive = NetherRuntimeInteractivePreEntryInputsResult.Success(
            new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
            {
                [eventNodeId] = new NetherRuntimeInteractivePreEntryCaptureResult
                {
                    IsCaptured = true,
                    Input = preEntryInput,
                    Safety = initialPreEntry,
                },
            },
            snapshot.Fingerprint
        );

        var runtime = new NetherRuntimeRouteSafetyData
        {
            FloorBoundsByFloorId = floors.ToDictionary(
                floor => floor.NodeId,
                floor => new NetherFloorMasterBounds(floor.FloorId, 0, 10000000, true, string.Empty)
            ),
            ActivePartyHp = new NetherActivePartyHpSafety(true, 1000, string.Empty)
            {
                LivingMembers = [new NetherActiveLivingMemberHp(1300008, 1000)],
            },
            ActiveCodeErosion = activeCodeErosion,
            VisibleMap = mapped.Package!.VisibleMap.Value,
        };

        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            effectiveMaximumDepth: 30,
            settings,
            runtime,
            interactive
        );

        Assert.Equal(NetherPauseReason.None, plan.Route.PauseReason);
        Assert.NotNull(plan.Route.SelectedNode);
        Assert.Equal(eventNodeId, plan.Route.SelectedNode!.NodeId);
        Assert.NotNull(plan.EffectiveInteractivePreEntry);
        Assert.Equal(
            1,
            plan.EffectiveInteractivePreEntry!.ByFloorNodeId[eventNodeId].Safety.SafeOptionNumberByEventId[655]
        );
        Assert.True(
            plan.Context.HorizonEvaluationByFloorId.TryGetValue(eventNodeId, out NetherRouteHorizonSafetyEvaluation? synced)
        );
        Assert.True(synced!.IsEligible);

        var rawPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Event,
            RawFloorType = (int)NetherFloorNodeType.Event,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 1,
            Sequence = 1,
            RouteOwnedNodeId = eventNodeId,
            FloorId = 894,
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
                        new NetherEffect(NetherEffectKind.AbyssCodeOffer, 1),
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
            mapped.Package,
            plan.EffectiveInteractivePreEntry!,
            settings,
            activeCodeErosion,
            liveErosionPoint: 55,
            liveMaxErosionPoint: 55
        );
        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            snapshot with
            {
                Status = NetherSessionStatus.Wait,
                CurrentFloorId = 894,
                CurrentNodeId = eventNodeId,
                FloorLevel = 26,
                ErosionPoint = 55,
                MaxErosionPoint = 55,
            },
            boundPopup,
            settings,
            activeCodeErosion
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);
        Assert.Equal(1, dispatch.Action.OptionNumber);
    }

    [Theory]
    [InlineData(350, 0, 0)]
    [InlineData(400, 1, 0)]
    public void Mandatory_key_shop_reserves_100g_key_before_300g_bag_and_does_not_penalize_350g_shop_as_ineligible(
        int startingGold,
        int expectedEligibleLateShops,
        int expectedIneligibleShops
    )
    {
        var shopNode = new NetherFloorNode(20, 2, 1, NetherFloorNodeType.Shop) { NodeId = 20, IsUnlocked = true };
        var treasureNode = new NetherFloorNode(30, 3, 1, NetherFloorNodeType.Treasure) { NodeId = 30, IsUnlocked = true };
        var bossNode = new NetherFloorNode(99, 4, 1, NetherFloorNodeType.Boss) { NodeId = 99, IsUnlocked = true };
        NetherFloorNode[] floors = [shopNode, treasureNode, bossNode];

        NetherSnapshot snapshot = BaseSnapshot(erosion: 10, gold: startingGold, keys: 0) with
        {
            FloorLevel = 1,
            MasterMaxFloorLevel = 10,
            Floors = floors,
        };
        NetherAutoClimbSettings settings = new()
        {
            StrategyMode = NetherStrategyMode.Equipment,
            Nether2TreasureMode = NetherTreasureMode.KeyOnly,
        };

        var visibleMap = new NetherStrategyVisibleMapEvidence(
            floors,
            [
                new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, shopNode.NodeId, 0, 166)
                {
                    Cost = 100,
                    Amount = 1,
                    ContentType = 166,
                    IsTreasureKey = true,
                    ShopKeyIdentity = 90001,
                    UsesNetherGold = true,
                    IsKnown = true,
                },
                new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, shopNode.NodeId, 20, 210421)
                {
                    Cost = 300,
                    Amount = 1,
                    ItemType = 91,
                    Rank = 5,
                    UsesNetherGold = true,
                    CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
                    IsKnown = true,
                },
            ]
        );

        var context = new NetherRouteSafetyContext
        {
            VisibleMap = visibleMap,
            StrategySettings = settings,
            MandatoryRankFiveKeyObjectiveNodeIds = new HashSet<long> { treasureNode.NodeId },
        };
        var horizon = new NetherRouteHorizonSafetyEvaluation
        {
            IsEligible = true,
            Steps = floors.Select(n => new NetherRouteHorizonStepAudit(n.NodeId, 10, 10, 1000)).ToArray(),
            HorizonSteps = floors.Select(n => new NetherRouteHorizonStep(
                n.NodeId,
                n.NodeType,
                0,
                0,
                Array.Empty<NetherErosionModifier>()
            )
            {
                IsTerminalBoss = n.NodeType == NetherFloorNodeType.Boss,
            }).ToArray(),
        };

        NetherRouteEncounterVector vector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            context,
            shopNode,
            horizon
        );

        Assert.True(vector.IsKnown, vector.UnknownReason);
        Assert.Equal(expectedEligibleLateShops, vector.EligibleLateShopCount);
        Assert.Equal(expectedIneligibleShops, vector.IneligibleShopCount);
    }

    [Theory]
    [InlineData(600, 2, 0)]
    [InlineData(350, 1, 0)]
    [InlineData(250, 0, 1)]
    public void Multi_bag_shop_counts_min_of_distinct_bags_and_affordable_300g_slots_and_decideshop_buys_first_bag(
        int startingGold,
        int expectedEligibleLateShops,
        int expectedIneligibleShops
    )
    {
        var shopNode = new NetherFloorNode(20, 2, 1, NetherFloorNodeType.Shop) { NodeId = 20, IsUnlocked = true };
        var bossNode = new NetherFloorNode(99, 3, 1, NetherFloorNodeType.Boss) { NodeId = 99, IsUnlocked = true };
        NetherFloorNode[] floors = [shopNode, bossNode];

        NetherSnapshot snapshot = BaseSnapshot(erosion: 10, gold: startingGold, keys: 0) with
        {
            FloorLevel = 1,
            MasterMaxFloorLevel = 10,
            Floors = floors,
        };
        NetherAutoClimbSettings settings = new()
        {
            StrategyMode = NetherStrategyMode.Equipment,
            ShopMode = NetherShopMode.EquipmentBags,
        };

        var visibleMap = new NetherStrategyVisibleMapEvidence(
            floors,
            [
                new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, shopNode.NodeId, 20, 210421)
                {
                    Cost = 300,
                    Amount = 1,
                    ItemType = 91,
                    Rank = 5,
                    UsesNetherGold = true,
                    CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
                    IsKnown = true,
                },
                new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.ShopInventory, shopNode.NodeId, 21, 210422)
                {
                    Cost = 300,
                    Amount = 1,
                    ItemType = 91,
                    Rank = 5,
                    UsesNetherGold = true,
                    CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
                    IsKnown = true,
                },
            ]
        );

        var context = new NetherRouteSafetyContext
        {
            VisibleMap = visibleMap,
            StrategySettings = settings,
        };
        var horizon = new NetherRouteHorizonSafetyEvaluation
        {
            IsEligible = true,
            Steps = floors.Select(n => new NetherRouteHorizonStepAudit(n.NodeId, 10, 10, startingGold)).ToArray(),
            HorizonSteps = floors.Select(n => new NetherRouteHorizonStep(
                n.NodeId,
                n.NodeType,
                0,
                0,
                Array.Empty<NetherErosionModifier>()
            )
            {
                IsTerminalBoss = n.NodeType == NetherFloorNodeType.Boss,
            }).ToArray(),
        };

        NetherRouteEncounterVector vector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            context,
            shopNode,
            horizon
        );

        Assert.True(vector.IsKnown, vector.UnknownReason);
        Assert.Equal(expectedEligibleLateShops, vector.EligibleLateShopCount);
        Assert.Equal(expectedIneligibleShops, vector.IneligibleShopCount);

        NetherShopContent[] contents =
        [
            new(202, 210422, 91, NetherRewardRarity.NoEffect, 300, usesNetherGold: true, amount: 1, known: true)
            {
                CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
            },
            new(201, 210421, 91, NetherRewardRarity.NoEffect, 300, usesNetherGold: true, amount: 1, known: true)
            {
                CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
            },
        ];

        var policy = new NetherEventPolicy();
        NetherShopDecision shopDecision = policy.DecideShop(snapshot, contents, settings);
        if (startingGold >= 300)
        {
            Assert.Equal(NetherShopDecisionKind.Buy, shopDecision.Kind);
            Assert.Equal(201, shopDecision.ContentId);
        }
        else
        {
            Assert.Equal(NetherShopDecisionKind.Leave, shopDecision.Kind);
        }
    }

    [Fact]
    public void Pure_cost_escape_ranks_key_below_gold_below_erosion_and_hp_even_without_strategy_evidence_and_respects_committed_gold_minimum()
    {
        NetherSnapshot snapshot = BaseSnapshot(erosion: 10, gold: 320, keys: 1) with
        {
            MaxErosionPoint = 55,
            Characters =
            [
                new NetherCharacterState(101, 1000, true),
            ],
        };
        NetherAutoClimbSettings settings = new()
        {
            StrategyMode = NetherStrategyMode.Equipment,
        };

        NetherEventOption keyLoss = new(1, [new NetherEffect(NetherEffectKind.TreasureKeyUsed, 1)])
        {
            EventId = 684,
            EventPartId = 1,
        };
        NetherEventOption goldLossBlocked = new(2, [new NetherEffect(NetherEffectKind.NetherGoldUsed, 50)])
        {
            EventId = 684,
            EventPartId = 2,
            CommittedGoldMinimum = 300,
        };
        NetherEventOption erosionLoss = new(3, [new NetherEffect(NetherEffectKind.Erosion, 5)])
        {
            EventId = 684,
            EventPartId = 3,
        };
        NetherEventOption hpLoss = new(4, [new NetherEffect(NetherEffectKind.Damage, 100)])
        {
            EventId = 684,
            EventPartId = 4,
        };

        var policy = new NetherEventPolicy();

        // Without strategyEvidence, CommittedGoldMinimum=300 blocks -50G at 320G, and PureKeyLoss is hoisted
        // ahead of WorstCaseErosionDelta so +5 Erosion beats -1 Key.
        NetherEventDecision decisionNoEvidence = policy.DecideEvent(
            snapshot,
            [keyLoss, goldLossBlocked, erosionLoss],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategyEvidence: null
        );
        Assert.Equal(NetherEventDecisionKind.Select, decisionNoEvidence.Kind);
        Assert.Equal(3, decisionNoEvidence.OptionNumber);

        // When -50G is affordable above CommittedGoldMinimum (360 - 50 = 310 >= 300), -50G beats +5 Erosion and -10% HP.
        NetherSnapshot snapshotRich = snapshot with { NetherGold = 360 };
        NetherEventDecision decisionRich = policy.DecideEvent(
            snapshotRich,
            [keyLoss, goldLossBlocked, erosionLoss, hpLoss],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategyEvidence: null
        );
        Assert.Equal(NetherEventDecisionKind.Select, decisionRich.Kind);
        Assert.Equal(2, decisionRich.OptionNumber);

        // When gold is blocked and HP loss vs erosion loss are compared without strategyEvidence, +0 Erosion (-10% HP) beats +5 Erosion.
        NetherEventDecision decisionHpVsErosion = policy.DecideEvent(
            snapshot,
            [keyLoss, goldLossBlocked, erosionLoss, hpLoss],
            settings,
            Array.Empty<NetherErosionModifier>(),
            strategyEvidence: null
        );
        Assert.Equal(NetherEventDecisionKind.Select, decisionHpVsErosion.Kind);
        Assert.Equal(4, decisionHpVsErosion.OptionNumber);
    }
}
