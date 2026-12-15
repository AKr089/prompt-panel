using System.Runtime.InteropServices;

namespace PromptPanel.Services;

/// <summary>
/// 面板显示期间的低级鼠标钩子（只观察、不拦截）。
/// 用途：鼠标模式下面板没有焦点，用户点击面板外区域时我们收不到任何消息，
/// 需要靠它来关闭面板。键盘输入不受影响（不装键盘钩子）。
/// </summary>
internal sealed class MouseHookService : IDisposable
{
    private Native.LowLevelMouseProc? _proc;
    private IntPtr _hook = IntPtr.Zero;

    /// <summary>参数为屏幕物理像素坐标。</summary>
    public event Action<System.Drawing.Point>? PointerDown;

    public bool IsRunning => _hook != IntPtr.Zero;

    public void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = HookProc; // 必须保持引用，否则回调被回收会崩溃
        _hook = Native.SetWindowsHookEx(
            Native.WH_MOUSE_LL,
            _proc,
            Native.GetModuleHandle(null),
            0);

        if (_hook == IntPtr.Zero)
            Log.Write("mouse hook FAILED: " + Marshal.GetLastWin32Error());
    }

    public void Stop()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _proc = null;
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN)
            {
                try
                {
                    var data = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                    PointerDown?.Invoke(new System.Drawing.Point(data.pt.X, data.pt.Y));
                }
                catch
                {
                    // 钩子回调里绝不能抛异常
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();
}
