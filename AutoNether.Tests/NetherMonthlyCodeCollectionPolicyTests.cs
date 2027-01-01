#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherMonthlyCodeCollectionPolicyTests
{
    private readonly NetherCodePolicy _policy = new();

    private static NetherCodeCandidate Candidate(
        long id,
        NetherCodeFamily family,
        int power = 100,
        NetherCodeMasterEffectType effect = NetherCodeMasterEffectType.Unknown,
        bool isHappening = false
    ) => new(id, family, 1)
    {
        IsKnown = true,
        Power = power,
        PartyCoverageKnown = true,
        PartyCoverage = 4,
        MasterEffectType = effect,
        IsHappening = isHappening,
    };

    private static NetherCodeState Owned(
        long id,
        NetherCodeFamily family,
        int power = 100,
        NetherCodeMasterEffectType effect = NetherCodeMasterEffectType.Unknown
    ) => new(id, family, 1)
    {
        IsKnown = true,
        Power = power,
        PossessionAmount = 1,
        PartyCoverageKnown = true,
        PartyCoverage = 4,
        MasterEffectType = effect,
    };

    private static NetherCodeHardEligibilityEvidence SafeMechanic(
        NetherCodeRiskRule risk = NetherCodeRiskRule.None
    ) => new()
    {
        IsKnown = true,
        RiskRule = risk,
    };

    private static NetherMonthlyCodeCollectionSnapshot Snapshot(
        Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>? families = null,
        long[]? acquired = null,
        long[]? codex = null,
        bool codexAvailable = true,
        bool hasTerm = true,
        long[]? provisional = null
    ) => new()
    {
        HasAuthoritativeTerm = hasTerm,
        TermId = hasTerm ? 10 : 0,
        TermStartAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
        TermEndAt = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero),
        Families = families ?? new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
        {
            [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 2, 5, 20, NetherMonthlyMissionTier.Incomplete),
            [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
            [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 4, 5, 20, NetherMonthlyMissionTier.Incomplete),
            [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 0, 5, 20, NetherMonthlyMissionTier.Incomplete),
        },
        AcquiredCodeIds = acquired ?? Array.Empty<long>(),
        CodexAvailable = codexAvailable,
        CodexOwnedCodeIds = codex ?? Array.Empty<long>(),
        SessionProvisionalAcquiredCodeIds = provisional ?? Array.Empty<long>(),
    };

    [Fact]
    public void SpareCapacity_PrefersGuaranteedUncollectedOverHigherPowerLikelyUncollected()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            ReloadCount = 2,
        };
        var candidates = new[]
        {
            Candidate(10001, NetherCodeFamily.Safe, power: 900),
            Candidate(10002, NetherCodeFamily.Rush, power: 100),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(codex: new long[] { 10001 }),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(10002, decision.SelectedCodeId);
        Assert.Equal(0, decision.RemoveCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
        Assert.Equal(NetherMonthlyCodeCollectionPolicy.SpareCapacityDetail, decision.Detail);
    }

    [Fact]
    public void FullSlotEviction_Nether1NeverEvictsErosionReducingSafe_EvictsAlreadyCollectedFirst()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 2,
            CurrentCodes = new[]
            {
                Owned(30001, NetherCodeFamily.Safe, power: 10, effect: NetherCodeMasterEffectType.ErosionAdditionDown),
                Owned(20001, NetherCodeFamily.Impact, power: 500),
            },
            ReloadCount = 0,
            RunKind = NetherRunKind.Nether1,
        };
        var candidates = new[]
        {
            Candidate(10005, NetherCodeFamily.Rush, power: 100),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10005] = SafeMechanic(),
            },
            RunKind = NetherRunKind.Nether1,
            MonthlyCodeCollection = Snapshot(
                acquired: new long[] { 30001, 20001 },
                codex: new long[] { 30001, 20001 }
            ),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(10005, decision.SelectedCodeId);
        Assert.Equal(20001, decision.RemoveCodeId);
        Assert.Equal(NetherMonthlyCodeCollectionPolicy.FullSlotEvictionDetail, decision.Detail);
    }

    [Fact]
    public void FullSlotEviction_InNether2_AllowsEvictingErosionReducingSafeLast()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 1,
            CurrentCodes = new[]
            {
                Owned(30001, NetherCodeFamily.Safe, power: 10, effect: NetherCodeMasterEffectType.ErosionRateDown),
            },
            ReloadCount = 0,
            RunKind = NetherRunKind.Nether2,
        };
        var candidates = new[]
        {
            Candidate(110005, NetherCodeFamily.Rush, power: 100),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [110005] = SafeMechanic(),
            },
            RunKind = NetherRunKind.Nether2,
            MonthlyCodeCollection = Snapshot(
                acquired: new long[] { 30001 },
                codex: new long[] { 30001 }
            ),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(110005, decision.SelectedCodeId);
        Assert.Equal(30001, decision.RemoveCodeId);
    }

    [Fact]
    public void SpareCapacity_BlocksAdverseRiskAndRerollsAtEpochZero()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            ReloadCount = 2,
            DecisionEpoch = 0,
        };
        var candidates = new[]
        {
            Candidate(40001, NetherCodeFamily.Risk, power: 500),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [40001] = SafeMechanic(NetherCodeRiskRule.AdverseErosionAdjustment),
            },
            MonthlyCodeCollection = Snapshot(),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
            CodeReloadReserve = 1,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Reload, decision.Kind);
        Assert.Equal(NetherMonthlyCodeCollectionPolicy.SpareCapacityRerollDetail, decision.Detail);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void CodexFallback_SelectsGuaranteedUncollectedWhenNoAuthoritativeTerm()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            ReloadCount = 0,
        };
        var candidates = new[]
        {
            Candidate(10001, NetherCodeFamily.Rush, power: 500), // in codex
            Candidate(10002, NetherCodeFamily.Rush, power: 200), // provisional
            Candidate(10003, NetherCodeFamily.Safe, power: 100), // guaranteed uncollected & not provisional
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
                [10003] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(
                hasTerm: false,
                codex: new long[] { 10001 },
                provisional: new long[] { 10002 }
            ),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(10003, decision.SelectedCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void HappeningOffer_AlwaysTakesPrecedenceOverMonthlyCollection()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            IsPendingHappeningOffer = true,
        };
        var candidates = new[]
        {
            Candidate(115001, NetherCodeFamily.Risk, power: -1000, isHappening: true),
            Candidate(115002, NetherCodeFamily.Risk, power: -500, isHappening: true),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [115001] = SafeMechanic(),
                [115002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.NotEqual(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void DisabledFlag_DoesNotInvokeMonthlyCollection()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
        };
        var candidates = new[]
        {
            Candidate(10001, NetherCodeFamily.Safe, power: 900),
            Candidate(10002, NetherCodeFamily.Rush, power: 100),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(codex: new long[] { 10001 }),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = false,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.NotEqual(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }
}
