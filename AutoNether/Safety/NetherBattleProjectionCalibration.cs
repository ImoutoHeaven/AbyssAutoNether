#nullable enable

using System;
using System.Globalization;

namespace AutoNether.Services;

/// <summary>
/// Result of comparing an immutable pre-click combat projection to the first authoritative
/// post-settlement GET snapshot.  A successful comparison deliberately requests a rebaseline:
/// the server snapshot, not a locally accumulated prediction, becomes the next route baseline.
/// </summary>
internal readonly record struct NetherBattleProjectionCalibrationObservation(
    bool IsAccepted,
    bool RequiresRebaseline,
    int? ActualErosionDelta,
    NetherPauseReason PauseReason,
    string Detail
);

/// <summary>
/// Validates the battle-specific projection captured before native floor selection.  This is
/// intentionally separate from event calibration: a changed Nether-code portfolio after a
/// battle is not a benign event rebaseline, because it invalidates the safety identity used to
/// decide whether that battle could be entered at all.
/// </summary>
internal sealed class NetherBattleProjectionCalibration
{
    public NetherBattleProjectionCalibrationObservation Observe(
        NetherBattleSettlementContract? contract,
        NetherSnapshot? before,
        NetherSnapshot? after,
        NetherActiveCodeErosionProjection? postBattleCodes
    )
    {
        if (contract?.EntryProjection is not NetherBattleProjectionPayload projection)
            return Unknown("battle-projection-missing");
        if (before == null || after == null)
            return Unknown("battle-authoritative-snapshot-missing");
        if (!HasMatchingImmutableIdentity(contract, projection))
            return Unknown("battle-projection-identity-mismatch");
        if (!HasMatchingEntrySnapshot(contract, projection, before))
        {
            return Unknown(
                "battle-projection-entry-snapshot-mismatch:pre="
                    + projection.PreBattleErosion.ToString(CultureInfo.InvariantCulture)
                    + ":before="
                    + before.ErosionPoint.ToString(CultureInfo.InvariantCulture)
                    + ":min="
                    + projection.ProjectedMinimumErosion.ToString(CultureInfo.InvariantCulture)
                    + ":max="
                    + projection.ProjectedMaximumErosion.ToString(CultureInfo.InvariantCulture)
            );
        }
        if (!HasMatchingSettlementSnapshot(contract, after))
            return Unknown("battle-authoritative-settlement-target-mismatch");
        if (postBattleCodes is not { ErosionProjectionKnown: true }
            || string.IsNullOrEmpty(postBattleCodes.CodeHash))
        {
            return Unknown("battle-post-get-code-projection-unknown:" + (postBattleCodes?.Detail ?? "missing"));
        }
        if (!string.Equals(projection.CodeHash, postBattleCodes.CodeHash, StringComparison.Ordinal))
        {
            return Drift("battle-projection-code-hash-changed");
        }

        int actualDelta;
        try
        {
            actualDelta = checked(after.ErosionPoint - projection.PreBattleErosion);
        }
        catch (OverflowException)
        {
            return Unknown("battle-actual-erosion-delta-overflow");
        }

        if (projection.FloorMinimumErosion < 0
            || projection.FloorMaximumErosion < projection.FloorMinimumErosion
            || projection.ProjectedMinimumErosion > projection.ProjectedMaximumErosion)
        {
            return Unknown("battle-projection-range-invalid");
        }
        if (after.ErosionPoint < 0)
            return Unknown("battle-authoritative-erosion-invalid");
        // A decrease is valid when the immutable entry projection explicitly predicted it
        // (for example, an active ErosionAdditionDown/Safe code).  Only fail closed when the
        // authoritative value falls below that predicted range; otherwise the exact native
        // settlement is the new baseline just like any other in-range result.
        if ((actualDelta < 0 || after.ErosionPoint < before.ErosionPoint)
            && after.ErosionPoint < projection.ProjectedMinimumErosion)
        {
            return Drift(
                "battle-actual-erosion-decreased-below-projection:actual="
                    + after.ErosionPoint.ToString(CultureInfo.InvariantCulture)
                    + ":minimum="
                    + projection.ProjectedMinimumErosion.ToString(CultureInfo.InvariantCulture)
                    + ":actual-delta="
                    + actualDelta.ToString(CultureInfo.InvariantCulture)
            );
        }
        // The upper bound is the fail-closed safety boundary.  A lower, non-decreasing
        // snapshot can be the authoritative pre-offer state; the code workflow rebases again.
        if (after.ErosionPoint > projection.ProjectedMaximumErosion)
        {
            return Drift(
                "battle-actual-erosion-outside-projection:actual="
                    + after.ErosionPoint.ToString(CultureInfo.InvariantCulture)
                    + ":minimum="
                    + projection.ProjectedMinimumErosion.ToString(CultureInfo.InvariantCulture)
                    + ":maximum="
                    + projection.ProjectedMaximumErosion.ToString(CultureInfo.InvariantCulture)
            );
        }

        string rebaselineDetail = after.ErosionPoint < projection.ProjectedMinimumErosion
            ? "battle-projection-rebaseline-below-minimum:actual="
                + after.ErosionPoint.ToString(CultureInfo.InvariantCulture)
                + ":minimum="
                + projection.ProjectedMinimumErosion.ToString(CultureInfo.InvariantCulture)
                + ":actual-delta="
                + actualDelta.ToString(CultureInfo.InvariantCulture)
            : "battle-projection-rebaseline:actual-delta="
                + actualDelta.ToString(CultureInfo.InvariantCulture);

        return new NetherBattleProjectionCalibrationObservation(
            IsAccepted: true,
            RequiresRebaseline: true,
            ActualErosionDelta: actualDelta,
            PauseReason: NetherPauseReason.None,
            Detail: rebaselineDetail
        );
    }

