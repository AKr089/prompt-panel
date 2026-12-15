namespace PromptPanel.Services;

/// <summary>焦点归还（设计文档 §7.2）。仅键盘模式需要。</summary>
public static class FocusRestorer
{
    public static bool Restore(IntPtr target)
    {
        if (target == IntPtr.Zero) return false;
        if (Native.GetForegroundWindow() == target) return true;

        // 1) 挂到目标线程再切前台
        var currentThread = Native.GetCurrentThreadId();
        var targetThread = Native.GetWindowThreadProcessId(target, out _);
        var attached = false;
        try
        {
            attached = Native.AttachThreadInput(currentThread, targetThread, true);
            Native.SetForegroundWindow(target);
        }
        finally
        {
            if (attached) Native.AttachThreadInput(currentThread, targetThread, false);
        }

        if (Native.GetForegroundWindow() == target)
        {
            Log.Write("focus restored (attach)");
            return true;
        }

        // 2) Alt 键技巧：模拟一次 Alt 按下松开后再试
        Native.SendAltTap();
        Thread.Sleep(30);
        Native.SetForegroundWindow(target);

        var ok = Native.GetForegroundWindow() == target;
        Log.Write(ok ? "focus restored (alt trick)" : "focus restore FAILED");
        return ok;
    }

    /// <summary>把本进程窗口提到前台（面板进入键盘模式时使用）。</summary>
    public static bool BringToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (Native.GetForegroundWindow() == hwnd) return true;

        Native.SetForegroundWindow(hwnd);
        if (Native.GetForegroundWindow() == hwnd) return true;

        var currentThread = Native.GetCurrentThreadId();
        var fgThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
        var attached = false;
        try
        {
            attached = Native.AttachThreadInput(currentThread, fgThread, true);
            Native.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) Native.AttachThreadInput(currentThread, fgThread, false);
        }

        var ok = Native.GetForegroundWindow() == hwnd;
        Log.Write(ok ? "panel activated" : "panel activate FAILED");
        return ok;
    }
}
