#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AutoNether.Services;

internal readonly record struct NetherInteropPatchBinding(
    string TypeName,
    NetherNativeMethodDescriptor Method,
    BindingFlags Flags
)
{
    public bool AllowStateMachineAnchorSelfHeal { get; init; }
}

/// <summary>
/// Exact lifecycle contracts for the BepInEx IL2CPP interop assembly shipped with the game.
/// Type lookup deliberately calls Assembly.GetType on already-loaded assemblies; it never
/// enumerates every type in every Unity assembly, which avoids Harmony's global-scan loader
/// warnings and makes a missing binding attributable to one exact type/signature.
/// </summary>
internal static class NetherLifecycleInteropBindings
{
    private const string Il2CppActionTypeName = "Il2CppSystem.Action";
    private const string UniTaskTypeName = "Cysharp.Threading.Tasks.UniTask";
    private const string UnitTypeName = "UniRx.Unit";
    private const BindingFlags InstanceFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticFlags =
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static NetherInteropPatchBinding StartStatusTask { get; } = Instance(
        "Project.Nether.FloorSelection.SubViewController",
        "HandleStartEventByStatusAsync",
        new[]
        {
            "System.Boolean",
            "System.Boolean",
            "Project.Nether.FloorSelection.NetherSkipRewardsModel",
        },
        UniTaskTypeName
    );

    public static NetherInteropPatchBinding BattleSettingsOwnerDestroy { get; } = Instance(
        "Project.Ingame.BottomRightView",
        "OnDestroy",
        Array.Empty<string>(),
        "System.Void"
    );

    public static NetherInteropPatchBinding CodeListInitializationTask { get; } = Instance(
        "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupController",
        "InitializePopupAsync",
        new[] { "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopup" },
        UniTaskTypeName
    );

    public static NetherInteropPatchBinding CodeListCanSelectAsReplaceRemoveTarget { get; } = Instance(
        "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupController",
        "CanSelectAsReplaceRemoveTarget",
        new[] { "System.Int64" },
        "System.Boolean"
    );

    public static NetherInteropPatchBinding EventContinueGambleRound { get; } = Instance(
        "Project.Nether.NetherEventPopup.NetherEventPopupController",
        "ContinueGambleRound",
        new[] { "System.Int32" },
        "System.Void"
    );

    public static NetherInteropPatchBinding GetAvailablePlayCount { get; } = Static(
        "Project.Nether.NetherUtility",
        "GetAvailablePlayCount",
        new[] { "Project.Master.NetherType" },
        "System.Int32"
    );

    // The native OnEntered UniTaskVoid constructs this state machine directly and calls
    // MoveNext, bypassing the public HandleStartEventByStatusAsync interop wrapper.
    public static NetherInteropPatchBinding StartStatusStateMachineMoveNext { get; } = Instance(
        "Project.Nether.FloorSelection.SubViewController+_HandleStartEventByStatusAsync_d__32",
        "MoveNext",
        Array.Empty<string>(),
        "System.Void"
    ) with { AllowStateMachineAnchorSelfHeal = true };

    internal static readonly (string Path, string ValueType)[] StateMachineRequiredMembers =
    {
        ("__4__this", "Project.Nether.FloorSelection.SubViewController"),
        ("__t__builder", "Cysharp.Threading.Tasks.CompilerServices.AsyncUniTaskMethodBuilder"),
        ("__t__builder.Task", UniTaskTypeName),
        ("__1__state", "System.Int32"),
        ("__t__builder.runnerPromise", "Cysharp.Threading.Tasks.CompilerServices.IStateMachineRunnerPromise"),
        ("__t__builder.ex", "Il2CppSystem.Exception"),
        ("__t__builder.Task.Status", "Cysharp.Threading.Tasks.UniTaskStatus"),
        ("__t__builder.Task.source", "Cysharp.Threading.Tasks.IUniTaskSource"),
    };

