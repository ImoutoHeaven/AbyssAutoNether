#nullable enable

namespace AutoNether.Services;

/// <summary>
/// Version-characterized generated callbacks for the normal Abyss code offer popup.  ISIL for
/// the packaged client proves b__13_0 invokes _onCancel while b__13_2 invokes _onConfirm; keep
/// the identifiers here so tests can distinguish the two otherwise adjacent lambdas.  These are
/// popup button callbacks the plugin clicks, not sequence factories: the confirm and cancel
/// UniTask factories live on the OpenAbyssCodeSelectPopupAsync closure (which also signals
/// selectionCompleted.TrySetResult()) and are invoked directly on the live closure target.
/// </summary>
internal static class NetherCodePopupNativeBinding
{
    private const string UnitTypeName = "UniRx.Unit";
    private const string PopupTypeName =
        "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopup";
    private const string UniTaskTypeName = "Cysharp.Threading.Tasks.UniTask";

    // These are the exact managed member names in the current packaged BepInEx interop.  The
    // cpp2il source names are retained only as exact ObfuscatedNameAttribute contracts, never
    // as a fuzzy or arity-only fallback.
    public const string CancelCallback = "_SetupPopupEvent_b__13_0";
    public const string DetailCallback = "_SetupPopupEvent_b__13_3";
    public const string ConfirmCallback = "_SetupPopupEvent_b__13_2";
    public const string CancelCallbackObfuscatedName = "<SetupPopupEvent>b__13_0";
    public const string DetailCallbackObfuscatedName = "<SetupPopupEvent>b__13_3";
    public const string ConfirmCallbackObfuscatedName = "<SetupPopupEvent>b__13_2";

    // The generated closure methods embed an unstable interop suffix in their managed names.
    // They are identified only by their unique instance signature on the exact closure type
    // and invoked directly on the live closure without detouring their value-type state machines.
    public const string ConfirmTaskShape = "code-confirm-generated-sequence";
    public const string CancelTaskShape = "code-cancel-generated-sequence";

    public static NetherNativeMethodDescriptor ConfirmDescriptor(string controllerTypeName) => new(
        ConfirmCallback,
        new[] { UnitTypeName, controllerTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherNativeMethodDescriptor CancelDescriptor(string controllerTypeName) => new(
        CancelCallback,
        new[] { UnitTypeName, controllerTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding ConfirmCallbackBinding(string controllerTypeName) => new(
        ConfirmCallback,
        ConfirmCallbackObfuscatedName,
        new[] { UnitTypeName, controllerTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding CancelCallbackBinding(string controllerTypeName) => new(
        CancelCallback,
        CancelCallbackObfuscatedName,
        new[] { UnitTypeName, controllerTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding DetailCallbackBinding(string controllerTypeName) => new(
        DetailCallback,
        DetailCallbackObfuscatedName,
        new[] { "System.Int32", controllerTypeName, PopupTypeName },
        "System.Void"
    ) { IsStatic = false };

    public static NetherCodePopupInteropMethodBinding ConfirmTaskBinding { get; } = new(
        ConfirmTaskShape,
        null,
        new[] { "System.Int64" },
        UniTaskTypeName
    ) { IsStatic = false, SignatureOnly = true };

    public static NetherCodePopupInteropMethodBinding CancelTaskBinding { get; } = new(
        CancelTaskShape,
        null,
        System.Array.Empty<string>(),
        UniTaskTypeName
    ) { IsStatic = false, SignatureOnly = true };

    /// <summary>
    /// The cancel callback itself returns void because the packaged closure calls Forget.
    /// AutoNether invokes this exact closure-owned generated UniTask method directly and retains
    /// its return value; its ISIL awaits HandleAbyssCodeSelectCancelAsync (RequestNetherFixCodeAsync)
    /// and signals selectionCompleted.TrySetResult().
    /// </summary>
    public static NetherNativeMethodDescriptor CancelSequenceDescriptor { get; } = new(
        CancelTaskShape,
        System.Array.Empty<string>(),
        UniTaskTypeName
    ) { IsStatic = false };
}
