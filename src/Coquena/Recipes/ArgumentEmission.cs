using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Coquena.Configuration;
using Coquena.Storage;

namespace Coquena.Recipes;

public sealed record ArgumentEmitRule(string Name, string Mode, string? Separator = null, string? TrueValue = null, string? FalseValue = null, string? NegativeName = null);

// Parser evidence is supplied by a concrete adapter; schema alone is insufficient.
public interface IArgumentAdapter
{
    IArgumentIniCodec? IniCodec { get; }
    ArgumentEmitRule? Rule(string name, string scope, string destination);
    bool Supports(string name, string scope, string destination);
    bool Accumulates(string name, string destination);
    bool SupportsLineBreaks(string name, string destination);
}
public interface IArgumentIniCodec
{
    string Section(string name, RecipeOrigin origin);
    string Entry(string key, string value, RecipeOrigin origin);
}

// Reuses the bounded b11482 codec/evidence from 010; no claim for another build.
public sealed class LlamaB11482ArgumentAdapter : IArgumentAdapter, IArgumentIniCodec
{
    private static readonly (string Argument, string ConflictsWith)[] Conflicts = [("chat-template-file", "chat-template")];

    internal static void ValidateConflicts(ValidatedArgumentBlock block, IReadOnlySet<string>? inherited = null)
    {
        var destination = block.Scope == "server" ? "cli" : "ini";
        ValidatedArgument? Emitting(string name) => block.Arguments.Values.FirstOrDefault(a =>
            (a.Definition?.Get("emit")?.Get(destination)?.Get("name")?.Text ?? ParameterCatalog.Find(a.Name)?.Name ?? a.Name) == name);
        foreach (var (argument, other) in Conflicts)
        {
            var first = Emitting(argument);
            var second = Emitting(other);
            var conflict = first is not null && (second is not null || inherited?.Contains(other) == true) ? first
                : second is not null && inherited?.Contains(argument) == true ? second : null;
            if (conflict is not null)
                throw conflict.Value.Error("argument-conflicts", "validation", Messages.RecipeDeclarativeRelationUnsatisfied.Format(argument, other));
        }
    }

    internal static IReadOnlySet<string> ServiceOptions(IReadOnlyList<string> arguments)
    {
        var options = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Count; i++)
        {
            var token = arguments[i];
            if (!token.StartsWith("--", StringComparison.Ordinal)) continue;
            var parts = token[2..].Split('=', 2);
            var definition = ParameterCatalog.Find(parts[0]);
            options.Add(definition?.Name ?? parts[0]);
            if (parts.Length == 1 && definition is not null && definition.Type is not ("boolean" or "flag")) i++;
        }
        return options;
    }

    internal static void ValidatePresetConflicts(IReadOnlySet<string> inherited, string ini, string preset)
    {
        var options = new HashSet<string>(inherited, StringComparer.Ordinal);
        foreach (var line in ini.Split('\n'))
        {
            var separator = line.IndexOf('=');
            if (separator >= 0) options.Add(line[..separator].Trim());
        }
        foreach (var (argument, other) in Conflicts)
            if (options.Contains(argument) && options.Contains(other))
                throw new StorageException("argument-conflicts", preset + " — " + Messages.RecipeDeclarativeRelationUnsatisfied.Format(argument, other));
    }

    public IArgumentIniCodec IniCodec => this;
    public bool Supports(string name, string scope, string destination) => destination == "cli"
        ? name is not ("load-on-startup" or "stop-timeout")
        // The catalog describes a pinned official revision, not every fork/build.
        // The preset parser also accepts representable names outside that snapshot.
        : ParameterCatalog.Find(name)?.Destination != "CLI";
    public bool Accumulates(string name, string destination) => false;
    public bool SupportsLineBreaks(string name, string destination) => false;
    public ArgumentEmitRule? Rule(string name, string scope, string destination)
    {
        var definition = ParameterCatalog.Find(name);
        if (definition is null) return null;
        var emitted = definition.Name;
        var inverse = definition.NegativeAliases?.Contains(name, StringComparer.Ordinal) == true;
        if (inverse && destination == "cli") emitted = name;
        return definition.Type is "boolean" or "flag"
            ? new(emitted, destination == "cli" ? "flag" : "value", TrueValue: inverse ? "false" : "true", FalseValue: inverse ? "true" : "false",
                NegativeName: destination == "cli" ? inverse ? definition.Name : definition.NegativeAliases?.FirstOrDefault() : null)
            : new(emitted, "value");
    }
    public string Section(string name, RecipeOrigin origin)
    {
        ArgumentSchema.SafeIniName(name, new(RecipeKind.String, origin, name));
        if (name.Equals("default", StringComparison.OrdinalIgnoreCase) || name.Contains(':'))
            throw new RecipeException("reserved-ini-section", "emission", origin, Messages.RecipeSectionReservedOrNormalizedByTheRouter.ToString());
        return "[" + name + "]\n";
    }
    public string Entry(string key, string value, RecipeOrigin origin)
    {
        ArgumentSchema.SafeIniName(key, new(RecipeKind.String, origin, key));
        try { ParameterCatalog.Literal(value); }
        catch (ConfigurationException) { throw new RecipeException("unrepresentable-ini-value", "emission", origin, Messages.RecipeIniCodecLossyValue.ToString()); }
        return key + "=" + value + "\n";
    }
}

