using Cleanuparr.Api.Common;
using Shouldly;

namespace Cleanuparr.Api.Tests.Common;

public class PaginationTests
{
    [Theory]
    [InlineData(0, 50)]
    [InlineData(-5, 50)]
    [InlineData(501, 500)]
    [InlineData(int.MaxValue, 500)]
    [InlineData(1, 1)]
    [InlineData(50, 50)]
    [InlineData(500, 500)]
    public void NormalizePageSize_ClampsToTheAllowedRange(int pageSize, int expected)
    {
        Pagination.NormalizePageSize(pageSize).ShouldBe(expected);
    }

    [Theory]
    [InlineData(1, 50, 0)]
    [InlineData(2, 50, 50)]
    [InlineData(3, 10, 20)]
    [InlineData(0, 50, 0)]
    [InlineData(-5, 50, 0)]
    [InlineData(int.MaxValue, 1, 2_147_483_646)]
    public void CalculateSkip_ReturnsTheOffsetForThePage(int page, int pageSize, int expected)
    {
        Pagination.CalculateSkip(page, pageSize).ShouldBe(expected);
    }

    [Theory]
    [InlineData(int.MaxValue, 50)]
    [InlineData(5_000_000, 500)]
    public void CalculateSkip_CapsHugePagesAtIntMaxValue(int page, int pageSize)
    {
        Pagination.CalculateSkip(page, pageSize).ShouldBe(int.MaxValue);
    }
}
