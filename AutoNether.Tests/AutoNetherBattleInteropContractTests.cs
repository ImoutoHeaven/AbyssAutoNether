#nullable enable

using Xunit;

namespace AutoNether.Tests;

public sealed class AutoNetherBattleInteropContractTests
{
    [Fact]
    public void Start_task_patch_observes_final_task_after_optional_AbyssMod_wrapper()
    {
        string patch = Read("AutoNether", "Patches", "NetherBattleStartTaskCapturePatch.cs");

        Assert.Contains("INativeDetour.CreateAndApply(", patch);
        Assert.Contains("DotAbyss.NativeDetour.StartQuestAsync.PostObservers.", patch);
        Assert.Contains("ObserveBattleStartTask(task)", patch);
        Assert.DoesNotContain("[HarmonyPatch", patch);
        Assert.DoesNotContain("RunNether", patch);
        Assert.DoesNotContain("HasActiveNetherOperation", patch);
    }

    [Fact]
    public void Runtime_and_settlement_have_no_direct_F11_dependency()
    {
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");
        string coordinator = Read("AutoNether", "Services", "NetherBattleSettlementCoordinator.cs");
        string controller = Read("AutoNether", "Services", "NetherAutoClimbController.cs");

        Assert.DoesNotContain("BattleSessionAutoSL", runtime);
        Assert.DoesNotContain("IsF11Busy", runtime);
        Assert.DoesNotContain("IsF11Busy", coordinator);
        Assert.DoesNotContain("AwaitingF11", coordinator);
        Assert.DoesNotContain("IsF11Busy", controller);
        Assert.DoesNotContain("AwaitingF11", controller);
        Assert.DoesNotContain("ObserveF11Busy", controller);
    }

    [Fact]
    public void Code_offer_registration_waits_for_initialized_native_model_before_detail_callback()
    {
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");

        Assert.Contains(
            "CodeSelectPopupControllerTypeName => TryMapCodeSelectPopup(registration)",
            runtime
        );
        Assert.Contains(
            "TryReadMember(registration.Controller, \"_model\", out object? rawModel)",
            runtime
        );
        Assert.Contains("NetherCodePopupReadiness.Evaluate(", runtime);
    }

    [Fact]
    public void Code_offer_registration_diagnostic_reports_f12_ownership_instead_of_unrelated_child_bindings()
    {
        // Fresh current-game Cpp2IL (GameAssembly f2ad9478...767) shows that the result animation
        // awaits NetherUtility.OpenAbyssCodeSelectPopupIfNeededAsync.  Its confirm and cancel
        // callbacks are the only terminal paths; all code-received/list/replacement bindings
        // belong to later, different popup stages and are therefore irrelevant at registration.
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");

        Assert.Contains("\"code-offer-registered\"", runtime, StringComparison.Ordinal);
        Assert.Contains("\"automationEnabled\"", runtime, StringComparison.Ordinal);
        Assert.Contains("\"automationPhase\"", runtime, StringComparison.Ordinal);
        Assert.Contains("\"disposition\"", runtime, StringComparison.Ordinal);
        Assert.Contains("automation-paused-no-mutation", runtime, StringComparison.Ordinal);
        Assert.Contains("player-owned-f12-disabled", runtime, StringComparison.Ordinal);
    }

