#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>Native popup category observed by the bridge after its controller has initialized.</summary>

internal enum NetherPopupDispatchKind
{
    Code,
    NativeAction,
    AwaitNativeFlow,
    Pause,
}

internal sealed record NetherPopupDispatchDecision
{
    public NetherPopupDispatchKind Kind { get; init; }
    public NetherPlannedAction Action { get; init; }
    public bool HasEffectProjection { get; init; }
    public int ProjectedErosion { get; init; }
    public int? AlternateProjectedErosion { get; init; }
    public int HpDelta { get; init; }
    public bool AllowsPartialActiveDeaths { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
    public IReadOnlyList<NetherEventOptionAudit> EventOptionAudits { get; init; } =
        Array.Empty<NetherEventOptionAudit>();
    public IReadOnlyList<NetherShopOptionAudit> ShopOptionAudits { get; init; } =
        Array.Empty<NetherShopOptionAudit>();
}

/// <summary>
/// Routes the actual currently-open popup to exactly one policy.  In particular a raw Nether
/// floor type of 4 is Event, not Battle; no generic Wait-to-code shortcut is allowed here.
/// </summary>
internal static class NetherPopupDispatchPolicy
{
    private static readonly NetherEventPolicy EventPolicy = new();

    public static NetherPopupDispatchDecision Decide(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup,
        NetherAutoClimbSettings settings
    ) => Decide(
        snapshot,
        popup,
        settings,
        new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "nether-codes:none",
            ErosionEffects = Array.Empty<NetherCodeEffect>(),
        },
        NetherCodeTransformHardExclusionEvidence.Unknown(
            "code-transform-hard-exclusions-not-captured"
        )
    );

    public static NetherPopupDispatchDecision Decide(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup,
        NetherAutoClimbSettings settings,
        NetherActiveCodeErosionProjection activeCodeErosion
    ) => Decide(
        snapshot,
        popup,
        settings,
        activeCodeErosion,
        NetherCodeTransformHardExclusionEvidence.Unknown(
            "code-transform-hard-exclusions-not-captured"
        )
    );

