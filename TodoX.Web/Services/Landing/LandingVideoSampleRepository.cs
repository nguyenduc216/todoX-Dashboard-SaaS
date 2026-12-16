using System.Text.RegularExpressions;
using Dapper;
using TodoX.Web.Data;
using TodoX.Web.Services;

namespace TodoX.Web.Services.Landing;

public sealed class LandingVideoSample
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string AspectRatio { get; set; } = LandingVideoSampleRepository.Portrait;
    public string? VideoUrl { get; set; }
    // Thumbnail matching AspectRatio; kept in sync from the two thumbnails below on save.
    public string? PosterUrl { get; set; }
    public string? ThumbnailPortraitUrl { get; set; }
    public string? ThumbnailLandscapeUrl { get; set; }
    // ~1.91:1 image for Facebook / Zalo / Messenger link previews.
    public string? ShareImageUrl { get; set; }
    // Null means a built-in group (see SampleGroup).
    public Guid? ServiceId { get; set; }
    public string? ServiceName { get; set; }
    // Built-in group for samples without a service: null = "Video truyền thông", "tvc" = "Video TVC doanh nghiệp".
    public string? SampleGroup { get; set; }
    public string GroupName => ServiceName ?? LandingVideoSampleRepository.BuiltInGroupName(SampleGroup);
    // False hides the sample from the landing page (/mau-video, homepage) without deleting it.
    public bool IsVisible { get; set; } = true;
    // True: the sample's own link (/mau-video/{slug}) opens the video full screen and tries to play it with sound.
    public bool AutoFullscreen { get; set; } = true;
    // Optional customer of a built-in group sample ("Video truyền thông" / TVC) and its row in "Video khách hàng".
    public Guid? CustomerId { get; set; }
    public string? CustomerName { get; set; }
    public Guid? CustomerVideoId { get; set; }
}

/// <summary>A video file a sample used (landing.video_sample_versions); the current one is the sample's VideoUrl.</summary>
public sealed class LandingVideoSampleVersion
{
    public Guid Id { get; set; }
    public Guid SampleId { get; set; }
    public string VideoUrl { get; set; } = "";
    public string? PosterUrl { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class LandingVideoSampleRepository(TodoXConnectionFactory db, AuthStateService auth)
{
    public const string MediaArea = "video-samples";
    public const string Portrait = "9:16";
    public const string Landscape = "16:9";
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const string OtherServiceChoice = "other";
    public const string OtherServiceName = "Video truyền thông";
    public const string TvcGroup = "tvc";
    public const string TvcServiceChoice = "group:tvc";
    public const string TvcGroupName = "Video TVC doanh nghiệp";
    public const string GroupScript = "database/manual/landing/20261109_landing_video_samples_group.sql";

    public static string BuiltInGroupName(string? group) => group == TvcGroup ? TvcGroupName : OtherServiceName;

    // Built-in groups offered after the services in the "Nhóm dịch vụ video" choice.
    public static IReadOnlyList<(string Choice, string Name)> BuiltInChoices { get; } =
        [(OtherServiceChoice, OtherServiceName), (TvcServiceChoice, TvcGroupName)];

    public static string ServiceChoiceOf(LandingVideoSample sample)
        => sample.ServiceId?.ToString() ?? (sample.SampleGroup == TvcGroup ? TvcServiceChoice : OtherServiceChoice);

    private static volatile bool _groupColumnReady;
    public const string VisibilityScript = "database/manual/landing/20261111_landing_video_samples_visible.sql";
    public const string SortOrderScript = "database/manual/landing/20261125_landing_video_samples_sort_order.sql";
    private static volatile bool _sortColumnReady;

    private static async Task<bool> SupportsSortOrderAsync(System.Data.IDbConnection connection, CancellationToken ct)
    {
        if (_sortColumnReady) return true;
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            select count(*) from information_schema.columns
            where table_schema = 'landing' and table_name = 'video_samples' and column_name = 'sort_order'
            """, cancellationToken: ct));
        return _sortColumnReady = count == 1;
    }

    public async Task<bool> SupportsSortOrderAsync(CancellationToken ct = default)
    {
        if (_sortColumnReady) return true;
        using var connection = await db.OpenAsync(ct);
        return await SupportsSortOrderAsync(connection, ct);
    }

    /// <summary>
    /// Saves the drag-and-drop order of Kho mẫu video: position 1 is shown first on /mau-video and the homepage.
    /// Samples missing from the list (added meanwhile) keep their place after the ordered ones.
    /// </summary>
    public async Task SaveOrderAsync(IReadOnlyList<Guid> orderedIds, CancellationToken ct = default)
    {
        LandingIntroVideoWriteAccess.Demand(auth.CurrentUser);
        if (orderedIds.Count == 0) return;
        if (orderedIds.Distinct().Count() != orderedIds.Count) throw new ArgumentException("Danh sách sắp xếp bị trùng.", nameof(orderedIds));
        using var connection = await db.OpenAsync(ct);
        if (!await SupportsSortOrderAsync(connection, ct))
            throw new InvalidOperationException($"Cần chạy script {SortOrderScript} trên database để sắp xếp video mẫu.");
        using var tx = connection.BeginTransaction();
        await connection.ExecuteAsync(new CommandDefinition("""
            update landing.video_samples s
               set sort_order = o.position, updated_at = now(), updated_by = @user
              from unnest(@ids::uuid[]) with ordinality as o(id, position)
             where s.id = o.id and s.sort_order is distinct from o.position
            """, new { ids = orderedIds.ToArray(), user = auth.CurrentUser!.UserId.ToString() }, tx, cancellationToken: ct));
        await connection.ExecuteAsync(new CommandDefinition("""
            update landing.video_samples s
               set sort_order = @count + r.position
              from (select id, row_number() over (order by sort_order nulls first, created_at desc) as position
                      from landing.video_samples where not (id = any(@ids::uuid[]))) r
             where s.id = r.id
            """, new { ids = orderedIds.ToArray(), count = orderedIds.Count }, tx, cancellationToken: ct));
        tx.Commit();
    }
    private static volatile bool _visibleColumnReady;
    public const string AutoFullscreenScript = "database/manual/landing/20261216_landing_video_samples_auto_fullscreen.sql";
    private static volatile bool _autoFullscreenReady;

    private static async Task<bool> SupportsAutoFullscreenAsync(System.Data.IDbConnection connection, CancellationToken ct)
    {
        if (_autoFullscreenReady) return true;
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            select count(*) from information_schema.columns
            where table_schema = 'landing' and table_name = 'video_samples' and column_name = 'auto_fullscreen'
            """, cancellationToken: ct));
        return _autoFullscreenReady = count == 1;
    }

