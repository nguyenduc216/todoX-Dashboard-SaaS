namespace TodoX.AutoPost;

public sealed record VideoMatch(string? Path, string? Error);

/// <summary>Every video in the chosen folders, looked up by the name written in Excel.</summary>
public sealed class VideoFolders
{
    private readonly List<string> _files;
    private readonly ILookup<string, string> _byName;
    private readonly ILookup<string, string> _byLooseName;

    private VideoFolders(List<string> files, List<string> problems)
    {
        _files = files;
        Problems = problems;
        _byName = files.ToLookup(f => Names.Key(System.IO.Path.GetFileNameWithoutExtension(f)));
        _byLooseName = files.ToLookup(f => Names.LooseKey(System.IO.Path.GetFileNameWithoutExtension(f)));
    }

    public IReadOnlyList<string> Files => _files;

    /// <summary>Folders that could not be read (deleted, unplugged drive).</summary>
    public IReadOnlyList<string> Problems { get; }

    public static VideoFolders Scan(IEnumerable<string> folders, bool includeSubfolders)
    {
        var files = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        var options = new EnumerationOptions { RecurseSubdirectories = includeSubfolders, IgnoreInaccessible = true };
        foreach (var folder in folders)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", options))
                {
                    if (Names.VideoExtensions.Contains(System.IO.Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    {
                        files.Add(System.IO.Path.GetFullPath(file));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Không đọc được thư mục {folder}: {ex.Message}");
            }
        }

        return new VideoFolders(files.ToList(), problems);
    }

    /// <summary>
    /// "ten video", "ten video.mp4" or "thu muc/ten video". Two files with the same name are never guessed between.
    /// </summary>
    public VideoMatch Find(string name)
    {
        var wanted = Names.StripVideoExtension(name.Trim()).Replace('\\', '/').Trim('/');
        List<string> found;
        if (wanted.Contains('/'))
        {
            var suffix = "/" + Names.Key(wanted);
            found = _files.Where(f => ("/" + Names.Key(Names.StripVideoExtension(f).Replace('\\', '/'))).EndsWith(suffix, StringComparison.Ordinal)).ToList();
        }
        else
        {
            found = _byName[Names.Key(wanted)].ToList();
            if (found.Count == 0 && Names.LooseKey(wanted) is { Length: > 0 } loose)
            {
                found = _byLooseName[loose].ToList();
            }
        }

        return found.Count switch
        {
            1 => new VideoMatch(found[0], null),
            0 => new VideoMatch(null, "Không tìm thấy video trong các thư mục đã chọn"),
            _ => new VideoMatch(null, $"Có {found.Count} video trùng tên: ghi thêm thư mục, VD \"{System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(found[0]))}/{System.IO.Path.GetFileName(found[0])}\"")
        };
    }
}
