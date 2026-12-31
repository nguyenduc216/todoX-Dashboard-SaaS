using System.Net.Http.Headers;
using System.Text.Json;
using TodoX.ReupVideo.Facebook;
using TodoX.ReupVideo.Storage;

namespace TodoX.AutoPost;

public enum PublishOutcome
{
    Published,
    /// <summary>Facebook refused, or nothing reached it: the video is certainly not on the page.</summary>
    Failed,
    /// <summary>No answer after the last step: it may be on the page.</summary>
    Unknown
}

public sealed record PublishResult(PublishOutcome Outcome, string? VideoId, string? PostId = null, FacebookError? Error = null);

/// <summary><see cref="Code"/> 0 = no Facebook error code (network, unreadable answer).</summary>
public sealed record FacebookError(int Code, string Message, bool Transient = false)
{
    public bool IsToken => Code == 190;
    public bool IsPermission => Code is 10 or (>= 200 and < 300);
    public bool IsSpamBlock => Code == 368;
    public bool IsRateLimit => Code is 4 or 17 or 32 or 613;
}

/// <summary><see cref="Published"/>: the publish step is done. <see cref="Ready"/>: viewers can open it.</summary>
public sealed record VideoStatus(bool Published, bool Ready, bool Failed, string? PostId, string? Error);

public sealed class FacebookApiException(FacebookError error) : Exception(error.Message)
{
    public FacebookError Error { get; } = error;
}

public interface IFanpageApi
{
    /// <summary><paramref name="onVideoId"/> runs before the video can appear, so the id survives a crash.</summary>
    Task<PublishResult> PublishAsync(string pageId, string token, FacebookPostKind kind, string file, string caption, Action<string> onVideoId, CancellationToken ct);
    Task<VideoStatus> GetStatusAsync(string videoId, string token, CancellationToken ct);
    Task<string?> CommentAsync(string objectId, string message, string token, CancellationToken ct);
    Task<bool> HasCommentAsync(string objectId, string contains, string token, CancellationToken ct);
}

/// <summary>
/// Posting and commenting as a page. Unlike ReupVideo's client it keeps the video id and tells "refused" from "no answer",
/// which is what stops a video from being posted twice and lets the first comment be added once the video is live.
/// </summary>
public sealed class FanpageApi(HttpClient http) : IFanpageApi
{
    private const string Graph = "https://graph.facebook.com/" + FacebookClient.GraphVersion;
    private const string GraphVideo = "https://graph-video.facebook.com/" + FacebookClient.GraphVersion;

    /// <summary>What a page token needs for posting and for the first comment.</summary>
    public static readonly string[] NeededPermissions = ["pages_manage_posts", "pages_read_engagement", "pages_manage_engagement"];

    public async Task<PublishResult> PublishAsync(string pageId, string token, FacebookPostKind kind, string file, string caption, Action<string> onVideoId, CancellationToken ct)
    {
        string? videoId = null;
        var lastStep = false;
        try
        {
            if (kind == FacebookPostKind.Video)
            {
                await using var video = File.OpenRead(file);
                using var form = new MultipartFormDataContent
                {
                    { new StringContent(caption), "description" },
                    { new StringContent("true"), "published" }
                };
                var part = new StreamContent(video);
                part.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
                // Fixed ASCII name: Vietnamese file names break the multipart header.
                form.Add(part, "source", "video" + Path.GetExtension(file));
                lastStep = true;
                var posted = await SendAsync(HttpMethod.Post, $"{GraphVideo}/{pageId}/videos", token, form, ct);
                videoId = Str(posted, "id");
                if (videoId is null)
                {
                    return new PublishResult(PublishOutcome.Unknown, null, Error: new FacebookError(0, "Facebook không trả mã video"));
                }

                onVideoId(videoId);
                return new PublishResult(PublishOutcome.Published, videoId, Str(posted, "post_id"));
            }

            var start = await SendAsync(HttpMethod.Post, $"{Graph}/{pageId}/video_reels", token, Form(("upload_phase", "start")), ct);
            videoId = Str(start, "video_id") ?? throw new FacebookApiException(new FacebookError(0, "Facebook không trả mã video cho Reels", true));
            onVideoId(videoId);
            await using (var stream = File.OpenRead(file))
            {
                using var upload = new HttpRequestMessage(HttpMethod.Post, UploadUrl(Str(start, "upload_url"), videoId)) { Content = new StreamContent(stream) };
                upload.Headers.TryAddWithoutValidation("Authorization", "OAuth " + token);
                upload.Headers.TryAddWithoutValidation("offset", "0");
                upload.Headers.TryAddWithoutValidation("file_size", stream.Length.ToString());
                upload.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                using var answer = await http.SendAsync(upload, ct);
                await ReadAsync(answer, ct);
            }

            lastStep = true;
            var finish = await SendAsync(HttpMethod.Post, $"{Graph}/{pageId}/video_reels", token,
                Form(("upload_phase", "finish"), ("video_id", videoId), ("video_state", "PUBLISHED"), ("description", caption)), ct);
            return finish.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False
                ? new PublishResult(PublishOutcome.Failed, videoId, Error: new FacebookError(0, "Facebook từ chối đăng Reels"))
                : new PublishResult(PublishOutcome.Published, videoId, Str(finish, "post_id"));
        }
        catch (FacebookApiException ex)
        {
            // Codes 1 and 2 ("unknown", "service") and unreadable answers on the last step say nothing about the result.
            var unsure = lastStep && ex.Error.Code is 0 or 1 or 2;
            return new PublishResult(lastStep && unsure ? PublishOutcome.Unknown : PublishOutcome.Failed, videoId, Error: ex.Error);
        }
        catch (HttpRequestException ex)
        {
            var neverSent = ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError;
            return new PublishResult(lastStep && !neverSent ? PublishOutcome.Unknown : PublishOutcome.Failed, videoId, Error: new FacebookError(0, "Mất kết nối tới Facebook: " + ex.Message, true));
        }
        catch (OperationCanceledException)
        {
            var text = ct.IsCancellationRequested ? "Đã dừng khi đang đăng" : "Facebook không trả lời (quá thời gian)";
            return new PublishResult(lastStep ? PublishOutcome.Unknown : PublishOutcome.Failed, videoId, Error: new FacebookError(0, text, true));
        }
        catch (IOException ex)
        {
            return new PublishResult(lastStep ? PublishOutcome.Unknown : PublishOutcome.Failed, videoId, Error: new FacebookError(0, ex.Message, true));
        }
    }

