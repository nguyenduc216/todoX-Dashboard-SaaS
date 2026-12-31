using System.Drawing;
using System.Windows.Forms;
using TodoX.ReupVideo;
using TodoX.ReupVideo.Core;
using TodoX.ReupVideo.Facebook;
using TodoX.ReupVideo.Storage;
using static TodoX.ReupVideo.App.Theme;
using Theme = TodoX.ReupVideo.App.Theme;

namespace TodoX.AutoPost.App;

/// <summary>Cài đặt: fanpages and tokens, manual accounts, post text and limits, system.</summary>
public sealed partial class MainForm
{
    private readonly ListView _pages = Theme.List();
    private readonly ListView _manual = Theme.List();
    private readonly TextBox _userToken = Input(400, "User access token", secret: true);
    private readonly TextBox _appId = Input(200, "App ID");
    private readonly TextBox _appSecret = Input(300, "App Secret", secret: true);

    private Control BuildSettingsPage() => Tabs(
        ("Đã đủ chưa?", BuildSetupTab()),
        ("Fanpage", BuildPagesTab()),
        ("Shopee, Facebook cá nhân", BuildManualTab()),
        ("Nội dung và giới hạn", BuildPostTab()),
        ("Hệ thống", BuildSystemTab()));

    // ------------------------------------------------------------------ setup

    private readonly ListView _setup = Theme.List();

    private Control BuildSetupTab()
    {
        var page = Page(out var host);
        page.Controls.Add(Section("Để app tự đăng, cần đủ các mục sau"));
        Columns(_setup, ("Mục", 250), ("Trạng thái", 120), ("Ghi chú", -1));
        _setup.Width = S(1100);
        _setup.Height = S(190);
        _setup.ShowItemToolTips = true;
        page.Controls.Add(_setup);
        page.Controls.Add(Line(Do("Hướng dẫn cài đặt Facebook", () => OpenGuide(Guide.Facebook), true), Do("Hướng dẫn dùng app", () => OpenGuide(Guide.App))));

        page.Controls.Add(Section("Ứng dụng Facebook"));
        page.Controls.Add(Theme.Text("Mở ứng dụng của bạn trên trang Facebook dành cho nhà phát triển, vào Publish và bấm Publish để chuyển sang Live. " +
                                     "Chỉ đăng lên page của chính bạn thì không cần Facebook xét duyệt.", Muted, maxWidth: 960));
        var live = Check("Ứng dụng Facebook của tôi đã ở chế độ Live", _settings.FacebookAppIsLive);
        live.CheckedChanged += (_, _) => { _settings.FacebookAppIsLive = live.Checked; SaveSettings(); RefreshSetup(); };
        page.Controls.Add(Line(Do("Mở trang ứng dụng Facebook", () => Open("https://developers.facebook.com/apps/")), live));

        page.Controls.Add(Section("Máy tính"));
        var startup = Check("Khởi động cùng Windows (chạy ẩn ở khay hệ thống)", Startup.Enabled);
        startup.CheckedChanged += (_, _) => { Startup.Enabled = startup.Checked; RefreshSetup(); };
        var awake = Check("Không cho máy tự ngủ khi còn bài chờ đăng", _settings.KeepAwake);
        awake.CheckedChanged += (_, _) => { _settings.KeepAwake = awake.Checked; SaveSettings(); RefreshSetup(); };
        page.Controls.Add(startup);
        page.Controls.Add(awake);
        return host;
    }

    private void RefreshSetup()
    {
        var items = SetupCheck.All(_settings, Startup.Enabled);
        _setup.Items.Clear();
        foreach (var item in items)
        {
            var row = new ListViewItem([item.Name, item.State switch { SetupState.Ok => "Xong", SetupState.Todo => "Nên làm", _ => "CHƯA ĐĂNG ĐƯỢC" }, item.Text])
                { UseItemStyleForSubItems = false, ToolTipText = item.Text };
            row.SubItems[1].ForeColor = item.State switch { SetupState.Ok => Green, SetupState.Todo => Yellow, _ => Red };
            _setup.Items.Add(row);
        }

        var open = items.Where(i => i.State != SetupState.Ok).ToList();
        _setupBar.Visible = open.Count > 0;
        _setupInfo.Text = (open.Any(i => i.State == SetupState.Blocked) ? "Chưa tự đăng được. Còn thiếu: " : "Cài đặt còn: ") + string.Join(", ", open.Select(i => i.Name)) + ".";
    }

    // ------------------------------------------------------------------ fanpages

