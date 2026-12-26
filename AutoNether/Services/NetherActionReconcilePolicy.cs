#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Interprets a completed read-only Nether refresh after a native controller invocation.
/// It deliberately recognizes only action-specific server-owned postconditions.  Anything
/// else is ambiguous, so the controller pauses instead of replaying a non-idempotent action.
/// </summary>
internal static class NetherActionReconcilePolicy
{
    public static NetherActionOutcome Evaluate(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        if (before == null)
            throw new ArgumentNullException(nameof(before));
        if (after == null)
            throw new ArgumentNullException(nameof(after));

        return action.Kind switch
        {
            NetherActionKind.StartRun => EvaluateRunStart(action, before, after),
            NetherActionKind.SelectFloor => EvaluateFloor(action, before, after),
            NetherActionKind.SelectEventOption => EvaluateEvent(action, before, after),
            NetherActionKind.BuyShopItem => EvaluateShopBuy(action, before, after),
            NetherActionKind.LeaveShop => UnchangedOrAmbiguous(before, after),
            NetherActionKind.SelectCode => EvaluateCodeSelect(action, before, after),
            NetherActionKind.ReloadCode => EvaluateCodeReload(before, after),
            NetherActionKind.KeepCode => EvaluateCodeKeep(before, after),
            NetherActionKind.TransformCode => EvaluateCodeTransform(action, before, after),
            NetherActionKind.CodeOverflowReplace => EvaluateCodeOverflowReplace(action, before, after),
            NetherActionKind.Continue => EvaluateContinue(action, before, after),
            NetherActionKind.BattleSettlement => EvaluateBattleSettlement(action, before, after),
            NetherActionKind.FinishAtCheckpoint => after.Status == NetherSessionStatus.Clear
                || after.Status == NetherSessionStatus.Lose
                    ? NetherActionOutcome.Applied
                    : UnchangedOrAmbiguous(before, after),
            NetherActionKind.SelectReturnItems => after.LockReward < before.LockReward
                || AcquiredItemsChanged(before, after)
                    ? NetherActionOutcome.Applied
                    : UnchangedOrAmbiguous(before, after),
            _ => NetherActionOutcome.Ambiguous,
        };
    }

    private static NetherActionOutcome EvaluateRunStart(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        if (action.ExpectedBeforeStatus != NetherSessionStatus.NotPlayed
            || action.ExpectedAfterStatus != NetherSessionStatus.Play
            || before.Status != NetherSessionStatus.NotPlayed)
        {
            return NetherActionOutcome.Ambiguous;
        }

        if (after.Status == NetherSessionStatus.NotPlayed
            && after.Fingerprint == before.Fingerprint)
        {
            return NetherActionOutcome.NotApplied;
        }

        return after.Status == NetherSessionStatus.Play
            && after.FloorLevel == action.FloorLevel
            ? NetherActionOutcome.Applied
            : NetherActionOutcome.Ambiguous;
    }

    private static NetherActionOutcome EvaluateFloor(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        if (action.FloorId <= 0
            || action.ExpectedBeforeStatus == NetherSessionStatus.Unknown
            || action.ExpectedAfterStatus == NetherSessionStatus.Unknown
            || before.Status != action.ExpectedBeforeStatus)
        {
            return NetherActionOutcome.Ambiguous;
        }

        if (after.CurrentFloorId != action.FloorId || after.Status != action.ExpectedAfterStatus)
            return UnchangedOrAmbiguous(before, after);

        // A direct combat parent has no owned modal.  Once a popup was observed, the one
        // SelectFloor parent is instead a composed transaction: accepting the floor/status
        // alone would turn a wrong option, cost, or resource result into a false Applied.
        // Multiple popup stages belong to the same parent (Event -> Code Offer), so every
        // stage must prove its exact effect from the one final GET snapshot.
        IReadOnlyList<NetherFloorPopupStage> stages = action.OwnedPopupStages
            ?? Array.Empty<NetherFloorPopupStage>();
        if (stages.Count != 0)
        {
            int reloadStageCount = 0;
            bool hasCodeTerminal = false;
            foreach (NetherFloorPopupStage stage in stages)
            {
                if (stage == null || stage.ExpectedAfterStatus != action.ExpectedAfterStatus)
                    return NetherActionOutcome.Ambiguous;

                if (stage.PopupKind == NetherRuntimePopupKind.CodeOffer
                    && stage.ActionKind == NetherActionKind.ReloadCode)
                {
                    try
                    {
                        reloadStageCount = checked(reloadStageCount + 1);
                    }
                    catch (OverflowException)
                    {
                        return NetherActionOutcome.Ambiguous;
                    }
                }

                if (stage.PopupKind == NetherRuntimePopupKind.CodeOffer
                    && (stage.ActionKind == NetherActionKind.SelectCode
                        || stage.ActionKind == NetherActionKind.KeepCode))
                {
                    hasCodeTerminal = true;
                }
            }

            // Every retained Reload was individually proven by the live epoch coordinator,
            // but the only authority snapshot is the final GET.  Verify their aggregate
            // resource delta once; applying before-1 to each stage would reject a valid
            // [Reload, Reload, Select] chain against its one final snapshot.  A terminal
            // Select/Keep must prove the same arithmetic even when it retained zero Reload
            // stages: otherwise a direct terminal could accept an unrelated ticket decrement.
            if (hasCodeTerminal)
            {
                try
                {
                    if (before.CodeReloadCount < reloadStageCount
                        || after.CodeReloadCount != checked(before.CodeReloadCount - reloadStageCount))
                    {
                        return UnchangedOrAmbiguous(before, after);
                    }
                }
                catch (OverflowException)
                {
                    return NetherActionOutcome.Ambiguous;
                }
            }

            NetherActionOutcome codeStages = EvaluateOwnedCodeStages(stages, before, after);
            if (codeStages != NetherActionOutcome.Applied)
                return codeStages;

            var eventStages = new List<NetherFloorPopupStage>();
            foreach (NetherFloorPopupStage stage in stages)
            {
                if (stage.PopupKind is NetherRuntimePopupKind.CodeOffer
                    or NetherRuntimePopupKind.CodeTransform
                    or NetherRuntimePopupKind.CodeOverflowReplace)
                {
                    continue;
                }
                if (stage.PopupKind is NetherRuntimePopupKind.Event
                    or NetherRuntimePopupKind.Recovery
                    or NetherRuntimePopupKind.Treasure
                    && stage.ActionKind == NetherActionKind.SelectEventOption)
                {
                    eventStages.Add(stage);
                    continue;
                }
                NetherActionOutcome outcome = EvaluateOwnedFloorStage(stage, before, after);
                if (outcome != NetherActionOutcome.Applied)
                    return outcome;
            }
            if (eventStages.Count == 1)
            {
                NetherActionOutcome eventOutcome = EvaluateOwnedFloorStage(eventStages[0], before, after);
                if (eventOutcome != NetherActionOutcome.Applied)
                    return eventOutcome;
            }
            else if (eventStages.Count > 1)
            {
                NetherActionOutcome eventOutcome = EvaluateAggregatedEventStages(eventStages, before, after);
                if (eventOutcome != NetherActionOutcome.Applied)
                    return eventOutcome;
            }
            return NetherActionOutcome.Applied;
        }

        if (action.OwnedPopupKind == NetherRuntimePopupKind.None)
            return NetherActionOutcome.Applied;

        return action.OwnedPopupKind switch
        {
            NetherRuntimePopupKind.Event or NetherRuntimePopupKind.Recovery or NetherRuntimePopupKind.Treasure
                when action.OwnedPopupActionKind == NetherActionKind.SelectEventOption =>
                    EvaluateEventEffects(
                        action,
                        before,
                        after,
                        allowSaturatedHealNoOp: true,
                        allowNether2FloorEntryErosion: true
                    ),
            NetherRuntimePopupKind.Shop when action.OwnedPopupActionKind == NetherActionKind.LeaveShop =>
                NetherActionOutcome.Applied,
            NetherRuntimePopupKind.Shop when action.OwnedPopupActionKind == NetherActionKind.BuyShopItem =>
                EvaluateShopBuy(action, before, after),
            NetherRuntimePopupKind.CodeOffer when action.OwnedPopupActionKind == NetherActionKind.SelectCode =>
                EvaluateCodeSelect(action, before, after),
            NetherRuntimePopupKind.CodeOffer when action.OwnedPopupActionKind == NetherActionKind.ReloadCode =>
                EvaluateCodeReload(before, after),
            NetherRuntimePopupKind.CodeOffer when action.OwnedPopupActionKind == NetherActionKind.KeepCode =>
                EvaluateCodeKeep(before, after),
            NetherRuntimePopupKind.CodeOverflowReplace when action.OwnedPopupActionKind == NetherActionKind.CodeOverflowReplace =>
                EvaluateCodeOverflowReplace(action, before, after),
            _ => NetherActionOutcome.Ambiguous,
        };
    }

