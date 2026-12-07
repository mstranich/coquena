using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Coquena.Servers;

// macOS counterparts of the /proc reads and the pidfd that UnixServerProcess uses on Linux.
// libproc gives identity, sockets and usage; KERN_PROCARGS2 gives the command line and the
// environment (only for processes of the same user, which is the case for the backends Coquena
// starts). A kqueue watching NOTE_EXIT stands in for the pidfd: it is pollable and refers to the
// process it was opened for, so a reused PID is never confused with it.
internal static unsafe partial class MacProcess
{
    // Offsets measured with the macOS 14 SDK headers; identical on x64 and arm64 (LP64).
    private const int BsdInfoSize = 136, BsdStatus = 4, BsdStartSeconds = 120, BsdStartMicroseconds = 128;
    private const int SocketInfoSize = 792, SocketKind = 24 + 232, SocketProto = 24 + 240;
    private const int TcpLocalPort = 4, TcpVersion = 24, TcpLocalAddress = 48, TcpState = 80;
    private const int RusageSize = 160, RusageUser = 16, RusageSystem = 24, RusageResident = 64, RusageFootprint = 72;
    private const int ProcPidListFds = 1, ProcPidTbsdInfo = 3, ProcPidFdSocketInfo = 3, FdTypeSocket = 2, SockInfoTcp = 2, TcpListen = 1;
    private const int Zombie = 5;

    internal static long? Created(int pid)
    {
        var info = stackalloc byte[BsdInfoSize];
        if (ProcPidInfo(pid, ProcPidTbsdInfo, 0, info, BsdInfoSize) != BsdInfoSize) return null;
        return *(long*)(info + BsdStartSeconds) * 1_000_000 + *(long*)(info + BsdStartMicroseconds);
    }

    internal static bool Live(int pid)
    {
        var info = stackalloc byte[BsdInfoSize];
        return ProcPidInfo(pid, ProcPidTbsdInfo, 0, info, BsdInfoSize) == BsdInfoSize && *(uint*)(info + BsdStatus) != Zombie;
    }

    internal static string? Image(int pid)
    {
        var buffer = stackalloc byte[4096];
        var length = ProcPidPath(pid, buffer, 4096);
        return length <= 0 ? null : Encoding.UTF8.GetString(buffer, length);
    }

    // The argument vector and the environment, as KERN_PROCARGS2 lays them out:
    // argc, the exec path, padding, argv[argc] and then the environment, all NUL-terminated.
    private static (List<string> Arguments, List<string> Environment)? Arguments(int pid)
    {
        int* name = stackalloc int[3] { 1, 49, pid }; // CTL_KERN, KERN_PROCARGS2
        nuint size = 0;
        if (Sysctl(name, 3, null, &size, null, 0) != 0 || size < 4) return null;
        var bytes = new byte[(int)size];
        fixed (byte* data = bytes)
            if (Sysctl(name, 3, data, &size, null, 0) != 0 || size < 4) return null;
        var count = BitConverter.ToInt32(bytes, 0);
        var position = 4;
        while (position < (int)size && bytes[position] != 0) position++; // exec path
        while (position < (int)size && bytes[position] == 0) position++; // padding
        var arguments = new List<string>();
        var environment = new List<string>();
        while (position < (int)size)
        {
            var end = Array.IndexOf(bytes, (byte)0, position, (int)size - position);
            if (end < 0) end = (int)size;
            if (end == position && arguments.Count == count) break; // end of the environment
            var text = Encoding.UTF8.GetString(bytes, position, end - position);
            if (arguments.Count < count) arguments.Add(text); else environment.Add(text);
            position = end + 1;
        }
        return (arguments, environment);
    }

    internal static string? CommandLine(int pid) => Arguments(pid) is { } a ? string.Join("\0", a.Arguments) + "\0" : null;

