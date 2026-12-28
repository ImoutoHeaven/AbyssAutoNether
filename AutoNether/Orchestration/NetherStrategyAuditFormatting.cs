#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal static class NetherStrategyAuditFormatting
{
    public static NetherDetailedAuditField[] Context(
        NetherStrategyEvidenceAudit? audit,
        NetherSnapshotFingerprint fallbackSnapshot
    )
    {
        NetherSnapshotFingerprint snapshot = audit?.SnapshotFingerprint ?? fallbackSnapshot;
        return new[]
        {
            new NetherDetailedAuditField("evidenceVersion", audit?.EvidenceVersion.ToString() ?? "unknown"),
            new NetherDetailedAuditField("mode", audit?.Mode.ToString() ?? "unknown"),
            new NetherDetailedAuditField(
                "primaryResearchTarget",
                audit?.PrimaryResearchFamily.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "secondaryResearchTarget",
                audit?.SecondaryResearchFamily.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "activeResearchTarget",
                audit?.ActiveResearchFamily.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "researchTargetState",
                audit?.ResearchTargetState.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "strategyUnknownReasonCode",
                audit?.UnknownReasonCode.ToString() ?? "UnknownEvidence"
            ),
            new NetherDetailedAuditField(
                "partyEvidenceKnown",
                audit?.PartyEvidenceKnown.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "partyEvidenceDetail",
                audit?.PartyEvidenceDetail ?? "party-evidence-audit-unavailable"
            ),
            new NetherDetailedAuditField(
                "nativeMechanicsEvidenceKnown",
                audit?.NativeMechanicsEvidenceKnown.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "nativeMechanicsEvidenceDetail",
                audit?.NativeMechanicsEvidenceDetail
                    ?? "native-mechanics-evidence-audit-unavailable"
            ),
            new NetherDetailedAuditField(
                "visibleMapEvidenceKnown",
                audit?.VisibleMapEvidenceKnown.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "visibleMapEvidenceDetail",
                audit?.VisibleMapEvidenceDetail ?? "visible-map-evidence-audit-unavailable"
            ),
            new NetherDetailedAuditField(
                "ownerGeneration",
                audit?.OwnerGeneration.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField(
                "enteredSubsceneGeneration",
                audit?.EnteredSubsceneGeneration.ToString() ?? "unknown"
            ),
            new NetherDetailedAuditField("snapshotFingerprint", FormatSnapshot(snapshot)),
        };
    }

    public static string SemanticVector(NetherRouteEncounterVector? vector)
    {
        if (vector == null)
            return "known=false|unknown=RouteVectorInputUnavailable";

        return string.Join(
            "|",
            "known=" + vector.IsKnown,
            "unknown=" + vector.UnknownReasonCode,
            "boss=" + vector.ImmediateTerminalBossCount,
            "red5=" + vector.RedRankFiveTreasureCount,
            "gold=" + vector.GoldRankFiveTreasureCount,
            "gold5=" + vector.GoldRankFiveTreasureCount,
            "uncoloured5=" + vector.UncolouredRankFiveTreasureCount,
            "lateShop=" + vector.EligibleLateShopCount,
            "eventBoss=" + vector.EventBossCount,
            "elite=" + vector.EliteCount,
            "normal=" + vector.NormalBattleCount,
            "directCode=" + vector.DirectCodeOfferCount,
            "eventReward=" + vector.OrdinaryEventRewardCount,
            "recovery=" + vector.RecoveryCount,
            "ineligibleShop=" + vector.IneligibleShopCount,
            "treasure=" + vector.OtherTreasureCount
        );
    }

    private static string FormatSnapshot(NetherSnapshotFingerprint fingerprint) => string.Join(
        "|",
        "status:" + fingerprint.Status,
        "nether:" + fingerprint.NetherId,
        "map:" + fingerprint.MapId,
        "floor:" + fingerprint.FloorLevel,
        "index:" + fingerprint.FloorIndex,
        "currentFloor:" + fingerprint.CurrentFloorId,
        "currentNode:" + fingerprint.CurrentNodeId,
        "erosion:" + fingerprint.ErosionPoint,
        "ticket:" + fingerprint.TicketCount,
        "keys:" + fingerprint.TreasureKeyCount,
        "gold:" + fingerprint.NetherGold,
        "reload:" + fingerprint.CodeReloadCount,
        "lockReward:" + fingerprint.LockReward,
        "hpHash:" + fingerprint.CharacterHpHash,
        "codeHash:" + fingerprint.CodeHash,
        "mapHash:" + fingerprint.MapHash
    );
}