    private static NetherActionOutcome EvaluateOwnedFloorStage(
        NetherFloorPopupStage stage,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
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
        return stage.PopupKind switch
        {
            NetherRuntimePopupKind.Event or NetherRuntimePopupKind.Recovery or NetherRuntimePopupKind.Treasure
                when stage.ActionKind == NetherActionKind.SelectEventOption =>
                    EvaluateEventEffects(
                        child,
                        before,
                        after,
                        allowSaturatedHealNoOp: true,
                        allowNether2FloorEntryErosion: true
                    ),
            NetherRuntimePopupKind.Shop when stage.ActionKind == NetherActionKind.LeaveShop =>
                NetherActionOutcome.Applied,
            NetherRuntimePopupKind.Shop when stage.ActionKind == NetherActionKind.BuyShopItem =>
                EvaluateShopBuy(child, before, after),
            NetherRuntimePopupKind.CodeOffer when stage.ActionKind == NetherActionKind.SelectCode =>
                EvaluateCodeSelectPortfolio(child, before, after),
            NetherRuntimePopupKind.CodeOffer when stage.ActionKind == NetherActionKind.ReloadCode =>
                EvaluateCodeReload(before, after),
            // Reload consumption is aggregated by the parent transaction.  Keep itself proves
            // only that the original portfolio survived that cancel sequence unchanged.
            NetherRuntimePopupKind.CodeOffer when stage.ActionKind == NetherActionKind.KeepCode =>
                EvaluateCodeKeepPortfolio(before, after),
            NetherRuntimePopupKind.CodeTransform when stage.ActionKind == NetherActionKind.TransformCode =>
                EvaluateCodeTransform(child, before, after),
            NetherRuntimePopupKind.CodeOverflowReplace when stage.ActionKind == NetherActionKind.CodeOverflowReplace =>
                EvaluateCodeOverflowReplace(child, before, after),
            _ => NetherActionOutcome.Ambiguous,
        };
    }

    private static NetherActionOutcome EvaluateEvent(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        return EvaluateEventEffects(action, before, after, allowSaturatedHealNoOp: false, allowNether2FloorEntryErosion: false);
    }

    private static NetherActionOutcome EvaluateAggregatedEventStages(
        IReadOnlyList<NetherFloorPopupStage> eventStages,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        var aggregatedEffects = new List<NetherEffect>();
        bool allHaveErosionDelta = true;
        bool hasAnyAlternateErosionDelta = false;
        bool primaryChainValid = true;
        bool alternateChainValid = true;
        int totalErosionDelta = 0;
        int alternateTotalErosionDelta = 0;
        bool allowPartialActiveDeaths = false;
        if (!TryResolveStageEntryErosion(
                before,
                eventStages[0].PreStageErosionPoint,
                eventStages[0].ActiveErosionAdditionModifierDelta,
                eventStages[0].OptionalCategoryErosionAdditionModifierDelta,
                allowNether2FloorEntryErosion: true,
                out int effectiveBeforeErosion
            ))
        {
            return NetherActionOutcome.Ambiguous;
        }

        for (int index = 0; index < eventStages.Count; index++)
        {
            NetherFloorPopupStage stage = eventStages[index];
            if (stage.PreStageErosionPoint < 0)
                return NetherActionOutcome.Ambiguous;
            if (index > 0
                && stage.PreStageErosionPoint is int nextPreErosion
                && eventStages[index - 1].HasExpectedErosionDelta)
            {
                NetherFloorPopupStage previousStage = eventStages[index - 1];
                bool matchesPrimary = nextPreErosion == previousStage.ProjectedErosion;
                bool matchesAlternate = previousStage.AlternateProjectedErosion.HasValue
                    ? nextPreErosion == previousStage.AlternateProjectedErosion.Value
                    : matchesPrimary;
                if (!matchesPrimary && !matchesAlternate)
                    return NetherActionOutcome.Ambiguous;
                if (!matchesPrimary)
                    primaryChainValid = false;
                if (!matchesAlternate)
                    alternateChainValid = false;
                if (!primaryChainValid && !alternateChainValid)
                    return NetherActionOutcome.Ambiguous;
            }
            if (stage.OptionNumber <= 0
                || stage.ExpectedEffects == null
                || stage.ExpectedEffects.Count == 0
                || stage.ExpectedEffects.Any(effect => effect == null
                    || !effect.Known
                    || !effect.ContentKnown
                    || effect.Kind == NetherEffectKind.Unknown
                    || effect.Amount < 0)
                || stage.TargetCharacterId < 0)
            {
                return NetherActionOutcome.Ambiguous;
            }
            if ((stage.EventId != 0
                    || stage.EventPartId != 0
                    || stage.EventCommitment != null)
                && (stage.EventId <= 0
                    || stage.EventPartId <= 0
                    || stage.EventCommitment is not NetherEventCommitment commitment
                    || !commitment.IsValid
                    || !commitment.Matches(new NetherEventOption(
                        stage.OptionNumber,
                        stage.ExpectedEffects
                    )
                    {
                        EventId = stage.EventId,
                        EventPartId = stage.EventPartId,
                        FloorId = commitment.FloorId,
                        NodeId = commitment.NodeId,
                        ProjectedErosion = stage.ProjectedErosion,
                        AlternateProjectedErosion = stage.AlternateProjectedErosion,
                        ProjectedHpDelta = stage.ProjectedHpDelta,
                        ProjectedNetherGold = stage.ProjectedNetherGold,
                        ProjectedTreasureKeys = stage.ProjectedTreasureKeys,
                        CommittedGoldMinimum = stage.CommittedGoldMinimum,
                        CommittedKeyMinimum = stage.CommittedKeyMinimum,
                        BattleEvidence = commitment.Battle,
                        RewardEvidence = commitment.Reward,
                        PartialDeathEligibility = commitment.PartialDeathEligibility,
                        AllowsPartialActiveDeaths = commitment.AllowsPartialActiveDeaths,
                        RankFiveKeyProcurementCommitment = commitment.RankFiveKeyProcurementCommitment,
                        RankFiveTreasureObjective = commitment.RankFiveTreasureObjective,
                    })))
            {
                return NetherActionOutcome.Ambiguous;
            }
            if (stage.HasExpectedErosionDelta)
            {
                try
                {
                    totalErosionDelta = checked(totalErosionDelta + stage.ExpectedErosionDelta);
                    if (stage.AlternateExpectedErosionDelta.HasValue)
                    {
                        hasAnyAlternateErosionDelta = true;
                        alternateTotalErosionDelta = checked(
                            alternateTotalErosionDelta + stage.AlternateExpectedErosionDelta.Value
                        );
                    }
                    else
                    {
                        alternateTotalErosionDelta = checked(
                            alternateTotalErosionDelta + stage.ExpectedErosionDelta
                        );
                    }
                }
                catch (OverflowException)
                {
                    return NetherActionOutcome.Ambiguous;
                }
            }
            else
            {
                allHaveErosionDelta = false;
            }
            if (stage.EventCommitment?.AllowsPartialActiveDeaths == true
                && stage.EventCommitment.PartialDeathEligibility is NetherInteractivePartialDeathEligibility partial
                && (partial.AllowsTreasureHpPayment || partial.AllowsHpPaidEventKey))
            {
                allowPartialActiveDeaths = true;
            }
            aggregatedEffects.AddRange(stage.ExpectedEffects);
        }

        if (!primaryChainValid
            && (!allHaveErosionDelta || !hasAnyAlternateErosionDelta || !alternateChainValid))
        {
            return NetherActionOutcome.Ambiguous;
        }
        int resolvedPrimaryErosionDelta = primaryChainValid
            ? totalErosionDelta
            : alternateTotalErosionDelta;
        int? resolvedAlternateErosionDelta = allHaveErosionDelta
            && primaryChainValid
            && hasAnyAlternateErosionDelta
            && alternateChainValid
            && alternateTotalErosionDelta != totalErosionDelta
                ? alternateTotalErosionDelta
                : null;

        return EvaluateEventEffectsCore(
            aggregatedEffects,
            hasExpectedErosionDelta: allHaveErosionDelta,
            expectedErosionDelta: resolvedPrimaryErosionDelta,
            alternateExpectedErosionDelta: resolvedAlternateErosionDelta,
            effectiveBeforeErosion: effectiveBeforeErosion,
            eventCommitment: null,
            allowSaturatedHealNoOp: true,
            allowPartialActiveDeathsOverride: allowPartialActiveDeaths,
            before,
            after
        );
    }

