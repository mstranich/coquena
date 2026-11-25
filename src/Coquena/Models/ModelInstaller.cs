using Coquena.Contracts;
using Coquena.Downloads;
using Coquena.Storage;

namespace Coquena.Models;

public enum ModelInstallStage { AfterMove, AfterIndex, BeforeCleanup, AfterPreparation, AfterPublicationRename }
public sealed record LocalModel(ModelRecord Record, string Availability, bool Changed, string[]? Diagnostics = null);

// Initial acquisition, explicit external transitions and pinned managed upgrades.
public sealed partial class ModelInstaller(Home home, LocalStore? storage = null,
    Func<long>? availableBytes = null, Action<ModelInstallStage>? fault = null)
{
    private readonly LocalStore store = storage ?? new LocalStore(home);
    private readonly ModelPaths paths = new(home);
    private static readonly ContractJsonContext Json = ContractJsonContext.Default;
    public DownloadManager Downloads => new(home, store);
    public ModelUpdater Updates => new(home);
    public ModelRecord AddExternal(string path, string name, bool companion = false) => new ExternalModels(home).Add(path, name, companion);
    public void SaveInformativeMatch(ModelRecord original, InformativeMatch match)
        => new ExternalModels(home).SaveMatch(original, match);
    public LocalModel Refresh(string name, bool companion = false) => new LocalModelMaintenance(home).Refresh(name, companion);
    public Task<ModelRecord> VerifyAsync(string name, bool companion = false, bool setBaseline = false, CancellationToken cancellation = default)
        => new LocalModelMaintenance(home).VerifyAsync(name, companion, setBaseline, cancellation);
    private ModelsDocument Catalog() => store.Read(DocumentKind.Models, Json.ModelsDocument, ContractValidation.Models) ?? new(1, []);
    internal bool IsInstalled(Guid id) => Catalog().Models.Any(m => m.Id == id);
    private OperationDocument Save(OperationDocument value) => store.Update(DocumentKind.Operation,
        Json.OperationDocument, ContractValidation.Operation, _ => value, operation: value.Id);
    private OperationDocument SaveLocked(OperationDocument value) => store.UpdateLocked(DocumentKind.Operation,
        Json.OperationDocument, ContractValidation.Operation, _ => value, operation: value.Id);
    private static void Fail(string code) => throw new DownloadException(code, Messages.ModelUnconfirmedNothingOverwritten.ToString());

    public ModelRecord? ExternalTransition(string name) => Catalog().Models.SingleOrDefault(m =>
        m.Ownership == "external" && m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private ModelRecord NextInstall(OperationDocument operation)
    {
        var plan = operation.ModelInstall!;
        return new(plan.ModelId, operation.Name, operation.ModelSelection!,
            plan.VerifiedFiles!.Select(f => plan.InstallationDirectory is null ? f : f with { LocalPath = f.LocalPath[7..] }).ToArray(),
            plan.ExternalPrevious?.Parameters ?? [], plan.InstallationDirectory,
            CompanionType: ModelRequest.Parse(operation.Name).CompanionType);
    }

    private bool InstallPublished(OperationDocument operation)
    {
        var plan = operation.ModelInstall!;
        var actual = Catalog().Models.SingleOrDefault(m => m.Id == plan.ModelId);
        return actual is { Ownership: "managed" } && (plan.ExternalPrevious is null ||
            plan.VerifiedFiles is not null && Snapshot(actual) == Snapshot(NextInstall(operation)));
    }

    private void CheckExternalCurrent(OperationDocument operation, bool allowPublished = false)
    {
        if (operation.ModelInstall!.ExternalPrevious is not { } previous) return;
        var actual = Catalog().Models.SingleOrDefault(m => m.Id == previous.Id);
        if (actual is null || Snapshot(actual) != Snapshot(previous) && !(allowPublished && InstallPublished(operation)))
            Fail("stale-transition-plan");
        CheckUsage(previous);
    }

    public OperationDocument Create(SelectedModel selected, ModelRecord? externalPrevious = null)
    {
        var request = ModelRequest.Parse(selected.Name);
        var selection = selected.Selection;
        if (selected.CompanionType != request.CompanionType || request.Quantization is null ||
            request.Repository != selection.Repository || !HuggingFaceStore.Hex(selection.Commit, 40)) Fail("invalid-selection");
        ContractValidation.Remote(selection);
        var id = Guid.NewGuid();
        var files = selection.Files.Select((f, i) => new TransferRecord(f.Path, $"downloads/{id:D}/files/{i}.part",
            $"models/{selection.Repository}/{f.Path}", 0, f.Size, f.Identity, null, null, "pending")).ToArray();
        return store.Exclusive(() =>
        {
            var operation = new OperationDocument(1, id, selected.CompanionType is null ? "model" : "companion", selected.Name, selection, null, files,
                "pending", "transfer", DateTimeOffset.UtcNow, null, ModelInstall: new(externalPrevious?.Id ?? Guid.NewGuid(), InstallationDirectory: store.Read(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config)?.ModelsDirectory, ExternalPrevious: externalPrevious));
            ValidatePlan(operation);
            CheckExternalCurrent(operation);
            CheckCollision(operation, Catalog(), allowOwn: false);
            // A persisted plan reserves its name and paths, not a long-lived catalog lease.
            var area = home.PathFor("downloads");
            foreach (var directory in Directory.GetDirectories(area))
            {
                Home.CheckLinks(directory);
                if (!Guid.TryParseExact(Path.GetFileName(directory), "D", out var other)) Fail("invalid-operation-directory");
                var pending = store.Read(DocumentKind.Operation, Json.OperationDocument, ContractValidation.Operation, operation: other);
                if (pending is null) Fail("orphan-operation");
                if ((pending!.ResourceKind is "model" or "companion") && (pending.Name.Equals(operation.Name, StringComparison.OrdinalIgnoreCase) ||
                    pending.Files.Any(f => operation.Files.Any(n => n.DestinationPath.Equals(f.DestinationPath, StringComparison.OrdinalIgnoreCase)))))
                    Fail("model-reserved");
            }
            CheckSpace(operation);
            return store.UpdateLocked(DocumentKind.Operation, Json.OperationDocument, ContractValidation.Operation,
                old => old is null ? operation : throw new DownloadException("already-exists", Messages.ModelGUIDBusy.ToString()), operation: id);
        });
    }

    public void CheckSpace(OperationDocument operation)
    {
        if (operation.ModelInstall is null || operation.Phase is "publishing" or "cleanup") return;
        if (operation.ModelInstall.Previous is not null) { CheckUpgradeSpace(operation); return; }
        decimal required = 0;
        foreach (var f in operation.Files)
            if (f.ExpectedSize is long size) required += Math.Max(0, size - f.ConfirmedBytes);
        // Advisory preflight; unknown totals and competing processes still require handling disk-full.
        var free = availableBytes?.Invoke() ?? new DriveInfo(Path.GetPathRoot(home.Root)!).AvailableFreeSpace;
        if (operation.ModelInstall.ExternalPrevious is not null)
        {
            var targetRequired = operation.Files.Sum(f => (decimal)(f.ExpectedSize ?? 0));
            var root = paths.Root(operation.ModelInstall.InstallationDirectory);
            if (Equal(Path.GetPathRoot(root)!, Path.GetPathRoot(home.Root)!)) required += targetRequired;
            var targetFree = availableBytes?.Invoke() ?? new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
            if (targetRequired + 1048576 > targetFree) Fail("insufficient-space");
        }
        if (required + 1048576 > free) Fail("insufficient-space");
    }

    private void ValidatePlan(OperationDocument operation)
    {
        ContractValidation.Operation(operation);
        var plan = operation.ModelInstall;
        var selection = operation.ModelSelection;
        if (plan is null || selection is null || (operation.ResourceKind is not ("model" or "companion")) || !HuggingFaceStore.Hex(selection.Commit, 40)) Fail("invalid-install-plan");
        var request = ModelRequest.Parse(operation.Name);
        if ((operation.ResourceKind == "companion") != (request.CompanionType is not null) || request.Quantization is null || request.Repository != selection!.Repository) Fail("invalid-install-plan");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < operation.Files.Length; i++)
        {
            var f = operation.Files[i];
            HuggingFaceStore.ValidatePath(f.SourcePath);
            if (!f.SourcePath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ||
                f.PartialPath != $"downloads/{operation.Id:D}/files/{i}.part" ||
                f.DestinationPath != $"models/{selection!.Repository}/{f.SourcePath}" ||
                !paths.Add(this.paths.Destination(operation, f))) Fail("unsafe-install-path");
            _ = home.PathFor(f.PartialPath);
        }
    }

    private void CheckCollision(OperationDocument operation, ModelsDocument catalog, bool allowOwn)
    {
        var plan = operation.ModelInstall!;
        foreach (var record in catalog.Models)
        {
            if (record.Ownership == "external" && record.Id == plan.ExternalPrevious?.Id)
            {
                // External paths must never be destinations, even after consent.
                if (record.Files.Any(f => operation.Files.Any(n => paths.Destination(operation, n).Equals(paths.File(record, f), StringComparison.OrdinalIgnoreCase))))
                    Fail("destination-collision");
                continue;
            }
            if (allowOwn && record.Id == plan.ModelId) continue;
            if (record.Id == plan.ModelId || record.Name.Equals(operation.Name, StringComparison.OrdinalIgnoreCase) ||
                record.Files.Any(f => operation.Files.Any(n => paths.Destination(operation, n).Equals(paths.File(record, f), StringComparison.OrdinalIgnoreCase))))
                Fail("model-collision");
        }
        for (var i = 0; i < operation.Files.Length; i++)
        {
            var target = paths.Destination(operation, operation.Files[i]);
            if ((File.Exists(target) || Directory.Exists(target)) &&
                !(allowOwn && (i < plan.MovedFiles || i == plan.MovingFile))) Fail("destination-collision");
        }
    }

    public LocalModel[] List()
    {
        return Catalog().Models.Select(record =>
        {
            var paths = record.Files.Select(f => this.paths.File(record, f)).ToArray();
            var unit = GgufInspection.InspectPaths(paths);
            var availability = unit.Status switch { "complete" => "available", "incomplete" when paths.Length > 1 => "incomplete",
                "incomplete" or "read-error" => "inaccessible", _ => "invalid" };
            if (record.RemovalPending) availability = "removal-pending";
            var changed = record.Files.Select((f, i) =>
            {
                try
                {
                    var info = new FileInfo(paths[i]);
                    return info.Exists && (record.Ownership == "managed" || f.LastWriteUtc is not null) &&
                        (info.Length != f.Size || f.LastWriteUtc is { } date && info.LastWriteTimeUtc != date.UtcDateTime);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            }).Any(x => x);
            return new LocalModel(record, availability, changed, unit.Diagnostics.Concat(unit.Missing.Select(p => Messages.ModelMissingFile.Format(p))).ToArray());
        }).ToArray();
    }

    public async Task<OperationDocument?> FinalizeAsync(OperationDocument operation, CancellationToken cancellation)
    {
        if (operation.ModelInstall?.Previous is not null) return await FinalizeUpgradeAsync(operation, cancellation);
        ValidatePlan(operation);
        if (operation.Phase == "cleanup") { Cleanup(operation); return null; }
        var recovering = operation.Phase == "publishing";
        var plan = operation.ModelInstall!;
        var handles = new List<FileStream>();
        var prepared = new List<PreparedPublication>();
        try
        {
            // Hold non-writing, delete-shared handles through moves/index publication on Windows.
            // No hash of multi-GB files is performed while holding the home writer lease.
            var actual = new string[operation.Files.Length];
            for (var i = 0; i < operation.Files.Length; i++)
            {
                var f = operation.Files[i];
                var partial = home.PathFor(f.PartialPath); var final = paths.Destination(operation, f);
                var moved = i < plan.MovedFiles || i == plan.MovingFile && File.Exists(final);
                if (File.Exists(final) && File.Exists(partial) && !moved) Fail("destination-collision");
                actual[i] = moved ? final : partial;
                var stream = new FileStream(actual[i], FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                handles.Add(stream);
                if (f.State != "transferred" || stream.Length != f.ConfirmedBytes || f.ExpectedSize is { } size && size != stream.Length ||
                    !FileIntegrity.Comparable(f.LocalIntegrity)) Fail("incomplete-model");
                if (recovering)
                {
                    using var hash = new FileHashSession();
                    await hash.ReadPrefixAsync(stream, stream.Length, cancellation);
                    if (FileIntegrity.Compare(hash.Finish(), f.LocalIntegrity).Status != "verified") Fail("publication-integrity-failed");
                }
                else if (f.VerifiedWriteUtc is null || File.GetLastWriteTimeUtc(actual[i]) != f.VerifiedWriteUtc.Value.UtcDateTime)
                    Fail("partial-changed");
            }
            var logical = operation.Files.Select(f => paths.Destination(operation, f)).ToArray();
            var map = logical.Select((p, i) => (p, actual[i])).ToDictionary(x => x.p, x => x.Item2, StringComparer.Ordinal);
            var unit = GgufInspection.InspectPaths(logical, cancellation, path => map.TryGetValue(path, out var mapped) ? mapped : path);
            if (unit.Status != "complete" || !unit.Expected.SequenceEqual(logical, StringComparer.Ordinal)) Fail("gguf-" + unit.Status);
            cancellation.ThrowIfCancellationRequested();
            // Copy/flush/hash on the destination volume without the home writer.
            // The persisted operation reserves the destination; held handles protect
            // the checked bytes until the short move/index commit below.
            for (var i = 0; i < operation.Files.Length; i++)
                prepared.Add(await PreparePublicationAsync(actual[i], logical[i], operation.Files[i].LocalIntegrity!, operation.Id, cancellation));
            fault?.Invoke(ModelInstallStage.AfterPreparation);
            cancellation.ThrowIfCancellationRequested();
            if (!recovering)
            {
                var verified = operation.Files.Select((f, i) => new InstalledFile(f.SourcePath, f.DestinationPath,
                    f.ConfirmedBytes, f.LocalIntegrity, File.GetLastWriteTimeUtc(actual[i]))).ToArray();
                operation = Save(operation with { Phase = "publishing", ModelInstall = plan with { VerifiedFiles = verified } });
            }
            // Short non-cancellable commit region. Persist each move intent before touching disk.
            operation = store.Exclusive(() =>
            {
                var catalog = Catalog(); plan = operation.ModelInstall!;
                CheckExternalCurrent(operation, allowPublished: true);
                CheckCollision(operation, catalog, allowOwn: true);
                var existing = catalog.Models.SingleOrDefault(m => m.Id == plan.ModelId);
                var next = NextInstall(operation);
                if (existing is not null && existing.Ownership != "external")
                {
                    if (ContractJson.Write(existing, Json.ModelRecord) != ContractJson.Write(next, Json.ModelRecord)) Fail("stale-install-plan");
                }
                else
                {
                    for (var i = plan.MovedFiles; i < operation.Files.Length; i++)
                    {
                        var f = operation.Files[i]; var source = home.PathFor(f.PartialPath); var target = paths.Destination(operation, f);
                        if (plan.MovingFile != i)
                        {
                            if (File.Exists(target) || Directory.Exists(target)) Fail("destination-collision");
                            plan = plan with { MovingFile = i };
                            operation = SaveLocked(operation with { ModelInstall = plan });
                        }
                        if (File.Exists(source))
                        {
                            if (Directory.Exists(target)) Fail("destination-collision");
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            prepared[i].Commit();
                            fault?.Invoke(ModelInstallStage.AfterMove);
                        }
                        else if (!File.Exists(target)) Fail("publication-file-missing");
                        plan = plan with { MovedFiles = i + 1, MovingFile = -1 };
                        operation = SaveLocked(operation with { ModelInstall = plan });
                    }
                    store.UpdateLocked(DocumentKind.Models, Json.ModelsDocument, ContractValidation.Models,
                        _ => new(1, plan.ExternalPrevious is null ? catalog.Models.Append(next).ToArray() :
                            catalog.Models.Select(m => m.Id == plan.ModelId ? next : m).ToArray()));
                    fault?.Invoke(ModelInstallStage.AfterIndex);
                }
                return SaveLocked(operation with { State = "completed", Phase = "cleanup", Diagnostic = "cleanup-pending" });
            });
        }
        finally
        {
            foreach (var file in prepared) file.Dispose();
            foreach (var handle in handles) handle.Dispose();
        }
        Cleanup(operation);
        return null;
    }

    // Indexed units survive cancel. For an interrupted unindexed publication, return only
    // operation-owned, hash-checked files to preparation before generic cleanup can run.
    public async Task<bool> CancelAsync(OperationDocument operation)
    {
        if (operation.ModelInstall?.Previous is not null) return await CancelUpgradeAsync(operation);
        ValidatePlan(operation);
        if (InstallPublished(operation))
        { await FinalizeAsync(operation, CancellationToken.None); return true; }
        var plan = operation.ModelInstall!;
        if (plan.MovedFiles != 0 || plan.MovingFile != -1)
        {
            operation = Save(operation with { State = "failed", Phase = "cancelling-publication", Diagnostic = "cancel-cleanup-pending" });
            var count = Math.Max(plan.MovedFiles, plan.MovingFile + 1);
            for (var i = count - 1; i >= 0; i--)
            {
                var f = operation.Files[i]; var partial = home.PathFor(f.PartialPath); var target = paths.Destination(operation, f);
                var path = File.Exists(target) ? target : partial;
                using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                using var hash = new FileHashSession();
                await hash.ReadPrefixAsync(held, held.Length);
                if (FileIntegrity.Compare(hash.Finish(), f.LocalIntegrity).Status != "verified") Fail("publication-integrity-failed");
                using var prepared = await PreparePublicationAsync(path, partial, f.LocalIntegrity!, operation.Id, CancellationToken.None);
                operation = store.Exclusive(() =>
                {
                    if (InstallPublished(operation)) Fail("stale-cancellation");
                    if (File.Exists(target))
                    {
                        if (Catalog().Models.Any(m => m.Files.Any(n => Equal(paths.File(m, n), target)))) Fail("model-collision");
                        Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
                        prepared.Commit();
                        File.Delete(target);
                    }
                    plan = plan with { MovedFiles = i, MovingFile = -1 };
                    return SaveLocked(operation with { ModelInstall = plan });
                });
            }
            Save(operation with { State = "paused", Phase = "transfer", Diagnostic = null,
                ModelInstall = plan with { VerifiedFiles = null } });
        }
        RemovePublicationTemporaries(operation);
        return false;
    }

    private void RemovePublicationTemporaries(OperationDocument operation)
    {
        foreach (var file in operation.Files)
        {
            foreach (var target in new[] { paths.Destination(operation, file), home.PathFor(file.PartialPath) })
            {
                var temporary = target + $".coquena-{operation.Id:D}.tmp";
                Home.CheckLinks(temporary);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    private sealed class PreparedPublication(string temporary, string target, FileStream held, bool existing, Action afterRename) : IDisposable
    {
        private FileStream? destinationGuard;
        public void Commit()
        {
            Home.CheckLinks(target);
            if (existing)
            {
                if (!File.Exists(target)) Fail("publication-file-missing");
                return;
            }
            // Reject a substituted pathname before moving it. This handle still
            // shares delete so the move can run; a second check below closes the
            // race between this check and File.Move.
            using (var candidate = new FileStream(temporary, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                if (!WindowsFileIdentity.Same(held, candidate)) Fail("publication-file-changed");
            File.Move(temporary, target);
            afterRename();
            // Deny both writes and renames until index publication, then compare
            // the locked destination to the handle whose bytes were hashed.
            destinationGuard = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!WindowsFileIdentity.Same(held, destinationGuard)) Fail("publication-file-changed");
        }
        public void Dispose()
        {
            destinationGuard?.Dispose();
            held.Dispose();
            if (!existing && File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private async Task<PreparedPublication> PreparePublicationAsync(string source, string target, ContentIdentity reference,
        Guid operation, CancellationToken cancellation)
    {
        Home.CheckLinks(source); Home.CheckLinks(target);
        var existing = File.Exists(target);
        var temporary = existing ? target : target + $".coquena-{operation:D}.tmp";
        Home.CheckLinks(temporary);
        FileStream? held = null;
        try
        {
            if (!existing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous);
                using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
                {
                    await input.CopyToAsync(output, cancellation);
                    Durable.Flush(output);
                }
                File.SetLastWriteTimeUtc(temporary, File.GetLastWriteTimeUtc(source));
            }
            held = new FileStream(temporary, FileMode.Open, FileAccess.Read,
                existing ? FileShare.Read : FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous);
            using var hash = new FileHashSession();
            await hash.ReadPrefixAsync(held, held.Length, cancellation);
            if (FileIntegrity.Compare(hash.Finish(), reference).Status != "verified")
                Fail(existing ? "destination-collision" : "copy-verification-failed");
            return new(temporary, target, held, existing, () => fault?.Invoke(ModelInstallStage.AfterPublicationRename));
        }
        catch
        {
            held?.Dispose();
            if (!existing && File.Exists(temporary)) File.Delete(temporary);
            throw;
        }
    }

    private void Cleanup(OperationDocument operation)
    {
        try
        {
            fault?.Invoke(ModelInstallStage.BeforeCleanup);
            RemovePublicationTemporaries(operation);
            DownloadManager.StopMonitor(home, operation.Id);
            store.Exclusive(() =>
            {
                if (!InstallPublished(operation)) Fail("stale-cleanup");
                var relative = $"downloads/{operation.Id:D}"; var area = home.PathFor(relative);
                foreach (var entry in Directory.GetFileSystemEntries(area, "*", SearchOption.AllDirectories)) Home.CheckLinks(entry);
                var files = home.PathFor(relative + "/files");
                if (Directory.Exists(files)) Directory.Delete(files, recursive: true);
                foreach (var request in new[] { "pause.request", "cancel.request" })
                    File.Delete(home.PathFor(relative + "/" + request));
                // Unknown payloads are not silently removed: operation stays cleanup-pending.
                if (Directory.GetFileSystemEntries(area).Any(p => Path.GetFileName(p) is not ("operation.json" or "executor.lock"))) Fail("unknown-preparation-payload");
                store.RecordInstallation(operation.Id);
                File.Delete(home.PathFor(relative + "/operation.json"));
                File.Delete(home.PathFor(relative + "/executor.lock"));
                Directory.Delete(area);
                return 0;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or StorageException or DownloadException)
        {
            Save(operation with { State = "completed", Phase = "cleanup", Diagnostic = "cleanup-pending" });
            throw new DownloadException("cleanup-pending", Messages.ModelPublishedCleanupPending.ToString());
        }
    }
}
