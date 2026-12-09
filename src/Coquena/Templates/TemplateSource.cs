using Coquena.Recipes;

namespace Coquena.Templates;

public enum TemplateOrigin { HuggingFace, Url, Local }

// Where a chat template comes from. The recipe keeps the declared form; this is
// the normalized selection that the registry and the resolution record.
public sealed record TemplateSource(TemplateOrigin Origin, string? Repository = null, string? File = null,
    string? Revision = null, string? Url = null, string? LocalPath = null)
{
    public const string DefaultFile = "chat_template.jinja";
    public static readonly string[] DefaultRevisions = ["main", "master"];

    public string RepositoryFile => File ?? DefaultFile;

    // Normalized registry identity of a remote source: repository and file, or the URL.
    // The revision is not part of it; each installation records the revision it resolved.
    public string Canonical => Origin switch
    {
        TemplateOrigin.HuggingFace => Repository + "?file=" + RepositoryFile,
        TemplateOrigin.Url => Url!,
        _ => LocalPath!
    };

    public static bool IsUrl(string text) =>
        text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    // ./, ../, /, \, a drive letter or a UNC path always mean a local file.
    public static bool IsExplicitLocal(string text) =>
        text.StartsWith("./", StringComparison.Ordinal) || text.StartsWith("../", StringComparison.Ordinal) ||
        text.StartsWith(".\\", StringComparison.Ordinal) || text.StartsWith("..\\", StringComparison.Ordinal) ||
        text.StartsWith('/') || text.StartsWith('\\') ||
        text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':';

    // Short form: owner/repository[?file=…&rev=…] in any order, or an HTTP(S) URL.
    public static TemplateSource ParseShort(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw Invalid();
        if (IsUrl(text)) return FromUrl(text);
        var query = text.IndexOf('?');
        var repository = query < 0 ? text : text[..query];
        if (!ValidRepository(repository)) throw Invalid();
        string? file = null, revision = null;
        if (query >= 0)
        {
            var parameters = text[(query + 1)..];
            if (parameters.Length == 0) throw Invalid();
            foreach (var pair in parameters.Split('&'))
            {
                var equals = pair.IndexOf('=');
                if (equals <= 0 || equals == pair.Length - 1) throw Invalid();
                var name = pair[..equals];
                var value = Uri.UnescapeDataString(pair[(equals + 1)..]);
                if (name == "file" && file is null) file = Path(value);
                else if (name == "rev" && revision is null) revision = Nonempty(value);
                else throw Invalid();
            }
        }
        return new(TemplateOrigin.HuggingFace, repository, file, revision);
    }

    // Long form: exactly one origin among repository, url and file alone.
    public static TemplateSource FromRecipe(RecipeValue value)
    {
        if (value.Kind == RecipeKind.String) return ParseShort(value.Text!);
        var repository = value.Get("repository")?.Text;
        var url = value.Get("url")?.Text;
        var file = value.Get("file")?.Text;
        var revision = value.Get("rev")?.Text;
        if (url is not null)
        {
            if (repository is not null || file is not null || revision is not null) throw Invalid();
            return FromUrl(url);
        }
        if (repository is not null)
        {
            if (!ValidRepository(repository)) throw Invalid();
            return new(TemplateOrigin.HuggingFace, repository, file is null ? null : Path(file), revision is null ? null : Nonempty(revision));
        }
        if (file is null || revision is not null) throw Invalid();
        return new(TemplateOrigin.Local, LocalPath: Nonempty(file));
    }

    private static TemplateSource FromUrl(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host)) throw Invalid();
        return new(TemplateOrigin.Url, Url: text);
    }

    private static string Path(string path)
    {
        Nonempty(path);
        try { Coquena.Models.HuggingFaceStore.ValidatePath(path); }
        catch (Coquena.Models.ModelSourceException) { throw Invalid(); }
        return path;
    }

    private static string Nonempty(string text) => string.IsNullOrWhiteSpace(text) ? throw Invalid() : text;

    private static bool ValidRepository(string text) => text.Split('/') is [var owner, var repo] &&
        owner.Length > 0 && repo.Length > 0 && !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is ':' or '\\' or '#' or '?' or '&');

    private static TemplateSourceException Invalid() => new("invalid-template-source", Messages.TemplateInvalidSource.ToString());
}

public sealed class TemplateSourceException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
