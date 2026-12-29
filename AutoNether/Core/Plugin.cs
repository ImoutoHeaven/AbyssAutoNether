using System;
using System.Linq;
using AutoNether.Patches;
using AutoNether.Services;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace AutoNether;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInDependency("AbyssMod", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BasePlugin
{
    private bool _initialized;

    public const string PluginGuid = "Abyss.AutoNether";
    public const string PluginName = "Abyss AutoNether";
    public const string PluginVersion = "0.1.0";

    public static ConfigFile ConfigFile { get; private set; } = null!;
    public static new ManualLogSource Log { get; private set; } = null!;
    public static MonoBehaviour Instance { get; private set; } = null!;

    public override void Load()
    {
        Log = base.Log;
        Logger.Bind(Log);

        NetherInteropTargetCatalog.RegisterPatchTypes(PatchManager.PatchTypes);
        NetherNativeCompatibilityReport compatibility =
            NetherNativeCompatibilityPreflight.Validate(AppDomain.CurrentDomain.GetAssemblies());
        if (!compatibility.IsCompatible)
        {
            foreach (string failure in compatibility.Failures)
                Log.LogError("[AutoNether precheck] " + failure);
            NetherInteropTargetCatalog.RegisterPatchTypes(Array.Empty<Type>());
            Logger.Unbind(Log);
            throw new InvalidOperationException(
                $"AutoNether native compatibility precheck failed: "
                + string.Join(" | ", compatibility.Failures)
            );
        }
        foreach (string item in compatibility.SelfHealed)
            Log.LogWarning("[AutoNether precheck][self-healed] " + item);
        foreach (string warning in compatibility.Warnings)
            Log.LogWarning("[AutoNether precheck][warning] " + warning);
        Log.LogInfo(
            $"AutoNether native compatibility precheck passed: "
            + $"methods={compatibility.CheckedMethodCount}, "
            + $"generated={compatibility.CheckedGeneratedMethodCount}, "
            + $"members={compatibility.CheckedMemberCount}, "
            + $"compiled={compatibility.CheckedCompiledReferenceCount}, "
            + $"selfHealed={compatibility.SelfHealed.Count}, "
            + $"warnings={compatibility.Warnings.Count}."
        );

        NetherAutoClimbController.WireRuntimeSeams();
        NetherRuntimeSeams.ConfigPathProvider = static () => Paths.ConfigPath;
        ConfigFile = base.Config;
        AutoNether.Config.Initialize();
        Instance = AddComponent<Hotkey>();
        PatchManager.Initialize();
        // Register the native MasterDataStore semantic provider by default; tests may override
        // it via NetherAutoClimbController.RegisterTypedSemanticProviderFactory.
        NetherAutoClimbController.Initialize(
            typedSemanticProviderFactory: NetherMasterDataSemanticProvider.CreateScope
        );
        _initialized = true;

        Log.LogInfo($"{PluginName} {PluginVersion} loaded; F12 controls Nether auto-climb.");
        bool abyssModDetected = AppDomain.CurrentDomain
            .GetAssemblies()
            .Any(assembly => string.Equals(
                assembly.GetName().Name,
                "AbyssMod",
                StringComparison.Ordinal
            ));
        NetherAutoClimbController.LogDiagnostic(
            "build",
            new("pluginGuid", PluginGuid),
            new("version", PluginVersion),
            new("profile", "standalone-autonether"),
            new("abyssModDetected", abyssModDetected.ToString()),
            new("interop", "final-task-capture")
        );
    }

    public override bool Unload()
    {
        if (_initialized)
            NetherAutoClimbController.OnPluginUnload();
        Logger.Unbind(Log);
        return base.Unload();
    }
}