    internal static HashSet<int> Members(string marker)
    {
        var found = new HashSet<int>();
        var count = ProcListAllPids(null, 0);
        if (count <= 0) return found;
        var pids = new int[count + 64];
        fixed (int* buffer = pids) count = ProcListAllPids(buffer, pids.Length * sizeof(int));
        for (var i = 0; i < count; i++)
        {
            var pid = pids[i];
            if (pid <= 0 || !Live(pid)) continue;
            if (Arguments(pid) is { } a && a.Environment.Contains(marker)) found.Add(pid);
        }
        return found;
    }

    internal static SafeFileHandle? Open(int pid)
    {
        var queue = Kqueue();
        if (queue < 0) return null;
        var change = new KEvent { Ident = (nuint)pid, Filter = -5, Flags = 1, FilterFlags = 0x80000000 }; // EVFILT_PROC, EV_ADD, NOTE_EXIT
        if (KEventCall(queue, &change, 1, null, 0, null) < 0) { _ = Close(queue); return null; }
        return new SafeFileHandle(queue, true);
    }

    internal static int Spawn(string shell, IReadOnlyList<string> arguments, IReadOnlyList<string> environment)
    {
        var argv = Strings([shell, .. arguments]);
        var envp = Strings(environment);
        nint attributes = 0;
        try
        {
            if (SpawnAttrInit(&attributes) != 0) return -1;
            try
            {
                if (SpawnAttrSetFlags(&attributes, 0x400) != 0) return -1; // POSIX_SPAWN_SETSID: a session of its own, like setsid on Linux
                int pid;
                var error = PosixSpawn(&pid, shell, null, &attributes, argv, envp);
                if (error != 0) return -1;
                // .NET reaps the children it starts; this one is reaped here as soon as it ends, or it would
                // stay a zombie that still answers kill(pid, 0) and that nobody else may wait for.
                var child = pid;
                new Thread(() => { _ = WaitPid(child, null, 0); }) { IsBackground = true, Name = "coquena-reap-" + child }.Start();
                return pid;
            }
            finally { _ = SpawnAttrDestroy(&attributes); }
        }
        finally { Free(argv); Free(envp); }
    }

    private static nint* Strings(IReadOnlyList<string> values)
    {
        var array = (nint*)NativeMemory.AllocZeroed((nuint)(values.Count + 1), (nuint)sizeof(nint));
        for (var i = 0; i < values.Count; i++) array[i] = Marshal.StringToCoTaskMemUTF8(values[i]);
        return array;
    }
    private static void Free(nint* array)
    {
        for (var i = 0; array[i] != 0; i++) Marshal.FreeCoTaskMem(array[i]);
        NativeMemory.Free(array);
    }

    // Listening TCP sockets of a process, with their local address and port.
    internal static List<(IPAddress Address, int Port)> Listeners(int pid)
    {
        var found = new List<(IPAddress Address, int Port)>();
        var size = ProcPidInfo(pid, ProcPidListFds, 0, null, 0);
        if (size <= 0) return found;
        var fds = new byte[size + 64 * 8];
        int read;
        fixed (byte* buffer = fds) read = ProcPidInfo(pid, ProcPidListFds, 0, buffer, fds.Length);
        var socket = new byte[SocketInfoSize];
        for (var offset = 0; offset + 8 <= read; offset += 8)
        {
            if (BitConverter.ToUInt32(fds, offset + 4) != FdTypeSocket) continue;
            var fd = BitConverter.ToInt32(fds, offset);
            fixed (byte* info = socket)
                if (ProcPidFdInfo(pid, fd, ProcPidFdSocketInfo, info, SocketInfoSize) != SocketInfoSize) continue;
            if (BitConverter.ToInt32(socket, SocketKind) != SockInfoTcp || BitConverter.ToInt32(socket, SocketProto + TcpState) != TcpListen) continue;
            var port = (socket[SocketProto + TcpLocalPort] << 8) | socket[SocketProto + TcpLocalPort + 1]; // network byte order
            var version = socket[SocketProto + TcpVersion];
            var address = SocketProto + TcpLocalAddress;
            // in4in6_addr keeps an IPv4 address in its last four bytes.
            var ip = (version & 2) != 0 ? new IPAddress(socket.AsSpan(address, 16)) : new IPAddress(socket.AsSpan(address + 12, 4));
            found.Add((ip, port));
        }
        return found;
    }