    public static IReadOnlyList<NetherInteropPatchBinding> All { get; } = new[]
    {
        Instance(
            "Project.Nether.FloorSelection.SubScene",
            "OnInitializeAsync",
            new[]
            {
                "Project.ISubService",
                "Project.SubSceneParamBase",
                "Il2CppSystem.Threading.CancellationToken",
            },
            UniTaskTypeName
        ),
        Instance(
            "Project.Nether.FloorSelection.SubScene",
            "OnRefreshAsync",
            new[]
            {
                "Project.ISubService",
                "Project.SubSceneParamBase",
                "Il2CppSystem.Threading.CancellationToken",
            },
            UniTaskTypeName
        ),
        Instance(
            "Project.Nether.FloorSelection.SubScene",
            "OnEntered",
            Array.Empty<string>(),
            "System.Void"
        ),
        Instance(
            "Project.Nether.FloorSelection.SubViewController",
            "Project_ISubService_Terminate",
            Array.Empty<string>(),
            "System.Void"
        ),
        Instance(
            "Project.Ingame.BottomRightView",
            "InitializeTimeScaleButtons",
            new[] { "Project.Ingame.IIngameUserSettings" },
            "System.Void"
        ),
        Instance(
            "Project.Ingame.BottomRightView",
            "ApplyUserSettings",
            new[] { "Project.Ingame.IIngameUserSettings" },
            "System.Void"
        ),
        Instance("Project.Ingame.BottomRightView", "OnDestroy", Array.Empty<string>(), "System.Void"),
        Instance("Project.PopupBase", "Close", Array.Empty<string>(), "System.Void"),
        Instance("Project.PopupBase", "ImmediatelyClose", Array.Empty<string>(), "System.Void"),
        Instance("Absf.MonoBehaviourWithUniTask", "OnDestroy", Array.Empty<string>(), "System.Void"),
        Popup(
            "Project.Nether.NetherEventPopup.NetherEventPopupController",
            "Project.Nether.NetherEventPopup.NetherEventPopup"
        ),
        EventContinueGambleRound,
        Popup(
            "Project.Nether.NetherRecoverPopup.NetherRecoverPopupController",
            "Project.Nether.NetherRecoverPopup.NetherRecoverPopup"
        ),
        Popup(
            "Project.Nether.NetherTreasurePopup.NetherTreasurePopupController",
            "Project.Nether.NetherTreasurePopup.NetherTreasurePopup"
        ),
        Popup(
            "Project.Nether.NetherShopPopup.NetherShopPopupController",
            "Project.Nether.NetherShopPopup.NetherShopPopup"
        ),
        Popup(
            "Project.Nether.NetherShopConfirmPopup.NetherShopConfirmPopupController",
            "Project.Nether.NetherShopConfirmPopup.NetherShopConfirmPopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupController",
            "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeReceivedPopup.AbyssCodeReceivedPopupController",
            "Project.Nether.AbyssCodeReceivedPopup.AbyssCodeReceivedPopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeLevelUpPopup.AbyssCodeLevelUpPopupController",
            "Project.Nether.AbyssCodeLevelUpPopup.AbyssCodeLevelUpPopup"
        ),
        Popup(
            "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupController",
            "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeReplacePopup.AbyssCodeReplacePopupController",
            "Project.Nether.AbyssCodeReplacePopup.AbyssCodeReplacePopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeReplaceCompletePopup.AbyssCodeReplaceCompletePopupController",
            "Project.Nether.AbyssCodeReplaceCompletePopup.AbyssCodeReplaceCompletePopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeChangePopup.AbyssCodeChangePopupController",
            "Project.Nether.AbyssCodeChangePopup.AbyssCodeChangePopup"
        ),
        Popup(
            "Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopupController",
            "Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopup"
        ),
        Popup(
            "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnItemSelectionPopupController",
            "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnItemSelectionPopup"
        ),
        Popup(
            "Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopupController",
            "Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopup"
        ),
        Popup(
            NetherCheckpointContinueNativeBinding.SkipControllerTypeName,
            "Project.NetherSkipPopup.NetherSkipPopup"
        ),
        Popup(
            NetherCheckpointContinueNativeBinding.ReturnConfirmControllerTypeName,
            NetherCheckpointContinueNativeBinding.ReturnConfirmPopupTypeName
        ),
        Popup(
            "Project.Nether.NetherBoostConfirmPopup.NetherBoostConfirmPopupController",
            "Project.Nether.NetherBoostConfirmPopup.NetherBoostConfirmPopup"
        ),
        Popup(
            "Project.Nether.NetherContentAcquiredPopup.NetherContentAcquiredPopupController",
            "Project.Nether.NetherContentAcquiredPopup.NetherContentAcquiredPopup"
        ),
        Popup(
            "Project.Nether.ErosionPointNotificationPopupController",
            "Project.Nether.ErosionPointNotificationPopup"
        ),
        Popup(
            "Project.Nether.NetherErosionCautionPopupController",
            "Project.Nether.NetherErosionCautionPopup"
        ),
        Popup(
            "Project.Nether.NetherFloorEventHintBox.NetherFloorEventHintBoxPopupController",
            "Project.Nether.NetherFloorEventHintBox.NetherFloorEventHintBoxPopup"
        ),
        Instance(
            "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnableItemScrollViewController",
            "InitializeView",
            Array.Empty<string>(),
            "System.Void"
        ),
        Instance(
            "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnableItemScrollViewController",
            "OnThumbnailClicked",
            new[] { "System.Int32" },
            "System.Void"
        ),
    };

