#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace AutoNether.Services;

internal enum NetherEnumContractMode
{
    ExactSet,
    SubsetAuditAdditive,
    SubsetQuiet,
}

internal sealed record NetherNativeCompatibilityReport(
    int CheckedMethodCount,
    int CheckedGeneratedMethodCount,
    int CheckedMemberCount,
    int CheckedCompiledReferenceCount,
    IReadOnlyList<string> Failures
)
{
    public IReadOnlyList<string> SelfHealed { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public bool IsCompatible => Failures.Count == 0;
}

internal sealed record NetherGeneratedInteropContract(
    string TypeName,
    NetherCodePopupInteropMethodBinding Method
);

/// <summary>
/// Versioned method and member contracts required by AutoNether's native adapters.
/// </summary>
internal static class NetherNativeBindingCatalog
{
    private const string UniTask = "Cysharp.Threading.Tasks.UniTask";
    private const string NetherModel = "Project.Nether.FloorSelection.NetherModel";
    private const string FloorModel = "Project.Nether.FloorSelection.NetherFloorModel";
    private const string PartyModel = "Project.Nether.NetherPartyModel";
    private const string PartyCharacter = "Project.Nether.NetherPartyCharacterModel";
    private const string ReferenceArray = "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray";
    private const string StructArray = "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray";
    private const BindingFlags InstanceFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticFlags =
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public const string FloorControllerType = "Project.Nether.FloorSelection.SubViewController";
    public const string EventControllerType =
        "Project.Nether.NetherEventPopup.NetherEventPopupController";
    public const string EventPopupType = "Project.Nether.NetherEventPopup.NetherEventPopup";
    public const string RecoveryControllerType =
        "Project.Nether.NetherRecoverPopup.NetherRecoverPopupController";
    public const string RecoveryPopupType = "Project.Nether.NetherRecoverPopup.NetherRecoverPopup";
    public const string TreasureControllerType =
        "Project.Nether.NetherTreasurePopup.NetherTreasurePopupController";
    public const string TreasurePopupType =
        "Project.Nether.NetherTreasurePopup.NetherTreasurePopup";
    public const string ShopControllerType =
        "Project.Nether.NetherShopPopup.NetherShopPopupController";
    public const string ShopPopupType = "Project.Nether.NetherShopPopup.NetherShopPopup";
    public const string CodeSelectControllerType =
        "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupController";
    public const string CodeSelectPopupType =
        "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopup";
    public const string CodeListControllerType =
        "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupController";
    public const string ReturnControllerType =
        "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnItemSelectionPopupController";
    public const string ReturnPopupType =
        "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnItemSelectionPopup";
    public const string ReturnScrollControllerType =
        "Project.Nether.NetherReturnItemSelectionPopup.NetherReturnableItemScrollViewController";
    public const string NetherUtilityType = "Project.Nether.NetherUtility";
    public const string AbyssCodeLevelUpControllerType =
        "Project.Nether.AbyssCodeLevelUpPopup.AbyssCodeLevelUpPopupController";
    public const string ErosionCautionControllerType =
        "Project.Nether.NetherErosionCautionPopupController";
    public const string AbilityScopeEnemySideType =
        "Project.Ingame.AbilityScope.AbilityScopeEnemySide";

    public static NetherInteropPatchBinding BattleStartTask { get; } = Instance(
        "Project.Ingame.Exploration.ExplorationQuestPreserveAPIService",
        "Project_Ingame_Exploration_IExplorationQuestAPIService_StartQuestAsync",
        new[] { "Il2CppSystem.Threading.CancellationToken" },
        "Cysharp.Threading.Tasks.UniTask<Project.Api.BattleSessionStatusResponseEntity>"
    );

    public static NetherInteropPatchBinding BattleTerminal { get; } = Static(
        "Project.BattleResult.BattleResultUtility",
        "CreateBattleResultModel",
        new[]
        {
            "Project.Ingame.BattleResultType",
            "Absf.ISceneTransitionParam",
            "Project.BattleResult.Top.BattleClearRecordBase",
            "Project.Api.IFinishQuestResponseEntity",
            "System.Int32",
            "Il2CppSystem.Threading.CancellationToken",
        },
        "Project.BattleResult.IBattleResultModel"
    );

    public static NetherInteropPatchBinding ResultTask { get; } = Instance(
        "Project.NetherTop.Result.SubViewController",
        "CreateNetherResultModelAsync",
        new[]
        {
            "System.Boolean",
            "Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Project.NetherTop.Result.NetherResultPartyCharacterModel>",
        },
        UniTask
    );

    public static NetherInteropPatchBinding ResultSceneRefreshTask { get; } = Instance(
        "Project.NetherTop.Result.SubScene",
        "OnRefreshAsync",
        new[]
        {
            "Project.ISubService",
            "Project.SubSceneParamBase",
            "Il2CppSystem.Threading.CancellationToken",
        },
        UniTask
    );

    public static NetherInteropPatchBinding BattleResultViewInitialization { get; } = Instance(
        NetherBattleResultNextNativeBinding.ControllerTypeName,
        NetherBattleResultNextNativeBinding.InitializeViewDescriptor
    );

    public static NetherInteropPatchBinding FloorEventSequence { get; } = Instance(
        NetherFloorEventSequenceNativeBinding.ControllerTypeName,
        NetherFloorEventSequenceNativeBinding.SequenceDescriptor
    );

    public static NetherInteropPatchBinding FloorEventSequenceStateMachineMoveNext { get; } = Instance(
        NetherFloorEventSequenceNativeBinding.StateMachineTypeName,
        NetherFloorEventSequenceNativeBinding.StateMachineMoveNextDescriptor
    ) with { AllowStateMachineAnchorSelfHeal = true };

    public static NetherInteropPatchBinding StartRun { get; } = Static(
        NetherUtilityType,
        "TransitionNetherFloorSelectionSceneFromPartyAsync",
        new[]
        {
            "Project.Master.NetherType",
            "System.Int32",
            "System.Int32",
            "System.Int32",
            "System.Int32",
            "Il2CppSystem.Threading.CancellationToken",
        },
        UniTask
    );

    public static NetherInteropPatchBinding CodeMaxLevel { get; } = Static(
        NetherUtilityType,
        "GetNetherCodeMaxLevel",
        new[] { "System.Int64" },
        "System.Int32"
    );

    public static NetherInteropPatchBinding ReadOnlySync { get; } = Static(
        NetherReadOnlyReconcileNativeBinding.DataStoreTypeName,
        NetherReadOnlyReconcileNativeBinding.SyncDescriptor
    );

    public static NetherInteropPatchBinding FloorClick { get; } = Instance(
        FloorControllerType,
        "OnFloorClickedEventAsync",
        new[] { "System.Int32", "System.Int32" },
        UniTask
    );

    public static NetherCodePopupInteropMethodBinding EventSelectCallback { get; } = new(
        "_SetupPopupEvent_b__20_4",
        "<SetupPopupEvent>b__20_4",
        new[] { "UniRx.Unit", EventPopupType, "System.Int32" },
        "System.Void"
    ) { IsStatic = false, AllowAnchorSelfHeal = true };
    public static NetherInteropPatchBinding EventExecute { get; } = Instance(
        EventControllerType,
        "ExecuteEvent",
        new[] { EventPopupType },
        "System.Void"
    );
    public static NetherInteropPatchBinding RecoverySelect { get; } = Instance(
        RecoveryControllerType,
        "OnPanelSelected",
        new[] { RecoveryPopupType, "System.Int32" },
        "System.Void"
    );
    public static NetherInteropPatchBinding RecoveryExecute { get; } = Instance(
        RecoveryControllerType,
        "ExecuteEvent",
        new[] { RecoveryPopupType },
        "System.Void"
    );
    public static NetherInteropPatchBinding TreasureSelect { get; } = Instance(
        TreasureControllerType,
        "OnPanelSelected",
        new[] { TreasurePopupType, "System.Int32" },
        "System.Void"
    );
    public static NetherInteropPatchBinding TreasureConfirm { get; } = Instance(
        TreasureControllerType,
        "OnConfirmAsync",
        new[] { TreasurePopupType },
        UniTask
    );

    public static NetherInteropPatchBinding ShopPurchase { get; } = Instance(
        ShopControllerType,
        "OnPurchaseContentAsync",
        new[] { ShopPopupType, "System.Int32" },
        UniTask
    );

    public static NetherInteropPatchBinding ReturnSelect { get; } = Instance(
        ReturnScrollControllerType,
        "OnThumbnailClicked",
        new[] { "System.Int32" },
        "System.Void"
    );
    public static NetherInteropPatchBinding ReturnConfirm { get; } = Instance(
        ReturnControllerType,
        "OnConfirmAsync",
        new[] { ReturnPopupType },
        UniTask
    );

    public static NetherInteropPatchBinding TreasureSkip { get; } = Instance(
        TreasurePopupType,
        "SkipOpenTreasureAnimationAsync",
        new[] { "Il2CppSystem.Threading.CancellationToken" },
        UniTask
    );
    public static NetherInteropPatchBinding AnimatorIsState { get; } = Static(
        "Project.AnimatorExtensions",
        "IsState",
        new[] { "UnityEngine.Animator", "System.Int32", "System.Int32" },
        "System.Boolean"
    );
    public const string SkipPopupType = "Project.NetherSkipPopup.NetherSkipPopup";
    public const string AnimatorType = "UnityEngine.Animator";
    public const string AnimatorStateInfoType = "UnityEngine.AnimatorStateInfo";
    public const string AnimatorNormalizedTimeMember = "normalizedTime";
    public const string PopupIsClosingMember = "IsClosing";
    public const string PopupAnimatorMember = "_animator";
    public const string PopupOpenAnimationMember = "_popupOpenAnimation";
    public const string PopupOpenAnimationHashMember = "Hash";
    public const string ComponentGameObjectMember = "gameObject";
    public const string GameObjectActiveInHierarchyMember = "activeInHierarchy";
    public static NetherInteropPatchBinding AnimatorIsInTransition { get; } = Instance(
        AnimatorType,
        "IsInTransition",
        new[] { "System.Int32" },
        "System.Boolean"
    );
    public static NetherInteropPatchBinding AnimatorGetCurrentStateInfo { get; } = Instance(
        AnimatorType,
        "GetCurrentAnimatorStateInfo",
        new[] { "System.Int32" },
        AnimatorStateInfoType
    );
    public static NetherInteropPatchBinding AppButtonSubmit { get; } = Instance(
        "Project.AppButton",
        "OnSubmit",
        new[] { "UnityEngine.EventSystems.BaseEventData" },
        "System.Void"
    );
    public static NetherInteropPatchBinding TabGroupUpdate { get; } = Instance(
        "Project.Outgame.UIParts.TabGroupView",
        "UpdateTabState",
        new[] { "System.Int32" },
        "System.Void"
    );

    public static NetherInteropPatchBinding BattleSettingsGetAuto { get; } = Instance(
        "Project.Ingame.IIngameUserSettings",
        "get_IsAuto",
        Array.Empty<string>(),
        "System.Boolean"
    );
    public static NetherInteropPatchBinding BattleSettingsSetAuto { get; } = Instance(
        "Project.Ingame.IIngameUserSettings",
        "set_IsAuto",
        new[] { "System.Boolean" },
        "System.Void"
    );
    public static NetherInteropPatchBinding BattleSettingsGetSpeed { get; } = Instance(
        "Project.Ingame.IIngameUserSettings",
        "get_Speed",
        Array.Empty<string>(),
        "Project.GameSpeedType"
    );
    public static NetherInteropPatchBinding BattleSettingsSetSpeed { get; } = Instance(
        "Project.Ingame.IIngameUserSettings",
        "set_Speed",
        new[] { "Project.GameSpeedType" },
        "System.Void"
    );

    public static NetherInteropPatchBinding CodeListThumbnail { get; } = Instance(
        CodeListControllerType,
        "OnClickThumbnail",
        new[] { "System.Int32" },
        "System.Void"
    );
    public static NetherInteropPatchBinding CodeListReplace { get; } = Instance(
        CodeListControllerType,
        "OnClickReplace",
        Array.Empty<string>(),
        "System.Void"
    );
    public static NetherInteropPatchBinding CodeReroll { get; } = Instance(
        CodeSelectControllerType,
        "RerollAsync",
        new[] { CodeSelectPopupType },
        UniTask
    );

    // Standard IL2CPP delegate contracts are not game-version bindings, but keeping their
    // descriptors here prevents the runtime bridge from creating uncataloged reflection calls.
    public static NetherNativeMethodDescriptor NoArgumentDelegateInvoke { get; } = new(
        "Invoke",
        Array.Empty<string>(),
        "System.Void"
    ) { IsStatic = false };
    public static NetherNativeMethodDescriptor BooleanDelegateInvoke { get; } = new(
        "Invoke",
        new[] { "System.Boolean" },
        "System.Void"
    ) { IsStatic = false };

    public static IReadOnlyList<NetherInteropPatchBinding> RequiredMethods { get; } =
        NetherLifecycleInteropBindings.All
            .Concat(new[]
            {
                NetherLifecycleInteropBindings.StartStatusTask,
                NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext,
                NetherLifecycleInteropBindings.CodeListInitializationTask,
                NetherLifecycleInteropBindings.CodeListCanSelectAsReplaceRemoveTarget,
                NetherLifecycleInteropBindings.EventContinueGambleRound,
                NetherLifecycleInteropBindings.GetAvailablePlayCount,
                BattleStartTask,
                BattleTerminal,
                ResultTask,
                ResultSceneRefreshTask,
                BattleResultViewInitialization,
                FloorEventSequence,
                FloorEventSequenceStateMachineMoveNext,
                StartRun,
                CodeMaxLevel,
                ReadOnlySync,
                FloorClick,
                EventExecute,
                RecoverySelect,
                RecoveryExecute,
                TreasureSelect,
                TreasureConfirm,
                ShopPurchase,
                ReturnSelect,
                ReturnConfirm,
                TreasureSkip,
                AnimatorIsState,
                AnimatorIsInTransition,
                AnimatorGetCurrentStateInfo,
                AppButtonSubmit,
                TabGroupUpdate,
                BattleSettingsGetAuto,
                BattleSettingsSetAuto,
                BattleSettingsGetSpeed,
                BattleSettingsSetSpeed,
                CodeListThumbnail,
                CodeListReplace,
                CodeReroll,
            })
            .GroupBy(BindingIdentity, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();

    public static IReadOnlyList<NetherGeneratedInteropContract> RequiredGeneratedMethods { get; } =
        new[]
        {
            Generated(ShopControllerType, NetherLifecycleInteropBindings.ShopCloseCallback),
            Generated(EventControllerType, EventSelectCallback),
            Generated(
                "Project.Nether.NetherShopConfirmPopup.NetherShopConfirmPopupController",
                NetherLifecycleInteropBindings.ShopPurchaseConfirmCallback
            ),
            Generated(
                "Project.Nether.NetherFloorEventHintBox.NetherFloorEventHintBoxPopupController",
                NetherLifecycleInteropBindings.FloorEventHintDismissCallback
            ),
            Generated(
                "Project.Nether.ErosionPointNotificationPopupController",
                NetherLifecycleInteropBindings.ErosionPointNotificationConfirmCallback
            ),
            Generated(
                AbyssCodeLevelUpControllerType,
                NetherLifecycleInteropBindings.AbyssCodeLevelUpConfirmCallback
            ),
            Generated(
                ErosionCautionControllerType,
                NetherLifecycleInteropBindings.ErosionCautionCancelCallback
            ),
            Generated(
                NetherBattleResultNextNativeBinding.ControllerTypeName,
                NetherBattleResultNextNativeBinding.NextCallbackInterop
            ),
            Generated(
                CodeSelectControllerType,
                NetherCodePopupNativeBinding.ConfirmCallbackBinding(CodeSelectControllerType)
            ),
            Generated(
                CodeSelectControllerType,
                NetherCodePopupNativeBinding.CancelCallbackBinding(CodeSelectControllerType)
            ),
            Generated(
                CodeSelectControllerType,
                NetherCodePopupNativeBinding.DetailCallbackBinding(CodeSelectControllerType)
            ),
            Generated(
                "Project.Nether.AbyssCodeChangePopup.AbyssCodeChangePopupController",
                NetherCodeTransformNativeBinding.ConfirmCallbackBinding
            ),
            Generated(
                "Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopupController",
                NetherCodeTransformNativeBinding.CompleteCloseCallbackBinding
            ),
            Generated(
                "Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopupController",
                NetherCheckpointContinueNativeBinding.ContinueCallbackInterop
            ),
            Generated(
                "Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopupController",
                NetherCheckpointContinueNativeBinding.FinishCallbackInterop
            ),
            Generated(
                NetherCheckpointContinueNativeBinding.ReturnConfirmControllerTypeName,
                NetherCheckpointContinueNativeBinding.ReturnConfirmOkCallbackInterop
            ),
            Generated(
                NetherCheckpointContinueNativeBinding.SkipControllerTypeName,
                NetherCheckpointContinueNativeBinding.SkipDeclineCallbackInterop
            ),
            Generated(
                "Project.Nether.NetherBoostConfirmPopup.NetherBoostConfirmPopupController",
                NetherCheckpointContinueNativeBinding.BoostSetCountInterop
            ),
            Generated(
                "Project.Nether.NetherBoostConfirmPopup.NetherBoostConfirmPopupController",
                NetherCheckpointContinueNativeBinding.BoostConfirmInterop
            ),
        };

    public static IReadOnlyList<(string TypeName, string Path, string ValueType)> RequiredMembers { get; } =
        new[]
        {
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__4__this", FloorControllerType),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__t__builder", "Cysharp.Threading.Tasks.CompilerServices.AsyncUniTaskMethodBuilder"),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__t__builder.Task", UniTask),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__1__state", "System.Int32"),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__t__builder.runnerPromise", "Cysharp.Threading.Tasks.CompilerServices.IStateMachineRunnerPromise"),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__t__builder.ex", "Il2CppSystem.Exception"),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__t__builder.Task.Status", "Cysharp.Threading.Tasks.UniTaskStatus"),
            (NetherLifecycleInteropBindings.StartStatusStateMachineMoveNext.TypeName, "__t__builder.Task.source", "Cysharp.Threading.Tasks.IUniTaskSource"),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__4__this", FloorControllerType),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__t__builder", "Cysharp.Threading.Tasks.CompilerServices.AsyncUniTaskMethodBuilder"),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__t__builder.Task", UniTask),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__1__state", "System.Int32"),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__t__builder.runnerPromise", "Cysharp.Threading.Tasks.CompilerServices.IStateMachineRunnerPromise"),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__t__builder.ex", "Il2CppSystem.Exception"),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__t__builder.Task.Status", "Cysharp.Threading.Tasks.UniTaskStatus"),
            (NetherFloorEventSequenceNativeBinding.StateMachineTypeName, "__t__builder.Task.source", "Cysharp.Threading.Tasks.IUniTaskSource"),
            ("Project.Nether.FloorSelection.SubScene", "_subViewController", FloorControllerType),
            (FloorControllerType, "_netherModel", NetherModel),
            (NetherModel, "NetherType", "Project.Master.NetherType"),
            (NetherModel, "MNetherId", "System.Int64"),
            (NetherModel, "MNetherMapId", "System.Int64"),
            (NetherModel, "StatusType", "Project.User.NetherStatusType"),
            (NetherModel, "ErosionPoint", "System.Int32"),
            (NetherModel, "NetherGold", "System.Int32"),
            (NetherModel, "TreasureKey", "System.Int32"),
            (NetherModel, "CurrentFloorModel", FloorModel),
            (NetherModel, "MapModel", "Project.Nether.FloorSelection.NetherMapModel"),
            (NetherModel, "MapModel.FloorModelListPerFloorLevel", "Il2CppSystem.Collections.Generic.Dictionary<System.Int32,Il2CppSystem.Collections.Generic.List<" + FloorModel + ">>"),
            (NetherModel, "PartyModel", PartyModel),
            (PartyModel, "CharacterModels", ReferenceArray + "<" + PartyCharacter + ">"),
            (FloorModel, "MNetherMapFloorId", "System.Int64"),
            (FloorModel, "ExtendId", "System.Int64"),
            (FloorModel, "FloorLevel", "System.Int32"),
            (FloorModel, "FloorIndex", "System.Int32"),
            (FloorModel, "ApiFloorIndex", "System.Int32"),
            (FloorModel, "FloorType", "Project.Master.NetherFloorType"),
            (FloorModel, "IsSecretFloor", "System.Boolean"),
            (FloorModel, "IsUnlocked", "System.Boolean"),
            (FloorModel, "MNetherMapFloorPrevIds", StructArray + "<System.Int64>"),
            (PartyCharacter, "MCharacterId", "System.Int64"),
            (PartyCharacter, "PartyIndex", "System.Int32"),
            (PartyCharacter, "PartyPosition", "Project.Common.CharacterPartyPosition"),
            (PartyCharacter, "ElementType", "Project.ElementType"),
            (PartyCharacter, "ManaType", "Project.Master.ManaType"),
            (PartyCharacter, "HpRatio", "System.Single"),
            (PartyCharacter, "IsAlive", "System.Boolean"),
            (PartyCharacter, "Level", "System.Int32"),
            (PartyCharacter, "LimitBreakCount", "System.Int32"),
            (PartyCharacter, "BasicParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "BondParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "BuildingMultiplicationParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "CharacterAbilityAdditionParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "CharacterAbilityMultiplicationParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "EquipmentAbilityAdditionParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "EquipmentAbilityMultiplicationParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "WeaponBasicParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "ArmorBasicParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "AccessoryBasicParameters", "Project.Common.CharacterParameters"),
            (PartyCharacter, "CharacterAbilityEffectModels", ReferenceArray + "<Project.Outgame.AbilityEffectModel>"),
            (PartyCharacter, "EquipmentAbilityEffectModels", ReferenceArray + "<Project.Outgame.AbilityEffectModel>"),
            (PartyCharacter, "GeneralAbilityEffectModels", ReferenceArray + "<Project.Outgame.AbilityEffectModel>"),
            ("Project.Common.CharacterParameters", "Table", "Il2CppSystem.Collections.Generic.Dictionary<Project.Master.ParameterType,System.Int32>"),
            ("Project.Outgame.AbilityEffectModel", "Effect", "Project.IAbilityEffectData"),
            ("Project.Outgame.AbilityEffectModel", "Effect.ID", "System.Int64"),
            ("Project.Outgame.AbilityEffectModel", "Level", "System.Int32"),
            ("Project.Outgame.AbilityEffectModel", "AwakeningLevel", "System.Int32"),
            ("Project.Outgame.AbilityEffectModel", "Type", "Project.AbilityType"),
            ("Project.Outgame.AbilityEffectModel", "Value", "System.Int32"),
            (CodeSelectControllerType, "_netherType", "Project.Master.NetherType"),
            (CodeSelectControllerType, "_selectableMNetherCodeIds", StructArray + "<System.Int64>"),
            (CodeSelectControllerType, "_model", "Project.Nether.AbyssCodeSelectPopup.AbyssCodeSelectPopupModel"),
            (CodeSelectControllerType, "_partyModel", PartyModel),
            (CodeSelectControllerType, "_onConfirm", "Il2CppSystem.Action<System.Int64>"),
            (CodeSelectControllerType, "_onCancel", "Il2CppSystem.Action"),
            (CodeSelectControllerType, "_cancellationToken", "Il2CppSystem.Threading.CancellationToken"),
            (CodeListControllerType, "_popupType", "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType"),
            (CodeListControllerType, "_afterMNetherCodeId", "System.Int64"),
            (CodeListControllerType, "_onChangeButtonClicked", "Il2CppSystem.Action<System.Int64>"),
            (CodeListControllerType, "_modelDictionary", "Il2CppSystem.Collections.Generic.Dictionary<System.Int32,Il2CppSystem.Collections.Generic.List<Project.Nether.AbyssCodeThumbnailModel>>"),
            ("Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopup", "_tabGroupView", "Project.Outgame.UIParts.TabGroupView"),
            ("Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopup", "_tabGroupView.CurrentIndex", "System.Int32"),
            ("Project.Nether.AbyssCodeThumbnailModel", "MNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeThumbnailModel", "NetherCodeCategoryType", "Project.NetherCodeCategoryType"),
            ("Project.Nether.AbyssCodeThumbnailModel", "IsSelected", "System.Boolean"),
            ("Project.Nether.AbyssCodeReplacePopup.AbyssCodeReplacePopupController", "_beforeMNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeReplacePopup.AbyssCodeReplacePopupController", "_afterMNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeReplacePopup.AbyssCodeReplacePopupController", "_onCompleted", "Il2CppSystem.Action<System.Boolean>"),
            ("Project.Nether.AbyssCodeReplaceCompletePopup.AbyssCodeReplaceCompletePopupController", "_beforeMNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeReplaceCompletePopup.AbyssCodeReplaceCompletePopupController", "_afterMNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeChangePopup.AbyssCodeChangePopupController", "_mNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeChangePopup.AbyssCodeChangePopupController", "_onCompleted", "Il2CppSystem.Action<System.Boolean>"),
            ("Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopupController", "_beforeMNetherCodeId", "System.Int64"),
            ("Project.Nether.AbyssCodeChangeCompletePopup.AbyssCodeChangeCompletePopupController", "_afterMNetherCodeId", "System.Int64"),
            (EventControllerType, "_mCharacterId", "System.Int64"),
            (EventControllerType, "_mNetherEvents", "Project.Master.NoaMessagePack.MNetherFloorEvents"),
            (EventControllerType, "_mNetherEventPartsArray", ReferenceArray + "<Project.Master.NoaMessagePack.MNetherFloorEventParts>"),
            (RecoveryControllerType, "_mNetherEvents", "Project.Master.NoaMessagePack.MNetherFloorEvents"),
            (RecoveryControllerType, "_mNetherEventPartsArray", ReferenceArray + "<Project.Master.NoaMessagePack.MNetherFloorEventParts>"),
            (TreasureControllerType, "_mNetherEventPartsArray", ReferenceArray + "<Project.Master.NoaMessagePack.MNetherFloorEventParts>"),
            (TreasurePopupType, "SkipAndConfirmButton", "Project.AppButton"),
            (TreasurePopupType, "Animator", "UnityEngine.Animator"),
            (TreasurePopupType, "IsClosing", "System.Boolean"),
            (TreasurePopupType, "ContentThumbnails", ReferenceArray + "<Project.Outgame.UI.ContentThumbnail>"),
            (ShopControllerType, "_mNetherFloorShopContentsArray", ReferenceArray + "<Project.Master.NoaMessagePack.MNetherFloorShopContents>"),
            (ReturnPopupType, "ReturnableItemScrollViewController", ReturnScrollControllerType),
            (ReturnScrollControllerType, "_contentModelList", "Il2CppSystem.Collections.Generic.List<Project.Outgame.UI.ContentModel>"),
            (ReturnScrollControllerType, "_maxSelectedCount", "System.Int32"),
            (ReturnControllerType, "_maxSelectedCount", "System.Int32"),
            ("Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopupController", "_canBoost", "System.Boolean"),
            (NetherCheckpointContinueNativeBinding.ReturnConfirmControllerTypeName, "_onClickOk", "Il2CppSystem.Action"),
            (NetherCheckpointContinueNativeBinding.ReturnConfirmClosureTypeName, "__4__this", "Project.Nether.NetherContinueConfirmPopup.NetherContinueConfirmPopupController"),
            (NetherCheckpointContinueNativeBinding.ReturnConfirmClosureTypeName, "controller", NetherCheckpointContinueNativeBinding.ReturnConfirmControllerTypeName),
            (AbyssCodeLevelUpControllerType, "_mNetherCodeId", "System.Int64"),
            (ErosionCautionControllerType, "_onClickCancel", "Il2CppSystem.Action"),
            (CodeListControllerType, "_canCancelReplace", "System.Boolean"),
            (CodeListControllerType, "_allowHappeningAsReplaceSource", "System.Boolean"),
            ("Project.BattleResult.NetherQuestBattleResultModel", "NetherType", "Project.Master.NetherType"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "m_nether_code_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "level", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_type", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_parameter_1", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_parameter_2", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "effect_parameter_3", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeLevelEffects", "power", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "group_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "effect_type", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "effect_parameter_1", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "effect_parameter_2", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "effect_parameter_3", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherCodeEffectGroups", "power", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherMapDifficulties", "m_nether_map_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherMapDifficulties", "difficulty", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherMapDifficulties", "type", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherMapDifficulties", "parameter_1", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventRelations", "m_nether_map_floor_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventRelations", "m_nether_floor_event_id", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventParts", "condition_type", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventParts", "condition_parameter", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventParts", "success_event_part_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventParts", "failure_event_part_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventParts", "m_nether_floor_event_part_content_id", "System.Int64"),
            ("Project.Master.NoaMessagePack.MNetherFloorEventParts", "m_nether_floor_event_part_amount", "System.Int32"),
            ("Project.Master.NoaMessagePack.MNetherCodes", "type", "System.Int32"),
            ("Project.User.NetherData", "MaxErosionPoint", "System.Int32"),
            ("Project.User.NetherData", "DifficultyLevel", "System.Int32"),
            ("Project.User.NetherData", "MaxClearedDifficultyLevel", "System.Int32"),
            ("Project.User.NetherData", "LastCodeLotteRarityType", "System.Int32"),
            ("Project.User.NetherData", "RouletteSuccessCount", "System.Int32"),
            ("Project.User.NetherPointData", "FreeStack", "System.Int32"),
            (AnimatorStateInfoType, AnimatorNormalizedTimeMember, "System.Single"),
            (SkipPopupType, PopupIsClosingMember, "System.Boolean"),
            (SkipPopupType, PopupAnimatorMember, AnimatorType),
            (SkipPopupType, PopupOpenAnimationMember, "Project.AnimatorNameWithHash"),
            (SkipPopupType, PopupOpenAnimationMember + "." + PopupOpenAnimationHashMember, "System.Int32"),
            (SkipPopupType, ComponentGameObjectMember, "UnityEngine.GameObject"),
            (SkipPopupType, ComponentGameObjectMember + "." + GameObjectActiveInHierarchyMember, "System.Boolean"),
        };

    public static IReadOnlyList<string> RequiredTypes { get; } = new[]
    {
        AbilityScopeEnemySideType,
    };

    public static IReadOnlyList<(string TypeName, string Path, string ValueType)> RequiredStaticMembers { get; } =
        new[]
        {
            (CodeListControllerType, "TabIndexes", "Il2CppSystem.Collections.Generic.Dictionary<Project.NetherCodeCategoryType,System.Int32>"),
            (TreasurePopupType, "OpenAnim.Hash", "System.Int32"),
            (TreasurePopupType, "SkipAnim.Hash", "System.Int32"),
        };

    public static MethodInfo ResolveRequiredMethod(NetherInteropPatchBinding binding)
    {
        if (NetherLifecycleInteropBindings.TryResolve(
                AppDomain.CurrentDomain.GetAssemblies(),
                binding,
                out string error,
                out MethodInfo? method
            ))
        {
            return method!;
        }

        throw new MissingMethodException(error);
    }

    private static NetherGeneratedInteropContract Generated(
        string typeName,
        NetherCodePopupInteropMethodBinding method
    ) => new(typeName, method);

    private static NetherInteropPatchBinding Instance(
        string typeName,
        string methodName,
        IReadOnlyList<string> parameterTypeNames,
        string returnTypeName
    ) => Instance(
        typeName,
        new NetherNativeMethodDescriptor(methodName, parameterTypeNames, returnTypeName)
        {
            IsStatic = false,
        }
    );

    private static NetherInteropPatchBinding Instance(
        string typeName,
        NetherNativeMethodDescriptor method
    ) => new(typeName, method with { IsStatic = false }, InstanceFlags);

    private static NetherInteropPatchBinding Static(
        string typeName,
        string methodName,
        IReadOnlyList<string> parameterTypeNames,
        string returnTypeName
    ) => Static(
        typeName,
        new NetherNativeMethodDescriptor(methodName, parameterTypeNames, returnTypeName)
        {
            IsStatic = true,
        }
    );

    private static NetherInteropPatchBinding Static(
        string typeName,
        NetherNativeMethodDescriptor method
    ) => new(typeName, method with { IsStatic = true }, StaticFlags);

    private static string BindingIdentity(NetherInteropPatchBinding binding) =>
        binding.TypeName
        + "|"
        + binding.Method.Name
        + "|"
        + string.Join(",", binding.Method.ParameterTypeNames)
        + "|"
        + binding.Method.ReturnTypeName
        + "|"
        + (binding.Method.IsStatic ?? (binding.Flags & BindingFlags.Static) != 0);
}

