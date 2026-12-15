using Coquena.Backends;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;
using System.Text.Json.Nodes;
using Coquena.Downloads;
using Coquena.Contracts;

namespace Coquena;

public static class UpdateCli
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += handler;
        try { return RunAsync(args, output, error, cancellation.Token).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is ArgumentException or RecipeException or StorageException or ModelSourceException or BackendException or DownloadException or ContractException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            error.WriteLine(e is ArgumentException ? Messages.UnknownOptions(args.Contains("upgrade") ? "upgrade" : "update")
                : Messages.Error(Describe(e).Code, Describe(e).Message));
            return e is OperationCanceledException ? 130 : 2;
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    internal static (string Code, string Message) Describe(Exception e) => e switch
    {
        RecipeException r => (r.Code, r.Message), StorageException s => (s.Code, s.Message),
        ModelSourceException m => (m.Code, m.Message), BackendException b => (b.Code, b.Message),
        DownloadException d => (d.Code, d.Message), ContractException c => (c.Code, c.Message),
        OperationCanceledException => ("cancelled", Messages.Cancelled.ToString()), _ => ("update-failed", e.Message)
    };

    private static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellation)
    {
        var upgrade = false;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] is "--file" or "-f" or "--env-file" or "--project-directory" or "--base" or "--select") { index++; continue; }
            if (args[index] == "upgrade") upgrade = true;
        }
        var files = new List<string>(); var env = new List<string>(); var selectors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? directory = null; var seen = new HashSet<string>(); var global = false; var json = false; var all = false; var autoClean = false;
        if (args.Any(a => a is "--help" or "-h"))
        { output.WriteLine(upgrade ? Messages.UpgradeUsage : Messages.UpdateUsage); return 0; }
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i] switch { "-f" => "--file", "--base" => "--project-directory", "-g" => "--global", _ => args[i] };
            if (arg is "update" or "upgrade" or "--private" or "--global" or "--json" or "--all" or "--auto-clean")
            {
                if (!seen.Add(arg)) throw new ArgumentException();
                global |= arg == "--global"; json |= arg == "--json"; all |= arg == "--all"; autoClean |= arg == "--auto-clean"; continue;
            }
            if (arg is not ("--file" or "--env-file" or "--project-directory" or "--select") || ++i == args.Length) throw new ArgumentException();
            switch (arg)
            {
                case "--file": files.Add(args[i]); break;
                case "--env-file": env.Add(args[i]); break;
                case "--select": selectors.Add(args[i]); break;
                default: if (directory is not null) throw new ArgumentException(); directory = args[i]; break;
            }
        }
        if (global && (files.Count > 0 || env.Count > 0 || directory is not null || seen.Contains("--private"))) throw new ArgumentException();
        if (autoClean && !upgrade || all && (global || files.Count > 0 || env.Count > 0 || directory is not null ||
            selectors.Count > 0 || seen.Contains("--private"))) throw new ArgumentException();
        foreach (var selector in selectors) _ = ResourceSelector.Parse(selector);
        if (all) return await RunAllAsync(upgrade, autoClean, json, output, error, cancellation);
        var selection = global ? null : new RecipeSelection(Environment.CurrentDirectory, files, directory, env);
        var context = global ? ScopeContext.Global(Home.Resolve()) : ScopeContext.Project(selection!.Files[0], selection.Base);
        var selections = global ? GlobalSelections(context) : [selection!];
        if (upgrade)
        {
            using var modelTransport = new HuggingFaceTransport();
            using var backendTransport = new OfficialArtifactTransport();
            var upgraded = await new RecipeUpgrade(context).ApplyAsync(selections, selectors, HardwareProbe.Inspect(),
                modelTransport, backendTransport, new ScopedBackends(context).ValidateOfficial,
                message => (json ? error : output).WriteLine(message), cancellation: cancellation);
            if (json) output.WriteLine(upgraded.ToJsonString()); else UpdatePresentation.WriteUpgrade(upgraded, output);
            if (autoClean && !BulkUpdate.Succeeded(upgraded)) (json ? error : output).WriteLine(Messages.AutoCleanSkipped.Format(context.Base));
            var cleanFailed = autoClean && BulkUpdate.Succeeded(upgraded) &&
                !CleanupCli.Unattended([context], Home.Resolve(), json ? error : output, error);
            return cleanFailed || upgraded["resources"]!.AsArray().Any(r => r!["upgrade-status"]!.GetValue<string>() == "blocked") ? 6 : 0;
        }
        using var client = HuggingFaceStore.CreateClient();
        using var github = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(60) };
        var source = new OfficialBackendSource(github);
        var hardware = HardwareProbe.Inspect();
        var probe = new ResourceUpdateProbe(new(client), (family, token) => source.ResolveAsync(hardware, family, "latest", token), new ConsoleModelSelectionInteraction());
        var result = await new RecipeUpdatePlans(context).UpdateAsync(selections, selectors, probe, cancellation);
        // Local fingerprints and snapshots are not part of the CLI report.
        var report = RecipeUpdatePlans.Report(result);
        if (json) output.WriteLine(report.ToJsonString()); else UpdatePresentation.WriteUpdate(report, output);
        return Unsettled(result) ? 6 : 0;
    }

    private static bool Unsettled(JsonObject plan) =>
        plan["resources"]!.AsArray().Any(r => r!["status"]!.GetValue<string>() is not ("unchanged" or "update-available" or "not-applicable"));

    private static async Task<int> RunAllAsync(bool upgrade, bool autoClean, bool json, TextWriter output, TextWriter error,
        CancellationToken cancellation)
    {
        var home = Home.Resolve();
        var scopes = BulkUpdate.Discover(home);
        using var modelTransport = new HuggingFaceTransport();
        using var backendTransport = new OfficialArtifactTransport();
        using var client = HuggingFaceStore.CreateClient();
        using var github = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(60) };
        var source = new OfficialBackendSource(github);
        var hardware = HardwareProbe.Inspect();
        var probe = new ResourceUpdateProbe(new(client), (family, token) => source.ResolveAsync(hardware, family, "latest", token), new ConsoleModelSelectionInteraction());
        var none = new HashSet<string>();
        var results = await BulkUpdate.RunAsync(scopes, async (context, selections) => upgrade
                ? await new RecipeUpgrade(context).ApplyAsync(selections, none, hardware, modelTransport, backendTransport,
                    new ScopedBackends(context).ValidateOfficial, message => (json ? error : output).WriteLine(message), cancellation: cancellation)
                : await new RecipeUpdatePlans(context).UpdateAsync(selections, none, probe, cancellation),
            json ? null : scope =>
            {
                output.WriteLine((scope.Context?.IsGlobal == true ? Messages.CleanupGlobalHeading : Messages.CleanupProjectHeading) + scope.Base);
                foreach (var note in scope.Skipped) output.WriteLine("  · " + note.Text());
                if (scope.Failure is { } failure) error.WriteLine(Messages.Error(failure.Code, failure.Message));
            },
            json ? null : (_, unit) =>
            {
                output.WriteLine(string.Join(" + ", unit.Files.Concat(unit.EnvFiles)));
                if (unit.Report is null) error.WriteLine(Messages.Error(unit.Code!, unit.Message!));
                else if (upgrade) UpdatePresentation.WriteUpgrade(unit.Report, output, hint: false);
                else UpdatePresentation.WriteUpdate(RecipeUpdatePlans.Report(unit.Report), output, hint: false);
            }, cancellation);
        var units = results.SelectMany(r => r.Units).ToArray();
        var failed = results.Any(r => r.Scope.Failure is not null) || units.Any(u => u.Report is null ||
            (upgrade ? u.Report["resources"]!.AsArray().Any(r => r!["upgrade-status"]!.GetValue<string>() == "blocked") : Unsettled(u.Report)));
        if (json) output.WriteLine(BulkReport(results, upgrade).ToJsonString());
        else
        {
            if (results.Count == 0) output.WriteLine(Messages.BulkNoScopes);
            if (!upgrade && units.Any(u => u.Report is not null && u.Report["resources"]!.AsArray().Any(r => r!["status"]!.GetValue<string>() == "update-available")))
                output.WriteLine(Messages.UpdateAllHowToApply);
            if (upgrade && units.Any(u => u.Report?["applied"]?.GetValue<int>() > 0)) output.WriteLine(Messages.UpgradeRestartNotice);
        }
        // Cleanup runs after every upgrade, so references between scopes are already final.
        if (autoClean)
            foreach (var result in results.Where(r => r.Units.Count > 0 && !BulkUpdate.Cleanable([r]).Any()))
                (json ? error : output).WriteLine(Messages.AutoCleanSkipped.Format(result.Scope.Base));
        if (autoClean && !CleanupCli.Unattended(BulkUpdate.Cleanable(results), home, json ? error : output, error)) failed = true;
        return failed ? 6 : 0;
    }

    private static JsonObject BulkReport(IReadOnlyList<BulkResult> results, bool upgrade) => new()
    {
        ["scopes"] = new JsonArray(results.Select(result => (JsonNode)new JsonObject
        {
            ["scope"] = result.Scope.Context?.IsGlobal == true ? "global" : "project",
            ["base"] = result.Scope.Base,
            ["skipped"] = new JsonArray(result.Scope.Skipped.Select(s =>
            {
                var skip = new JsonObject { ["code"] = s.Code };
                if (s.File is not null) skip["file"] = s.File;
                return (JsonNode)skip;
            }).ToArray()),
            ["error"] = result.Scope.Failure is { } failure ? new JsonObject { ["code"] = failure.Code, ["message"] = failure.Message } : null,
            ["combinations"] = new JsonArray(result.Units.Select(unit =>
            {
                var item = new JsonObject
                {
                    ["files"] = new JsonArray(unit.Files.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray()),
                    ["env-files"] = new JsonArray(unit.EnvFiles.Select(f => (JsonNode)JsonValue.Create(f)!).ToArray())
                };
                if (unit.Report is null) item["error"] = new JsonObject { ["code"] = unit.Code, ["message"] = unit.Message };
                else item["report"] = upgrade ? unit.Report.DeepClone() : RecipeUpdatePlans.Report(unit.Report);
                return (JsonNode)item;
            }).ToArray())
        }).ToArray())
    };

    internal static RecipeSelection[] GlobalSelections(ScopeContext context)
    {
        var state = new ScopeStore(context).Read();
        var paths = state.Documents.Where(p => p.Value["kind"]!.GetValue<string>() == "recipe-intention").Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();
        return paths.Select(path => new RecipeSelection(context.Base,
            path == "recipe.yaml" || !paths.Contains("recipe.yaml") ? [context.PathFor(path)] : [context.PathFor("recipe.yaml"), context.PathFor(path)], context.Base)
            { ImportedScope = context, FilterUnusedModels = path != "recipe.yaml" }).ToArray();
    }
}
