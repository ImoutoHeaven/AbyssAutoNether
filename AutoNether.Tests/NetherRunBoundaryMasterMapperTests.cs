using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherRunBoundaryMasterMapperTests
{
    [Fact]
    public void Fresh_master_rows_map_only_exact_battle_boss_orders_for_the_current_nether()
    {
        // Fresh Project.dll SHA-256 53806a5b...1300:
        // MNetherMaps exposes id/m_nether_id/max_floor_num; MNetherMapFloors exposes
        // m_nether_map_id/min_order/max_order/type; NetherFloorType.BattleBoss is value 2.
        NetherRunBoundaryMasterMapResult result = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 101,
            maps: new[]
            {
                new NetherRunBoundaryMapMasterRow(101, 7, 80),
                new NetherRunBoundaryMapMasterRow(102, 7, 80),
                new NetherRunBoundaryMapMasterRow(201, 8, 130),
            },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(1, 101, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(2, 101, 11, 19, rawType: 1),
                new NetherRunBoundaryFloorMasterRow(3, 102, 20, 20, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(4, 201, 30, 30, rawType: 2),
            }
        );

        Assert.True(result.IsMapped);
        Assert.Equal(80, result.MasterMaxFloorLevel);
        Assert.Equal(new[] { 10, 20 }, result.BossFloorLevels);
    }

    [Fact]
    public void Ranged_or_out_of_cap_boss_rows_fail_closed_instead_of_inventing_a_floor()
    {
        NetherRunBoundaryMasterMapResult result = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 101,
            maps: new[] { new NetherRunBoundaryMapMasterRow(101, 7, 80) },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(1, 101, 70, 80, rawType: 2),
            }
        );

        Assert.False(result.IsMapped);
        Assert.Equal("non-exact-authoritative-boss-order:1", result.Detail);
    }

    [Fact]
    public void Sibling_map_boss_order_is_validated_against_its_own_max_floor_level()
    {
        NetherRunBoundaryMasterMapResult result = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 101,
            maps: new[]
            {
                new NetherRunBoundaryMapMasterRow(101, 7, 100),
                new NetherRunBoundaryMapMasterRow(102, 7, 50),
            },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(1, 101, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(2, 102, 60, 60, rawType: 2),
            }
        );

        Assert.False(result.IsMapped);
        Assert.Equal("non-exact-authoritative-boss-order:2", result.Detail);

        NetherRunBoundaryMasterMapResult invalidSibling = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 101,
            maps: new[]
            {
                new NetherRunBoundaryMapMasterRow(101, 7, 100),
                new NetherRunBoundaryMapMasterRow(102, 7, 0),
            },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(1, 101, 10, 10, rawType: 2),
            }
        );

        Assert.False(invalidSibling.IsMapped);
        Assert.Equal("invalid-current-nether-map-set", invalidSibling.Detail);
    }

    [Fact]
    public void Exact_out_of_progression_event_boss_template_is_excluded_when_map_has_progression_bosses()
    {
        // Live DownloadCache/e09e6948faf97dadd7376818e2b4f2e6.dat (Nether 2, map=2, max_floor_num=30):
        // progression BattleBoss rows are exact orders 10 (776..779), 20 (845..848), 30 (914..917);
        // id=918 is an event-only trial stage (ToDamageCheckBattle=16, select_parameter=918) at [200, 200].
        NetherRunBoundaryMasterMapResult result = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 2,
            maps: new[]
            {
                new NetherRunBoundaryMapMasterRow(1, 1, 150),
                new NetherRunBoundaryMapMasterRow(2, 2, 30),
            },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(776, 2, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(777, 2, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(778, 2, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(779, 2, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(845, 2, 20, 20, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(846, 2, 20, 20, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(847, 2, 20, 20, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(848, 2, 20, 20, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(914, 2, 30, 30, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(915, 2, 30, 30, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(916, 2, 30, 30, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(917, 2, 30, 30, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(918, 2, 200, 200, rawType: 2),
            }
        );

        Assert.True(result.IsMapped);
        Assert.Equal(30, result.MasterMaxFloorLevel);
        Assert.Equal(new[] { 10, 20, 30 }, result.BossFloorLevels);
    }

    [Theory]
    [InlineData(900, 20, 30)]   // ranged inside [1, max]
    [InlineData(901, 25, 35)]   // ranged straddling max=30
    [InlineData(902, 150, 200)] // ranged strictly above max=30
    [InlineData(903, 0, 0)]     // minimum order < 1
    public void Invalid_or_ranged_boss_orders_fail_closed_even_when_progression_bosses_exist(
        long badFloorId,
        int minOrder,
        int maxOrder
    )
    {
        NetherRunBoundaryMasterMapResult result = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 2,
            maps: new[] { new NetherRunBoundaryMapMasterRow(2, 2, 30) },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(776, 2, 10, 10, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(914, 2, 30, 30, rawType: 2),
                new NetherRunBoundaryFloorMasterRow(badFloorId, 2, minOrder, maxOrder, rawType: 2),
            }
        );

        Assert.False(result.IsMapped);
        Assert.Equal($"non-exact-authoritative-boss-order:{badFloorId}", result.Detail);
    }

    [Fact]
    public void Map_whose_only_boss_row_is_above_max_floor_fails_closed()
    {
        NetherRunBoundaryMasterMapResult result = NetherRunBoundaryMasterMapper.Map(
            currentMapId: 102,
            maps: new[] { new NetherRunBoundaryMapMasterRow(102, 7, 50) },
            floors: new[]
            {
                new NetherRunBoundaryFloorMasterRow(2, 102, 60, 60, rawType: 2),
            }
        );

        Assert.False(result.IsMapped);
        Assert.Equal("non-exact-authoritative-boss-order:2", result.Detail);
    }
}
