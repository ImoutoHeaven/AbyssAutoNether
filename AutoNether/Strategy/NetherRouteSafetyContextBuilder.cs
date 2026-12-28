#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Joins one server-rendered graph node with the complete, already-authoritative inputs needed
/// to evaluate it.  Nullable score/delta fields mean unavailable source data; they are never
/// converted to a benign zero by the builder.
/// </summary>
internal sealed record NetherRouteSafetyFloorInput(
    NetherFloorNode ServerNode,
    NetherFloorSafetyInput EvaluationInput,
    int? ProjectedHpDelta,
    int? SafeCodeOpportunity
)
{
    /// <summary>Bounded component-level evidence used only when this floor remains unknown.</summary>
    public string Detail { get; init; } = string.Empty;

    /// <summary>
    /// Optional typed source failure supplied by the runtime evidence mapper. It is carried through
    /// the builder without parsing or collapsing it into the diagnostic detail string.
    /// </summary>
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }

    /// <summary>
    /// True only when the current authoritative character snapshot, plus any preceding exact
    /// deterministic HP costs, reaches this combat without crossing an unsettled battle. Native
    /// post-battle HP is returned by NetherClearBattleResponseEntity.t_nether_characters; a later
    /// combat therefore remains false until the controller replans from that response.
    /// </summary>
    public bool HasExactPreEntryHpEvidence { get; init; } = true;

    /// <summary>
    /// Exact native payment identity for deterministic HP costs. The default deliberately keeps
    /// ordinary all-living-character survival; only the production evidence mapper may grant one
    /// of the two narrow group-survival exceptions.
    /// </summary>
    public NetherRouteHpRule HpRule { get; init; } = NetherRouteHpRule.OrdinaryAllLivingSurvive;

    /// <summary>
    /// True when the selected option on this interactive floor initiates a battle after selection.
    /// </summary>
    public bool StartsBattleAfterSelection { get; init; }
}

/// <summary>
/// Immutable server/master snapshot for one route decision.  The terminal set is deliberately
/// explicit: a Boss-shaped node that is not the server's necessary terminal receives no soft
/// limit exemption.
/// </summary>
internal sealed record NetherRouteSafetyContextBuilderInput(
    IReadOnlyList<NetherRouteSafetyFloorInput> Floors,
    IReadOnlySet<long> NecessaryTerminalFloorIds,
    IReadOnlyDictionary<long, bool> SafeExitKnownByFloorId,
    int MaximumFloorLevel
)
{
    public NetherStrategyMode StrategyMode { get; init; } = NetherStrategyMode.Equipment;
    public NetherCodeFamily PrimaryResearchFamily { get; init; } = NetherCodeFamily.Unknown;
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Nether1;
    public int MaxErosionPointPeak { get; init; }
}

/// <summary>
/// Builds the complete fail-closed maps consumed by <see cref="NetherRoutePlanner"/>.  Values
/// are inserted for every unique server floor before traversal; absent source data uses explicit
/// unsafe sentinels instead of relying on a dictionary lookup fallback.
/// </summary>
internal sealed class NetherRouteSafetyContextBuilder
{
    private const int UnknownErosion = int.MaxValue;
    private const int UnknownScalar = int.MinValue;
    private const int HorizonSoftErosionLimit = 70;
    private const int MaxEnumeratedPathsPerNode = 256;
    private readonly NetherRouteHorizonSafetyPolicy _horizonPolicy = new();

