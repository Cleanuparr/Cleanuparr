using System.Text.Json;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Json;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;

/// <summary>
/// Implementation of µTorrent response parser
/// Handles endpoint-specific parsing of API responses with proper error handling
/// </summary>
public class UTorrentResponseParser : IUTorrentResponseParser
{
    private readonly ILogger<UTorrentResponseParser> _logger;

    public UTorrentResponseParser(ILogger<UTorrentResponseParser> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Reads a number. An unreadable value gives an error, because a priority of 0 removes a torrent.
    /// </summary>
    private static long AsInt64(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Number)
        {
            if (element.TryGetInt64(out long number))
            {
                return number;
            }

            // A whole number with a decimal point, for example 1024000.0.
            if (element.TryGetDecimal(out decimal exact)
                && decimal.Truncate(exact) == exact
                && exact >= long.MinValue
                && exact <= long.MaxValue)
            {
                return (long)exact;
            }
        }
        else if (element.ValueKind is JsonValueKind.String
                 && long.TryParse(element.GetString(), out long text))
        {
            return text;
        }

        throw new JsonException($"cannot read a {element.ValueKind} value as a number");
    }

    private static int AsInt32(JsonElement element)
    {
        long value = AsInt64(element);

        if (value is > int.MaxValue or < int.MinValue)
        {
            throw new JsonException($"the number {value} does not fit in a 32-bit integer");
        }

        return (int)value;
    }

    /// <summary>
    /// Reads text. A number gives its JSON text, and a null value gives an empty string.
    /// </summary>
    private static string AsString(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => element.ToString(),
        };

