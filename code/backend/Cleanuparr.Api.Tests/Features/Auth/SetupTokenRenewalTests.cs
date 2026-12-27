using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

/// <summary>
/// Covers continuing an unfinished setup by entering the account credentials again.
/// </summary>
[Collection("Auth Integration Tests")]
[TestCaseOrderer("Cleanuparr.Api.Tests.PriorityOrderer", "Cleanuparr.Api.Tests")]
public class SetupTokenRenewalTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Username = "renewaladmin";
    private const string Password = "RenewalPassword123!";

    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public SetupTokenRenewalTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact, TestPriority(0)]
    public async Task CreateAccount_WithTheSameCredentials_ReturnsAWorkingToken()
    {
        HttpResponseMessage created = await PostAccountAsync(Username, Password);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        JsonElement createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();

        HttpResponseMessage renewed = await PostAccountAsync(Username.ToUpperInvariant(), Password);

        renewed.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement renewedBody = await renewed.Content.ReadFromJsonAsync<JsonElement>();
        renewedBody.GetProperty("userId").GetGuid().ShouldBe(createdBody.GetProperty("userId").GetGuid());

        await GenerateTotpSecretAsync(renewedBody.GetProperty("setupToken").GetString()!);
    }

    [Theory, TestPriority(1)]
    [InlineData(Username, "WrongPassword123!")]
    [InlineData("someone-else", Password)]
    public async Task CreateAccount_WithWrongCredentials_IsRefusedAndLocksTheAccount(string username, string password)
    {
        await SetLockoutAsync(0, null);

        HttpResponseMessage response = await PostAccountAsync(username, password);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("setupToken");
        User user = await CurrentUserAsync();
        user.FailedLoginAttempts.ShouldBe(1);
        user.LockoutEnd.ShouldNotBeNull();
    }

    [Fact, TestPriority(2)]
    public async Task CreateAccount_WhileLocked_RefusesTheRightCredentials()
    {
        await SetLockoutAsync(3, DateTimeOffset.UtcNow.AddMinutes(5));

        HttpResponseMessage response = await PostAccountAsync(Username, Password);

        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await CurrentUserAsync()).FailedLoginAttempts.ShouldBe(3);
    }

    [Fact, TestPriority(3)]
    public async Task CreateAccount_AfterTheLockout_ResetsFailedAttempts()
    {
        await SetLockoutAsync(3, DateTimeOffset.UtcNow.AddMinutes(-1));

        HttpResponseMessage response = await PostAccountAsync(Username, Password);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        User user = await CurrentUserAsync();
        user.FailedLoginAttempts.ShouldBe(0);
        user.LockoutEnd.ShouldBeNull();
    }

    [Fact, TestPriority(4)]
    public async Task Generate2fa_AfterVerifying_TurnsOffTwoFactorUntilVerifiedAgain()
    {
        string token = await RenewTokenAsync();
        string secret = await GenerateTotpSecretAsync(token);
        using HttpRequestMessage verify = new(HttpMethod.Post, "/api/auth/setup/2fa/verify");
        verify.Headers.Add("X-Setup-Token", token);
        verify.Content = JsonContent.Create(new { code = TotpTestHelper.GenerateTotpCode(secret) });
        (await _client.SendAsync(verify)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CurrentUserAsync()).TotpEnabled.ShouldBeTrue();

        string newSecret = await GenerateTotpSecretAsync(await RenewTokenAsync());

        newSecret.ShouldNotBe(secret);
        User user = await CurrentUserAsync();
        user.TotpEnabled.ShouldBeFalse();
        user.TotpSecret.ShouldBe(newSecret);
    }

    [Fact, TestPriority(5)]
    public async Task CompleteSetup_KeepsTheLockoutAndEndsRenewal()
    {
        await SetLockoutAsync(3, DateTimeOffset.UtcNow.AddMinutes(5));

        HttpResponseMessage completed = await _client.PostAsync("/api/auth/setup/complete", null);

        completed.StatusCode.ShouldBe(HttpStatusCode.OK);
        User user = await CurrentUserAsync();
        user.FailedLoginAttempts.ShouldBe(3);
        user.LockoutEnd.ShouldNotBeNull();

        HttpResponseMessage response = await PostAccountAsync(Username, Password);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    private Task<HttpResponseMessage> PostAccountAsync(string username, string password)
    {
        return _client.PostAsJsonAsync("/api/auth/setup/account", new { username, password });
    }

    private async Task<string> RenewTokenAsync()
    {
        HttpResponseMessage response = await PostAccountAsync(Username, Password);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("setupToken").GetString()!;
    }

    private async Task<string> GenerateTotpSecretAsync(string setupToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/setup/2fa/generate");
        request.Headers.Add("X-Setup-Token", setupToken);
        HttpResponseMessage response = await _client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secret").GetString()!;
    }

    private async Task SetLockoutAsync(int failedAttempts, DateTimeOffset? lockoutEnd)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();
        User user = await context.Users.FirstAsync();
        user.FailedLoginAttempts = failedAttempts;
        user.LockoutEnd = lockoutEnd;
        await context.SaveChangesAsync();
    }

    private async Task<User> CurrentUserAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        UsersContext context = scope.ServiceProvider.GetRequiredService<UsersContext>();

        return await context.Users.AsNoTracking().FirstAsync();
    }
}
