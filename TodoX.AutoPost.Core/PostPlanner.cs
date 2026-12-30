using TodoX.ReupVideo.Core;

namespace TodoX.AutoPost;

public sealed record Channel(ChannelKind Kind, string Key, string Name);

/// <summary>One Excel row checked against the folders and channels, shown to the user before anything is queued.</summary>
public sealed class PlannedPost
{
    public required ExcelRow Row { get; init; }
    public string? VideoPath { get; init; }
    public List<Channel> Channels { get; init; } = [];
    public DateTime? DueAt { get; set; }
    public string? Error { get; set; }
    public string? Warning { get; init; }
}

public static class PostPlanner
{
    public static List<Channel> Channels(AutoPostSettings settings) =>
        settings.Facebook.FacebookPages.Select(p => new Channel(ChannelKind.Fanpage, p.PageId, p.Name))
            .Concat(settings.ManualChannels.Select(m => new Channel(m.Kind, m.Id, m.Name))).ToList();

    /// <summary>Checks every row. <paramref name="ticked"/> is used for rows with an empty "Đăng lên" cell.</summary>
    public static List<PlannedPost> Check(IEnumerable<ExcelRow> rows, VideoFolders folders, IReadOnlyList<Channel> all, IReadOnlyList<Channel> ticked, DateTime now)
    {
        var result = new List<PlannedPost>();
        foreach (var row in rows)
        {
            var match = row.Video.Length > 0 ? folders.Find(row.Video) : new VideoMatch(null, null);
            var error = row.Error ?? match.Error;
            var channels = new List<Channel>();
            foreach (var name in row.Channels)
            {
                var hits = all.Where(c => c.Key == name || Names.Key(c.Name) == Names.Key(name)).ToList();
                if (hits.Count == 1)
                {
                    channels.Add(hits[0]);
                }
                else
                {
                    error ??= hits.Count == 0 ? $"Không có nơi đăng tên \"{name}\"" : $"Có {hits.Count} nơi đăng cùng tên \"{name}\": ghi Page ID thay cho tên";
                }
            }

            if (row.Channels.Count == 0)
            {
                channels.AddRange(ticked);
            }

            if (row.DueAt < now)
            {
                error ??= $"Giờ đăng {row.DueAt:HH:mm dd/MM/yyyy} đã qua";
            }

            result.Add(new PlannedPost
            {
                Row = row,
                VideoPath = match.Path,
                Channels = channels.Distinct().ToList(),
                DueAt = row.DueAt,
                Error = error ?? (channels.Count == 0 ? "Chưa chọn nơi đăng" : null),
                Warning = row.Link is null ? "Không có link sản phẩm, sẽ không bình luận" : null
            });
        }

        return result;
    }

    /// <summary>Gives a time to the rows that have none: every N minutes from <paramref name="start"/>, or one per daily slot.</summary>
    public static void AssignTimes(IEnumerable<PlannedPost> posts, DateTime start, int intervalMinutes, IReadOnlyList<TimeSpan>? dailySlots)
    {
        var open = posts.Where(p => p.Error is null && p.Row.DueAt is null).ToList();
        if (dailySlots is { Count: > 0 })
        {
            var slots = Slots(start, dailySlots).GetEnumerator();
            foreach (var post in open)
            {
                slots.MoveNext();
                post.DueAt = slots.Current;
            }

            return;
        }

        for (var i = 0; i < open.Count; i++)
        {
            open[i].DueAt = start.AddMinutes((long)i * intervalMinutes);
        }
    }

    private static IEnumerable<DateTime> Slots(DateTime start, IReadOnlyList<TimeSpan> times)
    {
        for (var day = start.Date; ; day = day.AddDays(1))
        {
            foreach (var time in times.Order())
            {
                if (day + time >= start)
                {
                    yield return day + time;
                }
            }
        }
    }

    public static PostJob ToJob(PlannedPost post, AutoPostSettings settings)
    {
        var row = post.Row;
        var title = Path.GetFileNameWithoutExtension(post.VideoPath!);
        var hashtags = Names.Hashtags(row.Hashtags, settings.ExtraHashtags);
        string Fill(string template) => template.Replace("\r\n", "\n")
            .Replace("{noidung}", row.Content.Length > 0 ? row.Content : title)
            .Replace("{ten}", title)
            .Replace("{hashtag}", hashtags)
            .Replace("{link}", row.Link ?? "")
            .Trim();

        var comment = "";
        if (row.Link is not null)
        {
            comment = Fill(row.Comment.Length > 0 ? row.Comment : settings.CommentTemplate);
            if (!comment.Contains(row.Link, StringComparison.Ordinal))
            {
                comment = (comment + "\n" + row.Link).Trim();
            }
        }

        return new PostJob
        {
            VideoPath = post.VideoPath!,
            Title = title,
            Caption = Fill(settings.CaptionTemplate),
            ProductLink = row.Link,
            CommentText = comment,
            DueAt = post.DueAt!.Value,
            Targets = post.Channels.Select(c => new PostTarget { Kind = c.Kind, Key = c.Key, Name = c.Name }).ToList()
        };
    }

    public static List<TimeSpan> ParseTimes(string text, out List<string> invalid) => SchedulePlanner.ParseTimes([text], out invalid);
}