    public async Task<bool> SupportsAutoFullscreenAsync(CancellationToken ct = default)
    {
        if (_autoFullscreenReady) return true;
        using var connection = await db.OpenAsync(ct);
        return await SupportsAutoFullscreenAsync(connection, ct);
    }
    public const string CustomerVersionsScript = "database/manual/landing/20261116_landing_video_sample_customer_versions.sql";
    private static volatile bool _customerVersionsReady;

    private static async Task<bool> SupportsCustomerVersionsAsync(System.Data.IDbConnection connection, CancellationToken ct)
    {
        if (_customerVersionsReady) return true;
        var ready = await connection.ExecuteScalarAsync<bool>(new CommandDefinition("""
            select to_regclass('landing.video_sample_versions') is not null
               and (select count(*) from information_schema.columns
                     where table_schema = 'landing' and table_name = 'video_samples'
                       and column_name in ('customer_id', 'customer_video_id')) = 2
            """, cancellationToken: ct));
        return _customerVersionsReady = ready;
    }

    /// <summary>True once <see cref="CustomerVersionsScript"/> ran: customer link and the version list are available.</summary>
    public async Task<bool> SupportsCustomerVersionsAsync(CancellationToken ct = default)
    {
        if (_customerVersionsReady) return true;
        using var connection = await db.OpenAsync(ct);
        return await SupportsCustomerVersionsAsync(connection, ct);
    }

