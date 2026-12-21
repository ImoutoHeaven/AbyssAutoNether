#nullable enable

namespace AutoNether.Services;

/// <summary>Exact packaged interop contracts for the target_type=7 code-conversion sequence.</summary>
internal static class NetherCodeTransformNativeBinding
{
    private const string UnitTypeName = "UniRx.Unit";
    private const string Il2CppActionTypeName = "Il2CppSystem.Action";
    private const string Il2CppBoolActionTypeName = "Il2CppSystem.Action<System.Boolean>";
    private const string UniTaskTypeName = "Cysharp.Threading.Tasks.UniTask";
    private const string CompletePopupTypeName =
        "Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopup";

    // The generated closure method embeds an unstable interop suffix in its managed name, so it is
    // identified only by its unique instance signature on the exact Change-list closure and
    // invoked directly on the live closure target.
    public const string TransformTaskShape = "code-transform-generated-sequence";

    public static NetherCodePopupInteropMethodBinding ConfirmCallbackBinding { get; } = new(
        "_SetupPopupEvent_b__6_1",
        "<SetupPopupEvent>b__6_1",
        new[] { UnitTypeName, Il2CppBoolActionTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding CompleteCloseCallbackBinding { get; } = new(
        "_SetupPopupEvent_b__9_0",
        "<SetupPopupEvent>b__9_0",
        new[] { UnitTypeName, CompletePopupTypeName, Il2CppActionTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding TransformTaskBinding { get; } = new(
        TransformTaskShape,
        null,
        new[] { "System.Int64" },
        UniTaskTypeName
    ) { IsStatic = false, SignatureOnly = true };
}
