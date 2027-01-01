#nullable enable

using System.Collections.Generic;

namespace AutoNether.Services;

/// <summary>
/// Captures a validated immutable configuration only at a stable decision boundary.  A reload
/// during a native action is deliberately invisible until reconciliation reaches Stable, so a
/// request can never be started with one half of an old/new settings set.
/// </summary>
internal sealed class NetherAutoClimbSettingsSnapshotGate
{
    private NetherAutoClimbSettings? _lastStableSettings;

    public bool TryCapture(
        NetherAutoClimbSettings candidate,
        NetherAutoClimbPhase phase,
        out NetherAutoClimbSettings settings,
        out NetherPauseReason pauseReason,
        out string detail
    )
    {
        settings = _lastStableSettings ?? candidate;
        pauseReason = NetherPauseReason.None;
        detail = string.Empty;

        if (phase != NetherAutoClimbPhase.Stable)
        {
            if (_lastStableSettings != null)
            {
                settings = _lastStableSettings;
                return true;
            }

            pauseReason = NetherPauseReason.InvalidConfiguration;
            detail = "settings-capture-before-stable";
            return false;
        }

        if (!TryValidate(candidate, out detail))
        {
            pauseReason = NetherPauseReason.InvalidConfiguration;
            return false;
        }

        _lastStableSettings = candidate;
        settings = candidate;
        return true;
    }

    private static bool TryValidate(NetherAutoClimbSettings? candidate, out string detail)
    {
        if (candidate == null)
        {
            detail = "missing-settings";
            return false;
        }
        if (candidate.MaxDepth < 1)
        {
            detail = "invalid-max-depth";
            return false;
        }
        if (candidate.ResearchMaxDepth < 1)
        {
            detail = "invalid-research-max-depth";
            return false;
        }
        if (candidate.SoftErosionLimit is < 1 or >= 100)
        {
            detail = "invalid-soft-erosion-limit";
            return false;
        }
        if (candidate.MinimumCharacterHpPermille is < 1 or > 1000)
        {
            detail = "invalid-minimum-character-hp-permille";
            return false;
        }
        if (candidate.CodeReloadReserve < 0)
        {
            detail = "invalid-code-reload-reserve";
            return false;
        }
        if (candidate.Nether2MaxDepth < 1)
        {
            detail = "invalid-nether2-max-depth";
            return false;
        }
        if (candidate.Nether2DifficultyLevel < 0)
        {
            detail = "invalid-nether2-difficulty-level";
            return false;
        }
        if (candidate.Nether2MaxErosionLimit is < 1 or > 999)
        {
            detail = "invalid-nether2-max-erosion-limit";
            return false;
        }
        if (!System.Enum.IsDefined(typeof(NetherCombatLane), candidate.CombatLane)
            || !System.Enum.IsDefined(typeof(NetherTreasureMode), candidate.TreasureMode)
            || !System.Enum.IsDefined(typeof(NetherTreasureMode), candidate.Nether2TreasureMode)
            || !System.Enum.IsDefined(typeof(NetherShopMode), candidate.ShopMode)
            || !System.Enum.IsDefined(typeof(NetherStrategyMode), candidate.StrategyMode)
            || !System.Enum.IsDefined(typeof(NetherCodeFamily), candidate.ResearchPrimaryFamily)
            || !System.Enum.IsDefined(typeof(NetherCodeFamily), candidate.ResearchSecondaryFamily))
        {
            detail = "invalid-nether-policy-enum";
            return false;
        }
        if (candidate.StrategyMode == NetherStrategyMode.Research
            && candidate.ResearchPrimaryFamily == NetherCodeFamily.Unknown)
        {
            detail = "research-primary-family-required";
            return false;
        }
        if (candidate.StrategyMode == NetherStrategyMode.Research
            && AreOpposed(
                candidate.ResearchPrimaryFamily,
                candidate.ResearchSecondaryFamily
            ))
        {
            detail = "research-families-are-opposed";
            return false;
        }

        detail = string.Empty;
        return true;
    }

