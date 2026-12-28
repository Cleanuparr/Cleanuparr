using Cleanuparr.Shared.Helpers;

namespace Cleanuparr.Infrastructure.Helpers;

public class FileReader
{
    private readonly HttpClient _httpClient;
    
    public FileReader(IHttpClientFactory httpClientFactory)
    {
        _httpClient = httpClientFactory.CreateClient(Constants.HttpClientWithRetryName);
    }
    
    /// <summary>
    /// Whether a configured path points at a remote URL rather than a file on disk.
    /// An absolute local path parses as a file:// URI, so the scheme has to be checked.
    /// </summary>
    public static bool IsRemote(string? path) =>
        Uri.TryCreate(path, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// Resolves a configured path to something the file system understands, unwrapping a file:// URI to the path it points at.
    /// </summary>
    public static string ToLocalPath(string path) =>
        Uri.TryCreate(path, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeFile
            ? uri.LocalPath
            : path;

    /// <summary>
    /// Reads content from either a local file or HTTP(S) URL
    /// Extracted from BlocklistProvider.ReadContentAsync for reuse
    /// </summary>
    /// <param name="path">File path or URL</param>
    /// <param name="cancellationToken">Cancels waiting for the remote reply or the local read</param>
    /// <returns>Array of lines from the content</returns>
    public async Task<string[]> ReadContentAsync(string path, CancellationToken cancellationToken)
    {
        if (IsRemote(path))
        {
            return await ReadFromUrlAsync(path, cancellationToken);
        }

        string localPath = ToLocalPath(path);

        if (File.Exists(localPath))
        {
            return await File.ReadAllLinesAsync(localPath, cancellationToken);
        }

        throw new ArgumentException($"File not found: {path}");
    }

    private async Task<string[]> ReadFromUrlAsync(string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        
        return (await response.Content.ReadAsStringAsync(cancellationToken))
            .Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
    }
}