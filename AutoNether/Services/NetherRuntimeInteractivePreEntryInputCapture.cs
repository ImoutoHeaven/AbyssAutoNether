#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace AutoNether.Services;

/// <summary>
/// Reflection-facing request used by <see cref="NetherRuntimeBridge"/> to copy only exact,
/// non-localized Nether master/runtime fields into the pure interactive pre-entry evaluator.
/// The shape is deliberately object-based so its field-name contract can be characterized with
/// fixtures without making policy code depend on IL2CPP types.
/// </summary>
internal sealed record NetherRuntimeInteractivePreEntryCaptureRequest(
    object? FloorModel,
    IEnumerable? MapFloorRows,
    IEnumerable? EventRows,
    IEnumerable? EventPartRows,
    int? CurrentErosion,
    IReadOnlyList<int>? ActiveHpPermille,
    int? CurrentNetherGold,
    int? CurrentTreasureKeys,
    NetherAutoClimbSettings? Settings,
    bool CanCloseShop
)
{
    public IReadOnlyList<NetherCodeState> CurrentCodes { get; init; } = Array.Empty<NetherCodeState>();
    public int CodeCapacity { get; init; }
    public long FloorNodeId { get; init; }
    public IEnumerable? EventRelationRows { get; init; }
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Nether1;
    public int MaxErosionPoint { get; init; }
    public int DifficultyErosionBonus { get; init; }
    public bool IsAlreadyEnteredFloor { get; init; }
    public NetherActiveCodeErosionProjection? ActiveCodeErosion { get; init; }
    public IEnumerable? ItemRows { get; init; }
    public IEnumerable? BattleRows { get; init; }
    /// <summary>
    /// Optional authoritative semantic evidence. The default RuntimeBridge instance leaves this
    /// unset because its raw rows do not prove reward or battle tiers; an explicitly bound,
    /// snapshot-scoped provider may populate it.
    /// </summary>
    public NetherStrategyTypedSemanticProviderEvidence? TypedSemanticProvider { get; init; }
    public IReadOnlyList<NetherInteractivePartialDeathEligibility> PartialDeathEligibility { get; init; } =
        Array.Empty<NetherInteractivePartialDeathEligibility>();
    public IReadOnlyDictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget> CommittedProcurementByOption { get; init; } =
        new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>();
    public IReadOnlyDictionary<long, NetherRecoveryBranchSafetyEvidence> RecoveryBranchSafetyByPartId { get; init; } =
        new Dictionary<long, NetherRecoveryBranchSafetyEvidence>();
    public bool RequireCompleteRecoveryBranchSafety { get; init; }
    public NetherRankFiveKeyProcurementDecision? RankFiveKeyProcurement { get; init; }
}

/// <summary>
/// Snapshot-scoped authoritative semantic evidence supplied by a runtime adapter.  The scope is
/// checked by <see cref="NetherRuntimeBridge"/> before the evidence reaches any mapper; a provider
/// for another snapshot is therefore indistinguishable from absent evidence and remains
/// fail-closed.
/// </summary>
internal sealed record NetherRuntimeTypedSemanticProviderScope(
    NetherSnapshotFingerprint SnapshotFingerprint,
    NetherStrategyTypedSemanticProviderEvidence Evidence
);

internal delegate NetherRuntimeTypedSemanticProviderScope? NetherRuntimeTypedSemanticProviderFactory(
    NetherSnapshot snapshot
);

/// <summary>
/// Captured source input and the immediate fail-closed pre-entry decision.  <c>IsCaptured</c>
/// proves only that exact field names could be read; a malformed/missing master row is still
/// represented by an unsafe decision rather than silently removed from the route.
/// </summary>
internal sealed record NetherRuntimeInteractivePreEntryCaptureResult
{
    public bool IsCaptured { get; init; }
    public NetherInteractiveFloorPreEntrySafetyInput? Input { get; init; }
    public NetherInteractiveFloorPreEntrySafetyResult Safety { get; init; } =
        NetherInteractiveFloorPreEntrySafetyResult.Pause(NetherPauseReason.UnknownMasterData, "uninitialized-interactive-input-capture");
    public string Detail { get; init; } = string.Empty;
}