    public static NetherCodePopupInteropMethodBinding ShopCloseCallback { get; } = new(
        "_SetupPopupEvent_b__16_0",
        "<SetupPopupEvent>b__16_0",
        new[] { UnitTypeName, Il2CppActionTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding ShopPurchaseConfirmCallback { get; } = new(
        "_SetupPopupEvent_b__5_1",
        "<SetupPopupEvent>b__5_1",
        new[]
        {
            UnitTypeName,
            "Project.Nether.NetherShopConfirmPopup.NetherShopConfirmPopupController",
        },
        "System.Void"
    ) { IsStatic = false };

    /// <summary>
    /// Exact callback behind the event-result hint box's "confirm to continue" tap.  Unlike
    /// ordinary simple popups this callback intentionally asks IPopupService to close the
    /// current popup; invoking only the SetupPopupEvent close argument bypasses that native
    /// service transition and can leave the visual overlay alive.
    /// </summary>
    public static NetherCodePopupInteropMethodBinding FloorEventHintDismissCallback { get; } = new(
        "_SetupPopupEvent_b__3_0",
        "<SetupPopupEvent>b__3_0",
        new[] { UnitTypeName, Il2CppActionTypeName },
        "System.Void"
    ) { IsStatic = false };

    /// <summary>
    /// Exact callback behind the erosion 80–99 notification's "confirm and continue" tap.
    /// Current native ISIL proves that it persists the suppression date only when the player
    /// checked the toggle, then invokes the SetupPopupEvent close action.  Supplying the current
    /// controller preserves that native preference/close path without changing the toggle.
    /// </summary>
    public static NetherCodePopupInteropMethodBinding ErosionPointNotificationConfirmCallback { get; } = new(
        "_SetupPopupEvent_b__4_0",
        "<SetupPopupEvent>b__4_0",
        new[]
        {
            UnitTypeName,
            Il2CppActionTypeName,
            "Project.Nether.ErosionPointNotificationPopupController",
        },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding AbyssCodeLevelUpConfirmCallback { get; } = new(
        "_SetupPopupEvent_b__8_0",
        "<SetupPopupEvent>b__8_0",
        new[] { UnitTypeName, Il2CppActionTypeName },
        "System.Void"
    ) { IsStatic = false };

    /// <summary>Cancel-only callback behind the erosion caution confirmation popup.</summary>
    public static NetherCodePopupInteropMethodBinding ErosionCautionCancelCallback { get; } = new(
        "_SetupPopupEvent_b__4_0",
        "<SetupPopupEvent>b__4_0",
        new[] { UnitTypeName, Il2CppActionTypeName, Il2CppActionTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static Type? ResolveType(IEnumerable<Assembly> assemblies, string typeName)
    {
        if (assemblies == null || string.IsNullOrWhiteSpace(typeName))
            return null;

        foreach (Assembly assembly in assemblies)
        {
            try
            {
                Type? type = assembly.GetType(typeName, throwOnError: false, ignoreCase: false);
                if (type != null)
                    return type;
            }
            catch (Exception)
            {
                // A malformed unrelated interop assembly must not turn exact lookup into a
                // global type enumeration or prevent later loaded assemblies from matching.
            }
        }

        return null;
    }

    public static bool TryResolve(
        IEnumerable<Assembly> assemblies,
        NetherInteropPatchBinding binding,
        out string error,
        out MethodInfo? method
    )
    {
        Assembly[] loaded = assemblies as Assembly[]
            ?? assemblies?.Where(assembly => assembly != null).ToArray()
            ?? Array.Empty<Assembly>();
        return TryResolveMethod(loaded, binding, out method, out error, out _, out _);
    }

    /// <summary>
    /// Stateless two-tier resolver shared by preflight and runtime Harmony patch registration.
    /// Zero global cache so offline <c>ValidateMetadata</c> calls with different assembly sets
    /// never leak state into each other or runtime.
    /// </summary>
    public static bool TryResolveMethod(
        Assembly[] loaded,
        NetherInteropPatchBinding binding,
        out MethodInfo? method,
        out string error,
        out string? selfHealed,
        out Type? resolvedDeclaringType
    )
    {
        method = null;
        selfHealed = null;
        resolvedDeclaringType = null;

        Type? type = ResolveType(loaded, binding.TypeName);
        if (type != null)
        {
            resolvedDeclaringType = type;
            return TryResolveExactMethod(type, binding.Method, binding.Flags, out error, out method);
        }

        if (!binding.AllowStateMachineAnchorSelfHeal
            || !NetherGeneratedMemberSelfHealer.TryParseStateMachineAnchor(
                binding.TypeName,
                out string declaringTypeName,
                out string outerMethod
            ))
        {
            error = "binding-unavailable:" + binding.TypeName + ":missing-type";
            return false;
        }

        Type? declaringType = ResolveType(loaded, declaringTypeName);
        if (declaringType == null)
        {
            error = "binding-unavailable:" + binding.TypeName + ":missing-declaring-type:" + declaringTypeName;
            return false;
        }

        var candidates = new List<(Type Type, MethodInfo MoveNext)>();
        foreach (Type nested in declaringType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (!NetherGeneratedMemberSelfHealer.MatchesStateMachineOuterMethod(nested, outerMethod))
                continue;
            if (!TryResolveExactMethod(nested, binding.Method, binding.Flags, out _, out MethodInfo? moveNext))
                continue;
            if (!HasAllRequiredStateMachineMembers(nested))
                continue;
            candidates.Add((nested, moveNext!));
        }

        if (!NetherGeneratedMemberSelfHealer.TrySelectUnique(
                candidates.ToArray(),
                out var selected,
                out string anchorError
            ))
        {
            error = "binding-unavailable:" + binding.TypeName + ":" + anchorError;
            return false;
        }

        resolvedDeclaringType = selected!.Type;
        method = selected.MoveNext;
        selfHealed = NetherGeneratedMemberSelfHealer.FormatStateMachineSelfHeal(
            binding.TypeName,
            selected.Type.FullName ?? selected.Type.Name
        );
        error = string.Empty;
        return true;
    }

    internal static bool HasAllRequiredStateMachineMembers(Type stateMachineType)
    {
        foreach (var (path, expectedValueType) in StateMachineRequiredMembers)
        {
            if (!TryResolveMemberPathType(
                    stateMachineType,
                    path,
                    InstanceFlags,
                    InstanceFlags,
                    out Type? resolvedType
                )
                || !string.Equals(TypeName(resolvedType!), expectedValueType, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    internal static bool TryResolveMemberPathType(
        Type rootType,
        string path,
        BindingFlags firstSegmentFlags,
        BindingFlags instanceFlags,
        out Type? resolvedType
    )
    {
        resolvedType = rootType;
        string[] segments = path.Split('.');
        for (int index = 0; index < segments.Length; index++)
        {
            if (resolvedType == null)
                return false;
            BindingFlags flags = index == 0 ? firstSegmentFlags : instanceFlags;
            string name = segments[index];
            PropertyInfo? property = resolvedType.GetProperty(name, flags);
            if (property != null && property.GetMethod != null && property.GetIndexParameters().Length == 0)
                resolvedType = property.PropertyType;
            else
                resolvedType = resolvedType.GetMethod("get_" + name, flags, null, Type.EmptyTypes, null)?.ReturnType
                    ?? resolvedType.GetField(name, flags)?.FieldType
                    ?? resolvedType.GetField("<" + name + ">k__BackingField", flags)?.FieldType;
        }
        return resolvedType != null;
    }

    public static bool TryResolveExactMethod(
        Type type,
        NetherNativeMethodDescriptor expected,
        BindingFlags flags,
        out string error,
        out MethodInfo? method
    )
    {
        method = null;
        MethodInfo[] candidates = type.GetMethods(flags)
            .Where(candidate => string.Equals(candidate.Name, expected.Name, StringComparison.Ordinal))
            .ToArray();
        NetherNativeMethodDescriptor[] descriptors = candidates.Select(Describe).ToArray();
        NetherNativeBindingSelection selection = NetherNativeMethodBindingSelector.Select(expected, descriptors);
        if (selection.ResultKind != NetherNativeActionResultKind.Started || selection.Method == null)
        {
            error = "binding-unavailable:"
                + (type.FullName ?? type.Name)
                + ":"
                + expected.Name
                + ":"
                + selection.Detail;
            return false;
        }

        int selectedIndex = Array.FindIndex(descriptors, descriptor => ReferenceEquals(descriptor, selection.Method));
        if (selectedIndex < 0)
        {
            error = "binding-unavailable:"
                + (type.FullName ?? type.Name)
                + ":"
                + expected.Name
                + ":selection-lost";
            return false;
        }

        method = candidates[selectedIndex];
        error = string.Empty;
        return true;
    }

    private static NetherInteropPatchBinding Popup(string controllerTypeName, string popupTypeName) =>
        Instance(
            controllerTypeName,
            "SetupPopupEvent",
            new[] { popupTypeName, Il2CppActionTypeName },
            "System.Void"
        );

    private static NetherInteropPatchBinding Instance(
        string typeName,
        string methodName,
        IReadOnlyList<string> parameterTypeNames,
        string returnTypeName
    ) => new(
        typeName,
        new NetherNativeMethodDescriptor(methodName, parameterTypeNames, returnTypeName),
        InstanceFlags
    );

    private static NetherInteropPatchBinding Static(
        string typeName,
        string methodName,
        IReadOnlyList<string> parameterTypeNames,
        string returnTypeName
    ) => new(
        typeName,
        new NetherNativeMethodDescriptor(methodName, parameterTypeNames, returnTypeName)
        {
            IsStatic = true,
        },
        StaticFlags
    );

    private static NetherNativeMethodDescriptor Describe(MethodInfo method) => new(
        method.Name,
        method.GetParameters().Select(parameter => TypeName(parameter.ParameterType)).ToArray(),
        TypeName(method.ReturnType)
    ) { IsStatic = method.IsStatic };

    internal static string TypeName(Type type)
    {
        if (!type.IsGenericType)
            return type.FullName ?? type.Name;

        Type definition = type.GetGenericTypeDefinition();
        string name = definition.FullName ?? definition.Name;
        int arityMarker = name.IndexOf('`');
        if (arityMarker >= 0)
            name = name.Substring(0, arityMarker);
        return name
            + "<"
            + string.Join(",", type.GetGenericArguments().Select(TypeName))
            + ">";
    }
}
