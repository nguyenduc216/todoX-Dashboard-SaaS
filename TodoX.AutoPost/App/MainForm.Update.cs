using System.Drawing;
using System.Windows.Forms;
using TodoX.ReupVideo.Core;
using static TodoX.ReupVideo.App.Theme;
using Theme = TodoX.ReupVideo.App.Theme;

namespace TodoX.AutoPost.App;

/// <summary>
/// Self-update from todox.vn, same way as ReupVideo: checked shortly after start and every 6 hours, downloaded in the
/// background, installed when nothing is being posted. The queue is on disk, so the restarted app carries on.
/// </summary>
public sealed partial class MainForm
{
    private static readonly UpdateChannel UpdateSource = new("autopost", "todoX-AutoPost");
    /// <summary>With the window open, the user gets this long to press "Để sau".</summary>
    private static readonly TimeSpan Notice = TimeSpan.FromMinutes(2);

    private readonly Panel _updateBar = new() { Dock = DockStyle.Top, Visible = false, BackColor = ColorTranslator.FromHtml("#2A2210"), Height = S(46) };
    private readonly Label _updateText = new() { AutoSize = true, ForeColor = Note, Font = F(10), Margin = P(0, 12, 14, 0) };
    private readonly Label _updateState = Theme.Text($"Phiên bản đang dùng: {Version}.", Muted);
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 20_000 };
    private AppUpdater _updater = null!;
    private UpdateInfo? _update;
    private string? _updateFile;
    private DateTime? _installAt;
    private DateTime _nextUpdateCheck = DateTime.Now;
    private bool _checkingUpdate, _installing;

    private void SetupUpdater()
    {
        _updater = new AppUpdater(_paths, _http, typeof(MainForm).Assembly.GetName().Version ?? new Version(0, 0), UpdateSource);
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = P(16, 0, 16, 0), WrapContents = false };
        var now = DoAsync("Cập nhật ngay", UpdateNowAsync, true);
        now.Margin = P(0, 5, 8, 0);
        var later = Do("Để sau", () =>
        {
            _updateBar.Visible = false;
            _installAt = null; // installed when the window is hidden, or announced again at the next check
        });
        later.Margin = P(0, 5, 0, 0);
        flow.Controls.AddRange([_updateText, now, later]);
        _updateBar.Controls.Add(flow);
        Controls.Add(_updateBar);
        _updateBar.BringToFront();
        _content.BringToFront(); // fills what the bar leaves

        _updateTimer.Tick += async (_, _) =>
        {
            if (DateTime.Now >= _nextUpdateCheck)
            {
                try
                {
                    await CheckForUpdateAsync(download: _settings.AutoUpdate);
                }
                catch (Exception ex)
                {
                    _updateState.Text = "Không kiểm tra được bản mới: " + ex.Message;
                }
            }

            TryInstallQuietly();
        };
        _updateTimer.Start();
    }

    /// <summary>Returns false when this is the newest version.</summary>
    private async Task<bool> CheckForUpdateAsync(bool download)
    {
        if (_checkingUpdate)
        {
            return _update is not null;
        }

        _checkingUpdate = true;
        _nextUpdateCheck = DateTime.Now + AppUpdater.CheckEvery;
        try
        {
            if (await _updater.CheckAsync(CancellationToken.None) is not { } info)
            {
                _updateState.Text = $"Chưa có bản mới hơn {Version} (kiểm tra lúc {DateTime.Now:HH:mm dd/MM}).";
                return false;
            }

            var version = info.Version.ToString(3);
            if (!download)
            {
                _update = info;
                Announce($"Có phiên bản mới {version} (bạn đang dùng {Version}).");
                return true;
            }

            _updateState.Text = $"Đang tải phiên bản {version}...";
            var file = await _updater.DownloadAsync(info, CancellationToken.None);
            (_update, _updateFile) = (info, file);
            _installAt = DateTime.Now + Notice;
            _updateState.Text = $"Đã tải phiên bản {version}, sẽ cài khi không có bài đang đăng.";
            _log.Report(_updateState.Text);
            Announce(_settings.AutoUpdate
                ? $"Phiên bản {version} đã sẵn sàng. App tự khởi động lại để cập nhật lúc {_installAt:HH:mm}, lịch đăng giữ nguyên."
                : $"Phiên bản {version} đã sẵn sàng.");
            return true;
        }
        finally
        {
            _checkingUpdate = false;
        }
    }

    private void Announce(string text)
    {
        _updateText.Text = text;
        _updateBar.Visible = true;
    }

    private async Task UpdateNowAsync()
    {
        if (_updateFile is null && !await CheckForUpdateAsync(download: true))
        {
            Tell($"Chưa có bản mới hơn {Version}.");
            return;
        }

        if (_updateFile is null)
        {
            Tell("Bản mới đang được tải về, app sẽ báo khi xong.");
        }
        else if (Busy)
        {
            Tell("Đang đăng dở một bài. Đợi xong rồi bấm lại.");
        }
        else
        {
            Install();
        }
    }

    private bool Busy => _ticking || _runner.IsRunning;

    private void TryInstallQuietly()
    {
        if (_settings.AutoUpdate && _updateFile is not null && !Busy && (!Visible || DateTime.Now >= _installAt))
        {
            Install();
        }
    }

    private void Install()
    {
        if (_installing)
        {
            return;
        }

        _installing = true; // no post starts from here on
        try
        {
            _log.Report($"Cập nhật lên phiên bản {_update!.Version.ToString(3)} và khởi động lại.");
            SaveSettings();
            AppUpdater.ApplyAndRestart(_updateFile!, _update.FileName, startMinimized: !Visible, UpdateSource);
            _exiting = true;
            Close();
        }
        catch (Exception ex)
        {
            _installing = false;
            _updateFile = null; // tried again at the next check
            _updateState.Text = "Không cài được bản mới: " + ex.Message;
            _log.Report(_updateState.Text);
            Announce(_updateState.Text + " Có thể tải tay tại todox.vn/autopost.");
        }
    }

    private void AddUpdateSection(FlowLayoutPanel page)
    {
        page.Controls.Add(Section("Cập nhật phiên bản"));
        var auto = Check("Tự động cập nhật khi có phiên bản mới", _settings.AutoUpdate);
        auto.CheckedChanged += (_, _) => { _settings.AutoUpdate = auto.Checked; SaveSettings(); };
        page.Controls.Add(auto);
        page.Controls.Add(_updateState);
        page.Controls.Add(Line(DoAsync("Kiểm tra và cập nhật ngay", UpdateNowAsync), Do("Mở trang tải app", () => Open("https://todox.vn/autopost"))));
    }
}