    private static bool MatchesExpectedGold(
        int actualGold,
        int expectedGold,
        bool hasOpaqueOrRoulette,
        bool hasGoldRatio
    )
    {
        if (hasGoldRatio)
        {
            return hasOpaqueOrRoulette
                ? actualGold >= expectedGold - 1
                : Math.Abs(actualGold - expectedGold) <= 1;
        }
        return hasOpaqueOrRoulette
            ? actualGold >= expectedGold
            : actualGold == expectedGold;
    }

    private static NetherActionOutcome EvaluateEventEffects(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after,
        bool allowSaturatedHealNoOp = false,
        bool allowNether2FloorEntryErosion = false
    )
    {
        if (action.OptionNumber <= 0
            || action.ExpectedEffects == null
            || action.ExpectedEffects.Count == 0
            || action.ExpectedEffects.Any(effect => effect == null
                || !effect.Known
                || !effect.ContentKnown
                || effect.Kind == NetherEffectKind.Unknown
                || effect.Amount < 0))
        {
            return NetherActionOutcome.Ambiguous;
        }
        if ((action.EventId != 0
                || action.EventPartId != 0
                || action.EventFloorId != 0
                || action.EventNodeId != 0
                || action.EventCommitment != null)
            && (action.EventId <= 0
                || action.EventPartId <= 0
                || action.EventFloorId <= 0
                || action.EventNodeId <= 0
                || action.EventCommitment is not NetherEventCommitment commitment
                || !commitment.IsValid
                || commitment.FloorId != action.EventFloorId
                || commitment.NodeId != action.EventNodeId
                || !commitment.Matches(new NetherEventOption(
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
                })))
        {
            return NetherActionOutcome.Ambiguous;
        }
        if (action.TargetCharacterId < 0)
            return NetherActionOutcome.Ambiguous;
        if (!TryResolveStageEntryErosion(
                before,
                action.PreStageErosionPoint,
                action.ActiveErosionAdditionModifierDelta,
                action.OptionalCategoryErosionAdditionModifierDelta,
                allowNether2FloorEntryErosion,
                out int effectiveBeforeErosion
            ))
        {
            return NetherActionOutcome.Ambiguous;
        }

        return EvaluateEventEffectsCore(
            action.ExpectedEffects,
            action.HasExpectedErosionDelta,
            action.ExpectedErosionDelta,
            action.AlternateExpectedErosionDelta,
            effectiveBeforeErosion,
            action.EventCommitment,
            allowSaturatedHealNoOp,
            allowPartialActiveDeathsOverride: false,
            before,
            after
        );
    }

    private static bool TryResolveStageEntryErosion(
        NetherSnapshot before,
        int? preStageErosionPoint,
        int? activeAdditionModifierDelta,
        int? optionalCategoryAdditionModifierDelta,
        bool allowNether2FloorEntryErosion,
        out int effectiveBeforeErosion
    )
    {
        effectiveBeforeErosion = before.ErosionPoint;
        if (!preStageErosionPoint.HasValue)
            return true;
        if (preStageErosionPoint.Value < 0 || before.ErosionPoint < 0)
            return false;
        if (preStageErosionPoint.Value == before.ErosionPoint)
            return true;
        if (!allowNether2FloorEntryErosion)
            return false;
        if (!Nether2FloorEntryErosionPolicy.IsValidEntryErosion(
                before.RunKind,
                before.ErosionPoint,
                before.DifficultyErosionBonus,
                activeAdditionModifierDelta,
                preStageErosionPoint.Value,
                optionalCategoryAdditionModifierDelta
            ))
        {
            return false;
        }
        effectiveBeforeErosion = preStageErosionPoint.Value;
        return true;
    }

