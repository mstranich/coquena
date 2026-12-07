using System.Runtime.InteropServices;
using System.Text;

namespace Coquena.Observation;

// Mach host statistics describe this macOS machine: CPU ticks per state and memory pages.
// "Used" memory follows Activity Monitor: app memory (internal minus purgeable), wired and compressed.
// GPU counters are not exposed without private frameworks, so no device is reported.
public sealed partial class MacSystemMetrics : ISystemMetrics
{
    private const int HostCpuLoadInfo = 3, HostCpuLoadInfoCount = 4, HostVmInfo64 = 4, HostVmInfo64Count = 38;
    private const int VmWired = 12, VmPurgeable = 88, VmCompressor = 128, VmInternal = 140;

    public async Task<HardwareSnapshot> CaptureAsync(CancellationToken cancellation = default)
    {
        var start = DateTimeOffset.UtcNow;
        var first = Cpu();
        await Task.Delay(250, cancellation);
        var second = Cpu();
        var now = DateTimeOffset.UtcNow;
        var valid = first is not null && second is not null && second.Value.Total > first.Value.Total && second.Value.Idle >= first.Value.Idle;
        var total = valid ? second!.Value.Total - first!.Value.Total : 0;
        var samples = new List<MetricSample>
        {
            new("cpu.utilization", valid ? 100.0 * (total - (second!.Value.Idle - first!.Value.Idle)) / total : null,
                "%", "mach host_statistics/HOST_CPU_LOAD_INFO", "machine", now, now - start, valid ? null : Messages.ObservationCPUIntervalUnavailable.ToString())
        };
        var memory = UInt64("hw.memsize");
        samples.Add(new("ram.total", memory, "bytes", "sysctl hw.memsize", "machine", now,
            UnavailableReason: memory is null ? Messages.ObservationMemoryUnavailableDetail.Format("sysctl") : null));
        var used = Used();
        samples.Add(new("ram.used", used, "bytes", "mach host_statistics64: internal - purgeable + wired + compressed", "machine", now,
            UnavailableReason: used is null ? Messages.ObservationMemoryUnavailableDetail.Format("host_statistics64") : null));
        return new("macos", start, DateTimeOffset.UtcNow, samples, [], [Messages.ObservationCouldNotReadGPUUsage.ToString()]);
    }

    private static unsafe (ulong Idle, ulong Total)? Cpu()
    {
        var ticks = stackalloc uint[HostCpuLoadInfoCount]; // user, system, idle, nice
        var count = (uint)HostCpuLoadInfoCount;
        if (HostStatistics(MachHostSelf(), HostCpuLoadInfo, ticks, &count) != 0) return null;
        return (ticks[2], (ulong)ticks[0] + ticks[1] + ticks[2] + ticks[3]);
    }

    private static unsafe double? Used()
    {
        var info = stackalloc byte[HostVmInfo64Count * 4];
        var count = (uint)HostVmInfo64Count;
        if (HostStatistics64(MachHostSelf(), HostVmInfo64, info, &count) != 0) return null;
        var pages = (double)*(uint*)(info + VmInternal) - *(uint*)(info + VmPurgeable) + *(uint*)(info + VmWired) + *(uint*)(info + VmCompressor);
        return pages * Environment.SystemPageSize;
    }

    internal static unsafe ulong? UInt64(string name)
    {
        ulong value = 0;
        nuint size = sizeof(ulong);
        return SysctlByName(name, &value, &size, null, 0) == 0 ? value : null;
    }

    internal static unsafe string? Text(string name)
    {
        nuint size = 0;
        if (SysctlByName(name, null, &size, null, 0) != 0 || size == 0) return null;
        var buffer = new byte[(int)size];
        fixed (byte* data = buffer)
            if (SysctlByName(name, data, &size, null, 0) != 0) return null;
        var end = Array.IndexOf(buffer, (byte)0);
        return Encoding.UTF8.GetString(buffer, 0, end < 0 ? (int)size : end).Trim();
    }

    [LibraryImport("libc", EntryPoint = "mach_host_self")] private static partial uint MachHostSelf();
    [LibraryImport("libc", EntryPoint = "host_statistics")] private static unsafe partial int HostStatistics(uint host, int flavor, void* info, uint* count);
    [LibraryImport("libc", EntryPoint = "host_statistics64")] private static unsafe partial int HostStatistics64(uint host, int flavor, void* info, uint* count);
    [LibraryImport("libc", EntryPoint = "sysctlbyname", StringMarshalling = StringMarshalling.Utf8)] private static unsafe partial int SysctlByName(string name, void* old, nuint* oldSize, void* newValue, nuint newSize);
}
