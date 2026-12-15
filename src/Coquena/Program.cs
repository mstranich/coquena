using Coquena;
using Coquena.Servers;
using Coquena.Storage;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);

if (args.Length == 2 && args[0] == "--internal-server-signal" && Guid.TryParse(args[1], out var id))
{
    try { return ServerRuntime.SignalWorker(Home.Resolve(), id); }
    catch { return 1; }
}

if (args.Length == 5 && args[0] == "--internal-scoped-signal")
{
    try { return ScopedServiceProcess.SignalWorker(args[1], args[2], args[3], args[4]); }
    catch { return 1; }
}

// Progress shares one live line; ordinary output closes it before writing.
// Texts in the configured language; English when nothing else applies.
Localization.Start(Console.Error);
LiveLine.Install();
// Commands stop on Ctrl+C even when the parent process launched Coquena ignoring it.
WindowsServerProcess.AcceptInterrupt();
// The new-version check runs alongside the command; the TUI shows it as a notice.
var versionCheck = args is ["tui"] || Console.IsErrorRedirected ? Task.FromResult<VersionNotice.Found?>(null)
    // update asks for the latest release now instead of waiting for the daily query.
    : Task.Run(() => { try { return VersionNotice.CheckAsync(Home.Resolve(), fresh: args.FirstOrDefault(a => a is not ("--global" or "-g" or "--private")) == "update"); } catch (StorageException) { return Task.FromResult<VersionNotice.Found?>(null); } });
var code = Cli.Run(args, Console.Out, Console.Error);
VersionNotice.AfterCommand(args, versionCheck, Console.Error);
return code;
