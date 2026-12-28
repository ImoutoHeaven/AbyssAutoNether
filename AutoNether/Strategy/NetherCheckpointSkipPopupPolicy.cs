#nullable enable

using System;

namespace AutoNether.Services;

internal readonly record struct NetherSkipPopupProbe(
    bool IsInvalidated,
    bool IsClosing,
    bool IsActive,
    bool HasOpenAnimation,
    bool IsInTransition,
    bool IsInOpenState,
    float OpenNormalizedTime
);

internal enum NetherSkipPopupStepKind
{
    WaitOpening,
    InvokeDecline,
    WaitCloseConfirmation,
    ConfirmedClosed,
    FailOpeningTimeout,
    FailNotClosed,
}

internal readonly record struct NetherSkipPopupStep(
    NetherSkipPopupStepKind Kind,
    string Detail,
    int Attempt
);

/// <summary>
/// Pure single-mutation readiness and post-invoke close-confirmation policy for
/// <c>NetherSkipPopup</c>. Prevents invoking the decline callback while <c>OpenAsync</c> is still
/// animating on <c>PopupBase._animator</c>, ensures the decline callback is invoked at most once
/// per popup sequence, and prevents advancing the checkpoint flow until the popup is confirmed
/// invalidated or <c>IsClosing == true</c>.
/// </summary>
internal sealed class NetherCheckpointSkipPopupPolicy
{
    public const string DetailOpening = "checkpoint-skip-popup-opening";
    public const string DetailAwaitingCloseConfirmation = "checkpoint-skip-awaiting-close-confirmation";
    public const string DetailDeclined = "native-checkpoint-skip-declined";
    public const string DetailAlreadyClosing = "native-checkpoint-skip-already-closing";
    public const string DetailOpeningTimeout = "native-checkpoint-skip-popup-opening-timeout";
    public const string DetailNotClosed = "native-checkpoint-skip-decline-not-closed";
    public const string DetailReady = "checkpoint-skip-decline-ready";
    public const string DetailReadyAfterGrace = "checkpoint-skip-decline-ready-after-grace";

    private readonly int _maximumOpeningPolls;
    private readonly int _unobservedOpenGracePolls;
    private readonly int _closeConfirmPollsBudget;

    private long? _activeSequence;
    private int _openingPolls;
    private int _unobservedOpenPolls;
    private bool _observedOpenState;
    private bool _declineInvoked;
    private bool _awaitingCloseConfirmation;
    private int _closeConfirmPolls;

    public NetherCheckpointSkipPopupPolicy(
        int maximumOpeningPolls = 600,
        int unobservedOpenGracePolls = 15,
        int closeConfirmPollsBudget = 20
    )
    {
        if (maximumOpeningPolls < 1)
            throw new ArgumentOutOfRangeException(nameof(maximumOpeningPolls));
        if (unobservedOpenGracePolls < 1)
            throw new ArgumentOutOfRangeException(nameof(unobservedOpenGracePolls));
        if (closeConfirmPollsBudget < 1)
            throw new ArgumentOutOfRangeException(nameof(closeConfirmPollsBudget));

        _maximumOpeningPolls = maximumOpeningPolls;
        _unobservedOpenGracePolls = unobservedOpenGracePolls;
        _closeConfirmPollsBudget = closeConfirmPollsBudget;
    }

    public long? ActiveSequence => _activeSequence;

    public bool HasDeclineBeenInvoked => _declineInvoked;

    public NetherSkipPopupStep Evaluate(long sequence, NetherSkipPopupProbe probe)
    {
        BindSequence(sequence);

        if (probe.IsInvalidated || probe.IsClosing)
        {
            string detail = _declineInvoked ? DetailDeclined : DetailAlreadyClosing;
            return new NetherSkipPopupStep(
                NetherSkipPopupStepKind.ConfirmedClosed,
                detail,
                _declineInvoked ? 1 : 0
            );
        }

        if (_declineInvoked || _awaitingCloseConfirmation)
        {
            _closeConfirmPolls++;
            if (_closeConfirmPolls >= _closeConfirmPollsBudget)
            {
                return new NetherSkipPopupStep(
                    NetherSkipPopupStepKind.FailNotClosed,
                    DetailNotClosed,
                    1
                );
            }

            return new NetherSkipPopupStep(
                NetherSkipPopupStepKind.WaitCloseConfirmation,
                DetailAwaitingCloseConfirmation,
                1
            );
        }

        if (!probe.IsActive)
            return WaitOpening();

        if (!probe.HasOpenAnimation)
            return new NetherSkipPopupStep(NetherSkipPopupStepKind.InvokeDecline, DetailReady, 1);

        if (probe.IsInOpenState)
        {
            _observedOpenState = true;
            if (!probe.IsInTransition && probe.OpenNormalizedTime >= 1.0f)
                return new NetherSkipPopupStep(NetherSkipPopupStepKind.InvokeDecline, DetailReady, 1);

            return WaitOpening();
        }

        if (probe.IsInTransition)
            return WaitOpening();

        if (_observedOpenState)
            return new NetherSkipPopupStep(NetherSkipPopupStepKind.InvokeDecline, DetailReady, 1);

        _unobservedOpenPolls++;
        if (_unobservedOpenPolls >= _unobservedOpenGracePolls)
        {
            return new NetherSkipPopupStep(
                NetherSkipPopupStepKind.InvokeDecline,
                DetailReadyAfterGrace,
                1
            );
        }

        return WaitOpening();
    }

    public NetherSkipPopupStep RecordDeclineInvoked(
        long sequence,
        bool isInvalidatedAfterInvoke,
        bool isClosingAfterInvoke
    )
    {
        BindSequence(sequence);
        _declineInvoked = true;
        _closeConfirmPolls = 0;

        if (isInvalidatedAfterInvoke || isClosingAfterInvoke)
        {
            _awaitingCloseConfirmation = false;
            return new NetherSkipPopupStep(
                NetherSkipPopupStepKind.ConfirmedClosed,
                DetailDeclined,
                1
            );
        }

        _awaitingCloseConfirmation = true;
        return new NetherSkipPopupStep(
            NetherSkipPopupStepKind.WaitCloseConfirmation,
            DetailAwaitingCloseConfirmation,
            1
        );
    }

    public void Reset()
    {
        _activeSequence = null;
        ResetCounters();
    }

    private void BindSequence(long sequence)
    {
        if (_activeSequence == sequence)
            return;
        _activeSequence = sequence;
        ResetCounters();
    }

    private void ResetCounters()
    {
        _openingPolls = 0;
        _unobservedOpenPolls = 0;
        _observedOpenState = false;
        _declineInvoked = false;
        _awaitingCloseConfirmation = false;
        _closeConfirmPolls = 0;
    }

    private NetherSkipPopupStep WaitOpening()
    {
        _openingPolls++;
        if (_openingPolls > _maximumOpeningPolls)
        {
            return new NetherSkipPopupStep(
                NetherSkipPopupStepKind.FailOpeningTimeout,
                DetailOpeningTimeout,
                0
            );
        }

        return new NetherSkipPopupStep(
            NetherSkipPopupStepKind.WaitOpening,
            DetailOpening,
            0
        );
    }
}
