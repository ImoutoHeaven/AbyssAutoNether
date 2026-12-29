#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace AutoNether.Services;

/// <summary>
/// Optional reflection adapter for native code display-coverage projection. Decouples
/// <see cref="NetherAbyssCodePowerCalculator"/> signature refactors (such as replacing
/// <c>GetBuffTargetCount</c> with per-entry <c>CountOfBuffTarget</c>) so startup degrades cleanly
/// with a preflight warning instead of failing plugin load.
/// </summary>
internal static class NetherCodeDisplayCoverageAdapter
{
    public const string CodeModelTypeName = "Project.Nether.NetherCodeModel";
    public const string EntryModelTypeName = "Project.Nether.NetherCodeEffectEntryModel";
    public const string CalculatorTypeName = "Project.Nether.NetherAbyssCodePowerCalculator";
    public const string PartyCharacterArrayTypeName =
        "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Project.Nether.NetherPartyCharacterModel>";

    private const string WarningPrefix = "optional-capability:code-display-coverage => degraded:";
    private const BindingFlags StaticFlags =
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static volatile ResolvedAdapter? _active;

    internal sealed record ResolvedAdapter(
        MethodInfo CreateModelMethod,
        MemberInfo EffectsMember,
        MemberInfo AbilityEffectMember,
        MethodInfo CountOfBuffTargetMethod
    );

    public static bool IsAvailable => _active != null;

    public static bool Validate(Assembly[] loaded, List<string> warnings)
    {
        if (TryResolve(loaded, out ResolvedAdapter? adapter, out string error))
        {
            _active = adapter;
            return true;
        }

        _active = null;
        warnings.Add(WarningPrefix + error);
        return false;
    }

    public static bool TryResolve(
        Assembly[] loaded,
        out ResolvedAdapter? adapter,
        out string error
    )
    {
        adapter = null;
        Type? codeModelType = NetherLifecycleInteropBindings.ResolveType(loaded, CodeModelTypeName);
        if (codeModelType == null)
        {
            error = "missing-type:" + CodeModelTypeName;
            return false;
        }

        Type? entryModelType = NetherLifecycleInteropBindings.ResolveType(loaded, EntryModelTypeName);
        if (entryModelType == null)
        {
            error = "missing-type:" + EntryModelTypeName;
            return false;
        }

        Type? calculatorType = NetherLifecycleInteropBindings.ResolveType(loaded, CalculatorTypeName);
        if (calculatorType == null)
        {
            error = "missing-type:" + CalculatorTypeName;
            return false;
        }

        var createModelDescriptor = new NetherNativeMethodDescriptor(
            "CreateModel",
            new[] { "System.Int64", "System.Int32" },
            CodeModelTypeName
        ) { IsStatic = true };
        if (!NetherLifecycleInteropBindings.TryResolveExactMethod(
                codeModelType,
                createModelDescriptor,
                StaticFlags,
                out string createError,
                out MethodInfo? createModelMethod
            ))
        {
            error = createError;
            return false;
        }

        MemberInfo? effectsMember = FindReadableMember(codeModelType, "Effects");
        if (effectsMember == null)
        {
            error = "missing-member:" + CodeModelTypeName + ".Effects";
            return false;
        }

        MemberInfo? abilityEffectMember = FindReadableMember(entryModelType, "AbilityEffect");
        if (abilityEffectMember == null)
        {
            error = "missing-member:" + EntryModelTypeName + ".AbilityEffect";
            return false;
        }

        MethodInfo[] countCandidates = calculatorType
            .GetMethods(StaticFlags)
            .Where(method =>
                string.Equals(method.Name, "CountOfBuffTarget", StringComparison.Ordinal)
                && method.ReturnType == typeof(int)
                && HasExpectedCountOfBuffTargetParameters(method.GetParameters(), entryModelType)
            )
            .ToArray();
        if (countCandidates.Length != 1)
        {
            error = "missing-or-ambiguous:"
                + CalculatorTypeName
                + ".CountOfBuffTarget:"
                + countCandidates.Length;
            return false;
        }

        adapter = new ResolvedAdapter(
            createModelMethod!,
            effectsMember,
            abilityEffectMember,
            countCandidates[0]
        );
        error = string.Empty;
        return true;
    }

    public static bool TryGetDisplayCoverage(
        long codeId,
        int codeLevel,
        object characterModels,
        out int coverage
    ) => TryGetDisplayCoverage(_active, codeId, codeLevel, characterModels, out coverage);

