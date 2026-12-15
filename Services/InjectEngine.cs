using System.Windows.Automation;
using PromptPanel.Models;

namespace PromptPanel.Services;

public sealed class InjectResult
{
    public bool Success { get; init; }
    public string Strategy { get; init; } = string.Empty;
    public string? Error { get; init; }

    public static InjectResult Ok(string strategy) => new() { Success = true, Strategy = strategy };
    public static InjectResult Fail(string error) => new() { Success = false, Error = error };
}

/// <summary>写入引擎（设计文档 §5）：三级降级 + 目标校验 + 剪贴板保护。</summary>
public sealed class InjectEngine
{
    private readonly SettingsStore _settings;

    public InjectEngine(SettingsStore settings) => _settings = settings;

    /// <summary>
    /// 在独立的 STA 后台线程上执行注入。
    /// 剪贴板 API 必须在 STA 线程上调用；而逐字键入兜底会按字符 sleep，
    /// 放在 UI 线程上会让托盘和面板在写入期间完全失去响应。
    /// </summary>
    public Task<InjectResult> InjectAsync(TargetSnapshot snapshot, string text)
    {
        var tcs = new TaskCompletionSource<InjectResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                tcs.TrySetResult(Inject(snapshot, text));
            }
            catch (Exception ex)
            {
                Log.Write("inject crashed: " + ex.Message);
                tcs.TrySetResult(InjectResult.Fail("写入异常：" + ex.Message));
            }
        })
        {
            IsBackground = true,
            Name = "PromptPanel.Inject"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return tcs.Task;
    }

    public InjectResult Inject(TargetSnapshot snapshot, string text)
    {
        if (!snapshot.IsValid)
            return InjectResult.Fail("未检测到目标窗口");

        if (snapshot.IsPassword)
        {
            Log.Write("inject refused: password field");
            return InjectResult.Fail("目标是密码输入框，已拒绝写入");
        }

        if (string.IsNullOrEmpty(text))
            return InjectResult.Fail("prompt 内容为空");

        // R11：写入前确认目标仍是快照窗口，防止用户中途切窗口导致写错地方
        if (Native.GetForegroundWindow() != snapshot.Hwnd)
        {
            if (!FocusRestorer.Restore(snapshot.Hwnd))
            {
                Log.Write("inject aborted: foreground changed and restore failed");
                return InjectResult.Fail("目标窗口已切换，已取消写入");
            }
            Thread.Sleep(80);
        }

        var profile = _settings.Current.ResolveProfile(snapshot.ProcessName);
        var order = BuildOrder(profile.Strategy);

        string? lastError = null;
        foreach (var strategy in order)
        {
            var (ok, error) = strategy switch
            {
                InjectStrategy.ClipboardPaste => TryClipboardPaste(text, profile),
                InjectStrategy.TypeUnicode => TryType(text, profile),
                _ => (false, (string?)null)
            };

            if (ok)
            {
                Log.Write($"inject OK via {strategy} into {snapshot.ProcessName}");
                return InjectResult.Ok(strategy.ToString());
            }

            lastError = error;
            Log.Write($"inject {strategy} failed: {error ?? "n/a"}");
        }

        // 全部失败：内容留在剪贴板，交给用户手动粘贴
        try
        {
            ClipboardGuard.TrySetText(text, out _);
        }
        catch
        {
            // ignore
        }

        return InjectResult.Fail(lastError ?? "写入失败，已复制到剪贴板，请手动粘贴");
    }

    private static InjectStrategy[] BuildOrder(InjectStrategy configured) => configured switch
    {
        // UIA 直写暂未实现（托管 TextPatternRange 不暴露 InsertText，需要 COM 互操作），
        // 因此 UiaInsert / Auto 都先走剪贴板通道。
        InjectStrategy.UiaInsert => new[] { InjectStrategy.ClipboardPaste, InjectStrategy.TypeUnicode },
        InjectStrategy.ClipboardPaste => new[] { InjectStrategy.ClipboardPaste, InjectStrategy.TypeUnicode },
        InjectStrategy.TypeUnicode => new[] { InjectStrategy.TypeUnicode },
        _ => new[] { InjectStrategy.ClipboardPaste, InjectStrategy.TypeUnicode }
    };

    private (bool Ok, string? Error) TryClipboardPaste(string text, AppProfile profile)
    {
        ClipboardGuard? guard = null;
        if (_settings.Current.Inject.RestoreClipboard)
            guard = ClipboardGuard.Capture();

        if (!ClipboardGuard.TrySetText(text, out var error))
            return (false, "写入剪贴板失败：" + error);

        Thread.Sleep(30);
        Native.SendCtrlV();
        guard?.RestoreAfter(profile.RestoreDelayMs, text);
        return (true, null);
    }

    private static (bool Ok, string? Error) TryType(string text, AppProfile profile)
    {
        try
        {
            Native.SendUnicodeText(text, profile.KeyDelayMs);
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
