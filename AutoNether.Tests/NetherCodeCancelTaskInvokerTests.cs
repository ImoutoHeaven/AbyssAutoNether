#nullable enable

using System;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherCodeCancelTaskInvokerTests
{
    [Fact]
    public void Invoke_calls_exact_closure_cancel_task_once_with_live_closure_state()
    {
        CodeOfferClosureTestFixture.Reset();
        var party = new CodeOfferClosureTestFixture.FakePartyModel();
        var token = new CodeOfferClosureTestFixture.FakeCancellationToken(41);
        var completion = new CodeOfferClosureTestFixture.FakeCompletionSource();
        var controller = new CodeOfferClosureTestFixture.FakeController(1, party, token);
        var closure = new CodeOfferClosureTestFixture.FakeUtility.DisplayClosure(
            controller,
            1,
            party,
            true,
            token,
            completion
        );
        controller.BindCancel(closure.OnCancel);

        bool invoked = NetherCodeCancelTaskInvoker.TryInvoke(
            controller,
            typeof(CodeOfferClosureTestFixture.FakeUtility),
            CodeOfferClosureTestFixture.CancelBinding(),
            out object? task,
            out string error
        );

        Assert.True(invoked, error);
        Assert.Same(CodeOfferClosureTestFixture.FakeUtility.ReturnedTask, task);
        Assert.Equal(1, CodeOfferClosureTestFixture.FakeUtility.CancelCallCount);
        Assert.Same(closure, CodeOfferClosureTestFixture.FakeUtility.InvokedClosure);
    }

    [Fact]
    public void Invoke_fails_before_native_call_when_closure_controller_mismatches_or_action_is_null()
    {
        CodeOfferClosureTestFixture.Reset();
        var party = new CodeOfferClosureTestFixture.FakePartyModel();
        var token = new CodeOfferClosureTestFixture.FakeCancellationToken(41);
        var uninitialized = new CodeOfferClosureTestFixture.FakeController(1, party, token);

        Assert.False(NetherCodeCancelTaskInvoker.TryInvoke(
            uninitialized,
            typeof(CodeOfferClosureTestFixture.FakeUtility),
            CodeOfferClosureTestFixture.CancelBinding(),
            out object? nullActionTask,
            out string nullActionError
        ));
        Assert.Null(nullActionTask);
        Assert.Equal(0, CodeOfferClosureTestFixture.FakeUtility.CancelCallCount);
        Assert.Contains("null-cancel-action", nullActionError, StringComparison.Ordinal);

        var otherController = new CodeOfferClosureTestFixture.FakeController(1, party, token);
        var closure = new CodeOfferClosureTestFixture.FakeUtility.DisplayClosure(
            otherController,
            1,
            party,
            true,
            token,
            new CodeOfferClosureTestFixture.FakeCompletionSource()
        );
        var activeController = new CodeOfferClosureTestFixture.FakeController(1, party, token);
        activeController.BindCancel(closure.OnCancel);

        Assert.False(NetherCodeCancelTaskInvoker.TryInvoke(
            activeController,
            typeof(CodeOfferClosureTestFixture.FakeUtility),
            CodeOfferClosureTestFixture.CancelBinding(),
            out object? mismatchTask,
            out string mismatchError
        ));
        Assert.Null(mismatchTask);
        Assert.Equal(0, CodeOfferClosureTestFixture.FakeUtility.CancelCallCount);
        Assert.Contains("closure-controller-mismatch", mismatchError, StringComparison.Ordinal);
    }
}
