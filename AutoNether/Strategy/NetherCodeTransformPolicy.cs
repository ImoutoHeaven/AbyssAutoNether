#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal static class NetherCodeTransformHardExclusionMapper
{
    public static NetherCodeTransformHardExclusionEvidence Map(
        NetherSnapshot snapshot,
        NetherCodePolicyEvidence evidence
    ) => Map(snapshot, evidence, snapshot?.RunKind ?? NetherRunKind.Nether1, 90);

    public static NetherCodeTransformHardExclusionEvidence Map(
        NetherSnapshot snapshot,
        NetherCodePolicyEvidence evidence,
        NetherRunKind runKind,
        int effectiveErosionLimit
    )
    {
        if (snapshot == null || evidence == null || snapshot.Codes == null)
        {
            return NetherCodeTransformHardExclusionEvidence.Unknown(
                "code-transform-held-policy-evidence-unavailable"
            );
        }

        bool allowHighErosionRisk = runKind == NetherRunKind.Nether2 && effectiveErosionLimit >= 100;
        var exclusions = new List<NetherCodeTransformHardExclusion>();
        foreach (NetherCodeState code in snapshot.Codes)
        {
            if (code == null || !code.IsKnown || code.CodeId <= 0)
            {
                return NetherCodeTransformHardExclusionEvidence.Unknown(
                    "code-transform-held-hard-row-unavailable:" + (code?.CodeId ?? 0)
                );
            }
            // Happening/Chaos codes are locked against Recovery transform sacrifice.
            if (code.IsHappening)
                continue;
            if (!evidence.MechanicsByCodeId.TryGetValue(
                    code.CodeId,
                    out NetherCodeHardEligibilityEvidence? mechanic
                )
                || mechanic == null || !mechanic.IsKnown)
            {
                return NetherCodeTransformHardExclusionEvidence.Unknown(
                    "code-transform-held-hard-row-unavailable:" + code.CodeId
                );
            }

            NetherCodeTransformHardExclusionReason reason = mechanic.RiskRule switch
            {
                NetherCodeRiskRule.AdverseErosionAdjustment =>
                    NetherCodeTransformHardExclusionReason.AdverseErosionAdjustment,
                NetherCodeRiskRule.MinimumErosionSeventy when !allowHighErosionRisk =>
                    NetherCodeTransformHardExclusionReason.MinimumErosionSeventy,
                _ => NetherCodeTransformHardExclusionReason.None,
            };
            if (reason == NetherCodeTransformHardExclusionReason.None
                && mechanic.ResearchRateOverwrite > 0)
            {
                reason = NetherCodeTransformHardExclusionReason.ResearchRateOverwrite;
            }
            if (reason == NetherCodeTransformHardExclusionReason.None
                && mechanic.UniformCrestTargetRow != NetherCodeTargetRow.None)
            {
                if (!TryIsUniformCrestCompatible(mechanic, evidence.ActiveParty, out bool compatible))
                {
                    return NetherCodeTransformHardExclusionEvidence.Unknown(
                        "code-transform-held-crest-compatibility-unavailable:" + code.CodeId
                    );
                }
                if (!compatible)
                    reason = NetherCodeTransformHardExclusionReason.UniformCrestMismatch;
            }

            if (reason != NetherCodeTransformHardExclusionReason.None)
                exclusions.Add(new NetherCodeTransformHardExclusion(code.CodeId, reason));
        }

        return new NetherCodeTransformHardExclusionEvidence
        {
            IsKnown = true,
            HardExcludedCodes = exclusions,
        };
    }

    private static bool TryIsUniformCrestCompatible(
        NetherCodeHardEligibilityEvidence mechanic,
        IReadOnlyList<NetherStrategyPartyMember>? party,
        out bool compatible
    )
    {
        compatible = false;
        NetherCrestIdentity required = mechanic.UniformCrestFamily switch
        {
            NetherCodeFamily.Rush => NetherCrestIdentity.Passion,
            NetherCodeFamily.Impact => NetherCrestIdentity.Impact,
            _ => NetherCrestIdentity.Unknown,
        };
        if (required == NetherCrestIdentity.Unknown || party == null
            || !NetherCodeTargetRowRules.IsKnown(mechanic.UniformCrestTargetRow))
        {
            return false;
        }

        NetherStrategyPartyMember[] recipients = party
            .Where(member => member != null && member.IsAlive)
            .Where(member => NetherCodeTargetRowRules.Matches(
                mechanic.UniformCrestTargetRow,
                member.PartyPosition
            ))
            .ToArray();
        compatible = recipients.Length > 0 && recipients.All(member => member.Crest == required);
        return true;
    }
}


