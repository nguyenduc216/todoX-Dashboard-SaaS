using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using TodoX.ReupVideo;
using TodoX.ReupVideo.Core;
using TodoX.ReupVideo.Facebook;
using TodoX.ReupVideo.Storage;
using static TodoX.ReupVideo.App.Theme;
using Theme = TodoX.ReupVideo.App.Theme;

namespace TodoX.AutoPost.App;

/// <summary>
/// todoX AutoPost window: Lên lịch (folders + Excel → preview → queue), Hàng chờ (what is planned, posted, failed,
/// waiting to be posted by hand) and Cài đặt. Closing it keeps the app in the tray so the schedule goes on.
/// </summary>
public sealed partial class MainForm : Form
{
    public const string AppName = "todoX AutoPost";
    private const int PagePlan = 0, PageQueue = 1, PageSettings = 2;

    private readonly AppPaths _paths;
    private readonly DayLog _log;
    private readonly string _settingsFile;
    private readonly AutoPostSettings _settings;
    private readonly PostQueue _queue;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(30) };
    private readonly FacebookClient _facebook;
    private readonly FanpageApi _api;
    private readonly TokenKeeper _tokens;
    private readonly PostRunner _runner;
    private readonly CancellationTokenSource _stop = new();

    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Ground };
    private readonly FlowLayoutPanel _sidebar = new() { Dock = DockStyle.Left, BackColor = Surface, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly List<(Button Button, Control Page)> _nav = [];
    private readonly Label _activity = new() { Dock = DockStyle.Fill, ForeColor = Muted, Font = F(9.5f), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly NotifyIcon _tray = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 10_000 };
    private readonly System.Windows.Forms.Timer _repaint = new() { Interval = 400 };
    private readonly bool _startMinimized;
    private DateTime _lastTick = DateTime.Now;
    private bool _queueDirty, _exiting, _trayHintShown, _ticking;

    public static string Version => typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public MainForm(AppPaths paths, DayLog log, bool startMinimized)
    {
        _paths = paths;
        _log = log;
        _startMinimized = startMinimized;
        _settingsFile = paths.SettingsFile;
        _settings = AutoPostSettings.Load(_settingsFile);
        _queue = PostQueue.Load(Path.Combine(paths.Root, "queue.json"));
        _facebook = new FacebookClient(_http);
        _api = new FanpageApi(_http);
        _tokens = new TokenKeeper(_facebook, TokenHistory.Load(paths.TokenHistoryFile));
        _runner = new PostRunner(_queue, _settings, _api, _log);

        Text = AppName;
        Icon = AppIcon();
        BackColor = Ground;
        ForeColor = Ink;
        Font = F(9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        var screen = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(S(1100), S(780));
        ClientSize = new Size(Math.Min(S(1240), screen.Width - S(40)), Math.Min(S(820), screen.Height - S(40)));
        MinimumSize = new Size(Math.Min(S(900), screen.Width), Math.Min(S(600), screen.Height));
        WindowState = FormWindowState.Maximized;

        _sidebar.Width = S(230);
        _sidebar.Padding = P(14, 18, 14, 14);
        Controls.Add(_content);
        Controls.Add(_sidebar);
        Controls.Add(BuildHeader());
        Controls.Add(BuildStatusBar());
        AddPage("Lên lịch", BuildPlanPage());
        AddPage("Hàng chờ", BuildQueuePage());
        AddPage("Cài đặt", BuildSettingsPage());
        AddGuideButton();
        ShowPage(PagePlan);
        SetupTray();

        _log.Line += line => OnUi(() => _activity.Text = line);
        _queue.Changed += () => _queueDirty = true;
        _runner.ManualDue += (job, target) => OnUi(() => _tray.ShowBalloonTip(10_000, "Đến giờ đăng: " + target.Name,
            $"{job.Title}. Mở Hàng chờ → \"Mở để đăng tay\".", ToolTipIcon.Info));
        _repaint.Tick += (_, _) =>
        {
            if (_queueDirty)
            {
                _queueDirty = false;
                RefreshQueue();
            }
        };
        _timer.Tick += async (_, _) => await TickAsync();

        ReportMissed();
        RefreshSetup();
        RefreshChannels();
        RefreshFolders();
        RefreshPages();
        RefreshQueue();
        SetupUpdater();
        _repaint.Start();
        _timer.Start();
        _log.Report($"{AppName} {Version} sẵn sàng.");
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startMinimized && !IsHandleCreated)
        {
            CreateHandle();
            value = false;
        }

        base.SetVisibleCore(value);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowBalloonTip(5000, AppName + " vẫn đang chạy", "App vẫn đăng bài theo lịch. Muốn tắt hẳn: chuột phải biểu tượng → Thoát.", ToolTipIcon.Info);
            }

            return;
        }

        _timer.Stop();
        _stop.Cancel();
        _tray.Visible = false;
        SaveSettings();
        base.OnFormClosing(e);
    }

    // ------------------------------------------------------------------ schedule

    private async Task TickAsync()
    {
        if (_ticking || _installing)
        {
            return;
        }

        _ticking = true;
        try
        {
            if (DateTime.Now - _lastTick > TimeSpan.FromMinutes(10))
            {
                ReportMissed(); // the computer was asleep
            }

            var expired = _settings.Facebook.FacebookPages.Count(p => p.TokenExpired);
            await Task.Run(() => _runner.TickAsync(_stop.Token));
            if (_settings.Facebook.FacebookPages.Count(p => p.TokenExpired) != expired)
            {
                PagesChanged();
                _tray.ShowBalloonTip(8000, AppName, "Có fanpage hết hạn token. Mở Cài đặt → Fanpage để cập nhật.", ToolTipIcon.Warning);
            }

            if (TokenKeeper.IsDue(_settings.Facebook, DateTime.Now))
            {
                await CheckTokensAsync(null);
            }
        }
        catch (Exception ex)
        {
            _log.Report("Lỗi: " + ex.Message);
        }
        finally
        {
            _lastTick = DateTime.Now;
            _ticking = false;
            TryInstallQuietly();
            Awake.Keep(_settings.KeepAwake && !_settings.Paused && _queue.HasWork);
        }
    }

    private void ReportMissed()
    {
        var missed = _queue.MarkMissed(DateTime.Now, TimeSpan.FromHours(_settings.LateLimitHours));
        if (missed > 0)
        {
            _log.Report($"{missed} bài quá giờ hơn {_settings.LateLimitHours} giờ vì app không chạy. Chọn trong Hàng chờ rồi bấm \"Đăng lại\" nếu vẫn muốn đăng.");
        }
    }

    // ------------------------------------------------------------------ shell

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = S(78), BackColor = Ground, Padding = P(20, 12, 20, 8) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        if (Logo() is { } logo)
        {
            flow.Controls.Add(new PictureBox { Image = logo, SizeMode = PictureBoxSizeMode.Zoom, Width = S(140), Height = S(52), Margin = P(0, 0, 16, 0) });
        }

        var titles = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        titles.Controls.Add(new Label { Text = "AutoPost", Font = new Font("Segoe UI Semibold", 18), ForeColor = Ink, AutoSize = true, Margin = Padding.Empty });
        titles.Controls.Add(new Label { Text = "TODO EXCELLENCE · Đăng video hẹn giờ · Fanpage, Shopee, Facebook", ForeColor = Yellow, AutoSize = true, Font = F(9, FontStyle.Bold), Margin = Padding.Empty });
        flow.Controls.Add(titles);
        header.Controls.Add(flow);
        return header;
    }

    private Control BuildStatusBar()
    {
        var bar = new Panel { Dock = DockStyle.Bottom, Height = S(36), BackColor = Surface, Padding = P(16, 0, 16, 0) };
        bar.Controls.Add(_activity);
        bar.Controls.Add(new Label
        {
            Text = $"Hotline 0366 699 961 · todox.vn · {AppName} {Version}", AutoSize = true, Dock = DockStyle.Right,
            ForeColor = Muted, Font = F(9), Padding = P(12, 10, 0, 0)
        });
        return bar;
    }

    private void AddPage(string title, Control page)
    {
        var index = _nav.Count;
        var button = new Button
        {
            Text = title, Width = S(202), Height = S(52), FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
            Padding = P(16, 0, 0, 0), Cursor = Cursors.Hand, Margin = P(0, 0, 0, 6), UseMnemonic = false
        };
        button.FlatAppearance.BorderSize = 0;
        button.Click += (_, _) => ShowPage(index);
        _sidebar.Controls.Add(button);
        page.Dock = DockStyle.Fill;
        _content.Controls.Add(page);
        _nav.Add((button, page));
    }

    private void AddGuideButton()
    {
        var guide = Do("?  Hướng dẫn từng bước", () => OpenGuide(_settings.Facebook.FacebookPages.Count == 0 ? Guide.Facebook : Guide.App));
        guide.AutoSize = false;
        guide.Size = new Size(S(202), S(42));
        guide.Margin = P(0, 14, 0, 0);
        _sidebar.Controls.Add(guide);
    }

    private void OpenGuide(string page)
    {
        try
        {
            Open(Guide.Extract(Path.Combine(_paths.Root, "huong-dan"), page));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Tell("Không mở được hướng dẫn: " + ex.Message);
        }
    }

    private void ShowPage(int index)
    {
        for (var i = 0; i < _nav.Count; i++)
        {
            var active = i == index;
            _nav[i].Page.Visible = active;
            _nav[i].Button.BackColor = active ? Yellow : Surface;
            _nav[i].Button.ForeColor = active ? Ground : Ink;
            _nav[i].Button.Font = F(12, active ? FontStyle.Bold : FontStyle.Regular);
        }
    }

    private void SetupTray()
    {
        _tray.Icon = AppIcon();
        _tray.Text = AppName;
        _tray.Visible = true;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở " + AppName, null, (_, _) => ShowWindow());
        menu.Items.Add("Thoát " + AppName, null, (_, _) =>
        {
            if (_runner.IsRunning && !Ask("Có thể đang đăng dở một bài. Thoát bây giờ thì bạn phải tự xem bài đó đã lên trang chưa. Vẫn thoát?"))
            {
                return;
            }

            _exiting = true;
            Close();
        });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) =>
        {
            ShowWindow();
            ShowPage(PageQueue);
        };
    }

    private void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Maximized;
        }

        Activate();
    }

    // ------------------------------------------------------------------ helpers

    private void SaveSettings()
    {
        try
        {
            _settings.Save(_settingsFile);
        }
        catch (IOException ex)
        {
            _log.Report("Không lưu được cài đặt: " + ex.Message);
        }
    }

    private void OnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    private static Button Do(string text, Action action, bool primary = false)
    {
        var button = Theme.Button(text, primary);
        button.Click += (_, _) => action();
        return button;
    }

    private Button DoAsync(string text, Func<Task> action, bool primary = false)
    {
        var button = Theme.Button(text, primary);
        button.Click += async (_, _) =>
        {
            button.Enabled = false;
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                Tell(ex.Message);
            }
            finally
            {
                button.Enabled = true;
            }
        };
        return button;
    }

    private static FlowLayoutPanel Line(params Control[] controls)
    {
        var row = Row();
        row.MaximumSize = new Size(S(1100), 0);
        row.Controls.AddRange(controls);
        return row;
    }

    private void Tell(string text) => MessageBox.Show(this, text, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);

    private bool Ask(string text) => MessageBox.Show(this, text, AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Tell("Không mở được: " + ex.Message);
        }
    }

    private static string KindName(ChannelKind kind) => kind switch
    {
        ChannelKind.Fanpage => "Fanpage",
        ChannelKind.Shopee => "Shopee (đăng tay)",
        _ => "Facebook cá nhân (đăng tay)"
    };
}