    // CPU time in 100 ns units, resident bytes and physical footprint (pages private to the process).
    internal static (long CpuTicks, ulong Resident, ulong Footprint)? Usage(int pid)
    {
        var info = stackalloc byte[RusageSize];
        if (ProcPidRusage(pid, 2, info) != 0) return null; // RUSAGE_INFO_V2
        TimebaseInfo timebase;
        if (MachTimebaseInfo(&timebase) != 0 || timebase.Denominator == 0) timebase = new() { Numerator = 1, Denominator = 1 };
        // Times are Mach absolute units: nanoseconds on Intel, timebase ticks on Apple Silicon.
        var nanoseconds = (decimal)(*(ulong*)(info + RusageUser) + *(ulong*)(info + RusageSystem)) * timebase.Numerator / timebase.Denominator;
        return ((long)(nanoseconds / 100), *(ulong*)(info + RusageResident), *(ulong*)(info + RusageFootprint));
    }

    [StructLayout(LayoutKind.Sequential)] private struct KEvent { public nuint Ident; public short Filter; public ushort Flags; public uint FilterFlags; public nint Data; public nint UserData; }
    [StructLayout(LayoutKind.Sequential)] private struct TimebaseInfo { public uint Numerator, Denominator; }

    [LibraryImport("libc", EntryPoint = "proc_pidinfo")] private static partial int ProcPidInfo(int pid, int flavor, ulong argument, void* buffer, int size);
    [LibraryImport("libc", EntryPoint = "proc_pidfdinfo")] private static partial int ProcPidFdInfo(int pid, int fd, int flavor, void* buffer, int size);
    [LibraryImport("libc", EntryPoint = "proc_pidpath")] private static partial int ProcPidPath(int pid, byte* buffer, uint size);
    [LibraryImport("libc", EntryPoint = "proc_listallpids")] private static partial int ProcListAllPids(int* buffer, int size);
    [LibraryImport("libc", EntryPoint = "proc_pid_rusage")] private static partial int ProcPidRusage(int pid, int flavor, void* buffer);
    [LibraryImport("libc", EntryPoint = "sysctl", SetLastError = true)] private static partial int Sysctl(int* name, uint count, void* old, nuint* oldSize, void* newValue, nuint newSize);
    [LibraryImport("libc", EntryPoint = "kqueue", SetLastError = true)] private static partial int Kqueue();
    [LibraryImport("libc", EntryPoint = "kevent", SetLastError = true)] private static partial int KEventCall(int queue, KEvent* changes, int changeCount, KEvent* events, int eventCount, void* timeout);
    [LibraryImport("libc", EntryPoint = "close")] private static partial int Close(int fd);
    [LibraryImport("libc", EntryPoint = "waitpid")] private static partial int WaitPid(int pid, int* status, int options);
    [LibraryImport("libc", EntryPoint = "mach_timebase_info")] private static partial int MachTimebaseInfo(TimebaseInfo* info);
    [LibraryImport("libc", EntryPoint = "posix_spawnattr_init")] private static partial int SpawnAttrInit(nint* attributes);
    [LibraryImport("libc", EntryPoint = "posix_spawnattr_setflags")] private static partial int SpawnAttrSetFlags(nint* attributes, short flags);
    [LibraryImport("libc", EntryPoint = "posix_spawnattr_destroy")] private static partial int SpawnAttrDestroy(nint* attributes);
    [LibraryImport("libc", EntryPoint = "posix_spawn", StringMarshalling = StringMarshalling.Utf8)] private static partial int PosixSpawn(int* pid, string path, void* fileActions, nint* attributes, nint* argv, nint* envp);
}