    /// <inheritdoc/>
    public TorrentListResponse ParseTorrentList(string json)
    {
        try
        {
            TorrentListResponse? response = JsonSerializer.Deserialize<TorrentListResponse>(json, CleanuparrJsonOptions.ExternalApiRead);

            if (response == null)
            {
                throw new UTorrentParsingException("Failed to deserialize torrent list response", json);
            }

            if (response.TorrentsRaw is null)
            {
                throw new UTorrentParsingException("Torrent list response has no torrents array", json);
            }

            foreach (JsonElement[] data in response.TorrentsRaw)
            {
                if (data is not { Length: >= 27 })
                {
                    throw new UTorrentParsingException($"Torrent row has {data?.Length ?? 0} of the 27 expected fields", json);
                }

                response.Torrents.Add(new UTorrentItem
                {
                    Hash = AsString(data[0]),
                    Status = AsInt32(data[1]),
                    Name = AsString(data[2]),
                    Size = AsInt64(data[3]),
                    Progress = AsInt32(data[4]),
                    Downloaded = AsInt64(data[5]),
                    Uploaded = AsInt64(data[6]),
                    RatioRaw = AsInt32(data[7]),
                    UploadSpeed = AsInt32(data[8]),
                    DownloadSpeed = AsInt32(data[9]),
                    ETA = AsInt32(data[10]),
                    Label = AsString(data[11]),
                    PeersConnected = AsInt32(data[12]),
                    PeersInSwarm = AsInt32(data[13]),
                    SeedsConnected = AsInt32(data[14]),
                    SeedsInSwarm = AsInt32(data[15]),
                    Availability = AsInt32(data[16]),
                    QueueOrder = AsInt32(data[17]),
                    Remaining = AsInt64(data[18]),
                    DownloadUrl = AsString(data[19]),
                    RssFeedUrl = AsString(data[20]),
                    StatusMessage = AsString(data[21]),
                    StreamId = AsString(data[22]),
                    DateAdded = AsInt64(data[23]),
                    DateCompleted = AsInt64(data[24]),
                    AppUpdateUrl = AsString(data[25]),
                    SavePath = AsString(data[26])
                });
            }

            // Parse labels
            if (response.LabelsRaw != null)
            {
                foreach (JsonElement[] labelData in response.LabelsRaw)
                {
                    if (labelData is { Length: > 0 })
                    {
                        string labelName = AsString(labelData[0]);

                        if (!string.IsNullOrEmpty(labelName))
                        {
                            response.Labels.Add(labelName);
                        }
                    }
                }
            }

            return response;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse torrent list JSON response");
            throw new UTorrentParsingException($"Failed to parse torrent list response: {ex.Message}", json, ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error parsing torrent list response");
            throw new UTorrentParsingException($"Unexpected error parsing torrent list response: {ex.Message}", json, ex);
        }
    }

    /// <inheritdoc/>
    public FileListResponse ParseFileList(string json)
    {
        try
        {
            FileListResponse? rawResponse = JsonSerializer.Deserialize<FileListResponse>(json, CleanuparrJsonOptions.ExternalApiRead);

            if (rawResponse == null)
            {
                throw new UTorrentParsingException("Failed to deserialize file list response", json);
            }

            FileListResponse response = new();

            if (rawResponse.FilesRaw is null)
            {
                return response;
            }

            List<UTorrentFile> files = new();
            response.Files = files;

            // Parse files from the nested array structure
            if (rawResponse.FilesRaw is { Length: >= 2 })
            {
                response.Hash = AsString(rawResponse.FilesRaw[0]);

                JsonElement filesElement = rawResponse.FilesRaw[1];

                if (filesElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement fileEntry in filesElement.EnumerateArray())
                    {
                        if (fileEntry.ValueKind == JsonValueKind.Array)
                        {
                            JsonElement[] fileData = fileEntry.EnumerateArray().ToArray();

                            if (fileData.Length >= 4)
                            {
                                files.Add(new UTorrentFile
                                {
                                    Name = AsString(fileData[0]),
                                    Size = AsInt64(fileData[1]),
                                    Downloaded = AsInt64(fileData[2]),
                                    Priority = AsInt32(fileData[3]),
                                });
                            }
                        }
                    }
                }
            }

            return response;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse file list JSON response");
            throw new UTorrentParsingException($"Failed to parse file list response: {ex.Message}", json, ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error parsing file list response");
            throw new UTorrentParsingException($"Unexpected error parsing file list response: {ex.Message}", json, ex);
        }
    }

    /// <inheritdoc/>
    public PropertiesResponse ParseProperties(string json)
    {
        try
        {
            PropertiesResponse? rawResponse = JsonSerializer.Deserialize<PropertiesResponse>(json, CleanuparrJsonOptions.ExternalApiRead);

            if (rawResponse == null)
            {
                throw new UTorrentParsingException("Failed to deserialize properties response", json);
            }

            PropertiesResponse response = new();

            // Parse properties from the array structure
            if (rawResponse.PropertiesRaw is { Length: > 0 })
            {
                response.Properties = rawResponse.PropertiesRaw[0]
                    .Deserialize<UTorrentProperties>(CleanuparrJsonOptions.ExternalApiRead) ?? new UTorrentProperties();
            }

            return response;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse properties JSON response");
            throw new UTorrentParsingException($"Failed to parse properties response: {ex.Message}", json, ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error parsing properties response");
            throw new UTorrentParsingException($"Unexpected error parsing properties response: {ex.Message}", json, ex);
        }
    }

    /// <inheritdoc/>
    public LabelListResponse ParseLabelList(string json)
    {
        try
        {
            LabelListResponse? response = JsonSerializer.Deserialize<LabelListResponse>(json, CleanuparrJsonOptions.ExternalApiRead);

            if (response == null)
            {
                throw new UTorrentParsingException("Failed to deserialize label list response", json);
            }

            // Parse labels
            if (response.LabelsRaw != null)
            {
                foreach (JsonElement[] labelData in response.LabelsRaw)
                {
                    if (labelData is { Length: > 0 })
                    {
                        string labelName = AsString(labelData[0]);
                        if (!string.IsNullOrEmpty(labelName))
                        {
                            response.Labels.Add(labelName);
                        }
                    }
                }
            }

            return response;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to parse label list JSON response");
            throw new UTorrentParsingException($"Failed to parse label list response: {ex.Message}", json, ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error parsing label list response");
            throw new UTorrentParsingException($"Unexpected error parsing label list response: {ex.Message}", json, ex);
        }
    }
}
