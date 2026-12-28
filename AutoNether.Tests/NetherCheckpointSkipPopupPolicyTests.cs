#nullable enable

using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherCheckpointSkipPopupPolicyTests
{
    private const long Seq1 = 101;
    private const long Seq2 = 202;

    [Fact]
    public void Waits_while_skip_popup_open_animation_is_playing_then_invokes_when_settled()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(
            maximumOpeningPolls: 10,
            unobservedOpenGracePolls: 3,
            closeConfirmPollsBudget: 2
        );

        NetherSkipPopupStep inactive = policy.Evaluate(Seq1, new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: false,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: false,
            OpenNormalizedTime: 0f
        ));
        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, inactive.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailOpening, inactive.Detail);
        Assert.Equal(Seq1, policy.ActiveSequence);

        NetherSkipPopupStep midOpen = policy.Evaluate(Seq1, new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: true,
            OpenNormalizedTime: 0.4f
        ));
        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, midOpen.Kind);

        NetherSkipPopupStep transitioning = policy.Evaluate(Seq1, new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: true,
            IsInOpenState: true,
            OpenNormalizedTime: 1.0f
        ));
        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, transitioning.Kind);

        NetherSkipPopupStep settled = policy.Evaluate(Seq1, new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: true,
            OpenNormalizedTime: 1.0f
        ));
        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, settled.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailReady, settled.Detail);
    }

    [Fact]
    public void Times_out_cleanly_if_skip_popup_is_stuck_opening_forever()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(maximumOpeningPolls: 2);
        var stuck = new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: true,
            OpenNormalizedTime: 0.2f
        );

        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, policy.Evaluate(Seq1, stuck).Kind);
        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, policy.Evaluate(Seq1, stuck).Kind);
        NetherSkipPopupStep timeout = policy.Evaluate(Seq1, stuck);
        Assert.Equal(NetherSkipPopupStepKind.FailOpeningTimeout, timeout.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailOpeningTimeout, timeout.Detail);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Confirms_close_and_advances_flow_only_when_invalidated_or_is_closing(
        bool invalidated,
        bool isClosing
    )
    {
        var policy = new NetherCheckpointSkipPopupPolicy();
        var flow = new NetherCheckpointNativeFlow();
        Assert.True(flow.Begin(new NetherPlannedAction(NetherActionKind.Continue) { ReturnLockReward = 1 }));
        Assert.True(flow.SubmitContinue(canBoost: false));

        NetherSkipPopupStep invoke = policy.Evaluate(Seq1, new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: false,
            IsInTransition: false,
            IsInOpenState: false,
            OpenNormalizedTime: 0f
        ));
        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, invoke.Kind);

        NetherSkipPopupStep confirmed = policy.RecordDeclineInvoked(Seq1, invalidated, isClosing);
        Assert.Equal(NetherSkipPopupStepKind.ConfirmedClosed, confirmed.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailDeclined, confirmed.Detail);
        Assert.True(flow.ResolveSkipDecision());
        Assert.Equal(NetherCheckpointNativeStage.AwaitingPristineReturnPopup, flow.Stage);
    }

    [Fact]
    public void Treats_already_closing_popup_as_confirmed_without_invoking_decline()
    {
        var policy = new NetherCheckpointSkipPopupPolicy();
        NetherSkipPopupStep step = policy.Evaluate(Seq1, new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: true,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: true,
            OpenNormalizedTime: 0.3f
        ));
        Assert.Equal(NetherSkipPopupStepKind.ConfirmedClosed, step.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailAlreadyClosing, step.Detail);
        Assert.False(policy.HasDeclineBeenInvoked);
    }

    [Fact]
    public void Invokes_decline_at_most_once_and_fails_closed_when_popup_never_closes()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(
            maximumOpeningPolls: 10,
            unobservedOpenGracePolls: 2,
            closeConfirmPollsBudget: 3
        );
        var flow = new NetherCheckpointNativeFlow();
        Assert.True(flow.Begin(new NetherPlannedAction(NetherActionKind.Continue) { ReturnLockReward = 1 }));
        Assert.True(flow.SubmitContinue(canBoost: false));

        var openStillLive = new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: false,
            IsInTransition: false,
            IsInOpenState: false,
            OpenNormalizedTime: 0f
        );

        // Single mutation invoked, still live and !IsClosing.
        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, policy.Evaluate(Seq1, openStillLive).Kind);
        NetherSkipPopupStep first = policy.RecordDeclineInvoked(Seq1, false, false);
        Assert.Equal(NetherSkipPopupStepKind.WaitCloseConfirmation, first.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailAwaitingCloseConfirmation, first.Detail);
        Assert.True(policy.HasDeclineBeenInvoked);
        Assert.Equal(NetherCheckpointNativeStage.AwaitingSkipDecision, flow.Stage);

        // Never returns InvokeDecline again for the same popup sequence.
        NetherSkipPopupStep wait1 = policy.Evaluate(Seq1, openStillLive);
        Assert.Equal(NetherSkipPopupStepKind.WaitCloseConfirmation, wait1.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailAwaitingCloseConfirmation, wait1.Detail);

        NetherSkipPopupStep wait2 = policy.Evaluate(Seq1, openStillLive);
        Assert.Equal(NetherSkipPopupStepKind.WaitCloseConfirmation, wait2.Kind);

        NetherSkipPopupStep failed = policy.Evaluate(Seq1, openStillLive);
        Assert.Equal(NetherSkipPopupStepKind.FailNotClosed, failed.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailNotClosed, failed.Detail);
        Assert.Equal(NetherCheckpointNativeStage.AwaitingSkipDecision, flow.Stage);
    }

    [Fact]
    public void Advances_if_popup_becomes_closing_on_a_later_poll_after_decline()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(
            maximumOpeningPolls: 10,
            unobservedOpenGracePolls: 2,
            closeConfirmPollsBudget: 5
        );
        var openLive = new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: false,
            IsInTransition: false,
            IsInOpenState: false,
            OpenNormalizedTime: 0f
        );

        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, policy.Evaluate(Seq1, openLive).Kind);
        Assert.Equal(
            NetherSkipPopupStepKind.WaitCloseConfirmation,
            policy.RecordDeclineInvoked(Seq1, false, false).Kind
        );

        NetherSkipPopupStep closedAsync = policy.Evaluate(Seq1, openLive with { IsClosing = true });
        Assert.Equal(NetherSkipPopupStepKind.ConfirmedClosed, closedAsync.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailDeclined, closedAsync.Detail);
    }

    [Fact]
    public void New_sequence_resets_stale_decline_state_from_previous_popup()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(
            maximumOpeningPolls: 10,
            unobservedOpenGracePolls: 2,
            closeConfirmPollsBudget: 5
        );
        var openLive = new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: false,
            IsInTransition: false,
            IsInOpenState: false,
            OpenNormalizedTime: 0f
        );

        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, policy.Evaluate(Seq1, openLive).Kind);
        Assert.Equal(
            NetherSkipPopupStepKind.WaitCloseConfirmation,
            policy.RecordDeclineInvoked(Seq1, false, false).Kind
        );
        Assert.True(policy.HasDeclineBeenInvoked);

        NetherSkipPopupStep newSeq = policy.Evaluate(Seq2, openLive);
        Assert.Equal(Seq2, policy.ActiveSequence);
        Assert.False(policy.HasDeclineBeenInvoked);
        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, newSeq.Kind);
    }

    [Fact]
    public void Invokes_after_grace_when_open_state_was_already_passed_before_first_poll()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(
            maximumOpeningPolls: 10,
            unobservedOpenGracePolls: 2
        );
        var activeNonOpen = new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: false,
            OpenNormalizedTime: 0f
        );

        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, policy.Evaluate(Seq1, activeNonOpen).Kind);
        NetherSkipPopupStep invoke = policy.Evaluate(Seq1, activeNonOpen);
        Assert.Equal(NetherSkipPopupStepKind.InvokeDecline, invoke.Kind);
        Assert.Equal(NetherCheckpointSkipPopupPolicy.DetailReadyAfterGrace, invoke.Detail);
    }

    [Fact]
    public void Invokes_immediately_when_open_state_transitions_out_after_being_observed()
    {
        var policy = new NetherCheckpointSkipPopupPolicy(
            maximumOpeningPolls: 10,
            unobservedOpenGracePolls: 10
        );
        var activeOpen = new NetherSkipPopupProbe(
            IsInvalidated: false,
            IsClosing: false,
            IsActive: true,
            HasOpenAnimation: true,
            IsInTransition: false,
            IsInOpenState: true,
            OpenNormalizedTime: 0.5f
        );

        Assert.Equal(NetherSkipPopupStepKind.WaitOpening, policy.Evaluate(Seq1, activeOpen).Kind);
        Assert.Equal(
            NetherSkipPopupStepKind.InvokeDecline,
            policy.Evaluate(Seq1, activeOpen with { IsInOpenState = false }).Kind
        );
    }
}