    private static bool AreOpposed(NetherCodeFamily first, NetherCodeFamily second) =>
        (first == NetherCodeFamily.Rush && second == NetherCodeFamily.Impact)
        || (first == NetherCodeFamily.Impact && second == NetherCodeFamily.Rush)
        || (first == NetherCodeFamily.Safe && second == NetherCodeFamily.Risk)
        || (first == NetherCodeFamily.Risk && second == NetherCodeFamily.Safe);
}

internal sealed class NetherAutoClimbStateMachine
{
    private NetherPlannedAction? _pendingAction;
    private NetherSnapshotFingerprint? _preActionFingerprint;
    private NetherSnapshot? _preActionSnapshot;
    private NetherPlannedAction? _knownNotAppliedAction;
    private NetherSnapshotFingerprint? _knownNotAppliedFingerprint;

    public bool IsEnabled { get; private set; }
    public NetherAutoClimbPhase Phase { get; private set; } = NetherAutoClimbPhase.Disabled;
    public NetherPauseReason PauseReason { get; private set; } = NetherPauseReason.None;
    public string PauseDetail { get; private set; } = string.Empty;
    public NetherPlannedAction? PendingAction => _pendingAction;
    public NetherSnapshotFingerprint? PreActionFingerprint => _preActionFingerprint;
    public NetherSnapshot? PreActionSnapshot => _preActionSnapshot;

    public void Toggle(bool isInNether)
    {
        if (!isInNether)
        {
            // Result owns a scene-global task which normally outlives FloorSelection.  A
            // temporary lack of that floor controller must not erase the task or let an
            // off→on repeat start a fresh session before Result reaches a terminal state.
            DisablePreservingDrain(NetherPauseReason.NotInNether, "not-in-nether");
            return;
        }

        // An off→on key repeat must not replace an in-flight native operation with a fresh
        // reconciliation.  Keep F12 disabled until the existing controller task has reached
        // its terminal observation and the action-specific read-only reconcile is complete.
        if (!IsEnabled && HasDrainEvidence() && IsDrainPhase(Phase))
        {
            return;
        }

        if (IsEnabled)
        {
            IsEnabled = false;
            // A controller call can still be running when the user turns F12 off.  Do not
            // discard its identity: observe it to a terminal native result, then reconcile
            // once before allowing a later enable.  This prevents a second non-idempotent
            // request from being issued against an unknown first outcome.
            if (HasDrainEvidence() && IsDrainPhase(Phase))
            {
                // Preserve the exact pending phase and action evidence.  An off→on repeat
                // cannot replace a battle/settlement/native/reconcile drain with a new
                // request before the existing outcome reaches its terminal observation.
            }
            else
            {
                Phase = NetherAutoClimbPhase.Disabled;
                PauseReason = NetherPauseReason.UserDisabled;
                PauseDetail = "user-disabled";
            }
            return;
        }

        IsEnabled = true;
        Phase = NetherAutoClimbPhase.Reconciling;
        PauseReason = NetherPauseReason.None;
        PauseDetail = string.Empty;
    }

    /// <summary>
    /// Rejects an F12 enable attempt when the player is already inside Nether but the
    /// pre-enable snapshot failed.  Preserves active drain evidence just like
    /// <see cref="Toggle"/>(false) so an in-flight task/handoff is never clobbered.
    /// </summary>
    public void RejectEnableBeforeSnapshot(NetherPauseReason reason, string detail)
    {
        DisablePreservingDrain(
            reason == NetherPauseReason.None ? NetherPauseReason.UnknownStatus : reason,
            string.IsNullOrEmpty(detail) ? "snapshot-before-enable-failed" : detail
        );
    }

    private void DisablePreservingDrain(NetherPauseReason reason, string detail)
    {
        if (HasDrainEvidence() && IsDrainPhase(Phase))
        {
            IsEnabled = false;
            return;
        }
        IsEnabled = false;
        Phase = NetherAutoClimbPhase.Disabled;
        PauseReason = reason;
        PauseDetail = detail;
    }

