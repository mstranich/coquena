using System.Diagnostics;
using System.Net;
using System.Text;
using Coquena.Backends;

namespace Coquena.Tests;

internal static class BackendTests
{
    private static int checks;
    private static void Check(bool value, string name)
    { checks++; if (!value) throw new Exception($"Backend: {name} ({checks})"); }
    private static HardwareContext Nvidia(int driver = 13040, int sm = 86) =>
        new("win-x64", "Fixture CPU", 16UL * 1024 * 1024 * 1024, ["Fixture NVIDIA", "Fixture Intel"], driver,
            [new("Fixture NVIDIA", sm)], new("compatible", "Driver y GPU detectados"), new("compatible", "GPU Vulkan detectada"));
    private static HardwareContext Unknown() => Nvidia() with
    { CudaDriverVersion = null, CudaDevices = [], Cuda = new("unknown", "No se pudo consultar driver"), Vulkan = new("unknown", "Loader ausente") };
    private static ReleaseAsset Asset(string name, string tag) => new(name, 123,
        $"https://github.com/ggml-org/llama.cpp/releases/download/{tag}/{name}");
    private static OfficialRelease Release(string tag, params string[] flavors)
    {
        List<ReleaseAsset> assets = [];
        foreach (var flavor in flavors)
        {
            assets.Add(Asset($"llama-{tag}-bin-win-{flavor}.zip", tag));
            if (flavor.StartsWith("cuda-", StringComparison.Ordinal)) assets.Add(Asset($"cudart-llama-bin-win-{flavor}.zip", tag));
        }
        return new(tag, assets.ToArray());
    }
    private static void Fails(Action action, string code)
    {
        try { action(); throw new Exception($"Expected {code}"); }
        catch (BackendException e) { Check(e.Code == code, $"diagnostic {code}, received {e.Code}"); }
    }
    private static string Json(OfficialRelease release) => $$"""
        {"tag_name":"{{release.Tag}}","draft":false,"prerelease":false,"assets":[{{string.Join(",", release.Assets.Select(a => $$"""
        {"name":"{{a.Name}}","size":{{a.Size}},"state":"uploaded","browser_download_url":"{{a.Url}}","digest":"sha256:ignored-for-backends"}
        """))}}]}
        """;

