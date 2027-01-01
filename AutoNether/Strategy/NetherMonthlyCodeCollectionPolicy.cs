#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// L4 monthly Code-collection policy invoked from <see cref="NetherCodePolicy.Decide"/> under
/// <see cref="NetherStrategyMode.Equipment"/> when <c>MonthlyCodeCollectionEnabled</c> is true.
/// Evaluates offered candidates directly with hard-safety-only eligibility, bypassing
/// combat-valuation gating and opposed-family retention rules.
/// </summary>
internal static class NetherMonthlyCodeCollectionPolicy
{
    public const string SpareCapacityDetail = "monthly-collection;spare-capacity";
    public const string SpareCapacityRerollDetail = "monthly-collection;spare-capacity-reroll";
    public const string FullSlotEvictionDetail = "monthly-collection;full-slot-eviction";
    public const string AtCapacityRerollDetail = "monthly-collection;at-capacity-reroll";

    public static NetherCodeDecision? TryDecide(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> uniqueCandidates,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCombatLane lane
    )
    {
        NetherMonthlyCodeCollectionSnapshot? collection = evidence.MonthlyCodeCollection;
        if (collection == null)
            return null;

        bool authoritativeActive = collection.HasAuthoritativeTerm && collection.HasIncompleteFamily;
        bool codexFallbackActive = !collection.HasAuthoritativeTerm && collection.CodexAvailable;
        if (!authoritativeActive && !codexFallbackActive)
            return null;

        NetherRunKind runKind = NetherCodePolicy.ResolveRunKind(portfolio, evidence);
        HashSet<long> ownedIds = portfolio.CurrentCodes
            .Where(code => code != null && code.PossessionAmount > 0)
            .Select(code => code.CodeId)
            .ToHashSet();

        var audits = new List<NetherCodeCandidateAudit>(uniqueCandidates.Count);
        var progressCandidates = new List<RankedCandidate>();

        foreach (NetherCodeCandidate candidate in uniqueCandidates)
        {
            bool hardSafe = CheckHardSafety(
                candidate,
                portfolio,
                settings,
                evidence,
                out NetherCodeHardEligibilityEvidence? mechanic,
                out NetherCodeCandidateHardGate failGate,
                out string failDetail,
                out NetherStrategyUnknownReasonCode unknownCode
            );
            if (!hardSafe)
            {
                audits.Add(new NetherCodeCandidateAudit(candidate.CodeId, failGate, failDetail)
                {
                    UnknownReasonCode = unknownCode,
                });
                continue;
            }

            if (ownedIds.Contains(candidate.CodeId))
            {
                audits.Add(new NetherCodeCandidateAudit(
                    candidate.CodeId,
                    NetherCodeCandidateHardGate.None,
                    "monthly-collection-already-owned"
                ));
                continue;
            }

            NetherMonthlyCodeNovelty novelty = collection.ClassifyNovelty(candidate.CodeId);
            bool advances = IsProgressAdvancing(
                candidate,
                collection,
                novelty,
                authoritativeActive
            );
            if (!advances)
            {
                audits.Add(new NetherCodeCandidateAudit(
                    candidate.CodeId,
                    NetherCodeCandidateHardGate.None,
                    "monthly-collection-non-advancing"
                ));
                continue;
            }

            NetherMonthlyFamilyProgress familyProgress = collection.GetFamilyProgress(candidate.Family);
            int remainingToNext = authoritativeActive ? familyProgress.RemainingToNextMilestone : 0;
            int remainingToMax = authoritativeActive
                ? Math.Max(0, familyProgress.MaxMilestone - familyProgress.CurrentProgress)
                : 0;
            bool hasDisplayPower = NetherCodePolicy.TryGetNativeDisplayPower(candidate, out long displayPower);

            progressCandidates.Add(new RankedCandidate(
                candidate,
                novelty,
                remainingToNext,
                FamilySafetyRank(candidate.Family),
                RiskRuleRank(mechanic?.RiskRule ?? NetherCodeRiskRule.None),
                remainingToMax,
                hasDisplayPower,
                hasDisplayPower ? displayPower : 0L
            ));
            audits.Add(new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.None,
                "monthly-collection-advancing:" + novelty
            ));
        }

        progressCandidates.Sort((left, right) => CompareRankedCandidates(left, right, evidence));

