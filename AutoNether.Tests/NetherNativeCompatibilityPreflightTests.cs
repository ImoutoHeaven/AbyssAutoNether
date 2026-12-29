#nullable enable

using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using AutoNether.Patches;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherNativeCompatibilityPreflightTests
{
    [Fact]
    public void Missing_generic_task_status_rejects_load_while_non_generic_tasks_still_resolve()
    {
        using var packaged = PackagedInteropAssemblies.Load(renameGenericTaskStatus: true);
        Assembly tasks = packaged.Assemblies.Single(assembly => assembly.GetName().Name == "UniTask");
        Assert.NotNull(tasks.GetType("Cysharp.Threading.Tasks.UniTask")!.GetProperty("Status"));
        Assert.Null(tasks.GetType("Cysharp.Threading.Tasks.UniTask`1")!.GetProperty("Status"));

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.False(report.IsCompatible);
        Assert.Contains(report.Failures, failure => failure.Contains("Status", StringComparison.Ordinal));
    }

    [Fact]
    public void Renamed_direct_game_call_rejects_load_before_its_runtime_path_is_jitted()
    {
        using var packaged = PackagedInteropAssemblies.Load(renamedMethod: "CalculateUnitParametersMap");

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.False(report.IsCompatible);
        Assert.Contains(report.Failures, failure => failure.Contains("CalculateUnitParametersMap", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, "generated-singleton:null")]
    [InlineData(true, "generated-singleton-read:NullReferenceException")]
    public void Unavailable_generated_singleton_rejects_load_despite_valid_callback_metadata(
        bool throws,
        string expectedError
    )
    {
        using var packaged = PackagedInteropAssemblies.Load(singletonThrows: throws);

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.Validate(packaged.Assemblies);

        Assert.False(report.IsCompatible);
        Assert.True(report.Failures.Any(failure =>
            failure.Contains("AbyssCodeSelectPopupController", StringComparison.Ordinal)
            && failure.Contains(expectedError, StringComparison.Ordinal)), string.Join(Environment.NewLine, report.Failures));
    }

    [Theory]
    [InlineData("_partyModel")]
    [InlineData("_cancellationToken")]
    [InlineData("__4__this")]
    [InlineData("__t__builder")]
    [InlineData("__1__state")]
    [InlineData("_netherModel")]
    [InlineData("NetherType")]
    [InlineData("_selectableMNetherCodeIds")]
    [InlineData("_afterMNetherCodeId")]
    [InlineData("_onConfirm")]
    [InlineData("_onCancel")]
    [InlineData("TabIndexes")]
    [InlineData("_model")]
    [InlineData("_onChangeButtonClicked")]
    [InlineData("_onCompleted")]
    [InlineData("_tabGroupView")]
    [InlineData("_contentModelList")]
    [InlineData("_mNetherEventPartsArray")]
    [InlineData("_mNetherFloorShopContentsArray")]
    [InlineData("MNetherId")]
    [InlineData("CharacterModels")]
    [InlineData("CharacterAbilityEffectModels")]
    [InlineData("EquipmentAbilityEffectModels")]
    [InlineData("NetherCodeCategoryType")]
    [InlineData("SkipAndConfirmButton")]
    [InlineData("IsClosing")]
    [InlineData("ContentThumbnails")]
    [InlineData("OpenAnim")]
    [InlineData("SkipAnim")]
    public void Renamed_required_member_rejects_load_even_when_patch_methods_are_unchanged(
        string memberName
    )
    {
        using var packaged = PackagedInteropAssemblies.Load(memberName);

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.False(report.IsCompatible);
        Assert.Contains(report.Failures, failure => failure.Contains(memberName, StringComparison.Ordinal));
    }

    [Fact]
    public void Current_packaged_game_passes_required_metadata_contracts_before_patching()
    {
        NetherInteropTargetCatalog.RegisterPatchTypes(AutoNether.Patches.PatchManager.PatchTypes);
        using var packaged = PackagedInteropAssemblies.Load();

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.True(report.IsCompatible, string.Join(Environment.NewLine, report.Failures));
        Assert.Empty(report.SelfHealed);
        Assert.Empty(report.Warnings);
        Assert.Equal(71, report.CheckedMethodCount);
        Assert.Equal(22, report.CheckedGeneratedMethodCount);
        Assembly project = packaged.Assemblies.Single(assembly => assembly.GetName().Name == "Project");
        Assert.NotNull(project.GetType(NetherNativeBindingCatalog.NetherUtilityType)!
            .GetMethod("GetNetherCodeMaxLevel", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.NotNull(project.GetType(NetherNativeBindingCatalog.AbyssCodeLevelUpControllerType)!
            .GetMethod("SetupPopupEvent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.NotNull(project.GetType(NetherNativeBindingCatalog.ErosionCautionControllerType)!
            .GetMethod("SetupPopupEvent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        Assert.DoesNotContain(
            NetherNativeBindingCatalog.RequiredGeneratedMethods,
            contract => contract.TypeName == NetherNativeBindingCatalog.ErosionCautionControllerType
                && contract.Method.ManagedName == "_SetupPopupEvent_b__4_1"
        );
    }

    [Theory]
    [InlineData(NetherNativeBindingCatalog.AbyssCodeLevelUpControllerType, "_mNetherCodeId")]
    [InlineData(NetherNativeBindingCatalog.ErosionCautionControllerType, "_onClickCancel")]
    [InlineData(NetherNativeBindingCatalog.CodeListControllerType, "_canCancelReplace")]
    [InlineData(NetherNativeBindingCatalog.CodeListControllerType, "_allowHappeningAsReplaceSource")]
    [InlineData("Project.BattleResult.NetherQuestBattleResultModel", "NetherType")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "m_nether_code_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "level")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_type")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_parameter_1")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_parameter_2")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_parameter_3")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "power")]
    [InlineData("Project.Master.NoaMessagePack.MNetherMapDifficulties", "m_nether_map_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherMapDifficulties", "difficulty")]
    [InlineData("Project.Master.NoaMessagePack.MNetherMapDifficulties", "type")]
    [InlineData("Project.Master.NoaMessagePack.MNetherMapDifficulties", "parameter_1")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventRelations", "m_nether_map_floor_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventRelations", "m_nether_floor_event_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventParts", "condition_type")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventParts", "condition_parameter")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventParts", "success_event_part_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventParts", "failure_event_part_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventParts", "m_nether_floor_event_part_content_id")]
    [InlineData("Project.Master.NoaMessagePack.MNetherFloorEventParts", "m_nether_floor_event_part_amount")]
    [InlineData("Project.Master.NoaMessagePack.MNetherCodes", "type")]
    [InlineData("Project.User.NetherData", "MaxErosionPoint")]
    [InlineData("Project.User.NetherData", "DifficultyLevel")]
    [InlineData("Project.User.NetherData", "MaxClearedDifficultyLevel")]
    [InlineData("Project.User.NetherData", "LastCodeLotteRarityType")]
    [InlineData("Project.User.NetherData", "RouletteSuccessCount")]
    [InlineData("Project.User.NetherPointData", "FreeStack")]
    public void Renamed_nether2_member_on_exact_declaring_type_rejects_load(
        string declaringType,
        string memberName
    )
    {
        using var packaged = PackagedInteropAssemblies.Load(
            renamedMember: memberName,
            renamedMemberType: declaringType
        );

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.False(report.IsCompatible);
        Assert.Contains(
            report.Failures,
            failure => failure.Contains(declaringType + "." + memberName, StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(NetherNativeBindingCatalog.CodeListControllerType, "CanSelectAsReplaceRemoveTarget")]
    [InlineData(NetherNativeBindingCatalog.CodeListControllerType, "OnClickReplace")]
    [InlineData(NetherNativeBindingCatalog.EventControllerType, "ContinueGambleRound")]
    [InlineData(NetherNativeBindingCatalog.NetherUtilityType, "GetAvailablePlayCount")]
    [InlineData(NetherNativeBindingCatalog.AbyssCodeLevelUpControllerType + "+__c", "_SetupPopupEvent_b__8_0")]
    [InlineData(NetherNativeBindingCatalog.ErosionCautionControllerType + "+__c", "_SetupPopupEvent_b__4_0")]
    public void Renamed_nether2_method_or_callback_on_exact_declaring_type_rejects_load(
        string declaringType,
        string methodName
    )
    {
        using var packaged = PackagedInteropAssemblies.Load(
            renamedMethod: methodName,
            renamedMethodType: declaringType
        );

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.False(report.IsCompatible);
        string expectedType = declaringType.EndsWith("+__c", StringComparison.Ordinal)
            ? declaringType[..^4]
            : declaringType;
        Assert.Contains(
            report.Failures,
            failure => failure.Contains(expectedType, StringComparison.Ordinal)
                && failure.Contains(methodName, StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData(NetherNativeBindingCatalog.AbilityScopeEnemySideType)]
    [InlineData(NetherNativeBindingCatalog.AbyssCodeLevelUpControllerType)]
    [InlineData(NetherNativeBindingCatalog.ErosionCautionControllerType)]
    public void Missing_required_nether2_type_rejects_load(string typeName)
    {
        using var packaged = PackagedInteropAssemblies.Load(renamedType: typeName);

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);

        Assert.False(report.IsCompatible);
        Assert.Contains(
            report.Failures,
            failure => failure.Contains(typeName, StringComparison.Ordinal)
                && failure.Contains("missing-type", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Il2cpp_value_types_like_cancellation_token_construct_default_values_instead_of_null()
    {
        using var packaged = PackagedInteropAssemblies.Load();
        Assembly project = packaged.Assemblies.Single(assembly => assembly.GetName().Name == "Project");
        Type popupType = project.GetType("Project.Nether.NetherTreasurePopup.NetherTreasurePopup", throwOnError: false)!;
        MethodInfo skipMethod = popupType.GetMethod("SkipOpenTreasureAnimationAsync")!;
        Type cancellationToken = skipMethod.GetParameters()[0].ParameterType;
        Assert.Equal("Il2CppSystem.Threading.CancellationToken", cancellationToken.FullName);
        Assert.False(cancellationToken.IsValueType);
        Assert.True(NetherRuntimeBridge.ShouldConstructDefaultValue(cancellationToken));
        Assert.True(NetherRuntimeBridge.ShouldConstructDefaultValue(typeof(int)));
        Assert.False(NetherRuntimeBridge.ShouldConstructDefaultValue(typeof(string)));
    }

    [Fact]
    public void Missing_game_assemblies_fail_closed_with_aggregate_evidence()
    {
        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.Validate(Array.Empty<Assembly>());

        Assert.False(report.IsCompatible);
        Assert.True(report.Failures.Count > 10);
        Assert.Contains(report.Failures, failure => failure.Contains("missing-type", StringComparison.Ordinal));
    }

    [Fact]
    public void Patch_catalog_contains_every_Harmony_patch_class_exactly_once()
    {
        string patchSource = string.Join(
            Environment.NewLine,
            Directory.GetFiles(
                    Path.Combine(FindRepositoryRoot(), "AutoNether", "Patches"),
                    "*.cs"
                )
                .Select(File.ReadAllText)
        );
        string[] declared = Regex.Matches(
                patchSource,
                @"\[HarmonyPatch\]\s*(?:internal|public)\s+static\s+class\s+(\w+)"
            )
            .Select(match => match.Groups[1].Value)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        string[] cataloged = PatchManager.PatchTypes
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(declared, cataloged);
        Assert.Equal(cataloged.Length, cataloged.Distinct().Count());
    }

    [Fact]
    public void Plugin_runs_preflight_before_any_AutoNether_initialization_or_patch()
    {
        string source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "AutoNether",
            "Core",
            "Plugin.cs"
        ));
        int gate = source.IndexOf("NetherNativeCompatibilityPreflight.Validate", StringComparison.Ordinal);

        Assert.True(gate >= 0, "missing native compatibility preflight");
        Assert.True(gate < source.IndexOf("AutoNether.Config.Initialize()", StringComparison.Ordinal));
        Assert.True(gate < source.IndexOf("AddComponent<Hotkey>()", StringComparison.Ordinal));
        Assert.True(gate < source.IndexOf("PatchManager.Initialize()", StringComparison.Ordinal));
        Assert.True(gate < source.IndexOf("NetherAutoClimbController.Initialize", StringComparison.Ordinal));
        Assert.Contains("throw new InvalidOperationException", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Runtime_bridge_cannot_introduce_an_uncataloged_reflection_method_descriptor()
    {
        string source = AutoNetherSourceLocator.ReadSource("AutoNether", "Interop", "NetherRuntimeBridge.cs");

        Assert.DoesNotContain("new NetherNativeMethodDescriptor", source, StringComparison.Ordinal);
        Assert.DoesNotContain("NetherNativeMethodDescriptor descriptor = new", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Required_master_data_cache_tables_exist_on_MFirstDownload_and_optional_tables_use_guard()
    {
        using var packaged = PackagedInteropAssemblies.Load();
        Assembly project = packaged.Assemblies.Single(assembly => assembly.GetName().Name == "Project");
        Type? firstDownload = project.GetType("Project.Master.NoaMessagePack.MFirstDownload");
        Assert.NotNull(firstDownload);

        HashSet<string> firstDownloadTables = firstDownload!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.PropertyType)
            .Where(type => type.IsGenericType && type.GetGenericArguments().Length == 1)
            .Select(type => type.GetGenericArguments()[0].Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(firstDownloadTables);
        Assert.DoesNotContain("MNetherFloorEventRelations", firstDownloadTables);

        var missingFromFirstDownload = new List<string>();
        foreach (string file in AutoNetherSourceLocator.EnumeratePluginSourceFiles())
        {
            string source = File.ReadAllText(file);
            foreach (Match match in Regex.Matches(source, @"\bGetCache<(\w+)>\s*\("))
            {
                string tableName = match.Groups[1].Value;
                if (tableName == "T")
                    continue;
                if (!firstDownloadTables.Contains(tableName))
                    missingFromFirstDownload.Add(Path.GetFileName(file) + ":" + tableName);
            }
        }

        Assert.Empty(missingFromFirstDownload);

        string bridgeSource = AutoNetherSourceLocator.ReadSource("AutoNether", "Interop", "NetherRuntimeBridge.cs");
        Assert.Contains(
            "TryGetOptionalMasterCache<MNetherFloorEventRelations>",
            bridgeSource,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Empty_patch_type_catalog_fails_closed()
    {
        var previous = NetherInteropTargetCatalog.PatchTypes;
        try
        {
            NetherInteropTargetCatalog.RegisterPatchTypes(Array.Empty<Type>());
            NetherNativeCompatibilityReport report =
                NetherNativeCompatibilityPreflight.Validate(Array.Empty<Assembly>());
            Assert.False(report.IsCompatible);
            Assert.Contains("empty-patch-type-catalog", report.Failures);
        }
        finally
        {
            NetherInteropTargetCatalog.RegisterPatchTypes(previous);
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AutoNether.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found");
    }

    [Fact]
    public void Buff_strategy_enum_contracts_match_packaged_Project_dll()
    {
        NetherInteropTargetCatalog.RegisterPatchTypes(AutoNether.Patches.PatchManager.PatchTypes);
        using var packaged = PackagedInteropAssemblies.Load();
        Assembly project = packaged.Assemblies.Single(assembly => assembly.GetName().Name == "Project");

        AssertEnumExact(
            project,
            "Project.Ingame.StatusPriorityType",
            ("Invalid", -1),
            ("Gimmick", 0),
            ("Crest", 1),
            ("Abnormal", 2),
            ("Unique", 3),
            ("Debuff", 4),
            ("Buff", 5)
        );
        AssertEnumExact(
            project,
            "Project.Ingame.BuffEffectType",
            ("Buff", 0),
            ("DeBuff", 1),
            ("Unique", 2)
        );
        AssertEnumExact(
            project,
            "Project.Ingame.BuffCoexistenceType",
            ("Allow", 0),
            ("HigherValue", 1),
            ("LongerRemainTime", 2),
            ("Latest", 3),
            ("Oldest", 4),
            ("Stack", 5),
            ("ExclusiveCrest", 6)
        );
        AssertEnumExact(
            project,
            "Project.Master.NetherFloorType",
            ("None", 0),
            ("Battle", 1),
            ("BattleBoss", 2),
            ("BattleMiniBoss", 3),
            ("Event", 4),
            ("Recovery", 5),
            ("Shop", 6),
            ("Treasure", 7),
            ("Default", 8),
            ("Roulette", 9),
            ("GreedAltar", 10)
        );
        AssertEnumExact(
            project,
            "Project.Master.NetherType",
            ("Nether1", 1),
            ("Nether2", 2)
        );
        AssertEnumExact(
            project,
            "Project.User.NetherStatusType",
            ("Locked", 0),
            ("NotPlayed", 1),
            ("Play", 2),
            ("Wait", 3),
            ("Battle", 5),
            ("Sleep", 6),
            ("Lose", 7),
            ("Clear", 8)
        );
        AssertEnumExact(
            project,
            "Project.Master.DropRarityLevel",
            ("NoEffect", 0),
            ("Silver", 1),
            ("Purple", 2),
            ("Gold", 3),
            ("Red", 4),
            ("UniqueWeapon", 5)
        );
        AssertEnumExact(
            project,
            "Project.Master.NetherEventConditionType",
            ("None", 0),
            ("NetherGoldOver", 1),
            ("HasHappeningCode", 2),
            ("HasCode", 3),
            ("NetherKeyOver", 4)
        );
        AssertEnumExact(
            project,
            "Project.NetherCodeCategoryType",
            ("Technique", 1),
            ("Strength", 2),
            ("ErosionResistance", 3),
            ("ErosionEnhancement", 4)
        );
        AssertEnumExact(
            project,
            "Project.NetherCodeEffectType",
            ("NetherAbility", 1),
            ("CommonAbility", 2),
            ("ErosionAdditionUp", 6),
            ("ErosionAdditionDown", 7),
            ("ErosionRateUp", 8),
            ("ErosionRateDown", 9),
            ("Group", 100)
        );
        AssertEnumExact(
            project,
            "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType",
            ("Normal", 0),
            ("Change", 1),
            ("Replace", 2)
        );
        AssertEnumExact(
            project,
            "Project.Master.CharacterPartyPositionFlag",
            ("Front", 2),
            ("Back", 4),
            ("Supporter", 8)
        );
        AssertEnumExact(
            project,
            "Project.Master.ManaTypeFlag",
            ("Passion", 4),
            ("Impact", 8)
        );
        AssertEnumContains(
            project,
            "Project.Api.BattleQuestType",
            ("Nether1", 110),
            ("Nether2", 111)
        );
        AssertEnumContains(
            project,
            "Project.Master.ContentType",
            ("Item", 30),
            ("NetherItem", 31),
            ("LimitedItem", 33),
            ("NetherCode", 160),
            ("NetherGold", 165),
            ("NetherKey", 166)
        );
        AssertEnumContains(
            project,
            "Project.Master.ItemType",
            ("NetherItem", 90),
            ("NetherEquipment", 91),
            ("AppraisalTicket", 110)
        );

        NetherNativeCompatibilityReport report =
            NetherNativeCompatibilityPreflight.ValidateMetadata(packaged.Assemblies, packaged.PluginAssembly);
        Assert.True(report.IsCompatible, string.Join(Environment.NewLine, report.Failures));

        static void AssertEnumExact(Assembly assembly, string typeName, params (string Name, int Value)[] expected)
        {
            Type enumType = assembly.GetType(typeName)!;
            Assert.NotNull(enumType);
            Assert.True(enumType.IsEnum);
            var actual = Enum.GetNames(enumType)
                .OrderBy(name => Convert.ToInt32(Enum.Parse(enumType, name), System.Globalization.CultureInfo.InvariantCulture))
                .Select(name => (name, Convert.ToInt32(Enum.Parse(enumType, name), System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            Assert.Equal(expected, actual);
        }

        static void AssertEnumContains(Assembly assembly, string typeName, params (string Name, int Value)[] expected)
        {
            Type enumType = assembly.GetType(typeName)!;
            Assert.NotNull(enumType);
            Assert.True(enumType.IsEnum);
            Dictionary<string, int> actual = Enum.GetNames(enumType)
                .ToDictionary(
                    name => name,
                    name => Convert.ToInt32(Enum.Parse(enumType, name), System.Globalization.CultureInfo.InvariantCulture),
                    StringComparer.Ordinal
                );
            foreach (var (name, value) in expected)
            {
                Assert.True(actual.TryGetValue(name, out int actualValue), $"{typeName} missing {name}");
                Assert.Equal(value, actualValue);
            }
        }
    }

    private sealed class PackagedInteropAssemblies : IDisposable
    {
        private readonly AssemblyLoadContext _context;

        private PackagedInteropAssemblies(AssemblyLoadContext context)
        {
            _context = context;
        }

        public IReadOnlyList<Assembly> Assemblies => _context.Assemblies.ToArray();
        public Assembly PluginAssembly => _context.Assemblies.Single(assembly => assembly.GetName().Name == "AutoNether");

        public static PackagedInteropAssemblies Load(
            string? renamedMember = null,
            bool? singletonThrows = null,
            string? renamedMethod = null,
            bool renameGenericTaskStatus = false,
            string? renamedMemberType = null,
            string? renamedMethodType = null,
            string? renamedType = null
        )
        {
            const string interopDirectory = "/game/BepInEx/interop";
            const string coreDirectory = "/game/BepInEx/core";
            Assert.True(Directory.Exists(interopDirectory), "game interop must be mounted at /game");

            var context = new AssemblyLoadContext("native-preflight-packaged", isCollectible: true);
            context.Resolving += (_, name) =>
            {
                string candidate = Path.Combine(interopDirectory, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
                candidate = Path.Combine(coreDirectory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };
            if (renamedMember == null && singletonThrows == null && renamedMethod == null && !renameGenericTaskStatus && renamedType == null)
                context.LoadFromAssemblyPath(Path.Combine(interopDirectory, "Project.dll"));
            else
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(interopDirectory, renameGenericTaskStatus ? "UniTask.dll" : "Project.dll"));
                using var pe = new PEReader(new MemoryStream(bytes, writable: false));
                MetadataReader metadata = pe.GetMetadataReader();
                StringHandle replacementName = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
                    .Select(method => method.Name).First(name => metadata.GetString(name) == "ToString");

                if (renamedType != null)
                {
                    TypeDefinitionHandle typeHandle = FindTypeHandle(renamedType);
                    RenameRow(TableIndex.TypeDef, MetadataTokens.GetRowNumber(typeHandle), 4, replacementName);
                }
                if (renamedMember != null)
                {
                    if (renamedMemberType != null)
                    {
                        TypeDefinition declaring = metadata.GetTypeDefinition(FindTypeHandle(renamedMemberType));
                        PropertyDefinitionHandle propertyHandle = declaring.GetProperties()
                            .Single(handle => metadata.GetString(metadata.GetPropertyDefinition(handle).Name) == renamedMember);
                        PropertyDefinition property = metadata.GetPropertyDefinition(propertyHandle);
                        RenameRow(TableIndex.Property, MetadataTokens.GetRowNumber(propertyHandle), 2, replacementName);
                        MethodDefinitionHandle getter = property.GetAccessors().Getter;
                        if (!getter.IsNil)
                            RenameRow(TableIndex.MethodDef, MetadataTokens.GetRowNumber(getter), 8, replacementName);
                    }
                    else
                    {
                        StringHandle[] names = metadata.PropertyDefinitions
                            .Select(metadata.GetPropertyDefinition)
                            .Where(property => metadata.GetString(property.Name) == renamedMember)
                            .SelectMany(property => new[]
                            {
                                property.Name,
                                metadata.GetMethodDefinition(property.GetAccessors().Getter).Name,
                            })
                            .Distinct()
                            .ToArray();
                        Assert.NotEmpty(names);
                        int heap = pe.PEHeaders.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.String);
                        // Preserve PE layout and method bodies; only the interop member identities drift.
                        foreach (StringHandle name in names)
                            bytes[heap + MetadataTokens.GetHeapOffset(name)] = (byte)'X';
                    }
                }
                if (singletonThrows.HasValue)
                {
                    TypeDefinition controller = metadata.TypeDefinitions
                        .Select(metadata.GetTypeDefinition)
                        .Single(type => metadata.GetString(type.Namespace) == "Project.Nether.AbyssCodeSelectPopup"
                            && metadata.GetString(type.Name) == "AbyssCodeSelectPopupController");
                    TypeDefinition holder = controller.GetNestedTypes().Select(metadata.GetTypeDefinition)
                        .Single(type => metadata.GetString(type.Name) == "__c");
                    MethodDefinition[] methods = holder.GetMethods().Select(metadata.GetMethodDefinition).ToArray();
                    // These isolated interop fixtures can exercise the live gate without a native process.
                    StubMethod(methods.Single(method => metadata.GetString(method.Name) == ".cctor"), new byte[] { 0x2a });
                    StubMethod(methods.Single(method => metadata.GetString(method.Name) == "get___9"),
                        new byte[] { 0x14, singletonThrows.Value ? (byte)0x7a : (byte)0x2a });
                }
                if (renamedMethod != null)
                {
                    if (renamedMethodType != null)
                    {
                        TypeDefinition declaring = metadata.GetTypeDefinition(FindTypeHandle(renamedMethodType));
                        MethodDefinitionHandle[] targets = declaring.GetMethods()
                            .Where(handle => metadata.GetString(metadata.GetMethodDefinition(handle).Name) == renamedMethod)
                            .ToArray();
                        Assert.NotEmpty(targets);
                        foreach (MethodDefinitionHandle target in targets)
                            RenameRow(TableIndex.MethodDef, MetadataTokens.GetRowNumber(target), 8, replacementName);
                    }
                    else
                    {
                        StringHandle[] names = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
                            .Where(method => metadata.GetString(method.Name) == renamedMethod)
                            .Select(method => method.Name).Distinct().ToArray();
                        Assert.NotEmpty(names);
                        int heap = pe.PEHeaders.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.String);
                        foreach (StringHandle name in names)
                            bytes[heap + MetadataTokens.GetHeapOffset(name)] = (byte)'X';
                    }
                }
                if (renameGenericTaskStatus)
                {
                    TypeDefinition task = metadata.TypeDefinitions.Select(metadata.GetTypeDefinition)
                        .Single(type => metadata.GetString(type.Namespace) == "Cysharp.Threading.Tasks"
                            && metadata.GetString(type.Name) == "UniTask`1");
                    PropertyDefinitionHandle status = task.GetProperties().Single(handle =>
                        metadata.GetString(metadata.GetPropertyDefinition(handle).Name) == "Status");
                    MethodDefinitionHandle getter = metadata.GetPropertyDefinition(status).GetAccessors().Getter;
                    // Name heap entries can be shared by generic and non-generic tasks. Redirect only
                    // these two rows, leaving the non-generic Status contract and all IL intact.
                    RenameRow(TableIndex.Property, MetadataTokens.GetRowNumber(status), 2, replacementName);
                    RenameRow(TableIndex.MethodDef, MetadataTokens.GetRowNumber(getter), 8, replacementName);
                }
                using var stream = new MemoryStream(bytes, writable: false);
                context.LoadFromStream(stream);
                if (renameGenericTaskStatus)
                    context.LoadFromAssemblyPath(Path.Combine(interopDirectory, "Project.dll"));

                TypeDefinitionHandle FindTypeHandle(string fullName)
                {
                    string[] parts = fullName.Split('+');
                    int lastDot = parts[0].LastIndexOf('.');
                    string ns = lastDot >= 0 ? parts[0][..lastDot] : string.Empty;
                    string name = lastDot >= 0 ? parts[0][(lastDot + 1)..] : parts[0];
                    TypeDefinitionHandle current = metadata.TypeDefinitions.Single(handle =>
                    {
                        TypeDefinition type = metadata.GetTypeDefinition(handle);
                        return !type.IsNested
                            && metadata.GetString(type.Namespace) == ns
                            && metadata.GetString(type.Name) == name;
                    });
                    for (int index = 1; index < parts.Length; index++)
                    {
                        string nestedName = parts[index];
                        current = metadata.GetTypeDefinition(current).GetNestedTypes()
                            .Single(handle => metadata.GetString(metadata.GetTypeDefinition(handle).Name) == nestedName);
                    }
                    return current;
                }

                void RenameRow(TableIndex table, int row, int nameOffset, StringHandle name)
                {
                    int offset = pe.PEHeaders.MetadataStartOffset + metadata.GetTableMetadataOffset(table)
                        + (row - 1) * metadata.GetTableRowSize(table) + nameOffset;
                    int index = MetadataTokens.GetHeapOffset(name);
                    byte[] encoded = metadata.GetHeapSize(HeapIndex.String) > ushort.MaxValue
                        ? BitConverter.GetBytes(index)
                        : BitConverter.GetBytes(checked((ushort)index));
                    encoded.CopyTo(bytes, offset);
                }

                void StubMethod(MethodDefinition method, byte[] code)
                {
                    int rva = method.RelativeVirtualAddress;
                    SectionHeader section = pe.PEHeaders.SectionHeaders.Single(section =>
                        rva >= section.VirtualAddress && rva < section.VirtualAddress + section.VirtualSize);
                    int header = section.PointerToRawData + rva - section.VirtualAddress;
                    int body = header + ((bytes[header] & 3) == 2 ? 1 : (bytes[header + 1] >> 4) * 4);
                    int length = pe.GetMethodBody(rva).GetILBytes()!.Length;
                    Assert.True(length >= code.Length);
                    Array.Clear(bytes, body, length);
                    code.CopyTo(bytes, body + length - code.Length);
                }
            }
            context.LoadFromAssemblyPath(Path.Combine(interopDirectory, "Absf.dll"));
            context.LoadFromAssemblyPath(Path.Combine(interopDirectory, "UnityEngine.AnimationModule.dll"));
            context.LoadFromAssemblyPath(Path.Combine(interopDirectory, "UnityEngine.CoreModule.dll"));
            context.LoadFromAssemblyPath(typeof(Plugin).Assembly.Location);
            return new PackagedInteropAssemblies(context);
        }

        public void Dispose() => _context.Unload();
    }
}
