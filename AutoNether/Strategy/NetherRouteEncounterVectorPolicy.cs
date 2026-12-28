#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// The non-safety part of one complete visible branch. Each member is a count in a semantic tier;
/// comparison is lexicographic over those counts, never a weighted scalar score.
/// </summary>
internal sealed record NetherRouteEncounterVector
{
    public bool IsKnown { get; init; } = true;
    public string UnknownReason { get; init; } = string.Empty;
    public NetherStrategyUnknownReasonCode UnknownReasonCode { get; init; }
    public int ImmediateTerminalBossCount { get; init; }
    public int RedRankFiveTreasureCount { get; init; }
    public int GoldRankFiveTreasureCount { get; init; }
    public int UncolouredRankFiveTreasureCount { get; init; }
    public int EligibleLateShopCount { get; init; }
    public int EventBossCount { get; init; }
    public int EliteCount { get; init; }
    public int NormalBattleCount { get; init; }
    public int DirectCodeOfferCount { get; init; }
    public int OrdinaryEventRewardCount { get; init; }
    public int RecoveryCount { get; init; }
    public int IneligibleShopCount { get; init; }
    public int OtherTreasureCount { get; init; }
    public int AvoidedTreasureCount { get; init; }

    /// <summary>
    /// Returns the first non-empty semantic tier in the same order used by CompareTo. This is an
    /// audit projection only; the vector counts remain the authoritative comparison input.
    /// </summary>
    public NetherRouteSemanticTier HighestSemanticTier(bool researchIncomplete)
    {
        if (ImmediateTerminalBossCount > 0)
            return NetherRouteSemanticTier.ImmediateTerminalBoss;
        if (RedRankFiveTreasureCount > 0)
            return NetherRouteSemanticTier.RedRankFiveTreasure;
        if (GoldRankFiveTreasureCount > 0 && EligibleLateShopCount > 0)
            return NetherRouteSemanticTier.GoldObjective;
        if (GoldRankFiveTreasureCount > 0)
            return NetherRouteSemanticTier.GoldRankFiveTreasure;
        if (EligibleLateShopCount > 0)
            return NetherRouteSemanticTier.GoldObjective;
        if (UncolouredRankFiveTreasureCount > 0)
            return NetherRouteSemanticTier.UncolouredRankFiveTreasure;
        if (EventBossCount > 0)
            return NetherRouteSemanticTier.EventBoss;
        if (EliteCount > 0)
            return NetherRouteSemanticTier.Elite;
        if (researchIncomplete && DirectCodeOfferCount > 0)
            return NetherRouteSemanticTier.DirectCodeOffer;
        if (NormalBattleCount > 0)
            return NetherRouteSemanticTier.NormalBattle;
        if (DirectCodeOfferCount > 0)
            return NetherRouteSemanticTier.DirectCodeOffer;
        if (OrdinaryEventRewardCount > 0)
            return NetherRouteSemanticTier.OrdinaryEventReward;
        if (IneligibleShopCount > 0)
            return NetherRouteSemanticTier.IneligibleShop;
        if (RecoveryCount > 0)
            return NetherRouteSemanticTier.Recovery;
        if (OtherTreasureCount > 0)
            return NetherRouteSemanticTier.OtherTreasure;
        return NetherRouteSemanticTier.None;
    }

    public int CompareTo(
        NetherRouteEncounterVector? other,
        bool researchIncomplete,
        bool avoidTreasure = false
    )
    {
        if (other == null)
            return 1;

        int comparison;
        if (avoidTreasure)
        {
            comparison = CompareAscending(AvoidedTreasureCount, other.AvoidedTreasureCount);
            if (comparison != 0)
                return comparison;
        }

        comparison = CompareDescending(ImmediateTerminalBossCount, other.ImmediateTerminalBossCount);
        if (comparison != 0)
            return comparison;
        comparison = CompareDescending(RedRankFiveTreasureCount, other.RedRankFiveTreasureCount);
        if (comparison != 0)
            return comparison;
        // Gold Treasure and an eligible late Shop occupy one semantic tier. Count the complete
        // tier first; only an equal tier count lets a Treasure preference break the tie.
        int goldObjectiveCount = GoldRankFiveTreasureCount + EligibleLateShopCount;
        int otherGoldObjectiveCount = other.GoldRankFiveTreasureCount + other.EligibleLateShopCount;
        comparison = CompareDescending(goldObjectiveCount, otherGoldObjectiveCount);
        if (comparison != 0)
            return comparison;
        comparison = CompareDescending(GoldRankFiveTreasureCount, other.GoldRankFiveTreasureCount);
        if (comparison != 0)
            return comparison;
        comparison = CompareDescending(UncolouredRankFiveTreasureCount, other.UncolouredRankFiveTreasureCount);
        if (comparison != 0)
            return comparison;
        comparison = CompareDescending(EventBossCount, other.EventBossCount);
        if (comparison != 0)
            return comparison;
        comparison = CompareDescending(EliteCount, other.EliteCount);
        if (comparison != 0)
            return comparison;

        // The direct Code Offer/Normal Battle order is mode and research-state dependent.
        if (researchIncomplete)
        {
            comparison = CompareDescending(DirectCodeOfferCount, other.DirectCodeOfferCount);
            if (comparison != 0)
                return comparison;
            comparison = CompareDescending(NormalBattleCount, other.NormalBattleCount);
        }
        else
        {
            comparison = CompareDescending(NormalBattleCount, other.NormalBattleCount);
            if (comparison != 0)
                return comparison;
            comparison = CompareDescending(DirectCodeOfferCount, other.DirectCodeOfferCount);
        }
        if (comparison != 0)
            return comparison;

        comparison = CompareDescending(OrdinaryEventRewardCount, other.OrdinaryEventRewardCount);
        if (comparison != 0)
            return comparison;

        // Ineligible Shop is a safety-negative semantic tier and must be resolved before the
        // Recovery-count tie break. Both remain before erosion/HP/coordinates, which are
        // route-vector tie breaks only.
        comparison = CompareAscending(IneligibleShopCount, other.IneligibleShopCount);
        if (comparison != 0)
            return comparison;
        comparison = CompareAscending(RecoveryCount, other.RecoveryCount);
        if (comparison != 0)
            return comparison;
        return CompareAscending(OtherTreasureCount, other.OtherTreasureCount);
    }

