using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Persistence;

[Collection("SeedParity")]
public sealed class SqliteUpgradeLockTests : IDisposable
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    private readonly SqliteDatabaseProvider _provider = new();
    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-upgrade-lock-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();

    public SqliteUpgradeLockTests()
    {
        ConfigurationPathProvider.SetConfigPath(_configDir);
    }

    public void Dispose()
    {
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    [Fact]
    public async Task Second_holder_waits_until_the_first_releases()
    {
        string lockPath = Path.Combine(_configDir, "upgrade.lock");
        IUpgradeLock first = await _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);

        try
        {
            Task<IUpgradeLock> secondAcquisition = _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
            await Task.Delay(250);

            secondAcquisition.IsCompleted.ShouldBeFalse();

            first.Dispose();
            IUpgradeLock second = await secondAcquisition.WaitAsync(TimeSpan.FromSeconds(5));
            second.Dispose();

            File.Exists(lockPath).ShouldBeTrue();
        }
        finally
        {
            first.Dispose();
        }
    }

    [Fact]
    public async Task Waiting_times_out_with_a_clear_message()
    {
        using IUpgradeLock first = await _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        FakeTimeProvider timeProvider = new();
        Task<IUpgradeLock> acquisition = _provider.AcquireUpgradeLockAsync(timeProvider, CancellationToken.None);

        for (int tick = 0; tick < 60 && !acquisition.IsCompleted; tick++)
        {
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(
            () => acquisition.WaitAsync(TimeSpan.FromSeconds(5)));
        exception.Message.ShouldContain("upgrade.lock");
        exception.Message.ShouldContain("Another Cleanuparr may be using the config folder");
    }

    [Fact]
    public async Task Wall_clock_jump_forward_does_not_end_the_wait()
    {
        using IUpgradeLock first = await _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        WallClockTimeProvider timeProvider = new();
        Task<IUpgradeLock> acquisition = _provider.AcquireUpgradeLockAsync(timeProvider, CancellationToken.None);

        for (int tick = 0; tick < 10; tick++)
        {
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }

        timeProvider.JumpWallClock(TimeSpan.FromHours(1));
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(20);

        acquisition.IsCompleted.ShouldBeFalse();

        for (int tick = 0; tick < 300 && !acquisition.IsCompleted; tick++)
        {
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(
            () => acquisition.WaitAsync(TimeSpan.FromSeconds(5)));
        exception.Message.ShouldContain("upgrade.lock");
    }

    [Fact]
    public async Task Wall_clock_jump_backward_does_not_extend_the_wait()
    {
        using IUpgradeLock first = await _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        WallClockTimeProvider timeProvider = new();
        Task<IUpgradeLock> acquisition = _provider.AcquireUpgradeLockAsync(timeProvider, CancellationToken.None);

        for (int tick = 0; tick < 300 && !acquisition.IsCompleted; tick++)
        {
            if (tick == 5)
            {
                timeProvider.JumpWallClock(TimeSpan.FromHours(-1));
            }

            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(10);
        }

        TimeoutException exception = await Should.ThrowAsync<TimeoutException>(
            () => acquisition.WaitAsync(TimeSpan.FromSeconds(5)));
        exception.Message.ShouldContain("upgrade.lock");
    }

    [Fact]
    public async Task Leftover_lock_file_without_an_owner_does_not_block()
    {
        string lockPath = Path.Combine(_configDir, "upgrade.lock");
        await File.WriteAllTextAsync(lockPath, "leftover");

        FakeTimeProvider timeProvider = new();
        IUpgradeLock upgradeLock = await _provider
            .AcquireUpgradeLockAsync(timeProvider, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        upgradeLock.Dispose();
        File.ReadAllText(lockPath).ShouldBe("leftover");
    }

    [Fact]
    public async Task Other_io_failure_is_not_retried()
    {
        Directory.Delete(_configDir);
        await File.WriteAllTextAsync(_configDir, "not a directory");

        try
        {
            FakeTimeProvider timeProvider = new();
            Task<IUpgradeLock> acquisition = _provider.AcquireUpgradeLockAsync(timeProvider, CancellationToken.None);

            Exception exception = await Should.ThrowAsync<Exception>(
                () => acquisition.WaitAsync(TimeSpan.FromSeconds(5)));
            exception.ShouldBeAssignableTo<IOException>();
        }
        finally
        {
            File.Delete(_configDir);
        }
    }

    [Fact]
    public async Task Unauthorized_access_is_not_retried()
    {
        Directory.CreateDirectory(Path.Combine(_configDir, "upgrade.lock"));

        FakeTimeProvider timeProvider = new();
        Task<IUpgradeLock> acquisition = _provider.AcquireUpgradeLockAsync(timeProvider, CancellationToken.None);

        Exception exception = await Should.ThrowAsync<Exception>(
            () => acquisition.WaitAsync(TimeSpan.FromSeconds(5)));
        (exception is UnauthorizedAccessException or IOException).ShouldBeTrue();
    }

    [Fact]
    public async Task Clearing_leftover_row_requires_held_lock()
    {
        using SqliteTestDatabase sqlite = SqliteTestDatabase.Create("upgrade-lock-required");
        await using DataContext seed = sqlite.CreateContext<DataContext>();
        await seed.Database.MigrateAsync(seed.Database.GetMigrations().First()).WaitAsync(TestTimeout);
        await MigrationLockTestHelper.PlantLockRowAsync(seed.Database);

        IUpgradeLock expiredLock = await sqlite.Provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        expiredLock.Dispose();

        List<string> warnings = new();
        await using DataContext context = sqlite.CreateContext<DataContext>();
        await Should.ThrowAsync<InvalidOperationException>(() => DatabaseMigrationRunner.MigrateAsync(
            sqlite.Provider, context.Database, DbContextKind.Data, expiredLock, warnings.Add, CancellationToken.None));

        (await MigrationLockTestHelper.CountLockRowsAsync(seed.Database)).ShouldBe(1);
        warnings.ShouldBeEmpty();
    }

    [Fact]
    public async Task Concurrent_startups_apply_each_migration_once()
    {
        Task<List<string>> firstStartup = RunStartupAsync();
        Task<List<string>> secondStartup = RunStartupAsync();

        List<string>[] warnings = await Task.WhenAll(firstStartup, secondStartup).WaitAsync(TestTimeout);

        warnings.ShouldAllBe(messages => messages.Count == 0);

        await using DataContext data = DataContext.CreateStaticInstance();
        await using EventsContext events = EventsContext.CreateStaticInstance();
        await using UsersContext users = UsersContext.CreateStaticInstance();
        await AssertAllMigrationsAppliedOnceAsync(data);
        await AssertAllMigrationsAppliedOnceAsync(events);
        await AssertAllMigrationsAppliedOnceAsync(users);
        (await MigrationLockTestHelper.CountLockRowsAsync(data.Database)).ShouldBe(0);
    }

    [Fact]
    public async Task Second_startup_leaves_the_first_live_row_until_the_first_releases_the_lock()
    {
        IUpgradeLock firstLock = await _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        await using DataContext data = DataContext.CreateStaticInstance();
        await data.Database.MigrateAsync().WaitAsync(TestTimeout);
        await MigrationLockTestHelper.PlantLockRowAsync(data.Database);

        Task<List<string>> secondStartup = RunStartupAsync();
        await Task.Delay(400);

        secondStartup.IsCompleted.ShouldBeFalse();
        (await MigrationLockTestHelper.CountLockRowsAsync(data.Database)).ShouldBe(1);

        firstLock.Dispose();
        List<string> warnings = await secondStartup.WaitAsync(TestTimeout);
        warnings.ShouldContain(message => message.Contains("interrupted"));
        (await MigrationLockTestHelper.CountLockRowsAsync(data.Database)).ShouldBe(0);
    }

    [Fact]
    public async Task Postgres_takes_no_lock_file()
    {
        PostgresDatabaseProvider provider = new();
        using IUpgradeLock upgradeLock = await provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);

        File.Exists(Path.Combine(_configDir, "upgrade.lock")).ShouldBeFalse();
    }

    private async Task<List<string>> RunStartupAsync()
    {
        List<string> warnings = new();
        using IUpgradeLock upgradeLock = await _provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);

        await using DataContext data = DataContext.CreateStaticInstance();
        await DatabaseMigrationRunner
            .MigrateAsync(_provider, data.Database, DbContextKind.Data, upgradeLock, warnings.Add, CancellationToken.None)
            .WaitAsync(TestTimeout);

        await using EventsContext events = EventsContext.CreateStaticInstance();
        await DatabaseMigrationRunner
            .MigrateAsync(_provider, events.Database, DbContextKind.Events, upgradeLock, warnings.Add, CancellationToken.None)
            .WaitAsync(TestTimeout);

        await using UsersContext users = UsersContext.CreateStaticInstance();
        await DatabaseMigrationRunner
            .MigrateAsync(_provider, users.Database, DbContextKind.Users, upgradeLock, warnings.Add, CancellationToken.None)
            .WaitAsync(TestTimeout);

        return warnings;
    }

    private static async Task AssertAllMigrationsAppliedOnceAsync(DbContext context)
    {
        IReadOnlyList<string> applied = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        IReadOnlyList<string> expected = context.Database.GetMigrations().ToList();

        applied.Count.ShouldBe(expected.Count);
        applied.ShouldBe(expected, ignoreOrder: true);
    }

    private sealed class WallClockTimeProvider : TimeProvider
    {
        private readonly FakeTimeProvider _monotonicClock = new();
        private DateTimeOffset _wallClock = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => _wallClock;

        public override long GetTimestamp() => _monotonicClock.GetTimestamp();

        public override long TimestampFrequency => _monotonicClock.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            _monotonicClock.CreateTimer(callback, state, dueTime, period);

        public void Advance(TimeSpan delta)
        {
            _monotonicClock.Advance(delta);
            _wallClock += delta;
        }

        public void JumpWallClock(TimeSpan delta)
        {
            _wallClock += delta;
        }
    }
}
