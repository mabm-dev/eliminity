using System.Runtime.InteropServices;
using Eliminity.Models;
using Microsoft.Win32.SafeHandles;

namespace Eliminity.Services;

internal static class WindowsFileIdentity
{
    private const int FileIdInfoClass = 18;

    internal static PhysicalFile? Read(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows() ||
            !GetFileInformationByHandleEx(handle, FileIdInfoClass, out var id, (uint)Marshal.SizeOf<FileIdInfo>()) ||
            !GetFileInformationByHandle(handle, out var info) || info.LinkCount == 0 ||
            (id.IdLow == 0 && id.IdHigh == 0))
            return null;

        return new PhysicalFile($"{id.Volume:X16}:{id.IdLow:X16}{id.IdHigh:X16}", info.LinkCount);
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle handle, int informationClass, out FileIdInfo info, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong Volume;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation;
        public System.Runtime.InteropServices.ComTypes.FILETIME Access;
        public System.Runtime.InteropServices.ComTypes.FILETIME Write;
        public uint Volume;
        public uint SizeHigh;
        public uint SizeLow;
        public uint LinkCount;
        public uint IndexHigh;
        public uint IndexLow;
    }
}
