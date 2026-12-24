#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Folds owned modal actions into their original SelectFloor parent.  Native Nether flows can
/// have multiple modal children under one parent (notably Event -> Code Offer), therefore a
/// composition is append-only and the one eventual GET validates every child together.
/// </summary>
internal static class NetherFloorActionTransactionComposer
{
    private readonly record struct CodeFlowRequirements(
        bool Transform,
        int MandatoryOfferCount,
        bool AllowsOptionalOffer,
        bool Invalid
    );

    /// <summary>
    /// Compatibility overload for isolated policy tests and single-stage callers.  Runtime
    /// code must pass both the immutable native owner and current settlement copy below.
    /// </summary>
    public static bool TryCompose(
        NetherPlannedAction parent,
        NetherRuntimePopupContext popup,
        NetherPlannedAction child,
        out NetherPlannedAction composed
    ) => TryCompose(parent, parent, popup, child, out composed);

    /// <summary>
    /// Appends exactly one owned popup stage.  <paramref name="ownerParent"/> remains the
    /// native task owner; <paramref name="settlement"/> is the current immutable evidence
    /// copy.  The two must identify the same floor and pre-status, but only settlement can
    /// carry prior stages.
    /// </summary>
    public static bool TryCompose(
        NetherPlannedAction ownerParent,
        NetherPlannedAction settlement,
        NetherRuntimePopupContext popup,
        NetherPlannedAction child,
        out NetherPlannedAction composed
    )
    {
        composed = default;
        if (!IsValidParent(ownerParent)
            || !HasSameParentIdentity(ownerParent, settlement)
            || popup == null)
        {
            return false;
        }

        // CodeOffer is an owned intermediate of its original SelectFloor parent.  A
        // code-changing Event may itself finish by transitioning the parent into Battle;
        // the nested code choice is still local Play work, but its retained transaction must
        // inherit that root terminal rather than conflict with it.
        NetherSessionStatus terminal = ResolveTerminal(settlement.ExpectedAfterStatus, popup.Kind, child);
        if (!TryGetStages(settlement, out List<NetherFloorPopupStage> stages)
            || terminal == NetherSessionStatus.Unknown
            || (!CanUseTerminal(settlement.ExpectedAfterStatus, terminal)
                && !CanPromoteProvisionalInteractiveParent(settlement, stages, popup, child, terminal)))
        {
            return false;
        }

        if (!TryCreateStage(popup, child, terminal, out NetherFloorPopupStage? stage)
            || stage == null
            || !CanAppend(ownerParent, stages, stage))
        {
            return false;
        }

        stages.Add(stage);
        IReadOnlyList<NetherEffect> retainedEffects = stages
            .Where(value => value.ActionKind == NetherActionKind.SelectEventOption)
            .SelectMany(value => value.ExpectedEffects)
            .ToArray();
        NetherFloorPopupStage? erosionStage = stages.LastOrDefault(value =>
            value.ActionKind == NetherActionKind.SelectEventOption
            && value.HasExpectedErosionDelta
        );
        NetherFloorPopupStage? firstEventStage = stages.FirstOrDefault(value =>
            value.ActionKind == NetherActionKind.SelectEventOption
        );

        composed = settlement with
        {
            ExpectedAfterStatus = terminal,
            OwnedPopupKind = stage.PopupKind,
            OwnedPopupActionKind = stage.ActionKind,
            OwnedPopupStages = stages.ToArray(),
            // These are retained for existing telemetry and legacy tests.  The ordered stage
            // sequence above is authoritative for reconciliation.
            OptionNumber = stage.OptionNumber,
            TargetCharacterId = stage.TargetCharacterId,
            ExpectedEffects = retainedEffects,
            HasExpectedErosionDelta = erosionStage != null,
            ExpectedErosionDelta = erosionStage?.ExpectedErosionDelta ?? 0,
            AlternateExpectedErosionDelta = erosionStage?.AlternateExpectedErosionDelta,
            PreStageErosionPoint = firstEventStage?.PreStageErosionPoint ?? stage.PreStageErosionPoint,
            ActiveErosionAdditionModifierDelta = firstEventStage != null
                ? firstEventStage.ActiveErosionAdditionModifierDelta
                : stage.ActiveErosionAdditionModifierDelta,
            OptionalCategoryErosionAdditionModifierDelta = firstEventStage != null
                ? firstEventStage.OptionalCategoryErosionAdditionModifierDelta
                : stage.OptionalCategoryErosionAdditionModifierDelta,
            ProjectedErosion = stage.ProjectedErosion,
            AlternateProjectedErosion = stage.AlternateProjectedErosion,
            ProjectedHpDelta = stage.ProjectedHpDelta,
            ProjectedNetherGold = stage.ProjectedNetherGold,
            ProjectedTreasureKeys = stage.ProjectedTreasureKeys,
            CommittedGoldMinimum = stage.CommittedGoldMinimum,
            CommittedKeyMinimum = stage.CommittedKeyMinimum,
            ContentId = stage.ContentId,
            ItemId = stage.ItemId,
            IsTreasureKey = stage.IsTreasureKey,
            ContentAmount = stage.ContentAmount,
            GoldCost = stage.GoldCost,
            CodeId = stage.CodeId,
            ReplaceCodeId = stage.ReplaceCodeId,
            EventId = stage.EventId > 0 ? stage.EventId : settlement.EventId,
            EventPartId = stage.EventPartId > 0 ? stage.EventPartId : settlement.EventPartId,
            EventFloorId = stage.EventCommitment?.FloorId ?? settlement.EventFloorId,
            EventNodeId = stage.EventCommitment?.NodeId ?? settlement.EventNodeId,
            EventCommitment = stage.EventCommitment ?? settlement.EventCommitment,
            ShopProcurementCommitment = stage.ShopProcurementCommitment ?? settlement.ShopProcurementCommitment,
        };
        return true;
    }

