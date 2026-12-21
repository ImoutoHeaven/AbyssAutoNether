#nullable enable

using System;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherCodeConfirmTaskInvokerTests
{
    [Fact]
    public void Invoke_calls_exact_closure_confirmation_task_once_with_live_closure_state()
    {
        CodeOfferClosureTestFixture.Reset();
        var party = new CodeOfferClosureTestFixture.FakePartyModel();
        var token = new CodeOfferClosureTestFixture.FakeCancellationToken(37);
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
        controller.BindConfirm(closure.OnConfirm);

        bool invoked = NetherCodeConfirmTaskInvoker.TryInvoke(
            controller,
            typeof(CodeOfferClosureTestFixture.FakeUtility),
            20016,
            CodeOfferClosureTestFixture.ConfirmBinding(),
            out object? task,
            out string error
        );

        Assert.True(invoked, error);
        Assert.Same(CodeOfferClosureTestFixture.FakeUtility.ReturnedTask, task);
        Assert.Equal(1, CodeOfferClosureTestFixture.FakeUtility.ConfirmCallCount);
        Assert.Same(closure, CodeOfferClosureTestFixture.FakeUtility.InvokedClosure);
        Assert.Equal(20016, CodeOfferClosureTestFixture.FakeUtility.ConfirmedCodeId);
    }

    [Fact]
    public void Invoke_fails_before_native_call_when_closure_controller_mismatches_or_action_is_null()
    {
        CodeOfferClosureTestFixture.Reset();
        var party = new CodeOfferClosureTestFixture.FakePartyModel();
        var token = new CodeOfferClosureTestFixture.FakeCancellationToken(37);
        var uninitialized = new CodeOfferClosureTestFixture.FakeController(1, party, token);

        Assert.False(NetherCodeConfirmTaskInvoker.TryInvoke(
            uninitialized,
            typeof(CodeOfferClosureTestFixture.FakeUtility),
            10012,
            CodeOfferClosureTestFixture.ConfirmBinding(),
            out object? nullActionTask,
            out string nullActionError
        ));
        Assert.Null(nullActionTask);
        Assert.Equal(0, CodeOfferClosureTestFixture.FakeUtility.ConfirmCallCount);
        Assert.Contains("null-confirm-action", nullActionError, StringComparison.Ordinal);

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
        activeController.BindConfirm(closure.OnConfirm);

        Assert.False(NetherCodeConfirmTaskInvoker.TryInvoke(
            activeController,
            typeof(CodeOfferClosureTestFixture.FakeUtility),
            10012,
            CodeOfferClosureTestFixture.ConfirmBinding(),
            out object? mismatchTask,
            out string mismatchError
        ));
        Assert.Null(mismatchTask);
        Assert.Equal(0, CodeOfferClosureTestFixture.FakeUtility.ConfirmCallCount);
        Assert.Contains("closure-controller-mismatch", mismatchError, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_rejects_closure_when_nether_type_member_type_mismatches_controller()
    {
        bool resolved = NetherCodeConfirmTaskInvoker.TryResolve(
            typeof(CodeOfferClosureTestFixture.FakeController),
            typeof(CodeOfferClosureTestFixture.MismatchedNetherTypeUtility),
            CodeOfferClosureTestFixture.ConfirmBinding(),
            out string error,
            out NetherCodeOfferClosureBinding? binding
        );

        Assert.False(resolved);
        Assert.Null(binding);
        Assert.Contains("closure:no-exact", error, StringComparison.Ordinal);
    }
}

internal static class CodeOfferClosureTestFixture
{
    public static void Reset() => FakeUtility.Reset();

    public static NetherCodePopupInteropMethodBinding ConfirmBinding() => new(
        "confirm-shape",
        null,
        new[] { "System.Int64" },
        typeof(FakeUniTask).FullName!
    ) { IsStatic = false, SignatureOnly = true };

    public static NetherCodePopupInteropMethodBinding CancelBinding() => new(
        "cancel-shape",
        null,
        Array.Empty<string>(),
        typeof(FakeUniTask).FullName!
    ) { IsStatic = false, SignatureOnly = true };

    public class FakeControllerBase
    {
        protected readonly FakeCancellationToken _cancellationToken;

        protected FakeControllerBase(FakeCancellationToken cancellationToken) =>
            _cancellationToken = cancellationToken;
    }

    public sealed class FakeController : FakeControllerBase
    {
        private readonly int _netherType;
        private readonly FakePartyModel _partyModel;
        private Action<long>? _onConfirm;
        private Action? _onCancel;

        public FakeController(int netherType, FakePartyModel partyModel, FakeCancellationToken cancellationToken)
            : base(cancellationToken)
        {
            _netherType = netherType;
            _partyModel = partyModel;
        }

        public int NetherTypeValue => _netherType;
        public FakePartyModel PartyModelValue => _partyModel;

        public void BindConfirm(Action<long> onConfirm) => _onConfirm = onConfirm;
        public void BindCancel(Action onCancel) => _onCancel = onCancel;
    }

    public sealed class FakePartyModel;

    public sealed class FakeCompletionSource;

    public readonly record struct FakeCancellationToken(int Value);

    public sealed class FakeUniTask;

    public static class FakeUtility
    {
        public sealed class DisplayClosure
        {
            public FakeController controller { get; }
            public int netherType { get; }
            public FakePartyModel partyModel { get; }
            public bool showAbyssCodeReceivedPopup { get; }
            public FakeCancellationToken ct { get; }
            public FakeCompletionSource selectionCompleted { get; }

            public DisplayClosure(
                FakeController controller,
                int netherType,
                FakePartyModel partyModel,
                bool showAbyssCodeReceivedPopup,
                FakeCancellationToken ct,
                FakeCompletionSource selectionCompleted
            )
            {
                this.controller = controller;
                this.netherType = netherType;
                this.partyModel = partyModel;
                this.showAbyssCodeReceivedPopup = showAbyssCodeReceivedPopup;
                this.ct = ct;
                this.selectionCompleted = selectionCompleted;
            }

            public void OnConfirm(long codeId)
            {
            }

            public void OnCancel()
            {
            }

            public FakeUniTask ConfirmAsync(long selectedCodeId)
            {
                ConfirmCallCount++;
                InvokedClosure = this;
                ConfirmedCodeId = selectedCodeId;
                return ReturnedTask;
            }

            public FakeUniTask CancelAsync()
            {
                CancelCallCount++;
                InvokedClosure = this;
                return ReturnedTask;
            }
        }

        public static readonly FakeUniTask ReturnedTask = new();
        public static int ConfirmCallCount { get; private set; }
        public static int CancelCallCount { get; private set; }
        public static DisplayClosure? InvokedClosure { get; private set; }
        public static long ConfirmedCodeId { get; private set; }

        public static void Reset()
        {
            ConfirmCallCount = 0;
            CancelCallCount = 0;
            InvokedClosure = null;
            ConfirmedCodeId = 0;
        }
    }

    public static class MismatchedNetherTypeUtility
    {
        public sealed class DisplayClosure
        {
            public FakeController controller { get; } = null!;
            public string netherType { get; } = string.Empty;
            public FakePartyModel partyModel { get; } = null!;
            public bool showAbyssCodeReceivedPopup { get; }
            public FakeCancellationToken ct { get; }
            public FakeCompletionSource selectionCompleted { get; } = null!;

            public FakeUniTask ConfirmAsync(long selectedCodeId) => new();
        }
    }
}
