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
        NetherCodeEffect confirmed = Assert.Single(projection.ErosionEffects);
        Assert.Equal(130024, confirmed.CodeId);
        Assert.Equal(NetherCodeEffectKind.ErosionAdditionDown, confirmed.EffectKind);
        Assert.Equal(5, confirmed.Amount);
        NetherCodeEffect optionalCategory = Assert.Single(projection.OptionalCategoryErosionEffects);
        Assert.Equal(130001, optionalCategory.CodeId);
        Assert.Equal(NetherCodeEffectKind.ErosionAdditionDown, optionalCategory.EffectKind);
        Assert.Equal(5, optionalCategory.Amount);

        // Nether1 category skill 30000 remains a confirmed erosion effect.
        NetherActiveCodeErosionProjection nether1Projection = mapper.Map(
            possessions:
            [
                new NetherPossessionCodeErosionInput(30001, 1),
                new NetherPossessionCodeErosionInput(30002, 1),
                new NetherPossessionCodeErosionInput(30003, 1),
                new NetherPossessionCodeErosionInput(30004, 1),
                new NetherPossessionCodeErosionInput(30005, 1),
            ],
            masters:
            [
                new NetherCodeErosionMasterInput(30001, 1, 0, 0, 0) { NetherId = 1, Category = 3 },
                new NetherCodeErosionMasterInput(30002, 1, 0, 0, 0) { NetherId = 1, Category = 3 },
                new NetherCodeErosionMasterInput(30003, 1, 0, 0, 0) { NetherId = 1, Category = 3 },
                new NetherCodeErosionMasterInput(30004, 1, 0, 0, 0) { NetherId = 1, Category = 3 },
                new NetherCodeErosionMasterInput(30005, 1, 0, 0, 0) { NetherId = 1, Category = 3 },
            ],
            categorySkills:
            [
                new NetherCodeCategoryErosionMasterInput(30000, 1, 5, 3, 7, 5, 0, 0),
            ],
            activeNetherId: 1
        );
        Assert.True(nether1Projection.ErosionProjectionKnown, nether1Projection.Detail);
        NetherCodeEffect nether1Skill = Assert.Single(nether1Projection.ErosionEffects);
        Assert.Equal(30000, nether1Skill.CodeId);
        Assert.Equal(NetherCodeEffectKind.ErosionAdditionDown, nether1Skill.EffectKind);
        Assert.Equal(5, nether1Skill.Amount);
        Assert.Empty(nether1Projection.OptionalCategoryErosionEffects);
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

    [Fact]
    public void Cp1_checkpoint_uses_current_level_not_ability_level_for_saturation()
    {
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Research,
            ResearchPrimaryFamily = NetherCodeFamily.Safe,
            Nether2MaxDepth = 30,
        };
        NetherSnapshot sleepWithHighAbilityLv1 = Nether2Snapshot(NetherSessionStatus.Sleep, floor: 10) with
        {
            FreePlayStack = 1,
            AvailableDifficultyLevels = [1, 2],
            CodeCapacity = 1,
            // AbilityLevel = 4 (effect_parameter_2) while PossessionAmount = 1 (Lv.1 code) and MaxLevel = 4.
            Codes = [new NetherCodeState(130024, NetherCodeFamily.Safe, AbilityLevel: 4) { PossessionAmount = 1, MaxLevel = 4 }],
        };
        Assert.Equal(1, sleepWithHighAbilityLv1.Codes[0].CurrentLevel);
        Assert.Equal(NetherCheckpointDecisionKind.ContinueOneTicket, new NetherCheckpointPolicy().Decide(sleepWithHighAbilityLv1, settings).Kind);
    }

    [Fact]
    public void Cp1_transition_cache_does_not_leak_nether2_difficulty_fields_into_nether1()
    {
        var cache = new NetherTransitionSnapshotCache();
        NetherFloorNode node = new(100, 1, 0, NetherFloorNodeType.Battle) { NodeId = 100 };
        cache.ObserveFullSnapshot(Nether2Snapshot(NetherSessionStatus.Play, floor: 1) with
        {
            CurrentFloorId = 100,
            CurrentNodeId = 100,
            DifficultyLevel = 2,
            MaxClearedDifficultyLevel = 1,
            AvailableDifficultyLevels = [1, 2, 3],
            DifficultyErosionBonus = 5,
            Characters = [new NetherCharacterState(1, 1000, IsActive: true)],
            Floors = [node],
        });

        NetherRuntimeSnapshotResult n1 = cache.TryCompose(new NetherAuthoritativeTransitionState
        {
            Status = NetherSessionStatus.Play,
            NetherId = 2,
            MapId = 2,
            CurrentFloorId = 100,
            FloorLevel = 1,
            FloorIndex = 0,
            MasterMaxFloorLevel = 30,
            AuthoritativeBossFloorLevels = [10, 20, 30],
            RunKind = NetherRunKind.Nether1,
        }, requireFreshBattleCharacters: false);

        Assert.True(n1.IsSuccess, n1.Detail);
        Assert.Equal(NetherRunKind.Nether1, n1.Snapshot!.RunKind);
        Assert.Equal(0, n1.Snapshot.DifficultyLevel);
        Assert.Equal(0, n1.Snapshot.MaxClearedDifficultyLevel);
        Assert.Empty(n1.Snapshot.AvailableDifficultyLevels);
        Assert.Equal(0, n1.Snapshot.DifficultyErosionBonus);
    }

    [Fact]
    public void Cp1_forced_overflow_replaces_worst_chaos_debuff_and_reconciles_code_overflow_replace()
    {
        NetherCodeState mildChaos = new(115001, NetherCodeFamily.Rush, 1) { IsHappening = true, Power = -200, PossessionAmount = 1 };
        NetherCodeState worstChaos = new(115002, NetherCodeFamily.Impact, 1) { IsHappening = true, Power = -1000, PossessionAmount = 1 };
        var policy = new NetherCodePolicy();
        var evidence = new NetherCodePolicyEvidence
        {
            RunKind = NetherRunKind.Nether2,
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [115001] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, -20m, "atk-20"),
                [115002] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, -30m, "def-30"),
            },
        };
        long removeId = policy.DecideForcedOverflowReplacement(
            new NetherCodePortfolio { CurrentCodes = [mildChaos, worstChaos], Capacity = 1, IsMasterComplete = true, RunKind = NetherRunKind.Nether2 },
            excludeCodeId: 115099,
            new NetherAutoClimbSettings(),
            evidence
        );
        Assert.Equal(115002, removeId);

        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with { CodeCapacity = 1, Codes = [mildChaos, worstChaos], CodeHash = "before" };
        NetherSnapshot afterOk = before with { Codes = [mildChaos], CodeHash = "after" };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(
            new NetherPlannedAction(NetherActionKind.CodeOverflowReplace) { ReplaceCodeId = 115002 },
            before,
            afterOk
        ));
        NetherSnapshot afterLostBoth = before with { Codes = [], CodeHash = "after2" };
        Assert.Equal(NetherActionOutcome.Ambiguous, NetherActionReconcilePolicy.Evaluate(
            new NetherPlannedAction(NetherActionKind.CodeOverflowReplace) { ReplaceCodeId = 115002 },
            before,
            afterLostBoth
        ));
    }

    [Fact]
    public void Cp1_zero_value_upgrade_loses_to_strictly_better_replacement_at_capacity()
    {
        NetherCodeState ownedUpgradeable = new(110026, NetherCodeFamily.Rush, 1)
        {
            Category = NetherCodeCategory.Rush,
            Power = 100,
            PossessionAmount = 1,
            MaxLevel = 3,
        };
        NetherCodeState ownedWeak = new(110002, NetherCodeFamily.Rush, 1)
        {
            Category = NetherCodeCategory.Rush,
            Power = 100,
            PossessionAmount = 1,
            MaxLevel = 1,
        };
        NetherCodeCandidate upgrade = new(110026, NetherCodeFamily.Rush, 2) { Category = NetherCodeCategory.Rush, Power = 100, MaxLevel = 3 };
        NetherCodeCandidate strongNew = new(110010, NetherCodeFamily.Rush, 1) { Category = NetherCodeCategory.Rush, Power = 500, MaxLevel = 3 };

        var attackBuff = new NetherStrategyBuffType((int)NetherKnownBuffType.AttackUp1);
        var zeroVal = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.ErosionLinkedPayoff, 0m, "zero", attackBuff, NetherStrategyBuffParameterReferenceKind.RatePermille);
        var highVal = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.ErosionLinkedPayoff, 50m, "high", attackBuff, NetherStrategyBuffParameterReferenceKind.RatePermille);
        var survivalOk = new NetherSurvivalRepairEvidence(true, false, false, string.Empty);
        var positions = new Dictionary<long, NetherPartyPosition> { [1] = NetherPartyPosition.Back };
        var evidence = new NetherCodePolicyEvidence
        {
            RunKind = NetherRunKind.Nether2,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [110026] = new() { IsKnown = true },
                [110010] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [110026] = zeroVal,
                [110010] = highVal,
            },
            EquipmentMutationValuesByKey = new Dictionary<NetherCodeMutationKey, NetherCodeEquipmentMutationEvidence>
            {
                [new(110026, 0)] = new(110026, 0, new(Array.Empty<NetherNativeBuffWindow>(), Array.Empty<NetherNativeBuffWindow>(), 30), zeroVal)
                {
                    CombatTier = NetherEquipmentCombatTier.RearOrFullOffense,
                    Survival = survivalOk,
                    RecipientPositions = positions,
                    MechanismPortfolio = NetherMechanismPortfolioComparisonEvidence.Known(
                        [new(110026, zeroVal), new(110002, zeroVal)],
                        [new(110026, zeroVal), new(110002, zeroVal)]
                    ),
                },
                [new(110010, 110002)] = new(110010, 110002, new(Array.Empty<NetherNativeBuffWindow>(), Array.Empty<NetherNativeBuffWindow>(), 30), highVal)
                {
                    CombatTier = NetherEquipmentCombatTier.RearOrFullOffense,
                    Survival = survivalOk,
                    RecipientPositions = positions,
                    MechanismPortfolio = NetherMechanismPortfolioComparisonEvidence.Known(
                        [new(110026, zeroVal), new(110002, zeroVal)],
                        [new(110026, zeroVal), new(110010, highVal)]
                    ),
                },
            },
        };
        NetherCodeDecision decision = new NetherCodePolicy().Decide(
            new NetherCodePortfolio { CurrentCodes = [ownedUpgradeable, ownedWeak], Capacity = 2, IsMasterComplete = true, RunKind = NetherRunKind.Nether2 },
            [upgrade, strongNew],
            new NetherAutoClimbSettings(),
            evidence
        );
        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(110010, decision.SelectedCodeId);
        Assert.Equal(110002, decision.RemoveCodeId);
        Assert.Equal("native-retained-portfolio;mechanism-specific-value", decision.Detail);
    }

    [Fact]
    public void Cp1_enemy_side_buff_parameters_produce_distinct_negative_magnitudes()
    {
        NetherStrategyPartyMember member = new(1, 0, NetherPartyPosition.Forward, 1, NetherCrestIdentity.General, 1000, true, 1, 0);
        NetherStrategyNativeMechanic MakeEnemyBuff(long id, int value) => new(
            id,
            NetherCodeMasterEffectType.NetherAbility,
            Array.Empty<NetherStrategyTriggerEvidence>(),
            new NetherStrategyTargetEvidence(NetherStrategyTargetKind.Self)
            {
                ParametersKnown = true,
                RequiredBuffTypes = Array.Empty<NetherStrategyBuffType>(),
            }
        )
        {
            Scope = new NetherStrategyAbilityScopeEvidence(NetherStrategyAbilityScopeKind.EnemySide)
            {
                ParametersKnown = true,
                ElementTypeFlags = -1,
                ManaTypeFlags = -1,
                PartyPositionFlags = -1,
                UnionTypeFlags = -1,
                JobGroupFlags = -1,
                JobSpeciesFlags = -1,
            },
            AbilityEffect = new NetherStrategyAbilityEffectEvidence(NetherStrategyAbilityEffectKind.NativeCodeEffect)
            {
                ParametersKnown = true,
                BuffParameters =
                [
                    new NetherStrategyBuffParameterEvidence(
                        new NetherStrategyBuffType((int)NetherKnownBuffType.AttackUp1),
                        null,
                        new NetherStrategyBuffParameterReferenceEvidence(NetherStrategyBuffParameterReferenceKind.RatePermille, "native")
                        {
                            Value = value,
                            ValuesKnown = true,
                        }
                    ),
                ],
            },
        };

        NetherSnapshot snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with { Characters = [new NetherCharacterState(1, 1000, true)] };
        NetherStrategyEvidencePackage pkg = new()
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, snap.Fingerprint),
            Server = new NetherStrategyServerEvidence { RunKind = NetherRunKind.Nether2, NetherId = 2, MapId = 2 },
            Party = NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Known(new NetherStrategyPartyProfile([member])),
            NativeMechanics = NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Known(
                new NetherStrategyNativeMechanicsEvidence(Array.Empty<NetherStrategyNativeMechanic>())
            ),
        };
        NetherCodeCandidate c1 = new(115001, NetherCodeFamily.Rush, 1) { Category = NetherCodeCategory.Rush, Power = -1000, IsHappening = true };
        NetherCodeCandidate c2 = new(115002, NetherCodeFamily.Impact, 1) { Category = NetherCodeCategory.Impact, Power = -1000, IsHappening = true };
        NetherRuntimeCodePolicyEvidenceResult assembled = NetherCodePolicyEvidenceAssembler.Assemble(
            pkg,
            snap,
            [c1, c2],
            [MakeEnemyBuff(115001, 200), MakeEnemyBuff(115002, 300)],
            new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200 },
            routeEvidence: null
        );
        Assert.True(assembled.IsSuccess, assembled.Detail);
        Assert.Equal(-200m, assembled.Evidence!.MechanismValuesByCodeId[115001].Quantity.Value);
        Assert.Equal(-300m, assembled.Evidence.MechanismValuesByCodeId[115002].Quantity.Value);
    }

    [Fact]
    public void Cp1_transform_hard_exclusion_scopes_minimum_erosion_seventy_to_nether1_or_low_limit()
    {
        NetherCodeState risk = new(140024, NetherCodeFamily.Risk, 1) { Category = NetherCodeCategory.Risk, Power = 200, PossessionAmount = 1 };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [140024] = new() { IsKnown = true, RiskRule = NetherCodeRiskRule.MinimumErosionSeventy },
            },
        };
        NetherSnapshot n2 = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with { Codes = [risk] };
        NetherCodeTransformHardExclusionEvidence highLimit = NetherCodeTransformHardExclusionMapper.Map(n2, evidence, NetherRunKind.Nether2, 200);
        Assert.True(highLimit.IsKnown);
        Assert.Empty(highLimit.HardExcludedCodes);

        NetherCodeTransformHardExclusionEvidence lowLimit = NetherCodeTransformHardExclusionMapper.Map(n2, evidence, NetherRunKind.Nether2, 99);
        Assert.True(lowLimit.IsKnown);
        Assert.Single(lowLimit.HardExcludedCodes);
    }

    [Fact]
    public void Cp1_roulette_noop_without_strategy_evidence_forced_treasure_erosion_and_greed_altar_maxed()
    {
        var policy = new NetherEventPolicy();
        var n2Settings = new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200, Nether2TreasureMode = NetherTreasureMode.Avoid };
        NetherSnapshot snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with
        {
            NetherGold = 400,
            ErosionPoint = 10,
            Characters = [new NetherCharacterState(1, 500, IsActive: true)],
            CodeCapacity = 1,
            Codes = [new NetherCodeState(130024, NetherCodeFamily.Safe, 3) { PossessionAmount = 3, MaxLevel = 3 }],
        };

        // Roulette with strategyEvidence == null MUST pick NoOp (80002) over ToRoulette (80001).
        NetherEventDecision roulette = policy.DecideEvent(
            snap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ToRoulette, 0)]) { EventPartId = 80001 },
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.NoOp, 0)]) { EventPartId = 80002 },
            ],
            n2Settings
        );
        Assert.Equal(NetherEventDecisionKind.Select, roulette.Kind);
        Assert.Equal(2, roulette.OptionNumber);

        // Forced Treasure Avoid: -80% HP is lethal at 500 permille, +90% Erosion is safe under limit 200.
        NetherEventDecision treasure = policy.DecideTreasure(
            snap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.Damage, 800), new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1)]),
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.Erosion, 90), new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1)]),
            ],
            n2Settings
        );
        Assert.Equal(NetherEventDecisionKind.Select, treasure.Kind);
        Assert.Equal(2, treasure.OptionNumber);

        // GreedAltar when code capacity is full and all owned codes are maxed prefers NoOp (80013).
        NetherEventDecision greed = policy.DecideEvent(
            snap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.SubNetherGoldRatio, 500), new NetherEffect(NetherEffectKind.AbyssCodeOffer, 1)]) { EventPartId = 80012 },
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.NoOp, 0)]) { EventPartId = 80013 },
            ],
            n2Settings
        );
        Assert.Equal(NetherEventDecisionKind.Select, greed.Kind);
        Assert.Equal(2, greed.OptionNumber);
    }

    [Fact]
    public void Cp1_interactive_preentry_roulette_greedaltar_and_visible_mapper_preserve_nether2_gold_bag()
    {
        var rouletteInput = new NetherInteractiveFloorPreEntrySafetyInput(
            FloorKind: NetherFloorNodeType.Roulette,
            FloorMasterId: 750,
            MapFloorRows: [new NetherFloorMasterBoundsRow(750, 0, 10)],
            EventRows: [new NetherFloorEventMasterRow(638, 750, 1, 80001, 80002, 0, 0)],
            EventPartRows:
            [
                new NetherFloorEventPartMasterRow(80001, 15, 0, 0, 0, 0, 0, 0, 0, 0),
                new NetherFloorEventPartMasterRow(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            ],
            CurrentErosion: 10,
            ActiveHpPermille: [1000],
            CurrentNetherGold: 100,
            CurrentTreasureKeys: 0,
            Settings: new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200 }
        )
        {
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 10,
        };
        NetherInteractiveFloorPreEntrySafetyResult preEntry = new NetherInteractiveFloorPreEntrySafety().Evaluate(rouletteInput);
        Assert.NotEqual(NetherPauseReason.UnknownFloor, preEntry.PauseReason);
        Assert.NotEqual(NetherPauseReason.UnknownEffect, preEntry.PauseReason);

        var shopFloor = new NetherFloorNode(50, 3, 0, NetherFloorNodeType.Shop) { NodeId = 50, IsUnlocked = true };
        var shopContent = new NetherShopContent(1, 210421, 91, NetherRewardRarity.Gold, 300, true, 1, known: true)
        {
            CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
            RawContentType = 31,
            RawItemType = 91,
            RawRarity = NetherRewardRarity.Gold,
        };
        NetherStrategyVisibleEvidenceCaptureResult visible = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                Floors: [shopFloor],
                BattleRows: Array.Empty<NetherStrategyBattleMasterRow>(),
                TreasureRows: Array.Empty<NetherStrategyTreasureMasterRow>(),
                EventRows: Array.Empty<NetherFloorEventMasterRow>(),
                EventPartRows: Array.Empty<NetherFloorEventPartMasterRow>(),
                ItemRows: Array.Empty<NetherStrategyItemMasterRow>()
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long>(),
                ShopInventoryByNodeId = new Dictionary<long, NetherStrategyShopInventoryCapture>
                {
                    [50] = new(IsMaterialized: true, Contents: [shopContent], UnknownReason: string.Empty),
                },
            }
        );
        Assert.True(visible.IsSuccess, visible.Detail);
        NetherStrategyVisibleContentRow row = Assert.Single(visible.Evidence!.ContentRows);
        Assert.Equal(NetherCanonicalRewardTier.Nether2GoldBag, row.CanonicalRewardTier);
    }

    [Fact]
    public void Wtr1_build_hard_excluded_code_ids_scopes_min_erosion_seventy_and_skips_happening()
    {
        NetherStrategyNativeMechanic AboveSeventy(long id) => new(
            id,
            NetherCodeMasterEffectType.NetherAbility,
            [new NetherStrategyTriggerEvidence(NetherStrategyTriggerKind.AboveErosion)
            {
                Parameter1 = 70,
                ParametersKnown = true,
                ControlRelationships = new NetherStrategyTriggerControlEvidence { IsKnown = true },
            }],
            new NetherStrategyTargetEvidence(NetherStrategyTargetKind.Self)
            {
                ParametersKnown = true,
                RequiredBuffTypes = Array.Empty<NetherStrategyBuffType>(),
            }
        )
        {
            Scope = new NetherStrategyAbilityScopeEvidence(NetherStrategyAbilityScopeKind.PlayerSide) { ParametersKnown = true },
            AbilityEffect = new NetherStrategyAbilityEffectEvidence(NetherStrategyAbilityEffectKind.NativeCodeEffect) { ParametersKnown = true },
        };

        var normalRisk = new NetherCodeState(140024, NetherCodeFamily.Risk, 1) { Category = NetherCodeCategory.Risk, PossessionAmount = 1 };
        var happeningRisk = new NetherCodeState(115010, NetherCodeFamily.Risk, 1) { Category = NetherCodeCategory.Risk, PossessionAmount = 1, IsHappening = true };
        var mechanics = new NetherStrategyNativeMechanicsEvidence([AboveSeventy(140024), AboveSeventy(115010)]);

        NetherSnapshot n2Snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with { Codes = [normalRisk, happeningRisk] };
        var n2Pkg = new NetherStrategyEvidencePackage
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, n2Snap.Fingerprint),
            Server = new NetherStrategyServerEvidence { RunKind = NetherRunKind.Nether2, NetherId = 2, MapId = 2 },
            NativeMechanics = NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Known(mechanics),
        };
        var n2High = NetherCodePolicyEvidenceAssembler.Assemble(n2Pkg, n2Snap, [], [], new NetherAutoClimbSettings { Nether2MaxErosionLimit = 100 }, null);
        Assert.True(n2High.IsSuccess, n2High.Detail);
        Assert.Empty(n2High.Evidence!.HardExcludedCodeIds);

        var n2Low = NetherCodePolicyEvidenceAssembler.Assemble(n2Pkg, n2Snap, [], [], new NetherAutoClimbSettings { Nether2MaxErosionLimit = 99 }, null);
        Assert.True(n2Low.IsSuccess, n2Low.Detail);
        Assert.Equal([140024L], n2Low.Evidence!.HardExcludedCodeIds);

        NetherSnapshot n1Snap = n2Snap with { RunKind = NetherRunKind.Nether1, NetherId = 1, MapId = 1 };
        var n1Pkg = n2Pkg with
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, n1Snap.Fingerprint),
            Server = new NetherStrategyServerEvidence { RunKind = NetherRunKind.Nether1, NetherId = 1, MapId = 1 },
        };
        var n1Res = NetherCodePolicyEvidenceAssembler.Assemble(n1Pkg, n1Snap, [], [], new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200 }, null);
        Assert.True(n1Res.IsSuccess, n1Res.Detail);
        Assert.Equal([140024L], n1Res.Evidence!.HardExcludedCodeIds);
    }

    [Fact]
    public void Wtr1_category_threshold_delta_sums_possession_amount_on_upgrade_and_replacement()
    {
        NetherStrategyNativeMechanic SimpleMech(long id) => new(
            id,
            NetherCodeMasterEffectType.NetherAbility,
            Array.Empty<NetherStrategyTriggerEvidence>(),
            new NetherStrategyTargetEvidence(NetherStrategyTargetKind.Self)
            {
                ParametersKnown = true,
                RequiredBuffTypes = Array.Empty<NetherStrategyBuffType>(),
            }
        )
        {
            Scope = new NetherStrategyAbilityScopeEvidence(NetherStrategyAbilityScopeKind.PlayerSide) { ParametersKnown = true },
            AbilityEffect = new NetherStrategyAbilityEffectEvidence(NetherStrategyAbilityEffectKind.NativeCodeEffect)
            {
                ParametersKnown = true,
                BuffParameters =
                [
                    new NetherStrategyBuffParameterEvidence(
                        new NetherStrategyBuffType((int)NetherKnownBuffType.AttackUp1),
                        null,
                        new NetherStrategyBuffParameterReferenceEvidence(NetherStrategyBuffParameterReferenceKind.RatePermille, "native")
                        {
                            Value = 100,
                            ValuesKnown = true,
                        }
                    ),
                ],
            },
        };

        var skill = new NetherStrategyCategorySkill(9001, Counter: 3, NetherCodeFamily.Safe, 1, 0, 0, 0);
        var ownedSafeLv2 = new NetherCodeState(110001, NetherCodeFamily.Safe, 1) { Category = NetherCodeCategory.Safe, PossessionAmount = 2, MaxLevel = 5 };
        NetherSnapshot snapUpgrade = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with { Codes = [ownedSafeLv2], CodeCapacity = 2 };
        var pkgUpgrade = new NetherStrategyEvidencePackage
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, snapUpgrade.Fingerprint),
            Server = new NetherStrategyServerEvidence { RunKind = NetherRunKind.Nether2, NetherId = 2, MapId = 2 },
            Party = NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Known(
                new NetherStrategyPartyProfile([new NetherStrategyPartyMember(1, 0, NetherPartyPosition.Forward, 1, NetherCrestIdentity.General, 1000, true, 1, 0)])
            ),
            NativeMechanics = NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Known(
                new NetherStrategyNativeMechanicsEvidence([SimpleMech(110001)])
            ),
            OwnedCodes = NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Known(
                new NetherStrategyOwnedCodeEvidence([ownedSafeLv2], 2, 1) { CategorySkills = [skill] }
            ),
        };
        var upgradeCandidate = new NetherCodeCandidate(110001, NetherCodeFamily.Safe, 1) { Category = NetherCodeCategory.Safe };
        NetherRuntimeCodePolicyEvidenceResult upgradeRes = NetherCodePolicyEvidenceAssembler.Assemble(
            pkgUpgrade, snapUpgrade, [upgradeCandidate], [SimpleMech(110001)], new NetherAutoClimbSettings(), null
        );
        Assert.True(upgradeRes.IsSuccess, upgradeRes.Detail);
        Assert.Contains("category-threshold-native-effect-mechanic-unavailable:9001",
            upgradeRes.Evidence!.EquipmentMutationValuesByKey[new NetherCodeMutationKey(110001, 0)].MechanismValue.Detail);

        var ownedSafeLv3 = ownedSafeLv2 with { PossessionAmount = 3 };
        NetherSnapshot snapReplace = snapUpgrade with { Codes = [ownedSafeLv3], CodeCapacity = 1 };
        var pkgReplace = pkgUpgrade with
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, snapReplace.Fingerprint),
            OwnedCodes = NetherStrategyEvidenceComponent<NetherStrategyOwnedCodeEvidence>.Known(
                new NetherStrategyOwnedCodeEvidence([ownedSafeLv3], 1, 1) { CategorySkills = [skill] }
            ),
        };
        var otherSafe = new NetherCodeCandidate(110009, NetherCodeFamily.Safe, 1) { Category = NetherCodeCategory.Safe };
        NetherRuntimeCodePolicyEvidenceResult replaceRes = NetherCodePolicyEvidenceAssembler.Assemble(
            pkgReplace, snapReplace, [otherSafe], [SimpleMech(110009)], new NetherAutoClimbSettings(), null
        );
        Assert.True(replaceRes.IsSuccess, replaceRes.Detail);
        // Replacing Lv.3 Safe with Lv.1 Safe drops sum from 3 -> 1, crossing threshold 3.
        Assert.Contains("category-threshold-native-effect-mechanic-unavailable:9001",
            replaceRes.Evidence!.EquipmentMutationValuesByKey[new NetherCodeMutationKey(110009, 110001)].MechanismValue.Detail);
    }

    [Fact]
    public void Wtr1_shop_buy_reconciles_item_id_and_treasure_key_and_allows_nether2_committed_bag_on_floor10()
    {
        var itemBefore = Nether2Snapshot(NetherSessionStatus.Play, floor: 10) with
        {
            CurrentFloorId = 50,
            NetherGold = 500,
            AcquiredItems = [],
        };
        var itemAfter = itemBefore with
        {
            NetherGold = 200,
            AcquiredItems = [new NetherRewardItem(210422, 1)],
        };
        var itemAction = new NetherPlannedAction(NetherActionKind.SelectFloor)
        {
            FloorId = 50,
            FloorLevel = 10,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
            OwnedPopupKind = NetherRuntimePopupKind.Shop,
            OwnedPopupActionKind = NetherActionKind.BuyShopItem,
            ContentId = 782,
            ItemId = 210422,
            ContentAmount = 1,
            GoldCost = 300,
        };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(itemAction, itemBefore, itemAfter));

        var keyBefore = itemBefore with { TreasureKeyCount = 0 };
        var keyAfter = itemBefore with { NetherGold = 300, TreasureKeyCount = 1 };
        var keyAction = itemAction with { ContentId = 3, ItemId = 0, IsTreasureKey = true, GoldCost = 200 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(keyAction, keyBefore, keyAfter));

        var bagContent = new NetherShopContent(782, 210422, 91, NetherRewardRarity.Gold, 300, true, 1, known: true)
        {
            CanonicalRewardTier = NetherCanonicalRewardTier.Nether2GoldBag,
            RawContentType = 31,
            RawItemType = 91,
            RawRarity = NetherRewardRarity.Gold,
        };
        var commitment = new NetherShopProcurementCommitment
        {
            IsKnown = true,
            RequiresRankFiveBag = true,
            Objective = new NetherRankFiveTreasureIdentity(1, 1, 20),
            KeyContentId = 3,
            KeyCost = 200,
            BagContentId = 782,
            BagCost = 300,
        };
        NetherShopDecision bagDecision = new NetherEventPolicy().DecideShop(
            itemBefore,
            [bagContent],
            new NetherAutoClimbSettings { StrategyMode = NetherStrategyMode.Equipment, ShopMode = NetherShopMode.EquipmentBags },
            commitment
        );
        Assert.Equal(NetherShopDecisionKind.Buy, bagDecision.Kind);
        Assert.Equal(782, bagDecision.ContentId);
        Assert.Equal(210422, bagDecision.ItemId);
        Assert.False(bagDecision.IsTreasureKey);
    }

    [Fact]
    public void Wtr1_has_actual_recovery_value_uses_nether2_limit_and_treasure_avoid_rejects_multi_key()
    {
        var policy = new NetherEventPolicy();
        var n2Snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 12) with
        {
            ErosionPoint = 95,
            MaxErosionPoint = 95,
            Characters = [new NetherCharacterState(1, 1000, true)],
        };
        var n2Settings = new NetherAutoClimbSettings { Nether2MaxErosionLimit = 199 };
        NetherEventDecision recovery = policy.DecideEvent(
            n2Snap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ErosionHeal, 10)]),
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.Heal, 200)]),
            ],
            n2Settings
        );
        Assert.Equal(NetherEventDecisionKind.Select, recovery.Kind);
        Assert.Equal(1, recovery.OptionNumber);

        var treasureSnap = Nether2Snapshot(NetherSessionStatus.Play, floor: 12) with
        {
            TreasureKeyCount = 0,
            Characters = [new NetherCharacterState(1, 1000, true)],
        };
        NetherEventDecision avoid = policy.DecideTreasure(
            treasureSnap,
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.TreasureKeyUsed, 2)]),
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.Damage, 800), new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1)]),
            ],
            n2Settings
        );
        Assert.Equal(NetherEventDecisionKind.Select, avoid.Kind);
        Assert.Equal(2, avoid.OptionNumber);
    }

    [Fact]
    public void Wtr1_live_permille_treasure_hp_and_hp_paid_key_match_in_route_mapper_and_event_policy()
    {
        var treasureN1 = new NetherInteractiveOptionProjection(
            1, 0, -400,
            [new NetherEffect(NetherEffectKind.Damage, 400), new NetherEffect(NetherEffectKind.NetherGoldGain, 100)]
        ) { AllowsPartialActiveDeaths = true };
        var treasureN2 = new NetherInteractiveOptionProjection(
            1, 0, -800,
            [new NetherEffect(NetherEffectKind.Damage, 800), new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1)]
        ) { AllowsPartialActiveDeaths = true };
        var hpPaidKey = new NetherInteractiveOptionProjection(
            1, 0, -800,
            [new NetherEffect(NetherEffectKind.Damage, 800), new NetherEffect(NetherEffectKind.TreasureKeyGain, 1)]
        ) { AllowsPartialActiveDeaths = true };

        Assert.Equal(NetherRouteHpRule.TreasureGroupSurvival,
            NetherRouteHpRuleMapper.Map(NetherFloorNodeType.Treasure, [treasureN1], new NetherInteractiveWorstCaseProjection(0, -400)));
        Assert.Equal(NetherRouteHpRule.TreasureGroupSurvival,
            NetherRouteHpRuleMapper.Map(NetherFloorNodeType.Treasure, [treasureN2], new NetherInteractiveWorstCaseProjection(0, -800)));
        Assert.Equal(NetherRouteHpRule.HpPaidKeyGroupSurvival,
            NetherRouteHpRuleMapper.Map(NetherFloorNodeType.Event, [hpPaidKey], new NetherInteractiveWorstCaseProjection(0, -800)));

        var snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with
        {
            Characters = [new NetherCharacterState(1, 1000, true), new NetherCharacterState(2, 1000, true)],
        };
        var keyOption = new NetherEventOption(
            1,
            [new NetherEffect(NetherEffectKind.Damage, 800), new NetherEffect(NetherEffectKind.TreasureKeyGain, 1)]
        )
        {
            PartialDeathEligibility = new NetherInteractivePartialDeathEligibility(
                NetherInteractivePartialDeathObjectiveKind.HpPaidEventKeyForRank5Treasure,
                new NetherRankFiveTreasureIdentity(10, 100, 10203)
            )
            {
                IsKnown = true,
                ObjectiveReachable = true,
                ExactTreasureRank = 5,
                NoBetterAffordableCurrencyKeySource = true,
            },
        };
        NetherEventDecision keyDecision = new NetherEventPolicy().DecideEvent(
            snap,
            [keyOption],
            new NetherAutoClimbSettings { Nether2MaxErosionLimit = 200 }
        );
        Assert.True(keyDecision.Kind == NetherEventDecisionKind.Select, keyDecision.Detail);
        Assert.Equal(1, keyDecision.OptionNumber);
    }

    [Fact]
    public void Wtr1_coalesce_additive_scalar_effects_fixes_20232_and_50063_for_composer()
    {
        IReadOnlyList<NetherEffect> c20232 = NetherEventNativeMapping.CoalesceAdditiveScalarEffects(
            [new NetherEffect(NetherEffectKind.ErosionHeal, 40), new NetherEffect(NetherEffectKind.ErosionHeal, 40)]
        );
        NetherEffect e20232 = Assert.Single(c20232);
        Assert.Equal(NetherEffectKind.ErosionHeal, e20232.Kind);
        Assert.Equal(80, e20232.Amount);

        IReadOnlyList<NetherEffect> c50063 = NetherEventNativeMapping.CoalesceAdditiveScalarEffects(
            [new NetherEffect(NetherEffectKind.Heal, 400), new NetherEffect(NetherEffectKind.Heal, 400)]
        );
        NetherEffect e50063 = Assert.Single(c50063);
        Assert.Equal(NetherEffectKind.Heal, e50063.Kind);
        Assert.Equal(800, e50063.Amount);

        var parent = new NetherPlannedAction(NetherActionKind.SelectFloor)
        {
            FloorId = 10, FloorLevel = 2, FloorIndex = 0,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        var popup = new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Event, OwnerGeneration = 1, Sequence = 1 };
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(parent, popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption) { OptionNumber = 1, ExpectedEffects = c20232 }, out _));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(parent, popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption) { OptionNumber = 1, ExpectedEffects = c50063 }, out _));
    }

    [Fact]
    public void Wtr1_visible_mapper_prefers_event_relations_and_route_vector_classifies_roulette_greed_altar_with_conditions()
    {
        var floor = new NetherFloorNode(750, 3, 0, NetherFloorNodeType.Event) { NodeId = 750, IsUnlocked = true };
        var dummyDirect = new NetherFloorEventMasterRow(629, 750, 1, 90001, 0, 0, 0);
        var relationEvent = new NetherFloorEventMasterRow(715, 999, 1, 90002, 0, 0, 0);
        var parts = new[]
        {
            new NetherFloorEventPartMasterRow(90001, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            new NetherFloorEventPartMasterRow(90002, 0, 0, 0, 0, 0, 0, 0, 0, 0) { ConditionType = 2, ConditionParameter = 1 },
        };
        NetherStrategyVisibleEvidenceCaptureResult visible = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                Floors: [floor],
                BattleRows: [],
                TreasureRows: [],
                EventRows: [dummyDirect, relationEvent],
                EventPartRows: parts,
                ItemRows: []
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long>(),
                EventRelationRows = [new NetherFloorEventRelationMasterRow(750, 715)],
            }
        );
        Assert.True(visible.IsSuccess, visible.Detail);
        NetherStrategyVisibleContentRow evRow = Assert.Single(visible.Evidence!.ContentRows);
        Assert.Equal(715, evRow.EventId);
        Assert.Equal(2, evRow.EventOptions[0].ConditionType);
        Assert.Equal(1, evRow.EventOptions[0].ConditionParameter);

        var rouletteFloor = new NetherFloorNode(750, 3, 0, NetherFloorNodeType.Roulette) { NodeId = 750, IsUnlocked = true };
        var greedFloor = new NetherFloorNode(750, 3, 0, NetherFloorNodeType.GreedAltar) { NodeId = 750, IsUnlocked = true };
        var context = new NetherRouteSafetyContext
        {
            VisibleMap = new NetherStrategyVisibleMapEvidence([rouletteFloor, greedFloor], [evRow]),
        };
        var horizon = new NetherRouteHorizonSafetyEvaluation { IsEligible = true };
        NetherSnapshot snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 3);
        Assert.True(NetherRouteEncounterVectorPolicy.Build(snap, context, rouletteFloor, horizon).IsKnown);
        Assert.True(NetherRouteEncounterVectorPolicy.Build(snap, context, greedFloor, horizon).IsKnown);
    }

    [Fact]
    public void Wtr1_composer_and_reconciler_support_nether2_happening_dual_offer_overflow_roulette_and_gold_ratio_rounding()
    {
        var parent = new NetherPlannedAction(NetherActionKind.SelectFloor)
        {
            FloorId = 20, FloorLevel = 5, FloorIndex = 0,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };

        // (a) Erosion-100%+ Happening CodeOffer after Event.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Event, OwnerGeneration = 1, Sequence = 1 },
            new NetherPlannedAction(NetherActionKind.SelectEventOption) { OptionNumber = 1, ExpectedEffects = [new NetherEffect(NetherEffectKind.Erosion, 20)] },
            out NetherPlannedAction evErosion
        ));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent, evErosion,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeOffer, OwnerGeneration = 1, Sequence = 2 },
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 115001 },
            out NetherPlannedAction evHappening
        ));
        Assert.True(NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(evHappening));
        NetherSnapshot bA = Nether2Snapshot(NetherSessionStatus.Play, 5) with { CurrentFloorId = 20, ErosionPoint = 90, Codes = [] };
        NetherSnapshot aA = bA with { ErosionPoint = 110, Codes = [new NetherCodeState(115001, NetherCodeFamily.Risk, 1) { PossessionAmount = 1, IsHappening = true }] };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(evHappening, bA, aA));

        // (b) Dual CodeOffer (Normal + Happening).
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent, evHappening,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeOffer, OwnerGeneration = 1, Sequence = 3 },
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 110001 },
            out NetherPlannedAction dualOffer
        ));
        Assert.True(NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(dualOffer));
        NetherSnapshot aB = aA with
        {
            Codes =
            [
                new NetherCodeState(115001, NetherCodeFamily.Risk, 1) { PossessionAmount = 1, IsHappening = true },
                new NetherCodeState(110001, NetherCodeFamily.Safe, 1) { PossessionAmount = 1 },
            ],
        };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(dualOffer, bA, aB));

        // (c) CodeOverflowReplace + CodeOffer on one floor.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeOverflowReplace, OwnerGeneration = 2, Sequence = 1 },
            new NetherPlannedAction(NetherActionKind.CodeOverflowReplace) { CodeId = 110002, ReplaceCodeId = 110001 },
            out NetherPlannedAction overflow1
        ));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent, overflow1,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeOffer, OwnerGeneration = 2, Sequence = 2 },
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 110003 },
            out NetherPlannedAction overflowThenOffer
        ));
        Assert.True(NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(overflowThenOffer));
        NetherSnapshot bC = Nether2Snapshot(NetherSessionStatus.Play, 5) with
        {
            CurrentFloorId = 20, CodeCapacity = 2,
            Codes = [new NetherCodeState(110001, NetherCodeFamily.Safe, 1) { PossessionAmount = 1 }],
        };
        NetherSnapshot aC = bC with
        {
            Codes =
            [
                new NetherCodeState(110002, NetherCodeFamily.Safe, 1) { PossessionAmount = 1 },
                new NetherCodeState(110003, NetherCodeFamily.Rush, 1) { PossessionAmount = 1 },
            ],
        };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(overflowThenOffer, bC, aC));

        // (d) Roulette 80001 win (CodeOffer) + ContinueGambleRound Round 2 NoOp.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Event, OwnerGeneration = 3, Sequence = 1 },
            new NetherPlannedAction(NetherActionKind.SelectEventOption) { OptionNumber = 1, ExpectedEffects = [new NetherEffect(NetherEffectKind.ToRoulette, 1)] },
            out NetherPlannedAction r1
        ));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent, r1,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeOffer, OwnerGeneration = 3, Sequence = 2 },
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 110010 },
            out NetherPlannedAction r1Code
        ));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent, r1Code,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Event, OwnerGeneration = 3, Sequence = 3 },
            new NetherPlannedAction(NetherActionKind.SelectEventOption) { OptionNumber = 2, ExpectedEffects = [new NetherEffect(NetherEffectKind.NoOp, 0)] },
            out NetherPlannedAction r1CodeR2
        ));
        Assert.True(NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(r1CodeR2));
        NetherSnapshot bD = Nether2Snapshot(NetherSessionStatus.Play, 5) with { CurrentFloorId = 20, Codes = [] };
        NetherSnapshot aD = bD with { Codes = [new NetherCodeState(110010, NetherCodeFamily.Safe, 1) { PossessionAmount = 1 }] };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(r1CodeR2, bD, aD));

        // (e) Roulette 80021 win (+200 Gold) + Round 2 NoOp.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent, r1,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Event, OwnerGeneration = 3, Sequence = 2 },
            new NetherPlannedAction(NetherActionKind.SelectEventOption) { OptionNumber = 2, ExpectedEffects = [new NetherEffect(NetherEffectKind.NoOp, 0)] },
            out NetherPlannedAction r1GoldR2
        ));
        NetherSnapshot bE = Nether2Snapshot(NetherSessionStatus.Play, 5) with { CurrentFloorId = 20, NetherGold = 100 };
        NetherSnapshot aE = bE with { NetherGold = 300 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(r1GoldR2, bE, aE));

        // (f) SubNetherGoldRatio(500) odd-Gold ±1 tolerance (15 -> 7 or 8).
        var ratioAction = parent with
        {
            OwnedPopupKind = NetherRuntimePopupKind.Event,
            OwnedPopupActionKind = NetherActionKind.SelectEventOption,
            OptionNumber = 1,
            ExpectedEffects = [new NetherEffect(NetherEffectKind.SubNetherGoldRatio, 500)],
        };
        NetherSnapshot bF = Nether2Snapshot(NetherSessionStatus.Play, 5) with { CurrentFloorId = 20, NetherGold = 15 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(ratioAction, bF, bF with { NetherGold = 7 }));
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(ratioAction, bF, bF with { NetherGold = 8 }));
        Assert.Equal(NetherActionOutcome.Ambiguous, NetherActionReconcilePolicy.Evaluate(ratioAction, bF, bF with { NetherGold = 5 }));
    }

    [Fact]
    public void Nether2_research_mode_stays_active_across_audit_assembler_policy_and_event_binding_when_nether1_wallets_are_capped()
    {
        NetherAutoClimbSettings settings = new()
        {
            StrategyMode = NetherStrategyMode.Research,
            ResearchPrimaryFamily = NetherCodeFamily.Impact,
            ResearchSecondaryFamily = NetherCodeFamily.Safe,
            Nether2MaxDepth = 30,
            Nether2MaxErosionLimit = 99,
            Nether2TreasureMode = NetherTreasureMode.Avoid,
            CodeReloadReserve = 0,
        };
        NetherStrategyResearchFamilyState[] cappedNether1Wallets =
        [
            new(NetherCodeFamily.Rush, 25_000, 0, 0),
            new(NetherCodeFamily.Impact, 25_000, 0, 0),
            new(NetherCodeFamily.Safe, 25_000, 0, 0),
            new(NetherCodeFamily.Risk, 25_000, 0, 0),
        ];
        NetherSnapshot n2Snap = Nether2Snapshot(NetherSessionStatus.Play, floor: 5) with
        {
            CurrentFloorId = 714,
            CurrentNodeId = 2,
            ErosionPoint = 0,
            NetherGold = 95,
            Characters = [new NetherCharacterState(1, 1000, true)],
            CodeCapacity = 3,
            CodeReloadCount = 0,
            Codes = [new NetherCodeState(120001, NetherCodeFamily.Impact, 1) { PossessionAmount = 1, MaxLevel = 3 }],
        };
        var identity = new NetherStrategyEvidenceIdentity(1, 1, 1, n2Snap.Fingerprint);
        var researchComponent = NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Known(
            new NetherStrategyResearchEvidence(cappedNether1Wallets)
        );
        var partyComponent = NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Unknown("not-needed");
        var mechanicsComponent = NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Known(
            new NetherStrategyNativeMechanicsEvidence(Array.Empty<NetherStrategyNativeMechanic>())
        );

        // 1. NetherStrategyEvidenceAudit.Create keeps Nether2 Research Active despite >= 20,000 Nether1 wallets.
        NetherStrategyEvidenceAudit n2Audit = NetherStrategyEvidenceAuditFactory.Create(
            identity,
            evidenceVersion: 1,
            settings.StrategyMode,
            settings.ResearchPrimaryFamily,
            settings.ResearchSecondaryFamily,
            partyComponent,
            researchComponent,
            mechanicsComponent,
            NetherRunKind.Nether2
        );
        Assert.Equal(NetherResearchTargetState.Active, n2Audit.ResearchTargetState);
        Assert.Equal(NetherCodeFamily.Impact, n2Audit.ActiveResearchFamily);
        Assert.Equal("nether2-mileage-research", n2Audit.UnknownReason);
        Assert.True(NetherResearchObjectivePolicy.ToRouteIncomplete(n2Audit));

        // 1b. Nether1 with the same capped wallets still resolves Complete.
        NetherStrategyEvidenceAudit n1Audit = NetherStrategyEvidenceAuditFactory.Create(
            identity,
            evidenceVersion: 1,
            settings.StrategyMode,
            settings.ResearchPrimaryFamily,
            settings.ResearchSecondaryFamily,
            partyComponent,
            researchComponent,
            mechanicsComponent,
            NetherRunKind.Nether1
        );
        Assert.Equal(NetherResearchTargetState.Complete, n1Audit.ResearchTargetState);
        Assert.False(NetherResearchObjectivePolicy.ToRouteIncomplete(n1Audit));

        // 1c. Nether2 Research stays Active even when Nether1 research evidence is unavailable.
        NetherStrategyEvidenceAudit n2MissingResearchAudit = NetherStrategyEvidenceAuditFactory.Create(
            identity,
            evidenceVersion: 1,
            settings.StrategyMode,
            settings.ResearchPrimaryFamily,
            settings.ResearchSecondaryFamily,
            partyComponent,
            NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Unknown("missing-wallet"),
            mechanicsComponent,
            NetherRunKind.Nether2
        );
        Assert.Equal(NetherResearchTargetState.Active, n2MissingResearchAudit.ResearchTargetState);
        Assert.Equal(NetherCodeFamily.Impact, n2MissingResearchAudit.ActiveResearchFamily);

        // 2. NetherCodePolicyEvidenceAssembler.Assemble resolves ActiveResearchFamily = Impact on Nether2.
        var package = new NetherStrategyEvidencePackage
        {
            Identity = identity,
            EvidenceAudit = n2Audit,
            Server = new NetherStrategyServerEvidence { RunKind = NetherRunKind.Nether2, NetherId = 2, MapId = 2 },
            Research = researchComponent,
            NativeMechanics = mechanicsComponent,
        };
        NetherRuntimeCodePolicyEvidenceResult assembled = NetherCodePolicyEvidenceAssembler.Assemble(
            package,
            n2Snap,
            [],
            [],
            settings,
            routeEvidence: null
        );
        Assert.True(assembled.IsSuccess, assembled.Detail);
        Assert.Equal(NetherCodeFamily.Impact, assembled.Evidence!.ActiveResearchFamily);

        // 3. NetherCodePolicy.Decide keeps Research preference (Impact upgradeable owned candidate over Safe/Rush)
        // instead of falling into Equipment mode when Nether1 wallets are >= 20,000.
        var policy = new NetherCodePolicy();
        NetherCodeCandidate impactUpgrade = new(120001, NetherCodeFamily.Impact, 1) { Category = NetherCodeCategory.Impact, Power = 100 };
        NetherCodeCandidate rushHighPower = new(110001, NetherCodeFamily.Rush, 1) { Category = NetherCodeCategory.Rush, Power = 900 };
        var codeEvidence = new NetherCodePolicyEvidence
        {
            RunKind = NetherRunKind.Nether2,
            ActiveResearchFamily = NetherCodeFamily.Impact,
            Research = cappedNether1Wallets,
            ErosionHorizonKnown = true,
            ProjectedMinimumErosion = 0,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [120001] = new NetherCodeHardEligibilityEvidence { IsKnown = true },
                [110001] = new NetherCodeHardEligibilityEvidence { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [120001] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, 10m, "impact-upgrade"),
                [110001] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, 90m, "rush-high"),
            },
        };
        NetherCodeDecision decision = policy.Decide(
            new NetherCodePortfolio
            {
                CurrentCodes = n2Snap.Codes,
                Capacity = 3,
                ReloadCount = 0,
                IsMasterComplete = true,
                RunKind = NetherRunKind.Nether2,
            },
            [rushHighPower, impactUpgrade],
            settings,
            codeEvidence
        );
        Assert.True(decision.Kind == NetherCodeDecisionKind.Select, decision.PauseReason + ":" + decision.Detail);
        Assert.Equal(120001, decision.SelectedCodeId);

        // 4. NetherEventProductionEvidenceBinding preserves ResearchIncomplete = true on Nether2 despite capped wallets.
        NetherEventOption codeOfferOption = new(1, [new NetherEffect(NetherEffectKind.AbyssCodeOffer, 1)])
        {
            EventId = 542,
            EventPartId = 10001,
        };
        var popup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Event,
            Options = [codeOfferOption],
            RawFloorType = (int)NetherFloorNodeType.Event,
        };
        NetherRuntimePopupContext bound = NetherEventProductionEvidenceBinding.Bind(
            popup,
            package,
            interactive: null,
            settings
        );
        Assert.True(bound.Options[0].StrategyEvidence?.ResearchIncomplete);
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