    private static NetherActionOutcome EvaluateEventEffectsCore(
        IReadOnlyList<NetherEffect> expectedEffects,
        bool hasExpectedErosionDelta,
        int expectedErosionDelta,
        int? alternateExpectedErosionDelta,
        int effectiveBeforeErosion,
        NetherEventCommitment? eventCommitment,
        bool allowSaturatedHealNoOp,
        bool allowPartialActiveDeathsOverride,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        try
        {
            bool hasOpaqueLottery = expectedEffects.Any(effect =>
                effect.Kind == NetherEffectKind.OpaqueLotteryReward);
            bool hasOpaqueOrRoulette = hasOpaqueLottery
                || expectedEffects.Any(effect => effect.Kind == NetherEffectKind.ToRoulette);
            bool hasGoldRatio = expectedEffects.Any(effect =>
                effect.Kind == NetherEffectKind.SubNetherGoldRatio);
            if (eventCommitment is NetherEventCommitment exactCommitment)
            {
                bool goldOk = exactCommitment.ProjectedNetherGold is int projectedGold
                    && MatchesExpectedGold(after.NetherGold, projectedGold, hasOpaqueOrRoulette, hasGoldRatio);
                bool keysOk = exactCommitment.ProjectedTreasureKeys is int projectedKeys
                    && (hasOpaqueLottery
                        ? after.TreasureKeyCount >= projectedKeys
                        : after.TreasureKeyCount == projectedKeys);
                if (!goldOk || !keysOk)
                    return UnchangedOrAmbiguous(before, after);
            }

            int erosionDelta = hasExpectedErosionDelta
                ? expectedErosionDelta
                : expectedEffects.Sum(effect => effect.Kind switch
                {
                    NetherEffectKind.Erosion => effect.Amount,
                    NetherEffectKind.ErosionHeal => -effect.Amount,
                    _ => 0,
                });
            int goldDelta = expectedEffects.Sum(effect => effect.Kind switch
            {
                NetherEffectKind.NetherGoldUsed => -effect.Amount,
                NetherEffectKind.SubNetherGoldRatio =>
                    -(int)((long)before.NetherGold * Math.Clamp(effect.Amount, 0, 1000) / 1000L),
                NetherEffectKind.NetherGoldGain => effect.Amount,
                _ => 0,
            });
            int keyDelta = expectedEffects.Sum(effect => effect.Kind switch
            {
                NetherEffectKind.TreasureKeyUsed => -effect.Amount,
                NetherEffectKind.TreasureKeyGain => effect.Amount,
                _ => 0,
            });
            int hpDelta = expectedEffects.Sum(effect => effect.Kind switch
            {
                NetherEffectKind.Heal => effect.Amount,
                NetherEffectKind.Damage => -effect.Amount,
                _ => 0,
            });
            if (eventCommitment != null
                && eventCommitment.HpDelta != hpDelta)
            {
                return UnchangedOrAmbiguous(before, after);
            }
            bool hasHpEffect = hpDelta != 0;

            int expectedGold = checked(before.NetherGold + goldDelta);
            int expectedKeys = checked(before.TreasureKeyCount + keyDelta);
            bool primaryErosionMatches = after.ErosionPoint == Math.Max(0, checked(effectiveBeforeErosion + erosionDelta))
                && (eventCommitment == null || after.ErosionPoint == eventCommitment.ProjectedErosion);
            bool alternateErosionMatches = hasExpectedErosionDelta
                && alternateExpectedErosionDelta.HasValue
                && after.ErosionPoint == Math.Max(0, checked(effectiveBeforeErosion + alternateExpectedErosionDelta.Value))
                && (eventCommitment == null
                    || (eventCommitment.AlternateProjectedErosion.HasValue
                        && after.ErosionPoint == eventCommitment.AlternateProjectedErosion.Value));
            bool resourcesMatch = (primaryErosionMatches || alternateErosionMatches)
                && MatchesExpectedGold(after.NetherGold, expectedGold, hasOpaqueOrRoulette, hasGoldRatio)
                && (hasOpaqueLottery ? after.TreasureKeyCount >= expectedKeys : after.TreasureKeyCount == expectedKeys);
            if (!resourcesMatch)
                return UnchangedOrAmbiguous(before, after);

            NetherInteractivePartialDeathEligibility? partialDeathEligibility =
                eventCommitment?.PartialDeathEligibility;
            bool allowPartialActiveDeaths = allowPartialActiveDeathsOverride
                || (eventCommitment?.AllowsPartialActiveDeaths == true
                    && partialDeathEligibility != null
                    && (partialDeathEligibility.AllowsTreasureHpPayment
                        || partialDeathEligibility.AllowsHpPaidEventKey));
            if (hasHpEffect && !HasAuthoritativeEventHpDelta(
                    before,
                    after,
                    hpDelta,
                    allowSaturatedHealNoOp,
                    allowPartialActiveDeaths
                ))
                return UnchangedOrAmbiguous(before, after);

            foreach (NetherEffect effect in expectedEffects)
            {
                switch (effect.Kind)
                {
                    case NetherEffectKind.Item:
                        if (effect.ContentId <= 0
                            || GetAcquiredItemAmount(after, effect.ContentId)
                                != checked(GetAcquiredItemAmount(before, effect.ContentId) + effect.Amount))
                        {
                            return UnchangedOrAmbiguous(before, after);
                        }
                        break;
                    // These are native flow triggers, not direct resource/code IDs.  Their
                    // separate owned CodeTransform/CodeOffer stages prove the mutation.
                    case NetherEffectKind.AbyssCodeTransform:
                    case NetherEffectKind.AbyssCodeOffer:
                    case NetherEffectKind.NoOp:
                    case NetherEffectKind.OpaqueLotteryReward:
                    case NetherEffectKind.AddHappeningCode:
                    case NetherEffectKind.SubHappeningCode:
                    case NetherEffectKind.SubNetherGoldRatio:
                    case NetherEffectKind.SellCode:
                    case NetherEffectKind.LimitHp:
                    case NetherEffectKind.AddRandomCode:
                    case NetherEffectKind.ToRoulette:
                    case NetherEffectKind.ChangeRoute:
                        break;
                    case NetherEffectKind.Battle:
                    case NetherEffectKind.ToDamageCheckBattle:
                    case NetherEffectKind.ToTimeAttackBattle:
                        if (after.Status != NetherSessionStatus.Battle)
                            return UnchangedOrAmbiguous(before, after);
                        break;
                }
            }

            return NetherActionOutcome.Applied;
        }
        catch (OverflowException)
        {
            return NetherActionOutcome.Ambiguous;
        }
    }

    private static NetherActionOutcome EvaluateShopBuy(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        if (action.ContentId <= 0 || action.ContentAmount <= 0 || action.GoldCost < 0)
            return NetherActionOutcome.Ambiguous;
        // A native Shop child cannot debit more NetherGold than the authoritative pre-click
        // balance. Without this gate, a malformed post-refresh with a negative balance could
        // satisfy the arithmetic and be mistaken for an applied purchase.
        if (before.NetherGold < action.GoldCost)
            return NetherActionOutcome.Ambiguous;
        if (action.ShopProcurementCommitment is NetherShopProcurementCommitment procurement)
        {
            bool matchesCommittedKey = procurement.RequiresRankFiveKey
                && procurement.KeyContentId == action.ContentId
                && procurement.KeyCost == action.GoldCost;
            bool matchesCommittedBag = procurement.RequiresRankFiveBag
                && procurement.BagContentId == action.ContentId
                && procurement.BagCost == action.GoldCost;
            if (!procurement.IsValid
                || !matchesCommittedKey && !matchesCommittedBag)
            {
                return NetherActionOutcome.Ambiguous;
            }
        }

        if (action.IsTreasureKey)
        {
            int keyDelta = after.TreasureKeyCount - before.TreasureKeyCount;
            return keyDelta == action.ContentAmount
                && after.NetherGold == before.NetherGold - action.GoldCost
                    ? NetherActionOutcome.Applied
                    : UnchangedOrAmbiguous(before, after);
        }

        long reconcileItemId = action.ItemId > 0 ? action.ItemId : action.ContentId;
        int itemDelta = GetAcquiredItemAmount(after, reconcileItemId) - GetAcquiredItemAmount(before, reconcileItemId);
        return itemDelta == action.ContentAmount
            && after.NetherGold == before.NetherGold - action.GoldCost
                ? NetherActionOutcome.Applied
                : UnchangedOrAmbiguous(before, after);
    }