    public void BeginReconcile()
    {
        if (IsEnabled || _pendingAction != null)
            Phase = NetherAutoClimbPhase.Reconciling;
    }

    public void ObserveStable(NetherSnapshotFingerprint fingerprint)
    {
        if (!IsEnabled && _pendingAction == null)
            return;

        if (fingerprint.Status == NetherSessionStatus.Unknown)
        {
            Pause(NetherPauseReason.UnknownStatus, "unknown-status");
            return;
        }
        if (fingerprint.Status == NetherSessionStatus.Lose)
        {
            _pendingAction = null;
            _preActionFingerprint = null;
            _preActionSnapshot = null;
            Pause(NetherPauseReason.Lose, "lose-no-signal-auto-use");
            return;
        }
        if (RequiresResultScene(fingerprint.Status))
        {
            _pendingAction = null;
            _preActionFingerprint = null;
            _preActionSnapshot = null;
            Phase = NetherAutoClimbPhase.AwaitingSceneChange;
            return;
        }

        if (_pendingAction == null)
            Phase = IsEnabled ? NetherAutoClimbPhase.Stable : NetherAutoClimbPhase.Disabled;
    }

    public bool TryBegin(NetherPlannedAction action, NetherSnapshotFingerprint fingerprint)
    {
        if (!IsEnabled || Phase != NetherAutoClimbPhase.Stable || action.Kind == NetherActionKind.None)
            return false;
        if (_knownNotAppliedAction == action && _knownNotAppliedFingerprint == fingerprint)
            return false;

        _pendingAction = action;
        _preActionFingerprint = fingerprint;
        PauseReason = NetherPauseReason.None;
        PauseDetail = string.Empty;
        Phase = action.Kind is NetherActionKind.AwaitNativeFlow or NetherActionKind.BattleSettlement
            ? NetherAutoClimbPhase.AwaitingBattle
            : NetherAutoClimbPhase.ExecutingNativeAction;
        return true;
    }

    public bool TryBegin(NetherPlannedAction action, NetherSnapshot snapshot)
    {
        if (snapshot == null)
            throw new System.ArgumentNullException(nameof(snapshot));
        if (!TryBegin(action, snapshot.Fingerprint))
            return false;
        _preActionSnapshot = snapshot;
        return true;
    }

    /// <summary>
    /// Enriches the pending SelectFloor settlement contract after an owned modal has been
    /// selected.  The native parent remains owned by RuntimeFlow; this method replaces only
    /// the immutable reconciliation copy and deliberately preserves the original pre-action
    /// snapshot/fingerprint.  A stale popup cannot replace a newer parent because every
    /// floor identity and the pre-status must still agree with the registered owner.
    /// </summary>
    public bool TryReplacePendingFloorTransaction(
        NetherPlannedAction ownerParent,
        NetherPlannedAction composed
    )
    {
        if (_pendingAction is not NetherPlannedAction pending
            || pending.Kind != NetherActionKind.SelectFloor
            || ownerParent.Kind != NetherActionKind.SelectFloor
            || composed.Kind != NetherActionKind.SelectFloor
            || pending.FloorId <= 0
            || pending.FloorId != ownerParent.FloorId
            || pending.FloorLevel != ownerParent.FloorLevel
            || pending.FloorIndex != ownerParent.FloorIndex
            || pending.ExpectedBeforeStatus != ownerParent.ExpectedBeforeStatus
            || composed.FloorId != ownerParent.FloorId
            || composed.FloorLevel != ownerParent.FloorLevel
            || composed.FloorIndex != ownerParent.FloorIndex
            || composed.ExpectedBeforeStatus != ownerParent.ExpectedBeforeStatus
            || composed.ExpectedAfterStatus == NetherSessionStatus.Unknown
            || composed.OwnedPopupKind == NetherRuntimePopupKind.None
            || composed.OwnedPopupActionKind == NetherActionKind.None
            || !IsAppendOnlyFloorPopupComposition(pending, composed))
        {
            return false;
        }

        _pendingAction = composed;
        return true;
    }

