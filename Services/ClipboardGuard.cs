using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;
using DataObject = System.Windows.DataObject;

namespace PromptPanel.Services;

/// <summary>
/// 剪贴板保护（设计文档 §5.2）：写入前备份，粘贴后延迟还原。
/// 若原剪贴板含无法备份的格式，则放弃还原，避免用户数据丢失。
/// </summary>
internal sealed class ClipboardGuard
{
    private readonly List<(string Format, object Data)> _items = new();

    public bool CanRestore { get; private set; }

    public static ClipboardGuard Capture()
    {
        var guard = new ClipboardGuard();
        try
        {
            var data = Clipboard.GetDataObject();
            if (data == null)
            {
                guard.CanRestore = true; // 原剪贴板为空，还原即清空
                return guard;
            }

            foreach (var format in data.GetFormats())
            {
                object? value;
                try
                {
                    value = data.GetData(format, true);
                }
                catch
                {
                    guard.CanRestore = false;
                    return guard;
                }

                if (value == null) continue;

                if (value is string or byte[] or MemoryStream or StringCollection
                    or System.Drawing.Image or BitmapSource)
                {
                    guard._items.Add((format, value));
                }
                else
                {
                    guard.CanRestore = false;
                    Log.Write($"clipboard: unsupported format '{format}' ({value.GetType().Name}), restore disabled");
                    return guard;
                }
            }

            guard.CanRestore = true;
        }
        catch (Exception ex)
        {
            guard.CanRestore = false;
            Log.Write("clipboard capture failed: " + ex.Message);
        }

        return guard;
    }

    public void RestoreAfter(int delayMs, string injectedText)
    {
        if (!CanRestore)
        {
            Log.Write("clipboard restore skipped");
            return;
        }

        // 下限保护：还原太早会把目标还没读走的剪贴板内容换掉，表现为「粘了个空」
        var delay = Math.Max(600, delayMs);
        var dispatcher = Application.Current?.Dispatcher;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay).ConfigureAwait(false);
                dispatcher?.Invoke(() => RestoreNow(injectedText));
            }
            catch (Exception ex)
            {
                Log.Write("clipboard restore scheduling failed: " + ex.Message);
            }
        });
    }

    private void RestoreNow(string injectedText)
    {
        try
        {
            // 用户期间可能已复制了新内容，此时不应覆盖
            if (Clipboard.ContainsText() && Clipboard.GetText() == injectedText)
            {
                if (_items.Count == 0)
                {
                    Clipboard.Clear();
                }
                else
                {
                    var data = new DataObject();
                    foreach (var (format, value) in _items)
                        data.SetData(format, value);
                    Clipboard.SetDataObject(data, true);
                }
                Log.Write("clipboard restored");
            }
            else
            {
                Log.Write("clipboard changed by user, restore skipped");
            }
        }
        catch (Exception ex)
        {
            Log.Write("clipboard restore failed: " + ex.Message);
        }
    }

    /// <summary>带重试地写入纯文本（剪贴板可能被其他程序短暂占用）。</summary>
    public static bool TrySetText(string text, out string? error)
    {
        error = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Thread.Sleep(60);
            }
        }
        return false;
    }

    public static string SafeGetText()
    {
        try
        {
            return Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }
}