/// <summary>Fail-closed compatibility gate executed before any AutoNether initialization.</summary>
internal static class NetherNativeCompatibilityPreflight
{
    public static NetherNativeCompatibilityReport Validate(IEnumerable<Assembly> assemblies) =>
        ValidateCore(assemblies, typeof(NetherNativeCompatibilityPreflight).Assembly, inspectGeneratedInstances: true);

    // Offline assembly characterization cannot initialize the game's native singleton objects.
    public static NetherNativeCompatibilityReport ValidateMetadata(IEnumerable<Assembly> assemblies, Assembly? plugin = null) =>
        ValidateCore(assemblies, plugin ?? typeof(NetherNativeCompatibilityPreflight).Assembly, inspectGeneratedInstances: false);

    private static NetherNativeCompatibilityReport ValidateCore(
        IEnumerable<Assembly> assemblies,
        Assembly plugin,
        bool inspectGeneratedInstances
    )
    {
        Assembly[] loaded = assemblies?.Where(assembly => assembly != null).Distinct().ToArray()
            ?? Array.Empty<Assembly>();
        var failures = new List<string>();
        var selfHealed = new List<string>();
        var warnings = new List<string>();
        var resolvedTypeOverrides = new Dictionary<string, Type>(StringComparer.Ordinal);

        foreach (NetherInteropPatchBinding binding in NetherNativeBindingCatalog.RequiredMethods)
        {
            try
            {
                if (!NetherLifecycleInteropBindings.TryResolveMethod(
                        loaded,
                        binding,
                        out MethodInfo? method,
                        out string error,
                        out string? methodSelfHealed,
                        out Type? resolvedDeclaringType
                    ))
                {
                    failures.Add(binding.TypeName + "." + binding.Method.Name + " => " + error);
                }
                else
                {
                    if (methodSelfHealed != null)
                    {
                        selfHealed.Add(methodSelfHealed);
                        if (resolvedDeclaringType != null)
                            resolvedTypeOverrides[binding.TypeName] = resolvedDeclaringType;
                    }
                    ValidateTaskStatus(method!, failures);
                }
            }
            catch (Exception ex)
            {
                failures.Add(
                    binding.TypeName
                    + "."
                    + binding.Method.Name
                    + " => precheck-exception:"
                    + ex.GetType().Name
                    + ":"
                    + ex.Message
                );
            }
        }

        foreach (NetherGeneratedInteropContract contract in NetherNativeBindingCatalog.RequiredGeneratedMethods)
        {
            try
            {
                Type? type = NetherLifecycleInteropBindings.ResolveType(loaded, contract.TypeName);
                if (type == null)
                {
                    failures.Add(
                        contract.TypeName + "." + contract.Method.ManagedName + " => missing-type"
                    );
                    continue;
                }

                bool resolved;
                string error;
                MethodInfo? method;
                string? callbackSelfHealed;
                if (inspectGeneratedInstances)
                {
                    resolved = NetherCodePopupInteropResolver.TryResolveGeneratedCallback(
                        type,
                        contract.Method,
                        out error,
                        out _,
                        out method,
                        out callbackSelfHealed
                    );
                }
                else
                {
                    resolved = NetherCodePopupInteropResolver.TryResolveGeneratedCallbackTarget(
                        type,
                        contract.Method,
                        out error,
                        out _,
                        out method,
                        out callbackSelfHealed
                    );
                }
                if (!resolved)
                    failures.Add(contract.TypeName + "." + contract.Method.ManagedName + " => " + error);
                else
                {
                    if (callbackSelfHealed != null)
                        selfHealed.Add(callbackSelfHealed);
                    ValidateTaskStatus(method!, failures);
                }
            }
            catch (Exception ex)
            {
                failures.Add(
                    contract.TypeName
                    + "."
                    + contract.Method.ManagedName
                    + " => precheck-exception:"
                    + ex.GetType().Name
                    + ":"
                    + ex.Message
                );
            }
        }

        ValidateTypes(loaded, failures);
        ValidateMembers(loaded, resolvedTypeOverrides, failures);
        ValidateEnumContracts(loaded, failures, warnings);
        NetherCodeDisplayCoverageAdapter.Validate(loaded, warnings);
        int checkedClosureTasks = 0;
        checkedClosureTasks += ValidateCodeOfferClosureTask(
            loaded,
            failures,
            "code-confirm-members",
            NetherCodePopupNativeBinding.ConfirmTaskBinding,
            NetherCodeConfirmTaskInvoker.TryResolve
        );
        checkedClosureTasks += ValidateCodeOfferClosureTask(
            loaded,
            failures,
            "code-cancel-members",
            NetherCodePopupNativeBinding.CancelTaskBinding,
            NetherCodeCancelTaskInvoker.TryResolve
        );
        checkedClosureTasks += ValidateCodeTransformClosureTask(loaded, failures);
        ValidatePatchCatalog(failures);
        int compiledReferences = NetherCompiledInteropPreflight.Validate(plugin, failures);
        return new NetherNativeCompatibilityReport(
            NetherNativeBindingCatalog.RequiredMethods.Count,
            NetherNativeBindingCatalog.RequiredGeneratedMethods.Count + checkedClosureTasks,
            NetherNativeBindingCatalog.RequiredMembers.Count
                + NetherNativeBindingCatalog.RequiredStaticMembers.Count,
            compiledReferences,
            failures
        )
        {
            SelfHealed = selfHealed,
            Warnings = warnings,
        };
    }

