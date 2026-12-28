using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;

namespace Cleanuparr.Api.Tests.TestHelpers;

public static class TestApiClient
{
    public static async Task<HttpClient> CreateAuthenticatedClientAsync(WebApplicationFactory<Program> factory)
    {
        HttpClient client = factory.CreateClient();
        const string username = "integrationadmin";
        const string password = "IntegrationPassword123!";

        HttpResponseMessage setup = await client.PostAsJsonAsync("/api/auth/setup/account", new { username, password });
        setup.StatusCode.ShouldBe(HttpStatusCode.Created);

        HttpResponseMessage complete = await client.PostAsJsonAsync("/api/auth/setup/complete", new { });
        complete.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        string token = loginBody.GetProperty("tokens").GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
