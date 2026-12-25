using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherErosionPolicyTests
{
    [Theory]
    [InlineData(40, 5, 45)]
    [InlineData(40, 0, 40)]
    [InlineData(40, 10, 50)]
    public void Battle_projection_uses_effective_dynamic_delta(int current, int delta, int expected)
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectBattle(
            current,
            delta,
            [],
            softLimit: 90,
            isMandatoryBoss: false
        );

        Assert.True(projection.IsAllowed);
        Assert.Equal(expected, projection.ProjectedErosion);
    }

    [Fact]
    public void Optional_action_reaching_soft_limit_90_is_rejected()
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectBattle(85, 5, [], 90, false);

        Assert.False(projection.IsAllowed);
        Assert.Equal(NetherPauseReason.UnsafeErosion, projection.PauseReason);
        Assert.Equal(90, projection.ProjectedErosion);
    }

    [Fact]
    public void Mandatory_boss_below_hard_limit_is_allowed_at_soft_limit()
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectBattle(86, 5, [], 90, true);

        Assert.True(projection.IsAllowed);
        Assert.Equal(91, projection.ProjectedErosion);
    }

    [Fact]
    public void Any_projection_reaching_100_is_rejected()
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectBattle(95, 5, [], 90, true);

        Assert.False(projection.IsAllowed);
        Assert.Equal(NetherPauseReason.UnsafeErosion, projection.PauseReason);
        Assert.Equal(100, projection.ProjectedErosion);
    }

    [Fact]
    public void Three_event_effects_are_aggregated_before_limit_check()
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectEffects(
            80,
            [
                new NetherEffect(NetherEffectKind.Erosion, 5),
                new NetherEffect(NetherEffectKind.ErosionHeal, 2),
                new NetherEffect(NetherEffectKind.Erosion, 6),
            ],
            softLimit: 90,
            isMandatoryBoss: false
        );

        Assert.True(projection.IsAllowed);
        Assert.Equal(89, projection.ProjectedErosion);
    }

    [Fact]
    public void Reduction_at_zero_clamps_to_the_native_erosion_floor()
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectBattle(
            currentErosion: 0,
            baseDelta: 0,
            modifiers:
            [
                new NetherErosionModifier(
                    NetherErosionOperation.Addition,
                    amount: 5,
                    isIncrease: false
                ),
            ],
            softLimit: 90,
            isMandatoryBoss: false
        );

        Assert.True(projection.IsAllowed);
        Assert.Equal(0, projection.ProjectedErosion);
        Assert.Equal(NetherPauseReason.None, projection.PauseReason);
    }

    [Fact]
    public void Unknown_rate_or_addition_effect_pauses()
    {
        NetherErosionProjection projection = new NetherErosionPolicy().ProjectBattle(
            40,
            5,
            [new NetherErosionModifier(NetherErosionOperation.Rate, 100, isIncrease: true, known: false, orderKnown: false)],
            90,
            false
        );

        Assert.False(projection.IsAllowed);
        Assert.Equal(NetherPauseReason.UnknownEffect, projection.PauseReason);
    }

    [Fact]
    public void Unchanged_code_fingerprint_with_wrong_observed_delta_reports_drift()
    {
        NetherErosionObservation observation = new NetherErosionPolicy().CompareObserved(50, 48, "code-a", "code-a");

        Assert.True(observation.IsDrift);
        Assert.Equal(NetherPauseReason.ErosionDrift, observation.PauseReason);
    }

    [Fact]
    public void Changed_code_fingerprint_requires_rebaseline_instead_of_drift_claim()
    {
        NetherErosionObservation observation = new NetherErosionPolicy().CompareObserved(50, 48, "code-a", "code-b");

        Assert.False(observation.IsDrift);
        Assert.True(observation.RequiresRebaseline);
        Assert.Equal(NetherPauseReason.None, observation.PauseReason);
    }

    [Fact]
    public void Nether2_and_nether1_zero_erosion_event_options_apply_active_erosion_modifiers_and_validate_unknown_modifiers()
    {
        var policy = new NetherErosionPolicy();
        NetherErosionModifier[] down1 = [new NetherErosionModifier(NetherErosionOperation.Addition, 1, isIncrease: false)];
        NetherErosionModifier[] down5 = [new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: false)];
        NetherErosionModifier[] up5 = [new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: true)];
        NetherEffect[] liveF26DamageItemOption =
        [
            new NetherEffect(NetherEffectKind.Damage, 100),
            new NetherEffect(NetherEffectKind.Item, 1) { ContentId = 1 },
        ];
        NetherEffect[] keyOption =
        [
            new NetherEffect(NetherEffectKind.TreasureKeyUsed, 1),
            new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1) { ContentId = 11 },
        ];
        NetherEffect[] hpOption =
        [
            new NetherEffect(NetherEffectKind.Damage, 800),
            new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1) { ContentId = 11 },
        ];
        NetherEffect[] restOption = [new NetherEffect(NetherEffectKind.Heal, 300)];
        NetherEffect[] erosionOption =
        [
            new NetherEffect(NetherEffectKind.Erosion, 90),
            new NetherEffect(NetherEffectKind.OpaqueLotteryReward, 1) { ContentId = 11 },
        ];

        // Live Nether2 Floor 26 proof: Event 655 Part 21001 (Damage 100 + Item 1, zero direct erosion)
        // with 130024 Lv1 (-1) moved 19 -> 18 on /nether/floor/event/update.
        NetherErosionProjection n2LiveF26 = policy.ProjectEffects(19, liveF26DamageItemOption, down1, 99, false, NetherRunKind.Nether2, 19);
        Assert.True(n2LiveF26.IsAllowed);
        Assert.Equal(18, n2LiveF26.ProjectedErosion);

        // Nether2: /nether/floor/event/update applies active erosion modifiers (130024/140024) uniformly
        // to zero-erosion options (Treasure Key/HP, Recovery Rest, neutral Events) just like Nether1.
        Assert.Equal(35, policy.ProjectEffects(40, keyOption, down5, 99, false, NetherRunKind.Nether2, 40).ProjectedErosion);
        Assert.Equal(45, policy.ProjectEffects(40, keyOption, up5, 99, false, NetherRunKind.Nether2, 40).ProjectedErosion);
        Assert.Equal(35, policy.ProjectEffects(40, hpOption, down5, 99, false, NetherRunKind.Nether2, 40).ProjectedErosion);
        Assert.Equal(45, policy.ProjectEffects(40, hpOption, up5, 99, false, NetherRunKind.Nether2, 40).ProjectedErosion);
        Assert.Equal(45, policy.ProjectEffects(40, restOption, up5, 99, false, NetherRunKind.Nether2, 40).ProjectedErosion);
        Assert.Equal(0, policy.ProjectEffects(2, keyOption, down5, 99, false, NetherRunKind.Nether2, 2).ProjectedErosion);

        // Nether2: direct erosion options still apply modifiers normally.
        Assert.Equal(85, policy.ProjectEffects(0, erosionOption, down5, 99, false, NetherRunKind.Nether2, 0).ProjectedErosion);
        Assert.Equal(95, policy.ProjectEffects(0, erosionOption, up5, 99, false, NetherRunKind.Nether2, 0).ProjectedErosion);

        // Nether2: unknown modifier metadata still fails closed even on zero-erosion options.
        NetherErosionProjection unknownMod = policy.ProjectEffects(
            40,
            keyOption,
            [new NetherErosionModifier(NetherErosionOperation.Addition, 5, isIncrease: false, known: false, orderKnown: false)],
            99,
            false,
            NetherRunKind.Nether2,
            40
        );
        Assert.False(unknownMod.IsAllowed);
        Assert.Equal(NetherPauseReason.UnknownEffect, unknownMod.PauseReason);

        // Nether1: preserves proven live Recovery Heal(300) + 30000 (-5) behavior (20 -> 15).
        NetherErosionProjection n1Rest = policy.ProjectEffects(20, restOption, down5, 90, false, NetherRunKind.Nether1, 20);
        Assert.True(n1Rest.IsAllowed);
        Assert.Equal(15, n1Rest.ProjectedErosion);
    }
}
