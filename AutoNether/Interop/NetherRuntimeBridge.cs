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

    /// <summary>Applies a snapshot-matched horizon-refined pre-entry projection for live popup binding.</summary>
    void ApplyEffectiveInteractivePreEntry(
        NetherRuntimeInteractivePreEntryInputsResult? refined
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
internal sealed partial class NetherRuntimeBridge : NetherOwnedPopupStageBridgeAdapter, INetherRuntimeBridge, INetherTypedSemanticProviderRegistration, INetherCheckpointPopupWaitDriver, INetherOwnedPopupNativeStagePort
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

    public void BindRankFiveKeyProcurement(NetherRankFiveKeyProcurementDecision? decision)
    {
        lock (_gate)
            _pendingRankFiveKeyProcurement = decision;
    }

    public void ApplyEffectiveInteractivePreEntry(
        NetherRuntimeInteractivePreEntryInputsResult? refined
    )
    {
        if (refined is not { IsSuccess: true } || refined.SnapshotFingerprint == null)
            return;
        lock (_gate)
        {
            if (_authoritativeRouteSnapshotFingerprint == refined.SnapshotFingerprint
                || _latestInteractivePreEntryInputs?.SnapshotFingerprint == refined.SnapshotFingerprint)
            {
                _latestInteractivePreEntryInputs = refined;
            }
        }
    }

    internal NetherRuntimeInteractivePreEntryInputsResult? LatestInteractivePreEntryInputsForTesting
    {
        get
        {
            lock (_gate)
                return _latestInteractivePreEntryInputs;
        }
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

    public static void RegisterFloorSelection(object controller) =>
        Instance.RegisterFloorSelectionCore(controller, "direct-registration");

    public static void UnregisterFloorSelection(object controller) => Instance.UnregisterFloorSelectionCore(controller);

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
    /// Observes the exact generated confirmation task behind an Abyss code-offer Receive click.
    /// The task is started by the native controller callback and is never synthesized here.
    /// </summary>
    public static void ObserveStartStatusStateMachineEnter(object stateMachine) =>
        Instance.ObserveStartStatusStateMachineEnterCore(stateMachine);

    public static void ObserveStartStatusStateMachineExit(object stateMachine) =>
        Instance.ObserveStartStatusStateMachineExitCore(stateMachine);

    public static void ObserveStartStatusTask(object controller, object resultTask) =>
        Instance.ObserveStartStatusTaskCore(controller, resultTask);

    internal static IEnumerable<MethodBase> GetPatchTargets()
    {
        foreach (NetherInteropPatchBinding binding in NetherLifecycleInteropBindings.All)
        {
            Type? type = ResolveLoadedType(binding.TypeName);
            if (type == null)
            {
                NetherRuntimeSeams.LogDiagnostic(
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
                NetherRuntimeSeams.LogDiagnostic(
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
                NetherRuntimeSeams.LogDiagnostic(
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

    private static MethodBase? ResolveBindingPatchTarget(
        NetherInteropPatchBinding binding,
        string family
    )
    {
        bool resolved = NetherLifecycleInteropBindings.TryResolveMethod(
            AppDomain.CurrentDomain.GetAssemblies(),
            binding,
            out MethodInfo? method,
            out string error,
            out string? selfHealed,
            out Type? resolvedDeclaringType
        );
        NetherRuntimeSeams.LogDiagnostic(
            "binding",
            new("family", family),
            new("outcome", resolved ? (selfHealed != null ? "self-healed" : "resolved") : "missing-method"),
            new("type", resolvedDeclaringType?.FullName ?? binding.TypeName),
            new("method", binding.Method.Name),
            new("detail", resolved ? (selfHealed ?? "exact-signature") : error)
        );
        return resolved ? method : null;
    }

    internal static MethodBase? GetStartStatusTaskPatchTarget()
    {
        NetherInteropPatchBinding binding = NetherLifecycleInteropBindings.StartStatusTask;
        Type? type = ResolveLoadedType(binding.TypeName);
        if (type == null)
        {
            NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
            "binding",
            new("family", "start-status-wrapper-task"),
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
            NetherRuntimeSeams.LogDiagnostic(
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
                NetherRuntimeSeams.LogDiagnostic(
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
                MNetherMapFloors[]? nativeMapFloors = masterDataStore.GetCache<MNetherMapFloors>();
                int maxFloorLevel = snapshot.MasterMaxFloorLevel;
                NetherCodePolicyBossFloorRow[]? mapBossFloorRows = nativeMapFloors?
                    .Where(row => row != null
                        && row.type == (int)NetherFloorNodeType.Boss
                        && (snapshot.MapId <= 0 || row.m_nether_map_id == snapshot.MapId)
                        && row.min_order >= 1
                        && row.min_order == row.max_order
                        && (maxFloorLevel <= 0 || row.max_order <= maxFloorLevel))
                    .Select(row => new NetherCodePolicyBossFloorRow(
                        row.m_nether_map_id,
                        row.id,
                        row.min_order
                    ))
                    .ToArray();
                routeEvidence = battleRows == null || battleStageRows == null
                    ? NetherCodePolicyRouteEvidence.BattleResultBeforeFloorRebind() with
                    {
                        BossDurationUnknownReason = "boss-stage-master-cache-unavailable",
                    }
                    : NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                        snapshot,
                        battleRows,
                        battleStageRows,
                        mapBossFloorRows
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
            if (characters == null
                || !NetherCodeDisplayCoverageAdapter.TryGetDisplayCoverage(
                    codeId,
                    codeLevel,
                    characters,
                    out int mappedCoverage
                )
                || mappedCoverage < 0)
            {
                return false;
            }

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

    public NetherNativeActionResult Reconcile()
    {
        return BeginGetOnlyRefresh();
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
                NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
            NetherRuntimeSeams.LogDiagnostic(
                "checkpoint-native",
                new("stage", "continue-parent-settled-by-scene-transition"),
                new("ownerGeneration", continueOwnerGeneration.ToString()),
                new("runtimeGeneration", generation.ToString()),
                new("controllerType", controllerType),
                new("source", source)
            );
        }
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
            NetherRuntimeSeams.LogDiagnostic(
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
            NetherRuntimeSeams.OnFloorSelectionTerminated?.Invoke();
        }
        else
        {
            NetherRuntimeSeams.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-selection-unregister-ignored"),
                new("reason", "stale-owner"),
                new("type", controller.GetType().FullName ?? controller.GetType().Name)
            );
        }
    }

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

    private void ObserveBattleStartCore()
    {
        _transitionSnapshotCache.BeginBattle();
        lock (_gate)
        {
            _battleActive = true;
            _battleResultCharactersRequired = false;
        }
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-result-view-observed"),
            new("controllerType", controller.GetType().FullName ?? controller.GetType().Name),
            new("taskType", initializeTask.GetType().FullName ?? initializeTask.GetType().Name),
            new("floorGenerationBeforeResult", baseline.ToString()),
            new("codeOwnerGeneration", codeGeneration.ToString()),
            new("ownerReplaced", replaced.ToString())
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

    private void ObserveStartStatusStateMachineEnterCore(object stateMachine)
    {
        if (stateMachine == null)
            return;

        if (!TryReadMember(stateMachine, "__4__this", out object? controller)
            || controller == null)
        {
            NetherRuntimeSeams.LogDiagnostic(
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

        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
            NetherRuntimeSeams.LogDiagnostic(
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

        NetherRuntimeSeams.LogDiagnostic(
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
            NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
            NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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
        NetherRuntimeSeams.LogDiagnostic(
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

    private NetherNativeActionResult Continue(NetherPlannedAction action)
    {
        if (action.TicketCount != 1)
            return NetherNativeActionResult.Rejected("continue-requires-exactly-one-ticket");
        return StartCheckpointNativeFlow(action);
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

    internal static T[]? TryGetOptionalMasterCache<T>(MasterDataStore? masterDataStore)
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

    private static int GetMaxTableRowLevel(
        IReadOnlyDictionary<(long CodeId, int Level), MNetherCodeLevelEffects> levelEffectsByKey,
        long codeId
    )
    {
        int maxRowLevel = 0;
        foreach ((long rowCodeId, int rowLevel) in levelEffectsByKey.Keys)
        {
            if (rowCodeId == codeId && rowLevel > maxRowLevel)
                maxRowLevel = rowLevel;
        }
        return maxRowLevel;
    }

    private static int InvokeNativeGetNetherCodeMaxLevel(long codeId) =>
        Project.Nether.NetherUtility.GetNetherCodeMaxLevel(codeId);

    private bool TryResolveNativeCodeMaxLevel(
        IntPtr levelEffectRowsPointer,
        int levelEffectRowsCount,
        IReadOnlySet<long> codeIdsWithLevelEffects,
        long codeId,
        out int maxLevel,
        out string error,
        IReadOnlyDictionary<(long CodeId, int Level), MNetherCodeLevelEffects>? levelEffectsByKey = null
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

        if (levelEffectsByKey != null)
        {
            int maxTableRowLevel = GetMaxTableRowLevel(levelEffectsByKey, codeId);
            if (NetherCodeRuntimeSemanticMapper.TryResolveMaxLevelFromTable(
                    codeId,
                    maxTableRowLevel,
                    out int tableMaxLevel,
                    out _
                )
                && tableMaxLevel > 0
                && tableMaxLevel != maxLevel)
            {
                maxLevel = Math.Min(maxLevel, tableMaxLevel);
            }
        }

        if (levelEffectsByKey != null && levelEffectRowsPointer != IntPtr.Zero)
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
            if (row.effect_type == (int)NetherCodeMasterEffectType.Group)
            {
                abilityEffectType = "group:" + row.effect_parameter_1;
            }
            else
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
