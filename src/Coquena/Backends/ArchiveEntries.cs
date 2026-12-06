using System.Formats.Tar;
using System.IO.Compression;

namespace Coquena.Backends;

// Reads official backend archives (zip on Windows, tar.gz on Linux and macOS) as a single
// sequence of directories and regular files. Symbolic links are never created: a link inside
// the archive is materialized as a copy of the file it points to, so the managed tree holds no links.
internal sealed record ArchiveItem(string Name, bool IsDirectory, long Length, bool Unsafe, UnixFileMode Mode, Func<Stream> Open);

internal static class ArchiveEntries
{
    public static string Extension(string artifactName) =>
        artifactName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ? "tar.gz" : "zip";

    public static IEnumerable<ArchiveItem> Read(string path, string artifactName) =>
        Extension(artifactName) == "tar.gz" ? ReadTar(path) : ReadZip(path);

    private static IEnumerable<ArchiveItem> ReadZip(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        foreach (var entry in archive.Entries)
        {
            // Unix symlinks and Windows reparse-point attributes are never extracted.
            var mode = (entry.ExternalAttributes >> 16) & 0xf000;
            var unsafeEntry = mode is not (0 or 0x8000 or 0x4000) || (entry.ExternalAttributes & 0x400) != 0;
            var name = entry.FullName.Replace('\\', '/');
            var directory = name.EndsWith('/');
            yield return new(directory ? name[..^1] : name, directory, entry.Length, unsafeEntry,
                (UnixFileMode)((entry.ExternalAttributes >> 16) & 0x1ff), entry.Open);
        }
    }

    private static IEnumerable<ArchiveItem> ReadTar(string path)
    {
        // First pass: names, sizes and links, so links can be resolved before streaming data.
        var files = new Dictionary<string, long>(StringComparer.Ordinal);
        var links = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new List<string>();
        using (var reader = Open(path))
            while (reader.GetNextEntry(false) is { } entry)
            {
                var name = Clean(entry.Name);
                names.Add(name);
                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile) files[name] = entry.Length;
                else if (entry.EntryType == TarEntryType.SymbolicLink) links[name] = entry.LinkName;
            }
        // A single top-level folder wraps the content: strip it so the server sits at the root.
        var top = names.Select(n => n.Split('/')[0]).Distinct().Take(2).ToArray();
        var strip = top.Length == 1 && names.Any(n => n.Contains('/')) ? top[0] + "/" : "";
        string Relative(string name) => strip.Length > 0 && name.StartsWith(strip, StringComparison.Ordinal) ? name[strip.Length..] : name;
        using var data = Open(path);
        while (data.GetNextEntry(true) is { } entry)
        {
            var name = Clean(entry.Name);
            var relative = Relative(name);
            if (relative.Length == 0 || name == top[0] && strip.Length > 0 && entry.EntryType == TarEntryType.Directory) continue;
            var mode = (UnixFileMode)((int)entry.Mode & 0x1ff);
            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    yield return new(relative, true, 0, false, mode, () => Stream.Null);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    yield return new(relative, false, entry.Length, false, mode, () => entry.DataStream!);
                    break;
                case TarEntryType.SymbolicLink:
                    var target = Resolve(name, links, files);
                    if (target is null) { yield return new(relative, false, 0, true, mode, () => Stream.Null); break; }
                    var targetName = target;
                    yield return new(relative, false, files[target], false, mode, () => CopyOf(path, targetName));
                    break;
                default:
                    yield return new(relative, false, 0, true, mode, () => Stream.Null);
                    break;
            }
        }
    }

    // Only literal "./" prefixes go: anything else, such as "../" or a leading "/", must reach the path check and be rejected.
    private static string Clean(string name)
    {
        name = name.Replace('\\', '/');
        while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        return name.TrimEnd('/');
    }

    private static string? Resolve(string name, Dictionary<string, string> links, Dictionary<string, long> files)
    {
        var current = name;
        for (var hops = 0; hops < 8; hops++)
        {
            if (!links.TryGetValue(current, out var raw)) return files.ContainsKey(current) ? current : null;
            if (raw.StartsWith('/')) return null;
            var parts = new List<string>(current.Split('/')[..^1]);
            foreach (var piece in raw.Replace('\\', '/').Split('/'))
            {
                if (piece is "" or ".") continue;
                if (piece == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); }
                else parts.Add(piece);
            }
            current = string.Join('/', parts);
        }
        return null;
    }

    private static Stream CopyOf(string path, string name)
    {
        using var reader = Open(path);
        while (reader.GetNextEntry(true) is { } entry)
            if (Clean(entry.Name) == name && entry.DataStream is { } source)
            {
                var copy = new MemoryStream();
                source.CopyTo(copy);
                copy.Position = 0;
                return copy;
            }
        throw new InvalidDataException(name);
    }

    private static TarReader Open(string path) =>
        new(new GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), CompressionMode.Decompress), false);
}