    private static void ValidateTaskStatus(MethodInfo method, List<string> failures)
    {
        string returnType = NetherLifecycleInteropBindings.TypeName(method.ReturnType);
        if (returnType != "Cysharp.Threading.Tasks.UniTask"
            && !returnType.StartsWith("Cysharp.Threading.Tasks.UniTask<", StringComparison.Ordinal))
            return;

        var status = new NetherNativeMethodDescriptor(
            "get_Status", Array.Empty<string>(), "Cysharp.Threading.Tasks.UniTaskStatus"
        ) { IsStatic = false };
        if (!NetherLifecycleInteropBindings.TryResolveExactMethod(
                method.ReturnType,
                status,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                out string error,
                out _
            ))
        {
            failures.Add(method.DeclaringType?.FullName + "." + method.Name + ".return.Status => " + error);
        }
    }

    private static void ValidateTypes(Assembly[] loaded, List<string> failures)
    {
        foreach (string typeName in NetherNativeBindingCatalog.RequiredTypes)
        {
            try
            {
                if (NetherLifecycleInteropBindings.ResolveType(loaded, typeName) == null)
                    failures.Add(typeName + " => missing-type");
            }
            catch (Exception ex)
            {
                failures.Add(typeName + " => precheck-exception:" + ex.GetType().Name + ":" + ex.Message);
            }
        }
    }