/// <summary>
/// Per-runtime-generation capture returned by <c>NetherRuntimeBridge.TryCaptureInteractivePreEntryInputs</c>.
/// Any missing floor/model relation invalidates the whole set; callers must not consume a partial
/// dictionary as though omitted interactive floors were safe.
/// </summary>
internal sealed record NetherRuntimeInteractivePreEntryInputsResult
{
    public bool IsSuccess { get; init; }
    public NetherSnapshotFingerprint? SnapshotFingerprint { get; init; }
    /// <summary>Keyed by stable runtime node identity, while each value retains its master ID.</summary>
    public IReadOnlyDictionary<long, NetherRuntimeInteractivePreEntryCaptureResult> ByFloorNodeId { get; init; } =
        new Dictionary<long, NetherRuntimeInteractivePreEntryCaptureResult>();
    public NetherStrategyTypedSemanticProviderEvidence? TypedSemanticProvider { get; init; }
    public string Detail { get; init; } = string.Empty;

    public static NetherRuntimeInteractivePreEntryInputsResult Success(
        IReadOnlyDictionary<long, NetherRuntimeInteractivePreEntryCaptureResult> entries,
        NetherSnapshotFingerprint? snapshotFingerprint = null,
        NetherStrategyTypedSemanticProviderEvidence? typedSemanticProvider = null
    ) => new()
    {
        IsSuccess = true,
        ByFloorNodeId = entries,
        SnapshotFingerprint = snapshotFingerprint,
        TypedSemanticProvider = typedSemanticProvider,
    };

    public static NetherRuntimeInteractivePreEntryInputsResult Failure(string detail) => new()
    {
        IsSuccess = false,
        Detail = detail,
    };
}

