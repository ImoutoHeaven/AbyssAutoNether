#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// The fields which remain server-authoritative after FloorSelection has intentionally been
/// destroyed.  The bridge maps these values only after the packaged GET-only Nether datastore
/// sync has completed; this type contains no native callbacks or endpoint access.
/// </summary>
internal sealed record NetherAuthoritativeTransitionState
{
    public NetherSessionStatus Status { get; init; }
    public long NetherId { get; init; }
    public long MapId { get; init; }
    public long CurrentFloorId { get; init; }
    public int FloorLevel { get; init; }
    public int FloorIndex { get; init; }
    public int MaxFloorLevel { get; init; }
    public int ContinuanceFloorLevel { get; init; }
    public int RecoveryFloorLevel { get; init; }
    public int MasterMaxFloorLevel { get; init; }
    public IReadOnlyList<int> AuthoritativeBossFloorLevels { get; init; } = Array.Empty<int>();
    public int ErosionPoint { get; init; }
    public int TicketCount { get; init; }
    public int SignalCount { get; init; }
    public int TreasureKeyCount { get; init; }
    public int NetherGold { get; init; }
    public int CodeReloadCount { get; init; }
    public int CodeCapacity { get; init; }
    public int LockReward { get; init; }
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Unknown;
    public int MaxErosionPoint { get; init; }
    public int DifficultyLevel { get; init; }
    public int MaxClearedDifficultyLevel { get; init; }
    public int FreePlayStack { get; init; }
    public int LastCodeLotteRarityType { get; init; }
    public int RouletteSuccessCount { get; init; }
    public IReadOnlyList<int> AvailableDifficultyLevels { get; init; } = Array.Empty<int>();
    public int DifficultyErosionBonus { get; init; }
    public NetherContinuationTarget? ContinuationTarget { get; init; }
    public IReadOnlyList<NetherCodeState> Codes { get; init; } = Array.Empty<NetherCodeState>();
    public IReadOnlyList<NetherRewardItem> AcquiredItems { get; init; } = Array.Empty<NetherRewardItem>();
}

/// <summary>
/// Retains only the last fully validated FloorSelection graph/presentation snapshot.  During a
/// battle scene the graph no longer has a live controller, but the GET-only response still owns
/// session status, current floor coordinates, resources and code portfolio.  This cache joins
/// those two sources only when Nether/map identity and the exact current node coordinate agree.
/// During Battle and its result page, a lagging master floor ID can be resolved from one unique
/// cached coordinate; the result page also requires fresh battle-result characters.
/// </summary>
internal sealed class NetherTransitionSnapshotCache
{
    private readonly object _gate = new();
    private NetherSnapshot? _lastFullSnapshot;
    private IReadOnlyList<NetherCharacterState>? _battleResultCharacters;