/// <summary>
/// Chooses the existing code passed to the native target_type=7 conversion flow. The server selects
/// the new Code, so transformation is never an ordinary portfolio upgrade. It is an explicitly
/// enabled Equipment-only last resort which sacrifices only a prevalidated hard-excluded Code.
/// </summary>
internal sealed class NetherCodeTransformPolicy
{
    public NetherCodeTransformDecision Decide(
        IReadOnlyList<NetherCodeState>? codes,
        int capacity,
        NetherCodeTransformEligibilityEvidence? evidence
    )
    {
        if (codes == null
            || capacity < 1
            || codes.Count > capacity
            || codes.Any(code => code == null
                || !code.IsKnown
                || code.CodeId <= 0
                || code.Family == NetherCodeFamily.Unknown
                || code.AbilityLevel < 0
                || code.Rarity < 0
                || (code.Power < 0 && !code.IsHappening))
            || codes.Select(code => code.CodeId).Distinct().Count() != codes.Count)
        {
            return Pause(NetherPauseReason.UnknownMasterData, "invalid-code-transform-portfolio");
        }

        // The native possession enumerable filters to Amount > 0. An empty, successfully read
        // list is therefore a known absence of a sacrifice candidate, not corrupt master data.
        if (codes.Count == 0)
        {
            return Pause(NetherPauseReason.NoSafeRoute, "no-owned-code-for-native-transform");
        }

        if (evidence == null || !evidence.IsKnown)
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                evidence?.UnknownReason ?? "code-transform-eligibility-evidence-unavailable"
            );
        }
        if (!Enum.IsDefined(typeof(NetherStrategyMode), evidence.StrategyMode))
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                "invalid-code-transform-strategy-mode"
            );
        }
        if (evidence.StrategyMode != NetherStrategyMode.Equipment)
            return Pause(NetherPauseReason.NoSafeRoute, "research-code-transform-rejected");
        if (!evidence.EquipmentOptInEnabled)
            return Pause(NetherPauseReason.NoSafeRoute, "equipment-code-transform-disabled");
        if (!evidence.IsRecovery)
            return Pause(NetherPauseReason.NoSafeRoute, "code-transform-outside-recovery-rejected");
        if (!evidence.DeterministicRecoveryChoicesHaveZeroValue)
        {
            return Pause(
                NetherPauseReason.NoSafeRoute,
                "deterministic-recovery-choice-has-value"
            );
        }

        HashSet<long> removableIds = codes
            .Where(code => !code.IsHappening)
            .Select(code => code.CodeId)
            .ToHashSet();
        NetherCodeTransformHardExclusion[] exclusions = evidence.HardExcludedCodes?
            .ToArray() ?? Array.Empty<NetherCodeTransformHardExclusion>();
        if (exclusions.Any(row => row.CodeId <= 0
                || !removableIds.Contains(row.CodeId)
                || row.Reason == NetherCodeTransformHardExclusionReason.None
                || !Enum.IsDefined(typeof(NetherCodeTransformHardExclusionReason), row.Reason))
            || exclusions.Select(row => row.CodeId).Distinct().Count() != exclusions.Length)
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                "invalid-code-transform-hard-exclusion-evidence"
            );
        }
        NetherCodeTransformHardExclusion? selected = exclusions
            .OrderByDescending(row => row.Reason)
            .ThenBy(row => row.CodeId)
            .Cast<NetherCodeTransformHardExclusion?>()
            .FirstOrDefault();

        return selected == null
            ? new NetherCodeTransformDecision
            {
                PauseReason = NetherPauseReason.NoSafeRoute,
                Detail = "no-removable-code-for-native-transform",
            }
            : new NetherCodeTransformDecision
            {
                CanTransform = true,
                RemoveCodeId = selected.Value.CodeId,
                Detail = "remove-hard-excluded:" + selected.Value.Reason
                    + ":" + selected.Value.CodeId,
            };
    }

    private static NetherCodeTransformDecision Pause(NetherPauseReason reason, string detail) => new()
    {
        PauseReason = reason,
        Detail = detail,
    };
}
