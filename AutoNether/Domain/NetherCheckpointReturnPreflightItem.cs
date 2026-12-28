#nullable enable

using System;

namespace AutoNether.Services;

/// <summary>
/// The authoritative portion of a carry-out candidate before the native return popup exists.
/// The caller must set every knowledge flag from the live NetherDataStore/master mapping; a
/// missing flag is never interpreted as a low-value item.
/// </summary>
internal sealed record NetherCheckpointReturnPreflightItem(long ItemId, int Amount)
{
    public bool HasMasterData { get; init; } = true;
    public bool HasContentData { get; init; } = true;
    public bool HasRarityData { get; init; } = true;
    public int ContentType { get; init; }
    public int MasterRarity { get; init; }
}
