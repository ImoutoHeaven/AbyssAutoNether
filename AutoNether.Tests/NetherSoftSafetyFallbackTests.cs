#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherSoftSafetyFallbackTests
{
    private sealed class RuntimeFloorFixture
    {
        public long MNetherMapFloorId { get; init; }
        public long ExtendId { get; init; }
        public int FloorType { get; init; }
    }

    [Fact]
    public void SettingsDefaults_UseSoftHpRangeAndNether2Limit999()
    {
        var defaults = new NetherAutoClimbSettings();
        Assert.Equal(300, defaults.MinimumCharacterHpPermille);
        Assert.Equal(999, defaults.Nether2MaxErosionLimit);

        Assert.Equal(300, Config.NetherAutoClimbMinimumCharacterHpPermille.Value);
        Assert.Equal(999, Config.Nether2MaxErosionLimit.Value);
    }

    [Fact]
    public void SettingsValidation_AcceptsMinimumCharacterHpPermilleZero_AndDisablesHpHardGating()
    {
        var gate = new NetherAutoClimbSettingsSnapshotGate();
        var settings = new NetherAutoClimbSettings { MinimumCharacterHpPermille = 0 };

        Assert.True(gate.TryCapture(
            settings,
            NetherAutoClimbPhase.Stable,
            out NetherAutoClimbSettings captured,
            out NetherPauseReason pause,
            out string detail
        ));
        Assert.Equal(NetherPauseReason.None, pause);
        Assert.Equal(string.Empty, detail);
        Assert.Equal(0, captured.MinimumCharacterHpPermille);

        NetherSnapshot snapshot = CreateSnapshot(
            NetherRunKind.Nether2,
            erosion: 70,
            hpPermille: 270,
            Floor(1, 20, NetherFloorNodeType.Recovery),
            Floor(2, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(3, 30, NetherFloorNodeType.Boss, previous: [2L])
        );
        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            30,
            captured,
            CreateRuntime(
                snapshot,
                hpPermille: 270,
                bounds: new Dictionary<long, NetherFloorMasterBounds>
                {
                    [2] = Bounds(2, 5, 5),
                    [3] = Bounds(3, 10, 10),
                }
            )
        );

        Assert.True(plan.Route.HasSelection, plan.Route.PauseReason + ":" + plan.Route.PauseDetail);
        Assert.False(plan.Route.UsedHpFallback);
        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.Route.SelectedNode).NodeId);
    }

    [Fact]
    public void LiveLogRepro_Nether2Floor20_Erosion70_Hp270_FallsBackWithoutPausing()
    {
        NetherSnapshot snapshot = CreateSnapshot(
            NetherRunKind.Nether2,
            erosion: 70,
            hpPermille: 270,
            Floor(1, 20, NetherFloorNodeType.Recovery),
            Floor(2, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(3, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(4, 30, NetherFloorNodeType.Boss, previous: [2L, 3L])
        );
        var settings = new NetherAutoClimbSettings
        {
            MinimumCharacterHpPermille = 300,
            Nether2MaxErosionLimit = 99,
        };
        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            30,
            settings,
            CreateRuntime(
                snapshot,
                hpPermille: 270,
                bounds: new Dictionary<long, NetherFloorMasterBounds>
                {
                    [2] = Bounds(2, 5, 5),
                    [3] = Bounds(3, 10, 10),
                    [4] = Bounds(4, 10, 10),
                }
            )
        );

        Assert.True(plan.Route.HasSelection, plan.Route.PauseReason + ":" + plan.Route.PauseDetail);
        Assert.True(plan.Route.UsedHpFallback);
        Assert.False(plan.Route.UsedNether2ErosionFallback);
        Assert.Equal("hp-soft-fallback", plan.Route.SafetyFallbackDetail);
        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.Route.SelectedNode).NodeId);
    }

    [Fact]
    public void StrictPreference_WhenHpSafe_ChoosesRouteWithoutFallback()
    {
        NetherSnapshot snapshot = CreateSnapshot(
            NetherRunKind.Nether2,
            erosion: 20,
            hpPermille: 300,
            Floor(1, 20, NetherFloorNodeType.Recovery),
            Floor(2, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(3, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(4, 30, NetherFloorNodeType.Boss, previous: [2L, 3L])
        );
        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            30,
            new NetherAutoClimbSettings
            {
                MinimumCharacterHpPermille = 300,
                Nether2MaxErosionLimit = 999,
            },
            CreateRuntime(
                snapshot,
                hpPermille: 300,
                bounds: new Dictionary<long, NetherFloorMasterBounds>
                {
                    [2] = Bounds(2, 5, 5),
                    [3] = Bounds(3, 15, 15),
                    [4] = Bounds(4, 10, 10),
                }
            )
        );

        Assert.True(plan.Route.HasSelection, plan.Route.PauseReason + ":" + plan.Route.PauseDetail);
        Assert.False(plan.Route.UsedHpFallback);
        Assert.False(plan.Route.UsedNether2ErosionFallback);
        Assert.Equal(string.Empty, plan.Route.SafetyFallbackDetail);
        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.Route.SelectedNode).NodeId);
    }

    [Fact]
    public void Nether2_ErosionFallback_WithLimit99_PicksFewestHappeningCrossings()
    {
        // Erosion 90, Limit 99:
        //   Node 2 (+5) -> Boss (+10) => final 105, 1 Happening crossing
        //   Node 3 (+60) -> Boss (+60) => final 210, 2 Happening crossings
        NetherSnapshot snapshot = CreateSnapshot(
            NetherRunKind.Nether2,
            erosion: 90,
            hpPermille: 800,
            Floor(1, 20, NetherFloorNodeType.Recovery),
            Floor(2, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(3, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(4, 30, NetherFloorNodeType.Boss, previous: [2L, 3L])
        );
        var settings = new NetherAutoClimbSettings
        {
            MinimumCharacterHpPermille = 300,
            Nether2MaxErosionLimit = 99,
        };
        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            30,
            settings,
            CreateRuntime(
                snapshot,
                hpPermille: 800,
                bounds: new Dictionary<long, NetherFloorMasterBounds>
                {
                    [2] = Bounds(2, 5, 5),
                    [3] = Bounds(3, 60, 60),
                    [4] = Bounds(4, 10, 10),
                }
            )
        );

        Assert.True(plan.Route.HasSelection, plan.Route.PauseReason + ":" + plan.Route.PauseDetail);
        Assert.False(plan.Route.UsedHpFallback);
        Assert.True(plan.Route.UsedNether2ErosionFallback);
        Assert.Equal("nether2-erosion-soft-fallback", plan.Route.SafetyFallbackDetail);
        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.Route.SelectedNode).NodeId);
    }

    [Fact]
    public void Nether2_CombinedHpAndErosionFallback_SelectsBestRouteWithoutPausing()
    {
        NetherSnapshot snapshot = CreateSnapshot(
            NetherRunKind.Nether2,
            erosion: 90,
            hpPermille: 270,
            Floor(1, 20, NetherFloorNodeType.Recovery),
            Floor(2, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(3, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(4, 30, NetherFloorNodeType.Boss, previous: [2L, 3L])
        );
        var settings = new NetherAutoClimbSettings
        {
            MinimumCharacterHpPermille = 300,
            Nether2MaxErosionLimit = 99,
        };
        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            30,
            settings,
            CreateRuntime(
                snapshot,
                hpPermille: 270,
                bounds: new Dictionary<long, NetherFloorMasterBounds>
                {
                    [2] = Bounds(2, 5, 5),
                    [3] = Bounds(3, 60, 60),
                    [4] = Bounds(4, 10, 10),
                }
            )
        );

        Assert.True(plan.Route.HasSelection, plan.Route.PauseReason + ":" + plan.Route.PauseDetail);
        Assert.True(plan.Route.UsedHpFallback);
        Assert.True(plan.Route.UsedNether2ErosionFallback);
        Assert.Equal("hp-soft-fallback;nether2-erosion-soft-fallback", plan.Route.SafetyFallbackDetail);
        Assert.Equal(2, Assert.IsType<NetherFloorNode>(plan.Route.SelectedNode).NodeId);
    }

    [Fact]
    public void Nether1_AllRoutesReach100Erosion_StillHardPauses()
    {
        NetherSnapshot snapshot = CreateSnapshot(
            NetherRunKind.Nether1,
            erosion: 95,
            hpPermille: 270,
            Floor(1, 20, NetherFloorNodeType.Recovery),
            Floor(2, 21, NetherFloorNodeType.Battle, previous: [1L]),
            Floor(3, 30, NetherFloorNodeType.Boss, previous: [2L])
        );
        var settings = new NetherAutoClimbSettings
        {
            MinimumCharacterHpPermille = 300,
            SoftErosionLimit = 90,
        };
        NetherProductionRouteSafetyPlan plan = new NetherRouteSafetyProductionCoordinator().Plan(
            snapshot,
            150,
            settings,
            CreateRuntime(
                snapshot,
                hpPermille: 270,
                bounds: new Dictionary<long, NetherFloorMasterBounds>
                {
                    [2] = Bounds(2, 5, 5),
                    [3] = Bounds(3, 5, 5),
                }
            )
        );

        Assert.False(plan.Route.HasSelection);
        Assert.NotEqual(NetherPauseReason.None, plan.Route.PauseReason);
    }

    [Fact]
    public void Nether2_HappeningOffer_SelectsLeastHarmfulDebuff()
    {
        var policy = new NetherCodePolicy();
        var portfolio = new NetherCodePortfolio
        {
            Capacity = 4,
            ReloadCount = 0,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            RunKind = NetherRunKind.Nether2,
            IsPendingHappeningOffer = true,
            IsMasterComplete = true,
        };
        var candidates = new[]
        {
            new NetherCodeCandidate(9001, NetherCodeFamily.Risk, 1) { Power = -80, IsHappening = true },
            new NetherCodeCandidate(9002, NetherCodeFamily.Risk, 1) { Power = -20, IsHappening = true },
            new NetherCodeCandidate(9003, NetherCodeFamily.Risk, 1) { Power = -50, IsHappening = true },
        };
        var evidence = new NetherCodePolicyEvidence
        {
            RunKind = NetherRunKind.Nether2,
            ErosionHorizonKnown = true,
            ProjectedMinimumErosion = 100,
            ProjectedMaximumErosion = 100,
        };

        NetherCodeDecision decision = policy.Decide(
            portfolio,
            candidates,
            new NetherAutoClimbSettings { Nether2MaxErosionLimit = 999 },
            evidence
        );

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(9002, decision.SelectedCodeId);
        Assert.Contains("happening-offer;least-harmful-selection", decision.Detail, StringComparison.Ordinal);
    }

    private static NetherFloorNode Floor(
        long id,
        int level,
        NetherFloorNodeType type,
        int index = 0,
        long[]? previous = null
    ) => new(id, level, index, type)
    {
        IsUnlocked = true,
        PreviousFloorIds = previous ?? (id == 1 ? Array.Empty<long>() : new[] { 1L }),
    };

    private static NetherFloorMasterBounds Bounds(long floorId, int min, int max) =>
        new(floorId, min, max, IsKnown: true, Detail: string.Empty);

    private static NetherSnapshot CreateSnapshot(
        NetherRunKind runKind,
        int erosion,
        int hpPermille,
        params NetherFloorNode[] floors
    ) => new()
    {
        RunKind = runKind,
        Status = NetherSessionStatus.Play,
        MapId = 1,
        CurrentFloorId = floors.FirstOrDefault()?.FloorId ?? 0,
        CurrentNodeId = floors.FirstOrDefault()?.NodeId ?? 0,
        ErosionPoint = erosion,
        MaxErosionPoint = erosion,
        Floors = floors,
        Characters = new[] { new NetherCharacterState(1, hpPermille, IsActive: true) },
    };

    private static NetherRuntimeRouteSafetyData CreateRuntime(
        NetherSnapshot snapshot,
        int hpPermille,
        IReadOnlyDictionary<long, NetherFloorMasterBounds> bounds
    ) => new()
    {
        FloorBoundsByFloorId = bounds,
        ActivePartyHp = NetherRouteSafetyHpTestEvidence.Single(1, hpPermille),
        ActiveCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "nether-codes:none",
            ErosionEffects = Array.Empty<NetherCodeEffect>(),
        },
        ResearchIncomplete = false,
        VisibleMap = CaptureVisibleMap(snapshot),
    };

    private static NetherStrategyVisibleMapEvidence CaptureVisibleMap(NetherSnapshot snapshot)
    {
        NetherRuntimeBridge bridge = new(_ => null);
        var entries = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>();
        foreach (NetherFloorNode floor in snapshot.Floors ?? Array.Empty<NetherFloorNode>())
        {
            if (floor.NodeType is not (
                    NetherFloorNodeType.Event
                    or NetherFloorNodeType.Recovery
                    or NetherFloorNodeType.Shop
                    or NetherFloorNodeType.Treasure
                ))
            {
                continue;
            }
            NetherRuntimeInteractivePreEntryCaptureResult captured = bridge.CaptureInteractivePreEntryFloor(
                snapshot,
                new NetherAutoClimbSettings { MaxDepth = 150, Nether2MaxDepth = 30 },
                new RuntimeFloorFixture
                {
                    MNetherMapFloorId = floor.FloorId,
                    ExtendId = 0,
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
            Assert.True(captured.IsCaptured, captured.Detail);
            entries[floor.NodeId] = captured;
        }

        NetherRuntimeInteractivePreEntryInputsResult interactive =
            NetherRuntimeInteractivePreEntryInputsResult.Success(entries, snapshot.Fingerprint);
        NetherStrategyVisibleEvidenceCaptureResult mapped =
            NetherStrategyVisibleEvidenceAssembler.Assemble(
                new NetherStrategyVisibleEvidenceAssemblyRequest(
                    snapshot,
                    interactive,
                    NetherRuntimePopupResult.Failure("no-current-popup"),
                    new NetherStrategyVisibleEvidenceCaptureRequest(
                        snapshot.Floors ?? Array.Empty<NetherFloorNode>(),
                        Array.Empty<NetherStrategyBattleMasterRow>(),
                        Array.Empty<NetherStrategyTreasureMasterRow>(),
                        Array.Empty<NetherFloorEventMasterRow>(),
                        Array.Empty<NetherFloorEventPartMasterRow>(),
                        Array.Empty<NetherStrategyItemMasterRow>()
                    )
                )
            );
        Assert.True(mapped.IsSuccess, mapped.Detail);
        Assert.NotEmpty(mapped.Evidence!.ContentRows);
        return mapped.Evidence!;
    }
}
