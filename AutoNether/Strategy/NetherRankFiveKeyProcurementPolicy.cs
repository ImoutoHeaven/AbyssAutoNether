#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal static class NetherRankFiveKeyProcurementPredicates
{
    internal static bool IsExactEventGold150KeyOption(
        NetherStrategyVisibleEventOptionEvidence? option
    ) => IsExactPaymentAndKeyOption(option, NetherEffectKind.NetherGoldUsed, 150);

    internal static bool IsExactHpPaidEventKeyOption(
        NetherStrategyVisibleEventOptionEvidence? option
    ) => IsExactPaymentAndKeyOption(option, NetherEffectKind.Damage, 80)
        || IsExactPaymentAndKeyOption(option, NetherEffectKind.Damage, 800);

    internal static bool IsExactErosionPaidEventKeyOption(
        NetherStrategyVisibleEventOptionEvidence? option
    ) => IsExactPaymentAndKeyOption(option, NetherEffectKind.Erosion, 80);

    internal static bool IsExactPaymentAndKeyOption(
        NetherStrategyVisibleEventOptionEvidence? option,
        NetherEffectKind paymentKind,
        int paymentAmount
    ) => option != null
        && option.Effects != null
        && option.Effects.Count(effect => effect.IsPresent) == 2
        && option.Effects.All(effect => !effect.IsPresent || effect.IsKnown)
        && option.Effects.Count(effect => effect.IsPresent
            && effect.EffectKind == paymentKind
            && effect.Amount == paymentAmount) == 1
        && option.Effects.Count(effect => effect.IsPresent
            && effect.EffectKind == NetherEffectKind.TreasureKeyGain
            && effect.Amount == 1) == 1;
}



