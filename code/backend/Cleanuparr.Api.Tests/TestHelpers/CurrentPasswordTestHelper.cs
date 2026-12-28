using Cleanuparr.Api.Features.Auth;

namespace Cleanuparr.Api.Tests.TestHelpers;

/// <summary>
/// Adds the current-password header that account actions require.
/// </summary>
public static class CurrentPasswordTestHelper
{
    public static void AddCurrentPassword(this HttpRequestMessage request, string password)
    {
        request.Headers.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(password));
    }

    public static void AddCurrentPassword(this HttpClient client, string password)
    {
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            CurrentPasswordService.HeaderName, Uri.EscapeDataString(password));
    }
}
