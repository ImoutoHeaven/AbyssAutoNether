#nullable enable

using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherBattleRouteProjectionBuilderTests
{
    [Theory]
    [InlineData(0, 40)]
    [InlineData(5, 45)]
    [InlineData(10, 50)]
    public void BattleProjection_UsesProvidedEffectiveBaseRangeForZeroFiveAndTen(
        int maximumErosion,
        int expectedMaximum
    )
    {
        NetherBattleRouteProjection projection = Build(
            floorMinimum: 0,
            floorMaximum: maximumErosion
        );

        Assert.True(projection.IsSafe);
        Assert.Equal(40, projection.ProjectedMinimumErosion);
        Assert.Equal(expectedMaximum, projection.ProjectedMaximumErosion);
        Assert.NotNull(projection.EvaluatorInput);
        Assert.Equal(NetherFloorSafetyKind.Optional, projection.EvaluatorInput!.Value.Kind);
    }

    [Fact]
    public void KnownErosionCodeEffects_AreAppliedByPolicyBeforeEvaluatorGate()
    {
        NetherBattleRouteProjection projection = Build(
            floorMinimum: 5,
            floorMaximum: 10,
            effects:
            [
                new NetherCodeEffect(60001, NetherCodeEffectKind.ErosionAdditionUp, 2),
                new NetherCodeEffect(80001, NetherCodeEffectKind.ErosionRateUp, 100),
            ]
        );

        Assert.True(projection.IsSafe);
        Assert.Equal(47, projection.ProjectedMinimumErosion);
        Assert.Equal(53, projection.ProjectedMaximumErosion);
        Assert.Equal(NetherPauseReason.None, projection.PauseReason);
    }

    [Fact]
    public void UnknownMasterOrCodeEffect_IsFailClosedWithoutEvaluatorInput()
    {
        NetherBattleRouteProjection unknownMaster = Build(floorMinimum: null, floorMaximum: null);
        NetherBattleRouteProjection unknownCode = Build(
            effects: [new NetherCodeEffect(70001, NetherCodeEffectKind.Unknown, 0) { IsKnown = false }]
        );

        Assert.False(unknownMaster.IsSafe);
        Assert.Null(unknownMaster.EvaluatorInput);
        Assert.Equal(NetherPauseReason.UnknownMasterData, unknownMaster.PauseReason);
        Assert.False(unknownCode.IsSafe);
        Assert.Null(unknownCode.EvaluatorInput);
        Assert.Equal(NetherPauseReason.UnknownEffect, unknownCode.PauseReason);
    }

    [Fact]
    public void OptionalBattle_HpBelowConfiguredFloorIsRejected()
    {
        NetherBattleRouteProjection projection = Build(activeHp: new[] { 299 });

        Assert.False(projection.IsSafe);
        Assert.Equal(NetherPauseReason.UnsafeHp, projection.PauseReason);
    }

    [Fact]
    public void OptionalBattle_ProjectingEightyNineToNinetyIsRejectedAtSoftLimit()
    {
        NetherBattleRouteProjection projection = Build(
            currentErosion: 89,
            floorMinimum: 1,
            floorMaximum: 1
        );

        Assert.False(projection.IsSafe);
        Assert.Equal(90, projection.ProjectedMaximumErosion);
        Assert.Equal(NetherPauseReason.UnsafeErosion, projection.PauseReason);
    }

    [Fact]
    public void NecessaryBoss_ProjectingNinetyNineToOneHundredIsRejectedAtHardLimit()
    {
        NetherBattleRouteProjection projection = Build(
            floorKind: NetherFloorNodeType.Boss,
            currentErosion: 99,
            floorMinimum: 1,
            floorMaximum: 1
        );

        Assert.False(projection.IsSafe);
        Assert.Equal(100, projection.ProjectedMaximumErosion);
        Assert.Equal(NetherPauseReason.UnsafeErosion, projection.PauseReason);
    }

    [Fact]
    public void ProjectionIdentity_BindsFloorBoundsAndExactCodeHash()
    {
        NetherBattleRouteProjection projection = Build(
            floorId: 88,
            floorMinimum: 5,
            floorMaximum: 10,
            codeHash: "codes:30024:6:2"
        );

        Assert.True(projection.IsSafe);
        Assert.Equal("route-battle:88:1:40:5:10:codes:30024:6:2", projection.ProjectionIdentity);
    }

    [Fact]
    public void BuildEventBattle_Nether1_SafeNormalBattle_ProjectsPlusFiveAndPayloadIdentity()
    {
        var battle = new NetherEventBattleEvidence(312, 9101, 1, 100, NetherEventBattleTier.NormalBattle)
        {
            MapFloorMasterId = 793,
        };
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:n1",
            ErosionEffects = System.Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = System.Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 300,
        };

        NetherBattleRouteProjection projection = new NetherBattleRouteProjectionBuilder().BuildEventBattle(
            floorId: 793,
            battle: battle,
            preBattleErosion: 40,
            alternatePreBattleErosion: null,
            postEventActiveHpPermille: new[] { 500 },
            activeCodeErosion: activeCodeErosion,
            settings: settings,
            runKind: NetherRunKind.Nether1
        );

        Assert.True(projection.IsSafe);
        Assert.Equal(45, projection.ProjectedMinimumErosion);
        Assert.Equal(45, projection.ProjectedMaximumErosion);
        Assert.True(NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
            mapId: 1,
            floorId: 793,
            projection: projection,
            battle: battle,
            codeHash: "codes:n1",
            out NetherBattleProjectionPayload? payload,
            out string error
        ));
        Assert.Equal(string.Empty, error);
        Assert.NotNull(payload);
        Assert.Equal(NetherSessionStatus.Play, payload!.ExpectedSettlementStatus);
        Assert.Equal(projection.ProjectionIdentity, payload.ProjectionIdentity);
        Assert.Equal(projection.EvaluatorInput!.Value.CurrentErosion, payload.PreBattleErosion);
        Assert.Equal(battle, payload.EventBattleEvidence);
    }

    [Fact]
    public void TryCreateEventBattlePayload_ReusesProjectionIdentityAndEvaluatorErosion_WhenAlternateDiffers()
    {
        var battle = new NetherEventBattleEvidence(312, 174, 3, 1000, NetherEventBattleTier.MiniBoss)
        {
            MapFloorMasterId = 793,
        };
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:n2",
            ErosionEffects = System.Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = System.Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 300,
        };

        NetherBattleRouteProjection projection = new NetherBattleRouteProjectionBuilder().BuildEventBattle(
            floorId: 793,
            battle: battle,
            preBattleErosion: 35,
            alternatePreBattleErosion: 42,
            postEventActiveHpPermille: new[] { 500 },
            activeCodeErosion: activeCodeErosion,
            settings: settings,
            runKind: NetherRunKind.Nether2,
            difficultyErosionBonus: 5
        );

        Assert.True(projection.IsSafe);
        Assert.True(NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
            mapId: 1,
            floorId: 793,
            projection: projection,
            battle: battle,
            codeHash: "codes:n2",
            out NetherBattleProjectionPayload? payload,
            out string error
        ));
        Assert.Equal(string.Empty, error);
        Assert.NotNull(payload);
        Assert.Equal(projection.ProjectionIdentity, payload!.ProjectionIdentity);
        Assert.Equal(projection.EvaluatorInput!.Value.CurrentErosion, payload.PreBattleErosion);
        Assert.Equal(42, payload.PreBattleErosion);
        Assert.Equal(battle, payload.EventBattleEvidence);
    }

    [Fact]
    public void TryCreateEventBattlePayload_FailsClosed_OnUnsafeProjectionUnknownBattleOrEmptyCodeHash()
    {
        var battle = new NetherEventBattleEvidence(312, 174, 3, 1000, NetherEventBattleTier.MiniBoss)
        {
            MapFloorMasterId = 793,
        };
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = string.Empty,
            ErosionEffects = System.Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = System.Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 300,
        };

        NetherBattleRouteProjection emptyCodeProj = new NetherBattleRouteProjectionBuilder().BuildEventBattle(
            floorId: 793,
            battle: battle,
            preBattleErosion: 35,
            alternatePreBattleErosion: null,
            postEventActiveHpPermille: new[] { 500 },
            activeCodeErosion: activeCodeErosion,
            settings: settings,
            runKind: NetherRunKind.Nether1
        );
        Assert.False(emptyCodeProj.IsSafe);
        Assert.Equal(NetherPauseReason.UnknownEffect, emptyCodeProj.PauseReason);
        Assert.Equal("event-battle-code-erosion-unknown", emptyCodeProj.Detail);
        Assert.False(NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
            1, 793, emptyCodeProj, battle, "codes:n1", out NetherBattleProjectionPayload? p1, out _
        ));
        Assert.Null(p1);

        var validCodeErosion = activeCodeErosion with { CodeHash = "codes:n1" };
        NetherBattleRouteProjection safeProj = new NetherBattleRouteProjectionBuilder().BuildEventBattle(
            floorId: 793,
            battle: battle,
            preBattleErosion: 35,
            alternatePreBattleErosion: null,
            postEventActiveHpPermille: new[] { 500 },
            activeCodeErosion: validCodeErosion,
            settings: settings,
            runKind: NetherRunKind.Nether1
        );
        Assert.True(safeProj.IsSafe);
        Assert.False(NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
            1, 793, safeProj, NetherEventBattleEvidence.Unknown(0, "missing"), "codes:n1", out NetherBattleProjectionPayload? p2, out _
        ));
        Assert.Null(p2);
        Assert.False(NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
            1, 793, safeProj, battle, string.Empty, out NetherBattleProjectionPayload? p3, out _
        ));
        Assert.Null(p3);
        Assert.False(NetherBattleRouteProjectionBuilder.TryCreateEventBattlePayload(
            1, 793, safeProj with { ProjectionIdentity = string.Empty }, battle, "codes:n1", out NetherBattleProjectionPayload? p4, out _
        ));
        Assert.Null(p4);
    }

    [Fact]
    public void BuildEventBattle_Nether2_DifficultyBonus_UsesConservativeRange()
    {
        var battle = new NetherEventBattleEvidence(410, 9202, 3, 100, NetherEventBattleTier.MiniBoss)
        {
            MapFloorMasterId = 810,
        };
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:n2",
            ErosionEffects = System.Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = System.Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            Nether2MaxErosionLimit = 200,
            MinimumCharacterHpPermille = 300,
        };

        NetherBattleRouteProjection projection = new NetherBattleRouteProjectionBuilder().BuildEventBattle(
            floorId: 810,
            battle: battle,
            preBattleErosion: 50,
            alternatePreBattleErosion: 55,
            postEventActiveHpPermille: new[] { 600 },
            activeCodeErosion: activeCodeErosion,
            settings: settings,
            runKind: NetherRunKind.Nether2,
            difficultyErosionBonus: 7
        );

        Assert.True(projection.IsSafe);
        Assert.Equal(55, projection.ProjectedMinimumErosion);
        Assert.Equal(67, projection.ProjectedMaximumErosion);
    }

    [Fact]
    public void BuildEventBattle_UnsafeHpOrErosion_ReturnsPauseReason()
    {
        var battle = new NetherEventBattleEvidence(312, 9101, 1, 100, NetherEventBattleTier.NormalBattle)
        {
            MapFloorMasterId = 793,
        };
        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:n1",
            ErosionEffects = System.Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = System.Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 400,
        };
        var builder = new NetherBattleRouteProjectionBuilder();

        NetherBattleRouteProjection lowHp = builder.BuildEventBattle(
            793, battle, 40, null, new[] { 350 }, activeCodeErosion, settings, NetherRunKind.Nether1
        );
        Assert.False(lowHp.IsSafe);
        Assert.Equal(NetherPauseReason.UnsafeHp, lowHp.PauseReason);

        NetherBattleRouteProjection highErosion = builder.BuildEventBattle(
            793, battle, 86, null, new[] { 600 }, activeCodeErosion, settings, NetherRunKind.Nether1
        );
        Assert.False(highErosion.IsSafe);
        Assert.Equal(NetherPauseReason.UnsafeErosion, highErosion.PauseReason);
    }

    [Fact]
    public void BuildEventBattle_FailsClosed_WhenMapFloorMasterIdIsZero()
    {
        var battle = new NetherEventBattleEvidence(312, 9101, 1, 100, NetherEventBattleTier.NormalBattle);
        Assert.False(battle.IsKnown);

        var activeCodeErosion = new NetherActiveCodeErosionProjection
        {
            ErosionProjectionKnown = true,
            CodeHash = "codes:n1",
            ErosionEffects = System.Array.Empty<NetherCodeEffect>(),
            OptionalCategoryErosionEffects = System.Array.Empty<NetherCodeEffect>(),
        };
        var settings = new NetherAutoClimbSettings
        {
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 400,
        };
        var builder = new NetherBattleRouteProjectionBuilder();

        NetherBattleRouteProjection result = builder.BuildEventBattle(
            793, battle, 40, null, new[] { 600 }, activeCodeErosion, settings, NetherRunKind.Nether1
        );
        Assert.False(result.IsSafe);
        Assert.Equal(NetherPauseReason.UnknownMasterData, result.PauseReason);
        Assert.Equal("unknown-event-battle-evidence", result.Detail);
    }

    private static NetherBattleRouteProjection Build(
        long floorId = 20,
        NetherFloorNodeType floorKind = NetherFloorNodeType.Battle,
        int currentErosion = 40,
        int? floorMinimum = 0,
        int? floorMaximum = 0,
        int[]? activeHp = null,
        NetherCodeEffect[]? effects = null,
        string codeHash = "codes:none"
    ) => new NetherBattleRouteProjectionBuilder().Build(new NetherBattleRouteProjectionInput(
        FloorId: floorId,
        FloorKind: floorKind,
        MinimumErosionPoint: floorMinimum,
        MaximumErosionPoint: floorMaximum,
        CurrentErosion: currentErosion,
        ActiveHpPermille: activeHp ?? new[] { 500 },
        ActiveCodeEffects: effects ?? System.Array.Empty<NetherCodeEffect>(),
        CodeHash: codeHash,
        Settings: new NetherAutoClimbSettings
        {
            SoftErosionLimit = 90,
            MinimumCharacterHpPermille = 300,
        },
        HardErosionLimit: 100
    ));
}
