#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Absf;
using Cysharp.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSystem.Threading;
using Project.Api;
using Project.Ingame.Exploration;
using Project.Master;
using Project.Master.NoaMessagePack;
using Project.Outgame.UI;
using Project.User;

namespace AutoNether.Services;

internal sealed partial class NetherRuntimeBridge
{
    /// <summary>Requires <see cref="_gate"/>; retires the route-scoped code projection.</summary>
    private void ClearRouteActiveCodeErosionProjectionCore()
    {
        _latestRouteActiveCodeErosionProjection = null;
        _latestRouteActiveCodeErosionFingerprint = null;
    }

    /// <summary>
    /// Binds an optional authoritative semantic provider factory. The factory is invoked with the
    /// current immutable snapshot and its returned scope must carry the same fingerprint before
    /// any typed reward or battle tier can reach the visible mapper. Null remains the native
    /// default because raw type/rarity fields do not prove those semantics.
    /// </summary>
    public void RegisterTypedSemanticProviderFactory(NetherRuntimeTypedSemanticProviderFactory? factory)
    {
        lock (_gate)
            _typedSemanticProviderFactory = factory;
    }

    internal NetherRuntimeInteractivePreEntryCaptureResult CaptureInteractivePreEntryFloor(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        object floorModel,
        IEnumerable? mapFloorRows,
        IEnumerable? eventRows,
        IEnumerable? eventPartRows,
        IEnumerable? itemRows,
        IEnumerable? battleRows,
        long floorNodeId,
        bool canCloseShop,
        IEnumerable? eventRelationRows = null,
        NetherActiveCodeErosionProjection? activeCodeErosion = null
    )
    {
        if (snapshot == null || settings == null || floorModel == null)
            return new NetherRuntimeInteractivePreEntryCaptureResult
            {
                IsCaptured = false,
                Detail = "invalid-runtime-bridge-interactive-capture-input",
            };

        return InteractivePreEntryInputCapture.Capture(
            new NetherRuntimeInteractivePreEntryCaptureRequest(
                FloorModel: floorModel,
                MapFloorRows: mapFloorRows,
                EventRows: eventRows,
                EventPartRows: eventPartRows,
                CurrentErosion: snapshot.ErosionPoint,
                ActiveHpPermille: snapshot.Characters
                    .Where(character => character.IsActive)
                    .Select(character => character.HpPermille)
                    .ToArray(),
                CurrentNetherGold: snapshot.NetherGold,
                CurrentTreasureKeys: snapshot.TreasureKeyCount,
                Settings: settings,
                CanCloseShop: canCloseShop
            )
            {
                CurrentCodes = snapshot.Codes ?? Array.Empty<NetherCodeState>(),
                CodeCapacity = snapshot.CodeCapacity,
                FloorNodeId = floorNodeId,
                EventRelationRows = eventRelationRows,
                RunKind = snapshot.RunKind,
                MaxErosionPoint = snapshot.MaxErosionPoint,
                DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
                IsAlreadyEnteredFloor = floorNodeId > 0 && floorNodeId == snapshot.CurrentNodeId,
                ActiveCodeErosion = activeCodeErosion,
                ItemRows = itemRows,
                BattleRows = battleRows,
                TypedSemanticProvider = ResolveTypedSemanticProvider(snapshot),
            }
        );
    }

