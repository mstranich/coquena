namespace Coquena;

public static partial class Messages
{
    public static readonly Text NavigationTemplates = new("Templates");
    public static readonly Text ChatTemplatesTitle = new("Chat templates");
    public static readonly Text TemplatesTableHeader = new("TEMPLATE                ORIGIN        STATE        USE");
    public static readonly Text TemplatesAliasHeader = new("ALIAS                   ORIGIN        STATE        LAYER");
    public static readonly Text TemplatesExtractButton = new("Extract…");
    public static readonly Text TemplatesDownloadButton = new("Download…");
    public static readonly Text TemplatesAddButton = new("Add…");
    public static readonly Text TemplatesNone = new("No chat templates in this scope.");
    public static readonly Text TemplatesNoneDeclared = new("The combination declares no chat templates.");
    public static readonly Text TemplatesManaged = new("managed");
    public static readonly Text TemplatesExternal = new("external");
    public static readonly Text TemplatesLocal = new("local");
    public static readonly Text TemplatesAvailable = new("✓ available");
    public static readonly Text TemplatesUnavailable = new("▲ missing");
    public static readonly Text TemplatesNotPrepared = new("not prepared");
    public static readonly Text TemplatesTemplateField = new("template ");
    public static readonly Text TemplatesFollowsField = new("follows ");
    public static readonly Text TemplatesUsedByField = new("used by ");
    public static readonly Text TemplatesNoUse = new("no preset");
    public static readonly Text TemplatesAddTitle = new("Add chat template");
    public static readonly Text TemplatesNameField = new("name");
    public static readonly Text TemplatesFileField = new("template");
    public static readonly Text TemplatesAddHint = new("Registered as external in the Global inventory: Coquena does not copy or update it.");
    public static readonly Text TemplatesReplaceTitle = new("Replace template");
    public static readonly Text TemplatesReplaceConfirm = new("«{0}» already exists and points to another file. Replace it?");
    public static readonly Text TemplatesReplaceButton = new("Replace");
    public static readonly Text TemplatesDownloadTitle = new("Download chat template");
    public static readonly Text TemplatesOriginField = new("origin");
    public static readonly Text TemplatesRepositoryField = new("repo/URL");
    public static readonly Text TemplatesRevisionField = new("rev");
    public static readonly Text TemplatesDownloadHint = new("Without template: chat_template.jinja. Without rev: main, then master; the commit is pinned. A URL takes neither.");
    public static readonly Text TemplatesExtractTitle = new("Extract template from GGUF");
    public static readonly Text TemplatesModelField = new("model");
    public static readonly Text TemplatesTargetField = new("target");
    public static readonly Text TemplatesExtractHint = new("Model selector or GGUF path. Only the header is read. The file stays outside management.");
    public static readonly Text TemplatesExtractButtonAccept = new("Extract");
    public static readonly Text TemplatesMissingField = new("Complete the required fields.");
    public static readonly Text TemplatesRemoveTitle = new("Remove template · {0}");
    public static readonly Text TemplatesRemoveConfirm = new("Remove {0}? Only files owned by Coquena are deleted.");
}