/// <summary>
/// Evaluates only exact, selected-branch evidence for the rank-five Treasure key objective. It
/// does not search hidden floors or invent a key semantic from a raw shop content type.
/// </summary>
internal sealed class NetherRankFiveKeyProcurementPolicy
{
    public NetherRankFiveKeyProcurementDecision Evaluate(NetherRankFiveKeyProcurementInput input)
    {
        if (input == null
            || input.CurrentNetherGold < 0
            || input.CurrentTreasureKeys < 0
            || input.ActiveHpPermille == null
            || input.ActiveHpPermille.Count == 0
            || input.ActiveHpPermille.Any(value => value is < 0 or > 1000)
            || input.SelectedPathNodeIds == null
            || input.HardSafeNodeIds == null
            || input.Floors == null
            || input.ContentRows == null)
        {
            return NetherRankFiveKeyProcurementDecision.Unknown("rank-five-procurement-input-invalid");
        }
        if (input.EffectiveTreasureMode == NetherTreasureMode.Avoid)
        {
            return new NetherRankFiveKeyProcurementDecision
            {
                IsKnown = true,
                Detail = "treasure-mode-avoid:zero-key-commitments",
            };
        }
        if (input.CurrentTreasureKeys > 0)
        {
            return new NetherRankFiveKeyProcurementDecision
            {
                IsKnown = true,
                Detail = "held-treasure-key-satisfies-objective",
            };
        }
        if (!HasCompleteSafeBossPath(input))
            return NetherRankFiveKeyProcurementDecision.Unknown("rank-five-objective-path-unavailable");

        Dictionary<long, NetherFloorNode> floors = input.Floors
            .Where(floor => floor != null && floor.NodeId > 0)
            .GroupBy(floor => floor.NodeId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        int objectiveIndex = -1;
        NetherStrategyVisibleContentRow? objectiveTreasure = null;
        NetherRankFiveTreasureIdentity objectiveIdentity = default;
        foreach ((NetherStrategyVisibleContentRow treasure, NetherRankFiveTreasureIdentity identity)
            in FindRankFiveTreasureObjectives(input.ContentRows))
        {
            int index = NetherPathIndexUtility.PathIndexOf(input.SelectedPathNodeIds, treasure.NodeId);
            if (index <= 0)
                continue;
            if (objectiveTreasure != null)
                return NetherRankFiveKeyProcurementDecision.Unknown("ambiguous-rank-five-treasure-objective");
            objectiveTreasure = treasure;
            objectiveIndex = index;
            objectiveIdentity = identity;
        }

        if (objectiveTreasure == null
            || objectiveIndex <= 0
            || !objectiveIdentity.IsValid
            || !floors.TryGetValue(objectiveTreasure.NodeId, out NetherFloorNode? objectiveFloor)
            || objectiveFloor == null)
        {
            return new NetherRankFiveKeyProcurementDecision
            {
                IsKnown = true,
                Detail = "no-known-rank-five-treasure-on-selected-branch",
            };
        }

        NetherStrategyVisibleContentRow[] branchRows = input.ContentRows
            .Where(row => row != null
                && row.IsKnown
                && NetherPathIndexUtility.PathIndexOf(input.SelectedPathNodeIds, row.NodeId) > 0
                && NetherPathIndexUtility.PathIndexOf(input.SelectedPathNodeIds, row.NodeId) < objectiveIndex)
            .ToArray();
        bool hasEvent150 = TryFindExactEventSource(
            branchRows,
            NetherRankFiveKeyProcurementPredicates.IsExactEventGold150KeyOption,
            out NetherStrategyVisibleContentRow? event150Row,
            out NetherStrategyVisibleEventOptionEvidence? event150Option
        );
        bool hasShop200 = TryFindExactShopSource(
            branchRows,
            out NetherStrategyVisibleContentRow? shop200Row
        );

        bool canAffordEvent150 = hasEvent150 && input.CurrentNetherGold >= 150;
        bool canAffordShopKey = hasShop200 && input.CurrentNetherGold >= shop200Row!.Cost;
        if (canAffordEvent150 || canAffordShopKey)
        {
            if (canAffordShopKey && (!canAffordEvent150 || shop200Row!.Cost < 150))
            {
                return CurrencyDecision(
                    objectiveIdentity,
                    NetherKeyProcurementSourceKind.ShopGold200,
                    shop200Row!.Cost,
                    shop200Row,
                    sourceOption: null
                );
            }
            return CurrencyDecision(
                objectiveIdentity,
                NetherKeyProcurementSourceKind.EventGold150,
                150,
                event150Row!,
                event150Option!
            );
        }

        bool hasHpKey = TryFindExactEventSource(
            branchRows,
            NetherRankFiveKeyProcurementPredicates.IsExactHpPaidEventKeyOption,
            out NetherStrategyVisibleContentRow? hpKeyRow,
            out NetherStrategyVisibleEventOptionEvidence? hpKeyOption
        );
        if (hasHpKey)
        {
            long hpKeyDamageAmount = hpKeyOption!.Effects
                .First(effect => effect.IsPresent && effect.EffectKind == NetherEffectKind.Damage)
                .Amount;
            if (input.ActiveHpPermille.Any(hp => hp > hpKeyDamageAmount))
            {
                return new NetherRankFiveKeyProcurementDecision
                {
                    IsKnown = true,
                    HasMandatoryObjective = true,
                    Objective = objectiveIdentity,
                    SourceKind = NetherKeyProcurementSourceKind.HpPaidEventKey,
                    AllowsPartialPartyDeath = true,
                    AllowsHpFallback = false,
                    Commitment = EventCommitment(
                        objectiveIdentity,
                        NetherKeyProcurementSourceKind.HpPaidEventKey,
                        hpKeyRow!,
                        hpKeyOption!,
                        goldCost: 0
                    ),
                    Detail = $"exact-{hpKeyDamageAmount}-hp-event-key-group-survival",
                };
            }
        }

        bool hasErosionKey = TryFindExactEventSource(
            branchRows,
            NetherRankFiveKeyProcurementPredicates.IsExactErosionPaidEventKeyOption,
            out NetherStrategyVisibleContentRow? erosionKeyRow,
            out NetherStrategyVisibleEventOptionEvidence? erosionKeyOption
        );
        bool erosionGate = input.MaximumBattleEntryErosionPoint.HasValue
            && input.MaximumBattleEntryErosionPoint.Value <= 70
            && input.RecoveryToSeventyOrBelowCertainBeforeNextBattle;
        if (hasErosionKey && erosionGate)
        {
            return new NetherRankFiveKeyProcurementDecision
            {
                IsKnown = true,
                HasMandatoryObjective = true,
                Objective = objectiveIdentity,
                SourceKind = NetherKeyProcurementSourceKind.ErosionPaidEventKey,
                ErosionAmountIsExactEighty = true,
                Commitment = EventCommitment(
                    objectiveIdentity,
                    NetherKeyProcurementSourceKind.ErosionPaidEventKey,
                    erosionKeyRow!,
                    erosionKeyOption!,
                    goldCost: 0
                ),
                Detail = "exact-80-erosion-event-key-with-recovery-gate",
            };
        }

        // The objective is still legal through the approved Treasure HP payment. The caller must
        // attach the exact rank-five partial-death proof to that Treasure option before mutation.
        return new NetherRankFiveKeyProcurementDecision
        {
            IsKnown = true,
            HasMandatoryObjective = true,
            Objective = objectiveIdentity,
            SourceKind = NetherKeyProcurementSourceKind.None,
            AllowsHpFallback = true,
            Detail = "no-affordable-exact-key-source-use-treasure-hp-fallback",
        };
    }

    public static IReadOnlySet<long> FindKnownObjectiveNodes(
        int currentTreasureKeys,
        NetherStrategyVisibleMapEvidence? visibleMap
    )
    {
        if (currentTreasureKeys > 0 || visibleMap?.ContentRows == null)
            return new HashSet<long>();
        var objectives = new HashSet<long>();
        foreach ((NetherStrategyVisibleContentRow treasure, NetherRankFiveTreasureIdentity _) in
            FindRankFiveTreasureObjectives(visibleMap.ContentRows))
        {
            objectives.Add(treasure.NodeId);
        }
        return objectives;
    }

    private static NetherRankFiveKeyProcurementDecision CurrencyDecision(
        NetherRankFiveTreasureIdentity objective,
        NetherKeyProcurementSourceKind sourceKind,
        int goldCost,
        NetherStrategyVisibleContentRow sourceRow,
        NetherStrategyVisibleEventOptionEvidence? sourceOption
    ) => new()
    {
        IsKnown = true,
        HasMandatoryObjective = true,
        Objective = objective,
        SourceKind = sourceKind,
        GoldCost = goldCost,
        Commitment = sourceKind == NetherKeyProcurementSourceKind.ShopGold200
            ? new NetherRankFiveKeyProcurementCommitment
            {
                Objective = objective,
                SourceKind = sourceKind,
                SourceNodeId = sourceRow.NodeId,
                SourceContentId = sourceRow.ContentId,
                GoldCost = goldCost,
            }
            : EventCommitment(objective, sourceKind, sourceRow, sourceOption!, goldCost),
        Detail = "exact-visible-branch-currency-key-source",
    };

    private static NetherRankFiveKeyProcurementCommitment EventCommitment(
        NetherRankFiveTreasureIdentity objective,
        NetherKeyProcurementSourceKind sourceKind,
        NetherStrategyVisibleContentRow row,
        NetherStrategyVisibleEventOptionEvidence option,
        int goldCost
    ) => new()
    {
        Objective = objective,
        SourceKind = sourceKind,
        SourceNodeId = row.NodeId,
        SourceEventId = row.EventId,
        SourceEventPartId = option.EventPartId > 0 ? option.EventPartId : row.EventPartId,
        SourceOptionNumber = option.OptionNumber,
        GoldCost = goldCost,
    };

    internal static bool TryFindRankFiveTreasureIdentity(
        IReadOnlyList<NetherStrategyVisibleContentRow>? rows,
        NetherStrategyVisibleContentRow treasure,
        out NetherRankFiveTreasureIdentity identity
    )
    {
        identity = default;
        if (rows == null || treasure == null || !treasure.IsKnown
            || treasure.Kind != NetherStrategyVisibleContentKind.Treasure
            || treasure.NodeId <= 0 || treasure.EventId <= 0)
            return false;
        NetherStrategyVisibleContentRow[] rewards = rows
            .Where(row => IsRankFiveTreasureReward(row, treasure.NodeId, treasure.EventId))
            .ToArray();
        if (rewards.Length != 1)
            return false;
        identity = new NetherRankFiveTreasureIdentity(
            treasure.NodeId,
            treasure.EventId,
            rewards[0].EventPartId
        );
        return identity.IsValid;
    }

    private static IEnumerable<(NetherStrategyVisibleContentRow Row, NetherRankFiveTreasureIdentity Identity)>
        FindRankFiveTreasureObjectives(IReadOnlyList<NetherStrategyVisibleContentRow>? rows)
    {
        foreach (NetherStrategyVisibleContentRow treasure in rows ?? Array.Empty<NetherStrategyVisibleContentRow>())
        {
            if (treasure == null
                || treasure.Kind != NetherStrategyVisibleContentKind.Treasure
                || !treasure.IsKnown
                || treasure.NodeId <= 0
                || !TryFindRankFiveTreasureIdentity(rows, treasure, out NetherRankFiveTreasureIdentity identity))
                continue;
            yield return (treasure, identity);
        }
    }

    /// <summary>
    /// One shared native-visible reward predicate used by both objective discovery and identity
    /// construction. Raw UniqueWeapon rarity is not semantic proof; only the canonical typed
    /// provider may mark this exact row as rank five.
    /// </summary>
    internal static bool IsRankFiveTreasureReward(
        NetherStrategyVisibleContentRow? row,
        long treasureNodeId,
        long treasureEventId
    ) => NetherCanonicalRewardTierProvider.TryGetRankFiveTier(
        row,
        treasureNodeId,
        treasureEventId,
        out _
    );

    private static bool TryFindExactEventSource(
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        Func<NetherStrategyVisibleEventOptionEvidence, bool> optionPredicate,
        out NetherStrategyVisibleContentRow? sourceRow,
        out NetherStrategyVisibleEventOptionEvidence? sourceOption
    )
    {
        var matches = new List<(NetherStrategyVisibleContentRow Row, NetherStrategyVisibleEventOptionEvidence Option)>();
        foreach (NetherStrategyVisibleContentRow row in rows ?? Array.Empty<NetherStrategyVisibleContentRow>())
        {
            if (row == null || row.Kind != NetherStrategyVisibleContentKind.Event || !row.IsKnown)
                continue;
            foreach (NetherStrategyVisibleEventOptionEvidence option in row.EventOptions ?? Array.Empty<NetherStrategyVisibleEventOptionEvidence>())
            {
                if (option != null && optionPredicate(option))
                    matches.Add((row, option));
            }
        }
        if (matches.Count != 1)
        {
            sourceRow = null;
            sourceOption = null;
            return false;
        }
        sourceRow = matches[0].Row;
        sourceOption = matches[0].Option;
        return true;
    }

    private static bool TryFindExactShopSource(
        IReadOnlyList<NetherStrategyVisibleContentRow> rows,
        out NetherStrategyVisibleContentRow? sourceRow
    )
    {
        NetherStrategyVisibleContentRow[] matches = (rows ?? Array.Empty<NetherStrategyVisibleContentRow>())
            .Where(row => row != null
                && row.Kind == NetherStrategyVisibleContentKind.ShopInventory
                && row.IsKnown
                && NetherCanonicalRewardTierProvider.IsAuthoritativeShopKeyRow(row)
                && row.UsesNetherGold
                && row.Cost is 100 or 200
                && row.ContentId > 0
                && row.Amount > 0)
            .ToArray();
        sourceRow = matches.Length == 1 ? matches[0] : null;
        return sourceRow != null;
    }

    private static bool HasCompleteSafeBossPath(NetherRankFiveKeyProcurementInput input)
    {
        if (input.SelectedPathNodeIds.Count < 2
            || input.SelectedPathNodeIds.Distinct().Count() != input.SelectedPathNodeIds.Count)
        {
            return false;
        }
        for (int index = 0; index < input.SelectedPathNodeIds.Count; index++)
        {
            long nodeId = input.SelectedPathNodeIds[index];
            if (nodeId <= 0
                || (index != 0 || nodeId != input.AlreadyEnteredNodeId)
                    && !input.HardSafeNodeIds.Contains(nodeId))
            {
                return false;
            }
        }
        Dictionary<long, NetherFloorNode> floors = input.Floors
            .Where(floor => floor != null && floor.NodeId > 0)
            .GroupBy(floor => floor.NodeId)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        return floors.TryGetValue(input.SelectedPathNodeIds[^1], out NetherFloorNode? terminal)
            && terminal.NodeType == NetherFloorNodeType.Boss;
    }

}
