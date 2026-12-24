using System;
using System.Collections.Generic;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class Nether2FloorEntryErosionTests
{
    [Fact]
    public void Floor_entry_erosion_policy_bounds_nether2_and_keeps_nether1_exact()
    {
        // Nether1 never permits floor-entry erosion shift even with bonus/modifiers.
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether1, preFloorErosion: 20, difficultyErosionBonus: 0, activeAdditionModifierDelta: 0, observedEntryErosion: 20));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether1, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 25));

        // Nether2 with bonus=0 requires exact equality even if modifiers are present.
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 0, activeAdditionModifierDelta: 5, observedEntryErosion: 20));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 0, activeAdditionModifierDelta: 5, observedEntryErosion: 25));

        // Nether2 difficulty 1 (+5), no modifiers: [20, 25].
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 20));
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 25));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 26));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 19));

        // Nether2 with Safe ErosionAdditionDown (-5 code + -5 category skill = -10): [15, 25].
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: -10, observedEntryErosion: 15));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: -10, observedEntryErosion: 14));

        // Nether2 with Risk ErosionAdditionUp (+5): [20, 30].
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 5, observedEntryErosion: 30));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: 5, observedEntryErosion: 31));

        // Unknown / non-addition modifiers (null): only exact match allowed.
        Assert.True(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: null, observedEntryErosion: 20));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: 20, difficultyErosionBonus: 5, activeAdditionModifierDelta: null, observedEntryErosion: 25));

        // Negative or overflowing values fail closed.
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: -1, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 4));
        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2, preFloorErosion: int.MaxValue, difficultyErosionBonus: 5, activeAdditionModifierDelta: 0, observedEntryErosion: 100));

        // SumAdditionModifierDelta fails closed on Rate or unknown modifiers.
        Assert.True(Nether2FloorEntryErosionPolicy.TrySumAdditionModifierDelta(
            [
                new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: false),
                new NetherErosionModifier(NetherErosionOperation.Addition, 3, isIncrease: true),
            ],
            out int sum
        ));
        Assert.Equal(-2, sum);
        Assert.False(Nether2FloorEntryErosionPolicy.TrySumAdditionModifierDelta(
            [new NetherErosionModifier(NetherErosionOperation.Rate, 500, isIncrease: true)],
            out _
        ));
    }

    [Theory]
    [InlineData(20, 25, 0, -25)]
    [InlineData(40, 45, 15, -30)]
    public void Live_nether2_recovery_floor_entry_erosion_binds_dispatches_and_reconciles_applied(
        int beforeErosion,
        int popupEntryErosion,
        int afterErosion,
        int expectedDelta
    )
    {
        NetherAutoClimbSettings settings = Nether2Settings();
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 724, floorLevel: 4, erosion: beforeErosion);
        NetherSnapshot popupSnapshot = before with
        {
            Status = NetherSessionStatus.Wait,
            CurrentFloorId = 735,
            CurrentNodeId = 25769803780,
            FloorLevel = 5,
            FloorIndex = 3,
            ErosionPoint = popupEntryErosion,
            MaxErosionPoint = Math.Max(before.MaxErosionPoint, popupEntryErosion),
        };
        NetherSnapshot after = popupSnapshot with
        {
            Status = NetherSessionStatus.Play,
            ErosionPoint = afterErosion,
        };

        NetherEffect healErosion = new(NetherEffectKind.ErosionHeal, 30);
        NetherEventOption option1 = new(1, [healErosion])
        {
            EventId = 354,
            EventPartId = 402,
            FloorId = 735,
            NodeId = 25769803780,
            RequiresExactBinding = true,
        };
        NetherRuntimePopupContext rawPopup = new()
        {
            Kind = NetherRuntimePopupKind.Recovery,
            RawFloorType = (int)NetherFloorNodeType.Recovery,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 4,
            Sequence = 5,
            FloorId = 735,
            NodeId = 25769803780,
            Options = [option1],
        };

        NetherRuntimePopupContext boundPopup = NetherEventProductionEvidenceBinding.Bind(
            rawPopup,
            BuildStrategyPackage(before, 735, 25769803780, 354, 402, 1, healErosion, settings),
            BuildInteractivePreEntry(before, NetherFloorNodeType.Recovery, 735, 25769803780, 354, 402, 1, healErosion, settings),
            settings,
            EmptyCodeErosion(),
            liveErosionPoint: popupEntryErosion,
            liveMaxErosionPoint: popupSnapshot.MaxErosionPoint
        );

        NetherEventCommitment commitment = Assert.Single(boundPopup.ExpectedEventCommitments).Value;
        Assert.Equal(afterErosion, commitment.ProjectedErosion);

        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot,
            boundPopup,
            settings,
            EmptyCodeErosion()
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);
        Assert.Equal(popupEntryErosion, dispatch.Action.PreStageErosionPoint);
        Assert.Equal(0, dispatch.Action.ActiveErosionAdditionModifierDelta);
        Assert.Equal(expectedDelta, dispatch.Action.ExpectedErosionDelta);
        Assert.Equal(afterErosion, dispatch.Action.ProjectedErosion);

        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 735,
            FloorLevel = 5,
            FloorIndex = 3,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            boundPopup,
            dispatch.Action,
            out NetherPlannedAction composed
        ));
        Assert.Equal(popupEntryErosion, composed.PreStageErosionPoint);

        Assert.Equal(
            NetherActionOutcome.Applied,
            NetherActionReconcilePolicy.Evaluate(composed, before, after)
        );
    }

    [Fact]
    public void Nether2_neutral_event_with_floor_entry_erosion_binds_and_reconciles_applied_while_out_of_bounds_and_nether1_fail_closed()
    {
        NetherAutoClimbSettings settings = Nether2Settings();
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 724, floorLevel: 4, erosion: 40);
        NetherSnapshot popupSnapshot = before with
        {
            Status = NetherSessionStatus.Wait,
            CurrentFloorId = 740,
            CurrentNodeId = 9001,
            FloorLevel = 5,
            FloorIndex = 1,
            ErosionPoint = 45,
            MaxErosionPoint = 45,
        };
        NetherSnapshot after = popupSnapshot with { Status = NetherSessionStatus.Play };

        NetherEffect gainGold = new(NetherEffectKind.NetherGoldGain, 50);
        NetherEventOption option = new(1, [gainGold])
        {
            EventId = 600,
            EventPartId = 601,
            FloorId = 740,
            NodeId = 9001,
            RequiresExactBinding = true,
        };
        NetherRuntimePopupContext rawPopup = new()
        {
            Kind = NetherRuntimePopupKind.Event,
            RawFloorType = (int)NetherFloorNodeType.Event,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 2,
            Sequence = 1,
            FloorId = 740,
            NodeId = 9001,
            Options = [option],
        };

        NetherStrategyEvidencePackage pkg = BuildStrategyPackage(before, 740, 9001, 600, 601, 1, gainGold, settings);
        NetherRuntimeInteractivePreEntryInputsResult interactive =
            BuildInteractivePreEntry(before, NetherFloorNodeType.Event, 740, 9001, 600, 601, 1, gainGold, settings);

        // Valid Nether2 floor-entry (+5 -> 45): binds, dispatches, and reconciles cleanly.
        NetherRuntimePopupContext bound = NetherEventProductionEvidenceBinding.Bind(
            rawPopup, pkg, interactive, settings, EmptyCodeErosion(), liveErosionPoint: 45, liveMaxErosionPoint: 45);
        Assert.Equal(45, Assert.Single(bound.ExpectedEventCommitments).Value.ProjectedErosion);

        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot, bound, settings, EmptyCodeErosion());
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);

        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 740,
            FloorLevel = 5,
            FloorIndex = 1,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(parent, parent, bound, dispatch.Action, out NetherPlannedAction composed));
        Assert.Equal(
            NetherActionOutcome.Applied,
            NetherActionReconcilePolicy.Evaluate(composed, before, after with { NetherGold = before.NetherGold + 50 })
        );

        // Out-of-bounds live popup erosion (60 > 40 + 5) fails closed with empty commitments -> StaleEventCommitment.
        NetherRuntimePopupContext badBounds = NetherEventProductionEvidenceBinding.Bind(
            rawPopup, pkg, interactive, settings, EmptyCodeErosion(), liveErosionPoint: 60, liveMaxErosionPoint: 60);
        Assert.Empty(badBounds.ExpectedEventCommitments);
        NetherPopupDispatchDecision badDispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot with { ErosionPoint = 60 }, badBounds, settings, EmptyCodeErosion());
        Assert.Equal(NetherPopupDispatchKind.Pause, badDispatch.Kind);
        Assert.Equal(NetherPauseReason.StaleEventCommitment, badDispatch.PauseReason);

        // Nether1 rejects any live popup erosion shift (45 != 40) with empty commitments.
        NetherSnapshot n1Before = before with { RunKind = NetherRunKind.Nether1, DifficultyLevel = 0, DifficultyErosionBonus = 0 };
        NetherAutoClimbSettings n1Settings = new() { StrategyMode = NetherStrategyMode.Equipment };
        NetherRuntimePopupContext n1Bound = NetherEventProductionEvidenceBinding.Bind(
            rawPopup,
            BuildStrategyPackage(n1Before, 740, 9001, 600, 601, 1, gainGold, n1Settings),
            BuildInteractivePreEntry(n1Before, NetherFloorNodeType.Event, 740, 9001, 600, 601, 1, gainGold, n1Settings),
            n1Settings,
            EmptyCodeErosion(),
            liveErosionPoint: 45,
            liveMaxErosionPoint: 45
        );
        Assert.Empty(n1Bound.ExpectedEventCommitments);
    }

    [Fact]
    public void Reconcile_fail_closes_out_of_bounds_entry_wrong_after_nether1_shift_and_standalone_wait_shift()
    {
        NetherSnapshot n2Before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 724, floorLevel: 4, erosion: 20);
        NetherSnapshot n2After = n2Before with { CurrentFloorId = 735, FloorLevel = 5, ErosionPoint = 0 };
        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 735,
            FloorLevel = 5,
            FloorIndex = 3,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        NetherRuntimePopupContext popup = new()
        {
            Kind = NetherRuntimePopupKind.Recovery,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 1,
            Sequence = 1,
        };

        // 1. Nether2 entry erosion outside [20, 25] (35) fails closed as Ambiguous.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 1,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.ErosionHeal, 30)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = -30,
                PreStageErosionPoint = 35,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 5,
            },
            out NetherPlannedAction outOfBounds
        ));
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(outOfBounds, n2Before, n2After with { ErosionPoint = 5 })
        );

        // 2. Valid Nether2 entry erosion (25), but wrong post-popup erosion (5 != 0) fails closed.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 1,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.ErosionHeal, 30)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = -25,
                PreStageErosionPoint = 25,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 0,
            },
            out NetherPlannedAction validEntry
        ));
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(validEntry, n2Before, n2After with { ErosionPoint = 5 })
        );

        // 3. Nether1 owned stage with PreStageErosionPoint != before.ErosionPoint fails closed.
        NetherSnapshot n1Before = n2Before with { RunKind = NetherRunKind.Nether1, DifficultyLevel = 0, DifficultyErosionBonus = 0 };
        NetherSnapshot n1After = n2After with { RunKind = NetherRunKind.Nether1, DifficultyLevel = 0, DifficultyErosionBonus = 0 };
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(validEntry, n1Before, n1After)
        );

        // 4. Standalone SelectEventOption (already on Wait, not under SelectFloor) never allows entry shift.
        NetherPlannedAction standalone = new(NetherActionKind.SelectEventOption)
        {
            OptionNumber = 1,
            ExpectedEffects = [new NetherEffect(NetherEffectKind.ErosionHeal, 30)],
            HasExpectedErosionDelta = true,
            ExpectedErosionDelta = -25,
            PreStageErosionPoint = 25,
            ActiveErosionAdditionModifierDelta = 0,
            ProjectedErosion = 0,
        };
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(
                standalone,
                n2Before with { Status = NetherSessionStatus.Wait },
                n2After
            )
        );
    }

    [Fact]
    public void Reconcile_multi_stage_nether2_roulette_applies_floor_entry_erosion_once_and_checks_stage_continuity()
    {
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 724, floorLevel: 4, erosion: 20);
        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 745,
            FloorLevel = 5,
            FloorIndex = 2,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        NetherRuntimePopupContext round1Popup = new()
        {
            Kind = NetherRuntimePopupKind.Event,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 3,
            Sequence = 1,
        };
        NetherRuntimePopupContext round2Popup = round1Popup with { Sequence = 2 };

        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            round1Popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 1,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.ToRoulette, 1)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = 0,
                PreStageErosionPoint = 25,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 25,
            },
            out NetherPlannedAction afterRound1
        ));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            afterRound1,
            round2Popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 2,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.Erosion, 10)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = 10,
                PreStageErosionPoint = 25,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 35,
            },
            out NetherPlannedAction afterRound2
        ));

        NetherSnapshot after = before with { CurrentFloorId = 745, FloorLevel = 5, ErosionPoint = 35 };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(afterRound2, before, after));

        // Unexplained erosion jump between round 1 (Projected=25) and round 2 (Pre=30) fails closed.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            afterRound1,
            round2Popup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 2,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.Erosion, 10)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = 10,
                PreStageErosionPoint = 30,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 40,
            },
            out NetherPlannedAction discontinuous
        ));
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(discontinuous, before, after with { ErosionPoint = 40 })
        );
    }

    [Fact]
    public void Route_safety_coordinator_includes_nether2_difficulty_erosion_bonus_on_interactive_shop_floor()
    {
        var coordinator = new NetherRouteSafetyProductionCoordinator();
        var current = new NetherFloorNode(1, 0, 0, NetherFloorNodeType.Battle) { NodeId = 1 };
        var shop = new NetherFloorNode(10, 1, 0, NetherFloorNodeType.Shop)
        {
            NodeId = 10,
            IsUnlocked = true,
            PreviousFloorIds = [1L],
        };
        var boss = new NetherFloorNode(30, 2, 0, NetherFloorNodeType.Boss)
        {
            NodeId = 30,
            PreviousFloorIds = [10L],
        };
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 250);

        NetherProductionRouteSafetyPlan PlanAt(int erosion)
        {
            NetherSnapshot snapshot = Nether2Snapshot(NetherSessionStatus.Play, floorId: 1, floorLevel: 0, erosion: erosion) with
            {
                CurrentNodeId = 1,
                MasterMaxFloorLevel = 2,
                AuthoritativeBossFloorLevels = [2],
                Floors = [current, shop, boss],
            };
            var shopInput = new NetherInteractiveFloorPreEntrySafetyInput(
                NetherFloorNodeType.Shop,
                FloorMasterId: 10,
                MapFloorRows: [new NetherFloorMasterBoundsRow(10, 0, 999)],
                EventRows: Array.Empty<NetherFloorEventMasterRow>(),
                EventPartRows: Array.Empty<NetherFloorEventPartMasterRow>(),
                CurrentErosion: erosion,
                ActiveHpPermille: [1000],
                CurrentNetherGold: snapshot.NetherGold,
                CurrentTreasureKeys: snapshot.TreasureKeyCount,
                Settings: settings
            )
            {
                FloorNodeId = 10,
                CanCloseShop = true,
                RunKind = NetherRunKind.Nether2,
                MaxErosionPoint = erosion,
                DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
            };
            var interactive = new NetherRuntimeInteractivePreEntryInputsResult
            {
                IsSuccess = true,
                SnapshotFingerprint = snapshot.Fingerprint,
                ByFloorNodeId = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [10] = new NetherRuntimeInteractivePreEntryCaptureResult
                    {
                        IsCaptured = true,
                        Input = shopInput,
                        Safety = NetherInteractiveFloorPreEntrySafetyResult.SafeNeutral(),
                    },
                },
            };
            var runtime = new NetherRuntimeRouteSafetyData
            {
                FloorBoundsByFloorId = new Dictionary<long, NetherFloorMasterBounds>
                {
                    [1] = new(1, 0, 999, true, string.Empty),
                    [10] = new(10, 0, 999, true, string.Empty),
                    [30] = new(30, 0, 999, true, string.Empty),
                },
                ActivePartyHp = new NetherActivePartyHpSafety(true, 1000, string.Empty)
                {
                    LivingMembers = [new NetherActiveLivingMemberHp(1, 1000)],
                },
                ActiveCodeErosion = EmptyCodeErosion(),
            };
            return coordinator.Plan(snapshot, effectiveMaximumDepth: 30, settings, runtime, interactive);
        }

        // At erosion 248 + 5 difficulty entry bonus = 253 > 250 limit -> blocked before entering Shop.
        NetherProductionRouteSafetyPlan blockedAtShop = PlanAt(248);
        Assert.False(blockedAtShop.Context.HardSafeByFloorId[10]);

        // At erosion 238: Shop (+5 -> 243) + Boss (+10 -> 253 > 250) -> blocked by horizon lookahead.
        NetherProductionRouteSafetyPlan blockedAtBoss = PlanAt(238);
        Assert.False(blockedAtBoss.Context.HardSafeByFloorId[10]);

        // At erosion 235: Shop (+5 -> 240) + Boss (+10 -> 250 <= 250) -> Shop is safe and carries +5 delta.
        NetherProductionRouteSafetyPlan allowed = PlanAt(235);
        Assert.True(allowed.Context.HardSafeByFloorId[10], allowed.Context.DiagnosticDetail(10));
        Assert.Equal(5, allowed.Context.ProjectedErosionDeltaByFloorId[10]);
    }

    [Fact]
    public void Transaction_composer_allows_happening_code_offer_when_nether2_floor_entry_reaches_100_and_rejects_below_100()
    {
        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 735,
            FloorLevel = 5,
            FloorIndex = 3,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        NetherRuntimePopupContext recoveryPopup = new()
        {
            Kind = NetherRuntimePopupKind.Recovery,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 5,
            Sequence = 1,
        };
        NetherRuntimePopupContext happeningOfferPopup = new()
        {
            Kind = NetherRuntimePopupKind.CodeOffer,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 5,
            Sequence = 2,
        };

        // PreStageErosionPoint == 100 (95 + 5 floor entry crossed 100% peak before Purification):
        // appending the resulting Happening CodeOffer succeeds and completes cleanly.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            recoveryPopup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 1,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.ErosionHeal, 30)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = -30,
                PreStageErosionPoint = 100,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 70,
            },
            out NetherPlannedAction afterRecovery100
        ));
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            afterRecovery100,
            happeningOfferPopup,
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 115001 },
            out NetherPlannedAction withHappeningOffer
        ));
        Assert.True(NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(withHappeningOffer));

        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 724, floorLevel: 4, erosion: 95);
        NetherSnapshot after = before with
        {
            CurrentFloorId = 735,
            FloorLevel = 5,
            ErosionPoint = 70,
            MaxErosionPoint = 100,
            Codes = [new NetherCodeState(115001, NetherCodeFamily.Risk, 1) { PossessionAmount = 1, IsHappening = true }],
        };
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(withHappeningOffer, before, after));

        // PreStageErosionPoint == 95 (< 100) on a non-Erosion Recovery still rejects unexpected CodeOffer.
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            recoveryPopup,
            new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                OptionNumber = 1,
                ExpectedEffects = [new NetherEffect(NetherEffectKind.ErosionHeal, 30)],
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = -30,
                PreStageErosionPoint = 95,
                ActiveErosionAdditionModifierDelta = 0,
                ProjectedErosion = 65,
            },
            out NetherPlannedAction afterRecovery95
        ));
        Assert.False(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            afterRecovery95,
            happeningOfferPopup,
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 115001 },
            out _
        ));
    }

    [Fact]
    public void Route_safety_blocks_recovery_when_floor_entry_breaches_limit_and_handles_130024_140024_conservatively()
    {
        var coordinator = new NetherRouteSafetyProductionCoordinator();
        var current = new NetherFloorNode(1, 0, 0, NetherFloorNodeType.Battle) { NodeId = 1 };
        var boss = new NetherFloorNode(30, 2, 0, NetherFloorNodeType.Boss) { NodeId = 30, PreviousFloorIds = [10L] };
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 99);

        NetherProductionRouteSafetyPlan PlanInteractive(
            NetherFloorNodeType kind,
            int erosion,
            NetherEffect? eventEffect,
            IReadOnlyList<NetherCodeEffect> codeEffects,
            IReadOnlyList<NetherCodeEffect>? optionalCategoryEffects = null
        )
        {
            var node = new NetherFloorNode(10, 1, 0, kind)
            {
                NodeId = 10,
                IsUnlocked = true,
                PreviousFloorIds = [1L],
            };
            NetherSnapshot snapshot = Nether2Snapshot(NetherSessionStatus.Play, floorId: 1, floorLevel: 0, erosion: erosion) with
            {
                CurrentNodeId = 1,
                MasterMaxFloorLevel = 2,
                AuthoritativeBossFloorLevels = [2],
                Floors = [current, node, boss],
            };
            NetherInteractiveFloorPreEntrySafetyInput input = new(
                kind,
                FloorMasterId: 10,
                MapFloorRows: [new NetherFloorMasterBoundsRow(10, 0, 999)],
                EventRows: eventEffect == null ? Array.Empty<NetherFloorEventMasterRow>() : [new NetherFloorEventMasterRow(354, 10, 1, 402, 0, 0, 0)],
                EventPartRows: eventEffect == null ? Array.Empty<NetherFloorEventPartMasterRow>() : [new NetherFloorEventPartMasterRow(402, (int)eventEffect.Kind, eventEffect.Amount, 0, 0, 0, 0, 0, 0, 0)],
                CurrentErosion: erosion,
                ActiveHpPermille: [1000],
                CurrentNetherGold: snapshot.NetherGold,
                CurrentTreasureKeys: snapshot.TreasureKeyCount,
                Settings: settings
            )
            {
                FloorNodeId = 10,
                FloorExtendId = eventEffect == null ? 0 : 354,
                CanCloseShop = true,
                RunKind = NetherRunKind.Nether2,
                MaxErosionPoint = erosion,
                DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
            };
            NetherInteractiveFloorPreEntrySafetyResult safety = new NetherInteractiveFloorPreEntrySafety().Evaluate(input);
            var interactive = new NetherRuntimeInteractivePreEntryInputsResult
            {
                IsSuccess = true,
                SnapshotFingerprint = snapshot.Fingerprint,
                ByFloorNodeId = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [10] = new NetherRuntimeInteractivePreEntryCaptureResult
                    {
                        IsCaptured = true,
                        Input = input,
                        Safety = safety,
                    },
                },
            };
            var runtime = new NetherRuntimeRouteSafetyData
            {
                FloorBoundsByFloorId = new Dictionary<long, NetherFloorMasterBounds>
                {
                    [1] = new(1, 0, 999, true, string.Empty),
                    [10] = new(10, 0, 999, true, string.Empty),
                    [30] = new(30, 0, 999, true, string.Empty),
                },
                ActivePartyHp = new NetherActivePartyHpSafety(true, 1000, string.Empty)
                {
                    LivingMembers = [new NetherActiveLivingMemberHp(1, 1000)],
                },
                ActiveCodeErosion = new NetherActiveCodeErosionProjection
                {
                    ErosionProjectionKnown = true,
                    CodeHash = codeEffects.Count == 0 && (optionalCategoryEffects?.Count ?? 0) == 0
                        ? "nether-codes:none"
                        : "nether-codes:mod",
                    ErosionEffects = codeEffects,
                    OptionalCategoryErosionEffects = optionalCategoryEffects ?? Array.Empty<NetherCodeEffect>(),
                },
            };
            return coordinator.Plan(snapshot, effectiveMaximumDepth: 30, settings, runtime, interactive);
        }

        // 1. Recovery at erosion=95, bonus=5, limit=99: entry hits 100 > 99 BEFORE Purification -> blocked.
        NetherProductionRouteSafetyPlan recoveryBlocked = PlanInteractive(
            NetherFloorNodeType.Recovery, erosion: 95, new NetherEffect(NetherEffectKind.ErosionHeal, 30), Array.Empty<NetherCodeEffect>());
        Assert.False(recoveryBlocked.Context.HardSafeByFloorId[10]);

        // 2. Recovery at erosion=20, bonus=5, limit=99: 20 -> 25 -> 0 -> exact net delta -20 (zero +5 distortion).
        NetherProductionRouteSafetyPlan recovery20 = PlanInteractive(
            NetherFloorNodeType.Recovery, erosion: 20, new NetherEffect(NetherEffectKind.ErosionHeal, 30), Array.Empty<NetherCodeEffect>());
        Assert.True(recovery20.Context.HardSafeByFloorId[10], recovery20.Context.DiagnosticDetail(10));
        Assert.Equal(-20, recovery20.Context.ProjectedErosionDeltaByFloorId[10]);

        // 3. 130024 (-5) at erosion=95, bonus=5, limit=99: Shop & NoOp Event BOTH blocked (raw entry 100 > 99).
        NetherCodeEffect[] down5 = [new NetherCodeEffect(130024, NetherCodeEffectKind.ErosionAdditionDown, 5)];
        Assert.False(PlanInteractive(NetherFloorNodeType.Shop, erosion: 95, eventEffect: null, down5).Context.HardSafeByFloorId[10]);
        Assert.False(PlanInteractive(NetherFloorNodeType.Event, erosion: 95, new NetherEffect(NetherEffectKind.NoOp, 0), down5).Context.HardSafeByFloorId[10]);

        // 4. 140024 (+5) at erosion=79, bonus=5, limit=99 on Event Erosion:+10:
        //    entry max = 79 + 10 = 89; option = 89 + 15 = 104 > 99 -> blocked before entering (matches BuildCommitments).
        NetherCodeEffect[] up5 = [new NetherCodeEffect(140024, NetherCodeEffectKind.ErosionAdditionUp, 5)];
        Assert.False(PlanInteractive(NetherFloorNodeType.Event, erosion: 79, new NetherEffect(NetherEffectKind.Erosion, 10), up5).Context.HardSafeByFloorId[10]);

        //    At erosion=55: entry max = 65; option = 65 + 15 = 80; Boss (+10 + 5 = 15) = 95 <= 99 -> safe, delta +25.
        NetherProductionRouteSafetyPlan up5Allowed = PlanInteractive(
            NetherFloorNodeType.Event, erosion: 55, new NetherEffect(NetherEffectKind.Erosion, 10), up5);
        Assert.True(up5Allowed.Context.HardSafeByFloorId[10], up5Allowed.Context.DiagnosticDetail(10));
        Assert.Equal(25, up5Allowed.Context.ProjectedErosionDeltaByFloorId[10]);

        // 5. Optional Nether2 category skill 130001 (-5) MUST stay conservative in route safety:
        //    - Recovery at erosion=95 still blocked (maxEntry = 100 > 99).
        //    - Event Erosion:+10 at erosion=85 still blocked (85 + 5 + 10 = 100 > 99, never assuming -5).
        //    - Recovery at erosion=40 projects worst-case net delta -25 (40 -> 45 -> 15, matching live server).
        NetherCodeEffect[] optionalDown5 = [new NetherCodeEffect(130001, NetherCodeEffectKind.ErosionAdditionDown, 5)];
        Assert.False(PlanInteractive(
            NetherFloorNodeType.Recovery, erosion: 95, new NetherEffect(NetherEffectKind.ErosionHeal, 30), Array.Empty<NetherCodeEffect>(), optionalDown5
        ).Context.HardSafeByFloorId[10]);
        Assert.False(PlanInteractive(
            NetherFloorNodeType.Event, erosion: 85, new NetherEffect(NetherEffectKind.Erosion, 10), Array.Empty<NetherCodeEffect>(), optionalDown5
        ).Context.HardSafeByFloorId[10]);
        NetherProductionRouteSafetyPlan optionalRecovery40 = PlanInteractive(
            NetherFloorNodeType.Recovery, erosion: 40, new NetherEffect(NetherEffectKind.ErosionHeal, 30), Array.Empty<NetherCodeEffect>(), optionalDown5);
        Assert.True(optionalRecovery40.Context.HardSafeByFloorId[10], optionalRecovery40.Context.DiagnosticDetail(10));
        Assert.Equal(-25, optionalRecovery40.Context.ProjectedErosionDeltaByFloorId[10]);
    }

    [Fact]
    public void Interactive_pre_entry_safety_evaluates_nether2_options_at_post_entry_erosion()
    {
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 99);
        var safety = new NetherInteractiveFloorPreEntrySafety();

        // 1. Map 2 Treasure 715: Option 1 (-800 HP, Erosion 0) vs Option 2 (Erosion +90) at erosion=6, bonus=5.
        //    Post-entry erosion is 11: Option 2 (11 + 90 = 101 > 99) is rejected; Option 1 (-800 HP) is selected.
        NetherInteractiveFloorPreEntrySafetyInput treasureInput = new(
            NetherFloorNodeType.Treasure,
            FloorMasterId: 715,
            MapFloorRows: [new NetherFloorMasterBoundsRow(715, 0, 999)],
            EventRows: [new NetherFloorEventMasterRow(7150, 715, 1, 1001, 1002, 0, 0)],
            EventPartRows:
            [
                new NetherFloorEventPartMasterRow(1001, (int)NetherEffectKind.Damage, 800, 0, 0, 0, 0, 0, 0, 0),
                new NetherFloorEventPartMasterRow(1002, (int)NetherEffectKind.Erosion, 90, 0, 0, 0, 0, 0, 0, 0),
            ],
            CurrentErosion: 6,
            ActiveHpPermille: [1000],
            CurrentNetherGold: 200,
            CurrentTreasureKeys: 0,
            Settings: settings
        )
        {
            FloorNodeId = 715,
            FloorExtendId = 7150,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 6,
            DifficultyErosionBonus = 5,
        };
        NetherInteractiveFloorPreEntrySafetyResult treasureResult = safety.Evaluate(treasureInput);
        Assert.True(treasureResult.IsSafe, treasureResult.Detail);
        Assert.Equal(1, treasureResult.SafeOptionNumberByEventId[7150]);
        Assert.Equal(0, treasureResult.WorstCaseProjection!.Value.ErosionDelta);

        // 2. Floor 5 Recovery 735 (ErosionHeal:30) at erosion=20, bonus=5 -> exact post-entry delta = -25.
        NetherInteractiveFloorPreEntrySafetyInput recoveryInput = new(
            NetherFloorNodeType.Recovery,
            FloorMasterId: 735,
            MapFloorRows: [new NetherFloorMasterBoundsRow(735, 0, 999)],
            EventRows: [new NetherFloorEventMasterRow(354, 735, 1, 402, 102, 0, 0)],
            EventPartRows:
            [
                new NetherFloorEventPartMasterRow(402, (int)NetherEffectKind.ErosionHeal, 30, 0, 0, 0, 0, 0, 0, 0),
                new NetherFloorEventPartMasterRow(102, (int)NetherEffectKind.Heal, 500, 0, 0, 0, 0, 0, 0, 0),
            ],
            CurrentErosion: 20,
            ActiveHpPermille: [1000],
            CurrentNetherGold: 267,
            CurrentTreasureKeys: 1,
            Settings: settings
        )
        {
            FloorNodeId = 735,
            FloorExtendId = 354,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 20,
            DifficultyErosionBonus = 5,
        };
        NetherInteractiveFloorPreEntrySafetyResult recoveryResult = safety.Evaluate(recoveryInput);
        Assert.True(recoveryResult.IsSafe, recoveryResult.Detail);
        Assert.Equal(1, recoveryResult.SafeOptionNumberByEventId[354]);
        Assert.Equal(-25, recoveryResult.WorstCaseProjection!.Value.ErosionDelta);
    }

    [Fact]
    public void Live_nether2_roulette_leave_noop_binds_against_real_visible_mapper_and_reconciles_entry_erosion()
    {
        // Exact Smoke Test #5 regression: Floor 1 Event 638 (Roulette) with option 1 = 80001 (ToRoulette)
        // and option 2 = 80002 (pure zero-effect NoOp leave) entering from erosion=0 to livePopupErosion=5.
        const long floorId = 714;
        const long nodeId = 8589934596;
        const long eventId = 638;
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 710, floorLevel: 0, erosion: 0) with
        {
            CurrentNodeId = 4294967299,
            DifficultyErosionBonus = 5,
            NetherGold = 100,
            TreasureKeyCount = 0,
        };
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 99);
        NetherFloorNode floorNode = new(floorId, 1, 0, NetherFloorNodeType.Event)
        {
            NodeId = nodeId,
            ApiFloorIndex = 3,
            IsUnlocked = true,
        };

        NetherStrategyVisibleEvidenceCaptureResult visibleCapture = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [floorNode],
                [],
                [],
                [new NetherFloorEventMasterRow(eventId, 9, 1, 80001, 80002, 0, 0)],
                [
                    new NetherFloorEventPartMasterRow(80001, 15, 1, 0, 0, 0, 0, 0, 0, 0),
                    new NetherFloorEventPartMasterRow(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0),
                ],
                []
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [nodeId] = eventId },
            }
        );
        Assert.True(visibleCapture.IsSuccess, visibleCapture.Detail);

        var package = new NetherStrategyEvidencePackage
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, before.Fingerprint),
            Server = new NetherStrategyServerEvidence
            {
                RunKind = before.RunKind,
                CurrentFloorId = before.CurrentFloorId,
                CurrentNodeId = before.CurrentNodeId,
                ErosionPoint = before.ErosionPoint,
                MaxErosionPoint = before.MaxErosionPoint,
                DifficultyLevel = before.DifficultyLevel,
                DifficultyErosionBonus = before.DifficultyErosionBonus,
                NetherGold = before.NetherGold,
                TreasureKeyCount = before.TreasureKeyCount,
            },
            Research = NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Unknown("not-needed"),
            VisibleMap = NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Known(visibleCapture.Evidence!),
        };

        NetherRuntimeInteractivePreEntryInputsResult interactive = BuildInteractivePreEntry(
            before,
            NetherFloorNodeType.Event,
            floorId,
            nodeId,
            eventId,
            eventPartId: 80002,
            optionNumber: 2,
            new NetherEffect(NetherEffectKind.NoOp, 0),
            settings
        );

        NetherSnapshot popupSnapshot = before with
        {
            Status = NetherSessionStatus.Wait,
            CurrentFloorId = floorId,
            CurrentNodeId = nodeId,
            FloorLevel = 1,
            FloorIndex = 3,
            ErosionPoint = 5,
            MaxErosionPoint = 100,
        };
        var popup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Event,
            RawFloorType = (int)NetherFloorNodeType.Event,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 31,
            Sequence = 85,
            FloorId = floorId,
            NodeId = nodeId,
            RouteOwnedNodeId = nodeId,
            Options =
            [
                new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ToRoulette, 1)])
                {
                    EventId = eventId,
                    EventPartId = 80001,
                    FloorId = floorId,
                    NodeId = nodeId,
                    RequiresExactBinding = true,
                },
                new NetherEventOption(2, [new NetherEffect(NetherEffectKind.NoOp, 0)])
                {
                    EventId = eventId,
                    EventPartId = 80002,
                    FloorId = floorId,
                    NodeId = nodeId,
                    RequiresExactBinding = true,
                },
            ],
        };

        NetherRuntimePopupContext bound = NetherEventProductionEvidenceBinding.Bind(
            popup,
            package,
            interactive,
            settings,
            activeCodeErosion: EmptyCodeErosion(),
            liveErosionPoint: 5,
            liveMaxErosionPoint: 100
        );

        NetherEventOption boundLeave = Assert.Single(bound.Options, o => o.EventPartId == 80002);
        Assert.NotNull(boundLeave.StrategyEvidence);
        Assert.True(boundLeave.StrategyEvidence!.IsKnown, boundLeave.UnknownReason);
        Assert.Equal(string.Empty, boundLeave.UnknownReason);

        NetherEventCommitment commitment = Assert.Single(bound.ExpectedEventCommitments).Value;
        Assert.Equal(5, commitment.ProjectedErosion);

        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot,
            bound,
            settings,
            EmptyCodeErosion()
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);
        Assert.Equal(2, dispatch.Action.OptionNumber);
        Assert.Equal(5, dispatch.Action.PreStageErosionPoint);
        Assert.Equal(0, dispatch.Action.ExpectedErosionDelta);
        Assert.Equal(5, dispatch.Action.ProjectedErosion);

        NetherPlannedAction selectFloor = new(NetherActionKind.SelectFloor)
        {
            FloorId = floorId,
            FloorLevel = 1,
            FloorIndex = 3,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        Assert.True(
            NetherFloorActionTransactionComposer.TryCompose(
                selectFloor,
                selectFloor,
                bound,
                dispatch.Action,
                out NetherPlannedAction composed
            )
        );

        NetherSnapshot after = popupSnapshot with { Status = NetherSessionStatus.Play };
        Assert.Equal(
            NetherActionOutcome.Applied,
            NetherActionReconcilePolicy.Evaluate(composed, before, after)
        );
    }

    [Fact]
    public void Visible_option_matching_accepts_coalesced_duplicate_additive_scalar_parts_and_rejects_mismatch_or_overflow()
    {
        // Live MasterData duplicate-slot parts: 20232 (two ErosionHeal(40) -> 80) and 50063 (two Heal(400) -> 800).
        const long floorId = 720;
        const long nodeId = 20001;
        const long eventId = 650;
        NetherSnapshot snapshot = Nether2Snapshot(NetherSessionStatus.Play, floorId: 710, floorLevel: 1, erosion: 90) with
        {
            CurrentNodeId = 10000,
            NetherGold = 100,
        };
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 99);
        NetherFloorNode floorNode = new(floorId, 2, 0, NetherFloorNodeType.Event)
        {
            NodeId = nodeId,
            ApiFloorIndex = 1,
            IsUnlocked = true,
        };

        NetherStrategyVisibleEvidenceCaptureResult visibleCapture = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [floorNode],
                [],
                [],
                [new NetherFloorEventMasterRow(eventId, 9, 1, 20232, 50063, 0, 0)],
                [
                    new NetherFloorEventPartMasterRow(20232, 4, 40, 4, 40, 0, 0, 0, 0, 0),
                    new NetherFloorEventPartMasterRow(50063, 1, 400, 1, 400, 0, 0, 0, 0, 0),
                ],
                []
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [nodeId] = eventId },
            }
        );
        Assert.True(visibleCapture.IsSuccess, visibleCapture.Detail);

        var package = new NetherStrategyEvidencePackage
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, snapshot.Fingerprint),
            Server = new NetherStrategyServerEvidence
            {
                RunKind = snapshot.RunKind,
                CurrentFloorId = snapshot.CurrentFloorId,
                CurrentNodeId = snapshot.CurrentNodeId,
                ErosionPoint = snapshot.ErosionPoint,
                MaxErosionPoint = snapshot.MaxErosionPoint,
                NetherGold = snapshot.NetherGold,
            },
            Research = NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Unknown("not-needed"),
            VisibleMap = NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Known(visibleCapture.Evidence!),
        };

        NetherRuntimeInteractivePreEntryInputsResult interactive20232 = BuildInteractivePreEntry(
            snapshot,
            NetherFloorNodeType.Event,
            floorId,
            nodeId,
            eventId,
            eventPartId: 20232,
            optionNumber: 1,
            new NetherEffect(NetherEffectKind.ErosionHeal, 80),
            settings
        );

        // Coalesced option matches two raw ErosionHeal(40) visible slots cleanly.
        NetherRuntimePopupContext boundMatch = NetherEventProductionEvidenceBinding.Bind(
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.Event,
                FloorId = floorId,
                NodeId = nodeId,
                RouteOwnedNodeId = nodeId,
                Options =
                [
                    new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ErosionHeal, 80)])
                    {
                        EventId = eventId,
                        EventPartId = 20232,
                        FloorId = floorId,
                        NodeId = nodeId,
                        RequiresExactBinding = true,
                    },
                ],
            },
            package,
            interactive20232,
            settings
        );
        Assert.NotNull(boundMatch.Options[0].StrategyEvidence);
        Assert.True(boundMatch.Options[0].StrategyEvidence!.IsKnown, boundMatch.Options[0].UnknownReason);

        // Wrong coalesced sum fails closed.
        NetherRuntimePopupContext boundMismatch = NetherEventProductionEvidenceBinding.Bind(
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.Event,
                FloorId = floorId,
                NodeId = nodeId,
                RouteOwnedNodeId = nodeId,
                Options =
                [
                    new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ErosionHeal, 40)])
                    {
                        EventId = eventId,
                        EventPartId = 20232,
                        FloorId = floorId,
                        NodeId = nodeId,
                        RequiresExactBinding = true,
                    },
                ],
            },
            package,
            interactive20232,
            settings
        );
        Assert.NotNull(boundMismatch.Options[0].StrategyEvidence);
        Assert.False(boundMismatch.Options[0].StrategyEvidence!.IsKnown);

        // Adversarial overflow in duplicate scalar visible slots fails closed without throwing.
        NetherStrategyVisibleEvidenceCaptureResult overflowCapture = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [floorNode],
                [],
                [],
                [new NetherFloorEventMasterRow(eventId, 9, 1, 20232, 0, 0, 0)],
                [new NetherFloorEventPartMasterRow(20232, 4, int.MaxValue, 4, 1, 0, 0, 0, 0, 0)],
                []
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [nodeId] = eventId },
            }
        );
        Assert.True(overflowCapture.IsSuccess, overflowCapture.Detail);
        NetherStrategyEvidencePackage overflowPackage = package with
        {
            VisibleMap = NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Known(overflowCapture.Evidence!),
        };
        NetherRuntimePopupContext boundOverflow = NetherEventProductionEvidenceBinding.Bind(
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.Event,
                FloorId = floorId,
                NodeId = nodeId,
                RouteOwnedNodeId = nodeId,
                Options =
                [
                    new NetherEventOption(1, [new NetherEffect(NetherEffectKind.ErosionHeal, 80)])
                    {
                        EventId = eventId,
                        EventPartId = 20232,
                        FloorId = floorId,
                        NodeId = nodeId,
                        RequiresExactBinding = true,
                    },
                ],
            },
            overflowPackage,
            interactive20232,
            settings
        );
        Assert.NotNull(boundOverflow.Options[0].StrategyEvidence);
        Assert.False(boundOverflow.Options[0].StrategyEvidence!.IsKnown);
    }

    private static NetherAutoClimbSettings Nether2Settings(int maxErosionLimit = 250) => new()
    {
        StrategyMode = NetherStrategyMode.Equipment,
        Nether2MaxErosionLimit = maxErosionLimit,
        Nether2MaxDepth = 30,
        Nether2DifficultyLevel = 1,
    };

    private static NetherActiveCodeErosionProjection EmptyCodeErosion() => new()
    {
        ErosionProjectionKnown = true,
        CodeHash = "nether-codes:none",
        ErosionEffects = Array.Empty<NetherCodeEffect>(),
    };

    private static NetherSnapshot Nether2Snapshot(
        NetherSessionStatus status,
        long floorId,
        int floorLevel,
        int erosion
    ) => new()
    {
        RunKind = NetherRunKind.Nether2,
        Status = status,
        NetherId = 2,
        MapId = 2,
        CurrentFloorId = floorId,
        CurrentNodeId = floorId,
        FloorLevel = floorLevel,
        FloorIndex = 2,
        MaxFloorLevel = floorLevel,
        ContinuanceFloorLevel = floorLevel,
        MasterMaxFloorLevel = 30,
        AuthoritativeBossFloorLevels = [10, 20, 30],
        ErosionPoint = erosion,
        MaxErosionPoint = erosion,
        DifficultyLevel = 1,
        DifficultyErosionBonus = 5,
        TicketCount = 115,
        TreasureKeyCount = 1,
        NetherGold = 267,
        CodeReloadCount = 3,
        CodeCapacity = 10,
        LockReward = 3,
        Characters = [new NetherCharacterState(1, 1000, true)],
        Codes = Array.Empty<NetherCodeState>(),
        Floors = Array.Empty<NetherFloorNode>(),
        AcquiredItems = Array.Empty<NetherRewardItem>(),
    };

    private static NetherStrategyEvidencePackage BuildStrategyPackage(
        NetherSnapshot snapshot,
        long floorId,
        long nodeId,
        long eventId,
        long eventPartId,
        int optionNumber,
        NetherEffect effect,
        NetherAutoClimbSettings settings
    )
    {
        var floorNode = new NetherFloorNode(
            floorId,
            snapshot.FloorLevel + 1,
            1,
            NetherFloorNodeType.Event
        )
        {
            NodeId = nodeId,
        };
        var visibleOption = new NetherStrategyVisibleEventOptionEvidence(
            optionNumber,
            eventPartId,
            [
                new NetherStrategyVisibleEventEffectEvidence(
                    NetherStrategyVisibleEventEffectSource.Target1,
                    (int)effect.Kind,
                    effect.Amount
                )
                {
                    EffectKind = effect.Kind,
                    Amount = effect.Amount,
                    IsPresent = true,
                    IsKnown = true,
                },
            ]
        );
        var contentRow = new NetherStrategyVisibleContentRow(
            NetherStrategyVisibleContentKind.Event,
            nodeId,
            eventId,
            0
        )
        {
            MapFloorMasterId = floorId,
            EventId = eventId,
            EventPartId = eventPartId,
            EventOptions = [visibleOption],
        };
        var visibleMap = new NetherStrategyVisibleMapEvidence([floorNode], [contentRow]);
        return new NetherStrategyEvidencePackage
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, snapshot.Fingerprint),
            Server = new NetherStrategyServerEvidence
            {
                RunKind = snapshot.RunKind,
                CurrentFloorId = snapshot.CurrentFloorId,
                CurrentNodeId = snapshot.CurrentNodeId,
                ErosionPoint = snapshot.ErosionPoint,
                MaxErosionPoint = snapshot.MaxErosionPoint,
                DifficultyLevel = snapshot.DifficultyLevel,
                DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
                NetherGold = snapshot.NetherGold,
                TreasureKeyCount = snapshot.TreasureKeyCount,
                CodeCapacity = snapshot.CodeCapacity,
                CodeReloadCount = snapshot.CodeReloadCount,
                TicketCount = snapshot.TicketCount,
                FreePlayStack = snapshot.FreePlayStack,
            },
            Research = NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Unknown("not-needed"),
            VisibleMap = NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>.Known(visibleMap),
        };
    }

    private static NetherRuntimeInteractivePreEntryInputsResult BuildInteractivePreEntry(
        NetherSnapshot snapshot,
        NetherFloorNodeType floorKind,
        long floorId,
        long nodeId,
        long eventId,
        long eventPartId,
        int optionNumber,
        NetherEffect effect,
        NetherAutoClimbSettings settings
    )
    {
        var projection = new NetherInteractiveOptionProjection(
            optionNumber,
            effect.Kind == NetherEffectKind.ErosionHeal ? -Math.Min(snapshot.ErosionPoint, effect.Amount) : 0,
            0,
            [effect]
        )
        {
            EventId = eventId,
            EventPartId = eventPartId,
            FloorId = floorId,
            NodeId = nodeId,
            IsKnown = true,
            HasRouteSafetyEvidence = true,
            RouteSafetyAllowed = true,
        };
        var key = new NetherInteractiveEventOptionKey(eventId, eventPartId, optionNumber);
        return new NetherRuntimeInteractivePreEntryInputsResult
        {
            IsSuccess = true,
            SnapshotFingerprint = snapshot.Fingerprint,
            ByFloorNodeId = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
            {
                [nodeId] = new NetherRuntimeInteractivePreEntryCaptureResult
                {
                    IsCaptured = true,
                    Input = new NetherInteractiveFloorPreEntrySafetyInput(
                        floorKind,
                        floorId,
                        [new NetherFloorMasterBoundsRow(floorId, 0, 999)],
                        [new NetherFloorEventMasterRow(eventId, floorId, 1, eventPartId, 0, 0, 0)],
                        [new NetherFloorEventPartMasterRow(eventPartId, (int)effect.Kind, effect.Amount, 0, 0, 0, 0, 0, 0, 0)],
                        snapshot.ErosionPoint,
                        [1000],
                        snapshot.NetherGold,
                        snapshot.TreasureKeyCount,
                        settings
                    )
                    {
                        FloorNodeId = nodeId,
                        FloorExtendId = eventId,
                        RunKind = snapshot.RunKind,
                        MaxErosionPoint = snapshot.MaxErosionPoint,
                        DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
                    },
                    Safety = NetherInteractiveFloorPreEntrySafetyResult.Safe(
                        new Dictionary<long, int> { [eventId] = optionNumber },
                        new Dictionary<long, NetherInteractiveOptionProjection> { [eventId] = projection },
                        new NetherInteractiveWorstCaseProjection(projection.ErosionDelta, 0),
                        new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>
                        {
                            [key] = projection,
                        }
                    ),
                },
            },
        };
    }

    private static NetherActiveCodeErosionProjection BuildLiveSmokeTest6CodeErosion(
        int? individualSafe130024Level = null
    )
    {
        var possessions = new List<NetherPossessionCodeErosionInput>
        {
            new(120026, 1),
            new(130016, 2),
            new(130017, 1),
            new(130025, 3),
        };
        var masters = new List<NetherCodeErosionMasterInput>
        {
            new(120026, 12, 1, 50, 0) { NetherId = 2, Category = 1 },
            new(130016, 1, 110071, 1, 0) { NetherId = 2, Category = 3 },
            new(130017, 1, 110072, 1, 0) { NetherId = 2, Category = 3 },
            new(130025, 12, 3, 50, 0) { NetherId = 2, Category = 3 },
        };
        var levelEffects = new List<NetherCodeLevelEffectErosionMasterInput>
        {
            new(120026, 1, 12, 1, 30, 0),
            new(130016, 2, 1, 110071, 4, 0),
            new(130017, 1, 1, 110072, 3, 0),
            new(130025, 3, 12, 3, 50, 0),
        };
        if (individualSafe130024Level is int lv)
        {
            possessions.Add(new(130024, lv));
            masters.Add(new(130024, 7, 5, 0, 0) { NetherId = 2, Category = 3 });
            int p1 = lv switch { 1 => 1, 2 => 3, _ => 5 };
            levelEffects.Add(new(130024, lv, 7, p1, 0, 0));
        }

        return new NetherActiveCodeErosionProjectionMapper().Map(
            possessions,
            masters,
            [new NetherCodeCategoryErosionMasterInput(130001, 2, 5, 3, 7, 5, 0, 0)],
            activeNetherId: 2,
            levelEffects
        );
    }

    [Fact]
    public void Live_smoke_test_6_floor_25_recovery_disambiguates_inactive_130001_and_reconciles_without_drift()
    {
        // Exact live Floor 24 -> Floor 25 Recovery (874, part 402 ErosionHeal 30) from Smoke Test #6:
        // Safe level sum = 2 + 1 + 3 = 6 (>= 5 client threshold for 130001), distinct Safe = 3 (< 5).
        // Live server entered at 40 -> 45 (+5, no -5) and healed 45 -> 15 (-30, no -5).
        NetherActiveCodeErosionProjection activeCodeErosion = BuildLiveSmokeTest6CodeErosion();
        Assert.True(activeCodeErosion.ErosionProjectionKnown, activeCodeErosion.Detail);
        Assert.Empty(activeCodeErosion.ErosionEffects);
        Assert.Equal(130001, Assert.Single(activeCodeErosion.OptionalCategoryErosionEffects).CodeId);

        NetherAutoClimbSettings settings = Nether2Settings();
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 861, floorLevel: 24, erosion: 40);
        NetherSnapshot popupSnapshot = before with
        {
            Status = NetherSessionStatus.Wait,
            CurrentFloorId = 874,
            CurrentNodeId = 111669149698,
            FloorLevel = 25,
            FloorIndex = 1,
            ErosionPoint = 45,
            MaxErosionPoint = 45,
        };
        NetherSnapshot afterObserved15 = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = 15 };
        NetherSnapshot afterContradictory10 = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = 10 };

        NetherEffect healErosion = new(NetherEffectKind.ErosionHeal, 30);
        NetherEventOption option1 = new(1, [healErosion])
        {
            EventId = 354,
            EventPartId = 402,
            FloorId = 874,
            NodeId = 111669149698,
            RequiresExactBinding = true,
        };
        NetherRuntimePopupContext rawPopup = new()
        {
            Kind = NetherRuntimePopupKind.Recovery,
            RawFloorType = (int)NetherFloorNodeType.Recovery,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 25,
            Sequence = 75,
            FloorId = 874,
            NodeId = 111669149698,
            Options = [option1],
        };

        NetherRuntimePopupContext boundPopup = NetherEventProductionEvidenceBinding.Bind(
            rawPopup,
            BuildStrategyPackage(before, 874, 111669149698, 354, 402, 1, healErosion, settings),
            BuildInteractivePreEntry(before, NetherFloorNodeType.Recovery, 874, 111669149698, 354, 402, 1, healErosion, settings),
            settings,
            activeCodeErosion,
            liveErosionPoint: 45,
            liveMaxErosionPoint: 45
        );
        Assert.Equal(40, boundPopup.PreFloorErosionPoint);
        NetherEventCommitment commitment = Assert.Single(boundPopup.ExpectedEventCommitments).Value;
        Assert.Equal(15, commitment.ProjectedErosion);
        Assert.Null(commitment.AlternateProjectedErosion);

        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot,
            boundPopup,
            settings,
            activeCodeErosion
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);
        Assert.Equal(15, dispatch.ProjectedErosion);
        Assert.Null(dispatch.AlternateProjectedErosion);
        Assert.Equal(-30, dispatch.Action.ExpectedErosionDelta);
        Assert.Null(dispatch.Action.AlternateExpectedErosionDelta);
        Assert.Equal(0, dispatch.Action.ActiveErosionAdditionModifierDelta);
        Assert.Equal(-5, dispatch.Action.OptionalCategoryErosionAdditionModifierDelta);

        var calibration = new NetherActionProjectionCalibration();
        calibration.Expect(new NetherEventDecision
        {
            Kind = NetherEventDecisionKind.Select,
            ProjectedErosion = dispatch.ProjectedErosion,
            AlternateProjectedErosion = dispatch.AlternateProjectedErosion,
            HpDelta = dispatch.HpDelta,
        }, popupSnapshot);
        NetherProjectionObservation okObservation = calibration.Observe(afterObserved15);
        Assert.False(okObservation.IsDrift);
        Assert.False(okObservation.RequiresRebaseline);

        // Once floor entry disambiguated 130001 as inactive (40 -> 45), a contradictory 10 still fails closed.
        calibration.Expect(new NetherEventDecision
        {
            Kind = NetherEventDecisionKind.Select,
            ProjectedErosion = dispatch.ProjectedErosion,
            AlternateProjectedErosion = dispatch.AlternateProjectedErosion,
            HpDelta = dispatch.HpDelta,
        }, popupSnapshot);
        NetherProjectionObservation driftObservation = calibration.Observe(afterContradictory10);
        Assert.True(driftObservation.IsDrift);
        Assert.Equal(NetherPauseReason.ErosionDrift, driftObservation.PauseReason);

        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 874,
            FloorLevel = 25,
            FloorIndex = 1,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            boundPopup,
            dispatch.Action,
            out NetherPlannedAction composed
        ));
        Assert.Equal(
            NetherActionOutcome.Applied,
            NetherActionReconcilePolicy.Evaluate(composed, before, afterObserved15)
        );
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(composed, before, afterContradictory10)
        );
    }

    [Theory]
    [InlineData(10, null, 45, 10, 15)] // Diff 2 (+10), no 130024: 40->45 proves 130001 active (-5), 45-35=10
    [InlineData(5, 1, 39, 3, 8)]       // Diff 1 (+5), 130024 Lv1 (-1): 40->39 proves 130001 active (-5), 39-36=3
    [InlineData(5, 1, 44, 13, 8)]      // Diff 1 (+5), 130024 Lv1 (-1): 40->44 proves 130001 inactive, 44-31=13
    public void Nether2_optional_130001_disambiguates_exact_active_or_inactive_outcome_when_entry_separates_branches(
        int difficultyBonus,
        int? individual130024Level,
        int popupEntryErosion,
        int expectedAfterErosion,
        int rejectedAfterErosion
    )
    {
        NetherActiveCodeErosionProjection activeCodeErosion = BuildLiveSmokeTest6CodeErosion(individual130024Level);
        NetherAutoClimbSettings settings = Nether2Settings();
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 861, floorLevel: 24, erosion: 40) with
        {
            DifficultyErosionBonus = difficultyBonus,
        };
        NetherSnapshot popupSnapshot = before with
        {
            Status = NetherSessionStatus.Wait,
            CurrentFloorId = 874,
            CurrentNodeId = 111669149698,
            FloorLevel = 25,
            FloorIndex = 1,
            ErosionPoint = popupEntryErosion,
            MaxErosionPoint = Math.Max(40, popupEntryErosion),
        };
        NetherSnapshot afterExpected = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = expectedAfterErosion };
        NetherSnapshot afterRejected = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = rejectedAfterErosion };

        NetherEffect healErosion = new(NetherEffectKind.ErosionHeal, 30);
        NetherEventOption option1 = new(1, [healErosion])
        {
            EventId = 354,
            EventPartId = 402,
            FloorId = 874,
            NodeId = 111669149698,
            RequiresExactBinding = true,
        };
        NetherRuntimePopupContext rawPopup = new()
        {
            Kind = NetherRuntimePopupKind.Recovery,
            RawFloorType = (int)NetherFloorNodeType.Recovery,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 25,
            Sequence = 75,
            FloorId = 874,
            NodeId = 111669149698,
            Options = [option1],
        };

        NetherRuntimePopupContext boundPopup = NetherEventProductionEvidenceBinding.Bind(
            rawPopup,
            BuildStrategyPackage(before, 874, 111669149698, 354, 402, 1, healErosion, settings),
            BuildInteractivePreEntry(before, NetherFloorNodeType.Recovery, 874, 111669149698, 354, 402, 1, healErosion, settings),
            settings,
            activeCodeErosion,
            liveErosionPoint: popupEntryErosion,
            liveMaxErosionPoint: popupSnapshot.MaxErosionPoint
        );
        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot,
            boundPopup,
            settings,
            activeCodeErosion
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);
        Assert.Equal(expectedAfterErosion, dispatch.ProjectedErosion);
        Assert.Null(dispatch.AlternateProjectedErosion);

        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 874,
            FloorLevel = 25,
            FloorIndex = 1,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            boundPopup,
            dispatch.Action,
            out NetherPlannedAction composed
        ));
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(composed, before, afterExpected));
        Assert.Equal(NetherActionOutcome.Ambiguous, NetherActionReconcilePolicy.Evaluate(composed, before, afterRejected));
    }

    [Fact]
    public void Nether2_optional_130001_ambiguous_entry_accepts_exact_two_outcomes_and_rejects_third_values()
    {
        // On Difficulty 1 (+5), when live popup opens at 40 (matching pre-floor 40 because either
        // 130001 cancelled +5 -> 0 or this is a recovered mid-floor popup), exact outcomes {10, 5}
        // are accepted while any third value (e.g. 7 or 15) still fails closed.
        NetherActiveCodeErosionProjection activeCodeErosion = BuildLiveSmokeTest6CodeErosion();
        NetherAutoClimbSettings settings = Nether2Settings();
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 861, floorLevel: 24, erosion: 40);
        NetherSnapshot popupSnapshot = before with
        {
            Status = NetherSessionStatus.Wait,
            CurrentFloorId = 874,
            CurrentNodeId = 111669149698,
            FloorLevel = 25,
            FloorIndex = 1,
            ErosionPoint = 40,
            MaxErosionPoint = 40,
        };

        NetherEffect healErosion = new(NetherEffectKind.ErosionHeal, 30);
        NetherEventOption option1 = new(1, [healErosion])
        {
            EventId = 354,
            EventPartId = 402,
            FloorId = 874,
            NodeId = 111669149698,
            RequiresExactBinding = true,
        };
        NetherRuntimePopupContext rawPopup = new()
        {
            Kind = NetherRuntimePopupKind.Recovery,
            RawFloorType = (int)NetherFloorNodeType.Recovery,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 25,
            Sequence = 75,
            FloorId = 874,
            NodeId = 111669149698,
            Options = [option1],
        };

        NetherRuntimePopupContext boundPopup = NetherEventProductionEvidenceBinding.Bind(
            rawPopup,
            BuildStrategyPackage(before, 874, 111669149698, 354, 402, 1, healErosion, settings),
            BuildInteractivePreEntry(before, NetherFloorNodeType.Recovery, 874, 111669149698, 354, 402, 1, healErosion, settings),
            settings,
            activeCodeErosion,
            liveErosionPoint: 40,
            liveMaxErosionPoint: 40
        );
        NetherEventCommitment commitment = Assert.Single(boundPopup.ExpectedEventCommitments).Value;
        Assert.Equal(10, commitment.ProjectedErosion);
        Assert.Equal(5, commitment.AlternateProjectedErosion);

        NetherPopupDispatchDecision dispatch = NetherPopupDispatchPolicy.Decide(
            popupSnapshot,
            boundPopup,
            settings,
            activeCodeErosion
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, dispatch.Kind);
        Assert.Equal(10, dispatch.ProjectedErosion);
        Assert.Equal(5, dispatch.AlternateProjectedErosion);

        NetherPlannedAction parent = new(NetherActionKind.SelectFloor)
        {
            FloorId = 874,
            FloorLevel = 25,
            FloorIndex = 1,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        Assert.True(NetherFloorActionTransactionComposer.TryCompose(
            parent,
            parent,
            boundPopup,
            dispatch.Action,
            out NetherPlannedAction composed
        ));

        NetherSnapshot afterPrimary10 = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = 10 };
        NetherSnapshot afterAlternate5 = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = 5 };
        NetherSnapshot afterDrift7 = popupSnapshot with { Status = NetherSessionStatus.Play, ErosionPoint = 7 };

        var calibration = new NetherActionProjectionCalibration();
        NetherEventDecision calDecision = new()
        {
            Kind = NetherEventDecisionKind.Select,
            ProjectedErosion = dispatch.ProjectedErosion,
            AlternateProjectedErosion = dispatch.AlternateProjectedErosion,
            HpDelta = dispatch.HpDelta,
        };

        calibration.Expect(calDecision, popupSnapshot);
        NetherProjectionObservation obsPrimary = calibration.Observe(afterPrimary10);
        Assert.False(obsPrimary.IsDrift);
        Assert.False(obsPrimary.RequiresRebaseline);

        calibration.Expect(calDecision, popupSnapshot);
        NetherProjectionObservation obsAlternate = calibration.Observe(afterAlternate5);
        Assert.False(obsAlternate.IsDrift);
        Assert.True(obsAlternate.RequiresRebaseline);
        Assert.Equal("optional-category-erosion-rebaseline", obsAlternate.Detail);

        calibration.Expect(calDecision, popupSnapshot);
        NetherProjectionObservation obsDrift = calibration.Observe(afterDrift7);
        Assert.True(obsDrift.IsDrift);
        Assert.Equal(NetherPauseReason.ErosionDrift, obsDrift.PauseReason);

        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(composed, before, afterPrimary10));
        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(composed, before, afterAlternate5));
        Assert.Equal(NetherActionOutcome.Ambiguous, NetherActionReconcilePolicy.Evaluate(composed, before, afterDrift7));

        // Recovered mid-floor popup (PreFloorErosionPoint == null) also accepts {15, 10} and rejects 12.
        NetherSnapshot recoveredPopupSnap = popupSnapshot with { ErosionPoint = 45, MaxErosionPoint = 45 };
        NetherPopupDispatchDecision recoveredDispatch = NetherPopupDispatchPolicy.Decide(
            recoveredPopupSnap,
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.Recovery,
                RawFloorType = (int)NetherFloorNodeType.Recovery,
                Options = [new NetherEventOption(1, [healErosion])],
            },
            settings,
            activeCodeErosion
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, recoveredDispatch.Kind);
        Assert.Equal(15, recoveredDispatch.ProjectedErosion);
        Assert.Equal(10, recoveredDispatch.AlternateProjectedErosion);
    }

    [Fact]
    public void Nether2_battle_projection_keeps_safety_conservative_and_calibration_range_covers_optional_130001()
    {
        NetherActiveCodeErosionProjection activeCodeErosion = BuildLiveSmokeTest6CodeErosion();
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 99);
        var builder = new NetherBattleRouteProjectionBuilder();

        // Near soft limit 99: battle max (+10) reaches 102 > 99 and MUST NOT rely on optional 130001 (-5).
        NetherBattleRouteProjection unsafeProjection = builder.Build(new NetherBattleRouteProjectionInput(
            FloorId: 861,
            FloorKind: NetherFloorNodeType.Battle,
            MinimumErosionPoint: 5,
            MaximumErosionPoint: 10,
            CurrentErosion: 92,
            ActiveHpPermille: [1000],
            ActiveCodeEffects: activeCodeErosion.ErosionEffects,
            CodeHash: activeCodeErosion.CodeHash,
            Settings: settings,
            HardErosionLimit: 100
        )
        {
            RunKind = NetherRunKind.Nether2,
            OptionalCategoryCodeEffects = activeCodeErosion.OptionalCategoryErosionEffects,
        });
        Assert.False(unsafeProjection.IsSafe);
        Assert.Equal(NetherPauseReason.UnsafeErosion, unsafeProjection.PauseReason);
        Assert.Equal(102, unsafeProjection.ProjectedMaximumErosion);
        Assert.Equal(92, unsafeProjection.ProjectedMinimumErosion);

        // Safe floor (35): min covers server-active 130001 (35 + 5 - 5 = 35), max covers server-inactive (35 + 10 = 45).
        NetherBattleRouteProjection safeProjection = builder.Build(new NetherBattleRouteProjectionInput(
            FloorId: 861,
            FloorKind: NetherFloorNodeType.Battle,
            MinimumErosionPoint: 5,
            MaximumErosionPoint: 10,
            CurrentErosion: 35,
            ActiveHpPermille: [1000],
            ActiveCodeEffects: activeCodeErosion.ErosionEffects,
            CodeHash: activeCodeErosion.CodeHash,
            Settings: settings,
            HardErosionLimit: 100
        )
        {
            RunKind = NetherRunKind.Nether2,
            OptionalCategoryCodeEffects = activeCodeErosion.OptionalCategoryErosionEffects,
        });
        Assert.True(safeProjection.IsSafe, safeProjection.Detail);
        Assert.Equal(35, safeProjection.ProjectedMinimumErosion);
        Assert.Equal(45, safeProjection.ProjectedMaximumErosion);

        // Fail-closed on null OptionalCategoryErosionEffects, Rate optional modifiers, multiple optional
        // modifiers, or null optional addition delta during Nether2 entry.
        Assert.False(Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
            activeCodeErosion with { OptionalCategoryErosionEffects = null! },
            out _,
            out string nullError
        ));
        Assert.Equal("missing-optional-category-nether-code-effects", nullError);

        Assert.False(Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
            activeCodeErosion with
            {
                OptionalCategoryErosionEffects = [new NetherCodeEffect(130001, NetherCodeEffectKind.ErosionRateDown, 500)],
            },
            out _,
            out string rateError
        ));
        Assert.Equal("non-addition-optional-category-erosion-modifier", rateError);

        Assert.False(Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
            activeCodeErosion with
            {
                OptionalCategoryErosionEffects =
                [
                    new NetherCodeEffect(130001, NetherCodeEffectKind.ErosionAdditionDown, 5),
                    new NetherCodeEffect(140001, NetherCodeEffectKind.ErosionAdditionUp, 5),
                ],
            },
            out _,
            out string multiError
        ));
        Assert.Equal("multiple-optional-category-erosion-modifiers", multiError);

        Assert.False(Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
            NetherRunKind.Nether2,
            preFloorErosion: 40,
            difficultyErosionBonus: 5,
            activeAdditionModifierDelta: 0,
            observedEntryErosion: 45,
            optionalCategoryAdditionModifierDelta: null
        ));
    }

    [Fact]
    public void Multi_stage_event_reconcile_enforces_consistent_branch_across_stages()
    {
        NetherSnapshot before = Nether2Snapshot(NetherSessionStatus.Play, floorId: 861, floorLevel: 24, erosion: 40);
        NetherSnapshot afterConsistentAlternate = before with
        {
            CurrentFloorId = 874,
            CurrentNodeId = 111669149698,
            FloorLevel = 25,
            FloorIndex = 1,
            ErosionPoint = 10,
        };
        NetherSnapshot afterInconsistentPrimary = afterConsistentAlternate with { ErosionPoint = 20 };

        NetherPlannedAction action = new(NetherActionKind.SelectFloor)
        {
            FloorId = 874,
            FloorLevel = 25,
            FloorIndex = 1,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
            OwnedPopupKind = NetherRuntimePopupKind.Event,
            OwnedPopupActionKind = NetherActionKind.SelectEventOption,
            OwnedPopupStages =
            [
                new NetherFloorPopupStage(
                    NetherRuntimePopupKind.Event,
                    NetherActionKind.SelectEventOption,
                    OwnerGeneration: 1,
                    Sequence: 1,
                    NetherSessionStatus.Play,
                    OptionNumber: 1,
                    ExpectedEffects: [new NetherEffect(NetherEffectKind.ErosionHeal, 30)],
                    ContentId: 0,
                    ContentAmount: 0,
                    GoldCost: 0,
                    CodeId: 0,
                    ReplaceCodeId: 0
                )
                {
                    HasExpectedErosionDelta = true,
                    ExpectedErosionDelta = -30,
                    AlternateExpectedErosionDelta = -35,
                    PreStageErosionPoint = 40,
                    ActiveErosionAdditionModifierDelta = 0,
                    OptionalCategoryErosionAdditionModifierDelta = -5,
                    ProjectedErosion = 10,
                    AlternateProjectedErosion = 5,
                },
                new NetherFloorPopupStage(
                    NetherRuntimePopupKind.Event,
                    NetherActionKind.SelectEventOption,
                    OwnerGeneration: 1,
                    Sequence: 2,
                    NetherSessionStatus.Play,
                    OptionNumber: 1,
                    ExpectedEffects: [new NetherEffect(NetherEffectKind.Erosion, 10)],
                    ContentId: 0,
                    ContentAmount: 0,
                    GoldCost: 0,
                    CodeId: 0,
                    ReplaceCodeId: 0
                )
                {
                    HasExpectedErosionDelta = true,
                    ExpectedErosionDelta = 10,
                    AlternateExpectedErosionDelta = 5,
                    // Stage 1 observed server erosion = 5, locking the chain onto stage 0's alternate branch.
                    PreStageErosionPoint = 5,
                    ActiveErosionAdditionModifierDelta = 0,
                    OptionalCategoryErosionAdditionModifierDelta = -5,
                    ProjectedErosion = 15,
                    AlternateProjectedErosion = 10,
                },
            ],
        };

        Assert.Equal(
            NetherActionOutcome.Applied,
            NetherActionReconcilePolicy.Evaluate(action, before, afterConsistentAlternate)
        );
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(action, before, afterInconsistentPrimary)
        );

        // Overflowing multi-stage delta accumulation must fail closed as Ambiguous rather than throw.
        NetherPlannedAction overflowAction = action with
        {
            OwnedPopupStages =
            [
                action.OwnedPopupStages![0] with
                {
                    ExpectedErosionDelta = int.MaxValue,
                    AlternateExpectedErosionDelta = int.MaxValue,
                    ProjectedErosion = 10,
                    AlternateProjectedErosion = 5,
                },
                action.OwnedPopupStages[1] with
                {
                    ExpectedErosionDelta = 10,
                    AlternateExpectedErosionDelta = 5,
                    PreStageErosionPoint = 5,
                },
            ],
        };
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(overflowAction, before, afterConsistentAlternate)
        );

        // Mixed HasExpectedErosionDelta on an alternate-locked chain must fail closed as Ambiguous.
        NetherPlannedAction mixedDeltaFlagAction = action with
        {
            OwnedPopupStages =
            [
                action.OwnedPopupStages[0],
                action.OwnedPopupStages[1] with { HasExpectedErosionDelta = false },
            ],
        };
        Assert.Equal(
            NetherActionOutcome.Ambiguous,
            NetherActionReconcilePolicy.Evaluate(mixedDeltaFlagAction, before, afterConsistentAlternate)
        );
    }

    [Fact]
    public void Event_policy_rejects_option_when_alternate_modifiers_breach_limit_and_keeps_recovery_transform_parity()
    {
        // 1. Primary safe (86 + 10 = 96 <= 99) while alternate breaches limit (86 + 10 + 5 = 101 > 99) -> rejected.
        NetherAutoClimbSettings settings = Nether2Settings(maxErosionLimit: 99) with
        {
            EquipmentRecoveryCodeTransformEnabled = true,
        };
        NetherSnapshot eventSnapshot = Nether2Snapshot(NetherSessionStatus.Wait, floorId: 740, floorLevel: 5, erosion: 86);
        var eventPolicy = new NetherEventPolicy();
        NetherEventDecision rejected = eventPolicy.DecideEvent(
            eventSnapshot,
            [new NetherEventOption(1, [new NetherEffect(NetherEffectKind.Erosion, 10)])],
            settings,
            modifiers: Array.Empty<NetherErosionModifier>(),
            strategyEvidence: null,
            alternateModifiers: [new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: true)]
        );
        Assert.Equal(NetherEventDecisionKind.Pause, rejected.Kind);
        Assert.Equal(NetherPauseReason.UnsafeErosion, rejected.PauseReason);

        // 2. Pre-entry BuildRecoveryTransformEligibility & live HasActualRecoveryValue parity:
        //    With confirmed 140024 (+5) and optional 130001 (-5) at erosion=10 (bonus=0, Purification -5),
        //    confirmed-only gives 10 - 5 + 5 = 10 (looks zero-value), while confirmed+optional gives 10 - 5 = 5 != 10.
        //    Both live DecideRecovery AND pre-entry route coordinator must treat Purification as having value (blocking Transform).
        NetherSnapshot recoverySnap = Nether2Snapshot(NetherSessionStatus.Wait, floorId: 874, floorLevel: 25, erosion: 10) with
        {
            DifficultyErosionBonus = 0,
            CodeCapacity = 6,
            Codes =
            [
                new NetherCodeState(140024, NetherCodeFamily.Risk, 3)
                {
                    Category = NetherCodeCategory.Risk,
                    Rarity = 3,
                    Power = 3000,
                },
            ],
        };
        NetherEventOption rest = new(2, [new NetherEffect(NetherEffectKind.Heal, 400)])
        {
            EventId = 354,
            EventPartId = 102,
            FloorId = 874,
            NodeId = 10,
        };
        NetherEventOption purification = new(1, [new NetherEffect(NetherEffectKind.ErosionHeal, 5)])
        {
            EventId = 354,
            EventPartId = 402,
            FloorId = 874,
            NodeId = 10,
        };
        NetherEventOption transform = new(3, [new NetherEffect(NetherEffectKind.AbyssCodeTransform, 1)])
        {
            EventId = 354,
            EventPartId = 700,
            FloorId = 874,
            NodeId = 10,
        };
        var hardExclusions = new NetherCodeTransformHardExclusionEvidence
        {
            IsKnown = true,
            HardExcludedCodes =
            [
                new NetherCodeTransformHardExclusion(140024, NetherCodeTransformHardExclusionReason.AdverseErosionAdjustment),
            ],
        };

        NetherEventDecision liveDecision = eventPolicy.DecideRecovery(
            recoverySnap,
            [purification, rest, transform],
            settings,
            modifiers: [new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: true)],
            hardExclusions,
            requireCompleteBranchEvidence: false,
            alternateModifiers:
            [
                new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: true),
                new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: false),
            ]
        );
        Assert.Equal(NetherEventDecisionKind.Select, liveDecision.Kind);
        Assert.NotEqual(3, liveDecision.OptionNumber);

        // Pre-entry route coordinator must reach the exact same conclusion (blocking Transform option 3).
        var coordinator = new NetherRouteSafetyProductionCoordinator();
        var current = new NetherFloorNode(1, 0, 0, NetherFloorNodeType.Battle) { NodeId = 1 };
        var recovery = new NetherFloorNode(10, 1, 0, NetherFloorNodeType.Recovery)
        {
            NodeId = 10,
            IsUnlocked = true,
            PreviousFloorIds = [1L],
        };
        var boss = new NetherFloorNode(30, 2, 0, NetherFloorNodeType.Boss) { NodeId = 30, PreviousFloorIds = [10L] };
        NetherSnapshot preEntrySnap = Nether2Snapshot(NetherSessionStatus.Play, floorId: 1, floorLevel: 0, erosion: 10) with
        {
            DifficultyErosionBonus = 0,
            CodeCapacity = 6,
            Codes = recoverySnap.Codes,
            CurrentNodeId = 1,
            MasterMaxFloorLevel = 2,
            AuthoritativeBossFloorLevels = [2],
            Floors = [current, recovery, boss],
        };
        NetherInteractiveOptionProjection purificationProj = new(1, -5, 0, [new NetherEffect(NetherEffectKind.ErosionHeal, 5)])
        {
            EventId = 354,
            EventPartId = 402,
            FloorId = 10,
            NodeId = 10,
            IsKnown = true,
            HasRouteSafetyEvidence = true,
            RouteSafetyAllowed = true,
        };
        NetherInteractiveOptionProjection restProj = new(2, 0, 400, [new NetherEffect(NetherEffectKind.Heal, 400)])
        {
            EventId = 354,
            EventPartId = 102,
            FloorId = 10,
            NodeId = 10,
            IsKnown = true,
            HasRouteSafetyEvidence = true,
            RouteSafetyAllowed = true,
        };
        NetherInteractiveOptionProjection transformProj = new(3, 0, 0, [new NetherEffect(NetherEffectKind.AbyssCodeTransform, 0)])
        {
            EventId = 354,
            EventPartId = 700,
            FloorId = 10,
            NodeId = 10,
            IsKnown = true,
            HasRouteSafetyEvidence = true,
            RouteSafetyAllowed = true,
        };
        NetherInteractiveFloorPreEntrySafetyInput preInput = new(
            NetherFloorNodeType.Recovery,
            FloorMasterId: 10,
            MapFloorRows: [new NetherFloorMasterBoundsRow(10, 0, 999)],
            EventRows: [new NetherFloorEventMasterRow(354, 10, 1, 402, 102, 700, 0)],
            EventPartRows:
            [
                new NetherFloorEventPartMasterRow(402, 4, 5, 0, 0, 0, 0, 0, 0, 0),
                new NetherFloorEventPartMasterRow(102, 1, 400, 0, 0, 0, 0, 0, 0, 0),
                new NetherFloorEventPartMasterRow(700, 7, 0, 0, 0, 0, 0, 0, 0, 0),
            ],
            CurrentErosion: 10,
            ActiveHpPermille: [1000],
            CurrentNetherGold: preEntrySnap.NetherGold,
            CurrentTreasureKeys: preEntrySnap.TreasureKeyCount,
            Settings: settings
        )
        {
            FloorNodeId = 10,
            FloorExtendId = 354,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 10,
            DifficultyErosionBonus = 0,
            CurrentCodes = preEntrySnap.Codes,
            CodeCapacity = 6,
        };
        NetherInteractiveFloorPreEntrySafetyResult preSafety = NetherInteractiveFloorPreEntrySafetyResult.Safe(
            new Dictionary<long, int> { [354] = 1 },
            new Dictionary<long, NetherInteractiveOptionProjection> { [354] = purificationProj },
            new NetherInteractiveWorstCaseProjection(-5, 0),
            new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>
            {
                [new NetherInteractiveEventOptionKey(354, 402, 1)] = purificationProj,
                [new NetherInteractiveEventOptionKey(354, 102, 2)] = restProj,
                [new NetherInteractiveEventOptionKey(354, 700, 3)] = transformProj,
            }
        );
        var interactive = new NetherRuntimeInteractivePreEntryInputsResult
        {
            IsSuccess = true,
            SnapshotFingerprint = preEntrySnap.Fingerprint,
            ByFloorNodeId = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
            {
                [10] = new NetherRuntimeInteractivePreEntryCaptureResult
                {
                    IsCaptured = true,
                    Input = preInput,
                    Safety = preSafety,
                },
            },
        };
        var visibleMap = new NetherStrategyVisibleMapEvidence(
            [current, recovery, boss],
            [
                new NetherStrategyVisibleContentRow(NetherStrategyVisibleContentKind.Battle, 30, 30, 0)
                {
                    MapFloorMasterId = 30,
                    BattleStageId = 30,
                    BattleType = (int)NetherFloorNodeType.Boss,
                    CodeDropRatio = 1000,
                },
            ]
        );
        var runtime = new NetherRuntimeRouteSafetyData
        {
            FloorBoundsByFloorId = new Dictionary<long, NetherFloorMasterBounds>
            {
                [1] = new(1, 0, 999, true, string.Empty),
                [10] = new(10, 0, 999, true, string.Empty),
                [30] = new(30, 0, 999, true, string.Empty),
            },
            VisibleMap = visibleMap,
            ActivePartyHp = new NetherActivePartyHpSafety(true, 1000, string.Empty)
            {
                LivingMembers = [new NetherActiveLivingMemberHp(1, 1000)],
            },
            ActiveCodeErosion = new NetherActiveCodeErosionProjection
            {
                ErosionProjectionKnown = true,
                CodeHash = "nether-codes:140024+130001",
                ErosionEffects = [new NetherCodeEffect(140024, NetherCodeEffectKind.ErosionAdditionUp, 5)],
                OptionalCategoryErosionEffects = [new NetherCodeEffect(130001, NetherCodeEffectKind.ErosionAdditionDown, 5)],
            },
            RecoveryTransformEligibility = new NetherCodeTransformEligibilityEvidence
            {
                IsKnown = true,
                StrategyMode = NetherStrategyMode.Equipment,
                EquipmentOptInEnabled = true,
                IsRecovery = true,
                DeterministicRecoveryChoicesHaveZeroValue = true,
                HardExcludedCodes = hardExclusions.HardExcludedCodes,
            },
        };
        NetherProductionRouteSafetyPlan plan = coordinator.Plan(
            preEntrySnap,
            effectiveMaximumDepth: 30,
            settings,
            runtime,
            interactive
        );
        Assert.True(
            plan.Route.SelectedNode?.NodeId == 10,
            $"selected={plan.Route.SelectedNode?.NodeId} reason={plan.Route.PauseReason} detail={plan.Route.PauseDetail} n10={plan.Context.DiagnosticDetail(10)} n30={plan.Context.DiagnosticDetail(30)}"
        );
        Assert.True(plan.RecoveryBranchSafetyByPartId.TryGetValue(700, out NetherRecoveryBranchSafetyEvidence? transformBranchProof));
        Assert.NotNull(transformBranchProof!.TransformEligibility);
        Assert.True(transformBranchProof.TransformEligibility!.IsKnown);
        Assert.False(transformBranchProof.TransformEligibility.DeterministicRecoveryChoicesHaveZeroValue);
    }
}
