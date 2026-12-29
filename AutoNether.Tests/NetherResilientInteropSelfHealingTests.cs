#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherResilientInteropSelfHealingTests
{
    private enum ExactEnum
    {
        Alpha = 1,
        Beta = 2,
        Extra = 99,
    }

    private enum AdditiveEnum
    {
        Alpha = 1,
        Beta = 2,
        Gamma = 10,
    }

    private enum QuietEnum
    {
        Alpha = 1,
        Beta = 2,
        Unrelated = 99,
    }

    [Fact]
    public void Enum_contract_ExactSet_fails_on_unexpected_member()
    {
        var failures = new List<string>();
        var warnings = new List<string>();
        NetherNativeCompatibilityPreflight.ValidateEnumContract(
            new[] { typeof(ExactEnum).Assembly },
            typeof(ExactEnum).FullName!,
            new[] { ("Alpha", 1), ("Beta", 2) },
            NetherEnumContractMode.ExactSet,
            failures,
            warnings
        );

        Assert.Single(failures);
        Assert.Contains("enum-contract-mismatch", failures[0], StringComparison.Ordinal);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Enum_contract_SubsetAuditAdditive_passes_with_exact_warning_on_extra_member()
    {
        var failures = new List<string>();
        var warnings = new List<string>();
        NetherNativeCompatibilityPreflight.ValidateEnumContract(
            new[] { typeof(AdditiveEnum).Assembly },
            typeof(AdditiveEnum).FullName!,
            new[] { ("Alpha", 1), ("Beta", 2) },
            NetherEnumContractMode.SubsetAuditAdditive,
            failures,
            warnings
        );

        Assert.Empty(failures);
        Assert.Single(warnings);
        Assert.Equal(
            typeof(AdditiveEnum).FullName + " => additive-enum-members:[Gamma=10]",
            warnings[0]
        );
    }

    [Fact]
    public void Enum_contract_SubsetAuditAdditive_fails_on_missing_or_renumbered_required_member()
    {
        var failures = new List<string>();
        var warnings = new List<string>();
        NetherNativeCompatibilityPreflight.ValidateEnumContract(
            new[] { typeof(AdditiveEnum).Assembly },
            typeof(AdditiveEnum).FullName!,
            new[] { ("Alpha", 1), ("Beta", 3) },
            NetherEnumContractMode.SubsetAuditAdditive,
            failures,
            warnings
        );

        Assert.Single(failures);
        Assert.Contains("enum-contract-mismatch", failures[0], StringComparison.Ordinal);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Enum_contract_SubsetQuiet_passes_without_warning_on_extra_member()
    {
        var failures = new List<string>();
        var warnings = new List<string>();
        NetherNativeCompatibilityPreflight.ValidateEnumContract(
            new[] { typeof(QuietEnum).Assembly },
            typeof(QuietEnum).FullName!,
            new[] { ("Alpha", 1), ("Beta", 2) },
            NetherEnumContractMode.SubsetQuiet,
            failures,
            warnings
        );

        Assert.Empty(failures);
        Assert.Empty(warnings);
    }

    [Fact]
    public void RequiredMembers_includes_all_seven_MNetherCodeEffectGroups_fields()
    {
        const string table = "Project.Master.NoaMessagePack.MNetherCodeEffectGroups";
        string[] actual = NetherNativeBindingCatalog.RequiredMembers
            .Where(m => m.TypeName == table)
            .Select(m => m.Path + ":" + m.ValueType)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        string[] expected = new[]
        {
            "effect_parameter_1:System.Int64",
            "effect_parameter_2:System.Int64",
            "effect_parameter_3:System.Int64",
            "effect_type:System.Int32",
            "group_id:System.Int64",
            "id:System.Int64",
            "power:System.Int32",
        };

        Assert.Equal(expected, actual);
    }

    private sealed class DriftedUniqueController
    {
        public sealed class __c
        {
            public static readonly __c __9 = new();

            public void _SetupPopupEvent_b__21_7(int value) { }
        }
    }

    private sealed class DriftedAmbiguousController
    {
        public sealed class __c
        {
            public static readonly __c __9 = new();

            public void _SetupPopupEvent_b__21_7(int value) { }
            public void _SetupPopupEvent_b__21_8(int value) { }
        }
    }

    [Fact]
    public void Generated_callback_self_heals_unique_outer_anchor_when_opted_in()
    {
        var binding = new NetherCodePopupInteropMethodBinding(
            "_SetupPopupEvent_b__20_4",
            "<SetupPopupEvent>b__20_4",
            new[] { "System.Int32" },
            "System.Void"
        ) { IsStatic = false, AllowAnchorSelfHeal = true };

        bool ok = NetherCodePopupInteropResolver.TryResolveGeneratedCallbackTarget(
            typeof(DriftedUniqueController),
            binding,
            out string error,
            out _,
            out MethodInfo? method,
            out string? selfHealed
        );

        Assert.True(ok, error);
        Assert.NotNull(method);
        Assert.Equal("_SetupPopupEvent_b__21_7", method!.Name);
        Assert.NotNull(selfHealed);
        Assert.Contains("generated-method:", selfHealed, StringComparison.Ordinal);
        Assert.Contains("_SetupPopupEvent_b__20_4 -> _SetupPopupEvent_b__21_7", selfHealed, StringComparison.Ordinal);
    }

    [Fact]
    public void Generated_callback_fails_closed_when_AllowAnchorSelfHeal_is_false()
    {
        var binding = new NetherCodePopupInteropMethodBinding(
            "_SetupPopupEvent_b__20_4",
            "<SetupPopupEvent>b__20_4",
            new[] { "System.Int32" },
            "System.Void"
        ) { IsStatic = false, AllowAnchorSelfHeal = false };

        bool ok = NetherCodePopupInteropResolver.TryResolveGeneratedCallbackTarget(
            typeof(DriftedUniqueController),
            binding,
            out string error,
            out _,
            out _,
            out string? selfHealed
        );

        Assert.False(ok);
        Assert.Null(selfHealed);
        Assert.Contains("no-exact-versioned-signature", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Generated_callback_fails_closed_when_anchor_matches_are_ambiguous()
    {
        var binding = new NetherCodePopupInteropMethodBinding(
            "_SetupPopupEvent_b__20_4",
            "<SetupPopupEvent>b__20_4",
            new[] { "System.Int32" },
            "System.Void"
        ) { IsStatic = false, AllowAnchorSelfHeal = true };

        bool ok = NetherCodePopupInteropResolver.TryResolveGeneratedCallbackTarget(
            typeof(DriftedAmbiguousController),
            binding,
            out string error,
            out _,
            out _,
            out string? selfHealed
        );

        Assert.False(ok);
        Assert.Null(selfHealed);
        Assert.Contains("ambiguous-anchor-match", error, StringComparison.Ordinal);
    }

    [Fact]
    public void State_machine_anchor_parser_handles_managed_and_obfuscated_names()
    {
        Assert.True(NetherGeneratedMemberSelfHealer.TryParseStateMachineAnchor(
            "Project.Nether.FloorSelection.SubViewController+_HandleStartEventByStatusAsync_d__32",
            out string declaringType,
            out string outerMethod
        ));
        Assert.Equal("Project.Nether.FloorSelection.SubViewController", declaringType);
        Assert.Equal("HandleStartEventByStatusAsync", outerMethod);

        Assert.True(NetherGeneratedMemberSelfHealer.TryParseStateMachineAnchor(
            "Project.Nether.FloorSelection.SubViewController+<ExecuteCurrentFloorEventSequenceAsync>d__55",
            out declaringType,
            out outerMethod
        ));
        Assert.Equal("Project.Nether.FloorSelection.SubViewController", declaringType);
        Assert.Equal("ExecuteCurrentFloorEventSequenceAsync", outerMethod);
    }

    private sealed class FakeAbilityEffect { }

    private sealed class FakeEntry
    {
        public FakeAbilityEffect? AbilityEffect { get; init; }
        public int CoverageResult { get; init; }
    }

    private sealed class FakeCodeModel
    {
        public IReadOnlyList<FakeEntry> Effects { get; init; } = Array.Empty<FakeEntry>();
        public static FakeCodeModel CreateModel(long codeId, int codeLevel) =>
            codeId switch
            {
                1 => new FakeCodeModel
                {
                    Effects = new[] { new FakeEntry { AbilityEffect = null, CoverageResult = 1 } },
                },
                2 => new FakeCodeModel
                {
                    Effects = new[]
                    {
                        new FakeEntry { AbilityEffect = null, CoverageResult = 1 },
                        new FakeEntry { AbilityEffect = new FakeAbilityEffect(), CoverageResult = 2 },
                        new FakeEntry { AbilityEffect = new FakeAbilityEffect(), CoverageResult = 4 },
                    },
                },
                3 => new FakeCodeModel
                {
                    Effects = new[]
                    {
                        new FakeEntry { AbilityEffect = null, CoverageResult = 1 },
                        new FakeEntry { AbilityEffect = null, CoverageResult = 1 },
                    },
                },
                _ => new FakeCodeModel { Effects = Array.Empty<FakeEntry>() },
            };
    }

    private static class FakeCalculator
    {
        public static int CountOfBuffTarget(FakeEntry entry, object chars) => entry.CoverageResult;
    }

    [Fact]
    public void Display_coverage_adapter_filters_non_ability_entries_on_multi_entry_codes()
    {
        var adapter = new NetherCodeDisplayCoverageAdapter.ResolvedAdapter(
            typeof(FakeCodeModel).GetMethod(nameof(FakeCodeModel.CreateModel))!,
            typeof(FakeCodeModel).GetProperty(nameof(FakeCodeModel.Effects))!,
            typeof(FakeEntry).GetProperty(nameof(FakeEntry.AbilityEffect))!,
            typeof(FakeCalculator).GetMethod(nameof(FakeCalculator.CountOfBuffTarget))!
        );

        // Single entry: delegates directly
        Assert.True(NetherCodeDisplayCoverageAdapter.TryGetDisplayCoverage(adapter, 1, 1, new object(), out int single));
        Assert.Equal(1, single);

        // Multi entry (Group=100): takes Max across AbilityEffect != null entries
        Assert.True(NetherCodeDisplayCoverageAdapter.TryGetDisplayCoverage(adapter, 2, 1, new object(), out int multi));
        Assert.Equal(4, multi);

        // Pure non-ability multi-entry group: returns false instead of fabricating coverage = 1
        Assert.False(NetherCodeDisplayCoverageAdapter.TryGetDisplayCoverage(adapter, 3, 1, new object(), out _));

        // Empty effects: returns false
        Assert.False(NetherCodeDisplayCoverageAdapter.TryGetDisplayCoverage(adapter, 99, 1, new object(), out _));
    }

    [Fact]
    public void Display_coverage_adapter_degrades_with_warning_when_types_are_missing()
    {
        var warnings = new List<string>();
        bool ok = NetherCodeDisplayCoverageAdapter.Validate(Array.Empty<Assembly>(), warnings);

        Assert.False(ok);
        Assert.Single(warnings);
        Assert.StartsWith("optional-capability:code-display-coverage => degraded:", warnings[0], StringComparison.Ordinal);
        Assert.False(NetherCodeDisplayCoverageAdapter.IsAvailable);
        Assert.False(NetherCodeDisplayCoverageAdapter.TryGetDisplayCoverage(1, 1, new object(), out _));
    }

    [Fact]
    public void State_machine_resolver_self_heals_unique_drifted_type_and_fails_on_ambiguous_or_incomplete()
    {
        Assembly dynamicUnique = BuildSyntheticStateMachineAssembly("UniqueAsm", new[]
        {
            ("_HandleStartEventByStatusAsync_d__40", true),
        });
        var binding = NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext;

        bool ok = NetherLifecycleInteropBindings.TryResolveMethod(
            new[] { dynamicUnique },
            binding,
            out MethodInfo? method,
            out string error,
            out string? selfHealed,
            out Type? resolvedType
        );

        Assert.True(ok, error);
        Assert.NotNull(method);
        Assert.NotNull(resolvedType);
        Assert.Equal("_HandleStartEventByStatusAsync_d__40", resolvedType!.Name);
        Assert.NotNull(selfHealed);
        Assert.Contains("state-machine:", selfHealed, StringComparison.Ordinal);

        // Incomplete candidate (missing required members) fails closed
        Assembly dynamicIncomplete = BuildSyntheticStateMachineAssembly("IncompleteAsm", new[]
        {
            ("_HandleStartEventByStatusAsync_d__40", false),
        });
        Assert.False(NetherLifecycleInteropBindings.TryResolveMethod(
            new[] { dynamicIncomplete },
            binding,
            out _,
            out string incompleteError,
            out _,
            out _
        ));
        Assert.Contains("no-anchor-match", incompleteError, StringComparison.Ordinal);

        // Two complete candidates fail closed as ambiguous
        Assembly dynamicAmbiguous = BuildSyntheticStateMachineAssembly("AmbiguousAsm", new[]
        {
            ("_HandleStartEventByStatusAsync_d__40", true),
            ("_HandleStartEventByStatusAsync_d__41", true),
        });
        Assert.False(NetherLifecycleInteropBindings.TryResolveMethod(
            new[] { dynamicAmbiguous },
            binding,
            out _,
            out string ambiguousError,
            out _,
            out _
        ));
        Assert.Contains("ambiguous-anchor-match", ambiguousError, StringComparison.Ordinal);
    }

    private static Assembly BuildSyntheticStateMachineAssembly(
        string assemblyName,
        (string NestedName, bool IncludeAllMembers)[] stateMachines
    )
    {
        AssemblyBuilder asm = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName(assemblyName),
            AssemblyBuilderAccess.Run
        );
        ModuleBuilder mod = asm.DefineDynamicModule(assemblyName + ".dll");

        TypeBuilder exceptionType = mod.DefineType("Il2CppSystem.Exception", TypeAttributes.Public | TypeAttributes.Class);
        Type exception = exceptionType.CreateType()!;

        TypeBuilder uniTaskStatusType = mod.DefineType("Cysharp.Threading.Tasks.UniTaskStatus", TypeAttributes.Public | TypeAttributes.Sealed, typeof(Enum));
        uniTaskStatusType.DefineField("value__", typeof(int), FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName);
        uniTaskStatusType.DefineField("Pending", uniTaskStatusType, FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal).SetConstant(0);
        Type uniTaskStatus = uniTaskStatusType.CreateType()!;

        TypeBuilder uniTaskSourceType = mod.DefineType("Cysharp.Threading.Tasks.IUniTaskSource", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        Type uniTaskSource = uniTaskSourceType.CreateType()!;

        TypeBuilder runnerPromiseType = mod.DefineType("Cysharp.Threading.Tasks.CompilerServices.IStateMachineRunnerPromise", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
        Type runnerPromise = runnerPromiseType.CreateType()!;

        TypeBuilder uniTaskType = mod.DefineType("Cysharp.Threading.Tasks.UniTask", TypeAttributes.Public | TypeAttributes.Class);
        uniTaskType.DefineField("Status", uniTaskStatus, FieldAttributes.Public);
        uniTaskType.DefineField("source", uniTaskSource, FieldAttributes.Public);
        Type uniTask = uniTaskType.CreateType()!;

        TypeBuilder builderType = mod.DefineType("Cysharp.Threading.Tasks.CompilerServices.AsyncUniTaskMethodBuilder", TypeAttributes.Public | TypeAttributes.Class);
        builderType.DefineField("Task", uniTask, FieldAttributes.Public);
        builderType.DefineField("runnerPromise", runnerPromise, FieldAttributes.Public);
        builderType.DefineField("ex", exception, FieldAttributes.Public);
        Type builder = builderType.CreateType()!;

        TypeBuilder controllerType = mod.DefineType(
            "Project.Nether.FloorSelection.SubViewController",
            TypeAttributes.Public | TypeAttributes.Class
        );

        foreach (var (nestedName, includeAllMembers) in stateMachines)
        {
            TypeBuilder nested = controllerType.DefineNestedType(nestedName, TypeAttributes.NestedPublic | TypeAttributes.Class);
            MethodBuilder moveNext = nested.DefineMethod("MoveNext", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            moveNext.GetILGenerator().Emit(OpCodes.Ret);

            nested.DefineField("__4__this", controllerType, FieldAttributes.Public);
            if (includeAllMembers)
            {
                nested.DefineField("__t__builder", builder, FieldAttributes.Public);
                nested.DefineField("__1__state", typeof(int), FieldAttributes.Public);
            }
            nested.CreateType();
        }

        controllerType.CreateType();
        return asm;
    }
}
