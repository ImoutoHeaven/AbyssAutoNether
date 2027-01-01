#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// Pure L2 mapper converting raw monthly mission rows, active mission terms, persisted/provisional
/// acquired code IDs, and permanent Codex IDs into an immutable <see cref="NetherMonthlyCodeCollectionSnapshot"/>.
/// </summary>
internal static class NetherMonthlyCodeCollectionMapper
{
    public const int MonthlyMissionType = 4;
    public const int NetherCodeSituationType = 120001;

    public static readonly IReadOnlyList<NetherCodeFamily> AllFamilies = new[]
    {
        NetherCodeFamily.Rush,
        NetherCodeFamily.Impact,
        NetherCodeFamily.Safe,
        NetherCodeFamily.Risk,
    };

    public static NetherRawMissionTerm? SelectActiveTerm(
        IReadOnlyList<NetherRawMissionTerm>? terms,
        DateTimeOffset serverTime
    )
    {
        if (terms == null || terms.Count == 0)
            return null;

        return terms
            .Where(term => term != null
                && term.Id > 0
                && term.EndAt > term.StartAt
                && term.StartAt <= serverTime
                && serverTime < term.EndAt)
            .OrderByDescending(term => term.StartAt)
            .ThenByDescending(term => term.Id)
            .FirstOrDefault();
    }

    public static NetherCodeFamily MapTargetIdToFamily(int targetId) => targetId switch
    {
        1 => NetherCodeFamily.Rush,
        2 => NetherCodeFamily.Impact,
        3 => NetherCodeFamily.Safe,
        4 => NetherCodeFamily.Risk,
        _ => NetherCodeFamily.Unknown,
    };

    public static HashSet<long> CapturePositiveOwnedIds(IReadOnlyList<NetherCodeState>? codes)
    {
        var ids = new HashSet<long>();
        if (codes == null)
            return ids;
        foreach (NetherCodeState code in codes)
        {
            if (code != null && code.CodeId > 0 && code.PossessionAmount > 0)
                ids.Add(code.CodeId);
        }
        return ids;
    }

    public static List<long> ComputeNewAcquisitionDelta(
        IReadOnlySet<long> beforeOwned,
        IReadOnlyList<NetherCodeState>? afterCodes
    )
    {
        var delta = new List<long>();
        if (afterCodes == null)
            return delta;
        foreach (NetherCodeState code in afterCodes)
        {
            if (code != null
                && code.CodeId > 0
                && code.PossessionAmount > 0
                && !beforeOwned.Contains(code.CodeId)
                && !delta.Contains(code.CodeId))
            {
                delta.Add(code.CodeId);
            }
        }
        return delta;
    }

    public static NetherMonthlyCodeCollectionSnapshot Map(NetherMonthlyMissionSyncInput input)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));

        HashSet<long> codexOwned = input.CodexOwnedCodeIds == null
            ? new HashSet<long>()
            : input.CodexOwnedCodeIds.Where(id => id > 0).ToHashSet();
        HashSet<long> provisional = input.SessionProvisionalAcquiredCodeIds == null
            ? new HashSet<long>()
            : input.SessionProvisionalAcquiredCodeIds.Where(id => id > 0).ToHashSet();

        NetherRawMissionTerm? activeTerm = SelectActiveTerm(input.Terms, input.ServerTime);
        if (activeTerm == null)
        {
            Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress> unknownFamilies =
                AllFamilies.ToDictionary(
                    family => family,
                    NetherMonthlyFamilyProgress.Unknown
                );
            return new NetherMonthlyCodeCollectionSnapshot
            {
                HasAuthoritativeTerm = false,
                TermId = 0,
                LastMissionSyncAt = input.ServerTime,
                Families = unknownFamilies,
                AcquiredCodeIds = Array.Empty<long>(),
                CodexAvailable = input.CodexAvailable,
                CodexOwnedCodeIds = codexOwned,
                SessionProvisionalAcquiredCodeIds = provisional,
            };
        }

        var acquired = new HashSet<long>(provisional);
        if (input.AcquiredCodeIds != null)
        {
            foreach (long id in input.AcquiredCodeIds)
            {
                if (id > 0)
                    acquired.Add(id);
            }
        }

        Dictionary<NetherCodeFamily, List<NetherRawMonthlyMissionRow>> rowsByFamily =
            AllFamilies.ToDictionary(family => family, _ => new List<NetherRawMonthlyMissionRow>());

        if (input.Missions != null)
        {
            foreach (NetherRawMonthlyMissionRow row in input.Missions)
            {
                if (row == null
                    || row.MissionType != MonthlyMissionType
                    || row.SituationType != NetherCodeSituationType
                    || row.TermId != activeTerm.Id
                    || row.RequireValue <= 0)
                {
                    continue;
                }
                NetherCodeFamily family = MapTargetIdToFamily(row.TargetId);
                if (family == NetherCodeFamily.Unknown)
                    continue;
                rowsByFamily[family].Add(row);
            }
        }

        var families = new Dictionary<NetherCodeFamily, NetherMonthlyFamilyProgress>(AllFamilies.Count);
        foreach (NetherCodeFamily family in AllFamilies)
        {
            List<NetherRawMonthlyMissionRow> rows = rowsByFamily[family];
            if (rows.Count == 0)
            {
                families[family] = NetherMonthlyFamilyProgress.Unknown(family);
                continue;
            }

            int maxMilestone = rows.Max(r => r.RequireValue);
            int currentProgress = rows.Max(r => Math.Max(0, r.CurrentProgress));
            if (currentProgress >= maxMilestone)
            {
                bool allReceived = rows.All(r => r.IsReceived != 0);
                families[family] = new NetherMonthlyFamilyProgress(
                    family,
                    currentProgress,
                    NextMilestone: 0,
                    maxMilestone,
                    allReceived
                        ? NetherMonthlyMissionTier.Claimed
                        : NetherMonthlyMissionTier.EligibleToClaim
                );
            }
            else
            {
                int nextMilestone = rows
                    .Where(r => r.RequireValue > currentProgress)
                    .Min(r => r.RequireValue);
                families[family] = new NetherMonthlyFamilyProgress(
                    family,
                    currentProgress,
                    nextMilestone,
                    maxMilestone,
                    NetherMonthlyMissionTier.Incomplete
                );
            }
        }

        return new NetherMonthlyCodeCollectionSnapshot
        {
            HasAuthoritativeTerm = true,
            TermId = activeTerm.Id,
            TermStartAt = activeTerm.StartAt,
            TermEndAt = activeTerm.EndAt,
            LastMissionSyncAt = input.ServerTime,
            Families = families,
            AcquiredCodeIds = acquired,
            CodexAvailable = input.CodexAvailable,
            CodexOwnedCodeIds = codexOwned,
            SessionProvisionalAcquiredCodeIds = Array.Empty<long>(),
        };
    }
}
