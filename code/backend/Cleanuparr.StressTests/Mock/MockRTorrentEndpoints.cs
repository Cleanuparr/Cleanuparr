using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Cleanuparr.StressTests.Generators;

namespace Cleanuparr.StressTests.Mock;

/// <summary>
/// rTorrent XML-RPC endpoints served by the same Kestrel host as the arr mock.
/// Every mutation is acknowledged without changing the torrent list.
/// </summary>
public sealed class MockRTorrentEndpoints
{
    private static readonly string[] StringFields =
    [
        "d.hash",
        "d.name",
        "d.custom1",
        "d.base_path",
        "d.directory",
        "f.path",
    ];

    private readonly MockClientSource _source;

    public MockRTorrentEndpoints(TorrentDataGenerator generator)
    {
        _source = new MockClientSource(generator);
    }

    public void Map(WebApplication app)
    {
        app.MapPost("/RPC2", async (HttpContext ctx) =>
        {
            string body;
            using (StreamReader reader = new(ctx.Request.Body, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync(ctx.RequestAborted);
            }

            XDocument request;
            try
            {
                request = XDocument.Parse(body);
            }
            catch (System.Xml.XmlException)
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            string method = request.Root?.Element("methodName")?.Value ?? string.Empty;
            List<XElement> parameters = ReadParamValues(request);
            await HandleAsync(ctx, method, parameters);
        });
    }

    private async Task HandleAsync(HttpContext ctx, string method, List<XElement> parameters)
    {
        switch (method)
        {
            case "system.client_version":
                await WriteValueAsync(ctx, new XElement("value", new XElement("string", "0.13.8")));
                return;

            case "system.multicall":
                await WriteSystemMulticallAsync(ctx, parameters);
                return;

            case "d.multicall2":
                await WriteMulticall2Async(ctx, parameters);
                return;

            case "f.multicall":
                await WriteFileMulticallAsync(ctx, parameters);
                return;

            case "t.multicall":
                await WriteTrackerMulticallAsync(ctx, parameters);
                return;

            case "d.erase":
            case "d.stop":
            case "d.pause":
            case "d.start":
            case "d.resume":
            case "d.close":
            case "d.open":
            case "d.custom1.set":
            case "f.priority.set":
                await WriteValueAsync(ctx, IntegerValue(0));
                return;
        }

        if (method is "d.hash" or "d.name" or "d.is_private" or "d.size_bytes" or "d.completed_bytes"
            or "d.down.rate" or "d.ratio" or "d.state" or "d.complete" or "d.timestamp.finished"
            or "d.custom1" or "d.base_path" or "d.directory" or "d.is_active" or "d.is_multi_file")
        {
            string hash = parameters.Count > 0 ? ReadString(parameters[0]) ?? string.Empty : string.Empty;
            TorrentData? torrent = _source.Find(hash);
            if (torrent is null)
            {
                await WriteFaultAsync(ctx, -501, "Could not find info-hash.");
                return;
            }

            await WriteValueAsync(ctx, TypedValue(GetTorrentField(torrent, method)));
            return;
        }

        await WriteFaultAsync(ctx, -501, $"Method '{method}' not defined");
    }

    private async Task WriteSystemMulticallAsync(HttpContext ctx, List<XElement> parameters)
    {
        if (parameters.Count == 0)
        {
            await WriteFaultAsync(ctx, -501, "Missing multicall argument");
            return;
        }

        List<XElement> calls = ReadArrayValues(parameters[0]);
        List<string> methods = [];
        List<string> hashes = [];
        List<string> hashBuffer = [];
        foreach (XElement call in calls)
        {
            Dictionary<string, XElement> members = ReadStruct(call);
            string callMethod = members.TryGetValue("methodName", out XElement? methodValue)
                ? ReadString(methodValue) ?? string.Empty
                : string.Empty;
            string callHash = string.Empty;
            if (members.TryGetValue("params", out XElement? paramsValue))
            {
                List<XElement> callParams = ReadArrayValues(paramsValue);
                if (callParams.Count > 0)
                {
                    callHash = ReadString(callParams[0]) ?? string.Empty;
                }
            }

            methods.Add(callMethod);
            hashBuffer.Add(callHash);
        }

        string cacheKey = $"system.multicall:{string.Join(",", hashes)}:{string.Join(",", hashBuffer)}:{string.Join(",", methods)}";
        byte[] cached = _source.Cached(cacheKey, () =>
        {
            List<XElement> entries = [];
            for (int i = 0; i < methods.Count; i++)
            {
                entries.Add(BuildMulticallEntry(methods[i], hashBuffer[i]));
            }

            return SerializeResponse(new XElement("value", new XElement("array", new XElement("data", entries))));
        });
        await MockResponseWriter.WriteBytesAsync(ctx, "text/xml", cached);
    }

    private XElement BuildMulticallEntry(string method, string hash)
    {
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            return new XElement(
                "value",
                new XElement(
                    "struct",
                    new XElement(
                        "member",
                        new XElement("name", "faultCode"),
                        new XElement("value", new XElement("i4", -501))),
                    new XElement(
                        "member",
                        new XElement("name", "faultString"),
                        new XElement("value", new XElement("string", "Could not find info-hash.")))));
        }

        XElement value = TypedValue(GetTorrentField(torrent, method));
        return new XElement("value", new XElement("array", new XElement("data", value)));
    }

