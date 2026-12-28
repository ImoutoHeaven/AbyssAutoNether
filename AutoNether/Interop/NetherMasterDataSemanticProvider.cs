#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Absf;
using Project.Master;
using Project.Master.NoaMessagePack;

namespace AutoNether.Services;

/// <summary>
/// Standalone native <see cref="MasterDataStore"/> semantic provider mapping verified
/// <c>MItems</c>, <c>MNetherFloorShopContents</c>, <c>MNetherFloorBattles</c>, and snapshot-scoped
/// <c>target_type == 8</c> Event Battle options into a fingerprint-bound
/// <see cref="NetherRuntimeTypedSemanticProviderScope"/>.
/// </summary>
internal static class NetherMasterDataSemanticProvider
{
    public static NetherRuntimeTypedSemanticProviderScope? CreateScope(NetherSnapshot snapshot)
    {
        if (snapshot == null)
            return null;

        try
        {
            return CreateScopeCore(snapshot);
        }
        catch (Exception ex) when (ex is FileNotFoundException
            or TypeLoadException
            or TypeInitializationException
            or DllNotFoundException
            or MissingMethodException
            or EntryPointNotFoundException)
        {
            return null;
        }
        catch (Exception ex)
        {
            NetherRuntimeSeams.LogSink?.Invoke(
                NetherLogLevel.Warning,
                "[AutoNether] MasterData semantic provider failed closed: "
                    + ex.GetType().Name + ": " + ex.Message
            );
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static NetherRuntimeTypedSemanticProviderScope? CreateScopeCore(NetherSnapshot snapshot)
    {
        MasterDataStore? masterDataStore = Engine.Get<MasterDataStore>();
        if (masterDataStore == null)
            return null;

        MItems[]? nativeItems = masterDataStore.GetCache<MItems>();
        MNetherFloorShopContents[]? nativeShops =
            NetherRuntimeBridge.TryGetOptionalMasterCache<MNetherFloorShopContents>(masterDataStore);
        MNetherFloorBattles[]? nativeBattles = masterDataStore.GetCache<MNetherFloorBattles>();
        MNetherFloorEvents[]? nativeEvents = masterDataStore.GetCache<MNetherFloorEvents>();
        MNetherFloorEventParts[]? nativeParts = masterDataStore.GetCache<MNetherFloorEventParts>();
        MNetherFloorEventRelations[]? nativeRelations =
            NetherRuntimeBridge.TryGetOptionalMasterCache<MNetherFloorEventRelations>(masterDataStore);

        NetherMasterItemCatalogRow[]? items = nativeItems?
            .Where(row => row != null)
            .Select(row => new NetherMasterItemCatalogRow(
                row.id,
                checked((int)row.type),
                row.rarity,
                row.value
            ))
            .ToArray();

        NetherMasterShopContentCatalogRow[]? shopContents = nativeShops?
            .Where(row => row != null)
            .Select(row => new NetherMasterShopContentCatalogRow(
                row.id,
                row.consume_content_type,
                row.consume_content_id,
                checked((int)row.consume_amount),
                row.content_type,
                row.content_id,
                checked((int)row.amount)
            ))
            .ToArray();

        NetherMasterFloorBattleCatalogRow[]? battles = nativeBattles?
            .Where(row => row != null)
            .Select(row => new NetherMasterFloorBattleCatalogRow(
                row.id,
                row.m_nether_map_floor_id,
                row.type,
                row.m_nether_battle_stage_id,
                row.code_drop_ratio
            ))
            .ToArray();

        IReadOnlyList<NetherMasterEventBattleOptionInput> eventBattleOptions =
            BuildEventBattleOptions(snapshot, nativeEvents, nativeParts, nativeRelations);

        return CreateScopeFromRows(snapshot, items, shopContents, battles, eventBattleOptions);
    }

    internal static NetherRuntimeTypedSemanticProviderScope? CreateScopeFromRows(
        NetherSnapshot? snapshot,
        IReadOnlyList<NetherMasterItemCatalogRow>? items,
        IReadOnlyList<NetherMasterShopContentCatalogRow>? shopContents,
        IReadOnlyList<NetherMasterFloorBattleCatalogRow>? battles,
        IReadOnlyList<NetherMasterEventBattleOptionInput>? eventBattleOptions = null
    )
    {
        if (snapshot == null)
            return null;

        NetherStrategyTypedSemanticProviderEvidence evidence =
            NetherMasterDataSemanticCatalog.BuildProviderEvidence(
                items,
                shopContents,
                battles,
                eventBattleOptions
            );
        return new NetherRuntimeTypedSemanticProviderScope(snapshot.Fingerprint, evidence);
    }

    private static IReadOnlyList<NetherMasterEventBattleOptionInput> BuildEventBattleOptions(
        NetherSnapshot snapshot,
        MNetherFloorEvents[]? nativeEvents,
        MNetherFloorEventParts[]? nativeParts,
        MNetherFloorEventRelations[]? nativeRelations
    )
    {
        if (snapshot.Floors == null
            || snapshot.Floors.Count == 0
            || nativeEvents == null
            || nativeParts == null)
        {
            return Array.Empty<NetherMasterEventBattleOptionInput>();
        }

        long[] livingActiveIds = snapshot.Characters == null
            ? Array.Empty<long>()
            : snapshot.Characters
                .Where(c => c.IsActive && c.HpPermille > 0 && c.CharacterId > 0)
                .Select(c => c.CharacterId)
                .Distinct()
                .ToArray();
        if (livingActiveIds.Length == 0)
            return Array.Empty<NetherMasterEventBattleOptionInput>();

        var eventById = new Dictionary<long, MNetherFloorEvents>();
        var eventsByMapFloor = new Dictionary<long, List<MNetherFloorEvents>>();
        foreach (MNetherFloorEvents ev in nativeEvents)
        {
            if (ev == null || ev.id <= 0)
                continue;
            eventById[ev.id] = ev;
            if (ev.m_nether_map_floor_id > 0)
            {
                if (!eventsByMapFloor.TryGetValue(ev.m_nether_map_floor_id, out List<MNetherFloorEvents>? list))
                {
                    list = new List<MNetherFloorEvents>();
                    eventsByMapFloor[ev.m_nether_map_floor_id] = list;
                }
                list.Add(ev);
            }
        }

        if (nativeRelations != null)
        {
            foreach (MNetherFloorEventRelations rel in nativeRelations)
            {
                if (rel == null || rel.m_nether_map_floor_id <= 0 || rel.m_nether_floor_event_id <= 0)
                    continue;
                if (!eventById.TryGetValue(rel.m_nether_floor_event_id, out MNetherFloorEvents? ev))
                    continue;
                if (!eventsByMapFloor.TryGetValue(rel.m_nether_map_floor_id, out List<MNetherFloorEvents>? list))
                {
                    list = new List<MNetherFloorEvents>();
                    eventsByMapFloor[rel.m_nether_map_floor_id] = list;
                }
                if (!list.Any(existing => existing.id == ev.id))
                    list.Add(ev);
            }
        }

        var partById = new Dictionary<long, MNetherFloorEventParts>();
        foreach (MNetherFloorEventParts part in nativeParts)
        {
            if (part != null && part.id > 0)
                partById[part.id] = part;
        }

        NetherActiveCodeErosionProjection? activeCodeErosion =
            snapshot.RunKind == NetherRunKind.Nether2 && snapshot.DifficultyErosionBonus > 0
                ? NetherRuntimeBridge.Instance.TryCaptureActiveCodeErosionProjection()
                : null;
        bool attemptedActiveCodeErosionCapture = activeCodeErosion != null;
        var erosionPolicy = new NetherErosionPolicy();

        var options = new List<NetherMasterEventBattleOptionInput>();
        foreach (NetherFloorNode node in snapshot.Floors)
        {
            if (node == null
                || node.FloorId <= 0
                || node.NodeId <= 0
                || node.NodeType is not (NetherFloorNodeType.Event or NetherFloorNodeType.Treasure))
            {
                continue;
            }
            if (!eventsByMapFloor.TryGetValue(node.FloorId, out List<MNetherFloorEvents>? floorEvents))
                continue;

            int entryErosion = ResolveProjectedEntryErosion(snapshot, node, activeCodeErosion);
            if (entryErosion < 0)
                continue;

            foreach (MNetherFloorEvents ev in floorEvents)
            {
                long[] partIds =
                {
                    ev.m_nether_floor_event_part_id_1,
                    ev.m_nether_floor_event_part_id_2,
                    ev.m_nether_floor_event_part_id_3,
                    ev.m_nether_floor_event_part_id_4,
                };
                for (int optionIndex = 0; optionIndex < partIds.Length; optionIndex++)
                {
                    long partId = partIds[optionIndex];
                    if (partId <= 0 || !partById.TryGetValue(partId, out MNetherFloorEventParts? part))
                        continue;

                    if (!TryExtractEventBattlePartDeltas(
                            part.condition_type,
                            (part.target_type_1, part.select_parameter_1),
                            (part.target_type_2, part.select_parameter_2),
                            (part.target_type_3, part.select_parameter_3),
                            out long targetMapFloorMasterId,
                            out int priorHpDeltaPermille,
                            out int directErosionDelta
                        ))
                    {
                        continue;
                    }

                    int projectedErosion = entryErosion;
                    if (directErosionDelta != 0)
                    {
                        if (!attemptedActiveCodeErosionCapture)
                        {
                            activeCodeErosion = NetherRuntimeBridge.Instance.TryCaptureActiveCodeErosionProjection();
                            attemptedActiveCodeErosionCapture = true;
                        }
                        if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                                activeCodeErosion,
                                out NetherSafetyErosionModifiers safetyModifiers,
                                out _
                            ))
                        {
                            continue;
                        }
                        NetherEffect effect = directErosionDelta > 0
                            ? new NetherEffect(NetherEffectKind.Erosion, directErosionDelta)
                            : new NetherEffect(NetherEffectKind.ErosionHeal, -directErosionDelta);
                        int maxSoftLimit = snapshot.RunKind == NetherRunKind.Nether2 ? 999 : 99;
                        int softLimit = snapshot.MaxErosionPoint > 0
                            ? Math.Min(snapshot.MaxErosionPoint, maxSoftLimit)
                            : maxSoftLimit;
                        NetherErosionProjection step = erosionPolicy.ProjectEffects(
                            entryErosion,
                            new[] { effect },
                            safetyModifiers.ConservativeUpper,
                            softLimit,
                            isMandatoryBoss: false,
                            snapshot.RunKind,
                            snapshot.MaxErosionPoint
                        );
                        if (!step.IsAllowed)
                            continue;
                        projectedErosion = step.ProjectedErosion;
                    }

                    options.Add(new NetherMasterEventBattleOptionInput(
                        EventId: ev.id,
                        EventPartId: part.id,
                        OptionNumber: optionIndex + 1,
                        FloorId: node.FloorId,
                        NodeId: node.NodeId,
                        TargetMapFloorMasterId: targetMapFloorMasterId,
                        ProjectedEntryErosion: projectedErosion,
                        PriorOptionHpDeltaPermille: priorHpDeltaPermille,
                        LivingActiveCombatCharacterIds: livingActiveIds
                    ));
                }
            }
        }
        return options;
    }

