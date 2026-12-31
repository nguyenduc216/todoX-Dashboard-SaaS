using System.Drawing;
using System.Windows.Forms;
using static TodoX.ReupVideo.App.Theme;
using Theme = TodoX.ReupVideo.App.Theme;

namespace TodoX.AutoPost.App;

/// <summary>Lên lịch: video folders + mapping file → preview → OK.</summary>
public sealed partial class MainForm
{
    private readonly FlowLayoutPanel _defaults = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    private readonly Label _setupInfo = Theme.Text("", Yellow, maxWidth: 1000);
    private FlowLayoutPanel _setupBar = null!;
    private readonly ListView _folders = Theme.List();
    private readonly Label _folderInfo = Theme.Text("", Muted);
    private readonly Label _excelInfo = Theme.Text("Chưa chọn file mapping.", Muted, maxWidth: 1000);
    private readonly ListView _channels = Theme.List(checkboxes: true);
    private readonly DateTimePicker _start = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy HH:mm", Width = S(170), Font = F(10), Margin = P(0, 4, 8, 4) };
    private readonly ListView _preview = Theme.List();
    private readonly Label _previewInfo = Theme.Text("", Muted, maxWidth: 1000);
    private RadioButton _byInterval = null!, _byTimes = null!;
    private NumericUpDown _interval = null!;
    private TextBox _times = null!;
    private VideoFolders _videos = VideoFolders.Scan([], false);
    private List<ExcelRow> _rows = [];
    private List<PlannedPost> _plan = [];
    private bool _fillingChannels;

    private Control BuildPlanPage()
    {
        var page = Page(out var host);

        _setupBar = Line(_setupInfo, Do("Mở Cài đặt", () => ShowPage(PageSettings)));
        page.Controls.Add(_setupBar);
        page.Controls.Add(Section("1. Thư mục video"));
        Columns(_folders, ("Thư mục", -1));
        _folders.Width = S(1000);
        _folders.Height = S(70);
        page.Controls.Add(_folders);
        var sub = Check("Lấy cả thư mục con", _settings.IncludeSubfolders);
        sub.CheckedChanged += (_, _) =>
        {
            _settings.IncludeSubfolders = sub.Checked;
            SaveSettings();
            RefreshFolders();
        };
        page.Controls.Add(Line(Do("Thêm thư mục", AddFolders, true), Do("Bỏ thư mục đang chọn", RemoveFolders), Do("Quét lại", RefreshFolders), sub));
        page.Controls.Add(_folderInfo);

        page.Controls.Add(Section("2. File mapping (Excel)"));
        page.Controls.Add(Theme.Text("Mỗi dòng một bài: video nào, nội dung gì, hashtag nào, page nào, giờ nào, bình luận link nào.", Muted, maxWidth: 1000));
        page.Controls.Add(Line(Do("Chọn file mapping", PickExcel, true), Do("Đọc lại file", () => ReadExcel(_settings.LastExcel)), Do("Tạo file mẫu từ các video này", MakeTemplate)));
        page.Controls.Add(_excelInfo);

        page.Controls.Add(Section("3. Xem lại và bấm OK"));
        Columns(_preview, ("Dòng", 52), ("Video", 180), ("Nội dung và hashtag", -1), ("Page", 170), ("Giờ đăng", 140), ("Bình luận link", 180), ("Kiểm tra", 290));
        _preview.Width = S(1000);
        _preview.Height = S(300);
        _preview.ShowItemToolTips = true;
        page.Controls.Add(_preview);
        page.Controls.Add(_previewInfo);
        var ok = Theme.Button("OK, tự đăng theo lịch", primary: true, big: true);
        ok.Click += (_, _) => Enqueue();
        page.Controls.Add(ok);

        var useDefaults = Check("File không ghi page hoặc giờ: dùng page và giờ chọn ở đây", _settings.UseDefaults);
        useDefaults.Margin = P(0, 18, 0, 4);
        page.Controls.Add(useDefaults);
        page.Controls.Add(BuildDefaults());
        useDefaults.CheckedChanged += (_, _) =>
        {
            _defaults.Visible = _settings.UseDefaults = useDefaults.Checked;
            SaveSettings();
            RefreshPlan();
        };

        // Lists grow with the window.
        host.Resize += (_, _) =>
        {
            var width = Math.Max(S(600), host.ClientSize.Width - S(64));
            _folders.Width = _channels.Width = _preview.Width = width;
            // Keep the OK button in sight without scrolling.
            _preview.Height = Math.Max(S(150), host.ClientSize.Height - S(500));
        };
        return host;
    }