    private async Task WriteMulticall2Async(HttpContext ctx, List<XElement> parameters)
    {
        string[] fields = parameters.Skip(2).Select(ReadString).Where(field => !string.IsNullOrEmpty(field)).Select(field => field!).ToArray();
        string key = "d.multicall2:" + string.Join(",", fields);
        byte[] cached = _source.Cached(key, () =>
        {
            List<XElement> rows = [];
            foreach (TorrentData torrent in _source.Torrents)
            {
                rows.Add(TorrentRow(torrent, fields));
            }

            return SerializeResponse(new XElement("value", new XElement("array", new XElement("data", rows))));
        });
        await MockResponseWriter.WriteBytesAsync(ctx, "text/xml", cached);
    }

    private async Task WriteFileMulticallAsync(HttpContext ctx, List<XElement> parameters)
    {
        string hash = parameters.Count > 0 ? ReadString(parameters[0]) ?? string.Empty : string.Empty;
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            await WriteFaultAsync(ctx, -501, "Could not find info-hash.");
            return;
        }

        string[] fields = parameters.Skip(2)
            .Select(ReadString)
            .Where(field => !string.IsNullOrEmpty(field))
            .Select(field => field!.TrimEnd('='))
            .ToArray();
        byte[] cached = _source.Cached($"f.multicall:{torrent.Index}:{string.Join(",", fields)}", () =>
        {
            List<XElement> rows = [];
            foreach (TorrentFileData file in _source.Files(torrent.Index))
            {
                long sizeChunks = Math.Max(1, (file.Size + 1024 * 1024 - 1) / (1024 * 1024));
                long completedChunks = (long)Math.Round(sizeChunks * torrent.Progress);
                List<XElement> cells = [];
                foreach (string field in fields)
                {
                    object? value = field switch
                    {
                        "f.path" => file.Name,
                        "f.size_bytes" => file.Size,
                        "f.priority" => 1L,
                        "f.completed_chunks" => completedChunks,
                        "f.size_chunks" => sizeChunks,
                        _ => null,
                    };

                    if (value is not null)
                    {
                        cells.Add(TypedValue(value));
                    }
                }

                rows.Add(new XElement("value", new XElement("array", new XElement("data", cells))));
            }

            return SerializeResponse(new XElement("value", new XElement("array", new XElement("data", rows))));
        });
        await MockResponseWriter.WriteBytesAsync(ctx, "text/xml", cached);
    }

    private async Task WriteTrackerMulticallAsync(HttpContext ctx, List<XElement> parameters)
    {
        string hash = parameters.Count > 0 ? ReadString(parameters[0]) ?? string.Empty : string.Empty;
        TorrentData? torrent = _source.Find(hash);
        if (torrent is null)
        {
            await WriteFaultAsync(ctx, -501, "Could not find info-hash.");
            return;
        }

        XElement row = new(
            "value",
            new XElement(
                "array",
                new XElement(
                    "data",
                    new XElement("value", new XElement("string", torrent.TrackerUrl)))));
        XElement value = new("value", new XElement("array", new XElement("data", row)));
        await WriteValueAsync(ctx, value);
    }

    private XElement TorrentRow(TorrentData torrent, string[] fields)
    {
        List<XElement> cells = [];
        foreach (string rawField in fields)
        {
            string field = rawField.TrimEnd('=');
            cells.Add(TypedValue(GetTorrentField(torrent, field)));
        }

        return new XElement("value", new XElement("array", new XElement("data", cells)));
    }

    private static object GetTorrentField(TorrentData torrent, string field)
    {
        string name = field.TrimEnd('=');
        return name switch
        {
            "d.hash" => torrent.Hash,
            "d.name" => torrent.Name,
            "d.is_private" => torrent.IsPrivate ? 1L : 0L,
            "d.size_bytes" => torrent.TotalSize,
            "d.completed_bytes" => torrent.Downloaded,
            "d.down.rate" => torrent.DownloadSpeed,
            "d.ratio" => (long)Math.Round(torrent.Ratio * 1000.0),
            "d.state" => 1L,
            "d.complete" => torrent.IsCompleted ? 1L : 0L,
            "d.timestamp.finished" => torrent.IsCompleted ? torrent.CompletedOn?.ToUnixTimeSeconds() ?? 0L : 0L,
            "d.custom1" => torrent.Category,
            "d.base_path" => $"{torrent.SavePath}/{torrent.Name}",
            "d.directory" => torrent.SavePath,
            "d.is_active" => 1L,
            "d.is_multi_file" => 1L,
            _ => 0L,
        };
    }

    private static XElement TypedValue(object value)
    {
        return value switch
        {
            string text => new XElement("value", new XElement("string", text)),
            long number => new XElement("value", new XElement("i8", number.ToString(CultureInfo.InvariantCulture))),
            int number => new XElement("value", new XElement("i8", number.ToString(CultureInfo.InvariantCulture))),
            bool flag => new XElement("value", new XElement("boolean", flag ? "1" : "0")),
            _ => new XElement("value", new XElement("string", value.ToString() ?? string.Empty)),
        };
    }

    private static XElement IntegerValue(long value)
    {
        return new XElement("value", new XElement("i8", value.ToString(CultureInfo.InvariantCulture)));
    }

    private static List<XElement> ReadParamValues(XDocument document)
    {
        return document.Root?
            .Element("params")?
            .Elements("param")
            .Select(parameter => parameter.Element("value"))
            .Where(value => value is not null)
            .Select(value => value!)
            .ToList() ?? [];
    }

    private static List<XElement> ReadArrayValues(XElement value)
    {
        return value.Element("array")?
            .Element("data")?
            .Elements("value")
            .ToList() ?? [];
    }

    private static Dictionary<string, XElement> ReadStruct(XElement value)
    {
        Dictionary<string, XElement> members = new(StringComparer.Ordinal);
        XElement? structElement = value.Element("struct");
        if (structElement is null)
        {
            return members;
        }

        foreach (XElement member in structElement.Elements("member"))
        {
            string? name = member.Element("name")?.Value;
            XElement? memberValue = member.Element("value");
            if (!string.IsNullOrEmpty(name) && memberValue is not null)
            {
                members[name] = memberValue;
            }
        }

        return members;
    }

    private static string? ReadString(XElement value)
    {
        XElement? stringElement = value.Element("string");
        if (stringElement is not null)
        {
            return stringElement.Value;
        }

        if (!value.HasElements)
        {
            return value.Value;
        }

        return null;
    }

    private static byte[] SerializeResponse(XElement value)
    {
        XElement response = new("methodResponse", new XElement("params", new XElement("param", value)));
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + response.ToString(SaveOptions.DisableFormatting);
        return Encoding.UTF8.GetBytes(xml);
    }

    private static async Task WriteValueAsync(HttpContext ctx, XElement value)
    {
        await MockResponseWriter.WriteBytesAsync(ctx, "text/xml", SerializeResponse(value));
    }

    private static async Task WriteFaultAsync(HttpContext ctx, int code, string message)
    {
        XElement fault = new(
            "methodResponse",
            new XElement(
                "fault",
                new XElement(
                    "value",
                    new XElement(
                        "struct",
                        new XElement(
                            "member",
                            new XElement("name", "faultCode"),
                            new XElement("value", new XElement("i4", code))),
                        new XElement(
                            "member",
                            new XElement("name", "faultString"),
                            new XElement("value", new XElement("string", message)))))));
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + fault.ToString(SaveOptions.DisableFormatting);
        await MockResponseWriter.WriteBytesAsync(ctx, "text/xml", Encoding.UTF8.GetBytes(xml));
    }
}