    private Control BuildPagesTab()
    {
        var page = Page(out var host);
        page.Controls.Add(Section("Fanpage"));
        Columns(_pages, ("Fanpage", -1), ("Page ID", 150), ("Kiểu đăng", 90), ("Hạn token", 170), ("Kiểm tra", 260));
        _pages.Width = S(960);
        _pages.Height = S(200);
        _pages.ShowItemToolTips = true;
        page.Controls.Add(_pages);
        page.Controls.Add(Line(
            DoAsync("Kiểm tra token và quyền", () => CheckTokensAsync(_settings.Facebook.FacebookPages.ToList())),
            Do("Đổi kiểu đăng (Reels / Video)", () =>
            {
                SelectedPages().ForEach(p => p.PostKind = p.PostKind == FacebookPostKind.Reels ? FacebookPostKind.Video : FacebookPostKind.Reels);
                SaveSettings();
                RefreshPages();
            }),
            Do("Xoá", RemovePages)));
        page.Controls.Add(Theme.Text("Reels: video dọc 3 đến 90 giây, từ 540×960. Video khác tự đăng dạng video thường.", Muted));

        page.Controls.Add(Section("Thêm fanpage"));
        page.Controls.Add(Line(DoAsync("Lấy từ ReupVideo trên máy này", ImportFromReupAsync, true)));
        page.Controls.Add(Theme.Text("Hoặc dán User access token tạo ở Graph API Explorer với các quyền: pages_show_list, " + string.Join(", ", FanpageApi.NeededPermissions) +
                                     ".\nQuyền pages_manage_engagement dùng để bình luận link sản phẩm. Token đang dùng cho ReupVideo có thể chưa có quyền này.", Muted, maxWidth: 960));
        page.Controls.Add(Line(_userToken, DoAsync("Lấy danh sách fanpage", ImportPagesAsync, true), Do("Mở Graph API Explorer", () => Open("https://developers.facebook.com/tools/explorer/")), Do("Xem hướng dẫn", () => OpenGuide(Guide.Facebook))));

        page.Controls.Add(Section("Ứng dụng Facebook của bạn (để token tự gia hạn)"));
        page.Controls.Add(Theme.Text("Lưu App ID và App Secret trước khi dán token ở trên. Token và App Secret được mã hoá bằng Windows và chỉ gửi tới Facebook.", Muted, maxWidth: 960));
        _appId.Text = _settings.Facebook.FacebookApp.AppId;
        page.Controls.Add(Line(_appId, _appSecret, Do("Lưu", SaveApp)));
        return host;
    }

    private List<FacebookPage> SelectedPages() => _pages.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<FacebookPage>().ToList();

    private void RefreshPages()
    {
        _pages.Items.Clear();
        foreach (var p in _settings.Facebook.FacebookPages)
        {
            var noToken = SecretProtector.Unprotect(p.ProtectedToken).Length == 0;
            var item = new ListViewItem([
                p.Name, p.PageId, p.PostKind == FacebookPostKind.Reels ? "Reels" : "Video",
                noToken ? "Chưa có token" : p.TokenExpired ? "HẾT HẠN" : p.TokenCheckedAt is null ? "Chưa kiểm tra" : TokenKeeper.Describe(p.TokenExpiresAt),
                p.LastCheckResult ?? ""
            ]) { Tag = p, UseItemStyleForSubItems = false, ToolTipText = p.LastCheckResult ?? "" };
            item.SubItems[3].ForeColor = noToken || p.TokenExpired ? Red : Ink;
            item.SubItems[4].ForeColor = p.LastCheckResult?.StartsWith("OK", StringComparison.Ordinal) == true ? Green : Yellow;
            _pages.Items.Add(item);
        }
    }

    private void RemovePages()
    {
        var selected = SelectedPages();
        if (selected.Count > 0 && Ask($"Xoá {selected.Count} fanpage khỏi app? Các bài đang chờ của trang đó sẽ báo lỗi khi đến giờ."))
        {
            _settings.Facebook.FacebookPages.RemoveAll(selected.Contains);
            PagesChanged();
        }
    }

    private void PagesChanged()
    {
        SaveSettings();
        RefreshPages();
        RefreshSetup();
        RefreshChannels();
    }

    private async Task ImportFromReupAsync()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TodoX", "ReupVideo");
        var source = Directory.Exists(root) ? AppSettings.Load(new AppPaths(root)) : new AppSettings();
        if (source.FacebookPages.Count == 0)
        {
            Tell("Không thấy fanpage nào của ReupVideo trên máy này.");
            return;
        }