/// <summary>
/// Strict copier for the runtime objects used by FloorSelection.  It reads the same raw numeric
/// names as the packaged models: <c>MNetherMapFloorId</c>/<c>ExtendId</c>, MNetherMapFloors,
/// MNetherFloorEvents, and MNetherFloorEventParts.  Duplicate and reference proof belongs to
/// <see cref="NetherInteractiveFloorPreEntrySafety"/>, which receives the complete copied rows.
/// </summary>
internal sealed class NetherRuntimeInteractivePreEntryInputCapture
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly NetherInteractiveFloorPreEntrySafety _safety = new();

    public NetherRuntimeInteractivePreEntryCaptureResult Capture(NetherRuntimeInteractivePreEntryCaptureRequest? request)
    {
        if (request == null)
            throw new ArgumentNullException(nameof(request));
        if (request.FloorModel == null
            || !TryReadInt64(request.FloorModel, "MNetherMapFloorId", out long floorMasterId)
            || !TryReadInt64(request.FloorModel, "ExtendId", out long extendId)
            || !TryReadInt32(request.FloorModel, "FloorType", out int rawFloorType))
        {
            return Failure("missing-runtime-floor-m-nether-map-floor-id-extend-id-or-type");
        }
        if (floorMasterId <= 0 || extendId < 0 || !TryMapInteractiveFloorKind(rawFloorType, out NetherFloorNodeType floorKind))
            return Failure("invalid-or-unsupported-runtime-interactive-floor");

        if (!TryMapFloorRows(request.MapFloorRows, out IReadOnlyList<NetherFloorMasterBoundsRow>? mapRows, out string mapError))
            return Failure(mapError);
        if (!TryMapEventRows(request.EventRows, out IReadOnlyList<NetherFloorEventMasterRow>? eventRows, out string eventError))
            return Failure(eventError);
        if (!TryMapEventPartRows(request.EventPartRows, out IReadOnlyList<NetherFloorEventPartMasterRow>? eventPartRows, out string partError))
            return Failure(partError);
        if (!TryMapEventRelationRows(request.EventRelationRows, out IReadOnlyList<NetherFloorEventRelationMasterRow>? eventRelationRows, out string relationError))
            return Failure(relationError);
        if (!TryMapItemRows(request.ItemRows, out IReadOnlyList<NetherStrategyItemMasterRow>? itemRows, out string itemError))
            return Failure(itemError);
        if (!TryMapBattleRows(request.BattleRows, out IReadOnlyList<NetherStrategyBattleMasterRow>? battleRows, out string battleError))
            return Failure(battleError);

        var input = new NetherInteractiveFloorPreEntrySafetyInput(
            FloorKind: floorKind,
            FloorMasterId: floorMasterId,
            MapFloorRows: mapRows,
            EventRows: eventRows,
            EventPartRows: eventPartRows,
            CurrentErosion: request.CurrentErosion,
            ActiveHpPermille: request.ActiveHpPermille,
            CurrentNetherGold: request.CurrentNetherGold,
            CurrentTreasureKeys: request.CurrentTreasureKeys,
            Settings: request.Settings
        )
        {
            FloorExtendId = extendId,
            FloorNodeId = request.FloorNodeId,
            CanCloseShop = request.CanCloseShop,
            CurrentCodes = request.CurrentCodes ?? Array.Empty<NetherCodeState>(),
            CodeCapacity = request.CodeCapacity,
            EventRelationRows = eventRelationRows,
            RunKind = request.RunKind,
            MaxErosionPoint = request.MaxErosionPoint,
            DifficultyErosionBonus = request.DifficultyErosionBonus,
            IsAlreadyEnteredFloor = request.IsAlreadyEnteredFloor,
            ActiveCodeErosion = request.ActiveCodeErosion,
            ItemRows = itemRows,
            BattleRows = battleRows,
            TypedSemanticProvider = request.TypedSemanticProvider,
            PartialDeathEligibility = request.PartialDeathEligibility
                ?? Array.Empty<NetherInteractivePartialDeathEligibility>(),
            RecoveryBranchSafetyByPartId = request.RecoveryBranchSafetyByPartId
                ?? new Dictionary<long, NetherRecoveryBranchSafetyEvidence>(),
            RequireCompleteRecoveryBranchSafety = request.RequireCompleteRecoveryBranchSafety,
            RankFiveKeyProcurement = request.RankFiveKeyProcurement,
            CommittedProcurementByOption = request.CommittedProcurementByOption
                ?? new Dictionary<NetherInteractiveEventOptionKey, NetherEventProcurementBudget>(),
        };
        return new NetherRuntimeInteractivePreEntryCaptureResult
        {
            IsCaptured = true,
            Input = input,
            Safety = _safety.Evaluate(input),
        };
    }

    private static bool TryMapFloorRows(
        IEnumerable? source,
        out IReadOnlyList<NetherFloorMasterBoundsRow>? rows,
        out string error
    )
    {
        rows = null;
        error = string.Empty;
        if (source == null)
            return true;

        var mapped = new List<NetherFloorMasterBoundsRow>();
        foreach (object? raw in source)
        {
            if (raw == null)
            {
                mapped.Add(new NetherFloorMasterBoundsRow(0, 0, 0) { HasRequiredFields = false });
                continue;
            }
            if (!TryReadInt64(raw, "id", out long id)
                || !TryReadInt64(raw, "min_erosion_point", out long minimum)
                || !TryReadInt64(raw, "max_erosion_point", out long maximum))
            {
                error = "missing-m-nether-map-floor-raw-field";
                return false;
            }
            mapped.Add(new NetherFloorMasterBoundsRow(id, minimum, maximum));
        }
        rows = mapped;
        return true;
    }

    private static bool TryMapEventRows(
        IEnumerable? source,
        out IReadOnlyList<NetherFloorEventMasterRow>? rows,
        out string error
    )
    {
        rows = null;
        error = string.Empty;
        if (source == null)
            return true;

        var mapped = new List<NetherFloorEventMasterRow>();
        foreach (object? raw in source)
        {
            if (raw == null)
            {
                mapped.Add(new NetherFloorEventMasterRow(0, 0, 0, 0, 0, 0, 0) { HasRequiredFields = false });
                continue;
            }
            if (!TryReadInt64(raw, "id", out long id)
                || !TryReadInt64(raw, "m_nether_map_floor_id", out long mapFloorId)
                || !TryReadInt32(raw, "weight", out int weight)
                || !TryReadInt32(raw, "type", out int type)
                || !TryReadInt64(raw, "m_nether_floor_event_part_id_1", out long part1)
                || !TryReadInt64(raw, "m_nether_floor_event_part_id_2", out long part2)
                || !TryReadInt64(raw, "m_nether_floor_event_part_id_3", out long part3)
                || !TryReadInt64(raw, "m_nether_floor_event_part_id_4", out long part4))
            {
                error = "missing-m-nether-floor-event-raw-field";
                return false;
            }
            mapped.Add(new NetherFloorEventMasterRow(id, mapFloorId, weight, part1, part2, part3, part4)
            {
                Type = type,
            });
        }
        rows = mapped;
        return true;
    }

    private static bool TryMapEventPartRows(
        IEnumerable? source,
        out IReadOnlyList<NetherFloorEventPartMasterRow>? rows,
        out string error
    )
    {
        rows = null;
        error = string.Empty;
        if (source == null)
            return true;

        var mapped = new List<NetherFloorEventPartMasterRow>();
        foreach (object? raw in source)
        {
            if (raw == null)
            {
                mapped.Add(new NetherFloorEventPartMasterRow(0, 0, 0, 0, 0, 0, 0, 0, 0, 0) { HasRequiredFields = false });
                continue;
            }
            bool hasId = TryReadInt64(raw, "id", out long id);
            if (!hasId
                || !TryReadInt32(raw, "target_type_1", out int targetType1)
                || !TryReadInt64(raw, "select_parameter_1", out long parameter1)
                || !TryReadInt32(raw, "target_type_2", out int targetType2)
                || !TryReadInt64(raw, "select_parameter_2", out long parameter2)
                || !TryReadInt32(raw, "target_type_3", out int targetType3)
                || !TryReadInt64(raw, "select_parameter_3", out long parameter3)
                || !TryReadInt32(raw, "content_type", out int contentType)
                || !TryReadInt64(raw, "content_id", out long contentId)
                || !TryReadInt64(raw, "amount", out long amount))
            {
                mapped.Add(new NetherFloorEventPartMasterRow(
                    hasId ? id : 0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0
                )
                {
                    HasRequiredFields = false,
                });
                continue;
            }
            TryReadInt32(raw, "condition_type", out int conditionType);
            TryReadInt32(raw, "condition_parameter", out int conditionParameter);
            TryReadInt64(raw, "success_event_part_id", out long successEventPartId);
            TryReadInt64(raw, "failure_event_part_id", out long failureEventPartId);
            TryReadInt64(raw, "m_nether_floor_event_part_content_id", out long lotteryContentId);
            TryReadInt32(raw, "m_nether_floor_event_part_amount", out int lotteryAmount);
            mapped.Add(new NetherFloorEventPartMasterRow(
                id,
                targetType1,
                parameter1,
                targetType2,
                parameter2,
                targetType3,
                parameter3,
                contentType,
                contentId,
                amount
            )
            {
                ConditionType = conditionType,
                ConditionParameter = conditionParameter,
                SuccessEventPartId = successEventPartId,
                FailureEventPartId = failureEventPartId,
                LotteryContentId = lotteryContentId,
                LotteryAmount = lotteryAmount,
            });
        }
        rows = mapped;
        return true;
    }

    private static bool TryMapEventRelationRows(
        IEnumerable? source,
        out IReadOnlyList<NetherFloorEventRelationMasterRow>? rows,
        out string error
    )
    {
        rows = null;
        error = string.Empty;
        if (source == null)
            return true;

        var mapped = new List<NetherFloorEventRelationMasterRow>();
        foreach (object? raw in source)
        {
            if (raw == null
                || !TryReadInt64(raw, "m_nether_map_floor_id", out long mapFloorId)
                || !TryReadInt32(raw, "m_nether_floor_event_id", out int eventId))
            {
                error = "missing-m-nether-floor-event-relation-raw-field";
                return false;
            }
            if (mapFloorId > 0 && eventId > 0)
                mapped.Add(new NetherFloorEventRelationMasterRow(mapFloorId, eventId));
        }
        rows = mapped;
        return true;
    }

    private static bool TryMapInteractiveFloorKind(int rawFloorType, out NetherFloorNodeType kind)
    {
        kind = rawFloorType switch
        {
            (int)NetherFloorNodeType.Event => NetherFloorNodeType.Event,
            (int)NetherFloorNodeType.Recovery => NetherFloorNodeType.Recovery,
            (int)NetherFloorNodeType.Shop => NetherFloorNodeType.Shop,
            (int)NetherFloorNodeType.Treasure => NetherFloorNodeType.Treasure,
            (int)NetherFloorNodeType.Roulette => NetherFloorNodeType.Roulette,
            (int)NetherFloorNodeType.GreedAltar => NetherFloorNodeType.GreedAltar,
            _ => NetherFloorNodeType.Unknown,
        };
        return kind != NetherFloorNodeType.Unknown;
    }

    private static bool TryMapItemRows(
        IEnumerable? source,
        out IReadOnlyList<NetherStrategyItemMasterRow>? rows,
        out string error
    )
    {
        error = string.Empty;
        if (source == null)
        {
            rows = null;
            return true;
        }

        var mapped = new List<NetherStrategyItemMasterRow>();
        foreach (object? raw in source)
        {
            long id = 0;
            long type = 0;
            int rarity = 0;
            int value = 0;
            int possessionLimit = 0;
            bool hasId = raw != null && TryReadInt64(raw, "id", out id);
            bool valid = hasId
                && TryReadInt64(raw!, "type", out type)
                && TryReadInt32(raw!, "rarity", out rarity)
                && TryReadInt32(raw!, "value", out value)
                && TryReadInt32(raw!, "possession_limit", out possessionLimit);
            if (!valid)
            {
                // Preserve a readable native ID when the row shape is malformed. The option-local
                // indexer then marks that ID ambiguous even when a valid sibling uses the same ID.
                mapped.Add(new NetherStrategyItemMasterRow(hasId ? id : 0, 0, -1, 0, 0)
                {
                    HasRequiredFields = false,
                });
                continue;
            }
            mapped.Add(new NetherStrategyItemMasterRow(id, type, rarity, value, possessionLimit));
        }
        rows = mapped;
        return true;
    }

    private static bool TryMapBattleRows(
        IEnumerable? source,
        out IReadOnlyList<NetherStrategyBattleMasterRow>? rows,
        out string error
    )
    {
        error = string.Empty;
        if (source == null)
        {
            rows = null;
            return true;
        }

        var mapped = new List<NetherStrategyBattleMasterRow>();
        foreach (object? raw in source)
        {
            long id = 0;
            long mapFloorId = 0;
            int type = 0;
            long stageId = 0;
            int dropRatio = 0;
            bool hasId = raw != null && TryReadInt64(raw, "id", out id);
            bool valid = hasId
                && TryReadInt64(raw!, "m_nether_map_floor_id", out mapFloorId)
                && TryReadInt32(raw!, "type", out type)
                && TryReadInt64(raw!, "m_nether_battle_stage_id", out stageId)
                && TryReadInt32(raw!, "code_drop_ratio", out dropRatio);
            if (!valid)
            {
                mapped.Add(new NetherStrategyBattleMasterRow(hasId ? id : 0, 0, 0, 0, -1)
                {
                    HasRequiredFields = false,
                });
                continue;
            }
            mapped.Add(new NetherStrategyBattleMasterRow(id, mapFloorId, type, stageId, dropRatio));
        }
        rows = mapped;
        return true;
    }

    private static bool TryReadInt32(object instance, string name, out int value)
    {
        value = 0;
        if (!TryReadInt64(instance, name, out long raw) || raw is < int.MinValue or > int.MaxValue)
            return false;
        value = checked((int)raw);
        return true;
    }

    private static bool TryReadInt64(object instance, string name, out long value)
    {
        value = 0;
        Type type = instance.GetType();
        object? raw = type.GetProperty(name, InstanceFlags)?.GetValue(instance)
            ?? type.GetField(name, InstanceFlags)?.GetValue(instance);
        if (raw == null)
            return false;

        switch (raw)
        {
            case sbyte signedByte:
                value = signedByte;
                return true;
            case byte unsignedByte:
                value = unsignedByte;
                return true;
            case short signedShort:
                value = signedShort;
                return true;
            case ushort unsignedShort:
                value = unsignedShort;
                return true;
            case int signedInt:
                value = signedInt;
                return true;
            case uint unsignedInt:
                value = unsignedInt;
                return true;
            case long signedLong:
                value = signedLong;
                return true;
            case ulong unsignedLong when unsignedLong <= long.MaxValue:
                value = checked((long)unsignedLong);
                return true;
            default:
                if (!raw.GetType().IsEnum)
                    return false;
                try
                {
                    value = Convert.ToInt64(raw);
                    return true;
                }
                catch (OverflowException)
                {
                    return false;
                }
        }
    }

    private static NetherRuntimeInteractivePreEntryCaptureResult Failure(string detail) => new()
    {
        IsCaptured = false,
        Safety = NetherInteractiveFloorPreEntrySafetyResult.Pause(NetherPauseReason.UnknownMasterData, detail),
        Detail = detail,
    };
}
