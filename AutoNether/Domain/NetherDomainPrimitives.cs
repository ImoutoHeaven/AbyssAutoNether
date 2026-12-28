#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal sealed record NetherCodeCandidate(long CodeId, NetherCodeFamily Family, int AbilityLevel)
{
    public bool IsKnown { get; init; } = true;
    public bool EffectSemanticsKnown { get; init; } = true;
    public NetherCodeCategory Category { get; init; }
    public int Rarity { get; init; }
    /// <summary>Static MNetherCodes.power; a deterministic reference, not proven party DPS.</summary>
    public int Power { get; init; }
    public NetherCodeMasterEffectType MasterEffectType { get; init; }
    public long EffectParameter1 { get; init; }
    public long EffectParameter2 { get; init; }
    public long EffectParameter3 { get; init; }
    public long AbilityAssetId { get; init; }
    public bool PartyCoverageKnown { get; init; }
    public int PartyCoverage { get; init; }
    public bool IsHappening { get; init; }
    public int MaxLevel { get; init; } = 1;
}

internal sealed record NetherCodePortfolio
{
    public IReadOnlyList<NetherCodeState> CurrentCodes { get; init; } = Array.Empty<NetherCodeState>();
    public int Capacity { get; init; }
    public int ReloadCount { get; init; }
    /// <summary>
    /// Monotonic decision epoch for the currently registered native Code Offer. Epoch zero is the
    /// original offer; a successful native reroll advances the same popup to epoch one.
    /// </summary>
    public long DecisionEpoch { get; init; }
    public bool IsMasterComplete { get; init; }
    public NetherCombatLane? LockedLane { get; init; }
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Nether1;
    public bool IsPendingHappeningOffer { get; init; }
}

/// <summary>
/// Exact position-set domain of the native CharacterPartyPositionFlag [Flags] enum.
/// </summary>
[Flags]
internal enum NetherCodeTargetRow
{
    None = 0,
    Forward = (int)NetherPartyPositionFlags.Forward,
    Back = (int)NetherPartyPositionFlags.Back,
    ForwardAndBack = Forward | Back,
    Assist = (int)NetherPartyPositionFlags.Assist,
    ForwardAndAssist = Forward | Assist,
    BackAndAssist = Back | Assist,
    All = Forward | Back | Assist,
}

internal static class NetherCodeTargetRowRules
{
    private const int KnownPositionMask = (int)NetherCodeTargetRow.All;

    public static bool TryMapNativeFlags(int rawFlags, out NetherCodeTargetRow row)
    {
        int normalized = rawFlags == -1 ? KnownPositionMask : rawFlags;
        NetherCodeTargetRow candidate = (NetherCodeTargetRow)normalized;
        if (!IsKnown(candidate))
        {
            row = NetherCodeTargetRow.None;
            return false;
        }

        row = candidate;
        return true;
    }

    public static bool IsKnown(NetherCodeTargetRow row)
    {
        int raw = (int)row;
        return raw > 0 && (raw & ~KnownPositionMask) == 0;
    }

    public static bool Matches(
        NetherCodeTargetRow row,
        NetherPartyPosition position
    )
    {
        NetherCodeTargetRow positionFlag = position switch
        {
            NetherPartyPosition.Forward => NetherCodeTargetRow.Forward,
            NetherPartyPosition.Back => NetherCodeTargetRow.Back,
            NetherPartyPosition.Assist => NetherCodeTargetRow.Assist,
            _ => NetherCodeTargetRow.None,
        };
        return IsKnown(row)
            && positionFlag != NetherCodeTargetRow.None
            && (row & positionFlag) == positionFlag;
    }
}

internal enum NetherPartyPosition
{
    Unknown = 0,
    Forward = 1,
    Back = 2,
    Assist = 3,
}

internal enum NetherCrestIdentity
{
    Unknown = 0,
    General = 1,
    Passion = 2,
    Impact = 3,
}

internal enum NetherRuntimePopupKind
{
    None,
    CodeOffer,
    Event,
    Recovery,
    Treasure,
    Shop,
    Continue,
    ReturnItems,
    /// <summary>AbyssCodeListPopupType.Change created by a native target_type=7 event.</summary>
    CodeTransform,
    /// <summary>Standalone AbyssCodeListPopupType.Replace opened at capacity outside CodeOffer.</summary>
    CodeOverflowReplace,
    /// <summary>NetherErosionCautionPopup handled strictly via its cancel callback.</summary>
    ErosionCaution,
}

/// <summary>
/// A fully mapped native popup.  The bridge returns a failure rather than placing guessed data
/// here; policy code can therefore remain purely deterministic and fail closed.
/// </summary>
internal sealed record NetherRuntimePopupContext
{
    public NetherRuntimePopupKind Kind { get; init; }
    /// <summary>
    /// Runtime-controller generation which registered this popup.  OwnerGeneration identifies
    /// the logical native action; RuntimeGeneration prevents a registration from surviving a
    /// controller/scene replacement with the same logical owner.
    /// </summary>
    public long RuntimeGeneration { get; init; }
    /// <summary>
    /// A popup may be consumed only by the native parent action which created it.  The bridge
    /// stamps this immutable ownership tuple at registration time; a later floor click or an
    /// out-of-order close can therefore never replay a stale Wait popup.
    /// </summary>
    public NetherActionKind OwnerAction { get; init; }
    public long OwnerGeneration { get; init; }
    public long Sequence { get; init; }
    /// <summary>
    /// True only when the bridge has correlated this otherwise ownerless popup with an exact
    /// floor-event sequence task from the current FloorSelection controller/runtime generation.
    /// This lets a native multi-stage event remain actionable when the server has already
    /// returned to Play, without relaxing fail-closed handling for arbitrary foreground popups.
    /// </summary>
    public bool HasRecoveredFloorEventTaskEvidence { get; init; }
    /// <summary>
    /// A CodeOffer can remain the same live native popup while its exact RerollAsync task
    /// rebuilds the server-provided candidates.  The bridge advances this only after that task
    /// and a fresh authoritative candidate read both succeed; it is never a visual-frame
    /// counter.  All other popup kinds remain at epoch zero.
    /// </summary>
    public long DecisionEpoch { get; init; }
    /// <summary>
    /// Playable character used to present the native Event popup. It is not submitted by
    /// NetherUpdateEventRequestEntity and therefore must not be used as the HP effect scope.
    /// Recovery and Treasure do not carry this presentation argument and retain zero.
    /// </summary>
    public long TargetCharacterId { get; init; }
    /// <summary>Exact rendered floor/node identity correlated with the Event popup.</summary>
    public long FloorId { get; init; }
    public long NodeId { get; init; }
    /// <summary>
    /// Node the route committed to enter immediately before this popup opened. The native
    /// Event/Recovery/Treasure controllers keep only their MNetherFloorEvents row, and one such row
    /// is legitimately shared by several map nodes, so the (event, part, option) key alone cannot
    /// identify which captured floor this popup belongs to. This is that missing identity; zero
    /// leaves the legacy key-only join in place.
    /// </summary>
    public long RouteOwnedNodeId { get; init; }
    /// <summary>
    /// Exact pre-Battle Recovery continuation proofs keyed by EventPartId, carried from the same
    /// route decision that produced <see cref="RequireCompleteRecoveryBranchSafety"/>. Without
    /// these the complete Recovery policy has nothing to evaluate and can only fail closed.
    /// </summary>
    public IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> RecoveryBranchSafetyByPartId { get; init; } =
        new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
    public int RawFloorType { get; init; }
    /// <summary>Exact non-zero incoming code ID for standalone <see cref="NetherRuntimePopupKind.CodeOverflowReplace"/>.</summary>
    public long OverflowAfterCodeId { get; init; }
    /// <summary>Exact owned code ID selected to remove for standalone <see cref="NetherRuntimePopupKind.CodeOverflowReplace"/>.</summary>
    public long OverflowReplaceCodeId { get; init; }
    /// <summary>Optional native allow-list returned by <c>CanSelectAsReplaceRemoveTarget</c>.</summary>
    public IReadOnlySet<long>? RemovableReplaceCodeIds { get; init; }
    public IReadOnlyList<NetherEventOption> Options { get; init; } = Array.Empty<NetherEventOption>();
    public IReadOnlyList<NetherShopContent> ShopContents { get; init; } = Array.Empty<NetherShopContent>();
    /// <summary>Optional exact sequential key-then-bag commitment for the current Shop popup.</summary>
    public NetherShopProcurementCommitment? ShopProcurementCommitment { get; init; }
    /// <summary>Exact selected-branch rank-five procurement decision carried into popup policy.</summary>
    public NetherRankFiveKeyProcurementDecision? RankFiveKeyProcurement { get; init; }
    /// <summary>
    /// Production captures must not score a Recovery popup without complete branch proof. This is
    /// scoped to a native row that owns one of <see cref="RecoveryBranchSafetyByPartId"/>; a row
    /// the route deferred past an unsettled Battle keeps option-local scoring.
    /// </summary>
    public bool RequireCompleteRecoveryBranchSafety { get; init; }
    /// <summary>
    /// Optional route commitment captured before the native popup was opened. A live popup must
    /// match this identity before any option payment is dispatched.
    /// </summary>
    public NetherEventCommitment? ExpectedEventCommitment { get; init; }
    /// <summary>
    /// Route/pre-entry commitments keyed by the complete Event/part/floor/node/option identity.
    /// A popup can expose several exact options, while only the option chosen before entry has a
    /// committed projected state.
    /// </summary>
    public IReadOnlyDictionary<NetherEventCommitmentKey, NetherEventCommitment> ExpectedEventCommitments { get; init; } =
        new Dictionary<NetherEventCommitmentKey, NetherEventCommitment>();
    /// <summary>Exact mode/wallet facts used for Event reward ordering when available.</summary>
    public NetherEventStrategyEvidence? EventStrategyEvidence { get; init; }
    /// <summary>
    /// Exact removal committed by the preceding accepted Recovery option. The native Change popup
    /// itself exposes only the owned Code list and cannot reconstruct Rest/Purification value.
    /// </summary>
    public NetherCodeTransformCommitment? CodeTransformCommitment { get; init; }
    /// <summary>
    /// Pre-click erosion captured before <c>/nether/floor/select</c> opened this owned popup.
    /// Allows popup dispatch and commitment binding to share identical Nether2 floor-entry
    /// disambiguation for client-active optional category erosion skills.
    /// </summary>
    public int? PreFloorErosionPoint { get; init; }
}

