using System.Text.Json;
using System.Text.Json.Nodes;
using Coquena.Contracts;
using Coquena.Downloads;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;

namespace Coquena.Backends;

public sealed record BackendIntent(string? Version = null, string? Variant = null, string? Executable = null, bool Sensitive = false, string? Name = null)
{
    public static BackendIntent FromRecipe(EffectiveRecipe recipe)
    {
        var value = recipe.Root.Get("service")?.Get("backend") ??
            throw new BackendException("backend-required", Messages.BackendTheRecipeDoesNotDefineItsOwn.ToString());
        var intent = new BackendIntent(value.Get("version")?.Text, value.Get("variant")?.Text, value.Get("executable")?.Text, value.Fields.Values.Any(v => v.Sensitive), value.Get("name")?.Text);
        intent.Validate();
        return intent;
    }

    public void Validate()
    {
        if (Name is not null && (string.IsNullOrWhiteSpace(Name) || Name.Any(char.IsControl) || Name.IndexOfAny([':', '/', '\\']) >= 0))
            throw new BackendException("invalid-backend-name", Messages.BackendInvalidAlias.ToString());
        if (Executable is not null)
        {
            if (string.IsNullOrWhiteSpace(Executable) || Executable.Any(char.IsControl) || Version is not null || Variant is not null)
                throw new BackendException("invalid-backend-selection", Messages.RecipeVersionVariantOrExecutableExclusive.ToString());
        }
        else
        {
            if (Version is null || Variant is null || !BackendCatalog.ValidFamily(Variant))
                throw new BackendException("invalid-backend-selection", Messages.BackendOfficialVersionAndVariantRequired.ToString());
            if (Version != "latest") _ = BackendCatalog.BuildNumber(Version);
        }
    }

    internal JsonObject Document()
    {
        var result = Executable is null ? new JsonObject { ["version"] = Version, ["variant"] = Variant }
            : new JsonObject { ["executable"] = Executable };
        if (Name is not null) result["name"] = Name;
        return result;
    }
}

public sealed record PreparedBackend(string ResourceId, string InstallationId, string Executable,
    string Ownership, string? Build, string? Variant);