    public NetherRouteSafetyContext Build(NetherRouteSafetyContextBuilderInput input)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));

        IReadOnlyList<NetherRouteSafetyFloorInput> floors = input.Floors ?? Array.Empty<NetherRouteSafetyFloorInput>();
        var nodes = new Dictionary<long, NetherRouteSafetyFloorInput>();
        var duplicateOrInvalidIds = new HashSet<long>();
        foreach (NetherRouteSafetyFloorInput floor in floors)
        {
            if (floor == null || floor.ServerNode == null || floor.ServerNode.NodeId <= 0)
            {
                if (floor?.ServerNode != null)
                    duplicateOrInvalidIds.Add(floor.ServerNode.NodeId);
                continue;
            }
            if (!nodes.TryAdd(floor.ServerNode.NodeId, floor))
                duplicateOrInvalidIds.Add(floor.ServerNode.NodeId);
        }

        var context = new MutableContext(input.MaximumFloorLevel, input.RunKind);
        foreach ((long floorId, NetherRouteSafetyFloorInput floor) in nodes)
            context.AddUnknown(floorId, "not-evaluated", floor.UnknownReasonCode);

        if (nodes.Count == 0)
            return context.ToImmutable();

        IReadOnlyDictionary<long, bool>? safeExits = input.SafeExitKnownByFloorId;
        IReadOnlySet<long>? requestedTerminals = input.NecessaryTerminalFloorIds;
        var graphInvalid = new HashSet<long>(duplicateOrInvalidIds);
        var successors = CreateSuccessorIndex(nodes, graphInvalid);
        HashSet<long> terminals = ResolveTerminals(nodes, requestedTerminals, out bool terminalDefinitionValid);
        HashSet<long> cyclic = FindCycleNodes(nodes.Keys, successors);

        var states = new Dictionary<long, FloorState>();
        foreach ((long floorId, NetherRouteSafetyFloorInput floor) in nodes)
        {
            bool exitKnown = safeExits != null
                && safeExits.TryGetValue(floorId, out bool hasSafeExit)
                && hasSafeExit;
            bool terminalKindMatches = terminals.Contains(floorId)
                ? floor.EvaluationInput.Kind == NetherFloorSafetyKind.NecessaryTerminal
                    && floor.ServerNode.NodeType == NetherFloorNodeType.Boss
                : floor.EvaluationInput.Kind == NetherFloorSafetyKind.Optional;
            NetherFloorSafetyEvaluation evaluation = new NetherFloorSafetyEvaluator().Evaluate(floor.EvaluationInput);
            bool combatWithDeferredHpSettlement = IsCombat(floor.ServerNode.NodeType);
            bool hasProjectedMetadata = floor.SafeCodeOpportunity.HasValue
                && (floor.ProjectedHpDelta.HasValue || combatWithDeferredHpSettlement);
            bool evaluationKnown = evaluation.PauseReason is not NetherPauseReason.UnknownMasterData
                and not NetherPauseReason.UnknownEffect
                and not NetherPauseReason.InvalidConfiguration;
            bool locallyKnown = exitKnown
                && terminalKindMatches
                && hasProjectedMetadata
                && evaluationKnown
                && !graphInvalid.Contains(floorId)
                && !duplicateOrInvalidIds.Contains(floorId);

            int projectedErosion = TryGetProjectedDelta(floor.EvaluationInput.CurrentErosion, evaluation);
            if (!locallyKnown)
            {
                context.SetUnsafe(
                    floorId,
                    BuildUnknownDetail(
                        floor,
                        exitKnown,
                        terminalKindMatches,
                        hasProjectedMetadata,
                        evaluationKnown,
                        evaluation.PauseReason,
                        graphInvalid.Contains(floorId),
                        duplicateOrInvalidIds.Contains(floorId)
                    ),
                    floor.UnknownReasonCode
                );
                states[floorId] = new FloorState(false, false, UnknownErosion);
                continue;
            }

            bool hpSafe = (!IsCombat(floor.ServerNode.NodeType)
                    || floor.HasExactPreEntryHpEvidence)
                && IsHpSafe(floor.EvaluationInput, floor.ProjectedHpDelta, floor.HpRule);
            context.SetKnown(
                floorId,
                hpSafe,
                projectedErosion,
                floor.ProjectedHpDelta ?? UnknownScalar,
                floor.SafeCodeOpportunity!.Value
            );
            states[floorId] = new FloorState(
                IsKnown: true,
                // HP and the optional soft erosion limit are entry gates, not proof that an
                // otherwise known terminal path does not exist. The evolving horizon below
                // applies an earlier Recovery before judging later combat and still rejects 100.
                IsEligibleForTerminalPath: (evaluation.IsSafe
                        || (evaluation.PauseReason == NetherPauseReason.UnsafeHp
                            && IsCombat(floor.EvaluationInput.NodeType))
                        || (evaluation.PauseReason == NetherPauseReason.UnsafeErosion
                            && evaluation.Detail == "optional-soft-erosion-limit"))
                    && projectedErosion != UnknownErosion,
                ProjectedErosionDelta: projectedErosion
            );
        }

        if (!terminalDefinitionValid)
        {
            foreach (long floorId in nodes.Keys)
                context.SetHardUnsafe(floorId);
            return context.ToImmutable();
        }

        var minimumCosts = new Dictionary<long, int>();
        var visiting = new HashSet<long>();
        foreach (long floorId in nodes.Keys)
        {
            if (TryGetMinimumWorstCaseCost(
                floorId,
                states,
                terminals,
                successors,
                cyclic,
                minimumCosts,
                visiting,
                out int cost
            ))
            {
                context.SetTerminalCost(floorId, cost);
            }
            else
            {
                context.SetHardUnsafe(floorId);
            }
        }

        // The legacy reverse cost above proves graph reachability.  The horizon pass now proves
        // the same visible path from one evolving erosion/HP state; a later floor never reuses the
        // decision snapshot's starting values independently.
        foreach (long floorId in nodes.Keys)
        {
            IReadOnlyList<IReadOnlyList<long>> paths = FindTerminalPaths(
                floorId,
                states,
                terminals,
                successors,
                cyclic,
                out bool pathCapExceeded
            );
            if (pathCapExceeded)
            {
                context.SetHorizonRejected(floorId, new NetherRouteHorizonSafetyEvaluation
                {
                    RequiresUserPause = true,
                    RejectionDetail = "route-horizon-path-cap-exceeded",
                });
                continue;
            }
            var evaluations = new List<NetherRouteHorizonSafetyEvaluation>(paths.Count);
            foreach (IReadOnlyList<long> path in paths)
                evaluations.Add(EvaluateHorizon(path, nodes, input));

            NetherRouteHorizonSafetyEvaluation[] eligibleEvaluations = evaluations
                .Where(result => result.IsEligible)
                .OrderBy(result => input.RunKind == NetherRunKind.Nether2 ? result.HappeningCrossings : 0)
                .ThenBy(result => result.PeakErosion ?? int.MaxValue)
                .ThenByDescending(result => result.MinimumActiveCharacterHpPermille ?? int.MinValue)
                .ToArray();
            if (eligibleEvaluations.Length > 0)
            {
                int currentErosion = nodes[floorId].EvaluationInput.CurrentErosion;
                context.SetHorizonEligible(floorId, eligibleEvaluations, currentErosion);
                continue;
            }

            NetherRouteHorizonSafetyEvaluation rejection = evaluations
                .OrderByDescending(result => result.RequiresUserPause)
                .ThenBy(result => result.RejectionDetail, StringComparer.Ordinal)
                .FirstOrDefault()
                ?? new NetherRouteHorizonSafetyEvaluation
                {
                    RequiresUserPause = true,
                    RejectionDetail = "visible-horizon-incomplete",
                };
            context.SetHorizonRejected(floorId, rejection);
        }

        return context.ToImmutable();
    }

    private NetherRouteHorizonSafetyEvaluation EvaluateHorizon(
        IReadOnlyList<long> path,
        IReadOnlyDictionary<long, NetherRouteSafetyFloorInput> nodes,
        NetherRouteSafetyContextBuilderInput builderInput
    )
    {
        NetherFloorSafetyInput start = nodes[path[0]].EvaluationInput;
        var steps = new List<NetherRouteHorizonStep>(path.Count);
        foreach (long nodeId in path)
        {
            NetherRouteSafetyFloorInput floor = nodes[nodeId];
            NetherFloorSafetyInput evaluation = floor.EvaluationInput;
            int baseDelta;
            try
            {
                baseDelta = checked(evaluation.FloorMaximumErosion + evaluation.KnownModifierDelta);
            }
            catch (OverflowException)
            {
                return new NetherRouteHorizonSafetyEvaluation
                {
                    RequiresUserPause = true,
                    RejectionDetail = "horizon-erosion-input-overflow:" + nodeId,
                };
            }
            steps.Add(new NetherRouteHorizonStep(
                nodeId,
                floor.ServerNode.NodeType,
                baseDelta,
                floor.ProjectedHpDelta,
                evaluation.ErosionModifiers ?? Array.Empty<NetherErosionModifier>()
            )
            {
                IsOutcomeCertain = floor.SafeCodeOpportunity.HasValue
                    && evaluation.AllInputsKnown
                    && (floor.ProjectedHpDelta.HasValue || IsCombat(floor.ServerNode.NodeType) || floor.StartsBattleAfterSelection),
                HasExactPreEntryHpEvidence = floor.HasExactPreEntryHpEvidence
                    && evaluation.CurrentHpPermille != null
                    && evaluation.CurrentHpPermille.Count > 0,
                IsConfirmedRecovery = baseDelta < 0,
                IsNecessaryCombat = IsCombat(floor.ServerNode.NodeType),
                IsTerminalBoss = floor.ServerNode.NodeType == NetherFloorNodeType.Boss
                    && path[^1] == nodeId,
                MinimumCombatEntryHpPermille = evaluation.MinimumHpPermille,
                HpRule = floor.HpRule,
                StartsBattleAfterSelection = floor.StartsBattleAfterSelection,
            });
        }
        return _horizonPolicy.Evaluate(new NetherRouteHorizonSafetyInput(
            start.CurrentErosion,
            start.CurrentHpPermille,
            steps,
            builderInput.RunKind == NetherRunKind.Nether2
                ? start.SoftErosionLimit
                : HorizonSoftErosionLimit,
            start.HardErosionLimit
        )
        {
            IsVisibleHorizonComplete = true,
            StrategyMode = builderInput.StrategyMode,
            PrimaryResearchFamily = builderInput.PrimaryResearchFamily,
            RunKind = builderInput.RunKind,
            MaxErosionPointPeak = builderInput.MaxErosionPointPeak,
        });
    }

    private static IReadOnlyList<IReadOnlyList<long>> FindTerminalPaths(
        long start,
        IReadOnlyDictionary<long, FloorState> states,
        IReadOnlySet<long> terminals,
        IReadOnlyDictionary<long, List<long>> successors,
        IReadOnlySet<long> cyclic,
        out bool pathCapExceeded
    )
    {
        var paths = new List<IReadOnlyList<long>>();
        var current = new List<long>();
        var visiting = new HashSet<long>();
        bool capped = false;
        Visit(start);
        pathCapExceeded = capped;
        return paths;

        void Visit(long nodeId)
        {
            if (capped)
                return;
            if (cyclic.Contains(nodeId)
                || !states.TryGetValue(nodeId, out FloorState state)
                || !state.IsKnown
                || !state.IsEligibleForTerminalPath
                || !visiting.Add(nodeId))
            {
                return;
            }
            current.Add(nodeId);
            if (terminals.Contains(nodeId))
            {
                if (paths.Count >= MaxEnumeratedPathsPerNode)
                {
                    capped = true;
                    current.RemoveAt(current.Count - 1);
                    visiting.Remove(nodeId);
                    return;
                }
                paths.Add(current.ToArray());
            }
            else if (successors.TryGetValue(nodeId, out List<long>? next))
            {
                foreach (long successor in next)
                {
                    Visit(successor);
                    if (capped)
                        break;
                }
            }
            current.RemoveAt(current.Count - 1);
            visiting.Remove(nodeId);
        }
    }

    private static string BuildUnknownDetail(
        NetherRouteSafetyFloorInput floor,
        bool exitKnown,
        bool terminalKindMatches,
        bool hasProjectedMetadata,
        bool evaluationKnown,
        NetherPauseReason evaluationPauseReason,
        bool graphInvalid,
        bool duplicateOrInvalidId
    )
    {
        var reasons = new List<string>();
        if (!string.IsNullOrWhiteSpace(floor.Detail))
            reasons.Add(floor.Detail);
        if (!exitKnown)
            reasons.Add("safe-exit:unknown");
        if (!terminalKindMatches)
            reasons.Add("terminal-kind:mismatch");
        if (!hasProjectedMetadata)
            reasons.Add("projection-metadata:missing");
        if (!evaluationKnown)
            reasons.Add("evaluation:" + evaluationPauseReason);
        if (graphInvalid)
            reasons.Add("graph:invalid-predecessor");
        if (duplicateOrInvalidId)
            reasons.Add("graph:duplicate-or-invalid-node-id");
        return reasons.Count == 0 ? "unknown-without-component-detail" : string.Join("|", reasons);
    }

    private static Dictionary<long, List<long>> CreateSuccessorIndex(
        IReadOnlyDictionary<long, NetherRouteSafetyFloorInput> nodes,
        ISet<long> graphInvalid
    )
    {
        var successors = new Dictionary<long, List<long>>();
        foreach (long floorId in nodes.Keys)
            successors[floorId] = new List<long>();

        foreach ((long floorId, NetherRouteSafetyFloorInput floor) in nodes)
        {
            IReadOnlyList<long>? previousIds = floor.ServerNode.PreviousFloorIds;
            if (previousIds == null)
            {
                graphInvalid.Add(floorId);
                continue;
            }
            foreach (long previousId in previousIds)
            {
                if (!nodes.ContainsKey(previousId))
                {
                    graphInvalid.Add(floorId);
                    continue;
                }
                successors[previousId].Add(floorId);
            }
        }
        return successors;
    }

    private static HashSet<long> ResolveTerminals(
        IReadOnlyDictionary<long, NetherRouteSafetyFloorInput> nodes,
        IReadOnlySet<long>? requestedTerminals,
        out bool valid
    )
    {
        valid = requestedTerminals != null && requestedTerminals.Count > 0;
        var terminals = new HashSet<long>();
        if (requestedTerminals == null)
            return terminals;

        foreach (long terminalId in requestedTerminals)
        {
            if (!nodes.TryGetValue(terminalId, out NetherRouteSafetyFloorInput? terminal)
                || terminal.ServerNode.NodeType != NetherFloorNodeType.Boss
                || terminal.EvaluationInput.Kind != NetherFloorSafetyKind.NecessaryTerminal)
            {
                valid = false;
                continue;
            }
            terminals.Add(terminalId);
        }
        return terminals;
    }

    private static HashSet<long> FindCycleNodes(
        IEnumerable<long> floorIds,
        IReadOnlyDictionary<long, List<long>> successors
    )
    {
        var colors = new Dictionary<long, int>();
        var stack = new List<long>();
        var stackPositions = new Dictionary<long, int>();
        var cyclic = new HashSet<long>();

        foreach (long floorId in floorIds)
        {
            if (!colors.ContainsKey(floorId))
                Visit(floorId);
        }
        return cyclic;

        void Visit(long floorId)
        {
            colors[floorId] = 1;
            stackPositions[floorId] = stack.Count;
            stack.Add(floorId);
            foreach (long nextId in successors[floorId])
            {
                if (!colors.TryGetValue(nextId, out int color))
                {
                    Visit(nextId);
                    continue;
                }
                if (color != 1 || !stackPositions.TryGetValue(nextId, out int cycleStart))
                    continue;
                for (int index = cycleStart; index < stack.Count; index++)
                    cyclic.Add(stack[index]);
            }
            stack.RemoveAt(stack.Count - 1);
            stackPositions.Remove(floorId);
            colors[floorId] = 2;
        }
    }

    private static bool TryGetMinimumWorstCaseCost(
        long floorId,
        IReadOnlyDictionary<long, FloorState> states,
        IReadOnlySet<long> terminals,
        IReadOnlyDictionary<long, List<long>> successors,
        IReadOnlySet<long> cyclic,
        IDictionary<long, int> costs,
        ISet<long> visiting,
        out int cost
    )
    {
        if (costs.TryGetValue(floorId, out cost))
            return true;
        if (cyclic.Contains(floorId)
            || !states.TryGetValue(floorId, out FloorState state)
            || !state.IsKnown
            || !state.IsEligibleForTerminalPath
            || !visiting.Add(floorId))
        {
            cost = UnknownErosion;
            return false;
        }

        try
        {
            if (terminals.Contains(floorId))
            {
                cost = state.ProjectedErosionDelta;
                costs[floorId] = cost;
                return true;
            }

            bool foundTerminalPath = false;
            int smallestSuccessorCost = UnknownErosion;
            foreach (long nextId in successors[floorId])
            {
                if (!TryGetMinimumWorstCaseCost(
                    nextId,
                    states,
                    terminals,
                    successors,
                    cyclic,
                    costs,
                    visiting,
                    out int successorCost
                ))
                    continue;
                if (!foundTerminalPath || successorCost < smallestSuccessorCost)
                {
                    foundTerminalPath = true;
                    smallestSuccessorCost = successorCost;
                }
            }
            if (!foundTerminalPath)
            {
                cost = UnknownErosion;
                return false;
            }

            cost = checked(state.ProjectedErosionDelta + smallestSuccessorCost);
            costs[floorId] = cost;
            return true;
        }
        catch (OverflowException)
        {
            cost = UnknownErosion;
            return false;
        }
        finally
        {
            visiting.Remove(floorId);
        }
    }

    private static int TryGetProjectedDelta(int currentErosion, NetherFloorSafetyEvaluation evaluation)
    {
        if (!evaluation.ProjectedMaximumErosion.HasValue)
            return UnknownErosion;
        try
        {
            return checked(evaluation.ProjectedMaximumErosion.Value - currentErosion);
        }
        catch (OverflowException)
        {
            return UnknownErosion;
        }
    }

    private static bool IsHpSafe(
        NetherFloorSafetyInput input,
        int? projectedHpDelta,
        NetherRouteHpRule hpRule
    )
    {
        if (!input.AllInputsKnown
            || input.CurrentHpPermille == null
            || input.CurrentHpPermille.Count == 0
            || input.MinimumHpPermille is < 0 or > 1000)
            return false;
        if (hpRule is NetherRouteHpRule.TreasureGroupSurvival
            or NetherRouteHpRule.HpPaidKeyGroupSurvival)
        {
            if (!projectedHpDelta.HasValue)
                return false;
            try
            {
                return input.CurrentHpPermille
                    .Where(hpPermille => hpPermille > 0)
                    .Any(hpPermille => checked(hpPermille + projectedHpDelta.Value) > 0);
            }
            catch (OverflowException)
            {
                return false;
            }
        }
        if (hpRule != NetherRouteHpRule.OrdinaryAllLivingSurvive)
            return false;

        foreach (int hpPermille in input.CurrentHpPermille)
        {
            if (hpPermille is < 0 or > 1000)
                return false;
            if (input.NodeType is NetherFloorNodeType.Battle
                or NetherFloorNodeType.MiniBoss
                or NetherFloorNodeType.Boss)
            {
                if (hpPermille < input.MinimumHpPermille)
                    return false;
                continue;
            }
            if (hpPermille < input.MinimumHpPermille)
            {
                if (!projectedHpDelta.HasValue)
                    return false;
                try
                {
                    if (checked(hpPermille + projectedHpDelta.Value) < input.MinimumHpPermille)
                        return false;
                }
                catch (OverflowException)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static bool IsCombat(NetherFloorNodeType nodeType) => nodeType is
        NetherFloorNodeType.Battle
        or NetherFloorNodeType.MiniBoss
        or NetherFloorNodeType.Boss;

    private readonly record struct FloorState(
        bool IsKnown,
        bool IsEligibleForTerminalPath,
        int ProjectedErosionDelta
    );

    private sealed class MutableContext
    {
        private readonly Dictionary<long, int> _minimumWorstCase = new();
        private readonly Dictionary<long, bool> _hpSafe = new();
        private readonly Dictionary<long, bool> _known = new();
        private readonly Dictionary<long, bool> _hardSafe = new();
        private readonly Dictionary<long, int> _safeCodeOpportunity = new();
        private readonly Dictionary<long, int> _projectedErosion = new();
        private readonly Dictionary<long, int> _projectedHp = new();
        private readonly Dictionary<long, string> _unknownDetail = new();
        private readonly Dictionary<long, NetherStrategyUnknownReasonCode> _unknownReasonCode = new();
        private readonly Dictionary<long, int> _peakErosion = new();
        private readonly Dictionary<long, int> _minimumActiveHp = new();
        private readonly Dictionary<long, string> _horizonRejection = new();
        private readonly Dictionary<long, bool> _requiresUserPause = new();
        private readonly Dictionary<long, NetherRouteHorizonSafetyEvaluation> _horizonEvaluation = new();
        private readonly Dictionary<long, IReadOnlyList<NetherRouteHorizonSafetyEvaluation>> _eligibleHorizons = new();
        private readonly int _maximumFloorLevel;
        private readonly NetherRunKind _runKind;

        public MutableContext(int maximumFloorLevel, NetherRunKind runKind = NetherRunKind.Nether1)
        {
            _maximumFloorLevel = maximumFloorLevel;
            _runKind = runKind;
        }

        public void AddUnknown(
            long floorId,
            string detail,
            NetherStrategyUnknownReasonCode unknownReasonCode = NetherStrategyUnknownReasonCode.None
        )
        {
            _minimumWorstCase[floorId] = UnknownErosion;
            _hpSafe[floorId] = false;
            _known[floorId] = false;
            _hardSafe[floorId] = false;
            _safeCodeOpportunity[floorId] = UnknownScalar;
            _projectedErosion[floorId] = UnknownErosion;
            _projectedHp[floorId] = UnknownScalar;
            _unknownDetail[floorId] = detail;
            _unknownReasonCode[floorId] = unknownReasonCode == NetherStrategyUnknownReasonCode.None
                ? NetherStrategyUnknownReasonCodes.FromDetail(detail)
                : unknownReasonCode;
            _peakErosion[floorId] = UnknownErosion;
            _minimumActiveHp[floorId] = UnknownScalar;
            _horizonRejection[floorId] = detail;
            _requiresUserPause[floorId] = false;
            _horizonEvaluation.Remove(floorId);
            _eligibleHorizons.Remove(floorId);
        }

        public void SetUnsafe(
            long floorId,
            string detail,
            NetherStrategyUnknownReasonCode unknownReasonCode = NetherStrategyUnknownReasonCode.None
        ) => AddUnknown(floorId, detail, unknownReasonCode);

        public void SetKnown(
            long floorId,
            bool hpSafe,
            int projectedErosion,
            int projectedHp,
            int safeCodeOpportunity
        )
        {
            _hpSafe[floorId] = hpSafe;
            _known[floorId] = true;
            _hardSafe[floorId] = false;
            _projectedErosion[floorId] = projectedErosion;
            _projectedHp[floorId] = projectedHp;
            _safeCodeOpportunity[floorId] = safeCodeOpportunity;
            _unknownDetail.Remove(floorId);
            _unknownReasonCode.Remove(floorId);
        }

        public void SetTerminalCost(long floorId, int cost)
        {
            _minimumWorstCase[floorId] = cost;
            _hardSafe[floorId] = true;
        }

        public void SetHardUnsafe(long floorId)
        {
            _minimumWorstCase[floorId] = UnknownErosion;
            _hardSafe[floorId] = false;
            if (!_unknownReasonCode.TryGetValue(floorId, out NetherStrategyUnknownReasonCode sourceCode)
                || sourceCode == NetherStrategyUnknownReasonCode.None)
            {
                _unknownReasonCode[floorId] = NetherStrategyUnknownReasonCode.RouteSafetyContextUnavailable;
            }
        }

        public void SetHorizonEligible(
            long floorId,
            IReadOnlyList<NetherRouteHorizonSafetyEvaluation> evaluations,
            int currentErosion
        )
        {
            NetherRouteHorizonSafetyEvaluation evaluation = evaluations[0];
            _hardSafe[floorId] = true;
            _hpSafe[floorId] = true;
            _minimumWorstCase[floorId] = checked(evaluation.FinalErosion!.Value - currentErosion);
            _peakErosion[floorId] = evaluation.PeakErosion!.Value;
            _minimumActiveHp[floorId] = evaluation.MinimumActiveCharacterHpPermille!.Value;
            _horizonRejection[floorId] = string.Empty;
            _requiresUserPause[floorId] = false;
            _horizonEvaluation[floorId] = evaluation;
            _eligibleHorizons[floorId] = evaluations;
            _unknownReasonCode.Remove(floorId);
        }

        public void SetHorizonRejected(long floorId, NetherRouteHorizonSafetyEvaluation evaluation)
        {
            _hardSafe[floorId] = false;
            _hpSafe[floorId] = false;
            _minimumWorstCase[floorId] = UnknownErosion;
            _peakErosion[floorId] = evaluation.PeakErosion ?? UnknownErosion;
            _minimumActiveHp[floorId] = evaluation.MinimumActiveCharacterHpPermille ?? UnknownScalar;
            _horizonRejection[floorId] = string.IsNullOrWhiteSpace(evaluation.RejectionDetail)
                ? "visible-horizon-incomplete"
                : evaluation.RejectionDetail;
            _requiresUserPause[floorId] = evaluation.RequiresUserPause;
            _horizonEvaluation[floorId] = evaluation;
            _eligibleHorizons.Remove(floorId);
            // Horizon rejection is a separate outcome/detail. Preserve the originating source
            // component code from AddUnknown/SetUnsafe so party, master-data, inventory,
            // transaction, recovery, and route distinctions survive graph finalization.
            if (!_unknownReasonCode.TryGetValue(floorId, out NetherStrategyUnknownReasonCode sourceCode)
                || sourceCode == NetherStrategyUnknownReasonCode.None)
            {
                _unknownReasonCode[floorId] = NetherStrategyUnknownReasonCodes.FromDetail(
                    _horizonRejection[floorId]
                );
            }
        }

        public NetherRouteSafetyContext ToImmutable() => new()
        {
            MaximumFloorLevel = _maximumFloorLevel,
            MinimumWorstCaseErosionToTerminal = _minimumWorstCase,
            HpSafeByFloorId = _hpSafe,
            KnownNodeByFloorId = _known,
            HardSafeByFloorId = _hardSafe,
            SafeCodeOpportunityByFloorId = _safeCodeOpportunity,
            ProjectedErosionDeltaByFloorId = _projectedErosion,
            ProjectedHpDeltaByFloorId = _projectedHp,
            UnknownDetailByFloorId = _unknownDetail,
            UnknownReasonCodeByFloorId = _unknownReasonCode,
            PeakErosionByFloorId = _peakErosion,
            MinimumActiveCharacterHpPermilleByFloorId = _minimumActiveHp,
            HorizonRejectionByFloorId = _horizonRejection,
            RequiresUserPauseByFloorId = _requiresUserPause,
            HorizonEvaluationByFloorId = _horizonEvaluation,
            EligibleHorizonsByFloorId = _eligibleHorizons,
            RunKind = _runKind,
        };
    }
}
