using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using PromptPanel.Models;
using PromptPanel.Services;
using PromptPanel.Views;

namespace PromptPanel;

public partial class App : System.Windows.Application
{
    private const string MutexName = "PromptPanel.SingleInstance";
    private const string ShowPanelEventName = "PromptPanel.ShowPanel";

    private Mutex? _mutex;
    private EventWaitHandle? _showPanelEvent;
    private volatile bool _exiting;
    private System.Windows.Forms.NotifyIcon? _tray;
    private HwndSource? _messageWindow;
    private System.Windows.Forms.ToolStripMenuItem? _autoStartItem;

    private readonly HotkeyService _hotkey = new();
    private readonly SettingsStore _settings = new();
    private readonly LibraryStore _library = new();
    private InjectEngine _inject = null!;

    private PanelWindow? _panel;
    private ManageWindow? _manage;
    private SettingsWindow? _settingsWin;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, MutexName, out var created);
        if (!created)
        {
            // 已有实例在运行：通知它把面板唤起来，而不是静默退出（否则双击快捷方式像没反应）
            SignalRunningInstance();
            Shutdown();
            return;
        }

        AppPaths.EnsureDirectories();
        ApplyTheme();
        _settings.Load();
        _library.Load();
        _inject = new InjectEngine(_settings);

        CreateMessageWindow();
        RegisterHotkey();
        SetupTray();
        AutoStart.Apply(_settings.Current.AutoStart);
        StartShowPanelListener();

        Log.Write("app started");
    }

    /// <summary>第二个实例启动时，唤醒已在运行的实例弹出面板。</summary>
    private static void SignalRunningInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowPanelEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Write("signal running instance failed: " + ex.Message);
        }
    }

    /// <summary>
    /// 后台等待「唤醒面板」信号。
    /// 不用 FindWindow + PostMessage 是因为消息窗口挂在 HWND_MESSAGE 上，
    /// 属于 message-only 窗口，FindWindow 枚举不到。
    /// </summary>
    private void StartShowPanelListener()
    {
        try
        {
            _showPanelEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowPanelEventName);
        }
        catch (Exception ex)
        {
            Log.Write("show-panel event create failed: " + ex.Message);
            return;
        }

        var handle = _showPanelEvent;
        var thread = new Thread(() =>
        {
            while (!_exiting)
            {
                try
                {
                    if (!handle.WaitOne(500)) continue;
                }
                catch
                {
                    return;
                }

                if (_exiting) return;

                Dispatcher.BeginInvoke(new Action(() =>
                {
                    Notify("已在运行，已为你唤起面板");
                    if (_panel == null || !_panel.IsOpen) TogglePanel();
                }));
            }
        })
        {
            IsBackground = true,
            Name = "PromptPanel.ShowPanelListener"
        };
        thread.Start();
    }

    private static void ApplyTheme()
    {
        var light = true;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) light = value != 0;
        }
        catch
        {
            // 读取失败时用浅色
        }

        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Themes/{(light ? "Light" : "Dark")}.xaml", UriKind.Absolute)
        };
        Current.Resources.MergedDictionaries.Add(dict);
    }

    private void CreateMessageWindow()
    {
        var parameters = new HwndSourceParameters("PromptPanelMessageWindow")
        {
            ParentWindow = Native.HWND_MESSAGE,
            WindowStyle = 0
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && _hotkey.IsHotkeyMessage(wParam))
        {
            handled = true;
            TogglePanel();
        }
        return IntPtr.Zero;
    }

    private void RegisterHotkey()
    {
        if (_messageWindow == null) return;

        var config = _settings.Current.Hotkey;
        if (_hotkey.Register(_messageWindow.Handle, config, out _)) return;

        // 启动自检：主快捷键被占用时自动退到备选键
        // 备选不能与主键相同（主键已是 Ctrl+Alt 时改用 Ctrl+Win），否则必然注册失败
        var alreadyCtrlAlt = config.Modifiers.Contains("Control", StringComparer.OrdinalIgnoreCase) &&
                             config.Modifiers.Contains("Alt", StringComparer.OrdinalIgnoreCase);

        var fallback = new HotkeyConfig
        {
            Modifiers = alreadyCtrlAlt
                ? new List<string> { "Control", "Win" }
                : new List<string> { "Control", "Alt" },
            Key = config.Key
        };

        if (_hotkey.Register(_messageWindow.Handle, fallback, out var fallbackError))
        {
            // 只在第一次降级时弹气泡，避免每次开机都打扰；实际生效的键以日志为准
            if (!_settings.Current.HotkeyFallbackNotified)
            {
                Notify($"快捷键 {HotkeyService.Describe(config)} 被占用，已改用 {HotkeyService.Describe(fallback)}");
                _settings.Current.HotkeyFallbackNotified = true;
                _settings.Save();
            }
        }
        else
        {
            Notify(fallbackError == -1
                ? "settings.json 里的快捷键配置无效，请检查 Modifiers / Key"
                : $"快捷键注册失败（错误码 {fallbackError}），请在 settings.json 中更换");
        }
    }

    /// <summary>
    /// 临时注销全局热键（设置窗口录制新快捷键时使用）。
    /// 不注销的话，按下当前已注册的组合键会被系统先交给热键消息，
    /// 设置窗口收不到这次按键，也就永远录不进「当前这个键」。
    /// </summary>
    public void SuspendHotkey()
    {
        _hotkey.Unregister();
        Log.Write("hotkey suspended (recording)");
    }

    /// <summary>把当前配置里的快捷键重新注册回来。</summary>
    public void ResumeHotkey()
    {
        if (_messageWindow == null || _exiting) return;
        _hotkey.Register(_messageWindow.Handle, _settings.Current.Hotkey, out _);
    }

    private void TogglePanel()
    {
        _panel ??= new PanelWindow(_library, _settings, _inject, Notify, OpenManage, OpenSettings);

        if (_panel.IsOpen)
        {
            _panel.HidePanel();
            return;
        }

        _panel.ShowPanel();
    }

    private void OpenManage()
    {
        if (_manage == null)
        {
            _manage = new ManageWindow(_library);
            _manage.Closed += (_, _) => _manage = null;
        }

        _manage.Show();
        _manage.Activate();
    }

    private void OpenSettings()
    {
        if (_settingsWin == null)
        {
            _settingsWin = new SettingsWindow(_settings);
            _settingsWin.Closed += (_, _) => _settingsWin = null;
        }

        _settingsWin.Show();
        _settingsWin.Activate();
    }

    /// <summary>设置保存后把新的宽度 / 透明度应用到已存在的面板实例。</summary>
    public void ApplyPanelAppearance() => _panel?.ApplyAppearance();

    /// <summary>
    /// 应用新的全局快捷键。注册失败时回滚到原快捷键并返回错误信息，
    /// 保证面板不会因为一次失败设置而失去热键。
    /// </summary>
    public bool ApplyHotkey(HotkeyConfig config, out string error)
    {
        error = string.Empty;
        if (_messageWindow == null)
        {
            error = "内部错误：消息窗口未创建";
            return false;
        }

        var previous = new HotkeyConfig
        {
            Modifiers = new List<string>(_settings.Current.Hotkey.Modifiers),
            Key = _settings.Current.Hotkey.Key
        };

        if (_hotkey.Register(_messageWindow.Handle, config, out var code))
        {
            _settings.Current.Hotkey = config;
            _settings.Current.HotkeyFallbackNotified = false;
            _settings.Save();
            return true;
        }

        // 回滚：把原来的热键注册回来
        _hotkey.Register(_messageWindow.Handle, previous, out _);
        error = code switch
        {
            1409 => $"「{HotkeyService.Describe(config)}」已被其他程序占用，请换一个。",
            -1 => "快捷键无效：需要至少一个可识别的修饰键，且主键可识别。",
            _ => $"快捷键注册失败（错误码 {code}）。"
        };
        return false;
    }

    private void SetupTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();

        var openItem = new System.Windows.Forms.ToolStripMenuItem("打开面板");
        openItem.Click += (_, _) => TogglePanel();
        menu.Items.Add(openItem);

        var manageItem = new System.Windows.Forms.ToolStripMenuItem("管理 prompt 库");
        manageItem.Click += (_, _) => OpenManage();
        menu.Items.Add(manageItem);

        var settingsItem = new System.Windows.Forms.ToolStripMenuItem("快捷键与设置…");
        settingsItem.Click += (_, _) => OpenSettings();
        menu.Items.Add(settingsItem);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var dirItem = new System.Windows.Forms.ToolStripMenuItem("打开数据目录");
        dirItem.Click += (_, _) =>
        {
            try { Process.Start("explorer.exe", AppPaths.Root); } catch { /* ignore */ }
        };
        menu.Items.Add(dirItem);

        var logItem = new System.Windows.Forms.ToolStripMenuItem("打开日志目录");
        logItem.Click += (_, _) =>
        {
            try { Process.Start("explorer.exe", AppPaths.LogDir); } catch { /* ignore */ }
        };
        menu.Items.Add(logItem);

        _autoStartItem = new System.Windows.Forms.ToolStripMenuItem("开机自启")
        {
            Checked = _settings.Current.AutoStart
        };
        _autoStartItem.Click += (_, _) =>
        {
            _settings.Current.AutoStart = !_settings.Current.AutoStart;
            _autoStartItem.Checked = _settings.Current.AutoStart;
            AutoStart.Apply(_settings.Current.AutoStart);
            _settings.Save();
        };
        menu.Items.Add(_autoStartItem);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var exitItem = new System.Windows.Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitApp();
        menu.Items.Add(exitItem);

        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Visible = true,
            Text = "Prompt 面板",
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => OpenManage();
    }

    public void Notify(string message)
    {
        Log.Write("notify: " + message);
        try
        {
            _tray?.ShowBalloonTip(3000, "Prompt 面板", message, System.Windows.Forms.ToolTipIcon.Info);
        }
        catch
        {
            // 气泡失败不影响主流程
        }
    }

    private void ExitApp()
    {
        _panel?.HidePanel();
        _hotkey.Unregister();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        try { _showPanelEvent?.Set(); } catch { /* 监听线程会自行退出 */ }
        _hotkey.Dispose();
        _messageWindow?.Dispose();
        _mutex?.Dispose();
        Log.Write("app exited");
        base.OnExit(e);
    }
}
