using System.Text.Json.Nodes;
using Coquena.Projects;
using Coquena.Storage;

namespace Coquena.Servers;

// What load and unload need from the router: the state of one entry and the two requests.
public interface IPresetLoader
{
    Task<(bool Loaded, bool Failed)> LoadStateAsync(string name, CancellationToken cancellation);
    Task<bool> RequestLoadAsync(string name, CancellationToken cancellation);
    Task<bool> RequestUnloadAsync(string name, CancellationToken cancellation);
    Task<bool> ProcessingAsync(string name, CancellationToken cancellation);
}

// load and unload of one published preset: the request, then waiting until the router reports
// the final state. Neither starts services nor publishes; both are shared by the CLI and the TUI.
public static class PresetLoad
{
    public static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan UnloadLimit = TimeSpan.FromSeconds(60);

    // A load that fails puts back the version published before and loads it in the same
    // invocation. The failure is still reported: what was asked for did not load.
    public static async Task<string> RunRestoringAsync(ScopeStore target, string serviceId, IPresetRouter publisher, IPresetLoader router,
        string entry, bool load, CancellationToken cancellation, TimeSpan? poll = null, TimeSpan? limit = null)
    {
        try { return await RunAsync(router, entry, load, cancellation, poll, limit); }
        catch (StorageException failure) when (failure.Code == "load-failed")
        {
            if (!await RestoreAsync(target, serviceId, publisher, entry, cancellation)) throw;
            try { await RunAsync(router, entry, true, cancellation, poll, limit); }
            catch (StorageException again) { throw new StorageException(failure.Code, failure.Message + " " + Messages.PreviousPresetNotLoaded.Format(again.Message)); }
            throw new StorageException(failure.Code, failure.Message + " " + Messages.PreviousPresetLoaded);
        }
    }

    // True when an earlier definition of the entry is published again. The composition records
    // who published it, so load works from any folder.
    private static async Task<bool> RestoreAsync(ScopeStore target, string serviceId, IPresetRouter publisher, string entry, CancellationToken cancellation)
    {
        JsonNode? Owner() => PresetPublication.Service(target.Read(), serviceId)["consumers"]?.AsArray()
            .FirstOrDefault(c => c!["presets"]!.AsArray().Any(p => p!["name"]!.GetValue<string>() == entry));
        if (Owner() is not { } owner) return false;
        try
        {
            var origin = owner["source-base"]!.GetValue<string>();
            // A publisher that moved is not looked for, and nothing is written at its old path.
            if (!Directory.Exists(origin)) return false;
            var source = new ScopeStore(owner["source-global"]!.GetValue<bool>() ? ScopeContext.Global(new Home(origin))
                : ScopeContext.Project(Path.Combine(origin, "coquena.yaml")));
            var recipe = source.Read().Documents["local/recipes.json"]["data"]!["recipes"]!.AsArray()
                .Single(r => r!["consumer-id"]?.GetValue<string>() == owner["consumer-id"]!.GetValue<string>())!;
            // Without interaction: if other requests are running, nothing is republished.
            var restored = await new PresetPublication(source, target, serviceId).RestoreFailedAsync(recipe["recipe-id"]!.GetValue<string>(),
                publisher, false, _ => false, cancellation);
            return restored?.Confirmed == true && Owner() is not null;
        }
        // Best effort: whatever prevents restoring, the load failure is what gets reported.
        catch (Exception) when (!cancellation.IsCancellationRequested)
        { return false; }
    }

    public static async Task<string> RunAsync(IPresetLoader router, string entry, bool load, CancellationToken cancellation,
        TimeSpan? poll = null, TimeSpan? limit = null)
    {
        var interval = poll ?? TimeSpan.FromMilliseconds(250);
        var (loaded, _) = await router.LoadStateAsync(entry, cancellation);
        if (load == loaded) return (load ? Messages.PresetAlreadyLoaded : Messages.PresetNotLoaded).Format(entry);
        if (!await (load ? router.RequestLoadAsync(entry, cancellation) : router.RequestUnloadAsync(entry, cancellation)))
            throw new StorageException(load ? "load-rejected" : "unload-rejected", (load ? Messages.PresetLoadRejected : Messages.PresetUnloadRejected).Format(entry));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var end = limit ?? (load ? LoadLimit : UnloadLimit);
        while (true)
        {
            var (now, failed) = await router.LoadStateAsync(entry, cancellation);
            if (load && failed) throw new StorageException("load-failed", Messages.PresetLoadFailed.Format(entry));
            if (now == load) return (load ? Messages.PresetLoadDone : Messages.PresetUnloadDone).Format(entry);
            if (clock.Elapsed >= end) throw new StorageException(load ? "load-timeout" : "unload-timeout", Messages.PresetStateTimeout.Format(entry, (int)end.TotalSeconds));
            await Task.Delay(interval, cancellation);
        }
    }
}