    /// <summary>Page and time for rows that leave them empty (off by default: the file decides).</summary>
    private Control BuildDefaults()
    {
        Columns(_channels, ("Tên", -1), ("Loại", 220));
        _channels.Width = S(1000);
        _channels.Height = S(130);
        _channels.ItemChecked += (_, _) => { if (!_fillingChannels) RefreshPlan(); };
        _defaults.Controls.Add(_channels);

        _start.Value = NextHour();
        _byInterval = Radio("Cách nhau");
        _byTimes = Radio("Theo giờ cố định, mỗi mốc một video:");
        _byInterval.Checked = !_settings.ScheduleByTimes;
        _byTimes.Checked = _settings.ScheduleByTimes;
        _interval = Number(1, 7 * 24 * 60, _settings.IntervalMinutes, 80);
        _times = Input(240, "08:00, 12:00, 20:00");
        _times.Text = _settings.DailyTimes;
        _byInterval.Margin = _byTimes.Margin = P(0, 7, 6, 0);
        _defaults.Controls.Add(Line(Inline("Bắt đầu từ"), _start, _byInterval, _interval, Inline("phút"), _byTimes, _times));
        _start.ValueChanged += (_, _) => RefreshPlan();
        _byInterval.CheckedChanged += (_, _) => RefreshPlan();
        _interval.ValueChanged += (_, _) => RefreshPlan();
        _times.Leave += (_, _) => RefreshPlan();
        _defaults.Controls.Add(Line(
            Do("Gán page đã tick cho dòng đang chọn ở bảng trên", AssignChannels),
            Do("Chọn tất cả dòng", () => { foreach (ListViewItem i in _preview.Items) i.Selected = true; _preview.Focus(); })));
        _defaults.Visible = _settings.UseDefaults;
        return _defaults;
    }

    private static DateTime NextHour() => DateTime.Now.Date.AddHours(DateTime.Now.Hour + 1);

    private void AddFolders()
    {
        using var dialog = new FolderBrowserDialog { Multiselect = true, Description = "Chọn một hoặc nhiều thư mục video", UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _settings.Folders = _settings.Folders.Union(dialog.SelectedPaths, StringComparer.OrdinalIgnoreCase).ToList();
        SaveSettings();
        RefreshFolders();
    }

    private void RemoveFolders()
    {
        foreach (ListViewItem item in _folders.SelectedItems)
        {
            _settings.Folders.Remove(item.Text);
        }

        SaveSettings();
        RefreshFolders();
    }

    private void RefreshFolders()
    {
        _folders.Items.Clear();
        _folders.Items.AddRange(_settings.Folders.Select(f => new ListViewItem(f)).ToArray());
        _videos = VideoFolders.Scan(_settings.Folders, _settings.IncludeSubfolders);
        _folderInfo.Text = string.Join("\n", _videos.Problems.Prepend($"Tìm thấy {_videos.Files.Count} video (.mp4, .mov, .m4v)."));
        _folderInfo.ForeColor = _videos.Problems.Count > 0 ? Red : Muted;
        RefreshPlan();
    }

    private void PickExcel()
    {
        using var dialog = new OpenFileDialog { Filter = "Excel (*.xlsx)|*.xlsx" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            ReadExcel(dialog.FileName);
        }
    }

    private void ReadExcel(string? file)
    {
        if (file is null)
        {
            PickExcel();
            return;
        }

        try
        {
            _rows = ExcelList.Read(file);
            _settings.LastExcel = file;
            SaveSettings();
            _excelInfo.Text = $"{file}: {_rows.Count} dòng.";
        }
        catch (Exception ex)
        {
            _rows = [];
            _excelInfo.Text = "Không đọc được file Excel: " + ex.Message;
        }

        RefreshPlan();
    }

    private void MakeTemplate()
    {
        using var dialog = new SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = "mapping-dang-bai.xlsx" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            ExcelList.WriteTemplate(dialog.FileName, _videos.Files.Select(Path.GetFileNameWithoutExtension)!,
                PostPlanner.Channels(_settings).Select(c => c.Name).ToList());
            Open(dialog.FileName);
        }
        catch (IOException ex)
        {
            Tell("Không ghi được file (có thể đang mở trong Excel): " + ex.Message);
        }
    }

    private void RefreshChannels()
    {
        var ticked = Ticked().Select(c => c.Key).ToHashSet();
        _fillingChannels = true;
        _channels.Items.Clear();
        foreach (var channel in PostPlanner.Channels(_settings))
        {
            _channels.Items.Add(new ListViewItem([channel.Name, KindName(channel.Kind)]) { Tag = channel, Checked = ticked.Contains(channel.Key) });
        }

        _fillingChannels = false;
        RefreshPlan();
    }

    private List<Channel> Ticked() => _channels.CheckedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<Channel>().ToList();

