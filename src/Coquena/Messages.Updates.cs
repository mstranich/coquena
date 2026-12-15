namespace Coquena;

// update and upgrade reports without --json.
public static partial class Messages
{
    public static readonly Text UpdateNoResources = new("The recipe declares no resources to query.");
    public static readonly Text UpdateAllCurrent = new("Everything is up to date.");
    public static readonly Text UpdateOneAvailable = new("There is 1 update available.");
    public static readonly Text UpdateManyAvailable = new("There are {0} updates available.");
    public static readonly Text UpdateHowToApply = new("To apply them: coquena upgrade.");
    public static readonly Text UpgradeNothing = new("There was nothing to update.");
    public static readonly Text UpgradeNoneApplied = new("No update was applied.");
    public static readonly Text UpgradeOneApplied = new("1 update was applied.");
    public static readonly Text UpgradeManyApplied = new("{0} updates were applied.");
    public static readonly Text UpgradeRestartNotice = new("Running services keep the previous version until they are restarted.");
    public static readonly Text UpdateCompanion = new("Companion {0}");
    public static readonly Text UpdateModel = new("Model {0}");
    public static readonly Text UpdateTemplate = new("Chat template {0}");
    public static readonly Text UpdateNewVersion = new("new version");
    public static readonly Text UpdateRevision = new("revision {0} → {1}");
    public static readonly Text UpdateNextStart = new("{0}; it will be used on the next start");
    public static readonly Text UpdateSkipped = new("no changes");
    public static readonly Text UpdateFixedVersion = new("the recipe pins the version; to update, change it to latest");
    public static readonly Text UpdateUnchanged = new("up to date");
    public static readonly Text UpdateNotApplicable = new("external file; Coquena does not update it");
    public static readonly Text UpdateNotPrepared = new("not downloaded yet; it is prepared with coquena up");
    public static readonly Text UpdateInconclusive = new("no compatible version was found to compare");
    public static readonly Text UpdateQueryFailed = new("the origin could not be queried; check the connection and repeat");
    public static readonly Text UpdateIntervention = new("the origin changed and the files must be chosen; repeat update in an interactive terminal");
    public static readonly Text UpdateOrphaned = new("no longer in the origin");
    // --all and --auto-clean.
    public static readonly Text UpdateAllHowToApply = new("To apply them: coquena upgrade --all.");
    public static readonly Text BulkNoScopes = new("There is no global definition or known project.");
    public static readonly Text BulkUnreachable = new("skipped: the project folder is not accessible");
    public static readonly Text BulkNotPrepared = new("skipped: nothing has been prepared yet");
    public static readonly Text BulkNoCombinations = new("skipped: there are no registered recipes");
    public static readonly Text BulkMissingFile = new("recipe skipped: the file {0} no longer exists");
    public static readonly Text AutoCleanSkipped = new("Not cleaned, the upgrade did not succeed: {0}");
    public static readonly Text UpdateUsage = new("update [-f file]... [--env-file file]... [--project-directory path] [--select reference]... [--json]\nupdate --global [--select reference]... [--json]\nupdate --all [--json]   Global scope and every recipe used in the known projects\nReferences: backend://variant, backend://alias, backend://project/alias, model://key, companion://key");
    public static readonly Text UpgradeUsage = new("upgrade [-f file]... [--env-file file]... [--project-directory path] [--select reference]... [--auto-clean] [--json]\nupgrade --global [--select reference]... [--auto-clean] [--json]\nupgrade --all [--auto-clean] [--json]\n--auto-clean: after a successful upgrade, delete what is not used, without asking.\nReferences: backend://variant, backend://alias, backend://project/alias, model://key, companion://key");
    // New Coquena release notice (VersionNotice).
    public static readonly Text NewVersionCommand = new("Coquena {0} is available. To update: {1}");
    public static readonly Text NewVersionDownload = new("Coquena {0} is available: {1}");
    public static readonly Text UpdateCheckShow = new("Checking for new Coquena versions: {0}.");
    public static readonly Text UpdateCheckOn = new("on");
    public static readonly Text UpdateCheckOff = new("off");
    public static readonly Text TuiColorsShow = new("TUI colors: {0}.");
    public static readonly Text TuiColorsAuto = new("auto");
    public static readonly Text TuiColors16 = new("16 colors");
    public static readonly Text TuiColorsTrueColor = new("24-bit color");
    public static readonly Text TuiColorsInUse = new("In use: {0} ({1}).");
    public static readonly Text TuiColorsFromEnvironment = new("COQUENA_COLOR");
    public static readonly Text TuiColorsFromConfiguration = new("configuration");
    public static readonly Text TuiColorsFromTerminal = new("detected in the terminal");
    public static readonly Text TuiColorsSaved = new("Colors: {0}. Applies when the TUI restarts.");
}