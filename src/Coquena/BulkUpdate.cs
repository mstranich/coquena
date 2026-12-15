using System.Text.Json.Nodes;
using Coquena.Backends;
using Coquena.Contracts;
using Coquena.Downloads;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;

namespace Coquena;

// Why something was left out: a stable code, plus the file when one is missing.
internal sealed record BulkSkip(string Code, string? File = null)
{
    internal string Text() => Code switch
    {
        "project-unreachable" => Messages.BulkUnreachable.ToString(), "not-prepared" => Messages.BulkNotPrepared.ToString(),
        "missing-file" => Messages.BulkMissingFile.Format(File!), _ => Messages.BulkNoCombinations.ToString()
    };
}

// One scope reached by --all: its registered combinations, each with its own plan.
internal sealed record BulkScope(ScopeContext? Context, string Base, IReadOnlyList<IReadOnlyList<RecipeSelection>> Units,
    IReadOnlyList<BulkSkip> Skipped, (string Code, string Message)? Failure = null);

internal sealed record BulkUnit(string[] Files, string[] EnvFiles, JsonObject? Report, string? Code, string? Message);

internal sealed record BulkResult(BulkScope Scope, IReadOnlyList<BulkUnit> Units);

// update/upgrade --all: global scope and known projects. Not a global transaction:
// every combination keeps its own joint publication and a failure stops only itself.
internal static class BulkUpdate
{
    internal static IReadOnlyList<BulkScope> Discover(Home home)
    {
        var scopes = new List<BulkScope>();
        var global = Path.Combine(home.Root, "global");
        if (Directory.Exists(global)) scopes.Add(Guarded(home.Root, () =>
        {
            var context = ScopeContext.Global(home);
            var selections = UpdateCli.GlobalSelections(context);
            if (selections.Length == 0) return new(context, context.Base, [], [new("no-combinations")]);
            return new RecipeUpdatePlans(context).Prepared
                ? new(context, context.Base, [selections], [])
                : new(context, context.Base, [], [new("not-prepared")]);
        }));
        foreach (var project in new ProjectIndex(home).List().OrderBy(p => p.Base, StringComparer.OrdinalIgnoreCase))
        {
            if (project.State == KnownProjectState.Unreachable)
            { scopes.Add(new(null, project.Base, [], [new("project-unreachable")])); continue; }
            scopes.Add(Guarded(project.Base, () => Project(project.Base)));
        }
        return scopes;
    }

    private static BulkScope Project(string folder)
    {
        var context = ScopeContext.Project(Path.Combine(folder, "coquena.yaml"));
        // Without a local intention identity nothing was prepared here, so there is nothing to compare.
        if (!new RecipeUpdatePlans(context).Prepared) return new(context, context.Base, [], [new("not-prepared")]);
        var units = new List<IReadOnlyList<RecipeSelection>>(); var skipped = new List<BulkSkip>();
        foreach (var (_, entry) in new CombinationPreparation(context).List().OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var files = Paths(entry!["files"]!); var env = Paths(entry["env-files"]!);
            var missing = files.Concat(env).FirstOrDefault(p => !File.Exists(Path.GetFullPath(p, context.Base)));
            if (missing is not null) { skipped.Add(new("missing-file", missing)); continue; }
            units.Add([new RecipeSelection(context.Base, files, context.Base, env)]);
        }
        if (units.Count == 0 && skipped.Count == 0) skipped.Add(new("no-combinations"));
        return new(context, context.Base, units, skipped);

        static string[] Paths(JsonNode node) => node.AsArray().Select(n => n!.GetValue<string>()).ToArray();
    }

    // A scope that cannot even be read is reported as one failed unit.
    private static BulkScope Guarded(string folder, Func<BulkScope> read)
    {
        try { return read(); }
        catch (Exception e) when (Expected(e))
        { return new(null, folder, [], [], UpdateCli.Describe(e)); }
    }

    internal static async Task<IReadOnlyList<BulkResult>> RunAsync(IReadOnlyList<BulkScope> scopes,
        Func<ScopeContext, IReadOnlyList<RecipeSelection>, Task<JsonObject>> run,
        Action<BulkScope>? started = null, Action<BulkScope, BulkUnit>? finished = null, CancellationToken cancellation = default)
    {
        var results = new List<BulkResult>();
        foreach (var scope in scopes)
        {
            started?.Invoke(scope);
            var units = new List<BulkUnit>();
            foreach (var selections in scope.Units)
            {
                cancellation.ThrowIfCancellationRequested();
                var files = selections.SelectMany(s => s.Files).Distinct().Select(p => Path.GetRelativePath(scope.Base, p)).ToArray();
                var env = selections.SelectMany(s => s.EnvFiles).Distinct().Select(p => Path.GetRelativePath(scope.Base, p)).ToArray();
                BulkUnit unit;
                try { unit = new(files, env, await run(scope.Context!, selections), null, null); }
                catch (Exception e) when (Expected(e) && !cancellation.IsCancellationRequested)
                {
                    // A network timeout also surfaces as cancellation; only Ctrl+C stops the run.
                    var (code, message) = e is OperationCanceledException ? ("timeout", e.Message) : UpdateCli.Describe(e);
                    unit = new(files, env, null, code, message);
                }
                units.Add(unit); finished?.Invoke(scope, unit);
            }
            results.Add(new(scope, units));
        }
        return results;
    }

    private static bool Expected(Exception e) => e is ArgumentException or RecipeException or StorageException or ModelSourceException
        or BackendException or DownloadException or ContractException or IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException;

    // Whether an upgrade report allows cleaning afterwards: a pinned version or a resource
    // that was never prepared is not a failure; a query or choice that could not be settled is.
    internal static bool Succeeded(JsonObject upgradeReport) => upgradeReport["resources"]!.AsArray().All(r =>
        r!["upgrade-status"]!.GetValue<string>() != "blocked" || r["upgrade-allowed"]?.GetValue<bool>() == false ||
        r["status"]!.GetValue<string>() == "not-prepared");

    // Scopes that --auto-clean may clean: every combination that ran succeeded and at least one ran.
    internal static ScopeContext[] Cleanable(IReadOnlyList<BulkResult> results) => results
        .Where(r => r.Scope.Context is not null && r.Units.Count > 0 && r.Units.All(u => u.Report is not null && Succeeded(u.Report)))
        .Select(r => r.Scope.Context!).ToArray();
}
