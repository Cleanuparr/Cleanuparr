using Cleanuparr.StressTests.Common;
using Cleanuparr.StressTests.Generators;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class DeterministicRandomTests
{
    [Fact]
    public void Helper_call_advances_the_callers_random()
    {
        DeterministicRandom actual = DeterministicRandom.Create(42, "advance");
        DeterministicRandom expected = DeterministicRandom.Create(42, "advance");
        expected.NextInt(30 * 24 * 60);

        GeneratorTimeline.PastDate(ref actual, 30);

        actual.NextUInt64().ShouldBe(expected.NextUInt64());
    }
}