    public void ObserveFullSnapshot(NetherSnapshot snapshot)
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));
        lock (_gate)
        {
            _lastFullSnapshot = snapshot;
            // A rebuilt FloorSelection model supersedes the transient battle result payload.
            _battleResultCharacters = null;
        }
    }

    public void BeginBattle()
    {
        lock (_gate)
            _battleResultCharacters = null;
    }

    public bool ObservePreBattleCharacters(
        long netherId,
        long mapId,
        IReadOnlyList<NetherCharacterState>? characters
    )
    {
        if (!TryValidateCharacters(characters, out NetherCharacterState[]? copied))
            return false;
        lock (_gate)
        {
            if (_lastFullSnapshot == null
                || _lastFullSnapshot.NetherId != netherId
                || _lastFullSnapshot.MapId != mapId)
            {
                return false;
            }
            _lastFullSnapshot = _lastFullSnapshot with
            {
                Characters = copied!,
                CharacterHpHash = CreateCharacterHash(copied!),
            };
            return true;
        }
    }

    public bool ObserveBattleResultCharacters(IReadOnlyList<NetherCharacterState>? characters)
    {
        if (!TryValidateCharacters(characters, out NetherCharacterState[]? copied))
            return false;
        lock (_gate)
            _battleResultCharacters = copied;
        return true;
    }

    public NetherRuntimeSnapshotResult TryCompose(
        NetherAuthoritativeTransitionState state,
        bool requireFreshBattleCharacters,
        Func<long, NetherContinuationTarget?>? resolveContinuationTarget = null
    )
    {
        if (state == null)
            throw new ArgumentNullException(nameof(state));

        NetherSnapshot? cached;
        IReadOnlyList<NetherCharacterState>? battleCharacters;
        lock (_gate)
        {
            cached = _lastFullSnapshot;
            battleCharacters = _battleResultCharacters;
        }

        if (cached == null)
            return NetherRuntimeSnapshotResult.Failure("missing-cached-floor-selection-snapshot");
        if (state.NetherId <= 0 || state.MapId <= 0
            || state.NetherId != cached.NetherId || state.MapId != cached.MapId)
        {
            return NetherRuntimeSnapshotResult.Failure(
                "cached-transition-owner-mismatch:cached=" + cached.NetherId + ":" + cached.MapId
                + ":fresh=" + state.NetherId + ":" + state.MapId
            );
        }
        // Combat may retain the previous master floor ID while level/index already identify
        // the selected floor.  Result-page coordinates require fresh battle characters.
        bool battleCoordinateFallback = state.Status == NetherSessionStatus.Battle;
        bool postBattleCoordinateFallback = state.Status is (
                NetherSessionStatus.Play or NetherSessionStatus.Sleep or NetherSessionStatus.Clear
            )
            && requireFreshBattleCharacters
            && battleCharacters != null;
        bool allowCoordinateFallback = battleCoordinateFallback || postBattleCoordinateFallback;
        if (state.FloorLevel < 0 || state.FloorIndex < 0
            || state.CurrentFloorId <= 0 && !allowCoordinateFallback)
            return NetherRuntimeSnapshotResult.Failure("invalid-authoritative-current-floor");
        if (state.Codes == null || state.AcquiredItems == null)
            return NetherRuntimeSnapshotResult.Failure("missing-authoritative-transition-collections");
        if (state.MasterMaxFloorLevel < 1
            || state.AuthoritativeBossFloorLevels == null
            || state.AuthoritativeBossFloorLevels.Count == 0
            || state.AuthoritativeBossFloorLevels.Any(level =>
                level < 1 || level > state.MasterMaxFloorLevel)
            || !state.AuthoritativeBossFloorLevels.SequenceEqual(
                state.AuthoritativeBossFloorLevels.Distinct().OrderBy(level => level)
            ))
        {
            return NetherRuntimeSnapshotResult.Failure(
                "invalid-authoritative-transition-run-boundaries"
            );
        }

        NetherFloorNode[] current = cached.Floors
            .Where(floor => floor != null
                && floor.FloorId == state.CurrentFloorId
                && floor.FloorLevel == state.FloorLevel
                && floor.ApiFloorIndex == state.FloorIndex)
            .ToArray();
        bool coordinateFallback = current.Length != 1 && allowCoordinateFallback;
        if (coordinateFallback)
        {
            current = cached.Floors
                .Where(floor => floor != null
                    && floor.FloorLevel == state.FloorLevel
                    && floor.ApiFloorIndex == state.FloorIndex)
                .ToArray();
        }
        if (current.Length != 1 || current[0].NodeId <= 0)
        {
            if (coordinateFallback)
            {
                return NetherRuntimeSnapshotResult.Failure(
                    (battleCoordinateFallback
                        ? "authoritative-battle-coordinate-not-unique:level="
                        : "authoritative-postbattle-coordinate-not-unique:level=")
                    + state.FloorLevel
                    + ":api-index=" + state.FloorIndex
                    + ":matches=" + current.Length
                );
            }
            return NetherRuntimeSnapshotResult.Failure(
                "authoritative-current-node-not-unique:master=" + state.CurrentFloorId
                + ":level=" + state.FloorLevel
                + ":api-index=" + state.FloorIndex
                + ":matches=" + current.Length
            );
        }

        IReadOnlyList<NetherCharacterState> characters;
        if (requireFreshBattleCharacters)
        {
            if (battleCharacters == null)
                return NetherRuntimeSnapshotResult.Failure("missing-authoritative-battle-result-characters");
            characters = battleCharacters;
        }
        else
        {
            characters = battleCharacters ?? cached.Characters;
        }
        if (!TryValidateCharacters(characters, out NetherCharacterState[]? validatedCharacters))
            return NetherRuntimeSnapshotResult.Failure("invalid-transition-characters");

        NetherCodeState[] codes = state.Codes.ToArray();
        if (codes.Any(code => code == null || code.CodeId <= 0)
            || codes.GroupBy(code => code.CodeId).Any(group => group.Count() != 1))
        {
            return NetherRuntimeSnapshotResult.Failure("invalid-authoritative-transition-codes");
        }

        NetherRunKind effectiveRunKind = state.RunKind != NetherRunKind.Unknown
            ? state.RunKind
            : cached.RunKind;
        bool inheritNether2Metadata = effectiveRunKind == cached.RunKind
            && effectiveRunKind == NetherRunKind.Nether2;

        var snapshot = new NetherSnapshot
        {
            Status = state.Status,
            NetherId = state.NetherId,
            MapId = state.MapId,
            // The combat boundary may report a lagging master ID.  Result-page fallback needs
            // fresh characters; ordinary Play/Wait/Sleep keeps the exact master-ID gate.
            CurrentFloorId = current[0].FloorId,
            CurrentNodeId = current[0].NodeId,
            FloorLevel = state.FloorLevel,
            FloorIndex = state.FloorIndex,
            MaxFloorLevel = state.MaxFloorLevel,
            ContinuanceFloorLevel = state.ContinuanceFloorLevel,
            RecoveryFloorLevel = state.RecoveryFloorLevel,
            MasterMaxFloorLevel = state.MasterMaxFloorLevel,
            AuthoritativeBossFloorLevels = state.AuthoritativeBossFloorLevels.ToArray(),
            ErosionPoint = state.ErosionPoint,
            TicketCount = state.TicketCount,
            SignalCount = state.SignalCount,
            TreasureKeyCount = state.TreasureKeyCount,
            NetherGold = state.NetherGold,
            CodeReloadCount = state.CodeReloadCount,
            CodeCapacity = state.CodeCapacity,
            LockReward = state.LockReward,
            RunKind = effectiveRunKind,
            MaxErosionPoint = state.MaxErosionPoint,
            DifficultyLevel = state.DifficultyLevel > 0
                ? state.DifficultyLevel
                : inheritNether2Metadata ? cached.DifficultyLevel : 0,
            MaxClearedDifficultyLevel = state.MaxClearedDifficultyLevel > 0
                ? state.MaxClearedDifficultyLevel
                : inheritNether2Metadata ? cached.MaxClearedDifficultyLevel : 0,
            FreePlayStack = state.FreePlayStack,
            LastCodeLotteRarityType = state.LastCodeLotteRarityType,
            RouletteSuccessCount = state.RouletteSuccessCount,
            AvailableDifficultyLevels = state.AvailableDifficultyLevels.Count > 0
                ? state.AvailableDifficultyLevels.ToArray()
                : inheritNether2Metadata ? cached.AvailableDifficultyLevels : Array.Empty<int>(),
            DifficultyErosionBonus = state.DifficultyErosionBonus > 0
                ? state.DifficultyErosionBonus
                : inheritNether2Metadata ? cached.DifficultyErosionBonus : 0,
            ContinuationTarget = state.ContinuationTarget
                ?? (state.Status == NetherSessionStatus.Sleep && current[0].FloorId > 0
                    ? resolveContinuationTarget?.Invoke(current[0].FloorId)
                    : null),
            Characters = validatedCharacters!,
            Codes = codes,
            Floors = cached.Floors,
            AcquiredItems = state.AcquiredItems.ToArray(),
            CharacterHpHash = CreateCharacterHash(validatedCharacters!),
            CodeHash = CreateCodeHash(codes),
            MapHash = cached.MapHash,
        };
        return NetherRuntimeSnapshotResult.Success(snapshot);
    }

    public void Clear()
    {
        lock (_gate)
        {
            _lastFullSnapshot = null;
            _battleResultCharacters = null;
        }
    }

    private static bool TryValidateCharacters(
        IReadOnlyList<NetherCharacterState>? characters,
        out NetherCharacterState[]? copied
    )
    {
        copied = null;
        if (characters == null || characters.Count == 0)
            return false;
        NetherCharacterState[] values = characters.ToArray();
        if (values.Any(character => character.CharacterId <= 0
                || character.HpPermille is < 0 or > 1000)
            || values.GroupBy(character => character.CharacterId).Any(group => group.Count() != 1))
        {
            return false;
        }
        copied = values;
        return true;
    }

    internal static string CreateCharacterHash(IEnumerable<NetherCharacterState> characters) =>
        string.Join(
            ";",
            characters.OrderBy(character => character.CharacterId).Select(character =>
                character.CharacterId.ToString(CultureInfo.InvariantCulture) + ":"
                + character.HpPermille.ToString(CultureInfo.InvariantCulture) + ":"
                + (character.IsActive ? "1" : "0")
            )
        );

    internal static string CreateCodeHash(IEnumerable<NetherCodeState> codes) =>
        NetherCodeIdentity.CreatePortfolio(codes);
}
