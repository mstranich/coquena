using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Coquena;
using Coquena.Configuration;
using Coquena.Contracts;
using Coquena.Servers;
using Coquena.Storage;

namespace Coquena.Tests;

internal static class ServerRuntimeTests
{
    internal static void Fixture(string[] args)
    {
        var directory = AppContext.BaseDirectory;
        var behavior = File.Exists(Path.Combine(directory, "behavior.txt")) ? File.ReadAllText(Path.Combine(directory, "behavior.txt")) : "normal";
        if (behavior == "crash") { Console.Error.WriteLine("fixture crashed"); Environment.Exit(7); }
        var host = args[Array.IndexOf(args, "--host") + 1];
        var port = int.Parse(args[Array.IndexOf(args, "--port") + 1]);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
        socket.Bind(new IPEndPoint(IPAddress.Parse(host), port)); socket.Listen(2);
        var stop = 0;
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true; Console.Error.WriteLine("fixture received Ctrl+C");
            if (behavior != "hang") Interlocked.Exchange(ref stop, 1);
        };
        if (behavior == "hang")
        {
            using var child = Process.Start(new ProcessStartInfo(Path.Combine(directory, TestPaths.AppHost))
            { UseShellExecute = false, ArgumentList = { "--runtime-child" } })!;
            File.WriteAllText(Path.Combine(directory, "child.pid"), child.Id.ToString());
        }
        Console.WriteLine("fixture stdout ready"); Console.Error.WriteLine("fixture stderr ready");
        Console.WriteLine("arguments: " + string.Join('|', args));
        while (Volatile.Read(ref stop) == 0) Thread.Sleep(20);
        Console.WriteLine("fixture graceful exit");
    }

    internal static int ConsoleSignal(string[] args)
    {
        var instance = new InstanceDocument(1, Guid.Parse(args[4]), Guid.NewGuid(), Guid.NewGuid(), "test", int.Parse(args[1]),
            "foreground", "127.0.0.1", 1, true, [], [], "unused", "unused", long.Parse(args[2]), args[3]);
        return WindowsServerProcess.Signal(instance);
    }

    public static void Run(string? executable = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "coquena-runtime-" + Guid.NewGuid());
        var home = new Home(root); var store = new LocalStore(home); var json = ContractJsonContext.Default;
        var manager = new ServerManager(home); var runtime = new ServerRuntime(home); var checks = 0;
        var backendId = Guid.NewGuid(); var backendSlot = $"{backendId:D}/{Guid.NewGuid():D}";
        var backendDirectory = home.PathFor("custom-backends/" + backendSlot);
        var fixtureExecutable = Path.Combine(AppContext.BaseDirectory, TestPaths.AppHost);
        // This suite exercises the retained M2 engine through the test apphost.
        // Scoped M3 CLI behavior is covered separately against the product.
        var product = fixtureExecutable;
        var live = new List<InstanceDocument>();
        try
        {
            home.Ensure(); Directory.CreateDirectory(backendDirectory);
            // A managed apphost needs its adjacent assemblies/config. A native fixture
            // requires only its executable. No external backend or model is downloaded.
            foreach (var source in Directory.GetFiles(AppContext.BaseDirectory))
                if (Path.GetExtension(source) is ".dll" or ".json" || Path.GetFileName(source) == TestPaths.AppHost)
                    File.Copy(source, Path.Combine(backendDirectory, Path.GetFileName(source)), true);
            var backend = new BackendRecord(backendId, "b11482", "fixture", "ggml", "ggml-org/llama.cpp", "cpu", "cpu", Coquena.Backends.HardwareProbe.HostPlatform, backendSlot + "/" + TestPaths.AppHost, true, InstallationDirectory: "custom-backends");
            store.Update(DocumentKind.Backends, json.BackendsDocument, ContractValidation.Backends, _ => new(1, [backend]));
            manager.EnsureInitial(); new Coquena.Backends.BackendInstaller(home).Use("cpu:latest");
            manager.Set(null, "port", FreePort().ToString());
            var model = new ModelRecord(Guid.NewGuid(), "fixture/model:Q4", new("fixture/model", "main", new string('a', 40), [new("single.gguf", null)]),
                [new("single.gguf", "models/fixture/model/single.gguf", 0)], []);
            Directory.CreateDirectory(Path.GetDirectoryName(home.PathFor(model.Files[0].LocalPath))!);
            File.WriteAllBytes(home.PathFor(model.Files[0].LocalPath), ConfigurationTests.Fixture(null));
            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [model]));
            new ConfigurationManager(home).Create("fixture/model:Q4", "chat"); manager.Presets(null, ["chat"], true);
            using var output = new StringWriter();
            var companion = model with { Id = Guid.NewGuid(), Name = "fixture/companion#mmproj:BF16", CompanionType = "mmproj",
                Selection = model.Selection! with { Repository = "fixture/companion" },
                Files = [model.Files[0] with { LocalPath = "models/fixture/companion/single.gguf" }] };
            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [model, companion]));
            new ConfigurationManager(home).Bind("chat", "mmproj", companion.Name);
            try { runtime.Start(null, true, output); throw new Exception("Expected unavailable companion blocker"); }
            catch (ConfigurationException) { checks++; }
            Check(runtime.Recover("default") is null, "missing bound companion cannot publish an instance");
            Directory.CreateDirectory(Path.GetDirectoryName(home.PathFor(companion.Files[0].LocalPath))!);
            File.WriteAllBytes(home.PathFor(companion.Files[0].LocalPath), ConfigurationTests.Fixture(null));

            var externalInstaller = new Coquena.Backends.BackendInstaller(home,
                probe: (_, _) => Task.FromResult("version: 11482 (abcdef)"));
            var external = externalInstaller.RegisterAsync(Path.Combine(backendDirectory, TestPaths.AppHost), "runtime-external", "cpu").GetAwaiter().GetResult();
            manager.Use(null, "runtime-external");
            var externalInstance = runtime.Start(null, true, output).Instance; live.Add(externalInstance);
            Check(externalInstance.ResourceIds.Contains(companion.Id) && File.ReadAllText(home.PathFor(externalInstance.IniPath)).Contains("mmproj = " + home.PathFor(companion.Files[0].LocalPath)), "native start persists companion identity and generated path");
            var companionWithPlan = companion with { Update = new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "update-available", "fixture",
                "update-available", new(companion.Selection!, companion.Selection! with { Commit = new string('b', 40) }, companion.Name,
                    [new("single.gguf", null, "download")], false)) };
            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [model, companionWithPlan]));
            try { new Coquena.Models.ModelInstaller(home).CreateUpgrade(companionWithPlan); throw new Exception("Expected live companion blocker"); }
            catch (Coquena.Downloads.DownloadException e)
            { Check(e.Code == "model-in-use" && e.Message.Contains(externalInstance.InstanceId.ToString("D")), "bound companion upgrade blocked by live resource ID"); }
            // Later fixture catalog replacements deliberately exercise retained broken IDs.
            new ConfigurationManager(home).Set("chat", "mmproj", null);
            Wait(() => Log(externalInstance).Contains("ready"));
            CheckBackend(externalInstance, external.Id, external.ServerPath!, "external start uses registered executable and ID");
            var externalRestart = runtime.Restart(null, output); live.Add(externalRestart);
            Wait(() => Log(externalRestart).Contains("ready"));
            Check(externalRestart.BackendId == external.Id && externalRestart.InstanceId != externalInstance.InstanceId, "external restart preserves backend identity");
            runtime.StopServer(null, output);
            manager.Use(null, "default");

            var start = runtime.Start(null, true, output); var first = start.Instance; live.Add(first);
            Wait(() => Log(first).Contains("ready"));
            Check(start.Started && first.Mode == "detached" && first.ProcessCreated > 0 && File.Exists(home.PathFor(first.IniPath)), "published identity and INI");
            var removalBefore = File.ReadAllText(home.PathFor("catalogs/servers.json"));
            var activeRemoval = Cli(["server", "default", "remove"]);
            Check(activeRemoval.Code == 1 && activeRemoval.Error.Contains(first.InstanceId.ToString("D")) &&
                File.ReadAllText(home.PathFor("catalogs/servers.json")) == removalBefore && ProcessAlive(first.Pid), "server remove blocks active execution without stopping it");
            Check(Log(first).Contains("stderr ready") && Log(first).Contains("--metrics"), "stdout/stderr and static flags");
            Check(first.Port == manager.View(null).Effective["port"].GetInt32() && Log(first).Contains("--port|" + first.Port), "start emits persisted explicit port");
            Check(runtime.Recover("default")?.InstanceId == first.InstanceId, "fresh manager recovers detached");
            var modelTarget = model.Selection! with { Commit = new string('b', 40) };
            var modelWithPlan = model with { Update = new(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "update-available", "fixture",
                "update-available", new(model.Selection!, modelTarget, model.Name, [new("single.gguf", null, "download")], false)) };
            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [modelWithPlan]));
            try { new Coquena.Models.ModelInstaller(home).CreateUpgrade(modelWithPlan); throw new Exception("Expected live model blocker"); }
            catch (Coquena.Downloads.DownloadException e)
            { Check(e.Code == "model-in-use" && e.Message.Contains(first.InstanceId.ToString("D")), "model upgrade blocks verified live instance before download"); }
            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [model]));
            // Advancing latest through the real upgrade path preserves a verified
            // active instance and protects its old build even with retention one.
            var upgradeCatalog = store.Read(DocumentKind.Backends, json.BackendsDocument, ContractValidation.Backends)!;
            var upgradeConfig = store.Read(DocumentKind.Config, json.ConfigDocument, ContractValidation.Config)!;
            var upgradeId = Guid.NewGuid(); var upgradeSlot = Guid.NewGuid();
            var upgradeDirectory = home.PathFor($"backends/{upgradeId:D}/{upgradeSlot:D}"); Directory.CreateDirectory(upgradeDirectory);
            File.WriteAllText(Path.Combine(upgradeDirectory, ".coquena-owner"), upgradeSlot.ToString("D"));
            File.WriteAllText(Path.Combine(upgradeDirectory, "llama-server.exe"), "version: 11483 (abcdef)");
            var upgradeTarget = new BackendRecord(upgradeId, "b11483", "version: 11483 (abcdef)", "ggml", "ggml-org/llama.cpp", "cpu", "cpu", Coquena.Backends.HardwareProbe.HostPlatform,
                $"backends/{upgradeId:D}/{upgradeSlot:D}/llama-server.exe", Pinned: true);
            store.Update(DocumentKind.Backends, json.BackendsDocument, ContractValidation.Backends, _ => new(1, [backend, upgradeTarget]));
            new ConfigurationManager(home).SetBackendRetention(1);
            store.Update(DocumentKind.BackendUpdates, json.BackendUpdatesDocument, ContractValidation.BackendUpdates, _ => new(1,
                [new("ggml", "cpu", Coquena.Backends.HardwareProbe.HostPlatform, backend.Id, backend.Build, DateTimeOffset.UtcNow, "available", "fixture",
                    new("b11483", [new("llama-b11483-bin-win-cpu-x64.zip", 123)], "unknown", "fixture"))]));
            var upgradeConsumer = new Coquena.Backends.BackendInstaller(home, probe: (path, token) => File.ReadAllTextAsync(path, token));
            var upgradeResult = new Coquena.Backends.BackendUpgrader(home, consumer: upgradeConsumer).UpgradeAsync("cpu:latest",
                (_, _) => throw new Exception("Reuse must not transfer")).GetAwaiter().GetResult();
            var upgradeInstance = runtime.Recover("default");
            Check(upgradeResult.Single().State == "reused" && upgradeInstance?.InstanceId == first.InstanceId &&
                upgradeInstance.BackendId == first.BackendId && upgradeInstance.Build == first.Build && ProcessAlive(first.Pid) &&
                Directory.Exists(backendDirectory), "upgrade keeps live instance and its old build beyond retention limit");
            Check(new Coquena.Backends.BackendInstaller(home).List().Single(b => b.TracksLatest).Id == upgradeTarget.Id,
                "upgrade advances future starts while active instance retains its backend");
            store.Update(DocumentKind.Instance, json.InstanceDocument, ContractValidation.Instance,
                _ => first with { ProcessCreated = null }, server: "default");
            var uncertainRemoval = Cli(["server", "default", "remove"]);
            Check(uncertainRemoval.Code == 1 && uncertainRemoval.Error.Contains(Messages.ServerUncertainInstanceIdentityDNoActionOn.Format(first.InstanceId)) && File.ReadAllText(home.PathFor("catalogs/servers.json")) == removalBefore,
                "server remove protects uncertain instance identity");
            Check(Directory.Exists(backendDirectory) && new Coquena.Backends.BackendInstaller(home).List().Any(b => b.Id == backend.Id),
                "uncertain process identity also protects old build");
            store.Update(DocumentKind.Instance, json.InstanceDocument, ContractValidation.Instance, _ => first, server: "default");
            store.Update(DocumentKind.Backends, json.BackendsDocument, ContractValidation.Backends, _ => upgradeCatalog);
            store.Update(DocumentKind.Config, json.ConfigDocument, ContractValidation.Config, _ => upgradeConfig);
            var directoryState = File.ReadAllText(home.PathFor("catalogs/backends.json"));
            Reject(() => new BackendDirectoryManager(home).Change("relocated-backends", output, () => Messages.YesAnswer.ToString(), () => true), "live server blocks directory transfer");
            Check(ProcessAlive(first.Pid) && File.ReadAllText(home.PathFor("catalogs/backends.json")) == directoryState &&
                Directory.Exists(backendDirectory), "blocked live transfer preserves process and installation");
            ObservabilityTests.Run(home, runtime, first);
            var followId = Guid.NewGuid(); var followCapture = Path.Combine(root, "follow.txt");
            using (var follower = WindowsServerProcess.Create(product, ["--language", Localization.Current, "--m2-server-api", "server", "logs", "-f"], followCapture, followId, root))
            {
                follower.Activate();
                try
                {
                    Wait(() => ReadText(followCapture).Contains("ready"));
                    Send(follower, followId); Wait(() => !ProcessAlive(follower.Pid));
                    Check(runtime.Recover("default")?.InstanceId == first.InstanceId && !Log(first).Contains("received Ctrl+C"), "real Ctrl+C ends logs follower only");
                }
                finally { if (ProcessAlive(follower.Pid)) { using var process = Process.GetProcessById(follower.Pid); process.Kill(true); process.WaitForExit(); } }
            }
            var duplicates = new List<ServerStartResult>();
            Parallel.For(0, 4, _ =>
            {
                try { var result = new ServerRuntime(home).Start(null, true, TextWriter.Null); lock (duplicates) duplicates.Add(result); }
                catch (ConfigurationException) { }
            });
            Check(duplicates.All(s => !s.Started && s.Instance.InstanceId == first.InstanceId), "concurrent start never duplicates");
            Check(Cli(["server", "start", "-d"]).Code == 0 && Read()?.InstanceId == first.InstanceId, "second CLI start preserves instance");
            var other = manager.Create("other", FreePort()); manager.Presets("other", ["chat"], true);
            var second = runtime.Start("other", true, output).Instance; live.Add(second); Wait(() => Log(second).Contains("ready"));
            manager.Default("other");
            Check(Cli(["server", "default", "stop"]).Code == 0, "explicit default name stops named server despite another designation");
            Check(Read() is null && !File.Exists(home.PathFor(first.IniPath)) && Log(first).Contains("graceful exit"), "graceful stop cleans active state and preserves log");
            Check(Cli(["server", Messages.DefaultValue.ToString(), "logs"]).Out.Contains("graceful exit"), "logs available after stop using last reference despite another default");
            const string unicode = "recent UTF8 á 漢字 😀 fin";
            File.AppendAllText(home.PathFor(first.LogPath), new string('x', 70000) + "\n" + unicode + "\n", new UTF8Encoding(false));
            var logBytes = File.ReadAllBytes(home.PathFor(first.LogPath));
            Check(logBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(unicode)) >= 0, "log contains original UTF8 bytes");
            var recent = Cli(["server", "default", "logs"]);
            Console.WriteLine($"UTF8 log tail={Convert.ToHexString(logBytes.AsSpan(Math.Max(0, logBytes.Length - 40)))}, stdout={Convert.ToHexString(recent.OutBytes)}, captured={recent.Out}");
            Check(recent.OutBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(unicode)) >= 0, "CLI emits original UTF8 bytes");
            Check(recent.Code == 0 && recent.Out.Contains(unicode) && recent.OutBytes.Length <= 65536 && recent.Out.Length < 66000, $"recent logs bounded and UTF8 intact: code={recent.Code}, out={recent.Out}, error={recent.Error}");
            var diagnostic = Cli(["server", unicode, "show"]);
            Check(diagnostic.Code != 0 && diagnostic.Error.Contains(unicode) &&
                diagnostic.ErrorBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(unicode)) >= 0, "UTF8 stderr preserves non-ASCII diagnostic and failure exit code");
            var logJson = ContractJsonContext.Default.LastLogDocument;
            store.Update(DocumentKind.LastLog, logJson, _ => { }, old => old! with { ServerId = Guid.NewGuid() }, server: "default");
            Check(Cli(["server", "default", "logs"]).Code == 1, "last log does not reconnect another server ID");
            store.Update(DocumentKind.LastLog, logJson, _ => { }, old => old! with { ServerId = first.ServerId }, server: "default");
            Check(runtime.Recover("other")?.InstanceId == second.InstanceId, "stop does not affect another server");
            var byId = runtime.Start("default", true, output).Instance; live.Add(byId); Wait(() => Log(byId).Contains("ready"));
            Check(Cli(["server", "stop"]).Code == 0 && runtime.Recover("other") is null && runtime.Recover("default")?.InstanceId == byId.InstanceId,
                "omitted name stops designated default only");
            store.Update(DocumentKind.Config, json.ConfigDocument, ContractValidation.Config, old => old! with { DefaultServerId = null });
            Check(Cli(["server", "stop"]).Code == 1 && manager.Default() is null, "absent designation errors without choosing or recreating a default");
            Check(Cli(["server", "stop", "--id", byId.InstanceId.ToString("D")]).Code == 0 && Read() is null, "explicit ID stops exact instance without default designation");
            manager.Default("default");
            var byName = runtime.Start("other", true, output).Instance; live.Add(byName); Wait(() => Log(byName).Contains("ready"));
            Check(Cli(["server", "other", "stop"]).Code == 0 && runtime.Recover("other") is null, "named stop resolves its sole instance");
            var alreadyStopped = Cli(["server", "other", "stop"]);
            Check(alreadyStopped.Code == 0 && alreadyStopped.Out.Contains(Messages.NoActiveInstance), "named stop is idempotent for stopped server");
            Check(Cli(["server", "missing", "stop"]).Code == 1, "missing named server is diagnosed");

            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [modelWithPlan]));
            Coquena.Contracts.OperationDocument? reservedUpgrade = null;
            ServerStartResult? racedStart = null;
            using (var race = new Barrier(2))
            {
                Parallel.Invoke(
                    () => { race.SignalAndWait(); try { racedStart = new ServerRuntime(home).Start("default", true, TextWriter.Null); } catch (ConfigurationException) { } },
                    () => { race.SignalAndWait(); try { reservedUpgrade = new Coquena.Models.ModelInstaller(home).CreateUpgrade(modelWithPlan); } catch (Coquena.Downloads.DownloadException e) when (e.Code == "model-in-use") { } });
            }
            Check((reservedUpgrade is null) != (racedStart is null), "start/upgrade race has exactly one winner under common lease");
            if (racedStart is not null)
            {
                live.Add(racedStart.Instance); Wait(() => Log(racedStart.Instance).Contains("ready"));
                runtime.Stop(racedStart.Instance.InstanceId, output);
            }
            if (reservedUpgrade is not null)
            {
                var upgradeInstaller = new Coquena.Models.ModelInstaller(home);
                upgradeInstaller.Downloads.ControlAsync(reservedUpgrade.Id, true, beforeCancel: upgradeInstaller.CancelAsync).GetAwaiter().GetResult();
            }
            store.Update(DocumentKind.Models, json.ModelsDocument, ContractValidation.Models, _ => new(1, [model]));

            var consoleId = Guid.NewGuid(); var consoleLog = Path.Combine(root, "detached-console.txt");
            int consolePid;
            using (var console = WindowsServerProcess.Create(product, ["--language", Localization.Current, "--m2-server-api", "server", "start", "-d"], consoleLog, consoleId, root))
            {
                consolePid = console.Pid; console.Activate(); Wait(() => !ProcessAlive(consolePid));
            }

            var afterConsole = Read()!; live.Add(afterConsole); Wait(() => Log(afterConsole).Contains("ready"));
            Check(!ProcessAlive(consolePid) && runtime.Recover("default")?.InstanceId == afterConsole.InstanceId, "detached survives owning console closing");
            runtime.Stop(afterConsole.InstanceId, output);

            var concurrentCli = new (int Code, string Out, string Error)[4];
            Parallel.For(0, concurrentCli.Length, i =>
            {
                var result = Cli(["server", "start", "-d"]);
                concurrentCli[i] = (result.Code, result.Out, result.Error);
            });
            var concurrentInstance = Read()!; live.Add(concurrentInstance); Wait(() => Log(concurrentInstance).Contains("ready"));
            Check(concurrentCli.Count(result => result.Code == 0 && result.Out.StartsWith(Messages.LiveInstance.Format(""))) == 1,
                "concurrent CLI invocations publish one execution");
            Check(concurrentCli.All(result => result.Code is 0 or 1) && runtime.Recover("default")?.InstanceId == concurrentInstance.InstanceId,
                "concurrent losers report active/busy without another process");
            runtime.Stop(concurrentInstance.InstanceId, output);

            var failing = new ServerRuntime(home, new LocalStore(home, stage =>
            { if (stage == WriteStage.BeforeReplace) throw new IOException("injected instance publication failure"); }));
            try { failing.Start(null, true, output); throw new Exception("expected failed publication"); }
            catch (IOException) { Check(Read() is null && !Directory.GetFiles(home.PathFor("run/default"), "*.ini").Any(), "failed publication removes INI and suspended process never runs"); }

            var afterPublish = new ServerRuntime(home, new LocalStore(home, stage =>
            { if (stage == WriteStage.AfterReplace) throw new IOException("injected after durable publication"); }));
            try { afterPublish.Start(null, true, output); throw new Exception("expected incomplete audit"); }
            catch (StorageException e)
            {
                var abandoned = Read()!; live.Add(abandoned);
                Check(e.Published && abandoned.ProcessCreated > 0, "published failure retains recoverable identity");
                Wait(() => !ProcessAlive(abandoned.Pid));
                Check(runtime.Recover("default") is null && !File.Exists(home.PathFor(abandoned.IniPath)), "staging job kills suspended child and recovery cleans published record");
            }

            using (var occupied = new TcpListener(IPAddress.Loopback, 0))
            {
                occupied.Start(); var port = ((IPEndPoint)occupied.LocalEndpoint).Port;
                manager.Set(null, "port", port.ToString());
                Reject(() => runtime.Start(null, true, output), "occupied port");
                Check(Read() is null && manager.View(null).Effective["port"].GetInt32() == port, "no port reassignment or instance");
            }
            manager.Set(null, "port", FreePort().ToString()); manager.Set(null, "metrics", "false");
            var cli = Cli(["server", "start", "-d"]); Check(cli.Code == 0, "detached CLI returns prompt");
            var detached = Read()!; live.Add(detached); Wait(() => Log(detached).Contains("ready"));
            Check(runtime.Recover("default")?.InstanceId == detached.InstanceId && !Log(detached).Contains("--metrics"), "child survives CLI exit and disabled metrics");
            var ps = Cli(["server", "ps"]);
            Check(ps.Code == 0 && ps.Out.Contains(detached.InstanceId.ToString()) && ps.Out.Contains(Messages.ServerMetricsDisabled.ToString()), "CLI ps displays verified instance with disabled metrics");
            var newer = backend with { Id = Guid.NewGuid(), Build = "b11483" };
            store.Update(DocumentKind.Backends, json.BackendsDocument, ContractValidation.Backends, _ => new(1, [backend with { TracksLatest = false }, newer]));
            manager.Set(null, "models-autoload", "false");
            var restarted = runtime.Restart(null, output); live.Add(restarted); Wait(() => Log(restarted).Contains("ready"));
            Check(restarted.InstanceId != detached.InstanceId && restarted.BackendId == newer.Id && restarted.Mode == "detached", "restart resolves current installed latest");
            Check(Log(restarted).Contains("--no-models-autoload") && Read()?.InstanceId == restarted.InstanceId, "restart applies saved settings");
            Check(restarted.Port == detached.Port && restarted.Port == manager.View(null).Effective["port"].GetInt32() && Log(restarted).Contains("--port|" + restarted.Port), "restart preserves and emits persisted port");
            Check(!File.Exists(home.PathFor(detached.IniPath)) && File.Exists(home.PathFor(detached.LogPath)), "restart preserves previous log");

            store.Update(DocumentKind.Instance, json.InstanceDocument, ContractValidation.Instance, _ => restarted with { ExecutablePath = Path.Combine(root, "unrelated.exe") }, server: "default");
            Reject(() => runtime.Start(null, true, output), "uncertain identity blocks start");
            Reject(() => runtime.Stop(restarted.InstanceId, output), "uncertain identity blocks stop");
            Reject(() => runtime.StopServer("default", output), "uncertain identity blocks named stop too");
            Check(ProcessAlive(restarted.Pid) && File.Exists(home.PathFor(restarted.IniPath)), "uncertainty leaves process and files untouched");
            Check(Cli(["server", "ps"]).Out.Contains(Messages.UncertainIdentity) && ProcessAlive(restarted.Pid), "ps diagnoses uncertain identity without process action");
            store.Update(DocumentKind.Instance, json.InstanceDocument, ContractValidation.Instance, _ => restarted, server: "default");
            runtime.Stop(restarted.InstanceId, output);

            var saved = restarted with { InstanceId = Guid.NewGuid(), Pid = Environment.ProcessId, ProcessCreated = TestPaths.Created(Process.GetCurrentProcess()) - 1 };
            saved = saved with { IniPath = $"run/default/{saved.InstanceId:D}.ini", LogPath = $"logs/default/{saved.InstanceId:D}.log" };
            File.WriteAllText(home.PathFor(saved.IniPath), "fixture"); File.WriteAllText(home.PathFor(saved.LogPath), "old log");
            store.Update(DocumentKind.Instance, json.InstanceDocument, ContractValidation.Instance, _ => saved, server: "default");
            Check(runtime.Recover("default") is null && !File.Exists(home.PathFor(saved.IniPath)) && File.Exists(home.PathFor(saved.LogPath)), "PID reuse proves old execution ended without killing reused PID");

            Behavior("crash"); var crash = runtime.Start(null, true, output).Instance; live.Add(crash);
            Wait(() => !ProcessAlive(crash.Pid));
            Check(runtime.Recover("default") is null && !File.Exists(home.PathFor(crash.IniPath)) && Log(crash).Contains("crashed"), "unexpected exit cleaned without automatic restart");
            Behavior("hang"); var hanging = runtime.Start(null, true, output).Instance; live.Add(hanging); Wait(() => Log(hanging).Contains("ready"));
            var watch = Stopwatch.StartNew(); runtime.Stop(hanging.InstanceId, output);
            Check(watch.Elapsed.TotalSeconds >= 9.9 && watch.Elapsed.TotalSeconds < 14 && !ProcessAlive(hanging.Pid), "ten second policy forces unresponsive process");
            Check(!ProcessAlive(int.Parse(File.ReadAllText(Path.Combine(backendDirectory, "child.pid")))), "forced closure terminates router children too");
            Check(Log(hanging).Contains("received Ctrl+C") && output.ToString().Contains(Messages.ServerForcedStopTerminatingGroup.ToString()), "signal delivered and force label");

            // Actual Windows console events reach the CLI in an isolated hidden
            // console. One/two keypresses use the same handler as a user keyboard.
            Behavior("normal"); Foreground(false);
            Behavior("hang"); Foreground(true);
            Behavior("normal");
            var stoppedRestart = runtime.Restart(null, output); live.Add(stoppedRestart); Wait(() => Log(stoppedRestart).Contains("ready"));
            Check(stoppedRestart.Mode == "detached", "restart starts a stopped server detached");
            File.Delete(home.PathFor(model.Files[0].LocalPath));
            Reject(() => runtime.Restart(null, output), "restart rejects saved missing model after stopping old instance");
            Check(Read() is null && !ProcessAlive(stoppedRestart.Pid) && manager.View(null).Server.PresetIds.Length == 1,
                "failed restart leaves stopped server configured without substitute");
            Check(Cli(["server", "stop", "invalid"]).Code == 2 && Cli(["server", "restart", "-d"]).Code == 2, "strict new grammar");
            Check(Cli(["server", "ps", "extra"]).Code == 2 && Cli(["server", "other", "ps"]).Code == 2 && Cli(["server", "logs", "--id", first.InstanceId.ToString()]).Code == 2, "strict observability grammar");
            foreach (var invalid in new string[][]
            {
                ["server", "stop", first.InstanceId.ToString("D")],
                ["server", "stop", "--id"], ["server", "stop", "--id", "invalid"],
                ["server", "stop", "--id", Guid.Empty.ToString("D")],
                ["server", "other", "stop", "--id", first.InstanceId.ToString("D")],
                ["server", "stop", "--id", first.InstanceId.ToString("D"), "extra"]
            }) Check(Cli(invalid).Code == 2, "stop rejects positional ID, conflicting selectors and malformed flags");
            File.WriteAllBytes(home.PathFor(model.Files[0].LocalPath), ConfigurationTests.Fixture(null));
            // The synthetic latest switch above deliberately shared an executable;
            // restore the real installation before testing directory ownership.
            store.Update(DocumentKind.Backends, json.BackendsDocument, ContractValidation.Backends, _ => new(1, [backend]));
            Check(new BackendDirectoryManager(home).Change("relocated-backends", output, () => Messages.YesAnswer.ToString(), () => true), "stopped backend transfers as whole directory");
            backendDirectory = home.PathFor("relocated-backends/" + backendSlot);
            var movedStart = runtime.Start(null, true, output).Instance; live.Add(movedStart); Wait(() => Log(movedStart).Contains("ready"));
            CheckBackend(movedStart, backendId, Path.Combine(backendDirectory, TestPaths.AppHost), "server starts from moved backend without changing backend identity");
            runtime.Stop(movedStart.InstanceId, output);
            var removalRace = manager.Create("removal-race", FreePort()); manager.Presets(removalRace.Name, ["chat"], true);
            ServerStartResult? raceInstance = null; var removed = false;
            using (var removalBarrier = new Barrier(2))
            {
                Parallel.Invoke(
                    () => { removalBarrier.SignalAndWait(); try { raceInstance = new ServerRuntime(home).Start(removalRace.Name, true, TextWriter.Null); } catch (ConfigurationException) { } },
                    () => { removalBarrier.SignalAndWait(); try { manager.Remove(removalRace.Name); removed = true; } catch (ConfigurationException) { } });
            }
            Check(removed != (raceInstance is not null), "start/remove serialize: definition removed or execution protected");
            if (raceInstance is not null)
            {
                live.Add(raceInstance.Instance); runtime.Stop(raceInstance.Instance.InstanceId, output);
                manager.Remove(removalRace.Name);
            }
            Check(manager.List().All(s => s.Server.Id != removalRace.Id), "race cleanup retires only target definition");
            var stoppedLog = File.ReadAllText(home.PathFor(movedStart.LogPath));
            Check(Cli(["server", "default", "remove"]).Code == 0 && manager.Default() is null &&
                File.ReadAllText(home.PathFor(movedStart.LogPath)) == stoppedLog && File.Exists(home.PathFor(model.Files[0].LocalPath)),
                "CLI stopped removal clears designation and preserves logs/model");
            Console.WriteLine($"OK: {checks} comprobaciones de ciclo de procesos" + (executable is null ? "." : " con CLI nativa."));

            void Foreground(bool twice)
            {
                var controllerId = Guid.NewGuid(); var capture = Path.Combine(root, controllerId + ".txt");
                using var controller = WindowsServerProcess.Create(product, ["--language", Localization.Current, "--m2-server-api", "server", "start"], capture, controllerId, root); controller.Activate();
                InstanceDocument? active = null;
                try
                {
                    Wait(() => { active = Read(); return active is not null && ReadText(capture).Contains(Messages.ForegroundHint) && Log(active).Contains("ready"); });
                    live.Add(active!);
                    Send(controller, controllerId); Wait(() => ReadText(capture).Contains(Messages.CtrlCReceived));
                    Check(ReadText(capture).Contains(Messages.ForegroundHint) && ReadText(capture).Contains(Messages.CtrlCReceived), "foreground label and first key acknowledgment: " + ReadText(capture));
                    if (twice)
                    {
                        Wait(() => Log(active!).Contains("received Ctrl+C"));
                        var elapsed = Stopwatch.StartNew(); Send(controller, controllerId);
                        Wait(() => !ProcessAlive(controller.Pid), 3000);
                        Check(elapsed.Elapsed.TotalSeconds < 3 && ReadText(capture).Contains(Messages.SecondCtrlC), "second Ctrl+C immediately forces closure");
                    }
                    else { Wait(() => !ProcessAlive(controller.Pid)); Check(Log(active!).Contains("graceful exit"), "first Ctrl+C stops foreground gracefully"); }
                    Check(!ProcessAlive(active!.Pid) && Read() is null && !File.Exists(home.PathFor(active.IniPath)), "foreground cleanup confirmed");
                    if (twice) Check(!ProcessAlive(int.Parse(File.ReadAllText(Path.Combine(backendDirectory, "child.pid")))), "double Ctrl+C terminates router children");
                }
                finally
                {
                    if (ProcessAlive(controller.Pid))
                    {
                        using var p = Process.GetProcessById(controller.Pid); p.Kill(true); p.WaitForExit();
                    }
                }
            }
            void Send(WindowsServerProcess controller, Guid controllerId)
            {
                var start = new ProcessStartInfo(fixtureExecutable) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "--runtime-console-signal", controller.Pid.ToString(), controller.Created.ToString(), controller.Executable, controllerId.ToString("D") }) start.ArgumentList.Add(arg);
                using var sender = Process.Start(start)!;
                if (!sender.WaitForExit(3000)) { sender.Kill(); throw new Exception("signal helper timeout"); }
                Check(sender.ExitCode == 0, "console event delivered");
            }
        }
        finally
        {
            foreach (var instance in live)
            {
                try
                {
                    WindowsServerProcess.Force(instance);
                    Wait(() => !ProcessAlive(instance.Pid), 15000);
                }
                catch (ConfigurationException) { }
            }
            // Terminating a Windows job can release child image mappings after
            // its root process handle signals exit. Allow bounded cleanup retry.
            for (var attempt = 0; Directory.Exists(root); attempt++)
            {
                try { Directory.Delete(root, true); }
                catch (Exception e) when (attempt < 30 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
            }
        }

        InstanceDocument? Read() => store.Read(DocumentKind.Instance, json.InstanceDocument, ContractValidation.Instance, server: "default");
        string Log(InstanceDocument instance) => ReadText(home.PathFor(instance.LogPath));
        void Behavior(string value) => File.WriteAllText(Path.Combine(backendDirectory, "behavior.txt"), value);
        (int Code, string Out, string Error, byte[] OutBytes, byte[] ErrorBytes) Cli(string[] arguments)
        {
            var start = new ProcessStartInfo(product) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.Environment["COQUENA_HOME"] = root; start.ArgumentList.Add("--language"); start.ArgumentList.Add(Localization.Current); start.ArgumentList.Add("--m2-server-api"); foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            using var stdout = new MemoryStream(); using var stderr = new MemoryStream();
            var outputCopy = process.StandardOutput.BaseStream.CopyToAsync(stdout);
            var errorCopy = process.StandardError.BaseStream.CopyToAsync(stderr);
            if (!process.WaitForExit(15000)) { process.Kill(true); throw new Exception("runtime CLI timeout"); }
            Task.WhenAll(outputCopy, errorCopy).GetAwaiter().GetResult();
            var outBytes = stdout.ToArray(); var errorBytes = stderr.ToArray();
            // The product explicitly emits UTF-8. Decode raw pipes using that
            // contract, rejecting invalid bytes instead of using the console page.
            var utf8 = new UTF8Encoding(false, true);
            return (process.ExitCode, utf8.GetString(outBytes), utf8.GetString(errorBytes), outBytes, errorBytes);
        }
        void CheckBackend(InstanceDocument instance, Guid expectedId, string expectedPath, string message)
        {
            Console.WriteLine($"Backend path: observed=[{instance.ExecutablePath}], expected=[{expectedPath}]");
            Check(Matches(instance, expectedId, expectedPath), message);
            Check(!OperatingSystem.IsWindows() || Matches(instance, expectedId, expectedPath.ToUpperInvariant()) &&
                Matches(instance, expectedId, expectedPath.ToLowerInvariant()), message + ": accepts case variants");
            Check(!Matches(instance, expectedId, Path.Combine(root, "unrelated.exe")), message + ": rejects different path");
            Check(!Matches(instance, Guid.NewGuid(), expectedPath), message + ": rejects different backend ID");

            static bool Matches(InstanceDocument actual, Guid id, string path) =>
                actual.BackendId == id && string.Equals(actual.ExecutablePath, path, StringComparison.OrdinalIgnoreCase);
        }
        void Check(bool condition, string message) { checks++; if (!condition) throw new Exception("Runtime test: " + message); }
        void Reject(Action action, string message)
        {
            try { action(); } catch (ConfigurationException) { checks++; return; }
            throw new Exception("Expected runtime rejection: " + message);
        }
    }
    private static string ReadText(string path)
    {
        if (!File.Exists(path)) return "";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    private static bool ProcessAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    private static void Wait(Func<bool> condition, int milliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition()) { if (watch.ElapsedMilliseconds > milliseconds) throw new Exception("Runtime fixture timeout"); Thread.Sleep(25); }
    }
}
