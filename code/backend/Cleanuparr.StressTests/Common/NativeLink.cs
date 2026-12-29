using System.Runtime.InteropServices;

namespace Cleanuparr.StressTests.Common;

public static class NativeLink
{
    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    public static extern int Create(string existingPath, string newPath);
}
