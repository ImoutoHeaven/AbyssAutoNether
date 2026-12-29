#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AutoNether.Services;

internal sealed class NetherActiveCodeErosionProjectionMapper
{
    public NetherActiveCodeErosionProjection Map(
        IReadOnlyList<NetherPossessionCodeErosionInput>? possessions,
        IReadOnlyList<NetherCodeErosionMasterInput>? masters
    ) => MapCore(possessions, masters, null, 0, null, null, includeCategorySkills: false);

    public NetherActiveCodeErosionProjection Map(
        IReadOnlyList<NetherPossessionCodeErosionInput>? possessions,
        IReadOnlyList<NetherCodeErosionMasterInput>? masters,
        IReadOnlyList<NetherCodeCategoryErosionMasterInput>? categorySkills,
        long activeNetherId
    ) => MapCore(possessions, masters, categorySkills, activeNetherId, null, null, includeCategorySkills: true);

    public NetherActiveCodeErosionProjection Map(
        IReadOnlyList<NetherPossessionCodeErosionInput>? possessions,
        IReadOnlyList<NetherCodeErosionMasterInput>? masters,
        IReadOnlyList<NetherCodeCategoryErosionMasterInput>? categorySkills,
        long activeNetherId,
        IReadOnlyList<NetherCodeLevelEffectErosionMasterInput>? levelEffects,
        IReadOnlyList<NetherCodeEffectGroupMasterInput>? effectGroupRows = null
    ) => MapCore(
        possessions,
        masters,
        categorySkills,
        activeNetherId,
        levelEffects,
        effectGroupRows,
        includeCategorySkills: true
    );