    /// <summary>
    /// A native SelectFloor parent is not allowed to reach reconciliation while a stage it
    /// itself made necessary is absent.  In particular the Event result's code-change effect
    /// is only settled after a matching CodeOffer selection; issuing GET earlier would turn a
    /// visually closed but unfinished chain into a misleading server result.
    /// </summary>
    public static bool IsCompleteForParentTerminal(NetherPlannedAction settlement)
    {
        if (!IsValidParent(settlement)
            || settlement.ExpectedAfterStatus == NetherSessionStatus.Unknown)
        {
            return false;
        }

        IReadOnlyList<NetherFloorPopupStage> stages = settlement.OwnedPopupStages
            ?? Array.Empty<NetherFloorPopupStage>();
        if (stages.Count == 0)
            return settlement.OwnedPopupKind == NetherRuntimePopupKind.None;

        NetherFloorPopupStage? previous = null;
        foreach (NetherFloorPopupStage stage in stages)
        {
            if (!IsWellFormedStage(stage)
                || stage.ExpectedAfterStatus != settlement.ExpectedAfterStatus)
            {
                return false;
            }
            if (previous != null
                && (previous.OwnerGeneration <= 0
                    || previous.Sequence <= 0
                    || stage.OwnerGeneration != previous.OwnerGeneration
                    || !HasMonotonicStageIdentity(previous, stage)))
            {
                return false;
            }
            previous = stage;
        }

        // RerollAsync is an intermediate mutation of the same live CodeOffer, never a parent
        // settlement.  The owner may reach its terminal only after the bridge has advanced the
        // popup epoch and the controller has appended one exact terminal choice: Receive or
        // the separately observed generated Keep/cancel sequence.  A visual popup close is
        // not represented as either terminal action.
        if (!HasTerminalSelectionAfterEveryReload(stages))
            return false;

        return HasRequiredCodeFlowStages(stages);
    }

    private static bool HasTerminalSelectionAfterEveryReload(
        IReadOnlyList<NetherFloorPopupStage> stages
    )
    {
        int completedChains = 0;
        bool inChain = false;
        NetherFloorPopupStage? previousReload = null;

        for (int index = 0; index < stages.Count; index++)
        {
            NetherFloorPopupStage stage = stages[index];
            if (stage.PopupKind != NetherRuntimePopupKind.CodeOffer)
            {
                // Cannot transition to another popup kind while a reload chain lacks a terminal choice.
                if (inChain)
                    return false;
                continue;
            }

            if (stage.ActionKind == NetherActionKind.ReloadCode)
            {
                if (!inChain)
                {
                    if (completedChains >= 2)
                        return false;
                    inChain = true;
                    previousReload = null;
                }
                else if (stage.OwnerGeneration != previousReload!.OwnerGeneration
                    || stage.Sequence != previousReload.Sequence
                    || stage.DecisionEpoch <= previousReload.DecisionEpoch)
                {
                    return false;
                }
                previousReload = stage;
                continue;
            }

            if (stage.ActionKind is NetherActionKind.SelectCode or NetherActionKind.KeepCode)
            {
                if (inChain)
                {
                    if (stage.OwnerGeneration != previousReload!.OwnerGeneration
                        || stage.Sequence != previousReload.Sequence
                        || stage.DecisionEpoch <= previousReload.DecisionEpoch)
                    {
                        return false;
                    }
                    inChain = false;
                    previousReload = null;
                }
                else if (completedChains >= 2)
                {
                    return false;
                }
                completedChains++;
                continue;
            }

            return false;
        }

        return !inChain && completedChains <= 2;
    }

