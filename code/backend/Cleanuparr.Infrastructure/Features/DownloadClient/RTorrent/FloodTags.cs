namespace Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;

/// <summary>
/// Reads and writes the percent-encoded, comma-separated tag list Flood stores in rTorrent's d.custom1.
/// </summary>
public static class FloodTags
{
    /// <summary>
    /// Splits a label into its decoded tags.
    /// </summary>
    public static IReadOnlyList<string> Parse(string? label)
    {
        if (string.IsNullOrEmpty(label))
        {
            return [];
        }

        return label
            .Split(',')
            .Select(Uri.UnescapeDataString)
            .Where(tag => tag.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Appends the encoded tag to the label, keeping existing segments untouched.
    /// </summary>
    /// <returns>The new label, or <see langword="null"/> when the tag is already present.</returns>
    public static string? Append(string? label, string tag)
    {
        if (Parse(label).Contains(tag, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        string encoded = Uri.EscapeDataString(tag);

        return string.IsNullOrEmpty(label) ? encoded : $"{label},{encoded}";
    }
}
