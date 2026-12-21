#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherCodeTransformTaskInvokerTests
{
    [Fact]
    public void Invoke_calls_exact_transform_task_once_with_live_closure_state()
    {
        FakeUtility.Reset();
        var netherModel = new FakeNetherModel();
        var resultModel = new FakeEventResultModel();
        var token = new FakeCancellationToken(73);
        var controller = new FakeListController();
        var closure = new FakeUtility.DisplayClosure(controller, netherModel, resultModel, false, token);
        controller.Bind(closure.OnClickChange);

        bool invoked = NetherCodeTransformTaskInvoker.TryInvoke(
            controller,
            typeof(FakeUtility),
            30012,
            Binding(),
            out object? task,
            out string error
        );

        Assert.True(invoked, error);
        Assert.Same(FakeUtility.ReturnedTask, task);
        Assert.Equal(1, FakeUtility.CallCount);
        Assert.Same(closure, FakeUtility.InvokedClosure);
        Assert.Equal(30012, FakeUtility.BeforeCodeId);
    }

    [Fact]
    public void Invoke_fails_before_native_call_when_closure_controller_mismatches_or_action_is_null()
    {
        FakeUtility.Reset();
        var uninitialized = new FakeListController();

        Assert.False(NetherCodeTransformTaskInvoker.TryInvoke(
            uninitialized,
            typeof(FakeUtility),
            30012,
            Binding(),
            out object? nullActionTask,
            out string nullActionError
        ));
        Assert.Null(nullActionTask);
        Assert.Equal(0, FakeUtility.CallCount);
        Assert.Contains("null-change-action", nullActionError, StringComparison.Ordinal);

        var otherController = new FakeListController();
        var closure = new FakeUtility.DisplayClosure(
            otherController,
            new FakeNetherModel(),
            new FakeEventResultModel(),
            false,
            new FakeCancellationToken(11)
        );
        var activeController = new FakeListController();
        activeController.Bind(closure.OnClickChange);

        Assert.False(NetherCodeTransformTaskInvoker.TryInvoke(
            activeController,
            typeof(FakeUtility),
            30012,
            Binding(),
            out object? mismatchTask,
            out string mismatchError
        ));
        Assert.Null(mismatchTask);
        Assert.Equal(0, FakeUtility.CallCount);
        Assert.Contains("closure-controller-mismatch", mismatchError, StringComparison.Ordinal);
    }

    [Fact]
    public void Packaged_project_assembly_resolves_transform_task_and_closure_members_uniquely()
    {
        if (!Directory.Exists("/game/BepInEx/interop"))
            return;

        using var packaged = PackagedProjectAssembly.Load();
        Type controllerType = packaged.RequireType(NetherNativeBindingCatalog.CodeListControllerType);
        Type utilityType = packaged.RequireType(NetherNativeBindingCatalog.NetherUtilityType);

        bool resolved = NetherCodeTransformTaskInvoker.TryResolve(
            controllerType,
            utilityType,
            NetherCodeTransformNativeBinding.TransformTaskBinding,
            out string error,
            out NetherCodeTransformClosureBinding? binding
        );

        Assert.True(resolved, error);
        Assert.NotNull(binding);
        Assert.False(binding!.TaskMethod.IsStatic);
        Assert.Equal(binding.ClosureType, binding.TaskMethod.DeclaringType);
        Assert.Equal("Cysharp.Threading.Tasks.UniTask", binding.TaskMethod.ReturnType.FullName);
        Assert.Equal(new[] { "System.Int64" }, binding.TaskMethod.GetParameters().Select(p => p.ParameterType.FullName).ToArray());
        Assert.Equal("_onChangeButtonClicked", binding.ActionMember.Name);
        Assert.Equal("Target", binding.DelegateTargetProperty.Name);
        Assert.Equal("Il2CppSystem.Object", binding.ClosureType.BaseType?.FullName);
        Assert.Equal("controller", binding.ClosureControllerMember.Name);
        Assert.Equal("netherModel", binding.NetherModelMember.Name);
        Assert.Equal("resultModel", binding.ResultModelMember.Name);
        Assert.Equal("ct", binding.CancellationTokenMember.Name);
    }

    private static NetherCodePopupInteropMethodBinding Binding() => new(
        "transform-shape",
        null,
        new[] { "System.Int64" },
        typeof(FakeUniTask).FullName!
    ) { IsStatic = false, SignatureOnly = true };

    private sealed class FakeListController
    {
        private Action<long>? _onChangeButtonClicked;

        public void Bind(Action<long> callback) => _onChangeButtonClicked = callback;
    }

    private sealed class FakeNetherModel;

    private sealed class FakeEventResultModel;

    private readonly record struct FakeCancellationToken(int Value);

    private sealed class FakeUniTask;

    private static class FakeUtility
    {
        public sealed class DisplayClosure
        {
            public FakeListController controller { get; }
            public FakeNetherModel netherModel { get; }
            public FakeEventResultModel resultModel { get; }
            public bool isCompleted { get; }
            public FakeCancellationToken ct { get; }

            public DisplayClosure(
                FakeListController controller,
                FakeNetherModel netherModel,
                FakeEventResultModel resultModel,
                bool isCompleted,
                FakeCancellationToken ct
            )
            {
                this.controller = controller;
                this.netherModel = netherModel;
                this.resultModel = resultModel;
                this.isCompleted = isCompleted;
                this.ct = ct;
            }

            public void OnClickChange(long beforeCodeId)
            {
            }

            public FakeUniTask TransformAsync(long beforeMNetherCodeId)
            {
                CallCount++;
                InvokedClosure = this;
                BeforeCodeId = beforeMNetherCodeId;
                return ReturnedTask;
            }
        }

        public static readonly FakeUniTask ReturnedTask = new();
        public static int CallCount { get; private set; }
        public static DisplayClosure? InvokedClosure { get; private set; }
        public static long BeforeCodeId { get; private set; }

        public static void Reset()
        {
            CallCount = 0;
            InvokedClosure = null;
            BeforeCodeId = 0;
        }
    }

    private sealed class PackagedProjectAssembly : IDisposable
    {
        private readonly AssemblyLoadContext _context;

        private PackagedProjectAssembly(AssemblyLoadContext context) => _context = context;

        public Assembly Assembly => _context.Assemblies.Single(assembly => assembly.GetName().Name == "Project");

        public Type RequireType(string name) => Assembly.GetType(name, throwOnError: true)!;

        public static PackagedProjectAssembly Load()
        {
            const string interopDirectory = "/game/BepInEx/interop";
            const string coreDirectory = "/game/BepInEx/core";

            var context = new AssemblyLoadContext("transform-invoker", isCollectible: true);
            context.Resolving += (_, name) =>
            {
                string candidate = Path.Combine(interopDirectory, name.Name + ".dll");
                if (File.Exists(candidate))
                    return context.LoadFromAssemblyPath(candidate);
                candidate = Path.Combine(coreDirectory, name.Name + ".dll");
                return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
            };
            context.LoadFromAssemblyPath(Path.Combine(interopDirectory, "Project.dll"));
            return new PackagedProjectAssembly(context);
        }

        public void Dispose() => _context.Unload();
    }
}
