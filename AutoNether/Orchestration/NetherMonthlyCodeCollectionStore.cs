#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoNether.Services;

/// <summary>
/// L5 durable JSON ledger for the monthly Code-collection feature at
/// <c>&lt;ConfigPath&gt;/Abyss.AutoNether/monthly-code-collection.json</c>.
/// Mirrors <see cref="NetherBattleSettingsLease"/> for config-path resolution and atomic replacement.
/// </summary>
internal sealed class NetherMonthlyCodeCollectionStore
{
    public const int SchemaVersion = 1;
    public const string LedgerFileName = "monthly-code-collection.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly object _syncRoot = new();
    private bool _loaded;
    private string? _ledgerPath;
    private bool _hasAuthoritativeTerm;
    private long _termId;
    private DateTimeOffset _termStartAt;
    private DateTimeOffset _termEndAt;
    private DateTimeOffset _lastMissionSyncAt;
    private readonly Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress> _families = new();
    private readonly HashSet<long> _acquiredCodeIds = new();
    private readonly HashSet<long> _sessionProvisionalAcquiredCodeIds = new();

    internal string? ConfigPathOverrideForTests { get; set; }

    public bool HasAuthoritativeTerm
    {
        get
        {
            lock (_syncRoot)
                return _hasAuthoritativeTerm;
        }
    }

    public long TermId
    {
        get
        {
            lock (_syncRoot)
                return _termId;
        }
    }

    public IReadOnlyCollection<long> AcquiredCodeIds
    {
        get
        {
            lock (_syncRoot)
                return _acquiredCodeIds.ToArray();
        }
    }

    public IReadOnlyCollection<long> SessionProvisionalAcquiredCodeIds
    {
        get
        {
            lock (_syncRoot)
                return _sessionProvisionalAcquiredCodeIds.ToArray();
        }
    }

    public string LedgerPath
    {
        get
        {
            lock (_syncRoot)
            {
                EnsureInitializedPathLocked();
                return _ledgerPath!;
            }
        }
    }

    public void EnsureLoaded(DateTimeOffset now)
    {
        lock (_syncRoot)
        {
            EnsureLoadedLocked(now);
        }
    }

    private void EnsureLoadedLocked(DateTimeOffset now)
    {
        if (_loaded)
            return;
        _loaded = true;
        EnsureInitializedPathLocked();

        if (!File.Exists(_ledgerPath!))
        {
            ResetToEmptyStateLocked();
            return;
        }

        try
        {
            string json = File.ReadAllText(_ledgerPath!);
            LedgerFile? file = JsonSerializer.Deserialize<LedgerFile>(json, JsonOptions);
            if (!TryValidate(file, out string error))
            {
                NetherRuntimeSeams.LogWarning(
                    "[F12][AutoNether] monthly-code-collection ledger invalid (" + error + "); starting fresh"
                );
                ResetToEmptyStateLocked();
                return;
            }

            _termId = file!.TermId;
            _termStartAt = file.TermStartAt;
            _termEndAt = file.TermEndAt;
            _lastMissionSyncAt = file.LastMissionSyncAt;

            _families.Clear();
            foreach (NetherCodeFamily family in NetherMonthlyCodeCollectionMapper.AllFamilies)
            {
                string key = family.ToString();
                if (file.Families.TryGetValue(key, out StoredFamilyProgress? stored) && stored != null)
                {
                    _families[family] = new NetherMonthlyFamilyProgress(
                        family,
                        stored.CurrentProgress,
                        stored.NextMilestone,
                        stored.MaxMilestone,
                        stored.Tier
                    );
                }
                else
                {
                    _families[family] = NetherMonthlyFamilyProgress.Unknown(family);
                }
            }

            _acquiredCodeIds.Clear();
            foreach (long id in file.AcquiredCodeIds)
            {
                if (id > 0)
                    _acquiredCodeIds.Add(id);
            }

            // Expired ledger does not expose stale prior-term families as Incomplete.
            _hasAuthoritativeTerm = now < _termEndAt;
        }
        catch (Exception ex)
        {
            NetherRuntimeSeams.LogWarning(
                "[F12][AutoNether] monthly-code-collection ledger corrupt (" + ex.GetType().Name + ": " + ex.Message + "); starting fresh"
            );
            ResetToEmptyStateLocked();
        }
    }

    public NetherMonthlyCodeCollectionSnapshot BuildSnapshot(
        DateTimeOffset now,
        bool codexAvailable,
        IReadOnlyCollection<long>? codexOwnedCodeIds
    )
    {
        lock (_syncRoot)
        {
            EnsureLoadedLocked(now);
            return BuildSnapshotLocked(now, codexAvailable, codexOwnedCodeIds);
        }
    }

