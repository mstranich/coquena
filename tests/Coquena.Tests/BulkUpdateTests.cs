using System.Text.Json.Nodes;
using Coquena.Backends;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Storage;
using static Coquena.Tests.RecipeUpgradeTests;

namespace Coquena.Tests;

internal static class BulkUpdateTests
{
    public static async Task RunSuite()
    {
        var root = Path.Combine(TestPaths.Base, "coquena-bulk-update-" + Guid.NewGuid());
        try { await Run(root); }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static async Task Run(string root)
    {
        Directory.CreateDirectory(root); var checks = 0;
        void Check(bool value, string reason) { if (!value) throw new Exception(reason); checks++; }
        var home = new Home(Path.Combine(root, "home"));
        var old = Bytes(0); var next = Bytes(1);
        using var client = new HttpClient(new Metadata(next));
        var probe = new ResourceUpdateProbe(new(client), (_, _) => throw new Exception("unexpected resolution"), new Quiet());
        var hardware = HardwareProbe.Inspect(); var none = new HashSet<string>();
        const string Recipe = "models:\n  a: fixture/repository:Q4_0\npresets:\n  p:\n    args:\n      model: model://a\n";
        async Task<ScopeContext> Project(string name, params string[] files)
        {
            var folder = Path.Combine(root, name); Directory.CreateDirectory(folder);
            var context = ScopeContext.Project(Path.Combine(folder, "coquena.yaml"));
            foreach (var file in files)
            {
                File.WriteAllText(Path.Combine(folder, file), Recipe);
                var selection = new RecipeSelection(folder, [file], folder);
                await new CombinationPreparation(context).PrepareAsync(selection, new Initial(context, old));
            }
            new ProjectIndex(home).Refresh(new ScopeStore(context));
            return context;
        }
        // Global intent imported into the home, as coquena import leaves it.
        var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "coquena.yaml"), "name: shared\nmodels:\n  a: fixture/repository:Q4_0\n");
        var global = ScopeContext.Global(home);
        await new RecipeImporter(global).ImportAsync(new(source), new Initial(global, old), select: "model");
        var two = await Project("a-two", "coquena.yaml", "other.yaml");
        var broken = await Project("b-broken", "coquena.yaml");
        File.WriteAllText(Path.Combine(broken.Base, "coquena.yaml"), "models: [\n");
        var missing = await Project("c-missing", "coquena.yaml", "gone.yaml");
        File.Delete(Path.Combine(missing.Base, "gone.yaml"));
        var moved = await Project("d-moved", "coquena.yaml");
        Directory.Move(moved.Base, moved.Base + "-elsewhere");

        var scopes = BulkUpdate.Discover(home);
        Check(scopes.Count == 5 && scopes[0].Context!.IsGlobal && scopes[0].Units.Count == 1, "global scope first, then one per known project: " +
            string.Join("; ", scopes[0].Skipped.Select(s => s.Code)) + scopes[0].Failure);
        var globalScope = scopes[0]; scopes = scopes.Skip(1).ToArray();
        Check(scopes[0].Units.Count == 2, "every registered combination is visited");
        Check(scopes[2].Units.Count == 1 && scopes[2].Skipped.Count == 1, "a combination with a missing file is skipped");
        Check(scopes[3].Context is null && scopes[3].Units.Count == 0 && scopes[3].Skipped.Count == 1, "an inaccessible project is reported and skipped");

        var updated = await BulkUpdate.RunAsync(scopes, (context, selections) => new RecipeUpdatePlans(context).UpdateAsync(selections, none, probe));
        var globalPlan = (await BulkUpdate.RunAsync([globalScope], (context, selections) => new RecipeUpdatePlans(context).UpdateAsync(selections, none, probe))).Single().Units.Single();
        Check(globalPlan.Report?["resources"]![0]!["status"]!.GetValue<string>() == "update-available", "global update: " + globalPlan.Code + globalPlan.Message);
        var globalTransport = new Transport(next);
        var globalUpgrade = await BulkUpdate.RunAsync([globalScope], (context, selections) => new RecipeUpgrade(context)
            .ApplyAsync(selections, none, hardware, globalTransport, globalTransport, (_, _, _) => Task.CompletedTask));
        Check(globalUpgrade.Single().Units.Single().Report?["applied"]!.GetValue<int>() == 1 && BulkUpdate.Cleanable(globalUpgrade).Single().IsGlobal, "global upgrade");
        Check(updated[1].Units.Single().Code is not null && updated[2].Units.Single().Report is not null, "an invalid recipe does not stop the rest");

        var transport = new Transport(next);
        var upgraded = await BulkUpdate.RunAsync(scopes, (context, selections) => new RecipeUpgrade(context)
            .ApplyAsync(selections, none, hardware, transport, transport, (_, _, _) => Task.CompletedTask));
        Check(upgraded[0].Units.All(u => u.Report?["applied"]!.GetValue<int>() == 1) && upgraded[2].Units.Single().Report is not null,
            "each combination applies its own plan");
        var cleanable = BulkUpdate.Cleanable([.. globalUpgrade, .. upgraded]);
        Check(cleanable.Select(c => c.Base).SequenceEqual([global.Base, two.Base, missing.Base]), "only scopes whose upgrade succeeded are cleaned");

        JsonObject Report(string status, string upgrade, bool? allowed = null)
        {
            var resource = new JsonObject { ["status"] = status, ["upgrade-status"] = upgrade };
            if (allowed is not null) resource["upgrade-allowed"] = allowed;
            return new() { ["resources"] = new JsonArray((JsonNode)resource) };
        }
        Check(BulkUpdate.Succeeded(Report("update-available", "blocked", false)) && BulkUpdate.Succeeded(Report("not-prepared", "blocked")),
            "a pinned or unprepared resource does not prevent cleaning");
        Check(!BulkUpdate.Succeeded(Report("query-failed", "blocked")), "a failed query prevents cleaning");

        var timedOut = await BulkUpdate.RunAsync(scopes, (_, _) => throw new TaskCanceledException("slow"));
        Check(timedOut.SelectMany(r => r.Units).All(u => u.Code == "timeout") && timedOut.Count == scopes.Count, "a timeout does not stop the other scopes");

        static int Installations(ScopeContext c) => new ScopedModels(c).List().Sum(r => r!["installations"]!.AsArray().Count);
        var before = Installations(two);
        using var output = new StringWriter(); using var error = new StringWriter();
        Check(CleanupCli.Unattended(cleanable, home, output, error), "unattended cleanup: " + error);
        Check(Installations(two) < before, "replaced installations are removed: " + output);

        foreach (var args in new string[][] { ["update", "--auto-clean"], ["update", "--all", "--global"], ["upgrade", "--all", "--select", "model://a"], ["upgrade", "--all", "-f", "x.yaml"] })
            Check(UpdateCli.Run(args, TextWriter.Null, TextWriter.Null) == 2, "rejected: " + string.Join(' ', args));
        Console.WriteLine($"BulkUpdateTests passed: {checks} checks");
    }
}
