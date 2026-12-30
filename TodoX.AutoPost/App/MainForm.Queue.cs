using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using static TodoX.ReupVideo.App.Theme;
using Theme = TodoX.ReupVideo.App.Theme;

namespace TodoX.AutoPost.App;

/// <summary>Hàng chờ: one line per video and page, with what the user can do about it.</summary>
public sealed partial class MainForm
{
    private readonly ListView _items = Theme.List();
    private readonly Label _queueInfo = Theme.Text("", Muted, maxWidth: 1000);
    private readonly ComboBox _filter = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(190), BackColor = Surface, ForeColor = Ink, FlatStyle = FlatStyle.Flat, Font = F(10), Margin = P(0, 6, 8, 4) };
    private Button _pause = null!;

    private Control BuildQueuePage()
    {
        var page = Page(out var host);
        page.Controls.Add(Section("Hàng chờ và kết quả"));
        page.Controls.Add(_queueInfo);
        _filter.Items.AddRange(["Tất cả", "Đang chờ", "Cần bạn xử lý", "Đã đăng"]);
        _filter.SelectedIndex = 0;
        _filter.SelectedIndexChanged += (_, _) => RefreshQueue();
        _pause = Do("", () =>
        {
            _settings.Paused = !_settings.Paused;
            SaveSettings();
            RefreshQueue();
        }, true);
        page.Controls.Add(Line(_pause, Inline("Hiện:"), _filter));
        Columns(_items, ("Giờ đăng", 140), ("Video", 210), ("Nơi đăng", 170), ("Trạng thái", 130), ("Bình luận link", 120), ("Chi tiết", -1));
        _items.Height = S(400);
        _items.ShowItemToolTips = true;
        page.Controls.Add(_items);

        page.Controls.Add(Section("Fanpage — với dòng đang chọn"));
        page.Controls.Add(Line(
            Do("Đăng ngay / Đăng lại", PostAgain), Do("Bình luận link lại", RetryComments),
            Do("Video đã lên trang rồi", ConfirmPosted), Do("Mở bài viết", OpenPost), Do("Xoá khỏi danh sách", RemoveItems)));
        page.Controls.Add(Section("Đăng tay (Shopee, Facebook cá nhân) — với dòng đang chọn"));
        page.Controls.Add(Line(Do("Mở để đăng tay", OpenManual, true), Do("Chép link sản phẩm", CopyLink), Do("Đã đăng xong", ConfirmPosted)));
        page.Controls.Add(Theme.Text("\"Mở để đăng tay\" mở thư mục có sẵn video đang chọn và chép nội dung bài để bạn dán.", Muted));
        host.Resize += (_, _) =>
        {
            _items.Width = Math.Max(S(600), host.ClientSize.Width - S(64));
            _items.Height = Math.Max(S(220), host.ClientSize.Height - S(400));
        };
        return host;
    }

    private sealed record QueueLine(PostJob Job, PostTarget Target);

    private List<QueueLine> Selected() => _items.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<QueueLine>().ToList();

    private static bool NeedsUser(PostTarget t) =>
        t.State is TargetState.Failed or TargetState.NeedsCheck or TargetState.ReadyManual or TargetState.Missed || t.Comment == CommentState.Failed;

    private void RefreshQueue()
    {
        var all = _queue.Read(d => d.Jobs.SelectMany(j => j.Targets.Select(t => new QueueLine(j, t))).OrderBy(l => l.Job.DueAt).ToList());
        var waiting = all.Count(l => l.Target.State is TargetState.Waiting or TargetState.Posting);
        var attention = all.Count(l => NeedsUser(l.Target));
        var posted = all.Count(l => l.Target.State == TargetState.Posted);
        _queueInfo.Text = $"{waiting} đang chờ · {attention} cần bạn xử lý · {posted} đã đăng" + (_settings.Paused ? " · ĐANG TẠM DỪNG" : "") +
                          "\nApp chỉ đăng khi máy bật và app đang mở (có thể ẩn dưới khay hệ thống).";
        _pause.Text = _settings.Paused ? "Chạy tiếp" : "Tạm dừng đăng";
        _nav.ElementAtOrDefault(PageQueue).Button?.Text = attention > 0 ? $"Hàng chờ ({attention})" : "Hàng chờ";

        var shown = all.Where(l => _filter.SelectedIndex switch
        {
            1 => l.Target.State is TargetState.Waiting or TargetState.Posting,
            2 => NeedsUser(l.Target),
            3 => l.Target.State == TargetState.Posted,
            _ => true
        });
        var selected = Selected().Select(l => l.Target).ToHashSet();
        var top = _items.TopItem?.Index ?? 0;
        _items.BeginUpdate();
        _items.Items.Clear();
        foreach (var line in shown)
        {
            var t = line.Target;
            var (state, color) = StateText(t);
            var (comment, commentColor) = t.Comment switch
            {
                CommentState.Pending => ("chờ video sẵn sàng", Muted),
                CommentState.Done => ("đã bình luận", Green),
                CommentState.Failed => ("LỖI", Red),
                _ => ("", Muted)
            };
            var detail = t.Error ?? t.CommentError ?? "";
            var item = new ListViewItem([line.Job.DueAt.ToString("HH:mm dd/MM/yyyy"), line.Job.Title, t.Name, state, comment, detail])
                { Tag = line, UseItemStyleForSubItems = false, ToolTipText = detail, Selected = selected.Contains(t) };
            item.SubItems[3].ForeColor = color;
            item.SubItems[4].ForeColor = commentColor;
            item.SubItems[5].ForeColor = Muted;
            _items.Items.Add(item);
        }

        _items.EndUpdate();
        if (top > 0 && top < _items.Items.Count)
        {
            _items.TopItem = _items.Items[top];
        }
    }

    private static (string, Color) StateText(PostTarget t) => t.State switch
    {
        TargetState.Waiting => t.Held ? ("Tạm giữ", Yellow) : ("Chờ đến giờ", Ink),
        TargetState.Posting => ("Đang đăng...", Yellow),
        TargetState.Posted => ("Đã đăng", Green),
        TargetState.Failed => ("LỖI", Red),
        TargetState.NeedsCheck => ("Cần kiểm tra", Yellow),
        TargetState.ReadyManual => ("ĐẾN GIỜ ĐĂNG", Yellow),
        _ => ("Quá giờ", Red)
    };

    private void PostAgain()
    {
        var lines = Selected().Where(l => l.Target.State is not (TargetState.Posted or TargetState.Posting)).ToList();
        if (lines.Count == 0)
        {
            Tell("Chọn dòng chưa đăng.");
            return;
        }

        var unclear = lines.Count(l => l.Target.State == TargetState.NeedsCheck);
        if (!Ask($"Đăng {lines.Count} bài ngay bây giờ?" + (unclear > 0 ? $"\n\n{unclear} bài có thể ĐÃ lên trang: hãy mở trang xem trước, nếu không sẽ bị đăng trùng." : "")))
        {
            return;
        }

        lines.ForEach(l => _queue.Requeue(l.Job, l.Target, DateTime.Now));
    }

    private void RetryComments()
    {
        var lines = Selected().Where(l => l.Target is { State: TargetState.Posted, Comment: CommentState.Failed, VideoId: not null }).ToList();
        if (lines.Count == 0)
        {
            Tell("Chọn dòng đã đăng nhưng bình luận bị lỗi.");
            return;
        }

        lines.ForEach(l => _runner.RetryComment(l.Target));
    }

    private void ConfirmPosted()
    {
        var lines = Selected().Where(l => l.Target.State is TargetState.ReadyManual or TargetState.NeedsCheck).ToList();
        if (lines.Count == 0)
        {
            Tell("Chọn dòng \"Đến giờ đăng\" hoặc \"Cần kiểm tra\".");
            return;
        }

        lines.ForEach(l => _runner.ConfirmPosted(l.Job, l.Target));
    }

    private void OpenPost()
    {
        foreach (var (_, target) in Selected().Where(l => l.Target.Kind == ChannelKind.Fanpage).Take(5))
        {
            Open("https://www.facebook.com/" + (target.State == TargetState.Posted ? target.PostId ?? target.VideoId ?? target.Key : target.Key));
        }
    }

    private void RemoveItems()
    {
        var lines = Selected();
        if (lines.Count > 0 && Ask($"Xoá {lines.Count} dòng khỏi danh sách? Bài đã lên trang và file video vẫn giữ nguyên."))
        {
            _queue.Remove(lines.Select(l => l.Target).ToList());
        }
    }

    private void OpenManual()
    {
        if (Selected().FirstOrDefault(l => l.Target.Kind != ChannelKind.Fanpage) is not { } line)
        {
            Tell("Chọn một dòng Shopee hoặc Facebook cá nhân.");
            return;
        }

        if (!File.Exists(line.Job.VideoPath))
        {
            Tell("Không còn file video: " + line.Job.VideoPath);
            return;
        }

        if (line.Job.Caption.Length > 0)
        {
            Clipboard.SetText(line.Job.Caption);
        }

        Process.Start("explorer.exe", $"/select,\"{line.Job.VideoPath}\"")?.Dispose();
        if (line.Target.Kind == ChannelKind.FacebookProfile)
        {
            Open("https://www.facebook.com/");
        }

        _log.Report($"Đã chép nội dung bài \"{line.Job.Title}\". Đăng xong thì bấm \"Đã đăng xong\".");
    }

    private void CopyLink()
    {
        if (Selected().FirstOrDefault()?.Job.ProductLink is { } link)
        {
            Clipboard.SetText(link);
            _log.Report("Đã chép link sản phẩm.");
        }
        else
        {
            Tell("Dòng đang chọn không có link sản phẩm.");
        }
    }
}
