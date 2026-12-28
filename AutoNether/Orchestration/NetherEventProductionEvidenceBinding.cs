#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Joins the exact pre-entry proof and the immutable strategy package to a newly mapped native
/// Event/Recovery/Treasure popup. The native callback remains the only mutation seam; this class
/// only carries the route commitment and mode facts across that seam.
/// </summary>
internal static class NetherEventProductionEvidenceBinding
{
    private static readonly NetherErosionPolicy ErosionPolicy = new();
    private static readonly NetherActiveCodeErosionProjection EmptyActiveCodeErosion = new()
    {
        ErosionProjectionKnown = true,
        CodeHash = "nether-codes:none",
        ErosionEffects = Array.Empty<NetherCodeEffect>(),
    };

    public static NetherRuntimePopupContext Bind(
        NetherRuntimePopupContext popup,
        NetherStrategyEvidencePackage? package,
        NetherRuntimeInteractivePreEntryInputsResult? interactive,
        NetherAutoClimbSettings settings,
        NetherActiveCodeErosionProjection? activeCodeErosion = null,
        int? liveErosionPoint = null,
        int? liveMaxErosionPoint = null
    )
    {
        if (popup == null)
            throw new ArgumentNullException(nameof(popup));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        if (popup.Kind is not (NetherRuntimePopupKind.Event
            or NetherRuntimePopupKind.Recovery
            or NetherRuntimePopupKind.Treasure))
            return popup;

        bool researchFactsKnown = settings.StrategyMode != NetherStrategyMode.Research;
        bool researchIncomplete = false;
        string researchError = string.Empty;
        if (settings.StrategyMode == NetherStrategyMode.Research && package != null)
        {
            researchFactsKnown = TryMapResearchObjective(
                package,
                settings,
                out researchIncomplete,
                out researchError
            );
        }
        else if (settings.StrategyMode == NetherStrategyMode.Research && package == null)
        {
            researchFactsKnown = false;
            researchError = "event-strategy-package-unavailable";
        }

        NetherRuntimeInteractivePreEntryInputsResult? exactInteractive =
            HasMatchingInteractiveSnapshot(package, interactive)
                ? interactive
                : null;
        popup = popup with
        {
            RouteOwnedNodeId = ResolveRouteOwnedNodeId(popup, package, exactInteractive),
        };

        NetherEventOption[] boundOptions = popup.Options
            .Select(option => BindOption(
                popup,
                option,
                package,
                exactInteractive,
                settings,
                researchFactsKnown,
                researchIncomplete,
                researchError
            ))
            .ToArray();
        NetherRuntimePopupContext boundPopup = popup with
        {
            Options = boundOptions,
            // Scope the fail-closed complete Recovery policy to a native row that actually owns one
            // of the bound part proofs. A row the route deferred past an unsettled Battle carries no
            // proof yet and must keep option-local scoring instead of terminating the climb.
            RequireCompleteRecoveryBranchSafety = popup.RequireCompleteRecoveryBranchSafety
                && boundOptions.Any(option => option.RecoveryBranchSafety != null),
        };
        NetherEventStrategyEvidence evidence = AggregateStrategyEvidence(
            boundOptions,
            settings,
            researchFactsKnown,
            researchIncomplete,
            researchError
        );
        IReadOnlyDictionary<NetherEventCommitmentKey, NetherEventCommitment> commitments =
            BuildCommitments(
                boundPopup,
                package,
                exactInteractive,
                settings,
                activeCodeErosion ?? EmptyActiveCodeErosion,
                liveErosionPoint,
                liveMaxErosionPoint
            );

        return boundPopup with
        {
            PreFloorErosionPoint = package?.Server?.ErosionPoint ?? boundPopup.PreFloorErosionPoint,
            EventStrategyEvidence = evidence,
            ExpectedEventCommitment = commitments.Count == 1
                ? commitments.Values.Single()
                : null,
            ExpectedEventCommitments = commitments,
        };
    }

    /// <summary>
    /// Binds the selected-branch rank-five Shop commitment to the mapped native Shop popup.
    /// A Shop key is native content with one authoritative 200-gold payment; an absent or
    /// non-Shop decision leaves the popup uncommitted so dispatch can fail closed.
    /// </summary>
    public static NetherRuntimePopupContext BindRankFiveShopCommitment(
        NetherRuntimePopupContext popup,
        NetherRankFiveKeyProcurementDecision? decision,
        NetherRunKind runKind = NetherRunKind.Nether1
    )
    {
        if (popup == null)
            throw new ArgumentNullException(nameof(popup));
        if (decision?.Commitment is not NetherRankFiveKeyProcurementCommitment commitment
            || commitment.SourceKind != NetherKeyProcurementSourceKind.ShopGold200
            || !commitment.IsValid)
        {
            return popup;
        }
        NetherShopContent[] exactBags = (popup.ShopContents ?? Array.Empty<NetherShopContent>())
            .Where(content => NetherCanonicalRewardTierProvider.IsEligibleBagShopContent(
                content,
                runKind
            ))
            .Take(2)
            .ToArray();
        return popup with
        {
            ShopProcurementCommitment = new NetherShopProcurementCommitment
            {
                IsKnown = true,
                RequiresRankFiveKey = true,
                KeyContentId = commitment.SourceContentId,
                KeyCost = commitment.GoldCost,
                Objective = commitment.Objective,
                RequiresRankFiveBag = exactBags.Length == 1,
                BagContentId = exactBags.Length == 1 ? exactBags[0].ContentId : 0,
                BagCost = 300,
            },
        };
    }

