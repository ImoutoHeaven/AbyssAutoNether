#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Version of the immutable strategy-evidence contract. It is deliberately independent from the
/// native game build hash: the evidence ledger records the latter, while this value rejects a
/// mapper/consumer contract mismatch locally.
/// </summary>
internal static class NetherStrategyEvidenceContract
{
    public const int CurrentVersion = 1;
}

/// <summary>
/// Closed vocabulary for unknown facts that can affect a strategy decision. Human-readable detail
/// remains alongside the code for diagnosis, but policy and audit consumers do not have to parse a
/// free-form string to distinguish a stale owner from an unresolved native semantic row.
/// </summary>
internal enum NetherStrategyUnknownReasonCode
{
    None = 0,
    UnknownEvidence,
    EvidencePackageUnavailable,
    EvidenceVersionMismatch,
    InvalidOwnerBinding,
    RuntimeGenerationMismatch,
    ControllerOwnerMismatch,
    EnteredSubsceneMismatch,
    AuthoritativeSnapshotMismatch,
    PartyEvidenceUnavailable,
    OwnedCodeEvidenceUnavailable,
    ResearchEvidenceUnavailable,
    NativeMechanicsUnavailable,
    VisibleMapUnavailable,
    ResearchTargetConfigurationUnknown,
    ResearchCompletionUnknown,
    RouteVectorInputUnavailable,
    RouteVectorUnknown,
    NativeBattleRouteSafetyUnknown,
    AmbiguousCandidateIdentity,
    CandidateIdentityInvalid,
    MechanismValueUnavailable,
    ErosionHorizonUnavailable,
    ResearchTargetUnavailable,
    ResearchFamilyRetentionUnavailable,
    CrestEvidenceUnavailable,
    CodeMutationValueUnavailable,
    StrictImprovementUnavailable,
    MasterDataUnavailable,
    InventoryEvidenceUnavailable,
    TransactionEvidenceUnavailable,
    RouteSafetyContextUnavailable,
    OptionEvidenceUnavailable,
    RecoveryBranchSafetyUnavailable,
    ConfigurationUnknown,
    TriggerEvidenceUnavailable,
    BuffStrategyEvidenceUnavailable,
    ConfigurationEvidenceUnavailable = ConfigurationUnknown,
    TriggerUnknown = TriggerEvidenceUnavailable,
    BuffStrategyUnknown = BuffStrategyEvidenceUnavailable,
}

internal static class NetherStrategyUnknownReasonCodes
{
    public static NetherStrategyUnknownReasonCode FromDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
            return NetherStrategyUnknownReasonCode.UnknownEvidence;

