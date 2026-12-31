using System.Net;
using TodoX.ReupVideo.Storage;

namespace TodoX.AutoPost.Tests;

/// <summary>The real client against scripted Facebook answers (no network).</summary>
public sealed class FanpageApiTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly List<(string Method, string Url, string Body, string? Auth)> _calls = [];

    public void Dispose() => _dir.Dispose();

    private FanpageApi Api(Func<string, string, HttpResponseMessage> answer) => new(new HttpClient(new Script(async request =>
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        var url = request.RequestUri!.ToString();
        _calls.Add((request.Method.Method, url, body, request.Headers.GetValues("Authorization").Single()));
        return answer(url, body);
    })));

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(json) };

    private Task<PublishResult> Publish(FanpageApi api, FacebookPostKind kind, List<string>? ids = null) =>
        api.PublishAsync("p1", "TOKEN", kind, _dir.File("Áo thun.mp4"), "nội dung", id => ids?.Add(id), CancellationToken.None);

    [Fact]
    public async Task ReelIsStartedUploadedAndPublished()
    {
        var ids = new List<string>();
        var api = Api((url, body) => body.Contains("start") ? Json("""{"video_id":"v9","upload_url":"https://evil.example/up"}""") : Json("""{"success":true}"""));
        var result = await Publish(api, FacebookPostKind.Reels, ids);

        Assert.Equal((PublishOutcome.Published, "v9"), (result.Outcome, result.VideoId));
        Assert.Equal(["v9"], ids);
        Assert.Equal(3, _calls.Count);
        Assert.StartsWith("https://rupload.facebook.com/", _calls[1].Url);
        Assert.Contains("video_state=PUBLISHED", _calls[2].Body);
        Assert.All(_calls, c => Assert.DoesNotContain("TOKEN", c.Url + c.Body));
    }

    [Fact]
    public async Task NoAnswerOnTheLastStepIsUnknownButARefusalIsFailed()
    {
        var api = Api((_, body) => body.Contains("start") ? Json("""{"video_id":"v9"}""")
            : body.Contains("finish") ? throw new HttpRequestException(HttpRequestError.ResponseEnded) : Json("""{"success":true}"""));
        var lost = await Publish(api, FacebookPostKind.Reels);
        Assert.Equal((PublishOutcome.Unknown, "v9"), (lost.Outcome, lost.VideoId));

        var gateway = await Publish(Api((_, _) => new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { Content = new StringContent("<html>") }), FacebookPostKind.Video);
        Assert.Equal(PublishOutcome.Unknown, gateway.Outcome);

        var refused = await Publish(Api((_, _) => Json("""{"error":{"code":368,"message":"blocked"}}""", HttpStatusCode.BadRequest)), FacebookPostKind.Video);
        Assert.Equal(PublishOutcome.Failed, refused.Outcome);
        Assert.True(refused.Error!.IsSpamBlock);

        var offline = await Publish(Api((_, _) => throw new HttpRequestException(HttpRequestError.NameResolutionError)), FacebookPostKind.Video);
        Assert.Equal(PublishOutcome.Failed, offline.Outcome);
        Assert.True(offline.Error!.Transient);
    }

    [Fact]
    public async Task StatusReadsThePhasesAndCopesWithoutPostId()
    {
        var api = Api((url, _) => url.Contains("post_id")
            ? Json("""{"error":{"code":100,"message":"nonexisting field"}}""", HttpStatusCode.BadRequest)
            : Json("""{"status":{"video_status":"processing","processing_phase":{"status":"in_progress"},"publishing_phase":{"status":"not_started"}}}"""));
        Assert.Equal(new VideoStatus(false, false, false, null, null), await api.GetStatusAsync("v", "TOKEN", CancellationToken.None));

        var bad = Api((_, _) => Json("""{"status":{"video_status":"error","processing_phase":{"status":"error","error":{"message":"too small"}}},"post_id":"7"}"""));
        Assert.Equal(new VideoStatus(false, false, true, "7", "too small"), await bad.GetStatusAsync("v", "TOKEN", CancellationToken.None));
    }

    [Fact]
    public async Task CommentAndPermissions()
    {
        var api = Api((url, _) => url.Contains("debug_token") ? Json("""{"data":{"scopes":["pages_manage_posts","pages_read_engagement"]}}""") : Json("""{"id":"c5"}"""));
        Assert.Equal("c5", await api.CommentAsync("p1_9", "link", "TOKEN", CancellationToken.None));
        Assert.EndsWith("/p1_9/comments", _calls[0].Url);
        Assert.Equal(["pages_manage_engagement"], await api.MissingPermissionsAsync("TOKEN", CancellationToken.None));
    }

    private sealed class Script(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer(request);
    }
}
