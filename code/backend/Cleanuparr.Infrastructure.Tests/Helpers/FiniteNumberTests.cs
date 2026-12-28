using Cleanuparr.Domain.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Helpers;

public class FiniteNumberTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(2.5)]
    [InlineData(-1.25)]
    public void OrZero_FiniteValue_ReturnsTheValue(double value)
    {
        FiniteNumber.OrZero(value).ShouldBe(value);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void OrZero_NotFiniteValue_ReturnsZero(double value)
    {
        FiniteNumber.OrZero(value).ShouldBe(0.0);
    }
}
