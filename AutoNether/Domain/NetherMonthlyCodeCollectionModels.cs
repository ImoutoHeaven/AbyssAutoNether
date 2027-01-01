#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal enum NetherMonthlyMissionTier
{
    Unknown = 0,
    Claimed,
    EligibleToClaim,
    Incomplete,
}

internal enum NetherMonthlyCodeNovelty
{
    GuaranteedUncollected = 0,
    LikelyUncollected = 1,
    AlreadyCollectedThisTerm = 2,
}

internal sealed record NetherMonthlyFamilyProgress(
    NetherCodeFamily Family,
    int CurrentProgress,
    int NextMilestone,
    int MaxMilestone,
    NetherMonthlyMissionTier Tier
)
{
    public int RemainingToNextMilestone =>
        Tier == NetherMonthlyMissionTier.Incomplete
            ? Math.Max(0, NextMilestone - CurrentProgress)
            : int.MaxValue;

    public static NetherMonthlyFamilyProgress Unknown(NetherCodeFamily family) =>
        new(family, 0, 0, 0, NetherMonthlyMissionTier.Unknown);
}

internal sealed record NetherMonthlyCodeCollectionSnapshot
{
    public bool HasAuthoritativeTerm { get; init; }
    public long TermId { get; init; }
    public DateTimeOffset TermStartAt { get; init; }
    public DateTimeOffset TermEndAt { get; init; }
    public DateTimeOffset LastMissionSyncAt { get; init; }
    public IReadOnlyDictionary<NetherCodeFamily, NetherMonthlyFamilyProgress> Families { get; init; } =
        new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>();
    public IReadOnlyCollection<long> AcquiredCodeIds { get; init; } = Array.Empty<long>();
    public bool CodexAvailable { get; init; }
    public IReadOnlyCollection<long> CodexOwnedCodeIds { get; init; } = Array.Empty<long>();
    public IReadOnlyCollection<long> SessionProvisionalAcquiredCodeIds { get; init; } = Array.Empty<long>();

    public bool HasIncompleteFamily =>
        HasAuthoritativeTerm
        && Families.Values.Any(family => family.Tier == NetherMonthlyMissionTier.Incomplete);

    public NetherMonthlyFamilyProgress GetFamilyProgress(NetherCodeFamily family) =>
        Families != null && Families.TryGetValue(family, out NetherMonthlyFamilyProgress? progress) && progress != null
            ? progress
            : NetherMonthlyFamilyProgress.Unknown(family);

    public NetherMonthlyCodeNovelty ClassifyNovelty(long codeId)
    {
        if (CodexAvailable && !CodexOwnedCodeIds.Contains(codeId))
            return NetherMonthlyCodeNovelty.GuaranteedUncollected;
        if (AcquiredCodeIds.Contains(codeId) || SessionProvisionalAcquiredCodeIds.Contains(codeId))
            return NetherMonthlyCodeNovelty.AlreadyCollectedThisTerm;
        return NetherMonthlyCodeNovelty.LikelyUncollected;
    }
}

internal sealed record NetherRawMissionTerm(
    long Id,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt
);

internal sealed record NetherRawMonthlyMissionRow(
    long MissionId,
    int MissionType,
    int SituationType,
    long TermId,
    int TargetId,
    int RequireValue,
    int CurrentProgress,
    int IsReceived
);

internal sealed record NetherMonthlyMissionSyncInput(
    DateTimeOffset ServerTime,
    IReadOnlyList<NetherRawMissionTerm> Terms,
    IReadOnlyList<NetherRawMonthlyMissionRow> Missions,
    IReadOnlyCollection<long> AcquiredCodeIds,
    IReadOnlyCollection<long> SessionProvisionalAcquiredCodeIds,
    bool CodexAvailable,
    IReadOnlyCollection<long> CodexOwnedCodeIds
);