    private static NetherActiveCodeErosionProjection MapCore(
        IReadOnlyList<NetherPossessionCodeErosionInput>? possessions,
        IReadOnlyList<NetherCodeErosionMasterInput>? masters,
        IReadOnlyList<NetherCodeCategoryErosionMasterInput>? categorySkills,
        long activeNetherId,
        IReadOnlyList<NetherCodeLevelEffectErosionMasterInput>? levelEffects,
        IReadOnlyList<NetherCodeEffectGroupMasterInput>? effectGroupRows,
        bool includeCategorySkills
    )
    {
        if (possessions == null)
            return Unknown("missing-possession-nether-codes");
        if (possessions.Count == 0)
            return Known(
                Array.Empty<NetherActiveCodeErosionEntry>(),
                Array.Empty<NetherCodeEffect>(),
                Array.Empty<NetherActiveCodeCategoryErosionEntry>()
            );
        if (masters == null)
            return Unknown("missing-m-nether-codes");
        if (includeCategorySkills && activeNetherId <= 0)
            return Unknown("invalid-active-nether-id");
        if (includeCategorySkills && categorySkills == null)
            return Unknown("missing-m-nether-code-category-skills");

        var possessionById = new Dictionary<long, NetherPossessionCodeErosionInput>();
        foreach (NetherPossessionCodeErosionInput possession in possessions)
        {
            if (!possession.HasRequiredFields || possession.CodeId <= 0 || possession.Amount < 0)
                return Unknown("invalid-possession-nether-code");
            if (!possessionById.TryAdd(possession.CodeId, possession))
                return Unknown("duplicate-possession-nether-code:" + possession.CodeId);
        }

        var mastersByActiveCodeId = new Dictionary<long, List<NetherCodeErosionMasterInput>>();
        foreach (NetherCodeErosionMasterInput master in masters)
        {
            if (includeCategorySkills && master.NetherId != activeNetherId)
                continue;
            if (!possessionById.ContainsKey(master.CodeId))
                continue;
            if (!mastersByActiveCodeId.TryGetValue(master.CodeId, out List<NetherCodeErosionMasterInput>? matches))
            {
                matches = new List<NetherCodeErosionMasterInput>();
                mastersByActiveCodeId.Add(master.CodeId, matches);
            }
            matches.Add(master);
        }

        var levelEffectsByKey = new Dictionary<(long CodeId, int Level), List<NetherCodeLevelEffectErosionMasterInput>>();
        if (levelEffects != null)
        {
            foreach (NetherCodeLevelEffectErosionMasterInput levelEffect in levelEffects)
            {
                if (!levelEffect.HasRequiredFields || levelEffect.CodeId <= 0 || levelEffect.Level < 1)
                    return Unknown("invalid-m-nether-code-level-effect:" + levelEffect.CodeId);
                var key = (levelEffect.CodeId, levelEffect.Level);
                if (!levelEffectsByKey.TryGetValue(key, out List<NetherCodeLevelEffectErosionMasterInput>? list))
                {
                    list = new List<NetherCodeLevelEffectErosionMasterInput>();
                    levelEffectsByKey.Add(key, list);
                }
                list.Add(levelEffect);
            }
        }

        Dictionary<long, List<NetherCodeEffectGroupMasterInput>>? groupRowsByGroupId = null;
        if (effectGroupRows != null)
        {
            groupRowsByGroupId = new Dictionary<long, List<NetherCodeEffectGroupMasterInput>>();
            foreach (NetherCodeEffectGroupMasterInput groupRow in effectGroupRows)
            {
                if (!groupRow.HasRequiredFields || groupRow.GroupId <= 0)
                    return Unknown("missing-or-invalid-nether-code-effect-group");
                if (!groupRowsByGroupId.TryGetValue(groupRow.GroupId, out List<NetherCodeEffectGroupMasterInput>? list))
                {
                    list = new List<NetherCodeEffectGroupMasterInput>();
                    groupRowsByGroupId.Add(groupRow.GroupId, list);
                }
                list.Add(groupRow);
            }
        }

        var entries = new List<NetherActiveCodeErosionEntry>(possessionById.Count);
        var effects = new List<NetherCodeEffect>();
        Dictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>? expandedCodeGroups = null;
        foreach (NetherPossessionCodeErosionInput possession in possessionById.Values.OrderBy(code => code.CodeId))
        {
            if (!mastersByActiveCodeId.TryGetValue(possession.CodeId, out List<NetherCodeErosionMasterInput>? matches)
                || matches.Count == 0)
            {
                return Unknown("missing-m-nether-code:" + possession.CodeId);
            }
            if (matches.Count != 1)
                return Unknown("duplicate-m-nether-code:" + possession.CodeId);

            NetherCodeErosionMasterInput master = matches[0];
            if (!master.HasRequiredFields || master.CodeId != possession.CodeId)
                return Unknown("invalid-m-nether-code:" + possession.CodeId);
            if (includeCategorySkills
                && (master.NetherId != activeNetherId
                    || !Enum.IsDefined(typeof(NetherCodeCategory), master.Category)
                    || master.Category == (int)NetherCodeCategory.Unknown))
                return Unknown("invalid-m-nether-code-category:" + possession.CodeId);

            int effectType = master.EffectType;
            long parameter1 = master.EffectParameter1;
            long parameter2 = master.EffectParameter2;
            long parameter3 = master.EffectParameter3;
            int level = (int)Math.Clamp(possession.Amount, 1L, int.MaxValue);
            if (levelEffectsByKey.TryGetValue((possession.CodeId, level), out List<NetherCodeLevelEffectErosionMasterInput>? levelMatches))
            {
                if (levelMatches.Count != 1)
                    return Unknown("duplicate-m-nether-code-level-effect:" + possession.CodeId + ":lv=" + level);
                effectType = levelMatches[0].EffectType;
                parameter1 = levelMatches[0].EffectParameter1;
                parameter2 = levelMatches[0].EffectParameter2;
                parameter3 = levelMatches[0].EffectParameter3;
            }

            entries.Add(new NetherActiveCodeErosionEntry(
                possession.CodeId,
                possession.Amount,
                effectType,
                parameter1,
                parameter2,
                parameter3
            )
            {
                NetherId = master.NetherId,
                Category = master.Category,
            });

            switch (effectType)
            {
                // Confirmed ordinary/party ability effects and ResearchPointBonus (12) retain
                // every raw value in the entry/hash, but are not erosion effects.
                case 1:
                case 2:
                case 12:
                    break;
                case 6:
                case 7:
                case 8:
                case 9:
                    if (!TryMapErosionEffect(
                            master.CodeId,
                            effectType,
                            parameter1,
                            parameter2,
                            parameter3,
                            out NetherCodeEffect effect,
                            out string error
                        ))
                        return Unknown(error + ":" + possession.CodeId);
                    effects.Add(effect);
                    break;
                case (int)NetherCodeMasterEffectType.Group:
                    if (!TryExpandGroupRows(
                            parameter1,
                            groupRowsByGroupId,
                            out IReadOnlyList<NetherCodeEffectGroupMasterInput> expandedRows,
                            out string groupError
                        ))
                        return Unknown(groupError);
                    expandedCodeGroups ??= new Dictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>();
                    expandedCodeGroups[possession.CodeId] = expandedRows;
                    foreach (NetherCodeEffectGroupMasterInput child in expandedRows)
                    {
                        switch (child.EffectType)
                        {
                            case 1:
                            case 2:
                            case 12:
                                break;
                            case 6:
                            case 7:
                            case 8:
                            case 9:
                                if (!TryMapErosionEffect(
                                        master.CodeId,
                                        child.EffectType,
                                        child.Parameter1,
                                        child.Parameter2,
                                        child.Parameter3,
                                        out NetherCodeEffect childEffect,
                                        out string childError
                                    ))
                                    return Unknown(childError + ":" + possession.CodeId);
                                effects.Add(childEffect);
                                break;
                            default:
                                return Unknown("unknown-nether-code-effect-type:" + child.EffectType);
                        }
                    }
                    break;
                default:
                    return Unknown("unknown-nether-code-effect-type:" + effectType);
            }
        }

        var categoryEntries = new List<NetherActiveCodeCategoryErosionEntry>();
        var optionalCategoryEffects = new List<NetherCodeEffect>();
        Dictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>? expandedSkillGroups = null;
        if (includeCategorySkills)
        {
            // Native CreateBenefitLevelSumByCategoryFromNetherCodeModels sums NetherCodeLevel per category.
            Dictionary<NetherCodeCategory, int> categoryCounts = entries
                .GroupBy(entry => (NetherCodeCategory)entry.Category)
                .ToDictionary(
                    group => group.Key,
                    group => group.Sum(entry => (int)Math.Clamp(entry.PossessionAmount, 1L, int.MaxValue))
                );
            var skillIds = new HashSet<long>();
            foreach (NetherCodeCategoryErosionMasterInput skill in categorySkills!
                .Where(skill => skill.NetherId == activeNetherId)
                .OrderBy(skill => skill.SkillId))
            {
                if (!skill.HasRequiredFields
                    || skill.SkillId <= 0
                    || skill.Counter <= 0
                    || !Enum.IsDefined(typeof(NetherCodeCategory), skill.Category)
                    || skill.Category == (int)NetherCodeCategory.Unknown
                    || !skillIds.Add(skill.SkillId))
                {
                    return Unknown("invalid-or-duplicate-m-nether-code-category-skill:" + skill.SkillId);
                }

                NetherCodeCategory category = (NetherCodeCategory)skill.Category;
                NetherCodeCategory paired = NetherCodeCategorySemantics.GetPairedCategory(category);
                categoryCounts.TryGetValue(category, out int ownCount);
                categoryCounts.TryGetValue(paired, out int pairedCount);
                int effectiveCount = Math.Max(0, ownCount - pairedCount);
                bool isActive = effectiveCount >= skill.Counter;
                categoryEntries.Add(new NetherActiveCodeCategoryErosionEntry(
                    skill.SkillId,
                    skill.NetherId,
                    skill.Counter,
                    skill.Category,
                    skill.EffectType,
                    skill.EffectParameter1,
                    skill.EffectParameter2,
                    skill.EffectParameter3,
                    isActive
                ));
                if (!isActive)
                    continue;

                switch (skill.EffectType)
                {
                    // Current category combat abilities use type 1 and do not alter erosion.
                    case 1:
                    case 2:
                        break;
                    case 6:
                    case 7:
                    case 8:
                    case 9:
                        if (!TryMapErosionEffect(
                                skill.SkillId,
                                skill.EffectType,
                                skill.EffectParameter1,
                                skill.EffectParameter2,
                                skill.EffectParameter3,
                                out NetherCodeEffect effect,
                                out string error
                            ))
                        {
                            return Unknown(error + ":category-skill:" + skill.SkillId);
                        }
                        if (activeNetherId == 2)
                            optionalCategoryEffects.Add(effect);
                        else
                            effects.Add(effect);
                        break;
                    case (int)NetherCodeMasterEffectType.Group:
                        if (!TryExpandGroupRows(
                                skill.EffectParameter1,
                                groupRowsByGroupId,
                                out IReadOnlyList<NetherCodeEffectGroupMasterInput> expandedSkillRows,
                                out string skillGroupError
                            ))
                            return Unknown(skillGroupError);
                        expandedSkillGroups ??= new Dictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>();
                        expandedSkillGroups[skill.SkillId] = expandedSkillRows;
                        foreach (NetherCodeEffectGroupMasterInput child in expandedSkillRows)
                        {
                            switch (child.EffectType)
                            {
                                case 1:
                                case 2:
                                case 12:
                                    break;
                                case 6:
                                case 7:
                                case 8:
                                case 9:
                                    if (!TryMapErosionEffect(
                                            skill.SkillId,
                                            child.EffectType,
                                            child.Parameter1,
                                            child.Parameter2,
                                            child.Parameter3,
                                            out NetherCodeEffect childEffect,
                                            out string childError
                                        ))
                                    {
                                        return Unknown(childError + ":category-skill:" + skill.SkillId);
                                    }
                                    if (activeNetherId == 2)
                                        optionalCategoryEffects.Add(childEffect);
                                    else
                                        effects.Add(childEffect);
                                    break;
                                default:
                                    return Unknown("unknown-nether-code-category-skill-effect-type:" + child.EffectType);
                            }
                        }
                        break;
                    default:
                        return Unknown("unknown-nether-code-category-skill-effect-type:" + skill.EffectType);
                }
            }
            if (categoryEntries.Count == 0)
                return Unknown("missing-active-nether-code-category-skills:" + activeNetherId);
        }

        return Known(entries, effects, categoryEntries, optionalCategoryEffects, expandedCodeGroups, expandedSkillGroups);
    }

