#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>
/// Starts the game's complete code-offer cancel/keep UniTask directly on the live
/// OpenAbyssCodeSelectPopupAsync closure and returns the exact boxed task to its owner.  The
/// packaged b__13_0 callback invokes _onCancel, whose native closure starts this same task with
/// Forget(); calling the closure's generated UniTask method preserves both
/// HandleAbyssCodeSelectCancelAsync (RequestNetherFixCodeAsync) and
/// selectionCompleted.TrySetResult().
/// </summary>
internal static class NetherCodeCancelTaskInvoker
{
    private const string ErrorScope = "code-cancel";
    private const string CancelActionFieldName = "_onCancel";

    public static bool TryResolve(
        Type controllerType,
        Type utilityType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out NetherCodeOfferClosureBinding? resolved
    ) => NetherCodePopupInteropResolver.TryResolveOfferClosure(
        controllerType,
        utilityType,
        CancelActionFieldName,
        expectedActionArgType: null,
        binding,
        ErrorScope,
        out error,
        out resolved
    );

    public static bool TryInvoke(
        object controller,
        Type utilityType,
        NetherCodePopupInteropMethodBinding binding,
        out object? task,
        out string error
    )
    {
        task = null;
        if (controller == null)
        {
            error = "binding-unavailable:code-cancel:invalid-input";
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
            Array.Empty<object>(),
            ErrorScope,
            "null-cancel-action",
            new[] { (resolved.SelectionCompletedMember, "null-selection-completed") },
            out task,
            out error
        );
    }
}
