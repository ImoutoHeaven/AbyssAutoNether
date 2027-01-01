#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;


internal enum NetherCodeRiskRule
{
    None = 0,
    MinimumErosionSeventy,
    AdverseErosionAdjustment,
    ConditionalFiftyToSeventy,
}

/// <summary>
/// Candidate-local, typed mechanic classification. Current Code IDs may be used to characterize
/// known assets, but eligibility consumes these native relationships rather than the identifier.
/// </summary>
internal sealed record NetherCodeHardEligibilityEvidence
{
    public bool IsKnown { get; init; }
    public string UnknownReason { get; init; } = string.Empty;
    public NetherCodeFamily UniformCrestFamily { get; init; } = NetherCodeFamily.Unknown;
    public NetherCodeTargetRow UniformCrestTargetRow { get; init; }
    public NetherCodeRiskRule RiskRule { get; init; }
    public int ResearchRateOverwrite { get; init; }
}

internal enum NetherOpposedFamilyPair
{
    RushImpact = 0,
    SafeRisk,
}

internal sealed record NetherFamilyRetentionEvidence
{
    public bool IsKnown { get; init; }
    public NetherCodeFamily PreferredFamily { get; init; } = NetherCodeFamily.Unknown;
    public string Detail { get; init; } = string.Empty;

    public static NetherFamilyRetentionEvidence Known(NetherCodeFamily preferredFamily) => new()
    {
        IsKnown = true,
        PreferredFamily = preferredFamily,
    };

    public static NetherFamilyRetentionEvidence Equal(string detail) => new()
    {
        IsKnown = true,
        PreferredFamily = NetherCodeFamily.Unknown,
        Detail = string.IsNullOrWhiteSpace(detail)
            ? "opposed-family-complete-portfolios-equal"
            : detail + ":equal",
    };

    public static NetherFamilyRetentionEvidence Unknown(string detail) => new()
    {
        Detail = string.IsNullOrWhiteSpace(detail)
            ? "opposed-family-complete-portfolio-unavailable"
            : detail,
    };
}

internal sealed record NetherCodePolicyEvidence
{
    public IReadOnlyDictionary<long, NetherCodeHardEligibilityEvidence> MechanicsByCodeId { get; init; } =
        new Dictionary<long, NetherCodeHardEligibilityEvidence>();
    public IReadOnlyList<NetherStrategyPartyMember>? ActiveParty { get; init; }
    public IReadOnlyList<NetherStrategyResearchFamilyState>? Research { get; init; }
    public IReadOnlyDictionary<long, NetherMechanismValue> MechanismValuesByCodeId { get; init; } =
        new Dictionary<long, NetherMechanismValue>();
    public IReadOnlyDictionary<NetherCodeMutationKey, NetherCodeEquipmentMutationEvidence>
        EquipmentMutationValuesByKey { get; init; } =
            new Dictionary<NetherCodeMutationKey, NetherCodeEquipmentMutationEvidence>();
    public NetherCodeFamily ActiveResearchFamily { get; init; } = NetherCodeFamily.Unknown;
    public IReadOnlyDictionary<NetherOpposedFamilyPair, NetherFamilyRetentionEvidence>
        FamilyRetentionByPair { get; init; } =
            new Dictionary<NetherOpposedFamilyPair, NetherFamilyRetentionEvidence>();
    /// <summary>Owned Codes whose native mechanics are already hard-excluded.</summary>
    public IReadOnlyList<long> HardExcludedCodeIds { get; init; } = Array.Empty<long>();
    /// <summary>
    /// Completed-family IDs that an authoritative settlement projection proved surplus. Without
    /// this list a completed family is never treated as disposable merely because it is off-target.
    /// </summary>
    public IReadOnlyList<long> ProvablySurplusCompletedCodeIds { get; init; } = Array.Empty<long>();
    public bool ErosionHorizonKnown { get; init; }
    public int ProjectedMinimumErosion { get; init; }
    public int ProjectedMaximumErosion { get; init; }
    public bool RecoverableToFiftySeventyBand { get; init; }
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Nether1;
    public NetherMonthlyCodeCollectionSnapshot? MonthlyCodeCollection { get; init; }
}

internal readonly record struct NetherRuntimeCodePolicyEvidenceResult(
    NetherCodePolicyEvidence? Evidence,
    string Detail
)
{
    public NetherStrategyEvidenceAudit? StrategyAudit { get; init; }
    public bool IsSuccess => Evidence != null && Detail.Length == 0;

    public static NetherRuntimeCodePolicyEvidenceResult Success(NetherCodePolicyEvidence evidence) =>
        new(evidence ?? throw new ArgumentNullException(nameof(evidence)), string.Empty);

    public static NetherRuntimeCodePolicyEvidenceResult Failure(string detail) =>
        new(null, string.IsNullOrWhiteSpace(detail) ? "code-policy-evidence-unavailable" : detail);
}

/// <summary>
/// Native GetCategoryCount values.  Each owned NetherCodeModel contributes exactly one card;
/// its ability level, master power, and server Amount do not multiply this count.
/// </summary>
internal readonly record struct NetherCodeEffectiveLevels(int Safe, int Risk, int Rush, int Impact);

internal enum NetherCodeDecisionKind
{
    Select,
    Reload,
    Keep,
    Pause,
}

internal sealed record NetherCodeDecision
{
    public NetherCodeDecisionKind Kind { get; init; }
    public long SelectedCodeId { get; init; }
    public long RemoveCodeId { get; init; }
    public NetherCombatLane LockedLane { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
    public IReadOnlyList<long> RemovableCodeIds { get; init; } = Array.Empty<long>();
    /// <summary>Every offered option retains its first failing hard gate, if any.</summary>
    public IReadOnlyList<NetherCodeCandidateAudit> CandidateAudits { get; init; } =
        Array.Empty<NetherCodeCandidateAudit>();
    /// <summary>Exact retained portfolio after a selected candidate/removal pair is simulated.</summary>
    public IReadOnlyList<long> RetainedCodeIds { get; init; } = Array.Empty<long>();
    public NetherCodeCandidateHardGate FirstFailingHardGate { get; init; }
    public NetherCodeDecisionTier DecisionTier { get; init; }
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public NetherEquipmentMutationValueKind MutationValueKind { get; init; }
    public bool StrictImprovementProven { get; init; }
    /// <summary>True when the native Code power calculator decided candidate order or replacement.</summary>
    public bool DisplayPowerUsedForDecision { get; init; }
}

/// <summary>
/// Code hard-eligibility and strategy decision seam. Equipment fills spare capacity after hard
/// gates, then requires a strict retained-portfolio improvement for every replacement. When a
/// mechanic cannot be quantified, the native Code power calculator is the comparison fallback.
/// </summary>
internal sealed class NetherCodePolicy
{
    public NetherCodeDecision Decide(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> candidates,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        if (portfolio == null)
            throw new ArgumentNullException(nameof(portfolio));
        if (candidates == null)
            throw new ArgumentNullException(nameof(candidates));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        if (evidence == null)
            throw new ArgumentNullException(nameof(evidence));
        if (!IsValid(portfolio, candidates))
        {
            return Pause(NetherPauseReason.UnknownMasterData, "incomplete-code-portfolio") with
            {
                CandidateAudits = CreateIncompleteCandidateAudits(candidates),
                FirstFailingHardGate = NetherCodeCandidateHardGate.CandidateIdentity,
                UnknownReasonCode = NetherStrategyUnknownReasonCode.CandidateIdentityInvalid,
            };
        }

        HashSet<long> duplicateCodeIds = candidates
            .GroupBy(candidate => candidate.CodeId)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
        if (duplicateCodeIds.Count > 0)
        {
            NetherCodeCandidateAudit[] duplicateAudits = candidates
                .Select(candidate => new NetherCodeCandidateAudit(
                    candidate.CodeId,
                    NetherCodeCandidateHardGate.AmbiguousCandidateIdentity,
                    duplicateCodeIds.Contains(candidate.CodeId)
                        ? "duplicate-candidate-code-id"
                        : "ambiguous-candidate-set"
                )
                {
                    UnknownReasonCode = NetherStrategyUnknownReasonCode.AmbiguousCandidateIdentity,
                })
                .ToArray();
            return Pause(NetherPauseReason.UnknownMasterData, "ambiguous-code-candidate-identity") with
            {
                CandidateAudits = duplicateAudits,
                FirstFailingHardGate = NetherCodeCandidateHardGate.AmbiguousCandidateIdentity,
                UnknownReasonCode = NetherStrategyUnknownReasonCode.AmbiguousCandidateIdentity,
            };
        }

        NetherCodeCandidate[] uniqueCandidates = candidates.ToArray();
        NetherCombatLane lane = ResolveLane(portfolio, settings.CombatLane);

        // Non-cancellable Happening/Chaos code offer (LastCodeLotteRarityType == 10 or all happening):
        // pick the least-harmful Chaos code, never failing on power == -1000 or declining.
        if (uniqueCandidates.Length > 0
            && (portfolio.IsPendingHappeningOffer || uniqueCandidates.All(candidate => candidate.IsHappening)))
        {
            return DecideLeastHarmfulHappening(portfolio, uniqueCandidates, settings, evidence, lane);
        }

        if (settings.StrategyMode == NetherStrategyMode.Equipment
            && settings.MonthlyCodeCollectionEnabled
            && evidence.MonthlyCodeCollection != null)
        {
            NetherCodeDecision? monthlyDecision = NetherMonthlyCodeCollectionPolicy.TryDecide(
                portfolio,
                uniqueCandidates,
                settings,
                evidence,
                lane
            );
            if (monthlyDecision != null)
                return monthlyDecision;
        }

        if (settings.StrategyMode == NetherStrategyMode.Research)
        {
            NetherCodeCandidateAudit[] researchAudits = CreateResearchCandidateAudits(
                uniqueCandidates,
                settings,
                evidence
            );
            HashSet<long> researchEligibleCodeIds = researchAudits
                .Where(audit => audit.IsEligible)
                .Select(audit => audit.CodeId)
                .ToHashSet();
            NetherCodeCandidate[] researchEligible = uniqueCandidates
                .Where(candidate => researchEligibleCodeIds.Contains(candidate.CodeId))
                .ToArray();
            NetherCodeDecision researchDecision = AttachCandidateAudits(
                DecideResearch(
                    portfolio,
                    researchEligible,
                    settings,
                    evidence,
                    lane
                ),
                researchAudits
            );
            if (researchDecision.Kind != NetherCodeDecisionKind.Select)
                return researchDecision;

            NetherCodeCandidate? researchSelection = uniqueCandidates.FirstOrDefault(
                candidate => candidate.CodeId == researchDecision.SelectedCodeId
            );
            if (researchSelection == null)
            {
                return AttachCandidateAudits(
                    Pause(NetherPauseReason.UnknownMasterData, "selected-research-code-evidence-lost") with
                    {
                        FirstFailingHardGate = NetherCodeCandidateHardGate.CandidateIdentity,
                        UnknownReasonCode = NetherStrategyUnknownReasonCode.CandidateIdentityInvalid,
                    },
                    researchAudits
                );
            }

            IReadOnlyList<NetherCodeState> researchAfter = ApplyDecision(
                portfolio.CurrentCodes,
                researchSelection,
                researchDecision.RemoveCodeId
            );
            return FinalizeSelectedDecision(
                researchDecision,
                researchAfter,
                settings,
                evidence
            );
        }

        NetherCodeFamily effectiveResearchFamily = ResolveEffectiveResearchFamily(
            portfolio,
            uniqueCandidates,
            settings,
            evidence
        );
        NetherCodeCandidate[] eligible = uniqueCandidates
            .Where(candidate => IsHardEligible(
                candidate,
                portfolio,
                settings,
                evidence,
                effectiveResearchFamily
            ))
            .ToArray();
        NetherCodeCandidateAudit[] candidateAudits = CreateCandidateAudits(
            uniqueCandidates,
            portfolio,
            settings,
            evidence,
            effectiveResearchFamily
        );
        NetherCodeDecision decision = DecideEquipment(portfolio, eligible, settings, evidence, lane);
        decision = AttachCandidateAudits(decision, candidateAudits);
        if (decision.Kind != NetherCodeDecisionKind.Select)
            return decision;

        NetherCodeCandidate? selected = eligible.FirstOrDefault(
            candidate => candidate.CodeId == decision.SelectedCodeId
        );
        if (selected == null)
        {
            return AttachCandidateAudits(
                Pause(NetherPauseReason.UnknownMasterData, "selected-code-evidence-lost") with
                {
                    FirstFailingHardGate = NetherCodeCandidateHardGate.CandidateIdentity,
                    UnknownReasonCode = NetherStrategyUnknownReasonCode.CandidateIdentityInvalid,
                },
                candidateAudits
            );
        }
        IReadOnlyList<NetherCodeState> after = ApplyDecision(
            portfolio.CurrentCodes,
            selected,
            decision.RemoveCodeId
        );
        bool mutationLegal = IsEquipmentMutationLegal(
            portfolio.CurrentCodes,
            after,
            selected.Family,
            decision.RemoveCodeId,
            settings,
            evidence,
            ResolveRunKind(portfolio, evidence)
        );
        return mutationLegal
            ? FinalizeSelectedDecision(decision, after, settings, evidence)
            : AttachCandidateAudits(
                ReloadOrKeep(
                    portfolio,
                    settings,
                    lane,
                    "candidate-violates-family-or-crest-integrity",
                    decision.RemovableCodeIds
                ),
                candidateAudits
            );
    }

