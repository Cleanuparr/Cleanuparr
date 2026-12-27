using System.Text;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Models.State;
using Microsoft.EntityFrameworkCore;

namespace Cleanuparr.StressTests.Seeder;

public static class SeederVerifier
{
    private const ulong FnvOffset1 = 14695981039346656037UL;
    private const ulong FnvOffset2 = 1099511628211UL;

    public static async Task<IReadOnlyList<TableVerification>> VerifyAsync(
        EventsContext context,
        CancellationToken cancellationToken)
    {
        List<TableVerification> result =
        [
            await VerifyTableAsync<AppEvent>(context, "events", FormatAppEvent, cancellationToken),
            await VerifyTableAsync<ManualEvent>(context, "manual_events", FormatManualEvent, cancellationToken),
            await VerifyTableAsync<Strike>(context, "strikes", FormatStrike, cancellationToken),
            await VerifyTableAsync<DownloadItem>(context, "download_items", FormatDownloadItem, cancellationToken),
            await VerifyTableAsync<JobRun>(context, "job_runs", FormatJobRun, cancellationToken),
            await VerifyTableAsync<SeekerHistory>(context, "seeker_history", FormatSeekerHistory, cancellationToken),
            await VerifyTableAsync<SeekerCycle>(context, "seeker_cycles", FormatSeekerCycle, cancellationToken),
            await VerifyTableAsync<CustomFormatScoreEntry>(context, "custom_format_score_entries", FormatCustomFormatScoreEntry, cancellationToken),
            await VerifyTableAsync<CustomFormatScoreHistory>(context, "custom_format_score_history", FormatCustomFormatScoreHistory, cancellationToken),
        ];
        return result;
    }

    private static async Task<TableVerification> VerifyTableAsync<TEntity>(
        EventsContext context,
        string table,
        Func<TEntity, string> format,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        ulong sum1 = 0;
        ulong sum2 = 0;
        long count = 0;

        await foreach (TEntity row in context.Set<TEntity>().AsNoTracking().AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            string canonical = format(row);
            ulong hash1 = FnvOffset1;
            ulong hash2 = FnvOffset2;
            foreach (char c in canonical)
            {
                hash1 = (hash1 ^ c) * 1099511628211UL;
                hash2 = (hash2 ^ (ulong)c) * 1099511628211UL;
            }

            unchecked
            {
                sum1 += hash1;
                sum2 += hash2;
            }

            count++;
        }

        return new TableVerification(table, count, $"{sum1:x16}{sum2:x16}");
    }

    private static string FormatAppEvent(AppEvent e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        AddTicks(builder, e.Timestamp);
        Add(builder, e.EventType.ToString());
        Add(builder, e.Message);
        Add(builder, e.Severity.ToString());
        Add(builder, e.TrackingId);
        Add(builder, e.StrikeId);
        Add(builder, e.JobRunId);
        Add(builder, e.ArrInstanceId);
        Add(builder, e.DownloadClientId);
        Add(builder, e.SearchStatus);
        AddTicks(builder, e.CompletedAt);
        Add(builder, e.CycleId);
        Add(builder, e.IsDryRun);
        Add(builder, e.ItemTitle);
        Add(builder, e.ItemHash);
        Add(builder, e.StrikeCount);
        AddList(builder, e.FailedImportReasons);
        Add(builder, e.DeleteReason);
        Add(builder, e.RemoveFromClient);
        Add(builder, e.CleanReason);
        Add(builder, e.OrphanedSourcePath);
        Add(builder, e.OrphanedDestinationPath);
        Add(builder, e.CleanedCategory);
        AddBit(builder, e.SeedRatio);
        AddBit(builder, e.SeedingTimeHours);
        Add(builder, e.OldCategory);
        Add(builder, e.NewCategory);
        Add(builder, e.IsCategoryTag);
        Add(builder, e.SearchType);
        Add(builder, e.SearchReason);
        Add(builder, e.ContentKind);
        AddList(builder, e.GrabbedItems);
        return builder.ToString();
    }

    private static string FormatManualEvent(ManualEvent e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        AddTicks(builder, e.Timestamp);
        Add(builder, e.Message);
        Add(builder, e.Severity.ToString());
        Add(builder, e.Type.ToString());
        Add(builder, e.ItemTitle);
        Add(builder, e.ItemHash);
        Add(builder, e.StrikeCount);
        Add(builder, e.IsResolved);
        AddTicks(builder, e.ResolvedAt);
        Add(builder, e.JobRunId);
        Add(builder, e.InstanceType);
        Add(builder, e.InstanceUrl);
        Add(builder, e.DownloadClientType);
        Add(builder, e.DownloadClientName);
        Add(builder, e.IsDryRun);
        return builder.ToString();
    }

