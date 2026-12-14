namespace Coquena;

public static partial class Messages
{
    public static readonly Text TemplateInvalidSource = new("Invalid chat template origin: use publisher/repository[?file=…&rev=…], an HTTP(S) URL or a local file, and declare only one of repository, url or file alone.");
    public static readonly Text TemplateOperationFailed = new("The chat template operation could not be completed.");
    public static readonly Text TemplateNotFound = new("The chat template is not registered.");
    public static readonly Text TemplateInvalidName = new("Invalid template name: it cannot be empty or contain /, \\, :, #, ?, & or control characters.");
    public static readonly Text TemplateUnavailable = new("The chat template file does not exist, cannot be read or is not UTF-8 text.");
    public static readonly Text TemplateCollision = new("Another chat template already uses that name or that file.");
    public static readonly Text TemplateContentChanged = new("The chat template content does not match the fixed resolution.");
    public static readonly Text TemplateFileNotFound = new("The file does not exist in the repository. Indicate it with ?file= or the file field.");
    public static readonly Text TemplateRevisionNotFound = new("The revision indicated with rev does not exist in the repository; indicate another one in the recipe.");
    public static readonly Text TemplateDefaultRevisionsMissing = new("The repository has neither a main nor a master branch; indicate the revision with rev.");
    public static readonly Text TemplateRemovalPending = new("The chat template has a pending removal; repeat template remove to finish it.");
    public static readonly Text TemplateRelocated = new("The followed file moved to {0} with the same content; upgrade adopts the new path without editing the recipe.");
    public static readonly Text TemplateFileMoved = new("The followed file no longer exists and its content cannot be located unambiguously; indicate file in the recipe.");
    public static readonly Text TemplateFollowedRevisionMissing = new("The followed branch or tag {0} no longer exists; indicate the new reference with rev in the recipe.");
    public static readonly Text TemplateGgufNotFound = new("The GGUF file {0} does not exist.");
    public static readonly Text TemplateNotText = new("The downloaded chat template is not UTF-8 text.");
    public static readonly Text TemplateInUse = new("A preset or a protected service configuration uses the chat template.");
    public static readonly Text TemplateLocalFileNotFound = new("The chat template file does not exist.");
    public static readonly Text TemplateNeitherFileNorOrigin = new("The value is neither an existing file nor a valid template origin (publisher/repository[?file=…&rev=…] or an HTTP(S) URL).");
    public static readonly Text TemplatePluralPrefix = new("Did you mean template://{0}? The section is templates:, the reference prefix is template://.");
    public static readonly Text MaintenanceTemplates = new("Chat templates");
    public static readonly Text TemplateUsage = new("template list | show <name> | add <path> --name <name> [--yes] | download <owner/repository[?file=…&rev=…]|URL> | remove <name> | extract <model|GGUF path> <file> [--yes]; options: --global, --json, -f, --base, --env-file.");
    public static readonly Text TemplateNoneRegistered = new("No chat templates are registered in this scope.");
    public static readonly Text TemplateAvailableLabel = new("available");
    public static readonly Text TemplateUnavailableLabel = new("unavailable");
    public static readonly Text TemplateShowName = new("Template: {0}");
    public static readonly Text TemplateShowOrigin = new("Origin: {0}");
    public static readonly Text TemplateShowRevision = new("Pinned commit: {0}");
    public static readonly Text TemplateShowHash = new("SHA-256: {0}");
    public static readonly Text TemplateShowPath = new("File: {0}");
    public static readonly Text TemplateLocalOrigin = new("local file");
    public static readonly Text TemplateAdded = new("Template {0} registered in place: {1}");
    public static readonly Text TemplateDownloaded = new("Template {0} downloaded to {1}");
    public static readonly Text TemplateRemoved = new("Template {0} removed.");
    public static readonly Text TemplateExtracted = new("Embedded template written to {0}. The file is outside Coquena management.");
    public static readonly Text TemplateNotEmbedded = new("The GGUF does not contain an embedded chat template (tokenizer.chat_template).");
    public static readonly Text TemplateReplaceQuestion = new("Replace {0}? [y/N]");
    public static readonly Text TemplateReplaceNeedsYes = new("{0} already exists; confirm the replacement with --yes.");
    public static readonly Text TemplateReplaceCancelled = new("Not replaced.");
}
