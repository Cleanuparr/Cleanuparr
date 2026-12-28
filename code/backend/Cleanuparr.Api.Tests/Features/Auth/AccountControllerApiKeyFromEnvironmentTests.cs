using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
[TestCaseOrderer("Cleanuparr.Api.Tests.PriorityOrderer", "Cleanuparr.Api.Tests")]
public class AccountControllerApiKeyFromEnvironmentTests : IClassFixture<AccountControllerApiKeyFromEnvironmentTests.EnvironmentKeyFactory>
{
    private const string ConfiguredKey = "abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789";
    private const string Username = "envkeyadmin";
    private const string Password = "EnvKeyPassword123!";

    private readonly EnvironmentKeyFactory _factory;
    private readonly HttpClient _client;

    private static string? _accessToken;

    public AccountControllerApiKeyFromEnvironmentTests(EnvironmentKeyFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
        _client.AddCurrentPassword(Password);

        if (_accessToken is not null)
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }
    }

    [Fact, TestPriority(0)]
    public async Task CompleteSetupAndLogin()
    {
        HttpResponseMessage createResponse = await _client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = Username,
            password = Password,
        });
        createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);

        HttpResponseMessage completeResponse = await _client.PostAsJsonAsync("/api/auth/setup/complete", new { });
        completeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = Username,
            password = Password,
        });
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement body = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        _accessToken = body.GetProperty("tokens").GetProperty("accessToken").GetString();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
    }

    [Fact, TestPriority(1)]
    public async Task ConfiguredKey_AuthenticatesAndIsReturnedByGetApiKey()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/account/api-key");
        request.AddCurrentPassword(Password);
        request.Headers.Add("X-Api-Key", ConfiguredKey);

        using HttpClient anonymous = _factory.CreateClient();
        HttpResponseMessage response = await anonymous.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("apiKey").GetString().ShouldBe(ConfiguredKey);
    }

    [Fact, TestPriority(1)]
    public async Task ConfiguredKey_InUppercase_Authenticates()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/account/api-key");
        request.AddCurrentPassword(Password);
        request.Headers.Add("X-Api-Key", ConfiguredKey.ToUpperInvariant());

        using HttpClient anonymous = _factory.CreateClient();
        HttpResponseMessage response = await anonymous.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory, TestPriority(1)]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456780")]
    [InlineData("abcdef0123456789")]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef01234567890")]
    public async Task DifferentKey_IsRefused(string key)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/account/api-key");
        request.AddCurrentPassword(Password);
        request.Headers.Add("X-Api-Key", key);

        using HttpClient anonymous = _factory.CreateClient();
        HttpResponseMessage response = await anonymous.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact, TestPriority(2)]
    public async Task GetAccount_ReportsTheKeyComesFromTheEnvironment()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/account");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("apiKeyFromEnvironment").GetBoolean().ShouldBeTrue();
    }

    [Fact, TestPriority(3)]
    public async Task RegenerateApiKey_WithBearerToken_ReturnsConflictAndKeepsTheKey()
    {
        HttpResponseMessage response = await _client.PostAsJsonAsync("/api/account/api-key/regenerate", new { });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).ShouldContain(ConfigurationKeys.ApiKey);
        await AssertKeyUnchanged();
    }

    [Fact, TestPriority(4)]
    public async Task RegenerateApiKey_WithApiKeyHeader_ReturnsConflictAndKeepsTheKey()
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/api/account/api-key/regenerate");
        request.AddCurrentPassword(Password);
        request.Headers.Add("X-Api-Key", ConfiguredKey);
        request.Content = JsonContent.Create(new { });

        using HttpClient anonymous = _factory.CreateClient();
        HttpResponseMessage response = await anonymous.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).ShouldContain(ConfigurationKeys.ApiKey);
        await AssertKeyUnchanged();
    }

    private async Task AssertKeyUnchanged()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/account/api-key");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("apiKey").GetString().ShouldBe(ConfiguredKey);
    }

    public sealed class EnvironmentKeyFactory : CustomWebApplicationFactory
    {
        public EnvironmentKeyFactory()
        {
            Environment.SetEnvironmentVariable(ConfigurationKeys.ApiKey, ConfiguredKey);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);

            Environment.SetEnvironmentVariable(ConfigurationKeys.ApiKey, null);
            ApiKeyConfigProvider.Initialize(new ConfigurationBuilder().Build());
        }
    }
}