    [Fact]
    public void Runtime_snapshots_convert_native_used_rerolls_to_remaining_availability()
    {
        // Fresh current-game Cpp2IL (GameAssembly f2ad9478...767) proves that
        // AbyssCodeSelectPopupController.CreateModel displays
        // NetherPointData.MaxCodeReload - NetherData.CodeReload. The latter is therefore the
        // consumed count, while policy snapshots intentionally expose the remaining count.
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");
        const string mapping = "CodeReloadCount = NetherCodeReloadAvailability.FromNative(";

        Assert.Equal(2, runtime.Split(mapping, StringSplitOptions.None).Length - 1);
        Assert.Equal(
            2,
            runtime.Split("pointData.MaxCodeReload,", StringSplitOptions.None).Length - 1
        );
        Assert.DoesNotContain("CodeReloadCount = data.CodeReload", runtime, StringComparison.Ordinal);
        Assert.Contains("new(\"codeReloadUsed\", data.CodeReload.ToString())", runtime, StringComparison.Ordinal);
        Assert.Contains(
            "new(\"codeReloadMaximum\", pointData.MaxCodeReload.ToString())",
            runtime,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "new(\"codeReloadRemaining\", state.CodeReloadCount.ToString())",
            runtime,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Authoritative_floor_scene_registration_primes_the_transition_cache_for_result_owned_code()
    {
        // Fresh current-game Cpp2IL: FloorSelection.SubViewController owns
        // HandleStartEventByStatusAsync, while NetherQuestBattleResultViewController and
        // AbyssCodeSelectPopupController are separate result-owned native controllers. The graph
        // must therefore be captured at the authoritative FloorSelection scene boundary.
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");
        string coordinator = Read("AutoNether", "Services", "NetherBattleResultCodeCoordinator.cs");

        Assert.Contains("if (authoritativeSceneRegistration)", runtime, StringComparison.Ordinal);
        Assert.Contains(
            "PrimeTransitionSnapshotCacheFromAuthoritativeScene(generation, source);",
            runtime,
            StringComparison.Ordinal
        );
        Assert.Contains("floor-selection-authoritative-prime", runtime, StringComparison.Ordinal);
        Assert.Contains("missing-cached-floor-selection-snapshot", coordinator, StringComparison.Ordinal);
    }

    [Fact]
    public void Battle_result_code_policy_uses_the_result_owned_popup_party_not_a_torn_down_floor_scene()
    {
        // Fresh current-game Cpp2IL: AbyssCodeSelectPopupController.InitializeView receives and
        // stores NetherPartyModel, while FloorSelection.TransitionNetherResultScene changes scene.
        // The result owner must therefore be independently gated and leave route horizons unknown
        // until FloorSelection rebinds, rather than pretending OnEntered still exists.
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");
        string routeEvidence = Read(
            "AutoNether",
            "Services",
            "NetherCodePolicyRouteEvidence.cs"
        );

        Assert.Contains("HasActiveBattleResultCodeOwner()", runtime);
        Assert.Contains("TryCaptureBattleResultCodeStrategyEvidence", runtime);
        Assert.Contains("TryMapStrategyPartyModel", runtime);
        Assert.Contains("TryMapStrategyPartyModelDeep", runtime);
        Assert.Contains("TryMapStrategyPartyModelShallow", runtime);
        Assert.Contains("EffectiveParametersKnown = false", runtime);
        Assert.Contains("MapBattleResultBeforeFloorRebind(", runtime, StringComparison.Ordinal);
        Assert.Contains(
            "battle-result-code-route-horizon-unavailable-before-floor-scene-rebind",
            routeEvidence,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Party_core_evidence_survives_an_optional_owned_ability_graph_capture_failure()
    {
        // Fresh current-game Project.dll 033a5d1e...c75f4 exposes identity, position, crest, HP and
        // the three AbilityEffectModel arrays as independent NetherPartyCharacterModel properties.
        // One unsupported owned ability graph must therefore degrade only AbilityMechanicsKnown;
        // otherwise every ordinary Code offer loses the otherwise authoritative Party profile.
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");

        Assert.Contains("TryMapStrategyPartyAbilityEffects(", runtime, StringComparison.Ordinal);
        Assert.Contains("AbilityMechanicsKnown = abilityMechanicsKnown", runtime, StringComparison.Ordinal);
        Assert.Contains("party-ability-mechanics-unavailable:", runtime, StringComparison.Ordinal);
    }

    [Fact]
    public void Battle_result_code_decision_emits_the_same_complete_audit_as_direct_code_policy()
    {
        string controller = Read("AutoNether", "Services", "NetherAutoClimbController.cs");
        string coordinator = Read(
            "AutoNether",
            "Services",
            "NetherBattleResultCodeCoordinator.cs"
        );

        Assert.Contains("\"battle-result\"", controller, StringComparison.Ordinal);
        Assert.Contains("AuditCodeDecision(", controller, StringComparison.Ordinal);
        Assert.Contains("NetherStrategyEvidenceAudit? StrategyAudit", coordinator, StringComparison.Ordinal);
    }

    [Fact]
    public void Native_code_mechanic_capture_downcasts_base_typed_il2cpp_wrappers()
    {
        // Fresh current-game Cpp2IL (Project.dll
        // 033a5d1e92df1f90d15b4f33312fb935327fd2baa87811b7860b227d6c1c75f4) proves
        // IAbilityEffectData exposes BattleSituationBase, AbilityTargetBase and AbilityEffectBase.
        // Il2CppInterop therefore requires TryCast<T>; CLR pattern matching only sees the wrapper.
        string capture = Read(
            "AutoNether",
            "Services",
            "NetherNativeMechanicProductionCapture.cs"
        );

        Assert.Contains(
            "TryCastNative<Project.BattleSituations.BattleSituationStartBattle>(source)",
            capture,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "TryCastNative<Project.AbilityTarget.AbilityTargetFriend>(source)",
            capture,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "TryCastNative<Project.AbilityEffect.AbilityEffectParameterBuff>(source)",
            capture,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "Project.Ingame.BuffEnableConditions.ConditionParameterHasBuff>(value)",
            capture,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("NetherStrategyTriggerEvidence mapped = source switch", capture);
        Assert.DoesNotContain("object? collection = effect switch", capture);
    }

    [Fact]
    public void Native_code_buff_parameter_capture_covers_every_current_concrete_reference_type()
    {
        // Fresh current-game Cpp2IL (Project.dll
        // 033a5d1e92df1f90d15b4f33312fb935327fd2baa87811b7860b227d6c1c75f4) exposes
        // 134 concrete IBuffParameterReference implementations. The existing four numeric base
        // families cover 109 of them; these are the complete remaining 25 concrete types. Keeping
        // this inventory explicit prevents a future Code offer from silently returning to the
        // unsupported-buff-parameter-reference gate when it uses a current native reference.
        string capture = Read(
            "AutoNether",
            "Services",
            "NetherNativeMechanicProductionCapture.cs"
        );
        string[] remainingConcreteReferences =
        [
            "BarrierParameterReference",
            "ConversionDefenceToAttackParameterReference",
            "ConversionParameterReference",
            "CrestBuffImpactParameterReference",
            "CrestBuffPassionParameterReference",
            "DamageOnActionParameterReference",
            "DotDamageParameterReference",
            "EnemyUnitTypeHateParameterReference",
            "FaithParameterReference",
            "ForceChainRestrictionParameterReference",
            "GrantStackAmountUpParameterReference",
            "HellFireParameterReference",
            "HibernationParameterReference",
            "HungerParameterReference",
            "IceArmorParameterReference",
            "IceFangParameterReference",
            "IcePrisonParameterReference",
            "ManaChargeQuantityUpParameterReference",
            "PoisonParameterReference",
            "ProvocationParameterReference",
            "ReviveParameterReference",
            "SatietyParameterReference",
            "SniperParameterReference",
            "SpecialSkillPatternFactorParameterReference",
            "StackConsumptionSubstituteParameterReference",
        ];

        foreach (string reference in remainingConcreteReferences)
        {
            Assert.Contains(
                "TryCastNative<Project.Ingame." + reference + ">(source)",
                capture,
                StringComparison.Ordinal
            );
        }
    }

    [Fact]
    public void Return_popup_owns_its_already_initialized_nested_scroll_without_waiting_for_a_wrapper_hook()
    {
        string runtime = Read("AutoNether", "Services", "NetherRuntimeBridge.cs");

        Assert.Contains(
            "TryBindReturnScrollFromCurrentPopupCore(\"checkpoint-poll\")",
            runtime,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            "TryBindReturnScrollFromPopupCore(registration, \"popup-registration\")",
            runtime,
            StringComparison.Ordinal
        );
        Assert.Contains("ParentPopup", runtime, StringComparison.Ordinal);
    }

    private static string Read(params string[] path) =>
        File.ReadAllText(Path.Combine(new[] { FindRepositoryRoot() }.Concat(path).ToArray()));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "AutoNether.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
