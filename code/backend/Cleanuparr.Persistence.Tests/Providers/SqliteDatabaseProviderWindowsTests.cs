using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Providers;

[Collection("ConfigPathState")]
public sealed class SqliteDatabaseProviderWindowsTests : IDisposable
{
    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-upgrade-lock-windows-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();
    private readonly SqliteDatabaseProvider _provider = new();

    public SqliteDatabaseProviderWindowsTests()
    {
        Directory.CreateDirectory(_configDir);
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

    [SkippableFact]
    [Trait("Category", "Windows")]
    public async Task AcquireUpgradeLock_RetriesWhileAnotherHandleHoldsTheLockFile()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string lockPath = Path.Combine(_configDir, "upgrade.lock");
        using FileStream holder = new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(500));

        await Should.ThrowAsync<OperationCanceledException>(
            () => _provider.AcquireUpgradeLockAsync(TimeProvider.System, cancellation.Token));
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public async Task AcquireUpgradeLock_AcquiresAfterAnotherHandleReleasesTheLockFile()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string lockPath = Path.Combine(_configDir, "upgrade.lock");
        using FileStream holder = new(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using CancellationTokenSource cancellation = new();
        Task<IUpgradeLock> acquisition = _provider.AcquireUpgradeLockAsync(TimeProvider.System, cancellation.Token);

        try
        {
            await Task.Delay(250);
            acquisition.IsCompleted.ShouldBeFalse();

            holder.Dispose();
            using IUpgradeLock upgradeLock = await acquisition.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await cancellation.CancelAsync();
            await ((Task)acquisition).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            if (acquisition.IsCompletedSuccessfully)
            {
                (await acquisition).Dispose();
            }
        }
    }
}
