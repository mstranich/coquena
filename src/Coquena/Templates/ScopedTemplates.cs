using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Storage;

namespace Coquena.Templates;

public sealed record PreparedTemplate(string ResourceId, string InstallationId, string EntryPath, JsonObject Resolution);
public sealed record TemplateRemoval(bool Complete, long FreedBytes, string[] Pending);
// A proposal ready to publish: an installation already in the inventory, or a new one
// written to disk whose inventory entry is published together with its bindings.
public sealed record StagedTemplate(PreparedTemplate Prepared, JsonObject? Installation, string? WrittenPath);
public sealed record TemplateCheck(string Status, JsonObject? Proposed, string? ObservedCommit, MessageData? Diagnostic);

// Chat templates share the scope inventory with models and backends (kind
// "template"). A template is one plain text file without shards or GGUF structure.
// Remote templates are copied to .coquena/templates/installations/<id>/; local ones
// stay where the user keeps them.
//
// Each installation keeps the reference it follows (requested revision): a fixed
// commit, a branch or a tag. Two declarations share an installation only when they
// follow the same reference, so sharing bytes never changes what a declaration tracks.
public sealed class ScopedTemplates(ScopeContext context, Action? removalChecked = null)
{
    // Transfer bound for a remote download, the same one that limits the inspection
    // of a remote GGUF header. It is not an availability rule.
    private const string Inventory = "local/inventory.json";
    private readonly ScopeStore store = new(context);

    private static TemplateSourceException Fail(string code, Text? message = null) => new(code, (message ?? Messages.TemplateOperationFailed).ToString());

    public JsonArray List() => new((store.Read().Documents.GetValueOrDefault(Inventory)?["data"]?["resources"]?.AsArray() ?? [])
        .Where(r => r!["kind"]!.GetValue<string>() == "template").Select(r => r!.DeepClone()).ToArray());

    public JsonObject? Find(string name) => List().SingleOrDefault(r =>
        r!["logical-key"]!.GetValue<string>().Equals(name, StringComparison.OrdinalIgnoreCase) ||
        r["resource-id"]!.GetValue<string>() == name)?.AsObject();

    // Absolute path of the file of an installation.
    public string PathOf(JsonNode resource, JsonNode installation)
    {
        var file = installation["files"]!.AsArray().Single()!["path"]!.GetValue<string>();
        return installation["location"] is JsonNode location
            ? context.PathFor(location.GetValue<string>() + "/" + file)
            : Path.GetFullPath(file, context.Base);
    }

