#nullable enable

using System;

namespace AutoNether.Services;

internal enum NetherCheckpointDecisionKind
{
    None,
    StartRun,
    ContinueOneTicket,
    FinishNormally,
    PauseAtNonCheckpointTarget,
    AwaitResult,
    Pause,
}

internal sealed record NetherCheckpointDecision
{
    public NetherCheckpointDecisionKind Kind { get; init; }
    public int EffectiveMaxDepth { get; init; }
    public int TicketCount { get; init; }
    public int StartFloorLevel { get; init; }
    public int DifficultyLevel { get; init; }
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
}

internal sealed class NetherCheckpointPolicy
{
    public NetherCheckpointDecision Decide(NetherSnapshot snapshot, NetherAutoClimbSettings settings)
    {
        if (snapshot == null)
            throw new ArgumentNullException(nameof(snapshot));
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));
        if (settings.MaxDepth < 1)
            return Pause(NetherPauseReason.InvalidConfiguration, "invalid-max-depth");
        if (snapshot.MaxFloorLevel < 0 || snapshot.MasterMaxFloorLevel < 1 || snapshot.FloorLevel < 0)
            return Pause(NetherPauseReason.UnknownMasterData, "invalid-floor-record-or-master-depth");

        // NetherEntity.max_floor_level is the account/session reached-floor record, not a cap.
        // Resolve the configured request through the authoritative MNetherMapFloors Boss rows so
        // an intermediate floor can never become an artificial completion boundary.
        NetherRunBoundaryDecision boundary = new NetherRunBoundaryPolicy().Resolve(
            snapshot,
            settings
        );
        if (!boundary.IsReady)
            return Pause(boundary.PauseReason, boundary.Detail);
        int target = boundary.TargetFloorLevel;
        if (snapshot.Status == NetherSessionStatus.Clear)
            return new NetherCheckpointDecision { Kind = NetherCheckpointDecisionKind.AwaitResult, EffectiveMaxDepth = target };
        if (snapshot.Status == NetherSessionStatus.Lose)
            return new NetherCheckpointDecision
            {
                Kind = NetherCheckpointDecisionKind.Pause,
                EffectiveMaxDepth = target,
                PauseReason = NetherPauseReason.Lose,
                Detail = "lose-no-signal-auto-use",
            };
        if (snapshot.Status == NetherSessionStatus.NotPlayed)
        {
            if (snapshot.RunKind == NetherRunKind.Nether2 && snapshot.AvailablePlayCount < 1)
            {
                return Pause(
                    NetherPauseReason.NotPlayed,
                    "nether2-insufficient-play-count",
                    target
                );
            }
            return new NetherCheckpointDecision
            {
                Kind = NetherCheckpointDecisionKind.StartRun,
                EffectiveMaxDepth = target,
                TicketCount = snapshot.RunKind == NetherRunKind.Nether2 ? 1 : 0,
                StartFloorLevel = boundary.StartFloorLevel,
                DifficultyLevel = boundary.DifficultyLevel,
                Detail = "mode-derived-native-start",
            };
        }
        if (snapshot.Status == NetherSessionStatus.Unknown)
            return Pause(NetherPauseReason.UnknownStatus, "unknown-status", target);

        if (snapshot.Status == NetherSessionStatus.Sleep)
        {
            if (snapshot.FloorLevel >= target || snapshot.AvailablePlayCount < 1)
                return new NetherCheckpointDecision { Kind = NetherCheckpointDecisionKind.FinishNormally, EffectiveMaxDepth = target };
            if (settings.StrategyMode == NetherStrategyMode.Research
                && IsCodeCapacitySaturated(snapshot))
            {
                return new NetherCheckpointDecision
                {
                    Kind = NetherCheckpointDecisionKind.FinishNormally,
                    EffectiveMaxDepth = target,
                    Detail = "research-code-capacity-saturated-next-boss-settlement",
                };
            }
            return new NetherCheckpointDecision
            {
                Kind = NetherCheckpointDecisionKind.ContinueOneTicket,
                EffectiveMaxDepth = target,
                TicketCount = 1,
            };
        }

        if (snapshot.FloorLevel >= target)
        {
            return new NetherCheckpointDecision
            {
                Kind = NetherCheckpointDecisionKind.PauseAtNonCheckpointTarget,
                EffectiveMaxDepth = target,
                PauseReason = NetherPauseReason.TargetReachedOutsideCheckpoint,
                Detail = "target-reached-outside-sleep"
                    + ":current=" + snapshot.FloorLevel
                    + ":effective=" + target
                    + ":configured=" + settings.EffectiveMaxDepth(snapshot.RunKind)
                    + ":serverRecord=" + snapshot.MaxFloorLevel
                    + ":master=" + snapshot.MasterMaxFloorLevel,
            };
        }

        return new NetherCheckpointDecision { Kind = NetherCheckpointDecisionKind.None, EffectiveMaxDepth = target };
    }

    private static bool IsCodeCapacitySaturated(NetherSnapshot snapshot)
    {
        if (snapshot.CodeCapacity <= 0
            || snapshot.Codes == null
            || snapshot.Codes.Count < snapshot.CodeCapacity)
        {
            return false;
        }
        if (snapshot.RunKind == NetherRunKind.Nether2)
        {
            // Owned Nether2 codes continue upgrading Lv.1->MaxLevel after reaching slot capacity.
            for (int i = 0; i < snapshot.Codes.Count; i++)
            {
                NetherCodeState code = snapshot.Codes[i];
                if (code != null
                    && code.PossessionAmount > 0
                    && !code.IsHappening
                    && code.CurrentLevel < Math.Max(1, code.MaxLevel))
                {
                    return false;
                }
            }
        }
        return true;
    }

    public bool CanEnterFloor(NetherSnapshot snapshot, NetherAutoClimbSettings settings, int floorLevel)
    {
        NetherCheckpointDecision decision = Decide(snapshot, settings);
        return decision.PauseReason == NetherPauseReason.None
            && floorLevel >= 1
            && floorLevel <= decision.EffectiveMaxDepth;
    }

    private static NetherCheckpointDecision Pause(NetherPauseReason reason, string detail, int target = 0) => new()
    {
        Kind = NetherCheckpointDecisionKind.Pause,
        EffectiveMaxDepth = target,
        PauseReason = reason,
        Detail = detail,
    };
}
