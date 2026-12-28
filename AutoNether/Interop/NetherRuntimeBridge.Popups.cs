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
    /// <summary>
    /// Binds exact route-owned procurement state for the next interactive pre-entry capture. The
    /// state is plugin-owned route evidence; native Event rows do not expose hidden budget fields.
    /// </summary>
    public void BindEventProcurementCommitments(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    )
    {
        lock (_gate)
        {
            _pendingEventProcurementByOption = commitments == null
                ? new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>()
                : new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>(commitments);
            // Route capture is allowed to be repeated before the native Event update. Promote
            // only a non-empty exact handoff; an empty/unknown observation is not evidence that
            // the already-proven route branch no longer exists.
            _routeOwnedEventProcurementProducer.Commit(_pendingEventProcurementByOption);
        }
    }

    public void BindRecoveryBranchSafetyProofs(
        IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence>? proofs
    )
    {
        lock (_gate)
        {
            _pendingRecoveryBranchSafetyByPartId = proofs == null
                ? new Dictionary<long, NetherRecoveryBranchSafetyEvidence>()
                : new Dictionary<long, NetherRecoveryBranchSafetyEvidence>(proofs);
            // A second capture evaluates the complete policy only for the selected runtime node.
            // Every other Recovery remains local until its own authoritative replan.
            _requireCompleteRecoveryBranchSafety = true;
        }
    }

    public void CommitRouteOwnedEventProcurementCommitments(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    )
    {
        lock (_gate)
            _routeOwnedEventProcurementProducer.Commit(commitments);
    }

    public void CommitRouteOwnedEventProcurementCommitments(
        NetherRouteBranchIdentity identity,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    )
    {
        lock (_gate)
            _routeOwnedEventProcurementProducer.Commit(identity, commitments);
    }

    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        CaptureRouteOwnedEventProcurementCommitments()
    {
        lock (_gate)
            return _routeOwnedEventProcurementProducer.Capture();
    }

    /// <summary>
    /// Optional raw Event popup capture adapter for a host that already owns the native field
    /// copy. The adapter carries raw IDs/types/rarities only; semantic Battle/Reward tiers still
    /// require the separate snapshot-scoped typed provider. Null preserves the default
    /// Engine/MasterDataStore capture path.
    /// </summary>
    public void RegisterNativeEventPopupCaptureFactory(
        NetherRuntimeNativeEventPopupCaptureFactory? factory
    )
    {
        lock (_gate)
            _nativeEventPopupCaptureFactory = factory;
    }

    /// <summary>
    /// Optional managed Shop DTO adapter. The DTO must carry the current snapshot fingerprint;
    /// this path is equivalent to the native Shop mapper but never loads an IL2CPP/GameAssembly
    /// type. Raw content type/ID/amount remain correlation data and cannot prove a key.
    /// </summary>
    public void RegisterManagedShopPopupCaptureFactory(
        NetherRuntimeManagedShopPopupCaptureFactory? factory
    )
    {
        lock (_gate)
            _managedShopPopupCaptureFactory = factory;
    }

    public static void RegisterReturnPopup(object controller, object popup) => Instance.RegisterPopupCore(controller, popup, null);

    /// <summary>
    /// Captures the exact native task that owns an interactive floor popup through its final
    /// confirmation.  The earlier OnFloorClickedEventAsync return only proves that the game
    /// scheduled its UniTask.Void movement callback and is not a settlement boundary.
    /// </summary>
    public static void ObserveFloorEventSequenceTask(object controller, object sequenceTask) =>
        Instance.ObserveFloorEventSequenceTaskCore(controller, sequenceTask);

    public static void ObserveFloorEventSequenceStateMachineEnter(object stateMachine) =>
        Instance.ObserveFloorEventSequenceStateMachineEnterCore(stateMachine);

    public static void ObserveFloorEventSequenceStateMachineExit(object stateMachine) =>
        Instance.ObserveFloorEventSequenceStateMachineExitCore(stateMachine);

    internal static MethodBase? GetFloorEventSequenceStateMachinePatchTarget() =>
        ResolveBindingPatchTarget(
            NetherNativeBindingCatalog.FloorEventSequenceStateMachineMoveNext,
            "floor-event-sequence-state-machine"
        );

    /// <summary>
    /// The packaged Shop controller exposes <c>SetupPopupEvent(NetherShopPopup, Action)</c>
    /// and its generated <c>b__16_0(Unit, Action)</c> invokes that Action.  We require both
    /// exact signatures before a future pre-entry ShopOff proof can claim a close capability;
    /// the later popup action still requires the actual registered Action instance.
    /// </summary>
    private static bool HasExactShopCloseBinding()
    {
        Type? controllerType = ResolveLoadedType(ShopPopupControllerTypeName);
        if (controllerType == null)
            return false;
        NetherInteropPatchBinding setupBinding = NetherLifecycleInteropBindings.All.Single(binding =>
            binding.TypeName == ShopPopupControllerTypeName
            && binding.Method.Name == "SetupPopupEvent"
        );
        if (!TryResolveExactMethod(
                controllerType,
                setupBinding.Method,
                setupBinding.Flags,
                out _,
                out _
            ))
        {
            return false;
        }

        return NetherCodePopupInteropResolver.TryResolveGeneratedCallbackTarget(
            controllerType,
            NetherLifecycleInteropBindings.ShopCloseCallback,
            out _,
            out _,
            out _
        );
    }

    public NetherRuntimePopupResult TryGetActivePopup()
    {
        PopupRegistration? registration;
        lock (_gate)
        {
            registration = null;
            foreach (PopupRegistration? candidate in new PopupRegistration?[]
                {
                    _eventPopup,
                    _recoverPopup,
                    _treasurePopup,
                    _shopPopup,
                    _codeSelectPopup,
                    _codeListPopup,
                    _returnPopup,
                    _continuePopup,
                })
            {
                if (candidate is { IsLive: true }
                    && candidate.Value.RuntimeGeneration == _runtimeGeneration
                    && _runtimeGeneration > 0
                    && (registration == null || candidate.Value.Sequence > registration.Value.Sequence))
                    registration = candidate;
            }
        }
        if (registration == null)
            return NetherRuntimePopupResult.Failure("missing-active-native-popup");

        return TryMapPopupRegistration(registration.Value);
    }

    public NetherRuntimePopupResult TryGetOwnedPopup(NetherPlannedAction parent)
    {
        PopupRegistration? registration;
        lock (_gate)
        {
            if (parent.Kind != NetherActionKind.SelectFloor
                || _floorParentAction != parent
                || _floorParentGeneration < 1
                || !_popupOwnership.TryGetOwned(NetherActionKind.SelectFloor, _floorParentGeneration, out NetherPopupOwnership ownership))
            {
                return NetherRuntimePopupResult.Failure("missing-owned-floor-popup");
            }
            registration = FindPopupRegistration(ownership);
        }
        return registration == null
            ? NetherRuntimePopupResult.Failure("owned-floor-popup-registration-lost")
            : TryMapPopupRegistration(registration.Value);
    }

    private void TryReadLivePopupErosion(
        object? floorSelectionController,
        out int? liveErosionPoint,
        out int? liveMaxErosionPoint
    )
    {
        liveErosionPoint = null;
        liveMaxErosionPoint = null;
        if (floorSelectionController == null
            || !TryReadMember(floorSelectionController, "_netherModel", out object? model)
            || model == null)
        {
            return;
        }
        if (TryReadInt32(model, "ErosionPoint", out int erosionPoint))
            liveErosionPoint = erosionPoint;
        if (TryReadInt32(model, "MaxErosionPoint", out int modelMaxErosion))
        {
            liveMaxErosionPoint = modelMaxErosion;
            return;
        }
        try
        {
            if (TryReadLiveUserDataMaxErosion(model, out int dataMaxErosion))
                liveMaxErosionPoint = dataMaxErosion;
        }
        catch
        {
            // Managed reflection tests run without Unity/Project.dll assemblies.
        }
    }

    private static int ResolveLiveEventFloorType(object? floorSelectionController)
    {
        if (floorSelectionController != null
            && TryReadMember(floorSelectionController, "_netherModel", out object? netherModel)
            && netherModel != null
            && TryReadMember(netherModel, "CurrentFloorModel", out object? currentFloor)
            && currentFloor != null
            && TryReadInt32(currentFloor, "FloorType", out int floorType)
            && floorType is (int)NetherFloorNodeType.Roulette or (int)NetherFloorNodeType.GreedAltar)
        {
            return floorType;
        }
        return (int)NetherFloorNodeType.Event;
    }

    private NetherRuntimePopupResult TryMapPopupRegistration(PopupRegistration registration)
    {
        string controllerType = registration.Controller.GetType().FullName ?? string.Empty;
        long decisionEpoch = 0;
        long runtimeGeneration;
        bool hasRecoveredFloorEventTaskEvidence = false;
        object? floorSelectionController;
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider;
        NetherRuntimeNativeEventPopupCaptureFactory? nativeEventPopupCaptureFactory;
        NetherRuntimeManagedShopPopupCaptureFactory? managedShopPopupCaptureFactory;
        NetherSnapshotFingerprint? authoritativeSnapshotFingerprint;
        lock (_gate)
        {
            if (!registration.IsLive
                || registration.RuntimeGeneration <= 0
                || registration.RuntimeGeneration != _runtimeGeneration)
            {
                return NetherRuntimePopupResult.Failure(
                    "stale-popup-runtime-generation:registered="
                        + registration.RuntimeGeneration
                        + ":current="
                        + _runtimeGeneration
                );
            }
            runtimeGeneration = registration.RuntimeGeneration;
            floorSelectionController = _floorSelectionController;
            authoritativeSnapshotFingerprint = _authoritativeRouteSnapshotFingerprint;
            typedSemanticProvider = _latestInteractivePreEntryInputs?.TypedSemanticProvider;
            nativeEventPopupCaptureFactory = _nativeEventPopupCaptureFactory;
            managedShopPopupCaptureFactory = _managedShopPopupCaptureFactory;
            if (authoritativeSnapshotFingerprint is not NetherSnapshotFingerprint currentFingerprint
                || _latestInteractivePreEntryInputs?.SnapshotFingerprint != currentFingerprint)
            {
                typedSemanticProvider = null;
            }
            if (controllerType == CodeSelectPopupControllerTypeName)
            {
                decisionEpoch = GetOwnedPopupDecisionEpoch(new NetherOwnedPopupStageOwner(
                    registration.OwnerAction,
                    registration.OwnerGeneration,
                    registration.Sequence,
                    0
                ));
            }
            if (registration.OwnerAction == NetherActionKind.None
                && controllerType is EventPopupControllerTypeName
                    or RecoverPopupControllerTypeName
                    or TreasurePopupControllerTypeName
                && _floorSelectionController != null)
            {
                hasRecoveredFloorEventTaskEvidence = _recoveredFloorEventTaskLease.CanClaim(
                    _floorSelectionController,
                    registration.RuntimeGeneration,
                    registration.Popup,
                    registration.Sequence
                );
            }
        }
        try
        {
            NetherRuntimePopupResult mapped = controllerType switch
            {
                CodeSelectPopupControllerTypeName => TryMapCodeSelectPopup(registration),
                CodeListPopupControllerTypeName => TryMapCodeListPopup(registration),
                ContinuePopupControllerTypeName => NetherRuntimePopupResult.Success(new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.Continue }),
                ReturnPopupControllerTypeName => NetherRuntimePopupResult.Success(new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.ReturnItems }),
                ErosionCautionPopupControllerTypeName => NetherRuntimePopupResult.Success(new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.ErosionCaution }),
                EventPopupControllerTypeName => TryMapEventPopup(
                    registration,
                    NetherRuntimePopupKind.Event,
                    ResolveLiveEventFloorType(floorSelectionController),
                    floorSelectionController,
                    nativeEventPopupCaptureFactory,
                    typedSemanticProvider,
                    authoritativeSnapshotFingerprint
                ),
                RecoverPopupControllerTypeName => TryMapEventPopup(
                    registration,
                    NetherRuntimePopupKind.Recovery,
                    (int)NetherFloorNodeType.Recovery,
                    floorSelectionController,
                    nativeEventPopupCaptureFactory,
                    typedSemanticProvider,
                    authoritativeSnapshotFingerprint
                ),
                TreasurePopupControllerTypeName => TryMapEventPopup(
                    registration,
                    NetherRuntimePopupKind.Treasure,
                    (int)NetherFloorNodeType.Treasure,
                    floorSelectionController,
                    nativeEventPopupCaptureFactory,
                    typedSemanticProvider,
                    authoritativeSnapshotFingerprint
                ),
                ShopPopupControllerTypeName => TryMapShopPopup(
                    registration,
                    typedSemanticProvider,
                    managedShopPopupCaptureFactory,
                    authoritativeSnapshotFingerprint,
                    ResolveLiveRunKind(floorSelectionController)
                ),
                _ => NetherRuntimePopupResult.Failure("unsupported-native-popup-controller:" + controllerType),
            };
            if (mapped.Popup == null)
                return mapped;

            NetherRuntimePopupContext context = mapped.Popup with
            {
                RuntimeGeneration = runtimeGeneration,
                OwnerAction = registration.OwnerAction,
                OwnerGeneration = registration.OwnerGeneration,
                Sequence = registration.Sequence,
                DecisionEpoch = decisionEpoch,
                HasRecoveredFloorEventTaskEvidence = hasRecoveredFloorEventTaskEvidence,
            };
            NetherStrategyEvidencePackage? strategyPackage;
            NetherRuntimeInteractivePreEntryInputsResult? interactiveInputs;
            NetherAutoClimbSettings? strategySettings;
            NetherRankFiveKeyProcurementDecision? rankFiveKeyProcurement;
            bool requireCompleteRecoveryBranchSafety;
            IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> recoveryBranchSafetyByPartId;
            NetherRouteBranchIdentity? routeBranchIdentity;
            NetherActiveCodeErosionProjection? routeActiveCodeErosion;
            lock (_gate)
            {
                strategyPackage = _latestStrategyEvidencePackage;
                interactiveInputs = _latestInteractivePreEntryInputs;
                strategySettings = _latestStrategySettings;
                rankFiveKeyProcurement = _pendingRankFiveKeyProcurement;
                requireCompleteRecoveryBranchSafety = _requireCompleteRecoveryBranchSafety;
                recoveryBranchSafetyByPartId =
                    new Dictionary<long, NetherRecoveryBranchSafetyEvidence>(
                        _pendingRecoveryBranchSafetyByPartId
                    );
                routeBranchIdentity =
                    authoritativeSnapshotFingerprint is NetherSnapshotFingerprint routeFingerprint
                        ? _routeOwnedEventProcurementProducer.IdentityForSnapshot(routeFingerprint)
                        : null;
                routeActiveCodeErosion =
                    authoritativeSnapshotFingerprint is NetherSnapshotFingerprint erosionFingerprint
                    && _latestRouteActiveCodeErosionFingerprint == erosionFingerprint
                        ? _latestRouteActiveCodeErosionProjection
                        : null;
            }
            if (authoritativeSnapshotFingerprint is not NetherSnapshotFingerprint currentPackageFingerprint
                || strategyPackage?.Identity.SnapshotFingerprint != currentPackageFingerprint)
            {
                strategyPackage = null;
            }
            if (authoritativeSnapshotFingerprint is not NetherSnapshotFingerprint currentInteractiveFingerprint
                || interactiveInputs?.SnapshotFingerprint != currentInteractiveFingerprint)
            {
                interactiveInputs = null;
            }
            NetherShopProcurementCommitment? shopProcurementCommitment =
                NetherEventProductionEvidenceBinding.BindRankFiveShopCommitment(
                    mapped.Popup,
                    rankFiveKeyProcurement,
                    ResolveLiveRunKind(floorSelectionController)
                ).ShopProcurementCommitment;
            NetherActiveCodeErosionProjection? activeEventCodeErosion = context.Kind is (
                NetherRuntimePopupKind.Event
                or NetherRuntimePopupKind.Recovery
                or NetherRuntimePopupKind.Treasure
            )
                ? routeActiveCodeErosion
                    ?? NetherActiveCodeErosionProjectionMapper.Unknown(
                        "route-active-code-erosion-projection-unavailable"
                    )
                : null;
            long routeOwnedNodeId = context.NodeId > 0
                ? context.NodeId
                : routeBranchIdentity?.SelectedNodeId ?? 0;
            recoveryBranchSafetyByPartId = NetherRecoveryBranchProofScope.ForNode(
                recoveryBranchSafetyByPartId,
                routeOwnedNodeId
            );
            int? livePopupErosion = null;
            int? livePopupMaxErosion = null;
            if (context.Kind is (
                NetherRuntimePopupKind.Event
                or NetherRuntimePopupKind.Recovery
                or NetherRuntimePopupKind.Treasure
            ))
            {
                TryReadLivePopupErosion(
                    floorSelectionController,
                    out livePopupErosion,
                    out livePopupMaxErosion
                );
            }
            context = NetherEventProductionEvidenceBinding.Bind(
                context with
                {
                    RankFiveKeyProcurement = rankFiveKeyProcurement,
                    RequireCompleteRecoveryBranchSafety = requireCompleteRecoveryBranchSafety,
                    RecoveryBranchSafetyByPartId = recoveryBranchSafetyByPartId,
                    // The native controllers keep no node identity, so the route's own committed
                    // entry node is what correlates this popup with its pre-entry capture.
                    RouteOwnedNodeId = routeOwnedNodeId,
                    ShopProcurementCommitment = shopProcurementCommitment,
                },
                strategyPackage,
                interactiveInputs,
                strategySettings ?? new NetherAutoClimbSettings(),
                activeEventCodeErosion,
                livePopupErosion,
                livePopupMaxErosion
            );
            IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> popupCommitments =
                NetherRouteOwnedEventProcurementProducer.FromCommitments(
                    context.ExpectedEventCommitments
                );
            lock (_gate)
                _routeOwnedEventProcurementProducer.Commit(popupCommitments);
            return mapped.Kind switch
            {
                NetherRuntimePopupResultKind.Success =>
                    NetherRuntimePopupResult.Success(context),
                NetherRuntimePopupResultKind.Pending =>
                    NetherRuntimePopupResult.Pending(context, mapped.Detail),
                NetherRuntimePopupResultKind.NativeContinuation =>
                    NetherRuntimePopupResult.NativeContinuation(context, mapped.Detail),
                _ => NetherRuntimePopupResult.Failure(
                    "invalid-popup-map-result-kind:" + mapped.Kind
                ),
            };
        }
        catch (Exception ex)
        {
            return NetherRuntimePopupResult.Failure("popup-map-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private static NetherRuntimePopupResult TryMapCodeSelectPopup(PopupRegistration registration)
    {
        bool offerIdsReadable = TryReadMember(
            registration.Controller,
            "_selectableMNetherCodeIds",
            out object? rawOfferIds
        );
        int offerIdCount = 0;
        if (offerIdsReadable && rawOfferIds != null)
        {
            if (!NetherRuntimeEnumerableReader.TryRead(
                    rawOfferIds,
                    out List<object> offerIds,
                    out string enumerationDetail
                ))
            {
                return NetherRuntimePopupResult.Failure(
                    "code-offer-ids-enumeration-unavailable:" + enumerationDetail
                );
            }
            offerIdCount = offerIds.Count;
        }

        bool modelReadable = TryReadMember(registration.Controller, "_model", out object? rawModel);
        NetherCodePopupReadinessResult readiness = NetherCodePopupReadiness.Evaluate(
            offerIdsReadable,
            offerIdCount,
            modelReadable,
            rawModel != null
        );
        NetherRuntimePopupContext context = new() { Kind = NetherRuntimePopupKind.CodeOffer };
        if (readiness.IsReady)
            return NetherRuntimePopupResult.Success(context);
        return readiness.IsPending
            ? NetherRuntimePopupResult.Pending(context, readiness.Detail)
            : NetherRuntimePopupResult.Failure(readiness.Detail);
    }

    private bool IsStandaloneCodeOverflowReplacePopup(
        PopupRegistration registration,
        NetherActionKind ownerAction,
        long ownerGeneration
    )
    {
        if (!registration.IsLive
            || ownerGeneration <= 0
            || registration.OwnerAction != ownerAction
            || registration.OwnerGeneration != ownerGeneration
            || registration.Sequence <= _completedStandaloneOverflowListSequence
            || _codeSelectionFlow.SelectedCodeId > 0)
        {
            return false;
        }
        if (!TryReadCodeListPopupType(registration.Controller, out int popupType) || popupType != 2)
            return false;
        bool canCancelReplace = TryReadMember(registration.Controller, "_canCancelReplace", out object? rawCanCancel)
            && rawCanCancel is bool cancelAllowed
            && cancelAllowed;
        return !canCancelReplace;
    }

    public NetherRecoveredCheckpointObservation ObserveRecoveredCheckpoint()
    {
        PopupRegistration? registration;
        lock (_gate)
        {
            if (_recoveredCheckpointHandoffPrepared)
            {
                return NetherRecoveredCheckpointObservation.NotObserved(
                    "existing-checkpoint-handoff-already-prepared"
                );
            }
            if (_floorSelectionController == null
                || !_startStatusParentCapture.HasCandidateFor(_floorSelectionController))
            {
                return NetherRecoveredCheckpointObservation.NotObserved(
                    "no-existing-start-status-checkpoint-parent"
                );
            }

            registration = _continuePopup;
            if (registration is not PopupRegistration candidate
                || !candidate.IsLive
                || candidate.RuntimeGeneration <= 0
                || candidate.RuntimeGeneration != _runtimeGeneration)
            {
                return NetherRecoveredCheckpointObservation.Waiting(
                    "existing-checkpoint-continue-popup-not-yet-registered"
                );
            }
            if (candidate.OwnerAction != NetherActionKind.None
                || candidate.OwnerGeneration != 0)
            {
                return NetherRecoveredCheckpointObservation.BindingUnavailable(
                    "existing-checkpoint-continue-popup-already-owned:"
                        + candidate.OwnerAction + ":" + candidate.OwnerGeneration
                );
            }
            if (!_startStatusParentCapture.TryAttachPopup(_floorSelectionController)
                || !_startStatusParentCapture.TryGetParentObservation(
                    _floorSelectionController,
                    out NetherStartStatusParentObservation parent
                ))
            {
                return NetherRecoveredCheckpointObservation.BindingUnavailable(
                    "existing-checkpoint-parent-attachment-unavailable"
                );
            }
            if (parent.State != NetherStartStatusParentState.Pending)
            {
                return NetherRecoveredCheckpointObservation.BindingUnavailable(
                    "existing-checkpoint-parent-not-pending:" + parent.State + ":" + parent.Detail
                );
            }
        }

        NetherRuntimeSnapshotResult snapshot = TryCaptureSnapshot();
        if (!snapshot.IsSuccess || snapshot.Snapshot == null)
        {
            return NetherRecoveredCheckpointObservation.BindingUnavailable(
                "existing-checkpoint-snapshot:" + snapshot.Detail
            );
        }
        if (snapshot.Snapshot.Status != NetherSessionStatus.Sleep)
        {
            return NetherRecoveredCheckpointObservation.BindingUnavailable(
                "existing-checkpoint-wrong-status:" + snapshot.Snapshot.Status
            );
        }
        return NetherRecoveredCheckpointObservation.Ready(
            snapshot.Snapshot,
            "existing-start-status-continue-popup:sequence=" + registration.Value.Sequence
        );
    }

    public NetherNativeActionResult PrepareRecoveredCheckpointHandoff()
    {
        lock (_gate)
        {
            if (_recoveredCheckpointHandoffPrepared)
                return NetherNativeActionResult.Rejected("recovered-checkpoint-handoff-already-prepared");
            if (_floorSelectionController == null
                || !_startStatusParentCapture.TryGetParentObservation(
                    _floorSelectionController,
                    out NetherStartStatusParentObservation parent
                )
                || parent.State != NetherStartStatusParentState.Pending
                || _continuePopup is not PopupRegistration registration
                || !registration.IsLive
                || registration.RuntimeGeneration <= 0
                || registration.RuntimeGeneration != _runtimeGeneration
                || registration.OwnerAction != NetherActionKind.None
                || registration.OwnerGeneration != 0)
            {
                return NetherNativeActionResult.BindingUnavailable(
                    "existing-checkpoint-handoff-evidence-changed"
                );
            }

            _recoveredCheckpointHandoffPrepared = true;
            ResetRecoveredFloorEventFlow();
            return NetherNativeActionResult.Completed(
                "existing-checkpoint-handoff-prepared:sequence=" + registration.Sequence
            );
        }
    }

    private NetherNativeActionResult ConfirmTreasurePopupIfNeeded(bool recovered)
    {
        if (!_treasureConfirmLease.TryGetOwner(out NetherTreasureConfirmOwner owner))
            return NetherNativeActionResult.Completed("no-treasure-confirm");
        if (!IsCurrentTreasureConfirmOwner(owner, recovered))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "treasure-confirm-owner-registration-lost"
            );
        }

        if (_treasureConfirmTask != null)
        {
            NetherNativeActionResult confirmResult = PollResultTask(_treasureConfirmTask);
            if (confirmResult.Kind == NetherNativeActionResultKind.Started)
                return confirmResult;
            _treasureConfirmTask = null;
            if (confirmResult.Kind != NetherNativeActionResultKind.Completed)
                return confirmResult;
        }

        object popup = owner.Popup!;
        switch (_treasureConfirmLease.Stage)
        {
            case NetherTreasureConfirmStage.AwaitingSkipInvocation:
            {
                if (!TryCheckTreasureOpenAnimationStarted(
                        popup,
                        out bool animationStarted,
                        out string startCheckError
                    ))
                {
                    return NetherNativeActionResult.BindingUnavailable(startCheckError);
                }
                // HandleEventConfirmedAsync awaits RequestNetherUpdateEventAsync before opening the
                // loot overlay. Let the floor parent keep polling until OpenAnim/SkipAnim starts.
                if (!animationStarted)
                    return NetherNativeActionResult.Completed("awaiting-treasure-open-animation-start");

                if (!TryResolveExactMethod(
                        popup.GetType(),
                        NetherNativeBindingCatalog.TreasureSkip.Method,
                        InstanceFlags,
                        out string error,
                        out MethodInfo? method
                    ))
                {
                    return NetherNativeActionResult.BindingUnavailable(error);
                }
                if (!_treasureConfirmLease.TryClaimSkip(owner))
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-skip-claim-rejected"
                    );
                }

                try
                {
                    object? cancellationToken = CreateDefaultValue(
                        method!.GetParameters()[0].ParameterType
                    );
                    if (cancellationToken == null)
                    {
                        return NetherNativeActionResult.BindingUnavailable(
                            "treasure-confirm-null-cancellation-token"
                        );
                    }
                    _treasureSkipTask = method.Invoke(popup, new[] { cancellationToken });
                    if (_treasureSkipTask == null)
                    {
                        return NetherNativeActionResult.UnknownOutcome(
                            "native-treasure-skip-missing-task-after-invoke"
                        );
                    }
                    LogTreasureConfirmation(owner, recovered, "skip-invoked", "Started");
                    return NetherNativeActionResult.Started(
                        "native-treasure-skip-animation-task-started"
                    );
                }
                catch (TargetInvocationException ex)
                {
                    return NetherNativeActionResult.UnknownOutcome(
                        FormatInvocationException("treasure-skip-animation", ex)
                    );
                }
                catch (Exception ex)
                {
                    return NetherNativeActionResult.UnknownOutcome(
                        "native-treasure-skip-animation-exception:"
                            + ex.GetType().Name + ":" + ex.Message
                    );
                }
            }
            case NetherTreasureConfirmStage.AwaitingSkipTask:
            {
                if (_treasureSkipTask == null)
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-missing-skip-task"
                    );
                }
                NetherNativeActionResult result = PollResultTask(_treasureSkipTask);
                if (result.Kind == NetherNativeActionResultKind.Started)
                    return result;
                _treasureSkipTask = null;
                if (result.Kind != NetherNativeActionResultKind.Completed)
                    return result;
                if (!_treasureConfirmLease.ObserveSkipTaskCompleted(owner))
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-skip-completion-rejected"
                    );
                }
                LogTreasureConfirmation(owner, recovered, "skip-completed", "Started");
                return NetherNativeActionResult.Started(
                    "native-treasure-skip-completed-awaiting-controller-resume"
                );
            }
            case NetherTreasureConfirmStage.AwaitingResumePump:
                if (!_treasureConfirmLease.AdvanceResumePump(owner))
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-resume-pump-rejected"
                    );
                }
                // The packaged controller subscribes to SkipAndConfirmButton only after its
                // animation await resumes. Return for a full pump before emitting that tap.
                LogTreasureConfirmation(owner, recovered, "controller-resume-pump", "Started");
                return NetherNativeActionResult.Started(
                    "native-treasure-controller-resume-pump"
                );
            case NetherTreasureConfirmStage.AwaitingConfirmTap:
            {
                if (!TryReadBoolean(popup, "IsClosing", out bool isClosing))
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-missing-is-closing"
                    );
                }
                if (isClosing)
                {
                    if (!_treasureConfirmLease.TryClaimConfirm(owner))
                    {
                        return NetherNativeActionResult.BindingUnavailable(
                            "treasure-confirm-tap-claim-rejected"
                        );
                    }
                    _treasureConfirmTapWait.Clear();
                    return NetherNativeActionResult.Completed("treasure-confirm-tap-completed");
                }
                if (!TryReadMember(popup, "SkipAndConfirmButton", out object? button)
                    || button == null)
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-missing-skip-and-confirm-button"
                    );
                }
                if (!TryResolveExactMethod(
                        button.GetType(),
                        NetherNativeBindingCatalog.AppButtonSubmit.Method,
                        InstanceFlags,
                        out string error,
                        out MethodInfo? method
                    ))
                {
                    return NetherNativeActionResult.BindingUnavailable(error);
                }

                try
                {
                    object? eventData = CreateDefaultValue(method!.GetParameters()[0].ParameterType);
                    method.Invoke(button, new[] { eventData });
                    // PopupBase.Close() may run its Harmony postfix inside OnSubmit and
                    // synchronously invalidate this popup under the re-entrant _gate lock.
                    if (_treasureConfirmLease.Stage != NetherTreasureConfirmStage.Idle)
                    {
                        if (!TryReadBoolean(popup, "IsClosing", out isClosing))
                        {
                            return NetherNativeActionResult.BindingUnavailable(
                                "treasure-confirm-missing-is-closing-after-tap"
                            );
                        }
                        if (!isClosing)
                            return _treasureConfirmTapWait.AwaitRegistration("treasure-confirm-tap-close");
                        if (!_treasureConfirmLease.TryClaimConfirm(owner))
                        {
                            return NetherNativeActionResult.BindingUnavailable(
                                "treasure-confirm-tap-claim-rejected"
                            );
                        }
                    }
                    _treasureConfirmTapWait.Clear();
                    LogTreasureConfirmation(owner, recovered, "confirm-tap-invoked", "Started");
                    return NetherNativeActionResult.Started(
                        "native-treasure-confirm-tap-invoked"
                    );
                }
                catch (TargetInvocationException ex)
                {
                    return NetherNativeActionResult.UnknownOutcome(
                        FormatInvocationException("treasure-confirm-tap", ex)
                    );
                }
                catch (Exception ex)
                {
                    return NetherNativeActionResult.UnknownOutcome(
                        "native-treasure-confirm-tap-exception:"
                            + ex.GetType().Name + ":" + ex.Message
                    );
                }
            }
            case NetherTreasureConfirmStage.Completed:
                return NetherNativeActionResult.Completed("treasure-confirm-tap-completed");
            default:
                return NetherNativeActionResult.BindingUnavailable(
                    "invalid-treasure-confirm-stage:" + _treasureConfirmLease.Stage
                );
        }
    }

    private static bool TryCheckTreasureOpenAnimationStarted(
        object popup,
        out bool started,
        out string error
    )
    {
        started = false;
        error = string.Empty;
        Type popupType = popup.GetType();
        if (!TryReadMember(popup, "Animator", out object? animator) || animator == null)
        {
            error = "missing-treasure-popup-animator";
            return false;
        }
        if (!TryReadStaticMember(popupType, "OpenAnim", out object? openAnim)
            || openAnim == null
            || !TryReadInt32(openAnim, "Hash", out int openHash)
            || !TryReadStaticMember(popupType, "SkipAnim", out object? skipAnim)
            || skipAnim == null
            || !TryReadInt32(skipAnim, "Hash", out int skipHash))
        {
            error = "missing-treasure-popup-animation-hash";
            return false;
        }
        if (!TryReadMember(popup, "ContentThumbnails", out object? rawThumbnails)
            || rawThumbnails == null)
        {
            error = "missing-treasure-content-thumbnails";
            return false;
        }
        object? firstThumbnail = Enumerate(rawThumbnails).FirstOrDefault();
        if (firstThumbnail == null
            || !TryReadMember(firstThumbnail, "gameObject", out object? thumbnailObject)
            || thumbnailObject == null
            || !TryReadBoolean(thumbnailObject, "activeSelf", out bool thumbnailActive))
        {
            error = "missing-treasure-content-thumbnail-active-state";
            return false;
        }

        if (!TryInvokeAnimatorIsState(animator, openHash, 0, "treasure-animation-state-check", out bool inOpen, out error)
            || !TryInvokeAnimatorIsState(animator, skipHash, 0, "treasure-animation-state-check", out bool inSkip, out error))
        {
            return false;
        }
        started = thumbnailActive && (inOpen || inSkip);
        return true;
    }

    private bool IsSkipPopupInvalidated(PopupRegistration registration) =>
        _skipPopup is not PopupRegistration currentSkip
        || !ReferenceEquals(currentSkip.Popup, registration.Popup)
        || !IsCurrentCheckpointPopup(registration, NetherCheckpointPopupKind.Skip);

    private bool TryReadSkipPopupProbe(
        PopupRegistration registration,
        out NetherSkipPopupProbe probe,
        out string error
    )
    {
        probe = default;
        error = string.Empty;
        if (IsSkipPopupInvalidated(registration))
        {
            probe = new NetherSkipPopupProbe(true, false, false, false, false, false, 0f);
            return true;
        }

        try
        {
            object popup = registration.Popup;
            if (!TryReadBoolean(popup, NetherNativeBindingCatalog.PopupIsClosingMember, out bool isClosing))
            {
                error = "missing-checkpoint-skip-popup-is-closing";
                return false;
            }
            if (isClosing)
            {
                probe = new NetherSkipPopupProbe(false, true, true, false, false, false, 0f);
                return true;
            }

            if (!TryReadMember(popup, NetherNativeBindingCatalog.ComponentGameObjectMember, out object? gameObject)
                || gameObject == null
                || !TryReadBoolean(
                    gameObject,
                    NetherNativeBindingCatalog.GameObjectActiveInHierarchyMember,
                    out bool isActive
                ))
            {
                error = "missing-checkpoint-skip-popup-active-state";
                return false;
            }

            if (!isActive)
            {
                probe = new NetherSkipPopupProbe(false, false, false, true, false, false, 0f);
                return true;
            }

            if (!TryReadMember(popup, NetherNativeBindingCatalog.PopupAnimatorMember, out object? animator))
            {
                error = "missing-checkpoint-skip-popup-animator-member";
                return false;
            }
            if (!TryReadMember(popup, NetherNativeBindingCatalog.PopupOpenAnimationMember, out object? openAnim))
            {
                error = "missing-checkpoint-skip-popup-open-animation-member";
                return false;
            }

            if (animator == null || openAnim == null)
            {
                probe = new NetherSkipPopupProbe(false, false, true, false, false, false, 0f);
                return true;
            }
            if (!TryReadInt32(openAnim, NetherNativeBindingCatalog.PopupOpenAnimationHashMember, out int openHash))
            {
                error = "missing-checkpoint-skip-popup-open-animation-hash";
                return false;
            }
            if (openHash == 0)
            {
                probe = new NetherSkipPopupProbe(false, false, true, false, false, false, 0f);
                return true;
            }

            if (!TryInvokeAnimatorIsState(animator, openHash, 0, "checkpoint-skip-animation-state-check", out bool inOpen, out error)
                || !TryReadAnimatorProgress(animator, 0, out bool isInTransition, out float normalizedTime, out error))
            {
                return false;
            }

            probe = new NetherSkipPopupProbe(
                IsInvalidated: false,
                IsClosing: false,
                IsActive: true,
                HasOpenAnimation: true,
                IsInTransition: isInTransition,
                IsInOpenState: inOpen,
                OpenNormalizedTime: normalizedTime
            );
            return true;
        }
        catch (Exception ex)
        {
            error = "skip-popup-probe-failed:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
    }

    private bool IsCurrentTreasureConfirmOwner(
        NetherTreasureConfirmOwner owner,
        bool recovered
    )
    {
        if (_treasurePopup is not PopupRegistration registration
            || !registration.IsLive
            || !ReferenceEquals(registration.Popup, owner.Popup)
            || registration.RuntimeGeneration != owner.RuntimeGeneration
            || registration.OwnerAction != owner.OwnerAction
            || registration.OwnerGeneration != owner.OwnerGeneration
            || registration.Sequence != owner.Sequence
            || owner.RuntimeGeneration != _runtimeGeneration)
        {
            return false;
        }

        return recovered
            ? owner.OwnerAction == NetherActionKind.None
                && owner.OwnerGeneration == 0
                && _floorParentAction == null
                && _recoveredFloorEventSequenceTaskFlow.IsActive
            : owner.OwnerAction == NetherActionKind.SelectFloor
                && owner.OwnerGeneration == _floorParentGeneration
                && _floorParentAction?.Kind == NetherActionKind.SelectFloor;
    }

    private static void LogTreasureConfirmation(
        NetherTreasureConfirmOwner owner,
        bool recovered,
        string stage,
        string outcome
    )
    {
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "treasure-confirm"),
            new("stage", stage),
            new("mode", recovered ? "recovered" : "owned"),
            new("sequence", owner.Sequence.ToString()),
            new("runtimeGeneration", owner.RuntimeGeneration.ToString()),
            new("ownerGeneration", owner.OwnerGeneration.ToString()),
            new("outcome", outcome)
        );
    }

    private NetherNativeActionResult ConfirmContentAcquiredPopupIfNeeded(bool recovered)
    {
        NetherContentAcquiredConfirmClaim claim = recovered
            ? _contentAcquiredConfirmLease.ClaimRecovered(_runtimeGeneration)
            : _contentAcquiredConfirmLease.ClaimOwned(_floorParentGeneration);
        if (claim.Kind == NetherContentAcquiredConfirmClaimKind.None)
            return NetherNativeActionResult.Completed(claim.Detail);
        if (claim.Kind != NetherContentAcquiredConfirmClaimKind.Claimed || claim.Close == null)
        {
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "content-acquired-confirm-rejected"),
                new("mode", recovered ? "recovered" : "owned"),
                new("sequence", claim.Sequence.ToString()),
                new("runtimeGeneration", _runtimeGeneration.ToString()),
                new("ownerGeneration", _floorParentGeneration.ToString()),
                new("detail", claim.Detail)
            );
            return NetherNativeActionResult.BindingUnavailable(claim.Detail);
        }

        NetherNativeActionResult invoked = TryInvokeNoArgumentDelegate(
            claim.Close,
            "native-content-acquired-confirm"
        );
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "content-acquired-confirm-invoked"),
            new("mode", recovered ? "recovered" : "owned"),
            new("sequence", claim.Sequence.ToString()),
            new("runtimeGeneration", _runtimeGeneration.ToString()),
            new("ownerGeneration", _floorParentGeneration.ToString()),
            new("outcome", invoked.Kind.ToString()),
            new("detail", invoked.Detail)
        );
        return invoked;
    }

    private NetherNativeActionResult ConfirmFloorEventHintPopupIfNeeded(bool recovered)
    {
        NetherContentAcquiredConfirmClaim claim = recovered
            ? _floorEventHintConfirmLease.ClaimRecovered(_runtimeGeneration)
            : _floorEventHintConfirmLease.ClaimOwned(_floorParentGeneration);
        if (claim.Kind == NetherContentAcquiredConfirmClaimKind.None)
            return NetherNativeActionResult.Completed(claim.Detail);

        PopupRegistration? registration = _floorEventHintPopup;
        if (claim.Kind != NetherContentAcquiredConfirmClaimKind.Claimed
            || claim.Close == null
            || registration is not PopupRegistration current
            || current.Sequence != claim.Sequence)
        {
            string detail = claim.Kind != NetherContentAcquiredConfirmClaimKind.Claimed
                || claim.Close == null
                    ? claim.Detail
                    : "floor-event-hint-registration-lost";
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-event-hint-confirm-rejected"),
                new("mode", recovered ? "recovered" : "owned"),
                new("sequence", claim.Sequence.ToString()),
                new("runtimeGeneration", _runtimeGeneration.ToString()),
                new("ownerGeneration", _floorParentGeneration.ToString()),
                new("detail", detail)
            );
            return NetherNativeActionResult.BindingUnavailable(detail);
        }

        // The packaged callback uses IPopupService to dismiss the visual hint box.  Calling
        // only the SetupPopupEvent close argument would complete the local awaitable without
        // reproducing this service-owned UI transition.
        NetherNativeActionResult invoked = TryInvokeVersionedGeneratedCallback(
            current.Controller,
            NetherLifecycleInteropBindings.FloorEventHintDismissCallback,
            new object?[] { null, claim.Close },
            "floor-event-hint-confirm"
        );
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "floor-event-hint-confirm-invoked"),
            new("mode", recovered ? "recovered" : "owned"),
            new("sequence", claim.Sequence.ToString()),
            new("runtimeGeneration", _runtimeGeneration.ToString()),
            new("ownerGeneration", _floorParentGeneration.ToString()),
            new("outcome", invoked.Kind.ToString()),
            new("detail", invoked.Detail)
        );
        return invoked;
    }

    private NetherNativeActionResult ConfirmErosionPointNotificationPopupIfNeeded(bool recovered)
    {
        NetherContentAcquiredConfirmClaim claim = recovered
            ? _erosionPointNotificationConfirmLease.ClaimRecovered(_runtimeGeneration)
            : _erosionPointNotificationConfirmLease.ClaimOwned(_floorParentGeneration);
        if (claim.Kind == NetherContentAcquiredConfirmClaimKind.None)
        {
            return NetherNativeActionResult.Completed(
                "no-erosion-point-notification-confirm"
            );
        }

        PopupRegistration? registration = _erosionPointNotificationPopup;
        if (claim.Kind != NetherContentAcquiredConfirmClaimKind.Claimed
            || claim.Close == null
            || registration is not PopupRegistration current
            || current.Sequence != claim.Sequence)
        {
            string detail = claim.Kind switch
            {
                NetherContentAcquiredConfirmClaimKind.CorrelationMismatch =>
                    "erosion-point-notification-popup-correlation-mismatch",
                NetherContentAcquiredConfirmClaimKind.MissingClose =>
                    "erosion-point-notification-popup-missing-close",
                _ => "erosion-point-notification-registration-lost",
            };
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "erosion-point-notification-confirm-rejected"),
                new("mode", recovered ? "recovered" : "owned"),
                new("sequence", claim.Sequence.ToString()),
                new("runtimeGeneration", _runtimeGeneration.ToString()),
                new("ownerGeneration", _floorParentGeneration.ToString()),
                new("detail", detail)
            );
            return NetherNativeActionResult.BindingUnavailable(detail);
        }

        // Fresh packaged ISIL: b__4_0 calls TrySave only when the toggle was already selected,
        // then invokes this exact close action.  Do not mutate the toggle and do not substitute
        // the semantically different erosion over-check confirm/cancel popup.
        NetherNativeActionResult invoked = TryInvokeVersionedGeneratedCallback(
            current.Controller,
            NetherLifecycleInteropBindings.ErosionPointNotificationConfirmCallback,
            new object?[] { null, claim.Close, current.Controller },
            "erosion-point-notification-confirm"
        );
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "erosion-point-notification-confirm-invoked"),
            new("mode", recovered ? "recovered" : "owned"),
            new("sequence", claim.Sequence.ToString()),
            new("runtimeGeneration", _runtimeGeneration.ToString()),
            new("ownerGeneration", _floorParentGeneration.ToString()),
            new("outcome", invoked.Kind.ToString()),
            new("detail", invoked.Detail)
        );
        return invoked;
    }

    private NetherNativeActionResult CancelErosionCautionPopupIfNeeded(bool recovered)
    {
        NetherContentAcquiredConfirmClaim claim = recovered
            ? _erosionCautionConfirmLease.ClaimRecovered(_runtimeGeneration)
            : _erosionCautionConfirmLease.ClaimOwned(_floorParentGeneration);
        if (claim.Kind == NetherContentAcquiredConfirmClaimKind.None)
            return NetherNativeActionResult.Completed("no-erosion-caution-cancel");

        PopupRegistration? registration = _erosionCautionPopup;
        if (claim.Kind != NetherContentAcquiredConfirmClaimKind.Claimed
            || claim.Close == null
            || registration is not PopupRegistration current
            || current.Sequence != claim.Sequence)
        {
            return NetherNativeActionResult.BindingUnavailable("erosion-caution-popup-correlation-mismatch");
        }

        TryReadMember(current.Controller, "_onClickCancel", out object? onClickCancel);
        // Cancel-only fail-closed: never invoke confirm callback b__4_1.
        return TryInvokeVersionedGeneratedCallback(
            current.Controller,
            NetherLifecycleInteropBindings.ErosionCautionCancelCallback,
            new object?[] { null, onClickCancel, claim.Close },
            "erosion-caution-cancel"
        );
    }

    private NetherNativeActionResult ConfirmStandaloneCodeAckPopupIfNeeded(bool recovered)
    {
        NetherContentAcquiredConfirmClaim claim = recovered
            ? _standaloneCodeAckConfirmLease.ClaimRecovered(_runtimeGeneration)
            : _standaloneCodeAckConfirmLease.ClaimOwned(_floorParentGeneration);
        if (claim.Kind == NetherContentAcquiredConfirmClaimKind.None)
            return NetherNativeActionResult.Completed("no-standalone-code-ack-confirm");

        PopupRegistration? registration = _standaloneCodeAckPopup;
        if (claim.Kind != NetherContentAcquiredConfirmClaimKind.Claimed
            || claim.Close == null
            || registration is not PopupRegistration current
            || current.Sequence != claim.Sequence)
        {
            return NetherNativeActionResult.BindingUnavailable("standalone-code-ack-correlation-mismatch");
        }

        bool isLevelUp = string.Equals(
            current.Controller.GetType().FullName,
            CodeLevelUpPopupControllerTypeName,
            StringComparison.Ordinal
        );
        return isLevelUp
            ? TryInvokeVersionedGeneratedCallback(
                current.Controller,
                NetherLifecycleInteropBindings.AbyssCodeLevelUpConfirmCallback,
                new object?[] { null, claim.Close },
                "standalone-code-level-up-confirm"
            )
            : TryInvokeNoArgumentDelegate(
                claim.Close,
                "standalone-code-received-confirm"
            );
    }

    private bool IsCurrentOwnedPopup(NetherRuntimePopupKind kind, NetherOwnedPopupStageOwner owner)
    {
        if (!owner.IsValid)
            return false;

        lock (_gate)
        {
            PopupRegistration? registration = kind switch
            {
                NetherRuntimePopupKind.Shop => _shopPopup,
                NetherRuntimePopupKind.CodeOffer => _codeSelectPopup,
                NetherRuntimePopupKind.CodeTransform => _codeListPopup,
                _ => null,
            };
            bool ownerIsCurrent = owner.OwnerAction switch
            {
                NetherActionKind.SelectFloor =>
                    _floorParentAction?.Kind == NetherActionKind.SelectFloor
                    && _floorParentGeneration == owner.Generation,
                NetherActionKind.BattleSettlement =>
                    _battleResultCodeGeneration == owner.Generation
                    && _battleResultContinuation.HasObservation
                    && !_battleResultContinuation.NextInvoked,
                NetherActionKind.RecoveredCodeOffer =>
                    _startStatusCodeGeneration == owner.Generation
                    && _startStatusParentCapture.IsReady(_floorSelectionController),
                _ => false,
            };
            return ownerIsCurrent
                && registration is PopupRegistration candidate
                && candidate.IsLive
                && candidate.OwnerAction == owner.OwnerAction
                && candidate.OwnerGeneration == owner.Generation
                && candidate.Sequence == owner.Sequence
                && IsCurrentFloorOwnedPopup(candidate)
                && (kind != NetherRuntimePopupKind.CodeTransform
                    || TryReadCodeListPopupType(candidate.Controller, out int popupType) && popupType == 1);
        }
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.PollShopPurchaseTask(
        NetherShopPurchaseCloseOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(
                NetherRuntimePopupKind.Shop,
                new NetherOwnedPopupStageOwner(owner.OwnerAction, owner.Generation, owner.Sequence, 0)
            ))
        {
            return NetherNativeActionResult.BindingUnavailable("shop-purchase-owner-registration-lost");
        }

        if (_nativeActionTask == null)
            return NetherNativeActionResult.BindingUnavailable("shop-purchase-missing-native-task");

        NetherNativeActionResult purchase = PollResultTask(_nativeActionTask);
        if (purchase.Kind != NetherNativeActionResultKind.Started)
            _nativeActionTask = null;
        return purchase;
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeShopPurchaseConfirm(
        NetherShopPurchaseCloseOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(
                NetherRuntimePopupKind.Shop,
                new NetherOwnedPopupStageOwner(
                    owner.OwnerAction,
                    owner.Generation,
                    owner.Sequence,
                    0
                )
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "shop-purchase-confirm-owner-registration-lost"
            );
        }

        PopupRegistration? registration;
        long parentSequence;
        lock (_gate)
        {
            registration = _shopConfirmPopup;
            parentSequence = _shopConfirmParentSequence;
        }
        if (registration == null)
            return NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup");
        if (!registration.Value.IsLive
            || registration.Value.OwnerAction != owner.OwnerAction
            || registration.Value.OwnerGeneration != owner.Generation
            || parentSequence != owner.Sequence)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "shop-purchase-confirm-popup-owner-mismatch"
            );
        }

        NetherNativeActionResult invoked = TryInvokeVersionedGeneratedCallback(
            registration.Value.Controller,
            NetherLifecycleInteropBindings.ShopPurchaseConfirmCallback,
            new object?[] { null, registration.Value.Controller },
            "native-shop-purchase-confirm"
        );
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "shop-purchase-confirm-invoked"),
            new("ownerGeneration", owner.Generation.ToString()),
            new("shopSequence", owner.Sequence.ToString()),
            new("confirmSequence", registration.Value.Sequence.ToString()),
            new("outcome", invoked.Kind.ToString()),
            new("detail", invoked.Detail)
        );
        return invoked.Kind is NetherNativeActionResultKind.Started
            or NetherNativeActionResultKind.Completed
                ? NetherNativeActionResult.Completed("shop-purchase-confirm-invoked")
                : invoked;
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeExactShopClose(
        NetherShopPurchaseCloseOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _shopPopup;
        if (registration == null
            || !IsCurrentOwnedPopup(
                NetherRuntimePopupKind.Shop,
                new NetherOwnedPopupStageOwner(owner.OwnerAction, owner.Generation, owner.Sequence, 0)
            )
            || registration.Value.Close == null)
        {
            return NetherNativeActionResult.BindingUnavailable("shop-purchase-close-owner-registration-lost");
        }

        return TryInvokeNoArgumentDelegate(registration.Value.Close, "native-shop-purchase-close");
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.PollCodeReloadTask(
        NetherCodeReloadEpochOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(
                NetherRuntimePopupKind.CodeOffer,
                new NetherOwnedPopupStageOwner(owner.OwnerAction, owner.Generation, owner.Sequence, 0)
            ))
        {
            return NetherNativeActionResult.BindingUnavailable("code-reload-owner-registration-lost");
        }

        if (_nativeActionTask == null)
            return NetherNativeActionResult.BindingUnavailable("code-reload-missing-native-task");

        NetherNativeActionResult result = PollResultTask(_nativeActionTask);
        if (result.Kind != NetherNativeActionResultKind.Started)
            _nativeActionTask = null;
        return result;
    }

    NetherCodeReloadEpochRefresh INetherOwnedPopupNativeStagePort.CaptureFreshCodeReloadOffer(
        NetherCodeReloadEpochOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(
                NetherRuntimePopupKind.CodeOffer,
                new NetherOwnedPopupStageOwner(owner.OwnerAction, owner.Generation, owner.Sequence, 0)
            ))
        {
            return new NetherCodeReloadEpochRefresh(
                owner,
                0,
                NetherRuntimeCodeCandidatesResult.Failure("missing-live-code-offer-after-reroll")
            );
        }

        NetherRuntimeSnapshotResult snapshot = TryCaptureBattleResultCodeSnapshot();
        if (!snapshot.IsSuccess)
        {
            return new NetherCodeReloadEpochRefresh(
                owner,
                0,
                NetherRuntimeCodeCandidatesResult.Failure("code-reload-snapshot:" + snapshot.Detail)
            );
        }

        return new NetherCodeReloadEpochRefresh(
            owner,
            snapshot.Snapshot!.CodeReloadCount,
            TryGetCodeCandidates()
        );
    }

    public NetherNativeActionResult SelectReturnItems(IReadOnlyList<NetherRewardItem> items)
        => SelectReturnItemsCore(items, registerCheckpointChildTask: false);

    private NetherNativeActionResult SelectReturnItemsCore(
        IReadOnlyList<NetherRewardItem> items,
        bool registerCheckpointChildTask
    )
    {
        if (items == null)
            throw new ArgumentNullException(nameof(items));

        PopupRegistration? registration;
        CheckpointControllerRegistration? scrollRegistration;
        lock (_gate)
        {
            registration = _returnPopup;
            scrollRegistration = _returnScrollController;
        }
        object? scroll = scrollRegistration?.Controller;
        if (registration == null || scroll == null)
            return NetherNativeActionResult.BindingUnavailable("missing-return-item-popup-or-scroll");

        if (!TryGetReturnSelectionIndexes(scroll, items, out IReadOnlyList<int>? indexes, out string mappingError))
            return NetherNativeActionResult.BindingUnavailable(mappingError);

        if (!TryResolveExactMethod(scroll.GetType(), NetherNativeBindingCatalog.ReturnSelect.Method, InstanceFlags, out string selectError, out MethodInfo? select))
            return NetherNativeActionResult.BindingUnavailable(selectError);
        if (!TryResolveExactMethod(registration.Value.Controller.GetType(), NetherNativeBindingCatalog.ReturnConfirm.Method, InstanceFlags, out string confirmError, out MethodInfo? confirm))
            return NetherNativeActionResult.BindingUnavailable(confirmError);

        try
        {
            foreach (int index in indexes!)
                select!.Invoke(scroll, new object[] { index });
            object? result = confirm!.Invoke(registration.Value.Controller, new[] { registration.Value.Popup });
            if (registerCheckpointChildTask)
                RegisterCheckpointChildTask(result);
            else
                RegisterNativeActionTask(result);
            return NetherNativeActionResult.Started("native-return-item-confirm");
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(FormatInvocationException("return-item", ex));
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome("return-item-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private NetherNativeActionResult SelectCheckpointReturnItems(NetherPlannedAction action)
    {
        if (action.ReturnLockReward <= 0)
            return NetherNativeActionResult.Completed("no-return-items-requested");

        PopupRegistration? returnRegistration;
        CheckpointControllerRegistration? scrollRegistration;
        lock (_gate)
        {
            returnRegistration = _returnPopup;
            scrollRegistration = _returnScrollController;
        }
        object? scroll = scrollRegistration?.Controller;
        if (returnRegistration is not PopupRegistration returnPopup
            || !IsCurrentCheckpointPopup(returnPopup, NetherCheckpointPopupKind.Return)
            || scrollRegistration == null || scroll == null
            || !IsCurrentCheckpointRegistration(scrollRegistration.Value, NetherCheckpointPopupKind.ReturnScroll))
            return NetherNativeActionResult.BindingUnavailable("missing-return-scroll-for-pristine-map");

        if (!TryMapPristineReturnItems(scroll, out IReadOnlyList<NetherRewardItem>? items, out string mappingError))
            return NetherNativeActionResult.BindingUnavailable(mappingError);

        // These are the exact private fields populated by the native return controller and
        // scroll view from NetherPointData.LockReward.  Compare both before OnConfirmAsync,
        // because that native method is the branch that calls RequestNetherContinueAsync.
        if (!TryReadInt32(returnPopup.Controller, "_maxSelectedCount", out int popupSelectionLimit)
            || !TryReadInt32(scroll, "_maxSelectedCount", out int scrollSelectionLimit))
        {
            return NetherNativeActionResult.BindingUnavailable("missing-return-popup-or-scroll-selection-limit");
        }
        if (popupSelectionLimit != scrollSelectionLimit)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "return-popup-scroll-selection-limit-mismatch:" + popupSelectionLimit + ":" + scrollSelectionLimit
            );
        }
        if (action.ReturnPreflightSelectionLimit <= 0
            || action.ReturnPreflightSelectionLimit != action.ReturnLockReward
            || string.IsNullOrEmpty(action.ReturnExpectedPristineHash)
            || action.ReturnPreflightWholeEntrySelection.Count != action.ReturnPreflightSelectionLimit)
        {
            return NetherNativeActionResult.BindingUnavailable("missing-or-invalid-return-preflight-contract");
        }
        if (!TryMapFreshReturnPreflightItems(
                items!,
                out IReadOnlyList<NetherCheckpointReturnPreflightItem>? freshPreflightItems,
                out string preflightMappingError
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(preflightMappingError);
        }

        var planned = new NetherCheckpointReturnPreflightDecision
        {
            Kind = NetherCheckpointReturnPreflightKind.Ready,
            SelectionLimit = action.ReturnPreflightSelectionLimit,
            ExpectedPristineHash = action.ReturnExpectedPristineHash,
            WholeEntrySelection = action.ReturnPreflightWholeEntrySelection,
        };
        NetherCheckpointReturnPreflightDecision verified = CheckpointReturnPreflight.VerifyFreshPopup(
            planned,
            popupSelectionLimit,
            freshPreflightItems!,
            new HashSet<long>(action.ReturnPreserveItemIds)
        );
        if (!CheckpointReturnPreflight.CanConfirmReturnPopup(verified))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "return-popup-preflight-mismatch:" + verified.PauseReason + ":" + verified.Detail
            );
        }

        var preserveIds = new HashSet<long>(action.ReturnPreserveItemIds);
        NetherReturnItemSelection selection = ReturnItemPolicy.Select(items!, action.ReturnLockReward, preserveIds);
        if (selection.Kind == NetherReturnItemSelectionKind.Pause)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "return-popup-policy:" + selection.PauseReason + ":" + selection.Detail
            );
        }

        return SelectReturnItemsCore(selection.Items, registerCheckpointChildTask: true);
    }

    /// <summary>
    /// A popup/controller registration is valid only for the floor runtime generation that
    /// created it.  Preserve independent Continue/Result parent-task evidence, but discard every
    /// visual callback and child task before advancing to a replacement FloorSelection owner.
    /// </summary>
    private void ClearRuntimePopupRegistrationsForControllerReplacementCore()
    {
        _latestStrategyEvidencePackage = null;
        _latestInteractivePreEntryInputs = null;
        _latestStrategySettings = null;
        ClearRouteActiveCodeErosionProjectionCore();
        _committedEventProcurementByOption =
            new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        _pendingEventProcurementByOption =
            new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
        _pendingRecoveryBranchSafetyByPartId =
            new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
        _requireCompleteRecoveryBranchSafety = false;
        _pendingRankFiveKeyProcurement = null;
        _routeOwnedEventProcurementProducer.Clear();
        _authoritativeRouteSnapshotFingerprint = null;
        ClearTreasureConfirmationFlow();
        _popupOwnership.Clear();
        _completedStandaloneOverflowListSequence = 0;
        _eventPopup = null;
        _recoverPopup = null;
        _treasurePopup = null;
        _shopPopup = null;
        _shopConfirmPopup = null;
        _shopConfirmParentSequence = 0;
        _codeSelectPopup = null;
        _codeListPopup = null;
        _codeReplacementConfirmPopup = null;
        _codeReplacementCompletePopup = null;
        _codeTransformConfirmPopup = null;
        _codeTransformCompletePopup = null;
        _returnPopup = null;
        _continuePopup = null;
        _skipPopup = null;
        _checkpointSkipPopupPolicy.Reset();
        _boostPopup = null;
        _returnConfirmPopup = null;
        _erosionPointNotificationPopup = null;
        _erosionCautionPopup = null;
        _standaloneCodeAckPopup = null;
        _codeReceivedIsLevelUp = false;
        _codeReceivedController = null;
        _floorEventHintPopup = null;
        _returnScrollController = null;
        _nativeActionTask = null;
        ResetOwnedPopupStages();
        ClearCodeKeepCancelFlow();
        ClearCodeSelectionFlow();
        ClearCodeTransformFlow();
    }

    private void RegisterPopupCore(object controller, object popup, object? close)
    {
        if (controller == null || popup == null)
            return;

        string typeName = controller.GetType().FullName ?? string.Empty;
        bool isCodeReplacementSupportPopup = typeName is CodeReplacementConfirmPopupControllerTypeName
            or CodeReplacementCompletePopupControllerTypeName;
        bool isTransformSupportPopup = typeName is CodeTransformConfirmPopupControllerTypeName
            or CodeTransformCompletePopupControllerTypeName;
        bool isShopConfirmPopup = typeName == ShopConfirmPopupControllerTypeName;
        bool isContentAcquiredPopup = typeName == ContentAcquiredPopupControllerTypeName;
        bool isErosionPointNotificationPopup =
            typeName == ErosionPointNotificationPopupControllerTypeName;
        bool isErosionCautionPopup =
            typeName == ErosionCautionPopupControllerTypeName;
        bool isFloorEventHintPopup = typeName == FloorEventHintPopupControllerTypeName;
        bool isCodeReceivedPopup = typeName is CodeReceivedPopupControllerTypeName
            or CodeLevelUpPopupControllerTypeName;
        bool isBattleResultCodePopup = typeName is (
            CodeSelectPopupControllerTypeName or CodeListPopupControllerTypeName
        );
        bool isFloorChildPopup = isTransformSupportPopup
            || isShopConfirmPopup
            || isContentAcquiredPopup
            || isErosionPointNotificationPopup
            || isErosionCautionPopup
            || isFloorEventHintPopup;
        NetherActionKind ownerAction;
        long ownerGeneration;
        long sequence;
        long runtimeGeneration;
        bool recognized = true;
        bool recoveredTaskBound = false;
        bool contentConfirmBound = false;
        bool erosionNotificationConfirmBound = false;
        bool erosionCautionConfirmBound = false;
        bool hintConfirmBound = false;
        bool codeReceivedConfirmBound = false;
        bool codeListInitializationBound = false;
        bool codeReplacementConfirmBound = false;
        bool checkpointGeneratedParentAttached = false;
        lock (_gate)
        {
            ownerAction = NetherActionKind.None;
            ownerGeneration = 0;
            sequence = checked(++_popupSequence);
            runtimeGeneration = _runtimeGeneration;
            if (isCodeReceivedPopup
                && _codeReceivedConfirmLease.TryGetOwner(
                    out NetherActionKind codeOwnerAction,
                    out long codeOwnerGeneration
                ))
            {
                // The received-code overlay is a child of the exact confirmation UniTask.
                // Preserve that task's owner instead of treating the overlay as a new action.
                ownerAction = codeOwnerAction;
                ownerGeneration = codeOwnerGeneration;
                long childSequence = _popupOwnership.ReserveChildSequence(
                    ownerAction,
                    ownerGeneration
                );
                if (childSequence > 0)
                    sequence = childSequence;
                _popupSequence = Math.Max(_popupSequence, sequence);
            }
            else if (isCodeReplacementSupportPopup)
            {
                // Native decompilation shows that a full-capacity offer uses the dedicated
                // AbyssCodeReplace confirm/complete controllers.  Both are children of the
                // exact Replace list; AbyssCodeChange belongs to the independent target_type=7
                // conversion flow and must never be borrowed for this owner.
                bool expectedStage = typeName == CodeReplacementConfirmPopupControllerTypeName
                    ? _codeSelectionFlow.Stage is (
                        NetherCodeSelectionNativeStage.AwaitingReplacementPopup
                        or NetherCodeSelectionNativeStage.AwaitingReplacementConfirmation
                    )
                    : _codeSelectionFlow.Stage is (
                        NetherCodeSelectionNativeStage.AwaitingReplacementConfirmation
                        or NetherCodeSelectionNativeStage.AwaitingCompletion
                    );
                bool standaloneOverflowReplace = _codeSelectionFlow.SelectedCodeId <= 0
                    && _codeListPopup is PopupRegistration overflowList
                    && overflowList.IsLive
                    && overflowList.RuntimeGeneration == _runtimeGeneration
                    && TryReadCodeListPopupType(overflowList.Controller, out int overflowPopupType)
                    && overflowPopupType == 2
                    && !(TryReadMember(overflowList.Controller, "_canCancelReplace", out object? rawCanCancel)
                        && rawCanCancel is bool cancelAllowed
                        && cancelAllowed);
                if (standaloneOverflowReplace && _codeListPopup is PopupRegistration standaloneList)
                {
                    ownerAction = standaloneList.OwnerAction;
                    ownerGeneration = standaloneList.OwnerGeneration;
                    long childSequence = _popupOwnership.ReserveChildSequence(
                        ownerAction,
                        ownerGeneration
                    );
                    if (childSequence > 0)
                        sequence = childSequence;
                    _popupSequence = Math.Max(_popupSequence, sequence);
                }
                else if (expectedStage
                    && _codeListPopup is PopupRegistration replacementList
                    && replacementList.IsLive
                    && replacementList.RuntimeGeneration == _runtimeGeneration
                    && TryReadCodeListPopupType(replacementList.Controller, out int replacementPopupType)
                    && replacementPopupType == 2
                    && IsCodeOwnerCurrent(
                        replacementList.OwnerAction,
                        replacementList.OwnerGeneration
                    ))
                {
                    ownerAction = replacementList.OwnerAction;
                    ownerGeneration = replacementList.OwnerGeneration;
                    long childSequence = _popupOwnership.ReserveChildSequence(
                        ownerAction,
                        ownerGeneration
                    );
                    if (childSequence > 0)
                        sequence = childSequence;
                    _popupSequence = Math.Max(_popupSequence, sequence);
                }
            }
            else if (_floorParentAction != null && _floorParentGeneration > 0)
            {
                if (isFloorChildPopup || isCodeReceivedPopup)
                {
                    // Confirmation/completion, forced Event/Happening code grants below capacity,
                    // and the content-acquired acknowledgement are children of the already-owned
                    // floor sequence. They must not replace the decision popup's dispatch identity.
                    ownerAction = NetherActionKind.SelectFloor;
                    ownerGeneration = _floorParentGeneration;
                    long childSequence = _popupOwnership.ReserveChildSequence(
                        ownerAction,
                        ownerGeneration
                    );
                    if (childSequence > 0)
                        sequence = childSequence;
                }
                else
                {
                    NetherPopupOwnership ownership = _popupOwnership.RegisterAfter(
                        popup,
                        NetherActionKind.SelectFloor,
                        _floorParentGeneration,
                        _popupSequence
                    );
                    if (ownership.Sequence > 0)
                    {
                        ownerAction = ownership.OwnerAction;
                        ownerGeneration = ownership.Generation;
                        sequence = ownership.Sequence;
                    }
                }
                _popupSequence = Math.Max(_popupSequence, sequence);
            }
            else if (isBattleResultCodePopup
                && _battleResultCodeGeneration > 0
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked)
            {
                NetherPopupOwnership ownership = _popupOwnership.RegisterAfter(
                    popup,
                    NetherActionKind.BattleSettlement,
                    _battleResultCodeGeneration,
                    _popupSequence
                );
                if (ownership.Sequence > 0)
                {
                    ownerAction = ownership.OwnerAction;
                    ownerGeneration = ownership.Generation;
                    sequence = ownership.Sequence;
                    _popupSequence = Math.Max(_popupSequence, sequence);
                }
            }
            else if (isBattleResultCodePopup
                && _startStatusParentCapture.HasCandidateFor(_floorSelectionController))
            {
                bool parentPending = true;
                if (_startStatusParentCapture.TryGetObservedParentTask(
                        _floorSelectionController,
                        out object? observedParentTask
                    ))
                {
                    parentPending = PollResultTask(observedParentTask!).Kind
                        == NetherNativeActionResultKind.Started;
                }

                if (parentPending
                    && _startStatusParentCapture.TryAttachPopup(_floorSelectionController!))
                {
                    if (_startStatusCodeGeneration <= 0)
                    {
                        _recoveredCodeObservedSequence = 0;
                        _startStatusCodeGeneration = _popupOwnership.BeginOwner(
                            NetherActionKind.RecoveredCodeOffer
                        );
                        ResetOwnedPopupStages();
                        ClearCodeSelectionFlow();
                        ClearCodeKeepCancelFlow();
                    }
                    NetherPopupOwnership ownership = _popupOwnership.RegisterAfter(
                        popup,
                        NetherActionKind.RecoveredCodeOffer,
                        _startStatusCodeGeneration,
                        _popupSequence
                    );
                    if (ownership.Sequence > 0)
                    {
                        ownerAction = ownership.OwnerAction;
                        ownerGeneration = ownership.Generation;
                        sequence = ownership.Sequence;
                        _popupSequence = Math.Max(_popupSequence, sequence);
                    }
                }
                else if (!parentPending && _startStatusCodeGeneration <= 0)
                {
                    _startStatusParentCapture.Clear();
                }
            }
            else if (_pendingCheckpointAction is NetherPlannedAction checkpointAction
                && _checkpointOwnerGeneration > 0
                && (typeName is ContinuePopupControllerTypeName
                        or SkipPopupControllerTypeName
                        or BoostPopupControllerTypeName
                        or ReturnPopupControllerTypeName
                    // The generic two-button dialog is claimed only after the owned Return tap.
                    || (typeName == ReturnConfirmPopupControllerTypeName
                        && _checkpointFlow.Stage == NetherCheckpointNativeStage.AwaitingReturnConfirmation)))
            {
                ownerAction = checkpointAction.Kind;
                ownerGeneration = _checkpointOwnerGeneration;
            }
            PopupRegistration registration = new(
                controller,
                popup,
                close,
                sequence,
                ownerAction,
                ownerGeneration,
                runtimeGeneration,
                IsLive: true
            );
            switch (typeName)
            {
                case EventPopupControllerTypeName:
                    _eventPopup = registration;
                    break;
                case RecoverPopupControllerTypeName:
                    _recoverPopup = registration;
                    break;
                case TreasurePopupControllerTypeName:
                    _treasurePopup = registration;
                    break;
                case ShopPopupControllerTypeName:
                    _shopPopup = registration;
                    break;
                case ShopConfirmPopupControllerTypeName:
                    _shopConfirmPopup = registration;
                    _shopConfirmParentSequence = _shopPopup is PopupRegistration shop
                        && shop.IsLive
                        && shop.RuntimeGeneration == _runtimeGeneration
                        && shop.OwnerAction == ownerAction
                        && shop.OwnerGeneration == ownerGeneration
                            ? shop.Sequence
                            : 0;
                    break;
                case CodeSelectPopupControllerTypeName:
                    _codeSelectPopup = registration;
                    if (ownerAction == NetherActionKind.BattleSettlement)
                        _battleResultCodeObservedSequence = sequence;
                    else if (ownerAction == NetherActionKind.RecoveredCodeOffer)
                        _recoveredCodeObservedSequence = sequence;
                    break;
                case CodeReceivedPopupControllerTypeName:
                case CodeLevelUpPopupControllerTypeName:
                    // This popup can be opened from the retained confirmation UniTask or as a
                    // standalone forced/overflow grant. Route through the existing received lease
                    // only when its owner matches and RegisterPopup accepts the popup; otherwise
                    // use the standalone ack lease so unowned popups cannot hijack state.
                    if (_codeReceivedConfirmLease.TryGetOwner(
                            out NetherActionKind receivedOwnerAction,
                            out long receivedOwnerGeneration
                        )
                        && ownerAction == receivedOwnerAction
                        && ownerGeneration == receivedOwnerGeneration
                        && _codeReceivedConfirmLease.RegisterPopup(
                            popup,
                            close,
                            sequence,
                            _codeSelectionFlow.SelectedCodeId
                        ))
                    {
                        _codeReceivedIsLevelUp = typeName == CodeLevelUpPopupControllerTypeName;
                        _codeReceivedController = controller;
                        codeReceivedConfirmBound = true;
                    }
                    else
                    {
                        _standaloneCodeAckPopup = registration;
                        codeReceivedConfirmBound = _standaloneCodeAckConfirmLease.Register(
                            popup,
                            close,
                            sequence,
                            ownerAction,
                            ownerGeneration,
                            _runtimeGeneration
                        );
                    }
                    break;
                case CodeListPopupControllerTypeName:
                    _codeListPopup = registration;
                    _codeReplacementTabActivationWait.Clear();
                    _codeReplacementSelectionTransaction.Clear();
                    _codeReplacementConfirmPopup = null;
                    _codeReplacementCompletePopup = null;
                    _codeReplacementConfirmPopupWait.Clear();
                    _codeReplacementConfirmViewWait.Clear();
                    _codeReplacementCompletePopupWait.Clear();
                    _codeReplacementCompleteViewWait.Clear();
                    _codeListInitializationTaskWait.Clear();
                    codeListInitializationBound =
                        _codeListInitializationEvidence.ObserveRegistration(
                            controller,
                            popup,
                            ownerAction,
                            ownerGeneration,
                            sequence
                        );
                    if (codeListInitializationBound)
                        _codeListInitializationTaskWait.ObserveRegistration();
                    if (TryReadCodeListPopupType(controller, out int codeListType) && codeListType == 1)
                    {
                        _codeTransformConfirmPopup = null;
                        _codeTransformCompletePopup = null;
                        _codeTransformTask = null;
                        _codeTransformTaskWait.Clear();
                    }
                    else if (codeListType == 2)
                    {
                        _codeReplacementConfirmPopupWait.Clear();
                    }
                    break;
                case CodeReplacementConfirmPopupControllerTypeName:
                    _codeReplacementConfirmPopup = registration;
                    codeReplacementConfirmBound =
                        _codeListPopup is PopupRegistration currentReplacementList
                        && currentReplacementList.IsLive
                        && currentReplacementList.RuntimeGeneration == _runtimeGeneration
                        && currentReplacementList.OwnerAction == ownerAction
                        && currentReplacementList.OwnerGeneration == ownerGeneration
                        && sequence > currentReplacementList.Sequence
                        && (_standaloneOverflowStage == StandaloneOverflowReplaceStage.AwaitingReplaceConfirmPopup
                            || _codeSelectionFlow.Stage is (
                                NetherCodeSelectionNativeStage.AwaitingReplacementPopup
                                or NetherCodeSelectionNativeStage.AwaitingReplacementConfirmation
                            ));
                    if (codeReplacementConfirmBound)
                        _codeReplacementConfirmPopupWait.ObserveRegistration();
                    break;
                case CodeReplacementCompletePopupControllerTypeName:
                    _codeReplacementCompletePopup = registration;
                    if (_codeListPopup is PopupRegistration completeReplacementList
                        && completeReplacementList.IsLive
                        && completeReplacementList.RuntimeGeneration == _runtimeGeneration
                        && completeReplacementList.OwnerAction == ownerAction
                        && completeReplacementList.OwnerGeneration == ownerGeneration
                        && sequence > completeReplacementList.Sequence
                        && (_standaloneOverflowStage == StandaloneOverflowReplaceStage.AwaitingReplaceCompletePopup
                            || (ownerAction != NetherActionKind.None
                                && _codeSelectionFlow.Stage is (
                                    NetherCodeSelectionNativeStage.AwaitingReplacementConfirmation
                                    or NetherCodeSelectionNativeStage.AwaitingCompletion
                                ))))
                    {
                        _codeReplacementCompletePopupWait.ObserveRegistration();
                    }
                    break;
                case CodeTransformConfirmPopupControllerTypeName:
                    _codeTransformConfirmPopup = registration;
                    break;
                case CodeTransformCompletePopupControllerTypeName:
                    _codeTransformCompletePopup = registration;
                    break;
                case ReturnPopupControllerTypeName:
                    _returnPopup = registration;
                    break;
                case ContinuePopupControllerTypeName:
                    _continuePopup = registration;
                    if (_checkpointStartStatusParentSource
                            == CheckpointStartStatusParentSource.InitiatedGenerated
                        && _checkpointStartStatusController != null)
                    {
                        checkpointGeneratedParentAttached =
                            _checkpointStartStatusParentCapture.TryAttachPopup(
                                _checkpointStartStatusController,
                                _checkpointOwnerGeneration
                            );
                    }
                    break;
                case SkipPopupControllerTypeName:
                    _skipPopup = registration;
                    _checkpointSkipPopupPolicy.Reset();
                    break;
                case BoostPopupControllerTypeName:
                    _boostPopup = registration;
                    break;
                case ReturnConfirmPopupControllerTypeName:
                    if (ownerAction != NetherActionKind.None)
                        _returnConfirmPopup = registration;
                    break;
                case ContentAcquiredPopupControllerTypeName:
                    contentConfirmBound = _contentAcquiredConfirmLease.Register(
                        popup,
                        close,
                        sequence,
                        ownerAction,
                        ownerGeneration,
                        _runtimeGeneration
                    );
                    break;
                case ErosionPointNotificationPopupControllerTypeName:
                    _erosionPointNotificationPopup = registration;
                    erosionNotificationConfirmBound =
                        _erosionPointNotificationConfirmLease.Register(
                            popup,
                            close,
                            sequence,
                            ownerAction,
                            ownerGeneration,
                            _runtimeGeneration
                        );
                    break;
                case ErosionCautionPopupControllerTypeName:
                    _erosionCautionPopup = registration;
                    erosionCautionConfirmBound =
                        _erosionCautionConfirmLease.Register(
                            popup,
                            close,
                            sequence,
                            ownerAction,
                            ownerGeneration,
                            _runtimeGeneration
                        );
                    break;
                case FloorEventHintPopupControllerTypeName:
                    _floorEventHintPopup = registration;
                    hintConfirmBound = _floorEventHintConfirmLease.Register(
                        popup,
                        close,
                        sequence,
                        ownerAction,
                        ownerGeneration,
                        _runtimeGeneration
                    );
                    break;
                default:
                    recognized = false;
                    break;
            }
            if (recognized
                && ownerAction == NetherActionKind.None
                && typeName is EventPopupControllerTypeName
                    or RecoverPopupControllerTypeName
                    or TreasurePopupControllerTypeName)
            {
                recoveredTaskBound = _recoveredFloorEventTaskLease.ObservePopup(
                    _floorSelectionController,
                    _runtimeGeneration,
                    popup,
                    sequence
                );
            }
        }
        if (typeName == CodeSelectPopupControllerTypeName)
        {
            NetherAutomationStateSnapshot automationState = NetherRuntimeSeams.AutomationStateProvider();
            bool automationEnabled = automationState.IsEnabled;
            bool automationArmed = automationState.HasDeferredEnableIntent;
            NetherAutoClimbPhase automationPhase = automationState.Phase;
            string disposition = !automationEnabled
                ? automationArmed
                    ? "automation-armed-awaiting-owner"
                    : "player-owned-f12-disabled"
                : automationPhase == NetherAutoClimbPhase.Paused
                    ? "automation-paused-no-mutation"
                    : automationPhase == NetherAutoClimbPhase.Completed
                        ? "automation-completed-no-mutation"
                        : "automation-owned";
            // A Code Select registration precedes its asynchronous _model readiness boundary.
            // The received/list/replacement booleans below describe different child popup types;
            // reporting them here as False made a healthy Code Select owner look unbound.
            NetherRuntimeSeams.LogDiagnostic(
                "code-offer-registered",
                new("action", "popup-registered"),
                new("type", typeName),
                new("sequence", sequence.ToString()),
                new("owner", ownerAction.ToString()),
                new("ownerGeneration", ownerGeneration.ToString()),
                new("runtimeGeneration", runtimeGeneration.ToString()),
                new("automationEnabled", automationEnabled.ToString()),
                new("automationArmed", automationArmed.ToString()),
                new("automationPhase", automationPhase.ToString()),
                new("disposition", disposition),
                new("readiness", "deferred-to-controller-model-poll"),
                new("hasClose", (close != null).ToString())
            );
            return;
        }

        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", recognized ? "popup-registered" : "popup-unrecognized"),
            new("type", typeName),
            new("sequence", sequence.ToString()),
            new("owner", ownerAction.ToString()),
            new("ownerGeneration", ownerGeneration.ToString()),
            new("runtimeGeneration", runtimeGeneration.ToString()),
            new("recoveredTaskBound", recoveredTaskBound.ToString()),
            new("contentConfirmBound", contentConfirmBound.ToString()),
            new("erosionNotificationConfirmBound", erosionNotificationConfirmBound.ToString()),
            new("erosionCautionConfirmBound", erosionCautionConfirmBound.ToString()),
            new("hintConfirmBound", hintConfirmBound.ToString()),
            new("codeReceivedConfirmBound", codeReceivedConfirmBound.ToString()),
            new("codeListInitializationBound", codeListInitializationBound.ToString()),
            new("codeReplacementConfirmBound", codeReplacementConfirmBound.ToString()),
            new("checkpointGeneratedParentAttached", checkpointGeneratedParentAttached.ToString()),
            new("hasClose", (close != null).ToString())
        );
        if (isErosionPointNotificationPopup
            && ownerAction == NetherActionKind.None
            && erosionNotificationConfirmBound
            && NetherRuntimeSeams.AutomationStateProvider().IsEnabled
            && NetherRuntimeSeams.AutomationStateProvider().Phase == NetherAutoClimbPhase.Paused)
        {
            ConfirmErosionPointNotificationPopupIfNeeded(recovered: true);
        }
        if (isErosionCautionPopup
            && ownerAction == NetherActionKind.None
            && erosionCautionConfirmBound
            && NetherRuntimeSeams.AutomationStateProvider().IsEnabled)
        {
            CancelErosionCautionPopupIfNeeded(recovered: true);
        }
    }

    private void InvalidatePopupCore(object popup)
    {
        if (popup == null)
            return;
        lock (_gate)
        {
            _recoveredFloorEventTaskLease.InvalidatePopup(popup);
            _contentAcquiredConfirmLease.InvalidatePopup(popup);
            _erosionPointNotificationConfirmLease.InvalidatePopup(popup);
            _erosionCautionConfirmLease.InvalidatePopup(popup);
            _standaloneCodeAckConfirmLease.InvalidatePopup(popup);
            _floorEventHintConfirmLease.InvalidatePopup(popup);
            if (_treasureConfirmLease.InvalidatePopup(popup))
            {
                _treasureConfirmTask = null;
                _treasureSkipTask = null;
                _treasureConfirmTapWait.Clear();
            }
            if (_codeReceivedConfirmLease.InvalidatePopup(popup))
            {
                _codeReceivedIsLevelUp = false;
                _codeReceivedController = null;
            }
            if (_codeListInitializationEvidence.InvalidatePopup(popup))
                _codeListInitializationTaskWait.Clear();
            InvalidatePopup(ref _eventPopup, popup);
            InvalidatePopup(ref _recoverPopup, popup);
            InvalidatePopup(ref _treasurePopup, popup);
            InvalidatePopup(ref _shopPopup, popup);
            if (_shopConfirmPopup is PopupRegistration shopConfirm
                && ReferenceEquals(shopConfirm.Popup, popup))
            {
                _shopConfirmParentSequence = 0;
            }
            InvalidatePopup(ref _shopConfirmPopup, popup);
            InvalidatePopup(ref _codeSelectPopup, popup);
            InvalidatePopup(ref _codeListPopup, popup);
            InvalidatePopup(ref _codeReplacementConfirmPopup, popup);
            InvalidatePopup(ref _codeReplacementCompletePopup, popup);
            InvalidatePopup(ref _codeTransformConfirmPopup, popup);
            InvalidatePopup(ref _codeTransformCompletePopup, popup);
            InvalidatePopup(ref _returnPopup, popup);
            InvalidatePopup(ref _continuePopup, popup);
            InvalidatePopup(ref _skipPopup, popup);
            InvalidatePopup(ref _boostPopup, popup);
            InvalidatePopup(ref _returnConfirmPopup, popup);
            InvalidatePopup(ref _erosionPointNotificationPopup, popup);
            InvalidatePopup(ref _erosionCautionPopup, popup);
            InvalidatePopup(ref _standaloneCodeAckPopup, popup);
            InvalidatePopup(ref _floorEventHintPopup, popup);
            if (_returnScrollController is CheckpointControllerRegistration scroll
                && (ReferenceEquals(scroll.Controller, popup)
                    || ReferenceEquals(scroll.ParentPopup, popup)))
            {
                _returnScrollController = null;
            }
        }
    }

    private void InvalidatePopup(ref PopupRegistration? registration, object popup)
    {
        if (registration is not PopupRegistration candidate || !ReferenceEquals(candidate.Popup, popup))
            return;
        _popupOwnership.Invalidate(candidate.Popup, candidate.Sequence);
        registration = null;
    }

    private PopupRegistration? FindPopupRegistration(NetherPopupOwnership ownership)
    {
        foreach (PopupRegistration? candidate in new PopupRegistration?[]
            {
                _eventPopup,
                _recoverPopup,
                _treasurePopup,
                _shopPopup,
                _codeSelectPopup,
                _codeListPopup,
                _returnPopup,
                _continuePopup,
                _skipPopup,
                _boostPopup,
            })
        {
            if (candidate is { IsLive: true }
                && candidate.Value.RuntimeGeneration == _runtimeGeneration
                && _runtimeGeneration > 0
                && candidate.Value.Sequence == ownership.Sequence
                && candidate.Value.OwnerAction == ownership.OwnerAction
                && candidate.Value.OwnerGeneration == ownership.Generation
                && ReferenceEquals(candidate.Value.Popup, ownership.Popup))
            {
                return candidate;
            }
        }
        return null;
    }

    private bool IsCurrentFloorOwnedPopup(PopupRegistration? registration)
    {
        if (registration is not PopupRegistration candidate
            || !candidate.IsLive
            || candidate.RuntimeGeneration <= 0
            || candidate.RuntimeGeneration != _runtimeGeneration)
            return false;
        return candidate.OwnerAction switch
        {
            NetherActionKind.SelectFloor =>
                _floorParentAction?.Kind == NetherActionKind.SelectFloor
                && candidate.OwnerGeneration == _floorParentGeneration,
            NetherActionKind.BattleSettlement =>
                candidate.OwnerGeneration == _battleResultCodeGeneration
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked,
            NetherActionKind.RecoveredCodeOffer =>
                candidate.OwnerGeneration == _startStatusCodeGeneration
                && _startStatusParentCapture.IsReady(_floorSelectionController),
            NetherActionKind.None => _floorParentAction == null
                && _battleResultCodeGeneration == 0
                && _startStatusCodeGeneration == 0,
            _ => false,
        };
    }

    private bool IsCurrentCheckpointRegistration(
        CheckpointControllerRegistration registration,
        NetherCheckpointPopupKind kind
    ) => registration.IsLive
        && registration.RuntimeGeneration > 0
        && registration.RuntimeGeneration == _runtimeGeneration
        && registration.OwnerAction == _pendingCheckpointAction?.Kind
        && registration.OwnerGeneration == _checkpointOwnerGeneration
        && registration.Sequence > _checkpointMinimumSequence
        && _returnPopup is PopupRegistration returnPopup
        && returnPopup.IsLive
        && returnPopup.RuntimeGeneration == _runtimeGeneration
        && ReferenceEquals(registration.ParentPopup, returnPopup.Popup)
        && kind == NetherCheckpointPopupKind.ReturnScroll;

    private static void ClearBattleResultPopup(
        ref PopupRegistration? registration,
        long generation
    )
    {
        if (registration is PopupRegistration candidate
            && candidate.OwnerAction == NetherActionKind.BattleSettlement
            && candidate.OwnerGeneration == generation)
        {
            registration = null;
        }
    }

    private static void ClearFloorPopup(ref PopupRegistration? registration, long generation)
    {
        if (registration is PopupRegistration candidate
            && candidate.OwnerAction == NetherActionKind.SelectFloor
            && candidate.OwnerGeneration == generation)
        {
            registration = null;
        }
    }

    private void RegisterReturnScrollCore(object controller)
    {
        if (controller == null)
            return;
        lock (_gate)
        {
            // InitializePopup in the shipped client can bypass this wrapper hook. Once the
            // main-thread checkpoint poll has derived the exact popup-owned scroll, a later
            // OnThumbnailClicked postfix must not replace it with a newer uncorrelated entry.
            if (_returnScrollController is CheckpointControllerRegistration existing
                && existing.IsLive
                && existing.RuntimeGeneration == _runtimeGeneration
                && existing.ParentPopup != null
                && ReferenceEquals(existing.Controller, controller))
            {
                return;
            }

            long sequence = checked(++_popupSequence);
            NetherActionKind ownerAction = NetherActionKind.None;
            long ownerGeneration = 0;
            if (_pendingCheckpointAction is NetherPlannedAction action && _checkpointOwnerGeneration > 0)
            {
                ownerAction = action.Kind;
                ownerGeneration = _checkpointOwnerGeneration;
            }
            _returnScrollController = new CheckpointControllerRegistration(
                controller,
                sequence,
                ownerAction,
                ownerGeneration,
                _runtimeGeneration,
                IsLive: true,
                ParentPopup: null
            );
        }
    }

    private bool TryBindReturnScrollFromCurrentPopupCore(string source)
    {
        if (_returnPopup is not PopupRegistration registration)
            return false;
        return TryBindReturnScrollFromPopupCore(registration, source);
    }

    private bool TryBindReturnScrollFromPopupCore(
        PopupRegistration registration,
        string source
    )
    {
        if (!registration.IsLive
            || registration.RuntimeGeneration <= 0
            || registration.RuntimeGeneration != _runtimeGeneration
            || registration.OwnerAction != _pendingCheckpointAction?.Kind
            || registration.OwnerGeneration != _checkpointOwnerGeneration
            || registration.Sequence <= _checkpointMinimumSequence)
        {
            LogReturnScrollBinding(
                source,
                registration,
                new(null, 0, 0, "stale-return-popup-owner")
            );
            return false;
        }

        if (_returnScrollController is CheckpointControllerRegistration existing
            && existing.IsLive
            && existing.RuntimeGeneration == registration.RuntimeGeneration
            && ReferenceEquals(existing.ParentPopup, registration.Popup)
            && existing.OwnerAction == registration.OwnerAction
            && existing.OwnerGeneration == registration.OwnerGeneration
            && existing.Sequence == registration.Sequence)
        {
            return true;
        }

        NetherCheckpointReturnScrollResolution resolution =
            NetherCheckpointReturnScrollResolver.Resolve(
                registration.Popup,
                ReturnScrollControllerTypeName
            );
        if (resolution.IsReady)
        {
            _returnScrollController = new CheckpointControllerRegistration(
                resolution.Controller!,
                registration.Sequence,
                registration.OwnerAction,
                registration.OwnerGeneration,
                registration.RuntimeGeneration,
                IsLive: true,
                ParentPopup: registration.Popup
            );
        }
        LogReturnScrollBinding(source, registration, resolution);
        return resolution.IsReady;
    }

    private void LogReturnScrollBinding(
        string source,
        PopupRegistration registration,
        NetherCheckpointReturnScrollResolution resolution
    )
    {
        string signature = source + "|" + registration.Sequence + "|" + resolution.Detail;
        if (!_checkpointDiagnosticGate.ShouldEmit("return-scroll-binding", signature))
            return;
        NetherRuntimeSeams.LogDiagnostic(
            "checkpoint-return-scroll",
            new("source", source),
            new("outcome", resolution.IsReady ? "bound" : "waiting"),
            new("popupSequence", registration.Sequence.ToString()),
            new("owner", registration.OwnerAction.ToString()),
            new("ownerGeneration", registration.OwnerGeneration.ToString()),
            new("controllerType", resolution.Controller?.GetType().FullName ?? "null"),
            new("contentCount", resolution.ContentCount.ToString()),
            new("selectionLimit", resolution.SelectionLimit.ToString()),
            new("detail", resolution.Detail)
        );
    }

    private void ObserveFloorEventSequenceTaskCore(object controller, object sequenceTask)
    {
        if (controller == null || sequenceTask == null)
            return;

        bool accepted;
        long generation;
        long floorId;
        string mode;
        string detail;
        lock (_gate)
        {
            generation = _floorParentAction != null
                ? _floorParentGeneration
                : _runtimeGeneration;
            floorId = _floorParentAction?.FloorId ?? 0;
            if (!ReferenceEquals(controller, _floorSelectionController))
            {
                accepted = false;
                mode = "ignored";
                detail = "controller-not-current";
            }
            else if (_floorParentAction != null && _floorParentGeneration > 0)
            {
                accepted = _floorEventSequenceTaskFlow.ObserveEventSequenceTask(sequenceTask);
                mode = "owned-floor-parent";
                detail = accepted ? "exact-sequence-task" : "sequence-task-not-accepted";
            }
            else if (_runtimeGeneration > 0)
            {
                bool hadBoundPopup = _recoveredFloorEventTaskLease.HasBoundPopup;
                accepted = _recoveredFloorEventTaskLease.ObserveSequence(
                    controller,
                    _runtimeGeneration,
                    sequenceTask,
                    _popupSequence
                );
                if (accepted
                    && !hadBoundPopup
                    && !_recoveredFloorEventTaskLease.IsStateMachineObserved)
                {
                    ResetFloorEventConfirmationLeases();
                }
                mode = "recovered-candidate";
                detail = accepted
                    ? (_recoveredFloorEventTaskLease.HasBoundPopup
                        ? "correlated-existing-popup"
                        : "awaiting-correlated-popup")
                    : "recovered-sequence-not-accepted";
            }
            else
            {
                accepted = false;
                mode = "ignored";
                detail = "missing-floor-runtime-generation";
            }
        }

        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "floor-event-sequence-task-captured"),
            new("accepted", accepted.ToString()),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("taskType", sequenceTask.GetType().FullName ?? sequenceTask.GetType().Name),
            new("mode", mode),
            new("generation", generation.ToString()),
            new("floorId", floorId.ToString()),
            new("detail", detail)
        );
    }

    private void ResetFloorEventConfirmationLeases()
    {
        _contentAcquiredConfirmLease.Reset();
        _erosionPointNotificationConfirmLease.Reset();
        _erosionCautionConfirmLease.Reset();
        _standaloneCodeAckConfirmLease.Reset();
        _floorEventHintConfirmLease.Reset();
        ClearTreasureConfirmationFlow();
        ResetStandaloneOverflowReplaceState();
    }

    private void ObserveFloorEventSequenceStateMachineEnterCore(object stateMachine)
    {
        if (stateMachine == null)
            return;

        _ = TryReadMember(stateMachine, "__4__this", out object? controller);
        _ = TryReadMember(stateMachine, "__t__builder", out object? builder);
        object? preTask = null;
        if (builder != null)
            _ = TryReadMember(builder, "Task", out preTask);
        long runnerIdentity = TryGetStateMachineRunnerIdentity(stateMachine, builder);
        if (runnerIdentity <= 0 && preTask != null)
            runnerIdentity = TryGetUniTaskSourceIdentity(preTask);
        int preState = TryReadMember(stateMachine, "__1__state", out object? rawState)
            && rawState != null
            && TryConvertInt32(rawState, out int parsedState)
                ? parsedState
                : int.MinValue;

        _floorEventSequenceMoveNextStack ??= new Stack<FloorEventSequenceMoveNextFrame>();
        _floorEventSequenceMoveNextStack.Push(
            new FloorEventSequenceMoveNextFrame(
                stateMachine,
                controller,
                preTask,
                runnerIdentity,
                preState
            )
        );
    }

    private static FloorEventSequenceMoveNextFrame? PopFloorEventSequenceMoveNextFrame(
        object stateMachine
    )
    {
        Stack<FloorEventSequenceMoveNextFrame>? stack = _floorEventSequenceMoveNextStack;
        if (stack == null || stack.Count == 0)
            return null;
        if (!ReferenceEquals(stack.Peek().StateMachine, stateMachine))
            return null;
        return stack.Pop();
    }

    private void ObserveFloorEventSequenceStateMachineExitCore(object stateMachine)
    {
        if (stateMachine == null)
            return;

        FloorEventSequenceMoveNextFrame? preFrame = PopFloorEventSequenceMoveNextFrame(stateMachine);
        _ = TryReadMember(stateMachine, "__4__this", out object? controller);
        _ = TryReadMember(stateMachine, "__t__builder", out object? builder);
        object? parentTask = null;
        if (builder != null)
            _ = TryReadMember(builder, "Task", out parentTask);

        long postRunnerIdentity = TryGetStateMachineRunnerIdentity(stateMachine, builder);
        if (postRunnerIdentity <= 0 && parentTask != null)
            postRunnerIdentity = TryGetUniTaskSourceIdentity(parentTask);
        StateMachineExitMetadata exitMetadata = ReadStateMachineExitMetadata(
            stateMachine,
            builder,
            parentTask
        );

        bool recycledTerminal = controller == null
            && postRunnerIdentity == 0
            && exitMetadata.State == 0
            && preFrame is { Controller: not null, RunnerIdentity: > 0 };

        long runnerIdentity = postRunnerIdentity;
        int state = exitMetadata.State;
        string taskStatus = exitMetadata.TaskStatus;
        string builderException = exitMetadata.BuilderException;
        if (recycledTerminal)
        {
            FloorEventSequenceMoveNextFrame capturedFrame = preFrame!.Value;
            controller = capturedFrame.Controller!;
            runnerIdentity = capturedFrame.RunnerIdentity;
            parentTask ??= capturedFrame.Task ?? stateMachine;
            taskStatus = string.Empty;
        }
        else if (controller == null || builder == null || parentTask == null)
        {
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-event-sequence-state-machine-exit"),
                new("accepted", "False"),
                new("stateMachineType", stateMachine.GetType().FullName ?? stateMachine.GetType().Name),
                new("detail", "missing-generated-controller-or-builder-task")
            );
            return;
        }

        bool isTerminal = state == -2
            || recycledTerminal
            || !string.IsNullOrEmpty(builderException);
        string terminalDetail = recycledTerminal
            ? "state-machine-terminal-recycled"
            : (isTerminal ? "state-machine-terminal" : "state-machine-pending");

        bool accepted;
        long generation;
        long floorId;
        string mode;
        string detail;
        lock (_gate)
        {
            generation = _floorParentAction != null
                ? _floorParentGeneration
                : _runtimeGeneration;
            floorId = _floorParentAction?.FloorId ?? 0;
            if (!ReferenceEquals(controller, _floorSelectionController))
            {
                accepted = false;
                mode = "ignored";
                detail = "controller-not-current";
            }
            else if (_floorParentAction != null && _floorParentGeneration > 0)
            {
                accepted = _floorEventSequenceTaskFlow.ObserveEventSequenceStateMachineExit(
                    parentTask,
                    runnerIdentity,
                    state,
                    taskStatus,
                    builderException,
                    recycledTerminal
                );
                mode = "owned-floor-parent";
                detail = accepted ? terminalDetail : "state-machine-not-accepted";
            }
            else if (_recoveredFloorEventSequenceTaskFlow.IsActive)
            {
                accepted = _recoveredFloorEventSequenceTaskFlow.ObserveEventSequenceStateMachineExit(
                    parentTask,
                    runnerIdentity,
                    state,
                    taskStatus,
                    builderException,
                    recycledTerminal
                );
                mode = "recovered-active";
                detail = accepted ? terminalDetail : "state-machine-not-accepted";
            }
            else if (_runtimeGeneration > 0)
            {
                if (isTerminal)
                {
                    _recoveredFloorEventTaskLease.InvalidateRunner(
                        controller,
                        _runtimeGeneration,
                        runnerIdentity
                    );
                    accepted = false;
                    mode = "recovered-candidate";
                    detail = recycledTerminal
                        ? "recovered-sequence-terminal-recycled"
                        : "recovered-sequence-already-terminal";
                }
                else
                {
                    bool hadBoundPopup = _recoveredFloorEventTaskLease.HasBoundPopup;
                    accepted = _recoveredFloorEventTaskLease.ObserveSequence(
                        controller,
                        _runtimeGeneration,
                        parentTask,
                        _popupSequence,
                        stateMachineObserved: true,
                        runnerIdentity: runnerIdentity
                    );
                    if (accepted && !hadBoundPopup)
                        ResetFloorEventConfirmationLeases();
                    mode = "recovered-candidate";
                    detail = accepted
                        ? (_recoveredFloorEventTaskLease.HasBoundPopup
                            ? "correlated-existing-popup"
                            : "awaiting-correlated-popup")
                        : "recovered-sequence-not-accepted";
                }
            }
            else
            {
                accepted = false;
                mode = "ignored";
                detail = "missing-floor-runtime-generation";
            }
        }

        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "floor-event-sequence-state-machine-exit"),
            new("accepted", accepted.ToString()),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("stateMachineType", stateMachine.GetType().FullName ?? stateMachine.GetType().Name),
            new("runnerIdentity", runnerIdentity.ToString(CultureInfo.InvariantCulture)),
            new("state", state.ToString(CultureInfo.InvariantCulture)),
            new("taskStatus", string.IsNullOrEmpty(taskStatus) ? "-" : taskStatus),
            new("builderException", string.IsNullOrEmpty(builderException) ? "-" : builderException),
            new("mode", mode),
            new("generation", generation.ToString()),
            new("floorId", floorId.ToString()),
            new("detail", detail)
        );
    }

    private bool IsInitiatedCheckpointStartStatusOwnerCore(object controller) =>
        IsCheckpointStartStatusOwnerCore(controller)
        && _checkpointStartStatusParentSource
            == CheckpointStartStatusParentSource.InitiatedGenerated
        && _checkpointStartStatusParentCapture.IsActiveFor(
            controller,
            _checkpointOwnerGeneration
        );

    private bool IsRecoveredCheckpointStartStatusOwnerCore(object controller) =>
        IsCheckpointStartStatusOwnerCore(controller)
        && _checkpointStartStatusParentSource == CheckpointStartStatusParentSource.Recovered;

    private bool IsCheckpointStartStatusOwnerCore(object controller) =>
        _checkpointStartStatusParentSource != CheckpointStartStatusParentSource.None
        && _pendingCheckpointAction != null
        && _checkpointOwnerGeneration > 0
        && ReferenceEquals(controller, _checkpointStartStatusController);

    private NetherNativeActionResult ConfirmRecoveredFloorEventTrailingPopups()
    {
        NetherNativeActionResult contentConfirm = ConfirmContentAcquiredPopupIfNeeded(
            recovered: true
        );
        if (contentConfirm.Kind != NetherNativeActionResultKind.Completed)
        {
            if (contentConfirm.Kind != NetherNativeActionResultKind.Started)
                ResetRecoveredFloorEventFlow();
            return contentConfirm;
        }

        NetherNativeActionResult hintConfirm = ConfirmFloorEventHintPopupIfNeeded(
            recovered: true
        );
        if (hintConfirm.Kind != NetherNativeActionResultKind.Completed)
        {
            if (hintConfirm.Kind != NetherNativeActionResultKind.Started)
                ResetRecoveredFloorEventFlow();
            return hintConfirm;
        }

        NetherNativeActionResult erosionNotificationConfirm =
            ConfirmErosionPointNotificationPopupIfNeeded(recovered: true);
        if (erosionNotificationConfirm.Kind != NetherNativeActionResultKind.Completed)
        {
            if (erosionNotificationConfirm.Kind != NetherNativeActionResultKind.Started)
                ResetRecoveredFloorEventFlow();
            return erosionNotificationConfirm;
        }

        NetherNativeActionResult erosionCautionCancel =
            CancelErosionCautionPopupIfNeeded(recovered: true);
        if (erosionCautionCancel.Kind != NetherNativeActionResultKind.Completed)
        {
            if (erosionCautionCancel.Kind != NetherNativeActionResultKind.Started)
                ResetRecoveredFloorEventFlow();
            return erosionCautionCancel;
        }

        NetherNativeActionResult standaloneCodeAck =
            ConfirmStandaloneCodeAckPopupIfNeeded(recovered: true);
        if (standaloneCodeAck.Kind != NetherNativeActionResultKind.Completed)
        {
            if (standaloneCodeAck.Kind != NetherNativeActionResultKind.Started)
                ResetRecoveredFloorEventFlow();
            return standaloneCodeAck;
        }

        NetherNativeActionResult standaloneOverflow =
            PollStandaloneCodeOverflowReplace();
        if (standaloneOverflow.Kind != NetherNativeActionResultKind.Completed)
        {
            if (standaloneOverflow.Kind != NetherNativeActionResultKind.Started)
                ResetRecoveredFloorEventFlow();
            return standaloneOverflow;
        }

        return NetherNativeActionResult.Completed("no-recovered-floor-event-trailing-popups");
    }

    private void ResetRecoveredFloorEventFlow()
    {
        _recoveredFloorEventSequenceTaskFlow.Reset();
        ClearTreasureConfirmationFlow();
        _contentAcquiredConfirmLease.Reset();
        _erosionPointNotificationConfirmLease.Reset();
        _erosionCautionConfirmLease.Reset();
        _standaloneCodeAckConfirmLease.Reset();
        _floorEventHintConfirmLease.Reset();
        ResetStandaloneOverflowReplaceState();
    }

    private void ClearTreasureConfirmationFlow()
    {
        _treasureConfirmTask = null;
        _treasureSkipTask = null;
        _treasureConfirmTapWait.Clear();
        _treasureConfirmLease.Reset();
    }

    private NetherNativeActionResult SelectEventOption(NetherPlannedAction action)
    {
        if (action.OptionNumber < 1)
            return NetherNativeActionResult.Rejected("invalid-event-option");

        List<(PopupRegistration Registration, EventFlowKind Kind)> active = new();
        lock (_gate)
        {
            if (_eventPopup is PopupRegistration eventPopup && IsCurrentFloorOwnedPopup(eventPopup))
                active.Add((eventPopup, EventFlowKind.Event));
            if (_recoverPopup is PopupRegistration recoveryPopup && IsCurrentFloorOwnedPopup(recoveryPopup))
                active.Add((recoveryPopup, EventFlowKind.Recovery));
            if (_treasurePopup is PopupRegistration treasurePopup && IsCurrentFloorOwnedPopup(treasurePopup))
                active.Add((treasurePopup, EventFlowKind.Treasure));
        }
        if (active.Count == 0)
            return NetherNativeActionResult.BindingUnavailable("missing-native-event-popup");

        // Popup controllers can outlive their visual close animation.  The most recently
        // initialized exact popup is the only active flow; treating stale registrations as an
        // ambiguity would either deadlock or select a previous event.
        (PopupRegistration Registration, EventFlowKind Kind) selected = active
            .OrderByDescending(value => value.Registration.Sequence)
            .First();
        PopupRegistration registration = selected.Registration;
        NetherInteropPatchBinding terminalBinding = selected.Kind switch
        {
            EventFlowKind.Event => NetherNativeBindingCatalog.EventExecute,
            EventFlowKind.Recovery => NetherNativeBindingCatalog.RecoveryExecute,
            _ => NetherNativeBindingCatalog.TreasureConfirm,
        };
        MethodInfo? selectMethod = null;
        object? eventSelectSingleton = null;
        if (selected.Kind == EventFlowKind.Event)
        {
            if (!NetherCodePopupInteropResolver.TryResolveGeneratedCallback(
                    registration.Controller.GetType(),
                    NetherNativeBindingCatalog.EventSelectCallback,
                    out string selectError,
                    out eventSelectSingleton,
                    out selectMethod
                ))
            {
                return NetherNativeActionResult.BindingUnavailable(selectError);
            }
        }
        else
        {
            NetherInteropPatchBinding selectBinding = selected.Kind == EventFlowKind.Recovery
                ? NetherNativeBindingCatalog.RecoverySelect
                : NetherNativeBindingCatalog.TreasureSelect;
            if (!TryResolveExactMethod(registration.Controller.GetType(), selectBinding.Method, InstanceFlags, out string selectError, out selectMethod))
                return NetherNativeActionResult.BindingUnavailable(selectError);
        }
        if (!TryResolveExactMethod(registration.Controller.GetType(), terminalBinding.Method, InstanceFlags, out string terminalError, out MethodInfo? terminalMethod))
            return NetherNativeActionResult.BindingUnavailable(terminalError);

        bool recoveredSequence = false;
        bool treasureSequence = false;
        lock (_gate)
        {
            if (_floorParentAction != null)
            {
                if (!_floorEventSequenceTaskFlow.HasEventSequenceEvidence)
                    return NetherNativeActionResult.BindingUnavailable("owned-event-sequence-task-unavailable");
            }
            else
            {
                if (_floorSelectionController == null
                    || !_recoveredFloorEventTaskLease.TryClaim(
                        _floorSelectionController,
                        _runtimeGeneration,
                        registration.Popup,
                        registration.Sequence,
                        out object? recoveredTask,
                        out bool recoveredStateMachineObserved,
                        out long recoveredRunnerIdentity
                    )
                    || recoveredTask == null
                    || !_recoveredFloorEventSequenceTaskFlow.BeginRecovered(
                        recoveredTask,
                        recoveredStateMachineObserved,
                        recoveredRunnerIdentity
                    ))
                {
                    return NetherNativeActionResult.BindingUnavailable(
                        "direct-wait-event-sequence-task-unavailable"
                    );
                }
                recoveredSequence = true;
            }

            if (selected.Kind == EventFlowKind.Treasure)
            {
                var treasureOwner = new NetherTreasureConfirmOwner(
                    registration.Popup,
                    registration.OwnerAction,
                    registration.OwnerGeneration,
                    registration.RuntimeGeneration,
                    registration.Sequence
                );
                if (!_treasureConfirmLease.Begin(treasureOwner))
                {
                    if (recoveredSequence)
                        _recoveredFloorEventSequenceTaskFlow.Reset();
                    return NetherNativeActionResult.BindingUnavailable(
                        "treasure-confirm-owner-already-active-or-invalid"
                    );
                }
                _treasureConfirmTask = null;
                _treasureSkipTask = null;
                _treasureConfirmTapWait.Clear();
                treasureSequence = true;
            }
        }

        void RollbackLeases()
        {
            if (!recoveredSequence && !treasureSequence)
                return;
            lock (_gate)
            {
                if (treasureSequence)
                    ClearTreasureConfirmationFlow();
                if (recoveredSequence)
                    _recoveredFloorEventSequenceTaskFlow.Reset();
            }
        }

        try
        {
            if (selected.Kind == EventFlowKind.Event)
            {
                object? unitValue = CreateDefaultValue(selectMethod!.GetParameters()[0].ParameterType);
                selectMethod.Invoke(
                    eventSelectSingleton,
                    new object?[] { unitValue, registration.Popup, action.OptionNumber - 1 }
                );
            }
            else
            {
                selectMethod!.Invoke(registration.Controller, new object[] { registration.Popup, action.OptionNumber - 1 });
            }
            object? terminalResult = terminalMethod!.Invoke(registration.Controller, new[] { registration.Popup });
            if (terminalResult != null)
            {
                NetherNativeActionResult terminalStatus = PollResultTask(terminalResult);
                if (terminalStatus.Kind == NetherNativeActionResultKind.Started)
                {
                    if (treasureSequence)
                    {
                        lock (_gate)
                            _treasureConfirmTask = terminalResult;
                    }
                }
                else if (terminalStatus.Kind != NetherNativeActionResultKind.Completed)
                {
                    RollbackLeases();
                    return NetherNativeActionResult.UnknownOutcome(
                        "native-event-terminal-task-failed:" + selected.Kind + ":" + terminalStatus.Detail
                    );
                }
            }
            if (recoveredSequence)
            {
                NetherRuntimeSeams.LogDiagnostic(
                    "runtime-lifecycle",
                    new("action", "recovered-floor-event-claimed"),
                    new("kind", selected.Kind.ToString()),
                    new("popupSequence", registration.Sequence.ToString()),
                    new("runtimeGeneration", _runtimeGeneration.ToString()),
                    new("optionNumber", action.OptionNumber.ToString())
                );
            }
            return NetherNativeActionResult.Started("native-event-option:" + selected.Kind);
        }
        catch (TargetInvocationException ex)
        {
            RollbackLeases();
            return NetherNativeActionResult.UnknownOutcome(FormatInvocationException("select-event-option", ex));
        }
        catch (Exception ex)
        {
            RollbackLeases();
            return NetherNativeActionResult.UnknownOutcome("select-event-option-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private NetherNativeActionResult LeaveShop()
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _shopPopup;
        if (registration == null || !IsCurrentFloorOwnedPopup(registration) || registration.Value.Close == null)
            return NetherNativeActionResult.BindingUnavailable("missing-native-shop-close-callback");

        return TryInvokeNoArgumentDelegate(registration.Value.Close, "native-shop-close");
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeShopPurchase(
        NetherOwnedPopupStageOwner owner,
        NetherPlannedAction action
    )
    {
        if (action.ContentId <= 0 || action.ContentAmount <= 0 || action.GoldCost < 0)
            return NetherNativeActionResult.Rejected("invalid-shop-content-id");
        PopupRegistration? registration;
        lock (_gate)
            registration = _shopPopup;
        if (registration == null
            || !IsCurrentOwnedPopup(NetherRuntimePopupKind.Shop, owner)
            || registration.Value.Close == null)
        {
            return NetherNativeActionResult.BindingUnavailable("missing-shop-popup");
        }
        if (!TryFindContentIndex(registration.Value.Controller, "_mNetherFloorShopContentsArray", action.ContentId, out int index, out string indexError))
            return NetherNativeActionResult.BindingUnavailable(indexError);

        NetherNativeActionResult invoked = TryInvokeExact(
            registration.Value.Controller,
            NetherNativeBindingCatalog.ShopPurchase.Method,
            new object[] { registration.Value.Popup, index },
            "buy-shop-item"
        );
        if (invoked.Kind != NetherNativeActionResultKind.Started)
            return invoked;

        // A boxed UniTask must be registered by TryInvokeExact before the next Pump.  If the
        // exact signature changed and gave us no observable task, the request has already
        // been attempted; retain no retry path and fail closed rather than closing/rebuying.
        lock (_gate)
        {
            if (_nativeActionTask == null)
                return NetherNativeActionResult.BindingUnavailable("shop-purchase-missing-native-task");
        }
        return invoked;
    }

    private NetherNativeActionResult FinishAtCheckpoint() => StartCheckpointNativeFlow(
        new NetherPlannedAction(NetherActionKind.FinishAtCheckpoint)
    );

    private NetherNativeActionResult StartCheckpointNativeFlow(NetherPlannedAction action)
    {
        object? floorController;
        bool adoptedRecoveredParent = false;
        string? initiatedParentError = null;
        lock (_gate)
        {
            if (_pendingCheckpointAction != null)
                return NetherNativeActionResult.Rejected("checkpoint-native-flow-already-pending");
            if (!_checkpointFlow.Begin(action))
                return NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-start-sequence");

            _checkpointStartStatusOwnerTerminated = false;
            long ownerGeneration = checked(_checkpointGenerationCounter + 1);
            long minimumSequence = _popupSequence;
            if (_recoveredCheckpointHandoffPrepared
                && _continuePopup is PopupRegistration existingContinue)
            {
                if (!existingContinue.IsLive
                    || existingContinue.RuntimeGeneration <= 0
                    || existingContinue.RuntimeGeneration != _runtimeGeneration
                    || existingContinue.OwnerAction != NetherActionKind.None
                    || existingContinue.OwnerGeneration != 0
                    || _floorSelectionController == null
                    || !_startStatusParentCapture.TryGetParentObservation(
                        _floorSelectionController,
                        out NetherStartStatusParentObservation parent
                    )
                    || parent.State != NetherStartStatusParentState.Pending)
                {
                    _checkpointFlow.Clear();
                    _recoveredCheckpointHandoffPrepared = false;
                    return NetherNativeActionResult.BindingUnavailable(
                        "recovered-checkpoint-adoption-evidence-changed"
                    );
                }

                _popupOwnership.BeginOwner(action.Kind, ownerGeneration);
                NetherPopupOwnership ownership = _popupOwnership.RegisterAfter(
                    existingContinue.Popup,
                    action.Kind,
                    ownerGeneration,
                    minimumSequence
                );
                if (ownership.Sequence <= minimumSequence)
                {
                    _checkpointFlow.Clear();
                    _recoveredCheckpointHandoffPrepared = false;
                    return NetherNativeActionResult.BindingUnavailable(
                        "recovered-checkpoint-adoption-sequence-unavailable"
                    );
                }
                _popupSequence = Math.Max(_popupSequence, ownership.Sequence);
                _continuePopup = existingContinue with
                {
                    Sequence = ownership.Sequence,
                    OwnerAction = action.Kind,
                    OwnerGeneration = ownerGeneration,
                };
                adoptedRecoveredParent = true;
                _checkpointStartStatusParentSource = CheckpointStartStatusParentSource.Recovered;
                _checkpointStartStatusController = _floorSelectionController;
            }

            if (!_checkpointPopupWait.Begin(action.Kind, ownerGeneration, minimumSequence))
            {
                _checkpointFlow.Clear();
                ResetCheckpointStartStatusParent();
                return NetherNativeActionResult.BindingUnavailable("invalid-checkpoint-popup-wait-owner");
            }

            _checkpointGenerationCounter = ownerGeneration;
            _checkpointOwnerGeneration = ownerGeneration;
            _checkpointMinimumSequence = minimumSequence;
            floorController = _floorSelectionController;
            if (!adoptedRecoveredParent)
                _continuePopup = null;
            _skipPopup = null;
            _boostPopup = null;
            _returnConfirmPopup = null;
            _returnPopup = null;
            _returnScrollController = null;
            _checkpointParentTask = null;
            _checkpointChildTask = null;
            _checkpointParentTaskWait.Clear();
            _checkpointSkipDecisionWait.Clear();
            _checkpointSkipPopupPolicy.Reset();
            _checkpointTerminalTaskWait.Clear();
            _pendingCheckpointAction = action;
            if (adoptedRecoveredParent)
            {
                _checkpointParentTaskWait.ObserveRegistration();
                _checkpointTerminalTaskWait.ObserveRegistration();
                ClearRecoveredCodeOfferCore();
            }
            else if (floorController == null)
            {
                initiatedParentError = "missing-floor-selection-controller-for-checkpoint";
            }
            else if (!_checkpointStartStatusParentCapture.Begin(floorController, ownerGeneration))
            {
                initiatedParentError = "checkpoint-generated-parent-owner-already-active";
            }
            else
            {
                _checkpointStartStatusParentSource =
                    CheckpointStartStatusParentSource.InitiatedGenerated;
                _checkpointStartStatusController = floorController;
            }
        }
        if (initiatedParentError != null)
        {
            lock (_gate)
                ClearCheckpointNativeFlow();
            return NetherNativeActionResult.BindingUnavailable(initiatedParentError);
        }

        // The initiated generated-parent capture above proves this non-null before invocation.
        if (floorController == null)
            return NetherNativeActionResult.BindingUnavailable(
                "missing-floor-selection-controller-for-checkpoint"
            );

        if (adoptedRecoveredParent)
        {
            NetherRuntimeSeams.LogDiagnostic(
                "checkpoint-native",
                new("stage", "adopt-recovered-parent"),
                new("action", action.Kind.ToString()),
                new("ownerGeneration", _checkpointOwnerGeneration.ToString()),
                new("minimumSequence", _checkpointMinimumSequence.ToString()),
                new("continueSequence", (_continuePopup?.Sequence ?? 0).ToString()),
                new("lockReward", action.ReturnLockReward.ToString())
            );
            return NetherNativeActionResult.Started(
                "adopted-recovered-start-status-checkpoint-parent"
            );
        }

        NetherNativeActionResult start = TryInvokeExact(
            floorController,
            NetherLifecycleInteropBindings.StartStatusTask.Method,
            new object[] { false, false, null! },
            "checkpoint-native-flow",
            registerNativeActionTask: false,
            observeTask: RegisterCheckpointParentTask
        );
        if (start.Kind is not (NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed))
        {
            lock (_gate)
                ClearCheckpointNativeFlow();
        }
        return start;
    }

    private NetherNativeActionResult PollCheckpointFlow()
    {
        if (_pendingCheckpointAction == null)
            return NetherNativeActionResult.Completed("no-pending-checkpoint-flow");
        NetherPlannedAction action = _pendingCheckpointAction.Value;
        NetherCheckpointNativeStage stage = _checkpointFlow.Stage;
        long ownerGeneration = _checkpointOwnerGeneration;
        long minimumSequence = _checkpointMinimumSequence;
        CheckpointStartStatusParentSource parentSource = _checkpointStartStatusParentSource;

        NetherNativeActionResult result = stage switch
        {
            NetherCheckpointNativeStage.AwaitingContinuePopup => PollCheckpointContinuePopup(action),
            NetherCheckpointNativeStage.AwaitingSkipDecision => PollCheckpointSkipDecision(),
            NetherCheckpointNativeStage.AwaitingBoostConfirmation => PollCheckpointBoostPopup(),
            NetherCheckpointNativeStage.AwaitingPristineReturnPopup => PollCheckpointReturnPopup(action),
            NetherCheckpointNativeStage.AwaitingReturnConfirmation => PollCheckpointReturnConfirmPopup(),
            NetherCheckpointNativeStage.AwaitingTerminalTask => PollCheckpointTerminalTask(),
            _ => TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-poll-stage:" + _checkpointFlow.Stage)
            ),
        };
        NetherCheckpointNativeStage nextStage = _checkpointFlow.Stage;
        string signature = action.Kind + "|" + stage + "|" + nextStage + "|"
            + result.Kind + "|" + result.Detail;
        if (_checkpointDiagnosticGate.ShouldEmit("native", signature))
        {
            NetherRuntimeSeams.LogDiagnostic(
                "checkpoint-native",
                new("stage", stage.ToString()),
                new("nextStage", nextStage.ToString()),
                new("action", action.Kind.ToString()),
                new("outcome", result.Kind.ToString()),
                new("detail", result.Detail),
                new("ownerGeneration", ownerGeneration.ToString()),
                new("minimumSequence", minimumSequence.ToString()),
                new("startStatusParent", parentSource.ToString()),
                new("lockReward", action.ReturnLockReward.ToString())
            );
        }
        return result;
    }

    private NetherNativeActionResult PollCheckpointContinuePopup(NetherPlannedAction action)
    {
        NetherCheckpointPopupWaitResult wait = WaitForCheckpointPopup(
            NetherCheckpointPopupKind.Continue,
            _continuePopup
        );
        if (wait.Kind != NetherCheckpointPopupWaitResultKind.Ready)
            return ToCheckpointWaitResult(wait);

        if (_continuePopup is not PopupRegistration registration
            || !IsCurrentCheckpointPopup(registration, NetherCheckpointPopupKind.Continue))
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("stale-native-checkpoint-continue-popup")
            );
        }

        NetherNativeActionResult callback;
        if (action.Kind == NetherActionKind.Continue)
        {
            if (!TryReadBoolean(registration.Controller, "_canBoost", out bool canBoost))
            {
                return TerminalCheckpointFailure(
                    NetherNativeActionResult.BindingUnavailable("missing-continue-can-boost-field")
                );
            }
            // RO ISIL: the generated <SetupPopupEvent>b__10_2 Unit callback is the exact
            // Continue entry for both _canBoost values.  The current client may first open its
            // optional Skip popup; only its exact do-not-execute callback may resume the original
            // one-ticket path.  b__10_1 is Return/finish and must never stand in for Continue.
            callback = TryInvokeVersionedGeneratedCallback(
                registration.Controller,
                NetherCheckpointContinueNativeBinding.ContinueCallbackInterop,
                new object?[] { null, registration.Controller },
                "continue-one-ticket"
            );
            if (callback.Kind == NetherNativeActionResultKind.Started
                && !NetherCheckpointContinueNativeBinding.SubmitContinue(_checkpointFlow, canBoost))
            {
                return TerminalCheckpointFailure(
                    NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-continue-sequence")
                );
            }
        }
        else
        {
            // b__10_1 registers the return confirmation synchronously inside this call, so the
            // stage must already be AwaitingReturnConfirmation for RegisterPopupCore to claim it.
            if (!_checkpointFlow.SubmitFinish())
            {
                return TerminalCheckpointFailure(
                    NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-finish-sequence")
                );
            }
            callback = TryInvokeVersionedGeneratedCallback(
                registration.Controller,
                NetherCheckpointContinueNativeBinding.FinishCallbackInterop,
                new object?[] { null, registration.Controller },
                "finish-at-checkpoint"
            );
        }
        if (callback.Kind != NetherNativeActionResultKind.Started)
            return TerminalCheckpointFailure(callback);

        return NetherNativeActionResult.Started("native-checkpoint-callback-submitted");
    }

    /// <summary>
    /// Current ISIL: Return (<c>b__10_1</c>) runs <c>OnTapReturn</c>, which opens a generic
    /// <c>ConfirmButtonTwoPopupController</c> and reports Return only from its OK action.
    /// The OK closure must point back to this exact Continue popup before it is tapped.
    /// </summary>
    private NetherNativeActionResult PollCheckpointReturnConfirmPopup()
    {
        NetherCheckpointPopupWaitResult wait = WaitForCheckpointPopup(
            NetherCheckpointPopupKind.ReturnConfirm,
            _returnConfirmPopup
        );
        if (wait.Kind != NetherCheckpointPopupWaitResultKind.Ready)
            return ToCheckpointWaitResult(wait);

        if (_returnConfirmPopup is not PopupRegistration registration
            || !IsCurrentCheckpointPopup(registration, NetherCheckpointPopupKind.ReturnConfirm)
            || _continuePopup is not PopupRegistration continuePopup
            || registration.Sequence <= continuePopup.Sequence)
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("stale-native-checkpoint-return-confirm-popup")
            );
        }
        if (!TryReadOwnedReturnConfirmOk(
                registration.Controller,
                continuePopup.Controller,
                out object? onClickOk,
                out string ownershipError
            ))
        {
            return TerminalCheckpointFailure(NetherNativeActionResult.BindingUnavailable(ownershipError));
        }

        NetherNativeActionResult confirm = TryInvokeVersionedGeneratedCallback(
            registration.Controller,
            NetherCheckpointContinueNativeBinding.ReturnConfirmOkCallbackInterop,
            new object?[] { null, onClickOk },
            "finish-return-confirm"
        );
        if (confirm.Kind != NetherNativeActionResultKind.Started)
            return TerminalCheckpointFailure(confirm);
        if (!_checkpointFlow.SubmitReturnConfirmation())
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-return-confirm-sequence")
            );
        }
        return NetherNativeActionResult.Started("native-checkpoint-return-confirm-submitted");
    }

    private NetherNativeActionResult PollCheckpointSkipDecision()
    {
        if (_skipPopup is PopupRegistration registration)
        {
            NetherCheckpointPopupWaitResult wait = WaitForCheckpointPopup(
                NetherCheckpointPopupKind.Skip,
                registration
            );
            if (wait.Kind != NetherCheckpointPopupWaitResultKind.Ready)
                return ToCheckpointWaitResult(wait);
            if (!IsCurrentCheckpointPopup(registration, NetherCheckpointPopupKind.Skip)
                || registration.Close == null)
            {
                return TerminalCheckpointFailure(
                    NetherNativeActionResult.BindingUnavailable("stale-native-checkpoint-skip-popup")
                );
            }

            if (!TryReadSkipPopupProbe(registration, out NetherSkipPopupProbe probe, out string probeError))
            {
                NetherRuntimeSeams.LogDiagnostic(
                    "checkpoint-skip-probe-failed",
                    new("error", probeError),
                    new("sequence", registration.Sequence.ToString()),
                    new("ownerGeneration", registration.OwnerGeneration.ToString())
                );
                return TerminalCheckpointFailure(
                    NetherNativeActionResult.BindingUnavailable(probeError)
                );
            }

            NetherSkipPopupStep step = _checkpointSkipPopupPolicy.Evaluate(registration.Sequence, probe);
            switch (step.Kind)
            {
                case NetherSkipPopupStepKind.ConfirmedClosed:
                    return ResolveCheckpointSkipDecision(step.Detail);
                case NetherSkipPopupStepKind.WaitOpening:
                case NetherSkipPopupStepKind.WaitCloseConfirmation:
                    return NetherNativeActionResult.Started(step.Detail);
                case NetherSkipPopupStepKind.FailOpeningTimeout:
                    NetherRuntimeSeams.LogDiagnostic(
                        "checkpoint-skip-opening-timeout",
                        new("outcome", "terminal-fail"),
                        new("sequence", registration.Sequence.ToString()),
                        new("ownerGeneration", registration.OwnerGeneration.ToString())
                    );
                    return TerminalCheckpointFailure(
                        NetherNativeActionResult.BindingUnavailable(step.Detail)
                    );
                case NetherSkipPopupStepKind.FailNotClosed:
                    NetherRuntimeSeams.LogDiagnostic(
                        "checkpoint-skip-decline-not-closed",
                        new("outcome", "terminal-fail"),
                        new("attempt", step.Attempt.ToString()),
                        new("sequence", registration.Sequence.ToString()),
                        new("ownerGeneration", registration.OwnerGeneration.ToString())
                    );
                    return TerminalCheckpointFailure(
                        NetherNativeActionResult.BindingUnavailable(step.Detail)
                    );
            }

            NetherNativeActionResult decline = TryInvokeVersionedGeneratedCallback(
                registration.Controller,
                NetherCheckpointContinueNativeBinding.SkipDeclineCallbackInterop,
                new object?[] { null, registration.Close },
                "checkpoint-skip-decline"
            );
            if (decline.Kind != NetherNativeActionResultKind.Started)
                return TerminalCheckpointFailure(decline);

            bool invalidatedAfterInvoke = IsSkipPopupInvalidated(registration);
            bool isClosingAfterInvoke = false;
            if (!invalidatedAfterInvoke)
            {
                try
                {
                    if (!TryReadBoolean(
                            registration.Popup,
                            NetherNativeBindingCatalog.PopupIsClosingMember,
                            out isClosingAfterInvoke
                        ))
                    {
                        NetherRuntimeSeams.LogDiagnostic(
                            "checkpoint-skip-probe-failed",
                            new("error", "missing-checkpoint-skip-popup-is-closing-after-decline"),
                            new("sequence", registration.Sequence.ToString()),
                            new("ownerGeneration", registration.OwnerGeneration.ToString())
                        );
                        return TerminalCheckpointFailure(
                            NetherNativeActionResult.BindingUnavailable(
                                "missing-checkpoint-skip-popup-is-closing-after-decline"
                            )
                        );
                    }
                }
                catch (Exception ex)
                {
                    string afterError = "skip-popup-probe-failed-after-decline:" + ex.GetType().Name + ":" + ex.Message;
                    NetherRuntimeSeams.LogDiagnostic(
                        "checkpoint-skip-probe-failed",
                        new("error", afterError),
                        new("sequence", registration.Sequence.ToString()),
                        new("ownerGeneration", registration.OwnerGeneration.ToString())
                    );
                    return TerminalCheckpointFailure(
                        NetherNativeActionResult.BindingUnavailable(afterError)
                    );
                }
            }

            NetherSkipPopupStep afterInvoke = _checkpointSkipPopupPolicy.RecordDeclineInvoked(
                registration.Sequence,
                invalidatedAfterInvoke,
                isClosingAfterInvoke
            );
            if (afterInvoke.Kind == NetherSkipPopupStepKind.ConfirmedClosed)
                return ResolveCheckpointSkipDecision(afterInvoke.Detail);

            NetherRuntimeSeams.LogDiagnostic(
                "checkpoint-skip-decline-not-closed",
                new("outcome", "awaiting-close"),
                new("attempt", afterInvoke.Attempt.ToString()),
                new("invalidated", invalidatedAfterInvoke.ToString()),
                new("isClosing", isClosingAfterInvoke.ToString()),
                new("sequence", registration.Sequence.ToString()),
                new("ownerGeneration", registration.OwnerGeneration.ToString())
            );
            return NetherNativeActionResult.Started(afterInvoke.Detail);
        }

        if (_checkpointSkipPopupPolicy.HasDeclineBeenInvoked)
            return ResolveCheckpointSkipDecision(NetherCheckpointSkipPopupPolicy.DetailDeclined);

        if ((_boostPopup is PopupRegistration boost
                && IsCurrentCheckpointPopup(boost, NetherCheckpointPopupKind.Boost))
            || (_returnPopup is PopupRegistration returnPopup
                && IsCurrentCheckpointPopup(returnPopup, NetherCheckpointPopupKind.Return)))
        {
            return ResolveCheckpointSkipDecision("native-checkpoint-skip-not-offered:continuation-popup");
        }

        NetherNativeActionResult parent = PollCheckpointParent();
        if (parent.Kind == NetherNativeActionResultKind.Completed)
            return ResolveCheckpointSkipDecision("native-checkpoint-skip-not-offered:parent-completed");
        if (parent.Kind != NetherNativeActionResultKind.Started)
            return TerminalCheckpointFailure(parent);

        NetherNativeActionResult waitForBranch = _checkpointSkipDecisionWait.AwaitRegistration(
            "checkpoint-skip-or-continuation"
        );
        return waitForBranch.Kind == NetherNativeActionResultKind.Started
            ? waitForBranch
            : TerminalCheckpointFailure(waitForBranch);
    }

    private NetherNativeActionResult ResolveCheckpointSkipDecision(string detail)
    {
        _checkpointSkipDecisionWait.Clear();
        _checkpointSkipPopupPolicy.Reset();
        if (!_checkpointFlow.ResolveSkipDecision())
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-skip-sequence")
            );
        }
        return NetherNativeActionResult.Started(detail);
    }

    private NetherNativeActionResult PollCheckpointBoostPopup()
    {
        NetherCheckpointPopupWaitResult wait = WaitForCheckpointPopup(
            NetherCheckpointPopupKind.Boost,
            _boostPopup
        );
        if (wait.Kind != NetherCheckpointPopupWaitResultKind.Ready)
            return ToCheckpointWaitResult(wait);

        if (_boostPopup is not PopupRegistration registration
            || !IsCurrentCheckpointPopup(registration, NetherCheckpointPopupKind.Boost))
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("stale-native-checkpoint-boost-popup")
            );
        }

        NetherNativeActionResult boost = ConfirmBoostOneTicket(registration);
        if (boost.Kind != NetherNativeActionResultKind.Started)
            return TerminalCheckpointFailure(boost);
        if (!_checkpointFlow.SubmitBoostConfirmation())
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-boost-sequence")
            );
        }
        return NetherNativeActionResult.Started("native-checkpoint-boost-submitted");
    }

    private NetherNativeActionResult PollCheckpointReturnPopup(NetherPlannedAction action)
    {
        NetherCheckpointPopupWaitResult popup = WaitForCheckpointPopup(
            NetherCheckpointPopupKind.Return,
            _returnPopup
        );
        if (popup.Kind != NetherCheckpointPopupWaitResultKind.Ready)
            return ToCheckpointWaitResult(popup);

        NetherCheckpointPopupWaitResult scroll = WaitForCheckpointScroll();
        if (scroll.Kind != NetherCheckpointPopupWaitResultKind.Ready)
            return ToCheckpointWaitResult(scroll);

        NetherNativeActionResult select = SelectCheckpointReturnItems(action);
        if (select.Kind != NetherNativeActionResultKind.Started)
            return TerminalCheckpointFailure(select);
        if (!_checkpointFlow.SubmitReturnSelection())
        {
            return TerminalCheckpointFailure(
                NetherNativeActionResult.BindingUnavailable("invalid-native-checkpoint-return-sequence")
            );
        }
        return NetherNativeActionResult.Started("native-checkpoint-return-submitted");
    }

    private NetherNativeActionResult PollCheckpointTerminalTask()
    {
        if (_checkpointChildTask != null)
        {
            NetherNativeActionResult child = PollResultTask(_checkpointChildTask);
            if (child.Kind == NetherNativeActionResultKind.Started)
                return child;
            _checkpointChildTask = null;
            if (child.Kind != NetherNativeActionResultKind.Completed)
                return TerminalCheckpointFailure(child);
        }

        NetherNativeActionResult parent = PollCheckpointParent();
        if (parent.Kind == NetherNativeActionResultKind.Started)
        {
            NetherNativeActionResult wait = _checkpointTerminalTaskWait.AwaitRegistration("checkpoint-parent-terminal");
            return wait.Kind == NetherNativeActionResultKind.Started
                ? wait
                : TerminalCheckpointFailure(wait);
        }
        _checkpointTerminalTaskWait.Clear();
        if (parent.Kind != NetherNativeActionResultKind.Completed)
            return TerminalCheckpointFailure(parent);

        CompleteCheckpointNativeFlow();
        return NetherNativeActionResult.Completed("checkpoint-native-flow-completed");
    }

    /// <summary>
    /// The popup wait coordinator's only parent capability.  This reads the exact task captured
    /// from HandleStartEventByStatusAsync; it cannot invoke a checkpoint callback or endpoint.
    /// </summary>
    public NetherNativeActionResult PollCheckpointParent()
    {
        lock (_gate)
            return PollCheckpointParentTask();
    }

    private NetherNativeActionResult PollCheckpointParentTask()
    {
        if (_checkpointStartStatusParentSource == CheckpointStartStatusParentSource.Recovered)
        {
            if (_checkpointStartStatusController == null
                || !_startStatusParentCapture.TryGetParentObservation(
                    _checkpointStartStatusController,
                    out NetherStartStatusParentObservation observation
                ))
            {
                return NetherNativeActionResult.BindingUnavailable(
                    "recovered-checkpoint-parent-owner-lost"
                );
            }

            observation = ResolveCheckpointStartStatusObservation(observation);
            return observation.State switch
            {
                NetherStartStatusParentState.Completed =>
                    NetherNativeActionResult.Completed(observation.Detail),
                NetherStartStatusParentState.Faulted =>
                    NetherNativeActionResult.UnknownOutcome(observation.Detail),
                _ => NetherNativeActionResult.Started(observation.Detail),
            };
        }
        if (_checkpointStartStatusParentSource
            == CheckpointStartStatusParentSource.InitiatedGenerated)
        {
            if (_checkpointStartStatusController == null
                || _checkpointOwnerGeneration <= 0
                || !_checkpointStartStatusParentCapture.IsActiveFor(
                    _checkpointStartStatusController,
                    _checkpointOwnerGeneration
                ))
            {
                return NetherNativeActionResult.BindingUnavailable(
                    "initiated-checkpoint-parent-owner-lost"
                );
            }
            if (!_checkpointStartStatusParentCapture.TryGetParentObservation(
                    _checkpointStartStatusController,
                    _checkpointOwnerGeneration,
                    out NetherStartStatusParentObservation observation
                ))
            {
                return _checkpointParentTaskWait.AwaitRegistration(
                    "checkpoint-generated-parent"
                );
            }

            observation = ResolveCheckpointStartStatusObservation(observation);
            return observation.State switch
            {
                NetherStartStatusParentState.Completed =>
                    NetherNativeActionResult.Completed(observation.Detail),
                NetherStartStatusParentState.Faulted =>
                    NetherNativeActionResult.UnknownOutcome(observation.Detail),
                _ => NetherNativeActionResult.Started(observation.Detail),
            };
        }
        if (_checkpointParentTask == null)
            return _checkpointParentTaskWait.AwaitRegistration("checkpoint-parent");
        return PollResultTask(_checkpointParentTask);
    }

    private NetherStartStatusParentObservation ResolveCheckpointStartStatusObservation(
        NetherStartStatusParentObservation observation
    ) => _pendingCheckpointAction?.Kind == NetherActionKind.FinishAtCheckpoint
        ? NetherCheckpointStartStatusParentCapture.ResolveFinishObservation(
            observation,
            _checkpointStartStatusOwnerTerminated
        )
        : observation;

    private NetherCheckpointPopupWaitResult WaitForCheckpointPopup(
        NetherCheckpointPopupKind kind,
        PopupRegistration? registration
    )
    {
        NetherCheckpointPopupObservation? observation = registration is PopupRegistration current
            ? new NetherCheckpointPopupObservation(
                kind,
                current.OwnerAction,
                current.OwnerGeneration,
                current.Sequence,
                current.IsLive
                    && current.RuntimeGeneration > 0
                    && current.RuntimeGeneration == _runtimeGeneration
            )
            : null;
        return _checkpointPopupWait.WaitFor(kind, observation);
    }

    private NetherCheckpointPopupWaitResult WaitForCheckpointScroll()
    {
        TryBindReturnScrollFromCurrentPopupCore("checkpoint-poll");
        NetherCheckpointPopupObservation? observation = _returnScrollController is CheckpointControllerRegistration current
            ? new NetherCheckpointPopupObservation(
                NetherCheckpointPopupKind.ReturnScroll,
                current.OwnerAction,
                current.OwnerGeneration,
                current.Sequence,
                current.IsLive
                    && current.RuntimeGeneration > 0
                    && current.RuntimeGeneration == _runtimeGeneration
            )
            : null;
        return _checkpointPopupWait.WaitFor(NetherCheckpointPopupKind.ReturnScroll, observation);
    }

    private NetherNativeActionResult ToCheckpointWaitResult(NetherCheckpointPopupWaitResult wait)
    {
        NetherNativeActionResult native = wait.Kind switch
        {
            NetherCheckpointPopupWaitResultKind.Waiting => NetherNativeActionResult.Started(wait.Detail),
            NetherCheckpointPopupWaitResultKind.ParentCanceled => NetherNativeActionResult.UnknownOutcome(wait.Detail),
            NetherCheckpointPopupWaitResultKind.ParentFaulted => NetherNativeActionResult.UnknownOutcome(wait.Detail),
            NetherCheckpointPopupWaitResultKind.ParentCompletedEarly => NetherNativeActionResult.BindingUnavailable(wait.Detail),
            NetherCheckpointPopupWaitResultKind.Stale => NetherNativeActionResult.BindingUnavailable(wait.Detail),
            _ => NetherNativeActionResult.BindingUnavailable(wait.Detail),
        };
        return native.Kind == NetherNativeActionResultKind.Started
            ? native
            : TerminalCheckpointFailure(native);
    }

    private bool IsCurrentCheckpointPopup(PopupRegistration registration, NetherCheckpointPopupKind kind) =>
        registration.IsLive
        && registration.RuntimeGeneration > 0
        && registration.RuntimeGeneration == _runtimeGeneration
        && registration.OwnerAction == _pendingCheckpointAction?.Kind
        && registration.OwnerGeneration == _checkpointOwnerGeneration
        && registration.Sequence > _checkpointMinimumSequence
        && kind is NetherCheckpointPopupKind.Continue
            or NetherCheckpointPopupKind.Skip
            or NetherCheckpointPopupKind.Boost
            or NetherCheckpointPopupKind.Return
            or NetherCheckpointPopupKind.ReturnConfirm;

    private NetherNativeActionResult TerminalCheckpointFailure(NetherNativeActionResult result)
    {
        if (_pendingCheckpointAction?.Kind == NetherActionKind.Continue
            && _continueSceneTransition.TryObserveExpectedTerminalNativeParentAfterOwnerTransition(result))
        {
            // RO current-client ISIL: HandleGameClearedIfNeededAsync calls ChangeScene, then
            // WaitWhile(..., oldController.GetCancellationTokenOnDestroy()).  Preserve the exact
            // Continue transition lease instead of clearing it when that expected destroy-token
            // cancellation or exact source-less pooled-parent fault reaches the generated
            // HandleStartEventByStatusAsync parent.
            CompleteCheckpointNativeFlow();
            return NetherNativeActionResult.Completed(
                "checkpoint-native-flow-terminal-after-owner-transition:" + result.Detail
            );
        }

        ClearCheckpointNativeFlow();
        return result;
    }

    private void CompleteCheckpointNativeFlow()
    {
        _continueSceneTransition.ObserveNativeParentCompleted();
        _pendingCheckpointAction = null;
        _checkpointFlow.Complete();
        _checkpointPopupWait.Reset();
        _checkpointParentTask = null;
        _checkpointChildTask = null;
        _checkpointParentTaskWait.Clear();
        _checkpointSkipDecisionWait.Clear();
        _checkpointSkipPopupPolicy.Reset();
        _checkpointTerminalTaskWait.Clear();
        _checkpointOwnerGeneration = 0;
        _checkpointMinimumSequence = 0;
        ResetCheckpointStartStatusParent();
        _checkpointDiagnosticGate.Reset();
    }

    private void ClearCheckpointNativeFlow()
    {
        _pendingCheckpointAction = null;
        _continueSceneTransition.Reset();
        _checkpointFlow.Clear();
        _checkpointPopupWait.Reset();
        _checkpointParentTask = null;
        _checkpointChildTask = null;
        _checkpointParentTaskWait.Clear();
        _checkpointSkipDecisionWait.Clear();
        _checkpointSkipPopupPolicy.Reset();
        _checkpointTerminalTaskWait.Clear();
        _checkpointOwnerGeneration = 0;
        _checkpointMinimumSequence = 0;
        _continuePopup = null;
        _skipPopup = null;
        _boostPopup = null;
        _returnConfirmPopup = null;
        _returnPopup = null;
        _returnScrollController = null;
        ResetCheckpointStartStatusParent();
        _checkpointDiagnosticGate.Reset();
    }

    private void ResetCheckpointStartStatusParent()
    {
        if (_checkpointStartStatusParentSource == CheckpointStartStatusParentSource.Recovered)
            _startStatusParentCapture.Clear();
        _checkpointStartStatusParentCapture.Clear();
        _checkpointStartStatusParentSource = CheckpointStartStatusParentSource.None;
        _checkpointStartStatusController = null;
        _checkpointStartStatusOwnerTerminated = false;
        _recoveredCheckpointHandoffPrepared = false;
    }

    private void RegisterCheckpointParentTask(object? task)
    {
        if (task == null)
            return;
        lock (_gate)
        {
            if (_pendingCheckpointAction == null)
                return;
            if (_checkpointStartStatusParentSource
                == CheckpointStartStatusParentSource.InitiatedGenerated)
            {
                return;
            }
            _checkpointParentTask = task;
            _checkpointParentTaskWait.ObserveRegistration();
            _checkpointTerminalTaskWait.ObserveRegistration();
        }
    }

    private void RegisterCheckpointChildTask(object? task)
    {
        if (task == null)
            return;
        lock (_gate)
        {
            if (_pendingCheckpointAction == null)
                return;
            _checkpointChildTask = task;
        }
    }

    private static NetherRuntimePopupResult TryMapEventPopup(
        PopupRegistration registration,
        NetherRuntimePopupKind kind,
        int rawFloorType,
        object? floorSelectionController,
        NetherRuntimeNativeEventPopupCaptureFactory? nativeCaptureFactory,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider,
        NetherSnapshotFingerprint? authoritativeSnapshotFingerprint
    )
    {
        if (nativeCaptureFactory == null)
            return TryMapEventPopup(
                registration,
                kind,
                rawFloorType,
                floorSelectionController,
                typedSemanticProvider
            );

        NetherRuntimeNativeEventPopupCapture? capture;
        try
        {
            capture = nativeCaptureFactory(registration.Controller, kind);
        }
        catch (Exception ex)
        {
            return NetherRuntimePopupResult.Failure(
                "managed-event-popup-capture-exception:" + ex.GetType().Name
            );
        }
        if (capture == null)
            return NetherRuntimePopupResult.Failure("managed-event-popup-capture-unavailable");
        if (authoritativeSnapshotFingerprint is not NetherSnapshotFingerprint currentFingerprint
            || capture.SnapshotFingerprint is not NetherSnapshotFingerprint captureFingerprint
            || captureFingerprint != currentFingerprint)
        {
            return NetherRuntimePopupResult.Failure("stale-managed-event-popup-capture");
        }
        return TryMapEventPopup(capture, kind, rawFloorType, typedSemanticProvider);
    }

    /// <summary>
    /// Pure managed popup mapper used by an adapter that copied the native fields before entering
    /// the bridge. It deliberately keeps raw battle type/rarity as diagnostics only; the semantic
    /// tier lookup is the same duplicate/conflict-safe provider seam used by visible evidence.
    /// </summary>
    private static NetherRuntimePopupResult TryMapEventPopup(
        NetherRuntimeNativeEventPopupCapture capture,
        NetherRuntimePopupKind kind,
        int rawFloorType,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider
    )
    {
        if (kind == NetherRuntimePopupKind.Event
            && capture.TargetCharacterId <= 0)
        {
            return NetherRuntimePopupResult.Failure("missing-managed-event-target-character-id");
        }
        if (capture.EventId <= 0
            || capture.DeclaredPartIds == null
            || capture.Parts == null
            || capture.Battles == null
            || capture.Items == null)
        {
            return NetherRuntimePopupResult.Failure("invalid-managed-event-popup-capture");
        }
        if (!TryValidateManagedEventPartShape(
                capture.DeclaredPartIds,
                out string partShapeError
            ))
        {
            return NetherRuntimePopupResult.Failure(partShapeError);
        }

        Dictionary<long, NetherRuntimeNativeEventPart> partById = BuildRuntimeRows(
            capture.Parts,
            part => part.Id,
            out HashSet<long> ambiguousPartIds
        );
        Dictionary<long, NetherRuntimeNativeBattle> battleByMapFloorId = BuildRuntimeRows(
            capture.Battles,
            battle => battle.MapFloorId,
            out HashSet<long> ambiguousBattleMapFloorIds
        );
        Dictionary<long, NetherRuntimeNativeItem> itemById = BuildRuntimeRows(
            capture.Items,
            item => item.Id,
            out HashSet<long> ambiguousItemIds
        );
        NetherStrategySemanticTierLookup semanticTiers =
            NetherStrategySemanticTierLookup.Create(typedSemanticProvider);

        var options = new List<NetherEventOption>();
        bool foundEmptyPart = false;
        var seenDeclared = new HashSet<long>();
        for (int index = 0; index < capture.DeclaredPartIds.Count; index++)
        {
            long partId = capture.DeclaredPartIds[index];
            if (partId == 0)
            {
                foundEmptyPart = true;
                continue;
            }
            string? referenceError = partId < 0
                ? "invalid-managed-event-part-reference"
                : foundEmptyPart
                    ? "noncontiguous-managed-event-part-reference"
                    : !seenDeclared.Add(partId)
                        ? "duplicate-managed-event-part-reference:" + partId
                        : ambiguousPartIds.Contains(partId)
                            ? "duplicate-managed-event-part-row:" + partId
                            : null;
            if (referenceError != null || !partById.TryGetValue(partId, out NetherRuntimeNativeEventPart? part))
            {
                options.Add(RuntimeUnknownEventOption(
                    capture.EventId,
                    Math.Max(0, partId),
                    index + 1,
                    referenceError ?? "missing-managed-event-part-row:" + partId
                ));
                continue;
            }

            bool mapped = TryMapManagedEventPart(
                part,
                itemById,
                ambiguousItemIds,
                battleByMapFloorId,
                ambiguousBattleMapFloorIds,
                semanticTiers,
                out IReadOnlyList<NetherEffect>? effects,
                out string detail
            );
            options.Add(RuntimeEventOption(
                capture.EventId,
                part.Id,
                index + 1,
                effects,
                mapped,
                detail
            ));
        }
        if (options.Count == 0)
            return NetherRuntimePopupResult.Failure("empty-managed-event-part-array");

        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = kind,
            TargetCharacterId = capture.TargetCharacterId,
            FloorId = capture.FloorId,
            NodeId = capture.NodeId,
            RawFloorType = rawFloorType,
            Options = options,
        });
    }

    private static bool TryValidateManagedEventPartShape(
        IReadOnlyList<long> declaredPartIds,
        out string detail
    )
    {
        detail = string.Empty;
        if (declaredPartIds == null || declaredPartIds.Count != 4)
        {
            detail = "invalid-managed-event-part-shape:expected-four-slots";
            return false;
        }

        bool foundTrailingSentinel = false;
        var seen = new HashSet<long>();
        foreach (long partId in declaredPartIds)
        {
            if (partId < 0)
            {
                detail = "invalid-managed-event-part-shape:negative-part-id";
                return false;
            }
            if (partId == 0)
            {
                foundTrailingSentinel = true;
                continue;
            }
            if (foundTrailingSentinel)
            {
                detail = "invalid-managed-event-part-shape:noncontiguous-sentinel";
                return false;
            }
            if (!seen.Add(partId))
            {
                detail = "invalid-managed-event-part-shape:duplicate-part-id:" + partId;
                return false;
            }
        }
        if (seen.Count == 0)
        {
            detail = "invalid-managed-event-part-shape:missing-part-id";
            return false;
        }
        return true;
    }

    private static bool TryMapManagedEventPart(
        NetherRuntimeNativeEventPart part,
        IReadOnlyDictionary<long, NetherRuntimeNativeItem> itemById,
        IReadOnlySet<long> ambiguousItemIds,
        IReadOnlyDictionary<long, NetherRuntimeNativeBattle> battleByMapFloorId,
        IReadOnlySet<long> ambiguousBattleMapFloorIds,
        NetherStrategySemanticTierLookup semanticTiers,
        out IReadOnlyList<NetherEffect>? effects,
        out string detail
    )
    {
        effects = null;
        detail = string.Empty;
        if (part == null || part.Id <= 0)
        {
            effects =
            [
                new NetherEffect(NetherEffectKind.Unknown, 0)
                {
                    Known = false,
                    ContentKnown = false,
                },
            ];
            detail = "invalid-managed-event-part";
            return false;
        }

        var mapped = new List<NetherEffect>();
        if (!TryMapManagedTargetEffect(
                part.TargetType1,
                part.SelectParameter1,
                battleByMapFloorId,
                ambiguousBattleMapFloorIds,
                semanticTiers,
                mapped,
                out detail
            )
            || !TryMapManagedTargetEffect(
                part.TargetType2,
                part.SelectParameter2,
                battleByMapFloorId,
                ambiguousBattleMapFloorIds,
                semanticTiers,
                mapped,
                out detail
            )
            || !TryMapManagedTargetEffect(
                part.TargetType3,
                part.SelectParameter3,
                battleByMapFloorId,
                ambiguousBattleMapFloorIds,
                semanticTiers,
                mapped,
                out detail
            ))
        {
            effects =
            [
                new NetherEffect(NetherEffectKind.Unknown, 0)
                {
                    Known = false,
                    ContentKnown = false,
                },
            ];
            return false;
        }

        try
        {
            mapped = new List<NetherEffect>(
                NetherEventNativeMapping.CoalesceAdditiveScalarEffects(mapped)
            );
        }
        catch (OverflowException)
        {
            detail = "managed-event-effect-overflow";
            return false;
        }

        if (part.ContentType != 0)
        {
            if (part.Amount < 0)
            {
                detail = "invalid-managed-event-content";
                return false;
            }
            NetherEffect? contentEffect = part.ContentType switch
            {
                30 or 31 when part.ContentId > 0
                    && !ambiguousItemIds.Contains(part.ContentId)
                    && itemById.TryGetValue(part.ContentId, out NetherRuntimeNativeItem? item)
                    && TryMapTypedEventReward(
                        item.Id,
                        semanticTiers,
                        out int typedItemType,
                        out NetherRewardRarity typedRarity
                    ) => new NetherEffect(NetherEffectKind.Item, part.Amount)
                {
                    ContentId = part.ContentId,
                    RewardEvidence = new NetherEventRewardEvidence(
                        part.ContentId,
                        item.Id,
                        typedItemType,
                        typedRarity,
                        part.Amount
                    ),
                },
                160 when NetherEventNativeMapping.IsCodeOfferContentId(part.ContentId) => new NetherEffect(NetherEffectKind.AbyssCodeOffer, part.Amount)
                {
                    ContentId = part.ContentId,
                },
                165 when NetherEventNativeMapping.IsValidResourceContentId(part.ContentId) => new NetherEffect(NetherEffectKind.NetherGoldGain, part.Amount)
                {
                    ContentId = part.ContentId,
                },
                166 when NetherEventNativeMapping.IsValidResourceContentId(part.ContentId) => new NetherEffect(NetherEffectKind.TreasureKeyGain, part.Amount)
                {
                    ContentId = part.ContentId,
                },
                _ => null,
            };
            if (contentEffect == null)
            {
                detail = "unsupported-managed-event-content-type:" + part.ContentType;
                return false;
            }
            mapped.Add(contentEffect);
        }

        if (mapped.Count == 0)
        {
            var partRow = new NetherFloorEventPartMasterRow(
                part.Id,
                part.TargetType1,
                part.SelectParameter1,
                part.TargetType2,
                part.SelectParameter2,
                part.TargetType3,
                part.SelectParameter3,
                part.ContentType,
                part.ContentId,
                part.Amount
            );
            if (NetherEventNativeMapping.IsZeroEffectPart(partRow))
            {
                effects = [new NetherEffect(NetherEffectKind.NoOp, 0)];
                return true;
            }
            detail = "invalid-managed-event-effect-count:0";
            return false;
        }
        if (mapped.Count > 4)
        {
            detail = "invalid-managed-event-effect-count:" + mapped.Count;
            return false;
        }
        effects = mapped;
        return true;
    }

    private static bool TryMapTypedEventReward(
        long itemId,
        NetherStrategySemanticTierLookup semanticTiers,
        out int itemType,
        out NetherRewardRarity rarity
    )
    {
        itemType = 0;
        rarity = NetherRewardRarity.NoEffect;
        if (!semanticTiers.TryGetCanonicalRewardEvidence(
                itemId,
                out NetherCanonicalRewardTier tier,
                out itemType,
                out rarity
            ))
            return false;
        return tier is NetherCanonicalRewardTier.GoldRankFive or NetherCanonicalRewardTier.RedRankFive;
    }

    private static NetherRuntimePopupResult TryMapEventPopup(
        PopupRegistration registration,
        NetherRuntimePopupKind kind,
        int rawFloorType,
        object? floorSelectionController,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider
    )
    {
        long targetCharacterId = 0;
        if (kind == NetherRuntimePopupKind.Event
            && (!TryReadInt(registration.Controller, "_mCharacterId", out targetCharacterId)
                || targetCharacterId <= 0))
        {
            return NetherRuntimePopupResult.Failure("missing-native-event-target-character-id");
        }
        if (!TryReadMember(registration.Controller, "_mNetherEventPartsArray", out object? rawParts) || rawParts == null)
            return NetherRuntimePopupResult.Failure("missing-native-event-part-array");

        MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
        MNetherFloorEvents? eventRow = null;
        long[] declaredPartIds = Array.Empty<long>();
        if (kind is NetherRuntimePopupKind.Event or NetherRuntimePopupKind.Recovery)
        {
            if (!TryReadMember(registration.Controller, "_mNetherEvents", out object? rawEvent)
                || rawEvent is not MNetherFloorEvents nativeEvent
                || nativeEvent.id <= 0)
            {
                return NetherRuntimePopupResult.Failure("missing-native-event-master-row");
            }
            eventRow = nativeEvent;
            declaredPartIds =
            [
                nativeEvent.m_nether_floor_event_part_id_1,
                nativeEvent.m_nether_floor_event_part_id_2,
                nativeEvent.m_nether_floor_event_part_id_3,
                nativeEvent.m_nether_floor_event_part_id_4,
            ];
        }
        else if (kind == NetherRuntimePopupKind.Treasure)
        {
            // NetherTreasurePopupController.InitializeView resolves MNetherFloorEvents via
            // NetherFloorMasterResolver.GetMNetherFloorEvents and retains only the 3 mapped parts.
            if (!TryResolveTreasureFloorEvent(floorSelectionController, masterDataStore, out MNetherFloorEvents? nativeEvent))
                return NetherRuntimePopupResult.Failure("missing-native-event-master-row");

            eventRow = nativeEvent;
            declaredPartIds =
            [
                nativeEvent!.m_nether_floor_event_part_id_1,
                nativeEvent.m_nether_floor_event_part_id_2,
                nativeEvent.m_nether_floor_event_part_id_3,
            ];
        }

        Dictionary<long, MItems> itemById = BuildRuntimeRows(
            masterDataStore?.GetCache<MItems>(),
            item => item.id,
            out HashSet<long> ambiguousItemIds
        );
        Dictionary<long, MNetherFloorBattles> battleByMapFloorId = BuildRuntimeRows(
            masterDataStore?.GetCache<MNetherFloorBattles>(),
            battle => battle.m_nether_map_floor_id,
            out HashSet<long> ambiguousBattleMapFloorIds
        );
        var rawById = new Dictionary<long, MNetherFloorEventParts>();
        var ambiguousPartIds = new HashSet<long>();
        foreach (object raw in Enumerate(rawParts))
        {
            if (raw is not MNetherFloorEventParts part || part == null || part.id <= 0)
                continue;
            if (ambiguousPartIds.Contains(part.id))
                continue;
            if (!rawById.TryAdd(part.id, part))
            {
                rawById.Remove(part.id);
                ambiguousPartIds.Add(part.id);
            }
        }

        var options = new List<NetherEventOption>();
        NetherStrategySemanticTierLookup semanticTiers =
            NetherStrategySemanticTierLookup.Create(typedSemanticProvider);
        if (kind is NetherRuntimePopupKind.Event
            or NetherRuntimePopupKind.Recovery
            or NetherRuntimePopupKind.Treasure)
        {
            bool foundEmptyPart = false;
            var seenDeclared = new HashSet<long>();
            for (int index = 0; index < declaredPartIds.Length; index++)
            {
                long partId = declaredPartIds[index];
                if (partId == 0)
                {
                    foundEmptyPart = true;
                    continue;
                }
                string? referenceError = partId < 0
                    ? "invalid-native-event-part-reference"
                    : foundEmptyPart
                        ? "noncontiguous-native-event-part-reference"
                        : !seenDeclared.Add(partId)
                            ? "duplicate-native-event-part-reference:" + partId
                            : ambiguousPartIds.Contains(partId)
                                ? "duplicate-native-event-part-row:" + partId
                                : null;
                if (referenceError != null || !rawById.TryGetValue(partId, out MNetherFloorEventParts? part))
                {
                    options.Add(RuntimeUnknownEventOption(
                        eventRow!.id,
                        Math.Max(0, partId),
                        index + 1,
                        referenceError ?? "missing-native-event-part-row:" + partId
                    ));
                    continue;
                }
                IReadOnlyList<NetherEffect>? effects;
                string detail;
                bool mapped = TryMapEventPart(
                    part,
                    itemById,
                    ambiguousItemIds,
                    battleByMapFloorId,
                    ambiguousBattleMapFloorIds,
                    semanticTiers,
                    out effects,
                    out detail
                );
                options.Add(RuntimeEventOption(
                    eventRow!.id,
                    part!.id,
                    index + 1,
                    effects,
                    mapped,
                    detail,
                    part.condition_type,
                    part.condition_parameter
                ));
            }
        }
        if (options.Count == 0)
            return NetherRuntimePopupResult.Failure("empty-native-event-part-array");

        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = kind,
            TargetCharacterId = targetCharacterId,
            RawFloorType = rawFloorType,
            Options = options,
        });
    }

    private static bool TryResolveTreasureFloorEvent(
        object? floorSelectionController,
        MasterDataStore? masterDataStore,
        out MNetherFloorEvents? nativeEvent
    )
    {
        nativeEvent = null;
        if (masterDataStore == null
            || floorSelectionController == null
            || !TryReadMember(floorSelectionController, "_netherModel", out object? netherModel)
            || netherModel == null
            || !TryReadMember(netherModel, "CurrentFloorModel", out object? currentFloor)
            || currentFloor == null
            || !TryReadInt(currentFloor, "MNetherMapFloorId", out long currentFloorMapId)
            || currentFloorMapId <= 0
            || !TryReadInt(currentFloor, "ExtendId", out long currentFloorExtendId))
        {
            return false;
        }

        try
        {
            nativeEvent = Project.Nether.NetherFloorMasterResolver.GetMNetherFloorEvents(
                masterDataStore,
                currentFloorMapId,
                currentFloorExtendId
            );
        }
        catch (Exception)
        {
            nativeEvent = null;
        }
        return nativeEvent != null && nativeEvent.id > 0;
    }

    private static NetherEventOption RuntimeUnknownEventOption(
        long eventId,
        long eventPartId,
        int optionNumber,
        string detail
    ) => RuntimeEventOption(
        eventId,
        eventPartId,
        optionNumber,
        effects: null,
        mapped: false,
        detail
    );

    private static NetherEventOption RuntimeEventOption(
        long eventId,
        long eventPartId,
        int optionNumber,
        IReadOnlyList<NetherEffect>? effects,
        bool mapped,
        string detail,
        int conditionType = 0,
        int conditionParameter = 0
    )
    {
        IReadOnlyList<NetherEffect> safeEffects = effects ??
        [
            new NetherEffect(NetherEffectKind.Unknown, 0)
            {
                Known = false,
                ContentKnown = false,
            },
        ];
        return new NetherEventOption(optionNumber, safeEffects)
        {
            EventId = eventId,
            EventPartId = eventPartId,
            RequiresExactBinding = eventId > 0,
            UnknownReason = mapped ? string.Empty : detail,
            ConditionType = conditionType,
            ConditionParameter = conditionParameter,
            BattleEvidence = safeEffects.Select(effect => effect.BattleEvidence).FirstOrDefault(value => value != null),
            RewardEvidence = safeEffects.Select(effect => effect.RewardEvidence).FirstOrDefault(value => value != null),
        };
    }

    private static bool TryMapEventPart(
        MNetherFloorEventParts part,
        IReadOnlyDictionary<long, MItems> itemById,
        IReadOnlySet<long> ambiguousItemIds,
        IReadOnlyDictionary<long, MNetherFloorBattles> battleByMapFloorId,
        IReadOnlySet<long> ambiguousBattleMapFloorIds,
        NetherStrategySemanticTierLookup semanticTiers,
        out IReadOnlyList<NetherEffect>? effects,
        out string detail
    )
    {
        effects = null;
        detail = string.Empty;
        if (part == null || part.id <= 0)
        {
            effects =
            [
                new NetherEffect(NetherEffectKind.Unknown, 0)
                {
                    Known = false,
                    ContentKnown = false,
                },
            ];
            detail = "invalid-event-part";
            return false;
        }

        var mapped = new List<NetherEffect>();
        if (!TryMapTargetEffect(part.target_type_1, part.select_parameter_1, battleByMapFloorId, ambiguousBattleMapFloorIds, semanticTiers, mapped, out detail)
            || !TryMapTargetEffect(part.target_type_2, part.select_parameter_2, battleByMapFloorId, ambiguousBattleMapFloorIds, semanticTiers, mapped, out detail)
            || !TryMapTargetEffect(part.target_type_3, part.select_parameter_3, battleByMapFloorId, ambiguousBattleMapFloorIds, semanticTiers, mapped, out detail))
        {
            effects =
            [
                new NetherEffect(NetherEffectKind.Unknown, 0)
                {
                    Known = false,
                    ContentKnown = false,
                },
            ];
            return false;
        }

        try
        {
            mapped = new List<NetherEffect>(
                NetherEventNativeMapping.CoalesceAdditiveScalarEffects(mapped)
            );
        }
        catch (OverflowException)
        {
            effects =
            [
                new NetherEffect(NetherEffectKind.Unknown, 0)
                {
                    Known = false,
                    ContentKnown = false,
                },
            ];
            detail = "event-effect-overflow";
            return false;
        }

        if (part.content_type != 0)
        {
            if (part.amount < 0 || part.amount > int.MaxValue)
            {
                detail = "invalid-event-content";
                return false;
            }
            NetherEffect? contentEffect = part.content_type switch
            {
                // Project.Master.ContentType.Item / NetherItem, confirmed from the packaged
                // ContentType enum.  Their actual master lookup remains in the native popup.
                30 or 31 when part.content_id > 0
                    && !ambiguousItemIds.Contains(part.content_id)
                    && itemById.TryGetValue(part.content_id, out MItems? item)
                    && TryMapTypedEventReward(
                        item.id,
                        semanticTiers,
                        out int typedItemType,
                        out NetherRewardRarity rarity
                    ) => new NetherEffect(NetherEffectKind.Item, (int)part.amount)
                {
                    ContentId = part.content_id,
                    RewardEvidence = new NetherEventRewardEvidence(
                        part.content_id,
                        item.id,
                        typedItemType,
                        rarity,
                        (int)part.amount
                    ),
                },
                160 when NetherEventNativeMapping.IsCodeOfferContentId(part.content_id) => new NetherEffect(NetherEffectKind.AbyssCodeOffer, (int)part.amount)
                {
                    ContentId = part.content_id,
                },
                165 when NetherEventNativeMapping.IsValidResourceContentId(part.content_id) => new NetherEffect(NetherEffectKind.NetherGoldGain, (int)part.amount)
                {
                    ContentId = part.content_id,
                },
                166 when NetherEventNativeMapping.IsValidResourceContentId(part.content_id) => new NetherEffect(NetherEffectKind.TreasureKeyGain, (int)part.amount)
                {
                    ContentId = part.content_id,
                },
                _ => null,
            };
            if (contentEffect == null)
            {
                effects =
                [
                    new NetherEffect(NetherEffectKind.Unknown, 0)
                    {
                        Known = false,
                        ContentKnown = false,
                    },
                ];
                detail = "unsupported-event-content-type:" + part.content_type;
                return false;
            }
            mapped.Add(contentEffect);
        }

        if (part.m_nether_floor_event_part_content_id > 0 && part.m_nether_floor_event_part_amount > 0)
        {
            mapped.Add(new NetherEffect(
                NetherEffectKind.OpaqueLotteryReward,
                part.m_nether_floor_event_part_amount
            )
            {
                ContentId = part.m_nether_floor_event_part_content_id,
            });
        }

        if (mapped.Count == 0)
        {
            var partRow = new NetherFloorEventPartMasterRow(
                part.id,
                part.target_type_1,
                part.select_parameter_1,
                part.target_type_2,
                part.select_parameter_2,
                part.target_type_3,
                part.select_parameter_3,
                part.content_type,
                part.content_id,
                part.amount
            )
            {
                ConditionType = part.condition_type,
                ConditionParameter = part.condition_parameter,
                SuccessEventPartId = part.success_event_part_id,
                FailureEventPartId = part.failure_event_part_id,
                LotteryContentId = part.m_nether_floor_event_part_content_id,
                LotteryAmount = part.m_nether_floor_event_part_amount,
            };
            if (NetherEventNativeMapping.IsZeroEffectPart(partRow))
            {
                effects = [new NetherEffect(NetherEffectKind.NoOp, 0)];
                return true;
            }
            detail = "invalid-event-effect-count:0";
            return false;
        }
        if (mapped.Count > 4)
        {
            detail = "invalid-event-effect-count:" + mapped.Count;
            return false;
        }
        effects = mapped;
        return true;
    }

    private NetherRuntimePopupResult MapCodeReplacePopup(PopupRegistration registration)
    {
        bool hasActiveOfferFlow;
        bool isCompletedOverflow;
        lock (_gate)
        {
            hasActiveOfferFlow = _codeSelectionFlow.SelectedCodeId > 0;
            isCompletedOverflow = registration.Sequence <= _completedStandaloneOverflowListSequence;
        }
        if (hasActiveOfferFlow)
        {
            return NetherRuntimePopupResult.NativeContinuation(
                new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeOffer },
                "owned-code-list-native-replacement-continuation"
            );
        }
        if (isCompletedOverflow)
            return NetherRuntimePopupResult.Failure("standalone-code-overflow-replace-already-completed");

        NetherNativeActionResult initialization;
        lock (_gate)
            initialization = PollCodeListInitializationTask(registration);
        if (initialization.Kind == NetherNativeActionResultKind.Started)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext
                {
                    Kind = NetherRuntimePopupKind.CodeOverflowReplace,
                    RuntimeGeneration = registration.RuntimeGeneration,
                    OwnerAction = registration.OwnerAction,
                    OwnerGeneration = registration.OwnerGeneration,
                    Sequence = registration.Sequence,
                },
                "code-list-initializing:" + initialization.Detail
            );
        }
        if (initialization.Kind != NetherNativeActionResultKind.Completed)
            return NetherRuntimePopupResult.Failure(initialization.Detail);

        bool canCancelReplace = TryReadMember(registration.Controller, "_canCancelReplace", out object? rawCanCancel)
            && rawCanCancel is bool cancelAllowed
            && cancelAllowed;
        if (canCancelReplace)
        {
            return NetherRuntimePopupResult.Failure(
                "standalone-cancelable-code-replace-popup-unsupported"
            );
        }
        if (!TryReadMember(registration.Controller, "_afterMNetherCodeId", out object? rawAfter)
            || rawAfter == null
            || !TryConvertInt64(rawAfter, out long afterCodeId)
            || afterCodeId <= 0)
        {
            return NetherRuntimePopupResult.Failure("missing-standalone-code-overflow-after-id");
        }

        HashSet<long> removable = CollectRemovableReplaceCodeIds(registration.Controller);
        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeOverflowReplace,
            OverflowAfterCodeId = afterCodeId,
            RemovableReplaceCodeIds = removable,
        });
    }

    private static NetherRuntimePopupResult TryMapShopPopup(
        PopupRegistration registration,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider,
        NetherRuntimeManagedShopPopupCaptureFactory? managedCaptureFactory,
        NetherSnapshotFingerprint? authoritativeSnapshotFingerprint,
        NetherRunKind runKind = NetherRunKind.Nether1
    )
    {
        if (managedCaptureFactory != null)
            return TryMapManagedShopPopup(
                registration,
                typedSemanticProvider,
                managedCaptureFactory,
                authoritativeSnapshotFingerprint,
                runKind
            );

        return TryMapNativeShopPopup(registration, typedSemanticProvider, runKind);
    }

    private static NetherRuntimePopupResult TryMapNativeShopPopup(
        PopupRegistration registration,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider,
        NetherRunKind runKind = NetherRunKind.Nether1
    )
    {
        if (!TryReadMember(registration.Controller, "_mNetherFloorShopContentsArray", out object? rawContents) || rawContents == null)
            return NetherRuntimePopupResult.Failure("missing-native-shop-content-array");

        if (!NetherRuntimeEnumerableReader.TryRead(
                rawContents,
                out List<object> rawValues,
                out string enumerationDetail
            ))
        {
            return NetherRuntimePopupResult.Failure(
                "native-shop-content-enumeration:" + enumerationDetail
            );
        }

        MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
        MItems[]? itemRows = masterDataStore?.GetCache<MItems>();
        var itemById = new Dictionary<long, NetherShopItemMaster>();
        if (itemRows != null)
        {
            foreach (MItems item in itemRows)
            {
                if (item == null || item.id <= 0)
                    continue;
                int rawItemType = item.type is >= int.MinValue and <= int.MaxValue
                    ? (int)item.type
                    : 0;
                NetherRewardRarity rawRarity = item.rarity is >= 0 and <= (int)NetherRewardRarity.UniqueWeapon
                    ? (NetherRewardRarity)item.rarity
                    : NetherRewardRarity.NoEffect;
                if (!itemById.TryAdd(
                        item.id,
                        new NetherShopItemMaster(
                            item.id,
                            rawItemType,
                            rawRarity
                        )
                    ))
                {
                    return NetherRuntimePopupResult.Failure(
                        "duplicate-native-shop-item-master:" + item.id
                    );
                }
            }
        }

        var rows = new List<NetherRawShopContent>(rawValues.Count);
        foreach (object rawContent in rawValues)
        {
            if (rawContent is not MNetherFloorShopContents content)
            {
                return NetherRuntimePopupResult.Failure(
                    "invalid-native-shop-content-type:"
                        + (rawContent.GetType().FullName ?? rawContent.GetType().Name)
                );
            }
            rows.Add(new NetherRawShopContent(
                content.id,
                content.content_type,
                content.content_id,
                checked((int)content.consume_amount),
                content.consume_content_type == 165,
                checked((int)content.amount)
            ));
        }

        NetherShopContentMapResult mapped = NetherShopContentMapper.Map(
            rows,
            itemById,
            typedSemanticProvider,
            runKind
        );
        if (!mapped.IsSuccess)
            return NetherRuntimePopupResult.Failure("native-shop-map:" + mapped.Detail);

        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Shop,
            ShopContents = mapped.Contents,
        });
    }

    private static NetherRuntimePopupResult TryMapManagedShopPopup(
        PopupRegistration registration,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider,
        NetherRuntimeManagedShopPopupCaptureFactory captureFactory,
        NetherSnapshotFingerprint? authoritativeSnapshotFingerprint,
        NetherRunKind runKind = NetherRunKind.Nether1
    )
    {
        NetherRuntimeManagedShopPopupCapture? capture;
        try
        {
            capture = captureFactory(registration.Controller);
        }
        catch (Exception ex)
        {
            return NetherRuntimePopupResult.Failure(
                "managed-shop-popup-capture-exception:" + ex.GetType().Name
            );
        }
        if (capture == null)
            return NetherRuntimePopupResult.Failure("managed-shop-popup-capture-unavailable");
        if (authoritativeSnapshotFingerprint is not NetherSnapshotFingerprint currentFingerprint
            || capture.SnapshotFingerprint is not NetherSnapshotFingerprint captureFingerprint
            || captureFingerprint != currentFingerprint)
        {
            return NetherRuntimePopupResult.Failure("stale-managed-shop-popup-capture");
        }
        if (capture.Contents == null || capture.Items == null)
            return NetherRuntimePopupResult.Failure("invalid-managed-shop-popup-capture");

        var itemById = new Dictionary<long, NetherShopItemMaster>();
        foreach (NetherShopItemMaster item in capture.Items)
        {
            if (item.ItemId <= 0 || !itemById.TryAdd(item.ItemId, item))
                return NetherRuntimePopupResult.Failure("duplicate-managed-shop-item-master:" + item.ItemId);
        }
        NetherShopContentMapResult mapped = NetherShopContentMapper.Map(
            capture.Contents,
            itemById,
            typedSemanticProvider,
            runKind
        );
        if (!mapped.IsSuccess)
            return NetherRuntimePopupResult.Failure("managed-shop-map:" + mapped.Detail);
        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.Shop,
            ShopContents = mapped.Contents,
        });
    }

    private static bool TryMapPristineReturnItems(
        object scroll,
        out IReadOnlyList<NetherRewardItem>? items,
        out string error
    )
    {
        items = null;
        if (!TryReadMember(scroll, "_contentModelList", out object? contentModels) || contentModels == null)
        {
            error = "missing-return-content-model-list";
            return false;
        }

        MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
        MItems[]? masterItems = masterDataStore?.GetCache<MItems>();
        if (masterItems == null || masterItems.Length == 0)
        {
            error = "missing-return-m-items-cache";
            return false;
        }
        var masterById = masterItems
            .Where(item => item != null && item.id > 0)
            .ToDictionary(item => item.id);
        if (masterById.Count == 0)
        {
            error = "empty-return-m-items-cache";
            return false;
        }

        var mapped = new List<NetherRewardItem>();
        foreach (object model in Enumerate(contentModels))
        {
            if (model is not ContentModel content || !TryReadContentItem(content, out long itemId, out int amount))
            {
                error = "invalid-pristine-return-content-model";
                return false;
            }
            if (!masterById.TryGetValue(itemId, out MItems? master))
            {
                error = "missing-return-m-item:" + itemId;
                return false;
            }
            if (!NetherEventNativeMapping.TryMapItemType(master.type, out int itemType)
                || master.rarity < 0)
            {
                error = "invalid-return-m-item:" + itemId;
                return false;
            }

            mapped.Add(new NetherRewardItem(itemId, amount)
            {
                HasMasterData = true,
                HasVerifiedDropRarity = true,
                ItemType = itemType,
                DropRarity = ToRewardRarity((int)content.ContentRarity),
                MasterRarity = master.rarity,
            });
        }
        if (mapped.Count == 0)
        {
            error = "empty-pristine-return-content-model-list";
            return false;
        }

        items = mapped;
        error = string.Empty;
        return true;
    }

}