    /// <summary>Older video versions of a sample, newest first; the version in use (<paramref name="currentVideoUrl"/>) is left out.</summary>
    public async Task<IReadOnlyList<LandingVideoSampleVersion>> ListVersionsAsync(Guid sampleId, string? currentVideoUrl, CancellationToken ct = default)
    {
        LandingIntroVideoWriteAccess.Demand(auth.CurrentUser);
        using var connection = await db.OpenAsync(ct);
        if (!await SupportsCustomerVersionsAsync(connection, ct)) return [];
        var rows = await connection.QueryAsync<LandingVideoSampleVersion>(new CommandDefinition("""
            select id as Id, sample_id as SampleId, video_url as VideoUrl, poster_url as PosterUrl, created_at as CreatedAt
              from landing.video_sample_versions
             where sample_id = @sampleId and video_url <> coalesce(@current, '')
             order by created_at desc
            """, new { sampleId, current = currentVideoUrl }, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>Removes version rows of a sample (deleted versions, or files replaced in overwrite mode).</summary>
    public async Task RemoveVersionsAsync(Guid sampleId, IEnumerable<string> videoUrls, CancellationToken ct = default)
    {
        LandingIntroVideoWriteAccess.Demand(auth.CurrentUser);
        var urls = videoUrls.Where(url => !string.IsNullOrWhiteSpace(url)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (urls.Length == 0) return;
        using var connection = await db.OpenAsync(ct);
        if (!await SupportsCustomerVersionsAsync(connection, ct)) return;
        await connection.ExecuteAsync(new CommandDefinition(
            "delete from landing.video_sample_versions where sample_id = @sampleId and video_url = any(@urls)",
            new { sampleId, urls }, cancellationToken: ct));
    }

    private static async Task<bool> SupportsVisibilityAsync(System.Data.IDbConnection connection, CancellationToken ct)
    {
        if (_visibleColumnReady) return true;
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            select count(*) from information_schema.columns
            where table_schema = 'landing' and table_name = 'video_samples' and column_name = 'is_visible'
            """, cancellationToken: ct));
        return _visibleColumnReady = count == 1;
    }

    public async Task<bool> SupportsVisibilityAsync(CancellationToken ct = default)
    {
        if (_visibleColumnReady) return true;
        using var connection = await db.OpenAsync(ct);
        return await SupportsVisibilityAsync(connection, ct);
    }

    /// <summary>Show or hide a sample on the landing page without opening the editor.</summary>
    public async Task SetVisibleAsync(Guid id, bool visible, CancellationToken ct = default)
    {
        LandingIntroVideoWriteAccess.Demand(auth.CurrentUser);
        using var connection = await db.OpenAsync(ct);
        if (!await SupportsVisibilityAsync(connection, ct))
            throw new InvalidOperationException($"Cần chạy script {VisibilityScript} trên database để ẩn/hiện video mẫu.");
        await connection.ExecuteAsync(new CommandDefinition(
            "update landing.video_samples set is_visible = @visible, updated_at = now(), updated_by = @user where id = @id",
            new { id, visible, user = auth.CurrentUser!.UserId.ToString() }, cancellationToken: ct));
    }

    /// <summary>Every media URL any sample still uses (video, poster, thumbnails, share image).</summary>
    public async Task<HashSet<string>> ReferencedMediaUrlsAsync(CancellationToken ct = default)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sample in await ListAsync(ct))
            foreach (var url in new[] { sample.VideoUrl, sample.PosterUrl, sample.ThumbnailPortraitUrl, sample.ThumbnailLandscapeUrl, sample.ShareImageUrl })
                if (!string.IsNullOrWhiteSpace(url)) used.Add(url);
        using var connection = await db.OpenAsync(ct);
        // Old versions kept in a sample's list and videos handed to customers still need their files.
        if (await SupportsCustomerVersionsAsync(connection, ct))
            foreach (var url in await connection.QueryAsync<string>(new CommandDefinition(
                         "select video_url from landing.video_sample_versions union select poster_url from landing.video_sample_versions where poster_url is not null",
                         cancellationToken: ct)))
                used.Add(url);
        if (await connection.ExecuteScalarAsync<bool>(new CommandDefinition("select to_regclass('studio.customer_videos') is not null", cancellationToken: ct)))
            foreach (var url in await connection.QueryAsync<string>(new CommandDefinition(
                         "select video_url from studio.customer_videos where video_url is not null union select poster_url from studio.customer_videos where poster_url is not null",
                         cancellationToken: ct)))
                used.Add(url);
        return used;
    }

    private static async Task<bool> SupportsGroupAsync(System.Data.IDbConnection connection, CancellationToken ct)
    {
        if (_groupColumnReady) return true;
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            select count(*) from information_schema.columns
            where table_schema = 'landing' and table_name = 'video_samples' and column_name = 'sample_group'
            """, cancellationToken: ct));
        return _groupColumnReady = count == 1;
    }
    public const string ThumbnailsScript = "database/manual/todox_landing_video_samples_thumbnails.sql";

    // Columns added by ThumbnailsScript; once present they stay, so a positive check is cached.
    private static volatile bool _thumbnailColumnsReady;

    public async Task<bool> SupportsThumbnailsAsync(CancellationToken ct = default)
    {
        if (_thumbnailColumnsReady) return true;
        using var connection = await db.OpenAsync(ct);
        return await SupportsThumbnailsAsync(connection, ct);
    }

    private static async Task<bool> SupportsThumbnailsAsync(System.Data.IDbConnection connection, CancellationToken ct)
    {
        if (_thumbnailColumnsReady) return true;
        var count = await connection.ExecuteScalarAsync<int>(new CommandDefinition("""
            select count(*) from information_schema.columns
            where table_schema = 'landing' and table_name = 'video_samples'
              and column_name in ('thumbnail_portrait_url', 'thumbnail_landscape_url', 'share_image_url')
            """, cancellationToken: ct));
        return _thumbnailColumnsReady = count == 3;
    }

    public async Task<IReadOnlyList<LandingVideoSample>> ListAsync(CancellationToken ct = default)
    {
        using var connection = await db.OpenAsync(ct);
        var thumbnails = await SupportsThumbnailsAsync(connection, ct)
            ? "s.thumbnail_portrait_url as ThumbnailPortraitUrl, s.thumbnail_landscape_url as ThumbnailLandscapeUrl, s.share_image_url as ShareImageUrl"
            : "null as ThumbnailPortraitUrl, null as ThumbnailLandscapeUrl, null as ShareImageUrl";
        var group = await SupportsGroupAsync(connection, ct) ? "s.sample_group" : "null";
        var visible = await SupportsVisibilityAsync(connection, ct) ? "s.is_visible" : "true";
        var autoFullscreen = await SupportsAutoFullscreenAsync(connection, ct) ? "s.auto_fullscreen" : "true";
        var order = await SupportsSortOrderAsync(connection, ct) ? "s.sort_order nulls first, s.created_at desc" : "s.created_at desc";
        var customer = await SupportsCustomerVersionsAsync(connection, ct)
            ? "s.customer_id as CustomerId, s.customer_video_id as CustomerVideoId, (select coalesce(nullif(c.company_name, ''), c.full_name) from crm.customers c where c.id = s.customer_id) as CustomerName"
            : "null::uuid as CustomerId, null::uuid as CustomerVideoId, null as CustomerName";
        var rows = await connection.QueryAsync<LandingVideoSample>(new CommandDefinition($"""
            select s.id as Id, s.title as Title, s.description as Description, s.aspect_ratio as AspectRatio,
                   s.video_url as VideoUrl, s.poster_url as PosterUrl, s.service_id as ServiceId, sv.service_name as ServiceName,
                   {group} as SampleGroup, {visible} as IsVisible, {autoFullscreen} as AutoFullscreen, {thumbnails}, {customer}
            from landing.video_samples s
            left join catalog.services sv on sv.id = s.service_id
            order by {order}
            """, cancellationToken: ct));
        return rows.ToList();
    }

    public async Task SaveAsync(LandingVideoSample sample, string updatedBy, CancellationToken ct = default)
    {
        LandingIntroVideoWriteAccess.Demand(auth.CurrentUser);
        if (updatedBy != auth.CurrentUser!.UserId.ToString()) throw new UnauthorizedAccessException("Invalid user identity.");
        Normalize(sample);
        Validate(sample);
        if (sample.Id == Guid.Empty) sample.Id = Guid.NewGuid();
        using var connection = await db.OpenAsync(ct);
        var sql = await SupportsThumbnailsAsync(connection, ct)
            ? """
            insert into landing.video_samples (id, title, description, aspect_ratio, video_url, poster_url,
                thumbnail_portrait_url, thumbnail_landscape_url, share_image_url, service_id, updated_by)
            values (@Id, @Title, @Description, @AspectRatio, @VideoUrl, @PosterUrl,
                @ThumbnailPortraitUrl, @ThumbnailLandscapeUrl, @ShareImageUrl, @ServiceId, @UpdatedBy)
            on conflict (id) do update set title = excluded.title, description = excluded.description,
                aspect_ratio = excluded.aspect_ratio, video_url = excluded.video_url, poster_url = excluded.poster_url,
                thumbnail_portrait_url = excluded.thumbnail_portrait_url, thumbnail_landscape_url = excluded.thumbnail_landscape_url,
                share_image_url = excluded.share_image_url,
                service_id = excluded.service_id, updated_at = now(), updated_by = excluded.updated_by
            """
            : """
            insert into landing.video_samples (id, title, description, aspect_ratio, video_url, poster_url, service_id, updated_by)
            values (@Id, @Title, @Description, @AspectRatio, @VideoUrl, @PosterUrl, @ServiceId, @UpdatedBy)
            on conflict (id) do update set title = excluded.title, description = excluded.description,
                aspect_ratio = excluded.aspect_ratio, video_url = excluded.video_url, poster_url = excluded.poster_url,
                service_id = excluded.service_id, updated_at = now(), updated_by = excluded.updated_by
            """;
        await connection.ExecuteAsync(new CommandDefinition(sql, new
        {
            sample.Id,
            sample.Title,
            sample.Description,
            sample.AspectRatio,
            sample.VideoUrl,
            sample.PosterUrl,
            sample.ThumbnailPortraitUrl,
            sample.ThumbnailLandscapeUrl,
            sample.ShareImageUrl,
            sample.ServiceId,
            UpdatedBy = updatedBy
        }, cancellationToken: ct));
        if (await SupportsGroupAsync(connection, ct))
            await connection.ExecuteAsync(new CommandDefinition(
                "update landing.video_samples set sample_group = @SampleGroup where id = @Id",
                new { sample.Id, sample.SampleGroup }, cancellationToken: ct));
        else if (sample.SampleGroup is not null)
            throw new InvalidOperationException($"Cần chạy script {GroupScript} trên database để dùng nhóm {TvcGroupName}.");
        // A new sample goes to the top of the list until it is moved.
        if (await SupportsSortOrderAsync(connection, ct))
            await connection.ExecuteAsync(new CommandDefinition("""
                update landing.video_samples
                   set sort_order = (select coalesce(min(sort_order), 1) - 1 from landing.video_samples where id <> @Id)
                 where id = @Id and sort_order is null
                """, new { sample.Id }, cancellationToken: ct));
        if (await SupportsVisibilityAsync(connection, ct))
            await connection.ExecuteAsync(new CommandDefinition(
                "update landing.video_samples set is_visible = @IsVisible where id = @Id",
                new { sample.Id, sample.IsVisible }, cancellationToken: ct));
        else if (!sample.IsVisible)
            throw new InvalidOperationException($"Cần chạy script {VisibilityScript} trên database để ẩn video mẫu.");
        if (await SupportsAutoFullscreenAsync(connection, ct))
            await connection.ExecuteAsync(new CommandDefinition(
                "update landing.video_samples set auto_fullscreen = @AutoFullscreen where id = @Id",
                new { sample.Id, sample.AutoFullscreen }, cancellationToken: ct));
        else if (!sample.AutoFullscreen)
            throw new InvalidOperationException($"Cần chạy script {AutoFullscreenScript} trên database để tắt tự động full màn hình.");
        if (await SupportsCustomerVersionsAsync(connection, ct))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "update landing.video_samples set customer_id = @CustomerId, customer_video_id = @CustomerVideoId where id = @Id",
                new { sample.Id, sample.CustomerId, sample.CustomerVideoId }, cancellationToken: ct));
            // The video in use is always one of the sample's versions (its poster follows the latest thumbnail).
            await connection.ExecuteAsync(new CommandDefinition("""
                insert into landing.video_sample_versions (id, sample_id, video_url, poster_url, created_by)
                values (@VersionId, @Id, @VideoUrl, @PosterUrl, @UpdatedBy)
                on conflict (sample_id, video_url) do update set poster_url = excluded.poster_url
                """, new { VersionId = Guid.NewGuid(), sample.Id, sample.VideoUrl, sample.PosterUrl, UpdatedBy = updatedBy }, cancellationToken: ct));
        }
        else if (sample.CustomerId is not null)
            throw new InvalidOperationException($"Cần chạy script {CustomerVersionsScript} trên database để gắn khách hàng cho video mẫu.");
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        LandingIntroVideoWriteAccess.Demand(auth.CurrentUser);
        using var connection = await db.OpenAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "delete from landing.video_samples where id = @id", new { id }, cancellationToken: ct));
    }

    /// <param name="choice">A service id, <see cref="OtherServiceChoice"/>, or blank when nothing was selected.</param>
    public static void ApplyServiceChoice(LandingVideoSample sample, string? choice)
    {
        if (choice == OtherServiceChoice) { sample.ServiceId = null; sample.SampleGroup = null; }
        else if (choice == TvcServiceChoice) { sample.ServiceId = null; sample.SampleGroup = TvcGroup; }
        else if (Guid.TryParse(choice, out var id) && id != Guid.Empty) { sample.ServiceId = id; sample.SampleGroup = null; }
        else throw new ArgumentException("Cần chọn nhóm dịch vụ video.", nameof(choice));
    }

    /// <summary>Customers can be picked only for the built-in groups (the kinds TodoX hands to customers).</summary>
    public static bool AllowsCustomer(LandingVideoSample sample) => sample.ServiceId is null;

    /// <summary>"Video khách hàng" kind (studio.video_product_prices) of a built-in group sample.</summary>
    public static string CustomerVideoProduct(LandingVideoSample sample)
        => sample.SampleGroup == TvcGroup ? CustomerVideos.CustomerVideoRules.Tvc : CustomerVideos.CustomerVideoRules.Communication;

    public static void Normalize(LandingVideoSample sample)
    {
        if (sample.CustomerId == Guid.Empty) sample.CustomerId = null;
        if (sample.CustomerId is null) sample.CustomerVideoId = null;
        sample.Title = sample.Title?.Trim() ?? "";
        sample.Description = sample.Description?.Trim() ?? "";
        sample.ThumbnailPortraitUrl = Blank(sample.ThumbnailPortraitUrl);
        sample.ThumbnailLandscapeUrl = Blank(sample.ThumbnailLandscapeUrl);
        sample.ShareImageUrl = Blank(sample.ShareImageUrl);
        // The main poster follows the video's shape; fall back to the other thumbnail, then the existing poster.
        sample.PosterUrl = (sample.AspectRatio == Landscape
            ? sample.ThumbnailLandscapeUrl ?? sample.ThumbnailPortraitUrl
            : sample.ThumbnailPortraitUrl ?? sample.ThumbnailLandscapeUrl) ?? Blank(sample.PosterUrl);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static void Validate(LandingVideoSample sample)
    {
        if (sample.Title.Length is 0 or > MaxTitleLength)
            throw new ArgumentException($"Tiêu đề video phải có từ 1 đến {MaxTitleLength} ký tự.", nameof(sample));
        if (sample.Description.Length > MaxDescriptionLength)
            throw new ArgumentException($"Thông tin nội dung tối đa {MaxDescriptionLength} ký tự.", nameof(sample));
        if (sample.AspectRatio is not (Portrait or Landscape))
            throw new ArgumentException("Kích thước video chỉ được chọn 9:16 hoặc 16:9.", nameof(sample));
        if (sample.SampleGroup is not (null or TvcGroup) || (sample.SampleGroup is not null && sample.ServiceId is not null))
            throw new ArgumentException("Nhóm video không hợp lệ.", nameof(sample));
        if (sample.ServiceId == Guid.Empty)
            throw new ArgumentException("Cần chọn nhóm dịch vụ video.", nameof(sample));
        if (sample.CustomerId is not null && !AllowsCustomer(sample))
            throw new ArgumentException("Chỉ video mẫu nhóm Video truyền thông / Video TVC doanh nghiệp được gắn khách hàng.", nameof(sample));
        if (string.IsNullOrWhiteSpace(sample.VideoUrl) || !IsMediaUrl(sample.VideoUrl, "videos"))
            throw new ArgumentException("Cần tải video lên.", nameof(sample));
        if (string.IsNullOrWhiteSpace(sample.PosterUrl) || !IsMediaUrl(sample.PosterUrl, "posters"))
            throw new ArgumentException("Cần tải ít nhất một thumbnail (9:16 hoặc 16:9).", nameof(sample));
        foreach (var image in new[] { sample.ThumbnailPortraitUrl, sample.ThumbnailLandscapeUrl, sample.ShareImageUrl })
            if (image is not null && !IsMediaUrl(image, "posters"))
                throw new ArgumentException("Ảnh thumbnail không hợp lệ, vui lòng tải lại.", nameof(sample));
    }

    public static bool IsMediaUrl(string url, string folder)
        => folder switch
        {
            "videos" => Regex.IsMatch(url, @"^/media/landing/video-samples/videos/[a-f0-9]{32}\.(mp4|webm)\z"),
            "posters" => Regex.IsMatch(url, @"^/media/landing/video-samples/posters/[a-f0-9]{32}\.(jpg|jpeg|png|webp)\z"),
            _ => false
        };
}