    private static NetherCodeDecision AttachCandidateAudits(
        NetherCodeDecision decision,
        IReadOnlyList<NetherCodeCandidateAudit> candidateAudits
    )
    {
        NetherCodeCandidateAudit[] audits = candidateAudits?.ToArray()
            ?? Array.Empty<NetherCodeCandidateAudit>();
        NetherCodeDecisionTier tier = ResolveDecisionTier(decision.Detail);
        if (decision.Kind == NetherCodeDecisionKind.Select && decision.SelectedCodeId > 0)
        {
            audits = audits
                .Select(audit => audit.CodeId == decision.SelectedCodeId
                    ? audit with { SelectionTier = tier }
                    : audit)
                .ToArray();
        }

        bool hasFailure = false;
        NetherCodeCandidateAudit firstFailure = default;
        foreach (NetherCodeCandidateAudit audit in audits)
        {
            if (!audit.IsEligible)
            {
                hasFailure = true;
                firstFailure = audit;
                break;
            }
        }
        return decision with
        {
            CandidateAudits = audits,
            FirstFailingHardGate = decision.Kind == NetherCodeDecisionKind.Select
                ? decision.FirstFailingHardGate
                : hasFailure
                ? firstFailure.FirstFailingHardGate
                : decision.FirstFailingHardGate,
            UnknownReasonCode = decision.Kind == NetherCodeDecisionKind.Select
                ? decision.UnknownReasonCode
                : hasFailure && firstFailure.UnknownReasonCode != NetherStrategyUnknownReasonCode.None
                ? firstFailure.UnknownReasonCode
                : decision.UnknownReasonCode,
            DecisionTier = decision.DecisionTier == NetherCodeDecisionTier.None
                ? tier
                : decision.DecisionTier,
        };
    }

    private static NetherCodeDecision FinalizeSelectedDecision(
        NetherCodeDecision decision,
        IReadOnlyList<NetherCodeState> retained,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        NetherEquipmentMutationValueKind valueKind = NetherEquipmentMutationValueKind.Missing;
        bool strictImprovement = false;
        bool displayPowerUsed = decision.Detail.Contains(
            "native-display-power",
            StringComparison.Ordinal
        );
        if (settings.StrategyMode == NetherStrategyMode.Equipment
            && decision.SelectedCodeId > 0)
        {
            NetherCodeMutationKey key = new(decision.SelectedCodeId, decision.RemoveCodeId);
            if (evidence.EquipmentMutationValuesByKey != null
                && evidence.EquipmentMutationValuesByKey.TryGetValue(
                    key,
                    out NetherCodeEquipmentMutationEvidence? mutation
                )
                && mutation != null)
            {
                NetherEquipmentMutationValue value = new NetherEquipmentCodeValuePolicy().Evaluate(mutation);
                valueKind = value.Kind;
                strictImprovement = decision.RemoveCodeId > 0 && value.CanSelect;
            }
            strictImprovement |= decision.RemoveCodeId > 0 && displayPowerUsed;
        }
        return decision with
        {
            RetainedCodeIds = retained
                .Where(code => code != null && code.PossessionAmount > 0)
                .Select(code => code.CodeId)
                .Distinct()
                .OrderBy(codeId => codeId)
                .ToArray(),
            DecisionTier = ResolveDecisionTier(decision.Detail),
            MutationValueKind = valueKind,
            StrictImprovementProven = strictImprovement,
            DisplayPowerUsedForDecision = displayPowerUsed,
        };
    }

    private static NetherCodeDecisionTier ResolveDecisionTier(string detail)
    {
        if (detail.Contains("monthly-collection;", StringComparison.Ordinal))
            return NetherCodeDecisionTier.MonthlyCodeCollection;
        if (detail.Contains("native-retained-portfolio", StringComparison.Ordinal))
            return NetherCodeDecisionTier.RetainedPortfolioStrictImprovement;
        if (detail.Contains("same-family-strict-combat-swap", StringComparison.Ordinal))
            return NetherCodeDecisionTier.ResearchStrictCombatSwap;
        if (detail.Contains("ordered-capacity-replacement", StringComparison.Ordinal))
            return NetherCodeDecisionTier.ResearchCapacityReplacement;
        if (detail.Contains("research-target", StringComparison.Ordinal))
            return NetherCodeDecisionTier.ResearchTargetProgression;
        return NetherCodeDecisionTier.None;
    }

    private static NetherCodeCandidateAudit[] CreateCandidateAudits(
        IReadOnlyList<NetherCodeCandidate> candidates,
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCodeFamily effectiveResearchFamily
    ) => candidates
        .Select(candidate => CreateCandidateAudit(
            candidate,
            portfolio,
            settings,
            evidence,
            effectiveResearchFamily
        ))
        .ToArray();

    private static NetherCodeCandidateAudit[] CreateResearchCandidateAudits(
        IReadOnlyList<NetherCodeCandidate> candidates,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    ) => candidates
        .Select(candidate => CreateResearchCandidateAudit(candidate, settings, evidence))
        .ToArray();

    private static NetherCodeCandidateAudit CreateResearchCandidateAudit(
        NetherCodeCandidate candidate,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        bool isPrimary = candidate.Family == settings.ResearchPrimaryFamily;
        bool isSecondary = settings.ResearchSecondaryFamily != NetherCodeFamily.Unknown
            && candidate.Family == settings.ResearchSecondaryFamily;
        if (!isPrimary && !isSecondary)
        {
            return new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.ResearchTarget,
                "research-nonconfigured-family"
            );
        }

        string familyDetail = isPrimary
            ? "research-primary-family-candidate"
            : "research-secondary-family-candidate";
        if (evidence.MechanicsByCodeId == null
            || !evidence.MechanicsByCodeId.TryGetValue(
                candidate.CodeId,
                out NetherCodeHardEligibilityEvidence? mechanic
            )
            || mechanic == null)
        {
            // Research is deliberately family-driven. Missing general combat-value evidence does
            // not block a configured family; only a positively identified uniform-crest grant
            // activates the mixed-party safety gate below.
            return new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.None,
                familyDetail
            );
        }

