using System.Text.RegularExpressions;

namespace TodoX.Web.Services.Studio;

/// <summary>
/// A Google Drive file or folder pasted as a staff task's product. Only the Drive id is kept; the stored link is
/// rebuilt from it (never the pasted text), so nothing else can ride along in the URL.
/// </summary>
public sealed partial record GoogleDriveLink(string Id, bool IsFolder)
{
    public const string SourceName = "Google Drive";

    /// <summary>Stored, canonical link (matches the check constraint of studio.staff_task_products).</summary>
    public string Url => IsFolder
        ? $"https://drive.google.com/drive/folders/{Id}"
        : $"https://drive.google.com/file/d/{Id}/view";

    /// <summary>Drive's own player, shown in an iframe. Plays when the file is shared with the viewer or "anyone with the link".</summary>
    public string? PreviewUrl => IsFolder ? null : $"https://drive.google.com/file/d/{Id}/preview";

    /// <summary>Folder contents in Drive's embeddable grid.</summary>
    public string? FolderEmbedUrl => IsFolder ? $"https://drive.google.com/embeddedfolderview?id={Id}#grid" : null;

    [GeneratedRegex("^[A-Za-z0-9_-]{10,}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"/(?:file/d|folders)/([A-Za-z0-9_-]{10,})")]
    private static partial Regex PathId();

    [GeneratedRegex(@"[?&]id=([A-Za-z0-9_-]{10,})")]
    private static partial Regex QueryId();

    /// <summary>
    /// Reads the links Drive hands out: /file/d/ID/view, /open?id=ID, /uc?id=ID, /drive/folders/ID,
    /// /drive/u/0/folders/ID (drive.google.com or docs.google.com). Anything else is refused.
    /// </summary>
    public static GoogleDriveLink? TryParse(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        if (!uri.Host.Equals("drive.google.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.Equals("docs.google.com", StringComparison.OrdinalIgnoreCase)) return null;

        var path = uri.AbsolutePath;
        var folder = path.Contains("/folders/", StringComparison.Ordinal);
        var match = PathId().Match(path);
        if (!match.Success) match = QueryId().Match(uri.Query);
        if (!match.Success) return null;
        var id = match.Groups[1].Value;
        return IdPattern().IsMatch(id) ? new GoogleDriveLink(id, folder) : null;
    }

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlToken();

    /// <summary>One link read from a pasted list, with the text written beside it on its line as its name.</summary>
    public sealed record Pasted(GoogleDriveLink Link, string? Title);

    /// <summary>
    /// Reads many links at once: one per line (or several on a line, separated by spaces or commas). On a line with a
    /// single link, the other text of the line ("Video khai trương - https://drive...") becomes its name.
    /// Returns the Drive links (duplicates removed, in order) and how many pasted links were not Drive links.
    /// </summary>
    public static (IReadOnlyList<Pasted> Links, int Invalid) ParseMany(string? text)
    {
        var links = new List<Pasted>();
        var invalid = 0;
        if (string.IsNullOrWhiteSpace(text)) return (links, invalid);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var urls = UrlToken().Matches(line).Select(m => m.Value.TrimEnd(',', ';', ')', '.', '"', '\'')).ToList();
            if (urls.Count == 0) { invalid++; continue; }
            string? title = null;
            if (urls.Count == 1)
            {
                var rest = UrlToken().Replace(line, " ").Trim().Trim('-', '|', ':', ',', ';', '–', '—', '\t', ' ').Trim();
                title = rest.Length == 0 ? null : rest;
            }
            foreach (var url in urls)
            {
                if (TryParse(url) is not { } link) { invalid++; continue; }
                if (links.Any(x => x.Link.Url == link.Url)) continue;
                links.Add(new Pasted(link, title));
            }
        }
        return (links, invalid);
    }

    /// <summary>Only an already canonical link (what the app stores) is accepted when reading back.</summary>
    public static GoogleDriveLink? FromStored(string? url)
        => TryParse(url) is { } link && link.Url == url ? link : null;
}
