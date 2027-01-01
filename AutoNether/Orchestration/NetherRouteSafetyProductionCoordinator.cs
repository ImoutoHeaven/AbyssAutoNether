#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Owns exact procurement commitments produced by route/pre-entry evidence. This durable state is
/// separate from the one-shot pending handoff because route-safety capture can be repeated before
/// the native Event update. No native Event row or displayed resource creates a commitment.
/// </summary>
internal sealed class NetherRouteOwnedEventProcurementProducer
{
    private IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> _committed =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    private NetherRouteBranchIdentity? _identity;

    public NetherRouteBranchIdentity? CurrentIdentity => _identity;

    /// <summary>
    /// Replaces the current route-owned proof only when a new exact route proof exists. An empty
    /// capture is not evidence that a previously captured branch disappeared; this distinction is
    /// required because native FloorSelection capture can legitimately be repeated between popup
    /// stages without exposing the same rows again.
    /// </summary>
    public void Commit(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    )
    {
        if (commitments == null || commitments.Count == 0)
            return;

        Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> exact = Normalize(commitments);
        if (exact.Count > 0)
            _committed = exact;
    }

    /// <summary>
    /// Replaces the durable proof with the exact selected route identity.  An empty map is a
    /// meaningful recomputation for that branch and therefore clears the prior option map.
    /// </summary>
    public void Commit(
        NetherRouteBranchIdentity identity,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    )
    {
        if (!identity.IsValid)
            return;
        _identity = identity;
        _committed = Normalize(commitments);
    }

    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> Capture() =>
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>(_committed);

    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        CaptureForSnapshot(NetherSnapshotFingerprint fingerprint) =>
        _identity is { } identity && identity.SnapshotFingerprint == fingerprint
            ? Capture()
            : new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();

    public NetherRouteBranchIdentity? IdentityForSnapshot(NetherSnapshotFingerprint fingerprint) =>
        _identity is { } identity && identity.SnapshotFingerprint == fingerprint
            ? identity
            : null;

    public void InvalidateForSnapshot(NetherSnapshotFingerprint fingerprint)
    {
        if (_identity is { } identity && identity.SnapshotFingerprint != fingerprint)
            Clear();
    }

    public void Clear()
    {
        _committed = new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        _identity = null;
    }

    public static IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        FromInteractivePreEntry(
            NetherSnapshot snapshot,
            NetherRoutePlan route,
            NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry
        )
    {
        var commitments = new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        if (snapshot == null
            || route?.BranchIdentity is not NetherRouteBranchIdentity identity
            || !identity.Matches(snapshot, route.SelectedPathNodeIds)
            || interactivePreEntry == null
            || !interactivePreEntry.IsSuccess
            || interactivePreEntry.SnapshotFingerprint != snapshot.Fingerprint)
            return commitments;

        foreach (NetherRuntimeInteractivePreEntryCaptureResult capture in interactivePreEntry.ByFloorNodeId.Values)
        {
            if (capture?.Input == null
                || !route.SelectedPathNodeIds.Contains(capture.Input.FloorNodeId))
            {
                continue;
            }
            foreach ((NetherInteractiveEventOptionKey key, NetherInteractiveOptionProjection projection)
                in capture.Safety.OptionProjectionByKey)
            {
                if (key.EventId <= 0
                    || key.EventPartId <= 0
                    || key.OptionNumber <= 0
                    || !projection.HasCommittedProcurementEvidence)
                {
                    continue;
                }

                NetherEventProcurementBudget budget = new(
                    projection.CommittedGoldMinimum,
                    projection.CommittedKeyMinimum
                );
                if (budget.IsValid)
                    commitments[key] = budget;
            }
        }
        return commitments;
    }

    /// <summary>
    /// Creates procurement minima only from a selected route's exact visible branch.  The Event
    /// option must be present in both the pre-entry projection and the visible native row, and the
    /// future Shop/Treasure source must be known, reachable through hard-safe nodes, and affordable
    /// after the exact reward projection.  A missing or non-materialized source produces no budget.
    /// </summary>
    public static IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        FromSelectedVisibleBranch(
            NetherSnapshot snapshot,
            NetherRoutePlan route,
            NetherRouteSafetyContext context,
            NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry,
            NetherStrategyVisibleMapEvidence? visibleMap
        )
    {
        var commitments = new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        if (snapshot == null
            || route?.SelectedNode == null
            || context == null
            || interactivePreEntry == null
            || !interactivePreEntry.IsSuccess
            || route.BranchIdentity is not NetherRouteBranchIdentity identity
            || !identity.Matches(snapshot, route.SelectedPathNodeIds)
            || interactivePreEntry.SnapshotFingerprint != snapshot.Fingerprint
            || visibleMap == null
            || visibleMap.ContentRows == null)
        {
            return commitments;
        }

        IReadOnlyList<NetherFloorNode> floors = snapshot.Floors ?? Array.Empty<NetherFloorNode>();
        foreach ((long nodeId, NetherRuntimeInteractivePreEntryCaptureResult capture) in interactivePreEntry.ByFloorNodeId)
        {
            if (capture?.Input == null
                || !capture.IsCaptured
                || !capture.Safety.IsSafe
                || capture.Safety.OptionProjectionByKey == null
                || !IsSafeNode(context, nodeId)
                || !IsSelectedPathNode(route, nodeId)
                || !HasSelectedTerminalPath(nodeId, route, floors, context))
            {
                continue;
            }

            foreach ((NetherInteractiveEventOptionKey key, NetherInteractiveOptionProjection projection)
                in capture.Safety.OptionProjectionByKey)
            {
                if (key.EventId <= 0
                    || key.EventPartId <= 0
                    || key.OptionNumber <= 0
                    || projection == null
                    || projection.EventId != key.EventId
                    || projection.EventPartId != key.EventPartId
                    || projection.NodeId != nodeId
                    || !projection.IsKnown
                    || !projection.HasRouteSafetyEvidence
                    || !projection.RouteSafetyAllowed
                    || !HasExactVisibleOption(visibleMap, nodeId, key, projection)
                    || !NetherEventResourceProjection.TryProject(
                        snapshot.NetherGold,
                        snapshot.TreasureKeyCount,
                        projection.ExpectedEffects,
                        out int projectedGold,
                        out int projectedKeys
                    ))
                {
                    continue;
                }

            int goldMinimum = FindAffordableShopMinimum(
                    visibleMap.ContentRows,
                    nodeId,
                    route,
                    floors,
                    context,
                    projectedGold,
                    projection.ExpectedEffects.Any(effect => effect.Kind == NetherEffectKind.NetherGoldGain)
                );
            int keyMinimum = HasAffordableRankFiveTreasure(
                    visibleMap.ContentRows,
                    nodeId,
                    route,
                    floors,
                    context,
                    projectedKeys,
                    projection.ExpectedEffects.Any(effect => effect.Kind == NetherEffectKind.TreasureKeyGain)
                ) ? 1 : 0;
                NetherEventProcurementBudget budget = new(goldMinimum, keyMinimum);
                if (budget.GoldMinimum > 0 || budget.KeyMinimum > 0)
                    commitments[key] = budget;
            }
        }
        return commitments;
    }

