namespace TodoX.AutoPost;

public sealed class QueueData
{
    public List<PostJob> Jobs { get; set; } = [];
    /// <summary>Page ID → no posting before this time (Facebook said "too many" or "blocked").</summary>
    public Dictionary<string, DateTime> PagePauses { get; set; } = [];
}

/// <summary>Planned and finished posts (queue.json). Saved on every change, so a crash never posts a video twice.</summary>
public sealed class PostQueue
{
    private readonly string _file;
    private readonly object _gate = new();
    private readonly QueueData _data;

    public event Action? Changed;

    private PostQueue(string file, QueueData data)
    {
        _file = file;
        _data = data;
    }

    public static PostQueue Load(string file)
    {
        var data = JsonFile.Load<QueueData>(file) ?? new QueueData();
        foreach (var target in data.Jobs.SelectMany(j => j.Targets).Where(t => t.State == TargetState.Posting))
        {
            // The app closed in the middle of an upload.
            target.State = TargetState.NeedsCheck;
            target.Error = "App bị tắt khi đang đăng: xem trên trang đã có video chưa.";
            target.Attempts = 0;
        }

        return new PostQueue(file, data);
    }

    /// <summary>Reads under the lock; do not keep references for later writes, use <see cref="Update"/>.</summary>
    public T Read<T>(Func<QueueData, T> read)
    {
        lock (_gate)
        {
            return read(_data);
        }
    }

    public void Update(Action<QueueData> change)
    {
        lock (_gate)
        {
            change(_data);
            JsonFile.Save(_file, _data);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Queues the jobs. A video already waiting for or posted to the same page is left out for that page.
    /// Returns how many page posts were queued and how many left out.
    /// </summary>
    public (int Added, int Skipped) Add(IEnumerable<PostJob> jobs)
    {
        int added = 0, skipped = 0;
        Update(data =>
        {
            var taken = Taken(data);
            foreach (var job in jobs)
            {
                skipped += job.Targets.RemoveAll(t => !taken.Add((job.VideoPath.ToLowerInvariant(), t.Key)));
                if (job.Targets.Count > 0)
                {
                    added += job.Targets.Count;
                    data.Jobs.Add(job);
                }
            }
        });
        return (added, skipped);
    }

    /// <summary>(video in lower case, page) pairs that are waiting or already posted.</summary>
    public HashSet<(string Video, string Key)> Taken() => Read(Taken);

    private static HashSet<(string, string)> Taken(QueueData data) => data.Jobs.SelectMany(j => j.Targets
        .Where(t => t.State is not (TargetState.Failed or TargetState.Missed))
        .Select(t => (j.VideoPath.ToLowerInvariant(), t.Key))).ToHashSet();

    /// <summary>Something will still happen by itself: a fanpage post or a first comment.</summary>
    public bool HasWork => Read(d => d.Jobs.SelectMany(j => j.Targets).Any(t =>
        t.Kind == ChannelKind.Fanpage && (t.State is TargetState.Waiting or TargetState.Posting || t.Comment == CommentState.Pending)));

    /// <summary>Posts whose time passed long ago while the app was off are not sent out in a burst.</summary>
    public int MarkMissed(DateTime now, TimeSpan lateLimit)
    {
        var late = Read(d => d.Jobs.Where(j => now - j.DueAt > lateLimit).SelectMany(j => j.Targets)
            .Where(t => t is { Kind: ChannelKind.Fanpage, State: TargetState.Waiting, Held: false, Attempts: 0 }).ToList());
        if (late.Count > 0)
        {
            Update(_ => late.ForEach(t =>
            {
                t.State = TargetState.Missed;
                t.Error = "Quá giờ đăng vì app không chạy lúc đó.";
            }));
        }

        return late.Count;
    }

    /// <summary>By hand: posts the target again (or for the first time) at <paramref name="at"/>.</summary>
    public void Requeue(PostJob job, PostTarget target, DateTime at) => Update(d =>
    {
        if (target.State is TargetState.Posting or TargetState.Posted)
        {
            return;
        }

        // Other pages of the same video keep their own state and time.
        if (job.Targets.Count > 1)
        {
            job.Targets.Remove(target);
            job = new PostJob
            {
                VideoPath = job.VideoPath, Title = job.Title, Caption = job.Caption,
                ProductLink = job.ProductLink, CommentText = job.CommentText, Targets = [target]
            };
            d.Jobs.Add(job);
        }

        job.DueAt = at;
        target.State = TargetState.Waiting;
        target.VideoId = target.PostId = target.Error = target.CommentError = target.CommentId = null;
        target.Attempts = target.CommentAttempts = 0;
        target.NextTryAt = null;
        target.Held = false;
        target.Comment = CommentState.None;
    });

    /// <summary>Takes targets off the list. One that is being posted right now stays.</summary>
    public void Remove(IReadOnlyCollection<PostTarget> targets) => Update(d =>
    {
        foreach (var job in d.Jobs)
        {
            job.Targets.RemoveAll(t => t.State != TargetState.Posting && targets.Contains(t));
        }

        d.Jobs.RemoveAll(j => j.Targets.Count == 0);
    });
}
