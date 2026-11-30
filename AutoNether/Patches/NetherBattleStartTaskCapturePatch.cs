#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using AutoNether.Services;
using BepInEx.Unity.IL2CPP.Hook;
using Cysharp.Threading.Tasks;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.Runtime;
using Il2CppInterop.Runtime.Startup;
using Project.Api;
using Project.Ingame.Exploration;

namespace AutoNether.Patches;

/// <summary>
/// Observes the final StartQuest task returned to the native battle-scene caller using a
/// Windows x64 native ABI detour. Harmony's Il2CppDetourMethodPatcher misboxes the inline
/// 8-byte CancellationToken parameter on 64-bit Windows, corrupting m_source and crashing
/// inside il2cpp_runtime_invoke. Because Dobby cannot safely chain two independent detours
/// on the same native MethodPointer (causing trampoline self-recursion), when another plugin
/// has already installed the native detour and published a post-observer list via AppDomain,
/// this patch attaches as a post-observer instead of double-hooking Dobby.
/// </summary>
internal static unsafe class NetherBattleStartTaskCapturePatch
{
    private const int ExpectedCancellationTokenSize = 8;
    private const int ExpectedUniTaskResultSize = 24;
    private const string PostObserverKeyPrefix =
        "DotAbyss.NativeDetour.StartQuestAsync.PostObservers.";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr StartQuestAsyncDelegate(
        IntPtr resultBuffer,
        IntPtr instancePtr,
        IntPtr cancellationTokenSourcePtr,
        IntPtr methodInfo
    );

    internal readonly struct PreparedTarget
    {
        internal PreparedTarget(IntPtr methodPointer, IntPtr uniTaskClassPtr)
        {
            MethodPointer = methodPointer;
            UniTaskClassPtr = uniTaskClassPtr;
        }

        internal IntPtr MethodPointer { get; }
        internal IntPtr UniTaskClassPtr { get; }
    }

    private static bool _installed;
    private static INativeDetour? _detour;
    private static StartQuestAsyncDelegate? _detourCallback;
    private static StartQuestAsyncDelegate? _trampoline;
    private static IntPtr _uniTaskClassPtr;

    internal static PreparedTarget Prepare()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException(
                "Battle start-task native ABI detour requires Windows x64."
            );
        }

        IntPtr ctClassPtr = Il2CppClassPointerStore<Il2CppSystem.Threading.CancellationToken>.NativeClassPtr;
        IntPtr uniTaskClassPtr = Il2CppClassPointerStore<UniTask<BattleSessionStatusResponseEntity>>.NativeClassPtr;
        uint align = 0;
        int ctSize = ctClassPtr != IntPtr.Zero
            ? IL2CPP.il2cpp_class_value_size(ctClassPtr, ref align)
            : 0;
        int uniTaskSize = uniTaskClassPtr != IntPtr.Zero
            ? IL2CPP.il2cpp_class_value_size(uniTaskClassPtr, ref align)
            : 0;
        if (ctSize != ExpectedCancellationTokenSize || uniTaskSize != ExpectedUniTaskResultSize)
        {
            throw new NotSupportedException(
                $"Unexpected StartQuestAsync native ABI sizes: CancellationToken={ctSize}, UniTask={uniTaskSize}."
            );
        }

        MethodBase target = NetherNativeBindingCatalog.ResolveRequiredMethod(
            NetherNativeBindingCatalog.BattleStartTask
        );
        FieldInfo methodInfoPtrField =
            Il2CppInteropUtils.GetIl2CppMethodInfoPointerFieldForGeneratedMethod(target)
            ?? throw new MissingFieldException(
                target.DeclaringType?.FullName,
                "NativeMethodInfoPtr_StartQuestAsync"
            );
        IntPtr methodInfoPtr = (IntPtr)(methodInfoPtrField.GetValue(null) ?? IntPtr.Zero);
        if (methodInfoPtr == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Null native MethodInfo pointer for BattleStartTask."
            );
        }

        IntPtr methodPointer = UnityVersionHandler.Wrap((Il2CppMethodInfo*)methodInfoPtr).MethodPointer;
        if (methodPointer == IntPtr.Zero)
        {
            throw new InvalidOperationException(
                "Null native MethodPointer for BattleStartTask."
            );
        }

        return new PreparedTarget(methodPointer, uniTaskClassPtr);
    }

    internal static void Install(PreparedTarget prepared)
    {
        if (_installed)
            return;

        _uniTaskClassPtr = prepared.UniTaskClassPtr;

        string observerKey =
            PostObserverKeyPrefix + prepared.MethodPointer.ToInt64().ToString("X16");
        if (
            AppDomain.CurrentDomain.GetData(observerKey)
            is List<Action<IntPtr, IntPtr>> existingObservers
        )
        {
            lock (existingObservers)
            {
                existingObservers.Add(ObserveStartQuestResult);
            }

            _installed = true;
            return;
        }

        _detourCallback = DetourStartQuestAsync;
        _detour = INativeDetour.CreateAndApply(
            prepared.MethodPointer,
            _detourCallback,
            out _trampoline
        );
        _installed = true;
    }

    private static IntPtr DetourStartQuestAsync(
        IntPtr resultBuffer,
        IntPtr instancePtr,
        IntPtr cancellationTokenSourcePtr,
        IntPtr methodInfo
    )
    {
        StartQuestAsyncDelegate? trampoline = _trampoline;
        if (trampoline == null)
            return resultBuffer;

        IntPtr returned = trampoline(
            resultBuffer,
            instancePtr,
            cancellationTokenSourcePtr,
            methodInfo
        );
        ObserveStartQuestResult(returned, instancePtr);
        return returned;
    }

    private static void ObserveStartQuestResult(IntPtr returned, IntPtr instancePtr)
    {
        if (returned == IntPtr.Zero || instancePtr == IntPtr.Zero)
            return;

        try
        {
            ExplorationQuestPreserveAPIService? instance =
                Il2CppObjectPool.Get<ExplorationQuestPreserveAPIService>(instancePtr);
            if (instance?._apiService == null)
                return;

            NetherAPIService? netherApi = instance._apiService.TryCast<NetherAPIService>();
            if (netherApi == null)
                return;

            IntPtr boxedTask = IL2CPP.il2cpp_value_box(_uniTaskClassPtr, returned);
            if (boxedTask == IntPtr.Zero)
                return;

            var task = new UniTask<BattleSessionStatusResponseEntity>(boxedTask);
            NetherRuntimeBridge.ObserveBattleStartTask(task);
            NetherAutoClimbController.LogDiagnostic(
                "runtime-lifecycle",
                new("action", "battle-task-captured"),
                new("source", "final-preserved-start-task"),
                new("interop", "optional-AbyssMod-ordering")
            );
        }
        catch (Exception ex)
        {
            Logger.Error("[F12][AutoNether] final battle task observation failed: " + ex);
        }
    }
}