    private static int CompareDescending(int left, int right) => left.CompareTo(right);

    private static int CompareAscending(int left, int right) => right.CompareTo(left);
}

/// <summary>
/// Converts only exact, current visible rows into a route vector. An absent or unresolved row
/// contributes no reward; it is never promoted from a relation, raw battle type, or display hint.
/// </summary>
internal static class NetherRouteEncounterVectorPolicy
{
    public static NetherRouteEncounterVector Build(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        NetherFloorNode selected,
        NetherRouteHorizonSafetyEvaluation horizon
    )
    {
        if (snapshot == null || context == null || selected == null || horizon == null)
        {
            return new NetherRouteEncounterVector
            {
                IsKnown = false,
                UnknownReason = "route-vector-input-unavailable",
                UnknownReasonCode = NetherStrategyUnknownReasonCode.RouteVectorInputUnavailable,
            };
        }

        IReadOnlyList<NetherStrategyVisibleContentRow> rows = context.VisibleMap?.ContentRows
            ?? Array.Empty<NetherStrategyVisibleContentRow>();
        Dictionary<long, NetherFloorNode> floors = (context.VisibleMap?.Floors ?? snapshot.Floors)
            .Where(floor => floor != null && floor.NodeId > 0)
            .GroupBy(floor => floor.NodeId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

        var vector = new NetherRouteEncounterVector();
        int projectedAvailableGold = snapshot.NetherGold;
        int projectedAvailableKeys = snapshot.TreasureKeyCount;
        bool seenUnsettledCombat = false;
        IReadOnlyList<NetherRouteHorizonStep> steps = horizon.HorizonSteps ?? Array.Empty<NetherRouteHorizonStep>();
        bool treasureEnabled = (context.StrategySettings?.EffectiveTreasureMode(snapshot.RunKind)
            ?? NetherTreasureMode.KeyOnly) != NetherTreasureMode.Avoid;
        int reservedKeyGold = 0;
        long mandatoryKeyNodeId = 0;
        if (treasureEnabled
            && projectedAvailableKeys <= 0
            && context.MandatoryRankFiveKeyObjectiveNodeIds.Count > 0)
        {
            TryFindMandatoryKeyReservation(
                steps,
                rows,
                context,
                out mandatoryKeyNodeId,
                out reservedKeyGold
            );
        }

        for (int index = 0; index < steps.Count; index++)
        {
            NetherRouteHorizonStep step = steps[index];
            if (step == null || step.NodeId <= 0)
                continue;
            if (step.NodeType == NetherFloorNodeType.Boss)
            {
                if (index == 0 && step.NodeId == selected.NodeId)
                    vector = vector with { ImmediateTerminalBossCount = vector.ImmediateTerminalBossCount + 1 };
                seenUnsettledCombat = true;
                continue;
            }

            if (step.NodeType == NetherFloorNodeType.Treasure)
            {
                vector = vector with { AvoidedTreasureCount = vector.AvoidedTreasureCount + 1 };
                if (step.NodeId == mandatoryKeyNodeId)
                {
                    mandatoryKeyNodeId = 0;
                    reservedKeyGold = 0;
                }
            }

            floors.TryGetValue(step.NodeId, out NetherFloorNode? floor);
            bool isMandatoryKeyShop = step.NodeType == NetherFloorNodeType.Shop
                && mandatoryKeyNodeId > 0
                && step.NodeId == mandatoryKeyNodeId
                && projectedAvailableKeys <= 0
                && projectedAvailableGold >= reservedKeyGold;
            if (isMandatoryKeyShop)
            {
                projectedAvailableGold -= reservedKeyGold;
                projectedAvailableKeys += 1;
                reservedKeyGold = 0;
                mandatoryKeyNodeId = 0;
            }

            int availableGoldForBag = step.NodeType == NetherFloorNodeType.Shop
                ? Math.Max(0, projectedAvailableGold - reservedKeyGold)
                : projectedAvailableGold;

            int deterministicGoldDelta = 0;
            int deterministicKeyDelta = 0;
            bool startsCombat = false;
            int affordableShopBags = 0;
            RouteEncounterKind encounterKind;
            if (step.NodeType == NetherFloorNodeType.Shop)
            {
                int eligibleBagCount = CountEligibleLateShopBags(
                    snapshot,
                    floor ?? selected with { NodeId = step.NodeId },
                    rows
                );
                affordableShopBags = Math.Min(eligibleBagCount, Math.Max(0, availableGoldForBag) / 300);
                encounterKind = affordableShopBags > 0
                    ? RouteEncounterKind.EligibleLateShop
                    : isMandatoryKeyShop
                        ? RouteEncounterKind.None
                        : RouteEncounterKind.IneligibleShop;
            }
            else
            {
                encounterKind = ClassifyNode(
                    snapshot,
                    context,
                    floor ?? selected with
                    {
                        NodeId = step.NodeId,
                    },
                    step,
                    rows,
                    availableGoldForBag,
                    isMandatoryKeyShop,
                    !seenUnsettledCombat,
                    out int eventGoldDelta,
                    out int eventKeyDelta,
                    out bool eventStartsCombat
                );
                deterministicGoldDelta = eventGoldDelta;
                deterministicKeyDelta = eventKeyDelta;
                startsCombat = eventStartsCombat;
            }
            switch (encounterKind)
            {
                case RouteEncounterKind.RedRankFiveTreasure:
                    vector = vector with { RedRankFiveTreasureCount = vector.RedRankFiveTreasureCount + 1 };
                    break;
                case RouteEncounterKind.GoldRankFiveTreasure:
                    vector = vector with { GoldRankFiveTreasureCount = vector.GoldRankFiveTreasureCount + 1 };
                    break;
                case RouteEncounterKind.UncolouredRankFiveTreasure:
                    vector = vector with { UncolouredRankFiveTreasureCount = vector.UncolouredRankFiveTreasureCount + 1 };
                    break;
                case RouteEncounterKind.EligibleLateShop:
                    int countedBags = Math.Max(1, affordableShopBags);
                    vector = vector with { EligibleLateShopCount = vector.EligibleLateShopCount + countedBags };
                    projectedAvailableGold = Math.Max(0, projectedAvailableGold - countedBags * 300);
                    break;
                case RouteEncounterKind.EventBoss:
                    vector = vector with { EventBossCount = vector.EventBossCount + 1 };
                    break;
                case RouteEncounterKind.Elite:
                    vector = vector with { EliteCount = vector.EliteCount + 1 };
                    break;
                case RouteEncounterKind.NormalBattle:
                    vector = vector with { NormalBattleCount = vector.NormalBattleCount + 1 };
                    break;
                case RouteEncounterKind.DirectCodeOffer:
                    vector = vector with { DirectCodeOfferCount = vector.DirectCodeOfferCount + 1 };
                    break;
                case RouteEncounterKind.OrdinaryEventReward:
                    vector = vector with { OrdinaryEventRewardCount = vector.OrdinaryEventRewardCount + 1 };
                    break;
                case RouteEncounterKind.Recovery:
                    vector = vector with { RecoveryCount = vector.RecoveryCount + 1 };
                    break;
                case RouteEncounterKind.IneligibleShop:
                    vector = vector with { IneligibleShopCount = vector.IneligibleShopCount + 1 };
                    break;
                case RouteEncounterKind.OtherTreasure:
                    vector = vector with { OtherTreasureCount = vector.OtherTreasureCount + 1 };
                    break;
                case RouteEncounterKind.Unknown:
                    vector = vector with
                    {
                        IsKnown = false,
                        UnknownReason = "event-battle-route-safety-proof-unavailable",
                        UnknownReasonCode = NetherStrategyUnknownReasonCode.NativeBattleRouteSafetyUnknown,
                    };
                    break;
            }
            if (!seenUnsettledCombat && deterministicGoldDelta != 0)
            {
                projectedAvailableGold = Math.Max(
                    0,
                    (int)Math.Clamp((long)projectedAvailableGold + deterministicGoldDelta, 0L, int.MaxValue)
                );
            }
            if (!seenUnsettledCombat && deterministicKeyDelta != 0)
            {
                projectedAvailableKeys = Math.Max(
                    0,
                    (int)Math.Clamp((long)projectedAvailableKeys + deterministicKeyDelta, 0L, int.MaxValue)
                );
                if (step.NodeId == mandatoryKeyNodeId && projectedAvailableKeys > 0)
                {
                    reservedKeyGold = 0;
                    mandatoryKeyNodeId = 0;
                }
            }
            if (startsCombat)
                seenUnsettledCombat = true;
        }
        return vector;
    }

    private static void TryFindMandatoryKeyReservation(
        IReadOnlyList<NetherRouteHorizonStep> steps,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        NetherRouteSafetyContext context,
        out long keyNodeId,
        out int keyCost
    )
    {
        keyNodeId = 0;
        keyCost = 0;
        int objectiveIndex = -1;
        for (int i = 0; i < steps.Count; i++)
        {
            NetherRouteHorizonStep? step = steps[i];
            if (step != null
                && step.NodeType == NetherFloorNodeType.Treasure
                && context.MandatoryRankFiveKeyObjectiveNodeIds.Contains(step.NodeId))
            {
                objectiveIndex = i;
                break;
            }
        }
        if (objectiveIndex <= 0)
            return;

        int bestCost = int.MaxValue;
        long bestNodeId = 0;
        for (int i = 0; i < objectiveIndex; i++)
        {
            NetherRouteHorizonStep? step = steps[i];
            if (step == null || step.NodeId <= 0)
                continue;
            if (step.NodeType == NetherFloorNodeType.Shop)
            {
                foreach (NetherStrategyVisibleContentRow row in rows)
                {
                    if (row != null
                        && row.NodeId == step.NodeId
                        && NetherCanonicalRewardTierProvider.IsAuthoritativeShopKeyRow(row)
                        && row.Cost is 100 or 200
                        && row.Cost < bestCost)
                    {
                        bestCost = row.Cost;
                        bestNodeId = step.NodeId;
                    }
                }
            }
            else if (step.NodeType == NetherFloorNodeType.Event)
            {
                foreach (NetherStrategyVisibleContentRow row in rows)
                {
                    if (row == null || row.NodeId != step.NodeId || row.EventOptions == null)
                        continue;
                    foreach (NetherStrategyVisibleEventOptionEvidence option in row.EventOptions)
                    {
                        if (option?.Effects == null || option.ConditionType != 0)
                            continue;
                        bool hasGold150 = option.Effects.Any(e =>
                            e != null && e.IsKnown && e.EffectKind == NetherEffectKind.NetherGoldUsed && e.Amount == 150);
                        bool hasKeyGain = option.Effects.Any(e =>
                            e != null && e.IsKnown && e.EffectKind == NetherEffectKind.TreasureKeyGain && e.Amount > 0);
                        if (hasGold150 && hasKeyGain && 150 < bestCost)
                        {
                            bestCost = 150;
                            bestNodeId = step.NodeId;
                        }
                    }
                }
            }
        }
        if (bestNodeId > 0 && bestCost < int.MaxValue)
        {
            keyNodeId = bestNodeId;
            keyCost = bestCost;
        }
    }

    private static RouteEncounterKind ClassifyNode(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        NetherFloorNode floor,
        NetherRouteHorizonStep step,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        int availableGold,
        bool isMandatoryKeyShop,
        bool beforeUnsettledCombat,
        out int deterministicGoldDelta,
        out int deterministicKeyDelta,
        out bool startsCombat
    )
    {
        deterministicGoldDelta = 0;
        deterministicKeyDelta = 0;
        startsCombat = false;
        switch (step.NodeType)
        {
            case NetherFloorNodeType.MiniBoss:
                startsCombat = true;
                return RouteEncounterKind.Elite;
            case NetherFloorNodeType.Battle:
                startsCombat = true;
                return RouteEncounterKind.NormalBattle;
            case NetherFloorNodeType.Recovery:
                return RouteEncounterKind.Recovery;
            case NetherFloorNodeType.Shop:
                if (IsEligibleLateShop(snapshot, floor, rows, availableGold))
                    return RouteEncounterKind.EligibleLateShop;
                return isMandatoryKeyShop
                    ? RouteEncounterKind.None
                    : RouteEncounterKind.IneligibleShop;
            case NetherFloorNodeType.Treasure:
                return ClassifyTreasure(floor.NodeId, rows);
            case NetherFloorNodeType.Event:
            case NetherFloorNodeType.Roulette:
            case NetherFloorNodeType.GreedAltar:
                return ClassifyEvent(
                    snapshot,
                    context,
                    floor,
                    step,
                    rows,
                    beforeUnsettledCombat,
                    out deterministicGoldDelta,
                    out deterministicKeyDelta,
                    out startsCombat
                );
            default:
                return RouteEncounterKind.None;
        }
    }

    private static RouteEncounterKind ClassifyTreasure(
        long nodeId,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows
    )
    {
        NetherStrategyVisibleContentRow[] treasures = rows
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.Treasure
                && row.NodeId == nodeId)
            .ToArray();
        if (treasures.Length != 1 || !treasures[0].IsKnown)
            return RouteEncounterKind.OtherTreasure;

        NetherStrategyVisibleContentRow[] rewards = rows
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.Item
                && row.NodeId == nodeId
                && row.EventId == treasures[0].EventId
                && row.IsKnown
                && row.ItemType == 91
                && row.Amount > 0)
            .ToArray();
        if (rewards.Length != 1)
            return RouteEncounterKind.OtherTreasure;

