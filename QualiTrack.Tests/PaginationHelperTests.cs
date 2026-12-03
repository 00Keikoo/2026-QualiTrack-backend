using QualiTrack.DTOs;
using QualiTrack.Helpers;
using Xunit;

namespace QualiTrack.Tests;

public class PaginationHelperTests
{
    [Fact]
    public void Map_TransformsSourceToDestination_WithCorrectMetadata()
    {
        var source = new PagedResult<int>
        {
            Data = new List<int> { 1, 2, 3, 4, 5 },
            TotalCount = 50,
            TotalPages = 5,
            CurrentPage = 2,
            PageSize = 10
        };

        var result = source.Map(x => x * 2);

        Assert.Equal(50, result.TotalCount);
        Assert.Equal(5, result.TotalPages);
        Assert.Equal(2, result.CurrentPage);
        Assert.Equal(10, result.PageSize);
        Assert.Equal(5, result.Data.Count);
        Assert.Equal(new[] { 2, 4, 6, 8, 10 }, result.Data);
    }

    [Fact]
    public void Map_WithEmptyData_ReturnsEmptyResult()
    {
        var source = new PagedResult<string>
        {
            Data = new List<string>(),
            TotalCount = 0,
            TotalPages = 0,
            CurrentPage = 1,
            PageSize = 10
        };

        var result = source.Map(x => x.Length);

        Assert.Equal(0, result.TotalCount);
        Assert.Equal(0, result.TotalPages);
        Assert.Empty(result.Data);
    }
}