        // Spare capacity branch
        if (portfolio.CurrentCodes.Count < portfolio.Capacity)
        {
            foreach (RankedCandidate ranked in progressCandidates)
            {
                IReadOnlyList<NetherCodeState> after = NetherCodePolicy.ApplyDecision(
                    portfolio.CurrentCodes,
                    ranked.Candidate,
                    removeCodeId: 0
                );
                if (NetherCodePolicy.TryGetIncompatibleThresholdFamily(after, evidence.ActiveParty, runKind, out _))
                    continue;

                return BuildSelectDecision(
                    ranked.Candidate.CodeId,
                    removeCodeId: 0,
                    lane,
                    SpareCapacityDetail,
                    Array.Empty<long>(),
                    after,
                    audits
                );
            }

            if (ShouldReroll(portfolio, settings, evidence, collection, authoritativeActive))
            {
                return BuildReloadDecision(lane, SpareCapacityRerollDetail, Array.Empty<long>(), audits);
            }

            return null;
        }

        // Full slot eviction branch
        IReadOnlyList<long> removableIds = NetherCodePolicy.GetReplaceableCodeIds(portfolio.CurrentCodes);
        Dictionary<long, NetherCodeState> ownedById = portfolio.CurrentCodes
            .Where(code => code != null && code.CodeId > 0)
            .GroupBy(code => code.CodeId)
            .ToDictionary(group => group.Key, group => group.First());
        HashSet<long> hardExcludedIds = evidence.HardExcludedCodeIds == null
            ? new HashSet<long>()
            : evidence.HardExcludedCodeIds.Where(id => id > 0).ToHashSet();

        foreach (RankedCandidate ranked in progressCandidates)
        {
            NetherCodeFamily opposing = NetherCodePolicy.Opposing(ranked.Candidate.Family);
            List<EvictionCandidate> evictionOrder = BuildEvictionOrder(
                removableIds,
                ownedById,
                hardExcludedIds,
                collection,
                runKind,
                opposing
            );
            foreach (EvictionCandidate eviction in evictionOrder)
            {
                if (eviction.CodeId == ranked.Candidate.CodeId)
                    continue;
                IReadOnlyList<NetherCodeState> after = NetherCodePolicy.ApplyDecision(
                    portfolio.CurrentCodes,
                    ranked.Candidate,
                    eviction.CodeId
                );
                if (NetherCodePolicy.TryGetIncompatibleThresholdFamily(after, evidence.ActiveParty, runKind, out _))
                    continue;

                return BuildSelectDecision(
                    ranked.Candidate.CodeId,
                    eviction.CodeId,
                    lane,
                    FullSlotEvictionDetail,
                    removableIds,
                    after,
                    audits
                );
            }
        }

        if (ShouldReroll(portfolio, settings, evidence, collection, authoritativeActive))
        {
            return BuildReloadDecision(lane, AtCapacityRerollDetail, removableIds, audits);
        }