    private static bool IsValidParent(NetherPlannedAction parent) =>
        parent.Kind == NetherActionKind.SelectFloor
        && parent.FloorId > 0
        && parent.FloorLevel >= 1
        && parent.FloorIndex >= 0
        && parent.ExpectedBeforeStatus == NetherSessionStatus.Play;

    private static bool HasSameParentIdentity(NetherPlannedAction owner, NetherPlannedAction settlement) =>
        settlement.Kind == NetherActionKind.SelectFloor
        && settlement.FloorId == owner.FloorId
        && settlement.FloorLevel == owner.FloorLevel
        && settlement.FloorIndex == owner.FloorIndex
        && settlement.ExpectedBeforeStatus == owner.ExpectedBeforeStatus;

    private static bool IsBattleEffect(NetherEffectKind kind) =>
        kind is NetherEffectKind.Battle
            or NetherEffectKind.ToDamageCheckBattle
            or NetherEffectKind.ToTimeAttackBattle;

    private static bool CanOptionallyTriggerCodeOffer(NetherEffectKind kind) =>
        kind is NetherEffectKind.ToRoulette
            or NetherEffectKind.OpaqueLotteryReward
            or NetherEffectKind.AddHappeningCode
            or NetherEffectKind.Erosion;

    private static NetherSessionStatus GetTerminal(NetherRuntimePopupKind popupKind, NetherPlannedAction child) =>
        popupKind switch
        {
            NetherRuntimePopupKind.Event or NetherRuntimePopupKind.Recovery or NetherRuntimePopupKind.Treasure
                when child.Kind == NetherActionKind.SelectEventOption && IsExactEventAction(child) =>
                    child.ExpectedEffects.Any(effect => IsBattleEffect(effect.Kind))
                        ? NetherSessionStatus.Battle
                        : NetherSessionStatus.Play,
            NetherRuntimePopupKind.Shop when child.Kind == NetherActionKind.LeaveShop => NetherSessionStatus.Play,
            NetherRuntimePopupKind.Shop when child.Kind == NetherActionKind.BuyShopItem && IsExactShopBuy(child) =>
                NetherSessionStatus.Play,
            NetherRuntimePopupKind.CodeOffer when child.Kind == NetherActionKind.SelectCode && child.CodeId > 0 =>
                NetherSessionStatus.Play,
            NetherRuntimePopupKind.CodeOffer when child.Kind == NetherActionKind.ReloadCode =>
                NetherSessionStatus.Play,
            NetherRuntimePopupKind.CodeOffer when child.Kind == NetherActionKind.KeepCode =>
                NetherSessionStatus.Play,
            NetherRuntimePopupKind.CodeTransform when child.Kind == NetherActionKind.TransformCode
                && child.ReplaceCodeId > 0 => NetherSessionStatus.Play,
            NetherRuntimePopupKind.CodeOverflowReplace when child.Kind == NetherActionKind.CodeOverflowReplace
                && child.CodeId > 0 && child.ReplaceCodeId > 0 && child.CodeId != child.ReplaceCodeId =>
                NetherSessionStatus.Play,
            _ => NetherSessionStatus.Unknown,
        };

    private static NetherSessionStatus ResolveTerminal(
        NetherSessionStatus existingTerminal,
        NetherRuntimePopupKind popupKind,
        NetherPlannedAction child
    )
    {
        NetherSessionStatus intrinsic = GetTerminal(popupKind, child);
        return intrinsic == NetherSessionStatus.Play
            && existingTerminal == NetherSessionStatus.Battle
            && popupKind is NetherRuntimePopupKind.CodeOffer
                or NetherRuntimePopupKind.CodeTransform
                or NetherRuntimePopupKind.CodeOverflowReplace
            && child.Kind is NetherActionKind.SelectCode or NetherActionKind.ReloadCode
                or NetherActionKind.KeepCode or NetherActionKind.TransformCode
                or NetherActionKind.CodeOverflowReplace
                ? NetherSessionStatus.Battle
                : intrinsic;
    }