    public async Task<VideoStatus> GetStatusAsync(string videoId, string token, CancellationToken ct)
    {
        JsonElement json;
        try
        {
            json = await SendAsync(HttpMethod.Get, $"{Graph}/{videoId}?fields=status,post_id", token, null, ct);
        }
        catch (FacebookApiException ex) when (ex.Error.Code == 100)
        {
            // "post_id" is not on every kind of video
            json = await SendAsync(HttpMethod.Get, $"{Graph}/{videoId}?fields=status", token, null, ct);
        }

        var status = Obj(json, "status");
        var overall = Str(status, "video_status");
        var publishing = Obj(status, "publishing_phase");
        var published = Str(publishing, "status") == "complete" || Str(publishing, "publish_status") == "published";
        string? error = null;
        foreach (var phase in new[] { "uploading_phase", "processing_phase", "publishing_phase" })
        {
            var p = Obj(status, phase);
            if (Str(p, "status") == "error")
            {
                error = Str(Obj(p, "error"), "message") ?? "Facebook xử lý video bị lỗi";
            }
        }

        return new VideoStatus(published, published || overall == "ready", error is not null || overall is "error" or "expired", Str(json, "post_id"), error);
    }

    public async Task<string?> CommentAsync(string objectId, string message, string token, CancellationToken ct) =>
        Str(await SendAsync(HttpMethod.Post, $"{Graph}/{objectId}/comments", token, Form(("message", message)), ct), "id");

    public async Task<bool> HasCommentAsync(string objectId, string contains, string token, CancellationToken ct)
    {
        var json = await SendAsync(HttpMethod.Get, $"{Graph}/{objectId}/comments?fields=message&limit=100", token, null, ct);
        return json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            && data.EnumerateArray().Any(c => Str(c, "message")?.Contains(contains, StringComparison.Ordinal) == true);
    }

    /// <summary>Permissions the token lacks; null when Facebook does not say.</summary>
    public async Task<List<string>?> MissingPermissionsAsync(string token, CancellationToken ct)
    {
        var json = await SendAsync(HttpMethod.Post, $"{Graph}/debug_token", token, Form(("method", "GET"), ("input_token", token)), ct);
        var data = Obj(json, "data");
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("scopes", out var scopes) || scopes.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var have = scopes.EnumerateArray().Select(s => s.GetString()).ToHashSet();
        return NeededPermissions.Where(p => !have.Contains(p)).ToList();
    }

    /// <summary>The page token is only ever sent to Facebook, whatever address the answer names.</summary>
    internal static string UploadUrl(string? given, string videoId) =>
        Uri.TryCreate(given, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host.EndsWith(".facebook.com", StringComparison.OrdinalIgnoreCase)
            ? given!
            : $"https://rupload.facebook.com/video-upload/{FacebookClient.GraphVersion}/{videoId}";

    private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
        new(fields.Select(f => KeyValuePair.Create(f.Key, f.Value)));

    private async Task<JsonElement> SendAsync(HttpMethod method, string url, string token, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        return await ReadAsync(response, ct);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        JsonElement json;
        try
        {
            using var document = JsonDocument.Parse(body);
            json = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new FacebookApiException(new FacebookError(0, $"Facebook trả về HTTP {(int)response.StatusCode}", true));
        }

        if (Obj(json, "error") is { ValueKind: JsonValueKind.Object } error)
        {
            var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
            var transient = code is 1 or 2 || (error.TryGetProperty("is_transient", out var t) && t.ValueKind == JsonValueKind.True);
            var message = Str(error, "error_user_msg") ?? Str(error, "message") ?? "Lỗi Facebook";
            throw new FacebookApiException(new FacebookError(code, code > 0 ? $"{message} (mã {code})" : message, transient));
        }

        return response.IsSuccessStatusCode
            ? json
            : throw new FacebookApiException(new FacebookError(0, $"Facebook trả về HTTP {(int)response.StatusCode}", (int)response.StatusCode >= 500));
    }

    private static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