        foreach (var page in source.FacebookPages)
        {
            _settings.Facebook.FacebookPages.RemoveAll(p => p.PageId == page.PageId);
            _settings.Facebook.FacebookPages.Add(page);
        }

        if (!_settings.Facebook.FacebookApp.HasCredentials)
        {
            _settings.Facebook.FacebookApp = source.FacebookApp;
            _appId.Text = source.FacebookApp.AppId;
        }

        PagesChanged();
        await CheckTokensAsync(source.FacebookPages);
        _log.Report($"Đã lấy {source.FacebookPages.Count} fanpage từ ReupVideo.");
    }

    private async Task ImportPagesAsync()
    {
        var token = _userToken.Text.Trim();
        if (token.Length == 0)
        {
            return;
        }

        var (userToken, note) = await _tokens.PrepareUserTokenAsync(_settings.Facebook, token, CancellationToken.None);
        var found = (await _facebook.ListPagesAsync(userToken, CancellationToken.None)).Where(p => !string.IsNullOrEmpty(p.AccessToken)).ToList();
        var pages = _settings.Facebook.FacebookPages;
        var updated = new List<FacebookPage>();
        foreach (var info in found)
        {
            var page = pages.FirstOrDefault(p => p.PageId == info.Id);
            if (page is null)
            {
                pages.Add(page = new FacebookPage { PageId = info.Id });
            }

            page.Name = info.Name;
            page.ProtectedToken = SecretProtector.Protect(info.AccessToken!);
            page.TokenExpired = false;
            _settings.MissingPermissions.Remove(page.PageId);
            updated.Add(page);
        }

        _userToken.Clear();
        PagesChanged();
        await CheckTokensAsync(updated);
        Tell(found.Count == 0 ? "Token này không quản lý fanpage nào, hoặc thiếu quyền pages_show_list." : $"Đã cập nhật {found.Count} fanpage." + (note is null ? "" : "\n\n" + note));
    }

    private void SaveApp()
    {
        var app = _settings.Facebook.FacebookApp;
        var id = _appId.Text.Trim();
        if (id.Length == 0 || !id.All(char.IsAsciiDigit) || (_appSecret.Text.Trim().Length == 0 && !(app.HasCredentials && app.AppId == id)))
        {
            Tell("Nhập App ID (dãy số) và App Secret, lấy ở App settings → Basic.");
            return;
        }

        app.AppId = id;
        if (_appSecret.Text.Trim() is { Length: > 0 } secret)
        {
            app.ProtectedSecret = SecretProtector.Protect(secret);
        }

        _appSecret.Clear();
        SaveSettings();
        RefreshSetup();
        _log.Report("Đã lưu ứng dụng Facebook.");
    }

    /// <summary><paramref name="only"/> null = the daily check of every page.</summary>
    private async Task CheckTokensAsync(List<FacebookPage>? only)
    {
        var report = await _tokens.CheckAsync(_settings.Facebook, only, _log, CancellationToken.None);
        foreach (var page in (only ?? _settings.Facebook.FacebookPages.ToList()).Where(p => !p.TokenExpired && p.ProtectedToken.Length > 0))
        {
            try
            {
                if (await _api.MissingPermissionsAsync(SecretProtector.Unprotect(page.ProtectedToken), CancellationToken.None) is { } missing)
                {
                    _settings.MissingPermissions[page.PageId] = missing;
                    if (missing.Count > 0)
                    {
                        page.LastCheckResult = "Thiếu quyền: " + string.Join(", ", missing);
                    }
                }
            }
            catch (Exception ex) when (ex is FacebookApiException or HttpRequestException or OperationCanceledException)
            {
                page.LastCheckResult = "Chưa kiểm tra được quyền: " + ex.Message;
            }
        }

        PagesChanged();
        _log.Report($"Đã kiểm tra {report.Checked} fanpage, {report.Problems.Count} trang cần cập nhật token.");
    }

    // ------------------------------------------------------------------ manual accounts

    private Control BuildManualTab()
    {
        var page = Page(out var host);
        page.Controls.Add(Section("Tài khoản đăng tay"));
        page.Controls.Add(Theme.Text(
            "Shopee chỉ mở cổng đăng video cho ứng dụng được họ duyệt, còn Facebook không cho ứng dụng đăng lên trang cá nhân. " +
            "Với hai nơi này, đến giờ app nhắc bạn, mở sẵn video và chép nội dung, link sản phẩm để bạn dán. Bạn là người bấm đăng.", Note, maxWidth: 960));
        Columns(_manual, ("Tên", -1), ("Loại", 240));
        _manual.Height = S(200);
        page.Controls.Add(_manual);
        var name = Input(300, "Tên tài khoản, VD: Shopee chính");
        void Add(ChannelKind kind)
        {
            if (name.Text.Trim().Length == 0)
            {
                Tell("Nhập tên tài khoản.");
                return;
            }

            _settings.ManualChannels.Add(new ManualChannel { Kind = kind, Name = name.Text.Trim() });
            name.Clear();
            ManualChanged();
        }

        page.Controls.Add(Line(name, Do("Thêm Shopee", () => Add(ChannelKind.Shopee), true), Do("Thêm Facebook cá nhân", () => Add(ChannelKind.FacebookProfile)),
            Do("Xoá dòng đang chọn", () =>
            {
                foreach (ListViewItem item in _manual.SelectedItems)
                {
                    _settings.ManualChannels.Remove((ManualChannel)item.Tag!);
                }

                ManualChanged();
            })));
        RefreshManual();
        return host;
    }

    private void ManualChanged()
    {
        SaveSettings();
        RefreshManual();
        RefreshChannels();
    }

    private void RefreshManual()
    {
        _manual.Items.Clear();
        _manual.Items.AddRange(_settings.ManualChannels.Select(m => new ListViewItem([m.Name, KindName(m.Kind)]) { Tag = m }).ToArray());
    }

    // ------------------------------------------------------------------ text and limits

    private Control BuildPostTab()
    {
        var page = Page(out var host);
        TextBox Area(string text, int height)
        {
            var box = Input(700);
            box.Multiline = true;
            box.AcceptsReturn = true;
            box.Height = S(height);
            box.Text = text.Replace("\n", Environment.NewLine);
            return box;
        }

        page.Controls.Add(Section("Nội dung"));
        page.Controls.Add(Theme.Text("Dùng được: {noidung} = cột Nội dung (trống thì là tên video), {ten} = tên video, {hashtag}, {link}.", Muted));
        page.Controls.Add(Theme.Text("Bài viết:"));
        var caption = Area(_settings.CaptionTemplate, 80);
        page.Controls.Add(caption);
        page.Controls.Add(Theme.Text("Bình luận đầu tiên:"));
        var comment = Area(_settings.CommentTemplate, 60);
        page.Controls.Add(comment);
        page.Controls.Add(Theme.Text("Hashtag thêm vào mọi bài:"));
        var tags = Input(700, "#todox #review");
        tags.Text = _settings.ExtraHashtags;
        page.Controls.Add(tags);

        page.Controls.Add(Section("Giới hạn mỗi fanpage"));
        var gap = Number(1, 24 * 60, _settings.MinutesBetweenPosts);
        var max = Number(1, 30, _settings.MaxPostsPerPagePerDay);
        var late = Number(1, 72, _settings.LateLimitHours);
        page.Controls.Add(Line(Inline("Nghỉ ít nhất"), gap, Inline("phút giữa hai bài trên cùng trang")));
        page.Controls.Add(Line(Inline("Tối đa"), max, Inline("bài trong 24 giờ (Facebook cho tối đa 30 Reels, tính cả bài từ ReupVideo)")));
        page.Controls.Add(Line(Inline("Trễ quá"), late, Inline("giờ vì máy tắt thì không tự đăng bù")));
        page.Controls.Add(Do("Lưu", () =>
        {
            _settings.CaptionTemplate = caption.Text.Replace("\r\n", "\n");
            _settings.CommentTemplate = comment.Text.Replace("\r\n", "\n");
            _settings.ExtraHashtags = tags.Text.Trim();
            _settings.MinutesBetweenPosts = (int)gap.Value;
            _settings.MaxPostsPerPagePerDay = (int)max.Value;
            _settings.LateLimitHours = (int)late.Value;
            SaveSettings();
            _log.Report("Đã lưu. Nội dung mới áp dụng cho bài đưa vào hàng chờ từ bây giờ.");
        }, true));
        return host;
    }

    private Control BuildSystemTab()
    {
        var page = Page(out var host);
        AddUpdateSection(page);
        page.Controls.Add(Section("Dữ liệu"));
        page.Controls.Add(Theme.Text("Mọi dữ liệu nằm trên máy này, app chỉ kết nối tới Facebook (đăng bài) và todox.vn (hỏi bản mới):\n" + _paths.Root, Muted, maxWidth: 960));
        page.Controls.Add(Line(Do("Mở thư mục dữ liệu", () => Open(_paths.Root)),
            Do("Mở nhật ký", () => { Directory.CreateDirectory(_paths.LogsDir); Open(_paths.LogsDir); })));
        return host;
    }
}