    private static bool HasMatchingImmutableIdentity(
        NetherBattleSettlementContract contract,
        NetherBattleProjectionPayload projection
    ) => !string.IsNullOrEmpty(contract.ProjectionIdentity)
        && !string.IsNullOrEmpty(projection.ProjectionIdentity)
        && !string.IsNullOrEmpty(projection.CodeHash)
        && string.Equals(contract.ProjectionIdentity, projection.ProjectionIdentity, StringComparison.Ordinal);

    private static bool HasMatchingEntrySnapshot(
        NetherBattleSettlementContract contract,
        NetherBattleProjectionPayload projection,
        NetherSnapshot before
    ) => before.Status == contract.EntryStatus
        && before.MapId == contract.EntryMapId
        && before.CurrentFloorId == contract.EntryFloorId
        && projection.MapId == contract.EntryMapId
        && projection.FloorId == contract.EntryFloorId
        && MatchesEntryErosion(projection, before);

    private static bool MatchesEntryErosion(
        NetherBattleProjectionPayload projection,
        NetherSnapshot before
    )
    {
        if (before.ErosionPoint == projection.PreBattleErosion)
            return true;
        // Live Nether2 battle ingress applies floor-entry erosion (e.g. +5 at difficulty 1)
        // when /nether/floor/select enters Status=Battle before battle settlement finishes.
        // Accept an entry snapshot already within the immutable pre-click projection bounds;
        // Observe still validates the final post-battle snapshot against those same bounds.
        if (before.RunKind != NetherRunKind.Nether2
            || before.ErosionPoint < 0
            || projection.PreBattleErosion < 0)
            return false;
        if (projection.FloorMinimumErosion < 0
            || projection.FloorMaximumErosion < projection.FloorMinimumErosion
            || projection.ProjectedMinimumErosion > projection.ProjectedMaximumErosion)
        {
            return false;
        }
        int lowerBound = Math.Min(projection.PreBattleErosion, projection.ProjectedMinimumErosion);
        int upperBound = Math.Max(projection.PreBattleErosion, projection.ProjectedMaximumErosion);
        return before.ErosionPoint >= lowerBound && before.ErosionPoint <= upperBound;
    }

    private static bool HasMatchingSettlementSnapshot(
        NetherBattleSettlementContract contract,
        NetherSnapshot after
    ) => after.Status == contract.ExpectedStatus
        && after.MapId == contract.ExpectedMapId
        && after.CurrentFloorId == contract.ExpectedFloorId;

    private static NetherBattleProjectionCalibrationObservation Unknown(string detail) => new(
        IsAccepted: false,
        RequiresRebaseline: false,
        ActualErosionDelta: null,
        PauseReason: NetherPauseReason.BattleProjectionUnknown,
        Detail: detail
    );

    private static NetherBattleProjectionCalibrationObservation Drift(string detail) => new(
        IsAccepted: false,
        RequiresRebaseline: false,
        ActualErosionDelta: null,
        PauseReason: NetherPauseReason.BattleProjectionDrift,
        Detail: detail
    );
}
