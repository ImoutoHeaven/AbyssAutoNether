using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherCodePopupNativeBindingTests
{
    [Fact]
    public void Confirm_descriptor_selects_only_the_exact_generated_confirm_delegate()
    {
        NetherNativeMethodDescriptor expected = NetherCodePopupNativeBinding.ConfirmDescriptor(
            "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupController"
        );
        NetherNativeBindingSelection selected = NetherNativeMethodBindingSelector.Select(
            expected,
            [
                new NetherNativeMethodDescriptor(
                    NetherCodePopupNativeBinding.CancelCallback,
                    new[] { "UniRx.Unit", "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupController" },
                    "System.Void"
                ),
                expected,
            ]
        );

        Assert.Equal(NetherNativeActionResultKind.Started, selected.ResultKind);
        Assert.Equal(NetherCodePopupNativeBinding.ConfirmCallback, selected.Method!.Name);
    }

    [Fact]
    public void Keep_uses_the_exact_cancel_callback_not_the_confirm_or_detail_callback()
    {
        const string controller = "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupController";
        NetherNativeMethodDescriptor expected = NetherCodePopupNativeBinding.CancelDescriptor(controller);

        NetherNativeBindingSelection selected = NetherNativeMethodBindingSelector.Select(
            expected,
            [
                NetherCodePopupNativeBinding.ConfirmDescriptor(controller),
                new NetherNativeMethodDescriptor(
                    NetherCodePopupNativeBinding.DetailCallback,
                    new[] { "System.Int32", controller, "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopup" },
                    "System.Void"
                ),
                expected,
            ]
        );

        Assert.Equal(NetherNativeActionResultKind.Started, selected.ResultKind);
        Assert.Equal(NetherCodePopupNativeBinding.CancelCallback, selected.Method!.Name);
    }

    [Fact]
    public void Keep_cancel_sequence_requires_the_exact_closure_instance_generated_task_signature()
    {
        NetherNativeMethodDescriptor expected = NetherCodePopupNativeBinding.CancelSequenceDescriptor;

        NetherNativeBindingSelection selected = NetherNativeMethodBindingSelector.Select(
            expected,
            [
                expected with { IsStatic = true },
                expected with { ParameterTypeNames = new[] { "System.Int64" } },
                expected with { ReturnTypeName = "System.Void" },
                expected with { IsStatic = false },
            ]
        );

        Assert.Equal(NetherNativeActionResultKind.Started, selected.ResultKind);
        Assert.False(selected.Method!.IsStatic);
    }

    [Fact]
    public void Keep_cancel_sequence_rejects_a_static_lookalike_when_no_exact_instance_target_exists()
    {
        NetherNativeMethodDescriptor expected = NetherCodePopupNativeBinding.CancelSequenceDescriptor;

        NetherNativeBindingSelection selected = NetherNativeMethodBindingSelector.Select(
            expected,
            [expected with { IsStatic = true }]
        );

        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, selected.ResultKind);
        Assert.Null(selected.Method);
    }
}
