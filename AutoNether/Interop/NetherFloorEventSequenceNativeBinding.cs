#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>
/// Exact current-version task seam for an interactive floor.  Unlike
/// OnFloorClickedEventAsync, this task remains pending while the native popup is open and
/// completes only after its event sequence has settled.
/// </summary>
internal static class NetherFloorEventSequenceNativeBinding
{
    public const string ControllerTypeName =
        "Project.Nether.FloorSelection.SubViewController";

    // The native floor-click UniTaskVoid inlines ExecuteCurrentFloorEventSequenceAsync and
    // calls this state machine's MoveNext directly, bypassing the method wrapper.
    public const string StateMachineTypeName =
        "Project.Nether.FloorSelection.SubViewController+_ExecuteCurrentFloorEventSequenceAsync_d__55";

    public static NetherNativeMethodDescriptor SequenceDescriptor { get; } = new(
        "ExecuteCurrentFloorEventSequenceAsync",
        Array.Empty<string>(),
        "Cysharp.Threading.Tasks.UniTask"
    ) { IsStatic = false };

    public static NetherNativeMethodDescriptor StateMachineMoveNextDescriptor { get; } = new(
        "MoveNext",
        Array.Empty<string>(),
        "System.Void"
    ) { IsStatic = false };
}
