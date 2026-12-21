using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Cleanuparr.Persistence.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Persistence;

public sealed class ConfiguredApiKeyApplierTests : IDisposable
{
    private const string StoredKey = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string ConfiguredKey = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly DateTimeOffset OriginalStamp = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create("configured-api-key");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly ConfiguredApiKeyApplier _applier;

    public ConfiguredApiKeyApplierTests()
    {
        _applier = new ConfiguredApiKeyApplier(Substitute.For<ILogger<ConfiguredApiKeyApplier>>(), _clock);
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    [Fact]
    public async Task Null_key_leaves_the_user_unchanged()
    {
        await SeedUserAsync();

        await ApplyAsync(null);

        User user = await LoadUserAsync();
        user.ApiKey.ShouldBe(StoredKey);
        user.UpdatedAt.ShouldBe(OriginalStamp);
    }

    [Fact]
    public async Task No_user_does_not_throw()
    {
        await MigrateAsync();

        await Should.NotThrowAsync(() => ApplyAsync(ConfiguredKey));
    }

    [Fact]
    public async Task Differing_key_overwrites_the_stored_key_and_stamps_the_user()
    {
        await SeedUserAsync();

        await ApplyAsync(ConfiguredKey);

        User user = await LoadUserAsync();
        user.ApiKey.ShouldBe(ConfiguredKey);
        user.UpdatedAt.ShouldBe(_clock.GetUtcNow());
    }

    [Fact]
    public async Task Same_key_leaves_the_stamp_unchanged()
    {
        await SeedUserAsync();

        await ApplyAsync(StoredKey);

        User user = await LoadUserAsync();
        user.ApiKey.ShouldBe(StoredKey);
        user.UpdatedAt.ShouldBe(OriginalStamp);
    }

    private async Task MigrateAsync()
    {
        await using UsersContext context = _database.CreateContext<UsersContext>();
        await context.Database.MigrateAsync();
    }

    private async Task SeedUserAsync()
    {
        await MigrateAsync();

        await using UsersContext context = _database.CreateContext<UsersContext>();
        context.Users.Add(new User
        {
            Id = Guid.NewGuid(),
            Username = "admin",
            PasswordHash = "hash",
            TotpSecret = "secret",
            ApiKey = StoredKey,
            CreatedAt = OriginalStamp,
            UpdatedAt = OriginalStamp,
        });
        await context.SaveChangesAsync();
    }

    private async Task ApplyAsync(string? configuredKey)
    {
        await using UsersContext context = _database.CreateContext<UsersContext>();
        await _applier.ApplyAsync(context, configuredKey, CancellationToken.None);
    }

    private async Task<User> LoadUserAsync()
    {
        await using UsersContext context = _database.CreateContext<UsersContext>();

        return await context.Users.AsNoTracking().FirstAsync();
    }
}