        if (detail.Contains("package-unavailable", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("snapshot-unavailable", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.EvidencePackageUnavailable;
        }
        if (detail.Contains("version", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.EvidenceVersionMismatch;
        if (detail.Contains("owner-binding", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.InvalidOwnerBinding;
        if (detail.Contains("runtime-generation", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.RuntimeGenerationMismatch;
        if (detail.Contains("controller-owner", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.ControllerOwnerMismatch;
        if (detail.Contains("entered-subscene", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.EnteredSubsceneMismatch;
        if (detail.Contains("snapshot", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.AuthoritativeSnapshotMismatch;
        if (detail.Contains("visible-map", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.VisibleMapUnavailable;
        if (detail.Contains("buff-strategy", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("unknown-buff-strategy", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("native-buff-trigger", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.BuffStrategyEvidenceUnavailable;
        }
        if (detail.Contains("trigger", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("situation", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.TriggerEvidenceUnavailable;
        }
        if (detail.Contains("configuration", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("invalid-run-boundary-settings", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("invalid-max-depth", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("invalid-safety-limits", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("invalid-soft-limit", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("negative-lock-reward", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("invalid-code-transform-strategy-mode", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.ConfigurationUnknown;
        }
        if (detail.Contains("transaction", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("commitment", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("reconcile", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.TransactionEvidenceUnavailable;
        }
        if (detail.Contains("inventory", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("shop-", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("shop-content", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("shop-row", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("item-row", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.InventoryEvidenceUnavailable;
        }
        if (detail.Contains("party", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("active-hp", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.PartyEvidenceUnavailable;
        if (detail.Contains("recovery", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.RecoveryBranchSafetyUnavailable;
        if (detail.Contains("owned-code", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.OwnedCodeEvidenceUnavailable;
        if (detail.Contains("research-completion", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("settlement", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.ResearchCompletionUnknown;
        }
        if (detail.Contains("research", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.ResearchEvidenceUnavailable;
        if (detail.Contains("native-mechanic", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.NativeMechanicsUnavailable;
        if (detail.Contains("event-part", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("floor-master", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("master-data", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("master-row", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("battle-row", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("floor-bounds", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.MasterDataUnavailable;
        }
        if (detail.Contains("mechanism", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.MechanismValueUnavailable;
        if (detail.Contains("horizon", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.ErosionHorizonUnavailable;
        if (detail.Contains("battle-route", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.NativeBattleRouteSafetyUnknown;
        if (detail.Contains("route-vector", StringComparison.OrdinalIgnoreCase))
            return NetherStrategyUnknownReasonCode.RouteVectorUnknown;
        if (detail.Contains("route", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("horizon", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("context", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.RouteSafetyContextUnavailable;
        }
        if (detail.Contains("option", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("event-effect", StringComparison.OrdinalIgnoreCase))
        {
            return NetherStrategyUnknownReasonCode.OptionEvidenceUnavailable;
        }
        return NetherStrategyUnknownReasonCode.UnknownEvidence;
    }
}

internal enum NetherResearchTargetState
{
    NotApplicable = 0,
    Active,
    Complete,
    Unknown,
}

/// <summary>Auditable strategy intent and target resolution attached to one evidence package.</summary>
internal sealed record NetherStrategyEvidenceAudit
{
    public int EvidenceVersion { get; init; } = NetherStrategyEvidenceContract.CurrentVersion;
    public NetherStrategyMode Mode { get; init; } = NetherStrategyMode.Equipment;
    public NetherCodeFamily PrimaryResearchFamily { get; init; } = NetherCodeFamily.Unknown;
    public NetherCodeFamily SecondaryResearchFamily { get; init; } = NetherCodeFamily.Unknown;
    public NetherCodeFamily ActiveResearchFamily { get; init; } = NetherCodeFamily.Unknown;
    public NetherResearchTargetState ResearchTargetState { get; init; } =
        NetherResearchTargetState.NotApplicable;
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public string UnknownReason { get; init; } = string.Empty;
    public bool PartyEvidenceKnown { get; init; }
    public string PartyEvidenceDetail { get; init; } = "party-evidence-audit-unavailable";
    public bool NativeMechanicsEvidenceKnown { get; init; }
    public string NativeMechanicsEvidenceDetail { get; init; } =
        "native-mechanics-evidence-audit-unavailable";
    public bool VisibleMapEvidenceKnown { get; init; }
    public string VisibleMapEvidenceDetail { get; init; } =
        "visible-map-evidence-audit-unavailable";
    public long OwnerGeneration { get; init; }
    public long EnteredSubsceneGeneration { get; init; }
    public NetherSnapshotFingerprint SnapshotFingerprint { get; init; }

}

/// <summary>
/// Stable, bounded projection of strategy identity for detailed decision/route audit records.
/// The controller may have no accepted package during a recovered-parent probe; in that case the
/// snapshot identity remains observable while the package-owned fields are explicitly unknown.
/// </summary>

internal enum NetherRouteCandidateHardGate
{
    None = 0,
    TargetDepth,
    Locked,
    TerminalReachability,
    NativeNodeSemantics,
    HardSafety,
    HpSafety,
    TerminalErosion,
    VisibleHorizon,
    VisibleSemanticVector,
    ResearchCompletion,
}

internal enum NetherRouteSemanticTier
{
    None = 0,
    ImmediateTerminalBoss,
    RedRankFiveTreasure,
    GoldObjective,
    GoldRankFiveTreasure,
    UncolouredRankFiveTreasure,
    EventBoss,
    Elite,
    DirectCodeOffer,
    NormalBattle,
    OrdinaryEventReward,
    Recovery,
    IneligibleShop,
    OtherTreasure,
}


internal enum NetherCodeCandidateHardGate
{
    None = 0,
    CandidateIdentity,
    AmbiguousCandidateIdentity,
    NativeMechanics,
    MechanismValue,
    RiskRule,
    ErosionHorizon,
    ResearchTarget,
    ResearchFamilyRetention,
    CrestCompatibility,
}

internal enum NetherCodeDecisionTier
{
    None = 0,
    RetainedPortfolioStrictImprovement,
    ResearchTargetProgression,
    ResearchCapacityReplacement,
    ResearchStrictCombatSwap,
    ThresholdRepair,
    MonthlyCodeCollection,
}

internal readonly record struct NetherCodeCandidateAudit(
    long CodeId,
    NetherCodeCandidateHardGate FirstFailingHardGate,
    string Detail
)
{
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public NetherCodeDecisionTier SelectionTier { get; init; }
    public bool IsEligible => FirstFailingHardGate == NetherCodeCandidateHardGate.None;
}
