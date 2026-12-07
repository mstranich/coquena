using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Coquena.Configuration;
using Coquena.Contracts;
using Coquena.Observation;
using Coquena.Storage;

namespace Coquena.Servers;

// Linux counterpart of the Windows job: every backend starts in its own session with the
// instance id in its environment, which its children inherit. The group is therefore the set of
// live processes carrying that id, which resolves by instance id like a named job does. A pidfd
// is the OS handle held while verifying and acting, so a reused PID is never selected.
internal static partial class UnixServerProcess
{
    private const string Marker = "COQUENA_INSTANCE=";

    // SafeFileHandle is sealed: the instance a group handle stands for is kept beside it.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SafeFileHandle, object> Groups = new();
    private static Guid GroupId(SafeFileHandle group) => Groups.TryGetValue(group, out var id) ? (Guid)id : throw new InvalidOperationException();

    internal static (int Pid, long Created, string Executable, SafeFileHandle Handle) Create(string executable, string[] arguments, string log, Guid id, string? homeRoot, bool newLog)
    {
        log = Path.GetFullPath(log); // the backend starts in its own folder: resolve against this process first
        // Supervision needs pidfd and /proc (Linux) or kqueue and libproc (macOS): elsewhere nothing is started that could not be supervised.
        if (!ServerPlatform.Supervised) throw new ConfigurationException(Messages.ServerLaunchNotAvailableOnThisSystem.ToString());
        // A new log never replaces earlier evidence, as CREATE_NEW does on Windows.
        if (newLog && File.Exists(log)) throw new ConfigurationException(Messages.ServerOpenBackendOutput.ToString());
        if (OperatingSystem.IsMacOS()) return CreateMac(executable, arguments, log, id, homeRoot, newLog);
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable) ?? "." };
        // The shell becomes setsid and then the backend with the same PID; output goes to the log.
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("log=$1; mode=$2; shift 2; if [ \"$mode\" = new ]; then exec setsid \"$@\" >\"$log\" 2>&1 </dev/null; else exec setsid \"$@\" >>\"$log\" 2>&1 </dev/null; fi");
        start.ArgumentList.Add("sh"); start.ArgumentList.Add(log); start.ArgumentList.Add(newLog ? "new" : "append");
        start.ArgumentList.Add(executable);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Saved parameters are authoritative; inherited llama overrides must not silently replace them.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("LLAMA_ARG_", StringComparison.Ordinal)).ToArray()) start.Environment.Remove(key);
        if (homeRoot is not null) start.Environment["COQUENA_HOME"] = homeRoot;
        start.Environment["COQUENA_INSTANCE"] = id.ToString("D");
        AcceptInterrupt();
        using var process = Process.Start(start) ?? throw new ConfigurationException(Messages.ServerStartBackend.ToString());
        return Confirm(process.Id, executable, arguments, log);
    }

    // macOS has no setsid command: posix_spawn starts the shell in a session of its own, which then
    // becomes the backend with the same PID. The environment is built here instead of inherited.
    private static (int Pid, long Created, string Executable, SafeFileHandle Handle) CreateMac(string executable, string[] arguments, string log, Guid id, string? homeRoot, bool newLog)
    {
        var environment = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .Select(entry => ((string)entry.Key, (string?)entry.Value ?? ""))
            .Where(entry => !entry.Item1.StartsWith("LLAMA_ARG_", StringComparison.Ordinal) && entry.Item1 != "COQUENA_INSTANCE" && (homeRoot is null || entry.Item1 != "COQUENA_HOME"))
            .Select(entry => entry.Item1 + "=" + entry.Item2).ToList();
        if (homeRoot is not null) environment.Add("COQUENA_HOME=" + homeRoot);
        environment.Add(Marker + id.ToString("D"));
        AcceptInterrupt();
        string[] shell = ["-c", "log=$1; mode=$2; cd \"$3\" || exit 127; shift 3; if [ \"$mode\" = new ]; then exec \"$@\" >\"$log\" 2>&1 </dev/null; else exec \"$@\" >>\"$log\" 2>&1 </dev/null; fi",
            "sh", log, newLog ? "new" : "append", Path.GetDirectoryName(executable) ?? ".", executable, .. arguments];
        var pid = MacProcess.Spawn("/bin/sh", shell, environment);
        if (pid <= 0) throw new ConfigurationException(Messages.ServerStartBackend.ToString());
        return Confirm(pid, executable, arguments, log);
    }

    // Waits for the final exec and returns the backend's identity, holding a handle that outlives a reused PID.
    private static (int Pid, long Created, string Executable, SafeFileHandle Handle) Confirm(int pid, string executable, string[] arguments, string log)
    {
        var handle = OpenPid(pid);
        if (handle is null) throw new ConfigurationException(Messages.ServerStartBackend.ToString());
        try
        {
            var expected = Path.GetFullPath(executable);
            var wanted = string.Join("\0", new[] { executable }.Concat(arguments)) + "\0";
            var clock = Stopwatch.StartNew();
            string? image = null;
            while (clock.Elapsed < TimeSpan.FromSeconds(5))
            {
                image = Image(pid);
                // Until the final exec the child is a copy of this process or the shell: its command line says which.
                if (image is not null && CommandLine(pid) == wanted && Path.GetFileName(image) != "sh" && Path.GetFileName(image) != "setsid" &&
                    SameFile(pid, image, expected)) break;
                if (Exited(handle, 5)) throw new ConfigurationException(Messages.ServerStartBackend + ": " + Tail(log));
                image = null;
            }
            image = image is null ? null : Image(pid); // Read again: the exec may have happened between the two reads.
            if (image is null || Created(pid) is not long created) throw new ConfigurationException(Messages.ServerStartBackend.ToString());
            return (pid, created, image, handle);
        }
        catch { handle.Dispose(); throw; }
    }

    private static bool SameFile(int pid, string image, string expected)
    {
        try { return Projects.PhysicalDirectory.Read(OperatingSystem.IsMacOS() ? image : $"/proc/{pid}/exe") == Projects.PhysicalDirectory.Read(expected); }
        catch (StorageException) { return false; }
    }

    private static string Tail(string log)
    {
        try { return string.Join(" ", File.ReadLines(log).TakeLast(3)); }
        catch (IOException) { return ""; }
    }

    internal static SafeFileHandle? Verified(InstanceDocument instance, out bool ended)
    {
        ended = false;
        if (instance.ProcessCreated is null || instance.ExecutablePath is null)
            throw new ConfigurationException(Messages.ServerUncertainInstanceIdentityDNoActionOn.Format(instance.InstanceId));
        var handle = OpenPid(instance.Pid);
        if (handle is null) { ended = true; return null; }
        try
        {
            if (Exited(handle, 0) || Created(instance.Pid) != instance.ProcessCreated) { ended = true; handle.Dispose(); return null; }
            if (Image(instance.Pid) != instance.ExecutablePath)
                throw new ConfigurationException(Messages.ServerUncertainIdentityDifferentExe.Format(instance.InstanceId));
            if (!Members(instance.InstanceId).Contains(instance.Pid))
                throw new ConfigurationException(Messages.ServerUncertainIdentityJobUnverified.Format(instance.InstanceId));
            return handle;
        }
        catch
        {
            if (Exited(handle, 100)) { ended = true; handle.Dispose(); return null; }
            handle.Dispose(); throw;
        }
    }

    internal static bool Exited(SafeFileHandle handle, int milliseconds)
    {
        var poll = new PollFd { Fd = (int)handle.DangerousGetHandle(), Events = 1 };
        return Poll(ref poll, 1, milliseconds) > 0;
    }

    internal static SafeFileHandle VerifiedGroup(InstanceDocument instance, SafeFileHandle verified)
    {
        if (!Members(instance.InstanceId).Contains(instance.Pid))
            throw new ConfigurationException(Messages.ServerInstanceGroupUnverifiedRecordPreserved.ToString());
        var group = OpenPid(instance.Pid) ?? throw new ConfigurationException(Messages.ServerInstanceGroupUnverifiedRecordPreserved.ToString());
        Groups.Add(group, instance.InstanceId);
        return group;
    }
    internal static bool GroupExited(SafeFileHandle group) => Members(GroupId(group)).Count == 0;
    internal static void RequireGroupEnded(Guid instanceId)
    {
        if (Members(instanceId).Count != 0) throw new ConfigurationException(Messages.ServerMainProcessEndedButItsGroupRetains.ToString());
    }
    internal static void ForceGroup(SafeFileHandle group) => KillAll(GroupId(group));
    internal static void Force(InstanceDocument instance, SafeFileHandle verified)
    {
        if (Exited(verified, 0)) return;
        if (!Members(instance.InstanceId).Contains(instance.Pid)) throw new ConfigurationException(Messages.ServerProcessDoesNotBelongToInstanceJob.ToString());
        KillAll(instance.InstanceId);
    }
    internal static int Signal(InstanceDocument instance)
    {
        using var verified = Verified(instance, out _);
        if (verified is null) return 0;
        return Kill(instance.Pid, 2) == 0 ? 0 : 1; // SIGINT: the Ctrl+C that stops a server in a terminal
    }

    internal static void KillInstance(Guid id) => KillAll(id);
    // A parent that ignores SIGINT (a background job, a script) hands that to its children across exec:
    // like on Windows, Ctrl+C has to work for Coquena and for the servers it creates.
    internal static unsafe void AcceptInterrupt()
    {
        var action = stackalloc byte[512];
        if (SigAction(2, null, action) == 0 && *(nint*)action == 1) _ = Signal(2, 0);
    }

    private static void KillAll(Guid id) { foreach (var pid in Members(id)) _ = Kill(pid, 9); }

    internal static long? ObserveMember(int pid, Guid instanceId, bool includeCreation)
    {
        if (!Members(instanceId).Contains(pid)) return null;
        return includeCreation ? Created(pid) : 0;
    }

    internal static HashSet<int> Members(Guid id)
    {
        if (OperatingSystem.IsMacOS()) return MacProcess.Members(Marker + id.ToString("D"));
        var needle = Encoding.ASCII.GetBytes(Marker + id.ToString("D"));
        var found = new HashSet<int>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            try
            {
                if (State(pid) is null or 'Z') continue;
                var environment = File.ReadAllBytes(directory + "/environ");
                foreach (var entry in environment.AsSpan().ToArray().Split((byte)0))
                    if (entry.SequenceEqual(needle)) { found.Add(pid); break; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    private static IEnumerable<byte[]> Split(this byte[] bytes, byte separator)
    {
        var from = 0;
        for (var i = 0; i <= bytes.Length; i++)
            if (i == bytes.Length || bytes[i] == separator) { if (i > from) yield return bytes[from..i]; from = i + 1; }
    }

    private static string[]? Stat(int pid)
    {
        try
        {
            var text = File.ReadAllText($"/proc/{pid}/stat");
            var close = text.LastIndexOf(')');
            return close < 0 ? null : text[(close + 2)..].Split(' ');
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
    private static char? State(int pid) => Stat(pid) is { Length: > 0 } s ? s[0][0] : null;
    internal static long? Created(int pid) => OperatingSystem.IsMacOS() ? MacProcess.Created(pid) : Stat(pid) is { Length: > 19 } s && long.TryParse(s[19], out var value) ? value : null;
    private static string? CommandLine(int pid)
    {
        if (OperatingSystem.IsMacOS()) return MacProcess.CommandLine(pid);
        try { return File.ReadAllText($"/proc/{pid}/cmdline"); }
        catch (IOException) { return null; }
    }
    private static string? Image(int pid)
    {
        if (OperatingSystem.IsMacOS()) return MacProcess.Image(pid);
        try { return new FileInfo($"/proc/{pid}/exe").LinkTarget; }
        catch (IOException) { return null; }
    }

    private static SafeFileHandle? OpenPid(int pid)
    {
        if (OperatingSystem.IsMacOS()) return MacProcess.Open(pid);
        var fd = PidfdOpen(434, pid, 0);
        return fd < 0 ? null : new SafeFileHandle(fd, true);
    }

    // Listening sockets owned by any live member of the instance.
    internal static (int Pid, long Creation)? FindOwned(string host, int port, Guid instanceId, bool includeCreation)
    {
        IPAddress[] expected;
        try { expected = IPAddress.TryParse(host, out var parsed) ? [parsed] : Dns.GetHostAddresses(host); }
        catch (System.Net.Sockets.SocketException e) { throw new StorageException("endpoint-observation-failed", Messages.ServerCouldNotResolveConfiguredListener.ToString(), inner: e); }
        if (OperatingSystem.IsMacOS())
        {
            foreach (var pid in Members(instanceId))
                foreach (var (address, listening) in MacProcess.Listeners(pid))
                    if (listening == port && Matches(expected, address) && ObserveMember(pid, instanceId, includeCreation) is long found) return (pid, found);
            return null;
        }
        var inodes = new Dictionary<string, int>();
        foreach (var pid in Members(instanceId))
            try
            {
                foreach (var link in new DirectoryInfo($"/proc/{pid}/fd").EnumerateFileSystemInfos())
                    if (link.LinkTarget is { } target && target.StartsWith("socket:[", StringComparison.Ordinal)) inodes[target[8..^1]] = pid;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var table in new[] { "/proc/net/tcp", "/proc/net/tcp6" })
        {
            string[] lines;
            try { lines = File.ReadAllLines(table); }
            catch (IOException e) { throw new StorageException("endpoint-observation-failed", Messages.ServerCouldNotQueryTCPListener.ToString(), inner: e); }
            foreach (var line in lines.Skip(1))
            {
                var columns = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (columns.Length < 10 || columns[3] != "0A" || !inodes.TryGetValue(columns[9], out var owner)) continue;
                var local = columns[1].Split(':');
                if (Convert.ToInt32(local[1], 16) != port) continue;
                var address = ParseAddress(local[0]);
                if (Matches(expected, address) && ObserveMember(owner, instanceId, includeCreation) is long creation) return (owner, creation);
            }
        }
        return null;
    }
    private static bool Matches(IPAddress[] expected, IPAddress address) => expected.Any(value => value.AddressFamily == address.AddressFamily &&
        (value.Equals(address) || address.Equals(address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any)));

    private static IPAddress ParseAddress(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        // Each 32-bit word is printed in host (little-endian) byte order.
        for (var i = 0; i + 3 < bytes.Length; i += 4) Array.Reverse(bytes, i, 4);
        return new IPAddress(bytes);
    }

    internal static (long CpuTicks, ulong? PrivateBytes, IReadOnlyList<MetricSample> WorkingSets) ReadInstanceMetrics(InstanceDocument instance)
    {
        var members = Members(instance.InstanceId);
        if (!members.Contains(instance.Pid)) throw new InvalidOperationException(Messages.ServerProcessEndedDuringSample.ToString());
        long ticks = 0; ulong? priv = 0; var sets = new List<MetricSample>();
        if (OperatingSystem.IsMacOS())
        {
            foreach (var pid in members)
            {
                if (MacProcess.Usage(pid) is not { } usage || Created(pid) is not long created) { priv = null; continue; }
                ticks += usage.CpuTicks;
                sets.Add(new("ram.working-set", usage.Resident, "bytes", "proc_pid_rusage resident; includes shared pages, never summed",
                    $"instance:{instance.InstanceId}/process:{pid}/created:{created}", DateTimeOffset.UtcNow));
                priv = priv is null ? null : priv + usage.Footprint;
            }
            return (ticks, priv, sets);
        }
        foreach (var pid in members)
        {
            if (Stat(pid) is not { Length: > 19 } s) continue;
            // Clock ticks are 1/100 s; the observer expects 100 ns units like the Windows job accounting.
            ticks += (long.Parse(s[11]) + long.Parse(s[12])) * 100_000;
            try
            {
                var pages = long.Parse(File.ReadAllText($"/proc/{pid}/statm").Split(' ')[1]);
                sets.Add(new("ram.working-set", (ulong)pages * (ulong)Environment.SystemPageSize, "bytes", "procfs/statm resident; includes shared pages, never summed",
                    $"instance:{instance.InstanceId}/process:{pid}/created:{s[19]}", DateTimeOffset.UtcNow));
                var own = File.ReadLines($"/proc/{pid}/smaps_rollup").Where(l => l.StartsWith("Private_", StringComparison.Ordinal))
                    .Aggregate(0UL, (sum, l) => sum + ulong.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]));
                priv = priv is null ? null : priv + own * 1024;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { priv = null; }
        }
        return (ticks, priv, sets);
    }

    [StructLayout(LayoutKind.Sequential)] private struct PollFd { public int Fd; public short Events, Revents; }
    [LibraryImport("libc", EntryPoint = "syscall", SetLastError = true)] private static partial int PidfdOpen(long number, int pid, uint flags);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)] private static partial int Poll(ref PollFd fds, ulong count, int timeout);
    [LibraryImport("libc", EntryPoint = "sigaction", SetLastError = true)] private static unsafe partial int SigAction(int signal, byte* action, byte* previous);
    [LibraryImport("libc", EntryPoint = "signal")] private static partial nint Signal(int signal, nint handler);
    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)] private static partial int Kill(int pid, int signal);
}