    public static NetherPopupDispatchDecision Decide(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup,
        NetherAutoClimbSettings settings,
        NetherActiveCodeErosionProjection activeCodeErosion,
        NetherCodeTransformHardExclusionEvidence transformHardExclusions
    )
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));
        if (popup == null)
            throw new ArgumentNullException(nameof(popup));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));

        NetherInteractiveErosionModifiers interactiveModifiers = new(
            Array.Empty<NetherErosionModifier>(),
            null,
            null,
            null
        );
        if (popup.Kind is NetherRuntimePopupKind.Event
            or NetherRuntimePopupKind.Recovery
            or NetherRuntimePopupKind.Treasure)
        {
            if (!Nether2FloorEntryErosionPolicy.TryResolveInteractiveModifiers(
                    snapshot.RunKind,
                    popup.PreFloorErosionPoint,
                    snapshot.DifficultyErosionBonus,
                    snapshot.ErosionPoint,
                    activeCodeErosion,
                    out interactiveModifiers,
                    out string modifierError
                ))
            {
                return Pause(NetherPauseReason.UnknownEffect, "active-code-erosion:" + modifierError);
            }
        }
        IReadOnlyList<NetherErosionModifier> modifiers = interactiveModifiers.Primary;
        IReadOnlyList<NetherErosionModifier>? alternateModifiers = interactiveModifiers.Alternate;
        int? activeAdditionModifierDelta = interactiveModifiers.ConfirmedAdditionDelta;
        int? optionalCategoryAdditionModifierDelta = interactiveModifiers.OptionalAdditionDelta;

        NetherEventStrategyEvidence? eventStrategyEvidence = popup.EventStrategyEvidence;
        if (eventStrategyEvidence == null && settings.StrategyMode == NetherStrategyMode.Equipment)
        {
            // Equipment is an explicit setting; it does not require a speculative Research
            // settlement projection to activate its exact reward ordering.
            eventStrategyEvidence = new NetherEventStrategyEvidence
            {
                IsKnown = true,
                Mode = NetherStrategyMode.Equipment,
            };
        }
        if (popup.Kind == NetherRuntimePopupKind.Event
            && settings.StrategyMode == NetherStrategyMode.Research
            && (eventStrategyEvidence == null
                || !eventStrategyEvidence.IsUsableFor(NetherStrategyMode.Research))
            && !popup.Options.Any(option =>
                option.StrategyEvidence?.IsUsableFor(NetherStrategyMode.Research) == true))
        {
            return Pause(
                NetherPauseReason.BindingUnavailable,
                "event-strategy-evidence-unavailable:"
                    + (eventStrategyEvidence?.UnknownReason ?? "missing")
            );
        }

        return popup.Kind switch
        {
            NetherRuntimePopupKind.CodeOffer => new NetherPopupDispatchDecision { Kind = NetherPopupDispatchKind.Code },
            NetherRuntimePopupKind.CodeTransform => FromCodeTransform(snapshot, popup),
            NetherRuntimePopupKind.CodeOverflowReplace => FromCodeOverflowReplace(snapshot, popup),
            NetherRuntimePopupKind.Event when popup.RawFloorType is
                (int)NetherFloorNodeType.Event
                or (int)NetherFloorNodeType.Roulette
                or (int)NetherFloorNodeType.GreedAltar =>
                FromEventDecision(
                    EventPolicy.DecideEvent(
                        snapshot,
                        popup.Options,
                        settings,
                        modifiers,
                        eventStrategyEvidence,
                        alternateModifiers
                    ),
                    snapshot,
                    popup.TargetCharacterId,
                    popup.ExpectedEventCommitment,
                    popup.ExpectedEventCommitments,
                    requireExpectedCommitment: popup.Options.Any(option => option.RequiresExactBinding),
                    preStageErosionPoint: snapshot.ErosionPoint,
                    activeAdditionModifierDelta: activeAdditionModifierDelta,
                    optionalCategoryAdditionModifierDelta: optionalCategoryAdditionModifierDelta
                ),
            NetherRuntimePopupKind.Event => Pause(NetherPauseReason.UnknownFloor, "event-popup-raw-type-mismatch:" + popup.RawFloorType),
            NetherRuntimePopupKind.Recovery => FromEventDecision(
                EventPolicy.DecideRecovery(
                    snapshot,
                    popup.Options,
                    settings,
                    modifiers,
                    transformHardExclusions,
                    popup.RequireCompleteRecoveryBranchSafety,
                    alternateModifiers
                ),
                snapshot,
                0,
                popup.ExpectedEventCommitment,
                popup.ExpectedEventCommitments,
                requireExpectedCommitment: popup.Options.Any(option => option.RequiresExactBinding),
                preStageErosionPoint: snapshot.ErosionPoint,
                activeAdditionModifierDelta: activeAdditionModifierDelta,
                optionalCategoryAdditionModifierDelta: optionalCategoryAdditionModifierDelta
            ),
            NetherRuntimePopupKind.Treasure => FromEventDecision(
                EventPolicy.DecideTreasure(snapshot, popup.Options, settings, modifiers, alternateModifiers),
                snapshot,
                0,
                popup.ExpectedEventCommitment,
                popup.ExpectedEventCommitments,
                requireExpectedCommitment: popup.Options.Any(option => option.RequiresExactBinding),
                preStageErosionPoint: snapshot.ErosionPoint,
                activeAdditionModifierDelta: activeAdditionModifierDelta,
                optionalCategoryAdditionModifierDelta: optionalCategoryAdditionModifierDelta
            ),
            NetherRuntimePopupKind.Shop => FromShopDecision(EventPolicy.DecideShop(
                snapshot,
                popup.ShopContents,
                settings,
                popup.ShopProcurementCommitment
            )),
            NetherRuntimePopupKind.Continue
                or NetherRuntimePopupKind.ReturnItems
                or NetherRuntimePopupKind.ErosionCaution =>
                new NetherPopupDispatchDecision { Kind = NetherPopupDispatchKind.AwaitNativeFlow },
            _ => Pause(NetherPauseReason.UnsupportedPopup, "unsupported-or-missing-native-popup:" + popup.Kind),
        };
    }

    private static NetherPopupDispatchDecision FromCodeOverflowReplace(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup
    )
    {
        if (popup.OverflowAfterCodeId <= 0
            || popup.OverflowReplaceCodeId <= 0
            || popup.OverflowReplaceCodeId == popup.OverflowAfterCodeId
            || snapshot.Codes.Count(code => code != null
                && code.IsKnown
                && code.CodeId == popup.OverflowReplaceCodeId) != 1
            || (popup.RemovableReplaceCodeIds != null
                && !popup.RemovableReplaceCodeIds.Contains(popup.OverflowReplaceCodeId)))
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                "code-overflow-replace-target-unavailable"
            );
        }
        return new NetherPopupDispatchDecision
        {
            Kind = NetherPopupDispatchKind.NativeAction,
            Action = new NetherPlannedAction(NetherActionKind.CodeOverflowReplace)
            {
                CodeId = popup.OverflowAfterCodeId,
                ReplaceCodeId = popup.OverflowReplaceCodeId,
            },
            Detail = "popup-code-overflow-replace:" + popup.OverflowReplaceCodeId + "->" + popup.OverflowAfterCodeId,
        };
    }

    private static NetherPopupDispatchDecision FromCodeTransform(
        NetherSnapshot snapshot,
        NetherRuntimePopupContext popup
    )
    {
        NetherCodeTransformCommitment? commitment = popup.CodeTransformCommitment;
        if (commitment is not NetherCodeTransformCommitment exact
            || !exact.IsValid
            || snapshot.Codes.Count(code => code != null
                && code.IsKnown
                && code.CodeId == exact.RemoveCodeId) != 1)
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                "code-transform-recovery-commitment-unavailable"
            );
        }
        return new NetherPopupDispatchDecision
            {
                Kind = NetherPopupDispatchKind.NativeAction,
                Action = new NetherPlannedAction(NetherActionKind.TransformCode)
                {
                    ReplaceCodeId = exact.RemoveCodeId,
                },
                Detail = "popup-code-transform:" + exact.RemoveCodeId,
            };
    }

    private static NetherPopupDispatchDecision FromEventDecision(
        NetherEventDecision decision,
        NetherSnapshot snapshot,
        long presentationCharacterId,
        NetherEventCommitment? expectedCommitment,
        IReadOnlyDictionary<NetherEventCommitmentKey, NetherEventCommitment>? expectedCommitments,
        bool requireExpectedCommitment,
        int? preStageErosionPoint,
        int? activeAdditionModifierDelta,
        int? optionalCategoryAdditionModifierDelta
    )
    {
        NetherEventCommitment? selectedExpectedCommitment = null;
        if (expectedCommitments is { Count: > 0 })
        {
            expectedCommitments.TryGetValue(
                new NetherEventCommitmentKey(
                    decision.EventId,
                    decision.EventPartId,
                    decision.FloorId,
                    decision.NodeId,
                    decision.OptionNumber
                ),
                out selectedExpectedCommitment
            );
        }
        else
        {
            selectedExpectedCommitment = expectedCommitment;
        }
        if (decision.Kind == NetherEventDecisionKind.Select
            && (requireExpectedCommitment && selectedExpectedCommitment == null
                || selectedExpectedCommitment is NetherEventCommitment expected
                && (decision.Commitment == null
                    || decision.Commitment is not NetherEventCommitment actual
                    || !actual.IsValid
                    || !expected.IsValid
                    || !expected.Matches(actual)
                    || !expected.Matches(new NetherEventOption(
                    decision.OptionNumber,
                    decision.ExpectedEffects
                )
                    {
                        EventId = decision.EventId,
                        EventPartId = decision.EventPartId,
                        FloorId = decision.FloorId,
                        NodeId = decision.NodeId,
                        BattleEvidence = decision.Battle,
                        RewardEvidence = decision.Reward,
                        PartialDeathEligibility = decision.PartialDeathEligibility,
                        AllowsPartialActiveDeaths = decision.AllowsPartialActiveDeaths,
                        CommittedGoldMinimum = decision.CommittedGoldMinimum,
                        CommittedKeyMinimum = decision.CommittedKeyMinimum,
                        RankFiveKeyProcurementCommitment = decision.RankFiveKeyProcurementCommitment,
                        RankFiveTreasureObjective = decision.RankFiveTreasureObjective,
                }, decision.ProjectedErosion, decision.HpDelta, decision.Battle, decision.Reward,
                    decision.ProjectedNetherGold, decision.ProjectedTreasureKeys,
                    decision.AlternateProjectedErosion))))
        {
            return Pause(
                NetherPauseReason.StaleEventCommitment,
                "event-commitment-mismatch-before-payment"
            );
        }

        return decision.Kind switch
    {
        NetherEventDecisionKind.Select => new NetherPopupDispatchDecision
        {
            Kind = NetherPopupDispatchKind.NativeAction,
            Action = new NetherPlannedAction(NetherActionKind.SelectEventOption)
            {
                FloorId = decision.Commitment?.FloorId > 0 ? decision.Commitment.FloorId : snapshot.CurrentFloorId,
                ExpectedBeforeStatus = snapshot.Status,
                ExpectedAfterStatus = decision.StartsBattleAfterSelection
                    ? NetherSessionStatus.Battle
                    : NetherSessionStatus.Play,
                OptionNumber = decision.OptionNumber,
                CodeId = decision.ReplacementCodeId,
                TargetCharacterId = presentationCharacterId,
                ExpectedEffects = decision.ExpectedEffects,
                HasExpectedErosionDelta = true,
                ExpectedErosionDelta = decision.ExpectedErosionDelta,
                AlternateExpectedErosionDelta = decision.AlternateExpectedErosionDelta,
                PreStageErosionPoint = preStageErosionPoint,
                ActiveErosionAdditionModifierDelta = activeAdditionModifierDelta,
                OptionalCategoryErosionAdditionModifierDelta = optionalCategoryAdditionModifierDelta,
                ProjectedErosion = decision.ProjectedErosion,
                AlternateProjectedErosion = decision.AlternateProjectedErosion,
                ProjectedHpDelta = decision.HpDelta,
                ProjectedNetherGold = decision.ProjectedNetherGold,
                ProjectedTreasureKeys = decision.ProjectedTreasureKeys,
                CommittedGoldMinimum = decision.CommittedGoldMinimum,
                CommittedKeyMinimum = decision.CommittedKeyMinimum,
                EventId = decision.EventId,
                EventPartId = decision.EventPartId,
                EventFloorId = decision.FloorId,
                EventNodeId = decision.NodeId,
                EventCommitment = decision.Commitment,
            },
            HasEffectProjection = true,
            ProjectedErosion = decision.ProjectedErosion,
            AlternateProjectedErosion = decision.AlternateProjectedErosion,
            HpDelta = decision.HpDelta,
            AllowsPartialActiveDeaths = decision.AllowsPartialActiveDeaths,
            Detail = "popup-event:" + decision.OptionNumber,
            EventOptionAudits = decision.OptionAudits,
        },
        _ => Pause(decision.PauseReason, decision.Detail, decision.OptionAudits),
    };
    }

    private static NetherPopupDispatchDecision FromShopDecision(NetherShopDecision decision) => decision.Kind switch
    {
        NetherShopDecisionKind.Leave => new NetherPopupDispatchDecision
        {
            Kind = NetherPopupDispatchKind.NativeAction,
            Action = new NetherPlannedAction(NetherActionKind.LeaveShop),
            Detail = "popup-shop-leave",
            ShopOptionAudits = decision.OptionAudits,
        },
        NetherShopDecisionKind.Buy => new NetherPopupDispatchDecision
        {
            Kind = NetherPopupDispatchKind.NativeAction,
            Action = new NetherPlannedAction(NetherActionKind.BuyShopItem)
            {
                ContentId = decision.ContentId,
                ItemId = decision.ItemId,
                IsTreasureKey = decision.IsTreasureKey,
                ContentAmount = decision.Amount,
                GoldCost = decision.GoldCost,
                ShopProcurementCommitment = decision.ProcurementCommitment,
            },
            Detail = "popup-shop-buy:" + decision.ContentId + ":" + decision.Amount + ":" + decision.GoldCost,
            ShopOptionAudits = decision.OptionAudits,
        },
        _ => Pause(decision.PauseReason, decision.Detail, shopOptionAudits: decision.OptionAudits),
    };

    private static NetherPopupDispatchDecision Pause(
        NetherPauseReason reason,
        string detail,
        IReadOnlyList<NetherEventOptionAudit>? eventOptionAudits = null,
        IReadOnlyList<NetherShopOptionAudit>? shopOptionAudits = null
    ) => new()
    {
        Kind = NetherPopupDispatchKind.Pause,
        PauseReason = reason,
        Detail = detail,
        EventOptionAudits = eventOptionAudits ?? Array.Empty<NetherEventOptionAudit>(),
        ShopOptionAudits = shopOptionAudits ?? Array.Empty<NetherShopOptionAudit>(),
    };
}