        bool hasUniformCrestGrant = mechanic.UniformCrestTargetRow != NetherCodeTargetRow.None
            || mechanic.UniformCrestFamily is NetherCodeFamily.Rush or NetherCodeFamily.Impact;
        if (!hasUniformCrestGrant)
        {
            return new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.None,
                familyDetail
            );
        }

        if (mechanic.UniformCrestFamily is not (NetherCodeFamily.Rush or NetherCodeFamily.Impact)
            || !NetherCodeTargetRowRules.IsKnown(mechanic.UniformCrestTargetRow)
            || evidence.ActiveParty == null)
        {
            return new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.CrestCompatibility,
                "research-uniform-crest-evidence-unavailable"
            )
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.CrestEvidenceUnavailable,
            };
        }

        NetherCrestIdentity requiredCrest = CrestForFamily(mechanic.UniformCrestFamily);
        NetherStrategyPartyMember[] recipients = evidence.ActiveParty
            .Where(member => member != null && member.IsAlive)
            .Where(member => NetherCodeTargetRowRules.Matches(
                mechanic.UniformCrestTargetRow,
                PartyPositionOf(member)
            ))
            .ToArray();
        if (requiredCrest == NetherCrestIdentity.Unknown || recipients.Length == 0)
        {
            return new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.CrestCompatibility,
                "research-uniform-crest-recipient-evidence-unavailable"
            )
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.CrestEvidenceUnavailable,
            };
        }

        return recipients.All(member => CrestOf(member) == requiredCrest)
            ? new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.None,
                familyDetail + ";uniform-crest-scope-compatible"
            )
            : new NetherCodeCandidateAudit(
                candidate.CodeId,
                NetherCodeCandidateHardGate.CrestCompatibility,
                "research-uniform-crest-scope-incompatible"
            );
    }

    private static NetherCodeCandidateAudit[] CreateIncompleteCandidateAudits(
        IReadOnlyList<NetherCodeCandidate> candidates
    ) => candidates
        .Select(candidate => new NetherCodeCandidateAudit(
            candidate?.CodeId ?? 0,
            NetherCodeCandidateHardGate.CandidateIdentity,
            "incomplete-code-portfolio"
        )
        {
            UnknownReasonCode = NetherStrategyUnknownReasonCode.CandidateIdentityInvalid,
        })
        .ToArray();

    private static NetherCodeCandidateAudit CreateCandidateAudit(
        NetherCodeCandidate candidate,
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCodeFamily effectiveResearchFamily
    )
    {
        if (!IsValid(candidate))
            return new(candidate.CodeId, NetherCodeCandidateHardGate.CandidateIdentity, "invalid-code-candidate")
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.CandidateIdentityInvalid,
            };

        if (!evidence.MechanicsByCodeId.TryGetValue(candidate.CodeId, out NetherCodeHardEligibilityEvidence? mechanic)
            || mechanic == null
            || !mechanic.IsKnown)
        {
            return new(
                candidate.CodeId,
                NetherCodeCandidateHardGate.NativeMechanics,
                mechanic?.UnknownReason ?? "native-mechanics-unavailable"
            )
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.NativeMechanicsUnavailable,
            };
        }

        if (!HasEquipmentSelectionEvidence(portfolio, candidate, evidence))
        {
            NetherMechanismValue mechanismValue = default;
            evidence.MechanismValuesByCodeId?.TryGetValue(
                candidate.CodeId,
                out mechanismValue
            );
            return new(
                candidate.CodeId,
                NetherCodeCandidateHardGate.MechanismValue,
                string.IsNullOrWhiteSpace(mechanismValue.Detail)
                    ? "candidate-mechanism-and-native-display-power-unavailable"
                    : mechanismValue.Detail + ";native-display-power-unavailable"
            )
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.MechanismValueUnavailable,
            };
        }

        if (mechanic.RiskRule == NetherCodeRiskRule.AdverseErosionAdjustment)
        {
            return new(candidate.CodeId, NetherCodeCandidateHardGate.RiskRule, mechanic.RiskRule.ToString());
        }
        if (mechanic.RiskRule == NetherCodeRiskRule.MinimumErosionSeventy
            && !AllowsNether2HighErosionRisk(portfolio, settings, evidence))
        {
            return new(candidate.CodeId, NetherCodeCandidateHardGate.RiskRule, mechanic.RiskRule.ToString());
        }
        if (mechanic.RiskRule == NetherCodeRiskRule.ConditionalFiftyToSeventy
            && !IsConditionalRiskAllowed(portfolio, settings, evidence))
        {
            return new(
                candidate.CodeId,
                NetherCodeCandidateHardGate.ErosionHorizon,
                "conditional-risk-horizon-unavailable"
            )
            {
                UnknownReasonCode = !evidence.ErosionHorizonKnown
                    ? NetherStrategyUnknownReasonCode.ErosionHorizonUnavailable
                    : NetherStrategyUnknownReasonCode.None,
            };
        }

        if (mechanic.ResearchRateOverwrite > 0)
        {
            if (settings.StrategyMode != NetherStrategyMode.Research
                || effectiveResearchFamily == NetherCodeFamily.Unknown
                || candidate.Family != effectiveResearchFamily
                || evidence.Research == null)
            {
                return new(
                    candidate.CodeId,
                    NetherCodeCandidateHardGate.ResearchTarget,
                    "research-rate-overwrite-not-authorized"
                )
                {
                    UnknownReasonCode = evidence.ActiveResearchFamily == NetherCodeFamily.Unknown
                        ? NetherStrategyUnknownReasonCode.ResearchTargetUnavailable
                        : NetherStrategyUnknownReasonCode.None,
                };
            }
            NetherStrategyResearchFamilyState[] matching = evidence.Research
                .Where(row => row.Family == candidate.Family)
                .ToArray();
            if (matching.Length != 1)
            {
                return new(
                    candidate.CodeId,
                    NetherCodeCandidateHardGate.ResearchTarget,
                    "research-family-row-unavailable"
                )
                {
                    UnknownReasonCode = NetherStrategyUnknownReasonCode.ResearchCompletionUnknown,
                };
            }
            if (mechanic.ResearchRateOverwrite <= matching[0].TechnologyResearchRate)
                return new(candidate.CodeId, NetherCodeCandidateHardGate.ResearchTarget, "research-rate-not-strict");
        }

        NetherCodeFamily opposing = Opposing(candidate.Family);
        bool hasCandidateFamily = portfolio.CurrentCodes.Any(code => code.Family == candidate.Family);
        bool hasOpposing = portfolio.CurrentCodes.Any(code => code.Family == opposing);
        if (settings.StrategyMode == NetherStrategyMode.Research
            && hasOpposing && hasCandidateFamily
            && ResolveRetainedFamily(
                portfolio,
                settings,
                evidence,
                candidate.Family,
                opposing,
                effectiveResearchFamily
            ) != candidate.Family)
        {
            return new(
                candidate.CodeId,
                NetherCodeCandidateHardGate.ResearchFamilyRetention,
                "active-research-family-retention-reject"
            );
        }

        if (mechanic.UniformCrestTargetRow == NetherCodeTargetRow.None)
            return new(candidate.CodeId, NetherCodeCandidateHardGate.None, "eligible");
        if (mechanic.UniformCrestFamily is not (NetherCodeFamily.Rush or NetherCodeFamily.Impact)
            || evidence.ActiveParty == null)
        {
            return new(
                candidate.CodeId,
                NetherCodeCandidateHardGate.CrestCompatibility,
                "crest-evidence-unavailable"
            )
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.CrestEvidenceUnavailable,
            };
        }

        NetherCrestIdentity requiredCrest = CrestForFamily(mechanic.UniformCrestFamily);
        NetherStrategyPartyMember[] recipients = evidence.ActiveParty
            .Where(member => member != null && member.IsAlive)
            .Where(member => NetherCodeTargetRowRules.Matches(
                mechanic.UniformCrestTargetRow,
                PartyPositionOf(member)
            ))
            .ToArray();
        if (requiredCrest == NetherCrestIdentity.Unknown || recipients.Length == 0)
        {
            return new(
                candidate.CodeId,
                NetherCodeCandidateHardGate.CrestCompatibility,
                "crest-recipient-evidence-unavailable"
            )
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.CrestEvidenceUnavailable,
            };
        }
        return recipients.All(member => CrestOf(member) == requiredCrest)
            ? new(candidate.CodeId, NetherCodeCandidateHardGate.None, "eligible")
            : new(candidate.CodeId, NetherCodeCandidateHardGate.CrestCompatibility, "crest-compatibility-rejected");
    }

    private static NetherCodeDecision DecideEquipment(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> hardEligible,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCombatLane lane
    )
    {
        var ownedById = portfolio.CurrentCodes.ToDictionary(code => code.CodeId);
        NetherCodeCandidate[] candidates = hardEligible
            .Where(candidate => !ownedById.TryGetValue(candidate.CodeId, out NetherCodeState? owned)
                || IsInPlaceUpgrade(owned, candidate))
            .ToArray();
        if (candidates.Length == 0)
            return ReloadOrKeep(portfolio, settings, lane, "no-hard-eligible-new-code-candidate");

        bool atCapacity = portfolio.CurrentCodes.Count >= portfolio.Capacity;
        IReadOnlyList<long> removable = GetReplaceableCodeIds(portfolio.CurrentCodes);
        var valuePolicy = new NetherEquipmentCodeValuePolicy();
        NetherRunKind runKind = ResolveRunKind(portfolio, evidence);
        EquipmentValueChoice? best = null;
        NetherCodeCandidate[] legalUpgradesAtCapacity = Array.Empty<NetherCodeCandidate>();
        if (!atCapacity)
        {
            NetherCodeCandidate[] legalAdditions = candidates
                .Where(candidate => IsEquipmentMutationLegal(
                    portfolio.CurrentCodes,
                    ApplyDecision(portfolio.CurrentCodes, candidate, 0),
                    candidate.Family,
                    0,
                    settings,
                    evidence,
                    runKind
                ))
                .ToArray();
            foreach (NetherCodeCandidate candidate in legalAdditions)
            {
                if (!evidence.MechanismValuesByCodeId.TryGetValue(
                        candidate.CodeId,
                        out NetherMechanismValue candidateMechanism
                    )
                    || candidateMechanism.Kind is NetherCombatValueEvidenceKind.Missing
                        or NetherCombatValueEvidenceKind.ReachableUnquantified
                    || evidence.EquipmentMutationValuesByKey == null
                    || !evidence.EquipmentMutationValuesByKey.TryGetValue(
                        new NetherCodeMutationKey(candidate.CodeId, 0),
                        out NetherCodeEquipmentMutationEvidence? mutation
                    )
                    || mutation == null)
                {
                    continue;
                }

                NetherEquipmentMutationValue value = valuePolicy.Evaluate(mutation);
                if (!value.CanSelect)
                    continue;
                var choice = new EquipmentValueChoice(candidate, 0, value, 0);
                if (best == null || CompareEquipmentChoice(choice, best.Value, valuePolicy) > 0)
                    best = choice;
            }

            if (best is EquipmentValueChoice ranked)
            {
                return Select(ranked.Candidate, 0, lane, removable) with
                {
                    Detail = "spare-equipment-capacity;mechanism-specific-ranking",
                };
            }

            if (legalAdditions.Length == 0)
            {
                return ReloadOrKeep(
                    portfolio,
                    settings,
                    lane,
                    "no-compatible-spare-capacity-candidate",
                    removable
                );
            }

            NetherCodeCandidate[] combatAdditions = legalAdditions
                .Where(candidate => !IsNonCombatEquipmentCode(candidate))
                .ToArray();
            if (combatAdditions.Length == 0)
            {
                if (portfolio.DecisionEpoch == 0 && portfolio.ReloadCount > settings.CodeReloadReserve)
                {
                    return new NetherCodeDecision
                    {
                        Kind = NetherCodeDecisionKind.Reload,
                        LockedLane = lane,
                        RemovableCodeIds = removable,
                        Detail = "spare-equipment-capacity;non-combat-only-reroll",
                    };
                }

                NetherCodeCandidate? nonCombatDisplay = legalAdditions.Length > 1
                    ? legalAdditions
                        .Select(candidate => (
                            Candidate: candidate,
                            Known: TryGetNativeDisplayPower(candidate, out long power),
                            Power: power
                        ))
                        .Where(row => row.Known)
                        .OrderByDescending(row => IsLanePreferred(row.Candidate.Family, lane) ? 1 : 0)
                        .ThenByDescending(row => row.Power)
                        .ThenBy(row => row.Candidate.CodeId)
                        .Select(row => row.Candidate)
                        .FirstOrDefault()
                    : null;
                NetherCodeCandidate nonCombatSelection = nonCombatDisplay
                    ?? legalAdditions
                        .OrderByDescending(candidate => IsLanePreferred(candidate.Family, lane) ? 1 : 0)
                        .ThenBy(candidate => candidate.CodeId)
                        .First();
                return Select(nonCombatSelection, 0, lane, removable) with
                {
                    Detail = nonCombatDisplay == null
                        ? "spare-equipment-capacity;hard-safe-code-id-fallback"
                        : "spare-equipment-capacity;native-display-power-ranking",
                };
            }

            NetherCodeCandidate? displayRanked = combatAdditions.Length > 1
                ? combatAdditions
                    .Select(candidate => (
                        Candidate: candidate,
                        Known: TryGetMarginalDisplayPower(candidate, ownedById, out long delta),
                        Power: delta
                    ))
                    .Where(row => row.Known)
                    .OrderByDescending(row => row.Power)
                    .ThenBy(row => row.Candidate.CodeId)
                    .Select(row => row.Candidate)
                    .FirstOrDefault()
                : null;
            NetherCodeCandidate spareSelection = displayRanked
                ?? combatAdditions.OrderBy(candidate => candidate.CodeId).First();
            return Select(spareSelection, 0, lane, removable) with
            {
                Detail = displayRanked == null
                    ? "spare-equipment-capacity;hard-safe-code-id-fallback"
                    : "spare-equipment-capacity;native-display-power-ranking",
            };
        }

        // At capacity: score legal in-place upgrades (RemoveCodeId = 0) in the same best loop as
        // replacements (RemoveCodeId > 0) so a zero-value upgrade cannot beat a better replacement.
        legalUpgradesAtCapacity = candidates
            .Where(candidate => ownedById.TryGetValue(candidate.CodeId, out NetherCodeState? owned)
                && IsInPlaceUpgrade(owned, candidate)
                && IsEquipmentMutationLegal(
                    portfolio.CurrentCodes,
                    ApplyDecision(portfolio.CurrentCodes, candidate, 0),
                    candidate.Family,
                    0,
                    settings,
                    evidence,
                    runKind
                ))
            .ToArray();
        foreach (NetherCodeCandidate candidate in legalUpgradesAtCapacity)
        {
            if (!evidence.MechanismValuesByCodeId.TryGetValue(
                    candidate.CodeId,
                    out NetherMechanismValue candidateMechanism
                )
                || candidateMechanism.Kind is NetherCombatValueEvidenceKind.Missing
                    or NetherCombatValueEvidenceKind.ReachableUnquantified
                || evidence.EquipmentMutationValuesByKey == null
                || !evidence.EquipmentMutationValuesByKey.TryGetValue(
                    new NetherCodeMutationKey(candidate.CodeId, 0),
                    out NetherCodeEquipmentMutationEvidence? mutation
                )
                || mutation == null)
            {
                continue;
            }

            NetherEquipmentMutationValue value = valuePolicy.Evaluate(mutation);
            if (!value.CanSelect)
                continue;
            var choice = new EquipmentValueChoice(candidate, 0, value, 0);
            if (best == null || CompareEquipmentChoice(choice, best.Value, valuePolicy) > 0)
                best = choice;
        }

        foreach (NetherCodeCandidate candidate in candidates)
        {
            if (ownedById.ContainsKey(candidate.CodeId))
                continue;
            if (!evidence.MechanismValuesByCodeId.TryGetValue(
                    candidate.CodeId,
                    out NetherMechanismValue candidateMechanism
                )
                || candidateMechanism.Kind
                    == NetherCombatValueEvidenceKind.ReachableUnquantified)
            {
                continue;
            }

            IEnumerable<long> removals = removable.Where(codeId => codeId != candidate.CodeId);
            foreach (long removal in removals)
            {
                IReadOnlyList<NetherCodeState> after = ApplyDecision(
                    portfolio.CurrentCodes,
                    candidate,
                    removal
                );
                if (!IsEquipmentMutationLegal(
                        portfolio.CurrentCodes,
                        after,
                        candidate.Family,
                        removal,
                        settings,
                        evidence,
                        runKind
                    ))
                    continue;

                var key = new NetherCodeMutationKey(candidate.CodeId, removal);
                if (evidence.EquipmentMutationValuesByKey == null
                    || !evidence.EquipmentMutationValuesByKey.TryGetValue(
                        key,
                        out NetherCodeEquipmentMutationEvidence? mutation
                    )
                    || mutation == null
                    || mutation.CandidateCodeId != candidate.CodeId
                    || mutation.RemoveCodeId != removal)
                {
                    continue;
                }

                NetherEquipmentMutationValue value = valuePolicy.Evaluate(mutation);
                if (!value.CanSelect)
                    continue;
                var choice = new EquipmentValueChoice(
                    candidate,
                    removal,
                    value,
                    GetEquipmentRemovalPriority(portfolio, candidate, removal, evidence)
                );
                if (best == null || CompareEquipmentChoice(choice, best.Value, valuePolicy) > 0)
                    best = choice;
            }
        }

        if (best is EquipmentValueChoice selected)
        {
            return Select(selected.Candidate, selected.RemoveCodeId, lane, removable) with
            {
                Detail = "native-retained-portfolio;mechanism-specific-value",
            };
        }

        (NetherCodeCandidate Candidate, long Removal, bool IsCombat, long Gain, int RemovalPriority)? displayBest = null;
        HashSet<long> removableSet = removable.ToHashSet();
        foreach (NetherCodeCandidate upgrade in legalUpgradesAtCapacity)
        {
            if (!ownedById.TryGetValue(upgrade.CodeId, out NetherCodeState? ownedUpgrade))
                continue;
            if (!TryGetNativeDisplayPower(upgrade, out long upgradePower)
                || !TryGetNativeDisplayPower(ownedUpgrade, out long ownedPower))
            {
                continue;
            }
            long gain = upgradePower - ownedPower;
            if (gain <= 0)
                continue;
            bool upgradeIsCombat = !IsNonCombatEquipmentCode(upgrade);
            if (displayBest == null
                || (upgradeIsCombat && !displayBest.Value.IsCombat)
                || upgradeIsCombat == displayBest.Value.IsCombat
                    && gain > displayBest.Value.Gain
                || upgradeIsCombat == displayBest.Value.IsCombat
                    && gain == displayBest.Value.Gain
                    && upgrade.CodeId < displayBest.Value.Candidate.CodeId)
            {
                displayBest = (upgrade, 0, upgradeIsCombat, gain, 0);
            }
        }
        foreach (NetherCodeCandidate candidate in candidates)
        {
            if (ownedById.ContainsKey(candidate.CodeId))
                continue;
            if (!TryGetNativeDisplayPower(candidate, out long candidatePower))
                continue;
            bool candidateIsNonCombat = IsNonCombatEquipmentCode(candidate);
            foreach (NetherCodeState removal in portfolio.CurrentCodes)
            {
                if (!removableSet.Contains(removal.CodeId))
                    continue;
                if (candidateIsNonCombat && !IsNonCombatEquipmentCode(removal))
                    continue;
                var mutationKey = new NetherCodeMutationKey(candidate.CodeId, removal.CodeId);
                if (evidence.EquipmentMutationValuesByKey?.TryGetValue(
                        mutationKey,
                        out NetherCodeEquipmentMutationEvidence? measuredMutation
                    ) == true
                    && measuredMutation != null
                    && measuredMutation.CandidateCodeId == candidate.CodeId
                    && measuredMutation.RemoveCodeId == removal.CodeId
                    && valuePolicy.Evaluate(measuredMutation).Kind is not (
                        NetherEquipmentMutationValueKind.Missing
                        or NetherEquipmentMutationValueKind.ReachableUnquantified
                    ))
                {
                    continue;
                }
                if (!TryGetNativeDisplayPower(removal, out long removalPower)
                    || candidatePower <= removalPower)
                    continue;
                IReadOnlyList<NetherCodeState> after = ApplyDecision(
                    portfolio.CurrentCodes,
                    candidate,
                    removal.CodeId
                );
                if (!IsEquipmentMutationLegal(
                        portfolio.CurrentCodes,
                        after,
                        candidate.Family,
                        removal.CodeId,
                        settings,
                        evidence,
                        runKind
                    ))
                    continue;

                long gain = candidatePower - removalPower;
                int priority = GetEquipmentRemovalPriority(
                    portfolio,
                    candidate,
                    removal.CodeId,
                    evidence
                );
                bool candidateIsCombat = !candidateIsNonCombat;
                if (displayBest == null
                    || (candidateIsCombat && !displayBest.Value.IsCombat)
                    || candidateIsCombat == displayBest.Value.IsCombat
                        && gain > displayBest.Value.Gain
                    || candidateIsCombat == displayBest.Value.IsCombat
                        && gain == displayBest.Value.Gain
                        && priority > displayBest.Value.RemovalPriority
                    || candidateIsCombat == displayBest.Value.IsCombat
                        && gain == displayBest.Value.Gain
                        && priority == displayBest.Value.RemovalPriority
                        && candidate.CodeId < displayBest.Value.Candidate.CodeId
                    || candidateIsCombat == displayBest.Value.IsCombat
                        && gain == displayBest.Value.Gain
                        && priority == displayBest.Value.RemovalPriority
                        && candidate.CodeId == displayBest.Value.Candidate.CodeId
                        && removal.CodeId < displayBest.Value.Removal)
                {
                    displayBest = (candidate, removal.CodeId, candidateIsCombat, gain, priority);
                }
            }
        }
        if (displayBest is { } nativeDisplay)
        {
            return Select(nativeDisplay.Candidate, nativeDisplay.Removal, lane, removable) with
            {
                Detail = "native-retained-portfolio;native-display-power",
            };
        }
        if (legalUpgradesAtCapacity.Length > 0)
        {
            NetherCodeCandidate upgradeSelection = legalUpgradesAtCapacity
                .OrderBy(candidate => candidate.CodeId)
                .First();
            return Select(upgradeSelection, 0, lane, removable) with
            {
                Detail = "in-place-upgrade-at-capacity;hard-safe-code-id-fallback",
            };
        }
        return ReloadOrKeep(
            portfolio,
            settings,
            lane,
            "no-strict-equipment-value-improvement",
            removable
        );
    }

    private static NetherCodeDecision DecideResearch(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> offered,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCombatLane lane
    )
    {
        if (!IsResearchFamily(settings.ResearchPrimaryFamily))
        {
            return Pause(
                NetherPauseReason.InvalidConfiguration,
                "research-primary-family-invalid"
            );
        }
        if (settings.ResearchSecondaryFamily != NetherCodeFamily.Unknown
            && !IsResearchFamily(settings.ResearchSecondaryFamily))
        {
            return Pause(
                NetherPauseReason.InvalidConfiguration,
                "research-secondary-family-invalid"
            );
        }

        Dictionary<long, NetherCodeState> ownedById = portfolio.CurrentCodes
            .ToDictionary(code => code.CodeId);
        bool atCapacity = portfolio.CurrentCodes.Count >= portfolio.Capacity;
        NetherCodeCandidate[] selectable = offered
            .Where(candidate =>
            {
                if (ownedById.TryGetValue(candidate.CodeId, out NetherCodeState? owned))
                    return IsInPlaceUpgrade(owned, candidate);
                return !atCapacity;
            })
            .ToArray();
        if (atCapacity && selectable.Length == 0)
        {
            return new NetherCodeDecision
            {
                Kind = NetherCodeDecisionKind.Keep,
                LockedLane = lane,
                Detail = "research-code-capacity-saturated:no-replacement:keep",
            };
        }

        NetherRunKind runKind = portfolio.RunKind != NetherRunKind.Nether1
            ? portfolio.RunKind
            : evidence.RunKind;
        NetherResearchObjectiveResolution objective = NetherResearchObjectivePolicy.Resolve(
            settings.ResearchPrimaryFamily,
            settings.ResearchSecondaryFamily,
            evidence.Research,
            runKind
        );
        NetherCodeFamily preferredFamily = objective.IsValid && objective.HasIncompleteTargets
            ? objective.ActiveFamily
            : settings.ResearchPrimaryFamily;
        NetherCodeFamily fallbackFamily = preferredFamily == settings.ResearchPrimaryFamily
            ? settings.ResearchSecondaryFamily
            : settings.ResearchPrimaryFamily;
        NetherCodeCandidate? selected = selectable
            .Where(candidate => candidate.Family == preferredFamily)
            .OrderBy(candidate => candidate.CodeId)
            .FirstOrDefault();
        if (selected == null
            && fallbackFamily != NetherCodeFamily.Unknown
            && fallbackFamily != preferredFamily)
        {
            selected = selectable
                .Where(candidate => candidate.Family == fallbackFamily)
                .OrderBy(candidate => candidate.CodeId)
                .FirstOrDefault();
        }

        if (selected == null)
        {
            if (portfolio.DecisionEpoch == 0 && portfolio.ReloadCount > 0)
            {
                return new NetherCodeDecision
                {
                    Kind = NetherCodeDecisionKind.Reload,
                    LockedLane = lane,
                    Detail = "research-no-configured-family:first-reroll",
                };
            }

            return new NetherCodeDecision
            {
                Kind = NetherCodeDecisionKind.Keep,
                LockedLane = lane,
                Detail = portfolio.DecisionEpoch > 0
                    ? "research-no-configured-family:after-first-reroll:keep"
                    : "research-no-configured-family:reroll-unavailable:keep",
            };
        }

        bool selectedPrimary = selected.Family == settings.ResearchPrimaryFamily;
        string selectionDetail = selectedPrimary
            ? "research-target;primary-family"
            : "research-target;secondary-family";
        return Select(selected, 0, lane, Array.Empty<long>()) with
        {
            Detail = selectionDetail,
        };
    }

    private static bool IsResearchFamily(NetherCodeFamily family) => family is
        NetherCodeFamily.Rush
        or NetherCodeFamily.Impact
        or NetherCodeFamily.Safe
        or NetherCodeFamily.Risk;

    private static int CompareEquipmentChoice(
        EquipmentValueChoice left,
        EquipmentValueChoice right,
        NetherEquipmentCodeValuePolicy valuePolicy
    )
    {
        int value = valuePolicy.Compare(left.Value, right.Value);
        if (value != 0)
            return value;
        int removal = left.RemovalPriority.CompareTo(right.RemovalPriority);
        if (removal != 0)
            return removal;
        int candidate = right.Candidate.CodeId.CompareTo(left.Candidate.CodeId);
        if (candidate != 0)
            return candidate;
        return right.RemoveCodeId.CompareTo(left.RemoveCodeId);
    }

    private static bool AreConfiguredResearchTargetsComplete(
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherRunKind runKind
    )
    {
        if (settings.StrategyMode != NetherStrategyMode.Research)
            return false;
        NetherResearchObjectiveResolution objective = NetherResearchObjectivePolicy.Resolve(
            settings.ResearchPrimaryFamily,
            settings.ResearchSecondaryFamily,
            evidence.Research,
            runKind
        );
        return objective.IsValid && !objective.HasIncompleteTargets;
    }

    private static NetherCodeFamily ResolveEffectiveResearchFamily(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> candidates,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        NetherRunKind runKind = portfolio.RunKind != NetherRunKind.Nether1
            ? portfolio.RunKind
            : evidence.RunKind;
        if (settings.StrategyMode != NetherStrategyMode.Research
            || AreConfiguredResearchTargetsComplete(settings, evidence, runKind))
        {
            return NetherCodeFamily.Unknown;
        }
        NetherCodeFamily activeFamily = evidence.ActiveResearchFamily;
        if (activeFamily == NetherCodeFamily.Unknown)
            return NetherCodeFamily.Unknown;

        var ownedById = new Dictionary<long, NetherCodeState>();
        foreach (NetherCodeState code in portfolio.CurrentCodes)
            ownedById[code.CodeId] = code;
        bool hasEligibleActiveCandidate = candidates
            .Where(candidate => candidate.Family == activeFamily)
            .Where(candidate => !ownedById.TryGetValue(candidate.CodeId, out NetherCodeState? owned)
                || (runKind == NetherRunKind.Nether2 && IsInPlaceUpgrade(owned, candidate)))
            .Any(candidate => IsHardEligible(
                candidate,
                portfolio,
                settings,
                evidence,
                activeFamily
            ));
        if (hasEligibleActiveCandidate || portfolio.ReloadCount > 0)
            return activeFamily;

        return settings.ResearchSecondaryFamily is NetherCodeFamily.Unknown
            || settings.ResearchSecondaryFamily == activeFamily
            ? activeFamily
            : settings.ResearchSecondaryFamily;
    }

    private static int GetEquipmentRemovalPriority(
        NetherCodePortfolio portfolio,
        NetherCodeCandidate candidate,
        long removalCodeId,
        NetherCodePolicyEvidence evidence
    )
    {
        if (removalCodeId <= 0)
            return 0;
        NetherCodeState? removal = portfolio.CurrentCodes
            .FirstOrDefault(code => code.CodeId == removalCodeId);
        if (removal == null)
            return 0;
        if (evidence.HardExcludedCodeIds.Contains(removalCodeId))
            return 4;
        if (removal.MasterEffectType == NetherCodeMasterEffectType.ResearchPointBonus)
            return 3;
        if (removal.Family == Opposing(candidate.Family))
            return 2;
        return 1;
    }

    private static bool IsHardEligible(
        NetherCodeCandidate candidate,
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCodeFamily effectiveResearchFamily
    )
    {
        if (!evidence.MechanicsByCodeId.TryGetValue(
                candidate.CodeId,
                out NetherCodeHardEligibilityEvidence? mechanic
            )
            || mechanic == null
            || !mechanic.IsKnown)
        {
            return false;
        }
        if (!HasEquipmentSelectionEvidence(portfolio, candidate, evidence))
            return false;

        if (mechanic.RiskRule == NetherCodeRiskRule.AdverseErosionAdjustment)
        {
            return false;
        }
        if (mechanic.RiskRule == NetherCodeRiskRule.MinimumErosionSeventy
            && !AllowsNether2HighErosionRisk(portfolio, settings, evidence))
        {
            return false;
        }
        if (mechanic.RiskRule == NetherCodeRiskRule.ConditionalFiftyToSeventy
            && !IsConditionalRiskAllowed(portfolio, settings, evidence))
        {
            return false;
        }
        if (mechanic.ResearchRateOverwrite > 0)
        {
            if (settings.StrategyMode != NetherStrategyMode.Research
                || effectiveResearchFamily == NetherCodeFamily.Unknown
                || candidate.Family != effectiveResearchFamily
                || evidence.Research == null)
            {
                return false;
            }
            NetherStrategyResearchFamilyState[] matchingFamilies = evidence.Research
                .Where(row => row.Family == candidate.Family)
                .ToArray();
            if (matchingFamilies.Length != 1
                || mechanic.ResearchRateOverwrite
                    <= matchingFamilies[0].TechnologyResearchRate)
                return false;
        }

        NetherCodeFamily opposing = Opposing(candidate.Family);
        bool hasCandidateFamily = portfolio.CurrentCodes.Any(code => code.Family == candidate.Family);
        bool hasOpposing = portfolio.CurrentCodes.Any(code => code.Family == opposing);
        // Research must preserve the currently active family while its target is incomplete.
        // Equipment is different: its native retention evidence ranks the *complete retained
        // portfolio*, so rejecting here would prevent DecideEquipment from evaluating the legal
        // candidate/removal pair that removes the opposing family. Hard exclusions and the final
        // complete-portfolio safety/value checks still apply below and in DecideEquipment.
        if (settings.StrategyMode == NetherStrategyMode.Research
            && hasOpposing && hasCandidateFamily
            && ResolveRetainedFamily(
                portfolio,
                settings,
                evidence,
                candidate.Family,
                opposing,
                effectiveResearchFamily
            )
                != candidate.Family)
        {
            return false;
        }

        if (mechanic.UniformCrestTargetRow == NetherCodeTargetRow.None)
            return true;
        if (mechanic.UniformCrestFamily is not (
                NetherCodeFamily.Rush or NetherCodeFamily.Impact
            )
            || evidence.ActiveParty == null)
        {
            return false;
        }

        NetherCrestIdentity requiredCrest = CrestForFamily(mechanic.UniformCrestFamily);
        NetherStrategyPartyMember[] recipients = evidence.ActiveParty
            .Where(member => member != null && member.IsAlive)
            .Where(member => NetherCodeTargetRowRules.Matches(
                mechanic.UniformCrestTargetRow,
                PartyPositionOf(member)
            ))
            .ToArray();
        return requiredCrest != NetherCrestIdentity.Unknown
            && recipients.Length > 0
            && recipients.All(member => CrestOf(member) == requiredCrest);
    }

    internal static NetherCodeFamily Opposing(NetherCodeFamily family) => family switch
    {
        NetherCodeFamily.Rush => NetherCodeFamily.Impact,
        NetherCodeFamily.Impact => NetherCodeFamily.Rush,
        NetherCodeFamily.Safe => NetherCodeFamily.Risk,
        NetherCodeFamily.Risk => NetherCodeFamily.Safe,
        _ => NetherCodeFamily.Unknown,
    };

    private static bool HasEquipmentSelectionEvidence(
        NetherCodePortfolio portfolio,
        NetherCodeCandidate candidate,
        NetherCodePolicyEvidence evidence
    )
    {
        if (portfolio.CurrentCodes.Count < portfolio.Capacity)
            return true;
        if (evidence.MechanismValuesByCodeId != null
            && evidence.MechanismValuesByCodeId.TryGetValue(
                candidate.CodeId,
                out NetherMechanismValue mechanism
            )
            && mechanism.Kind is not (
                NetherCombatValueEvidenceKind.Missing
                or NetherCombatValueEvidenceKind.ReachableUnquantified
            ))
        {
            return true;
        }
        return TryGetNativeDisplayPower(candidate, out _);
    }

    internal static bool TryGetNativeDisplayPower(
        NetherCodeCandidate code,
        out long power
    ) => TryGetNativeDisplayPower(
        code.Power,
        code.PartyCoverageKnown,
        code.PartyCoverage,
        out power
    );

    internal static bool TryGetNativeDisplayPower(
        NetherCodeState code,
        out long power
    ) => TryGetNativeDisplayPower(
        code.Power,
        code.PartyCoverageKnown,
        code.PartyCoverage,
        out power
    );

    private static bool TryGetNativeDisplayPower(
        int codePower,
        bool coverageKnown,
        int coverage,
        out long power
    )
    {
        power = 0;
        if (!coverageKnown || codePower < 0 || coverage < 0)
            return false;
        power = (long)codePower * coverage;
        return true;
    }

    private static NetherCodeFamily ResolveRetainedFamily(
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCodeFamily first,
        NetherCodeFamily second,
        NetherCodeFamily researchTargetFamily
    )
    {
        if (settings.StrategyMode == NetherStrategyMode.Research)
        {
            NetherCodeFamily targetFamily = researchTargetFamily == NetherCodeFamily.Unknown
                ? evidence.ActiveResearchFamily
                : researchTargetFamily;
            return targetFamily == first
                ? first
                : targetFamily == second
                    ? second
                    : NetherCodeFamily.Unknown;
        }

        NetherOpposedFamilyPair? pair = PairOf(first, second);
        if (pair == null
            || evidence.FamilyRetentionByPair == null
            || !evidence.FamilyRetentionByPair.TryGetValue(
                pair.Value,
                out NetherFamilyRetentionEvidence? retention
            )
            || retention == null
            || !retention.IsKnown
            || retention.PreferredFamily is NetherCodeFamily.Unknown)
        {
            return NetherCodeFamily.Unknown;
        }
        return retention.PreferredFamily is var preferred
            && (preferred == first || preferred == second)
                ? preferred
                : NetherCodeFamily.Unknown;
    }

    private static NetherOpposedFamilyPair? PairOf(
        NetherCodeFamily first,
        NetherCodeFamily second
    )
    {
        if (first is NetherCodeFamily.Rush or NetherCodeFamily.Impact
            && second is NetherCodeFamily.Rush or NetherCodeFamily.Impact
            && first != second)
            return NetherOpposedFamilyPair.RushImpact;
        if (first is NetherCodeFamily.Safe or NetherCodeFamily.Risk
            && second is NetherCodeFamily.Safe or NetherCodeFamily.Risk
            && first != second)
            return NetherOpposedFamilyPair.SafeRisk;
        return null;
    }

    private static bool IsIncrementalOpposedFamilyRepair(
        IReadOnlyList<NetherCodeState> before,
        IReadOnlyList<NetherCodeState> after,
        NetherCodeFamily candidateFamily,
        long removeCodeId,
        NetherCodeFamily researchTargetFamily,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        NetherCodeFamily opposing = Opposing(candidateFamily);
        if (opposing == NetherCodeFamily.Unknown || removeCodeId <= 0)
            return false;
        NetherCodeFamily retained = ResolveRetainedFamily(
            new NetherCodePortfolio { CurrentCodes = before },
            settings,
            evidence,
            candidateFamily,
            opposing,
            researchTargetFamily
        );
        if (retained != candidateFamily)
            return false;

        NetherCodeState? removed = PositiveDistinct(before)
            .SingleOrDefault(code => code.CodeId == removeCodeId);
        if (removed == null || removed.Family != opposing)
            return false;
        int beforeOpposing = PositiveDistinct(before).Count(code => code.Family == opposing);
        int afterOpposing = PositiveDistinct(after).Count(code => code.Family == opposing);
        int beforeRetained = PositiveDistinct(before).Count(code => code.Family == retained);
        int afterRetained = PositiveDistinct(after).Count(code => code.Family == retained);
        if (beforeOpposing <= 0
            || afterOpposing != beforeOpposing - 1
            || afterRetained < beforeRetained)
        {
            return false;
        }

        // Incremental repair may leave more losing-side Codes for a later offer, but it may not
        // create an incompatible category-five crest threshold while doing so.
        return !TryGetIncompatibleThresholdFamily(after, evidence.ActiveParty, evidence.RunKind, out _);
    }

    private static bool IsEquipmentMutationLegal(
        IReadOnlyList<NetherCodeState> before,
        IReadOnlyList<NetherCodeState> after,
        NetherCodeFamily candidateFamily,
        long removeCodeId,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherRunKind runKind
    )
    {
        // A new choice cannot cross or worsen an incompatible crest threshold already held by
        // the run. Existing Codes remain the input to the complete-portfolio value comparison.
        if (TryGetIncompatibleThresholdFamily(after, evidence.ActiveParty, runKind, out NetherCodeFamily incompatible))
        {
            NetherCodeEffectiveLevels beforeLevels = CalculateEffectiveLevels(before);
            NetherCodeEffectiveLevels afterLevels = CalculateEffectiveLevels(after);
            if (incompatible == NetherCodeFamily.Rush
                    ? afterLevels.Rush > beforeLevels.Rush
                    : afterLevels.Impact > beforeLevels.Impact)
                return false;
        }

        NetherCodeFamily opposing = Opposing(candidateFamily);
        if (opposing == NetherCodeFamily.Unknown)
            return true;

        bool hadCandidateFamily = PositiveDistinct(before).Any(code => code.Family == candidateFamily);
        bool hadOpposingFamily = PositiveDistinct(before).Any(code => code.Family == opposing);
        if (!hadOpposingFamily)
            return true;

        NetherCodeFamily retainedFamily = ResolveRetainedFamily(
                new NetherCodePortfolio { CurrentCodes = before },
                settings,
                evidence,
                candidateFamily,
                opposing,
                NetherCodeFamily.Unknown
            );
        if (retainedFamily == NetherCodeFamily.Unknown)
        {
            return false;
        }
        if (hadCandidateFamily)
            return true;

        // An Equipment offer may repair an all-opposing portfolio, but it may not intentionally
        // add a new family while removing an unrelated code. Existing mixed portfolios are legal
        // inputs: their candidate/removal pair must still reach the native complete-portfolio
        // valuation seam rather than being rejected by family retention first.
        NetherCodeState? removed = PositiveDistinct(before)
            .SingleOrDefault(code => code.CodeId == removeCodeId);
        return removed?.Family == opposing
            && !PositiveDistinct(after).Any(code => code.Family == opposing);
    }

    private static IEnumerable<NetherCodeState> PositiveDistinct(
        IEnumerable<NetherCodeState> codes
    ) => codes
        .Where(code => code != null && code.PossessionAmount > 0)
        .GroupBy(code => code.CodeId)
        .Select(group => group.First());

    internal static bool TryGetIncompatibleThresholdFamily(
        IReadOnlyList<NetherCodeState> codes,
        IReadOnlyList<NetherStrategyPartyMember>? party,
        NetherRunKind runKind,
        out NetherCodeFamily family
    )
    {
        NetherCodeEffectiveLevels effective = CalculateEffectiveLevels(codes);
        if (effective.Rush >= 5 && !EveryThresholdTargetMatches(party, NetherCodeFamily.Rush, runKind))
        {
            family = NetherCodeFamily.Rush;
            return true;
        }
        if (effective.Impact >= 5 && !EveryThresholdTargetMatches(party, NetherCodeFamily.Impact, runKind))
        {
            family = NetherCodeFamily.Impact;
            return true;
        }
        family = NetherCodeFamily.Unknown;
        return false;
    }

    private static bool EveryThresholdTargetMatches(
        IReadOnlyList<NetherStrategyPartyMember>? party,
        NetherCodeFamily family,
        NetherRunKind runKind
    )
    {
        if (party == null || family is not (NetherCodeFamily.Rush or NetherCodeFamily.Impact))
            return false;
        NetherStrategyPartyMember[] active = party
            .Where(member => member != null && member.IsAlive)
            .ToArray();
        NetherCrestIdentity requiredCrest = CrestForFamily(family);
        if (requiredCrest == NetherCrestIdentity.Unknown || active.Length == 0)
            return false;

        if (runKind != NetherRunKind.Nether2)
            return active.All(member => CrestOf(member) == requiredCrest);

        // Fresh Nether2 m_nether_code_category_skills:
        //   120001 (Rush >= 5) targets Fire/Water/Earth (ElementType in {2, 3, 4}, mask 0x1c).
        //   110001 (Impact >= 5) targets Light/Dark/Artifact-None (ElementType in {1, 5, 6}, mask 0x62).
        // Fail closed if any living active member has an unknown ElementType outside 1..6.
        if (active.Any(member => member.ElementType is < 1 or > 6))
            return false;

        NetherStrategyPartyMember[] targeted = active
            .Where(member => family == NetherCodeFamily.Rush
                ? member.ElementType is 2 or 3 or 4
                : member.ElementType is 1 or 5 or 6)
            .ToArray();
        return targeted.Length == 0 || targeted.All(member => CrestOf(member) == requiredCrest);
    }

    // Nether1 is the default enum value; prefer whichever source explicitly carries Nether2.
    internal static NetherRunKind ResolveRunKind(
        NetherCodePortfolio portfolio,
        NetherCodePolicyEvidence evidence
    ) => portfolio.RunKind != NetherRunKind.Nether1
        ? portfolio.RunKind
        : evidence.RunKind;

    private static bool IsNonCombatEquipmentCode(NetherCodeCandidate candidate) =>
        IsNonCombatEquipmentCode(
            candidate.MasterEffectType,
            candidate.PartyCoverageKnown,
            candidate.PartyCoverage
        );

    private static bool IsNonCombatEquipmentCode(NetherCodeState code) =>
        IsNonCombatEquipmentCode(
            code.MasterEffectType,
            code.PartyCoverageKnown,
            code.PartyCoverage
        );

    private static bool IsNonCombatEquipmentCode(
        NetherCodeMasterEffectType masterEffectType,
        bool partyCoverageKnown,
        int partyCoverage
    ) => masterEffectType == NetherCodeMasterEffectType.ResearchPointBonus
        || (partyCoverageKnown
            && partyCoverage == 0
            && masterEffectType is not (
                NetherCodeMasterEffectType.ErosionAdditionDown
                or NetherCodeMasterEffectType.ErosionRateDown
            ));

    private static bool IsLanePreferred(NetherCodeFamily family, NetherCombatLane lane) => lane switch
    {
        NetherCombatLane.Rush => family == NetherCodeFamily.Rush,
        NetherCombatLane.Impact => family == NetherCodeFamily.Impact,
        _ => false,
    };

    private static bool TryGetMarginalDisplayPower(
        NetherCodeCandidate candidate,
        IReadOnlyDictionary<long, NetherCodeState> ownedById,
        out long delta
    )
    {
        delta = 0;
        if (!TryGetNativeDisplayPower(candidate, out long candidatePower))
            return false;
        if (ownedById.TryGetValue(candidate.CodeId, out NetherCodeState? owned)
            && TryGetNativeDisplayPower(owned, out long ownedPower))
        {
            delta = candidatePower - ownedPower;
            return true;
        }
        delta = candidatePower;
        return true;
    }

    internal static NetherCrestIdentity CrestForFamily(NetherCodeFamily family) => family switch
    {
        NetherCodeFamily.Rush => NetherCrestIdentity.Passion,
        NetherCodeFamily.Impact => NetherCrestIdentity.Impact,
        _ => NetherCrestIdentity.Unknown,
    };

    internal static NetherCrestIdentity CrestOf(NetherStrategyPartyMember member) => member.Crest;

    internal static NetherPartyPosition PartyPositionOf(NetherStrategyPartyMember member) =>
        member.PartyPosition;

    internal static IReadOnlyList<long> GetReplaceableCodeIds(IReadOnlyList<NetherCodeState> codes)
    {
        long[] nonHappening = codes
            .Where(code => code != null && code.CodeId > 0 && !code.IsHappening)
            .Select(code => code.CodeId)
            .OrderBy(id => id)
            .ToArray();
        if (nonHappening.Length > 0)
            return nonHappening;
        return codes
            .Where(code => code != null && code.CodeId > 0)
            .Select(code => code.CodeId)
            .OrderBy(id => id)
            .ToArray();
    }

    public long DecideForcedOverflowReplacement(
        NetherCodePortfolio portfolio,
        long excludeCodeId,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    ) => DecideForcedOverflowReplacementCore(portfolio, excludeCodeId, settings, evidence);

    private static long DecideForcedOverflowReplacementCore(
        NetherCodePortfolio portfolio,
        long excludeCodeId,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        if (portfolio == null)
            throw new ArgumentNullException(nameof(portfolio));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        if (evidence == null)
            throw new ArgumentNullException(nameof(evidence));

        NetherCodeState[] candidates = portfolio.CurrentCodes
            .Where(code => code != null && code.CodeId > 0 && code.CodeId != excludeCodeId)
            .ToArray();
        if (candidates.Length == 0)
            return 0;

        NetherCodeState[] nonHappening = candidates.Where(code => !code.IsHappening).ToArray();
        NetherCodeState[] pool = nonHappening.Length > 0 ? nonHappening : candidates;
        if (nonHappening.Length == 0)
        {
            // Zero non-happening codes exist: discard the MOST harmful happening debuff.
            return pool
                .OrderByDescending(code => GetHappeningHarmMagnitude(evidence, code.CodeId, code.Power))
                .ThenBy(code => code.CodeId)
                .First()
                .CodeId;
        }

        return pool
            .OrderByDescending(code => evidence.HardExcludedCodeIds.Contains(code.CodeId) ? 1 : 0)
            .ThenByDescending(code => code.MasterEffectType == NetherCodeMasterEffectType.ResearchPointBonus ? 1 : 0)
            .ThenBy(code => GetMechanismScalarSortKey(evidence, code.CodeId))
            .ThenBy(code => code.Power)
            .ThenBy(code => code.CodeId)
            .First()
            .CodeId;
    }

    private static NetherCodeDecision DecideLeastHarmfulHappening(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> candidates,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence,
        NetherCombatLane lane
    )
    {
        IReadOnlyList<long> removable = GetReplaceableCodeIds(portfolio.CurrentCodes);
        Dictionary<NetherCodeFamily, int> levelByFamily = portfolio.CurrentCodes
            .Where(code => code != null && code.PossessionAmount > 0)
            .GroupBy(code => code.CodeId)
            .Select(group => group.First())
            .GroupBy(code => code.Family)
            .ToDictionary(group => group.Key, group => group.Sum(code => Math.Max(1, code.PossessionAmount)));

        NetherCodeCandidate selected = candidates
            .OrderBy(candidate => GetHappeningHarmMagnitude(evidence, candidate.CodeId, candidate.Power))
            .ThenBy(candidate => levelByFamily.TryGetValue(Opposing(candidate.Family), out int opp) ? opp : 0)
            .ThenBy(candidate => candidate.CodeId)
            .First();

        bool isUpgrade = portfolio.CurrentCodes.Any(code =>
            code.CodeId == selected.CodeId
            && code.CurrentLevel < Math.Max(1, Math.Max(code.MaxLevel, selected.MaxLevel)));
        long removeCodeId = !isUpgrade && portfolio.CurrentCodes.Count >= portfolio.Capacity
            ? DecideForcedOverflowReplacementCore(portfolio, selected.CodeId, settings, evidence)
            : 0;
        return Select(selected, removeCodeId, lane, removable) with
        {
            Detail = "happening-offer;least-harmful-selection",
        };
    }

    private static decimal GetHappeningHarmMagnitude(
        NetherCodePolicyEvidence evidence,
        long codeId,
        int power
    )
    {
        if (evidence.MechanismValuesByCodeId != null
            && evidence.MechanismValuesByCodeId.TryGetValue(codeId, out NetherMechanismValue value)
            && value.Kind == NetherCombatValueEvidenceKind.Quantified
            && value.Quantity.Value < 0)
        {
            return Math.Abs(value.Quantity.Value);
        }
        return power < 0 ? Math.Abs(power) : Math.Max(0, power);
    }

    private static decimal GetMechanismScalarSortKey(
        NetherCodePolicyEvidence evidence,
        long codeId
    )
    {
        if (evidence.MechanismValuesByCodeId != null
            && evidence.MechanismValuesByCodeId.TryGetValue(codeId, out NetherMechanismValue value)
            && value.Kind == NetherCombatValueEvidenceKind.Quantified)
        {
            return value.Quantity.Value;
        }
        return 0m;
    }

    private static bool IsInPlaceUpgrade(NetherCodeState owned, NetherCodeCandidate candidate)
    {
        if (owned.IsHappening)
            return false;
        int currentLevel = Math.Max(1, owned.PossessionAmount);
        int maxLevel = Math.Max(1, Math.Max(owned.MaxLevel, candidate.MaxLevel));
        if (candidate.MaxLevel > 1 && currentLevel >= candidate.MaxLevel)
            return false;
        return currentLevel < maxLevel;
    }

    internal static bool AllowsNether2HighErosionRisk(
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    ) => (portfolio.RunKind == NetherRunKind.Nether2 || evidence.RunKind == NetherRunKind.Nether2)
        && settings.Nether2MaxErosionLimit >= 100;

    internal static bool IsConditionalRiskAllowed(
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCodePolicyEvidence evidence
    )
    {
        if (!evidence.ErosionHorizonKnown || evidence.ProjectedMinimumErosion < 50)
            return false;
        if (AllowsNether2HighErosionRisk(portfolio, settings, evidence))
            return evidence.ProjectedMaximumErosion <= settings.Nether2MaxErosionLimit;
        return evidence.ProjectedMaximumErosion <= 70 && evidence.RecoverableToFiftySeventyBand;
    }

    internal static IReadOnlyList<NetherCodeState> ApplyDecision(
        IReadOnlyList<NetherCodeState> current,
        NetherCodeCandidate candidate,
        long removeCodeId
    )
    {
        NetherCodeState? existing = removeCodeId <= 0
            ? current.FirstOrDefault(code => code.CodeId == candidate.CodeId)
            : null;
        NetherCodeState selected = new(candidate.CodeId, candidate.Family, candidate.AbilityLevel)
        {
            IsKnown = candidate.IsKnown,
            EffectSemanticsKnown = candidate.EffectSemanticsKnown,
            Category = candidate.Category,
            Rarity = candidate.Rarity,
            Power = candidate.Power,
            PossessionAmount = existing != null ? Math.Max(1, existing.PossessionAmount) + 1 : 1,
            MasterEffectType = candidate.MasterEffectType,
            EffectParameter1 = candidate.EffectParameter1,
            EffectParameter2 = candidate.EffectParameter2,
            EffectParameter3 = candidate.EffectParameter3,
            AbilityAssetId = candidate.AbilityAssetId,
            PartyCoverageKnown = candidate.PartyCoverageKnown,
            PartyCoverage = candidate.PartyCoverage,
            IsHappening = candidate.IsHappening,
            MaxLevel = Math.Max(existing?.MaxLevel ?? 1, candidate.MaxLevel),
        };
        return current
            .Where(code => (removeCodeId <= 0 || code.CodeId != removeCodeId)
                && (existing == null || code.CodeId != candidate.CodeId))
            .Append(selected)
            .ToArray();
    }

    public static NetherCodeEffectiveLevels CalculateEffectiveLevels(IReadOnlyList<NetherCodeState> codes)
    {
        if (codes == null)
            throw new ArgumentNullException(nameof(codes));
        // Native CreateBenefitLevelSumByCategoryFromNetherCodeModels sums NetherCodeLevel per category.
        int safe = 0;
        int risk = 0;
        int rush = 0;
        int impact = 0;
        foreach (NetherCodeState code in codes
            .Where(code => code != null && code.PossessionAmount > 0)
            .GroupBy(code => code.CodeId)
            .Select(group => group.First()))
        {
            int level = Math.Max(1, code.PossessionAmount);
            switch (code.Family)
            {
                case NetherCodeFamily.Safe: safe += level; break;
                case NetherCodeFamily.Risk: risk += level; break;
                case NetherCodeFamily.Rush: rush += level; break;
                case NetherCodeFamily.Impact: impact += level; break;
            }
        }
        return new NetherCodeEffectiveLevels(
            Math.Max(0, safe - risk),
            Math.Max(0, risk - safe),
            Math.Max(0, rush - impact),
            Math.Max(0, impact - rush)
        );
    }

    internal static NetherCodeEffectiveLevels CalculateEffectiveLevels(IEnumerable<NetherCodeFamily> families)
    {
        NetherCodeFamily[] all = families as NetherCodeFamily[] ?? families.ToArray();
        int safe = all.Count(family => family == NetherCodeFamily.Safe);
        int risk = all.Count(family => family == NetherCodeFamily.Risk);
        int rush = all.Count(family => family == NetherCodeFamily.Rush);
        int impact = all.Count(family => family == NetherCodeFamily.Impact);
        return new NetherCodeEffectiveLevels(
            Math.Max(0, safe - risk),
            Math.Max(0, risk - safe),
            Math.Max(0, rush - impact),
            Math.Max(0, impact - rush)
        );
    }

    private static bool IsValid(
        NetherCodePortfolio portfolio,
        IReadOnlyList<NetherCodeCandidate> candidates
    ) => portfolio.IsMasterComplete
        && portfolio.Capacity > 0
        && portfolio.ReloadCount >= 0
        && portfolio.DecisionEpoch >= 0
        && portfolio.CurrentCodes.Count <= portfolio.Capacity
        && portfolio.CurrentCodes.Select(code => code.CodeId).Distinct().Count() == portfolio.CurrentCodes.Count
        && portfolio.CurrentCodes.All(IsValid)
        && candidates.All(IsValid);

    private static bool IsValid(NetherCodeState code) => code != null
        && code.IsKnown
        && code.CodeId > 0
        && code.Family != NetherCodeFamily.Unknown
        && code.AbilityLevel >= 0
        && code.Rarity >= 0
        && (code.Power >= 0 || code.IsHappening)
        && code.PossessionAmount >= 0
        && (!code.PartyCoverageKnown || code.PartyCoverage >= 0);

    private static bool IsValid(NetherCodeCandidate code) => code != null
        && code.IsKnown
        && code.CodeId > 0
        && code.Family != NetherCodeFamily.Unknown
        && code.AbilityLevel >= 0
        && code.Rarity >= 0
        && (code.Power >= 0 || code.IsHappening)
        && (!code.PartyCoverageKnown || code.PartyCoverage >= 0);

    private static NetherCombatLane ResolveLane(
        NetherCodePortfolio portfolio,
        NetherCombatLane configured
    )
    {
        if (configured != NetherCombatLane.Auto)
            return configured;
        // A previous offer decision and the native paired-card counter do not prove party
        // composition. Auto resolves only from a complete native UI Scope projection for every
        // currently held Rush/Impact card. One unknown value keeps the lane neutral.
        NetherCodeCandidate[] laneEvidence = portfolio.CurrentCodes
            .Select(ToCandidateView)
            .Where(code => ToLane(code.Family) != null)
            .ToArray();
        if (laneEvidence.Length == 0 || laneEvidence.Any(code => !code.PartyCoverageKnown))
            return NetherCombatLane.Auto;

        int rushCoverage = Coverage(laneEvidence, NetherCombatLane.Rush);
        int impactCoverage = Coverage(laneEvidence, NetherCombatLane.Impact);
        if (rushCoverage == impactCoverage)
            return NetherCombatLane.Auto;
        return rushCoverage > impactCoverage ? NetherCombatLane.Rush : NetherCombatLane.Impact;
    }

    private static int Coverage(
        IEnumerable<NetherCodeCandidate> codes,
        NetherCombatLane lane
    ) => codes.Where(code => ToLane(code.Family) == lane)
        .Sum(code => code.PartyCoverage);

    private static NetherCombatLane? ToLane(NetherCodeFamily family) => family switch
    {
        NetherCodeFamily.Rush => NetherCombatLane.Rush,
        NetherCodeFamily.Impact => NetherCombatLane.Impact,
        _ => null,
    };

    private static NetherCodeCandidate ToCandidateView(NetherCodeState code) => new(
        code.CodeId,
        code.Family,
        code.AbilityLevel
    )
    {
        IsKnown = code.IsKnown,
        EffectSemanticsKnown = code.EffectSemanticsKnown,
        Category = code.Category,
        Rarity = code.Rarity,
        Power = code.Power,
        MasterEffectType = code.MasterEffectType,
        EffectParameter1 = code.EffectParameter1,
        EffectParameter2 = code.EffectParameter2,
        EffectParameter3 = code.EffectParameter3,
        AbilityAssetId = code.AbilityAssetId,
        PartyCoverageKnown = code.PartyCoverageKnown,
        PartyCoverage = code.PartyCoverage,
        IsHappening = code.IsHappening,
        MaxLevel = code.MaxLevel,
    };

    private static NetherCodeDecision Select(
        NetherCodeCandidate candidate,
        long removal,
        NetherCombatLane lane,
        IReadOnlyList<long> removable
    ) => new()
    {
        Kind = NetherCodeDecisionKind.Select,
        SelectedCodeId = candidate.CodeId,
        RemoveCodeId = removal,
        LockedLane = lane,
        RemovableCodeIds = removable,
        Detail = "native-category-counts;optional-native-ui-display-coverage",
    };

    private static NetherCodeDecision ReloadOrKeep(
        NetherCodePortfolio portfolio,
        NetherAutoClimbSettings settings,
        NetherCombatLane lane,
        string detail,
        IReadOnlyList<long>? removable = null,
        bool forceReload = false
    ) => (forceReload ? portfolio.ReloadCount > 0 : portfolio.ReloadCount > settings.CodeReloadReserve)
        ? new NetherCodeDecision
        {
            Kind = NetherCodeDecisionKind.Reload,
            LockedLane = lane,
            RemovableCodeIds = removable ?? Array.Empty<long>(),
            Detail = detail + ":reload",
        }
        : new NetherCodeDecision
        {
            Kind = NetherCodeDecisionKind.Keep,
            LockedLane = lane,
            RemovableCodeIds = removable ?? Array.Empty<long>(),
            Detail = detail + ":keep",
        };

    private static NetherCodeDecision Pause(NetherPauseReason reason, string detail) => new()
    {
        Kind = NetherCodeDecisionKind.Pause,
        PauseReason = reason,
        Detail = detail,
    };

    private readonly record struct EquipmentValueChoice(
        NetherCodeCandidate Candidate,
        long RemoveCodeId,
        NetherEquipmentMutationValue Value,
        int RemovalPriority
    );

}