internal enum NetherRuntimePopupResultKind
{
    Invalid,
    Success,
    Pending,
    NativeContinuation,
    Failure,
}

internal readonly record struct NetherRuntimePopupResult
{
    private NetherRuntimePopupResult(
        NetherRuntimePopupResultKind kind,
        NetherRuntimePopupContext? popup,
        string detail
    )
    {
        Kind = kind;
        Popup = popup;
        Detail = detail ?? string.Empty;
    }

    public NetherRuntimePopupResultKind Kind { get; }
    public NetherRuntimePopupContext? Popup { get; }
    public string Detail { get; }

    public bool IsSuccess => Kind == NetherRuntimePopupResultKind.Success && Popup != null;

    public bool IsPending => Kind == NetherRuntimePopupResultKind.Pending && Popup != null;

    /// <summary>
    /// A live owned popup that belongs to an already-dispatched native async continuation.  It
    /// must not be dispatched as a new policy decision and must not block polling that parent.
    /// </summary>
    public bool IsNativeContinuation =>
        Kind == NetherRuntimePopupResultKind.NativeContinuation && Popup != null;

    public bool IsDefinitelyAbsent => Kind == NetherRuntimePopupResultKind.Failure
        && Popup == null
        && Detail == "missing-active-native-popup";

    public static NetherRuntimePopupResult Success(NetherRuntimePopupContext popup) =>
        new(NetherRuntimePopupResultKind.Success, popup, string.Empty);

    public static NetherRuntimePopupResult Failure(string detail) =>
        new(NetherRuntimePopupResultKind.Failure, null, detail ?? string.Empty);

    /// <summary>
    /// An exact native owner exists and is either waiting for its popup controller to register
    /// (sequence zero) or for that registered controller to finish asynchronous initialization
    /// (positive sequence). Callers preserve the owner and wait within a bounded identity gate;
    /// this is neither a generic "popup absent" result nor a permanent binding failure.
    /// </summary>
    public static NetherRuntimePopupResult Pending(NetherRuntimePopupContext popup, string detail) =>
        new(NetherRuntimePopupResultKind.Pending, popup, detail ?? string.Empty);

    public static NetherRuntimePopupResult NativeContinuation(
        NetherRuntimePopupContext popup,
        string detail
    ) => new(NetherRuntimePopupResultKind.NativeContinuation, popup, detail ?? string.Empty);
}

internal enum NetherEventBattleTier
{
    Unknown = 0,
    NormalBattle = 1,
    MiniBoss = 2,
    Boss = 3,
}

internal sealed record NetherEventBattleEvidence(
    long BattleId,
    long BattleStageId,
    int BattleType,
    int CodeDropRatio,
    NetherEventBattleTier SemanticTier
)
{
    public long MapFloorMasterId { get; init; }

    public bool IsKnown => BattleId > 0
        && MapFloorMasterId > 0
        && BattleStageId > 0
        && BattleType >= 0
        && CodeDropRatio >= 0
        && SemanticTier != NetherEventBattleTier.Unknown;

    public bool MatchesEventEffectParameter(int effectAmount) =>
        effectAmount > 0
        && MapFloorMasterId > 0
        && MapFloorMasterId == effectAmount;

    public string UnknownReason { get; init; } = string.Empty;

    public static NetherEventBattleEvidence Unknown(
        long battleId,
        string reason
    ) => new(battleId, 0, 0, 0, NetherEventBattleTier.Unknown)
    {
        UnknownReason = string.IsNullOrWhiteSpace(reason)
            ? "event-battle-evidence-unavailable"
            : reason,
    };
}

internal sealed record NetherEventRewardEvidence(
    long ContentId,
    long ItemId,
    int ItemType,
    NetherRewardRarity Rarity,
    int Amount
)
{
    public bool IsKnown => ContentId > 0
        && ItemId > 0
        && ItemType >= 0
        && NetherDomainPredicates.IsKnownRewardRarity(Rarity)
        && Amount >= 0;

    public string UnknownReason { get; init; } = string.Empty;
}

internal readonly record struct NetherEventCommitmentKey(
    long EventId,
    long EventPartId,
    long FloorId,
    long NodeId,
    int OptionNumber
);

/// <summary>
/// Exact branch-local procurement state supplied by route/pre-entry evidence. A zero value means
/// that no budget is committed for the option; it is never derived from a displayed reward or a
/// speculative future node.
/// </summary>
internal readonly record struct NetherEventProcurementBudget(
    int GoldMinimum,
    int KeyMinimum
)
{
    public bool IsValid => GoldMinimum >= 0 && KeyMinimum >= 0;
}