    private static bool CanUseTerminal(NetherSessionStatus existing, NetherSessionStatus next) =>
        existing is NetherSessionStatus.Wait or NetherSessionStatus.Unknown
        || existing == next;

    /// <summary>
    /// Route selection begins with a provisional Play terminal for every non-combat floor.
    /// The only packaged owned-modal flow that can refine that provisional value to Battle is
    /// a first exact Event/Recovery/Treasure option that itself contains the Battle effect.
    /// Keeping this narrow prevents a later stale popup or an unrelated child from rewriting
    /// an established transaction terminal.
    /// </summary>
    private static bool CanPromoteProvisionalInteractiveParent(
        NetherPlannedAction settlement,
        IReadOnlyList<NetherFloorPopupStage> stages,
        NetherRuntimePopupContext popup,
        NetherPlannedAction child,
        NetherSessionStatus terminal
    ) => stages.Count == 0
        && settlement.OwnedPopupKind == NetherRuntimePopupKind.None
        && settlement.OwnedPopupActionKind == NetherActionKind.None
        && settlement.ExpectedAfterStatus == NetherSessionStatus.Play
        && terminal == NetherSessionStatus.Battle
        && popup.Kind is NetherRuntimePopupKind.Event or NetherRuntimePopupKind.Recovery or NetherRuntimePopupKind.Treasure
        && child.Kind == NetherActionKind.SelectEventOption
        && child.ExpectedEffects.Any(effect => IsBattleEffect(effect.Kind));

    private static bool TryGetStages(NetherPlannedAction settlement, out List<NetherFloorPopupStage> stages)
    {
        stages = settlement.OwnedPopupStages?.ToList() ?? new List<NetherFloorPopupStage>();
        if (stages.Count != 0)
            return stages.All(IsWellFormedStage);

        // Older state-machine characterization fixtures may supply only scalar legacy fields.
        // Convert those to one stage before appending rather than silently dropping evidence.
        if (settlement.OwnedPopupKind == NetherRuntimePopupKind.None
            && settlement.OwnedPopupActionKind == NetherActionKind.None)
        {
            return true;
        }
        if (settlement.OwnedPopupKind == NetherRuntimePopupKind.None
            || settlement.OwnedPopupActionKind == NetherActionKind.None)
        {
            return false;
        }

        stages.Add(new NetherFloorPopupStage(
            settlement.OwnedPopupKind,
            settlement.OwnedPopupActionKind,
            OwnerGeneration: 0,
            Sequence: 0,
            settlement.ExpectedAfterStatus,
            settlement.OptionNumber,
            settlement.ExpectedEffects?.ToArray() ?? Array.Empty<NetherEffect>(),
            settlement.ContentId,
            settlement.ContentAmount,
            settlement.GoldCost,
            settlement.CodeId,
            settlement.ReplaceCodeId,
            DecisionEpoch: 0,
            TargetCharacterId: settlement.TargetCharacterId
        )
        {
            HasExpectedErosionDelta = settlement.HasExpectedErosionDelta,
            ItemId = settlement.ItemId,
            IsTreasureKey = settlement.IsTreasureKey,
            ExpectedErosionDelta = settlement.ExpectedErosionDelta,
            AlternateExpectedErosionDelta = settlement.AlternateExpectedErosionDelta,
            PreStageErosionPoint = settlement.PreStageErosionPoint,
            ActiveErosionAdditionModifierDelta = settlement.ActiveErosionAdditionModifierDelta,
            OptionalCategoryErosionAdditionModifierDelta = settlement.OptionalCategoryErosionAdditionModifierDelta,
            ProjectedErosion = settlement.ProjectedErosion,
            AlternateProjectedErosion = settlement.AlternateProjectedErosion,
            ProjectedHpDelta = settlement.ProjectedHpDelta,
            ProjectedNetherGold = settlement.ProjectedNetherGold,
            ProjectedTreasureKeys = settlement.ProjectedTreasureKeys,
            CommittedGoldMinimum = settlement.CommittedGoldMinimum,
            CommittedKeyMinimum = settlement.CommittedKeyMinimum,
            EventId = settlement.EventId,
            EventPartId = settlement.EventPartId,
            EventCommitment = settlement.EventCommitment,
            ShopProcurementCommitment = settlement.ShopProcurementCommitment,
        });
        return IsWellFormedStage(stages[0]);
    }

