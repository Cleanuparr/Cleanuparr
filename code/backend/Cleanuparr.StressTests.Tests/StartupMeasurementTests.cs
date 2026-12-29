using System.Net;
using System.Text;
using Cleanuparr.StressTests.Driver;
using Shouldly;

namespace Cleanuparr.StressTests.Tests;

public sealed class StartupMeasurementTests
{
    private static readonly DateTimeOffset DriverStarted = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Already_healthy_container_started_before_driver_reports_no_startup_time()
    {
        DateTimeOffset appStarted = DriverStarted.AddHours(-3);
        HealthWaitResult health = new(DriverStarted.AddMilliseconds(5), FirstCheckSucceeded: true);

        StressDriver.ComputeInitialStartupMs(DriverStarted, appStarted, health).ShouldBeNull();
    }

    [Fact]
    public void First_check_success_for_an_app_started_after_the_driver_keeps_the_startup_time()
    {
        DateTimeOffset appStarted = DriverStarted.AddSeconds(1);
        HealthWaitResult health = new(DriverStarted.AddSeconds(3), FirstCheckSucceeded: true);

        StressDriver.ComputeInitialStartupMs(DriverStarted, appStarted, health).ShouldBe(2000);
    }

    [Fact]
    public void Delayed_health_check_reports_startup_time_even_for_an_old_container()
    {
        DateTimeOffset appStarted = DriverStarted.AddHours(-3);
        HealthWaitResult health = new(DriverStarted.AddSeconds(4), FirstCheckSucceeded: false);

        StressDriver.ComputeInitialStartupMs(DriverStarted, appStarted, health).ShouldBe((health.HealthyAt - appStarted).TotalMilliseconds);
    }

    [Fact]
    public async Task Health_wait_reports_whether_the_first_check_succeeded()
    {
        using HttpClient immediateHttp = new(StubHandler.Sequence(HttpStatusCode.OK)) { BaseAddress = new Uri("http://localhost") };
        HealthWaitResult immediate = await new AppApiClient(immediateHttp).WaitForHealthResultAsync(TimeSpan.FromSeconds(1), 1);
        immediate.FirstCheckSucceeded.ShouldBeTrue();

        using HttpClient delayedHttp = new(StubHandler.Sequence(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK)) { BaseAddress = new Uri("http://localhost") };
        HealthWaitResult delayed = await new AppApiClient(delayedHttp).WaitForHealthResultAsync(TimeSpan.FromSeconds(1), 1);
        delayed.FirstCheckSucceeded.ShouldBeFalse();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Queue<HttpStatusCode> _statuses;

        private StubHandler(IEnumerable<HttpStatusCode> statuses)
        {
            _statuses = new Queue<HttpStatusCode>(statuses);
        }

        public static StubHandler Sequence(params HttpStatusCode[] statuses)
        {
            return new StubHandler(statuses);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpStatusCode status = _statuses.Count > 0 ? _statuses.Dequeue() : HttpStatusCode.OK;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            });
        }
    }
}