    internal static bool TryGetDisplayCoverage(
        ResolvedAdapter? adapter,
        long codeId,
        int codeLevel,
        object? characterModels,
        out int coverage
    )
    {
        coverage = 0;
        if (adapter == null || characterModels == null)
            return false;

        try
        {
            object? codeModel = adapter.CreateModelMethod.Invoke(null, new object[] { codeId, codeLevel });
            if (codeModel == null)
                return false;

            object? effectsObj = ReadMemberValue(adapter.EffectsMember, codeModel);
            if (!TryExtractEffects(effectsObj, out List<object?> entries) || entries.Count == 0)
                return false;

            if (entries.Count == 1)
            {
                if (entries[0] == null)
                    return false;
                if (!TryInvokeCount(adapter, entries[0]!, characterModels, out int single))
                    return false;
                coverage = single;
                return true;
            }

            // Multi-entry Group = 100 codes: native CountOfBuffTarget unconditionally returns 1
            // when AbilityEffect == null (ISIL RVA 0x5405E60), so only ability entries contribute.
            bool foundAbility = false;
            int maxCoverage = 0;
            foreach (object? entry in entries)
            {
                if (entry == null)
                    continue;
                if (ReadMemberValue(adapter.AbilityEffectMember, entry) == null)
                    continue;
                if (!TryInvokeCount(adapter, entry, characterModels, out int entryCoverage))
                    return false;
                if (!foundAbility || entryCoverage > maxCoverage)
                {
                    maxCoverage = entryCoverage;
                    foundAbility = true;
                }
            }

            if (!foundAbility)
                return false;
            coverage = maxCoverage;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool TryInvokeCount(
        ResolvedAdapter adapter,
        object entry,
        object characterModels,
        out int count
    )
    {
        count = 0;
        object? raw = adapter.CountOfBuffTargetMethod.Invoke(null, new[] { entry, characterModels });
        if (raw is not int value || value < 0)
            return false;
        count = value;
        return true;
    }

    private static bool HasExpectedCountOfBuffTargetParameters(
        ParameterInfo[] parameters,
        Type entryModelType
    ) =>
        parameters.Length == 2
        && parameters[0].ParameterType == entryModelType
        && string.Equals(
            NetherLifecycleInteropBindings.TypeName(parameters[1].ParameterType),
            PartyCharacterArrayTypeName,
            StringComparison.Ordinal
        );

    private static MemberInfo? FindReadableMember(Type type, string name)
    {
        PropertyInfo? prop = type.GetProperty(name, InstanceFlags);
        if (prop != null && prop.GetMethod != null && prop.GetIndexParameters().Length == 0)
            return prop;
        return type.GetField(name, InstanceFlags);
    }

    private static object? ReadMemberValue(MemberInfo member, object target) => member switch
    {
        PropertyInfo prop => prop.GetValue(target),
        FieldInfo field => field.GetValue(target),
        _ => null,
    };

    private static bool TryExtractEffects(object? effectsObj, out List<object?> entries)
    {
        entries = new List<object?>();
        if (effectsObj == null)
            return false;

        if (effectsObj is IList list)
        {
            for (int i = 0; i < list.Count; i++)
                entries.Add(list[i]);
            return true;
        }

        if (effectsObj is IEnumerable enumerable)
        {
            foreach (object? item in enumerable)
                entries.Add(item);
            return true;
        }

        Type type = effectsObj.GetType();
        MethodInfo? getCount = FindZeroArgMethod(type, "get_Count")
            ?? FindInterfaceZeroArgMethod(type, "get_Count");
        MethodInfo? getItem = FindIntIndexerMethod(type, "get_Item")
            ?? FindInterfaceIntIndexerMethod(type, "get_Item");
        if (getCount == null || getItem == null)
            return false;

        object? rawCount = getCount.Invoke(effectsObj, null);
        if (rawCount is not int count || count < 0)
            return false;

        for (int i = 0; i < count; i++)
            entries.Add(getItem.Invoke(effectsObj, new object[] { i }));
        return true;
    }

    private static MethodInfo? FindZeroArgMethod(Type type, string name) =>
        type.GetMethod(name, InstanceFlags, null, Type.EmptyTypes, null);

    private static MethodInfo? FindInterfaceZeroArgMethod(Type type, string name) =>
        type.GetInterfaces()
            .Select(iface => iface.GetMethod(name, InstanceFlags, null, Type.EmptyTypes, null))
            .FirstOrDefault(method => method != null);

    private static MethodInfo? FindIntIndexerMethod(Type type, string name) =>
        type.GetMethod(name, InstanceFlags, null, new[] { typeof(int) }, null);

    private static MethodInfo? FindInterfaceIntIndexerMethod(Type type, string name) =>
        type.GetInterfaces()
            .Select(iface => iface.GetMethod(name, InstanceFlags, null, new[] { typeof(int) }, null))
            .FirstOrDefault(method => method != null);
}