    private void RefreshPlan()
    {
        if (_times is null)
        {
            return; // still building the page
        }

        var problem = "";
        var slots = PostPlanner.ParseTimes(_times.Text, out var invalid);
        if (_settings.UseDefaults && _byTimes.Checked && (slots.Count == 0 || invalid.Count > 0))
        {
            problem = "Các giờ trong ngày chưa đúng, ghi dạng 08:00, 12:00, 20:00. ";
        }

        _plan = PostPlanner.Check(_rows, _videos, PostPlanner.Channels(_settings), _settings.UseDefaults ? Ticked() : null, DateTime.Now,
            _queue.Taken(), c => SetupCheck.Page(_settings, c.Key));
        if (_settings.UseDefaults && problem.Length == 0)
        {
            PostPlanner.AssignTimes(_plan, _start.Value.AddSeconds(-_start.Value.Second), (int)_interval.Value, _byTimes.Checked ? slots : null);
        }

        _preview.BeginUpdate();
        _preview.Items.Clear();
        foreach (var post in _plan)
        {
            var note = post.Error ?? post.Warning ?? "OK";
            var item = new ListViewItem([
                post.Row.RowNumber.ToString(),
                post.Row.Video,
                (post.Row.Content + " " + Names.Hashtags(post.Row.Hashtags)).Trim(),
                string.Join(", ", post.Channels.Select(c => c.Name)),
                post.DueAt?.ToString("HH:mm dd/MM/yyyy") ?? "",
                post.Row.Link ?? "",
                note
            ]) { Tag = post, UseItemStyleForSubItems = false, ToolTipText = note };
            item.SubItems[6].ForeColor = post.Error is not null ? Red : post.Warning is not null ? Yellow : Green;
            _preview.Items.Add(item);
        }

        _preview.EndUpdate();
        var good = _plan.Count(p => p.Error is null);
        _previewInfo.Text = problem + (_plan.Count == 0 ? "Chọn thư mục video và file mapping để xem lại." : $"{good} dòng sẵn sàng, {_plan.Count - good} dòng lỗi (sẽ không đăng).");
        _previewInfo.ForeColor = problem.Length > 0 || good < _plan.Count ? Yellow : Muted;
    }

    private void AssignChannels()
    {
        var ticked = Ticked();
        var selected = _preview.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<PlannedPost>().ToList();
        if (selected.Count == 0 || ticked.Count == 0)
        {
            Tell("Tick page và chọn các dòng trong bảng xem lại (giữ Ctrl hoặc Shift để chọn nhiều dòng).");
            return;
        }

        foreach (var post in selected)
        {
            post.Row.Channels = ticked.Select(c => c.Key).ToList();
        }

        RefreshPlan();
    }

    private void Enqueue()
    {
        RefreshPlan();
        var ready = _plan.Where(p => p is { Error: null, DueAt: not null }).ToList();
        if (ready.Count == 0)
        {
            Tell("Chưa có dòng nào sẵn sàng. Xem cột Kiểm tra.");
            return;
        }

        var pages = ready.SelectMany(p => p.Channels).Where(c => c.Kind == ChannelKind.Fanpage).ToList();
        if (!Ask($"{ready.Count} dòng sẵn sàng" + (ready.Count < _plan.Count ? $", {_plan.Count - ready.Count} dòng lỗi bị bỏ qua" : "") + $".\n\n{pages.Count} bài sẽ TỰ ĐĂNG công khai lên {pages.Distinct().Count()} fanpage, đúng giờ trong file" +
                 (ready.Sum(p => p.Channels.Count) - pages.Count is > 0 and var byHand ? $", {byHand} bài đăng tay" : "") +
                 $".\nTừ {ready.Min(p => p.DueAt):HH:mm dd/MM/yyyy} đến {ready.Max(p => p.DueAt):HH:mm dd/MM/yyyy}." +
                 (_settings.Paused ? "\n\nHàng chờ đang tạm dừng: bấm \"Chạy tiếp\" để bắt đầu đăng." : "")))
        {
            return;
        }

        var (added, skipped) = _queue.Add(ready.Select(p => PostPlanner.ToJob(p, _settings)));
        _settings.ScheduleByTimes = _byTimes.Checked;
        _settings.IntervalMinutes = (int)_interval.Value;
        _settings.DailyTimes = _times.Text;
        SaveSettings();
        _log.Report($"Đã đưa {added} bài vào hàng chờ" + (skipped > 0 ? $", bỏ qua {skipped} bài vì video đó đã có trong hàng chờ của cùng nơi đăng." : "."));
        _rows = [];
        _excelInfo.Text = "Đã xếp lịch. Chọn file mapping khác, hoặc bấm \"Đọc lại file\" khi file có dòng mới.";
        RefreshPlan();
        ShowPage(PageQueue);
    }
}