/// <summary>
/// Immutable route-facing identity.  The native request still submits floor/option coordinates;
/// this record proves which server master rows were used before that request was allowed.
/// </summary>
internal sealed record NetherEventCommitment(
    long EventId,
    long EventPartId,
    int OptionNumber,
    IReadOnlyList<NetherEffect> Effects,
    int ProjectedErosion,
    int HpDelta
)
{
    /// <summary>Exact rendered floor master identity captured before the native update.</summary>
    public long FloorId { get; init; }
    /// <summary>Exact rendered floor/node coordinate captured before the native update.</summary>
    public long NodeId { get; init; }
    public NetherEventBattleEvidence? Battle { get; init; }
    public NetherEventRewardEvidence? Reward { get; init; }
    public int? ProjectedNetherGold { get; init; }
    public int? ProjectedTreasureKeys { get; init; }
    public int CommittedGoldMinimum { get; init; }
    public int CommittedKeyMinimum { get; init; }
    public NetherInteractivePartialDeathEligibility? PartialDeathEligibility { get; init; }
    public bool AllowsPartialActiveDeaths { get; init; }
    public NetherRankFiveKeyProcurementCommitment? RankFiveKeyProcurementCommitment { get; init; }
    public NetherRankFiveTreasureIdentity? RankFiveTreasureObjective { get; init; }
    public int? AlternateProjectedErosion { get; init; }
    public bool IsValid => EventId > 0
        && EventPartId > 0
        && FloorId > 0
        && NodeId > 0
        && OptionNumber > 0
        && Effects != null
        && Effects.Count is >= 1 and <= 4
        && Effects.All(effect => effect != null
            && effect.Known
            && effect.ContentKnown
            && effect.Kind != NetherEffectKind.Unknown)
        && Effects
            .Where(effect => effect.Kind == NetherEffectKind.Battle)
            .All(effect => Battle != null && Battle.IsKnown)
        && Effects
            .Where(effect => effect.Kind == NetherEffectKind.Item)
            .All(effect => Reward != null && Reward.IsKnown)
        && ProjectedNetherGold.HasValue
        && ProjectedTreasureKeys.HasValue
        && CommittedGoldMinimum >= 0
        && CommittedKeyMinimum >= 0
        && (!AllowsPartialActiveDeaths
            || PartialDeathEligibility?.IsKnown == true)
        && (RankFiveKeyProcurementCommitment == null || RankFiveKeyProcurementCommitment.IsValid)
        && (RankFiveTreasureObjective == null || RankFiveTreasureObjective.Value.IsValid)
        && (PartialDeathEligibility == null
            || PartialDeathEligibility.IsKnown
                && PartialDeathEligibility.EventId == EventId
                && PartialDeathEligibility.EventPartId == EventPartId
                && PartialDeathEligibility.ObjectiveNodeId == NodeId)
        && (!AlternateProjectedErosion.HasValue || AlternateProjectedErosion.Value >= 0);

    public bool Matches(NetherEventOption option) => option != null
        && option.OptionNumber == OptionNumber
        && option.EventId == EventId
        && option.EventPartId == EventPartId
        && option.FloorId == FloorId
        && option.NodeId == NodeId
        && option.ProjectedErosion == ProjectedErosion
        && option.AlternateProjectedErosion == AlternateProjectedErosion
        && option.ProjectedHpDelta == HpDelta
        && option.ProjectedNetherGold == ProjectedNetherGold
        && option.ProjectedTreasureKeys == ProjectedTreasureKeys
        && option.CommittedGoldMinimum == CommittedGoldMinimum
        && option.CommittedKeyMinimum == CommittedKeyMinimum
        && option.AllowsPartialActiveDeaths == AllowsPartialActiveDeaths
        && Equals(RankFiveKeyProcurementCommitment, option.RankFiveKeyProcurementCommitment)
        && RankFiveTreasureObjective == option.RankFiveTreasureObjective
        && PartialDeathMatches(PartialDeathEligibility, option.PartialDeathEligibility)
        && NetherDomainPredicates.EffectFingerprintsEqual(Effects, option.Effects)
        && EvidenceMatches(
            Battle,
            option.BattleEvidence ?? option.Effects
                .Select(effect => effect.BattleEvidence)
                .FirstOrDefault(value => value != null)
        )
        && EvidenceMatches(
            Reward,
            option.RewardEvidence ?? option.Effects
                .Select(effect => effect.RewardEvidence)
                .FirstOrDefault(value => value != null)
        );

    public bool Matches(
        NetherEventOption option,
        int projectedErosion,
        int hpDelta,
        NetherEventBattleEvidence? battle,
        NetherEventRewardEvidence? reward,
        int? projectedNetherGold = null,
        int? projectedTreasureKeys = null,
        int? alternateProjectedErosion = null
    ) => Matches(option with
        {
            ProjectedErosion = projectedErosion,
            AlternateProjectedErosion = alternateProjectedErosion,
            ProjectedHpDelta = hpDelta,
            ProjectedNetherGold = projectedNetherGold,
            ProjectedTreasureKeys = projectedTreasureKeys,
        })
        && EvidenceMatches(Battle, battle)
        && EvidenceMatches(Reward, reward);

    public bool Matches(NetherEventCommitment other) => other != null
        && EventId == other.EventId
        && EventPartId == other.EventPartId
        && FloorId == other.FloorId
        && NodeId == other.NodeId
        && OptionNumber == other.OptionNumber
        && ProjectedErosion == other.ProjectedErosion
        && AlternateProjectedErosion == other.AlternateProjectedErosion
        && HpDelta == other.HpDelta
        && ProjectedNetherGold == other.ProjectedNetherGold
        && ProjectedTreasureKeys == other.ProjectedTreasureKeys
        && CommittedGoldMinimum == other.CommittedGoldMinimum
        && CommittedKeyMinimum == other.CommittedKeyMinimum
        && AllowsPartialActiveDeaths == other.AllowsPartialActiveDeaths
        && Equals(RankFiveKeyProcurementCommitment, other.RankFiveKeyProcurementCommitment)
        && RankFiveTreasureObjective == other.RankFiveTreasureObjective
        && NetherDomainPredicates.EffectFingerprintsEqual(Effects, other.Effects)
        && EvidenceMatches(Battle, other.Battle)
        && EvidenceMatches(Reward, other.Reward)
        && PartialDeathMatches(PartialDeathEligibility, other.PartialDeathEligibility);

    private static bool EvidenceMatches(
        NetherEventBattleEvidence? expected,
        NetherEventBattleEvidence? actual
    ) => expected == null && actual == null
        || expected != null
            && actual != null
            && expected.BattleId == actual.BattleId
            && expected.BattleStageId == actual.BattleStageId
            && expected.BattleType == actual.BattleType
            && expected.CodeDropRatio == actual.CodeDropRatio
            && expected.SemanticTier == actual.SemanticTier
            && expected.UnknownReason == actual.UnknownReason
            && expected.MapFloorMasterId == actual.MapFloorMasterId;

    private static bool EvidenceMatches(
        NetherEventRewardEvidence? expected,
        NetherEventRewardEvidence? actual
    ) => expected == null && actual == null
        || expected != null
            && actual != null
            && expected.ContentId == actual.ContentId
            && expected.ItemId == actual.ItemId
            && expected.ItemType == actual.ItemType
            && expected.Rarity == actual.Rarity
            && expected.Amount == actual.Amount
            && expected.UnknownReason == actual.UnknownReason;

    private static bool PartialDeathMatches(
        NetherInteractivePartialDeathEligibility? expected,
        NetherInteractivePartialDeathEligibility? actual
    ) => expected == null && actual == null
        || expected != null
            && actual != null
            && expected.Kind == actual.Kind
            && expected.EventId == actual.EventId
            && expected.EventPartId == actual.EventPartId
            && expected.ObjectiveNodeId == actual.ObjectiveNodeId
            && expected.IsKnown == actual.IsKnown
            && expected.ObjectiveReachable == actual.ObjectiveReachable
            && expected.ExactTreasureRank == actual.ExactTreasureRank
            && expected.IsOnlyTerminalReachingRoute == actual.IsOnlyTerminalReachingRoute
            && expected.NoBetterAffordableCurrencyKeySource == actual.NoBetterAffordableCurrencyKeySource
            && expected.UnknownReason == actual.UnknownReason;
}

/// <summary>
/// Mode facts already justified by route/strategy evidence.  Unknown fields never create a
/// reward preference; callers may still use the legacy local safety ordering when no mode package
/// is available.
/// </summary>
internal sealed record NetherEventStrategyEvidence
{
    public bool IsKnown { get; init; }
    public NetherStrategyMode Mode { get; init; }
    public bool ResearchIncomplete { get; init; }
    public bool HasRankFiveTreasureObjective { get; init; }
    public bool HasRouteEvidence { get; init; }
    public bool HasResourceEvidence { get; init; }
    public bool HasSemanticEvidence { get; init; }
    public bool HasPartialDeathEvidence { get; init; }
    public bool AllowsPartialActiveDeaths { get; init; }
    public string UnknownReason { get; init; } = string.Empty;

    public bool IsUsableFor(NetherStrategyMode requestedMode) =>
        IsKnown
        && Mode == requestedMode
        && (requestedMode != NetherStrategyMode.Research
            || HasRouteEvidence && HasResourceEvidence && HasSemanticEvidence);
}

internal enum NetherRecoveryBranchKind
{
    Unknown = 0,
    Rest,
    Purification,
    Transform,
}

/// <summary>
/// Exact proof for one Recovery option's complete visible continuation. The native Recovery
/// popup supplies only the local action; route policy may use this record only after the complete
/// next visible branch has been captured. An absent or invalid deterministic-branch proof is
/// fail-closed. An invalid Transform proof remains option-local until Transform is the only
/// remaining possible safe exit.
/// </summary>
internal sealed record NetherRecoveryBranchSafetyEvidence
{
    public long NodeId { get; init; }
    public NetherRecoveryBranchKind BranchKind { get; init; }
    public bool IsKnown { get; init; }
    public bool IsCompleteVisibleBranch { get; init; }
    public bool IsNextVisibleBranchSafe { get; init; }
    public string UnknownReason { get; init; } = string.Empty;
    /// <summary>
    /// Exact held-Code transform eligibility captured with the same Recovery branch. It is
    /// carried through route binding so the complete popup cannot reconstruct transform safety
    /// from a later child popup or from a display-only Code list.
    /// </summary>
    public NetherCodeTransformEligibilityEvidence? TransformEligibility { get; init; }

    public bool IsAuthoritative => IsKnown
        && IsCompleteVisibleBranch
        && BranchKind != NetherRecoveryBranchKind.Unknown;
}

