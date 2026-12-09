using System.Text.Json.Nodes;
using Coquena.Configuration;
using Coquena.Contracts;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;

namespace Coquena.Servers;

public sealed record ScopedStartPlan(string Executable, string[] Arguments, string LogPath,
    string Combination, JsonObject Snapshot, JsonArray Resources, JsonObject Endpoint,
    Uri HealthUrl, TimeSpan Timeout, TimeSpan Interval, Guid? InstanceId = null, Action? ValidateIntent = null,
    bool IsDraft = false, bool PresetIni = false, string? LogDirectory = null, long? LogRetentionBytes = null);

// Lifecycle leases are per service and separate from the short catalog writer lease.
public sealed partial class ScopedServiceProcess(ScopeStore store, TextWriter? output = null, TextWriter? diagnostics = null)
{
    internal FileStream Lease(string serviceId)
    {
        if (!Guid.TryParseExact(serviceId, "D", out var id) || id == Guid.Empty || id.ToString("D") != serviceId)
            throw new StorageException("invalid-service-id", Messages.ServerInvalidServiceIdentity.ToString());
        var directory = store.Context.PathFor($"local/runtime/{serviceId}");
        Directory.CreateDirectory(directory);
        try { return new FileStream(Path.Combine(directory, "lifecycle.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new StorageException("service-busy", Messages.ServerAnotherOperationControlsTheService.ToString(), inner: e); }
    }

    public bool Reconcile(string serviceId)
    {
        using var lease = Lease(serviceId);
        var running = ReconcileLocked(serviceId);
        RetainLogsLocked(serviceId);
        return running;
    }

    private bool ReconcileLocked(string serviceId)
    {
        var path = store.RuntimeDocumentPath(serviceId, "active");
        var snapshot = store.Read();
        var active = snapshot.Documents.GetValueOrDefault(path)?["data"]?.AsObject();
        var registered = snapshot.Documents.GetValueOrDefault("local/recipes.json")?["data"]?["recipes"]?.AsArray()
            .SelectMany(recipe => recipe!["entities"]!.AsArray())
            .SingleOrDefault(entity => entity!["kind"]!.GetValue<string>() == "service" && entity["id"]!.GetValue<string>() == serviceId);
        if (registered is null) throw new StorageException("unknown-service", Messages.ProjectServiceNotRegistered.ToString());
        var recorded = registered["instance"];
        if (active is null || active["terminated"]?.GetValue<bool>() == true)
        {
            if (recorded is not null) throw new StorageException("instance-conflict", Messages.ServerRegistryIncoherentInstance.ToString());
            return false;
        }
        if (recorded?["instance-id"]?.GetValue<string>() != active["instance-id"]?.GetValue<string>() ||
            !JsonNode.DeepEquals(recorded?["process"], active["process"]))
            throw new StorageException("instance-conflict", Messages.ServerInstanceIdentityMismatch.ToString());
        var instance = Identity(serviceId, active);
        using var process = WindowsServerProcess.Verified(instance, out var ended);
        if (!ended) return true;
        WindowsServerProcess.RequireGroupEnded(instance.InstanceId);
        new RecipeRegistry(store).RecordTermination(serviceId, instance.InstanceId.ToString("D"));
        return false;
    }

    public void Remove(string serviceId)
    {
        using var lease = Lease(serviceId);
        if (ReconcileLocked(serviceId)) throw new StorageException("service-in-use", Messages.ServerServiceIsRunning.ToString());
        new RecipeRegistry(store).RemoveStoppedService(serviceId);
    }

    public bool Stop(string serviceId, Func<bool>? forceRequested = null, string? expectedInstanceId = null)
    {
        using var lease = Lease(serviceId);
        var stopped = StopLocked(serviceId, forceRequested, expectedInstanceId);
        RetainLogsLocked(serviceId);
        return stopped;
    }

    private bool StopLocked(string serviceId, Func<bool>? forceRequested, string? expectedInstanceId = null)
    {
        if (!ReconcileLocked(serviceId)) return false;
        var path = store.RuntimeDocumentPath(serviceId, "active");
        var active = store.Read().Documents[path]["data"]!.AsObject();
        var instance = Identity(serviceId, active);
        if (expectedInstanceId is not null && instance.InstanceId.ToString("D") != expectedInstanceId)
            throw new StorageException("instance-conflict", Messages.ServerReplacementNotStopped.ToString());
        using var process = WindowsServerProcess.Verified(instance, out var ended);
        if (!ended)
        {
            using var group = WindowsServerProcess.VerifiedGroup(instance, process!);
            output?.WriteLine(Messages.ServerStoppingGracefulStopMaximumWaitS.ToString());
            var command = ServerRuntime.Self("--internal-scoped-signal", instance.InstanceId.ToString("D"),
                instance.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                instance.ProcessCreated!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), instance.ExecutablePath!);
            using var signal = System.Diagnostics.Process.Start(command) ?? throw new ConfigurationException(Messages.ServerCouldNotRequestGracefulStop.ToString());
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var rootEnded = false;
            while (true)
            {
                if (!rootEnded && WindowsServerProcess.Exited(process!))
                {
                    process!.Dispose();
                    rootEnded = true;
                }
                if (rootEnded && WindowsServerProcess.GroupExited(group)) break;
                if (forceRequested?.Invoke() == true || elapsed.Elapsed >= TimeSpan.FromSeconds(10))
                {
                    output?.WriteLine(Messages.ServerForcedStopTerminatingGroup.ToString());
                    WindowsServerProcess.ForceGroup(group);
                    process!.Dispose();
                    var confirmation = System.Diagnostics.Stopwatch.StartNew();
                    while (!WindowsServerProcess.GroupExited(group) && confirmation.Elapsed < TimeSpan.FromSeconds(3)) Thread.Sleep(25);
                    if (!WindowsServerProcess.GroupExited(group))
                        throw new ConfigurationException(Messages.ServerTerminationUnconfirmedRecordPreserved.ToString());
                    break;
                }
                Thread.Sleep(25);
            }
            if (!signal.WaitForExit(1000)) { signal.Kill(); signal.WaitForExit(); }
            if (signal.ExitCode != 0) output?.WriteLine(Messages.ServerGracefulStopUnconfirmed.ToString());
        }
        else WindowsServerProcess.RequireGroupEnded(instance.InstanceId);
        new RecipeRegistry(store).RecordTermination(serviceId, instance.InstanceId.ToString("D"));
        return true;
    }

    public static int SignalWorker(string instanceId, string pid, string creation, string executable)
    {
        if (!Guid.TryParseExact(instanceId, "D", out var id) || id == Guid.Empty ||
            !int.TryParse(pid, out var processId) || processId <= 0 || !long.TryParse(creation, out var started) || started <= 0 ||
            !Path.IsPathFullyQualified(executable)) return 1;
        var instance = new InstanceDocument(1, id, Guid.Empty, Guid.Empty, "", processId, "detached", "", 0,
            false, [], [], "", "", started, executable);
        return WindowsServerProcess.Signal(instance);
    }

    public async Task<string> StartAsync(string serviceId, ScopedStartPlan plan, CancellationToken cancellation = default, Func<bool>? forceRequested = null)
    {
        ValidatePlan(plan);
        using var lease = Lease(serviceId);
        ValidateBindings(plan);
        ResourceVerification.CheckPublishedResources(store, serviceId);
        ValidatePublishedArguments(serviceId, plan);
        return await StartLockedAsync(serviceId, plan, cancellation, forceRequested);
    }

    public async Task<string> RestartAsync(string serviceId, Func<CancellationToken, Task<ScopedStartPlan>> prepare,
        Func<bool>? forceRequested = null, CancellationToken cancellation = default)
    {
        using var lease = Lease(serviceId);
        if (PresetPublication.Service(store.Read(), serviceId)["publication-operation"] is not null)
            throw new StorageException("publication-pending", Messages.ServerReconcilePublicationBeforeRestarting.ToString());
        var plan = await prepare(cancellation);
        ValidatePlan(plan);
        ValidateBindings(plan);
        ResourceVerification.CheckPublishedResources(store, serviceId);
        ValidatePublishedArguments(serviceId, plan);
        plan.ValidateIntent?.Invoke();
        cancellation.ThrowIfCancellationRequested();
        StopLocked(serviceId, forceRequested);
        return await StartLockedAsync(serviceId, plan, cancellation, forceRequested);
    }

    private static void ValidatePlan(ScopedStartPlan plan)
    {
        if (!Path.IsPathFullyQualified(plan.Executable) || !Path.IsPathFullyQualified(plan.LogPath) ||
            !plan.HealthUrl.IsAbsoluteUri || plan.HealthUrl.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(plan.HealthUrl.UserInfo) || plan.Timeout <= TimeSpan.Zero ||
            plan.Interval < TimeSpan.FromMilliseconds(100) || plan.Interval > TimeSpan.FromSeconds(10) ||
            plan.LogDirectory is not null && !Path.IsPathFullyQualified(plan.LogDirectory) || plan.LogRetentionBytes is <= 0)
            throw new StorageException("invalid-start-plan", Messages.ServerInvalidStartupOrHealthPlan.ToString());
        if (!File.Exists(plan.Executable)) throw new StorageException("backend-missing", Messages.ServerBackendExecutableDoesNotExist.ToString());
        var host = plan.Endpoint["host"]?.GetValue<string>();
        var port = plan.Endpoint["port"]?.GetValue<int>();
        if (string.IsNullOrEmpty(host) || port is not (> 0 and <= 65535))
            throw new StorageException("invalid-endpoint", Messages.ServerStartupRequiresValidHostAndPort.ToString());
    }

    private void ValidateBindings(ScopedStartPlan plan) => RecipeRegistry.ValidateRuntimeBindings(store.Read(), plan.Resources);

    private void ValidatePublishedArguments(string serviceId, ScopedStartPlan plan)
    {
        var inherited = LlamaB11482ArgumentAdapter.ServiceOptions(plan.Arguments);
        var contributions = PresetPublication.Service(store.Read(), serviceId)["consumers"] as JsonArray ?? [];
        foreach (var preset in contributions.SelectMany(c => c!["presets"]!.AsArray()))
            LlamaB11482ArgumentAdapter.ValidatePresetConflicts(inherited, preset!["ini"]!.GetValue<string>(), preset["name"]!.GetValue<string>());
    }

    private async Task<string> StartLockedAsync(string serviceId, ScopedStartPlan plan, CancellationToken cancellation, Func<bool>? forceRequested)
    {
        if (ReconcileLocked(serviceId)) throw new StorageException("service-already-running", Messages.ServerServiceIsAlreadyRunning.ToString());
        var host = plan.Endpoint["host"]?.GetValue<string>();
        var port = plan.Endpoint["port"]?.GetValue<int>();
        cancellation.ThrowIfCancellationRequested();
        plan.ValidateIntent?.Invoke();
        try { ServerRuntime.ProbePort(host!, port!.Value); }
        catch (ConfigurationException error)
        { throw new StorageException("endpoint-unavailable", error.Message, inner: error); }
        var id = plan.InstanceId ?? Guid.NewGuid();
        if (id == Guid.Empty) throw new StorageException("invalid-instance-id", Messages.ServerInvalidInstanceIdentity.ToString());
        if (plan.LogDirectory is not null) plan = plan with { LogPath = Path.Combine(plan.LogDirectory, $"{id:D}.log") };
        Directory.CreateDirectory(Path.GetDirectoryName(plan.LogPath)!);
        if (plan.PresetIni || plan.Arguments.Contains("--models-preset", StringComparer.Ordinal) || plan.Snapshot["service"]?["backend"]?["version"] is not null)
        {
            var ini = new PresetPublication(store, store, serviceId).IniPath;
            PresetPublication.WriteIni(ini, PresetPublication.CurrentIni(store, serviceId));
            if (!plan.Arguments.Contains("--models-preset", StringComparer.Ordinal))
                plan = plan with { Arguments = [.. plan.Arguments, "--models-preset", ini] };
        }
        using var child = WindowsServerProcess.Create(plan.Executable, plan.Arguments, plan.LogPath, id, newLog: true);
        RememberLog(serviceId, id, plan.LogPath, plan.LogRetentionBytes);
        var active = new JsonObject { ["service-id"] = serviceId, ["instance-id"] = id.ToString("D"),
            ["process"] = new JsonObject { ["pid"] = child.Pid, ["creation-time"] = child.Created, ["executable"] = child.Executable },
            ["combination"] = plan.Combination, ["snapshot"] = plan.Snapshot.DeepClone(), ["resources"] = plan.Resources.DeepClone(),
            ["endpoint"] = plan.Endpoint.DeepClone(), ["log"] = plan.LogPath, ["draft"] = plan.IsDraft,
            ["log-directory"] = plan.LogDirectory, ["log-retention-bytes"] = plan.LogRetentionBytes,
            ["preset-composition"] = PresetPublication.Service(store.Read(), serviceId)["consumers"]?.DeepClone() ?? new JsonArray(),
            ["execution"] = new JsonObject { ["executable"] = plan.Executable,
                ["arguments"] = new JsonArray(plan.Arguments.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                ["working-directory"] = Path.GetDirectoryName(plan.Executable) } };
        var registry = new RecipeRegistry(store);
        registry.PublishActive(serviceId, active, plan.ValidateIntent);
        RetainLogsLocked(serviceId, plan.LogRetentionBytes);
        child.Activate();
        var instance = Identity(serviceId, active);
        using var process = WindowsServerProcess.Verified(instance, out var ended);
        if (ended) { RecordEnded(serviceId, id.ToString("D")); throw new StorageException("process-exited", Messages.ServerProcessEndedDuringStartup.ToString()); }
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        MessageData diagnostic = Messages.HealthNoResponse.Data();
        try
        {
            while (clock.Elapsed < plan.Timeout)
            {
                cancellation.ThrowIfCancellationRequested();
                if (WindowsServerProcess.Exited(process!))
                { RecordEnded(serviceId, id.ToString("D")); throw new StorageException("process-exited", Messages.ServerProcessEndedDuringStartup.ToString()); }
                try
                {
                    using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    requestTimeout.CancelAfter(plan.Timeout - clock.Elapsed);
                    using var response = await client.GetAsync(plan.HealthUrl, requestTimeout.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        if (WindowsServerProcess.Exited(process!))
                        { RecordEnded(serviceId, id.ToString("D")); throw new StorageException("process-exited", Messages.ServerProcessEndedDuringStartup.ToString()); }
                        if (WindowsListeningPorts.IsOwned(host!, port.Value, id))
                        {
                            var warmups = active["preset-composition"]!.AsArray().SelectMany(c => c!["presets"]!.AsArray())
                                .Where(p => p!["warmup"]?.GetValue<bool>() == true).Select(p => p!["name"]!.GetValue<string>()).ToArray();
                            if (warmups.Length != 0)
                            {
                                var router = new LlamaPresetRouter(client, plan.HealthUrl);
                                var failures = new List<string>();
                                foreach (var name in warmups)
                                    if (!await router.WarmupAsync(name, cancellation)) failures.Add(name);
                                if (failures.Count != 0)
                                    throw new StorageException("preset-warmup-failed", Messages.ServerPreloadFailed.Format(string.Join(", ", failures)));
                            }
                            registry.PromoteHealthy(serviceId, id.ToString("D"), plan.HealthUrl, (int)response.StatusCode,
                                plan.Timeout, plan.Interval);
                            return id.ToString("D");
                        }
                        diagnostic = Messages.HealthListenerUnverified.Data();
                    }
                    else diagnostic = Messages.HealthHttp.Data((int)response.StatusCode);
                }
                catch (HttpRequestException) { if (diagnostic.Code == Messages.HealthNoResponse.Key) diagnostic = Messages.HealthConnectionUnavailable.Data(); }
                catch (TaskCanceledException) when (!cancellation.IsCancellationRequested) { if (diagnostic.Code == Messages.HealthNoResponse.Key) diagnostic = Messages.HealthTimeout.Data(); }
                var remaining = plan.Timeout - clock.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining < plan.Interval ? remaining : plan.Interval, cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StopLocked(serviceId, forceRequested, id.ToString("D"));
            throw;
        }
        throw new StorageException("health-timeout", Messages.ServerHealthUnconfirmedPreserved.Format(diagnostic));
    }

    private void RecordEnded(string serviceId, string instanceId)
    {
        WindowsServerProcess.RequireGroupEnded(Guid.ParseExact(instanceId, "D"));
        new RecipeRegistry(store).RecordTermination(serviceId, instanceId);
    }

    public int Foreground(string serviceId, string instanceId, TextWriter output, ServerInterrupt interrupt)
    {
        var path = store.RuntimeDocumentPath(serviceId, "active");
        var active = store.Read().Documents[path]["data"]!.AsObject();
        var instance = Identity(serviceId, active);
        if (instance.InstanceId.ToString("D") != instanceId) throw new StorageException("instance-conflict", Messages.ServerInstanceChanged.ToString());
        using var process = WindowsServerProcess.Verified(instance, out var ended);
        using var stream = new FileStream(active["log"]!.GetValue<string>(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var buffer = new char[4096];
        output.WriteLine(Messages.ServerForegroundCtrlCGracefulStopSecondCtrl.ToString());
        while (!ended && !WindowsServerProcess.Exited(process!))
        {
            Drain(16);
            if (interrupt.Count > 0)
            {
                Stop(serviceId, () => interrupt.Count > 1, instanceId);
                Drain(int.MaxValue);
                return 0;
            }
            WindowsServerProcess.Exited(process!, 50);
        }
        Drain(int.MaxValue);
        var code = process is null ? 0 : WindowsServerProcess.ExitCode(process);
        Reconcile(serviceId);
        return code == 0 ? 0 : 1;

        void Drain(int chunks)
        {
            while (chunks-- > 0)
            {
                var count = reader.Read(buffer, 0, buffer.Length);
                if (count == 0) break;
                output.Write(buffer, 0, count);
            }
            output.Flush();
        }
    }

    private static InstanceDocument Identity(string serviceId, JsonObject active)
    {
        try
        {
            if (active["service-id"]?.GetValue<string>() != serviceId) throw new FormatException();
            var process = active["process"]!.AsObject();
            var instanceId = Guid.ParseExact(active["instance-id"]!.GetValue<string>(), "D");
            var pid = process["pid"]!.GetValue<int>();
            var created = process["creation-time"]!.GetValue<long>();
            var executable = process["executable"]!.GetValue<string>();
            if (instanceId == Guid.Empty || pid <= 0 || created <= 0 || !Path.IsPathFullyQualified(executable)) throw new FormatException();
            return new(1, instanceId, Guid.ParseExact(serviceId, "D"), Guid.Empty, "", pid,
                "detached", "", 0, false, [], [], "", "", created, executable);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException or ArgumentException)
        { throw new ConfigurationException(Messages.ServerIncompleteProcessIdentity.ToString()); }
    }
}
