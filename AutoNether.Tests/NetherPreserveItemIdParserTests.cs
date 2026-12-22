#nullable enable

using System.Collections.Generic;
using System.Linq;
using AutoNether.Services;
using Xunit;

namespace AutoNether.Tests;

public sealed class NetherPreserveItemIdParserTests
{
    [Fact]
    public void Preserve_item_id_parser_accepts_supported_separators_and_deduplicates()
    {
        bool parsed = NetherPreserveItemIdParser.TryParse(
            "200003, 200004;200003\n200006",
            out HashSet<long> itemIds,
            out string error
        );

        Assert.True(parsed);
        Assert.Equal("", error);
        Assert.Equal(new long[] { 200003, 200004, 200006 }, itemIds.Order());
        Assert.Equal("200003,200004,200006", NetherPreserveItemIdParser.Format(itemIds));
    }

    [Theory]
    [InlineData("abc", "invalid-preserve-item-id:abc")]
    [InlineData("0", "invalid-preserve-item-id:0")]
    [InlineData("-200003", "invalid-preserve-item-id:-200003")]
    public void Preserve_item_id_parser_rejects_invalid_ids(string value, string expectedError)
    {
        bool parsed = NetherPreserveItemIdParser.TryParse(
            value,
            out HashSet<long> itemIds,
            out string error
        );

        Assert.False(parsed);
        Assert.Empty(itemIds);
        Assert.Equal(expectedError, error);
    }
}
