#pragma warning disable CA1416 // Unix-only calls are guarded by OperatingSystem.IsWindows() checks.
namespace Coquena.Tests;

internal static class TestPaths
{
    // Scratch root for suites: the D: volume the Windows suites were written for, /tmp elsewhere.
    // On macOS /tmp is a link to /private/tmp, and managed storage refuses links in its path.
    // The published test host: an .exe on Windows, a bare apphost elsewhere.
    internal static string AppHost => OperatingSystem.IsWindows() ? "Coquena.Tests.exe" : "Coquena.Tests";
    // Process creation as the product records it: FILETIME on Windows, start time in clock ticks on Linux,
    // microseconds since the epoch from libproc on macOS.
    internal static long Created(System.Diagnostics.Process process)
    {
        if (OperatingSystem.IsWindows()) return process.StartTime.ToUniversalTime().ToFileTimeUtc();
        if (OperatingSystem.IsMacOS()) return Coquena.Servers.MacProcess.Created(process.Id) ?? throw new InvalidOperationException("process ended");
        var text = File.ReadAllText($"/proc/{process.Id}/stat");
        return long.Parse(text[(text.LastIndexOf(')') + 2)..].Split(' ')[19]);
    }
    internal static string Base => OperatingSystem.IsWindows() ? @"D:\tmp" : OperatingSystem.IsMacOS() ? "/private/tmp" : "/tmp";
}

// Windows refuses to delete or rename a file another handle holds open. Unix has no such
// lock, so the closest equivalent is a parent directory that refuses unlink and rename.
internal sealed class TestLock : IDisposable
{
    private readonly FileStream? stream;
    private readonly string? directory;
    private readonly UnixFileMode mode;
    private TestLock(string path, FileShare share)
    {
        if (OperatingSystem.IsWindows()) { stream = new FileStream(path, FileMode.Open, FileAccess.Read, share); return; }
        directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        mode = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
    }
    internal static TestLock Hold(string path, FileShare share = FileShare.None) => new(path, share);
    // A file that cannot be opened: share-none on Windows, no permissions on Unix.
    internal static IDisposable Unreadable(string path)
    {
        if (OperatingSystem.IsWindows()) return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Restore(() => File.SetUnixFileMode(path, mode));
    }
    private sealed class Restore(Action action) : IDisposable { public void Dispose() => action(); }
    public void Dispose()
    {
        stream?.Dispose();
        if (directory is not null && !OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, mode);
    }
}
