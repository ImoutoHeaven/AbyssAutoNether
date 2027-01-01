#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Main-thread F12 coordinator.  Harmony patches only register observations with the bridge;
/// this class consumes them from Hotkey.Update and invokes at most one verified native UI flow
/// at a time.  It deliberately pauses when a current-version mapping cannot prove a safe
/// decision instead of substituting a datastore/API request.
/// </summary>
internal static class NetherAutoClimbController
{
    private static NetherAutoClimbStateMachine State = new();
    private static NetherAutoClimbSettingsSnapshotGate SettingsGate = new();
    private static readonly NetherCheckpointPolicy CheckpointPolicy = new();
    private static readonly NetherCodePolicy CodePolicy = new();
    private static readonly NetherAutoClimbRouteSafetyWiring RouteSafetyWiring = new();
    private static readonly NetherReturnItemPolicy ReturnItemPolicy = new();
    private static readonly NetherCheckpointReturnPreflight CheckpointReturnPreflight = new();
    private static NetherActionProjectionCalibration ProjectionCalibration = new();
    private static INetherRuntimeBridge _bridge = NetherRuntimeBridge.Instance;
    private static NetherRuntimeTypedSemanticProviderFactory? RegisteredTypedSemanticProviderFactory;
    // This production coordinator is deliberately free of Unity/reflection dependencies.
    // The bridge remains the thin native adapter; characterization tests exercise the exact
    // owner/generation/parent-terminal transitions used below.
    private static NetherRuntimeFlowCoordinator RuntimeFlow = new(_bridge);
    private static NetherReadOnlyReconcileCoordinator ReadOnlyReconcileFlow = new(_bridge);
    private static NetherBattleIngressCoordinator BattleIngressFlow = new(_bridge, _bridge);
    private static NetherBattleSettlementCoordinator BattleSettlementFlow = new(_bridge, _bridge, _bridge);
    private static NetherBattleResultCodeCoordinator BattleResultCodeFlow = new();
    private static NetherRecoveredCodeOfferCoordinator RecoveredCodeFlow = new();
    private static NetherContinueSceneRuntimeCoordinator ContinueSceneFlow = new(State, _bridge);
    private static readonly NetherDetailedAuditLogger DetailedAudit = new(message =>
        Logger.Info("[F12][AutoNether] " + message)
    );
    private static readonly NetherMonthlyCodeCollectionStore MonthlyCodeStore = new();
    private static readonly NetherMonthlyMissionBridge MonthlyMissionBridge = new();
    private static HashSet<long>? _pendingMonthlyBeforeOwnedIds;
    private static string _pendingMonthlySourceFlow = string.Empty;
    private static bool _loggedResearchMonthlyIgnore;
    private static NetherBattleSettingsLeaseControllerLifecycle BattleSettingsLifecycle = new(
        NetherBattleSettingsLease.Instance
    );
    private static readonly NetherNativeWaitGate BattleAccessorWait = new(maximumMissingPolls: 3600);
    // A clear/close lifecycle edge can race the result-owned view. Fresh native evidence shows
    // that the view and its Code Offer are launched asynchronously from the result animation,
    // with cancellation/scene ownership rather than an update-count deadline. Bound only the
    // post-registration snapshot gap; explicit lifecycle loss still terminates the parent flow.
    private static readonly NetherNativeWaitGate BattleResultSettlementWait = new(maximumMissingPolls: 600);
    private static readonly NetherNativeWaitGate ExistingCheckpointWait = new(maximumMissingPolls: 600);
    private static readonly NetherNativeWaitGate FloorSceneReadinessWait = new(maximumMissingPolls: 600);
    private static readonly NetherPopupReadinessGate ActivePopupReadiness = new(maximumPendingPolls: 600);
    // F12 can arrive a few frames before FloorSelection/Result registers its exact native
    // owner.  Preserve that user intent only for a bounded registration window; no route,
    // popup, or server mutation is allowed until one of those authoritative owners exists.
    private const int DeferredEnableMaximumUpdates = 3600;

    private static bool _initialized;
    private static NetherCombatLane? _lockedCombatLane;
    private static NetherBattleProjectionPayload? _pendingBattleProjection;
    private static long _finishResultOwnerGeneration;
    private static int _deferredEnableRemainingUpdates;
    private static string _lastTransition = string.Empty;
    private static bool _awaitingReconcileFloorSceneSnapshot;
    private static readonly NetherDiagnosticTransitionGate RecoveredCodeDiagnosticGate = new();
    private static readonly NetherDiagnosticTransitionGate FloorSceneReadinessDiagnosticGate = new();
    private static readonly NetherDiagnosticTransitionGate BattleResultDiagnosticGate = new();

    static NetherAutoClimbController()
    {
        WireRuntimeSeams();
    }

    internal static void WireRuntimeSeams()
    {
        NetherRuntimeSeams.LogSink = static (level, message) =>
        {
            switch (level)
            {
                case NetherLogLevel.Error:
                    Logger.Error(message);
                    break;
                case NetherLogLevel.Warning:
                    Logger.Warn(message);
                    break;
                default:
                    Logger.Info(message);
                    break;
            }
        };
        NetherRuntimeSeams.DiagnosticSink = LogDiagnostic;
        NetherRuntimeSeams.DetailedLogging = static () => Config.NetherAutoClimbDetailedLogging?.Value ?? false;
        NetherRuntimeSeams.AutomationStateProvider = static () => new NetherAutomationStateSnapshot(
            IsEnabled,
            HasDeferredEnableIntent,
            Phase
        );
        NetherRuntimeSeams.OnFloorSelectionTerminated = OnNetherFloorSelectionTerminated;
        NetherRuntimeSeams.BattleSettingsAccessorCallbacks = new NetherBattleSettingsAccessorCallbacks(
            OnBattleSettingsAccessorRegistered,
            OnBattleSettingsAccessorUnregistered,
            OnBattleSettingsAccessorDestroying
        );
    }

    public static bool IsEnabled => State.IsEnabled;

    public static NetherAutoClimbPhase Phase => State.Phase;

    internal static bool HasDeferredEnableIntent => _deferredEnableRemainingUpdates > 0;

    public static NetherPauseReason PauseReason => State.PauseReason;

    public static string PauseDetail => State.PauseDetail;

    /// <summary>
    /// Characterization seam for the production coordinator.  It swaps only the already
    /// abstract runtime boundary and rebuilds the coordinator-owned state machines; no test
    /// path can reach a raw Nether endpoint.  The shipped controller continues to initialize
    /// this field with the reflection-only <see cref="NetherRuntimeBridge"/> singleton.
    /// </summary>
    internal static IDisposable PushRuntimeBridgeForTests(INetherRuntimeBridge bridge)
        => PushRuntimeBridgeForTests(bridge, BattleSettingsLifecycle);

    /// <summary>
    /// Overload used by production characterization tests to compile the exact lease lifecycle
    /// branch with a deterministic native-accessor driver.  The runtime lifecycle object itself
    /// is unchanged production code; this avoids test reflection into controller fields.
    /// </summary>
    internal static IDisposable PushRuntimeBridgeForTests(
        INetherRuntimeBridge bridge,
        NetherBattleSettingsLeaseControllerLifecycle battleSettingsLifecycle
    )
    {
        if (bridge == null)
            throw new ArgumentNullException(nameof(bridge));
        if (battleSettingsLifecycle == null)
            throw new ArgumentNullException(nameof(battleSettingsLifecycle));

        var scope = new RuntimeBridgeTestScope(
            _bridge,
            State,
            SettingsGate,
            ProjectionCalibration,
            RuntimeFlow,
            ReadOnlyReconcileFlow,
            BattleIngressFlow,
            BattleSettlementFlow,
            BattleResultCodeFlow,
            RecoveredCodeFlow,
            ContinueSceneFlow,
            BattleSettingsLifecycle,
            _initialized,
            _lockedCombatLane,
            _pendingBattleProjection,
            _finishResultOwnerGeneration,
            _deferredEnableRemainingUpdates,
            _lastTransition,
            _awaitingReconcileFloorSceneSnapshot
        );
        _bridge = bridge;
        State = new NetherAutoClimbStateMachine();
        SettingsGate = new NetherAutoClimbSettingsSnapshotGate();
        ProjectionCalibration = new NetherActionProjectionCalibration();
        RuntimeFlow = new NetherRuntimeFlowCoordinator(bridge);
        ReadOnlyReconcileFlow = new NetherReadOnlyReconcileCoordinator(bridge);
        BattleIngressFlow = new NetherBattleIngressCoordinator(bridge, bridge);
        BattleSettlementFlow = new NetherBattleSettlementCoordinator(bridge, bridge, bridge);
        BattleResultCodeFlow = new NetherBattleResultCodeCoordinator();
        RecoveredCodeFlow = new NetherRecoveredCodeOfferCoordinator();
        ContinueSceneFlow = new NetherContinueSceneRuntimeCoordinator(State, bridge);
        BattleSettingsLifecycle = battleSettingsLifecycle;
        _initialized = false;
        _lockedCombatLane = null;
        _pendingBattleProjection = null;
        _finishResultOwnerGeneration = 0;
        _deferredEnableRemainingUpdates = 0;
        _awaitingReconcileFloorSceneSnapshot = false;
        BattleAccessorWait.Clear();
        BattleResultSettlementWait.Clear();
        ExistingCheckpointWait.Clear();
        FloorSceneReadinessWait.Clear();
        ActivePopupReadiness.Clear();
        _lastTransition = string.Empty;
        RecoveredCodeDiagnosticGate.Reset();
        FloorSceneReadinessDiagnosticGate.Reset();
        BattleResultDiagnosticGate.Reset();
        return scope;
    }

    public static void Initialize(
        NetherRuntimeTypedSemanticProviderFactory? typedSemanticProviderFactory = null
    )
    {
        if (_initialized)
            return;

        RegisterTypedSemanticProviderFactory(
            typedSemanticProviderFactory ?? RegisteredTypedSemanticProviderFactory
        );
        _initialized = true;
        NetherBattleSettingsLease.Initialize();
        // Durable discovery intentionally happens before an accessor exists, but performs no
        // native settings operation.  A valid active/crash-left lease blocks route mutation;
        // exact accessor registration below remains the first point for write/readback/delete.
        ObserveBattleSettingsLeaseBoundary(
            BattleSettingsLifecycle.OnControllerInitialized(),
            "startup-lease-discovery",
            pauseEnabledState: false
        );
        LogDiagnostic(
            "controller-initialized",
            new("mapping", "coordinate-node-v5"),
            new("phase", State.Phase.ToString()),
            new("leasePhase", BattleSettingsLifecycle.LeasePhase.ToString()),
            new("leaseRuntime", BattleSettingsLifecycle.RuntimeState.ToString())
        );
    }

    /// <summary>
    /// Production startup/configuration seam for an optional authoritative semantic provider.
    /// Registration is retained until the runtime bridge is initialized; an absent registration
    /// deliberately leaves the native raw-type/rarity path Unknown.
    /// </summary>
    internal static void RegisterTypedSemanticProviderFactory(
        NetherRuntimeTypedSemanticProviderFactory? factory
    )
    {
        RegisteredTypedSemanticProviderFactory = factory;
        if (_bridge is INetherTypedSemanticProviderRegistration registration)
            registration.RegisterTypedSemanticProviderFactory(factory);
    }

    public static void ObserveHotkeyInput(bool accepted)
    {
        LogDiagnostic(
            "hotkey-input",
            new("key", "F12"),
            new("accepted", accepted.ToString()),
            new("enabled", State.IsEnabled.ToString()),
            new("phase", State.Phase.ToString())
        );
    }

    public static void ToggleFromHotkey()
    {
        LogDiagnostic(
            "hotkey-dispatch",
            new("key", "F12"),
            new("enabled", State.IsEnabled.ToString()),
            new("phase", State.Phase.ToString())
        );
        Toggle();
    }

    public static void Toggle()
    {
        LogDiagnostic(
            "toggle-request",
            new("enabled", State.IsEnabled.ToString()),
            new("phase", State.Phase.ToString()),
            new("pauseReason", State.PauseReason.ToString()),
            new("pauseDetail", State.PauseDetail)
        );
        Initialize();
        if (State.IsEnabled)
        {
            _deferredEnableRemainingUpdates = 0;
            ActivePopupReadiness.Clear();
            State.Toggle(isInNether: true);
            ObserveBattleSettingsLeaseBoundary(
                BattleSettingsLifecycle.OnF12Off(),
                "f12-disabled",
                pauseEnabledState: false
            );
            MonthlyMissionBridge.Cancel();
            ClearPendingMonthlyDelta();
            _loggedResearchMonthlyIgnore = false;
            LogTransition("OFF user-disabled");
            LogDiagnostic(
                "toggle-result",
                new("outcome", "disabled"),
                new("phase", State.Phase.ToString()),
                new("pending", (State.PendingAction?.Kind ?? NetherActionKind.None).ToString())
            );
            return;
        }

        // The result view is the foreground authority even if the preceding FloorSelection
        // owner has not emitted its teardown callback yet.  Preferring that stale map owner
        // would route behind the visible result/code popup and leave the popup untouched.
        if (_bridge.HasObservedNetherBattleResult && State.EnableFromBattleResult())
        {
            _deferredEnableRemainingUpdates = 0;
            BattleResultCodeFlow.Reset();
            _lockedCombatLane = null;
            _pendingBattleProjection = null;
            NetherAutoClimbSettings resultSettings = BuildSettings();
            TryStartMonthlyMissionSync(resultSettings, "battle-result-resume", resetCooldown: true);
            LogTransition("ON source=battle-result-resume maxDepth=" + resultSettings.MaxDepth);
            LogDiagnostic(
                "toggle-result",
                new("outcome", "enabled"),
                new("source", "battle-result-resume"),
                new("phase", State.Phase.ToString()),
                new("maxDepth", resultSettings.MaxDepth.ToString()),
                new("softErosion", resultSettings.SoftErosionLimit.ToString()),
                new("detailedLogging", resultSettings.DetailedLogging.ToString())
            );
            return;
        }

        // HandleStartEventByStatusAsync can already own a Code Offer when F12 is enabled,
        // including at the final Clear boundary.  Adopt that exact foreground transaction
        // before generic Clear handling waits for the Result scene that the popup is blocking.
        if (_bridge.HasRecoveredCodeOffer && State.EnableFromRecoveredCodeOffer())
        {
            _deferredEnableRemainingUpdates = 0;
            _lockedCombatLane = null;
            _pendingBattleProjection = null;
            NetherAutoClimbSettings recoveredSettings = BuildSettings();
            TryStartMonthlyMissionSync(recoveredSettings, "recovered-code-offer", resetCooldown: true);
            LogTransition("ON source=recovered-code-offer maxDepth=" + recoveredSettings.MaxDepth);
            LogDiagnostic(
                "toggle-result",
                new("outcome", "enabled"),
                new("source", "recovered-code-offer"),
                new("phase", State.Phase.ToString()),
                new("maxDepth", recoveredSettings.MaxDepth.ToString()),
                new("softErosion", recoveredSettings.SoftErosionLimit.ToString()),
                new("detailedLogging", recoveredSettings.DetailedLogging.ToString())
            );
            return;
        }

        if (!_bridge.HasRegisteredFloorSelection)
        {
            // FloorSelection registration happens after the Nether scene begins loading and
            // can race the hotkey Update.  Arming is observation-only: repeated F12 refreshes
            // the bounded window, while all native mutations remain blocked until an exact
            // FloorSelection or battle-result owner is present.
            _deferredEnableRemainingUpdates = DeferredEnableMaximumUpdates;
            LogTransition("ARMED awaiting-nether-runtime");
            LogDiagnostic(
                "toggle-result",
                new("outcome", "armed"),
                new("reason", "awaiting-nether-runtime"),
                new("timeoutUpdates", DeferredEnableMaximumUpdates.ToString()),
                new("phase", State.Phase.ToString())
            );
            return;
        }

        _deferredEnableRemainingUpdates = 0;
        _awaitingReconcileFloorSceneSnapshot = false;
        if (!TryCaptureEnableBoundary(out NetherRuntimeSnapshotResult captured))
            return;
        if (!captured.IsSuccess)
        {
            NetherPauseReason rejectionReason = ClassifyPreEnableSnapshotFailure(captured.Detail);
            string rejectionDetail = string.IsNullOrEmpty(captured.Detail)
                ? "snapshot-before-enable-failed"
                : "snapshot-before-enable-failed:" + captured.Detail;
            if (rejectionReason == NetherPauseReason.NotInNether)
                State.Toggle(isInNether: false);
            else
                State.RejectEnableBeforeSnapshot(rejectionReason, rejectionDetail);
            LogTransition("OFF " + rejectionDetail);
            LogDiagnostic(
                "toggle-result",
                new("outcome", "rejected"),
                new("reason", "snapshot-before-enable-failed"),
                new("detail", captured.Detail),
                new("pauseReason", State.PauseReason.ToString()),
                new("pauseDetail", State.PauseDetail),
                new("phase", State.Phase.ToString())
            );
            return;
        }

        AuditSnapshot(captured.Snapshot!, "toggle-before-enable");
        LogSnapshotDiagnostic(captured.Snapshot!, "toggle-before-enable");
        State.Toggle(isInNether: true);
        State.ObserveStable(captured.Snapshot!.Fingerprint);
        if (State.Phase != NetherAutoClimbPhase.Stable)
        {
            NetherAutoClimbPhase unavailablePhase = State.Phase;
            State.Toggle(isInNether: true);
            LogTransition("OFF not-at-stable-nether-boundary:" + unavailablePhase);
            LogDiagnostic(
                "toggle-result",
                new("outcome", "rejected"),
                new("reason", "not-at-stable-nether-boundary"),
                new("observedPhase", unavailablePhase.ToString()),
                new("finalPhase", State.Phase.ToString()),
                new("pauseReason", State.PauseReason.ToString()),
                new("pauseDetail", State.PauseDetail)
            );
            return;
        }

        _lockedCombatLane = null;
        _pendingBattleProjection = null;
        NetherAutoClimbSettings settings = BuildSettings();
        TryStartMonthlyMissionSync(settings, "toggle-on", resetCooldown: true);
        NetherRunKind runKind = captured.Snapshot!.RunKind;
        int effectiveMaxDepth = settings.EffectiveMaxDepth(runKind);
        int effectiveErosionLimit = settings.EffectiveErosionLimit(runKind);
        NetherTreasureMode effectiveTreasureMode = settings.EffectiveTreasureMode(runKind);
        LogTransition(
            "ON runKind=" + runKind
            + " maxDepth=" + effectiveMaxDepth
            + " softErosion=" + effectiveErosionLimit
            + " lease=deferred-until-battle"
        );
        LogDiagnostic(
            "toggle-result",
            new("outcome", "enabled"),
            new("phase", State.Phase.ToString()),
            new("runKind", runKind.ToString()),
            new("maxDepth", effectiveMaxDepth.ToString()),
            new("softErosion", effectiveErosionLimit.ToString()),
            new("minHpPermille", settings.MinimumCharacterHpPermille.ToString()),
            new("combatLane", settings.CombatLane.ToString()),
            new("treasureMode", effectiveTreasureMode.ToString()),
            new("shopMode", settings.ShopMode.ToString()),
            new("detailedLogging", settings.DetailedLogging.ToString())
        );
    }

    private static NetherPauseReason ClassifyPreEnableSnapshotFailure(string? detail)
    {
        if (string.IsNullOrEmpty(detail))
            return NetherPauseReason.UnknownStatus;
        if (string.Equals(detail, "not-in-nether", StringComparison.Ordinal))
            return NetherPauseReason.NotInNether;
        if (detail.StartsWith("run-boundary-master:", StringComparison.Ordinal)
            || detail.StartsWith("transition-master:", StringComparison.Ordinal)
            || detail.Contains("master-data", StringComparison.Ordinal)
            || detail.Contains("nether-master-cache", StringComparison.Ordinal)
            || detail.StartsWith("missing-transition-datastore-or-master", StringComparison.Ordinal)
            || detail.StartsWith("missing-m-nether-code:", StringComparison.Ordinal)
            || detail.StartsWith("missing-m-item:", StringComparison.Ordinal)
            || detail.StartsWith("invalid-m-item-type:", StringComparison.Ordinal)
            || detail.StartsWith("current-runtime-node-master-mismatch:", StringComparison.Ordinal))
        {
            return NetherPauseReason.UnknownMasterData;
        }
        if (detail.StartsWith("missing-floor-selection-", StringComparison.Ordinal)
            || detail.StartsWith("missing-user-data", StringComparison.Ordinal)
            || detail.StartsWith("missing-nether-data-store", StringComparison.Ordinal)
            || detail.StartsWith("missing-nether-model-member", StringComparison.Ordinal)
            || detail.StartsWith("missing-nether-party-model", StringComparison.Ordinal)
            || detail.StartsWith("missing-nether-character-member", StringComparison.Ordinal)
            || detail.StartsWith("missing-map-floor-model-list", StringComparison.Ordinal)
            || detail.StartsWith("missing-floor-model-member", StringComparison.Ordinal)
            || detail.StartsWith("missing-runtime-floor-node-identity", StringComparison.Ordinal))
        {
            return NetherPauseReason.BindingUnavailable;
        }
        return NetherPauseReason.UnknownStatus;
    }

    private static bool TryCaptureEnableBoundary(out NetherRuntimeSnapshotResult captured)
    {
        captured = default;
        if (State.PendingAction?.Kind != NetherActionKind.FinishAtCheckpoint)
        {
            captured = _bridge.TryCaptureSnapshot();
            return true;
        }

        // A Finish parent belongs to the previous run's Result handoff.  It must never be
        // reconciled against an arbitrary later FloorSelection snapshot.  Only a strictly newer
        // controller generation whose own SubScene.OnEntered and authoritative snapshot are all
        // proven may even be considered as a cross-run terminal boundary.
        if (_finishResultOwnerGeneration <= 0)
        {
            LogTransition("OFF finish-new-run-owner-generation-missing");
            LogDiagnostic(
                "finish-new-run-boundary",
                new("outcome", "rejected"),
                new("reason", "missing-finish-owner-generation"),
                new("phase", State.Phase.ToString())
            );
            return false;
        }

        NetherFloorSceneSnapshotResult ready = _bridge.TryCaptureReadyFloorSceneSnapshot(
            _finishResultOwnerGeneration
        );
        if (!ready.IsReady || ready.Snapshot == null)
        {
            LogTransition("OFF finish-new-run-not-ready:" + ready.Detail);
            LogDiagnostic(
                "finish-new-run-boundary",
                new("outcome", "waiting"),
                new("reason", "new-floor-scene-not-ready"),
                new("finishGeneration", _finishResultOwnerGeneration.ToString()),
                new("observedGeneration", ready.RuntimeGeneration.ToString()),
                new("detail", ready.Detail),
                new("phase", State.Phase.ToString())
            );
            return false;
        }

        NetherSnapshot? finished = State.PreActionSnapshot;
        if (finished == null || !State.TryRetireFinishEvidenceForNewRun(ready.Snapshot))
        {
            LogTransition("OFF finish-new-run-contract-not-proven");
            LogDiagnostic(
                "finish-new-run-boundary",
                new("outcome", "rejected"),
                new("reason", "authoritative-new-run-contract-not-proven"),
                new("finishGeneration", _finishResultOwnerGeneration.ToString()),
                new("observedGeneration", ready.RuntimeGeneration.ToString()),
                new("beforeFloorLevel", finished?.FloorLevel.ToString() ?? "missing"),
                new("afterFloorLevel", ready.Snapshot.FloorLevel.ToString()),
                new("beforeTickets", finished?.TicketCount.ToString() ?? "missing"),
                new("afterTickets", ready.Snapshot.TicketCount.ToString()),
                new("afterErosion", ready.Snapshot.ErosionPoint.ToString()),
                new("detail", ready.Detail)
            );
            return false;
        }

        long finishGeneration = _finishResultOwnerGeneration;
        _finishResultOwnerGeneration = 0;
        _awaitingReconcileFloorSceneSnapshot = false;
        ReadOnlyReconcileFlow.Reset();
        FloorSceneReadinessWait.ObserveRegistration();
        FloorSceneReadinessDiagnosticGate.Reset();
        ProjectionCalibration.Clear();
        captured = NetherRuntimeSnapshotResult.Success(ready.Snapshot);
        LogTransition("NEW_RUN retired-prior-finish-evidence generation="
            + finishGeneration + "->" + ready.RuntimeGeneration);
        LogDiagnostic(
            "finish-new-run-boundary",
            new("outcome", "retired"),
            new("finishGeneration", finishGeneration.ToString()),
            new("observedGeneration", ready.RuntimeGeneration.ToString()),
            new("beforeFloorLevel", finished.FloorLevel.ToString()),
            new("afterFloorLevel", ready.Snapshot.FloorLevel.ToString()),
            new("beforeTickets", finished.TicketCount.ToString()),
            new("afterTickets", ready.Snapshot.TicketCount.ToString()),
            new("detail", ready.Detail)
        );
        return true;
    }