    private static bool HasExactVisibleOption(
        NetherStrategyVisibleMapEvidence visibleMap,
        long nodeId,
        NetherInteractiveEventOptionKey key,
        NetherInteractiveOptionProjection projection
    )
    {
        NetherStrategyVisibleContentRow[] rows = visibleMap.ContentRows
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.Event
                && row.NodeId == nodeId
                && row.EventId == key.EventId
                && row.EventPartId == key.EventPartId
                && row.IsKnown)
            .ToArray();
        if (rows.Length != 1)
            return false;
        NetherStrategyVisibleEventOptionEvidence[] options = rows[0].EventOptions
            .Where(option => option != null
                && option.OptionNumber == key.OptionNumber
                && option.EventPartId == key.EventPartId)
            .ToArray();
        if (options.Length != 1)
            return false;
        if (options[0].Effects.Any(effect => effect.IsPresent && !effect.IsKnown))
            return false;
        foreach (NetherEffect expected in projection.ExpectedEffects)
        {
            if (expected.Kind is not NetherEffectKind.NetherGoldGain and not NetherEffectKind.TreasureKeyGain)
                continue;
            if (!options[0].Effects.Any(effect => effect.IsPresent
                    && effect.IsKnown
                    && effect.EffectKind == expected.Kind
                    && effect.Amount == expected.Amount
                    && effect.ContentId == expected.ContentId))
            {
                return false;
            }
        }
        return true;
    }

    private static int FindAffordableShopMinimum(
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        long eventNodeId,
        NetherRoutePlan route,
        IReadOnlyList<NetherFloorNode> floors,
        NetherRouteSafetyContext context,
        int projectedGold,
        bool requiresGoldReward
    )
    {
        if (!requiresGoldReward)
            return 0;
        int[] costs = rows
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.ShopInventory
                && row.IsKnown
                && row.UsesNetherGold
                && IsPermittedGoldProcurement(row)
                && (NetherCanonicalRewardTierProvider.IsEligibleBagShopRow(row, context.RunKind)
                    || NetherCanonicalRewardTierProvider.IsAuthoritativeShopKeyRow(row))
                && row.Cost > 0
                && projectedGold >= row.Cost
                && row.NodeId != eventNodeId
                && IsLaterOnSelectedPath(route, eventNodeId, row.NodeId)
                && HasSelectedTerminalPath(row.NodeId, route, floors, context))
            .Select(row => row.Cost)
            .Distinct()
            .OrderBy(cost => cost)
            .ToArray();
        return costs.Length == 0 ? 0 : costs[0];
    }

    private static bool IsPermittedGoldProcurement(NetherStrategyVisibleContentRow row) =>
        row.Cost is 100 or 200 or 300 or 500
        && row.Amount > 0
        && row.UsesNetherGold;

    private static bool HasAffordableRankFiveTreasure(
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        long eventNodeId,
        NetherRoutePlan route,
        IReadOnlyList<NetherFloorNode> floors,
        NetherRouteSafetyContext context,
        int projectedKeys,
        bool requiresKeyReward
    )
    {
        if (!requiresKeyReward || projectedKeys < 1)
            return false;
        foreach (NetherStrategyVisibleContentRow treasure in rows.Where(row =>
            row != null
            && row.Kind == NetherStrategyVisibleContentKind.Treasure
            && row.IsKnown
            && row.NodeId != eventNodeId
            && IsLaterOnSelectedPath(route, eventNodeId, row.NodeId)
            && HasSelectedTerminalPath(row.NodeId, route, floors, context)))
        {
            if (NetherRankFiveKeyProcurementPolicy.TryFindRankFiveTreasureIdentity(
                    rows,
                    treasure,
                    out NetherRankFiveTreasureIdentity _
                ))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsSelectedPathNode(NetherRoutePlan route, long nodeId) =>
        route.SelectedPathNodeIds != null && route.SelectedPathNodeIds.Contains(nodeId);

    private static bool IsLaterOnSelectedPath(NetherRoutePlan route, long startNodeId, long targetNodeId)
    {
        if (route.SelectedPathNodeIds == null)
            return false;
        int startIndex = NetherPathIndexUtility.PathIndexOf(route.SelectedPathNodeIds, startNodeId);
        int targetIndex = NetherPathIndexUtility.PathIndexOf(route.SelectedPathNodeIds, targetNodeId);
        return startIndex >= 0 && targetIndex > startIndex;
    }

    private static bool HasSelectedTerminalPath(
        long startNodeId,
        NetherRoutePlan route,
        IReadOnlyList<NetherFloorNode> floors,
        NetherRouteSafetyContext context
    )
    {
        if (route.SelectedPathNodeIds == null)
            return false;
        int startIndex = NetherPathIndexUtility.PathIndexOf(route.SelectedPathNodeIds, startNodeId);
        if (startIndex < 0)
            return false;
        Dictionary<long, NetherFloorNode> nodes = floors
            .Where(node => node != null && node.NodeId > 0)
            .GroupBy(node => node.NodeId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        for (int index = startIndex; index < route.SelectedPathNodeIds.Count; index++)
        {
            long nodeId = route.SelectedPathNodeIds[index];
            if (!IsSafeNode(context, nodeId) || !nodes.TryGetValue(nodeId, out NetherFloorNode? node))
                return false;
            if (index == route.SelectedPathNodeIds.Count - 1)
                return node.NodeType == NetherFloorNodeType.Boss;
        }
        return false;
    }

    private static bool IsSafeNode(NetherRouteSafetyContext context, long nodeId) =>
        context.KnownNodeByFloorId.TryGetValue(nodeId, out bool known)
        && known
        && context.HardSafeByFloorId.TryGetValue(nodeId, out bool hardSafe)
        && hardSafe;

    private static Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> Normalize(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    )
    {
        var exact = new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        if (commitments == null)
            return exact;
        foreach ((NetherInteractiveEventOptionKey key, NetherEventProcurementBudget budget) in commitments)
        {
            if (IsUsableKey(key) && budget.IsValid)
                exact[key] = budget;
        }
        return exact;
    }

    public static IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        FromCommitments(IReadOnlyDictionary<NetherEventCommitmentKey, NetherEventCommitment>? commitments)
    {
        var budgets = new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        if (commitments == null)
            return budgets;

        foreach ((NetherEventCommitmentKey key, NetherEventCommitment commitment) in commitments)
        {
            if (commitment == null || !commitment.IsValid)
                continue;
            NetherEventProcurementBudget budget = new(
                commitment.CommittedGoldMinimum,
                commitment.CommittedKeyMinimum
            );
            if (budget.IsValid)
            {
                budgets[new NetherInteractiveEventOptionKey(key.EventId, key.EventPartId, key.OptionNumber)] = budget;
            }
        }
        return budgets;
    }

    public static IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> Merge(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? first,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? second
    )
    {
        var merged = first == null
            ? new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>()
            : first
                .Where(pair => IsUsableKey(pair.Key) && pair.Value.IsValid)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
        if (second != null)
        {
            foreach ((NetherInteractiveEventOptionKey key, NetherEventProcurementBudget budget) in second)
            {
                if (IsUsableKey(key) && budget.IsValid)
                    merged[key] = budget;
            }
        }
        return merged;
    }

    private static bool IsUsableKey(NetherInteractiveEventOptionKey key) =>
        key.EventId > 0 && key.EventPartId > 0 && key.OptionNumber > 0;
}


/// <summary>
/// Production wiring for the safety pipeline:
/// runtime master/HP/code observations → battle projection → full route-safety context → route
/// planner.  It intentionally owns no Unity/reflection/API operation, which makes the same
/// Controller decision chain executable in characterization tests.
/// </summary>
internal sealed class NetherRouteSafetyProductionCoordinator
{
    private readonly record struct PostSelectionErosionCollapseRequest(
        IReadOnlyDictionary<long, NetherInteractiveOptionProjection>? SafeOptions,
        int MinEntryErosion,
        int MaxEntryErosion,
        int CurrentMaxErosionPoint,
        int PeakAtEntry,
        IReadOnlyList<NetherErosionModifier> ErosionModifiers,
        IReadOnlyList<NetherErosionModifier> OptimisticLowerModifiers,
        int ErosionLimit,
        // Nether1 ends the run at 100 (evaluated downstream by NetherFloorSafetyEvaluator against HardErosionLimit = 100).
        // Nether2 crosses 100% into Happening Codes and enforces N2MaxErosionLimit (1..999) directly during range collapse.
        bool EnforceNether2MaxLimit,
        NetherRunKind RunKind,
        int DifficultyErosionBonus
    );

    private bool TryCollapsePostSelectionErosionRange(
        PostSelectionErosionCollapseRequest request,
        out int minFinalErosion,
        out int maxFinalErosion
    )
    {
        minFinalErosion = int.MaxValue;
        maxFinalErosion = int.MinValue;
        if (request.SafeOptions == null || request.SafeOptions.Count == 0)
            return false;

        foreach (NetherInteractiveOptionProjection option in request.SafeOptions.Values)
        {
            int optionMin;
            int optionMax;
            if (option.StartsBattleAfterSelection
                && option.PostBattleMinimumErosion.HasValue
                && option.PostBattleMaximumErosion.HasValue)
            {
                optionMin = option.PostBattleMinimumErosion.Value;
                optionMax = option.PostBattleMaximumErosion.Value;
                if (request.EnforceNether2MaxLimit && optionMax > request.ErosionLimit)
                    return false;
            }
            else
            {
                NetherErosionProjection stepMax = _erosionPolicy.ProjectEffects(
                    request.MaxEntryErosion,
                    option.ExpectedEffects,
                    request.ErosionModifiers,
                    request.ErosionLimit,
                    isMandatoryBoss: false,
                    request.RunKind,
                    request.PeakAtEntry
                );
                if (!stepMax.IsAllowed || (request.EnforceNether2MaxLimit && stepMax.ProjectedErosion > request.ErosionLimit))
                    return false;

                NetherErosionProjection stepMin = _erosionPolicy.ProjectEffects(
                    request.MinEntryErosion,
                    option.ExpectedEffects,
                    request.OptimisticLowerModifiers,
                    request.ErosionLimit,
                    isMandatoryBoss: false,
                    request.RunKind,
                    Math.Max(request.CurrentMaxErosionPoint, request.MinEntryErosion)
                );
                if (stepMin.PauseReason is NetherPauseReason.UnknownEffect or NetherPauseReason.InvalidConfiguration)
                    return false;

                optionMax = stepMax.ProjectedErosion;
                optionMin = stepMin.ProjectedErosion;
                if (option.StartsBattleAfterSelection)
                {
                    (int minBattleBase, int maxBattleBase) = request.RunKind == NetherRunKind.Nether2
                        ? NetherBattleRouteProjectionBuilder.ResolveNether2BattleErosionRange(request.DifficultyErosionBonus)
                        : (5, 5);
                    NetherErosionProjection battleMax = _erosionPolicy.ProjectBattle(
                        optionMax,
                        maxBattleBase,
                        request.ErosionModifiers,
                        request.ErosionLimit,
                        isMandatoryBoss: false,
                        request.RunKind,
                        Math.Max(request.PeakAtEntry, optionMax)
                    );
                    if (!battleMax.IsAllowed || (request.EnforceNether2MaxLimit && battleMax.ProjectedErosion > request.ErosionLimit))
                        return false;
                    NetherErosionProjection battleMin = _erosionPolicy.ProjectBattle(
                        optionMin,
                        minBattleBase,
                        request.OptimisticLowerModifiers,
                        request.ErosionLimit,
                        isMandatoryBoss: false,
                        request.RunKind,
                        Math.Max(request.CurrentMaxErosionPoint, optionMin)
                    );
                    if (battleMin.PauseReason is NetherPauseReason.UnknownEffect or NetherPauseReason.InvalidConfiguration)
                        return false;
                    optionMax = battleMax.ProjectedErosion;
                    optionMin = battleMin.ProjectedErosion;
                }
            }

            minFinalErosion = Math.Min(minFinalErosion, optionMin);
            maxFinalErosion = Math.Max(maxFinalErosion, optionMax);
        }

        return minFinalErosion != int.MaxValue && maxFinalErosion != int.MinValue;
    }
    private const int HardErosionLimit = 100;
    // Server battle settlement currently starts from +5 erosion. Active Nether-code
    // addition/rate effects are applied by NetherErosionPolicy, so the effective result can
    // still be 0, 10, or another value. MNetherMapFloors.min/max_erosion_point are map-row
    // generation eligibility bounds and must never replace this battle cost.
    private const int BattleBaseErosionIncrease = 5;
    private readonly NetherBattleRouteProjectionBuilder _battleProjectionBuilder = new();
    private readonly NetherFloorMasterBoundsMapper _floorBoundsMapper = new();
    private readonly NetherRouteSafetyContextBuilder _contextBuilder = new();
    private readonly NetherRoutePlanner _routePlanner = new();
    private readonly NetherRankFiveKeyProcurementPolicy _rankFiveKeyProcurementPolicy = new();
    private readonly NetherErosionPolicy _erosionPolicy = new();
    private readonly NetherRouteHorizonSafetyPolicy _horizonSafetyPolicy = new();

    private readonly record struct RankFiveBattleEntryProjection(
        int? MaximumBattleEntryErosionPoint,
        bool RecoveryToSeventyOrBelowCertainBeforeNextBattle
    );

    private readonly record struct RecoveryBranchSimulation(
        bool IsKnown,
        bool IsSafe,
        string Detail
    );

    public NetherProductionRouteSafetyPlan Plan(
        NetherSnapshot snapshot,
        int effectiveMaximumDepth,
        NetherAutoClimbSettings settings,
        NetherRuntimeRouteSafetyData runtime,
        NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry = null
    )
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        if (runtime == null)
            throw new ArgumentNullException(nameof(runtime));

        NetherProductionRouteSafetyPlan strict = PlanWithSettings(
            snapshot,
            effectiveMaximumDepth,
            settings,
            runtime,
            interactivePreEntry
        );
        if (strict.Route.HasSelection)
            return strict;

        bool canRelaxHp = settings.MinimumCharacterHpPermille > 0 && CanAttemptHpFallback(strict);
        bool canRelaxNether2Erosion = snapshot.RunKind == NetherRunKind.Nether2
            && settings.Nether2MaxErosionLimit < 999
            && CanAttemptNether2ErosionFallback(strict);

        if (canRelaxHp)
        {
            NetherProductionRouteSafetyPlan hpRelaxed = PlanWithSettings(
                snapshot,
                effectiveMaximumDepth,
                settings with { MinimumCharacterHpPermille = 0 },
                runtime,
                interactivePreEntry
            );
            if (hpRelaxed.Route.HasSelection)
            {
                return hpRelaxed with
                {
                    Route = hpRelaxed.Route with
                    {
                        UsedHpFallback = true,
                        SafetyFallbackDetail = "hp-soft-fallback",
                    },
                };
            }
        }

        if (canRelaxNether2Erosion)
        {
            NetherProductionRouteSafetyPlan erosionRelaxed = PlanWithSettings(
                snapshot,
                effectiveMaximumDepth,
                settings with { Nether2MaxErosionLimit = 999 },
                runtime,
                interactivePreEntry
            );
            if (erosionRelaxed.Route.HasSelection)
            {
                return erosionRelaxed with
                {
                    Route = erosionRelaxed.Route with
                    {
                        UsedNether2ErosionFallback = true,
                        SafetyFallbackDetail = "nether2-erosion-soft-fallback",
                    },
                };
            }
        }

        if (canRelaxHp && canRelaxNether2Erosion)
        {
            NetherProductionRouteSafetyPlan combinedRelaxed = PlanWithSettings(
                snapshot,
                effectiveMaximumDepth,
                settings with
                {
                    MinimumCharacterHpPermille = 0,
                    Nether2MaxErosionLimit = 999,
                },
                runtime,
                interactivePreEntry
            );
            if (combinedRelaxed.Route.HasSelection)
            {
                return combinedRelaxed with
                {
                    Route = combinedRelaxed.Route with
                    {
                        UsedHpFallback = true,
                        UsedNether2ErosionFallback = true,
                        SafetyFallbackDetail = "hp-soft-fallback;nether2-erosion-soft-fallback",
                    },
                };
            }
        }

        return strict;
    }

    private static bool CanAttemptHpFallback(NetherProductionRouteSafetyPlan strict)
    {
        if (strict.Route.PauseReason is NetherPauseReason.UnknownFloor
            or NetherPauseReason.TargetReachedOutsideCheckpoint)
        {
            return false;
        }
        if (strict.Route.PauseReason is NetherPauseReason.UnsafeHp
            or NetherPauseReason.NoSafeRoute)
        {
            return true;
        }
        return strict.Route.Audit.Any(item =>
            item.Reason == "unsafe-hp"
            || item.FirstFailingHardGate == NetherRouteCandidateHardGate.HpSafety
            || item.Detail.Contains("combat-preentry-hp-below-safety-floor", StringComparison.Ordinal)
            || item.Detail.Contains("optional-battle-hp-floor", StringComparison.Ordinal)
            || item.Detail.Contains("event-option-hp-below-minimum", StringComparison.Ordinal)
            || item.Detail.Contains("known-no-terminal-path", StringComparison.Ordinal)
            || strict.Context.DiagnosticDetail(item.FloorId).Contains("known-no-terminal-path", StringComparison.Ordinal)
            || strict.Context.DiagnosticDetail(item.FloorId).Contains("optional-battle-hp-floor", StringComparison.Ordinal)
        ) || strict.Context.HorizonRejectionByFloorId.Values.Any(r =>
            r.Contains("combat-preentry-hp-below-safety-floor", StringComparison.Ordinal)
        ) || strict.Context.HorizonEvaluationByFloorId.Values.Any(h =>
            h.RejectionDetail.Contains("combat-preentry-hp-below-safety-floor", StringComparison.Ordinal)
        );
    }

    private static bool CanAttemptNether2ErosionFallback(NetherProductionRouteSafetyPlan strict)
    {
        if (strict.Route.PauseReason is NetherPauseReason.UnknownFloor
            or NetherPauseReason.TargetReachedOutsideCheckpoint)
        {
            return false;
        }
        if (strict.Route.PauseReason is NetherPauseReason.UnsafeErosion
            or NetherPauseReason.NoSafeRoute)
        {
            return true;
        }
        return strict.Route.Audit.Any(item =>
            item.Reason == "terminal-erosion-100"
            || item.FirstFailingHardGate == NetherRouteCandidateHardGate.TerminalErosion
            || item.Detail.Contains("lethal-erosion", StringComparison.Ordinal)
            || item.Detail.Contains("optional-soft-erosion-limit", StringComparison.Ordinal)
            || item.Detail.Contains("known-no-terminal-path", StringComparison.Ordinal)
            || strict.Context.DiagnosticDetail(item.FloorId).Contains("known-no-terminal-path", StringComparison.Ordinal)
            || strict.Context.DiagnosticDetail(item.FloorId).Contains("optional-soft-erosion-limit", StringComparison.Ordinal)
        ) || strict.Context.HorizonRejectionByFloorId.Values.Any(r =>
            r.Contains("lethal-erosion", StringComparison.Ordinal)
        ) || strict.Context.HorizonEvaluationByFloorId.Values.Any(h =>
            h.RejectionDetail.Contains("lethal-erosion", StringComparison.Ordinal)
        );
    }

    private NetherProductionRouteSafetyPlan PlanWithSettings(
        NetherSnapshot snapshot,
        int effectiveMaximumDepth,
        NetherAutoClimbSettings settings,
        NetherRuntimeRouteSafetyData runtime,
        NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry
    )
    {

        IReadOnlyList<NetherFloorNode> serverFloors = snapshot.Floors ?? Array.Empty<NetherFloorNode>();
        HashSet<long> necessaryTerminalIds = ResolveNecessaryTerminalFloorIds(serverFloors);
        HashSet<long> exactCombatPreEntryIds = ResolveCombatNodesBeforeFirstUnsettledBattle(
            snapshot,
            serverFloors
        );
        NetherRuntimeInteractivePreEntryInputsResult? effectiveInteractivePreEntry = interactivePreEntry;
        NetherRouteSafetyContext context = BuildFloorInputsAndContext(
            snapshot,
            serverFloors,
            necessaryTerminalIds,
            exactCombatPreEntryIds,
            effectiveMaximumDepth,
            settings,
            runtime,
            effectiveInteractivePreEntry,
            out Dictionary<long, NetherBattleRouteProjection> combatProjections
        );

        if (effectiveInteractivePreEntry is { IsSuccess: true }
            && effectiveInteractivePreEntry.ByFloorNodeId.Count > 0)
        {
            ApplyHorizonLookaheadEventFallback(
                snapshot,
                serverFloors,
                necessaryTerminalIds,
                exactCombatPreEntryIds,
                effectiveMaximumDepth,
                settings,
                runtime,
                ref effectiveInteractivePreEntry,
                ref context,
                ref combatProjections
            );
        }

        context = context with
        {
            StrategySettings = settings,
        };
        NetherRankFiveKeyProcurementDecision[] horizonProcurementDecisions =
            EvaluateRankFiveHorizonDecisions(snapshot, context, serverFloors, runtime.VisibleMap);
        context = context with
        {
            MandatoryRankFiveKeyObjectiveNodeIds = horizonProcurementDecisions
                .Where(decision => decision.IsKnown && decision.HasMandatoryObjective)
                .Select(decision => decision.Objective.ObjectiveNodeId)
                .Where(nodeId => nodeId > 0)
                .ToHashSet(),
            StrategyMode = settings.StrategyMode,
            PrimaryResearchFamily = settings.ResearchPrimaryFamily,
            ResearchIncomplete = runtime.ResearchIncomplete,
            StrategySettings = settings,
            EventProcurementCommitments = runtime.EventProcurementCommitments,
            VisibleMap = runtime.VisibleMap,
            InteractivePreEntry = effectiveInteractivePreEntry,
        };
        NetherRoutePlan route = _routePlanner.Plan(snapshot, context);
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> routeCommitments =
            BuildRouteOwnedCommitments(
                snapshot,
                route,
                context,
                runtime,
                effectiveInteractivePreEntry
            );
        bool procurementFixedPoint = false;
        // Branch-local commitments are discovered from the selected route's exact pre-entry
        // capture. They must become planner input before the authoritative route audit is built;
        // otherwise the audit records the provisional count even though the returned plan carries
        // the newly generated budgets. Replan until the route and its owned commitment map agree,
        // with a bounded fail-closed guard for an impossible oscillating capture.
        for (int iteration = 0; iteration < 4; iteration++)
        {
            if (ProcurementCommitmentsEqual(context.EventProcurementCommitments, routeCommitments))
            {
                procurementFixedPoint = true;
                break;
            }

            context = context with
            {
                EventProcurementCommitments = routeCommitments,
            };
            route = _routePlanner.Plan(snapshot, context);
            routeCommitments = BuildRouteOwnedCommitments(
                snapshot,
                route,
                context,
                runtime,
                effectiveInteractivePreEntry
            );
        }
        if (!procurementFixedPoint
            && ProcurementCommitmentsEqual(context.EventProcurementCommitments, routeCommitments))
        {
            procurementFixedPoint = true;
        }
        if (!procurementFixedPoint)
        {
            route = route with
            {
                SelectedNode = null,
                SelectedPathNodeIds = Array.Empty<long>(),
                BranchIdentity = null,
                PauseReason = NetherPauseReason.UnknownMasterData,
                PauseDetail = "route-owned-procurement-fixed-point-unavailable",
            };
            routeCommitments = new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
            context = context with
            {
                EventProcurementCommitments = routeCommitments,
            };
        }
        if (context.VisibleMap != null && route.OptimalHorizonByFloorId.Count > 0)
        {
            var syncedHorizons = new Dictionary<long, NetherRouteHorizonSafetyEvaluation>(
                context.HorizonEvaluationByFloorId
            );
            foreach ((long floorId, NetherRouteHorizonSafetyEvaluation optimal) in route.OptimalHorizonByFloorId)
            {
                if (optimal != null)
                    syncedHorizons[floorId] = optimal;
            }
            context = context with
            {
                HorizonEvaluationByFloorId = syncedHorizons,
            };
        }
        NetherRankFiveKeyProcurementDecision rankFiveProcurement = EvaluateRankFiveSelectedRoute(
            snapshot,
            context,
            serverFloors,
            runtime.VisibleMap,
            route.SelectedPathNodeIds
        );
        IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> recoveryBranchSafety =
            BuildRecoveryBranchSafetyEvidence(
                context,
                route,
                effectiveInteractivePreEntry,
                runtime.RecoveryTransformEligibility,
                snapshot.DifficultyErosionBonus,
                runtime.ActiveCodeErosion
            );
        var payloads = new Dictionary<long, NetherBattleProjectionPayload>();
        if (route.SelectedNode is { } selectedNode
            && IsCombat(selectedNode.NodeType)
            && context.IsHardSafe(selectedNode.NodeId)
            && combatProjections.TryGetValue(selectedNode.NodeId, out NetherBattleRouteProjection? selectedProjection)
            && selectedProjection != null)
        {
            payloads[selectedNode.NodeId] = CreatePayload(
                snapshot,
                selectedNode,
                selectedProjection,
                runtime.ActiveCodeErosion.CodeHash
            );
        }
        return new NetherProductionRouteSafetyPlan
        {
            Route = route,
            Context = context,
            BattleProjectionByFloorId = payloads,
            EventProcurementCommitments = routeCommitments,
            RouteIdentity = route.BranchIdentity,
            RankFiveKeyProcurement = rankFiveProcurement,
            RecoveryBranchSafetyByPartId = recoveryBranchSafety,
            RecoveryTransformEligibility = runtime.RecoveryTransformEligibility,
            EffectiveInteractivePreEntry = effectiveInteractivePreEntry,
        };
    }

    private NetherRouteSafetyContext BuildFloorInputsAndContext(
        NetherSnapshot snapshot,
        IReadOnlyList<NetherFloorNode> serverFloors,
        HashSet<long> necessaryTerminalIds,
        HashSet<long> exactCombatPreEntryIds,
        int effectiveMaximumDepth,
        NetherAutoClimbSettings settings,
        NetherRuntimeRouteSafetyData runtime,
        NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry,
        out Dictionary<long, NetherBattleRouteProjection> combatProjections
    )
    {
        var floorInputs = new List<NetherRouteSafetyFloorInput>(serverFloors.Count);
        var safeExitKnown = new Dictionary<long, bool>();
        combatProjections = new Dictionary<long, NetherBattleRouteProjection>();

        foreach (NetherFloorNode floor in serverFloors)
        {
            if (floor == null || floor.FloorId <= 0 || floor.NodeId <= 0)
                continue;

            bool necessaryTerminal = necessaryTerminalIds.Contains(floor.NodeId);
            if (!IsCombat(floor.NodeType))
            {
                if (TryBuildInteractiveSafetyInput(
                        snapshot,
                        floor,
                        settings,
                        interactivePreEntry,
                        runtime.ActiveCodeErosion,
                        out NetherFloorSafetyInput interactiveInput,
                        out NetherInteractiveWorstCaseProjection interactiveProjection,
                        out NetherRouteHpRule hpRule,
                        out bool startsBattleAfterSelection
                    ))
                {
                    floorInputs.Add(new NetherRouteSafetyFloorInput(
                        floor,
                        interactiveInput,
                        ProjectedHpDelta: interactiveProjection.HpDelta,
                        SafeCodeOpportunity: 0
                    )
                    {
                        Detail = "interactive:known",
                        HpRule = hpRule,
                        StartsBattleAfterSelection = startsBattleAfterSelection,
                    });
                    safeExitKnown[floor.NodeId] = true;
                }
                else
                {
                    floorInputs.Add(new NetherRouteSafetyFloorInput(
                        floor,
                        UnknownInput(snapshot, floor, necessaryTerminal),
                        ProjectedHpDelta: null,
                        SafeCodeOpportunity: null
                    )
                    {
                        Detail = DescribeInteractiveFailure(floor, interactivePreEntry),
                    });
                    safeExitKnown[floor.NodeId] = false;
                }
                continue;
            }

            NetherBattleRouteProjection projection = BuildCombatProjection(
                snapshot,
                floor,
                necessaryTerminal,
                settings,
                runtime
            );
            NetherFloorSafetyInput evaluationInput = projection.EvaluatorInput
                ?? UnknownInput(snapshot, floor, necessaryTerminal);
            bool hasExactPreEntryHp = exactCombatPreEntryIds.Contains(floor.NodeId);
            floorInputs.Add(new NetherRouteSafetyFloorInput(
                floor,
                evaluationInput,
                ProjectedHpDelta: null,
                SafeCodeOpportunity: projection.EvaluatorInput == null ? null : 0
            )
            {
                Detail = DescribeCombatInputs(floor, runtime, projection),
                HasExactPreEntryHpEvidence = hasExactPreEntryHp,
            });
            safeExitKnown[floor.NodeId] = projection.EvaluatorInput != null;

            if (hasExactPreEntryHp)
                combatProjections[floor.NodeId] = projection;
        }

        return _contextBuilder.Build(new NetherRouteSafetyContextBuilderInput(
            Floors: floorInputs,
            NecessaryTerminalFloorIds: necessaryTerminalIds,
            SafeExitKnownByFloorId: safeExitKnown,
            MaximumFloorLevel: effectiveMaximumDepth
        )
        {
            StrategyMode = settings.StrategyMode,
            PrimaryResearchFamily = settings.ResearchPrimaryFamily,
            RunKind = snapshot.RunKind,
            MaxErosionPointPeak = snapshot.MaxErosionPoint,
        });
    }

    private void ApplyHorizonLookaheadEventFallback(
        NetherSnapshot snapshot,
        IReadOnlyList<NetherFloorNode> serverFloors,
        HashSet<long> necessaryTerminalIds,
        HashSet<long> exactCombatPreEntryIds,
        int effectiveMaximumDepth,
        NetherAutoClimbSettings settings,
        NetherRuntimeRouteSafetyData runtime,
        ref NetherRuntimeInteractivePreEntryInputsResult effectivePreEntry,
        ref NetherRouteSafetyContext context,
        ref Dictionary<long, NetherBattleRouteProjection> combatProjections
    )
    {
        const int MaxFallbackStepsPerCandidate = 8;
        List<NetherFloorNode> frontier = ResolveActiveFrontierCandidates(snapshot, serverFloors);
        if (frontier.Count == 0)
            return;

        Dictionary<long, NetherFloorNode> floorByNodeId = serverFloors
            .Where(floor => floor != null && floor.NodeId > 0)
            .GroupBy(floor => floor.NodeId)
            .ToDictionary(group => group.Key, group => group.First());

        var childrenByNodeId = new Dictionary<long, List<long>>();
        foreach (NetherFloorNode floor in serverFloors)
        {
            if (floor == null || floor.NodeId <= 0 || floor.PreviousFloorIds == null)
                continue;
            foreach (long prevId in floor.PreviousFloorIds)
            {
                if (prevId <= 0)
                    continue;
                if (!childrenByNodeId.TryGetValue(prevId, out List<long>? children))
                {
                    children = new List<long>();
                    childrenByNodeId[prevId] = children;
                }
                if (!children.Contains(floor.NodeId))
                    children.Add(floor.NodeId);
            }
        }

        NetherRouteSafetyContext initialContext = context;
        var eligibleFrontierIds = frontier
            .Where(node => initialContext.EligibleHorizons(node.NodeId).Count > 0)
            .Select(node => node.NodeId)
            .ToHashSet();

        foreach (NetherFloorNode candidate in frontier)
        {
            if (eligibleFrontierIds.Contains(candidate.NodeId))
                continue;

            List<long> reachableEventIds = CollectReachableEventNodeIds(
                candidate.NodeId,
                floorByNodeId,
                childrenByNodeId
            );
            if (reachableEventIds.Count == 0)
                continue;

            NetherRuntimeInteractivePreEntryInputsResult trialPreEntry = effectivePreEntry;
            NetherRouteSafetyContext trialContext = context;
            Dictionary<long, NetherBattleRouteProjection> trialCombatProjections = combatProjections;
            bool becameEligible = false;

            for (int step = 0; step < MaxFallbackStepsPerCandidate; step++)
            {
                if (!TryDowngradeOneReachableEventOption(
                        snapshot,
                        settings,
                        runtime,
                        reachableEventIds,
                        trialPreEntry,
                        out NetherRuntimeInteractivePreEntryInputsResult downgradedPreEntry
                    ))
                {
                    break;
                }

                trialPreEntry = downgradedPreEntry;
                trialContext = BuildFloorInputsAndContext(
                    snapshot,
                    serverFloors,
                    necessaryTerminalIds,
                    exactCombatPreEntryIds,
                    effectiveMaximumDepth,
                    settings,
                    runtime,
                    trialPreEntry,
                    out trialCombatProjections
                );

                bool preservesPreviouslyEligible = eligibleFrontierIds.All(
                    id => trialContext.EligibleHorizons(id).Count > 0
                );
                if (!preservesPreviouslyEligible)
                    break;

                if (trialContext.EligibleHorizons(candidate.NodeId).Count > 0)
                {
                    becameEligible = true;
                    break;
                }
            }

            if (becameEligible)
            {
                effectivePreEntry = trialPreEntry;
                context = trialContext;
                combatProjections = trialCombatProjections;
                eligibleFrontierIds.Add(candidate.NodeId);
            }
        }
    }

    private static List<NetherFloorNode> ResolveActiveFrontierCandidates(
        NetherSnapshot snapshot,
        IReadOnlyList<NetherFloorNode> serverFloors
    )
    {
        var validFloors = serverFloors
            .Where(floor => floor != null && floor.FloorId > 0 && floor.NodeId > 0 && floor.IsUnlocked)
            .ToList();
        if (validFloors.Count == 0)
            return new List<NetherFloorNode>();

        if (snapshot.CurrentNodeId > 0)
        {
            var nextByNode = validFloors
                .Where(floor => floor.PreviousFloorIds != null
                    && floor.PreviousFloorIds.Contains(snapshot.CurrentNodeId))
                .ToList();
            if (nextByNode.Count > 0)
                return nextByNode;

            var current = validFloors
                .Where(floor => floor.NodeId == snapshot.CurrentNodeId)
                .ToList();
            if (current.Count > 0)
                return current;
        }

        if (snapshot.CurrentFloorId > 0)
        {
            var nextByFloor = validFloors
                .Where(floor => floor.PreviousFloorIds != null
                    && floor.PreviousFloorIds.Contains(snapshot.CurrentFloorId))
                .ToList();
            if (nextByFloor.Count > 0)
                return nextByFloor;
        }

        int minLevel = validFloors.Min(floor => floor.FloorLevel);
        return validFloors
            .Where(floor => floor.PreviousFloorIds == null || floor.PreviousFloorIds.Count == 0 || floor.FloorLevel == minLevel)
            .ToList();
    }

    private static List<long> CollectReachableEventNodeIds(
        long startNodeId,
        IReadOnlyDictionary<long, NetherFloorNode> floorByNodeId,
        IReadOnlyDictionary<long, List<long>> childrenByNodeId
    )
    {
        var result = new List<long>();
        var visited = new HashSet<long> { startNodeId };
        var queue = new Queue<long>();
        queue.Enqueue(startNodeId);
        while (queue.Count > 0)
        {
            long nodeId = queue.Dequeue();
            if (floorByNodeId.TryGetValue(nodeId, out NetherFloorNode? node)
                && node.NodeType == NetherFloorNodeType.Event)
            {
                result.Add(nodeId);
            }
            if (!childrenByNodeId.TryGetValue(nodeId, out List<long>? children))
                continue;
            foreach (long childId in children)
            {
                if (visited.Add(childId))
                    queue.Enqueue(childId);
            }
        }
        return result;
    }

    private static bool TryDowngradeOneReachableEventOption(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        NetherRuntimeRouteSafetyData runtime,
        IReadOnlyList<long> reachableEventIds,
        NetherRuntimeInteractivePreEntryInputsResult currentPreEntry,
        out NetherRuntimeInteractivePreEntryInputsResult updatedPreEntry
    )
    {
        updatedPreEntry = currentPreEntry;
        var eventPolicy = new NetherEventPolicy();

        foreach (long eventNodeId in reachableEventIds)
        {
            if (!currentPreEntry.ByFloorNodeId.TryGetValue(eventNodeId, out NetherRuntimeInteractivePreEntryCaptureResult? capture)
                || capture is not { IsCaptured: true, Safety: { IsSafe: true } safety })
            {
                continue;
            }

            foreach ((long eventId, int currentOptionNumber) in safety.SafeOptionNumberByEventId.OrderBy(pair => pair.Key))
            {
                if (!safety.SafeOptionProjectionByEventId.TryGetValue(eventId, out NetherInteractiveOptionProjection? currentProjection)
                    || currentProjection == null)
                {
                    continue;
                }

                var eventEntries = safety.OptionProjectionByKey
                    .Where(pair => pair.Key.EventId == eventId && pair.Value != null)
                    .ToList();
                var alternatives = eventEntries
                    .Where(pair =>
                        !(pair.Key.EventPartId == currentProjection.EventPartId
                            && pair.Key.OptionNumber == currentOptionNumber)
                        && pair.Value.IsKnown
                        && pair.Value.HasRouteSafetyEvidence
                        && pair.Value.RouteSafetyAllowed
                        && (pair.Value.ErosionDelta < currentProjection.ErosionDelta
                            || pair.Value.HpDelta > currentProjection.HpDelta))
                    .ToList();
                if (alternatives.Count == 0)
                    continue;

                // Mark the failing selected option disallowed for downstream horizon safety.
                var newOptionProjectionByKey = new Dictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>(
                    safety.OptionProjectionByKey
                );
                var currentKey = new NetherInteractiveEventOptionKey(
                    eventId,
                    currentProjection.EventPartId,
                    currentOptionNumber
                );
                if (newOptionProjectionByKey.TryGetValue(currentKey, out NetherInteractiveOptionProjection? existingCurrent))
                {
                    newOptionProjectionByKey[currentKey] = existingCurrent with
                    {
                        RouteSafetyAllowed = false,
                        IsSelected = false,
                        FirstFailingHardGate = NetherInteractiveOptionHardGate.RouteSafety,
                        RouteSafetyUnknownReason = "event-option-downstream-horizon-unsafe",
                    };
                }

                // Rank remaining allowed options via NetherEventPolicy.DecideEvent to preserve strategy order.
                var remainingOptions = new List<NetherEventOption>();
                var keyByOptionNumber = new Dictionary<int, NetherInteractiveEventOptionKey>();
                foreach ((NetherInteractiveEventOptionKey key, NetherInteractiveOptionProjection proj) in eventEntries)
                {
                    if (key == currentKey)
                        continue;
                    if (!proj.IsKnown || !proj.HasRouteSafetyEvidence || !proj.RouteSafetyAllowed)
                        continue;
                    remainingOptions.Add(new NetherEventOption(key.OptionNumber, proj.ExpectedEffects ?? Array.Empty<NetherEffect>())
                    {
                        EventId = key.EventId,
                        EventPartId = key.EventPartId,
                    });
                    keyByOptionNumber[key.OptionNumber] = key;
                }
                if (remainingOptions.Count == 0)
                    continue;

                NetherEventStrategyEvidence? strategyEvidence =
                    NetherInteractiveFloorPreEntrySafety.BuildPreEntryStrategyEvidence(
                        settings,
                        capture.Input?.ResearchIncomplete
                    );
                IReadOnlyList<NetherErosionModifier> modifiers = runtime.ActiveCodeErosion?.ErosionProjectionKnown == true
                    && NetherCodeEffectModifierMapper.TryMapModifiers(
                        runtime.ActiveCodeErosion.ErosionEffects,
                        out IReadOnlyList<NetherErosionModifier>? mappedModifiers,
                        out _
                    )
                    && mappedModifiers != null
                    ? mappedModifiers
                    : Array.Empty<NetherErosionModifier>();

                NetherEventDecision chosen = eventPolicy.DecideEvent(
                    snapshot,
                    remainingOptions,
                    settings,
                    modifiers,
                    strategyEvidence: strategyEvidence
                );
                NetherInteractiveEventOptionKey chosenKey;
                if (chosen.Kind == NetherEventDecisionKind.Select
                    && keyByOptionNumber.TryGetValue(chosen.OptionNumber, out NetherInteractiveEventOptionKey rankedKey))
                {
                    chosenKey = rankedKey;
                }
                else
                {
                    chosenKey = alternatives
                        .OrderBy(pair => pair.Value.ErosionDelta)
                        .ThenByDescending(pair => pair.Value.HpDelta)
                        .ThenBy(pair => pair.Key.OptionNumber)
                        .First()
                        .Key;
                }

                NetherInteractiveOptionProjection chosenProjection = newOptionProjectionByKey[chosenKey] with
                {
                    IsSelected = true,
                };
                newOptionProjectionByKey[chosenKey] = chosenProjection;

                var newSafeOptionNumberByEventId = new Dictionary<long, int>(safety.SafeOptionNumberByEventId)
                {
                    [eventId] = chosenKey.OptionNumber,
                };
                var newSafeOptionProjectionByEventId = new Dictionary<long, NetherInteractiveOptionProjection>(
                    safety.SafeOptionProjectionByEventId
                )
                {
                    [eventId] = chosenProjection,
                };
                int worstErosion = newSafeOptionProjectionByEventId.Values.Max(p => p.ErosionDelta);
                int worstHp = newSafeOptionProjectionByEventId.Values.Min(p => p.HpDelta);
                var newSafety = safety with
                {
                    SafeOptionNumberByEventId = newSafeOptionNumberByEventId,
                    SafeOptionProjectionByEventId = newSafeOptionProjectionByEventId,
                    OptionProjectionByKey = newOptionProjectionByKey,
                    WorstCaseProjection = new NetherInteractiveWorstCaseProjection(worstErosion, worstHp),
                };

                var newByFloorNodeId = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>(
                    currentPreEntry.ByFloorNodeId
                )
                {
                    [eventNodeId] = capture with { Safety = newSafety },
                };
                updatedPreEntry = currentPreEntry with { ByFloorNodeId = newByFloorNodeId };
                return true;
            }
        }
        return false;
    }

    private static IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        BuildRouteOwnedCommitments(
            NetherSnapshot snapshot,
            NetherRoutePlan route,
            NetherRouteSafetyContext context,
            NetherRuntimeRouteSafetyData runtime,
            NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry
        )
    {
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> runtimeCommitments =
            runtime.RouteIdentity is { } runtimeIdentity
                && route.BranchIdentity is { } routeIdentity
                && runtimeIdentity == routeIdentity
                ? runtime.EventProcurementCommitments
                : runtime.RouteIdentity == null
                    ? runtime.EventProcurementCommitments
                    : new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> routeCommitments =
            NetherRouteOwnedEventProcurementProducer.Merge(
                runtimeCommitments,
                NetherRouteOwnedEventProcurementProducer.FromInteractivePreEntry(
                    snapshot,
                    route,
                    interactivePreEntry
                )
            );
        return NetherRouteOwnedEventProcurementProducer.Merge(
            routeCommitments,
            NetherRouteOwnedEventProcurementProducer.FromSelectedVisibleBranch(
                snapshot,
                route,
                context,
                interactivePreEntry,
                runtime.VisibleMap
            )
        );
    }

    private static bool ProcurementCommitmentsEqual(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? first,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? second
    )
    {
        if (first == null || second == null || first.Count != second.Count)
            return first == null && second == null;
        foreach ((NetherInteractiveEventOptionKey key, NetherEventProcurementBudget budget) in first)
        {
            if (!second.TryGetValue(key, out NetherEventProcurementBudget other)
                || other != budget)
                return false;
        }
        return true;
    }

    private NetherRankFiveKeyProcurementDecision[] EvaluateRankFiveHorizonDecisions(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        IReadOnlyList<NetherFloorNode> floors,
        NetherStrategyVisibleMapEvidence? visibleMap
    )
    {
        if (visibleMap == null || visibleMap.ContentRows == null)
            return Array.Empty<NetherRankFiveKeyProcurementDecision>();
        IEnumerable<NetherRouteHorizonSafetyEvaluation> horizons =
            context.EligibleHorizonsByFloorId.Count > 0
                ? context.EligibleHorizonsByFloorId.Values.SelectMany(list => list)
                : context.HorizonEvaluationByFloorId.Values;
        return horizons
            .Where(horizon => horizon != null && horizon.IsEligible && horizon.Steps.Count > 0)
            .Select(horizon => EvaluateRankFivePath(
                snapshot,
                context,
                floors,
                visibleMap,
                horizon.Steps.Select(step => step.NodeId).ToArray()
            ))
            .ToArray();
    }

    private NetherRankFiveKeyProcurementDecision EvaluateRankFiveSelectedRoute(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        IReadOnlyList<NetherFloorNode> floors,
        NetherStrategyVisibleMapEvidence? visibleMap,
        IReadOnlyList<long> selectedPathNodeIds
    ) => selectedPathNodeIds == null || selectedPathNodeIds.Count < 2
        ? NetherRankFiveKeyProcurementDecision.Unknown("rank-five-selected-safe-branch-unavailable")
        : EvaluateRankFivePath(snapshot, context, floors, visibleMap, selectedPathNodeIds);

    private NetherRankFiveKeyProcurementDecision EvaluateRankFivePath(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        IReadOnlyList<NetherFloorNode> floors,
        NetherStrategyVisibleMapEvidence? visibleMap,
        IReadOnlyList<long> path
    )
    {
        if (visibleMap == null || path == null || path.Count < 2)
            return NetherRankFiveKeyProcurementDecision.Unknown("rank-five-selected-safe-branch-unavailable");
        RankFiveBattleEntryProjection battleEntry = ProjectRankFiveBattleEntry(
            context,
            floors,
            visibleMap,
            path
        );
        return _rankFiveKeyProcurementPolicy.Evaluate(new NetherRankFiveKeyProcurementInput(
            snapshot.NetherGold,
            snapshot.TreasureKeyCount,
            snapshot.Characters
                .Where(character => character.IsActive)
                .Select(character => character.HpPermille)
                .ToArray(),
            path,
            context.HardSafeByFloorId
                .Where(pair => pair.Value)
                .Select(pair => pair.Key)
                .ToHashSet(),
            floors,
            visibleMap.ContentRows
        )
        {
            AlreadyEnteredNodeId = snapshot.CurrentNodeId > 0
                ? snapshot.CurrentNodeId
                : snapshot.CurrentFloorId,
            EffectiveTreasureMode = context.StrategySettings?.EffectiveTreasureMode(snapshot.RunKind)
                ?? NetherTreasureMode.KeyOnly,
            MaximumBattleEntryErosionPoint = battleEntry.MaximumBattleEntryErosionPoint,
            RecoveryToSeventyOrBelowCertainBeforeNextBattle =
                battleEntry.RecoveryToSeventyOrBelowCertainBeforeNextBattle,
        });
    }

    private static RankFiveBattleEntryProjection ProjectRankFiveBattleEntry(
        NetherRouteSafetyContext context,
        IReadOnlyList<NetherFloorNode> floors,
        NetherStrategyVisibleMapEvidence visibleMap,
        IReadOnlyList<long> path
    )
    {
        if (context == null || floors == null || visibleMap?.ContentRows == null || path == null)
            return new RankFiveBattleEntryProjection(null, false);

        NetherRouteHorizonSafetyEvaluation? horizon = context.EligibleHorizonsByFloorId.Values
            .SelectMany(list => list)
            .Concat(context.HorizonEvaluationByFloorId.Values)
            .Where(candidate => candidate != null
                && candidate.IsEligible
                && candidate.HorizonSteps != null
                && candidate.HorizonSteps.Count == path.Count
                && candidate.HorizonSteps.Select(step => step.NodeId).SequenceEqual(path))
            .FirstOrDefault();
        if (horizon == null
            || horizon.HorizonSteps.Count != horizon.Steps.Count
            || horizon.HorizonSteps.Count != path.Count)
        {
            return new RankFiveBattleEntryProjection(null, false);
        }

        Dictionary<long, NetherFloorNode> floorByNodeId = floors
            .Where(floor => floor != null && floor.NodeId > 0)
            .GroupBy(floor => floor.NodeId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        if (floorByNodeId.Count != path.Distinct().Count())
            return new RankFiveBattleEntryProjection(null, false);

        int objectiveIndex = -1;
        foreach (NetherStrategyVisibleContentRow treasure in visibleMap.ContentRows.Where(row =>
            row != null
            && row.Kind == NetherStrategyVisibleContentKind.Treasure
            && row.IsKnown
            && row.NodeId > 0))
        {
            if (!NetherRankFiveKeyProcurementPolicy.TryFindRankFiveTreasureIdentity(
                    visibleMap.ContentRows,
                    treasure,
                    out _
                ))
                continue;
            int index = NetherPathIndexUtility.PathIndexOf(path, treasure.NodeId);
            if (index <= 0)
                continue;
            if (objectiveIndex >= 0)
                return new RankFiveBattleEntryProjection(null, false);
            objectiveIndex = index;
        }
        if (objectiveIndex <= 0)
            return new RankFiveBattleEntryProjection(null, false);

        var sourceMatches = new List<(int Index, NetherStrategyVisibleEventOptionEvidence Option)>();
        foreach (NetherStrategyVisibleContentRow row in visibleMap.ContentRows.Where(row =>
            row != null
            && row.Kind == NetherStrategyVisibleContentKind.Event
            && row.IsKnown))
        {
            int index = NetherPathIndexUtility.PathIndexOf(path, row.NodeId);
            if (index <= 0 || index >= objectiveIndex)
                continue;
            foreach (NetherStrategyVisibleEventOptionEvidence option in
                row.EventOptions ?? Array.Empty<NetherStrategyVisibleEventOptionEvidence>())
            {
                if (NetherRankFiveKeyProcurementPredicates.IsExactErosionPaidEventKeyOption(option))
                    sourceMatches.Add((index, option));
            }
        }
        if (sourceMatches.Count != 1)
            return new RankFiveBattleEntryProjection(null, false);

        int sourceIndex = sourceMatches[0].Index;
        int nextBattleIndex = -1;
        for (int index = sourceIndex + 1; index < path.Count; index++)
        {
            if (floorByNodeId[path[index]].NodeType is NetherFloorNodeType.Battle
                or NetherFloorNodeType.MiniBoss
                or NetherFloorNodeType.Boss)
            {
                nextBattleIndex = index;
                break;
            }
        }
        if (nextBattleIndex < 0)
            return new RankFiveBattleEntryProjection(null, false);

        int maximumBattleEntryErosion = int.MinValue;
        for (int index = nextBattleIndex; index < horizon.Steps.Count; index++)
        {
            NetherFloorNodeType nodeType = floorByNodeId[horizon.Steps[index].NodeId].NodeType;
            if (nodeType is NetherFloorNodeType.Battle
                or NetherFloorNodeType.MiniBoss
                or NetherFloorNodeType.Boss)
            {
                maximumBattleEntryErosion = Math.Max(
                    maximumBattleEntryErosion,
                    horizon.Steps[index].StartErosion
                );
            }
        }
        if (maximumBattleEntryErosion == int.MinValue)
            return new RankFiveBattleEntryProjection(null, false);

        int recoveryCeiling = context.RunKind == NetherRunKind.Nether2
            ? (context.StrategySettings?.EffectiveErosionLimit(NetherRunKind.Nether2) ?? HardErosionLimit)
            : 70;
        bool recoveredBeforeNextBattle = false;
        for (int index = sourceIndex + 1; index < nextBattleIndex; index++)
        {
            NetherRouteHorizonStep step = horizon.HorizonSteps[index];
            NetherRouteHorizonStepAudit audit = horizon.Steps[index];
            if (step.NodeType == NetherFloorNodeType.Recovery
                && step.IsConfirmedRecovery
                && audit.ProjectedErosion < audit.StartErosion
                && audit.ProjectedErosion <= recoveryCeiling)
            {
                recoveredBeforeNextBattle = true;
                break;
            }
        }
        return new RankFiveBattleEntryProjection(
            maximumBattleEntryErosion,
            maximumBattleEntryErosion <= recoveryCeiling && recoveredBeforeNextBattle
        );
    }

    private IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence>
        BuildRecoveryBranchSafetyEvidence(
            NetherRouteSafetyContext context,
            NetherRoutePlan route,
            NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry,
            NetherCodeTransformEligibilityEvidence? transformEligibility,
            int difficultyErosionBonus,
            NetherActiveCodeErosionProjection? activeCodeErosion
        )
    {
        var proofs = new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
        long selectedNodeId = route?.SelectedNode?.NodeId ?? 0;
        if (context == null
            || route == null
            || selectedNodeId <= 0
            || route.SelectedPathNodeIds == null
            || route.SelectedPathNodeIds.Count < 2
            || interactivePreEntry == null
            || !interactivePreEntry.IsSuccess)
            return proofs;

        foreach ((long nodeId, NetherRuntimeInteractivePreEntryCaptureResult capture) in interactivePreEntry.ByFloorNodeId)
        {
            if (capture?.Input == null
                || !capture.IsCaptured
                || capture.Input.FloorKind != NetherFloorNodeType.Recovery)
                continue;
            // The dictionary key is runtime node identity, while the copied input also carries
            // that identity. A mismatch means this capture cannot authorize another branch.
            if (nodeId <= 0
                || capture.Input.FloorNodeId != nodeId
                || nodeId != selectedNodeId)
                continue;
            NetherRouteHorizonSafetyEvaluation? horizon = context.EligibleHorizons(nodeId)
                .FirstOrDefault(candidate => IsSelectedCompleteHorizon(route.SelectedPathNodeIds, nodeId, candidate))
                ?? context.HorizonEvaluation(nodeId);
            bool complete = IsSelectedCompleteHorizon(route.SelectedPathNodeIds, nodeId, horizon);
            NetherCodeTransformEligibilityEvidence? branchTransformEligibility =
                BuildRecoveryTransformEligibility(
                    transformEligibility,
                    capture.Input,
                    capture.Safety.OptionProjectionByKey,
                    difficultyErosionBonus,
                    activeCodeErosion
                );
            foreach ((NetherInteractiveEventOptionKey key, NetherInteractiveOptionProjection projection)
                in capture.Safety.OptionProjectionByKey)
            {
                if (projection == null
                    || projection.NodeId != nodeId
                    || projection.FloorId <= 0
                    || key.EventId <= 0
                    || key.EventPartId <= 0
                    || key.OptionNumber <= 0)
                    continue;
                NetherRecoveryBranchKind branchKind = MapRecoveryBranchKind(projection.ExpectedEffects);
                bool authoritative = complete && branchKind != NetherRecoveryBranchKind.Unknown;
                bool carriedProofMatches = capture.Input.RecoveryBranchSafetyByPartId.TryGetValue(
                    key.EventPartId,
                    out NetherRecoveryBranchSafetyEvidence? carriedProof
                )
                    && carriedProof.IsAuthoritative
                    && carriedProof.NodeId == nodeId
                    && carriedProof.BranchKind == branchKind;
                RecoveryBranchSimulation simulation = authoritative
                    ? SimulateRecoveryBranch(
                        capture.Input,
                        horizon,
                        projection,
                        difficultyErosionBonus,
                        activeCodeErosion
                    )
                    : new RecoveryBranchSimulation(false, false, context.HorizonRejection(nodeId));
                bool optionEffectEvidenceKnown = projection.ExpectedEffects != null
                    && projection.ExpectedEffects.Count > 0
                    && projection.ExpectedEffects.All(effect => effect != null
                        && effect.Known
                        && effect.ContentKnown);
                bool deterministicRecovery = branchKind is
                    NetherRecoveryBranchKind.Rest or NetherRecoveryBranchKind.Purification;
                bool optionEvidenceKnown = optionEffectEvidenceKnown
                    && (carriedProofMatches
                        || projection.IsKnown
                            && (projection.HasRouteSafetyEvidence || deterministicRecovery));
                bool routeSafetyAllowed = projection.RouteSafetyAllowed
                    || carriedProofMatches && carriedProof!.IsNextVisibleBranchSafe;
                bool isKnown = authoritative && optionEvidenceKnown && simulation.IsKnown;
                var evidence = new NetherRecoveryBranchSafetyEvidence
                {
                    NodeId = nodeId,
                    BranchKind = branchKind,
                    IsKnown = isKnown,
                    IsCompleteVisibleBranch = complete,
                    IsNextVisibleBranchSafe = isKnown
                        && routeSafetyAllowed
                        && simulation.IsSafe,
                    UnknownReason = !isKnown
                        ? !authoritative
                            ? complete
                                ? "recovery-branch-kind-or-option-proof-unavailable"
                                : context.HorizonRejection(nodeId)
                            : !optionEvidenceKnown
                                ? projection.UnknownReason.Length == 0
                                    ? "recovery-option-proof-unavailable"
                                    : projection.UnknownReason
                                : simulation.Detail
                        : simulation.IsSafe && routeSafetyAllowed
                            ? string.Empty
                            : string.IsNullOrWhiteSpace(simulation.Detail)
                                ? projection.RouteSafetyUnknownReason
                                : simulation.Detail,
                    TransformEligibility = branchTransformEligibility,
                };
                if (key.EventPartId <= 0)
                    continue;
                if (proofs.TryGetValue(key.EventPartId, out NetherRecoveryBranchSafetyEvidence? existing)
                    && existing != evidence)
                {
                    proofs[key.EventPartId] = new NetherRecoveryBranchSafetyEvidence
                    {
                        NodeId = nodeId,
                        UnknownReason = "ambiguous-recovery-branch-proof-identity",
                    };
                }
                else
                {
                    proofs[key.EventPartId] = evidence;
                }
            }
        }
        return proofs;
    }

    private static NetherCodeTransformEligibilityEvidence? BuildRecoveryTransformEligibility(
        NetherCodeTransformEligibilityEvidence? heldCodeEligibility,
        NetherInteractiveFloorPreEntrySafetyInput input,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherInteractiveOptionProjection>? projections,
        int difficultyErosionBonus,
        NetherActiveCodeErosionProjection? activeCodeErosion
    )
    {
        if (heldCodeEligibility == null)
            return null;
        NetherInteractiveOptionProjection[] options = (projections?.Values
                ?? Array.Empty<NetherInteractiveOptionProjection>())
            .Where(option => option != null)
            .GroupBy(option => new NetherInteractiveEventOptionKey(
                option.EventId,
                option.EventPartId,
                option.OptionNumber
            ))
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .ToArray();
        NetherInteractiveOptionProjection? rest = options.FirstOrDefault(option =>
            MapRecoveryBranchKind(option.ExpectedEffects) == NetherRecoveryBranchKind.Rest);
        NetherInteractiveOptionProjection? purification = options.FirstOrDefault(option =>
            MapRecoveryBranchKind(option.ExpectedEffects) == NetherRecoveryBranchKind.Purification);
        if (options.Length != 3
            || rest == null
            || purification == null
            || input.CurrentErosion is not int currentErosion
            || input.ActiveHpPermille == null
            || input.Settings == null
            || rest.ExpectedEffects == null
            || purification.ExpectedEffects == null
            || rest.ExpectedEffects.Any(effect => effect == null || !effect.Known || !effect.ContentKnown)
            || purification.ExpectedEffects.Any(effect => effect == null || !effect.Known || !effect.ContentKnown))
        {
            return heldCodeEligibility with
            {
                IsKnown = false,
                UnknownReason = "recovery-transform-choice-value-unavailable",
                DeterministicRecoveryChoicesHaveZeroValue = false,
            };
        }

        bool restHasValue = rest.ExpectedEffects.Count == 1
            && rest.ExpectedEffects[0].Kind == NetherEffectKind.Heal
            && input.ActiveHpPermille.Any(hp => hp < 1000)
            && rest.ExpectedEffects[0].Amount > 0;
        NetherSafetyErosionModifiers safetyModifiers = new(
            Array.Empty<NetherErosionModifier>(),
            Array.Empty<NetherErosionModifier>(),
            Array.Empty<NetherErosionModifier>(),
            Array.Empty<NetherErosionModifier>()
        );
        if (input.RunKind == NetherRunKind.Nether2 && difficultyErosionBonus > 0)
        {
            if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                    activeCodeErosion,
                    out safetyModifiers,
                    out _
                ))
            {
                return heldCodeEligibility with
                {
                    IsKnown = false,
                    UnknownReason = "recovery-transform-active-code-erosion-unavailable",
                    DeterministicRecoveryChoicesHaveZeroValue = false,
                };
            }
        }
        else if (Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
            activeCodeErosion,
            out NetherSafetyErosionModifiers optionalResolved,
            out _
        ))
        {
            safetyModifiers = optionalResolved;
        }
        int minEntryErosion = currentErosion;
        int effectiveErosion = currentErosion;
        if (input.RunKind == NetherRunKind.Nether2 && difficultyErosionBonus > 0)
        {
            if (!Nether2FloorEntryErosionPolicy.TryGetValidEntryErosionBounds(
                    input.RunKind,
                    currentErosion,
                    difficultyErosionBonus,
                    safetyModifiers.Confirmed,
                    safetyModifiers.OptionalCategory,
                    out minEntryErosion,
                    out effectiveErosion
                ))
            {
                return heldCodeEligibility with
                {
                    IsKnown = false,
                    UnknownReason = "recovery-transform-choice-value-overflow",
                    DeterministicRecoveryChoicesHaveZeroValue = false,
                };
            }
        }

        // Keep pre-entry zero-value proof in lockstep with NetherEventPolicy.HasActualRecoveryValue:
        // a deterministic Rest/Purification option has value if either confirmed or optional-category
        // modifiers (at either entry bound) make it disallowed or alter erosion.
        IReadOnlyList<NetherErosionModifier>? allModifiers = safetyModifiers.OptionalCategory.Count > 0
            ? safetyModifiers.Confirmed.Concat(safetyModifiers.OptionalCategory).ToArray()
            : null;
        int effectiveSoftLimit = input.Settings.EffectiveErosionLimit(input.RunKind);
        var erosionPolicy = new NetherErosionPolicy();
        bool HasErosionOptionValue(IReadOnlyList<NetherEffect> effects)
        {
            bool Check(int entry, IReadOnlyList<NetherErosionModifier> mods)
            {
                NetherErosionProjection projected = erosionPolicy.ProjectEffects(
                    entry,
                    effects,
                    mods,
                    effectiveSoftLimit,
                    isMandatoryBoss: false,
                    input.RunKind,
                    Math.Max(input.MaxErosionPoint, entry)
                );
                return !projected.IsAllowed || projected.ProjectedErosion != entry;
            }

            if (Check(effectiveErosion, safetyModifiers.Confirmed))
                return true;
            if (allModifiers != null && Check(effectiveErosion, allModifiers))
                return true;
            if (minEntryErosion != effectiveErosion)
            {
                if (Check(minEntryErosion, safetyModifiers.Confirmed))
                    return true;
                if (allModifiers != null && Check(minEntryErosion, allModifiers))
                    return true;
            }
            return false;
        }

        restHasValue = restHasValue || HasErosionOptionValue(rest.ExpectedEffects);
        bool purificationHasValue = HasErosionOptionValue(purification.ExpectedEffects);
        return heldCodeEligibility with
        {
            DeterministicRecoveryChoicesHaveZeroValue = !restHasValue && !purificationHasValue,
        };
    }

    private RecoveryBranchSimulation SimulateRecoveryBranch(
        NetherInteractiveFloorPreEntrySafetyInput input,
        NetherRouteHorizonSafetyEvaluation? horizon,
        NetherInteractiveOptionProjection projection,
        int difficultyErosionBonus,
        NetherActiveCodeErosionProjection? activeCodeErosion
    )
    {
        if (input == null
            || horizon == null
            || !horizon.IsEligible
            || horizon.HorizonSteps == null
            || horizon.HorizonSteps.Count < 2
            || horizon.HorizonSteps.Count != horizon.Steps.Count
            || input.FloorNodeId <= 0
            || horizon.HorizonSteps[0].NodeId != input.FloorNodeId
            || !input.CurrentErosion.HasValue
            || input.ActiveHpPermille == null
            || projection.ExpectedEffects == null
            || projection.ExpectedEffects.Count == 0
            || projection.ExpectedEffects.Any(effect => effect == null
                || !effect.Known
                || !effect.ContentKnown))
        {
            return new RecoveryBranchSimulation(
                false,
                false,
                "recovery-branch-suffix-projection-unavailable"
            );
        }

        bool isNether2 = input.RunKind == NetherRunKind.Nether2;
        int effectiveSoftLimit = isNether2
            ? Math.Clamp(input.Settings?.EffectiveErosionLimit(NetherRunKind.Nether2) ?? 999, 1, 999)
            : 70;
        int horizonSoftLimit = isNether2 ? effectiveSoftLimit + 1 : 70;
        int hardLimit = isNether2 ? effectiveSoftLimit + 1 : HardErosionLimit;
        NetherRouteHorizonStep[] steps = horizon.HorizonSteps.ToArray();
        NetherRouteHorizonStep first = steps[0];
        IReadOnlyList<NetherErosionModifier> activeModifiers = first.ErosionModifiers;
        NetherSafetyErosionModifiers safetyModifiers = default;
        if (isNether2)
        {
            if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                    activeCodeErosion,
                    out safetyModifiers,
                    out _
                ))
            {
                return new RecoveryBranchSimulation(
                    false,
                    false,
                    "recovery-branch-active-code-erosion-unavailable"
                );
            }
            activeModifiers = safetyModifiers.ConservativeUpper;
        }

        int entryErosion = input.CurrentErosion.Value;
        if (isNether2 && difficultyErosionBonus > 0)
        {
            if (!Nether2FloorEntryErosionPolicy.TryGetValidEntryErosionBounds(
                    input.RunKind,
                    input.CurrentErosion.Value,
                    difficultyErosionBonus,
                    safetyModifiers.Confirmed,
                    safetyModifiers.OptionalCategory,
                    out _,
                    out entryErosion
                ))
            {
                return new RecoveryBranchSimulation(
                    false,
                    false,
                    "recovery-branch-erosion-overflow"
                );
            }
            if (entryErosion > effectiveSoftLimit)
            {
                return new RecoveryBranchSimulation(
                    true,
                    false,
                    "recovery-branch-floor-entry-erosion-limit"
                );
            }
        }

        int peakAtEntry = Math.Max(input.MaxErosionPoint, entryErosion);
        NetherErosionProjection projected = _erosionPolicy.ProjectEffects(
            entryErosion,
            projection.ExpectedEffects,
            activeModifiers,
            effectiveSoftLimit,
            isMandatoryBoss: true,
            input.RunKind,
            peakAtEntry
        );
        if (!projected.IsAllowed)
        {
            return new RecoveryBranchSimulation(
                true,
                false,
                "recovery-branch-erosion-projection:" + projected.Detail
            );
        }
        int finalErosion = projected.ProjectedErosion;
        if (isNether2 && finalErosion > effectiveSoftLimit)
        {
            return new RecoveryBranchSimulation(
                true,
                false,
                "recovery-branch-erosion-limit"
            );
        }

        steps[0] = first with
        {
            // The branch effect has already consumed the active code modifiers above. Collapse
            // that exact result into the option step so the suffix is not double-applied.
            BaseErosionDelta = finalErosion - input.CurrentErosion.Value,
            HpDeltaPermille = projection.HpDelta,
            ErosionModifiers = Array.Empty<NetherErosionModifier>(),
        };
        NetherRouteHorizonSafetyEvaluation result = _horizonSafetyPolicy.Evaluate(
            new NetherRouteHorizonSafetyInput(
                input.CurrentErosion.Value,
                input.ActiveHpPermille,
                steps,
                horizonSoftLimit,
                hardLimit
            )
            {
                IsVisibleHorizonComplete = true,
                StrategyMode = input.Settings?.StrategyMode ?? NetherStrategyMode.Equipment,
                PrimaryResearchFamily = input.Settings?.ResearchPrimaryFamily ?? NetherCodeFamily.Unknown,
                RunKind = input.RunKind,
                MaxErosionPointPeak = peakAtEntry,
            }
        );
        return new RecoveryBranchSimulation(
            true,
            result.IsEligible,
            result.IsEligible
                ? string.Empty
                : string.IsNullOrWhiteSpace(result.RejectionDetail)
                    ? "recovery-branch-suffix-unsafe"
                    : result.RejectionDetail
        );
    }

    private static bool IsSelectedCompleteHorizon(
        IReadOnlyList<long> selectedPathNodeIds,
        long startNodeId,
        NetherRouteHorizonSafetyEvaluation? horizon
    )
    {
        if (horizon == null
            || !horizon.IsEligible
            || horizon.Steps == null
            || horizon.Steps.Count < 2
            || horizon.HorizonSteps == null
            || horizon.HorizonSteps.Count != horizon.Steps.Count
            || horizon.Steps[^1].NodeId <= 0
            || !selectedPathNodeIds.Contains(startNodeId))
            return false;

        int startIndex = -1;
        for (int index = 0; index < selectedPathNodeIds.Count; index++)
        {
            if (selectedPathNodeIds[index] == startNodeId)
            {
                startIndex = index;
                break;
            }
        }
        if (startIndex < 0
            || horizon.Steps.Count != selectedPathNodeIds.Count - startIndex
            || horizon.Steps[^1].NodeId != selectedPathNodeIds[^1])
            return false;
        for (int index = 0; index < horizon.Steps.Count; index++)
        {
            if (horizon.Steps[index].NodeId != selectedPathNodeIds[startIndex + index]
                || horizon.HorizonSteps[index].NodeId != selectedPathNodeIds[startIndex + index])
                return false;
        }
        return true;
    }

    private static NetherRecoveryBranchKind MapRecoveryBranchKind(IReadOnlyList<NetherEffect>? effects) =>
        effects is { Count: 1 }
            ? effects[0].Kind switch
            {
                NetherEffectKind.Heal => NetherRecoveryBranchKind.Rest,
                NetherEffectKind.ErosionHeal => NetherRecoveryBranchKind.Purification,
                NetherEffectKind.AbyssCodeTransform => NetherRecoveryBranchKind.Transform,
                _ => NetherRecoveryBranchKind.Unknown,
            }
            : NetherRecoveryBranchKind.Unknown;

    private static string DescribeCombatInputs(
        NetherFloorNode floor,
        NetherRuntimeRouteSafetyData runtime,
        NetherBattleRouteProjection projection
    )
    {
        string bounds = runtime.FloorBoundsByFloorId == null
            || !runtime.FloorBoundsByFloorId.TryGetValue(floor.NodeId, out NetherFloorMasterBounds mapped)
                ? "bounds:missing-runtime-node"
                : mapped.IsKnown
                    ? "bounds:known"
                    : "bounds:" + (string.IsNullOrEmpty(mapped.Detail) ? "unknown" : mapped.Detail);
        string hp = runtime.ActivePartyHp.IsKnown && runtime.ActivePartyHp.MinimumHpPermille.HasValue
            ? "hp:known"
            : "hp:" + (string.IsNullOrEmpty(runtime.ActivePartyHp.Detail) ? "unknown" : runtime.ActivePartyHp.Detail);
        NetherActiveCodeErosionProjection? code = runtime.ActiveCodeErosion;
        string codes = code != null && code.ErosionProjectionKnown
            ? "codes:known"
            : "codes:" + (string.IsNullOrEmpty(code?.Detail) ? "unknown" : code.Detail);
        string projectionDetail = projection.EvaluatorInput.HasValue
            ? "projection:known"
            : "projection:unknown";
        return string.Join("|", bounds, hp, codes, projectionDetail);
    }

    private static string DescribeInteractiveFailure(
        NetherFloorNode floor,
        NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry
    )
    {
        if (interactivePreEntry == null)
            return "interactive:missing-preentry-capture";
        if (!interactivePreEntry.IsSuccess)
            return "interactive:capture:" + (
                string.IsNullOrEmpty(interactivePreEntry.Detail)
                    ? "failed-without-detail"
                    : interactivePreEntry.Detail
            );
        if (interactivePreEntry.ByFloorNodeId == null
            || !interactivePreEntry.ByFloorNodeId.TryGetValue(
                floor.NodeId,
                out NetherRuntimeInteractivePreEntryCaptureResult? capture
            ))
        {
            return "interactive:missing-node-capture";
        }
        if (!capture.IsCaptured || capture.Input == null)
        {
            return "interactive:node-capture:" + (
                string.IsNullOrEmpty(capture.Detail) ? "invalid" : capture.Detail
            );
        }
        if (!capture.Safety.IsSafe)
        {
            return "interactive:safety:"
                + capture.Safety.PauseReason
                + ":"
                + (string.IsNullOrEmpty(capture.Safety.Detail)
                    ? "rejected-without-detail"
                    : capture.Safety.Detail);
        }
        return "interactive:captured-but-runtime-mismatch";
    }

    private NetherBattleRouteProjection BuildCombatProjection(
        NetherSnapshot snapshot,
        NetherFloorNode floor,
        bool necessaryTerminal,
        NetherAutoClimbSettings settings,
        NetherRuntimeRouteSafetyData runtime
    )
    {
        NetherFloorMasterBounds bounds = default;
        bool hasBounds = runtime.FloorBoundsByFloorId != null
            && runtime.FloorBoundsByFloorId.TryGetValue(floor.NodeId, out bounds)
            && bounds.IsKnown
            && bounds.MinimumErosionPoint.HasValue
            && bounds.MaximumErosionPoint.HasValue;
        NetherActiveCodeErosionProjection codeProjection = runtime.ActiveCodeErosion
            ?? NetherActiveCodeErosionProjectionMapper.Unknown("missing-active-code-erosion-projection");
        IReadOnlyList<NetherCodeEffect> codeEffects = codeProjection.ErosionEffects
            ?? Array.Empty<NetherCodeEffect>();
        IReadOnlyList<NetherCharacterState> activeCharacters = snapshot.Characters == null
            ? Array.Empty<NetherCharacterState>()
            : snapshot.Characters
                .Where(character => character.IsActive)
                .OrderBy(character => character.CharacterId)
                .ToArray();
        IReadOnlyList<int> activeHp = activeCharacters
            .Select(character => character.HpPermille)
            .ToArray();
        IReadOnlyList<NetherActiveLivingMemberHp>? observedRuntimeLiving =
            runtime.ActivePartyHp.LivingMembers;
        bool hasRuntimeHp = runtime.ActivePartyHp.IsKnown
            && runtime.ActivePartyHp.MinimumHpPermille.HasValue
            && observedRuntimeLiving != null;
        IReadOnlyList<NetherActiveLivingMemberHp> runtimeLiving = observedRuntimeLiving
            ?? Array.Empty<NetherActiveLivingMemberHp>();
        bool hasExactLivingRows = activeCharacters.Count == runtimeLiving.Count
            && activeCharacters.Count > 0
            && activeCharacters.Select(character => character.CharacterId).Distinct().Count()
                == activeCharacters.Count
            && runtimeLiving.Select(member => member.CharacterId).Distinct().Count()
                == runtimeLiving.Count
            && activeCharacters.Zip(
                runtimeLiving,
                static (snapshotMember, runtimeMember) =>
                    snapshotMember.CharacterId == runtimeMember.CharacterId
                    && snapshotMember.HpPermille == runtimeMember.HpPermille
            ).All(matches => matches);
        bool hasHp = hasRuntimeHp
            && hasExactLivingRows
            && activeHp.All(value => value is >= 0 and <= 1000)
            && activeHp.Min() == runtime.ActivePartyHp.MinimumHpPermille!.Value;
        bool hasCode = codeProjection.ErosionProjectionKnown
            && !string.IsNullOrEmpty(codeProjection.CodeHash)
            && codeProjection.ErosionEffects != null
            && codeProjection.OptionalCategoryErosionEffects != null;
        bool isNether2 = snapshot.RunKind == NetherRunKind.Nether2;
        int hardLimit = isNether2
            ? Math.Clamp(settings.EffectiveErosionLimit(NetherRunKind.Nether2), 1, 999) + 1
            : HardErosionLimit;
        (int battleMinErosion, int battleMaxErosion) = isNether2
            ? NetherBattleRouteProjectionBuilder.ResolveNether2BattleErosionRange(snapshot.DifficultyErosionBonus)
            : (BattleBaseErosionIncrease, BattleBaseErosionIncrease);
        bool hasValidCurrentErosion = snapshot.ErosionPoint >= 0 && snapshot.ErosionPoint < hardLimit;
        bool allInputsKnown = hasBounds && hasHp && hasCode && hasValidCurrentErosion;

        return _battleProjectionBuilder.Build(new NetherBattleRouteProjectionInput(
            FloorId: floor.FloorId,
            FloorKind: floor.NodeType,
            MinimumErosionPoint: hasBounds ? battleMinErosion : null,
            MaximumErosionPoint: hasBounds ? battleMaxErosion : null,
            CurrentErosion: snapshot.ErosionPoint,
            ActiveHpPermille: hasHp ? activeHp : Array.Empty<int>(),
            ActiveCodeEffects: hasCode
                ? codeEffects
                : Array.Empty<NetherCodeEffect>(),
            CodeHash: hasCode ? codeProjection.CodeHash : string.Empty,
            Settings: settings,
            HardErosionLimit: hardLimit
        )
        {
            HasMasterData = hasBounds,
            IsCodeHashKnown = hasCode,
            AllInputsKnown = allInputsKnown,
            RunKind = snapshot.RunKind,
            OptionalCategoryCodeEffects = hasCode
                ? codeProjection.OptionalCategoryErosionEffects ?? Array.Empty<NetherCodeEffect>()
                : Array.Empty<NetherCodeEffect>(),
        });
    }

    /// <summary>
    /// Admits an interactive node only when the exact live capture has already proved all
    /// server-possible popup rows have a safe exit.  The context builder still receives a
    /// complete evaluator input so reverse terminal reachability cannot turn a missing map
    /// range, resource, or stale capture into a permissive dictionary default.
    /// </summary>
    private bool TryBuildInteractiveSafetyInput(
        NetherSnapshot snapshot,
        NetherFloorNode floor,
        NetherAutoClimbSettings settings,
        NetherRuntimeInteractivePreEntryInputsResult? interactivePreEntry,
        NetherActiveCodeErosionProjection? activeCodeErosion,
        out NetherFloorSafetyInput safetyInput,
        out NetherInteractiveWorstCaseProjection worstCaseProjection,
        out NetherRouteHpRule hpRule,
        out bool startsBattleAfterSelection
    )
    {
        safetyInput = default;
        worstCaseProjection = default;
        hpRule = NetherRouteHpRule.OrdinaryAllLivingSurvive;
        startsBattleAfterSelection = false;
        if (!IsInteractive(floor.NodeType)
            || interactivePreEntry == null
            || !interactivePreEntry.IsSuccess
            || interactivePreEntry.ByFloorNodeId == null
            || !interactivePreEntry.ByFloorNodeId.TryGetValue(floor.NodeId, out NetherRuntimeInteractivePreEntryCaptureResult? capture)
            || !capture.IsCaptured
            || capture.Input == null
            || !capture.Safety.IsSafe
            || !TryGetInteractiveWorstCaseProjection(capture.Input.FloorKind, capture.Safety, out worstCaseProjection))
        {
            return false;
        }

        NetherInteractiveFloorPreEntrySafetyInput captured = capture.Input;
        if (captured.FloorMasterId != floor.FloorId
            || captured.FloorKind != floor.NodeType
            || captured.Settings == null
            || captured.Settings != settings
            || !captured.CurrentErosion.HasValue
            || captured.CurrentErosion.Value != snapshot.ErosionPoint
            || captured.DifficultyErosionBonus != snapshot.DifficultyErosionBonus
            || (captured.IsAlreadyEnteredFloor && floor.NodeId != snapshot.CurrentNodeId)
            || !captured.CurrentNetherGold.HasValue
            || captured.CurrentNetherGold.Value != snapshot.NetherGold
            || !captured.CurrentTreasureKeys.HasValue
            || captured.CurrentTreasureKeys.Value != snapshot.TreasureKeyCount
            || captured.ActiveHpPermille == null)
        {
            return false;
        }
        if (captured.ActiveCodeErosion != null
            && (activeCodeErosion == null
                || !captured.ActiveCodeErosion.ErosionProjectionKnown
                || !activeCodeErosion.ErosionProjectionKnown
                || captured.ActiveCodeErosion.ErosionEffects == null
                || activeCodeErosion.ErosionEffects == null
                || captured.ActiveCodeErosion.OptionalCategoryErosionEffects == null
                || activeCodeErosion.OptionalCategoryErosionEffects == null
                || !string.Equals(
                    captured.ActiveCodeErosion.CodeHash,
                    activeCodeErosion.CodeHash,
                    StringComparison.Ordinal
                )
                || !captured.ActiveCodeErosion.ErosionEffects.SequenceEqual(activeCodeErosion.ErosionEffects)
                || !captured.ActiveCodeErosion.OptionalCategoryErosionEffects.SequenceEqual(
                    activeCodeErosion.OptionalCategoryErosionEffects
                )))
        {
            return false;
        }

        IReadOnlyList<int> expectedActiveHp = snapshot.Characters == null
            ? Array.Empty<int>()
            : snapshot.Characters
                .Where(character => character.IsActive)
                .Select(character => character.HpPermille)
                .ToArray();
        if (expectedActiveHp.Count == 0
            || !captured.ActiveHpPermille.SequenceEqual(expectedActiveHp))
        {
            return false;
        }

        NetherFloorMasterBounds bounds = _floorBoundsMapper.Map(
            captured.FloorMasterId,
            captured.MapFloorRows
        );
        if (!bounds.IsKnown
            || !bounds.MinimumErosionPoint.HasValue
            || !bounds.MaximumErosionPoint.HasValue)
        {
            return false;
        }

        hpRule = NetherRouteHpRuleMapper.Map(
            floor.NodeType,
            capture.Safety.SafeOptionProjectionByEventId?.Values,
            worstCaseProjection
        );
        startsBattleAfterSelection = capture.Safety.SafeOptionProjectionByEventId?.Values
            .Any(option => option.StartsBattleAfterSelection) == true;

        bool isNether2 = snapshot.RunKind == NetherRunKind.Nether2;
        int floorEntryErosion = isNether2 ? Math.Max(0, snapshot.DifficultyErosionBonus) : 0;
        NetherSafetyErosionModifiers safetyModifiers = new(
            Array.Empty<NetherErosionModifier>(),
            Array.Empty<NetherErosionModifier>(),
            Array.Empty<NetherErosionModifier>(),
            Array.Empty<NetherErosionModifier>()
        );
        if (floor.NodeType is NetherFloorNodeType.Event
            or NetherFloorNodeType.Recovery
            or NetherFloorNodeType.Treasure
            or NetherFloorNodeType.Roulette
            or NetherFloorNodeType.GreedAltar
            || (floor.NodeType == NetherFloorNodeType.Shop && floorEntryErosion > 0))
        {
            if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                    activeCodeErosion,
                    out safetyModifiers,
                    out _
                ))
            {
                return false;
            }
        }
        IReadOnlyList<NetherErosionModifier> erosionModifiers = safetyModifiers.ConservativeUpper;
        IReadOnlyList<NetherErosionModifier> optimisticLowerModifiers = safetyModifiers.OptimisticLower;

        int effectiveSoft = isNether2
            ? Math.Clamp(settings.EffectiveErosionLimit(NetherRunKind.Nether2), 1, 999) + 1
            : settings.SoftErosionLimit;
        int effectiveHard = isNether2 ? effectiveSoft : HardErosionLimit;
        if (isNether2)
        {
            if (!Nether2FloorEntryErosionPolicy.TryGetValidEntryErosionBounds(
                    snapshot.RunKind,
                    snapshot.ErosionPoint,
                    snapshot.DifficultyErosionBonus,
                    safetyModifiers.Confirmed,
                    safetyModifiers.OptionalCategory,
                    out int minEntryErosion,
                    out int maxEntryErosion
                ))
            {
                return false;
            }

            int nether2Limit = Math.Clamp(settings.EffectiveErosionLimit(NetherRunKind.Nether2), 1, 999);
            // Live Nether2 /nether/floor/select applies floor-entry erosion BEFORE any popup
            // option (including Recovery purification) executes.  Fail closed if entry alone
            // would breach Nether2MaxErosionLimit (e.g. crossing a 100%-multiple Happening peak).
            if (maxEntryErosion > nether2Limit)
                return false;

            int minFinalErosion;
            int maxFinalErosion;
            if (floor.NodeType == NetherFloorNodeType.Shop)
            {
                minFinalErosion = minEntryErosion;
                maxFinalErosion = maxEntryErosion;
            }
            else
            {
                // Two-step exact Nether2 projection for Event/Recovery/Treasure/Roulette/GreedAltar:
                // Step 1 (/nether/floor/select): snapshot.ErosionPoint -> [minEntryErosion, maxEntryErosion]
                // Step 2 (popup option): project each possible row's selected option from maxEntryErosion
                // with active erosion modifiers (matching BuildCommitments / NetherEventPolicy).
                maxFinalErosion = int.MinValue;
                minFinalErosion = int.MaxValue;
                int peakAtEntry = Math.Max(snapshot.MaxErosionPoint, maxEntryErosion);
                IReadOnlyDictionary<long, NetherInteractiveOptionProjection>? safeOptions =
                    capture.Safety.SafeOptionProjectionByEventId;
                if (!TryCollapsePostSelectionErosionRange(
                        new PostSelectionErosionCollapseRequest(
                            safeOptions,
                            minEntryErosion,
                            maxEntryErosion,
                            snapshot.MaxErosionPoint,
                            peakAtEntry,
                            erosionModifiers,
                            optimisticLowerModifiers,
                            nether2Limit,
                            EnforceNether2MaxLimit: true,
                            snapshot.RunKind,
                            snapshot.DifficultyErosionBonus
                        ),
                        out minFinalErosion,
                        out maxFinalErosion
                    ))
                {
                    return false;
                }
            }

            int minDelta;
            int maxDelta;
            int spread;
            try
            {
                minDelta = checked(minFinalErosion - snapshot.ErosionPoint);
                maxDelta = checked(maxFinalErosion - snapshot.ErosionPoint);
                spread = Math.Max(0, checked(maxDelta - minDelta));
            }
            catch (OverflowException)
            {
                return false;
            }

            safetyInput = new NetherFloorSafetyInput(
                CurrentErosion: snapshot.ErosionPoint,
                FloorMinimumErosion: 0,
                FloorMaximumErosion: spread,
                KnownModifierDelta: minDelta,
                Kind: NetherFloorSafetyKind.Optional,
                NodeType: floor.NodeType,
                CurrentHpPermille: expectedActiveHp,
                MinimumHpPermille: startsBattleAfterSelection
                    ? Math.Max(0, settings.MinimumCharacterHpPermille)
                    : 1,
                SoftErosionLimit: effectiveSoft,
                HardErosionLimit: effectiveHard,
                AllInputsKnown: true
            )
            {
                // Both floor-entry and option modifiers are already collapsed conservatively above.
                ErosionModifiers = Array.Empty<NetherErosionModifier>(),
                RunKind = snapshot.RunKind,
            };
            return true;
        }

        if (startsBattleAfterSelection)
        {
            IReadOnlyDictionary<long, NetherInteractiveOptionProjection>? safeOptions =
                capture.Safety.SafeOptionProjectionByEventId;
            int nether1Limit = settings.EffectiveErosionLimit(NetherRunKind.Nether1);
            if (!TryCollapsePostSelectionErosionRange(
                    new PostSelectionErosionCollapseRequest(
                        safeOptions,
                        snapshot.ErosionPoint,
                        snapshot.ErosionPoint,
                        snapshot.MaxErosionPoint,
                        snapshot.MaxErosionPoint,
                        erosionModifiers,
                        optimisticLowerModifiers,
                        nether1Limit,
                        EnforceNether2MaxLimit: false,
                        snapshot.RunKind,
                        snapshot.DifficultyErosionBonus
                    ),
                    out int minFinalErosion,
                    out int maxFinalErosion
                ))
            {
                return false;
            }

            int minDelta;
            int maxDelta;
            int spread;
            try
            {
                minDelta = checked(minFinalErosion - snapshot.ErosionPoint);
                maxDelta = checked(maxFinalErosion - snapshot.ErosionPoint);
                spread = Math.Max(0, checked(maxDelta - minDelta));
            }
            catch (OverflowException)
            {
                return false;
            }

            safetyInput = new NetherFloorSafetyInput(
                CurrentErosion: snapshot.ErosionPoint,
                FloorMinimumErosion: 0,
                FloorMaximumErosion: spread,
                KnownModifierDelta: minDelta,
                Kind: NetherFloorSafetyKind.Optional,
                NodeType: floor.NodeType,
                CurrentHpPermille: expectedActiveHp,
                MinimumHpPermille: Math.Max(0, settings.MinimumCharacterHpPermille),
                SoftErosionLimit: effectiveSoft,
                HardErosionLimit: effectiveHard,
                AllInputsKnown: true
            )
            {
                // Battle +5 and active code modifiers are already collapsed above to prevent double-application.
                ErosionModifiers = Array.Empty<NetherErosionModifier>(),
                RunKind = snapshot.RunKind,
            };
            return true;
        }

        int knownModifierDelta = worstCaseProjection.ErosionDelta;
        if (captured.ActiveCodeErosion != null
            && floor.NodeType != NetherFloorNodeType.Shop)
        {
            // Pre-entry already evaluated with ActiveCodeErosion; recover the unmodified effect
            // erosion delta so NetherFloorSafetyEvaluator does not apply erosionModifiers twice.
            if (!TryComputeRawWorstCaseErosionDelta(
                    capture.Safety.SafeOptionProjectionByEventId,
                    out knownModifierDelta
                ))
            {
                return false;
            }
        }

        safetyInput = new NetherFloorSafetyInput(
            CurrentErosion: snapshot.ErosionPoint,
            // Nether1 interactive floors have zero generic entry erosion.
            FloorMinimumErosion: 0,
            FloorMaximumErosion: 0,
            KnownModifierDelta: knownModifierDelta,
            Kind: NetherFloorSafetyKind.Optional,
            NodeType: floor.NodeType,
            CurrentHpPermille: expectedActiveHp,
            // Ordinary deterministic Event costs are hard-eligible while every currently living
            // character remains above zero. The configurable HP floor is a later preference and
            // remains the combat-entry gate; it must not turn a surviving Event result into death.
            MinimumHpPermille: 1,
            SoftErosionLimit: effectiveSoft,
            HardErosionLimit: effectiveHard,
            AllInputsKnown: true
        )
        {
            ErosionModifiers = erosionModifiers,
            MinimumErosionModifiers = optimisticLowerModifiers,
            RunKind = snapshot.RunKind,
        };
        return true;
    }

    private static bool TryGetInteractiveWorstCaseProjection(
        NetherFloorNodeType floorKind,
        NetherInteractiveFloorPreEntrySafetyResult safety,
        out NetherInteractiveWorstCaseProjection projection
    )
    {
        projection = default;
        if (safety.WorstCaseProjection is not NetherInteractiveWorstCaseProjection captured)
            return false;

        if (floorKind is NetherFloorNodeType.Event
            or NetherFloorNodeType.Recovery
            or NetherFloorNodeType.Treasure
            or NetherFloorNodeType.Roulette
            or NetherFloorNodeType.GreedAltar)
        {
            if (safety.SafeOptionNumberByEventId == null
                || safety.SafeOptionProjectionByEventId == null
                || safety.SafeOptionNumberByEventId.Count == 0
                || safety.SafeOptionNumberByEventId.Count != safety.SafeOptionProjectionByEventId.Count)
            {
                return false;
            }
            foreach ((long eventId, int optionNumber) in safety.SafeOptionNumberByEventId)
            {
                if (!safety.SafeOptionProjectionByEventId.TryGetValue(eventId, out NetherInteractiveOptionProjection? option)
                    || option.OptionNumber != optionNumber
                    || option.ExpectedEffects == null
                    || option.ExpectedEffects.Count == 0
                    || !NetherErosionPolicy.TrySumDirectErosionDelta(
                        option.ExpectedEffects,
                        out _,
                        out _
                    ))
                {
                    return false;
                }
            }
        }
        else if (floorKind is not NetherFloorNodeType.Shop)
        {
            return false;
        }

        projection = captured;
        return true;
    }

    private static bool TryComputeRawWorstCaseErosionDelta(
        IReadOnlyDictionary<long, NetherInteractiveOptionProjection>? safeOptions,
        out int worstCaseDelta
    )
    {
        worstCaseDelta = 0;
        if (safeOptions == null || safeOptions.Count == 0)
            return false;
        int maxDelta = int.MinValue;
        foreach (NetherInteractiveOptionProjection option in safeOptions.Values)
        {
            if (option?.ExpectedEffects == null
                || option.ExpectedEffects.Count == 0
                || !NetherErosionPolicy.TrySumDirectErosionDelta(
                    option.ExpectedEffects,
                    out int optionDelta,
                    out _
                ))
            {
                return false;
            }
            maxDelta = Math.Max(maxDelta, optionDelta);
        }
        if (maxDelta == int.MinValue)
            return false;
        worstCaseDelta = maxDelta;
        return true;
    }

    private static NetherFloorSafetyInput UnknownInput(
        NetherSnapshot snapshot,
        NetherFloorNode floor,
        bool necessaryTerminal
    ) => new(
        CurrentErosion: snapshot.ErosionPoint,
        FloorMinimumErosion: 0,
        FloorMaximumErosion: 0,
        KnownModifierDelta: 0,
        Kind: necessaryTerminal ? NetherFloorSafetyKind.NecessaryTerminal : NetherFloorSafetyKind.Optional,
        NodeType: floor.NodeType,
        CurrentHpPermille: Array.Empty<int>(),
        MinimumHpPermille: 0,
        SoftErosionLimit: snapshot.RunKind == NetherRunKind.Nether2 ? 1000 : 90,
        HardErosionLimit: snapshot.RunKind == NetherRunKind.Nether2 ? 1000 : HardErosionLimit,
        AllInputsKnown: false
    )
    {
        ErosionModifiers = null,
        RunKind = snapshot.RunKind,
    };

    private static NetherBattleProjectionPayload CreatePayload(
        NetherSnapshot snapshot,
        NetherFloorNode floor,
        NetherBattleRouteProjection projection,
        string codeHash
    )
    {
        NetherFloorSafetyInput input = projection.EvaluatorInput!.Value;
        return new NetherBattleProjectionPayload(
            MapId: snapshot.MapId,
            FloorId: floor.FloorId,
            PreBattleErosion: snapshot.ErosionPoint,
            FloorMinimumErosion: input.FloorMinimumErosion,
            FloorMaximumErosion: input.FloorMaximumErosion,
            ProjectedMinimumErosion: projection.ProjectedMinimumErosion!.Value,
            ProjectedMaximumErosion: projection.ProjectedMaximumErosion!.Value,
            CodeHash: codeHash,
            ProjectionIdentity: projection.ProjectionIdentity
        )
        {
            ExpectedSettlementStatus = floor.NodeType != NetherFloorNodeType.Boss
                ? NetherSessionStatus.Play
                : snapshot.MasterMaxFloorLevel > 0
                    && floor.FloorLevel == snapshot.MasterMaxFloorLevel
                        ? NetherSessionStatus.Clear
                        : NetherSessionStatus.Sleep,
        };
    }

    private static bool IsCombat(NetherFloorNodeType type) => type is
        NetherFloorNodeType.Battle or NetherFloorNodeType.MiniBoss or NetherFloorNodeType.Boss;

    private static bool IsInteractive(NetherFloorNodeType type) => type is
        NetherFloorNodeType.Event
        or NetherFloorNodeType.Recovery
        or NetherFloorNodeType.Shop
        or NetherFloorNodeType.Treasure
        or NetherFloorNodeType.Roulette
        or NetherFloorNodeType.GreedAltar;

    private static HashSet<long> ResolveNecessaryTerminalFloorIds(IReadOnlyList<NetherFloorNode> floors)
    {
        var predecessorIds = new HashSet<long>();
        foreach (NetherFloorNode floor in floors)
        {
            if (floor?.PreviousFloorIds == null)
                continue;
            foreach (long previousId in floor.PreviousFloorIds)
                predecessorIds.Add(previousId);
        }
        return floors
            .Where(floor => floor != null
                && floor.NodeId > 0
                && floor.NodeType == NetherFloorNodeType.Boss
                && !predecessorIds.Contains(floor.NodeId))
            .Select(floor => floor.NodeId)
            .ToHashSet();
    }

    private static HashSet<long> ResolveCombatNodesBeforeFirstUnsettledBattle(
        NetherSnapshot snapshot,
        IReadOnlyList<NetherFloorNode> floors
    )
    {
        long currentNodeId = snapshot.CurrentNodeId > 0
            ? snapshot.CurrentNodeId
            : snapshot.CurrentFloorId;
        if (currentNodeId <= 0 || floors.All(floor => floor?.NodeId != currentNodeId))
            return new HashSet<long>();

        var successors = floors
            .Where(floor => floor != null && floor.NodeId > 0)
            .ToDictionary(floor => floor.NodeId, _ => new List<NetherFloorNode>());
        foreach (NetherFloorNode floor in floors)
        {
            if (floor?.PreviousFloorIds == null)
                continue;
            foreach (long predecessorId in floor.PreviousFloorIds)
            {
                if (successors.TryGetValue(predecessorId, out List<NetherFloorNode>? next))
                    next.Add(floor);
            }
        }

        var exactCombatIds = new HashSet<long>();
        var visitedNonCombatIds = new HashSet<long> { currentNodeId };
        var pending = new Queue<long>();
        pending.Enqueue(currentNodeId);
        while (pending.Count > 0)
        {
            long predecessorId = pending.Dequeue();
            if (!successors.TryGetValue(predecessorId, out List<NetherFloorNode>? next))
                continue;
            foreach (NetherFloorNode floor in next)
            {
                if (IsCombat(floor.NodeType))
                {
                    exactCombatIds.Add(floor.NodeId);
                    continue;
                }
                if (visitedNonCombatIds.Add(floor.NodeId))
                    pending.Enqueue(floor.NodeId);
            }
        }
        return exactCombatIds;
    }
}
