#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class Nether2RuntimeIntegrationTests
{
    [Theory]
    [InlineData(110, 1, "Clear")]
    [InlineData(111, 1, "Clear")]
    [InlineData(110, 2, "Close")]
    [InlineData(111, 2, "Close")]
    [InlineData(109, 1, "None")]
    [InlineData(112, 1, "None")]
    [InlineData(0, 1, "None")]
    public void Battle_terminal_observation_accepts_nether1_and_nether2_only(
        int questType,
        int resultType,
        string expected
    )
    {
        bool isNether = questType is 110 or 111;
        Assert.Equal(isNether, NetherBattleTerminalObservationPolicy.IsNetherBattleQuestType(questType));
        Assert.Equal(expected, NetherBattleTerminalObservationPolicy.Classify(questType, resultType).ToString());
    }

    [Theory]
    [InlineData((int)NetherFloorNodeType.Roulette)]
    [InlineData((int)NetherFloorNodeType.GreedAltar)]
    public void Popup_dispatch_accepts_roulette_and_greed_altar_event_floors(int rawFloorType)
    {
        var snapshot = CreateNether2Snapshot(erosion: 40);
        var settings = CreateNether2Settings(maxErosionLimit: 250);
        var popup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Event,
            RawFloorType = rawFloorType,
            Options = new[]
            {
                new NetherEventOption(1, new[] { new NetherEffect(NetherEffectKind.NoOp, 0) })
                {
                    EventId = 80002,
                    EventPartId = 80002,
                    FloorId = 100,
                    NodeId = 100,
                },
            },
        };

        NetherPopupDispatchDecision decision = NetherPopupDispatchPolicy.Decide(snapshot, popup, settings);

        Assert.Equal(NetherPopupDispatchKind.NativeAction, decision.Kind);
        Assert.Equal(NetherActionKind.SelectEventOption, decision.Action.Kind);
        Assert.Equal(1, decision.Action.OptionNumber);
    }

    [Fact]
    public void Popup_dispatch_rejects_unknown_event_raw_floor_type_and_awaits_erosion_caution()
    {
        var snapshot = CreateNether2Snapshot(erosion: 40);
        var settings = CreateNether2Settings(maxErosionLimit: 250);

        NetherPopupDispatchDecision unknownFloor = NetherPopupDispatchPolicy.Decide(
            snapshot,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Event, RawFloorType = 99 },
            settings
        );
        Assert.Equal(NetherPopupDispatchKind.Pause, unknownFloor.Kind);
        Assert.Equal(NetherPauseReason.UnknownFloor, unknownFloor.PauseReason);

        NetherPopupDispatchDecision caution = NetherPopupDispatchPolicy.Decide(
            snapshot,
            new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.ErosionCaution },
            settings
        );
        Assert.Equal(NetherPopupDispatchKind.AwaitNativeFlow, caution.Kind);
    }

    [Fact]
    public void Popup_dispatch_handles_standalone_code_overflow_replace_and_fails_closed_when_unremovable()
    {
        var owned = new[]
        {
            new NetherCodeState(10001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1 },
            new NetherCodeState(115001, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, IsHappening = true },
        };
        var snapshot = CreateNether2Snapshot(erosion: 40) with { Codes = owned };
        var settings = CreateNether2Settings(maxErosionLimit: 250);

        NetherPopupDispatchDecision valid = NetherPopupDispatchPolicy.Decide(
            snapshot,
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.CodeOverflowReplace,
                OverflowAfterCodeId = 20001,
                OverflowReplaceCodeId = 10001,
                RemovableReplaceCodeIds = new HashSet<long> { 10001 },
            },
            settings
        );
        Assert.Equal(NetherPopupDispatchKind.NativeAction, valid.Kind);
        Assert.Equal(NetherActionKind.CodeOverflowReplace, valid.Action.Kind);
        Assert.Equal(20001, valid.Action.CodeId);
        Assert.Equal(10001, valid.Action.ReplaceCodeId);

        NetherPopupDispatchDecision blocked = NetherPopupDispatchPolicy.Decide(
            snapshot,
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.CodeOverflowReplace,
                OverflowAfterCodeId = 20001,
                OverflowReplaceCodeId = 115001,
                RemovableReplaceCodeIds = new HashSet<long> { 10001 },
            },
            settings
        );
        Assert.Equal(NetherPopupDispatchKind.Pause, blocked.Kind);
        Assert.Equal(NetherPauseReason.UnknownMasterData, blocked.PauseReason);
    }

    [Fact]
    public void Interactive_pre_entry_capture_accepts_roulette_greed_altar_int32_relations_and_event_part_fields()
    {
        var capture = new NetherRuntimeInteractivePreEntryInputCapture();
        var request = new NetherRuntimeInteractivePreEntryCaptureRequest(
            FloorModel: new FakeFloorModel(MNetherMapFloorId: 2001, ExtendId: 0, FloorType: (int)NetherFloorNodeType.Roulette),
            MapFloorRows: new[] { new FakeMapFloorRow(id: 2001, min_erosion_point: 0, max_erosion_point: 999) },
            EventRows: new[]
            {
                new FakeEventRow(
                    id: 715,
                    m_nether_map_floor_id: 2001,
                    weight: 100,
                    type: 9,
                    m_nether_floor_event_part_id_1: 80002,
                    m_nether_floor_event_part_id_2: 0,
                    m_nether_floor_event_part_id_3: 0,
                    m_nether_floor_event_part_id_4: 0
                ),
            },
            EventPartRows: new[]
            {
                new FakeEventPartRow(
                    id: 80002,
                    target_type_1: 0, select_parameter_1: 0,
                    target_type_2: 0, select_parameter_2: 0,
                    target_type_3: 0, select_parameter_3: 0,
                    content_type: 0, content_id: 0, amount: 0,
                    condition_type: 1, condition_parameter: 100,
                    success_event_part_id: 80003, failure_event_part_id: 80004,
                    m_nether_floor_event_part_content_id: 9001, m_nether_floor_event_part_amount: 2
                ),
            },
            CurrentErosion: 120,
            ActiveHpPermille: new[] { 1000 },
            CurrentNetherGold: 150,
            CurrentTreasureKeys: 1,
            Settings: CreateNether2Settings(maxErosionLimit: 250),
            CanCloseShop: true
        )
        {
            FloorNodeId = 2001,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 120,
            EventRelationRows = new[] { new FakeEventRelationRow(m_nether_map_floor_id: 2001, m_nether_floor_event_id: 715) },
        };

        NetherRuntimeInteractivePreEntryCaptureResult result = capture.Capture(request);

        Assert.True(result.IsCaptured, result.Detail);
        Assert.NotNull(result.Input);
        Assert.Equal(NetherFloorNodeType.Roulette, result.Input!.FloorKind);
        Assert.Equal(NetherRunKind.Nether2, result.Input.RunKind);
        Assert.Equal(120, result.Input.MaxErosionPoint);
        NetherFloorEventRelationMasterRow relation = Assert.Single(result.Input.EventRelationRows!);
        Assert.Equal(2001L, relation.MapFloorMasterId);
        Assert.Equal(715L, relation.EventId);
        NetherFloorEventPartMasterRow part = Assert.Single(result.Input.EventPartRows!);
        Assert.Equal(1, part.ConditionType);
        Assert.Equal(100, part.ConditionParameter);
        Assert.Equal(80003, part.SuccessEventPartId);
        Assert.Equal(80004, part.FailureEventPartId);
        Assert.Equal(9001, part.LotteryContentId);
        Assert.Equal(2, part.LotteryAmount);
    }

    [Fact]
    public void Route_safety_coordinator_allows_nether2_combat_above_100_erosion_with_difficulty_bonus_and_blocks_nether1()
    {
        var coordinator = new NetherRouteSafetyProductionCoordinator();
        var current = new NetherFloorNode(1, 0, 0, NetherFloorNodeType.Battle) { NodeId = 1, IsUnlocked = false };
        var battle = new NetherFloorNode(10, 1, 0, NetherFloorNodeType.Battle) { NodeId = 10, IsUnlocked = true, PreviousFloorIds = new[] { 1L } };
        var boss = new NetherFloorNode(30, 2, 0, NetherFloorNodeType.Boss) { NodeId = 30, IsUnlocked = false, PreviousFloorIds = new[] { 10L } };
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
                LivingMembers = new[] { new NetherActiveLivingMemberHp(1, 1000) },
            },
            ActiveCodeErosion = new NetherActiveCodeErosionProjection
            {
                ErosionProjectionKnown = true,
                CodeHash = "nether-codes:none",
                ErosionEffects = Array.Empty<NetherCodeEffect>(),
            },
        };

        NetherSnapshot nether2 = CreateNether2Snapshot(erosion: 110) with
        {
            DifficultyLevel = 1,
            DifficultyErosionBonus = 5,
            MasterMaxFloorLevel = 2,
            AuthoritativeBossFloorLevels = new[] { 2 },
            Floors = new[] { current, battle, boss },
            Characters = new[] { new NetherCharacterState(1, 1000, true) },
        };
        NetherProductionRouteSafetyPlan n2Plan = coordinator.Plan(
            nether2,
            effectiveMaximumDepth: 30,
            CreateNether2Settings(maxErosionLimit: 250),
            runtime
        );
        Assert.True(n2Plan.Context.HardSafeByFloorId[10], n2Plan.Context.DiagnosticDetail(10));
        Assert.Equal(10, n2Plan.Context.ProjectedErosionDeltaByFloorId[10]);

        NetherSnapshot nether1 = nether2 with
        {
            RunKind = NetherRunKind.Nether1,
            ErosionPoint = 100,
            MasterMaxFloorLevel = 150,
            DifficultyLevel = 0,
            DifficultyErosionBonus = 0,
        };
        NetherProductionRouteSafetyPlan n1Plan = coordinator.Plan(
            nether1,
            effectiveMaximumDepth: 150,
            new NetherAutoClimbSettings { StrategyMode = NetherStrategyMode.Equipment, SoftErosionLimit = 90 },
            runtime
        );
        Assert.False(n1Plan.Context.HardSafeByFloorId[10]);
    }

    [Fact]
    public void Cold_start_battle_result_model_resolves_nether2_type()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            var fakeController = new FakeBattleResultViewController(
                new FakeBattleResultModel(FakeNetherType.Nether2)
            );
            typeof(NetherRuntimeBridge)
                .GetField("_battleResultViewController", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(bridge, fakeController);

            MethodInfo resolve = typeof(NetherRuntimeBridge).GetMethod(
                "TryResolveNetherTypeRaw",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            object?[] args = [0, null, null];
            bool ok = (bool)resolve.Invoke(bridge, args)!;

            Assert.True(ok);
            Assert.Equal(2, (int)args[0]!);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Nether2_start_run_free_stack_settings_and_shop_bags_preserve_nether1_defaults()
    {
        NetherStartRunNativeInvocation invocation = NetherStartRunNativeBinding.ToNativeInvocation(
            new NetherStartRunNativeRequest(PartyNumber: 1, StartFloorLevel: 0, TicketCount: 1, DifficultyLevel: 2)
        );
        Assert.Equal(1, invocation.PartyNumber);
        Assert.Equal(1, invocation.UseTicket);
        Assert.Equal(0, invocation.StartFloorLevel);
        Assert.Equal(2, invocation.DifficultyLevel);

        Assert.Equal(4, NetherPlayResourcePolicy.GetAvailablePlayCount(NetherRunKind.Nether2, freePlayStack: 3, ticketCount: 1));
        Assert.Equal(1, NetherPlayResourcePolicy.GetAvailablePlayCount(NetherRunKind.Nether1, freePlayStack: 3, ticketCount: 1));
        var (usedFree, usedTicket) = NetherPlayResourcePolicy.SplitConsumption(NetherRunKind.Nether2, freePlayStack: 3, ticketCount: 1, amount: 1);
        Assert.Equal((1, 0), (usedFree, usedTicket));

        var settings = CreateNether2Settings(maxErosionLimit: 250);
        Assert.Equal(30, settings.EffectiveMaxDepth(NetherRunKind.Nether2));
        Assert.Equal(NetherTreasureMode.Avoid, settings.EffectiveTreasureMode(NetherRunKind.Nether2));
        Assert.Equal(250, settings.EffectiveErosionLimit(NetherRunKind.Nether2));
        Assert.Equal(150, settings.EffectiveMaxDepth(NetherRunKind.Nether1));
        Assert.Equal(NetherTreasureMode.KeyOnly, settings.EffectiveTreasureMode(NetherRunKind.Nether1));
        Assert.Equal(90, settings.EffectiveErosionLimit(NetherRunKind.Nether1));

        NetherShopContentMapResult shop = NetherShopContentMapper.Map(
            new[] { new NetherRawShopContent(1, 30, 210421, 300, true, 1) },
            new Dictionary<long, NetherShopItemMaster> { [210421] = new(210421, 91, NetherRewardRarity.Gold) },
            runKind: NetherRunKind.Nether2
        );
        Assert.True(shop.IsSuccess, shop.Detail);
        NetherShopContent bag = Assert.Single(shop.Contents);
        Assert.Equal(210421, bag.itemId);
        Assert.Equal(91, bag.itemType);
        Assert.Equal(300, bag.price);
    }

    [Fact]
    public void Transition_snapshot_cache_preserves_all_nine_nether2_fields()
    {
        var cache = new NetherTransitionSnapshotCache();
        NetherSnapshot full = CreateNether2Snapshot(erosion: 80) with
        {
            Floors = new[] { new NetherFloorNode(1, 0, 0, NetherFloorNodeType.Battle) { NodeId = 1 } },
            Characters = new[] { new NetherCharacterState(1, 1000, true) },
        };
        cache.ObserveFullSnapshot(full);

        var transition = new NetherAuthoritativeTransitionState
        {
            Status = NetherSessionStatus.Play,
            NetherId = 2,
            MapId = 2,
            CurrentFloorId = 1,
            FloorLevel = 0,
            FloorIndex = 0,
            ErosionPoint = 115,
            TicketCount = 1,
            TreasureKeyCount = 2,
            NetherGold = 250,
            CodeCapacity = 15,
            RunKind = NetherRunKind.Nether2,
            MaxErosionPoint = 115,
            DifficultyLevel = 2,
            MaxClearedDifficultyLevel = 1,
            FreePlayStack = 2,
            LastCodeLotteRarityType = 10,
            RouletteSuccessCount = 3,
            AvailableDifficultyLevels = new[] { 1, 2 },
            DifficultyErosionBonus = 5,
            MasterMaxFloorLevel = 30,
            AuthoritativeBossFloorLevels = new[] { 10, 20, 30 },
        };
        NetherRuntimeSnapshotResult composed = cache.TryCompose(transition, requireFreshBattleCharacters: false);

        Assert.True(composed.IsSuccess, composed.Detail);
        NetherSnapshot snap = composed.Snapshot!;
        Assert.Equal(NetherRunKind.Nether2, snap.RunKind);
        Assert.Equal(115, snap.MaxErosionPoint);
        Assert.Equal(2, snap.DifficultyLevel);
        Assert.Equal(1, snap.MaxClearedDifficultyLevel);
        Assert.Equal(2, snap.FreePlayStack);
        Assert.Equal(10, snap.LastCodeLotteRarityType);
        Assert.True(snap.IsPendingHappeningOffer);
        Assert.Equal(3, snap.RouletteSuccessCount);
        Assert.Equal(new[] { 1, 2 }, snap.AvailableDifficultyLevels);
        Assert.Equal(5, snap.DifficultyErosionBonus);
    }

    [Fact]
    public void Action_reconcile_policy_accepts_standalone_code_overflow_replace_stage()
    {
        NetherSnapshot before = CreateNether2Snapshot(erosion: 110) with
        {
            CodeCapacity = 2,
            CodeHash = "before",
            Codes = new[]
            {
                new NetherCodeState(10001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1 },
                new NetherCodeState(115001, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, IsHappening = true },
            },
        };
        NetherSnapshot after = before with
        {
            CodeHash = "after",
            Codes = new[]
            {
                new NetherCodeState(20001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1 },
                new NetherCodeState(115001, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, IsHappening = true },
            },
        };
        var stage = new NetherFloorPopupStage(
            PopupKind: NetherRuntimePopupKind.CodeOverflowReplace,
            ActionKind: NetherActionKind.CodeOverflowReplace,
            OwnerGeneration: 1,
            Sequence: 10,
            ExpectedAfterStatus: NetherSessionStatus.Play,
            OptionNumber: 0,
            ExpectedEffects: Array.Empty<NetherEffect>(),
            ContentId: 0,
            ContentAmount: 0,
            GoldCost: 0,
            CodeId: 20001,
            ReplaceCodeId: 10001
        );
        var action = new NetherPlannedAction(NetherActionKind.SelectFloor)
        {
            FloorId = 1,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
            OwnedPopupStages = new[] { stage },
        };

        Assert.Equal(NetherActionOutcome.Applied, NetherActionReconcilePolicy.Evaluate(action, before, after));
    }

    [Fact]
    public void Runtime_event_option_propagates_condition_type_and_parameter()
    {
        MethodInfo method = typeof(NetherRuntimeBridge).GetMethod(
            "RuntimeEventOption",
            BindingFlags.Static | BindingFlags.NonPublic
        )!;
        var option = (NetherEventOption)method.Invoke(
            null,
            [
                80011L,
                80011L,
                1,
                new[] { new NetherEffect(NetherEffectKind.NoOp, 0) },
                true,
                string.Empty,
                1,
                50,
            ]
        )!;

        Assert.Equal(1, option.ConditionType);
        Assert.Equal(50, option.ConditionParameter);
    }

    [Fact]
    public void Continue_runtime_coordinator_passes_nether2_run_kind_for_free_stack_settlement()
    {
        var state = new NetherAutoClimbStateMachine();
        NetherSnapshot before = CreateNether2Snapshot(erosion: 40) with
        {
            Status = NetherSessionStatus.Sleep,
            FloorLevel = 10,
            FreePlayStack = 3,
            TicketCount = 1,
            Floors = new[] { new NetherFloorNode(10, 10, 0, NetherFloorNodeType.Boss) { NodeId = 10 } },
        };
        var action = new NetherPlannedAction(NetherActionKind.Continue)
        {
            ExpectedBeforeStatus = NetherSessionStatus.Sleep,
            ExpectedAfterStatus = NetherSessionStatus.Play,
            ExpectedMapId = 2,
            ExpectedFloorId = 11,
            ExpectedSegmentFloorLevel = 10,
            TicketCount = 1,
            TicketCost = 1,
        };
        state.Toggle(isInNether: true);
        state.ObserveStable(before.Fingerprint);
        Assert.True(state.TryBegin(action, before.Fingerprint));
        var after = before with
        {
            Status = NetherSessionStatus.Play,
            MapId = 2,
            CurrentFloorId = 11,
            FloorLevel = 10,
            FreePlayStack = 2,
            TicketCount = 1,
        };
        var driver = new NoOpContinueDriver(after);
        var coordinator = new NetherContinueSceneRuntimeCoordinator(state, driver, maximumMissingTicks: 3);

        Assert.True(coordinator.Begin(action, before, ownerGeneration: 1));
        NetherContinueSceneStep completed = default;
        for (int i = 0; i < 6 && completed.Kind != NetherContinueSceneStepKind.Complete; i++)
            completed = coordinator.Pump();
        Assert.True(completed.Kind == NetherContinueSceneStepKind.Complete, completed.Detail);
        Assert.Equal(2, completed.Snapshot!.FreePlayStack);
        Assert.Equal(1, completed.Snapshot.TicketCount);
    }

    [Fact]
    public void Poll_native_flow_drives_standalone_code_overflow_replace_without_floor_parent()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            var tabGroup = new FakeTabGroupView { CurrentIndex = 0 };
            var controller = new FakeOverflowListController();
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            FieldInfo stageField = typeof(NetherRuntimeBridge).GetField("_standaloneOverflowStage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Type stageEnum = stageField.FieldType;

            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            SetField("_standaloneOverflowStage", Enum.Parse(stageEnum, "AwaitingTabActivation"));
            SetField("_standaloneOverflowListSequence", 10L);
            SetField("_standaloneOverflowAfterCodeId", 20001L);
            SetField("_standaloneOverflowRemoveCodeId", 10001L);
            SetField("_standaloneOverflowTabIndex", 1);
            SetField("_standaloneOverflowModelIndex", 2);
            SetField("_standaloneOverflowTabGroup", tabGroup);
            SetField("_standaloneOverflowController", controller);

            // Tick 1: waiting for tab activation.
            NetherNativeActionResult waitingTab = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.Started, waitingTab.Kind);
            Assert.Equal("awaiting-standalone-overflow-tab-activation", waitingTab.Detail);

            // Tick 2: tab activated -> selects thumbnail + invokes void OnClickReplace -> awaits confirm popup.
            tabGroup.CurrentIndex = 1;
            NetherNativeActionResult toConfirm = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.Started, toConfirm.Kind);
            Assert.Equal("awaiting-standalone-overflow-confirm-popup", toConfirm.Detail);
            Assert.Equal(2, controller.LastThumbnailIndex);
            Assert.Equal(1, controller.ReplaceClickCount);

            // Tick 3: confirm popup registered -> invokes _onCompleted(true) -> awaits complete popup.
            bool? confirmedValue = null;
            var confirmController = new FakeReplaceConfirmController(10001, 20001, value => confirmedValue = value);
            object confirmReg = Activator.CreateInstance(
                regType,
                [confirmController, new object(), null, 11L, NetherActionKind.None, 0L, 0L, true]
            )!;
            SetField("_codeReplacementConfirmPopup", confirmReg);
            NetherNativeActionResult toComplete = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.Started, toComplete.Kind);
            Assert.Equal("awaiting-standalone-overflow-complete-popup", toComplete.Detail);
            Assert.True(confirmedValue);

            // Tick 4: complete popup registered with mismatched IDs -> fails closed.
            bool closed = false;
            object mismatchCompleteReg = Activator.CreateInstance(
                regType,
                [new FakeReplaceCompleteController(99999, 20001), new object(), (Action)(() => closed = true), 12L, NetherActionKind.None, 0L, 0L, true]
            )!;
            SetField("_codeReplacementCompletePopup", mismatchCompleteReg);
            NetherNativeActionResult mismatch = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, mismatch.Kind);
            Assert.Equal("standalone-code-overflow-complete-mismatch", mismatch.Detail);
            Assert.False(closed);

            // Tick 5: complete popup registered with exact matching IDs -> invokes Close -> Completed.
            object validCompleteReg = Activator.CreateInstance(
                regType,
                [new FakeReplaceCompleteController(10001, 20001), new object(), (Action)(() => closed = true), 13L, NetherActionKind.None, 0L, 0L, true]
            )!;
            SetField("_codeReplacementCompletePopup", validCompleteReg);
            NetherNativeActionResult completed = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.Completed, completed.Kind);
            Assert.Equal("standalone-code-overflow-replace-completed", completed.Detail);
            Assert.True(closed);
            Assert.Equal("Idle", stageField.GetValue(bridge)!.ToString());
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Floor_transaction_composer_and_stage_bridge_entry_compose_and_dispatch_code_overflow_replace()
    {
        var parent = new NetherPlannedAction(NetherActionKind.SelectFloor)
        {
            FloorId = 10,
            FloorLevel = 3,
            FloorIndex = 0,
            ExpectedBeforeStatus = NetherSessionStatus.Play,
            ExpectedAfterStatus = NetherSessionStatus.Play,
        };
        var popup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            OwnerAction = NetherActionKind.SelectFloor,
            OwnerGeneration = 5,
            Sequence = 20,
            OverflowAfterCodeId = 20001,
            OverflowReplaceCodeId = 10001,
        };
        var child = new NetherPlannedAction(NetherActionKind.CodeOverflowReplace)
        {
            CodeId = 20001,
            ReplaceCodeId = 10001,
        };

        Assert.True(NetherFloorActionTransactionComposer.TryCompose(parent, popup, child, out NetherPlannedAction composed));
        Assert.True(NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(composed));
        Assert.Single(composed.OwnedPopupStages);

        var entry = new NetherOwnedPopupStageBridgeEntry(new FakeStagePort());
        NetherPlannedAction? dispatched = null;
        NetherNativeActionResult result = entry.Dispatch(
            parent,
            popup,
            child,
            _ => NetherNativeActionResult.Rejected("wrong-event"),
            () => NetherNativeActionResult.Rejected("wrong-shop"),
            _ => NetherNativeActionResult.Rejected("wrong-code"),
            overflow =>
            {
                dispatched = overflow;
                return NetherNativeActionResult.Started("overflow-started");
            }
        );

        Assert.Equal(NetherNativeActionResultKind.Started, result.Kind);
        Assert.Equal("overflow-started", result.Detail);
        Assert.Equal(20001, dispatched!.Value.CodeId);
        Assert.Equal(10001, dispatched.Value.ReplaceCodeId);
    }

    [Fact]
    public void Continue_gamble_round_observation_resynchronizes_owned_popup_registry_sequence()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            var controller = new object();
            var popup = new object();
            NetherPopupOwnershipRegistry registry = (NetherPopupOwnershipRegistry)typeof(NetherRuntimeBridge)
                .GetField("_popupOwnership", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(bridge)!;
            registry.BeginOwner(NetherActionKind.SelectFloor, 7);
            NetherPopupOwnership initial = registry.Register(popup, NetherActionKind.SelectFloor, 7);

            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            object reg = Activator.CreateInstance(
                regType,
                [controller, popup, null, initial.Sequence, NetherActionKind.SelectFloor, 7L, 1L, true]
            )!;
            FieldInfo eventField = typeof(NetherRuntimeBridge).GetField("_eventPopup", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo seqField = typeof(NetherRuntimeBridge).GetField("_popupSequence", BindingFlags.Instance | BindingFlags.NonPublic)!;
            seqField.SetValue(bridge, initial.Sequence);
            eventField.SetValue(bridge, reg);

            MethodInfo observe = typeof(NetherRuntimeBridge).GetMethod(
                "ObserveContinueGambleRoundCore",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            observe.Invoke(bridge, [controller]);

            object updated = eventField.GetValue(bridge)!;
            long updatedSequence = (long)regType.GetProperty("Sequence")!.GetValue(updated)!;
            Assert.True(registry.TryGetOwned(NetherActionKind.SelectFloor, 7, out NetherPopupOwnership owned));
            Assert.Equal(owned.Sequence, updatedSequence);
            Assert.True(updatedSequence > initial.Sequence);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Theory]
    [InlineData("BattleSettlement")]
    [InlineData("RecoveredCodeOffer")]
    public void Battle_result_and_recovered_code_coordinator_handles_overflow_replace_with_zero_candidates(
        string ownerActionName
    )
    {
        NetherActionKind ownerAction = Enum.Parse<NetherActionKind>(ownerActionName);
        var coordinator = new NetherBattleResultCodeCoordinator(expectedOwnerAction: ownerAction);
        NetherSnapshot snapshot = CreateNether2Snapshot(erosion: 40) with
        {
            CodeCapacity = 2,
            Codes =
            [
                new NetherCodeState(10001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 10, IsKnown = true },
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
            ],
        };
        var overflowPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            RuntimeGeneration = 1,
            OwnerAction = ownerAction,
            OwnerGeneration = 9,
            Sequence = 42,
            OverflowAfterCodeId = 20001,
            RemovableReplaceCodeIds = new HashSet<long> { 10001, 10002 },
        };
        var driver = new FakeBattleResultCodeDriver(snapshot)
        {
            Candidates = new NetherRuntimeCodeCandidatesResult(Array.Empty<NetherCodeCandidate>(), true, string.Empty),
            PopupResult = NetherRuntimePopupResult.Success(overflowPopup),
            PollStep = NetherBattleResultCodeNativeStep.ReloadReady("code-overflow-replace-completed"),
        };

        // Tick 1: dispatches forced overflow replace despite 0 candidates.
        NetherBattleResultCodeStep tick1 = coordinator.Pump(driver, CreateNether2Settings(200), lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherBattleResultCodeStepKind.AwaitingNative, tick1.Kind);
        Assert.NotNull(driver.InvokedAction);
        Assert.Equal(NetherActionKind.CodeOverflowReplace, driver.InvokedAction!.Value.Kind);
        Assert.Equal(20001, driver.InvokedAction.Value.CodeId);
        Assert.Equal(10001, driver.InvokedAction.Value.ReplaceCodeId);

        // Tick 2: native poll finishes overflow replace -> ReloadReady resets _nativeInFlight.
        NetherBattleResultCodeStep tick2 = coordinator.Pump(driver, CreateNether2Settings(200), lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherBattleResultCodeStepKind.ReloadReady, tick2.Kind);

        // Tick 3: popup gone and still 0 candidates -> completes cleanly without deadlock.
        driver.PopupResult = NetherRuntimePopupResult.Pending(
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.CodeOffer,
                RuntimeGeneration = 1,
                OwnerAction = ownerAction,
                OwnerGeneration = 9,
                Sequence = 0,
            },
            "awaiting-code-select"
        );
        NetherBattleResultCodeStep tick3 = coordinator.Pump(driver, CreateNether2Settings(200), lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherBattleResultCodeStepKind.Completed, tick3.Kind);
        Assert.Equal("battle-result-no-code-offer", tick3.Detail);
    }

    [Fact]
    public void Battle_result_code_coordinator_handles_overflow_replace_then_code_offer()
    {
        var coordinator = new NetherBattleResultCodeCoordinator(expectedOwnerAction: NetherActionKind.BattleSettlement);
        NetherSnapshot snapshot = CreateNether2Snapshot(erosion: 40) with
        {
            CodeCapacity = 2,
            Codes =
            [
                new NetherCodeState(10001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 10, IsKnown = true },
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
            ],
        };
        var overflowPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            RuntimeGeneration = 1,
            OwnerAction = NetherActionKind.BattleSettlement,
            OwnerGeneration = 5,
            Sequence = 10,
            OverflowAfterCodeId = 20001,
            RemovableReplaceCodeIds = new HashSet<long> { 10001, 10002 },
        };
        var driver = new FakeBattleResultCodeDriver(snapshot)
        {
            Candidates = new NetherRuntimeCodeCandidatesResult(
                [new NetherCodeCandidate(30001, NetherCodeFamily.Rush, 1) { IsKnown = true }],
                true,
                string.Empty
            ),
            PopupResult = NetherRuntimePopupResult.Success(overflowPopup),
            PollStep = NetherBattleResultCodeNativeStep.ReloadReady("code-overflow-replace-completed"),
        };

        NetherBattleResultCodeStep tick1 = coordinator.Pump(driver, CreateNether2Settings(200), lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherBattleResultCodeStepKind.AwaitingNative, tick1.Kind);
        Assert.Equal(NetherActionKind.CodeOverflowReplace, driver.InvokedAction!.Value.Kind);

        NetherBattleResultCodeStep tick2 = coordinator.Pump(driver, CreateNether2Settings(200), lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherBattleResultCodeStepKind.ReloadReady, tick2.Kind);

        // Next tick sees the pending CodeOffer popup and awaits it cleanly.
        driver.PopupResult = NetherRuntimePopupResult.Pending(
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.CodeOffer,
                RuntimeGeneration = 1,
                OwnerAction = NetherActionKind.BattleSettlement,
                OwnerGeneration = 5,
                Sequence = 11,
            },
            "code-offer-pending"
        );
        NetherBattleResultCodeStep tick3 = coordinator.Pump(driver, CreateNether2Settings(200), lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherBattleResultCodeStepKind.AwaitingPopup, tick3.Kind);
    }

    [Fact]
    public void Try_get_battle_result_and_recovered_code_popup_surfaces_initializing_standalone_overflow_replace()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            var controller = new FakeOverflowPopupController(popupType: 2, canCancelReplace: false, afterMNetherCodeId: 20001);
            SetField("_runtimeGeneration", 3L);

            // BattleSettlement owner with only _codeListPopup registered (no _codeSelectPopup):
            // TryGetBattleResultCodePopup routes _codeListPopup into TryMapPopupRegistration instead
            // of returning pending/missing CodeOffer.
            SetField("_battleResultCodeGeneration", 8L);
            object battleReg = Activator.CreateInstance(
                regType,
                [controller, new object(), null, 12L, NetherActionKind.BattleSettlement, 8L, 3L, true]
            )!;
            SetField("_codeListPopup", battleReg);
            NetherRuntimePopupResult battlePopup = bridge.TryGetBattleResultCodePopup();
            Assert.False(battlePopup.IsSuccess);
            Assert.StartsWith("unsupported-native-popup-controller:", battlePopup.Detail);

            // MapCodeReplacePopup itself gates on PollCodeListInitializationTask and returns
            // Pending(CodeOverflowReplace) with the full owner tuple.
            MethodInfo mapReplace = typeof(NetherRuntimeBridge).GetMethod(
                "MapCodeReplacePopup",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            NetherRuntimePopupResult mappedBattle = (NetherRuntimePopupResult)mapReplace.Invoke(bridge, [battleReg])!;
            Assert.True(mappedBattle.IsPending);
            Assert.Equal(NetherRuntimePopupKind.CodeOverflowReplace, mappedBattle.Popup!.Kind);
            Assert.Equal(NetherActionKind.BattleSettlement, mappedBattle.Popup.OwnerAction);
            Assert.Equal(8L, mappedBattle.Popup.OwnerGeneration);
            Assert.Equal(12L, mappedBattle.Popup.Sequence);
            Assert.StartsWith("code-list-initializing:", mappedBattle.Detail);

            // RecoveredCodeOffer owner with only _codeListPopup registered.
            SetField("_startStatusCodeGeneration", 11L);
            object recoveredReg = Activator.CreateInstance(
                regType,
                [controller, new object(), null, 15L, NetherActionKind.RecoveredCodeOffer, 11L, 3L, true]
            )!;
            SetField("_codeListPopup", recoveredReg);
            NetherRuntimePopupResult recoveredPopup = bridge.TryGetRecoveredCodePopup();
            Assert.False(recoveredPopup.IsSuccess);
            Assert.StartsWith("unsupported-native-popup-controller:", recoveredPopup.Detail);

            NetherRuntimePopupResult mappedRecovered = (NetherRuntimePopupResult)mapReplace.Invoke(bridge, [recoveredReg])!;
            Assert.True(mappedRecovered.IsPending);
            Assert.Equal(NetherRuntimePopupKind.CodeOverflowReplace, mappedRecovered.Popup!.Kind);
            Assert.Equal(NetherActionKind.RecoveredCodeOffer, mappedRecovered.Popup.OwnerAction);
            Assert.Equal(11L, mappedRecovered.Popup.OwnerGeneration);
            Assert.Equal(15L, mappedRecovered.Popup.Sequence);
            Assert.StartsWith("code-list-initializing:", mappedRecovered.Detail);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Execute_standalone_overflow_replace_gates_on_code_list_initialization_task()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            var controller = new FakeOverflowPopupController(popupType: 2, canCancelReplace: false, afterMNetherCodeId: 20001);
            SetField("_codeListPopup", Activator.CreateInstance(
                regType,
                [controller, new object(), null, 12L, NetherActionKind.SelectFloor, 4L, 1L, true]
            )!);

            MethodInfo exec = typeof(NetherRuntimeBridge).GetMethod(
                "ExecuteStandaloneCodeOverflowReplace",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            var action = new NetherPlannedAction(NetherActionKind.CodeOverflowReplace)
            {
                CodeId = 20001,
                ReplaceCodeId = 10001,
            };
            NetherNativeActionResult result = (NetherNativeActionResult)exec.Invoke(bridge, [action])!;
            Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, result.Kind);
            Assert.StartsWith("code-list-not-initialized:", result.Detail);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Theory]
    [InlineData("BattleSettlement")]
    [InlineData("RecoveredCodeOffer")]
    public void Owned_popup_stage_bridge_adapter_allows_code_overflow_replace_for_result_and_recovered_owners(
        string ownerActionName
    )
    {
        NetherActionKind ownerAction = Enum.Parse<NetherActionKind>(ownerActionName);
        var adapter = new FakeOwnedPopupStageBridgeAdapter();
        var parent = new NetherPlannedAction(ownerAction);
        var popup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            RuntimeGeneration = 1,
            OwnerAction = ownerAction,
            OwnerGeneration = 5,
            Sequence = 10,
            OverflowAfterCodeId = 20001,
            OverflowReplaceCodeId = 10001,
        };
        var action = new NetherPlannedAction(NetherActionKind.CodeOverflowReplace)
        {
            CodeId = 20001,
            ReplaceCodeId = 10001,
        };

        NetherNativeActionResult allowed = adapter.InvokeOwnedPopup(parent, popup, action);
        Assert.Equal(NetherNativeActionResultKind.Started, allowed.Kind);
        Assert.Equal("overflow-dispatched", allowed.Detail);
        Assert.Equal(20001, adapter.LastOverflowAction!.Value.CodeId);
        Assert.Equal(10001, adapter.LastOverflowAction.Value.ReplaceCodeId);

        // Mismatched action kind on CodeOverflowReplace popup remains rejected.
        NetherNativeActionResult rejected = adapter.InvokeOwnedPopup(
            parent,
            popup,
            new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 20001 }
        );
        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, rejected.Kind);
        Assert.Equal("invalid-owned-popup-parent", rejected.Detail);
    }

    [Fact]
    public void Completed_standalone_overflow_replace_is_not_resurfaced_from_closing_code_list_popup()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            FieldInfo stageField = typeof(NetherRuntimeBridge).GetField("_standaloneOverflowStage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo completedSeqField = typeof(NetherRuntimeBridge).GetField("_completedStandaloneOverflowListSequence", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            var controller = new FakeOverflowPopupController(popupType: 2, canCancelReplace: false, afterMNetherCodeId: 20001);
            object listReg = Activator.CreateInstance(
                regType,
                [controller, new object(), null, 12L, NetherActionKind.BattleSettlement, 8L, 3L, true]
            )!;
            bool closed = false;
            object completeReg = Activator.CreateInstance(
                regType,
                [new FakeReplaceCompleteController(10001, 20001), new object(), (Action)(() => closed = true), 13L, NetherActionKind.BattleSettlement, 8L, 3L, true]
            )!;

            SetField("_runtimeGeneration", 3L);
            SetField("_battleResultCodeGeneration", 8L);
            SetField("_startStatusCodeGeneration", 8L);
            SetField("_codeListPopup", listReg);
            SetField("_standaloneOverflowStage", Enum.Parse(stageField.FieldType, "AwaitingReplaceCompletePopup"));
            SetField("_standaloneOverflowListSequence", 12L);
            SetField("_standaloneOverflowAfterCodeId", 20001L);
            SetField("_standaloneOverflowRemoveCodeId", 10001L);
            SetField("_codeReplacementCompletePopup", completeReg);

            NetherNativeActionResult completed = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.Completed, completed.Kind);
            Assert.True(closed);
            Assert.Equal(12L, (long)completedSeqField.GetValue(bridge)!);
            Assert.Null(typeof(NetherRuntimeBridge).GetField("_codeListPopup", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bridge));

            // Even if the closing popup re-appears with the same sequence, it is ignored.
            SetField("_codeListPopup", listReg);
            NetherRuntimePopupResult battleAfter = bridge.TryGetBattleResultCodePopup();
            Assert.NotEqual(NetherRuntimePopupKind.CodeOverflowReplace, battleAfter.Popup?.Kind);
            Assert.DoesNotContain("unsupported-native-popup-controller:", battleAfter.Detail);

            object recoveredListReg = Activator.CreateInstance(
                regType,
                [controller, new object(), null, 12L, NetherActionKind.RecoveredCodeOffer, 8L, 3L, true]
            )!;
            SetField("_codeListPopup", recoveredListReg);
            NetherRuntimePopupResult recoveredAfter = bridge.TryGetRecoveredCodePopup();
            Assert.NotEqual(NetherRuntimePopupKind.CodeOverflowReplace, recoveredAfter.Popup?.Kind);
            Assert.DoesNotContain("unsupported-native-popup-controller:", recoveredAfter.Detail);

            MethodInfo mapReplace = typeof(NetherRuntimeBridge).GetMethod(
                "MapCodeReplacePopup",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            NetherRuntimePopupResult mappedStale = (NetherRuntimePopupResult)mapReplace.Invoke(bridge, [listReg])!;
            Assert.False(mappedStale.IsSuccess);
            Assert.Equal("standalone-code-overflow-replace-already-completed", mappedStale.Detail);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Unregister_floor_selection_and_controller_replacement_reset_completed_overflow_sequence()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            FieldInfo completedSeqField = typeof(NetherRuntimeBridge).GetField("_completedStandaloneOverflowListSequence", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            // (a) Controller replacement resets _completedStandaloneOverflowListSequence.
            SetField("_completedStandaloneOverflowListSequence", 3L);
            MethodInfo clearForReplace = typeof(NetherRuntimeBridge).GetMethod(
                "ClearRuntimePopupRegistrationsForControllerReplacementCore",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            clearForReplace.Invoke(bridge, null);
            Assert.Equal(0L, (long)completedSeqField.GetValue(bridge)!);

            // (b) UnregisterFloorSelectionCore resets _completedStandaloneOverflowListSequence so
            // a subsequent BattleSettlement overflow popup with Sequence = 1 is NOT falsely rejected.
            var floorController = new object();
            SetField("_floorSelectionController", floorController);
            SetField("_runtimeGeneration", 3L);
            SetField("_completedStandaloneOverflowListSequence", 3L);
            MethodInfo unregister = typeof(NetherRuntimeBridge).GetMethod(
                "UnregisterFloorSelectionCore",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            unregister.Invoke(bridge, [floorController]);
            Assert.Equal(0L, (long)completedSeqField.GetValue(bridge)!);

            var overflowController = new FakeOverflowPopupController(popupType: 2, canCancelReplace: false, afterMNetherCodeId: 20001);
            object battleListReg = Activator.CreateInstance(
                regType,
                [overflowController, new object(), null, 1L, NetherActionKind.BattleSettlement, 4L, 3L, true]
            )!;
            SetField("_battleResultCodeGeneration", 4L);
            SetField("_codeListPopup", battleListReg);

            NetherRuntimePopupResult battlePopup = bridge.TryGetBattleResultCodePopup();
            Assert.StartsWith("unsupported-native-popup-controller:", battlePopup.Detail);

            MethodInfo mapReplace = typeof(NetherRuntimeBridge).GetMethod(
                "MapCodeReplacePopup",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            NetherRuntimePopupResult mappedBattle = (NetherRuntimePopupResult)mapReplace.Invoke(bridge, [battleListReg])!;
            Assert.True(mappedBattle.IsPending);
            Assert.Equal(NetherRuntimePopupKind.CodeOverflowReplace, mappedBattle.Popup!.Kind);
            Assert.Equal(NetherActionKind.BattleSettlement, mappedBattle.Popup.OwnerAction);
            Assert.Equal(1L, mappedBattle.Popup.Sequence);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Owned_select_floor_registration_advances_sequence_past_unowned_overflow_popup()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            NetherPopupOwnershipRegistry registry = (NetherPopupOwnershipRegistry)typeof(NetherRuntimeBridge)
                .GetField("_popupOwnership", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(bridge)!;

            // Unowned overflow completed at sequence 5 in the same generation.
            SetField("_runtimeGeneration", 2L);
            SetField("_popupSequence", 5L);
            SetField("_completedStandaloneOverflowListSequence", 5L);

            // Start a SelectFloor owner and register a popup via RegisterPopupCore.
            long generation = registry.BeginOwner(NetherActionKind.SelectFloor);
            SetField("_floorParentAction", new NetherPlannedAction(NetherActionKind.SelectFloor));
            SetField("_floorParentGeneration", generation);

            var overflowController = new FakeOverflowPopupController(popupType: 2, canCancelReplace: false, afterMNetherCodeId: 20001);
            var popup = new object();
            MethodInfo registerPopup = typeof(NetherRuntimeBridge).GetMethod(
                "RegisterPopupCore",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            registerPopup.Invoke(bridge, [overflowController, popup, null]);

            Assert.True(registry.TryGetOwned(NetherActionKind.SelectFloor, generation, out NetherPopupOwnership owned));
            Assert.True(owned.Sequence > 5L);

            object ownedListReg = Activator.CreateInstance(
                regType,
                [overflowController, popup, null, owned.Sequence, NetherActionKind.SelectFloor, generation, 2L, true]
            )!;
            MethodInfo mapReplace = typeof(NetherRuntimeBridge).GetMethod(
                "MapCodeReplacePopup",
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            NetherRuntimePopupResult mapped = (NetherRuntimePopupResult)mapReplace.Invoke(bridge, [ownedListReg])!;
            Assert.True(mapped.IsPending);
            Assert.Equal(NetherRuntimePopupKind.CodeOverflowReplace, mapped.Popup!.Kind);
            Assert.Equal(owned.Sequence, mapped.Popup.Sequence);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Recovered_code_coordinator_reconciles_overflow_replace_alone(bool useCheckpointHandoff)
    {
        var coordinator = new NetherRecoveredCodeOfferCoordinator();
        NetherSnapshot before = CreateNether2Snapshot(erosion: 40) with
        {
            CodeCapacity = 2,
            CodeReloadCount = 1,
            CodeHash = "before",
            Codes =
            [
                new NetherCodeState(10001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 10, IsKnown = true },
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
            ],
        };
        NetherSnapshot after = before with
        {
            Status = useCheckpointHandoff ? NetherSessionStatus.Sleep : NetherSessionStatus.Play,
            CodeHash = "after",
            Codes =
            [
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
            ],
        };
        var overflowPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            RuntimeGeneration = 1,
            OwnerAction = NetherActionKind.RecoveredCodeOffer,
            OwnerGeneration = 3,
            Sequence = 10,
            OverflowAfterCodeId = 20001,
            RemovableReplaceCodeIds = new HashSet<long> { 10001, 10002 },
        };
        var driver = new FakeRecoveredCodeOfferDriver(before, after)
        {
            PopupResult = NetherRuntimePopupResult.Success(overflowPopup),
            Candidates = new NetherRuntimeCodeCandidatesResult(Array.Empty<NetherCodeCandidate>(), true, string.Empty),
            PollCodeStep = NetherBattleResultCodeNativeStep.ReloadReady("code-overflow-replace-completed"),
            ParentStep = useCheckpointHandoff
                ? NetherNativeActionResult.Started("parent-checkpoint-waiting")
                : NetherNativeActionResult.UnknownOutcome("pooled-unitask-faulted"),
            CheckpointObservation = useCheckpointHandoff
                ? NetherRecoveredCheckpointObservation.Ready(after, "sleep-ready")
                : NetherRecoveredCheckpointObservation.NotObserved("unused"),
        };

        NetherAutoClimbSettings settings = CreateNether2Settings(200);
        // Tick 1: dispatches CodeOverflowReplace.
        Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingNative, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);
        // Tick 2: ReloadReady resets child in-flight.
        Assert.Equal(NetherRecoveredCodeOfferStepKind.ReloadReady, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);
        // Tick 3: popup gone + 0 candidates -> advances to Parent.
        driver.PopupResult = NetherRuntimePopupResult.Pending(
            new NetherRuntimePopupContext
            {
                Kind = NetherRuntimePopupKind.CodeOffer,
                RuntimeGeneration = 1,
                OwnerAction = NetherActionKind.RecoveredCodeOffer,
                OwnerGeneration = 3,
                Sequence = 0,
            },
            "none"
        );
        Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingParent, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);

        if (useCheckpointHandoff)
        {
            NetherRecoveredCodeOfferStep handoff = coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true);
            Assert.Equal(NetherRecoveredCodeOfferStepKind.CheckpointReady, handoff.Kind);
            Assert.True(driver.HandoffPrepared);
        }
        else
        {
            Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingRefresh, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);
            NetherRecoveredCodeOfferStep completed = coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true);
            Assert.Equal(NetherRecoveredCodeOfferStepKind.Completed, completed.Kind);
            Assert.Equal(NetherActionOutcome.Applied, completed.ReconcileDiagnostic!.Value.Outcome);
        }
    }

    [Fact]
    public void Recovered_code_coordinator_reconciles_overflow_replace_then_select_code_unknown_outcome()
    {
        var coordinator = new NetherRecoveredCodeOfferCoordinator();
        NetherSnapshot before = CreateNether2Snapshot(erosion: 40) with
        {
            CodeCapacity = 2,
            CodeReloadCount = 1,
            CodeHash = "before",
            Codes =
            [
                new NetherCodeState(10001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 10, IsKnown = true },
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
            ],
        };
        NetherSnapshot after = before with
        {
            CodeHash = "after",
            Codes =
            [
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
                new NetherCodeState(20001, NetherCodeFamily.Rush, 2) { PossessionAmount = 2, MaxLevel = 3, Power = 40, IsKnown = true },
            ],
        };
        var overflowPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            RuntimeGeneration = 1,
            OwnerAction = NetherActionKind.RecoveredCodeOffer,
            OwnerGeneration = 3,
            Sequence = 10,
            OverflowAfterCodeId = 20001,
            RemovableReplaceCodeIds = new HashSet<long> { 10001, 10002 },
        };
        var offerPopup = new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOffer,
            RuntimeGeneration = 1,
            OwnerAction = NetherActionKind.RecoveredCodeOffer,
            OwnerGeneration = 3,
            Sequence = 11,
        };
        var driver = new FakeRecoveredCodeOfferDriver(before, after)
        {
            PopupResult = NetherRuntimePopupResult.Success(overflowPopup),
            Candidates = new NetherRuntimeCodeCandidatesResult(
                [new NetherCodeCandidate(20001, NetherCodeFamily.Rush, 2) { IsKnown = true, EffectSemanticsKnown = true, Power = 40 }],
                true,
                string.Empty
            ),
            PolicyEvidence = new NetherCodePolicyEvidence
            {
                MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
                {
                    [20001] = new() { IsKnown = true },
                },
                ErosionHorizonKnown = true,
                ProjectedMinimumErosion = 40,
            },
            PollCodeStep = NetherBattleResultCodeNativeStep.ReloadReady("code-overflow-replace-completed"),
            ParentStep = NetherNativeActionResult.UnknownOutcome("pooled-unitask-faulted"),
        };

        NetherAutoClimbSettings settings = CreateNether2Settings(200);
        // Step 1: CodeOverflowReplace(20001, replace: 10001).
        Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingNative, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);
        Assert.Equal(NetherRecoveredCodeOfferStepKind.ReloadReady, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);

        // Step 2: after overflow completes on the server, live snapshot holds [10002, 20001 (Lv.1)]
        // with spare capacity so Equipment selects the in-place upgrade SelectCode(20001) Lv.1 -> Lv.2.
        driver.BeforeSnapshot = before with
        {
            CodeCapacity = 3,
            Codes =
            [
                new NetherCodeState(10002, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 50, IsKnown = true },
                new NetherCodeState(20001, NetherCodeFamily.Rush, 1) { PossessionAmount = 1, MaxLevel = 3, Power = 40, IsKnown = true },
            ],
        };
        driver.PopupResult = NetherRuntimePopupResult.Success(offerPopup);
        driver.PollCodeStep = NetherBattleResultCodeNativeStep.Completed("select-completed");
        NetherRecoveredCodeOfferStep selectInvoke = coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingNative, selectInvoke.Kind);
        Assert.Equal(NetherActionKind.SelectCode, selectInvoke.Action!.Value.Kind);
        Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingParent, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);

        // Step 3: UnknownOutcome parent triggers GET refresh -> Applied!
        Assert.Equal(NetherRecoveredCodeOfferStepKind.AwaitingRefresh, coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true).Kind);
        NetherRecoveredCodeOfferStep done = coordinator.Pump(driver, settings, lockedLane: null, allowInvoke: true);
        Assert.Equal(NetherRecoveredCodeOfferStepKind.Completed, done.Kind);
        Assert.Equal(NetherActionOutcome.Applied, done.ReconcileDiagnostic!.Value.Outcome);
    }

    [Fact]
    public void Reconcile_recovered_code_actions_handles_overflow_replace_then_same_code_level_up()
    {
        NetherSnapshot before = CreateNether2Snapshot(erosion: 40) with
        {
            CodeCapacity = 2,
            CodeHash = "before",
            Codes =
            [
                new NetherCodeState(10001, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, MaxLevel = 3 },
                new NetherCodeState(10002, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, MaxLevel = 3 },
            ],
        };
        NetherSnapshot after = before with
        {
            CodeHash = "after",
            Codes =
            [
                new NetherCodeState(10002, NetherCodeFamily.Safe, 1) { PossessionAmount = 1, MaxLevel = 3 },
                new NetherCodeState(20001, NetherCodeFamily.Safe, 2) { PossessionAmount = 2, MaxLevel = 3 },
            ],
        };
        NetherActionOutcome outcome = NetherActionReconcilePolicy.EvaluateRecoveredCodeActions(
            before,
            after,
            [
                new NetherPlannedAction(NetherActionKind.CodeOverflowReplace) { CodeId = 20001, ReplaceCodeId = 10001 },
                new NetherPlannedAction(NetherActionKind.SelectCode) { CodeId = 20001 },
            ]
        );
        Assert.Equal(NetherActionOutcome.Applied, outcome);
    }

    private sealed class FakeOwnedPopupStageBridgeAdapter
        : NetherOwnedPopupStageBridgeAdapter, INetherOwnedPopupNativeStagePort
    {
        public NetherPlannedAction? LastOverflowAction { get; private set; }

        public bool IsCurrentOwnedPopup(NetherRuntimePopupKind kind, NetherOwnedPopupStageOwner owner) => true;
        public NetherNativeActionResult InvokeShopPurchase(NetherOwnedPopupStageOwner owner, NetherPlannedAction action) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult PollShopPurchaseTask(NetherShopPurchaseCloseOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult InvokeExactShopClose(NetherShopPurchaseCloseOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherOwnedPopupCodeReloadStart CaptureCodeReloadStart(NetherOwnedPopupStageOwner owner) => NetherOwnedPopupCodeReloadStart.Failure("unused");
        public NetherNativeActionResult InvokeCodeReload(NetherCodeReloadEpochOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult PollCodeReloadTask(NetherCodeReloadEpochOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherCodeReloadEpochRefresh CaptureFreshCodeReloadOffer(NetherCodeReloadEpochOwner owner) =>
            new(owner, 0, NetherRuntimeCodeCandidatesResult.Failure("unused"));
        public NetherNativeActionResult InvokeCodeKeepCancel(NetherCodeKeepCancelOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult PollCodeKeepCancelTask(NetherCodeKeepCancelOwner owner) => NetherNativeActionResult.Completed("ok");

        protected override bool HasMatchingOwnedPopup(NetherPlannedAction parent, NetherRuntimePopupContext popup) => true;

        protected override NetherNativeActionResult InvokeOwnedEventOption(NetherPlannedAction action) =>
            NetherNativeActionResult.Rejected("unexpected-event");

        protected override NetherNativeActionResult InvokeOwnedLeaveShop() =>
            NetherNativeActionResult.Rejected("unexpected-shop");

        protected override NetherNativeActionResult InvokeOwnedSelectCode(NetherPlannedAction action) =>
            NetherNativeActionResult.Rejected("unexpected-code");

        protected override NetherNativeActionResult InvokeOwnedCodeOverflowReplace(NetherPlannedAction action)
        {
            LastOverflowAction = action;
            return NetherNativeActionResult.Started("overflow-dispatched");
        }
    }

    private sealed class FakeRecoveredCodeOfferDriver(NetherSnapshot before, NetherSnapshot after)
        : INetherRecoveredCodeOfferDriver
    {
        public bool HasRecoveredCodeOffer => true;
        public bool HandoffPrepared { get; private set; }
        public NetherSnapshot BeforeSnapshot { get; set; } = before;
        public NetherCodePolicyEvidence PolicyEvidence { get; set; } = new();
        public NetherRuntimeCodeCandidatesResult Candidates { get; set; } =
            new(Array.Empty<NetherCodeCandidate>(), true, string.Empty);
        public NetherRuntimePopupResult PopupResult { get; set; } =
            NetherRuntimePopupResult.Failure("unset");
        public NetherBattleResultCodeNativeStep PollCodeStep { get; set; } =
            NetherBattleResultCodeNativeStep.Completed("done");
        public NetherNativeActionResult ParentStep { get; set; } =
            NetherNativeActionResult.Completed("parent-done");
        public NetherRecoveredCheckpointObservation CheckpointObservation { get; set; } =
            NetherRecoveredCheckpointObservation.NotObserved("none");

        public NetherRuntimeSnapshotResult TryCaptureRecoveredCodeSnapshot() =>
            NetherRuntimeSnapshotResult.Success(BeforeSnapshot);

        public NetherRuntimeCodeCandidatesResult TryGetRecoveredCodeCandidates() => Candidates;

        public NetherRuntimePopupResult TryGetRecoveredCodePopup() => PopupResult;

        public NetherRuntimeCodePolicyEvidenceResult TryCaptureRecoveredCodePolicyEvidence(
            NetherSnapshot snapshot,
            NetherRuntimeCodeCandidatesResult candidates,
            NetherAutoClimbSettings settings
        ) => NetherRuntimeCodePolicyEvidenceResult.Success(PolicyEvidence);

        public NetherNativeActionResult InvokeRecoveredCode(
            NetherRuntimePopupContext popup,
            NetherPlannedAction action
        ) => NetherNativeActionResult.Started("invoked");

        public NetherBattleResultCodeNativeStep PollRecoveredCodeNative() => PollCodeStep;

        public NetherNativeActionResult PollRecoveredCodeParent() => ParentStep;

        public NetherRecoveredCheckpointObservation ObserveRecoveredCheckpoint() => CheckpointObservation;

        public NetherNativeActionResult PrepareRecoveredCheckpointHandoff()
        {
            HandoffPrepared = true;
            return NetherNativeActionResult.Completed("handoff-ok");
        }

        public NetherNativeActionResult BeginRecoveredCodeRefresh() =>
            NetherNativeActionResult.Started("refreshing");

        public NetherNativeActionResult PollRecoveredCodeRefresh() =>
            NetherNativeActionResult.Completed("refreshed");

        public NetherRuntimeSnapshotResult TryCaptureRecoveredCodeAppliedSnapshot() =>
            NetherRuntimeSnapshotResult.Success(after);
    }

    [Fact]
    public void Standalone_overflow_tab_activation_times_out_boundedly_and_resets()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            FieldInfo stageField = typeof(NetherRuntimeBridge).GetField("_standaloneOverflowStage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            void SetField(string name, object? value) =>
                typeof(NetherRuntimeBridge).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

            SetField("_standaloneOverflowStage", Enum.Parse(stageField.FieldType, "AwaitingTabActivation"));
            SetField("_standaloneOverflowListSequence", 10L);
            SetField("_standaloneOverflowAfterCodeId", 20001L);
            SetField("_standaloneOverflowRemoveCodeId", 10001L);
            SetField("_standaloneOverflowTabIndex", 1);
            SetField("_standaloneOverflowModelIndex", 2);
            SetField("_standaloneOverflowTabGroup", new FakeTabGroupView { CurrentIndex = 0 });
            SetField("_standaloneOverflowController", new FakeOverflowListController());

            NetherNativeActionResult last = default;
            for (int i = 0; i < 60; i++)
                last = bridge.PollNativeFlow();

            Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, last.Kind);
            Assert.Equal("standalone-code-overflow-tab-activation-timeout", last.Detail);
            Assert.Equal("Idle", stageField.GetValue(bridge)!.ToString());
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Event_native_mapping_coalesces_duplicate_additive_scalar_slots()
    {
        IReadOnlyList<NetherEffect> erosionHeals = NetherEventNativeMapping.CoalesceAdditiveScalarEffects(
            [new NetherEffect(NetherEffectKind.ErosionHeal, 40), new NetherEffect(NetherEffectKind.ErosionHeal, 40)]
        );
        NetherEffect coalescedErosion = Assert.Single(erosionHeals);
        Assert.Equal(NetherEffectKind.ErosionHeal, coalescedErosion.Kind);
        Assert.Equal(80, coalescedErosion.Amount);

        IReadOnlyList<NetherEffect> hpHeals = NetherEventNativeMapping.CoalesceAdditiveScalarEffects(
            [new NetherEffect(NetherEffectKind.Heal, 400), new NetherEffect(NetherEffectKind.Heal, 400)]
        );
        NetherEffect coalescedHp = Assert.Single(hpHeals);
        Assert.Equal(NetherEffectKind.Heal, coalescedHp.Kind);
        Assert.Equal(800, coalescedHp.Amount);
    }

    [Fact]
    public void Poll_native_flow_pumps_standalone_erosion_caution_cancel_fail_closed()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            FieldInfo cautionField = typeof(NetherRuntimeBridge).GetField("_erosionCautionPopup", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo leaseField = typeof(NetherRuntimeBridge).GetField("_erosionCautionConfirmLease", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo runtimeGenField = typeof(NetherRuntimeBridge).GetField("_runtimeGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!;
            runtimeGenField.SetValue(bridge, 2L);

            var popup = new object();
            Action close = () => { };
            cautionField.SetValue(bridge, Activator.CreateInstance(
                regType,
                [new object(), popup, close, 31L, NetherActionKind.None, 0L, 2L, true]
            )!);
            object lease = leaseField.GetValue(bridge)!;
            lease.GetType().GetMethod("Register")!.Invoke(
                lease,
                [popup, close, 31L, NetherActionKind.None, 0L, 2L]
            );

            // In managed test hosts the IL2CPP callback __c type does not exist, so PollNativeFlow
            // must enter CancelErosionCautionPopupIfNeeded and fail closed instead of ignoring it.
            NetherNativeActionResult result = bridge.PollNativeFlow();
            Assert.NotEqual(NetherNativeActionResultKind.Completed, result.Kind);
            Assert.NotEqual("no-pending-native-flow", result.Detail);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Fact]
    public void Poll_native_flow_pumps_standalone_code_ack_for_received_and_level_up_popups()
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            FieldInfo ackField = typeof(NetherRuntimeBridge).GetField("_standaloneCodeAckPopup", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo leaseField = typeof(NetherRuntimeBridge).GetField("_standaloneCodeAckConfirmLease", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo runtimeGenField = typeof(NetherRuntimeBridge).GetField("_runtimeGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!;
            runtimeGenField.SetValue(bridge, 4L);

            // Received popup invokes the close delegate directly.
            bool receivedClosed = false;
            var receivedPopup = new object();
            Action receivedClose = () => receivedClosed = true;
            ackField.SetValue(bridge, Activator.CreateInstance(
                regType,
                [new object(), receivedPopup, receivedClose, 41L, NetherActionKind.None, 0L, 4L, true]
            )!);
            object lease = leaseField.GetValue(bridge)!;
            lease.GetType().GetMethod("Register")!.Invoke(
                lease,
                [receivedPopup, receivedClose, 41L, NetherActionKind.None, 0L, 4L]
            );

            NetherNativeActionResult received = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.Started, received.Kind);
            Assert.Equal("standalone-code-received-confirm", received.Detail);
            Assert.True(receivedClosed);

            // Correlation mismatch between popup sequence and lease fails closed.
            var mismatchPopup = new object();
            ackField.SetValue(bridge, Activator.CreateInstance(
                regType,
                [new object(), mismatchPopup, (Action)(() => { }), 99L, NetherActionKind.None, 0L, 4L, true]
            )!);
            lease.GetType().GetMethod("Register")!.Invoke(
                lease,
                [mismatchPopup, (Action)(() => { }), 42L, NetherActionKind.None, 0L, 4L]
            );
            NetherNativeActionResult mismatch = bridge.PollNativeFlow();
            Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, mismatch.Kind);
            Assert.Equal("standalone-code-ack-correlation-mismatch", mismatch.Detail);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    [Theory]
    [InlineData("ClearBattleResultCodeOwnerCore")]
    [InlineData("ClearRecoveredCodeOfferCore")]
    public void Clear_code_owners_reset_standalone_ack_and_overflow_replace_state(string clearMethodName)
    {
        var bridge = new NetherRuntimeBridge();
        try
        {
            Type regType = typeof(NetherRuntimeBridge).GetNestedType("PopupRegistration", BindingFlags.NonPublic)!;
            FieldInfo ackField = typeof(NetherRuntimeBridge).GetField("_standaloneCodeAckPopup", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo stageField = typeof(NetherRuntimeBridge).GetField("_standaloneOverflowStage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo pollsField = typeof(NetherRuntimeBridge).GetField("_standaloneOverflowTabActivationPolls", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo leaseField = typeof(NetherRuntimeBridge).GetField("_standaloneCodeAckConfirmLease", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var popup = new object();
            ackField.SetValue(bridge, Activator.CreateInstance(
                regType,
                [new object(), popup, (Action)(() => { }), 55L, NetherActionKind.None, 0L, 1L, true]
            )!);
            object lease = leaseField.GetValue(bridge)!;
            lease.GetType().GetMethod("Register")!.Invoke(
                lease,
                [popup, (Action)(() => { }), 55L, NetherActionKind.None, 0L, 1L]
            );
            stageField.SetValue(bridge, Enum.Parse(stageField.FieldType, "AwaitingTabActivation"));
            pollsField.SetValue(bridge, 17);

            MethodInfo clearMethod = typeof(NetherRuntimeBridge).GetMethod(
                clearMethodName,
                BindingFlags.Instance | BindingFlags.NonPublic
            )!;
            clearMethod.Invoke(bridge, null);

            Assert.Null(ackField.GetValue(bridge));
            Assert.Equal("Idle", stageField.GetValue(bridge)!.ToString());
            Assert.Equal(0, (int)pollsField.GetValue(bridge)!);
        }
        finally
        {
            bridge.ClearRegistrations();
        }
    }

    private sealed class FakeOverflowPopupController(int popupType, bool canCancelReplace, long afterMNetherCodeId)
    {
        public int _popupType = popupType;
        public bool _canCancelReplace = canCancelReplace;
        public long _afterMNetherCodeId = afterMNetherCodeId;
    }

    private sealed class FakeBattleResultCodeDriver(NetherSnapshot snapshot) : INetherBattleResultCodeDriver
    {
        public NetherRuntimeCodeCandidatesResult Candidates { get; set; } =
            new(Array.Empty<NetherCodeCandidate>(), true, string.Empty);
        public NetherRuntimePopupResult PopupResult { get; set; } =
            NetherRuntimePopupResult.Failure("unset");
        public NetherBattleResultCodeNativeStep PollStep { get; set; } =
            NetherBattleResultCodeNativeStep.Completed("done");
        public NetherPlannedAction? InvokedAction { get; private set; }

        public NetherRuntimeSnapshotResult TryCaptureBattleResultCodeSnapshot() =>
            NetherRuntimeSnapshotResult.Success(snapshot);

        public NetherRuntimeCodeCandidatesResult TryGetCodeCandidates() => Candidates;

        public NetherRuntimePopupResult TryGetBattleResultCodePopup() => PopupResult;

        public NetherRuntimeCodePolicyEvidenceResult TryCaptureCodePolicyEvidence(
            NetherSnapshot currentSnapshot,
            NetherRuntimeCodeCandidatesResult candidates,
            NetherAutoClimbSettings settings
        ) => NetherRuntimeCodePolicyEvidenceResult.Success(new NetherCodePolicyEvidence());

        public NetherNativeActionResult InvokeBattleResultCode(
            NetherRuntimePopupContext popup,
            NetherPlannedAction action
        )
        {
            InvokedAction = action;
            return NetherNativeActionResult.Started("invoked");
        }

        public NetherBattleResultCodeNativeStep PollBattleResultCodeNative() => PollStep;
    }

    private sealed class FakeTabGroupView
    {
        public int CurrentIndex { get; set; }
    }

    private sealed class FakeOverflowListController
    {
        public int LastThumbnailIndex { get; private set; } = -1;
        public int ReplaceClickCount { get; private set; }
        public void OnClickThumbnail(int index) => LastThumbnailIndex = index;
        public void OnClickReplace() => ReplaceClickCount++;
    }

    private sealed class FakeReplaceConfirmController(long beforeId, long afterId, Action<bool> onCompleted)
    {
        public long _beforeMNetherCodeId = beforeId;
        public long _afterMNetherCodeId = afterId;
        public Action<bool> _onCompleted = onCompleted;
    }

    private sealed class FakeReplaceCompleteController(long beforeId, long afterId)
    {
        public long _beforeMNetherCodeId = beforeId;
        public long _afterMNetherCodeId = afterId;
    }

    private sealed class FakeStagePort : INetherOwnedPopupNativeStagePort
    {
        public bool IsCurrentOwnedPopup(NetherRuntimePopupKind kind, NetherOwnedPopupStageOwner owner) => true;
        public NetherNativeActionResult InvokeShopPurchase(NetherOwnedPopupStageOwner owner, NetherPlannedAction action) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult PollShopPurchaseTask(NetherShopPurchaseCloseOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult InvokeExactShopClose(NetherShopPurchaseCloseOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherOwnedPopupCodeReloadStart CaptureCodeReloadStart(NetherOwnedPopupStageOwner owner) => NetherOwnedPopupCodeReloadStart.Failure("unused");
        public NetherNativeActionResult InvokeCodeReload(NetherCodeReloadEpochOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult PollCodeReloadTask(NetherCodeReloadEpochOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherCodeReloadEpochRefresh CaptureFreshCodeReloadOffer(NetherCodeReloadEpochOwner owner) =>
            new(owner, 0, NetherRuntimeCodeCandidatesResult.Failure("unused"));
        public NetherNativeActionResult InvokeCodeKeepCancel(NetherCodeKeepCancelOwner owner) => NetherNativeActionResult.Completed("ok");
        public NetherNativeActionResult PollCodeKeepCancelTask(NetherCodeKeepCancelOwner owner) => NetherNativeActionResult.Completed("ok");
    }

    private sealed class NoOpContinueDriver(NetherSnapshot applied) : INetherContinueSceneDriver
    {
        public bool FloorOwnerTerminated => true;
        public long CurrentRuntimeGeneration => 2;
        public bool IsExpectedNetherTopScene => true;
        public NetherNativeActionResult PollContinueParent() => NetherNativeActionResult.Completed("completed");
        public NetherNativeActionResult BeginGetOnlyRefresh() => NetherNativeActionResult.Started("refresh");
        public NetherNativeActionResult PollGetOnlyRefresh() => NetherNativeActionResult.Completed("refreshed");
        public NetherReadOnlySnapshotResult TryCaptureAppliedSnapshot() => NetherReadOnlySnapshotResult.Success(applied);
        public NetherFloorSceneSnapshotResult TryCaptureReadyFloorSceneSnapshot(long expectedRuntimeGeneration) =>
            NetherFloorSceneSnapshotResult.Ready(expectedRuntimeGeneration, applied);
    }

    private static NetherSnapshot CreateNether2Snapshot(int erosion) => new()
    {
        Status = NetherSessionStatus.Play,
        RunKind = NetherRunKind.Nether2,
        NetherId = 2,
        MapId = 2,
        CurrentFloorId = 1,
        CurrentNodeId = 1,
        FloorLevel = 0,
        MasterMaxFloorLevel = 30,
        AuthoritativeBossFloorLevels = new[] { 10, 20, 30 },
        ErosionPoint = erosion,
        MaxErosionPoint = erosion,
        FreePlayStack = 3,
        TicketCount = 1,
        CodeCapacity = 15,
        NetherGold = 200,
        TreasureKeyCount = 1,
        Characters = new[] { new NetherCharacterState(1, 1000, true) },
    };

    [Fact]
    public void Nether2_visible_and_pre_entry_evidence_succeed_without_event_relation_cache()
    {
        NetherAutoClimbSettings settings = CreateNether2Settings(maxErosionLimit: 99);
        NetherFloorNode[] floors =
        [
            new(710, 0, 0, NetherFloorNodeType.Default) { NodeId = 1, IsUnlocked = true },
            new(714, 1, 0, NetherFloorNodeType.Event) { NodeId = 2, IsUnlocked = true },
            new(715, 1, 1, NetherFloorNodeType.Roulette) { NodeId = 3, IsUnlocked = true },
            new(716, 1, 2, NetherFloorNodeType.GreedAltar) { NodeId = 4, IsUnlocked = true },
            new(735, 5, 0, NetherFloorNodeType.Recovery) { NodeId = 5, IsUnlocked = true },
            new(761, 6, 0, NetherFloorNodeType.Treasure) { NodeId = 6, IsUnlocked = true },
        ];
        NetherFloorEventMasterRow[] eventRows =
        [
            new(542, 714, 1, 10001, 10002, 0, 0) { Type = 100121 },
            new(611, 735, 1, 402, 102, 700, 0) { Type = 200045 },
            new(629, 761, 1, 8000, 8001, 8002, 0) { Type = 300014 },
            new(638, 9, 1, 80001, 80002, 0, 0) { Type = 110001 },
            new(639, 9, 1, 80011, 80012, 80013, 0) { Type = 110001 },
        ];
        NetherFloorEventPartMasterRow[] partRows =
        [
            new(10001, 4, 10, 0, 0, 0, 0, 0, 0, 0),
            new(10002, 0, 0, 0, 0, 0, 0, 165, 0, 30),
            new(402, 4, 30, 0, 0, 0, 0, 0, 0, 0),
            new(102, 1, 300, 0, 0, 0, 0, 0, 0, 0),
            new(700, 7, 0, 0, 0, 0, 0, 0, 0, 0),
            new(8000, 6, 1, 0, 0, 0, 0, 165, 0, 30),
            new(8001, 2, 400, 0, 0, 0, 0, 165, 0, 30),
            new(8002, 3, 40, 0, 0, 0, 0, 165, 0, 30),
            new(80001, 15, 1, 0, 0, 0, 0, 0, 0, 0) { SuccessEventPartId = 80003, FailureEventPartId = 80004 },
            new(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            new(80011, 5, 100, 0, 0, 0, 0, 0, 0, 0) { ConditionType = 1, ConditionParameter = 1, LotteryContentId = 2, LotteryAmount = 1 },
            new(80012, 11, 500, 0, 0, 0, 0, 160, 0, 1) { ConditionType = 1, ConditionParameter = 1 },
            new(80013, 0, 0, 0, 0, 0, 0, 0, 0, 0),
        ];

        NetherStrategyVisibleEvidenceCaptureResult visible = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                floors,
                Array.Empty<NetherStrategyBattleMasterRow>(),
                Array.Empty<NetherStrategyTreasureMasterRow>(),
                eventRows,
                partRows,
                Array.Empty<NetherStrategyItemMasterRow>()
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long>
                {
                    [2] = 0,
                    [3] = 638,
                    [4] = 639,
                    [5] = 0,
                    [6] = 0,
                },
                UsesCurrentNativeTreasureEventAuthority = true,
                EventRelationRows = null,
            }
        );

        Assert.True(visible.IsSuccess, visible.Detail);
        Assert.Contains(visible.Evidence!.ContentRows, row => row.NodeId == 2 && row.EventId == 542 && row.IsKnown);
        Assert.Contains(visible.Evidence.ContentRows, row => row.NodeId == 3 && row.EventId == 638 && row.IsKnown);
        Assert.Contains(visible.Evidence.ContentRows, row => row.NodeId == 4 && row.EventId == 639 && row.IsKnown);
        Assert.Contains(visible.Evidence.ContentRows, row => row.NodeId == 6 && row.EventId == 629 && row.IsKnown);

        var bridge = new NetherRuntimeBridge();
        NetherSnapshot snapshot = new()
        {
            Status = NetherSessionStatus.Play,
            RunKind = NetherRunKind.Nether2,
            NetherId = 2,
            MapId = 2,
            CurrentFloorId = 710,
            CurrentNodeId = 1,
            FloorLevel = 0,
            ErosionPoint = 0,
            MaxErosionPoint = 0,
            NetherGold = 95,
            TreasureKeyCount = 0,
            Characters = [new NetherCharacterState(1, 1000, true)],
            Floors = floors,
        };
        NetherRuntimeInteractivePreEntryInputsResult preEntry =
            bridge.CaptureManagedInteractivePreEntryFloor(
                snapshot,
                settings,
                new FakeFloorModel(715, 638, (int)NetherFloorNodeType.Roulette),
                new object[] { new FakeMapFloorRow(715, 0, 10000000) },
                new object[] { new FakeEventRow(638, 9, 1, 110001, 80001, 80002, 0, 0) },
                new object[]
                {
                    new FakeEventPartRow(80001, 15, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 80003, 80004, 0, 0),
                    new FakeEventPartRow(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
                },
                itemRows: Array.Empty<object>(),
                battleRows: Array.Empty<object>(),
                floorNodeId: 3,
                canCloseShop: true,
                eventRelationRows: null
            );
        Assert.True(preEntry.IsSuccess, preEntry.Detail);
        Assert.True(preEntry.ByFloorNodeId[3].IsCaptured, preEntry.ByFloorNodeId[3].Detail);
        Assert.True(preEntry.ByFloorNodeId[3].Safety.IsSafe, preEntry.ByFloorNodeId[3].Safety.Detail);
    }

    private static NetherAutoClimbSettings CreateNether2Settings(int maxErosionLimit) => new()
    {
        StrategyMode = NetherStrategyMode.Equipment,
        MaxDepth = 150,
        SoftErosionLimit = 90,
        TreasureMode = NetherTreasureMode.KeyOnly,
        Nether2MaxDepth = 30,
        Nether2DifficultyLevel = 0,
        Nether2MaxErosionLimit = maxErosionLimit,
        Nether2TreasureMode = NetherTreasureMode.Avoid,
    };

    private sealed record FakeFloorModel(long MNetherMapFloorId, long ExtendId, int FloorType);
    private sealed record FakeMapFloorRow(long id, long min_erosion_point, long max_erosion_point);
    private sealed record FakeEventRow(
        long id,
        long m_nether_map_floor_id,
        int weight,
        int type,
        long m_nether_floor_event_part_id_1,
        long m_nether_floor_event_part_id_2,
        long m_nether_floor_event_part_id_3,
        long m_nether_floor_event_part_id_4
    );
    private sealed record FakeEventPartRow(
        long id,
        int target_type_1, long select_parameter_1,
        int target_type_2, long select_parameter_2,
        int target_type_3, long select_parameter_3,
        int content_type, long content_id, long amount,
        int condition_type, int condition_parameter,
        long success_event_part_id, long failure_event_part_id,
        long m_nether_floor_event_part_content_id, int m_nether_floor_event_part_amount
    );
    private sealed record FakeEventRelationRow(long m_nether_map_floor_id, int m_nether_floor_event_id);
    private enum FakeNetherType
    {
        Nether1 = 1,
        Nether2 = 2,
    }
    private sealed record FakeBattleResultModel(FakeNetherType NetherType);
    private sealed record FakeBattleResultViewController(FakeBattleResultModel _model);
}
