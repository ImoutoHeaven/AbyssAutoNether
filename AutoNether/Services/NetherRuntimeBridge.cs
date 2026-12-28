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
/// The runtime boundary for F12.  No member in this interface issues a Nether endpoint
/// directly.  Mutating operations invoke an already registered game controller callback,
/// and report an exact binding failure when that callback is not available.
/// </summary>
internal interface INetherRuntimeBridge : INetherRuntimeParentDriver, INetherReadOnlyReconcileDriver,
    INetherBattleIngressDriver, INetherBattleSettlementDriver, INetherBattleProjectionSnapshotDriver,
    INetherContinueSceneDriver, INetherBattleResultCodeDriver, INetherRecoveredCodeOfferDriver
{
    bool HasRegisteredFloorSelection { get; }

    bool HasObservedNetherBattleResult { get; }

    void ExpectBattleStart();

    bool IsBattleActive { get; }

    bool IsResultObserved { get; }

    NetherRuntimeSnapshotResult TryCaptureSnapshot();

    /// <summary>Commits exact route-owned procurement state to the durable producer.</summary>
    void CommitRouteOwnedEventProcurementCommitments(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    );

    /// <summary>Commits exact procurement state together with its selected route identity.</summary>
    void CommitRouteOwnedEventProcurementCommitments(
        NetherRouteBranchIdentity identity,
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    );

    /// <summary>Starts a new route planning epoch and retires the prior branch proof.</summary>
    void BeginRouteReplan(NetherSnapshotFingerprint snapshotFingerprint);

    /// <summary>Invalidates route-owned proof when an authoritative snapshot changes.</summary>
    void ObserveAuthoritativeRouteSnapshot(NetherSnapshotFingerprint snapshotFingerprint);

    /// <summary>Copies route-owned procurement commitments for the next pre-entry capture.</summary>
    IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>
        CaptureRouteOwnedEventProcurementCommitments();

    /// <summary>Binds the exact route-owned procurement commitments to the next capture.</summary>
    void BindEventProcurementCommitments(
        IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>? commitments
    );

    /// <summary>Binds selected-horizon Recovery branch proofs for the next production capture.</summary>
    void BindRecoveryBranchSafetyProofs(
        IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence>? proofs
    );

    /// <summary>Binds the exact selected-branch rank-five procurement decision.</summary>
    void BindRankFiveKeyProcurement(
        NetherRankFiveKeyProcurementDecision? decision
    );

    /// <summary>
    /// Copies one immutable strategy package from the same current FloorSelection owner and
    /// authoritative snapshot. Missing optional mechanics stay component-local unknowns.
    /// </summary>
    NetherRuntimeStrategyEvidenceResult TryCaptureStrategyEvidence(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    );

    /// <summary>Read-only master/HP/code inputs for the production combat route gate.</summary>
    NetherRuntimeRouteSafetyData TryCaptureRouteSafety(IReadOnlyList<NetherFloorNode> floors);
    NetherRuntimeRouteSafetyData TryCaptureRouteSafety(NetherSnapshot snapshot);

    /// <summary>
    /// Copies every current interactive FloorSelection model into a complete fail-closed
    /// pre-entry proof.  This is read-only and must never cause a controller callback/API call.
    /// </summary>
    NetherRuntimeInteractivePreEntryInputsResult TryCaptureInteractivePreEntryInputs(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    );

    NetherRuntimePopupResult TryGetActivePopup();

    /// <summary>Begins the owner identity before the reflected floor-click parent task starts.</summary>
    bool BeginFloorParent(NetherPlannedAction action, long generation);

    /// <summary>Drives exactly one popup registered by the current floor-click parent.</summary>
    NetherNativeActionResult InvokeOwnedPopup(
        NetherPlannedAction parent,
        NetherRuntimePopupContext popup,
        NetherPlannedAction action
    );

    void TerminateFloorParent();

    NetherNativeActionResult Reconcile();

    NetherNativeActionResult Invoke(NetherPlannedAction action);

    NetherNativeActionResult PollNativeFlow();

    /// <summary>
    /// Starts local observation of a Continue scene handoff before invoking the native parent.
    /// This carries no server request and fails when there is no exact current FloorSelection
    /// owner/generation to bind.
    /// </summary>
    bool TryBeginContinueSceneHandoff(out long ownerGeneration);

    /// <summary>
    /// Reads only the current live NetherDataStore/master cache and never invokes a native
    /// Continue callback.  A pause result must prevent the parent from being started.
    /// </summary>
    NetherCheckpointReturnPreflightDecision PreflightContinueReturn(NetherPlannedAction action);

    NetherNativeActionResult SelectReturnItems(IReadOnlyList<NetherRewardItem> items);

    bool TryConsumeResultSuccess();

    NetherNativeActionResult PollResultFlow();

    NetherBattleResultContinuationStep PollBattleResultContinuation(bool allowInvoke);

    void ClearRegistrations();
}

/// <summary>
/// Optional production initialization seam for an authoritative semantic provider. Runtime
/// doubles need not implement it; the shipped RuntimeBridge singleton does, and the controller
/// binds the factory before the first live pre-entry capture.
/// </summary>
internal interface INetherTypedSemanticProviderRegistration
{
    void RegisterTypedSemanticProviderFactory(
        NetherRuntimeTypedSemanticProviderFactory? factory
    );
}

/// <summary>
/// Reflection-only bindings for the versioned IL2CPP game surface.  The bridge has no
/// fallback to NetherApiDataStore: exact name, arity, parameter type and return type are
/// selected before an action is invoked.  This keeps a patched client from turning an
/// unknown build into a raw-request automation client.
/// </summary>
internal sealed class NetherRuntimeBridge : NetherOwnedPopupStageBridgeAdapter, INetherRuntimeBridge, INetherTypedSemanticProviderRegistration, INetherCheckpointPopupWaitDriver, INetherOwnedPopupNativeStagePort
{
    private const string UniTaskTypeName = "Cysharp.Threading.Tasks.UniTask";
    private const string UnitTypeName = "UniRx.Unit";
    private const string NetherUtilityTypeName = "Project.Nether.NetherUtility";
    private const string NetherPartyModelTypeName = "Project.Nether.NetherPartyModel";

    private const string FloorSelectionSceneTypeName = "Project.Nether.FloorSelection.SubScene";
    private const string FloorSelectionTypeName = "Project.Nether.FloorSelection.SubViewController";
    private const string EventPopupControllerTypeName = "Project.Nether.NetherEventPopup.NetherEventPopupController";
    private const string RecoverPopupControllerTypeName = "Project.Nether.NetherRecoverPopup.NetherRecoverPopupController";
    private const string TreasurePopupControllerTypeName = "Project.Nether.NetherTreasurePopup.NetherTreasurePopupController";
    private const string ShopPopupControllerTypeName = "Project.Nether.NetherShopPopup.NetherShopPopupController";
    private const string ShopConfirmPopupControllerTypeName =
        "Project.Nether.NetherShopConfirmPopup.NetherShopConfirmPopupController";
    private const string CodeSelectPopupControllerTypeName = "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupController";
    private const string CodeReceivedPopupControllerTypeName =
        "Project.Nether.AbyssCodeReceivedPopup.AbyssCodeReceivedPopupController";
    private const string CodeLevelUpPopupControllerTypeName =
        "Project.Nether.AbyssCodeLevelUpPopup.AbyssCodeLevelUpPopupController";
    private const string CodeListPopupControllerTypeName = "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupController";
    private const string CodeReplacementConfirmPopupControllerTypeName =
        "Project.Nether.AbyssCodeReplacePopup.AbyssCodeReplacePopupController";
    private const string CodeReplacementCompletePopupControllerTypeName =
        "Project.Nether.AbyssCodeReplaceCompletePopup.AbyssCodeReplaceCompletePopupController";
    private const string CodeTransformConfirmPopupControllerTypeName =
        "Project.Nether.AbyssCodeChangePopup.AbyssCodeChangePopupController";
    private const string CodeTransformCompletePopupControllerTypeName =
        "Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopupController";
    private const string ReturnPopupControllerTypeName = "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnItemSelectionPopupController";
    private const string ReturnScrollControllerTypeName = "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnableItemScrollViewController";
    private const string ContinuePopupControllerTypeName = "Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopupController";
    private const string SkipPopupControllerTypeName = NetherCheckpointContinueNativeBinding.SkipControllerTypeName;
    private const string BoostPopupControllerTypeName = "Project.Nether.NetherBoostConfirmPopup.NetherBoostConfirmPopupController";
    private const string ReturnConfirmPopupControllerTypeName =
        NetherCheckpointContinueNativeBinding.ReturnConfirmControllerTypeName;
    private const string ContentAcquiredPopupControllerTypeName =
        "Project.Nether.NetherContentAcquiredPopup.NetherContentAcquiredPopupController";
    private const string ErosionPointNotificationPopupControllerTypeName =
        "Project.Nether.ErosionPointNotificationPopupController";
    private const string ErosionCautionPopupControllerTypeName =
        "Project.Nether.NetherErosionCautionPopupController";
    private const string FloorEventHintPopupControllerTypeName =
        "Project.Nether.NetherFloorEventHintBox.NetherFloorEventHintBoxPopupController";
    private static readonly NetherReturnItemPolicy ReturnItemPolicy = new();
    private static readonly NetherCheckpointReturnPreflight CheckpointReturnPreflight = new();
    private static readonly NetherFloorMasterBoundsMapper FloorMasterBoundsMapper = new();
    private static readonly NetherRuntimeActivePartyHpExtractor ActivePartyHpExtractor = new();
    private static readonly NetherRuntimeActiveCodeErosionExtractor ActiveCodeErosionExtractor = new();
    private static readonly NetherRuntimeInteractivePreEntryInputCapture InteractivePreEntryInputCapture = new();
    private readonly NetherResultSceneCoordinator _resultScene = new();
    private readonly NetherBattleResultContinuationFlow _battleResultContinuation = new();
    private readonly NetherTransitionSnapshotCache _transitionSnapshotCache = new();
    private readonly NetherNativeWaitGate _battleResultSnapshotWait = new(maximumMissingPolls: 600);
    private readonly NetherPopupReadinessGate _battleResultPopupReadiness = new(maximumPendingPolls: 600);
    private readonly NetherNativeWaitGate _codeSelectionTaskWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeReplacementPopupWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeReplacementTabActivationWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeReplacementConfirmPopupWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeReplacementConfirmViewWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeReplacementCompletePopupWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeReplacementCompleteViewWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeListInitializationTaskWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeKeepCancelTaskWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _codeTransformTaskWait = new(maximumMissingPolls: 600);
    private const string NetherApiServiceTypeName = "Project.Ingame.Exploration.NetherAPIService";
    private const string ResultControllerTypeName = "Project.NetherTop.Result.SubViewController";
    private const string BottomRightViewTypeName = "Project.Ingame.BottomRightView";
    private const string PopupBaseTypeName = "Project.PopupBase";
    private const string MonoBehaviourWithUniTaskTypeName = "Absf.MonoBehaviourWithUniTask";

    private readonly object _gate = new();
    private NetherRuntimeTypedSemanticProviderFactory? _typedSemanticProviderFactory;
    private NetherRuntimeNativeEventPopupCaptureFactory? _nativeEventPopupCaptureFactory;
    private NetherRuntimeManagedShopPopupCaptureFactory? _managedShopPopupCaptureFactory;
    private readonly NetherPopupOwnershipRegistry _popupOwnership = new();
    private readonly NetherFloorEventSequenceTaskFlow _floorEventSequenceTaskFlow =
        new(maximumMissingPolls: 600);
    private readonly NetherRecoveredFloorEventTaskLease _recoveredFloorEventTaskLease = new();
    private readonly NetherFloorEventSequenceTaskFlow _recoveredFloorEventSequenceTaskFlow =
        new(maximumMissingPolls: 600);
    [ThreadStatic]
    private static Stack<FloorEventSequenceMoveNextFrame>? _floorEventSequenceMoveNextStack;
    private readonly NetherContentAcquiredConfirmLease _contentAcquiredConfirmLease = new();
    private readonly NetherContentAcquiredConfirmLease _erosionPointNotificationConfirmLease = new();
    private readonly NetherContentAcquiredConfirmLease _erosionCautionConfirmLease = new();
    private readonly NetherContentAcquiredConfirmLease _standaloneCodeAckConfirmLease = new();
    private readonly NetherContentAcquiredConfirmLease _floorEventHintConfirmLease = new();
    private readonly NetherTreasureConfirmLease _treasureConfirmLease = new();
    private readonly NetherNativeWaitGate _treasureConfirmTapWait = new(maximumMissingPolls: 600);
    private readonly NetherCodeReceivedConfirmLease _codeReceivedConfirmLease = new();
    private readonly NetherCodeListInitializationTaskEvidence _codeListInitializationEvidence = new();
    private readonly NetherCodeListSelectionTransaction _codeReplacementSelectionTransaction = new();
    private readonly NetherNativeWaitGate _battleStartTaskWait = new(maximumMissingPolls: 600);
    private readonly NetherStartStatusParentCapture _startStatusParentCapture = new();
    private readonly NetherCheckpointStartStatusParentCapture _checkpointStartStatusParentCapture = new();
    private readonly NetherDiagnosticTransitionGate _recoveredCodeDiagnosticGate = new();
    private readonly NetherDiagnosticTransitionGate _battleResultCodeDiagnosticGate = new();
    private readonly NetherDiagnosticTransitionGate _checkpointDiagnosticGate = new();
    private readonly NetherDiagnosticTransitionGate _codeMasterAuditDiagnosticGate = new();
    private readonly NetherContinueSceneTransitionEvidence _continueSceneTransition = new();
    private bool _recoveredCheckpointHandoffPrepared;
    private CheckpointStartStatusParentSource _checkpointStartStatusParentSource;
    private object? _checkpointStartStatusController;
    private bool _checkpointStartStatusOwnerTerminated;
    private object? _floorSelectionController;
    // Stored as raw int so constructing NetherRuntimeBridge in managed tests does not eagerly load Project.dll.
    private int _lastObservedNetherType;
    private NetherStrategyEvidencePackage? _latestStrategyEvidencePackage;
    private NetherRuntimeInteractivePreEntryInputsResult? _latestInteractivePreEntryInputs;
    private NetherAutoClimbSettings? _latestStrategySettings;
    private NetherActiveCodeErosionProjection? _latestRouteActiveCodeErosionProjection;
    private NetherSnapshotFingerprint? _latestRouteActiveCodeErosionFingerprint;
    // Keyed by native IL2CPP array pointer + length so repeated GetCache<T>() wrapper calls hit cache
    // while constructing NetherRuntimeBridge in managed tests never eagerly loads Project.dll.
    private IntPtr _cachedNativeCodeMaxLevelRowsPointer;
    private int _cachedNativeCodeMaxLevelRowsCount;
    private readonly Dictionary<long, int> _cachedNativeCodeMaxLevels = new();
    private IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> _committedEventProcurementByOption =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    private IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> _pendingEventProcurementByOption =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    private IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> _pendingRecoveryBranchSafetyByPartId =
        new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
    private bool _requireCompleteRecoveryBranchSafety;
    private NetherRankFiveKeyProcurementDecision? _pendingRankFiveKeyProcurement;
    private readonly NetherRouteOwnedEventProcurementProducer _routeOwnedEventProcurementProducer = new();
    private NetherSnapshotFingerprint? _authoritativeRouteSnapshotFingerprint;
    private long _runtimeGeneration;
    private long _sceneObservedRuntimeGeneration;
    private long _sceneEnteredRuntimeGeneration;
    private long _startStatusCodeGeneration;
    private long _recoveredCodeObservedSequence;
    private object? _battleResultViewController;
    private long _battleResultCodeGeneration;
    private long _battleResultCodeObservedSequence;
    private bool _battleResultCharactersRequired;
    private NetherPlannedAction? _floorParentAction;
    private long _floorParentGeneration;
    private PopupRegistration? _eventPopup;
    private PopupRegistration? _recoverPopup;
    private PopupRegistration? _treasurePopup;
    private PopupRegistration? _shopPopup;
    private PopupRegistration? _shopConfirmPopup;
    private long _shopConfirmParentSequence;
    private PopupRegistration? _codeSelectPopup;
    private PopupRegistration? _codeListPopup;
    private PopupRegistration? _codeReplacementConfirmPopup;
    private PopupRegistration? _codeReplacementCompletePopup;
    private PopupRegistration? _codeTransformConfirmPopup;
    private PopupRegistration? _codeTransformCompletePopup;
    private PopupRegistration? _returnPopup;
    private PopupRegistration? _continuePopup;
    private PopupRegistration? _skipPopup;
    private PopupRegistration? _boostPopup;
    private PopupRegistration? _returnConfirmPopup;
    private PopupRegistration? _erosionPointNotificationPopup;
    private PopupRegistration? _erosionCautionPopup;
    private PopupRegistration? _standaloneCodeAckPopup;
    private bool _codeReceivedIsLevelUp;
    private object? _codeReceivedController;
    private StandaloneOverflowReplaceStage _standaloneOverflowStage;
    private long _standaloneOverflowListSequence;
    private long _completedStandaloneOverflowListSequence;
    private long _standaloneOverflowAfterCodeId;
    private long _standaloneOverflowRemoveCodeId;
    private int _standaloneOverflowTabIndex;
    private int _standaloneOverflowModelIndex;
    private int _standaloneOverflowTabActivationPolls;
    private const int MaxStandaloneOverflowTabActivationPolls = 60;
    private object? _standaloneOverflowTabGroup;
    private object? _standaloneOverflowController;

    private enum StandaloneOverflowReplaceStage
    {
        Idle = 0,
        AwaitingTabActivation,
        AwaitingReplaceConfirmPopup,
        AwaitingReplaceCompletePopup,
    }
    private PopupRegistration? _floorEventHintPopup;
    private CheckpointControllerRegistration? _returnScrollController;
    private object? _nativeActionTask;
    private object? _readOnlyRefreshTask;
    private object? _treasureConfirmTask;
    private object? _treasureSkipTask;
    private object? _codeKeepCancelTask;
    private object? _codeSelectionTask;
    private object? _codeTransformTask;
    private bool _battleActive;
    private bool _battleClearObserved;
    private bool _battleCloseObserved;
    private bool _battleStartExpected;
    private object? _battleStartTask;
    private object? _battleClearTask;
    private object? _battleCloseTask;
    private NetherPlannedAction? _pendingCheckpointAction;
    private readonly NetherCheckpointNativeFlow _checkpointFlow = new();
    private readonly NetherNativeWaitGate _checkpointParentTaskWait = new(maximumMissingPolls: 600);
    private readonly NetherNativeWaitGate _checkpointSkipDecisionWait = new(maximumMissingPolls: 600);
    private readonly NetherCheckpointSkipPopupPolicy _checkpointSkipPopupPolicy = new();
    private readonly NetherNativeWaitGate _checkpointTerminalTaskWait = new(maximumMissingPolls: 600);
    private readonly NetherCheckpointPopupWaitCoordinator _checkpointPopupWait;
    private object? _checkpointParentTask;
    private object? _checkpointChildTask;
    private long _checkpointGenerationCounter;
    private long _checkpointOwnerGeneration;
    private long _checkpointMinimumSequence;
    private readonly NetherCodeSelectionNativeFlow _codeSelectionFlow = new();
    private long _popupSequence;

    public static NetherRuntimeBridge Instance { get; } = new();

    /// <summary>Requires <see cref="_gate"/>; retires the route-scoped code projection.</summary>
    private void ClearRouteActiveCodeErosionProjectionCore()
    {
        _latestRouteActiveCodeErosionProjection = null;
        _latestRouteActiveCodeErosionFingerprint = null;
    }

    public void BeginRouteReplan(NetherSnapshotFingerprint snapshotFingerprint)
    {
        lock (_gate)
        {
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
            _authoritativeRouteSnapshotFingerprint = snapshotFingerprint;
        }
    }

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