    public static void Update()
    {
        if (!_initialized)
            return;

        PumpBattleSettingsLeaseRetry();
        PumpMonthlyMissionSync();

        if (_deferredEnableRemainingUpdates > 0 && !State.IsEnabled)
            ObserveDeferredEnableIntent();

        // A startup/resume code popup can predate F12 and keeps the game's exact
        // HandleStartEventByStatusAsync parent pending.  Once automation has invoked its child,
        // continue draining that exact child/parent/GET chain even if F12 is switched off.
        if (RecoveredCodeFlow.IsActive)
        {
            ObserveRecoveredCodeOffer();
            return;
        }

        if (State.Phase == NetherAutoClimbPhase.Completed)
            return;
        if (State.Phase == NetherAutoClimbPhase.Paused)
            return;

        // Finish naturally tears FloorSelection down before the separate Result scene
        // registers CreateNetherResultModelAsync.  Result is a global owner: observe its
        // bounded task before applying any FloorSelection availability gate.
        if (State.Phase == NetherAutoClimbPhase.AwaitingSceneChange)
        {
            ObserveResult();
            return;
        }

        // The per-battle result page deliberately has no FloorSelection controller.  Its exact
        // InitializeView task and generated Next callback own the only safe transition back to
        // NetherTop, so this flow must run before the generic missing-owner gate.
        if (State.Phase == NetherAutoClimbPhase.AwaitingBattleResultContinuation)
        {
            ObserveBattleResultContinuation();
            return;
        }

        // Finish is another scene-owning parent.  The exact checkpoint task can become terminal
        // after FloorSelection has already begun teardown, and its only valid successor is the
        // global Result task—not a GET against a replacement floor controller.
        if (State.PendingAction?.Kind == NetherActionKind.FinishAtCheckpoint
            && State.Phase == NetherAutoClimbPhase.ExecutingNativeAction)
        {
            PollPendingNativeAction();
            return;
        }

        // A native Sleep Continue intentionally tears down the old FloorSelection before the
        // new NetherTop segment registers.  Its coordinator owns the parent/teardown/rebind
        // evidence, so it must run before the ordinary "no floor controller" fail-closed gate.
        if (State.PendingAction?.Kind == NetherActionKind.Continue
            && State.Phase is (
                NetherAutoClimbPhase.ExecutingNativeAction
                or NetherAutoClimbPhase.AwaitingContinueSceneHandoff
            ))
        {
            ObserveContinueSceneHandoff();
            return;
        }

        // A direct combat floor changes scene before the battle scene creates StartQuestAsync.
        // FloorSelection may therefore already be gone while its exact parent task is becoming
        // terminal.  Keep polling the captured parent/StartQuest evidence ahead of the generic
        // floor-controller gate; neither absence is proof that the player left Nether.
        if (State.PendingAction is NetherPlannedAction combatSelection
            && combatSelection.BattleProjection != null
            && (combatSelection.Kind == NetherActionKind.SelectFloor
                || IsEventOptionBattleAction(combatSelection))
            && State.Phase is (
                NetherAutoClimbPhase.ExecutingNativeAction
                or NetherAutoClimbPhase.AwaitingBattleSceneHandoff
            ))
        {
            if (State.Phase == NetherAutoClimbPhase.ExecutingNativeAction)
            {
                if (combatSelection.Kind == NetherActionKind.SelectFloor)
                    PollFloorParentNativeAction();
                else
                    PollPendingNativeAction();
            }
            else
            {
                ObserveBattleIngress();
            }
            return;
        }

        // Once the authoritative Battle snapshot has been established, battle lifecycle tasks
        // belong to the battle scene, not FloorSelection.  Continue observing them even though
        // the map owner is expected to remain unregistered until battle returns to NetherTop.
        if (State.PendingAction?.Kind == NetherActionKind.BattleSettlement
            && State.Phase is (
                NetherAutoClimbPhase.AwaitingBattle
                or NetherAutoClimbPhase.AwaitingBattleSettlement
            ))
        {
            ObserveBattle();
            return;
        }

        bool disabledReconciliation = !State.IsEnabled
            && State.Phase is (
                NetherAutoClimbPhase.ExecutingNativeAction or
                NetherAutoClimbPhase.Reconciling or
                NetherAutoClimbPhase.AwaitingBattleSceneHandoff or
                NetherAutoClimbPhase.AwaitingBattle or
                NetherAutoClimbPhase.AwaitingBattleSettlement or
                NetherAutoClimbPhase.AwaitingBattleResultContinuation or
                NetherAutoClimbPhase.AwaitingContinueSceneHandoff or
                NetherAutoClimbPhase.AwaitingSceneChange
            )
            && State.PendingAction != null;
        if (!State.IsEnabled && !disabledReconciliation)
            return;

        bool phaseOwnsFloorSceneReadiness = State.Phase is (
            NetherAutoClimbPhase.Reconciling or NetherAutoClimbPhase.Stable
        );
        if (!_bridge.HasRegisteredFloorSelection && !phaseOwnsFloorSceneReadiness)
        {
            if (State.PendingAction?.Kind == NetherActionKind.BattleSettlement)
            {
                FailClosedTerminal(NetherPauseReason.BattleSceneLost, "registered-nether-runtime-lost-during-battle-settlement");
                return;
            }
            if (State.IsEnabled)
                FailClosed(NetherPauseReason.NotInNether, "registered-nether-runtime-lost");
            return;
        }

        switch (State.Phase)
        {
            case NetherAutoClimbPhase.ExecutingNativeAction:
                if (State.PendingAction?.Kind == NetherActionKind.SelectFloor && RuntimeFlow.HasPendingParent)
                    PollFloorParentNativeAction();
                else
                    PollPendingNativeAction();
                return;
            case NetherAutoClimbPhase.Reconciling:
                Reconcile();
                return;
            case NetherAutoClimbPhase.AwaitingBattle:
            case NetherAutoClimbPhase.AwaitingBattleSettlement:
                ObserveBattle();
                return;
            case NetherAutoClimbPhase.Stable:
                PlanStableBoundary();
                return;
            default:
                return;
        }
    }

    public static void OnPluginUnload()
    {
        RegisterTypedSemanticProviderFactory(null);
        if (State.IsEnabled)
            State.Toggle(isInNether: true);
        ObserveBattleSettingsLeaseBoundary(
            BattleSettingsLifecycle.OnPluginUnload(),
            "plugin-unload",
            pauseEnabledState: false
        );
        MonthlyMissionBridge.Dispose();
        ClearPendingMonthlyDelta();
        _bridge.ClearRegistrations();
        RuntimeFlow.TerminateParent();
        ReadOnlyReconcileFlow.Reset();
        BattleIngressFlow.Reset();
        BattleSettlementFlow.TerminateForSceneLoss();
        BattleResultCodeFlow.Reset();
        RecoveredCodeFlow.Reset();
        ContinueSceneFlow.Reset();
        _initialized = false;
        _lockedCombatLane = null;
        _pendingBattleProjection = null;
        _finishResultOwnerGeneration = 0;
        _deferredEnableRemainingUpdates = 0;
        _awaitingReconcileFloorSceneSnapshot = false;
        _loggedResearchMonthlyIgnore = false;
        BattleAccessorWait.Clear();
        BattleResultSettlementWait.Clear();
        ExistingCheckpointWait.Clear();
        FloorSceneReadinessWait.Clear();
        ActivePopupReadiness.Clear();
        ProjectionCalibration.Clear();
        _lastTransition = string.Empty;
        RecoveredCodeDiagnosticGate.Reset();
        FloorSceneReadinessDiagnosticGate.Reset();
        BattleResultDiagnosticGate.Reset();
    }

    private static void ObserveDeferredEnableIntent()
    {
        bool hasFloorOwner = _bridge.HasRegisteredFloorSelection;
        bool hasBattleResultOwner = _bridge.HasObservedNetherBattleResult;
        if (!hasFloorOwner && !hasBattleResultOwner)
        {
            _deferredEnableRemainingUpdates--;
            if (_deferredEnableRemainingUpdates == 0)
            {
                LogTransition("OFF deferred-enable-expired");
                LogDiagnostic(
                    "deferred-toggle",
                    new("outcome", "expired"),
                    new("reason", "nether-runtime-timeout"),
                    new("phase", State.Phase.ToString())
                );
            }
            return;
        }

        string source = hasBattleResultOwner ? "battle-result" : "floor-selection";
        _deferredEnableRemainingUpdates = 0;
        Toggle();
        LogDiagnostic(
            "deferred-toggle",
            new("outcome", State.IsEnabled ? "activated" : "rejected"),
            new("source", source),
            new("phase", State.Phase.ToString()),
            new("pauseReason", State.PauseReason.ToString()),
            new("pauseDetail", State.PauseDetail)
        );
    }

