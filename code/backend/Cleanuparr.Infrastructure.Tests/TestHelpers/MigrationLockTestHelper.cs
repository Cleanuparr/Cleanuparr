using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public static class MigrationLockTestHelper
{
    public static async Task PlantLockRowAsync(DatabaseFacade database)
    {
        await database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
                "Timestamp" TEXT NOT NULL
            );
            INSERT OR REPLACE INTO "__EFMigrationsLock" ("Id", "Timestamp") VALUES (1, '2026-01-01T00:00:00.0000000+00:00');
            """);
    }

    public static async Task<int> CountLockRowsAsync(DatabaseFacade database)
    {
        return await database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM \"__EFMigrationsLock\"")
            .SingleAsync();
    }
}
