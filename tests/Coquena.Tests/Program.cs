using System.Diagnostics;
using Coquena;

// Match the product's output contract, including fixture and failure diagnostics.
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
// Crash tests interrupt processes; data already written survives that without a
// device flush, which dominated suite time. The published product keeps flushing.
Coquena.Durable.FlushToDisk = Environment.GetEnvironmentVariable("COQUENA_TEST_FSYNC") == "1";
// macOS temporary directories live under /var and /tmp, links to /private/var and /private/tmp;
// managed storage refuses links in its path, so suites and their child processes use the real one.
if (OperatingSystem.IsMacOS() && Path.GetTempPath() is var temporary && (temporary.StartsWith("/var/", StringComparison.Ordinal) || temporary.StartsWith("/tmp/", StringComparison.Ordinal)))
    Environment.SetEnvironmentVariable("TMPDIR", "/private" + temporary);
// No test reaches GitHub; child processes inherit the switch.
Environment.SetEnvironmentVariable("COQUENA_NO_UPDATE_CHECK", "1");
// Tests use the same language selection as the executable. An explicit test-only
// switch exercises the same assertions with either delivered language.
var testLanguage = args is ["--language", var selectedLanguage, ..] ? selectedLanguage : null;
if (testLanguage is not null) args = args[2..];
Localization.Apply(testLanguage, null);
// Any failing check that escapes a suite ends the process with exit code 1 and its
// diagnostic. Native AOT would otherwise fail fast (0xC0000409) and Windows would keep
// the run waiting on an error dialog that only means "a test failed".
AppDomain.CurrentDomain.UnhandledException += (_, failure) =>
{
    Console.Error.WriteLine(failure.ExceptionObject);
    Console.Error.Flush();
    Environment.Exit(1);
};
// Preserve a failing exit code without sending ordinary assertion/setup failures
// through Native AOT's unhandled-exception termination path and Windows dialogs.
static async Task CheckedRun(Func<Task> run)
{
    try { await run(); }
    catch (Exception error)
    {
        Console.Error.WriteLine(error);
        Environment.ExitCode = 1;
    }
}
if (args is ["--localization-tests"])
{
    await CheckedRun(() => { Coquena.Tests.LocalizationTests.Run(); return Task.CompletedTask; });
    return;
}
if (args is ["--localization-native-tests", var nativeLanguageExecutable])
{
    await CheckedRun(() => { Coquena.Tests.LocalizationTests.RunNative(Path.GetFullPath(nativeLanguageExecutable)); return Task.CompletedTask; });
    return;
}
if (args is ["--dashboard-project-setup", var projectRoot, var projectBackend, var projectModel])
{
    await CheckedRun(() => { Coquena.Tests.DashboardProjectTests.PrepareFixture(projectRoot, projectBackend, projectModel); return Task.CompletedTask; });
    return;
}
if (args is ["--dashboard-fixture", var dashboardRoot, var dashboardHardware])
{
    if (dashboardHardware is not ("real" or "synthetic")) throw new ArgumentException("Use real or synthetic.");
    await CheckedRun(() => Coquena.Tests.DashboardFixture.Run(dashboardRoot, dashboardHardware == "synthetic"));
    return;
}
if (args is ["--dashboard-tests"])
{
    await CheckedRun(async () =>
    {
        var checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
            checks++;
        }
        var failures = new List<Exception>();
        void Suite(string name, Action run)
        {
            try { run(); }
            catch (Exception error) { failures.Add(error); Console.Error.WriteLine(name + ": " + error.Message); }
        }
        async Task SuiteAsync(string name, Func<Task> run)
        {
            try { await run(); }
            catch (Exception error) { failures.Add(error); Console.Error.WriteLine(name + ": " + error.Message); }
        }
        Suite("StepProgressTests.Run", () => Coquena.Tests.StepProgressTests.Run(Check));
        Suite("ObservationTimelineTests.Run", () => Coquena.Tests.ObservationTimelineTests.Run(Check));
        Suite("InferenceTaskTests.Run", () => Coquena.Tests.InferenceTaskTests.Run(Check));
        Suite("InferencePresentationTests.Run", () => Coquena.Tests.InferencePresentationTests.Run(Check));
        Suite("DashboardPresentationTests.Run", () => Coquena.Tests.DashboardPresentationTests.Run(Check));
        Suite("RecoveryReleaseTests.Run", () => Coquena.Tests.RecoveryReleaseTests.Run(Check));
        Suite("PresetLoadTests.Run", () => Coquena.Tests.PresetLoadTests.Run(Check));
        Suite("LogStatusTests.Run", () => Coquena.Tests.LogStatusTests.Run(Check));
        Suite("ObserverIntervalTests.Run", () => Coquena.Tests.ObserverIntervalTests.Run(Check));
        Suite("ChatOnceTests.Run", () => Coquena.Tests.ChatOnceTests.Run(Check));
        Suite("LivePresentationTests.Run", () => Coquena.Tests.LivePresentationTests.Run(Check));
        await SuiteAsync("ChatTests.Run", () => Coquena.Tests.ChatTests.Run(Check));
        Suite("DefinitionsPresentationTests.Run", () => Coquena.Tests.DefinitionsPresentationTests.Run(Check));
        Suite("DefinitionsPresentationTests.RunSource", () => Coquena.Tests.DefinitionsPresentationTests.RunSource(Check));
        Suite("SettingsPresentationTests.Run", () => Coquena.Tests.SettingsPresentationTests.Run(Check));
        Suite("SettingsPresentationTests.RunStore", () => Coquena.Tests.SettingsPresentationTests.RunStore(Check));
        await SuiteAsync("ManagementTests.Run", () => Coquena.Tests.ManagementTests.Run(Check));
        await SuiteAsync("ResourceDashboardTests.Run", () => Coquena.Tests.ResourceDashboardTests.Run(Check));
        Suite("TemplateDashboardTests.Run", () => Coquena.Tests.TemplateDashboardTests.Run(Check));
        Suite("RecipeWriterTests.Run", () => Coquena.Tests.RecipeWriterTests.Run(Check));
        await SuiteAsync("RecipeEditorTests.Run", () => Coquena.Tests.RecipeEditorTests.Run(Check));
        await SuiteAsync("AuthoringDashboardTests.Run", () => Coquena.Tests.AuthoringDashboardTests.Run(Check));
        await SuiteAsync("InferenceObservationTests.Run", () => Coquena.Tests.InferenceObservationTests.Run(Check));
        await SuiteAsync("DashboardLogTests.Run", () => Coquena.Tests.DashboardLogTests.Run(Check));
        await SuiteAsync("DashboardProjectTests.Run", () => Coquena.Tests.DashboardProjectTests.Run(Check));
        Console.WriteLine($"Dashboard checks: {checks}; failed suites: {failures.Count}.");
        if (failures.Count != 0) throw new AggregateException(failures);
    });
    return;
}
if (args is ["--authoring-setup", var authoringRoot])
{ await CheckedRun(() => Coquena.Tests.AuthoringDashboardTests.Setup(Path.GetFullPath(authoringRoot))); return; }
if (args.Length is >= 1 and <= 3 && args[0] == "--watch-tests")
{ await Coquena.Tests.WatchTests.Run(args.Length >= 2 ? Path.GetFullPath(args[1]) : null, args.Length == 3 ? Path.GetFullPath(args[2]) : null); return; }
if (args is ["--inference-router-tests", var inferenceBackend, var inferenceModel, var inferenceRoot])
{ await CheckedRun(() => Coquena.Tests.InferenceRouterTests.Run(inferenceBackend, inferenceModel, inferenceRoot)); return; }
if (args.Length is >= 1 and <= 3 && args[0] == "--observation-tests")
{ await CheckedRun(() => Coquena.Tests.ObservationTests.Run(args.Length >= 2 ? Path.GetFullPath(args[1]) : null, args.Length == 3 ? Path.GetFullPath(args[2]) : null)); return; }
if (args.Length is 1 or 2 && args[0] == "--service-log-follow-tests")
{ await Coquena.Tests.ServiceLogFollowTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length == 3 && args[0] == "--start-failure-hook")
{
    var payload = await Console.In.ReadToEndAsync();
    File.AppendAllText(args[1], payload.Trim() + Environment.NewLine);
    Console.WriteLine("HOOK_PRIVATE_OUTPUT"); Console.Error.WriteLine("HOOK_PRIVATE_OUTPUT");
    if (args[2] == "hang") await Task.Delay(TimeSpan.FromSeconds(60));
    Environment.ExitCode = args[2] == "fail" ? 1 : 0;
    return;
}
if (args.Length is 1 or 2 && args[0] == "--service-log-hook-tests")
{ await Coquena.Tests.ServiceLogHookTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length is 2 or 3 && args[0] == "--cleanup-tests")
{ Coquena.Tests.CleanupTests.Run(Path.GetFullPath(args[1]), args.Length == 3 ? Path.GetFullPath(args[2]) : null); return; }

