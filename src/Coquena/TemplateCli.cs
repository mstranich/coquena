using System.Text.Json.Nodes;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;
using Coquena.Templates;

namespace Coquena;

// template list|show|add|download|remove|extract. A template is one plain text
// file and participates in the general recipe verification.
public static class TemplateCli
{
    public static int Run(string[] args, TextWriter output, TextWriter error, HuggingFaceStore? source = null,
        TextReader? input = null, bool? interactive = null, RemoteGgufInspector? inspector = null)
    {
        if (args.Length == 0) { output.WriteLine(Messages.TemplateUsage); return 0; }
        var action = args[0];
        if (action is not ("list" or "show" or "add" or "download" or "remove" or "extract")) return Invalid(error);
        var global = false; var json = false; var yes = false; string? basePath = null, name = null;
        var files = new List<string>(); var env = new List<string>(); var values = new List<string>(); var seen = new HashSet<string>();
        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i] switch { "-g" => "--global", "-f" => "--file", "-y" => "--yes", _ => args[i] };
            if (option is "--global" or "--json" or "--yes")
            {
                if (!seen.Add(option)) return Invalid(error);
                if (option == "--global") global = true; else if (option == "--json") json = true; else yes = true;
            }
            else if (option is "--base" or "--file" or "--env-file" or "--name")
            {
                if (++i == args.Length || option is "--base" or "--name" && !seen.Add(option)) return Invalid(error);
                if (option == "--base") basePath = args[i]; else if (option == "--name") name = args[i]; else if (option == "--file") files.Add(args[i]); else env.Add(args[i]);
            }
            else if (!option.StartsWith('-')) values.Add(option);
            else return Invalid(error);
        }
        var expected = action switch { "list" => 0, "extract" => 2, _ => 1 };
        if (values.Count != expected || global && (basePath is not null || files.Count > 0 || env.Count > 0) ||
            (action == "add") != (name is not null) || yes && action is not ("extract" or "add")) return Invalid(error);
        try
        {
            var selection = global ? null : new RecipeSelection(Environment.CurrentDirectory, files, basePath, env);
            var context = global ? ScopeContext.Global(Home.Resolve()) : ScopeContext.Project(selection!.Files[0], selection.Base);
            var templates = new ScopedTemplates(context);
            switch (action)
            {
                case "list":
                {
                    var items = new JsonArray(templates.List().Select(r => (JsonNode?)Summary(templates, r!)).ToArray());
                    if (json) output.WriteLine(items.ToJsonString());
                    else if (items.Count == 0) output.WriteLine(Messages.TemplateNoneRegistered);
                    else foreach (var item in items)
                        output.WriteLine($"{item!["name"]}  {item["ownership"]}  {(item["available"]!.GetValue<bool>() ? Messages.TemplateAvailableLabel : Messages.TemplateUnavailableLabel)}  {item["path"]}");
                    return 0;
                }
                case "show":
                {
                    var shown = templates.Show(values[0]);
                    if (json) { output.WriteLine(shown.ToJsonString()); return 0; }
                    output.WriteLine(Messages.TemplateShowName.Format(shown["name"]!.GetValue<string>()));
                    output.WriteLine(Messages.TemplateShowOrigin.Format(Origin(shown)));
                    if (shown["source"]?["commit"] is { } commit) output.WriteLine(Messages.TemplateShowRevision.Format(commit.GetValue<string>()));
                    if (shown["source"]?["sha256"] is { } sha) output.WriteLine(Messages.TemplateShowHash.Format(sha.GetValue<string>()));
                    output.WriteLine(Messages.TemplateShowPath.Format(shown["path"]!.GetValue<string>()));
                    output.WriteLine(shown["available"]!.GetValue<bool>() ? Messages.TemplateAvailableLabel : Messages.TemplateUnavailableLabel);
                    return 0;
                }
                case "add":
                {
                    var added = templates.AddLocal(values[0], name!, confirmReplacement: () =>
                    {
                        if (yes) return true;
                        if (!(interactive ?? !Console.IsInputRedirected)) return false;
                        (json ? error : output).Write(Messages.TemplateReplaceQuestion.Format(name!) + " ");
                        return Messages.IsYes((input ?? Console.In).ReadLine());
                    });
                    if (json) output.WriteLine(new JsonObject { ["resource-id"] = added.ResourceId, ["path"] = added.EntryPath, ["ownership"] = "external" }.ToJsonString());
                    else output.WriteLine(Messages.TemplateAdded.Format(name!, added.EntryPath));
                    return 0;
                }
                case "download":
                {
                    var origin = TemplateSource.ParseShort(values[0]);
                    using var client = source is null ? HuggingFaceStore.CreateClient() : null;
                    var prepared = templates.PrepareRemoteAsync(origin, source ?? new(client!), explicitRequest: true).GetAwaiter().GetResult();
                    if (json) output.WriteLine(new JsonObject { ["resource-id"] = prepared.ResourceId, ["path"] = prepared.EntryPath,
                        ["source"] = prepared.Resolution["selection"]!.DeepClone() }.ToJsonString());
                    else output.WriteLine(Messages.TemplateDownloaded.Format(origin.Canonical, prepared.EntryPath));
                    return 0;
                }
                case "remove":
                {
                    var removal = templates.Remove(values[0], resource => CheckRemovalDefinitions(context, selection, templates, resource, error));
                    if (json) output.WriteLine(new JsonObject { ["complete"] = removal.Complete, ["freed-bytes"] = removal.FreedBytes,
                        ["pending"] = new JsonArray(removal.Pending.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()) }.ToJsonString());
                    else if (removal.Complete) output.WriteLine(Messages.TemplateRemoved.Format(values[0]));
                    else foreach (var pending in removal.Pending) error.WriteLine(pending);
                    return removal.Complete ? 0 : 1;
                }
                default:
                    return Extract(context, values[0], values[1], yes, json, output, error, input ?? Console.In, interactive ?? !Console.IsInputRedirected, source, inspector);
            }
        }
        catch (Exception e) when (e is TemplateSourceException or ModelSourceException or RecipeException or StorageException or GgufException or IOException or
            UnauthorizedAccessException or ArgumentException or HttpRequestException or OperationCanceledException)
        {
            var code = e switch { TemplateSourceException t => t.Code, ModelSourceException m => m.Code, RecipeException r => r.Code,
                StorageException s => s.Code, GgufException g => "gguf-" + g.Code, ArgumentException => "invalid-arguments",
                HttpRequestException => "remote-unavailable", OperationCanceledException => "cancelled", _ => "io-error" };
            error.WriteLine(Messages.Error(code, e.Message));
            return 1;
        }
    }

    internal static void CheckRemovalDefinitions(ScopeContext context, RecipeSelection? selected, ScopedTemplates templates, JsonObject resource, TextWriter error)
    {
        var store = new ScopeStore(context);
        var selections = new List<RecipeSelection>();
        if (selected is not null)
        {
            if (selected.Files.Any(File.Exists)) selections.Add(selected);
            selections.AddRange(new RecipeRegistry(store).Recipes().Select(recipe => new RecipeSelection(context.Base, recipe.Files, context.Base)));
        }
        else selections.AddRange(UpdateCli.GlobalSelections(context));
        var name = resource["logical-key"]!.GetValue<string>();
        var paths = resource["installations"]!.AsArray().Select(i => templates.PathOf(resource, i!)).ToHashSet(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var selection in selections.DistinctBy(s => string.Join('\n', s.Files.Concat(s.EnvFiles))))
        {
            PreparationRequest[] requests;
            try
            {
                var recipe = RecipeReader.Read(selection);
                requests = CombinationPreparation.Requests(recipe, ArgumentValidation.Validate(recipe), includeDisabled: true)
                    .Where(r => r.Kind == "template").ToArray();
            }
            catch (Exception e) when (e is RecipeException or StorageException or IOException or UnauthorizedAccessException)
            {
                error.WriteLine(Messages.OutputWarning.Format("recipe-not-checked", string.Join(", ", selection.Files)));
                continue;
            }
            foreach (var request in requests)
            {
                var source = request.Reference?.Local == true
                    ? new TemplateSource(TemplateOrigin.Local, LocalPath: request.Intent.Text)
                    : TemplateSource.FromRecipe(request.Intent);
                if (source.Origin == TemplateOrigin.Local
                    ? name.Equals(request.Key, StringComparison.OrdinalIgnoreCase) || paths.Contains(selection.ResolvePath(source.LocalPath!))
                    : name.Equals(source.Canonical, StringComparison.OrdinalIgnoreCase))
                    throw new TemplateSourceException("resource-in-use", Messages.TemplateInUse.ToString());
            }
        }
    }

    // Copies the embedded template to a file the user edits; it stays outside management.
    // A GGUF path or an available model of the scope is read locally. Otherwise the selector
    // is resolved like a download and only the remote header is read, never the weights.
    private static int Extract(ScopeContext context, string model, string target, bool yes, bool json, TextWriter output, TextWriter error,
        TextReader input, bool interactive, HuggingFaceStore? source, RemoteGgufInspector? inspector)
    {
        using var client = source is null ? HuggingFaceStore.CreateClient() : null;
        using var ownInspector = inspector is null ? new RemoteGgufInspector() : null;
        var (template, cancelled) = ReadEmbedded(context, model, new Interaction(output, input, interactive),
            source ?? new(client!), inspector ?? ownInspector!);
        if (cancelled) { output.WriteLine(Messages.ModelSelectionCancelled); return 1; }
        if (template is null) { error.WriteLine(Messages.Error("template-not-embedded", Messages.TemplateNotEmbedded)); return 1; }
        var destination = Path.GetFullPath(target);
        if (File.Exists(destination) && !yes)
        {
            if (!interactive) { error.WriteLine(Messages.Error("confirmation-required", Messages.TemplateReplaceNeedsYes.Format(target))); return 1; }
            output.Write(Messages.TemplateReplaceQuestion.Format(target) + " ");
            if (!Messages.IsYes(input.ReadLine())) { output.WriteLine(Messages.TemplateReplaceCancelled); return 1; }
        }
        WriteExtracted(destination, template);
        if (json) output.WriteLine(new JsonObject { ["path"] = destination, ["bytes"] = new FileInfo(destination).Length }.ToJsonString());
        else output.WriteLine(Messages.TemplateExtracted.Format(destination));
        return 0;
    }

    internal static void WriteExtracted(string destination, string template) =>
        File.WriteAllText(destination, template, new System.Text.UTF8Encoding(false));

    // The embedded template of a GGUF path or a model selector, shared with the TUI.
    internal static (string? Template, bool Cancelled) ReadEmbedded(ScopeContext context, string model,
        IModelSelectionInteraction interaction, HuggingFaceStore source, RemoteGgufInspector inspector)
    {
        string? path = File.Exists(model) ? Path.GetFullPath(model) : null;
        // A value written as a path never becomes a remote selector.
        if (path is null && (TemplateSource.IsExplicitLocal(model) || model.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)))
            throw new TemplateSourceException("gguf-not-found", Messages.TemplateGgufNotFound.Format(model));
        if (path is null)
        {
            try { path = new ScopedModels(context).ResolveReference(new("model", model, model.Contains(':'))); }
            catch (ModelSourceException e) when (e.Code is "unknown-resource" or "unknown-installation" or "model-unavailable" or "model-integrity-invalid") { }
        }
        if (path is not null)
        {
            using var stream = File.OpenRead(path);
            return (GgufInspection.ReadChatTemplateAsync(stream, int.MaxValue).GetAwaiter().GetResult(), false);
        }
        var selected = new ModelSelectionMenu(source, inspector).SelectAsync(ModelRequest.Parse(model), interaction).GetAwaiter().GetResult();
        if (selected is null) return (null, true);
        var first = selected.Selection.Files.OrderBy(f => f.Path, StringComparer.Ordinal).First();
        var file = new RepositoryFile(first.Path, first.Size ?? 0, first.Identity is { Domain: "git-blob" } blob ? blob.Value : new string('0', 40),
            first.Identity is { Algorithm: "sha256", Domain: "file-bytes" } lfs ? lfs.Value : null, first.Identity is { Algorithm: "xet" } xet ? xet.Value : null);
        var revision = new RepositoryRevision(selected.Selection.Repository, selected.Selection.RequestedRevision, selected.Selection.Commit);
        return (inspector.ChatTemplateAsync(revision, file, CancellationToken.None).GetAwaiter().GetResult(), false);
    }

    // The model selector interaction of a download, reading answers from the command input.
    private sealed class Interaction(TextWriter output, TextReader input, bool interactive) : IModelSelectionInteraction
    {
        public bool IsInteractive => interactive;
        public void Show(string text) => output.WriteLine(text);
        public Task<int?> ChooseAsync(IReadOnlyList<string> options, CancellationToken cancellation)
        {
            for (var i = 0; i < options.Count; i++) output.WriteLine($"{i + 1}. {options[i]}");
            output.Write(Messages.OptionPrompt);
            var line = input.ReadLine();
            return Task.FromResult<int?>(line is null ? null : int.TryParse(line, out var n) && n > 0 && n <= options.Count ? n - 1 : -1);
        }
    }

    private static JsonObject Summary(ScopedTemplates templates, JsonNode resource)
    {
        var installation = resource["installations"]!.AsArray().Last()!;
        var path = templates.PathOf(resource, installation);
        return new JsonObject { ["name"] = resource["logical-key"]!.DeepClone(), ["ownership"] = resource["ownership"]!.DeepClone(),
            ["path"] = path, ["available"] = ScopedTemplates.Available(path) };
    }

    private static string Origin(JsonObject shown) => shown["source"] is { } source
        ? source["origin"]!.GetValue<string>() == "url" ? source["url"]!.GetValue<string>()
            : source["repository"]!.GetValue<string>() + "?file=" + source["file"]!.GetValue<string>() + "&rev=" + source["requested-revision"]!.GetValue<string>()
        : Messages.TemplateLocalOrigin.ToString();

    private static int Invalid(TextWriter error)
    {
        error.WriteLine(Messages.Error("invalid-arguments", Messages.TemplateUsage));
        return 2;
    }
}
