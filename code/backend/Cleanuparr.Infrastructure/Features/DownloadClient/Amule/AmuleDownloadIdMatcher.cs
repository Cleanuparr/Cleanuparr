using System.Security.Cryptography;
using System.Text;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

/// <summary>
/// Matches an *arr download id to an aMule file hash.
/// The bridges that present aMule to the *arrs each report the hash in their own form.
/// </summary>
public static class AmuleDownloadIdMatcher
{
    private const string BridgeSuffix = "00000000";

    /// <param name="requestedId">The id from the *arr queue.</param>
    /// <param name="hash">The 32 character ed2k hash from aMule.</param>
    /// <returns>True when the id is the hash, the hash plus eight zeros, or the SHA-1 of the lowercased hash, in any letter case.</returns>
    public static bool IsMatch(string requestedId, string hash)
    {
        if (string.IsNullOrEmpty(requestedId) || string.IsNullOrEmpty(hash))
        {
            return false;
        }

        return requestedId.Equals(hash, StringComparison.OrdinalIgnoreCase)
            || requestedId.Equals(hash + BridgeSuffix, StringComparison.OrdinalIgnoreCase)
            || requestedId.Equals(Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(hash.ToLowerInvariant()))), StringComparison.OrdinalIgnoreCase);
    }
}