    // Available: the file exists and is readable UTF-8, whatever its size. Jinja is never validated.
    public static bool Available(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ValidateText(stream);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DecoderFallbackException) { return false; }
    }

    private static void ValidateText(Stream stream)
    {
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var buffer = new char[8192];
        while (reader.Read(buffer, 0, buffer.Length) != 0) { }
    }

    private static FileStream Scratch() => new(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None,
        65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    public JsonObject Show(string name)
    {
        var resource = Find(name) ?? throw Fail("unknown-template", Messages.TemplateNotFound);
        var installation = resource["installations"]!.AsArray().Last()!;
        var path = PathOf(resource, installation);
        var result = new JsonObject
        {
            ["name"] = resource["logical-key"]!.DeepClone(), ["ownership"] = resource["ownership"]!.DeepClone(),
            ["path"] = path, ["available"] = Available(path) && !Pending(resource)
        };
        if (installation["selection"]?["templateSelection"] is JsonObject selection) result["source"] = selection.DeepClone();
        return result;
    }

    // A local file of the user, registered in place as external.
    public PreparedTemplate AddLocal(string path, string name, string? originBase = null, Func<bool>? confirmReplacement = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(c => char.IsControl(c) || c is '\\' or ':' or '/' or '#' or '?' or '&'))
            throw Fail("invalid-template-name", Messages.TemplateInvalidName);
        originBase = Path.GetFullPath(originBase ?? context.Base);
        var full = Path.GetFullPath(path, originBase);
        if (!Available(full)) throw Fail("template-unavailable", Messages.TemplateUnavailable);
        return Register(full, name, relative: !context.IsGlobal && !Path.IsPathRooted(path) &&
            string.Equals(Path.TrimEndingDirectorySeparator(originBase), context.Base, StringComparison.OrdinalIgnoreCase), strict: true, confirmReplacement);
    }

    // A local file used by a recipe. The registration is shared by path: the same
    // file declared under another key or written directly reuses it.
    public PreparedTemplate RegisterLocal(string fullPath, string name)
    {
        var shared = Find(name) is null ? List().FirstOrDefault(r => r!["ownership"]!.GetValue<string>() == "external" &&
            PathOf(r, r["installations"]!.AsArray().Last()!).Equals(fullPath, StringComparison.OrdinalIgnoreCase)) : null;
        if (shared is not null)
        {
            RejectPending(shared);
            if (!Available(fullPath)) throw Fail("template-unavailable", Messages.TemplateUnavailable);
            return new(shared["resource-id"]!.GetValue<string>(), shared["installations"]!.AsArray().Last()!["installation-id"]!.GetValue<string>(),
                fullPath, new JsonObject { ["origin"] = "external" });
        }
        return Register(fullPath, name, relative: !context.IsGlobal && !Path.GetRelativePath(context.Base, fullPath).StartsWith("..", StringComparison.Ordinal) &&
            !Path.IsPathRooted(Path.GetRelativePath(context.Base, fullPath)), strict: false);
    }

    private PreparedTemplate Register(string full, string name, bool relative, bool strict, Func<bool>? confirmReplacement = null)
    {
        var existing = Find(name);
        if (existing is not null)
        {
            RejectPending(existing);
            if (existing["ownership"]!.GetValue<string>() != "external") throw Fail("template-collision", Messages.TemplateCollision);
            var installation = existing["installations"]!.AsArray().Last()!;
            var currentPath = PathOf(existing, installation);
            if (currentPath.Equals(full, StringComparison.OrdinalIgnoreCase) || context.IsGlobal && !strict)
            {
                if (!Available(currentPath)) throw Fail("template-unavailable", Messages.TemplateUnavailable);
                return new(existing["resource-id"]!.GetValue<string>(), installation["installation-id"]!.GetValue<string>(), currentPath, new JsonObject { ["origin"] = "external" });
            }
        }
        if (!Available(full)) throw Fail("template-unavailable", Messages.TemplateUnavailable);
        if (strict && List().Any(r => r!["ownership"]!.GetValue<string>() == "external" &&
            !r["logical-key"]!.GetValue<string>().Equals(name, StringComparison.OrdinalIgnoreCase) &&
            r["installations"]!.AsArray().Any(i => PathOf(r, i!).Equals(full, StringComparison.OrdinalIgnoreCase))))
            throw Fail("template-collision", Messages.TemplateCollision);
        var info = new FileInfo(full);
        var installationNode = new JsonObject
        {
            ["installation-id"] = ProjectDocuments.Id(), ["external"] = true, ["origin"] = "explicit", ["protected"] = true,
            ["files"] = new JsonArray((JsonNode)new JsonObject { ["path"] = relative ? Path.GetRelativePath(context.Base, full) : full,
                ["size"] = info.Length, ["last-write-utc"] = info.LastWriteTimeUtc.Ticks })
        };
        string resource;
        if (existing is null) resource = Add(name, "external", installationNode);
        else
        {
            if (strict && confirmReplacement?.Invoke() != true) throw new TemplateSourceException("confirmation-required", Messages.TemplateReplaceNeedsYes.Format(name));
            resource = existing["resource-id"]!.GetValue<string>();
            var snapshot = store.Read();
            var docs = RecipeRegistry.Next(snapshot);
            var current = docs[Inventory]["data"]!["resources"]!.AsArray().SingleOrDefault(r => r!["resource-id"]!.GetValue<string>() == resource);
            if (!JsonNode.DeepEquals(current, existing)) throw Fail("template-collision", Messages.TemplateCollision);
            AddInstallation(docs, resource, installationNode);
            if (strict && context.IsGlobal && docs.GetValueOrDefault("local/recipes.json")?["data"]?["import-resolutions"] is JsonObject imported)
                foreach (var binding in imported.Select(p => p.Value).Where(r => r?["resource-id"]?.GetValue<string>() == resource))
                    binding!["installation-id"] = installationNode["installation-id"]!.DeepClone();
            store.Commit(snapshot.Revision, docs);
        }
        return new(resource, installationNode["installation-id"]!.GetValue<string>(), full, new JsonObject { ["origin"] = "external" });
    }

    // A remote template. An exact previous resolution is reused without querying the
    // origin; otherwise an installation that follows the same reference is used, and
    // only a missing one is downloaded.
    public async Task<PreparedTemplate> PrepareRemoteAsync(TemplateSource source, HuggingFaceStore remote, JsonObject? exact = null,
        bool latest = false, bool explicitRequest = false, CancellationToken cancellation = default)
    {
        if (source.Origin == TemplateOrigin.Local) throw Fail("invalid-template-source", Messages.TemplateInvalidSource);
        var name = source.Canonical;
        var existing = Find(name);
        if (existing is not null && existing["ownership"]!.GetValue<string>() != "managed") throw Fail("template-collision", Messages.TemplateCollision);
        if (existing is not null) RejectPending(existing);
        var exactSha = exact?["artifacts"]?[0]?["identity"]?["value"]?.GetValue<string>();
        var pinned = exact?["selection"] as JsonObject;
        if (existing is not null && !latest)
        {
            var installations = existing["installations"]!.AsArray();
            var installation = exactSha is not null
                ? installations.LastOrDefault(i => Sha(i!) == exactSha &&
                    JsonNode.DeepEquals(i!["selection"]?["templateSelection"], pinned) && Available(PathOf(existing, i!)))
                : source.Origin == TemplateOrigin.Url ? installations.LastOrDefault()
                : source.Revision is { } revision ? installations.LastOrDefault(i => Requested(i!) == revision)
                : TemplateSource.DefaultRevisions.Select(r => installations.LastOrDefault(i => Requested(i!) == r)).FirstOrDefault(i => i is not null);
            if (installation is not null)
            {
                var path = PathOf(existing, installation);
                if (!Available(path)) throw Fail("template-unavailable", Messages.TemplateUnavailable);
                if (explicitRequest) Protect(existing, installation);
                return new(existing["resource-id"]!.GetValue<string>(), installation["installation-id"]!.GetValue<string>(), path, Resolution(installation));
            }
        }
        using var content = Scratch();
        var (selection, fileName) = await FetchAsync(pinned is null ? source : SourceOf(pinned), remote, content, pinned, cancellation);
        if (exactSha is not null && selection["sha256"]!.GetValue<string>() != exactSha)
            throw Fail("resource-content-conflict", Messages.TemplateContentChanged);
        var reuse = Reusable(existing, selection);
        if (reuse is not null)
        {
            if (explicitRequest) Protect(existing!, reuse);
            return new(existing!["resource-id"]!.GetValue<string>(), reuse["installation-id"]!.GetValue<string>(), PathOf(existing, reuse), Resolution(reuse));
        }
        var (installationNode, written) = Write(content, selection, fileName, explicitRequest);
        try
        {
            string resourceId;
            if (existing is null) resourceId = Add(name, "managed", installationNode);
            else
            {
                resourceId = existing["resource-id"]!.GetValue<string>();
                var snapshot = store.Read(); var docs = RecipeRegistry.Next(snapshot);
                AddInstallation(docs, resourceId, installationNode);
                store.Commit(snapshot.Revision, docs);
            }
            return new(resourceId, installationNode["installation-id"]!.GetValue<string>(), written, Resolution(installationNode));
        }
        catch { DiscardUnpublished(installationNode["installation-id"]!.GetValue<string>(), written); throw; }
    }

    // Queries the origin without installing: the selection that a download would use now.
    // A pinned selection reads its exact commit. Without rev, main and then master are tried.
    private static async Task<(JsonObject Selection, string FileName)> FetchAsync(TemplateSource source, HuggingFaceStore remote, Stream content,
        JsonObject? pinned = null, CancellationToken cancellation = default)
    {
        var selection = new JsonObject();
        string fileName;
        if (source.Origin == TemplateOrigin.HuggingFace)
        {
            RepositoryRevision? revision = null;
            if (pinned?["commit"]?.GetValue<string>() is { } commit)
                revision = new(source.Repository!, pinned["requested-revision"]?.GetValue<string>() ?? "main", commit);
            else
                foreach (var candidate in source.Revision is { } fixedRevision ? [fixedRevision] : TemplateSource.DefaultRevisions)
                {
                    try { revision = await remote.ResolveAsync(source.Repository!, candidate, cancellation); break; }
                    catch (ModelSourceException e) when (e.Code == "revision-not-found")
                    {
                        if (source.Revision is not null) throw Fail("template-revision-not-found", Messages.TemplateRevisionNotFound);
                        if (candidate == TemplateSource.DefaultRevisions[^1]) throw Fail("template-revision-not-found", Messages.TemplateDefaultRevisionsMissing);
                    }
                }
            try { await remote.CopyFileAsync(revision!, source.RepositoryFile, content, cancellation); }
            catch (ModelSourceException e) when (e.Code is "file-not-found" or "repository-unavailable")
            { throw Fail("template-file-not-found", Messages.TemplateFileNotFound); }
            selection["origin"] = "hugging-face"; selection["repository"] = source.Repository; selection["file"] = source.RepositoryFile;
            selection["requested-revision"] = revision!.RequestedRevision; selection["commit"] = revision.Commit;
            fileName = Path.GetFileName(source.RepositoryFile);
        }
        else
        {
            await remote.CopyUrlAsync(new Uri(source.Url!), content, cancellation);
            selection["origin"] = "url"; selection["url"] = source.Url;
            var segment = Path.GetFileName(new Uri(source.Url!).AbsolutePath);
            fileName = string.IsNullOrEmpty(segment) || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "template.jinja" : segment;
        }
        content.Position = 0;
        try { ValidateText(content); }
        catch (DecoderFallbackException) { throw Fail("template-not-text", Messages.TemplateNotText); }
        content.Position = 0;
        selection["sha256"] = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellation));
        content.Position = 0;
        return (selection, fileName);
    }

    // Queries the origin of an installation, following its own reference. Metadata only:
    // nothing is installed. The same bytes at a newer commit are unchanged; a file that
    // disappeared is looked for by content, as with models, and only a single match is proposed.
    public static async Task<TemplateCheck> CheckAsync(JsonObject current, string localPath, HuggingFaceStore remote, CancellationToken cancellation = default)
    {
        var source = SourceOf(current);
        var sha = current["sha256"]!.GetValue<string>();
        using var content = Scratch();
        if (source.Origin == TemplateOrigin.Url)
        {
            var (observed, _) = await FetchAsync(source, remote, content, cancellation: cancellation);
            return observed["sha256"]!.GetValue<string>() == sha ? new("unchanged", null, null, null) : new("update-available", observed, null, null);
        }
        RepositoryRevision revision;
        try { revision = await remote.ResolveAsync(source.Repository!, source.Revision!, cancellation); }
        catch (ModelSourceException e) when (e.Code == "revision-not-found")
        { return new("intervention-required", null, null, Messages.TemplateFollowedRevisionMissing.Data(source.Revision)); }
        var pinned = new JsonObject { ["requested-revision"] = revision.RequestedRevision, ["commit"] = revision.Commit };
        try
        {
            var (observed, _) = await FetchAsync(source, remote, content, pinned, cancellation);
            return observed["sha256"]!.GetValue<string>() == sha
                ? new("unchanged", null, revision.Commit, null) : new("update-available", observed, revision.Commit, null);
        }
        catch (TemplateSourceException e) when (e.Code == "template-file-not-found")
        {
            string blob;
            long size;
            try
            {
                using var local = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                size = local.Length;
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(local, cancellation)) != sha)
                    return new("intervention-required", null, revision.Commit, Messages.TemplateFileMoved.Data());
                local.Position = 0;
                blob = await GitBlobAsync(local, cancellation);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return new("intervention-required", null, revision.Commit, Messages.TemplateFileMoved.Data()); }
            var inventory = await remote.InventoryAsync(revision, cancellation);
            var matches = inventory.Files.Where(f => f.Size == size &&
                (f.LfsSha256 is { } lfs ? lfs == sha : f.GitOid == blob)).ToArray();
            if (matches.Length != 1) return new("intervention-required", null, revision.Commit, Messages.TemplateFileMoved.Data());
            var moved = current.DeepClone().AsObject();
            moved["file"] = matches[0].Path; moved["commit"] = revision.Commit;
            return new("update-available", moved, revision.Commit, Messages.TemplateRelocated.Data(matches[0].Path));
        }
    }

    internal static TemplateSource SourceOf(JsonObject selection) => selection["origin"]!.GetValue<string>() == "url"
        ? new(TemplateOrigin.Url, Url: selection["url"]!.GetValue<string>())
        : new(TemplateOrigin.HuggingFace, selection["repository"]!.GetValue<string>(), selection["file"]!.GetValue<string>(),
            selection["requested-revision"]!.GetValue<string>());

    // Prepares exactly the proposed selection of an update plan (same commit and bytes)
    // without publishing it: upgrade publishes every proposal of its set together.
    public async Task<StagedTemplate> StageProposedAsync(string name, JsonObject proposed, HuggingFaceStore remote, CancellationToken cancellation = default)
    {
        var existing = Find(name) ?? throw Fail("unknown-template", Messages.TemplateNotFound);
        RejectPending(existing);
        var expected = proposed["sha256"]!.GetValue<string>();
        var reuse = existing["installations"]!.AsArray().LastOrDefault(i => Sha(i!) == expected &&
            JsonNode.DeepEquals(i!["selection"]?["templateSelection"], proposed));
        if (reuse is not null && Available(PathOf(existing, reuse)))
            return new(new(existing["resource-id"]!.GetValue<string>(), reuse["installation-id"]!.GetValue<string>(), PathOf(existing, reuse), Resolution(reuse)), null, null);
        using var content = Scratch();
        var (selection, fileName) = await FetchAsync(SourceOf(proposed), remote, content, proposed["commit"] is null ? null : proposed, cancellation);
        if (selection["sha256"]!.GetValue<string>() != expected) throw Fail("resource-content-conflict", Messages.TemplateContentChanged);
        var (installation, written) = Write(content, selection, fileName, false);
        return new(new(existing["resource-id"]!.GetValue<string>(), installation["installation-id"]!.GetValue<string>(), written, Resolution(installation)),
            installation, written);
    }

    // Adds a staged installation to the inventory documents of a joint publication.
    internal static void Publish(Dictionary<string, JsonObject> docs, StagedTemplate staged)
    {
        var resource = docs.GetValueOrDefault(Inventory)?["data"]?["resources"]?.AsArray()
            .SingleOrDefault(r => r!["resource-id"]!.GetValue<string>() == staged.Prepared.ResourceId);
        if (resource is null || resource["ownership"]!.GetValue<string>() != "managed" || Pending(resource) ||
            staged.Installation is null && !resource["installations"]!.AsArray().Any(i => i!["installation-id"]!.GetValue<string>() == staged.Prepared.InstallationId))
            throw new StorageException("resource-ownership-conflict", Messages.ProjectProposedRevisionRejected.ToString());
        if (staged.Installation is not null) resource["installations"]!.AsArray().Add(staged.Installation.DeepClone());
    }

    // Deletes the file of a staged installation only when the inventory does not contain it.
    // A commit that failed after its decision is completed on the next read and keeps the file.
    public void DiscardUnpublished(StagedTemplate staged)
    {
        if (staged.Installation is not null && staged.WrittenPath is { } path) DiscardUnpublished(staged.Prepared.InstallationId, path);
    }

    private void DiscardUnpublished(string installationId, string path)
    {
        JsonArray resources;
        try { resources = store.Read().Documents.GetValueOrDefault(Inventory)?["data"]?["resources"] as JsonArray ?? []; }
        catch (Exception e) when (e is StorageException or IOException or UnauthorizedAccessException) { return; }
        if (resources.Any(r => r!["installations"]!.AsArray().Any(i => i!["installation-id"]!.GetValue<string>() == installationId))) return;
        Discard(path);
    }

    private static void Discard(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            var folder = Path.GetDirectoryName(path)!;
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string? Requested(JsonNode installation) => installation["selection"]?["templateSelection"]?["requested-revision"]?.GetValue<string>();
    private static string? Sha(JsonNode installation) => installation["files"]?[0]?["sha256"]?.GetValue<string>();
    private static bool Pending(JsonNode resource) => resource["removal-pending"]?.GetValue<bool>() == true;
    private static void RejectPending(JsonNode resource) { if (Pending(resource)) throw Fail("removal-pending", Messages.TemplateRemovalPending); }

    // The same reference, commit and bytes reuse one physical copy.
    private JsonNode? Reusable(JsonObject? existing, JsonObject selection) =>
        existing?["installations"]!.AsArray().LastOrDefault(i => Sha(i!) == selection["sha256"]!.GetValue<string>() &&
            i!["selection"]?["templateSelection"]?["commit"]?.GetValue<string>() == selection["commit"]?.GetValue<string>() &&
            Requested(i) == selection["requested-revision"]?.GetValue<string>() && Available(PathOf(existing, i)));

    // An explicit download is kept by cleanup, like an explicit model download.
    private void Protect(JsonNode resource, JsonNode installation)
    {
        if (installation["protected"]?.GetValue<bool>() == true) return;
        var snapshot = store.Read(); var docs = RecipeRegistry.Next(snapshot);
        var current = docs[Inventory]["data"]!["resources"]!.AsArray().Single(r => r!["resource-id"]!.GetValue<string>() == resource["resource-id"]!.GetValue<string>())!
            ["installations"]!.AsArray().Single(i => i!["installation-id"]!.GetValue<string>() == installation["installation-id"]!.GetValue<string>())!;
        current["protected"] = true; current["origin"] = "explicit";
        store.Commit(snapshot.Revision, docs);
    }

    // Writes a new physical copy. Its inventory entry is committed by the caller.
    private (JsonObject Installation, string Path) Write(Stream content, JsonObject selection, string fileName, bool explicitRequest)
    {
        var installationId = ProjectDocuments.Id();
        var location = "templates/installations/" + installationId;
        var path = context.PathFor(location + "/" + fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            content.CopyTo(destination);
        }
        catch { Discard(path); throw; }
        var physical = PhysicalDirectory.Read(path);
        var sha = selection["sha256"]!.GetValue<string>();
        var installation = new JsonObject
        {
            ["installation-id"] = installationId, ["origin"] = explicitRequest ? "explicit" : "automatic", ["protected"] = explicitRequest, ["location"] = location,
            ["files"] = new JsonArray((JsonNode)new JsonObject { ["path"] = fileName, ["size"] = content.Length, ["sha256"] = sha,
                ["integrity"] = new JsonObject { ["algorithm"] = "sha256", ["domain"] = "file-bytes", ["value"] = sha },
                ["volume"] = physical.Volume, ["file-id"] = physical.FileId }),
            ["selection"] = new JsonObject { ["templateSelection"] = selection.DeepClone() }
        };
        return (installation, path);
    }

    private static void AddInstallation(Dictionary<string, JsonObject> docs, string resourceId, JsonObject installation)
    {
        var current = docs[Inventory]["data"]!["resources"]!.AsArray().Single(r => r!["resource-id"]!.GetValue<string>() == resourceId)!;
        RejectPending(current);
        current["installations"]!.AsArray().Add((JsonNode)installation.DeepClone());
    }

    private string Add(string name, string ownership, JsonObject installation)
    {
        var snapshot = store.Read();
        var docs = RecipeRegistry.Next(snapshot);
        if (!docs.ContainsKey(Inventory)) docs[Inventory] = ProjectDocuments.Create("inventory", 1, new JsonObject { ["resources"] = new JsonArray() });
        var resources = docs[Inventory]["data"]!["resources"]!.AsArray();
        if (resources.Any(r => r!["kind"]!.GetValue<string>() == "template" && r["logical-key"]!.GetValue<string>().Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw Fail("template-collision", Messages.TemplateCollision);
        var resourceId = ProjectDocuments.Id();
        resources.Add((JsonNode)new JsonObject
        {
            ["resource-id"] = resourceId, ["logical-key"] = name, ["kind"] = "template", ["ownership"] = ownership,
            ["installations"] = new JsonArray((JsonNode)installation.DeepClone())
        });
        store.Commit(snapshot.Revision, docs);
        return resourceId;
    }

    internal static JsonObject Resolution(JsonNode installation)
    {
        var selection = installation["selection"]!["templateSelection"]!;
        var file = installation["files"]![0]!;
        return new JsonObject
        {
            ["origin"] = selection["origin"]!.DeepClone(), ["name"] = null, ["selection"] = selection.DeepClone(),
            ["artifacts"] = new JsonArray((JsonNode)new JsonObject { ["path"] = file["path"]!.DeepClone(), ["size"] = file["size"]!.DeepClone(),
                ["identity"] = new JsonObject { ["algorithm"] = "sha256", ["value"] = file["sha256"]!.DeepClone() } })
        };
    }

    // Like model removal: usage is checked and the withdrawal is persisted against the
    // same snapshot before any file is deleted, so a concurrent publication either
    // commits first (and the withdrawal is refused) or sees the pending withdrawal.
    public TemplateRemoval Remove(string name, Action<JsonObject>? checkDefinitions = null)
    {
        var resourceId = (Find(name) ?? throw Fail("unknown-template", Messages.TemplateNotFound))["resource-id"]!.GetValue<string>();
        var snapshot = store.Read(); var docs = RecipeRegistry.Next(snapshot);
        var resource = docs[Inventory]["data"]!["resources"]!.AsArray().SingleOrDefault(r => r!["resource-id"]!.GetValue<string>() == resourceId)
            ?? throw Fail("unknown-template", Messages.TemplateNotFound);
        var identities = new[] { resourceId }.Concat(resource["installations"]!.AsArray().Select(i => i!["installation-id"]!.GetValue<string>())).ToArray();
        foreach (var active in snapshot.ProtectedRuntimeDocuments())
            if (identities.Any(id => Contains(active, id))) throw Fail("resource-in-use", Messages.TemplateInUse);
        if (snapshot.Documents.TryGetValue("local/combinations.json", out var combinations) && identities.Any(id => Contains(combinations, id)))
            throw Fail("resource-in-use", Messages.TemplateInUse);
        if (snapshot.Documents.TryGetValue("local/recipes.json", out var registry))
        {
            foreach (var recipe in registry["data"]!["recipes"]!.AsArray())
                foreach (var key in new[] { "publication", "publications", "publication-operation", "publication-previous" })
                    if (recipe![key] is JsonNode publication && identities.Any(id => Contains(publication, id))) throw Fail("resource-in-use", Messages.TemplateInUse);
            if (identities.Any(id => Contains(registry, id)) &&
                registry["data"]!["recipes"]!.AsArray().SelectMany(r => r!["entities"]!.AsArray()).Any(e => e!["instance"] is not null))
                throw Fail("resource-in-use", Messages.TemplateInUse);
        }
        checkDefinitions?.Invoke(resource.AsObject());
        removalChecked?.Invoke();
        resource["removal-pending"] = true;
        store.Commit(snapshot.Revision, docs);
        long freed = 0; var pending = new List<string>();
        if (resource["ownership"]!.GetValue<string>() == "managed")
            foreach (var installation in resource["installations"]!.AsArray())
            {
                var file = installation!["files"]![0]!;
                var path = PathOf(resource, installation);
                try
                {
                    if (File.Exists(path))
                        freed += PhysicalDirectory.DeleteOwnedFile(path, file["volume"]!.GetValue<string>(), file["file-id"]!.GetValue<string>());
                    var folder = Path.GetDirectoryName(path)!;
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or StorageException)
                { pending.Add(path + ": " + (e is StorageException s ? s.Code : "delete-failed")); }
            }
        var current = store.Read(); docs = RecipeRegistry.Next(current);
        var resources = docs[Inventory]["data"]!["resources"]!.AsArray();
        var entry = resources.Single(r => r!["resource-id"]!.GetValue<string>() == resourceId)!;
        if (pending.Count == 0) resources.Remove(entry);
        else entry["removal-diagnostics"] = new JsonArray(pending.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray());
        store.Commit(current.Revision, docs);
        return new(pending.Count == 0, freed, pending.ToArray());
    }

    // Git blob identity of the bytes: the domain Hugging Face reports for files outside LFS.
    private static async Task<string> GitBlobAsync(Stream stream, CancellationToken cancellation)
    {
        var header = Encoding.ASCII.GetBytes("blob " + stream.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        hash.AppendData(header);
        var buffer = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellation)) > 0) hash.AppendData(buffer.AsSpan(0, read));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static bool Contains(JsonNode? node, string id) => node switch
    {
        JsonObject obj => obj.Any(p => Contains(p.Value, id)), JsonArray array => array.Any(p => Contains(p, id)),
        JsonValue value => value.TryGetValue<string>(out var text) && text == id, _ => false
    };
}
