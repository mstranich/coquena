using System.Text.Json.Nodes;
using Coquena.Projects;
using Coquena.Recipes;
using Coquena.Servers;
using Coquena.Storage;
using Coquena.Backends;
using Coquena.Configuration;

namespace Coquena.Tests;

internal static class PresetPublicationTests
{
    public static async Task RealRouter(string executable, string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) throw new ArgumentException("El directorio debe estar vacío.");
        Directory.CreateDirectory(folder);
        var home = new Home(Path.Combine(folder, "home")); var target = new ScopeStore(ScopeContext.Global(home));
        var registry = new RecipeRegistry(target); var recipe = registry.Register(["service.yaml"], "shared");
        var service = registry.RegisterService(recipe.RecipeId);
        registry.SetDefaultService(service.ServiceId);
        using var portProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        portProbe.Start(); var port = ((System.Net.IPEndPoint)portProbe.LocalEndpoint).Port; portProbe.Stop();
        var endpoint = new Uri($"http://127.0.0.1:{port}");
        var lifecycle = new ScopedServiceProcess(target, Console.Out);
        var plan = new ScopedStartPlan(executable, ["--host", "127.0.0.1", "--port", port.ToString(), "--no-models-autoload"],
            Path.Combine(folder, "router.log"), "fixture", new JsonObject(), new JsonArray(),
            new JsonObject { ["host"] = "127.0.0.1", ["port"] = port }, new Uri(endpoint, "/health"),
            TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100), PresetIni: true);
        await lifecycle.StartAsync(service.ServiceId, plan);
        try
        {
            using var http = new HttpClient(); var router = new LlamaPresetRouter(http, endpoint);
            var consumers = new List<(ScopeStore Store, RecipeIdentity Recipe)>();
            foreach (var name in new[] { "coding", "news" })
            {
                var directory = Path.Combine(folder, name); Directory.CreateDirectory(directory);
                var file = Path.Combine(directory, "coquena.yaml"); File.WriteAllText(file, "name: " + name + "\n");
                var store = new ScopeStore(ScopeContext.Project(file));
                consumers.Add((store, new RecipeRegistry(store).EnsureProjectConsumer([file], name)));
            }
            var missing = Path.Combine(folder, "missing.gguf");
            PublishedPreset Preset(string name, int context = 1024, bool warmup = false) => new(name,
                $"[{name}]\nctx-size={context}\nmodel={missing}\nn-gpu-layers=0\n", [], new JsonArray(), warmup);
            var a = new PresetPublication(consumers[0].Store, target, service.ServiceId);
            var b = new PresetPublication(consumers[1].Store, target, service.ServiceId);
            async Task Publish(PresetPublication manager, RecipeIdentity owner, PublishedPreset[] presets)
            {
                var result = await manager.PublishAsync(owner.RecipeId, presets, "fixture", owner.RegisteredName, false, true, _ => true, router);
                if (!result.Confirmed) throw new Exception("Publicación real no confirmada.");
            }
            await Publish(a, consumers[0].Recipe, [Preset("coding/chat")]);
            await Publish(b, consumers[1].Recipe, [Preset("news/summary")]);
            if ((await router.ObserveAsync(default)).Count != 2) throw new Exception("Falta consumidor real.");
            await Publish(a, consumers[0].Recipe, [Preset("coding/chat", 1536)]);
            var catalog = await router.ObserveAsync(default);
            if (!catalog.All(p => p!["status"]!["value"]!.GetValue<string>() == "unloaded")) throw new Exception("Publicar provocó carga.");
            await Publish(a, consumers[0].Recipe, []);
            catalog = await router.ObserveAsync(default);
            if (catalog.Count != 1 || catalog[0]!["id"]!.GetValue<string>() != "news/summary") throw new Exception("Retirada real alteró consumidor ajeno.");
            var failed = await b.PublishAsync(consumers[1].Recipe.RecipeId, [Preset("news/summary", 1536, warmup: true), Preset("news/success", 2048)], "fixture", "news", false, true, _ => true, router);
            var partialCatalog = await router.ObserveAsync(default);
            if (!failed.Confirmed || !failed.WarmupFailed || !partialCatalog.Any(p => p!["id"]!.GetValue<string>() == "news/summary") ||
                !partialCatalog.Any(p => p!["id"]!.GetValue<string>() == "news/success" && p["status"]!["args"]!.AsArray().Any(a => a?.GetValue<string>() == "2048")))
                throw new Exception("No restauró tras fallo real de carga.");
            var priorHome = Environment.GetEnvironmentVariable("COQUENA_HOME");
            Environment.SetEnvironmentVariable("COQUENA_HOME", home.Root);
            try
            {
                var cliFolder = Path.Combine(folder, "cli-project"); Directory.CreateDirectory(cliFolder);
                var weights = Path.Combine(cliFolder, "fixture.gguf");
                using (var writer = new BinaryWriter(File.Create(weights)))
                { writer.Write("GGUF"u8); writer.Write(3u); writer.Write(0ul); writer.Write(0ul); }
                var yaml = Path.Combine(cliFolder, "coquena.yaml");
                const string definition = """
                    name: cli
                    service:
                      backend:
                        executable: ./unused-missing.exe
                    parameters:
                        custom-batch:
                          type: integer
                          scope: preset
                          emit: {ini: {name: batch-size, mode: value}}
                    models:
                      tiny:
                        files: [./fixture.gguf]
                    presets:
                      first:
                        args:
                          model: model://tiny
                          ctx-size: 1024
                          custom-batch: 512
                          ubatch-size: 128
                          parallel: 2
                          n-cpu-moe: 1
                      second:
                        enable: false
                        args:
                          model: model://tiny
                          batch-size: 256
                    """;
                File.WriteAllText(yaml, definition);
                var decision = new Decisions();
                void Cli(int expected, params string[] arguments)
                {
                    using var output = new StringWriter(); using var error = new StringWriter();
                    var result = PublicationCli.Run(arguments.Concat(new[] { "--base", cliFolder }).ToArray(), output, error, decision);
                    if (result != expected) throw new Exception($"CLI {string.Join(' ', arguments)}: {result}; {error}");
                }
                Cli(0, "up");
                if (!(await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "cli/first")) throw new Exception("CLI no publicó.");
                async Task CheckBatch(string name, string expected)
                {
                    var args = (await router.ObserveAsync(default)).Single(p => p!["id"]!.GetValue<string>() == name)!["status"]!["args"]!.AsArray()
                        .Select(a => a!.GetValue<string>()).ToArray();
                    var index = Array.IndexOf(args, "--batch-size");
                    if (index < 0 || args[index + 1] != expected) throw new Exception("El router no conservó batch-size independiente: " + name);
                }
                await CheckBatch("cli/first", "512");
                File.WriteAllText(yaml, definition.Replace("custom-batch: 512", "custom-batch: 768"));
                Cli(0, "up");
                await CheckBatch("cli/first", "768");
                // A load that failed earlier does not consume the next up: it publishes the edited recipe.
                if (await router.WarmupAsync("cli/first", default)) throw new Exception("La fixture sin tensores cargó.");
                File.WriteAllText(yaml, definition.Replace("custom-batch: 512", "custom-batch: 640"));
                Cli(0, "up");
                await CheckBatch("cli/first", "640");
                File.WriteAllText(yaml, definition.Replace("custom-batch: 512", "custom-batch: 768"));
                Cli(0, "up");
                await CheckBatch("cli/first", "768");
                if (new RecipeRegistry(new ScopeStore(ScopeContext.Project(yaml))).Resources().Any(r => r.Kind == "backend")) throw new Exception("Publicar preparó backend propio no seleccionado.");
                var overlay = Path.Combine(cliFolder, "coquena.local.yaml");
                File.WriteAllText(overlay, "presets:\n  first:\n    enable: false\n  second:\n    enable: true\n");
                decision.AllowConfirm = false;
                var confirmations = decision.Confirmations;
                Cli(0, "up", "-f", "coquena.yaml", "-f", "coquena.local.yaml");
                if (decision.Confirmations != confirmations) throw new Exception("Publicar entradas ociosas pidió confirmación.");
                decision.AllowConfirm = true;
                Cli(0, "up", "-f", "coquena.yaml", "-f", "coquena.local.yaml");
                catalog = await router.ObserveAsync(default);
                if (catalog.Any(p => p!["id"]!.GetValue<string>() == "cli/first") || !catalog.Any(p => p!["id"]!.GetValue<string>() == "cli/second")) throw new Exception("CLI no reconcilió combinación.");
                Cli(0, "apply", "first");
                await CheckBatch("cli/first", "768");
                await CheckBatch("cli/second", "256");
                if ((await router.ObserveAsync(default)).Count(p => p!["id"]!.GetValue<string>().StartsWith("cli/")) != 2) throw new Exception("Apply individual reemplazó el conjunto.");
                Cli(0, "preset", "withdraw", "first");
                if ((await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "cli/first")) throw new Exception("Withdraw por clave no retiró la entrada.");
                Cli(0, "apply", "first");
                File.WriteAllText(yaml, definition.Replace("name: cli", "name: changed"));
                Cli(0, "withdraw", "cli/first");
                catalog = await router.ObserveAsync(default);
                if (catalog.Any(p => p!["id"]!.GetValue<string>() == "cli/first") || !catalog.Any(p => p!["id"]!.GetValue<string>() == "cli/second") ||
                    !catalog.Any(p => p!["id"]!.GetValue<string>() == "news/success")) throw new Exception("Withdraw por nombre publicado alteró entradas ajenas o no retiró la propia.");
                Cli(2, "withdraw", "news/success");
                Cli(2, "withdraw", "absent");
                // A declared preset that is not published is a notice, not an error.
                Cli(0, "withdraw", "first");
                Cli(0, "withdraw", "changed/first");
                // apply accepts recipe/key like withdraw, and rejects another recipe's prefix.
                Cli(2, "apply", "other/first");
                Cli(2, "apply", "changed/absent");
                Cli(0, "apply", "changed/first");
                if (!(await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>().EndsWith("/first", StringComparison.Ordinal)))
                    throw new Exception("Apply por receta/clave no publicó el preset.");
                Cli(0, "withdraw", "first");
                var alternate = registry.Register(["alternate.yaml"], "alternate"); var alternateService = registry.RegisterService(alternate.RecipeId);
                registry.SetDefaultService(alternateService.ServiceId);
                // A global chosen by name receives the presets although it is not the default,
                // and keeping an own service block does not divert the destination.
                var namedService = registry.Services().Single(s => s.ServiceId == service.ServiceId).Name;
                var namedFolder = Path.Combine(folder, "named-project"); Directory.CreateDirectory(namedFolder);
                File.Copy(weights, Path.Combine(namedFolder, "fixture.gguf"));
                File.WriteAllText(Path.Combine(namedFolder, "coquena.yaml"), definition.Replace("name: cli", $"name: named\npublish-to: {namedService}"));
                using (var namedOutput = new StringWriter())
                using (var namedError = new StringWriter())
                {
                    if (PublicationCli.Run(["up", "--base", namedFolder], namedOutput, namedError, decision) != 0 ||
                        !(await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "named/first"))
                        throw new Exception("publish-to por nombre no publicó en el global elegido: " + namedError);
                    if (PublicationCli.Run(["down", "--base", namedFolder], namedOutput, namedError, decision) != 0 ||
                        (await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "named/first"))
                        throw new Exception("Down no retiró del global nombrado: " + namedError);
                    File.WriteAllText(Path.Combine(namedFolder, "coquena.yaml"), definition.Replace("name: cli", "name: named\npublish-to: absent"));
                    if (PublicationCli.Run(["up", "--base", namedFolder], namedOutput, namedError, decision) == 0 ||
                        !namedError.ToString().Contains("unknown-service", StringComparison.Ordinal))
                        throw new Exception("Un global inexistente no falló sin sustituto: " + namedError);
                }
                File.WriteAllText(yaml, "invalid: edited-after-publication\n");
                Cli(0, "down");
                if ((await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>().StartsWith("cli/"))) throw new Exception("Down no retiró destino guardado tras cambiar alias/YAML.");
                registry.SetDefaultService(service.ServiceId);
                File.WriteAllText(yaml, definition.Replace("name: cli", "name: renamed"));
                Cli(0, "up");
                if (!(await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "renamed/first")) throw new Exception("Down/up no adoptó nombre vigente.");
                var shifted = cliFolder + "-moved"; Directory.Move(cliFolder, shifted); cliFolder = shifted;
                Cli(0, "down");
                if ((await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>().StartsWith("renamed/"))) throw new Exception("Down tras traslado perdió identidad.");
                if (decision.Starts != 0 || decision.Confirmations != 0) throw new Exception("Un router ocioso pidió autorización de inicio o publicación.");
                var selfFolder = Path.Combine(folder, "self-project"); Directory.CreateDirectory(selfFolder);
                File.Copy(weights.Replace("cli-project", "cli-project-moved"), Path.Combine(selfFolder, "fixture.gguf"));
                using var selfPortProbe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                selfPortProbe.Start(); var selfPort = ((System.Net.IPEndPoint)selfPortProbe.LocalEndpoint).Port; selfPortProbe.Stop();
                var selfYaml = Path.Combine(selfFolder, "coquena.yaml");
                File.WriteAllText(selfYaml, $"name: own\npublish-to: self\nservice:\n  backend:\n    executable: '{executable.Replace('\\', '/')}'\n  server:\n    args:\n      host: 127.0.0.1\n      port: {selfPort}\n    health:\n      url: http://127.0.0.1:{selfPort}/health\nmodels:\n  tiny:\n    files: [./fixture.gguf]\npresets:\n  local:\n    args:\n      model: model://tiny\n");
                using var ownOutput = new StringWriter(); using var ownError = new StringWriter();
                var ownDecision = new Decisions { AllowStart = false };
                if (PublicationCli.Run(["up", "--private", "--base", selfFolder], ownOutput, ownError, ownDecision) != 8 || ownDecision.Starts != 1)
                    throw new Exception("Up no pidió autorización para destino detenido.");
                var ownStore = new ScopeStore(ScopeContext.Project(selfYaml));
                var ownService = new RecipeRegistry(ownStore).FindProjectService([selfYaml]);
                var ownIni = new PresetPublication(ownStore, ownStore, ownService.ServiceId).IniPath.Replace('\\', '/');
                File.WriteAllText(selfYaml, File.ReadAllText(selfYaml).Replace($"      port: {selfPort}\n",
                    $"      port: {selfPort}\n      models-preset: '{ownIni}'\n"));
                var ownLifecycle = new ScopedServiceProcess(ownStore);
                try
                {
                    ownDecision.AllowStart = true;
                    var ownResult = PublicationCli.Run(["up", "--start-service", "--private", "--base", selfFolder], ownOutput, ownError, ownDecision);
                    if (ownResult != 0 || ownDecision.Starts != 1 || ownDecision.Confirmations != 0) throw new Exception($"Up --start-service: {ownResult}; {ownError}");
                    var firstInstance = ownStore.Read().Documents.Values.Single(d => d["kind"]!.GetValue<string>() == "active")["data"]!["instance-id"]!.GetValue<string>();
                    if (PublicationCli.Run(["up", "--start-service", "--private", "--base", selfFolder], ownOutput, ownError, ownDecision) != 0 ||
                        firstInstance != ownStore.Read().Documents.Values.Single(d => d["kind"]!.GetValue<string>() == "active")["data"]!["instance-id"]!.GetValue<string>())
                        throw new Exception("Reutilización self fallida.");
                    File.WriteAllText(selfYaml, File.ReadAllText(selfYaml).Replace("publish-to: self", "publish-to: global"));
                    if (PublicationCli.Run(["up", "--private", "--base", selfFolder], ownOutput, ownError, ownDecision) != 0 ||
                        !(await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "own/local"))
                        throw new Exception("Cambio de destino no conservó publicaciones independientes.");
                    if (PublicationCli.Run(["down", "--base", selfFolder], ownOutput, ownError, ownDecision) != 0 || !ownLifecycle.Reconcile(ownService.ServiceId))
                        throw new Exception("Down detuvo servicio propio.");
                    if ((await router.ObserveAsync(default)).Any(p => p!["id"]!.GetValue<string>() == "own/local")) throw new Exception("Down no retiró todos los destinos registrados.");
                    // A preload failing at start does not consume the up: one invocation publishes the current recipe.
                    File.WriteAllText(selfYaml, File.ReadAllText(selfYaml).Replace("publish-to: global", "publish-to: self"));
                    ownLifecycle.Stop(ownService.ServiceId, () => true);
                    var ownConsumer = new RecipeRegistry(ownStore).EnsureProjectConsumer([selfYaml], "own");
                    await new PresetPublication(ownStore, ownStore, ownService.ServiceId).PublishAsync(ownConsumer.RecipeId,
                        [Preset("own/broken", warmup: true)], "fixture", "own", true, true, _ => true, null);
                    using var retryOutput = new StringWriter(); using var retryError = new StringWriter();
                    var retried = PublicationCli.Run(["up", "--start-service", "--private", "--base", selfFolder], retryOutput, retryError, ownDecision);
                    var ini = File.ReadAllText(ownIni);
                    if (retried != 0 || !ini.Contains("[own/local]") || ini.Contains("[own/broken]"))
                        throw new Exception($"Up tras fallo de precarga al iniciar: {retried}; {retryOutput}{retryError}");
                }
                finally { ownLifecycle.Stop(ownService.ServiceId, () => true); }
            }
            finally { Environment.SetEnvironmentVariable("COQUENA_HOME", priorHome); }
            Console.WriteLine("OK: publicación real de dos consumidores, cambio, retirada y restauración tras carga fallida; sin inferencia.");
            Console.WriteLine("OK: CLI up/down, capas, apply/withdraw, alias cambiado, YAML editado, rename y traslado; decisiones explícitas de interfaz.");
            Console.WriteLine("OK: CLI self, autorización de inicio, --start-service separado de decisión de publicación y down sin detener proceso.");
            lifecycle.Stop(service.ServiceId, () => true);
            Environment.SetEnvironmentVariable("COQUENA_HOME", home.Root);
            try
            {
                using var stoppedOutput = new StringWriter(); using var stoppedError = new StringWriter();
                var stoppedDecision = new Decisions();
                var newsBase = consumers[1].Store.Context.Base;
                if (PublicationCli.Run(["withdraw", "news/summary", "--base", newsBase], stoppedOutput, stoppedError, stoppedDecision) != 0 ||
                    File.ReadAllText(b.IniPath).Contains("[news/summary]") || !File.ReadAllText(b.IniPath).Contains("[news/success]"))
                    throw new Exception("Withdraw sobre router detenido no retiró sólo la entrada seleccionada: " + stoppedError);
                if (PublicationCli.Run(["down", "--base", newsBase], stoppedOutput, stoppedError, stoppedDecision) != 0 ||
                    File.ReadAllText(b.IniPath) != "version=1\n" || lifecycle.Reconcile(service.ServiceId) || stoppedDecision.Starts != 0)
                    throw new Exception("Down sobre router detenido falló o inició el proceso: " + stoppedError);
                Console.WriteLine("OK: withdraw y down tras detener router real; INI actualizado sin iniciar proceso.");
            }
            finally { Environment.SetEnvironmentVariable("COQUENA_HOME", priorHome); }
            await b.PublishAsync(consumers[1].Recipe.RecipeId, [Preset("news/startup", warmup: true)], "fixture", "news", true, true, _ => true, null);
            var checkedBefore = target.Read().Documents.Values.Single(d => d["kind"]!.GetValue<string>() == "last-good")["data"]!["checked-at"]!.GetValue<string>();
            try
            {
                await lifecycle.StartAsync(service.ServiceId, plan with { LogPath = Path.Combine(folder, "restart.log") });
                throw new Exception("Falta fallo de precarga al iniciar.");
            }
            catch (StorageException e) when (e.Code == "preset-warmup-failed")
            {
                if (!lifecycle.Reconcile(service.ServiceId) || checkedBefore != target.Read().Documents.Values.Single(d => d["kind"]!.GetValue<string>() == "last-good")["data"]!["checked-at"]!.GetValue<string>())
                    throw new Exception("Fallo de precarga ocultó salud o promovió última buena.");
            }
            Console.WriteLine("OK: precarga declarada al iniciar; fallo por entrada conserva proceso disponible y no promueve última buena.");
        }
        finally { lifecycle.Stop(service.ServiceId, () => true); }
    }

    private sealed class Decisions : IPublicationInteraction
    {
        public bool Available => true;
        public int Starts, Confirmations;
        public bool AllowStart = true;
        public bool AllowConfirm = true;
        public bool Confirm(string diagnostic) { Confirmations++; return AllowConfirm; }
        public bool StartService() { Starts++; return AllowStart; }
    }

    public static async Task Run()
    {
        var checks = 0;
        void Check(bool condition, string detail) { if (!condition) throw new Exception(detail); checks++; }
        var root = Path.Combine(TestPaths.Base, "coquena-publication-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        (ScopeStore Store, RecipeIdentity Recipe) Consumer(string name)
        {
            var folder = Path.Combine(root, name); Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "coquena.yaml"); File.WriteAllText(path, "name: " + name + "\n");
            var store = new ScopeStore(ScopeContext.Project(path));
            var recipe = new RecipeRegistry(store).EnsureProjectConsumer([path], name);
            return (store, recipe);
        }
        var globalContext = ScopeContext.Global(new Home(Path.Combine(root, "home")));
        var target = new ScopeStore(globalContext); var globals = new RecipeRegistry(target);
        var targetRecipe = globals.Register(["service.yaml"], "shared"); var service = globals.RegisterService(targetRecipe.RecipeId);
        globals.SetDefaultService(service.ServiceId);
        var a = Consumer("coding"); var b = Consumer("news");
        var manager = new PresetPublication(a.Store, target, service.ServiceId);
        var second = new PresetPublication(b.Store, target, service.ServiceId);
        var router = new Router(manager.IniPath);
        PublishedPreset Preset(string name, string model = "fixture.gguf", bool warmup = false) => new(name,
            "[" + name + "]\nmodel=" + model + "\n", ["--model", model], new JsonArray(), warmup);
        async Task<PublicationResult> Publish(PresetPublication manager, RecipeIdentity recipe, PublishedPreset[] presets, bool stopped = false,
            bool interactive = true, Func<string, bool>? confirm = null) => await manager.PublishAsync(recipe.RecipeId, presets,
                "combination", recipe.RegisteredName, stopped, interactive, confirm ?? (_ => true), stopped ? null : router);
        var confirmed = await Publish(manager, a.Recipe, [Preset("coding/chat")]);
        Check(confirmed.Confirmed && router.Reloads == 1, "publish observes exact arguments after one reload");
        try
        {
            var conflict = Preset("coding/chat") with { Ini = "[coding/chat]\nchat-template=chatml\nchat-template-file=mine.jinja\n" };
            await Publish(manager, a.Recipe, [conflict]);
            throw new Exception("effective template conflict published");
        }
        catch (StorageException e)
        {
            Check(e.Code == "argument-conflicts" && router.Reloads == 1, "rejects a conflicting preset before changing the router");
        }
        var newsPreset = Preset("news/summary") with { Ini = "[news/summary]\nmodel=fixture.gguf\nspec-draft-model=draft.gguf\n" };
        await Publish(second, b.Recipe, [newsPreset]);
        Check(router.Catalog.Count == 2 && File.ReadAllText(manager.IniPath).Contains("coding/chat"), "second consumer combines with first");
        router.TransformObservation = observed =>
        {
            var news = observed.SingleOrDefault(p => p!["id"]!.GetValue<string>() == "news/summary");
            if (news is not null) news["status"]!["preset"] = "[news/summary]\nmodel=fixture.gguf\nmodel-draft=draft.gguf\n";
            observed.Add((JsonNode)new JsonObject { ["id"] = "external/other", ["status"] = new JsonObject() });
        };
        var unchangedReloads = router.Reloads;
        Check((await Publish(manager, a.Recipe, [Preset("coding/chat")])).Confirmed && router.Reloads == unchangedReloads,
            "unchanged local consumer ignores foreign alias differences and unrelated observed entries");
        await Publish(manager, a.Recipe, [Preset("coding/other")]);
        Check(router.Catalog.Count == 2 && router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "news/summary") &&
            !router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "coding/chat"), "new combination replaces only current project contribution");
        Check(File.ReadAllText(manager.IniPath).Contains(newsPreset.Ini), "foreign published definition preserved byte for byte despite observed normalization");
        var foreignObservation = router.TransformObservation;
        router.TransformObservation = observed =>
        {
            foreignObservation(observed);
            observed.Single(p => p!["id"]!.GetValue<string>() == "coding/other")!["status"]!["preset"] = "[coding/other]\nmodel=changed.gguf\n";
        };
        try { await Publish(manager, a.Recipe, [Preset("coding/other")]); throw new Exception("expected own-scope conflict"); }
        catch (StorageException e) when (e.Code == "remote-composition-conflict")
        { Check(router.Reloads == unchangedReloads + 1, "own consumer drift still blocks before changing INI"); }
        router.TransformObservation = foreignObservation;
        var speculative = Preset("coding/other") with { Ini = "[coding/other]\nmodel=fixture.gguf\nspec-draft-p-min=0.70\nspec-draft-model=draft.gguf\n" };
        router.TransformObservation = observed =>
        {
            foreignObservation(observed);
            var coding = observed.SingleOrDefault(p => p!["id"]!.GetValue<string>() == "coding/other");
            if (coding is not null && coding["status"]!["args"]!.AsArray().Any(a => a?.GetValue<string>() == "--spec-draft-p-min"))
                coding["status"]!["preset"] = "[coding/other]\nmodel=fixture.gguf\ndraft-p-min=0.70\nmodel-draft=draft.gguf\n";
        };
        Check((await Publish(manager, a.Recipe, [speculative])).Confirmed && (await Publish(manager, a.Recipe, [speculative])).Confirmed,
            "real publication and repeated up accept backend speculative aliases without injected catalog");
        await Publish(manager, a.Recipe, [Preset("coding/other")]);
        router.TransformObservation = foreignObservation;
        var reloads = router.Reloads;
        await Publish(manager, a.Recipe, [Preset("coding/other")]);
        Check(router.Reloads == reloads, "identical contribution does not reload or warmup");
        try { await Publish(manager, a.Recipe, [Preset("coding/cancel")], confirm: _ => false); throw new Exception("expected cancellation"); }
        catch (OperationCanceledException) { Check(router.Reloads == reloads && !File.ReadAllText(manager.IniPath).Contains("cancel"), "cancel happens before INI mutation"); }
        router.Activity = "coding/other: 1 active request";
        try { await Publish(manager, a.Recipe, [], interactive: false); throw new Exception("expected interaction requirement"); }
        catch (StorageException e) when (e.Code == "interaction-required") { Check(router.Reloads == reloads, "headless publication with activity has no mutation"); }
        router.Activity = null;
        Check((await Publish(manager, a.Recipe, [Preset("coding/other")], interactive: false)).Confirmed && router.Reloads == reloads, "headless idle publication succeeds");
        router.Activity = "Actividad de prueba.";
        try { await Publish(manager, a.Recipe, [Preset("news/summary")]); throw new Exception("expected collision"); }
        catch (StorageException e) when (e.Code == "preset-name-conflict") { Check(router.Reloads == reloads, "collision preserves other ownership"); }
        router.LoseResponse = true;
        var uncertain = await Publish(manager, a.Recipe, [Preset("coding/new")]);
        Check(!uncertain.Confirmed && router.Reloads == reloads + 1, "lost response remains uncertain");
        try { await Publish(second, b.Recipe, []); throw new Exception("expected reservation"); }
        catch (StorageException e) when (e.Code == "publication-pending") { Check(router.Reloads == reloads + 1, "pending operation reserves service"); }
        var reconciled = await manager.ReconcileAsync(a.Recipe.RecipeId, router, false);
        Check(reconciled.Confirmed && router.Reloads == reloads + 1, "observation reconciles without resending mutation");
        router.Reject = true;
        try { await Publish(manager, a.Recipe, [Preset("coding/rejected")]); throw new Exception("expected rejection"); }
        catch (StorageException e) when (e.Code == "publication-rejected")
        { Check(router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "coding/new") && router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "news/summary"), "definite rejection restores selected contribution only"); }
        var warmed = await Publish(manager, a.Recipe, [Preset("coding/new", warmup: true)]);
        Check(warmed.Confirmed && !warmed.WarmupFailed && router.Warmups == 1, "explicit warmup succeeds after confirmed publication");
        await Publish(manager, a.Recipe, [Preset("coding/new", warmup: true)]);
        Check(router.Warmups == 1, "unchanged entry is not warmed again");
        var stale = router.TransformObservation;
        router.TransformObservation = observed =>
        {
            stale?.Invoke(observed);
            observed.Single(p => p!["id"]!.GetValue<string>() == "coding/new")!["status"]!["failed"] = true;
        };
        var retriedLoad = await Publish(manager, a.Recipe, [Preset("coding/new", warmup: true)]);
        Check(retriedLoad.Confirmed && !retriedLoad.WarmupFailed && router.Warmups == 2, "unchanged entry recorded as failed is loaded again");
        router.TransformObservation = stale;
        router.FailWarmup = true;
        var failed = await Publish(manager, a.Recipe, [Preset("coding/new", "failed.gguf", warmup: true), Preset("coding/good", "good.gguf")]);
        Check(failed.Confirmed && failed.WarmupFailed && router.Warmups == 4 &&
            router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "coding/new") && router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "coding/good"),
            "warmup failure restores and reloads the previous entry and preserves successful sibling without restart");
        await Publish(manager, a.Recipe, []);
        Check(router.Catalog.Count == 1 && router.Catalog[0]!["id"]!.GetValue<string>() == "news/summary", "down removes only current consumer");
        router.TransformObservation = null;
        reloads = router.Reloads;
        await Publish(second, b.Recipe, [], stopped: true);
        Check(router.Reloads == reloads && File.ReadAllText(manager.IniPath) == "version=1\n", "stopped withdrawal updates next composition without HTTP");
        var identity = new RecipeRegistry(a.Store).EnsureProjectConsumer([Path.Combine(a.Store.Context.Base, "other.yaml")], "renamed");
        Check(identity.ConsumerId == a.Recipe.ConsumerId, "combination selection does not create another project consumer");
        var snapshot = a.Store.Read();
        Check(snapshot.Documents["local/recipes.json"].ToJsonString().Contains("last-publication-operation"), "prior operation retained for diagnostics");
        var weights = Path.Combine(a.Store.Context.Base, "fixture.gguf");
        using (var writer = new BinaryWriter(File.Create(weights)))
        { writer.Write("GGUF"u8); writer.Write(3u); writer.Write(0ul); writer.Write(0ul); }
        var resource = new Coquena.Models.ScopedModels(a.Store.Context).AddExternal(weights, "protected");
        var installationId = resource.InstallationId;
        var protectedPreset = Preset("coding/protected") with { Resources = new JsonArray(new JsonObject
            { ["resource-id"] = resource.ResourceId, ["installation-id"] = installationId }) };
        router.Catalog = [];
        router.LoseResponse = true;
        await Publish(manager, a.Recipe, [protectedPreset]);
        try { new Coquena.Models.ScopedModels(a.Store.Context).Remove(resource.ResourceId, false); throw new Exception("expected resource protection"); }
        catch (Coquena.Models.ModelSourceException e) when (e.Code == "resource-in-use") { Check(true, "uncertain operation protects consumer resources without a local process"); }
        await manager.ReconcileAsync(a.Recipe.RecipeId, router, false);
        try { new Coquena.Models.ScopedModels(a.Store.Context).Remove(resource.ResourceId, false); throw new Exception("expected active publication protection"); }
        catch (Coquena.Models.ModelSourceException e) when (e.Code == "resource-in-use") { Check(true, "confirmed global publication protects resources owned by project"); }
        await Publish(manager, a.Recipe, []);
        Check(new Coquena.Models.ScopedModels(a.Store.Context).Remove(resource.ResourceId, false).FreedBytes == 0, "confirmed removal releases publication protection without deleting external files");
        try
        {
            await manager.PublishAsync(a.Recipe.RecipeId, [Preset("coding/prepared")], "fixture", "coding", false, true, _ => true, router,
                fault: stage => { if (stage == PublicationStage.IniPublished) throw new IOException("crash before send"); });
            throw new Exception("expected interruption");
        }
        catch (IOException) { Check(true, "prepared phase survives interruption before sending"); }
        reloads = router.Reloads;
        Check((await manager.ReconcileAsync(a.Recipe.RecipeId, router, false)).Confirmed && router.Reloads == reloads && File.ReadAllText(manager.IniPath) == "version=1\n",
            "prepared unsent candidate restored locally after observing old composition");
        await Publish(manager, a.Recipe, [Preset("coding/rename")]);
        var moved = a.Store.Context.Base + "-moved";
        Directory.Move(a.Store.Context.Base, moved);
        a = (new ScopeStore(ScopeContext.Project(Path.Combine(moved, "coquena.yaml"))), a.Recipe);
        manager = new PresetPublication(a.Store, target, service.ServiceId);
        await Publish(manager, a.Recipe, []);
        Check(router.Catalog.Count == 0, "verified directory rename preserves ownership for down");
        await manager.PublishAsync(a.Recipe.RecipeId, [Preset("new-name/chat")], "new-selection", "new-name", false, true, _ => true, router);
        Check(router.Catalog[0]!["id"]!.GetValue<string>() == "new-name/chat", "new up adopts current name after confirmed withdrawal");
        var beforeConflict = File.ReadAllText(manager.IniPath);
        try
        {
            await manager.PublishAsync(a.Recipe.RecipeId, [Preset("new-name/conflict")], "other", "new-name", false, true,
                _ => { new RecipeRegistry(a.Store).Register(["other.yaml"], "concurrent"); return true; }, router);
            throw new Exception("expected revision conflict");
        }
        catch (StorageException e) when (e.Code == "scope-conflict") { Check(File.ReadAllText(manager.IniPath) == beforeConflict, "revision change during interaction rejects before INI mutation"); }
        await Publish(manager, a.Recipe, [Preset("new-name/chat", "original.gguf"), Preset("new-name/sibling", "old-sibling.gguf")]);
        await Publish(manager, a.Recipe, [Preset("new-name/chat", "changed.gguf"), Preset("new-name/sibling", "successful-sibling.gguf")]);
        await Publish(second, b.Recipe, [Preset("news/later")]);
        router.Catalog.Single(p => p!["id"]!.GetValue<string>() == "new-name/chat")!["status"]!["failed"] = true;
        var late = await manager.RestoreFailedAsync(a.Recipe.RecipeId, router, true, _ => true);
        Check(late?.Confirmed == true && late.WarmupFailed && File.ReadAllText(manager.IniPath).Contains("original.gguf") && File.ReadAllText(manager.IniPath).Contains("successful-sibling.gguf") &&
            router.Catalog.Any(p => p!["id"]!.GetValue<string>() == "news/later"), "late observed load failure restores affected entries against current foreign contributions");
        router.Catalog.Single(p => p!["id"]!.GetValue<string>() == "new-name/chat")!["status"]!["failed"] = true;
        reloads = router.Reloads;
        Check(await manager.RestoreFailedAsync(a.Recipe.RecipeId, router, true, _ => true) is null && router.Reloads == reloads,
            "already restored failing snapshot does not trap explicit correction in a restoration loop");
        router.FailAfterReload = "new-name/chat";
        var immediate = await Publish(manager, a.Recipe, [Preset("new-name/chat", "immediate-failure.gguf"), Preset("new-name/sibling", "accepted-sibling.gguf")]);
        Check(immediate.Confirmed && immediate.WarmupFailed && immediate.Restored && File.ReadAllText(manager.IniPath).Contains("accepted-sibling.gguf") &&
            !File.ReadAllText(manager.IniPath).Contains("immediate-failure.gguf"), "failure observed during reload is restored per entry while preserving successful changes");
        await Publish(manager, a.Recipe, [Preset("new-name/chat", "good-load.gguf")]);
        await Publish(manager, a.Recipe, [Preset("new-name/chat", "bad-load.gguf")]);
        router.FailModel = "bad-load.gguf";
        router.Activity = null;
        try { await PresetLoad.RunRestoringAsync(target, service.ServiceId, router, router, "new-name/chat", true, default, TimeSpan.Zero); throw new Exception("expected load failure"); }
        catch (StorageException e) when (e.Code == "load-failed")
        { Check(e.Message.Contains(Messages.PreviousPresetLoaded) && router.LoadedModel == "good-load.gguf" && File.ReadAllText(manager.IniPath).Contains("good-load.gguf"),
            "failed load restores and loads the previous version in the same invocation"); }
        router.Unavailable = true;
        reloads = router.Reloads;
        try { await Publish(manager, a.Recipe, []); throw new Exception("Expected unavailable router to block withdrawal"); }
        catch (StorageException e) when (e.Code == "router-unreachable")
        { Check(router.Reloads == reloads, "unreachable live target blocks withdrawal before reload"); }
        router.Unavailable = false;
        Check(!PresetPublication.Matches(new JsonArray(new JsonObject { ["presets"] = new JsonArray(new JsonObject
            { ["name"] = "test", ["expected-arguments"] = new JsonArray("--model", "new") }) }),
            new JsonArray(new JsonObject { ["id"] = "test", ["status"] = new JsonObject { ["args"] = new JsonArray("--model", "old") } })),
            "matching name alone never certifies a changed definition");
        ParameterDefinition[] parameters = ParameterCatalog.Definitions;
        JsonArray Composition(string ini) => new(new JsonObject { ["presets"] = new JsonArray(new JsonObject
            { ["name"] = "coding/q", ["ini"] = ini, ["expected-arguments"] = new JsonArray() }) });
        JsonArray Catalog(string preset) => new(new JsonObject { ["id"] = "coding/q", ["status"] = new JsonObject { ["preset"] = preset } });
        Check(PresetPublication.Mismatch(Composition("[coding/q]\nspec-draft-p-min = 0.70\n"), Catalog("[coding/q]\ndraft-p-min = 0.70\n"), definitions: parameters) is null &&
            PresetPublication.Mismatch(Composition("[coding/q]\nspec-draft-model = draft.gguf\n"), Catalog("[coding/q]\nmodel-draft = draft.gguf\n"), definitions: parameters) is null,
            "real bundled catalog recognizes official speculative probability and model aliases");
        Check(PresetPublication.Mismatch(Composition("[coding/q]\nperf = false\n"), Catalog("[coding/q]\nno-perf = true\n"), definitions: parameters) is null &&
            PresetPublication.Mismatch(Composition("[coding/q]\nperf = true\n"), Catalog("[coding/q]\nno-perf = true\n"), definitions: parameters) is not null,
            "negative forms invert values rather than acting as same-polarity aliases");
        Check(PresetPublication.Mismatch(Composition("[coding/q]\nc = 4096\n"), Catalog("[coding/q]\nctx-size = 8192\n"), definitions: parameters) is { } changed &&
            changed.Contains("coding/q") && changed.Contains("8192") && changed.Contains("4096"),
            "a real difference names the preset, the argument and both values");
        Check(PresetPublication.Mismatch(Composition("[coding/q]\nctx-size = 4096\n"), new JsonArray(), definitions: parameters) is { } missing && missing.Contains(Messages.ServerIsMissingOnTheServer.Format("coding/q")),
            "a missing preset is named");
        var copy = Path.Combine(root, "copy"); Directory.CreateDirectory(copy);
        foreach (var file in Directory.EnumerateFiles(a.Store.Context.Base, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(a.Store.Context.Base, file)); Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Copy(file, to);
        }
        var copied = new ScopeStore(ScopeContext.Project(Path.Combine(copy, "coquena.yaml")));
        Check(new RecipeRegistry(copied).Recipes().Length == 0 && copied.Read().ScopeId != a.Store.Read().ScopeId, "copied metadata cannot withdraw original contribution");
        var initialContext = ScopeContext.Global(new Home(Path.Combine(root, "initial-global")));
        var resolutions = 0;
        Task<BackendCandidate?> Select()
        {
            resolutions++;
            return Task.FromResult<BackendCandidate?>(new("b11899", "cpu", "win-x64", "compatible", "fixture", [], true));
        }
        await PublicationCli.EnsureGlobalAsync(initialContext, TextWriter.Null, Select);
        var initialRegistry = new RecipeRegistry(new ScopeStore(initialContext));
        var selectedId = initialRegistry.ResolveGlobalService("default");
        Check(initialRegistry.Services().Length == 1 && File.ReadAllText(initialContext.PathFor($"services/{selectedId}/recipe.yaml")).Contains("variant: cpu"), "first global provisioning persists selected variant and default");
        await PublicationCli.EnsureGlobalAsync(initialContext, TextWriter.Null, Select);
        Check(resolutions == 1 && initialRegistry.ResolveGlobalService("default") == selectedId, "existing default is reused without rediscovery or replacement");
        const string imperativeName = "another 'service' ${UNDEFINED_SERVICE_NAME}";
        await PublicationCli.EnsureGlobalAsync(initialContext, TextWriter.Null, Select, imperativeName);
        Check(initialRegistry.Services().Length == 2 && initialRegistry.ResolveGlobalService("default") == selectedId,
            "imperative creation preserves existing default");
        var namedId = initialRegistry.ResolveGlobalService(imperativeName);
        Check(Coquena.Recipes.RecipeReader.Read(new RecipeImporter(initialContext).ServiceSelection(namedId)).Root.Get("name")!.Text == imperativeName,
            "imperative service persists a readable recipe without user YAML");
        try { await PublicationCli.EnsureGlobalAsync(initialContext, TextWriter.Null, Select, imperativeName); throw new Exception("expected duplicate"); }
        catch (StorageException e) when (e.Code == "service-name-conflict") { Check(resolutions == 2, "duplicate creation fails before backend discovery"); }
        var unselectedContext = ScopeContext.Global(new Home(Path.Combine(root, "unselected-global")));
        var unselected = new RecipeRegistry(new ScopeStore(unselectedContext));
        var unselectedRecipe = unselected.Register(["recipe.yaml"], "existing"); unselected.RegisterService(unselectedRecipe.RecipeId);
        try { await PublicationCli.EnsureGlobalAsync(unselectedContext, TextWriter.Null, Select); throw new Exception("expected missing default"); }
        catch (StorageException e) when (e.Code == "default-required") { Check(resolutions == 2 && unselected.Services().Length == 1, "existing globals without default require explicit designation instead of creating another"); }
        using var cliOutput = new StringWriter(); using var cliError = new StringWriter();
        Check(Cli.Run(["up", "-d"], cliOutput, cliError) == 2 && Cli.Run(["preset", "apply"], cliOutput, cliError) == 2, "publication syntax rejects detached and missing selector");
        if (Console.IsInputRedirected)
        {
            var priorHeadlessHome = Environment.GetEnvironmentVariable("COQUENA_HOME");
            var headlessHome = Path.Combine(root, "headless-home"); Environment.SetEnvironmentVariable("COQUENA_HOME", headlessHome);
            try
            {
                Check(Cli.Run(["up", "--base", a.Store.Context.Base], cliOutput, cliError) == 3, "actual CLI refuses publication when confirmation is needed without interaction");
            }
            finally { Environment.SetEnvironmentVariable("COQUENA_HOME", priorHeadlessHome); }
        }
        var invalidFolder = Path.Combine(root, "invalid-recipe"); Directory.CreateDirectory(invalidFolder);
        File.WriteAllText(Path.Combine(invalidFolder, "coquena.yaml"), "presets:\n  p:\n    args:\n      model: model://absent\n");
        var priorHome = Environment.GetEnvironmentVariable("COQUENA_HOME");
        var invalidHome = Path.Combine(root, "invalid-home"); Environment.SetEnvironmentVariable("COQUENA_HOME", invalidHome);
        try
        {
            Check(PublicationCli.Run(["up", "--start-service", "--base", invalidFolder], cliOutput, cliError, new Decisions()) == 2 &&
                !Directory.Exists(invalidHome) && !Directory.Exists(Path.Combine(invalidFolder, ".coquena")), "known invalid references fail before registering or provisioning a global server");
        }
        finally { Environment.SetEnvironmentVariable("COQUENA_HOME", priorHome); }
        var withdrawal = Consumer("withdrawal");
        var withdrawalManager = new PresetPublication(withdrawal.Store, target, service.ServiceId);
        var otherRecipe = globals.Register(["other.yaml"], "other"); var otherService = globals.RegisterService(otherRecipe.RecipeId);
        var otherManager = new PresetPublication(withdrawal.Store, target, otherService.ServiceId);
        await withdrawalManager.PublishAsync(withdrawal.Recipe.RecipeId, [Preset("withdrawal/first"), Preset("withdrawal/second")], "fixture", "withdrawal", true, true, _ => true, null);
        await otherManager.PublishAsync(withdrawal.Recipe.RecipeId, [Preset("withdrawal/first"), Preset("withdrawal/elsewhere")], "fixture", "withdrawal", true, true, _ => true, null);
        var neighbour = Consumer("neighbour");
        await new PresetPublication(neighbour.Store, target, service.ServiceId).PublishAsync(neighbour.Recipe.RecipeId, [Preset("neighbour/chat")], "fixture", "neighbour", true, true, _ => true, null);
        var savedHome = Environment.GetEnvironmentVariable("COQUENA_HOME");
        Environment.SetEnvironmentVariable("COQUENA_HOME", globalContext.Base);
        try
        {
            var decisions = new Decisions();
            int Withdraw(params string[] args) => PublicationCli.Run(args.Concat(new[] { "--base", withdrawal.Store.Context.Base }).ToArray(), cliOutput, cliError, decisions);
            File.WriteAllText(Path.Combine(withdrawal.Store.Context.Base, "coquena.yaml"), "invalid: changed\n");
            Check(Withdraw("withdraw", "withdrawal/first") == 0 && !File.ReadAllText(withdrawalManager.IniPath).Contains("[withdrawal/first]") &&
                File.ReadAllText(withdrawalManager.IniPath).Contains("[withdrawal/second]") && !File.ReadAllText(otherManager.IniPath).Contains("[withdrawal/first]") &&
                File.ReadAllText(otherManager.IniPath).Contains("[withdrawal/elsewhere]"),
                "qualified withdrawal removes matching entries across recorded stopped destinations with edited YAML");
            Check(Withdraw("preset", "withdraw", "second") == 0 && !File.ReadAllText(withdrawalManager.IniPath).Contains("[withdrawal/second]"), "short key withdrawal works while stopped");
            var preserved = File.ReadAllText(withdrawalManager.IniPath);
            Check(Withdraw("withdraw", "neighbour/chat") == 2 && Withdraw("withdraw", "missing") == 2 && File.ReadAllText(withdrawalManager.IniPath) == preserved,
                "unknown and foreign selectors are rejected without changing composition");
            await withdrawalManager.PublishAsync(withdrawal.Recipe.RecipeId, [Preset("withdrawal/last")], "fixture", "withdrawal", true, true, _ => true, null);
            Check(Withdraw("down") == 0 && !File.ReadAllText(otherManager.IniPath).Contains("[withdrawal/elsewhere]") &&
                !File.ReadAllText(withdrawalManager.IniPath).Contains("[withdrawal/last]") && File.ReadAllText(withdrawalManager.IniPath).Contains("[neighbour/chat]") && decisions.Starts == 0,
                "down withdraws multiple stopped targets without starting services or removing other owners");
            Check(Withdraw("down") == 0, "repeated down remains idempotent while stopped");
            Check(Withdraw("withdraw", "withdrawal/last") == 2, "withdraw after confirmed removal reports missing publication");
            var emptyConsumer = Consumer("empty-consumer");
            Check(PublicationCli.Run(["withdraw", "missing", "--base", emptyConsumer.Store.Context.Base], cliOutput, cliError, decisions) == 2,
                "withdraw without any previous publication reports unknown preset");
        }
        finally { Environment.SetEnvironmentVariable("COQUENA_HOME", savedHome); }
        using var activityHandler = new ActivityHandler(); using var activityHttp = new HttpClient(activityHandler);
        var activityRouter = new LlamaPresetRouter(activityHttp, new Uri("http://fixture.invalid"));
        var activity = await activityRouter.ActivityAsync(["coding/chat"], default);
        Check(activity is not null && activity.Contains(Messages.ServerBusy) && activity.Contains("coding/chat") && activityHandler.Requests.Any(p => p.Contains("autoload=false")) &&
            activityHandler.Requests.All(p => !p.Contains("reload") && !p.Contains("/load")), "busy activity attribution uses only observational endpoints with autoload disabled");
        activityHandler.MissingSlots = true;
        try { await activityRouter.ActivityAsync(["coding/chat"], default); throw new Exception("Expected missing activity evidence to block publication"); }
        catch (StorageException e) when (e.Code == "router-activity-unavailable") { Check(true, "missing activity evidence blocks publication"); }
        Console.WriteLine($"OK: {checks} verificaciones de publicación 055. Fixtures: {root}");
    }

    private sealed class ActivityHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public bool MissingSlots;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            if (request.Method != HttpMethod.Get) throw new Exception("Observación mutante.");
            var uri = request.RequestUri!; Requests.Add(uri.PathAndQuery);
            var slots = uri.AbsolutePath == "/slots";
            var response = new HttpResponseMessage(slots && MissingSlots ? System.Net.HttpStatusCode.NotImplemented : System.Net.HttpStatusCode.OK)
            { Content = new StringContent(slots ? "[{\"is_processing\":true}]" : "{\"data\":[{\"id\":\"coding/chat\",\"status\":{\"value\":\"loaded\",\"args\":[]}}]}") };
            return Task.FromResult(response);
        }
    }

    private sealed class Router(string ini) : IPresetRouter, IPresetLoader
    {
        public string? FailModel, LoadedModel;
        public Task<(bool Loaded, bool Failed)> LoadStateAsync(string name, CancellationToken cancellation)
        {
            var status = Catalog.Single(p => p!["id"]!.GetValue<string>() == name)!["status"]!;
            return Task.FromResult((status["value"]?.GetValue<string>() == "loaded", status["failed"]?.GetValue<bool>() == true));
        }
        public Task<bool> RequestLoadAsync(string name, CancellationToken cancellation)
        {
            var status = Catalog.Single(p => p!["id"]!.GetValue<string>() == name)!["status"]!;
            var model = status["args"]!.AsArray()[1]!.GetValue<string>();
            if (model == FailModel) status["failed"] = true;
            else { status["value"] = "loaded"; LoadedModel = model; }
            return Task.FromResult(true);
        }
        public Task<bool> RequestUnloadAsync(string name, CancellationToken cancellation) => Task.FromResult(true);
        public Task<bool> ProcessingAsync(string name, CancellationToken cancellation) => Task.FromResult(false);
        public JsonArray Catalog = [];
        public int Reloads, Warmups;
        public bool LoseResponse, Reject, FailWarmup, Unavailable;
        public string? FailAfterReload;
        public Action<JsonArray>? TransformObservation;
        public Task<JsonArray> ObserveAsync(CancellationToken cancellation)
        {
            if (Unavailable) throw new HttpRequestException("offline");
            var observed = Catalog.DeepClone().AsArray();
            TransformObservation?.Invoke(observed);
            return Task.FromResult(observed);
        }
        public string? Activity = "Actividad de prueba.";
        public Task<string?> ActivityAsync(string[] names, CancellationToken cancellation) => Task.FromResult(Activity);
        public Task<bool> ReloadAsync(CancellationToken cancellation)
        {
            Reloads++;
            if (Unavailable) throw new HttpRequestException("offline");
            if (Reject) { Reject = false; return Task.FromResult(false); }
            Catalog = [];
            JsonObject? current = null;
            foreach (var line in File.ReadAllLines(ini))
            {
                if (line.StartsWith('['))
                {
                    current = new JsonObject { ["id"] = line[1..^1], ["status"] = new JsonObject { ["args"] = new JsonArray() } };
                    Catalog.Add((JsonNode)current);
                }
                else if (current is not null && line.Contains('='))
                {
                    var pair = line.Split('=', 2); var args = current["status"]!["args"]!.AsArray();
                    args.Add((JsonNode)JsonValue.Create("--" + pair[0])!); args.Add((JsonNode)JsonValue.Create(pair[1])!);
                }
            }
            if (FailAfterReload is string failedName)
            {
                Catalog.Single(p => p!["id"]!.GetValue<string>() == failedName)!["status"]!["failed"] = true;
                FailAfterReload = null;
            }
            if (LoseResponse) { LoseResponse = false; throw new HttpRequestException("response lost"); }
            return Task.FromResult(true);
        }
        public Task<bool> WarmupAsync(string name, CancellationToken cancellation) { Warmups++; return Task.FromResult(!FailWarmup); }
    }
}
