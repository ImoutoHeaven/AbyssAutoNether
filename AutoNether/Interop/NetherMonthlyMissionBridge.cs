#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using Absf;
using Cysharp.Threading.Tasks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppSystem.Threading;
using Project.Api;
using Project.Master;
using Project.Master.NoaMessagePack;
using Project.User;

namespace AutoNether.Services;

internal enum NetherMonthlyMissionSyncState
{
    Idle = 0,
    InFlight,
    Completed,
    Faulted,
    TimedOut,
    Cancelled,
}

internal sealed record NetherMonthlyMissionPollResult(
    NetherMonthlyMissionSyncState State,
    long SyncGeneration,
    NetherMonthlyMissionSyncInput? Input,
    string Detail
);

/// <summary>
/// L6 non-blocking async bridge for monthly Nether code-collection missions
/// (<c>api/nether-mission/list</c>), master tables (<see cref="MMissions"/> /
/// <see cref="MMissionTerms"/>), and permanent Codex (<see cref="NetherCodeDataStore"/>).
/// Never blocks on <c>.GetAwaiter().GetResult()</c> while a task is pending.
/// </summary>
internal sealed class NetherMonthlyMissionBridge : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultRetryCooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ServerJstOffset = TimeSpan.FromHours(9);

    private readonly Func<DateTimeOffset, bool>? _testBegin;
    private readonly Func<DateTimeOffset, long, IReadOnlyCollection<long>, IReadOnlyCollection<long>, NetherMonthlyMissionPollResult>? _testPoll;
    private readonly Action? _testCancel;

    private long _syncGeneration;
    private NetherMonthlyMissionSyncState _state = NetherMonthlyMissionSyncState.Idle;
    private DateTimeOffset _startedAt;
    private DateTimeOffset _cooldownUntil;
    private object? _cts;
    private object? _inFlightTask;
    private long _inFlightGeneration;

    public NetherMonthlyMissionBridge()
    {
    }

    internal NetherMonthlyMissionBridge(
        Func<DateTimeOffset, bool>? testBegin,
        Func<DateTimeOffset, long, IReadOnlyCollection<long>, IReadOnlyCollection<long>, NetherMonthlyMissionPollResult>? testPoll,
        Action? testCancel
    )
    {
        _testBegin = testBegin;
        _testPoll = testPoll;
        _testCancel = testCancel;
    }

    public NetherMonthlyMissionSyncState State => _state;
    public long SyncGeneration => _syncGeneration;
    public bool IsInFlight => _state == NetherMonthlyMissionSyncState.InFlight;

    public bool CanBegin(DateTimeOffset now) =>
        _state != NetherMonthlyMissionSyncState.InFlight
        && now >= _cooldownUntil;

    public void ResetCooldown()
    {
        _cooldownUntil = default;
    }

    public bool TryBegin(DateTimeOffset now, out string detail)
    {
        if (_state == NetherMonthlyMissionSyncState.InFlight)
        {
            detail = "sync-already-in-flight";
            return false;
        }
        if (now < _cooldownUntil)
        {
            detail = "sync-retry-cooldown-active";
            return false;
        }

        CancelInternal(preserveState: true);

        _syncGeneration++;
        _inFlightGeneration = _syncGeneration;
        _startedAt = now;
        _state = NetherMonthlyMissionSyncState.InFlight;

        try
        {
            if (_testBegin != null)
            {
                if (!_testBegin(now))
                {
                    _state = NetherMonthlyMissionSyncState.Faulted;
                    _cooldownUntil = now + DefaultRetryCooldown;
                    detail = "test-begin-failed";
                    return false;
                }
                _inFlightTask = new object();
            }
            else
            {
                BeginNativeRequest(out _cts, out _inFlightTask);
            }
            detail = "started:gen=" + _inFlightGeneration;
            return true;
        }
        catch (Exception ex)
        {
            CleanupInFlightResources();
            _state = NetherMonthlyMissionSyncState.Faulted;
            _cooldownUntil = now + DefaultRetryCooldown;
            detail = "begin-fault:" + ex.GetType().Name + ":" + ex.Message;
            return false;
        }
    }

    public NetherMonthlyMissionPollResult Poll(
        DateTimeOffset now,
        IReadOnlyCollection<long> existingAcquiredCodeIds,
        IReadOnlyCollection<long> provisionalAcquiredCodeIds
    )
    {
        if (_state != NetherMonthlyMissionSyncState.InFlight || _inFlightTask == null)
        {
            return new NetherMonthlyMissionPollResult(_state, _syncGeneration, null, string.Empty);
        }

        long activeGen = _inFlightGeneration;
        if (now - _startedAt >= DefaultTimeout)
        {
            CancelInternal(preserveState: true);
            _state = NetherMonthlyMissionSyncState.TimedOut;
            _cooldownUntil = now + DefaultRetryCooldown;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.TimedOut,
                activeGen,
                null,
                "timeout-after-15s"
            );
        }

        if (_testPoll != null)
        {
            NetherMonthlyMissionPollResult testResult = _testPoll(
                now,
                activeGen,
                existingAcquiredCodeIds ?? Array.Empty<long>(),
                provisionalAcquiredCodeIds ?? Array.Empty<long>()
            );
            if (testResult.State == NetherMonthlyMissionSyncState.InFlight)
                return testResult;

            // Fence against stale completions.
            if (testResult.SyncGeneration != _syncGeneration)
            {
                return new NetherMonthlyMissionPollResult(
                    _state,
                    _syncGeneration,
                    null,
                    "stale-generation-discarded"
                );
            }

            _inFlightTask = null;
            _state = testResult.State;
            if (testResult.State is NetherMonthlyMissionSyncState.Faulted or NetherMonthlyMissionSyncState.TimedOut)
            {
                _cooldownUntil = now + DefaultRetryCooldown;
            }
            else if (testResult.State == NetherMonthlyMissionSyncState.Completed)
            {
                _cooldownUntil = default;
            }
            return testResult;
        }

        return PollInFlightNative(
            now,
            activeGen,
            existingAcquiredCodeIds,
            provisionalAcquiredCodeIds
        );
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void BeginNativeRequest(out object ctsObj, out object taskObj)
    {
        var cts = new CancellationTokenSource();
        ctsObj = cts;
        taskObj = NetherMissionApiDataStore.RequestListAsync(cts.Token);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private NetherMonthlyMissionPollResult PollInFlightNative(
        DateTimeOffset now,
        long activeGen,
        IReadOnlyCollection<long> existingAcquiredCodeIds,
        IReadOnlyCollection<long> provisionalAcquiredCodeIds
    )
    {
        UniTask<NetherMissionListResponseEntity> task = (UniTask<NetherMissionListResponseEntity>)_inFlightTask!;
        UniTaskStatus status;
        try
        {
            status = task.Status;
        }
        catch (Exception ex)
        {
            CleanupInFlightResources();
            _state = NetherMonthlyMissionSyncState.Faulted;
            _cooldownUntil = now + DefaultRetryCooldown;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Faulted,
                activeGen,
                null,
                "status-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }

        if (status == UniTaskStatus.Pending)
        {
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.InFlight,
                activeGen,
                null,
                string.Empty
            );
        }

        // Fence against stale completions.
        if (activeGen != _syncGeneration)
        {
            CleanupInFlightResources();
            return new NetherMonthlyMissionPollResult(_state, _syncGeneration, null, "stale-generation-discarded");
        }

        if (status == UniTaskStatus.Canceled)
        {
            CleanupInFlightResources();
            _state = NetherMonthlyMissionSyncState.Cancelled;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Cancelled,
                activeGen,
                null,
                "task-cancelled"
            );
        }

        if (status == UniTaskStatus.Faulted)
        {
            CleanupInFlightResources();
            _state = NetherMonthlyMissionSyncState.Faulted;
            _cooldownUntil = now + DefaultRetryCooldown;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Faulted,
                activeGen,
                null,
                "task-faulted"
            );
        }

        // Safe: status == UniTaskStatus.Succeeded, so the result is already materialized.
        NetherMissionListResponseEntity? response;
        try
        {
            response = task.result;
        }
        catch (Exception ex)
        {
            CleanupInFlightResources();
            _state = NetherMonthlyMissionSyncState.Faulted;
            _cooldownUntil = now + DefaultRetryCooldown;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Faulted,
                activeGen,
                null,
                "result-read-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }

        CleanupInFlightResources();

        if (response == null)
        {
            _state = NetherMonthlyMissionSyncState.Faulted;
            _cooldownUntil = now + DefaultRetryCooldown;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Faulted,
                activeGen,
                null,
                "null-mission-response"
            );
        }

        try
        {
            IReadOnlyList<NetherRawMissionTerm> terms = ReadMissionTerms();
            IReadOnlyList<NetherRawMonthlyMissionRow> missionRows = ReadMissionRows(response);
            (bool codexAvailable, IReadOnlyCollection<long> codexIds) = TryReadPermanentCodexCodeIds();

            var input = new NetherMonthlyMissionSyncInput(
                now,
                terms,
                missionRows,
                existingAcquiredCodeIds ?? Array.Empty<long>(),
                provisionalAcquiredCodeIds ?? Array.Empty<long>(),
                codexAvailable,
                codexIds
            );

            _state = NetherMonthlyMissionSyncState.Completed;
            _cooldownUntil = default;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Completed,
                activeGen,
                input,
                "ok:terms=" + terms.Count + ":rows=" + missionRows.Count + ":codex=" + (codexAvailable ? codexIds.Count.ToString(CultureInfo.InvariantCulture) : "unavailable")
            );
        }
        catch (Exception ex)
        {
            _state = NetherMonthlyMissionSyncState.Faulted;
            _cooldownUntil = now + DefaultRetryCooldown;
            return new NetherMonthlyMissionPollResult(
                NetherMonthlyMissionSyncState.Faulted,
                activeGen,
                null,
                "map-exception:" + ex.GetType().Name + ":" + ex.Message
            );
        }
    }

    public static (bool CodexAvailable, IReadOnlyCollection<long> CodeIds) TryReadPermanentCodexCodeIds()
    {
        try
        {
            NetherCodeDataStore? dataStore = Engine.Get<NetherCodeDataStore>();
            if (dataStore == null)
                return (false, Array.Empty<long>());

            var dict = dataStore._netherCodes;
            if (dict == null || dict.Count == 0)
                return (false, Array.Empty<long>());

            var result = new HashSet<long>();
            foreach (var entry in dict)
            {
                NetherCodeData? data = entry.Value;
                if (data == null)
                    continue;
                if ((data.HasPossession || data.Amount > 0) && data.MNetherCodeId > 0)
                    result.Add(data.MNetherCodeId);
            }
            if (result.Count == 0)
                return (false, Array.Empty<long>());

            return (true, result);
        }
        catch
        {
            return (false, Array.Empty<long>());
        }
    }

    public void Cancel()
    {
        CancelInternal(preserveState: false);
    }

    public void Dispose()
    {
        CancelInternal(preserveState: false);
    }

    private void CancelInternal(bool preserveState)
    {
        if (_testCancel != null && _inFlightTask != null)
        {
            try { _testCancel(); } catch { /* best-effort cancel */ }
        }
        if (_cts != null)
        {
            CancelAndDisposeNativeCts(_cts);
            _cts = null;
        }
        _inFlightTask = null;
        if (!preserveState && _state == NetherMonthlyMissionSyncState.InFlight)
        {
            _syncGeneration++;
            _state = NetherMonthlyMissionSyncState.Cancelled;
        }
    }

    private void CleanupInFlightResources()
    {
        if (_cts != null)
        {
            DisposeNativeCts(_cts);
            _cts = null;
        }
        _inFlightTask = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CancelAndDisposeNativeCts(object? ctsObj)
    {
        if (ctsObj is not CancellationTokenSource cts)
            return;
        try { cts.Cancel(); } catch { /* best-effort cancel */ }
        try { cts.Dispose(); } catch { /* best-effort dispose */ }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DisposeNativeCts(object? ctsObj)
    {
        if (ctsObj is not CancellationTokenSource cts)
            return;
        try { cts.Dispose(); } catch { /* best-effort dispose */ }
    }

    private static IReadOnlyList<NetherRawMissionTerm> ReadMissionTerms()
    {
        MasterDataStore? master = Engine.Get<MasterDataStore>();
        MMissionTerms[]? cache = NetherRuntimeBridge.TryGetOptionalMasterCache<MMissionTerms>(master);
        if (cache == null || cache.Length == 0)
            return Array.Empty<NetherRawMissionTerm>();

        var result = new List<NetherRawMissionTerm>(cache.Length);
        foreach (MMissionTerms? row in cache)
        {
            if (row == null || row.id <= 0)
                continue;
            if (!TryParseServerTimestamp(row.start_at, out DateTimeOffset startAt)
                || !TryParseServerTimestamp(row.end_at, out DateTimeOffset endAt))
            {
                continue;
            }
            result.Add(new NetherRawMissionTerm(row.id, startAt, endAt));
        }
        return result;
    }

    private static IReadOnlyList<NetherRawMonthlyMissionRow> ReadMissionRows(
        NetherMissionListResponseEntity response
    )
    {
        MasterDataStore? master = Engine.Get<MasterDataStore>();
        MMissions[]? cache = NetherRuntimeBridge.TryGetOptionalMasterCache<MMissions>(master);
        if (cache == null || cache.Length == 0)
            return Array.Empty<NetherRawMonthlyMissionRow>();

        var masterById = new Dictionary<long, MMissions>();
        foreach (MMissions? row in cache)
        {
            if (row == null
                || row.id <= 0
                || row.mission_type != NetherMonthlyCodeCollectionMapper.MonthlyMissionType
                || row.situation_type != NetherMonthlyCodeCollectionMapper.NetherCodeSituationType)
            {
                continue;
            }
            masterById[row.id] = row;
        }
        if (masterById.Count == 0)
            return Array.Empty<NetherRawMonthlyMissionRow>();

        var result = new List<NetherRawMonthlyMissionRow>();
        AppendItems(response.limited, masterById, result);
        AppendItems(response.achievement, masterById, result);
        AppendItems(response.daily, masterById, result);
        AppendItems(response.weekly, masterById, result);
        return result;
    }

    private static void AppendItems(
        object? rawItems,
        Dictionary<long, MMissions> masterById,
        List<NetherRawMonthlyMissionRow> destination
    )
    {
        if (rawItems is not Il2CppReferenceArray<MissionListItemResponseEntity> items)
            return;

        for (int i = 0; i < items.Length; i++)
        {
            MissionListItemResponseEntity? item = items[i];
            if (item == null || !masterById.TryGetValue(item.m_mission_id, out MMissions? master))
                continue;
            destination.Add(new NetherRawMonthlyMissionRow(
                item.m_mission_id,
                master.mission_type,
                master.situation_type,
                master.m_mission_term_id,
                (int)master.target_id,
                master.require_value,
                item.value,
                item.is_received
            ));
        }
    }

    /// <summary>
    /// Parses server timestamps from <c>m_mission_terms</c>.
    /// Packaged master data uses naive JST (<c>+09:00</c>) strings such as
    /// <c>"2026-06-25 05:00:00"</c>. Explicit ISO-8601 offsets/<c>Z</c> are preserved and normalized
    /// to UTC; naive timestamps are interpreted as JST (<c>+09:00</c>) and normalized to UTC.
    /// </summary>
    internal static bool TryParseServerTimestamp(string? raw, out DateTimeOffset timestamp)
    {
        timestamp = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        if (HasExplicitTimeZoneOffset(trimmed))
        {
            if (DateTimeOffset.TryParse(
                    trimmed,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out DateTimeOffset parsedWithOffset))
            {
                timestamp = parsedWithOffset.ToUniversalTime();
                return true;
            }
            return false;
        }

        if (DateTime.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime naive))
        {
            timestamp = new DateTimeOffset(DateTime.SpecifyKind(naive, DateTimeKind.Unspecified), ServerJstOffset)
                .ToUniversalTime();
            return true;
        }

        return false;
    }

    private static bool HasExplicitTimeZoneOffset(string value)
    {
        if (value.EndsWith("Z", StringComparison.OrdinalIgnoreCase))
            return true;
        int timeSep = value.IndexOfAny(new[] { 'T', 't', ' ' });
        if (timeSep < 0 || timeSep >= value.Length - 1)
            return false;
        string timePart = value[(timeSep + 1)..];
        return timePart.Contains('+') || timePart.Contains('-');
    }
}