    private static bool TryExpandGroupRows(
        long groupId,
        Dictionary<long, List<NetherCodeEffectGroupMasterInput>>? groupRowsByGroupId,
        out IReadOnlyList<NetherCodeEffectGroupMasterInput> expanded,
        out string error
    )
    {
        expanded = Array.Empty<NetherCodeEffectGroupMasterInput>();
        if (groupRowsByGroupId == null
            || groupId <= 0
            || !groupRowsByGroupId.TryGetValue(groupId, out List<NetherCodeEffectGroupMasterInput>? matches)
            || matches.Count == 0)
        {
            error = "missing-or-invalid-nether-code-effect-group";
            return false;
        }
        foreach (NetherCodeEffectGroupMasterInput child in matches)
        {
            if (child.EffectType == (int)NetherCodeMasterEffectType.Group)
            {
                error = "missing-or-invalid-nether-code-effect-group";
                return false;
            }
        }
        expanded = matches
            .OrderBy(row => row.EffectType)
            .ThenBy(row => row.Parameter1)
            .ThenBy(row => row.Parameter2)
            .ThenBy(row => row.Parameter3)
            .ToArray();
        error = string.Empty;
        return true;
    }

    private static bool TryMapErosionEffect(
        long sourceId,
        int effectType,
        long effectParameter1,
        long effectParameter2,
        long effectParameter3,
        out NetherCodeEffect effect,
        out string error
    )
    {
        effect = default;
        if (effectType is 8 or 9)
        {
            error = DescribeUnavailableEffect(
                "service-authoritative-nether-code-erosion-rate",
                sourceId,
                effectType,
                effectParameter1,
                effectParameter2,
                effectParameter3
            );
            return false;
        }
        if (effectType is not (6 or 7))
        {
            error = "unknown-nether-code-effect-type:" + effectType;
            return false;
        }
        if (effectParameter1 is < 0 or > int.MaxValue
            || effectParameter2 != 0
            || effectParameter3 != 0)
        {
            error = DescribeUnavailableEffect(
                "unsupported-nether-code-erosion-addition-shape",
                sourceId,
                effectType,
                effectParameter1,
                effectParameter2,
                effectParameter3
            );
            return false;
        }

        NetherCodeEffectKind effectKind = effectType == 6
            ? NetherCodeEffectKind.ErosionAdditionUp
            : NetherCodeEffectKind.ErosionAdditionDown;
        effect = new NetherCodeEffect(sourceId, effectKind, (int)effectParameter1);
        error = string.Empty;
        return true;
    }

