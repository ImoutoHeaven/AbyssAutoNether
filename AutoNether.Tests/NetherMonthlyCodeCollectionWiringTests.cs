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

    [Fact]
    public void MonthlyMissionBridge_BeginAndPoll_CompletesHappyPath()
    {
        var t0 = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        int pollCalls = 0;
        var syncInput = new NetherMonthlyMissionSyncInput(
            t0,
            Array.Empty<NetherRawMissionTerm>(),
            Array.Empty<NetherRawMonthlyMissionRow>(),
            Array.Empty<long>(),
            Array.Empty<long>(),
            false,
            Array.Empty<long>()
        );
        using var bridge = new NetherMonthlyMissionBridge(
            testBegin: _ => true,
            testPoll: (_, gen, _, _) =>
            {
                pollCalls++;
                return pollCalls == 1
                    ? new NetherMonthlyMissionPollResult(NetherMonthlyMissionSyncState.InFlight, gen, null, "pending")
                    : new NetherMonthlyMissionPollResult(NetherMonthlyMissionSyncState.Completed, gen, syncInput, "ok");
            },
            testCancel: null
        );

        Assert.True(bridge.CanBegin(t0));
        Assert.True(bridge.TryBegin(t0, out string detail));
        Assert.True(bridge.IsInFlight);
        Assert.Equal(1, bridge.SyncGeneration);
        Assert.Equal("started:gen=1", detail);

        NetherMonthlyMissionPollResult first = bridge.Poll(t0.AddSeconds(1), Array.Empty<long>(), Array.Empty<long>());
        Assert.Equal(NetherMonthlyMissionSyncState.InFlight, first.State);
        Assert.True(bridge.IsInFlight);

        NetherMonthlyMissionPollResult second = bridge.Poll(t0.AddSeconds(2), Array.Empty<long>(), Array.Empty<long>());
        Assert.Equal(NetherMonthlyMissionSyncState.Completed, second.State);
        Assert.Same(syncInput, second.Input);
        Assert.False(bridge.IsInFlight);
        Assert.True(bridge.CanBegin(t0.AddSeconds(3)));
    }

    [Fact]
    public void MonthlyMissionBridge_TimeoutAfter15s_Triggers60sCooldownUntilExpiredOrReset()
    {
        var t0 = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        int cancelCalls = 0;
        using var bridge = new NetherMonthlyMissionBridge(
            testBegin: _ => true,
            testPoll: (_, gen, _, _) =>
                new NetherMonthlyMissionPollResult(NetherMonthlyMissionSyncState.InFlight, gen, null, "still-pending"),
            testCancel: () => cancelCalls++
        );

        Assert.True(bridge.TryBegin(t0, out _));
        DateTimeOffset timeoutAt = t0 + NetherMonthlyMissionBridge.DefaultTimeout;
        NetherMonthlyMissionPollResult timedOut = bridge.Poll(timeoutAt, Array.Empty<long>(), Array.Empty<long>());

        Assert.Equal(NetherMonthlyMissionSyncState.TimedOut, timedOut.State);
        Assert.Equal(1, cancelCalls);
        Assert.False(bridge.IsInFlight);
        Assert.False(bridge.CanBegin(timeoutAt.AddSeconds(59)));
        Assert.False(bridge.TryBegin(timeoutAt.AddSeconds(59), out string blockedDetail));
        Assert.Equal("sync-retry-cooldown-active", blockedDetail);

        Assert.True(bridge.CanBegin(timeoutAt + NetherMonthlyMissionBridge.DefaultRetryCooldown));

        Assert.True(bridge.TryBegin(timeoutAt + NetherMonthlyMissionBridge.DefaultRetryCooldown, out _));
        DateTimeOffset secondTimeout = timeoutAt + NetherMonthlyMissionBridge.DefaultRetryCooldown + NetherMonthlyMissionBridge.DefaultTimeout;
        Assert.Equal(
            NetherMonthlyMissionSyncState.TimedOut,
            bridge.Poll(secondTimeout, Array.Empty<long>(), Array.Empty<long>()).State
        );
        Assert.False(bridge.CanBegin(secondTimeout.AddSeconds(1)));
        bridge.ResetCooldown();
        Assert.True(bridge.CanBegin(secondTimeout.AddSeconds(1)));
    }

    [Fact]
    public void MonthlyMissionBridge_Faulted_Triggers60sCooldown()
    {
        var t0 = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        using var bridge = new NetherMonthlyMissionBridge(
            testBegin: _ => true,
            testPoll: (_, gen, _, _) =>
                new NetherMonthlyMissionPollResult(NetherMonthlyMissionSyncState.Faulted, gen, null, "network-error"),
            testCancel: null
        );

        Assert.True(bridge.TryBegin(t0, out _));
        DateTimeOffset faultAt = t0.AddSeconds(2);
        NetherMonthlyMissionPollResult fault = bridge.Poll(faultAt, Array.Empty<long>(), Array.Empty<long>());
        Assert.Equal(NetherMonthlyMissionSyncState.Faulted, fault.State);
        Assert.False(bridge.CanBegin(faultAt.AddSeconds(59)));
        Assert.True(bridge.CanBegin(faultAt + NetherMonthlyMissionBridge.DefaultRetryCooldown));
    }

    [Fact]
    public void MonthlyMissionBridge_Cancel_TransitionsToCancelledAndInvokesCancel()
    {
        var t0 = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        int cancelCalls = 0;
        using var bridge = new NetherMonthlyMissionBridge(
            testBegin: _ => true,
            testPoll: (_, gen, _, _) =>
                new NetherMonthlyMissionPollResult(NetherMonthlyMissionSyncState.InFlight, gen, null, "pending"),
            testCancel: () => cancelCalls++
        );

        Assert.True(bridge.TryBegin(t0, out _));
        bridge.Cancel();

        Assert.Equal(NetherMonthlyMissionSyncState.Cancelled, bridge.State);
        Assert.Equal(1, cancelCalls);
        Assert.False(bridge.IsInFlight);
    }

    [Fact]
    public void MonthlyMissionBridge_GenerationFencing_DiscardsStaleCompletion()
    {
        var t0 = new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero);
        var staleInput = new NetherMonthlyMissionSyncInput(
            t0,
            Array.Empty<NetherRawMissionTerm>(),
            Array.Empty<NetherRawMonthlyMissionRow>(),
            Array.Empty<long>(),
            Array.Empty<long>(),
            false,
            Array.Empty<long>()
        );
        using var bridge = new NetherMonthlyMissionBridge(
            testBegin: _ => true,
            testPoll: (_, gen, _, _) =>
                new NetherMonthlyMissionPollResult(
                    NetherMonthlyMissionSyncState.Completed,
                    gen - 1, // stale generation
                    staleInput,
                    "stale"
                ),
            testCancel: null
        );

        Assert.True(bridge.TryBegin(t0, out _));
        Assert.Equal(1, bridge.SyncGeneration);

        NetherMonthlyMissionPollResult result = bridge.Poll(t0.AddSeconds(1), Array.Empty<long>(), Array.Empty<long>());
        Assert.Equal(NetherMonthlyMissionSyncState.InFlight, result.State);
        Assert.Equal("stale-generation-discarded", result.Detail);
        Assert.Null(result.Input);
        Assert.True(bridge.IsInFlight);
    }

    [Fact]
    public void TryParseServerTimestamp_HandlesExplicitOffsetsAndNaiveJst()
    {
        Assert.True(NetherMonthlyMissionBridge.TryParseServerTimestamp("2026-06-25 05:00:00", out DateTimeOffset jst));
        Assert.Equal(TimeSpan.Zero, jst.Offset);
        Assert.Equal(new DateTimeOffset(2026, 6, 24, 20, 0, 0, TimeSpan.Zero), jst);

        Assert.True(NetherMonthlyMissionBridge.TryParseServerTimestamp("2026-06-25T05:00:00Z", out DateTimeOffset utc));
        Assert.Equal(TimeSpan.Zero, utc.Offset);
        Assert.Equal(new DateTimeOffset(2026, 6, 25, 5, 0, 0, TimeSpan.Zero), utc);

        Assert.True(NetherMonthlyMissionBridge.TryParseServerTimestamp("2026-06-25T05:00:00+02:00", out DateTimeOffset plus2));
        Assert.Equal(TimeSpan.Zero, plus2.Offset);
        Assert.Equal(new DateTimeOffset(2026, 6, 25, 3, 0, 0, TimeSpan.Zero), plus2);

        Assert.False(NetherMonthlyMissionBridge.TryParseServerTimestamp("", out _));
        Assert.False(NetherMonthlyMissionBridge.TryParseServerTimestamp(null, out _));
    }
}
