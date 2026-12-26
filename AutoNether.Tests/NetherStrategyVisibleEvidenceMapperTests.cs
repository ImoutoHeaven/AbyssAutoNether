#nullable enable

using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherStrategyVisibleEvidenceMapperTests
{
    [Fact]
    public void Current_native_treasure_event_authority_preserves_exact_reward_and_known_sibling_evidence()
    {
        NetherFloorNode recovery = Floor(101, 10001, NetherFloorNodeType.Recovery);
        NetherFloorNode treasure = Floor(102, 10002, NetherFloorNodeType.Treasure);
        var request = new NetherStrategyVisibleEvidenceCaptureRequest(
            [recovery, treasure],
            [],
            [],
            [
                new NetherFloorEventMasterRow(401, 101, 5, 4011, 0, 0, 0),
                new NetherFloorEventMasterRow(501, 102, 10, 601, 0, 0, 0),
            ],
            [
                new NetherFloorEventPartMasterRow(4011, 0, 0, 0, 0, 0, 0, 165, 0, 40),
                new NetherFloorEventPartMasterRow(601, 0, 0, 0, 0, 0, 0, 30, 701, 2),
            ],
            [new NetherStrategyItemMasterRow(701, 91, 5, 888, 9)]
        )
        {
            UsesCurrentNativeTreasureEventAuthority = true,
            ExtendIdByNodeId = new Dictionary<long, long>
            {
                [10001] = 401,
                [10002] = 501,
            },
            TypedSemanticProvider = new NetherStrategyTypedSemanticProviderEvidence
            {
                CanonicalRewardTiers =
                [new NetherCanonicalRewardTierProviderEvidence(701, NetherCanonicalRewardTier.GoldRankFive, 91)],
            },
        };

        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(request);

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleMapEvidence visible = result.Evidence!;
        NetherStrategyVisibleContentRow knownRecovery = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == recovery.NodeId
                && row.Kind == NetherStrategyVisibleContentKind.Event
                && row.EventPartId == 4011
        );
        Assert.True(knownRecovery.IsKnown, knownRecovery.UnknownReason);
        Assert.Equal(401, knownRecovery.MasterRowId);

        NetherStrategyVisibleContentRow authoritativeTreasure = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == treasure.NodeId
                && row.Kind == NetherStrategyVisibleContentKind.Treasure
        );
        Assert.True(authoritativeTreasure.IsKnown, authoritativeTreasure.UnknownReason);
        Assert.Equal(501, authoritativeTreasure.MasterRowId);
        Assert.Equal(501, authoritativeTreasure.EventId);

        NetherStrategyVisibleContentRow exactReward = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == treasure.NodeId
                && row.Kind == NetherStrategyVisibleContentKind.Item
        );
        Assert.Equal(501, exactReward.EventId);
        Assert.Equal(601, exactReward.EventPartId);
        Assert.Equal(701, exactReward.ContentId);
        Assert.True(exactReward.IsKnown, exactReward.UnknownReason);
        Assert.Equal(NetherCanonicalRewardTier.GoldRankFive, exactReward.CanonicalRewardTier);

        var snapshot = new NetherSnapshot
        {
            Status = NetherSessionStatus.Play,
            NetherId = 1,
            MapId = 2,
            CurrentFloorId = recovery.FloorId,
            CurrentNodeId = recovery.NodeId,
            FloorLevel = 20,
            MasterMaxFloorLevel = 130,
            AuthoritativeBossFloorLevels = new[] { 10, 20, 30, 40, 50, 60, 70 },
            Floors = request.Floors,
            CharacterHpHash = "party",
            CodeHash = "codes",
            MapHash = "map",
        };
        NetherStrategyEvidenceMapResult package = NetherStrategyEvidenceMapper.Map(
            new NetherStrategyEvidenceMapRequest(
                new NetherStrategyEvidenceIdentity(3, 3, 3, snapshot.Fingerprint),
                snapshot
            )
            {
                VisibleMap = visible,
            }
        );
        Assert.True(package.IsMapped, package.Detail);
        Assert.True(package.Package!.VisibleMap.IsKnown, package.Package.VisibleMap.UnknownReason);
    }

    [Fact]
    public void Production_mapper_resolves_direct_treasure_and_event_battles_through_exact_master_relations()
    {
        // Fresh Project.dll SHA-256 53806a5b...1300 and GameAssembly.dll SHA-256
        // 573fa8...e1fb: NetherFloorModel.CreateModel resolves MNetherFloorBattles by
        // m_nether_map_floor_id and then MNetherBattleStages by m_nether_battle_stage_id.
        // NetherTreasurePopupController.InitializeView resolves MNetherFloorEvents/Parts from the
        // live map-floor/ExtendId. IDs are deliberately all different so ID reuse cannot pass.
        NetherFloorNode battle = Floor(101, 10001, NetherFloorNodeType.Battle);
        NetherFloorNode treasure = Floor(102, 10002, NetherFloorNodeType.Treasure);
        NetherFloorNode eventFloor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherFloorNode boss = Floor(104, 10004, NetherFloorNodeType.Boss);
        NetherFloorNode futureShop = Floor(105, 10005, NetherFloorNodeType.Shop);
        var request = new NetherStrategyVisibleEvidenceCaptureRequest(
            [battle, treasure, eventFloor, boss, futureShop],
            [
                new NetherStrategyBattleMasterRow(901, 101, 2, 1901, 321),
                new NetherStrategyBattleMasterRow(902, 999, 3, 1902, 654),
                new NetherStrategyBattleMasterRow(904, 104, 4, 1904, 777),
            ],
            [new NetherStrategyTreasureMasterRow(801, 102)],
            [
                new NetherFloorEventMasterRow(501, 102, 10, 601, 0, 0, 0),
                new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0),
            ],
            [
                new NetherFloorEventPartMasterRow(601, 0, 0, 0, 0, 0, 0, 30, 701, 2),
                new NetherFloorEventPartMasterRow(602, 8, 999, 2, 123, 3, 7, 165, 0, 40),
            ],
            [new NetherStrategyItemMasterRow(701, 77, 5, 888, 9)]
        )
        {
            ExtendIdByNodeId = new Dictionary<long, long>
            {
                [10002] = 501,
                [10003] = 502,
            },
        };

        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(request);

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleMapEvidence visible = result.Evidence!;
        NetherStrategyVisibleContentRow direct = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10001 && row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.Equal(901, direct.MasterRowId);
        Assert.Equal(101, direct.MapFloorMasterId);
        Assert.Equal(1901, direct.BattleStageId);
        Assert.Equal(2, direct.BattleType);
        Assert.Equal(321, direct.CodeDropRatio);

        NetherStrategyVisibleContentRow treasureRow = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10002 && row.Kind == NetherStrategyVisibleContentKind.Treasure
        );
        Assert.Equal(801, treasureRow.MasterRowId);
        Assert.Equal(501, treasureRow.EventId);
        NetherStrategyVisibleContentRow reward = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10002 && row.Kind == NetherStrategyVisibleContentKind.Item
        );
        Assert.Equal(601, reward.EventPartId);
        Assert.Equal(701, reward.ContentId);
        Assert.False(reward.IsKnown);
        Assert.Equal(0, reward.ItemType);
        Assert.Equal(0, reward.ItemRarity);
        Assert.Equal(77, reward.RawItemType);
        Assert.Equal(5, reward.RawItemRarity);
        Assert.Equal(888, reward.ItemValue);
        Assert.Equal(9, reward.ItemPossessionLimit);

        NetherStrategyVisibleContentRow eventBattle = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10003 && row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.Equal(902, eventBattle.MasterRowId);
        Assert.Equal(1902, eventBattle.BattleStageId);
        Assert.Equal(654, eventBattle.CodeDropRatio);
        Assert.Equal(602, eventBattle.EventPartId);

        NetherStrategyVisibleContentRow eventOption = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10003
                && row.Kind == NetherStrategyVisibleContentKind.Event
                && row.EventPartId == 602
        );
        NetherStrategyVisibleEventOptionEvidence option = Assert.Single(eventOption.EventOptions);
        Assert.Equal(1, option.OptionNumber);
        Assert.Collection(
            option.Effects,
            effect =>
            {
                Assert.Equal(NetherStrategyVisibleEventEffectSource.Target1, effect.Source);
                Assert.Equal(8, effect.RawType);
                Assert.Equal(999, effect.RawParameter);
                Assert.True(effect.IsKnown, effect.UnknownReason);
                Assert.Equal(NetherEffectKind.Battle, effect.EffectKind);
            },
            effect =>
            {
                Assert.Equal(NetherStrategyVisibleEventEffectSource.Target2, effect.Source);
                Assert.Equal(2, effect.RawType);
                Assert.Equal(123, effect.RawParameter);
                Assert.Equal(NetherEffectKind.Damage, effect.EffectKind);
                Assert.True(effect.IsKnown, effect.UnknownReason);
            },
            effect =>
            {
                Assert.Equal(NetherStrategyVisibleEventEffectSource.Target3, effect.Source);
                Assert.Equal(3, effect.RawType);
                Assert.Equal(7, effect.RawParameter);
                Assert.Equal(NetherEffectKind.Erosion, effect.EffectKind);
                Assert.True(effect.IsKnown, effect.UnknownReason);
            },
            effect =>
            {
                Assert.Equal(NetherStrategyVisibleEventEffectSource.Content, effect.Source);
                Assert.Equal(165, effect.RawType);
                Assert.Equal(0, effect.ContentId);
                Assert.Equal(40, effect.Amount);
                Assert.True(effect.IsKnown, effect.UnknownReason);
            }
        );

        NetherStrategyVisibleContentRow bossRow = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10004 && row.Kind == NetherStrategyVisibleContentKind.Boss
        );
        Assert.Equal(904, bossRow.MasterRowId);
        Assert.Equal(1904, bossRow.BattleStageId);

        NetherStrategyVisibleContentRow shop = Assert.Single(
            visible.ContentRows,
            row => row.NodeId == 10005 && row.Kind == NetherStrategyVisibleContentKind.ShopInventory
        );
        Assert.False(shop.IsKnown);
        Assert.Equal("shop-inventory-not-materialized-before-entry", shop.UnknownReason);

        var snapshot = new NetherSnapshot
        {
            Status = NetherSessionStatus.Play,
            NetherId = 1,
            MapId = 2,
            CurrentFloorId = battle.FloorId,
            CurrentNodeId = battle.NodeId,
            FloorLevel = 20,
            MasterMaxFloorLevel = 130,
            AuthoritativeBossFloorLevels = new[] { 10, 20, 30, 40, 50, 60, 70 },
            Floors = request.Floors,
            CharacterHpHash = "party",
            CodeHash = "codes",
            MapHash = "map",
        };
        NetherStrategyEvidenceMapResult package = NetherStrategyEvidenceMapper.Map(
            new NetherStrategyEvidenceMapRequest(
                new NetherStrategyEvidenceIdentity(3, 3, 3, snapshot.Fingerprint),
                snapshot
            )
            {
                VisibleMap = visible,
            }
        );
        Assert.True(package.IsMapped, package.Detail);
        Assert.True(package.Package!.VisibleMap.IsKnown, package.Package.VisibleMap.UnknownReason);
    }

    [Fact]
    public void Production_visible_mapper_keeps_nonzero_target_seven_and_code_offer_content_id_unknown()
    {
        NetherFloorNode eventFloor = Floor(103, 10003, NetherFloorNodeType.Event);
        var request = new NetherStrategyVisibleEvidenceCaptureRequest(
            [eventFloor],
            [],
            [],
            [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
            [new NetherFloorEventPartMasterRow(602, 7, 999, 0, 0, 0, 0, 160, 999, 1)],
            []
        )
        {
            ExtendIdByNodeId = new Dictionary<long, long> { [10003] = 502 },
        };

        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(request);

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow eventRow = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.NodeId == 10003 && row.Kind == NetherStrategyVisibleContentKind.Event
        );
        NetherStrategyVisibleEventOptionEvidence option = Assert.Single(eventRow.EventOptions);
        Assert.All(option.Effects.Where(effect => effect.IsPresent), effect => Assert.False(effect.IsKnown));
        Assert.Contains(option.Effects, effect => effect.RawType == 7 && effect.UnknownReason.Length > 0);
        Assert.Contains(option.Effects, effect => effect.RawType == 160 && effect.UnknownReason.Length > 0);
    }

    [Theory]
    [InlineData(165)]
    [InlineData(166)]
    public void Production_visible_mapper_keeps_negative_resource_content_id_unknown(int contentType)
    {
        NetherFloorNode eventFloor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [eventFloor],
                [],
                [],
                [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
                [new NetherFloorEventPartMasterRow(602, 0, 0, 0, 0, 0, 0, contentType, -1, 1)],
                []
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [10003] = 502 },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow eventRow = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.NodeId == 10003 && row.Kind == NetherStrategyVisibleContentKind.Event
        );
        NetherStrategyVisibleEventEffectEvidence effect = Assert.Single(
            Assert.Single(eventRow.EventOptions).Effects,
            candidate => candidate.RawType == contentType
        );
        Assert.False(effect.IsKnown);
        Assert.Equal(-1, effect.ContentId);
    }

    [Fact]
    public void Production_visible_mapper_keeps_out_of_domain_item_rarity_unknown()
    {
        NetherFloorNode eventFloor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [eventFloor],
                [],
                [],
                [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
                [new NetherFloorEventPartMasterRow(602, 0, 0, 0, 0, 0, 0, 30, 701, 1)],
                [new NetherStrategyItemMasterRow(701, 91, 999, 1, 99)]
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [10003] = 502 },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow item = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.NodeId == 10003 && row.Kind == NetherStrategyVisibleContentKind.Item
        );
        Assert.False(item.IsKnown);
        Assert.Contains("event-item-canonical-semantic-unavailable", item.UnknownReason);
    }

    [Fact]
    public void Production_visible_mapper_does_not_promote_raw_canonical_item_without_typed_provider()
    {
        NetherFloorNode eventFloor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [eventFloor],
                [],
                [],
                [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
                [new NetherFloorEventPartMasterRow(602, 0, 0, 0, 0, 0, 0, 30, 701, 1)],
                [new NetherStrategyItemMasterRow(701, 91, (int)NetherRewardRarity.Red, 1, 99)]
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [10003] = 502 },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow item = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Item
        );
        Assert.False(item.IsKnown);
        Assert.Equal(NetherCanonicalRewardTier.Unknown, item.CanonicalRewardTier);
        Assert.Equal(0, item.ItemType);
        Assert.Equal(0, item.ItemRarity);
    }

    [Fact]
    public void Production_assembler_derives_exact_extend_identity_from_the_interactive_capture()
    {
        NetherFloorNode floor = Floor(103, 10003, NetherFloorNodeType.Event);
        var snapshot = new NetherSnapshot
        {
            Status = NetherSessionStatus.Play,
            CurrentFloorId = floor.FloorId,
            CurrentNodeId = floor.NodeId,
            Floors = [floor],
        };
        var interactiveInput = new NetherInteractiveFloorPreEntrySafetyInput(
            FloorKind: NetherFloorNodeType.Event,
            FloorMasterId: floor.FloorId,
            MapFloorRows: [],
            EventRows: [],
            EventPartRows: [],
            CurrentErosion: 20,
            ActiveHpPermille: [500],
            CurrentNetherGold: 0,
            CurrentTreasureKeys: 0,
            Settings: new NetherAutoClimbSettings()
        )
        {
            FloorExtendId = 502,
        };
        NetherRuntimeInteractivePreEntryInputsResult interactive =
            NetherRuntimeInteractivePreEntryInputsResult.Success(
                new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>
                {
                    [floor.NodeId] = new NetherRuntimeInteractivePreEntryCaptureResult
                    {
                        IsCaptured = true,
                        Input = interactiveInput,
                    },
                }
            );
        var capturedMasters = new NetherStrategyVisibleEvidenceCaptureRequest(
            [floor],
            [new NetherStrategyBattleMasterRow(902, 999, 3, 1902, 654)],
            [],
            [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
            [new NetherFloorEventPartMasterRow(602, 8, 999, 0, 0, 0, 0, 0, 0, 0)],
            []
        );

        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceAssembler.Assemble(
                new NetherStrategyVisibleEvidenceAssemblyRequest(
                    snapshot,
                    interactive,
                    NetherRuntimePopupResult.Failure("no-current-popup"),
                    capturedMasters
                )
            );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow eventBattle = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.NodeId == floor.NodeId
                && row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.Equal(602, eventBattle.EventPartId);
        Assert.Equal(902, eventBattle.MasterRowId);
        Assert.Equal(1902, eventBattle.BattleStageId);
    }

    [Fact]
    public void Duplicate_item_master_row_isolated_to_the_dependent_event_option()
    {
        NetherFloorNode floor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    [floor],
                    [],
                    [],
                    [new NetherFloorEventMasterRow(502, 103, 20, 602, 603, 0, 0)],
                    [
                        new NetherFloorEventPartMasterRow(602, 0, 0, 0, 0, 0, 0, 30, 701, 1),
                        new NetherFloorEventPartMasterRow(603, 0, 0, 0, 0, 0, 0, 165, 0, 40),
                    ],
                    [
                        new NetherStrategyItemMasterRow(701, 77, 5, 888, 9),
                        new NetherStrategyItemMasterRow(701, 78, 6, 999, 9),
                    ]
                )
                {
                    ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 502 },
                }
            );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.False(
            Assert.Single(result.Evidence!.ContentRows, row => row.Kind == NetherStrategyVisibleContentKind.Item)
                .IsKnown
        );
        Assert.True(
            Assert.Single(result.Evidence.ContentRows, row => row.Kind == NetherStrategyVisibleContentKind.Resource)
                .IsKnown
        );
    }

    [Fact]
    public void Duplicate_battle_master_row_isolated_to_the_dependent_event_option()
    {
        NetherFloorNode floor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    [floor],
                    [
                        new NetherStrategyBattleMasterRow(901, 999, 2, 1901, 321),
                        new NetherStrategyBattleMasterRow(901, 999, 3, 1902, 654),
                    ],
                    [],
                    [new NetherFloorEventMasterRow(502, 103, 20, 602, 603, 0, 0)],
                    [new NetherFloorEventPartMasterRow(602, 8, 999, 0, 0, 0, 0, 0, 0, 0),
                        new NetherFloorEventPartMasterRow(603, 0, 0, 0, 0, 0, 0, 165, 0, 40),
                    ],
                    []
                )
                {
                    ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 502 },
                }
            );

        Assert.True(result.IsSuccess, result.Detail);
        Assert.False(
            Assert.Single(result.Evidence!.ContentRows, row => row.Kind == NetherStrategyVisibleContentKind.Battle)
                .IsKnown
        );
        Assert.True(
            Assert.Single(result.Evidence.ContentRows, row => row.Kind == NetherStrategyVisibleContentKind.Resource)
                .IsKnown
        );
    }

    [Theory]
    [InlineData(1, "NormalBattle")]
    [InlineData(2, "Boss")]
    [InlineData(3, "MiniBoss")]
    public void Native_battle_type_resolves_event_semantic_tier_without_provider(
        int rawBattleType,
        string expectedTierName
    )
    {
        NetherEventBattleTier expectedTier = Enum.Parse<NetherEventBattleTier>(expectedTierName);
        NetherFloorNode floor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    [floor],
                    [new NetherStrategyBattleMasterRow(901, 999, rawBattleType, 1901, 321)],
                    [],
                    [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
                    [new NetherFloorEventPartMasterRow(602, 8, 999, 0, 0, 0, 0, 0, 0, 0)],
                    []
                )
                {
                    ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 502 },
                }
            );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow battle = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.Equal(901, battle.MasterRowId);
        Assert.Equal(999, battle.MapFloorMasterId);
        Assert.Equal(1901, battle.BattleStageId);
        Assert.Equal(rawBattleType, battle.BattleType);
        Assert.True(battle.IsKnown, battle.UnknownReason);
        Assert.Equal(expectedTier, battle.EventBattleTier);

        NetherStrategyVisibleContentRow option = Assert.Single(
            result.Evidence.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Event
        );
        NetherStrategyVisibleEventEffectEvidence effect = Assert.Single(option.EventOptions).Effects[0];
        Assert.Equal(NetherEffectKind.Battle, effect.EffectKind);
        Assert.True(effect.IsKnown, effect.UnknownReason);
    }

    [Fact]
    public void Event_battle_lookup_uses_map_floor_id_instead_of_primary_id()
    {
        NetherFloorNode floor = Floor(783, 10783, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    [floor],
                    [
                        // Wrong row whose primary id collides with select_parameter=794
                        new NetherStrategyBattleMasterRow(794, 1999, 1, 999, 0),
                        // Real Floor 11 Event 665 part 21101 battle row
                        new NetherStrategyBattleMasterRow(313, 794, 3, 184, 1000),
                    ],
                    [],
                    [new NetherFloorEventMasterRow(665, 783, 1, 21101, 0, 0, 0)],
                    [new NetherFloorEventPartMasterRow(21101, 8, 794, 0, 0, 0, 0, 0, 0, 0)],
                    []
                )
                {
                    ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 665 },
                }
            );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow battle = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.True(battle.IsKnown, battle.UnknownReason);
        Assert.Equal(313, battle.MasterRowId);
        Assert.Equal(794, battle.MapFloorMasterId);
        Assert.Equal(184, battle.BattleStageId);
        Assert.Equal(NetherEventBattleTier.MiniBoss, battle.EventBattleTier);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(99)]
    public void Invalid_raw_native_battle_type_fails_closed(int rawBattleType)
    {
        NetherFloorNode floor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result =
            NetherStrategyVisibleEvidenceMapper.Map(
                new NetherStrategyVisibleEvidenceCaptureRequest(
                    [floor],
                    [new NetherStrategyBattleMasterRow(901, 999, rawBattleType, 1901, 321)],
                    [],
                    [new NetherFloorEventMasterRow(502, 103, 20, 602, 0, 0, 0)],
                    [new NetherFloorEventPartMasterRow(602, 8, 999, 0, 0, 0, 0, 0, 0, 0)],
                    []
                )
                {
                    ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 502 },
                }
            );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow battle = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.Equal(901, battle.MasterRowId);
        Assert.Equal(1901, battle.BattleStageId);
        Assert.Equal(rawBattleType, battle.BattleType);
        Assert.False(battle.IsKnown);
        Assert.Contains("semantic", battle.UnknownReason);

        NetherStrategyVisibleContentRow option = Assert.Single(
            result.Evidence.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Event
        );
        NetherStrategyVisibleEventEffectEvidence effect = Assert.Single(option.EventOptions).Effects[0];
        Assert.Equal(NetherEffectKind.Battle, effect.EffectKind);
        Assert.False(effect.IsKnown);
        Assert.Contains("semantic", effect.UnknownReason);
    }

    [Fact]
    public void Conflicting_typed_provider_evidence_is_ambiguous_for_both_reward_and_battle_rows()
    {
        NetherFloorNode floor = Floor(103, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [floor],
                [new NetherStrategyBattleMasterRow(901, 999, 2, 1901, 321)],
                [],
                [new NetherFloorEventMasterRow(502, 103, 20, 602, 603, 0, 0)],
                [
                    new NetherFloorEventPartMasterRow(602, 8, 901, 0, 0, 0, 0, 0, 0, 0),
                    new NetherFloorEventPartMasterRow(603, 0, 0, 0, 0, 0, 0, 30, 701, 1),
                ],
                [new NetherStrategyItemMasterRow(701, 91, 5, 1, 99)]
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 502 },
                TypedSemanticProvider = new NetherStrategyTypedSemanticProviderEvidence
                {
                    CanonicalRewardTiers =
                    [
                        new NetherCanonicalRewardTierProviderEvidence(701, NetherCanonicalRewardTier.GoldRankFive, 91),
                        new NetherCanonicalRewardTierProviderEvidence(701, NetherCanonicalRewardTier.RedRankFive, 91),
                    ],
                    EventBattleTiers =
                    [
                        new NetherEventBattleTierProviderEvidence(901, NetherEventBattleTier.Boss),
                        new NetherEventBattleTierProviderEvidence(901, NetherEventBattleTier.NormalBattle),
                    ],
                },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow battle = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle
        );
        Assert.False(battle.IsKnown);
        Assert.Equal(NetherEventBattleTier.Unknown, battle.EventBattleTier);
        NetherStrategyVisibleContentRow item = Assert.Single(
            result.Evidence.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Item
        );
        Assert.Equal(NetherCanonicalRewardTier.Unknown, item.CanonicalRewardTier);
    }

    [Fact]
    public void Zero_effect_noop_event_part_maps_as_present_known_noop_for_visible_and_encounter_vector_evidence()
    {
        // Live Nether2 Roulette event 638: option 1 = 80001 (ToRoulette), option 2 = 80002 (pure NoOp leave).
        NetherFloorNode floor = Floor(714, 10003, NetherFloorNodeType.Event);
        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [floor],
                [],
                [],
                [new NetherFloorEventMasterRow(638, 9, 1, 80001, 80002, 0, 0)],
                [
                    new NetherFloorEventPartMasterRow(80001, 15, 1, 0, 0, 0, 0, 0, 0, 0),
                    new NetherFloorEventPartMasterRow(80002, 0, 0, 0, 0, 0, 0, 0, 0, 0),
                ],
                []
            )
            {
                ExtendIdByNodeId = new Dictionary<long, long> { [floor.NodeId] = 638 },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow leaveRow = Assert.Single(
            result.Evidence!.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Event && row.EventPartId == 80002
        );
        Assert.True(leaveRow.IsKnown);
        NetherStrategyVisibleEventOptionEvidence leaveOption = Assert.Single(leaveRow.EventOptions);
        Assert.Equal(2, leaveOption.OptionNumber);
        NetherStrategyVisibleEventEffectEvidence presentEffect = Assert.Single(
            leaveOption.Effects,
            effect => effect.IsPresent
        );
        Assert.Equal(NetherEffectKind.NoOp, presentEffect.EffectKind);
        Assert.True(presentEffect.IsKnown);
        Assert.Equal(0, presentEffect.Amount);
        Assert.Equal(0, presentEffect.ContentId);

        // Encounter vector evaluation must also see the present NoOp effect instead of invalid-event-effect-count.
        var snapshot = new NetherSnapshot
        {
            RunKind = NetherRunKind.Nether2,
            CurrentFloorId = 710,
            CurrentNodeId = 10000,
            FloorLevel = 0,
            ErosionPoint = 0,
            MaxErosionPoint = 100,
            NetherGold = 100,
            Floors = [floor],
        };
        var context = new NetherRouteSafetyContext
        {
            VisibleMap = result.Evidence,
        };
        var horizon = new NetherRouteHorizonSafetyEvaluation
        {
            IsEligible = true,
            HorizonSteps =
            [
                new NetherRouteHorizonStep(
                    floor.NodeId,
                    floor.NodeType,
                    0,
                    null,
                    Array.Empty<NetherErosionModifier>()
                ),
            ],
        };
        NetherRouteEncounterVector vector = NetherRouteEncounterVectorPolicy.Build(
            snapshot,
            context,
            floor,
            horizon
        );
        Assert.True(vector.IsKnown, vector.UnknownReason);
    }

    [Fact]
    public void Unlocked_secret_treasure_floor_emits_visible_content_rows_while_locked_secret_floor_is_omitted()
    {
        var unlockedSecretTreasure = new NetherFloorNode(832, 17, 4, NetherFloorNodeType.Treasure)
        {
            NodeId = 77309411333,
            ApiFloorIndex = 4,
            IsHidden = true,
            IsUnlocked = true,
        };
        var lockedSecretTreasure = new NetherFloorNode(901, 27, 4, NetherFloorNodeType.Treasure)
        {
            NodeId = 120259084293,
            ApiFloorIndex = 4,
            IsHidden = true,
            IsUnlocked = false,
        };

        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [unlockedSecretTreasure, lockedSecretTreasure, null!],
                [],
                [],
                [new NetherFloorEventMasterRow(716, 37, 1, 2000, 2001, 2002, 0) { Type = 3 }],
                [
                    new NetherFloorEventPartMasterRow(2000, 6, 1, 0, 0, 0, 0, 0, 0, 0) { LotteryContentId = 11, LotteryAmount = 1 },
                    new NetherFloorEventPartMasterRow(2001, 2, 800, 0, 0, 0, 0, 0, 0, 0) { LotteryContentId = 11, LotteryAmount = 1 },
                    new NetherFloorEventPartMasterRow(2002, 3, 90, 0, 0, 0, 0, 0, 0, 0) { LotteryContentId = 11, LotteryAmount = 1 },
                ],
                []
            )
            {
                UsesCurrentNativeTreasureEventAuthority = true,
                ExtendIdByNodeId = new Dictionary<long, long>
                {
                    [unlockedSecretTreasure.NodeId] = 716,
                    [lockedSecretTreasure.NodeId] = 716,
                },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherFloorNode retainedFloor = Assert.Single(result.Evidence!.Floors);
        Assert.Equal(unlockedSecretTreasure.NodeId, retainedFloor.NodeId);
        Assert.DoesNotContain(
            result.Evidence.Floors,
            floor => floor == null || floor.NodeId == lockedSecretTreasure.NodeId
        );
        Assert.Contains(
            result.Evidence.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Treasure
                && row.NodeId == unlockedSecretTreasure.NodeId
                && row.EventId == 716
                && row.IsKnown
        );
        Assert.Equal(
            3,
            result.Evidence.ContentRows.Count(row =>
                row.Kind == NetherStrategyVisibleContentKind.Event
                && row.NodeId == unlockedSecretTreasure.NodeId
                && row.EventId == 716
                && row.IsKnown)
        );
        Assert.DoesNotContain(
            result.Evidence.ContentRows,
            row => row.NodeId == lockedSecretTreasure.NodeId
        );
    }

    [Theory]
    [InlineData(16, (int)NetherEffectKind.ToDamageCheckBattle)]
    [InlineData(17, (int)NetherEffectKind.ToTimeAttackBattle)]
    public void Special_battle_target_types_require_master_lookup_when_positive_and_allow_zero_parameter(
        int rawType,
        int expectedKindValue
    )
    {
        NetherEffectKind expectedKind = (NetherEffectKind)expectedKindValue;
        NetherFloorNode eventFloor = Floor(600, 10600, NetherFloorNodeType.Event);
        NetherFloorEventMasterRow eventRow = new(600, 600, 1, 6001, 6002, 6003, 0);
        NetherFloorEventPartMasterRow[] parts =
        [
            new(6001, rawType, 0, 0, 0, 0, 0, 0, 0, 0),
            new(6002, rawType, 700, 0, 0, 0, 0, 0, 0, 0),
            new(6003, rawType, 701, 0, 0, 0, 0, 0, 0, 0),
        ];
        NetherStrategyBattleMasterRow[] battles =
        [
            new(Id: 7000, MapFloorMasterId: 700, BattleType: 1, BattleStageId: 1001, CodeDropRatio: 100),
        ];

        NetherStrategyVisibleEvidenceCaptureResult result = NetherStrategyVisibleEvidenceMapper.Map(
            new NetherStrategyVisibleEvidenceCaptureRequest(
                [eventFloor],
                battles,
                [],
                [eventRow],
                parts,
                []
            )
            {
                TypedSemanticProvider = new NetherStrategyTypedSemanticProviderEvidence
                {
                    EventBattleTiers =
                    [
                        new NetherEventBattleTierProviderEvidence(7000, NetherEventBattleTier.NormalBattle),
                    ],
                },
            }
        );

        Assert.True(result.IsSuccess, result.Detail);
        NetherStrategyVisibleContentRow[] eventRows = result.Evidence!.ContentRows
            .Where(row => row.Kind == NetherStrategyVisibleContentKind.Event)
            .ToArray();
        NetherStrategyVisibleEventOptionEvidence zeroOption = eventRows
            .Single(row => row.EventPartId == 6001)
            .EventOptions.Single();
        NetherStrategyVisibleEventEffectEvidence zeroEffect = zeroOption.Effects.Single(e => e.IsPresent);
        Assert.Equal(expectedKind, zeroEffect.EffectKind);
        Assert.True(zeroEffect.IsKnown);

        NetherStrategyVisibleEventOptionEvidence foundOption = eventRows
            .Single(row => row.EventPartId == 6002)
            .EventOptions.Single();
        NetherStrategyVisibleEventEffectEvidence foundEffect = foundOption.Effects.Single(e => e.IsPresent);
        Assert.Equal(expectedKind, foundEffect.EffectKind);
        Assert.True(foundEffect.IsKnown);

        NetherStrategyVisibleContentRow foundBattle = Assert.Single(
            result.Evidence.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle && row.EventPartId == 6002
        );
        Assert.True(foundBattle.IsKnown);
        Assert.Equal(7000, foundBattle.MasterRowId);
        Assert.Equal(NetherEventBattleTier.NormalBattle, foundBattle.EventBattleTier);

        NetherStrategyVisibleContentRow missingBattle = Assert.Single(
            result.Evidence.ContentRows,
            row => row.Kind == NetherStrategyVisibleContentKind.Battle && row.EventPartId == 6003
        );
        Assert.False(missingBattle.IsKnown);
        Assert.Equal("event-battle-master-row-unavailable:701", missingBattle.UnknownReason);
    }

    private static NetherFloorNode Floor(long masterId, long nodeId, NetherFloorNodeType type) =>
        new(masterId, 20, 0, type)
        {
            NodeId = nodeId,
            ApiFloorIndex = checked((int)(nodeId - 10000)),
            IsUnlocked = true,
        };
}