    public void BindRankFiveKeyProcurement(NetherRankFiveKeyProcurementDecision? decision)
    {
        lock (_gate)
            _pendingRankFiveKeyProcurement = decision;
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

    public bool HasRegisteredFloorSelection
    {
        get
        {
            lock (_gate)
                return _floorSelectionController != null;
        }
    }

    public bool FloorOwnerTerminated
    {
        get
        {
            lock (_gate)
                return _continueSceneTransition.FloorOwnerTerminated;
        }
    }

    public long CurrentRuntimeGeneration
    {
        get
        {
            lock (_gate)
                return NetherRuntimeGenerationVisibility.ForAuthoritativeFloorSelection(
                    _floorSelectionController,
                    _runtimeGeneration,
                    _sceneObservedRuntimeGeneration
                );
        }
    }

    public bool IsExpectedNetherTopScene
    {
        get
        {
            lock (_gate)
            {
                return _floorSelectionController != null
                    && _sceneObservedRuntimeGeneration == _runtimeGeneration
                    && string.Equals(
                        _floorSelectionController.GetType().FullName,
                        FloorSelectionTypeName,
                        StringComparison.Ordinal
                    );
            }
        }
    }

    public bool IsBattleActive
    {
        get
        {
            lock (_gate)
                return _battleActive;
        }
    }

    public bool IsResultObserved
    {
        get
        {
            lock (_gate)
                return _resultScene.IsResultObserved;
        }
    }

    internal NetherRuntimeBridge(NetherRuntimeTypedSemanticProviderFactory? typedSemanticProviderFactory = null)
    {
        _typedSemanticProviderFactory = typedSemanticProviderFactory;
        _checkpointPopupWait = new NetherCheckpointPopupWaitCoordinator(this);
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
    public static void RegisterFloorSelection(object controller) =>
        Instance.RegisterFloorSelectionCore(controller, "direct-registration");

    public static void UnregisterFloorSelection(object controller) => Instance.UnregisterFloorSelectionCore(controller);

    public static void RegisterCodePopup(object controller, object popup) => Instance.RegisterPopupCore(controller, popup, null);

    public static void RegisterReturnPopup(object controller, object popup) => Instance.RegisterPopupCore(controller, popup, null);

    public static void ObserveBattleStart() => Instance.ObserveBattleStartCore();

    public static void ObserveBattleClear() => Instance.ObserveBattleClearCore();

    public static void ObserveBattleClose() => Instance.ObserveBattleCloseCore();

    public static void ObserveBattleResultCharacters(object characters) =>
        Instance.ObserveBattleResultCharactersCore(characters);

    public static void ObserveBattleStartTask(object task) =>
        Instance.ObserveBattleTaskCore(BattleTaskKind.Start, task);

    public static void ObserveBattleClearTask(object task) =>
        Instance.ObserveBattleTaskCore(BattleTaskKind.Clear, task);

    public static void ObserveBattleCloseTask(object task) =>
        Instance.ObserveBattleTaskCore(BattleTaskKind.Close, task);

    public static void ObserveResult() => Instance.ObserveResultCore(null);

    public static void ObserveResult(object resultTask) => Instance.ObserveResultCore(resultTask);

    public static void ObserveBattleResultView(object controller, object initializeTask) =>
        Instance.ObserveBattleResultViewCore(controller, initializeTask);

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

    /// <summary>
    /// Observes the exact generated confirmation task behind an Abyss code-offer Receive click.
    /// The task is started by the native controller callback and is never synthesized here.
    /// </summary>
    public static void ObserveStartStatusStateMachineEnter(object stateMachine) =>
        Instance.ObserveStartStatusStateMachineEnterCore(stateMachine);

    public static void ObserveStartStatusStateMachineExit(object stateMachine) =>
        Instance.ObserveStartStatusStateMachineExitCore(stateMachine);

    public static void ObserveStartStatusTask(object controller, object resultTask) =>
        Instance.ObserveStartStatusTaskCore(controller, resultTask);

    /// <summary>
    /// Captures the returned native initializer task for the exact code-list controller/popup.
    /// Registration and task observation may arrive in either order.
    /// </summary>
    public static void ObserveCodeListInitializationTask(
        object controller,
        object popup,
        object resultTask
    ) => Instance.ObserveCodeListInitializationTaskCore(controller, popup, resultTask);



    internal static IEnumerable<MethodBase> GetPatchTargets()
    {
        foreach (NetherInteropPatchBinding binding in NetherLifecycleInteropBindings.All)
        {
            Type? type = ResolveLoadedType(binding.TypeName);
            if (type == null)
            {
                NetherAutoClimbController.LogDiagnostic(
                    "binding",
                    new("family", "lifecycle"),
                    new("outcome", "missing-type"),
                    new("type", binding.TypeName),
                    new("method", binding.Method.Name)
                );
                continue;
            }

            MethodInfo? method = TryResolveExactMethod(type, binding.Method, binding.Flags, out string error);
            if (method != null)
            {
                NetherAutoClimbController.LogDiagnostic(
                    "binding",
                    new("family", "lifecycle"),
                    new("outcome", "resolved"),
                    new("type", binding.TypeName),
                    new("method", method.Name)
                );
                yield return method;
            }
            else
            {
                NetherAutoClimbController.LogDiagnostic(
                    "binding",
                    new("family", "lifecycle"),
                    new("outcome", "missing-method"),
                    new("type", binding.TypeName),
                    new("method", binding.Method.Name),
                    new("detail", error)
                );
            }
        }
    }

    public bool HasRecoveredCodeOffer
    {
        get
        {
            lock (_gate)
            {
                return !_recoveredCheckpointHandoffPrepared
                    && _startStatusCodeGeneration > 0
                    && _startStatusParentCapture.IsReady(_floorSelectionController);
            }
        }
    }

    public bool HasObservedNetherBattleResult
    {
        get
        {
            lock (_gate)
                return _battleResultContinuation.HasObservation;
        }
    }

    internal static MethodBase? GetStartStatusStateMachinePatchTarget() =>
        ResolveBindingPatchTarget(
            NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext,
            "start-status-state-machine"
        );

    internal static MethodBase? GetFloorEventSequenceStateMachinePatchTarget() =>
        ResolveBindingPatchTarget(
            NetherNativeBindingCatalog.FloorEventSequenceStateMachineMoveNext,
            "floor-event-sequence-state-machine"
        );

    private static MethodBase? ResolveBindingPatchTarget(
        NetherInteropPatchBinding binding,
        string family
    )
    {
        Type? type = ResolveLoadedType(binding.TypeName);
        if (type == null)
        {
            NetherAutoClimbController.LogDiagnostic(
                "binding",
                new("family", family),
                new("outcome", "missing-type"),
                new("type", binding.TypeName),
                new("method", binding.Method.Name)
            );
            return null;
        }

        MethodInfo? method = TryResolveExactMethod(
            type,
            binding.Method,
            binding.Flags,
            out string error
        );
        NetherAutoClimbController.LogDiagnostic(
            "binding",
            new("family", family),
            new("outcome", method != null ? "resolved" : "missing-method"),
            new("type", binding.TypeName),
            new("method", binding.Method.Name),
            new("detail", method != null ? "exact-signature" : error)
        );
        return method;
    }

    internal static MethodBase? GetStartStatusTaskPatchTarget()
    {
        NetherInteropPatchBinding binding = NetherLifecycleInteropBindings.StartStatusTask;
        Type? type = ResolveLoadedType(binding.TypeName);
        if (type == null)
        {
            NetherAutoClimbController.LogDiagnostic(
                "binding",
                new("family", "start-status-wrapper-task"),
                new("outcome", "missing-type"),
                new("type", binding.TypeName),
                new("method", binding.Method.Name)
            );
            return null;
        }

        MethodInfo? method = TryResolveExactMethod(
            type,
            binding.Method,
            binding.Flags,
            out string error
        );
        NetherAutoClimbController.LogDiagnostic(
            "binding",
            new("family", "start-status-wrapper-task"),
            new("outcome", method != null ? "resolved" : "missing-method"),
            new("type", binding.TypeName),
            new("method", binding.Method.Name),
            new("detail", method != null ? "exact-signature" : error)
        );
        return method;
    }

    internal static MethodBase? GetCodeListInitializationTaskPatchTarget()
    {
        NetherInteropPatchBinding binding = NetherLifecycleInteropBindings.CodeListInitializationTask;
        Type? type = ResolveLoadedType(binding.TypeName);
        if (type == null)
        {
            NetherAutoClimbController.LogDiagnostic(
                "binding",
                new("family", "code-list-initialization-task"),
                new("outcome", "missing-type"),
                new("type", binding.TypeName),
                new("method", binding.Method.Name)
            );
            return null;
        }

        MethodInfo? method = TryResolveExactMethod(
            type,
            binding.Method,
            binding.Flags,
            out string error
        );
        NetherAutoClimbController.LogDiagnostic(
            "binding",
            new("family", "code-list-initialization-task"),
            new("outcome", method != null ? "resolved" : "missing-method"),
            new("type", binding.TypeName),
            new("method", binding.Method.Name),
            new("detail", method != null ? "exact-signature" : error)
        );
        return method;
    }



    /// <summary>
    /// Prefix-only lifecycle boundary. The general lifecycle observer is a postfix, but this
    /// owner must restore its scoped settings lease before native OnDestroy invalidates it.
    /// </summary>
    internal static void ObservePatchedCallEntering(MethodBase originalMethod, object instance)
    {
        if (originalMethod == null || instance == null)
            return;
        if (string.Equals(
                originalMethod.DeclaringType?.FullName,
                BottomRightViewTypeName,
                StringComparison.Ordinal
            )
            && string.Equals(originalMethod.Name, "OnDestroy", StringComparison.Ordinal))
        {
            NetherBattleSettingsNativeRegistry.PrepareForUnregister(instance);
        }
    }

    internal static void ObservePatchedCall(MethodBase originalMethod, object instance, object[] arguments)
    {
        if (originalMethod == null || instance == null)
            return;

        string typeName = originalMethod.DeclaringType?.FullName ?? string.Empty;
        string methodName = originalMethod.Name;
        if (typeName == FloorSelectionSceneTypeName
            && methodName is "OnInitializeAsync" or "OnRefreshAsync" or "OnEntered")
        {
            string source = methodName switch
            {
                "OnInitializeAsync" => "subscene-initialize",
                "OnRefreshAsync" => "subscene-refresh",
                _ => "subscene-entered",
            };
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-selection-scene-observed"),
                new("source", source),
                new("method", methodName),
                new("sceneType", instance.GetType().FullName ?? instance.GetType().Name),
                new("argumentCount", arguments.Length.ToString())
            );

            object? controller = null;
            string extraction = "none";
            object? argument = arguments.Length > 0 ? arguments[0] : null;
            if (argument != null
                && string.Equals(argument.GetType().FullName, FloorSelectionTypeName, StringComparison.Ordinal))
            {
                controller = argument;
                extraction = "argument-0";
            }

            bool memberReadable = false;
            object? member = null;
            if (controller == null)
            {
                memberReadable = TryReadMember(instance, "_subViewController", out member);
                if (member != null
                    && string.Equals(member.GetType().FullName, FloorSelectionTypeName, StringComparison.Ordinal))
                {
                    controller = member;
                    extraction = "scene-member";
                }
            }

            if (controller != null)
            {
                Instance.RegisterFloorSelectionCore(controller, source + ":" + extraction);
            }
            else
            {
                NetherAutoClimbController.LogDiagnostic(
                    "runtime-lifecycle",
                    new("action", "floor-selection-register-failed"),
                    new("source", source),
                    new("reason", "missing-floor-controller"),
                    new("argument0Type", argument?.GetType().FullName ?? "null"),
                    new("sceneMemberReadable", memberReadable.ToString()),
                    new("sceneMemberType", member?.GetType().FullName ?? "null")
                );
            }
            return;
        }

        if (typeName == FloorSelectionTypeName && methodName == "HandleStartEventByStatusAsync")
        {
            Instance.RegisterFloorSelectionCore(instance, "controller-status-hook");
            return;
        }

        if (typeName == FloorSelectionTypeName && methodName == "Project_ISubService_Terminate")
        {
            UnregisterFloorSelection(instance);
            return;
        }

        if (typeName == EventPopupControllerTypeName && methodName == "ContinueGambleRound")
        {
            Instance.ObserveContinueGambleRoundCore(instance);
            return;
        }

        if (typeName == BottomRightViewTypeName)
        {
            if (methodName == "InitializeTimeScaleButtons" && arguments.Length == 1 && arguments[0] != null)
                NetherBattleSettingsNativeRegistry.Register(instance, arguments[0]);
            else if (methodName == "ApplyUserSettings" && arguments.Length == 1 && arguments[0] != null)
                NetherBattleSettingsNativeRegistry.Register(instance, arguments[0]);
            else if (methodName == "OnDestroy")
                NetherBattleSettingsNativeRegistry.Unregister(instance);
            return;
        }

        // Project.PopupBase declares these exact lifecycle methods in the packaged client.
        // They are the only common close boundary for all Nether popup subclasses, so an old
        // close animation can invalidate only its own registered instance.
        if (typeName == PopupBaseTypeName && methodName is "Close" or "ImmediatelyClose")
        {
            Instance.InvalidatePopupCore(instance);
            return;
        }

        if (typeName == MonoBehaviourWithUniTaskTypeName && methodName == "OnDestroy")
        {
            Instance.InvalidatePopupCore(instance);
            return;
        }

        if (typeName == ReturnScrollControllerTypeName && (methodName == "InitializeView" || methodName == "OnThumbnailClicked"))
        {
            Instance.RegisterReturnScrollCore(instance);
            return;
        }

        if (methodName != "SetupPopupEvent" || arguments.Length < 1 || arguments[0] == null)
            return;

        object? close = arguments.Length >= 2 ? arguments[1] : null;
        Instance.RegisterPopupCore(instance, arguments[0], close);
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

    /// <summary>
    /// Exposes only the exact raw fields needed by route safety: the server map node's
    /// MNetherMapFloorId is matched against MNetherMapFloors.id, then its min/max erosion rows
    /// are passed to the fail-closed mapper.  No floor order or neighboring-master inference is
    /// permitted here.
    /// </summary>
    internal static NetherFloorMasterBounds TryMapRuntimeFloorMasterBounds(
        long runtimeFloorMasterId,
        MNetherMapFloors[]? masterRows
    )
    {
        if (masterRows == null)
            return FloorMasterBoundsMapper.Map(runtimeFloorMasterId, null);

        var rawRows = new List<NetherFloorMasterBoundsRow>(masterRows.Length);
        foreach (MNetherMapFloors row in masterRows)
        {
            if (row == null)
            {
                rawRows.Add(new NetherFloorMasterBoundsRow(0, 0, 0) { HasRequiredFields = false });
                continue;
            }
            rawRows.Add(new NetherFloorMasterBoundsRow(
                row.id,
                row.min_erosion_point,
                row.max_erosion_point
            ));
        }
        return FloorMasterBoundsMapper.Map(runtimeFloorMasterId, rawRows);
    }

    /// <summary>
    /// Reads the current live FloorSelection NetherModel's PartyModel/CharacterModels health
    /// surface.  RO evidence establishes that each <c>HpRatio</c> is supplied from the
    /// authoritative <c>NetherCharacterEntity.current_hp_ratio</c> (default 1000), and that
    /// <c>IsAlive</c> is available on the same native model.  No guessed current/max field is
    /// used; missing, invalid, duplicate, or non-finite runtime values remain fail-closed.
    /// </summary>
    internal static NetherActivePartyHpSafety TryMapRuntimeActivePartyHpSafety(object? netherModel)
    {
        return ActivePartyHpExtractor.Extract(netherModel);
    }

    /// <summary>
    /// Captures exactly the runtime values consumed by the production combat route coordinator:
    /// every server-rendered floor ID is joined to MNetherMapFloors, party HP is read from the
    /// live FloorSelection NetherModel, and possession code effects are read from live store
    /// plus MNetherCodes.  No endpoint or floor action is issued here.
    /// </summary>
    public NetherRuntimeRouteSafetyData TryCaptureRouteSafety(IReadOnlyList<NetherFloorNode> floors) =>
        TryCaptureRouteSafetyCore(floors, null, null);

    public NetherRuntimeRouteSafetyData TryCaptureRouteSafety(NetherSnapshot snapshot)
    {
        if (snapshot == null)
            return UnknownRouteSafety("missing-route-safety-snapshot");
        ObserveAuthoritativeRouteSnapshot(snapshot.Fingerprint);
        return TryCaptureRouteSafetyCore(
            snapshot.Floors,
            snapshot.Fingerprint,
            snapshot.Codes
        );
    }

    private NetherRuntimeRouteSafetyData TryCaptureRouteSafetyCore(
        IReadOnlyList<NetherFloorNode> floors,
        NetherSnapshotFingerprint? snapshotFingerprint,
        IReadOnlyList<NetherCodeState>? snapshotCodes
    )
    {
        if (snapshotFingerprint is NetherSnapshotFingerprint captureFingerprint)
        {
            lock (_gate)
            {
                if (_authoritativeRouteSnapshotFingerprint == captureFingerprint)
                    ClearRouteActiveCodeErosionProjectionCore();
            }
        }
        if (floors == null)
            return UnknownRouteSafety("missing-server-floor-graph");

        object? floorSelection;
        lock (_gate)
            floorSelection = _floorSelectionController;
        if (floorSelection == null
            || !TryReadMember(floorSelection, "_netherModel", out object? netherModel)
            || netherModel == null)
        {
            return UnknownRouteSafety("missing-floor-selection-nether-model");
        }

        try
        {
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            MNetherMapFloors[]? floorMasters = masterDataStore?.GetCache<MNetherMapFloors>();
            var bounds = new Dictionary<long, NetherFloorMasterBounds>();
            foreach (NetherFloorNode floor in floors)
            {
                if (floor == null || floor.FloorId <= 0 || floor.NodeId <= 0 || !bounds.TryAdd(
                        floor.NodeId,
                        TryMapRuntimeFloorMasterBounds(floor.FloorId, floorMasters)
                    ))
                {
                    return UnknownRouteSafety("invalid-or-duplicate-runtime-floor-id");
                }
            }

            IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> commitments;
            NetherStrategyVisibleMapEvidence? visibleMap;
            bool? researchIncomplete;
            lock (_gate)
            {
                commitments = snapshotFingerprint is NetherSnapshotFingerprint fingerprint
                    ? _routeOwnedEventProcurementProducer.CaptureForSnapshot(fingerprint)
                    : _routeOwnedEventProcurementProducer.Capture();
                NetherStrategyEvidencePackage? package = _latestStrategyEvidencePackage;
                visibleMap = package?.VisibleMap is { IsKnown: true, Value: not null }
                    ? package.VisibleMap.Value
                    : null;
                researchIncomplete = NetherResearchObjectivePolicy.ToRouteIncomplete(
                    package?.EvidenceAudit
                );
            }
            NetherActiveCodeErosionProjection activeCodeErosion =
                snapshotFingerprint is NetherSnapshotFingerprint activeFingerprint
                    ? CaptureAndCacheRouteActiveCodeErosionProjection(
                        activeFingerprint,
                        snapshotCodes
                    )
                    : TryCaptureActiveCodeErosionProjection();
            NetherRuntimeRouteSafetyData captured = new()
            {
                FloorBoundsByFloorId = bounds,
                ActivePartyHp = TryMapRuntimeActivePartyHpSafety(netherModel),
                ActiveCodeErosion = activeCodeErosion,
                EventProcurementCommitments = commitments,
                RouteIdentity = snapshotFingerprint is NetherSnapshotFingerprint routeFingerprint
                    ? _routeOwnedEventProcurementProducer.IdentityForSnapshot(routeFingerprint)
                    : null,
                VisibleMap = visibleMap,
                ResearchIncomplete = researchIncomplete,
                Detail = string.Empty,
            };
            return captured;
        }
        catch (Exception ex)
        {
            return UnknownRouteSafety("route-safety-runtime-exception:" + ex.GetType().Name);
        }
    }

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
                levelEffectRows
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

    private static bool HasMatchingActiveCodePortfolio(
        IReadOnlyList<NetherCodeState>? snapshotCodes,
        IReadOnlyList<NetherActiveCodeErosionEntry>? activeEntries
    )
    {
        if (snapshotCodes == null || activeEntries == null
            || snapshotCodes.Count != activeEntries.Count
            || snapshotCodes.Any(code => code == null))
        {
            return false;
        }

        NetherCodeState[] expected = snapshotCodes.OrderBy(code => code.CodeId).ToArray();
        NetherActiveCodeErosionEntry[] actual = activeEntries
            .OrderBy(entry => entry.CodeId)
            .ToArray();
        for (int index = 0; index < expected.Length; index++)
        {
            NetherCodeState code = expected[index];
            NetherActiveCodeErosionEntry entry = actual[index];
            if (code == null
                || code.CodeId != entry.CodeId
                || code.PossessionAmount != entry.PossessionAmount
                || (int)code.Category != entry.Category
                || (int)code.MasterEffectType != entry.EffectType
                || code.EffectParameter1 != entry.EffectParameter1
                || code.EffectParameter2 != entry.EffectParameter2
                || code.EffectParameter3 != entry.EffectParameter3)
            {
                return false;
            }
        }
        return true;
    }

    private static NetherRuntimeRouteSafetyData UnknownRouteSafety(string detail) => new()
    {
        FloorBoundsByFloorId = new Dictionary<long, NetherFloorMasterBounds>(),
        ActivePartyHp = NetherActivePartyHpSafetyMapper.Unknown(detail),
        ActiveCodeErosion = NetherActiveCodeErosionProjectionMapper.Unknown(detail),
        Detail = detail,
    };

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

    private static bool IsInteractiveFloorKind(NetherFloorNodeType type) => type is
        NetherFloorNodeType.Event
        or NetherFloorNodeType.Recovery
        or NetherFloorNodeType.Shop
        or NetherFloorNodeType.Treasure
        or NetherFloorNodeType.Roulette
        or NetherFloorNodeType.GreedAltar;

    /// <summary>
    /// Captures the carry-out contract from the same live store that native
    /// HandleGameClearedIfNeededAsync reads before it opens a return popup.  This method is
    /// deliberately data-only: it does not call HandleStartEventByStatusAsync, a popup
    /// callback, or NetherApiDataStore.
    /// </summary>
    public NetherCheckpointReturnPreflightDecision PreflightContinueReturn(NetherPlannedAction action)
    {
        if (action.Kind != NetherActionKind.Continue)
            return ReturnPreflightPause("non-continue-preflight-action:" + action.Kind);
        if (action.TicketCount != 1 || action.TicketCost != 1)
        {
            return new NetherCheckpointReturnPreflightDecision
            {
                Kind = NetherCheckpointReturnPreflightKind.Pause,
                PauseReason = NetherPauseReason.InvalidConfiguration,
                Detail = "continue-preflight-requires-exact-one-ticket",
            };
        }

        try
        {
            UserData? userData = Engine.Get<UserData>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            if (dataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType))
            {
                return ReturnPreflightPause("missing-live-nether-store-or-point-data");
            }
            NetherPointData? pointData = dataStore.GetNetherPointData(netherType);
            if (pointData == null)
                return ReturnPreflightPause("missing-live-nether-store-or-point-data");

            var preserveIds = new HashSet<long>(action.ReturnPreserveItemIds ?? Array.Empty<long>());
            int lockReward = pointData.LockReward;
            if (lockReward == 0)
            {
                // The native <= 0 LockReward branch calls its normal one-ticket Continue path
                // without creating the return popup.  Do not require irrelevant item masters.
                return CheckpointReturnPreflight.Evaluate(
                    0,
                    Array.Empty<NetherCheckpointReturnPreflightItem>(),
                    preserveIds
                );
            }
            if (lockReward < 0)
            {
                return new NetherCheckpointReturnPreflightDecision
                {
                    Kind = NetherCheckpointReturnPreflightKind.Pause,
                    PauseReason = NetherPauseReason.InvalidConfiguration,
                    Detail = "negative-live-lock-reward:" + lockReward,
                };
            }

            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (!TryMapAuthoritativeReturnPreflightItems(
                    dataStore,
                    netherType,
                    masterDataStore,
                    out IReadOnlyList<NetherCheckpointReturnPreflightItem>? items,
                    out string mappingError
                ))
            {
                return ReturnPreflightPause(mappingError);
            }

            return CheckpointReturnPreflight.Evaluate(lockReward, items!, preserveIds);
        }
        catch (Exception ex)
        {
            return ReturnPreflightPause(
                "continue-return-preflight-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    public NetherRuntimeCodeCandidatesResult TryGetCodeCandidates()
    {
        try
        {
            UserData? userData = Engine.Get<UserData>();
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            if (dataStore == null || masterDataStore == null)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-code-candidate-data");

            PopupRegistration? coverageRegistration;
            lock (_gate)
            {
                coverageRegistration = _codeSelectPopup is PopupRegistration current
                    && IsCurrentFloorOwnedPopup(current)
                        ? current
                        : null;
            }
            if (!TryResolveNetherType(
                    dataStore,
                    out NetherType netherType,
                    popupController: coverageRegistration?.Controller
                ))
            {
                return NetherRuntimeCodeCandidatesResult.Failure("missing-code-candidate-data");
            }
            NetherData? data = dataStore.GetNetherData(netherType);
            if (data == null)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-code-candidate-data");

            MNetherCodes[]? rows = masterDataStore.GetCache<MNetherCodes>();
            if (rows == null || rows.Length == 0)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-m-nether-codes-cache");
            var masterById = rows.Where(row => row != null).ToDictionary(row => row.id);
            Il2CppArrayBase<MNetherCodeLevelEffects>? levelEffectRows =
                masterDataStore.GetCache<MNetherCodeLevelEffects>();
            IntPtr levelEffectRowsPointer = levelEffectRows?.Pointer ?? IntPtr.Zero;
            int levelEffectRowsCount = levelEffectRows?.Count ?? 0;
            BuildLevelEffectsIndex(
                levelEffectRows,
                out Dictionary<(long CodeId, int Level), MNetherCodeLevelEffects> levelEffectsByKey,
                out HashSet<long> codeIdsWithLevelEffects
            );

            var possessedLevelById = new Dictionary<long, int>();
            foreach (NetherCodeData code in Enumerate(dataStore.GetPossessionNetherCodeDataEnumerable(netherType))
                .OfType<NetherCodeData>()
                .Where(code => code != null && code.MNetherCodeId > 0 && code.Amount > 0))
            {
                possessedLevelById[code.MNetherCodeId] = code.NetherCodeLevel > 0
                    ? code.NetherCodeLevel
                    : Math.Max(1, code.Amount);
            }

            object? selectableCodeIds = data.SelectableNetherCodeIds;
            if (selectableCodeIds == null)
                return NetherRuntimeCodeCandidatesResult.Failure("missing-selectable-nether-code-ids");
            if (!NetherRuntimeEnumerableReader.TryRead(
                    selectableCodeIds,
                    out List<object> rawSelectableCodeIds,
                    out string selectableCodeIdsError
                ))
            {
                return NetherRuntimeCodeCandidatesResult.Failure(
                    "invalid-selectable-nether-code-id-collection:" + selectableCodeIdsError
                );
            }

            bool detailedLogging = Config.NetherAutoClimbDetailedLogging?.Value ?? false;
            Dictionary<long, MNetherCodes>? semanticAuditMasters = detailedLogging
                ? new Dictionary<long, MNetherCodes>()
                : null;
            var candidates = new List<NetherCodeCandidate>();
            foreach (object rawCodeId in rawSelectableCodeIds)
            {
                if (!TryConvertInt64(rawCodeId, out long codeId) || codeId <= 0)
                    return NetherRuntimeCodeCandidatesResult.Failure("invalid-selectable-nether-code-id");
                if (!masterById.TryGetValue(codeId, out MNetherCodes? row))
                    return NetherRuntimeCodeCandidatesResult.Failure("missing-m-nether-code:" + codeId);
                if (!TryResolveNativeCodeMaxLevel(
                        levelEffectRowsPointer,
                        levelEffectRowsCount,
                        codeIdsWithLevelEffects,
                        codeId,
                        out int maxLevel,
                        out string maxLevelError
                    ))
                {
                    return NetherRuntimeCodeCandidatesResult.Failure(maxLevelError);
                }
                int targetLevel = possessedLevelById.TryGetValue(codeId, out int ownedLevel) && ownedLevel > 0
                    ? Math.Min(ownedLevel + 1, maxLevel)
                    : 1;
                ResolveCodeLevelEffect(
                    row,
                    levelEffectsByKey,
                    targetLevel,
                    out int candidateEffectType,
                    out long candidateParam1,
                    out long candidateParam2,
                    out long candidateParam3,
                    out int candidatePower
                );
                NetherCodeCandidate candidate = NetherCodeRuntimeSemanticMapper.MapCandidate(
                    row.id,
                    row.category,
                    candidateEffectType,
                    candidateParam1,
                    candidateParam2,
                    candidateParam3,
                    row.rarity,
                    candidatePower,
                    isHappening: row.type == 2,
                    maxLevel: maxLevel
                );
                if (NetherCodeRuntimeSemanticMapper.RequiresBoundedSemanticAudit(candidate)
                    && semanticAuditMasters != null)
                    semanticAuditMasters[row.id] = row;
                candidates.Add(candidate);
            }

            // Ability scope/target/situations are asset semantics, not category or power fields.
            // Retain a bounded audit for those exact runtime assets without guessing coverage.
            if (semanticAuditMasters != null)
            {
                foreach (object rawCode in Enumerate(dataStore.GetPossessionNetherCodeDataEnumerable(netherType)))
                {
                    if (rawCode is NetherCodeData code
                        && code != null
                        && masterById.TryGetValue(code.MNetherCodeId, out MNetherCodes? master))
                    {
                        int ownedLevel = code.NetherCodeLevel > 0 ? code.NetherCodeLevel : Math.Max(1, code.Amount);
                        if (!TryResolveNativeCodeMaxLevel(
                                levelEffectRowsPointer,
                                levelEffectRowsCount,
                                codeIdsWithLevelEffects,
                                master.id,
                                out int maxLevel,
                                out string ownedMaxLevelError
                            ))
                        {
                            return NetherRuntimeCodeCandidatesResult.Failure(ownedMaxLevelError);
                        }
                        ResolveCodeLevelEffect(
                            master,
                            levelEffectsByKey,
                            ownedLevel,
                            out int ownedEffectType,
                            out long ownedParam1,
                            out long ownedParam2,
                            out long ownedParam3,
                            out int ownedPower
                        );
                        NetherCodeState current = NetherCodeRuntimeSemanticMapper.MapState(
                            master.id,
                            master.category,
                            ownedEffectType,
                            ownedParam1,
                            ownedParam2,
                            ownedParam3,
                            master.rarity,
                            ownedPower,
                            code.Amount,
                            isHappening: master.type == 2,
                            maxLevel: maxLevel
                        );
                        if (!current.IsKnown
                            || !current.EffectSemanticsKnown
                            || current.MasterEffectType is NetherCodeMasterEffectType.NetherAbility
                                or NetherCodeMasterEffectType.CommonAbility)
                            semanticAuditMasters[master.id] = master;
                    }
                }
                LogCodeMasterSemanticAudit(semanticAuditMasters.Values, detailedLogging);
            }

            var candidatePartyCoverage = new Dictionary<long, int>();
            var currentPartyCoverage = new Dictionary<long, int>();
            if (coverageRegistration is PopupRegistration coverageOwner)
            {
                bool coverageComplete = true;
                foreach (long codeId in candidates.Select(candidate => candidate.CodeId).Distinct())
                {
                    if (!TryResolveNativeCodeMaxLevel(
                            levelEffectRowsPointer,
                            levelEffectRowsCount,
                            codeIdsWithLevelEffects,
                            codeId,
                            out int maxLevel,
                            out string coverageMaxLevelError
                        ))
                    {
                        return NetherRuntimeCodeCandidatesResult.Failure(coverageMaxLevelError);
                    }
                    int offerCodeLevel = possessedLevelById.TryGetValue(codeId, out int currentLevel) && currentLevel > 0
                        ? Math.Min(currentLevel + 1, maxLevel)
                        : 1;
                    if (!TryGetNativeCodeDisplayCoverage(coverageOwner, codeId, offerCodeLevel, out int coverage))
                    {
                        coverageComplete = false;
                        break;
                    }
                    candidatePartyCoverage[codeId] = coverage;
                }

                if (coverageComplete)
                {
                    foreach (KeyValuePair<long, int> possessed in possessedLevelById)
                    {
                        int currentLevel = possessed.Value > 0 ? possessed.Value : 1;
                        if (!TryGetNativeCodeDisplayCoverage(coverageOwner, possessed.Key, currentLevel, out int coverage))
                        {
                            coverageComplete = false;
                            break;
                        }
                        currentPartyCoverage[possessed.Key] = coverage;
                    }
                }

                lock (_gate)
                    coverageComplete = coverageComplete && IsSameCurrentCodeOfferRegistration(coverageOwner);
                if (!coverageComplete)
                {
                    candidatePartyCoverage.Clear();
                    currentPartyCoverage.Clear();
                }
            }

            if (candidatePartyCoverage.Count > 0)
            {
                candidates = candidates.Select(candidate =>
                    candidatePartyCoverage.TryGetValue(candidate.CodeId, out int coverage)
                        ? candidate with
                        {
                            PartyCoverageKnown = true,
                            PartyCoverage = coverage,
                        }
                        : candidate
                ).ToList();
            }

            return new NetherRuntimeCodeCandidatesResult(
                candidates,
                candidates.All(candidate => candidate.IsKnown),
                string.Empty
            )
            {
                CurrentPartyCoverage = currentPartyCoverage,
            };
        }
        catch (Exception ex)
        {
            return NetherRuntimeCodeCandidatesResult.Failure(
                "code-candidate-map-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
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

    public bool BeginFloorParent(NetherPlannedAction action, long generation)
    {
        if (action.Kind != NetherActionKind.SelectFloor || generation < 1)
            return false;
        lock (_gate)
        {
            if (_floorParentAction != null)
                return false;
            _floorParentAction = action;
            _floorParentGeneration = generation;
            _floorEventSequenceTaskFlow.Reset();
            _contentAcquiredConfirmLease.Reset();
            _erosionPointNotificationConfirmLease.Reset();
            _erosionCautionConfirmLease.Reset();
            _standaloneCodeAckConfirmLease.Reset();
            _floorEventHintConfirmLease.Reset();
            ClearTreasureConfirmationFlow();
            ResetStandaloneOverflowReplaceState();
            _erosionPointNotificationPopup = null;
            _erosionCautionPopup = null;
            _standaloneCodeAckPopup = null;
            _floorEventHintPopup = null;
            if (!_floorEventSequenceTaskFlow.Begin())
            {
                _floorParentAction = null;
                _floorParentGeneration = 0;
                return false;
            }
            _battleStartExpected = action.BattleProjection != null;
            _battleStartTask = null;
            _battleStartTaskWait.Clear();
            _popupOwnership.BeginOwner(NetherActionKind.SelectFloor, generation);
            return true;
        }
    }

    public void TerminateFloorParent()
    {
        lock (_gate)
        {
            if (_floorParentAction == null)
                return;
            ClearFloorParentCore();
        }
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

    protected override bool HasMatchingOwnedPopup(
        NetherPlannedAction parent,
        NetherRuntimePopupContext popup
    )
    {
        lock (_gate)
        {
            NetherActionKind ownerAction;
            long ownerGeneration;
            if (parent.Kind == NetherActionKind.SelectFloor
                && _floorParentAction == parent
                && _floorParentGeneration > 0)
            {
                ownerAction = NetherActionKind.SelectFloor;
                ownerGeneration = _floorParentGeneration;
            }
            else if (parent.Kind == NetherActionKind.BattleSettlement
                && _battleResultCodeGeneration > 0
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked)
            {
                ownerAction = NetherActionKind.BattleSettlement;
                ownerGeneration = _battleResultCodeGeneration;
            }
            else if (parent.Kind == NetherActionKind.RecoveredCodeOffer
                && _startStatusCodeGeneration > 0
                && _startStatusParentCapture.IsReady(_floorSelectionController))
            {
                ownerAction = NetherActionKind.RecoveredCodeOffer;
                ownerGeneration = _startStatusCodeGeneration;
            }
            else
            {
                return false;
            }

            if (popup.OwnerAction != ownerAction
                || popup.OwnerGeneration != ownerGeneration
                || !_popupOwnership.TryGetOwned(
                    ownerAction,
                    ownerGeneration,
                    out NetherPopupOwnership ownership
                )
                || ownership.Sequence != popup.Sequence
                || FindPopupRegistration(ownership) == null)
            {
                return false;
            }
        }
        return true;
    }

    protected override NetherNativeActionResult InvokeOwnedEventOption(NetherPlannedAction action) =>
        SelectEventOption(action);

    protected override NetherNativeActionResult InvokeOwnedLeaveShop() => LeaveShop();

    protected override NetherNativeActionResult InvokeOwnedSelectCode(NetherPlannedAction action) =>
        SelectCode(action);

    protected override NetherNativeActionResult InvokeOwnedCodeOverflowReplace(NetherPlannedAction action) =>
        ExecuteStandaloneCodeOverflowReplace(action);

    public NetherNativeActionResult PollFloorParent()
    {
        lock (_gate)
            return PollFloorParentNativeFlow();
    }

    private NetherNativeActionResult PollFloorParentTask()
    {
        lock (_gate)
        {
            if (_floorParentAction == null)
                return NetherNativeActionResult.Completed("no-floor-parent");

            NetherNativeActionResult result = _floorEventSequenceTaskFlow.Pump(PollResultTask);
            if (result.Kind == NetherNativeActionResultKind.Completed)
                ClearFloorParentCore();
            return result;
        }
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

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool TryReadLiveUserDataMaxErosion(object model, out int maxErosionPoint)
    {
        maxErosionPoint = 0;
        UserData? userData = Engine.Get<UserData>();
        NetherDataStore? dataStore = userData?.NetherDataStore;
        if (dataStore != null
            && TryResolveNetherType(dataStore, out NetherType netherType, netherModel: model))
        {
            NetherData? data = dataStore.GetNetherData(netherType);
            if (data != null)
            {
                maxErosionPoint = data.MaxErosionPoint;
                return true;
            }
        }
        return false;
    }

    private static NetherRunKind ResolveLiveRunKind(object? floorSelectionController)
    {
        if (floorSelectionController != null
            && TryReadMember(floorSelectionController, "_netherModel", out object? netherModel)
            && netherModel != null
            && TryReadMember(netherModel, "NetherType", out object? rawType)
            && rawType != null
            && TryConvertInt32(rawType, out int value))
        {
            return value switch
            {
                1 => NetherRunKind.Nether1,
                2 => NetherRunKind.Nether2,
                _ => NetherRunKind.Unknown,
            };
        }
        return NetherRunKind.Nether1;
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

    public NetherRuntimeStrategyEvidenceResult TryCaptureStrategyEvidence(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        if (snapshot == null)
            return NetherRuntimeStrategyEvidenceResult.Failure("strategy-evidence-snapshot-unavailable");
        if (settings == null)
            return NetherRuntimeStrategyEvidenceResult.Failure("strategy-evidence-settings-unavailable");

        NetherStrategyEvidenceCaptureBoundary before;
        lock (_gate)
        {
            before = new NetherStrategyEvidenceCaptureBoundary(
                _floorSelectionController,
                _runtimeGeneration,
                _sceneObservedRuntimeGeneration,
                _sceneEnteredRuntimeGeneration
            );
        }
        if (before.Controller == null
            || before.RuntimeGeneration <= 0
            || before.ObservedSubsceneGeneration != before.RuntimeGeneration
            || before.EnteredSubsceneGeneration != before.RuntimeGeneration)
        {
            return NetherRuntimeStrategyEvidenceResult.Failure(
                "strategy-evidence-owner-not-fully-entered"
            );
        }

        // Stable-boundary strategy capture precedes foreground Event dispatch. Refresh the same
        // snapshot-scoped code projection here so enabling F12 on an already-open Event retains
        // exact Safe/Risk erosion semantics without making popup mapping load native assemblies.
        ObserveAuthoritativeRouteSnapshot(snapshot.Fingerprint);
        _ = CaptureAndCacheRouteActiveCodeErosionProjection(
            snapshot.Fingerprint,
            snapshot.Codes
        );

        NetherStrategyEvidenceMapRequest request;
        try
        {
            if (!TryReadMember(before.Controller, "_netherModel", out object? model) || model == null)
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "strategy-evidence-missing-floor-selection-nether-model"
                );
            }
            UserData? userData = Engine.Get<UserData>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (dataStore == null
                || masterDataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType, netherModel: model))
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "strategy-evidence-missing-live-store-or-master"
                );
            }
            NetherPointData? pointData = dataStore.GetNetherPointData(netherType);
            if (pointData == null)
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "strategy-evidence-missing-live-store-or-master"
                );
            }

            bool partyMapped = TryMapStrategyParty(
                model,
                out IReadOnlyList<NetherStrategyPartyMember>? mappedParty,
                out string partyError
            );
            IReadOnlyList<NetherStrategyPartyMember>? party = partyMapped ? mappedParty : null;
            bool codesMapped = TryMapStrategyCodes(
                snapshot,
                masterDataStore,
                out NetherStrategyOwnedCodeEvidence? mappedCodes,
                out string codesError
            );
            NetherStrategyOwnedCodeEvidence? codes = codesMapped ? mappedCodes : null;
            bool researchMapped = TryMapStrategyResearch(
                pointData,
                snapshot.Codes,
                out IReadOnlyList<NetherStrategyResearchFamilyState>? mappedResearch,
                out string researchError
            );
            IReadOnlyList<NetherStrategyResearchFamilyState>? research = researchMapped
                ? mappedResearch
                : null;
            bool mechanicsMapped = NetherNativeMechanicProductionCapture.TryCapture(
                snapshot.Codes,
                masterDataStore,
                out IReadOnlyList<NetherStrategyNativeMechanic>? mappedMechanics,
                out string mechanicsError
            );
            IReadOnlyList<NetherStrategyNativeMechanic>? mechanics = mechanicsMapped
                ? mappedMechanics
                : null;
            NetherRuntimeInteractivePreEntryInputsResult interactive =
                TryCaptureInteractivePreEntryInputs(snapshot, settings);
            NetherRuntimePopupResult activeStrategyPopup = TryGetActivePopup();
            bool visibleMapped = TryMapStrategyVisibleEvidence(
                snapshot,
                interactive,
                activeStrategyPopup,
                masterDataStore,
                out NetherStrategyVisibleMapEvidence? mappedVisible,
                out string visibleError
            );
            NetherStrategyVisibleMapEvidence? visible = visibleMapped ? mappedVisible : null;

            request = new NetherStrategyEvidenceMapRequest(
                new NetherStrategyEvidenceIdentity(
                    before.RuntimeGeneration,
                    before.RuntimeGeneration,
                    before.EnteredSubsceneGeneration,
                    snapshot.Fingerprint
                ),
                snapshot
            )
            {
                EvidenceVersion = NetherStrategyEvidenceContract.CurrentVersion,
                StrategyMode = settings.StrategyMode,
                ResearchPrimaryFamily = settings.ResearchPrimaryFamily,
                ResearchSecondaryFamily = settings.ResearchSecondaryFamily,
                Party = party,
                PartyUnknownReason = partyError,
                OwnedCodes = codes,
                OwnedCodesUnknownReason = codesError,
                Research = research,
                ResearchUnknownReason = researchError,
                NativeMechanics = mechanics,
                NativeMechanicsUnknownReason = mechanicsError,
                VisibleMap = visible,
                VisibleMapUnknownReason = visibleError,
            };
        }
        catch (Exception ex)
        {
            return NetherRuntimeStrategyEvidenceResult.Failure(
                "strategy-evidence-capture-exception:"
                    + ex.GetType().Name
                    + ":"
                    + ex.Message
            );
        }

        NetherStrategyEvidenceMapResult mapped = NetherStrategyEvidenceMapper.Map(request);
        NetherStrategyEvidenceCaptureBoundary after;
        lock (_gate)
        {
            after = new NetherStrategyEvidenceCaptureBoundary(
                _floorSelectionController,
                _runtimeGeneration,
                _sceneObservedRuntimeGeneration,
                _sceneEnteredRuntimeGeneration
            );
        }
        NetherRuntimeStrategyEvidenceResult accepted = NetherStrategyEvidenceProductionGate.Bind(
            mapped,
            before,
            after,
            snapshot.Fingerprint
        );
        lock (_gate)
        {
            _latestStrategyEvidencePackage = accepted.IsSuccess ? accepted.Package : null;
            _latestStrategySettings = accepted.IsSuccess ? settings : null;
        }
        return accepted;
    }

    public NetherRuntimeCodePolicyEvidenceResult TryCaptureCodePolicyEvidence(
        NetherSnapshot snapshot,
        NetherRuntimeCodeCandidatesResult candidates,
        NetherAutoClimbSettings settings
    )
    {
        if (snapshot == null || settings == null || !candidates.IsSuccess
            || !candidates.IsMasterComplete)
        {
            return NetherRuntimeCodePolicyEvidenceResult.Failure(
                "code-policy-authoritative-input-unavailable"
            );
        }

        // The native result-owned popup is live after FloorSelection has transitioned away and
        // before Result invokes Next. Its party model is authoritative for Code policy, but it
        // cannot satisfy the FloorSelection OnEntered contract used by route planning.
        if (HasActiveBattleResultCodeOwner())
        {
            NetherRuntimeStrategyEvidenceResult battleResultStrategy =
                TryCaptureBattleResultCodeStrategyEvidence(snapshot, settings);
            if (!battleResultStrategy.IsSuccess)
            {
                return NetherRuntimeCodePolicyEvidenceResult.Failure(
                    "battle-result-code-policy-strategy-evidence:" + battleResultStrategy.Detail
                );
            }
            return AssembleCodePolicyEvidence(
                battleResultStrategy.Package!,
                snapshot,
                candidates,
                settings,
                captureFloorRouteEvidence: false
            );
        }

        NetherRuntimeStrategyEvidenceResult strategy = TryCaptureStrategyEvidence(snapshot, settings);
        if (!strategy.IsSuccess)
        {
            return NetherRuntimeCodePolicyEvidenceResult.Failure(
                "code-policy-strategy-evidence:" + strategy.Detail
            );
        }
        return AssembleCodePolicyEvidence(
            strategy.Package!,
            snapshot,
            candidates,
            settings,
            captureFloorRouteEvidence: true
        );
    }

    private bool HasActiveBattleResultCodeOwner()
    {
        lock (_gate)
        {
            return _battleResultCodeGeneration > 0
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked;
        }
    }

    private NetherRuntimeStrategyEvidenceResult TryCaptureBattleResultCodeStrategyEvidence(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        NetherBattleResultCodeEvidenceCaptureBoundary before =
            CaptureBattleResultCodeEvidenceBoundary();
        if (!before.IsUsable
            || before.PartyModel is not Project.Nether.NetherPartyModel partyModel)
        {
            return NetherRuntimeStrategyEvidenceResult.Failure(
                "battle-result-code-evidence-owner-unavailable"
            );
        }

        NetherStrategyEvidenceMapRequest request;
        try
        {
            UserData? userData = Engine.Get<UserData>();
            NetherDataStore? dataStore = userData?.NetherDataStore;
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (dataStore == null
                || masterDataStore == null
                || !TryResolveNetherType(dataStore, out NetherType netherType, popupController: before.PopupController))
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "battle-result-code-evidence-missing-live-store-or-master"
                );
            }
            NetherPointData? pointData = dataStore.GetNetherPointData(netherType);
            if (pointData == null)
            {
                return NetherRuntimeStrategyEvidenceResult.Failure(
                    "battle-result-code-evidence-missing-live-store-or-master"
                );
            }

            bool partyMapped = TryMapStrategyPartyModel(
                partyModel,
                out IReadOnlyList<NetherStrategyPartyMember>? mappedParty,
                out string partyError
            );
            bool codesMapped = TryMapStrategyCodes(
                snapshot,
                masterDataStore,
                out NetherStrategyOwnedCodeEvidence? mappedCodes,
                out string codesError
            );
            bool researchMapped = TryMapStrategyResearch(
                pointData,
                snapshot.Codes,
                out IReadOnlyList<NetherStrategyResearchFamilyState>? mappedResearch,
                out string researchError
            );
            bool mechanicsMapped = NetherNativeMechanicProductionCapture.TryCapture(
                snapshot.Codes,
                masterDataStore,
                out IReadOnlyList<NetherStrategyNativeMechanic>? mappedMechanics,
                out string mechanicsError
            );
            request = new NetherStrategyEvidenceMapRequest(
                new NetherStrategyEvidenceIdentity(
                    before.RuntimeGeneration,
                    before.OwnerGeneration,
                    0,
                    snapshot.Fingerprint
                ),
                snapshot
            )
            {
                EvidenceVersion = NetherStrategyEvidenceContract.CurrentVersion,
                StrategyMode = settings.StrategyMode,
                ResearchPrimaryFamily = settings.ResearchPrimaryFamily,
                ResearchSecondaryFamily = settings.ResearchSecondaryFamily,
                Party = partyMapped ? mappedParty : null,
                PartyUnknownReason = partyError,
                OwnedCodes = codesMapped ? mappedCodes : null,
                OwnedCodesUnknownReason = codesError,
                Research = researchMapped ? mappedResearch : null,
                ResearchUnknownReason = researchError,
                NativeMechanics = mechanicsMapped ? mappedMechanics : null,
                NativeMechanicsUnknownReason = mechanicsError,
                VisibleMap = null,
                VisibleMapUnknownReason =
                    "battle-result-code-visible-map-unavailable-before-floor-scene-rebind",
            };
        }
        catch (Exception ex)
        {
            return NetherRuntimeStrategyEvidenceResult.Failure(
                "battle-result-code-evidence-capture-exception:"
                    + ex.GetType().Name + ":" + ex.Message
            );
        }

        NetherStrategyEvidenceMapResult mapped = NetherStrategyEvidenceMapper.Map(request);
        NetherBattleResultCodeEvidenceCaptureDecision accepted =
            NetherBattleResultCodeEvidenceProductionGate.Evaluate(
                before,
                CaptureBattleResultCodeEvidenceBoundary()
            );
        if (!accepted.IsAccepted)
            return NetherRuntimeStrategyEvidenceResult.Failure(accepted.Detail);
        return mapped.IsMapped && mapped.Package != null
            ? NetherRuntimeStrategyEvidenceResult.Success(mapped.Package)
            : NetherRuntimeStrategyEvidenceResult.Failure(
                "battle-result-code-evidence-map:" + mapped.Detail
            );
    }

    private NetherBattleResultCodeEvidenceCaptureBoundary
        CaptureBattleResultCodeEvidenceBoundary()
    {
        lock (_gate)
        {
            PopupRegistration? registration = _codeSelectPopup;
            bool currentOwner = registration is PopupRegistration popup
                && popup.IsLive
                && popup.OwnerAction == NetherActionKind.BattleSettlement
                && popup.OwnerGeneration == _battleResultCodeGeneration
                && popup.RuntimeGeneration == _runtimeGeneration
                && _battleResultCodeGeneration > 0
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked;
            object? partyModel = null;
            if (currentOwner && registration is PopupRegistration current)
            {
                TryReadMember(current.Controller, "_partyModel", out partyModel);
            }
            long partyModelIdentity = partyModel is Il2CppObjectBase nativeParty
                && nativeParty.Pointer != IntPtr.Zero
                    ? nativeParty.Pointer.ToInt64()
                    : 0;
            return new NetherBattleResultCodeEvidenceCaptureBoundary(
                registration?.Controller,
                registration?.Popup,
                partyModel,
                _runtimeGeneration,
                _battleResultCodeGeneration,
                registration?.Sequence ?? 0,
                currentOwner,
                partyModelIdentity
            );
        }
    }

    private NetherRuntimeCodePolicyEvidenceResult AssembleCodePolicyEvidence(
        NetherStrategyEvidencePackage strategyPackage,
        NetherSnapshot snapshot,
        NetherRuntimeCodeCandidatesResult candidates,
        NetherAutoClimbSettings settings,
        bool captureFloorRouteEvidence
    )
    {
        try
        {
            MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
            if (masterDataStore == null)
            {
                return NetherRuntimeCodePolicyEvidenceResult.Failure(
                    "code-policy-master-store-unavailable"
                );
            }
            Dictionary<long, NetherCodeState> ownedByCodeId = (snapshot.Codes ?? Array.Empty<NetherCodeState>())
                .Where(code => code != null && code.CodeId > 0)
                .GroupBy(code => code.CodeId)
                .ToDictionary(group => group.Key, group => group.First());
            NetherCodeState[] offeredStates = candidates.Candidates
                .Where(candidate => candidate != null)
                .GroupBy(candidate => candidate.CodeId)
                .Select(group => group.First())
                .Select(candidate =>
                {
                    int targetLevel = ownedByCodeId.TryGetValue(candidate.CodeId, out NetherCodeState? owned)
                        && owned.CurrentLevel > 0
                        && owned.CurrentLevel < candidate.MaxLevel
                            ? owned.CurrentLevel + 1
                            : owned != null
                                ? owned.CurrentLevel
                                : 1;
                    return new NetherCodeState(
                        candidate.CodeId,
                        candidate.Family,
                        candidate.AbilityLevel
                    )
                    {
                        Category = candidate.Category,
                        Rarity = candidate.Rarity,
                        Power = candidate.Power,
                        PossessionAmount = targetLevel,
                        MasterEffectType = candidate.MasterEffectType,
                        EffectParameter1 = candidate.EffectParameter1,
                        EffectParameter2 = candidate.EffectParameter2,
                        EffectParameter3 = candidate.EffectParameter3,
                        AbilityAssetId = candidate.AbilityAssetId,
                        PartyCoverageKnown = candidate.PartyCoverageKnown,
                        PartyCoverage = candidate.PartyCoverage,
                        IsHappening = candidate.IsHappening,
                        MaxLevel = candidate.MaxLevel,
                    };
                })
                .ToArray();
            if (!NetherNativeMechanicProductionCapture.TryCapture(
                    offeredStates,
                    masterDataStore,
                    out IReadOnlyList<NetherStrategyNativeMechanic>? mechanics,
                    out string mechanicError
                )
                || mechanics == null)
            {
                return NetherRuntimeCodePolicyEvidenceResult.Failure(
                    "code-policy-offered-mechanics:" + mechanicError
                );
            }

            MNetherFloorBattles[]? nativeBattles = masterDataStore.GetCache<MNetherFloorBattles>();
            MNetherBattleStages[]? nativeStages = masterDataStore.GetCache<MNetherBattleStages>();
            NetherStrategyBattleMasterRow[]? battleRows = nativeBattles?
                .Where(row => row != null)
                .Select(row => new NetherStrategyBattleMasterRow(
                    row.id,
                    row.m_nether_map_floor_id,
                    row.type,
                    row.m_nether_battle_stage_id,
                    row.code_drop_ratio
                ))
                .ToArray();
            NetherCodePolicyBattleStageRow[]? battleStageRows = nativeStages?
                .Where(row => row != null)
                .Select(row => new NetherCodePolicyBattleStageRow(row.id, row.time_limit))
                .ToArray();

            NetherCodePolicyRouteEvidence routeEvidence;
            if (!captureFloorRouteEvidence)
            {
                routeEvidence = battleRows == null || battleStageRows == null
                    ? NetherCodePolicyRouteEvidence.BattleResultBeforeFloorRebind() with
                    {
                        BossDurationUnknownReason = "boss-stage-master-cache-unavailable",
                    }
                    : NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                        snapshot,
                        battleRows,
                        battleStageRows
                    );
            }
            else
            {
                NetherProductionRouteSafetyPlan routePlan = new NetherRouteSafetyProductionCoordinator()
                    .Plan(
                        snapshot,
                        settings.EffectiveMaxDepth(snapshot.RunKind),
                        settings,
                        TryCaptureRouteSafety(snapshot.Floors),
                        TryCaptureInteractivePreEntryInputs(snapshot, settings)
                    );
                routeEvidence = battleRows == null || battleStageRows == null
                    ? NetherCodePolicyRouteEvidenceMapper.Map(snapshot, routePlan)
                    : NetherCodePolicyRouteEvidenceMapper.Map(
                        snapshot,
                        routePlan,
                        battleRows,
                        battleStageRows
                    );
            }
            NetherRuntimeCodePolicyEvidenceResult assembled = NetherCodePolicyEvidenceAssembler.Assemble(
                strategyPackage,
                snapshot,
                candidates.Candidates,
                mechanics,
                settings,
                routeEvidence
            );
            return assembled.IsSuccess
                ? assembled with { StrategyAudit = strategyPackage.EvidenceAudit }
                : assembled;
        }
        catch (Exception ex)
        {
            return NetherRuntimeCodePolicyEvidenceResult.Failure(
                "code-policy-evidence-capture-exception:"
                    + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    /// <summary>
    /// Reproduces only the packaged UI's GetBuffTargetCount projection.  Native code proves that
    /// this count is multiplied by MNetherCodes.power for display; it does not prove that every
    /// counted member satisfies the ability's runtime Target/Situations trigger.  The capture is
    /// optional and is accepted only while the exact popup owner remains unchanged before and
    /// after every native call.
    /// </summary>
    private bool TryGetNativeCodeDisplayCoverage(
        PopupRegistration expected,
        long codeId,
        int codeLevel,
        out int coverage
    )
    {
        coverage = 0;
        Project.Nether.NetherPartyModel? partyModel;
        lock (_gate)
        {
            if (!IsSameCurrentCodeOfferRegistration(expected)
                || !TryReadMember(expected.Controller, "_partyModel", out object? rawPartyModel)
                || rawPartyModel is not Project.Nether.NetherPartyModel mappedPartyModel)
            {
                return false;
            }
            partyModel = mappedPartyModel;
        }

        try
        {
            var characters = partyModel.GetValidCharacterModels();
            Project.Nether.NetherCodeModel? codeModel =
                Project.Nether.NetherCodeModel.CreateModel(codeId, codeLevel);
            if (characters == null || codeModel == null)
                return false;

            int mappedCoverage = Project.Nether.NetherAbyssCodePowerCalculator.GetBuffTargetCount(
                codeModel,
                characters
            );
            if (mappedCoverage < 0)
                return false;

            lock (_gate)
            {
                if (!IsSameCurrentCodeOfferRegistration(expected))
                    return false;
            }
            coverage = mappedCoverage;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Requires the bridge lock; compares the complete immutable popup owner identity.</summary>
    private bool IsSameCurrentCodeOfferRegistration(PopupRegistration expected) =>
        _codeSelectPopup is PopupRegistration current
        && current.IsLive
        && ReferenceEquals(current.Controller, expected.Controller)
        && ReferenceEquals(current.Popup, expected.Popup)
        && current.RuntimeGeneration == expected.RuntimeGeneration
        && current.OwnerAction == expected.OwnerAction
        && current.OwnerGeneration == expected.OwnerGeneration
        && current.Sequence == expected.Sequence
        && IsCurrentFloorOwnedPopup(current);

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

    public NetherNativeActionResult Reconcile()
    {
        return BeginGetOnlyRefresh();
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

    public NetherRuntimePopupResult TryGetBattleResultCodePopup()
    {
        PopupRegistration? registration;
        PopupRegistration? codeListRegistration;
        long generation;
        long runtimeGeneration;
        long observedSequence;
        bool hasStandaloneOverflow;
        lock (_gate)
        {
            registration = _codeSelectPopup;
            codeListRegistration = _codeListPopup;
            generation = _battleResultCodeGeneration;
            runtimeGeneration = _runtimeGeneration;
            observedSequence = _battleResultCodeObservedSequence;
            hasStandaloneOverflow = codeListRegistration.HasValue
                && IsStandaloneCodeOverflowReplacePopup(
                    codeListRegistration.Value,
                    NetherActionKind.BattleSettlement,
                    generation
                );
        }
        PopupRegistration candidate = registration.GetValueOrDefault();
        NetherOwnedCodePopupRegistrationDecision readiness =
            NetherOwnedCodePopupRegistrationReadiness.Evaluate(
                "battle-result-code",
                runtimeGeneration,
                NetherActionKind.BattleSettlement,
                generation,
                observedSequence,
                registration.HasValue,
                candidate.IsLive,
                candidate.RuntimeGeneration,
                candidate.OwnerAction,
                candidate.OwnerGeneration,
                candidate.Sequence
            );
        if (readiness.IsReady)
            return TryMapPopupRegistration(candidate);
        if (hasStandaloneOverflow && codeListRegistration.HasValue)
            return TryMapPopupRegistration(codeListRegistration.Value);
        if (readiness.IsAwaiting)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext
                {
                    Kind = NetherRuntimePopupKind.CodeOffer,
                    RuntimeGeneration = runtimeGeneration,
                    OwnerAction = NetherActionKind.BattleSettlement,
                    OwnerGeneration = generation,
                    Sequence = 0,
                },
                readiness.Detail
            );
        }
        return NetherRuntimePopupResult.Failure(readiness.Detail);
    }

    public NetherNativeActionResult InvokeBattleResultCode(
        NetherRuntimePopupContext popup,
        NetherPlannedAction action
    )
    {
        NetherNativeActionResult result = InvokeOwnedPopup(
            new NetherPlannedAction(NetherActionKind.BattleSettlement),
            popup,
            action
        );
        NetherAutoClimbController.LogDiagnostic(
            "battle-result-code-native",
            new("stage", "invoke"),
            new("action", action.Kind.ToString()),
            new("codeId", action.CodeId.ToString()),
            new("replaceCodeId", action.ReplaceCodeId.ToString()),
            new("ownerGeneration", popup.OwnerGeneration.ToString()),
            new("sequence", popup.Sequence.ToString()),
            new("decisionEpoch", popup.DecisionEpoch.ToString()),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail)
        );
        return result;
    }

    public NetherBattleResultCodeNativeStep PollBattleResultCodeNative()
    {
        lock (_gate)
        {
            NetherOwnedPopupStageParentGate staged = PumpOwnedPopupStagesBeforeParent();
            if (!staged.MayPollParent)
            {
                if (staged.Native.Kind == NetherNativeActionResultKind.Started
                    && string.Equals(
                        staged.Native.Detail,
                        "code-reload-fresh-offer-ready",
                        StringComparison.Ordinal
                    ))
                {
                    return LogBattleResultCodeNativeStep(
                        NetherBattleResultCodeNativeStep.ReloadReady(staged.Native.Detail)
                    );
                }
                return LogBattleResultCodeNativeStep(
                    staged.Native.Kind == NetherNativeActionResultKind.Started
                        ? NetherBattleResultCodeNativeStep.Pending(staged.Native.Detail)
                        : staged.Native.Kind == NetherNativeActionResultKind.BindingUnavailable
                            ? NetherBattleResultCodeNativeStep.BindingUnavailable(staged.Native.Detail)
                            : NetherBattleResultCodeNativeStep.Faulted(staged.Native.Detail)
                );
            }

            if (_standaloneOverflowStage != StandaloneOverflowReplaceStage.Idle)
            {
                NetherNativeActionResult overflow = PollStandaloneCodeOverflowReplace();
                return LogBattleResultCodeNativeStep(overflow.Kind switch
                {
                    NetherNativeActionResultKind.Started =>
                        NetherBattleResultCodeNativeStep.Pending(overflow.Detail),
                    NetherNativeActionResultKind.Completed =>
                        NetherBattleResultCodeNativeStep.ReloadReady("code-overflow-replace-completed"),
                    NetherNativeActionResultKind.BindingUnavailable =>
                        NetherBattleResultCodeNativeStep.BindingUnavailable(overflow.Detail),
                    _ => NetherBattleResultCodeNativeStep.Faulted(overflow.Detail),
                });
            }

            if (_codeSelectionFlow.Stage is not (
                    NetherCodeSelectionNativeStage.Idle
                    or NetherCodeSelectionNativeStage.Completed
                ) || _codeSelectionTask != null)
            {
                NetherNativeActionResult selected = PollCodeSelectionFlow();
                return LogBattleResultCodeNativeStep(selected.Kind switch
                {
                    NetherNativeActionResultKind.Started =>
                        NetherBattleResultCodeNativeStep.Pending(selected.Detail),
                    NetherNativeActionResultKind.Completed =>
                        NetherBattleResultCodeNativeStep.Completed(selected.Detail),
                    NetherNativeActionResultKind.BindingUnavailable =>
                        NetherBattleResultCodeNativeStep.BindingUnavailable(selected.Detail),
                    _ => NetherBattleResultCodeNativeStep.Faulted(selected.Detail),
                });
            }

            return LogBattleResultCodeNativeStep(
                NetherBattleResultCodeNativeStep.Completed("battle-result-code-native-terminal")
            );
        }
    }

    public NetherRuntimeSnapshotResult TryCaptureRecoveredCodeSnapshot() =>
        TryCaptureSnapshot();

    public NetherRuntimeCodePolicyEvidenceResult TryCaptureRecoveredCodePolicyEvidence(
        NetherSnapshot snapshot,
        NetherRuntimeCodeCandidatesResult candidates,
        NetherAutoClimbSettings settings
    ) => TryCaptureCodePolicyEvidence(snapshot, candidates, settings);

    public NetherRuntimeCodeCandidatesResult TryGetRecoveredCodeCandidates() =>
        TryGetCodeCandidates();

    public NetherRuntimePopupResult TryGetRecoveredCodePopup()
    {
        PopupRegistration? registration;
        PopupRegistration? codeListRegistration;
        long generation;
        long runtimeGeneration;
        long observedSequence;
        bool hasStandaloneOverflow;
        lock (_gate)
        {
            registration = _codeSelectPopup;
            codeListRegistration = _codeListPopup;
            generation = _startStatusCodeGeneration;
            runtimeGeneration = _runtimeGeneration;
            observedSequence = _recoveredCodeObservedSequence;
            hasStandaloneOverflow = codeListRegistration.HasValue
                && IsStandaloneCodeOverflowReplacePopup(
                    codeListRegistration.Value,
                    NetherActionKind.RecoveredCodeOffer,
                    generation
                );
        }
        PopupRegistration candidate = registration.GetValueOrDefault();
        NetherOwnedCodePopupRegistrationDecision readiness =
            NetherOwnedCodePopupRegistrationReadiness.Evaluate(
                "recovered-code",
                runtimeGeneration,
                NetherActionKind.RecoveredCodeOffer,
                generation,
                observedSequence,
                registration.HasValue,
                candidate.IsLive,
                candidate.RuntimeGeneration,
                candidate.OwnerAction,
                candidate.OwnerGeneration,
                candidate.Sequence
            );
        if (readiness.IsReady)
            return TryMapPopupRegistration(candidate);
        if (hasStandaloneOverflow && codeListRegistration.HasValue)
            return TryMapPopupRegistration(codeListRegistration.Value);
        if (readiness.IsAwaiting)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext
                {
                    Kind = NetherRuntimePopupKind.CodeOffer,
                    RuntimeGeneration = runtimeGeneration,
                    OwnerAction = NetherActionKind.RecoveredCodeOffer,
                    OwnerGeneration = generation,
                    Sequence = 0,
                },
                readiness.Detail
            );
        }
        return NetherRuntimePopupResult.Failure(readiness.Detail);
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

    public NetherNativeActionResult InvokeRecoveredCode(
        NetherRuntimePopupContext popup,
        NetherPlannedAction action
    )
    {
        NetherNativeActionResult result = InvokeOwnedPopup(
            new NetherPlannedAction(NetherActionKind.RecoveredCodeOffer),
            popup,
            action
        );
        NetherAutoClimbController.LogDiagnostic(
            "recovered-code-native",
            new("stage", "invoke"),
            new("action", action.Kind.ToString()),
            new("codeId", action.CodeId.ToString()),
            new("replaceCodeId", action.ReplaceCodeId.ToString()),
            new("ownerGeneration", popup.OwnerGeneration.ToString()),
            new("sequence", popup.Sequence.ToString()),
            new("decisionEpoch", popup.DecisionEpoch.ToString()),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail)
        );
        return result;
    }

    public NetherBattleResultCodeNativeStep PollRecoveredCodeNative()
    {
        NetherBattleResultCodeNativeStep step = PollBattleResultCodeNative();
        if (_recoveredCodeDiagnosticGate.ShouldEmit(
                "native",
                step.Kind + "|" + step.Detail
            ))
        {
            NetherAutoClimbController.LogDiagnostic(
                "recovered-code-native",
                new("stage", "poll"),
                new("outcome", step.Kind.ToString()),
                new("detail", step.Detail)
            );
        }
        return step;
    }

    public NetherNativeActionResult PollRecoveredCodeParent()
    {
        NetherStartStatusParentObservation observation;
        long generation;
        lock (_gate)
        {
            generation = _startStatusCodeGeneration;
            if (generation <= 0
                || !_startStatusParentCapture.TryGetParentObservation(
                    _floorSelectionController,
                    out observation
                ))
            {
                return NetherNativeActionResult.BindingUnavailable(
                    "recovered-code-parent-owner-lost"
                );
            }

            if (_recoveredFloorEventSequenceTaskFlow.IsActive)
            {
                NetherNativeActionResult trailing = ConfirmRecoveredFloorEventTrailingPopups();
                if (trailing.Kind != NetherNativeActionResultKind.Completed)
                    return trailing;
            }
        }

        NetherNativeActionResult result = observation.State switch
        {
            NetherStartStatusParentState.Completed =>
                NetherNativeActionResult.Completed(observation.Detail),
            NetherStartStatusParentState.Faulted =>
                NetherNativeActionResult.UnknownOutcome(observation.Detail),
            _ => NetherNativeActionResult.Started(observation.Detail),
        };
        if (_recoveredCodeDiagnosticGate.ShouldEmit(
                "parent",
                generation + "|" + result.Kind + "|" + result.Detail
            ))
        {
            NetherAutoClimbController.LogDiagnostic(
                "recovered-code-parent",
                new("ownerGeneration", generation.ToString()),
                new("outcome", result.Kind.ToString()),
                new("detail", result.Detail)
            );
        }
        return result;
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

    public NetherNativeActionResult BeginRecoveredCodeRefresh()
    {
        NetherNativeActionResult result = BeginGetOnlyRefresh();
        NetherAutoClimbController.LogDiagnostic(
            "recovered-code-refresh",
            new("stage", "begin"),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail)
        );
        return result;
    }

    public NetherNativeActionResult PollRecoveredCodeRefresh()
    {
        NetherNativeActionResult result = PollGetOnlyRefresh();
        if (_recoveredCodeDiagnosticGate.ShouldEmit(
                "refresh",
                result.Kind + "|" + result.Detail
            ))
        {
            NetherAutoClimbController.LogDiagnostic(
                "recovered-code-refresh",
                new("stage", "poll"),
                new("outcome", result.Kind.ToString()),
                new("detail", result.Detail)
            );
        }
        return result;
    }

    public NetherRuntimeSnapshotResult TryCaptureRecoveredCodeAppliedSnapshot() =>
        TryCaptureSnapshot();

    public void CompleteRecoveredCodeOffer()
    {
        long generation;
        lock (_gate)
        {
            generation = _startStatusCodeGeneration;
            ClearRecoveredCodeOfferCore();
            ResetRecoveredFloorEventFlow();
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "recovered-code-owner-completed"),
            new("ownerGeneration", generation.ToString())
        );
    }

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
            NetherAutoClimbController.LogDiagnostic(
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

    private NetherBattleResultCodeNativeStep LogBattleResultCodeNativeStep(
        NetherBattleResultCodeNativeStep step
    )
    {
        if (_battleResultCodeDiagnosticGate.ShouldEmit(
                "native",
                step.Kind + "|" + step.Detail
            ))
        {
            NetherAutoClimbController.LogDiagnostic(
                "battle-result-code-native",
                new("stage", "poll"),
                new("outcome", step.Kind.ToString()),
                new("detail", step.Detail)
            );
        }
        return step;
    }

    public NetherNativeActionResult Invoke(NetherPlannedAction action) => action.Kind switch
    {
        NetherActionKind.Reconcile => Reconcile(),
        NetherActionKind.StartRun => StartRun(action),
        NetherActionKind.SelectFloor => SelectFloor(action),
        NetherActionKind.SelectEventOption => SelectEventOption(action),
        NetherActionKind.LeaveShop => LeaveShop(),
        // A buy has no safe standalone semantics: it must retain its SelectFloor parent,
        // exact popup close delegate, and child task.  Recovered/direct Wait paths therefore
        // fail closed instead of bypassing the staged owner contract.
        NetherActionKind.BuyShopItem => NetherNativeActionResult.BindingUnavailable("shop-buy-requires-owned-floor-parent"),
        NetherActionKind.SelectCode => SelectCode(action),
        // A reroll must retain the registered SelectFloor owner and same-popup epoch.  Direct
        // recovered Wait paths cannot prove that, so they pause rather than call RerollAsync.
        NetherActionKind.ReloadCode => NetherNativeActionResult.BindingUnavailable("reload-code-requires-owned-floor-parent"),
        // The exact cancel task is correlated to an owned SelectFloor parent.  Direct recovered
        // Wait state has no such task/owner evidence and must not start that native mutation.
        NetherActionKind.KeepCode => NetherNativeActionResult.BindingUnavailable("keep-code-requires-owned-floor-parent"),
        NetherActionKind.CodeOverflowReplace => ExecuteStandaloneCodeOverflowReplace(action),
        NetherActionKind.Continue => Continue(action),
        NetherActionKind.FinishAtCheckpoint => FinishAtCheckpoint(),
        _ => NetherNativeActionResult.Rejected("unsupported-native-action:" + action.Kind),
    };

    private NetherNativeActionResult StartRun(NetherPlannedAction action) =>
        NetherStartRunNativeBinding.Invoke(action, InvokeStartRunNative);

    private NetherNativeActionResult InvokeStartRunNative(NetherStartRunNativeRequest request)
    {
        // Fresh 2026-12-21 Cpp2IL evidence for the current packaged client:
        // NetherUtility's party transition has the exact positional contract
        // (netherType, partyNo, useTicket, startFloorLevel, difficultyLevel, ct).
        // FloorLevelSelect.SubViewController.TransitionPartyTopScene proves difficultyLevel=0
        // for Nether1 and panel-selected difficultyLevel for Nether2.
        UserData? userData = Engine.Get<UserData>();
        if (!TryResolveNetherType(userData?.NetherDataStore, out NetherType netherType))
            return NetherNativeActionResult.BindingUnavailable("native-run-start-missing-nether-type");
        if (netherType is not (NetherType.Nether1 or NetherType.Nether2))
        {
            return NetherNativeActionResult.Rejected(
                "unsupported-nether-type-for-start-run:" + netherType
            );
        }

        Type controllerType = typeof(Project.Nether.NetherUtility);
        if (!TryResolveExactMethod(
                controllerType,
                NetherNativeBindingCatalog.StartRun.Method,
                StaticFlags,
                out string error,
                out MethodInfo? method
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "native-run-start-binding:" + error
            );
        }

        try
        {
            NetherStartRunNativeInvocation invocation =
                NetherStartRunNativeBinding.ToNativeInvocation(request);
            int startFloorLevel = netherType == NetherType.Nether2 ? 0 : invocation.StartFloorLevel;
            int difficultyLevel = netherType == NetherType.Nether2 ? invocation.DifficultyLevel : 0;
            object? task = method!.Invoke(
                null,
                new object[]
                {
                    netherType,
                    invocation.PartyNumber,
                    invocation.UseTicket,
                    startFloorLevel,
                    difficultyLevel,
                    new CancellationToken(),
                }
            );
            RegisterNativeActionTask(task);
            return task == null
                ? NetherNativeActionResult.BindingUnavailable("native-run-start-task-unavailable")
                : NetherNativeActionResult.Started(
                    "native-run-start-floor:" + request.StartFloorLevel
                );
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(
                FormatInvocationException("run-start", ex)
            );
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome(
                "native-run-start-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    public bool TryBeginContinueSceneHandoff(out long ownerGeneration)
    {
        lock (_gate)
        {
            ownerGeneration = 0;
            if (_floorSelectionController == null || _runtimeGeneration < 1)
                return false;

            // This is per-action evidence.  It is reset before the native callback so the
            // following exact ISubService.Terminate belongs to this continuation, and stays
            // latched through the later new-controller registration for the coordinator.
            if (!_continueSceneTransition.Begin(_runtimeGeneration))
                return false;

            ownerGeneration = _continueSceneTransition.OwnerGeneration;
            return ownerGeneration > 0;
        }
    }

    public NetherNativeActionResult PollContinueParent()
    {
        lock (_gate)
        {
            if (_continueSceneTransition.IsSettledBySceneTransition)
            {
                return NetherNativeActionResult.Completed(
                    "checkpoint-native-flow-completed-by-scene-transition"
                );
            }

            if (_pendingCheckpointAction?.Kind != NetherActionKind.Continue)
                return NetherNativeActionResult.BindingUnavailable("missing-continue-native-parent");

            // PollCheckpointFlow drives only the already-started exact controller sequence
            // (Continue/Skip/Boost/Return and its parent UniTask); it never starts a second action.
            return PollCheckpointFlow();
        }
    }

    public NetherNativeActionResult PollNativeFlow()
    {
        lock (_gate)
        {
            if (_floorParentAction != null)
                return PollFloorParentNativeFlow();

            if (_pendingCheckpointAction != null)
                return PollCheckpointFlow();

            if (_recoveredFloorEventSequenceTaskFlow.IsActive)
            {
                NetherNativeActionResult treasureConfirm = ConfirmTreasurePopupIfNeeded(
                    recovered: true
                );
                if (treasureConfirm.Kind != NetherNativeActionResultKind.Completed)
                {
                    if (treasureConfirm.Kind != NetherNativeActionResultKind.Started)
                        ResetRecoveredFloorEventFlow();
                    return treasureConfirm;
                }

                NetherNativeActionResult trailing = ConfirmRecoveredFloorEventTrailingPopups();
                if (trailing.Kind != NetherNativeActionResultKind.Completed)
                    return trailing;

                NetherNativeActionResult recovered = _recoveredFloorEventSequenceTaskFlow.Pump(
                    PollResultTask
                );
                if (recovered.Kind != NetherNativeActionResultKind.Started)
                    ResetRecoveredFloorEventFlow();
                return recovered;
            }

            if (_codeSelectionFlow.Stage is not (NetherCodeSelectionNativeStage.Idle or NetherCodeSelectionNativeStage.Completed)
                || _codeSelectionTask != null)
            {
                return PollCodeSelectionFlow();
            }

            if (_standaloneOverflowStage != StandaloneOverflowReplaceStage.Idle)
                return PollStandaloneCodeOverflowReplace();

            if (_standaloneCodeAckPopup != null)
            {
                NetherNativeActionResult ack = ConfirmStandaloneCodeAckPopupIfNeeded(recovered: true);
                if (ack.Kind != NetherNativeActionResultKind.Completed)
                    return ack;
            }

            if (_erosionCautionPopup != null)
            {
                NetherNativeActionResult caution = CancelErosionCautionPopupIfNeeded(recovered: true);
                if (caution.Kind != NetherNativeActionResultKind.Completed)
                    return caution;
            }

            if (_resultScene.HasResultEvidence)
                return ToNativeResult(_resultScene.Pump(PollResultTask));

            if (_readOnlyRefreshTask != null)
            {
                NetherNativeActionResult result = PollResultTask(_readOnlyRefreshTask);
                if (result.Kind != NetherNativeActionResultKind.Started)
                    _readOnlyRefreshTask = null;
                return result;
            }

            if (_nativeActionTask != null)
            {
                NetherNativeActionResult result = PollResultTask(_nativeActionTask);
                if (result.Kind != NetherNativeActionResultKind.Started)
                    _nativeActionTask = null;
                return result;
            }
        }

        return NetherNativeActionResult.Completed("no-pending-native-flow");
    }

    private NetherNativeActionResult PollFloorParentNativeFlow()
    {
        NetherNativeActionResult treasureConfirm = ConfirmTreasurePopupIfNeeded(
            recovered: false
        );
        if (treasureConfirm.Kind != NetherNativeActionResultKind.Completed)
            return treasureConfirm;

        NetherNativeActionResult contentConfirm = ConfirmContentAcquiredPopupIfNeeded(
            recovered: false
        );
        if (contentConfirm.Kind != NetherNativeActionResultKind.Completed)
            return contentConfirm;

        NetherOwnedPopupStageParentGate ownedStage = PumpOwnedPopupStagesBeforeParent();
        if (!ownedStage.MayPollParent)
        {
            // RerollAsync retains the same popup, but its shared entry gate returns a strictly
            // newer epoch before the parent may be observed.  RuntimeFlow must redispatch
            // Select/Keep from that fresh offer first.
            return ownedStage.Native;
        }

        // Code confirmation has its own native task because the Receive callback enters a
        // replacement popup before the original OnFloorClickedEventAsync parent can finish.
        if (_codeSelectionFlow.Stage is not (NetherCodeSelectionNativeStage.Idle or NetherCodeSelectionNativeStage.Completed)
            || _codeSelectionTask != null)
        {
            NetherNativeActionResult code = PollCodeSelectionFlow();
            if (code.Kind != NetherNativeActionResultKind.Completed)
                return code;
        }

        // The native floor-event sequence can register this acknowledgement while a Code Offer
        // Keep/Cancel task is still Pending.  PopupService must finish that earlier transition
        // before its one-shot Hint close callback is claimed, otherwise the visible Hint can
        // remain open with no safe retry path.
        NetherNativeActionResult hintConfirm = ConfirmFloorEventHintPopupIfNeeded(
            recovered: false
        );
        if (hintConfirm.Kind != NetherNativeActionResultKind.Completed)
            return hintConfirm;

        // Fresh native PlayFloorEventEffectSequenceAsync awaits the normal result hint before
        // CheckWithOpenErosionPointNotificationPopupAsync, so preserve that exact child order.
        NetherNativeActionResult erosionNotificationConfirm =
            ConfirmErosionPointNotificationPopupIfNeeded(recovered: false);
        if (erosionNotificationConfirm.Kind != NetherNativeActionResultKind.Completed)
            return erosionNotificationConfirm;

        NetherNativeActionResult erosionCautionCancel =
            CancelErosionCautionPopupIfNeeded(recovered: false);
        if (erosionCautionCancel.Kind != NetherNativeActionResultKind.Completed)
            return erosionCautionCancel;

        NetherNativeActionResult standaloneCodeAck =
            ConfirmStandaloneCodeAckPopupIfNeeded(recovered: false);
        if (standaloneCodeAck.Kind != NetherNativeActionResultKind.Completed)
            return standaloneCodeAck;

        NetherNativeActionResult standaloneOverflow =
            PollStandaloneCodeOverflowReplace();
        if (standaloneOverflow.Kind != NetherNativeActionResultKind.Completed)
            return standaloneOverflow;

        // Event/Treasure callbacks can be UniTask.Void.  Do not treat their return as a
        // settlement: wait for the owning floor parent task below.
        if (_nativeActionTask != null)
        {
            NetherNativeActionResult child = PollResultTask(_nativeActionTask);
            if (child.Kind == NetherNativeActionResultKind.Started)
                return child;
            _nativeActionTask = null;
            if (child.Kind != NetherNativeActionResultKind.Completed)
                return child;
        }

        return PollFloorParentTask();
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

    private static bool TryInvokeAnimatorIsState(
        object animator,
        int stateHash,
        int layerIndex,
        string errorPrefix,
        out bool isState,
        out string error
    )
    {
        isState = false;
        error = string.Empty;
        Type? animatorExtensions = ResolveLoadedType(
            NetherNativeBindingCatalog.AnimatorIsState.TypeName
        );
        if (animatorExtensions == null)
        {
            error = "missing-animator-extensions-type";
            return false;
        }
        if (!TryResolveExactMethod(
                animatorExtensions,
                NetherNativeBindingCatalog.AnimatorIsState.Method,
                StaticFlags,
                out error,
                out MethodInfo? isStateMethod
            ))
        {
            return false;
        }

        try
        {
            isState = (bool)isStateMethod!.Invoke(null, new[] { animator, (object)stateHash, layerIndex })!;
            return true;
        }
        catch (TargetInvocationException ex)
        {
            error = FormatInvocationException(errorPrefix, ex);
            return false;
        }
        catch (Exception ex)
        {
            error = errorPrefix + "-exception:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
    }

    private static bool TryReadAnimatorProgress(
        object animator,
        int layerIndex,
        out bool isInTransition,
        out float normalizedTime,
        out string error
    )
    {
        isInTransition = false;
        normalizedTime = 0f;
        error = string.Empty;
        Type animatorType = animator.GetType();
        if (!TryResolveExactMethod(
                animatorType,
                NetherNativeBindingCatalog.AnimatorIsInTransition.Method,
                InstanceFlags,
                out error,
                out MethodInfo? isInTransitionMethod
            )
            || !TryResolveExactMethod(
                animatorType,
                NetherNativeBindingCatalog.AnimatorGetCurrentStateInfo.Method,
                InstanceFlags,
                out error,
                out MethodInfo? stateInfoMethod
            ))
        {
            return false;
        }

        try
        {
            isInTransition = (bool)isInTransitionMethod!.Invoke(animator, new object[] { layerIndex })!;
            object? stateInfo = stateInfoMethod!.Invoke(animator, new object[] { layerIndex });
            if (stateInfo == null
                || !TryReadMember(
                    stateInfo,
                    NetherNativeBindingCatalog.AnimatorNormalizedTimeMember,
                    out object? rawNormalized
                )
                || rawNormalized == null)
            {
                error = "missing-animator-normalized-time";
                return false;
            }
            normalizedTime = Convert.ToSingle(rawNormalized, System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
        catch (TargetInvocationException ex)
        {
            error = FormatInvocationException("animator-progress-check", ex);
            return false;
        }
        catch (Exception ex)
        {
            error = "animator-progress-check-exception:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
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
        NetherAutoClimbController.LogDiagnostic(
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
            NetherAutoClimbController.LogDiagnostic(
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
        NetherAutoClimbController.LogDiagnostic(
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
            NetherAutoClimbController.LogDiagnostic(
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
        NetherAutoClimbController.LogDiagnostic(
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
            NetherAutoClimbController.LogDiagnostic(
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
        NetherAutoClimbController.LogDiagnostic(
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

    private NetherNativeActionResult ExecuteStandaloneCodeOverflowReplace(NetherPlannedAction action)
    {
        PopupRegistration? registration;
        lock (_gate)
        {
            registration = _codeListPopup;
            if (_standaloneOverflowStage != StandaloneOverflowReplaceStage.Idle
                && registration is PopupRegistration active
                && active.Sequence == _standaloneOverflowListSequence)
            {
                return PollStandaloneCodeOverflowReplace();
            }
        }
        if (registration is not PopupRegistration current
            || !current.IsLive
            || !TryReadCodeListPopupType(current.Controller, out int popupType)
            || popupType != 2)
        {
            return NetherNativeActionResult.BindingUnavailable("missing-standalone-code-overflow-replace-popup");
        }
        NetherNativeActionResult initialization;
        lock (_gate)
            initialization = PollCodeListInitializationTask(current);
        if (initialization.Kind != NetherNativeActionResultKind.Completed)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "code-list-not-initialized:" + initialization.Detail
            );
        }
        if (action.ReplaceCodeId <= 0 || action.CodeId <= 0 || action.ReplaceCodeId == action.CodeId)
            return NetherNativeActionResult.Rejected("invalid-code-overflow-replace-ids");
        if (!TryReadMember(current.Controller, "_afterMNetherCodeId", out object? rawAfter)
            || rawAfter == null
            || !TryConvertInt64(rawAfter, out long afterCodeId)
            || afterCodeId != action.CodeId)
        {
            return NetherNativeActionResult.BindingUnavailable("code-overflow-replace-after-id-mismatch");
        }
        if (!TryCanSelectAsReplaceRemoveTarget(current.Controller, action.ReplaceCodeId))
            return NetherNativeActionResult.Rejected("code-overflow-replace-target-not-removable:" + action.ReplaceCodeId);
        if (!TryFindCodeListSelection(current.Controller, action.ReplaceCodeId, out int tabIndex, out int modelIndex, out string mapError))
            return NetherNativeActionResult.BindingUnavailable(mapError);
        if (!TryReadMember(current.Popup, "_tabGroupView", out object? rawTabGroup) || rawTabGroup == null)
            return NetherNativeActionResult.BindingUnavailable("missing-code-overflow-replace-tab-group");

        NetherNativeActionResult activate = TryInvokeExact(
            rawTabGroup,
            NetherNativeBindingCatalog.TabGroupUpdate.Method,
            new object[] { tabIndex },
            "activate-code-overflow-replace-tab",
            registerNativeActionTask: false
        );
        if (activate.Kind != NetherNativeActionResultKind.Started)
            return activate;
        lock (_gate)
        {
            _standaloneOverflowStage = StandaloneOverflowReplaceStage.AwaitingTabActivation;
            _standaloneOverflowListSequence = current.Sequence;
            _standaloneOverflowAfterCodeId = action.CodeId;
            _standaloneOverflowRemoveCodeId = action.ReplaceCodeId;
            _standaloneOverflowTabIndex = tabIndex;
            _standaloneOverflowModelIndex = modelIndex;
            _standaloneOverflowTabActivationPolls = 0;
            _standaloneOverflowTabGroup = rawTabGroup;
            _standaloneOverflowController = current.Controller;
            _codeReplacementConfirmPopup = null;
            _codeReplacementCompletePopup = null;
            _codeReplacementConfirmPopupWait.Clear();
            _codeReplacementCompletePopupWait.Clear();
        }
        return NetherNativeActionResult.Started("awaiting-standalone-overflow-tab-activation");
    }

    private NetherNativeActionResult PollStandaloneCodeOverflowReplace()
    {
        StandaloneOverflowReplaceStage stage;
        long afterCodeId;
        long removeCodeId;
        int tabIndex;
        int modelIndex;
        object? tabGroup;
        object? controller;
        PopupRegistration? confirmPopup;
        PopupRegistration? completePopup;
        lock (_gate)
        {
            stage = _standaloneOverflowStage;
            if (stage == StandaloneOverflowReplaceStage.Idle)
                return NetherNativeActionResult.Completed("no-standalone-overflow-replace");
            afterCodeId = _standaloneOverflowAfterCodeId;
            removeCodeId = _standaloneOverflowRemoveCodeId;
            tabIndex = _standaloneOverflowTabIndex;
            modelIndex = _standaloneOverflowModelIndex;
            tabGroup = _standaloneOverflowTabGroup;
            controller = _standaloneOverflowController;
            confirmPopup = _codeReplacementConfirmPopup;
            completePopup = _codeReplacementCompletePopup;
        }

        switch (stage)
        {
            case StandaloneOverflowReplaceStage.AwaitingTabActivation:
                if (tabGroup == null || controller == null)
                    return NetherNativeActionResult.BindingUnavailable("missing-standalone-overflow-tab-group");
                if (!TryReadInt32(tabGroup, "CurrentIndex", out int currentTabIndex) || currentTabIndex != tabIndex)
                {
                    bool timedOut;
                    lock (_gate)
                    {
                        _standaloneOverflowTabActivationPolls++;
                        timedOut = _standaloneOverflowTabActivationPolls >= MaxStandaloneOverflowTabActivationPolls;
                        if (timedOut)
                            ResetStandaloneOverflowReplaceState();
                    }
                    return timedOut
                        ? NetherNativeActionResult.BindingUnavailable("standalone-code-overflow-tab-activation-timeout")
                        : NetherNativeActionResult.Started("awaiting-standalone-overflow-tab-activation");
                }

                NetherNativeActionResult thumbnail = TryInvokeExact(
                    controller,
                    NetherNativeBindingCatalog.CodeListThumbnail.Method,
                    new object[] { modelIndex },
                    "select-code-overflow-replace-thumbnail",
                    registerNativeActionTask: false
                );
                if (thumbnail.Kind != NetherNativeActionResultKind.Started)
                    return thumbnail;
                lock (_gate)
                {
                    _codeReplacementConfirmPopup = null;
                    _codeReplacementCompletePopup = null;
                    _codeReplacementConfirmPopupWait.Clear();
                    _codeReplacementCompletePopupWait.Clear();
                }
                NetherNativeActionResult replace = TryInvokeExact(
                    controller,
                    NetherNativeBindingCatalog.CodeListReplace.Method,
                    Array.Empty<object>(),
                    "confirm-code-overflow-replace",
                    registerNativeActionTask: false
                );
                if (replace.Kind != NetherNativeActionResultKind.Started)
                    return replace;
                lock (_gate)
                    _standaloneOverflowStage = StandaloneOverflowReplaceStage.AwaitingReplaceConfirmPopup;
                return NetherNativeActionResult.Started("awaiting-standalone-overflow-confirm-popup");

            case StandaloneOverflowReplaceStage.AwaitingReplaceConfirmPopup:
                if (confirmPopup is not PopupRegistration confirm || !confirm.IsLive)
                    return _codeReplacementConfirmPopupWait.AwaitRegistration("standalone-code-overflow-confirm");
                if (!TryReadInt(confirm.Controller, "_beforeMNetherCodeId", out long beforeId)
                    || !TryReadInt(confirm.Controller, "_afterMNetherCodeId", out long afterId)
                    || !TryReadMember(confirm.Controller, "_onCompleted", out object? onCompleted)
                    || beforeId <= 0 || afterId <= 0 || onCompleted == null)
                {
                    return NetherNativeActionResult.Started("awaiting-standalone-overflow-confirm-view");
                }
                if (beforeId != removeCodeId || afterId != afterCodeId)
                    return NetherNativeActionResult.BindingUnavailable("standalone-code-overflow-confirm-mismatch");
                lock (_gate)
                {
                    _codeReplacementCompletePopup = null;
                    _codeReplacementCompletePopupWait.Clear();
                }
                NetherNativeActionResult confirmed = TryInvokeBooleanDelegate(
                    onCompleted,
                    value: true,
                    "standalone-code-overflow-confirm"
                );
                if (confirmed.Kind != NetherNativeActionResultKind.Started)
                    return confirmed;
                lock (_gate)
                {
                    _standaloneOverflowStage = StandaloneOverflowReplaceStage.AwaitingReplaceCompletePopup;
                    _codeReplacementConfirmPopup = null;
                }
                return NetherNativeActionResult.Started("awaiting-standalone-overflow-complete-popup");

            case StandaloneOverflowReplaceStage.AwaitingReplaceCompletePopup:
                if (completePopup is not PopupRegistration complete || !complete.IsLive)
                    return _codeReplacementCompletePopupWait.AwaitRegistration("standalone-code-overflow-complete");
                if (!TryReadInt(complete.Controller, "_beforeMNetherCodeId", out long completeBeforeId)
                    || !TryReadInt(complete.Controller, "_afterMNetherCodeId", out long completeAfterId)
                    || completeBeforeId <= 0 || completeAfterId <= 0)
                {
                    return NetherNativeActionResult.Started("awaiting-standalone-overflow-complete-view");
                }
                if (completeBeforeId != removeCodeId || completeAfterId != afterCodeId)
                    return NetherNativeActionResult.BindingUnavailable("standalone-code-overflow-complete-mismatch");
                if (complete.Close == null)
                    return NetherNativeActionResult.BindingUnavailable("missing-standalone-code-overflow-complete-close");
                NetherNativeActionResult dismissed = TryInvokeNoArgumentDelegate(
                    complete.Close,
                    "standalone-code-overflow-complete-close"
                );
                if (dismissed.Kind != NetherNativeActionResultKind.Started)
                    return dismissed;
                lock (_gate)
                {
                    _codeReplacementCompletePopup = null;
                    _completedStandaloneOverflowListSequence = Math.Max(
                        _completedStandaloneOverflowListSequence,
                        _standaloneOverflowListSequence
                    );
                    if (_codeListPopup.HasValue
                        && _codeListPopup.Value.Sequence == _standaloneOverflowListSequence)
                    {
                        _codeListPopup = null;
                    }
                    ResetStandaloneOverflowReplaceState();
                }
                return NetherNativeActionResult.Completed("standalone-code-overflow-replace-completed");

            default:
                return NetherNativeActionResult.Completed("no-standalone-overflow-replace");
        }
    }

    private void ResetStandaloneOverflowReplaceState()
    {
        _standaloneOverflowStage = StandaloneOverflowReplaceStage.Idle;
        _standaloneOverflowListSequence = 0;
        _standaloneOverflowAfterCodeId = 0;
        _standaloneOverflowRemoveCodeId = 0;
        _standaloneOverflowTabIndex = 0;
        _standaloneOverflowModelIndex = 0;
        _standaloneOverflowTabActivationPolls = 0;
        _standaloneOverflowTabGroup = null;
        _standaloneOverflowController = null;
    }

    private void ObserveContinueGambleRoundCore(object controller)
    {
        if (controller == null)
            return;
        lock (_gate)
        {
            if (_eventPopup is PopupRegistration current
                && current.IsLive
                && ReferenceEquals(current.Controller, controller))
            {
                long nextSequence;
                if (current.OwnerAction != NetherActionKind.None && current.OwnerGeneration > 0)
                {
                    NetherPopupOwnership ownership = _popupOwnership.RegisterAfter(
                        current.Popup,
                        current.OwnerAction,
                        current.OwnerGeneration,
                        _popupSequence
                    );
                    nextSequence = ownership.Sequence > 0
                        ? ownership.Sequence
                        : checked(++_popupSequence);
                    _popupSequence = Math.Max(_popupSequence, nextSequence);
                }
                else
                {
                    nextSequence = checked(++_popupSequence);
                }
                _eventPopup = current with { Sequence = nextSequence };
                NetherAutoClimbController.LogDiagnostic(
                    "runtime-lifecycle",
                    new("action", "continue-gamble-round-resnapshot"),
                    new("sequence", nextSequence.ToString(CultureInfo.InvariantCulture))
                );
            }
        }
    }

    private static bool TryCanSelectAsReplaceRemoveTarget(object controller, long codeId)
    {
        if (controller == null || codeId <= 0)
            return false;
        if (!TryResolveExactMethod(
                controller.GetType(),
                NetherLifecycleInteropBindings.CodeListCanSelectAsReplaceRemoveTarget.Method,
                InstanceFlags,
                out _,
                out MethodInfo? method
            )
            || method == null)
        {
            return false;
        }
        try
        {
            return method.Invoke(controller, new object[] { codeId }) is bool allowed && allowed;
        }
        catch (Exception)
        {
            return false;
        }
    }

    bool INetherOwnedPopupNativeStagePort.IsCurrentOwnedPopup(
        NetherRuntimePopupKind kind,
        NetherOwnedPopupStageOwner owner
    ) => IsCurrentOwnedPopup(kind, owner);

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
        NetherAutoClimbController.LogDiagnostic(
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

    public NetherNativeActionResult PollBattleLifecycle()
    {
        lock (_gate)
        {
            if (!TryCompleteBattleTask(ref _battleStartTask, BattleTaskKind.Start, out NetherNativeActionResult result))
                return result;
            if (!TryCompleteBattleTask(ref _battleClearTask, BattleTaskKind.Clear, out result))
                return result;
            if (!TryCompleteBattleTask(ref _battleCloseTask, BattleTaskKind.Close, out result))
                return result;
            return NetherNativeActionResult.Completed("no-pending-battle-lifecycle-task");
        }
    }

    /// <summary>
    /// Polls only the exact StartQuestAsync task expected after an F12 combat floor parent.
    /// Missing registration is bounded; a captured Pending task is never retried or canceled.
    /// </summary>
    public NetherNativeActionResult PollBattleStart()
    {
        lock (_gate)
        {
            if (!_battleStartExpected)
                return NetherNativeActionResult.BindingUnavailable("battle-start-not-expected");
            if (_battleStartTask == null)
                return _battleStartTaskWait.AwaitRegistration("battle-start");

            NetherNativeActionResult result = PollResultTask(_battleStartTask);
            if (result.Kind == NetherNativeActionResultKind.Started)
                return result;

            _battleStartTask = null;
            _battleStartExpected = false;
            _battleStartTaskWait.Clear();
            if (result.Kind == NetherNativeActionResultKind.Completed)
            {
                _transitionSnapshotCache.BeginBattle();
                _battleResultCharactersRequired = false;
                _battleActive = true;
            }
            return result;
        }
    }

    public void ExpectBattleStart()
    {
        lock (_gate)
        {
            _battleStartExpected = true;
            if (_battleStartTask != null)
                _battleStartTaskWait.ObserveRegistration();
        }
    }

    public void CancelBattleStartObservation()
    {
        lock (_gate)
        {
            _battleStartExpected = false;
            _battleStartTask = null;
            _battleStartTaskWait.Clear();
        }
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

    public bool TryConsumeBattleClear()
    {
        lock (_gate)
        {
            bool observed = _battleClearObserved;
            _battleClearObserved = false;
            return observed;
        }
    }

    public bool TryConsumeBattleClose()
    {
        lock (_gate)
        {
            bool observed = _battleCloseObserved;
            _battleCloseObserved = false;
            return observed;
        }
    }

    public bool TryConsumeResultSuccess()
    {
        lock (_gate)
        {
            NetherResultSceneStep result = _resultScene.Pump(PollResultTask);
            if (result.Kind != NetherResultSceneStepKind.Succeeded)
                return false;
            _battleStartTask = null;
            _battleClearTask = null;
            _battleCloseTask = null;
            _pendingCheckpointAction = null;
            ClearCheckpointNativeFlow();
            return true;
        }
    }

    public NetherNativeActionResult PollResultFlow()
    {
        lock (_gate)
            return ToNativeResult(_resultScene.Pump(PollResultTask));
    }

    public NetherBattleResultContinuationStep PollBattleResultContinuation(bool allowInvoke)
    {
        lock (_gate)
        {
            NetherBattleResultContinuationStep step = _battleResultContinuation.Pump(
                PollResultTask,
                controller => TryInvokeVersionedGeneratedCallback(
                    controller,
                    NetherBattleResultNextNativeBinding.NextCallbackInterop,
                    new object?[] { null, controller },
                    "battle-result-next"
                ),
                _floorSelectionController != null,
                _runtimeGeneration,
                allowInvoke
            );
            if (step.Kind != NetherBattleResultContinuationStepKind.Completed)
                return step;

            NetherFloorSceneSnapshotResult ready = TryCaptureReadyFloorSceneSnapshot(
                _battleResultContinuation.FloorGenerationBeforeResult
            );
            if (!ready.IsReady)
            {
                NetherNativeActionResult wait = _battleResultSnapshotWait.AwaitRegistration(
                    "battle-result-rebound-floor-scene"
                );
                if (wait.Kind == NetherNativeActionResultKind.Started)
                {
                    return new(
                        NetherBattleResultContinuationStepKind.AwaitingFloorRebind,
                        "battle-result-rebound-floor-scene:" + ready.Detail
                    );
                }

                _battleResultContinuation.Reset();
                return new(
                    NetherBattleResultContinuationStepKind.BindingUnavailable,
                    wait.Detail + ":" + ready.Detail
                );
            }

            NetherSnapshot snapshot = ready.Snapshot!;
            NetherRuntimePopupResult popup = snapshot.Status == NetherSessionStatus.Wait
                ? TryGetActivePopup()
                : NetherRuntimePopupResult.Failure("popup-not-required");
            if (snapshot.Status == NetherSessionStatus.Wait && popup.IsPending)
            {
                const string waitBoundary = "battle-result-rebound-modal";
                string waitDetail = popup.Detail;
                NetherNativeActionResult wait = _battleResultPopupReadiness.Await(
                    NetherPopupReadinessIdentity.From(popup.Popup!),
                    waitBoundary
                );
                if (wait.Kind == NetherNativeActionResultKind.Started)
                {
                    return new(
                        NetherBattleResultContinuationStepKind.AwaitingFloorRebind,
                        waitBoundary + ":" + waitDetail
                    );
                }

                _battleResultContinuation.Reset();
                return new(
                    NetherBattleResultContinuationStepKind.BindingUnavailable,
                    wait.Detail + ":" + waitDetail
                );
            }

            if (snapshot.Status == NetherSessionStatus.Wait && !popup.IsSuccess)
            {
                _battleResultPopupReadiness.Clear();
                _battleResultContinuation.Reset();
                return new(
                    NetherBattleResultContinuationStepKind.BindingUnavailable,
                    "battle-result-rebound-modal:" + popup.Detail
                );
            }

            _battleResultPopupReadiness.ObserveReady();

            _battleResultSnapshotWait.Clear();
            _battleResultPopupReadiness.Clear();
            _battleResultContinuation.Reset();
            return step with { Snapshot = snapshot };
        }
    }

    public void ClearRegistrations()
    {
        lock (_gate)
        {
            _floorSelectionController = null;
            _lastObservedNetherType = 0;
            _latestStrategyEvidencePackage = null;
            _latestInteractivePreEntryInputs = null;
            ClearRouteActiveCodeErosionProjectionCore();
            _cachedNativeCodeMaxLevelRowsPointer = IntPtr.Zero;
            _cachedNativeCodeMaxLevelRowsCount = 0;
            _cachedNativeCodeMaxLevels.Clear();
            _typedSemanticProviderFactory = null;
            _nativeEventPopupCaptureFactory = null;
            _managedShopPopupCaptureFactory = null;
            _latestStrategySettings = null;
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
            _runtimeGeneration = 0;
            _completedStandaloneOverflowListSequence = 0;
            _sceneObservedRuntimeGeneration = 0;
            _sceneEnteredRuntimeGeneration = 0;
            _startStatusParentCapture.Clear();
            _startStatusCodeGeneration = 0;
            _recoveredCodeObservedSequence = 0;
            _battleResultViewController = null;
            _battleResultCodeGeneration = 0;
            _battleResultCodeObservedSequence = 0;
            _battleResultCharactersRequired = false;
            _floorParentAction = null;
            _floorParentGeneration = 0;
            _floorEventSequenceTaskFlow.Reset();
            _recoveredFloorEventTaskLease.Reset();
            _recoveredFloorEventSequenceTaskFlow.Reset();
            _contentAcquiredConfirmLease.Reset();
            _erosionPointNotificationConfirmLease.Reset();
            _erosionCautionConfirmLease.Reset();
            _standaloneCodeAckConfirmLease.Reset();
            _floorEventHintConfirmLease.Reset();
            ClearTreasureConfirmationFlow();
            ResetStandaloneOverflowReplaceState();
            _popupOwnership.Clear();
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
            _readOnlyRefreshTask = null;
            ResetOwnedPopupStages();
            ClearCodeKeepCancelFlow();
            ClearCodeSelectionFlow();
            ClearCodeTransformFlow();
            _resultScene.Reset();
            _battleResultContinuation.Reset();
            _battleResultSnapshotWait.Clear();
            _battleResultPopupReadiness.Clear();
            _battleActive = false;
            _battleClearObserved = false;
            _battleCloseObserved = false;
            _battleStartExpected = false;
            _battleStartTask = null;
            _battleStartTaskWait.Clear();
            _battleClearTask = null;
            _battleCloseTask = null;
            ClearCheckpointNativeFlow();
            _checkpointGenerationCounter = 0;
            _popupSequence = 0;
            _battleResultCodeDiagnosticGate.Reset();
            _recoveredCodeDiagnosticGate.Reset();
            _checkpointDiagnosticGate.Reset();
            _codeMasterAuditDiagnosticGate.Reset();
        }
        _transitionSnapshotCache.Clear();
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new NetherAutoClimbDiagnosticField("action", "clear-registrations")
        );
    }

    private void RegisterFloorSelectionCore(object controller, string source)
    {
        if (controller == null)
            return;
        bool replaced;
        bool authoritativeSceneRegistration =
            NetherContinueSceneTransitionEvidence.IsAuthoritativeSceneRegistration(source);
        bool enteredSceneRegistration = source.StartsWith(
            "subscene-entered:",
            StringComparison.Ordinal
        );
        bool settledContinueBySceneTransition = false;
        long generation;
        long continueOwnerGeneration = 0;
        string controllerType = controller.GetType().FullName ?? controller.GetType().Name;
        lock (_gate)
        {
            // HandleStartEventByStatusAsync can be observed repeatedly on the same live
            // controller.  Only an actual controller replacement advances the handoff
            // generation; a stale re-observation cannot satisfy a Continue rebind.
            replaced = !ReferenceEquals(_floorSelectionController, controller);
            if (replaced)
            {
                _battleResultPopupReadiness.Clear();
                if (_battleResultCodeGeneration > 0)
                    ClearBattleResultCodeOwnerCore();
                ClearRecoveredCodeOfferCore();
                ClearRuntimePopupRegistrationsForControllerReplacementCore();
                _runtimeGeneration = checked(_runtimeGeneration + 1);
                _completedStandaloneOverflowListSequence = 0;
                _sceneObservedRuntimeGeneration = 0;
                _sceneEnteredRuntimeGeneration = 0;
                _recoveredFloorEventTaskLease.Reset();
                _recoveredFloorEventSequenceTaskFlow.Reset();
                if (authoritativeSceneRegistration)
                {
                    _resultScene.Reset();
                    _readOnlyRefreshTask = null;
                }
                _contentAcquiredConfirmLease.Reset();
                _erosionPointNotificationConfirmLease.Reset();
                _erosionCautionConfirmLease.Reset();
                _standaloneCodeAckConfirmLease.Reset();
                _floorEventHintConfirmLease.Reset();
                ClearTreasureConfirmationFlow();
                ResetStandaloneOverflowReplaceState();
                _erosionPointNotificationPopup = null;
                _erosionCautionPopup = null;
                _standaloneCodeAckPopup = null;
                _codeReceivedIsLevelUp = false;
                _codeReceivedController = null;
                _floorEventHintPopup = null;
            }
            _floorSelectionController = controller;
            generation = _runtimeGeneration;
            if (authoritativeSceneRegistration)
                _sceneObservedRuntimeGeneration = generation;
            if (enteredSceneRegistration)
                _sceneEnteredRuntimeGeneration = generation;
            if (_continueSceneTransition.TrySettle(
                    generation,
                    controller.GetType().FullName,
                    FloorSelectionTypeName,
                    source
                ))
            {
                // A recovered StartStatus parent can remain Pending even after the game has
                // destroyed its old owner and registered the exact next-segment controller.
                // Release that stale native ownership synchronously so the new controller's
                // StartStatus enter hook can be captured later in this same call stack.
                settledContinueBySceneTransition = true;
                continueOwnerGeneration = _continueSceneTransition.OwnerGeneration;
                CompleteCheckpointNativeFlow();
            }
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", replaced ? "floor-selection-registered" : "floor-selection-reobserved"),
            new("generation", generation.ToString()),
            new("type", controllerType),
            new("source", source),
            new("sceneAuthoritative", authoritativeSceneRegistration.ToString())
        );
        if (authoritativeSceneRegistration)
            PrimeTransitionSnapshotCacheFromAuthoritativeScene(generation, source);
        if (settledContinueBySceneTransition)
        {
            NetherAutoClimbController.LogDiagnostic(
                "checkpoint-native",
                new("stage", "continue-parent-settled-by-scene-transition"),
                new("ownerGeneration", continueOwnerGeneration.ToString()),
                new("runtimeGeneration", generation.ToString()),
                new("controllerType", controllerType),
                new("source", source)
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
        NetherAutoClimbController.LogDiagnostic(
            "transition-snapshot-prime",
            new("action", "floor-selection-authoritative-prime"),
            new("generation", generation.ToString()),
            new("source", source),
            new("outcome", primed.IsSuccess ? "cached" : "not-ready"),
            new("detail", primed.Detail)
        );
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

    private void UnregisterFloorSelectionCore(object controller)
    {
        if (controller == null)
            return;
        bool terminatedCurrentOwner = false;
        long continueOwnerGeneration = 0;
        bool continueParentPending = false;
        bool continueOwnerTerminated = false;
        bool checkpointParentOwnerTerminated = false;
        lock (_gate)
        {
            if (ReferenceEquals(_floorSelectionController, controller))
            {
                if (IsCheckpointStartStatusOwnerCore(controller))
                {
                    _checkpointStartStatusOwnerTerminated = true;
                    checkpointParentOwnerTerminated = true;
                }
                if (_battleStartExpected)
                    TryRefreshTransitionCachePreBattleCharacters(controller);
                // FloorSelection is not the Result owner.  Normal Finish tears this scene
                // down before Result's CreateNetherResultModelAsync task is registered; clear
                // only floor-owned callbacks/tasks and retain Result evidence for the global
                // scene coordinator to poll.
                _floorSelectionController = null;
                _latestStrategyEvidencePackage = null;
                _latestInteractivePreEntryInputs = null;
                _latestStrategySettings = null;
                ClearRouteActiveCodeErosionProjectionCore();
                _battleResultPopupReadiness.Clear();
                _sceneObservedRuntimeGeneration = 0;
                _sceneEnteredRuntimeGeneration = 0;
                ClearRecoveredCodeOfferCore();
                _recoveredFloorEventTaskLease.Reset();
                _recoveredFloorEventSequenceTaskFlow.Reset();
                _contentAcquiredConfirmLease.Reset();
                _erosionPointNotificationConfirmLease.Reset();
                _erosionCautionConfirmLease.Reset();
                _standaloneCodeAckConfirmLease.Reset();
                _floorEventHintConfirmLease.Reset();
                ClearTreasureConfirmationFlow();
                ResetStandaloneOverflowReplaceState();
                // Let the per-Continue evidence decide whether this exact owner termination is
                // still relevant.  The native parent can become terminal before Unity destroys
                // the old FloorSelection owner.
                _continueSceneTransition.ObserveFloorOwnerTerminated();
                continueOwnerGeneration = _continueSceneTransition.OwnerGeneration;
                continueParentPending = _continueSceneTransition.NativeParentPending;
                continueOwnerTerminated = _continueSceneTransition.FloorOwnerTerminated;
                ClearFloorParentCore();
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
                _erosionPointNotificationPopup = null;
                _floorEventHintPopup = null;
                ClearCodeSelectionFlow();
                if (_pendingCheckpointAction == null)
                {
                    _returnPopup = null;
                    _continuePopup = null;
                    _skipPopup = null;
                    _checkpointSkipPopupPolicy.Reset();
                    _boostPopup = null;
                    _returnConfirmPopup = null;
                    _returnScrollController = null;
                    _nativeActionTask = null;
                    _readOnlyRefreshTask = null;
                }
                _resultScene.ObserveFloorSelectionTerminated();
                terminatedCurrentOwner = true;
            }
        }
        // Do not hold the bridge lock while the controller performs an exact persisted-settings
        // restore.  Continue/Result own their separate task evidence; this notification merely
        // marks the native scene boundary for the Auto/speed lease.
        if (terminatedCurrentOwner)
        {
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-selection-unregistered"),
                new("type", controller.GetType().FullName ?? controller.GetType().Name),
                new("continuePending", (_pendingCheckpointAction?.Kind == NetherActionKind.Continue).ToString()),
                new("continueOwnerGeneration", continueOwnerGeneration.ToString()),
                new("continueParentPending", continueParentPending.ToString()),
                new("continueOwnerTerminated", continueOwnerTerminated.ToString()),
                new(
                    "checkpointParentOwnerTerminated",
                    checkpointParentOwnerTerminated.ToString()
                )
            );
            NetherAutoClimbController.OnNetherFloorSelectionTerminated();
        }
        else
        {
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-selection-unregister-ignored"),
                new("reason", "stale-owner"),
                new("type", controller.GetType().FullName ?? controller.GetType().Name)
            );
        }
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
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "pre-battle-character-cache-refresh-failed"),
                new("error", ex.GetType().Name + ":" + ex.Message)
            );
        }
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
            bool automationEnabled = NetherAutoClimbController.IsEnabled;
            bool automationArmed = NetherAutoClimbController.HasDeferredEnableIntent;
            NetherAutoClimbPhase automationPhase = NetherAutoClimbController.Phase;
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
            NetherAutoClimbController.LogDiagnostic(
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

        NetherAutoClimbController.LogDiagnostic(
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
            && NetherAutoClimbController.IsEnabled
            && NetherAutoClimbController.Phase == NetherAutoClimbPhase.Paused)
        {
            ConfirmErosionPointNotificationPopupIfNeeded(recovered: true);
        }
        if (isErosionCautionPopup
            && ownerAction == NetherActionKind.None
            && erosionCautionConfirmBound
            && NetherAutoClimbController.IsEnabled)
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

    private void ClearFloorParentCore()
    {
        long generation = _floorParentGeneration;
        _popupOwnership.InvalidateOwner(NetherActionKind.SelectFloor, generation);
        ClearFloorPopup(ref _eventPopup, generation);
        ClearFloorPopup(ref _recoverPopup, generation);
        ClearFloorPopup(ref _treasurePopup, generation);
        ClearFloorPopup(ref _shopPopup, generation);
        ClearFloorPopup(ref _shopConfirmPopup, generation);
        _shopConfirmParentSequence = 0;
        ClearFloorPopup(ref _codeSelectPopup, generation);
        ClearFloorPopup(ref _codeListPopup, generation);
        ClearFloorPopup(ref _codeReplacementConfirmPopup, generation);
        ClearFloorPopup(ref _codeReplacementCompletePopup, generation);
        ClearFloorPopup(ref _codeTransformConfirmPopup, generation);
        ClearFloorPopup(ref _codeTransformCompletePopup, generation);
        ClearFloorPopup(ref _erosionPointNotificationPopup, generation);
        ClearFloorPopup(ref _erosionCautionPopup, generation);
        ClearFloorPopup(ref _standaloneCodeAckPopup, generation);
        ClearFloorPopup(ref _floorEventHintPopup, generation);
        _floorParentAction = null;
        _floorParentGeneration = 0;
        _floorEventSequenceTaskFlow.Reset();
        _contentAcquiredConfirmLease.Reset();
        _erosionPointNotificationConfirmLease.Reset();
        _erosionCautionConfirmLease.Reset();
        _standaloneCodeAckConfirmLease.Reset();
        _floorEventHintConfirmLease.Reset();
        ClearTreasureConfirmationFlow();
        ResetStandaloneOverflowReplaceState();
        ResetOwnedPopupStages();
        ClearCodeKeepCancelFlow();
        ClearCodeSelectionFlow();
        ClearCodeTransformFlow();
    }

    private void ClearBattleResultCodeOwnerCore()
    {
        long generation = _battleResultCodeGeneration;
        if (generation > 0)
            _popupOwnership.InvalidateOwner(NetherActionKind.BattleSettlement, generation);
        ClearBattleResultPopup(ref _codeSelectPopup, generation);
        ClearBattleResultPopup(ref _codeListPopup, generation);
        ClearBattleResultPopup(ref _codeReplacementConfirmPopup, generation);
        ClearBattleResultPopup(ref _codeReplacementCompletePopup, generation);
        ClearBattleResultPopup(ref _codeTransformConfirmPopup, generation);
        ClearBattleResultPopup(ref _codeTransformCompletePopup, generation);
        _standaloneCodeAckPopup = null;
        _standaloneCodeAckConfirmLease.Reset();
        ResetStandaloneOverflowReplaceState();
        _battleResultViewController = null;
        _battleResultCodeGeneration = 0;
        _battleResultCodeObservedSequence = 0;
        _battleResultPopupReadiness.Clear();
        ResetOwnedPopupStages();
        ClearCodeSelectionFlow();
        ClearCodeKeepCancelFlow();
        ClearCodeTransformFlow();
        _battleResultCodeDiagnosticGate.Reset();
    }

    private void ClearRecoveredCodeOfferCore()
    {
        long generation = _startStatusCodeGeneration;
        if (generation > 0)
            _popupOwnership.InvalidateOwner(NetherActionKind.RecoveredCodeOffer, generation);
        ClearRecoveredCodePopup(ref _codeSelectPopup, generation);
        ClearRecoveredCodePopup(ref _codeListPopup, generation);
        ClearRecoveredCodePopup(ref _codeReplacementConfirmPopup, generation);
        ClearRecoveredCodePopup(ref _codeReplacementCompletePopup, generation);
        ClearRecoveredCodePopup(ref _codeTransformConfirmPopup, generation);
        ClearRecoveredCodePopup(ref _codeTransformCompletePopup, generation);
        _standaloneCodeAckPopup = null;
        _standaloneCodeAckConfirmLease.Reset();
        ResetStandaloneOverflowReplaceState();
        if (_checkpointStartStatusParentSource != CheckpointStartStatusParentSource.Recovered)
            _startStatusParentCapture.Clear();
        _startStatusCodeGeneration = 0;
        _recoveredCodeObservedSequence = 0;
        _recoveredCheckpointHandoffPrepared = false;
        ResetOwnedPopupStages();
        ClearCodeSelectionFlow();
        ClearCodeKeepCancelFlow();
        ClearCodeTransformFlow();
        _recoveredCodeDiagnosticGate.Reset();
    }

    private static void ClearRecoveredCodePopup(
        ref PopupRegistration? registration,
        long generation
    )
    {
        if (registration is PopupRegistration candidate
            && candidate.OwnerAction == NetherActionKind.RecoveredCodeOffer
            && candidate.OwnerGeneration == generation)
        {
            registration = null;
        }
    }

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
        NetherAutoClimbController.LogDiagnostic(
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

    private void ObserveBattleStartCore()
    {
        _transitionSnapshotCache.BeginBattle();
        lock (_gate)
        {
            _battleActive = true;
            _battleResultCharactersRequired = false;
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new NetherAutoClimbDiagnosticField("action", "battle-start-observed")
        );
    }

    private void ObserveBattleClearCore()
    {
        lock (_gate)
        {
            _battleActive = false;
            _battleClearObserved = true;
            _battleCloseObserved = false;
            _battleResultCharactersRequired = true;
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new NetherAutoClimbDiagnosticField("action", "battle-clear-observed")
        );
    }

    private void ObserveBattleCloseCore()
    {
        lock (_gate)
        {
            _battleActive = false;
            _battleCloseObserved = true;
            _battleClearObserved = false;
            _battleResultCharactersRequired = false;
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new NetherAutoClimbDiagnosticField("action", "battle-close-observed")
        );
    }

    private void ObserveBattleTaskCore(BattleTaskKind kind, object task)
    {
        if (task == null)
            return;
        bool startExpected;
        lock (_gate)
        {
            startExpected = _battleStartExpected;
            switch (kind)
            {
                case BattleTaskKind.Start:
                    _battleStartTask = task;
                    if (_battleStartExpected)
                        _battleStartTaskWait.ObserveRegistration();
                    break;
                case BattleTaskKind.Clear:
                    _battleClearTask = task;
                    break;
                case BattleTaskKind.Close:
                    _battleCloseTask = task;
                    break;
            }
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-task-captured"),
            new("method", kind switch
            {
                BattleTaskKind.Start => "StartQuestAsync",
                BattleTaskKind.Clear => "ClearQuestAsync",
                _ => "CloseQuestAsync",
            }),
            new("taskType", task.GetType().FullName ?? task.GetType().Name),
            new("startExpected", startExpected.ToString())
        );
    }

    private void ObserveBattleResultCharactersCore(object characters)
    {
        var mapped = new List<NetherCharacterState>();
        string detail = string.Empty;
        try
        {
            foreach (object rawCharacter in Enumerate(characters))
            {
                if (rawCharacter is not NetherCharacterEntity character
                    || character.m_character_id <= 0
                    || character.current_hp_ratio is < 0 or > 1000)
                {
                    detail = "invalid-nether-clear-character";
                    mapped.Clear();
                    break;
                }
                mapped.Add(new NetherCharacterState(
                    character.m_character_id,
                    character.current_hp_ratio,
                    character.current_hp_ratio > 0
                ));
            }
            if (mapped.Count == 0 && detail.Length == 0)
                detail = "empty-nether-clear-characters";
            if (detail.Length == 0
                && mapped.GroupBy(character => character.CharacterId).Any(group => group.Count() != 1))
            {
                detail = "duplicate-nether-clear-character";
            }
        }
        catch (Exception ex)
        {
            detail = "nether-clear-character-map-exception:" + ex.GetType().Name;
            mapped.Clear();
        }

        bool accepted = detail.Length == 0
            && _transitionSnapshotCache.ObserveBattleResultCharacters(mapped);
        if (!accepted && detail.Length == 0)
            detail = "nether-clear-character-cache-rejected";
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-result-characters-observed"),
            new("accepted", accepted.ToString()),
            new("count", mapped.Count.ToString()),
            new("hp", mapped.Count == 0
                ? "none"
                : string.Join(",", mapped.OrderBy(character => character.CharacterId).Select(
                    character => character.CharacterId + ":" + character.HpPermille
                ))),
            new("detail", detail)
        );
    }

    private void ObserveResultCore(object? resultTask)
    {
        lock (_gate)
            _resultScene.ObserveResultTask(resultTask);
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "result-task-observed"),
            new("hasTask", (resultTask != null).ToString()),
            new("taskType", resultTask?.GetType().FullName ?? "none")
        );
    }

    private void ObserveBattleResultViewCore(object controller, object initializeTask)
    {
        if (controller == null || initializeTask == null)
            return;

        long baseline;
        long codeGeneration;
        bool replaced;
        lock (_gate)
        {
            baseline = _runtimeGeneration;
            replaced = !ReferenceEquals(_battleResultViewController, controller);
            if (replaced)
            {
                ClearBattleResultCodeOwnerCore();
                _battleResultViewController = controller;
                _battleResultCodeObservedSequence = 0;
                _battleResultCodeGeneration = _popupOwnership.BeginOwner(
                    NetherActionKind.BattleSettlement
                );
                ResetOwnedPopupStages();
                ClearCodeSelectionFlow();
                ClearCodeKeepCancelFlow();
            }
            codeGeneration = _battleResultCodeGeneration;
            _battleResultContinuation.Observe(controller, initializeTask, baseline);
            _battleResultSnapshotWait.Clear();
            _battleResultPopupReadiness.Clear();
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-result-view-observed"),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("taskType", initializeTask.GetType().FullName ?? initializeTask.GetType().Name),
            new("floorGenerationBeforeResult", baseline.ToString()),
            new("codeOwnerGeneration", codeGeneration.ToString()),
            new("ownerReplaced", replaced.ToString())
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

        NetherAutoClimbController.LogDiagnostic(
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

    private readonly record struct FloorEventSequenceMoveNextFrame(
        object StateMachine,
        object? Controller,
        object? Task,
        long RunnerIdentity,
        int PreState
    );

    private readonly record struct StateMachineExitMetadata(
        int State,
        string TaskStatus,
        string BuilderException
    );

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

    private static StateMachineExitMetadata ReadStateMachineExitMetadata(
        object stateMachine,
        object? builder,
        object? parentTask
    )
    {
        int state = TryReadMember(stateMachine, "__1__state", out object? rawState)
            && rawState != null
            && TryConvertInt32(rawState, out int parsedState)
                ? parsedState
                : int.MinValue;
        string taskStatus = parentTask != null
            && TryReadMember(parentTask, "Status", out object? rawStatus)
            && rawStatus != null
                ? rawStatus.ToString() ?? string.Empty
                : string.Empty;
        string builderException = builder != null
            ? TryReadBuilderException(builder)
            : string.Empty;
        return new StateMachineExitMetadata(state, taskStatus, builderException);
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
            NetherAutoClimbController.LogDiagnostic(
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

        NetherAutoClimbController.LogDiagnostic(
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

    private void ObserveStartStatusStateMachineEnterCore(object stateMachine)
    {
        if (stateMachine == null)
            return;

        if (!TryReadMember(stateMachine, "__4__this", out object? controller)
            || controller == null)
        {
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "start-status-state-machine-enter"),
                new("accepted", "False"),
                new("stateMachineType", stateMachine.GetType().FullName ?? stateMachine.GetType().Name),
                new("detail", "missing-generated-controller-property")
            );
            return;
        }

        bool checkpointOwner;
        lock (_gate)
            checkpointOwner = IsCheckpointStartStatusOwnerCore(controller);
        if (!checkpointOwner)
            RegisterFloorSelectionCore(controller, "start-status-state-machine-enter");

        bool accepted;
        bool adoptedExistingPopup = false;
        long generation = 0;
        long runtimeGeneration;
        long runnerIdentity = TryGetStateMachineRunnerIdentity(stateMachine);
        string detail;
        CheckpointStartStatusParentSource parentSource;
        lock (_gate)
        {
            if (IsInitiatedCheckpointStartStatusOwnerCore(controller))
            {
                accepted = _checkpointStartStatusParentCapture.ObserveStateMachineEnter(
                    stateMachine,
                    controller,
                    _checkpointOwnerGeneration,
                    runnerIdentity
                );
                generation = _checkpointOwnerGeneration;
                detail = accepted
                    ? "checkpoint-generated-parent-captured"
                    : "checkpoint-generated-parent-rejected-unrelated-state-machine";
            }
            else if (IsRecoveredCheckpointStartStatusOwnerCore(controller))
            {
                accepted = _startStatusParentCapture.ObserveStateMachineEnter(
                    stateMachine,
                    controller,
                    runnerIdentity
                );
                generation = _checkpointOwnerGeneration;
                detail = accepted
                    ? "checkpoint-recovered-parent-resumed"
                    : "checkpoint-recovered-parent-rejected-unrelated-state-machine";
            }
            else if (!ReferenceEquals(controller, _floorSelectionController))
            {
                accepted = false;
                detail = "controller-is-not-current-floor-selection";
            }
            else if (_floorParentAction != null
                || _battleResultCodeGeneration > 0
                || _pendingCheckpointAction != null)
            {
                accepted = false;
                detail = "another-native-owner-is-active";
            }
            else
            {
                accepted = _startStatusParentCapture.ObserveStateMachineEnter(
                    stateMachine,
                    controller,
                    runnerIdentity
                );
                adoptedExistingPopup = accepted && TryAdoptRecoveredCodePopupCore();
                detail = accepted
                    ? adoptedExistingPopup
                        ? "captured-and-adopted-existing-code-popup"
                        : "captured-before-popup-registration"
                    : "attached-parent-rejected-unrelated-state-machine";
            }
            if (generation == 0)
                generation = _startStatusCodeGeneration;
            runtimeGeneration = _runtimeGeneration;
            parentSource = _checkpointStartStatusParentSource;
        }

        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "start-status-state-machine-enter"),
            new("accepted", accepted.ToString()),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("stateMachineType", stateMachine.GetType().FullName ?? stateMachine.GetType().Name),
            new("runtimeGeneration", runtimeGeneration.ToString()),
            new("ownerGeneration", generation.ToString()),
            new("runnerIdentity", runnerIdentity.ToString(CultureInfo.InvariantCulture)),
            new("checkpointParentSource", parentSource.ToString()),
            new("adoptedExistingPopup", adoptedExistingPopup.ToString()),
            new("detail", detail)
        );
    }

    private void ObserveStartStatusTaskCore(object controller, object resultTask)
    {
        if (controller == null || resultTask == null)
            return;

        bool checkpointOwner;
        lock (_gate)
            checkpointOwner = IsCheckpointStartStatusOwnerCore(controller);
        if (!checkpointOwner)
            RegisterFloorSelectionCore(controller, "start-status-wrapper-task");

        bool accepted;
        bool adoptedExistingPopup = false;
        bool ready;
        long generation;
        string detail;
        CheckpointStartStatusParentSource parentSource;
        string status = TryReadMember(resultTask, "Status", out object? rawStatus)
            && rawStatus != null
                ? rawStatus.ToString() ?? string.Empty
                : string.Empty;
        long taskIdentity = TryGetUniTaskSourceIdentity(resultTask);
        lock (_gate)
        {
            if (IsInitiatedCheckpointStartStatusOwnerCore(controller))
            {
                accepted = _checkpointStartStatusParentCapture.ObservePublicTask(
                    controller,
                    _checkpointOwnerGeneration,
                    resultTask,
                    taskIdentity,
                    status
                );
                ready = _checkpointStartStatusParentCapture.TryGetParentObservation(
                    controller,
                    _checkpointOwnerGeneration,
                    out _
                );
                generation = _checkpointOwnerGeneration;
                detail = "checkpoint-public-wrapper-non-authoritative";
            }
            else if (IsRecoveredCheckpointStartStatusOwnerCore(controller))
            {
                accepted = _startStatusParentCapture.ObservePublicTask(
                    controller,
                    resultTask,
                    taskIdentity,
                    status
                );
                ready = _startStatusParentCapture.IsReady(
                    _checkpointStartStatusController
                );
                generation = _checkpointOwnerGeneration;
                detail = accepted
                    ? "checkpoint-recovered-public-wrapper-captured"
                    : "checkpoint-recovered-public-wrapper-rejected";
            }
            else
            {
                accepted = _startStatusParentCapture.ObservePublicTask(
                    controller,
                    resultTask,
                    taskIdentity,
                    status
                );
                adoptedExistingPopup = accepted && TryAdoptRecoveredCodePopupCore();
                ready = _startStatusParentCapture.IsReady(_floorSelectionController);
                generation = _startStatusCodeGeneration;
                detail = accepted
                    ? "recovered-public-wrapper-captured"
                    : "public-wrapper-rejected-unrelated-owner";
            }
            parentSource = _checkpointStartStatusParentSource;
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "start-status-wrapper-task-captured"),
            new("accepted", accepted.ToString()),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("taskType", resultTask.GetType().FullName ?? resultTask.GetType().Name),
            new("taskIdentity", taskIdentity.ToString(CultureInfo.InvariantCulture)),
            new("taskStatus", status),
            new("ownerGeneration", generation.ToString()),
            new("ready", ready.ToString()),
            new("checkpointParentSource", parentSource.ToString()),
            new("adoptedExistingPopup", adoptedExistingPopup.ToString()),
            new("detail", detail)
        );
    }

    private void ObserveStartStatusStateMachineExitCore(object stateMachine)
    {
        if (stateMachine == null)
            return;

        if (!TryReadMember(stateMachine, "__t__builder", out object? builder)
            || builder == null
            || !TryReadMember(builder, "Task", out object? parentTask)
            || parentTask == null)
        {
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "start-status-state-machine-exit"),
                new("accepted", "False"),
                new("stateMachineType", stateMachine.GetType().FullName ?? stateMachine.GetType().Name),
                new("detail", "missing-generated-builder-task")
            );
            return;
        }

        long runnerIdentity = TryGetStateMachineRunnerIdentity(stateMachine, builder);
        StateMachineExitMetadata exitMetadata = ReadStateMachineExitMetadata(
            stateMachine,
            builder,
            parentTask
        );
        int state = exitMetadata.State;
        string taskStatus = exitMetadata.TaskStatus;
        string builderException = exitMetadata.BuilderException;
        bool terminalFaultObserved = string.Equals(taskStatus, "Faulted", StringComparison.Ordinal)
            || string.Equals(taskStatus, "Canceled", StringComparison.Ordinal)
            || !string.IsNullOrEmpty(builderException);
        NetherUniTaskFaultDiagnostic faultDiagnostic = terminalFaultObserved
            ? NetherUniTaskFaultDiagnosticReader.Read(builder, TryReadMember)
            : new(string.Empty, "not-probed", "task-not-faulted");
        _ = TryReadMember(stateMachine, "__4__this", out object? controller);
        bool accepted;
        bool adoptedExistingPopup = false;
        bool ready;
        long generation;
        string detail;
        CheckpointStartStatusParentSource parentSource;
        lock (_gate)
        {
            if (controller != null && IsInitiatedCheckpointStartStatusOwnerCore(controller))
            {
                accepted = _checkpointStartStatusParentCapture.ObserveStateMachineExit(
                    stateMachine,
                    parentTask,
                    controller,
                    _checkpointOwnerGeneration,
                    runnerIdentity,
                    state,
                    taskStatus,
                    builderException
                );
                ready = _checkpointStartStatusParentCapture.TryGetParentObservation(
                    controller,
                    _checkpointOwnerGeneration,
                    out _
                );
                generation = _checkpointOwnerGeneration;
                detail = accepted
                    ? "checkpoint-generated-builder-task-captured"
                    : "checkpoint-generated-builder-task-rejected";
                if (accepted)
                {
                    _checkpointParentTaskWait.ObserveRegistration();
                    _checkpointTerminalTaskWait.ObserveRegistration();
                }
            }
            else if (controller != null
                && IsRecoveredCheckpointStartStatusOwnerCore(controller))
            {
                accepted = _startStatusParentCapture.ObserveStateMachineExit(
                    stateMachine,
                    parentTask,
                    runnerIdentity,
                    state,
                    taskStatus,
                    builderException
                );
                ready = _startStatusParentCapture.IsReady(
                    _checkpointStartStatusController
                );
                generation = _checkpointOwnerGeneration;
                detail = accepted
                    ? "checkpoint-recovered-builder-task-captured"
                    : "checkpoint-recovered-builder-task-rejected";
                if (accepted)
                {
                    _checkpointParentTaskWait.ObserveRegistration();
                    _checkpointTerminalTaskWait.ObserveRegistration();
                }
            }
            else
            {
                accepted = _startStatusParentCapture.ObserveStateMachineExit(
                    stateMachine,
                    parentTask,
                    runnerIdentity,
                    state,
                    taskStatus,
                    builderException
                );
                adoptedExistingPopup = accepted && TryAdoptRecoveredCodePopupCore();
                ready = _startStatusParentCapture.IsReady(_floorSelectionController);
                generation = _startStatusCodeGeneration;
                detail = accepted ? "builder-task-captured" : "stale-state-machine-exit";
            }
            parentSource = _checkpointStartStatusParentSource;
        }

        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "start-status-state-machine-exit"),
            new("accepted", accepted.ToString()),
            new("stateMachineType", stateMachine.GetType().FullName ?? stateMachine.GetType().Name),
            new("taskType", parentTask.GetType().FullName ?? parentTask.GetType().Name),
            new("ownerGeneration", generation.ToString()),
            new("runnerIdentity", runnerIdentity.ToString(CultureInfo.InvariantCulture)),
            new("state", state.ToString(CultureInfo.InvariantCulture)),
            new("taskStatus", taskStatus),
            new("builderException", string.IsNullOrEmpty(builderException) ? "-" : builderException),
            new("ready", ready.ToString()),
            new("checkpointParentSource", parentSource.ToString()),
            new("adoptedExistingPopup", adoptedExistingPopup.ToString()),
            new("detail", detail)
        );
        if (terminalFaultObserved)
        {
            NetherAutoClimbController.LogDiagnostic(
                "runtime-fault",
                new("action", "start-status-parent-terminal"),
                new("accepted", accepted.ToString()),
                new("ownerGeneration", generation.ToString()),
                new("runnerIdentity", runnerIdentity.ToString(CultureInfo.InvariantCulture)),
                new("state", state.ToString(CultureInfo.InvariantCulture)),
                new("taskStatus", taskStatus),
                new("builderException", string.IsNullOrEmpty(builderException) ? "-" : builderException),
                new("faultException", string.IsNullOrEmpty(faultDiagnostic.ExceptionSummary) ? "-" : faultDiagnostic.ExceptionSummary),
                new("faultSource", faultDiagnostic.Source),
                new("faultProbe", faultDiagnostic.Probe),
                new("ready", ready.ToString()),
                new("adoptedExistingPopup", adoptedExistingPopup.ToString())
            );
        }
    }

    private static long TryGetStateMachineRunnerIdentity(
        object stateMachine,
        object? knownBuilder = null
    )
    {
        object? builder = knownBuilder;
        if (builder == null
            && !TryReadMember(stateMachine, "__t__builder", out builder))
        {
            return 0;
        }
        if (builder == null
            || !TryReadMember(builder, "runnerPromise", out object? runner)
            || runner == null)
        {
            return 0;
        }

        try
        {
            PropertyInfo? pointer = runner.GetType().GetProperty(
                "Pointer",
                BindingFlags.Instance | BindingFlags.Public
            );
            if (pointer?.GetValue(runner) is IntPtr native && native != IntPtr.Zero)
                return native.ToInt64();
        }
        catch (Exception)
        {
            // A missing/collected wrapper remains runnerIdentity=0 and cannot replace an
            // attached parent; fail-closed reference identity still applies.
        }
        return 0;
    }

    private static long TryGetUniTaskSourceIdentity(object task)
    {
        if (task == null
            || !TryReadMember(task, "source", out object? source)
            || source == null)
        {
            return 0;
        }

        try
        {
            PropertyInfo? pointer = source.GetType().GetProperty(
                "Pointer",
                BindingFlags.Instance | BindingFlags.Public
            );
            return pointer?.GetValue(source) is IntPtr native && native != IntPtr.Zero
                ? native.ToInt64()
                : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static string TryReadBuilderException(object builder)
    {
        try
        {
            if (!TryReadMember(builder, "ex", out object? exception) || exception == null)
                return string.Empty;
            string type = exception.GetType().FullName ?? exception.GetType().Name;
            string message = TryReadMember(exception, "Message", out object? rawMessage)
                && rawMessage != null
                    ? rawMessage.ToString() ?? string.Empty
                    : exception.ToString() ?? string.Empty;
            return type + ":" + message;
        }
        catch (Exception)
        {
            // Task.Status remains authoritative. Failure to inspect the optional builder
            // exception diagnostic is not itself evidence that the native parent faulted.
            return string.Empty;
        }
    }

    private bool TryAdoptRecoveredCodePopupCore()
    {
        if (_codeSelectPopup is not PopupRegistration existing
            || !existing.IsLive
            || existing.RuntimeGeneration <= 0
            || existing.RuntimeGeneration != _runtimeGeneration
            || existing.OwnerAction != NetherActionKind.None
            || !_startStatusParentCapture.HasCandidateFor(_floorSelectionController)
            || !_startStatusParentCapture.TryAttachPopup(_floorSelectionController!))
        {
            return false;
        }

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
            existing.Popup,
            NetherActionKind.RecoveredCodeOffer,
            _startStatusCodeGeneration,
            _popupSequence
        );
        if (ownership.Sequence <= 0)
            return false;

        _codeSelectPopup = existing with
        {
            Sequence = ownership.Sequence,
            OwnerAction = ownership.OwnerAction,
            OwnerGeneration = ownership.Generation,
        };
        _popupSequence = Math.Max(_popupSequence, ownership.Sequence);
        _recoveredCodeObservedSequence = ownership.Sequence;
        return true;
    }

    private void ObserveCodeListInitializationTaskCore(
        object controller,
        object popup,
        object resultTask
    )
    {
        if (controller == null || popup == null || resultTask == null)
            return;

        bool ownerBound;
        lock (_gate)
        {
            ownerBound = _codeListInitializationEvidence.ObserveTask(
                controller,
                popup,
                resultTask
            );
            if (ownerBound)
                _codeListInitializationTaskWait.ObserveRegistration();
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "code-list-initialization-task-observed"),
            new("ownerBound", ownerBound.ToString()),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("popupType", popup.GetType().FullName ?? popup.GetType().Name),
            new("taskType", resultTask.GetType().FullName ?? resultTask.GetType().Name)
        );
    }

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

    private void ClearCodeSelectionFlow()
    {
        _codeSelectionTask = null;
        _codeSelectionTaskWait.Clear();
        _codeReplacementPopupWait.Clear();
        _codeReplacementTabActivationWait.Clear();
        _codeReplacementSelectionTransaction.Clear();
        _codeReplacementConfirmPopupWait.Clear();
        _codeReplacementConfirmViewWait.Clear();
        _codeReplacementCompletePopupWait.Clear();
        _codeReplacementCompleteViewWait.Clear();
        _codeReplacementConfirmPopup = null;
        _codeReplacementCompletePopup = null;
        _codeListInitializationTaskWait.Clear();
        _codeListInitializationEvidence.Reset();
        _codeSelectionFlow.Clear();
        _codeReceivedConfirmLease.Reset();
        _codeReceivedIsLevelUp = false;
        _codeReceivedController = null;
        ResetStandaloneOverflowReplaceState();
    }

    private void ClearCodeKeepCancelFlow()
    {
        _codeKeepCancelTask = null;
        _codeKeepCancelTaskWait.Clear();
    }

    private void ClearCodeTransformFlow()
    {
        _codeTransformTask = null;
        _codeTransformTaskWait.Clear();
        _codeTransformConfirmPopup = null;
        _codeTransformCompletePopup = null;
    }

    private NetherNativeActionResult SelectFloor(NetherPlannedAction action)
    {
        if (action.FloorLevel < 1 || action.FloorIndex < 0)
            return NetherNativeActionResult.Rejected("invalid-floor-selection");
        object? controller;
        lock (_gate)
        {
            controller = _floorSelectionController;
            if (_floorParentAction != action || _floorParentGeneration < 1)
                return NetherNativeActionResult.BindingUnavailable("missing-floor-parent-ownership");
        }
        if (controller == null)
            return NetherNativeActionResult.BindingUnavailable("missing-floor-selection-controller");

        return TryInvokeExact(
            controller,
            NetherNativeBindingCatalog.FloorClick.Method,
            new object[] { action.FloorLevel, action.FloorIndex },
            "select-floor",
            registerNativeActionTask: false,
            observeTask: RegisterFloorParentTask
        );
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
                NetherAutoClimbController.LogDiagnostic(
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

    private NetherNativeActionResult SelectCode(NetherPlannedAction action)
    {
        if (action.CodeId <= 0)
            return NetherNativeActionResult.Rejected("invalid-code-id");
        if (action.ReplaceCodeId < 0)
            return NetherNativeActionResult.Rejected("invalid-code-replacement");
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeSelectPopup;
        if (registration == null || !IsCurrentFloorOwnedPopup(registration))
            return NetherNativeActionResult.BindingUnavailable("missing-code-offer-popup");
        if (!TryReadMember(registration.Value.Controller, "_selectableMNetherCodeIds", out object? rawOfferIds) || rawOfferIds == null)
        {
            return NetherNativeActionResult.BindingUnavailable("missing-native-code-offer-ids");
        }

        var offerIds = new List<long>();
        foreach (object rawOfferId in Enumerate(rawOfferIds))
        {
            if (!TryConvertInt64(rawOfferId, out long offeredId) || offeredId <= 0)
                return NetherNativeActionResult.BindingUnavailable("invalid-native-code-offer-id");
            offerIds.Add(offeredId);
        }
        if (!NetherCodeOfferSelection.TryResolveIndex(offerIds, action.CodeId, out int offerIndex))
            return NetherNativeActionResult.BindingUnavailable("selected-code-not-unique-in-native-offer");

        // `b__13_3` is OnDetailClick -> OnClickDetail.  It changes the popup's selected detail
        // before the closure-owned confirm task invokes HandleAbyssCodeSelectConfirmAsync.
        NetherNativeActionResult selectDetail = TryInvokeVersionedGeneratedCallback(
            registration.Value.Controller,
            NetherCodePopupNativeBinding.DetailCallbackBinding(CodeSelectPopupControllerTypeName),
            new object?[] { offerIndex, registration.Value.Controller, registration.Value.Popup },
            "select-code-offer-detail"
        );
        if (selectDetail.Kind != NetherNativeActionResultKind.Started)
            return selectDetail;

        lock (_gate)
        {
            if (!_codeSelectionFlow.Begin(action.CodeId, action.ReplaceCodeId, registration.Value.Sequence))
                return NetherNativeActionResult.BindingUnavailable("code-selection-flow-already-in-flight");
            if (!_codeReceivedConfirmLease.Begin(
                    registration.Value.OwnerAction,
                    registration.Value.OwnerGeneration,
                    action.CodeId
                ))
            {
                ClearCodeSelectionFlow();
                return NetherNativeActionResult.BindingUnavailable(
                    "invalid-native-code-received-owner"
                );
            }
            _codeSelectionTask = null;
            _codeSelectionTaskWait.Clear();
            _codeReplacementPopupWait.Clear();
            _codeReplacementTabActivationWait.Clear();
            _codeReplacementSelectionTransaction.Clear();
            _codeReplacementConfirmPopupWait.Clear();
            _codeReplacementConfirmViewWait.Clear();
            _codeReplacementCompletePopupWait.Clear();
            _codeReplacementCompleteViewWait.Clear();
            _codeReplacementConfirmPopup = null;
            _codeReplacementCompletePopup = null;
            _codeListInitializationTaskWait.Clear();
            _codeListInitializationEvidence.Reset();
        }

        // Start the exact full native continuation and retain its returned UniTask directly.
        // Reflection-invoking b__13_2 here is unsafe: the callback synchronously enters this
        // task through a Harmony DMD and nests IL2CPP runtime invokes on the same native stack.
        Type? utilityType = ResolveLoadedType(NetherUtilityTypeName);
        if (utilityType == null)
        {
            lock (_gate)
                ClearCodeSelectionFlow();
            return NetherNativeActionResult.BindingUnavailable(
                "binding-unavailable:code-confirm:missing-nether-utility"
            );
        }
        NetherAutoClimbController.LogDiagnostic(
            "native-code-confirm",
            new("outcome", "direct-task-invoke-start"),
            new("codeId", action.CodeId.ToString(CultureInfo.InvariantCulture)),
            new("replaceCodeId", action.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
            new("controllerType", registration.Value.Controller.GetType().FullName ?? "unknown"),
            new("method", NetherCodePopupNativeBinding.ConfirmTaskShape)
        );
        if (!NetherCodeConfirmTaskInvoker.TryInvoke(
                registration.Value.Controller,
                utilityType,
                action.CodeId,
                NetherCodePopupNativeBinding.ConfirmTaskBinding,
                out object? confirmationTask,
                out string confirmationError
            ))
        {
            lock (_gate)
                ClearCodeSelectionFlow();
            NetherAutoClimbController.LogDiagnostic(
                "native-code-confirm",
                new("outcome", "direct-task-invoke-failed"),
                new("codeId", action.CodeId.ToString(CultureInfo.InvariantCulture)),
                new("detail", confirmationError)
            );
            return NetherNativeActionResult.BindingUnavailable(confirmationError);
        }

        lock (_gate)
        {
            _codeSelectionTask = confirmationTask;
            _codeSelectionTaskWait.ObserveRegistration();
            if (!_codeSelectionFlow.ObserveConfirmationTask())
            {
                ClearCodeSelectionFlow();
                return NetherNativeActionResult.BindingUnavailable(
                    "invalid-native-code-confirmation-sequence"
                );
            }
        }
        NetherAutoClimbController.LogDiagnostic(
            "native-code-confirm",
            new("outcome", "direct-task-started"),
            new("codeId", action.CodeId.ToString(CultureInfo.InvariantCulture)),
            new("replaceCodeId", action.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
            new("taskType", confirmationTask!.GetType().FullName ?? confirmationTask.GetType().Name)
        );
        return NetherNativeActionResult.Started("native-code-confirmation-task-started");
    }

    private NetherNativeActionResult PollCodeSelectionFlow()
    {
        if (_codeSelectionFlow.Stage == NetherCodeSelectionNativeStage.AwaitingConfirmationTask)
        {
            if (_codeSelectionTask == null)
                return _codeSelectionTaskWait.AwaitRegistration("code-confirmation");
            if (!_codeSelectionFlow.ObserveConfirmationTask())
                return NetherNativeActionResult.BindingUnavailable("invalid-native-code-confirmation-sequence");
        }

        if (_codeSelectionFlow.Stage == NetherCodeSelectionNativeStage.AwaitingReplacementPopup)
        {
            PopupRegistration? registration = _codeListPopup;
            if (registration == null || !_codeSelectionFlow.CanSubmitReplacement(registration.Value.Sequence))
            {
                if (_codeSelectionTask != null)
                {
                    NetherNativeActionResult taskResult = PollResultTask(_codeSelectionTask);
                    if (taskResult.Kind != NetherNativeActionResultKind.Started)
                    {
                        return taskResult.Kind == NetherNativeActionResultKind.Completed
                            ? NetherNativeActionResult.BindingUnavailable("native-code-confirmation-completed-before-replace-popup")
                            : taskResult;
                    }
                }
                return _codeReplacementPopupWait.AwaitRegistration("code-replace-popup");
            }

            NetherNativeActionResult replacement = SelectCodeReplacement(registration.Value);
            if (replacement.Kind != NetherNativeActionResultKind.Started
                || _codeSelectionFlow.Stage
                    != NetherCodeSelectionNativeStage.AwaitingReplacementConfirmation)
            {
                return replacement;
            }
        }

        if (_codeSelectionFlow.Stage
            == NetherCodeSelectionNativeStage.AwaitingReplacementConfirmation)
        {
            NetherNativeActionResult confirmation = ConfirmCodeReplacement();
            if (confirmation.Kind != NetherNativeActionResultKind.Completed)
                return confirmation;
        }

        if (_codeSelectionFlow.Stage != NetherCodeSelectionNativeStage.AwaitingCompletion)
            return NetherNativeActionResult.BindingUnavailable("invalid-native-code-selection-stage");
        if (_codeSelectionTask == null)
            return _codeSelectionTaskWait.AwaitRegistration("code-confirmation");

        if (_codeSelectionFlow.ReplacementCodeId > 0)
        {
            NetherNativeActionResult replacementComplete = DismissCodeReplacementCompleteIfNeeded();
            if (replacementComplete.Kind != NetherNativeActionResultKind.Completed)
                return replacementComplete;
        }

        NetherNativeActionResult receivedConfirm = ConfirmCodeReceivedPopupIfNeeded();
        if (receivedConfirm.Kind != NetherNativeActionResultKind.Completed)
            return receivedConfirm;

        NetherNativeActionResult result = PollResultTask(_codeSelectionTask);
        if (result.Kind == NetherNativeActionResultKind.Started)
            return result;
        if (result.Kind != NetherNativeActionResultKind.Completed)
            return result;
        if (!_codeSelectionFlow.CompleteConfirmationTask())
            return NetherNativeActionResult.BindingUnavailable("invalid-native-code-completion-sequence");

        _codeSelectionTask = null;
        _codeSelectionTaskWait.Clear();
        _codeReplacementPopupWait.Clear();
        _codeReplacementConfirmPopupWait.Clear();
        _codeReplacementConfirmViewWait.Clear();
        _codeReplacementCompletePopupWait.Clear();
        _codeReplacementCompleteViewWait.Clear();
        return NetherNativeActionResult.Completed("native-code-confirmation-succeeded");
    }

    private NetherNativeActionResult ConfirmCodeReplacement()
    {
        if (_codeListPopup is not PopupRegistration replacementList
            || !replacementList.IsLive
            || replacementList.RuntimeGeneration != _runtimeGeneration
            || !IsCodeOwnerCurrent(
                replacementList.OwnerAction,
                replacementList.OwnerGeneration
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-list-owner"
            );
        }

        PopupRegistration? confirmation = _codeReplacementConfirmPopup;
        if (confirmation == null)
        {
            if (_codeSelectionTask != null)
            {
                NetherNativeActionResult taskResult = PollResultTask(_codeSelectionTask);
                if (taskResult.Kind != NetherNativeActionResultKind.Started)
                {
                    return taskResult.Kind == NetherNativeActionResultKind.Completed
                        ? NetherNativeActionResult.BindingUnavailable(
                            "native-code-confirmation-completed-before-replacement-confirm-controller"
                        )
                        : taskResult;
                }
            }
            return _codeReplacementConfirmPopupWait.AwaitRegistration(
                "code-replacement-confirm"
            );
        }

        if (!confirmation.Value.IsLive
            || confirmation.Value.RuntimeGeneration != _runtimeGeneration
            || confirmation.Value.OwnerAction != replacementList.OwnerAction
            || confirmation.Value.OwnerGeneration != replacementList.OwnerGeneration
            || !_codeSelectionFlow.CanConfirmReplacement(confirmation.Value.Sequence))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-confirm-owner-or-sequence"
            );
        }

        if (!TryReadInt(confirmation.Value.Controller, "_beforeMNetherCodeId", out long beforeCodeId)
            || !TryReadInt(confirmation.Value.Controller, "_afterMNetherCodeId", out long afterCodeId)
            || !TryReadMember(confirmation.Value.Controller, "_onCompleted", out object? onCompleted))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-confirm-contract"
            );
        }
        if (beforeCodeId <= 0 || afterCodeId <= 0 || onCompleted == null)
        {
            return AwaitCodeReplacementControllerView(
                _codeReplacementConfirmViewWait,
                "code-replacement-confirm-view"
            );
        }
        if (beforeCodeId != _codeSelectionFlow.ReplacementCodeId
            || afterCodeId != _codeSelectionFlow.SelectedCodeId)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "native-code-replacement-confirm-code-mismatch"
            );
        }

        _codeReplacementConfirmViewWait.ObserveRegistration();
        // The native callback may synchronously resume far enough to register the completion
        // popup.  Clear stale evidence before invoking it, never after it returns.
        _codeReplacementCompletePopup = null;
        _codeReplacementCompletePopupWait.Clear();
        _codeReplacementCompleteViewWait.Clear();
        NetherNativeActionResult invoked = TryInvokeBooleanDelegate(
            onCompleted,
            value: true,
            "native-code-replacement-confirm"
        );
        if (invoked.Kind != NetherNativeActionResultKind.Started)
            return invoked;
        if (!_codeSelectionFlow.ConfirmReplacement(confirmation.Value.Sequence))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-confirm-sequence"
            );
        }

        _codeReplacementConfirmPopupWait.ObserveRegistration();
        if (_codeReplacementConfirmPopup is PopupRegistration current
            && current.Sequence == confirmation.Value.Sequence)
        {
            _codeReplacementConfirmPopup = null;
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "code-replacement-confirm-invoked"),
            new("source", "abyss-code-replace-popup"),
            new("owner", replacementList.OwnerAction.ToString()),
            new("ownerGeneration", replacementList.OwnerGeneration.ToString()),
            new("listSequence", replacementList.Sequence.ToString()),
            new("confirmSequence", confirmation.Value.Sequence.ToString()),
            new("selectedCodeId", _codeSelectionFlow.SelectedCodeId.ToString(CultureInfo.InvariantCulture)),
            new("replacedCodeId", _codeSelectionFlow.ReplacementCodeId.ToString(CultureInfo.InvariantCulture))
        );
        return NetherNativeActionResult.Completed("native-code-replacement-confirmed");
    }

    private NetherNativeActionResult DismissCodeReplacementCompleteIfNeeded()
    {
        if (_codeSelectionFlow.ReplacementCompleteDismissed)
        {
            return NetherNativeActionResult.Completed(
                "native-code-replacement-complete-already-dismissed"
            );
        }

        if (_codeListPopup is not PopupRegistration replacementList
            || !replacementList.IsLive
            || replacementList.RuntimeGeneration != _runtimeGeneration
            || !TryReadCodeListPopupType(replacementList.Controller, out int popupType)
            || popupType != 2
            || !IsCodeOwnerCurrent(
                replacementList.OwnerAction,
                replacementList.OwnerGeneration
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-list-owner"
            );
        }

        PopupRegistration? complete = _codeReplacementCompletePopup;
        if (complete == null)
        {
            if (_codeSelectionTask != null)
            {
                NetherNativeActionResult taskResult = PollResultTask(_codeSelectionTask);
                if (taskResult.Kind != NetherNativeActionResultKind.Started)
                {
                    return taskResult.Kind == NetherNativeActionResultKind.Completed
                        ? NetherNativeActionResult.BindingUnavailable(
                            "native-code-confirmation-completed-before-replacement-complete-controller"
                        )
                        : taskResult;
                }
            }
            return _codeReplacementCompletePopupWait.AwaitRegistration(
                "code-replacement-complete"
            );
        }

        if (!complete.Value.IsLive
            || complete.Value.RuntimeGeneration != _runtimeGeneration
            || complete.Value.OwnerAction != replacementList.OwnerAction
            || complete.Value.OwnerGeneration != replacementList.OwnerGeneration
            || !_codeSelectionFlow.CanDismissReplacementComplete(complete.Value.Sequence))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-complete-owner-or-sequence"
            );
        }

        if (!TryReadInt(complete.Value.Controller, "_beforeMNetherCodeId", out long beforeCodeId)
            || !TryReadInt(complete.Value.Controller, "_afterMNetherCodeId", out long afterCodeId))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-complete-contract"
            );
        }
        if (beforeCodeId <= 0 || afterCodeId <= 0)
        {
            return AwaitCodeReplacementControllerView(
                _codeReplacementCompleteViewWait,
                "code-replacement-complete-view"
            );
        }
        if (beforeCodeId != _codeSelectionFlow.ReplacementCodeId
            || afterCodeId != _codeSelectionFlow.SelectedCodeId)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "native-code-replacement-complete-code-mismatch"
            );
        }
        if (complete.Value.Close == null)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "missing-native-code-replacement-complete-close"
            );
        }

        _codeReplacementCompleteViewWait.ObserveRegistration();
        NetherNativeActionResult invoked = TryInvokeNoArgumentDelegate(
            complete.Value.Close,
            "native-code-replacement-complete-close"
        );
        if (invoked.Kind != NetherNativeActionResultKind.Started)
            return invoked;
        if (!_codeSelectionFlow.DismissReplacementComplete(complete.Value.Sequence))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-native-code-replacement-complete-sequence"
            );
        }

        _codeReplacementCompletePopupWait.ObserveRegistration();
        if (_codeReplacementCompletePopup is PopupRegistration current
            && current.Sequence == complete.Value.Sequence)
        {
            _codeReplacementCompletePopup = null;
        }
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "code-replacement-complete-dismissed"),
            new("source", "abyss-code-replace-complete-popup"),
            new("owner", replacementList.OwnerAction.ToString()),
            new("ownerGeneration", replacementList.OwnerGeneration.ToString()),
            new("listSequence", replacementList.Sequence.ToString()),
            new("confirmSequence", _codeSelectionFlow.ReplacementConfirmationSequence.ToString()),
            new("completeSequence", complete.Value.Sequence.ToString()),
            new("selectedCodeId", afterCodeId.ToString(CultureInfo.InvariantCulture)),
            new("replacedCodeId", beforeCodeId.ToString(CultureInfo.InvariantCulture))
        );
        return NetherNativeActionResult.Completed(
            "native-code-replacement-complete-dismissed"
        );
    }

    private NetherNativeActionResult AwaitCodeReplacementControllerView(
        NetherNativeWaitGate wait,
        string stage
    )
    {
        if (_codeSelectionTask != null)
        {
            NetherNativeActionResult taskResult = PollResultTask(_codeSelectionTask);
            if (taskResult.Kind != NetherNativeActionResultKind.Started)
            {
                return taskResult.Kind == NetherNativeActionResultKind.Completed
                    ? NetherNativeActionResult.BindingUnavailable(
                        "native-code-confirmation-completed-before-" + stage
                    )
                    : taskResult;
            }
        }
        return wait.AwaitRegistration(stage);
    }

    private NetherNativeActionResult ConfirmCodeReceivedPopupIfNeeded()
    {
        if (!_codeReceivedConfirmLease.TryGetOwner(
                out NetherActionKind ownerAction,
                out long ownerGeneration
            ))
        {
            return NetherNativeActionResult.Completed("no-code-received-owner");
        }
        if (!IsCodeOwnerCurrent(ownerAction, ownerGeneration))
            return NetherNativeActionResult.BindingUnavailable("stale-code-received-owner");

        NetherCodeReceivedConfirmClaim claim = _codeReceivedConfirmLease.Claim(
            ownerAction,
            ownerGeneration,
            _codeSelectionFlow.SelectedCodeId
        );
        if (claim.Kind == NetherCodeReceivedConfirmClaimKind.None)
            return NetherNativeActionResult.Completed(claim.Detail);
        if (claim.Kind != NetherCodeReceivedConfirmClaimKind.Claimed || claim.Close == null)
        {
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "code-received-confirm-rejected"),
                new("owner", ownerAction.ToString()),
                new("ownerGeneration", ownerGeneration.ToString()),
                new("codeId", _codeSelectionFlow.SelectedCodeId.ToString(CultureInfo.InvariantCulture)),
                new("sequence", claim.Sequence.ToString()),
                new("detail", claim.Detail)
            );
            return NetherNativeActionResult.BindingUnavailable(claim.Detail);
        }

        bool usesLevelUpCallback;
        object? levelUpController = null;
        lock (_gate)
        {
            usesLevelUpCallback = _codeReceivedIsLevelUp;
            levelUpController = usesLevelUpCallback ? _codeReceivedController : null;
        }
        NetherNativeActionResult invoked = usesLevelUpCallback && levelUpController != null
            ? TryInvokeVersionedGeneratedCallback(
                levelUpController,
                NetherLifecycleInteropBindings.AbyssCodeLevelUpConfirmCallback,
                new object?[] { null, claim.Close },
                "native-code-level-up-confirm"
            )
            : TryInvokeNoArgumentDelegate(
                claim.Close,
                "native-code-received-confirm"
            );
        NetherAutoClimbController.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "code-received-confirm-invoked"),
            new("owner", ownerAction.ToString()),
            new("ownerGeneration", ownerGeneration.ToString()),
            new("codeId", _codeSelectionFlow.SelectedCodeId.ToString(CultureInfo.InvariantCulture)),
            new("sequence", claim.Sequence.ToString()),
            new("outcome", invoked.Kind.ToString()),
            new("detail", invoked.Detail)
        );
        return invoked;
    }

    private bool IsCodeOwnerCurrent(NetherActionKind ownerAction, long ownerGeneration) =>
        ownerAction switch
        {
            NetherActionKind.SelectFloor =>
                _floorParentAction?.Kind == NetherActionKind.SelectFloor
                && ownerGeneration == _floorParentGeneration,
            NetherActionKind.BattleSettlement =>
                ownerGeneration == _battleResultCodeGeneration
                && _battleResultContinuation.HasObservation
                && !_battleResultContinuation.NextInvoked,
            NetherActionKind.RecoveredCodeOffer =>
                ownerGeneration == _startStatusCodeGeneration
                && _startStatusParentCapture.IsReady(_floorSelectionController),
            _ => false,
        };

    private NetherNativeActionResult SelectCodeReplacement(PopupRegistration registration)
    {
        if (!IsCurrentFloorOwnedPopup(registration))
            return NetherNativeActionResult.BindingUnavailable("stale-native-code-replacement-popup");
        if (!TryReadMember(registration.Controller, "_popupType", out object? rawPopupType)
            || rawPopupType == null
            || !TryConvertInt32(rawPopupType, out int popupType)
            || popupType != 2) // Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType.Replace
        {
            return NetherNativeActionResult.BindingUnavailable("missing-or-nonreplace-native-code-list-popup");
        }
        if (!_codeSelectionFlow.CanSubmitReplacement(registration.Sequence))
            return _codeReplacementPopupWait.AwaitRegistration("code-replace-popup");

        NetherNativeActionResult initialization = PollCodeListInitializationTask(registration);
        if (initialization.Kind != NetherNativeActionResultKind.Completed)
            return initialization;

        if (!TryReadMember(registration.Controller, "_afterMNetherCodeId", out object? rawReplacementId)
            || rawReplacementId == null
            || !TryConvertInt64(rawReplacementId, out long expectedReplacementId)
            || expectedReplacementId <= 0)
        {
            return NetherNativeActionResult.BindingUnavailable("missing-native-code-replacement-id");
        }

        // The popup's `_afterMNetherCodeId` is the newly selected offer.  It must agree with the
        // action selected from the server-generated offer before we choose any code to remove.
        if (expectedReplacementId != _codeSelectionFlow.SelectedCodeId)
            return NetherNativeActionResult.BindingUnavailable("native-code-replacement-offer-mismatch");

        // `_afterMNetherCodeId` is the added code; select the planned code-to-remove from the exact
        // native dictionary/tab map. The packaged controller's OnChangeTab updates only its
        // model/view; OnClickThumbnail and OnClickReplace both read popup._tabGroupView.CurrentIndex.
        // Drive the real TabGroupView and wait for that visible index before clicking.
        long removeCodeId = _codeSelectionFlow.ReplacementCodeId;
        if (removeCodeId <= 0)
            return NetherNativeActionResult.BindingUnavailable("missing-pending-code-replacement-id");
        if (!TryFindCodeListSelection(registration.Controller, removeCodeId, out int tabIndex, out int modelIndex, out string mapError))
            return NetherNativeActionResult.BindingUnavailable(mapError);

        if (!TryReadMember(registration.Popup, "_tabGroupView", out object? rawTabGroup)
            || rawTabGroup == null
            || !TryReadInt32(rawTabGroup, "CurrentIndex", out int currentTabIndex))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "missing-native-code-replacement-tab-group"
            );
        }
        NetherCodeListSelectionStep tabStep = _codeReplacementSelectionTransaction.Advance(
            registration.Sequence,
            tabIndex,
            currentTabIndex
        );
        if (tabStep.Kind == NetherCodeListSelectionStepKind.Invalid)
            return NetherNativeActionResult.BindingUnavailable(tabStep.Detail);
        if (tabStep.Kind == NetherCodeListSelectionStepKind.RequestTabActivation)
        {
            _codeReplacementTabActivationWait.Clear();
            NetherNativeActionResult activate = TryInvokeExact(
                rawTabGroup,
                NetherNativeBindingCatalog.TabGroupUpdate.Method,
                new object[] { tabIndex },
                "activate-code-replacement-tab",
                registerNativeActionTask: false
            );
            if (activate.Kind != NetherNativeActionResultKind.Started)
                return activate;
            return NetherNativeActionResult.Started(
                "awaiting-native-code-replacement-tab-activation"
            );
        }
        if (tabStep.Kind == NetherCodeListSelectionStepKind.AwaitTabActivation)
        {
            if (_codeSelectionTask != null)
            {
                NetherNativeActionResult parent = PollResultTask(_codeSelectionTask);
                if (parent.Kind != NetherNativeActionResultKind.Started)
                {
                    return parent.Kind == NetherNativeActionResultKind.Completed
                        ? NetherNativeActionResult.BindingUnavailable(
                            "native-code-confirmation-completed-before-replacement-tab-activation"
                        )
                        : parent;
                }
            }
            return _codeReplacementTabActivationWait.AwaitRegistration(
                "code-replacement-tab-activation"
            );
        }

        _codeReplacementTabActivationWait.ObserveRegistration();
        NetherNativeActionResult thumbnail = TryInvokeExact(
            registration.Controller,
            NetherNativeBindingCatalog.CodeListThumbnail.Method,
            new object[] { modelIndex },
            "select-code-replacement-thumbnail",
            registerNativeActionTask: false
        );
        if (thumbnail.Kind != NetherNativeActionResultKind.Started)
            return thumbnail;
        if (!TryReadInt32(rawTabGroup, "CurrentIndex", out int verifiedTabIndex))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "missing-native-code-replacement-current-tab"
            );
        }
        if (!TryReadCodeListBucketSelection(
                registration.Controller,
                tabIndex,
                out IReadOnlyList<NetherCodeListThumbnailSelection>? selection,
                out string selectionError
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(selectionError);
        }
        if (!NetherCodeListSelectionTransaction.TryVerifySelection(
                tabIndex,
                verifiedTabIndex,
                removeCodeId,
                selection!,
                out string verificationError
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(verificationError);
        }
        lock (_gate)
        {
            _codeReplacementConfirmPopup = null;
            _codeReplacementCompletePopup = null;
            _codeReplacementConfirmPopupWait.Clear();
            _codeReplacementConfirmViewWait.Clear();
            _codeReplacementCompletePopupWait.Clear();
            _codeReplacementCompleteViewWait.Clear();
        }
        NetherNativeActionResult replace = TryInvokeExact(
            registration.Controller,
            NetherNativeBindingCatalog.CodeListReplace.Method,
            Array.Empty<object>(),
            "confirm-code-replacement",
            registerNativeActionTask: false
        );
        if (replace.Kind != NetherNativeActionResultKind.Started)
            return replace;
        if (!_codeSelectionFlow.SubmitReplacement(registration.Sequence))
            return NetherNativeActionResult.BindingUnavailable("invalid-native-code-replacement-sequence");
        _codeReplacementPopupWait.ObserveRegistration();
        return NetherNativeActionResult.Started("native-code-replacement-selected");
    }

    private NetherNativeActionResult PollCodeListInitializationTask(
        PopupRegistration registration
    )
    {
        if (!_codeListInitializationEvidence.TryGetTask(
                registration.Controller,
                registration.Popup,
                registration.OwnerAction,
                registration.OwnerGeneration,
                registration.Sequence,
                out object? task
            )
            || task == null)
        {
            return _codeListInitializationTaskWait.AwaitRegistration(
                "code-list-initialization"
            );
        }

        NetherNativeActionResult result = PollResultTask(task);
        if (result.Kind == NetherNativeActionResultKind.Started)
        {
            return NetherNativeActionResult.Started(
                "awaiting-native-code-list-initialization"
            );
        }
        if (result.Kind == NetherNativeActionResultKind.Completed)
        {
            _codeListInitializationTaskWait.ObserveRegistration();
            return NetherNativeActionResult.Completed(
                "native-code-list-initialization-succeeded"
            );
        }
        return result;
    }

    NetherOwnedPopupCodeReloadStart INetherOwnedPopupNativeStagePort.CaptureCodeReloadStart(
        NetherOwnedPopupStageOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(NetherRuntimePopupKind.CodeOffer, owner))
            return NetherOwnedPopupCodeReloadStart.Failure("missing-code-select-popup");
        NetherRuntimeSnapshotResult snapshot = TryCaptureBattleResultCodeSnapshot();
        if (!snapshot.IsSuccess)
            return NetherOwnedPopupCodeReloadStart.Failure("code-reload-snapshot:" + snapshot.Detail);
        return new NetherOwnedPopupCodeReloadStart(
            snapshot.Snapshot!.CodeReloadCount,
            TryGetCodeCandidates(),
            string.Empty
        );
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeReload(
        NetherCodeReloadEpochOwner owner
    )
    {
        if (!IsCurrentOwnedPopup(
                NetherRuntimePopupKind.CodeOffer,
                new NetherOwnedPopupStageOwner(owner.OwnerAction, owner.Generation, owner.Sequence, 0)
            ))
        {
            return NetherNativeActionResult.BindingUnavailable("missing-code-select-popup");
        }
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeSelectPopup;
        if (registration == null)
            return NetherNativeActionResult.BindingUnavailable("missing-code-select-popup");

        NetherNativeActionResult invoke = TryInvokeExact(
            registration.Value.Controller,
            NetherNativeBindingCatalog.CodeReroll.Method,
            new[] { registration.Value.Popup },
            "reload-code"
        );
        if (invoke.Kind != NetherNativeActionResultKind.Started)
            return invoke;

        // As with Shop purchase, this native mutation has already been attempted.  An exact
        // boxed UniTask is mandatory for safe observation; do not retry RerollAsync if a game
        // version stops exposing it through the selected signature.
        if (_nativeActionTask == null)
            return NetherNativeActionResult.BindingUnavailable("code-reload-missing-native-task");
        return invoke;
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeKeepCancel(
        NetherCodeKeepCancelOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeSelectPopup;
        if (registration == null
            || !IsCurrentOwnedPopup(
                NetherRuntimePopupKind.CodeOffer,
                new NetherOwnedPopupStageOwner(
                    owner.OwnerAction,
                    owner.Generation,
                    owner.Sequence,
                    owner.DecisionEpoch
                )
            ))
        {
            return NetherNativeActionResult.BindingUnavailable("missing-code-select-popup");
        }

        lock (_gate)
        {
            _codeKeepCancelTask = null;
            _codeKeepCancelTaskWait.Clear();
        }

        // Packaged ISIL proves b__13_0 merely invokes _onCancel; that native closure starts
        // HandleCancelSequenceAsync(...).Forget() without crossing the managed interop wrapper.
        // Start that exact complete task directly and retain its boxed return value, while the
        // already-begun owner/generation/sequence/epoch coordinator remains the only parent gate.
        Type? utilityType = ResolveLoadedType(NetherUtilityTypeName);
        if (utilityType == null)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "binding-unavailable:code-cancel:missing-nether-utility"
            );
        }
        NetherAutoClimbController.LogDiagnostic(
            "native-code-cancel",
            new("outcome", "direct-task-invoke-start"),
            new("controllerType", registration.Value.Controller.GetType().FullName ?? "unknown"),
            new("method", NetherCodePopupNativeBinding.CancelTaskShape)
        );
        if (!NetherCodeCancelTaskInvoker.TryInvoke(
                registration.Value.Controller,
                utilityType,
                NetherCodePopupNativeBinding.CancelTaskBinding,
                out object? cancelTask,
                out string cancelError
            ))
        {
            lock (_gate)
            {
                _codeKeepCancelTask = null;
                _codeKeepCancelTaskWait.Clear();
            }
            NetherAutoClimbController.LogDiagnostic(
                "native-code-cancel",
                new("outcome", "direct-task-invoke-failed"),
                new("detail", cancelError)
            );
            return cancelError.StartsWith("native-code-cancel-task-exception:", StringComparison.Ordinal)
                ? NetherNativeActionResult.UnknownOutcome(cancelError)
                : NetherNativeActionResult.BindingUnavailable(cancelError);
        }

        lock (_gate)
        {
            if (!ObserveOwnedPopupKeepCancelTask(owner))
            {
                _codeKeepCancelTask = null;
                _codeKeepCancelTaskWait.Clear();
                return NetherNativeActionResult.UnknownOutcome(
                    "native-code-cancel-task-owner-registration-failed"
                );
            }
            _codeKeepCancelTask = cancelTask;
            _codeKeepCancelTaskWait.ObserveRegistration();
        }
        NetherAutoClimbController.LogDiagnostic(
            "native-code-cancel",
            new("outcome", "direct-task-started"),
            new("taskType", cancelTask!.GetType().FullName ?? cancelTask.GetType().Name)
        );
        return NetherNativeActionResult.Started("native-code-cancel-task-started");
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.PollCodeKeepCancelTask(
        NetherCodeKeepCancelOwner owner
    )
    {
        object? task;
        lock (_gate)
        {
            task = _codeKeepCancelTask;
            if (task == null)
                return _codeKeepCancelTaskWait.AwaitRegistration("code-keep-cancel");
        }

        NetherNativeActionResult result = PollResultTask(task);
        if (result.Kind != NetherNativeActionResultKind.Started)
        {
            lock (_gate)
            {
                _codeKeepCancelTask = null;
                _codeKeepCancelTaskWait.Clear();
            }
        }
        return result;
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeTransform(
        NetherCodeTransformOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeListPopup;
        if (registration is not PopupRegistration list
            || !list.IsLive
            || list.RuntimeGeneration != _runtimeGeneration
            || list.OwnerAction != owner.OwnerAction
            || list.OwnerGeneration != owner.Generation
            || list.Sequence != owner.Sequence
            || !TryReadCodeListPopupType(list.Controller, out int popupType)
            || popupType != 1)
        {
            return LogCodeTransformNative(
                "list-select",
                NetherNativeActionResult.BindingUnavailable("missing-owned-change-code-list-popup"),
                owner
            );
        }
        if (!TryFindCodeListSelection(
                list.Controller,
                owner.ReplaceCodeId,
                out int tabIndex,
                out int modelIndex,
                out string mapError
            ))
        {
            return LogCodeTransformNative(
                "list-select",
                NetherNativeActionResult.BindingUnavailable(mapError),
                owner
            );
        }

        lock (_gate)
        {
            _codeTransformTask = null;
            _codeTransformTaskWait.Clear();
            _codeTransformConfirmPopup = null;
            _codeTransformCompletePopup = null;
        }

        Type? utilityType = ResolveLoadedType(NetherUtilityTypeName);
        if (utilityType == null)
        {
            return LogCodeTransformNative(
                "list-select",
                NetherNativeActionResult.BindingUnavailable(
                    "binding-unavailable:code-transform:missing-nether-utility"
                ),
                owner
            );
        }
        NetherAutoClimbController.LogDiagnostic(
            "native-code-transform",
            new("outcome", "direct-task-invoke-start"),
            new("beforeCodeId", owner.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
            new("controllerType", list.Controller.GetType().FullName ?? "unknown"),
            new("method", NetherCodeTransformNativeBinding.TransformTaskShape)
        );
        if (!NetherCodeTransformTaskInvoker.TryInvoke(
                list.Controller,
                utilityType,
                owner.ReplaceCodeId,
                NetherCodeTransformNativeBinding.TransformTaskBinding,
                out object? transformTask,
                out string transformError
            ))
        {
            lock (_gate)
            {
                _codeTransformTask = null;
                _codeTransformTaskWait.Clear();
            }
            NetherAutoClimbController.LogDiagnostic(
                "native-code-transform",
                new("outcome", "direct-task-invoke-failed"),
                new("beforeCodeId", owner.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
                new("detail", transformError)
            );
            NetherNativeActionResult failed = transformError.StartsWith(
                "native-code-transform-task-exception:",
                StringComparison.Ordinal
            )
                ? NetherNativeActionResult.UnknownOutcome(transformError)
                : NetherNativeActionResult.BindingUnavailable(transformError);
            return LogCodeTransformNative("list-select", failed, owner);
        }

        lock (_gate)
        {
            if (!ObserveOwnedPopupCodeTransformTask(owner))
            {
                _codeTransformTask = null;
                _codeTransformTaskWait.Clear();
                return LogCodeTransformNative(
                    "list-select",
                    NetherNativeActionResult.UnknownOutcome(
                        "native-code-transform-task-owner-registration-failed"
                    ),
                    owner
                );
            }
            _codeTransformTask = transformTask;
            _codeTransformTaskWait.ObserveRegistration();
        }
        NetherAutoClimbController.LogDiagnostic(
            "native-code-transform",
            new("outcome", "direct-task-started"),
            new("beforeCodeId", owner.ReplaceCodeId.ToString(CultureInfo.InvariantCulture)),
            new("taskType", transformTask!.GetType().FullName ?? transformTask.GetType().Name)
        );
        return LogCodeTransformNative(
            "list-select",
            NetherNativeActionResult.Started("start-code-transform"),
            owner,
            "tab=" + tabIndex + ",model=" + modelIndex
        );
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeTransformConfirm(
        NetherCodeTransformOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeTransformConfirmPopup;
        if (registration == null)
            return AwaitCodeTransformSupportPopup("confirm", owner);
        if (!IsMatchingCodeTransformSupport(registration.Value, owner))
        {
            return LogCodeTransformNative(
                "confirm",
                NetherNativeActionResult.BindingUnavailable("invalid-code-transform-confirm-popup"),
                owner
            );
        }

        NetherNativeActionResult invoked = InvokeCodeChangeConfirmation(
            registration.Value.Controller,
            owner.ReplaceCodeId,
            "confirm-code-transform"
        );
        if (invoked.Kind != NetherNativeActionResultKind.Started)
            return LogCodeTransformNative("confirm", invoked, owner);
        lock (_gate)
        {
            if (_codeTransformConfirmPopup is PopupRegistration current
                && current.Sequence == registration.Value.Sequence)
            {
                _codeTransformConfirmPopup = null;
            }
        }
        return LogCodeTransformNative(
            "confirm",
            NetherNativeActionResult.Completed("native-code-transform-confirmed"),
            owner
        );
    }

    private static NetherNativeActionResult InvokeCodeChangeConfirmation(
        object controller,
        long expectedCodeId,
        string action
    )
    {
        if (expectedCodeId <= 0
            || !TryReadInt(controller, "_mNetherCodeId", out long popupCodeId)
            || popupCodeId != expectedCodeId
            || !TryReadMember(controller, "_onCompleted", out object? onCompleted)
            || onCompleted == null)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "invalid-code-change-confirm-popup"
            );
        }

        return TryInvokeVersionedGeneratedCallback(
            controller,
            NetherCodeTransformNativeBinding.ConfirmCallbackBinding,
            new object?[] { null, onCompleted },
            action
        );
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.InvokeCodeTransformCompleteClose(
        NetherCodeTransformOwner owner
    )
    {
        PopupRegistration? registration;
        lock (_gate)
            registration = _codeTransformCompletePopup;
        if (registration == null)
            return AwaitCodeTransformSupportPopup("complete", owner);
        if (!IsMatchingCodeTransformSupport(registration.Value, owner)
            || registration.Value.Close == null
            || !TryReadInt(registration.Value.Controller, "_beforeMNetherCodeId", out long beforeCodeId)
            || !TryReadInt(registration.Value.Controller, "_afterMNetherCodeId", out long afterCodeId)
            || beforeCodeId != owner.ReplaceCodeId
            || afterCodeId <= 0
            || afterCodeId == beforeCodeId)
        {
            return LogCodeTransformNative(
                "complete",
                NetherNativeActionResult.BindingUnavailable("invalid-code-transform-complete-popup"),
                owner
            );
        }

        NetherNativeActionResult invoked = TryInvokeVersionedGeneratedCallback(
            registration.Value.Controller,
            NetherCodeTransformNativeBinding.CompleteCloseCallbackBinding,
            new object?[] { null, registration.Value.Popup, registration.Value.Close },
            "close-code-transform-complete"
        );
        if (invoked.Kind != NetherNativeActionResultKind.Started)
            return LogCodeTransformNative("complete", invoked, owner);
        lock (_gate)
        {
            if (_codeTransformCompletePopup is PopupRegistration current
                && current.Sequence == registration.Value.Sequence)
            {
                _codeTransformCompletePopup = null;
            }
        }
        return LogCodeTransformNative(
            "complete",
            NetherNativeActionResult.Completed("native-code-transform-complete-closed"),
            owner,
            "afterCodeId=" + afterCodeId
        );
    }

    NetherNativeActionResult INetherOwnedPopupNativeStagePort.PollCodeTransformCompletion(
        NetherCodeTransformOwner owner
    )
    {
        object? task;
        lock (_gate)
        {
            if (OwnedPopupTransformOwner is not NetherCodeTransformOwner expected || expected != owner)
            {
                return LogCodeTransformNative(
                    "task-terminal",
                    NetherNativeActionResult.BindingUnavailable("code-transform-task-owner-lost"),
                    owner
                );
            }
            task = _codeTransformTask;
            if (task == null)
                return _codeTransformTaskWait.AwaitRegistration("code-transform");
        }

        NetherNativeActionResult result = PollResultTask(task);
        if (result.Kind != NetherNativeActionResultKind.Started)
        {
            lock (_gate)
            {
                _codeTransformTask = null;
                _codeTransformTaskWait.Clear();
            }
        }
        return LogCodeTransformNative("task-terminal", result, owner);
    }

    private bool IsMatchingCodeTransformSupport(
        PopupRegistration registration,
        NetherCodeTransformOwner owner
    ) => registration.IsLive
        && registration.RuntimeGeneration > 0
        && registration.RuntimeGeneration == _runtimeGeneration
        && registration.OwnerAction == owner.OwnerAction
        && registration.OwnerGeneration == owner.Generation
        && registration.Sequence > owner.Sequence
        && _floorParentAction?.Kind == NetherActionKind.SelectFloor
        && _floorParentGeneration == owner.Generation;

    private NetherNativeActionResult AwaitCodeTransformSupportPopup(
        string stage,
        NetherCodeTransformOwner owner
    )
    {
        object? task;
        lock (_gate)
            task = _codeTransformTask;
        if (task == null)
        {
            return LogCodeTransformNative(
                stage,
                NetherNativeActionResult.Started("await-code-transform-" + stage + "-popup"),
                owner
            );
        }

        NetherNativeActionResult taskState = PollResultTask(task);
        NetherNativeActionResult result = taskState.Kind switch
        {
            NetherNativeActionResultKind.Started =>
                NetherNativeActionResult.Started("await-code-transform-" + stage + "-popup"),
            NetherNativeActionResultKind.Completed =>
                NetherNativeActionResult.BindingUnavailable("code-transform-task-completed-before-" + stage + "-popup"),
            _ => taskState,
        };
        return LogCodeTransformNative(stage, result, owner);
    }

    private static NetherNativeActionResult LogCodeTransformNative(
        string stage,
        NetherNativeActionResult result,
        NetherCodeTransformOwner owner,
        string? extra = null
    )
    {
        NetherAutoClimbController.LogDiagnostic(
            "code-transform",
            new("stage", stage),
            new("outcome", result.Kind.ToString()),
            new("detail", result.Detail),
            new("generation", owner.Generation.ToString()),
            new("sequence", owner.Sequence.ToString()),
            new("beforeCodeId", owner.ReplaceCodeId.ToString()),
            new("extra", extra ?? "-")
        );
        return result;
    }

    private NetherNativeActionResult Continue(NetherPlannedAction action)
    {
        if (action.TicketCount != 1)
            return NetherNativeActionResult.Rejected("continue-requires-exactly-one-ticket");
        return StartCheckpointNativeFlow(action);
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
            NetherAutoClimbController.LogDiagnostic(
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
            NetherAutoClimbController.LogDiagnostic(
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

    private static bool TryReadOwnedReturnConfirmOk(
        object confirmController,
        object continueController,
        out object? onClickOk,
        out string error
    )
    {
        onClickOk = null;
        try
        {
            if (!TryReadMember(confirmController, "_onClickOk", out object? ok)
                || ok is not Il2CppSystem.Delegate okDelegate)
            {
                error = "return-confirm-ok-action-unavailable";
                return false;
            }
            Type? closureType = ResolveLoadedType(NetherCheckpointContinueNativeBinding.ReturnConfirmClosureTypeName);
            MethodInfo? tryCast = typeof(Il2CppObjectBase).GetMethod(
                nameof(Il2CppObjectBase.TryCast),
                Type.EmptyTypes
            );
            Il2CppSystem.Object? target = okDelegate.Target;
            object? closure = closureType != null && tryCast != null && target != null
                ? tryCast.MakeGenericMethod(closureType).Invoke(target, null)
                : null;
            if (closure == null)
            {
                error = "return-confirm-ok-target-not-continue-return-closure";
                return false;
            }
            if (!TryReadMember(closure, "__4__this", out object? owner)
                || !TryReadMember(closure, "controller", out object? child)
                || !IsSameNativeObject(owner, continueController)
                || !IsSameNativeObject(child, confirmController))
            {
                error = "return-confirm-owner-mismatch";
                return false;
            }
            onClickOk = ok;
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            Exception detail = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            error = "return-confirm-ownership-exception:" + detail.GetType().Name + ":" + detail.Message;
            return false;
        }
    }

    private static bool IsSameNativeObject(object? left, object? right) =>
        left is Il2CppObjectBase a
        && right is Il2CppObjectBase b
        && a.Pointer != IntPtr.Zero
        && a.Pointer == b.Pointer;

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
                NetherAutoClimbController.LogDiagnostic(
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
                    NetherAutoClimbController.LogDiagnostic(
                        "checkpoint-skip-opening-timeout",
                        new("outcome", "terminal-fail"),
                        new("sequence", registration.Sequence.ToString()),
                        new("ownerGeneration", registration.OwnerGeneration.ToString())
                    );
                    return TerminalCheckpointFailure(
                        NetherNativeActionResult.BindingUnavailable(step.Detail)
                    );
                case NetherSkipPopupStepKind.FailNotClosed:
                    NetherAutoClimbController.LogDiagnostic(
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
                        NetherAutoClimbController.LogDiagnostic(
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
                    NetherAutoClimbController.LogDiagnostic(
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

            NetherAutoClimbController.LogDiagnostic(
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

    private NetherNativeActionResult ConfirmBoostOneTicket(PopupRegistration registration)
    {
        if (!NetherCodePopupInteropResolver.TryResolveGeneratedCallback(
                registration.Controller.GetType(),
                NetherCheckpointContinueNativeBinding.BoostSetCountInterop,
                out string setError,
                out object? singleton,
                out MethodInfo? setMethod
            ))
            return NetherNativeActionResult.BindingUnavailable(setError);
        if (!NetherCodePopupInteropResolver.TryResolveGeneratedCallback(
                registration.Controller.GetType(),
                NetherCheckpointContinueNativeBinding.BoostConfirmInterop,
                out string confirmError,
                out object? confirmSingleton,
                out MethodInfo? confirmMethod
            ))
            return NetherNativeActionResult.BindingUnavailable(confirmError);

        try
        {
            setMethod!.Invoke(singleton, new object[]
            {
                NetherCheckpointContinueNativeBinding.ExactTicketCount,
                registration.Controller,
                registration.Popup,
            });
            object? unit = CreateDefaultValue(confirmMethod!.GetParameters()[0].ParameterType);
            confirmMethod.Invoke(confirmSingleton, new[] { unit, registration.Controller, registration.Popup });
            return NetherNativeActionResult.Started("native-boost-confirm-one-ticket");
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(FormatInvocationException("confirm-boost", ex));
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome("confirm-boost-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private static NetherNativeActionResult ToNativeResult(NetherResultSceneStep step) => step.Kind switch
    {
        NetherResultSceneStepKind.Pending => NetherNativeActionResult.Started(step.Detail),
        NetherResultSceneStepKind.Succeeded => NetherNativeActionResult.Completed(step.Detail),
        NetherResultSceneStepKind.BindingUnavailable => NetherNativeActionResult.BindingUnavailable(step.Detail),
        NetherResultSceneStepKind.Canceled => NetherNativeActionResult.UnknownOutcome(step.Detail),
        _ => NetherNativeActionResult.UnknownOutcome(step.Detail),
    };

    private static NetherNativeActionResult PollResultTask(object task)
    {
        return NetherNativeTaskStatusPoller.Poll(() =>
        {
            bool found = TryReadMember(task, "Status", out object? rawStatus);
            return found
                ? NetherNativeTaskStatusRead.Available(rawStatus)
                : NetherNativeTaskStatusRead.Missing();
        });
    }

    private bool TryCompleteBattleTask(ref object? task, BattleTaskKind kind, out NetherNativeActionResult result)
    {
        if (task == null)
        {
            result = NetherNativeActionResult.Completed("no-battle-task");
            return true;
        }
        result = PollResultTask(task);
        if (result.Kind == NetherNativeActionResultKind.Started)
            return false;
        task = null;
        if (result.Kind != NetherNativeActionResultKind.Completed)
            return false;

        switch (kind)
        {
            case BattleTaskKind.Start:
                _battleActive = true;
                break;
            case BattleTaskKind.Clear:
                _battleActive = false;
                _battleClearObserved = true;
                _battleCloseObserved = false;
                break;
            case BattleTaskKind.Close:
                _battleActive = false;
                _battleCloseObserved = true;
                _battleClearObserved = false;
                break;
        }
        return true;
    }

    private NetherNativeActionResult TryInvokeExact(
        object target,
        NetherNativeMethodDescriptor descriptor,
        object[] arguments,
        string action,
        bool registerNativeActionTask = true,
        Action<object?>? observeTask = null
    ) => TryInvokeExactCore(
        target.GetType(),
        target,
        descriptor,
        InstanceFlags,
        arguments,
        action,
        registerNativeActionTask,
        observeTask
    );

    private NetherNativeActionResult TryInvokeExactStatic(
        Type targetType,
        NetherNativeMethodDescriptor descriptor,
        object[] arguments,
        string action,
        bool registerNativeActionTask = true,
        Action<object?>? observeTask = null
    ) => TryInvokeExactCore(
        targetType,
        null,
        descriptor,
        StaticFlags,
        arguments,
        action,
        registerNativeActionTask,
        observeTask
    );

    private NetherNativeActionResult TryInvokeExactCore(
        Type targetType,
        object? target,
        NetherNativeMethodDescriptor descriptor,
        BindingFlags flags,
        object[] arguments,
        string action,
        bool registerNativeActionTask,
        Action<object?>? observeTask
    )
    {
        if (!TryResolveExactMethod(targetType, descriptor, flags, out string error, out MethodInfo? method))
            return NetherNativeActionResult.BindingUnavailable(error);
        try
        {
            object? result = method!.Invoke(target, arguments);
            observeTask?.Invoke(result);
            if (registerNativeActionTask)
                RegisterNativeActionTask(result);
            return NetherNativeActionResult.Started("native-" + action);
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(FormatInvocationException(action, ex));
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome(
                "native-" + action + "-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    private bool TryResolveNetherTypeRaw(
        out int rawNetherType,
        object? netherModel = null,
        object? popupController = null
    )
    {
        if (TryReadRawNetherType(netherModel, "NetherType", out rawNetherType)
            || TryReadRawNetherType(popupController, "_netherType", out rawNetherType))
        {
            lock (_gate)
                _lastObservedNetherType = rawNetherType;
            return true;
        }

        object? floorSelection;
        object? activeCodeSelectController;
        object? battleResultViewController;
        int lastObservedRaw;
        lock (_gate)
        {
            floorSelection = _floorSelectionController;
            activeCodeSelectController = _codeSelectPopup is PopupRegistration current && current.IsLive
                ? current.Controller
                : null;
            battleResultViewController = _battleResultViewController;
            lastObservedRaw = _lastObservedNetherType;
        }
        if ((floorSelection != null
                && TryReadMember(floorSelection, "_netherModel", out object? activeModel)
                && TryReadRawNetherType(activeModel, "NetherType", out rawNetherType))
            || (battleResultViewController != null
                && TryReadMember(battleResultViewController, "_model", out object? resultModel)
                && TryReadRawNetherType(resultModel, "NetherType", out rawNetherType))
            || TryReadRawNetherType(activeCodeSelectController, "_netherType", out rawNetherType))
        {
            lock (_gate)
                _lastObservedNetherType = rawNetherType;
            return true;
        }
        if (lastObservedRaw is 1 or 2)
        {
            rawNetherType = lastObservedRaw;
            return true;
        }
        rawNetherType = 0;
        return false;
    }

    private static bool TryReadRawNetherType(object? target, string memberName, out int rawNetherType)
    {
        rawNetherType = 0;
        if (target == null
            || !TryReadMember(target, memberName, out object? raw)
            || raw == null
            || !TryConvertInt32(raw, out int value)
            || value is not (1 or 2))
        {
            return false;
        }
        rawNetherType = value;
        return true;
    }

    private bool TryResolveNetherType(
        NetherDataStore? dataStore,
        out NetherType netherType,
        object? netherModel = null,
        object? popupController = null
    )
    {
        if (TryResolveNetherTypeRaw(out int rawNetherType, netherModel, popupController))
        {
            netherType = (NetherType)rawNetherType;
            return IsValidNetherType(netherType);
        }
        if (dataStore != null)
        {
            NetherType synced = dataStore.GetLastSyncedNetherType();
            if (IsValidNetherType(synced))
            {
                netherType = synced;
                return true;
            }
        }

        netherType = default;
        return false;
    }

    private static bool TryReadNetherType(object? target, string memberName, out NetherType netherType)
    {
        netherType = default;
        if (target == null
            || !TryReadMember(target, memberName, out object? raw)
            || raw == null
            || !TryConvertInt32(raw, out int value))
        {
            return false;
        }

        NetherType candidate = (NetherType)value;
        if (!IsValidNetherType(candidate))
            return false;
        netherType = candidate;
        return true;
    }

    private static bool IsValidNetherType(NetherType netherType) =>
        netherType is NetherType.Nether1 or NetherType.Nether2;

    private void RegisterNativeActionTask(object? task)
    {
        if (task == null)
            return;
        lock (_gate)
            _nativeActionTask = task;
    }

    private void RegisterReadOnlyRefreshTask(object? task)
    {
        if (task == null)
            return;
        lock (_gate)
            _readOnlyRefreshTask = task;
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

    private void RegisterFloorParentTask(object? task)
    {
        if (task == null)
            return;
        lock (_gate)
        {
            if (_floorParentAction == null)
                return;
            _floorEventSequenceTaskFlow.ObserveClickTask(task);
        }
    }

    private static NetherNativeActionResult TryInvokeNoArgumentDelegate(object callback, string action)
    {
        if (!TryResolveExactMethod(callback.GetType(), NetherNativeBindingCatalog.NoArgumentDelegateInvoke, InstanceFlags, out string error, out MethodInfo? invoke))
            return NetherNativeActionResult.BindingUnavailable(error);
        try
        {
            invoke!.Invoke(callback, Array.Empty<object>());
            return NetherNativeActionResult.Started(action);
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(FormatInvocationException(action, ex));
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome(action + "-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private static NetherNativeActionResult TryInvokeBooleanDelegate(
        object callback,
        bool value,
        string action
    )
    {
        if (!TryResolveExactMethod(
                callback.GetType(),
                NetherNativeBindingCatalog.BooleanDelegateInvoke,
                InstanceFlags,
                out string error,
                out MethodInfo? invoke
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(error);
        }
        try
        {
            invoke!.Invoke(callback, new object[] { value });
            return NetherNativeActionResult.Started(action);
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(
                FormatInvocationException(action, ex)
            );
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome(
                action + "-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    /// <summary>
    /// Invokes only the current packaged Code-offer generated callbacks.  Unlike the legacy
    /// checkpoint helper below, this resolver understands BepInEx sanitization and exact
    /// ObfuscatedName contracts, so cpp2il's raw <c>&lt;&gt;c</c>/<c>CancellationToken</c> names
    /// cannot accidentally select a similarly-shaped wrong native method.
    /// </summary>
    private static NetherNativeActionResult TryInvokeVersionedGeneratedCallback(
        object controller,
        NetherCodePopupInteropMethodBinding binding,
        object?[] arguments,
        string action
    )
    {
        if (!NetherCodePopupInteropResolver.TryResolveGeneratedCallback(
                controller.GetType(),
                binding,
                out string error,
                out object? singleton,
                out MethodInfo? method
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(error);
        }

        try
        {
            object?[] invokeArguments = (object?[])arguments.Clone();
            ParameterInfo[] parameters = method!.GetParameters();
            if (parameters.Length != invokeArguments.Length)
                return NetherNativeActionResult.BindingUnavailable("binding-unavailable:" + action + ":argument-count");
            for (int index = 0; index < invokeArguments.Length; index++)
            {
                if (invokeArguments[index] == null)
                    invokeArguments[index] = CreateDefaultValue(parameters[index].ParameterType);
            }
            method.Invoke(singleton, invokeArguments);
            return NetherNativeActionResult.Started("native-" + action);
        }
        catch (TargetInvocationException ex)
        {
            return NetherNativeActionResult.UnknownOutcome(FormatInvocationException(action, ex));
        }
        catch (Exception ex)
        {
            return NetherNativeActionResult.UnknownOutcome(
                "native-" + action + "-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    private static bool TryResolveExactMethod(
        Type type,
        NetherNativeMethodDescriptor expected,
        BindingFlags flags,
        out string error,
        out MethodInfo? method
    ) => NetherLifecycleInteropBindings.TryResolveExactMethod(type, expected, flags, out error, out method);

    private static MethodInfo? TryResolveExactMethod(
        Type type,
        NetherNativeMethodDescriptor expected,
        BindingFlags flags,
        out string error
    ) => TryResolveExactMethod(type, expected, flags, out error, out MethodInfo? method) ? method : null;

    private static string TypeName(Type type) => type.FullName ?? type.Name;

    private static Type? ResolveLoadedType(string typeName) =>
        NetherLifecycleInteropBindings.ResolveType(AppDomain.CurrentDomain.GetAssemblies(), typeName);

    internal static bool ShouldConstructDefaultValue(Type type)
    {
        if (type.IsValueType)
            return true;
        for (Type? current = type.BaseType; current != null; current = current.BaseType)
        {
            if (string.Equals(current.FullName, "Il2CppSystem.ValueType", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static object? CreateDefaultValue(Type type) =>
        ShouldConstructDefaultValue(type) ? Activator.CreateInstance(type) : null;

    private static string FormatInvocationException(string action, TargetInvocationException exception)
    {
        Exception detail = exception.InnerException ?? exception;
        return "native-" + action + "-exception:" + detail.GetType().Name + ":" + detail.Message;
    }

    private static bool TryMapCurrentFloor(
        object model,
        NetherData data,
        IReadOnlyList<NetherFloorNode> floors,
        out long currentFloorId,
        out long currentNodeId,
        out int floorLevel,
        out int floorIndex,
        out string error
    )
    {
        currentFloorId = 0;
        currentNodeId = 0;
        floorLevel = 0;
        floorIndex = 0;
        if (TryReadMember(model, "CurrentFloorModel", out object? current) && current != null
            && TryReadInt(current, "MNetherMapFloorId", out currentFloorId)
            && TryReadInt32(current, "FloorLevel", out floorLevel)
            && TryReadApiFloorIndex(current, out floorIndex))
        {
            return TryResolveCurrentRuntimeNode(
                floors,
                currentFloorId,
                floorLevel,
                floorIndex,
                out currentNodeId,
                out error
            );
        }

        // Sleep/Clear can be observed after the map presentation has torn down.  NetherData is
        // still the server-owned fallback; it is not a locally incremented projection.
        currentFloorId = data.MNetherMapFloorId;
        floorLevel = data.FloorLevel;
        floorIndex = data.FloorIndex;
        if (currentFloorId > 0 && floorLevel >= 0 && floorIndex >= 0)
        {
            return TryResolveCurrentRuntimeNode(
                floors,
                currentFloorId,
                floorLevel,
                floorIndex,
                out currentNodeId,
                out error
            );
        }

        error = "missing-current-floor";
        return false;
    }

    private static bool TryResolveCurrentRuntimeNode(
        IReadOnlyList<NetherFloorNode> floors,
        long currentFloorMasterId,
        int floorLevel,
        int apiFloorIndex,
        out long currentNodeId,
        out string error
    )
    {
        var accepted = new HashSet<long>();
        if (!NetherRuntimeFloorModelValidator.TryCreateNodeId(
                currentFloorMasterId,
                floorLevel,
                uiFloorIndex: 0,
                apiFloorIndex,
                accepted,
                out currentNodeId,
                out error
            ))
        {
            return false;
        }

        long resolvedNodeId = currentNodeId;
        NetherFloorNode? match = floors?.FirstOrDefault(node => node != null && node.NodeId == resolvedNodeId);
        if (match == null)
        {
            error = "current-runtime-node-not-in-map:node=" + currentNodeId
                + ":master=" + currentFloorMasterId
                + ":level=" + floorLevel
                + ":api-index=" + apiFloorIndex;
            currentNodeId = 0;
            return false;
        }
        if (match.FloorId != currentFloorMasterId)
        {
            error = "current-runtime-node-master-mismatch:node=" + currentNodeId
                + ":snapshot-master=" + currentFloorMasterId
                + ":map-master=" + match.FloorId;
            currentNodeId = 0;
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static bool TryReadApiFloorIndex(object floor, out int apiFloorIndex) =>
        TryReadInt32(floor, "ApiFloorIndex", out apiFloorIndex)
        || TryReadInt32(floor, "FloorPosition", out apiFloorIndex);

    private static bool TryReadRuntimeFloorNodeIdentity(
        object floor,
        out long runtimeNodeId,
        out string error
    )
    {
        runtimeNodeId = 0;
        if (!TryReadInt(floor, "MNetherMapFloorId", out long masterFloorId)
            || !TryReadInt32(floor, "FloorLevel", out int floorLevel)
            || !TryReadInt32(floor, "FloorIndex", out int uiFloorIndex)
            || !TryReadApiFloorIndex(floor, out int apiFloorIndex))
        {
            error = "missing-runtime-floor-node-identity";
            return false;
        }

        return NetherRuntimeFloorModelValidator.TryCreateNodeId(
            masterFloorId,
            floorLevel,
            uiFloorIndex,
            apiFloorIndex,
            new HashSet<long>(),
            out runtimeNodeId,
            out error
        );
    }

    private static bool TryMapFloors(
        object model,
        out IReadOnlyList<NetherFloorNode>? floors,
        out string error
    )
    {
        floors = null;
        if (!TryReadMember(model, "MapModel", out object? mapModel) || mapModel == null
            || !TryReadMember(mapModel, "FloorModelListPerFloorLevel", out object? perLevel) || perLevel == null)
        {
            error = "missing-map-floor-model-list";
            return false;
        }

        var rawFloors = new List<NetherRuntimeFloorRaw>();
        foreach (object list in EnumerateDictionaryValues(perLevel))
        {
            foreach (object floor in Enumerate(list))
            {
                if (!TryReadInt(floor, "MNetherMapFloorId", out long id)
                    || !TryReadInt32(floor, "FloorLevel", out int level)
                    || !TryReadInt32(floor, "FloorIndex", out int index)
                    || !TryReadApiFloorIndex(floor, out int apiIndex)
                    || !TryReadInt32(floor, "FloorType", out int type)
                    || !TryReadBoolean(floor, "IsSecretFloor", out bool hidden)
                    || !TryReadBoolean(floor, "IsUnlocked", out bool unlocked))
                {
                    error = "missing-floor-model-member";
                    return false;
                }
                var previous = new List<long>();
                if (!TryReadMember(floor, "MNetherMapFloorPrevIds", out object? previousIds) || previousIds == null)
                {
                    error = "missing-floor-prev-ids:" + id;
                    return false;
                }
                foreach (object rawId in Enumerate(previousIds))
                {
                    if (!TryConvertInt64(rawId, out long previousId) || previousId <= 0)
                    {
                        error = "invalid-floor-prev-id:" + id;
                        return false;
                    }
                    previous.Add(previousId);
                }

                rawFloors.Add(new NetherRuntimeFloorRaw(id, level, index, apiIndex, ToFloorNodeType(type))
                {
                    IsHidden = hidden,
                    IsUnlocked = unlocked,
                    PreviousMasterFloorIds = previous,
                    RewardTier = 0,
                    OptionalCombatCount = type is (int)NetherFloorNodeType.Battle or (int)NetherFloorNodeType.MiniBoss ? 1 : 0,
                });
            }
        }

        if (!NetherRuntimeFloorGraphMapper.TryMap(rawFloors, out IReadOnlyList<NetherFloorNode> mapped, out error))
            return false;
        floors = mapped;
        return true;
    }

    private static bool TryMapStrategyParty(
        object model,
        out IReadOnlyList<NetherStrategyPartyMember>? members,
        out string error
    )
    {
        if (!TryReadMember(model, "PartyModel", out object? party)
            || party is not Project.Nether.NetherPartyModel nativeParty)
        {
            members = null;
            error = "missing-strategy-party-model";
            return false;
        }
        return TryMapStrategyPartyModel(nativeParty, out members, out error);
    }

    /// <summary>
    /// Maps the same live native party relationship from either FloorSelection.NetherModel or the
    /// result-owned AbyssCodeSelect popup. Callers prove the owner lifetime separately.
    /// </summary>
    private static bool TryMapStrategyPartyModel(
        Project.Nether.NetherPartyModel nativeParty,
        out IReadOnlyList<NetherStrategyPartyMember>? members,
        out string error
    )
    {
        Project.Ingame.BuffTypeStrategies? buffStrategyStore =
            NetherNativeMechanicProductionCapture.TryCreateStrategyStore(
                out string buffStrategyError
            );
        if (TryMapStrategyPartyModelDeep(
                nativeParty,
                buffStrategyStore,
                buffStrategyError,
                out members,
                out error
            ))
            return true;

        string deepError = error;
        if (TryMapStrategyPartyModelShallow(
                nativeParty,
                deepError,
                buffStrategyStore,
                buffStrategyError,
                out members,
                out string shallowError
            ))
        {
            error = string.Empty;
            return true;
        }

        members = null;
        error = "strategy-party-deep-and-shallow-unavailable:"
            + deepError + ";" + shallowError;
        return false;
    }

    private static bool TryMapStrategyPartyModelDeep(
        Project.Nether.NetherPartyModel nativeParty,
        Project.Ingame.BuffTypeStrategies? buffStrategyStore,
        string buffStrategyError,
        out IReadOnlyList<NetherStrategyPartyMember>? members,
        out string error
    )
    {
        members = null;
        if (nativeParty == null || nativeParty.CharacterModels == null)
        {
            error = "missing-strategy-party-model";
            return false;
        }
        object rawCharacters = nativeParty.CharacterModels;
        Il2CppSystem.Collections.Generic.Dictionary<int, Project.Common.CharacterParameters>?
            effectiveByPartyIndex;
        try
        {
            // Fresh Project.dll 53806a5b...1300: this calculator folds the exact character,
            // equipment, general-ability and support relationships used by the native party model.
            effectiveByPartyIndex =
                Project.Nether.NetherPartyCharacterParametersCalculator.CalculateUnitParametersMap(
                    nativeParty.CharacterModels
                );
        }
        catch (Exception ex)
        {
            error = "strategy-effective-parameter-calculator:"
                + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
        if (effectiveByPartyIndex == null)
        {
            error = "strategy-effective-parameter-map-unavailable";
            return false;
        }
        bool parameterCalculationsMapped = NetherNativePartyParameterEvidenceCapture.TryCapture(
            nativeParty,
            out IReadOnlyDictionary<int, IReadOnlyList<
                NetherStrategyParameterCalculationEvidence>> parameterCalculationsByPartyIndex,
            out string parameterCalculationsError
        );

        string[] parameterMembers =
        {
            "BasicParameters",
            "BondParameters",
            "BuildingMultiplicationParameters",
            "CharacterAbilityAdditionParameters",
            "CharacterAbilityMultiplicationParameters",
            "EquipmentAbilityAdditionParameters",
            "EquipmentAbilityMultiplicationParameters",
            "WeaponBasicParameters",
            "ArmorBasicParameters",
            "AccessoryBasicParameters",
        };
        if (!NetherRuntimeEnumerableReader.TryRead(
                rawCharacters,
                out List<object> characters,
                out string characterEnumerationError
            ))
        {
            error = "strategy-party-characters-enumeration:" + characterEnumerationError;
            return false;
        }

        var mapped = new List<NetherStrategyPartyMember>();
        foreach (object character in characters)
        {
            if (!TryReadInt(character, "MCharacterId", out long characterId)
                || !TryReadInt32(character, "PartyIndex", out int partyIndex)
                || !TryReadInt32(character, "PartyPosition", out int partyPosition)
                || !TryReadInt32(character, "ElementType", out int elementType)
                || !TryReadInt32(character, "ManaType", out int manaType)
                || !TryReadDouble(character, "HpRatio", out double hpRatio)
                || !TryReadBoolean(character, "IsAlive", out bool isAlive)
                || !TryReadInt32(character, "Level", out int level)
                || !TryReadInt32(character, "LimitBreakCount", out int limitBreakCount))
            {
                error = "missing-strategy-party-member";
                return false;
            }
            if (characterId <= 0
                || partyIndex < 0
                || !NetherHpRatioPermilleQuantizer.TryQuantize(hpRatio, out int hpPermille))
            {
                error = "invalid-strategy-party-member:" + characterId;
                return false;
            }
            NetherPartyPosition typedPartyPosition = partyPosition switch
            {
                (int)Project.PartyPositionType.Forward => NetherPartyPosition.Forward,
                (int)Project.PartyPositionType.Back => NetherPartyPosition.Back,
                (int)Project.PartyPositionType.Assist => NetherPartyPosition.Assist,
                _ => NetherPartyPosition.Unknown,
            };
            NetherCrestIdentity typedCrest = manaType switch
            {
                (int)Project.Master.ManaType.General => NetherCrestIdentity.General,
                (int)Project.Master.ManaType.Passion => NetherCrestIdentity.Passion,
                (int)Project.Master.ManaType.Impact => NetherCrestIdentity.Impact,
                _ => NetherCrestIdentity.Unknown,
            };
            if (typedPartyPosition == NetherPartyPosition.Unknown
                || typedCrest == NetherCrestIdentity.Unknown)
            {
                error = "unsupported-strategy-party-enum:"
                    + characterId + ":" + partyPosition + ":" + manaType;
                return false;
            }
            if (!effectiveByPartyIndex.TryGetValue(
                    partyIndex,
                    out Project.Common.CharacterParameters? effectiveParameters
                )
                || effectiveParameters?.Table == null)
            {
                error = "strategy-effective-parameters-unavailable:" + characterId;
                return false;
            }
            IReadOnlyList<NetherStrategyParameterCalculationEvidence>? memberParameterCalculations =
                null;
            if (parameterCalculationsMapped
                && !parameterCalculationsByPartyIndex.TryGetValue(
                    partyIndex,
                    out memberParameterCalculations
                ))
            {
                error = "strategy-parameter-calculation-member-unavailable:" + characterId;
                return false;
            }
            var typedEffectiveParameters = new List<NetherStrategyEffectiveParameter>();
            foreach (Project.Master.ParameterType parameterType in
                     Project.Common.CharacterParameters.ParameterTypes)
            {
                NetherCharacterParameterKind kind = MapCharacterParameterKind(parameterType);
                if (kind == NetherCharacterParameterKind.None)
                    continue;
                if (!effectiveParameters.Table.TryGetValue(parameterType, out int value)
                    || value < 0)
                {
                    error = "strategy-effective-parameter-unavailable:"
                        + characterId + ":" + (int)parameterType;
                    return false;
                }
                typedEffectiveParameters.Add(new NetherStrategyEffectiveParameter(kind, value));
            }
            if (typedEffectiveParameters.Count == 0)
            {
                error = "strategy-effective-parameter-set-empty:" + characterId;
                return false;
            }

            var parameters = new List<NetherStrategyNamedValue>();
            foreach (string parameterMember in parameterMembers)
            {
                if (!TryReadMember(character, parameterMember, out object? parameterSet)
                    || parameterSet == null
                    || !TryReadMember(parameterSet, "Table", out object? table)
                    || table == null)
                {
                    error = "missing-strategy-character-parameters:"
                        + characterId
                        + ":"
                        + parameterMember;
                    return false;
                }
                if (!NetherRuntimeEnumerableReader.TryRead(
                        table,
                        out List<object> parameterEntries,
                        out string parameterEnumerationError
                    ))
                {
                    error = "strategy-character-parameter-table-enumeration:"
                        + characterId
                        + ":"
                        + parameterMember
                        + ":"
                        + parameterEnumerationError;
                    return false;
                }
                foreach (object entry in parameterEntries)
                {
                    if (!TryReadMember(entry, "Key", out object? key)
                        || key == null
                        || !TryReadMember(entry, "Value", out object? rawValue)
                        || rawValue == null
                        || !TryConvertInt64(rawValue, out long value))
                    {
                        error = "invalid-strategy-character-parameter-table:"
                            + characterId
                            + ":"
                            + parameterMember;
                        return false;
                    }
                    parameters.Add(new NetherStrategyNamedValue(
                        parameterMember + "." + key,
                        value
                    ));
                }
            }

            bool abilityMechanicsKnown = TryMapStrategyPartyAbilityEffects(
                character,
                buffStrategyStore,
                buffStrategyError,
                out IReadOnlyList<NetherStrategyAbilityEffect> characterEffects,
                out IReadOnlyList<NetherStrategyAbilityEffect> equipmentEffects,
                out IReadOnlyList<NetherStrategyAbilityEffect> generalEffects,
                out string abilityMechanicsError
            );

            mapped.Add(new NetherStrategyPartyMember(
                characterId,
                partyIndex,
                typedPartyPosition,
                elementType,
                typedCrest,
                hpPermille,
                isAlive,
                level,
                limitBreakCount
            )
            {
                EffectiveParametersKnown = true,
                EffectiveParameters = typedEffectiveParameters,
                EffectiveParametersUnknownReason = string.Empty,
                ParameterCalculationsKnown = parameterCalculationsMapped,
                ParameterCalculations = parameterCalculationsMapped
                    ? memberParameterCalculations!
                    : Array.Empty<NetherStrategyParameterCalculationEvidence>(),
                ParameterCalculationsUnknownReason = parameterCalculationsMapped
                    ? string.Empty
                    : parameterCalculationsError,
                ContinuousAttackCountMaximumKnown = false,
                ContinuousAttackCountMaximumUnknownReason =
                    "code-offer-party-model-has-no-live-i-character-status",
                NativeParameters = parameters,
                CharacterAbilityEffects = characterEffects,
                EquipmentAbilityEffects = equipmentEffects,
                GeneralAbilityEffects = generalEffects,
                AbilityMechanicsKnown = abilityMechanicsKnown,
                AbilityMechanicsUnknownReason = abilityMechanicsKnown
                    ? string.Empty
                    : "party-ability-mechanics-unavailable:" + abilityMechanicsError,
            });
        }
        if (mapped.Count == 0)
        {
            error = "empty-strategy-party";
            return false;
        }
        members = mapped;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Preserves the exact identity fields owned directly by NetherPartyCharacterModel when the
    /// native deep parameter calculator is unavailable during the result popup lifetime. Consumers
    /// that need calculated parameters still see explicit component-local unknowns, while Scope and
    /// target matching can use the authoritative character, position, element, mana and life data.
    /// </summary>
    private static bool TryMapStrategyPartyModelShallow(
        Project.Nether.NetherPartyModel nativeParty,
        string deepError,
        Project.Ingame.BuffTypeStrategies? buffStrategyStore,
        string buffStrategyError,
        out IReadOnlyList<NetherStrategyPartyMember>? members,
        out string error
    )
    {
        members = null;
        if (nativeParty == null || nativeParty.CharacterModels == null)
        {
            error = "missing-strategy-party-model";
            return false;
        }
        if (!NetherRuntimeEnumerableReader.TryRead(
                nativeParty.CharacterModels,
                out List<object> characters,
                out string characterEnumerationError
            ))
        {
            error = "strategy-party-characters-enumeration:" + characterEnumerationError;
            return false;
        }

        string componentUnknown = "strategy-deep-party-evidence-unavailable:" + deepError;
        var mapped = new List<NetherStrategyPartyMember>();
        foreach (object character in characters)
        {
            if (!TryReadInt(character, "MCharacterId", out long characterId)
                || !TryReadInt32(character, "PartyIndex", out int partyIndex)
                || !TryReadInt32(character, "PartyPosition", out int partyPosition)
                || !TryReadInt32(character, "ElementType", out int elementType)
                || !TryReadInt32(character, "ManaType", out int manaType)
                || !TryReadDouble(character, "HpRatio", out double hpRatio)
                || !TryReadBoolean(character, "IsAlive", out bool isAlive)
                || !TryReadInt32(character, "Level", out int level)
                || !TryReadInt32(character, "LimitBreakCount", out int limitBreakCount))
            {
                error = "missing-strategy-party-member";
                return false;
            }
            if (characterId <= 0
                || partyIndex < 0
                || elementType < 0
                || level < 1
                || limitBreakCount < 0
                || !NetherHpRatioPermilleQuantizer.TryQuantize(hpRatio, out int hpPermille))
            {
                error = "invalid-strategy-party-member:" + characterId;
                return false;
            }
            NetherPartyPosition typedPartyPosition = partyPosition switch
            {
                (int)Project.PartyPositionType.Forward => NetherPartyPosition.Forward,
                (int)Project.PartyPositionType.Back => NetherPartyPosition.Back,
                (int)Project.PartyPositionType.Assist => NetherPartyPosition.Assist,
                _ => NetherPartyPosition.Unknown,
            };
            NetherCrestIdentity typedCrest = manaType switch
            {
                (int)Project.Master.ManaType.General => NetherCrestIdentity.General,
                (int)Project.Master.ManaType.Passion => NetherCrestIdentity.Passion,
                (int)Project.Master.ManaType.Impact => NetherCrestIdentity.Impact,
                _ => NetherCrestIdentity.Unknown,
            };
            if (typedPartyPosition == NetherPartyPosition.Unknown
                || typedCrest == NetherCrestIdentity.Unknown)
            {
                error = "unsupported-strategy-party-enum:"
                    + characterId + ":" + partyPosition + ":" + manaType;
                return false;
            }

            bool abilityMechanicsKnown = TryMapStrategyPartyAbilityEffects(
                character,
                buffStrategyStore,
                buffStrategyError,
                out IReadOnlyList<NetherStrategyAbilityEffect> characterEffects,
                out IReadOnlyList<NetherStrategyAbilityEffect> equipmentEffects,
                out IReadOnlyList<NetherStrategyAbilityEffect> generalEffects,
                out string abilityMechanicsError
            );

            mapped.Add(new NetherStrategyPartyMember(
                characterId,
                partyIndex,
                typedPartyPosition,
                elementType,
                typedCrest,
                hpPermille,
                isAlive,
                level,
                limitBreakCount
            )
            {
                EffectiveParametersKnown = false,
                EffectiveParameters = Array.Empty<NetherStrategyEffectiveParameter>(),
                EffectiveParametersUnknownReason = componentUnknown,
                ParameterCalculationsKnown = false,
                ParameterCalculations =
                    Array.Empty<NetherStrategyParameterCalculationEvidence>(),
                ParameterCalculationsUnknownReason = componentUnknown,
                ContinuousAttackCountMaximumKnown = false,
                ContinuousAttackCountMaximumUnknownReason =
                    "code-offer-party-model-has-no-live-i-character-status",
                NativeParameters = Array.Empty<NetherStrategyNamedValue>(),
                CharacterAbilityEffects = characterEffects,
                EquipmentAbilityEffects = equipmentEffects,
                GeneralAbilityEffects = generalEffects,
                AbilityMechanicsKnown = abilityMechanicsKnown,
                AbilityMechanicsUnknownReason = abilityMechanicsKnown
                    ? string.Empty
                    : "party-ability-mechanics-unavailable:" + abilityMechanicsError,
            });
        }
        if (mapped.Count == 0)
        {
            error = "empty-strategy-party";
            return false;
        }
        members = mapped;
        error = string.Empty;
        return true;
    }

    private static NetherCharacterParameterKind MapCharacterParameterKind(
        Project.Master.ParameterType parameterType
    ) => parameterType switch
    {
        Project.Master.ParameterType.Hp => NetherCharacterParameterKind.Hp,
        Project.Master.ParameterType.Attack => NetherCharacterParameterKind.Attack,
        Project.Master.ParameterType.Defence => NetherCharacterParameterKind.Defence,
        Project.Master.ParameterType.CriticalProb =>
            NetherCharacterParameterKind.CriticalProbability,
        Project.Master.ParameterType.CriticalDmgRate =>
            NetherCharacterParameterKind.CriticalDamageRate,
        Project.Master.ParameterType.AttackContinuousProb =>
            NetherCharacterParameterKind.ContinuousAttackProbability,
        Project.Master.ParameterType.AvoidProb => NetherCharacterParameterKind.AvoidProbability,
        Project.Master.ParameterType.ResistBurnt => NetherCharacterParameterKind.ResistBurnt,
        Project.Master.ParameterType.ResistFreeze => NetherCharacterParameterKind.ResistFreeze,
        Project.Master.ParameterType.ResistStone => NetherCharacterParameterKind.ResistStone,
        Project.Master.ParameterType.ResistParalyze => NetherCharacterParameterKind.ResistParalyze,
        Project.Master.ParameterType.ResistCharmed => NetherCharacterParameterKind.ResistCharmed,
        Project.Master.ParameterType.ResistLoss => NetherCharacterParameterKind.ResistLoss,
        Project.Master.ParameterType.ResistFire => NetherCharacterParameterKind.ResistFire,
        Project.Master.ParameterType.ResistWater => NetherCharacterParameterKind.ResistWater,
        Project.Master.ParameterType.ResistEarth => NetherCharacterParameterKind.ResistEarth,
        Project.Master.ParameterType.ResistLight => NetherCharacterParameterKind.ResistLight,
        Project.Master.ParameterType.ResistDark => NetherCharacterParameterKind.ResistDark,
        Project.Master.ParameterType.ResistArtifact => NetherCharacterParameterKind.ResistArtifact,
        Project.Master.ParameterType.ElementAdvantageCorrection =>
            NetherCharacterParameterKind.ElementAdvantageCorrection,
        Project.Master.ParameterType.SkillCharge => NetherCharacterParameterKind.SkillCharge,
        _ => NetherCharacterParameterKind.None,
    };

    private static bool TryMapStrategyPartyAbilityEffects(
        object character,
        Project.Ingame.BuffTypeStrategies? buffStrategyStore,
        string buffStrategyError,
        out IReadOnlyList<NetherStrategyAbilityEffect> characterEffects,
        out IReadOnlyList<NetherStrategyAbilityEffect> equipmentEffects,
        out IReadOnlyList<NetherStrategyAbilityEffect> generalEffects,
        out string error
    )
    {
        characterEffects = Array.Empty<NetherStrategyAbilityEffect>();
        equipmentEffects = Array.Empty<NetherStrategyAbilityEffect>();
        generalEffects = Array.Empty<NetherStrategyAbilityEffect>();
        if (!TryMapStrategyAbilityEffects(
                character,
                "CharacterAbilityEffectModels",
                buffStrategyStore,
                buffStrategyError,
                out IReadOnlyList<NetherStrategyAbilityEffect>? mappedCharacterEffects,
                out error
            )
            || !TryMapStrategyAbilityEffects(
                character,
                "EquipmentAbilityEffectModels",
                buffStrategyStore,
                buffStrategyError,
                out IReadOnlyList<NetherStrategyAbilityEffect>? mappedEquipmentEffects,
                out error
            )
            || !TryMapStrategyAbilityEffects(
                character,
                "GeneralAbilityEffectModels",
                buffStrategyStore,
                buffStrategyError,
                out IReadOnlyList<NetherStrategyAbilityEffect>? mappedGeneralEffects,
                out error
            ))
        {
            return false;
        }

        characterEffects = mappedCharacterEffects!;
        equipmentEffects = mappedEquipmentEffects!;
        generalEffects = mappedGeneralEffects!;
        error = string.Empty;
        return true;
    }

    private static bool TryMapStrategyAbilityEffects(
        object character,
        string memberName,
        Project.Ingame.BuffTypeStrategies? buffStrategyStore,
        string buffStrategyError,
        out IReadOnlyList<NetherStrategyAbilityEffect>? effects,
        out string error
    )
    {
        effects = null;
        if (!TryReadMember(character, memberName, out object? rawEffects) || rawEffects == null)
        {
            error = "missing-strategy-ability-effects:" + memberName;
            return false;
        }
        if (!NetherRuntimeEnumerableReader.TryRead(
                rawEffects,
                out List<object> abilityEffects,
                out string enumerationError
            ))
        {
            error = "strategy-ability-effects-enumeration:"
                + memberName
                + ":"
                + enumerationError;
            return false;
        }

        var mapped = new List<NetherStrategyAbilityEffect>();
        foreach (object model in abilityEffects)
        {
            if (!TryReadMember(model, "Effect", out object? effect) || effect == null
                || effect is not Project.IAbilityEffectData nativeAbility
                || !TryReadInt(effect, "ID", out long effectId)
                || !TryReadInt32(model, "Level", out int level)
                || !TryReadInt32(model, "AwakeningLevel", out int awakeningLevel)
                || !TryReadInt32(model, "Type", out int abilityType)
                || !TryReadInt32(model, "Value", out int value)
                || effectId <= 0)
            {
                error = "invalid-strategy-ability-effect:" + memberName;
                return false;
            }
            mapped.Add(new NetherStrategyAbilityEffect(effectId, level, abilityType, value)
            {
                AwakeningLevel = awakeningLevel,
                Mechanic = NetherNativeMechanicProductionCapture.CapturePartyAbility(
                    nativeAbility,
                    level,
                    awakeningLevel,
                    effectId,
                    buffStrategyStore,
                    buffStrategyError
                ),
            });
        }
        effects = mapped;
        error = string.Empty;
        return true;
    }

    private static bool TryMapStrategyCodes(
        NetherSnapshot snapshot,
        MasterDataStore masterDataStore,
        out NetherStrategyOwnedCodeEvidence? evidence,
        out string error
    )
    {
        evidence = null;
        MNetherCodeCategorySkills[]? rows = masterDataStore.GetCache<MNetherCodeCategorySkills>();
        if (rows == null)
        {
            error = "missing-m-nether-code-category-skills-cache";
            return false;
        }
        var skills = new List<NetherStrategyCategorySkill>();
        foreach (MNetherCodeCategorySkills row in rows)
        {
            if (row == null || row.m_nether_id != snapshot.NetherId)
                continue;
            int rawFamily = checked((int)row.category);
            NetherCodeFamily family = Enum.IsDefined(typeof(NetherCodeFamily), rawFamily)
                ? (NetherCodeFamily)rawFamily
                : NetherCodeFamily.Unknown;
            skills.Add(new NetherStrategyCategorySkill(
                row.id,
                checked((int)row.counter),
                family,
                checked((int)row.effect_type),
                row.effect_parameter_1,
                row.effect_parameter_2,
                row.effect_parameter_3
            ));
        }
        evidence = new NetherStrategyOwnedCodeEvidence(
            snapshot.Codes,
            snapshot.CodeCapacity,
            snapshot.CodeReloadCount
        )
        {
            CategorySkills = skills,
        };
        error = string.Empty;
        return true;
    }

    private static bool TryMapStrategyResearch(
        NetherPointData pointData,
        IReadOnlyList<NetherCodeState> codes,
        out IReadOnlyList<NetherStrategyResearchFamilyState>? research,
        out string error
    )
    {
        research = null;
        if (codes == null)
        {
            error = "missing-strategy-research-owned-codes";
            return false;
        }
        int Count(NetherCodeFamily family) => codes
            .Where(code => code != null && code.PossessionAmount > 0 && code.Family == family)
            .Select(code => code.CodeId)
            .Distinct()
            .Count();
        const string ProjectionReason =
            "normal-result-nether-code-points-not-server-authoritative-before-settlement";
        research = new[]
        {
            new NetherStrategyResearchFamilyState(
                NetherCodeFamily.Rush,
                pointData.SphereSkillPoint,
                0,
                pointData.SpherePointRatio
            )
            {
                SettlementAcquiredCodeCount = Count(NetherCodeFamily.Rush),
                IsProjectedNormalSettlementKnown = false,
                ProjectionUnknownReason = ProjectionReason,
            },
            new NetherStrategyResearchFamilyState(
                NetherCodeFamily.Impact,
                pointData.SphereAttackPoint,
                0,
                pointData.SpherePointRatio
            )
            {
                SettlementAcquiredCodeCount = Count(NetherCodeFamily.Impact),
                IsProjectedNormalSettlementKnown = false,
                ProjectionUnknownReason = ProjectionReason,
            },
            new NetherStrategyResearchFamilyState(
                NetherCodeFamily.Safe,
                pointData.SphereErosionResistPoint,
                0,
                pointData.SpherePointRatio
            )
            {
                SettlementAcquiredCodeCount = Count(NetherCodeFamily.Safe),
                IsProjectedNormalSettlementKnown = false,
                ProjectionUnknownReason = ProjectionReason,
            },
            new NetherStrategyResearchFamilyState(
                NetherCodeFamily.Risk,
                pointData.SphereErosionUpPoint,
                0,
                pointData.SpherePointRatio
            )
            {
                SettlementAcquiredCodeCount = Count(NetherCodeFamily.Risk),
                IsProjectedNormalSettlementKnown = false,
                ProjectionUnknownReason = ProjectionReason,
            },
        };
        error = string.Empty;
        return true;
    }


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

    private static bool TryMapCharacters(
        object model,
        out IReadOnlyList<NetherCharacterState>? characters,
        out string error
    )
    {
        characters = null;
        if (!TryReadMember(model, "PartyModel", out object? party) || party == null
            || !TryReadMember(party, "CharacterModels", out object? rawCharacters) || rawCharacters == null)
        {
            error = "missing-nether-party-model";
            return false;
        }

        var mapped = new List<NetherCharacterState>();
        foreach (object character in Enumerate(rawCharacters))
        {
            if (!TryReadInt(character, "MCharacterId", out long characterId)
                || !TryReadDouble(character, "HpRatio", out double ratio)
                || !TryReadBoolean(character, "IsAlive", out bool active))
            {
                error = "missing-nether-character-member";
                return false;
            }
            if (characterId <= 0
                || !NetherHpRatioPermilleQuantizer.TryQuantize(ratio, out int hpPermille))
            {
                error = "invalid-nether-character-state:" + characterId;
                return false;
            }
            mapped.Add(new NetherCharacterState(characterId, hpPermille, active));
        }

        if (mapped.Count == 0)
        {
            error = "empty-nether-party";
            return false;
        }
        characters = mapped;
        error = string.Empty;
        return true;
    }

    private static T[]? TryGetOptionalMasterCache<T>(MasterDataStore? masterDataStore)
        where T : Il2CppObjectBase
    {
        if (masterDataStore == null)
            return null;
        try
        {
            var caches = masterDataStore._caches;
            if (caches == null || !caches.ContainsKey(Il2CppInterop.Runtime.Il2CppType.Of<T>()))
                return null;
            return masterDataStore.GetCache<T>();
        }
        catch (Il2CppInterop.Runtime.Il2CppException)
        {
            return null;
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
    }

    private static bool TryLoadMasterRows(
        MasterDataStore masterDataStore,
        long mapId,
        out MasterRows? rows,
        out string error
    )
    {
        rows = null;
        MNetherMaps[]? maps = masterDataStore.GetCache<MNetherMaps>();
        MNetherMapFloors[]? floors = masterDataStore.GetCache<MNetherMapFloors>();
        MNetherCodes[]? codes = masterDataStore.GetCache<MNetherCodes>();
        MItems[]? items = masterDataStore.GetCache<MItems>();
        if (maps == null || floors == null || codes == null || items == null)
        {
            error = "missing-nether-master-cache";
            return false;
        }
        NetherRunBoundaryMasterMapResult runBoundary = NetherRunBoundaryMasterMapper.Map(
            mapId,
            maps.Select(row => row == null
                ? new NetherRunBoundaryMapMasterRow(0, 0, 0)
                : new NetherRunBoundaryMapMasterRow(
                    row.id,
                    row.m_nether_id,
                    row.max_floor_num
                )).ToArray(),
            floors.Select(row => row == null
                ? new NetherRunBoundaryFloorMasterRow(0, 0, 0, 0, 0)
                : new NetherRunBoundaryFloorMasterRow(
                    row.id,
                    row.m_nether_map_id,
                    row.min_order,
                    row.max_order,
                    row.type
                )).ToArray()
        );
        if (!runBoundary.IsMapped)
        {
            error = "run-boundary-master:" + runBoundary.Detail;
            return false;
        }

        var codeById = new Dictionary<long, MNetherCodes>();
        foreach (MNetherCodes row in codes)
        {
            if (row != null && row.id > 0)
                codeById[row.id] = row;
        }
        var itemById = new Dictionary<long, MItems>();
        foreach (MItems row in items)
        {
            if (row != null && row.id > 0)
                itemById[row.id] = row;
        }
        if (codeById.Count == 0 || itemById.Count == 0)
        {
            error = "empty-nether-master-cache";
            return false;
        }
        Il2CppArrayBase<MNetherCodeLevelEffects>? levelEffectRows =
            masterDataStore.GetCache<MNetherCodeLevelEffects>();
        IntPtr levelEffectRowsPointer = levelEffectRows?.Pointer ?? IntPtr.Zero;
        int levelEffectRowsCount = levelEffectRows?.Count ?? 0;
        BuildLevelEffectsIndex(
            levelEffectRows,
            out Dictionary<(long CodeId, int Level), MNetherCodeLevelEffects> levelEffectsByKey,
            out HashSet<long> codeIdsWithLevelEffects
        );

        rows = new MasterRows(
            runBoundary,
            codeById,
            itemById,
            levelEffectRowsPointer,
            levelEffectRowsCount,
            levelEffectsByKey,
            codeIdsWithLevelEffects
        );
        error = string.Empty;
        return true;
    }

    private static NetherRunKind ToRunKind(NetherType netherType) => netherType switch
    {
        NetherType.Nether1 => NetherRunKind.Nether1,
        NetherType.Nether2 => NetherRunKind.Nether2,
        _ => NetherRunKind.Unknown,
    };

    private static void BuildLevelEffectsIndex(
        Il2CppArrayBase<MNetherCodeLevelEffects>? rows,
        out Dictionary<(long CodeId, int Level), MNetherCodeLevelEffects> byKey,
        out HashSet<long> codeIdsWithLevelEffects
    )
    {
        byKey = new Dictionary<(long CodeId, int Level), MNetherCodeLevelEffects>();
        codeIdsWithLevelEffects = new HashSet<long>();
        if (rows == null)
            return;
        foreach (MNetherCodeLevelEffects row in rows)
        {
            if (row == null || row.m_nether_code_id <= 0 || row.level <= 0)
                continue;
            byKey[(row.m_nether_code_id, row.level)] = row;
            codeIdsWithLevelEffects.Add(row.m_nether_code_id);
        }
    }

    private static int InvokeNativeGetNetherCodeMaxLevel(long codeId) =>
        Project.Nether.NetherUtility.GetNetherCodeMaxLevel(codeId);

    private bool TryResolveNativeCodeMaxLevel(
        IntPtr levelEffectRowsPointer,
        int levelEffectRowsCount,
        IReadOnlySet<long> codeIdsWithLevelEffects,
        long codeId,
        out int maxLevel,
        out string error
    )
    {
        bool hasLevelEffectRows = codeIdsWithLevelEffects.Contains(codeId);
        if (!hasLevelEffectRows)
        {
            return NetherCodeRuntimeSemanticMapper.TryResolveMaxLevel(
                codeId,
                hasLevelEffectRows: false,
                nativeGetMaxLevel: null,
                out maxLevel,
                out error
            );
        }

        lock (_gate)
        {
            if (levelEffectRowsPointer != IntPtr.Zero
                && _cachedNativeCodeMaxLevelRowsPointer == levelEffectRowsPointer
                && _cachedNativeCodeMaxLevelRowsCount == levelEffectRowsCount
                && _cachedNativeCodeMaxLevels.TryGetValue(codeId, out int cached))
            {
                maxLevel = cached;
                error = string.Empty;
                return true;
            }
        }

        if (!NetherCodeRuntimeSemanticMapper.TryResolveMaxLevel(
                codeId,
                hasLevelEffectRows: true,
                InvokeNativeGetNetherCodeMaxLevel,
                out maxLevel,
                out error
            ))
        {
            return false;
        }

        if (levelEffectRowsPointer != IntPtr.Zero)
        {
            lock (_gate)
            {
                if (_cachedNativeCodeMaxLevelRowsPointer != levelEffectRowsPointer
                    || _cachedNativeCodeMaxLevelRowsCount != levelEffectRowsCount)
                {
                    _cachedNativeCodeMaxLevels.Clear();
                    _cachedNativeCodeMaxLevelRowsPointer = levelEffectRowsPointer;
                    _cachedNativeCodeMaxLevelRowsCount = levelEffectRowsCount;
                }
                _cachedNativeCodeMaxLevels[codeId] = maxLevel;
            }
        }
        return true;
    }

    private const int DifficultyTypeErosionPoint = 5;

    private static void ResolveDifficultyMetadata(
        MasterDataStore masterDataStore,
        long mapId,
        int activeDifficultyLevel,
        out IReadOnlyList<int> availableDifficultyLevels,
        out int difficultyErosionBonus
    )
    {
        availableDifficultyLevels = Array.Empty<int>();
        difficultyErosionBonus = 0;
        MNetherMapDifficulties[]? rows = masterDataStore.GetCache<MNetherMapDifficulties>();
        if (rows == null || mapId <= 0)
            return;

        var levels = new SortedSet<int>();
        int erosionBonus = 0;
        foreach (MNetherMapDifficulties row in rows)
        {
            if (row == null || row.m_nether_map_id != mapId || row.difficulty <= 0)
                continue;
            levels.Add(row.difficulty);
            // Unknown difficulty row types (e.g. 6) are ignored safely.
            if (row.difficulty == activeDifficultyLevel
                && row.type == DifficultyTypeErosionPoint
                && row.parameter_1 > 0)
            {
                erosionBonus += row.parameter_1;
            }
        }
        availableDifficultyLevels = levels.ToArray();
        difficultyErosionBonus = erosionBonus;
    }

    private static void ResolveCodeLevelEffect(
        MNetherCodes master,
        IReadOnlyDictionary<(long CodeId, int Level), MNetherCodeLevelEffects> levelEffectsByKey,
        int targetLevel,
        out int effectType,
        out long effectParameter1,
        out long effectParameter2,
        out long effectParameter3,
        out int power
    )
    {
        if (levelEffectsByKey.TryGetValue((master.id, targetLevel), out MNetherCodeLevelEffects? levelRow))
        {
            effectType = levelRow.effect_type;
            effectParameter1 = levelRow.effect_parameter_1;
            effectParameter2 = levelRow.effect_parameter_2;
            effectParameter3 = levelRow.effect_parameter_3;
            power = levelRow.power;
            return;
        }
        effectType = master.effect_type;
        effectParameter1 = master.effect_parameter_1;
        effectParameter2 = master.effect_parameter_2;
        effectParameter3 = master.effect_parameter_3;
        power = master.power;
    }

    /// <summary>
    /// Derives an optional post-Continue prediction from server-authoritative current floor data
    /// plus the packaged master link <c>m_nether_map_floor_id_next</c>.  The native Continue API
    /// does not submit either ID, so an absent/broken local link yields null and the destination
    /// is instead proven from the server response after the exact native parent completes.
    /// </summary>
    private static NetherContinuationTarget? TryMapContinuationTarget(
        MasterDataStore masterDataStore,
        NetherData data,
        long currentFloorId
    )
    {
        if (masterDataStore == null
            || data == null
            || currentFloorId <= 0
            || data.FloorLevel <= 0)
            return null;

        try
        {
            MNetherMapFloors[]? floors = masterDataStore.GetCache<MNetherMapFloors>();
            if (floors == null || floors.Length == 0)
                return null;

            MNetherMapFloors? current = floors.FirstOrDefault(row => row != null && row.id == currentFloorId);
            if (current == null || current.m_nether_map_floor_id_next <= 0)
                return null;

            MNetherMapFloors? next = floors.FirstOrDefault(row =>
                row != null && row.id == current.m_nether_map_floor_id_next
            );
            if (next == null || next.id <= 0 || next.m_nether_map_id <= 0)
                return null;

            return new NetherContinuationTarget(
                next.m_nether_map_id,
                next.id,
                data.FloorLevel
            );
        }
        catch
        {
            // A missing local prediction is not an inferred destination.  The snapshot carries
            // null and post-Continue reconciliation requires a new positive server identity.
            return null;
        }
    }

    private bool TryMapCodes(
        NetherDataStore dataStore,
        NetherType netherType,
        MasterRows rows,
        out IReadOnlyList<NetherCodeState>? codes,
        out string error
    )
    {
        codes = null;
        var mapped = new List<NetherCodeState>();
        object? possessionCodes = dataStore.GetPossessionNetherCodeDataEnumerable(netherType);
        if (!NetherRuntimeEnumerableReader.TryRead(
                possessionCodes,
                out List<object> rawPossessionCodes,
                out string enumerationError
            ))
        {
            error = "invalid-possession-nether-code-collection:" + enumerationError;
            return false;
        }
        foreach (object rawCode in rawPossessionCodes)
        {
            if (rawCode is not NetherCodeData code)
            {
                error = "invalid-possession-nether-code-type";
                return false;
            }
            if (code == null || code.MNetherCodeId <= 0 || code.Amount < 0)
            {
                error = "invalid-possession-nether-code";
                return false;
            }
            if (!rows.CodeById.TryGetValue(code.MNetherCodeId, out MNetherCodes? master))
            {
                error = "missing-m-nether-code:" + code.MNetherCodeId;
                return false;
            }
            int currentLevel = code.NetherCodeLevel > 0 ? code.NetherCodeLevel : Math.Max(1, code.Amount);
            if (!TryResolveNativeCodeMaxLevel(
                    rows.LevelEffectRowsPointer,
                    rows.LevelEffectRowsCount,
                    rows.CodeIdsWithLevelEffects,
                    master.id,
                    out int maxLevel,
                    out error
                ))
            {
                return false;
            }
            ResolveCodeLevelEffect(
                master,
                rows.LevelEffectsByKey,
                currentLevel,
                out int effectType,
                out long param1,
                out long param2,
                out long param3,
                out int power
            );
            mapped.Add(NetherCodeRuntimeSemanticMapper.MapState(
                master.id,
                master.category,
                effectType,
                param1,
                param2,
                param3,
                master.rarity,
                power,
                code.Amount,
                isHappening: master.type == 2,
                maxLevel: maxLevel
            ));
        }
        codes = mapped;
        error = string.Empty;
        return true;
    }

    private static bool TryMapAcquiredItems(
        NetherDataStore dataStore,
        NetherType netherType,
        MasterRows rows,
        out IReadOnlyList<NetherRewardItem>? items,
        out string error
    )
    {
        items = null;
        var mapped = new List<NetherRewardItem>();
        foreach (NetherItemData item in dataStore.GetOtherAcquiredItemDataList(netherType))
        {
            if (item == null || item.MItemId <= 0 || item.Amount <= 0)
            {
                error = "invalid-acquired-nether-item";
                return false;
            }
            if (!rows.ItemById.TryGetValue(item.MItemId, out MItems? master))
            {
                error = "missing-m-item:" + item.MItemId;
                return false;
            }
            if (!NetherEventNativeMapping.TryMapItemType(master.type, out int itemType))
            {
                error = "invalid-m-item-type:" + item.MItemId;
                return false;
            }
            mapped.Add(new NetherRewardItem(item.MItemId, item.Amount)
            {
                HasMasterData = true,
                // NetherItemData has no server-return-popup rarity.  It remains explicitly
                // unverified until the post-Continue ContentModel list is available.
                HasVerifiedDropRarity = false,
                ItemType = itemType,
                DropRarity = NetherRewardRarity.NoEffect,
                MasterRarity = master.rarity,
            });
        }
        items = mapped;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Maps precisely the data consumed by NetherReturnItemSelectionPopupController.InitializeViewAsync:
    /// live GetOtherAcquiredItemDataList entries plus MItems content type/rarity.  This is kept
    /// separate from the snapshot mapper because LockReward==0 must not require any item master.
    /// </summary>
    private static bool TryMapAuthoritativeReturnPreflightItems(
        NetherDataStore dataStore,
        NetherType netherType,
        MasterDataStore? masterDataStore,
        out IReadOnlyList<NetherCheckpointReturnPreflightItem>? items,
        out string error
    )
    {
        items = null;
        if (dataStore == null || masterDataStore == null)
        {
            error = "missing-return-preflight-store-or-master";
            return false;
        }

        MItems[]? masterItems = masterDataStore.GetCache<MItems>();
        if (masterItems == null || masterItems.Length == 0)
        {
            error = "missing-return-preflight-m-items-cache";
            return false;
        }
        var masterById = new Dictionary<long, MItems>();
        foreach (MItems master in masterItems)
        {
            if (master != null && master.id > 0)
                masterById[master.id] = master;
        }
        if (masterById.Count == 0)
        {
            error = "empty-return-preflight-m-items-cache";
            return false;
        }

        var mapped = new List<NetherCheckpointReturnPreflightItem>();
        foreach (NetherItemData item in dataStore.GetOtherAcquiredItemDataList(netherType))
        {
            if (item == null || item.MItemId <= 0 || item.Amount <= 0)
            {
                error = "invalid-return-preflight-acquired-item";
                return false;
            }
            if (!masterById.TryGetValue(item.MItemId, out MItems? master))
            {
                error = "missing-return-preflight-m-item:" + item.MItemId;
                return false;
            }
            if (!NetherEventNativeMapping.TryMapItemType(master.type, out int contentType)
                || master.rarity < 0)
            {
                error = "invalid-return-preflight-m-item:" + item.MItemId;
                return false;
            }

            mapped.Add(new NetherCheckpointReturnPreflightItem(item.MItemId, item.Amount)
            {
                HasMasterData = true,
                HasContentData = true,
                HasRarityData = true,
                ContentType = contentType,
                MasterRarity = master.rarity,
            });
        }

        items = mapped;
        error = string.Empty;
        return true;
    }

    private static NetherCheckpointReturnPreflightDecision ReturnPreflightPause(string detail) => new()
    {
        Kind = NetherCheckpointReturnPreflightKind.Pause,
        PauseReason = NetherPauseReason.UnknownMasterData,
        Detail = detail,
    };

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

    private static bool TryMapManagedTargetEffect(
        int rawType,
        long parameter,
        IReadOnlyDictionary<long, NetherRuntimeNativeBattle> battleByMapFloorId,
        IReadOnlySet<long> ambiguousBattleMapFloorIds,
        NetherStrategySemanticTierLookup semanticTiers,
        ICollection<NetherEffect> effects,
        out string detail
    )
    {
        if (!NetherEventNativeMapping.TryMapTargetType(
                rawType,
                parameter,
                out NetherEffectKind kind,
                out int mappedAmount,
                out detail
            ))
        {
            return false;
        }
        if (rawType == 0)
            return true;

        if (NetherEventNativeMapping.IsBattleTargetKind(kind))
        {
            if (parameter == 0)
            {
                effects.Add(new NetherEffect(kind, 0) { IsOptionalBattle = true });
                return true;
            }
            if (ambiguousBattleMapFloorIds.Contains(parameter)
                || !battleByMapFloorId.TryGetValue(parameter, out NetherRuntimeNativeBattle? battle)
                || battle.Id <= 0
                || battle.BattleStageId <= 0
                || battle.CodeDropRatio < 0)
            {
                detail = "managed-event-battle-row-unavailable:" + parameter;
                return false;
            }
            NetherEventBattleEvidence battleEvidence;
            if (semanticTiers.TryResolveEventBattleTier(battle.Id, battle.Type, out NetherEventBattleTier tier))
            {
                battleEvidence = new NetherEventBattleEvidence(
                    battle.Id,
                    battle.BattleStageId,
                    battle.Type,
                    battle.CodeDropRatio,
                    tier
                )
                {
                    MapFloorMasterId = battle.MapFloorId,
                };
            }
            else
            {
                battleEvidence = NetherEventBattleEvidence.Unknown(
                    battle.Id,
                    "event-battle-semantic-tier-unavailable-for-raw-type:" + battle.Type
                ) with
                {
                    BattleStageId = battle.BattleStageId,
                    BattleType = battle.Type,
                    CodeDropRatio = battle.CodeDropRatio,
                    MapFloorMasterId = battle.MapFloorId,
                };
            }
            effects.Add(new NetherEffect(kind, mappedAmount)
            {
                IsOptionalBattle = true,
                BattleEvidence = battleEvidence,
            });
            return true;
        }

        effects.Add(new NetherEffect(kind, mappedAmount));
        return true;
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

    private static Dictionary<long, T> BuildRuntimeRows<T>(
        IEnumerable<T>? source,
        Func<T, long> keySelector,
        out HashSet<long> ambiguousIds
    ) where T : class
    {
        var mapped = new Dictionary<long, T>();
        ambiguousIds = new HashSet<long>();
        foreach (T? row in source ?? Array.Empty<T>())
        {
            if (row == null)
                continue;
            long key = keySelector(row);
            if (key <= 0 || ambiguousIds.Contains(key))
                continue;
            if (!mapped.TryAdd(key, row))
            {
                mapped.Remove(key);
                ambiguousIds.Add(key);
            }
        }
        return mapped;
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

    private static bool TryMapTargetEffect(
        int rawType,
        long parameter,
        IReadOnlyDictionary<long, MNetherFloorBattles> battleByMapFloorId,
        IReadOnlySet<long> ambiguousBattleMapFloorIds,
        NetherStrategySemanticTierLookup semanticTiers,
        ICollection<NetherEffect> effects,
        out string detail
    )
    {
        if (!NetherEventNativeMapping.TryMapTargetType(
                rawType,
                parameter,
                out NetherEffectKind kind,
                out int mappedAmount,
                out detail
            ))
        {
            return false;
        }
        if (rawType == 0)
            return true;

        NetherEffect effect;
        if (NetherEventNativeMapping.IsBattleTargetKind(kind))
        {
            if (parameter == 0)
            {
                effects.Add(new NetherEffect(kind, 0) { IsOptionalBattle = true });
                return true;
            }
            if (ambiguousBattleMapFloorIds.Contains(parameter)
                || !battleByMapFloorId.TryGetValue(parameter, out MNetherFloorBattles? battle)
                || battle.id <= 0
                || battle.m_nether_battle_stage_id <= 0
                || battle.code_drop_ratio < 0)
            {
                detail = "event-battle-master-row-unavailable:" + parameter;
                return false;
            }
            NetherEventBattleEvidence battleEvidence;
            if (semanticTiers.TryResolveEventBattleTier(battle.id, battle.type, out NetherEventBattleTier tier))
            {
                battleEvidence = new NetherEventBattleEvidence(
                    battle.id,
                    battle.m_nether_battle_stage_id,
                    battle.type,
                    battle.code_drop_ratio,
                    tier
                )
                {
                    MapFloorMasterId = battle.m_nether_map_floor_id,
                };
            }
            else
            {
                battleEvidence = NetherEventBattleEvidence.Unknown(
                    battle.id,
                    "event-battle-semantic-tier-unavailable-for-raw-type:" + battle.type
                ) with
                {
                    BattleStageId = battle.m_nether_battle_stage_id,
                    BattleType = battle.type,
                    CodeDropRatio = battle.code_drop_ratio,
                    MapFloorMasterId = battle.m_nether_map_floor_id,
                };
            }
            effect = new NetherEffect(kind, mappedAmount)
            {
                IsOptionalBattle = true,
                BattleEvidence = battleEvidence,
            };
        }
        else
        {
            effect = new NetherEffect(kind, mappedAmount);
        }
        effects.Add(effect);
        return true;
    }

    private NetherRuntimePopupResult TryMapCodeListPopup(PopupRegistration registration)
    {
        if (!TryReadCodeListPopupType(registration.Controller, out int popupType))
            return NetherRuntimePopupResult.Failure("missing-native-code-list-popup-type");

        // Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType:
        // Normal=0, Change=1, Replace=2. Change is the separately dispatchable target_type=7
        // stage. Replace is a legal popup inside the already-dispatched CodeOffer Receive task:
        // expose it as a native continuation so RuntimeFlow polls that retained task instead of
        // faulting or redispatching the offer.
        return popupType switch
        {
            1 => MapCodeTransformPopup(registration),
            2 => MapCodeReplacePopup(registration),
            _ => NetherRuntimePopupResult.Failure(
                "owned-code-list-internal-popup-type:" + popupType
            ),
        };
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

    private HashSet<long> CollectRemovableReplaceCodeIds(object controller)
    {
        var removable = new HashSet<long>();
        UserData? userData = Engine.Get<UserData>();
        NetherDataStore? dataStore = userData?.NetherDataStore;
        if (dataStore != null && TryResolveNetherType(dataStore, out NetherType netherType))
        {
            foreach (object rawCode in Enumerate(dataStore.GetPossessionNetherCodeDataEnumerable(netherType)))
            {
                if (rawCode is NetherCodeData code
                    && code != null
                    && code.MNetherCodeId > 0
                    && code.Amount > 0
                    && TryCanSelectAsReplaceRemoveTarget(controller, code.MNetherCodeId))
                {
                    removable.Add(code.MNetherCodeId);
                }
            }
        }
        return removable;
    }

    private NetherRuntimePopupResult MapCodeTransformPopup(PopupRegistration registration)
    {
        NetherNativeActionResult initialization;
        lock (_gate)
            initialization = PollCodeListInitializationTask(registration);
        bool changeCallbackReadable = TryReadMember(
            registration.Controller,
            "_onChangeButtonClicked",
            out object? changeAction
        );
        NetherCodePopupReadinessResult readiness = NetherCodePopupReadiness.EvaluateTransform(
            initialization,
            changeCallbackReadable,
            changeAction != null
        );
        if (readiness.IsPending)
        {
            return NetherRuntimePopupResult.Pending(
                new NetherRuntimePopupContext { Kind = NetherRuntimePopupKind.CodeTransform },
                readiness.Detail
            );
        }
        if (!readiness.IsReady)
            return NetherRuntimePopupResult.Failure(readiness.Detail);

        return NetherRuntimePopupResult.Success(new NetherRuntimePopupContext
        {
            Kind = NetherRuntimePopupKind.CodeTransform,
        });
    }

    private static bool TryReadCodeListPopupType(object controller, out int popupType)
    {
        popupType = -1;
        return controller != null
            && TryReadMember(controller, "_popupType", out object? rawPopupType)
            && rawPopupType != null
            && TryConvertInt32(rawPopupType, out popupType);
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
                Logger.Info("[F12][AutoNether] " + audit);
        }
        catch (Exception ex)
        {
            // Diagnostics never alter category/rarity/level selection or erosion projection.
            // The exception type is sufficient to request a focused live dump.
            string detail = "code-master-audit=unavailable:" + ex.GetType().Name;
            if (_codeMasterAuditDiagnosticGate.ShouldEmit("semantic-master", detail))
                Logger.Info("[F12][AutoNether] " + detail);
        }
    }

    private static NetherCodeMasterAudit CreateCodeMasterAudit(
        MNetherCodes row,
        Project.NetherCodeAbilityAssetDataStore? abilityStore,
        Project.AbilityAssetDataStore? commonAbilityStore
    )
    {
        long abilityId = 0;
        string effectLevelType = "unavailable";
        string scopeType = "unavailable";
        string targetType = "unavailable";
        string situationTypes = "unavailable";
        string abilityEffectType = "unavailable";
        try
        {
            Project.IAbilityEffectData? ability = row.effect_type switch
            {
                (int)NetherCodeMasterEffectType.NetherAbility =>
                    abilityStore?.GetAbilityEffectAsset(row.effect_parameter_1),
                (int)NetherCodeMasterEffectType.CommonAbility =>
                    commonAbilityStore?.GetAbilityEffectAsset(row.effect_parameter_1),
                _ => null,
            };
            if (ability != null)
            {
                abilityId = ability.ID;
                effectLevelType = ability.EffectLevelType.ToString();
                scopeType = RuntimeTypeIdentifier(ability.Scope);
                targetType = RuntimeTypeIdentifier(ability.Target);
                situationTypes = string.Join(
                    "|",
                    Enumerate(ability.Situations)
                        .Select(RuntimeTypeIdentifier)
                );
                if (string.IsNullOrEmpty(situationTypes))
                    situationTypes = "none";
                abilityEffectType = row.effect_parameter_2 is > 0 and <= int.MaxValue
                    ? RuntimeTypeIdentifier(
                        ability.GetAbilityEffect(checked((int)row.effect_parameter_2), 0)
                    )
                    : "invalid-ability-level";
            }
        }
        catch (Exception ex)
        {
            abilityEffectType = "unavailable:" + ex.GetType().Name;
        }

        return new NetherCodeMasterAudit(
            row.id,
            row.category,
            row.effect_type,
            row.effect_parameter_1,
            row.effect_parameter_2,
            row.effect_parameter_3,
            row.rarity,
            row.power,
            row.asset_id ?? string.Empty,
            abilityId,
            effectLevelType,
            scopeType,
            targetType,
            situationTypes,
            abilityEffectType
        );
    }

    private static string RuntimeTypeIdentifier(object? value) => value?.GetType().FullName ?? "null";

    private static NetherSessionStatus ToSessionStatus(int value) => Enum.IsDefined(typeof(NetherSessionStatus), value)
        ? (NetherSessionStatus)value
        : NetherSessionStatus.Unknown;

    private static NetherFloorNodeType ToFloorNodeType(int value) => Enum.IsDefined(typeof(NetherFloorNodeType), value)
        ? (NetherFloorNodeType)value
        : NetherFloorNodeType.Unknown;

    private static NetherRewardRarity ToRewardRarity(int value) =>
        NetherEventNativeMapping.TryMapRewardRarity(value, out NetherRewardRarity rarity)
            ? rarity
            : NetherRewardRarity.NoEffect;

    private static string CreateCharacterHash(IEnumerable<NetherCharacterState> characters) => string.Join(
        ";",
        characters.OrderBy(character => character.CharacterId).Select(character =>
            character.CharacterId.ToString(CultureInfo.InvariantCulture) + ":"
            + character.HpPermille.ToString(CultureInfo.InvariantCulture) + ":"
            + (character.IsActive ? "1" : "0")
        )
    );

    private static string CreateCodeHash(IEnumerable<NetherCodeState> codes) =>
        NetherCodeIdentity.CreatePortfolio(codes);

    private static string CreateMapHash(IEnumerable<NetherFloorNode> floors) => string.Join(
        ";",
        floors.OrderBy(floor => floor.NodeId).Select(floor =>
            floor.NodeId.ToString(CultureInfo.InvariantCulture) + ":"
            + floor.FloorId.ToString(CultureInfo.InvariantCulture) + ":"
            + floor.FloorLevel.ToString(CultureInfo.InvariantCulture) + ":"
            + floor.FloorIndex.ToString(CultureInfo.InvariantCulture) + ":"
            + floor.ApiFloorIndex.ToString(CultureInfo.InvariantCulture) + ":"
            + ((int)floor.NodeType).ToString(CultureInfo.InvariantCulture) + ":"
            + (floor.IsHidden ? "1" : "0") + ":"
            + (floor.IsUnlocked ? "1" : "0") + ":"
            + floor.RewardTier.ToString(CultureInfo.InvariantCulture) + ":"
            + floor.OptionalCombatCount.ToString(CultureInfo.InvariantCulture) + ":"
            + string.Join(",", floor.PreviousFloorIds.OrderBy(id => id).Select(id => id.ToString(CultureInfo.InvariantCulture)))
        )
    );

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

    private static bool TryMapFreshReturnPreflightItems(
        IReadOnlyList<NetherRewardItem> items,
        out IReadOnlyList<NetherCheckpointReturnPreflightItem>? mappedItems,
        out string error
    )
    {
        mappedItems = null;
        if (items == null)
        {
            error = "missing-fresh-return-preflight-items";
            return false;
        }

        var mapped = new List<NetherCheckpointReturnPreflightItem>();
        foreach (NetherRewardItem item in items)
        {
            if (item == null)
            {
                error = "null-fresh-return-preflight-item";
                return false;
            }
            mapped.Add(new NetherCheckpointReturnPreflightItem(item.ItemId, item.Amount)
            {
                HasMasterData = item.HasMasterData,
                HasContentData = item.ItemType >= 0,
                HasRarityData = item.MasterRarity >= 0,
                ContentType = item.ItemType,
                MasterRarity = item.MasterRarity,
            });
        }

        mappedItems = mapped;
        error = string.Empty;
        return true;
    }

    private static bool TryGetReturnSelectionIndexes(
        object scroll,
        IReadOnlyList<NetherRewardItem> wanted,
        out IReadOnlyList<int>? indexes,
        out string error
    )
    {
        indexes = null;
        if (!TryReadMember(scroll, "_contentModelList", out object? contentModels) || contentModels == null)
        {
            error = "missing-return-content-model-list";
            return false;
        }
        var available = new List<(int Index, long ItemId, int Amount)>();
        int index = 0;
        foreach (object model in Enumerate(contentModels))
        {
            if (model is not ContentModel content || !TryReadContentItem(content, out long itemId, out int amount))
            {
                error = "missing-return-content-item-mapping";
                return false;
            }
            available.Add((index, itemId, amount));
            index++;
        }

        var selected = new List<int>();
        foreach (NetherRewardItem wantedItem in wanted)
        {
            int found = available.FindIndex(item => item.ItemId == wantedItem.ItemId && item.Amount == wantedItem.Amount);
            if (found < 0)
            {
                error = "unmapped-return-item:" + wantedItem.ItemId + ":" + wantedItem.Amount;
                return false;
            }
            selected.Add(available[found].Index);
            available.RemoveAt(found);
        }
        indexes = selected;
        error = string.Empty;
        return true;
    }

    private static bool TryFindContentIndex(object controller, string fieldName, long contentId, out int index, out string error)
    {
        index = -1;
        if (!TryReadMember(controller, fieldName, out object? contents) || contents == null)
        {
            error = "missing-shop-content-array";
            return false;
        }
        int candidateIndex = 0;
        foreach (object content in Enumerate(contents))
        {
            if (!TryReadInt(content, "id", out long id))
            {
                error = "missing-shop-content-id";
                return false;
            }
            if (id == contentId)
            {
                index = candidateIndex;
                error = string.Empty;
                return true;
            }
            candidateIndex++;
        }
        error = "unmapped-shop-content:" + contentId;
        return false;
    }

    private static bool TryFindCodeListSelection(
        object controller,
        long codeId,
        out int tabIndex,
        out int modelIndex,
        out string error
    )
    {
        tabIndex = -1;
        modelIndex = -1;
        if (!TryReadMember(controller, "_modelDictionary", out object? modelDictionary) || modelDictionary == null
            || !TryReadStaticMember(controller.GetType(), "TabIndexes", out object? tabIndexes) || tabIndexes == null)
        {
            error = "missing-code-list-model-dictionary";
            return false;
        }

        var tabMappings = new List<NetherCodeListTabMappingEntry>();
        foreach (object entry in Enumerate(tabIndexes))
        {
            if (!TryReadMember(entry, "Key", out object? rawCategory) || rawCategory == null
                || !TryReadMember(entry, "Value", out object? rawTabIndex) || rawTabIndex == null
                || !TryConvertInt32(rawCategory, out int category)
                || !TryConvertInt32(rawTabIndex, out int mappedTabIndex))
            {
                error = "invalid-code-list-tab-index-map";
                return false;
            }
            tabMappings.Add(new NetherCodeListTabMappingEntry(category, mappedTabIndex));
        }

        foreach (object entry in Enumerate(modelDictionary))
        {
            if (!TryReadMember(entry, "Key", out object? rawBucketKey) || rawBucketKey == null
                || !TryReadMember(entry, "Value", out object? models) || models == null
                || !TryConvertInt32(rawBucketKey, out int modelBucketKey))
            {
                error = "invalid-code-list-model-dictionary";
                return false;
            }

            int itemIndex = 0;
            foreach (object model in Enumerate(models))
            {
                if (!TryReadCodeId(model, out long candidateId))
                {
                    error = "missing-code-thumbnail-id";
                    return false;
                }
                if (candidateId == codeId)
                {
                    if (!TryReadMember(
                            model,
                            "NetherCodeCategoryType",
                            out object? rawModelCategory
                        )
                        || rawModelCategory == null
                        || !TryConvertInt32(rawModelCategory, out int modelCategory))
                    {
                        error = "missing-code-thumbnail-category:" + codeId;
                        return false;
                    }
                    if (!NetherCodeListSelectionMapping.TryResolveTabIndex(
                            modelBucketKey,
                            modelCategory,
                            tabMappings,
                            out tabIndex,
                            out error
                        ))
                    {
                        return false;
                    }
                    modelIndex = itemIndex;
                    error = string.Empty;
                    return true;
                }
                itemIndex++;
            }
        }

        error = "unmapped-code-thumbnail:" + codeId;
        return false;
    }

    private static bool TryReadCodeListBucketSelection(
        object controller,
        int targetTabIndex,
        out IReadOnlyList<NetherCodeListThumbnailSelection>? selection,
        out string error
    )
    {
        selection = null;
        if (targetTabIndex < 0
            || !TryReadMember(controller, "_modelDictionary", out object? modelDictionary)
            || modelDictionary == null)
        {
            error = "missing-code-list-model-dictionary";
            return false;
        }

        object? targetModels = null;
        foreach (object entry in Enumerate(modelDictionary))
        {
            if (!TryReadMember(entry, "Key", out object? rawBucketKey)
                || rawBucketKey == null
                || !TryReadMember(entry, "Value", out object? models)
                || models == null
                || !TryConvertInt32(rawBucketKey, out int bucketKey))
            {
                error = "invalid-code-list-model-dictionary";
                return false;
            }
            if (bucketKey != targetTabIndex)
                continue;
            if (targetModels != null)
            {
                error = "duplicate-code-list-model-bucket:" + targetTabIndex;
                return false;
            }
            targetModels = models;
        }
        if (targetModels == null)
        {
            error = "missing-code-list-model-bucket:" + targetTabIndex;
            return false;
        }

        var mapped = new List<NetherCodeListThumbnailSelection>();
        foreach (object model in Enumerate(targetModels))
        {
            if (!TryReadCodeId(model, out long codeId)
                || !TryReadBoolean(model, "IsSelected", out bool isSelected))
            {
                error = "invalid-code-list-thumbnail-selection-state";
                return false;
            }
            mapped.Add(new NetherCodeListThumbnailSelection(codeId, isSelected));
        }

        selection = mapped;
        error = string.Empty;
        return true;
    }

    private static bool TryReadContentItem(ContentModel model, out long itemId, out int amount)
    {
        itemId = 0;
        amount = 0;
        itemId = model.ContentId;
        amount = model.Amount;
        return itemId > 0 && amount > 0;
    }

    private static bool TryReadCodeId(object model, out long codeId)
    {
        foreach (string name in new[] { "MNetherCodeId", "mNetherCodeId", "CodeId", "Id" })
        {
            if (TryReadInt(model, name, out codeId) && codeId > 0)
                return true;
        }
        codeId = 0;
        return false;
    }

    private static IEnumerable<object> EnumerateDictionaryValues(object dictionary)
    {
        foreach (object entry in Enumerate(dictionary))
        {
            if (TryReadMember(entry, "Value", out object? value) && value != null)
                yield return value;
        }
    }

    private static IEnumerable<object> Enumerate(object collection)
    {
        if (!NetherRuntimeEnumerableReader.TryRead(collection, out List<object> values, out _))
            yield break;
        foreach (object value in values)
            yield return value;
    }

    private static bool TryReadMember(object target, string name, out object? value) =>
        TryReadMember(target.GetType(), target, InstanceFlags, name, out value);

    private static bool TryReadStaticMember(Type type, string name, out object? value) =>
        TryReadMember(type, null, StaticFlags, name, out value);

    private static bool TryReadMember(
        Type type,
        object? target,
        BindingFlags flags,
        string name,
        out object? value
    )
    {
        value = null;
        PropertyInfo? property = type.GetProperty(name, flags);
        if (property != null && property.GetIndexParameters().Length == 0)
        {
            value = property.GetValue(target);
            return true;
        }
        MethodInfo? getter = type.GetMethod("get_" + name, flags, null, Type.EmptyTypes, null);
        if (getter != null)
        {
            value = getter.Invoke(target, Array.Empty<object>());
            return true;
        }
        FieldInfo? field = type.GetField(name, flags)
            ?? type.GetField("<" + name + ">k__BackingField", flags);
        if (field != null)
        {
            value = field.GetValue(target);
            return true;
        }
        return false;
    }

    private static bool TryReadInt(object target, string name, out long value)
    {
        value = 0;
        return TryReadMember(target, name, out object? raw) && raw != null && TryConvertInt64(raw, out value);
    }

    private static bool TryReadInt32(object target, string name, out int value)
    {
        value = 0;
        if (!TryReadInt(target, name, out long raw) || raw is < int.MinValue or > int.MaxValue)
            return false;
        value = (int)raw;
        return true;
    }

    private static bool TryReadDouble(object target, string name, out double value)
    {
        value = 0;
        if (!TryReadMember(target, name, out object? raw) || raw == null)
            return false;
        try
        {
            value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryReadBoolean(object target, string name, out bool value)
    {
        value = false;
        if (!TryReadMember(target, name, out object? raw) || raw == null)
            return false;
        try
        {
            value = Convert.ToBoolean(raw, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryConvertInt64(object raw, out long value)
    {
        value = 0;
        try
        {
            value = Convert.ToInt64(raw, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryConvertInt32(object raw, out int value)
    {
        value = 0;
        try
        {
            value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static readonly BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly BindingFlags StaticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private enum EventFlowKind
    {
        Event,
        Recovery,
        Treasure,
    }

    private enum BattleTaskKind
    {
        Start,
        Clear,
        Close,
    }

    private enum CheckpointStartStatusParentSource
    {
        None,
        Recovered,
        InitiatedGenerated,
    }

    private readonly record struct PopupRegistration(
        object Controller,
        object Popup,
        object? Close,
        long Sequence,
        NetherActionKind OwnerAction,
        long OwnerGeneration,
        long RuntimeGeneration,
        bool IsLive
    );

    private readonly record struct CheckpointControllerRegistration(
        object Controller,
        long Sequence,
        NetherActionKind OwnerAction,
        long OwnerGeneration,
        long RuntimeGeneration,
        bool IsLive,
        object? ParentPopup
    );

    private sealed record MasterRows(
        NetherRunBoundaryMasterMapResult RunBoundary,
        IReadOnlyDictionary<long, MNetherCodes> CodeById,
        IReadOnlyDictionary<long, MItems> ItemById,
        IntPtr LevelEffectRowsPointer,
        int LevelEffectRowsCount,
        IReadOnlyDictionary<(long CodeId, int Level), MNetherCodeLevelEffects> LevelEffectsByKey,
        IReadOnlySet<long> CodeIdsWithLevelEffects
    );
}