    private NetherMonthlyCodeCollectionSnapshot BuildSnapshotLocked(
        DateTimeOffset now,
        bool codexAvailable,
        IReadOnlyCollection<long>? codexOwnedCodeIds
    )
    {
        bool active = _hasAuthoritativeTerm && now < _termEndAt;
        Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress> families =
            NetherMonthlyCodeCollectionMapper.AllFamilies.ToDictionary(
                family => family,
                family => active && _families.TryGetValue(family, out NetherMonthlyFamilyProgress? progress)
                    ? progress
                    : NetherMonthlyFamilyProgress.Unknown(family)
            );

        HashSet<long> codex = codexOwnedCodeIds == null
            ? new HashSet<long>()
            : codexOwnedCodeIds.Where(id => id > 0).ToHashSet();

        return new NetherMonthlyCodeCollectionSnapshot
        {
            HasAuthoritativeTerm = active,
            TermId = active ? _termId : 0,
            TermStartAt = active ? _termStartAt : default,
            TermEndAt = active ? _termEndAt : default,
            LastMissionSyncAt = _lastMissionSyncAt,
            Families = families,
            AcquiredCodeIds = active ? _acquiredCodeIds.ToArray() : Array.Empty<long>(),
            CodexAvailable = codexAvailable,
            CodexOwnedCodeIds = codex,
            SessionProvisionalAcquiredCodeIds = _sessionProvisionalAcquiredCodeIds.ToArray(),
        };
    }

