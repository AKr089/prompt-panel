using System.IO;
using Microsoft.Win32;

namespace PromptPanel.Services;

/// <summary>开机自启（当前用户 Run 键，无需管理员权限）。</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PromptPanel";

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key == null) return;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;

                // 通过 `dotnet run` 启动时 ProcessPath 是 dotnet.exe，写进自启项会导致开机启动失败
                if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileNameWithoutExtension(exe)
                        .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Write("autostart skipped: not running from a standalone exe");
                    return;
                }

                key.SetValue(ValueName, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }

            Log.Write($"autostart {(enabled ? "enabled" : "disabled")}");
        }
        catch (Exception ex)
        {
            Log.Write("autostart failed: " + ex.Message);
        }
    }
}
