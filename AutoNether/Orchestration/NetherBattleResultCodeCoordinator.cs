#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal enum NetherBattleResultCodeNativeStepKind
{
    Pending,
    ReloadReady,
    Completed,
    BindingUnavailable,
    Faulted,
}

internal readonly record struct NetherBattleResultCodeNativeStep(
    NetherBattleResultCodeNativeStepKind Kind,
    string Detail
)
{
    public static NetherBattleResultCodeNativeStep Pending(string detail) =>
        new(NetherBattleResultCodeNativeStepKind.Pending, detail ?? string.Empty);

    public static NetherBattleResultCodeNativeStep ReloadReady(string detail) =>
        new(NetherBattleResultCodeNativeStepKind.ReloadReady, detail ?? string.Empty);

    public static NetherBattleResultCodeNativeStep Completed(string detail) =>
        new(NetherBattleResultCodeNativeStepKind.Completed, detail ?? string.Empty);

    public static NetherBattleResultCodeNativeStep BindingUnavailable(string detail) =>
        new(NetherBattleResultCodeNativeStepKind.BindingUnavailable, detail ?? string.Empty);

    public static NetherBattleResultCodeNativeStep Faulted(string detail) =>
        new(NetherBattleResultCodeNativeStepKind.Faulted, detail ?? string.Empty);
}

internal interface INetherBattleResultCodeDriver
{
    NetherRuntimeSnapshotResult TryCaptureBattleResultCodeSnapshot();

    NetherRuntimeCodeCandidatesResult TryGetCodeCandidates();

    NetherRuntimePopupResult TryGetBattleResultCodePopup();

    NetherRuntimeCodePolicyEvidenceResult TryCaptureCodePolicyEvidence(
        NetherSnapshot snapshot,
        NetherRuntimeCodeCandidatesResult candidates,
        NetherAutoClimbSettings settings
    );

    NetherNativeActionResult InvokeBattleResultCode(
        NetherRuntimePopupContext popup,
        NetherPlannedAction action
    );

    NetherBattleResultCodeNativeStep PollBattleResultCodeNative();
}

internal enum NetherBattleResultCodeStepKind
{
    AwaitingPopup,
    AwaitingSnapshot,
    AwaitingNative,
    ReloadReady,
    Completed,
    CanceledBeforeInvoke,
    BindingUnavailable,
    Faulted,
}

internal readonly record struct NetherBattleResultCodeStep(
    NetherBattleResultCodeStepKind Kind,
    string Detail,
    NetherCombatLane? LockedLane = null,
    NetherPlannedAction? Action = null,
    NetherSnapshot? Snapshot = null,
    IReadOnlyList<NetherCodeCandidate>? Candidates = null,
    NetherCodeDecision? Decision = null,
    NetherStrategyEvidenceAudit? StrategyAudit = null
);

/// <summary>
/// Orders the code offer created inside the native battle-result in-animation ahead of the
/// result page's Next callback.  It owns no endpoint: all mutations go through the exact
/// result-owned popup adapter and each native child is polled to terminal before Next is
/// allowed.  A reroll returns to policy with the same popup's incremented decision epoch.
/// </summary>
internal sealed class NetherBattleResultCodeCoordinator
{
    private readonly NetherCodePolicy _policy = new();
    private readonly NetherPopupReadinessGate _popupWait;
    private readonly NetherNativeWaitGate _snapshotWait;
    private readonly NetherActionKind _expectedOwnerAction;
    private bool _nativeInFlight;
    private bool _completed;
    private bool _cancelAfterInFlight;
    private NetherCombatLane? _lockedLane;
    private HashSet<long>? _pendingBeforeOwnedIds;
    private NetherActionKind _pendingCodeAction;

    public NetherBattleResultCodeCoordinator(
        int maximumPopupPolls = 600,
        NetherActionKind expectedOwnerAction = NetherActionKind.BattleSettlement
    )
    {
        if (expectedOwnerAction is not (
                NetherActionKind.BattleSettlement or NetherActionKind.RecoveredCodeOffer
            ))
        {
            throw new ArgumentOutOfRangeException(nameof(expectedOwnerAction));
        }
        _popupWait = new NetherPopupReadinessGate(maximumPopupPolls);
        _snapshotWait = new NetherNativeWaitGate(maximumPopupPolls);
        _expectedOwnerAction = expectedOwnerAction;
    }

    public bool IsNativeInFlight => _nativeInFlight;

    public NetherCombatLane? LockedLane => _lockedLane;

