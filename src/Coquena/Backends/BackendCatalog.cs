using System.Globalization;
using System.Text.RegularExpressions;

namespace Coquena.Backends;

public sealed class BackendException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record CudaDevice(string Name, int ComputeCapability);
public sealed record AccelerationEvidence(string State, MessageData Diagnostic);
public sealed record HardwareContext(string Platform, string Cpu, ulong? MemoryBytes,
    string[] DisplayAdapters, int? CudaDriverVersion, CudaDevice[] CudaDevices,
    AccelerationEvidence Cuda, AccelerationEvidence Vulkan);
public sealed record ReleaseAsset(string Name, long Size, string Url);
public sealed record OfficialRelease(string Tag, ReleaseAsset[] Assets);
public sealed record BackendCandidate(string Release, string Variant, string Platform,
    string Compatibility, MessageData Diagnostic, ReleaseAsset[] Artifacts, bool Complete, int ToolkitVersion = 0);
public sealed record BackendResolution(BackendCandidate? Selected, BackendCandidate[] Alternatives);

// Pure selection: metadata and evidence are injectable; no network or filesystem here.
public static partial class BackendCatalog
{
    [GeneratedRegex(@"^b([1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex BuildPattern();
    // Desktop artifacts only: Android, Snapdragon, s390x, xcframework and ui are not backends here.
    [GeneratedRegex(@"^llama-(b[1-9][0-9]*)-bin-(win|ubuntu|macos)(?:-(cpu|vulkan|sycl|sycl-fp16|sycl-fp32|opencl-adreno|(cuda|rocm|openvino)-([1-9][0-9]*)\.([0-9]+)))?-(x64|arm64)\.(zip|tar\.gz)$", RegexOptions.CultureInvariant)]
    private static partial Regex ArtifactPattern();
    [GeneratedRegex(@"^(win|linux|macos)-(x64|arm64)$", RegexOptions.CultureInvariant)]
    private static partial Regex PlatformPattern();

    // Platform is operating system and architecture; the build host named in an artifact is provenance.
    public static string ServerFile(string platform) => platform.StartsWith("win-", StringComparison.Ordinal) ? "llama-server.exe" : "llama-server";
    public static bool KnownPlatform(string? platform) => platform is not null && PlatformPattern().IsMatch(platform);
    // This machine's platform first; another platform's entries only when there is nothing native.
    public static T[] PreferNative<T>(IEnumerable<T> items, Func<T, string> platform)
    {
        var all = items.ToArray();
        var native = all.Where(i => platform(i) == HardwareProbe.HostPlatform).ToArray();
        return native.Length > 0 ? native : all;
    }
    private static readonly string[] PlainFamilies = ["cpu", "vulkan", "metal", "sycl", "sycl-fp16", "sycl-fp32", "opencl-adreno"];
    private static readonly string[] VersionedFamilies = ["cuda", "rocm", "openvino"];

    public static long BuildNumber(string release)
    {
        var match = BuildPattern().Match(release);
        return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out var number) ? number :
            throw new BackendException("invalid-release", Messages.BackendUseLatestOrAnOfficialBNNNNRelease.ToString());
    }

    public static bool ValidFamily(string? family)
    {
        if (family is null || PlainFamilies.Contains(family)) return true;
        var at = family.IndexOf('@');
        return at > 0 && VersionedFamilies.Contains(family[..at]) &&
            int.TryParse(family.AsSpan(at + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var major) &&
            major > 0 && family == $"{family[..at]}@{major}";
    }

    public static BackendResolution Resolve(IEnumerable<OfficialRelease> releases,
        HardwareContext hardware, string? family = null, string release = "latest", string? platform = null)
    {
        platform ??= hardware.Platform;
        if (!ValidFamily(family)) throw new BackendException("invalid-family", Messages.OutputSupportedFamilies.ToString());
        if (release != "latest") _ = BuildNumber(release);
        var candidates = releases.Where(r => release == "latest" || r.Tag == release)
            .SelectMany(r => Candidates(r, hardware)).ToArray();
        // Automatic selection stays on the native platform; another platform needs an explicit family.
        var eligible = candidates.Where(c => c.Platform == platform && c.Complete &&
            (family is null ? platform == hardware.Platform && c.Compatibility == "compatible" : c.Variant == family));
        var selected = eligible.OrderByDescending(c => BuildNumber(c.Release))
            .ThenByDescending(c => Preference(c, hardware))
            .ThenByDescending(c => c.ToolkitVersion)
            .ThenBy(c => c.Artifacts[0].Name, StringComparer.Ordinal).FirstOrDefault();
        return new(selected, candidates.OrderByDescending(c => BuildNumber(c.Release))
            .ThenBy(c => c.Variant, StringComparer.Ordinal).ThenBy(c => c.Platform, StringComparer.Ordinal).ToArray());
    }

    private static int Preference(BackendCandidate c, HardwareContext hardware) =>
        c.Compatibility == "compatible" && c.Variant.StartsWith("cuda@", StringComparison.Ordinal) && hardware.CudaDevices.Length > 0
            ? 100 + int.Parse(c.Variant.AsSpan(5), CultureInfo.InvariantCulture)
            : c.Variant == "vulkan" && c.Compatibility == "compatible" ? 1 : 0;

    private static IEnumerable<BackendCandidate> Candidates(OfficialRelease release, HardwareContext hardware)
    {
        _ = BuildNumber(release.Tag);
        if (release.Assets.Select(a => a.Name).Distinct(StringComparer.Ordinal).Count() != release.Assets.Length)
            throw new BackendException("invalid-metadata", Messages.BackendDuplicateArtifactNames.ToString());
        foreach (var asset in release.Assets)
        {
            var m = ArtifactPattern().Match(asset.Name);
            if (!m.Success || m.Groups[1].Value != release.Tag) continue;
            var system = m.Groups[2].Value;
            if (m.Groups[8].Value != (system == "win" ? "zip" : "tar.gz")) continue;
            var arch = m.Groups[7].Value;
            var platform = $"{(system == "ubuntu" ? "linux" : system)}-{arch}";
            var versioned = m.Groups[4].Success;
            int major = 0, minor = 0;
            if (versioned && (!int.TryParse(m.Groups[5].Value, out major) || major > 9999 ||
                !int.TryParse(m.Groups[6].Value, out minor) || minor > 99))
                throw new BackendException("invalid-metadata", Messages.BackendInvalidToolkitVersionInCUDAArtifact.ToString());
            var cuda = versioned && m.Groups[4].Value == "cuda";
            if (cuda && major > 99) throw new BackendException("invalid-metadata", Messages.BackendInvalidToolkitVersionInCUDAArtifact.ToString());
            // Without a variant token the build is the default one: Metal on Apple Silicon, CPU elsewhere.
            var variant = versioned ? $"{m.Groups[4].Value}@{major}" : m.Groups[3].Success ? m.Groups[3].Value
                : platform == "macos-arm64" ? "metal" : "cpu";
            ReleaseAsset[] artifacts = [asset];
            var complete = true;
            if (cuda)
            {
                var extension = m.Groups[8].Value;
                var suffix = $"bin-{system}-cuda-{m.Groups[5].Value}.{m.Groups[6].Value}-{arch}.{extension}";
                var dependencies = release.Assets.Where(a => a.Name == $"cudart-llama-{suffix}" ||
                    a.Name == $"cudart-llama-{release.Tag}-{suffix}").ToArray();
                complete = dependencies.Length == 1;
                if (complete) artifacts = [asset, dependencies[0]];
            }
            var evidence = platform != hardware.Platform ? new AccelerationEvidence("incompatible", Messages.DiagnosticsOperatingSystemOrArchitectureDiffersFromThe.Data())
                : cuda ? CudaCompatibility(hardware, major, minor)
                : variant switch
                {
                    "cpu" => new("compatible", Messages.DiagnosticsNativeCPUArchitectureOfficialPortableFallback.Data()),
                    "metal" => new("compatible", Messages.DiagnosticsAppleSiliconIncludesMetal.Data()),
                    "vulkan" => hardware.Vulkan,
                    _ => new("unknown", Messages.DiagnosticsCoquenaCannotCheckThisFamily.Data(variant.Split('@')[0])),
                };
            yield return new(release.Tag, variant, platform, evidence.State,
                complete ? evidence.Diagnostic : Messages.BackendMissingCudart.Data() with { Cause = evidence.Diagnostic }, artifacts, complete,
                cuda || versioned ? major * 1000 + minor * 10 : 0);
        }
    }

    private static AccelerationEvidence CudaCompatibility(HardwareContext hardware, int major, int minor)
    {
        if (hardware.Cuda.State != "compatible") return hardware.Cuda;
        if (major is not (12 or 13)) return new("unknown", Messages.DiagnosticsCoquenaCannotYetCheckCUDABackendsThey.Data(major));
        if (hardware.CudaDriverVersion is not int driver || hardware.CudaDevices.Length == 0)
            return new("unknown", Messages.DiagnosticsCouldNotReadTheNVIDIADriverVersion.Data());
        var minimumSm = major == 13 ? 75 : 50;
        var devices = hardware.CudaDevices.Where(d => d.ComputeCapability >= minimumSm).ToArray();
        if (devices.Length == 0) return new("incompatible", Messages.DiagnosticsNoDetectedGPUIsRecentEnoughFor.Data(major, minimumSm / 10, minimumSm % 10));
        if (driver / 1000 < major) return new("incompatible", Messages.DiagnosticsTheInstalledNVIDIADriverSupportsUpTo.Data(driver / 1000, driver % 1000 / 10, major));
        if (driver < major * 1000 + minor * 10)
            return new("unknown", Messages.DiagnosticsTheInstalledNVIDIADriverSupportsCUDAThis.Data(driver / 1000, driver % 1000 / 10, major, minor));
        if (devices.All(d => d.ComputeCapability >= 100) && major == 12 && minor < 8)
            return new("unknown", Messages.DiagnosticsBlackwellGPUsRequireCUDAOrLaterThis.Data(major, minor));
        if (devices.All(d => d.ComputeCapability > 121))
            return new("unknown", Messages.DiagnosticsTheDetectedGPUsAreNewerThanThose.Data());
        return new("compatible", Messages.DiagnosticsNVIDIADriverAndGPUCompatibleWithCUDA.Data(major, minor));
    }
}
