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
    public void ObserveAuthoritativeRouteSnapshot(NetherSnapshotFingerprint snapshotFingerprint)
    {
        lock (_gate)
        {
            bool snapshotChanged = _authoritativeRouteSnapshotFingerprint is { } previousFingerprint
                && previousFingerprint != snapshotFingerprint;
            bool routeIdentityChanged = _routeOwnedEventProcurementProducer.CurrentIdentity is { } identity
                && identity.SnapshotFingerprint != snapshotFingerprint;
            if (snapshotChanged || routeIdentityChanged)
            {
                // Compare the previous authoritative key before accepting the incoming one.  The
                // pending handoff is part of that old route epoch and must not be merged into the
                // first pre-entry capture for a new snapshot.
                _latestStrategyEvidencePackage = null;
                _latestInteractivePreEntryInputs = null;
                _latestStrategySettings = null;
                ClearRouteActiveCodeErosionProjectionCore();
                _routeOwnedEventProcurementProducer.Clear();
                _committedEventProcurementByOption =
                    new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
                _pendingEventProcurementByOption =
                    new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
                _pendingRecoveryBranchSafetyByPartId =
                    new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
                _requireCompleteRecoveryBranchSafety = false;
                _pendingRankFiveKeyProcurement = null;
            }
            _routeOwnedEventProcurementProducer.InvalidateForSnapshot(snapshotFingerprint);
            _authoritativeRouteSnapshotFingerprint = snapshotFingerprint;
        }
    }

    public NetherRuntimeSnapshotResult TryCaptureSnapshot()
    {
        object? floorSelection;
        lock (_gate)
            floorSelection = _floorSelectionController;

        if (floorSelection == null)
            return NetherRuntimeSnapshotResult.Failure("missing-floor-selection-controller");
        if (!TryReadMember(floorSelection, "_netherModel", out object? model) || model == null)
            return NetherRuntimeSnapshotResult.Failure("missing-floor-selection-nether-model");

        try
        {
            UserData? userData = Engine.Get<UserData>();
            if (userData == null)
                return NetherRuntimeSnapshotResult.Failure("missing-user-data");
            NetherDataStore? dataStore = userData.NetherDataStore;
            if (dataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType, netherModel: model))
            {
                return NetherRuntimeSnapshotResult.Failure("missing-nether-data-store");
            }

            NetherData? data = dataStore.GetNetherData(netherType);
            NetherPointData? pointData = dataStore.GetNetherPointData(netherType);
            if (data == null || pointData == null)
                return NetherRuntimeSnapshotResult.Failure("missing-nether-data-store");
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (masterDataStore == null)
                return NetherRuntimeSnapshotResult.Failure("missing-master-data-store");

            if (!TryReadInt(model, "MNetherId", out long netherId)
                || !TryReadInt(model, "MNetherMapId", out long mapId)
                || !TryReadInt32(model, "StatusType", out int statusValue)
                || !TryReadInt32(model, "ErosionPoint", out int erosionPoint)
                || !TryReadInt32(model, "NetherGold", out int netherGold)
                || !TryReadInt32(model, "TreasureKey", out int treasureKey))
            {
                return NetherRuntimeSnapshotResult.Failure("missing-nether-model-member");
            }

            if (!TryMapFloors(model, out IReadOnlyList<NetherFloorNode>? floors, out string mapError))
                return NetherRuntimeSnapshotResult.Failure(mapError);
            if (!TryMapCurrentFloor(
                    model,
                    data,
                    floors!,
                    out long currentFloorId,
                    out long currentNodeId,
                    out int floorLevel,
                    out int floorIndex,
                    out string floorError
                ))
            {
                return NetherRuntimeSnapshotResult.Failure(floorError);
            }
            if (!TryMapCharacters(model, out IReadOnlyList<NetherCharacterState>? characters, out string characterError))
                return NetherRuntimeSnapshotResult.Failure(characterError);
            if (!TryLoadMasterRows(masterDataStore, mapId, out MasterRows? rows, out string masterError))
                return NetherRuntimeSnapshotResult.Failure(masterError);
            if (!TryMapCodes(dataStore, netherType, rows!, out IReadOnlyList<NetherCodeState>? codes, out string codeError))
                return NetherRuntimeSnapshotResult.Failure(codeError);
            if (!TryMapAcquiredItems(dataStore, netherType, rows!, out IReadOnlyList<NetherRewardItem>? acquiredItems, out string itemError))
                return NetherRuntimeSnapshotResult.Failure(itemError);

            NetherSessionStatus status = ToSessionStatus(statusValue);
            NetherContinuationTarget? continuationTarget = status == NetherSessionStatus.Sleep
                ? TryMapContinuationTarget(masterDataStore, data, currentFloorId)
                : null;
            NetherRunKind runKind = ToRunKind(netherType);
            ResolveDifficultyMetadata(
                masterDataStore,
                mapId,
                data.DifficultyLevel,
                out IReadOnlyList<int> availableDifficultyLevels,
                out int difficultyErosionBonus
            );

            NetherSnapshot snapshot = new()
            {
                Status = status,
                NetherId = netherId,
                MapId = mapId,
                CurrentFloorId = currentFloorId,
                CurrentNodeId = currentNodeId,
                FloorLevel = floorLevel,
                FloorIndex = floorIndex,
                MaxFloorLevel = data.MaxFloorLevel,
                ContinuanceFloorLevel = data.ContinuanceFloorLevel,
                RecoveryFloorLevel = pointData.RecoveryFloorLevel,
                MasterMaxFloorLevel = rows!.RunBoundary.MasterMaxFloorLevel,
                AuthoritativeBossFloorLevels = rows.RunBoundary.BossFloorLevels,
                ErosionPoint = erosionPoint,
                TicketCount = dataStore.GetTicketCount(),
                SignalCount = dataStore.GetSignalCount(),
                TreasureKeyCount = treasureKey,
                NetherGold = netherGold,
                CodeReloadCount = NetherCodeReloadAvailability.FromNative(
                    pointData.MaxCodeReload,
                    data.CodeReload
                ),
                CodeCapacity = pointData.MaxNetherCode,
                LockReward = pointData.LockReward,
                RunKind = runKind,
                MaxErosionPoint = data.MaxErosionPoint,
                DifficultyLevel = data.DifficultyLevel,
                MaxClearedDifficultyLevel = data.MaxClearedDifficultyLevel,
                FreePlayStack = netherType == NetherType.Nether2 ? pointData.FreeStack : 0,
                LastCodeLotteRarityType = data.LastCodeLotteRarityType,
                RouletteSuccessCount = data.RouletteSuccessCount,
                AvailableDifficultyLevels = availableDifficultyLevels,
                DifficultyErosionBonus = difficultyErosionBonus,
                ContinuationTarget = continuationTarget,
                Characters = characters!,
                Codes = codes!,
                Floors = floors!,
                AcquiredItems = acquiredItems!,
                CharacterHpHash = CreateCharacterHash(characters!),
                CodeHash = CreateCodeHash(codes!),
                MapHash = CreateMapHash(floors!),
            };
            _transitionSnapshotCache.ObserveFullSnapshot(snapshot);
            lock (_gate)
                _battleResultCharactersRequired = false;
            return NetherRuntimeSnapshotResult.Success(snapshot);
        }
        catch (Exception ex)
        {
            return NetherRuntimeSnapshotResult.Failure(
                "snapshot-map-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    public NetherFloorSceneSnapshotResult TryCaptureReadyFloorSceneSnapshot(
        long minimumGenerationExclusive = 0
    )
    {
        object? controllerBefore;
        long generationBefore;
        long observedBefore;
        long enteredBefore;
        lock (_gate)
        {
            controllerBefore = _floorSelectionController;
            generationBefore = _runtimeGeneration;
            observedBefore = _sceneObservedRuntimeGeneration;
            enteredBefore = _sceneEnteredRuntimeGeneration;
        }

        bool expectedBefore = controllerBefore != null
            && observedBefore == generationBefore
            && string.Equals(
                controllerBefore.GetType().FullName,
                FloorSelectionTypeName,
                StringComparison.Ordinal
            );
        NetherFloorSceneReadinessDecision structural = NetherFloorSceneReadiness.Evaluate(new(
            minimumGenerationExclusive,
            generationBefore,
            HasCurrentController: controllerBefore != null,
            IsExpectedCurrentController: expectedBefore,
            HasEnteredCurrentGeneration: enteredBefore == generationBefore
                && generationBefore > 0,
            HasAuthoritativeSnapshot: true,
            CaptureStayedOnCurrentController: true
        ));
        if (!structural.IsReady)
        {
            return NetherFloorSceneSnapshotResult.Waiting(
                generationBefore,
                structural.Detail
            );
        }

        NetherRuntimeSnapshotResult captured = TryCaptureSnapshot();
        object? controllerAfter;
        long generationAfter;
        long observedAfter;
        long enteredAfter;
        lock (_gate)
        {
            controllerAfter = _floorSelectionController;
            generationAfter = _runtimeGeneration;
            observedAfter = _sceneObservedRuntimeGeneration;
            enteredAfter = _sceneEnteredRuntimeGeneration;
        }

        bool stableCapture = ReferenceEquals(controllerBefore, controllerAfter)
            && generationBefore == generationAfter
            && observedBefore == observedAfter
            && enteredBefore == enteredAfter;
        bool expectedAfter = controllerAfter != null
            && observedAfter == generationAfter
            && string.Equals(
                controllerAfter.GetType().FullName,
                FloorSelectionTypeName,
                StringComparison.Ordinal
            );
        NetherFloorSceneReadinessDecision complete = NetherFloorSceneReadiness.Evaluate(new(
            minimumGenerationExclusive,
            generationAfter,
            HasCurrentController: controllerAfter != null,
            IsExpectedCurrentController: expectedAfter,
            HasEnteredCurrentGeneration: enteredAfter == generationAfter
                && generationAfter > 0,
            HasAuthoritativeSnapshot: captured.IsSuccess,
            CaptureStayedOnCurrentController: stableCapture
        ));
        if (!complete.IsReady)
        {
            string detail = complete.Detail;
            if (!captured.IsSuccess && captured.Detail.Length > 0)
                detail += ":" + captured.Detail;
            return NetherFloorSceneSnapshotResult.Waiting(generationAfter, detail);
        }

        return NetherFloorSceneSnapshotResult.Ready(
            generationAfter,
            captured.Snapshot!
        );
    }

        /// <summary>
    /// Binds the public API datastore sync flow, whose packaged ISIL is the no-Start chain
    /// <c>RequestNetherAsync → NetherDataStore.Apply → UpdateNetherDataSyncTime</c>.
    /// It is intentionally not the floor controller's CreateNetherModelAsync, which contains
    /// a NotPlayed branch to RequestNetherStartAsync.
    /// </summary>
    public NetherNativeActionResult BeginGetOnlyRefresh()
    {
        lock (_gate)
            _readOnlyRefreshTask = null;

        UserData? userData = Engine.Get<UserData>();
        NetherDataStore? dataStore = userData?.NetherDataStore;
        if (dataStore == null)
            return NetherNativeActionResult.BindingUnavailable("missing-live-nether-data-store");
        if (!TryResolveNetherType(dataStore, out NetherType netherType))
            return NetherNativeActionResult.BindingUnavailable("missing-live-nether-type");

        return TryInvokeExactStatic(
            typeof(NetherApiDataStore),
            NetherReadOnlyReconcileNativeBinding.SyncDescriptor,
            new object[] { netherType, new CancellationToken() },
            "read-only-nether-sync",
            registerNativeActionTask: false,
            observeTask: RegisterReadOnlyRefreshTask
        );
    }

    public NetherNativeActionResult PollGetOnlyRefresh()
    {
        lock (_gate)
        {
            if (_readOnlyRefreshTask == null)
                return NetherNativeActionResult.Completed("no-pending-read-only-refresh");

            NetherNativeActionResult result = PollResultTask(_readOnlyRefreshTask);
            if (result.Kind != NetherNativeActionResultKind.Started)
                _readOnlyRefreshTask = null;
            return result;
        }
    }

public NetherReadOnlySnapshotResult TryCaptureAppliedSnapshot()
    {
        bool requireFreshBattleResultCharacters;
        lock (_gate)
            requireFreshBattleResultCharacters = _battleResultCharactersRequired;
        NetherRuntimeSnapshotResult captured = NetherAppliedSnapshotCapturePolicy.Capture(
            requireFreshBattleResultCharacters,
            TryCaptureSnapshot,
            TryCaptureTransitionSnapshot
        );
        return captured.IsSuccess
            ? NetherReadOnlySnapshotResult.Success(captured.Snapshot!)
            : NetherReadOnlySnapshotResult.Failure(captured.Detail);
    }

    public NetherRuntimeSnapshotResult TryCaptureBattleResultCodeSnapshot()
    {
        NetherReadOnlySnapshotResult captured = TryCaptureAppliedSnapshot();
        return captured.IsSuccess
            ? NetherRuntimeSnapshotResult.Success(captured.Snapshot!)
            : NetherRuntimeSnapshotResult.Failure(captured.Detail);
    }

    public NetherRuntimeSnapshotResult TryCaptureRecoveredCodeSnapshot() =>
        TryCaptureSnapshot();

    public NetherRuntimeSnapshotResult TryCaptureRecoveredCodeAppliedSnapshot() =>
        TryCaptureSnapshot();

    private NetherRuntimeSnapshotResult TryCaptureTransitionSnapshot()
    {
        try
        {
            UserData? userData = Engine.Get<UserData>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (dataStore == null
                || masterDataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType))
            {
                return NetherRuntimeSnapshotResult.Failure("missing-transition-datastore-or-master");
            }
            NetherData? data = dataStore.GetNetherData(netherType);
            NetherPointData? pointData = dataStore.GetNetherPointData(netherType);
            if (data == null || pointData == null)
                return NetherRuntimeSnapshotResult.Failure("missing-transition-datastore-or-master");
            if (!TryLoadMasterRows(
                    masterDataStore,
                    data.MNetherMapId,
                    out MasterRows? rows,
                    out string masterError
                ))
            {
                return NetherRuntimeSnapshotResult.Failure("transition-master:" + masterError);
            }
            if (!TryMapCodes(
                    dataStore,
                    netherType,
                    rows!,
                    out IReadOnlyList<NetherCodeState>? codes,
                    out string codeError
                ))
            {
                return NetherRuntimeSnapshotResult.Failure("transition-codes:" + codeError);
            }
            if (!TryMapAcquiredItems(
                    dataStore,
                    netherType,
                    rows!,
                    out IReadOnlyList<NetherRewardItem>? items,
                    out string itemError
                ))
            {
                return NetherRuntimeSnapshotResult.Failure("transition-items:" + itemError);
            }

            bool requireFreshCharacters;
            lock (_gate)
                requireFreshCharacters = _battleResultCharactersRequired;
            NetherSessionStatus status = ToSessionStatus((int)data.Status);
            NetherRunKind runKind = ToRunKind(netherType);
            ResolveDifficultyMetadata(
                masterDataStore,
                data.MNetherMapId,
                data.DifficultyLevel,
                out IReadOnlyList<int> availableDifficultyLevels,
                out int difficultyErosionBonus
            );
            var state = new NetherAuthoritativeTransitionState
            {
                Status = status,
                NetherId = data.MNetherId,
                MapId = data.MNetherMapId,
                CurrentFloorId = data.MNetherMapFloorId,
                FloorLevel = data.FloorLevel,
                FloorIndex = data.FloorIndex,
                MaxFloorLevel = data.MaxFloorLevel,
                ContinuanceFloorLevel = data.ContinuanceFloorLevel,
                RecoveryFloorLevel = pointData.RecoveryFloorLevel,
                MasterMaxFloorLevel = rows!.RunBoundary.MasterMaxFloorLevel,
                AuthoritativeBossFloorLevels = rows.RunBoundary.BossFloorLevels,
                ErosionPoint = data.ErosionPoint,
                TicketCount = dataStore.GetTicketCount(),
                SignalCount = dataStore.GetSignalCount(),
                TreasureKeyCount = data.TreasureKey,
                NetherGold = data.NetherGold,
                CodeReloadCount = NetherCodeReloadAvailability.FromNative(
                    pointData.MaxCodeReload,
                    data.CodeReload
                ),
                CodeCapacity = pointData.MaxNetherCode,
                LockReward = pointData.LockReward,
                RunKind = runKind,
                MaxErosionPoint = data.MaxErosionPoint,
                DifficultyLevel = data.DifficultyLevel,
                MaxClearedDifficultyLevel = data.MaxClearedDifficultyLevel,
                FreePlayStack = netherType == NetherType.Nether2 ? pointData.FreeStack : 0,
                LastCodeLotteRarityType = data.LastCodeLotteRarityType,
                RouletteSuccessCount = data.RouletteSuccessCount,
                AvailableDifficultyLevels = availableDifficultyLevels,
                DifficultyErosionBonus = difficultyErosionBonus,
                ContinuationTarget = status == NetherSessionStatus.Sleep
                    ? TryMapContinuationTarget(masterDataStore, data, data.MNetherMapFloorId)
                    : null,
                Codes = codes!,
                AcquiredItems = items!,
            };
            NetherRuntimeSnapshotResult result = _transitionSnapshotCache.TryCompose(
                state,
                requireFreshCharacters,
                resolvedFloorId => status == NetherSessionStatus.Sleep
                    ? TryMapContinuationTarget(masterDataStore, data, resolvedFloorId)
                    : null
            );
            NetherRuntimeSeams.LogDiagnostic(
                "transition-snapshot",
                new("outcome", result.IsSuccess ? "mapped" : "failed"),
                new("status", status.ToString()),
                new("netherId", data.MNetherId.ToString()),
                new("mapId", data.MNetherMapId.ToString()),
                new("floorId", data.MNetherMapFloorId.ToString()),
                new("floorLevel", data.FloorLevel.ToString()),
                new("apiFloorIndex", data.FloorIndex.ToString()),
                new("floorResolution", result.IsSuccess
                    && result.Snapshot!.CurrentFloorId != data.MNetherMapFloorId
                        ? status == NetherSessionStatus.Play && requireFreshCharacters
                            ? "postbattle-unique-coordinate-fallback"
                            : "unique-coordinate-fallback"
                        : "exact-master-coordinate"),
                new("resolvedFloorId", result.Snapshot?.CurrentFloorId.ToString() ?? "0"),
                new("erosion", data.ErosionPoint.ToString()),
                new("maxErosion", data.MaxErosionPoint.ToString()),
                new("requireFreshCharacters", requireFreshCharacters.ToString()),
                new("codeReloadUsed", data.CodeReload.ToString()),
                new("codeReloadMaximum", pointData.MaxCodeReload.ToString()),
                new("codeReloadRemaining", state.CodeReloadCount.ToString()),
                new("codeCount", codes!.Count.ToString()),
                new("itemCount", items!.Count.ToString()),
                new("detail", result.Detail)
            );
            return result;
        }
        catch (Exception ex)
        {
            return NetherRuntimeSnapshotResult.Failure(
                "transition-snapshot-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    /// <summary>
    /// Caches the authoritative FloorSelection graph before the native Result scene owns the
    /// code popup. This intentionally runs independently of AutoClimb enablement: a user may
    /// enable at a result popup, after the FloorSelection controller has already been torn down.
    /// Failed early lifecycle captures do not overwrite an earlier successful cache; Refresh and
    /// OnEntered provide later authoritative retries.
    /// </summary>
    private void PrimeTransitionSnapshotCacheFromAuthoritativeScene(long generation, string source)
    {
        NetherRuntimeSnapshotResult primed = TryCaptureSnapshot();
        NetherRuntimeSeams.LogDiagnostic(
            "transition-snapshot-prime",
            new("action", "floor-selection-authoritative-prime"),
            new("generation", generation.ToString()),
            new("source", source),
            new("outcome", primed.IsSuccess ? "cached" : "not-ready"),
            new("detail", primed.Detail)
        );
    }

    private void TryRefreshTransitionCachePreBattleCharacters(object controller)
    {
        try
        {
            if (!TryReadMember(controller, "_netherModel", out object? model) || model == null)
                return;
            if (!TryReadInt(model, "MNetherId", out long netherId)
                || !TryReadInt(model, "MNetherMapId", out long mapId))
            {
                return;
            }
            if (!TryMapCharacters(model, out IReadOnlyList<NetherCharacterState>? characters, out _))
                return;
            _transitionSnapshotCache.ObservePreBattleCharacters(netherId, mapId, characters);
        }
        catch (Exception ex)
        {
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "pre-battle-character-cache-refresh-failed"),
                new("error", ex.GetType().Name + ":" + ex.Message)
            );
        }
    }

}