    /// <summary>
    /// Called only after an exact token-free BottomRightView settings initialization/application patch has
    /// constructed an accessor.  This is the first safe point for persisted lease recovery.
    /// </summary>
    internal static void OnBattleSettingsAccessorRegistered()
    {
        if (!_initialized)
            return;

        // Popup initialization evidence is scoped to the exact FloorSelection controller.
        // Even an expected battle handoff destroys that controller, so no pending budget may
        // survive into a replacement runtime generation.
        ActivePopupReadiness.Clear();
        BattleAccessorWait.ObserveRegistration();
        LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-settings-accessor-registered"),
            new("enabled", State.IsEnabled.ToString()),
            new("phase", State.Phase.ToString())
        );
        ObserveBattleSettingsLeaseBoundary(
            BattleSettingsLifecycle.OnExactAccessorRegistered(),
            "native-accessor-registered",
            pauseEnabledState: State.IsEnabled
        );
    }

    /// <summary>
    /// The owner has been destroyed.  Keep any persisted original values on disk, but block a
    /// later route/battle until an exact replacement accessor can read them back.
    /// </summary>
    internal static void OnBattleSettingsAccessorUnregistered()
    {
        if (!_initialized)
            return;
        BattleAccessorWait.Clear();
        BattleSettingsLifecycle.OnExactAccessorUnregistered();
        LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-settings-accessor-unregistered"),
            new("enabled", State.IsEnabled.ToString()),
            new("phase", State.Phase.ToString()),
            new("blocksRoute", BattleSettingsLifecycle.BlocksRoute.ToString())
        );
        // A normal battle view can disappear after a successful restore.  That clean state
        // has no persisted setting to recover, so map navigation may continue and the next
        // battle will wait for its own exact accessor.  An active/unrestored lease remains a
        // hard boundary and deliberately pauses with the evidence retained.
        if (State.IsEnabled && BattleSettingsLifecycle.BlocksRoute)
        {
            PauseForBattleSettingsLease(
                NetherNativeActionResult.BindingUnavailable("native-battle-settings-accessor-owner-destroyed"),
                "native-accessor-unregistered"
            );
        }
    }

    /// <summary>
    /// FloorSelection is the native Nether scene owner.  An exact owner termination is a
    /// settings-restore boundary even when Result or Continue retains separate task evidence.
    /// </summary>
    internal static void OnNetherFloorSelectionTerminated()
    {
        if (!_initialized)
            return;

        // A readiness budget belongs to one exact FloorSelection scene owner.  Teardown is a
        // hard lifetime boundary even when a separate battle/Continue coordinator deliberately
        // retains its own task evidence across the scene change.
        ActivePopupReadiness.Clear();

        bool expectedBattleSceneTransition = State.Phase == NetherAutoClimbPhase.AwaitingBattleSceneHandoff
            || State.PendingAction is NetherPlannedAction pending
                && (pending.Kind == NetherActionKind.BattleSettlement
                    || (pending.Kind is NetherActionKind.SelectFloor or NetherActionKind.SelectEventOption)
                        && pending.BattleProjection != null);
        if (expectedBattleSceneTransition)
        {
            LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-selection-terminated-for-battle-handoff"),
                new("phase", State.Phase.ToString()),
                new("pending", (State.PendingAction?.Kind ?? NetherActionKind.None).ToString()),
                new("battleProjection", (State.PendingAction?.BattleProjection != null).ToString())
            );
            return;
        }

        // Fresh native evidence shows that FloorSelection owns both ISubService.Terminate and
        // the OnFloorClickedEventAsync -> ExecuteCurrentFloorEventSequenceAsync parent.  For an
        // uncomposed noncombat selection, termination makes that parent unobservable: its bridge
        // registration has already been cleared by the exact lifecycle callback.  Do not retain a
        // stale RuntimeFlow owner or misclassify a valid replacement FloorSelection as leaving
        // Nether.  Reconcile the one unknown outcome only after a fresh entered scene owner.
        if (State.PendingAction is NetherPlannedAction noncombatSelection
            && noncombatSelection.Kind == NetherActionKind.SelectFloor
            && noncombatSelection.BattleProjection == null
            && noncombatSelection.OwnedPopupKind == NetherRuntimePopupKind.None
            && (noncombatSelection.OwnedPopupStages?.Count ?? 0) == 0
            && State.Phase == NetherAutoClimbPhase.ExecutingNativeAction
            && RuntimeFlow.HasPendingParent)
        {
            _bridge.TerminateFloorParent();
            RuntimeFlow.TerminateParent();
            _pendingBattleProjection = null;
            _awaitingReconcileFloorSceneSnapshot = false;
            FloorSceneReadinessWait.Clear();
            FloorSceneReadinessDiagnosticGate.Reset();
            State.ObserveUnknownOutcome();
            LogDiagnostic(
                "runtime-lifecycle",
                new("action", "floor-selection-terminated-for-noncombat-rebind"),
                new("phase", State.Phase.ToString()),
                new("floorId", noncombatSelection.FloorId.ToString()),
                new("ownerReleased", "True")
            );
        }

        ObserveBattleSettingsLeaseBoundary(
            BattleSettingsLifecycle.OnLeaveNether(),
            "floor-selection-terminated",
            pauseEnabledState: State.IsEnabled
        );
    }

    private static void PollPendingNativeAction()
    {
        NetherNativeActionResult native = _bridge.PollNativeFlow();
        Audit(
            NetherDetailedAuditKind.Task,
            "native-flow:" + State.Phase + ":" + native.Kind + ":" + native.Detail,
            new NetherDetailedAuditField("phase", State.Phase.ToString()),
            new NetherDetailedAuditField("terminal", native.Kind.ToString()),
            new NetherDetailedAuditField("detail", native.Detail)
        );
        switch (native.Kind)
        {
            case NetherNativeActionResultKind.Started:
                if (State.IsEnabled
                    && State.PendingAction?.Kind == NetherActionKind.SelectEventOption
                    && _bridge.HasRecoveredCodeOffer)
                {
                    ActivePopupReadiness.Clear();
                    ObserveRecoveredCodeOffer();
                }
                return;
            case NetherNativeActionResultKind.Completed:
                if (State.PendingAction?.Kind == NetherActionKind.FinishAtCheckpoint)
                {
                    BeginFinishResultHandoff(native.Detail);
                    return;
                }
                if (State.PendingAction is NetherPlannedAction pendingBattleEvent
                    && pendingBattleEvent.Kind == NetherActionKind.SelectEventOption
                    && pendingBattleEvent.BattleProjection != null
                    && pendingBattleEvent.ExpectedAfterStatus == NetherSessionStatus.Battle)
                {
                    TryBeginBattleSceneHandoff(pendingBattleEvent, native.Detail);
                    return;
                }
                // Most native controller methods return UniTask but do not expose that task to
                // Harmony.  Reconcile rather than guessing that the server mutation succeeded.
                State.ObserveUnknownOutcome();
                return;
            case NetherNativeActionResultKind.UnknownOutcome:
                if (State.PendingAction?.Kind == NetherActionKind.FinishAtCheckpoint)
                {
                    FailClosedTerminal(
                        NetherPauseReason.ResultLifecycleFault,
                        "finish-parent-terminal-unproven:" + native.Detail
                    );
                    return;
                }
                if (State.PendingAction is NetherPlannedAction pendingCanceledBattleEvent
                    && IsEventOptionBattleAction(pendingCanceledBattleEvent)
                    && pendingCanceledBattleEvent.BattleProjection != null
                    && string.Equals(
                        native.Detail,
                        "floor-event-sequence-terminal-unverified:Canceled",
                        StringComparison.Ordinal
                    )
                    && !_bridge.HasRegisteredFloorSelection)
                {
                    TryBeginBattleSceneHandoff(pendingCanceledBattleEvent, native.Detail);
                    return;
                }
                State.ObserveUnknownOutcome();
                return;
            case NetherNativeActionResultKind.BindingUnavailable:
                FailClosed(NetherPauseReason.BindingUnavailable, native.Detail);
                return;
            default:
                FailClosed(NetherPauseReason.AmbiguousServerOutcome, native.Detail);
                return;
        }
    }

    private static void BeginFinishResultHandoff(string detail)
    {
        _awaitingReconcileFloorSceneSnapshot = false;
        ReadOnlyReconcileFlow.Reset();
        FloorSceneReadinessWait.Clear();
        FloorSceneReadinessDiagnosticGate.Reset();
        if (!State.BeginFinishResultHandoff())
        {
            FailClosedTerminal(
                NetherPauseReason.ResultLifecycleFault,
                "finish-result-handoff-state-mismatch:" + detail
            );
            return;
        }

        LogTransition("FINISH parent-terminal await-result:" + detail);
        LogDiagnostic(
            "finish-result-handoff",
            new("parentTerminal", "True"),
            new("detail", detail),
            new("phase", State.Phase.ToString()),
            new("floorRegistered", _bridge.HasRegisteredFloorSelection.ToString())
        );
    }

    private static void PollFloorParentNativeAction()
    {
        NetherPlannedAction? pending = State.PendingAction;
        NetherPlannedAction? owner = RuntimeFlow.ParentAction;
        if (pending is not NetherPlannedAction settlement
            || settlement.Kind != NetherActionKind.SelectFloor
            || owner is not NetherPlannedAction parent
            || parent.Kind != NetherActionKind.SelectFloor)
        {
            FailClosed(NetherPauseReason.BindingUnavailable, "missing-floor-parent-state");
            return;
        }

        NetherRuntimeParentPollResult result = RuntimeFlow.Poll(
            popup => DispatchOwnedFloorPopup(parent, settlement, popup)
        );
        Audit(
            NetherDetailedAuditKind.Task,
            "floor-parent:" + parent.FloorId + ":" + result.Kind + ":" + result.Detail,
            new NetherDetailedAuditField("parent", parent.Kind.ToString()),
            new NetherDetailedAuditField("floorId", parent.FloorId.ToString()),
            new NetherDetailedAuditField("terminal", result.Kind.ToString()),
            new NetherDetailedAuditField("detail", result.Detail)
        );
        switch (result.Kind)
        {
            case NetherRuntimeParentPollKind.Pending:
                return;
            case NetherRuntimeParentPollKind.Completed:
                _bridge.TerminateFloorParent();
                if (!NetherFloorActionTransactionComposer.IsCompleteForParentTerminal(settlement))
                {
                    // The exact native parent reported terminal before a stage it created
                    // (for example Event -> CodeOffer) reached a terminal selection.  Do
                    // not issue a speculative GET or replay anything; evidence remains in
                    // State for a named fail-closed pause.
                    FailClosed(
                        NetherPauseReason.BindingUnavailable,
                        "floor-parent-incomplete-owned-popup-stage"
                    );
                    return;
                }
                if (settlement.BattleProjection != null
                    && settlement.ExpectedAfterStatus == NetherSessionStatus.Battle)
                {
                    TryBeginBattleSceneHandoff(settlement, result.Detail);
                    return;
                }
                // The parent task is the only proof that Event/Treasure's internal void flow
                // has reached its native terminal.  Reconcile before making another decision.
                State.ObserveUnknownOutcome();
                return;
            case NetherRuntimeParentPollKind.Faulted:
                _bridge.TerminateFloorParent();
                // A Shop purchase child has already sent one non-idempotent native mutation.
                // Its exact close/parent chain is now unproven, so do not turn that fault into
                // a speculative GET or a retry on a later frame.  Preserve the pending action
                // as named evidence for the user to recover manually.
                if (result.Detail.StartsWith("shop-purchase-", StringComparison.Ordinal)
                    || result.Detail.StartsWith("owned-popup:shop-purchase-", StringComparison.Ordinal)
                    || result.Detail.StartsWith("owned-popup-unavailable:", StringComparison.Ordinal)
                    || result.Detail.StartsWith("code-reload-", StringComparison.Ordinal)
                    || result.Detail.StartsWith("owned-popup:code-reload-", StringComparison.Ordinal)
                    || result.Detail.StartsWith("code-keep-", StringComparison.Ordinal)
                    || result.Detail.StartsWith("owned-popup:code-keep-", StringComparison.Ordinal)
                    || (settlement.OwnedPopupStages ?? Array.Empty<NetherFloorPopupStage>())
                        .Any(stage => stage != null
                            && stage.PopupKind == NetherRuntimePopupKind.CodeTransform
                            && stage.ActionKind == NetherActionKind.TransformCode))
                {
                    FailClosed(NetherPauseReason.BindingUnavailable, result.Detail);
                    return;
                }
                State.ObserveUnknownOutcome();
                return;
            default:
                FailClosed(NetherPauseReason.BindingUnavailable, "floor-parent-poll:" + result.Detail);
                return;
        }
    }

    private static NetherNativeActionResult DispatchOwnedFloorPopup(
        NetherPlannedAction ownerParent,
        NetherPlannedAction settlement,
        NetherRuntimePopupContext popup
    )
    {
        popup = BindCommittedCodeTransform(settlement, popup);
        NetherRuntimeSnapshotResult captured = _bridge.TryCaptureSnapshot();
        if (captured.IsSuccess
            && captured.Snapshot != null
            && popup.Kind is NetherRuntimePopupKind.CodeTransform or NetherRuntimePopupKind.CodeOverflowReplace)
        {
            CapturePendingMonthlyBeforeOwned(
                captured.Snapshot,
                popup.Kind == NetherRuntimePopupKind.CodeOverflowReplace ? "CodeOverflowReplace" : "TransformCode"
            );
        }
        if (!captured.IsSuccess)
            return NetherNativeActionResult.BindingUnavailable("owned-popup-snapshot:" + captured.Detail);
        if (!SettingsGate.TryCapture(
                BuildSettings(),
                State.Phase,
                out NetherAutoClimbSettings settings,
                out NetherPauseReason settingsReason,
                out string settingsDetail
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "owned-popup-settings:" + settingsReason + ":" + settingsDetail
            );
        }

        NetherSnapshot snapshot = captured.Snapshot!;
        popup = ResolveCodeOverflowReplacePopup(snapshot, popup, settings);
        NetherCodeTransformHardExclusionEvidence transformHardExclusions =
            CaptureCodeTransformHardExclusions(snapshot, settings, popup.Kind);
        NetherActiveCodeErosionProjection activeCodeErosion = _bridge.TryCaptureActiveCodeErosionProjection();
        NetherPopupDispatchDecision decision = NetherPopupDispatchPolicy.Decide(
            snapshot,
            popup,
            settings,
            activeCodeErosion,
            transformHardExclusions
        );
        AuditPopupOptionAudits(snapshot, popup, decision);
        if (decision.Kind == NetherPopupDispatchKind.Code)
            return DispatchOwnedCodePopup(ownerParent, settlement, popup, snapshot, settings);
        if (decision.Kind == NetherPopupDispatchKind.AwaitNativeFlow)
            return NetherNativeActionResult.Started("owned-popup-await-native-flow");
        if (decision.Kind != NetherPopupDispatchKind.NativeAction)
            return NetherNativeActionResult.BindingUnavailable(
                "owned-popup-policy:" + decision.PauseReason + ":" + decision.Detail
            );

        if (!NetherFloorActionTransactionComposer.TryCompose(
                ownerParent,
                settlement,
                popup,
                decision.Action,
                out NetherPlannedAction composed
            ))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "owned-popup-transaction-compose:"
                    + popup.Kind + ":"
                    + decision.Action.Kind + ":"
                    + settlement.FloorId
            );
        }

        NetherBattleProjectionPayload? battlePayload = null;
        if (decision.Action.Kind == NetherActionKind.SelectEventOption
            && composed.ExpectedAfterStatus == NetherSessionStatus.Battle)
        {
            if (!TryAttachEventOptionBattleProjection(
                    composed,
                    new PopupBattleProjectionRequest(
                        snapshot,
                        ownerParent.FloorId,
                        decision.ProjectedErosion,
                        decision.AlternateProjectedErosion,
                        decision.HpDelta,
                        decision.Action.EventCommitment?.Battle,
                        activeCodeErosion,
                        settings
                    ),
                    out composed,
                    out battlePayload,
                    out NetherPauseReason battleProjPauseReason,
                    out string battleProjError
                ))
            {
                return NetherNativeActionResult.BindingUnavailable(
                    "owned-popup-battle-projection:" + battleProjPauseReason + ":" + battleProjError
                );
            }
        }

        if (!State.TryReplacePendingFloorTransaction(ownerParent, composed))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "owned-popup-transaction-compose:"
                    + popup.Kind + ":"
                    + decision.Action.Kind + ":"
                    + settlement.FloorId
            );
        }

        if (battlePayload != null)
        {
            _pendingBattleProjection = battlePayload;
            _bridge.ExpectBattleStart();
        }
        NetherNativeActionResult native = _bridge.InvokeOwnedPopup(ownerParent, popup, decision.Action);
        if (native.Kind is not (NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed))
        {
            // Restore settlement (not ownerParent) so prior committed owned-popup stages are preserved.
            State.TryRevertPendingFloorTransaction(composed, settlement);
            if (battlePayload != null)
            {
                _pendingBattleProjection = null;
                _bridge.CancelBattleStartObservation();
            }
        }
        if (native.Kind is NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed)
        {
            if (decision.HasEffectProjection)
            {
                ProjectionCalibration.Expect(new NetherEventDecision
                {
                    Kind = NetherEventDecisionKind.Select,
                    ProjectedErosion = decision.ProjectedErosion,
                    AlternateProjectedErosion = decision.AlternateProjectedErosion,
                    HpDelta = decision.HpDelta,
                    AllowsPartialActiveDeaths = decision.AllowsPartialActiveDeaths,
                }, snapshot);
            }
            LogAction(
                "owned-popup:" + popup.Kind + ":" + decision.Action.Kind,
                snapshot,
                "owner=" + popup.OwnerAction + ":" + popup.OwnerGeneration + ":" + popup.Sequence
            );
            Audit(
                NetherDetailedAuditKind.Interactive,
                "transaction:" + ownerParent.FloorId + ":" + popup.Kind + ":" + decision.Action.Kind,
                new NetherDetailedAuditField("floorId", ownerParent.FloorId.ToString()),
                new NetherDetailedAuditField("popup", popup.Kind.ToString()),
                new NetherDetailedAuditField("action", decision.Action.Kind.ToString()),
                new NetherDetailedAuditField("option", decision.Action.OptionNumber.ToString()),
                new NetherDetailedAuditField("presentationCharacterId", decision.Action.TargetCharacterId.ToString()),
                new NetherDetailedAuditField("content", decision.Action.ContentId.ToString()),
                new NetherDetailedAuditField("codeId", decision.Action.CodeId.ToString()),
                new NetherDetailedAuditField("replaceCodeId", decision.Action.ReplaceCodeId.ToString()),
                new NetherDetailedAuditField("goldCost", decision.Action.GoldCost.ToString()),
                new NetherDetailedAuditField("decisionDetail", decision.Detail),
                new NetherDetailedAuditField("afterStatus", composed.ExpectedAfterStatus.ToString())
            );
        }
        return native;
    }

    private static void TryBeginBattleSceneHandoff(NetherPlannedAction settlement, string detail)
    {
        if (State.PreActionSnapshot is not NetherSnapshot before
            || !BattleIngressFlow.Begin(settlement, before)
            || !State.BeginBattleSceneHandoff())
        {
            BattleIngressFlow.Reset();
            FailClosedTerminal(
                NetherPauseReason.BattleLifecycleFault,
                "could-not-begin-battle-scene-handoff"
            );
            return;
        }
        Audit(
            NetherDetailedAuditKind.Battle,
            "ingress:parent-terminal:" + settlement.FloorId,
            new NetherDetailedAuditField("step", "ParentTerminal"),
            new NetherDetailedAuditField("mapId", before.MapId.ToString()),
            new NetherDetailedAuditField("floorId", settlement.FloorId.ToString()),
            new NetherDetailedAuditField("floorRegistered", _bridge.HasRegisteredFloorSelection.ToString()),
            new NetherDetailedAuditField("detail", detail)
        );
        LogDiagnostic(
            "battle-ingress",
            new("action", "floor-parent-terminal"),
            new("mapId", before.MapId.ToString()),
            new("floorId", settlement.FloorId.ToString()),
            new("floorRegistered", _bridge.HasRegisteredFloorSelection.ToString()),
            new("phase", State.Phase.ToString())
        );
    }

    private readonly record struct PopupBattleProjectionRequest(
        NetherSnapshot PopupSnapshot,
        long TargetFloorId,
        int ProjectedErosion,
        int? AlternateProjectedErosion,
        int HpDelta,
        NetherEventBattleEvidence? BattleEvidence,
        NetherActiveCodeErosionProjection? ActiveCodeErosion,
        NetherAutoClimbSettings Settings
    );

    private static bool IsEventOptionBattleAction(NetherPlannedAction? action) =>
        action is { Kind: NetherActionKind.SelectEventOption, ExpectedAfterStatus: NetherSessionStatus.Battle };

    private static bool EffectsMayMutateCodePortfolio(IReadOnlyList<NetherEffect>? effects) =>
        effects != null
        && effects.Any(effect =>
            effect.Kind is NetherEffectKind.AddRandomCode
                or NetherEffectKind.AddHappeningCode
                or NetherEffectKind.SubHappeningCode
                or NetherEffectKind.SellCode
                or NetherEffectKind.AbyssCodeOffer
                or NetherEffectKind.AbyssCodeTransform);

    private static bool StageMayMutateCodePortfolio(NetherFloorPopupStage? stage)
    {
        if (stage == null)
            return false;
        if (stage.ActionKind is NetherActionKind.SelectCode
            or NetherActionKind.TransformCode
            or NetherActionKind.CodeOverflowReplace)
        {
            return true;
        }
        return stage.ActionKind == NetherActionKind.SelectEventOption
            && EffectsMayMutateCodePortfolio(stage.ExpectedEffects);
    }

    private static bool ActionMayMutateCodePortfolio(NetherPlannedAction action) =>
        (action.OwnedPopupStages ?? Array.Empty<NetherFloorPopupStage>()).Any(StageMayMutateCodePortfolio)
        || (action.Kind == NetherActionKind.SelectEventOption && EffectsMayMutateCodePortfolio(action.ExpectedEffects));

    private static bool TryAttachEventOptionBattleProjection(
        NetherPlannedAction action,
        PopupBattleProjectionRequest request,
        out NetherPlannedAction updatedAction,
        out NetherBattleProjectionPayload? battlePayload,
        out NetherPauseReason pauseReason,
        out string error
    )
    {
        updatedAction = action;
        if (!TryBuildPopupBattleProjection(request, out battlePayload, out pauseReason, out error))
            return false;
        updatedAction = action with { BattleProjection = battlePayload };
        return true;
    }

    private static bool TryBuildPopupBattleProjection(
        PopupBattleProjectionRequest request,
        out NetherBattleProjectionPayload? payload,
        out NetherPauseReason pauseReason,
        out string error
    )
    {
        payload = null;
        pauseReason = NetherPauseReason.None;
        error = string.Empty;
        if (request.PopupSnapshot == null || request.TargetFloorId <= 0 || request.PopupSnapshot.MapId <= 0)
        {
            pauseReason = NetherPauseReason.UnknownMasterData;
            error = "invalid-popup-battle-target";
            return false;
        }
        if (request.BattleEvidence is not { IsKnown: true, MapFloorMasterId: > 0 })
        {
            pauseReason = NetherPauseReason.UnknownMasterData;
            error = "unknown-event-battle-evidence";
            return false;
        }
        if (request.ActiveCodeErosion == null
            || !request.ActiveCodeErosion.ErosionProjectionKnown
            || string.IsNullOrEmpty(request.ActiveCodeErosion.CodeHash))
        {
            pauseReason = NetherPauseReason.UnknownEffect;
            error = "event-battle-code-erosion-unknown";
            return false;
        }

        var postEventHp = new List<int>();
        foreach (NetherCharacterState character in request.PopupSnapshot.Characters)
        {
            if (!character.IsActive)
                continue;
            postEventHp.Add(Math.Max(0, Math.Min(1000, character.HpPermille + request.HpDelta)));
        }
        if (postEventHp.Count == 0)
        {
            pauseReason = NetherPauseReason.UnsafeHp;
            error = "no-active-characters";
            return false;
        }

        NetherBattleRouteProjection projection = new NetherBattleRouteProjectionBuilder().BuildEventBattle(
            request.TargetFloorId,
            request.BattleEvidence,
            request.ProjectedErosion,
            request.AlternateProjectedErosion,
            postEventHp,
            request.ActiveCodeErosion,
            request.Settings,
            request.PopupSnapshot.RunKind,
            request.PopupSnapshot.DifficultyErosionBonus
        );
        if (!projection.IsSafe)
        {
            pauseReason = projection.PauseReason;
            error = projection.Detail;
            return false;
        }

        if (!NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
                request.PopupSnapshot.MapId,
                request.TargetFloorId,
                projection,
                request.BattleEvidence,
                request.ActiveCodeErosion.CodeHash,
                out payload,
                out string payloadError
            ))
        {
            pauseReason = NetherPauseReason.UnknownMasterData;
            error = payloadError;
            return false;
        }
        return true;
    }

    private static NetherNativeActionResult DispatchOwnedCodePopup(
        NetherPlannedAction ownerParent,
        NetherPlannedAction settlement,
        NetherRuntimePopupContext popup,
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        NetherRuntimeCodeCandidatesResult candidates = _bridge.TryGetCodeCandidates();
        if (!candidates.IsSuccess)
            return NetherNativeActionResult.BindingUnavailable("owned-code-candidates:" + candidates.Detail);

        NetherRuntimeCodePolicyEvidenceResult evidence =
            _bridge.TryCaptureCodePolicyEvidence(snapshot, candidates, settings);
        if (!evidence.IsSuccess)
        {
            return NetherNativeActionResult.BindingUnavailable(
                "owned-code-policy-evidence:" + evidence.Detail
            );
        }
        NetherMonthlyCodeCollectionSnapshot? monthlySnapshot = BuildMonthlyCodeCollectionSnapshot(settings);
        NetherCodePolicyEvidence effectiveEvidence = monthlySnapshot != null
            ? evidence.Evidence! with { MonthlyCodeCollection = monthlySnapshot }
            : evidence.Evidence!;
        NetherCodeDecision decision = CodePolicy.Decide(
            new NetherCodePortfolio
            {
                CurrentCodes = NetherCodePartyCoverageProjection.Apply(
                    snapshot.Codes,
                    candidates.CurrentPartyCoverage
                ),
                Capacity = snapshot.CodeCapacity,
                ReloadCount = snapshot.CodeReloadCount,
                DecisionEpoch = popup.DecisionEpoch,
                IsMasterComplete = candidates.IsMasterComplete,
                LockedLane = _lockedCombatLane,
                RunKind = snapshot.RunKind,
                IsPendingHappeningOffer = snapshot.IsPendingHappeningOffer,
            },
            candidates.Candidates,
            settings,
            effectiveEvidence
        );
        AuditCodeDecision(
            snapshot,
            candidates.Candidates,
            decision,
            "owned",
            evidence.StrategyAudit
        );
        AuditMonthlyCollectionDecision(decision, settings, monthlySnapshot, candidates.Candidates, snapshot, "RuntimeFlow");
        if (decision.Kind == NetherCodeDecisionKind.Pause)
            return NetherNativeActionResult.BindingUnavailable("owned-code-policy:" + decision.PauseReason + ":" + decision.Detail);

        _lockedCombatLane = decision.LockedLane;
        if (decision.Kind == NetherCodeDecisionKind.Select)
            CapturePendingMonthlyBeforeOwned(snapshot, "RuntimeFlow");
        NetherPlannedAction action = decision.Kind == NetherCodeDecisionKind.Reload
            ? new NetherPlannedAction(NetherActionKind.ReloadCode)
            : decision.Kind == NetherCodeDecisionKind.Keep
                ? new NetherPlannedAction(NetherActionKind.KeepCode)
            : new NetherPlannedAction(NetherActionKind.SelectCode)
            {
                CodeId = decision.SelectedCodeId,
                ReplaceCodeId = decision.RemoveCodeId,
            };
        if (!NetherFloorActionTransactionComposer.TryCompose(
                ownerParent,
                settlement,
                popup,
                action,
                out NetherPlannedAction composed
            )
            || !State.TryReplacePendingFloorTransaction(ownerParent, composed))
        {
            return NetherNativeActionResult.BindingUnavailable(
                "owned-code-transaction-compose:"
                    + action.Kind + ":"
                    + settlement.FloorId
            );
        }

        NetherNativeActionResult native = _bridge.InvokeOwnedPopup(ownerParent, popup, action);
        if (native.Kind is not (NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed))
        {
            // Restore settlement so prior committed owned-popup stages are preserved without a dangling stage.
            State.TryRevertPendingFloorTransaction(composed, settlement);
        }
        if (native.Kind is NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed)
        {
            Audit(
                NetherDetailedAuditKind.Interactive,
                "transaction:" + ownerParent.FloorId + ":" + popup.Kind + ":" + action.Kind,
                new NetherDetailedAuditField("floorId", ownerParent.FloorId.ToString()),
                new NetherDetailedAuditField("popup", popup.Kind.ToString()),
                new NetherDetailedAuditField("action", action.Kind.ToString()),
                new NetherDetailedAuditField("codeId", action.CodeId.ToString()),
                new NetherDetailedAuditField("replaceCodeId", action.ReplaceCodeId.ToString()),
                new NetherDetailedAuditField("afterStatus", composed.ExpectedAfterStatus.ToString())
            );
        }
        return native;
    }

    private static void Reconcile()
    {
        if (_awaitingReconcileFloorSceneSnapshot)
        {
            if (!TryCaptureReadyFloorSceneSnapshot(
                    "reconcile-after-refresh",
                    out NetherSnapshot reboundSnapshot
                ))
            {
                return;
            }

            _awaitingReconcileFloorSceneSnapshot = false;
            CompleteReconcile(reboundSnapshot);
            return;
        }

        if (!TryCaptureReadyFloorSceneSnapshot("reconcile-before-refresh", out _))
            return;

        NetherReadOnlyReconcileStep refresh = ReadOnlyReconcileFlow.Pump();
        Audit(
            NetherDetailedAuditKind.Reconcile,
            "refresh:" + refresh.Kind + ":" + refresh.Detail,
            new NetherDetailedAuditField("state", refresh.Kind.ToString()),
            new NetherDetailedAuditField("detail", refresh.Detail)
        );
        if (refresh.Kind == NetherReadOnlyReconcileStepKind.Pending)
            return;
        if (refresh.Kind == NetherReadOnlyReconcileStepKind.BindingUnavailable)
        {
            _awaitingReconcileFloorSceneSnapshot = false;
            FailClosed(NetherPauseReason.BindingUnavailable, refresh.Detail);
            return;
        }
        if (refresh.Kind != NetherReadOnlyReconcileStepKind.Applied || refresh.Snapshot == null)
        {
            _awaitingReconcileFloorSceneSnapshot = false;
            FailClosed(NetherPauseReason.AmbiguousServerOutcome, refresh.Detail);
            return;
        }

        _awaitingReconcileFloorSceneSnapshot = true;
        if (!TryCaptureReadyFloorSceneSnapshot(
                "reconcile-after-refresh",
                out NetherSnapshot snapshot
            ))
        {
            return;
        }

        _awaitingReconcileFloorSceneSnapshot = false;
        CompleteReconcile(snapshot);
    }

    private static void CompleteReconcile(NetherSnapshot snapshot)
    {
        AuditSnapshot(snapshot, "reconcile");
        NetherProjectionObservation projection = ProjectionCalibration.Observe(snapshot);
        Audit(
            NetherDetailedAuditKind.Battle,
            "calibration:" + projection.IsDrift + ":" + projection.RequiresRebaseline + ":" + projection.Detail,
            new NetherDetailedAuditField("drift", projection.IsDrift.ToString()),
            new NetherDetailedAuditField("rebaseline", projection.RequiresRebaseline.ToString()),
            new NetherDetailedAuditField("detail", projection.Detail)
        );
        if (projection.IsDrift)
        {
            FailClosed(projection.PauseReason, projection.Detail);
            return;
        }
        if (projection.RequiresRebaseline)
            LogAction("projection-rebaseline", snapshot, projection.Detail);

        if (State.PendingAction == null || State.PreActionFingerprint == null)
        {
            State.ObserveStable(snapshot.Fingerprint);
            return;
        }

        // A same fingerprint cannot prove that the original controller did nothing: visual
        // close-only actions and a delayed response are indistinguishable here.  Pause rather
        // than replaying or marking it NotApplied.
        NetherPlannedAction pendingAction = State.PendingAction.Value;
        NetherSnapshot beforeSnapshot = State.PreActionSnapshot
            ?? BuildSnapshotFromFingerprint(State.PreActionFingerprint.Value, snapshot);
        NetherActionOutcome outcome = NetherActionReconcilePolicy.Evaluate(
            pendingAction,
            beforeSnapshot,
            snapshot
        );
        Audit(
            NetherDetailedAuditKind.Reconcile,
            "classification:" + pendingAction.Kind + ":" + outcome + ":" + snapshot.Fingerprint,
            new NetherDetailedAuditField("action", pendingAction.Kind.ToString()),
            new NetherDetailedAuditField("classification", outcome.ToString()),
            new NetherDetailedAuditField("floorId", snapshot.CurrentFloorId.ToString()),
            new NetherDetailedAuditField("beforeHpHash", beforeSnapshot.CharacterHpHash),
            new NetherDetailedAuditField("afterHpHash", snapshot.CharacterHpHash),
            new NetherDetailedAuditField("beforeErosion", beforeSnapshot.ErosionPoint.ToString()),
            new NetherDetailedAuditField("afterErosion", snapshot.ErosionPoint.ToString()),
            new NetherDetailedAuditField(
                "stageEntryErosion",
                pendingAction.PreStageErosionPoint?.ToString() ?? "-"
            ),
            new NetherDetailedAuditField(
                "expectedErosionDelta",
                pendingAction.HasExpectedErosionDelta
                    ? pendingAction.ExpectedErosionDelta.ToString()
                    : "-"
            ),
            new NetherDetailedAuditField("projectedErosion", pendingAction.ProjectedErosion.ToString()),
            new NetherDetailedAuditField("presentationCharacterId", pendingAction.TargetCharacterId.ToString()),
            new NetherDetailedAuditField(
                "expectedEffects",
                pendingAction.ExpectedEffects == null
                    ? "-"
                    : string.Join(
                        ",",
                        pendingAction.ExpectedEffects.Select(effect => effect == null
                            ? "null"
                            : (int)effect.Kind + ":" + effect.Amount)
                    )
            )
        );
        State.ObserveActionResult(snapshot.Fingerprint, outcome);
        if (State.Phase == NetherAutoClimbPhase.Paused)
        {
            ObserveBattleSettingsLeaseBoundary(
                BattleSettingsLifecycle.OnAutomationPause(),
                "ambiguous-reconcile",
                pauseEnabledState: false
            );
        }
    }

    private static void ObserveBattle()
    {
        if (State.PendingAction?.Kind != NetherActionKind.BattleSettlement)
        {
            FailClosedTerminal(NetherPauseReason.BattleLifecycleFault, "missing-battle-settlement-pending-action");
            return;
        }

        // Do not let a very fast/previously-loaded battle reach clear observation before the
        // exact battle-view accessor has acquired its scoped Auto/speed lease.  The lease is
        // intentionally deferred until this scene owner exists; after a successful acquire we
        // wait one frame before polling battle terminal tasks.
        if (State.IsEnabled
            && State.Phase == NetherAutoClimbPhase.AwaitingBattle
            && !BattleSettingsLifecycle.IsCurrentBattleLeaseSatisfied)
        {
            if (!BattleSettingsLifecycle.IsExactAccessorRegistered
                && !BattleSettingsLifecycle.BlocksRoute)
            {
                NetherNativeActionResult accessor = BattleAccessorWait.AwaitRegistration(
                    "battle-settings-accessor"
                );
                Audit(
                    NetherDetailedAuditKind.Lease,
                    "battle-entry-accessor:" + accessor.Kind + ":" + accessor.Detail,
                    new NetherDetailedAuditField("boundary", "battle-entry-accessor"),
                    new NetherDetailedAuditField("result", accessor.Kind.ToString()),
                    new NetherDetailedAuditField("phase", BattleSettingsLifecycle.LeasePhase.ToString()),
                    new NetherDetailedAuditField("runtimeState", BattleSettingsLifecycle.RuntimeState.ToString()),
                    new NetherDetailedAuditField("detail", accessor.Detail)
                );
                if (accessor.Kind == NetherNativeActionResultKind.BindingUnavailable)
                    PauseForBattleSettingsLease(accessor, "battle-entry-accessor-timeout");
                return;
            }
            if (!EnsureBattleLease())
                return;
            BattleAccessorWait.Clear();
            return;
        }

        NetherBattleSettlementStep step = BattleSettlementFlow.Pump();
        Audit(
            NetherDetailedAuditKind.Battle,
            "settlement:" + step.Kind + ":" + step.Detail,
            new NetherDetailedAuditField("step", step.Kind.ToString()),
            new NetherDetailedAuditField("detail", step.Detail),
            new NetherDetailedAuditField("pending", State.PendingAction?.Kind.ToString() ?? "none")
        );
        switch (step.Kind)
        {
            case NetherBattleSettlementStepKind.AwaitingBattle:
                return;
            case NetherBattleSettlementStepKind.AwaitingSettlement:
                // The coordinator returns AwaitingSettlement both for the clear/close edge and
                // for each subsequent GET-only poll.  Enter the state and restore the lease on
                // that edge exactly once; treating a pending refresh as a second transition
                // would turn an otherwise valid server wait into a terminal pause.
                bool enteringSettlement = State.Phase != NetherAutoClimbPhase.AwaitingBattleSettlement;
                if (enteringSettlement && !State.BeginBattleSettlement())
                {
                    FailClosedTerminal(NetherPauseReason.BattleLifecycleFault, "could-not-enter-battle-settlement");
                    return;
                }
                if (enteringSettlement
                    && !ObserveBattleSettingsLeaseBoundary(
                        BattleSettingsLifecycle.OnBattleClearOrClose(),
                        "battle-clear-or-close",
                        pauseEnabledState: State.IsEnabled
                    ))
                {
                    return;
                }
                return;
            case NetherBattleSettlementStepKind.AwaitingResultView:
                if (!_bridge.HasObservedNetherBattleResult)
                {
                    NetherNativeActionResult wait = NetherNativeActionResult.Started(
                        "awaiting-authoritative-native-battle-result-view"
                    );
                    Audit(
                        NetherDetailedAuditKind.Battle,
                        "result-view-settlement:" + wait.Kind + ":" + wait.Detail,
                        new NetherDetailedAuditField("step", step.Kind.ToString()),
                        new NetherDetailedAuditField("result", wait.Kind.ToString()),
                        new NetherDetailedAuditField("detail", wait.Detail),
                        new NetherDetailedAuditField("pending", State.PendingAction?.Kind.ToString() ?? "none")
                    );
                    return;
                }

                // Fresh native result characters and the datastore transition state are the
                // first post-clear authority. Capture them before this result-owned Code Offer
                // can change the Code portfolio used by battle-projection calibration.
                NetherRuntimeSnapshotResult resultSnapshot = _bridge.TryCaptureBattleResultCodeSnapshot();
                if (!resultSnapshot.IsSuccess || resultSnapshot.Snapshot == null)
                {
                    NetherNativeActionResult wait = BattleResultSettlementWait.AwaitRegistration(
                        "battle-result-settlement-snapshot"
                    );
                    Audit(
                        NetherDetailedAuditKind.Battle,
                        "result-view-settlement-snapshot:" + wait.Kind + ":" + resultSnapshot.Detail,
                        new NetherDetailedAuditField("step", step.Kind.ToString()),
                        new NetherDetailedAuditField("result", wait.Kind.ToString()),
                        new NetherDetailedAuditField("detail", resultSnapshot.Detail),
                        new NetherDetailedAuditField("pending", State.PendingAction?.Kind.ToString() ?? "none")
                    );
                    if (wait.Kind == NetherNativeActionResultKind.Started)
                        return;
                    FailClosedTerminal(
                        NetherPauseReason.BindingUnavailable,
                        "battle-result-settlement-snapshot:" + resultSnapshot.Detail + ":" + wait.Detail
                    );
                    return;
                }

                BattleResultSettlementWait.ObserveRegistration();
                NetherBattleSettlementStep resultSettlement = BattleSettlementFlow.SettleFromResultView(
                    resultSnapshot.Snapshot
                );
                Audit(
                    NetherDetailedAuditKind.Battle,
                    "result-view-settlement:" + resultSettlement.Kind + ":" + resultSettlement.Detail,
                    new NetherDetailedAuditField("step", resultSettlement.Kind.ToString()),
                    new NetherDetailedAuditField("detail", resultSettlement.Detail),
                    new NetherDetailedAuditField("pending", State.PendingAction?.Kind.ToString() ?? "none")
                );
                switch (resultSettlement.Kind)
                {
                    case NetherBattleSettlementStepKind.Settled:
                        BeginBattleResultContinuation();
                        return;
                    case NetherBattleSettlementStepKind.Unchanged:
                        FailClosedTerminal(
                            NetherPauseReason.BattleSettlementUnchanged,
                            "battle-result-settlement-unchanged:" + resultSettlement.Detail
                        );
                        return;
                    case NetherBattleSettlementStepKind.WrongTarget:
                        FailClosedTerminal(
                            NetherPauseReason.BattleSettlementWrongTarget,
                            "battle-result-settlement-wrong-target:" + resultSettlement.Detail
                        );
                        return;
                    case NetherBattleSettlementStepKind.ProjectionUnknown:
                        FailClosedTerminal(
                            resultSettlement.PauseReason == NetherPauseReason.None
                                ? NetherPauseReason.BattleProjectionUnknown
                                : resultSettlement.PauseReason,
                            "battle-result-projection-unknown:" + resultSettlement.Detail
                        );
                        return;
                    case NetherBattleSettlementStepKind.ProjectionDrift:
                        FailClosedTerminal(
                            resultSettlement.PauseReason == NetherPauseReason.None
                                ? NetherPauseReason.BattleProjectionDrift
                                : resultSettlement.PauseReason,
                            "battle-result-projection-drift:" + resultSettlement.Detail
                        );
                        return;
                    case NetherBattleSettlementStepKind.BindingUnavailable:
                        FailClosedTerminal(
                            NetherPauseReason.BindingUnavailable,
                            "battle-result-settlement-binding:" + resultSettlement.Detail
                        );
                        return;
                    default:
                        FailClosedTerminal(
                            NetherPauseReason.BattleLifecycleFault,
                            "battle-result-settlement-fault:" + resultSettlement.Detail
                        );
                        return;
                }
            case NetherBattleSettlementStepKind.Settled:
                if (step.Snapshot == null)
                {
                    FailClosedTerminal(NetherPauseReason.BattleSettlementWrongTarget, "battle-settlement-missing-authoritative-snapshot");
                    return;
                }
                BattleResultSettlementWait.Clear();
                BeginBattleResultContinuation();
                return;
            case NetherBattleSettlementStepKind.Unchanged:
                FailClosedTerminal(NetherPauseReason.BattleSettlementUnchanged, "battle-settlement-unchanged:" + step.Detail);
                return;
            case NetherBattleSettlementStepKind.WrongTarget:
                FailClosedTerminal(NetherPauseReason.BattleSettlementWrongTarget, "battle-settlement-wrong-target:" + step.Detail);
                return;
            case NetherBattleSettlementStepKind.ProjectionUnknown:
                FailClosedTerminal(
                    step.PauseReason == NetherPauseReason.None ? NetherPauseReason.BattleProjectionUnknown : step.PauseReason,
                    "battle-projection-unknown:" + step.Detail
                );
                return;
            case NetherBattleSettlementStepKind.ProjectionDrift:
                FailClosedTerminal(
                    step.PauseReason == NetherPauseReason.None ? NetherPauseReason.BattleProjectionDrift : step.PauseReason,
                    "battle-projection-drift:" + step.Detail
                );
                return;
            case NetherBattleSettlementStepKind.Canceled:
                FailClosedTerminal(NetherPauseReason.BattleLifecycleCanceled, "battle-lifecycle-canceled:" + step.Detail);
                return;
            case NetherBattleSettlementStepKind.SceneLost:
                FailClosedTerminal(NetherPauseReason.BattleSceneLost, step.Detail);
                return;
            case NetherBattleSettlementStepKind.BindingUnavailable:
                FailClosedTerminal(NetherPauseReason.BindingUnavailable, "battle-lifecycle-binding:" + step.Detail);
                return;
            default:
                FailClosedTerminal(NetherPauseReason.BattleLifecycleFault, "battle-lifecycle-fault:" + step.Detail);
                return;
        }
    }

    private static void BeginBattleResultContinuation()
    {
        BattleResultCodeFlow.Reset();
        BattleResultDiagnosticGate.Reset();
        if (!State.BeginBattleResultContinuation())
        {
            FailClosedTerminal(
                NetherPauseReason.BattleLifecycleFault,
                "could-not-enter-battle-result-continuation"
            );
            return;
        }
        // Pump immediately: on a fully initialized result view this selects/keeps the Code
        // before Next; otherwise the result owner has its own bounded readiness wait.
        ObserveBattleResultContinuation();
    }

    /// <summary>
    /// Exact BottomRightView.OnDestroy prefix boundary. The settings service is still valid,
    /// so restore and verify the user's original values before the native owner is destroyed.
    /// </summary>
    internal static void OnBattleSettingsAccessorDestroying()
    {
        if (!_initialized)
            return;
        NetherNativeActionResult restore = BattleSettingsLifecycle.OnBattleViewDestroying();
        LogDiagnostic(
            "runtime-lifecycle",
            new("action", "battle-settings-accessor-destroying"),
            new("enabled", State.IsEnabled.ToString()),
            new("phase", State.Phase.ToString()),
            new("leasePhase", BattleSettingsLifecycle.LeasePhase.ToString()),
            new("result", restore.Kind.ToString()),
            new("detail", restore.Detail)
        );
        ObserveBattleSettingsLeaseBoundary(
            restore,
            "native-accessor-destroying",
            pauseEnabledState: State.IsEnabled
        );
    }

    private static void ObserveRecoveredCodeOffer(NetherAutoClimbSettings? capturedSettings = null)
    {
        NetherRecoveredCodeOfferStep step = RecoveredCodeFlow.Pump(
            _bridge,
            capturedSettings ?? BuildSettings(),
            _lockedCombatLane,
            allowInvoke: State.IsEnabled
        );
        Audit(
            NetherDetailedAuditKind.Interactive,
            "recovered-code:" + step.Kind + ":" + step.Detail,
            new NetherDetailedAuditField("step", step.Kind.ToString()),
            new NetherDetailedAuditField("detail", step.Detail),
            new NetherDetailedAuditField("enabled", State.IsEnabled.ToString()),
            new NetherDetailedAuditField("action", step.Action?.Kind.ToString() ?? "none"),
            new NetherDetailedAuditField("codeId", step.Action?.CodeId.ToString() ?? "0"),
            new NetherDetailedAuditField("replaceCodeId", step.Action?.ReplaceCodeId.ToString() ?? "0"),
            new NetherDetailedAuditField("lane", step.LockedLane?.ToString() ?? "none")
        );
        string diagnosticSignature = step.Kind + "|" + step.Detail + "|"
            + State.IsEnabled + "|" + State.Phase + "|"
            + (step.Action?.Kind.ToString() ?? "none") + "|"
            + (step.Action?.CodeId.ToString() ?? "0") + "|"
            + (step.Action?.ReplaceCodeId.ToString() ?? "0");
        if (RecoveredCodeDiagnosticGate.ShouldEmit("controller", diagnosticSignature))
        {
            LogDiagnostic(
                "recovered-code",
                new("step", step.Kind.ToString()),
                new("detail", step.Detail),
                new("enabled", State.IsEnabled.ToString()),
                new("phase", State.Phase.ToString()),
                new("action", step.Action?.Kind.ToString() ?? "none"),
                new("codeId", step.Action?.CodeId.ToString() ?? "0"),
                new("replaceCodeId", step.Action?.ReplaceCodeId.ToString() ?? "0"),
                new("lane", step.LockedLane?.ToString() ?? "none"),
                new("hasSnapshot", (step.Snapshot != null).ToString())
            );
        }
        if (step.ReconcileDiagnostic is NetherRecoveredCodeReconcileDiagnostic reconcile)
            LogRecoveredCodeReconcile(reconcile);

        switch (step.Kind)
        {
            case NetherRecoveredCodeOfferStepKind.NoOffer:
            case NetherRecoveredCodeOfferStepKind.AwaitingPopup:
            case NetherRecoveredCodeOfferStepKind.AwaitingSnapshot:
            case NetherRecoveredCodeOfferStepKind.AwaitingNative:
            case NetherRecoveredCodeOfferStepKind.ReloadReady:
            case NetherRecoveredCodeOfferStepKind.AwaitingParent:
            case NetherRecoveredCodeOfferStepKind.AwaitingRefresh:
                return;
            case NetherRecoveredCodeOfferStepKind.CheckpointReady:
                if (step.Snapshot == null || step.Snapshot.Status != NetherSessionStatus.Sleep)
                {
                    FailClosed(
                        NetherPauseReason.BindingUnavailable,
                        "recovered-checkpoint-handoff-without-sleep-snapshot"
                    );
                    return;
                }
                _lockedCombatLane = step.LockedLane ?? _lockedCombatLane;
                AuditSnapshot(step.Snapshot, "recovered-checkpoint-handoff");
                LogSnapshotDiagnostic(step.Snapshot, "recovered-checkpoint-handoff");
                State.CompleteRecoveredCodeOffer(step.Snapshot.Fingerprint);
                if (State.Phase != NetherAutoClimbPhase.Stable)
                {
                    FailClosed(
                        NetherPauseReason.ContinueLifecycleFault,
                        "recovered-checkpoint-handoff-not-stable"
                    );
                    return;
                }
                PlanCheckpointBoundary(
                    step.Snapshot,
                    step.CapturedSettings ?? capturedSettings ?? BuildSettings(),
                    "recovered-code-parent",
                    existingCheckpointHandoffPrepared: true
                );
                return;
            case NetherRecoveredCodeOfferStepKind.Completed:
                if (step.Snapshot == null)
                {
                    FailClosed(
                        NetherPauseReason.BindingUnavailable,
                        "recovered-code-completed-without-snapshot"
                    );
                    return;
                }
                _lockedCombatLane = step.LockedLane ?? _lockedCombatLane;
                AuditSnapshot(step.Snapshot, "recovered-code-completed");
                LogSnapshotDiagnostic(step.Snapshot, "recovered-code-completed");
                State.CompleteRecoveredCodeOffer(step.Snapshot.Fingerprint);
                LogTransition("RECOVERED_CODE completed parent-terminal-and-get");
                return;
            case NetherRecoveredCodeOfferStepKind.CanceledBeforeInvoke:
                LogTransition("OFF recovered-code-canceled-before-invoke");
                return;
            case NetherRecoveredCodeOfferStepKind.CanceledAfterDrain:
                State.CompleteRecoveredCodeOfferCanceledAfterDrain();
                LogTransition("OFF recovered-code-canceled-after-native-drain");
                return;
            case NetherRecoveredCodeOfferStepKind.BindingUnavailable:
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "recovered-code-binding:" + step.Detail
                );
                return;
            default:
                FailClosed(
                    NetherPauseReason.ContinueLifecycleFault,
                    "recovered-code-fault:" + step.Detail
                );
                return;
        }
    }

    private static void ObserveBattleResultContinuation()
    {
        NetherAutoClimbSettings battleSettings = BuildSettings();
        NetherBattleResultCodeStep codeStep = BattleResultCodeFlow.Pump(
            _bridge,
            battleSettings,
            _lockedCombatLane,
            allowInvoke: State.IsEnabled,
            monthlyCodeCollection: BuildMonthlyCodeCollectionSnapshot(battleSettings),
            onConfirmedCodesAcquired: ids => RecordConfirmedMonthlyAcquisitionDelta(ids, "BattleResultCodeFlow")
        );
        NetherSnapshot? codeSnapshot = codeStep.Snapshot;
        IReadOnlyList<NetherCodeCandidate>? codeCandidates = codeStep.Candidates;
        NetherCodeDecision? codeDecision = codeStep.Decision;
        if (codeSnapshot != null && codeCandidates != null && codeDecision != null)
        {
            AuditCodeDecision(
                codeSnapshot,
                codeCandidates,
                codeDecision,
                "battle-result",
                codeStep.StrategyAudit
            );
        }
        Audit(
            NetherDetailedAuditKind.Interactive,
            "battle-result-code:" + codeStep.Kind + ":" + codeStep.Detail,
            new NetherDetailedAuditField("step", codeStep.Kind.ToString()),
            new NetherDetailedAuditField("detail", codeStep.Detail),
            new NetherDetailedAuditField("enabled", State.IsEnabled.ToString()),
            new NetherDetailedAuditField("action", codeStep.Action?.Kind.ToString() ?? "none"),
            new NetherDetailedAuditField("codeId", codeStep.Action?.CodeId.ToString() ?? "0"),
            new NetherDetailedAuditField("replaceCodeId", codeStep.Action?.ReplaceCodeId.ToString() ?? "0"),
            new NetherDetailedAuditField("lane", codeStep.LockedLane?.ToString() ?? "none")
        );
        string codeDiagnosticSignature = codeStep.Kind
            + "|"
            + codeStep.Detail
            + "|"
            + (codeStep.Action?.Kind.ToString() ?? "none")
            + "|"
            + (codeStep.Action?.CodeId.ToString() ?? "0")
            + "|"
            + (codeStep.Action?.ReplaceCodeId.ToString() ?? "0")
            + "|"
            + (codeStep.LockedLane?.ToString() ?? "none");
        if (BattleResultDiagnosticGate.ShouldEmit("code", codeDiagnosticSignature))
        {
            LogDiagnostic(
                "battle-result-code",
                new("step", codeStep.Kind.ToString()),
                new("detail", codeStep.Detail),
                new("enabled", State.IsEnabled.ToString()),
                new("action", codeStep.Action?.Kind.ToString() ?? "none"),
                new("codeId", codeStep.Action?.CodeId.ToString() ?? "0"),
                new("replaceCodeId", codeStep.Action?.ReplaceCodeId.ToString() ?? "0"),
                new("lane", codeStep.LockedLane?.ToString() ?? "none")
            );
        }
        switch (codeStep.Kind)
        {
            case NetherBattleResultCodeStepKind.AwaitingPopup:
            case NetherBattleResultCodeStepKind.AwaitingSnapshot:
            case NetherBattleResultCodeStepKind.AwaitingNative:
            case NetherBattleResultCodeStepKind.ReloadReady:
                return;
            case NetherBattleResultCodeStepKind.Completed:
                _lockedCombatLane = codeStep.LockedLane ?? _lockedCombatLane;
                break;
            case NetherBattleResultCodeStepKind.CanceledBeforeInvoke:
                if (!State.CancelBattleResultContinuationBeforeInvoke())
                {
                    FailClosedTerminal(
                        NetherPauseReason.BattleLifecycleCanceled,
                        "battle-result-code-cancel-state-mismatch:" + codeStep.Detail
                    );
                    return;
                }
                LogTransition("OFF battle-result-code-canceled-before-next");
                return;
            case NetherBattleResultCodeStepKind.BindingUnavailable:
                FailClosedTerminal(
                    NetherPauseReason.BindingUnavailable,
                    "battle-result-code-binding:" + codeStep.Detail
                );
                return;
            default:
                FailClosedTerminal(
                    NetherPauseReason.BattleLifecycleFault,
                    "battle-result-code-fault:" + codeStep.Detail
                );
                return;
        }

        NetherBattleResultContinuationStep step = _bridge.PollBattleResultContinuation(
            allowInvoke: State.IsEnabled
        );
        Audit(
            NetherDetailedAuditKind.Battle,
            "battle-result-continuation:" + step.Kind + ":" + step.Detail,
            new NetherDetailedAuditField("step", step.Kind.ToString()),
            new NetherDetailedAuditField("detail", step.Detail),
            new NetherDetailedAuditField("enabled", State.IsEnabled.ToString()),
            new NetherDetailedAuditField("phase", State.Phase.ToString()),
            new NetherDetailedAuditField("pending", State.PendingAction?.Kind.ToString() ?? "none")
        );
        string continuationDiagnosticSignature = step.Kind
            + "|"
            + step.Detail
            + "|"
            + State.Phase
            + "|"
            + (step.Snapshot != null);
        if (BattleResultDiagnosticGate.ShouldEmit(
                "continuation",
                continuationDiagnosticSignature
            ))
        {
            LogDiagnostic(
                "battle-result-continuation",
                new("step", step.Kind.ToString()),
                new("detail", step.Detail),
                new("enabled", State.IsEnabled.ToString()),
                new("phase", State.Phase.ToString()),
                new("hasSnapshot", (step.Snapshot != null).ToString())
            );
        }

        switch (step.Kind)
        {
            case NetherBattleResultContinuationStepKind.AwaitingView:
            case NetherBattleResultContinuationStepKind.AwaitingFloorRebind:
                return;
            case NetherBattleResultContinuationStepKind.Completed:
                if (step.Snapshot == null)
                {
                    FailClosedTerminal(
                        NetherPauseReason.BattleSettlementWrongTarget,
                        "battle-result-continuation-missing-rebound-snapshot"
                    );
                    return;
                }
                AuditSnapshot(step.Snapshot, "battle-result-floor-rebound");
                LogSnapshotDiagnostic(step.Snapshot, "battle-result-floor-rebound");
                if (!State.CompleteBattleResultContinuation(step.Snapshot.Fingerprint))
                {
                    FailClosedTerminal(
                        NetherPauseReason.BattleLifecycleFault,
                        "could-not-complete-battle-result-continuation"
                    );
                    return;
                }
                _pendingBattleProjection = null;
                BattleResultCodeFlow.Reset();
                BattleAccessorWait.Clear();
                LogTransition("BATTLE_RESULT_NEXT completed floor-rebound");
                return;
            case NetherBattleResultContinuationStepKind.CanceledBeforeInvoke:
                if (!State.CancelBattleResultContinuationBeforeInvoke())
                {
                    FailClosedTerminal(
                        NetherPauseReason.BattleLifecycleCanceled,
                        "battle-result-next-cancel-state-mismatch:" + step.Detail
                    );
                    return;
                }
                LogTransition("OFF battle-result-next-canceled-before-invoke");
                BattleResultCodeFlow.Reset();
                return;
            case NetherBattleResultContinuationStepKind.BindingUnavailable:
                FailClosedTerminal(
                    NetherPauseReason.BindingUnavailable,
                    "battle-result-next-binding:" + step.Detail
                );
                return;
            default:
                FailClosedTerminal(
                    NetherPauseReason.BattleLifecycleFault,
                    "battle-result-next-fault:" + step.Detail
                );
                return;
        }
    }

    private static void ObserveBattleIngress()
    {
        if (State.PendingAction is not NetherPlannedAction action
            || action.Kind is not (NetherActionKind.SelectFloor or NetherActionKind.SelectEventOption)
            || action.BattleProjection == null
            || State.Phase != NetherAutoClimbPhase.AwaitingBattleSceneHandoff)
        {
            BattleIngressFlow.Reset();
            FailClosedTerminal(
                NetherPauseReason.BattleLifecycleFault,
                "missing-battle-ingress-pending-action"
            );
            return;
        }

        NetherBattleIngressStep step = BattleIngressFlow.Pump();
        Audit(
            NetherDetailedAuditKind.Battle,
            "ingress:" + step.Kind + ":" + action.FloorId + ":" + step.Detail,
            new NetherDetailedAuditField("step", step.Kind.ToString()),
            new NetherDetailedAuditField("mapId", action.BattleProjection.MapId.ToString()),
            new NetherDetailedAuditField("floorId", action.FloorId.ToString()),
            new NetherDetailedAuditField("floorRegistered", _bridge.HasRegisteredFloorSelection.ToString()),
            new NetherDetailedAuditField("battleActive", _bridge.IsBattleActive.ToString()),
            new NetherDetailedAuditField("detail", step.Detail)
        );
        switch (step.Kind)
        {
            case NetherBattleIngressStepKind.AwaitingStart:
            case NetherBattleIngressStepKind.Reconciling:
                return;
            case NetherBattleIngressStepKind.Entered:
                if (step.Snapshot == null)
                {
                    FailClosedTerminal(
                        NetherPauseReason.BattleSettlementWrongTarget,
                        "battle-ingress-missing-authoritative-snapshot"
                    );
                    return;
                }

                bool stageMayMutateCodePortfolio = ActionMayMutateCodePortfolio(action);
                if (stageMayMutateCodePortfolio)
                {
                    // Authorized pre-battle CodeOffer/CodeTransform stage may legitimately mutate
                    // the active Abyss Code portfolio before battle entry; clear the pre-stage
                    // fingerprint expectation and re-validate strictly via TryBuildPopupBattleProjection below.
                    ProjectionCalibration.Clear();
                }
                else
                {
                    NetherProjectionObservation eventCalibration = ProjectionCalibration.Observe(step.Snapshot);
                    Audit(
                        NetherDetailedAuditKind.Battle,
                        "calibration:" + eventCalibration.IsDrift + ":" + eventCalibration.RequiresRebaseline + ":" + eventCalibration.Detail,
                        new NetherDetailedAuditField("step", "EventCalibration"),
                        new NetherDetailedAuditField("drift", eventCalibration.IsDrift.ToString()),
                        new NetherDetailedAuditField("rebaseline", eventCalibration.RequiresRebaseline.ToString()),
                        new NetherDetailedAuditField("detail", eventCalibration.Detail)
                    );
                    if (eventCalibration.IsDrift)
                    {
                        FailClosedTerminal(
                            NetherPauseReason.BattleProjectionDrift,
                            "battle-ingress-event-calibration:" + eventCalibration.Detail
                        );
                        return;
                    }
                }

                LogDiagnostic(
                    "battle-ingress",
                    new("action", "authoritative-battle-entered"),
                    new("mapId", step.Snapshot.MapId.ToString()),
                    new("floorId", step.Snapshot.CurrentFloorId.ToString()),
                    new("status", step.Snapshot.Status.ToString()),
                    new("floorRegistered", _bridge.HasRegisteredFloorSelection.ToString()),
                    new("enabled", State.IsEnabled.ToString())
                );
                State.ObserveActionResult(step.Snapshot.Fingerprint, NetherActionOutcome.Applied);
                if (!State.IsEnabled)
                {
                    _pendingBattleProjection = null;
                    return;
                }
                if (State.Phase != NetherAutoClimbPhase.Stable)
                {
                    FailClosedTerminal(
                        NetherPauseReason.BattleLifecycleFault,
                        "battle-ingress-did-not-reach-stable-boundary"
                    );
                    return;
                }
                if (stageMayMutateCodePortfolio)
                {
                    if (!SettingsGate.TryCapture(
                            BuildSettings(),
                            State.Phase,
                            out NetherAutoClimbSettings postStageSettings,
                            out NetherPauseReason postStageReason,
                            out string postStageDetail
                        ))
                    {
                        FailClosedTerminal(
                            postStageReason,
                            "battle-ingress-post-stage-settings:" + postStageDetail
                        );
                        return;
                    }
                    NetherActiveCodeErosionProjection postStageCodeErosion =
                        _bridge.TryCaptureActiveCodeErosionProjection();
                    NetherEventBattleEvidence? postStageBattleEvidence =
                        action.BattleProjection?.EventBattleEvidence ?? action.EventCommitment?.Battle;
                    if (!TryBuildPopupBattleProjection(
                            new PopupBattleProjectionRequest(
                                step.Snapshot,
                                step.Snapshot.CurrentFloorId,
                                step.Snapshot.ErosionPoint,
                                null,
                                0,
                                postStageBattleEvidence,
                                postStageCodeErosion,
                                postStageSettings
                            ),
                            out NetherBattleProjectionPayload? refreshedPayload,
                            out NetherPauseReason refreshedPauseReason,
                            out string refreshedError
                        ))
                    {
                        FailClosedTerminal(
                            refreshedPauseReason == NetherPauseReason.None
                                ? NetherPauseReason.BattleProjectionDrift
                                : refreshedPauseReason,
                            "battle-ingress-post-stage-projection:" + refreshedError
                        );
                        return;
                    }
                    _pendingBattleProjection = refreshedPayload;
                }
                BeginBattleWait(step.Snapshot);
                return;
            case NetherBattleIngressStepKind.WrongTarget:
                FailClosedTerminal(
                    NetherPauseReason.BattleSettlementWrongTarget,
                    "battle-ingress-wrong-target:" + step.Detail
                );
                return;
            case NetherBattleIngressStepKind.BindingUnavailable:
                FailClosedTerminal(
                    NetherPauseReason.BindingUnavailable,
                    "battle-ingress-binding:" + step.Detail
                );
                return;
            case NetherBattleIngressStepKind.Canceled:
                FailClosedTerminal(
                    NetherPauseReason.BattleLifecycleCanceled,
                    "battle-ingress-canceled:" + step.Detail
                );
                return;
            default:
                FailClosedTerminal(
                    NetherPauseReason.BattleLifecycleFault,
                    "battle-ingress-fault:" + step.Detail
                );
                return;
        }
    }

    private static void ObserveResult()
    {
        NetherNativeActionResult result = _bridge.PollResultFlow();
        if (result.Kind == NetherNativeActionResultKind.Started)
            return;
        if (result.Kind == NetherNativeActionResultKind.Completed)
        {
            if (State.Complete())
            {
                _finishResultOwnerGeneration = 0;
                ObserveBattleSettingsLeaseBoundary(
                    BattleSettingsLifecycle.OnLeaveNether(),
                    "nether-result-complete",
                    pauseEnabledState: false
                );
                LogTransition("COMPLETED native-result-succeeded");
            }
            return;
        }

        // Result failure/cancellation is never an infinitely pending scene transition.  Keep
        // player control and require an explicit fresh observation/recovery rather than
        // issuing another Result request from F12.
        FailClosed(
            result.Kind == NetherNativeActionResultKind.BindingUnavailable
                ? NetherPauseReason.BindingUnavailable
                : result.Detail.IndexOf("canceled", StringComparison.OrdinalIgnoreCase) >= 0
                    ? NetherPauseReason.ResultLifecycleCanceled
                    : NetherPauseReason.ResultLifecycleFault,
            "native-result:" + result.Detail
        );
    }

    private static void ObserveContinueSceneHandoff()
    {
        NetherContinueSceneStep step = ContinueSceneFlow.Pump();
        string diagnosticSignature = step.Kind + "|" + step.Detail + "|"
            + State.Phase + "|" + (State.PendingAction?.Kind ?? NetherActionKind.None);
        if (RecoveredCodeDiagnosticGate.ShouldEmit("continue-scene", diagnosticSignature))
        {
            LogDiagnostic(
                "continue-handoff",
                new("step", step.Kind.ToString()),
                new("detail", step.Detail),
                new("phase", State.Phase.ToString()),
                new("enabled", State.IsEnabled.ToString()),
                new("pending", (State.PendingAction?.Kind ?? NetherActionKind.None).ToString()),
                new("hasSnapshot", (step.Snapshot != null).ToString())
            );
        }
        switch (step.Kind)
        {
            case NetherContinueSceneStepKind.WaitForTeardown:
            case NetherContinueSceneStepKind.WaitForRebind:
            case NetherContinueSceneStepKind.Reconcile:
                return;
            case NetherContinueSceneStepKind.Complete:
                if (step.Snapshot != null)
                    LogAction("continue-handoff-complete", step.Snapshot, step.Detail);
                return;
            case NetherContinueSceneStepKind.Pause:
                // The runtime seam has already terminally cleared the Continue pending action
                // with an action-specific reason.  Preserve that reason rather than turning an
                // expected scene handoff into generic "not in Nether".
                FailClosed(
                    State.PauseReason == NetherPauseReason.None
                        ? NetherPauseReason.ContinueLifecycleFault
                        : State.PauseReason,
                    "continue-handoff:" + step.Detail
                );
                return;
            default:
                FailClosed(NetherPauseReason.ContinueLifecycleFault, "continue-handoff-invalid-step:" + step.Kind);
                return;
        }
    }

    private static void PlanStableBoundary()
    {
        if (!TryCaptureReadyFloorSceneSnapshot("stable", out NetherSnapshot snapshot))
            return;

        AuditSnapshot(snapshot, "stable");
        // A recovered start-status Code Offer is the foreground native owner.  At final Clear it
        // must finish before the same parent can advance into Result, so preserve this already
        // proven Stable adoption boundary instead of treating Clear as a completed handoff.
        bool recoveredForeground = _bridge.HasRecoveredCodeOffer;
        if (!recoveredForeground || snapshot.Status != NetherSessionStatus.Clear)
        {
            State.ObserveStable(snapshot.Fingerprint);
            if (State.Phase != NetherAutoClimbPhase.Stable)
                return;
        }

        if (!SettingsGate.TryCapture(
                BuildSettings(),
                State.Phase,
                out NetherAutoClimbSettings settings,
                out NetherPauseReason settingsReason,
                out string settingsDetail
            ))
        {
            FailClosed(settingsReason, settingsDetail);
            return;
        }

        NetherRuntimeStrategyEvidenceResult strategyEvidence =
            _bridge.TryCaptureStrategyEvidence(snapshot, settings);
        if (!strategyEvidence.IsSuccess)
        {
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "strategy-evidence-boundary:" + strategyEvidence.Detail
            );
            return;
        }

        if (recoveredForeground)
        {
            ActivePopupReadiness.Clear();
            ObserveRecoveredCodeOffer(settings);
            return;
        }

        // A resume/start-status Code Offer and its exact native parent already exist before
        // F12 owns any route mutation.  Finish that foreground transaction first even when a
        // crashed prior process left a battle-settings lease pending.  The lease gate remains
        // immediately below, so no new floor route or battle may start before exact recovery.
        if (!EnsureBattleSettingsLifecycleReady("stable-route-boundary"))
            return;

        PlanCheckpointBoundary(
            snapshot,
            settings,
            "stable",
            strategyAudit: strategyEvidence.Package!.EvidenceAudit
        );
    }

    private static bool TryCaptureReadyFloorSceneSnapshot(
        string boundary,
        out NetherSnapshot snapshot
    )
    {
        NetherFloorSceneSnapshotResult ready =
            _bridge.TryCaptureReadyFloorSceneSnapshot();
        if (ready.IsReady)
        {
            FloorSceneReadinessWait.ObserveRegistration();
            snapshot = ready.Snapshot!;
            // Every authoritative floor-scene confirmation is a branch boundary.  A changed
            // snapshot retires route-owned procurement before any new route/effect semantics run.
            _bridge.ObserveAuthoritativeRouteSnapshot(snapshot.Fingerprint);
            if (FloorSceneReadinessDiagnosticGate.ShouldEmit(boundary, ready.Detail))
            {
                LogDiagnostic(
                    "floor-scene-readiness",
                    new("boundary", boundary),
                    new("outcome", "ready"),
                    new("generation", ready.RuntimeGeneration.ToString()),
                    new("detail", ready.Detail)
                );
            }
            return true;
        }

        snapshot = null!;
        NetherNativeActionResult wait = FloorSceneReadinessWait.AwaitRegistration(
            "floor-scene-readiness"
        );
        string signature = wait.Kind + "|" + ready.RuntimeGeneration + "|" + ready.Detail;
        if (FloorSceneReadinessDiagnosticGate.ShouldEmit(boundary, signature))
        {
            LogDiagnostic(
                "floor-scene-readiness",
                new("boundary", boundary),
                new("outcome", wait.Kind.ToString()),
                new("generation", ready.RuntimeGeneration.ToString()),
                new("detail", ready.Detail)
            );
        }
        if (wait.Kind != NetherNativeActionResultKind.Started)
        {
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "floor-scene-readiness-timeout:"
                    + boundary
                    + ":"
                    + wait.Detail
                    + ":"
                    + ready.Detail
            );
        }
        return false;
    }

    private static void PlanCheckpointBoundary(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        string boundary,
        bool existingCheckpointHandoffPrepared = false,
        NetherStrategyEvidenceAudit? strategyAudit = null
    )
    {
        NetherCheckpointDecision checkpoint = CheckpointPolicy.Decide(snapshot, settings);
        int effectiveConfiguredMaxDepth = settings.EffectiveMaxDepth(snapshot.RunKind);
        Audit(
            NetherDetailedAuditKind.Checkpoint,
            "checkpoint-policy:" + boundary + ":" + snapshot.Fingerprint + ":" + effectiveConfiguredMaxDepth,
            new NetherDetailedAuditField("status", snapshot.Status.ToString()),
            new NetherDetailedAuditField("currentFloor", snapshot.FloorLevel.ToString()),
            new NetherDetailedAuditField("configuredMaxDepth", effectiveConfiguredMaxDepth.ToString()),
            new NetherDetailedAuditField("serverReachedFloor", snapshot.MaxFloorLevel.ToString()),
            new NetherDetailedAuditField("masterMaxDepth", snapshot.MasterMaxFloorLevel.ToString()),
            new NetherDetailedAuditField("effectiveMaxDepth", checkpoint.EffectiveMaxDepth.ToString()),
            new NetherDetailedAuditField("decision", checkpoint.Kind.ToString()),
            new NetherDetailedAuditField("detail", checkpoint.Detail)
        );
        bool pauseBeforeNewRoute = checkpoint.Kind == NetherCheckpointDecisionKind.PauseAtNonCheckpointTarget;
        switch (checkpoint.Kind)
        {
            case NetherCheckpointDecisionKind.StartRun:
                ExecuteNativeAction(
                    snapshot,
                    new NetherPlannedAction(NetherActionKind.StartRun)
                    {
                        FloorLevel = checkpoint.StartFloorLevel,
                        DifficultyLevel = checkpoint.DifficultyLevel,
                        TicketCount = checkpoint.TicketCount > 0 ? checkpoint.TicketCount : 1,
                        ExpectedBeforeStatus = NetherSessionStatus.NotPlayed,
                        ExpectedAfterStatus = NetherSessionStatus.Play,
                    },
                    "not-played-start"
                );
                return;
            case NetherCheckpointDecisionKind.Pause:
                FailClosed(checkpoint.PauseReason, checkpoint.Detail);
                return;
            case NetherCheckpointDecisionKind.PauseAtNonCheckpointTarget:
                // Reaching a configured non-checkpoint target prevents only the next route.
                // A battle or foreground native transaction already in progress still owns the
                // scene and must settle before automation can stop safely.
                break;
            case NetherCheckpointDecisionKind.AwaitResult:
                State.ObserveStable(snapshot.Fingerprint);
                return;
            case NetherCheckpointDecisionKind.ContinueOneTicket:
            case NetherCheckpointDecisionKind.FinishNormally:
                PlanCheckpoint(snapshot, checkpoint, existingCheckpointHandoffPrepared);
                return;
        }

        if (snapshot.Status == NetherSessionStatus.Battle || _bridge.IsBattleActive)
        {
            BeginBattleWait(snapshot);
            return;
        }

        // Wait is the server's modal state.  Choosing code from a stale owned-code list or
        // guessing a close action before its controller has registered would be unsafe.
        if (snapshot.Status == NetherSessionStatus.Wait)
        {
            if (!TryObserveStableForegroundPopup("wait", out NetherRuntimePopupResult popup))
                return;
            if (popup.IsSuccess)
            {
                PlanNativePopup(snapshot, settings, popup.Popup!);
                return;
            }
            FailClosed(
                popup.IsDefinitelyAbsent
                    ? NetherPauseReason.UnsupportedPopup
                    : NetherPauseReason.BindingUnavailable,
                "wait-popup:" + popup.Detail
            );
            return;
        }

        if (snapshot.Status == NetherSessionStatus.Play)
        {
            if (!TryObserveStableForegroundPopup("play", out NetherRuntimePopupResult foreground))
                return;
            if (foreground.IsSuccess)
            {
                NetherRuntimePopupContext popup = foreground.Popup!;
                if (popup.Kind == NetherRuntimePopupKind.CodeOverflowReplace
                    || (popup.HasRecoveredFloorEventTaskEvidence
                        && popup.OwnerAction == NetherActionKind.None
                        && popup.Kind is NetherRuntimePopupKind.Event
                            or NetherRuntimePopupKind.Recovery
                            or NetherRuntimePopupKind.Treasure))
                {
                    PlanNativePopup(snapshot, settings, popup);
                    return;
                }
                FailClosed(
                    NetherPauseReason.UnsupportedPopup,
                    "foreground-popup-blocks-play-route:"
                        + popup.Kind + ":owner=" + popup.OwnerAction
                        + ":generation=" + popup.OwnerGeneration
                        + ":sequence=" + popup.Sequence
                );
                return;
            }
            if (!foreground.IsDefinitelyAbsent)
            {
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "play-popup-mapping:" + foreground.Detail
                );
                return;
            }
            if (pauseBeforeNewRoute)
            {
                FailClosed(checkpoint.PauseReason, checkpoint.Detail);
                return;
            }
            PlanRoute(snapshot, settings, checkpoint.EffectiveMaxDepth, strategyAudit);
            return;
        }

        if (pauseBeforeNewRoute)
        {
            FailClosed(checkpoint.PauseReason, checkpoint.Detail);
            return;
        }

        FailClosed(NetherPauseReason.UnknownStatus, "unhandled-stable-status:" + snapshot.Status);
    }

    private static bool TryObserveStableForegroundPopup(
        string boundary,
        out NetherRuntimePopupResult popup
    )
    {
        popup = _bridge.TryGetActivePopup();
        if (!popup.IsPending)
        {
            ActivePopupReadiness.ObserveReady();
            return true;
        }

        // AbyssCodeSelectPopupController registers after InitializeView has synchronously set
        // _selectableMNetherCodeIds but before InitializeViewAsync has populated _model.  That exact controller is
        // already foreground authority, so neither a
        // Wait fail-closed nor a Play route may run behind it.  Preserve the stable boundary and
        // wait only for the bounded native initialization gap; no snapshot or mutation is
        // manufactured here.
        NetherRuntimePopupContext? pendingPopup = popup.Popup;
        NetherNativeActionResult wait = pendingPopup == null
            ? NetherNativeActionResult.BindingUnavailable(
                "native-active-code-popup-readiness-context-unavailable"
            )
            : ActivePopupReadiness.Await(
                NetherPopupReadinessIdentity.From(pendingPopup),
                "active-code-popup-readiness"
            );
        Audit(
            NetherDetailedAuditKind.Task,
            "active-popup-readiness:" + boundary + ":" + wait.Kind + ":" + popup.Detail,
            new NetherDetailedAuditField("boundary", boundary),
            new NetherDetailedAuditField("result", wait.Kind.ToString()),
            new NetherDetailedAuditField("detail", popup.Detail),
            new NetherDetailedAuditField("nativeDetail", wait.Detail),
            new NetherDetailedAuditField("runtimeGeneration", pendingPopup?.RuntimeGeneration.ToString() ?? "missing"),
            new NetherDetailedAuditField("owner", pendingPopup?.OwnerAction.ToString() ?? "missing"),
            new NetherDetailedAuditField("ownerGeneration", pendingPopup?.OwnerGeneration.ToString() ?? "missing"),
            new NetherDetailedAuditField("sequence", pendingPopup?.Sequence.ToString() ?? "missing")
        );
        if (wait.Kind != NetherNativeActionResultKind.Started)
        {
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "active-code-popup-readiness-timeout:"
                    + boundary
                    + ":"
                    + wait.Detail
                    + ":"
                    + popup.Detail
            );
        }
        return false;
    }

    private static void PlanNativePopup(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        NetherRuntimePopupContext popup
    )
    {
        Audit(
            NetherDetailedAuditKind.Interactive,
            "popup:" + popup.Kind + ":" + popup.OwnerGeneration + ":" + popup.Sequence,
            new NetherDetailedAuditField("kind", popup.Kind.ToString()),
            new NetherDetailedAuditField("owner", popup.OwnerAction.ToString()),
            new NetherDetailedAuditField("generation", popup.OwnerGeneration.ToString()),
            new NetherDetailedAuditField("sequence", popup.Sequence.ToString()),
            new NetherDetailedAuditField("floorId", snapshot.CurrentFloorId.ToString()),
            // The node identity that scopes every per-node evidence join for this popup. Zero
            // means no node was proven, so key-only joins stay fail-closed on shared event rows.
            new NetherDetailedAuditField("routeOwnedNodeId", popup.RouteOwnedNodeId.ToString()),
            new NetherDetailedAuditField("popupNodeId", popup.NodeId.ToString())
        );

        popup = ResolveCodeOverflowReplacePopup(snapshot, popup, settings);
        if (popup.Kind == NetherRuntimePopupKind.CodeOverflowReplace)
            CapturePendingMonthlyBeforeOwned(snapshot, "CodeOverflowReplace");
        NetherActiveCodeErosionProjection activeCodeErosion = _bridge.TryCaptureActiveCodeErosionProjection();
        NetherPopupDispatchDecision decision = NetherPopupDispatchPolicy.Decide(
            snapshot,
            popup,
            settings,
            activeCodeErosion,
            CaptureCodeTransformHardExclusions(snapshot, settings, popup.Kind)
        );
        AuditPopupOptionAudits(snapshot, popup, decision);
        switch (decision.Kind)
        {
            case NetherPopupDispatchKind.Code:
                PlanCodeSelection(snapshot, settings, popup.DecisionEpoch);
                return;
            case NetherPopupDispatchKind.NativeAction:
                NetherPlannedAction action = decision.Action;
                if (IsEventOptionBattleAction(action))
                {
                    if (!TryAttachEventOptionBattleProjection(
                            action,
                            new PopupBattleProjectionRequest(
                                snapshot,
                                snapshot.CurrentFloorId,
                                decision.ProjectedErosion,
                                decision.AlternateProjectedErosion,
                                decision.HpDelta,
                                action.EventCommitment?.Battle,
                                activeCodeErosion,
                                settings
                            ),
                            out action,
                            out _,
                            out NetherPauseReason battleProjPauseReason,
                            out string battleProjError
                        ))
                    {
                        FailClosed(
                            battleProjPauseReason == NetherPauseReason.None
                                ? NetherPauseReason.UnknownMasterData
                                : battleProjPauseReason,
                            "popup-battle-projection:" + battleProjError
                        );
                        return;
                    }
                }
                ExecuteNativeAction(
                    snapshot,
                    action,
                    "popup:" + popup.Kind + ":" + decision.Detail,
                    decision.HasEffectProjection
                        ? native =>
                        {
                            if (native.Kind is NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed)
                            {
                                ProjectionCalibration.Expect(new NetherEventDecision
                                {
                                    Kind = NetherEventDecisionKind.Select,
                                    ProjectedErosion = decision.ProjectedErosion,
                                    AlternateProjectedErosion = decision.AlternateProjectedErosion,
                                    HpDelta = decision.HpDelta,
                                    AllowsPartialActiveDeaths = decision.AllowsPartialActiveDeaths,
                                }, snapshot);
                            }
                        }
                        : null
                );
                return;
            case NetherPopupDispatchKind.AwaitNativeFlow:
                // Continue/return popups are driven by the already registered native
                // checkpoint sequence.  Do not synthesize a close or a raw API request.
                LogAction("popup-await:" + popup.Kind, snapshot, decision.Detail);
                return;
            default:
                FailClosed(decision.PauseReason, "popup:" + popup.Kind + ":" + decision.Detail);
                return;
        }
    }

    private static void PlanCheckpoint(
        NetherSnapshot snapshot,
        NetherCheckpointDecision checkpoint,
        bool existingCheckpointHandoffPrepared
    )
    {
        if (!NetherPreserveItemIdParser.TryParse(
                Config.CheckpointPreserveItemIds.Value,
                out HashSet<long> preserveIds,
                out string preserveError
            ))
        {
            FailClosed(NetherPauseReason.InvalidConfiguration, "nether-preserve-item-ids:" + preserveError);
            return;
        }

        // Native HandleGameClearedIfNeededAsync reads LockReward before any
        // RequestNetherContinueAsync.  A positive value creates the return popup, whose fresh
        // ContentModel list must match the live datastore preflight before OnConfirmAsync;
        // Finish transitions directly to result and carries no return selection information.

        // HandleStartEventByStatusAsync may already own the checkpoint popup before automation
        // starts. Continue and Finish are two callbacks of that same native parent, so both must
        // adopt it (or wait for its popup) before either is allowed to start another parent.
        if (!TryPrepareExistingCheckpointHandoff(
                ref snapshot,
                existingCheckpointHandoffPrepared
            ))
        {
            return;
        }

        NetherPlannedAction action;
        NetherContinuationTarget? continuationTarget = null;
        if (checkpoint.Kind == NetherCheckpointDecisionKind.ContinueOneTicket)
        {
            NetherContinuationTarget? target = snapshot.ContinuationTarget;
            continuationTarget = target;
            // The live server keeps continuance_floor_level as the prior paid-segment marker
            // (for example current floor 20 with marker 10). Continue installs the next map, but
            // it does not clear a floor: the authoritative current/completed floor therefore
            // remains 20 until the client selects a node on floor 21. Map/floor master IDs remain
            // an optional prediction and are still proven against the authoritative response.
            if (snapshot.FloorLevel <= 0)
            {
                FailClosed(
                    NetherPauseReason.UnknownMasterData,
                    "continue-entry-floor-invalid-before-native-mutation:current="
                        + snapshot.FloorLevel
                );
                return;
            }
            int expectedSegmentFloorLevel = snapshot.FloorLevel;

            action = new NetherPlannedAction(NetherActionKind.Continue)
            {
                TicketCount = checkpoint.TicketCount,
                TicketCost = 1,
                ExpectedMapId = target?.MapId ?? 0,
                ExpectedFloorId = target?.FloorId ?? 0,
                ExpectedSegmentFloorLevel = expectedSegmentFloorLevel,
                ReturnLockReward = snapshot.LockReward,
                ReturnPreserveItemIds = preserveIds.OrderBy(itemId => itemId).ToArray(),
            };
        }
        else
        {
            // Finish is deliberately not a Continue handoff: it reaches the independent
            // Result owner/scene path and never waits for a new segment rebind.
            action = new NetherPlannedAction(NetherActionKind.FinishAtCheckpoint);
        }
        Audit(
            NetherDetailedAuditKind.Checkpoint,
            "checkpoint:" + checkpoint.Kind + ":" + snapshot.MapId + ":" + snapshot.CurrentFloorId,
            new NetherDetailedAuditField("decision", checkpoint.Kind.ToString()),
            new NetherDetailedAuditField("action", action.Kind.ToString()),
            new NetherDetailedAuditField("ticketCount", action.TicketCount.ToString()),
            new NetherDetailedAuditField("lockReward", action.ReturnLockReward.ToString()),
            new NetherDetailedAuditField("preserveCount", action.ReturnPreserveItemIds.Count.ToString()),
            new NetherDetailedAuditField("targetSource", action.ExpectedMapId > 0 ? "local-master" : "server-assigned"),
            new NetherDetailedAuditField("expectedMapId", action.ExpectedMapId.ToString()),
            new NetherDetailedAuditField("expectedFloorId", action.ExpectedFloorId.ToString()),
            new NetherDetailedAuditField("expectedSegment", action.ExpectedSegmentFloorLevel.ToString()),
            new NetherDetailedAuditField("rawContinuanceFloor", snapshot.ContinuanceFloorLevel.ToString()),
            new NetherDetailedAuditField("masterPredictedSegment", continuationTarget?.SegmentFloorLevel.ToString() ?? "none"),
            new NetherDetailedAuditField("order", action.Kind == NetherActionKind.Continue ? "continue-preflight-return" : "finish-no-return")
        );
        ExecuteNativeAction(snapshot, action, "checkpoint");
    }

    private static bool TryPrepareExistingCheckpointHandoff(
        ref NetherSnapshot snapshot,
        bool existingCheckpointHandoffPrepared
    )
    {
        NetherRecoveredCheckpointObservation existingCheckpoint = existingCheckpointHandoffPrepared
            ? NetherRecoveredCheckpointObservation.NotObserved(
                "existing-checkpoint-handoff-already-prepared"
            )
            : _bridge.ObserveRecoveredCheckpoint();
        Audit(
            NetherDetailedAuditKind.Checkpoint,
            "checkpoint-existing-parent:" + existingCheckpoint.Kind + ":" + snapshot.Fingerprint,
            new NetherDetailedAuditField("outcome", existingCheckpoint.Kind.ToString()),
            new NetherDetailedAuditField("detail", existingCheckpoint.Detail),
            new NetherDetailedAuditField("status", snapshot.Status.ToString())
        );
        if (RecoveredCodeDiagnosticGate.ShouldEmit(
                "checkpoint-existing-parent",
                existingCheckpoint.Kind + "|" + existingCheckpoint.Detail
            ))
        {
            LogDiagnostic(
                "checkpoint-existing-parent",
                new("outcome", existingCheckpoint.Kind.ToString()),
                new("detail", existingCheckpoint.Detail),
                new("status", snapshot.Status.ToString()),
                new("floorLevel", snapshot.FloorLevel.ToString()),
                new("continuanceFloorLevel", snapshot.ContinuanceFloorLevel.ToString())
            );
        }

        if (existingCheckpoint.Kind == NetherRecoveredCheckpointObservationKind.Waiting)
        {
            NetherNativeActionResult wait = ExistingCheckpointWait.AwaitRegistration(
                "existing-checkpoint-popup"
            );
            if (wait.Kind != NetherNativeActionResultKind.Started)
            {
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "existing-checkpoint-wait:" + wait.Detail + ":" + existingCheckpoint.Detail
                );
            }
            return false;
        }
        if (existingCheckpoint.Kind == NetherRecoveredCheckpointObservationKind.BindingUnavailable)
        {
            ExistingCheckpointWait.Clear();
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "existing-checkpoint-observation:" + existingCheckpoint.Detail
            );
            return false;
        }
        if (existingCheckpoint.Kind != NetherRecoveredCheckpointObservationKind.Ready)
        {
            ExistingCheckpointWait.Clear();
            return true;
        }

        ExistingCheckpointWait.ObserveRegistration();
        if (existingCheckpoint.Snapshot == null
            || existingCheckpoint.Snapshot.Status != NetherSessionStatus.Sleep
            || existingCheckpoint.Snapshot.Fingerprint != snapshot.Fingerprint)
        {
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "existing-checkpoint-snapshot-changed-before-handoff"
            );
            return false;
        }
        NetherNativeActionResult handoff = _bridge.PrepareRecoveredCheckpointHandoff();
        if (handoff.Kind != NetherNativeActionResultKind.Completed)
        {
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "existing-checkpoint-handoff:" + handoff.Detail
            );
            return false;
        }
        snapshot = existingCheckpoint.Snapshot;
        return true;
    }

    private static void PlanCodeSelection(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        long decisionEpoch
    )
    {
        NetherRuntimeCodeCandidatesResult candidates = _bridge.TryGetCodeCandidates();
        if (!candidates.IsSuccess)
        {
            FailClosed(NetherPauseReason.UnknownMasterData, "code-candidates:" + candidates.Detail);
            return;
        }

        NetherRuntimeCodePolicyEvidenceResult evidence =
            _bridge.TryCaptureCodePolicyEvidence(snapshot, candidates, settings);
        if (!evidence.IsSuccess)
        {
            FailClosed(
                NetherPauseReason.BindingUnavailable,
                "code-policy-evidence:" + evidence.Detail
            );
            return;
        }
        NetherMonthlyCodeCollectionSnapshot? monthlySnapshot = BuildMonthlyCodeCollectionSnapshot(settings);
        NetherCodePolicyEvidence effectiveEvidence = monthlySnapshot != null
            ? evidence.Evidence! with { MonthlyCodeCollection = monthlySnapshot }
            : evidence.Evidence!;
        NetherCodeDecision decision = CodePolicy.Decide(
            new NetherCodePortfolio
            {
                CurrentCodes = NetherCodePartyCoverageProjection.Apply(
                    snapshot.Codes,
                    candidates.CurrentPartyCoverage
                ),
                Capacity = snapshot.CodeCapacity,
                ReloadCount = snapshot.CodeReloadCount,
                DecisionEpoch = decisionEpoch,
                IsMasterComplete = candidates.IsMasterComplete,
                LockedLane = _lockedCombatLane,
                RunKind = snapshot.RunKind,
                IsPendingHappeningOffer = snapshot.IsPendingHappeningOffer,
            },
            candidates.Candidates,
            settings,
            effectiveEvidence
        );
        AuditCodeDecision(
            snapshot,
            candidates.Candidates,
            decision,
            "direct",
            evidence.StrategyAudit
        );
        AuditMonthlyCollectionDecision(decision, settings, monthlySnapshot, candidates.Candidates, snapshot, "RecoveredCodeFlow");
        if (decision.Kind == NetherCodeDecisionKind.Pause)
        {
            FailClosed(decision.PauseReason, decision.Detail);
            return;
        }
        if (decision.Kind == NetherCodeDecisionKind.Keep)
        {
            // Keep is bound only as a child of the original SelectFloor parent.  A recovered
            // Wait session has no owner/parent UniTask to correlate with the generated cancel
            // sequence, so it remains fail-closed rather than calling b__13_0 bare.
            FailClosed(NetherPauseReason.BindingUnavailable, "code-keep-requires-owned-floor-parent:" + decision.Detail);
            return;
        }

        _lockedCombatLane = decision.LockedLane;
        if (decision.Kind == NetherCodeDecisionKind.Select)
            CapturePendingMonthlyBeforeOwned(snapshot, "RecoveredCodeFlow");

        NetherPlannedAction action = decision.Kind == NetherCodeDecisionKind.Reload
            ? new NetherPlannedAction(NetherActionKind.ReloadCode)
            : new NetherPlannedAction(NetherActionKind.SelectCode)
            {
                CodeId = decision.SelectedCodeId,
                ReplaceCodeId = decision.RemoveCodeId,
            };
        ExecuteNativeAction(snapshot, action, "code");
    }

    private static void PlanRoute(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        int effectiveMaxDepth,
        NetherStrategyEvidenceAudit? strategyAudit
    )
    {
        _bridge.BeginRouteReplan(snapshot.Fingerprint);
        NetherRuntimeRouteSafetyData runtimeSafety = _bridge.TryCaptureRouteSafety(snapshot);
        runtimeSafety = runtimeSafety with
        {
            // Recovery transform eligibility is captured in the same route epoch as the held
            // portfolio. The coordinator copies it into every selected-horizon branch proof,
            // and the bridge carries that proof through the final native pre-entry recapture.
            RecoveryTransformEligibility = CaptureRecoveryTransformEligibility(snapshot, settings),
        };
        _bridge.BindEventProcurementCommitments(runtimeSafety.EventProcurementCommitments);
        NetherRuntimeInteractivePreEntryInputsResult interactivePreEntry =
            _bridge.TryCaptureInteractivePreEntryInputs(snapshot, settings);
        // The first capture supplies exact Event options to the route-owned producer. If that
        // producer proves a same-branch Shop/Treasure procurement threshold, publish it and take
        // one fresh capture so the budget is enforced before popup semantics are considered.
        NetherAutoClimbRouteSafetyDecision preliminaryRoute = RouteSafetyWiring.Plan(
            snapshot,
            settings,
            effectiveMaxDepth,
            runtimeSafety,
            interactivePreEntry
        );
        bool hasNewRouteOwnedCommitment = preliminaryRoute.EventProcurementCommitments.Any(pair =>
            !runtimeSafety.EventProcurementCommitments.TryGetValue(pair.Key, out NetherEventProcurementBudget existing)
            || existing != pair.Value
        );
        if (hasNewRouteOwnedCommitment && preliminaryRoute.RouteIdentity is NetherRouteBranchIdentity preliminaryIdentity)
        {
            _bridge.CommitRouteOwnedEventProcurementCommitments(
                preliminaryIdentity,
                preliminaryRoute.EventProcurementCommitments
            );
            _bridge.BindEventProcurementCommitments(
                preliminaryRoute.EventProcurementCommitments
            );
            interactivePreEntry = _bridge.TryCaptureInteractivePreEntryInputs(snapshot, settings);
        }
        // The provisional route is only the source of pre-Battle Recovery proofs. Publish both
        // exact decisions before the mandatory fresh capture; each bound Recovery row and the
        // selected rank-five commitment must survive unchanged or fail closed.
        _bridge.BindRecoveryBranchSafetyProofs(preliminaryRoute.RecoveryBranchSafetyByPartId);
        _bridge.BindRankFiveKeyProcurement(preliminaryRoute.RankFiveKeyProcurement);
        interactivePreEntry = _bridge.TryCaptureInteractivePreEntryInputs(snapshot, settings);
        AuditRouteRuntimeInputs(snapshot, runtimeSafety);
        Audit(
            NetherDetailedAuditKind.Interactive,
            "preentry:" + interactivePreEntry.IsSuccess + ":" + interactivePreEntry.ByFloorNodeId.Count,
            new NetherDetailedAuditField("captured", interactivePreEntry.IsSuccess.ToString()),
            new NetherDetailedAuditField("floorInputs", interactivePreEntry.ByFloorNodeId.Count.ToString()),
            new NetherDetailedAuditField("detail", interactivePreEntry.Detail)
        );
        AuditInteractivePreEntryInputs(snapshot, interactivePreEntry);
        NetherAutoClimbRouteSafetyDecision routeDecision = RouteSafetyWiring.Plan(
            snapshot,
            settings,
            effectiveMaxDepth,
            runtimeSafety,
            interactivePreEntry
        );
        // Carry the provisional selected branch into one final native capture. Every Recovery
        // reachable before a new Battle must carry its exact deterministic proof and rank-five
        // decision; Recovery rows after a Battle are deferred to that Battle's fresh replan.
        // A known-unavailable random Transform remains option-local unless it is the selected exit.
        _bridge.BindRecoveryBranchSafetyProofs(routeDecision.RecoveryBranchSafetyByPartId);
        _bridge.BindRankFiveKeyProcurement(routeDecision.RankFiveKeyProcurement);
        if (routeDecision.Route.HasSelection
            && HasSelectedFutureInteractiveFloor(snapshot, routeDecision.Route))
        {
            NetherRuntimeInteractivePreEntryInputsResult finalInteractivePreEntry =
                _bridge.TryCaptureInteractivePreEntryInputs(snapshot, settings);
            Audit(
                NetherDetailedAuditKind.Interactive,
                "preentry-final:" + finalInteractivePreEntry.IsSuccess + ":"
                    + finalInteractivePreEntry.ByFloorNodeId.Count,
                new NetherDetailedAuditField("captured", finalInteractivePreEntry.IsSuccess.ToString()),
                new NetherDetailedAuditField("floorInputs", finalInteractivePreEntry.ByFloorNodeId.Count.ToString()),
                new NetherDetailedAuditField("detail", finalInteractivePreEntry.Detail)
            );
            AuditInteractivePreEntryInputs(snapshot, finalInteractivePreEntry);
            if (!finalInteractivePreEntry.IsSuccess)
            {
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "route-final-preentry-recapture:" + finalInteractivePreEntry.Detail
                );
                return;
            }
            if (!InteractiveHandoffCarriesSelectedProof(
                    snapshot,
                    routeDecision,
                    finalInteractivePreEntry,
                    out string proofHandoffError
                ))
            {
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "route-final-proof-handoff-mismatch:" + proofHandoffError
                );
                return;
            }

            NetherAutoClimbRouteSafetyDecision finalRouteDecision = RouteSafetyWiring.Plan(
                snapshot,
                settings,
                effectiveMaxDepth,
                runtimeSafety,
                finalInteractivePreEntry
            );
            if (!RouteHandoffMatches(routeDecision, finalRouteDecision, out string handoffError))
            {
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "route-final-handoff-mismatch:" + handoffError
                );
                return;
            }
            routeDecision = finalRouteDecision;
        }

        // The final route plan is the production owner of the exact pre-entry proof. Publish its
        // branch-local procurement state and horizon-refined pre-entry projection only after the
        // consistency gate, so live popups bind the exact horizon-safe option.
        if (routeDecision.EffectiveInteractivePreEntry is { IsSuccess: true } effectivePreEntry)
            _bridge.ApplyEffectiveInteractivePreEntry(effectivePreEntry);
        if (routeDecision.RouteIdentity is NetherRouteBranchIdentity routeIdentity)
        {
            _bridge.CommitRouteOwnedEventProcurementCommitments(
                routeIdentity,
                routeDecision.EventProcurementCommitments
            );
        }
        NetherRoutePlan route = routeDecision.Route;
        AuditRoute(snapshot, route, routeDecision.Context, strategyAudit);
        if (!route.HasSelection)
        {
            LogAction(
                "route-rejected",
                snapshot,
                string.Join(",", route.Audit
                    .Where(candidate => candidate.IsCandidate)
                    .Select(FormatRouteCandidateAudit))
            );
            FailClosed(route.PauseReason, "route:" + route.PauseDetail);
            return;
        }

        NetherFloorNode node = route.SelectedNode!;
        bool combatNode = node.NodeType is NetherFloorNodeType.Battle
            or NetherFloorNodeType.MiniBoss or NetherFloorNodeType.Boss;
        if (combatNode && routeDecision.IsCombatSelectionMissingProjection)
        {
            FailClosed(NetherPauseReason.UnknownMasterData, "route-selected-combat-without-projection-payload");
            return;
        }
        if (routeDecision.SelectFloorAction is not NetherPlannedAction action)
        {
            FailClosed(NetherPauseReason.UnknownMasterData, "route-selected-without-production-floor-action");
            return;
        }
        LogAction(
            "route-selected",
            snapshot,
            string.Join(",", route.Audit
                .Where(candidate => candidate.IsCandidate)
                .Select(FormatRouteCandidateAudit))
        );
        ExecuteNativeAction(snapshot, action, "route");
    }

    private static bool RouteHandoffMatches(
        NetherAutoClimbRouteSafetyDecision expected,
        NetherAutoClimbRouteSafetyDecision actual,
        out string detail
    )
    {
        detail = string.Empty;
        if (expected.Route.HasSelection != actual.Route.HasSelection)
        {
            detail = "selection-presence-changed";
            return false;
        }
        if (!expected.Route.SelectedPathNodeIds.SequenceEqual(actual.Route.SelectedPathNodeIds))
        {
            detail = "selected-path-changed";
            return false;
        }
        if (expected.Route.SelectedNode?.NodeId != actual.Route.SelectedNode?.NodeId)
        {
            detail = "selected-node-changed";
            return false;
        }
        if (expected.RouteIdentity != actual.RouteIdentity)
        {
            detail = "route-identity-changed";
            return false;
        }
        if (!Equals(expected.RecoveryTransformEligibility, actual.RecoveryTransformEligibility))
        {
            detail = "recovery-transform-eligibility-changed";
            return false;
        }
        if (expected.IsCombatSelectionMissingProjection != actual.IsCombatSelectionMissingProjection)
        {
            detail = "combat-projection-binding-changed";
            return false;
        }
        if (!Equals(expected.SelectedBattleProjection, actual.SelectedBattleProjection))
        {
            detail = "battle-projection-changed";
            return false;
        }
        if (!DictionaryValuesMatch(expected.EventProcurementCommitments, actual.EventProcurementCommitments)
            || !DictionaryValuesMatch(
                expected.RecoveryBranchSafetyByPartId,
                actual.RecoveryBranchSafetyByPartId
            )
            || !Equals(expected.RankFiveKeyProcurement, actual.RankFiveKeyProcurement))
        {
            detail = "selected-branch-proof-changed";
            return false;
        }
        return true;
    }

    private static bool HasSelectedFutureInteractiveFloor(
        NetherSnapshot snapshot,
        NetherRoutePlan route
    )
    {
        if (snapshot?.Floors == null || route?.SelectedPathNodeIds == null)
            return false;
        return route.SelectedPathNodeIds.Skip(1).Any(nodeId =>
        {
            NetherFloorNode? floor = snapshot.Floors.FirstOrDefault(candidate =>
                candidate != null && candidate.NodeId == nodeId
            );
            return floor != null
                && floor.NodeType is (
                    NetherFloorNodeType.Event
                    or NetherFloorNodeType.Recovery
                    or NetherFloorNodeType.Shop
                    or NetherFloorNodeType.Treasure
                    or NetherFloorNodeType.Roulette
                    or NetherFloorNodeType.GreedAltar
                )
                // Only Recovery requires a branch proof. Other interactive rows retain their
                // existing final-capture handoff even when a Battle precedes them.
                && (floor.NodeType != NetherFloorNodeType.Recovery
                    || !NetherRecoveryBranchProofScope.IsDeferredUntilBattleReplan(
                        snapshot,
                        route,
                        nodeId
                    ));
        });
    }

    private static bool InteractiveHandoffCarriesSelectedProof(
        NetherSnapshot snapshot,
        NetherAutoClimbRouteSafetyDecision expected,
        NetherRuntimeInteractivePreEntryInputsResult actual,
        out string detail
    )
    {
        detail = string.Empty;
        if (actual.SnapshotFingerprint != snapshot.Fingerprint)
        {
            detail = "snapshot-changed";
            return false;
        }

        Dictionary<long, NetherFloorNode> floors = (snapshot.Floors ?? Array.Empty<NetherFloorNode>())
            .Where(floor => floor != null && floor.NodeId > 0)
            .GroupBy(floor => floor.NodeId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        long currentNodeId = snapshot.CurrentNodeId > 0 ? snapshot.CurrentNodeId : snapshot.CurrentFloorId;
        long nodeId = expected.Route.SelectedNode?.NodeId ?? 0;
        if (floors.TryGetValue(nodeId, out NetherFloorNode? floor)
            && floor.NodeType == NetherFloorNodeType.Recovery)
        {
            if (!actual.ByFloorNodeId.TryGetValue(nodeId, out NetherRuntimeInteractivePreEntryCaptureResult? capture)
                || capture.Input == null
                || capture.Input.FloorNodeId != nodeId
                || !capture.Input.RequireCompleteRecoveryBranchSafety
                || !capture.Safety.IsSafe
                || !DictionaryValuesMatch(
                    expected.RecoveryBranchSafetyByPartId,
                    capture.Input.RecoveryBranchSafetyByPartId
                )
                || expected.RecoveryBranchSafetyByPartId.Count == 0)
            {
                detail = "selected-recovery-proof-absent-or-mismatched:" + nodeId;
                return false;
            }
            // The exact dictionary was matched above. Rest and Purification are the two
            // deterministic proofs required by the complete Recovery policy. Transform is a
            // random optional branch: it may be known unavailable (for example, no owned Code)
            // without invalidating a safe deterministic choice. If Transform were the selected
            // exit, the final pre-entry safety evaluation above would already require it to be
            // authoritative before it could be safe.
            if (!HasAuthoritativeDeterministicRecoveryProofs(
                    capture.Input.RecoveryBranchSafetyByPartId
                ))
            {
                detail = "selected-recovery-deterministic-proof-not-authoritative:" + nodeId;
                return false;
            }
        }

        bool carriesRankFiveDecision = expected.RankFiveKeyProcurement.HasMandatoryObjective
            || expected.RankFiveKeyProcurement.Commitment != null;
        if (carriesRankFiveDecision
            && !actual.ByFloorNodeId.Values.Any(capture =>
                capture.Input != null
                && Equals(capture.Input.RankFiveKeyProcurement, expected.RankFiveKeyProcurement)))
        {
            detail = "rank-five-decision-absent-or-mismatched";
            return false;
        }

        // The route path must retain its native current-node prefix. The prefix is already entered
        // context for rank-five evaluation, but it remains part of the branch identity and stale
        // handoff guard.
        if (expected.Route.SelectedPathNodeIds.Count < 2
            || expected.Route.SelectedPathNodeIds[0] != currentNodeId)
        {
            detail = "current-node-prefix-changed";
            return false;
        }
        return true;
    }

    private static bool HasAuthoritativeDeterministicRecoveryProofs(
        IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence>? proofs
    )
    {
        if (proofs == null)
            return false;

        bool hasRest = false;
        bool hasPurification = false;
        foreach (NetherRecoveryBranchSafetyEvidence? proof in proofs.Values)
        {
            if (proof == null)
                continue;
            switch (proof.BranchKind)
            {
                case NetherRecoveryBranchKind.Rest:
                    hasRest = true;
                    if (!proof.IsAuthoritative)
                        return false;
                    break;
                case NetherRecoveryBranchKind.Purification:
                    hasPurification = true;
                    if (!proof.IsAuthoritative)
                        return false;
                    break;
            }
        }
        return hasRest && hasPurification;
    }

    private static bool DictionaryValuesMatch<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue> expected,
        IReadOnlyDictionary<TKey, TValue> actual
    ) where TKey : notnull
    {
        if (expected == null || actual == null || expected.Count != actual.Count)
            return false;
        foreach ((TKey key, TValue value) in expected)
        {
            if (!actual.TryGetValue(key, out TValue? actualValue)
                || !EqualityComparer<TValue>.Default.Equals(value, actualValue))
            {
                return false;
            }
        }
        return true;
    }

    private static void BeginBattleWait(NetherSnapshot snapshot)
    {
        NetherBattleProjectionPayload? entryProjection = _pendingBattleProjection;
        int hardErosionLimit = snapshot.RunKind == NetherRunKind.Nether2
            ? Math.Clamp(BuildSettings().EffectiveErosionLimit(NetherRunKind.Nether2), 1, 999) + 1
            : 100;
        if (entryProjection == null
            || entryProjection.MapId != snapshot.MapId
            || entryProjection.FloorId != snapshot.CurrentFloorId
            || entryProjection.PreBattleErosion < 0
            || entryProjection.PreBattleErosion >= hardErosionLimit
            || string.IsNullOrEmpty(entryProjection.CodeHash)
            || string.IsNullOrEmpty(entryProjection.ProjectionIdentity))
        {
            FailClosedTerminal(NetherPauseReason.UnknownMasterData, "battle-entry-projection-unavailable-or-wrong-target");
            return;
        }

        // The native battle tasks prove only that clear/close has ended.  The contract is
        // settled exclusively by the exact GET-only refresh in BattleSettlementFlow; do not
        // infer success from the task completing or issue a second battle request.
        var action = new NetherPlannedAction(NetherActionKind.BattleSettlement)
        {
            BattleSettlement = new NetherBattleSettlementContract(
                EntryMapId: snapshot.MapId,
                EntryFloorId: snapshot.CurrentFloorId,
                EntryStatus: NetherSessionStatus.Battle,
                ExpectedMapId: snapshot.MapId,
                ExpectedFloorId: snapshot.CurrentFloorId,
                ExpectedStatus: entryProjection.ExpectedSettlementStatus,
                ProjectionIdentity: entryProjection.ProjectionIdentity
            )
            {
                EntryProjection = entryProjection,
            },
        };
        Audit(
            NetherDetailedAuditKind.Battle,
            "entry-projection:" + entryProjection.ProjectionIdentity,
            new NetherDetailedAuditField("mapId", entryProjection.MapId.ToString()),
            new NetherDetailedAuditField("floorId", entryProjection.FloorId.ToString()),
            new NetherDetailedAuditField("preErosion", entryProjection.PreBattleErosion.ToString()),
            new NetherDetailedAuditField("projectedMin", entryProjection.ProjectedMinimumErosion.ToString()),
            new NetherDetailedAuditField("projectedMax", entryProjection.ProjectedMaximumErosion.ToString()),
            new NetherDetailedAuditField("expectedSettlementStatus", entryProjection.ExpectedSettlementStatus.ToString()),
            new NetherDetailedAuditField("codeHash", entryProjection.CodeHash),
            new NetherDetailedAuditField("identity", entryProjection.ProjectionIdentity)
        );
        if (!State.TryBegin(action, snapshot) || !BattleSettlementFlow.Begin(action, snapshot))
        {
            FailClosedTerminal(NetherPauseReason.BattleLifecycleFault, "could-not-begin-battle-settlement");
            return;
        }
        _pendingBattleProjection = null;
        BattleAccessorWait.Clear();
        BattleResultSettlementWait.Clear();
        LogAction("await-battle-settlement", snapshot, action.BattleSettlement.ProjectionIdentity);
    }

    private static bool EnsureBattleLease()
    {
        if (BattleSettingsLifecycle.LeasePhase == NetherBattleSettingsLeasePhase.Forced)
            return true;
        NetherNativeActionResult lease = BattleSettingsLifecycle.OnBattleEnter();
        if (lease.Kind == NetherNativeActionResultKind.Completed)
            return true;

        PauseForBattleSettingsLease(lease, "battle-entry");
        return false;
    }

    private static void ExecuteReturnSelection(NetherSnapshot snapshot, NetherReturnItemSelection selection)
    {
        NetherPlannedAction action = new(NetherActionKind.SelectReturnItems);
        if (!State.TryBegin(action, snapshot))
        {
            FailClosed(NetherPauseReason.AmbiguousServerOutcome, "could-not-begin-return-selection");
            return;
        }

        HandleInvocationResult(
            snapshot,
            action,
            _bridge.SelectReturnItems(selection.Items),
            "return-items:" + string.Join(",", selection.Audit)
        );
    }

    private static void ExecuteNativeAction(
        NetherSnapshot snapshot,
        NetherPlannedAction action,
        string boundary,
        Action<NetherNativeActionResult>? afterInvoke = null
    )
    {
        if (action.Kind == NetherActionKind.Continue)
        {
            ExecuteContinueNativeAction(snapshot, action, boundary);
            return;
        }

        if (!State.TryBegin(action, snapshot))
        {
            FailClosed(NetherPauseReason.AmbiguousServerOutcome, "could-not-begin:" + action.Kind);
            return;
        }

        if (action.Kind == NetherActionKind.FinishAtCheckpoint)
        {
            long ownerGeneration = _bridge.CurrentRuntimeGeneration;
            if (ownerGeneration <= 0)
            {
                State.ObserveActionResult(snapshot.Fingerprint, NetherActionOutcome.NotApplied);
                FailClosed(
                    NetherPauseReason.BindingUnavailable,
                    "finish-owner-generation-unavailable-before-native-invocation"
                );
                return;
            }
            _finishResultOwnerGeneration = ownerGeneration;
        }

        if (action.Kind == NetherActionKind.SelectFloor)
        {
            _pendingBattleProjection = action.BattleProjection;
            if (!RuntimeFlow.BeginFloorParent(action)
                || !_bridge.BeginFloorParent(action, RuntimeFlow.Generation))
            {
                RuntimeFlow.TerminateParent();
                _pendingBattleProjection = null;
                State.ObserveActionResult(snapshot.Fingerprint, NetherActionOutcome.NotApplied);
                FailClosed(NetherPauseReason.BindingUnavailable, "floor-parent-owner-registration-unavailable");
                return;
            }
        }
        else if (IsEventOptionBattleAction(action) && action.BattleProjection != null)
        {
            _pendingBattleProjection = action.BattleProjection;
            _bridge.ExpectBattleStart();
        }
        NetherNativeActionResult native = _bridge.Invoke(action);
        if (action.Kind == NetherActionKind.SelectFloor
            && native.Kind is not (NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed))
        {
            _bridge.TerminateFloorParent();
            RuntimeFlow.TerminateParent();
            _pendingBattleProjection = null;
        }
        else if (IsEventOptionBattleAction(action)
            && action.BattleProjection != null
            && native.Kind is not (NetherNativeActionResultKind.Started or NetherNativeActionResultKind.Completed))
        {
            _pendingBattleProjection = null;
            _bridge.CancelBattleStartObservation();
        }
        afterInvoke?.Invoke(native);
        HandleInvocationResult(snapshot, action, native, boundary);
    }

    private static void ExecuteContinueNativeAction(
        NetherSnapshot snapshot,
        NetherPlannedAction action,
        string boundary
    )
    {
        if (action.TicketCount != 1 || action.TicketCost != 1)
        {
            FailClosed(NetherPauseReason.InvalidConfiguration, "continue-requires-exact-one-ticket-nonboost");
            return;
        }

        // This is intentionally before State.TryBegin/TryBeginContinueSceneHandoff/Invoke.
        // A pause here proves that no native parent task and therefore no native API chain has
        // been started for an incomplete carry-out contract.
        NetherCheckpointReturnPreflightDecision preflight = _bridge.PreflightContinueReturn(action);
        Audit(
            NetherDetailedAuditKind.Checkpoint,
            "continue-preflight:" + preflight.Kind + ":" + preflight.SelectionLimit + ":" + preflight.ExpectedPristineHash,
            new NetherDetailedAuditField("result", preflight.Kind.ToString()),
            new NetherDetailedAuditField("selectionLimit", preflight.SelectionLimit.ToString()),
            new NetherDetailedAuditField("wholeEntries", preflight.WholeEntrySelection.Count.ToString()),
            new NetherDetailedAuditField("pristineHash", preflight.ExpectedPristineHash),
            new NetherDetailedAuditField("detail", preflight.Detail)
        );
        if (!CheckpointReturnPreflight.CanStartNativeContinueParent(preflight))
        {
            FailClosed(
                preflight.PauseReason == NetherPauseReason.None
                    ? NetherPauseReason.UnknownMasterData
                    : preflight.PauseReason,
                "continue-return-preflight:" + preflight.Detail
            );
            return;
        }
        action = action with
        {
            ReturnLockReward = preflight.SelectionLimit,
            ReturnPreflightSelectionLimit = preflight.SelectionLimit,
            ReturnExpectedPristineHash = preflight.ExpectedPristineHash,
            ReturnPreflightWholeEntrySelection = preflight.WholeEntrySelection,
        };

        if (!State.TryBegin(action, snapshot))
        {
            FailClosed(NetherPauseReason.AmbiguousServerOutcome, "could-not-begin:continue");
            return;
        }
        if (!_bridge.TryBeginContinueSceneHandoff(out long ownerGeneration)
            || !ContinueSceneFlow.Begin(action, snapshot, ownerGeneration))
        {
            State.ObserveActionResult(snapshot.Fingerprint, NetherActionOutcome.NotApplied);
            FailClosed(NetherPauseReason.BindingUnavailable, "continue-handoff-owner-generation-unavailable");
            return;
        }

        NetherNativeActionResult native = _bridge.Invoke(action);
        LogAction(boundary + ":" + action.Kind, snapshot, native.Detail);
        switch (native.Kind)
        {
            case NetherNativeActionResultKind.Started:
            case NetherNativeActionResultKind.Completed:
                // The exact checkpoint parent still owns terminal evidence.  Do not convert
                // invocation return into generic reconciliation before teardown/rebind.
                return;
            case NetherNativeActionResultKind.Rejected:
                ContinueSceneFlow.Reset();
                State.ObserveActionResult(snapshot.Fingerprint, NetherActionOutcome.NotApplied);
                return;
            case NetherNativeActionResultKind.BindingUnavailable:
                ContinueSceneFlow.Reset();
                FailClosed(NetherPauseReason.BindingUnavailable, native.Detail);
                return;
            default:
                ContinueSceneFlow.Reset();
                FailClosedTerminal(NetherPauseReason.ContinueLifecycleFault, "continue-native-invocation:" + native.Detail);
                return;
        }
    }

    private static void HandleInvocationResult(
        NetherSnapshot snapshot,
        NetherPlannedAction action,
        NetherNativeActionResult native,
        string boundary
    )
    {
        LogAction(boundary + ":" + action.Kind, snapshot, native.Detail);
        switch (native.Kind)
        {
            case NetherNativeActionResultKind.Started:
                return;
            case NetherNativeActionResultKind.Completed:
                if (action.Kind == NetherActionKind.FinishAtCheckpoint)
                {
                    BeginFinishResultHandoff(native.Detail);
                    return;
                }
                if (IsEventOptionBattleAction(action) && action.BattleProjection != null)
                {
                    TryBeginBattleSceneHandoff(action, native.Detail);
                    return;
                }
                State.ObserveUnknownOutcome();
                return;
            case NetherNativeActionResultKind.UnknownOutcome:
                if (action.Kind == NetherActionKind.FinishAtCheckpoint)
                {
                    FailClosedTerminal(
                        NetherPauseReason.ResultLifecycleFault,
                        "finish-parent-terminal-unproven:" + native.Detail
                    );
                    return;
                }
                State.ObserveUnknownOutcome();
                return;
            case NetherNativeActionResultKind.BindingUnavailable:
                FailClosed(NetherPauseReason.BindingUnavailable, native.Detail);
                return;
            case NetherNativeActionResultKind.Rejected:
                State.ObserveActionResult(snapshot.Fingerprint, NetherActionOutcome.NotApplied);
                if (action.Kind == NetherActionKind.FinishAtCheckpoint)
                    _finishResultOwnerGeneration = 0;
                return;
            default:
                FailClosed(NetherPauseReason.AmbiguousServerOutcome, native.Detail);
                return;
        }
    }

    private static void FailClosed(NetherPauseReason reason, string detail)
    {
        _awaitingReconcileFloorSceneSnapshot = false;
        BattleResultSettlementWait.Clear();
        ActivePopupReadiness.Clear();
        if (State.Phase != NetherAutoClimbPhase.Paused)
            State.Pause(reason, detail);
        ProjectionCalibration.Clear();
        ObserveBattleSettingsLeaseBoundary(
            BattleSettingsLifecycle.OnAutomationPause(),
            "pause:" + reason,
            pauseEnabledState: false
        );
        LogTransition("PAUSED " + reason + ":" + detail);
        LogDiagnostic(
            "pause",
            new("terminal", "False"),
            new("reason", reason.ToString()),
            new("detail", detail),
            new("phase", State.Phase.ToString()),
            new("pending", (State.PendingAction?.Kind ?? NetherActionKind.None).ToString())
        );
    }

    private static void FailClosedTerminal(NetherPauseReason reason, string detail)
    {
        _awaitingReconcileFloorSceneSnapshot = false;
        _finishResultOwnerGeneration = 0;
        // Unlike an ordinary pause, a terminal battle fault must invalidate the pending
        // action evidence.  Re-enabling F12 cannot replay or reconcile a task after the
        // native scene/controller that owned it has faulted, been canceled, or disappeared.
        BattleIngressFlow.Reset();
        BattleSettlementFlow.TerminateForSceneLoss();
        BattleAccessorWait.Clear();
        BattleResultSettlementWait.Clear();
        ActivePopupReadiness.Clear();
        State.TerminatePendingAndPause(reason, detail);
        ProjectionCalibration.Clear();
        ObserveBattleSettingsLeaseBoundary(
            BattleSettingsLifecycle.OnAutomationPause(),
            "terminal-pause:" + reason,
            pauseEnabledState: false
        );
        LogTransition("PAUSED terminal " + reason + ":" + detail);
        LogDiagnostic(
            "pause",
            new("terminal", "True"),
            new("reason", reason.ToString()),
            new("detail", detail),
            new("phase", State.Phase.ToString())
        );
    }

    private static void PumpBattleSettingsLeaseRetry()
    {
        NetherBattleSettingsLeaseRetryPumpResult retry = BattleSettingsLifecycle.PumpUpdate();
        if (!retry.Attempted || retry.Result is not NetherNativeActionResult result)
            return;

        ObserveBattleSettingsLeaseBoundary(result, "scheduled-restore-retry", pauseEnabledState: State.IsEnabled);
    }

    private static bool EnsureBattleSettingsLifecycleReady(string boundary)
    {
        if (!BattleSettingsLifecycle.BlocksRoute)
            return true;

        PauseForBattleSettingsLease(
            BattleSettingsLifecycle.IsExactAccessorRegistered
                ? NetherNativeActionResult.UnknownOutcome(
                    "battle-settings-lease-recovery-pending:"
                    + BattleSettingsLifecycle.RuntimeState
                    + ":"
                    + BattleSettingsLifecycle.LeasePhase
                )
                : NetherNativeActionResult.BindingUnavailable("native-battle-settings-accessor-unregistered"),
            boundary
        );
        return false;
    }

    private static bool ObserveBattleSettingsLeaseBoundary(
        NetherNativeActionResult result,
        string boundary,
        bool pauseEnabledState
    )
    {
        Audit(
            NetherDetailedAuditKind.Lease,
            "lease:" + boundary + ":" + result.Kind + ":" + result.Detail,
            new NetherDetailedAuditField("boundary", boundary),
            new NetherDetailedAuditField("result", result.Kind.ToString()),
            new NetherDetailedAuditField("phase", BattleSettingsLifecycle.LeasePhase.ToString()),
            new NetherDetailedAuditField("runtimeState", BattleSettingsLifecycle.RuntimeState.ToString()),
            new NetherDetailedAuditField("detail", result.Detail)
        );
        if (result.Kind == NetherNativeActionResultKind.Completed)
        {
            LogTransition("LEASE " + boundary + " completed:" + result.Detail);
            return true;
        }

        LogTransition("LEASE " + boundary + " " + result.Kind + ":" + result.Detail);
        if (pauseEnabledState && State.IsEnabled)
            PauseForBattleSettingsLease(result, boundary);
        return false;
    }

    private static void PauseForBattleSettingsLease(NetherNativeActionResult result, string boundary)
    {
        NetherPauseReason reason = result.Kind == NetherNativeActionResultKind.BindingUnavailable
            ? NetherPauseReason.BindingUnavailable
            : NetherPauseReason.BattleSettingsLeaseFault;
        string detail = "battle-settings-lease:" + boundary + ":" + result.Detail;
        ActivePopupReadiness.Clear();
        if (State.Phase != NetherAutoClimbPhase.Paused)
            State.Pause(reason, detail);
        ProjectionCalibration.Clear();
        LogTransition("PAUSED " + reason + ":" + detail);
        LogDiagnostic(
            "pause",
            new("terminal", "False"),
            new("reason", reason.ToString()),
            new("detail", detail),
            new("phase", State.Phase.ToString()),
            new("leasePhase", BattleSettingsLifecycle.LeasePhase.ToString()),
            new("leaseRuntime", BattleSettingsLifecycle.RuntimeState.ToString())
        );
    }

    private static NetherSnapshot BuildSnapshotFromFingerprint(
        NetherSnapshotFingerprint fingerprint,
        NetherSnapshot? fallback = null
    ) => new()
    {
        Status = fingerprint.Status,
        NetherId = fingerprint.NetherId,
        MapId = fingerprint.MapId,
        CurrentFloorId = fingerprint.CurrentFloorId,
        CurrentNodeId = fingerprint.CurrentNodeId,
        FloorLevel = fingerprint.FloorLevel,
        FloorIndex = fingerprint.FloorIndex,
        ErosionPoint = fingerprint.ErosionPoint,
        TicketCount = fingerprint.TicketCount,
        FreePlayStack = fallback?.FreePlayStack ?? 0,
        TreasureKeyCount = fingerprint.TreasureKeyCount,
        NetherGold = fingerprint.NetherGold,
        CodeReloadCount = fingerprint.CodeReloadCount,
        LockReward = fingerprint.LockReward,
        RunKind = fallback?.RunKind ?? NetherRunKind.Nether1,
        CharacterHpHash = fingerprint.CharacterHpHash,
        CodeHash = fingerprint.CodeHash,
        MapHash = fingerprint.MapHash,
    };

    private static NetherAutoClimbSettings BuildSettings() => new()
    {
        MaxDepth = Config.NetherAutoClimbMaxDepth.Value,
        ResearchMaxDepth = Config.NetherAutoClimbResearchMaxDepth.Value,
        StrategyMode = Config.NetherAutoClimbStrategyMode.Value,
        ResearchPrimaryFamily = Config.NetherAutoClimbResearchPrimaryFamily.Value,
        ResearchSecondaryFamily = Config.NetherAutoClimbResearchSecondaryFamily.Value,
        SoftErosionLimit = Config.NetherAutoClimbSoftErosionLimit.Value,
        MinimumCharacterHpPermille = Config.NetherAutoClimbMinimumCharacterHpPermille.Value,
        CombatLane = Config.NetherAutoClimbCombatLane.Value,
        CodeReloadReserve = Config.NetherAutoClimbCodeReloadReserve.Value,
        TreasureMode = Config.NetherAutoClimbTreasureMode.Value,
        ShopMode = Config.NetherAutoClimbShopMode.Value,
        EquipmentRecoveryCodeTransformEnabled =
            Config.NetherAutoClimbEquipmentRecoveryCodeTransformEnabled.Value,
        MonthlyCodeCollectionEnabled =
            Config.NetherAutoClimbMonthlyCodeCollectionEnabled.Value,
        DetailedLogging = Config.NetherAutoClimbDetailedLogging.Value,
        Nether2MaxDepth = Config.Nether2MaximumDepth.Value,
        Nether2DifficultyLevel = Config.Nether2DifficultyLevel.Value,
        Nether2MaxErosionLimit = Config.Nether2MaxErosionLimit.Value,
        Nether2TreasureMode = Config.Nether2TreasureMode.Value,
    };

    private static void TryStartMonthlyMissionSync(
        NetherAutoClimbSettings settings,
        string reason,
        bool resetCooldown
    )
    {
        if (!settings.MonthlyCodeCollectionEnabled)
            return;
        if (settings.StrategyMode == NetherStrategyMode.Research)
        {
            if (!_loggedResearchMonthlyIgnore)
            {
                _loggedResearchMonthlyIgnore = true;
                Logger.Info(
                    "[F12][AutoNether] MonthlyCodeCollectionEnabled is ignored in Research strategy mode."
                );
            }
            return;
        }
        if (resetCooldown)
            MonthlyMissionBridge.ResetCooldown();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        MonthlyCodeStore.EnsureLoaded(now);
        if (!MonthlyMissionBridge.CanBegin(now))
            return;
        if (MonthlyMissionBridge.TryBegin(now, out string detail))
        {
            LogDiagnostic(
                "monthly-mission-sync",
                new("outcome", "started"),
                new("reason", reason),
                new("syncGeneration", MonthlyMissionBridge.SyncGeneration.ToString()),
                new("detail", detail)
            );
        }
    }

    private static void PumpMonthlyMissionSync()
    {
        if (!Config.NetherAutoClimbMonthlyCodeCollectionEnabled.Value)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        FlushPendingMonthlyDelta();

        if (MonthlyMissionBridge.IsInFlight)
        {
            NetherMonthlyMissionPollResult poll = MonthlyMissionBridge.Poll(
                now,
                MonthlyCodeStore.AcquiredCodeIds,
                MonthlyCodeStore.SessionProvisionalAcquiredCodeIds
            );
            if (poll.State == NetherMonthlyMissionSyncState.InFlight)
                return;

            if (poll.State == NetherMonthlyMissionSyncState.Completed && poll.Input != null)
            {
                long previousTermId = MonthlyCodeStore.TermId;
                int provisionalCount = MonthlyCodeStore.SessionProvisionalAcquiredCodeIds.Count;
                NetherMonthlyCodeCollectionSnapshot updated = MonthlyCodeStore.ApplyMissionSync(poll.Input);
                if (previousTermId != updated.TermId)
                {
                    LogDiagnostic(
                        "monthly-ledger-reset",
                        new("previousTermId", previousTermId.ToString()),
                        new("newTermId", updated.TermId.ToString()),
                        new("provisionalMergedCount", provisionalCount.ToString()),
                        new("reason", previousTermId == 0 ? "initial-sync" : "term-changed")
                    );
                }
                LogDiagnostic(
                    "monthly-mission-sync",
                    new("outcome", "ok"),
                    new("syncGeneration", poll.SyncGeneration.ToString()),
                    new("termId", updated.TermId.ToString()),
                    new("hasAuthoritativeTerm", updated.HasAuthoritativeTerm.ToString()),
                    new("codexCount", updated.CodexAvailable ? updated.CodexOwnedCodeIds.Count.ToString() : "unavailable"),
                    new("rush", FormatFamilyProgress(updated.GetFamilyProgress(NetherCodeFamily.Rush))),
                    new("impact", FormatFamilyProgress(updated.GetFamilyProgress(NetherCodeFamily.Impact))),
                    new("safe", FormatFamilyProgress(updated.GetFamilyProgress(NetherCodeFamily.Safe))),
                    new("risk", FormatFamilyProgress(updated.GetFamilyProgress(NetherCodeFamily.Risk))),
                    new("detail", poll.Detail)
                );
            }
            else if (poll.State is NetherMonthlyMissionSyncState.Faulted
                or NetherMonthlyMissionSyncState.TimedOut
                or NetherMonthlyMissionSyncState.Cancelled)
            {
                LogDiagnostic(
                    "monthly-mission-sync",
                    new("outcome", poll.State.ToString().ToLowerInvariant()),
                    new("syncGeneration", poll.SyncGeneration.ToString()),
                    new("detail", poll.Detail)
                );
            }
            return;
        }

        MonthlyCodeStore.EnsureLoaded(now);
        if (State.IsEnabled && !MonthlyCodeStore.HasAuthoritativeTerm && MonthlyMissionBridge.CanBegin(now))
        {
            TryStartMonthlyMissionSync(BuildSettings(), "term-missing-or-expired", resetCooldown: false);
        }
    }

    private static NetherMonthlyCodeCollectionSnapshot? BuildMonthlyCodeCollectionSnapshot(
        NetherAutoClimbSettings settings
    )
    {
        if (!settings.MonthlyCodeCollectionEnabled)
            return null;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        (bool codexAvailable, IReadOnlyCollection<long> codexIds) =
            NetherMonthlyMissionBridge.TryReadPermanentCodexCodeIds();
        return MonthlyCodeStore.BuildSnapshot(now, codexAvailable, codexIds);
    }

    private static void CapturePendingMonthlyBeforeOwned(NetherSnapshot snapshot, string sourceFlow)
    {
        if (!Config.NetherAutoClimbMonthlyCodeCollectionEnabled.Value)
            return;
        _pendingMonthlyBeforeOwnedIds = NetherMonthlyCodeCollectionMapper.CapturePositiveOwnedIds(snapshot?.Codes);
        _pendingMonthlySourceFlow = sourceFlow;
    }

    private static void FlushPendingMonthlyDelta()
    {
        HashSet<long>? beforeOwned = _pendingMonthlyBeforeOwnedIds;
        if (beforeOwned == null)
            return;
        NetherRuntimeSnapshotResult after = _bridge.TryCaptureSnapshot();
        if (!after.IsSuccess || after.Snapshot?.Codes == null)
            return;

        List<long> delta = NetherMonthlyCodeCollectionMapper.ComputeNewAcquisitionDelta(
            beforeOwned,
            after.Snapshot.Codes
        );
        string sourceFlow = _pendingMonthlySourceFlow;
        ClearPendingMonthlyDelta();
        if (delta.Count > 0)
        {
            RecordConfirmedMonthlyAcquisitionDelta(delta, sourceFlow, after.Snapshot.Codes);
        }
    }

    private static void RecordConfirmedMonthlyAcquisitionDelta(
        IReadOnlyCollection<long> codeIds,
        string sourceFlow,
        IReadOnlyList<NetherCodeState>? codes = null
    )
    {
        if (!Config.NetherAutoClimbMonthlyCodeCollectionEnabled.Value || codeIds == null || codeIds.Count == 0)
            return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (MonthlyCodeStore.RecordAcquiredCodes(codeIds, now))
        {
            string families = FormatRecordedFamilies(codeIds, codes);
            LogDiagnostic(
                "monthly-code-recorded",
                new("sourceFlow", sourceFlow),
                new("codes", string.Join(",", codeIds)),
                new("family", families),
                new("termId", MonthlyCodeStore.HasAuthoritativeTerm ? MonthlyCodeStore.TermId.ToString() : "provisional"),
                new("acquiredCount", MonthlyCodeStore.AcquiredCodeIds.Count.ToString())
            );
        }
    }

    private static void ClearPendingMonthlyDelta()
    {
        _pendingMonthlyBeforeOwnedIds = null;
        _pendingMonthlySourceFlow = string.Empty;
    }

    private static void AuditMonthlyCollectionDecision(
        NetherCodeDecision decision,
        NetherAutoClimbSettings settings,
        NetherMonthlyCodeCollectionSnapshot? snapshot,
        IReadOnlyList<NetherCodeCandidate>? candidates,
        NetherSnapshot? currentSnapshot,
        string sourceFlow
    )
    {
        if (!settings.MonthlyCodeCollectionEnabled || decision.DecisionTier != NetherCodeDecisionTier.MonthlyCodeCollection)
            return;
        NetherCodeFamily family = ResolveCodeFamily(decision.SelectedCodeId, candidates, currentSnapshot?.Codes);
        string collectionStatus = snapshot != null && decision.SelectedCodeId > 0
            ? snapshot.ClassifyNovelty(decision.SelectedCodeId).ToString()
            : "unknown";
        NetherMonthlyFamilyProgress familyProgress = snapshot != null
            ? snapshot.GetFamilyProgress(family)
            : NetherMonthlyFamilyProgress.Unknown(family);
        string remaining = familyProgress.Tier == NetherMonthlyMissionTier.Incomplete
            ? familyProgress.RemainingToNextMilestone.ToString()
            : "n/a";
        string evictionBucket = decision.RemoveCodeId > 0
            ? ResolveEvictionBucket(decision.RemoveCodeId, currentSnapshot?.Codes, snapshot)
            : "none";
        LogDiagnostic(
            "monthly-collection-decision",
            new("sourceFlow", sourceFlow),
            new("kind", decision.Kind.ToString()),
            new("decisionTier", decision.DecisionTier.ToString()),
            new("selectedCodeId", decision.SelectedCodeId.ToString()),
            new("family", family.ToString()),
            new("collectionStatus", collectionStatus),
            new("remainingToNextMilestone", remaining),
            new("removeCodeId", decision.RemoveCodeId.ToString()),
            new("evictionBucket", evictionBucket),
            new("hasAuthoritativeTerm", (snapshot?.HasAuthoritativeTerm ?? false).ToString()),
            new("detail", decision.Detail)
        );
    }

    private static string FormatFamilyProgress(NetherMonthlyFamilyProgress progress) =>
        $"{progress.CurrentProgress}/{progress.NextMilestone}/{progress.MaxMilestone}/{progress.Tier}";

    private static NetherCodeFamily ResolveCodeFamily(
        long codeId,
        IReadOnlyList<NetherCodeCandidate>? candidates,
        IReadOnlyList<NetherCodeState>? codes
    )
    {
        if (codeId <= 0)
            return NetherCodeFamily.Unknown;
        if (candidates != null)
        {
            foreach (NetherCodeCandidate candidate in candidates)
            {
                if (candidate != null && candidate.CodeId == codeId && candidate.Family != NetherCodeFamily.Unknown)
                    return candidate.Family;
            }
        }
        if (codes != null)
        {
            foreach (NetherCodeState code in codes)
            {
                if (code != null && code.CodeId == codeId && code.Family != NetherCodeFamily.Unknown)
                    return code.Family;
            }
        }
        return NetherCodeFamily.Unknown;
    }

    private static string FormatRecordedFamilies(
        IReadOnlyCollection<long> codeIds,
        IReadOnlyList<NetherCodeState>? codes
    )
    {
        if (codes == null || codes.Count == 0)
            return "unknown";
        var list = new List<string>(codeIds.Count);
        foreach (long id in codeIds)
            list.Add(ResolveCodeFamily(id, null, codes).ToString());
        return string.Join(",", list);
    }

    private static string ResolveEvictionBucket(
        long removeCodeId,
        IReadOnlyList<NetherCodeState>? codes,
        NetherMonthlyCodeCollectionSnapshot? snapshot
    )
    {
        if (codes == null || snapshot == null)
            return "unknown";
        NetherCodeFamily family = ResolveCodeFamily(removeCodeId, null, codes);
        if (family == NetherCodeFamily.Unknown)
            return "unknown";
        NetherMonthlyFamilyProgress progress = snapshot.GetFamilyProgress(family);
        if (progress.Tier == NetherMonthlyMissionTier.Claimed)
            return "claimed-family";
        if (progress.Tier == NetherMonthlyMissionTier.EligibleToClaim)
            return "eligible-to-claim-family";
        return progress.Tier == NetherMonthlyMissionTier.Incomplete
            ? "incomplete-family"
            : "unknown";
    }

    private static NetherRuntimePopupContext ResolveCodeOverflowReplacePopup(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup,
        NetherAutoClimbSettings settings
    )
    {
        if (popup.Kind != NetherRuntimePopupKind.CodeOverflowReplace
            || popup.OverflowAfterCodeId <= 0
            || popup.OverflowReplaceCodeId > 0)
        {
            return popup;
        }
        IReadOnlyList<NetherCodeState> removableCodes = (snapshot.Codes ?? Array.Empty<NetherCodeState>())
            .Where(code => code != null
                && code.CodeId > 0
                && code.CodeId != popup.OverflowAfterCodeId
                && (popup.RemovableReplaceCodeIds == null
                    || popup.RemovableReplaceCodeIds.Contains(code.CodeId)))
            .ToArray();
        if (removableCodes.Count == 0)
            return popup;
        var removablePortfolio = new NetherCodePortfolio
        {
            CurrentCodes = removableCodes,
            Capacity = snapshot.CodeCapacity,
            ReloadCount = snapshot.CodeReloadCount,
            IsMasterComplete = true,
            RunKind = snapshot.RunKind,
            IsPendingHappeningOffer = snapshot.IsPendingHappeningOffer,
            LockedLane = _lockedCombatLane,
        };
        NetherRuntimeCodePolicyEvidenceResult policyEvidence =
            _bridge.TryCaptureCodePolicyEvidence(
                snapshot,
                new NetherRuntimeCodeCandidatesResult(Array.Empty<NetherCodeCandidate>(), true, string.Empty),
                settings
            );
        long removeCodeId = CodePolicy.DecideForcedOverflowReplacement(
            removablePortfolio,
            popup.OverflowAfterCodeId,
            settings,
            policyEvidence.IsSuccess && policyEvidence.Evidence != null
                ? policyEvidence.Evidence
                : new NetherCodePolicyEvidence()
        );
        return popup with { OverflowReplaceCodeId = removeCodeId };
    }

    private static NetherCodeTransformHardExclusionEvidence CaptureCodeTransformHardExclusions(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings,
        NetherRuntimePopupKind popupKind
    )
    {
        if (popupKind != NetherRuntimePopupKind.Recovery)
        {
            return NetherCodeTransformHardExclusionEvidence.Unknown(
                "code-transform-not-at-recovery-option-boundary"
            );
        }
        NetherCodeCandidate[] heldCandidates = snapshot.Codes
            .Where(code => code != null)
            .Select(code => new NetherCodeCandidate(
                code.CodeId,
                code.Family,
                code.AbilityLevel
            )
            {
                IsKnown = code.IsKnown,
                EffectSemanticsKnown = code.EffectSemanticsKnown,
                Category = code.Category,
                Rarity = code.Rarity,
                Power = code.Power,
                MasterEffectType = code.MasterEffectType,
                EffectParameter1 = code.EffectParameter1,
                EffectParameter2 = code.EffectParameter2,
                EffectParameter3 = code.EffectParameter3,
                AbilityAssetId = code.AbilityAssetId,
                PartyCoverageKnown = code.PartyCoverageKnown,
                PartyCoverage = code.PartyCoverage,
                IsHappening = code.IsHappening,
            })
            .ToArray();
        bool heldMasterComplete = heldCandidates.Length == snapshot.Codes.Count
            && heldCandidates.All(code => code.IsKnown && code.CodeId > 0)
            && heldCandidates.Select(code => code.CodeId).Distinct().Count()
                == heldCandidates.Length;
        NetherRuntimeCodePolicyEvidenceResult policyEvidence =
            _bridge.TryCaptureCodePolicyEvidence(
                snapshot,
                new NetherRuntimeCodeCandidatesResult(
                    heldCandidates,
                    heldMasterComplete,
                    heldMasterComplete ? string.Empty : "held-code-master-incomplete"
                ),
                settings
            );
        return policyEvidence.IsSuccess
            ? NetherCodeTransformHardExclusionMapper.Map(
                snapshot,
                policyEvidence.Evidence!,
                snapshot.RunKind,
                settings.EffectiveErosionLimit(snapshot.RunKind)
            )
            : NetherCodeTransformHardExclusionEvidence.Unknown(
                "code-transform-held-policy-evidence:" + policyEvidence.Detail
            );
    }

    private static NetherCodeTransformEligibilityEvidence CaptureRecoveryTransformEligibility(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        NetherCodeTransformHardExclusionEvidence hardExclusions =
            CaptureCodeTransformHardExclusions(snapshot, settings, NetherRuntimePopupKind.Recovery);
        return new NetherCodeTransformEligibilityEvidence
        {
            IsKnown = hardExclusions.IsKnown,
            UnknownReason = hardExclusions.UnknownReason,
            StrategyMode = settings.StrategyMode,
            EquipmentOptInEnabled = settings.EquipmentRecoveryCodeTransformEnabled,
            IsRecovery = true,
            // Complete Recovery popup policy recomputes this value from all three native option
            // effects. This route-owned record carries the authoritative held-Code half of that
            // proof instead of pretending an option-independent value is known here.
            DeterministicRecoveryChoicesHaveZeroValue = false,
            HardExcludedCodes = hardExclusions.HardExcludedCodes,
        };
    }

    private static NetherRuntimePopupContext BindCommittedCodeTransform(
        NetherPlannedAction settlement,
        NetherRuntimePopupContext popup
    )
    {
        if (popup.Kind != NetherRuntimePopupKind.CodeTransform)
            return popup;
        NetherFloorPopupStage[] committed = (settlement.OwnedPopupStages
                ?? Array.Empty<NetherFloorPopupStage>())
            .Where(stage => stage != null
                && stage.PopupKind == NetherRuntimePopupKind.Recovery
                && stage.ActionKind == NetherActionKind.SelectEventOption
                && stage.CodeId > 0
                && stage.ExpectedEffects.Count(effect =>
                    effect.Kind == NetherEffectKind.AbyssCodeTransform) == 1)
            .ToArray();
        return committed.Length == 1
            ? popup with
            {
                CodeTransformCommitment = new NetherCodeTransformCommitment(
                    committed[0].CodeId
                ),
            }
            : popup;
    }

    private static void LogAction(string action, NetherSnapshot snapshot, string detail)
    {
        Audit(
            NetherDetailedAuditKind.Native,
            "invoke:" + action + ":" + snapshot.MapId + ":" + snapshot.CurrentFloorId,
            new NetherDetailedAuditField("action", action),
            new NetherDetailedAuditField("status", snapshot.Status.ToString()),
            new NetherDetailedAuditField("mapId", snapshot.MapId.ToString()),
            new NetherDetailedAuditField("floorId", snapshot.CurrentFloorId.ToString()),
            new NetherDetailedAuditField("nodeId", snapshot.CurrentNodeId.ToString()),
            new NetherDetailedAuditField("floorLevel", snapshot.FloorLevel.ToString()),
            new NetherDetailedAuditField("apiFloorIndex", snapshot.FloorIndex.ToString()),
            new NetherDetailedAuditField("mapNodes", snapshot.Floors.Count.ToString()),
            new NetherDetailedAuditField("erosion", snapshot.ErosionPoint.ToString()),
            new NetherDetailedAuditField("detail", detail)
        );
    }

    private static void LogTransition(string transition)
    {
        if (!Config.NetherAutoClimbDetailedLogging.Value)
            return;
        if (string.Equals(_lastTransition, transition, StringComparison.Ordinal))
            return;
        _lastTransition = transition;
        Audit(
            transition.StartsWith("LEASE ", StringComparison.Ordinal)
                ? NetherDetailedAuditKind.Lease
                : NetherDetailedAuditKind.Transition,
            "transition:" + transition,
            new NetherDetailedAuditField("transition", transition)
        );
    }

    internal static void LogDiagnostic(
        string eventName,
        params NetherAutoClimbDiagnosticField[] fields
    ) => Logger.Info(NetherAutoClimbDiagnostics.Format(eventName, fields));

    private static void LogRecoveredCodeReconcile(
        NetherRecoveredCodeReconcileDiagnostic diagnostic
    )
    {
        if (!Config.NetherAutoClimbDetailedLogging.Value)
            return;

        string reload = diagnostic.BeforeReloadCount + "->" + diagnostic.AfterReloadCount;
        LogDiagnostic(
            "recovered-code-reconcile",
            new("outcome", diagnostic.Outcome.ToString()),
            new("action", diagnostic.ActionKind.ToString()),
            new("target", diagnostic.TargetCodeId.ToString()),
            new("replace", diagnostic.ReplaceCodeId.ToString()),
            new("reload", reload),
            new("reloadActions", diagnostic.ReloadActions.ToString()),
            new("expectedReload", diagnostic.ExpectedReloadCount.ToString()),
            new("targetBefore", diagnostic.TargetPresentBefore.ToString()),
            new("targetAfter", diagnostic.TargetPresentAfter.ToString()),
            new("replaceBefore", diagnostic.ReplacementPresentBefore.ToString()),
            new("replaceAfter", diagnostic.ReplacementPresentAfter.ToString()),
            new("reason", diagnostic.Reason)
        );
        Audit(
            NetherDetailedAuditKind.Reconcile,
            "recovered-code:" + diagnostic.Outcome + ":" + diagnostic.TargetCodeId,
            new NetherDetailedAuditField("outcome", diagnostic.Outcome.ToString()),
            new NetherDetailedAuditField("action", diagnostic.ActionKind.ToString()),
            new NetherDetailedAuditField("target", diagnostic.TargetCodeId.ToString()),
            new NetherDetailedAuditField("replace", diagnostic.ReplaceCodeId.ToString()),
            new NetherDetailedAuditField("reload", reload),
            new NetherDetailedAuditField("reloadActions", diagnostic.ReloadActions.ToString()),
            new NetherDetailedAuditField("expectedReload", diagnostic.ExpectedReloadCount.ToString()),
            new NetherDetailedAuditField("portfolioSame", diagnostic.PortfolioUnchanged.ToString()),
            new NetherDetailedAuditField("beforeCodes", diagnostic.BeforeCodeIds),
            new NetherDetailedAuditField("afterCodes", diagnostic.AfterCodeIds),
            new NetherDetailedAuditField("reason", diagnostic.Reason)
        );
    }

    private static void Audit(
        NetherDetailedAuditKind kind,
        string key,
        params NetherDetailedAuditField[] fields
    )
    {
        DetailedAudit.Emit(Config.NetherAutoClimbDetailedLogging.Value, kind, key, fields);
    }

    private static void AuditCodeDecision(
        NetherSnapshot snapshot,
        IReadOnlyList<NetherCodeCandidate> candidates,
        NetherCodeDecision decision,
        string boundary,
        NetherStrategyEvidenceAudit? strategyAudit
    )
    {
        NetherDetailedAuditField[] strategyContext = NetherStrategyAuditFormatting.Context(
            strategyAudit,
            snapshot.Fingerprint
        );
        Audit(
            NetherDetailedAuditKind.Decision,
            "code-policy:" + boundary + ":" + snapshot.Fingerprint + ":" + decision.Kind,
            strategyContext
                .Concat(new[]
                {
                    new NetherDetailedAuditField("decision", decision.Kind.ToString()),
                    new NetherDetailedAuditField("selectedCodeId", decision.SelectedCodeId.ToString()),
                    new NetherDetailedAuditField("removeCodeId", decision.RemoveCodeId.ToString()),
                    new NetherDetailedAuditField("lane", decision.LockedLane.ToString()),
                    new NetherDetailedAuditField("reloadCount", snapshot.CodeReloadCount.ToString()),
                    new NetherDetailedAuditField("capacity", snapshot.CodeCapacity.ToString()),
                    new NetherDetailedAuditField("currentCodeAuditCount", snapshot.Codes.Count.ToString()),
                    new NetherDetailedAuditField("currentCodeAuditComplete", "true"),
                    new NetherDetailedAuditField("candidateAuditCount", candidates.Count.ToString()),
                    new NetherDetailedAuditField("candidateAuditComplete", "true"),
                    new NetherDetailedAuditField("removable", string.Join("|", decision.RemovableCodeIds)),
                    new NetherDetailedAuditField("retained", string.Join("|", decision.RetainedCodeIds)),
                    new NetherDetailedAuditField("firstFailingGate", decision.FirstFailingHardGate.ToString()),
                    new NetherDetailedAuditField("decisionTier", decision.DecisionTier.ToString()),
                    new NetherDetailedAuditField("unknownReasonCode", decision.UnknownReasonCode.ToString()),
                    new NetherDetailedAuditField("mutationValueKind", decision.MutationValueKind.ToString()),
                    new NetherDetailedAuditField("strictImprovement", decision.StrictImprovementProven.ToString()),
                    new NetherDetailedAuditField("displayPowerUsed", decision.DisplayPowerUsedForDecision.ToString()),
                    new NetherDetailedAuditField("detail", decision.Detail),
                })
                .ToArray()
        );

        foreach (NetherCodeState current in snapshot.Codes)
        {
            Audit(
                NetherDetailedAuditKind.Interactive,
                "code-current:" + boundary + ":" + current.CodeId + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("codeId", current.CodeId.ToString()),
                new NetherDetailedAuditField("known", current.IsKnown.ToString()),
                new NetherDetailedAuditField(
                    "category",
                    NetherCodeCategorySemantics.GetDisplayName(current.Category)
                ),
                new NetherDetailedAuditField("family", current.Family.ToString()),
                new NetherDetailedAuditField("rarity", current.Rarity.ToString()),
                new NetherDetailedAuditField("power", current.Power.ToString()),
                new NetherDetailedAuditField("effectType", current.MasterEffectType.ToString()),
                new NetherDetailedAuditField("abilityAssetId", current.AbilityAssetId.ToString()),
                new NetherDetailedAuditField("abilityLevel", current.AbilityLevel.ToString()),
                new NetherDetailedAuditField("possessionAmount", current.PossessionAmount.ToString()),
                new NetherDetailedAuditField("coverageKnown", current.PartyCoverageKnown.ToString()),
                new NetherDetailedAuditField("coverage", current.PartyCoverage.ToString())
            );
        }

        foreach (NetherCodeCandidate candidate in candidates)
        {
            NetherCodeCandidateAudit candidateAudit = decision.CandidateAudits
                .FirstOrDefault(audit => audit.CodeId == candidate.CodeId);
            Audit(
                NetherDetailedAuditKind.Decision,
                "code-candidate:" + boundary + ":" + candidate.CodeId + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("codeId", candidate.CodeId.ToString()),
                new NetherDetailedAuditField("known", candidate.IsKnown.ToString()),
                new NetherDetailedAuditField(
                    "category",
                    NetherCodeCategorySemantics.GetDisplayName(candidate.Category)
                ),
                new NetherDetailedAuditField("family", candidate.Family.ToString()),
                new NetherDetailedAuditField("rarity", candidate.Rarity.ToString()),
                new NetherDetailedAuditField("power", candidate.Power.ToString()),
                new NetherDetailedAuditField("effectType", candidate.MasterEffectType.ToString()),
                new NetherDetailedAuditField("abilityAssetId", candidate.AbilityAssetId.ToString()),
                new NetherDetailedAuditField("abilityLevel", candidate.AbilityLevel.ToString()),
                new NetherDetailedAuditField("coverageKnown", candidate.PartyCoverageKnown.ToString()),
                new NetherDetailedAuditField("coverage", candidate.PartyCoverage.ToString()),
                new NetherDetailedAuditField("firstFailingGate", candidateAudit.FirstFailingHardGate.ToString()),
                new NetherDetailedAuditField("selectionTier", candidateAudit.SelectionTier.ToString()),
                new NetherDetailedAuditField("unknownReasonCode", candidateAudit.UnknownReasonCode.ToString()),
                new NetherDetailedAuditField("gateDetail", candidateAudit.Detail)
            );
        }
    }

    private static void AuditSnapshot(NetherSnapshot snapshot, string boundary)
    {
        int minimumHp = snapshot.Characters
            .Where(character => character.IsActive)
            .Select(character => character.HpPermille)
            .DefaultIfEmpty(-1)
            .Min();
        Audit(
            NetherDetailedAuditKind.Snapshot,
            "snapshot:" + boundary + ":" + snapshot.MapId + ":" + snapshot.CurrentFloorId + ":" + snapshot.Fingerprint,
            new NetherDetailedAuditField("boundary", boundary),
            new NetherDetailedAuditField("netherId", snapshot.NetherId.ToString()),
            new NetherDetailedAuditField("mapId", snapshot.MapId.ToString()),
            new NetherDetailedAuditField("floorId", snapshot.CurrentFloorId.ToString()),
            new NetherDetailedAuditField("floorLevel", snapshot.FloorLevel.ToString()),
            new NetherDetailedAuditField("hpPermille", minimumHp.ToString()),
            new NetherDetailedAuditField("characterHpHash", snapshot.CharacterHpHash),
            new NetherDetailedAuditField("erosion", snapshot.ErosionPoint.ToString()),
            new NetherDetailedAuditField("tickets", snapshot.TicketCount.ToString()),
            new NetherDetailedAuditField("keys", snapshot.TreasureKeyCount.ToString()),
            new NetherDetailedAuditField("gold", snapshot.NetherGold.ToString()),
            new NetherDetailedAuditField("codeHash", snapshot.CodeHash)
        );
    }

    private static void AuditRoute(
        NetherSnapshot snapshot,
        NetherRoutePlan route,
        NetherRouteSafetyContext context,
        NetherStrategyEvidenceAudit? strategyAudit
    )
    {
        long selectedFloorId = route.SelectedNode?.FloorId ?? 0;
        long selectedNodeId = route.SelectedNode?.NodeId ?? 0;
        NetherRouteCandidateAudit[] candidateAudits = route.Audit
            .Where(candidate => candidate.IsCandidate)
            .ToArray();
        string candidates = string.Join(
            "|",
            candidateAudits.Select(FormatRouteCandidateAudit)
        );
        int terminalWorstCase = selectedNodeId > 0
            ? context.MinimumWorstCaseErosion(selectedNodeId)
            : -1;
        NetherRouteSelectionEvidence? selection = route.SelectionEvidence;
        NetherDetailedAuditField[] strategyContext = NetherStrategyAuditFormatting.Context(
            strategyAudit,
            snapshot.Fingerprint
        );
        Audit(
            NetherDetailedAuditKind.Route,
            "route:" + snapshot.MapId + ":" + snapshot.CurrentFloorId + ":" + selectedFloorId + ":" + route.PauseReason,
            strategyContext
                .Concat(new[]
                {
                    new NetherDetailedAuditField("selectedFloorId", selectedFloorId.ToString()),
                    new NetherDetailedAuditField("selectedNodeId", selectedNodeId.ToString()),
                    new NetherDetailedAuditField("pauseReason", route.PauseReason.ToString()),
                    new NetherDetailedAuditField("pauseDetail", route.PauseDetail),
                    new NetherDetailedAuditField("safetyFallback", route.SafetyFallbackDetail),
                    new NetherDetailedAuditField("candidateAuditCount", candidateAudits.Length.ToString()),
                    new NetherDetailedAuditField("candidateAuditComplete", "true"),
                    new NetherDetailedAuditField("candidates", candidates),
                    new NetherDetailedAuditField("reverseWorst", terminalWorstCase.ToString()),
                    new NetherDetailedAuditField("maxDepth", context.MaximumFloorLevel.ToString()),
                    new NetherDetailedAuditField("mapId", snapshot.MapId.ToString()),
                    new NetherDetailedAuditField("semanticTier", selection?.SelectedSemanticTier.ToString() ?? "none"),
                    new NetherDetailedAuditField("semanticVectorKnown", selection?.SemanticVectorKnown.ToString() ?? "false"),
                    new NetherDetailedAuditField(
                        "semanticVector",
                        NetherStrategyAuditFormatting.SemanticVector(selection?.SemanticVector)
                    ),
                    new NetherDetailedAuditField("safetyProjectionKnown", selection?.SafetyProjectionKnown.ToString() ?? "false"),
                    new NetherDetailedAuditField("commitments", selection?.ProcurementCommitmentCount.ToString() ?? "0"),
                    new NetherDetailedAuditField("tieBreak", selection?.TieBreakOrder ?? "none"),
                })
                .ToArray()
        );

        IReadOnlyList<NetherFloorNode> floors = snapshot.Floors ?? Array.Empty<NetherFloorNode>();
        foreach (NetherRouteCandidateAudit candidate in candidateAudits)
        {
            NetherFloorNode? node = floors.FirstOrDefault(floor => floor.NodeId == candidate.FloorId);
            long nodeId = node?.NodeId ?? candidate.FloorId;
            string detail = string.IsNullOrEmpty(candidate.Detail)
                ? context.DiagnosticDetail(nodeId)
                : candidate.Detail;
            Audit(
                NetherDetailedAuditKind.Route,
                "route-candidate:" + nodeId + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("nodeId", nodeId.ToString()),
                new NetherDetailedAuditField("masterId", (node?.FloorId ?? 0).ToString()),
                new NetherDetailedAuditField("nodeType", (node?.NodeType ?? NetherFloorNodeType.Unknown).ToString()),
                new NetherDetailedAuditField("floorLevel", (node?.FloorLevel ?? -1).ToString()),
                new NetherDetailedAuditField("apiFloorIndex", (node?.ApiFloorIndex ?? -1).ToString()),
                new NetherDetailedAuditField("reason", candidate.Reason),
                new NetherDetailedAuditField("detail", detail),
                new NetherDetailedAuditField("firstFailingGate", candidate.FirstFailingHardGate.ToString()),
                new NetherDetailedAuditField("semanticTier", candidate.SemanticTier.ToString()),
                new NetherDetailedAuditField("unknownReasonCode", candidate.UnknownReasonCode.ToString()),
                new NetherDetailedAuditField("isCandidate", candidate.IsCandidate.ToString()),
                new NetherDetailedAuditField("isSelected", candidate.IsSelected.ToString()),
                new NetherDetailedAuditField("known", context.IsKnown(nodeId).ToString()),
                new NetherDetailedAuditField("hardSafe", context.IsHardSafe(nodeId).ToString()),
                new NetherDetailedAuditField("hpSafe", context.IsHpSafe(nodeId).ToString()),
                new NetherDetailedAuditField("semanticVectorKnown", candidate.SemanticVectorKnown.ToString()),
                new NetherDetailedAuditField("semanticVectorUnknownReason", candidate.SemanticVectorUnknownReason),
                new NetherDetailedAuditField(
                    "semanticVector",
                    NetherStrategyAuditFormatting.SemanticVector(candidate.SemanticVector)
                ),
                new NetherDetailedAuditField("safetyProjectionKnown", candidate.SafetyProjectionKnown.ToString()),
                new NetherDetailedAuditField(
                    "projectedErosionDelta",
                    candidate.ProjectedErosionDelta.ToString()
                ),
                new NetherDetailedAuditField(
                    "terminalWorstCase",
                    candidate.TerminalWorstCaseErosion.ToString()
                ),
                new NetherDetailedAuditField("projectedHpDelta", candidate.ProjectedHpDelta.ToString()),
                new NetherDetailedAuditField("procurementCommitmentCount", candidate.ProcurementCommitmentCount.ToString()),
                new NetherDetailedAuditField("tieBreakOrder", candidate.TieBreakOrder),
                new NetherDetailedAuditField("comparisonRationale", candidate.ComparisonRationale)
            );
        }

        if (!route.HasSelection)
        {
            foreach (NetherFloorNode node in floors
                .Where(floor => floor != null)
                .OrderBy(floor => floor.FloorLevel)
                .ThenBy(floor => floor.ApiFloorIndex)
                .ThenBy(floor => floor.NodeId))
            {
                string previous = node.PreviousFloorIds == null
                    ? "null"
                    : string.Join("|", node.PreviousFloorIds);
                Audit(
                    NetherDetailedAuditKind.Route,
                    "route-node:" + node.NodeId + ":" + snapshot.Fingerprint,
                    new NetherDetailedAuditField("nodeId", node.NodeId.ToString()),
                    new NetherDetailedAuditField("masterId", node.FloorId.ToString()),
                    new NetherDetailedAuditField("nodeType", node.NodeType.ToString()),
                    new NetherDetailedAuditField("floorLevel", node.FloorLevel.ToString()),
                    new NetherDetailedAuditField("apiFloorIndex", node.ApiFloorIndex.ToString()),
                    new NetherDetailedAuditField("previous", previous),
                    new NetherDetailedAuditField("known", context.IsKnown(node.NodeId).ToString()),
                    new NetherDetailedAuditField("hardSafe", context.IsHardSafe(node.NodeId).ToString()),
                    new NetherDetailedAuditField("hpSafe", context.IsHpSafe(node.NodeId).ToString()),
                    new NetherDetailedAuditField(
                        "projectedErosionDelta",
                        context.IsKnown(node.NodeId) ? context.ProjectedErosionDelta(node.NodeId).ToString() : "unknown"
                    ),
                    new NetherDetailedAuditField(
                        "terminalWorstCase",
                        context.IsHardSafe(node.NodeId) ? context.MinimumWorstCaseErosion(node.NodeId).ToString() : "unknown"
                    ),
                    new NetherDetailedAuditField("detail", context.DiagnosticDetail(node.NodeId))
                );
            }
        }
    }

    private static void AuditInteractivePreEntryInputs(
        NetherSnapshot snapshot,
        NetherRuntimeInteractivePreEntryInputsResult runtime
    )
    {
        foreach (KeyValuePair<long, NetherRuntimeInteractivePreEntryCaptureResult> entry in
            runtime.ByFloorNodeId.OrderBy(pair => pair.Key))
        {
            long nodeId = entry.Key;
            NetherRuntimeInteractivePreEntryCaptureResult capture = entry.Value;
            NetherInteractiveFloorPreEntrySafetyInput? input = capture.Input;
            NetherInteractiveFloorPreEntrySafetyResult safety = capture.Safety;
            Audit(
                NetherDetailedAuditKind.Interactive,
                "preentry-floor:" + nodeId + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("nodeId", nodeId.ToString()),
                new NetherDetailedAuditField("captured", capture.IsCaptured.ToString()),
                new NetherDetailedAuditField("floorKind", input?.FloorKind.ToString() ?? "unknown"),
                new NetherDetailedAuditField("masterId", input?.FloorMasterId.ToString() ?? "unknown"),
                new NetherDetailedAuditField("extendId", input?.FloorExtendId.ToString() ?? "unknown"),
                new NetherDetailedAuditField("safe", safety.IsSafe.ToString()),
                new NetherDetailedAuditField("safetyReason", safety.PauseReason.ToString()),
                new NetherDetailedAuditField("safetyDetail", safety.Detail),
                new NetherDetailedAuditField("captureDetail", capture.Detail),
                new NetherDetailedAuditField("eventRows", (input?.EventRows?.Count ?? 0).ToString()),
                new NetherDetailedAuditField("partRows", (input?.EventPartRows?.Count ?? 0).ToString())
            );

            foreach (NetherInteractiveOptionAudit option in safety.OptionAudits
                .OrderBy(option => option.Key.EventId)
                .ThenBy(option => option.Key.EventPartId)
                .ThenBy(option => option.Key.OptionNumber))
            {
                Audit(
                    NetherDetailedAuditKind.Interactive,
                    "preentry-option:" + nodeId + ":" + option.Key.EventId + ":"
                        + option.Key.EventPartId + ":" + option.Key.OptionNumber + ":" + snapshot.Fingerprint,
                    new NetherDetailedAuditField("nodeId", nodeId.ToString()),
                    new NetherDetailedAuditField("eventId", option.Key.EventId.ToString()),
                    new NetherDetailedAuditField("eventPartId", option.Key.EventPartId.ToString()),
                    new NetherDetailedAuditField("option", option.Key.OptionNumber.ToString()),
                    new NetherDetailedAuditField("participates", option.ParticipatesInSelection.ToString()),
                    new NetherDetailedAuditField("known", option.IsKnown.ToString()),
                    new NetherDetailedAuditField("selected", option.IsSelected.ToString()),
                    new NetherDetailedAuditField("firstFailingGate", option.FirstFailingHardGate.ToString()),
                    new NetherDetailedAuditField("selectionTier", option.SelectionTier.ToString()),
                    new NetherDetailedAuditField("unknownReasonCode", option.UnknownReasonCode.ToString()),
                    new NetherDetailedAuditField("erosionDelta", option.ErosionDelta.ToString()),
                    new NetherDetailedAuditField("hpDelta", option.HpDelta.ToString()),
                    new NetherDetailedAuditField("committedGoldMinimum", option.CommittedGoldMinimum.ToString()),
                    new NetherDetailedAuditField("committedKeyMinimum", option.CommittedKeyMinimum.ToString()),
                    new NetherDetailedAuditField("detail", option.Detail),
                    new NetherDetailedAuditField("comparisonRationale", option.ComparisonRationale)
                );
            }

            if (input == null
                || input.FloorKind is not (
                    NetherFloorNodeType.Event
                    or NetherFloorNodeType.Recovery
                    or NetherFloorNodeType.Roulette
                    or NetherFloorNodeType.GreedAltar
                )
                || input.EventRows == null)
            {
                continue;
            }

            NetherFloorEventMasterRow[] resolverMatches = input.EventRows
                .Where(row => input.FloorExtendId > 0
                    ? row.EventId == input.FloorExtendId
                    : row.MapFloorMasterId == input.FloorMasterId)
                .ToArray();
            for (int rowIndex = 0; rowIndex < resolverMatches.Length; rowIndex++)
            {
                NetherFloorEventMasterRow row = resolverMatches[rowIndex];
                Audit(
                    NetherDetailedAuditKind.Interactive,
                    "event-master:" + nodeId + ":" + row.EventId + ":" + rowIndex + ":" + snapshot.Fingerprint,
                    new NetherDetailedAuditField("nodeId", nodeId.ToString()),
                    new NetherDetailedAuditField("masterId", input.FloorMasterId.ToString()),
                    new NetherDetailedAuditField("extendId", input.FloorExtendId.ToString()),
                    new NetherDetailedAuditField("eventId", row.EventId.ToString()),
                    new NetherDetailedAuditField("mapFloorId", row.MapFloorMasterId.ToString()),
                    new NetherDetailedAuditField("eventType", row.Type.ToString()),
                    new NetherDetailedAuditField("weight", row.Weight.ToString()),
                    new NetherDetailedAuditField("resolverIndex", rowIndex.ToString()),
                    new NetherDetailedAuditField("part1", row.PartId1.ToString()),
                    new NetherDetailedAuditField("part2", row.PartId2.ToString()),
                    new NetherDetailedAuditField("part3", row.PartId3.ToString()),
                    new NetherDetailedAuditField("part4", row.PartId4.ToString())
                );

                long[] partIds = [row.PartId1, row.PartId2, row.PartId3, row.PartId4];
                for (int optionIndex = 0; optionIndex < partIds.Length; optionIndex++)
                {
                    long partId = partIds[optionIndex];
                    if (partId <= 0)
                        continue;
                    NetherFloorEventPartMasterRow[] partMatches = (input.EventPartRows
                            ?? Array.Empty<NetherFloorEventPartMasterRow>())
                        .Where(part => part.PartId == partId)
                        .ToArray();
                    if (partMatches.Length == 0)
                    {
                        Audit(
                            NetherDetailedAuditKind.Interactive,
                            "event-part-missing:" + nodeId + ":" + row.EventId + ":" + partId + ":" + snapshot.Fingerprint,
                            new NetherDetailedAuditField("nodeId", nodeId.ToString()),
                            new NetherDetailedAuditField("eventId", row.EventId.ToString()),
                            new NetherDetailedAuditField("partId", partId.ToString()),
                            new NetherDetailedAuditField("option", (optionIndex + 1).ToString()),
                            new NetherDetailedAuditField("status", "missing")
                        );
                        continue;
                    }

                    for (int partIndex = 0; partIndex < partMatches.Length; partIndex++)
                    {
                        NetherFloorEventPartMasterRow part = partMatches[partIndex];
                        Audit(
                            NetherDetailedAuditKind.Interactive,
                            "event-part:" + nodeId + ":" + row.EventId + ":" + partId + ":" + partIndex + ":" + snapshot.Fingerprint,
                            new NetherDetailedAuditField("nodeId", nodeId.ToString()),
                            new NetherDetailedAuditField("eventId", row.EventId.ToString()),
                            new NetherDetailedAuditField("partId", partId.ToString()),
                            new NetherDetailedAuditField("option", (optionIndex + 1).ToString()),
                            new NetherDetailedAuditField("rowIndex", partIndex.ToString()),
                            new NetherDetailedAuditField("target1", part.TargetType1.ToString()),
                            new NetherDetailedAuditField("parameter1", part.SelectParameter1.ToString()),
                            new NetherDetailedAuditField("target2", part.TargetType2.ToString()),
                            new NetherDetailedAuditField("parameter2", part.SelectParameter2.ToString()),
                            new NetherDetailedAuditField("target3", part.TargetType3.ToString()),
                            new NetherDetailedAuditField("parameter3", part.SelectParameter3.ToString()),
                            new NetherDetailedAuditField(
                                "content",
                                part.ContentType + ":" + part.ContentId + ":" + part.Amount
                            )
                        );
                    }
                }
            }
        }
    }

    private static void AuditRouteRuntimeInputs(
        NetherSnapshot snapshot,
        NetherRuntimeRouteSafetyData runtime
    )
    {
        IReadOnlyList<NetherFloorNode> floors = snapshot.Floors ?? Array.Empty<NetherFloorNode>();
        IReadOnlyDictionary<long, NetherFloorMasterBounds> bounds = runtime.FloorBoundsByFloorId
            ?? new Dictionary<long, NetherFloorMasterBounds>();
        int knownBounds = floors.Count(floor =>
            floor.NodeId > 0
            && bounds.TryGetValue(floor.NodeId, out NetherFloorMasterBounds mapped)
            && mapped.IsKnown
        );
        NetherFloorNode[] unknownBoundFloors = floors
            .Where(floor => floor.NodeId > 0
                && (!bounds.TryGetValue(floor.NodeId, out NetherFloorMasterBounds mapped) || !mapped.IsKnown))
            .ToArray();
        NetherActiveCodeErosionProjection? codes = runtime.ActiveCodeErosion;
        Audit(
            NetherDetailedAuditKind.Route,
            "route-inputs:" + snapshot.MapId + ":" + snapshot.CurrentNodeId + ":" + snapshot.Fingerprint,
            new NetherDetailedAuditField("runtimeDetail", runtime.Detail),
            new NetherDetailedAuditField("boundsKnown", knownBounds + "/" + floors.Count),
            new NetherDetailedAuditField("boundsUnknownCount", unknownBoundFloors.Length.ToString()),
            new NetherDetailedAuditField("boundsUnknownAuditComplete", "true"),
            new NetherDetailedAuditField("hpKnown", runtime.ActivePartyHp.IsKnown.ToString()),
            new NetherDetailedAuditField("hpMin", runtime.ActivePartyHp.MinimumHpPermille?.ToString() ?? "none"),
            new NetherDetailedAuditField("hpDetail", runtime.ActivePartyHp.Detail),
            new NetherDetailedAuditField("codesKnown", (codes?.ErosionProjectionKnown ?? false).ToString()),
            new NetherDetailedAuditField("codeHash", codes?.CodeHash ?? "none"),
            new NetherDetailedAuditField("codeCount", (codes?.Entries?.Count ?? 0).ToString()),
            new NetherDetailedAuditField("codesDetail", codes?.Detail ?? "missing-active-code-projection")
        );
        foreach (NetherFloorNode floor in unknownBoundFloors)
        {
            string detail = bounds.TryGetValue(floor.NodeId, out NetherFloorMasterBounds mapped)
                ? mapped.Detail
                : "missing-runtime-node";
            Audit(
                NetherDetailedAuditKind.Route,
                "route-input-bound:" + floor.NodeId + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("nodeId", floor.NodeId.ToString()),
                new NetherDetailedAuditField("masterId", floor.FloorId.ToString()),
                new NetherDetailedAuditField("known", "false"),
                new NetherDetailedAuditField("detail", detail)
            );
        }
    }

    private static void AuditPopupOptionAudits(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup,
        NetherPopupDispatchDecision decision
    )
    {
        foreach (NetherEventOptionAudit option in decision.EventOptionAudits
            .OrderBy(option => option.EventId)
            .ThenBy(option => option.EventPartId)
            .ThenBy(option => option.OptionNumber))
        {
            Audit(
                NetherDetailedAuditKind.Interactive,
                "popup-option:" + popup.Kind + ":" + popup.OwnerGeneration + ":" + popup.Sequence + ":"
                    + option.EventId + ":" + option.EventPartId + ":" + option.OptionNumber + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("popup", popup.Kind.ToString()),
                new NetherDetailedAuditField("eventId", option.EventId.ToString()),
                new NetherDetailedAuditField("eventPartId", option.EventPartId.ToString()),
                new NetherDetailedAuditField("option", option.OptionNumber.ToString()),
                new NetherDetailedAuditField("participates", option.ParticipatesInSelection.ToString()),
                new NetherDetailedAuditField("known", option.IsKnown.ToString()),
                new NetherDetailedAuditField("selected", option.IsSelected.ToString()),
                new NetherDetailedAuditField("firstFailingGate", option.FirstFailingHardGate.ToString()),
                new NetherDetailedAuditField("selectionTier", option.SelectionTier.ToString()),
                new NetherDetailedAuditField("unknownReasonCode", option.UnknownReasonCode.ToString()),
                new NetherDetailedAuditField("erosionDelta", option.ErosionDelta.ToString()),
                new NetherDetailedAuditField("hpDelta", option.HpDelta.ToString()),
                new NetherDetailedAuditField("projectedGold", option.ProjectedNetherGold.ToString()),
                new NetherDetailedAuditField("projectedKeys", option.ProjectedTreasureKeys.ToString()),
                new NetherDetailedAuditField("committedGoldMinimum", option.CommittedGoldMinimum.ToString()),
                new NetherDetailedAuditField("committedKeyMinimum", option.CommittedKeyMinimum.ToString()),
                new NetherDetailedAuditField("detail", option.Detail),
                new NetherDetailedAuditField("comparisonRationale", option.ComparisonRationale)
            );
        }

        foreach (NetherShopOptionAudit option in decision.ShopOptionAudits
            .OrderBy(option => option.ContentId)
            .ThenBy(option => option.ItemId))
        {
            Audit(
                NetherDetailedAuditKind.Interactive,
                "popup-shop-option:" + popup.OwnerGeneration + ":" + popup.Sequence + ":"
                    + option.ContentId + ":" + snapshot.Fingerprint,
                new NetherDetailedAuditField("popup", popup.Kind.ToString()),
                new NetherDetailedAuditField("contentId", option.ContentId.ToString()),
                new NetherDetailedAuditField("itemId", option.ItemId.ToString()),
                new NetherDetailedAuditField("itemType", option.ItemType.ToString()),
                new NetherDetailedAuditField("price", option.Price.ToString()),
                new NetherDetailedAuditField("amount", option.Amount.ToString()),
                new NetherDetailedAuditField("participates", option.ParticipatesInSelection.ToString()),
                new NetherDetailedAuditField("known", option.IsKnown.ToString()),
                new NetherDetailedAuditField("selected", option.IsSelected.ToString()),
                new NetherDetailedAuditField("firstFailingGate", option.FirstFailingHardGate.ToString()),
                new NetherDetailedAuditField("selectionTier", option.SelectionTier.ToString()),
                new NetherDetailedAuditField("unknownReasonCode", option.UnknownReasonCode.ToString()),
                new NetherDetailedAuditField("detail", option.Detail),
                new NetherDetailedAuditField("comparisonRationale", option.ComparisonRationale)
            );
        }
    }

    private static string FormatRouteCandidateAudit(NetherRouteCandidateAudit candidate) =>
        candidate.FloorId + ":" + candidate.Reason
        + ":gate=" + candidate.FirstFailingHardGate
        + ":tier=" + candidate.SemanticTier
        + ":selected=" + candidate.IsSelected
        + ":vectorKnown=" + candidate.SemanticVectorKnown
        + ":vector=" + NetherStrategyAuditFormatting.SemanticVector(candidate.SemanticVector)
        + ":safetyKnown=" + candidate.SafetyProjectionKnown
        + ":hardSafe=" + candidate.HardSafe
        + ":hpSafe=" + candidate.HpSafe
        + ":terminal=" + candidate.TerminalWorstCaseErosion
        + ":erosionDelta=" + candidate.ProjectedErosionDelta
        + ":hpDelta=" + candidate.ProjectedHpDelta
        + ":commitments=" + candidate.ProcurementCommitmentCount
        + ":tieBreak=" + candidate.TieBreakOrder
        + ":rationale=" + candidate.ComparisonRationale
        + (candidate.UnknownReasonCode == NetherStrategyUnknownReasonCode.None
            ? string.Empty
            : ":unknown=" + candidate.UnknownReasonCode)
        + (string.IsNullOrEmpty(candidate.SemanticVectorUnknownReason)
            ? string.Empty
            : ":vectorUnknown=" + candidate.SemanticVectorUnknownReason)
        + (string.IsNullOrEmpty(candidate.Detail) ? string.Empty : ":" + candidate.Detail);

    private static void LogSnapshotDiagnostic(NetherSnapshot snapshot, string boundary)
    {
        IReadOnlyList<NetherFloorNode> floors = snapshot.Floors ?? Array.Empty<NetherFloorNode>();
        string reusedMasterIds = string.Join(
            "|",
            floors
                .GroupBy(floor => floor.FloorId)
                .Where(group => group.Count() > 1)
                .OrderBy(group => group.Key)
                .Select(group => group.Key + "x" + group.Count())
        );
        LogDiagnostic(
            "snapshot-ready",
            new("boundary", boundary),
            new("status", snapshot.Status.ToString()),
            new("netherId", snapshot.NetherId.ToString()),
            new("mapId", snapshot.MapId.ToString()),
            new("currentMasterId", snapshot.CurrentFloorId.ToString()),
            new("currentNodeId", snapshot.CurrentNodeId.ToString()),
            new("floorLevel", snapshot.FloorLevel.ToString()),
            new("continuanceFloorLevel", snapshot.ContinuanceFloorLevel.ToString()),
            new("apiFloorIndex", snapshot.FloorIndex.ToString()),
            new("serverReachedFloor", snapshot.MaxFloorLevel.ToString()),
            new("masterMaxDepth", snapshot.MasterMaxFloorLevel.ToString()),
            new("nodeCount", floors.Count.ToString()),
            new("masterIdCount", floors.Select(floor => floor.FloorId).Distinct().Count().ToString()),
            new("reusedMasterIds", string.IsNullOrEmpty(reusedMasterIds) ? "none" : reusedMasterIds),
            new("mapHash", snapshot.MapHash)
        );
    }

    private sealed class RuntimeBridgeTestScope : IDisposable
    {
        private readonly INetherRuntimeBridge _bridge;
        private readonly NetherAutoClimbStateMachine _state;
        private readonly NetherAutoClimbSettingsSnapshotGate _settingsGate;
        private readonly NetherActionProjectionCalibration _projectionCalibration;
        private readonly NetherRuntimeFlowCoordinator _runtimeFlow;
        private readonly NetherReadOnlyReconcileCoordinator _readOnlyReconcileFlow;
        private readonly NetherBattleIngressCoordinator _battleIngressFlow;
        private readonly NetherBattleSettlementCoordinator _battleSettlementFlow;
        private readonly NetherBattleResultCodeCoordinator _battleResultCodeFlow;
        private readonly NetherRecoveredCodeOfferCoordinator _recoveredCodeFlow;
        private readonly NetherContinueSceneRuntimeCoordinator _continueSceneFlow;
        private readonly NetherBattleSettingsLeaseControllerLifecycle _battleSettingsLifecycle;
        private readonly bool _initialized;
        private readonly NetherCombatLane? _lockedCombatLane;
        private readonly NetherBattleProjectionPayload? _pendingBattleProjection;
        private readonly long _finishResultOwnerGeneration;
        private readonly int _deferredEnableRemainingUpdates;
        private readonly string _lastTransition;
        private readonly bool _awaitingReconcileFloorSceneSnapshot;
        private bool _disposed;

        public RuntimeBridgeTestScope(
            INetherRuntimeBridge bridge,
            NetherAutoClimbStateMachine state,
            NetherAutoClimbSettingsSnapshotGate settingsGate,
            NetherActionProjectionCalibration projectionCalibration,
            NetherRuntimeFlowCoordinator runtimeFlow,
            NetherReadOnlyReconcileCoordinator readOnlyReconcileFlow,
            NetherBattleIngressCoordinator battleIngressFlow,
            NetherBattleSettlementCoordinator battleSettlementFlow,
            NetherBattleResultCodeCoordinator battleResultCodeFlow,
            NetherRecoveredCodeOfferCoordinator recoveredCodeFlow,
            NetherContinueSceneRuntimeCoordinator continueSceneFlow,
            NetherBattleSettingsLeaseControllerLifecycle battleSettingsLifecycle,
            bool initialized,
            NetherCombatLane? lockedCombatLane,
            NetherBattleProjectionPayload? pendingBattleProjection,
            long finishResultOwnerGeneration,
            int deferredEnableRemainingUpdates,
            string lastTransition,
            bool awaitingReconcileFloorSceneSnapshot
        )
        {
            _bridge = bridge;
            _state = state;
            _settingsGate = settingsGate;
            _projectionCalibration = projectionCalibration;
            _runtimeFlow = runtimeFlow;
            _readOnlyReconcileFlow = readOnlyReconcileFlow;
            _battleIngressFlow = battleIngressFlow;
            _battleSettlementFlow = battleSettlementFlow;
            _battleResultCodeFlow = battleResultCodeFlow;
            _recoveredCodeFlow = recoveredCodeFlow;
            _continueSceneFlow = continueSceneFlow;
            _battleSettingsLifecycle = battleSettingsLifecycle;
            _initialized = initialized;
            _lockedCombatLane = lockedCombatLane;
            _pendingBattleProjection = pendingBattleProjection;
            _finishResultOwnerGeneration = finishResultOwnerGeneration;
            _deferredEnableRemainingUpdates = deferredEnableRemainingUpdates;
            _lastTransition = lastTransition;
            _awaitingReconcileFloorSceneSnapshot = awaitingReconcileFloorSceneSnapshot;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            NetherAutoClimbController._bridge = _bridge;
            NetherAutoClimbController.State = _state;
            NetherAutoClimbController.SettingsGate = _settingsGate;
            NetherAutoClimbController.ProjectionCalibration = _projectionCalibration;
            NetherAutoClimbController.RuntimeFlow = _runtimeFlow;
            NetherAutoClimbController.ReadOnlyReconcileFlow = _readOnlyReconcileFlow;
            NetherAutoClimbController.BattleIngressFlow = _battleIngressFlow;
            NetherAutoClimbController.BattleSettlementFlow = _battleSettlementFlow;
            NetherAutoClimbController.BattleResultCodeFlow = _battleResultCodeFlow;
            NetherAutoClimbController.RecoveredCodeFlow = _recoveredCodeFlow;
            NetherAutoClimbController.ContinueSceneFlow = _continueSceneFlow;
            NetherAutoClimbController.BattleSettingsLifecycle = _battleSettingsLifecycle;
            NetherAutoClimbController._initialized = _initialized;
            NetherAutoClimbController._lockedCombatLane = _lockedCombatLane;
            NetherAutoClimbController._pendingBattleProjection = _pendingBattleProjection;
            NetherAutoClimbController._finishResultOwnerGeneration = _finishResultOwnerGeneration;
            NetherAutoClimbController._deferredEnableRemainingUpdates = _deferredEnableRemainingUpdates;
            NetherAutoClimbController._lastTransition = _lastTransition;
            NetherAutoClimbController._awaitingReconcileFloorSceneSnapshot =
                _awaitingReconcileFloorSceneSnapshot;
            BattleResultSettlementWait.Clear();
            ActivePopupReadiness.Clear();
        }
    }
}
