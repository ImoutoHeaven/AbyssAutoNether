#nullable enable

using System;
using System.IO;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherMonthlyCodeCollectionStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    public NetherMonthlyCodeCollectionStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "AutoNetherMonthlyStoreTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }

    private NetherMonthlyCodeCollectionStore CreateStore() => new()
    {
        ConfigPathOverrideForTests = _tempRoot,
    };

    [Fact]
    public void ProvisionalAcquisitions_StayInMemoryUntilFirstValidSync()
    {
        NetherMonthlyCodeCollectionStore store = CreateStore();

        bool added = store.RecordAcquiredCodes(new long[] { 10001, 10002 }, Now);
        Assert.True(added);
        Assert.False(store.HasAuthoritativeTerm);
        Assert.False(File.Exists(store.LedgerPath));
        Assert.Contains(10001L, store.SessionProvisionalAcquiredCodeIds);

        var sync = new NetherMonthlyMissionSyncInput(
            Now,
            new[] { new NetherRawMissionTerm(10, Now.AddDays(-5), Now.AddDays(25)) },
            new[] { new NetherRawMonthlyMissionRow(1, 4, 120001, 10, 1, 5, 2, 0) },
            Array.Empty<long>(),
            Array.Empty<long>(),
            CodexAvailable: true,
            CodexOwnedCodeIds: Array.Empty<long>()
        );

        NetherMonthlyCodeCollectionSnapshot snapshot = store.ApplyMissionSync(sync);

        Assert.True(snapshot.HasAuthoritativeTerm);
        Assert.True(File.Exists(store.LedgerPath));
        Assert.Contains(10001L, store.AcquiredCodeIds);
        Assert.Contains(10002L, store.AcquiredCodeIds);
        Assert.Empty(store.SessionProvisionalAcquiredCodeIds);

        // Round-trip from disk
        NetherMonthlyCodeCollectionStore reloaded = CreateStore();
        reloaded.EnsureLoaded(Now);
        Assert.True(reloaded.HasAuthoritativeTerm);
        Assert.Equal(10, reloaded.TermId);
        Assert.Contains(10001L, reloaded.AcquiredCodeIds);
        Assert.Contains(10002L, reloaded.AcquiredCodeIds);
    }

    [Fact]
    public void TermRotation_ResetsAcquiredCodeIdsAndMergesProvisional()
    {
        NetherMonthlyCodeCollectionStore store = CreateStore();

        store.ApplyMissionSync(new NetherMonthlyMissionSyncInput(
            Now,
            new[] { new NetherRawMissionTerm(10, Now.AddDays(-5), Now.AddDays(5)) },
            new[] { new NetherRawMonthlyMissionRow(1, 4, 120001, 10, 1, 5, 2, 0) },
            Array.Empty<long>(),
            Array.Empty<long>(),
            CodexAvailable: true,
            CodexOwnedCodeIds: Array.Empty<long>()
        ));
        store.RecordAcquiredCodes(new long[] { 10001 }, Now);
        Assert.Contains(10001L, store.AcquiredCodeIds);

        // Rotate to term 11
        DateTimeOffset nextMonth = Now.AddDays(10);
        store.RecordAcquiredCodes(new long[] { 110009 }, nextMonth); // expired -> provisional
        store.ApplyMissionSync(new NetherMonthlyMissionSyncInput(
            nextMonth,
            new[] { new NetherRawMissionTerm(11, nextMonth.AddDays(-2), nextMonth.AddDays(28)) },
            new[] { new NetherRawMonthlyMissionRow(2, 4, 120001, 11, 1, 5, 1, 0) },
            Array.Empty<long>(),
            Array.Empty<long>(),
            CodexAvailable: true,
            CodexOwnedCodeIds: Array.Empty<long>()
        ));

        Assert.Equal(11, store.TermId);
        Assert.DoesNotContain(10001L, store.AcquiredCodeIds);
        Assert.Contains(110009L, store.AcquiredCodeIds);
        Assert.Empty(store.SessionProvisionalAcquiredCodeIds);
    }

    [Fact]
    public void CorruptJson_RecoversCleanlyWithUnknownTerm()
    {
        NetherMonthlyCodeCollectionStore store = CreateStore();
        Directory.CreateDirectory(Path.GetDirectoryName(store.LedgerPath)!);
        File.WriteAllText(store.LedgerPath, "{ not valid json !!!");

        store.EnsureLoaded(Now);

        Assert.False(store.HasAuthoritativeTerm);
        Assert.Equal(0, store.TermId);
        Assert.Empty(store.AcquiredCodeIds);
    }

    [Fact]
    public void ExpiredLedger_DoesNotExposeStaleFamiliesAsIncomplete()
    {
        NetherMonthlyCodeCollectionStore store = CreateStore();
        store.ApplyMissionSync(new NetherMonthlyMissionSyncInput(
            Now,
            new[] { new NetherRawMissionTerm(10, Now.AddDays(-5), Now.AddDays(1)) },
            new[] { new NetherRawMonthlyMissionRow(1, 4, 120001, 10, 1, 5, 1, 0) },
            Array.Empty<long>(),
            Array.Empty<long>(),
            CodexAvailable: true,
            CodexOwnedCodeIds: Array.Empty<long>()
        ));

        NetherMonthlyCodeCollectionStore expired = CreateStore();
        NetherMonthlyCodeCollectionSnapshot snapshot = expired.BuildSnapshot(
            Now.AddDays(2),
            codexAvailable: true,
            codexOwnedCodeIds: Array.Empty<long>()
        );

        Assert.False(snapshot.HasAuthoritativeTerm);
        Assert.False(snapshot.HasIncompleteFamily);
        Assert.Equal(NetherMonthlyMissionTier.Unknown, snapshot.GetFamilyProgress(NetherCodeFamily.Rush).Tier);
    }

    [Fact]
    public void WrongSchemaVersion_RecoversCleanlyWithoutThrowing()
    {
        NetherMonthlyCodeCollectionStore store = CreateStore();
        Directory.CreateDirectory(Path.GetDirectoryName(store.LedgerPath)!);
        File.WriteAllText(
            store.LedgerPath,
            """
            {
              "schemaVersion": 99,
              "termId": 10,
              "termStartAt": "2026-06-01T00:00:00Z",
              "termEndAt": "2026-07-01T00:00:00Z",
              "lastMissionSyncAt": "2026-06-15T00:00:00Z",
              "families": {},
              "acquiredCodeIds": []
            }
            """
        );

        store.EnsureLoaded(Now);

        Assert.False(store.HasAuthoritativeTerm);
        Assert.Equal(0, store.TermId);
        Assert.Empty(store.AcquiredCodeIds);
    }

    [Fact]
    public void NegativeProgressOrInvalidTierEnum_IsRejectedCleanly()
    {
        NetherMonthlyCodeCollectionStore negativeStore = CreateStore();
        Directory.CreateDirectory(Path.GetDirectoryName(negativeStore.LedgerPath)!);
        File.WriteAllText(
            negativeStore.LedgerPath,
            """
            {
              "schemaVersion": 1,
              "termId": 10,
              "termStartAt": "2026-06-01T00:00:00Z",
              "termEndAt": "2026-07-01T00:00:00Z",
              "lastMissionSyncAt": "2026-06-15T00:00:00Z",
              "families": {
                "Rush": { "currentProgress": -1, "nextMilestone": 5, "maxMilestone": 20, "tier": "Incomplete" }
              },
              "acquiredCodeIds": []
            }
            """
        );

        negativeStore.EnsureLoaded(Now);
        Assert.False(negativeStore.HasAuthoritativeTerm);
        Assert.Equal(0, negativeStore.TermId);

        NetherMonthlyCodeCollectionStore invalidTierStore = CreateStore();
        File.WriteAllText(
            invalidTierStore.LedgerPath,
            """
            {
              "schemaVersion": 1,
              "termId": 10,
              "termStartAt": "2026-06-01T00:00:00Z",
              "termEndAt": "2026-07-01T00:00:00Z",
              "lastMissionSyncAt": "2026-06-15T00:00:00Z",
              "families": {
                "Rush": { "currentProgress": 1, "nextMilestone": 5, "maxMilestone": 20, "tier": 999 }
              },
              "acquiredCodeIds": []
            }
            """
        );

        invalidTierStore.EnsureLoaded(Now);
        Assert.False(invalidTierStore.HasAuthoritativeTerm);
        Assert.Equal(0, invalidTierStore.TermId);
    }
}
