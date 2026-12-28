#nullable enable

using System;
using System.Collections.Generic;

namespace AutoNether.Services;

/// <summary>
/// The complete read-only runtime inputs consumed by production route planning.  Individual
/// entries remain nullable/unknown so a missing master or runtime observation cannot be
/// converted to the old permissive <c>current &lt; 100</c> / <c>HP &gt; 0</c> maps.
/// </summary>
internal sealed record NetherRuntimeRouteSafetyData
{
    public IReadOnlyDictionary<long, NetherFloorMasterBounds> FloorBoundsByFloorId { get; init; } =
        new Dictionary<long, NetherFloorMasterBounds>();
    public NetherActivePartyHpSafety ActivePartyHp { get; init; } = new(
        IsKnown: false,
        MinimumHpPermille: null,
        Detail: "missing-active-party-hp"
    );
    public NetherActiveCodeErosionProjection ActiveCodeErosion { get; init; } = new()
    {
        ErosionProjectionKnown = false,
        CodeHash = "nether-codes:unknown",
        Detail = "missing-active-code-erosion-projection",
    };
    /// <summary>
    /// Exact route-owned procurement commitments carried from the prior authoritative capture.
    /// Native Event rows do not expose these hidden branch budgets; an absent entry means no
    /// repository-owned commitment, never a guessed minimum.
    /// </summary>
    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> EventProcurementCommitments { get; init; } =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    /// <summary>Identity of the route branch that produced <see cref="EventProcurementCommitments"/>.</summary>
    public NetherRouteBranchIdentity? RouteIdentity { get; init; }
    /// <summary>
    /// Exact visible branch rows captured by the same FloorSelection owner.  Procurement
    /// generation may use only known Shop/Treasure rows from this package; absent or
    /// non-materialized inventory remains an unknown source.
    /// </summary>
    public NetherStrategyVisibleMapEvidence? VisibleMap { get; init; }
    /// <summary>
    /// Exact operational Research priority from the accepted strategy package. Null is retained
    /// when no package can be correlated; when only the future native settlement result is missing,
    /// the objective resolver supplies conservative incomplete-family priority instead.
    /// </summary>
    public bool? ResearchIncomplete { get; init; }
    /// <summary>
    /// Complete Recovery transform eligibility captured by Controller from the held-code policy
    /// seam. It is copied into each branch proof before that proof is rebound to native capture.
    /// </summary>
    public NetherCodeTransformEligibilityEvidence? RecoveryTransformEligibility { get; init; }
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// One production route decision and the exact pre-mutation battle evidence created for each
/// safe combat candidate.  The Controller stores the selected payload in the pending floor
/// action before invoking native selection.
/// </summary>
internal sealed record NetherProductionRouteSafetyPlan
{
    public NetherRoutePlan Route { get; init; } = new();
    public NetherRouteSafetyContext Context { get; init; } = new();
    public IReadOnlyDictionary<long, NetherBattleProjectionPayload> BattleProjectionByFloorId { get; init; } =
        new Dictionary<long, NetherBattleProjectionPayload>();
    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        EventProcurementCommitments { get; init; } =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    public NetherRouteBranchIdentity? RouteIdentity { get; init; }
    public NetherRankFiveKeyProcurementDecision RankFiveKeyProcurement { get; init; } =
        NetherRankFiveKeyProcurementDecision.Unknown("rank-five-procurement-not-evaluated");
    public NetherRuntimeInteractivePreEntryInputsResult? EffectiveInteractivePreEntry { get; init; }
    /// <summary>
    /// Exact Recovery option proofs for the immediately selected route entry. The bridge scopes
    /// them by runtime node; every later Recovery is re-evaluated after the selected mutation.
    /// </summary>
    public IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> RecoveryBranchSafetyByPartId { get; init; } =
        new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
    public NetherCodeTransformEligibilityEvidence? RecoveryTransformEligibility { get; init; }
}
