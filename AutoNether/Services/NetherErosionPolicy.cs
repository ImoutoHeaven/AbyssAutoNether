#nullable enable

using System;
using System.Collections.Generic;

namespace AutoNether.Services;

internal enum NetherErosionOperation
{
    Addition,
    Rate,
}

internal readonly record struct NetherErosionModifier(
    NetherErosionOperation operation,
    int amount,
    bool isIncrease = true,
    bool known = true,
    bool orderKnown = true
)
{
    public NetherErosionOperation Operation => operation;
    public int Amount => amount;
    public bool IsIncrease => isIncrease;
    public bool Known => known;
    public bool OrderKnown => orderKnown;
}

internal readonly record struct NetherErosionProjection(
    bool IsAllowed,
    int ProjectedErosion,
    NetherPauseReason PauseReason,
    string Detail
)
{
    public int NextHappeningThreshold { get; init; }
    public int HappeningCrossings { get; init; }
}

internal readonly record struct NetherErosionObservation(
    bool IsDrift,
    bool RequiresRebaseline,
    NetherPauseReason PauseReason,
    string Detail
);

internal sealed class NetherErosionPolicy
{
    internal static int ComputeNextHappeningThreshold(int maxErosionPointPeak) =>
        (Math.Max(0, maxErosionPointPeak) / 100 + 1) * 100;

    internal static int ComputeHappeningCrossings(int maxErosionPointPeak, int projectedErosion)
    {
        int safePeak = Math.Max(0, maxErosionPointPeak);
        int threshold = ComputeNextHappeningThreshold(safePeak);
        return projectedErosion >= threshold
            ? (projectedErosion / 100) - (safePeak / 100)
            : 0;
    }

    public NetherErosionProjection ProjectBattle(
        int currentErosion,
        int baseDelta,
        IReadOnlyList<NetherErosionModifier> modifiers,
        int softLimit,
        bool isMandatoryBoss,
        NetherRunKind runKind = NetherRunKind.Nether1,
        int maxErosionPointPeak = 0
    )
    {
        if (!IsValidLimit(softLimit, runKind))
            return Pause(currentErosion, NetherPauseReason.InvalidConfiguration, "invalid-soft-limit");
        if (modifiers == null)
            throw new ArgumentNullException(nameof(modifiers));

        foreach (NetherErosionModifier modifier in modifiers)
        {
            if (!modifier.Known || !modifier.OrderKnown)
                return Pause(currentErosion, NetherPauseReason.UnknownEffect, "unknown-effect-order");
        }

        try
        {
            int delta = baseDelta;
            foreach (NetherErosionModifier modifier in modifiers)
            {
                if (modifier.Operation == NetherErosionOperation.Addition)
                    delta = checked(delta + Signed(modifier));
            }
            foreach (NetherErosionModifier modifier in modifiers)
            {
                if (modifier.Operation != NetherErosionOperation.Rate)
                    continue;
                int factor = checked(1000 + Signed(modifier));
                if (factor < 0)
                    return Pause(currentErosion, NetherPauseReason.UnknownEffect, "negative-erosion-rate");
                delta = checked(delta * factor / 1000);
            }
            return Evaluate(
                currentErosion,
                delta,
                softLimit,
                isMandatoryBoss,
                runKind,
                Math.Max(currentErosion, maxErosionPointPeak)
            );
        }
        catch (OverflowException)
        {
            return Pause(currentErosion, NetherPauseReason.UnknownEffect, "erosion-overflow");
        }
    }

    public NetherErosionProjection ProjectEffects(
        int currentErosion,
        IReadOnlyList<NetherEffect> effects,
        int softLimit,
        bool isMandatoryBoss,
        NetherRunKind runKind = NetherRunKind.Nether1,
        int maxErosionPointPeak = 0
    ) => ProjectEffects(
        currentErosion,
        effects,
        Array.Empty<NetherErosionModifier>(),
        softLimit,
        isMandatoryBoss,
        runKind,
        maxErosionPointPeak
    );

