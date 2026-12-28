#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal static class NetherStrategyEvidenceAuditFactory
{
    public static NetherStrategyEvidenceAudit Create(
        NetherStrategyEvidenceIdentity identity,
        int evidenceVersion,
        NetherStrategyMode mode,
        NetherCodeFamily primary,
        NetherCodeFamily secondary,
        NetherStrategyEvidenceComponent<NetherStrategyPartyProfile> party,
        NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence> research,
        NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence> nativeMechanics,
        NetherRunKind runKind = NetherRunKind.Nether1,
        NetherStrategyEvidenceComponent<NetherStrategyVisibleMapEvidence>? visibleMap = null
    )
    {
        var audit = new NetherStrategyEvidenceAudit
        {
            EvidenceVersion = evidenceVersion,
            Mode = mode,
            PrimaryResearchFamily = primary,
            SecondaryResearchFamily = secondary,
            PartyEvidenceKnown = party.IsKnown,
            PartyEvidenceDetail = DescribePartyEvidence(party),
            NativeMechanicsEvidenceKnown = nativeMechanics.IsKnown,
            NativeMechanicsEvidenceDetail = nativeMechanics.IsKnown
                ? "known:" + (nativeMechanics.Value?.Mechanics.Count ?? 0)
                : ExactOrFallback(
                    nativeMechanics.UnknownReason,
                    "native-mechanics-evidence-unavailable"
                ),
            VisibleMapEvidenceKnown = visibleMap?.IsKnown == true,
            VisibleMapEvidenceDetail = visibleMap == null
                ? "visible-map-evidence-audit-unavailable"
                : visibleMap.IsKnown
                    ? "known:" + (visibleMap.Value?.Floors.Count ?? 0)
                        + ":" + (visibleMap.Value?.ContentRows.Count ?? 0)
                    : ExactOrFallback(
                        visibleMap.UnknownReason,
                        "visible-map-evidence-unavailable"
                    ),
            OwnerGeneration = identity.ControllerOwnerGeneration,
            EnteredSubsceneGeneration = identity.EnteredSubsceneGeneration,
            SnapshotFingerprint = identity.SnapshotFingerprint,
            ResearchTargetState = mode == NetherStrategyMode.Research
                ? NetherResearchTargetState.Unknown
                : NetherResearchTargetState.NotApplicable,
        };
        if (mode != NetherStrategyMode.Research)
            return audit;
        if (runKind != NetherRunKind.Nether2 && (!research.IsKnown || research.Value?.Families == null))
        {
            return audit with
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.ResearchEvidenceUnavailable,
                UnknownReason = string.IsNullOrWhiteSpace(research.UnknownReason)
                    ? "research-evidence-unavailable"
                    : research.UnknownReason,
            };
        }

        NetherResearchObjectiveResolution objective = NetherResearchObjectivePolicy.Resolve(
            primary,
            secondary,
            research.Value?.Families,
            runKind
        );
        if (!objective.IsValid)
        {
            return audit with
            {
                UnknownReasonCode = NetherStrategyUnknownReasonCode.ResearchTargetConfigurationUnknown,
                UnknownReason = objective.Detail,
            };
        }
        if (!objective.HasIncompleteTargets)
            return audit with { ResearchTargetState = NetherResearchTargetState.Complete };

        return audit with
        {
            ActiveResearchFamily = objective.ActiveFamily,
            ResearchTargetState = NetherResearchTargetState.Active,
            // Preserve the exact native evidence gap in diagnostics while keeping the explicit
            // Research objective actionable. This records a conservative priority, not completion.
            UnknownReasonCode = objective.UsesConservativePriority
                ? NetherStrategyUnknownReasonCode.ResearchCompletionUnknown
                : NetherStrategyUnknownReasonCode.None,
            UnknownReason = objective.UsesConservativePriority ? objective.Detail : string.Empty,
        };
    }

    private static string DescribePartyEvidence(
        NetherStrategyEvidenceComponent<NetherStrategyPartyProfile> party
    )
    {
        if (!party.IsKnown || party.Value?.Members == null)
            return ExactOrFallback(party.UnknownReason, "party-evidence-unavailable");
        NetherStrategyPartyMember[] mechanicsUnknown = party.Value.Members
            .Where(member => member != null && !member.AbilityMechanicsKnown)
            .ToArray();
        if (mechanicsUnknown.Length == 0)
            return "known-core-and-ability-mechanics:" + party.Value.Members.Count;
        string firstReason = ExactOrFallback(
            mechanicsUnknown[0].AbilityMechanicsUnknownReason,
            "party-ability-mechanics-unavailable"
        );
        return "known-core;ability-mechanics-unavailable:"
            + mechanicsUnknown.Length + ":" + firstReason;
    }

    private static string ExactOrFallback(string value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