    private static NetherEventOption BindOption(
        NetherRuntimePopupContext popup,
        NetherEventOption option,
        NetherStrategyEvidencePackage? package,
        NetherRuntimeInteractivePreEntryInputsResult? interactive,
        NetherAutoClimbSettings settings,
        bool researchFactsKnown,
        bool researchIncomplete,
        string researchError
    )
    {
        bool exact = option.RequiresExactBinding || popup.Kind == NetherRuntimePopupKind.Event;
        bool hasProjection = TryFindProjection(
            interactive,
            option,
            popup.RouteOwnedNodeId,
            out NetherInteractiveOptionProjection? projection,
            out long projectionNodeId
        );
        NetherStrategyVisibleMapEvidence? visible = package?.VisibleMap is { IsKnown: true, Value: not null }
            ? package.VisibleMap.Value
            : null;
        long evidenceNodeId = ResolveEvidenceNodeId(popup, projection, projectionNodeId);
        bool hasVisible = TryFindVisibleOption(
            visible,
            option,
            evidenceNodeId,
            out NetherStrategyVisibleContentRow? visibleRow,
            out NetherStrategyVisibleEventOptionEvidence? visibleOption
        );
        bool dependentRows = hasVisible && HasExactDependentRows(visible, option, evidenceNodeId);
        NetherInteractivePartialDeathEligibility? partialProof = option.PartialDeathEligibility
            ?? projection?.PartialDeathEligibility;
        NetherRankFiveKeyProcurementCommitment? rankFiveCommitment =
            projection?.RankFiveKeyProcurementCommitment
            ?? option.RankFiveKeyProcurementCommitment;
        NetherRankFiveTreasureIdentity? rankFiveObjective =
            projection?.RankFiveTreasureObjective
            ?? option.RankFiveTreasureObjective;
        bool partialEvidence = !exact || HasExactPartialDeathEvidence(
            option,
            projection,
            projectionNodeId,
            partialProof
        );
        bool route = !exact || hasProjection
            && projection!.IsKnown
            && projection.HasRouteSafetyEvidence
            && projection.RouteSafetyAllowed
            && hasVisible
            && dependentRows;
        int committedGoldMinimum = projection?.HasCommittedProcurementEvidence == true
            ? projection.CommittedGoldMinimum
            : option.CommittedGoldMinimum;
        int committedKeyMinimum = projection?.HasCommittedProcurementEvidence == true
            ? projection.CommittedKeyMinimum
            : option.CommittedKeyMinimum;
        int projectedGold = 0;
        int projectedKeys = 0;
        bool resourceProjection = package?.Server != null
            && projection != null
            && TryProjectResources(package.Server, projection.ExpectedEffects, out projectedGold, out projectedKeys);
        bool resource = !exact || resourceProjection;
        bool budget = !exact || resourceProjection
            && projectedGold >= committedGoldMinimum
            && projectedKeys >= committedKeyMinimum;
        bool semantic = !exact || string.IsNullOrWhiteSpace(option.UnknownReason)
            && option.Effects.All(effect => effect != null
                && effect.Known
                && effect.ContentKnown
                && effect.Kind != NetherEffectKind.Unknown
                && effect.Amount >= 0)
            && hasVisible
            && visibleRow!.IsKnown
            && visibleOption!.Effects.All(effect => effect.IsKnown)
            && dependentRows
            && partialEvidence
            && (projection == null || NetherEventPolicy.EffectFingerprintsEqual(
                option.Effects,
                projection.ExpectedEffects
            ));
        bool modeKnown = !exact || settings.StrategyMode != NetherStrategyMode.Research || researchFactsKnown;
        bool known = route && resource && budget && semantic && modeKnown;
        string reason = string.IsNullOrWhiteSpace(option.UnknownReason)
            ? known
                ? string.Empty
                : !hasProjection
                    ? "event-option-route-projection-unavailable"
                    : !route
                        ? projection?.RouteSafetyUnknownReason.Length > 0
                            ? projection.RouteSafetyUnknownReason
                            : "event-option-route-evidence-unavailable"
                        : !resource
                            ? "event-option-resource-evidence-unavailable"
                            : !budget
                                ? "event-option-committed-budget-would-break"
                                : !semantic
                                ? "event-option-semantic-evidence-unavailable"
                                : researchError.Length > 0
                                    ? researchError
                                    : "event-option-strategy-evidence-unavailable"
            : option.UnknownReason;
        NetherEventRewardEvidence? reward = option.RewardEvidence
            ?? projection?.Reward
            ?? FindReward(visible, option.EventId, option.EventPartId, evidenceNodeId);
        NetherEventBattleEvidence? battle = ResolveBattleEvidence(
            option,
            projection,
            visible,
            evidenceNodeId
        );
        long floorId = projection?.FloorId > 0
            ? projection.FloorId
            : package?.Server?.CurrentFloorId > 0
                ? package.Server.CurrentFloorId
                : popup.FloorId;
        long nodeId = projection?.NodeId > 0
            ? projection.NodeId
            : projectionNodeId > 0
                ? projectionNodeId
                : package?.Server?.CurrentNodeId > 0
                    ? package.Server.CurrentNodeId
                    : popup.NodeId;
        if (exact && (floorId <= 0 || nodeId <= 0))
            reason = "event-option-floor-node-identity-unavailable";
        NetherEventStrategyEvidence optionEvidence = new()
        {
            IsKnown = known && floorId > 0 && nodeId > 0,
            Mode = settings.StrategyMode,
            ResearchIncomplete = researchIncomplete,
            HasRankFiveTreasureObjective = (option.IsMandatoryRankFiveKeyObjective
                || rankFiveCommitment != null
                || rankFiveObjective.HasValue
                || partialProof?.AllowsHpPaidEventKey == true)
                && partialEvidence
                && partialProof?.ExactTreasureRank == 5,
            HasRouteEvidence = route,
            HasResourceEvidence = resource && budget,
            HasSemanticEvidence = semantic,
            HasPartialDeathEvidence = partialEvidence,
            AllowsPartialActiveDeaths = projection?.AllowsPartialActiveDeaths == true,
            UnknownReason = reason,
        };
        // The native Recovery popup exposes only its local action. Its exact continuation proof was
        // produced by the route decision and keyed by EventPartId; carry it across the popup seam so
        // the complete three-option policy has the evidence it is required to evaluate.
        NetherRecoveryBranchSafetyEvidence? recoveryBranchSafety = option.RecoveryBranchSafety;
        if (recoveryBranchSafety == null
            && popup.Kind == NetherRuntimePopupKind.Recovery
            && option.EventPartId > 0)
        {
            popup.RecoveryBranchSafetyByPartId.TryGetValue(
                option.EventPartId,
                out recoveryBranchSafety
            );
        }
        return option with
        {
            RequiresExactBinding = exact,
            FloorId = floorId,
            NodeId = nodeId,
            RecoveryBranchSafety = recoveryBranchSafety,
            BattleEvidence = battle,
            RewardEvidence = reward,
            HasRouteSafetyEvidence = projection?.HasRouteSafetyEvidence == true,
            RouteSafetyAllowed = projection?.RouteSafetyAllowed ?? false,
            RouteSafetyUnknownReason = projection?.RouteSafetyUnknownReason ?? reason,
            AllowsPartialActiveDeaths = projection?.AllowsPartialActiveDeaths == true,
            PartialDeathEligibility = partialProof,
            CommittedGoldMinimum = committedGoldMinimum,
            CommittedKeyMinimum = committedKeyMinimum,
            IsMandatoryRankFiveKeyObjective = (option.IsMandatoryRankFiveKeyObjective
                || rankFiveCommitment != null
                || rankFiveObjective.HasValue
                || partialProof?.AllowsHpPaidEventKey == true)
                && partialProof?.ExactTreasureRank == 5,
            StrategyEvidence = optionEvidence,
            RankFiveKeyProcurementCommitment = rankFiveCommitment,
            RankFiveTreasureObjective = rankFiveObjective,
            UnknownReason = known && floorId > 0 && nodeId > 0
                ? option.UnknownReason
                : reason,
        };
    }

