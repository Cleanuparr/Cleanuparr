using System.Security.Claims;
using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

public sealed class CurrentPasswordServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly UsersContext _usersContext;
    private readonly IPasswordService _passwordService;
    private readonly CurrentPasswordService _sut;
    private readonly Guid _userId = Guid.NewGuid();

    public CurrentPasswordServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        DbContextOptions<UsersContext> options = new DbContextOptionsBuilder<UsersContext>()
            .UseSqlite(_connection)
            .Options;

        _usersContext = new UsersContext(options);
        _usersContext.Database.EnsureCreated();
        _usersContext.Users.Add(new User
        {
            Id = _userId,
            Username = "admin",
            PasswordHash = "hash",
            TotpSecret = string.Empty,
            ApiKey = "key",
            SetupCompleted = true
        });
        _usersContext.SaveChanges();

        _passwordService = Substitute.For<IPasswordService>();
        FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
        LoginAttemptTracker tracker = new(_usersContext, NullLogger<LoginAttemptTracker>.Instance, clock);

        ProblemDetailsFactory problemDetailsFactory = Substitute.For<ProblemDetailsFactory>();
        problemDetailsFactory
            .CreateProblemDetails(
                Arg.Any<HttpContext>(),
                Arg.Any<int?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>())
            .Returns(call => new ProblemDetails
            {
                Status = call.ArgAt<int?>(1),
                Title = call.ArgAt<string?>(2),
                Detail = call.ArgAt<string?>(4),
            });

        _sut = new CurrentPasswordService(_usersContext, _passwordService, tracker, problemDetailsFactory);
    }

    [Fact]
    public async Task ValidateAsync_CancelledRequest_StopsWaitingForTheLock()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();
        DefaultHttpContext context = CreateContext(cts.Token);

        Task<IActionResult?> act = _sut.ValidateAsync(context);

        await Should.ThrowAsync<OperationCanceledException>(() => act);
    }

    [Fact]
    public async Task ValidateAsync_AbortedDuringPasswordCheck_StillCountsFailure()
    {
        using CancellationTokenSource cts = new();
        DefaultHttpContext context = CreateContext(cts.Token);
        _passwordService.VerifyPassword(Arg.Any<string>(), Arg.Any<string>()).Returns(_ =>
        {
            cts.Cancel();
            return false;
        });

        IActionResult? result = await _sut.ValidateAsync(context);

        result.ShouldNotBeNull();
        User user = await _usersContext.Users.AsNoTracking().FirstAsync(u => u.Id == _userId);
        user.FailedLoginAttempts.ShouldBe(1);
        user.LockoutEnd.ShouldNotBeNull();
    }

    private DefaultHttpContext CreateContext(CancellationToken token)
    {
        DefaultHttpContext context = new() { RequestAborted = token };
        context.Request.Headers[CurrentPasswordService.HeaderName] = "wrong-password";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, _userId.ToString())], "test"));
        return context;
    }

    public void Dispose()
    {
        _usersContext.Dispose();
        _connection.Dispose();
    }
}
