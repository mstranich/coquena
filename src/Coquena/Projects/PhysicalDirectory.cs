using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Coquena.Storage;

namespace Coquena.Projects;

// Directory identity survives rename and resolves junctions and volume aliases.
public sealed record DirectoryIdentity(string Volume, string FileId);

internal static partial class PhysicalDirectory
{
    // Hold DELETE access without sharing writes/deletes: identity validation and
    // disposition apply to the same opened file, never to a replaceable path.
    internal static long DeleteOwnedFile(string path, string volume, string fileId)
    {
        if (!OperatingSystem.IsWindows())
        {
            var id = ReadUnix(path);
            if (id.Volume != volume || id.FileId != fileId)
                throw new StorageException("file-ownership-uncertain", Messages.ProjectFileIdentityDoesNotMatchItsPublication.ToString());
            var length = new FileInfo(path).Length;
            File.Delete(path);
            return length;
        }
        using var handle = Open(Path.GetFullPath(path), 0x10080, 1, 0, 3, 0, 0);
        if (handle.IsInvalid) throw new IOException(Messages.ProjectCouldNotOpenManagedFileForRemoval.ToString(), new Win32Exception(Marshal.GetLastPInvokeError()));
        if (!Information(handle, 18, out var value, 24) || value.Volume.ToString("x16") != volume ||
            value.Low.ToString("x16") + value.High.ToString("x16") != fileId)
            throw new StorageException("file-ownership-uncertain", Messages.ProjectFileIdentityDoesNotMatchItsPublication.ToString());
        var size = new FileInfo(path).Length;
        var disposition = 1;
        if (!Disposition(handle, 4, ref disposition, 4))
            throw new IOException(Messages.ProjectCouldNotRemoveManagedFile.ToString(), new Win32Exception(Marshal.GetLastPInvokeError()));
        return size;
    }
    internal static DirectoryIdentity Read(string path)
    {
        if (!OperatingSystem.IsWindows()) return ReadUnix(path);
        using var handle = Open(Path.GetFullPath(path), 0, 7, 0, 3, 0x02000000, 0);
        if (handle.IsInvalid || !Information(handle, 18, out var value, 24))
            throw new StorageException("directory-identity-unavailable", Messages.ProjectDirectoryIdentityUnverified.ToString(),
                inner: new Win32Exception(Marshal.GetLastPInvokeError()));
        return new(value.Volume.ToString("x16"), value.Low.ToString("x16") + value.High.ToString("x16"));
    }

    // st_dev and st_ino share offsets 0 and 8 in struct stat on Linux (x64, arm64) and macOS.
    private static unsafe DirectoryIdentity ReadUnix(string path)
    {
        var buffer = stackalloc byte[512];
        var full = Path.GetFullPath(path);
        // macOS on Intel keeps the 32-bit-inode struct under plain `stat`; the 64-bit inode layout this code reads
        // lives under `stat$INODE64`. Apple Silicon and Linux only have the 64-bit layout under `stat`.
        var failed = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.X64
            ? UnixStatInode64(full, buffer) != 0
            : UnixStat(full, buffer) != 0;
        if (failed)
            throw new StorageException("directory-identity-unavailable", Messages.ProjectDirectoryIdentityUnverified.ToString(),
                inner: new Win32Exception(Marshal.GetLastPInvokeError()));
        var volume = OperatingSystem.IsMacOS() ? *(uint*)buffer : *(ulong*)buffer;
        return new(volume.ToString("x16"), (*(ulong*)(buffer + 8)).ToString("x16") + 0UL.ToString("x16"));
    }
    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int UnixStat(string path, byte* buffer);
    [LibraryImport("libc", EntryPoint = "stat$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int UnixStatInode64(string path, byte* buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct Identity { public ulong Volume; public ulong Low; public ulong High; }
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle Open(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Information(SafeFileHandle handle, int kind, out Identity identity, uint size);
    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Disposition(SafeFileHandle handle, int kind, ref int disposition, uint size);
}