    private static bool HasExactPartialDeathEvidence(
        NetherEventOption option,
        NetherInteractiveOptionProjection? projection,
        long projectionNodeId,
        NetherInteractivePartialDeathEligibility? proof
    )
    {
        if (proof == null)
            return projection?.AllowsPartialActiveDeaths != true;
        long nodeId = projection?.NodeId > 0 ? projection.NodeId : projectionNodeId;
        return proof.IsKnown
            && proof.EventId == option.EventId
            && proof.EventPartId == option.EventPartId
            && proof.ObjectiveNodeId == nodeId
            && (proof.AllowsHpPaidEventKey || proof.AllowsTreasureHpPayment)
            && projection?.AllowsPartialActiveDeaths == true;
    }

    private static NetherEventStrategyEvidence AggregateStrategyEvidence(
        IReadOnlyList<NetherEventOption> options,
        NetherAutoClimbSettings settings,
        bool researchFactsKnown,
        bool researchIncomplete,
        string researchError
    )
    {
        NetherEventStrategyEvidence[] known = options
            .Select(option => option.StrategyEvidence)
            .Where(evidence => evidence != null)
            .Cast<NetherEventStrategyEvidence>()
            .ToArray();
        bool route = known.Any(evidence => evidence.HasRouteEvidence);
        bool resource = known.Any(evidence => evidence.HasResourceEvidence);
        bool semantic = known.Any(evidence => evidence.HasSemanticEvidence);
        bool anyKnown = known.Any(evidence => evidence.IsKnown);
        string reason = options.Count == 0
            ? "event-option-evidence-unavailable"
            : anyKnown
            ? known.Any(evidence => !evidence.IsKnown)
                ? "some-event-options-unknown"
                : string.Empty
            : researchError.Length > 0 && settings.StrategyMode == NetherStrategyMode.Research
                ? researchError
                : "event-option-evidence-unavailable";
        return new NetherEventStrategyEvidence
        {
            IsKnown = anyKnown,
            Mode = settings.StrategyMode,
            ResearchIncomplete = researchIncomplete,
            HasRankFiveTreasureObjective = known.Any(evidence => evidence.HasRankFiveTreasureObjective),
            HasRouteEvidence = route,
            HasResourceEvidence = resource,
            HasSemanticEvidence = semantic,
            UnknownReason = reason,
        };
    }

