using Microsoft.Win32;

namespace TodoX.AutoPost;

/// <summary>One log file per day; the newest line is also shown in the window.</summary>
public sealed class DayLog(string folder) : IProgress<string>
{
    private readonly object _gate = new();

    public event Action<string>? Line;

    public void Report(string value)
    {
        var line = $"{DateTime.Now:HH:mm:ss}  {value}";
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd}.log"), line + Environment.NewLine);
            }
        }
        catch (IOException)
        {
            // a full disk must not stop posting
        }

        Line?.Invoke(line);
    }
}

/// <summary>"Khởi động cùng Windows" for the current user, minimized to the tray.</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "TodoXAutoPost";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value)
            {
                key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
    }
}

/// <summary>Stops Windows from going to sleep by itself (closing the lid still does).</summary>
internal static class Awake
{
    private const uint Continuous = 0x80000000, SystemRequired = 0x1;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>Call from the window's thread: Windows ties the request to the thread.</summary>
    public static void Keep(bool on) => SetThreadExecutionState(on ? Continuous | SystemRequired : Continuous);
}