    /// <summary>
    /// Managed adapter seam for hosts that have already copied the native pre-entry fields into
    /// reflection-shaped DTOs. It uses the same pure capture/evaluation path as the native bridge,
    /// then stores the exact snapshot-scoped result consumed by popup binding. No IL2CPP type is
    /// loaded by this seam; the default production path remains the native cache reader above.
    /// </summary>
    internal NetherRuntimeInteractivePreEntryInputsResult CaptureManagedInteractivePreEntryFloor(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        object floorModel,
        IEnumerable? mapFloorRows,
        IEnumerable? eventRows,
        IEnumerable? eventPartRows,
        IEnumerable? itemRows,
        IEnumerable? battleRows,
        long floorNodeId,
        bool canCloseShop,
        IEnumerable? eventRelationRows = null,
        NetherActiveCodeErosionProjection? activeCodeErosion = null
    )
    {
        if (snapshot == null || settings == null || floorModel == null || floorNodeId <= 0)
        {
            return NetherRuntimeInteractivePreEntryInputsResult.Failure(
                "invalid-managed-interactive-preentry-capture-input"
            );
        }

        ObserveAuthoritativeRouteSnapshot(snapshot.Fingerprint);
        NetherRuntimeInteractivePreEntryCaptureResult captured = CaptureInteractivePreEntryFloor(
            snapshot,
            settings,
            floorModel,
            mapFloorRows,
            eventRows,
            eventPartRows,
            itemRows,
            battleRows,
            floorNodeId,
            canCloseShop,
            eventRelationRows,
            activeCodeErosion
        );
        if (!captured.IsCaptured || captured.Input == null)
        {
            return NetherRuntimeInteractivePreEntryInputsResult.Failure(
                "managed-interactive-preentry-capture:" + captured.Detail
            );
        }

        NetherRuntimeInteractivePreEntryInputsResult result =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [floorNodeId] = captured,
                },
                snapshot.Fingerprint,
                captured.Input.TypedSemanticProvider
            );
        lock (_gate)
        {
            _latestInteractivePreEntryInputs = result;
            _latestStrategySettings = settings;
        }
        return result;
    }

    private NetherStrategyTypedSemanticProviderEvidence? ResolveTypedSemanticProvider(
        NetherSnapshot snapshot
    )
    {
        NetherRuntimeTypedSemanticProviderFactory? factory;
        lock (_gate)
            factory = _typedSemanticProviderFactory;
        if (factory == null)
            return null;

        try
        {
            NetherRuntimeTypedSemanticProviderScope? scope = factory(snapshot);
            if (scope == null
                || scope.Evidence == null
                || scope.SnapshotFingerprint != snapshot.Fingerprint)
            {
                return null;
            }
            return scope.Evidence;
        }
        catch
        {
            return null;
        }
    }

    // Static registration entry points are deliberately small; Harmony only reports native
    // lifecycle boundaries and never makes an automation decision from a postfix.
    /// <summary>
    /// Copies every live interactive FloorSelection model and its exact master rows into the
    /// fail-closed pre-entry evaluator.  Route selection consumes only an all-or-nothing
    /// result; partial or stale capture therefore remains unavailable rather than changing F12
    /// behaviour permissively.
    /// </summary>
    public NetherRuntimeInteractivePreEntryInputsResult TryCaptureInteractivePreEntryInputs(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        if (snapshot == null || settings == null)
            return NetherRuntimeInteractivePreEntryInputsResult.Failure("missing-interactive-preentry-snapshot-or-settings");

        ObserveAuthoritativeRouteSnapshot(snapshot.Fingerprint);
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> committedProcurement;
        IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> recoveryBranchSafetyByPartId;
        bool requireCompleteRecoveryBranchSafety;
        NetherRankFiveKeyProcurementDecision? rankFiveKeyProcurement;
        NetherActiveCodeErosionProjection? cachedRouteActiveCodeErosion;
        bool? researchIncomplete;
        lock (_gate)
        {
            _latestInteractivePreEntryInputs = null;
            IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> durableProcurement =
                _routeOwnedEventProcurementProducer.CaptureForSnapshot(snapshot.Fingerprint);
            committedProcurement = NetherRouteOwnedEventProcurementProducer.Merge(
                durableProcurement,
                _pendingEventProcurementByOption
            );
            _committedEventProcurementByOption =
                new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>(committedProcurement);
            _pendingEventProcurementByOption =
                new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
            recoveryBranchSafetyByPartId = new Dictionary<long, NetherRecoveryBranchSafetyEvidence>(
                _pendingRecoveryBranchSafetyByPartId
            );
            requireCompleteRecoveryBranchSafety = _requireCompleteRecoveryBranchSafety;
            rankFiveKeyProcurement = _pendingRankFiveKeyProcurement;
            cachedRouteActiveCodeErosion = _latestRouteActiveCodeErosionFingerprint == snapshot.Fingerprint
                ? _latestRouteActiveCodeErosionProjection
                : null;
            NetherStrategyEvidencePackage? strategyPackage = _latestStrategyEvidencePackage;
            researchIncomplete = settings.StrategyMode == NetherStrategyMode.Research
                && strategyPackage?.EvidenceAudit != null
                && strategyPackage.EvidenceAudit.SnapshotFingerprint == snapshot.Fingerprint
                ? NetherResearchObjectivePolicy.ToRouteIncomplete(strategyPackage.EvidenceAudit)
                : null;
        }
        NetherActiveCodeErosionProjection activeCodeErosion =
            cachedRouteActiveCodeErosion
                ?? CaptureAndCacheRouteActiveCodeErosionProjection(
                    snapshot.Fingerprint,
                    snapshot.Codes
                );
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider =
            ResolveTypedSemanticProvider(snapshot);

        object? floorSelection;
        lock (_gate)
            floorSelection = _floorSelectionController;
        if (floorSelection == null
            || !TryReadMember(floorSelection, "_netherModel", out object? netherModel)
            || netherModel == null
            || !TryReadMember(netherModel, "MapModel", out object? mapModel)
            || mapModel == null
            || !TryReadMember(mapModel, "FloorModelListPerFloorLevel", out object? perLevel)
            || perLevel == null)
        {
            return NetherRuntimeInteractivePreEntryInputsResult.Failure("missing-runtime-interactive-floor-model-list");
        }

        var expected = new Dictionary<long, NetherFloorNode>();
        foreach (NetherFloorNode node in snapshot.Floors ?? Array.Empty<NetherFloorNode>())
        {
            if (node == null || !IsInteractiveFloorKind(node.NodeType))
                continue;
            if (node.FloorId <= 0 || node.NodeId <= 0 || !expected.TryAdd(node.NodeId, node))
                return NetherRuntimeInteractivePreEntryInputsResult.Failure("invalid-or-duplicate-snapshot-interactive-floor");
        }
        if (expected.Count == 0)
        {
            NetherRuntimeInteractivePreEntryInputsResult emptyResult =
                NetherRuntimeInteractivePreEntryInputsResult.Success(
                    new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>(),
                    snapshot.Fingerprint,
                    typedSemanticProvider
                );
            lock (_gate)
            {
                _committedEventProcurementByOption =
                    new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>(
                        committedProcurement
                    );
                _latestInteractivePreEntryInputs = emptyResult;
            }
            return emptyResult;
        }

        MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
        MNetherMapFloors[]? mapRows = masterDataStore?.GetCache<MNetherMapFloors>();
        MNetherFloorEvents[]? eventRows = masterDataStore?.GetCache<MNetherFloorEvents>();
        MNetherFloorEventParts[]? eventPartRows = masterDataStore?.GetCache<MNetherFloorEventParts>();
        MNetherFloorEventRelations[]? eventRelationRows =
            TryGetOptionalMasterCache<MNetherFloorEventRelations>(masterDataStore);
        MItems[]? itemRows = masterDataStore?.GetCache<MItems>();
        MNetherFloorBattles[]? battleRows = masterDataStore?.GetCache<MNetherFloorBattles>();
        IReadOnlyList<int>? activeHp = snapshot.Characters == null
            ? null
            : snapshot.Characters.Where(character => character.IsActive).Select(character => character.HpPermille).ToArray();
        bool canCloseShop = HasExactShopCloseBinding();
        var captured = new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>();

        foreach (object levelFloors in EnumerateDictionaryValues(perLevel))
        {
            foreach (object floor in Enumerate(levelFloors))
            {
                if (!TryReadInt32(floor, "FloorType", out int rawFloorType))
                    return NetherRuntimeInteractivePreEntryInputsResult.Failure("missing-runtime-interactive-floor-type");
                if (!IsInteractiveFloorKind(ToFloorNodeType(rawFloorType)))
                    continue;

                if (!TryReadRuntimeFloorNodeIdentity(floor, out long runtimeNodeId, out string identityError))
                    return NetherRuntimeInteractivePreEntryInputsResult.Failure(identityError);
                IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> recoveryProofsForNode =
                    NetherRecoveryBranchProofScope.ForNode(
                        recoveryBranchSafetyByPartId,
                        runtimeNodeId
                    );

                var request = new NetherRuntimeInteractivePreEntryCaptureRequest(
                    FloorModel: floor,
                    MapFloorRows: mapRows,
                    EventRows: eventRows,
                    EventPartRows: eventPartRows,
                    CurrentErosion: snapshot.ErosionPoint,
                    ActiveHpPermille: activeHp,
                    CurrentNetherGold: snapshot.NetherGold,
                    CurrentTreasureKeys: snapshot.TreasureKeyCount,
                    Settings: settings,
                    CanCloseShop: canCloseShop
                )
                {
                    CurrentCodes = snapshot.Codes ?? Array.Empty<NetherCodeState>(),
                    CodeCapacity = snapshot.CodeCapacity,
                    FloorNodeId = runtimeNodeId,
                    EventRelationRows = eventRelationRows,
                    RunKind = snapshot.RunKind,
                    MaxErosionPoint = snapshot.MaxErosionPoint,
                    DifficultyErosionBonus = snapshot.DifficultyErosionBonus,
                    IsAlreadyEnteredFloor = runtimeNodeId == snapshot.CurrentNodeId,
                    ActiveCodeErosion = activeCodeErosion,
                    ItemRows = itemRows,
                    BattleRows = battleRows,
                    CommittedProcurementByOption = committedProcurement,
                    RecoveryBranchSafetyByPartId = recoveryProofsForNode,
                    // Scope the complete policy to this runtime Recovery node. A proof for the
                    // selected node must not certify a later node that reuses the same native row.
                    RequireCompleteRecoveryBranchSafety = false,
                    RankFiveKeyProcurement = rankFiveKeyProcurement,
                    ResearchIncomplete = researchIncomplete,
                    TypedSemanticProvider = typedSemanticProvider,
                };
                NetherRuntimeInteractivePreEntryCaptureResult result =
                    InteractivePreEntryInputCapture.Capture(request);
                if (requireCompleteRecoveryBranchSafety
                    && result.IsCaptured
                    && result.Input != null
                    && NetherRecoveryBranchProofScope.RequiresCompleteProofForCapturedFloor(
                        result.Input,
                        recoveryProofsForNode
                    ))
                {
                    result = InteractivePreEntryInputCapture.Capture(request with
                    {
                        RequireCompleteRecoveryBranchSafety = true,
                    });
                }
                if (!result.IsCaptured || result.Input == null)
                {
                    return NetherRuntimeInteractivePreEntryInputsResult.Failure(
                        "interactive-preentry-capture:" + result.Detail
                    );
                }
                long floorMasterId = result.Input.FloorMasterId;
                if (!expected.TryGetValue(runtimeNodeId, out NetherFloorNode? snapshotNode)
                    || snapshotNode.FloorId != floorMasterId
                    || snapshotNode.NodeType != result.Input.FloorKind)
                {
                    return NetherRuntimeInteractivePreEntryInputsResult.Failure(
                        "runtime-snapshot-interactive-floor-mismatch:node=" + runtimeNodeId + ":master=" + floorMasterId
                    );
                }
                if (!captured.TryAdd(runtimeNodeId, result))
                {
                    return NetherRuntimeInteractivePreEntryInputsResult.Failure(
                        "duplicate-runtime-interactive-node:" + runtimeNodeId
                    );
                }
            }
        }

        if (captured.Count != expected.Count)
            return NetherRuntimeInteractivePreEntryInputsResult.Failure("missing-runtime-interactive-floor-capture");
        NetherRuntimeInteractivePreEntryInputsResult capturedResult =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                captured,
                snapshot.Fingerprint,
                typedSemanticProvider
            );
        lock (_gate)
        {
            _committedEventProcurementByOption =
                new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>(
                    committedProcurement
                );
            _latestInteractivePreEntryInputs = capturedResult;
        }
        return capturedResult;
    }

    /// <summary>
    /// Reads the live possession store plus complete code and category-skill master caches.
    /// This path never uses the Safe/Risk code-ID policy mapping: IDs 30024/40024 are projected
    /// solely from their exact master effect type and parameters. It is read-only; a failed
    /// extraction deliberately leaves popup projection and route safety unknown rather than
    /// producing a zero modifier.
    /// </summary>
    public NetherActiveCodeErosionProjection TryCaptureActiveCodeErosionProjection()
    {
        try
        {
            UserData? userData = Engine.Get<UserData>();
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            MNetherCodes[]? masterRows = masterDataStore?.GetCache<MNetherCodes>();
            MNetherCodeCategorySkills[]? categorySkillRows =
                masterDataStore?.GetCache<MNetherCodeCategorySkills>();
            MNetherCodeLevelEffects[]? levelEffectRows =
                masterDataStore?.GetCache<MNetherCodeLevelEffects>();
            MNetherCodeEffectGroups[]? effectGroupRows =
                TryGetOptionalMasterCache<MNetherCodeEffectGroups>(masterDataStore);
            if (dataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType))
            {
                return NetherActiveCodeErosionProjectionMapper.Unknown("missing-nether-code-data-store");
            }
            NetherData? netherData = dataStore.GetNetherData(netherType);
            if (netherData == null)
                return NetherActiveCodeErosionProjectionMapper.Unknown("missing-nether-code-data-store");

            return ActiveCodeErosionExtractor.Extract(
                dataStore.GetPossessionNetherCodeDataEnumerable(netherType),
                masterRows,
                categorySkillRows,
                netherData.MNetherId,
                levelEffectRows,
                effectGroupRows
            );
        }
        catch (Exception ex)
        {
            return NetherActiveCodeErosionProjectionMapper.Unknown(
                "active-code-erosion-extraction-exception:" + ex.GetType().Name
            );
        }
    }

    private NetherActiveCodeErosionProjection CaptureAndCacheRouteActiveCodeErosionProjection(
        NetherSnapshotFingerprint snapshotFingerprint,
        IReadOnlyList<NetherCodeState>? snapshotCodes
    )
    {
        NetherActiveCodeErosionProjection projection = TryCaptureActiveCodeErosionProjection();
        if (projection.ErosionProjectionKnown
            && !HasMatchingActiveCodePortfolio(snapshotCodes, projection.Entries))
        {
            projection = NetherActiveCodeErosionProjectionMapper.Unknown(
                "route-active-code-erosion-snapshot-portfolio-mismatch"
            );
        }

        lock (_gate)
        {
            if (_authoritativeRouteSnapshotFingerprint == snapshotFingerprint)
            {
                _latestRouteActiveCodeErosionProjection = projection;
                _latestRouteActiveCodeErosionFingerprint = snapshotFingerprint;
            }
        }
        return projection;
    }

    private static bool IsInteractiveFloorKind(NetherFloorNodeType type) => type is
        NetherFloorNodeType.Event
        or NetherFloorNodeType.Recovery
        or NetherFloorNodeType.Shop
        or NetherFloorNodeType.Treasure
        or NetherFloorNodeType.Roulette
        or NetherFloorNodeType.GreedAltar;

    private static bool TryMapStrategyVisibleEvidence(
        NetherSnapshot snapshot,
        NetherRuntimeInteractivePreEntryInputsResult interactive,
        NetherRuntimePopupResult activeStrategyPopup,
        MasterDataStore masterDataStore,
        out NetherStrategyVisibleMapEvidence? evidence,
        out string error
    )
    {
        evidence = null;
        MNetherFloorBattles[]? nativeBattles = masterDataStore.GetCache<MNetherFloorBattles>();
        MNetherFloorEvents[]? nativeEvents = masterDataStore.GetCache<MNetherFloorEvents>();
        MNetherFloorEventParts[]? nativeParts = masterDataStore.GetCache<MNetherFloorEventParts>();
        MNetherFloorEventRelations[]? nativeEventRelations =
            TryGetOptionalMasterCache<MNetherFloorEventRelations>(masterDataStore);
        MItems[]? nativeItems = masterDataStore.GetCache<MItems>();
        if (nativeBattles == null
            || nativeEvents == null
            || nativeParts == null
            || nativeItems == null)
        {
            error = "strategy-visible-master-cache-unavailable";
            return false;
        }

        NetherStrategyVisibleEvidenceCaptureResult mapped =
            NetherStrategyVisibleEvidenceAssembler.Assemble(
                new NetherStrategyVisibleEvidenceAssemblyRequest(
                    snapshot,
                    interactive,
                    activeStrategyPopup,
                    new NetherStrategyVisibleEvidenceCaptureRequest(
                snapshot.Floors,
                nativeBattles.Where(row => row != null).Select(row =>
                    new NetherStrategyBattleMasterRow(
                        row.id,
                        row.m_nether_map_floor_id,
                        row.type,
                        row.m_nether_battle_stage_id,
                        row.code_drop_ratio
                    )
                ).ToArray(),
                Array.Empty<NetherStrategyTreasureMasterRow>(),
                nativeEvents.Where(row => row != null).Select(row =>
                    new NetherFloorEventMasterRow(
                        row.id,
                        row.m_nether_map_floor_id,
                        row.weight,
                        row.m_nether_floor_event_part_id_1,
                        row.m_nether_floor_event_part_id_2,
                        row.m_nether_floor_event_part_id_3,
                        row.m_nether_floor_event_part_id_4
                    )
                    {
                        Type = row.type,
                    }
                ).ToArray(),
                nativeParts.Where(row => row != null).Select(row =>
                    new NetherFloorEventPartMasterRow(
                        row.id,
                        row.target_type_1,
                        row.select_parameter_1,
                        row.target_type_2,
                        row.select_parameter_2,
                        row.target_type_3,
                        row.select_parameter_3,
                        row.content_type,
                        row.content_id,
                        row.amount
                    )
                    {
                        ConditionType = row.condition_type,
                        ConditionParameter = row.condition_parameter,
                        SuccessEventPartId = row.success_event_part_id,
                        FailureEventPartId = row.failure_event_part_id,
                        LotteryContentId = row.m_nether_floor_event_part_content_id,
                        LotteryAmount = row.m_nether_floor_event_part_amount,
                    }
                ).ToArray(),
                nativeItems.Where(row => row != null).Select(row =>
                    new NetherStrategyItemMasterRow(
                        row.id,
                        row.type,
                        row.rarity,
                        row.value,
                        row.possession_limit
                    )
                ).ToArray()
                    )
                    {
                        TypedSemanticProvider = interactive.TypedSemanticProvider,
                        UsesCurrentNativeTreasureEventAuthority = true,
                        EventRelationRows = nativeEventRelations?
                            .Where(row => row != null
                                && row.m_nether_map_floor_id > 0
                                && row.m_nether_floor_event_id > 0)
                            .Select(row => new NetherFloorEventRelationMasterRow(
                                row.m_nether_map_floor_id,
                                row.m_nether_floor_event_id
                            ))
                            .ToArray(),
                    }
                )
            );
        evidence = mapped.Evidence;
        error = mapped.Detail;
        return mapped.IsSuccess;
    }

    private void LogCodeMasterSemanticAudit(IEnumerable<MNetherCodes> rows, bool detailedLogging)
    {
        if (!detailedLogging)
            return;
        try
        {
            Project.NetherCodeAbilityAssetDataStore? abilityStore = Engine.Get<Project.NetherCodeAbilityAssetDataStore>();
            Project.AbilityAssetDataStore? commonAbilityStore = Engine.Get<Project.AbilityAssetDataStore>();
            NetherCodeMasterAudit[] audits = rows
                .OrderBy(row => row.id)
                .Select(row => CreateCodeMasterAudit(row, abilityStore, commonAbilityStore))
                .ToArray();
            string? audit = NetherCodeDiagnosticAudit.Format(detailedLogging, audits);
            if (audit != null
                && _codeMasterAuditDiagnosticGate.ShouldEmit("semantic-master", audit))
                NetherRuntimeSeams.LogInfo("[F12][AutoNether] " + audit);
        }
        catch (Exception ex)
        {
            // Diagnostics never alter category/rarity/level selection or erosion projection.
            // The exception type is sufficient to request a focused live dump.
            string detail = "code-master-audit=unavailable:" + ex.GetType().Name;
            if (_codeMasterAuditDiagnosticGate.ShouldEmit("semantic-master", detail))
                NetherRuntimeSeams.LogInfo("[F12][AutoNether] " + detail);
        }
    }

}
