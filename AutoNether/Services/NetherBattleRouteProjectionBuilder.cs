#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AutoNether.Services;

/// <summary>
/// A single active Nether-code master already mapped by the runtime bridge.  The runtime must
/// preserve the raw code ID and effect semantics rather than collapsing an unrecognised code to
/// a zero modifier.
/// </summary>
internal readonly record struct NetherCodeEffect(
    long CodeId,
    NetherCodeEffectKind EffectKind,
    int Amount
)
{
    public bool IsKnown { get; init; } = true;
    public bool OrderKnown { get; init; } = true;
}

/// <summary>
/// Authoritative inputs for one combat-shaped map floor. Min/max are the effective battle base
/// erosion range before active Nether-code modifiers; production currently supplies the server
/// baseline 5..5. They are nullable so missing battle authority cannot become a harmless zero.
/// </summary>
internal sealed record NetherBattleRouteProjectionInput(
    long FloorId,
    NetherFloorNodeType FloorKind,
    int? MinimumErosionPoint,
    int? MaximumErosionPoint,
    int CurrentErosion,
    IReadOnlyList<int> ActiveHpPermille,
    IReadOnlyList<NetherCodeEffect> ActiveCodeEffects,
    string CodeHash,
    NetherAutoClimbSettings Settings,
    int HardErosionLimit
)
{
    public bool HasMasterData { get; init; } = true;
    public bool IsCodeHashKnown { get; init; } = true;
    public bool AllInputsKnown { get; init; } = true;
    public NetherRunKind RunKind { get; init; } = NetherRunKind.Nether1;
    public IReadOnlyList<NetherCodeEffect> OptionalCategoryCodeEffects { get; init; } =
        Array.Empty<NetherCodeEffect>();
}

/// <summary>
/// A fail-closed combat projection.  The input is retained only after every master/code field
/// is mapped; callers therefore cannot accidentally pass a fabricated input to route planning.
/// </summary>
internal sealed record NetherBattleRouteProjection
{
    public NetherFloorSafetyInput? EvaluatorInput { get; init; }
    public NetherFloorSafetyEvaluation? Evaluation { get; init; }
    public int? ProjectedMinimumErosion { get; init; }
    public int? ProjectedMaximumErosion { get; init; }
    public string ProjectionIdentity { get; init; } = string.Empty;
    public NetherPauseReason PauseReason { get; init; }
    public string Detail { get; init; } = string.Empty;
    public bool IsSafe => Evaluation is { IsSafe: true } && PauseReason == NetherPauseReason.None;
}

/// <summary>
/// Converts the exact combat base range and active code semantics into one evaluator
/// input.  It independently invokes <see cref="NetherErosionPolicy.ProjectBattle"/> for both
/// bounds before invoking <see cref="NetherFloorSafetyEvaluator"/>; disagreement is unsafe.
/// </summary>
internal sealed class NetherBattleRouteProjectionBuilder
{
    private readonly NetherErosionPolicy _erosionPolicy = new();
    private readonly NetherFloorSafetyEvaluator _safetyEvaluator = new();

    // shortcut: Nether2 difficulty ErosionPoint (type=5) is modeled as conservative [5, 5 + p1];
    // narrow once live server battle telemetry proves whether p1 overrides or adds to base 5.
    public static (int Minimum, int Maximum) ResolveNether2BattleErosionRange(int difficultyErosionBonus) =>
        (5, checked(5 + Math.Max(0, difficultyErosionBonus)));