    private static string DescribeUnavailableEffect(
        string reason,
        long sourceId,
        int effectType,
        long effectParameter1,
        long effectParameter2,
        long effectParameter3
    ) => reason
        + ":type="
        + effectType
        + ":source="
        + sourceId
        + ":p1="
        + effectParameter1
        + ":p2="
        + effectParameter2
        + ":p3="
        + effectParameter3;

    private static NetherActiveCodeErosionProjection Known(
        IReadOnlyList<NetherActiveCodeErosionEntry> entries,
        IReadOnlyList<NetherCodeEffect> effects,
        IReadOnlyList<NetherActiveCodeCategoryErosionEntry> categoryEntries,
        IReadOnlyList<NetherCodeEffect>? optionalCategoryEffects = null,
        IReadOnlyDictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>? expandedCodeGroups = null,
        IReadOnlyDictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>? expandedSkillGroups = null
    ) => new()
    {
        ErosionProjectionKnown = true,
        SortedCodeIds = entries.Select(entry => entry.CodeId).ToArray(),
        Entries = entries,
        CategorySkillEntries = categoryEntries,
        ErosionEffects = effects,
        OptionalCategoryErosionEffects = optionalCategoryEffects ?? Array.Empty<NetherCodeEffect>(),
        CodeHash = CreateCodeHash(entries, categoryEntries, expandedCodeGroups, expandedSkillGroups),
        Detail = string.Empty,
    };