    private static readonly (string TypeName, NetherEnumContractMode Mode, (string Name, int Value)[] Members)[] RequiredEnumContracts =
    {
        (
            "Project.Ingame.StatusPriorityType",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Invalid", -1),
                ("Gimmick", 0),
                ("Crest", 1),
                ("Abnormal", 2),
                ("Unique", 3),
                ("Debuff", 4),
                ("Buff", 5),
            }
        ),
        (
            "Project.Ingame.BuffEffectType",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Buff", 0),
                ("DeBuff", 1),
                ("Unique", 2),
            }
        ),
        (
            "Project.Ingame.BuffCoexistenceType",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Allow", 0),
                ("HigherValue", 1),
                ("LongerRemainTime", 2),
                ("Latest", 3),
                ("Oldest", 4),
                ("Stack", 5),
                ("ExclusiveCrest", 6),
            }
        ),
        (
            "Project.Master.NetherFloorType",
            NetherEnumContractMode.SubsetAuditAdditive,
            new[]
            {
                ("None", 0),
                ("Battle", 1),
                ("BattleBoss", 2),
                ("BattleMiniBoss", 3),
                ("Event", 4),
                ("Recovery", 5),
                ("Shop", 6),
                ("Treasure", 7),
                ("Default", 8),
                ("Roulette", 9),
                ("GreedAltar", 10),
            }
        ),
        (
            "Project.Master.NetherType",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Nether1", 1),
                ("Nether2", 2),
            }
        ),
        (
            "Project.User.NetherStatusType",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Locked", 0),
                ("NotPlayed", 1),
                ("Play", 2),
                ("Wait", 3),
                ("Battle", 5),
                ("Sleep", 6),
                ("Lose", 7),
                ("Clear", 8),
            }
        ),
        (
            "Project.Master.DropRarityLevel",
            NetherEnumContractMode.SubsetAuditAdditive,
            new[]
            {
                ("NoEffect", 0),
                ("Silver", 1),
                ("Purple", 2),
                ("Gold", 3),
                ("Red", 4),
                ("UniqueWeapon", 5),
            }
        ),
        (
            "Project.Master.NetherFloorEventType",
            NetherEnumContractMode.SubsetAuditAdditive,
            new[]
            {
                ("None", 0),
                ("Heal", 1),
                ("Damage", 2),
                ("Erosion", 3),
                ("ErosionHeal", 4),
                ("NetherGoldUsed", 5),
                ("TreasureKeyUsed", 6),
                ("AbyssCodeChanged", 7),
                ("Battle", 8),
                ("AddHappeningCode", 9),
                ("SubHappeningCode", 10),
                ("SubNetherGoldRatio", 11),
                ("SellCode", 12),
                ("LimitHp", 13),
                ("AddRandomCode", 14),
                ("ToRoulette", 15),
                ("ToDamageCheckBattle", 16),
                ("ToTimeAttackBattle", 17),
                ("ChangeRoute", 18),
            }
        ),
        (
            "Project.Master.NetherEventConditionType",
            NetherEnumContractMode.SubsetAuditAdditive,
            new[]
            {
                ("None", 0),
                ("NetherGoldOver", 1),
                ("HasHappeningCode", 2),
                ("HasCode", 3),
                ("NetherKeyOver", 4),
            }
        ),
        (
            "Project.NetherCodeCategoryType",
            NetherEnumContractMode.SubsetAuditAdditive,
            new[]
            {
                ("Technique", 1),
                ("Strength", 2),
                ("ErosionResistance", 3),
                ("ErosionEnhancement", 4),
            }
        ),
        (
            "Project.NetherCodeEffectType",
            NetherEnumContractMode.SubsetAuditAdditive,
            new[]
            {
                ("NetherAbility", 1),
                ("CommonAbility", 2),
                ("ErosionAdditionUp", 6),
                ("ErosionAdditionDown", 7),
                ("ErosionRateUp", 8),
                ("ErosionRateDown", 9),
                ("Group", 100),
            }
        ),
        (
            "Project.Nether.NetherAbyssCodeListPopup.AbyssCodeListPopupType",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Normal", 0),
                ("Change", 1),
                ("Replace", 2),
            }
        ),
        (
            "Project.Master.CharacterPartyPositionFlag",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Front", 2),
                ("Back", 4),
                ("Supporter", 8),
            }
        ),
        (
            "Project.Master.ManaTypeFlag",
            NetherEnumContractMode.ExactSet,
            new[]
            {
                ("Passion", 4),
                ("Impact", 8),
            }
        ),
        (
            "Project.Api.BattleQuestType",
            NetherEnumContractMode.SubsetQuiet,
            new[]
            {
                ("Nether1", 110),
                ("Nether2", 111),
            }
        ),
        (
            "Project.Master.ContentType",
            NetherEnumContractMode.SubsetQuiet,
            new[]
            {
                ("Item", 30),
                ("NetherItem", 31),
                ("LimitedItem", 33),
                ("NetherCode", 160),
                ("NetherGold", 165),
                ("NetherKey", 166),
            }
        ),
        (
            "Project.Master.ItemType",
            NetherEnumContractMode.SubsetQuiet,
            new[]
            {
                ("NetherItem", 90),
                ("NetherEquipment", 91),
                ("AppraisalTicket", 110),
            }
        ),
    };

    private static void ValidateEnumContracts(
        Assembly[] loaded,
        List<string> failures,
        List<string> warnings
    )
    {
        foreach (var (typeName, mode, expectedMembers) in RequiredEnumContracts)
            ValidateEnumContract(loaded, typeName, expectedMembers, mode, failures, warnings);
    }

    internal static void ValidateEnumContract(
        Assembly[] loaded,
        string typeName,
        (string Name, int Value)[] expectedMembers,
        NetherEnumContractMode mode,
        List<string> failures,
        List<string> warnings
    )
    {
        try
        {
            Type? type = NetherLifecycleInteropBindings.ResolveType(loaded, typeName);
            if (type == null || !type.IsEnum)
            {
                failures.Add(typeName + " => missing-enum-type");
                return;
            }

            Dictionary<string, int> actual = Enum.GetNames(type)
                .ToDictionary(
                    name => name,
                    name => Convert.ToInt32(Enum.Parse(type, name), System.Globalization.CultureInfo.InvariantCulture),
                    StringComparer.Ordinal
                );
            bool matches = mode != NetherEnumContractMode.ExactSet || actual.Count == expectedMembers.Length;
            if (matches)
            {
                foreach (var (name, value) in expectedMembers)
                {
                    if (!actual.TryGetValue(name, out int actualValue) || actualValue != value)
                    {
                        matches = false;
                        break;
                    }
                }
            }
            if (!matches)
            {
                string expectedText = string.Join(",", expectedMembers.Select(m => m.Name + "=" + m.Value));
                string actualText = string.Join(",", actual.OrderBy(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => p.Key + "=" + p.Value));
                failures.Add(typeName + " => enum-contract-mismatch:expected[" + expectedText + "]:actual[" + actualText + "]");
                return;
            }

            if (mode == NetherEnumContractMode.SubsetAuditAdditive)
            {
                var expectedNames = expectedMembers.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
                string[] extras = actual
                    .Where(entry => !expectedNames.Contains(entry.Key))
                    .OrderBy(entry => entry.Value)
                    .ThenBy(entry => entry.Key, StringComparer.Ordinal)
                    .Select(entry => entry.Key + "=" + entry.Value)
                    .ToArray();
                if (extras.Length > 0)
                {
                    warnings.Add(
                        typeName + " => additive-enum-members:[" + string.Join(",", extras) + "]"
                    );
                }
            }
        }
        catch (Exception ex)
        {
            failures.Add(typeName + " => precheck-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
    }

    private static void ValidateMembers(
        Assembly[] loaded,
        IReadOnlyDictionary<string, Type> resolvedTypeOverrides,
        List<string> failures
    )
    {
        const BindingFlags instanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        ValidateMemberEntries(loaded, NetherNativeBindingCatalog.RequiredMembers, resolvedTypeOverrides, instanceFlags, instanceFlags, failures);
        ValidateMemberEntries(loaded, NetherNativeBindingCatalog.RequiredStaticMembers, resolvedTypeOverrides, staticFlags, instanceFlags, failures);
    }

    private static void ValidateMemberEntries(
        Assembly[] loaded,
        IReadOnlyList<(string TypeName, string Path, string ValueType)> bindings,
        IReadOnlyDictionary<string, Type> resolvedTypeOverrides,
        BindingFlags firstSegmentFlags,
        BindingFlags instanceFlags,
        List<string> failures
    )
    {
        foreach (var binding in bindings)
        {
            try
            {
                Type? rootType = resolvedTypeOverrides.TryGetValue(binding.TypeName, out Type? overridden)
                    ? overridden
                    : NetherLifecycleInteropBindings.ResolveType(loaded, binding.TypeName);
                if (rootType == null
                    || !NetherLifecycleInteropBindings.TryResolveMemberPathType(
                        rootType,
                        binding.Path,
                        firstSegmentFlags,
                        instanceFlags,
                        out Type? resolvedType
                    )
                    || !string.Equals(NetherLifecycleInteropBindings.TypeName(resolvedType!), binding.ValueType, StringComparison.Ordinal))
                {
                    failures.Add(binding.TypeName + "." + binding.Path + " => missing-or-incompatible-member:" + binding.ValueType);
                }
            }
            catch (Exception ex)
            {
                failures.Add(binding.TypeName + "." + binding.Path + " => precheck-exception:" + ex.GetType().Name + ":" + ex.Message);
            }
        }
    }

    private delegate bool CodeOfferClosureResolver(
        Type controllerType,
        Type utilityType,
        NetherCodePopupInteropMethodBinding binding,
        out string error,
        out NetherCodeOfferClosureBinding? resolved
    );

    private static int ValidateCodeOfferClosureTask(
        Assembly[] loaded,
        List<string> failures,
        string errorLabel,
        NetherCodePopupInteropMethodBinding binding,
        CodeOfferClosureResolver resolver
    )
    {
        try
        {
            Type? controller = NetherLifecycleInteropBindings.ResolveType(
                loaded, NetherNativeBindingCatalog.CodeSelectControllerType
            );
            Type? utility = NetherLifecycleInteropBindings.ResolveType(
                loaded, NetherNativeBindingCatalog.NetherUtilityType
            );
            if (!resolver(
                    controller!,
                    utility!,
                    binding,
                    out string error,
                    out NetherCodeOfferClosureBinding? resolved
                ))
            {
                failures.Add(error);
                return 1;
            }

            ValidateTaskStatus(resolved!.TaskMethod, failures);
            ValidateMemberType(resolved.ClosureType, resolved.NetherTypeMember, "Project.Master.NetherType", failures);
            ValidateMemberType(resolved.ClosureType, resolved.SelectionCompletedMember, "Cysharp.Threading.Tasks.UniTaskCompletionSource", failures);
        }
        catch (Exception ex)
        {
            failures.Add(errorLabel + " => precheck-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
        return 1;
    }

    private static int ValidateCodeTransformClosureTask(Assembly[] loaded, List<string> failures)
    {
        try
        {
            Type? controller = NetherLifecycleInteropBindings.ResolveType(
                loaded, NetherNativeBindingCatalog.CodeListControllerType
            );
            Type? utility = NetherLifecycleInteropBindings.ResolveType(
                loaded, NetherNativeBindingCatalog.NetherUtilityType
            );
            if (!NetherCodeTransformTaskInvoker.TryResolve(
                    controller!,
                    utility!,
                    NetherCodeTransformNativeBinding.TransformTaskBinding,
                    out string error,
                    out NetherCodeTransformClosureBinding? resolved
                ))
            {
                failures.Add(error);
                return 1;
            }

            ValidateTaskStatus(resolved!.TaskMethod, failures);
            ValidateMemberType(resolved.ClosureType, resolved.NetherModelMember, "Project.Nether.FloorSelection.NetherModel", failures);
            ValidateMemberType(resolved.ClosureType, resolved.ResultModelMember, "Project.Nether.NetherEventResultModel", failures);
            ValidateMemberType(resolved.ClosureType, resolved.CancellationTokenMember, "Il2CppSystem.Threading.CancellationToken", failures);
        }
        catch (Exception ex)
        {
            failures.Add("code-transform-members => precheck-exception:" + ex.GetType().Name + ":" + ex.Message);
        }
        return 1;
    }

    private static void ValidateMemberType(
        Type declaringType,
        MemberInfo member,
        string expectedTypeName,
        List<string> failures
    )
    {
        Type? actualType = member switch
        {
            PropertyInfo property => property.PropertyType,
            FieldInfo field => field.FieldType,
            _ => null,
        };
        if (actualType == null
            || !string.Equals(NetherLifecycleInteropBindings.TypeName(actualType), expectedTypeName, StringComparison.Ordinal))
        {
            failures.Add(
                (declaringType.FullName ?? declaringType.Name)
                + "."
                + member.Name
                + " => missing-or-incompatible-member:"
                + expectedTypeName
            );
        }
    }

    private static void ValidatePatchCatalog(List<string> failures)
    {
        Type[] catalog = NetherInteropTargetCatalog.PatchTypes.ToArray();
        if (catalog.Length == 0)
        {
            failures.Add("empty-patch-type-catalog");
            return;
        }
        foreach (Type duplicate in catalog.GroupBy(type => type).Where(group => group.Count() != 1).Select(group => group.Key))
            failures.Add("duplicate-patch-type:" + duplicate.FullName);
        foreach (Type patchType in catalog.Where(type =>
                     type.GetCustomAttributes(typeof(HarmonyPatch), inherit: false).Length == 0))
        {
            failures.Add("invalid-patch-type:" + patchType.FullName);
        }
    }
}