    /// <summary>
    /// Reverts a pending floor transaction back to its original owner parent when an owned popup
    /// invocation fails before dispatching a started/completed native task, preventing a dangling
    /// BattleProjection or unexecuted popup stage from remaining on PendingAction.
    /// </summary>
    public bool TryRevertPendingFloorTransaction(
        NetherPlannedAction expectedCurrent,
        NetherPlannedAction originalOwnerParent
    )
    {
        if (_pendingAction is not NetherPlannedAction pending
            || !Equals(pending, expectedCurrent)
            || originalOwnerParent.Kind != NetherActionKind.SelectFloor
            || pending.Kind != NetherActionKind.SelectFloor
            || pending.FloorId != originalOwnerParent.FloorId
            || pending.FloorLevel != originalOwnerParent.FloorLevel
            || pending.FloorIndex != originalOwnerParent.FloorIndex
            || pending.ExpectedBeforeStatus != originalOwnerParent.ExpectedBeforeStatus)
        {
            return false;
        }

        _pendingAction = originalOwnerParent;
        return true;
    }

    private static bool IsAppendOnlyFloorPopupComposition(
        NetherPlannedAction pending,
        NetherPlannedAction composed
    )
    {
        IReadOnlyList<NetherFloorPopupStage> existing = pending.OwnedPopupStages
            ?? System.Array.Empty<NetherFloorPopupStage>();
        IReadOnlyList<NetherFloorPopupStage> next = composed.OwnedPopupStages
            ?? System.Array.Empty<NetherFloorPopupStage>();

        // Compatibility for pre-existing isolated state tests.  Production composer calls
        // always populate stages, and thereafter every replacement must be an exact append.
        if (existing.Count == 0 && next.Count == 0)
            return true;
        if (next.Count != existing.Count + 1)
            return false;

        for (int index = 0; index < existing.Count; index++)
        {
            if (!Equals(existing[index], next[index]))
                return false;
        }

        NetherFloorPopupStage appended = next[next.Count - 1];
        if (appended == null
            || appended.PopupKind != composed.OwnedPopupKind
            || appended.ActionKind != composed.OwnedPopupActionKind
            || appended.ExpectedAfterStatus != composed.ExpectedAfterStatus)
        {
            return false;
        }

        if (existing.Count == 0)
            return true;

        NetherFloorPopupStage previous = existing[existing.Count - 1];
        return previous.OwnerGeneration > 0
            && previous.Sequence > 0
            && appended.OwnerGeneration == previous.OwnerGeneration
            && (appended.Sequence > previous.Sequence && appended.DecisionEpoch == 0
                || appended.Sequence == previous.Sequence
                    && previous.PopupKind == NetherRuntimePopupKind.CodeOffer
                    && appended.PopupKind == NetherRuntimePopupKind.CodeOffer
                    && appended.DecisionEpoch > previous.DecisionEpoch);
    }

    public void ObserveActionResult(NetherSnapshotFingerprint fingerprint, NetherActionOutcome outcome)
    {
        if (_pendingAction == null || _preActionFingerprint == null)
            return;

        NetherPlannedAction action = _pendingAction.Value;
        NetherSnapshotFingerprint before = _preActionFingerprint.Value;
        if (outcome == NetherActionOutcome.Ambiguous)
        {
            TerminatePendingAndPause(NetherPauseReason.AmbiguousServerOutcome, "ambiguous-server-outcome");
            return;
        }
        if (outcome == NetherActionOutcome.Applied && fingerprint == before)
        {
            TerminatePendingAndPause(NetherPauseReason.AmbiguousServerOutcome, "applied-without-fingerprint-change");
            return;
        }

        _pendingAction = null;
        _preActionFingerprint = null;
        _preActionSnapshot = null;
        if (outcome == NetherActionOutcome.NotApplied)
        {
            _knownNotAppliedAction = action;
            _knownNotAppliedFingerprint = before;
        }
        else
        {
            _knownNotAppliedAction = null;
            _knownNotAppliedFingerprint = null;
        }

        // A disabled F12 still drains its one in-flight native chain.  Once that chain reaches
        // a terminal observation, it must become a safe Disabled boundary rather than retain a
        // stale handoff phase that could be mistaken for a re-enableable action.
        if (!IsEnabled)
        {
            Phase = NetherAutoClimbPhase.Disabled;
            PauseReason = NetherPauseReason.UserDisabled;
            PauseDetail = "user-disabled-after-drain";
            return;
        }

        ObserveStable(fingerprint);
    }

