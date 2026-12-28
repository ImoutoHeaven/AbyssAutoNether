#nullable enable

using System;

namespace AutoNether.Services;

internal enum NetherShopPurchaseConfirmStage
{
    Idle,
    AwaitingPopup,
    Confirmed,
    Faulted,
}

/// <summary>
/// Owns the optional confirmation modal inside a Shop purchase flow.  Older clients opened
/// <c>NetherShopConfirmPopup</c> inside <c>OnPurchaseContentAsync</c>; newer clients split the
/// confirmation modal into <c>ConfirmContentPurchaseAsync</c> so direct
/// <c>OnPurchaseContentAsync</c> invocation completes without opening a confirm modal.  When no
/// confirm popup is open yet, polling the authoritative purchase task allows a completed
/// purchase task to advance cleanly to Shop close while preserving bounded timeout and
/// fail-closed behavior if the task faults or hangs.
/// </summary>
internal sealed class NetherShopPurchaseConfirmCoordinator
{
    internal const string BypassedByCompletedTaskDetail =
        "shop-purchase-confirm-bypassed-by-completed-task";

    private readonly int _maximumPendingPumps;
    private NetherShopPurchaseCloseOwner? _owner;
    private int _pendingPumps;
    private string _faultDetail = string.Empty;

    public NetherShopPurchaseConfirmCoordinator(int maximumPendingPumps = 600)
    {
        if (maximumPendingPumps < 1)
            throw new ArgumentOutOfRangeException(nameof(maximumPendingPumps));
        _maximumPendingPumps = maximumPendingPumps;
    }

    public NetherShopPurchaseConfirmStage Stage { get; private set; } =
        NetherShopPurchaseConfirmStage.Idle;

    public NetherShopPurchaseCloseOwner? Owner => _owner;

    public bool IsActive => Stage == NetherShopPurchaseConfirmStage.AwaitingPopup;

    public bool Begin(NetherShopPurchaseCloseOwner owner)
    {
        if (Stage != NetherShopPurchaseConfirmStage.Idle
            || owner.OwnerAction != NetherActionKind.SelectFloor
            || owner.Generation <= 0
            || owner.Sequence <= 0
            || owner.ContentId <= 0
            || owner.ContentAmount <= 0
            || owner.GoldCost < 0)
        {
            return false;
        }

        _owner = owner;
        _pendingPumps = 0;
        _faultDetail = string.Empty;
        Stage = NetherShopPurchaseConfirmStage.AwaitingPopup;
        return true;
    }

    public NetherNativeActionResult Pump(Func<NetherNativeActionResult> tryInvokeConfirm) =>
        Pump(tryInvokeConfirm, pollPurchaseTask: null);

    public NetherNativeActionResult Pump(
        Func<NetherNativeActionResult> tryInvokeConfirm,
        Func<NetherNativeActionResult>? pollPurchaseTask
    )
    {
        if (tryInvokeConfirm == null)
            throw new ArgumentNullException(nameof(tryInvokeConfirm));

        switch (Stage)
        {
            case NetherShopPurchaseConfirmStage.AwaitingPopup:
            {
                NetherNativeActionResult result = tryInvokeConfirm();
                if (result.Kind == NetherNativeActionResultKind.Started)
                {
                    if (pollPurchaseTask != null)
                    {
                        NetherNativeActionResult purchase = pollPurchaseTask();
                        if (purchase.Kind == NetherNativeActionResultKind.Completed)
                        {
                            Stage = NetherShopPurchaseConfirmStage.Confirmed;
                            return NetherNativeActionResult.Completed(BypassedByCompletedTaskDetail);
                        }
                        if (purchase.Kind != NetherNativeActionResultKind.Started)
                        {
                            return Fault(
                                "shop-purchase-child:"
                                    + purchase.Kind + ":" + purchase.Detail
                            );
                        }
                    }

                    if (++_pendingPumps > _maximumPendingPumps)
                        return Fault("shop-purchase-confirm-timeout:pending-pump-limit");
                    return result;
                }
                if (result.Kind != NetherNativeActionResultKind.Completed)
                {
                    return Fault(
                        "shop-purchase-confirm:"
                            + result.Kind + ":" + result.Detail
                    );
                }

                Stage = NetherShopPurchaseConfirmStage.Confirmed;
                return NetherNativeActionResult.Completed("shop-purchase-confirm-complete");
            }
            case NetherShopPurchaseConfirmStage.Confirmed:
                return NetherNativeActionResult.Completed("shop-purchase-confirm-already-complete");
            case NetherShopPurchaseConfirmStage.Faulted:
                return NetherNativeActionResult.BindingUnavailable(_faultDetail);
            default:
                return NetherNativeActionResult.BindingUnavailable(
                    "shop-purchase-confirm-not-started"
                );
        }
    }

    public void Reset()
    {
        _owner = null;
        _pendingPumps = 0;
        _faultDetail = string.Empty;
        Stage = NetherShopPurchaseConfirmStage.Idle;
    }

    private NetherNativeActionResult Fault(string detail)
    {
        _faultDetail = detail;
        Stage = NetherShopPurchaseConfirmStage.Faulted;
        return NetherNativeActionResult.BindingUnavailable(detail);
    }
}