    internal static bool TryExtractEventBattlePartDeltas(
        int conditionType,
        (int TargetType, long Parameter) slot1,
        (int TargetType, long Parameter) slot2,
        (int TargetType, long Parameter) slot3,
        out long targetMapFloorMasterId,
        out int priorHpDeltaPermille,
        out int directErosionDelta
    )
    {
        targetMapFloorMasterId = 0;
        priorHpDeltaPermille = 0;
        directErosionDelta = 0;
        if (conditionType != 0)
            return false;

        try
        {
            (int TargetType, long Parameter)[] slots = { slot1, slot2, slot3 };
            foreach ((int targetType, long parameter) in slots)
            {
                switch (targetType)
                {
                    case 0:
                        if (parameter != 0)
                            return false;
                        break;
                    case 1: // Heal
                        if (parameter is <= 0 or > 1000)
                            return false;
                        priorHpDeltaPermille = checked(priorHpDeltaPermille + checked((int)parameter));
                        break;
                    case 2: // Damage
                        if (parameter is <= 0 or > 1000)
                            return false;
                        priorHpDeltaPermille = checked(priorHpDeltaPermille - checked((int)parameter));
                        break;
                    case 3: // Erosion
                        if (parameter is <= 0 or > 999)
                            return false;
                        directErosionDelta = checked(directErosionDelta + checked((int)parameter));
                        break;
                    case 4: // ErosionHeal
                        if (parameter is <= 0 or > 999)
                            return false;
                        directErosionDelta = checked(directErosionDelta - checked((int)parameter));
                        break;
                    case 5: // NetherGoldUsed
                    case 6: // TreasureKeyUsed
                        if (parameter <= 0)
                            return false;
                        break;
                    case NetherMasterDataSemanticCatalog.EventBattleTargetType: // 8 = Event Battle
                        if (parameter <= 0 || targetMapFloorMasterId > 0)
                            return false;
                        targetMapFloorMasterId = parameter;
                        break;
                    default:
                        return false;
                }
            }
        }
        catch (OverflowException)
        {
            targetMapFloorMasterId = 0;
            priorHpDeltaPermille = 0;
            directErosionDelta = 0;
            return false;
        }

        return targetMapFloorMasterId > 0;
    }

    private static int ResolveProjectedEntryErosion(
        NetherSnapshot snapshot,
        NetherFloorNode node,
        NetherActiveCodeErosionProjection? activeCodeErosion
    )
    {
        bool isAlreadyEntered = node.NodeId == snapshot.CurrentNodeId;
        if (isAlreadyEntered || snapshot.RunKind != NetherRunKind.Nether2 || snapshot.DifficultyErosionBonus <= 0)
            return snapshot.ErosionPoint;

        if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                activeCodeErosion,
                out NetherSafetyErosionModifiers safetyModifiers,
                out _
            ))
        {
            return -1;
        }
        return Nether2FloorEntryErosionPolicy.TryGetValidEntryErosionBounds(
            snapshot.RunKind,
            snapshot.ErosionPoint,
            snapshot.DifficultyErosionBonus,
            safetyModifiers.Confirmed,
            safetyModifiers.OptionalCategory,
            out _,
            out int maxEntryErosion
        )
            ? maxEntryErosion
            : -1;
    }
}