    private static string FormatStrike(Strike e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.DownloadItemId);
        Add(builder, e.JobRunId);
        Add(builder, e.Type.ToString());
        AddTicks(builder, e.CreatedAt);
        Add(builder, e.LastDownloadedBytes);
        Add(builder, e.IsDryRun);
        return builder.ToString();
    }

    private static string FormatDownloadItem(DownloadItem e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.DownloadId);
        Add(builder, e.Title);
        Add(builder, e.IsMarkedForRemoval);
        Add(builder, e.IsRemoved);
        Add(builder, e.IsReturning);
        return builder.ToString();
    }

    private static string FormatJobRun(JobRun e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.Type.ToString());
        AddTicks(builder, e.StartedAt);
        AddTicks(builder, e.CompletedAt);
        Add(builder, e.Status);
        Add(builder, e.ErrorMessage);
        return builder.ToString();
    }

    private static string FormatSeekerHistory(SeekerHistory e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.ArrInstanceId);
        Add(builder, e.ExternalItemId);
        Add(builder, e.ItemType.ToString());
        Add(builder, e.SeasonNumber);
        Add(builder, e.EpisodeId);
        Add(builder, e.ContentKind.ToString());
        Add(builder, e.CycleId);
        AddTicks(builder, e.LastSearchedAt);
        Add(builder, e.ItemTitle);
        Add(builder, e.SearchCount);
        Add(builder, e.Grabs);
        Add(builder, e.ConsecutiveMisses);
        AddTicks(builder, e.LastMissAt);
        Add(builder, e.LastOutcome);
        Add(builder, e.IsDryRun);
        return builder.ToString();
    }

    private static string FormatSeekerCycle(SeekerCycle e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.ArrInstanceId);
        AddTicks(builder, e.StartedAt);
        AddTicks(builder, e.CompletedAt);
        Add(builder, e.CompletionReason);
        AddTicks(builder, e.NotifiedAt);
        Add(builder, e.EligibleAtStart);
        Add(builder, e.EligibleNow);
        Add(builder, e.RemainingUnits);
        Add(builder, e.SearchedUnits);
        Add(builder, e.GrabbedUnits);
        Add(builder, e.LibraryItems);
        Add(builder, e.ReleasedItems);
        Add(builder, e.MonitoredItems);
        Add(builder, e.TagFilteredItems);
        Add(builder, e.QueuedUnits);
        Add(builder, e.RecentlyGrabbedUnits);
        Add(builder, e.RestingUnits);
        AddTicks(builder, e.FunnelCountedAt);
        Add(builder, e.IsDryRun);
        return builder.ToString();
    }

    private static string FormatCustomFormatScoreEntry(CustomFormatScoreEntry e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.ArrInstanceId);
        Add(builder, e.ExternalItemId);
        Add(builder, e.EpisodeId);
        Add(builder, e.ItemType.ToString());
        Add(builder, e.Title);
        Add(builder, e.FileId);
        Add(builder, e.CurrentScore);
        Add(builder, e.CutoffScore);
        Add(builder, e.QualityProfileName);
        Add(builder, e.IsMonitored);
        AddTicks(builder, e.LastSyncedAt);
        AddTicks(builder, e.LastUpgradedAt);
        Add(builder, e.SeasonNumber);
        AddTicks(builder, e.AirDateUtc);
        AddTicks(builder, e.LastSearchTime);
        return builder.ToString();
    }

    private static string FormatCustomFormatScoreHistory(CustomFormatScoreHistory e)
    {
        StringBuilder builder = new();
        Add(builder, e.Id.ToString("D"));
        Add(builder, e.ArrInstanceId);
        Add(builder, e.ExternalItemId);
        Add(builder, e.EpisodeId);
        Add(builder, e.ItemType.ToString());
        Add(builder, e.Title);
        Add(builder, e.Score);
        Add(builder, e.CutoffScore);
        AddTicks(builder, e.RecordedAt);
        return builder.ToString();
    }

    private static void Add(StringBuilder builder, string? value)
    {
        builder.Append('\u001f');
        if (value is null)
        {
            builder.Append('~');
            return;
        }

        builder.Append(value.Length).Append(':').Append(value);
    }

    private static void Add(StringBuilder builder, Guid? value)
    {
        Add(builder, value?.ToString("D"));
    }

    private static void Add(StringBuilder builder, Enum? value)
    {
        Add(builder, value?.ToString());
    }

    private static void Add(StringBuilder builder, long? value)
    {
        Add(builder, value?.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Add(StringBuilder builder, int? value)
    {
        Add(builder, value?.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void Add(StringBuilder builder, bool value)
    {
        Add(builder, value ? "1" : "0");
    }

    private static void Add(StringBuilder builder, bool? value)
    {
        if (value is null)
        {
            Add(builder, (string?)null);
            return;
        }

        Add(builder, value.Value ? "1" : "0");
    }

    private static void AddTicks(StringBuilder builder, DateTimeOffset value)
    {
        Add(builder, value.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void AddTicks(StringBuilder builder, DateTimeOffset? value)
    {
        Add(builder, value?.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void AddBit(StringBuilder builder, double? value)
    {
        Add(builder, value is null ? null : BitConverter.DoubleToInt64Bits(value.Value).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void AddList(StringBuilder builder, List<string> values)
    {
        Add(builder, values.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (string value in values)
        {
            Add(builder, value);
        }
    }
}
