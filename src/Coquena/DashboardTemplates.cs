using System.Text.Json.Nodes;
using Coquena.Models;
using Coquena.Observation;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;
using Coquena.Templates;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using static Coquena.Observation.Markup;

namespace Coquena;

// Definiciones › Plantillas. Global manages the inventory with the same operations as
// the template commands; a project only shows what its combination declares.
internal static partial class DashboardCli
{
    // Id is the resource id in Global and the alias in a project. Name and ResourceId
    // are null in a project while the declaration has no registered template.
    internal sealed record TemplateRow(string Id, string Label)
    {
        public string? ResourceId { get; init; }
        public string? InstallationId { get; init; }
        public string? Name { get; init; }
        public string Ownership { get; init; } = "";
        public string Origin { get; init; } = "";
        public string Source { get; init; } = "";
        public string? File { get; init; }
        public string? Revision { get; init; }
        public string? Commit { get; init; }
        public string? Sha256 { get; init; }
        public string? Path { get; init; }
        public bool Available { get; init; }
        public string Layer { get; init; } = "";
        public string[] UsedBy { get; init; } = [];
    }

    // Presets of the selections that reference each template, keyed by the reference name.
    internal static Dictionary<string, List<string>> TemplateUses(IEnumerable<RecipeSelection> selections)
    {
        var uses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var selection in selections)
        {
            EffectiveRecipe recipe;
            IReadOnlyList<ValidatedArgumentBlock> blocks;
            try { recipe = RecipeReader.Read(selection); blocks = ArgumentValidation.Validate(recipe); }
            catch (Exception error) when (ManagementError(error)) { continue; }
            foreach (var block in blocks.Where(block => block.Scope == "preset"))
                foreach (var argument in block.Arguments.Values.Where(argument => !argument.Literal))
                {
                    var reference = ArgumentValidation.Reference(recipe, argument.Value, false, true, argument.Name);
                    if (reference?.Kind != "template") continue;
                    // The inventory registers a remote template by its canonical selection, not
                    // by the alias or the text that references it; a local one, by the alias.
                    var name = reference.Name;
                    try
                    {
                        var source = !reference.Canonical ? recipe.Root.Get("templates")?.Get(name) is { } declared ? TemplateSource.FromRecipe(declared) : null
                            : reference.Local ? null : TemplateSource.ParseShort(argument.Value.Text!);
                        if (source is not null && source.Origin != TemplateOrigin.Local) name = source.Canonical;
                    }
                    catch (TemplateSourceException) { }
                    if (!uses.TryGetValue(name, out var list)) uses[name] = list = [];
                    var preset = recipe.Name + "/" + block.Key;
                    if (!list.Contains(preset)) list.Add(preset);
                }
        }
        return uses;
    }

    private static TemplateRow Describe(ScopedTemplates templates, JsonNode resource, TemplateRow row)
    {
        var installation = resource["installations"]!.AsArray().Last()!;
        var path = templates.PathOf(resource, installation);
        var source = installation["selection"]?["templateSelection"];
        var url = source?["origin"]?.GetValue<string>() == "url";
        var revision = source?["requested-revision"]?.GetValue<string>();
        return row with
        {
            ResourceId = resource["resource-id"]!.GetValue<string>(), InstallationId = installation["installation-id"]!.GetValue<string>(),
            Name = resource["logical-key"]!.GetValue<string>(), Ownership = resource["ownership"]!.GetValue<string>(),
            Origin = source is null ? Messages.TemplatesExternal.ToString() : url ? "URL" : "HF · " + revision,
            Source = source is null ? path : (url ? source["url"] : source["repository"])!.GetValue<string>(),
            File = source is null || url ? System.IO.Path.GetFileName(path) : source["file"]!.GetValue<string>(),
            Revision = revision, Commit = source?["commit"]?.GetValue<string>(), Sha256 = source?["sha256"]?.GetValue<string>(),
            Path = path, Available = ScopedTemplates.Available(path) && resource["removal-pending"]?.GetValue<bool>() != true,
        };
    }

    internal static TemplateRow[] TemplateInventory(ScopeContext context, IReadOnlyList<RecipeSelection> selections)
    {
        var templates = new ScopedTemplates(context);
        var uses = TemplateUses(selections);
        return templates.List().Select(resource =>
        {
            var name = resource!["logical-key"]!.GetValue<string>();
            return Describe(templates, resource, new(resource["resource-id"]!.GetValue<string>(), name)) with
            { UsedBy = uses.GetValueOrDefault(name)?.ToArray() ?? [] };
        }).ToArray();
    }

    // The aliases of templates: in the combination, with the YAML layer that declares each one.
    internal static TemplateRow[] DeclaredTemplates(ScopeContext context, IReadOnlyList<RecipeSelection> selections)
    {
        var templates = new ScopedTemplates(context);
        var uses = TemplateUses(selections);
        var rows = new List<TemplateRow>();
        foreach (var selection in selections)
        {
            var recipe = RecipeReader.Read(selection);
            foreach (var pair in recipe.Root.Get("templates")?.Fields ?? new Dictionary<string, RecipeValue>())
            {
                if (pair.Value.Kind == RecipeKind.Null) continue;
                var source = TemplateSource.FromRecipe(pair.Value);
                var local = source.Origin == TemplateOrigin.Local;
                var row = new TemplateRow(pair.Key, pair.Key)
                {
                    Layer = LayerMark(selection, pair.Value.Origin.File), UsedBy = uses.GetValueOrDefault(local ? pair.Key : source.Canonical)?.ToArray() ?? [],
                    Origin = local ? Messages.TemplatesLocal.ToString() : source.Origin == TemplateOrigin.Url ? "URL" : "HF" + (source.Revision is { } rev ? " · " + rev : ""),
                    Source = local ? source.LocalPath! : source.Url ?? source.Repository!,
                    File = local ? System.IO.Path.GetFileName(source.LocalPath!) : source.Origin == TemplateOrigin.Url ? null : source.RepositoryFile,
                };
                var resource = templates.Find(local ? pair.Key : source.Canonical);
                if (resource is not null) row = Describe(templates, resource, row) with { Origin = row.Origin };
                else if (local)
                {
                    var path = selection.ResolvePath(source.LocalPath!);
                    row = row with { Path = path, Available = ScopedTemplates.Available(path) };
                }
                rows.Add(row);
            }
        }
        return rows.ToArray();
    }

    private static string TemplateState(TemplateRow row) => row.Available ? Messages.TemplatesAvailable.ToString()
        : row.Path is null ? Messages.TemplatesNotPrepared.ToString() : Messages.TemplatesUnavailable.ToString();

    // The Global view passes no combination; a project passes the one in use.
    internal static DefinitionsPresentation.Page TemplatesPage(IReadOnlyList<TemplateRow> items, string? selected, int width, string? combination = null, int height = 20)
    {
        var project = combination is not null;
        var fit = Math.Max(20, width - 2);
        string Line(string text) => " " + Escape(DashboardPresentation.Fit(text, fit));
        string Field(Text label, string value) => " " + Markup.Style("mut", label.ToString()) + Escape(DashboardPresentation.Fit(value, Math.Max(8, fit - label.ToString().Length)));
        var rows = new List<string> { " " + Markup.Style("mut", DashboardPresentation.Fit((project ? Messages.TemplatesAliasHeader : Messages.TemplatesTableHeader).ToString(), fit)) };
        var position = Math.Max(0, items.ToList().FindIndex(item => item.Id == selected));
        var visible = Math.Max(1, Math.Min(4, height - 13));
        var start = position / visible * visible;
        foreach (var item in items.Skip(start).Take(visible))
            rows.Add(" " + Markup.Style(item.Id == selected ? "sel" : "nav", DashboardPresentation.Fit(item.Label, 23).PadRight(23), "template:" + item.Id) + " " +
                Escape(DashboardPresentation.Fit(item.Origin, 13).PadRight(14)) +
                Markup.Style(item.Available ? "ok" : item.Path is null ? "mut" : "warn", DashboardPresentation.Fit(TemplateState(item), 12).PadRight(13)) +
                Escape(project ? item.Layer : item.UsedBy.Length == 0 ? "—" : item.UsedBy.Length.ToString()));
        if (items.Count > visible)
            rows.Add(" " + ManagementPresentation.Button("◂", "template-prev") + " " + Markup.Style("mut", $"{start + 1}–{Math.Min(items.Count, start + visible)} / {items.Count}") +
                " " + ManagementPresentation.Button("▸", "template-next"));
        if (items.Count == 0) rows.Add(" " + Markup.Style("mut", (project ? Messages.TemplatesNoneDeclared : Messages.TemplatesNone).ToString()));
        if (items.FirstOrDefault(item => item.Id == selected) is { } current)
        {
            rows.Add("");
            rows.Add(" " + Markup.Style("hi", DashboardPresentation.Fit(current.Label, fit - 14)) +
                (current.Ownership.Length == 0 ? "" : "  " + Markup.Style("mut", (current.Ownership == "external" ? Messages.TemplatesExternal : Messages.TemplatesManaged).ToString())));
            rows.Add(Line(current.Source));
            if (current.File is not null) rows.Add(Field(Messages.TemplatesTemplateField, current.File));
            if (current.Commit is not null) rows.Add(Field(Messages.TemplatesFollowsField, current.Revision + " · commit " + current.Commit[..Math.Min(7, current.Commit.Length)]));
            if (current.Sha256 is not null) rows.Add(" " + Markup.Style("mut", "sha256 ") + Escape(current.Sha256[..Math.Min(12, current.Sha256.Length)] + "…"));
            rows.Add(Field(Messages.TemplatesUsedByField, current.UsedBy.Length == 0 ? Messages.TemplatesNoUse.ToString() : string.Join(", ", current.UsedBy)));
            var actions = current.ResourceId is null ? ManagementPresentation.Button(Messages.LabelsDetails.ToString(), "template-detail")
                : ManagementPresentation.Button(Messages.LabelsDetails.ToString(), "template-detail") + " " + ManagementPresentation.Button(Messages.LabelsVerify.ToString(), "template-verify");
            if (!project) actions += " " + ManagementPresentation.Button(Messages.LabelsRemove.ToString(), "template-remove");
            rows.Add(""); rows.Add(" " + actions);
        }
        var buttons = project ? ManagementPresentation.CombinationButton(combination!)
            : ManagementPresentation.Button(Messages.TemplatesExtractButton.ToString(), "template-extract") + " " +
              ManagementPresentation.Button(Messages.TemplatesDownloadButton.ToString(), "template-download") + " " +
              ManagementPresentation.Button(Messages.TemplatesAddButton.ToString(), "template-add");
        return new(Messages.ChatTemplatesTitle + "{pad}" + buttons + " ", rows);
    }

    private static string[] TemplateDetails(TemplateRow row) =>
    [
        row.Label, row.Source, Messages.TemplatesTemplateField + (row.File ?? "—"),
        Messages.TemplatesFollowsField + (row.Revision ?? "—"), "commit " + (row.Commit ?? "—"), "sha256 " + (row.Sha256 ?? "—"),
        Messages.ResourcePathLabel + (row.Path ?? "—"), TemplateState(row),
        Messages.TemplatesUsedByField + (row.UsedBy.Length == 0 ? Messages.TemplatesNoUse.ToString() : string.Join(", ", row.UsedBy)),
    ];

    // Removal with the same protections as template remove, including registered recipes.
    internal static TemplateRemoval RemoveTemplate(ScopeContext context, string resourceId, TextWriter warnings)
    {
        var templates = new ScopedTemplates(context);
        return templates.Remove(resourceId, resource => TemplateCli.CheckRemovalDefinitions(context, null, templates, resource, warnings));
    }

    // Fields of a template dialog. Returns the trimmed values or null when cancelled;
    // the accept button stays in the dialog while a required value is missing.
    private static (string[] Values, int Choice)? TemplateForm(IApplication app, string title, string accept, string hint,
        (string Label, bool Required)[] fields, string[]? choices = null, string? choiceLabel = null, Action<int, TextField[]>? chosen = null)
    {
        var top = choices is null ? 0 : 2;
        using var dialog = Modal(app, 74, top + fields.Length * 2 + 6, title);
        var selector = choices is null ? null : new OptionSelector { X = 13, Y = 0, Labels = choices, Orientation = Orientation.Horizontal };
        if (selector is not null) dialog.Add(new Label { X = 1, Y = 0, Text = choiceLabel! }, selector);
        var inputs = fields.Select((field, index) =>
        {
            var input = new TextField { X = 13, Y = top + index * 2, Width = Dim.Fill(2) };
            dialog.Add(new Label { X = 1, Y = top + index * 2, Text = field.Label }, input);
            return input;
        }).ToArray();
        if (selector is not null) selector.ValueChanged += (_, _) => chosen?.Invoke(selector.Value ?? 0, inputs);
        var note = new Label { X = 1, Y = top + fields.Length * 2, Width = Dim.Fill(1), Height = 2,
            Text = string.Join("\n", DashboardPresentation.Wrap(hint, 68)) };
        var problem = new Label { X = 1, Y = top + fields.Length * 2 + 2, Width = Dim.Fill(1) };
        dialog.Add(note, problem);
        dialog.AddButton(new Button { Text = Messages.DashboardCancelButton.ToString(), NoDecorations = true, ShadowStyle = ShadowStyles.None });
        var confirm = new Button { Text = " " + accept + " ", NoDecorations = true, ShadowStyle = ShadowStyles.None };
        confirm.Accepting += (_, args) =>
        {
            if (fields.Zip(inputs).Any(pair => pair.First.Required && string.IsNullOrWhiteSpace(pair.Second.Text)))
            { problem.Text = Messages.TemplatesMissingField.ToString(); args.Handled = true; }
        };
        dialog.AddButton(confirm);
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")))
        {
            Paint(dialog, Palette.Text, Palette.Card);
            foreach (var view in dialog.SubViews) Paint(view, view is Label ? Palette.Muted : Palette.Text,
                view is TextField ? Palette.Base : view is Button ? Palette.Border : Palette.Card);
            Paint(problem, Palette.Danger, Palette.Card);
        }
        app.Run(dialog);
        return dialog.Result == 1 ? (inputs.Select(input => input.Text.Trim()).ToArray(), selector?.Value ?? 0) : null;
    }
}
