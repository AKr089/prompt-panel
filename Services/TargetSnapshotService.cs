using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using PromptPanel.Models;

namespace PromptPanel.Services;

/// <summary>面板弹出瞬间对目标窗口做的快照（设计文档 §7.1）。</summary>
public sealed class TargetSnapshot
{
    public IntPtr Hwnd { get; set; }
    public string ProcessName { get; set; } = string.Empty;
    public uint ProcessId { get; set; }
    public IntPtr FocusHwnd { get; set; }
    public bool IsPassword { get; set; }
    public string? Selection { get; set; }
    public Rect WindowRect { get; set; }
    public Rect WorkArea { get; set; }
    public IntPtr Monitor { get; set; }
    public DateTime CapturedAt { get; set; } = DateTime.Now;

    public bool IsValid => Hwnd != IntPtr.Zero;
}

public static class TargetSnapshotService
{
    public static TargetSnapshot Capture()
    {
        var snap = new TargetSnapshot { Hwnd = Native.GetForegroundWindow() };
        if (!snap.IsValid)
        {
            Log.Write("snapshot: no foreground window");
            return snap;
        }

        var threadId = Native.GetWindowThreadProcessId(snap.Hwnd, out var pid);
        snap.ProcessId = pid;
        try
        {
            snap.ProcessName = Process.GetProcessById((int)pid).ProcessName + ".exe";
        }
        catch
        {
            snap.ProcessName = string.Empty;
        }

        var gti = new Native.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.GUITHREADINFO>() };
        if (Native.GetGUIThreadInfo(threadId, ref gti))
            snap.FocusHwnd = gti.hwndFocus;

        var rect = new Native.RECT();
        if (Native.GetWindowRect(snap.Hwnd, ref rect))
            snap.WindowRect = new Rect(rect.Left, rect.Top, rect.Width, rect.Height);

        snap.Monitor = Native.MonitorFromWindow(snap.Hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        uint dpiX = 0, dpiY = 0;
        var monitorInfoOk = Native.GetMonitorInfo(snap.Monitor, ref mi);
        if (monitorInfoOk)
        {
            snap.WorkArea = new Rect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Width, mi.rcWork.Height);
            Native.GetDpiForMonitor(snap.Monitor, Native.MDT_EFFECTIVE_DPI, out dpiX, out dpiY);
        }
        else
        {
            snap.WorkArea = SystemParameters.WorkArea;
        }

        // UIA 探测：只检测密码框，且在 UI 线程（STA）同步执行。
        //
        // 这里刻意不读取选区文本：TextPatternRange.GetText 在部分程序（如微信）上会触发
        // AccessViolationException，而该异常在 .NET 中无法被 catch，会直接终止整个进程。
        // {selection} 变量因此暂时不可用，后续可用「模拟 Ctrl+C 读选区」的方式补回。
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            snap.IsPassword = ProbeIsPassword();
            Log.Write($"snapshot: uia probe {sw.ElapsedMilliseconds}ms");
        }
        catch (Exception ex)
        {
            Log.Write("snapshot: UIA probe failed: " + ex.Message);
        }

        Log.Write($"snapshot: hwnd=0x{snap.Hwnd.ToInt64():X} proc={snap.ProcessName} " +
                  $"focus=0x{snap.FocusHwnd.ToInt64():X} pwd={snap.IsPassword} " +
                  $"monitor=0x{snap.Monitor.ToInt64():X} miOk={monitorInfoOk} " +
                  $"rcWork=({mi.rcWork.Left},{mi.rcWork.Top},{mi.rcWork.Right},{mi.rcWork.Bottom}) " +
                  $"dpi={dpiX}x{dpiY} work={snap.WorkArea}");
        return snap;
    }

    private static bool ProbeIsPassword()
    {
        var el = AutomationElement.FocusedElement;
        if (el == null) return false;

        try
        {
            return (bool)el.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, false);
        }
        catch
        {
            // 属性不可用时按非密码框处理
            return false;
        }
    }
}