    private static bool TryCreateStage(
        NetherRuntimePopupContext popup,
        NetherPlannedAction child,
        NetherSessionStatus terminal,
        out NetherFloorPopupStage? stage
    )
    {
        stage = null;
        if (popup.OwnerAction != NetherActionKind.None
            && popup.OwnerAction != NetherActionKind.SelectFloor)
        {
            return false;
        }
        if (popup.OwnerGeneration < 0 || popup.Sequence < 0)
            return false;
        if (popup.TargetCharacterId < 0
            || child.TargetCharacterId < 0
            || (child.TargetCharacterId > 0 && child.TargetCharacterId != popup.TargetCharacterId))
        {
            return false;
        }

        stage = new NetherFloorPopupStage(
            popup.Kind,
            child.Kind,
            popup.OwnerGeneration,
            popup.Sequence,
            terminal,
            child.OptionNumber,
            child.ExpectedEffects?.ToArray() ?? Array.Empty<NetherEffect>(),
            child.ContentId,
            child.ContentAmount,
            child.GoldCost,
            child.CodeId,
            child.ReplaceCodeId,
            popup.DecisionEpoch,
            popup.TargetCharacterId
        )
        {
            HasExpectedErosionDelta = child.HasExpectedErosionDelta,
            ItemId = child.ItemId,
            IsTreasureKey = child.IsTreasureKey,
            ExpectedErosionDelta = child.ExpectedErosionDelta,
            AlternateExpectedErosionDelta = child.AlternateExpectedErosionDelta,
            PreStageErosionPoint = child.PreStageErosionPoint,
            ActiveErosionAdditionModifierDelta = child.ActiveErosionAdditionModifierDelta,
            OptionalCategoryErosionAdditionModifierDelta = child.OptionalCategoryErosionAdditionModifierDelta,
            ProjectedErosion = child.ProjectedErosion,
            AlternateProjectedErosion = child.AlternateProjectedErosion,
            ProjectedHpDelta = child.ProjectedHpDelta,
            ProjectedNetherGold = child.ProjectedNetherGold,
            ProjectedTreasureKeys = child.ProjectedTreasureKeys,
            CommittedGoldMinimum = child.CommittedGoldMinimum,
            CommittedKeyMinimum = child.CommittedKeyMinimum,
            EventId = child.EventId,
            EventPartId = child.EventPartId,
            EventCommitment = child.EventCommitment,
            ShopProcurementCommitment = child.ShopProcurementCommitment,
        };
        return IsWellFormedStage(stage);
    }

    private static bool IsWellFormedStage(NetherFloorPopupStage? stage)
    {
        if (stage == null || stage.PopupKind == NetherRuntimePopupKind.None
            || stage.ActionKind == NetherActionKind.None
            || stage.ExpectedAfterStatus == NetherSessionStatus.Unknown
            || stage.PreStageErosionPoint < 0)
        {
            return false;
        }

        NetherPlannedAction child = new(stage.ActionKind)
        {
            OptionNumber = stage.OptionNumber,
            TargetCharacterId = stage.TargetCharacterId,
            ExpectedEffects = stage.ExpectedEffects,
            HasExpectedErosionDelta = stage.HasExpectedErosionDelta,
            ExpectedErosionDelta = stage.ExpectedErosionDelta,
            AlternateExpectedErosionDelta = stage.AlternateExpectedErosionDelta,
            PreStageErosionPoint = stage.PreStageErosionPoint,
            ActiveErosionAdditionModifierDelta = stage.ActiveErosionAdditionModifierDelta,
            OptionalCategoryErosionAdditionModifierDelta = stage.OptionalCategoryErosionAdditionModifierDelta,
            ProjectedErosion = stage.ProjectedErosion,
            AlternateProjectedErosion = stage.AlternateProjectedErosion,
            ProjectedHpDelta = stage.ProjectedHpDelta,
            ProjectedNetherGold = stage.ProjectedNetherGold,
            ProjectedTreasureKeys = stage.ProjectedTreasureKeys,
            CommittedGoldMinimum = stage.CommittedGoldMinimum,
            CommittedKeyMinimum = stage.CommittedKeyMinimum,
            ContentId = stage.ContentId,
            ItemId = stage.ItemId,
            IsTreasureKey = stage.IsTreasureKey,
            ContentAmount = stage.ContentAmount,
            GoldCost = stage.GoldCost,
            CodeId = stage.CodeId,
            ReplaceCodeId = stage.ReplaceCodeId,
            EventId = stage.EventId,
            EventPartId = stage.EventPartId,
            EventFloorId = stage.EventCommitment?.FloorId ?? 0,
            EventNodeId = stage.EventCommitment?.NodeId ?? 0,
            EventCommitment = stage.EventCommitment,
            ShopProcurementCommitment = stage.ShopProcurementCommitment,
        };
        NetherSessionStatus intrinsic = GetTerminal(stage.PopupKind, child);
        return intrinsic == stage.ExpectedAfterStatus
            || (intrinsic == NetherSessionStatus.Play
                && stage.ExpectedAfterStatus == NetherSessionStatus.Battle
                && stage.PopupKind is NetherRuntimePopupKind.CodeOffer
                    or NetherRuntimePopupKind.CodeTransform
                    or NetherRuntimePopupKind.CodeOverflowReplace
                && stage.ActionKind is NetherActionKind.SelectCode or NetherActionKind.ReloadCode
                    or NetherActionKind.KeepCode or NetherActionKind.TransformCode
                    or NetherActionKind.CodeOverflowReplace);
    }

