#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace AutoNether.Services;

internal sealed record NetherRunBoundaryDecision
{
    public bool IsReady { get; init; }
    public int TargetFloorLevel { get; init; }
    public int StartFloorLevel { get; init; }
    public int DifficultyLevel { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// Resolves only reward-preserving run boundaries. The current packaged client exposes the map
/// cap through MNetherMaps.max_floor_num, Boss templates through MNetherMapFloors.type, and the
/// live elevator authority through NetherPointData.RecoveryFloorLevel.  The native floor-level
/// selector materializes checkpoint starts in ten-floor increments up to that live authority
/// (both modes, strictly below the target);
/// Boss rows normalize only the reward-preserving target and never define elevator starts.
/// </summary>
internal sealed class NetherRunBoundaryPolicy
{
    public NetherRunBoundaryDecision Resolve(
        NetherSnapshot snapshot,
        NetherAutoClimbSettings settings
    )
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));

        if (!Enum.IsDefined(typeof(NetherStrategyMode), settings.StrategyMode)
            || settings.MaxDepth < 1
            || settings.ResearchMaxDepth < 1
            || settings.Nether2MaxDepth < 1
            || settings.Nether2DifficultyLevel < 0)
        {
            return Pause(NetherPauseReason.InvalidConfiguration, "invalid-run-boundary-settings");
        }

        IReadOnlyList<int>? rawBosses = snapshot.AuthoritativeBossFloorLevels;
        if (rawBosses == null || rawBosses.Count == 0)
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                "authoritative-boss-floor-unavailable"
            );
        }
        if (snapshot.MasterMaxFloorLevel < 1
            || rawBosses.Any(floor => floor < 1 || floor > snapshot.MasterMaxFloorLevel)
            || rawBosses.Distinct().Count() != rawBosses.Count)
        {
            return Pause(NetherPauseReason.UnknownMasterData, "invalid-authoritative-boss-floors");
        }

        int[] bosses = rawBosses.OrderBy(floor => floor).ToArray();
        int requested = settings.EffectiveMaxDepth(snapshot.RunKind);
        int target = bosses.FirstOrDefault(floor => floor >= requested);
        if (target == 0)
            target = bosses[^1];

        if (snapshot.RunKind == NetherRunKind.Nether2)
        {
            if (snapshot.AvailableDifficultyLevels == null
                || snapshot.AvailableDifficultyLevels.Count == 0
                || snapshot.AvailableDifficultyLevels.Any(level => level < 1))
            {
                return Pause(
                    NetherPauseReason.UnknownMasterData,
                    "nether2-available-difficulties-unavailable"
                );
            }

            int[] available = snapshot.AvailableDifficultyLevels
                .Distinct()
                .OrderBy(level => level)
                .ToArray();
            int maxUnlocked = Math.Min(
                available[^1],
                Math.Max(0, snapshot.MaxClearedDifficultyLevel) + 1
            );
            int difficulty;
            if (settings.Nether2DifficultyLevel == 0)
            {
                difficulty = maxUnlocked;
                if (!available.Contains(difficulty))
                {
                    return Pause(
                        NetherPauseReason.UnknownMasterData,
                        "nether2-unlocked-difficulty-missing:" + difficulty
                    );
                }
            }
            else
            {
                difficulty = settings.Nether2DifficultyLevel;
                if (!available.Contains(difficulty) || difficulty > maxUnlocked)
                {
                    return Pause(
                        NetherPauseReason.InvalidConfiguration,
                        "nether2-difficulty-not-unlocked:" + difficulty
                    );
                }
            }

            return new NetherRunBoundaryDecision
            {
                IsReady = true,
                TargetFloorLevel = target,
                StartFloorLevel = 0,
                DifficultyLevel = difficulty,
                PauseReason = NetherPauseReason.None,
                Detail = "nether2-boss-aligned-run-boundary",
            };
        }

        // Both modes start from the deepest unlocked elevator step (tech-tree direct elevator).
        if (snapshot.RecoveryFloorLevel < 0)
        {
            return Pause(
                NetherPauseReason.UnknownMasterData,
                "invalid-live-recovery-floor-level"
            );
        }

        // A start at the target itself would be a Play snapshot already at the ceiling.
        int unlockedLimit = Math.Min(snapshot.RecoveryFloorLevel, target - 1);
        int start = unlockedLimit < 10 ? 0 : unlockedLimit / 10 * 10;

        return new NetherRunBoundaryDecision
        {
            IsReady = true,
            TargetFloorLevel = target,
            StartFloorLevel = start,
            DifficultyLevel = 0,
            PauseReason = NetherPauseReason.None,
            Detail = "boss-aligned-run-boundary",
        };
    }

    private static NetherRunBoundaryDecision Pause(NetherPauseReason reason, string detail) => new()
    {
        IsReady = false,
        PauseReason = reason,
        Detail = detail,
    };
}