    public void ObserveUnknownOutcome()
    {
        if (_pendingAction != null)
            Phase = NetherAutoClimbPhase.Reconciling;
    }

    public bool BeginBattleSettlement()
    {
        if (_pendingAction?.Kind != NetherActionKind.BattleSettlement
            || Phase != NetherAutoClimbPhase.AwaitingBattle)
        {
            return false;
        }

        Phase = NetherAutoClimbPhase.AwaitingBattleSettlement;
        return true;
    }

    /// <summary>
    /// The clear response is authoritative, but the native battle-result page still owns the
    /// transition back to FloorSelection. Keep the settlement contract until that exact Next
    /// callback has produced a strictly newer map owner.
    /// </summary>
    public bool BeginBattleResultContinuation()
    {
        if (_pendingAction?.Kind != NetherActionKind.BattleSettlement
            || Phase != NetherAutoClimbPhase.AwaitingBattleSettlement)
        {
            return false;
        }

        Phase = NetherAutoClimbPhase.AwaitingBattleResultContinuation;
        return true;
    }

    /// <summary>
    /// Allows an explicit F12 press on a proven Nether battle-result controller to recover
    /// automation even when it was not enabled on the preceding map.
    /// </summary>
    public bool EnableFromBattleResult() =>
        EnableFromForeground(NetherAutoClimbPhase.AwaitingBattleResultContinuation);

    /// <summary>
    /// Allows F12 to adopt an exact FloorSelection start-status Code Offer before the native
    /// parent advances a Clear session into Result.
    /// </summary>
    public bool EnableFromRecoveredCodeOffer() =>
        EnableFromForeground(NetherAutoClimbPhase.Stable);

    /// <summary>
    /// Completes a recovered HandleStartEventByStatusAsync Code Offer, including one opened as a
    /// child of a recovered Wait-boundary SelectEventOption sequence, and settles on the fresh
    /// GET-verified snapshot.
    /// </summary>
    public void CompleteRecoveredCodeOffer(NetherSnapshotFingerprint fingerprint)
    {
        if (_pendingAction?.Kind == NetherActionKind.SelectEventOption
            && Phase == NetherAutoClimbPhase.ExecutingNativeAction)
        {
            _pendingAction = null;
            _preActionFingerprint = null;
            _preActionSnapshot = null;
        }

        ObserveStable(fingerprint);
    }

    /// <summary>
    /// Completes user-disabled draining after a recovered Code Offer opened from a recovered
    /// SelectEventOption sequence has already finished its native parent and GET refresh.
    /// </summary>
    public void CompleteRecoveredCodeOfferCanceledAfterDrain()
    {
        if (_pendingAction?.Kind != NetherActionKind.SelectEventOption
            || Phase != NetherAutoClimbPhase.ExecutingNativeAction)
        {
            return;
        }

        _pendingAction = null;
        _preActionFingerprint = null;
        _preActionSnapshot = null;
        Phase = NetherAutoClimbPhase.Disabled;
        PauseReason = NetherPauseReason.UserDisabled;
        PauseDetail = "user-disabled";
    }

    private bool EnableFromForeground(NetherAutoClimbPhase phase)
    {
        if (IsEnabled || IsDrainPhase(Phase))
            return false;

        if (_pendingAction != null)
        {
            if (Phase is not (NetherAutoClimbPhase.Disabled or NetherAutoClimbPhase.Paused))
                return false;

            _pendingAction = null;
            _preActionFingerprint = null;
            _preActionSnapshot = null;
            _knownNotAppliedAction = null;
            _knownNotAppliedFingerprint = null;
        }

        IsEnabled = true;
        Phase = phase;
        PauseReason = NetherPauseReason.None;
        PauseDetail = string.Empty;
        return true;
    }

