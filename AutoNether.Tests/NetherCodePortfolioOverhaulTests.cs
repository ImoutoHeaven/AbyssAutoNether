#nullable enable

using System;
using System.Collections.Generic;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherCodePortfolioOverhaulTests
{
    [Fact]
    public void Battle_result_resolves_360s_boss_duration_on_six_boss_multi_segment_map()
    {
        NetherFloorNode[] bossFloors =
        [
            new(2005, 5, 0, NetherFloorNodeType.Boss) { NodeId = 5005, IsUnlocked = true },
            new(2010, 10, 0, NetherFloorNodeType.Boss) { NodeId = 5010, IsUnlocked = true },
            new(2015, 15, 0, NetherFloorNodeType.Boss) { NodeId = 5015, IsUnlocked = true },
            new(2020, 20, 0, NetherFloorNodeType.Boss) { NodeId = 5020, IsUnlocked = true },
            new(2025, 25, 0, NetherFloorNodeType.Boss) { NodeId = 5025, IsUnlocked = true },
            new(2030, 30, 0, NetherFloorNodeType.Boss) { NodeId = 5030, IsUnlocked = true },
        ];
        NetherStrategyBattleMasterRow[] battles =
        [
            new(9005, 2005, 2, 10005, 500),
            new(9010, 2010, 2, 10010, 500),
            new(9015, 2015, 2, 10015, 500),
            new(9020, 2020, 2, 10020, 500),
            new(9025, 2025, 2, 10025, 500),
            new(9030, 2030, 2, 10030, 500),
        ];
        NetherCodePolicyBattleStageRow[] stages =
        [
            new(10005, 360),
            new(10010, 360),
            new(10015, 360),
            new(10020, 360),
            new(10025, 360),
            new(10030, 360),
        ];

        NetherSnapshot withFloorLevel = BaseSnapshot(NetherRunKind.Nether2) with
        {
            FloorLevel = 12,
            Floors = bossFloors,
        };
        NetherCodePolicyRouteEvidence resolvedUpcoming =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                withFloorLevel,
                battles,
                stages
            );

        Assert.True(resolvedUpcoming.IsBattleResultBeforeFloorRebind);
        Assert.True(resolvedUpcoming.BossDurationKnown, resolvedUpcoming.BossDurationUnknownReason);
        Assert.Equal(360, resolvedUpcoming.BossDurationSeconds);

        NetherSnapshot withoutFloorLevel = BaseSnapshot(NetherRunKind.Nether2) with
        {
            FloorLevel = 0,
            Floors = bossFloors,
        };
        NetherCodePolicyRouteEvidence resolvedAllAgree =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                withoutFloorLevel,
                battles,
                stages
            );

        Assert.True(resolvedAllAgree.BossDurationKnown, resolvedAllAgree.BossDurationUnknownReason);
        Assert.Equal(360, resolvedAllAgree.BossDurationSeconds);
    }

    [Fact]
    public void Battle_result_falls_back_to_map_floor_rows_when_snapshot_has_zero_floors()
    {
        NetherSnapshot snapshot = BaseSnapshot(NetherRunKind.Nether2) with
        {
            MapId = 200,
            FloorLevel = 7,
            Floors = Array.Empty<NetherFloorNode>(),
        };
        NetherCodePolicyBossFloorRow[] mapBossRows =
        [
            new(200, 3005, 5),
            new(200, 3010, 10),
            new(200, 3015, 15),
        ];
        NetherStrategyBattleMasterRow[] battles =
        [
            new(8005, 3005, 2, 11005, 500),
            new(8010, 3010, 2, 11010, 500),
            new(8015, 3015, 2, 11015, 500),
        ];
        NetherCodePolicyBattleStageRow[] stages =
        [
            new(11005, 300),
            new(11010, 360),
            new(11015, 420),
        ];

        NetherCodePolicyRouteEvidence resolved =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                snapshot,
                battles,
                stages,
                mapBossRows
            );

        Assert.True(resolved.BossDurationKnown, resolved.BossDurationUnknownReason);
        Assert.Equal(360, resolved.BossDurationSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(30)]
    public void Battle_result_excludes_nether2_out_of_progression_event_boss_918_from_stage_duration(
        int floorLevel
    )
    {
        NetherSnapshot snapshot = BaseSnapshot(NetherRunKind.Nether2) with
        {
            MapId = 2,
            FloorLevel = floorLevel,
            MasterMaxFloorLevel = 30,
            Floors = Array.Empty<NetherFloorNode>(),
        };
        NetherCodePolicyBossFloorRow[] mapBossRows =
        [
            new(2, 776, 10),
            new(2, 845, 20),
            new(2, 914, 30),
            new(2, 918, 200),
        ];
        NetherStrategyBattleMasterRow[] battles =
        [
            new(7760, 776, 2, 201, 500),
            new(8450, 845, 2, 202, 500),
            new(9140, 914, 2, 203, 500),
            new(9180, 918, 2, 206, 0),
        ];
        NetherCodePolicyBattleStageRow[] stages =
        [
            new(201, 360),
            new(202, 360),
            new(203, 360),
            new(206, 60),
        ];

        NetherCodePolicyRouteEvidence resolved =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                snapshot,
                battles,
                stages,
                mapBossRows
            );

        Assert.True(resolved.BossDurationKnown, resolved.BossDurationUnknownReason);
        Assert.Equal(360, resolved.BossDurationSeconds);
    }

    [Fact]
    public void Battle_result_fails_closed_when_candidate_boss_stages_disagree()
    {
        NetherSnapshot snapshot = BaseSnapshot(NetherRunKind.Nether2) with
        {
            FloorLevel = 0,
            Floors =
            [
                new(4005, 5, 0, NetherFloorNodeType.Boss) { NodeId = 6005, IsUnlocked = true },
                new(4010, 10, 0, NetherFloorNodeType.Boss) { NodeId = 6010, IsUnlocked = true },
            ],
        };

        NetherCodePolicyRouteEvidence resolved =
            NetherCodePolicyRouteEvidenceMapper.MapBattleResultBeforeFloorRebind(
                snapshot,
                [
                    new(9405, 4005, 2, 12005, 500),
                    new(9410, 4010, 2, 12010, 500),
                ],
                [
                    new(12005, 300),
                    new(12010, 360),
                ]
            );

        Assert.False(resolved.BossDurationKnown);
        Assert.Equal("boss-stage-duration-unavailable", resolved.BossDurationUnknownReason);
    }

    [Fact]
    public void Nether2_rush_threshold_5_is_legal_on_mixed_element_party_when_0x1c_carry_passion()
    {
        NetherStrategyPartyMember[] mixedParty =
        [
            PartyMember(1, elementType: 2, NetherCrestIdentity.Passion, NetherPartyPosition.Forward),
            PartyMember(2, elementType: 3, NetherCrestIdentity.Passion, NetherPartyPosition.Forward),
            PartyMember(3, elementType: 5, NetherCrestIdentity.Impact, NetherPartyPosition.Back),
            PartyMember(4, elementType: 6, NetherCrestIdentity.Impact, NetherPartyPosition.Assist),
        ];

        NetherCodePortfolio portfolio = new()
        {
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            Capacity = 10,
            ReloadCount = 1,
            CurrentCodes =
            [
                new NetherCodeState(120002, NetherCodeFamily.Rush, 1)
                {
                    PossessionAmount = 1,
                    MaxLevel = 3,
                    Power = 800,
                    PartyCoverageKnown = true,
                    PartyCoverage = 3,
                },
                new NetherCodeState(120003, NetherCodeFamily.Rush, 1)
                {
                    PossessionAmount = 3,
                    MaxLevel = 3,
                    Power = 500,
                    PartyCoverageKnown = true,
                    PartyCoverage = 3,
                },
            ],
        };
        NetherCodeCandidate rushUpgrade = new(120002, NetherCodeFamily.Rush, 2)
        {
            Power = 1600,
            MaxLevel = 3,
            PartyCoverageKnown = true,
            PartyCoverage = 3,
        };
        NetherCodeCandidate researchBonus = new(130025, NetherCodeFamily.Safe, 1)
        {
            MasterEffectType = NetherCodeMasterEffectType.ResearchPointBonus,
            Power = 5000,
            MaxLevel = 3,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodePolicyEvidence evidence = new()
        {
            RunKind = NetherRunKind.Nether2,
            ActiveParty = mixedParty,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [120002] = new() { IsKnown = true },
                [130025] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [120002] = NetherMechanismValue.ReachableUnquantified("test"),
                [130025] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, 0, "research-point-bonus-non-combat"),
            },
        };

        NetherCodeDecision n2Decision = new NetherCodePolicy().Decide(
            portfolio,
            [rushUpgrade, researchBonus],
            EquipmentSettings(),
            evidence
        );

        Assert.Equal(NetherCodeDecisionKind.Select, n2Decision.Kind);
        Assert.Equal(120002, n2Decision.SelectedCodeId);

        NetherCodeDecision n1Decision = new NetherCodePolicy().Decide(
            portfolio with { RunKind = NetherRunKind.Nether1 },
            [rushUpgrade, researchBonus],
            EquipmentSettings(),
            evidence with { RunKind = NetherRunKind.Nether1 }
        );

        // In Nether1, Rush >= 5 targets ALL living active members, so the Impact-crest members reject 120002.
        Assert.NotEqual(120002, n1Decision.SelectedCodeId);
    }

    [Fact]
    public void Nether2_rush_threshold_5_rejects_mismatched_fire_member_and_unknown_element()
    {
        NetherCodePortfolio portfolio = new()
        {
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            Capacity = 10,
            ReloadCount = 0,
            CurrentCodes =
            [
                new NetherCodeState(120002, NetherCodeFamily.Rush, 1)
                {
                    PossessionAmount = 4,
                    MaxLevel = 5,
                    Power = 500,
                    PartyCoverageKnown = true,
                    PartyCoverage = 1,
                },
            ],
        };
        NetherCodeCandidate rushUpgrade = new(120002, NetherCodeFamily.Rush, 2)
        {
            Power = 900,
            MaxLevel = 5,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodePolicyEvidence baseEvidence = new()
        {
            RunKind = NetherRunKind.Nether2,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [120002] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [120002] = NetherMechanismValue.ReachableUnquantified("test"),
            },
        };

        NetherCodeDecision mismatchedFire = new NetherCodePolicy().Decide(
            portfolio,
            [rushUpgrade],
            EquipmentSettings(),
            baseEvidence with
            {
                ActiveParty =
                [
                    PartyMember(1, elementType: 2, NetherCrestIdentity.Impact, NetherPartyPosition.Forward),
                    PartyMember(2, elementType: 5, NetherCrestIdentity.Impact, NetherPartyPosition.Back),
                ],
            }
        );
        Assert.Equal(NetherCodeDecisionKind.Keep, mismatchedFire.Kind);

        NetherCodeDecision zeroFireMembers = new NetherCodePolicy().Decide(
            portfolio,
            [rushUpgrade],
            EquipmentSettings(),
            baseEvidence with
            {
                ActiveParty =
                [
                    PartyMember(1, elementType: 1, NetherCrestIdentity.Impact, NetherPartyPosition.Forward),
                    PartyMember(2, elementType: 5, NetherCrestIdentity.Impact, NetherPartyPosition.Back),
                ],
            }
        );
        Assert.Equal(NetherCodeDecisionKind.Select, zeroFireMembers.Kind);
        Assert.Equal(120002, zeroFireMembers.SelectedCodeId);

        NetherCodeDecision unknownElement = new NetherCodePolicy().Decide(
            portfolio,
            [rushUpgrade],
            EquipmentSettings(),
            baseEvidence with
            {
                ActiveParty =
                [
                    PartyMember(1, elementType: 0, NetherCrestIdentity.Passion, NetherPartyPosition.Forward),
                ],
            }
        );
        Assert.Equal(NetherCodeDecisionKind.Keep, unknownElement.Kind);
    }

    [Fact]
    public void Full_domain_unity_masks_and_zero_recipient_crest_offer_120018_resolve_as_known_zero_coverage()
    {
        NetherSnapshot snapshot = BaseSnapshot(NetherRunKind.Nether2);
        NetherStrategyEvidencePackage package = new()
        {
            Identity = new NetherStrategyEvidenceIdentity(1, 1, 1, snapshot.Fingerprint),
            Server = new NetherStrategyServerEvidence
            {
                Status = snapshot.Status,
                NetherId = snapshot.NetherId,
                MapId = snapshot.MapId,
            },
            Party = NetherStrategyEvidenceComponent<NetherStrategyPartyProfile>.Known(
                new NetherStrategyPartyProfile(
                [
                    PartyMember(1, elementType: 5, NetherCrestIdentity.Impact, NetherPartyPosition.Forward),
                ])
            ),
            Research = NetherStrategyEvidenceComponent<NetherStrategyResearchEvidence>.Known(
                new NetherStrategyResearchEvidence(Array.Empty<NetherStrategyResearchFamilyState>())
            ),
            NativeMechanics = NetherStrategyEvidenceComponent<NetherStrategyNativeMechanicsEvidence>.Known(
                new NetherStrategyNativeMechanicsEvidence(Array.Empty<NetherStrategyNativeMechanic>())
            ),
        };
        NetherCodeCandidate candidate120018 = new(120018, NetherCodeFamily.Rush, 1)
        {
            Category = NetherCodeCategory.Rush,
            Power = 1200,
            PartyCoverageKnown = true,
            PartyCoverage = 0,
        };
        NetherStrategyNativeMechanic mechanic120018 = new(
            120018,
            NetherCodeMasterEffectType.NetherAbility,
            [new NetherStrategyTriggerEvidence(NetherStrategyTriggerKind.StartBattle)],
            new NetherStrategyTargetEvidence(NetherStrategyTargetKind.Friend)
            {
                ParametersKnown = true,
                IgnoreDeadUnit = true,
                ElementTypeFlags = 0x1c, // Fire/Water/Earth only -> 0 match on Dark member
                PartyPositionFlags = (NetherPartyPositionFlags)0x0e,
                UnionTypeFlags = 0x3e,
                JobGroupFlags = 0x00ff_ffff,
                JobSpeciesFlags = 0x7e,
                CharacterSizeFlags = 0x1e,
            }
        )
        {
            AbilityEffect = new NetherStrategyAbilityEffectEvidence(
                NetherStrategyAbilityEffectKind.NativeCodeEffect
            ),
            BuffStrategies =
            [
                new NetherStrategyBuffEvidence(
                    new NetherStrategyBuffType((int)NetherKnownBuffType.CrestPassion),
                    NetherStrategyBuffEffectKind.Buff,
                    NetherStrategyStatusPriorityKind.Crest,
                    NetherStrategyBuffCoexistenceKind.ExclusiveCrest
                ),
            ],
            PartyCoverageKnown = true,
            PartyCoverage = 0,
        };

        NetherRuntimeCodePolicyEvidenceResult assembled = NetherCodePolicyEvidenceAssembler.Assemble(
            package,
            snapshot,
            [candidate120018],
            [mechanic120018],
            EquipmentSettings(),
            NetherCodePolicyRouteEvidence.BattleResultBeforeFloorRebind()
        );

        Assert.True(assembled.IsSuccess, assembled.Detail);
        NetherCodeHardEligibilityEvidence hard = assembled.Evidence!.MechanicsByCodeId[120018];
        Assert.True(hard.IsKnown, hard.UnknownReason);
        Assert.Equal(NetherCodeTargetRow.None, hard.UniformCrestTargetRow);

        NetherMechanismValue value = assembled.Evidence.MechanismValuesByCodeId[120018];
        Assert.Equal(NetherCombatValueEvidenceKind.Quantified, value.Kind);
        Assert.Equal(0m, value.Quantity.Value);
        Assert.Equal("zero-party-coverage", value.Detail);
    }

    [Fact]
    public void Spare_capacity_rerolls_when_only_non_combat_candidates_are_offered_then_selects_after_reroll()
    {
        NetherCodePortfolio portfolio = new()
        {
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            Capacity = 10,
            ReloadCount = 2,
            DecisionEpoch = 0,
            CurrentCodes = Array.Empty<NetherCodeState>(),
        };
        NetherCodeCandidate researchBonus = new(130025, NetherCodeFamily.Safe, 1)
        {
            MasterEffectType = NetherCodeMasterEffectType.ResearchPointBonus,
            Power = 5000,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodePolicyEvidence evidence = new()
        {
            RunKind = NetherRunKind.Nether2,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [130025] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [130025] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, 0, "research-point-bonus-non-combat"),
            },
        };

        NetherCodeDecision firstPass = new NetherCodePolicy().Decide(
            portfolio,
            [researchBonus],
            EquipmentSettings(reloadReserve: 0),
            evidence
        );
        Assert.Equal(NetherCodeDecisionKind.Reload, firstPass.Kind);
        Assert.Equal("spare-equipment-capacity;non-combat-only-reroll", firstPass.Detail);

        NetherCodeDecision afterReroll = new NetherCodePolicy().Decide(
            portfolio with { DecisionEpoch = 1 },
            [researchBonus],
            EquipmentSettings(reloadReserve: 0),
            evidence
        );
        Assert.Equal(NetherCodeDecisionKind.Select, afterReroll.Kind);
        Assert.Equal(130025, afterReroll.SelectedCodeId);
    }

    [Fact]
    public void Spare_capacity_ranks_marginal_upgrade_above_smaller_new_card_and_ignores_max_level_noop()
    {
        NetherCodePortfolio portfolio = new()
        {
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            Capacity = 10,
            ReloadCount = 0,
            CurrentCodes =
            [
                new NetherCodeState(120002, NetherCodeFamily.Rush, 1)
                {
                    PossessionAmount = 1,
                    MaxLevel = 3,
                    Power = 800,
                    PartyCoverageKnown = true,
                    PartyCoverage = 3,
                },
                new NetherCodeState(120099, NetherCodeFamily.Rush, 3)
                {
                    PossessionAmount = 3,
                    MaxLevel = 3,
                    Power = 9000,
                    PartyCoverageKnown = true,
                    PartyCoverage = 3,
                },
            ],
        };
        NetherCodeCandidate upgrade = new(120002, NetherCodeFamily.Rush, 2)
        {
            Power = 1600, // +2400 marginal display power
            MaxLevel = 3,
            PartyCoverageKnown = true,
            PartyCoverage = 3,
        };
        NetherCodeCandidate maxLevelNoOp = new(120099, NetherCodeFamily.Rush, 3)
        {
            Power = 9000,
            MaxLevel = 3,
            PartyCoverageKnown = true,
            PartyCoverage = 3,
        };
        NetherCodeCandidate weakNew = new(120010, NetherCodeFamily.Rush, 1)
        {
            Power = 200, // +200 marginal display power
            MaxLevel = 3,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodePolicyEvidence evidence = new()
        {
            RunKind = NetherRunKind.Nether2,
            ActiveParty =
            [
                PartyMember(1, elementType: 2, NetherCrestIdentity.Passion, NetherPartyPosition.Forward),
            ],
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [120002] = new() { IsKnown = true },
                [120099] = new() { IsKnown = true },
                [120010] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [120002] = NetherMechanismValue.ReachableUnquantified("test"),
                [120099] = NetherMechanismValue.ReachableUnquantified("test"),
                [120010] = NetherMechanismValue.ReachableUnquantified("test"),
            },
        };

        NetherCodeDecision decision = new NetherCodePolicy().Decide(
            portfolio,
            [maxLevelNoOp, weakNew, upgrade],
            EquipmentSettings(),
            evidence
        );

        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(120002, decision.SelectedCodeId);
    }

    [Fact]
    public void At_capacity_subordinates_research_point_bonus_and_evicts_it_before_ordinary_combat_code()
    {
        NetherCodePortfolio portfolio = new()
        {
            IsMasterComplete = true,
            RunKind = NetherRunKind.Nether2,
            Capacity = 2,
            ReloadCount = 0,
            CurrentCodes =
            [
                new NetherCodeState(120001, NetherCodeFamily.Rush, 1)
                {
                    Power = 1000,
                    PartyCoverageKnown = true,
                    PartyCoverage = 1,
                },
                new NetherCodeState(130025, NetherCodeFamily.Rush, 1)
                {
                    MasterEffectType = NetherCodeMasterEffectType.ResearchPointBonus,
                    Power = 1000,
                    PartyCoverageKnown = true,
                    PartyCoverage = 1,
                },
            ],
        };
        NetherCodeCandidate combatUpgrade = new(120050, NetherCodeFamily.Rush, 1)
        {
            Power = 2000,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodeCandidate anotherResearchBonus = new(130026, NetherCodeFamily.Rush, 1)
        {
            MasterEffectType = NetherCodeMasterEffectType.ResearchPointBonus,
            Power = 9000,
            PartyCoverageKnown = true,
            PartyCoverage = 1,
        };
        NetherCodePolicyEvidence evidence = new()
        {
            RunKind = NetherRunKind.Nether2,
            MechanicsByCodeId = new Dictionary<long, NetherCodeHardEligibilityEvidence>
            {
                [120050] = new() { IsKnown = true },
                [130026] = new() { IsKnown = true },
            },
            MechanismValuesByCodeId = new Dictionary<long, NetherMechanismValue>
            {
                [120050] = NetherMechanismValue.ReachableUnquantified("test"),
                [130026] = NetherMechanismValue.Quantified(NetherMechanismQuantityKind.None, 0, "research-point-bonus-non-combat"),
            },
        };

        // ResearchPointBonus candidate cannot evict positive-combat owned code 120001, and combat
        // candidate evicts ResearchPointBonus 130025 ahead of 120001.
        NetherCodeDecision decision = new NetherCodePolicy().Decide(
            portfolio,
            [anotherResearchBonus, combatUpgrade],
            EquipmentSettings(),
            evidence
        );
        Assert.Equal(NetherCodeDecisionKind.Select, decision.Kind);
        Assert.Equal(120050, decision.SelectedCodeId);
        Assert.Equal(130025, decision.RemoveCodeId);

        long forcedEviction = new NetherCodePolicy().DecideForcedOverflowReplacement(
            portfolio,
            excludeCodeId: 0,
            EquipmentSettings(),
            evidence
        );
        Assert.Equal(130025, forcedEviction);
    }

    private static NetherAutoClimbSettings EquipmentSettings(int reloadReserve = 0) => new()
    {
        StrategyMode = NetherStrategyMode.Equipment,
        CodeReloadReserve = reloadReserve,
    };

    private static NetherStrategyPartyMember PartyMember(
        long id,
        int elementType,
        NetherCrestIdentity crest,
        NetherPartyPosition position
    ) => new(
        id,
        0,
        position,
        elementType,
        crest,
        1000,
        true,
        1,
        0
    );

    private static NetherSnapshot BaseSnapshot(NetherRunKind runKind) => new()
    {
        NetherId = runKind == NetherRunKind.Nether2 ? 2 : 1,
        MapId = runKind == NetherRunKind.Nether2 ? 200 : 100,
        RunKind = runKind,
        Status = NetherSessionStatus.Play,
        CodeCapacity = 10,
        Floors = Array.Empty<NetherFloorNode>(),
        Codes = Array.Empty<NetherCodeState>(),
    };
}