    internal static NetherActiveCodeErosionProjection Unknown(string detail) => new()
    {
        ErosionProjectionKnown = false,
        SortedCodeIds = Array.Empty<long>(),
        Entries = Array.Empty<NetherActiveCodeErosionEntry>(),
        CategorySkillEntries = Array.Empty<NetherActiveCodeCategoryErosionEntry>(),
        ErosionEffects = Array.Empty<NetherCodeEffect>(),
        OptionalCategoryErosionEffects = Array.Empty<NetherCodeEffect>(),
        CodeHash = "nether-codes:unknown",
        Detail = detail,
    };

    private static string CreateCodeHash(
        IReadOnlyList<NetherActiveCodeErosionEntry> entries,
        IReadOnlyList<NetherActiveCodeCategoryErosionEntry> categoryEntries,
        IReadOnlyDictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>? expandedCodeGroups,
        IReadOnlyDictionary<long, IReadOnlyList<NetherCodeEffectGroupMasterInput>>? expandedSkillGroups
    )
    {
        if (entries.Count == 0)
            return "nether-codes:none";
        string codes = string.Join(
            ";",
            entries.Select(entry =>
            {
                string basePart = string.Join(
                    ":",
                    entry.CodeId.ToString(CultureInfo.InvariantCulture),
                    entry.PossessionAmount.ToString(CultureInfo.InvariantCulture),
                    entry.EffectType.ToString(CultureInfo.InvariantCulture),
                    entry.EffectParameter1.ToString(CultureInfo.InvariantCulture),
                    entry.EffectParameter2.ToString(CultureInfo.InvariantCulture),
                    entry.EffectParameter3.ToString(CultureInfo.InvariantCulture),
                    "n" + entry.NetherId.ToString(CultureInfo.InvariantCulture),
                    "c" + entry.Category.ToString(CultureInfo.InvariantCulture)
                );
                return entry.EffectType == (int)NetherCodeMasterEffectType.Group
                    && expandedCodeGroups != null
                    && expandedCodeGroups.TryGetValue(entry.CodeId, out IReadOnlyList<NetherCodeEffectGroupMasterInput>? groupRows)
                    ? basePart + FormatExpandedGroupSignature(groupRows)
                    : basePart;
            })
        );
        if (categoryEntries.Count == 0)
            return codes;
        string skills = string.Join(
            ";",
            categoryEntries.Select(entry =>
            {
                string basePart = string.Join(
                    ":",
                    entry.SkillId.ToString(CultureInfo.InvariantCulture),
                    entry.NetherId.ToString(CultureInfo.InvariantCulture),
                    entry.Counter.ToString(CultureInfo.InvariantCulture),
                    entry.Category.ToString(CultureInfo.InvariantCulture),
                    entry.EffectType.ToString(CultureInfo.InvariantCulture),
                    entry.EffectParameter1.ToString(CultureInfo.InvariantCulture),
                    entry.EffectParameter2.ToString(CultureInfo.InvariantCulture),
                    entry.EffectParameter3.ToString(CultureInfo.InvariantCulture),
                    entry.IsActive ? "1" : "0"
                );
                return entry.IsActive
                    && entry.EffectType == (int)NetherCodeMasterEffectType.Group
                    && expandedSkillGroups != null
                    && expandedSkillGroups.TryGetValue(entry.SkillId, out IReadOnlyList<NetherCodeEffectGroupMasterInput>? groupRows)
                    ? basePart + FormatExpandedGroupSignature(groupRows)
                    : basePart;
            })
        );
        return codes + "|category-skills:" + skills;
    }

    private static string FormatExpandedGroupSignature(
        IReadOnlyList<NetherCodeEffectGroupMasterInput> groupRows
    ) => ":g[" + string.Join(
        ",",
        groupRows.Select(row => string.Join(
            ":",
            row.EffectType.ToString(CultureInfo.InvariantCulture),
            row.Parameter1.ToString(CultureInfo.InvariantCulture),
            row.Parameter2.ToString(CultureInfo.InvariantCulture),
            row.Parameter3.ToString(CultureInfo.InvariantCulture)
        ))
    ) + "]";
}
