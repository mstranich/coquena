using Coquena.Backends;
using Coquena.Downloads;
using Coquena.Models;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Servers;
using Coquena.Storage;

namespace Coquena;

public static class ImportCli
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try { return RunAsync(args, output, error).GetAwaiter().GetResult(); }
        catch (Exception e) when (e is StorageException or RecipeException or BackendException or ModelSourceException or DownloadException or
            Contracts.ContractException or Configuration.ConfigurationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or ArgumentException or HttpRequestException or OperationCanceledException)
        {
            var code = e switch
            {
                StorageException s => s.Code,
                RecipeException r => r.Code,
                BackendException b => b.Code,
                ModelSourceException m => m.Code,
                DownloadException d => d.Code,
                OperationCanceledException => "cancelled",
                _ => "import-error"
            };
            var detail = e is StorageException or RecipeException or BackendException or ModelSourceException or DownloadException or OperationCanceledException ? e.Message : Messages.ImportIncomplete;
            error.WriteLine(Messages.OutputErrorSummary.Format(code, detail));
            return e is OperationCanceledException ? 130 : code.Contains("integrity", StringComparison.Ordinal) ? 6 :
                code == "file-unreadable" ? 7 :
                code.Contains("conflict", StringComparison.Ordinal) || code is "import-busy" or "publication-pending" or "interaction-required" ? 3 :
                code is "publication-unsupported" or "unsupported-argument-destination" or "backend-incompatible" ? 5 :
                code is "publication-rejected" or "preset-load-failed" || e is System.ComponentModel.Win32Exception ? 8 :
                e is ArgumentException or RecipeException ? 2 : e is HttpRequestException ? 4 : 7;
        }
    }

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        IModelSelectionInteraction? interaction = null, Func<string, bool>? confirm = null, CancellationToken cancellation = default)
    {
        var positional = new List<string>(); var files = new List<string>(); var env = new List<string>(); var replace = new List<string>();
        string? select = null, basePath = null; bool force = false, asDefault = false, end = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i] switch { "-f" => "--file", "--base" => "--project-directory", "-g" => "--global", _ => args[i] };
            if (end) { positional.Add(arg); continue; }
            if (arg == "--") { end = true; continue; }
            if (arg is "--file" or "--env-file" or "--replace" or "--select" or "--project-directory")
            {
                if (++i == args.Length || arg is "--select" or "--project-directory" && !seen.Add(arg)) throw new ArgumentException(Messages.ImportOptionRepeated);
                switch (arg)
                {
                    case "--file": files.Add(args[i]); break;
                    case "--env-file": env.Add(args[i]); break;
                    case "--replace": replace.Add(args[i]); break;
                    case "--select": select = args[i]; break;
                    default: basePath = args[i]; break;
                }
            }
            else if (arg is "--force" or "--as-default" or "--private" or "--global")
            {
                if (!seen.Add(arg)) throw new ArgumentException(Messages.ImportRepeated);
                force |= arg == "--force"; asDefault |= arg == "--as-default";
            }
            else if (arg.StartsWith('-')) throw new ArgumentException(Messages.ImportUnknownOption);
            else positional.Add(arg);
        }
        if (positional.Count != 2 || positional[0] != "import") throw new ArgumentException(Messages.ImportUsage);
        var source = new RecipeSelection(Environment.CurrentDirectory, new[] { positional[1] }.Concat(files), basePath, env);
        var context = ScopeContext.Global(Home.Resolve());
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(120) };
        using var transport = new OfficialArtifactTransport();
        var resources = new ScopedCombinationResources(context, HardwareProbe.Inspect(), new HuggingFaceStore(http), transport,
            interaction ?? new ConsoleModelSelectionInteraction(), warning: message => error.WriteLine(message), allowNewLocalRevision: true);
        IPresetRouter? Router(string id)
        {
            var store = new ScopeStore(context);
            var active = store.Read().Documents.GetValueOrDefault(store.RuntimeDocumentPath(id, "active"))?["data"];
            if (active?["execution"]?["arguments"]?.AsArray().Any(a => a?.GetValue<string>() == "--models-preset") != true)
                throw new StorageException("publication-unsupported", Messages.ImportNoReloadableIni);
            var host = active["endpoint"]!["host"]!.GetValue<string>() switch { "0.0.0.0" => "127.0.0.1", "::" => "::1", var h => h };
            return new LlamaPresetRouter(http, new UriBuilder("http", host, active["endpoint"]!["port"]!.GetValue<int>()).Uri);
        }
        bool Confirm(string message)
        {
            output.WriteLine(message); output.WriteLine(Messages.ImportApplyQuestion);
            return Console.ReadLine()?.Trim().Equals("a", StringComparison.OrdinalIgnoreCase) == true;
        }
        var result = await new RecipeImporter(context).ImportAsync(source, resources, select, replace, force, asDefault,
            interactive: interaction?.IsInteractive ?? !Console.IsInputRedirected, confirm: confirm ?? Confirm, router: Router, cancellation: cancellation);
        output.WriteLine(result.ReconciledOnly ? Messages.ImportReconciledOnly : result.Confirmed ? Messages.ImportDone(Categories(select)) :
            Messages.ImportPublicationIncomplete.Format(string.Join(", ", result.Pending)));
        if (result.Confirmed && result.Pending.Length != 0) output.WriteLine(Messages.ImportRemaindersKept.Format(string.Join(", ", result.Pending)));
        return result.ExitCode != 0 ? result.ExitCode : result.Confirmed ? 0 : result.WarmupFailed ? 8 : 9;
    }

    // Categories imported: all without --select; a selector such as preset:x counts as its category.
    internal static string[] Categories(string? select) => select is null ? ["service", "presets", "model", "params"] :
        select.Split(",", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Split(":")[0] switch { "preset" => "presets", "companion" or "template" => "model", "param" => "params", var c => c })
            .Distinct().ToArray();
}