    public bool CompleteBattleResultContinuation(NetherSnapshotFingerprint fingerprint)
    {
        if (Phase != NetherAutoClimbPhase.AwaitingBattleResultContinuation)
            return false;

        if (_pendingAction?.Kind == NetherActionKind.BattleSettlement)
        {
            ObserveActionResult(fingerprint, NetherActionOutcome.Applied);
            return Phase != NetherAutoClimbPhase.AwaitingBattleResultContinuation;
        }

        if (_pendingAction != null || !IsEnabled)
            return false;

        ObserveStable(fingerprint);
        return Phase != NetherAutoClimbPhase.AwaitingBattleResultContinuation;
    }

    public bool CancelBattleResultContinuationBeforeInvoke()
    {
        if (Phase != NetherAutoClimbPhase.AwaitingBattleResultContinuation || IsEnabled)
            return false;

        _pendingAction = null;
        _preActionFingerprint = null;
        _preActionSnapshot = null;
        Phase = NetherAutoClimbPhase.Disabled;
        PauseReason = NetherPauseReason.UserDisabled;
        PauseDetail = "user-disabled-before-battle-result-next";
        return true;
    }

    /// <summary>
    /// A direct combat SelectFloor parent ends after scheduling the native scene change; the
    /// exact StartQuest task is created later by the new battle scene.  Preserve the original
    /// selection evidence across that expected FloorSelection teardown.
    /// </summary>
    public bool BeginBattleSceneHandoff()
    {
        if (_pendingAction is not NetherPlannedAction action
            || action.Kind is not (NetherActionKind.SelectFloor or NetherActionKind.SelectEventOption)
            || action.BattleProjection == null
            || action.ExpectedAfterStatus != NetherSessionStatus.Battle
            || Phase is not (
                NetherAutoClimbPhase.ExecutingNativeAction
                or NetherAutoClimbPhase.AwaitingBattleSceneHandoff
            ))
        {
            return false;
        }

        Phase = NetherAutoClimbPhase.AwaitingBattleSceneHandoff;
        return true;
    }

    /// <summary>
    /// Continue has a parent task whose terminal state intentionally tears the old
    /// FloorSelection down before a new NetherTop runtime is registered.  Preserve the pending
    /// action through that expected absence; it remains a drain phase until exact GET-only
    /// settlement succeeds or pauses.
    /// </summary>
    public bool BeginContinueSceneHandoff()
    {
        if (_pendingAction?.Kind != NetherActionKind.Continue
            || Phase is not (
                NetherAutoClimbPhase.ExecutingNativeAction
                or NetherAutoClimbPhase.AwaitingContinueSceneHandoff
            ))
        {
            return false;
        }

        Phase = NetherAutoClimbPhase.AwaitingContinueSceneHandoff;
        return true;
    }

    /// <summary>
    /// Finish has an exact checkpoint parent whose terminal state transfers ownership to the
    /// separate Result scene.  FloorSelection is expected to disappear at this boundary, so the
    /// original Finish evidence must survive until the Result task itself reaches terminal.
    /// </summary>
    public bool BeginFinishResultHandoff()
    {
        if (_pendingAction?.Kind != NetherActionKind.FinishAtCheckpoint
            || Phase is not (
                NetherAutoClimbPhase.ExecutingNativeAction
                or NetherAutoClimbPhase.AwaitingSceneChange
            ))
        {
            return false;
        }

        Phase = NetherAutoClimbPhase.AwaitingSceneChange;
        return true;
    }

