using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Shared.Helpers;
using Microsoft.Data.Sqlite;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Auth;

[Collection("Auth Integration Tests")]
public sealed class JwtKeyReplacementTests
{
    private const string Username = "jwtkeyadmin";
    private const string Password = "JwtKeyPassword123!";

    [Fact]
    public async Task RefreshToken_SurvivesSigningKeyReplacement()
    {
        string configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-jwt-key-replacement-{Guid.NewGuid():N}");
        Directory.CreateDirectory(configDir);

        try
        {
            string refreshToken;
            string oldAccessToken;

            using (StartupWebApplicationFactory first = new(configDir))
            {
                using HttpClient client = first.CreateClient();
                HttpResponseMessage create = await client.PostAsJsonAsync("/api/auth/setup/account", new
                {
                    username = Username,
                    password = Password,
                });
                create.StatusCode.ShouldBe(HttpStatusCode.Created);
                (await client.PostAsJsonAsync("/api/auth/setup/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

                HttpResponseMessage login = await client.PostAsJsonAsync("/api/auth/login", new
                {
                    username = Username,
                    password = Password,
                });
                login.StatusCode.ShouldBe(HttpStatusCode.OK);

                JsonElement tokens = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("tokens");
                refreshToken = tokens.GetProperty("refreshToken").GetString()!;
                oldAccessToken = tokens.GetProperty("accessToken").GetString()!;
            }

            SqliteConnection.ClearAllPools();

            string keyPath = Path.Combine(configDir, "jwt-key.bin");
            byte[] originalKey = File.ReadAllBytes(keyPath);
            originalKey.Length.ShouldBe(Constants.TokenByteLength);
            File.WriteAllBytes(keyPath, [1, 2, 3]);

            using (StartupWebApplicationFactory second = new(configDir))
            {
                using HttpClient client = second.CreateClient();

                using (HttpRequestMessage oldRequest = new(HttpMethod.Get, "/api/account"))
                {
                    oldRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oldAccessToken);
                    (await client.SendAsync(oldRequest)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
                }

                HttpResponseMessage refresh = await client.PostAsJsonAsync("/api/auth/refresh", new { refreshToken });
                refresh.StatusCode.ShouldBe(HttpStatusCode.OK);

                JsonElement tokens = await refresh.Content.ReadFromJsonAsync<JsonElement>();
                string accessToken = tokens.GetProperty("accessToken").GetString()!;
                tokens.GetProperty("refreshToken").GetString().ShouldNotBeNullOrEmpty();

                byte[] replacedKey = File.ReadAllBytes(keyPath);
                replacedKey.Length.ShouldBe(Constants.TokenByteLength);
                replacedKey.ShouldNotBe(originalKey);

                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                (await client.GetAsync("/api/account")).StatusCode.ShouldBe(HttpStatusCode.OK);
            }
        }
        finally
        {
            if (Directory.Exists(configDir))
            {
                Directory.Delete(configDir, recursive: true);
            }
        }
    }
}
