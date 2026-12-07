namespace Coquena.Servers;

// Systems where Coquena can start, verify and supervise a backend: a job object on Windows,
// pidfd and /proc on Linux, kqueue and libproc on macOS. Elsewhere nothing is started.
internal static class ServerPlatform
{
    internal static bool Supervised => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
}