        return null;
    }

    private static bool CheckHardSafety(
        NetherCodeCandidate candidate,
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        out NetherCodeHardEligibilityEvidence? mechanic,
        out NetherCodeCandidateHardGate failGate,
        out string failDetail,
        out NetherStrategyUnknownReasonCode unknownCode
    )
    {
        mechanic = null;
        failGate = NetherCodeCandidateHardGate.None;
        failDetail = string.Empty;
        unknownCode = NetherStrategyUnknownReasonCode.None;

        if (candidate == null
            || candidate.CodeId <= 0
            || !candidate.IsKnown
            || candidate.Family == NetherCodeFamily.Unknown
            || candidate.IsHappening)
        {
            failGate = NetherCodeCandidateHardGate.CandidateIdentity;
            failDetail = candidate?.IsHappening == true
                ? "happening-candidate-excluded-from-monthly-collection"
                : "invalid-candidate-identity";
            unknownCode = NetherStrategyUnknownReasonCode.CandidateIdentityInvalid;
            return false;
        }

        if (evidence.MechanicsByCodeId == null
            || !evidence.MechanicsByCodeId.TryGetValue(candidate.CodeId, out mechanic)
            || mechanic == null
            || !mechanic.IsKnown)
        {
            failGate = NetherCodeCandidateHardGate.NativeMechanics;
            failDetail = mechanic?.UnknownReason is { Length: > 0 } reason
                ? reason
                : "offered-code-native-mechanic-unavailable";
            unknownCode = NetherStrategyUnknownReasonCode.NativeMechanicsUnavailable;
            return false;
        }

        if (mechanic.RiskRule == NetherCodeRiskRule.AdverseErosionAdjustment)
        {
            failGate = NetherCodeCandidateHardGate.RiskRule;
            failDetail = "adverse-erosion-adjustment-blocked";
            return false;
        }

        if (mechanic.RiskRule == NetherCodeRiskRule.MinimumErosionSeventy
            && !NetherCodePolicy.AllowsNether2HighErosionRisk(portfolio, settings, evidence))
        {
            failGate = NetherCodeCandidateHardGate.RiskRule;
            failDetail = "minimum-erosion-seventy-blocked";
            return false;
        }

        if (mechanic.RiskRule == NetherCodeRiskRule.ConditionalFiftyToSeventy
            && !NetherCodePolicy.IsConditionalRiskAllowed(portfolio, settings, evidence))
        {
            failGate = NetherCodeCandidateHardGate.RiskRule;
            failDetail = "conditional-fifty-to-seventy-blocked";
            return false;
        }

        if (mechanic.UniformCrestTargetRow != NetherCodeTargetRow.None)
        {
            if (mechanic.UniformCrestFamily is not (NetherCodeFamily.Rush or NetherCodeFamily.Impact)
                || evidence.ActiveParty == null)
            {
                failGate = NetherCodeCandidateHardGate.CrestCompatibility;
                failDetail = "uniform-crest-party-unavailable";
                unknownCode = NetherStrategyUnknownReasonCode.CrestEvidenceUnavailable;
                return false;
            }

            NetherCrestIdentity requiredCrest = NetherCodePolicy.CrestForFamily(mechanic.UniformCrestFamily);
            NetherCodeTargetRow targetRow = mechanic.UniformCrestTargetRow;
            NetherStrategyPartyMember[] recipients = evidence.ActiveParty
                .Where(member => member != null && member.IsAlive)
                .Where(member => NetherCodeTargetRowRules.Matches(
                    targetRow,
                    NetherCodePolicy.PartyPositionOf(member)
                ))
                .ToArray();
            if (requiredCrest == NetherCrestIdentity.Unknown
                || recipients.Length == 0
                || !recipients.All(member => NetherCodePolicy.CrestOf(member) == requiredCrest))
            {
                failGate = NetherCodeCandidateHardGate.CrestCompatibility;
                failDetail = "uniform-crest-incompatible";
                return false;
            }
        }

        return true;
    }

    private static bool IsProgressAdvancing(
        NetherCodeCandidate candidate,
        NetherMonthlyCodeCollectionSnapshot collection,
        NetherMonthlyCodeNovelty novelty,
        bool authoritativeActive
    )
    {
        if (authoritativeActive)
        {
            if (collection.GetFamilyProgress(candidate.Family).Tier != NetherMonthlyMissionTier.Incomplete)
                return false;
            return novelty is NetherMonthlyCodeNovelty.GuaranteedUncollected
                or NetherMonthlyCodeNovelty.LikelyUncollected;
        }

        // Codex-only fallback when no authoritative active term exists.
        return collection.CodexAvailable
            && novelty == NetherMonthlyCodeNovelty.GuaranteedUncollected
            && !collection.SessionProvisionalAcquiredCodeIds.Contains(candidate.CodeId);
    }

    private static int CompareRankedCandidates(
        RankedCandidate left,
        RankedCandidate right,
        NetherCodePolicyEvidence evidence
    )
    {
        int cmp = ((int)left.Novelty).CompareTo((int)right.Novelty);
        if (cmp != 0)
            return cmp;

        cmp = left.RemainingToNextMilestone.CompareTo(right.RemainingToNextMilestone);
        if (cmp != 0)
            return cmp;

        cmp = left.SafetyRank.CompareTo(right.SafetyRank);
        if (cmp != 0)
            return cmp;

        cmp = left.RiskRank.CompareTo(right.RiskRank);
        if (cmp != 0)
            return cmp;

        cmp = left.RemainingToMaxMilestone.CompareTo(right.RemainingToMaxMilestone);
        if (cmp != 0)
            return cmp;

        // Normal Equipment tie-break: quantified portfolio value if both available, else display power, else lower CodeId.
        if (TryCompareQuantifiedCombatValue(left.Candidate.CodeId, right.Candidate.CodeId, evidence, out int combatCmp)
            && combatCmp != 0)
        {
            return combatCmp;
        }

        if (left.HasDisplayPower && right.HasDisplayPower)
        {
            cmp = right.DisplayPower.CompareTo(left.DisplayPower);
            if (cmp != 0)
                return cmp;
        }

        return left.Candidate.CodeId.CompareTo(right.Candidate.CodeId);
    }

    private static bool TryCompareQuantifiedCombatValue(
        long leftCodeId,
        long rightCodeId,
        NetherCodePolicyEvidence evidence,
        out int comparison
    )
    {
        comparison = 0;
        if (evidence.MechanismValuesByCodeId == null
            || !evidence.MechanismValuesByCodeId.TryGetValue(leftCodeId, out NetherMechanismValue leftVal)
            || !evidence.MechanismValuesByCodeId.TryGetValue(rightCodeId, out NetherMechanismValue rightVal))
        {
            return false;
        }
        if (leftVal.Kind != NetherCombatValueEvidenceKind.Quantified
            || rightVal.Kind != NetherCombatValueEvidenceKind.Quantified
            || leftVal.Quantity.Kind != rightVal.Quantity.Kind
            || leftVal.Quantity.Kind == NetherMechanismQuantityKind.None)
        {
            return false;
        }
        // Higher quantity wins (sort ascending -> reverse comparison).
        comparison = rightVal.Quantity.Value.CompareTo(leftVal.Quantity.Value);
        return true;
    }

    private static List<EvictionCandidate> BuildEvictionOrder(
        IReadOnlyList<long> removableIds,
        IReadOnlyDictionary<long, NetherCodeState> ownedById,
        HashSet<long> hardExcludedIds,
        NetherMonthlyCodeCollectionSnapshot collection,
        NetherRunKind runKind,
        NetherCodeFamily opposingFamily
    )
    {
        var result = new List<EvictionCandidate>(removableIds.Count);
        foreach (long codeId in removableIds)
        {
            if (!ownedById.TryGetValue(codeId, out NetherCodeState? code))
                continue;

            int bucket;
            if (hardExcludedIds.Contains(codeId))
            {
                bucket = 1;
            }
            else if (IsErosionReducingSafe(code))
            {
                // In Nether 1, never evict erosion-reducing Safe codes (unless hard-excluded above).
                if (runKind == NetherRunKind.Nether1)
                    continue;
                bucket = 6;
            }
            else if (collection.ClassifyNovelty(codeId) == NetherMonthlyCodeNovelty.AlreadyCollectedThisTerm)
            {
                bucket = 2;
            }
            else if (code.MasterEffectType == NetherCodeMasterEffectType.ResearchPointBonus)
            {
                bucket = 3;
            }
            else if (collection.ClassifyNovelty(codeId) == NetherMonthlyCodeNovelty.LikelyUncollected)
            {
                bucket = 4;
            }
            else
            {
                bucket = 5;
            }

            bool isOpposing = opposingFamily != NetherCodeFamily.Unknown && code.Family == opposingFamily;
            bool hasPower = NetherCodePolicy.TryGetNativeDisplayPower(code, out long power);
            result.Add(new EvictionCandidate(
                codeId,
                bucket,
                isOpposing ? 0 : 1,
                hasPower ? 0 : 1,
                hasPower ? power : 0L
            ));
        }

        result.Sort((left, right) =>
        {
            int cmp = left.Bucket.CompareTo(right.Bucket);
            if (cmp != 0)
                return cmp;
            cmp = left.OpposingRank.CompareTo(right.OpposingRank);
            if (cmp != 0)
                return cmp;
            cmp = left.HasPowerRank.CompareTo(right.HasPowerRank);
            if (cmp != 0)
                return cmp;
            cmp = left.DisplayPower.CompareTo(right.DisplayPower);
            if (cmp != 0)
                return cmp;
            return left.CodeId.CompareTo(right.CodeId);
        });
        return result;
    }

    private static bool IsErosionReducingSafe(NetherCodeState code) =>
        code.Family == NetherCodeFamily.Safe
        && code.MasterEffectType is NetherCodeMasterEffectType.ErosionAdditionDown
            or NetherCodeMasterEffectType.ErosionRateDown;

    private static bool ShouldReroll(
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherMonthlyCodeCollectionSnapshot collection,
        bool authoritativeActive
    )
    {
        if (portfolio.DecisionEpoch != 0 || portfolio.ReloadCount <= settings.CodeReloadReserve)
            return false;

        if (!authoritativeActive)
            return collection.CodexAvailable;

        bool riskFeasible = NetherCodePolicy.AllowsNether2HighErosionRisk(portfolio, settings, evidence)
            || NetherCodePolicy.IsConditionalRiskAllowed(portfolio, settings, evidence);

        foreach (NetherCodeFamily family in NetherMonthlyCodeCollectionMapper.AllFamilies)
        {
            if (collection.GetFamilyProgress(family).Tier != NetherMonthlyMissionTier.Incomplete)
                continue;
            if (family is NetherCodeFamily.Safe or NetherCodeFamily.Rush or NetherCodeFamily.Impact)
                return true;
            if (family == NetherCodeFamily.Risk && riskFeasible)
                return true;
        }
        return false;
    }

    private static int FamilySafetyRank(NetherCodeFamily family) => family switch
    {
        NetherCodeFamily.Safe => 0,
        NetherCodeFamily.Rush => 1,
        NetherCodeFamily.Impact => 1,
        NetherCodeFamily.Risk => 2,
        _ => 3,
    };

    private static int RiskRuleRank(NetherCodeRiskRule rule) => rule switch
    {
        NetherCodeRiskRule.None => 0,
        NetherCodeRiskRule.ConditionalFiftyToSeventy => 1,
        NetherCodeRiskRule.MinimumErosionSeventy => 2,
        NetherCodeRiskRule.AdverseErosionAdjustment => 3,
        _ => 3,
    };

    private static NetherCodeDecision BuildSelectDecision(
        long selectedCodeId,
        long removeCodeId,
        NetherCombatLane lane,
        string detail,
        IReadOnlyList<long> removableIds,
        IReadOnlyList<NetherCodeState> after,
        List<NetherCodeCandidateAudit> audits
    )
    {
        NetherCodeCandidateAudit[] finalizedAudits = audits
            .Select(audit => audit.CodeId == selectedCodeId
                ? audit with { SelectionTier = NetherCodeDecisionTier.MonthlyCodeCollection }
                : audit)
            .ToArray();
        return new NetherCodeDecision
        {
            Kind = NetherCodeDecisionKind.Select,
            SelectedCodeId = selectedCodeId,
            RemoveCodeId = removeCodeId,
            LockedLane = lane,
            Detail = detail,
            RemovableCodeIds = removableIds,
            CandidateAudits = finalizedAudits,
            RetainedCodeIds = after
                .Where(code => code != null && code.PossessionAmount > 0)
                .Select(code => code.CodeId)
                .Distinct()
                .OrderBy(id => id)
                .ToArray(),
            DecisionTier = NetherCodeDecisionTier.MonthlyCodeCollection,
        };
    }

    private static NetherCodeDecision BuildReloadDecision(
        NetherCombatLane lane,
        string detail,
        IReadOnlyList<long> removableIds,
        List<NetherCodeCandidateAudit> audits
    ) => new()
    {
        Kind = NetherCodeDecisionKind.Reload,
        LockedLane = lane,
        Detail = detail,
        RemovableCodeIds = removableIds,
        CandidateAudits = audits.ToArray(),
        DecisionTier = NetherCodeDecisionTier.MonthlyCodeCollection,
    };

    private readonly record struct RankedCandidate(
        NetherCodeCandidate Candidate,
        NetherMonthlyCodeNovelty Novelty,
        int RemainingToNextMilestone,
        int SafetyRank,
        int RiskRank,
        int RemainingToMaxMilestone,
        bool HasDisplayPower,
        long DisplayPower
    );

    private readonly record struct EvictionCandidate(
        long CodeId,
        int Bucket,
        int OpposingRank,
        int HasPowerRank,
        long DisplayPower
    );
}