    private static bool TryMapResearchObjective(
        NetherStrategyEvidencePackage package,
        NetherAutoClimbSettings settings,
        out bool incomplete,
        out string error
    )
    {
        incomplete = false;
        error = string.Empty;
        NetherRunKind runKind = package.Server?.RunKind ?? NetherRunKind.Nether1;
        if (runKind != NetherRunKind.Nether2 && (!package.Research.IsKnown || package.Research.Value == null))
        {
            error = string.IsNullOrWhiteSpace(package.Research.UnknownReason)
                ? "event-research-evidence-unavailable"
                : package.Research.UnknownReason;
            return false;
        }

        NetherResearchObjectiveResolution objective = NetherResearchObjectivePolicy.Resolve(
            settings.ResearchPrimaryFamily,
            settings.ResearchSecondaryFamily,
            package.Research.Value?.Families,
            runKind
        );
        if (!objective.IsValid)
        {
            error = "event-research-objective:" + objective.Detail;
            return false;
        }

        // A missing future result never proves completion. Keep the explicit Research objective
        // pending so exact route/resource/semantic evidence can still authorize this popup.
        incomplete = objective.HasIncompleteTargets;
        return true;
    }

    private static bool TryFindProjection(
        NetherRuntimeInteractivePreEntryInputsResult? interactive,
        NetherEventOption option,
        long routeOwnedNodeId,
        out NetherInteractiveOptionProjection? projection,
        out long nodeId
    )
    {
        projection = null;
        nodeId = 0;
        if (interactive == null || !interactive.IsSuccess)
            return false;
        NetherInteractiveEventOptionKey key = new(option.EventId, option.EventPartId, option.OptionNumber);
        var matches = new List<(long NodeId, NetherInteractiveOptionProjection Projection)>();
        foreach (KeyValuePair<long, NetherRuntimeInteractivePreEntryCaptureResult> entry in interactive.ByFloorNodeId)
        {
            // One MNetherFloorEvents row is shared by several map nodes, so the option key alone is
            // ambiguous whenever the frontier exposes sibling floors of the same kind. The node the
            // route committed to enter is the only floor this popup can belong to.
            if (routeOwnedNodeId > 0 && entry.Key != routeOwnedNodeId)
                continue;
            NetherInteractiveFloorPreEntrySafetyResult safety = entry.Value.Safety;
            if (!safety.IsSafe)
                continue;
            NetherInteractiveOptionProjection? candidate = null;
            int committedOptionNumber = 0;
            NetherInteractiveOptionProjection? committedProjection = null;
            bool hasCommittedSelection = safety.SafeOptionNumberByEventId.TryGetValue(
                    key.EventId,
                    out committedOptionNumber
                )
                && safety.SafeOptionProjectionByEventId.TryGetValue(
                    key.EventId,
                    out committedProjection
                )
                && committedProjection != null
                && committedProjection.OptionNumber == committedOptionNumber;

            bool isExactCommittedOption = hasCommittedSelection
                && key.OptionNumber == committedOptionNumber
                && key.EventPartId == committedProjection!.EventPartId;

            // A route with an exact selected option is justified by that option alone. Other
            // individually legal siblings are not interchangeable: their resource/erosion
            // outcomes did not justify entering this floor and must not be re-selected by popup
            // semantics. Legacy partial evidence without a selected projection retains its
            // existing option-local behavior.
            if (safety.OptionProjectionByKey.TryGetValue(key, out NetherInteractiveOptionProjection? exact)
                && exact != null
                && (!hasCommittedSelection || isExactCommittedOption))
            {
                candidate = exact;
            }
            else if (safety.SafeOptionProjectionByEventId.TryGetValue(option.EventId, out NetherInteractiveOptionProjection? selected)
                && selected != null
                && selected.OptionNumber == option.OptionNumber
                && selected.EventPartId == option.EventPartId)
            {
                candidate = selected;
            }
            if (candidate == null)
                continue;
            if (option.FloorId > 0 && candidate.FloorId != option.FloorId)
                continue;
            if (option.NodeId > 0 && candidate.NodeId != option.NodeId)
                continue;
            matches.Add((entry.Key, candidate));
        }
        if (matches.Count != 1)
            return false;
        projection = matches[0].Projection;
        nodeId = matches[0].NodeId;
        return true;
    }

    private static bool HasMatchingInteractiveSnapshot(
        NetherStrategyEvidencePackage? package,
        NetherRuntimeInteractivePreEntryInputsResult? interactive
    ) => package?.Server != null
        && interactive != null
        && interactive.IsSuccess
        && interactive.SnapshotFingerprint is NetherSnapshotFingerprint fingerprint
        && fingerprint == package.Identity.SnapshotFingerprint;