// Resource preparation only. Combination locks, process promotion and YAML editing
// are callers; a prepared backend never changes the active service snapshot.
public sealed class ScopedBackends(ScopeContext context,
    Func<HardwareContext, string, string, CancellationToken, Task<BackendResolution>>? resolve = null,
    Func<string, CancellationToken, Task<string>>? probe = null)
{
    private readonly ScopeStore store = new(context);
    private const string Inventory = "local/inventory.json";
    private const string Registry = "local/recipes.json";

    public JsonArray List()
    {
        try
        {
            var resources = store.Read().Documents.TryGetValue(Inventory, out var doc)
                ? new JsonArray(doc["data"]!["resources"]!.AsArray().Where(r => r!["kind"]!.GetValue<string>() == "backend")
                    .Select(r => r!.DeepClone()).ToArray()) : new();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var resource in resources)
                foreach (var installation in resource!["installations"]!.AsArray())
                {
                    var id = ProjectDocuments.Uuid(installation?["installation-id"]);
                    if (!ids.Add(id) || installation?["availability"]?.GetValue<string>() is null) ProjectDocuments.Invalid();
                    if (installation!["protected"] is { } protection) _ = protection.GetValue<bool>();
                    if (resource["ownership"]!.GetValue<string>() == "external")
                    {
                        if (string.IsNullOrWhiteSpace(installation["executable"]?.GetValue<string>())) ProjectDocuments.Invalid();
                    }
                    else
                    {
                        if (installation["location"]?.GetValue<string>() != "backends/installations/" + id ||
                            installation["files"] is not JsonArray { Count: > 0 } || installation["selection"]?["backendSelection"] is not JsonObject)
                            ProjectDocuments.Invalid();
                        _ = ReadSelection(installation);
                        foreach (var file in installation["files"]!.AsArray())
                        {
                            if (string.IsNullOrEmpty(file?["path"]?.GetValue<string>()) || file?["size"]?.GetValue<long>() is not >= 0) ProjectDocuments.Invalid();
                            _ = context.PathFor(installation["location"]!.GetValue<string>() + "/" + file!["path"]!.GetValue<string>());
                        }
                    }
                }
            return resources;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        { throw new StorageException("invalid-project-document", Messages.BackendInvalidInventoryPreserved.ToString(), inner: e); }
    }

    public async Task<PreparedBackend> PrepareAsync(string serviceId, BackendIntent intent, string originBase,
        HardwareContext hardware, IDownloadTransport transport, bool force = false,
        Action<string>? warning = null, CancellationToken cancellation = default)
    {
        intent.Validate();
        originBase = Path.GetFullPath(originBase);
        // Save local intent separately from physical installations. Keep all selections,
        // including pins displaced by another override; no cleanup is inferred here.
        var snapshot = store.Read();
        var docs = RecipeRegistry.Next(snapshot);
        var service = Service(docs, serviceId);
        var intents = service["backend-intents"] as JsonArray ?? new JsonArray();
        var reference = FindIntent(intents, intent, originBase);
        if (reference is null)
        {
            reference = new JsonObject { ["intent"] = intent.Document(), ["origin-base"] = originBase };
            intents.Add(reference);
            if (service["backend-intents"] is null) service["backend-intents"] = intents;
        }
        service["backend-intent"] = intent.Document();
        service["backend-intent-sensitive"] = intent.Sensitive;
        service["backend-origin-base"] = originBase;
        store.Commit(snapshot.Revision, docs);
        var previousInstallation = reference["installation-id"]?.GetValue<string>();
        PreparedBackend prepared;
        if (reference["installation-id"] is not null)
        {
            var (resource, installation) = FindInstallation(reference["installation-id"]!.GetValue<string>());
            if (reference["resource-id"]?.GetValue<string>() != resource["resource-id"]!.GetValue<string>()) ProjectDocuments.Invalid();
            try { prepared = await ReadPrepared(resource, installation, hardware, force, warning, cancellation); }
            catch (BackendException error) when (error.Code == "backend-installation-absent" && intent.Executable is null)
            {
                var exact = ReadSelection(installation);
                prepared = await DownloadAsync(new(exact.Release, exact.Variant), hardware, transport, false, force, warning, cancellation, exact);
            }
        }
        else if (intent.Executable is not null)
            prepared = RegisterExternal(Path.GetFullPath(intent.Executable, originBase), !context.IsGlobal && !Path.IsPathRooted(intent.Executable));
        else
            prepared = await DownloadAsync(intent, hardware, transport, false, force, warning, cancellation);

        if (intent.Executable is null && intent.Version != "latest") Protect(prepared.InstallationId, true);

        snapshot = store.Read(); docs = RecipeRegistry.Next(snapshot);
        service = Service(docs, serviceId);
        reference = FindIntent(service["backend-intents"]!.AsArray(), intent, originBase)
            ?? throw new StorageException("scope-conflict", Messages.BackendIntentionChangedDuringPreparation.ToString());
        if (reference["installation-id"]?.GetValue<string>() != previousInstallation)
            throw new StorageException("scope-conflict", Messages.BackendRevisionChangedReadAgain.ToString());
        reference["resource-id"] = prepared.ResourceId;
        reference["installation-id"] = prepared.InstallationId;
        store.Commit(snapshot.Revision, docs);
        return prepared;
    }

    public async Task<PreparedBackend> DownloadAsync(BackendIntent intent, HardwareContext hardware,
        IDownloadTransport transport, bool explicitlyRequested = true, bool force = false,
        Action<string>? warning = null, CancellationToken cancellation = default, BackendDownloadSelection? expectedSelection = null,
        Action<OperationDocument>? progress = null, string? platform = null)
    {
        intent.Validate();
        if (intent.Executable is not null) throw new BackendException("external-not-downloadable", Messages.BackendAnExternalResourceIsUsedInPlace.ToString());
        // Another platform's hardware cannot be probed from here: resolve it with unknown evidence.
        var target = platform is null || platform == hardware.Platform ? hardware : hardware with
        {
            Platform = platform, CudaDriverVersion = null, CudaDevices = [],
            Cuda = new("unknown", Messages.DiagnosticsOperatingSystemOrArchitectureDiffersFromThe.Data()),
            Vulkan = new("unknown", Messages.DiagnosticsOperatingSystemOrArchitectureDiffersFromThe.Data()),
        };
        var resolution = resolve is not null ? await resolve(target, intent.Variant!, intent.Version!, cancellation)
            : await ResolveOfficial(target, intent.Variant!, intent.Version!, cancellation);
        var candidate = resolution.Selected ?? throw new BackendException("no-candidate", Messages.BackendIncompleteExplicitArtifacts.ToString());
        if (candidate.Variant != intent.Variant || intent.Version != "latest" && candidate.Release != intent.Version || !candidate.Complete)
            throw new BackendException("invalid-selection", Messages.BackendResolutionDoesNotMatchIntention.ToString());
        CheckCompatibility(candidate, hardware, force, warning);
        var selected = new BackendDownloadSelection("ggml", candidate.Release, candidate.Variant.Split('@')[0],
            candidate.Variant, candidate.Platform, candidate.Artifacts.Select(a => new RemoteFile(a.Name, a.Size)).ToArray());
        if (expectedSelection is not null && !JsonNode.DeepEquals(SelectionNode(expectedSelection), SelectionNode(selected)))
            throw new BackendException("artifact-changed", Messages.BackendFixedArtifactsChanged.ToString());
        foreach (var resource in List())
            foreach (var installation in resource!["installations"]!.AsArray().Reverse())
                if (resource["ownership"]!.GetValue<string>() == "managed" && SameSelection(installation!, selected))
                {
                    if (installation!["integrity-status"]?.GetValue<string>() is "invalid" or "mismatch")
                    {
                        if (explicitlyRequested) continue;
                        throw new BackendException("backend-integrity-invalid", Messages.BackendKnownInvalidIntegrity.ToString());
                    }
                    if (expectedSelection is not null && MissingManagedFiles(installation)) continue;
                    if (!Directory.Exists(context.PathFor(installation["location"]!.GetValue<string>()))) continue;
                    var result = await ReadPrepared(resource, installation!, hardware, force, null, cancellation);
                    if (explicitlyRequested) Protect(result.InstallationId, true);
                    return result;
                }
        var transfers = new ScopeTransfers(context, validateBackend: ValidateOfficial);
        // An earlier preparation that left this same selection unfinished is resumed.
        var unfinished = Directory.Exists(context.PathFor("downloads")) ? transfers.Downloads.List("backend").FirstOrDefault(o =>
            o.ScopePublication is not null && o.State is not ("cancelled" or "completed") && o.BackendSelection is { } previous &&
            JsonNode.DeepEquals(SelectionNode(previous), SelectionNode(selected))) : null;
        var id = Guid.NewGuid();
        var operation = unfinished ?? new OperationDocument(1, id, "backend", $"ggml/{candidate.Variant}:{candidate.Release}", null, selected,
            selected.Artifacts.Select((a, i) => new TransferRecord(a.Path, $"downloads/{id:D}/files/{i}.part",
                $"backends/archives/{i}.{ArchiveEntries.Extension(a.Path)}", 0, a.Size, a.Identity, null, null, "pending")).ToArray(),
            "pending", "transfer", DateTimeOffset.UtcNow, null);
        EnsureInventory();
        if (unfinished is null) operation = transfers.Create(operation, explicitlyRequested ? "explicit" : "automatic", [BackendCatalog.ServerFile(selected.Platform)]);
        warning?.Invoke(Messages.BackendOperationD.Format(operation.Id));
        progress?.Invoke(operation);
        var pending = await transfers.RunAsync(operation.Id, transport, progress: progress, cancellation: cancellation);
        if (pending is not null) throw new DownloadException(pending.Diagnostic ?? (pending.State == "paused" ? "transfer-paused" : "backend-preparation-incomplete"), Messages.BackendPreparationIncomplete.ToString());
        var installationId = operation.ScopePublication!.InstallationId.ToString("D");
        // Someone cancelled the transfer (TUI or download cancel): nothing was installed.
        if (!List().Any(resource => resource!["installations"]!.AsArray().Any(i => i!["installation-id"]!.GetValue<string>() == installationId)))
            throw new DownloadException("transfer-cancelled", Messages.BackendDownloadCancelledBackendNotInstalled.ToString());
        var found = FindInstallation(installationId);
        return await ReadPrepared(found.Resource, found.Installation, hardware, force, null, cancellation);
    }

    internal async Task<PreparedBackend> PrepareCombinationAsync(BackendIntent intent, HardwareContext hardware,
        IDownloadTransport transport, BackendDownloadSelection? exact, bool force, Action<string>? warning, CancellationToken cancellation,
        Action<OperationDocument>? progress = null)
    {
        intent.Validate();
        var pinnedByIntent = intent.Executable is null && intent.Version != "latest";
        if (intent.Executable is not null)
            return RegisterExternal(Path.GetFullPath(intent.Executable, context.Base), !Path.IsPathRooted(intent.Executable));
        if (exact is not null)
        {
            foreach (var resource in List())
                foreach (var installation in resource!["installations"]!.AsArray())
                    if (resource["ownership"]!.GetValue<string>() == "managed" && SameSelection(installation!, exact))
                        try
                        {
                            var reused = await ReadPrepared(resource, installation!, hardware, force, warning, cancellation);
                            if (pinnedByIntent) Protect(reused.InstallationId, true);
                            return reused;
                        }
                        catch (BackendException e) when (e.Code == "backend-installation-absent" ||
                            e.Code == "backend-installation-incomplete" && MissingManagedFiles(installation!)) { }
            intent = new(exact.Release, exact.Variant);
        }
        var prepared = await DownloadAsync(intent, hardware, transport, false, force, warning, cancellation, exact, progress);
        if (pinnedByIntent) Protect(prepared.InstallationId, true);
        return prepared;
    }

    private bool MissingManagedFiles(JsonNode installation) =>
        installation["files"]!.AsArray().Any(file => !File.Exists(context.PathFor(
            installation["location"]!.GetValue<string>() + "/" + file!["path"]!.GetValue<string>())));

    public void Protect(string installationId, bool value)
    {
        var snapshot = store.Read(); var docs = RecipeRegistry.Next(snapshot);
        var installation = docs.TryGetValue(Inventory, out var doc) ? doc["data"]!["resources"]!.AsArray()
            .Where(r => r!["kind"]!.GetValue<string>() == "backend" && r["ownership"]!.GetValue<string>() == "managed")
            .SelectMany(r => r!["installations"]!.AsArray())
            .SingleOrDefault(i => i!["installation-id"]!.GetValue<string>() == installationId) : null;
        if (installation is null) throw new BackendException("unknown-installation", Messages.BackendSpecifyTheIDOfAManagedInstallation.ToString());
        installation["protected"] = value;
        store.Commit(snapshot.Revision, docs);
    }

    // Another platform needs --force; hardware evidence only warns and suggests, it never stops.
    public static void CheckCompatibility(BackendCandidate candidate, HardwareContext hardware, bool force, Action<string>? warning)
    {
        if (candidate.Platform != hardware.Platform)
        {
            if (!force) throw new BackendException("unsupported-platform", Messages.BackendPreparationStoppedForceHint.ToString());
            warning?.Invoke(Messages.BackendUsingABackendThatMayNotWork.Format(candidate.Platform, hardware.Platform));
        }
        else if (candidate.Compatibility == "incompatible")
            warning?.Invoke(Messages.BackendIncompatibleDiagnostic.Format(candidate.Diagnostic,
                candidate.Variant == "vulkan" ? "cpu" : "vulkan, cpu"));
        else if (candidate.Compatibility != "compatible") warning?.Invoke(Messages.OutputWarningDetail.Format(candidate.Diagnostic));
    }

    public static void CheckSelection(BackendDownloadSelection selection, HardwareContext hardware, bool force, Action<string>? warning)
    {
        var candidate = BackendCatalog.Resolve([new(selection.Release, selection.Artifacts.Select(a =>
            new ReleaseAsset(a.Path, a.Size ?? 0, "")).ToArray())], hardware, selection.Variant, selection.Release, selection.Platform).Selected
            ?? throw new BackendException("invalid-selection", Messages.BackendIncompleteOfficialArtifacts.ToString());
        if (selection.Origin != "ggml" || selection.Platform != candidate.Platform || selection.Family != candidate.Variant.Split('@')[0])
            throw new BackendException("invalid-selection", Messages.BackendOfficialSelectionIsInconsistent.ToString());
        if (selection.Artifacts.Length != candidate.Artifacts.Length || selection.Artifacts.Where((a, i) =>
            a.Path != candidate.Artifacts[i].Name || a.Size != candidate.Artifacts[i].Size).Any())
            throw new BackendException("invalid-selection", Messages.BackendUnrelatedArtifacts.ToString());
        CheckCompatibility(candidate, hardware, force, warning);
    }

    public async Task ValidateOfficial(string directory, BackendDownloadSelection selection, CancellationToken cancellation)
    {
        // A build for another platform cannot start here; its files were already verified.
        if (probe is null && selection.Platform != HardwareProbe.HostPlatform) return;
        var executable = Path.Combine(directory, BackendCatalog.ServerFile(selection.Platform));
        var version = await (probe ?? BackendInstaller.ProbeAsync)(executable, cancellation);
        BackendInstaller.CheckVersion(version, selection.Release);
    }

    private async Task<PreparedBackend> ReadPrepared(JsonNode resource, JsonNode installation, HardwareContext hardware,
        bool force, Action<string>? warning, CancellationToken cancellation)
    {
        var ownership = resource["ownership"]!.GetValue<string>();
        if (installation["integrity-status"]?.GetValue<string>() is "invalid" or "mismatch")
            throw new BackendException("backend-integrity-invalid", Messages.BackendInstallationUnusable.ToString());
        if (installation["availability"]?.GetValue<string>() == "missing")
            throw new BackendException(ownership == "managed" ? "backend-installation-absent" : "backend-absent", Messages.BackendSelectedInstallationMissing.ToString());
        if (installation["availability"]?.GetValue<string>() != "available")
            throw new BackendException("backend-unavailable", Messages.BackendInstallationUnavailable.ToString());
        string executable; string? build = null; string? variant = null;
        if (ownership == "external") executable = Path.GetFullPath(installation["executable"]!.GetValue<string>(), context.Base);
        else
        {
            var selection = ReadSelection(installation);
            // An installed backend from another platform was authorized when it was prepared: warn on every use.
            CheckSelection(selection, hardware, true, warning);
            var directory = context.PathFor(installation["location"]!.GetValue<string>());
            if (!Directory.Exists(directory)) throw new BackendException("backend-installation-absent", Messages.BackendFixedInstallationMissing.ToString());
            foreach (var file in installation["files"]!.AsArray())
            {
                var path = context.PathFor(installation["location"]!.GetValue<string>() + "/" + file!["path"]!.GetValue<string>());
                if (!File.Exists(path) || new FileInfo(path).Length != file["size"]!.GetValue<long>())
                    throw new BackendException("backend-installation-incomplete", Messages.BackendFilesMissingOrSizeChangedNoOther.ToString());
            }
            await ValidateOfficial(directory, selection, cancellation);
            executable = Path.Combine(directory, BackendCatalog.ServerFile(selection.Platform)); build = selection.Release; variant = selection.Variant;
        }
        if (!File.Exists(executable)) throw new BackendException("backend-absent", Messages.BackendExternalExecutableMissingIntervention.ToString());
        return new(resource["resource-id"]!.GetValue<string>(), installation["installation-id"]!.GetValue<string>(), executable, ownership, build, variant);
    }

    private PreparedBackend RegisterExternal(string executable, bool relative)
    {
        if (!File.Exists(executable)) throw new BackendException("backend-absent", Messages.BackendExternalExecutableMissing.ToString());
        EnsureInventory();
        var snapshot = store.Read(); var docs = RecipeRegistry.Next(snapshot);
        var resources = docs[Inventory]["data"]!["resources"]!.AsArray();
        foreach (var old in resources.Where(r => r!["kind"]!.GetValue<string>() == "backend" && r["ownership"]!.GetValue<string>() == "external"))
            foreach (var installed in old!["installations"]!.AsArray())
                if (string.Equals(Path.GetFullPath(installed!["executable"]!.GetValue<string>(), context.Base), executable, StringComparison.OrdinalIgnoreCase))
                {
                    if (installed["integrity-status"]?.GetValue<string>() is "invalid" or "mismatch")
                        throw new BackendException("backend-integrity-invalid", Messages.BackendInvalidIntegrityAtStartup.ToString());
                    if (old["removal-pending"]?.GetValue<bool>() == true || installed["availability"]?.GetValue<string>() != "available")
                        throw new BackendException("backend-unavailable", Messages.BackendExternalInstallationUnavailable.ToString());
                    return new(old["resource-id"]!.GetValue<string>(), installed["installation-id"]!.GetValue<string>(), executable, "external", null, null);
                }
        var resourceId = Guid.NewGuid().ToString("D"); var installationId = Guid.NewGuid().ToString("D");
        resources.Add((JsonNode)new JsonObject { ["resource-id"] = resourceId, ["logical-key"] = "external-" + resourceId,
            ["kind"] = "backend", ["ownership"] = "external", ["installations"] = new JsonArray(new JsonObject {
                ["installation-id"] = installationId, ["executable"] = relative ? Path.GetRelativePath(context.Base, executable) : executable,
                ["availability"] = "available", ["files"] = new JsonArray() }) });
        store.Commit(snapshot.Revision, docs);
        return new(resourceId, installationId, executable, "external", null, null);
    }

    private (JsonNode Resource, JsonNode Installation) FindInstallation(string id)
    {
        foreach (var resource in List())
            foreach (var installation in resource!["installations"]!.AsArray())
                if (installation!["installation-id"]!.GetValue<string>() == id) return (resource, installation);
        throw new BackendException("backend-installation-missing", Messages.BackendThatBackendVersionIsNotInstalled.ToString());
    }
    private static JsonNode Service(Dictionary<string, JsonObject> docs, string id) =>
        docs.TryGetValue(Registry, out var registry) ? registry["data"]!["recipes"]!.AsArray().SelectMany(r => r!["entities"]!.AsArray())
            .SingleOrDefault(e => e!["kind"]!.GetValue<string>() == "service" && e["id"]!.GetValue<string>() == id)
            ?? throw new BackendException("unknown-service", Messages.BackendServiceNotRegisteredInScope.ToString())
            : throw new BackendException("unknown-service", Messages.BackendServiceNotRegisteredInScope.ToString());
    private JsonNode? FindIntent(JsonArray intents, BackendIntent intent, string originBase) => intents.SingleOrDefault(i =>
        JsonNode.DeepEquals(WithoutAlias(i!["intent"]!), (intent with { Name = null }).Document()) && (!context.IsGlobal || intent.Executable is null ||
            string.Equals(i["origin-base"]!.GetValue<string>(), originBase, StringComparison.OrdinalIgnoreCase)));
    private static JsonObject WithoutAlias(JsonNode intent)
    {
        var physical = intent.DeepClone().AsObject(); physical.Remove("name"); return physical;
    }
    private void EnsureInventory()
    {
        var snapshot = store.Read();
        if (snapshot.Documents.ContainsKey(Inventory)) return;
        var docs = RecipeRegistry.Next(snapshot);
        docs[Inventory] = ProjectDocuments.Create("inventory", 1, new JsonObject { ["resources"] = new JsonArray() });
        store.Commit(snapshot.Revision, docs);
    }
    private static BackendDownloadSelection ReadSelection(JsonNode installation) =>
        installation["selection"]!["backendSelection"]!.Deserialize(ContractJsonContext.Default.BackendDownloadSelection)
            ?? throw new BackendException("invalid-selection", Messages.BackendSelectionMissing.ToString());
    // True when this scope already holds that exact selection: it was prepared (and, for another platform, forced) here.
    public bool HasInstallation(BackendDownloadSelection selection) => List().Any(resource =>
        resource!["ownership"]!.GetValue<string>() == "managed" &&
        resource["installations"]!.AsArray().Any(installation => SameSelection(installation!, selection)));
    private static bool SameSelection(JsonNode installation, BackendDownloadSelection selection) =>
        installation["selection"]?["backendSelection"] is { } node &&
        JsonNode.DeepEquals(node, SelectionNode(selection));
    private static JsonNode SelectionNode(BackendDownloadSelection selection) =>
        JsonNode.Parse(JsonSerializer.Serialize(selection, ContractJsonContext.Default.BackendDownloadSelection))!;
    private static async Task<BackendResolution> ResolveOfficial(HardwareContext hardware, string variant, string version, CancellationToken cancellation)
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        return await new OfficialBackendSource(client).ResolveAsync(hardware, variant, version, cancellation);
    }
}
