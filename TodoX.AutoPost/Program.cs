using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using TodoX.AutoPost;
using TodoX.AutoPost.App;
using TodoX.ReupVideo;
using TodoX.ReupVideo.Core;

// After a self-update: wait for the old copy to close (it holds the single-instance lock), remove the old file.
AppUpdater.FinishUpdate(args);

var home = Environment.GetEnvironmentVariable("TODOX_AUTOPOST_HOME");
var paths = new AppPaths(string.IsNullOrWhiteSpace(home)
    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TodoX", "AutoPost")
    : home);

// Two copies on the same data would post every video twice.
var lockName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.Root.ToLowerInvariant())))[..16];
using var single = new Mutex(true, $@"Local\TodoX.AutoPost.{lockName}", out var first);
if (!first)
{
    MessageBox.Show("todoX AutoPost đang chạy (xem biểu tượng todoX ở khay hệ thống, góc phải thanh Taskbar).",
        MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
    return;
}

var vi = CultureInfo.GetCultureInfo("vi-VN");
CultureInfo.DefaultThreadCurrentCulture = vi;
CultureInfo.CurrentCulture = vi;

var log = new DayLog(paths.LogsDir);
Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
Application.ThreadException += (_, e) =>
{
    log.Report("LỖI KHÔNG MONG MUỐN: " + e.Exception);
    MessageBox.Show("Có lỗi không mong muốn: " + e.Exception.Message + "\n\nChi tiết nằm trong nhật ký (Cài đặt → Hệ thống).",
        MainForm.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
};
AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Report("LỖI NGHIÊM TRỌNG: " + e.ExceptionObject);

// "Khởi động cùng Windows" must point at this exe: its name changes with every update.
try
{
    if (Startup.Enabled)
    {
        Startup.Enabled = true;
    }
}
catch (Exception ex)
{
    log.Report("Không cập nhật được mục khởi động cùng Windows: " + ex.Message);
}

ApplicationConfiguration.Initialize();
Application.Run(new MainForm(paths, log, args.Contains("--minimized", StringComparer.OrdinalIgnoreCase)));
