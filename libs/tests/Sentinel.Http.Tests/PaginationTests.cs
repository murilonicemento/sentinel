using Xunit;

namespace Sentinel.Http.Tests;

/// <summary>The platform pagination contract: page from 1, pageSize from 1 to 50, defaults 1 and 10.</summary>
public sealed class PaginationTests
{
    [Fact]
    public void MissingValues_UseTheDefaults()
    {
        Assert.True(Pagination.TryResolve(null, null, out var page, out var pageSize, out var errors));
        Assert.Equal((1, Pagination.DefaultPageSize), (page, pageSize));
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 50)]
    public void ValuesWithinTheLimits_AreAccepted(int page, int pageSize)
    {
        Assert.True(Pagination.TryResolve(page, pageSize, out var resolvedPage, out var resolvedPageSize, out _));
        Assert.Equal((page, pageSize), (resolvedPage, resolvedPageSize));
    }

    [Theory]
    [InlineData(0, 10, "page")]
    [InlineData(1, 0, "pageSize")]
    [InlineData(1, 51, "pageSize")]
    public void ValuesOutsideTheLimits_AreRejectedWithTheField(int page, int pageSize, string field)
    {
        Assert.False(Pagination.TryResolve(page, pageSize, out _, out _, out var errors));
        Assert.Equal([field], errors.Keys);
    }
}
