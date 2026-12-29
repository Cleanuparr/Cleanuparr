namespace Cleanuparr.StressTests.Common;

public static class MockTopology
{
    public const int ClientPortOffset = 100;

    public static int ArrPort(int basePort, int index) => basePort + index;

    public static int ClientPort(int basePort, int index) => basePort + ClientPortOffset + index;

    public static string ArrUrl(string mockUrl, int index)
    {
        Uri baseUri = new(mockUrl, UriKind.Absolute);
        UriBuilder builder = new(baseUri)
        {
            Port = ArrPort(baseUri.Port, index),
            Path = string.Empty,
        };
        return builder.Uri.ToString().TrimEnd('/');
    }

    public static string ClientUrl(string mockUrl, int index)
    {
        Uri baseUri = new(mockUrl, UriKind.Absolute);
        UriBuilder builder = new(baseUri)
        {
            Port = ClientPort(baseUri.Port, index),
            Path = string.Empty,
        };
        return builder.Uri.ToString().TrimEnd('/');
    }

    public static int ReadBasePort(string mockUrl)
    {
        return new Uri(mockUrl, UriKind.Absolute).Port;
    }
}
