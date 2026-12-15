using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Coquena.Configuration;
using Coquena.Storage;

namespace Coquena;

// Tells people that a newer Coquena release exists; updating stays with them or their
// package manager. One query to the public GitHub releases list per day at most (update always asks), without
// credentials or local data; any failure is silent. See docs/design/privacidad.md.
internal static class VersionNotice
{
    internal const string Releases = "https://api.github.com/repos/mstranich/coquena/releases?per_page=20";
    internal const string ReleasePage = "https://github.com/mstranich/coquena/releases/latest";
    internal const string DisableVariable = "COQUENA_NO_UPDATE_CHECK";
    internal static readonly TimeSpan Period = TimeSpan.FromDays(1);
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    internal enum Origin { Manual, Scoop, Winget, Portable }
    internal sealed record Found(string Version, string Url);

    internal static string Current
    {
        get
        {
            var assembly = typeof(VersionNotice).Assembly;
            var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return version?.Split('+', 2)[0] ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }
    }

    // Off by environment (any value but 0 or false) and in CI; configuration is read later.
    internal static bool DisabledByEnvironment()
    {
        var variable = Environment.GetEnvironmentVariable(DisableVariable);
        return !string.IsNullOrEmpty(variable) && variable is not ("0" or "false") ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));
    }

    internal static Task<Found?> CheckAsync(Home home, bool fresh = false, CancellationToken cancellation = default) =>
        DisabledByEnvironment() ? Task.FromResult<Found?>(null) : QueryAsync(home, fresh: fresh, cancellation: cancellation);

    // Returns the newer release, from the daily cache or a fresh query; null when there is
    // none, when configuration turns it off or when anything fails.
    internal static async Task<Found?> QueryAsync(Home home, Func<CancellationToken, Task<string>>? fetch = null,
        DateTimeOffset? now = null, string? current = null, bool fresh = false, CancellationToken cancellation = default)
    {
        try
        {
            if (!Directory.Exists(home.Root)) return null;
            if (File.Exists(home.PathFor("config.json")) && !new ConfigurationManager(home).UpdateCheck()) return null;
            var at = now ?? DateTimeOffset.UtcNow;
            current ??= Current;
            var cache = home.PathFor("version-check.json");
            var state = Read(cache);
            if (fresh || state is null || at - state.Value.CheckedAt >= Period || at < state.Value.CheckedAt)
            {
                // The attempt counts even when it fails: offline, Coquena asks once a day.
                Write(cache, at, state?.Version, state?.Url);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(Timeout);
                var body = await (fetch ?? Fetch)(limit.Token).ConfigureAwait(false);
                var latest = Latest(body, IsPrerelease(current));
                Write(cache, at, latest?.Version, latest?.Url);
                state = (at, latest?.Version, latest?.Url);
            }
            return state.Value.Version is { } version && Compare(version, current) > 0 &&
                (!IsPrerelease(version) || IsPrerelease(current))
                ? new(version, state.Value.Url ?? ReleasePage) : null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    private static async Task<string> Fetch(CancellationToken cancellation)
    {
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = Timeout };
        using var request = new HttpRequestMessage(HttpMethod.Get, Releases);
        request.Headers.UserAgent.ParseAdd("coquena/" + Current);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
    }

    // The highest published version; prereleases only count for a prerelease installation.
    internal static Found? Latest(string json, bool includePrereleases)
    {
        using var document = JsonDocument.Parse(json);
        Found? best = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;
            var prerelease = release.TryGetProperty("prerelease", out var flag) && flag.GetBoolean();
            if (prerelease && !includePrereleases) continue;
            if (release.GetProperty("tag_name").GetString() is not { } tag) continue;
            var version = tag.TrimStart('v', 'V');
            if (!TryParse(version, out _, out _)) continue;
            if (best is null || Compare(version, best.Version) > 0)
                best = new(version, release.TryGetProperty("html_url", out var url) ? url.GetString() ?? ReleasePage : ReleasePage);
        }
        return best;
    }

    internal static bool IsPrerelease(string version) => version.Split('+', 2)[0].Contains('-');

    // Semantic version precedence: numeric core, then a release above its prereleases,
    // then prerelease identifiers (numeric below alphanumeric).
    internal static int Compare(string left, string right)
    {
        if (!TryParse(left, out var a, out var aPre) || !TryParse(right, out var b, out var bPre)) return 0;
        for (var i = 0; i < 3; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        if (aPre.Length == 0 || bPre.Length == 0) return bPre.Length.CompareTo(aPre.Length) switch { > 0 => 1, < 0 => -1, _ => 0 };
        for (var i = 0; i < Math.Min(aPre.Length, bPre.Length); i++)
        {
            var aNumber = long.TryParse(aPre[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x);
            var bNumber = long.TryParse(bPre[i], NumberStyles.None, CultureInfo.InvariantCulture, out var y);
            var order = (aNumber, bNumber) switch
            {
                (true, true) => x.CompareTo(y), (true, false) => -1, (false, true) => 1,
                _ => string.CompareOrdinal(aPre[i], bPre[i])
            };
            if (order != 0) return Math.Sign(order);
        }
        return aPre.Length.CompareTo(bPre.Length);
    }

    private static bool TryParse(string version, out long[] core, out string[] prerelease)
    {
        var text = version.Split('+', 2)[0];
        var dash = text.IndexOf('-');
        prerelease = dash < 0 ? [] : text[(dash + 1)..].Split('.');
        var parts = (dash < 0 ? text : text[..dash]).Split('.');
        core = new long[3];
        if (parts.Length != 3 || prerelease.Any(p => p.Length == 0)) return false;
        for (var i = 0; i < 3; i++)
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out core[i])) return false;
        return true;
    }

    // How this copy was installed decides the suggested command.
    internal static Origin Detect(string? processPath)
    {
        if (processPath is null) return Origin.Manual;
        var path = processPath.Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase)) return Origin.Portable;
        if (path.Contains("/scoop/apps/", StringComparison.OrdinalIgnoreCase) ||
            Environment.GetEnvironmentVariable("SCOOP") is { Length: > 0 } scoop &&
            path.StartsWith(scoop.Replace('\\', '/').TrimEnd('/') + "/apps/", StringComparison.OrdinalIgnoreCase))
            return Origin.Scoop;
        if (path.Contains("/Microsoft/WinGet/Packages/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/Microsoft/WinGet/Links/", StringComparison.OrdinalIgnoreCase))
            return Origin.Winget;
        return Origin.Manual;
    }

    internal static string Text(Found found, Origin origin) => origin switch
    {
        Origin.Scoop => Messages.NewVersionCommand.Format(found.Version, "scoop update coquena"),
        Origin.Winget => Messages.NewVersionCommand.Format(found.Version, "winget upgrade --id mstranich.Coquena"),
        _ => Messages.NewVersionDownload.Format(found.Version, found.Url)
    };

    // CLI: one line on stderr at the end, only for a person at a terminal and never next to
    // JSON output. The query waits at most Timeout, and only on the day's first command.
    internal static void AfterCommand(string[] args, Task<Found?> check, TextWriter error)
    {
        if (Console.IsErrorRedirected || args.Contains("--json") || args.Contains("--format") ||
            args.Length > 0 && args[0] is "tui" or "--version") return;
        try
        {
            if (check.Wait(Timeout) && check.Result is { } found)
                error.WriteLine(Text(found, Detect(Environment.ProcessPath)));
        }
        catch (Exception e) when (e is AggregateException or IOException) { }
    }

    private static (DateTimeOffset CheckedAt, string? Version, string? Url)? Read(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            return (root.GetProperty("checkedAt").GetDateTimeOffset(),
                root.TryGetProperty("latest", out var latest) ? latest.GetString() : null,
                root.TryGetProperty("url", out var url) ? url.GetString() : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    private static void Write(string path, DateTimeOffset at, string? version, string? url)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("checkedAt", at);
            if (version is not null) json.WriteString("latest", version);
            if (url is not null) json.WriteString("url", url);
            json.WriteEndObject();
        }
        File.WriteAllBytes(path, stream.ToArray());
    }
}
