using Cleanuparr.Infrastructure.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Helpers;

public sealed class FileReaderWindowsTests
{
    [SkippableFact]
    [Trait("Category", "Windows")]
    public void WindowsPaths_OnWindows_AreTreatedAsLocalFiles()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        FileReader.IsRemote(@"C:\config\blocklist.txt").ShouldBeFalse();
        FileReader.ToLocalPath(@"C:\config\blocklist.txt").ShouldBe(@"C:\config\blocklist.txt");
        FileReader.ToLocalPath("file:///C:/config/my%20blocklist.txt").ShouldBe(@"C:\config\my blocklist.txt");
    }
}
