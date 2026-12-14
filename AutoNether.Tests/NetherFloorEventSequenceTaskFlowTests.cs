#nullable enable

using System.Collections.Generic;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherFloorEventSequenceTaskFlowTests
{
    [Fact]
    public void Completed_click_task_waits_for_the_real_floor_event_sequence_before_parent_terminal()
    {
        var click = new object();
        var sequence = new object();
        var statuses = new Dictionary<object, NetherNativeActionResult>
        {
            [click] = NetherNativeActionResult.Completed("click-scheduled-unitask-void"),
            [sequence] = NetherNativeActionResult.Started("event-popup-open"),
        };
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 2);

        Assert.True(flow.Begin());
        Assert.True(flow.ObserveClickTask(click));

        NetherNativeActionResult beforeSequence = flow.Pump(task => statuses[task]);
        Assert.Equal(NetherNativeActionResultKind.Started, beforeSequence.Kind);
        Assert.Equal("awaiting-native-floor-event-sequence-task", beforeSequence.Detail);
        Assert.True(flow.IsActive);
        Assert.True(flow.HasClickEvidence);

        Assert.True(flow.ObserveEventSequenceTask(sequence));
        NetherNativeActionResult popupOpen = flow.Pump(task => statuses[task]);
        Assert.Equal(NetherNativeActionResultKind.Started, popupOpen.Kind);
        Assert.Equal("event-popup-open", popupOpen.Detail);

        statuses[sequence] = NetherNativeActionResult.Completed("event-option-confirmed");
        NetherNativeActionResult terminal = flow.Pump(task => statuses[task]);
        Assert.Equal(NetherNativeActionResultKind.Completed, terminal.Kind);
        Assert.Equal("event-option-confirmed", terminal.Detail);
        Assert.False(flow.IsActive);
    }

    [Fact]
    public void Missing_floor_event_sequence_is_bounded_and_never_converted_to_click_completion()
    {
        var click = new object();
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 1);
        Assert.True(flow.Begin());
        Assert.True(flow.ObserveClickTask(click));

        Assert.Equal(
            NetherNativeActionResultKind.Started,
            flow.Pump(_ => NetherNativeActionResult.Completed("click-complete")).Kind
        );
        NetherNativeActionResult timeout = flow.Pump(
            _ => throw new Xunit.Sdk.XunitException("completed click must not be polled twice")
        );

        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, timeout.Kind);
        Assert.Equal("native-floor-event-sequence-task-timeout", timeout.Detail);
        Assert.False(flow.IsActive);
    }

    [Fact]
    public void Event_sequence_fault_is_terminal_and_cannot_replay_the_floor_click()
    {
        var click = new object();
        var sequence = new object();
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 2);
        Assert.True(flow.Begin());
        Assert.True(flow.ObserveClickTask(click));
        Assert.True(flow.ObserveEventSequenceTask(sequence));

        int clickPolls = 0;
        NetherNativeActionResult first = flow.Pump(task =>
        {
            if (ReferenceEquals(task, click))
            {
                clickPolls++;
                return NetherNativeActionResult.Completed("click-complete");
            }
            return NetherNativeActionResult.UnknownOutcome("event-sequence-fault");
        });

        Assert.Equal(NetherNativeActionResultKind.UnknownOutcome, first.Kind);
        Assert.Equal("event-sequence-fault", first.Detail);
        Assert.Equal(1, clickPolls);
        Assert.False(flow.IsActive);
    }

    [Fact]
    public void Recovered_sequence_is_polled_directly_without_replaying_a_floor_click()
    {
        var sequence = new object();
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 2);

        Assert.True(flow.BeginRecovered(sequence));
        Assert.True(flow.HasEventSequenceEvidence);

        int polls = 0;
        NetherNativeActionResult pending = flow.Pump(task =>
        {
            Assert.Same(sequence, task);
            polls++;
            return NetherNativeActionResult.Started("recovered-event-popup-open");
        });
        Assert.Equal(NetherNativeActionResultKind.Started, pending.Kind);

        NetherNativeActionResult complete = flow.Pump(task =>
        {
            Assert.Same(sequence, task);
            polls++;
            return NetherNativeActionResult.Completed("recovered-event-confirmed");
        });
        Assert.Equal(NetherNativeActionResultKind.Completed, complete.Kind);
        Assert.Equal(2, polls);
        Assert.False(flow.IsActive);
    }

    [Fact]
    public void State_machine_observed_sequence_waits_for_terminal_exit_without_polling_pooled_task()
    {
        var click = new object();
        var stateMachineTask = new object();
        var wrapperTask = new object();
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 2);

        Assert.True(flow.Begin());
        Assert.True(flow.ObserveClickTask(click));
        Assert.True(flow.ObserveEventSequenceStateMachineExit(
            stateMachineTask,
            runnerIdentity: 42,
            state: 0,
            taskStatus: "Pending",
            builderException: string.Empty
        ));
        Assert.True(flow.HasEventSequenceEvidence);

        // Wrapper postfix arriving after the initial MoveNext must not clobber state-machine tracking.
        Assert.True(flow.ObserveEventSequenceTask(wrapperTask));
        // Unrelated runner must be rejected.
        Assert.False(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 99,
            state: -2,
            taskStatus: "Succeeded",
            builderException: string.Empty
        ));

        NetherNativeActionResult pending = flow.Pump(task =>
        {
            if (ReferenceEquals(task, click))
                return NetherNativeActionResult.Completed("click-complete");
            throw new Xunit.Sdk.XunitException("state-machine sequence must not poll pooled UniTask");
        });
        Assert.Equal(NetherNativeActionResultKind.Started, pending.Kind);
        Assert.Equal("awaiting-native-floor-event-sequence-state-machine", pending.Detail);

        Assert.True(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 42,
            state: -2,
            taskStatus: "Succeeded",
            builderException: string.Empty
        ));
        NetherNativeActionResult terminal = flow.Pump(
            _ => throw new Xunit.Sdk.XunitException("terminal state-machine sequence must not poll")
        );
        Assert.Equal(NetherNativeActionResultKind.Completed, terminal.Kind);
        Assert.Equal("floor-event-sequence-terminal:Succeeded", terminal.Detail);
        Assert.False(flow.IsActive);
    }

    [Theory]
    [InlineData(-2, "Faulted", "", false, "UnknownOutcome", "floor-event-sequence-terminal-faulted")]
    [InlineData(-2, "Canceled", "", false, "UnknownOutcome", "floor-event-sequence-terminal-canceled")]
    [InlineData(-2, "Succeeded", "", false, "Completed", "floor-event-sequence-terminal:Succeeded")]
    [InlineData(-2, "", "", false, "UnknownOutcome", "floor-event-sequence-terminal-unverified:empty")]
    [InlineData(-2, "Pending", "", false, "UnknownOutcome", "floor-event-sequence-terminal-unverified:Pending")]
    [InlineData(0, "", "", true, "UnknownOutcome", "floor-event-sequence-terminal-recycled")]
    [InlineData(0, "Succeeded", "", true, "UnknownOutcome", "floor-event-sequence-terminal-recycled")]
    [InlineData(0, "Pending", "System.InvalidOperationException:boom", false, "UnknownOutcome", "floor-event-sequence-exception:System.InvalidOperationException:boom")]
    public void State_machine_terminal_outcomes_fail_closed_when_unverified_or_recycled(
        int state,
        string taskStatus,
        string builderException,
        bool recycledTerminal,
        string expectedKind,
        string expectedDetail
    )
    {
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 2);
        Assert.True(flow.BeginRecovered(new object(), stateMachineObserved: true, runnerIdentity: 77));
        Assert.True(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 77,
            state: state,
            taskStatus: taskStatus,
            builderException: builderException,
            recycledTerminal: recycledTerminal
        ));

        NetherNativeActionResult result = flow.Pump(
            _ => throw new Xunit.Sdk.XunitException("state-machine sequence must not poll pooled UniTask")
        );
        Assert.Equal(Enum.Parse<NetherNativeActionResultKind>(expectedKind), result.Kind);
        Assert.Equal(expectedDetail, result.Detail);
        Assert.False(flow.IsActive);
    }

    [Fact]
    public void Zero_runner_identity_is_rejected_once_a_positive_runner_is_tracked()
    {
        var flow = new NetherFloorEventSequenceTaskFlow(maximumMissingPolls: 2);
        Assert.True(flow.BeginRecovered(new object(), stateMachineObserved: true, runnerIdentity: 42));

        // While active, runnerIdentity == 0 must not spoof or complete the tracked runner.
        Assert.False(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 0,
            state: -2,
            taskStatus: "Succeeded",
            builderException: string.Empty
        ));

        NetherNativeActionResult stillPending = flow.Pump(
            _ => throw new Xunit.Sdk.XunitException("state-machine sequence must not poll pooled UniTask")
        );
        Assert.Equal(NetherNativeActionResultKind.Started, stillPending.Kind);

        // Matching runner completes normally.
        Assert.True(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 42,
            state: -2,
            taskStatus: "Succeeded",
            builderException: string.Empty
        ));

        // Even after a terminal result is latched, runnerIdentity == 0 and mismatched runners are rejected.
        Assert.False(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 0,
            state: -2,
            taskStatus: "Faulted",
            builderException: string.Empty
        ));
        Assert.False(flow.ObserveEventSequenceStateMachineExit(
            new object(),
            runnerIdentity: 99,
            state: -2,
            taskStatus: "Faulted",
            builderException: string.Empty
        ));

        NetherNativeActionResult terminal = flow.Pump(
            _ => throw new Xunit.Sdk.XunitException("terminal state-machine sequence must not poll")
        );
        Assert.Equal(NetherNativeActionResultKind.Completed, terminal.Kind);
        Assert.Equal("floor-event-sequence-terminal:Succeeded", terminal.Detail);
    }
}