    private static NetherActionOutcome EvaluateCodeSelect(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        if (after.CodeReloadCount != before.CodeReloadCount)
            return UnchangedOrAmbiguous(before, after);

        return EvaluateCodeSelectPortfolio(action, before, after);
    }

    private static NetherActionOutcome EvaluateCodeSelectPortfolio(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        Dictionary<long, NetherCodeState>? beforeCodes = TryGetCodeMap(before);
        Dictionary<long, NetherCodeState>? afterCodes = TryGetCodeMap(after);
        if (beforeCodes == null
            || afterCodes == null
            || action.CodeId <= 0
            || action.ReplaceCodeId > 0 && !beforeCodes.ContainsKey(action.ReplaceCodeId))
        {
            return NetherActionOutcome.Ambiguous;
        }

        // In-place code level-up (Nether2 / multi-level codes): picking an already-owned code with
        // ReplaceCodeId == 0 increments its PossessionAmount (NetherCodeLevel) by 1.
        if (beforeCodes.TryGetValue(action.CodeId, out NetherCodeState? ownedBefore))
        {
            bool allowLevelUp = before.RunKind == NetherRunKind.Nether2 || ownedBefore.MaxLevel > 1;
            if (!allowLevelUp
                || action.ReplaceCodeId != 0
                || !afterCodes.TryGetValue(action.CodeId, out NetherCodeState? upgradedAfter)
                || upgradedAfter.PossessionAmount != ownedBefore.PossessionAmount + 1
                || !beforeCodes.Keys.ToHashSet().SetEquals(afterCodes.Keys))
            {
                return NetherActionOutcome.Ambiguous;
            }
            foreach ((long codeId, NetherCodeState codeBefore) in beforeCodes)
            {
                if (codeId == action.CodeId)
                    continue;
                if (!afterCodes.TryGetValue(codeId, out NetherCodeState? codeAfter)
                    || !string.Equals(
                        NetherCodeIdentity.Create(codeBefore),
                        NetherCodeIdentity.Create(codeAfter),
                        StringComparison.Ordinal
                    ))
                {
                    return UnchangedOrAmbiguous(before, after);
                }
            }
            return NetherActionOutcome.Applied;
        }
        if (action.ReplaceCodeId == action.CodeId)
            return NetherActionOutcome.Ambiguous;

        var expectedIds = new HashSet<long>(beforeCodes.Keys);
        if (action.ReplaceCodeId > 0)
            expectedIds.Remove(action.ReplaceCodeId);
        expectedIds.Add(action.CodeId);
        if (!expectedIds.SetEquals(afterCodes.Keys))
            return UnchangedOrAmbiguous(before, after);

        foreach ((long codeId, NetherCodeState codeBefore) in beforeCodes)
        {
            if (codeId == action.ReplaceCodeId)
                continue;
            if (!afterCodes.TryGetValue(codeId, out NetherCodeState? codeAfter))
                return UnchangedOrAmbiguous(before, after);

            if (!string.Equals(
                    NetherCodeIdentity.Create(codeBefore),
                    NetherCodeIdentity.Create(codeAfter),
                    StringComparison.Ordinal
                ))
            {
                return UnchangedOrAmbiguous(before, after);
            }
        }

        if (!afterCodes.TryGetValue(action.CodeId, out NetherCodeState? selectedAfter)
            || selectedAfter.PossessionAmount <= 0)
        {
            return UnchangedOrAmbiguous(before, after);
        }

        return NetherActionOutcome.Applied;
    }

    private static NetherActionOutcome EvaluateCodeReload(NetherSnapshot before, NetherSnapshot after) =>
        after.CodeReloadCount == before.CodeReloadCount - 1
            ? NetherActionOutcome.Applied
            : UnchangedOrAmbiguous(before, after);

    private static NetherActionOutcome EvaluateCodeKeep(NetherSnapshot before, NetherSnapshot after) =>
        after.CodeReloadCount == before.CodeReloadCount
            && HasUnchangedCodePortfolio(before, after)
                ? NetherActionOutcome.Applied
                : UnchangedOrAmbiguous(before, after);

    private static NetherActionOutcome EvaluateCodeKeepPortfolio(NetherSnapshot before, NetherSnapshot after) =>
        HasUnchangedCodePortfolio(before, after)
            ? NetherActionOutcome.Applied
            : UnchangedOrAmbiguous(before, after);

    private static NetherActionOutcome EvaluateContinue(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        bool hasPredictedDestination = action.ExpectedMapId > 0
            && action.ExpectedFloorId > 0;
        bool hasServerAssignedDestination = action.ExpectedMapId == 0
            && action.ExpectedFloorId == 0;
        if (action.TicketCost <= 0
            || (!hasPredictedDestination && !hasServerAssignedDestination)
            || action.ExpectedSegmentFloorLevel <= 0
            || before.AvailablePlayCount < action.TicketCost)
        {
            return NetherActionOutcome.Ambiguous;
        }

        (int useFree, int useTicket) = NetherPlayResourcePolicy.SplitConsumption(
            before.RunKind,
            before.FreePlayStack,
            before.TicketCount,
            action.TicketCost
        );
        bool destinationApplied = hasPredictedDestination
            ? after.MapId == action.ExpectedMapId
                && after.CurrentFloorId == action.ExpectedFloorId
            : after.MapId > 0
                && after.CurrentFloorId > 0
                && (after.MapId != before.MapId
                    || after.CurrentFloorId != before.CurrentFloorId);
        bool freeStackOk = before.RunKind != NetherRunKind.Nether2
            || after.FreePlayStack == before.FreePlayStack - useFree;
        return after.TicketCount == before.TicketCount - useTicket
            && freeStackOk
            && destinationApplied
            && after.FloorLevel == action.ExpectedSegmentFloorLevel
                ? NetherActionOutcome.Applied
                : UnchangedOrAmbiguous(before, after);
    }

