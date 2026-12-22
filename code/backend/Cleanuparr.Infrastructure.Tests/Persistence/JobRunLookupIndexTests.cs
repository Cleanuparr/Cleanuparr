using System.Data.Common;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Extensions;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Persistence;

/// <summary>
/// The last-run lookup reads one index entry, so its cost stays flat as the run history grows (#946).
/// </summary>
public class JobRunLookupIndexTests
{
    [Fact]
    public async Task Last_run_lookup_reads_the_index_without_sorting()
    {
        using SqliteTestDatabase sqlite = SqliteTestDatabase.Create("job-run-lookup");
        await using EventsContext context = sqlite.CreateContext<EventsContext>();
        await context.Database.MigrateAsync();
        await context.Database.OpenConnectionAsync();

        await using DbCommand command = context.JobRuns
            .FinishedRunsNewestFirst(JobType.MalwareBlocker)
            .Take(1)
            .CreateDbCommand();
        command.CommandText = $"EXPLAIN QUERY PLAN {command.CommandText}";

        List<string> plan = [];
        await using DbDataReader reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            plan.Add(reader.GetString(3));
        }

        plan.ShouldHaveSingleItem().ShouldContain("USING INDEX ix_job_runs_type_started_at");
    }
}
