#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>
/// Pure L2 implementation of Dec 25/28 <c>Project.Nether.NetherUtility.GetNetherCodeMaxLevel</c>
/// (RVA <c>0x5326DA0</c>) and <c>GetNetherCodeGrantPreviewLevel</c> (RVA <c>0x5326CD0</c>)
/// sentinel-row semantics for <c>m_nether_code_level_effects</c>.
/// Every code in the table carries an extra sentinel row at <c>M + 1</c>.
/// </summary>
internal static class NetherCodeLevelSemantics
{
    /// <summary>
    /// Converts a raw <c>m_nether_code_level_effects</c> maximum row level to the playable
    /// effective maximum level: <c>maxTableLevel &lt;= 0 ? 0 : Math.Max(1, maxTableLevel - 1)</c>.
    /// </summary>
    internal static int ResolveEffectiveMaxLevel(int maxTableLevel) =>
        maxTableLevel <= 0 ? 0 : Math.Max(1, maxTableLevel - 1);

    /// <summary>
    /// Resolves the preview grant level shown when offering a code at <paramref name="currentLevel"/>
    /// with effective maximum level <paramref name="effectiveMaxLevel"/>.
    /// </summary>
    internal static int ResolvePreviewGrantLevel(int currentLevel, int effectiveMaxLevel) =>
        effectiveMaxLevel <= 0
            ? Math.Max(1, currentLevel + 1)
            : Math.Min(Math.Max(1, currentLevel + 1), effectiveMaxLevel);
}
