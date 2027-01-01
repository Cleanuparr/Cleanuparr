using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public static class HardLinkTestHelper
{
    public static void CreateHardLink(string linkPath, string existingPath)
    {
        string link = ToExtendedPath(Path.GetFullPath(linkPath));
        string existing = ToExtendedPath(Path.GetFullPath(existingPath));

        if (!CreateHardLinkW(link, existing, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private static string ToExtendedPath(string path)
    {
        if (path.Length < 260 || path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        return path.StartsWith(@"\\", StringComparison.Ordinal)
            ? $@"\\?\UNC\{path[2..]}"
            : $@"\\?\{path}";
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);
}
