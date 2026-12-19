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

    /// <param name="hash">The 32 character ed2k hash from aMule.</param>
    /// <returns>The hash, the hash plus eight zeros and the SHA-1 of the lowercased hash, or nothing for an empty hash.</returns>
    public static string[] GetCandidateIds(string hash)
    {
        if (string.IsNullOrEmpty(hash))
        {
            return [];
        }

        return [hash, hash + BridgeSuffix, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(hash.ToLowerInvariant())))];
    }

    /// <param name="requestedId">The id from the *arr queue.</param>
    /// <param name="hash">The 32 character ed2k hash from aMule.</param>
    /// <returns>True when the id is the hash, the hash plus eight zeros, or the SHA-1 of the lowercased hash, in any letter case.</returns>
    public static bool IsMatch(string requestedId, string hash)
    {
        if (string.IsNullOrEmpty(requestedId))
        {
            return false;
        }

        return GetCandidateIds(hash).Any(candidate => candidate.Equals(requestedId, StringComparison.OrdinalIgnoreCase));
    }
}
