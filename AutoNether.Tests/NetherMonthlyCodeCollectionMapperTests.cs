#nullable enable

using System;
using System.Collections.Generic;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherMonthlyCodeCollectionMapperTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SelectActiveTerm_PicksLatestStartAtThenHighestId()
    {
        var terms = new[]
        {
            new NetherRawMissionTerm(10, Now.AddDays(-10), Now.AddDays(10)),
            new NetherRawMissionTerm(20, Now.AddDays(-5), Now.AddDays(10)),
            new NetherRawMissionTerm(25, Now.AddDays(-5), Now.AddDays(10)),
            new NetherRawMissionTerm(99, Now.AddDays(1), Now.AddDays(20)), // future
            new NetherRawMissionTerm(100, Now.AddDays(-30), Now), // expired at exact boundary
        };

        NetherRawMissionTerm? selected = NetherMonthlyCodeCollectionMapper.SelectActiveTerm(terms, Now);

        Assert.NotNull(selected);
        Assert.Equal(25, selected!.Id);
    }

    [Fact]
    public void Map_ClassifiesAllTiersAndMissingFamilyAsUnknown()
    {
        var terms = new[]
        {
            new NetherRawMissionTerm(7, Now.AddDays(-10), Now.AddDays(20)),
        };
        var missions = new[]
        {
            // Rush: complete & all claimed
            new NetherRawMonthlyMissionRow(1, 4, 120001, 7, 1, 5, 20, 1),
            new NetherRawMonthlyMissionRow(2, 4, 120001, 7, 1, 20, 20, 1),
            // Impact: complete & at least one unclaimed -> EligibleToClaim
            new NetherRawMonthlyMissionRow(3, 4, 120001, 7, 2, 5, 20, 1),
            new NetherRawMonthlyMissionRow(4, 4, 120001, 7, 2, 20, 20, 0),
            // Safe: incomplete (7 / 10 / 20) -> next 10, remaining 3
            new NetherRawMonthlyMissionRow(5, 4, 120001, 7, 3, 5, 7, 1),
            new NetherRawMonthlyMissionRow(6, 4, 120001, 7, 3, 10, 7, 0),
            new NetherRawMonthlyMissionRow(7, 4, 120001, 7, 3, 20, 7, 0),
            // Risk: missing -> Unknown
            // Noise rows with wrong mission_type / situation_type / term_id
            new NetherRawMonthlyMissionRow(99, 3, 120001, 7, 4, 5, 1, 0),
            new NetherRawMonthlyMissionRow(100, 4, 999999, 7, 4, 5, 1, 0),
            new NetherRawMonthlyMissionRow(101, 4, 120001, 8, 4, 5, 1, 0),
        };

        var input = new NetherMonthlyMissionSyncInput(
            Now,
            terms,
            missions,
            AcquiredCodeIds: new long[] { 10001 },
            SessionProvisionalAcquiredCodeIds: new long[] { 110002 },
            CodexAvailable: true,
            CodexOwnedCodeIds: new long[] { 10001, 10002 }
        );

        NetherMonthlyCodeCollectionSnapshot snapshot = NetherMonthlyCodeCollectionMapper.Map(input);

        Assert.True(snapshot.HasAuthoritativeTerm);
        Assert.Equal(7, snapshot.TermId);
        Assert.True(snapshot.HasIncompleteFamily);

        NetherMonthlyFamilyProgress rush = snapshot.GetFamilyProgress(NetherCodeFamily.Rush);
        Assert.Equal(NetherMonthlyMissionTier.Claimed, rush.Tier);
        Assert.Equal(0, rush.NextMilestone);
        Assert.Equal(int.MaxValue, rush.RemainingToNextMilestone);

        NetherMonthlyFamilyProgress impact = snapshot.GetFamilyProgress(NetherCodeFamily.Impact);
        Assert.Equal(NetherMonthlyMissionTier.EligibleToClaim, impact.Tier);
        Assert.Equal(0, impact.NextMilestone);

        NetherMonthlyFamilyProgress safe = snapshot.GetFamilyProgress(NetherCodeFamily.Safe);
        Assert.Equal(NetherMonthlyMissionTier.Incomplete, safe.Tier);
        Assert.Equal(7, safe.CurrentProgress);
        Assert.Equal(10, safe.NextMilestone);
        Assert.Equal(20, safe.MaxMilestone);
        Assert.Equal(3, safe.RemainingToNextMilestone);

        NetherMonthlyFamilyProgress risk = snapshot.GetFamilyProgress(NetherCodeFamily.Risk);
        Assert.Equal(NetherMonthlyMissionTier.Unknown, risk.Tier);

        Assert.Contains(10001L, snapshot.AcquiredCodeIds);
        Assert.Contains(110002L, snapshot.AcquiredCodeIds);
        Assert.Empty(snapshot.SessionProvisionalAcquiredCodeIds);

        Assert.Equal(NetherMonthlyCodeNovelty.AlreadyCollectedThisTerm, snapshot.ClassifyNovelty(10001));
        Assert.Equal(NetherMonthlyCodeNovelty.LikelyUncollected, snapshot.ClassifyNovelty(10002));
        Assert.Equal(NetherMonthlyCodeNovelty.GuaranteedUncollected, snapshot.ClassifyNovelty(10003));
    }

    [Fact]
    public void Map_WithoutActiveTerm_ReturnsUnknownFamiliesAndPreservesCodex()
    {
        var input = new NetherMonthlyMissionSyncInput(
            Now,
            Terms: Array.Empty<NetherRawMissionTerm>(),
            Missions: Array.Empty<NetherRawMonthlyMissionRow>(),
            AcquiredCodeIds: new long[] { 10001 },
            SessionProvisionalAcquiredCodeIds: new long[] { 10005 },
            CodexAvailable: true,
            CodexOwnedCodeIds: new long[] { 10001, 10002 }
        );

        NetherMonthlyCodeCollectionSnapshot snapshot = NetherMonthlyCodeCollectionMapper.Map(input);

        Assert.False(snapshot.HasAuthoritativeTerm);
        Assert.Equal(0, snapshot.TermId);
        Assert.False(snapshot.HasIncompleteFamily);
        Assert.Equal(NetherMonthlyMissionTier.Unknown, snapshot.GetFamilyProgress(NetherCodeFamily.Rush).Tier);
        Assert.Contains(10005L, snapshot.SessionProvisionalAcquiredCodeIds);
        Assert.Equal(NetherMonthlyCodeNovelty.GuaranteedUncollected, snapshot.ClassifyNovelty(10009));
    }
}