internal sealed record NetherEventOption(int OptionNumber, IReadOnlyList<NetherEffect> Effects)
{
    public long EventId { get; init; }
    public long EventPartId { get; init; }
    public long FloorId { get; init; }
    public long NodeId { get; init; }
    public int? ProjectedErosion { get; init; }
    public int? AlternateProjectedErosion { get; init; }
    public int? ProjectedHpDelta { get; init; }
    public int? ProjectedNetherGold { get; init; }
    public int? ProjectedTreasureKeys { get; init; }
    public NetherInteractivePartialDeathEligibility? PartialDeathEligibility { get; init; }
    public bool RequiresExactBinding { get; init; }
    public string UnknownReason { get; init; } = string.Empty;
    public bool HasRouteSafetyEvidence { get; init; }
    public bool RouteSafetyAllowed { get; init; } = true;
    public string RouteSafetyUnknownReason { get; init; } = string.Empty;
    public int CommittedGoldMinimum { get; init; }
    public int CommittedKeyMinimum { get; init; }
    public int ConditionType { get; init; }
    public long ConditionParameter { get; init; }
    public bool IsMandatoryRankFiveKeyObjective { get; init; }
    public NetherEventBattleEvidence? BattleEvidence { get; init; }
    public NetherEventRewardEvidence? RewardEvidence { get; init; }
    public bool AllowsPartialActiveDeaths { get; init; }
    /// <summary>
    /// Exact per-option route/resource/semantic facts. An unknown sibling must not poison another
    /// option from the same native popup.
    /// </summary>
    public NetherEventStrategyEvidence? StrategyEvidence { get; init; }
    public NetherRecoveryBranchSafetyEvidence? RecoveryBranchSafety { get; init; }
    public NetherRankFiveKeyProcurementCommitment? RankFiveKeyProcurementCommitment { get; init; }
    public NetherRankFiveTreasureIdentity? RankFiveTreasureObjective { get; init; }
}

internal enum NetherEventDecisionKind
{
    Select,
    Pause,
}

internal enum NetherEventOptionHardGate
{
    None = 0,
    CandidateIdentity,
    Binding,
    NativeMasterData,
    NativeEffect,
    RouteSafety,
    BattleRouteSafety,
    Resource,
    HpSafety,
    ErosionSafety,
    Procurement,
    RecoveryBranchSafety,
    TreasurePaymentShape,
    Configuration,
    RecoveryTransformPolicy,
}

internal enum NetherEventOptionSelectionTier
{
    None = 0,
    Recovery,
    RecoveryTransform,
    TreasureKey,
    TreasureHpPayment,
    BossBattle,
    MiniBossBattle,
    NormalBattle,
    RedRankFiveReward,
    GoldRankFiveReward,
    Reward,
    DirectCodeOffer,
    Gold,
    NeutralSafeOption,
}

/// <summary>
/// One immutable record for every option passed to Event/Recovery/Treasure policy evaluation.
/// A rejected option remains observable with its first typed hard gate; a selected option carries
/// the tier and comparison rationale which made it win.
/// </summary>
internal sealed record NetherEventOptionAudit
{
    public long EventId { get; init; }
    public long EventPartId { get; init; }
    public long FloorId { get; init; }
    public long NodeId { get; init; }
    public int OptionNumber { get; init; }
    public bool ParticipatesInSelection { get; init; } = true;
    public bool IsKnown { get; init; }
    public bool IsSelected { get; init; }
    public NetherEventOptionHardGate FirstFailingHardGate { get; init; }
    public NetherEventOptionSelectionTier SelectionTier { get; init; }
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public int ErosionDelta { get; init; }
    public int HpDelta { get; init; }
    public int ProjectedNetherGold { get; init; }
    public int ProjectedTreasureKeys { get; init; }
    public int CommittedGoldMinimum { get; init; }
    public int CommittedKeyMinimum { get; init; }
    public string Detail { get; init; } = string.Empty;
    public string ComparisonRationale { get; init; } = string.Empty;
}

