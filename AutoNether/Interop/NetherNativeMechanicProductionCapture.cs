#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Absf;
using Il2CppInterop.Runtime.InteropTypes;
using Project.Master;
using Project.Master.NoaMessagePack;

namespace AutoNether.Services;

/// <summary>
/// Compile-time native adapter for owned-code mechanic evidence.  RuntimeBridge supplies only the
/// current authoritative code portfolio and master store; all native ability/trigger/buff traversal,
/// typed component-local unknowns, and row assembly remain local to this module.
/// </summary>
internal static class NetherNativeMechanicProductionCapture
{
    internal static Project.Ingame.BuffTypeStrategies? TryCreateStrategyStore(out string error)
    {
        try
        {
            // Fresh native BuffTypeStrategies..ctor builds the complete strategy dictionary. The
            // type is an IIngameServiceRegister (not an Engine service), and native
            // BuffParameterByTypeExtension uses the same direct-construction fallback.
            error = string.Empty;
            return new Project.Ingame.BuffTypeStrategies();
        }
        catch (Exception)
        {
            error = "buff-strategy-map-unavailable";
            return null;
        }
    }

    public static bool TryCapture(
        IReadOnlyList<NetherCodeState> codes,
        MasterDataStore masterDataStore,
        out IReadOnlyList<NetherStrategyNativeMechanic>? mechanics,
        out string error
    )
    {
        mechanics = null;
        MNetherCodes[]? rows = masterDataStore.GetCache<MNetherCodes>();
        if (rows == null)
        {
            error = "missing-strategy-m-nether-codes-cache";
            return false;
        }
        var rowById = rows
            .Where(row => row != null && row.id > 0)
            .GroupBy(row => row.id)
            .ToDictionary(group => group.Key, group => group.First());
        MNetherCodeLevelEffects[]? levelEffectRows = masterDataStore.GetCache<MNetherCodeLevelEffects>();
        var levelEffectByKey = levelEffectRows == null
            ? new Dictionary<(long CodeId, int Level), MNetherCodeLevelEffects>()
            : levelEffectRows
                .Where(row => row != null && row.m_nether_code_id > 0 && row.level > 0)
                .GroupBy(row => (row.m_nether_code_id, row.level))
                .ToDictionary(group => group.Key, group => group.First());
        MNetherCodeEffectGroups[]? effectGroupRows =
            NetherRuntimeBridge.TryGetOptionalMasterCache<MNetherCodeEffectGroups>(masterDataStore);
        NetherCodeEffectGroupMasterInput[]? effectGroupInputs = effectGroupRows == null
            ? null
            : effectGroupRows
                .Where(row => row != null)
                .Select(row => new NetherCodeEffectGroupMasterInput(
                    row.group_id,
                    row.effect_type,
                    row.effect_parameter_1,
                    row.effect_parameter_2,
                    row.effect_parameter_3,
                    row.power
                ))
                .ToArray();
        Project.NetherCodeAbilityAssetDataStore? netherAbilityStore =
            Engine.Get<Project.NetherCodeAbilityAssetDataStore>();
        Project.AbilityAssetDataStore? commonAbilityStore = Engine.Get<Project.AbilityAssetDataStore>();
        Project.Ingame.BuffTypeStrategies? buffStrategyStore =
            TryCreateStrategyStore(out string buffMapError);

        var capturedByCodeId = new Dictionary<long, NetherStrategyNativeMechanic>();
        foreach (NetherCodeState code in codes
            .Where(code => code != null && code.PossessionAmount > 0)
            .GroupBy(code => code.CodeId)
            .Select(group => group.First())
            .OrderBy(code => code.CodeId))
        {
            if (!rowById.TryGetValue(code.CodeId, out MNetherCodes? row))
                continue;
            int targetLevel = Math.Max(1, code.PossessionAmount);
            levelEffectByKey.TryGetValue((code.CodeId, targetLevel), out MNetherCodeLevelEffects? levelRow);
            int rawEffectType = levelRow != null ? levelRow.effect_type : row.effect_type;
            long effectParam1 = levelRow != null ? levelRow.effect_parameter_1 : row.effect_parameter_1;
            long effectParam2 = levelRow != null ? levelRow.effect_parameter_2 : row.effect_parameter_2;
            long effectParam3 = levelRow != null ? levelRow.effect_parameter_3 : row.effect_parameter_3;
            string sourceTypeIdentity = levelRow != null
                ? "Project.Master.NoaMessagePack.MNetherCodeLevelEffects"
                : "Project.Master.NoaMessagePack.MNetherCodes";
            if (rawEffectType == (int)NetherCodeMasterEffectType.Group)
            {
                if (!NetherCodeCategorySemantics.TryExpandSingleAbilityGroup(
                        effectParam1,
                        effectGroupInputs,
                        out NetherCodeEffectGroupMasterInput groupChild,
                        out string groupError
                    ))
                {
                    string groupReason = groupError + ":" + row.id;
                    capturedByCodeId[row.id] = new NetherStrategyNativeMechanic(
                        row.id,
                        NetherCodeMasterEffectType.Group,
                        new[] { UnknownStrategyTrigger(groupReason) },
                        UnknownStrategyTarget(groupReason)
                    )
                    {
                        Scope = new NetherStrategyAbilityScopeEvidence(
                            NetherStrategyAbilityScopeKind.Unknown
                        )
                        {
                            ParametersKnown = false,
                            UnknownReason = groupReason,
                        },
                        ResearchRateOverwrite = NetherStrategyResearchRateOverwriteEvidence.NotPresent,
                        AbilityEffect = UnknownStrategyAbilityEffect(groupReason),
                        BuffStrategies = Array.Empty<NetherStrategyBuffEvidence>(),
                        MasterEffectParameter1 = effectParam1,
                        MasterEffectParameter2 = effectParam2,
                        MasterEffectParameter3 = effectParam3,
                        PartyCoverageKnown = code.PartyCoverageKnown,
                        PartyCoverage = code.PartyCoverage,
                        IsKnown = false,
                        UnknownReason = groupReason,
                    };
                    continue;
                }
                rawEffectType = groupChild.EffectType;
                effectParam1 = groupChild.Parameter1;
                effectParam2 = groupChild.Parameter2;
                effectParam3 = groupChild.Parameter3;
                sourceTypeIdentity = "Project.Master.NoaMessagePack.MNetherCodeEffectGroups";
            }
            NetherCodeMasterEffectType sourceEffectType = MapStrategySourceEffectType(rawEffectType);
            Project.IAbilityEffectData? ability = rawEffectType switch
            {
                (int)NetherCodeMasterEffectType.NetherAbility =>
                    netherAbilityStore?.GetAbilityEffectAsset(effectParam1),
                (int)NetherCodeMasterEffectType.CommonAbility =>
                    commonAbilityStore?.GetAbilityEffectAsset(effectParam1),
                _ => null,
            };
            bool expectsAbility = rawEffectType is
                (int)NetherCodeMasterEffectType.NetherAbility or
                (int)NetherCodeMasterEffectType.CommonAbility;
            bool known = sourceEffectType != NetherCodeMasterEffectType.Unknown
                && (!expectsAbility || ability != null);
            string unknown = sourceEffectType == NetherCodeMasterEffectType.Unknown
                ? "unsupported-nether-code-effect-type:" + row.id + ":" + rawEffectType
                : known
                    ? string.Empty
                    : "ability-effect-asset-unavailable:" + row.id;
            IReadOnlyList<NetherStrategyTriggerEvidence> triggers = expectsAbility
                ? new[]
                {
                    UnknownStrategyTrigger("ability-effect-asset-unavailable:" + row.id),
                }
                : new[]
                {
                    new NetherStrategyTriggerEvidence(NetherStrategyTriggerKind.NativeRunState)
                    {
                        ParametersKnown = true,
                        NativeTypeIdentity = sourceTypeIdentity,
                        ControlRelationships = NetherStrategyTriggerControlEvidence.KnownNotApplicable(),
                    },
                };
            NetherStrategyTargetEvidence target = expectsAbility
                ? UnknownStrategyTarget("ability-effect-asset-unavailable:" + row.id)
                : new NetherStrategyTargetEvidence(NetherStrategyTargetKind.NetherRun)
                {
                    ParametersKnown = true,
                    NativeTypeIdentity = sourceTypeIdentity,
                };
            NetherStrategyAbilityScopeEvidence scope = new(
                NetherStrategyAbilityScopeKind.Unknown
            )
            {
                ParametersKnown = false,
                UnknownReason = expectsAbility
                    ? "ability-effect-asset-unavailable:" + row.id
                    : "ability-scope-not-applicable:" + row.id,
            };
            NetherStrategyAbilityEffectEvidence abilityEffect = expectsAbility
                ? UnknownStrategyAbilityEffect("ability-effect-asset-unavailable:" + row.id)
                : new NetherStrategyAbilityEffectEvidence(
                    NetherStrategyAbilityEffectKind.NativeCodeEffect
                )
                {
                    NativeTypeIdentity = sourceTypeIdentity,
                };
            IReadOnlyList<NetherStrategyBuffEvidence> typedBuffStrategies =
                Array.Empty<NetherStrategyBuffEvidence>();
            int duration = 0;
            bool durationKnown = false;
            int cap = 0;
            bool capKnown = false;
            if (ability != null)
            {
                if (!TryMapStrategyTriggers(
                        ability.Situations,
                        row.id,
                        out triggers,
                        out string triggerError
                    ))
                {
                    known = false;
                    unknown = triggerError;
                }
                target = MapStrategyTarget(ability.Target);
                scope = MapStrategyScope(ability.Scope);
                if (!target.IsKnown)
                {
                    known = false;
                    unknown = target.UnknownReason;
                }
                NetherStrategyTriggerEvidence durationTrigger = triggers.FirstOrDefault(
                    trigger => trigger.Kind == NetherStrategyTriggerKind.Duration
                        && trigger.ParametersKnown
                );
                if (durationTrigger.IsKnown)
                {
                    duration = durationTrigger.Parameter1;
                    durationKnown = true;
                }
                NetherStrategyTriggerEvidence actionCount = triggers.FirstOrDefault(
                    trigger => trigger.Kind == NetherStrategyTriggerKind.ActionCount
                        && trigger.ParametersKnown
                );
                if (actionCount.IsKnown)
                {
                    cap = actionCount.Parameter1;
                    capKnown = true;
                }
                object? effect = effectParam2 is > 0 and <= int.MaxValue
                    ? ability.GetAbilityEffect(checked((int)effectParam2), 0)
                    : null;
                if (effect == null)
                {
                    known = false;
                    unknown = "ability-effect-level-unavailable:" + row.id;
                    abilityEffect = UnknownStrategyAbilityEffect(unknown);
                }
                else
                {
                    abilityEffect = MapStrategyAbilityEffect(effect);
                    if (!abilityEffect.IsKnown)
                    {
                        known = false;
                        unknown = abilityEffect.UnknownReason;
                    }
                    if (!TryReadStrategyBuffTypes(effect, out IReadOnlyList<int> buffTypes, out string buffTypeError))
                    {
                        known = false;
                        unknown = "buff-type-evidence:" + row.id + ":" + buffTypeError;
                    }
                    else
                    {
                        typedBuffStrategies = buffTypes.Select(buffType =>
                            MapStrategyBuff(
                                row.id,
                                buffType,
                                buffStrategyStore,
                                buffMapError
                            )
                        ).ToArray();
                        NetherStrategyBuffEvidence? unknownBuff = typedBuffStrategies.FirstOrDefault(
                            strategy => !strategy.IsKnown
                        );
                        if (unknownBuff != null)
                        {
                            known = false;
                            unknown = unknownBuff.UnknownReason;
                        }
                    }
                }
            }
            capturedByCodeId[row.id] = new NetherStrategyNativeMechanic(
                row.id,
                sourceEffectType,
                triggers,
                target
            )
            {
                Scope = scope,
                // Current MNetherCodes evidence does not prove a selectable research-rate
                // overwrite. Keep the typed seam explicit and fail closed until an authoritative
                // native field/control-flow source is captured.
                ResearchRateOverwrite = NetherStrategyResearchRateOverwriteEvidence.NotPresent,
                Duration = duration,
                DurationKnown = durationKnown,
                Cap = cap,
                CapKnown = capKnown,
                AbilityEffect = abilityEffect,
                BuffStrategies = typedBuffStrategies,
                MasterEffectParameter1 = effectParam1,
                MasterEffectParameter2 = effectParam2,
                MasterEffectParameter3 = effectParam3,
                PartyCoverageKnown = code.PartyCoverageKnown,
                PartyCoverage = code.PartyCoverage,
                IsKnown = known,
                UnknownReason = unknown,
            };
        }
        mechanics = NetherStrategyNativeMechanicAssembler.AssembleOwnedCodes(
            codes,
            capturedByCodeId
        );
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// Captures the exact mechanic graph retained by one current native
    /// Project.Outgame.AbilityEffectModel. The caller has already bound the ability to its owning
    /// NetherPartyCharacterModel; Scope is therefore not reinterpreted as a second owner filter.
    /// </summary>
    internal static NetherStrategyPartyAbilityMechanic CapturePartyAbility(
        Project.IAbilityEffectData? ability,
        int level,
        int awakeningLevel,
        long effectId,
        Project.Ingame.BuffTypeStrategies? buffStrategyStore,
        string buffMapError
    )
    {
        string fallback = "party-ability-mechanic-unavailable:" + effectId;
        if (ability == null || effectId <= 0 || level < 0 || awakeningLevel < 0)
            return UnknownPartyAbilityMechanic(fallback);

        try
        {
            bool known = TryMapStrategyTriggers(
                ability.Situations,
                effectId,
                out IReadOnlyList<NetherStrategyTriggerEvidence> triggers,
                out string triggerError
            );
            string unknown = known ? string.Empty : triggerError;
            NetherStrategyTargetEvidence target = MapStrategyTarget(ability.Target);
            if (!target.IsKnown)
            {
                known = false;
                if (unknown.Length == 0)
                    unknown = target.UnknownReason;
            }

            object? effect = ability.GetAbilityEffect(level, awakeningLevel);
            NetherStrategyAbilityEffectEvidence abilityEffect;
            IReadOnlyList<NetherStrategyBuffEvidence> buffStrategies;
            if (effect == null)
            {
                known = false;
                if (unknown.Length == 0)
                    unknown = "party-ability-effect-level-unavailable:" + effectId;
                abilityEffect = UnknownStrategyAbilityEffect(unknown);
                buffStrategies = Array.Empty<NetherStrategyBuffEvidence>();
            }
            else
            {
                abilityEffect = MapStrategyAbilityEffect(effect);
                if (!abilityEffect.IsKnown)
                {
                    known = false;
                    if (unknown.Length == 0)
                        unknown = abilityEffect.UnknownReason;
                }
                if (!TryReadStrategyBuffTypes(
                        effect,
                        out IReadOnlyList<int> buffTypes,
                        out string buffTypeError
                    ))
                {
                    known = false;
                    if (unknown.Length == 0)
                        unknown = "party-ability-buff-type-evidence:"
                            + effectId + ":" + buffTypeError;
                    buffStrategies = Array.Empty<NetherStrategyBuffEvidence>();
                }
                else
                {
                    buffStrategies = buffTypes.Select(buffType =>
                        MapStrategyBuff(
                            effectId,
                            buffType,
                            buffStrategyStore,
                            buffMapError
                        )
                    ).ToArray();
                    NetherStrategyBuffEvidence? unknownBuff = buffStrategies.FirstOrDefault(
                        strategy => !strategy.IsKnown
                    );
                    if (unknownBuff != null)
                    {
                        known = false;
                        if (unknown.Length == 0)
                            unknown = unknownBuff.UnknownReason;
                    }
                }
            }

            return new NetherStrategyPartyAbilityMechanic(
                triggers,
                target,
                abilityEffect,
                buffStrategies
            )
            {
                IsKnown = known,
                UnknownReason = known
                    ? string.Empty
                    : string.IsNullOrWhiteSpace(unknown) ? fallback : unknown,
            };
        }
        catch (Exception ex)
        {
            return UnknownPartyAbilityMechanic(
                fallback + ":" + ex.GetType().Name
            );
        }
    }

    private static NetherStrategyPartyAbilityMechanic UnknownPartyAbilityMechanic(
        string reason
    ) => new(
        [UnknownStrategyTrigger(reason)],
        UnknownStrategyTarget(reason),
        UnknownStrategyAbilityEffect(reason),
        Array.Empty<NetherStrategyBuffEvidence>()
    )
    {
        IsKnown = false,
        UnknownReason = reason,
    };

    private static NetherCodeMasterEffectType MapStrategySourceEffectType(int raw) => raw switch
    {
        (int)NetherCodeMasterEffectType.NetherAbility => NetherCodeMasterEffectType.NetherAbility,
        (int)NetherCodeMasterEffectType.CommonAbility => NetherCodeMasterEffectType.CommonAbility,
        (int)NetherCodeMasterEffectType.ErosionAdditionUp => NetherCodeMasterEffectType.ErosionAdditionUp,
        (int)NetherCodeMasterEffectType.ErosionAdditionDown => NetherCodeMasterEffectType.ErosionAdditionDown,
        (int)NetherCodeMasterEffectType.ErosionRateUp => NetherCodeMasterEffectType.ErosionRateUp,
        (int)NetherCodeMasterEffectType.ErosionRateDown => NetherCodeMasterEffectType.ErosionRateDown,
        (int)NetherCodeMasterEffectType.ResearchPointBonus => NetherCodeMasterEffectType.ResearchPointBonus,
        _ => NetherCodeMasterEffectType.Unknown,
    };

    private static bool TryMapStrategyTriggers(
        object? rawSituations,
        long mechanicId,
        out IReadOnlyList<NetherStrategyTriggerEvidence> triggers,
        out string error
    )
    {
        if (!NetherRuntimeEnumerableReader.TryRead(rawSituations, out List<object> values, out string detail))
        {
            error = "ability-situations-enumeration:" + mechanicId + ":" + detail;
            triggers = new[] { UnknownStrategyTrigger(error) };
            return false;
        }
        if (values.Count == 0)
        {
            error = "ability-situations-empty:" + mechanicId;
            triggers = new[] { UnknownStrategyTrigger(error) };
            return false;
        }
        NetherStrategyTriggerCaptureResult captured =
            NetherStrategyNativeMechanicCaptureMapper.MapTriggers(
                mechanicId,
                values.Select(MapStrategyTrigger).ToArray()
            );
        if (!captured.IsKnown)
        {
            error = captured.UnknownReason;
            triggers = captured.Triggers;
            return false;
        }
        triggers = captured.Triggers;
        error = string.Empty;
        return true;
    }

    private static NetherStrategyTriggerEvidence MapStrategyTrigger(object source)
    {
        string identity = RuntimeTypeIdentifier(source);
        Project.BattleSituations.BattleSituationBase? native =
            TryCastNative<Project.BattleSituations.BattleSituationBase>(source);
        if (native == null)
            return UnknownStrategyTrigger("unsupported-ability-situation-type:" + identity);
        NetherStrategyNativeTriggerCapture subtype;
        if (TryCastNative<Project.BattleSituations.BattleSituationAboveErosion>(source) is { } aboveErosion)
        {
            subtype = KnownTriggerCapture(
                NetherStrategyTriggerKind.AboveErosion,
                NativeTypeIdentifier<Project.BattleSituations.BattleSituationAboveErosion>(),
                aboveErosion.Percent
            );
        }
        else if (TryCastNative<Project.BattleSituations.BattleSituationActionCount>(source) is { } actionCount)
        {
            subtype = KnownTriggerCapture(
                NetherStrategyTriggerKind.ActionCount,
                NativeTypeIdentifier<Project.BattleSituations.BattleSituationActionCount>(),
                actionCount.Count,
                (int)actionCount.SkillTypeFlag
            );
        }
        else if (TryCastNative<Project.BattleSituations.BattleSituationActivateForceChain>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ActivateForceChain, NativeTypeIdentifier<Project.BattleSituations.BattleSituationActivateForceChain>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationAvoidance>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.Avoidance, NativeTypeIdentifier<Project.BattleSituations.BattleSituationAvoidance>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationBattleFinish>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.BattleFinish, NativeTypeIdentifier<Project.BattleSituations.BattleSituationBattleFinish>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationBelowErosion>(source) is { } belowErosion)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.BelowErosion, NativeTypeIdentifier<Project.BattleSituations.BattleSituationBelowErosion>(), belowErosion.Percent);
        else if (TryCastNative<Project.BattleSituations.BattleSituationBelowHp>(source) is { } belowHp)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.BelowHp, NativeTypeIdentifier<Project.BattleSituations.BattleSituationBelowHp>(), belowHp.HpThreshold);
        else if (TryCastNative<Project.BattleSituations.BattleSituationBuiltIn>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.BuiltIn, NativeTypeIdentifier<Project.BattleSituations.BattleSituationBuiltIn>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationCritical>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.Critical, NativeTypeIdentifier<Project.BattleSituations.BattleSituationCritical>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationDeadEnemy>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.DeadEnemy, NativeTypeIdentifier<Project.BattleSituations.BattleSituationDeadEnemy>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationDestroyEnemy>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.DestroyEnemy, NativeTypeIdentifier<Project.BattleSituations.BattleSituationDestroyEnemy>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationDuration>(source) is { } duration)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.Duration, NativeTypeIdentifier<Project.BattleSituations.BattleSituationDuration>(), duration.MilliSec);
        else if (TryCastNative<Project.BattleSituations.BattleSituationExceedHp>(source) is { } exceedHp)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ExceedHp, NativeTypeIdentifier<Project.BattleSituations.BattleSituationExceedHp>(), exceedHp.HpThreshold);
        else if (TryCastNative<Project.BattleSituations.BattleSituationGameStart>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.GameStart, NativeTypeIdentifier<Project.BattleSituations.BattleSituationGameStart>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationGiveDamage>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.GiveDamage, NativeTypeIdentifier<Project.BattleSituations.BattleSituationGiveDamage>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationGiveRecovery>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.GiveRecovery, NativeTypeIdentifier<Project.BattleSituations.BattleSituationGiveRecovery>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationImmediateExecution>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ImmediateExecution, NativeTypeIdentifier<Project.BattleSituations.BattleSituationImmediateExecution>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationOreMining>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.OreMining, NativeTypeIdentifier<Project.BattleSituations.BattleSituationOreMining>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationOtherAllyActivateActionSkill>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.OtherAllyActivateActionSkill, NativeTypeIdentifier<Project.BattleSituations.BattleSituationOtherAllyActivateActionSkill>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationReceiveAbnormal>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ReceiveAbnormal, NativeTypeIdentifier<Project.BattleSituations.BattleSituationReceiveAbnormal>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationReceiveBuff>(source) is { } receiveBuff)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ReceiveBuff, NativeTypeIdentifier<Project.BattleSituations.BattleSituationReceiveBuff>(), (int)receiveBuff.BuffType, receiveBuff.StackCount);
        else if (TryCastNative<Project.BattleSituations.BattleSituationReceiveDamage>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ReceiveDamage, NativeTypeIdentifier<Project.BattleSituations.BattleSituationReceiveDamage>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationReceiveRecovery>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ReceiveRecovery, NativeTypeIdentifier<Project.BattleSituations.BattleSituationReceiveRecovery>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationServantSummonExist>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ServantSummonExist, NativeTypeIdentifier<Project.BattleSituations.BattleSituationServantSummonExist>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationServantSummonLeave>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.ServantSummonLeave, NativeTypeIdentifier<Project.BattleSituations.BattleSituationServantSummonLeave>());
        else if (TryCastNative<Project.BattleSituations.BattleSituationSpendBuff>(source) is { } spendBuff)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.SpendBuff, NativeTypeIdentifier<Project.BattleSituations.BattleSituationSpendBuff>(), (int)spendBuff.BuffType);
        else if (TryCastNative<Project.BattleSituations.BattleSituationStartBattle>(source) != null)
            subtype = KnownTriggerCapture(NetherStrategyTriggerKind.StartBattle, NativeTypeIdentifier<Project.BattleSituations.BattleSituationStartBattle>());
        else
        {
            subtype = new NetherStrategyNativeTriggerCapture(NetherStrategyTriggerKind.Unknown, identity)
            {
                UnknownReason = "unsupported-ability-situation-type:" + identity,
            };
        }
        return NetherStrategyNativeMechanicCaptureMapper.MapTrigger(
            CaptureStrategyTriggerControl(native, subtype)
        );
    }

    private static NetherStrategyNativeTriggerCapture KnownTriggerCapture(
        NetherStrategyTriggerKind kind,
        string identity,
        int parameter1 = 0,
        int parameter2 = 0,
        int parameter3 = 0
    ) => new(kind, identity)
    {
        Parameter1 = parameter1,
        Parameter2 = parameter2,
        Parameter3 = parameter3,
        ParametersKnown = true,
    };

    private static NetherStrategyNativeTriggerCapture CaptureStrategyTriggerControl(
        Project.BattleSituations.BattleSituationBase source,
        NetherStrategyNativeTriggerCapture capture
    )
    {
        NetherStrategyTriggerProbabilityType probabilityType = source._probabilityType switch
        {
            Project.BattleSituations.BattleSituationBase.ProbabilityType.Fixed =>
                NetherStrategyTriggerProbabilityType.Fixed,
            Project.BattleSituations.BattleSituationBase.ProbabilityType.AbilityLevel =>
                NetherStrategyTriggerProbabilityType.AbilityLevel,
            _ => NetherStrategyTriggerProbabilityType.Unknown,
        };
        IReadOnlyList<int> levelProbability = Array.Empty<int>();
        string unknown = probabilityType == NetherStrategyTriggerProbabilityType.Unknown
            ? "unsupported-trigger-probability-type:" + (int)source._probabilityType
            : string.Empty;
        if (probabilityType == NetherStrategyTriggerProbabilityType.AbilityLevel)
        {
            Project.BattleSituations.BattleSituationBase.LevelBasedProbability? levels =
                source._levelBasedProbability;
            if (levels == null)
                unknown = "level-based-trigger-probability-unavailable:" + capture.NativeTypeIdentity;
            else
            {
                levelProbability =
                [
                    levels._level1,
                    levels._level2,
                    levels._level3,
                    levels._level4,
                    levels._level5,
                    levels._level6,
                    levels._level7,
                    levels._level8,
                    levels._level9,
                    levels._level10,
                ];
            }
        }

        NetherStrategyExecuteCountLimitEvidence? limit =
            MapStrategyExecuteCountLimit(source._executeCountLimit, out string limitError);
        if (unknown.Length == 0 && limitError.Length > 0)
            unknown = limitError;
        IReadOnlyList<NetherStrategySituationCostEvidence> costs =
            MapStrategySituationCosts(source._situationCost, out string costError);
        if (unknown.Length == 0 && costError.Length > 0)
            unknown = costError;
        return capture with
        {
            ProbabilityType = probabilityType,
            FixedProbabilityPermille = source._probabilityPerMille,
            LevelProbabilityPermille = levelProbability,
            ExecuteCountLimit = limit,
            SituationCosts = costs,
            ControlRelationshipsKnown = unknown.Length == 0,
            ControlUnknownReason = unknown,
        };
    }

    private static NetherStrategyExecuteCountLimitEvidence MapStrategyExecuteCountLimit(
        Project.BattleSituations.SituationLimits.ExecuteCountLimit? wrapper,
        out string error
    )
    {
        error = string.Empty;
        if (wrapper?._executeCountLimit == null)
        {
            return new NetherStrategyExecuteCountLimitEvidence(
                NetherStrategyExecuteCountLimitKind.None,
                string.Empty,
                0,
                0,
                Array.Empty<int>()
            );
        }
        Project.BattleSituations.SituationLimits.IExecuteCountLimitLogicFactory factory =
            wrapper._executeCountLimit;
        Project.BattleSituations.SituationLimits.ExecuteCountLimitBattleParameter? battle =
            factory.TryCast<Project.BattleSituations.SituationLimits.ExecuteCountLimitBattleParameter>();
        if (battle != null)
        {
            return MapStrategyExecuteCountLimitParameter(
                NetherStrategyExecuteCountLimitKind.Battle,
                battle._valueType,
                battle._countLimit,
                battle._levelBased,
                RuntimeTypeIdentifier(factory),
                out error
            );
        }
        Project.BattleSituations.SituationLimits.ExecuteCountLimitQuestParameter? quest =
            factory.TryCast<Project.BattleSituations.SituationLimits.ExecuteCountLimitQuestParameter>();
        if (quest != null)
        {
            return MapStrategyExecuteCountLimitParameter(
                NetherStrategyExecuteCountLimitKind.Quest,
                quest._valueType,
                quest._countLimit,
                quest._levelBased,
                RuntimeTypeIdentifier(factory),
                out error
            );
        }
        error = "unsupported-trigger-execute-count-limit:" + RuntimeTypeIdentifier(factory);
        return new NetherStrategyExecuteCountLimitEvidence(
            NetherStrategyExecuteCountLimitKind.Unknown,
            RuntimeTypeIdentifier(factory),
            0,
            0,
            Array.Empty<int>()
        )
        {
            IsKnown = false,
            UnknownReason = error,
        };
    }

    private static NetherStrategyExecuteCountLimitEvidence MapStrategyExecuteCountLimitParameter(
        NetherStrategyExecuteCountLimitKind kind,
        Project.BattleSituations.SituationLimits.ExecuteCountLimit.ValueType valueType,
        Project.BattleSituations.SituationLimits.LevelBasedExecuteCountLimit.LevelParameter? fixedValue,
        Project.BattleSituations.SituationLimits.LevelBasedExecuteCountLimit? levelBased,
        string identity,
        out string error
    )
    {
        int rawValueType = (int)valueType;
        int fixedCount = fixedValue?._countLimit ?? 0;
        IReadOnlyList<int> levels = Array.Empty<int>();
        error = string.Empty;
        if (valueType == Project.BattleSituations.SituationLimits.ExecuteCountLimit.ValueType.Fixed)
        {
            if (fixedValue == null)
                error = "fixed-trigger-execute-count-limit-unavailable:" + identity;
        }
        else if (valueType == Project.BattleSituations.SituationLimits.ExecuteCountLimit.ValueType.AbilityLevel)
        {
            if (levelBased == null
                || levelBased._level1 == null || levelBased._level2 == null
                || levelBased._level3 == null || levelBased._level4 == null
                || levelBased._level5 == null || levelBased._level6 == null
                || levelBased._level7 == null || levelBased._level8 == null
                || levelBased._level9 == null || levelBased._level10 == null)
            {
                error = "level-trigger-execute-count-limit-unavailable:" + identity;
            }
            else
            {
                levels =
                [
                    levelBased._level1._countLimit,
                    levelBased._level2._countLimit,
                    levelBased._level3._countLimit,
                    levelBased._level4._countLimit,
                    levelBased._level5._countLimit,
                    levelBased._level6._countLimit,
                    levelBased._level7._countLimit,
                    levelBased._level8._countLimit,
                    levelBased._level9._countLimit,
                    levelBased._level10._countLimit,
                ];
            }
        }
        else
            error = "unsupported-trigger-execute-count-value-type:" + rawValueType;
        return new NetherStrategyExecuteCountLimitEvidence(
            kind,
            identity,
            rawValueType,
            fixedCount,
            levels
        )
        {
            IsKnown = error.Length == 0,
            UnknownReason = error,
        };
    }

    private static IReadOnlyList<NetherStrategySituationCostEvidence> MapStrategySituationCosts(
        Project.BattleSituations.SituationCosts.SituationCost? wrapper,
        out string error
    )
    {
        error = string.Empty;
        if (wrapper?.SituationCosts == null)
            return Array.Empty<NetherStrategySituationCostEvidence>();
        if (!NetherRuntimeEnumerableReader.TryRead(
                wrapper.SituationCosts,
                out List<object> values,
                out string detail
            ))
        {
            error = "trigger-situation-cost-enumeration:" + detail;
            return Array.Empty<NetherStrategySituationCostEvidence>();
        }
        var costs = new List<NetherStrategySituationCostEvidence>(values.Count);
        foreach (object raw in values)
        {
            if (raw is not Il2CppObjectBase nativeRaw)
            {
                error = "invalid-trigger-situation-cost-runtime-value:" + RuntimeTypeIdentifier(raw);
                return costs;
            }
            Project.BattleSituations.SituationCosts.SituationCostParameterBuffStack? fixedCost =
                nativeRaw.TryCast<Project.BattleSituations.SituationCosts.SituationCostParameterBuffStack>();
            if (fixedCost != null)
            {
                costs.Add(new NetherStrategySituationCostEvidence(
                    NetherStrategySituationCostKind.BuffStack,
                    RuntimeTypeIdentifier(raw),
                    (int)fixedCost._buffType,
                    fixedCost._stack,
                    Array.Empty<int>()
                ));
                continue;
            }
            Project.BattleSituations.SituationCosts.SituationCostParameterBuffStackPerLevel? perLevel =
                nativeRaw.TryCast<Project.BattleSituations.SituationCosts.SituationCostParameterBuffStackPerLevel>();
            if (perLevel != null
                && perLevel._level1 != null && perLevel._level2 != null
                && perLevel._level3 != null && perLevel._level4 != null
                && perLevel._level5 != null && perLevel._level6 != null
                && perLevel._level7 != null && perLevel._level8 != null
                && perLevel._level9 != null && perLevel._level10 != null)
            {
                Project.BattleSituations.SituationCosts.SituationCostParameterBuffStack[] levels =
                [
                    perLevel._level1,
                    perLevel._level2,
                    perLevel._level3,
                    perLevel._level4,
                    perLevel._level5,
                    perLevel._level6,
                    perLevel._level7,
                    perLevel._level8,
                    perLevel._level9,
                    perLevel._level10,
                ];
                costs.Add(new NetherStrategySituationCostEvidence(
                    NetherStrategySituationCostKind.BuffStackPerLevel,
                    RuntimeTypeIdentifier(raw),
                    0,
                    0,
                    levels.Select(level => level._stack).ToArray()
                )
                {
                    LevelBuffTypes = levels.Select(level => (int)level._buffType).ToArray(),
                });
                continue;
            }
            error = perLevel != null
                ? "level-trigger-situation-cost-unavailable:" + RuntimeTypeIdentifier(raw)
                : "unsupported-trigger-situation-cost:" + RuntimeTypeIdentifier(raw);
            costs.Add(new NetherStrategySituationCostEvidence(
                NetherStrategySituationCostKind.Unknown,
                RuntimeTypeIdentifier(raw),
                0,
                0,
                Array.Empty<int>()
            )
            {
                IsKnown = false,
                UnknownReason = error,
            });
            return costs;
        }
        return costs;
    }

    private static NetherStrategyTriggerEvidence UnknownStrategyTrigger(string reason) =>
        new(NetherStrategyTriggerKind.Unknown)
        {
            ParametersKnown = false,
            UnknownReason = reason,
            NativeTypeIdentity = reason.StartsWith("unsupported-ability-situation-type:", StringComparison.Ordinal)
                ? reason["unsupported-ability-situation-type:".Length..]
                : string.Empty,
            ControlRelationships = NetherStrategyTriggerControlEvidence.Unknown(reason),
        };

    private static NetherStrategyTargetEvidence MapStrategyTarget(object? source)
    {
        if (source == null)
            return UnknownStrategyTarget("ability-target-unavailable");
        string identity = RuntimeTypeIdentifier(source);
        NetherStrategyTargetKind kind;
        if (TryCastNative<Project.AbilityTarget.AbilityTargetAction>(source) != null)
        {
            kind = NetherStrategyTargetKind.Action;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetAction>();
        }
        else if (TryCastNative<Project.AbilityTarget.AbilityTargetFriend>(source) != null)
        {
            kind = NetherStrategyTargetKind.Friend;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetFriend>();
        }
        else if (TryCastNative<Project.AbilityTarget.AbilityTargetOpponent>(source) != null)
        {
            kind = NetherStrategyTargetKind.Opponent;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetOpponent>();
        }
        else if (TryCastNative<Project.AbilityTarget.AbilityTargetSelf>(source) != null)
        {
            kind = NetherStrategyTargetKind.Self;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetSelf>();
        }
        else if (TryCastNative<Project.AbilityTarget.AbilityTargetSucceedAttack>(source) != null)
        {
            kind = NetherStrategyTargetKind.SucceedAttack;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetSucceedAttack>();
        }
        else if (TryCastNative<Project.AbilityTarget.AbilityTargetSucceedRecover>(source) != null)
        {
            kind = NetherStrategyTargetKind.SucceedRecover;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetSucceedRecover>();
        }
        else if (TryCastNative<Project.AbilityTarget.AbilityTargetTemplate>(source) != null)
        {
            kind = NetherStrategyTargetKind.Template;
            identity = NativeTypeIdentifier<Project.AbilityTarget.AbilityTargetTemplate>();
        }
        else
            kind = NetherStrategyTargetKind.Unknown;
        if (kind == NetherStrategyTargetKind.Unknown)
            return UnknownStrategyTarget("unsupported-ability-target-type:" + identity);
        Project.AbilityTarget.AbilityTargetGroupBase? group =
            TryCastNative<Project.AbilityTarget.AbilityTargetGroupBase>(source);
        if (group != null)
        {
            IReadOnlyList<NetherStrategyBuffType> requiredBuffs =
                Array.Empty<NetherStrategyBuffType>();
            string requiredBuffError = string.Empty;
            if (group._buffs != null)
            {
                if (!NetherRuntimeEnumerableReader.TryRead(
                        group._buffs,
                        out List<object> rawBuffs,
                        out string enumerationError
                    ))
                {
                    requiredBuffError = "ability-target-required-buffs-enumeration:"
                        + enumerationError;
                }
                else
                {
                    var mappedBuffs = new List<NetherStrategyBuffType>(rawBuffs.Count);
                    foreach (object raw in rawBuffs)
                    {
                        if (!TryConvertInt32(raw, out int rawBuffType) || rawBuffType <= 0)
                        {
                            requiredBuffError = "invalid-ability-target-required-buff";
                            break;
                        }
                        mappedBuffs.Add(new NetherStrategyBuffType(rawBuffType));
                    }
                    requiredBuffs = mappedBuffs;
                }
            }
            int elementFlags = (int)group._elementTypeFlag;
            int positionFlags = (int)group._partyPositionFlag;
            int unionFlags = (int)group._unionTypeFlag;
            int jobGroupFlags = (int)group._jobGroupFlag;
            int jobSpeciesFlags = (int)group._jobSpeciesFlag;
            int characterSizeFlags = (int)group._charaSizeFlag;
            int searchType = (int)group._searchType;
            bool flagsKnown = HasOnlyBroadFlagBits(elementFlags, 0x7e)
                && HasOnlyBroadFlagBits(positionFlags, 0x0e)
                && HasOnlyBroadFlagBits(unionFlags, 0x3e)
                && HasOnlyBroadFlagBits(jobGroupFlags, 0x00ff_ffff)
                && HasOnlyBroadFlagBits(jobSpeciesFlags, 0x7e)
                && HasOnlyBroadFlagBits(characterSizeFlags, 0x1e);
            bool selectionKnown = searchType is 0 or 1 or 2 or 11
                && group._randomNum >= 0
                && group._nearestNum >= 0
                && group._currentHpLeastNum >= 0;
            bool parametersKnown = flagsKnown
                && selectionKnown
                && requiredBuffError.Length == 0;
            string unknownReason = !flagsKnown
                ? "ability-target-unknown-native-flag-bits:" + identity
                : !selectionKnown
                    ? "ability-target-unknown-native-search-parameters:" + identity
                    : requiredBuffError;
            return new NetherStrategyTargetEvidence(kind)
            {
                IgnoreDeadUnit = group._ignoreDeadUnit,
                ElementTypeFlags = elementFlags,
                PartyPositionFlags = (NetherPartyPositionFlags)positionFlags,
                UnionTypeFlags = unionFlags,
                JobGroupFlags = jobGroupFlags,
                JobSpeciesFlags = jobSpeciesFlags,
                CharacterSizeFlags = characterSizeFlags,
                RequiredBuffTypes = requiredBuffs,
                SearchType = searchType,
                RandomCount = group._randomNum,
                NearestCount = group._nearestNum,
                CurrentHpLeastCount = group._currentHpLeastNum,
                ParametersKnown = parametersKnown,
                NativeTypeIdentity = identity,
                UnknownReason = parametersKnown ? string.Empty : unknownReason,
            };
        }
        return new NetherStrategyTargetEvidence(kind)
        {
            ParametersKnown = true,
            NativeTypeIdentity = identity,
        };
    }

    private static NetherStrategyTargetEvidence UnknownStrategyTarget(string reason) =>
        new(NetherStrategyTargetKind.Unknown)
        {
            UnknownReason = reason,
            NativeTypeIdentity = reason.StartsWith("unsupported-ability-target-type:", StringComparison.Ordinal)
                ? reason["unsupported-ability-target-type:".Length..]
                : string.Empty,
        };

    private static NetherStrategyAbilityScopeEvidence MapStrategyScope(object? source)
    {
        if (source == null)
        {
            return UnknownStrategyScope(
                string.Empty,
                "ability-scope-unavailable"
            );
        }

        string identity = RuntimeTypeIdentifier(source);
        Project.Ingame.AbilityScope.AbilityScopePlayerSide? playerSide =
            TryCastNative<Project.Ingame.AbilityScope.AbilityScopePlayerSide>(source);
        if (playerSide == null)
        {
            Project.Ingame.AbilityScope.AbilityScopeEnemySide? enemySide =
                TryCastNative<Project.Ingame.AbilityScope.AbilityScopeEnemySide>(source);
            if (enemySide == null)
            {
                return UnknownStrategyScope(
                    identity,
                    "unsupported-ability-scope-type:" + identity
                );
            }

            identity = NativeTypeIdentifier<Project.Ingame.AbilityScope.AbilityScopeEnemySide>();
            int enemyElementFlags = (int)enemySide._elementType;
            int enemyPositionFlags = (int)enemySide._partyPosition;
            int enemyJobGroupFlags = (int)enemySide._jobGroupFlag;
            int enemyJobSpeciesFlags = (int)enemySide._jobSpeciesFlag;
            int enemyWeaponFlags = (int)enemySide._weaponTypeFlag;
            int enemySizeFlags = (int)enemySide._charaSizeFlag;
            bool enemyFlagsKnown = HasOnlyScopeFlagBits(enemyElementFlags, 0x7e)
                && HasOnlyScopeFlagBits(enemyPositionFlags, 0x0e)
                && HasOnlyScopeFlagBits(enemyJobGroupFlags, 0x00ff_ffff)
                && HasOnlyScopeFlagBits(enemyJobSpeciesFlags, 0x7e)
                && HasOnlyScopeFlagBits(enemyWeaponFlags, 0xff)
                && HasOnlyScopeFlagBits(enemySizeFlags, 0x1e);
            return new NetherStrategyAbilityScopeEvidence(
                NetherStrategyAbilityScopeKind.EnemySide
            )
            {
                IgnoreDeadUnit = enemySide._ignoreDeadUnit,
                ElementTypeFlags = enemyElementFlags,
                PartyPositionFlags = enemyPositionFlags,
                JobGroupFlags = enemyJobGroupFlags,
                JobSpeciesFlags = enemyJobSpeciesFlags,
                ParametersKnown = enemyFlagsKnown,
                NativeTypeIdentity = identity,
                UnknownReason = enemyFlagsKnown
                    ? string.Empty
                    : "ability-scope-unknown-native-flag-bits:" + identity,
            };
        }

        identity = NativeTypeIdentifier<Project.Ingame.AbilityScope.AbilityScopePlayerSide>();
        int elementFlags = (int)playerSide._elementType;
        int manaFlags = (int)playerSide._manaType;
        int positionFlags = (int)playerSide._partyPosition;
        int unionFlags = (int)playerSide._unionType;
        int jobGroupFlags = (int)playerSide._jobGroupFlag;
        int jobSpeciesFlags = (int)playerSide._jobSpeciesFlag;
        bool flagsKnown = HasOnlyScopeFlagBits(elementFlags, 0x7e)
            && HasOnlyScopeFlagBits(manaFlags, 0x0c)
            && HasOnlyScopeFlagBits(positionFlags, 0x0e)
            && HasOnlyScopeFlagBits(unionFlags, 0x3e)
            && HasOnlyScopeFlagBits(jobGroupFlags, 0x00ff_ffff)
            && HasOnlyScopeFlagBits(jobSpeciesFlags, 0x7e);
        return new NetherStrategyAbilityScopeEvidence(
            NetherStrategyAbilityScopeKind.PlayerSide
        )
        {
            IgnoreDeadUnit = playerSide._ignoreDeadUnit,
            ElementTypeFlags = elementFlags,
            ManaTypeFlags = manaFlags,
            PartyPositionFlags = positionFlags,
            UnionTypeFlags = unionFlags,
            JobGroupFlags = jobGroupFlags,
            JobSpeciesFlags = jobSpeciesFlags,
            ParametersKnown = flagsKnown,
            NativeTypeIdentity = identity,
            UnknownReason = flagsKnown
                ? string.Empty
                : "ability-scope-unknown-native-flag-bits:" + identity,
        };
    }

    private static NetherStrategyAbilityScopeEvidence UnknownStrategyScope(
        string identity,
        string reason
    ) => new(NetherStrategyAbilityScopeKind.Unknown)
    {
        ParametersKnown = false,
        NativeTypeIdentity = identity,
        UnknownReason = reason,
    };

    private static NetherStrategyAbilityEffectEvidence MapStrategyAbilityEffect(object source)
    {
        string identity = RuntimeTypeIdentifier(source);
        NetherStrategyNativeAbilityEffectCapture capture;
        if (TryCastNative<Project.AbilityEffect.AbilityEffectAbnormalApply>(source) is { } abnormalApply)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectAbnormalApply>();
            capture = MapStrategyAbnormalApply(abnormalApply, identity);
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectAbnormalRecovery>(source) is { } abnormalRecovery)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectAbnormalRecovery>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.AbnormalRecovery,
                identity
            )
            {
                AbnormalType = (int)abnormalRecovery.AbnormalType,
                AbnormalLevel = abnormalRecovery.Level,
                ParametersKnown = true,
            };
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectActionPatternChange>(source) != null)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectActionPatternChange>();
            capture = UnsupportedStrategyEffectParameters(
                NetherStrategyAbilityEffectKind.ActionPatternChange,
                identity
            );
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectAppendSkill>(source) != null)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectAppendSkill>();
            capture = UnsupportedStrategyEffectParameters(
                NetherStrategyAbilityEffectKind.AppendSkill,
                identity
            );
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectChargeMana>(source) is { } chargeMana)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectChargeMana>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.ChargeMana,
                identity
            )
            {
                ManaEnergy = chargeMana.Energy,
                ParametersKnown = true,
            };
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectErosionLinkedBuff>(source) is { } erosionLinked)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectErosionLinkedBuff>();
            capture = MapStrategyErosionLinkedBuff(erosionLinked, identity);
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectHpLinkedBuff>(source) is { } hpLinked)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectHpLinkedBuff>();
            capture = MapStrategyHpLinkedBuff(hpLinked, identity);
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectParameterBuff>(source) is { } parameterBuff)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectParameterBuff>();
            capture = MapStrategyParameterBuff(parameterBuff, identity);
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectPassiveBuff>(source) is { } passiveBuff)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectPassiveBuff>();
            capture = MapStrategyPassiveBuff(passiveBuff, identity);
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectRecoverHp>(source) is { } recoverHp)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectRecoverHp>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.RecoverHp,
                identity
            )
            {
                RecoverHpHealType = (int)recoverHp.HealType,
                RecoverHpFixedValue = recoverHp.FixedValue,
                RecoverHpStatusSourceType = (int)recoverHp.StatusSourceType,
                RecoverHpRatePermille = recoverHp.RatePerMille,
                RecoverHpMaxHeal = recoverHp.MaxHeal,
                ParametersKnown = true,
            };
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectSkillCharge>(source) is { } skillCharge)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectSkillCharge>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.SkillCharge,
                identity
            )
            {
                SkillChargePermille = skillCharge.ChargePermille,
                ParametersKnown = true,
            };
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectStackLinkedBuff>(source) is { } stackLinked)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectStackLinkedBuff>();
            capture = MapStrategyStackLinkedBuff(stackLinked, identity);
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectStageFieldManaGainDown>(source) is { } manaGainDown)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectStageFieldManaGainDown>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.StageFieldManaGainDown,
                identity
            )
            {
                StageFieldReductionPermille = manaGainDown.ReductionPermille,
                StageFieldManaGainSourceFlags = (int)manaGainDown.TargetSources,
                ParametersKnown = true,
            };
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectSummonParameterAdditionRate>(source) is { } summonRate)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectSummonParameterAdditionRate>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.SummonParameterAdditionRate,
                identity
            )
            {
                SummonParameterAdditionRatePermille = summonRate.GetParameterAdditionRatePermille(),
                ParametersKnown = true,
            };
        }
        else if (TryCastNative<Project.AbilityEffect.AbilityEffectTemplate>(source) != null)
        {
            identity = NativeTypeIdentifier<Project.AbilityEffect.AbilityEffectTemplate>();
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.Template,
                identity
            )
            {
                ParametersKnown = true,
            };
        }
        else
        {
            capture = new NetherStrategyNativeAbilityEffectCapture(
                NetherStrategyAbilityEffectKind.Unknown,
                identity
            )
            {
                ParameterUnknownReason = "unsupported-ability-effect-type:" + identity,
            };
        }
        return NetherStrategyNativeMechanicCaptureMapper.MapAbilityEffect(capture);
    }

    private static NetherStrategyNativeAbilityEffectCapture MapStrategyAbnormalApply(
        Project.AbilityEffect.AbilityEffectAbnormalApply value,
        string identity
    )
    {
        Project.ValuePermille? probability = value.ApplyProbability;
        return new NetherStrategyNativeAbilityEffectCapture(
            NetherStrategyAbilityEffectKind.AbnormalApply,
            identity
        )
        {
            AbnormalType = (int)value.AbnormalType,
            AbnormalApplyProbabilityPermille = probability?.Value ?? 0,
            AbnormalDurationSeconds = value.Duration,
            ParametersKnown = probability != null,
            ParameterUnknownReason = probability == null
                ? "abnormal-apply-probability-unavailable:" + identity
                : string.Empty,
        };
    }

    private static NetherStrategyNativeAbilityEffectCapture MapStrategyErosionLinkedBuff(
        Project.AbilityEffect.AbilityEffectErosionLinkedBuff value,
        string identity
    )
    {
        if (value.Min?.Effect == null || value.Max?.Effect == null)
        {
            return UnknownStrategyEffectParameters(
                NetherStrategyAbilityEffectKind.ErosionLinkedBuff,
                identity,
                "erosion-linked-buff-parameter-unavailable"
            );
        }
        NetherStrategyNativeBuffParameterCapture min = MapStrategyBuffParameter(value.Min.Effect);
        NetherStrategyNativeBuffParameterCapture max = MapStrategyBuffParameter(value.Max.Effect);
        string error = !min.IsKnown ? min.UnknownReason : !max.IsKnown ? max.UnknownReason : string.Empty;
        return new NetherStrategyNativeAbilityEffectCapture(
            NetherStrategyAbilityEffectKind.ErosionLinkedBuff,
            identity
        )
        {
            MinLinkedBuff = new NetherStrategyLinkedBuffThresholdCapture(value.Min.PerMille, min),
            MaxLinkedBuff = new NetherStrategyLinkedBuffThresholdCapture(value.Max.PerMille, max),
            ParametersKnown = error.Length == 0,
            ParameterUnknownReason = error,
        };
    }

    private static NetherStrategyNativeAbilityEffectCapture MapStrategyHpLinkedBuff(
        Project.AbilityEffect.AbilityEffectHpLinkedBuff value,
        string identity
    )
    {
        if (value.Min?.Effect == null || value.Max?.Effect == null)
        {
            return UnknownStrategyEffectParameters(
                NetherStrategyAbilityEffectKind.HpLinkedBuff,
                identity,
                "hp-linked-buff-parameter-unavailable"
            );
        }
        NetherStrategyNativeBuffParameterCapture min = MapStrategyBuffParameter(value.Min.Effect);
        NetherStrategyNativeBuffParameterCapture max = MapStrategyBuffParameter(value.Max.Effect);
        string error = !min.IsKnown ? min.UnknownReason : !max.IsKnown ? max.UnknownReason : string.Empty;
        return new NetherStrategyNativeAbilityEffectCapture(
            NetherStrategyAbilityEffectKind.HpLinkedBuff,
            identity
        )
        {
            MinLinkedBuff = new NetherStrategyLinkedBuffThresholdCapture(value.Min.PerMille, min),
            MaxLinkedBuff = new NetherStrategyLinkedBuffThresholdCapture(value.Max.PerMille, max),
            ParametersKnown = error.Length == 0,
            ParameterUnknownReason = error,
        };
    }

    private static NetherStrategyNativeAbilityEffectCapture MapStrategyParameterBuff(
        Project.AbilityEffect.AbilityEffectParameterBuff value,
        string identity
    )
    {
        bool mapped = TryMapStrategyBuffParameters(
            value.Buffs,
            out IReadOnlyList<NetherStrategyNativeBuffParameterCapture> parameters,
            out string error
        );
        return new NetherStrategyNativeAbilityEffectCapture(
            NetherStrategyAbilityEffectKind.ParameterBuff,
            identity
        )
        {
            BuffParameters = parameters,
            EndSituationCondition = value.EndSituation == null
                ? 0
                : (int)value.EndSituation.situation,
            EndSituationValue = value.EndSituation?.value ?? 0,
            EndSituationKnown = value.EndSituation != null,
            ParametersKnown = mapped && value.EndSituation != null,
            ParameterUnknownReason = !mapped
                ? error
                : value.EndSituation == null
                    ? "parameter-buff-end-situation-unavailable:" + identity
                    : string.Empty,
        };
    }

    private static NetherStrategyNativeAbilityEffectCapture MapStrategyPassiveBuff(
        Project.AbilityEffect.AbilityEffectPassiveBuff value,
        string identity
    )
    {
        bool parametersMapped = TryMapStrategyBuffParameters(
            value.Buffs,
            out IReadOnlyList<NetherStrategyNativeBuffParameterCapture> parameters,
            out string parameterError
        );
        bool conditionsMapped = TryMapStrategyBuffConditions(
            value.Conditions,
            out IReadOnlyList<NetherStrategyBuffConditionEvidence> conditions,
            out string conditionError
        );
        return new NetherStrategyNativeAbilityEffectCapture(
            NetherStrategyAbilityEffectKind.PassiveBuff,
            identity
        )
        {
            BuffParameters = parameters,
            Conditions = conditions,
            ParametersKnown = parametersMapped && conditionsMapped,
            ParameterUnknownReason = !parametersMapped ? parameterError : conditionError,
        };
    }

    private static NetherStrategyNativeAbilityEffectCapture MapStrategyStackLinkedBuff(
        Project.AbilityEffect.AbilityEffectStackLinkedBuff value,
        string identity
    )
    {
        bool parametersMapped = TryMapStrategyBuffParameters(
            value.Buffs,
            out IReadOnlyList<NetherStrategyNativeBuffParameterCapture> parameters,
            out string parameterError
        );
        bool conditionsMapped = TryMapStrategyBuffConditions(
            value.Conditions,
            out IReadOnlyList<NetherStrategyBuffConditionEvidence> conditions,
            out string conditionError
        );
        int linkedBuffType = (int)value.LinkedBuffType;
        string linkedError = linkedBuffType > 0
            ? string.Empty
            : "invalid-stack-linked-buff-type:" + linkedBuffType;
        return new NetherStrategyNativeAbilityEffectCapture(
            NetherStrategyAbilityEffectKind.StackLinkedBuff,
            identity
        )
        {
            BuffParameters = parameters,
            Conditions = conditions,
            LinkedBuffType = new NetherStrategyBuffType(linkedBuffType),
            LinkedBuffTypeKnown = linkedError.Length == 0,
            ParametersKnown = parametersMapped && conditionsMapped && linkedError.Length == 0,
            ParameterUnknownReason = !parametersMapped
                ? parameterError
                : !conditionsMapped
                    ? conditionError
                    : linkedError,
        };
    }

    private static NetherStrategyNativeAbilityEffectCapture UnsupportedStrategyEffectParameters(
        NetherStrategyAbilityEffectKind kind,
        string identity
    ) => UnknownStrategyEffectParameters(
        kind,
        identity,
        "unsupported-ability-effect-parameter-relationship:" + identity
    );

    private static NetherStrategyNativeAbilityEffectCapture UnknownStrategyEffectParameters(
        NetherStrategyAbilityEffectKind kind,
        string identity,
        string reason
    ) => new(kind, identity)
    {
        ParameterUnknownReason = reason,
    };

    private static bool TryMapStrategyBuffParameters(
        object? source,
        out IReadOnlyList<NetherStrategyNativeBuffParameterCapture> parameters,
        out string error,
        int depth = 0
    )
    {
        if (depth > 4)
        {
            parameters = Array.Empty<NetherStrategyNativeBuffParameterCapture>();
            error = "buff-parameter-nesting-depth-exceeded";
            return false;
        }
        if (!NetherRuntimeEnumerableReader.TryRead(source, out List<object> values, out string detail))
        {
            parameters = Array.Empty<NetherStrategyNativeBuffParameterCapture>();
            error = "buff-parameter-enumeration:" + detail;
            return false;
        }
        var mapped = new List<NetherStrategyNativeBuffParameterCapture>(values.Count);
        foreach (object raw in values)
        {
            Project.Ingame.BuffParameterByType? parameter =
                TryCastNative<Project.Ingame.BuffParameterByType>(raw);
            if (parameter == null)
            {
                parameters = mapped;
                error = "invalid-buff-parameter-entry:" + RuntimeTypeIdentifier(raw);
                return false;
            }
            NetherStrategyNativeBuffParameterCapture capture = MapStrategyBuffParameter(
                parameter,
                depth
            );
            mapped.Add(capture);
            if (!capture.IsKnown)
            {
                parameters = mapped;
                error = capture.UnknownReason;
                return false;
            }
        }
        parameters = mapped;
        error = string.Empty;
        return true;
    }

    private static NetherStrategyNativeBuffParameterCapture MapStrategyBuffParameter(
        Project.Ingame.BuffParameterByType parameter,
        int depth = 0
    )
    {
        int buffType = (int)parameter.buffType;
        if (buffType <= 0)
        {
            return UnknownStrategyBuffParameter(
                buffType,
                "invalid-native-buff-type:" + buffType
            );
        }
        if (!TryMapStrategyBuffTargetFilter(
                parameter.BuffTargetFilter,
                out NetherStrategyBuffTargetFilterEvidence? filter,
                out string filterError
            ))
        {
            return UnknownStrategyBuffParameter(buffType, filterError);
        }
        NetherStrategyBuffParameterReferenceEvidence reference =
            MapStrategyBuffParameterReference(parameter.parameterReference, buffType, depth);
        if (!reference.IsKnown)
            return UnknownStrategyBuffParameter(buffType, reference.UnknownReason, filter, reference);
        return new NetherStrategyNativeBuffParameterCapture(
            new NetherStrategyBuffType(buffType),
            filter,
            reference
        );
    }

    private static NetherStrategyNativeBuffParameterCapture UnknownStrategyBuffParameter(
        int buffType,
        string reason,
        NetherStrategyBuffTargetFilterEvidence? filter = null,
        NetherStrategyBuffParameterReferenceEvidence reference = default
    ) => new(new NetherStrategyBuffType(buffType), filter, reference)
    {
        IsKnown = false,
        UnknownReason = reason,
    };

    private static bool TryMapStrategyBuffTargetFilter(
        Project.Ingame.BuffTargetFilter? filter,
        out NetherStrategyBuffTargetFilterEvidence? evidence,
        out string error
    )
    {
        if (filter == null)
        {
            evidence = null;
            error = string.Empty;
            return true;
        }
        var required = new List<NetherStrategyBuffType>();
        if (filter._buffs != null)
        {
            if (!NetherRuntimeEnumerableReader.TryRead(
                    filter._buffs,
                    out List<object> rawBuffs,
                    out string detail
                ))
            {
                evidence = null;
                error = "buff-target-filter-required-buffs-enumeration:" + detail;
                return false;
            }
            foreach (object raw in rawBuffs)
            {
                if (!TryConvertInt32(raw, out int value) || value <= 0)
                {
                    evidence = null;
                    error = "invalid-buff-target-filter-required-buff";
                    return false;
                }
                required.Add(new NetherStrategyBuffType(value));
            }
        }
        int elementFlags = (int)filter._elementTypeFlag;
        int weakFlags = (int)filter._elementWeakTypeFlag;
        int positionFlags = (int)filter._partyPositionFlag;
        int unionFlags = (int)filter._unionTypeFlag;
        int jobGroupFlags = (int)filter._jobGroupFlag;
        int jobSpeciesFlags = (int)filter._jobSpeciesFlag;
        int characterSizeFlags = (int)filter._charaSizeFlag;
        bool flagsKnown = HasOnlyBroadFlagBits(elementFlags, 0x7e)
            && HasOnlyBroadFlagBits(weakFlags, 0x7e)
            && HasOnlyBroadFlagBits(positionFlags, 0x0e)
            && HasOnlyBroadFlagBits(unionFlags, 0x3e)
            && HasOnlyBroadFlagBits(jobGroupFlags, 0x00ff_ffff)
            && HasOnlyBroadFlagBits(jobSpeciesFlags, 0x7e)
            && HasOnlyBroadFlagBits(characterSizeFlags, 0x1e);
        evidence = new NetherStrategyBuffTargetFilterEvidence(
            filter._ignoreDeadUnit,
            elementFlags,
            weakFlags,
            (NetherPartyPositionFlags)positionFlags,
            unionFlags,
            jobGroupFlags,
            jobSpeciesFlags,
            characterSizeFlags,
            required
        )
        {
            ParametersKnown = flagsKnown,
            UnknownReason = flagsKnown
                ? string.Empty
                : "buff-target-filter-unknown-native-flag-bits",
        };
        error = string.Empty;
        return true;
    }

    private static bool HasOnlyFlagBits(int value, int knownMask) =>
        value >= 0 && (value & ~knownMask) == 0;

    private static bool HasOnlyBroadFlagBits(int value, int knownMask) =>
        value == -1 || HasOnlyFlagBits(value, knownMask);

    private static bool HasOnlyScopeFlagBits(int value, int knownMask) =>
        value == -1 || value >= 0 && (value & ~knownMask) == 0;

    private static NetherStrategyBuffParameterReferenceEvidence MapStrategyBuffParameterReference(
        Project.Ingame.IBuffParameterReference? source,
        int buffType,
        int depth
    )
    {
        if (source == null)
        {
            return UnknownStrategyBuffParameterReference(
                string.Empty,
                "buff-parameter-reference-unavailable:" + buffType
            );
        }
        string identity = RuntimeTypeIdentifier(source);
        Project.Ingame.RatePermilleBuffParameterReferenceBase? rate =
            TryCastNative<Project.Ingame.RatePermilleBuffParameterReferenceBase>(source);
        if (rate != null)
        {
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.RatePermille,
                identity,
                (int)rate.valueType,
                rate.value,
                rate.limit
            );
        }
        Project.Ingame.FixedPermilleBuffParameterReferenceBase? fixedPermille =
            TryCastNative<Project.Ingame.FixedPermilleBuffParameterReferenceBase>(source);
        if (fixedPermille != null)
        {
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.FixedPermille,
                identity,
                (int)fixedPermille.valueType,
                fixedPermille.value,
                fixedPermille.limit
            );
        }
        Project.Ingame.FixedBuffParameterReferenceBase? fixedValue =
            TryCastNative<Project.Ingame.FixedBuffParameterReferenceBase>(source);
        if (fixedValue != null)
        {
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.FixedValue,
                identity,
                0,
                fixedValue.value,
                0
            );
        }
        Project.Ingame.AbnormalBuffParameterReferenceBase? abnormal =
            TryCastNative<Project.Ingame.AbnormalBuffParameterReferenceBase>(source);
        if (abnormal != null)
        {
            return abnormal.Probability == null
                ? UnknownStrategyBuffParameterReference(
                    identity,
                    "abnormal-buff-parameter-probability-unavailable:" + buffType
                )
                : KnownStrategyBuffParameterReference(
                    NetherStrategyBuffParameterReferenceKind.AbnormalProbabilityPermille,
                    identity,
                    0,
                    abnormal.Probability.Value,
                    0
                );
        }

        if (TryCastNative<Project.Ingame.BarrierParameterReference>(source) is { } barrier)
        {
            identity = NativeTypeIdentifier<Project.Ingame.BarrierParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.Barrier,
                identity,
                (int)barrier.statusSourceType,
                barrier.rate,
                0,
                [
                    new("statusSourceType", (int)barrier.statusSourceType),
                    new("rate", barrier.rate),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.ConversionDefenceToAttackParameterReference>(source)
            is { } conversionDefence)
        {
            identity = NativeTypeIdentifier<
                Project.Ingame.ConversionDefenceToAttackParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.ConversionDefenceToAttack,
                identity,
                0,
                conversionDefence.conversionRatePermille,
                0,
                [new("conversionRatePermille", conversionDefence.conversionRatePermille)]
            );
        }
        if (TryCastNative<Project.Ingame.ConversionParameterReference>(source) is { } conversion)
        {
            identity = NativeTypeIdentifier<Project.Ingame.ConversionParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.LegacyConversion,
                identity,
                (int)conversion.conversionFrom,
                conversion.conversionRatePermille,
                (int)conversion.additionTo,
                [
                    new("conversionFrom", (int)conversion.conversionFrom),
                    new("conversionRatePermille", conversion.conversionRatePermille),
                    new("additionTo", (int)conversion.additionTo),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.CrestBuffImpactParameterReference>(source)
            is { } impactCrest)
        {
            identity = NativeTypeIdentifier<Project.Ingame.CrestBuffImpactParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.CrestGrantStack,
                identity,
                0,
                impactCrest.grantStackCount,
                0,
                [new("grantStackCount", impactCrest.grantStackCount)]
            );
        }
        if (TryCastNative<Project.Ingame.CrestBuffPassionParameterReference>(source)
            is { } passionCrest)
        {
            identity = NativeTypeIdentifier<Project.Ingame.CrestBuffPassionParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.CrestGrantStack,
                identity,
                0,
                passionCrest.grantStackCount,
                0,
                [new("grantStackCount", passionCrest.grantStackCount)]
            );
        }
        if (TryCastNative<Project.Ingame.DamageOnActionParameterReference>(source)
            is { } damageOnAction)
        {
            identity = NativeTypeIdentifier<Project.Ingame.DamageOnActionParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.DamageOnAction,
                identity,
                0,
                damageOnAction.DamageRatePerMaxHp,
                0,
                [new("DamageRatePerMaxHp", damageOnAction.DamageRatePerMaxHp)]
            );
        }
        if (TryCastNative<Project.Ingame.DotDamageParameterReference>(source) is { } dotDamage)
        {
            identity = NativeTypeIdentifier<Project.Ingame.DotDamageParameterReference>();
            if (dotDamage.interval == null)
                return MissingSpecializedReferenceField(identity, buffType, "interval");
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.DotDamage,
                identity,
                0,
                dotDamage.interval.damageMultiplierPermille,
                dotDamage.interval.milliSec,
                [
                    new("interval.milliSec", dotDamage.interval.milliSec),
                    new(
                        "interval.damageMultiplierPermille",
                        dotDamage.interval.damageMultiplierPermille
                    ),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.EnemyUnitTypeHateParameterReference>(source)
            is { } enemyHate)
        {
            identity = NativeTypeIdentifier<Project.Ingame.EnemyUnitTypeHateParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.EnemyUnitTypeHate,
                identity,
                0,
                enemyHate.normalEnemyHate,
                0,
                [
                    new("normalEnemyHate", enemyHate.normalEnemyHate),
                    new(
                        "playableCharacterAsEnemyModelHate",
                        enemyHate.playableCharacterAsEnemyModelHate
                    ),
                    new("rareEnemyHate", enemyHate.rareEnemyHate),
                    new("explorationBossHate", enemyHate.explorationBossHate),
                    new("mineEnemyHate", enemyHate.mineEnemyHate),
                    new("disasterBossHate", enemyHate.disasterBossHate),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.FaithParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.FaithParameterReference>(
                NetherStrategyBuffParameterReferenceKind.Faith
            );
        if (TryCastNative<Project.Ingame.ForceChainRestrictionParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.ForceChainRestrictionParameterReference>(
                NetherStrategyBuffParameterReferenceKind.ForceChainRestriction
            );
        if (TryCastNative<Project.Ingame.GrantStackAmountUpParameterReference>(source)
            is { } grantStackAmount)
        {
            identity = NativeTypeIdentifier<Project.Ingame.GrantStackAmountUpParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.GrantStackAmountUp,
                identity,
                (int)grantStackAmount.targetBuffType,
                grantStackAmount.increaseAmount,
                0,
                [
                    new("increaseAmount", grantStackAmount.increaseAmount),
                    new("targetBuffType", (int)grantStackAmount.targetBuffType),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.HellFireParameterReference>(source) is { } hellFire)
        {
            identity = NativeTypeIdentifier<Project.Ingame.HellFireParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.HellFire,
                identity,
                0,
                hellFire.stack,
                0,
                [new("stack", hellFire.stack)]
            );
        }
        if (TryCastNative<Project.Ingame.HibernationParameterReference>(source)
            is { } hibernation)
        {
            identity = NativeTypeIdentifier<Project.Ingame.HibernationParameterReference>();
            if (hibernation.interval == null)
                return MissingSpecializedReferenceField(identity, buffType, "interval");
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.Hibernation,
                identity,
                hibernation.interval.increaseCountOfIceArmor,
                hibernation.interval.recoverPermille,
                hibernation.interval.milliSec,
                [
                    new("interval.milliSec", hibernation.interval.milliSec),
                    new("interval.recoverPermille", hibernation.interval.recoverPermille),
                    new(
                        "interval.increaseCountOfIceArmor",
                        hibernation.interval.increaseCountOfIceArmor
                    ),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.HungerParameterReference>(source) is { } hunger)
        {
            identity = NativeTypeIdentifier<Project.Ingame.HungerParameterReference>();
            if (hunger.interval == null)
                return MissingSpecializedReferenceField(identity, buffType, "interval");
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.Hunger,
                identity,
                hunger.InitialStack,
                hunger.interval.DamageRatePerMaxHp,
                hunger.interval.milliSec,
                [
                    new("InitialStack", hunger.InitialStack),
                    new("interval.milliSec", hunger.interval.milliSec),
                    new("interval.DamageRatePerMaxHp", hunger.interval.DamageRatePerMaxHp),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.IceArmorParameterReference>(source) is { } iceArmor)
        {
            identity = NativeTypeIdentifier<Project.Ingame.IceArmorParameterReference>();
            return MapNestedSpecializedReference(
                NetherStrategyBuffParameterReferenceKind.IceArmor,
                identity,
                buffType,
                iceArmor.initialStack,
                iceArmor.decreaseStackDamageValue,
                [
                    new("initialStack", iceArmor.initialStack),
                    new("decreaseStackDamageValue", iceArmor.decreaseStackDamageValue),
                ],
                iceArmor.buffs,
                depth
            );
        }
        if (TryCastNative<Project.Ingame.IceFangParameterReference>(source) is { } iceFang)
        {
            identity = NativeTypeIdentifier<Project.Ingame.IceFangParameterReference>();
            return MapNestedSpecializedReference(
                NetherStrategyBuffParameterReferenceKind.IceFang,
                identity,
                buffType,
                iceFang.stack,
                0,
                [new("stack", iceFang.stack)],
                iceFang.buffs,
                depth
            );
        }
        if (TryCastNative<Project.Ingame.IcePrisonParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.IcePrisonParameterReference>(
                NetherStrategyBuffParameterReferenceKind.IcePrison
            );
        if (TryCastNative<Project.Ingame.ManaChargeQuantityUpParameterReference>(source)
            is { } manaCharge)
        {
            identity = NativeTypeIdentifier<Project.Ingame.ManaChargeQuantityUpParameterReference>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.ManaChargeQuantityUp,
                identity,
                (int)manaCharge.valueType,
                manaCharge.value,
                0,
                [
                    new("valueType", (int)manaCharge.valueType),
                    new("value", manaCharge.value),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.PoisonParameterReference>(source) is { } poison)
        {
            identity = NativeTypeIdentifier<Project.Ingame.PoisonParameterReference>();
            if (poison.interval == null)
                return MissingSpecializedReferenceField(identity, buffType, "interval");
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.Poison,
                identity,
                0,
                poison.interval.DamageRatePerMaxHp,
                poison.interval.milliSec,
                [
                    new("interval.milliSec", poison.interval.milliSec),
                    new("interval.DamageRatePerMaxHp", poison.interval.DamageRatePerMaxHp),
                ]
            );
        }
        if (TryCastNative<Project.Ingame.ProvocationParameterReference>(source)
            is { } provocation)
        {
            identity = NativeTypeIdentifier<Project.Ingame.ProvocationParameterReference>();
            if (provocation.provocation == null)
                return MissingSpecializedReferenceField(identity, buffType, "provocation");
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.Provocation,
                identity,
                0,
                provocation.provocation.hate,
                0,
                [new("provocation.hate", provocation.provocation.hate)],
                provocation.provocation.distance
            );
        }
        if (TryCastNative<Project.Ingame.ReviveParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.ReviveParameterReference>(
                NetherStrategyBuffParameterReferenceKind.Revive
            );
        if (TryCastNative<Project.Ingame.SatietyParameterReference>(source) is { } satiety)
        {
            identity = NativeTypeIdentifier<Project.Ingame.SatietyParameterReference>();
            return MapNestedSpecializedReference(
                NetherStrategyBuffParameterReferenceKind.Satiety,
                identity,
                buffType,
                satiety.initialStack,
                satiety.milliSecOfDecreaseStack,
                [
                    new("initialStack", satiety.initialStack),
                    new("milliSecOfDecreaseStack", satiety.milliSecOfDecreaseStack),
                ],
                satiety.buffs,
                depth
            );
        }
        if (TryCastNative<Project.Ingame.SniperParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.SniperParameterReference>(
                NetherStrategyBuffParameterReferenceKind.Sniper
            );
        if (TryCastNative<Project.Ingame.SpecialSkillPatternFactorParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.SpecialSkillPatternFactorParameterReference>(
                NetherStrategyBuffParameterReferenceKind.SpecialSkillPatternFactor
            );
        if (TryCastNative<Project.Ingame.StackConsumptionSubstituteParameterReference>(source) != null)
            return KnownMarkerReference<
                Project.Ingame.StackConsumptionSubstituteParameterReference>(
                NetherStrategyBuffParameterReferenceKind.StackConsumptionSubstitute
            );

        // Keep the abstract-family fallbacks after every current concrete type so diagnostics retain
        // the exact concrete identity above while an added native subclass can still preserve its
        // stable base payload until the current-native inventory test is refreshed.
        if (TryCastNative<Project.Ingame.CrestBuffParameterReferenceBase>(source) is { } crestBase)
        {
            identity = NativeTypeIdentifier<Project.Ingame.CrestBuffParameterReferenceBase>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.CrestGrantStack,
                identity,
                0,
                crestBase.grantStackCount,
                0,
                [new("grantStackCount", crestBase.grantStackCount)]
            );
        }
        if (TryCastNative<Project.Ingame.ConversionParamAdditionParameterReferenceBase>(source)
            is { } conversionBase)
        {
            identity = NativeTypeIdentifier<
                Project.Ingame.ConversionParamAdditionParameterReferenceBase>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.ConversionDefenceToAttack,
                identity,
                0,
                conversionBase.conversionRatePermille,
                0,
                [new("conversionRatePermille", conversionBase.conversionRatePermille)]
            );
        }
        if (TryCastNative<Project.Ingame.ManaChargeQuantityUpReferenceBase>(source)
            is { } manaChargeBase)
        {
            identity = NativeTypeIdentifier<Project.Ingame.ManaChargeQuantityUpReferenceBase>();
            return KnownStrategyBuffParameterReference(
                NetherStrategyBuffParameterReferenceKind.ManaChargeQuantityUp,
                identity,
                (int)manaChargeBase.valueType,
                manaChargeBase.value,
                0,
                [
                    new("valueType", (int)manaChargeBase.valueType),
                    new("value", manaChargeBase.value),
                ]
            );
        }
        return UnknownStrategyBuffParameterReference(
            identity,
            "unsupported-buff-parameter-reference:" + buffType + ":" + identity
        );
    }

    private static NetherStrategyBuffParameterReferenceEvidence MapNestedSpecializedReference(
        NetherStrategyBuffParameterReferenceKind kind,
        string identity,
        int buffType,
        int value,
        int limit,
        IReadOnlyList<NetherStrategyNamedValue> nativeValues,
        object? nestedSource,
        int depth
    )
    {
        if (!TryMapStrategyBuffParameters(
                nestedSource,
                out IReadOnlyList<NetherStrategyNativeBuffParameterCapture> nested,
                out string error,
                depth + 1
            ))
        {
            return UnknownStrategyBuffParameterReference(
                identity,
                "nested-buff-parameter-reference-unavailable:" + buffType + ":" + error
            );
        }
        return KnownStrategyBuffParameterReference(
            kind,
            identity,
            0,
            value,
            limit,
            nativeValues,
            0,
            nested
        );
    }

    private static NetherStrategyBuffParameterReferenceEvidence KnownMarkerReference<T>(
        NetherStrategyBuffParameterReferenceKind kind
    ) where T : Il2CppObjectBase => KnownStrategyBuffParameterReference(
        kind,
        NativeTypeIdentifier<T>(),
        0,
        0,
        0
    );

    private static NetherStrategyBuffParameterReferenceEvidence MissingSpecializedReferenceField(
        string identity,
        int buffType,
        string field
    ) => UnknownStrategyBuffParameterReference(
        identity,
        "buff-parameter-reference-field-unavailable:" + buffType + ":" + field
    );

    private static NetherStrategyBuffParameterReferenceEvidence KnownStrategyBuffParameterReference(
        NetherStrategyBuffParameterReferenceKind kind,
        string identity,
        int valueType,
        int value,
        int limit,
        IReadOnlyList<NetherStrategyNamedValue>? nativeValues = null,
        float floatingValue = 0,
        IReadOnlyList<NetherStrategyNativeBuffParameterCapture>? nestedBuffParameters = null
    ) => new(kind, identity)
    {
        ValueType = valueType,
        Value = value,
        Limit = limit,
        NativeValues = nativeValues?.ToArray() ?? Array.Empty<NetherStrategyNamedValue>(),
        FloatingValue = floatingValue,
        NestedBuffParameters = nestedBuffParameters?.ToArray()
            ?? Array.Empty<NetherStrategyNativeBuffParameterCapture>(),
        ValuesKnown = true,
    };

    private static NetherStrategyBuffParameterReferenceEvidence UnknownStrategyBuffParameterReference(
        string identity,
        string reason
    ) => new(NetherStrategyBuffParameterReferenceKind.Unknown, identity)
    {
        UnknownReason = reason,
    };

    private static bool TryMapStrategyBuffConditions(
        object? source,
        out IReadOnlyList<NetherStrategyBuffConditionEvidence> conditions,
        out string error
    )
    {
        if (!NetherRuntimeEnumerableReader.TryRead(source, out List<object> values, out string detail))
        {
            conditions = Array.Empty<NetherStrategyBuffConditionEvidence>();
            error = "buff-condition-enumeration:" + detail;
            return false;
        }
        var mapped = new List<NetherStrategyBuffConditionEvidence>(values.Count);
        foreach (object value in values)
        {
            string identity = RuntimeTypeIdentifier(value);
            NetherStrategyBuffConditionEvidence condition;
            if (TryCastNative<Project.Ingame.BuffEnableConditions.ConditionParameterHpBelowOrEqual>(
                    value
                ) is { } below)
            {
                identity = NativeTypeIdentifier<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHpBelowOrEqual>();
                condition = new(NetherStrategyBuffConditionKind.HpBelowOrEqual, identity)
                {
                    HpThresholdPermille = below.HpThreshold.Value,
                };
            }
            else if (TryCastNative<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHpAboveOrEqual>(value)
                is { } above)
            {
                identity = NativeTypeIdentifier<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHpAboveOrEqual>();
                condition = new(NetherStrategyBuffConditionKind.HpAboveOrEqual, identity)
                {
                    HpThresholdPermille = above.HpThreshold.Value,
                };
            }
            else if (TryCastNative<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHpFull>(value) != null)
            {
                identity = NativeTypeIdentifier<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHpFull>();
                condition = new(NetherStrategyBuffConditionKind.HpFull, identity);
            }
            else if (TryCastNative<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHasBuff>(value)
                is { } hasBuff)
            {
                identity = NativeTypeIdentifier<
                    Project.Ingame.BuffEnableConditions.ConditionParameterHasBuff>();
                condition = new(NetherStrategyBuffConditionKind.HasBuff, identity)
                {
                    RequiredBuffType = new NetherStrategyBuffType((int)hasBuff.BuffType),
                    RequiredBuffStack = hasBuff.Stack,
                };
            }
            else
            {
                condition = new NetherStrategyBuffConditionEvidence(
                    NetherStrategyBuffConditionKind.Unknown,
                    identity
                )
                {
                    UnknownReason = "unsupported-buff-condition-parameter:" + identity,
                };
            }
            mapped.Add(condition);
            if (!condition.IsKnown)
            {
                conditions = mapped;
                error = condition.UnknownReason;
                return false;
            }
        }
        conditions = mapped;
        error = string.Empty;
        return true;
    }

    private static NetherStrategyAbilityEffectEvidence UnknownStrategyAbilityEffect(string reason) =>
        new(NetherStrategyAbilityEffectKind.Unknown)
        {
            UnknownReason = reason,
            NativeTypeIdentity = reason.StartsWith("unsupported-ability-effect-type:", StringComparison.Ordinal)
                ? reason["unsupported-ability-effect-type:".Length..]
                : string.Empty,
        };

    private static NetherStrategyBuffEvidence MapStrategyBuff(
        long mechanicId,
        int buffType,
        Project.Ingame.BuffTypeStrategies? store,
        string mapError
    )
    {
        Project.Ingame.IBuffStrategy strategy = null!;
        bool found = false;
        try
        {
            found = store != null
                && store.TryGet((Project.BuffType)buffType, out strategy);
        }
        catch (Exception)
        {
            mapError = "buff-strategy-map-unavailable";
        }
        if (!found || strategy == null)
        {
            string reason = string.IsNullOrEmpty(mapError)
                ? "buff-strategy-unavailable:" + mechanicId + ":" + buffType
                : "buff-strategy-unavailable:" + mechanicId + ":" + buffType + ":" + mapError;
            return new NetherStrategyBuffEvidence(
                new NetherStrategyBuffType(buffType),
                NetherStrategyBuffEffectKind.Unknown,
                NetherStrategyStatusPriorityKind.Unknown,
                NetherStrategyBuffCoexistenceKind.Unknown
            )
            {
                IsKnown = false,
                UnknownReason = reason,
            };
        }

        NetherStrategyBuffEffectKind effectKind = strategy.BuffEffectType switch
        {
            Project.Ingame.BuffEffectType.Buff => NetherStrategyBuffEffectKind.Buff,
            Project.Ingame.BuffEffectType.DeBuff => NetherStrategyBuffEffectKind.DeBuff,
            Project.Ingame.BuffEffectType.Unique => NetherStrategyBuffEffectKind.Unique,
            _ => NetherStrategyBuffEffectKind.Unknown,
        };
        NetherStrategyStatusPriorityKind priority = strategy.StatusPriorityType switch
        {
            Project.Ingame.StatusPriorityType.Invalid => NetherStrategyStatusPriorityKind.Invalid,
            Project.Ingame.StatusPriorityType.Gimmick => NetherStrategyStatusPriorityKind.Gimmick,
            Project.Ingame.StatusPriorityType.Crest => NetherStrategyStatusPriorityKind.Crest,
            Project.Ingame.StatusPriorityType.Abnormal => NetherStrategyStatusPriorityKind.Abnormal,
            Project.Ingame.StatusPriorityType.Unique => NetherStrategyStatusPriorityKind.Unique,
            Project.Ingame.StatusPriorityType.Debuff => NetherStrategyStatusPriorityKind.Debuff,
            Project.Ingame.StatusPriorityType.Buff => NetherStrategyStatusPriorityKind.Buff,
            _ => NetherStrategyStatusPriorityKind.Unknown,
        };
        NetherStrategyBuffCoexistenceKind coexistence = strategy.Coexistence switch
        {
            Project.Ingame.BuffCoexistenceType.Allow => NetherStrategyBuffCoexistenceKind.Allow,
            Project.Ingame.BuffCoexistenceType.HigherValue => NetherStrategyBuffCoexistenceKind.HigherValue,
            Project.Ingame.BuffCoexistenceType.LongerRemainTime => NetherStrategyBuffCoexistenceKind.LongerRemainTime,
            Project.Ingame.BuffCoexistenceType.Latest => NetherStrategyBuffCoexistenceKind.Latest,
            Project.Ingame.BuffCoexistenceType.Oldest => NetherStrategyBuffCoexistenceKind.Oldest,
            Project.Ingame.BuffCoexistenceType.Stack => NetherStrategyBuffCoexistenceKind.Stack,
            Project.Ingame.BuffCoexistenceType.ExclusiveCrest => NetherStrategyBuffCoexistenceKind.ExclusiveCrest,
            _ => NetherStrategyBuffCoexistenceKind.Unknown,
        };
        var additional = new List<NetherStrategyBuffType>();
        string additionalError = string.Empty;
        try
        {
            Project.BuffType queryBuffType = (Project.BuffType)buffType;
            int queryTargetCount = store!.GetQueryTargetTypeCount(queryBuffType);
            if (queryTargetCount <= 0)
            {
                additionalError = "invalid-buff-query-target-count:"
                    + mechanicId + ":" + buffType + ":" + queryTargetCount;
            }
            else
            {
                var seen = new HashSet<int>();
                for (int index = 0; index < queryTargetCount; index++)
                {
                    int value = (int)store.GetQueryTargetTypeAt(queryBuffType, index);
                    if (value <= 0 || !seen.Add(value))
                    {
                        additionalError = "invalid-buff-query-target:"
                            + mechanicId + ":" + buffType + ":" + index + ":" + value;
                        break;
                    }
                    if (value != buffType)
                        additional.Add(new NetherStrategyBuffType(value));
                }
            }
        }
        catch (Exception)
        {
            additionalError = "buff-query-target-map-unavailable:"
                + mechanicId + ":" + buffType;
        }
        bool known = effectKind != NetherStrategyBuffEffectKind.Unknown
            && priority != NetherStrategyStatusPriorityKind.Unknown
            && coexistence != NetherStrategyBuffCoexistenceKind.Unknown
            && additionalError.Length == 0;
        string unknown = known
            ? string.Empty
            : additionalError.Length > 0
                ? additionalError
                : "unknown-buff-strategy-enum:" + mechanicId + ":" + buffType
                    + ":effect=" + (int)strategy.BuffEffectType
                    + ",priority=" + (int)strategy.StatusPriorityType
                    + ",coexistence=" + (int)strategy.Coexistence;
        return new NetherStrategyBuffEvidence(
            new NetherStrategyBuffType(buffType),
            effectKind,
            priority,
            coexistence
        )
        {
            AdditionalMatchedTypes = additional,
            IsKnown = known,
            UnknownReason = unknown,
        };
    }

    private static bool TryReadStrategyBuffTypes(
        object effect,
        out IReadOnlyList<int> buffTypes,
        out string error
    )
    {
        var values = new HashSet<int>();
        object? collection =
            TryCastNative<Project.AbilityEffect.AbilityEffectParameterBuff>(effect)?.Buffs
            ?? (object?)TryCastNative<Project.AbilityEffect.AbilityEffectPassiveBuff>(effect)?.Buffs
            ?? TryCastNative<Project.AbilityEffect.AbilityEffectStackLinkedBuff>(effect)?.Buffs;
        if (collection != null)
        {
            if (!NetherRuntimeEnumerableReader.TryRead(collection, out List<object> entries, out string detail))
            {
                buffTypes = Array.Empty<int>();
                error = "buff-parameter-enumeration:" + detail;
                return false;
            }
            foreach (object entry in entries)
            {
                Project.Ingame.BuffParameterByType? parameter =
                    TryCastNative<Project.Ingame.BuffParameterByType>(entry);
                if (parameter == null || (int)parameter.buffType <= 0)
                {
                    buffTypes = Array.Empty<int>();
                    error = "invalid-buff-parameter-entry";
                    return false;
                }
                values.Add((int)parameter.buffType);
            }
        }
        Project.AbilityEffect.AbilityEffectErosionLinkedBuff? erosion =
            TryCastNative<Project.AbilityEffect.AbilityEffectErosionLinkedBuff>(effect);
        if (erosion != null)
        {
            if (erosion.Min?.Effect == null || erosion.Max?.Effect == null)
            {
                buffTypes = Array.Empty<int>();
                error = "erosion-linked-buff-parameter-unavailable";
                return false;
            }
            values.Add((int)erosion.Min.Effect.buffType);
            values.Add((int)erosion.Max.Effect.buffType);
        }
        Project.AbilityEffect.AbilityEffectHpLinkedBuff? hp =
            TryCastNative<Project.AbilityEffect.AbilityEffectHpLinkedBuff>(effect);
        if (hp != null)
        {
            if (hp.Min?.Effect == null || hp.Max?.Effect == null)
            {
                buffTypes = Array.Empty<int>();
                error = "hp-linked-buff-parameter-unavailable";
                return false;
            }
            values.Add((int)hp.Min.Effect.buffType);
            values.Add((int)hp.Max.Effect.buffType);
        }
        if (values.Any(value => value <= 0))
        {
            buffTypes = Array.Empty<int>();
            error = "invalid-native-buff-type";
            return false;
        }
        buffTypes = values.OrderBy(value => value).ToArray();
        error = string.Empty;
        return true;
    }

    private static T? TryCastNative<T>(object? value) where T : Il2CppObjectBase =>
        value is Il2CppObjectBase native ? native.TryCast<T>() : null;

    private static string NativeTypeIdentifier<T>() =>
        typeof(T).FullName ?? typeof(T).Name;

    private static string RuntimeTypeIdentifier(object? value) =>
        value?.GetType().FullName ?? "null";

    private static bool TryConvertInt32(object raw, out int value)
    {
        value = 0;
        try
        {
            value = Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

}
