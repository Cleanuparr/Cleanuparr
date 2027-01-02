using System.Runtime.InteropServices.ComTypes;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

internal struct BY_HANDLE_FILE_INFORMATION
{
    public uint FileAttributes;
    public FILETIME CreationTime;
    public FILETIME LastAccessTime;
    public FILETIME LastWriteTime;
    public uint VolumeSerialNumber;
    public uint FileSizeHigh;
    public uint FileSizeLow;
    public uint NumberOfLinks;
    public uint FileIndexHigh;
    public uint FileIndexLow;
}
