using System.Windows;
using System.Windows.Input;
using PromptPanel.Models;
using PromptPanel.Services;

namespace PromptPanel.Views;

/// <summary>设置窗口：自定义全局快捷键（录制）、面板宽度、开机自启。</summary>
public partial class SettingsWindow : Window
{
    private const string DefaultHint =
        "点击「录制」后按下组合键，需包含 Ctrl / Alt / Shift / Win 中至少一个；按 Esc 取消录制。";

    private readonly SettingsStore _settings;
    private HotkeyConfig _pending;
    private bool _recording;
    private bool _hotkeySuspended;

    public SettingsWindow(SettingsStore settings)
    {
        InitializeComponent();

        _settings = settings;
        _pending = Clone(settings.Current.Hotkey);

        HotkeyBox.Text = HotkeyService.Describe(_pending);
        WidthSlider.Value = settings.Current.Panel.Width;
        WidthValue.Text = ((int)settings.Current.Panel.Width).ToString();
        OpacitySlider.Value = Math.Clamp(settings.Current.Panel.Opacity, 0.2, 1.0);
        OpacityValue.Text = Percent(OpacitySlider.Value);
        AutoStartBox.IsChecked = settings.Current.AutoStart;

        // 录制中途直接关窗口也要把全局热键还回去，否则面板会失去热键
        Closed += (_, _) => ResumeHotkeyIfSuspended();
    }

    private static HotkeyConfig Clone(HotkeyConfig config) => new()
    {
        Modifiers = new List<string>(config.Modifiers),
        Key = config.Key
    };

    /// <summary>
    /// 录制期间必须注销全局热键：否则按下「当前已注册的组合键」时，
    /// 系统会先把 WM_HOTKEY 发给后台消息窗口（面板弹出），设置窗口收不到这次按键。
    /// </summary>
    private void SuspendHotkeyForRecording()
    {
        if (_hotkeySuspended) return;
        ((App)System.Windows.Application.Current).SuspendHotkey();
        _hotkeySuspended = true;
    }

    private void ResumeHotkeyIfSuspended()
    {
        if (!_hotkeySuspended) return;
        _hotkeySuspended = false;
        ((App)System.Windows.Application.Current).ResumeHotkey();
    }

    // ---------- 快捷键录制 ----------

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        _recording = true;
        SuspendHotkeyForRecording();
        HotkeyBox.Text = "请按下组合键…";
        HotkeyHint.Text = "按 Esc 取消录制";
        StatusText.Text = string.Empty;
        HotkeyBox.Focus();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;

        // Alt 组合在 WPF 里会先到 Key.System，需要取 SystemKey 才是真实按键
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _recording = false;
            ResumeHotkeyIfSuspended();
            HotkeyBox.Text = HotkeyService.Describe(_pending);
            HotkeyHint.Text = DefaultHint;
            return;
        }

        // 只按下了修饰键本身：继续等待主键
        if (IsModifierKey(key)) return;

        var mods = new List<string>();
        var modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Control)) mods.Add("Control");
        if (modifiers.HasFlag(ModifierKeys.Alt)) mods.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift)) mods.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows)) mods.Add("Win");

        if (mods.Count == 0)
        {
            HotkeyHint.Text = "需要至少一个修饰键（Ctrl / Alt / Shift / Win），否则会和正常输入冲突。";
            return;
        }

        _pending = new HotkeyConfig { Modifiers = mods, Key = HotkeyService.KeyToName(key) };
        HotkeyBox.Text = HotkeyService.Describe(_pending);
        HotkeyHint.Text = "已录制，点「保存」后生效。";
        _recording = false;
        ResumeHotkeyIfSuspended();
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    private void Default_Click(object sender, RoutedEventArgs e)
    {
        _recording = false;
        ResumeHotkeyIfSuspended();
        _pending = new HotkeyConfig { Modifiers = new List<string> { "Control", "Alt" }, Key = "P" };
        HotkeyBox.Text = HotkeyService.Describe(_pending);
        HotkeyHint.Text = "已恢复默认 Ctrl+Alt+P，点「保存」后生效。";
    }

    // ---------- 其他 ----------

    private void WidthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WidthValue != null) WidthValue.Text = ((int)e.NewValue).ToString();
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValue != null) OpacityValue.Text = Percent(e.NewValue);
    }

    private static string Percent(double opacity) => $"{(int)Math.Round(opacity * 100)}%";

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!HotkeyService.IsValid(_pending))
        {
            StatusText.Text = "快捷键无效：需要至少一个修饰键。";
            return;
        }

        var app = (App)System.Windows.Application.Current;
        if (!app.ApplyHotkey(_pending, out var error))
        {
            // 注册失败时 App 已回滚到原快捷键，这里只提示，不关闭窗口
            StatusText.Text = error;
            return;
        }

        _settings.Current.Panel.Width = WidthSlider.Value;
        _settings.Current.Panel.Opacity = Math.Clamp(OpacitySlider.Value, 0.2, 1.0);
        _settings.Current.AutoStart = AutoStartBox.IsChecked == true;
        _settings.Save();
        AutoStart.Apply(_settings.Current.AutoStart);
        app.ApplyPanelAppearance();

        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _recording = false;
        ResumeHotkeyIfSuspended();
        Close();
    }
}
