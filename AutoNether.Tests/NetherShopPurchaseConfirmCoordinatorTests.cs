#nullable enable

using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherShopPurchaseConfirmCoordinatorTests
{
    [Fact]
    public void Waits_for_owned_confirm_popup_then_invokes_it_exactly_once()
    {
        var coordinator = new NetherShopPurchaseConfirmCoordinator(maximumPendingPumps: 2);
        var owner = new NetherShopPurchaseCloseOwner(
            NetherActionKind.SelectFloor,
            Generation: 5,
            Sequence: 9,
            ContentId: 42,
            ContentAmount: 1,
            GoldCost: 30
        );
        int calls = 0;

        Assert.True(coordinator.Begin(owner));
        Assert.Equal(
            NetherNativeActionResultKind.Started,
            coordinator.Pump(() =>
            {
                calls++;
                return NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup");
            }).Kind
        );
        Assert.Equal(NetherShopPurchaseConfirmStage.AwaitingPopup, coordinator.Stage);
        Assert.Equal(
            NetherNativeActionResultKind.Completed,
            coordinator.Pump(() =>
            {
                calls++;
                return NetherNativeActionResult.Completed("shop-purchase-confirm-invoked");
            }).Kind
        );
        Assert.Equal(NetherShopPurchaseConfirmStage.Confirmed, coordinator.Stage);
        Assert.Equal(2, calls);

        Assert.Equal(
            NetherNativeActionResultKind.Completed,
            coordinator.Pump(() =>
            {
                calls++;
                return NetherNativeActionResult.Completed("must-not-reinvoke");
            }).Kind
        );
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Missing_popup_is_bounded_and_fault_is_sticky_without_confirm_replay()
    {
        var coordinator = new NetherShopPurchaseConfirmCoordinator(maximumPendingPumps: 1);
        var owner = new NetherShopPurchaseCloseOwner(
            NetherActionKind.SelectFloor,
            Generation: 5,
            Sequence: 9,
            ContentId: 42,
            ContentAmount: 1,
            GoldCost: 30
        );
        int calls = 0;

        Assert.True(coordinator.Begin(owner));
        Assert.Equal(NetherNativeActionResultKind.Started, coordinator.Pump(Awaiting).Kind);
        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, coordinator.Pump(Awaiting).Kind);
        Assert.Equal(NetherShopPurchaseConfirmStage.Faulted, coordinator.Stage);
        Assert.Equal(
            NetherNativeActionResultKind.BindingUnavailable,
            coordinator.Pump(() => throw new Xunit.Sdk.XunitException("must not retry")).Kind
        );
        Assert.Equal(2, calls);

        NetherNativeActionResult Awaiting()
        {
            calls++;
            return NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup");
        }
    }

    [Fact]
    public void Completed_purchase_task_bypasses_missing_confirm_popup_and_failed_task_faults_immediately()
    {
        var owner = new NetherShopPurchaseCloseOwner(
            NetherActionKind.SelectFloor,
            Generation: 5,
            Sequence: 9,
            ContentId: 860,
            ContentAmount: 1,
            GoldCost: 300
        );

        // Live 2026-12 client path: OnPurchaseContentAsync never opens NetherShopConfirmPopup.
        // Pump 1 sees pending purchase task; Pump 2 sees Completed purchase task and bypasses confirm.
        var bypass = new NetherShopPurchaseConfirmCoordinator(maximumPendingPumps: 5);
        int taskPolls = 0;
        Assert.True(bypass.Begin(owner));
        Assert.Equal(
            NetherNativeActionResultKind.Started,
            bypass.Pump(
                () => NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup"),
                () => ++taskPolls == 1
                    ? NetherNativeActionResult.Started("awaiting-native-result")
                    : NetherNativeActionResult.Completed("native-result-succeeded")
            ).Kind
        );
        Assert.Equal(NetherShopPurchaseConfirmStage.AwaitingPopup, bypass.Stage);

        NetherNativeActionResult completed = bypass.Pump(
            () => NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup"),
            () => ++taskPolls == 1
                ? NetherNativeActionResult.Started("awaiting-native-result")
                : NetherNativeActionResult.Completed("native-result-succeeded")
        );
        Assert.Equal(NetherNativeActionResultKind.Completed, completed.Kind);
        Assert.Equal(NetherShopPurchaseConfirmCoordinator.BypassedByCompletedTaskDetail, completed.Detail);
        Assert.Equal(NetherShopPurchaseConfirmStage.Confirmed, bypass.Stage);

        // Faulted purchase task while awaiting confirm fails closed immediately instead of waiting for timeout.
        var failed = new NetherShopPurchaseConfirmCoordinator(maximumPendingPumps: 50);
        Assert.True(failed.Begin(owner));
        NetherNativeActionResult fault = failed.Pump(
            () => NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup"),
            () => NetherNativeActionResult.BindingUnavailable("native-task-faulted")
        );
        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, fault.Kind);
        Assert.Contains("shop-purchase-child", fault.Detail);
        Assert.Equal(NetherShopPurchaseConfirmStage.Faulted, failed.Stage);
    }
}
