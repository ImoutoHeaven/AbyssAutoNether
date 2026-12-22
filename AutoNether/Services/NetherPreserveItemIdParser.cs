#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;

namespace AutoNether.Services;

public static class NetherPreserveItemIdParser
{
    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\r', '\n' };

    public static bool TryParse(
        string value,
        out HashSet<long> itemIds,
        out string error
    )
    {
        itemIds = new HashSet<long>();
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        string[] tokens = value.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        foreach (string token in tokens)
        {
            if (!long.TryParse(
                    token,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out long itemId
                )
                || itemId <= 0)
            {
                itemIds.Clear();
                error = $"invalid-preserve-item-id:{token}";
                return false;
            }

            itemIds.Add(itemId);
        }

        return true;
    }

    public static string Format(HashSet<long>? itemIds)
    {
        if (itemIds == null || itemIds.Count == 0)
            return "none";

        var sorted = new List<long>(itemIds);
        sorted.Sort();
        return string.Join(",", sorted);
    }
}
