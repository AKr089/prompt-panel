using System.IO;
using System.Text.Json;
using PromptPanel.Models;

namespace PromptPanel.Services;

/// <summary>设置读写；首次运行写入默认的 per-app 适配表。</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public AppSettings Current { get; private set; } = new();

    public void Load()
    {
        AppPaths.EnsureDirectories();
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var json = File.ReadAllText(AppPaths.SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null) Current = loaded;
            }
        }
        catch (Exception ex)
        {
            Log.Write("settings load failed: " + ex.Message);
        }

        // 补齐默认适配表（用户自定义过的条目不覆盖）
        foreach (var (process, profile) in AppSettings.CreateDefaultProfiles())
        {
            if (!Current.AppProfiles.ContainsKey(process))
                Current.AppProfiles[process] = profile;
        }

        Migrate();

        Log.Enabled = Current.LogEnabled;
        Save();
    }

    /// <summary>
    /// 配置版本迁移。v1 → v2：剪贴板还原延迟整体调大。
    /// 旧默认值（300 / 600 / 800ms）在异步读剪贴板的目标上会吞掉粘贴内容。
    /// 只在版本号落后时执行一次，用户之后手动调过的值不会被反复覆盖。
    /// </summary>
    private void Migrate()
    {
        if (Current.Version >= 2) return;

        foreach (var profile in Current.AppProfiles.Values)
        {
            profile.RestoreDelayMs = profile.RestoreDelayMs switch
            {
                <= 300 => 900,
                <= 800 => 1500,
                _ => profile.RestoreDelayMs
            };
        }

        Current.Version = 2;
        Log.Write("settings migrated to v2: clipboard restore delay raised");
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureDirectories();
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            var temp = AppPaths.SettingsFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, AppPaths.SettingsFile, true);
        }
        catch (Exception ex)
        {
            Log.Write("settings save failed: " + ex.Message);
        }
    }
}