    public NetherMonthlyCodeCollectionSnapshot ApplyMissionSync(NetherMonthlyMissionSyncInput input)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));

        lock (_syncRoot)
        {
            EnsureLoadedLocked(input.ServerTime);

            NetherRawMissionTerm? activeTerm = NetherMonthlyCodeCollectionMapper.SelectActiveTerm(
                input.Terms,
                input.ServerTime
            );
            if (activeTerm == null)
            {
                _hasAuthoritativeTerm = false;
                return BuildSnapshotLocked(input.ServerTime, input.CodexAvailable, input.CodexOwnedCodeIds);
            }

            bool rotatingTerm = _termId != activeTerm.Id;
            long[] baseAcquired = rotatingTerm
                ? Array.Empty<long>()
                : _acquiredCodeIds.ToArray();

            NetherMonthlyCodeCollectionSnapshot mapped = NetherMonthlyCodeCollectionMapper.Map(
                input with
                {
                    AcquiredCodeIds = baseAcquired,
                    SessionProvisionalAcquiredCodeIds = _sessionProvisionalAcquiredCodeIds.ToArray(),
                }
            );

            _hasAuthoritativeTerm = mapped.HasAuthoritativeTerm;
            _termId = mapped.TermId;
            _termStartAt = mapped.TermStartAt;
            _termEndAt = mapped.TermEndAt;
            _lastMissionSyncAt = mapped.LastMissionSyncAt;

            _families.Clear();
            foreach (NetherCodeFamily family in NetherMonthlyCodeCollectionMapper.AllFamilies)
            {
                _families[family] = mapped.GetFamilyProgress(family);
            }

            _acquiredCodeIds.Clear();
            foreach (long id in mapped.AcquiredCodeIds)
            {
                if (id > 0)
                    _acquiredCodeIds.Add(id);
            }

            _sessionProvisionalAcquiredCodeIds.Clear();

            if (!TryPersistLocked(out string error))
            {
                NetherRuntimeSeams.LogWarning(
                    "[F12][AutoNether] monthly-code-collection persist failed: " + error
                );
            }

            return mapped;
        }
    }

    /// <summary>
    /// Append-only delta recording for newly acquired Codes. Eviction never removes entries.
    /// When no authoritative active term is loaded, stores IDs in memory only without disk writes.
    /// </summary>
    public bool RecordAcquiredCodes(IEnumerable<long> codeIds, DateTimeOffset now)
    {
        if (codeIds == null)
            throw new ArgumentNullException(nameof(codeIds));

        lock (_syncRoot)
        {
            EnsureLoadedLocked(now);

            bool active = _hasAuthoritativeTerm && now < _termEndAt;
            if (!active)
            {
                bool provisionalAdded = false;
                foreach (long id in codeIds)
                {
                    if (id > 0 && _sessionProvisionalAcquiredCodeIds.Add(id))
                        provisionalAdded = true;
                }
                return provisionalAdded;
            }

            bool added = false;
            foreach (long id in codeIds)
            {
                if (id > 0 && _acquiredCodeIds.Add(id))
                    added = true;
            }

            if (added && !TryPersistLocked(out string error))
            {
                NetherRuntimeSeams.LogWarning(
                    "[F12][AutoNether] monthly-code-collection delta persist failed: " + error
                );
            }

            return added;
        }
    }

    private void EnsureInitializedPathLocked()
    {
        if (_ledgerPath != null)
            return;

        string configRoot = ConfigPathOverrideForTests
            ?? NetherRuntimeSeams.ConfigPathProvider()
            ?? Path.Combine(Path.GetTempPath(), "Abyss.AutoNether");
        _ledgerPath = Path.Combine(configRoot, "Abyss.AutoNether", LedgerFileName);
    }

    private void ResetToEmptyStateLocked()
    {
        _hasAuthoritativeTerm = false;
        _termId = 0;
        _termStartAt = default;
        _termEndAt = default;
        _lastMissionSyncAt = default;
        _families.Clear();
        _acquiredCodeIds.Clear();
    }

    private static bool TryValidate(LedgerFile? file, out string error)
    {
        if (file == null)
        {
            error = "empty-ledger-file";
            return false;
        }
        if (file.SchemaVersion != SchemaVersion)
        {
            error = "unsupported-schema-version:" + file.SchemaVersion;
            return false;
        }
        if (file.TermId <= 0)
        {
            error = "invalid-term-id:" + file.TermId;
            return false;
        }
        if (file.TermEndAt <= file.TermStartAt)
        {
            error = "invalid-term-window";
            return false;
        }
        if (file.Families == null)
        {
            error = "missing-families";
            return false;
        }
        foreach ((string familyKey, StoredFamilyProgress? progress) in file.Families)
        {
            if (progress == null)
                continue;
            if (progress.CurrentProgress < 0 || progress.NextMilestone < 0 || progress.MaxMilestone < 0)
            {
                error = "negative-family-progress:" + familyKey;
                return false;
            }
            if (!Enum.IsDefined(typeof(NetherMonthlyMissionTier), progress.Tier))
            {
                error = "invalid-family-tier:" + familyKey;
                return false;
            }
        }
        if (file.AcquiredCodeIds == null)
        {
            error = "missing-acquired-code-ids";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private bool TryPersistLocked(out string error)
    {
        error = string.Empty;
        string? temporary = null;
        try
        {
            EnsureInitializedPathLocked();
            string path = _ledgerPath!;
            string? directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
            {
                error = "missing-config-directory";
                return false;
            }
            Directory.CreateDirectory(directory);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

            var families = new Dictionary<string, StoredFamilyProgress>();
            foreach (NetherCodeFamily family in NetherMonthlyCodeCollectionMapper.AllFamilies)
            {
                NetherMonthlyFamilyProgress progress =
                    _families.TryGetValue(family, out NetherMonthlyFamilyProgress? value)
                        ? value
                        : NetherMonthlyFamilyProgress.Unknown(family);
                families[family.ToString()] = new StoredFamilyProgress(
                    progress.CurrentProgress,
                    progress.NextMilestone,
                    progress.MaxMilestone,
                    progress.Tier
                );
            }

            var payload = new LedgerFile(
                SchemaVersion,
                _termId,
                _termStartAt.ToUniversalTime(),
                _termEndAt.ToUniversalTime(),
                _lastMissionSyncAt.ToUniversalTime(),
                families,
                _acquiredCodeIds.OrderBy(id => id).ToList()
            );

            string json = JsonSerializer.Serialize(payload, JsonOptions);
            File.WriteAllText(temporary, json);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            temporary = null;
            return true;
        }
        catch (Exception ex)
        {
            if (temporary != null)
            {
                try
                {
                    if (File.Exists(temporary))
                        File.Delete(temporary);
                }
                catch
                {
                    // best-effort temp cleanup
                }
            }
            error = ex.GetType().Name + ":" + ex.Message;
            return false;
        }
    }

    private sealed record StoredFamilyProgress(
        int CurrentProgress,
        int NextMilestone,
        int MaxMilestone,
        NetherMonthlyMissionTier Tier
    );

    private sealed record LedgerFile(
        int SchemaVersion,
        long TermId,
        DateTimeOffset TermStartAt,
        DateTimeOffset TermEndAt,
        DateTimeOffset LastMissionSyncAt,
        Dictionary<string, StoredFamilyProgress> Families,
        List<long> AcquiredCodeIds
    );
}
