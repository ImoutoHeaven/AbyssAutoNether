#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AutoNether.Services;

/// <summary>
/// Starts the game's complete target_type=7 code-conversion UniTask directly on the live
/// OpenChangeAbyssCodeListPopupByFloorEventAsync closure and returns its boxed UniTask to the
/// owner.  OnClickChange invokes _onChangeButtonClicked, whose native closure starts this same
/// task with Forget(); Harmony-detouring the value-type state machine instead would box its
/// struct receiver without write-back and corrupt multi-await state transitions.
/// </summary>
internal static class NetherCodeTransformTaskInvoker
{
    private const string ErrorScope = "code-transform";
    private const string ChangeActionFieldName = "_onChangeButtonClicked";
    private const string ClosureControllerFieldName = "controller";
    private const string NetherModelFieldName = "netherModel";
    private const string ResultModelFieldName = "resultModel";
    private const string CompletedFieldName = "isCompleted";
    private const string CancellationTokenFieldName = "ct";
    private const BindingFlags NestedFlags = BindingFlags.Public | BindingFlags.NonPublic;

    public static bool TryResolve(
        Type controllerType,
        Type utilityType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out NetherCodeTransformClosureBinding? resolved
    )
    {
        resolved = null;
        if (controllerType == null || utilityType == null || binding == null)
        {
            error = "binding-unavailable:code-transform:null-input";
            return false;
        }

        if (!NetherCodePopupInteropResolver.TryResolveClosureActionMember(
                controllerType,
                ChangeActionFieldName,
                typeof(long),
                ErrorScope,
                out error,
                out MemberInfo? changeActionMember,
                out PropertyInfo? delegateTargetProperty
            ))
        {
            return false;
        }

        var matches = new List<NetherCodeTransformClosureBinding>();
        foreach (Type candidate in utilityType.GetNestedTypes(NestedFlags))
        {
            if (!NetherCodePopupInteropResolver.IsNestedReferenceClosure(candidate))
                continue;
            if (!NetherCodePopupInteropResolver.TryResolveExactMember(candidate, ClosureControllerFieldName, controllerType, ErrorScope, out _, out MemberInfo? cMember)
                || !NetherCodePopupInteropResolver.TryFindSingleMember(candidate, NetherModelFieldName, ErrorScope, out _, out MemberInfo? nMember, out Type netherModelType)
                || netherModelType.IsValueType
                || !NetherCodePopupInteropResolver.TryFindSingleMember(candidate, ResultModelFieldName, ErrorScope, out _, out MemberInfo? rMember, out Type resultModelType)
                || resultModelType.IsValueType
                || !NetherCodePopupInteropResolver.TryResolveExactMember(candidate, CompletedFieldName, typeof(bool), ErrorScope, out _, out _)
                || !NetherCodePopupInteropResolver.TryFindSingleMember(candidate, CancellationTokenFieldName, ErrorScope, out _, out MemberInfo? tMember, out _))
            {
                continue;
            }
            if (!NetherCodePopupInteropResolver.TryResolveInstanceMethodExactIdentity(
                    candidate,
                    binding,
                    out _,
                    out MethodInfo? taskMethod
                ))
            {
                continue;
            }

            matches.Add(new NetherCodeTransformClosureBinding(
                taskMethod!,
                changeActionMember!,
                delegateTargetProperty!,
                candidate,
                cMember!,
                nMember!,
                rMember!,
                tMember!
            ));
        }

        if (matches.Count != 1)
        {
            error = "binding-unavailable:code-transform:closure:"
                + (matches.Count == 0
                    ? "no-exact"
                    : "ambiguous:" + string.Join("|", matches.Select(m => m.ClosureType.Name).OrderBy(n => n, StringComparer.Ordinal)));
            return false;
        }

        resolved = matches[0];
        error = string.Empty;
        return true;
    }

    public static bool TryInvoke(
        object controller,
        Type utilityType,
        long beforeCodeId,
        NetherCodePopupInteropMethodBinding binding,
        out object? task,
        out string error
    )
    {
        task = null;
        if (controller == null || beforeCodeId <= 0)
        {
            error = "binding-unavailable:code-transform:invalid-input";
            return false;
        }

        if (!TryResolve(controller.GetType(), utilityType, binding, out error, out NetherCodeTransformClosureBinding? resolved))
            return false;

        return NetherCodePopupInteropResolver.TryInvokeClosureTask(
            controller,
            resolved!.ActionMember,
            resolved.DelegateTargetProperty,
            resolved.ClosureType,
            resolved.ClosureControllerMember,
            resolved.TaskMethod,
            new object[] { beforeCodeId },
            ErrorScope,
            "null-change-action",
            new[]
            {
                (resolved.NetherModelMember, "null-nether-model"),
                (resolved.ResultModelMember, "null-result-model"),
                (resolved.CancellationTokenMember, "null-cancellation-token"),
            },
            out task,
            out error
        );
    }
}
