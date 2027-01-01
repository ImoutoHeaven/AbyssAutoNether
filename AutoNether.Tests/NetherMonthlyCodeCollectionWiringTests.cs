#nullable enable

using System;
using System.Collections.Generic;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherMonthlyCodeCollectionWiringTests
{
    private sealed class FakeBattleResultCodeDriver : INetherBattleResultCodeDriver
    {
        public NetherRuntimePopupResult PopupResult { get; set; } =
            NetherRuntimePopupResult.Failure("unset");
        public NetherRuntimeCodeCandidatesResult CandidatesResult { get; set; } =
            new(Array.Empty<NetherCodeCandidate>(), true, string.Empty);
        public NetherSnapshot BeforeSnapshot { get; set; } = new();
        public NetherSnapshot AfterSnapshot { get; set; } = new();
        public NetherRuntimeCodePolicyEvidenceResult EvidenceResult { get; set; } =
            NetherRuntimeCodePolicyEvidenceResult.Failure("unset");
        public NetherNativeActionResult InvokeResult { get; set; } =
            NetherNativeActionResult.Started("started");
        public NetherBattleResultCodeNativeStep NativeStep { get; set; } =
            new(NetherBattleResultCodeNativeStepKind.Completed, "done");
        private bool _invoked;

        public NetherRuntimePopupResult TryGetBattleResultCodePopup() => PopupResult;
        public NetherRuntimeCodeCandidatesResult TryGetCodeCandidates() => CandidatesResult;
        public NetherRuntimeSnapshotResult TryCaptureBattleResultCodeSnapshot() =>
            NetherRuntimeSnapshotResult.Success(_invoked ? AfterSnapshot : BeforeSnapshot);
        public NetherRuntimeCodePolicyEvidenceResult TryCaptureCodePolicyEvidence(
            NetherSnapshot snapshot,
            NetherRuntimeCodeCandidatesResult candidates,
            NetherAutoClimbSettings settings
        ) => EvidenceResult;
        public NetherNativeActionResult InvokeBattleResultCode(
            NetherRuntimePopupContext popup,
            NetherPlannedAction action
        )
        {
            _invoked = true;
            return InvokeResult;
        }
        public NetherBattleResultCodeNativeStep PollBattleResultCodeNative() => NativeStep;
    }

    private static NetherMonthlyCodeCollectionSnapshot CreateActiveSnapshot(
        long[]? codexOwned = null,
        long[]? acquired = null
    ) => new()
    {
        HasAuthoritativeTerm = true,
        TermId = 42,
        TermStartAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
        TermEndAt = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero),
        Families = new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
        {
            [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 2, 5, 20, NetherMonthlyMissionTier.Incomplete),
            [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
            [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
            [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
        },
        AcquiredCodeIds = acquired ?? Array.Empty<long>(),
        CodexAvailable = true,
        CodexOwnedCodeIds = codexOwned ?? Array.Empty<long>(),
    };

    [Fact]
    public void ConfigDefault_MonthlyCodeCollectionEnabled_IsFalse()
    {
        Assert.False(Config.NetherAutoClimbMonthlyCodeCollectionEnabled.Value);
        Assert.False(new NetherAutoClimbSettings().MonthlyCodeCollectionEnabled);
    }

    [Fact]
    public void EvidenceAssembler_PreservesMonthlyCodeCollectionAndDefaultsToNull()
    {
        var snapshot = new NetherSnapshot
        {
            Status = NetherSessionStatus.Play,
            MapId = 1,
            CurrentFloorId = 1,
            FloorLevel = 1,
            CodeCapacity = 5,
            Codes = Array.Empty<NetherCodeState>(),
        };
        var package = new NetherStrategyEvidencePackage
        {
            Identity = new NetherStrategyEvidenceIdentity
            {
                SnapshotFingerprint = snapshot.Fingerprint,
            },
            Server = new NetherStrategyServerEvidence
            {
                Status = snapshot.Status,
                NetherId = snapshot.NetherId,
                MapId = snapshot.MapId,
                CurrentFloorId = snapshot.CurrentFloorId,
                FloorLevel = snapshot.FloorLevel,
            },
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherRuntimeCodePolicyEvidenceResult defaultResult = NetherCodePolicyEvidenceAssembler.Assemble(
            package,
            snapshot,
            Array.Empty<NetherCodeCandidate>(),
            Array.Empty<NetherStrategyNativeMechanic>(),
            settings,
            routeEvidence: null
        );
        Assert.True(defaultResult.IsSuccess);
        Assert.Null(defaultResult.Evidence!.MonthlyCodeCollection);

        NetherMonthlyCodeCollectionSnapshot monthly = CreateActiveSnapshot();
        NetherRuntimeCodePolicyEvidenceResult wiredResult = NetherCodePolicyEvidenceAssembler.Assemble(
            package,
            snapshot,
            Array.Empty<NetherCodeCandidate>(),
            Array.Empty<NetherStrategyNativeMechanic>(),
            settings,
            routeEvidence: null,
            monthlyCodeCollection: monthly
        );
        Assert.True(wiredResult.IsSuccess);
        Assert.Same(monthly, wiredResult.Evidence!.MonthlyCodeCollection);
    }

    [Fact]
    public void BattleResultCodeCoordinator_ForwardsMonthlySnapshotAndRecordsOnlyConfirmedDelta()
    {
        var preExisting = new NetherCodeState(20001, NetherCodeFamily.Safe, 1)
        {
            IsKnown = true,
            Power = 500,
            PossessionAmount = 1,
            PartyCoverageKnown = true,
            PartyCoverage = 4,
        };
        var acquiredCode = new NetherCodeState(10002, NetherCodeFamily.Rush, 1)
        {
            IsKnown = true,
            Power = 100,
            PossessionAmount = 1,
            PartyCoverageKnown = true,
            PartyCoverage = 4,
        };
        var driver = new FakeBattleResultCodeDriver
        {
            PopupResult = NetherRuntimePopupResult.Success(
                new NetherRuntimePopupContext
                {
                    Kind = NetherRuntimePopupKind.CodeOffer,
                    RuntimeGeneration = 1,
                    OwnerAction = NetherActionKind.BattleSettlement,
                    OwnerGeneration = 1,
                    Sequence = 1,
                }
            ),
            BeforeSnapshot = new NetherSnapshot
            {
                Status = NetherSessionStatus.Play,
                CodeCapacity = 5,
                Codes = new[] { preExisting },
            },
            AfterSnapshot = new NetherSnapshot
            {
                Status = NetherSessionStatus.Play,
                CodeCapacity = 5,
                Codes = new[] { preExisting, acquiredCode },
            },
            CandidatesResult = new(
                new[]
                {
                    new NetherCodeCandidate(10001, NetherCodeFamily.Safe, 1)
                    {
                        IsKnown = true,
                        Power = 900,
                        PartyCoverageKnown = true,
                        PartyCoverage = 4,
                    },
                    new NetherCodeCandidate(10002, NetherCodeFamily.Rush, 1)
                    {
                        IsKnown = true,
                        Power = 100,
                        PartyCoverageKnown = true,
                        PartyCoverage = 4,
                    },
                },
                true,
                string.Empty
            ),
            EvidenceResult = NetherRuntimeCodePolicyEvidenceResult.Success(new NetherCodePolicyEvidence
            {
                MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
                {
                    [10001] = new() { IsKnown = true, RiskRule = NetherCodeRiskRule.None },
                    [10002] = new() { IsKnown = true, RiskRule = NetherCodeRiskRule.None },
                },
            }),
        };

        var coordinator = new NetherBattleResultCodeCoordinator();
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };
        var recorded = new List<long>();
        NetherMonthlyCodeCollectionSnapshot monthly = CreateActiveSnapshot(codexOwned: new long[] { 10001 });

        NetherBattleResultCodeStep firstStep = coordinator.Pump(
            driver,
            settings,
            lockedLane: null,
            allowInvoke: true,
            monthlyCodeCollection: monthly,
            onConfirmedCodesAcquired: ids => recorded.AddRange(ids)
        );

        Assert.Equal(NetherBattleResultCodeStepKind.AwaitingNative, firstStep.Kind);
        Assert.NotNull(firstStep.Decision);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, firstStep.Decision!.DecisionTier);
        Assert.Equal(10002, firstStep.Decision.SelectedCodeId);
        Assert.Empty(recorded);

        NetherBattleResultCodeStep secondStep = coordinator.Pump(
            driver,
            settings,
            lockedLane: null,
            allowInvoke: true,
            monthlyCodeCollection: monthly,
            onConfirmedCodesAcquired: ids => recorded.AddRange(ids)
        );

        Assert.Equal(NetherBattleResultCodeStepKind.Completed, secondStep.Kind);
        Assert.Equal(new long[] { 10002 }, recorded);
        Assert.DoesNotContain(20001L, recorded);
    }
}
