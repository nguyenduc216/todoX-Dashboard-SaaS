using TodoX.ReupVideo.Storage;

namespace TodoX.AutoPost.Tests;

public sealed class RunnerTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeApi _api = new();
    private readonly AutoPostSettings _settings = new()
    {
        Facebook = { FacebookPages = [new FacebookPage { PageId = "p1", Name = "Trang 1", ProtectedToken = "t" }, new FacebookPage { PageId = "p2", Name = "Trang 2", ProtectedToken = "t" }] }
    };
    private DateTime _now = new(2026, 12, 30, 9, 0, 0);
    private PostQueue _queue;
    private PostRunner _runner;

    public RunnerTests()
    {
        _queue = PostQueue.Load(QueueFile);
        _runner = NewRunner();
    }

    private string QueueFile => Path.Combine(_dir.Path, "queue.json");

    private PostRunner NewRunner() => new(_queue, _settings, _api, new Progress<string>(), p => p.ProtectedToken, () => _now);

    public void Dispose() => _dir.Dispose();

    private PostJob Add(string video, string comment = "mua: https://x.vn/1", DateTime? due = null, params string[] pages)
    {
        var job = new PostJob
        {
            VideoPath = _dir.File(video + ".mp4", PlanningTests.Mp4(30, 1080, 1920)), Title = video, Caption = video, CommentText = comment,
            ProductLink = "https://x.vn/1", DueAt = due ?? _now,
            Targets = (pages.Length > 0 ? pages : ["p1"]).Select(p => new PostTarget { Key = p, Name = p }).ToList()
        };
        _queue.Add([job]);
        return job;
    }

    private async Task Tick(int minutesLater = 0)
    {
        _now = _now.AddMinutes(minutesLater);
        await _runner.TickAsync(CancellationToken.None);
    }

    [Fact]
    public async Task PostsWhenDueThenCommentsOnceTheVideoIsLive()
    {
        var job = Add("a", due: _now.AddMinutes(10));
        await Tick();
        Assert.Empty(_api.Posts);

        await Tick(10);
        Assert.Equal(("p1", FacebookPostKind.Reels), Assert.Single(_api.Posts));
        var t = job.Targets[0];
        Assert.Equal((TargetState.Posted, CommentState.Pending), (t.State, t.Comment));

        _api.Status = new VideoStatus(false, false, false, null, null);
        await Tick(1);
        Assert.Empty(_api.Comments);

        _api.Status = new VideoStatus(true, true, false, "99", null);
        await Tick(1);
        Assert.Equal(("p1_99", "mua: https://x.vn/1"), Assert.Single(_api.Comments));
        Assert.Equal(CommentState.Done, t.Comment);

        await Tick(60);
        Assert.Single(_api.Posts);
        Assert.Single(_api.Comments);
    }

    [Fact]
    public async Task UnclearResultIsCheckedAndNeverPostedAgain()
    {
        var job = Add("a");
        _api.Next = new PublishResult(PublishOutcome.Unknown, "v1", Error: new FacebookError(0, "mất mạng", true));
        _api.Status = new VideoStatus(false, false, false, null, null);
        await Tick();
        for (var i = 0; i < 30; i++) await Tick(1);
        Assert.Equal(TargetState.NeedsCheck, job.Targets[0].State);
        Assert.Single(_api.Posts);

        // Restart: still not posted again, and Facebook now has an answer.
        _queue.Update(_ => job.Targets[0].State = TargetState.Posting);
        _queue = PostQueue.Load(QueueFile);
        _runner = NewRunner();
        var loaded = _queue.Read(d => d.Jobs.Single().Targets.Single());
        Assert.Equal(TargetState.NeedsCheck, loaded.State);
        _api.Status = new VideoStatus(true, true, false, "5", null);
        await Tick(1);
        Assert.Equal(TargetState.Posted, loaded.State);
        Assert.Single(_api.Posts);
    }

    [Fact]
    public async Task TemporaryErrorsAreRetriedAndRealOnesAreNot()
    {
        var job = Add("a");
        _api.Next = new PublishResult(PublishOutcome.Failed, null, Error: new FacebookError(0, "không có mạng", true));
        await Tick();
        Assert.Equal(TargetState.Waiting, job.Targets[0].State);
        await Tick(1);
        Assert.Single(_api.Posts);
        await Tick(5);
        await Tick(15);
        Assert.Equal(3, _api.Posts.Count);
        Assert.Equal(TargetState.Failed, job.Targets[0].State);

        var other = Add("b", pages: "p2");
        _api.Next = new PublishResult(PublishOutcome.Failed, null, Error: new FacebookError(200, "thiếu quyền"));
        await Tick();
        Assert.Equal(TargetState.Failed, other.Targets[0].State);
        Assert.Contains("pages_manage_engagement", other.Targets[0].Error);
    }

    [Fact]
    public async Task SpamBlockRestsThePageOnly()
    {
        var blocked = Add("a");
        _api.Next = new PublishResult(PublishOutcome.Failed, null, Error: new FacebookError(368, "chặn"));
        await Tick();
        _api.Next = null;
        var other = Add("b", pages: "p2");
        await Tick(1);
        Assert.Equal(TargetState.Posted, other.Targets[0].State);
        Assert.Equal(TargetState.Waiting, blocked.Targets[0].State);

        await Tick(13 * 60);
        Assert.Equal(0, _queue.MarkMissed(_now, TimeSpan.FromHours(12)));
        await Tick();
        Assert.Equal(TargetState.Posted, blocked.Targets[0].State);
    }

    [Fact]
    public async Task ExpiredTokenKeepsPostsWaitingForANewOne()
    {
        var a = Add("a");
        var b = Add("b");
        _api.Next = new PublishResult(PublishOutcome.Failed, null, Error: new FacebookError(190, "hết hạn"));
        await Tick();
        await Tick(10);
        Assert.Single(_api.Posts);
        Assert.All(new[] { a, b }, j => Assert.Equal(TargetState.Waiting, j.Targets[0].State));

        _settings.Facebook.FacebookPages[0].TokenExpired = false;
        _api.Next = null;
        await Tick(1);
        await Tick(10);
        Assert.All(new[] { a, b }, j => Assert.Equal(TargetState.Posted, j.Targets[0].State));
    }

    [Fact]
    public async Task PageGapAndDailyLimitAreKept()
    {
        _settings.MaxPostsPerPagePerDay = 2;
        foreach (var n in new[] { "a", "b", "c" }) Add(n);
        await Tick();
        await Tick(1);
        Assert.Single(_api.Posts);
        await Tick(5);
        Assert.Equal(2, _api.Posts.Count);
        await Tick(60);
        Assert.Equal(2, _api.Posts.Count);
        await Tick(24 * 60);
        Assert.Equal(3, _api.Posts.Count);
    }

    [Fact]
    public async Task LostCommentAnswerDoesNotLeaveTwoComments()
    {
        var job = Add("a");
        await Tick();
        _api.CommentError = new HttpRequestException("rớt mạng");
        await Tick(1);
        Assert.Equal(CommentState.Pending, job.Targets[0].Comment);
        _api.CommentError = null;
        _api.CommentExists = true;
        await Tick(5);
        Assert.Equal(CommentState.Done, job.Targets[0].Comment);
        Assert.Empty(_api.Comments);
        Assert.Single(_api.Posts);
    }

    [Fact]
    public async Task MissingCommentPermissionIsShownAndCanBeRetried()
    {
        var job = Add("a");
        await Tick();
        _api.CommentError = new FacebookApiException(new FacebookError(200, "no permission"));
        await Tick(1);
        Assert.Equal((TargetState.Posted, CommentState.Failed), (job.Targets[0].State, job.Targets[0].Comment));
        Assert.Contains("pages_manage_engagement", job.Targets[0].CommentError);

        _api.CommentError = null;
        _runner.RetryComment(job.Targets[0]);
        await Tick();
        Assert.Single(_api.Comments);
        Assert.Single(_api.Posts);
    }

    [Fact]
    public async Task ManualChannelsOnlyRemind()
    {
        var job = Add("a");
        job.Targets[0].Kind = ChannelKind.Shopee;
        var told = 0;
        _runner.ManualDue += (_, _) => told++;
        await Tick();
        await Tick(1);
        Assert.Equal(1, told);
        Assert.Empty(_api.Posts);
        _runner.ConfirmPosted(job, job.Targets[0]);
        await Tick(5);
        Assert.Equal((TargetState.Posted, CommentState.None), (job.Targets[0].State, job.Targets[0].Comment));
    }

    [Fact]
    public async Task PausedQueueAndLongMissedPostsStayPut()
    {
        _settings.Paused = true;
        var job = Add("a");
        await Tick();
        Assert.Empty(_api.Posts);
        Assert.Equal(1, _queue.MarkMissed(_now.AddHours(13), TimeSpan.FromHours(12)));
        _settings.Paused = false;
        await Tick(13 * 60);
        Assert.Empty(_api.Posts);
        _queue.Requeue(job, job.Targets[0], _now);
        await Tick();
        Assert.Single(_api.Posts);
    }

    [Fact]
    public void SameVideoIsNotQueuedTwiceForAPage()
    {
        var first = Add("a");
        PostJob Copy() => new() { VideoPath = first.VideoPath, DueAt = _now, Targets = [new PostTarget { Key = "p1" }, new PostTarget { Key = "p2" }] };
        Assert.Equal((1, 1), _queue.Add([Copy()]));
        Assert.Equal((0, 2), _queue.Add([Copy()]));
        Assert.Equal(2, PostQueue.Load(QueueFile).Read(d => d.Jobs.Count));
    }

    private sealed class FakeApi : IFanpageApi
    {
        public List<(string, FacebookPostKind)> Posts { get; } = [];
        public List<(string, string)> Comments { get; } = [];
        public PublishResult? Next { get; set; }
        public VideoStatus Status { get; set; } = new(true, true, false, "1", null);
        public Exception? CommentError { get; set; }
        public bool CommentExists { get; set; }

        public Task<PublishResult> PublishAsync(string pageId, string token, FacebookPostKind kind, string file, string caption, Action<string> onVideoId, CancellationToken ct)
        {
            Posts.Add((pageId, kind));
            onVideoId("v1");
            return Task.FromResult(Next ?? new PublishResult(PublishOutcome.Published, "v1"));
        }

        public Task<VideoStatus> GetStatusAsync(string videoId, string token, CancellationToken ct) => Task.FromResult(Status);

        public Task<string?> CommentAsync(string objectId, string message, string token, CancellationToken ct)
        {
            if (CommentError is not null) throw CommentError;
            Comments.Add((objectId, message));
            return Task.FromResult<string?>("c1");
        }

        public Task<bool> HasCommentAsync(string objectId, string contains, string token, CancellationToken ct) => Task.FromResult(CommentExists);
    }
}
