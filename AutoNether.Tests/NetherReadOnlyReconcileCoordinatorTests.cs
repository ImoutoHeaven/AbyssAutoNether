using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherReadOnlyReconcileCoordinatorTests
{
    [Fact]
    public void Not_played_uses_the_get_only_flow_and_never_a_start_or_mutation_path()
    {
        var driver = new FakeReadOnlyDriver(
            begin: NetherNativeActionResult.Started("native-nether-sync"),
            polls: new[] { NetherNativeActionResult.Completed("native-nether-sync-complete") },
            appliedSnapshot: Snapshot(NetherSessionStatus.NotPlayed)
        );
        var coordinator = new NetherReadOnlyReconcileCoordinator(driver);

        Assert.Equal(NetherReadOnlyReconcileStepKind.Pending, coordinator.Pump().Kind);
        NetherReadOnlyReconcileStep terminal = coordinator.Pump();

        Assert.Equal(NetherReadOnlyReconcileStepKind.Applied, terminal.Kind);
        Assert.Equal(NetherSessionStatus.NotPlayed, terminal.Snapshot!.Status);
        Assert.Equal(1, driver.GetOnlyBeginCalls);
        Assert.Equal(1, driver.GetOnlyPollCalls);
        Assert.Equal(0, driver.StartOrMutationCalls);
    }

    [Fact]
    public void Active_get_only_refresh_waits_for_native_terminal_before_exposing_the_applied_snapshot()
    {
        NetherSnapshot applied = Snapshot(NetherSessionStatus.Play, mapId: 8, floorId: 44);
        var driver = new FakeReadOnlyDriver(
            begin: NetherNativeActionResult.Started("native-nether-sync"),
            polls: new[]
            {
                NetherNativeActionResult.Started("awaiting-native-nether-sync"),
                NetherNativeActionResult.Completed("native-nether-sync-complete"),
            },
            appliedSnapshot: applied
        );
        var coordinator = new NetherReadOnlyReconcileCoordinator(driver);

        Assert.Equal(NetherReadOnlyReconcileStepKind.Pending, coordinator.Pump().Kind);
        Assert.Equal(NetherReadOnlyReconcileStepKind.Pending, coordinator.Pump().Kind);
        Assert.Equal(0, driver.AppliedSnapshotReads);

        NetherReadOnlyReconcileStep terminal = coordinator.Pump();

        Assert.Equal(NetherReadOnlyReconcileStepKind.Applied, terminal.Kind);
        Assert.Equal(8, terminal.Snapshot!.MapId);
        Assert.Equal(44, terminal.Snapshot.CurrentFloorId);
        Assert.Equal(1, driver.GetOnlyBeginCalls);
        Assert.Equal(2, driver.GetOnlyPollCalls);
        Assert.Equal(1, driver.AppliedSnapshotReads);
    }

    [Fact]
    public void Missing_live_store_is_binding_unavailable_without_a_native_request()
    {
        var driver = new FakeReadOnlyDriver(
            begin: NetherNativeActionResult.BindingUnavailable("missing-live-nether-data-store"),
            polls: Array.Empty<NetherNativeActionResult>(),
            appliedSnapshot: Snapshot(NetherSessionStatus.Play)
        );
        var coordinator = new NetherReadOnlyReconcileCoordinator(driver);

        NetherReadOnlyReconcileStep result = coordinator.Pump();

        Assert.Equal(NetherReadOnlyReconcileStepKind.BindingUnavailable, result.Kind);
        Assert.Equal(1, driver.GetOnlyBeginCalls);
        Assert.Equal(0, driver.GetOnlyPollCalls);
        Assert.Equal(0, driver.StartOrMutationCalls);
    }

    [Fact]
    public void Native_binding_is_the_public_store_sync_unitask_and_not_a_start_signature()
    {
        NetherNativeMethodDescriptor descriptor = NetherReadOnlyReconcileNativeBinding.SyncDescriptor;

        Assert.Equal("Project.Api.NetherApiDataStore", NetherReadOnlyReconcileNativeBinding.DataStoreTypeName);
        Assert.Equal("RequestNetherAsync", descriptor.Name);
        Assert.True(descriptor.IsStatic);
        Assert.Equal(
            "Cysharp.Threading.Tasks.UniTask<Project.Api.NetherResponseEntity>",
            descriptor.ReturnTypeName
        );
        Assert.Equal(
            new[] { "Project.Master.NetherType", "Il2CppSystem.Threading.CancellationToken" },
            descriptor.ParameterTypeNames
        );
    }

    [Fact]
    public void Runtime_bridge_polls_read_only_refresh_task_independently_of_result_scene_and_resets_stale_result_on_authoritative_floor_replacement()
    {
        string repoRoot = FindRepositoryRoot();
        string bridge = File.ReadAllText(Path.Combine(repoRoot, "AutoNether", "Services", "NetherRuntimeBridge.cs"));

        int beginStart = bridge.IndexOf("public NetherNativeActionResult BeginGetOnlyRefresh()", StringComparison.Ordinal);
        int pollStart = bridge.IndexOf("public NetherNativeActionResult PollGetOnlyRefresh()", beginStart, StringComparison.Ordinal);
        int captureStart = bridge.IndexOf("public NetherReadOnlySnapshotResult TryCaptureAppliedSnapshot()", pollStart, StringComparison.Ordinal);
        Assert.True(beginStart >= 0 && pollStart > beginStart && captureStart > pollStart);

        string beginBody = bridge.Substring(beginStart, pollStart - beginStart);
        string pollBody = bridge.Substring(pollStart, captureStart - pollStart);

        Assert.Contains("_readOnlyRefreshTask = null;", beginBody, StringComparison.Ordinal);
        Assert.Contains("registerNativeActionTask: false", beginBody, StringComparison.Ordinal);
        Assert.Contains("observeTask: RegisterReadOnlyRefreshTask", beginBody, StringComparison.Ordinal);
        Assert.Contains("PollResultTask(_readOnlyRefreshTask)", pollBody, StringComparison.Ordinal);
        Assert.DoesNotContain("PollNativeFlow()", pollBody, StringComparison.Ordinal);

        int replaceStart = bridge.IndexOf("replaced = !ReferenceEquals(_floorSelectionController, controller);", StringComparison.Ordinal);
        int replaceEnd = bridge.IndexOf("_floorSelectionController = controller;", replaceStart, StringComparison.Ordinal);
        Assert.True(replaceStart >= 0 && replaceEnd > replaceStart);
        string replaceBody = bridge.Substring(replaceStart, replaceEnd - replaceStart);
        Assert.Contains("if (authoritativeSceneRegistration)", replaceBody, StringComparison.Ordinal);
        Assert.Contains("_resultScene.Reset();", replaceBody, StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? current = new DirectoryInfo(AppContext.BaseDirectory);
             current != null;
             current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "AutoNether.sln")))
                return current.FullName;
        }
        throw new InvalidOperationException("Unable to locate repository root from " + AppContext.BaseDirectory);
    }

    private static NetherSnapshot Snapshot(NetherSessionStatus status, long mapId = 2, long floorId = 10) => new()
    {
        Status = status,
        NetherId = 1,
        MapId = mapId,
        CurrentFloorId = floorId,
        FloorLevel = 10,
        FloorIndex = 0,
        ErosionPoint = 20,
        TicketCount = 3,
        TreasureKeyCount = 1,
        NetherGold = 100,
        CodeReloadCount = 2,
        LockReward = 1,
        CharacterHpHash = "1:1000:1",
        CodeHash = "30024:5:1",
        MapHash = "map-a",
    };

    private sealed class FakeReadOnlyDriver : INetherReadOnlyReconcileDriver
    {
        private readonly Queue<NetherNativeActionResult> _polls;
        private readonly NetherNativeActionResult _begin;
        private readonly NetherSnapshot _appliedSnapshot;

        public FakeReadOnlyDriver(
            NetherNativeActionResult begin,
            IEnumerable<NetherNativeActionResult> polls,
            NetherSnapshot appliedSnapshot
        )
        {
            _begin = begin;
            _polls = new Queue<NetherNativeActionResult>(polls);
            _appliedSnapshot = appliedSnapshot;
        }

        public int GetOnlyBeginCalls { get; private set; }
        public int GetOnlyPollCalls { get; private set; }
        public int AppliedSnapshotReads { get; private set; }
        public int StartOrMutationCalls { get; private set; }

        public NetherNativeActionResult BeginGetOnlyRefresh()
        {
            GetOnlyBeginCalls++;
            return _begin;
        }

        public NetherNativeActionResult PollGetOnlyRefresh()
        {
            GetOnlyPollCalls++;
            return _polls.Dequeue();
        }

        public NetherReadOnlySnapshotResult TryCaptureAppliedSnapshot()
        {
            AppliedSnapshotReads++;
            return NetherReadOnlySnapshotResult.Success(_appliedSnapshot);
        }
    }
}
