using System.Text;
using Coquena.Contracts;
using Coquena.Models;
using Coquena.Storage;

namespace Coquena.Configuration;

public sealed record PresetView(PresetRecord Preset, ModelRecord? Model,
    Dictionary<string, string> Own, Dictionary<string, string> Effective, string[] Diagnostics,
    Dictionary<string, string>? BoundResources = null);
public sealed record ComposedPresets(string Ini, Guid[] ResourceIds, string[] Diagnostics, string[]? CliArguments = null);

public sealed class ConfigurationManager(Home home, LocalStore? storage = null)
{
    private readonly LocalStore store = storage ?? new LocalStore(home);
    public ParameterManager Parameters => new(home, store);
    public BackendDirectoryManager BackendDirectory => new(home, store);
    public ModelDirectoryManager ModelDirectory => new(home, store);
    private static readonly ContractJsonContext Json = ContractJsonContext.Default;
    private ConfigDocument Config() => store.Read(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config) ?? new(1, null, null, new(5));
    private ModelsDocument Models() => store.Read(DocumentKind.Models, Json.ModelsDocument, ContractValidation.Models) ?? new(1, []);
    private PresetsDocument Presets() => store.Read(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets) ?? new(1, []);

    private static T Named<T>(IEnumerable<T> entries, string name, Func<T, string> getName) where T : class =>
        entries.SingleOrDefault(e => getName(e).Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ConfigurationException(Messages.MissingReference.Format(name));

    public BackendRecord? DefaultBackend()
    {
        var selection = Config().DefaultBackend;
        if (selection is null) return null;
        var backends = store.Read(DocumentKind.Backends, Json.BackendsDocument, ContractValidation.Backends)?.Backends ?? [];
        var matches = Coquena.Backends.BackendCatalog.PreferNative(backends.Where(b => selection.Kind == "fixed" ? b.Id == selection.BackendId :
            b.Origin == selection.Origin && b.Variant == selection.Variant && b.TracksLatest), b => b.Platform);
        if (matches.Length > 1) throw new ConfigurationException(Messages.DefaultBackendAmbiguous);
        return matches.SingleOrDefault();
    }

    public BackendRecord Backend(Guid id) =>
        store.Read(DocumentKind.Backends, Json.BackendsDocument, ContractValidation.Backends)?.Backends.SingleOrDefault(b => b.Id == id)
        ?? throw new ConfigurationException(Messages.BackendMissing.Format(id.ToString("D")));

    // One canonical key per section, including aliases from existing documents.
    private Dictionary<string, string> Values(Dictionary<string, string>? values) => NormalizeValues(values, Parameters.Read().Definitions);
    private static Dictionary<string, string> NormalizeValues(Dictionary<string, string>? values, ParameterDefinition[] definitions)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in values ?? [])
        {
            var key = ParameterCatalog.Canonical(pair.Key, definitions);
            var value = ParameterCatalog.AssignmentValue(pair.Key, pair.Value, definitions);
            ParameterCatalog.ModelParameter(key, definitions);
            if (ParameterCatalog.Find(key, definitions) is { } definition) ParameterManager.ValidateValue(definition, value);
            else ParameterCatalog.Literal(value);
            if (!result.TryAdd(key, value))
                throw new ConfigurationException(Messages.DuplicatedAliases.Format(key));
        }
        return result;
    }

    public void Set(string name, string parameter, string? value)
    {
        store.Exclusive(() =>
        {
            var definitions = Parameters.Read().Definitions;
            var key = ParameterCatalog.Canonical(parameter, definitions);
            if (value is not null)
            {
                value = ParameterCatalog.AssignmentValue(parameter, value, definitions);
                ParameterCatalog.ModelParameter(key, definitions);
                if (ParameterCatalog.Find(key, definitions) is { } definition) ParameterManager.ValidateValue(definition, value);
                else ParameterCatalog.Literal(value);
            }
            store.UpdateLocked(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
            {
                var catalog = old ?? new(1, []);
                var preset = Named(catalog.Presets, name, p => p.Name);
                // Removing the target first also permits repairing a stale INI literal.
                var next = Values(preset.Parameters.Where(p => ParameterCatalog.Canonical(p.Key, definitions) != key).ToDictionary());
                if (value is not null) next[key] = value;
                var bindings = (preset.Bindings ?? []).Where(p => ParameterCatalog.Canonical(p.Key, definitions) != key).ToDictionary();
                return catalog with { Presets = catalog.Presets.Select(p => p.Id == preset.Id ? p with { Parameters = next, Bindings = bindings } : p).ToArray() };
            });
            return true;
        });
    }

    internal static bool CanBind(ParameterDefinition? definition) => definition is null || definition is { Type: "string", Application: "model" };

    private Dictionary<string, Guid> Bindings(PresetRecord preset, ParameterDefinition[] definitions)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var literalKeys = preset.Parameters.Keys.Select(k => ParameterCatalog.Canonical(k, definitions)).ToHashSet();
        foreach (var pair in preset.Bindings ?? [])
        {
            var key = ParameterCatalog.Canonical(pair.Key, definitions);
            ParameterCatalog.ModelParameter(key, definitions);
            if (!CanBind(ParameterCatalog.Find(key, definitions)))
                throw new ConfigurationException(Messages.BindingNeedsText.Format(key));
            if (literalKeys.Contains(key) || !result.TryAdd(key, pair.Value))
                throw new ConfigurationException(Messages.DuplicatedAssignments.Format(key));
        }
        return result;
    }

    public void Bind(string name, string parameter, string resourceName) => store.Exclusive(() =>
    {
        var definitions = Parameters.Read().Definitions;
        var key = ParameterCatalog.Canonical(parameter, definitions);
        if (key == "model")
        {
            ModelReference();
            var model = Named(Models().Models.Where(m => m.CompanionType is null), resourceName, m => m.Name);
            store.UpdateLocked(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
            {
                var catalog = old ?? new(1, []);
                var preset = Named(catalog.Presets, name, p => p.Name);
                return catalog with { Presets = catalog.Presets.Select(p => p.Id == preset.Id ? p with { ModelId = model.Id } : p).ToArray() };
            });
            return true;
        }
        ParameterCatalog.ModelParameter(key, definitions);
        if (!CanBind(ParameterCatalog.Find(key, definitions)))
            throw new ConfigurationException(Messages.BindingNeedsText.Format(key));
        var resource = Named(Models().Models, resourceName, m => m.Name);
        store.UpdateLocked(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
        {
            var catalog = old ?? new(1, []);
            var preset = Named(catalog.Presets, name, p => p.Name);
            var literals = preset.Parameters.Where(p => ParameterCatalog.Canonical(p.Key, definitions) != key).ToDictionary();
            var bindings = Bindings(preset with { Parameters = literals,
                Bindings = (preset.Bindings ?? []).Where(p => ParameterCatalog.Canonical(p.Key, definitions) != key).ToDictionary() }, definitions);
            bindings[key] = resource.Id;
            return catalog with { Presets = catalog.Presets.Select(p => p.Id == preset.Id ? p with { Parameters = Values(literals), Bindings = bindings } : p).ToArray() };
        });
        return true;
    });

    public ObserverPreferences Observer() => Config().Observer ?? new();
    public void SetObserver(ObserverPreferences? preferences) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with { Observer = preferences });
    // null means auto: the language follows the system culture.
    public string? Language() => Config().Language;
    public void SetLanguage(string? code) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with { Language = code });
    // Checking for new Coquena versions is on unless turned off.
    public bool UpdateCheck() => Config().UpdateCheck ?? true;
    public void SetUpdateCheck(bool? enabled) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with { UpdateCheck = enabled == false ? false : null });
    // null means auto: the TUI follows what the terminal declares.
    public string? TuiColors() => Config().TuiColors;
    public void SetTuiColors(string? mode) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with { TuiColors = mode });
    public bool FilterMonitoringLogs() => Config().FilterMonitoringLogs ?? true;
    public void SetFilterMonitoringLogs(bool enabled) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with { FilterMonitoringLogs = enabled ? null : false });
    public string[] HiddenBarResources() => Config().HiddenBarResources ?? [];
    public void SetHiddenBarResources(IEnumerable<string> hidden) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with
        {
            HiddenBarResources = hidden.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } keys ? keys : null
        });
    public RetentionView Retention() => store.Exclusive(() => LogRetentionPolicy.Resolve(Config().LogRetention));
    public BackendRetention BackendRetention() => Config().BackendRetention;
    public void SetBackendRetention(int? count)
    {
        if (count is <= 0) throw new ConfigurationException(Messages.PositiveInteger);
        store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
            old => (old ?? new(1, null, null, new(5))) with { BackendRetention = new(count ?? 5, count.HasValue) });
    }
    public void SetRetention(long? bytes) => store.Update(DocumentKind.Config, Json.ConfigDocument, ContractValidation.Config,
        old => (old ?? new(1, null, null, new(5))) with { LogRetention = bytes is null ? null : new(bytes.Value) });

    public PresetRecord Create(string modelName, string name)
    {
        PresetName(name);
        return store.Exclusive(() =>
        {
            var model = Named(Models().Models.Where(m => m.CompanionType is null), modelName, m => m.Name);
            ModelReference();
            var record = new PresetRecord(Guid.NewGuid(), name, model.Id, []);
            store.UpdateLocked(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
            {
                var catalog = old ?? new(1, []);
                if (catalog.Presets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new ConfigurationException(Messages.PresetExists.Format(name));
                return catalog with { Presets = [.. catalog.Presets, record] };
            });
            return record;
        });
    }

    public PresetRecord Clone(string sourceName, string name, string? modelName = null)
    {
        PresetName(name);
        return store.Exclusive(() =>
        {
            var source = Named(Presets().Presets, sourceName, p => p.Name);
            var modelId = source.ModelId;
            if (modelName is not null)
            {
                ModelReference();
                modelId = Named(Models().Models.Where(m => m.CompanionType is null), modelName, m => m.Name).Id;
            }
            var clone = source with { Id = Guid.NewGuid(), Name = name, ModelId = modelId,
                Parameters = new Dictionary<string, string>(source.Parameters),
                Bindings = source.Bindings is null ? null : new Dictionary<string, Guid>(source.Bindings) };
            store.UpdateLocked(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
            {
                var catalog = old ?? new(1, []);
                if (catalog.Presets.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    throw new ConfigurationException(Messages.PresetExists.Format(name));
                return catalog with { Presets = [.. catalog.Presets, clone] };
            });
            return clone;
        });
    }

    public void ChangeModel(string name, string modelName) => store.Exclusive(() =>
    {
        var model = Named(Models().Models.Where(m => m.CompanionType is null), modelName, m => m.Name);
        ModelReference();
        store.UpdateLocked(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
        {
            var catalog = old ?? new(1, []);
            var preset = Named(catalog.Presets, name, p => p.Name);
            return catalog with { Presets = catalog.Presets.Select(p => p.Id == preset.Id ? p with { ModelId = model.Id } : p).ToArray() };
        });
        return true;
    });

    public void Remove(string name) => store.Update(DocumentKind.Presets, Json.PresetsDocument, ContractValidation.Presets, old =>
    {
        var catalog = old ?? new(1, []);
        var preset = Named(catalog.Presets, name, p => p.Name);
        return catalog with { Presets = catalog.Presets.Where(p => p.Id != preset.Id).ToArray() };
    });

    private void ModelReference()
    {
        var definition = ParameterCatalog.Find("model", Parameters.Read().Definitions);
        if (definition is not { Type: "reference", Application: "model" })
            throw new ConfigurationException(Messages.ModelNoPresetReferences);
    }

    public PresetView[] List(string? modelName = null) => store.Exclusive(() =>
    {
        var models = Models().Models;
        var definitions = Parameters.Read().Definitions;
        Guid? filter = modelName is null ? null : Named(models, modelName, m => m.Name).Id;
        return Presets().Presets.Where(p => filter is null || p.ModelId == filter).Select(p =>
        {
            var model = models.SingleOrDefault(m => m.Id == p.ModelId);
            var diagnostics = new List<string>();
            var boundResources = new Dictionary<string, string>();
            if (model is null) diagnostics.Add(p.ModelId is null ? Messages.PresetWithoutModel : Messages.ModelMissingBroken.Format(p.ModelId?.ToString("D"), Messages.BrokenReference));
            else Inspect(model, "model", diagnostics);
            foreach (var binding in Bindings(p, definitions))
            {
                var resource = models.SingleOrDefault(m => m.Id == binding.Value);
                boundResources[binding.Key] = resource?.Name ?? "ausente";
                if (resource is null) diagnostics.Add(Messages.ResourceMissingBroken.Format(binding.Key, binding.Value.ToString("D"), Messages.BrokenReference));
                else Inspect(resource, binding.Key, diagnostics);
            }
            return new PresetView(p, model, NormalizeValues(p.Parameters, definitions), NormalizeValues(p.Parameters, definitions), diagnostics.ToArray(), boundResources);
        }).ToArray();
    });

    private GgufUnit Inspect(ModelRecord resource, string parameter, List<string> diagnostics)
    {
        if (resource.RemovalPending) diagnostics.Add(Messages.PartialRemovalPending.Format(parameter, resource.Name, Messages.NotServable));
        var inspection = GgufInspection.InspectPaths(resource.Files.Select(f => new ModelPaths(home).File(resource, f)).ToArray());
        if (inspection.Status != "complete") diagnostics.Add(Messages.ResourceInspectionNotServable.Format(parameter, resource.Name, inspection.Status, Messages.NotServable));
        return inspection;
    }

    public PresetView View(string name) => Named(List(), name, p => p.Preset.Name);

    // No server lifecycle or invented CLI export command: 011/012 consume this API.
    // Snapshot under the same writer lease; resolves IDs and paths only at composition.
    public ComposedPresets Compose(BackendRecord backend, Guid[] presetIds) => store.Exclusive(() => ComposeLocked(backend, presetIds));

    internal ComposedPresets ComposeLocked(BackendRecord backend, Guid[] presetIds)
    {
        if (presetIds.Length == 0 || presetIds.Distinct().Count() != presetIds.Length)
            throw new ConfigurationException(Messages.PresetListRequired);
        var common = new Dictionary<string, string>();
        var models = Models().Models;
        var presets = Presets().Presets;
        var sections = new List<(string Name, Dictionary<string, string> Values)>();
        var resources = new List<Guid>();
        var diagnostics = new List<string>();
        var definitions = Parameters.Read().Definitions;
        var cliValues = new List<Dictionary<string, string>>();
        foreach (var id in presetIds)
        {
            var preset = presets.SingleOrDefault(p => p.Id == id)
                ?? throw new ConfigurationException(Messages.PresetMissingBroken.Format(Messages.MissingPreset(id.ToString("D")), Messages.BrokenReference));
            PresetName(preset.Name);
            ModelReference();
            var model = models.SingleOrDefault(m => m.Id == preset.ModelId)
                ?? throw new ConfigurationException(Messages.ModelMissingIn.Format(preset.ModelId?.ToString("D"), preset.Name));
            if (model.CompanionType is not null) throw new ConfigurationException(Messages.CompanionNotMain);
            ResourceRemoval.CheckPending(home, store, [model.Id]);
            var paths = model.Files.Select(f => new ModelPaths(home).File(model, f)).ToArray();
            var inspection = GgufInspection.InspectPaths(paths);
            if (inspection.Status != "complete")
                throw new ConfigurationException(Messages.ModelNotOmitted.Format(model.Name, inspection.Status, preset.Name));
            var specific = Values(preset.Parameters);
            foreach (var binding in Bindings(preset, definitions))
            {
                var definition = ParameterCatalog.Find(binding.Key, definitions);
                var availability = ParameterManager.Availability(definition, backend);
                if (availability == "unsupported")
                {
                    diagnostics.Add(Messages.BindingUnsupported.Format(preset.Name, binding.Key, Messages.Unsupported));
                    continue;
                }
                var resource = models.SingleOrDefault(m => m.Id == binding.Value)
                    ?? throw new ConfigurationException(Messages.BindingResourceMissing.Format(preset.Name, binding.Key, binding.Value.ToString("D")));
                var boundInspection = Inspect(resource, binding.Key, diagnostics);
                ResourceRemoval.CheckPending(home, store, [resource.Id]);
                if (boundInspection.Status != "complete")
                    throw new ConfigurationException(Messages.BindingNotOmitted.Format(preset.Name, binding.Key, resource.Name, boundInspection.Status));
                var path = boundInspection.Parts[0].Path;
                if (definition is not null) ParameterManager.ValidateValue(definition, path);
                else ParameterCatalog.Literal(path);
                specific[binding.Key] = path;
                resources.Add(resource.Id);
            }
            foreach (var key in specific.Keys.ToArray())
            {
                var availability = ParameterManager.Availability(ParameterCatalog.Find(key, definitions), backend);
                if (availability == "unsupported")
                { specific.Remove(key); diagnostics.Add(Messages.ValueUnsupported.Format(preset.Name, key, backend.Repository, backend.Build)); }
                else if (availability == "unknown") diagnostics.Add(Messages.ValueUnknown.Format(preset.Name, key, backend.Repository, backend.Build));
            }
            var modelDefinition = ParameterCatalog.Find("model", definitions)!;
            var modelAvailability = ParameterManager.Availability(modelDefinition, backend);
            if (modelAvailability == "unsupported") diagnostics.Add(Messages.ModelUnsupported.Format(preset.Name));
            else
            {
                if (modelAvailability == "unknown") diagnostics.Add(Messages.ModelValueUnknown.Format(preset.Name, backend.Repository, backend.Build));
                specific["model"] = inspection.Parts[0].Path;
            }
            var cli = specific.Where(p => ParameterCatalog.Find(p.Key, definitions)?.Destination == "CLI").ToDictionary();
            cliValues.Add(cli);
            foreach (var key in cli.Keys) specific.Remove(key);
            sections.Add((preset.Name, specific));
            resources.Add(model.Id);
        }
        // CLI has process scope: a model CLI value must agree in every selected
        // preset, including omission, or it cannot represent their independent values.
        var cliKeys = cliValues.SelectMany(v => v.Keys).Distinct().ToArray();
        foreach (var key in cliKeys)
            if (cliValues.Any(v => !v.TryGetValue(key, out var value) || value != cliValues[0].GetValueOrDefault(key)))
                throw new ConfigurationException(Messages.CliValuesDiffer.Format(key));
        var arguments = cliValues[0].SelectMany(p => Arguments(ParameterCatalog.Find(p.Key, definitions)!, p.Value)).ToArray();
        return new ComposedPresets(Render(common, sections, definitions), resources.Distinct().ToArray(), diagnostics.Distinct().ToArray(), arguments);
    }

    internal static string[] Arguments(ParameterDefinition definition, string value) => definition.Type == "flag"
        ? ["--" + definition.Name] : ["--" + definition.Name, value];

    public static string Render(Dictionary<string, string> common,
        IEnumerable<(string Name, Dictionary<string, string> Values)> presets, ParameterDefinition[]? definitions = null)
    {
        var builder = new StringBuilder("version = 1\n\n");
        definitions ??= ParameterCatalog.Definitions;
        Section("*", common);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in presets)
        {
            PresetName(preset.Name);
            if (!names.Add(preset.Name)) throw new ConfigurationException(Messages.PresetSectionDuplicated);
            // The model path was resolved by Compose, never accepted as config override.
            var values = NormalizeValues(preset.Values.Where(p => p.Key != "model").ToDictionary(), definitions);
            if (preset.Values.TryGetValue("model", out var model)) values["model"] = model;
            Section(preset.Name, values);
        }
        return builder.ToString();

        void Section(string name, Dictionary<string, string> values)
        {
            builder.Append('[').Append(name).Append("]\n");
            foreach (var pair in values.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                ParameterCatalog.Literal(pair.Value);
                builder.Append(pair.Key).Append(" = ").Append(pair.Value).Append('\n');
            }
            builder.Append('\n');
        }
    }

    private static void PresetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Equals("default", StringComparison.OrdinalIgnoreCase) ||
            name == "*" || name.Any(char.IsControl) || name.IndexOfAny(['[', ']', ':', ';', '#']) >= 0)
            throw new ConfigurationException(Messages.PresetNameNotIni);
    }
}
