using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Seeker;
using Cleanuparr.Infrastructure.Features.Seeker.Selectors;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Seeker;

public sealed class ItemSelectorTests
{
    private static readonly List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> SampleCandidates =
    [
        (1, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero), 0),
        (2, new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero), 0),
        (3, new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero), null, 0),
        (4, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 7, 1, 0, 0, 0, TimeSpan.Zero), 0),
        (5, null, new DateTimeOffset(2024, 4, 1, 0, 0, 0, TimeSpan.Zero), 0),
    ];

    private static (int HighWins, int LowWins) CountWins(
        IItemSelector selector,
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> candidates,
        long highId,
        long lowId)
    {
        int highWins = 0;
        int lowWins = 0;

        for (int draw = 0; draw < 10_000; draw++)
        {
            long selected = selector.Select(candidates, 1)[0];

            if (selected == highId)
            {
                highWins++;
            }
            else if (selected == lowId)
            {
                lowWins++;
            }
        }

        return (highWins, lowWins);
    }

    #region ItemSelectorFactory Tests

    [Theory]
    [InlineData(SelectionStrategy.OldestSearchFirst, typeof(OldestSearchFirstSelector))]
    [InlineData(SelectionStrategy.OldestSearchWeighted, typeof(OldestSearchWeightedSelector))]
    [InlineData(SelectionStrategy.NewestFirst, typeof(NewestFirstSelector))]
    [InlineData(SelectionStrategy.NewestWeighted, typeof(NewestWeightedSelector))]
    [InlineData(SelectionStrategy.BalancedWeighted, typeof(BalancedWeightedSelector))]
    [InlineData(SelectionStrategy.Random, typeof(RandomSelector))]
    [InlineData(SelectionStrategy.CustomFormatGapWeighted, typeof(CustomFormatGapWeightedSelector))]
    public void Factory_Create_ReturnsCorrectSelectorType(SelectionStrategy strategy, Type expectedType)
    {
        var selector = ItemSelectorFactory.Create(strategy);

        selector.ShouldBeOfType(expectedType);
    }

    [Fact]
    public void Factory_Create_InvalidStrategy_ThrowsArgumentOutOfRangeException()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => ItemSelectorFactory.Create((SelectionStrategy)999));
    }

    #endregion

    #region NewestFirstSelector Tests

    [Fact]
    public void NewestFirst_Select_OrdersByAddedDescending()
    {
        var selector = new NewestFirstSelector();

        var result = selector.Select(SampleCandidates, 3);

        // Newest added: 3 (May), 2 (Mar), 4 (Feb)
        result.ShouldBe([3, 2, 4]);
    }

    [Fact]
    public void NewestFirst_Select_NullAddedDates_TreatedAsOldest()
    {
        var selector = new NewestFirstSelector();

        // Select all — item 5 (null Added) should be last
        var result = selector.Select(SampleCandidates, 5);

        result.Last().ShouldBe(5);
    }

    [Fact]
    public void NewestFirst_Select_ReturnsRequestedCount()
    {
        var selector = new NewestFirstSelector();

        var result = selector.Select(SampleCandidates, 2);

        result.Count.ShouldBe(2);
    }

    [Fact]
    public void NewestFirst_Select_EmptyInput_ReturnsEmptyList()
    {
        var selector = new NewestFirstSelector();

        var result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    [Fact]
    public void NewestFirst_Select_CountExceedsCandidates_ReturnsAll()
    {
        var selector = new NewestFirstSelector();

        var result = selector.Select(SampleCandidates, 100);

        result.Count.ShouldBe(5);
    }

    #endregion

    #region OldestSearchFirstSelector Tests

    [Fact]
    public void OldestSearchFirst_Select_OrdersByLastSearchedAscending()
    {
        var selector = new OldestSearchFirstSelector();

        var result = selector.Select(SampleCandidates, 3);

        // Never searched first (null → MinValue), then oldest: 3 (null), 5 (Apr), 2 (May)
        result.ShouldBe([3, 5, 2]);
    }

    [Fact]
    public void OldestSearchFirst_Select_NullLastSearched_PrioritizedFirst()
    {
        var selector = new OldestSearchFirstSelector();

        var result = selector.Select(SampleCandidates, 1);

        // Item 3 has LastSearched = null, should be first
        result[0].ShouldBe(3);
    }

    [Fact]
    public void OldestSearchFirst_Select_ReturnsRequestedCount()
    {
        var selector = new OldestSearchFirstSelector();

        var result = selector.Select(SampleCandidates, 2);

        result.Count.ShouldBe(2);
    }

    [Fact]
    public void OldestSearchFirst_Select_EmptyInput_ReturnsEmptyList()
    {
        var selector = new OldestSearchFirstSelector();

        var result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    #endregion

    #region RandomSelector Tests

    [Fact]
    public void Random_Select_ReturnsRequestedCount()
    {
        var selector = new RandomSelector();

        var result = selector.Select(SampleCandidates, 3);

        result.Count.ShouldBe(3);
    }

    [Fact]
    public void Random_Select_CountExceedsCandidates_ReturnsAll()
    {
        var selector = new RandomSelector();

        var result = selector.Select(SampleCandidates, 100);

        result.Count.ShouldBe(5);
    }

    [Fact]
    public void Random_Select_EmptyInput_ReturnsEmptyList()
    {
        var selector = new RandomSelector();

        var result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    [Fact]
    public void Random_Select_NoDuplicateIds()
    {
        var selector = new RandomSelector();

        var result = selector.Select(SampleCandidates, 5);

        result.Distinct().Count().ShouldBe(result.Count);
    }

    [Fact]
    public void Random_Select_ResultsAreSubsetOfInput()
    {
        var selector = new RandomSelector();
        var inputIds = SampleCandidates.Select(c => c.Id).ToHashSet();

        var result = selector.Select(SampleCandidates, 3);

        foreach (var id in result) { inputIds.ShouldContain(id); }
    }

    #endregion

    #region NewestWeightedSelector Tests

    [Fact]
    public void NewestWeighted_Select_ReturnsRequestedCount()
    {
        var selector = new NewestWeightedSelector();

        var result = selector.Select(SampleCandidates, 3);

        result.Count.ShouldBe(3);
    }

    [Fact]
    public void NewestWeighted_Select_EmptyInput_ReturnsEmptyList()
    {
        var selector = new NewestWeightedSelector();

        var result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    [Fact]
    public void NewestWeighted_Select_CountExceedsCandidates_ReturnsAll()
    {
        var selector = new NewestWeightedSelector();

        var result = selector.Select(SampleCandidates, 100);

        result.Count.ShouldBe(5);
    }

    [Fact]
    public void NewestWeighted_Select_NoDuplicateIds()
    {
        var selector = new NewestWeightedSelector();

        var result = selector.Select(SampleCandidates, 5);

        result.Distinct().Count().ShouldBe(result.Count);
    }

    [Fact]
    public void NewestWeighted_Select_SingleCandidate_ReturnsThatCandidate()
    {
        var selector = new NewestWeightedSelector();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> single = [(42, DateTimeOffset.UtcNow, null, 0)];

        var result = selector.Select(single, 1);

        result.ShouldHaveSingleItem();
        result[0].ShouldBe(42);
    }

    [Fact]
    public void NewestWeighted_Select_HighestRankWinsClearlyMoreOftenThanLowest()
    {
        NewestWeightedSelector selector = new NewestWeightedSelector();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> candidates =
        [
            (1, new DateTimeOffset(2024, 4, 1, 0, 0, 0, TimeSpan.Zero), null, 0),
            (2, new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero), null, 0),
            (3, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero), null, 0),
            (4, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), null, 0),
        ];

        (int highWins, int lowWins) = CountWins(selector, candidates, 1, 4);

        // Weights 4,3,2,1 give p=0.4 vs 0.1: high ~4000, low ~1000 out of 10000 draws.
        highWins.ShouldBeInRange(3000, 5000);
        lowWins.ShouldBeInRange(500, 1500);
    }

    #endregion

    #region OldestSearchWeightedSelector Tests

    [Fact]
    public void OldestSearchWeighted_Select_ReturnsRequestedCount()
    {
        var selector = new OldestSearchWeightedSelector();

        var result = selector.Select(SampleCandidates, 3);

        result.Count.ShouldBe(3);
    }

    [Fact]
    public void OldestSearchWeighted_Select_EmptyInput_ReturnsEmptyList()
    {
        var selector = new OldestSearchWeightedSelector();

        var result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    [Fact]
    public void OldestSearchWeighted_Select_CountExceedsCandidates_ReturnsAll()
    {
        var selector = new OldestSearchWeightedSelector();

        var result = selector.Select(SampleCandidates, 100);

        result.Count.ShouldBe(5);
    }

    [Fact]
    public void OldestSearchWeighted_Select_NoDuplicateIds()
    {
        var selector = new OldestSearchWeightedSelector();

        var result = selector.Select(SampleCandidates, 5);

        result.Distinct().Count().ShouldBe(result.Count);
    }

    [Fact]
    public void OldestSearchWeighted_Select_SingleCandidate_ReturnsThatCandidate()
    {
        var selector = new OldestSearchWeightedSelector();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> single = [(42, DateTimeOffset.UtcNow, null, 0)];

        var result = selector.Select(single, 1);

        result.ShouldHaveSingleItem();
        result[0].ShouldBe(42);
    }

    [Fact]
    public void OldestSearchWeighted_Select_HighestRankWinsClearlyMoreOftenThanLowest()
    {
        OldestSearchWeightedSelector selector = new OldestSearchWeightedSelector();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> candidates =
        [
            (1, null, null, 0),
            (2, null, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), 0),
            (3, null, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero), 0),
            (4, null, new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero), 0),
        ];

        (int highWins, int lowWins) = CountWins(selector, candidates, 1, 4);

        // Weights 4,3,2,1 give p=0.4 vs 0.1: high ~4000, low ~1000 out of 10000 draws.
        highWins.ShouldBeInRange(3000, 5000);
        lowWins.ShouldBeInRange(500, 1500);
    }

    #endregion

    #region BalancedWeightedSelector Tests

    [Fact]
    public void BalancedWeighted_Select_ReturnsRequestedCount()
    {
        var selector = new BalancedWeightedSelector();

        var result = selector.Select(SampleCandidates, 3);

        result.Count.ShouldBe(3);
    }

    [Fact]
    public void BalancedWeighted_Select_EmptyInput_ReturnsEmptyList()
    {
        var selector = new BalancedWeightedSelector();

        var result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    [Fact]
    public void BalancedWeighted_Select_CountExceedsCandidates_ReturnsAll()
    {
        var selector = new BalancedWeightedSelector();

        var result = selector.Select(SampleCandidates, 100);

        result.Count.ShouldBe(5);
    }

    [Fact]
    public void BalancedWeighted_Select_NoDuplicateIds()
    {
        var selector = new BalancedWeightedSelector();

        var result = selector.Select(SampleCandidates, 5);

        result.Distinct().Count().ShouldBe(result.Count);
    }

    [Fact]
    public void BalancedWeighted_Select_SingleCandidate_ReturnsThatCandidate()
    {
        var selector = new BalancedWeightedSelector();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> single = [(42, DateTimeOffset.UtcNow, null, 0)];

        var result = selector.Select(single, 1);

        result.ShouldHaveSingleItem();
        result[0].ShouldBe(42);
    }

    [Fact]
    public void BalancedWeighted_Select_ResultsAreSubsetOfInput()
    {
        var selector = new BalancedWeightedSelector();
        var inputIds = SampleCandidates.Select(c => c.Id).ToHashSet();

        var result = selector.Select(SampleCandidates, 3);

        foreach (var id in result) { inputIds.ShouldContain(id); }
    }

    [Fact]
    public void BalancedWeighted_Select_CombinesSearchAndAddDateRankings()
    {
        BalancedWeightedSelector selector = new BalancedWeightedSelector();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> candidates =
        [
            (1, new DateTimeOffset(2024, 4, 1, 0, 0, 0, TimeSpan.Zero), null, 0),
            (2, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero), 0),
            (3, new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero), 0),
            (4, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero), 0),
        ];

        (int bestInBothWins, int bestInSearchOnlyWins) = CountWins(selector, candidates, 1, 2);

        // Item 2 wins about 2000 of 10000 draws, 3000 by search date alone and 1000 by add date alone.
        bestInBothWins.ShouldBeGreaterThan(3000);
        bestInSearchOnlyWins.ShouldBeInRange(1500, 2500);
    }

    #endregion

    #region CustomFormatGapWeightedSelector Tests

    [Fact]
    public void CustomFormatGapWeighted_Select_EmptyInput_ReturnsEmptyList()
    {
        CustomFormatGapWeightedSelector selector = new();

        List<long> result = selector.Select([], 5);

        result.ShouldBeEmpty();
    }

    [Fact]
    public void CustomFormatGapWeighted_Select_CountExceedsCandidates_ReturnsAll()
    {
        CustomFormatGapWeightedSelector selector = new();

        List<long> result = selector.Select(SampleCandidates, 100);

        result.Count.ShouldBe(5);
    }

    [Fact]
    public void CustomFormatGapWeighted_Select_NoDuplicateIds()
    {
        CustomFormatGapWeightedSelector selector = new();

        List<long> result = selector.Select(SampleCandidates, 5);

        result.Distinct().Count().ShouldBe(result.Count);
    }

    [Fact]
    public void CustomFormatGapWeighted_Select_LargeGap_WinsMoreOftenThanZeroGap()
    {
        CustomFormatGapWeightedSelector selector = new();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> candidates =
        [
            (1, null, DateTimeOffset.UtcNow, 50),
            (2, null, null, 0),
        ];

        int wins = Enumerable.Range(0, 1000).Count(_ => selector.Select(candidates, 1)[0] == 1);

        // Weights 0.75 vs 0.5: expect about 600 wins
        wins.ShouldBeGreaterThan(530);
    }

    [Fact]
    public void CustomFormatGapWeighted_Select_NoGaps_FavoursTheOldestSearch()
    {
        CustomFormatGapWeightedSelector selector = new();
        List<(long Id, DateTimeOffset? Added, DateTimeOffset? LastSearched, double Gap)> candidates =
        [
            (1, null, DateTimeOffset.UtcNow, 0),
            (2, null, DateTimeOffset.UtcNow.AddDays(-30), 0),
        ];

        int wins = Enumerable.Range(0, 1000).Count(_ => selector.Select(candidates, 1)[0] == 2);

        // Weights 0.5 vs 0.25: expect about 667 wins
        wins.ShouldBeGreaterThan(590);
    }

    #endregion

    #region WeightedRandomByRank Tests

    [Fact]
    public void WeightedRandomByRank_ReturnsRequestedCount()
    {
        var ranked = SampleCandidates.OrderBy(c => c.LastSearched ?? DateTimeOffset.MinValue).ToList();

        var result = OldestSearchWeightedSelector.WeightedRandomByRank(ranked, 3);

        result.Count.ShouldBe(3);
    }

    [Fact]
    public void WeightedRandomByRank_CountExceedsCandidates_ReturnsAll()
    {
        var ranked = SampleCandidates.OrderBy(c => c.LastSearched ?? DateTimeOffset.MinValue).ToList();

        var result = OldestSearchWeightedSelector.WeightedRandomByRank(ranked, 100);

        result.Count.ShouldBe(5);
    }

    [Fact]
    public void WeightedRandomByRank_NoDuplicateIds()
    {
        var ranked = SampleCandidates.OrderBy(c => c.LastSearched ?? DateTimeOffset.MinValue).ToList();

        var result = OldestSearchWeightedSelector.WeightedRandomByRank(ranked, 5);

        result.Distinct().Count().ShouldBe(result.Count);
    }

    [Fact]
    public void WeightedRandomByRank_EmptyInput_ReturnsEmptyList()
    {
        var result = OldestSearchWeightedSelector.WeightedRandomByRank([], 5);

        result.ShouldBeEmpty();
    }

    #endregion
}