if (args.Length == 2 && args[0] == "--internal-server-signal" && Guid.TryParse(args[1], out var signalId))
{ Environment.ExitCode = Coquena.Servers.ServerRuntime.SignalWorker(Coquena.Storage.Home.Resolve(), signalId); return; }
if (args.Length >= 2 && args[0] == "--m2-server-api" && args[1] == "server")
{ Environment.ExitCode = Coquena.ServerCli.Run(args[2..], Console.Out, Console.Error); return; }

if (args.Length == 5 && args[0] == "--internal-scoped-signal")
{ Environment.ExitCode = Coquena.Servers.ScopedServiceProcess.SignalWorker(args[1], args[2], args[3], args[4]); return; }

if (args.Contains("--scoped-health-child"))
{
    if (args.Contains("--log-stream"))
        _ = Task.Run(async () =>
        {
            var row = 0;
            while (true)
            {
                Console.WriteLine(row % 3 == 0 ? "proxying request to model fixture on port 12345" : $"LOG-{row} · á € 漢 😀 · {new string('x', row % 10 == 0 ? 200 : 0)}");
                Console.Out.Flush(); row++;
                await Task.Delay(100);
            }
        });
    var logMarker = Array.IndexOf(args, "--log-marker");
    if (logMarker >= 0) { Console.WriteLine(args[logMarker + 1]); Console.Out.Flush(); }
    var childMarker = Array.IndexOf(args, "--spawn-stubborn-child");
    if (childMarker >= 0)
    {
        using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        { UseShellExecute = false, ArgumentList = { "--runtime-child" } })!;
        File.WriteAllText(args[childMarker + 1], child.Id.ToString());
        if (args.Contains("--exit-with-child")) return;
    }
    var portValue = args.Length == 2 ? args[1] : args[Array.IndexOf(args, "--port") + 1];
    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, int.Parse(portValue));
    listener.Start();
    var healthRequests = 0;
    while (true)
    {
        using var connection = await listener.AcceptTcpClientAsync();
        using var stream = connection.GetStream();
        var buffer = new byte[4096];
        var received = await stream.ReadAsync(buffer);
        if (received == 0) continue;
        if (args.Contains("--slow-after-first-request") && healthRequests++ > 0) await Task.Delay(6000);
        var status = args.Contains("--health-unready") ? "503 Service Unavailable" : "200 OK";
        await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
    }
}