    private static NetherActionOutcome EvaluateOwnedCodeStages(
        IReadOnlyList<NetherFloorPopupStage> stages,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        NetherFloorPopupStage[] transforms = stages
            .Where(stage => stage.PopupKind == NetherRuntimePopupKind.CodeTransform
                && stage.ActionKind == NetherActionKind.TransformCode)
            .ToArray();
        NetherFloorPopupStage[] overflowReplaces = stages
            .Where(stage => stage.PopupKind == NetherRuntimePopupKind.CodeOverflowReplace
                && stage.ActionKind == NetherActionKind.CodeOverflowReplace)
            .ToArray();
        NetherFloorPopupStage[] terminals = stages
            .Where(stage => stage.PopupKind == NetherRuntimePopupKind.CodeOffer
                && stage.ActionKind is NetherActionKind.SelectCode or NetherActionKind.KeepCode)
            .ToArray();
        bool hasAnyCodeStage = stages.Any(stage => stage.PopupKind is NetherRuntimePopupKind.CodeOffer
            or NetherRuntimePopupKind.CodeTransform
            or NetherRuntimePopupKind.CodeOverflowReplace);
        if (!hasAnyCodeStage)
            return NetherActionOutcome.Applied;
        if (transforms.Length > 1 || overflowReplaces.Length > 1 || terminals.Length > 2)
            return NetherActionOutcome.Ambiguous;

        if (overflowReplaces.Length == 1 && transforms.Length == 0 && terminals.Length == 0)
        {
            NetherFloorPopupStage replace = overflowReplaces[0];
            return EvaluateCodeOverflowReplace(
                new NetherPlannedAction(NetherActionKind.CodeOverflowReplace)
                {
                    CodeId = replace.CodeId,
                    ReplaceCodeId = replace.ReplaceCodeId,
                },
                before,
                after
            );
        }

        if (transforms.Length == 1 && overflowReplaces.Length == 0 && terminals.Length <= 1)
        {
            NetherPlannedAction transform = new(NetherActionKind.TransformCode)
            {
                ReplaceCodeId = transforms[0].ReplaceCodeId,
            };
            if (terminals.Length == 0 || terminals[0].ActionKind == NetherActionKind.KeepCode)
                return EvaluateCodeTransform(transform, before, after);

            NetherFloorPopupStage selected = terminals[0];
            return EvaluateCodeTransformThenSelect(
                transform.ReplaceCodeId,
                selected.CodeId,
                selected.ReplaceCodeId,
                before,
                after
            );
        }

        if (transforms.Length == 0 && overflowReplaces.Length == 0 && terminals.Length == 1)
        {
            NetherFloorPopupStage terminal = terminals[0];
            NetherPlannedAction action = new(terminal.ActionKind)
            {
                CodeId = terminal.CodeId,
                ReplaceCodeId = terminal.ReplaceCodeId,
            };
            return terminal.ActionKind == NetherActionKind.SelectCode
                ? EvaluateCodeSelectPortfolio(action, before, after)
                : EvaluateCodeKeepPortfolio(before, after);
        }

        if (terminals.Length == 0 && transforms.Length == 0 && overflowReplaces.Length == 0)
        {
            // A reload-only CodeOffer is not a terminal settlement.
            return NetherActionOutcome.Ambiguous;
        }

        return EvaluateSequentialOwnedCodeStages(stages, before, after);
    }

    internal static NetherActionOutcome EvaluateRecoveredCodeActions(
        NetherSnapshot before,
        NetherSnapshot after,
        IReadOnlyList<NetherPlannedAction> actions
    )
    {
        if (before == null
            || after == null
            || actions == null
            || actions.Count == 0
            || before.CodeReloadCount != after.CodeReloadCount)
        {
            return NetherActionOutcome.Ambiguous;
        }

        var stages = new List<NetherFloorPopupStage>(actions.Count);
        foreach (NetherPlannedAction action in actions)
        {
            NetherRuntimePopupKind popupKind = action.Kind switch
            {
                NetherActionKind.CodeOverflowReplace => NetherRuntimePopupKind.CodeOverflowReplace,
                NetherActionKind.SelectCode or NetherActionKind.KeepCode => NetherRuntimePopupKind.CodeOffer,
                _ => NetherRuntimePopupKind.None,
            };
            if (popupKind == NetherRuntimePopupKind.None)
                return NetherActionOutcome.Ambiguous;
            stages.Add(new NetherFloorPopupStage(
                PopupKind: popupKind,
                ActionKind: action.Kind,
                OwnerGeneration: 1,
                Sequence: stages.Count + 1,
                ExpectedAfterStatus: after.Status,
                OptionNumber: 0,
                ExpectedEffects: Array.Empty<NetherEffect>(),
                ContentId: 0,
                ContentAmount: 0,
                GoldCost: 0,
                CodeId: action.CodeId,
                ReplaceCodeId: action.ReplaceCodeId
            ));
        }

        return EvaluateSequentialOwnedCodeStages(stages, before, after);
    }

    private static NetherActionOutcome EvaluateSequentialOwnedCodeStages(
        IReadOnlyList<NetherFloorPopupStage> stages,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        Dictionary<long, NetherCodeState>? beforeCodes = TryGetCodeMap(before);
        Dictionary<long, NetherCodeState>? afterCodes = TryGetCodeMap(after);
        if (beforeCodes == null || afterCodes == null)
            return NetherActionOutcome.Ambiguous;

        var working = beforeCodes.ToDictionary(
            pair => pair.Key,
            pair => (Level: pair.Value.PossessionAmount, MaxLevel: pair.Value.MaxLevel)
        );
        var forbiddenRemovedIds = new HashSet<long>();
        long transformedOutId = 0;
        long optionalOverflowCodeId = 0;
        bool hasOverflowReplace = false;
        var explicitlySelectedIds = new HashSet<long>();

        foreach (NetherFloorPopupStage stage in stages)
        {
            if (stage.PopupKind == NetherRuntimePopupKind.CodeTransform
                && stage.ActionKind == NetherActionKind.TransformCode)
            {
                if (stage.ReplaceCodeId <= 0 || !working.Remove(stage.ReplaceCodeId))
                    return UnchangedOrAmbiguous(before, after);
                transformedOutId = stage.ReplaceCodeId;
                forbiddenRemovedIds.Add(stage.ReplaceCodeId);
            }
            else if (stage.PopupKind == NetherRuntimePopupKind.CodeOverflowReplace
                && stage.ActionKind == NetherActionKind.CodeOverflowReplace)
            {
                if (stage.ReplaceCodeId <= 0 || stage.CodeId <= 0 || stage.CodeId == stage.ReplaceCodeId)
                    return NetherActionOutcome.Ambiguous;
                if (!working.Remove(stage.ReplaceCodeId))
                    return UnchangedOrAmbiguous(before, after);
                forbiddenRemovedIds.Add(stage.ReplaceCodeId);
                if (!working.ContainsKey(stage.CodeId))
                    working[stage.CodeId] = (1, 1);
                optionalOverflowCodeId = stage.CodeId;
                hasOverflowReplace = true;
            }
            else if (stage.PopupKind == NetherRuntimePopupKind.CodeOffer
                && stage.ActionKind == NetherActionKind.KeepCode)
            {
                // KeepCode leaves the portfolio unchanged.
            }
            else if (stage.PopupKind == NetherRuntimePopupKind.CodeOffer
                && stage.ActionKind == NetherActionKind.SelectCode)
            {
                if (stage.CodeId <= 0)
                    return NetherActionOutcome.Ambiguous;
                explicitlySelectedIds.Add(stage.CodeId);
                if (working.TryGetValue(stage.CodeId, out (int Level, int MaxLevel) existing))
                {
                    bool allowLevelUp = before.RunKind == NetherRunKind.Nether2 || existing.MaxLevel > 1;
                    if (!allowLevelUp || stage.ReplaceCodeId != 0)
                        return NetherActionOutcome.Ambiguous;
                    working[stage.CodeId] = (existing.Level + 1, existing.MaxLevel);
                }
                else
                {
                    if (stage.ReplaceCodeId == stage.CodeId)
                        return NetherActionOutcome.Ambiguous;
                    if (stage.ReplaceCodeId > 0)
                    {
                        if (!working.Remove(stage.ReplaceCodeId))
                            return UnchangedOrAmbiguous(before, after);
                        forbiddenRemovedIds.Add(stage.ReplaceCodeId);
                    }
                    working[stage.CodeId] = (1, 1);
                }
            }
        }

        if (transformedOutId > 0 && afterCodes.ContainsKey(transformedOutId))
            return UnchangedOrAmbiguous(before, after);
        if (hasOverflowReplace
            && optionalOverflowCodeId > 0
            && !explicitlySelectedIds.Contains(optionalOverflowCodeId)
            && afterCodes.TryGetValue(optionalOverflowCodeId, out NetherCodeState? overflowAfter)
            && !working.ContainsKey(optionalOverflowCodeId)
            && overflowAfter.PossessionAmount == 1)
        {
            working[optionalOverflowCodeId] = (1, overflowAfter.MaxLevel);
        }
        if (hasOverflowReplace
            && forbiddenRemovedIds.Any(id => afterCodes.ContainsKey(id) && !working.ContainsKey(id)))
        {
            return UnchangedOrAmbiguous(before, after);
        }

        if (transformedOutId == 0)
        {
            if (working.Count != afterCodes.Count)
                return UnchangedOrAmbiguous(before, after);
            foreach ((long codeId, (int Level, int _)) in working)
            {
                if (!afterCodes.TryGetValue(codeId, out NetherCodeState? codeAfter)
                    || codeAfter.PossessionAmount != Level)
                {
                    return UnchangedOrAmbiguous(before, after);
                }
            }
            return NetherActionOutcome.Applied;
        }

        // One TransformCode output is server-assigned: either 1 new distinct ID or +1 on 1 existing ID.
        if (afterCodes.Count == working.Count + 1)
        {
            long[] extra = afterCodes.Keys.Where(id => !working.ContainsKey(id)).ToArray();
            if (extra.Length == 1
                && working.All(pair => afterCodes.TryGetValue(pair.Key, out NetherCodeState? ca)
                    && ca.PossessionAmount == pair.Value.Level))
            {
                return NetherActionOutcome.Applied;
            }
        }
        if (afterCodes.Count == working.Count)
        {
            int leveledUp = working.Count(pair =>
                afterCodes.TryGetValue(pair.Key, out NetherCodeState? ca)
                && ca.PossessionAmount == pair.Value.Level + 1);
            int unchanged = working.Count(pair =>
                afterCodes.TryGetValue(pair.Key, out NetherCodeState? ca)
                && ca.PossessionAmount == pair.Value.Level);
            if (leveledUp == 1 && unchanged == working.Count - 1)
                return NetherActionOutcome.Applied;
        }
        return UnchangedOrAmbiguous(before, after);
    }

