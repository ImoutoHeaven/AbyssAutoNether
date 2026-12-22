#nullable enable

using System;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

/// <summary>
/// Truthful production-core characterization: child completion deliberately leaves both the
/// popup and original SelectFloor parent pending.  Only the same production runtime may issue
/// a Shop close, advance a reload epoch, or release the parent gate.
/// </summary>
public class NetherOwnedPopupNativeStageRuntimeTests
{
    [Fact]
    public void Shop_buy_runs_one_child_then_one_exact_close_before_parent_gate_is_released()
    {
        var port = new FakePort(NetherRuntimePopupKind.Shop);
        var runtime = new NetherOwnedPopupNativeStageRuntime(port, maximumPendingPumps: 2);
        NetherPlannedAction parent = Parent();
        NetherRuntimePopupContext popup = Popup(NetherRuntimePopupKind.Shop);
        NetherPlannedAction buy = new(NetherActionKind.BuyShopItem)
        {
            ContentId = 42,
            ContentAmount = 1,
            GoldCost = 7,
        };

        Assert.Equal(NetherNativeActionResultKind.Started, runtime.Dispatch(parent, popup, buy).Kind);
        Assert.Equal(1, port.BuyInvocations);
        Assert.True(port.PopupLive);
        Assert.Equal(0, port.ParentPolls);

        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, runtime.Pump().Kind); // confirm popup → exact confirm
        Assert.Equal(1, port.ConfirmInvocations);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, runtime.Pump().Kind); // child terminal → close pending
        Assert.True(port.PopupLive);
        Assert.Equal(0, port.CloseInvocations);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, runtime.Pump().Kind); // exactly one close
        Assert.Equal(1, port.CloseInvocations);
        Assert.False(port.PopupLive);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Completed, runtime.Pump().Kind);
        Assert.Equal(0, port.ParentPolls);
    }

    [Fact]
    public void Shop_buy_without_confirm_modal_advances_to_exact_close_when_purchase_task_completes_once()
    {
        var port = new FakePort(NetherRuntimePopupKind.Shop)
        {
            HasConfirmPopup = false,
            ShopPurchasePendingPolls = 1,
            ClearTaskOnCompletion = true,
        };
        var runtime = new NetherOwnedPopupNativeStageRuntime(port, maximumPendingPumps: 5);
        NetherPlannedAction parent = Parent();
        NetherRuntimePopupContext popup = Popup(NetherRuntimePopupKind.Shop);
        NetherPlannedAction buy = new(NetherActionKind.BuyShopItem)
        {
            ContentId = 860,
            ContentAmount = 1,
            GoldCost = 300,
        };

        Assert.Equal(NetherNativeActionResultKind.Started, runtime.Dispatch(parent, popup, buy).Kind);
        Assert.Equal(1, port.BuyInvocations);

        // Pump 1: no confirm popup, OnPurchaseContentAsync still awaiting HTTP + ContentAcquiredPopup.
        NetherOwnedPopupNativeStagePumpResult pump1 = runtime.Pump();
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, pump1.Kind);
        Assert.Equal("shop-purchase-confirm-awaiting-popup", pump1.Native.Detail);
        Assert.Equal(0, port.CloseInvocations);

        // Pump 2: no confirm popup, OnPurchaseContentAsync completes (and bridge clears one-shot task).
        NetherOwnedPopupNativeStagePumpResult pump2 = runtime.Pump();
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, pump2.Kind);
        Assert.Equal("shop-purchase-child-complete", pump2.Native.Detail);
        Assert.Equal(2, port.PurchaseTaskPolls);
        Assert.Equal(0, port.CloseInvocations);

        // Pump 3: transitions directly to InvokeExactShopClose without re-polling the cleared task.
        NetherOwnedPopupNativeStagePumpResult pump3 = runtime.Pump();
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, pump3.Kind);
        Assert.Equal("shop-purchase-close-invoked", pump3.Native.Detail);
        Assert.Equal(2, port.PurchaseTaskPolls);
        Assert.Equal(1, port.CloseInvocations);
        Assert.False(port.PopupLive);

        // Pump 4: releases parent gate cleanly.
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Completed, runtime.Pump().Kind);
        Assert.Equal(1, port.CloseInvocations);
    }

    [Fact]
    public void Shop_buy_without_confirm_modal_faults_closed_without_closing_shop_when_purchase_task_fails()
    {
        var port = new FakePort(NetherRuntimePopupKind.Shop)
        {
            HasConfirmPopup = false,
            FailPurchaseTask = true,
        };
        var runtime = new NetherOwnedPopupNativeStageRuntime(port, maximumPendingPumps: 5);
        NetherPlannedAction parent = Parent();
        NetherRuntimePopupContext popup = Popup(NetherRuntimePopupKind.Shop);
        NetherPlannedAction buy = new(NetherActionKind.BuyShopItem)
        {
            ContentId = 860,
            ContentAmount = 1,
            GoldCost = 300,
        };

        Assert.Equal(NetherNativeActionResultKind.Started, runtime.Dispatch(parent, popup, buy).Kind);
        NetherOwnedPopupNativeStagePumpResult fault = runtime.Pump();
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Faulted, fault.Kind);
        Assert.Contains("shop-purchase-child", fault.Native.Detail);
        Assert.Equal(0, port.CloseInvocations);
        Assert.True(port.PopupLive);
    }

    [Fact]
    public void Reload_refreshes_the_same_owner_epoch_before_select_or_keep_and_never_replays_reload()
    {
        var port = new FakePort(NetherRuntimePopupKind.CodeOffer)
        {
            ReloadStart = new NetherOwnedPopupCodeReloadStart(
                3,
                Candidates(40024),
                string.Empty
            ),
            FreshReload = new NetherCodeReloadEpochRefresh(
                new NetherCodeReloadEpochOwner(NetherActionKind.SelectFloor, 4, 8),
                2,
                Candidates(40025)
            ),
        };
        var runtime = new NetherOwnedPopupNativeStageRuntime(port, maximumPendingPumps: 2);
        port.KeepObserver = owner => runtime.ObserveKeepCancelTask(owner);
        NetherPlannedAction parent = Parent();
        NetherRuntimePopupContext epoch0 = Popup(NetherRuntimePopupKind.CodeOffer);

        Assert.Equal(NetherNativeActionResultKind.Started, runtime.Dispatch(
            parent,
            epoch0,
            new NetherPlannedAction(NetherActionKind.ReloadCode)
        ).Kind);
        Assert.Equal(1, port.ReloadInvocations);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, runtime.Pump().Kind);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.ReloadReady, runtime.Pump().Kind);

        NetherRuntimePopupContext epoch1 = epoch0 with { DecisionEpoch = 1 };
        Assert.True(runtime.CanInvokeCodeTerminal(epoch1, NetherActionKind.SelectCode));
        Assert.True(runtime.CanInvokeCodeTerminal(epoch1, NetherActionKind.KeepCode));
        Assert.False(runtime.CanInvokeCodeTerminal(epoch0, NetherActionKind.KeepCode));
        Assert.Equal(NetherNativeActionResultKind.Started, runtime.Dispatch(
            parent,
            epoch1,
            new NetherPlannedAction(NetherActionKind.KeepCode)
        ).Kind);
        Assert.Equal(1, port.KeepInvocations);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Completed, runtime.Pump().Kind);
        Assert.Equal(1, port.ReloadInvocations);
        Assert.Equal(0, port.ParentPolls);
    }

    [Fact]
    public void Fault_timeout_stale_or_off_repeat_cannot_replay_an_owned_mutation()
    {
        var port = new FakePort(NetherRuntimePopupKind.CodeOffer)
        {
            AutoObserveKeep = false,
        };
        var runtime = new NetherOwnedPopupNativeStageRuntime(port, maximumPendingPumps: 1);
        NetherPlannedAction parent = Parent();
        NetherRuntimePopupContext popup = Popup(NetherRuntimePopupKind.CodeOffer);
        NetherPlannedAction keep = new(NetherActionKind.KeepCode);

        Assert.Equal(NetherNativeActionResultKind.Started, runtime.Dispatch(parent, popup, keep).Kind);
        Assert.Equal(1, port.KeepInvocations);
        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, runtime.Dispatch(parent, popup, keep).Kind); // off/re-enable repeat
        Assert.Equal(1, port.KeepInvocations);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Pending, runtime.Pump().Kind);
        Assert.Equal(NetherOwnedPopupNativeStagePumpKind.Faulted, runtime.Pump().Kind); // bounded missing observer
        Assert.Equal(1, port.KeepInvocations);
        Assert.Equal(0, port.ParentPolls);

        runtime.Reset();
        port.PopupLive = true;
        NetherRuntimePopupContext stale = popup with { Sequence = 9 };
        Assert.Equal(NetherNativeActionResultKind.BindingUnavailable, runtime.Dispatch(parent, stale, keep).Kind);
        Assert.Equal(1, port.KeepInvocations);
    }

    private static NetherPlannedAction Parent() => new(NetherActionKind.SelectFloor)
    {
        FloorId = 12,
        FloorLevel = 2,
        FloorIndex = 1,
        ExpectedBeforeStatus = NetherSessionStatus.Play,
    };

    private static NetherRuntimePopupContext Popup(NetherRuntimePopupKind kind) => new()
    {
        Kind = kind,
        OwnerAction = NetherActionKind.SelectFloor,
        OwnerGeneration = 4,
        Sequence = 8,
        DecisionEpoch = 0,
    };

    private static NetherRuntimeCodeCandidatesResult Candidates(long id) => new(
        new[]
        {
            new NetherCodeCandidate(id, NetherCodeFamily.Risk, 1)
            {
                Category = NetherCodeCategory.ErosionEnhancement,
            },
        },
        IsMasterComplete: true,
        Detail: string.Empty
    );

    private sealed class FakePort : INetherOwnedPopupNativeStagePort
    {
        private readonly NetherRuntimePopupKind _kind;

        public FakePort(NetherRuntimePopupKind kind)
        {
            _kind = kind;
        }

        public bool PopupLive { get; set; } = true;
        public bool AutoObserveKeep { get; set; } = true;
        public bool HasConfirmPopup { get; set; } = true;
        public int ShopPurchasePendingPolls { get; set; }
        public bool ClearTaskOnCompletion { get; set; }
        public bool FailPurchaseTask { get; set; }
        private bool _purchaseTaskCleared;
        public int BuyInvocations { get; private set; }
        public int PurchaseTaskPolls { get; private set; }
        public int ConfirmInvocations { get; private set; }
        public int CloseInvocations { get; private set; }
        public int ReloadInvocations { get; private set; }
        public int KeepInvocations { get; private set; }
        public int ParentPolls { get; private set; }
        public Action<NetherCodeKeepCancelOwner>? KeepObserver { get; set; }
        public NetherOwnedPopupCodeReloadStart ReloadStart { get; set; } = new(
            0,
            NetherRuntimeCodeCandidatesResult.Failure("unset"),
            "unset"
        );
        public NetherCodeReloadEpochRefresh FreshReload { get; set; }

        public bool IsCurrentOwnedPopup(NetherRuntimePopupKind kind, NetherOwnedPopupStageOwner owner) =>
            PopupLive
            && kind == _kind
            && owner.OwnerAction == NetherActionKind.SelectFloor
            && owner.Generation == 4
            && owner.Sequence == 8;

        public NetherNativeActionResult InvokeShopPurchase(
            NetherOwnedPopupStageOwner owner,
            NetherPlannedAction action
        )
        {
            BuyInvocations++;
            return NetherNativeActionResult.Started("fake-shop-buy");
        }

        public NetherNativeActionResult PollShopPurchaseTask(NetherShopPurchaseCloseOwner owner)
        {
            PurchaseTaskPolls++;
            if (_purchaseTaskCleared)
                return NetherNativeActionResult.BindingUnavailable("shop-purchase-missing-native-task");
            if (FailPurchaseTask)
                return NetherNativeActionResult.BindingUnavailable("fake-shop-child-faulted");
            if (PurchaseTaskPolls <= ShopPurchasePendingPolls)
                return NetherNativeActionResult.Started("awaiting-native-result");
            if (ClearTaskOnCompletion)
                _purchaseTaskCleared = true;
            return NetherNativeActionResult.Completed("fake-shop-child-terminal");
        }

        public NetherNativeActionResult InvokeShopPurchaseConfirm(NetherShopPurchaseCloseOwner owner)
        {
            ConfirmInvocations++;
            return HasConfirmPopup
                ? NetherNativeActionResult.Completed("fake-shop-confirm")
                : NetherNativeActionResult.Started("shop-purchase-confirm-awaiting-popup");
        }

        public NetherNativeActionResult InvokeExactShopClose(NetherShopPurchaseCloseOwner owner)
        {
            CloseInvocations++;
            PopupLive = false;
            return NetherNativeActionResult.Started("fake-shop-close");
        }

        public NetherOwnedPopupCodeReloadStart CaptureCodeReloadStart(NetherOwnedPopupStageOwner owner) => ReloadStart;

        public NetherNativeActionResult InvokeCodeReload(NetherCodeReloadEpochOwner owner)
        {
            ReloadInvocations++;
            return NetherNativeActionResult.Started("fake-reroll");
        }

        public NetherNativeActionResult PollCodeReloadTask(NetherCodeReloadEpochOwner owner) =>
            NetherNativeActionResult.Completed("fake-reroll-terminal");

        public NetherCodeReloadEpochRefresh CaptureFreshCodeReloadOffer(NetherCodeReloadEpochOwner owner) => FreshReload;

        public NetherNativeActionResult InvokeCodeKeepCancel(NetherCodeKeepCancelOwner owner)
        {
            KeepInvocations++;
            if (AutoObserveKeep)
                KeepObserver?.Invoke(owner);
            return NetherNativeActionResult.Started("fake-keep-cancel");
        }

        public NetherNativeActionResult PollCodeKeepCancelTask(NetherCodeKeepCancelOwner owner) =>
            NetherNativeActionResult.Completed("fake-keep-terminal");
    }
}
