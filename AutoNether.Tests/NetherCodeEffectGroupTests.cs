using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public class NetherCodeEffectGroupTests
{
    private readonly NetherActiveCodeErosionProjectionMapper _mapper = new();

    private static NetherCodeCategoryErosionMasterInput DummySkill(long netherId = 1) =>
        new(SkillId: 9001, NetherId: netherId, Counter: 10, Category: 1, EffectType: 1, EffectParameter1: 100, EffectParameter2: 1, EffectParameter3: 0);

    [Fact]
    public void Erosion_mapper_expands_single_level_group_and_sums_child_erosion_effects()
    {
        var possessions = new[] { new NetherPossessionCodeErosionInput(50001, 1) };
        var masters = new[]
        {
            new NetherCodeErosionMasterInput(50001, (int)NetherCodeMasterEffectType.Group, 700, 0, 0)
            {
                NetherId = 1,
                Category = (int)NetherCodeCategory.Safe,
            },
        };
        var groupRows = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.NetherAbility, 1001, 1, 0, Power: 25),
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ErosionAdditionDown, 3, 0, 0),
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ErosionAdditionUp, 1, 0, 0),
        };

        NetherActiveCodeErosionProjection projection = _mapper.Map(
            possessions,
            masters,
            new[] { DummySkill() },
            activeNetherId: 1,
            levelEffects: null,
            effectGroupRows: groupRows
        );

        Assert.True(projection.ErosionProjectionKnown, projection.Detail);
        Assert.Equal(2, projection.ErosionEffects.Count);
        Assert.Contains(projection.ErosionEffects, e => e.EffectKind == NetherCodeEffectKind.ErosionAdditionDown && e.Amount == 3);
        Assert.Contains(projection.ErosionEffects, e => e.EffectKind == NetherCodeEffectKind.ErosionAdditionUp && e.Amount == 1);
    }

    [Fact]
    public void Code_hash_changes_when_expanded_group_rows_change_for_same_group_id()
    {
        var possessions = new[] { new NetherPossessionCodeErosionInput(50001, 1) };
        var masters = new[]
        {
            new NetherCodeErosionMasterInput(50001, (int)NetherCodeMasterEffectType.Group, 700, 0, 0)
            {
                NetherId = 1,
                Category = (int)NetherCodeCategory.Risk,
            },
        };
        var groupA = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ErosionAdditionUp, 2, 0, 0),
        };
        var groupB = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ErosionAdditionUp, 5, 0, 0),
        };

        NetherActiveCodeErosionProjection projA = _mapper.Map(possessions, masters, new[] { DummySkill() }, 1, null, groupA);
        NetherActiveCodeErosionProjection projB = _mapper.Map(possessions, masters, new[] { DummySkill() }, 1, null, groupB);

        Assert.True(projA.ErosionProjectionKnown);
        Assert.True(projB.ErosionProjectionKnown);
        Assert.NotEqual(projA.CodeHash, projB.CodeHash);
        Assert.Contains(":g[", projA.CodeHash);
    }

    [Fact]
    public void Erosion_mapper_fails_closed_when_group_rows_are_missing_empty_or_nested()
    {
        var possessions = new[] { new NetherPossessionCodeErosionInput(50001, 1) };
        var masters = new[]
        {
            new NetherCodeErosionMasterInput(50001, (int)NetherCodeMasterEffectType.Group, 700, 0, 0)
            {
                NetherId = 1,
                Category = (int)NetherCodeCategory.Safe,
            },
        };

        NetherActiveCodeErosionProjection missingCache = _mapper.Map(possessions, masters, new[] { DummySkill() }, 1, null, null);
        Assert.False(missingCache.ErosionProjectionKnown);
        Assert.Equal("missing-or-invalid-nether-code-effect-group", missingCache.Detail);

        NetherActiveCodeErosionProjection emptyGroup = _mapper.Map(
            possessions,
            masters,
            new[] { DummySkill() },
            1,
            null,
            new[] { new NetherCodeEffectGroupMasterInput(999, (int)NetherCodeMasterEffectType.ErosionAdditionDown, 1, 0, 0) }
        );
        Assert.False(emptyGroup.ErosionProjectionKnown);
        Assert.Equal("missing-or-invalid-nether-code-effect-group", emptyGroup.Detail);

        NetherActiveCodeErosionProjection nestedGroup = _mapper.Map(
            possessions,
            masters,
            new[] { DummySkill() },
            1,
            null,
            new[] { new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.Group, 701, 0, 0) }
        );
        Assert.False(nestedGroup.ErosionProjectionKnown);
        Assert.Equal("missing-or-invalid-nether-code-effect-group", nestedGroup.Detail);
    }

    [Fact]
    public void Single_ability_group_expansion_succeeds_only_for_exact_one_ability_child()
    {
        var exactOne = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.NetherAbility, 1234, 2, 0, Power: 42),
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ErosionAdditionDown, 2, 0, 0),
        };
        Assert.True(NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(700, exactOne, out NetherCodeEffectGroupMasterInput child, out string okError));
        Assert.Equal(string.Empty, okError);
        Assert.Equal((int)NetherCodeMasterEffectType.NetherAbility, child.EffectType);
        Assert.Equal(1234, child.Parameter1);
        Assert.Equal(2, child.Parameter2);
        Assert.Equal(42, child.Power);

        var zeroAbilities = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ErosionAdditionDown, 2, 0, 0),
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.ResearchPointBonus, 10, 0, 0),
        };
        Assert.False(NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(700, zeroAbilities, out _, out string zeroError));
        Assert.Equal("non-ability-code-group", zeroError);

        var twoAbilities = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.NetherAbility, 1234, 1, 0),
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.CommonAbility, 5678, 1, 0),
        };
        Assert.False(NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(700, twoAbilities, out _, out string twoError));
        Assert.Equal("composite-multi-ability-code-group", twoError);

        Assert.False(NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(700, null, out _, out string missingError));
        Assert.Equal("missing-or-invalid-nether-code-effect-group", missingError);

        Assert.False(NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(999, exactOne, out _, out string emptyError));
        Assert.Equal("missing-or-invalid-nether-code-effect-group", emptyError);

        var nested = new[]
        {
            new NetherCodeEffectGroupMasterInput(700, (int)NetherCodeMasterEffectType.Group, 701, 0, 0),
        };
        Assert.False(NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(700, nested, out _, out string nestedError));
        Assert.Equal("nested-nether-code-effect-group", nestedError);
    }
}