internal sealed record NetherEventDecision
{
    public NetherEventDecisionKind Kind { get; init; }
    public NetherActionKind ActionKind { get; init; }
    public int OptionNumber { get; init; }
    public long ReplacementCodeId { get; init; }
    public int ProjectedErosion { get; init; }
    public int? AlternateProjectedErosion { get; init; }
    public int ExpectedErosionDelta { get; init; }
    public int? AlternateExpectedErosionDelta { get; init; }
    public int HpDelta { get; init; }
    public int ProjectedNetherGold { get; init; }
    public int ProjectedTreasureKeys { get; init; }
    public int CommittedGoldMinimum { get; init; }
    public int CommittedKeyMinimum { get; init; }
    /// <summary>
    /// Immutable authoritative effect payload for the selected native option.  Reconcile must
    /// compare this exact server-visible resource delta rather than treating an option click as
    /// a generic visual close.
    /// </summary>
    public IReadOnlyList<NetherEffect> ExpectedEffects { get; init; } = Array.Empty<NetherEffect>();
    public bool StartsBattleAfterSelection { get; init; }
    public bool AllowsPartialActiveDeaths { get; init; }
    public long EventId { get; init; }
    public long EventPartId { get; init; }
    public long FloorId { get; init; }
    public long NodeId { get; init; }
    public NetherEventCommitment? Commitment { get; init; }
    public NetherRankFiveKeyProcurementCommitment? RankFiveKeyProcurementCommitment { get; init; }
    public NetherRankFiveTreasureIdentity? RankFiveTreasureObjective { get; init; }
    public NetherEventBattleEvidence? Battle { get; init; }
    public NetherEventRewardEvidence? Reward { get; init; }
    public NetherInteractivePartialDeathEligibility? PartialDeathEligibility { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
    public IReadOnlyList<NetherEventOptionAudit> OptionAudits { get; init; } =
        Array.Empty<NetherEventOptionAudit>();
}

internal readonly record struct NetherShopContent(
    long contentId,
    long itemId,
    int itemType,
    NetherRewardRarity rarity,
    int price,
    bool usesNetherGold,
    int amount = 1,
    bool known = true
)
{
    public long ContentId => contentId;
    public long ItemId => itemId;
    public int ItemType => itemType;
    public NetherRewardRarity Rarity => rarity;
    public int Price => price;
    public bool UsesNetherGold => usesNetherGold;
    public int Amount => amount;
    public bool Known => known;
    /// <summary>
    /// Only an authoritative typed provider may mark an equipment row as canonical Gold rank
    /// five. Raw native rarity remains characterization data and defaults to Unknown.
    /// </summary>
    public NetherCanonicalRewardTier CanonicalRewardTier { get; init; } = NetherCanonicalRewardTier.Unknown;
    /// <summary>Raw MItems metadata retained for diagnostics only; policy uses typed ItemType/Rarity.</summary>
    public int RawItemType { get; init; }
    public NetherRewardRarity RawRarity { get; init; } = NetherRewardRarity.NoEffect;
    /// <summary>Exact MNetherFloorShopContents.content_type; retained for strategy evidence.</summary>
    public int RawContentType { get; init; }
    /// <summary>
    /// Explicit key-product evidence. The current native shop transport exposes only raw content
    /// fields; until a mapper proves this semantic, the value remains false and key procurement
    /// fails closed.
    /// </summary>
    public bool IsTreasureKey { get; init; }
    /// <summary>Authoritative provider identity for this exact Shop key, when available.</summary>
    public long ShopKeyIdentity { get; init; }
}

internal readonly record struct NetherFloorEventRelationMasterRow(
    long MapFloorMasterId,
    long EventId
);

/// <summary>
/// Exact non-localized fields copied from one <c>MNetherFloorEvents</c> row.  The four part
/// fields are option references, not effect targets. The selected row is resolved with the same
/// ExtendId/id-or-first-floor rule as the game's NetherFloorMasterResolver.
/// </summary>
internal readonly record struct NetherFloorEventMasterRow(
    long EventId,
    long MapFloorMasterId,
    int Weight,
    long PartId1,
    long PartId2,
    long PartId3,
    long PartId4
)
{
    public bool HasRequiredFields { get; init; } = true;
    /// <summary>Raw <c>MNetherFloorEvents.type</c>, retained without guessing a localized semantic.</summary>
    public int Type { get; init; }
}

/// <summary>
/// Exact non-localized fields copied from one <c>MNetherFloorEventParts</c> row.  It deliberately
/// excludes select/effect text: locale text is not authoritative safety data.
/// </summary>
internal readonly record struct NetherFloorEventPartMasterRow(
    long PartId,
    int TargetType1,
    long SelectParameter1,
    int TargetType2,
    long SelectParameter2,
    int TargetType3,
    long SelectParameter3,
    int ContentType,
    long ContentId,
    long Amount
)
{
    public bool HasRequiredFields { get; init; } = true;
    public int ConditionType { get; init; }
    public long ConditionParameter { get; init; }
    public long SuccessEventPartId { get; init; }
    public long FailureEventPartId { get; init; }
    public long LotteryContentId { get; init; }
    public int LotteryAmount { get; init; }
}

/// <summary>
/// Raw ownership fields copied from a live <c>NetherCodeData</c>.  Amount is retained in the
/// fingerprint even though the current erosion master mapping consumes the master parameter,
/// so a server-side ownership change can never reuse a stale projection identity.
/// </summary>
internal readonly record struct NetherPossessionCodeErosionInput(long CodeId, long Amount)
{
    public bool HasRequiredFields { get; init; } = true;
}

/// <summary>
/// All raw effect fields from one <c>MNetherCodes</c> master row. Parameter two and three are
/// deliberately retained rather than discarded: the native addition effects use the exposed
/// first parameter, while any additional parameter makes that shape non-canonical and fails closed.
/// </summary>
internal readonly record struct NetherCodeErosionMasterInput(
    long CodeId,
    int EffectType,
    long EffectParameter1,
    long EffectParameter2,
    long EffectParameter3
)
{
    public bool HasRequiredFields { get; init; } = true;
    public long NetherId { get; init; }
    public int Category { get; init; }
}

/// <summary>
/// Level-specific effect parameters from <c>MNetherCodeLevelEffects</c>. When present for an
/// owned code's current level (<c>Math.Max(1, Amount)</c>), these override the base
/// <c>MNetherCodes</c> effect fields.
/// </summary>
internal readonly record struct NetherCodeLevelEffectErosionMasterInput(
    long CodeId,
    int Level,
    int EffectType,
    long EffectParameter1,
    long EffectParameter2,
    long EffectParameter3
)
{
    public bool HasRequiredFields { get; init; } = true;
}

/// <summary>
/// Exact erosion-relevant fields from one <c>MNetherCodeCategorySkills</c> row.  A category
/// effect is active only when native GetCategoryCount reaches <see cref="Counter"/>. That count
/// is max(0, cards in this category - cards in its paired category).
/// </summary>
internal readonly record struct NetherCodeCategoryErosionMasterInput(
    long SkillId,
    long NetherId,
    int Counter,
    int Category,
    int EffectType,
    long EffectParameter1,
    long EffectParameter2,
    long EffectParameter3
)
{
    public bool HasRequiredFields { get; init; } = true;
}

/// <summary>
/// A sorted, authoritative code/master join retained with the projection so diagnostics and
/// future policy versions can distinguish a code-ID-only match from a complete parameter match.
/// </summary>
internal readonly record struct NetherActiveCodeErosionEntry(
    long CodeId,
    long PossessionAmount,
    int EffectType,
    long EffectParameter1,
    long EffectParameter2,
    long EffectParameter3
)
{
    public long NetherId { get; init; }
    public int Category { get; init; }
}

internal readonly record struct NetherActiveCodeCategoryErosionEntry(
    long SkillId,
    long NetherId,
    int Counter,
    int Category,
    int EffectType,
    long EffectParameter1,
    long EffectParameter2,
    long EffectParameter3,
    bool IsActive
);

/// <summary>
/// Result of mapping the current possession portfolio to erosion modifiers.  The projection is
/// usable only when every active code/master relationship is unambiguous and understood.
/// </summary>
internal sealed record NetherActiveCodeErosionProjection
{
    public bool ErosionProjectionKnown { get; init; }
    public IReadOnlyList<long> SortedCodeIds { get; init; } = Array.Empty<long>();
    public IReadOnlyList<NetherActiveCodeErosionEntry> Entries { get; init; } =
        Array.Empty<NetherActiveCodeErosionEntry>();
    public IReadOnlyList<NetherActiveCodeCategoryErosionEntry> CategorySkillEntries { get; init; } =
        Array.Empty<NetherActiveCodeCategoryErosionEntry>();
    public IReadOnlyList<NetherCodeEffect> ErosionEffects { get; init; } = Array.Empty<NetherCodeEffect>();
    /// <summary>
    /// Client-active Nether2 category-skill erosion effects (for example, Safe threshold skill
    /// <c>130001</c> when client level-sum reaches 5) whose server-side activation condition is
    /// empirically observed to diverge from the Unity client's level-sum calculation. Kept
    /// separate from confirmed <see cref="ErosionEffects"/> so safety stays conservative while
    /// live floor-entry and reconcile checks can disambiguate or accept exact active/inactive
    /// server outcomes without false <c>ErosionDrift</c>.
    /// </summary>
    public IReadOnlyList<NetherCodeEffect> OptionalCategoryErosionEffects { get; init; } =
        Array.Empty<NetherCodeEffect>();
    public string CodeHash { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// Builds a fail-closed erosion projection from live possession codes, their exact master rows,
/// and every category-skill threshold for the current Nether. Effect types 1/2 are confirmed
/// non-erosion inputs and stay in the fingerprint. The current native enum confines erosion
/// identities to 6–9, while raw type 12 remains a generic effect model; type 12 is therefore an
/// opaque non-erosion input here and retains every raw parameter in the fingerprint. The native
/// enum and category-effect model directly identify types 6/7 as addition up/down and expose p1
/// as Parameter1, so the canonical p1/0/0 shape maps to an integer addition modifier. Types 8/9
/// remain unavailable because the current client does not expose their rate unit contract. No
/// code ID, including 30024 or 40024, has a special erosion meaning here.
/// </summary>

/// <summary>
/// Result of reading the live, server-owned Nether model.  A mapping error is deliberately
/// not converted into a partially populated snapshot: policy code must not make a decision
/// from guessed client state.
/// </summary>
internal readonly record struct NetherRuntimeSnapshotResult(NetherSnapshot? Snapshot, string Detail)
{
    public bool IsSuccess => Snapshot != null && Detail.Length == 0;

    public static NetherRuntimeSnapshotResult Success(NetherSnapshot snapshot) => new(snapshot, string.Empty);

    public static NetherRuntimeSnapshotResult Failure(string detail) => new(null, detail);
}

internal readonly record struct NetherRuntimeCodeCandidatesResult(
    IReadOnlyList<NetherCodeCandidate> Candidates,
    bool IsMasterComplete,
    string Detail
)
{
    public IReadOnlyDictionary<long, int> CurrentPartyCoverage { get; init; } =
        new Dictionary<long, int>();

    public bool IsSuccess => Detail.Length == 0;

    public static NetherRuntimeCodeCandidatesResult Failure(string detail) => new(
        Array.Empty<NetherCodeCandidate>(),
        false,
        detail
    );
}

/// <summary>
/// Captured source input and the immediate fail-closed pre-entry decision.  <c>IsCaptured</c>
/// proves only that exact field names could be read; a malformed/missing master row is still
/// represented by an unsafe decision rather than silently removed from the route.
/// </summary>
internal sealed record NetherRuntimeInteractivePreEntryCaptureResult
{
    public bool IsCaptured { get; init; }
    public NetherInteractiveFloorPreEntrySafetyInput? Input { get; init; }
    public NetherInteractiveFloorPreEntrySafetyResult Safety { get; init; } =
        NetherInteractiveFloorPreEntrySafetyResult.Pause(NetherPauseReason.UnknownMasterData, "uninitialized-interactive-input-capture");
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// Per-runtime-generation capture returned by <c>NetherRuntimeBridge.TryCaptureInteractivePreEntryInputs</c>.
/// Any missing floor/model relation invalidates the whole set; callers must not consume a partial
/// dictionary as though omitted interactive floors were safe.
/// </summary>
internal sealed record NetherRuntimeInteractivePreEntryInputsResult
{
    public bool IsSuccess { get; init; }
    public NetherSnapshotFingerprint? SnapshotFingerprint { get; init; }
    /// <summary>Keyed by stable runtime node identity, while each value retains its master ID.</summary>
    public IReadOnlyDictionary<long, NetherRuntimeInteractivePreEntryCaptureResult> ByFloorNodeId { get; init; } =
        new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>();
    public NetherStrategyTypedSemanticProviderEvidence? TypedSemanticProvider { get; init; }
    public string Detail { get; init; } = string.Empty;

    public static NetherRuntimeInteractivePreEntryInputsResult Success(
        IReadOnlyDictionary<long, NetherRuntimeInteractivePreEntryCaptureResult> entries,
        NetherSnapshotFingerprint? snapshotFingerprint = null,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider = null
    ) => new()
    {
        IsSuccess = true,
        ByFloorNodeId = entries,
        SnapshotFingerprint = snapshotFingerprint,
        TypedSemanticProvider = typedSemanticProvider,
    };

    public static NetherRuntimeInteractivePreEntryInputsResult Failure(string detail) => new()
    {
        IsSuccess = false,
        Detail = detail,
    };
}

/// <summary>
/// A single active Nether-code master already mapped by the runtime bridge.  The runtime must
/// preserve the raw code ID and effect semantics rather than collapsing an unrecognised code to
/// a zero modifier.
/// </summary>
internal readonly record struct NetherCodeEffect(
    long CodeId,
    NetherCodeEffectKind EffectKind,
    int Amount
)
{
    public bool IsKnown { get; init; } = true;
    public bool OrderKnown { get; init; } = true;
}

/// <summary>
/// Authoritative inputs for one combat-shaped map floor. Min/max are the effective battle base
/// erosion range before active Nether-code modifiers; production currently supplies the server
/// baseline 5..5. They are nullable so missing battle authority cannot become a harmless zero.
/// </summary>

internal sealed record NetherCodeTransformDecision
{
    public bool CanTransform { get; init; }
    public long RemoveCodeId { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
}

internal enum NetherCodeTransformHardExclusionReason
{
    None = 0,
    UniformCrestMismatch,
    ResearchRateOverwrite,
    MinimumErosionSeventy,
    AdverseErosionAdjustment,
}

internal readonly record struct NetherCodeTransformHardExclusion(
    long CodeId,
    NetherCodeTransformHardExclusionReason Reason
);

/// <summary>
/// Complete classification of currently held hard-excluded Codes, captured from the accepted
/// strategy package. Recovery policy must not infer this list from display power or Code IDs.
/// </summary>
internal sealed record NetherCodeTransformHardExclusionEvidence
{
    public bool IsKnown { get; init; }
    public string UnknownReason { get; init; } = string.Empty;
    public IReadOnlyList<NetherCodeTransformHardExclusion> HardExcludedCodes { get; init; } =
        Array.Empty<NetherCodeTransformHardExclusion>();

    public static NetherCodeTransformHardExclusionEvidence Unknown(string reason) => new()
    {
        UnknownReason = string.IsNullOrWhiteSpace(reason)
            ? "code-transform-hard-exclusions-unavailable"
            : reason,
    };
}

/// <summary>
/// Immutable child-flow commitment created only by an accepted Recovery transform option. The
/// later native Change popup has lost the original three option rows, so it consumes this exact
/// committed removal instead of re-planning from the new presentation surface.
/// </summary>
internal readonly record struct NetherCodeTransformCommitment(long RemoveCodeId)
{
    public bool IsValid => RemoveCodeId > 0;
}

/// <summary>
/// Maps the same typed hard relationships consumed by Code selection onto the complete held
/// portfolio. A transform is recovery, not a candidate offer, so any missing held row makes the
/// complete removable set unknown rather than silently skipping that Code.
/// </summary>

internal enum NetherInteractivePartialDeathObjectiveKind
{
    Unknown = 0,
    HpPaidEventKeyForRank5Treasure,
    TreasureHpPayment,
}

/// <summary>
/// Prevalidated route/objective proof supplied by the route-strategy production capture. An option
/// shape alone can never authorize a character death. Exact Event/part IDs prevent proof from being
/// reused for another popup option.
/// </summary>
internal sealed record NetherInteractivePartialDeathEligibility(
    NetherInteractivePartialDeathObjectiveKind Kind,
    NetherRankFiveTreasureIdentity Identity
)
{
    public NetherInteractivePartialDeathEligibility(
        NetherInteractivePartialDeathObjectiveKind kind,
        long EventId,
        long EventPartId,
        long ObjectiveNodeId
    ) : this(
        kind,
        new NetherRankFiveTreasureIdentity(ObjectiveNodeId, EventId, EventPartId)
    )
    {
    }

    public long EventId => Identity.ObjectiveEventId;
    public long EventPartId => Identity.ObjectiveEventPartId;
    public long ObjectiveNodeId => Identity.ObjectiveNodeId;
    public bool IsKnown { get; init; }
    public bool ObjectiveReachable { get; init; }
    public int ExactTreasureRank { get; init; }
    public bool IsOnlyTerminalReachingRoute { get; init; }
    public bool NoBetterAffordableCurrencyKeySource { get; init; }
    public string UnknownReason { get; init; } = string.Empty;

    public bool AllowsHpPaidEventKey => IsKnown
        && Kind == NetherInteractivePartialDeathObjectiveKind.HpPaidEventKeyForRank5Treasure
        && EventId > 0 && EventPartId > 0 && ObjectiveNodeId > 0
        && ObjectiveReachable && ExactTreasureRank == 5
        && NoBetterAffordableCurrencyKeySource;

    public bool AllowsTreasureHpPayment => IsKnown
        && Kind == NetherInteractivePartialDeathObjectiveKind.TreasureHpPayment
        && EventId > 0 && EventPartId > 0 && ObjectiveNodeId > 0
        && ObjectiveReachable
        && (ExactTreasureRank == 5 || IsOnlyTerminalReachingRoute);
}

/// <summary>
/// Complete authoritative input for pre-entry proof of an interactive floor.  Nullable resource
/// values mean the runtime failed to read them; they are never substituted with zero.
/// </summary>
internal sealed record NetherInteractiveFloorPreEntrySafetyInput(
    NetherFloorNodeType FloorKind,
    long FloorMasterId,
    IReadOnlyList<NetherFloorMasterBoundsRow>? MapFloorRows,
    IReadOnlyList<NetherFloorEventMasterRow>? EventRows,
    IReadOnlyList<NetherFloorEventPartMasterRow>? EventPartRows,
    int? CurrentErosion,
    IReadOnlyList<int>? ActiveHpPermille,
    int? CurrentNetherGold,
    int? CurrentTreasureKeys,
    NetherAutoClimbSettings? Settings
)
{
    /// <summary>True only after a real native shop close callback has been bound.</summary>
    public bool CanCloseShop { get; init; }
    /// <summary>
    /// Exact live <c>NetherFloorModel.ExtendId</c>.  A positive value must identify the native
    /// resolver's event row; zero means the resolver's floor-master fallback is in effect.
    /// </summary>
    public long FloorExtendId { get; init; }
    /// <summary>Stable runtime node coordinate paired with <see cref="FloorMasterId"/>.</summary>
    public long FloorNodeId { get; init; }
    /// <summary>Current authoritative portfolio used to prove that target_type=7 has a removable code.</summary>
    public IReadOnlyList<NetherCodeState> CurrentCodes { get; init; } = Array.Empty<NetherCodeState>();
    public int CodeCapacity { get; init; }
    public IReadOnlyList<NetherInteractivePartialDeathEligibility> PartialDeathEligibility { get; init; } =
        Array.Empty<NetherInteractivePartialDeathEligibility>();
    /// <summary>
    /// Exact pre-Battle Recovery continuation proofs keyed by EventPartId. Production enables
    /// <see cref="RequireCompleteRecoveryBranchSafety"/> only for the native row owning a bound
    /// part; a Recovery beyond an unsettled Battle is re-evaluated after that Battle settles.
    /// </summary>
    public IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> RecoveryBranchSafetyByPartId { get; init; } =
        new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
    /// <summary>
    /// Production capture sets this only when this exact native Recovery row has a bound
    /// pre-Battle proof. When true, the complete three-option policy is authoritative and a
    /// missing proof pauses rather than falling back to local option scoring.
    /// </summary>
    public bool RequireCompleteRecoveryBranchSafety { get; init; }
    /// <summary>Exact selected-branch rank-five procurement decision bound before capture.</summary>
    public NetherRankFiveKeyProcurementDecision? RankFiveKeyProcurement { get; init; }
    /// <summary>
    /// Optional exact MItems/MNetherFloorBattles copies. Production supplies these rows; pure
    /// legacy callers may omit them only for non-exact options.
    /// </summary>
    public IReadOnlyList<NetherStrategyItemMasterRow>? ItemRows { get; init; }
    public IReadOnlyList<NetherStrategyBattleMasterRow>? BattleRows { get; init; }
    /// <summary>
    /// Optional <c>MNetherFloorEventRelations</c> rows. When <c>FloorExtendId == 0</c>, relation
    /// links resolve the real possible events (e.g. Map 2 Treasures 715/716 instead of dummy rows).
    /// </summary>
    public IReadOnlyList<NetherFloorEventRelationMasterRow>? EventRelationRows { get; init; }
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Nether1;
    public int MaxErosionPoint { get; init; }
    public int DifficultyErosionBonus { get; init; }
    /// <summary>
    /// True when this floor is already the player's current node (e.g., an already-open
    /// recovered interactive popup where <c>/nether/floor/select</c> entry erosion has already
    /// been applied). Prevents double-counting <see cref="DifficultyErosionBonus"/>.
    /// </summary>
    public bool IsAlreadyEnteredFloor { get; init; }
    /// <summary>
    /// Optional snapshot-scoped active code erosion projection. When supplied, pre-entry option
    /// selection evaluates under the same conservative entry bounds and erosion modifiers used by
    /// route safety, popup commitment binding, and live popup dispatch.
    /// </summary>
    public NetherActiveCodeErosionProjection? ActiveCodeErosion { get; init; }
    /// <summary>
    /// Optional authoritative semantic provider. The native capture currently supplies no
    /// provider because its item/battle rows expose only raw fields; absent or ambiguous evidence
    /// leaves the dependent option Unknown.
    /// </summary>
    public NetherStrategyTypedSemanticProviderEvidence? TypedSemanticProvider { get; init; }
    /// <summary>
    /// Exact route commitments keyed by native Event/part/option identity. Missing keys mean no
    /// committed procurement for that option; invalid values make only that option unknown.
    /// </summary>
    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> CommittedProcurementByOption { get; init; } =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    /// <summary>
    /// Optional caller-known Research completion state used during Phase-A pre-entry option
    /// projection. Null preserves fail-safe conservative Research behavior until live evidence
    /// is available.
    /// </summary>
    public bool? ResearchIncomplete { get; init; }
}

/// <summary>
/// The safe option proof is retained under the exact native-resolved event ID so the later popup
/// dispatcher cannot mistake an option from another master row for the selected floor.
/// </summary>

internal sealed record NetherInteractiveFloorPreEntrySafetyResult
{
    public bool IsSafe { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
    public IReadOnlyDictionary<long, int> SafeOptionNumberByEventId { get; init; } =
        new Dictionary<long, int>();
    public IReadOnlyDictionary<long, NetherInteractiveOptionProjection> SafeOptionProjectionByEventId { get; init; } =
        new Dictionary<long, NetherInteractiveOptionProjection>();
    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection> OptionProjectionByKey { get; init; } =
        new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>();
    public IReadOnlyList<NetherInteractiveOptionAudit> OptionAudits { get; init; } =
        Array.Empty<NetherInteractiveOptionAudit>();
    public NetherInteractiveWorstCaseProjection? WorstCaseProjection { get; init; }

    public static NetherInteractiveFloorPreEntrySafetyResult Safe(
        IReadOnlyDictionary<long, int>? safeOptions = null,
        IReadOnlyDictionary<long, NetherInteractiveOptionProjection>? projections = null,
        NetherInteractiveWorstCaseProjection? worstCase = null,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>? optionProjections = null,
        IReadOnlyList<NetherInteractiveOptionAudit>? optionAudits = null
    ) => new()
    {
        IsSafe = true,
        PauseReason = NetherPauseReason.None,
        SafeOptionNumberByEventId = safeOptions ?? new Dictionary<long, int>(),
        SafeOptionProjectionByEventId = projections ?? new Dictionary<long, NetherInteractiveOptionProjection>(),
        OptionProjectionByKey = optionProjections
            ?? new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>(),
        OptionAudits = optionAudits
            ?? CreateOptionAudits(optionProjections),
        WorstCaseProjection = worstCase,
    };

    public static NetherInteractiveFloorPreEntrySafetyResult SafeNeutral() => new()
    {
        IsSafe = true,
        PauseReason = NetherPauseReason.None,
        WorstCaseProjection = new NetherInteractiveWorstCaseProjection(ErosionDelta: 0, HpDelta: 0),
    };

    public static NetherInteractiveFloorPreEntrySafetyResult Pause(
        NetherPauseReason reason,
        string detail,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>? optionProjections = null,
        IReadOnlyList<NetherInteractiveOptionAudit>? optionAudits = null
    ) => new()
    {
        IsSafe = false,
        PauseReason = reason,
        Detail = detail,
        OptionProjectionByKey = optionProjections
            ?? new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>(),
        OptionAudits = optionAudits ?? CreateOptionAudits(optionProjections),
    };

    private static IReadOnlyList<NetherInteractiveOptionAudit> CreateOptionAudits(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>? projections
    ) => (projections ?? new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>())
        .OrderBy(entry => entry.Key.EventId)
        .ThenBy(entry => entry.Key.EventPartId)
        .ThenBy(entry => entry.Key.OptionNumber)
        .Select(entry => new NetherInteractiveOptionAudit
        {
            Key = entry.Key,
            FloorId = entry.Value.FloorId,
            NodeId = entry.Value.NodeId,
            ParticipatesInSelection = entry.Value.ParticipatesInSelection,
            IsKnown = entry.Value.IsKnown,
            IsSelected = entry.Value.IsSelected,
            FirstFailingHardGate = entry.Value.FirstFailingHardGate,
            SelectionTier = entry.Value.SelectionTier,
            UnknownReasonCode = entry.Value.UnknownReasonCode,
            ErosionDelta = entry.Value.ErosionDelta,
            HpDelta = entry.Value.HpDelta,
            CommittedGoldMinimum = entry.Value.CommittedGoldMinimum,
            CommittedKeyMinimum = entry.Value.CommittedKeyMinimum,
            Detail = entry.Value.Detail.Length == 0
                ? entry.Value.UnknownReason
                : entry.Value.Detail,
            ComparisonRationale = entry.Value.ComparisonRationale,
        })
        .ToArray();
}

internal enum NetherKeyProcurementSourceKind
{
    None = 0,
    EventGold150,
    ShopGold200,
    HpPaidEventKey,
    ErosionPaidEventKey,
}

/// <summary>
/// Exact EventPart effect predicates derived from the native two-effect payment/key shape.
/// Unknown, extra, or non-exact effects are not procurement commitments.
/// </summary>

internal readonly record struct NetherRankFiveTreasureIdentity(
    long ObjectiveNodeId,
    long ObjectiveEventId,
    long ObjectiveEventPartId
)
{
    public bool IsValid => ObjectiveNodeId > 0 && ObjectiveEventId > 0 && ObjectiveEventPartId > 0;
}

internal sealed record NetherRankFiveKeyProcurementCommitment
{
    public NetherRankFiveTreasureIdentity Objective { get; init; }
    public NetherKeyProcurementSourceKind SourceKind { get; init; }
    public long SourceNodeId { get; init; }
    public long SourceEventId { get; init; }
    public long SourceEventPartId { get; init; }
    public int SourceOptionNumber { get; init; }
    public long SourceContentId { get; init; }
    public int GoldCost { get; init; }

    public bool IsValid => Objective.IsValid
        && SourceKind != NetherKeyProcurementSourceKind.None
        && SourceNodeId > 0
        && (SourceKind is NetherKeyProcurementSourceKind.EventGold150
            or NetherKeyProcurementSourceKind.HpPaidEventKey
            or NetherKeyProcurementSourceKind.ErosionPaidEventKey
                ? SourceEventId > 0 && SourceEventPartId > 0 && SourceOptionNumber > 0
                : SourceKind == NetherKeyProcurementSourceKind.ShopGold200
                    && SourceContentId > 0 && GoldCost is 100 or 200);
}

internal sealed record NetherRankFiveKeyProcurementInput(
    int CurrentNetherGold,
    int CurrentTreasureKeys,
    IReadOnlyList<int> ActiveHpPermille,
    IReadOnlyList<long> SelectedPathNodeIds,
    IReadOnlySet<long> HardSafeNodeIds,
    IReadOnlyList<NetherFloorNode> Floors,
    IReadOnlyList<NetherStrategyVisibleContentRow> ContentRows
)
{
    public NetherTreasureMode EffectiveTreasureMode { get; init; } = NetherTreasureMode.KeyOnly;
    /// <summary>
    /// The selected route includes the already-entered current node so that source and objective
    /// identities retain their exact path positions. That node is context, not a future action;
    /// it may therefore be outside the selected future-node hard-safety proof.
    /// </summary>
    public long AlreadyEnteredNodeId { get; init; }

    /// <summary>
    /// Maximum exact battle-entry erosion on the selected visible branch. Unknown is represented
    /// by null and never treated as zero for an erosion-paid key.
    /// </summary>
    public int? MaximumBattleEntryErosionPoint { get; init; }

    /// <summary>Fresh route evidence that recovery to 70 or below is certain before the next battle.</summary>
    public bool RecoveryToSeventyOrBelowCertainBeforeNextBattle { get; init; }
}

internal sealed record NetherRankFiveKeyProcurementDecision
{
    public bool IsKnown { get; init; }
    public bool HasMandatoryObjective { get; init; }
    public NetherKeyProcurementSourceKind SourceKind { get; init; }
    public int GoldCost { get; init; }
    public bool AllowsHpFallback { get; init; }
    public bool AllowsPartialPartyDeath { get; init; }
    public bool ErosionAmountIsExactEighty { get; init; }
    public NetherRankFiveTreasureIdentity Objective { get; init; }
    public NetherRankFiveKeyProcurementCommitment? Commitment { get; init; }
    public string Detail { get; init; } = string.Empty;

    public static NetherRankFiveKeyProcurementDecision Unknown(string detail) => new()
    {
        Detail = string.IsNullOrWhiteSpace(detail) ? "rank-five-procurement-unknown" : detail,
    };
}

internal static class NetherDomainPredicates
{
    public static bool IsKnownRewardRarity(NetherRewardRarity rarity) =>
        (int)rarity >= (int)NetherRewardRarity.NoEffect
        && (int)rarity <= (int)NetherRewardRarity.UniqueWeapon;

    internal static bool EffectFingerprintsEqual(
        IReadOnlyList<NetherEffect>? left,
        IReadOnlyList<NetherEffect>? right
    )
    {
        if (left == null || right == null || left.Count != right.Count)
            return false;
        for (int index = 0; index < left.Count; index++)
        {
            NetherEffect a = left[index];
            NetherEffect b = right[index];
            if (a == null || b == null
                || a.Kind != b.Kind
                || a.Amount != b.Amount
                || a.Known != b.Known
                || a.ContentKnown != b.ContentKnown
                || a.RatePermille != b.RatePermille
                || a.ContentId != b.ContentId
                || a.ReplacementCodeId != b.ReplacementCodeId
                || a.IsOptionalBattle != b.IsOptionalBattle
                || a.BattleEvidence?.BattleId != b.BattleEvidence?.BattleId
                || a.BattleEvidence?.BattleStageId != b.BattleEvidence?.BattleStageId
                || a.BattleEvidence?.BattleType != b.BattleEvidence?.BattleType
                || a.BattleEvidence?.CodeDropRatio != b.BattleEvidence?.CodeDropRatio
                || a.BattleEvidence?.SemanticTier != b.BattleEvidence?.SemanticTier
                || a.BattleEvidence?.UnknownReason != b.BattleEvidence?.UnknownReason
                || a.RewardEvidence?.ContentId != b.RewardEvidence?.ContentId
                || a.RewardEvidence?.ItemId != b.RewardEvidence?.ItemId
                || a.RewardEvidence?.ItemType != b.RewardEvidence?.ItemType
                || a.RewardEvidence?.Rarity != b.RewardEvidence?.Rarity
                || a.RewardEvidence?.Amount != b.RewardEvidence?.Amount
                || a.RewardEvidence?.UnknownReason != b.RewardEvidence?.UnknownReason)
            {
                return false;
            }
        }
        return true;
    }

}

/// <summary>
/// Prevalidated Recovery-only authority. The deterministic Recovery branch owns proof that rest
/// and purification have zero actual value; Code policy owns hard-exclusion classification. The
/// server-random transform policy consumes those facts but never reconstructs them from display
/// power or category counts.
/// </summary>
internal sealed record NetherCodeTransformEligibilityEvidence
{
    public bool IsKnown { get; init; } = true;
    public string UnknownReason { get; init; } = string.Empty;
    public NetherStrategyMode StrategyMode { get; init; } = NetherStrategyMode.Equipment;
    public bool EquipmentOptInEnabled { get; init; }
    public bool IsRecovery { get; init; }
    public bool DeterministicRecoveryChoicesHaveZeroValue { get; init; }
    public IReadOnlyList<NetherCodeTransformHardExclusion> HardExcludedCodes { get; init; } =
        Array.Empty<NetherCodeTransformHardExclusion>();
}

internal readonly record struct NetherInteractiveEventOptionKey(
    long EventId,
    long EventPartId,
    int OptionNumber
);

/// <summary>
/// Raw fields copied directly from one <c>MNetherMapFloors</c> row by the runtime bridge.  Long
/// storage is intentional: an unexpected packaged field width/value can be rejected before it
/// is narrowed to the evaluator's Int32 range.
/// </summary>
internal readonly record struct NetherFloorMasterBoundsRow(
    long MasterFloorId,
    long MinimumErosionPoint,
    long MaximumErosionPoint
)
{
    public bool HasRequiredFields { get; init; } = true;
}

/// <summary>Exact current MNetherFloorBattles fields used by NetherFloorModel.CreateModel.</summary>
internal readonly record struct NetherStrategyBattleMasterRow(
    long Id,
    long MapFloorMasterId,
    int BattleType,
    long BattleStageId,
    int CodeDropRatio
)
{
    public bool HasRequiredFields { get; init; } = true;
}

/// <summary>Exact non-localized MItems reward fields visible from an Event/Treasure part.</summary>
internal readonly record struct NetherStrategyItemMasterRow(
    long Id,
    long ItemType,
    int Rarity,
    int Value,
    int PossessionLimit
)
{
    public bool HasRequiredFields { get; init; } = true;
}

/// <summary>
/// The safe option proof is retained under the exact native-resolved event ID so the later popup
/// dispatcher cannot mistake an option from another master row for the selected floor.
/// </summary>
internal sealed record NetherInteractiveOptionProjection(
    int OptionNumber,
    int ErosionDelta,
    int HpDelta,
    IReadOnlyList<NetherEffect> ExpectedEffects
)
{
    public long EventId { get; init; }
    public long EventPartId { get; init; }
    public long FloorId { get; init; }
    public long NodeId { get; init; }
    public bool IsKnown { get; init; } = true;
    public string UnknownReason { get; init; } = string.Empty;
    public bool HasRouteSafetyEvidence { get; init; }
    public bool RouteSafetyAllowed { get; init; } = true;
    public string RouteSafetyUnknownReason { get; init; } = string.Empty;
    public NetherEventBattleEvidence? Battle { get; init; }
    public NetherEventRewardEvidence? Reward { get; init; }
    public bool StartsBattleAfterSelection { get; init; }
    public int? PostBattleMinimumErosion { get; init; }
    public int? PostBattleMaximumErosion { get; init; }
    public bool AllowsPartialActiveDeaths { get; init; }
    public NetherInteractivePartialDeathEligibility? PartialDeathEligibility { get; init; }
    public bool IsMandatoryRankFiveKeyObjective { get; init; }
    public NetherRankFiveKeyProcurementCommitment? RankFiveKeyProcurementCommitment { get; init; }
    public NetherRankFiveTreasureIdentity? RankFiveTreasureObjective { get; init; }
    public bool HasCommittedProcurementEvidence { get; init; }
    public int CommittedGoldMinimum { get; init; }
    public int CommittedKeyMinimum { get; init; }
    public bool ParticipatesInSelection { get; init; } = true;
    public bool IsSelected { get; init; }
    public NetherInteractiveOptionHardGate FirstFailingHardGate { get; init; }
    public NetherInteractiveOptionSelectionTier SelectionTier { get; init; }
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public string Detail { get; init; } = string.Empty;
    public string ComparisonRationale { get; init; } = string.Empty;
}

internal enum NetherInteractiveOptionHardGate
{
    None = 0,
    CandidateIdentity,
    NativeMasterData,
    NativeEffect,
    Binding,
    RecoveryBranchSafety,
    RouteSafety,
    BattleRouteSafety,
    HpSafety,
    ErosionSafety,
    Resource,
    Procurement,
    RecoveryTransformPolicy,
}

internal enum NetherInteractiveOptionSelectionTier
{
    None = 0,
    Recovery,
    RecoveryTransform,
    TreasureKey,
    TreasureHpPayment,
    Battle,
    Reward,
    DirectCodeOffer,
    NeutralSafeOption,
}

/// <summary>
/// Typed public audit seam for each exact Event/Recovery/Treasure option projection, including
/// options rejected while a sibling remains selectable.
/// </summary>
internal sealed record NetherInteractiveOptionAudit
{
    public NetherInteractiveEventOptionKey Key { get; init; }
    public int OptionNumber => Key.OptionNumber;
    public long FloorId { get; init; }
    public long NodeId { get; init; }
    public bool ParticipatesInSelection { get; init; } = true;
    public bool IsKnown { get; init; }
    public bool IsSelected { get; init; }
    public NetherInteractiveOptionHardGate FirstFailingHardGate { get; init; }
    public NetherInteractiveOptionSelectionTier SelectionTier { get; init; }
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public int ErosionDelta { get; init; }
    public int HpDelta { get; init; }
    public int CommittedGoldMinimum { get; init; }
    public int CommittedKeyMinimum { get; init; }
    public string Detail { get; init; } = string.Empty;
    public string ComparisonRationale { get; init; } = string.Empty;
}

/// <summary>
/// Projection of the exact event row already represented by the server floor model. The route
/// planner consumes its erosion and HP outcome before clicking the floor.
/// </summary>
internal readonly record struct NetherInteractiveWorstCaseProjection(int ErosionDelta, int HpDelta);