    public NetherErosionProjection ProjectEffects(
        int currentErosion,
        IReadOnlyList<NetherEffect> effects,
        IReadOnlyList<NetherErosionModifier> modifiers,
        int softLimit,
        bool isMandatoryBoss,
        NetherRunKind runKind = NetherRunKind.Nether1,
        int maxErosionPointPeak = 0
    )
    {
        if (!IsValidLimit(softLimit, runKind))
            return Pause(currentErosion, NetherPauseReason.InvalidConfiguration, "invalid-soft-limit");
        if (effects == null)
            throw new ArgumentNullException(nameof(effects));
        if (modifiers == null)
            throw new ArgumentNullException(nameof(modifiers));
        if (!TrySumDirectErosionDelta(
                effects,
                out int delta,
                out bool hasDirectErosionEffect,
                out string effectError
            ))
        {
            return Pause(currentErosion, NetherPauseReason.UnknownEffect, effectError);
        }

        // In Nether2, floor-entry erosion (/nether/floor/select) already applies active
        // erosion modifiers before the popup opens. Zero-erosion interactive options
        // (e.g. Treasure Key/HP payments, Recovery Rest, neutral Events) have no erosion
        // target and must not apply erosion codes (130024/140024/130001) a second time.
        // Nether1 retains modifier projection on zero-delta effects to match proven live
        // Nether1 Recovery behavior (30000 -5 relief across the floor transaction).
        if (runKind == NetherRunKind.Nether2 && !hasDirectErosionEffect)
        {
            foreach (NetherErosionModifier modifier in modifiers)
            {
                if (!modifier.Known || !modifier.OrderKnown)
                    return Pause(currentErosion, NetherPauseReason.UnknownEffect, "unknown-effect-order");
            }
            return Evaluate(
                currentErosion,
                delta: 0,
                softLimit,
                isMandatoryBoss,
                runKind,
                Math.Max(currentErosion, maxErosionPointPeak)
            );
        }
        return ProjectBattle(
            currentErosion,
            delta,
            modifiers,
            softLimit,
            isMandatoryBoss,
            runKind,
            maxErosionPointPeak
        );
    }

    /// <summary>
    /// Single fail-closed source of truth for summing direct erosion deltas across an option's
    /// effects. Rejects null/unknown/unrecognized/negative effects, >4 effects, and overflow.
    /// </summary>
    internal static bool TrySumDirectErosionDelta(
        IReadOnlyList<NetherEffect>? effects,
        out int delta,
        out bool hasDirectErosionEffect,
        out string error
    )
    {
        delta = 0;
        hasDirectErosionEffect = false;
        error = string.Empty;
        if (effects == null)
        {
            error = "unknown-event-effect";
            return false;
        }
        if (effects.Count > 4)
        {
            error = "too-many-event-effects";
            return false;
        }

        try
        {
            int sum = 0;
            foreach (NetherEffect effect in effects)
            {
                if (effect == null || !effect.Known || !effect.ContentKnown || effect.Amount < 0)
                {
                    error = "unknown-event-effect";
                    return false;
                }
                switch (effect.Kind)
                {
                    case NetherEffectKind.Erosion:
                        hasDirectErosionEffect = true;
                        sum = checked(sum + effect.Amount);
                        break;
                    case NetherEffectKind.ErosionHeal:
                        hasDirectErosionEffect = true;
                        sum = checked(sum - effect.Amount);
                        break;
                    case NetherEffectKind.Heal:
                    case NetherEffectKind.Damage:
                    case NetherEffectKind.NetherGoldUsed:
                    case NetherEffectKind.TreasureKeyUsed:
                    case NetherEffectKind.AbyssCodeTransform:
                    case NetherEffectKind.Battle:
                    case NetherEffectKind.Item:
                    case NetherEffectKind.NetherGoldGain:
                    case NetherEffectKind.TreasureKeyGain:
                    case NetherEffectKind.AbyssCodeOffer:
                    case NetherEffectKind.AddHappeningCode:
                    case NetherEffectKind.SubHappeningCode:
                    case NetherEffectKind.SubNetherGoldRatio:
                    case NetherEffectKind.SellCode:
                    case NetherEffectKind.LimitHp:
                    case NetherEffectKind.AddRandomCode:
                    case NetherEffectKind.ToRoulette:
                    case NetherEffectKind.ToDamageCheckBattle:
                    case NetherEffectKind.ToTimeAttackBattle:
                    case NetherEffectKind.ChangeRoute:
                    case NetherEffectKind.OpaqueLotteryReward:
                    case NetherEffectKind.NoOp:
                        break;
                    default:
                        error = "unknown-event-effect";
                        return false;
                }
            }
            delta = sum;
            return true;
        }
        catch (OverflowException)
        {
            delta = 0;
            hasDirectErosionEffect = false;
            error = "erosion-overflow";
            return false;
        }
    }

