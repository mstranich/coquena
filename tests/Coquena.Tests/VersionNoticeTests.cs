using Coquena.Configuration;
using Coquena.Storage;

namespace Coquena.Tests;

// New-version notice with a simulated GitHub endpoint: no network is used.
internal static class VersionNoticeTests
{
    private const string Releases = """
        [
          {"tag_name": "v0.7.0-beta.1", "prerelease": true, "draft": false, "html_url": "https://example.test/beta"},
          {"tag_name": "v0.6.1", "prerelease": false, "draft": true, "html_url": "https://example.test/draft"},
          {"tag_name": "v0.6.0", "prerelease": false, "draft": false, "html_url": "https://example.test/0.6.0"},
          {"tag_name": "v0.5.0", "prerelease": false, "draft": false, "html_url": "https://example.test/0.5.0"},
          {"tag_name": "nightly", "prerelease": false, "draft": false}
        ]
        """;

    public static async Task Run()
    {
        // Precedence.
        Check(VersionNotice.Compare("0.6.0", "0.5.9") > 0 && VersionNotice.Compare("0.10.0", "0.9.0") > 0, "numeric core");
        Check(VersionNotice.Compare("0.6.0", "0.6.0-beta.1") > 0, "release above its prerelease");
        Check(VersionNotice.Compare("0.6.0-beta.2", "0.6.0-beta.10") < 0, "numeric prerelease identifiers");
        Check(VersionNotice.Compare("0.6.0-alpha", "0.6.0-beta") < 0 && VersionNotice.Compare("0.6.0+abc", "0.6.0") == 0, "alphanumeric and build metadata");

        // Release list: drafts, invalid tags and prereleases for stable installations are skipped.
        Check(VersionNotice.Latest(Releases, false) is { Version: "0.6.0", Url: "https://example.test/0.6.0" }, "latest stable");
        Check(VersionNotice.Latest(Releases, true)?.Version == "0.7.0-beta.1", "latest with prereleases");

        // Installation origin.
        Check(VersionNotice.Detect(@"C:\Users\u\scoop\apps\coquena\current\coquena.exe") == VersionNotice.Origin.Scoop, "scoop path");
        Check(VersionNotice.Detect(@"C:\Users\u\AppData\Local\Microsoft\WinGet\Packages\mstranich.Coquena_x\coquena.exe") == VersionNotice.Origin.Winget, "winget path");
        Check(VersionNotice.Detect(@"C:\Program Files\dotnet\dotnet.exe") == VersionNotice.Origin.Portable, "portable through dotnet");
        Check(VersionNotice.Detect(@"D:\tools\coquena.exe") == VersionNotice.Origin.Manual && VersionNotice.Detect(null) == VersionNotice.Origin.Manual, "manual download");
        var found = new VersionNotice.Found("0.6.0", "https://example.test/0.6.0");
        Check(VersionNotice.Text(found, VersionNotice.Origin.Scoop).Contains("scoop update coquena"), "scoop command");
        Check(VersionNotice.Text(found, VersionNotice.Origin.Winget).Contains("winget upgrade"), "winget command");
        Check(VersionNotice.Text(found, VersionNotice.Origin.Manual).Contains(found.Url), "manual link");

        var root = Path.Combine(Path.GetTempPath(), "coquena-version-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var home = new Home(root);
            var queries = 0;
            Task<string> Answer(CancellationToken _) { queries++; return Task.FromResult(Releases); }
            var day = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

            Check(await VersionNotice.QueryAsync(home, Answer, day, "0.5.0") is { Version: "0.6.0" } && queries == 1, "newer version found");
            Check(await VersionNotice.QueryAsync(home, Answer, day, "0.5.0", fresh: true) is { Version: "0.6.0" } && queries == 2, "update asks again the same day");
            queries = 1;
            Check(await VersionNotice.QueryAsync(home, Answer, day.AddHours(5), "0.5.0") is { Version: "0.6.0" } && queries == 1, "same day uses the cache");
            Check(await VersionNotice.QueryAsync(home, Answer, day.AddHours(5), "0.6.0") is null && queries == 1, "same version is silent");
            Check(await VersionNotice.QueryAsync(home, Answer, day.AddDays(1), "0.6.0-beta.1") is { Version: "0.7.0-beta.1" } && queries == 2, "prerelease installation sees prereleases");

            // Offline: silent, and the failed attempt waits for the next day.
            var failures = 0;
            Task<string> Offline(CancellationToken _) { failures++; throw new HttpRequestException("offline"); }
            var later = day.AddDays(3);
            Check(await VersionNotice.QueryAsync(home, Offline, later, "0.5.0") is null && failures == 1, "offline is silent");
            // The cached prerelease from the beta installation is not offered to a stable one.
            Check(await VersionNotice.QueryAsync(home, Offline, later.AddHours(1), "0.5.0") is null && failures == 1, "one attempt per day while offline");

            // Unparseable answer and slow endpoint.
            Check(await VersionNotice.QueryAsync(home, _ => Task.FromResult("<html>"), later.AddDays(1), "0.5.0") is null, "invalid answer is silent");
            Check(await VersionNotice.QueryAsync(home, async token => { await Task.Delay(TimeSpan.FromSeconds(30), token); return Releases; }, later.AddDays(2), "0.5.0") is null, "timeout is silent");

            // Configuration turns it off without querying.
            var manager = new ConfigurationManager(home);
            manager.SetUpdateCheck(false);
            Check(!manager.UpdateCheck(), "configuration off");
            Check(await VersionNotice.QueryAsync(home, _ => throw new Exception("unexpected query"), current: "0.5.0", fresh: true) is null, "update respects the configuration");
            queries = 0;
            Check(await VersionNotice.QueryAsync(home, Answer, later.AddDays(10), "0.5.0") is null && queries == 0, "off does not query");
            manager.SetUpdateCheck(true);
            Check(manager.UpdateCheck() && !File.ReadAllText(Path.Combine(root, "config.json")).Contains("updateCheck", StringComparison.OrdinalIgnoreCase), "on is the default and is not stored");

            // Missing home: nothing is created.
            var missing = new Home(Path.Combine(root, "missing"));
            Check(await VersionNotice.QueryAsync(missing, Answer, day, "0.5.0") is null && !Directory.Exists(missing.Root), "missing home untouched");
        }
        finally { Directory.Delete(root, true); }
        Console.WriteLine($"VersionNotice: {checks} comprobaciones");
    }

    private static int checks;
    private static void Check(bool ok, string message)
    { checks++; if (!ok) throw new Exception("VersionNotice test failed: " + message); }
}
