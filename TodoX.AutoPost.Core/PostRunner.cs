using TodoX.ReupVideo.Storage;

namespace TodoX.AutoPost;

/// <summary>
/// Called every few seconds. Each call: tells about manual posts that are due, settles unclear posts, adds first
/// comments to videos that are live, then posts at most one video.
/// </summary>
public sealed class PostRunner(PostQueue queue, AutoPostSettings settings, IFanpageApi api, IProgress<string> log, Func<FacebookPage, string>? tokenOf = null, Func<DateTime>? clock = null)
{
    public const int MaxAttempts = 3;
    private const int MaxCommentAttempts = 5;
    private const int MaxChecks = 10;
    /// <summary>Facebook may need a while to process a long video before it takes comments.</summary>
    private static readonly TimeSpan ProcessingLimit = TimeSpan.FromHours(2);

    private readonly Func<FacebookPage, string> _tokenOf = tokenOf ?? (p => SecretProtector.Unprotect(p.ProtectedToken));
    private readonly Func<DateTime> _now = clock ?? (() => DateTime.Now);
    private int _running;

    public bool IsRunning => _running != 0;

    /// <summary>A Shopee / profile post is due: the user has to post it.</summary>
    public event Action<PostJob, PostTarget>? ManualDue;

    public async Task TickAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            return;
        }

        try
        {
            AnnounceManual();
            await SettleUnclearAsync(ct);
            await CommentAsync(ct);
            if (!settings.Paused)
            {
                await PostNextAsync(ct);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private List<(PostJob Job, PostTarget Target)> Find(Func<PostJob, PostTarget, bool> filter) =>
        queue.Read(d => d.Jobs.SelectMany(j => j.Targets.Where(t => filter(j, t)).Select(t => (j, t))).OrderBy(x => x.j.DueAt).ToList());

    private void AnnounceManual()
    {
        var now = _now();
        foreach (var (job, target) in Find((j, t) => t.Kind != ChannelKind.Fanpage && t.State == TargetState.Waiting && j.DueAt <= now))
        {
            queue.Update(_ => target.State = TargetState.ReadyManual);
            log.Report($"Đến giờ đăng tay: {job.Title} → {target.Name}.");
            ManualDue?.Invoke(job, target);
        }
    }

    private async Task PostNextAsync(CancellationToken ct)
    {
        var now = _now();
        foreach (var (job, target) in Find((j, t) => t.Kind == ChannelKind.Fanpage && t.State == TargetState.Waiting && j.DueAt <= now && (t.NextTryAt ?? now) <= now))
        {
            if ((TokenExpired(target) ? ExpiredText : HoldReason(target.Key, now)) is { } reason)
            {
                if (!target.Held || target.Error != reason)
                {
                    queue.Update(_ => (target.Held, target.Error) = (true, reason));
                }

                continue;
            }

            if (Page(target, out var page, out var token) is { } problem)
            {
                Fail(job, target, problem);
                continue;
            }

            if (!File.Exists(job.VideoPath))
            {
                Fail(job, target, "Không còn file video: " + job.VideoPath);
                continue;
            }

            await PostAsync(job, target, page!, token, ct);
            return;
        }
    }

    /// <summary>Why nothing may be posted to the page right now; null = free.</summary>
    private string? HoldReason(string pageId, DateTime now) => queue.Read(d =>
    {
        if (d.PagePauses.TryGetValue(pageId, out var until) && until > now)
        {
            return $"Facebook đang hạn chế trang, chờ tới {until:HH:mm dd/MM}";
        }

        var posts = d.Jobs.SelectMany(j => j.Targets)
            .Where(t => t.Kind == ChannelKind.Fanpage && t.Key == pageId && t.PostedAt is not null).Select(t => t.PostedAt!.Value).ToList();
        if (posts.Count(p => now - p < TimeSpan.FromHours(24)) >= settings.MaxPostsPerPagePerDay)
        {
            return $"Trang đã đủ {settings.MaxPostsPerPagePerDay} bài trong 24 giờ, chờ tới lượt";
        }

        return posts.Any(p => now - p < TimeSpan.FromMinutes(settings.MinutesBetweenPosts)) ? "Chờ khoảng nghỉ giữa hai bài" : null;
    });

    private async Task PostAsync(PostJob job, PostTarget target, FacebookPage page, string token, CancellationToken ct)
    {
        var kind = page.PostKind == FacebookPostKind.Reels && Mp4Info.Read(job.VideoPath)?.FitsReels == true ? FacebookPostKind.Reels : FacebookPostKind.Video;
        queue.Update(_ =>
        {
            target.State = TargetState.Posting;
            target.Attempts++;
            target.Error = null;
            target.VideoId = null;
        });
        log.Report($"Đang đăng {job.Title} → {page.Name} ({(kind == FacebookPostKind.Reels ? "Reels" : "video thường")})...");
        var result = await api.PublishAsync(page.PageId, token, kind, job.VideoPath, job.Caption, id => queue.Update(_ => target.VideoId = id), ct);
        var now = _now();
        switch (result.Outcome)
        {
            case PublishOutcome.Published:
                MarkPosted(job, target, now, result.VideoId, result.PostId);
                break;
            case PublishOutcome.Unknown:
                queue.Update(_ =>
                {
                    target.State = TargetState.NeedsCheck;
                    target.Attempts = 0;
                    target.NextTryAt = now.AddMinutes(1);
                    target.Error = result.Error?.Message + ". Chưa rõ video đã lên trang hay chưa.";
                });
                log.Report($"Chưa rõ kết quả: {job.Title} → {page.Name}. {result.Error?.Message}");
                break;
            default:
                HandleFailure(job, target, page, result.Error!, now, ct);
                break;
        }
    }

    private void MarkPosted(PostJob job, PostTarget target, DateTime now, string? videoId, string? postId)
    {
        queue.Update(_ =>
        {
            target.State = TargetState.Posted;
            target.PostedAt = now;
            target.VideoId = videoId ?? target.VideoId;
            target.PostId = postId ?? target.PostId;
            target.Error = null;
            target.Held = false;
            target.Comment = job.CommentText.Length > 0 ? CommentState.Pending : CommentState.None;
            target.CommentAttempts = 0;
            target.NextTryAt = now.AddSeconds(30);
        });
        log.Report($"Đã đăng {job.Title} → {target.Name}.");
    }

    private void HandleFailure(PostJob job, PostTarget target, FacebookPage page, FacebookError error, DateTime now, CancellationToken ct)
    {
        if (error.IsSpamBlock || error.IsRateLimit)
        {
            // The video is fine; the whole page has to rest.
            var until = now.AddHours(error.IsSpamBlock ? 12 : 1);
            queue.Update(d =>
            {
                d.PagePauses[page.PageId] = until;
                target.State = TargetState.Waiting;
                target.Attempts--;
                target.Held = true;
                target.Error = error.Message;
            });
            log.Report($"Facebook hạn chế trang {page.Name}: tạm dừng tới {until:HH:mm dd/MM}. {error.Message}");
            return;
        }

        if (error.IsToken)
        {
            // Every post of the page waits for a new token instead of failing one by one.
            page.TokenExpired = true;
            queue.Update(_ =>
            {
                target.State = TargetState.Waiting;
                target.Attempts--;
                target.Held = true;
                target.Error = ExpiredText;
            });
            log.Report($"Token của {page.Name} hết hạn: các bài của trang này chờ token mới. {error.Message}");
            return;
        }

        if (ct.IsCancellationRequested || (error.Transient && target.Attempts < MaxAttempts))
        {
            queue.Update(_ =>
            {
                target.State = TargetState.Waiting;
                target.NextTryAt = now.AddMinutes(5 * target.Attempts);
                target.Error = error.Message;
            });
            log.Report($"Đăng lỗi, sẽ thử lại: {job.Title} → {page.Name}. {error.Message}");
            return;
        }

        Fail(job, target, Explain(error));
    }

    private void Fail(PostJob job, PostTarget target, string error)
    {
        queue.Update(_ => (target.State, target.Error) = (TargetState.Failed, error));
        log.Report($"Đăng lỗi: {job.Title} → {target.Name}. {error}");
    }

    private static string Explain(FacebookError error) => error.Message + (
        error.IsPermission ? ". Token thiếu quyền: cần " + string.Join(", ", FanpageApi.NeededPermissions) + "."
        : "");

    /// <summary>Asks Facebook about posts whose result is unclear. Only a clear answer changes them.</summary>
    private async Task SettleUnclearAsync(CancellationToken ct)
    {
        var now = _now();
        foreach (var (job, target) in Find((_, t) => t.State == TargetState.NeedsCheck && t.VideoId is not null && t.Attempts < MaxChecks && (t.NextTryAt ?? now) <= now))
        {
            if (Page(target, out _, out var token) is not null)
            {
                continue;
            }

            try
            {
                var status = await api.GetStatusAsync(target.VideoId!, token, ct);
                if (status.Published)
                {
                    MarkPosted(job, target, now, target.VideoId, status.PostId);
                    continue;
                }

                if (status.Failed)
                {
                    Fail(job, target, status.Error ?? "Facebook không nhận được video");
                    continue;
                }
            }
            catch (Exception ex) when (ex is FacebookApiException or HttpRequestException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }
            }

            queue.Update(_ =>
            {
                target.Attempts++;
                target.NextTryAt = now.AddMinutes(1);
            });
        }
    }

    private async Task CommentAsync(CancellationToken ct)
    {
        var now = _now();
        foreach (var (job, target) in Find((_, t) => t.State == TargetState.Posted && t.Comment == CommentState.Pending && (t.NextTryAt ?? now) <= now))
        {
            if (TokenExpired(target))
            {
                if (target.CommentError != ExpiredText)
                {
                    queue.Update(_ => target.CommentError = ExpiredText);
                }

                continue;
            }

            if (Page(target, out var page, out var token) is { } problem)
            {
                CommentFailed(job, target, problem);
                continue;
            }

            try
            {
                var status = await api.GetStatusAsync(target.VideoId!, token, ct);
                if (status.Failed)
                {
                    queue.Update(_ => target.Comment = CommentState.None);
                    Fail(job, target, status.Error ?? "Facebook xử lý video bị lỗi");
                    continue;
                }

                if (!status.Ready && now - target.PostedAt < ProcessingLimit)
                {
                    queue.Update(_ => target.NextTryAt = now.AddMinutes(1));
                    continue;
                }

                var postId = status.PostId ?? target.PostId;
                var objectId = postId is null ? target.VideoId! : postId.Contains('_') ? postId : $"{target.Key}_{postId}";
                // A comment whose answer got lost is already there: do not add a second one.
                var id = target.CommentAttempts > 0 && await api.HasCommentAsync(objectId, job.ProductLink ?? job.CommentText, token, ct)
                    ? target.CommentId
                    : await api.CommentAsync(objectId, job.CommentText, token, ct);
                queue.Update(_ =>
                {
                    target.Comment = CommentState.Done;
                    target.CommentId = id;
                    target.CommentError = null;
                    target.PostId = postId;
                });
                log.Report($"Đã bình luận link sản phẩm: {job.Title} → {target.Name}.");
            }
            catch (Exception ex) when (ex is FacebookApiException or HttpRequestException or OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }

                var error = (ex as FacebookApiException)?.Error ?? new FacebookError(0, ex.Message, true);
                if (error.IsToken)
                {
                    page!.TokenExpired = true;
                    continue;
                }

                if (error.IsPermission || error.IsSpamBlock || target.CommentAttempts + 1 >= MaxCommentAttempts)
                {
                    CommentFailed(job, target, Explain(error));
                    continue;
                }

                queue.Update(_ =>
                {
                    target.CommentAttempts++;
                    target.NextTryAt = now.AddMinutes(2 * target.CommentAttempts);
                    target.CommentError = error.Message;
                });
            }
        }
    }

    private void CommentFailed(PostJob job, PostTarget target, string error)
    {
        queue.Update(_ =>
        {
            target.Comment = CommentState.Failed;
            target.CommentAttempts++;
            target.CommentError = error;
        });
        log.Report($"Bài đã lên nhưng chưa bình luận được link: {job.Title} → {target.Name}. {error}");
    }

    /// <summary>By hand: tries the first comment again. Never touches the post itself.</summary>
    public void RetryComment(PostTarget target) => queue.Update(_ =>
    {
        target.Comment = CommentState.Pending;
        // Stays above 0 so the page is searched for the comment first.
        target.CommentAttempts = 1;
        target.NextTryAt = null;
        target.CommentError = null;
    });

    /// <summary>By hand: the user looked and the video is on the page.</summary>
    public void ConfirmPosted(PostJob job, PostTarget target)
    {
        MarkPosted(job, target, _now(), target.VideoId, target.PostId);
        if (target.Kind != ChannelKind.Fanpage || target.VideoId is null)
        {
            // No id to comment on.
            queue.Update(_ =>
            {
                var byHand = target.Kind == ChannelKind.Fanpage && job.CommentText.Length > 0;
                target.Comment = byHand ? CommentState.Failed : CommentState.None;
                target.CommentError = byHand ? "Không biết mã bài viết: hãy tự bình luận link sản phẩm." : null;
            });
        }
    }

    private string? Page(PostTarget target, out FacebookPage? page, out string token)
    {
        token = "";
        page = settings.Facebook.FacebookPages.FirstOrDefault(p => p.PageId == target.Key);
        if (page is null)
        {
            return "Fanpage đã bị xoá khỏi app";
        }

        token = _tokenOf(page);
        return token.Length == 0 ? "Fanpage chưa có token" : null;
    }

    private const string ExpiredText = "Token fanpage hết hạn: cập nhật ở Cài đặt → Fanpage, bài sẽ tự chạy tiếp";

    private bool TokenExpired(PostTarget target) => settings.Facebook.FacebookPages.Any(p => p.PageId == target.Key && p.TokenExpired);
}
