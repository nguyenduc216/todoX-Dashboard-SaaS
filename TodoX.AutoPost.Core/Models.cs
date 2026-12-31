using System.Text.Json;
using System.Text.Json.Serialization;
using TodoX.ReupVideo.Storage;

namespace TodoX.AutoPost;

public enum ChannelKind
{
    /// <summary>Posted by the app through the Facebook Graph API.</summary>
    Fanpage,
    /// <summary>Shopee Video: no approved API access yet, so the app prepares the post and the user presses post.</summary>
    Shopee,
    /// <summary>Personal Facebook profile: Facebook removed API posting to profiles in 2018, so this is always by hand.</summary>
    FacebookProfile
}

/// <summary>A Shopee account or a personal Facebook profile the user posts to by hand when the app says it is time.</summary>
public sealed class ManualChannel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ChannelKind Kind { get; set; } = ChannelKind.Shopee;
    public string Name { get; set; } = "";
}

public enum TargetState
{
    /// <summary>Waiting for its time.</summary>
    Waiting,
    Posting,
    Posted,
    Failed,
    /// <summary>The connection broke after the video was sent: it may or may not be on the page. Never posted again by itself.</summary>
    NeedsCheck,
    /// <summary>Manual channel: it is time, the user has to post.</summary>
    ReadyManual,
    /// <summary>The app was off for too long after the planned time.</summary>
    Missed
}

public enum CommentState { None, Pending, Done, Failed }

/// <summary>One video on one page / account.</summary>
public sealed class PostTarget
{
    public ChannelKind Kind { get; set; }
    /// <summary>Page ID, or <see cref="ManualChannel.Id"/>.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public TargetState State { get; set; }
    public string? VideoId { get; set; }
    public string? PostId { get; set; }
    public DateTime? PostedAt { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextTryAt { get; set; }
    /// <summary>Kept back by a page limit or pause, so a late start is not the user's app being off.</summary>
    public bool Held { get; set; }
    public string? Error { get; set; }
    public CommentState Comment { get; set; }
    public string? CommentId { get; set; }
    public int CommentAttempts { get; set; }
    public string? CommentError { get; set; }
}

public sealed class PostJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string VideoPath { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Final post text, hashtags included.</summary>
    public string Caption { get; set; } = "";
    public string? ProductLink { get; set; }
    /// <summary>Final text of the first comment; empty = no comment.</summary>
    public string CommentText { get; set; } = "";
    public DateTime DueAt { get; set; }
    public List<PostTarget> Targets { get; set; } = [];
}

public sealed class AutoPostSettings
{
    /// <summary>Fanpages, Facebook app and tokens, in the shape ReupVideo's token code works with.</summary>
    public AppSettings Facebook { get; set; } = new();
    public List<ManualChannel> ManualChannels { get; set; } = [];
    public List<string> Folders { get; set; } = [];
    public bool IncludeSubfolders { get; set; } = true;
    public string? LastExcel { get; set; }
    /// <summary>{noidung} = "Nội dung" column (or the video name), {ten}, {hashtag}, {link}.</summary>
    public string CaptionTemplate { get; set; } = "{noidung}\n\n{hashtag}";
    public string ExtraHashtags { get; set; } = "";
    public string CommentTemplate { get; set; } = "🛒 Link sản phẩm: {link}";
    public bool ScheduleByTimes { get; set; }
    public int IntervalMinutes { get; set; } = 60;
    public string DailyTimes { get; set; } = "08:00, 12:00, 20:00";
    /// <summary>Shortest pause between two posts on the same page.</summary>
    public int MinutesBetweenPosts { get; set; } = 5;
    /// <summary>Facebook allows 30 API Reels per page in 24 hours; kept lower because other apps may post too.</summary>
    public int MaxPostsPerPagePerDay { get; set; } = 25;
    /// <summary>Later than this after the planned time (app was off) → not posted by itself.</summary>
    public int LateLimitHours { get; set; } = 12;
    public bool Paused { get; set; }
    /// <summary>Download and install newer versions from todox.vn by itself.</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>false: page and time must be in the file. true: rows without them use the ones chosen in the app.</summary>
    public bool UseDefaults { get; set; }
    /// <summary>Page ID → permissions its token lacks (empty = none), from the last check.</summary>
    public Dictionary<string, List<string>> MissingPermissions { get; set; } = [];
    /// <summary>The user says their Facebook app is in Live mode; Facebook has no call to ask.</summary>
    public bool FacebookAppIsLive { get; set; }
    /// <summary>Windows does not go to sleep while posts are waiting.</summary>
    public bool KeepAwake { get; set; } = true;

    public static AutoPostSettings Load(string file) => JsonFile.Load<AutoPostSettings>(file) ?? new AutoPostSettings();

    public void Save(string file) => JsonFile.Save(file, this);
}

internal static class JsonFile
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>null when missing or broken; a broken file is kept beside it as .broken-* and never silently lost.</summary>
    public static T? Load<T>(string file) where T : class
    {
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file), Options);
        }
        catch (JsonException)
        {
            File.Copy(file, file + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return null;
        }
    }

    public static void Save<T>(string file, T value)
    {
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Options));
        File.Move(temp, file, overwrite: true);
    }
}
