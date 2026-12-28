using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Features.Arr;

public class ArrCredentialUrlTests
{
    [Fact]
    public async Task CreateAndTestInstance_WithCredentialsInUrl_ReturnsBadRequest()
    {
        using CustomWebApplicationFactory factory = new();
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);
        const string secret = "very-secret-pass";

        HttpResponseMessage createInternal = await client.PostAsJsonAsync("/api/configuration/sonarr/instances", new
        {
            name = "sonarr-cred-url",
            url = $"http://user:{secret}@localhost:9100",
            apiKey = "key",
            version = 3,
        });
        createInternal.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string internalBody = await createInternal.Content.ReadAsStringAsync();
        internalBody.ShouldContain("Credentials in the URL are not supported. Use the API key field instead.");
        internalBody.ShouldNotContain(secret);

        HttpResponseMessage createExternal = await client.PostAsJsonAsync("/api/configuration/sonarr/instances", new
        {
            name = "sonarr-cred-external",
            url = "http://localhost:9100",
            externalUrl = $"http://user:{secret}@sonarr.example.com",
            apiKey = "key",
            version = 3,
        });
        createExternal.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string externalBody = await createExternal.Content.ReadAsStringAsync();
        externalBody.ShouldContain("Credentials in the External URL are not supported. Use the API key field instead.");
        externalBody.ShouldNotContain(secret);

        HttpResponseMessage test = await client.PostAsJsonAsync("/api/configuration/sonarr/instances/test", new
        {
            url = $"http://user:{secret}@localhost:9100",
            apiKey = "key",
            version = 3,
        });
        test.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await test.Content.ReadAsStringAsync())
            .ShouldContain("Credentials in the URL are not supported. Use the API key field instead.");

        HttpResponseMessage config = await client.GetAsync("/api/configuration/sonarr");
        config.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement configBody = await config.Content.ReadFromJsonAsync<JsonElement>();
        configBody.GetProperty("instances").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task UpdateInstance_WithCredentialsInUrl_ReturnsBadRequestWithoutSaving()
    {
        using CustomWebApplicationFactory factory = new();
        using HttpClient client = await TestApiClient.CreateAuthenticatedClientAsync(factory);
        const string secret = "very-secret-pass";

        HttpResponseMessage create = await client.PostAsJsonAsync("/api/configuration/sonarr/instances", new
        {
            name = "sonarr-original",
            url = "http://localhost:9100",
            apiKey = "key",
            version = 3,
        });
        create.StatusCode.ShouldBe(HttpStatusCode.Created);
        Guid id = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        HttpResponseMessage update = await client.PutAsJsonAsync($"/api/configuration/sonarr/instances/{id}", new
        {
            name = "sonarr-renamed",
            url = $"http://user:{secret}@localhost:9100",
            apiKey = "key",
            version = 3,
        });
        update.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        string updateBody = await update.Content.ReadAsStringAsync();
        updateBody.ShouldContain("Credentials in the URL are not supported. Use the API key field instead.");
        updateBody.ShouldNotContain(secret);

        JsonElement config = await (await client.GetAsync("/api/configuration/sonarr")).Content.ReadFromJsonAsync<JsonElement>();
        JsonElement instance = config.GetProperty("instances").EnumerateArray().Single();
        instance.GetProperty("name").GetString().ShouldBe("sonarr-original");
        instance.GetProperty("url").GetString().ShouldBe("http://localhost:9100/");
    }
}
