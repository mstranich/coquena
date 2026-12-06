using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Coquena.Storage;

// FILE_ID_INFO identifies the open file, independently of its current pathname.
// Include the volume and the full 128-bit ID (NTFS and ReFS).
internal static partial class WindowsFileIdentity
{
    internal static bool Same(FileStream first, FileStream second)
    {
        if (!OperatingSystem.IsWindows()) return UnixSame(first.SafeFileHandle, second.SafeFileHandle);
        var a = Read(first.SafeFileHandle); var b = Read(second.SafeFileHandle);
        return a.Volume == b.Volume && a.Low == b.Low && a.High == b.High;
    }

    // st_dev and st_ino sit at offsets 0 and 8 of struct stat on Linux and macOS.
    private static unsafe bool UnixSame(SafeFileHandle first, SafeFileHandle second)
    {
        var a = stackalloc byte[512]; var b = stackalloc byte[512];
        if (FStat((int)first.DangerousGetHandle(), a) != 0 || FStat((int)second.DangerousGetHandle(), b) != 0)
            throw new StorageException("file-identity-unavailable", Messages.StorageFileIdentityUnverified.ToString(),
                inner: new Win32Exception(Marshal.GetLastPInvokeError()));
        return new ReadOnlySpan<byte>(a, 16).SequenceEqual(new ReadOnlySpan<byte>(b, 16));
    }
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static unsafe partial int FStat(int fd, byte* buffer);

    private static Identity Read(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 18 /* FileIdInfo */, out var value, 24))
            throw new StorageException("file-identity-unavailable", Messages.StorageFileIdentityUnverified.ToString(),
                inner: new Win32Exception(Marshal.GetLastPInvokeError()));
        return value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Identity { public ulong Volume; public ulong Low; public ulong High; }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        out Identity information, uint size);
}
