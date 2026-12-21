#nullable enable

namespace AutoNether.Services;

/// <summary>
/// Exact public packaged-client binding for the API-datastore no-Start refresh chain
/// (<c>RequestNetherAsync → NetherDataStore.Apply → UpdateNetherDataSyncTime</c>).
/// </summary>
internal static class NetherReadOnlyReconcileNativeBinding
{
    public const string DataStoreTypeName = "Project.Api.NetherApiDataStore";

    public static NetherNativeMethodDescriptor SyncDescriptor { get; } = new(
        "RequestNetherAsync",
        new[]
        {
            "Project.Master.NetherType",
            "Il2CppSystem.Threading.CancellationToken",
        },
        "Cysharp.Threading.Tasks.UniTask<Project.Api.NetherResponseEntity>"
    ) { IsStatic = true };
}
