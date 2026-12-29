#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;

namespace AutoNether.Services;

/// <summary>
/// A version-characterized native member contract.  A candidate is accepted only when its
/// current managed name or its exact <c>ObfuscatedName</c> attribute matches and every part of
/// its signature is identical.  This deliberately has no arity-only or substring fallback.
/// <see cref="SignatureOnly"/> identifies generated members whose managed name embeds an
/// unstable interop suffix (for example a <c>_PDM_0</c> closure method): those are accepted only
/// when exactly one member on the exact declaring type matches the complete return and parameter
/// signature.
/// </summary>
internal sealed record NetherCodePopupInteropMethodBinding(
    string ManagedName,
    string? ObfuscatedName,
    IReadOnlyList<string> ParameterTypeNames,
    string ReturnTypeName
)
{
    public bool IsStatic { get; init; }

    /// <summary>
    /// When set, the managed name is a diagnostic label only and resolution requires one unique
    /// member with the exact return and ordered parameter types.
    /// </summary>
    public bool SignatureOnly { get; init; }

    /// <summary>
    /// When set, allows Tier-2 unique outer-method anchor matching if the exact generated ordinal
    /// drifted. Keep false for same-signature sibling callback pairs (e.g. Confirm vs Cancel).
    /// </summary>
    public bool AllowAnchorSelfHeal { get; init; }
}

internal sealed record NetherCodeOfferClosureBinding(
    MethodInfo TaskMethod,
    MemberInfo ActionMember,
    PropertyInfo DelegateTargetProperty,
    Type ClosureType,
    MemberInfo ClosureControllerMember,
    MemberInfo NetherTypeMember,
    MemberInfo PartyModelMember,
    MemberInfo SelectionCompletedMember
);

internal sealed record NetherCodeTransformClosureBinding(
    MethodInfo TaskMethod,
    MemberInfo ActionMember,
    PropertyInfo DelegateTargetProperty,
    Type ClosureType,
    MemberInfo ClosureControllerMember,
    MemberInfo NetherModelMember,
    MemberInfo ResultModelMember,
    MemberInfo CancellationTokenMember
);

/// <summary>
/// Resolves packaged generated callbacks and closure-owned task methods without assuming that
/// cpp2il's source names survive BepInEx interop sanitization.  The current package exposes public
/// <c>__c</c>/<c>__9</c> and underscore callback names; a future package may expose the exact
/// original name only through an <c>ObfuscatedNameAttribute</c>.  Every path is strict and unique,
/// otherwise F12 remains fail-closed.
/// </summary>
internal static class NetherCodePopupInteropResolver
{
    private const string GeneratedHolderManagedName = "__c";
    private const string GeneratedHolderObfuscatedName = "<>c";
    private const string GeneratedSingletonManagedName = "__9";
    private const string GeneratedSingletonObfuscatedName = "<>9";
    private const string ControllerNetherTypeFieldName = "_netherType";
    private const string ControllerPartyModelFieldName = "_partyModel";
    private const string ControllerCancellationTokenFieldName = "_cancellationToken";
    private const string ClosureControllerFieldName = "controller";
    private const string ClosureNetherTypeFieldName = "netherType";
    private const string ClosurePartyModelFieldName = "partyModel";
    private const string ClosureShowReceivedFieldName = "showAbyssCodeReceivedPopup";
    private const string ClosureCancellationTokenFieldName = "ct";
    private const string ClosureSelectionCompletedFieldName = "selectionCompleted";

    private const BindingFlags DeclaredInstanceFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private const BindingFlags DeclaredStaticFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
    private const BindingFlags NestedFlags = BindingFlags.Public | BindingFlags.NonPublic;

    public static bool TryResolveGeneratedCallback(
        Type controllerType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out object? singleton,
        out MethodInfo? method
    ) => TryResolveGeneratedCallback(controllerType, binding, out error, out singleton, out method, out _);

