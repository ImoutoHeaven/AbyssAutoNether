#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class Nether2CoreDomainTests
{
    [Fact]
    public void Terminal_observation_accepts_nether1_and_nether2_quest_types_only()
    {
        Assert.Equal(110, NetherBattleTerminalObservationPolicy.NetherBattleQuestType);
        Assert.Equal(111, NetherBattleTerminalObservationPolicy.Nether2BattleQuestType);
        Assert.True(NetherBattleTerminalObservationPolicy.IsNetherBattleQuestType(110));
        Assert.True(NetherBattleTerminalObservationPolicy.IsNetherBattleQuestType(111));
        Assert.False(NetherBattleTerminalObservationPolicy.IsNetherBattleQuestType(109));
        Assert.Equal(NetherBattleTerminalKind.Clear, NetherBattleTerminalObservationPolicy.Classify(111, 1));
        Assert.Equal(NetherBattleTerminalKind.Close, NetherBattleTerminalObservationPolicy.Classify(111, 2));
        Assert.Equal(NetherBattleTerminalKind.None, NetherBattleTerminalObservationPolicy.Classify(99, 1));
    }

    [Fact]
    public void Play_resource_policy_consumes_free_stack_before_tickets_only_in_nether2()
    {
        Assert.Equal(5, NetherPlayResourcePolicy.GetAvailablePlayCount(NetherRunKind.Nether2, 3, 2));
        Assert.Equal(2, NetherPlayResourcePolicy.GetAvailablePlayCount(NetherRunKind.Nether1, 3, 2));
        Assert.Equal((1, 0), NetherPlayResourcePolicy.SplitConsumption(NetherRunKind.Nether2, 2, 5, 1));
        Assert.Equal((0, 1), NetherPlayResourcePolicy.SplitConsumption(NetherRunKind.Nether2, 0, 5, 1));
        Assert.Equal((0, 1), NetherPlayResourcePolicy.SplitConsumption(NetherRunKind.Nether1, 3, 5, 1));
    }

    [Fact]
    public void Settings_helpers_and_validation_handle_nether2_bounds()
    {
        var settings = new NetherAutoClimbSettings
        {
            MaxDepth = 150,
            ResearchMaxDepth = 70,
            Nether2MaxDepth = 30,
            Nether2DifficultyLevel = 0,
            Nether2MaxErosionLimit = 250,
            Nether2TreasureMode = NetherTreasureMode.Avoid,
            TreasureMode = NetherTreasureMode.KeyOnly,
        };
        Assert.Equal(30, settings.EffectiveMaxDepth(NetherRunKind.Nether2));
        Assert.Equal(150, settings.EffectiveMaxDepth(NetherRunKind.Nether1));
        Assert.Equal(NetherTreasureMode.Avoid, settings.EffectiveTreasureMode(NetherRunKind.Nether2));
        Assert.Equal(NetherTreasureMode.KeyOnly, settings.EffectiveTreasureMode(NetherRunKind.Nether1));
        Assert.Equal(250, settings.EffectiveErosionLimit(NetherRunKind.Nether2));

        var gate = new NetherAutoClimbSettingsSnapshotGate();
        Assert.True(gate.TryCapture(settings, NetherAutoClimbPhase.Stable, out _, out _, out _));
        Assert.False(gate.TryCapture(settings with { Nether2MaxErosionLimit = 1000 }, NetherAutoClimbPhase.Stable, out _, out _, out string detail));
        Assert.Equal("invalid-nether2-max-erosion-limit", detail);
        Assert.False(gate.TryCapture(settings with { Nether2DifficultyLevel = -1 }, NetherAutoClimbPhase.Stable, out _, out _, out detail));
        Assert.Equal("invalid-nether2-difficulty-level", detail);
    }

    [Fact]
    public void Run_boundary_and_checkpoint_enforce_nether2_difficulty_free_stack_and_research_upgrades()
    {
        NetherSnapshot baseSnapshot = Nether2Snapshot(NetherSessionStatus.NotPlayed, floor: 0) with
        {
            FreePlayStack = 1,
            TicketCount = 0,
            MaxClearedDifficultyLevel = 0,
            AvailableDifficultyLevels = [1, 2, 3],
        };
        var policy = new NetherRunBoundaryPolicy();
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Research,
            ResearchPrimaryFamily = NetherCodeFamily.Safe,
            Nether2MaxDepth = 30,
            Nether2DifficultyLevel = 0,
        };

        NetherRunBoundaryDecision autoDiff = policy.Resolve(baseSnapshot, settings);
        Assert.True(autoDiff.IsReady);
        Assert.Equal(0, autoDiff.StartFloorLevel);
        Assert.Equal(1, autoDiff.DifficultyLevel);
        Assert.Equal(30, autoDiff.TargetFloorLevel);

        NetherRunBoundaryDecision lockedDiff = policy.Resolve(baseSnapshot, settings with { Nether2DifficultyLevel = 3 });
        Assert.False(lockedDiff.IsReady);
        Assert.Equal(NetherPauseReason.InvalidConfiguration, lockedDiff.PauseReason);

        var checkpoint = new NetherCheckpointPolicy();
        NetherCheckpointDecision start = checkpoint.Decide(baseSnapshot, settings);
        Assert.Equal(NetherCheckpointDecisionKind.StartRun, start.Kind);
        Assert.Equal(1, start.DifficultyLevel);
        Assert.Equal(1, start.TicketCount);

        NetherCheckpointDecision noPlay = checkpoint.Decide(baseSnapshot with { FreePlayStack = 0, TicketCount = 0 }, settings);
        Assert.Equal(NetherCheckpointDecisionKind.Pause, noPlay.Kind);

        NetherSnapshot sleepUpgradable = Nether2Snapshot(NetherSessionStatus.Sleep, floor: 10) with
        {
            FreePlayStack = 1,
            TicketCount = 0,
            MaxClearedDifficultyLevel = 0,
            AvailableDifficultyLevels = [1, 2, 3],
            CodeCapacity = 1,
            Codes = [new NetherCodeState(130024, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, MaxLevel = 3 }],
        };
        Assert.Equal(NetherCheckpointDecisionKind.ContinueOneTicket, checkpoint.Decide(sleepUpgradable, settings).Kind);

        NetherSnapshot sleepMaxed = sleepUpgradable with
        {
            Codes = [new NetherCodeState(130024, NetherCodeFamily.Safe, 3) { PossessionAmount = 3, MaxLevel = 3 }],
        };
        Assert.Equal(NetherCheckpointDecisionKind.FinishNormally, checkpoint.Decide(sleepMaxed, settings).Kind);

        NetherResearchObjectiveResolution research = NetherResearchObjectivePolicy.Resolve(
            NetherCodeFamily.Safe,
            NetherCodeFamily.Unknown,
            Array.Empty<NetherStrategyResearchFamilyState>(),
            NetherRunKind.Nether2
        );
        Assert.True(research.IsValid);
        Assert.True(research.HasIncompleteTargets);
        Assert.Equal(NetherCodeFamily.Safe, research.ActiveFamily);
    }

    [Fact]
    public void Start_run_binding_plumbs_difficulty_level()
    {
        NetherStartRunNativeRequest? captured = null;
        NetherNativeActionResult result = NetherStartRunNativeBinding.Invoke(
            new NetherPlannedAction(NetherActionKind.StartRun)
            {
                ExpectedBeforeStatus = NetherSessionStatus.NotPlayed,
                ExpectedAfterStatus = NetherSessionStatus.Play,
                FloorLevel = 0,
                DifficultyLevel = 2,
            },
            req =>
            {
                captured = req;
                return NetherNativeActionResult.Started("ok");
            }
        );

        Assert.Equal(NetherNativeActionResultKind.Started, result.Kind);
        Assert.Equal(new NetherStartRunNativeRequest(1, 0, 1, 2), captured);
    }

    [Fact]
    public void Erosion_policy_and_horizon_support_nether2_above_100_and_happening_crossings()
    {
        Assert.Equal(100, NetherErosionPolicy.ComputeNextHappeningThreshold(0));
        Assert.Equal(200, NetherErosionPolicy.ComputeNextHappeningThreshold(100));
        Assert.Equal(2, NetherErosionPolicy.ComputeHappeningCrossings(0, 205));
        Assert.Equal(0, NetherErosionPolicy.ComputeHappeningCrossings(150, 190));

        var erosion = new NetherErosionPolicy();
        NetherErosionProjection allowed = erosion.ProjectEffects(
            currentErosion: 95,
            effects:
            [
                new NetherEffect(NetherEffectKind.Erosion, 30),
                new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1),
                new NetherEffect(NetherEffectKind.NoOp, 0),
                new NetherEffect(NetherEffectKind.AddHappeningCode, 1),
            ],
            modifiers: Array.Empty<NetherErosionModifier>(),
            softLimit: 200,
            isMandatoryBoss: false,
            runKind: NetherRunKind.Nether2,
            maxErosionPointPeak: 95
        );
        Assert.True(allowed.IsAllowed);
        Assert.Equal(125, allowed.ProjectedErosion);
        Assert.Equal(1, allowed.HappeningCrossings);
        Assert.Equal(100, allowed.NextHappeningThreshold);

        Assert.Equal((5, 10), NetherBattleRouteProjectionBuilder.ResolveNether2BattleErosionRange(5));

        var evaluator = new NetherFloorSafetyEvaluator();
        NetherFloorSafetyEvaluation floorSafe = evaluator.Evaluate(new NetherFloorSafetyInput(
            CurrentErosion: 90,
            FloorMinimumErosion: 5,
            FloorMaximumErosion: 10,
            KnownModifierDelta: 0,
            Kind: NetherFloorSafetyKind.Optional,
            NodeType: NetherFloorNodeType.Battle,
            CurrentHpPermille: [1000],
            MinimumHpPermille: 300,
            SoftErosionLimit: 201,
            HardErosionLimit: 201,
            AllInputsKnown: true
        )
        {
            RunKind = NetherRunKind.Nether2,
        });
        Assert.True(floorSafe.IsSafe);
        Assert.Equal(100, floorSafe.ProjectedMaximumErosion);

        var horizon = new NetherRouteHorizonSafetyPolicy().Evaluate(new NetherRouteHorizonSafetyInput(
            CurrentErosion: 95,
            ActiveCharacterHpPermille: [1000],
            Steps:
            [
                new NetherRouteHorizonStep(101, NetherFloorNodeType.Boss, 15, 0, Array.Empty<NetherErosionModifier>())
                {
                    IsTerminalBoss = true,
                },
            ],
            SoftErosionLimit: 201,
            HardErosionLimit: 201
        )
        {
            IsVisibleHorizonComplete = true,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPointPeak = 95,
        });
        Assert.True(horizon.IsEligible);
        Assert.Equal(110, horizon.FinalErosion);
        Assert.Equal(1, horizon.HappeningCrossings);

        NetherMechanismValue riskPayoff = new NetherErosionMechanismValuation().Evaluate(
            new NetherErosionLinkedPayoffInput(
                MinimumErosionPermille: 0,
                MaximumErosionPermille: 2000,
                MinimumValue: 100,
                MaximumValue: 300,
                ConfirmedCombats: [new NetherConfirmedCombatErosion(10, 1500, IsExact: true)]
            )
            {
                BuffType = new NetherStrategyBuffType((int)NetherKnownBuffType.AttackUp1),
                ParameterReferenceKind = NetherStrategyBuffParameterReferenceKind.RatePermille,
            }
        );
        Assert.Equal(NetherCombatValueEvidenceKind.Quantified, riskPayoff.Kind);
        Assert.Equal(250m, riskPayoff.Quantity.Value);
    }

    [Fact]
    public void Active_code_erosion_mapper_uses_level_effects_and_sums_code_levels_for_category_skills()
    {
        var mapper = new NetherActiveCodeErosionProjectionMapper();
        NetherActiveCodeErosionProjection projection = mapper.Map(
            possessions:
            [
                new NetherPossessionCodeErosionInput(130024, 3),
                new NetherPossessionCodeErosionInput(130001, 2),
            ],
            masters:
            [
                new NetherCodeErosionMasterInput(130024, 7, 1, 0, 0) { NetherId = 2, Category = 3 },
                new NetherCodeErosionMasterInput(130001, 1, 0, 0, 0) { NetherId = 2, Category = 3 },
            ],
            categorySkills:
            [
                new NetherCodeCategoryErosionMasterInput(130001, 2, 5, 3, 7, 5, 0, 0),
            ],
            activeNetherId: 2,
            levelEffects:
            [
                new NetherCodeLevelEffectErosionMasterInput(130024, 3, 7, 5, 0, 0),
            ]
        );

        Assert.True(projection.ErosionProjectionKnown, projection.Detail);
        Assert.True(Assert.Single(projection.CategorySkillEntries).IsActive);
        Assert.Equal(2, projection.ErosionEffects.Count);
        Assert.All(projection.ErosionEffects, effect => Assert.Equal(NetherCodeEffectKind.ErosionAdditionDown, effect.EffectKind));
        Assert.All(projection.ErosionEffects, effect => Assert.Equal(5, effect.Amount));
    }

    [Fact]
    public void Happening_codes_are_replace_locked_least_harmful_and_excluded_from_recovery_transform()
    {
        NetherCodeState chaos = new(115001, NetherCodeFamily.Rush, 1)
        {
            Category = NetherCodeCategory.Rush,
            Power = -1000,
            IsHappening = true,
            PossessionAmount = 1,
        };
        NetherCodeState normal = new(110001, NetherCodeFamily.Safe, 1)
        {
            Category = NetherCodeCategory.Safe,
            Power = 200,
            PossessionAmount = 1,
            MaxLevel = 3,
        };
        Assert.Equal([110001L], NetherCodePolicy.GetReplaceableCodeIds([chaos, normal]));
        Assert.Equal([115001L], NetherCodePolicy.GetReplaceableCodeIds([chaos]));

        NetherCodeCandidate chaosLow = new(115003, NetherCodeFamily.Safe, 1)
        {
            Category = NetherCodeCategory.Safe,
            Power = -500,
            IsHappening = true,
        };
        NetherCodeCandidate chaosHigh = new(115002, NetherCodeFamily.Impact, 1)
        {
            Category = NetherCodeCategory.Impact,
            Power = -1000,
            IsHappening = true,
        };
        var policy = new NetherCodePolicy();
        var portfolio = new NetherCodePortfolio
        {
            CurrentCodes = [chaos, normal],
            Capacity = 2,
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            IsPendingHappeningOffer = true,
        };
        NetherCodeDecision picked = policy.Decide(
            portfolio,
            [chaosHigh, chaosLow],
            new NetherAutoClimbSettings(),
            new NetherCodePolicyEvidence { RunKind = NetherRunKind.Nether2 }
        );
        Assert.Equal(NetherCodeDecisionKind.Select, picked.Kind);
        Assert.Equal(115003, picked.SelectedCodeId);
        Assert.Equal(110001, picked.RemoveCodeId);

        long forced = policy.DecideForcedOverflowReplacement(
            portfolio,
            excludeCodeId: 115003,
            new NetherAutoClimbSettings(),
            new NetherCodePolicyEvidence { RunKind = NetherRunKind.Nether2 }
        );
        Assert.Equal(110001, forced);

        NetherCodeTransformDecision transform = new NetherCodeTransformPolicy().Decide(
            [chaos],
            capacity: 2,
            new NetherCodeTransformEligibilityEvidence
            {
                StrategyMode = NetherStrategyMode.Equipment,
                EquipmentOptInEnabled = true,
                IsRecovery = true,
                DeterministicRecoveryChoicesHaveZeroValue = true,
                HardExcludedCodes = [new NetherCodeTransformHardExclusion(115001, NetherCodeTransformHardExclusionReason.AdverseErosionAdjustment)],
            }
        );
        Assert.False(transform.CanTransform);
    }

    [Fact]
    public void Event_native_mapping_and_shop_content_mapper_support_nether2_rules()
    {
        Assert.True(NetherEventNativeMapping.TryMapTargetType(9, 1, out NetherEffectKind k9, out _, out _));
        Assert.Equal(NetherEffectKind.AddHappeningCode, k9);
        Assert.True(NetherEventNativeMapping.TryMapTargetType(15, 0, out NetherEffectKind k15, out _, out _));
        Assert.Equal(NetherEffectKind.ToRoulette, k15);
        Assert.True(NetherEventNativeMapping.TryMapTargetType(18, 1, out NetherEffectKind k18, out _, out _));
        Assert.Equal(NetherEffectKind.ChangeRoute, k18);

        var freeExit = new NetherFloorEventPartMasterRow(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Assert.True(NetherEventNativeMapping.IsZeroEffectPart(freeExit));

        var hasCode = new NetherFloorEventPartMasterRow(1, 0, 0, 0, 0, 0, 0, 0, 0, 0) { ConditionType = 3, ConditionParameter = 1 };
        Assert.False(NetherEventNativeMapping.IsChoiceSelectable(hasCode, 0, 0, normalCodeCount: 0, happeningCodeCount: 2));
        Assert.True(NetherEventNativeMapping.IsChoiceSelectable(hasCode, 0, 0, normalCodeCount: 1, happeningCodeCount: 0));

        var subChaos = new NetherFloorEventPartMasterRow(2, 10, 1, 0, 0, 0, 0, 0, 0, 0);
        Assert.False(NetherEventNativeMapping.IsChoiceSelectable(subChaos, 0, 0, 5, happeningCodeCount: 0));
        Assert.True(NetherEventNativeMapping.IsChoiceSelectable(subChaos, 0, 0, 5, happeningCodeCount: 1));

        Assert.True(NetherEventNativeMapping.IsCodeOfferContentId(0));
        Assert.False(NetherEventNativeMapping.IsCodeOfferContentId(123));
        Assert.True(NetherEventNativeMapping.IsShopCodeContentId(123));

        var items = new Dictionary<long, NetherShopItemMaster>
        {
            [210421] = new NetherShopItemMaster(210421, 91, NetherRewardRarity.Gold),
            [110001] = new NetherShopItemMaster(110001, 110, NetherRewardRarity.NoEffect),
        };
        NetherRawShopContent[] rows =
        [
            new NetherRawShopContent(1, 31, 210421, 300, true, 1),
            new NetherRawShopContent(2, 31, 110001, 100, true, 1),
            new NetherRawShopContent(3, 160, 10001, 50, true, 1),
        ];

        NetherShopContentMapResult n2 = NetherShopContentMapper.Map(rows, items, runKind: NetherRunKind.Nether2);
        Assert.True(n2.IsSuccess, n2.Detail);
        Assert.Equal(NetherCanonicalRewardTier.Nether2GoldBag, n2.Contents[0].CanonicalRewardTier);
        Assert.True(n2.Contents[1].Known);
        Assert.True(n2.Contents[2].Known);

        NetherShopContentMapResult n1 = NetherShopContentMapper.Map(rows, items, runKind: NetherRunKind.Nether1);
        Assert.True(n1.IsSuccess, n1.Detail);
        Assert.Equal(NetherCanonicalRewardTier.Unknown, n1.Contents[0].CanonicalRewardTier);
    }

    [Fact]
    public void Event_shop_route_avoid_and_reconciliation_cover_nether2_behaviors()
    {
        // SubNetherGoldRatio projection
        Assert.True(NetherEventResourceProjection.TryProject(
            currentGold: 450,
            currentKeys: 1,
            [new NetherEffect(NetherEffectKind.SubNetherGoldRatio, 500)],
            out int projectedGold,
            out int projectedKeys
        ));
        Assert.Equal(225, projectedGold);
        Assert.Equal(1, projectedKeys);

        // Roulette free exit beats Chaos gamble; GreedAltar 50%+Code beats NoOp beats 100%+Lottery
        var eventPolicy = new NetherEventPolicy();
        NetherSnapshot n2Snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with
        {
            NetherGold = 400,
            TreasureKeyCount = 0,
            Characters = [new NetherCharacterState(1, 1000, IsActive: true)],
            Codes = [new NetherCodeState(115001, NetherCodeFamily.Rush, 1) { IsHappening = true, Power = -1000 }],
        };
        var n2Settings = new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200, Nether2TreasureMode = NetherTreasureMode.Avoid, ShopMode = NetherShopMode.EquipmentBags };

        NetherEventDecision roulette = eventPolicy.DecideEvent(
            n2Snap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ToRoulette, 0)]),
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.NoOp, 0)]),
            ],
            n2Settings
        );
        Assert.Equal(NetherEventDecisionKind.Select, roulette.Kind);
        Assert.Equal(2, roulette.OptionNumber);

        NetherEventDecision greed = eventPolicy.DecideEvent(
            n2Snap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.SubNetherGoldRatio, 1000), new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1)]),
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.SubNetherGoldRatio, 500), new NetherEffect(NetherEffectKind.AbyssCodeOffer, 1)]),
                new NetherEventOption(3, [new NetherEffect(NetherEffectKind.NoOp, 0)]),
            ],
            n2Settings
        );
        Assert.Equal(2, greed.OptionNumber);

        // Shop buys 210421 on floor 5 in Nether2
        NetherShopDecision shop = eventPolicy.DecideShop(
            n2Snap,
            [
                new NetherShopContent(1, 210421, 91, NetherRewardRarity.Gold, 300, true, 1, known: true)
                {
                    CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
                },
            ],
            n2Settings
        );
        Assert.Equal(NetherShopDecisionKind.Buy, shop.Kind);
        Assert.Equal(1, shop.ContentId);

        // Vector AvoidedTreasureCount dominates when avoidTreasure == true
        var noTreasure = new NetherRouteEncounterVector { AvoidedTreasureCount = 0, NormalBattleCount = 0 };
        var oneTreasure = new NetherRouteEncounterVector { AvoidedTreasureCount = 1, RedRankFiveTreasureCount = 1 };
        Assert.True(noTreasure.CompareTo(oneTreasure, researchIncomplete: false, avoidTreasure: true) > 0);
        Assert.True(noTreasure.CompareTo(oneTreasure, researchIncomplete: false, avoidTreasure: false) < 0);

        // Reconcile: FreePlayStack Continue, in-place code level-up, OpaqueLotteryReward monotone Gold/Key, transform duplicate level-up
        NetherSnapshot beforeContinue = Nether2Snapshot(NetherSessionStatus.Sleep, floor: 10) with { FreePlayStack = 2, TicketCount = 1, MapId = 2, CurrentFloorId = 100 };
        NetherSnapshot afterContinue = beforeContinue with { FreePlayStack = 1, TicketCount = 1, MapId = 2, CurrentFloorId = 101 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(
            new NetherPlannedAction(NetherActionKind.Continue) { TicketCost = 1, ExpectedMapId = 2, ExpectedFloorId = 101, ExpectedSegmentFloorLevel = 10 },
            beforeContinue,
            afterContinue
        ));

        NetherCodeState lv1 = new(130024, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, MaxLevel = 3 };
        NetherCodeState lv2 = lv1 with { PossessionAmount = 2 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 130024, ReplaceCodeId = 0 },
            n2Snap with { Codes = [lv1], CodeHash = "b" },
            n2Snap with { Codes = [lv2], CodeHash = "a" }
        ));

        NetherSnapshot beforeLoot = n2Snap with { ErosionPoint = 10, NetherGold = 100, TreasureKeyCount = 0 };
        NetherSnapshot afterLoot = n2Snap with { ErosionPoint = 10, NetherGold = 150, TreasureKeyCount = 1 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 1,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1)],
            },
            beforeLoot,
            afterLoot
        ));

        NetherCodeState sacrifice = new(110002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(
            new NetherPlannedAction(NetherActionKind.TransformCode) { ReplaceCodeId = 110002 },
            n2Snap with { Codes = [lv1, sacrifice], CodeHash = "b" },
            n2Snap with { Codes = [lv2], CodeHash = "a" }
        ));
    }

    [Fact]
    public void Transition_snapshot_cache_preserves_nether2_fields()
    {
        var cache = new NetherTransitionSnapshotCache();
        NetherFloorNode node = new(100, 1, 0, NetherFloorNodeType.Battle) { NodeId = 100 };
        NetherSnapshot full = Nether2Snapshot(NetherSessionStatus.Play, floor: 1) with
        {
            CurrentFloorId = 100,
            CurrentNodeId = 100,
            MaxErosionPoint = 110,
            DifficultyLevel = 2,
            MaxClearedDifficultyLevel = 1,
            FreePlayStack = 3,
            LastCodeLotteRarityType = 10,
            RouletteSuccessCount = 1,
            AvailableDifficultyLevels = [1, 2, 3],
            DifficultyErosionBonus = 5,
            Characters = [new NetherCharacterState(1, 1000, IsActive: true)],
            Floors = [node],
        };
        cache.ObserveFullSnapshot(full);

        NetherRuntimeSnapshotResult composed = cache.TryCompose(
            new NetherAuthoritativeTransitionState
            {
                Status = NetherSessionStatus.Play,
                NetherId = 2,
                MapId = 2,
                CurrentFloorId = 100,
                FloorLevel = 1,
                FloorIndex = 0,
                MasterMaxFloorLevel = 30,
                AuthoritativeBossFloorLevels = [10, 20, 30],
                MaxErosionPoint = 120,
                FreePlayStack = 2,
                LastCodeLotteRarityType = 10,
                RouletteSuccessCount = 2,
            },
            requireFreshBattleCharacters: false
        );

        Assert.True(composed.IsSuccess, composed.Detail);
        Assert.Equal(NetherRunKind.Nether2, composed.Snapshot!.RunKind);
        Assert.Equal(2, composed.Snapshot.DifficultyLevel);
        Assert.Equal(1, composed.Snapshot.MaxClearedDifficultyLevel);
        Assert.Equal(120, composed.Snapshot.MaxErosionPoint);
        Assert.Equal(2, composed.Snapshot.FreePlayStack);
        Assert.Equal(10, composed.Snapshot.LastCodeLotteRarityType);
        Assert.Equal(2, composed.Snapshot.RouletteSuccessCount);
        Assert.Equal([1, 2, 3], composed.Snapshot.AvailableDifficultyLevels);
        Assert.Equal(5, composed.Snapshot.DifficultyErosionBonus);
    }

    [Fact]
    public void Code_policy_allows_in_place_upgrade_at_capacity_and_nether2_high_erosion_risk_codes()
    {
        NetherCodeState lv1 = new(130024, NetherCodeFamily.Safe, 1)
        {
            Category = NetherCodeCategory.Safe,
            Power = 100,
            PossessionAmount = 1,
            MaxLevel = 3,
        };
        NetherCodeCandidate upgrade = new(130024, NetherCodeFamily.Safe, 2)
        {
            Category = NetherCodeCategory.Safe,
            Power = 200,
            MaxLevel = 3,
        };
        var portfolio = new NetherCodePortfolio
        {
            CurrentCodes = [lv1],
            Capacity = 1,
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
        };
        NetherCodeDecision researchUpgrade = new NetherCodePolicy().Decide(
            portfolio,
            [upgrade],
            new NetherAutoClimbSettings
            {
                StrategyMode = NetherStrategyMode.Research,
                ResearchPrimaryFamily = NetherCodeFamily.Safe,
            },
            new NetherCodePolicyEvidence { RunKind = NetherRunKind.Nether2 }
        );
        Assert.Equal(NetherCodeDecisionKind.Select, researchUpgrade.Kind);
        Assert.Equal(130024, researchUpgrade.SelectedCodeId);
        Assert.Equal(0, researchUpgrade.RemoveCodeId);

        NetherCodeCandidate riskCode = new(140024, NetherCodeFamily.Risk, 1)
        {
            Category = NetherCodeCategory.Risk,
            Power = 200,
        };
        var riskEvidence = new NetherCodePolicyEvidence
        {
            RunKind = NetherRunKind.Nether2,
            ErosionHorizonKnown = true,
            ProjectedMinimumErosion = 100,
            ProjectedMaximumErosion = 150,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [140024] = new()
                {
                    IsKnown = true,
                    RiskRule = NetherCodeRiskRule.MinimumErosionSeventy,
                },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [140024] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, 10m, "risk"),
            },
        };
        NetherCodeDecision riskAllowed = new NetherCodePolicy().Decide(
            portfolio with { CurrentCodes = [], Capacity = 2 },
            [riskCode],
            new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200 },
            riskEvidence
        );
        Assert.Equal(NetherCodeDecisionKind.Select, riskAllowed.Kind);
        Assert.Equal(140024, riskAllowed.SelectedCodeId);

        NetherCodeDecision riskBlocked = new NetherCodePolicy().Decide(
            portfolio with { CurrentCodes = [], Capacity = 2 },
            [riskCode],
            new NetherAutoClimbSettings { Nether2MaxErosionLimit = 99 },
            riskEvidence
        );
        Assert.NotEqual(NetherCodeDecisionKind.Select, riskBlocked.Kind);
    }

    [Fact]
    public void Interactive_pre_entry_safety_resolves_map2_relation_events_when_extend_id_is_zero()
    {
        var input = new NetherInteractiveFloorPreEntrySafetyInput(
            FloorKind: NetherFloorNodeType.Treasure,
            FloorMasterId: 761,
            MapFloorRows: [new NetherFloorMasterBoundsRow(761, 5, 10)],
            EventRows:
            [
                new NetherFloorEventMasterRow(629, 761, 1, 999, 0, 0, 0),
                new NetherFloorEventMasterRow(715, 761, 1, 80002, 0, 0, 0),
            ],
            EventPartRows:
            [
                new NetherFloorEventPartMasterRow(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            ],
            CurrentErosion: 0,
            ActiveHpPermille: [1000],
            CurrentNetherGold: 0,
            CurrentTreasureKeys: 0,
            Settings: new NetherAutoClimbSettings { Nether2TreasureMode = NetherTreasureMode.Avoid }
        )
        {
            FloorExtendId = 0,
            EventRelationRows = [new NetherFloorEventRelationMasterRow(761, 715)],
        };
        NetherInteractiveFloorPreEntrySafetyResult result = new NetherInteractiveFloorPreEntrySafety().Evaluate(input);
        Assert.DoesNotContain("999", result.Detail, StringComparison.Ordinal);
    }

    private static NetherSnapshot Nether2Snapshot(NetherSessionStatus status, int floor) => new()
    {
        RunKind = NetherRunKind.Nether2,
        Status = status,
        NetherId = 2,
        MapId = 2,
        FloorLevel = floor,
        MasterMaxFloorLevel = 30,
        AuthoritativeBossFloorLevels = [10, 20, 30],
    };
}
