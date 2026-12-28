using System;
using System.Collections.Generic;
using AutoNether.Services;
using HarmonyLib;

namespace AutoNether.Patches;

public static class PatchManager
{
    public static IReadOnlyList<Type> PatchTypes { get; } = new[]
    {
        typeof(NetherAutoClimbPatch),
        typeof(NetherAutoClimbBattleSettingsDestroyPrefixPatch),
        typeof(NetherBattleTerminalPatch),
        typeof(NetherAutoClimbStartStatusTaskPatch),
        typeof(NetherAutoClimbResultPatch),
        typeof(NetherAutoClimbResultSceneRefreshPatch),
        typeof(NetherAutoClimbBattleResultLifecyclePatch),
        typeof(NetherAutoClimbFloorEventSequenceLifecyclePatch),
        typeof(NetherAutoClimbCodeListInitializationLifecyclePatch),
    };

    public static void Initialize()
    {
        NetherInteropTargetCatalog.RegisterPatchTypes(PatchTypes);
        NetherBattleStartTaskCapturePatch.PreparedTarget battleStartTarget =
            NetherBattleStartTaskCapturePatch.Prepare();

        foreach (Type patchType in PatchTypes)
            Harmony.CreateAndPatchAll(patchType);
        NetherAutoClimbStartStatusLifecycleDetour.Install();
        NetherAutoClimbFloorEventSequenceLifecycleDetour.Install();
        NetherBattleStartTaskCapturePatch.Install(battleStartTarget);

        NetherAutoClimbController.LogDiagnostic(
            "patch-manager",
            new NetherAutoClimbDiagnosticField("outcome", "autonether-patches-installed")
        );
    }
}