    private static bool CanAppend(
        NetherPlannedAction ownerParent,
        IReadOnlyList<NetherFloorPopupStage> stages,
        NetherFloorPopupStage next
    )
    {
        if (stages.Count == 0)
            return true;

        NetherFloorPopupStage previous = stages[^1];
        // A multi-stage production flow has a stamped owner tuple.  Zero is tolerated only
        // for one isolated legacy-stage fixture; it cannot safely grow into a live sequence.
        if (previous.OwnerGeneration <= 0 || previous.Sequence <= 0
            || next.OwnerGeneration <= 0 || next.Sequence <= 0
            || next.OwnerGeneration != previous.OwnerGeneration
            || !HasMonotonicStageIdentity(previous, next))
        {
            return false;
        }

        if (next.ExpectedAfterStatus != previous.ExpectedAfterStatus)
            return false;

        CodeFlowRequirements requirements = GetCodeFlowRequirements(stages);
        if (requirements.Invalid)
            return false;

        // Inside a CodeOffer reload run, the only legal continuation is the same popup
        // instance advancing its decision epoch until a SelectCode/KeepCode terminal.
        if (previous.PopupKind == NetherRuntimePopupKind.CodeOffer
            && previous.ActionKind == NetherActionKind.ReloadCode)
        {
            if (next.PopupKind != NetherRuntimePopupKind.CodeOffer
                || next.Sequence != previous.Sequence
                || next.ActionKind is not (NetherActionKind.ReloadCode or NetherActionKind.SelectCode or NetherActionKind.KeepCode))
            {
                return false;
            }
        }

        bool hasEventStage = stages.Any(stage => stage.ActionKind == NetherActionKind.SelectEventOption);
        NetherFloorPopupStage? lastEventStage = stages.LastOrDefault(stage => stage.ActionKind == NetherActionKind.SelectEventOption);
        bool hasRouletteEvent = stages.Any(stage =>
            stage.ActionKind == NetherActionKind.SelectEventOption
            && stage.ExpectedEffects.Any(effect => effect.Kind == NetherEffectKind.ToRoulette));
        int transformStages = stages.Count(stage => stage.PopupKind == NetherRuntimePopupKind.CodeTransform
            && stage.ActionKind == NetherActionKind.TransformCode);
        int completedOfferChains = stages.Count(stage => stage.PopupKind == NetherRuntimePopupKind.CodeOffer
            && stage.ActionKind is NetherActionKind.SelectCode or NetherActionKind.KeepCode);
        bool hasCodeOfferStage = stages.Any(stage => stage.PopupKind == NetherRuntimePopupKind.CodeOffer);

        // Multi-round Roulette (ContinueGambleRound): allow monotonic subsequent Event stages
        // after a prior ToRoulette Event stage.
        if (next.ActionKind == NetherActionKind.SelectEventOption)
        {
            return hasRouletteEvent
                && lastEventStage != null
                && next.Sequence > lastEventStage.Sequence;
        }

        if (next.PopupKind == NetherRuntimePopupKind.CodeTransform)
        {
            return requirements.Transform
                && transformStages == 0
                && !hasCodeOfferStage
                && next.ActionKind == NetherActionKind.TransformCode
                && next.ReplaceCodeId > 0;
        }

        if (next.PopupKind == NetherRuntimePopupKind.CodeOverflowReplace)
        {
            return next.ActionKind == NetherActionKind.CodeOverflowReplace
                && next.CodeId > 0
                && next.ReplaceCodeId > 0
                && next.CodeId != next.ReplaceCodeId
                && stages.All(stage => stage.PopupKind != NetherRuntimePopupKind.CodeOverflowReplace);
        }

        if (next.PopupKind == NetherRuntimePopupKind.CodeOffer)
        {
            bool offerAllowedByEvent = requirements.MandatoryOfferCount > 0 || requirements.AllowsOptionalOffer;
            if (hasEventStage && !offerAllowedByEvent)
                return false;
            if (requirements.Transform && transformStages != 1)
                return false;
            if (completedOfferChains >= 2)
                return false;
            // After a terminal SelectCode/KeepCode, a second CodeOffer chain must be a distinct
            // popup instance (strictly higher Sequence) rather than reopening the finished offer.
            if (previous.PopupKind == NetherRuntimePopupKind.CodeOffer
                && previous.ActionKind is NetherActionKind.SelectCode or NetherActionKind.KeepCode
                && next.Sequence <= previous.Sequence)
            {
                return false;
            }
            return next.ActionKind is NetherActionKind.ReloadCode
                or NetherActionKind.SelectCode
                or NetherActionKind.KeepCode;
        }

        return false;
    }