    private static NetherActionOutcome EvaluateCodeTransform(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        if (action.ReplaceCodeId <= 0)
            return NetherActionOutcome.Ambiguous;
        Dictionary<long, NetherCodeState>? beforeCodes = TryGetCodeMap(before);
        Dictionary<long, NetherCodeState>? afterCodes = TryGetCodeMap(after);
        if (beforeCodes == null || afterCodes == null
            || !beforeCodes.ContainsKey(action.ReplaceCodeId)
            || afterCodes.ContainsKey(action.ReplaceCodeId)
            || string.Equals(before.CodeHash, after.CodeHash, StringComparison.Ordinal))
        {
            return UnchangedOrAmbiguous(before, after);
        }

        if (beforeCodes.Keys.Where(id => id != action.ReplaceCodeId).Any(id => !afterCodes.ContainsKey(id)))
            return UnchangedOrAmbiguous(before, after);

        // Case 1: transform produced a new distinct code.
        if (afterCodes.Count == beforeCodes.Count
            && afterCodes.Keys.Count(id => !beforeCodes.ContainsKey(id)) == 1)
        {
            return NetherActionOutcome.Applied;
        }
        // Case 2: transform produced an already-owned code (duplicate-output level-up).
        if (afterCodes.Count == beforeCodes.Count - 1)
        {
            int leveledUp = beforeCodes
                .Where(pair => pair.Key != action.ReplaceCodeId)
                .Count(pair => afterCodes[pair.Key].PossessionAmount == pair.Value.PossessionAmount + 1);
            int unchanged = beforeCodes
                .Where(pair => pair.Key != action.ReplaceCodeId)
                .Count(pair => afterCodes[pair.Key].PossessionAmount == pair.Value.PossessionAmount);
            if (leveledUp == 1 && unchanged == beforeCodes.Count - 2)
                return NetherActionOutcome.Applied;
        }
        return UnchangedOrAmbiguous(before, after);
    }

    private static NetherActionOutcome EvaluateCodeOverflowReplace(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        long removeCodeId = action.ReplaceCodeId;
        if (removeCodeId <= 0)
            return NetherActionOutcome.Ambiguous;
        Dictionary<long, NetherCodeState>? beforeCodes = TryGetCodeMap(before);
        Dictionary<long, NetherCodeState>? afterCodes = TryGetCodeMap(after);
        if (beforeCodes == null
            || afterCodes == null
            || !beforeCodes.ContainsKey(removeCodeId)
            || afterCodes.ContainsKey(removeCodeId)
            || string.Equals(before.CodeHash, after.CodeHash, StringComparison.Ordinal))
        {
            return UnchangedOrAmbiguous(before, after);
        }

        // Verify no unrelated owned code disappeared.
        foreach (long codeId in beforeCodes.Keys)
        {
            if (codeId == removeCodeId)
                continue;
            if (!afterCodes.ContainsKey(codeId))
                return UnchangedOrAmbiguous(before, after);
        }

        bool withinCapacity = after.CodeCapacity > 0 && afterCodes.Count <= after.CodeCapacity;
        bool reducedByOne = afterCodes.Count == beforeCodes.Count - 1;
        return withinCapacity || reducedByOne
            ? NetherActionOutcome.Applied
            : UnchangedOrAmbiguous(before, after);
    }

    private static NetherActionOutcome EvaluateCodeTransformThenSelect(
        long transformedCodeId,
        long selectedCodeId,
        long selectedReplacementId,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        HashSet<long>? beforeIds = TryGetCodeIds(before);
        HashSet<long>? afterIds = TryGetCodeIds(after);
        if (beforeIds == null || afterIds == null
            || transformedCodeId <= 0
            || selectedCodeId <= 0)
        {
            return NetherActionOutcome.Ambiguous;
        }

        // An already-active selected ID or same-ID remove needs the exact absolute-Amount fix
        // response.  The generated policy excludes both; recovered/manual compound actions stay
        // ambiguous instead of receiving an invented stack delta.
        if (beforeIds.Contains(selectedCodeId) || selectedReplacementId == selectedCodeId)
            return NetherActionOutcome.Ambiguous;

        if (!beforeIds.Contains(transformedCodeId)
            || afterIds.Contains(transformedCodeId)
            || !afterIds.Contains(selectedCodeId)
            || string.Equals(before.CodeHash, after.CodeHash, StringComparison.Ordinal))
        {
            return UnchangedOrAmbiguous(before, after);
        }

        var requiredSurvivors = new HashSet<long>(beforeIds);
        requiredSurvivors.Remove(transformedCodeId);
        if (selectedReplacementId > 0 && beforeIds.Contains(selectedReplacementId))
            requiredSurvivors.Remove(selectedReplacementId);
        if (requiredSurvivors.Any(id => !afterIds.Contains(id))
            || selectedReplacementId > 0 && afterIds.Contains(selectedReplacementId))
        {
            return UnchangedOrAmbiguous(before, after);
        }

        // Transform contributes one positive active ID and selection contributes another unless
        // the chosen removal was that newly transformed ID.  This checks only unique active IDs;
        // it makes no claim about server-owned Amount values.
        int expectedCount = selectedReplacementId > 0
            ? beforeIds.Count
            : checked(beforeIds.Count + 1);
        int expectedNewIds = selectedReplacementId > 0
            && !beforeIds.Contains(selectedReplacementId)
                ? 1
                : 2;
        return afterIds.Count == expectedCount
            && afterIds.Count(id => !beforeIds.Contains(id)) == expectedNewIds
                ? NetherActionOutcome.Applied
                : UnchangedOrAmbiguous(before, after);

    }

