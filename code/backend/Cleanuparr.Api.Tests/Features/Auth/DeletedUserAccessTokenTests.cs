using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Microsoft.Data.Sqlite;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class DeletedUserAccessTokenTests
{
    [Fact]
    public async Task AccessToken_OfUserFromDeletedDatabase_IsRejected()
    {
        string configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-deleted-user-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configDir);

        try
        {
            string oldAccessToken;
            byte[] oldKey;

            using (StartupWebApplicationFactory first = new(configDir))
            {
                using HttpClient client = first.CreateClient();

                HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
                {
                    username = "oldadmin",
                    password = "OldPassword123!"
                });
                create.StatusCode.ShouldBe(HttpStatusCode.Created);

                HttpResponseMessage complete = await client.PostAsJsonAsync("/api/auth/setup/complete", new { });
                complete.StatusCode.ShouldBe(HttpStatusCode.OK);

                HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new
                {
                    username = "oldadmin",
                    password = "OldPassword123!"
                });
                login.StatusCode.ShouldBe(HttpStatusCode.OK);

                oldAccessToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("tokens")
                    .GetProperty("accessToken")
                    .GetString()!;
                oldKey = File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin"));
            }

            SqliteConnection.ClearAllPools();

            foreach (string path in Directory.GetFiles(configDir, "users.db*"))
            {
                File.Delete(path);
            }

            using (StartupWebApplicationFactory second = new(configDir))
            {
                using HttpClient client = second.CreateClient();

                File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin")).SequenceEqual(oldKey).ShouldBeFalse();

                HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
                {
                    username = "newadmin",
                    password = "NewPassword123!"
                });
                create.StatusCode.ShouldBe(HttpStatusCode.Created);

                HttpResponseMessage complete = await client.PostAsJsonAsync("/api/auth/setup/complete", new { });
                complete.StatusCode.ShouldBe(HttpStatusCode.OK);

                HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new
                {
                    username = "newadmin",
                    password = "NewPassword123!"
                });
                login.StatusCode.ShouldBe(HttpStatusCode.OK);
                string freshAccessToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("tokens")
                    .GetProperty("accessToken")
                    .GetString()!;

                using (HttpRequestMessage freshRequest = new(HttpMethod.Get, "/api/configuration/general"))
                {
                    freshRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", freshAccessToken);
                    HttpResponseMessage freshResponse = await client.SendAsync(freshRequest);
                    freshResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
                }

                using (HttpRequestMessage staleRequest = new(HttpMethod.Get, "/api/configuration/general"))
                {
                    staleRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oldAccessToken);
                    HttpResponseMessage staleResponse = await client.SendAsync(staleRequest);
                    staleResponse.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(configDir))
            {
                Directory.Delete(configDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Control_AccessToken_SurvivesRestartWithAccount()
    {
        string configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-kept-user-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configDir);

        try
        {
            string accessToken;
            byte[] originalKey;

            using (StartupWebApplicationFactory first = new(configDir))
            {
                using HttpClient client = first.CreateClient();
                await CreateCompletedAccountAsync(client, "keepadmin", "KeepPassword123!");

                HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new
                {
                    username = "keepadmin",
                    password = "KeepPassword123!"
                });
                login.StatusCode.ShouldBe(HttpStatusCode.OK);
                accessToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("tokens")
                    .GetProperty("accessToken")
                    .GetString()!;
                originalKey = File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin"));
            }

            SqliteConnection.ClearAllPools();

            using (StartupWebApplicationFactory second = new(configDir))
            {
                using HttpClient client = second.CreateClient();

                File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin")).SequenceEqual(originalKey).ShouldBeTrue();

                using HttpRequestMessage request = new(HttpMethod.Get, "/api/configuration/general");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                using HttpResponseMessage response = await client.SendAsync(request);
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(configDir))
            {
                Directory.Delete(configDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Control_HalfFinishedSetup_KeepsSigningKey()
    {
        string configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-half-setup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configDir);

        try
        {
            string setupToken;
            byte[] originalKey;

            using (StartupWebApplicationFactory first = new(configDir))
            {
                using HttpClient client = first.CreateClient();
                HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
                {
                    username = "halfadmin",
                    password = "HalfPassword123!"
                });
                create.StatusCode.ShouldBe(HttpStatusCode.Created);
                setupToken = (await create.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("setupToken")
                    .GetString()!;
                originalKey = File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin"));
            }

            SqliteConnection.ClearAllPools();

            using (StartupWebApplicationFactory second = new(configDir))
            {
                using HttpClient client = second.CreateClient();

                File.ReadAllBytes(Path.Combine(configDir, "jwt-key.bin")).SequenceEqual(originalKey).ShouldBeTrue();

                using HttpRequestMessage request = new(HttpMethod.Post, "/api/auth/setup/2fa/generate");
                request.Headers.Add("X-Setup-Token", setupToken);
                using HttpResponseMessage response = await client.SendAsync(request);
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(configDir))
            {
                Directory.Delete(configDir, recursive: true);
            }
        }
    }

    private static async Task CreateCompletedAccountAsync(HttpClient client, string username, string password)
    {
        HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username,
            password
        });
        create.StatusCode.ShouldBe(HttpStatusCode.Created);

        HttpResponseMessage complete = await client.PostAsJsonAsync("/api/auth/setup/complete", new { });
        complete.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
