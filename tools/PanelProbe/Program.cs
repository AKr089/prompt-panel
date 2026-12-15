using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PanelProbe;

/// <summary>
/// 第 0 期验证探针：只做观察和按键模拟，不修改任何用户数据。
/// 用法：
///   PanelProbe fg                 打印当前前台窗口
///   PanelProbe wins &lt;pid&gt;        打印指定进程的可见窗口（位置 / 样式 / 置顶 / NOACTIVATE）
///   PanelProbe send ctrl+alt+p    用 SendInput 发送一次组合键
///   PanelProbe screens            打印所有显示器边界
/// </summary>
internal static class Program
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x00000008;
    private const long WS_EX_TOOLWINDOW = 0x00000080;
    private const long WS_EX_NOACTIVATE = 0x08000000;

    private static int Main(string[] args)
    {
        // 关键：默认 DPI-unaware 会把坐标按主屏缩放虚拟化，跨屏时截图 / 点击会错位。
        // 这里声明 per-monitor V2 感知，之后所有坐标都是真实物理像素。
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        if (args.Length == 0)
        {
            Console.WriteLine("usage: fg | wins <pid> | send <mods+key> | screens");
            return 1;
        }

        switch (args[0].ToLowerInvariant())
        {
            case "fg":
                PrintForeground();
                return 0;
            case "wins":
                if (args.Length < 2 || !int.TryParse(args[1], out var pid)) return Usage();
                EnumWindows(pid);
                return 0;
            case "send":
                if (args.Length < 2) return Usage();
                return SendCombo(args[1]) ? 0 : 2;
            case "screens":
                PrintScreens();
                return 0;
            case "monitors":
                PrintMonitors();
                return 0;
            case "click":
                if (args.Length < 3 || !int.TryParse(args[1], out var cx) || !int.TryParse(args[2], out var cy)) return Usage();
                Click(cx, cy);
                return 0;
            case "clickpanel":
                if (args.Length < 4 || !int.TryParse(args[2], out var dx) || !int.TryParse(args[3], out var dy)) return Usage();
                return ClickPanel(int.Parse(args[1]), dx, dy) ? 0 : 2;
            case "text":
                if (args.Length < 2 || !int.TryParse(args[1], out var tpid)) return Usage();
                ReadText(tpid);
                return 0;
            case "drag":
                if (args.Length < 5 ||
                    !int.TryParse(args[1], out var x1) || !int.TryParse(args[2], out var y1) ||
                    !int.TryParse(args[3], out var x2) || !int.TryParse(args[4], out var y2)) return Usage();
                Drag(x1, y1, x2, y2);
                return 0;
            case "shot":
                if (args.Length < 6 ||
                    !int.TryParse(args[1], out var sx) || !int.TryParse(args[2], out var sy) ||
                    !int.TryParse(args[3], out var sw) || !int.TryParse(args[4], out var sh)) return Usage();
                return Shot(sx, sy, sw, sh, args[5]);
            case "front":
                if (args.Length < 2 || !int.TryParse(args[1], out var fpid)) return Usage();
                return BringToFront(fpid);
            default:
                return Usage();
        }
    }

    private static int Usage()
    {
        Console.WriteLine("usage: fg | wins <pid> | send <mods+key> | screens");
        return 1;
    }

    private static void PrintForeground()
    {
        var hwnd = GetForegroundWindow();
        GetWindowThreadProcessId(hwnd, out var pid);
        var name = SafeProcessName(pid);
        Console.WriteLine($"foreground hwnd=0x{hwnd.ToInt64():X} pid={pid} proc={name}");
    }

    private static string SafeProcessName(uint pid)
    {
        try { return Process.GetProcessById((int)pid).ProcessName; }
        catch { return "?"; }
    }

    private static void EnumWindows(int targetPid)
    {
        var found = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != (uint)targetPid || !IsWindowVisible(hwnd)) return true;

            var title = new StringBuilder(256);
            GetWindowText(hwnd, title, 256);
            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, 256);

            GetWindowRect(hwnd, out var r);
            var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();

            Console.WriteLine(
                $"WIN hwnd=0x{hwnd.ToInt64():X} class='{cls}' title='{title}' " +
                $"rect=({r.Left},{r.Top})-({r.Right},{r.Bottom}) size={r.Right - r.Left}x{r.Bottom - r.Top} " +
                $"NOACTIVATE={(ex & WS_EX_NOACTIVATE) != 0} " +
                $"TOOLWINDOW={(ex & WS_EX_TOOLWINDOW) != 0} " +
                $"TOPMOST={(ex & WS_EX_TOPMOST) != 0}");
            found++;
            return true;
        }, IntPtr.Zero);

        Console.WriteLine($"visible windows: {found}");
    }

    private static void PrintScreens()
    {
        foreach (var s in System.Windows.Forms.Screen.AllScreens)
            Console.WriteLine($"screen '{s.DeviceName}' primary={s.Primary} bounds={s.Bounds} work={s.WorkingArea}");
    }

    private static void Click(int x, int y)
    {
        SetCursorPos(x, y);
        Thread.Sleep(60);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(40);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
        Console.WriteLine($"clicked ({x},{y})");
    }

    /// <summary>模拟一次鼠标拖拽：按下 → 分步移动 → 松开。</summary>
    private static void Drag(int x1, int y1, int x2, int y2)
    {
        SetCursorPos(x1, y1);
        Thread.Sleep(80);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
        Thread.Sleep(80);

        const int steps = 12;
        for (var i = 1; i <= steps; i++)
        {
            var x = x1 + (x2 - x1) * i / steps;
            var y = y1 + (y2 - y1) * i / steps;
            SetCursorPos(x, y);
            Thread.Sleep(25);
        }

        Thread.Sleep(80);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
        Console.WriteLine($"dragged ({x1},{y1}) -> ({x2},{y2})");
    }

    private static bool ClickPanel(int targetPid, int dx, int dy)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)targetPid && IsWindowVisible(hwnd)) { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero)
        {
            Console.WriteLine("no visible window for pid " + targetPid);
            return false;
        }

        GetWindowRect(found, out var r);
        var x = r.Left + dx;
        var y = r.Top + dy;
        Console.WriteLine($"panel rect=({r.Left},{r.Top})-({r.Right},{r.Bottom}) -> click ({x},{y})");
        Click(x, y);
        return true;
    }

    private static void ReadText(int targetPid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == (uint)targetPid && IsWindowVisible(hwnd)) { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);

        if (found == IntPtr.Zero)
        {
            Console.WriteLine("no visible window for pid " + targetPid);
            return;
        }

        try
        {
            var root = System.Windows.Automation.AutomationElement.FromHandle(found);
            var names = new List<string>();

            // WPF 的 TextBlock 只暴露 Name，且控件可能不在直接子级，用 Descendants 一次取全
            var all = root.FindAll(System.Windows.Automation.TreeScope.Descendants,
                System.Windows.Automation.Condition.TrueCondition);

            Console.WriteLine($"elements: {all.Count}");

            var limit = Math.Min(all.Count, 300);
            for (var i = 0; i < limit; i++)
            {
                if (all[i] is not System.Windows.Automation.AutomationElement el) continue;

                try
                {
                    var name = el.Current.Name;
                    if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
                }
                catch
                {
                    // 元素已失效时忽略
                }

                if (el.TryGetCurrentPattern(System.Windows.Automation.TextPattern.Pattern, out var tp) &&
                    tp is System.Windows.Automation.TextPattern textPattern)
                {
                    var text = textPattern.DocumentRange.GetText(2000);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        Console.WriteLine("TEXT>>>");
                        Console.WriteLine(text.Trim());
                        Console.WriteLine("<<<END");
                        return;
                    }
                }
            }

            if (names.Count > 0)
            {
                Console.WriteLine("NAMES>>>");
                foreach (var n in names.Take(40)) Console.WriteLine("  " + n.Replace("\r", " ").Replace("\n", " ⏎ "));
                Console.WriteLine("<<<END");
                return;
            }

            Console.WriteLine("no text found");
        }
        catch (Exception ex)
        {
            Console.WriteLine("read failed: " + ex.Message);
        }
    }

    private static void PrintMonitors()    {
        Console.WriteLine($"process DPI awareness = {GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext())}");

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMonitor, ref mi))
            {
                Console.WriteLine("GetMonitorInfo FAILED");
                return true;
            }

            GetDpiForMonitor(hMonitor, 0, out var dpiX, out var dpiY);
            Console.WriteLine(
                $"monitor h=0x{hMonitor.ToInt64():X} " +
                $"rcMonitor=({mi.rcMonitor.Left},{mi.rcMonitor.Top})-({mi.rcMonitor.Right},{mi.rcMonitor.Bottom}) " +
                $"rcWork=({mi.rcWork.Left},{mi.rcWork.Top})-({mi.rcWork.Right},{mi.rcWork.Bottom}) " +
                $"dpi={dpiX}x{dpiY} scale={dpiX / 96.0:0.00}");
            return true;
        }, IntPtr.Zero);
    }

    private static bool SendCombo(string combo)
    {
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        var mods = new List<ushort>();
        ushort key = 0;

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods.Add(0x11); break;
                case "alt": mods.Add(0x12); break;
                case "shift": mods.Add(0x10); break;
                case "win" or "lwin": mods.Add(0x5B); break;
                default:
                    if (part.Length == 1 && char.IsLetter(part[0]))
                        key = (ushort)char.ToUpperInvariant(part[0]);
                    else if (part.Length == 1 && char.IsDigit(part[0]))
                        key = (ushort)part[0];
                    else if (!ushort.TryParse(part, out key)) return false;
                    break;
            }
        }

        if (key == 0) return false;

        var inputs = new List<INPUT>();
        foreach (var m in mods) inputs.Add(KeyDown(m));
        inputs.Add(KeyDown(key));
        inputs.Add(KeyUp(key));
        for (var i = mods.Count - 1; i >= 0; i--) inputs.Add(KeyUp(mods[i]));

        var arr = inputs.ToArray();
        var sent = SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        Console.WriteLine($"sent {sent}/{arr.Length} input events for '{combo}'");
        return sent == arr.Length;
    }

    private static INPUT KeyDown(ushort vk) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = 0 } }
    };

    private static INPUT KeyUp(ushort vk) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP } }
    };

    /// <summary>把指定进程里第一个可见的普通窗口提到前台（用于截图前确保不被遮挡）。</summary>
    private static int BringToFront(int targetPid)
    {
        var target = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (target != IntPtr.Zero) return true;
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != (uint)targetPid) return true;

            var ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_NOACTIVATE) != 0) return true;   // 跳过面板
            if ((ex & WS_EX_TOOLWINDOW) != 0) return true;

            target = hwnd;
            return false;
        }, IntPtr.Zero);

        if (target == IntPtr.Zero)
        {
            Console.WriteLine("no activatable window found");
            return 2;
        }

        ShowWindow(target, SW_RESTORE);
        SetForegroundWindow(target);
        Console.WriteLine($"brought to front: hwnd=0x{target.ToInt64():X}");
        return 0;
    }

    /// <summary>截取屏幕指定区域到 PNG，用于肉眼核对透明度 / 渲染效果。</summary>
    private static int Shot(int x, int y, int w, int h, string outPath)
    {
        if (w <= 0 || h <= 0)
        {
            Console.WriteLine("invalid size");
            return 2;
        }

        try
        {
            using var bmp = new System.Drawing.Bitmap(w, h);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
            }

            var full = System.IO.Path.GetFullPath(outPath);
            bmp.Save(full, System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine($"shot saved: {full} ({w}x{h} from {x},{y})");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("shot failed: " + ex.Message);
            return 3;
        }
    }

    // ---------- P/Invoke ----------

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprc, IntPtr lParam);

    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, IntPtr dwExtraInfo);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }
}