    private static HashSet<long>? TryGetCodeIds(NetherSnapshot snapshot)
    {
        if (snapshot.Codes == null
            || snapshot.Codes.Any(code => code == null || code.CodeId <= 0))
        {
            return null;
        }
        var ids = new HashSet<long>(snapshot.Codes.Select(code => code.CodeId));
        return ids.Count == snapshot.Codes.Count ? ids : null;
    }

    private static Dictionary<long, NetherCodeState>? TryGetCodeMap(NetherSnapshot snapshot)
    {
        if (snapshot.Codes == null)
            return null;
        var codes = new Dictionary<long, NetherCodeState>();
        foreach (NetherCodeState? code in snapshot.Codes)
        {
            if (code == null || code.CodeId <= 0 || !codes.TryAdd(code.CodeId, code))
                return null;
        }
        return codes;
    }

    private static NetherActionOutcome EvaluateBattleSettlement(
        NetherPlannedAction action,
        NetherSnapshot before,
        NetherSnapshot after
    )
    {
        NetherBattleSettlementContract? contract = action.BattleSettlement;
        if (contract == null
            || contract.EntryStatus != NetherSessionStatus.Battle
            || contract.ExpectedStatus == NetherSessionStatus.Unknown
            || contract.EntryMapId <= 0
            || contract.EntryFloorId <= 0
            || contract.ExpectedMapId <= 0
            || contract.ExpectedFloorId <= 0
            || before.Status != contract.EntryStatus
            || before.MapId != contract.EntryMapId
            || before.CurrentFloorId != contract.EntryFloorId)
        {
            return NetherActionOutcome.Ambiguous;
        }

        return after.Status == contract.ExpectedStatus
            && after.MapId == contract.ExpectedMapId
            && after.CurrentFloorId == contract.ExpectedFloorId
                ? NetherActionOutcome.Applied
                : UnchangedOrAmbiguous(before, after);
    }

    private static NetherActionOutcome UnchangedOrAmbiguous(NetherSnapshot before, NetherSnapshot after) =>
        IsAuthoritativelyUnchanged(before, after)
            ? NetherActionOutcome.NotApplied
            : NetherActionOutcome.Ambiguous;

    private static bool IsAuthoritativelyUnchanged(NetherSnapshot before, NetherSnapshot after) =>
        before.Fingerprint == after.Fingerprint
        && string.Equals(CreateItemIdentity(before), CreateItemIdentity(after), StringComparison.Ordinal)
        && string.Equals(CreateCodeIdentity(before), CreateCodeIdentity(after), StringComparison.Ordinal);

    private static bool ContainsCode(NetherSnapshot snapshot, long codeId) =>
        snapshot.Codes.Any(code => code.CodeId == codeId);

    private static int GetAcquiredItemAmount(NetherSnapshot snapshot, long contentId) =>
        snapshot.AcquiredItems.Where(item => item.ItemId == contentId).Sum(item => item.Amount);

    private static bool AcquiredItemsChanged(NetherSnapshot before, NetherSnapshot after) =>
        !string.Equals(CreateItemIdentity(before), CreateItemIdentity(after), StringComparison.Ordinal);

    // The native Event request has no character target and its response supplies the complete
    // character-status array. Route planning uses the declared HP amount as the worst-case
    // safety bound for every living party member; reconciliation must prove the authoritative
    // result stayed within that bound rather than inventing an exact client-side target set.
    // At least one active member must still reflect the effect. Partial-death commitments keep
    // their narrower exact and death-state contract below.
    private static bool HasAuthoritativeEventHpDelta(
        NetherSnapshot before,
        NetherSnapshot after,
        int expectedDelta,
        bool allowSaturatedHealNoOp,
        bool allowPartialActiveDeaths
    )
    {
        if (before.Characters == null || after.Characters == null
            || before.Characters.Count == 0
            || before.Characters.Count != after.Characters.Count)
        {
            return false;
        }
        try
        {
            var afterByCharacterId = new Dictionary<long, NetherCharacterState>();
            var beforeCharacterIds = new HashSet<long>();
            bool hasActiveCharacter = false;
            bool hasActiveSurvivor = false;
            bool observedAppliedEffect = false;
            bool allActiveCharactersSaturated = true;
            foreach (NetherCharacterState character in after.Characters)
            {
                if (!afterByCharacterId.TryAdd(character.CharacterId, character))
                    return false;
            }

            foreach (NetherCharacterState character in before.Characters)
            {
                if (!beforeCharacterIds.Add(character.CharacterId)
                    || !afterByCharacterId.TryGetValue(character.CharacterId, out NetherCharacterState observed))
                {
                    return false;
                }

                bool becameInactive = character.IsActive && !observed.IsActive;
                if (observed.IsActive != character.IsActive
                    && (!allowPartialActiveDeaths
                        || !becameInactive
                        || observed.HpPermille != 0))
                {
                    return false;
                }

                if (character.IsActive)
                    hasActiveCharacter = true;

                if (!character.IsActive)
                {
                    if (observed.HpPermille != character.HpPermille)
                        return false;
                    continue;
                }

                int expectedHp = checked(character.HpPermille + expectedDelta);
                expectedHp = Math.Max(0, Math.Min(1000, expectedHp));
                bool saturated = expectedHp == character.HpPermille;
                allActiveCharactersSaturated &= saturated;

                if (becameInactive)
                {
                    if (expectedHp != 0)
                        return false;
                    observedAppliedEffect = true;
                    continue;
                }
                hasActiveSurvivor = true;

                if (allowPartialActiveDeaths)
                {
                    if (observed.HpPermille == expectedHp)
                    {
                        observedAppliedEffect |= !saturated;
                        continue;
                    }
                    if (observed.HpPermille != character.HpPermille)
                        return false;
                    continue;
                }

                if (expectedDelta < 0 && expectedHp <= 0)
                    return false;
                if (observed.HpPermille < Math.Min(character.HpPermille, expectedHp)
                    || observed.HpPermille > Math.Max(character.HpPermille, expectedHp))
                {
                    return false;
                }
                observedAppliedEffect |= observed.HpPermille != character.HpPermille;
            }

            return (observedAppliedEffect
                    && (!allowPartialActiveDeaths || hasActiveSurvivor))
                || (allowSaturatedHealNoOp
                    && expectedDelta > 0
                    && hasActiveCharacter
                    && allActiveCharactersSaturated);
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static string CreateItemIdentity(NetherSnapshot snapshot) => string.Join(
        ";",
        snapshot.AcquiredItems
    );

    private static string CreateCodeIdentity(NetherSnapshot snapshot) =>
        NetherCodeIdentity.CreatePortfolio(snapshot.Codes);

    private static bool HasUnchangedCodePortfolio(NetherSnapshot before, NetherSnapshot after) =>
        !string.IsNullOrWhiteSpace(before.CodeHash)
        && string.Equals(before.CodeHash, after.CodeHash, StringComparison.Ordinal)
        && string.Equals(CreateCodeIdentity(before), CreateCodeIdentity(after), StringComparison.Ordinal);
}