    /// <summary>
    /// Retires a prior run's Finish evidence only at the server's pristine new-run boundary.
    /// Runtime/controller generation, current-owner identity, matching OnEntered, and the
    /// authoritative capture itself are proved by the caller's FloorScene readiness result;
    /// this method proves the remaining cross-run snapshot contract before discarding anything.
    /// Native entries are floor zero or ten-floor elevator steps through RecoveryFloorLevel.
    /// TicketCount is deliberately excluded: native GetTicketCount reads account-level item
    /// 200002, whose balance can be changed by Result records/rewards before the next Start.
    /// </summary>
    public bool TryRetireFinishEvidenceForNewRun(NetherSnapshot snapshot)
    {
        if (snapshot == null)
            throw new System.ArgumentNullException(nameof(snapshot));
        if (IsEnabled
            || Phase != NetherAutoClimbPhase.Disabled
            || _pendingAction?.Kind != NetherActionKind.FinishAtCheckpoint
            || _preActionSnapshot is not NetherSnapshot finished
            || finished.Status != NetherSessionStatus.Sleep
            || finished.FloorLevel <= 0
            || finished.CurrentFloorId <= 0
            || string.IsNullOrEmpty(finished.MapHash)
            || snapshot.Status != NetherSessionStatus.Play
            || snapshot.FloorLevel < 0
            || snapshot.FloorLevel % 10 != 0
            || (snapshot.FloorLevel > 0 && snapshot.FloorLevel > snapshot.RecoveryFloorLevel)
            || snapshot.CurrentFloorId <= 0
            || snapshot.CurrentNodeId <= 0
            || snapshot.Floors == null
            || snapshot.Floors.Count == 0
            || snapshot.ErosionPoint != 0
            || string.IsNullOrEmpty(snapshot.MapHash)
            || string.Equals(snapshot.MapHash, finished.MapHash, System.StringComparison.Ordinal))
        {
            return false;
        }

        _pendingAction = null;
        _preActionFingerprint = null;
        _preActionSnapshot = null;
        _knownNotAppliedAction = null;
        _knownNotAppliedFingerprint = null;
        PauseReason = NetherPauseReason.UserDisabled;
        PauseDetail = "prior-finish-retired-at-authoritative-new-run";
        return true;
    }

    public void TerminatePendingAndPause(NetherPauseReason reason, string detail)
    {
        _pendingAction = null;
        _preActionFingerprint = null;
        _preActionSnapshot = null;
        _knownNotAppliedAction = null;
        _knownNotAppliedFingerprint = null;
        Pause(reason, detail);
    }

    public void Pause(NetherPauseReason reason, string detail)
    {
        Phase = NetherAutoClimbPhase.Paused;
        PauseReason = reason;
        PauseDetail = detail ?? string.Empty;
    }

    public bool Complete()
    {
        if (Phase != NetherAutoClimbPhase.AwaitingSceneChange)
            return false;

        _pendingAction = null;
        _preActionFingerprint = null;
        _preActionSnapshot = null;
        Phase = NetherAutoClimbPhase.Completed;
        return true;
    }

    private static bool RequiresResultScene(NetherSessionStatus status) =>
        status == NetherSessionStatus.Clear;

    private bool HasDrainEvidence() => _pendingAction != null
        || Phase is NetherAutoClimbPhase.AwaitingSceneChange
            or NetherAutoClimbPhase.AwaitingBattleResultContinuation
            or NetherAutoClimbPhase.AwaitingContinueSceneHandoff
            or NetherAutoClimbPhase.AwaitingBattleSceneHandoff;

    private static bool IsDrainPhase(NetherAutoClimbPhase phase) => phase is
        NetherAutoClimbPhase.ExecutingNativeAction or
        NetherAutoClimbPhase.AwaitingBattleSceneHandoff or
        NetherAutoClimbPhase.AwaitingContinueSceneHandoff or
        NetherAutoClimbPhase.Reconciling or
        NetherAutoClimbPhase.AwaitingBattle or
        NetherAutoClimbPhase.AwaitingBattleSettlement or
        NetherAutoClimbPhase.AwaitingBattleResultContinuation or
        NetherAutoClimbPhase.AwaitingSceneChange;
}
