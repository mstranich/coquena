using System.Text.Json.Nodes;
using Coquena.Observation;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;
using Coquena.Templates;

namespace Coquena.Tests;

internal static class TemplateDashboardTests
{
    public static void Run(Action<bool, string> check)
    {
        var root = Path.Combine(Path.GetTempPath(), "coquena-template-dashboard-" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        try
        {
            File.WriteAllText(Path.Combine(project, "own.jinja"), "{{ messages }}");
            File.WriteAllText(Path.Combine(project, "coquena.yaml"), """
                name: sample
                templates:
                  own:
                    file: ./own.jinja
                  remote:
                    repository: owner/repo
                    rev: main
                presets:
                  chat:
                    args:
                      model: owner/model:Q4_0
                      chat-template-file: template://own
                  other:
                    args:
                      model: owner/model:Q4_0
                      chat-template-file: template://remote
                """);
            var global = ScopeContext.Global(new Home(Path.Combine(root, "home")));
            var added = new ScopedTemplates(global).AddLocal(Path.Combine(project, "own.jinja"), "own");

            var inventory = DashboardCli.TemplateInventory(global, []);
            check(inventory.Length == 1 && inventory[0] is { Ownership: "external", Available: true, Label: "own" } &&
                inventory[0].ResourceId == added.ResourceId, "the Global inventory describes a registered local template");
            var page = DashboardCli.TemplatesPage(inventory, inventory[0].Id, 56, height: 19);
            var actions = Actions(page);
            check(new[] { "template-add", "template-download", "template-extract", "template-detail", "template-verify", "template-remove" }
                .All(actions.Contains), "Global offers every template operation");
            check(page.Rows.Count <= 19 && Widest(page) <= 56, "the Global page fits 80x24");

            var uses = DashboardCli.TemplateUses([new RecipeSelection(project)]);
            check(uses.ContainsKey(TemplateSource.ParseShort("owner/repo").Canonical) && !uses.ContainsKey("remote"),
                "a remote alias counts for the registered selection");
            var report = new ResourceVerification(global).VerifyAsync([new("own", "template", added.ResourceId, added.InstallationId)]).GetAwaiter().GetResult();
            check(report.Resources.All(resource => resource!["files"] is JsonArray), "a template audit can be shown like a model audit");

            var context = ScopeContext.Project(Path.Combine(project, "coquena.yaml"));
            var declared = DashboardCli.DeclaredTemplates(context, [new RecipeSelection(project)]);
            check(declared.Length == 2 && declared[0] is { Label: "own", Available: true, Layer.Length: > 0 } &&
                declared[0].UsedBy.SequenceEqual(["sample/chat"]), "a project lists its aliases with layer and presets");
            check(declared[1] is { Label: "remote", ResourceId: null, Path: null, Available: false } &&
                declared[1].UsedBy.SequenceEqual(["sample/other"]),
                "an unprepared declaration has no registered state");
            var local = DashboardCli.TemplatesPage(declared, "remote", 56, "coquena.yaml", 19);
            var offered = Actions(local);
            check(offered.Contains("template-detail") && offered.Contains("author-selection") &&
                !offered.Any(action => action is "template-add" or "template-download" or "template-extract" or "template-remove" or "template-verify"),
                "a project only queries its declarations");
            check(local.Rows.Count <= 19 && Widest(local) <= 56, "the project page fits 80x24");

            var warnings = new StringWriter();
            var removal = DashboardCli.RemoveTemplate(global, added.ResourceId, warnings);
            check(removal.Complete && File.Exists(Path.Combine(project, "own.jinja")), "removal keeps the file of the user");
            var again = new ScopedTemplates(global).AddLocal(Path.Combine(project, "own.jinja"), "own");
            var store = new ScopeStore(global);
            var snapshot = store.Read();
            var documents = RecipeRegistry.Next(snapshot);
            documents["recipe.yaml"] = ProjectDocuments.Create("recipe-intention", 1, new JsonObject
            {
                ["text"] = "name: global\ntemplates:\n  own:\n    file: ./own.jinja\npresets:\n  chat:\n    args:\n      model: owner/model:Q4_0\n      chat-template-file: template://own\n",
                ["path-bases"] = new JsonObject(),
            });
            store.Commit(snapshot.Revision, documents);
            try { DashboardCli.RemoveTemplate(global, again.ResourceId, warnings); check(false, "used template removed"); }
            catch (TemplateSourceException error) { check(error.Code == "resource-in-use", "a registered preset protects its template"); }
        }
        finally { Directory.Delete(root, true); }
    }

    private static string[] Actions(DefinitionsPresentation.Page page) =>
        page.Rows.Append(page.Title).SelectMany(Markup.Parse).Select(span => span.Action).OfType<string>().ToArray();

    // {pad} only separates the title from its buttons.
    private static int Widest(DefinitionsPresentation.Page page) =>
        page.Rows.Append(page.Title.Replace("{pad}", " ")).Max(row => Markup.Parse(row).Sum(span => span.Text.Length));
}