    public NetherErosionObservation CompareObserved(
        int predictedErosion,
        int observedErosion,
        string predictedCodeFingerprint,
        string observedCodeFingerprint,
        int? alternatePredictedErosion = null
    )
    {
        if (!string.Equals(predictedCodeFingerprint, observedCodeFingerprint, StringComparison.Ordinal))
            return new NetherErosionObservation(false, true, NetherPauseReason.None, "code-fingerprint-changed");
        if (predictedErosion == observedErosion)
            return new NetherErosionObservation(false, false, NetherPauseReason.None, string.Empty);
        if (alternatePredictedErosion.HasValue && alternatePredictedErosion.Value == observedErosion)
            return new NetherErosionObservation(false, true, NetherPauseReason.None, "optional-category-erosion-rebaseline");
        return new NetherErosionObservation(true, false, NetherPauseReason.ErosionDrift, "erosion-drift");
    }

    private static NetherErosionProjection Evaluate(
        int currentErosion,
        int delta,
        int softLimit,
        bool isMandatoryBoss,
        NetherRunKind runKind,
        int maxErosionPointPeak
    )
    {
        try
        {
            int projected = checked(currentErosion + delta);
            // The native erosion gauge is lower-bounded at zero. Reduction codes and healing
            // effects can exceed the currently accumulated erosion; that is a safe zero result,
            // not an impossible negative state that disconnects every downstream route node.
            projected = Math.Max(0, projected);
            if (runKind == NetherRunKind.Nether2)
            {
                int nextThreshold = ComputeNextHappeningThreshold(maxErosionPointPeak);
                int crossings = ComputeHappeningCrossings(maxErosionPointPeak, projected);
                if (projected > softLimit)
                {
                    return new NetherErosionProjection(
                        false,
                        projected,
                        NetherPauseReason.UnsafeErosion,
                        "nether2-erosion-limit"
                    )
                    {
                        NextHappeningThreshold = nextThreshold,
                        HappeningCrossings = crossings,
                    };
                }
                return new NetherErosionProjection(true, projected, NetherPauseReason.None, string.Empty)
                {
                    NextHappeningThreshold = nextThreshold,
                    HappeningCrossings = crossings,
                };
            }
            if (projected >= 100)
                return Pause(projected, NetherPauseReason.UnsafeErosion, "hard-erosion-limit");
            if (!isMandatoryBoss && projected >= softLimit)
                return Pause(projected, NetherPauseReason.UnsafeErosion, "soft-erosion-limit");
            return new NetherErosionProjection(true, projected, NetherPauseReason.None, string.Empty);
        }
        catch (OverflowException)
        {
            return Pause(currentErosion, NetherPauseReason.UnknownEffect, "erosion-overflow");
        }
    }

    private static int Signed(NetherErosionModifier modifier) => modifier.IsIncrease ? modifier.Amount : -modifier.Amount;
    private static bool IsValidLimit(int softLimit, NetherRunKind runKind) =>
        runKind == NetherRunKind.Nether2
            ? softLimit is >= 1 and <= 999
            : softLimit is >= 1 and <= 99;
    private static NetherErosionProjection Pause(int projected, NetherPauseReason reason, string detail) => new(false, projected, reason, detail);
}
