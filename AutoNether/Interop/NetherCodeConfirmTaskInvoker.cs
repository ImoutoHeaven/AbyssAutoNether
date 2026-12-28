#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>
/// Starts the game's complete code-confirmation UniTask directly on the live
/// OpenAbyssCodeSelectPopupAsync closure.  Calling the generated Receive lambda through reflection
/// nests IL2CPP runtime invokes and loses the UniTask return value, while calling
/// HandleAbyssCodeSelectConfirmAsync directly would bypass the closure's
/// selectionCompleted.TrySetResult() signal.
/// </summary>
internal static class NetherCodeConfirmTaskInvoker
{
    private const string ErrorScope = "code-confirm";
    private const string ConfirmActionFieldName = "_onConfirm";

    public static bool TryResolve(
        Type controllerType,
        Type utilityType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out NetherCodeOfferClosureBinding? resolved
    ) => NetherCodePopupInteropResolver.TryResolveOfferClosure(
        controllerType,
        utilityType,
        ConfirmActionFieldName,
        typeof(long),
        binding,
        ErrorScope,
        out error,
        out resolved
    );

    public static bool TryInvoke(
        object controller,
        Type utilityType,
        long selectedCodeId,
        NetherCodePopupInteropMethodBinding binding,
        out object? task,
        out string error
    )
    {
        task = null;
        if (controller == null || selectedCodeId <= 0)
        {
            error = "binding-unavailable:code-confirm:invalid-input";
            return false;
        }

        if (!TryResolve(controller.GetType(), utilityType, binding, out error, out NetherCodeOfferClosureBinding? resolved))
            return false;

        return NetherCodePopupInteropResolver.TryInvokeClosureTask(
            controller,
            resolved!.ActionMember,
            resolved.DelegateTargetProperty,
            resolved.ClosureType,
            resolved.ClosureControllerMember,
            resolved.TaskMethod,
            new object[] { selectedCodeId },
            ErrorScope,
            "null-confirm-action",
            new[]
            {
                (resolved.PartyModelMember, "null-party-model"),
                (resolved.SelectionCompletedMember, "null-selection-completed"),
            },
            out task,
            out error
        );
    }
}