    /// <summary>
    /// Recovers node ownership only for an already-open, ownerless native floor-event popup.
    /// The native Recovery controller persists the resolved event row and callback but not the
    /// map-node coordinate.  Before F12 owns a route, the matching authoritative snapshot's
    /// current node is therefore the sole safe fallback—but only after the same snapshot's
    /// captured native floor and an exact visible popup option both confirm that identity.
    /// </summary>
    private static long ResolveRouteOwnedNodeId(
        NetherRuntimePopupContext popup,
        NetherStrategyEvidencePackage? package,
        NetherRuntimeInteractivePreEntryInputsResult? interactive
    )
    {
        if (popup.RouteOwnedNodeId > 0)
            return popup.RouteOwnedNodeId;
        if (popup.OwnerAction != NetherActionKind.None
            || !popup.HasRecoveredFloorEventTaskEvidence
            || !HasMatchingInteractiveSnapshot(package, interactive)
            || package?.Server is not NetherStrategyServerEvidence server
            || interactive == null)
        {
            return 0;
        }

        long currentNodeId = server.CurrentNodeId;
        long currentFloorId = server.CurrentFloorId;
        if (currentNodeId <= 0
            || currentFloorId <= 0
            || !interactive.ByFloorNodeId.TryGetValue(
                currentNodeId,
                out NetherRuntimeInteractivePreEntryCaptureResult? currentCapture
            )
            || !currentCapture.IsCaptured
            || currentCapture.Input is not NetherInteractiveFloorPreEntrySafetyInput currentInput
            || currentInput.FloorNodeId != currentNodeId
            || currentInput.FloorMasterId != currentFloorId)
        {
            return 0;
        }
        bool expectedMatches = popup.Kind switch
        {
            NetherRuntimePopupKind.Event => currentInput.FloorKind is NetherFloorNodeType.Event
                or NetherFloorNodeType.Roulette
                or NetherFloorNodeType.GreedAltar,
            NetherRuntimePopupKind.Recovery => currentInput.FloorKind == NetherFloorNodeType.Recovery,
            NetherRuntimePopupKind.Treasure => currentInput.FloorKind == NetherFloorNodeType.Treasure,
            _ => false,
        };
        if (!expectedMatches)
            return 0;

        // A shared MNetherFloorEvents row may be exposed by several map nodes.  At least one
        // exact native option must resolve exclusively against the captured current node before
        // it can substitute for a route-owned node.  Otherwise a stale or unrelated popup stays
        // fail-closed instead of borrowing the snapshot's identity.
        bool hasExactCurrentOption = popup.Options.Any(option =>
            TryFindProjection(
                interactive,
                option,
                currentNodeId,
                out NetherInteractiveOptionProjection? projection,
                out long projectionNodeId
            )
            && projection != null
            && projectionNodeId == currentNodeId
            && projection.NodeId == currentNodeId
            && projection.FloorId == currentFloorId
        );
        return hasExactCurrentOption ? currentNodeId : 0;
    }

    /// <summary>
    /// The map node whose published rows are this option's evidence. The route-owned node is the
    /// strongest identity; when the route owns nothing, a projection that resolved to exactly one
    /// captured node proves the same node from the option key alone. Zero means no node identity
    /// was proven, which keeps the legacy key-only join and its fail-closed ambiguity.
    /// </summary>
    private static long ResolveEvidenceNodeId(
        NetherRuntimePopupContext popup,
        NetherInteractiveOptionProjection? projection,
        long projectionNodeId
    ) => popup.RouteOwnedNodeId > 0
        ? popup.RouteOwnedNodeId
        : projection?.NodeId > 0
            ? projection.NodeId
            : projectionNodeId;

    /// <summary>
    /// The production visible map publishes one content row per rendered map node, and one
    /// <c>MNetherFloorEvents</c> row is legitimately shared by several nodes, so an
    /// (event, part, option) key alone matches every sibling. Once the route — or the recovered
    /// current-node identity — proves which node this popup belongs to, only that node's rows are
    /// its evidence. Zero keeps the legacy key-only join, which stays fail-closed on ambiguity.
    /// </summary>
    private static bool OwnsVisibleRow(
        NetherStrategyVisibleContentRow row,
        long routeOwnedNodeId
    ) => routeOwnedNodeId <= 0 || row.NodeId == routeOwnedNodeId;

    private static bool TryFindVisibleOption(
        NetherStrategyVisibleMapEvidence? visible,
        NetherEventOption option,
        long routeOwnedNodeId,
        out NetherStrategyVisibleContentRow? row,
        out NetherStrategyVisibleEventOptionEvidence? visibleOption
    )
    {
        row = null;
        visibleOption = null;
        if (visible == null)
            return false;
        NetherStrategyVisibleContentRow[] rows = visible.ContentRows
            .Where(candidate => candidate.Kind == NetherStrategyVisibleContentKind.Event
                && candidate.EventId == option.EventId
                && candidate.EventPartId == option.EventPartId
                && OwnsVisibleRow(candidate, routeOwnedNodeId))
            .ToArray();
        if (rows.Length != 1 || !rows[0].IsKnown)
            return false;
        NetherStrategyVisibleEventOptionEvidence[] options = rows[0].EventOptions
            .Where(candidate => candidate.OptionNumber == option.OptionNumber
                && candidate.EventPartId == option.EventPartId)
            .ToArray();
        if (options.Length != 1
            || options[0].Effects.Any(effect => !effect.IsKnown)
            || !VisibleOptionMatches(option, options[0]))
            return false;
        row = rows[0];
        visibleOption = options[0];
        return true;
    }

