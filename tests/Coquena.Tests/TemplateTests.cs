using System.Net;
using System.Text;
using Coquena.Backends;
using Coquena.Storage;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Templates;
using System.Text.Json.Nodes;

namespace Coquena.Tests;

internal static class TemplateTests
{
    private static int checks;
    private static void Check(bool value, string message)
    { if (!value) throw new Exception(message); checks++; }
    private static void Bad(Action action, string code)
    {
        try { action(); throw new Exception("Expected " + code); }
        catch (TemplateSourceException e) { Check(e.Code == code, code + " (got " + e.Code + ")"); }
        catch (RecipeException e) { Check(e.Code == code, code + " (got " + e.Code + ")"); }
    }

    public static async Task Run()
    {
        Sources();
        var root = Path.GetFullPath(Path.Combine(TestPaths.Base, "coquena-templates-" + Guid.NewGuid()));
        Directory.CreateDirectory(root);
        try
        {
            RecipeRules(root);
            await Preparation(root);
            Commands(root);
            await Updates(root);
            await Import(root);
            await Tracking(root);
            await Removal(root);
            await RemoteExtract(root);
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        Console.WriteLine($"Templates: {checks} checks passed.");
    }

    private static void Sources()
    {
        var plain = TemplateSource.ParseShort("owner/repo");
        Check(plain is { Origin: TemplateOrigin.HuggingFace, Repository: "owner/repo", File: null, Revision: null } &&
            plain.RepositoryFile == TemplateSource.DefaultFile, "short form defaults to chat_template.jinja");
        var a = TemplateSource.ParseShort("owner/repo?file=chat_template_oneline.txt&rev=main");
        var b = TemplateSource.ParseShort("owner/repo?rev=main&file=chat_template_oneline.txt");
        Check(a == b && a.Canonical == b.Canonical, "query parameters in any order resolve to the same selection");
        Check(TemplateSource.ParseShort("owner/repo?file=sub/dir/t.jinja").File == "sub/dir/t.jinja", "file inside a folder");
        Check(TemplateSource.ParseShort("https://example.test/t.jinja").Origin == TemplateOrigin.Url, "HTTP(S) URL origin");
        foreach (var bad in new[] { "owner", "owner/repo/extra", "owner/repo?", "owner/repo?file=", "owner/repo?other=x",
            "owner/repo?file=a&file=b", "owner/repo?file=../x", "ftp://example.test/t", "" })
            Bad(() => TemplateSource.ParseShort(bad), "invalid-template-source");
        foreach (var local in new[] { "./t.jinja", "../t.jinja", "/t.jinja", ".\\t.jinja", "..\\t.jinja", "\\t.jinja", "D:t.jinja", "D:\\t.jinja", "\\\\server\\share\\t.jinja" })
            Check(TemplateSource.IsExplicitLocal(local), "explicit local path: " + local);
        Check(!TemplateSource.IsExplicitLocal("owner/repo") && !TemplateSource.IsExplicitLocal("t.jinja"), "other values are not explicit paths");
    }

    private static EffectiveRecipe Recipe(string folder, string yaml)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"), yaml);
        return RecipeReader.Read(new(folder));
    }