    public static bool TryResolveGeneratedCallback(
        Type controllerType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out object? singleton,
        out MethodInfo? method,
        out string? selfHealed
    )
    {
        singleton = null;
        if (!TryResolveGeneratedCallbackTarget(
                controllerType,
                binding,
                out error,
                out MemberInfo? singletonMember,
                out method,
                out selfHealed
            ))
            return false;

        try
        {
            singleton = singletonMember switch
            {
                PropertyInfo property => property.GetValue(null),
                FieldInfo field => field.GetValue(null),
                _ => null,
            };
        }
        catch (Exception ex)
        {
            error = "binding-unavailable:"
                + (singletonMember?.DeclaringType?.FullName ?? "generated-singleton")
                + ":generated-singleton-read:"
                + ex.GetBaseException().GetType().Name
                + ":"
                + ex.GetBaseException().Message;
            return false;
        }

        if (singleton == null)
        {
            error = "binding-unavailable:"
                + (singletonMember?.DeclaringType?.FullName ?? "generated-singleton")
                + ":generated-singleton:null";
            return false;
        }

        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Resolves the exact callback target without touching an IL2CPP static property.  This is
    /// intentionally separate from invocation so read-only packaged-interop characterization
    /// can prove uniqueness outside a running game without attempting to initialize native
    /// singleton state.
    /// </summary>
    public static bool TryResolveGeneratedCallbackTarget(
        Type controllerType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out MemberInfo? singletonMember,
        out MethodInfo? method
    ) => TryResolveGeneratedCallbackTarget(controllerType, binding, out error, out singletonMember, out method, out _);

    public static bool TryResolveGeneratedCallbackTarget(
        Type controllerType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out MemberInfo? singletonMember,
        out MethodInfo? method,
        out string? selfHealed
    )
    {
        singletonMember = null;
        method = null;
        selfHealed = null;
        if (controllerType == null)
        {
            error = "binding-unavailable:null-code-popup-controller";
            return false;
        }
        if (binding == null)
        {
            error = "binding-unavailable:null-code-popup-binding";
            return false;
        }

        Type[] holders = controllerType
            .GetNestedTypes(NestedFlags)
            .Where(nested => MatchesName(nested, GeneratedHolderManagedName, GeneratedHolderObfuscatedName))
            .ToArray();
        if (holders.Length != 1)
        {
            error = "binding-unavailable:"
                + (controllerType.FullName ?? controllerType.Name)
                + ":generated-holder:"
                + (holders.Length == 0 ? "no-exact" : "ambiguous");
            return false;
        }

        Type holder = holders[0];
        if (!TryResolveSingletonMember(holder, out error, out singletonMember))
            return false;

        return TryResolveMethod(holder, binding, DeclaredInstanceFlags, out error, out method, out selfHealed);
    }

    internal static bool TryResolveInstanceMethodExactIdentity(
        Type type,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out MethodInfo? method
    ) => TryResolveMethod(type, binding, DeclaredInstanceFlags, out error, out method, out _);

    internal static bool TryResolveOfferClosure(
        Type controllerType,
        Type utilityType,
        string actionFieldName,
        Type? expectedActionArgType,
        NetherCodePopupInteropMethodBinding binding,
        string errorScope,
        out string error,
        out NetherCodeOfferClosureBinding? resolved
    )
    {
        resolved = null;
        if (controllerType == null || utilityType == null || binding == null)
        {
            error = "binding-unavailable:" + errorScope + ":null-input";
            return false;
        }

        if (!TryResolveClosureActionMember(
                controllerType,
                actionFieldName,
                expectedActionArgType,
                errorScope,
                out error,
                out MemberInfo? actionMember,
                out PropertyInfo? delegateTargetProperty
            ))
        {
            return false;
        }

        if (!TryFindSingleMember(controllerType, ControllerNetherTypeFieldName, errorScope, out error, out _, out Type expectedNetherType)
            || !TryFindSingleMember(controllerType, ControllerPartyModelFieldName, errorScope, out error, out _, out Type expectedPartyType)
            || !TryFindSingleMember(controllerType, ControllerCancellationTokenFieldName, errorScope, out error, out _, out Type expectedTokenType))
        {
            return false;
        }

        var matches = new List<NetherCodeOfferClosureBinding>();
        foreach (Type candidate in utilityType.GetNestedTypes(NestedFlags))
        {
            if (!IsNestedReferenceClosure(candidate))
                continue;
            if (!TryResolveExactMember(candidate, ClosureControllerFieldName, controllerType, errorScope, out _, out MemberInfo? cMember)
                || !TryResolveExactMember(candidate, ClosureNetherTypeFieldName, expectedNetherType, errorScope, out _, out MemberInfo? nMember)
                || !TryResolveExactMember(candidate, ClosurePartyModelFieldName, expectedPartyType, errorScope, out _, out MemberInfo? pMember)
                || !TryResolveExactMember(candidate, ClosureShowReceivedFieldName, typeof(bool), errorScope, out _, out _)
                || !TryResolveExactMember(candidate, ClosureCancellationTokenFieldName, expectedTokenType, errorScope, out _, out _)
                || !TryFindSingleMember(candidate, ClosureSelectionCompletedFieldName, errorScope, out _, out MemberInfo? sMember, out Type selectionType)
                || selectionType.IsValueType)
            {
                continue;
            }
            if (!TryResolveInstanceMethodExactIdentity(candidate, binding, out _, out MethodInfo? taskMethod))
                continue;

            matches.Add(new NetherCodeOfferClosureBinding(
                taskMethod!,
                actionMember!,
                delegateTargetProperty!,
                candidate,
                cMember!,
                nMember!,
                pMember!,
                sMember!
            ));
        }

        if (matches.Count != 1)
        {
            error = "binding-unavailable:"
                + errorScope
                + ":closure:"
                + (matches.Count == 0
                    ? "no-exact"
                    : "ambiguous:" + string.Join("|", matches.Select(m => m.ClosureType.Name).OrderBy(n => n, StringComparer.Ordinal)));
            return false;
        }

        resolved = matches[0];
        error = string.Empty;
        return true;
    }

    internal static bool TryInvokeClosureTask(
        object controller,
        MemberInfo actionMember,
        PropertyInfo delegateTargetProperty,
        Type closureType,
        MemberInfo closureControllerMember,
        MethodInfo taskMethod,
        object[] invokeArguments,
        string errorScope,
        string nullActionErrorCode,
        IReadOnlyList<(MemberInfo Member, string NullErrorCode)> requiredNonNullClosureMembers,
        out object? task,
        out string error
    )
    {
        task = null;
        try
        {
            object? action = ReadMemberValue(actionMember, controller);
            if (action == null)
            {
                error = "binding-unavailable:" + errorScope + ":" + nullActionErrorCode;
                return false;
            }

            object? closure = CoerceClosureTarget(delegateTargetProperty.GetValue(action), closureType);
            if (closure == null)
            {
                error = "binding-unavailable:" + errorScope + ":closure-target-mismatch";
                return false;
            }

            object? closureController = ReadMemberValue(closureControllerMember, closure);
            if (!IsSameNativeInstance(closureController, controller))
            {
                error = "binding-unavailable:" + errorScope + ":closure-controller-mismatch";
                return false;
            }

            foreach ((MemberInfo member, string nullErrorCode) in requiredNonNullClosureMembers)
            {
                if (ReadMemberValue(member, closure) == null)
                {
                    error = "binding-unavailable:" + errorScope + ":" + nullErrorCode;
                    return false;
                }
            }

            task = taskMethod.Invoke(closure, invokeArguments);
            if (task == null)
            {
                error = "binding-unavailable:" + errorScope + ":null-task";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (TargetInvocationException ex)
        {
            task = null;
            Exception cause = ex.InnerException ?? ex;
            error = "native-" + errorScope + "-task-exception:" + cause.GetType().Name + ":" + cause.Message;
            return false;
        }
        catch (Exception ex)
        {
            task = null;
            error = "native-" + errorScope + "-task-exception:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
    }

    internal static bool IsNestedReferenceClosure(Type candidate)
    {
        if (candidate.IsValueType)
            return false;
        string? baseName = candidate.BaseType?.FullName;
        return string.Equals(baseName, "Il2CppSystem.Object", StringComparison.Ordinal)
            || string.Equals(baseName, "System.Object", StringComparison.Ordinal);
    }

    internal static bool TryResolveClosureActionMember(
        Type controllerType,
        string actionFieldName,
        Type? expectedArgType,
        string errorScope,
        out string error,
        out MemberInfo? member,
        out PropertyInfo? targetProperty
    )
    {
        member = null;
        targetProperty = null;
        if (!TryFindSingleMember(
                controllerType,
                actionFieldName,
                errorScope,
                out error,
                out MemberInfo? candidate,
                out Type actualType
            ))
        {
            return false;
        }

        bool validType = expectedArgType == null
            ? !actualType.IsGenericType
                && string.Equals(actualType.Name, "Action", StringComparison.Ordinal)
            : actualType.IsGenericType
                && string.Equals(actualType.Name, "Action`1", StringComparison.Ordinal)
                && actualType.GetGenericArguments().Length == 1
                && actualType.GetGenericArguments()[0] == expectedArgType;
        if (!validType)
        {
            error = "binding-unavailable:"
                + errorScope
                + ":"
                + actionFieldName
                + ":type-mismatch:"
                + (actualType.FullName ?? actualType.Name);
            return false;
        }

        PropertyInfo? target = actualType.GetProperty(
            "Target",
            BindingFlags.Public | BindingFlags.Instance
        );
        if (target?.GetMethod == null || target.GetIndexParameters().Length != 0)
        {
            error = "binding-unavailable:"
                + errorScope
                + ":"
                + actionFieldName
                + ":missing-delegate-target";
            return false;
        }

        member = candidate;
        targetProperty = target;
        error = string.Empty;
        return true;
    }

    internal static bool TryResolveExactMember(
        Type targetType,
        string memberName,
        Type expectedMemberType,
        string errorScope,
        out string error,
        out MemberInfo? member
    )
    {
        if (!TryFindSingleMember(targetType, memberName, errorScope, out error, out member, out Type actualType))
            return false;

        if (actualType != expectedMemberType)
        {
            member = null;
            error = "binding-unavailable:"
                + errorScope
                + ":"
                + memberName
                + ":type-mismatch:"
                + (actualType.FullName ?? actualType.Name);
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static bool TryFindSingleMember(
        Type targetType,
        string memberName,
        string errorScope,
        out string error,
        out MemberInfo? member,
        out Type actualType
    )
    {
        member = null;
        actualType = typeof(void);
        var candidates = new List<MemberInfo>();
        for (Type? current = targetType; current != null; current = current.BaseType)
        {
            foreach (FieldInfo candidate in current.GetFields(DeclaredInstanceFlags))
            {
                if (string.Equals(candidate.Name, memberName, StringComparison.Ordinal))
                    candidates.Add(candidate);
            }
            foreach (PropertyInfo candidate in current.GetProperties(DeclaredInstanceFlags))
            {
                if (string.Equals(candidate.Name, memberName, StringComparison.Ordinal)
                    && candidate.GetMethod != null
                    && !candidate.GetMethod.IsStatic
                    && candidate.GetIndexParameters().Length == 0)
                {
                    candidates.Add(candidate);
                }
            }
        }

        if (candidates.Count != 1)
        {
            error = "binding-unavailable:"
                + errorScope
                + ":"
                + memberName
                + ":"
                + (candidates.Count == 0 ? "no-exact" : "ambiguous")
                + ":available="
                + DescribeInstanceMembers(targetType);
            return false;
        }

        member = candidates[0];
        actualType = member switch
        {
            FieldInfo field => field.FieldType,
            PropertyInfo property => property.PropertyType,
            _ => typeof(void),
        };
        error = string.Empty;
        return true;
    }

    internal static object? ReadMemberValue(MemberInfo member, object target) => member switch
    {
        FieldInfo field => field.GetValue(target),
        PropertyInfo property => property.GetValue(target),
        _ => null,
    };

    private static object? CoerceClosureTarget(object? rawTarget, Type closureType)
    {
        if (rawTarget == null)
            return null;
        if (closureType.IsInstanceOfType(rawTarget))
            return rawTarget;
        if (rawTarget is Il2CppObjectBase && typeof(Il2CppObjectBase).IsAssignableFrom(closureType))
        {
            MethodInfo? tryCast = typeof(Il2CppObjectBase).GetMethod(
                nameof(Il2CppObjectBase.TryCast),
                Type.EmptyTypes
            );
            return tryCast?.MakeGenericMethod(closureType).Invoke(rawTarget, null);
        }
        return null;
    }

    private static bool IsSameNativeInstance(object? left, object? right) =>
        ReferenceEquals(left, right)
        || (left is Il2CppObjectBase a
            && right is Il2CppObjectBase b
            && a.Pointer != IntPtr.Zero
            && a.Pointer == b.Pointer);

    private static string DescribeInstanceMembers(Type targetType)
    {
        var members = new List<string>();
        for (Type? current = targetType; current != null && members.Count < 32; current = current.BaseType)
        {
            foreach (FieldInfo field in current.GetFields(DeclaredInstanceFlags))
            {
                if (members.Count >= 32)
                    break;
                members.Add(
                    (current.FullName ?? current.Name)
                    + "."
                    + field.Name
                    + ":"
                    + (field.FieldType.FullName ?? field.FieldType.Name)
                );
            }
            foreach (PropertyInfo property in current.GetProperties(DeclaredInstanceFlags))
            {
                if (members.Count >= 32)
                    break;
                members.Add(
                    (current.FullName ?? current.Name)
                    + "."
                    + property.Name
                    + ":"
                    + (property.PropertyType.FullName ?? property.PropertyType.Name)
                    + "(property)"
                );
            }
        }
        return members.Count == 0 ? "none" : string.Join("|", members);
    }

    private static bool TryResolveSingletonMember(Type holder, out string error, out MemberInfo? singletonMember)
    {
        singletonMember = null;
        var candidates = new List<MemberInfo>();
        candidates.AddRange(
            holder.GetProperties(DeclaredStaticFlags).Where(property =>
                property.GetMethod != null
                && property.GetMethod.IsStatic
                && property.PropertyType == holder
                && MatchesName(property, GeneratedSingletonManagedName, GeneratedSingletonObfuscatedName)
            )
        );
        candidates.AddRange(
            holder.GetFields(DeclaredStaticFlags).Where(field =>
                field.IsStatic
                && field.FieldType == holder
                && MatchesName(field, GeneratedSingletonManagedName, GeneratedSingletonObfuscatedName)
            )
        );

        if (candidates.Count != 1)
        {
            error = "binding-unavailable:"
                + (holder.FullName ?? holder.Name)
                + ":generated-singleton:"
                + (candidates.Count == 0 ? "no-exact" : "ambiguous");
            return false;
        }

        singletonMember = candidates[0];
        error = string.Empty;
        return true;
    }

    private static bool TryResolveMethod(
        Type type,
        NetherCodePopupInteropMethodBinding binding,
        BindingFlags flags,
        out string error,
        out MethodInfo? method,
        out string? selfHealed
    )
    {
        method = null;
        selfHealed = null;
        if (type == null)
        {
            error = "binding-unavailable:null-type";
            return false;
        }
        if (binding == null)
        {
            error = "binding-unavailable:null-binding";
            return false;
        }

        MethodInfo[] declaredMethods = type.GetMethods(flags);
        MethodInfo[] candidates = declaredMethods
            .Where(candidate => MatchesMethod(candidate, binding))
            .ToArray();
        if (candidates.Length == 1)
        {
            method = candidates[0];
            error = string.Empty;
            return true;
        }
        if (candidates.Length > 1)
        {
            error = "binding-unavailable:"
                + (type.FullName ?? type.Name)
                + ":"
                + binding.ManagedName
                + ":ambiguous-exact-versioned-signature";
            return false;
        }

        if (!binding.SignatureOnly
            && binding.AllowAnchorSelfHeal
            && NetherGeneratedMemberSelfHealer.TryParseClosureOuterMethod(
                binding.ManagedName,
                binding.ObfuscatedName,
                out string outerMethod
            ))
        {
            MethodInfo[] anchorMatches = declaredMethods
                .Where(candidate =>
                    NetherGeneratedMemberSelfHealer.MatchesClosureOuterMethod(candidate, outerMethod)
                    && MatchesSignature(candidate, binding)
                )
                .ToArray();
            if (NetherGeneratedMemberSelfHealer.TrySelectUnique(anchorMatches, out method, out string anchorError))
            {
                selfHealed = NetherGeneratedMemberSelfHealer.FormatGeneratedMethodSelfHeal(
                    type,
                    binding.ManagedName,
                    method!.Name
                );
                error = string.Empty;
                return true;
            }

            error = "binding-unavailable:"
                + (type.FullName ?? type.Name)
                + ":"
                + binding.ManagedName
                + ":"
                + anchorError;
            return false;
        }

        error = "binding-unavailable:"
            + (type.FullName ?? type.Name)
            + ":"
            + binding.ManagedName
            + ":no-exact-versioned-signature";
        return false;
    }

    private static bool MatchesMethod(MethodInfo candidate, NetherCodePopupInteropMethodBinding binding)
    {
        if (!binding.SignatureOnly
            && !MatchesName(candidate, binding.ManagedName, binding.ObfuscatedName))
        {
            return false;
        }

        return MatchesSignature(candidate, binding);
    }

    private static bool MatchesSignature(
        MethodInfo candidate,
        NetherCodePopupInteropMethodBinding binding
    )
    {
        if (candidate.IsStatic != binding.IsStatic
            || !string.Equals(TypeName(candidate.ReturnType), binding.ReturnTypeName, StringComparison.Ordinal))
        {
            return false;
        }

        ParameterInfo[] parameters = candidate.GetParameters();
        if (parameters.Length != binding.ParameterTypeNames.Count)
            return false;

        for (int index = 0; index < parameters.Length; index++)
        {
            if (!MatchesType(parameters[index].ParameterType, binding.ParameterTypeNames[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesName(MemberInfo member, string managedName, string? obfuscatedName)
    {
        if (string.Equals(member.Name, managedName, StringComparison.Ordinal))
            return true;
        if (string.IsNullOrEmpty(obfuscatedName))
            return false;

        return member.CustomAttributes.Any(attribute =>
            string.Equals(attribute.AttributeType.Name, "ObfuscatedNameAttribute", StringComparison.Ordinal)
            && AttributeContainsExactName(attribute, obfuscatedName)
        );
    }

    private static bool AttributeContainsExactName(CustomAttributeData attribute, string expected)
    {
        foreach (CustomAttributeTypedArgument argument in attribute.ConstructorArguments)
        {
            if (argument.Value is string value && string.Equals(value, expected, StringComparison.Ordinal))
                return true;
        }
        foreach (CustomAttributeNamedArgument argument in attribute.NamedArguments)
        {
            if (argument.TypedValue.Value is string value && string.Equals(value, expected, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string TypeName(Type type) => type.FullName ?? type.Name;

    private static bool MatchesType(Type actual, string expected)
    {
        if (string.Equals(TypeName(actual), expected, StringComparison.Ordinal))
            return true;

        // Type.FullName embeds assembly-qualified generic arguments and therefore changes with
        // the host CoreLib version.  This one canonical spelling still requires the exact
        // Il2Cpp Action<T> generic definition and exact System.Boolean argument.
        return string.Equals(expected, "Il2CppSystem.Action<System.Boolean>", StringComparison.Ordinal)
            && actual.IsGenericType
            && string.Equals(
                actual.GetGenericTypeDefinition().FullName,
                "Il2CppSystem.Action`1",
                StringComparison.Ordinal
            )
            && actual.GetGenericArguments().Length == 1
            && actual.GetGenericArguments()[0] == typeof(bool);
    }
}
