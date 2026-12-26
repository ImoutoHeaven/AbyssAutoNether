#nullable enable

using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherTransitionSnapshotCacheTests
{
    [Fact]
    public void Scene_teardown_uses_fresh_datastore_identity_with_cached_floor_graph()
    {
        var cache = new NetherTransitionSnapshotCache();
        NetherSnapshot before = Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1);
        cache.ObserveFullSnapshot(before);
        cache.BeginBattle();

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            new NetherAuthoritativeTransitionState
            {
                Status = NetherSessionStatus.Battle,
                NetherId = 1,
                MapId = 1,
                CurrentFloorId = 27,
                FloorLevel = 8,
                FloorIndex = 1,
                MaxFloorLevel = 130,
                ContinuanceFloorLevel = 10,
                MasterMaxFloorLevel = 130,
                AuthoritativeBossFloorLevels = BossFloorLevels,
                ErosionPoint = 5,
                TicketCount = 13,
                SignalCount = 0,
                TreasureKeyCount = 0,
                NetherGold = 45,
                CodeReloadCount = 1,
                CodeCapacity = 28,
                LockReward = 0,
                Codes = Array.Empty<NetherCodeState>(),
                AcquiredItems = Array.Empty<NetherRewardItem>(),
            },
            requireFreshBattleCharacters: false
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(NetherSessionStatus.Battle, result.Snapshot!.Status);
        Assert.Equal(27, result.Snapshot.CurrentFloorId);
        Assert.Equal(38654705666, result.Snapshot.CurrentNodeId);
        Assert.Equal(before.Floors, result.Snapshot.Floors);
        Assert.Equal(before.Characters, result.Snapshot.Characters);
        Assert.Equal(45, result.Snapshot.NetherGold);
    }

    [Fact]
    public void Battle_status_zero_master_floor_id_uses_unique_authoritative_coordinate()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        cache.BeginBattle();

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Battle,
                floorId: 0,
                floorLevel: 8,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: false
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(27, result.Snapshot!.CurrentFloorId);
        Assert.Equal(38654705666, result.Snapshot.CurrentNodeId);
    }

    [Fact]
    public void Battle_and_result_resolve_unique_coordinate_when_master_id_lags_selected_floor()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 285, floorLevel: 60, apiFloorIndex: 1) with
        {
            Floors = new[]
            {
                new NetherFloorNode(285, 60, 1, NetherFloorNodeType.Boss)
                {
                    NodeId = 261993005058,
                    ApiFloorIndex = 1,
                    IsUnlocked = true,
                },
                new NetherFloorNode(293, 62, 4, NetherFloorNodeType.MiniBoss)
                {
                    NodeId = 270582939653,
                    ApiFloorIndex = 4,
                    IsUnlocked = true,
                },
            },
        });
        Assert.False(cache.TryCompose(
            TransitionState(NetherSessionStatus.Play, floorId: 285, floorLevel: 62, apiFloorIndex: 4),
            requireFreshBattleCharacters: false
        ).IsSuccess);
        cache.BeginBattle();

        NetherAuthoritativeTransitionState lagging = TransitionState(
            NetherSessionStatus.Battle,
            floorId: 285,
            floorLevel: 62,
            apiFloorIndex: 4
        );
        NetherRuntimeSnapshotResult battle = cache.TryCompose(lagging, requireFreshBattleCharacters: false);
        Assert.True(battle.IsSuccess, battle.Detail);
        Assert.Equal(293, battle.Snapshot!.CurrentFloorId);
        Assert.Equal(270582939653, battle.Snapshot.CurrentNodeId);

        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 720, true),
            new NetherCharacterState(1002, 0, false),
        }));
        NetherRuntimeSnapshotResult result = cache.TryCompose(
            lagging with { Status = NetherSessionStatus.Play },
            requireFreshBattleCharacters: true
        );
        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(293, result.Snapshot!.CurrentFloorId);
        Assert.Equal(270582939653, result.Snapshot.CurrentNodeId);
        Assert.Equal(720, result.Snapshot.Characters[0].HpPermille);
    }

    [Fact]
    public void Battle_status_zero_master_floor_id_fails_when_coordinate_is_not_unique()
    {
        var cache = new NetherTransitionSnapshotCache();
        NetherSnapshot snapshot = Snapshot(
            NetherSessionStatus.Play,
            floorId: 30,
            floorLevel: 7,
            apiFloorIndex: 1
        );
        cache.ObserveFullSnapshot(snapshot with
        {
            Floors = snapshot.Floors.Concat(new[]
            {
                new NetherFloorNode(99, 8, 1, NetherFloorNodeType.Boss)
                {
                    NodeId = 38654705667,
                    ApiFloorIndex = 1,
                    IsUnlocked = true,
                },
            }).ToArray(),
        });

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Battle,
                floorId: 0,
                floorLevel: 8,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: false
        );

        Assert.False(result.IsSuccess);
        Assert.Equal(
            "authoritative-battle-coordinate-not-unique:level=8:api-index=1:matches=2",
            result.Detail
        );
    }

    [Fact]
    public void Play_status_zero_master_floor_id_remains_invalid()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Play,
                floorId: 0,
                floorLevel: 8,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: false
        );

        Assert.False(result.IsSuccess);
        Assert.Equal("invalid-authoritative-current-floor", result.Detail);
    }

    [Fact]
    public void Postbattle_play_status_zero_master_floor_id_uses_unique_authoritative_coordinate()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        cache.BeginBattle();
        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 720, true),
            new NetherCharacterState(1002, 0, false),
        }));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Play,
                floorId: 0,
                floorLevel: 8,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: true
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(NetherSessionStatus.Play, result.Snapshot!.Status);
        Assert.Equal(27, result.Snapshot.CurrentFloorId);
        Assert.Equal(38654705666, result.Snapshot.CurrentNodeId);
        Assert.Equal(720, result.Snapshot.Characters[0].HpPermille);
    }

    [Fact]
    public void Postbattle_sleep_status_zero_master_floor_id_uses_unique_authoritative_coordinate()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        cache.BeginBattle();
        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 720, true),
            new NetherCharacterState(1002, 0, false),
        }));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Sleep,
                floorId: 0,
                floorLevel: 8,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: true
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(NetherSessionStatus.Sleep, result.Snapshot!.Status);
        Assert.Equal(27, result.Snapshot.CurrentFloorId);
        Assert.Equal(38654705666, result.Snapshot.CurrentNodeId);
        Assert.Equal(720, result.Snapshot.Characters[0].HpPermille);
    }

    [Fact]
    public void Postbattle_clear_status_zero_master_floor_id_uses_unique_authoritative_coordinate()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        cache.BeginBattle();
        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 720, true),
            new NetherCharacterState(1002, 0, false),
        }));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Clear,
                floorId: 0,
                floorLevel: 8,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: true
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(NetherSessionStatus.Clear, result.Snapshot!.Status);
        Assert.Equal(27, result.Snapshot.CurrentFloorId);
        Assert.Equal(38654705666, result.Snapshot.CurrentNodeId);
        Assert.Equal(720, result.Snapshot.Characters[0].HpPermille);
    }

    [Fact]
    public void Clear_result_characters_replace_prebattle_hp_in_postbattle_snapshot()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        cache.BeginBattle();
        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 720, true),
            new NetherCharacterState(1002, 0, false),
        }));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            new NetherAuthoritativeTransitionState
            {
                Status = NetherSessionStatus.Play,
                NetherId = 1,
                MapId = 1,
                CurrentFloorId = 27,
                FloorLevel = 8,
                FloorIndex = 1,
                MaxFloorLevel = 130,
                ContinuanceFloorLevel = 10,
                MasterMaxFloorLevel = 130,
                AuthoritativeBossFloorLevels = BossFloorLevels,
                ErosionPoint = 10,
                TicketCount = 13,
                SignalCount = 0,
                TreasureKeyCount = 0,
                NetherGold = 50,
                CodeReloadCount = 1,
                CodeCapacity = 28,
                LockReward = 0,
                Codes = new[]
                {
                    new NetherCodeState(30024, NetherCodeFamily.Safe, 1),
                },
                AcquiredItems = Array.Empty<NetherRewardItem>(),
            },
            requireFreshBattleCharacters: true
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(720, result.Snapshot!.Characters[0].HpPermille);
        Assert.Equal(0, result.Snapshot.Characters[1].HpPermille);
        Assert.Contains("1001:720", result.Snapshot.CharacterHpHash);
        Assert.Contains("30024", result.Snapshot.CodeHash);
    }

    [Fact]
    public void Postbattle_reused_master_floor_id_resolves_the_exact_authoritative_coordinate()
    {
        var cache = new NetherTransitionSnapshotCache();
        NetherSnapshot cached = Snapshot(
            NetherSessionStatus.Play,
            floorId: 219,
            floorLevel: 47,
            apiFloorIndex: 1
        ) with
        {
            CurrentNodeId = 206158430211,
            Floors = new[]
            {
                new NetherFloorNode(219, 47, 1, NetherFloorNodeType.Battle)
                {
                    NodeId = 206158430211,
                    ApiFloorIndex = 1,
                    IsUnlocked = true,
                },
                new NetherFloorNode(219, 48, 1, NetherFloorNodeType.MiniBoss)
                {
                    NodeId = 210453397506,
                    ApiFloorIndex = 1,
                    IsUnlocked = true,
                    PreviousFloorIds = new[] { 206158430211L },
                },
            },
        };
        cache.ObserveFullSnapshot(cached);
        cache.BeginBattle();
        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 720, true),
            new NetherCharacterState(1002, 0, false),
        }));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(
                NetherSessionStatus.Play,
                floorId: 219,
                floorLevel: 48,
                apiFloorIndex: 1
            ),
            requireFreshBattleCharacters: true
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(219, result.Snapshot!.CurrentFloorId);
        Assert.Equal(210453397506, result.Snapshot.CurrentNodeId);
        Assert.Equal(48, result.Snapshot.FloorLevel);
    }

    [Fact]
    public void Postbattle_snapshot_fails_closed_without_authoritative_result_characters()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        cache.BeginBattle();

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            new NetherAuthoritativeTransitionState
            {
                Status = NetherSessionStatus.Play,
                NetherId = 1,
                MapId = 1,
                CurrentFloorId = 27,
                FloorLevel = 8,
                FloorIndex = 1,
                MaxFloorLevel = 130,
                ContinuanceFloorLevel = 10,
                MasterMaxFloorLevel = 130,
                AuthoritativeBossFloorLevels = BossFloorLevels,
                ErosionPoint = 10,
                TicketCount = 13,
                CodeCapacity = 28,
                Codes = Array.Empty<NetherCodeState>(),
                AcquiredItems = Array.Empty<NetherRewardItem>(),
            },
            requireFreshBattleCharacters: true
        );

        Assert.False(result.IsSuccess);
        Assert.Equal("missing-authoritative-battle-result-characters", result.Detail);
    }

    [Fact]
    public void Transition_cannot_reuse_a_graph_from_another_map()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));

        NetherRuntimeSnapshotResult result = cache.TryCompose(
            new NetherAuthoritativeTransitionState
            {
                Status = NetherSessionStatus.Battle,
                NetherId = 1,
                MapId = 2,
                CurrentFloorId = 27,
                FloorLevel = 8,
                FloorIndex = 1,
                MasterMaxFloorLevel = 130,
                AuthoritativeBossFloorLevels = BossFloorLevels,
                Codes = Array.Empty<NetherCodeState>(),
                AcquiredItems = Array.Empty<NetherRewardItem>(),
            },
            requireFreshBattleCharacters: false
        );

        Assert.False(result.IsSuccess);
        Assert.Contains("cached-transition-owner-mismatch", result.Detail);
    }

    private static NetherAuthoritativeTransitionState TransitionState(
        NetherSessionStatus status,
        long floorId,
        int floorLevel,
        int apiFloorIndex
    ) => new()
    {
        Status = status,
        NetherId = 1,
        MapId = 1,
        CurrentFloorId = floorId,
        FloorLevel = floorLevel,
        FloorIndex = apiFloorIndex,
        MaxFloorLevel = 130,
        ContinuanceFloorLevel = 10,
        MasterMaxFloorLevel = 130,
        AuthoritativeBossFloorLevels = BossFloorLevels,
        ErosionPoint = 5,
        TicketCount = 13,
        SignalCount = 0,
        TreasureKeyCount = 0,
        NetherGold = 45,
        CodeReloadCount = 1,
        CodeCapacity = 28,
        LockReward = 0,
        Codes = Array.Empty<NetherCodeState>(),
        AcquiredItems = Array.Empty<NetherRewardItem>(),
    };

    private static NetherSnapshot Snapshot(
        NetherSessionStatus status,
        long floorId,
        int floorLevel,
        int apiFloorIndex
    ) => new()
    {
        Status = status,
        NetherId = 1,
        MapId = 1,
        CurrentFloorId = floorId,
        CurrentNodeId = floorId == 30 ? 34359738370 : 38654705666,
        FloorLevel = floorLevel,
        FloorIndex = apiFloorIndex,
        MaxFloorLevel = 130,
        ContinuanceFloorLevel = 10,
        MasterMaxFloorLevel = 130,
        AuthoritativeBossFloorLevels = BossFloorLevels,
        ErosionPoint = 5,
        TicketCount = 13,
        NetherGold = 45,
        CodeReloadCount = 1,
        CodeCapacity = 28,
        Characters = new[]
        {
            new NetherCharacterState(1001, 900, true),
            new NetherCharacterState(1002, 1000, true),
        },
        Codes = Array.Empty<NetherCodeState>(),
        Floors = new[]
        {
            new NetherFloorNode(30, 7, 1, NetherFloorNodeType.Event)
            {
                NodeId = 34359738370,
                ApiFloorIndex = 1,
                IsUnlocked = true,
            },
            new NetherFloorNode(27, 8, 1, NetherFloorNodeType.MiniBoss)
            {
                NodeId = 38654705666,
                ApiFloorIndex = 1,
                IsUnlocked = true,
                PreviousFloorIds = new[] { 34359738370L },
            },
        },
        CharacterHpHash = "1001:900:1|1002:1000:1",
        CodeHash = string.Empty,
        MapHash = "cached-map-1",
    };

    [Fact]
    public void Sleep_coordinate_fallback_resolves_continuation_target_when_current_floor_id_is_zero()
    {
        var cache = new NetherTransitionSnapshotCache();
        cache.ObserveFullSnapshot(Snapshot(NetherSessionStatus.Play, floorId: 30, floorLevel: 7, apiFloorIndex: 1));
        Assert.True(cache.ObserveBattleResultCharacters(new[]
        {
            new NetherCharacterState(1001, 850, true),
            new NetherCharacterState(1002, 920, true),
        }));

        long? observedResolvedFloorId = null;
        var expectedTarget = new NetherContinuationTarget(2, 777, 7);
        NetherRuntimeSnapshotResult result = cache.TryCompose(
            TransitionState(NetherSessionStatus.Sleep, floorId: 0, floorLevel: 7, apiFloorIndex: 1) with
            {
                ContinuationTarget = null,
            },
            requireFreshBattleCharacters: true,
            resolveContinuationTarget: floorId =>
            {
                observedResolvedFloorId = floorId;
                return expectedTarget;
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal(30, result.Snapshot!.CurrentFloorId);
        Assert.Equal(30, observedResolvedFloorId);
        Assert.Equal(expectedTarget, result.Snapshot.ContinuationTarget);

        // When ContinuationTarget is already populated, the fallback callback is not invoked.
        bool fallbackCalled = false;
        var presetTarget = new NetherContinuationTarget(3, 888, 7);
        NetherRuntimeSnapshotResult presetResult = cache.TryCompose(
            TransitionState(NetherSessionStatus.Sleep, floorId: 30, floorLevel: 7, apiFloorIndex: 1) with
            {
                ContinuationTarget = presetTarget,
            },
            requireFreshBattleCharacters: true,
            resolveContinuationTarget: _ =>
            {
                fallbackCalled = true;
                return expectedTarget;
            }
        );

        Assert.True(presetResult.IsSuccess, presetResult.Detail);
        Assert.False(fallbackCalled);
        Assert.Equal(presetTarget, presetResult.Snapshot!.ContinuationTarget);
    }

    private static readonly int[] BossFloorLevels =
        [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130];
}
