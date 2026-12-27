using Cleanuparr.StressTests.Seeder;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class SeederOptionsTests
{
    [Fact]
    public void Equals_form_rejects_unknown_keys()
    {
        SeederOptions? unknown = SeederOptions.Parse(["--preset=small", "--unknown=1"]);
        SeederOptions? known = SeederOptions.Parse(["--preset=small", "--seed=7", "--config=/tmp/x"]);

        unknown.ShouldBeNull();
        known.ShouldNotBeNull();
        known.Seed.ShouldBe(7);
        known.ConfigDir.ShouldBe("/tmp/x");
    }
}