    public NetherBattleResultCodeStep Pump(
        INetherBattleResultCodeDriver driver,
        NetherAutoClimbSettings settings,
        NetherCombatLane? lockedLane,
        bool allowInvoke,
        NetherMonthlyCodeCollectionSnapshot? monthlyCodeCollection = null,
        Action<IReadOnlyCollection<long>>? onConfirmedCodesAcquired = null
    )
    {
        if (driver == null)
            throw new ArgumentNullException(nameof(driver));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));

        if (_completed)
        {
            return new(
                NetherBattleResultCodeStepKind.Completed,
                "battle-result-code-completed",
                _lockedLane
            );
        }

        if (_nativeInFlight)
        {
            if (!allowInvoke)
                _cancelAfterInFlight = true;

            NetherBattleResultCodeNativeStep native = driver.PollBattleResultCodeNative();
            switch (native.Kind)
            {
                case NetherBattleResultCodeNativeStepKind.Pending:
                    return new(
                        NetherBattleResultCodeStepKind.AwaitingNative,
                        native.Detail,
                        _lockedLane
                    );
                case NetherBattleResultCodeNativeStepKind.ReloadReady:
                    _nativeInFlight = false;
                    if (_cancelAfterInFlight)
                    {
                        Reset();
                        return new(
                            NetherBattleResultCodeStepKind.CanceledBeforeInvoke,
                            "f12-disabled-after-result-code-reload"
                        );
                    }
                    return new(
                        NetherBattleResultCodeStepKind.ReloadReady,
                        native.Detail,
                        _lockedLane
                    );
                case NetherBattleResultCodeNativeStepKind.Completed:
                    _nativeInFlight = false;
                    RecordConfirmedAcquisitionDelta(driver, onConfirmedCodesAcquired);
                    if (_cancelAfterInFlight)
                    {
                        Reset();
                        return new(
                            NetherBattleResultCodeStepKind.CanceledBeforeInvoke,
                            "f12-disabled-after-result-code-terminal"
                        );
                    }
                    _completed = true;
                    return new(
                        NetherBattleResultCodeStepKind.Completed,
                        native.Detail,
                        _lockedLane
                    );
                case NetherBattleResultCodeNativeStepKind.BindingUnavailable:
                    return Terminate(NetherBattleResultCodeStepKind.BindingUnavailable, native.Detail);
                default:
                    return Terminate(NetherBattleResultCodeStepKind.Faulted, native.Detail);
            }
        }

        if (!allowInvoke)
        {
            Reset();
            return new(
                NetherBattleResultCodeStepKind.CanceledBeforeInvoke,
                "f12-disabled-before-result-code"
            );
        }

        NetherRuntimeCodeCandidatesResult candidates = driver.TryGetCodeCandidates();
        if (!candidates.IsSuccess)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-candidates:" + candidates.Detail
            );
        }

        NetherRuntimePopupResult popupResult = driver.TryGetBattleResultCodePopup();
        if (candidates.Candidates.Count == 0)
        {
            if (popupResult.IsPending
                && popupResult.Popup?.Kind == NetherRuntimePopupKind.CodeOverflowReplace)
            {
                return AwaitPopupResult(
                    popupResult,
                    lockedLane,
                    allowAwaitingRegistration: false,
                    NetherRuntimePopupKind.CodeOverflowReplace
                );
            }
            if (popupResult.IsSuccess
                && popupResult.Popup?.Kind == NetherRuntimePopupKind.CodeOverflowReplace)
            {
                return HandleForcedOverflowReplace(
                    driver,
                    popupResult.Popup,
                    candidates,
                    settings,
                    lockedLane
                );
            }

            _completed = true;
            _lockedLane = lockedLane;
            return new(
                NetherBattleResultCodeStepKind.Completed,
                "battle-result-no-code-offer",
                _lockedLane
            );
        }

        if (popupResult.IsPending)
        {
            return AwaitPopupResult(
                popupResult,
                lockedLane,
                allowAwaitingRegistration: popupResult.Popup!.Kind != NetherRuntimePopupKind.CodeOverflowReplace,
                popupResult.Popup!.Kind == NetherRuntimePopupKind.CodeOverflowReplace
                    ? NetherRuntimePopupKind.CodeOverflowReplace
                    : NetherRuntimePopupKind.CodeOffer
            );
        }
        if (!popupResult.IsSuccess)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                popupResult.Detail
            );
        }

        NetherRuntimePopupContext popup = popupResult.Popup!;
        if (popup.Kind == NetherRuntimePopupKind.CodeOverflowReplace)
        {
            return HandleForcedOverflowReplace(
                driver,
                popup,
                candidates,
                settings,
                lockedLane
            );
        }
        if (!IsExpectedPopupOwner(popup, allowAwaitingRegistration: false))
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-popup-owner-mismatch:"
                    + popup.OwnerAction + ":" + popup.OwnerGeneration + ":" + popup.Sequence
            );
        }
        _popupWait.ObserveReady();

        // The controller registers before its async model/party fields are authoritative. Capture
        // the offer again only after readiness so policy sees the same live popup generation and
        // may use its exact native UI Scope coverage. A changed/vanished offer is not equivalent
        // to the initial no-offer branch above.
        candidates = driver.TryGetCodeCandidates();
        if (!candidates.IsSuccess)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-candidates-after-popup-ready:" + candidates.Detail
            );
        }
        if (candidates.Candidates.Count == 0)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-offer-changed-after-popup-ready"
            );
        }

        NetherRuntimeSnapshotResult snapshotResult = driver.TryCaptureBattleResultCodeSnapshot();
        if (!snapshotResult.IsSuccess)
        {
            // FloorSelection is destroyed before the result-owned code popup. A cache miss can
            // therefore be the bounded scene-registration gap, not proof that the popup belongs
            // to a different run. Wait only for that exact recoverable condition; every other
            // snapshot failure remains fail-closed.
            if (string.Equals(
                    snapshotResult.Detail,
                    "missing-cached-floor-selection-snapshot",
                    StringComparison.Ordinal
                ))
            {
                NetherNativeActionResult wait = _snapshotWait.AwaitRegistration(
                    "battle-result-code-snapshot"
                );
                if (wait.Kind == NetherNativeActionResultKind.Started)
                {
                    return new(
                        NetherBattleResultCodeStepKind.AwaitingSnapshot,
                        snapshotResult.Detail + ":" + wait.Detail,
                        _lockedLane
                    );
                }

                return Terminate(
                    NetherBattleResultCodeStepKind.BindingUnavailable,
                    "battle-result-code-snapshot:" + snapshotResult.Detail + ":" + wait.Detail
                );
            }

            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-snapshot:" + snapshotResult.Detail
            );
        }
        _snapshotWait.ObserveRegistration();
        NetherSnapshot snapshot = snapshotResult.Snapshot!;
        NetherRuntimeCodePolicyEvidenceResult policyEvidence =
            driver.TryCaptureCodePolicyEvidence(snapshot, candidates, settings);
        if (!policyEvidence.IsSuccess)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-policy-evidence:" + policyEvidence.Detail
            );
        }
        NetherCodePolicyEvidence effectiveEvidence = monthlyCodeCollection != null
            ? policyEvidence.Evidence! with { MonthlyCodeCollection = monthlyCodeCollection }
            : policyEvidence.Evidence!;
        NetherCodeDecision decision = _policy.Decide(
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
                LockedLane = lockedLane ?? _lockedLane,
                RunKind = snapshot.RunKind,
                IsPendingHappeningOffer = snapshot.IsPendingHappeningOffer,
            },
            candidates.Candidates,
            settings,
            effectiveEvidence
        );
        if (decision.Kind == NetherCodeDecisionKind.Pause)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-policy:" + decision.PauseReason + ":" + decision.Detail
            );
        }

        _lockedLane = decision.LockedLane;
        NetherPlannedAction action = decision.Kind switch
        {
            NetherCodeDecisionKind.Reload => new(NetherActionKind.ReloadCode),
            NetherCodeDecisionKind.Keep => new(NetherActionKind.KeepCode),
            _ => new NetherPlannedAction(NetherActionKind.SelectCode)
            {
                CodeId = decision.SelectedCodeId,
                ReplaceCodeId = decision.RemoveCodeId,
            },
        };
        NetherNativeActionResult invoked = driver.InvokeBattleResultCode(popup, action);
        if (invoked.Kind is not (
                NetherNativeActionResultKind.Started
                or NetherNativeActionResultKind.Completed
            ))
        {
            return Terminate(
                invoked.Kind == NetherNativeActionResultKind.BindingUnavailable
                    ? NetherBattleResultCodeStepKind.BindingUnavailable
                    : NetherBattleResultCodeStepKind.Faulted,
                invoked.Detail
            );
        }

        _nativeInFlight = true;
        if (action.Kind == NetherActionKind.SelectCode)
        {
            _pendingCodeAction = action.Kind;
            _pendingBeforeOwnedIds = CapturePositiveOwnedIds(snapshot);
        }
        else
        {
            _pendingCodeAction = NetherActionKind.None;
            _pendingBeforeOwnedIds = null;
        }
        return new(
            NetherBattleResultCodeStepKind.AwaitingNative,
            invoked.Detail,
            _lockedLane,
            action,
            snapshot,
            candidates.Candidates,
            decision,
            policyEvidence.StrategyAudit
        );
    }

    public void Reset()
    {
        _nativeInFlight = false;
        _completed = false;
        _cancelAfterInFlight = false;
        _lockedLane = null;
        _pendingBeforeOwnedIds = null;
        _pendingCodeAction = NetherActionKind.None;
        _popupWait.Clear();
        _snapshotWait.Clear();
    }

    private NetherBattleResultCodeStep Terminate(
        NetherBattleResultCodeStepKind kind,
        string detail
    )
    {
        _nativeInFlight = false;
        _completed = false;
        _cancelAfterInFlight = false;
        _pendingBeforeOwnedIds = null;
        _pendingCodeAction = NetherActionKind.None;
        _popupWait.Clear();
        _snapshotWait.Clear();
        return new(kind, detail ?? string.Empty, _lockedLane);
    }

    private static HashSet<long> CapturePositiveOwnedIds(NetherSnapshot snapshot)
    {
        var ids = new HashSet<long>();
        if (snapshot?.Codes == null)
            return ids;
        foreach (NetherCodeState code in snapshot.Codes)
        {
            if (code != null && code.CodeId > 0 && code.PossessionAmount > 0)
                ids.Add(code.CodeId);
        }
        return ids;
    }

    private void RecordConfirmedAcquisitionDelta(
        INetherBattleResultCodeDriver driver,
        Action<IReadOnlyCollection<long>>? onConfirmedCodesAcquired
    )
    {
        HashSet<long>? beforeOwned = _pendingBeforeOwnedIds;
        NetherActionKind pendingAction = _pendingCodeAction;
        _pendingBeforeOwnedIds = null;
        _pendingCodeAction = NetherActionKind.None;

        if (onConfirmedCodesAcquired == null
            || beforeOwned == null
            || pendingAction is not (NetherActionKind.SelectCode or NetherActionKind.CodeOverflowReplace))
        {
            return;
        }

        NetherRuntimeSnapshotResult afterResult = driver.TryCaptureBattleResultCodeSnapshot();
        if (!afterResult.IsSuccess || afterResult.Snapshot == null)
            return;

        var delta = new List<long>();
        if (afterResult.Snapshot.Codes != null)
        {
            foreach (NetherCodeState code in afterResult.Snapshot.Codes)
            {
                if (code != null
                    && code.CodeId > 0
                    && code.PossessionAmount > 0
                    && !beforeOwned.Contains(code.CodeId)
                    && !delta.Contains(code.CodeId))
                {
                    delta.Add(code.CodeId);
                }
            }
        }
        if (delta.Count > 0)
            onConfirmedCodesAcquired(delta);
    }

    private NetherBattleResultCodeStep AwaitPopupResult(
        NetherRuntimePopupResult popupResult,
        NetherCombatLane? lockedLane,
        bool allowAwaitingRegistration,
        NetherRuntimePopupKind expectedKind
    )
    {
        NetherRuntimePopupContext pendingPopup = popupResult.Popup!;
        if (!IsExpectedPopupOwner(pendingPopup, allowAwaitingRegistration, expectedKind))
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-pending-popup-owner-mismatch:"
                    + pendingPopup.OwnerAction + ":" + pendingPopup.OwnerGeneration + ":"
                    + pendingPopup.Sequence
            );
        }
        NetherNativeActionResult wait = _popupWait.Await(
            NetherPopupReadinessIdentity.From(pendingPopup),
            "battle-result-code-popup"
        );
        return wait.Kind == NetherNativeActionResultKind.Started
            ? new(
                NetherBattleResultCodeStepKind.AwaitingPopup,
                popupResult.Detail + ":" + wait.Detail,
                lockedLane
            )
            : Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                popupResult.Detail + ":" + wait.Detail
            );
    }

    private NetherBattleResultCodeStep HandleForcedOverflowReplace(
        INetherBattleResultCodeDriver driver,
        NetherRuntimePopupContext popup,
        NetherRuntimeCodeCandidatesResult candidates,
        NetherAutoClimbSettings settings,
        NetherCombatLane? lockedLane
    )
    {
        if (!IsExpectedPopupOwner(
                popup,
                allowAwaitingRegistration: false,
                NetherRuntimePopupKind.CodeOverflowReplace
            ))
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-popup-owner-mismatch:"
                    + popup.OwnerAction + ":" + popup.OwnerGeneration + ":" + popup.Sequence
            );
        }
        _popupWait.ObserveReady();

        NetherRuntimeSnapshotResult snapshotResult = driver.TryCaptureBattleResultCodeSnapshot();
        if (!snapshotResult.IsSuccess)
        {
            if (string.Equals(
                    snapshotResult.Detail,
                    "missing-cached-floor-selection-snapshot",
                    StringComparison.Ordinal
                ))
            {
                NetherNativeActionResult wait = _snapshotWait.AwaitRegistration(
                    "battle-result-code-snapshot"
                );
                if (wait.Kind == NetherNativeActionResultKind.Started)
                {
                    return new(
                        NetherBattleResultCodeStepKind.AwaitingSnapshot,
                        snapshotResult.Detail + ":" + wait.Detail,
                        _lockedLane
                    );
                }

                return Terminate(
                    NetherBattleResultCodeStepKind.BindingUnavailable,
                    "battle-result-code-snapshot:" + snapshotResult.Detail + ":" + wait.Detail
                );
            }

            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-snapshot:" + snapshotResult.Detail
            );
        }
        _snapshotWait.ObserveRegistration();
        NetherSnapshot snapshot = snapshotResult.Snapshot!;

        NetherRuntimeCodePolicyEvidenceResult policyEvidence =
            driver.TryCaptureCodePolicyEvidence(snapshot, candidates, settings);
        NetherCodePolicyEvidence evidence = policyEvidence.IsSuccess && policyEvidence.Evidence != null
            ? policyEvidence.Evidence
            : new NetherCodePolicyEvidence();

        IReadOnlyList<NetherCodeState> removableCodes = (snapshot.Codes ?? Array.Empty<NetherCodeState>())
            .Where(code => code != null
                && code.CodeId > 0
                && code.CodeId != popup.OverflowAfterCodeId
                && (popup.RemovableReplaceCodeIds == null
                    || popup.RemovableReplaceCodeIds.Contains(code.CodeId)))
            .ToArray();
        var portfolio = new NetherCodePortfolio
        {
            CurrentCodes = removableCodes,
            Capacity = snapshot.CodeCapacity,
            ReloadCount = snapshot.CodeReloadCount,
            IsMasterComplete = true,
            RunKind = snapshot.RunKind,
            IsPendingHappeningOffer = snapshot.IsPendingHappeningOffer,
            LockedLane = lockedLane ?? _lockedLane,
        };
        long removeCodeId = _policy.DecideForcedOverflowReplacement(
            portfolio,
            popup.OverflowAfterCodeId,
            settings,
            evidence
        );
        if (removeCodeId <= 0)
        {
            return Terminate(
                NetherBattleResultCodeStepKind.BindingUnavailable,
                "battle-result-code-overflow-no-removable-code"
            );
        }

        var action = new NetherPlannedAction(NetherActionKind.CodeOverflowReplace)
        {
            CodeId = popup.OverflowAfterCodeId,
            ReplaceCodeId = removeCodeId,
        };
        NetherNativeActionResult invoked = driver.InvokeBattleResultCode(popup, action);
        if (invoked.Kind is not (
                NetherNativeActionResultKind.Started
                or NetherNativeActionResultKind.Completed
            ))
        {
            return Terminate(
                invoked.Kind == NetherNativeActionResultKind.BindingUnavailable
                    ? NetherBattleResultCodeStepKind.BindingUnavailable
                    : NetherBattleResultCodeStepKind.Faulted,
                invoked.Detail
            );
        }

        _nativeInFlight = true;
        _pendingCodeAction = action.Kind;
        _pendingBeforeOwnedIds = CapturePositiveOwnedIds(snapshot);
        return new(
            NetherBattleResultCodeStepKind.AwaitingNative,
            invoked.Detail,
            lockedLane ?? _lockedLane,
            action,
            snapshot,
            candidates.Candidates
        );
    }

    private bool IsExpectedPopupOwner(
        NetherRuntimePopupContext popup,
        bool allowAwaitingRegistration,
        NetherRuntimePopupKind expectedKind = NetherRuntimePopupKind.CodeOffer
    ) =>
        popup.Kind == expectedKind
        && popup.RuntimeGeneration > 0
        && popup.OwnerAction == _expectedOwnerAction
        && popup.OwnerGeneration > 0
        && (allowAwaitingRegistration ? popup.Sequence >= 0 : popup.Sequence > 0);
}
