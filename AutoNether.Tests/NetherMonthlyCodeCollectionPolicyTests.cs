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

    [Fact]
    public void NullMonthlyCodeCollection_ProducesIdenticalResultToNormalEquipmentMode()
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
            MonthlyCodeCollection = null,
        };
        var enabled = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };
        var disabled = enabled with { MonthlyCodeCollectionEnabled = false };

        NetherCodeDecision withFlag = _policy.Decide(portfolio, candidates, enabled, evidence);
        NetherCodeDecision withoutFlag = _policy.Decide(portfolio, candidates, disabled, evidence);

        Assert.Equal(withoutFlag.Kind, withFlag.Kind);
        Assert.Equal(withoutFlag.SelectedCodeId, withFlag.SelectedCodeId);
        Assert.Equal(withoutFlag.RemoveCodeId, withFlag.RemoveCodeId);
        Assert.Equal(withoutFlag.DecisionTier, withFlag.DecisionTier);
        Assert.Equal(withoutFlag.Detail, withFlag.Detail);
    }

    [Fact]
    public void OpposingFamily_UncollectedHardSafeNether2Risk_AcceptedWhenSafeHeld()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = new[] { Owned(30001, NetherCodeFamily.Safe, power: 200) },
            RunKind = NetherRunKind.Nether2,
        };
        var candidates = new[]
        {
            Candidate(140001, NetherCodeFamily.Risk, power: 100),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [140001] = SafeMechanic(NetherCodeRiskRule.MinimumErosionSeventy),
            },
            RunKind = NetherRunKind.Nether2,
            MonthlyCodeCollection = Snapshot(
                families: new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
                {
                    [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 3, 5, 20, NetherMonthlyMissionTier.Incomplete),
                }
            ),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
            Nether2MaxErosionLimit = 100,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(140001, decision.SelectedCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void UnquantifiedUncollectedAtCapacity_BypassesHasEquipmentSelectionEvidence()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 1,
            CurrentCodes = new[] { Owned(20001, NetherCodeFamily.Impact, power: 500) },
            ReloadCount = 0,
        };
        var unquantified = new NetherCodeCandidate(10009, NetherCodeFamily.Rush, 1)
        {
            IsKnown = true,
            Power = 100,
            PartyCoverageKnown = false, // no valid native display power
            PartyCoverage = 0,
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10009] = SafeMechanic(),
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [10009] = NetherMechanismValue.ReachableUnquantified("unquantified-test"),
            },
            MonthlyCodeCollection = Snapshot(acquired: new long[] { 20001 }, codex: new long[] { 20001 }),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, new[] { unquantified }, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(10009, decision.SelectedCodeId);
        Assert.Equal(20001, decision.RemoveCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void ClosestToMilestoneFillFirst_Gap1BeatsGap4()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
        };
        var candidates = new[]
        {
            Candidate(10001, NetherCodeFamily.Safe, power: 900), // gap 4
            Candidate(10002, NetherCodeFamily.Impact, power: 100), // gap 1
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(
                families: new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
                {
                    [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 14, 15, 20, NetherMonthlyMissionTier.Incomplete),
                    [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 6, 10, 20, NetherMonthlyMissionTier.Incomplete),
                    [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                }
            ),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(10002, decision.SelectedCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void AllFamiliesComplete_FallsThroughToIdenticalNormalEquipmentDecision()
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
        var completeFamilies = new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
        {
            [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
            [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 20, 0, 20, NetherMonthlyMissionTier.EligibleToClaim),
            [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
            [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 20, 0, 20, NetherMonthlyMissionTier.EligibleToClaim),
        };
        var evidenceWithSnapshot = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(families: completeFamilies),
        };
        var evidenceWithoutSnapshot = evidenceWithSnapshot with { MonthlyCodeCollection = null };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision actual = _policy.Decide(portfolio, candidates, settings, evidenceWithSnapshot);
        NetherCodeDecision expected = _policy.Decide(portfolio, candidates, settings, evidenceWithoutSnapshot);

        Assert.NotEqual(NetherCodeDecisionTier.MonthlyCodeCollection, actual.DecisionTier);
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.SelectedCodeId, actual.SelectedCodeId);
        Assert.Equal(expected.Detail, actual.Detail);
    }

    [Fact]
    public void SafetyTieBreak_PrefersSafeOverRushOverRisk()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            RunKind = NetherRunKind.Nether2,
        };
        var sameProgressFamilies = new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
        {
            [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 2, 5, 20, NetherMonthlyMissionTier.Incomplete),
            [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 2, 5, 20, NetherMonthlyMissionTier.Incomplete),
            [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 2, 5, 20, NetherMonthlyMissionTier.Incomplete),
            [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 2, 5, 20, NetherMonthlyMissionTier.Incomplete),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
            Nether2MaxErosionLimit = 100,
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
                [10003] = SafeMechanic(),
            },
            RunKind = NetherRunKind.Nether2,
            MonthlyCodeCollection = Snapshot(families: sameProgressFamilies),
        };

        NetherCodeDecision pickSafe = _policy.Decide(
            portfolio,
            new[]
            {
                Candidate(10001, NetherCodeFamily.Risk, power: 900),
                Candidate(10002, NetherCodeFamily.Rush, power: 800),
                Candidate(10003, NetherCodeFamily.Safe, power: 100),
            },
            settings,
            evidence
        );
        Assert.Equal(10003, pickSafe.SelectedCodeId);

        NetherCodeDecision pickRush = _policy.Decide(
            portfolio,
            new[]
            {
                Candidate(10001, NetherCodeFamily.Risk, power: 900),
                Candidate(10002, NetherCodeFamily.Rush, power: 100),
            },
            settings,
            evidence
        );
        Assert.Equal(10002, pickRush.SelectedCodeId);
    }

    [Fact]
    public void HardSafety_RejectsCrestIncompatibleAndEnforcesConditionalAndHighErosionRiskRules()
    {
        var party = new[]
        {
            new NetherStrategyPartyMember(1, 0, NetherPartyPosition.Forward, 2, NetherCrestIdentity.Impact, 1000, true, 1, 1),
        };
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            ReloadCount = 0,
            RunKind = NetherRunKind.Nether1,
        };
        var candidates = new[]
        {
            Candidate(10001, NetherCodeFamily.Rush), // crest-incompatible (party has Impact, requires Passion)
            Candidate(40001, NetherCodeFamily.Risk), // ConditionalFiftyToSeventy outside band
            Candidate(40002, NetherCodeFamily.Risk), // MinimumErosionSeventy in Nether 1
        };
        var evidence = new NetherCodePolicyEvidence
        {
            ActiveParty = party,
            ErosionHorizonKnown = true,
            ProjectedMinimumErosion = 10,
            ProjectedMaximumErosion = 80,
            RecoverableToFiftySeventyBand = false,
            RunKind = NetherRunKind.Nether1,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = new()
                {
                    IsKnown = true,
                    UniformCrestFamily = NetherCodeFamily.Rush,
                    UniformCrestTargetRow = NetherCodeTargetRow.All,
                },
                [40001] = SafeMechanic(NetherCodeRiskRule.ConditionalFiftyToSeventy),
                [40002] = SafeMechanic(NetherCodeRiskRule.MinimumErosionSeventy),
            },
            MonthlyCodeCollection = Snapshot(),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.NotEqual(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void PossessionAmountZero_TreatsCandidateAsUnowned()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = new[]
            {
                Owned(10005, NetherCodeFamily.Rush, power: 100) with { PossessionAmount = 0 },
            },
            ReloadCount = 0,
        };
        var candidates = new[] { Candidate(10005, NetherCodeFamily.Rush, power: 100) };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10005] = SafeMechanic(),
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
        Assert.Equal(10005, decision.SelectedCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void RerollGuard_NoDoubleRerollAtEpochGreaterThanZero_AndInfeasibleRiskDoesNotBurnReload()
    {
        var candidates = new[] { Candidate(10001, NetherCodeFamily.Impact) };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
            },
            RunKind = NetherRunKind.Nether1,
            ErosionHorizonKnown = true,
            ProjectedMinimumErosion = 10,
            ProjectedMaximumErosion = 80,
            RecoverableToFiftySeventyBand = false,
            MonthlyCodeCollection = Snapshot(),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
            CodeReloadReserve = 0,
        };

        // Epoch > 0 blocks reroll
        var afterRerollPortfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            ReloadCount = 3,
            DecisionEpoch = 1,
        };
        NetherCodeDecision epochDecision = _policy.Decide(afterRerollPortfolio, candidates, settings, evidence);
        Assert.NotEqual(NetherCodeDecisionKind.Reload, epochDecision.Kind);

        // Only Risk incomplete in Nether 1 with infeasible horizon -> does not burn reload
        var riskOnlyEvidence = evidence with
        {
            MonthlyCodeCollection = Snapshot(
                families: new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>
                {
                    [NetherCodeFamily.Rush] = new(NetherCodeFamily.Rush, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Impact] = new(NetherCodeFamily.Impact, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Safe] = new(NetherCodeFamily.Safe, 20, 0, 20, NetherMonthlyMissionTier.Claimed),
                    [NetherCodeFamily.Risk] = new(NetherCodeFamily.Risk, 1, 5, 20, NetherMonthlyMissionTier.Incomplete),
                }
            ),
        };
        var freshPortfolio = afterRerollPortfolio with { DecisionEpoch = 0 };
        NetherCodeDecision riskDecision = _policy.Decide(freshPortfolio, candidates, settings, riskOnlyEvidence);
        Assert.NotEqual(NetherCodeDecisionKind.Reload, riskDecision.Kind);
    }

    [Fact]
    public void ResearchMode_IgnoresMonthlyCodeCollectionEnabled()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
        };
        var candidates = new[]
        {
            Candidate(10001, NetherCodeFamily.Safe, power: 100),
            Candidate(10002, NetherCodeFamily.Rush, power: 900),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [10001] = SafeMechanic(),
                [10002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(codex: new long[] { 10002 }),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Research,
            ResearchPrimaryFamily = NetherCodeFamily.Rush,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.NotEqual(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }

    [Fact]
    public void MixedOfferWithHappening_ExcludesHappeningCandidateInCheckHardSafety()
    {
        var portfolio = new NetherCodePortfolio
        {
            IsMasterComplete = true,
            Capacity = 5,
            CurrentCodes = Array.Empty<NetherCodeState>(),
            IsPendingHappeningOffer = false,
        };
        var candidates = new[]
        {
            Candidate(115001, NetherCodeFamily.Safe, power: 999, isHappening: true),
            Candidate(10002, NetherCodeFamily.Rush, power: 100, isHappening: false),
        };
        var evidence = new NetherCodePolicyEvidence
        {
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [115001] = SafeMechanic(),
                [10002] = SafeMechanic(),
            },
            MonthlyCodeCollection = Snapshot(codex: new long[] { 10002 }),
        };
        var settings = new NetherAutoClimbSettings
        {
            StrategyMode = NetherStrategyMode.Equipment,
            MonthlyCodeCollectionEnabled = true,
        };

        NetherCodeDecision decision = _policy.Decide(portfolio, candidates, settings, evidence);

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(10002, decision.SelectedCodeId);
        Assert.Equal(NetherCodeDecisionTier.MonthlyCodeCollection, decision.DecisionTier);
    }
}
