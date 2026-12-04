using System;
using System.Text.Json;
using NurMarketKassa.Services.Api;
using Xunit;

namespace NurMarketKassa.Tests;

/// <summary>2026-12-04: разбор publish_limit витрины.</summary>
public class ShowcasePublishLimitTests
{
    private static ShowcasePublishLimit? Parse(string json) => ShowcasePublishLimit.Parse(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Reads_FromRootAndData_AndCountsDown()
    {
        var limit = Parse("{\"publish_limit\":{\"limit\":3,\"used\":2,\"left\":1,\"resets_on\":\"2027-01-01\"}}")!;
        Assert.Equal(new ShowcasePublishLimit(3, 2, 1, new DateTime(2027, 1, 1)), limit);
        Assert.Equal(0, limit.AfterPublish().Left);
        Assert.Equal(0, limit.AfterPublish().AfterPublish().Left);
        Assert.Equal(0, Parse("{\"code\":\"rate_limited\",\"data\":{\"publish_limit\":{\"limit\":3,\"used\":3,\"left\":0}}}")!.Left);
    }

    [Theory]
    [InlineData("{\"version\":4}")]
    [InlineData("{\"publish_limit\":null}")]
    [InlineData("{\"publish_limit\":{\"limit\":0}}")]
    [InlineData("{\"publish_limit\":{\"limit\":3,\"used\":0,\"left\":999}}")]
    [InlineData("[]")]
    public void NoLimit_ReturnsNull(string json) => Assert.Null(Parse(json));
}