        NetherStrategyVisibleContentRow reward = rewards[0];
        // MItems raw type/rarity and a display Rank do not prove route colour. Only an
        // authoritative typed provider may mark this exact row as canonical rank five.
        if (!NetherCanonicalRewardTierProvider.TryGetRankFiveTier(
                reward,
                nodeId,
                treasures[0].EventId,
                out NetherCanonicalRewardTier tier
            ))
        {
            return RouteEncounterKind.OtherTreasure;
        }
        return tier switch
        {
            NetherCanonicalRewardTier.RedRankFive => RouteEncounterKind.RedRankFiveTreasure,
            NetherCanonicalRewardTier.GoldRankFive
                or NetherCanonicalRewardTier.Nether2GoldBag => RouteEncounterKind.GoldRankFiveTreasure,
            _ => RouteEncounterKind.UncolouredRankFiveTreasure,
        };
    }

    private static int CountEligibleLateShopBags(
        NetherSnapshot snapshot,
        NetherFloorNode floor,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows
    )
    {
        bool floorEligible = snapshot.RunKind == NetherRunKind.Nether2
            ? floor != null
            : floor != null && floor.FloorLevel > 90;
        if (!floorEligible)
            return 0;
        NetherStrategyVisibleContentRow[] shopRows = rows
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.ShopInventory
                && row.NodeId == floor!.NodeId)
            .ToArray();
        if (shopRows.Length == 0
            || shopRows.Any(row => !row.IsKnown
                || row.MasterRowId < 0
                || row.MasterRowId == 0
                    && !NetherCanonicalRewardTierProvider.IsAuthoritativeShopKeyRow(row)
                || row.ContentId < 0
                || row.Amount <= 0
                || row.Cost < 0
                || row.ItemType < 0
                || row.Rank < 0))
        {
            return 0;
        }
        NetherStrategyVisibleContentRow[] exact = shopRows
            .Where(row => NetherCanonicalRewardTierProvider.IsEligibleBagShopRow(row, snapshot.RunKind))
            .ToArray();
        if (exact.Length == 0)
            return 0;
        if (exact.Any(row => row.ContentId <= 0 || row.MasterRowId <= 0))
            return 0;
        if (exact.Select(row => row.ContentId).Distinct().Count() != exact.Length
            || exact.Select(row => row.MasterRowId).Distinct().Count() != exact.Length)
        {
            return 0;
        }
        return exact.Length;
    }

    private static bool IsEligibleLateShop(
        NetherSnapshot snapshot,
        NetherFloorNode floor,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        int availableGold
    ) => availableGold >= 300 && CountEligibleLateShopBags(snapshot, floor, rows) > 0;

    private static RouteEncounterKind ClassifyEvent(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        NetherFloorNode floor,
        NetherRouteHorizonStep step,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        bool beforeUnsettledCombat,
        out int deterministicGoldDelta,
        out int deterministicKeyDelta,
        out bool startsCombat
    )
    {
        deterministicGoldDelta = 0;
        deterministicKeyDelta = 0;
        startsCombat = false;
        NetherStrategyVisibleContentRow[] eventRows = rows
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.Event
                && row.NodeId == floor.NodeId
                && row.EventId > 0
                && row.EventPartId > 0)
            .ToArray();
        if (eventRows.Length == 0)
            return RouteEncounterKind.None;

        long[] eventIds = eventRows.Select(row => row.EventId).Distinct().ToArray();
        if (eventIds.Length != 1)
            return RouteEncounterKind.None;

        NetherStrategyVisibleContentRow[] uniqueParts = eventRows
            .GroupBy(row => row.EventPartId)
            .Where(group => group.Count() == 1)
            .Select(group => group.Single())
            .ToArray();
        if (uniqueParts.Length == 0)
            return RouteEncounterKind.None;

        NetherAutoClimbSettings settings = (context.StrategySettings ?? new NetherAutoClimbSettings()) with
        {
            StrategyMode = context.StrategyMode,
        };
        // Native settlement points are unavailable until Result. Unknown projection therefore
        // retains the explicit Research priority; it never authorizes completed/Equipment order.
        bool incomplete = settings.StrategyMode == NetherStrategyMode.Research
            && context.ResearchIncomplete != false;
        NetherEventStrategyEvidence strategyEvidence = new()
        {
            IsKnown = true,
            Mode = settings.StrategyMode,
            ResearchIncomplete = incomplete,
            HasRouteEvidence = true,
            HasResourceEvidence = true,
            HasSemanticEvidence = true,
        };
        NetherRuntimeInteractivePreEntryCaptureResult? capture = TryGetCapturedInteractivePreEntry(
            snapshot,
            context,
            floor.NodeId,
            out NetherRuntimeInteractivePreEntryCaptureResult foundCapture
        )
            ? foundCapture
            : null;
        if (!TryResolveEventEvaluationState(
                snapshot,
                step,
                capture,
                out NetherSnapshot evaluationSnapshot,
                out IReadOnlyList<NetherErosionModifier> erosionModifiers,
                out IReadOnlyList<NetherErosionModifier>? alternateModifiers
            ))
        {
            return RouteEncounterKind.Unknown;
        }
        NetherEventOption[] options = uniqueParts
            .Select(row => BuildEventOption(
                context,
                floor,
                capture,
                row,
                rows,
                strategyEvidence
            ))
            .ToArray();
        List<NetherEventOption> eligibleOptions = [.. options];
        bool excludedUnprovenBattle = false;
        while (eligibleOptions.Count > 0)
        {
            NetherEventDecision decision = new NetherEventPolicy().DecideEvent(
                evaluationSnapshot,
                eligibleOptions,
                settings,
                erosionModifiers,
                strategyEvidence,
                alternateModifiers
            );
            if (decision.Kind != NetherEventDecisionKind.Select)
                return NoSelectableEventEncounter(excludedUnprovenBattle);

            NetherEventOption? selected = eligibleOptions.FirstOrDefault(option =>
                option.EventId == decision.EventId
                && option.EventPartId == decision.EventPartId
                && option.OptionNumber == decision.OptionNumber);
            if (selected == null)
                return NoSelectableEventEncounter(excludedUnprovenBattle);
            if (decision.StartsBattleAfterSelection)
            {
                startsCombat = true;
                if (decision.Battle is not { IsKnown: true } battle
                    || !HasExactBattleRouteSafetyEvidence(
                        snapshot,
                        context,
                        floor,
                        selected,
                        decision,
                        battle
                    ))
                {
                    // Missing battle route-safety proof excludes only this option so safe
                    // non-battle siblings remain selectable.
                    eligibleOptions.Remove(selected);
                    excludedUnprovenBattle = true;
                    startsCombat = false;
                    continue;
                }
                return battle.SemanticTier switch
                {
                    NetherEventBattleTier.Boss => RouteEncounterKind.EventBoss,
                    NetherEventBattleTier.MiniBoss => RouteEncounterKind.Elite,
                    NetherEventBattleTier.NormalBattle => RouteEncounterKind.NormalBattle,
                    _ => RouteEncounterKind.None,
                };
            }
            if (beforeUnsettledCombat
                && step.NodeType == NetherFloorNodeType.Event
                && (capture?.Input == null || capture.Input.FloorExtendId > 0)
                && selected.ConditionType == 0
                && !selected.Effects.Any(effect =>
                    effect.Kind is NetherEffectKind.OpaqueLotteryReward
                        or NetherEffectKind.AddHappeningCode
                        or NetherEffectKind.ToRoulette
                        or NetherEffectKind.SubNetherGoldRatio))
            {
                long delta = 0;
                long keyDelta = 0;
                foreach (NetherEffect effect in selected.Effects)
                {
                    if (effect.Kind == NetherEffectKind.NetherGoldGain && effect.Amount > 0)
                        delta += effect.Amount;
                    else if (effect.Kind == NetherEffectKind.NetherGoldUsed && effect.Amount > 0)
                        delta -= effect.Amount;
                    else if (effect.Kind == NetherEffectKind.TreasureKeyGain && effect.Amount > 0)
                        keyDelta += effect.Amount;
                    else if (effect.Kind == NetherEffectKind.TreasureKeyUsed && effect.Amount > 0)
                        keyDelta -= effect.Amount;
                }
                deterministicGoldDelta = (int)Math.Clamp(delta, int.MinValue, int.MaxValue);
                deterministicKeyDelta = (int)Math.Clamp(keyDelta, int.MinValue, int.MaxValue);
            }
            return selected.Effects.Any(effect => effect.Kind == NetherEffectKind.AbyssCodeOffer)
                ? RouteEncounterKind.DirectCodeOffer
                : RouteEncounterKind.OrdinaryEventReward;
        }
        return NoSelectableEventEncounter(excludedUnprovenBattle);
    }

    // Route/horizon safety gates floor reachability separately; non-battle unselectable events
    // contribute zero reward (None), while events left with only unproven battle options fail closed (Unknown).
    private static RouteEncounterKind NoSelectableEventEncounter(bool excludedUnprovenBattle) =>
        excludedUnprovenBattle ? RouteEncounterKind.Unknown : RouteEncounterKind.None;

    private static bool TryGetCapturedInteractivePreEntry(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        long floorNodeId,
        out NetherRuntimeInteractivePreEntryCaptureResult capture
    )
    {
        capture = null!;
        if (context.InteractivePreEntry is not { IsSuccess: true } interactive
            || interactive.SnapshotFingerprint != snapshot.Fingerprint
            || !interactive.ByFloorNodeId.TryGetValue(
                floorNodeId,
                out NetherRuntimeInteractivePreEntryCaptureResult? found
            )
            || found is not { IsCaptured: true })
        {
            return false;
        }
        capture = found;
        return true;
    }

    private static bool TryResolveEventEvaluationState(
        NetherSnapshot snapshot,
        NetherRouteHorizonStep step,
        NetherRuntimeInteractivePreEntryCaptureResult? capture,
        out NetherSnapshot evaluationSnapshot,
        out IReadOnlyList<NetherErosionModifier> erosionModifiers,
        out IReadOnlyList<NetherErosionModifier>? alternateModifiers
    )
    {
        evaluationSnapshot = snapshot;
        erosionModifiers = step.ErosionModifiers ?? Array.Empty<NetherErosionModifier>();
        alternateModifiers = null;

        if (capture?.Input is not NetherInteractiveFloorPreEntrySafetyInput input
            || !input.CurrentErosion.HasValue
            || input.DifficultyErosionBonus < 0)
        {
            return true;
        }

        NetherSafetyErosionModifiers safetyModifiers = default;
        if (input.ActiveCodeErosion != null)
        {
            if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                    input.ActiveCodeErosion,
                    out safetyModifiers,
                    out _
                ))
            {
                return false;
            }
            erosionModifiers = safetyModifiers.Confirmed;
            alternateModifiers = safetyModifiers.OptionalCategory.Count > 0
                ? safetyModifiers.Confirmed.Concat(safetyModifiers.OptionalCategory).ToArray()
                : null;
        }

        int effectiveErosion = input.CurrentErosion.Value;
        if (!input.IsAlreadyEnteredFloor
            && input.RunKind == NetherRunKind.Nether2
            && input.DifficultyErosionBonus > 0)
        {
            if (input.ActiveCodeErosion != null)
            {
                if (!Nether2FloorEntryErosionPolicy.TryGetValidEntryErosionBounds(
                        input.RunKind,
                        input.CurrentErosion.Value,
                        input.DifficultyErosionBonus,
                        safetyModifiers.Confirmed,
                        safetyModifiers.OptionalCategory,
                        out _,
                        out effectiveErosion
                    ))
                {
                    return false;
                }
            }
            else
            {
                try
                {
                    effectiveErosion = checked(input.CurrentErosion.Value + input.DifficultyErosionBonus);
                }
                catch (OverflowException)
                {
                    return false;
                }
            }
        }

        evaluationSnapshot = snapshot with
        {
            ErosionPoint = effectiveErosion,
            MaxErosionPoint = Math.Max(
                Math.Max(snapshot.MaxErosionPoint, input.MaxErosionPoint),
                effectiveErosion
            ),
        };
        return true;
    }

    private static bool HasExactBattleRouteSafetyEvidence(
        NetherSnapshot snapshot,
        NetherRouteSafetyContext context,
        NetherFloorNode floor,
        NetherEventOption selected,
        NetherEventDecision decision,
        NetherEventBattleEvidence battle
    )
    {
        if (!TryGetCapturedInteractivePreEntry(snapshot, context, floor.NodeId, out NetherRuntimeInteractivePreEntryCaptureResult capture)
            || capture.Input == null)
        {
            return false;
        }
        NetherRuntimeInteractivePreEntryInputsResult? interactive = context.InteractivePreEntry;

        NetherInteractiveFloorPreEntrySafetyInput input = capture.Input;
        if (input.FloorNodeId != floor.NodeId
            || input.FloorMasterId != floor.FloorId
            || input.CurrentErosion != snapshot.ErosionPoint
            || input.ActiveHpPermille == null)
        {
            return false;
        }

        NetherCharacterState[] activeCharacters = snapshot.Characters
            .Where(character => character.IsActive)
            .OrderBy(character => character.CharacterId)
            .ToArray();
        if (activeCharacters.Length == 0
            || input.ActiveHpPermille.Count != activeCharacters.Length
            || !input.ActiveHpPermille.SequenceEqual(
                activeCharacters.Select(character => character.HpPermille)
            ))
        {
            return false;
        }

        if (capture.Safety?.OptionProjectionByKey != null
            && capture.Safety.OptionProjectionByKey.TryGetValue(
                new NetherInteractiveEventOptionKey(selected.EventId, selected.EventPartId, selected.OptionNumber),
                out NetherInteractiveOptionProjection? projection
            )
            && projection is { IsKnown: true, HasRouteSafetyEvidence: true, RouteSafetyAllowed: true, StartsBattleAfterSelection: true }
            && projection.Battle is { IsKnown: true } provenBattle
            && provenBattle.BattleId == battle.BattleId
            && provenBattle.MapFloorMasterId > 0
            && provenBattle.MapFloorMasterId == battle.MapFloorMasterId
            && provenBattle.SemanticTier == battle.SemanticTier
            && input.ActiveCodeErosion is { ErosionProjectionKnown: true } code
            && !string.IsNullOrEmpty(code.CodeHash))
        {
            return true;
        }

        if (interactive?.TypedSemanticProvider == null)
            return false;
        NetherStrategyTypedSemanticProviderEvidence? inputProvider = input.TypedSemanticProvider;
        if (inputProvider == null
            || !ProvidersEquivalent(inputProvider, interactive.TypedSemanticProvider))
        {
            return false;
        }
        NetherStrategySemanticTierLookup semantic = NetherStrategySemanticTierLookup.Create(inputProvider);
        if (!semantic.TryResolveEventBattleTier(battle.BattleId, battle.BattleType, out NetherEventBattleTier tier)
            || tier != battle.SemanticTier
            || !semantic.TryGetEventBattleRouteSafety(
                selected.EventId,
                selected.EventPartId,
                selected.OptionNumber,
                floor.FloorId,
                floor.NodeId,
                battle.BattleId,
                out NetherEventBattleRouteSafetyProviderEvidence proof
            ))
        {
            return false;
        }

        return proof.ProjectedErosion == decision.ProjectedErosion
            && proof.ProjectedHpDelta == decision.HpDelta
            && proof.CurrentCombatCharacterIds
                .OrderBy(characterId => characterId)
                .SequenceEqual(activeCharacters.Select(character => character.CharacterId));
    }

    private static bool ProvidersEquivalent(
        NetherStrategyTypedSemanticProviderEvidence left,
        NetherStrategyTypedSemanticProviderEvidence right
    ) => (left.CanonicalRewardTiers ?? Array.Empty<NetherCanonicalRewardTierProviderEvidence>())
            .SequenceEqual(right.CanonicalRewardTiers ?? Array.Empty<NetherCanonicalRewardTierProviderEvidence>())
        && (left.EventBattleTiers ?? Array.Empty<NetherEventBattleTierProviderEvidence>())
            .SequenceEqual(right.EventBattleTiers ?? Array.Empty<NetherEventBattleTierProviderEvidence>())
        && (left.EventBattleRouteSafety ?? Array.Empty<NetherEventBattleRouteSafetyProviderEvidence>())
            .SequenceEqual(right.EventBattleRouteSafety ?? Array.Empty<NetherEventBattleRouteSafetyProviderEvidence>())
        && (left.ShopKeyIdentities ?? Array.Empty<NetherShopKeyProviderEvidence>())
            .SequenceEqual(right.ShopKeyIdentities ?? Array.Empty<NetherShopKeyProviderEvidence>());

    private static NetherEventOption BuildEventOption(
        NetherRouteSafetyContext context,
        NetherFloorNode floor,
        NetherRuntimeInteractivePreEntryCaptureResult? capture,
        NetherStrategyVisibleContentRow row,
        IReadOnlyList<NetherStrategyVisibleContentRow> visibleRows,
        NetherEventStrategyEvidence strategyEvidence
    )
    {
        NetherStrategyVisibleEventOptionEvidence[] visibleOptions = (row.EventOptions ?? Array.Empty<NetherStrategyVisibleEventOptionEvidence>())
            .Where(option => option != null && option.EventPartId == row.EventPartId && option.OptionNumber > 0)
            .ToArray();
        int optionNumber = visibleOptions.Length == 1 ? visibleOptions[0].OptionNumber : 1;
        string? unknown = !row.IsKnown
            ? string.IsNullOrWhiteSpace(row.UnknownReason) ? "unknown-event-part" : row.UnknownReason
            : visibleOptions.Length != 1
                ? "ambiguous-event-option"
                : null;
        var effects = new List<NetherEffect>();
        if (unknown == null)
        {
            foreach (NetherStrategyVisibleEventEffectEvidence? effect in visibleOptions[0].Effects ?? Array.Empty<NetherStrategyVisibleEventEffectEvidence>())
            {
                if (effect == null)
                {
                    unknown = "null-event-effect";
                    break;
                }
                if (!effect.IsPresent)
                    continue;
                effects.Add(MapEventEffect(effect, row, visibleRows));
            }
            if (unknown == null)
            {
                try
                {
                    effects = new List<NetherEffect>(
                        NetherEventNativeMapping.CoalesceAdditiveScalarEffects(effects)
                    );
                }
                catch (OverflowException)
                {
                    unknown = "event-effect-overflow";
                }
            }
            if (unknown == null && effects.Count is < 1 or > 4)
                unknown = "invalid-event-effect-count";
        }
        if (unknown != null)
        {
            effects =
            [
                new NetherEffect(NetherEffectKind.Unknown, 0)
                {
                    Known = false,
                    ContentKnown = false,
                },
            ];
        }

        var option = new NetherEventOption(optionNumber, effects)
        {
            EventId = row.EventId,
            EventPartId = row.EventPartId,
            FloorId = floor.FloorId,
            NodeId = floor.NodeId,
            RequiresExactBinding = true,
            ConditionType = visibleOptions.Length == 1 ? visibleOptions[0].ConditionType : 0,
            ConditionParameter = visibleOptions.Length == 1 ? visibleOptions[0].ConditionParameter : 0,
            UnknownReason = unknown ?? string.Empty,
            StrategyEvidence = strategyEvidence,
        };
        NetherInteractiveEventOptionKey key = new(row.EventId, row.EventPartId, optionNumber);
        if (capture?.Safety?.OptionProjectionByKey != null
            && capture.Safety.OptionProjectionByKey.TryGetValue(
                key,
                out NetherInteractiveOptionProjection? projection
            )
            && projection != null
            && !projection.RouteSafetyAllowed
            && projection.FirstFailingHardGate != NetherInteractiveOptionHardGate.BattleRouteSafety)
        {
            option = option with
            {
                HasRouteSafetyEvidence = true,
                RouteSafetyAllowed = false,
                RouteSafetyUnknownReason = string.IsNullOrWhiteSpace(projection.RouteSafetyUnknownReason)
                    ? "interactive-pre-entry-option-rejected"
                    : projection.RouteSafetyUnknownReason,
            };
        }
        if (context.EventProcurementCommitments.TryGetValue(
                key,
                out NetherEventProcurementBudget budget
            ) && budget.IsValid)
        {
            option = option with
            {
                CommittedGoldMinimum = budget.GoldMinimum,
                CommittedKeyMinimum = budget.KeyMinimum,
            };
        }
        return option;
    }

    private static NetherEffect MapEventEffect(
        NetherStrategyVisibleEventEffectEvidence evidence,
        NetherStrategyVisibleContentRow eventRow,
        IReadOnlyList<NetherStrategyVisibleContentRow> rows
    )
    {
        if (!evidence.IsKnown
            || evidence.EffectKind == NetherEffectKind.Unknown
            || evidence.Amount < 0
            || evidence.Amount > int.MaxValue)
        {
            return UnknownEffect();
        }
        NetherEffect effect = new(evidence.EffectKind, (int)evidence.Amount)
        {
            ContentId = evidence.ContentId,
        };
        if (evidence.EffectKind == NetherEffectKind.Battle)
        {
            if (evidence.Amount <= 0)
                return UnknownEffect();
            NetherStrategyVisibleContentRow[] battles = rows
                .Where(row => row != null
                    && (row.Kind is NetherStrategyVisibleContentKind.Battle or NetherStrategyVisibleContentKind.Boss)
                    && row.NodeId == eventRow.NodeId
                    && row.EventId == eventRow.EventId
                    && row.EventPartId == eventRow.EventPartId)
                .ToArray();
            if (battles.Length != 1
                || !battles[0].IsKnown
                || battles[0].MasterRowId <= 0
                || battles[0].BattleStageId <= 0
                || battles[0].CodeDropRatio < 0
                || battles[0].EventBattleTier == NetherEventBattleTier.Unknown)
            {
                return UnknownEffect();
            }
            NetherStrategyVisibleContentRow battle = battles[0];
            effect = effect with
            {
                IsOptionalBattle = true,
                BattleEvidence = new NetherEventBattleEvidence(
                    battle.MasterRowId,
                    battle.BattleStageId,
                    battle.BattleType,
                    battle.CodeDropRatio,
                    battle.EventBattleTier
                )
                {
                    MapFloorMasterId = battle.MapFloorMasterId,
                },
            };
        }
        else if (evidence.EffectKind == NetherEffectKind.Item)
        {
            NetherStrategyVisibleContentRow[] rewards = rows
                .Where(row => row != null
                    && row.Kind == NetherStrategyVisibleContentKind.Item
                    && row.NodeId == eventRow.NodeId
                    && row.EventId == eventRow.EventId
                    && row.EventPartId == eventRow.EventPartId
                    && row.IsKnown)
                .ToArray();
            if (rewards.Length != 1
                || !NetherCanonicalRewardTierProvider.TryGetTypedRewardEvidence(
                    rewards[0],
                    out NetherEventRewardEvidence rewardEvidence
                ))
            {
                return UnknownEffect();
            }
            effect = effect with
            {
                RewardEvidence = rewardEvidence,
            };
        }
        return effect;
    }

    private static NetherEffect UnknownEffect() => new(NetherEffectKind.Unknown, 0)
    {
        Known = false,
        ContentKnown = false,
    };

    private enum RouteEncounterKind
    {
        None,
        Unknown,
        RedRankFiveTreasure,
        GoldRankFiveTreasure,
        UncolouredRankFiveTreasure,
        EligibleLateShop,
        EventBoss,
        Elite,
        NormalBattle,
        DirectCodeOffer,
        OrdinaryEventReward,
        Recovery,
        IneligibleShop,
        OtherTreasure,
    }
}