    private static bool HasMonotonicStageIdentity(
        NetherFloorPopupStage previous,
        NetherFloorPopupStage next
    )
    {
        if (next.Sequence > previous.Sequence)
            return next.DecisionEpoch == 0;

        // RerollAsync preserves the same CodeOffer instance/registration.  Only the bridge's
        // post-task authoritative refresh can advance an epoch on that exact owner tuple.
        return next.Sequence == previous.Sequence
            && previous.PopupKind == NetherRuntimePopupKind.CodeOffer
            && next.PopupKind == NetherRuntimePopupKind.CodeOffer
            && next.DecisionEpoch > previous.DecisionEpoch;
    }

    private static CodeFlowRequirements GetCodeFlowRequirements(
        IEnumerable<NetherFloorPopupStage> stages
    )
    {
        NetherFloorPopupStage[] stageList = stages.ToArray();
        NetherEffect[] effects = stageList
            .Where(stage => stage.ActionKind == NetherActionKind.SelectEventOption)
            .SelectMany(stage => stage.ExpectedEffects)
            .ToArray();
        int transform = effects.Count(effect => effect.Kind == NetherEffectKind.AbyssCodeTransform);
        int offer = effects.Count(effect => effect.Kind == NetherEffectKind.AbyssCodeOffer);
        // On Nether2, floor-entry difficulty erosion can cross a 100%-multiple peak before a
        // non-Erosion Event/Recovery/Treasure popup opens, causing a post-floor Happening CodeOffer.
        // Nether1 never enters an interactive popup at >= 100 erosion (100 is Lose).
        bool allowsOptionalOffer = effects.Any(effect => CanOptionallyTriggerCodeOffer(effect.Kind))
            || stageList.Any(stage => stage.ActionKind == NetherActionKind.SelectEventOption
                && stage.PreStageErosionPoint >= 100);
        return new CodeFlowRequirements(
            Transform: transform == 1,
            MandatoryOfferCount: offer,
            AllowsOptionalOffer: allowsOptionalOffer,
            Invalid: transform > 1 || offer > 2
        );
    }

    private static bool HasRequiredCodeFlowStages(IReadOnlyList<NetherFloorPopupStage> stages)
    {
        CodeFlowRequirements requirements = GetCodeFlowRequirements(stages);
        if (requirements.Invalid || !HasTerminalSelectionAfterEveryReload(stages))
            return false;

        int firstEventIndex = -1;
        int transformIndex = -1;
        int firstOfferIndex = -1;
        int transformCount = 0;
        int offerChains = 0;
        for (int index = 0; index < stages.Count; index++)
        {
            NetherFloorPopupStage stage = stages[index];
            if (stage.ActionKind == NetherActionKind.SelectEventOption && firstEventIndex < 0)
                firstEventIndex = index;
            if (stage.PopupKind == NetherRuntimePopupKind.CodeTransform)
            {
                if (stage.ActionKind != NetherActionKind.TransformCode || stage.ReplaceCodeId <= 0)
                    return false;
                transformCount++;
                transformIndex = index;
            }
            if (stage.PopupKind == NetherRuntimePopupKind.CodeOffer)
            {
                if (firstOfferIndex < 0)
                    firstOfferIndex = index;
                if (stage.ActionKind is NetherActionKind.SelectCode or NetherActionKind.KeepCode)
                    offerChains++;
            }
        }

        if (requirements.Transform != (transformCount == 1))
            return false;
        if (requirements.Transform && transformIndex <= firstEventIndex)
            return false;
        if (firstEventIndex >= 0)
        {
            if (requirements.MandatoryOfferCount > 0 && offerChains < requirements.MandatoryOfferCount)
                return false;
            if (requirements.MandatoryOfferCount == 0 && !requirements.AllowsOptionalOffer && offerChains > 0)
                return false;
        }
        if (offerChains > 0
            && firstOfferIndex >= 0
            && (firstOfferIndex <= firstEventIndex || requirements.Transform && firstOfferIndex <= transformIndex))
        {
            return false;
        }
        return true;
    }