if (args.Length == 1 && args[0] == "--combination-tests")
{ await Coquena.Tests.CombinationTests.Run(); return; }
if (args.Length is 2 or 3 && args[0] == "--recipe-update-tests")
{ await Coquena.Tests.RecipeUpdateTests.Run(Path.GetFullPath(args[1]), args.Length == 3 ? Path.GetFullPath(args[2]) : null); return; }
if (args.Length is 2 or 3 && args[0] == "--recipe-upgrade-tests")
{ await Coquena.Tests.RecipeUpgradeTests.Run(Path.GetFullPath(args[1]), args.Length == 3 ? Path.GetFullPath(args[2]) : null); return; }
if (args.Length == 3 && args[0] == "--upgrade-crash-worker")
{ await Coquena.Tests.RecipeUpgradeTests.CrashWorker(args[1], Enum.Parse<Coquena.Projects.ScopeWriteStage>(args[2])); return; }
if (args.Length is 1 or 2 && args[0] == "--verification-tests")
{ await Coquena.Tests.ResourceVerificationTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length == 1 && args[0] == "--publication-tests")
{ await Coquena.Tests.PresetPublicationTests.Run(); return; }
if (args.Length == 3 && args[0] == "--publication-router")
{ await Coquena.Tests.PresetPublicationTests.RealRouter(Path.GetFullPath(args[1]), Path.GetFullPath(args[2])); return; }
if (args.Length is 1 or 2 && args[0] == "--scoped-service-tests")
{ await Coquena.Tests.ScopedServiceTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length is 1 or 2 && args[0] == "--service-recovery-tests")
{ await Coquena.Tests.ServiceRecoveryTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length == 3 && args[0] == "--combination-crash-worker")
{ await Coquena.Tests.CombinationTests.CrashWorker(args[1], Enum.Parse<Coquena.Projects.ScopeWriteStage>(args[2])); return; }