public sealed record ArgumentProcessPlan(IReadOnlyList<string> Cli, string Ini)
{
    public ProcessStartInfo StartInfo(string executable)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var token in Cli) start.ArgumentList.Add(token);
        return start;
    }
}

public static class ArgumentEmission
{
    public static IReadOnlyList<string> Cli(EffectiveRecipe recipe, ValidatedArgumentBlock block, IArgumentAdapter? adapter = null,
        Func<ArgumentReference, string>? resolve = null)
    {
        var tokens = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in block.Arguments.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            var rule = Rule(argument, block.Scope, "cli", adapter);
            if (!names.Add(rule.Name) || rule.NegativeName is not null && !names.Add(rule.NegativeName))
                throw argument.Value.Error("emission-key-collision", "emission", Messages.RecipeMultipleArgumentsEmitTheSameCLIFlag.ToString());
            tokens.AddRange(CliArgument(recipe, block, argument, adapter, resolve));
        }
        return tokens.AsReadOnly();
    }

    public static string Ini(EffectiveRecipe recipe, ValidatedArgumentBlock block, string section, IArgumentAdapter adapter,
        Func<ArgumentReference, string>? resolve = null)
    {
        var codec = adapter.IniCodec ?? throw recipe.Root.Error("ini-codec-required", "emission", Messages.RecipeNoVerifiedCodecForTheBuild.ToString());
        if (block.Scope == "preset" && section is "*" or "default")
            throw recipe.Root.Error("reserved-ini-section", "emission", Messages.RecipeAPresetCannotUseASectionReserved.ToString());
        var result = new StringBuilder(codec.Section(section, recipe.Root.Origin));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in block.Arguments.Values.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            var rule = Rule(argument, block.Scope, "ini", adapter);
            if (!keys.Add(rule.Name)) throw argument.Value.Error("emission-key-collision", "emission", Messages.RecipeMultipleArgumentsEmitTheSameINIKey.ToString());
            foreach (var value in Values(recipe, argument, rule, "ini", adapter, resolve, block.Scope == "preset"))
                result.Append(codec.Entry(rule.Name, value, argument.Value.Origin));
        }
        return result.ToString();
    }

    // Presets that cannot use INI must agree on every process-wide CLI value.
    // Absence is compared too: a global CLI override cannot be isolated to one preset.
    public static ArgumentProcessPlan Compose(EffectiveRecipe recipe, IReadOnlyList<ValidatedArgumentBlock> blocks,
        IArgumentAdapter adapter, Func<ArgumentReference, string>? resolve = null)
    {
        var server = blocks.SingleOrDefault(x => x.Scope == "server");
        bool ServerIni(ValidatedArgument argument) => argument.Definition?.Get("emit") is { } emit && emit.Get("cli") is null && emit.Get("ini") is not null
            || !adapter.Supports(argument.Name, "server", "cli");
        var processCli = server is null ? null : server with { Arguments = server.Arguments.Where(x => !ServerIni(x.Value)).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal) };
        var tokens = processCli is null ? new List<string>() : Cli(recipe, processCli, adapter, resolve).ToList();
        var presets = blocks.Where(x => x.Scope == "preset" && recipe.PresetEnabled(x.Key)).ToArray();
        var ini = new StringBuilder();
        if (server is not null)
        {
            var processIni = server with { Arguments = server.Arguments.Where(x => ServerIni(x.Value)).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal) };
            if (processIni.Arguments.Count > 0) ini.Append(Ini(recipe, processIni, "*", adapter, resolve));
        }
        foreach (var preset in presets)
            foreach (var global in processCli?.Arguments.Values ?? [])
                if (preset.Arguments.TryGetValue(global.Name, out var local) &&
                    (!ArgumentSchema.Equal(global.Value, local.Value) || global.Literal != local.Literal))
                    throw local.Value.Error("server-preset-cli-conflict", "emission", Messages.RecipeCliValueOverridesPreset.ToString());
        var cliNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in processCli?.Arguments.Values ?? [])
        {
            var rule = Rule(argument, "server", "cli", adapter);
            cliNames.Add(rule.Name);
            if (rule.NegativeName is not null) cliNames.Add(rule.NegativeName);
        }
        var cliOnly = presets.SelectMany(x => x.Arguments.Keys).Distinct(StringComparer.Ordinal)
            .Where(name => !adapter.Supports(name, "preset", "ini")).Order(StringComparer.Ordinal).ToArray();
        foreach (var name in cliOnly)
        {
            string[]? common = null;
            foreach (var preset in presets)
            {
                var emitted = preset.Arguments.TryGetValue(name, out var argument)
                    ? CliArgument(recipe, preset, argument, adapter, resolve).ToArray() : [];
                if (common is not null && !common.SequenceEqual(emitted))
                    throw recipe.Root.Error("incompatible-preset-cli", "emission", Messages.RecipeCliArgCannotVaryPerPreset.Format(name));
                common = emitted;
            }
            if (processCli?.Arguments.ContainsKey(name) == true) continue;
            var representative = presets.Select(x => x.Arguments.GetValueOrDefault(name)).First(x => x is not null)!;
            var rule = Rule(representative, "preset", "cli", adapter);
            if (!cliNames.Add(rule.Name) || rule.NegativeName is not null && !cliNames.Add(rule.NegativeName))
                throw representative.Value.Error("emission-key-collision", "emission", Messages.RecipeDuplicateProcessFlag.ToString());
            tokens.AddRange(common ?? []);
        }
        foreach (var preset in presets)
        {
            var local = preset with { Arguments = preset.Arguments.Where(x => !cliOnly.Contains(x.Key, StringComparer.Ordinal)).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal) };
            ini.Append(Ini(recipe, local, preset.Key, adapter, resolve));
        }
        return new(tokens.AsReadOnly(), ini.ToString());
    }

    private static IEnumerable<string> CliArgument(EffectiveRecipe recipe, ValidatedArgumentBlock block, ValidatedArgument argument,
        IArgumentAdapter? adapter, Func<ArgumentReference, string>? resolve)
    {
        var rule = Rule(argument, block.Scope, "cli", adapter);
        if (rule.Mode == "flag")
        {
            if (argument.Value.Kind != RecipeKind.Boolean) throw argument.Value.Error("invalid-flag", "emission", Messages.RecipeFlagRequiresBoolean.ToString());
            if (argument.Value.Text == "true") return ["--" + rule.Name];
            return rule.NegativeName is null ? [] : ["--" + rule.NegativeName];
        }
        return Values(recipe, argument, rule, "cli", adapter, resolve, block.Scope == "preset").SelectMany(value => new[] { "--" + rule.Name, value });
    }

    private static ArgumentEmitRule Rule(ValidatedArgument argument, string scope, string destination, IArgumentAdapter? adapter)
    {
        if (adapter is not null && !adapter.Supports(argument.Name, scope, destination))
            throw argument.Value.Error("unsupported-argument-destination", "emission", Messages.RecipeTheAdapterDoesNotSupportThisTarget.ToString());
        ArgumentEmitRule rule;
        if (argument.Definition?.Get("emit")?.Get(destination) is { } emit)
            rule = new(emit.Get("name")?.Text ?? argument.Name, emit.Get("mode")!.Text!, emit.Get("separator")?.Text,
                emit.Get("true-value")?.Text, emit.Get("false-value")?.Text, emit.Get("negative-name")?.Text);
        else rule = adapter?.Rule(argument.Name, scope, destination) ?? new(argument.Name, argument.Value.Kind == RecipeKind.Boolean ? "flag" : "value");
        if (destination == "cli") ArgumentSchema.Name(rule.Name, argument.Value);
        else ArgumentSchema.SafeIniName(rule.Name, argument.Value);
        if (rule.NegativeName is { } negative) ArgumentSchema.Name(negative, argument.Value);
        return rule;
    }

    private static IReadOnlyList<string> Values(EffectiveRecipe recipe, ValidatedArgument argument, ArgumentEmitRule rule, string destination,
        IArgumentAdapter? adapter, Func<ArgumentReference, string>? resolve, bool canonical)
    {
        var value = argument.Value;
        RecipeException MissingBooleanRepresentation(RecipeValue item)
        {
            var mapping = item.Text == "true" ? "true-value" : "false-value";
            var expected = argument.Definition?.Get("enum") is { } choices
                ? Messages.RecipeSchemaDeclaredValues.Format(string.Join(", ", choices.Items.Select(choice => choice.Text)))
                // Catalog data, never its free description: that text comes from the backend's help.
                : adapter is LlamaB11482ArgumentAdapter && ParameterCatalog.Find(argument.Name) is { } definition &&
                  (definition.Choices is { Length: > 0 } ? Messages.RecipeBackendSupportedValues.Format(string.Join(", ", definition.Choices))
                    : definition.Syntax is { Length: > 0 } syntax ? Messages.RecipeBackendSyntaxDetail.Format(syntax) : null) is { } known
                    ? known
                    : Messages.RecipeCheckTheValuesSupportedByTheBackend.ToString();
            return item.Error("boolean-representation-required", "emission",
                Messages.BooleanNeedsValue(argument.Name, item.Text) +
                Messages.RecipeUseQuotesToWriteATextValue.Format(expected, mapping, destination));
        }

        string Scalar(RecipeValue item)
        {
            var reference = ArgumentValidation.Reference(recipe, item, argument.Literal, canonical, argument.Name);
            var text = reference is not null
                ? resolve?.Invoke(reference) ?? throw item.Error("unresolved-resource-reference", "emission", Messages.RecipeTheReferenceRequiresAResolvedInputPath.ToString())
                : item.Kind switch
                {
                    RecipeKind.String => item.Text!,
                    RecipeKind.Integer => BigInteger.Parse(item.Text!, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
                    RecipeKind.Number => Normalize(item.Text!),
                    RecipeKind.Boolean when rule.Mode == "value" => (item.Text == "true" ? rule.TrueValue : rule.FalseValue)
                        ?? throw MissingBooleanRepresentation(item),
                    _ => throw item.Error("unrepresentable-value", "emission", Messages.RecipeTheValueHasNoDeclaredScalarEmission.ToString())
                };
            CheckText(text, item, argument.Name, destination, adapter);
            return text;
        }
        if (rule.Mode == "flag")
        {
            if (value.Kind != RecipeKind.Boolean) throw value.Error("invalid-flag", "emission", Messages.RecipeFlagRequiresBoolean.ToString());
            return value.Text == "true" ? ["true"] : [];
        }
        if (rule.Mode == "value")
        {
            if (value.Kind == RecipeKind.Sequence) throw value.Error("array-emission-required", "emission", Messages.RecipeListRequiresRepeatOrJoin.ToString());
            return [Scalar(value)];
        }
        if (value.Kind != RecipeKind.Sequence) throw value.Error("array-required", "emission", Messages.RecipeRepeatJoinRequiresAList.ToString());
        if (value.Items.Count == 0) return [];
        if (rule.Mode == "repeat")
        {
            if (adapter?.Accumulates(argument.Name, destination) != true)
                throw value.Error("repeat-evidence-required", "emission", Messages.RecipeNoEvidenceOfParserAccumulation.ToString());
            return value.Items.Select(Scalar).ToArray();
        }
        if (rule.Mode != "join" || string.IsNullOrEmpty(rule.Separator)) throw value.Error("invalid-emission-mode", "emission", Messages.RecipeInvalidEmissionRule.ToString());
        var items = value.Items.Select(Scalar).ToArray();
        if (items.Any(x => x.Contains(rule.Separator, StringComparison.Ordinal)))
            throw value.Error("unrepresentable-join", "emission", Messages.RecipeListItemContainsSeparator.ToString());
        var joined = string.Join(rule.Separator, items);
        CheckText(joined, value, argument.Name, destination, adapter);
        return [joined];
    }

    private static void CheckText(string text, RecipeValue value, string name, string destination, IArgumentAdapter? adapter)
    {
        if (text.Contains('\0') || text.IndexOfAny(['\r', '\n']) >= 0 && adapter?.SupportsLineBreaks(name, destination) != true)
            throw value.Error("unrepresentable-text", "emission", Messages.RecipeUnsupportedControlChars.ToString());
    }
    private static string Normalize(string text)
    {
        // RecipeValue already supplies invariant, lossless JSON number syntax.
        var value = new RecipeValue(RecipeKind.Number, new("", 1, 1, "$"), text);
        return value.Redacted()!.ToJsonString();
    }
}
