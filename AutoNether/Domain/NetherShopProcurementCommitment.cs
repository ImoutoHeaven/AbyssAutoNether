#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>Exact branch-local Shop child order for a proven rank-five Treasure objective.</summary>
internal sealed record NetherShopProcurementCommitment
{
    public bool IsKnown { get; init; }
    public bool RequiresRankFiveKey { get; init; }
    public NetherRankFiveTreasureIdentity? Objective { get; init; }
    public long KeyContentId { get; init; }
    public int KeyCost { get; init; } = 200;
    public bool RequiresRankFiveBag { get; init; }
    public long BagContentId { get; init; }
    public int BagCost { get; init; } = 300;
    public string UnknownReason { get; init; } = string.Empty;

    public bool IsValid => IsKnown
        && (!RequiresRankFiveKey || KeyContentId > 0)
        && (!RequiresRankFiveKey || KeyCost is 100 or 200)
        && (!RequiresRankFiveKey || Objective is { IsValid: true })
        && (!RequiresRankFiveBag || BagContentId > 0)
        && (!RequiresRankFiveBag || BagCost == 300);
}
