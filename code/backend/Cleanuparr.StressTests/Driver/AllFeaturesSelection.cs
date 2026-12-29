namespace Cleanuparr.StressTests.Driver;

public static class AllFeaturesSelection
{
    public static readonly IReadOnlyList<AllFeaturesFeature> All =
    [
        AllFeaturesFeature.QueueCleaner,
        AllFeaturesFeature.MalwareBlocker,
        AllFeaturesFeature.DownloadCleaner,
        AllFeaturesFeature.Seeker,
        AllFeaturesFeature.CustomFormatScoreSync,
    ];

    public static bool TryParse(string? raw, out IReadOnlyList<AllFeaturesFeature> features, out string error)
    {
        features = All;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        HashSet<AllFeaturesFeature> chosen = [];
        foreach (string token in raw.Split(','))
        {
            string trimmed = token.Trim();
            if (!TryParseFeature(trimmed, out AllFeaturesFeature feature))
            {
                error = $"unknown feature '{trimmed}'. Expected queue-cleaner, malware-blocker, download-cleaner, seeker or cfsync.";
                return false;
            }

            if (!chosen.Add(feature))
            {
                error = $"duplicate feature '{Name(feature)}'";
                return false;
            }
        }

        if (chosen.Contains(AllFeaturesFeature.CustomFormatScoreSync) && !chosen.Contains(AllFeaturesFeature.Seeker))
        {
            error = "cfsync requires seeker: the custom format score sync job only runs while proactive search is enabled";
            return false;
        }

        features = All.Where(chosen.Contains).ToList();
        return true;
    }

    public static string FormatScenarioName(IReadOnlyList<AllFeaturesFeature> features)
    {
        List<AllFeaturesFeature> ordered = All.Where(features.Contains).ToList();
        if (ordered.Count == All.Count)
        {
            return "all-features";
        }

        return $"all-features ({string.Join('+', ordered.Select(Name))})";
    }

    private static bool TryParseFeature(string raw, out AllFeaturesFeature feature)
    {
        switch (raw.ToLowerInvariant())
        {
            case "queue-cleaner":
                feature = AllFeaturesFeature.QueueCleaner;
                return true;
            case "malware-blocker":
                feature = AllFeaturesFeature.MalwareBlocker;
                return true;
            case "download-cleaner":
                feature = AllFeaturesFeature.DownloadCleaner;
                return true;
            case "seeker":
                feature = AllFeaturesFeature.Seeker;
                return true;
            case "cfsync":
                feature = AllFeaturesFeature.CustomFormatScoreSync;
                return true;
            default:
                feature = default;
                return false;
        }
    }

    private static string Name(AllFeaturesFeature feature)
    {
        return feature switch
        {
            AllFeaturesFeature.QueueCleaner => "queue-cleaner",
            AllFeaturesFeature.MalwareBlocker => "malware-blocker",
            AllFeaturesFeature.DownloadCleaner => "download-cleaner",
            AllFeaturesFeature.Seeker => "seeker",
            AllFeaturesFeature.CustomFormatScoreSync => "cfsync",
            _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null),
        };
    }
}
