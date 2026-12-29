#nullable enable

using System;
using System.Linq;
using System.Reflection;

namespace AutoNether.Services;

/// <summary>
/// Stateless helper for two-tier generated member resolution (Tier 1 exact match -> Tier 2 unique
/// structural outer-method anchor match). Zero caching; callers pass loaded assemblies explicitly.
/// </summary>
internal static class NetherGeneratedMemberSelfHealer
{
    private const string ObfuscatedNameAttributeName = "ObfuscatedNameAttribute";

    public static bool TryParseClosureOuterMethod(
        string? managedName,
        string? obfuscatedName,
        out string outerMethod
    )
    {
        if (!string.IsNullOrEmpty(obfuscatedName)
            && obfuscatedName.StartsWith("<", StringComparison.Ordinal))
        {
            int marker = obfuscatedName.IndexOf(">b__", StringComparison.Ordinal);
            if (marker > 1)
            {
                outerMethod = obfuscatedName.Substring(1, marker - 1);
                return true;
            }
        }

        if (!string.IsNullOrEmpty(managedName)
            && managedName.StartsWith("_", StringComparison.Ordinal))
        {
            int marker = managedName.IndexOf("_b__", StringComparison.Ordinal);
            if (marker > 1)
            {
                outerMethod = managedName.Substring(1, marker - 1);
                return true;
            }
        }

        outerMethod = string.Empty;
        return false;
    }

    public static bool MatchesClosureOuterMethod(MemberInfo candidate, string outerMethod)
    {
        string managedPrefix = "_" + outerMethod + "_b__";
        if (candidate.Name.StartsWith(managedPrefix, StringComparison.Ordinal))
            return true;

        string obfuscatedPrefix = "<" + outerMethod + ">b__";
        return HasObfuscatedNameMatching(
            candidate,
            value => value.StartsWith(obfuscatedPrefix, StringComparison.Ordinal)
        );
    }

    public static bool TryParseStateMachineAnchor(
        string fullTypeName,
        out string declaringTypeName,
        out string outerMethod
    )
    {
        declaringTypeName = string.Empty;
        outerMethod = string.Empty;
        if (string.IsNullOrEmpty(fullTypeName))
            return false;

        int plusIndex = fullTypeName.LastIndexOf('+');
        if (plusIndex <= 0 || plusIndex >= fullTypeName.Length - 1)
            return false;

        string nestedName = fullTypeName.Substring(plusIndex + 1);
        if (nestedName.StartsWith("_", StringComparison.Ordinal))
        {
            int marker = nestedName.IndexOf("_d__", StringComparison.Ordinal);
            if (marker > 1)
            {
                declaringTypeName = fullTypeName.Substring(0, plusIndex);
                outerMethod = nestedName.Substring(1, marker - 1);
                return true;
            }
        }

        if (nestedName.StartsWith("<", StringComparison.Ordinal))
        {
            int marker = nestedName.IndexOf(">d__", StringComparison.Ordinal);
            if (marker > 1)
            {
                declaringTypeName = fullTypeName.Substring(0, plusIndex);
                outerMethod = nestedName.Substring(1, marker - 1);
                return true;
            }
        }

        return false;
    }

    public static bool MatchesStateMachineOuterMethod(Type candidate, string outerMethod)
    {
        string managedPrefix = "_" + outerMethod + "_d__";
        if (candidate.Name.StartsWith(managedPrefix, StringComparison.Ordinal))
            return true;

        string obfuscatedPrefix = "<" + outerMethod + ">d__";
        string obfuscatedNestedSuffix = "+" + obfuscatedPrefix;
        return HasObfuscatedNameMatching(
            candidate,
            value => value.StartsWith(obfuscatedPrefix, StringComparison.Ordinal)
                || value.Contains(obfuscatedNestedSuffix, StringComparison.Ordinal)
        );
    }

    public static bool HasObfuscatedNameMatching(MemberInfo member, Func<string, bool> predicate) =>
        member.CustomAttributes.Any(attribute =>
            string.Equals(
                attribute.AttributeType.Name,
                ObfuscatedNameAttributeName,
                StringComparison.Ordinal
            )
            && AttributeContainsNameMatching(attribute, predicate)
        );

    public static bool TrySelectUnique<T>(
        T[] matches,
        out T? selected,
        out string failureCode
    )
    {
        if (matches.Length == 1)
        {
            selected = matches[0];
            failureCode = string.Empty;
            return true;
        }

        selected = default;
        failureCode = matches.Length == 0 ? "no-anchor-match" : "ambiguous-anchor-match";
        return false;
    }

    public static string FormatGeneratedMethodSelfHeal(
        Type targetType,
        string expectedName,
        string resolvedName
    ) =>
        "generated-method:"
        + (targetType.FullName ?? targetType.Name)
        + "."
        + expectedName
        + " -> "
        + resolvedName;

    public static string FormatStateMachineSelfHeal(
        string expectedTypeName,
        string resolvedTypeName
    ) =>
        "state-machine:" + expectedTypeName + " -> " + resolvedTypeName;

    private static bool AttributeContainsNameMatching(
        CustomAttributeData attribute,
        Func<string, bool> predicate
    )
    {
        foreach (CustomAttributeTypedArgument argument in attribute.ConstructorArguments)
        {
            if (argument.Value is string value && predicate(value))
                return true;
        }
        foreach (CustomAttributeNamedArgument argument in attribute.NamedArguments)
        {
            if (argument.TypedValue.Value is string value && predicate(value))
                return true;
        }
        return false;
    }
}