    public NetherBattleRouteProjection Build(NetherBattleRouteProjectionInput input)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));
        if (!TryValidateStaticInput(input, out NetherFloorSafetyKind kind, out NetherPauseReason inputReason, out string inputDetail))
            return Pause(inputReason, inputDetail);
        if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                input.ActiveCodeEffects,
                input.OptionalCategoryCodeEffects,
                out NetherSafetyErosionModifiers resolvedModifiers,
                out string modifierError
            ))
        {
            return Pause(NetherPauseReason.UnknownEffect, modifierError);
        }

        int minimum = input.MinimumErosionPoint!.Value;
        int maximum = input.MaximumErosionPoint!.Value;
        bool isMandatoryTerminal = kind == NetherFloorSafetyKind.NecessaryTerminal;
        int softLimit = input.Settings.EffectiveErosionLimit(input.RunKind);
        int evaluatorSoftLimit = input.RunKind == NetherRunKind.Nether2 ? softLimit + 1 : softLimit;
        int evaluatorHardLimit = input.RunKind == NetherRunKind.Nether2 ? softLimit + 1 : input.HardErosionLimit;
        NetherErosionProjection minimumPolicy = _erosionPolicy.ProjectBattle(
            input.CurrentErosion,
            minimum,
            resolvedModifiers.OptimisticLower,
            softLimit,
            isMandatoryTerminal,
            input.RunKind
        );
        NetherErosionProjection maximumPolicy = _erosionPolicy.ProjectBattle(
            input.CurrentErosion,
            maximum,
            resolvedModifiers.ConservativeUpper,
            softLimit,
            isMandatoryTerminal,
            input.RunKind
        );
        if (minimumPolicy.PauseReason is NetherPauseReason.UnknownEffect or NetherPauseReason.InvalidConfiguration)
            return Pause(minimumPolicy.PauseReason, "minimum-policy:" + minimumPolicy.Detail);
        if (maximumPolicy.PauseReason is NetherPauseReason.UnknownEffect or NetherPauseReason.InvalidConfiguration)
            return Pause(maximumPolicy.PauseReason, "maximum-policy:" + maximumPolicy.Detail);

        NetherFloorSafetyInput evaluatorInput = new(
            CurrentErosion: input.CurrentErosion,
            FloorMinimumErosion: minimum,
            FloorMaximumErosion: maximum,
            KnownModifierDelta: 0,
            Kind: kind,
            NodeType: input.FloorKind,
            CurrentHpPermille: input.ActiveHpPermille,
            MinimumHpPermille: input.Settings.MinimumCharacterHpPermille,
            SoftErosionLimit: evaluatorSoftLimit,
            HardErosionLimit: evaluatorHardLimit,
            AllInputsKnown: true
        )
        {
            ErosionModifiers = resolvedModifiers.ConservativeUpper,
            MinimumErosionModifiers = resolvedModifiers.OptimisticLower,
            RunKind = input.RunKind,
        };
        NetherFloorSafetyEvaluation evaluation = _safetyEvaluator.Evaluate(evaluatorInput);
        if (evaluation.ProjectedMinimumErosion != minimumPolicy.ProjectedErosion
            || evaluation.ProjectedMaximumErosion != maximumPolicy.ProjectedErosion)
        {
            return Pause(NetherPauseReason.UnknownEffect, "policy-evaluator-projection-mismatch");
        }

        return new NetherBattleRouteProjection
        {
            EvaluatorInput = evaluatorInput,
            Evaluation = evaluation,
            ProjectedMinimumErosion = evaluation.ProjectedMinimumErosion,
            ProjectedMaximumErosion = evaluation.ProjectedMaximumErosion,
            ProjectionIdentity = CreateIdentity(input),
            PauseReason = evaluation.PauseReason,
            Detail = evaluation.Detail,
        };
    }

    public NetherBattleRouteProjection BuildEventBattle(
        long floorId,
        NetherEventBattleEvidence? battle,
        int preBattleErosion,
        int? alternatePreBattleErosion,
        IReadOnlyList<int>? postEventActiveHpPermille,
        NetherActiveCodeErosionProjection? activeCodeErosion,
        NetherAutoClimbSettings? settings,
        NetherRunKind runKind = NetherRunKind.Nether1,
        int difficultyErosionBonus = 0
    )
    {
        if (floorId <= 0)
            return Pause(NetherPauseReason.UnknownMasterData, "missing-event-battle-floor-id");
        if (battle is not { IsKnown: true, BattleId: > 0, MapFloorMasterId: > 0, BattleStageId: > 0, CodeDropRatio: >= 0 }
            || battle.SemanticTier == NetherEventBattleTier.Unknown)
        {
            return Pause(NetherPauseReason.UnknownMasterData, "unknown-event-battle-evidence");
        }
        if (settings == null)
            return Pause(NetherPauseReason.UnknownMasterData, "missing-nether-safety-settings");
        if (activeCodeErosion is not { ErosionProjectionKnown: true }
            || activeCodeErosion.ErosionEffects == null
            || activeCodeErosion.OptionalCategoryErosionEffects == null)
        {
            return Pause(NetherPauseReason.UnknownEffect, "unknown-event-battle-code-erosion");
        }
        if (string.IsNullOrEmpty(activeCodeErosion.CodeHash))
            return Pause(NetherPauseReason.UnknownEffect, "event-battle-code-erosion-unknown");
        if (postEventActiveHpPermille == null
            || postEventActiveHpPermille.Count == 0
            || postEventActiveHpPermille.Any(hp => hp is <= 0 or > 1000))
        {
            return Pause(NetherPauseReason.UnsafeHp, "invalid-event-battle-post-event-hp");
        }
        if (preBattleErosion < 0 || (alternatePreBattleErosion.HasValue && alternatePreBattleErosion.Value < 0))
            return Pause(NetherPauseReason.UnknownEffect, "invalid-event-battle-pre-erosion");

        if (!Nether2FloorEntryErosionPolicy.TryResolveSafetyModifiers(
                activeCodeErosion.ErosionEffects,
                activeCodeErosion.OptionalCategoryErosionEffects,
                out NetherSafetyErosionModifiers resolvedModifiers,
                out string modifierError
            ))
        {
            return Pause(NetherPauseReason.UnknownEffect, modifierError);
        }

        (int minimumBase, int maximumBase) = runKind == NetherRunKind.Nether2
            ? ResolveNether2BattleErosionRange(difficultyErosionBonus)
            : (5, 5);
        int minPreErosion = Math.Min(preBattleErosion, alternatePreBattleErosion ?? preBattleErosion);
        int maxPreErosion = Math.Max(preBattleErosion, alternatePreBattleErosion ?? preBattleErosion);
        int softLimit = settings.EffectiveErosionLimit(runKind);
        int evaluatorSoftLimit = runKind == NetherRunKind.Nether2 ? softLimit + 1 : softLimit;
        int evaluatorHardLimit = runKind == NetherRunKind.Nether2 ? softLimit + 1 : 100;
        NetherFloorNodeType nodeType = battle.SemanticTier switch
        {
            NetherEventBattleTier.MiniBoss => NetherFloorNodeType.MiniBoss,
            NetherEventBattleTier.Boss => NetherFloorNodeType.Boss,
            _ => NetherFloorNodeType.Battle,
        };

        NetherErosionProjection minimumPolicy = _erosionPolicy.ProjectBattle(
            minPreErosion,
            minimumBase,
            resolvedModifiers.OptimisticLower,
            softLimit,
            isMandatoryBoss: false,
            runKind
        );
        NetherErosionProjection maximumPolicy = _erosionPolicy.ProjectBattle(
            maxPreErosion,
            maximumBase,
            resolvedModifiers.ConservativeUpper,
            softLimit,
            isMandatoryBoss: false,
            runKind
        );
        if (minimumPolicy.PauseReason is NetherPauseReason.UnknownEffect or NetherPauseReason.InvalidConfiguration)
            return Pause(minimumPolicy.PauseReason, "minimum-policy:" + minimumPolicy.Detail);
        if (maximumPolicy.PauseReason is NetherPauseReason.UnknownEffect or NetherPauseReason.InvalidConfiguration)
            return Pause(maximumPolicy.PauseReason, "maximum-policy:" + maximumPolicy.Detail);

        NetherFloorSafetyInput evaluatorInput = new(
            CurrentErosion: maxPreErosion,
            FloorMinimumErosion: minimumBase,
            FloorMaximumErosion: maximumBase,
            KnownModifierDelta: 0,
            Kind: NetherFloorSafetyKind.Optional,
            NodeType: nodeType,
            CurrentHpPermille: postEventActiveHpPermille,
            MinimumHpPermille: settings.MinimumCharacterHpPermille,
            SoftErosionLimit: evaluatorSoftLimit,
            HardErosionLimit: evaluatorHardLimit,
            AllInputsKnown: true
        )
        {
            ErosionModifiers = resolvedModifiers.ConservativeUpper,
            MinimumErosionModifiers = resolvedModifiers.OptimisticLower,
            RunKind = runKind,
        };
        NetherFloorSafetyEvaluation evaluation = _safetyEvaluator.Evaluate(evaluatorInput);
        if (evaluation.ProjectedMaximumErosion != maximumPolicy.ProjectedErosion)
            return Pause(NetherPauseReason.UnknownEffect, "policy-evaluator-projection-mismatch");

        string identity = string.Join(
            ":",
            "event-battle",
            floorId.ToString(CultureInfo.InvariantCulture),
            battle.BattleId.ToString(CultureInfo.InvariantCulture),
            maxPreErosion.ToString(CultureInfo.InvariantCulture),
            minimumPolicy.ProjectedErosion.ToString(CultureInfo.InvariantCulture),
            maximumPolicy.ProjectedErosion.ToString(CultureInfo.InvariantCulture),
            activeCodeErosion.CodeHash
        );
        return new NetherBattleRouteProjection
        {
            EvaluatorInput = evaluatorInput,
            Evaluation = evaluation,
            ProjectedMinimumErosion = minimumPolicy.ProjectedErosion,
            ProjectedMaximumErosion = maximumPolicy.ProjectedErosion,
            ProjectionIdentity = identity,
            PauseReason = evaluation.PauseReason,
            Detail = evaluation.Detail,
        };
    }

    public static bool TryCreateEventBattlePayload(
        long mapId,
        long floorId,
        NetherBattleRouteProjection? projection,
        NetherEventBattleEvidence? battle,
        string? codeHash,
        out NetherBattleProjectionPayload? payload,
        out string error
    )
    {
        payload = null;
        if (mapId <= 0 || floorId <= 0)
        {
            error = "invalid-event-battle-target";
            return false;
        }
        if (projection is not { IsSafe: true, EvaluatorInput: { } evalInput, ProjectedMinimumErosion: { } projectedMin, ProjectedMaximumErosion: { } projectedMax })
        {
            error = projection == null
                ? "missing-event-battle-projection"
                : string.IsNullOrEmpty(projection.Detail)
                    ? "unsafe-event-battle-projection"
                    : projection.Detail;
            return false;
        }
        if (battle is not { IsKnown: true, MapFloorMasterId: > 0 })
        {
            error = "unknown-event-battle-evidence";
            return false;
        }
        if (string.IsNullOrEmpty(codeHash))
        {
            error = "event-battle-code-erosion-unknown";
            return false;
        }
        if (string.IsNullOrEmpty(projection.ProjectionIdentity))
        {
            error = "missing-event-battle-projection-identity";
            return false;
        }

        payload = new NetherBattleProjectionPayload(
            mapId,
            floorId,
            evalInput.CurrentErosion,
            evalInput.FloorMinimumErosion,
            evalInput.FloorMaximumErosion,
            projectedMin,
            projectedMax,
            codeHash,
            projection.ProjectionIdentity
        )
        {
            ExpectedSettlementStatus = NetherSessionStatus.Play,
            EventBattleEvidence = battle,
        };
        error = string.Empty;
        return true;
    }

    private static bool TryValidateStaticInput(
        NetherBattleRouteProjectionInput input,
        out NetherFloorSafetyKind kind,
        out NetherPauseReason reason,
        out string detail
    )
    {
        kind = NetherFloorSafetyKind.Optional;
        reason = NetherPauseReason.UnknownMasterData;
        detail = string.Empty;
        if (!input.AllInputsKnown || !input.HasMasterData)
        {
            detail = "unknown-battle-master-input";
            return false;
        }
        if (input.FloorId <= 0 || !input.MinimumErosionPoint.HasValue || !input.MaximumErosionPoint.HasValue)
        {
            detail = "missing-m-nether-map-floor-erosion";
            return false;
        }
        if (input.MinimumErosionPoint.Value > input.MaximumErosionPoint.Value)
        {
            detail = "invalid-m-nether-map-floor-erosion-range";
            return false;
        }
        if (input.Settings == null)
        {
            detail = "missing-nether-safety-settings";
            return false;
        }
        if (!input.IsCodeHashKnown || input.CodeHash == null)
        {
            reason = NetherPauseReason.UnknownEffect;
            detail = "unknown-code-fingerprint";
            return false;
        }
        if (input.ActiveHpPermille == null || input.ActiveHpPermille.Count == 0)
        {
            detail = "missing-active-party-hp";
            return false;
        }

        switch (input.FloorKind)
        {
            case NetherFloorNodeType.Battle:
            case NetherFloorNodeType.MiniBoss:
                kind = NetherFloorSafetyKind.Optional;
                return true;
            case NetherFloorNodeType.Boss:
                kind = NetherFloorSafetyKind.NecessaryTerminal;
                return true;
            default:
                detail = "non-combat-route-floor:" + input.FloorKind;
                return false;
        }
    }

    internal static bool TryMapModifiers(
        IReadOnlyList<NetherCodeEffect>? effects,
        out IReadOnlyList<NetherErosionModifier>? modifiers,
        out string error
    )
    {
        modifiers = null;
        if (effects == null)
        {
            error = "missing-active-nether-code-effects";
            return false;
        }

        var mapped = new List<NetherErosionModifier>();
        foreach (NetherCodeEffect effect in effects)
        {
            if (effect.CodeId <= 0 || effect.Amount < 0 || !effect.IsKnown || !effect.OrderKnown)
            {
                error = "unknown-active-nether-code-effect:" + effect.CodeId.ToString(CultureInfo.InvariantCulture);
                return false;
            }
            switch (effect.EffectKind)
            {
                case NetherCodeEffectKind.ErosionAdditionUp:
                    mapped.Add(new NetherErosionModifier(NetherErosionOperation.Addition, effect.Amount, isIncrease: true));
                    break;
                case NetherCodeEffectKind.ErosionAdditionDown:
                    mapped.Add(new NetherErosionModifier(NetherErosionOperation.Addition, effect.Amount, isIncrease: false));
                    break;
                case NetherCodeEffectKind.ErosionRateUp:
                    mapped.Add(new NetherErosionModifier(NetherErosionOperation.Rate, effect.Amount, isIncrease: true));
                    break;
                case NetherCodeEffectKind.ErosionRateDown:
                    mapped.Add(new NetherErosionModifier(NetherErosionOperation.Rate, effect.Amount, isIncrease: false));
                    break;
                default:
                    error = "unknown-active-nether-code-effect-kind:" + effect.CodeId.ToString(CultureInfo.InvariantCulture);
                    return false;
            }
        }

        modifiers = mapped;
        error = string.Empty;
        return true;
    }

    private static string CreateIdentity(NetherBattleRouteProjectionInput input) => string.Join(
        ":",
        "route-battle",
        input.FloorId.ToString(CultureInfo.InvariantCulture),
        ((int)input.FloorKind).ToString(CultureInfo.InvariantCulture),
        input.CurrentErosion.ToString(CultureInfo.InvariantCulture),
        input.MinimumErosionPoint!.Value.ToString(CultureInfo.InvariantCulture),
        input.MaximumErosionPoint!.Value.ToString(CultureInfo.InvariantCulture),
        input.CodeHash
    );

    private static NetherBattleRouteProjection Pause(NetherPauseReason reason, string detail) => new()
    {
        PauseReason = reason,
        Detail = detail,
    };
}