if (args.Length is 1 or 2 && args[0] == "--scoped-local-model-tests")
{ await Coquena.Tests.ScopedLocalModelTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

if (args.Length is 1 or 2 && args[0] == "--scoped-model-tests")
{ await Coquena.Tests.ScopedModelTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

if (args.Length > 1 && args[0] == "--m2-model-api")
{ Environment.ExitCode = ModelCli.Run(args[1..], Console.Out, Console.Error); return; }

if (args.Length is 1 or 2 && args[0] == "--model-engine-tests")
{
    var published = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
    await Coquena.Tests.ModelInstallerTests.Run(published);
    Coquena.Tests.ExternalModelTests.Run(published);
    await Coquena.Tests.LocalIntegrityTests.Run(published);
    Coquena.Tests.ExternalMatchingTests.Run(published);
    await Coquena.Tests.ModelUpdateTests.Run(published);
    await Coquena.Tests.ModelUpgradeTests.Run(published);
    Coquena.Tests.RemovalTests.Run(published);
    return;
}

if (args.Length is 1 or 2 && args[0] == "--scoped-backend-tests")
{ await Coquena.Tests.ScopedBackendTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

// Retained M2 engine regressions run through its API in the native test process.
// The published product exposes the scoped M3 backend contract instead.
if (args.Length > 1 && args[0] == "--m2-backend-api")
{ Environment.ExitCode = BackendCli.Run(args[1..], Console.Out, Console.Error); return; }

if (args.Length is 1 or 2 && args[0] == "--backend-engine-tests")
{
    var published = args.Length == 2 ? Path.GetFullPath(args[1]) : null;
    await Coquena.Tests.InstallerTests.Run(published);
    await Coquena.Tests.BackendPublicationTests.Run();
    await Coquena.Tests.ExternalBackendTests.Run(published);
    await Coquena.Tests.BackendUpdateTests.Run(published);
    await Coquena.Tests.BackendUpgradeTests.Run(published);
    await Coquena.Tests.BackendDirectoryTests.Run(published);
    return;
}

if (args.Length is 1 or 2 && args[0] == "--scope-transfer-tests")
{ await Coquena.Tests.ScopeTransferTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length == 3 && args[0] == "--scope-transfer-crash-worker")
{ await Coquena.Tests.ScopeTransferTests.CrashWorker(args[1], Enum.Parse<Coquena.Downloads.ScopeTransferStage>(args[2])); return; }

if (args.Length == 1 && args[0] == "--argument-tests")
{ Coquena.Tests.ArgumentTests.Run(); return; }
if (args.Length >= 1 && args[0] == "--argument-echo")
{
    Console.WriteLine(new System.Text.Json.Nodes.JsonArray(args.Skip(1).Select(x => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(x)).ToArray()).ToJsonString());
    return;
}

if (args.Length == 1 && args[0] == "--recipe-tests")
{ Coquena.Tests.RecipeTests.Run(); return; }

if (args.Length == 1 && args[0] == "--recipe-import-tests")
{ Coquena.Tests.RecipeImportTests.Run(); await Coquena.Tests.RecipeImportIntegrationTests.Run(); return; }

if (args.Length == 4 && args[0] == "--recipe-import-runtime")
{ await Coquena.Tests.RecipeImportRuntimeTests.Run(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]), Path.GetFullPath(args[3])); return; }

if (args.Length == 1 && args[0] == "--project-persistence-tests")
{ Coquena.Tests.ProjectPersistenceTests.Run(); return; }
if (args.Length == 4 && args[0] == "--project-crash-worker")
{ Coquena.Tests.ProjectPersistenceTests.Worker(args); return; }
if (args.Length == 4 && args[0] == "--project-writer-worker")
{ Coquena.Tests.ProjectPersistenceTests.WriterWorker(args); return; }

if (args.Length == 1 && args[0] == "--model-selection-tests")
{ await Coquena.Tests.ModelSourceTests.Run(); await Coquena.Tests.ResolutionTests.Run(); return; }

if (args.Length is 1 or 2 && args[0] == "--byte-size-tests")
{ Coquena.Tests.ByteSizeTests.Run(); Coquena.Tests.RetentionTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length is 1 or 2 && args[0] == "--help-tests")
{ Coquena.Tests.HelpTests.Run(null); if (args.Length == 2) Coquena.Tests.HelpTests.Run(Path.GetFullPath(args[1])); return; }

if (args.Length is 1 or 2 && args[0] == "--mtp-tests")
{ await Coquena.Tests.ResolutionTests.Run(); await Coquena.Tests.MtpResolutionTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

if (args.Length is 1 or 2 && args[0] == "--backend-publication-tests")
{ await Coquena.Tests.InstallerTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); await Coquena.Tests.BackendPublicationTests.Run(); return; }

if (args.Length == 1 && args[0] == "--contention-tests")
{ await Coquena.Tests.ContentionTests.Run(); return; }
if (args.Length == 3 && args[0] == "--contention-crash-worker")
{ await Coquena.Tests.ContentionTests.CrashWorker(args[1], Guid.Parse(args[2])); return; }
if (args.Length is 1 or 2 && args[0] == "--download-tests")
{ await Coquena.Tests.DownloadTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

if (args.Length == 1 && args[0] == "--runtime-child")
{
    Console.CancelKeyPress += (_, e) => e.Cancel = true;
    Thread.Sleep(Timeout.Infinite); return;
}

if (args.Length is 1 or 2 && args[0] == "--removal-tests")
{ Coquena.Tests.RemovalTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }
if (args.Length is 1 or 2 && args[0] == "--server-removal-tests")
{ Coquena.Tests.ServerRemovalTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

if (args.Contains("--models-preset")) { Coquena.Tests.ServerRuntimeTests.Fixture(args); return; }
if (args.Length == 5 && args[0] == "--runtime-console-signal")
{ Environment.ExitCode = Coquena.Tests.ServerRuntimeTests.ConsoleSignal(args); return; }
if (args.Length == 2 && args[0] == "--internal-server-signal")
{ Environment.ExitCode = Coquena.Servers.ServerRuntime.SignalWorker(Coquena.Storage.Home.Resolve(), Guid.Parse(args[1])); return; }
if (args.Length is 1 or 2 && args[0] == "--runtime-tests")
{ Coquena.Tests.ServerRuntimeTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null); return; }

if (args.Length is 1 or 2 && args[0] == "--server-tests")
{
    Coquena.Tests.ServerTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}

if (args.Length == 1 && args[0] == "--version") { Console.WriteLine($"version: {Environment.GetEnvironmentVariable("COQUENA_FIXTURE_BUILD") ?? "1"} (abcdef)"); Environment.Exit(int.TryParse(Environment.GetEnvironmentVariable("COQUENA_FIXTURE_EXIT"), out var fixtureExit) ? fixtureExit : 0); }
if (args.Length is 1 or 2 && args[0] == "--local-integrity-tests")
{
    await Coquena.Tests.LocalIntegrityTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--external-model-tests")
{
    Coquena.Tests.ExternalModelTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--external-matching-tests")
{
    Coquena.Tests.ExternalMatchingTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--model-update-tests")
{
    await Coquena.Tests.ModelUpdateTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--model-upgrade-tests")
{
    await Coquena.Tests.ModelUpgradeTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--backend-upgrade-tests")
{
    await Coquena.Tests.BackendUpgradeTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--backend-update-tests")
{
    await Coquena.Tests.BackendUpdateTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 3 or 5 && args[0] == "--router-evidence")
{
    await Coquena.Tests.RouterEvidenceTests.Run(args[1], args[2], args.Length == 5 ? args[3] : null, args.Length == 5 ? args[4] : null);
    return;
}
if (args.Length == 2 && args[0] == "--configuration-backend-smoke")
{
    await Coquena.Tests.ConfigurationTests.BackendSmoke(args[1]);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--configuration-tests")
{
    Coquena.Tests.ConfigurationTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--parameter-tests")
{
    Coquena.Tests.ParameterTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--backend-directory-tests")
{
    await Coquena.Tests.BackendDirectoryTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 1 or 2 && args[0] == "--model-directory-tests")
{
    await Coquena.Tests.ModelDirectoryTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}
if (args.Length is 2 or 3 && args[0] == "--hf-resolve")
{
    await Coquena.Tests.ResolutionTests.Live(args[1], args.Length == 3 ? args[2] : null);
    return;
}

if (args.Length == 2 && args[0] == "--hf-store")
{
    await Coquena.Tests.ModelSourceTests.Live(args[1]);
    return;
}

if (args.Length is 1 or 2 && args[0] == "--model-install-tests")
{
    await Coquena.Tests.ModelInstallerTests.Run(args.Length == 2 ? Path.GetFullPath(args[1]) : null);
    return;
}

if (args.Length == 3 && args[0] == "--download-worker")
{
    Coquena.Tests.DownloadTests.Worker(args[1], Guid.Parse(args[2]));
    return;
}

if (args.Length == 2 && args[0] == "--storage-worker")
{
    Coquena.Tests.StorageTests.Worker(args[1]);
    return;
}

// Default run: named suites, optionally filtered, each one timed.
//   Coquena.Tests [--only a,b] [--list] [--parallel N] [ruta-binario-nativo]
// Several suites run in parallel processes (8 by default; --parallel 1 runs inline).
string[]? only = null;
var list = false;
var parallel = 8;
var rest = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--only" && i + 1 < args.Length) only = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    else if (args[i] == "--list") list = true;
    else if (args[i] == "--parallel" && i + 1 < args.Length) parallel = Math.Max(1, int.Parse(args[++i]));
    else rest.Add(args[i]);
}
var executable = rest.Count == 1 ? Path.GetFullPath(rest[0]) : null;
if (rest.Count > 1 || (executable is not null && !File.Exists(executable)))
    throw new ArgumentException("Uso: Coquena.Tests [--only suite1,suite2] [--list] [--parallel N] [ruta-binario-nativo]");

var suites = new List<(string Name, Func<Task> Run)>
{
    ("Cli", () => CliCases(executable)),
    ("Contract", Sync(Coquena.Tests.ContractTests.Run)),
    ("Help", Sync(() => { Coquena.Tests.HelpTests.Run(null); if (executable is not null) Coquena.Tests.HelpTests.Run(executable); })),
    ("Removal", Sync(() => Coquena.Tests.RemovalTests.Run(executable))),
    ("Configuration", Sync(() => Coquena.Tests.ConfigurationTests.Run(executable))),
    ("Parameter", Sync(() => Coquena.Tests.ParameterTests.Run(executable))),
    ("ByteSize", Sync(Coquena.Tests.ByteSizeTests.Run)),
    ("VersionNotice", Coquena.Tests.VersionNoticeTests.Run),
    ("Retention", Sync(() => Coquena.Tests.RetentionTests.Run(executable))),
    ("Server", Sync(() => Coquena.Tests.ServerTests.Run(executable))),
    ("ServerRemoval", Sync(() => Coquena.Tests.ServerRemovalTests.Run(executable))),
    ("ServerRuntime", Sync(() => Coquena.Tests.ServerRuntimeTests.Run(executable))),
    ("Storage", Sync(Coquena.Tests.StorageTests.Run)),
    ("ProjectPersistence", Sync(Coquena.Tests.ProjectPersistenceTests.Run)),
    ("Recipe", Sync(Coquena.Tests.RecipeTests.Run)),
    ("RecipeImport", Sync(Coquena.Tests.RecipeImportTests.Run)),
    ("RecipeImportIntegration", Coquena.Tests.RecipeImportIntegrationTests.Run),
    ("ScopedBackend", () => Coquena.Tests.ScopedBackendTests.Run(executable)),
    ("ScopedModel", () => Coquena.Tests.ScopedModelTests.Run(executable)),
    ("ScopedLocalModel", () => Coquena.Tests.ScopedLocalModelTests.Run(executable)),
    ("Template", Coquena.Tests.TemplateTests.Run),
    ("RecipeUpgrade", () => Coquena.Tests.RecipeUpgradeTests.RunSuite(executable)),
    ("BulkUpdate", () => Coquena.Tests.BulkUpdateTests.RunSuite()),
    ("Combination", Coquena.Tests.CombinationTests.Run),
    ("PresetPublication", Coquena.Tests.PresetPublicationTests.Run),
    ("Backend", () => Coquena.Tests.BackendTests.Run(executable)),
    ("Download", () => Coquena.Tests.DownloadTests.Run(executable)),
    ("ScopeTransfer", () => Coquena.Tests.ScopeTransferTests.Run(executable)),
    ("Contention", Coquena.Tests.ContentionTests.Run),
    ("Installer", () => Coquena.Tests.InstallerTests.Run(executable)),
    ("BackendPublication", Coquena.Tests.BackendPublicationTests.Run),
    ("ExternalBackend", () => Coquena.Tests.ExternalBackendTests.Run(executable)),
    ("BackendUpdate", () => Coquena.Tests.BackendUpdateTests.Run(executable)),
    ("BackendUpgrade", () => Coquena.Tests.BackendUpgradeTests.Run(executable)),
    ("BackendDirectory", () => Coquena.Tests.BackendDirectoryTests.Run(executable)),
    ("Resolution", Coquena.Tests.ResolutionTests.Run),
    ("MtpResolution", () => Coquena.Tests.MtpResolutionTests.Run(executable)),
    ("ModelSource", Coquena.Tests.ModelSourceTests.Run),
    ("Gguf", Coquena.Tests.GgufTests.Run),
    ("ModelInstaller", () => Coquena.Tests.ModelInstallerTests.Run(executable)),
    ("ModelDirectory", () => Coquena.Tests.ModelDirectoryTests.Run(executable)),
    ("ExternalModel", Sync(() => Coquena.Tests.ExternalModelTests.Run(executable))),
    ("LocalIntegrity", () => Coquena.Tests.LocalIntegrityTests.Run(executable)),
    ("ResourceVerification", () => Coquena.Tests.ResourceVerificationTests.Run(executable)),
    ("ExternalMatching", Sync(() => Coquena.Tests.ExternalMatchingTests.Run(executable))),
    ("ModelUpdate", () => Coquena.Tests.ModelUpdateTests.Run(executable)),
    ("ModelUpgrade", () => Coquena.Tests.ModelUpgradeTests.Run(executable)),
};
if (list) { foreach (var suite in suites) Console.WriteLine(suite.Name); return; }
if (only is not null)
{
    var unknown = only.Where(name => !suites.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
    if (unknown.Length != 0) throw new ArgumentException("Suites desconocidas: " + string.Join(", ", unknown) + ". Usar --list.");
}
var timings = new List<(string Name, TimeSpan Elapsed)>();
var total = Stopwatch.StartNew();
var selected = suites.Where(s => only is null || only.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).ToList();
if (parallel > 1 && selected.Count > 1)
{
    // Each suite runs in its own process; output is replayed per suite, in order of completion.
    var failed = new List<string>();
    var gate = new SemaphoreSlim(parallel);
    var outputLock = new object();
    await Task.WhenAll(selected.Select(async suite =>
    {
        await gate.WaitAsync();
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Coquena.Tests.dll"));
            start.ArgumentList.Add("--only"); start.ArgumentList.Add(suite.Name);
            if (executable is not null) start.ArgumentList.Add(executable);
            var watch = Stopwatch.StartNew();
            using var child = Process.Start(start)!;
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            await child.WaitForExitAsync();
            lock (outputLock)
            {
                timings.Add((suite.Name, watch.Elapsed));
                if (child.ExitCode != 0)
                {
                    failed.Add(suite.Name);
                    Console.WriteLine($"FALLÓ {suite.Name} (código {child.ExitCode})");
                    Console.Write(stdout.Result); Console.Error.Write(stderr.Result);
                }
            }
        }
        finally { gate.Release(); }
    }));
    if (failed.Count != 0) Environment.ExitCode = 1;
}
else foreach (var (name, run) in selected)
{
    var watch = Stopwatch.StartNew();
    await run();
    timings.Add((name, watch.Elapsed));
}
Console.WriteLine();
var overlapped = parallel > 1 && selected.Count > 1;
Console.WriteLine(overlapped ? $"Tiempo por suite (hasta {parallel} en paralelo; los tiempos se superponen):" : "Tiempo por suite:");
foreach (var (name, elapsed) in timings.OrderByDescending(t => t.Elapsed))
    Console.WriteLine($"  {elapsed.TotalSeconds,7:F1} s  {name}");
Console.WriteLine($"  {total.Elapsed.TotalSeconds,7:F1} s  tiempo real ({timings.Count} suites" +
    (overlapped ? $"; suma de suites {timings.Sum(t => t.Elapsed.TotalSeconds):F1} s)" : ")"));

static Func<Task> Sync(Action run) => () => { run(); return Task.CompletedTask; };

static async Task CliCases(string? executable)
{
string[][] cases = [[], ["--help"], ["-h"], ["help"], ["invalid"],
    ["backend", "invalid"], ["--json"], ["--help", "extra"], ["invalid", "--help"],
    ["system"], ["system", "extra"], ["system", "probe", "extra"],
    ["system", "probe", "--json"], ["system", "probe", "--help"]];

foreach (var input in cases)
{
    var expected = input.Length == 0 ||
        (input.Length == 1 && input[0] is "--help" or "-h" or "help") ? 0 : 2;
    using var output = new StringWriter();
    using var error = new StringWriter();
    Verify(Cli.Run(input, output, error), output.ToString(), error.ToString());

    if (executable is not null)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in input) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new Exception("No inició el binario.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10_000))
        {
            process.Kill(entireProcessTree: true);
            throw new Exception("El binario excedió 10 segundos.");
        }
        Verify(process.ExitCode, await stdout, await stderr);
    }

    void Verify(int code, string stdout, string stderr)
    {
        if (code != expected || (expected == 0
            ? stdout.Replace("\r\n", "\n").TrimEnd() != Messages.Help.ToString().TrimEnd() || stderr.Length != 0
            : stdout.Length != 0 || !stderr.Contains("Error:") || !stderr.Contains("coquena --help")))
            throw new Exception($"Falló [{string.Join(", ", input)}]: code={code}, out={stdout}, err={stderr}");
    }
}

Console.WriteLine($"OK: {cases.Length} casos administrados" +
    (executable is null ? "." : $" y {cases.Length} casos del ejecutable publicado."));
}