    private static void RecipeRules(string root)
    {
        var folder = Path.Combine(root, "rules");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "t.jinja"), "{{ messages }}");
        foreach (var invalid in new[]
        {
            "templates:\n  x:\n    repository: owner/repo\n    url: https://example.test/t\n",
            "templates:\n  x:\n    url: https://example.test/t\n    rev: main\n",
            "templates:\n  x:\n    url: https://example.test/t\n    file: t.jinja\n",
            "templates:\n  x:\n    file: ./t.jinja\n    rev: main\n",
            "templates:\n  x:\n    rev: main\n",
            "templates:\n  x: owner\n",
        })
            Bad(() => Recipe(folder, invalid), "invalid-template-source");
        Bad(() => Recipe(folder, "templates:\n  x:\n    revision: main\n"), "unknown-key");
        var recipe = Recipe(folder, "templates:\n  remote: owner/repo?file=t.txt\n  long:\n    repository: owner/repo\n    file: t.txt\n    rev: main\n" +
            "  web:\n    url: https://example.test/t.jinja\n  mine:\n    file: ./t.jinja\n" +
            "presets:\n  p:\n    args:\n      chat-template-file: template://mine\n");
        Check(ArgumentValidation.Validate(recipe).Single().Arguments["chat-template-file"].Reference == new ArgumentReference("template", "mine"),
            "template:// reference to a declared key");
        Bad(() => ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: template://missing\n")), "unknown-resource-reference");
        Bad(() => ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template: chatml\n      chat-template-file: t.jinja\n")), "argument-conflicts");
        var direct = ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: t.jinja\n")).Single();
        Bad(() => LlamaB11482ArgumentAdapter.ValidateConflicts(direct, new HashSet<string> { "chat-template" }), "argument-conflicts");
        var ini = "[p]\nchat-template-file=t.jinja\n";
        LlamaB11482ArgumentAdapter.ValidatePresetConflicts(LlamaB11482ArgumentAdapter.ServiceOptions(["--alias", "--chat-template"]), ini, "p");
        try
        {
            LlamaB11482ArgumentAdapter.ValidatePresetConflicts(LlamaB11482ArgumentAdapter.ServiceOptions(["--chat-template", "chatml"]), ini, "p");
            throw new Exception("service and preset conflict was accepted");
        }
        catch (StorageException e) { Check(e.Code == "argument-conflicts", "conflict is evaluated against emitted service and preset arguments"); }
        Check(direct.Arguments["chat-template-file"].Reference == new ArgumentReference("template", "t.jinja", true, true), "an existing file without prefix is local");
        var remote = ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: owner/repo\n")).Single();
        Check(remote.Arguments["chat-template-file"].Reference == new ArgumentReference("template", "owner/repo", true, false), "a missing file with origin form is remote");
        Bad(() => ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: ./missing.jinja\n")), "template-file-not-found");
        Bad(() => ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: missing.jinja\n")), "invalid-template-source");
        Bad(() => ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: templates://mine\n")), "invalid-template-source");
        var literal = ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      chat-template-file: {literal: owner/repo}\n")).Single();
        Check(literal.Arguments["chat-template-file"].Reference is null, "literal wrapper keeps text");
        var other = ArgumentValidation.Validate(Recipe(folder, "presets:\n  p:\n    args:\n      alias: owner/repo\n")).Single();
        Check(other.Arguments["alias"].Reference is null, "other arguments never become template references");
    }

    private static async Task Preparation(string root)
    {
        var folder = Path.Combine(root, "project");
        Directory.CreateDirectory(Path.Combine(folder, "templates"));
        var local = Path.Combine(folder, "templates", "mine.jinja");
        File.WriteAllText(local, "{{ local }}");
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"),
            "templates:\n  mine:\n    file: ./templates/mine.jinja\n  old: owner/old\n  web:\n    url: https://example.test/web.jinja\n" +
            "presets:\n  a:\n    args:\n      chat-template-file: template://mine\n  b:\n    args:\n      chat-template-file: template://old\n" +
            "  c:\n    args:\n      chat-template-file: owner/old?rev=master\n  d:\n    args:\n      chat-template-file: template://web\n" +
            "  e:\n    args:\n      chat-template-file: ./templates/mine.jinja\n");
        var context = ScopeContext.Project(Path.Combine(folder, "coquena.yaml"));
        var handler = new Remote();
        using var client = new HttpClient(handler);
        var provider = new ScopedCombinationResources(context, new("win-x64", "fixture", null, [], null, [], new("unknown", ""), new("unknown", "")),
            new HuggingFaceStore(client), new ScopedModelTests.Transport([]), new NoInteraction());
        var prepared = await new CombinationPreparation(context).PrepareAsync(new(folder), provider);
        string Entry(string key) => prepared.Resources.Single(r => r.Kind == "template" && r.Key == key).EntryPath;
        Check(Entry("mine") == local && Entry("./templates/mine.jinja") == local, "local templates resolve in place");
        Check(File.ReadAllText(Entry("old")) == "{{ master }}" && handler.Calls.Contains("/api/models/owner/old/revision/main") &&
            handler.Calls.Contains("/api/models/owner/old/revision/master"), "without rev, main and then master are tried");
        Check(Entry("old").StartsWith(context.PathFor("templates"), StringComparison.OrdinalIgnoreCase), "remote copy lives in .coquena/templates");
        Check(File.ReadAllText(Entry("web")) == "{{ web }}", "URL origin is downloaded");
        var templates = new ScopedTemplates(context);
        Check(templates.List().Count == 3, "one registry per origin: local shared by path, remote by repository and file (got " + templates.List().Count + ")");
        Check(Entry("old") == Entry("owner/old?rev=master"), "a declaration with the same resolved commit shares the physical copy");
        var resolution = new ScopeStore(context).Read().Documents[$"combinations/{prepared.Id}/resolved.json"].ToJsonString();
        Check(resolution.Contains(new string('b', 40)) && !resolution.Contains(context.Base.Replace("\\", "\\\\")), "resolution keeps the commit, without local paths");

        var calls = handler.Calls.Count;
        await new CombinationPreparation(context).PrepareAsync(new(folder), provider);
        Check(handler.Calls.Count == calls, "an unchanged recipe reuses the installed templates without network");

        // The user edits a local template freely: it stays usable and verified by availability.
        File.AppendAllText(local, "{# edited, now longer #}");
        var edited = await new CombinationPreparation(context).PrepareAsync(new(folder), provider);
        Check(edited.Resources.Single(r => r.Key == "mine").EntryPath == local, "an edited local template is still prepared in place");
        var before = Environment.CurrentDirectory;
        Environment.CurrentDirectory = folder;
        try
        {
            foreach (var mode in new[] { new[] { "--json" }, new[] { "--checksum", "--json" } })
            {
                using var output = new StringWriter(); using var error = new StringWriter();
                var code = VerifyCli.Run(mode, output, error);
                var mine = JsonNode.Parse(output.ToString())!["resources"]!.AsArray().Where(r => r!["kind"]!.GetValue<string>() == "template" &&
                    r["key"]!.GetValue<string>() is "mine" or "./templates/mine.jinja").ToArray();
                var checksum = mode.Contains("--checksum");
                Check(code == (checksum ? 6 : 0) && mine.Length > 0 &&
                    mine.All(r => r!["status"]!.GetValue<string>() == (checksum ? "no-reference" : "quick-ok")),
                    "an edited local template is available but has no reference hash " + string.Join(" ", mode) + " (" + code + " " + output + error + ")");
            }
        }
        finally { Environment.CurrentDirectory = before; }
        File.WriteAllText(local, "{{ local }}");

        var recipe = RecipeReader.Read(new(folder));
        var block = ArgumentValidation.Validate(recipe).Single(b => b.Key == "b");
        var tokens = ArgumentEmission.Cli(recipe, block, resolve: r => prepared.Resources.Single(p => p.Kind == r.Kind && p.Key == r.Name).EntryPath);
        Check(tokens.SequenceEqual(["--chat-template-file", Entry("old")]), "emission passes the absolute path");

        var show = templates.Show("owner/old?file=chat_template.jinja");
        var downloaded = await templates.PrepareRemoteAsync(TemplateSource.ParseShort("owner/old"), new HuggingFaceStore(client), explicitRequest: true);
        Check(downloaded.EntryPath == Entry("old") && templates.Find("owner/old?file=chat_template.jinja")!["installations"]!.AsArray()
            .Single()!["protected"]!.GetValue<bool>(), "an explicit download protects the installation");
        Check(show["source"]!["commit"]!.GetValue<string>() == new string('b', 40) && show["available"]!.GetValue<bool>() &&
            show["path"]!.GetValue<string>() == Entry("old"), "show reports origin, pinned revision, path and availability");

        File.WriteAllBytes(local, [0xff, 0xfe, 0x00]);
        Check(!ScopedTemplates.Available(local), "a non UTF-8 file is unavailable");
        File.WriteAllText(local, "{{ local }}");

        var managed = Entry("web");
        try { templates.Remove("https://example.test/web.jinja"); throw new Exception("prepared template removed"); }
        catch (TemplateSourceException e) { Check(e.Code == "resource-in-use" && File.Exists(managed), "a prepared preset protects its template"); }
        try { templates.Remove("missing"); throw new Exception("missing removed"); }
        catch (TemplateSourceException e) { Check(e.Code == "unknown-template", "unknown template"); }

        var ownPath = Path.Combine(folder, "own.jinja");
        File.WriteAllText(ownPath, "{{ own }}");
        var added = templates.AddLocal("own.jinja", "propia");
        Check(added.EntryPath == ownPath, "template add registers a local file in place");
        try { templates.AddLocal("own.jinja", "otra"); throw new Exception("duplicate path"); }
        catch (TemplateSourceException e) { Check(e.Code == "template-collision", "same file under another name"); }
        try { templates.AddLocal("templates/mine.jinja", "a/b"); throw new Exception("invalid name"); }
        catch (TemplateSourceException e) { Check(e.Code == "invalid-template-name", "local names reject separators"); }
        var external = templates.Remove("propia");
        Check(external.Complete && external.FreedBytes == 0 && File.Exists(ownPath), "remove keeps external files");
    }

    internal static byte[] Gguf(string? template)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Text(string text) { var bytes = Encoding.UTF8.GetBytes(text); writer.Write((ulong)bytes.Length); writer.Write(bytes); }
        writer.Write("GGUF"u8); writer.Write(3u); writer.Write(0ul); writer.Write(template is null ? 1ul : 2ul);
        Text("general.architecture"); writer.Write(8u); Text("qwen4");
        if (template is not null) { Text("tokenizer.chat_template"); writer.Write(8u); Text(template); }
        writer.Flush();
        return stream.ToArray();
    }

    private static (int Code, string Output, string Error) Cli(string folder, string answer, bool interactive, params string[] args) =>
        Cli(folder, answer, interactive, null, null, args);

    private static (int Code, string Output, string Error) Cli(string folder, string answer, bool interactive, HuggingFaceStore? source,
        RemoteGgufInspector? inspector, params string[] args)
    {
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = folder;
        try
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            var code = TemplateCli.Run(args, output, error, source, new StringReader(answer), interactive, inspector);
            return (code, output.ToString(), error.ToString());
        }
        finally { Environment.CurrentDirectory = previous; }
    }

    private static void Commands(string root)
    {
        var folder = Path.Combine(root, "cli");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"), "{}\n");
        var large = "{%- for m in messages %}" + new string('x', 100_000) + "{%- endfor %}";
        File.WriteAllBytes(Path.Combine(folder, "model.gguf"), Gguf(large));
        File.WriteAllBytes(Path.Combine(folder, "plain.gguf"), Gguf(null));
        var extracted = Cli(folder, "", false, "extract", "model.gguf", "qwen4.jinja");
        Check(extracted.Code == 0 && File.ReadAllText(Path.Combine(folder, "qwen4.jinja")) == large, "extract copies a template larger than 64 KiB");
        File.WriteAllText(Path.Combine(folder, "qwen4.jinja"), "edited");
        Check(Cli(folder, "", false, "extract", "model.gguf", "qwen4.jinja").Code == 1 &&
            File.ReadAllText(Path.Combine(folder, "qwen4.jinja")) == "edited", "without interaction nor --yes an existing file is kept");
        var declined = Cli(folder, "n\n", true, "extract", "model.gguf", "qwen4.jinja");
        Check(declined.Code == 1 && declined.Output.Contains("qwen4.jinja") && File.ReadAllText(Path.Combine(folder, "qwen4.jinja")) == "edited", "asks before replacing and respects no");
        Check(Cli(folder, "y\n", true, "extract", "model.gguf", "qwen4.jinja").Code == 0 && File.ReadAllText(Path.Combine(folder, "qwen4.jinja")) == large, "yes replaces");
        File.WriteAllText(Path.Combine(folder, "qwen4.jinja"), "edited");
        Check(Cli(folder, "", false, "extract", "model.gguf", "qwen4.jinja", "--yes").Code == 0 && File.ReadAllText(Path.Combine(folder, "qwen4.jinja")) == large, "--yes confirms in advance");
        var none = Cli(folder, "", false, "extract", "plain.gguf", "none.jinja");
        Check(none.Code == 1 && none.Error.Contains("template-not-embedded") && !File.Exists(Path.Combine(folder, "none.jinja")), "a GGUF without template is diagnosed");
        Check(Cli(folder, "", false, "add", "qwen4.jinja", "--name", "qwen4").Code == 0, "template add");
        var list = Cli(folder, "", false, "list", "--json");
        Check(list.Code == 0 && System.Text.Json.Nodes.JsonNode.Parse(list.Output)!.AsArray().Single()!["name"]!.GetValue<string>() == "qwen4", "template list --json");
        var show = Cli(folder, "", false, "show", "qwen4");
        Check(show.Code == 0 && show.Output.Contains(Path.Combine(folder, "qwen4.jinja")) && !show.Output.Contains("xxxx"), "show prints origin and path, never the content");
        Check(Cli(folder, "", false, "set", "qwen4").Code == 2 && Cli(folder, "", false, "verify", "qwen4").Code == 2 &&
            Cli(folder, "", false, "baseline", "qwen4").Code == 2, "set, verify and baseline do not exist");
        Check(Cli(folder, "", false, "remove", "qwen4").Code == 0 && File.Exists(Path.Combine(folder, "qwen4.jinja")), "remove keeps the user file");
        Check(Cli(folder, "", false, "show", "qwen4").Code == 1, "removed template is not shown");
    }

    private sealed class NoInteraction : IModelSelectionInteraction
    {
        public bool IsInteractive => false;
        public void Show(string text) { }
        public Task<int?> ChooseAsync(IReadOnlyList<string> options, CancellationToken cancellation) => Task.FromResult<int?>(null);
    }

    private static async Task Updates(string root)
    {
        var folder = Path.Combine(root, "updates");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"), "templates:\n  old: owner/old\n  web:\n    url: https://example.test/web.jinja\n" +
            "presets:\n  p:\n    args:\n      chat-template-file: template://old\n  q:\n    args:\n      chat-template-file: template://web\n");
        var selection = new RecipeSelection(folder);
        var context = ScopeContext.Project(selection.Files[0]);
        var handler = new Remote();
        using var client = new HttpClient(handler);
        var store = new HuggingFaceStore(client);
        var provider = new ScopedCombinationResources(context, new("win-x64", "fixture", null, [], null, [], new("unknown", ""), new("unknown", "")),
            store, new ScopedModelTests.Transport([]), new NoInteraction());
        var first = await new CombinationPreparation(context).PrepareAsync(selection, provider);
        string Entry(PreparedCombination prepared, string key) => prepared.Resources.Single(r => r.Kind == "template" && r.Key == key).EntryPath;
        var probe = new ResourceUpdateProbe(store, (_, _) => throw new Exception("no backend"), new NoInteraction());
        var unchanged = await new RecipeUpdatePlans(context).UpdateAsync([selection], new HashSet<string>(), probe);
        Check(unchanged["resources"]!.AsArray().Where(r => r!["kind"]!.GetValue<string>() == "template").All(r => r!["status"]!.GetValue<string>() == "unchanged"),
            "same commit and content: unchanged");
        handler.Version = 2;
        var plan = await new RecipeUpdatePlans(context).UpdateAsync([selection], new HashSet<string> { "template://old" }, probe);
        var observed = plan["resources"]!.AsArray().Single(r => r!["key"]!.GetValue<string>() == "old")!;
        Check(observed["status"]!.GetValue<string>() == "update-available" && observed["proposed"]!["commit"]!.GetValue<string>() == new string('c', 40),
            "new commit with new content is an available update");
        Check(File.ReadAllText(Entry(first, "old")) == "{{ master }}", "update does not change the installed template");
        var again = await new CombinationPreparation(context).PrepareAsync(selection, provider);
        Check(File.ReadAllText(Entry(again, "old")) == "{{ master }}", "up keeps using the local copy until upgrade");
        await new RecipeUpdatePlans(context).UpdateAsync([selection], new HashSet<string> { "template://old" }, probe);
        var report = await new RecipeUpgrade(context).ApplyAsync([selection], new HashSet<string>(), HardwareProbe.Inspect(),
            new ScopedModelTests.Transport([]), new ScopedModelTests.Transport([]), (_, _, _) => Task.CompletedTask, templateSource: store);
        Check(report["applied"]!.GetValue<int>() == 1, "upgrade applies the template proposal");
        var resolution = new ScopeStore(context).Read().Documents[$"combinations/{first.Id}/resolved.json"].ToJsonString();
        Check(resolution.Contains(new string('c', 40)) && !resolution.Contains(new string('b', 40)), "the resolution points to the new commit");
        var upgraded = await new CombinationPreparation(context).PrepareAsync(selection, provider);
        Check(File.ReadAllText(Entry(upgraded, "old")) == "{{ master v2 }}" && File.Exists(Entry(first, "old")), "next up uses the upgraded file; the previous revision stays until cleanup");
        Check(File.ReadAllText(Entry(upgraded, "web")) == "{{ web }}", "templates not selected keep their revision");
        var cleanup = new ResourceCleanup(context, new Home(Path.Combine(root, "home")));
        var preview = cleanup.Preview(selection: new CleanupSelection(["template"], []));
        var oldInstallation = first.Resources.Single(r => r.Key == "old").InstallationId;
        Check(preview.Items.Select(i => i.InstallationId).SequenceEqual([oldInstallation]),
            "prune --template lists only the superseded revision (" + string.Join(" | ", cleanup.Survey(new CleanupSelection(["template"], [])).Scopes
                .SelectMany(sc => sc.Resources).Select(r => r.Name + " " + r.InstallationId + " " + r.Status + " " + string.Join("+", (r.References ?? []).Select(x => x.Kind)))) + " old=" + oldInstallation + ")");
        cleanup.Apply(preview);
        Check(!File.Exists(Entry(first, "old")) && File.Exists(Entry(upgraded, "old")), "prune deletes the superseded template revision only");
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = folder;
        try
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            var code = VerifyCli.Run(["--json"], output, error);
            var verified = System.Text.Json.Nodes.JsonNode.Parse(output.ToString())!["resources"]!.AsArray().Where(r => r!["kind"]!.GetValue<string>() == "template").ToArray();
            Check(code == 0 && verified.Length == 2 && verified.All(r => r!["status"]!.GetValue<string>() == "quick-ok"),
                "verify checks templates by availability, not as GGUF (" + code + " " + output + error + ")");
            // Same size, still UTF-8: only the exhaustive audit notices the change.
            File.WriteAllText(Entry(upgraded, "old"), "{{ master v3 }}");
            using var quick = new StringWriter(); using var quickError = new StringWriter();
            var quickCode = VerifyCli.Run(["--json"], quick, quickError);
            using var full = new StringWriter(); using var fullError = new StringWriter();
            var fullCode = VerifyCli.Run(["--checksum", "--json"], full, fullError);
            var audited = System.Text.Json.Nodes.JsonNode.Parse(full.ToString())!["resources"]!.AsArray().Single(r => r!["key"]!.GetValue<string>() == "old")!;
            Check(quickCode == 0 && fullCode != 0 && audited["status"]!.GetValue<string>() == "mismatch",
                "--checksum detects a modified managed template that is still UTF-8 (" + quickCode + "/" + fullCode + " " + audited + ")");
            File.WriteAllText(Entry(upgraded, "old"), "{{ master v2 }}");
        }
        finally { Environment.CurrentDirectory = previous; }
        var urlPlan = await new RecipeUpdatePlans(context).UpdateAsync([selection], new HashSet<string> { "template://web" }, probe);
        Check(urlPlan["resources"]!.AsArray().Single(r => r!["key"]!.GetValue<string>() == "web")!["status"]!.GetValue<string>() == "update-available",
            "a URL is compared by content hash");
    }

    private static async Task Import(string root)
    {
        var project = Path.Combine(root, "import-source");
        Directory.CreateDirectory(Path.Combine(project, "t"));
        File.WriteAllText(Path.Combine(project, "backend.exe"), "external fixture, never executed");
        File.WriteAllText(Path.Combine(project, "t", "mine.jinja"), "{{ mine }}");
        File.WriteAllText(Path.Combine(project, "t", "direct.jinja"), "{{ direct }}");
        File.WriteAllText(Path.Combine(project, "coquena.yaml"), string.Join(NL, "name: plantillas", "publish-to: self",
            "service:", "  backend:", "    executable: ./backend.exe",
            "templates:", "  mine:", "    file: ./t/mine.jinja", "  remote: owner/old",
            "presets:", "  p:", "    args:", "      chat-template-file: template://mine",
            "  q:", "    args:", "      chat-template-file: ./t/direct.jinja",
            "  r:", "    args:", "      chat-template-file: template://remote", ""));
        var global = ScopeContext.Global(new Home(Path.Combine(root, "import-home")));
        var remote = new Remote();
        using var client = new HttpClient(remote);
        var source = new HuggingFaceStore(client);
        var hardware = new HardwareContext("win-x64", "fixture", null, [], null, [], new("unknown", ""), new("unknown", ""));
        var provider = new ScopedCombinationResources(global, hardware, source, new ScopedModelTests.Transport([]), new NoInteraction());
        var imported = await new RecipeImporter(global).ImportAsync(new(project), provider);
        Check(imported.Confirmed, "a recipe with templates imports into the global scope");
        var templates = new ScopedTemplates(global);
        var names = templates.List().Select(r => r!["logical-key"]!.GetValue<string>()).ToArray();
        Check(names.Contains("mine") && names.Contains("owner/old?file=chat_template.jinja"), "local keys lose the project prefix; remote ones keep their origin (" + string.Join(", ", names) + ")");
        string PathOf(string name) { var r = templates.Find(name)!; return templates.PathOf(r, r["installations"]!.AsArray().Last()!); }
        Check(PathOf("mine") == Path.Combine(project, "t", "mine.jinja"), "the declared local file stays where the recipe keeps it");
        Check(templates.List().Any(r => templates.PathOf(r!, r!["installations"]!.AsArray().Last()!) == Path.Combine(project, "t", "direct.jinja")),
            "a local path written directly in args is resolved against the original base");
        var replacement = Path.Combine(project, "t", "replacement.jinja");
        File.WriteAllText(replacement, "{{ global replacement }}");
        var added = templates.AddLocal(replacement, "mine", confirmReplacement: () => true);
        var importedSelection = new ScopeStore(global).Read().Documents["local/recipes.json"]["data"]!["import-resolutions"]!["template:mine"];
        Check(importedSelection!["installation-id"]!.GetValue<string>() == added.InstallationId &&
            templates.RegisterLocal(Path.Combine(project, "t", "mine.jinja"), "mine").EntryPath == replacement &&
            File.Exists(Path.Combine(project, "t", "mine.jinja")), "the global registry takes priority without altering the imported source");
        var selections = UpdateCli.GlobalSelections(global);
        remote.Version = 2;
        var filters = new HashSet<string> { "template://remote" };
        var probe = new ResourceUpdateProbe(source, (_, _) => throw new Exception("unexpected backend query"), new NoInteraction());
        var update = await new RecipeUpdatePlans(global).UpdateAsync(selections, filters, probe);
        Check(update["resources"]!.AsArray().Single()!["status"]!.GetValue<string>() == "update-available",
            "global update follows an imported remote template");
        var upgraded = await new RecipeUpgrade(global).ApplyAsync(selections, filters, hardware, new ScopedModelTests.Transport([]),
            new ScopedModelTests.Transport([]), (_, _, _) => Task.CompletedTask, templateSource: source);
        Check(upgraded["applied"]!.GetValue<int>() == 1 && File.ReadAllText(PathOf("owner/old?file=chat_template.jinja")) == "{{ master v2 }}",
            "global upgrade adopts the prepared template");
    }

    // Each declaration follows its own reference even when it shares bytes with another one;
    // advances without content changes, relocations and missing branches are diagnosed.
    private static async Task Tracking(string root)
    {
        var handler = new Track();
        var c1 = handler.Commit('1', ("chat_template.jinja", "{{ one }}"));
        handler.Refs["main"] = c1;
        using var client = new HttpClient(handler);
        var store = new HuggingFaceStore(client);
        var probe = new ResourceUpdateProbe(store, (_, _) => throw new Exception("no backend"), new NoInteraction());
        var hardware = new HardwareContext("win-x64", "fixture", null, [], null, [], new("unknown", ""), new("unknown", ""));
        async Task<(ScopeContext Context, RecipeSelection Selection, PreparedCombination Prepared)> Prepare(string folder, string yaml)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "coquena.yaml"), yaml);
            var selection = new RecipeSelection(folder);
            var context = ScopeContext.Project(selection.Files[0]);
            var provider = new ScopedCombinationResources(context, hardware, store, new ScopedModelTests.Transport([]), new NoInteraction());
            return (context, selection, await new CombinationPreparation(context).PrepareAsync(selection, provider));
        }
        string Yaml(params string[] keys) => "templates:" + NL + string.Concat(keys.Select(k => k == "follow"
                ? "  follow: owner/track?rev=main" + NL : "  pinned: owner/track?rev=" + c1 + NL)) +
            "presets:" + NL + string.Concat(keys.Select(k => "  " + k + ":" + NL + "    args:" + NL + "      chat-template-file: template://" + k + NL));
        async Task<JsonNode> Observe(ScopeContext context, RecipeSelection selection, string key) =>
            (await new RecipeUpdatePlans(context).UpdateAsync([selection], new HashSet<string>(), probe))["resources"]!.AsArray()
                .Single(r => r!["key"]!.GetValue<string>() == key)!;
        Task<System.Text.Json.Nodes.JsonObject> Upgrade(ScopeContext context, RecipeSelection selection) => new RecipeUpgrade(context).ApplyAsync([selection],
            new HashSet<string>(), HardwareProbe.Inspect(), new ScopedModelTests.Transport([]), new ScopedModelTests.Transport([]), (_, _, _) => Task.CompletedTask, templateSource: store);

        var projects = new List<(ScopeContext Context, RecipeSelection Selection, PreparedCombination Prepared)>();
        foreach (var order in new[] { new[] { "follow", "pinned" }, new[] { "pinned", "follow" } })
        {
            var folder = Path.Combine(root, "order-" + order[0]);
            await Prepare(folder, Yaml(order[0]));
            var project = await Prepare(folder, Yaml(order));
            var follow = project.Prepared.Resources.Single(r => r.Key == "follow");
            var pinned = project.Prepared.Resources.Single(r => r.Key == "pinned");
            Check(follow.InstallationId != pinned.InstallationId && File.ReadAllText(follow.EntryPath) == File.ReadAllText(pinned.EntryPath),
                "a branch and a commit with the same bytes keep separate installations (" + order[0] + " first)");
            Check(follow.Resolution["selection"]!["requested-revision"]!.GetValue<string>() == "main" &&
                pinned.Resolution["selection"]!["requested-revision"]!.GetValue<string>() == c1,
                "each declaration keeps the reference it follows (" + order[0] + " first)");
            projects.Add(project);
        }

        var c2 = handler.Commit('2', ("chat_template.jinja", "{{ two }}"));
        handler.Refs["main"] = c2;
        foreach (var project in projects)
        {
            var follow = await Observe(project.Context, project.Selection, "follow");
            var pinned = await Observe(project.Context, project.Selection, "pinned");
            Check(follow["status"]!.GetValue<string>() == "update-available" && follow["proposed"]!["commit"]!.GetValue<string>() == c2,
                "the branch follows its new commit");
            Check(pinned["status"]!.GetValue<string>() == "unchanged" && pinned["proposed"] is null, "an explicit commit stays fixed");
        }
        var (context, selection, first) = projects[0];
        await new RecipeUpdatePlans(context).UpdateAsync([selection], new HashSet<string>(), probe);
        var upgraded = await Upgrade(context, selection);
        Check(upgraded["applied"]!.GetValue<int>() == 1, "upgrade applies only the branch proposal");
        var after = await Prepare(Path.GetDirectoryName(selection.Files[0])!, Yaml("follow", "pinned"));
        Check(File.ReadAllText(after.Prepared.Resources.Single(r => r.Key == "follow").EntryPath) == "{{ two }}" &&
            File.ReadAllText(after.Prepared.Resources.Single(r => r.Key == "pinned").EntryPath) == "{{ one }}", "the pinned preset keeps its revision after upgrade");
        var cleanup = new ResourceCleanup(context, new Home(Path.Combine(root, "tracking-home")));
        var items = cleanup.Preview(selection: new CleanupSelection(["template"], [])).Items.Select(i => i.InstallationId).ToArray();
        Check(items.SequenceEqual([first.Resources.Single(r => r.Key == "follow").InstallationId]),
            "cleanup offers the superseded branch revision and keeps the one the pinned preset uses");

        handler.Refs["main"] = handler.Commit('3', ("chat_template.jinja", "{{ two }}"));
        var same = await Observe(context, selection, "follow");
        Check(same["status"]!.GetValue<string>() == "unchanged" && same["observed-commit"]!.GetValue<string>() == new string('3', 40) &&
            same["proposed"] is null && same["installation-id"]!.GetValue<string>() == after.Prepared.Resources.Single(r => r.Key == "follow").InstallationId,
            "a new commit with the same bytes records the observed commit and proposes nothing");

        handler.Refs["main"] = handler.Commit('4', ("templates/chat.jinja", "{{ two }}"), ("other.txt", "{{ two! }}"));
        var moved = await Observe(context, selection, "follow");
        Check(moved["status"]!.GetValue<string>() == "update-available" && MessageData.FromNode(moved["diagnostic"]!) == Messages.TemplateRelocated.Format("templates/chat.jinja") &&
            moved["proposed"]!["file"]!.GetValue<string>() == "templates/chat.jinja", "a file moved with the same content is recognized and proposed");
        var yaml = File.ReadAllText(selection.Files[0]);
        await Upgrade(context, selection);
        var relocated = await Prepare(Path.GetDirectoryName(selection.Files[0])!, Yaml("follow", "pinned"));
        Check(File.ReadAllText(selection.Files[0]) == yaml && File.ReadAllText(relocated.Prepared.Resources.Single(r => r.Key == "follow").EntryPath) == "{{ two }}" &&
            relocated.Prepared.Resources.Single(r => r.Key == "follow").Resolution["selection"]!["file"]!.GetValue<string>() == "templates/chat.jinja",
            "upgrade adopts the new path without editing the YAML");
        var relocatedResource = relocated.Prepared.Resources.Single(r => r.Key == "follow");
        File.Delete(relocatedResource.EntryPath);
        var restored = (await Prepare(Path.GetDirectoryName(selection.Files[0])!, Yaml("follow", "pinned"))).Prepared.Resources.Single(r => r.Key == "follow");
        Check(File.ReadAllText(restored.EntryPath) == "{{ two }}" && restored.Resolution["selection"]!["file"]!.GetValue<string>() == "templates/chat.jinja" &&
            restored.Resolution["selection"]!["commit"]!.GetValue<string>() == new string('4', 40),
            "restoration recovers the exact relocated path and commit rather than same-byte older copies");
        handler.Refs["main"] = handler.Commit('5', ("a.jinja", "{{ two }}"), ("b.jinja", "{{ two }}"));
        var ambiguous = await Observe(context, selection, "follow");
        Check(ambiguous["status"]!.GetValue<string>() == "intervention-required" && MessageData.FromNode(ambiguous["diagnostic"]!) == Messages.TemplateFileMoved.ToString() &&
            ambiguous["proposed"] is null, "several files with the same content ask for file");
        using (var text = new StringWriter())
        {
            UpdatePresentation.WriteUpdate(new JsonObject { ["resources"] = new JsonArray(ambiguous.DeepClone()) }, text);
            Check(text.ToString().Contains(Messages.UpdateTemplate.Format("follow")) && text.ToString().Contains(Messages.TemplateFileMoved.ToString()),
                "the readable update names the chat template and asks for file (" + text + ")");
        }

        var c6 = handler.Commit('6', ("chat_template.jinja", "{{ six }}"));
        handler.Refs["main"] = c6;
        var branch = await Prepare(Path.Combine(root, "branch"), "templates:" + NL + "  t: owner/track" + NL +
            "presets:" + NL + "  p:" + NL + "    args:" + NL + "      chat-template-file: template://t" + NL);
        Check(branch.Prepared.Resources.Single().Resolution["selection"]!["requested-revision"]!.GetValue<string>() == "main", "without rev, main is chosen first");
        handler.Refs.Remove("main"); handler.Refs["master"] = c6;
        var gone = await Observe(branch.Context, branch.Selection, "t");
        Check(gone["status"]!.GetValue<string>() == "intervention-required" && MessageData.FromNode(gone["diagnostic"]!) == Messages.TemplateFollowedRevisionMissing.Format("main"),
            "a followed branch that disappears is diagnosed; master does not replace it");
        handler.Refs.Remove("master");
        var templates = new ScopedTemplates(branch.Context);
        try { await templates.PrepareRemoteAsync(TemplateSource.ParseShort("owner/track"), store, latest: true); throw new Exception("no branches"); }
        catch (TemplateSourceException e) { Check(e.Code == "template-revision-not-found", "without main nor master the first resolution asks for rev"); }
        try { await templates.PrepareRemoteAsync(TemplateSource.ParseShort("owner/track?rev=missing"), store); throw new Exception("missing rev"); }
        catch (TemplateSourceException e) { Check(e.Code == "template-revision-not-found", "an explicit revision that does not exist is diagnosed"); }
        handler.Refs["main"] = c6;
        try { await templates.PrepareRemoteAsync(TemplateSource.ParseShort("owner/track?file=missing.jinja"), store); throw new Exception("missing file"); }
        catch (TemplateSourceException e) { Check(e.Code == "template-file-not-found", "a missing file asks for file"); }

        var large = "{# " + new string('x', 1_600_000) + " #}";
        handler.Refs["big"] = handler.Commit('7', ("chat_template.jinja", large));
        var big = await templates.PrepareRemoteAsync(TemplateSource.ParseShort("owner/track?rev=big"), store);
        Check(new FileInfo(big.EntryPath).Length == large.Length && ScopedTemplates.Available(big.EntryPath), "a readable template larger than 1 MiB is downloaded and available");

        // A failed publication deletes the new copy only when the commit was not decided.
        var decided = await Prepare(Path.Combine(root, "decided"), "templates:" + NL + "  t: owner/track?rev=main" + NL +
            "presets:" + NL + "  p:" + NL + "    args:" + NL + "      chat-template-file: template://t" + NL);
        handler.Refs["main"] = handler.Commit('8', ("chat_template.jinja", "{{ eight }}"));
        await new RecipeUpdatePlans(decided.Context).UpdateAsync([decided.Selection], new HashSet<string>(), probe);
        int Copies() => Directory.GetFiles(decided.Context.PathFor("templates/installations"), "*", SearchOption.AllDirectories).Length;
        Task Faulted(ScopeWriteStage stage) => new RecipeUpgrade(decided.Context).ApplyAsync([decided.Selection], new HashSet<string>(), HardwareProbe.Inspect(),
            new ScopedModelTests.Transport([]), new ScopedModelTests.Transport([]), (_, _, _) => Task.CompletedTask,
            fault: reached => { if (reached == stage) throw new IOException("fixture fault"); }, templateSource: store);
        try { await Faulted(ScopeWriteStage.Prepared); throw new Exception("expected fault"); }
        catch (IOException) { }
        var rolledBack = await Prepare(Path.GetDirectoryName(decided.Selection.Files[0])!, File.ReadAllText(decided.Selection.Files[0]));
        Check(File.ReadAllText(rolledBack.Prepared.Resources.Single().EntryPath) == "{{ six }}" && Copies() == 1,
            "a commit that fails before its decision keeps the previous template and deletes the new copy");
        await new RecipeUpdatePlans(decided.Context).UpdateAsync([decided.Selection], new HashSet<string>(), probe);
        try { await Faulted(ScopeWriteStage.Decided); throw new Exception("expected fault"); }
        catch (StorageException e) { Check(e.Code == "scope-commit-pending", "a fault after the decision is reported as pending (" + e.Code + ")"); }
        var rolledForward = await Prepare(Path.GetDirectoryName(decided.Selection.Files[0])!, File.ReadAllText(decided.Selection.Files[0]));
        Check(File.Exists(rolledForward.Prepared.Resources.Single().EntryPath) && File.ReadAllText(rolledForward.Prepared.Resources.Single().EntryPath) == "{{ eight }}",
            "a decided commit keeps the new copy it publishes");
    }

    // Withdrawal persists its pending state against the snapshot it checked: a concurrent
    // publication makes it fail before deleting anything, and pending removals block use.
    private static async Task Removal(string root)
    {
        var folder = Path.Combine(root, "removal");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"), "templates:" + NL + "  t: owner/old" + NL + "presets:" + NL + "  p:" + NL + "    args:" + NL + "      model: x" + NL);
        var selection = new RecipeSelection(folder);
        var context = ScopeContext.Project(selection.Files[0]);
        using var client = new HttpClient(new Remote());
        var store = new HuggingFaceStore(client);
        var prepared = await new ScopedTemplates(context).PrepareRemoteAsync(TemplateSource.ParseShort("owner/old"), store);
        var scope = new ScopeStore(context);
        var racing = new ScopedTemplates(context, removalChecked: () =>
        {
            var state = scope.Read(); var docs = RecipeRegistry.Next(state);
            scope.Commit(state.Revision, docs);
        });
        try { racing.Remove("owner/old?file=chat_template.jinja"); throw new Exception("removal ignored a concurrent change"); }
        catch (StorageException e) { Check(e.Code == "scope-conflict", "a change between the usage check and the withdrawal makes it fail (" + e.Code + ")"); }
        Check(File.Exists(prepared.EntryPath) && new ScopedTemplates(context).Find("owner/old?file=chat_template.jinja")!["removal-pending"] is null,
            "a refused withdrawal deletes nothing and leaves no pending state");

        var state = scope.Read(); var pendingDocs = RecipeRegistry.Next(state);
        pendingDocs["local/inventory.json"]["data"]!["resources"]!.AsArray().Single(r => r!["kind"]!.GetValue<string>() == "template")!["removal-pending"] = true;
        scope.Commit(state.Revision, pendingDocs);
        var templates = new ScopedTemplates(context);
        try { await templates.PrepareRemoteAsync(TemplateSource.ParseShort("owner/old"), store); throw new Exception("pending removal used"); }
        catch (TemplateSourceException e) { Check(e.Code == "removal-pending", "a pending removal cannot be prepared"); }
        try { await templates.StageProposedAsync("owner/old?file=chat_template.jinja", prepared.Resolution["selection"]!.AsObject(), store); throw new Exception("pending removal staged"); }
        catch (TemplateSourceException e) { Check(e.Code == "removal-pending", "a pending removal cannot receive an upgrade"); }
        var finished = templates.Remove("owner/old?file=chat_template.jinja");
        Check(finished.Complete && !File.Exists(prepared.EntryPath) && templates.List().Count == 0, "repeating remove finishes a pending withdrawal");

        File.WriteAllText(Path.Combine(folder, "mine.jinja"), "{{ mine }}");
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"), "templates:" + NL + "  mine:" + NL + "    file: ./mine.jinja" + NL +
            "presets:" + NL + "  p:" + NL + "    args:" + NL + "      ctx-size: 4096" + NL);
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = folder;
        try
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Check(RecipeEditCli.Run(["preset", "bind", "p", "chat-template-file", "template://mine"], 0, output, error) == 0, "preset bind accepts template:// (" + error + ")");
        }
        finally { Environment.CurrentDirectory = previous; }
        Check(File.ReadAllText(Path.Combine(folder, "coquena.yaml")).Contains("chat-template-file: template://mine"), "preset bind writes the reference");
        templates.AddLocal("mine.jinja", "mine");
        new RecipeRegistry(scope).Register(selection.Files);
        using (var output = new StringWriter())
        using (var error = new StringWriter())
            Check(TemplateCli.Run(["remove", "mine", "--base", folder], output, error) == 1 &&
                error.ToString().Contains("resource-in-use"), "a registered recipe protects an unprepared template");
        var provider = new ScopedCombinationResources(context, new("win-x64", "fixture", null, [], null, [], new("unknown", ""), new("unknown", "")),
            store, new ScopedModelTests.Transport([]), new NoInteraction());
        var bound = await new CombinationPreparation(context).PrepareAsync(selection, provider);
        Check(bound.Resources.Single(r => r.Kind == "template").EntryPath == Path.Combine(folder, "mine.jinja"), "the bound template resolves when preparing");
        var replacementPath = Path.Combine(folder, "replacement.jinja");
        File.WriteAllText(replacementPath, "{{ replacement }}");
        using (var output = new StringWriter())
        using (var error = new StringWriter())
        {
            Check(TemplateCli.Run(["add", replacementPath, "--name", "mine", "--base", folder], output, error, interactive: false) == 1,
                "replacing a registered name requires confirmation");
            Check(TemplateCli.Run(["add", replacementPath, "--name", "mine", "--base", folder, "--yes"], output, error) == 0,
                "confirmed add replaces a registered name");
        }
        Check(templates.Show("mine")["path"]!.GetValue<string>() == replacementPath && File.Exists(Path.Combine(folder, "mine.jinja")),
            "the registry points to the replacement and the original is preserved");
        var preparedAgain = await new CombinationPreparation(context).PrepareAsync(selection, provider);
        Check(preparedAgain.Resources.Single(r => r.Kind == "template").EntryPath == Path.Combine(folder, "mine.jinja") &&
            templates.Show("mine")["path"]!.GetValue<string>() == Path.Combine(folder, "mine.jinja"), "local preparation reapplies YAML priority");
    }

    // A selector of a model that is not installed reads only the remote header.
    private static async Task RemoteExtract(string root)
    {
        var folder = Path.Combine(root, "remote-extract");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "coquena.yaml"), "{}" + NL);
        var template = "{%- for m in messages %}{{ m.content }}{%- endfor %}";
        var header = Gguf(template);
        var weights = new byte[header.Length + 8 * 1024 * 1024];
        header.CopyTo(weights, 0);
        var handler = new GgufRemote(weights);
        using var client = new HttpClient(handler);
        using var inspector = new RemoteGgufInspector(handler);
        var result = Cli(folder, "", false, new HuggingFaceStore(client), inspector, "extract", "owner/gguf:Q4_K_M", "remote.jinja");
        Check(result.Code == 0 && File.ReadAllText(Path.Combine(folder, "remote.jinja")) == template, "extract reads the template of a remote model (" + result.Output + result.Error + ")");
        Check(inspector.Statistics.Bytes < weights.Length / 4 && !Directory.Exists(Path.Combine(folder, ".coquena", "downloads")) &&
            new ScopedTemplates(ScopeContext.Project(Path.Combine(folder, "coquena.yaml"))).List().Count == 0,
            "only the header is read: no weights, downloads or registrations (" + inspector.Statistics.Bytes + " bytes)");
        using var again = new RemoteGgufInspector(handler);
        var ambiguous = Cli(folder, "", false, new HuggingFaceStore(client), again, "extract", "owner/gguf", "variant.jinja");
        Check(ambiguous.Code == 1 && ambiguous.Error.Contains("interaction-required") && !File.Exists(Path.Combine(folder, "variant.jinja")),
            "without quantization nor interaction the selector asks to choose and writes nothing (" + ambiguous.Error + ")");
        var typo = Cli(folder, "", false, new HuggingFaceStore(client), again, "extract", "missing.gguf", "typo.jinja");
        Check(typo.Code == 1 && typo.Error.Contains("gguf-not-found") && !File.Exists(Path.Combine(folder, "typo.jinja")),
            "a mistyped GGUF path is diagnosed, never read as a remote selector (" + typo.Error + ")");
        await Task.CompletedTask;
    }

    private static string GitBlob(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(
        Encoding.ASCII.GetBytes("blob " + bytes.Length + "\0").Concat(bytes).ToArray()));

    // A repository whose branches and files change between queries.
    private sealed class Track : HttpMessageHandler
    {
        public Dictionary<string, string> Refs { get; } = [];
        private readonly Dictionary<string, Dictionary<string, string>> commits = [];
        public string Commit(char marker, params (string Path, string Text)[] files)
        {
            var sha = new string(marker, 40);
            commits[sha] = files.ToDictionary(f => f.Path, f => f.Text);
            return sha;
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
            HttpResponseMessage Missing(string code) { var r = new HttpResponseMessage(HttpStatusCode.NotFound); r.Headers.Add("X-Error-Code", code); return r; }
            const string revision = "/api/models/owner/track/revision/", tree = "/api/models/owner/track/tree/", raw = "/owner/track/raw/";
            if (path.StartsWith(revision, StringComparison.Ordinal))
            {
                var name = path[revision.Length..];
                var sha = Refs.GetValueOrDefault(name) ?? (commits.ContainsKey(name) ? name : null);
                return Task.FromResult(sha is null ? Missing("RevisionNotFound") : Text("{\"id\":\"owner/track\",\"sha\":\"" + sha + "\"}"));
            }
            if (path.StartsWith(tree, StringComparison.Ordinal))
                return Task.FromResult(Text("[" + string.Join(",", commits[path[tree.Length..]].Select(f =>
                    "{\"type\":\"file\",\"path\":\"" + f.Key + "\",\"size\":" + Encoding.UTF8.GetByteCount(f.Value) + ",\"oid\":\"" + GitBlob(Encoding.UTF8.GetBytes(f.Value)) + "\"}")) + "]"));
            if (path.StartsWith(raw, StringComparison.Ordinal))
            {
                var rest = path[raw.Length..];
                var files = commits.GetValueOrDefault(rest[..40]);
                return Task.FromResult(files?.GetValueOrDefault(rest[41..]) is { } content ? Text(content) : Missing("EntryNotFound"));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    // A GGUF repository that serves byte ranges, like the Hugging Face resolver.
    private sealed class GgufRemote(byte[] weights) : HttpMessageHandler
    {
        private static readonly string Commit = new('d', 40);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var path = request.RequestUri!.AbsolutePath;
            var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(weights));
            HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
            if (path == "/api/models/owner/gguf/revision/main") return Task.FromResult(Text("{\"id\":\"owner/gguf\",\"sha\":\"" + Commit + "\"}"));
            if (path == "/api/models/owner/gguf/tree/" + Commit)
                return Task.FromResult(Text("[{\"type\":\"file\",\"path\":\"m-Q4_K_M.gguf\",\"size\":" + weights.Length + ",\"oid\":\"" + new string('e', 40) +
                    "\",\"lfs\":{\"oid\":\"" + sha + "\",\"size\":" + weights.Length + "}}]"));
            if (path == "/owner/gguf/resolve/" + Commit + "/m-Q4_K_M.gguf" && request.Headers.Range?.Ranges.Single() is { } range)
            {
                var from = range.From!.Value; var to = Math.Min(range.To!.Value, weights.Length - 1);
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(weights[(int)from..(int)(to + 1)]) };
                response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, weights.Length);
                response.Headers.ETag = new("\"" + sha + "\"");
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private const string NL = "\n";

    internal sealed class Remote : HttpMessageHandler
    {
        public int Version = 1;
        public List<string> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var uri = request.RequestUri!;
            Calls.Add(uri.AbsolutePath);
            var sha = new string(Version == 1 ? 'b' : 'c', 40);
            HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
            if (uri.Host == "example.test" && uri.AbsolutePath == "/web.jinja") return Task.FromResult(Text(Version == 1 ? "{{ web }}" : "{{ web v2 }}"));
            if (uri.AbsolutePath == "/api/models/owner/old/revision/main")
            {
                var missing = new HttpResponseMessage(HttpStatusCode.NotFound);
                missing.Headers.Add("X-Error-Code", "RevisionNotFound");
                return Task.FromResult(missing);
            }
            if (uri.AbsolutePath == "/api/models/owner/old/revision/master")
                return Task.FromResult(Text("{\"id\":\"owner/old\",\"sha\":\"" + sha + "\"}"));
            if (uri.AbsolutePath == "/owner/old/raw/" + new string('b', 40) + "/chat_template.jinja") return Task.FromResult(Text("{{ master }}"));
            if (uri.AbsolutePath == "/owner/old/raw/" + new string('c', 40) + "/chat_template.jinja") return Task.FromResult(Text("{{ master v2 }}"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