    private sealed class Fixture(Func<string, HttpResponseMessage> response) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public List<string?> Authorizations { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Check(request.Method == HttpMethod.Get && request.RequestUri!.Host == "api.github.com", "metadata GET only");
            Check(request.Headers.UserAgent.Count > 0, "GitHub user agent");
            var path = request.RequestUri!.PathAndQuery;
            Calls.Add(path);
            Authorizations.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(response(path));
        }
    }
    private static HttpResponseMessage Ok(OfficialRelease release) => new(HttpStatusCode.OK)
    { Content = new StringContent(Json(release), Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Page(params OfficialRelease[] releases) => new(HttpStatusCode.OK)
    {
        Content = new StringContent("[{\"tag_name\":\"v0.6.0\",\"draft\":false,\"assets\":[]}," +
            string.Join(",", releases.Select(r => Json(r).Replace("\"prerelease\":false", "\"prerelease\":true"))) + "]",
            Encoding.UTF8, "application/json")
    };

    // Asset names from an official release (b13019), all platforms.
    private static void CatalogAcrossPlatforms()
    {
        const string tag = "b13019";
        string[] names = ["cudart-llama-b13019-bin-ubuntu-cuda-12.8-x64.tar.gz", "cudart-llama-b13019-bin-ubuntu-cuda-13.5-arm64.tar.gz",
            "cudart-llama-b13019-bin-ubuntu-cuda-13.5-x64.tar.gz", "cudart-llama-bin-win-cuda-12.4-x64.zip",
            "cudart-llama-bin-win-cuda-13.5-arm64.zip", "cudart-llama-bin-win-cuda-13.5-x64.zip",
            "llama-b13019-bin-android-arm64-snapdragon.tar.gz", "llama-b13019-bin-android-arm64.tar.gz",
            "llama-b13019-bin-linux-arm64-snapdragon.tar.gz", "llama-b13019-bin-macos-arm64.tar.gz", "llama-b13019-bin-macos-x64.tar.gz",
            "llama-b13019-bin-ubuntu-26.04-s390x.tar.gz", "llama-b13019-bin-ubuntu-arm64.tar.gz", "llama-b13019-bin-ubuntu-cuda-12.8-x64.tar.gz",
            "llama-b13019-bin-ubuntu-cuda-13.5-arm64.tar.gz", "llama-b13019-bin-ubuntu-cuda-13.5-x64.tar.gz",
            "llama-b13019-bin-ubuntu-openvino-2026.5-x64.tar.gz", "llama-b13019-bin-ubuntu-rocm-10.0-x64.tar.gz",
            "llama-b13019-bin-ubuntu-s390x.tar.gz", "llama-b13019-bin-ubuntu-sycl-fp16-x64.tar.gz", "llama-b13019-bin-ubuntu-sycl-fp32-x64.tar.gz",
            "llama-b13019-bin-ubuntu-vulkan-arm64.tar.gz", "llama-b13019-bin-ubuntu-vulkan-x64.tar.gz", "llama-b13019-bin-ubuntu-x64.tar.gz",
            "llama-b13019-bin-ubuntu-zdnn-s390x.tar.gz", "llama-b13019-bin-win-cpu-arm64.zip", "llama-b13019-bin-win-cpu-x64.zip",
            "llama-b13019-bin-win-cuda-12.4-x64.zip", "llama-b13019-bin-win-cuda-13.5-arm64.zip", "llama-b13019-bin-win-cuda-13.5-x64.zip",
            "llama-b13019-bin-win-opencl-adreno-arm64.zip", "llama-b13019-bin-win-openvino-2026.5-x64.zip", "llama-b13019-bin-win-rocm-10.0-x64.zip",
            "llama-b13019-bin-win-sycl-x64.zip", "llama-b13019-bin-win-vulkan-arm64.zip", "llama-b13019-bin-win-vulkan-x64.zip",
            "llama-b13019-ui.tar.gz", "llama-b13019-xcframework.zip"];
        var release = new OfficialRelease(tag, names.Select(n => Asset(n, tag)).ToArray());
        var linux = Unknown() with { Platform = "linux-x64" };
        var all = BackendCatalog.Resolve([release], linux).Alternatives;
        string Key(BackendCandidate c) => $"{c.Platform}/{c.Variant}";
        string[] expected = ["linux-arm64/cpu", "linux-arm64/cuda@13", "linux-arm64/vulkan", "linux-x64/cpu", "linux-x64/cuda@12",
            "linux-x64/cuda@13", "linux-x64/openvino@2026", "linux-x64/rocm@10", "linux-x64/sycl-fp16", "linux-x64/sycl-fp32",
            "linux-x64/vulkan", "macos-arm64/metal", "macos-x64/cpu", "win-arm64/cpu", "win-arm64/cuda@13", "win-arm64/opencl-adreno",
            "win-arm64/vulkan", "win-x64/cpu", "win-x64/cuda@12", "win-x64/cuda@13", "win-x64/openvino@2026", "win-x64/rocm@10",
            "win-x64/sycl", "win-x64/vulkan"];
        Check(all.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(expected), "desktop artifacts of every platform, nothing else");
        Check(all.Where(c => c.Variant.StartsWith("cuda@")).All(c => c.Complete && c.Artifacts.Length == 2), "cudart paired on every platform");
        Check(all.Single(c => Key(c) == "linux-x64/cuda@12").Artifacts[1].Name == "cudart-llama-b13019-bin-ubuntu-cuda-12.8-x64.tar.gz", "linux cudart");
        Check(BackendCatalog.Resolve([release], linux).Selected is { Variant: "cpu", Platform: "linux-x64" }, "automatic linux without evidence: cpu");
        Check(BackendCatalog.Resolve([release], linux with { Vulkan = new("compatible", "GPU") }).Selected?.Variant == "vulkan", "automatic linux vulkan");
        Check(BackendCatalog.Resolve([release], linux, "rocm@10").Selected?.Compatibility == "unknown", "explicit rocm unknown");
        Check(BackendCatalog.Resolve([release], linux, "cpu", platform: "macos-arm64").Selected is null, "metal is the macOS arm64 family");
        Check(BackendCatalog.Resolve([release], linux, "metal", platform: "macos-arm64").Selected?.Compatibility == "incompatible", "explicit other platform resolvable");
        Check(BackendCatalog.Resolve([release], linux, platform: "macos-arm64").Selected is null, "no automatic selection for another platform");
        Check(BackendCatalog.Resolve([release], Unknown() with { Platform = "macos-arm64" }).Selected?.Variant == "metal", "automatic macOS metal");
        Check(BackendCatalog.Resolve([release], Nvidia(), "cuda@13").Selected?.Artifacts[0].Name == "llama-b13019-bin-win-cuda-13.5-x64.zip", "windows unchanged");
        foreach (var family in new[] { "metal", "sycl-fp16", "opencl-adreno", "rocm@10", "openvino@2026" })
            Check(BackendCatalog.ValidFamily(family), $"family {family}");
        foreach (var family in new[] { "rocm", "rocm@0", "openvino@01", "zdnn", "snapdragon", "metal@1" })
            Check(!BackendCatalog.ValidFamily(family), $"invalid family {family}");
        Check(BackendCatalog.KnownPlatform("linux-arm64") && !BackendCatalog.KnownPlatform("ubuntu-x64") && !BackendCatalog.KnownPlatform("linux-s390x"), "platforms");

        var candidate = BackendCatalog.Resolve([release], linux, "metal", platform: "macos-arm64").Selected!;
        List<string> warnings = [];
        Fails(() => ScopedBackends.CheckCompatibility(candidate, linux, false, warnings.Add), "unsupported-platform");
        ScopedBackends.CheckCompatibility(candidate, linux, true, warnings.Add);
        Check(warnings.Count == 1 && warnings[0].Contains("macos-arm64") && warnings[0].Contains("linux-x64"), "--force warns about the other platform");
        var incompatible = BackendCatalog.Resolve([release], linux with { Vulkan = new("incompatible", "no device") }, "vulkan").Selected!;
        warnings.Clear();
        ScopedBackends.CheckCompatibility(incompatible, linux with { Vulkan = new("incompatible", "no device") }, false, warnings.Add);
        Check(warnings.Count == 1 && warnings[0].Contains("cpu"), "hardware incompatibility warns and suggests without stopping");
    }

    public static async Task Run(string? executable)
    {
        var hardware = Nvidia();
        var newerCpu = Release("b10010", "cpu-x64", "cpu-arm64", "rocm-10.0-x64");
        var older = Release("b10009", "cpu-x64", "cuda-12.4-x64", "cuda-13.4-x64", "vulkan-x64");
        var resolution = BackendCatalog.Resolve([older, newerCpu], hardware);
        Check(resolution.Selected?.Release == "b10010" && resolution.Selected.Variant == "cpu", "build priority before hardware, numeric not lexical");
        Check(resolution.Alternatives.Single(c => c.Variant == "rocm@10").Compatibility == "unknown", "unverifiable family offered as unknown");
        CatalogAcrossPlatforms();
        Check(BackendCatalog.Resolve([newerCpu, older], hardware, "cuda@12").Selected?.Release == "b10009", "latest constrained by CUDA filter");
        Check(BackendCatalog.Resolve([older], hardware).Selected?.Variant == "cuda@13", "CUDA highest compatible major");
        Check(BackendCatalog.Resolve([older], Nvidia(12040)).Selected?.Variant == "cuda@12", "exclude incompatible newer CUDA");
        Check(BackendCatalog.Resolve([older], Unknown()).Selected?.Variant == "cpu", "unknown acceleration CPU fallback");
        var incompatible = hardware with { Cuda = new("incompatible", "No CUDA"), Vulkan = new("incompatible", "No Vulkan") };
        Check(BackendCatalog.Resolve([older], incompatible).Selected?.Variant == "cpu", "incompatible acceleration CPU fallback");
        Check(BackendCatalog.Resolve([older], Unknown(), "cuda@13").Selected?.Compatibility == "unknown", "explicit unknown preserved");
        Check(BackendCatalog.Resolve([older], incompatible, "vulkan").Selected?.Compatibility == Messages.Incompatible.ToString(), "explicit incompatible preserved");
        Check(BackendCatalog.Resolve([older], hardware, "cuda@12", "b10010").Selected is null, "explicit build no substitution");
        Check(BackendCatalog.Resolve([older], hardware, "cuda@12", "b10009").Selected?.Variant == "cuda@12", "CUDA major not llama build");
        Check(BackendCatalog.Resolve([Release("b10011", "cpu-arm64", "cuda-13.4-arm64")], hardware, "cpu").Selected is null, "explicit wrong platform rejected");
        Check(BackendCatalog.Resolve([Release("b10011", "cpu-arm64")], hardware with { Platform = "linux-x64" }, "cpu").Selected is null, "different OS rejected");
        Check(BackendCatalog.Resolve([older], Nvidia(13040, 61)).Selected?.Variant == "cuda@12", "CUDA13 unsupported SM excluded");
        Check(BackendCatalog.Resolve([older], Nvidia(13020), "cuda@13").Selected?.Compatibility == "unknown", "minor compatibility not presumed");
        Check(BackendCatalog.Resolve([older], Nvidia(13040, 120), "cuda@12").Selected?.Compatibility == "unknown", "Blackwell older toolkit PTX coverage not presumed");
        Check(BackendCatalog.Resolve([Release("b1", "cuda-14.0-x64")], hardware, "cuda@14").Selected?.Compatibility == "unknown", "future CUDA diagnostic");
        Check(BackendCatalog.Resolve([older], Nvidia(13040, 130), "cuda@13").Selected?.Compatibility == "unknown", "future GPU unknown");
        var noRuntime = older with { Assets = older.Assets.Where(a => !a.Name.StartsWith("cudart")).ToArray() };
        Check(BackendCatalog.Resolve([noRuntime], hardware).Selected?.Variant == "vulkan", "incomplete CUDA bundle excluded");
        Check(BackendCatalog.Resolve([noRuntime], hardware, "cuda@12").Selected is null, "explicit incomplete bundle not selected");
        var tied = Release("b1", "cuda-12.4-x64", "cuda-12.9-x64");
        Check(BackendCatalog.Resolve([tied], hardware, "cuda@12").Selected?.ToolkitVersion == 12090, "same-major highest minor deterministic");
        var pinnedRuntime = older with { Assets = older.Assets.Select(a => a.Name.StartsWith("cudart") ? Asset(a.Name.Replace("cudart-llama-", "cudart-llama-b10009-"), "b10009") : a).ToArray() };
        Check(BackendCatalog.Resolve([pinnedRuntime], hardware, "cuda@12").Selected?.Artifacts.Length == 2, "versioned cudart name supported");
        Check(BackendCatalog.Resolve([older], hardware, "cuda@12").Selected?.Artifacts.All(a => a.Url.Contains("/b10009/")) == true, "dependency pinned same release");
        foreach (var invalid in new[] { "rocm", "cuda", "cuda@012", "cuda@-1", "cpu:b10", "lab/cpu", "ggml/cpu", "cuda@0" })
            Fails(() => BackendCatalog.Resolve([older], hardware, invalid), "invalid-family");
        foreach (var invalid in new[] { "12", "b0", "b01", "b-1", "b999999999999999999999", "../latest" })
            Fails(() => BackendCatalog.BuildNumber(invalid), "invalid-release");
        Fails(() => BackendCatalog.Resolve([older with { Assets = [older.Assets[0], older.Assets[0]] }], hardware), "invalid-metadata");
        Fails(() => BackendCatalog.Resolve([Release("b1", "cuda-999999999999999999.4-x64")], hardware), "invalid-metadata");

        var json = Json(older);
        Check(OfficialBackendSource.Parse(Encoding.UTF8.GetBytes(json)).Assets.Length == older.Assets.Length, "metadata parsing fixture");
        foreach (var malformed in new[] { "{}", "null", "{", json.Replace("\"size\":123", "\"size\":-1"),
            json.Replace("\"draft\":false", "\"draft\":true"), json.Replace("\"draft\":false", "\"draft\":false,\"draft\":false"),
            json.Replace("https://github.com/ggml-org/llama.cpp", "https://evil.example/ggml-org/llama.cpp"), json.Replace("\"size\":123", "\"size\":\"123\"") })
            Fails(() => OfficialBackendSource.Parse(Encoding.UTF8.GetBytes(malformed)), "invalid-metadata");

        using (var fixture = new Fixture(path => path.Contains("?per_page") ? Page(newerCpu, older) : path.EndsWith("/tags/b10009") ? Ok(older) : new(HttpStatusCode.NotFound)))
        using (var client = new HttpClient(fixture))
        {
            var source = new OfficialBackendSource(client);
            var result = await source.ResolveAsync(hardware, "cuda@12", "latest");
            Check(result.Selected?.Release == "b10009" && fixture.Calls.Count == 1, "latest picks the newest build within the filter from one page");
            fixture.Calls.Clear();
            result = await source.ResolveAsync(hardware, null, "latest");
            Check(result.Selected?.Variant == "cpu" && fixture.Calls.Count == 1, "latest CPU wins no unnecessary older calls");
            fixture.Calls.Clear();
            result = await source.ResolveAsync(hardware, "cuda@13", "b10009");
            Check(result.Selected?.Variant == "cuda@13" && fixture.Calls.Single().EndsWith("/tags/b10009"), "explicit release endpoint only");
            using var output = new StringWriter(); using var error = new StringWriter();
            var code = BackendCli.Run(["backend", "remote", "cuda@13", "--release", "b10009"], output, error, Unknown, source);
            Check(code == 0 && error.ToString().Length == 0 && output.ToString().Contains(Messages.BackendChoice(true)) && output.ToString().Contains("[unknown]"), "CLI explicit unknown diagnostics");
            Check(output.ToString().Contains(Messages.BackendQueryOnly) && !output.ToString().Contains("digest"), "consultation only no backend hash");
        }
        // Each suite runs in its own process, so the variable does not reach other suites.
        using (var fixture = new Fixture(path => path.Contains("?per_page") ? Page(newerCpu) : new(HttpStatusCode.NotFound)))
        using (var client = new HttpClient(fixture))
        {
            var previous = Environment.GetEnvironmentVariable("GITHUB_TOKEN");
            try
            {
                Environment.SetEnvironmentVariable("GITHUB_TOKEN", "fixture-token");
                await new OfficialBackendSource(client).ResolveAsync(hardware, null, "latest");
                Environment.SetEnvironmentVariable("GITHUB_TOKEN", null);
                await new OfficialBackendSource(client).ResolveAsync(hardware, null, "latest");
            }
            finally { Environment.SetEnvironmentVariable("GITHUB_TOKEN", previous); }
            Check(fixture.Authorizations is ["Bearer fixture-token", null], "GITHUB_TOKEN authenticates the API query only when defined");
        }
        using (var fixture = new Fixture(path => path.Contains("?per_page") ? Page(Release("b5", "cpu-arm64"), Release("b4", "cpu-x64")) : throw new Exception("tags must not be walked")))
        using (var client = new HttpClient(fixture))
        {
            Check((await new OfficialBackendSource(client).ResolveAsync(hardware, "cpu", "latest")).Selected?.Release == "b4" && fixture.Calls.Count == 1, "latest takes the newest compatible build from one listing page");
        }
        using (var fixture = new Fixture(path => path.Contains("?per_page") ? Page(older, newerCpu) : throw new Exception("/latest must not be queried")))
        using (var client = new HttpClient(fixture))
        {
            Check((await new OfficialBackendSource(client).ResolveAsync(hardware, null, "latest")).Selected?.Release == "b10010", "ignore stable marker, include bNNNN prereleases, compare numeric builds");
        }
        using (var fixture = new Fixture(path => path.EndsWith("page=1")
            ? new(HttpStatusCode.OK) { Content = new StringContent("[{\"tag_name\":\"v0.6.0\",\"draft\":false,\"assets\":[]}]") }
            : Page(newerCpu)))
        using (var client = new HttpClient(fixture))
        {
            Check((await new OfficialBackendSource(client).ResolveAsync(hardware, null, "latest")).Selected?.Release == "b10010" && fixture.Calls.Count == 2, "listing pagination past non-build marker");
        }
        using (var fixture = new Fixture(_ => Page(newerCpu, newerCpu)))
        using (var client = new HttpClient(fixture))
            Fails(() => new OfficialBackendSource(client).ResolveAsync(hardware, null, "latest").GetAwaiter().GetResult(), "invalid-metadata");
        using (var fixture = new Fixture(_ => throw new HttpRequestException("fixture offline")))
        using (var client = new HttpClient(fixture))
            Fails(() => new OfficialBackendSource(client).ResolveAsync(hardware, null, "latest").GetAwaiter().GetResult(), "remote-unavailable");
        foreach (var (status, code) in new[] { (HttpStatusCode.NotFound, "release-not-found"), (HttpStatusCode.Forbidden, "remote-rate-limit"), (HttpStatusCode.TooManyRequests, "remote-rate-limit"), (HttpStatusCode.InternalServerError, "remote-status") })
        {
            using var fixture = new Fixture(_ => new(status)); using var client = new HttpClient(fixture);
            Fails(() => new OfficialBackendSource(client).ResolveAsync(hardware, null, "b1").GetAwaiter().GetResult(), code);
        }
        var full = Enumerable.Range(0, 29).Select(i => Release($"b{200 - i}", "cpu-arm64")).ToArray();
        using (var fixture = new Fixture(path => path.Contains("?per_page") ? Page(full) : throw new Exception("tags must not be walked")))
        using (var client = new HttpClient(fixture))
        {
            Fails(() => new OfficialBackendSource(client).ResolveAsync(hardware, "cuda@12", "latest").GetAwaiter().GetResult(), "no-recent-build");
            Check(fixture.Calls.Count == 1, "no compatible build in the recent page costs one query");
        }
        using (var fixture = new Fixture(path => path.Contains("?per_page") ? Page(Release("b100", "cpu-arm64")) : throw new Exception("tags must not be walked")))
        using (var client = new HttpClient(fixture))
        {
            var result = await new OfficialBackendSource(client).ResolveAsync(hardware, "cuda@12", "latest");
            Check(result.Selected is null && fixture.Calls.Count == 1, "a listing that ends on the page is a complete search without selection");
        }
        using (var fixture = new Fixture(_ => Ok(older)))
        using (var client = new HttpClient(fixture))
        {
            Fails(() => new OfficialBackendSource(client).ResolveAsync(hardware, null, "b1").GetAwaiter().GetResult(), "invalid-metadata");
            var oversized = new string(' ', OfficialBackendSource.MaxMetadataBytes + 1);
            using var bigFixture = new Fixture(_ => new(HttpStatusCode.OK) { Content = new StringContent(oversized) });
            using var bigClient = new HttpClient(bigFixture);
            Fails(() => new OfficialBackendSource(bigClient).ResolveAsync(hardware, null, "latest").GetAwaiter().GetResult(), "metadata-limit");
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            using var output = new StringWriter(); using var error = new StringWriter();
            Check(BackendCli.Run(["backend", "remote"], output, error, () => hardware, new(client), cancel.Token) == 1 && error.ToString().Contains("query-cancelled"), "cancellation typed");
        }
        foreach (var arguments in new string[][] { ["system"], ["system", "extra"], ["system", "probe", "extra"], ["system", "probe", "--json"], ["system", "probe", "--help"], ["backend"], ["backend", "install", "--unknown"], ["backend", "remote", "--json"],
            ["backend", "remote", "--release"], ["backend", "remote", "cpu", "vulkan"], ["backend", "remote", "--release", "12"],
            ["backend", "remote", "rocm"], ["backend", "remote", "--release", "b1", "--release", "b2"] })
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Check(BackendCli.Run(arguments, output, error, () => throw new Exception("Invalid arguments must not probe hardware")) == 2 && output.ToString().Length == 0, "CLI invalid arguments before effects");
        }
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            Check(BackendCli.Run(["system", "probe"], output, error, Unknown) == 0 && output.ToString().Contains("unknown") && output.ToString().Contains(Messages.ProbeLocalOnly) && error.ToString().Length == 0, "system probe missing evidence honest");
        }
        using (var fixture = new Fixture(_ => throw new Exception("Unsupported platform must not query provider")))
        using (var client = new HttpClient(fixture))
        using (var output = new StringWriter())
        using (var error = new StringWriter())
            Check(BackendCli.Run(["backend", "remote"], output, error, () => hardware with { Platform = "linux-s390x" }, new(client)) == 1 &&
                fixture.Calls.Count == 0 && error.ToString().Contains("unsupported-platform"), "M1 native platform boundary before network");
        if (executable is not null)
        {
            var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add("system");
            start.ArgumentList.Add("probe");
            using var process = Process.Start(start) ?? throw new Exception("Native system did not start");
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30_000)) { process.Kill(true); throw new Exception("Native system timeout"); }
            Check(process.ExitCode == 0 && (await stdout).Contains(Messages.NativePlatform("win-x64")) && (await stderr).Length == 0, "published system process real probes");
        }
        Console.WriteLine($"OK: {checks} comprobaciones de backends (fixtures sin binarios/pesos, metadatos simulados)." );
    }
}