    private static bool VisibleOptionMatches(
        NetherEventOption option,
        NetherStrategyVisibleEventOptionEvidence visibleOption
    )
    {
        if (option.Effects.Any(effect => effect == null
                || !NetherEventNativeMapping.IsValidResourceEffectContentId(effect.Kind, effect.ContentId))
            || visibleOption.Effects.Any(effect => effect.IsPresent
                && !NetherEventNativeMapping.IsValidResourceEffectContentId(effect.EffectKind, effect.ContentId)))
        {
            return false;
        }
        NetherStrategyVisibleEventEffectEvidence[] presentVisibleEffects = visibleOption.Effects
            .Where(effect => effect.IsPresent)
            .ToArray();
        var canonicalVisible = new List<NetherEffect>(presentVisibleEffects.Length);
        foreach (NetherStrategyVisibleEventEffectEvidence actual in presentVisibleEffects)
        {
            if (!actual.IsKnown
                || actual.EffectKind == NetherEffectKind.Unknown
                || actual.Amount is < 0 or > int.MaxValue)
            {
                return false;
            }
            canonicalVisible.Add(new NetherEffect(actual.EffectKind, checked((int)actual.Amount))
            {
                ContentId = actual.ContentId,
            });
        }

        IReadOnlyList<NetherEffect> visibleEffects;
        IReadOnlyList<NetherEffect> optionEffects;
        try
        {
            visibleEffects = NetherEventNativeMapping.CoalesceAdditiveScalarEffects(canonicalVisible);
            optionEffects = NetherEventNativeMapping.CoalesceAdditiveScalarEffects(option.Effects);
        }
        catch (OverflowException)
        {
            return false;
        }

        if (visibleEffects.Count != optionEffects.Count)
            return false;
        for (int index = 0; index < optionEffects.Count; index++)
        {
            NetherEffect expected = optionEffects[index];
            NetherEffect actual = visibleEffects[index];
            if (expected == null
                || expected.Kind != actual.Kind
                || expected.Amount != actual.Amount
                || expected.ContentId != actual.ContentId)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasExactDependentRows(
        NetherStrategyVisibleMapEvidence? visible,
        NetherEventOption option,
        long routeOwnedNodeId
    )
    {
        if (visible == null)
            return false;
        foreach (NetherEffect effect in option.Effects)
        {
            NetherStrategyVisibleContentKind kind = effect.Kind switch
            {
                NetherEffectKind.Item => NetherStrategyVisibleContentKind.Item,
                NetherEffectKind.Battle => NetherStrategyVisibleContentKind.Battle,
                _ => NetherStrategyVisibleContentKind.Unknown,
            };
            if (kind == NetherStrategyVisibleContentKind.Unknown)
                continue;
            NetherStrategyVisibleContentRow[] rows = visible.ContentRows
                .Where(row => row.Kind == kind
                    && row.EventId == option.EventId
                    && row.EventPartId == option.EventPartId
                    && OwnsVisibleRow(row, routeOwnedNodeId))
                .ToArray();
            if (rows.Length != 1 || !rows[0].IsKnown)
                return false;
            if (kind == NetherStrategyVisibleContentKind.Item && rows[0].ContentId != effect.ContentId)
                return false;
            if (kind == NetherStrategyVisibleContentKind.Item)
            {
                NetherEventRewardEvidence? reward = option.RewardEvidence ?? effect.RewardEvidence;
                if (reward == null
                    || !reward.IsKnown
                    || rows[0].MasterRowId != reward.ItemId
                    || rows[0].ItemType != reward.ItemType
                    || rows[0].ItemRarity != (int)reward.Rarity
                    || rows[0].Amount != reward.Amount)
                    return false;
            }
            if (kind == NetherStrategyVisibleContentKind.Battle)
            {
                NetherEventBattleEvidence? battle = option.BattleEvidence ?? effect.BattleEvidence;
                if (rows[0].MapFloorMasterId <= 0
                    || rows[0].MapFloorMasterId != effect.Amount
                    || (battle != null && rows[0].MasterRowId != battle.BattleId))
                    return false;
                if (battle != null
                    && (rows[0].BattleStageId != battle.BattleStageId
                        || rows[0].BattleType != battle.BattleType
                        || rows[0].CodeDropRatio != battle.CodeDropRatio))
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Native popup mapping deliberately retains a non-null BattleEvidence.Unknown record so raw
    /// battle identity is available for diagnostics. That record must not mask an exact typed
    /// projection for the same snapshot/Event/part/option. A typed candidate is accepted only
    /// when the option's battle effect identifies the same battle; mismatches remain unknown.
    /// </summary>
    private static NetherEventBattleEvidence? ResolveBattleEvidence(
        NetherEventOption option,
        NetherInteractiveOptionProjection? projection,
        NetherStrategyVisibleMapEvidence? visible,
        long routeOwnedNodeId
    )
    {
        NetherEventBattleEvidence? optionEvidence = option.BattleEvidence;
        NetherEffect? battleEffect = option.Effects.FirstOrDefault(
            effect => effect.Kind == NetherEffectKind.Battle
        );
        if (battleEffect == null)
        {
            if (optionEvidence?.IsKnown == true
                || projection?.Battle?.IsKnown == true)
            {
                long battleId = optionEvidence?.BattleId
                    ?? projection?.Battle?.BattleId
                    ?? 0;
                return NetherEventBattleEvidence.Unknown(
                    battleId,
                    "event-battle-effect-identity-unavailable"
                );
            }
            return optionEvidence
                ?? projection?.Battle
                ?? FindBattle(visible, option.EventId, option.EventPartId, routeOwnedNodeId);
        }

        bool IsExactKnown(NetherEventBattleEvidence? evidence) =>
            evidence?.IsKnown == true
            && evidence.MatchesEventEffectParameter(battleEffect.Amount);

        if (IsExactKnown(projection?.Battle))
            return projection!.Battle;
        if (IsExactKnown(battleEffect.BattleEvidence))
            return battleEffect.BattleEvidence;
        NetherEventBattleEvidence? visibleEvidence = FindBattle(
            visible,
            option.EventId,
            option.EventPartId,
            routeOwnedNodeId
        );
        if (IsExactKnown(visibleEvidence))
            return visibleEvidence;
        if (optionEvidence?.IsKnown == true
            || projection?.Battle?.IsKnown == true
            || battleEffect.BattleEvidence?.IsKnown == true
            || visibleEvidence?.IsKnown == true)
        {
            NetherEventBattleEvidence? mismatched =
                optionEvidence?.IsKnown == true ? optionEvidence
                : projection?.Battle?.IsKnown == true ? projection.Battle
                : battleEffect.BattleEvidence?.IsKnown == true ? battleEffect.BattleEvidence
                : visibleEvidence;
            return NetherEventBattleEvidence.Unknown(
                mismatched?.BattleId ?? battleEffect.Amount,
                "event-battle-identity-mismatch"
            );
        }
        return optionEvidence ?? projection?.Battle ?? battleEffect.BattleEvidence ?? visibleEvidence;
    }

    private static bool TryProjectResources(
        NetherStrategyServerEvidence server,
        IReadOnlyList<NetherEffect> effects,
        out int projectedGold,
        out int projectedKeys
    )
    {
        projectedGold = 0;
        projectedKeys = 0;
        if (server == null || server.NetherGold < 0 || server.TreasureKeyCount < 0 || effects == null)
            return false;
        return NetherEventResourceProjection.TryProject(
            server.NetherGold,
            server.TreasureKeyCount,
            effects,
            out projectedGold,
            out projectedKeys
        );
    }

    private static IReadOnlyDictionary<NetherEventCommitmentKey, NetherEventCommitment> BuildCommitments(
        NetherRuntimePopupContext popup,
        NetherStrategyEvidencePackage? package,
        NetherRuntimeInteractivePreEntryInputsResult? interactive,
        NetherAutoClimbSettings settings,
        NetherActiveCodeErosionProjection activeCodeErosion,
        int? liveErosionPoint = null,
        int? liveMaxErosionPoint = null
    )
    {
        var commitments = new Dictionary<NetherEventCommitmentKey, NetherEventCommitment>();
        if (package?.Server == null
            || interactive == null
            || !interactive.IsSuccess
            || interactive.SnapshotFingerprint is not NetherSnapshotFingerprint fingerprint
            || fingerprint != package.Identity.SnapshotFingerprint
            || !Nether2FloorEntryErosionPolicy.TryResolveInteractiveModifiers(
                package.Server.RunKind,
                package.Server.ErosionPoint,
                package.Server.DifficultyErosionBonus,
                liveErosionPoint ?? package.Server.ErosionPoint,
                activeCodeErosion,
                out NetherInteractiveErosionModifiers interactiveModifiers,
                out _
            ))
        {
            return commitments;
        }

        int effectiveErosion = package.Server.ErosionPoint;
        int effectiveMaxErosion = package.Server.MaxErosionPoint;
        if (liveErosionPoint.HasValue)
        {
            // Validates Nether2 /nether/floor/select entry erosion against the pre-click package
            // snapshot (also covering erosion-preserving multi-round Roulette; an erosion-mutating
            // mid-floor multi-stage event intentionally fails closed unless refreshed).
            if (!Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
                    package.Server.RunKind,
                    package.Server.ErosionPoint,
                    package.Server.DifficultyErosionBonus,
                    interactiveModifiers.ConfirmedAdditionDelta,
                    liveErosionPoint.Value,
                    interactiveModifiers.OptionalAdditionDelta
                ))
            {
                return commitments;
            }
            effectiveErosion = liveErosionPoint.Value;
            effectiveMaxErosion = Math.Max(
                package.Server.MaxErosionPoint,
                Math.Max(liveMaxErosionPoint ?? 0, effectiveErosion)
            );
        }

        foreach (NetherEventOption option in popup.Options.Where(option => option.RequiresExactBinding))
        {
            if (option.StrategyEvidence?.IsKnown != true
                || !TryFindProjection(
                    interactive,
                    option,
                    popup.RouteOwnedNodeId,
                    out NetherInteractiveOptionProjection? projection,
                    out long projectionNodeId
                )
                || projection == null
                || !projection.IsKnown
                || !projection.HasRouteSafetyEvidence
                || !projection.RouteSafetyAllowed
                || option.FloorId <= 0
                || option.NodeId <= 0
            || !package.VisibleMap.IsKnown
            || package.VisibleMap.Value == null
                || !TryFindVisibleOption(
                    package.VisibleMap.Value,
                    option,
                    ResolveEvidenceNodeId(popup, projection, projectionNodeId),
                    out _,
                    out _
                )
                || !TryProjectResources(
                    package.Server,
                    projection.ExpectedEffects,
                    out int projectedGold,
                    out int projectedKeys
                ))
            {
                continue;
            }
            NetherEventRewardEvidence? reward = projection.Reward
                ?? FindReward(
                    package.VisibleMap.Value,
                    projection.EventId,
                    projection.EventPartId,
                    ResolveEvidenceNodeId(popup, projection, projectionNodeId)
                );
            NetherEventBattleEvidence? battle = projection.Battle
                ?? FindBattle(
                    package.VisibleMap.Value,
                    projection.EventId,
                    projection.EventPartId,
                    ResolveEvidenceNodeId(popup, projection, projectionNodeId)
                );
            if (projection.ExpectedEffects.Any(effect => effect.Kind == NetherEffectKind.Item)
                    && (reward == null || !reward.IsKnown)
                || projection.ExpectedEffects.Any(effect => effect.Kind == NetherEffectKind.Battle)
                    && (battle == null || !battle.IsKnown))
            {
                continue;
            }
            NetherErosionProjection projectedErosion = ErosionPolicy.ProjectEffects(
                effectiveErosion,
                option.Effects,
                interactiveModifiers.Primary,
                settings.EffectiveErosionLimit(package.Server.RunKind),
                isMandatoryBoss: false,
                package.Server.RunKind,
                effectiveMaxErosion
            );
            if (!projectedErosion.IsAllowed)
                continue;
            int? alternateProjectedErosion = null;
            if (interactiveModifiers.Alternate != null)
            {
                NetherErosionProjection alternateProjection = ErosionPolicy.ProjectEffects(
                    effectiveErosion,
                    option.Effects,
                    interactiveModifiers.Alternate,
                    settings.EffectiveErosionLimit(package.Server.RunKind),
                    isMandatoryBoss: false,
                    package.Server.RunKind,
                    effectiveMaxErosion
                );
                if (!alternateProjection.IsAllowed)
                    continue;
                if (alternateProjection.ProjectedErosion != projectedErosion.ProjectedErosion)
                    alternateProjectedErosion = alternateProjection.ProjectedErosion;
            }

            NetherEventCommitment commitment = new NetherEventCommitment(
                projection.EventId,
                projection.EventPartId,
                projection.OptionNumber,
                option.Effects,
                projectedErosion.ProjectedErosion,
                projection.HpDelta
            )
            {
                FloorId = option.FloorId,
                NodeId = option.NodeId,
                Reward = reward,
                Battle = battle,
                ProjectedNetherGold = projectedGold,
                ProjectedTreasureKeys = projectedKeys,
                CommittedGoldMinimum = option.CommittedGoldMinimum,
                CommittedKeyMinimum = option.CommittedKeyMinimum,
                PartialDeathEligibility = option.PartialDeathEligibility,
                AllowsPartialActiveDeaths = projection.AllowsPartialActiveDeaths,
                RankFiveKeyProcurementCommitment = projection.RankFiveKeyProcurementCommitment
                    ?? option.RankFiveKeyProcurementCommitment,
                RankFiveTreasureObjective = projection.RankFiveTreasureObjective
                    ?? option.RankFiveTreasureObjective,
                AlternateProjectedErosion = alternateProjectedErosion,
            };
            commitments[new NetherEventCommitmentKey(
                commitment.EventId,
                commitment.EventPartId,
                commitment.FloorId,
                commitment.NodeId,
                commitment.OptionNumber
            )] = commitment;
        }
        return commitments;
    }

    private static NetherEventRewardEvidence? FindReward(
        NetherStrategyVisibleMapEvidence? visible,
        long eventId,
        long eventPartId,
        long routeOwnedNodeId
    )
    {
        NetherStrategyVisibleContentRow? row = visible?.ContentRows.FirstOrDefault(candidate =>
            candidate.Kind == NetherStrategyVisibleContentKind.Item
            && candidate.EventId == eventId
            && candidate.EventPartId == eventPartId
            && candidate.IsKnown
            && OwnsVisibleRow(candidate, routeOwnedNodeId)
        );
        if (row is not NetherStrategyVisibleContentRow exact
            || !NetherCanonicalRewardTierProvider.TryGetTypedRewardEvidence(
                exact,
                out NetherEventRewardEvidence rewardEvidence
            ))
        {
            return null;
        }
        return rewardEvidence;
    }

    private static NetherEventBattleEvidence? FindBattle(
        NetherStrategyVisibleMapEvidence? visible,
        long eventId,
        long eventPartId,
        long routeOwnedNodeId
    )
    {
        NetherStrategyVisibleContentRow? row = visible?.ContentRows.FirstOrDefault(candidate =>
            candidate.Kind is NetherStrategyVisibleContentKind.Battle or NetherStrategyVisibleContentKind.Boss
            && candidate.EventId == eventId
            && candidate.EventPartId == eventPartId
            && candidate.IsKnown
            && OwnsVisibleRow(candidate, routeOwnedNodeId)
        );
        if (row is not NetherStrategyVisibleContentRow exact
            || exact.MasterRowId <= 0
            || exact.BattleStageId <= 0
            || exact.CodeDropRatio < 0)
        {
            return null;
        }
        if (exact.EventBattleTier == NetherEventBattleTier.Unknown)
        {
            return NetherEventBattleEvidence.Unknown(
                exact.MasterRowId,
                "event-battle-semantic-tier-unavailable-for-raw-type:" + exact.BattleType
            ) with
            {
                MapFloorMasterId = exact.MapFloorMasterId,
                BattleStageId = exact.BattleStageId,
                BattleType = exact.BattleType,
                CodeDropRatio = exact.CodeDropRatio,
            };
        }
        return new NetherEventBattleEvidence(
            exact.MasterRowId,
            exact.BattleStageId,
            exact.BattleType,
            exact.CodeDropRatio,
            exact.EventBattleTier
        )
        {
            MapFloorMasterId = exact.MapFloorMasterId,
        };
    }

}
