using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Health;

public sealed class HealthCheckServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<DataContext> _options;
    private readonly IDownloadServiceFactory _downloadServiceFactory = Substitute.For<IDownloadServiceFactory>();
    private readonly IInstanceHealthChecker _instanceHealthChecker = Substitute.For<IInstanceHealthChecker>();
    private readonly Dictionary<string, Guid> _seededIds = new();

    public HealthCheckServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(_connection)
            .Options;

        using DataContext context = new(_options);
        context.Database.EnsureCreated();

        ProbeReturns(new HealthCheckResult { IsHealthy = true });
    }

    #region Single client check

    [Fact]
    public async Task A_healthy_client_reports_the_probe_result()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = true, ResponseTime = TimeSpan.FromMilliseconds(42) });

        HealthStatus status = await BuildService().CheckClientHealthAsync(Seeded("qbit"));

        status.IsHealthy.ShouldBeTrue();
        status.ClientName.ShouldBe("qbit");
        status.ClientTypeName.ShouldBe(DownloadClientTypeName.qBittorrent);
        status.ResponseTime.ShouldBe(TimeSpan.FromMilliseconds(42));
        status.ErrorMessage.ShouldBeNull();
    }

    [Fact]
    public async Task An_unhealthy_probe_keeps_its_error_message()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "401 Unauthorized" });

        HealthStatus status = await BuildService().CheckClientHealthAsync(Seeded("qbit"));

        status.IsHealthy.ShouldBeFalse();
        status.ErrorMessage.ShouldBe("401 Unauthorized");
        status.ClientName.ShouldBe("qbit");
    }

    [Fact]
    public async Task An_unknown_client_id_reports_unhealthy_and_is_not_cached()
    {
        Guid missing = Guid.NewGuid();

        HealthCheckService service = BuildService();
        HealthStatus status = await service.CheckClientHealthAsync(missing);

        status.IsHealthy.ShouldBeFalse();
        status.ErrorMessage.ShouldBe("Client not found in configuration");
        service.GetClientHealth(missing).ShouldBeNull();
    }

    [Fact]
    public async Task A_probe_that_throws_reports_unhealthy_with_the_reason()
    {
        Seed(SeedClient("qbit"));
        ProbeThrows(new InvalidOperationException("connection refused"));

        HealthStatus status = await BuildService().CheckClientHealthAsync(Seeded("qbit"));

        status.IsHealthy.ShouldBeFalse();
        status.ErrorMessage.ShouldBe("Error: connection refused");
        status.ClientName.ShouldBe("qbit");
        status.ClientTypeName.ShouldBe(DownloadClientTypeName.qBittorrent);
    }

    #endregion

    #region Client health events

    [Fact]
    public async Task A_first_unhealthy_check_counts_as_a_degradation()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);

        await service.CheckClientHealthAsync(Seeded("qbit"));

        ClientHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeTrue();
        single.IsRecovered.ShouldBeFalse();
    }

    [Fact]
    public async Task Going_from_healthy_to_unhealthy_raises_a_degradation()
    {
        Seed(SeedClient("qbit"));

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(Seeded("qbit"));

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        await service.CheckClientHealthAsync(Seeded("qbit"));

        raised.ShouldHaveSingleItem().IsDegraded.ShouldBeTrue();
    }

    [Fact]
    public async Task Going_from_unhealthy_to_healthy_raises_a_recovery()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(Seeded("qbit"));

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        ProbeReturns(new HealthCheckResult { IsHealthy = true });

        await service.CheckClientHealthAsync(Seeded("qbit"));

        ClientHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsRecovered.ShouldBeTrue();
        single.IsDegraded.ShouldBeFalse();
    }

    [Fact]
    public async Task An_unchanged_state_raises_nothing()
    {
        Seed(SeedClient("qbit"));

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(Seeded("qbit"));

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);

        await service.CheckClientHealthAsync(Seeded("qbit"));

        raised.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unhealthy_client_with_a_new_error_raises_a_detail_change()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(Seeded("qbit"));

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "timeout" });

        await service.CheckClientHealthAsync(Seeded("qbit"));

        ClientHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeFalse();
        single.IsRecovered.ShouldBeFalse();
        single.Status.ErrorMessage.ShouldBe("timeout");
    }

    [Fact]
    public async Task An_unhealthy_client_with_the_same_error_raises_nothing()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(Seeded("qbit"));

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);

        await service.CheckClientHealthAsync(Seeded("qbit"));

        raised.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_named_failure_after_a_nameless_one_raises_an_outage()
    {
        DownloadClientConfig client = SeedClient("qbit");
        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(client.Id);

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        Seed(client);
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        await service.CheckClientHealthAsync(client.Id);

        ClientHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeTrue();
        single.Status.ClientName.ShouldBe("qbit");
    }

    [Fact]
    public async Task A_renamed_unhealthy_client_raises_a_detail_change()
    {
        Seed(SeedClient("qbit"));
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(Seeded("qbit"));

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        await RenameClientAsync(Seeded("qbit"), "seedbox");

        await service.CheckClientHealthAsync(Seeded("qbit"));

        ClientHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeFalse();
        single.Status.ClientName.ShouldBe("seedbox");
    }

    [Fact]
    public async Task An_outage_still_recovers_after_a_nameless_failure()
    {
        DownloadClientConfig client = SeedClient("qbit");
        Seed(client);
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(client.Id);
        await DeleteClientAsync(client.Id);
        await service.CheckClientHealthAsync(client.Id);

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        Seed(client);
        ProbeReturns(new HealthCheckResult { IsHealthy = true });

        await service.CheckClientHealthAsync(client.Id);

        ClientHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsRecovered.ShouldBeTrue();
        single.Status.ClientName.ShouldBe("qbit");
    }

    [Fact]
    public async Task An_ongoing_outage_is_not_raised_again_after_a_nameless_failure()
    {
        DownloadClientConfig client = SeedClient("qbit");
        Seed(client);
        ProbeReturns(new HealthCheckResult { IsHealthy = false, ErrorMessage = "down" });

        HealthCheckService service = BuildService();
        await service.CheckClientHealthAsync(client.Id);

        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        await DeleteClientAsync(client.Id);
        await service.CheckClientHealthAsync(client.Id);
        Seed(client);

        await service.CheckClientHealthAsync(client.Id);

        raised.ShouldNotBeEmpty();
        raised.ShouldAllBe(e => !e.IsDegraded && e.Status.ClientName == "qbit");
    }

    #endregion

    #region Reading the cache

    [Fact]
    public void An_unknown_client_has_no_cached_status()
    {
        BuildService().GetClientHealth(Guid.NewGuid()).ShouldBeNull();
    }

    [Fact]
    public async Task The_returned_map_is_a_copy()
    {
        Seed(SeedClient("qbit"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        service.GetAllClientHealth().Clear();

        service.GetAllClientHealth().Count.ShouldBe(1);
    }

    #endregion

    #region Client sweep

    [Fact]
    public async Task Checking_all_clients_caches_every_enabled_client()
    {
        Seed(SeedClient("first"), SeedClient("second"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        service.GetAllClientHealth().Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_disabled_client_is_never_probed()
    {
        DownloadClientConfig disabled = SeedClient("disabled");
        disabled.Enabled = false;
        Seed(disabled, SeedClient("enabled"));

        HealthCheckService service = BuildService();
        IDictionary<Guid, HealthStatus> results = await service.CheckAllClientsHealthAsync();

        results.Keys.ShouldBe([Seeded("enabled")]);
    }

    [Fact]
    public async Task One_failing_client_does_not_stop_the_sweep()
    {
        Seed(SeedClient("good"), SeedClient("bad"));
        ProbeThrows(new InvalidOperationException("connection refused"), forClientNamed: "bad");

        HealthCheckService service = BuildService();
        IDictionary<Guid, HealthStatus> results = await service.CheckAllClientsHealthAsync();

        results.Count.ShouldBe(2);
        results[Seeded("good")].IsHealthy.ShouldBeTrue();
        results[Seeded("bad")].IsHealthy.ShouldBeFalse();
    }

    [Theory]
    [InlineData(nameof(DownloadClientConfig.TypeName))]
    [InlineData(nameof(DownloadClientConfig.Type))]
    public async Task A_client_of_a_kind_this_build_does_not_know_is_never_probed(string property)
    {
        DownloadClientConfig unknown = SeedClient("from the future");
        Seed(unknown, SeedClient("supported"));
        await PoisonAsync(unknown.Id, property);

        IDictionary<Guid, HealthStatus> results = await BuildService().CheckAllClientsHealthAsync();

        results.Keys.ShouldBe([Seeded("supported")]);
        _downloadServiceFactory.DidNotReceive().GetDownloadService(Arg.Is<DownloadClientConfig>(c => c.Id == unknown.Id));
    }

    [Fact]
    public async Task A_deleted_client_stops_being_reported()
    {
        DownloadClientConfig removed = SeedClient("removed");
        Seed(removed, SeedClient("kept"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        await DeleteClientAsync(removed.Id);
        await service.CheckAllClientsHealthAsync();

        service.GetAllClientHealth().Keys.ShouldBe([Seeded("kept")]);
        service.GetClientHealth(removed.Id).ShouldBeNull();
    }

    [Fact]
    public async Task A_disabled_client_stops_being_reported()
    {
        DownloadClientConfig disabled = SeedClient("disabled");
        Seed(disabled, SeedClient("kept"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        await using (DataContext context = new(_options))
        {
            DownloadClientConfig stored = await context.DownloadClients.FirstAsync(c => c.Id == disabled.Id);
            stored.Enabled = false;
            await context.SaveChangesAsync();
        }

        await service.CheckAllClientsHealthAsync();

        service.GetAllClientHealth().Keys.ShouldBe([Seeded("kept")]);
    }

    [Fact]
    public async Task Dropping_a_client_announces_the_removal()
    {
        DownloadClientConfig removed = SeedClient("removed");
        Seed(removed, SeedClient("kept"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        List<Guid> announced = [];
        service.ClientHealthRemoved += (_, e) => announced.Add(e.ClientId);

        await DeleteClientAsync(removed.Id);
        await service.CheckAllClientsHealthAsync();

        announced.ShouldBe([removed.Id]);
    }

    [Fact]
    public async Task A_sweep_that_drops_nothing_announces_nothing()
    {
        Seed(SeedClient("kept"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        List<Guid> announced = [];
        service.ClientHealthRemoved += (_, e) => announced.Add(e.ClientId);

        await service.CheckAllClientsHealthAsync();

        announced.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_sweep_keeps_what_was_already_cached()
    {
        Seed(SeedClient("first"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        // A sweep that cannot read the database returns empty; that is not proof nothing exists.
        _connection.Close();
        IDictionary<Guid, HealthStatus> results = await service.CheckAllClientsHealthAsync();

        results.ShouldBeEmpty();
        service.GetAllClientHealth().Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_sweep_in_flight_does_not_drop_a_client_checked_after_it_started()
    {
        Seed(SeedClient("slow"));

        TaskCompletionSource probeEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HealthCheckResult> releaseProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);

        IDownloadService slowService = Substitute.For<IDownloadService>();
        slowService.HealthCheckAsync().Returns(_ =>
        {
            probeEntered.TrySetResult();
            return releaseProbe.Task;
        });
        _downloadServiceFactory
            .GetDownloadService(Arg.Is<DownloadClientConfig>(c => c.Name == "slow"))
            .Returns(slowService);

        HealthCheckService service = BuildService();
        Task<IDictionary<Guid, HealthStatus>> sweep = service.CheckAllClientsHealthAsync();
        await probeEntered.Task;

        // A client enabled after the sweep took its snapshot, checked while the sweep is still running.
        DownloadClientConfig late = SeedClient("late");
        Seed(late);
        await service.CheckClientHealthAsync(late.Id);

        releaseProbe.SetResult(new HealthCheckResult { IsHealthy = true });
        await sweep;

        service.GetClientHealth(late.Id).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_sweep_in_flight_does_not_drop_a_client_rechecked_after_it_started()
    {
        Seed(SeedClient("gate"), SeedClient("flipped"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        // Disabled before the sweep reads the configuration, so the sweep will not cover it.
        await SetClientEnabledAsync(Seeded("flipped"), enabled: false);

        (TaskCompletionSource entered, TaskCompletionSource<HealthCheckResult> release) = GateProbeFor("gate");

        List<Guid> announced = [];
        service.ClientHealthRemoved += (_, e) => announced.Add(e.ClientId);

        Task<IDictionary<Guid, HealthStatus>> sweep = service.CheckAllClientsHealthAsync();
        await entered.Task;

        // Re-enabled and rechecked while the sweep is still parked on the other probe.
        await SetClientEnabledAsync(Seeded("flipped"), enabled: true);
        await service.CheckClientHealthAsync(Seeded("flipped"));

        release.SetResult(new HealthCheckResult { IsHealthy = true });
        await sweep;

        service.GetClientHealth(Seeded("flipped")).ShouldNotBeNull();
        announced.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_contested_entry_is_dropped_by_the_next_sweep()
    {
        Seed(SeedClient("gate"), SeedClient("doomed"));

        HealthCheckService service = BuildService();
        await service.CheckAllClientsHealthAsync();

        await DeleteClientAsync(Seeded("doomed"));

        (TaskCompletionSource entered, TaskCompletionSource<HealthCheckResult> release) = GateProbeFor("gate");

        List<Guid> announced = [];
        service.ClientHealthRemoved += (_, e) => announced.Add(e.ClientId);

        Task<IDictionary<Guid, HealthStatus>> sweep = service.CheckAllClientsHealthAsync();
        await entered.Task;

        // A check racing the delete writes a fresh entry the running sweep must not claim.
        await service.CheckClientHealthAsync(Seeded("doomed"));

        release.SetResult(new HealthCheckResult { IsHealthy = true });
        await sweep;

        service.GetClientHealth(Seeded("doomed")).ShouldNotBeNull();
        announced.ShouldBeEmpty();

        await service.CheckAllClientsHealthAsync();

        service.GetClientHealth(Seeded("doomed")).ShouldBeNull();
        announced.ShouldBe([Seeded("doomed")]);
    }

    #endregion

    #region Single arr instance check

    [Fact]
    public async Task A_reachable_arr_instance_reports_healthy()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);

        ArrHealthStatus status = await BuildService().CheckArrInstanceHealthAsync(Seeded("main"));

        status.IsHealthy.ShouldBeTrue();
        status.InstanceName.ShouldBe("main");
        status.InstanceType.ShouldBe(InstanceType.Sonarr);
        status.ErrorMessage.ShouldBeNull();
    }

    [Fact]
    public async Task An_unknown_arr_instance_id_reports_unhealthy_and_is_not_cached()
    {
        Guid missing = Guid.NewGuid();

        HealthCheckService service = BuildService();
        ArrHealthStatus status = await service.CheckArrInstanceHealthAsync(missing);

        status.IsHealthy.ShouldBeFalse();
        status.ErrorMessage.ShouldBe("Arr instance not found in configuration");
        service.GetArrInstanceHealth(missing).ShouldBeNull();
    }

    [Fact]
    public async Task An_arr_probe_that_throws_reports_unhealthy_with_the_reason()
    {
        SeedArr(InstanceType.Radarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("api key rejected"));

        ArrHealthStatus status = await BuildService().CheckArrInstanceHealthAsync(Seeded("main"));

        status.IsHealthy.ShouldBeFalse();
        status.ErrorMessage.ShouldBe("Error: api key rejected");
        status.InstanceName.ShouldBe("main");
        status.InstanceType.ShouldBe(InstanceType.Radarr);
    }

    #endregion

    #region Arr health events

    [Fact]
    public async Task A_first_unhealthy_arr_check_counts_as_a_degradation()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("down"));

        HealthCheckService service = BuildService();
        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);

        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        ArrInstanceHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeTrue();
        single.IsRecovered.ShouldBeFalse();
    }

    [Fact]
    public async Task A_first_healthy_arr_check_is_neither_degraded_nor_recovered()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);

        HealthCheckService service = BuildService();
        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);

        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        ArrInstanceHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeFalse();
        single.IsRecovered.ShouldBeFalse();
    }

    [Fact]
    public async Task Going_from_healthy_to_unhealthy_raises_an_arr_degradation()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);

        HealthCheckService service = BuildService();
        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);
        ArrProbeThrows(new InvalidOperationException("down"));

        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        raised.ShouldHaveSingleItem().IsDegraded.ShouldBeTrue();
    }

    [Fact]
    public async Task Going_from_unhealthy_to_healthy_raises_an_arr_recovery()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("down"));

        HealthCheckService service = BuildService();
        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);
        _instanceHealthChecker
            .CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>())
            .Returns(Task.CompletedTask);

        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        ArrInstanceHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsRecovered.ShouldBeTrue();
        single.IsDegraded.ShouldBeFalse();
    }

    [Fact]
    public async Task An_arr_that_stays_unhealthy_raises_nothing()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("down"));

        HealthCheckService service = BuildService();
        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);

        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        raised.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_arr_outage_still_recovers_after_a_nameless_failure()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("down"));
        Guid instanceId = Seeded("main");

        HealthCheckService service = BuildService();
        await service.CheckArrInstanceHealthAsync(instanceId);

        ArrInstance instance;
        await using (DataContext context = new(_options))
        {
            ArrConfig config = await context.ArrConfigs.Include(c => c.Instances).FirstAsync();
            instance = config.Instances.Single(i => i.Id == instanceId);
            config.Instances.Remove(instance);
            await context.SaveChangesAsync();
        }

        await service.CheckArrInstanceHealthAsync(instanceId);

        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);
        await using (DataContext context = new(_options))
        {
            await context.AddAsync(instance);
            await context.SaveChangesAsync();
        }

        _instanceHealthChecker
            .CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>())
            .Returns(Task.CompletedTask);

        await service.CheckArrInstanceHealthAsync(instanceId);

        ArrInstanceHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsRecovered.ShouldBeTrue();
        single.Status.InstanceName.ShouldBe("main");
    }

    [Fact]
    public async Task An_unhealthy_arr_with_a_new_error_raises_a_detail_change()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("down"));

        HealthCheckService service = BuildService();
        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);
        ArrProbeThrows(new InvalidOperationException("timeout"));

        await service.CheckArrInstanceHealthAsync(Seeded("main"));

        ArrInstanceHealthChangedEventArgs single = raised.ShouldHaveSingleItem();
        single.IsDegraded.ShouldBeFalse();
        single.IsRecovered.ShouldBeFalse();
        single.Status.ErrorMessage.ShouldBe("Error: timeout");
    }

    [Fact]
    public async Task A_failed_arr_check_carries_the_instance_name_and_type()
    {
        SeedArr(InstanceType.Radarr, "main", enabled: true);
        ArrProbeThrows(new InvalidOperationException("down"));

        HealthCheckService service = BuildService();
        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);

        await service.CheckAllArrInstancesHealthAsync();

        ArrHealthStatus status = raised.ShouldHaveSingleItem().Status;
        status.InstanceName.ShouldBe("main");
        status.InstanceType.ShouldBe(InstanceType.Radarr);
        status.ErrorMessage.ShouldBe("Error: down");
    }

    #endregion

    #region Arr sweep

    [Fact]
    public async Task A_disabled_arr_instance_is_never_probed()
    {
        SeedArr(InstanceType.Sonarr, "enabled", enabled: true);
        SeedArr(InstanceType.Radarr, "disabled", enabled: false);

        IDictionary<Guid, ArrHealthStatus> results = await BuildService().CheckAllArrInstancesHealthAsync();

        results.Keys.ShouldBe([Seeded("enabled")]);
    }

    [Fact]
    public async Task One_failing_arr_instance_does_not_stop_the_sweep()
    {
        SeedArr(InstanceType.Sonarr, "good", enabled: true);
        SeedArr(InstanceType.Radarr, "bad", enabled: true);
        ArrProbeThrows(new InvalidOperationException("unreachable"), forInstanceNamed: "bad");

        IDictionary<Guid, ArrHealthStatus> results = await BuildService().CheckAllArrInstancesHealthAsync();

        results.Count.ShouldBe(2);
        results[Seeded("good")].IsHealthy.ShouldBeTrue();
        results[Seeded("bad")].IsHealthy.ShouldBeFalse();
        results[Seeded("bad")].ErrorMessage.ShouldBe("Error: unreachable");
    }

    [Fact]
    public async Task A_deleted_arr_instance_stops_being_reported()
    {
        SeedArr(InstanceType.Sonarr, "removed", enabled: true);
        SeedArr(InstanceType.Radarr, "kept", enabled: true);

        HealthCheckService service = BuildService();
        await service.CheckAllArrInstancesHealthAsync();

        Guid removedId = Seeded("removed");
        await using (DataContext context = new(_options))
        {
            ArrConfig config = await context.ArrConfigs
                .Include(c => c.Instances)
                .FirstAsync(c => c.Instances.Any(i => i.Id == removedId));
            config.Instances.Remove(config.Instances.First(i => i.Id == removedId));
            await context.SaveChangesAsync();
        }

        await service.CheckAllArrInstancesHealthAsync();

        service.GetAllArrInstanceHealth().Keys.ShouldBe([Seeded("kept")]);
        service.GetArrInstanceHealth(removedId).ShouldBeNull();
    }

    [Fact]
    public async Task Dropping_an_arr_instance_announces_the_removal()
    {
        SeedArr(InstanceType.Sonarr, "removed", enabled: true);
        SeedArr(InstanceType.Radarr, "kept", enabled: true);

        HealthCheckService service = BuildService();
        await service.CheckAllArrInstancesHealthAsync();

        List<Guid> announced = [];
        service.ArrInstanceHealthRemoved += (_, e) => announced.Add(e.InstanceId);

        Guid removedId = Seeded("removed");
        await using (DataContext context = new(_options))
        {
            ArrConfig config = await context.ArrConfigs
                .Include(c => c.Instances)
                .FirstAsync(c => c.Instances.Any(i => i.Id == removedId));
            config.Instances.Remove(config.Instances.First(i => i.Id == removedId));
            await context.SaveChangesAsync();
        }

        await service.CheckAllArrInstancesHealthAsync();

        announced.ShouldBe([removedId]);
    }

    [Fact]
    public async Task A_sweep_in_flight_does_not_drop_an_arr_instance_rechecked_after_it_started()
    {
        SeedArr(InstanceType.Sonarr, "gate", enabled: true);
        SeedArr(InstanceType.Radarr, "flipped", enabled: true);

        HealthCheckService service = BuildService();
        await service.CheckAllArrInstancesHealthAsync();

        await SetArrInstanceEnabledAsync(Seeded("flipped"), enabled: false);

        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _instanceHealthChecker
            .CheckAsync(Arg.Any<InstanceType>(), Arg.Is<ArrInstance>(i => i.Name == "gate"))
            .Returns(_ =>
            {
                entered.TrySetResult();
                return release.Task;
            });

        List<Guid> announced = [];
        service.ArrInstanceHealthRemoved += (_, e) => announced.Add(e.InstanceId);

        Task<IDictionary<Guid, ArrHealthStatus>> sweep = service.CheckAllArrInstancesHealthAsync();
        await entered.Task;

        await SetArrInstanceEnabledAsync(Seeded("flipped"), enabled: true);
        await service.CheckArrInstanceHealthAsync(Seeded("flipped"));

        release.SetResult();
        await sweep;

        service.GetArrInstanceHealth(Seeded("flipped")).ShouldNotBeNull();
        announced.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_arr_sweep_keeps_what_was_already_cached()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);

        HealthCheckService service = BuildService();
        await service.CheckAllArrInstancesHealthAsync();

        _connection.Close();
        IDictionary<Guid, ArrHealthStatus> results = await service.CheckAllArrInstancesHealthAsync();

        results.ShouldBeEmpty();
        service.GetAllArrInstanceHealth().Count.ShouldBe(1);
    }

    #endregion

    #region Check timestamps

    [Fact]
    public async Task A_client_check_stamps_the_time_it_ran()
    {
        Seed(SeedClient("qbit"));
        HealthCheckService service = BuildService();

        HealthStatus probed = await service.CheckClientHealthAsync(Seeded("qbit"));
        probed.LastChecked.ShouldBe(Now);

        HealthStatus missing = await service.CheckClientHealthAsync(Guid.NewGuid());
        missing.LastChecked.ShouldBe(Now);

        ProbeThrows(new InvalidOperationException("boom"));
        HealthStatus failed = await service.CheckClientHealthAsync(Seeded("qbit"));
        failed.LastChecked.ShouldBe(Now);
    }

    [Fact]
    public async Task An_arr_check_stamps_the_time_it_ran()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        HealthCheckService service = BuildService();

        ArrHealthStatus probed = await service.CheckArrInstanceHealthAsync(Seeded("main"));
        probed.LastChecked.ShouldBe(Now);

        ArrHealthStatus missing = await service.CheckArrInstanceHealthAsync(Guid.NewGuid());
        missing.LastChecked.ShouldBe(Now);

        ArrProbeThrows(new InvalidOperationException("api key rejected"));
        ArrHealthStatus failed = await service.CheckArrInstanceHealthAsync(Seeded("main"));
        failed.LastChecked.ShouldBe(Now);
    }

    [Fact]
    public async Task An_arr_sweep_stamps_every_instance_it_probed()
    {
        SeedArr(InstanceType.Sonarr, "reachable", enabled: true);
        SeedArr(InstanceType.Radarr, "broken", enabled: true);
        ArrProbeThrows(new InvalidOperationException("api key rejected"), forInstanceNamed: "broken");

        IDictionary<Guid, ArrHealthStatus> results = await BuildService().CheckAllArrInstancesHealthAsync();

        results[Seeded("reachable")].LastChecked.ShouldBe(Now);
        results[Seeded("broken")].LastChecked.ShouldBe(Now);
    }

    [Fact]
    public async Task Cancelling_a_client_sweep_leaves_no_status_or_event_behind()
    {
        Seed(SeedClient("qbit"));
        (TaskCompletionSource entered, TaskCompletionSource<HealthCheckResult> release) = GateProbeFor("qbit");
        HealthCheckService service = BuildService();
        List<ClientHealthChangedEventArgs> raised = [];
        service.ClientHealthChanged += (_, e) => raised.Add(e);
        using CancellationTokenSource cts = new();

        Task<IDictionary<Guid, HealthStatus>> sweep = service.CheckAllClientsHealthAsync(cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => sweep);
        release.TrySetResult(new HealthCheckResult { IsHealthy = false });
        service.GetClientHealth(Seeded("qbit")).ShouldBeNull();
        raised.ShouldBeEmpty();
    }

    [Fact]
    public async Task Cancelling_an_arr_sweep_leaves_no_status_or_event_behind()
    {
        SeedArr(InstanceType.Sonarr, "main", enabled: true);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _instanceHealthChecker
            .CheckAsync(Arg.Any<InstanceType>(), Arg.Any<ArrInstance>())
            .Returns(_ =>
            {
                entered.TrySetResult();
                return completion.Task;
            });
        HealthCheckService service = BuildService();
        List<ArrInstanceHealthChangedEventArgs> raised = [];
        service.ArrInstanceHealthChanged += (_, e) => raised.Add(e);
        using CancellationTokenSource cts = new();

        Task<IDictionary<Guid, ArrHealthStatus>> sweep = service.CheckAllArrInstancesHealthAsync(cts.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => sweep);
        completion.TrySetResult();
        service.GetArrInstanceHealth(Seeded("main")).ShouldBeNull();
        raised.ShouldBeEmpty();
    }

    #endregion

    private Guid Seeded(string name) => _seededIds[name];

    private void ProbeReturns(HealthCheckResult result, string? forClientNamed = null)
    {
        IDownloadService downloadService = Substitute.For<IDownloadService>();
        downloadService.HealthCheckAsync().Returns(result);
        RegisterDownloadService(downloadService, forClientNamed);
    }

    private void ProbeThrows(Exception exception, string? forClientNamed = null)
    {
        IDownloadService downloadService = Substitute.For<IDownloadService>();
        downloadService.HealthCheckAsync().Returns(Task.FromException<HealthCheckResult>(exception));
        RegisterDownloadService(downloadService, forClientNamed);
    }

    private void RegisterDownloadService(IDownloadService downloadService, string? forClientNamed)
    {
        _downloadServiceFactory
            .GetDownloadService(forClientNamed is null
                ? Arg.Any<DownloadClientConfig>()
                : Arg.Is<DownloadClientConfig>(c => c.Name == forClientNamed))
            .Returns(downloadService);
    }

    private void ArrProbeThrows(Exception exception, string? forInstanceNamed = null)
    {
        _instanceHealthChecker
            .CheckAsync(
                Arg.Any<InstanceType>(),
                forInstanceNamed is null
                    ? Arg.Any<ArrInstance>()
                    : Arg.Is<ArrInstance>(i => i.Name == forInstanceNamed))
            .Returns(Task.FromException(exception));
    }

    private (TaskCompletionSource Entered, TaskCompletionSource<HealthCheckResult> Release) GateProbeFor(string clientName)
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<HealthCheckResult> release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        IDownloadService gated = Substitute.For<IDownloadService>();
        gated.HealthCheckAsync().Returns(_ =>
        {
            entered.TrySetResult();
            return release.Task;
        });
        RegisterDownloadService(gated, clientName);

        return (entered, release);
    }

    private async Task SetClientEnabledAsync(Guid clientId, bool enabled)
    {
        await using DataContext context = new(_options);
        DownloadClientConfig stored = await context.DownloadClients.FirstAsync(c => c.Id == clientId);
        stored.Enabled = enabled;
        await context.SaveChangesAsync();
    }

    private async Task RenameClientAsync(Guid clientId, string name)
    {
        await using DataContext context = new(_options);
        DownloadClientConfig stored = await context.DownloadClients.FirstAsync(c => c.Id == clientId);
        stored.Name = name;
        await context.SaveChangesAsync();
    }

    private async Task SetArrInstanceEnabledAsync(Guid instanceId, bool enabled)
    {
        await using DataContext context = new(_options);
        ArrConfig config = await context.ArrConfigs
            .Include(c => c.Instances)
            .FirstAsync(c => c.Instances.Any(i => i.Id == instanceId));
        config.Instances.First(i => i.Id == instanceId).Enabled = enabled;
        await context.SaveChangesAsync();
    }

    private DownloadClientConfig SeedClient(string name)
    {
        DownloadClientConfig client = new()
        {
            Id = Guid.NewGuid(),
            Enabled = true,
            Name = name,
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri("http://localhost:8080"),
        };

        _seededIds[name] = client.Id;

        return client;
    }

    private void Seed(params DownloadClientConfig[] clients)
    {
        using DataContext context = new(_options);
        context.DownloadClients.AddRange(clients);
        context.SaveChanges();
    }

    private void SeedArr(InstanceType type, string instanceName, bool enabled)
    {
        ArrInstance instance = new()
        {
            Id = Guid.NewGuid(),
            Enabled = enabled,
            Name = instanceName,
            Url = new Uri("http://localhost:8989"),
            ApiKey = "key",
        };

        _seededIds[instanceName] = instance.Id;

        using DataContext context = new(_options);
        context.ArrConfigs.Add(new ArrConfig { Id = Guid.NewGuid(), Type = type, Instances = [instance] });
        context.SaveChanges();
    }

    // The converter refuses to write the sentinel, so the value has to go in behind EF.
    private async Task PoisonAsync(Guid clientId, string property)
    {
        await using DataContext context = new(_options);
        IEntityType entityType = context.Model.FindEntityType(typeof(DownloadClientConfig))!;
        StoreObjectIdentifier table = StoreObjectIdentifier.Create(entityType, StoreObjectType.Table)!.Value;

        string column = entityType.FindProperty(property)!.GetColumnName(table)!;
        string key = entityType.FindProperty(nameof(DownloadClientConfig.Id))!.GetColumnName(table)!;

        await context.Database.ExecuteSqlRawAsync(
            $"UPDATE \"{table.Name}\" SET \"{column}\" = 'fromthefuture' WHERE \"{key}\" = {{0}}",
            clientId);
    }

    private async Task DeleteClientAsync(Guid clientId)
    {
        await using DataContext context = new(_options);
        context.DownloadClients.Remove(await context.DownloadClients.FirstAsync(c => c.Id == clientId));
        await context.SaveChangesAsync();
    }

    private HealthCheckService BuildService()
    {
        ServiceCollection services = new();
        services.AddScoped(_ => new DataContext(_options));
        services.AddScoped(_ => _downloadServiceFactory);
        services.AddScoped(_ => _instanceHealthChecker);

        return new HealthCheckService(
            NullLogger<HealthCheckService>.Instance,
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new FakeTimeProvider(Now));
    }

    public void Dispose()
    {
        _connection.Dispose();
    }
}
