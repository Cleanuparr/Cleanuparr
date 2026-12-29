using System.Text.Json;

namespace Cleanuparr.StressTests.Driver;

public static class ContainerDirectoryCounter
{
    private const string Script = """
        import os, sys, json
        counts = {}
        for path in sys.argv[1:]:
            total = 0
            if os.path.isdir(path):
                for root, dirs, files in os.walk(path):
                    total += len(files)
            counts[path] = total
        print(json.dumps(counts))
        """;

    public static async Task<IReadOnlyDictionary<string, long>> CountFilesAsync(
        string container,
        IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return new Dictionary<string, long>();
        }

        List<string> args = ["python3", "-c", Script];
        args.AddRange(paths);
        string output = await DockerCli.ExecAsync(container, args.ToArray());
        return JsonSerializer.Deserialize<Dictionary<string, long>>(output.Trim())
            ?? new Dictionary<string, long>();
    }
}
