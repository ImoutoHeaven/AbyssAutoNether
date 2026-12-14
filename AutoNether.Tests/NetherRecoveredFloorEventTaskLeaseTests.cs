#nullable enable

using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherRecoveredFloorEventTaskLeaseTests
{
    [Fact]
    public void Exact_current_controller_task_can_be_claimed_once_by_its_new_popup()
    {
        var controller = new object();
        var task = new object();
        var popup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.True(lease.ObserveSequence(controller, generation: 2, task, popupSequenceBaseline: 4));
        Assert.True(lease.ObservePopup(controller, generation: 2, popup, sequence: 5));
        Assert.True(lease.TryClaim(controller, generation: 2, popup, sequence: 5, out object? claimed));
        Assert.Same(task, claimed);
        Assert.False(lease.TryClaim(controller, generation: 2, popup, sequence: 5, out _));
    }

    [Fact]
    public void Stale_controller_generation_or_popup_cannot_claim_the_task()
    {
        var controller = new object();
        var task = new object();
        var popup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.True(lease.ObserveSequence(controller, generation: 3, task, popupSequenceBaseline: 8));
        Assert.True(lease.ObservePopup(controller, generation: 3, popup, sequence: 9));

        Assert.False(lease.TryClaim(new object(), generation: 3, popup, sequence: 9, out _));
        Assert.False(lease.TryClaim(controller, generation: 2, popup, sequence: 9, out _));
        Assert.False(lease.TryClaim(controller, generation: 3, new object(), sequence: 9, out _));
        Assert.False(lease.TryClaim(controller, generation: 3, popup, sequence: 10, out _));
        Assert.True(lease.TryClaim(controller, generation: 3, popup, sequence: 9, out object? claimed));
        Assert.Same(task, claimed);
    }

    [Fact]
    public void New_unclaimed_sequence_supersedes_old_evidence_and_popup_must_be_newer()
    {
        var controller = new object();
        var firstTask = new object();
        var secondTask = new object();
        var oldPopup = new object();
        var newPopup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.True(lease.ObserveSequence(controller, generation: 4, firstTask, popupSequenceBaseline: 10));
        Assert.False(lease.ObservePopup(controller, generation: 4, oldPopup, sequence: 10));
        Assert.True(lease.ObserveSequence(controller, generation: 4, secondTask, popupSequenceBaseline: 12));
        Assert.True(lease.ObservePopup(controller, generation: 4, newPopup, sequence: 13));

        Assert.False(lease.TryClaim(controller, generation: 4, oldPopup, sequence: 10, out _));
        Assert.True(lease.TryClaim(controller, generation: 4, newPopup, sequence: 13, out object? claimed));
        Assert.Same(secondTask, claimed);
    }

    [Fact]
    public void Popup_observed_immediately_before_sequence_can_be_claimed_once()
    {
        var controller = new object();
        var task = new object();
        var popup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.False(lease.ObservePopup(controller, generation: 6, popup, sequence: 7));
        Assert.True(lease.ObserveSequence(controller, generation: 6, task, popupSequenceBaseline: 7));

        Assert.True(lease.HasBoundPopup);
        Assert.True(lease.CanClaim(controller, generation: 6, popup, sequence: 7));
        Assert.True(lease.TryClaim(controller, generation: 6, popup, sequence: 7, out object? claimed));
        Assert.Same(task, claimed);
        Assert.False(lease.TryClaim(controller, generation: 6, popup, sequence: 7, out _));
    }

    [Fact]
    public void Popup_first_recovery_rejects_non_immediate_or_mismatched_evidence()
    {
        var controller = new object();
        var task = new object();
        var oldPopup = new object();
        var currentPopup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.False(lease.ObservePopup(controller, generation: 6, oldPopup, sequence: 7));
        Assert.True(lease.ObserveSequence(controller, generation: 6, task, popupSequenceBaseline: 8));
        Assert.False(lease.TryClaim(controller, generation: 6, oldPopup, sequence: 7, out _));

        Assert.True(lease.ObservePopup(controller, generation: 6, currentPopup, sequence: 9));
        Assert.False(lease.TryClaim(new object(), generation: 6, currentPopup, sequence: 9, out _));
        Assert.False(lease.TryClaim(controller, generation: 5, currentPopup, sequence: 9, out _));
        Assert.False(lease.TryClaim(controller, generation: 6, new object(), sequence: 9, out _));
        Assert.False(lease.TryClaim(controller, generation: 6, currentPopup, sequence: 10, out _));
        Assert.True(lease.TryClaim(controller, generation: 6, currentPopup, sequence: 9, out _));
    }

    [Fact]
    public void Multi_movenext_exits_preserve_bound_popup_across_same_zero_and_adopted_runner_identities()
    {
        var controller = new object();
        var task1 = new object();
        var task2 = new object();
        var task3 = new object();
        var task4 = new object();
        var popup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        // Start with runnerIdentity == 0 and bind a popup.
        Assert.True(lease.ObserveSequence(controller, generation: 2, task1, popupSequenceBaseline: 10, stateMachineObserved: true, runnerIdentity: 0));
        Assert.True(lease.ObservePopup(controller, generation: 2, popup, sequence: 11));
        Assert.True(lease.HasBoundPopup);

        // 0 -> 0 preserves bound popup and updates task.
        Assert.True(lease.ObserveSequence(controller, generation: 2, task2, popupSequenceBaseline: 11, stateMachineObserved: true, runnerIdentity: 0));
        Assert.True(lease.HasBoundPopup);

        // 0 -> >0 adopts runnerIdentity, updates task, and preserves bound popup.
        Assert.True(lease.ObserveSequence(controller, generation: 2, task3, popupSequenceBaseline: 11, stateMachineObserved: true, runnerIdentity: 55));
        Assert.True(lease.HasBoundPopup);

        // >0 -> 0 is rejected without wiping the bound popup.
        Assert.False(lease.ObserveSequence(controller, generation: 2, new object(), popupSequenceBaseline: 11, stateMachineObserved: true, runnerIdentity: 0));
        Assert.True(lease.HasBoundPopup);

        // Same positive runnerIdentity updates task and preserves bound popup.
        Assert.True(lease.ObserveSequence(controller, generation: 2, task4, popupSequenceBaseline: 11, stateMachineObserved: true, runnerIdentity: 55));
        Assert.True(lease.HasBoundPopup);

        Assert.True(lease.TryClaim(
            controller,
            generation: 2,
            popup,
            sequence: 11,
            out object? claimedTask,
            out bool stateMachineObserved,
            out long runnerIdentity
        ));
        Assert.Same(task4, claimedTask);
        Assert.True(stateMachineObserved);
        Assert.Equal(55, runnerIdentity);

        // Second claim fails and outputs reset defaults.
        Assert.False(lease.TryClaim(
            controller,
            generation: 2,
            popup,
            sequence: 11,
            out object? secondTask,
            out bool secondObserved,
            out long secondRunner
        ));
        Assert.Null(secondTask);
        Assert.False(secondObserved);
        Assert.Equal(0, secondRunner);
    }

    [Fact]
    public void Wrapper_postfix_after_state_machine_observation_does_not_clobber_tracking_or_bound_popup()
    {
        var controller = new object();
        var stateMachineTask = new object();
        var wrapperTask = new object();
        var popup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.True(lease.ObserveSequence(controller, generation: 3, stateMachineTask, popupSequenceBaseline: 4, stateMachineObserved: true, runnerIdentity: 88));
        Assert.True(lease.ObservePopup(controller, generation: 3, popup, sequence: 5));
        Assert.True(lease.IsStateMachineObserved);

        // Wrapper postfix arrives later for the same controller/generation.
        Assert.True(lease.ObserveSequence(controller, generation: 3, wrapperTask, popupSequenceBaseline: 5, stateMachineObserved: false, runnerIdentity: 0));
        Assert.True(lease.IsStateMachineObserved);
        Assert.True(lease.HasBoundPopup);

        Assert.True(lease.TryClaim(
            controller,
            generation: 3,
            popup,
            sequence: 5,
            out object? claimedTask,
            out bool stateMachineObserved,
            out long runnerIdentity
        ));
        Assert.Same(stateMachineTask, claimedTask);
        Assert.True(stateMachineObserved);
        Assert.Equal(88, runnerIdentity);
    }

    [Fact]
    public void InvalidateRunner_requires_matching_controller_generation_and_positive_runner_identity()
    {
        var controller = new object();
        var task = new object();
        var popup = new object();
        var lease = new NetherRecoveredFloorEventTaskLease();

        Assert.True(lease.ObserveSequence(controller, generation: 5, task, popupSequenceBaseline: 1, stateMachineObserved: true, runnerIdentity: 123));
        Assert.True(lease.ObservePopup(controller, generation: 5, popup, sequence: 2));

        // Wrong controller, wrong generation, wrong runner, and 0 runner must all be rejected.
        Assert.False(lease.InvalidateRunner(new object(), generation: 5, runnerIdentity: 123));
        Assert.False(lease.InvalidateRunner(controller, generation: 4, runnerIdentity: 123));
        Assert.False(lease.InvalidateRunner(controller, generation: 5, runnerIdentity: 999));
        Assert.False(lease.InvalidateRunner(controller, generation: 5, runnerIdentity: 0));
        Assert.True(lease.HasBoundPopup);

        // Exact match invalidates and clears the lease.
        Assert.True(lease.InvalidateRunner(controller, generation: 5, runnerIdentity: 123));
        Assert.False(lease.HasBoundPopup);
        Assert.False(lease.CanClaim(controller, generation: 5, popup, sequence: 2));
    }
}
