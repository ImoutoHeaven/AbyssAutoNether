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
        if (effects.Count > 4)
            return Pause(currentErosion, NetherPauseReason.UnknownEffect, "too-many-event-effects");

        try
        {
            int delta = 0;
            foreach (NetherEffect effect in effects)
            {
                if (!effect.Known || !effect.ContentKnown)
                    return Pause(currentErosion, NetherPauseReason.UnknownEffect, "unknown-event-effect");
                delta = effect.Kind switch
                {
                    NetherEffectKind.Erosion => checked(delta + effect.Amount),
                    NetherEffectKind.ErosionHeal => checked(delta - effect.Amount),
                    NetherEffectKind.Heal or NetherEffectKind.Damage or NetherEffectKind.NetherGoldUsed
                        or NetherEffectKind.TreasureKeyUsed or NetherEffectKind.AbyssCodeTransform
                        or NetherEffectKind.Battle or NetherEffectKind.Item or NetherEffectKind.NetherGoldGain
                        or NetherEffectKind.TreasureKeyGain or NetherEffectKind.AbyssCodeOffer
                        or NetherEffectKind.AddHappeningCode or NetherEffectKind.SubHappeningCode
                        or NetherEffectKind.SubNetherGoldRatio or NetherEffectKind.SellCode
                        or NetherEffectKind.LimitHp or NetherEffectKind.AddRandomCode
                        or NetherEffectKind.ToRoulette or NetherEffectKind.ToDamageCheckBattle
                        or NetherEffectKind.ToTimeAttackBattle or NetherEffectKind.ChangeRoute
                        or NetherEffectKind.OpaqueLotteryReward or NetherEffectKind.NoOp => delta,
                    _ => throw new UnknownEffectException(),
                };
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
        catch (UnknownEffectException)
        {
            return Pause(currentErosion, NetherPauseReason.UnknownEffect, "unknown-event-effect");
        }
        catch (OverflowException)
        {
            return Pause(currentErosion, NetherPauseReason.UnknownEffect, "erosion-overflow");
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

    private sealed class UnknownEffectException : Exception { }
}
