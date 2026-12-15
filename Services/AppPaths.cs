using System.IO;

namespace PromptPanel.Services;

internal static class AppPaths
{
    /// <summary>
    /// 数据根目录。默认是 %APPDATA%\PromptPanel；
    /// 设置环境变量 PROMPTPANEL_HOME 可改到别处（便携使用 / 隔离测试用）。
    /// </summary>
    public static string Root { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        var overrideDir = Environment.GetEnvironmentVariable("PROMPTPANEL_HOME");
        if (!string.IsNullOrWhiteSpace(overrideDir)) return overrideDir.Trim();

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PromptPanel");
    }

    public static string LibraryFile => Path.Combine(Root, "library.json");
    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string BackupDir => Path.Combine(Root, "backups");
    public static string TrashDir => Path.Combine(Root, "trash");
    public static string LogDir => Path.Combine(Root, "logs");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(BackupDir);
        Directory.CreateDirectory(TrashDir);
        Directory.CreateDirectory(LogDir);
    }
}

/// <summary>
/// 极简文件日志。只记录操作与结果，不记录 prompt 正文（避免敏感内容落盘）。
/// </summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static bool Enabled { get; set; } = true;

    public static void Write(string message)
    {
        if (!Enabled) return;
        try
        {
            AppPaths.EnsureDirectories();
            var file = Path.Combine(AppPaths.LogDir, $"app-{DateTime.Now:yyyyMMdd}.log");
            var line = $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}";
            lock (Gate) File.AppendAllText(file, line);
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }
}
