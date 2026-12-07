using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace Coquena.Backends;

// Direct OS/driver APIs, source-generated interop, no shell, WMI or NuGet dependency.
public static unsafe partial class HardwareProbe
{
    internal sealed record AdapterEvidence(HardwareContext Context, HashSet<string> Cuda, HashSet<string> Vulkan);

    internal static AdapterEvidence InspectAdapters()
    {
        var cuda = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var vulkan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return new(Inspect(cuda, vulkan), cuda, vulkan);
    }

    public static HardwareContext Inspect() => Inspect(null, null);

    // Operating system and architecture of this process, named as the backend catalog names platforms.
    public static string HostPlatform { get; } =
        $"{(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "other")}-" +
        RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();

    private static HardwareContext Inspect(HashSet<string>? cudaIds, HashSet<string>? vulkanIds)
    {
        var arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
        if (OperatingSystem.IsWindows()) return Windows(arch, cudaIds, vulkanIds);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) return Unix(cudaIds, vulkanIds);
        return new(HostPlatform, RuntimeInformation.OSDescription,
            null, [], null, [], new("unknown", Messages.DiagnosticsCUDAProbingNotAvailableOnThisSystem.Data()), new("unknown", Messages.DiagnosticsVulkanProbingNotAvailableOnThisSystem.Data()));
    }

    // Same CUDA and Vulkan loaders as Windows, found by their Unix names; a missing library is "unknown", never "incompatible".
    static HardwareProbe() => NativeLibrary.SetDllImportResolver(typeof(HardwareProbe).Assembly, (name, _, _) =>
    {
        if (OperatingSystem.IsWindows()) return 0;
        string[] candidates = name switch
        {
            "nvcuda.dll" => ["libcuda.so.1"],
            "vulkan-1.dll" => OperatingSystem.IsMacOS() ? ["libvulkan.1.dylib", "libMoltenVK.dylib"] : ["libvulkan.so.1"],
            _ => []
        };
        foreach (var candidate in candidates) if (NativeLibrary.TryLoad(candidate, out var handle)) return handle;
        return 0;
    });

    private static HardwareContext Unix(HashSet<string>? cudaIds, HashSet<string>? vulkanIds)
    {
        string cpu = Messages.BackendCPUNameUnavailable.ToString();
        ulong? ram = null;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var model = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                if (model?.Split(':', 2) is [_, var name]) cpu = name.Trim();
                var total = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemTotal:", StringComparison.Ordinal));
                if (total is not null && ulong.TryParse(total.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], out var kib)) ram = kib * 1024;
            }
            else if (OperatingSystem.IsMacOS())
            {
                if (Observation.MacSystemMetrics.Text("machdep.cpu.brand_string") is { Length: > 0 } name) cpu = name;
                ram = Observation.MacSystemMetrics.UInt64("hw.memsize");
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or FormatException or IndexOutOfRangeException) { }
        var (driver, devices, cuda) = ProbeCuda(cudaIds);
        return new(HostPlatform, cpu, ram, [], driver, devices, cuda, ProbeVulkan(vulkanIds));
    }

    [SupportedOSPlatform("windows")]
    private static HardwareContext Windows(string arch, HashSet<string>? cudaIds, HashSet<string>? vulkanIds)
    {
        string cpu = Messages.BackendCPUNameUnavailable.ToString();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpu = key?.GetValue("ProcessorNameString") as string ?? cpu;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        var memory = new MemoryStatus { Length = (uint)sizeof(MemoryStatus) };
        ulong? ram = GlobalMemoryStatusEx(&memory) != 0 ? memory.TotalPhysical : null;
        List<string> adapters = [];
        for (uint i = 0; i < 64; i++)
        {
            var display = new DisplayDevice { Size = (uint)sizeof(DisplayDevice) };
            if (EnumDisplayDevicesW(null, i, &display, 0) == 0) break;
            if ((display.Flags & 8) == 0) adapters.Add(new string(display.Description).Trim());
        }
        var (driver, devices, cuda) = ProbeCuda(cudaIds);
        return new($"win-{arch}", cpu.Trim(), ram, adapters.Distinct().ToArray(), driver, devices, cuda, ProbeVulkan(vulkanIds));
    }

    private static (int?, CudaDevice[], AccelerationEvidence) ProbeCuda(HashSet<string>? ids)
    {
        try
        {
            var status = cuInit(0);
            if (status == 100) return (null, [], new("incompatible", Messages.DiagnosticsTheCUDADriverFoundNoUsableDevices.Data()));
            if (status != 0) return (null, [], new("unknown", Messages.DiagnosticsCuInitFailedGPUAbsenceIsNotInferred.Data(status)));
            if (cuDriverGetVersion(out var version) != 0 || cuDeviceGetCount(out var count) != 0 || count is < 0 or > 64)
                return (null, [], new("unknown", Messages.DiagnosticsCouldNotObtainCompleteCUDADriverEvidence.Data()));
            List<CudaDevice> devices = [];
            var name = stackalloc byte[256];
            for (var i = 0; i < count; i++)
            {
                new Span<byte>(name, 256).Clear();
                if (cuDeviceGet(out var device, i) != 0 || cuDeviceGetName(name, 256, device) != 0 ||
                    cuDeviceGetAttribute(out var major, 75, device) != 0 || cuDeviceGetAttribute(out var minor, 76, device) != 0)
                    return (version, devices.ToArray(), new("unknown", Messages.DiagnosticsIncompleteCUDAEnumeration.Data()));
                var length = new ReadOnlySpan<byte>(name, 256).IndexOf((byte)0);
                devices.Add(new(Encoding.UTF8.GetString(new ReadOnlySpan<byte>(name, length < 0 ? 256 : length)), major * 10 + minor));
                if (ids is not null)
                {
                    try
                    {
                        ulong luid = 0;
                        if (cuDeviceGetLuid(&luid, out var nodeMask, device) == 0) AddAdapterId(ids, luid, nodeMask);
                    }
                    catch (EntryPointNotFoundException) { }
                }
            }
            return (version, devices.ToArray(), new(count > 0 ? "compatible" : "incompatible",
                count > 0 ? Messages.DiagnosticsCUDADriverAndDevicesDetected.Data() : Messages.DiagnosticsCompleteCUDAEnumerationWithoutDevices.Data()));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return (null, [], new("unknown", Messages.DiagnosticsNVIDIADriverAPIUnavailableGPUAbsenceIs.Data())); }
    }

    private static AccelerationEvidence ProbeVulkan(HashSet<string>? ids)
    {
        nint instance = 0;
        try
        {
            const uint api12 = (1u << 22) | (2u << 12);
            var status = vkEnumerateInstanceVersion(out var version);
            if (status != 0) return new("unknown", Messages.DiagnosticsCouldNotQueryTheVulkanLoader.Data(status));
            if (version < api12) return new("incompatible", Messages.DiagnosticsVulkanLoaderOlderThan.Data());
            var app = new ApplicationInfo { Type = 0, ApiVersion = api12 };
            var create = new InstanceCreateInfo { Type = 1, Application = &app };
            status = vkCreateInstance(&create, 0, out instance);
            if (status != 0) return new("unknown", Messages.DiagnosticsCouldNotCreateAVulkanInstance.Data(status));
            uint count = 0;
            if (vkEnumeratePhysicalDevices(instance, &count, null) != 0 || count > 64)
                return new("unknown", Messages.DiagnosticsIncompleteOrExcessiveVulkanEnumeration.Data());
            if (count == 0) return new("incompatible", Messages.DiagnosticsCompleteVulkanEnumerationWithoutDevices.Data());
            var devices = stackalloc nint[(int)count];
            if (vkEnumeratePhysicalDevices(instance, &count, devices) != 0)
                return new("unknown", Messages.DiagnosticsVulkanInventoryChangedOrCouldNotBe.Data());
            List<string> compatible = [];
            var properties = stackalloc byte[1024];
            var queues = stackalloc QueueFamily[256];
            for (var i = 0; i < count; i++)
            {
                new Span<byte>(properties, 1024).Clear();
                vkGetPhysicalDeviceProperties(devices[i], properties);
                var api = *(uint*)properties;
                var kind = *(uint*)(properties + 16);
                if (api < api12 || kind is not (1 or 2 or 3)) continue; // No software/CPU Vulkan fallback.
                var feature11 = new Vulkan11Features { Type = 49 };
                var features = new PhysicalFeatures2 { Type = 1000059000, Next = &feature11 };
                vkGetPhysicalDeviceFeatures2(devices[i], &features);
                if (feature11.StorageBuffer16BitAccess == 0) continue;
                uint queueCount = 0;
                vkGetPhysicalDeviceQueueFamilyProperties(devices[i], &queueCount, null);
                if (queueCount > 256) return new("unknown", Messages.DiagnosticsTooManyVulkanQueueFamilies.Data());
                var allocated = queueCount;
                vkGetPhysicalDeviceQueueFamilyProperties(devices[i], &queueCount, queues);
                if (queueCount > allocated) return new("unknown", Messages.DiagnosticsVulkanQueueInventoryChanged.Data());
                var compute = false;
                for (var q = 0; q < queueCount; q++) if ((queues[q].Flags & 2) != 0 && queues[q].Count > 0) compute = true;
                if (!compute) continue;
                var name = new ReadOnlySpan<byte>(properties + 20, 256);
                var end = name.IndexOf((byte)0);
                compatible.Add(Encoding.UTF8.GetString(end < 0 ? name : name[..end]));
                if (ids is not null)
                {
                    var identity = new VulkanDeviceIdentity { Type = 1000071004 };
                    var properties2 = new PhysicalProperties2 { Type = 1000059001, Next = &identity };
                    try
                    {
                        vkGetPhysicalDeviceProperties2(devices[i], &properties2);
                        if (identity.LuidValid != 0) AddAdapterId(ids, identity.Luid, identity.NodeMask);
                    }
                    catch (EntryPointNotFoundException) { }
                }
            }
            return compatible.Count > 0
                ? new("compatible", Messages.DiagnosticsVulkanGPUComputeQueueAndBitStorage.Data(string.Join(", ", compatible)))
                : new("incompatible", Messages.DiagnosticsNoEnumeratedVulkanGPUMeetsTheBasic.Data());
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return new("unknown", Messages.DiagnosticsVulkanAPIUnavailableOrIncompleteSupportIs.Data()); }
        finally { if (instance != 0) vkDestroyInstance(instance, 0); }
    }

    private static void AddAdapterId(HashSet<string> ids, ulong luid, uint nodeMask)
    {
        // DXGI inventory exposes phys_0. Do not guess how other linked nodes map to PDH.
        if (luid != 0 && nodeMask == 1) ids.Add($"luid_0x{(uint)(luid >> 32):x8}_0x{(uint)luid:x8}_phys_0");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, AvailableExtended; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayDevice { public uint Size; public fixed char Name[32]; public fixed char Description[128]; public uint Flags; public fixed char Id[128]; public fixed char Key[128]; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo { public uint Type; public nint Next, Name; public uint Version; public nint Engine; public uint EngineVersion, ApiVersion; }
    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo { public uint Type; public nint Next; public uint Flags; public ApplicationInfo* Application; public uint LayerCount; public nint Layers; public uint ExtensionCount; public nint Extensions; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PhysicalFeatures2 { public uint Type; public void* Next; public fixed uint Features[55]; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PhysicalProperties2 { public uint Type; public void* Next; public fixed ulong Properties[128]; }
    [StructLayout(LayoutKind.Sequential)]
    private struct VulkanDeviceIdentity
    {
        public uint Type;
        public void* Next;
        public fixed byte DeviceAndDriverUuid[32];
        public ulong Luid;
        public uint NodeMask, LuidValid;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Vulkan11Features { public uint Type; public nint Next; public uint StorageBuffer16BitAccess; public fixed uint Others[11]; }
    [StructLayout(LayoutKind.Sequential)]
    private struct QueueFamily { public uint Flags, Count, Timestamp, Width, Height, Depth; }

    [LibraryImport("kernel32.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GlobalMemoryStatusEx(MemoryStatus* memory);
    [LibraryImport("user32.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int EnumDisplayDevicesW(char* device, uint index, DisplayDevice* display, uint flags);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuInit(uint flags);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuDriverGetVersion(out int version);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuDeviceGetCount(out int count);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuDeviceGet(out int device, int index);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuDeviceGetName(byte* name, int length, int device);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuDeviceGetAttribute(out int value, int attribute, int device);
    [LibraryImport("nvcuda.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int cuDeviceGetLuid(ulong* luid, out uint nodeMask, int device);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int vkEnumerateInstanceVersion(out uint version);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int vkCreateInstance(InstanceCreateInfo* create, nint allocator, out nint instance);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void vkDestroyInstance(nint instance, nint allocator);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int vkEnumeratePhysicalDevices(nint instance, uint* count, nint* devices);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void vkGetPhysicalDeviceProperties(nint device, byte* properties);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void vkGetPhysicalDeviceProperties2(nint device, PhysicalProperties2* properties);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void vkGetPhysicalDeviceFeatures2(nint device, PhysicalFeatures2* features);
    [LibraryImport("vulkan-1.dll")][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void vkGetPhysicalDeviceQueueFamilyProperties(nint device, uint* count, QueueFamily* queues);
}
