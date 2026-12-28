#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;

namespace AutoNether.Services;

internal static class NetherCodeEffectModifierMapper
{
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

}