    private static bool IsExactEventAction(NetherPlannedAction action) =>
        action.OptionNumber > 0
        && action.ExpectedEffects != null
        && action.ExpectedEffects.Count > 0
        && !HasDuplicateEffectKeys(action.ExpectedEffects)
        && (action.EventId == 0 && action.EventPartId == 0
                && action.EventFloorId == 0 && action.EventNodeId == 0
                && action.EventCommitment == null
            || action.EventId > 0 && action.EventPartId > 0
                && action.EventFloorId > 0 && action.EventNodeId > 0
                && action.EventCommitment is NetherEventCommitment commitment
                && commitment.IsValid
                && commitment.FloorId == action.EventFloorId
                && commitment.NodeId == action.EventNodeId
                && commitment.Matches(new NetherEventOption(
                    action.OptionNumber,
                    action.ExpectedEffects
                )
                {
                    EventId = action.EventId,
                    EventPartId = action.EventPartId,
                    FloorId = action.EventFloorId,
                    NodeId = action.EventNodeId,
                    ProjectedErosion = action.ProjectedErosion,
                    AlternateProjectedErosion = action.AlternateProjectedErosion,
                    ProjectedHpDelta = action.ProjectedHpDelta,
                    ProjectedNetherGold = action.ProjectedNetherGold,
                    ProjectedTreasureKeys = action.ProjectedTreasureKeys,
                    CommittedGoldMinimum = action.CommittedGoldMinimum,
                    CommittedKeyMinimum = action.CommittedKeyMinimum,
                    BattleEvidence = commitment.Battle,
                    RewardEvidence = commitment.Reward,
                    PartialDeathEligibility = commitment.PartialDeathEligibility,
                    AllowsPartialActiveDeaths = commitment.AllowsPartialActiveDeaths,
                    RankFiveKeyProcurementCommitment = commitment.RankFiveKeyProcurementCommitment,
                    RankFiveTreasureObjective = commitment.RankFiveTreasureObjective,
                }))
        && action.ExpectedEffects.All(effect => effect != null
            && effect.Known
            && effect.ContentKnown
            && effect.Kind != NetherEffectKind.Unknown
            && effect.Amount >= 0
            && (effect.Kind != NetherEffectKind.Item || effect.ContentId > 0));

    private static bool HasDuplicateEffectKeys(IReadOnlyList<NetherEffect> effects)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (NetherEffect effect in effects)
        {
            if (effect == null)
                return true;
            string key = effect.Kind switch
            {
                NetherEffectKind.Item => "item:" + effect.ContentId,
                NetherEffectKind.AbyssCodeTransform => "code-transform",
                NetherEffectKind.AbyssCodeOffer => "code-offer",
                _ => "effect:" + (int)effect.Kind,
            };
            if (!keys.Add(key))
                return true;
        }
        return false;
    }

    private static bool IsExactShopBuy(NetherPlannedAction action) =>
        action.ContentId > 0
        && action.ContentAmount > 0
        && action.GoldCost >= 0
        && (action.ShopProcurementCommitment == null
            || action.ShopProcurementCommitment.IsValid
                && (!action.ShopProcurementCommitment.RequiresRankFiveKey
                    || action.ShopProcurementCommitment.KeyContentId == action.ContentId
                        && action.ShopProcurementCommitment.KeyCost == action.GoldCost)
                && (!action.ShopProcurementCommitment.RequiresRankFiveBag
                    || action.ShopProcurementCommitment.BagContentId == action.ContentId
                        && action.ShopProcurementCommitment.BagCost == action.GoldCost));
}
