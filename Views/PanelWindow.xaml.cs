using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PromptPanel.Models;
using PromptPanel.Services;

namespace PromptPanel.Views;

/// <summary>
/// 右侧 prompt 面板（设计文档 §3）。
/// 鼠标模式：不抢焦点，单击即粘贴；
/// 键盘模式：点击搜索框后激活面板，可搜索、方向键选择、回车粘贴。
/// 标题栏可拖拽移动，双击复位到默认位置。
/// </summary>
public partial class PanelWindow : Window
{
    private readonly LibraryStore _library;
    private readonly SettingsStore _settings;
    private readonly InjectEngine _inject;
    private readonly Action<string> _notify;
    private readonly Action _openManage;
    private readonly Action _openSettings;
    private readonly MouseHookService _mouseHook = new();
    private readonly List<RowItem> _rows = new();

    private TargetSnapshot? _snapshot;
    private bool _keyboardMode;

    // 拖拽状态
    private bool _dragging;
    private Native.POINT _dragCursorStart;
    private Native.RECT _dragWindowStart;

    // 本次弹出时的默认位置与缩放，用于计算拖拽偏移
    private int _defaultX;
    private int _defaultY;
    private double _scale = 1.0;

    public PanelWindow(LibraryStore library, SettingsStore settings, InjectEngine inject,
        Action<string> notify, Action openManage, Action openSettings)
    {
        InitializeComponent();

        _library = library;
        _settings = settings;
        _inject = inject;
        _notify = notify;
        _openManage = openManage;
        _openSettings = openSettings;

        SourceInitialized += OnSourceInitialized;
        _mouseHook.PointerDown += OnGlobalPointerDown;
    }

    public bool IsOpen => IsVisible;

    /// <summary>
    /// 把设置里的宽度 / 透明度应用到已创建的面板实例。
    /// 设置窗口保存后调用，这样面板若正处于显示状态也能立刻生效。
    /// </summary>
    public void ApplyAppearance()
    {
        Width = _settings.Current.Panel.Width;
        ApplyBackgroundOpacity(Math.Clamp(_settings.Current.Panel.Opacity, 0.2, 1.0));
    }

    /// <summary>
    /// 透明度只作用在面板底色上，文字保持不透明。
    /// 直接设窗口 Opacity 会把字一起变淡，调低后基本没法读。
    /// </summary>
    private void ApplyBackgroundOpacity(double opacity)
    {
        if (TryFindResource("PanelBg") is not SolidColorBrush brush) return;

        var color = brush.Color;
        var alpha = (byte)Math.Round(color.A * opacity);
        RootBorder.Background = new SolidColorBrush(
            System.Windows.Media.Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var exStyle = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE,
            (IntPtr)(exStyle.ToInt64() | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));

        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 关键：点击面板任何位置都不让系统自动激活它，
        // 是否激活完全由 EnterKeyboardMode 决定（仅点击搜索框时）。
        if (msg == Native.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (IntPtr)Native.MA_NOACTIVATE;
        }
        return IntPtr.Zero;
    }

    // ---------- 显示 / 隐藏 ----------

    public void ShowPanel()
    {
        _snapshot = TargetSnapshotService.Capture();
        _keyboardMode = false;

        SearchBox.Text = string.Empty;
        SearchPlaceholder.Text = "点击这里搜索 prompt";
        SearchPlaceholder.Visibility = Visibility.Visible;
        HintText.Text = "单击条目粘贴 · 点击面板外关闭";
        RebuildRows();

        var helper = new WindowInteropHelper(this);
        helper.EnsureHandle();

        Width = _settings.Current.Panel.Width;
        ApplyBackgroundOpacity(Math.Clamp(_settings.Current.Panel.Opacity, 0.2, 1.0));
        Show();
        PositionWindow(helper.Handle);

        _mouseHook.Start();
        Log.Write($"panel shown (mouse mode, bgOpacity={_settings.Current.Panel.Opacity:0.00})");
    }

    public void HidePanel()
    {
        _mouseHook.Stop();

        var wasKeyboardMode = _keyboardMode;
        _keyboardMode = false;

        if (IsVisible) Hide();
        Log.Write($"panel hidden (keyboardMode={wasKeyboardMode}, visible={IsVisible})");

        // 键盘模式下面板已夺走焦点，隐藏后必须把焦点还给目标窗口。
        // 鼠标模式焦点从未动过，无需处理。
        if (wasKeyboardMode && _snapshot is { IsValid: true })
            FocusRestorer.Restore(_snapshot.Hwnd);
    }

    private void PositionWindow(IntPtr hwnd)
    {
        var area = _snapshot is { IsValid: true } && _snapshot.WorkArea.Width > 0
            ? _snapshot.WorkArea
            : SystemParameters.WorkArea;

        var scale = 1.0;
        if (_snapshot != null && _snapshot.Monitor != IntPtr.Zero &&
            Native.GetDpiForMonitor(_snapshot.Monitor, Native.MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 &&
            dpiX > 0)
        {
            scale = dpiX / 96.0;
        }

        var panel = _settings.Current.Panel;
        var widthPx = (int)Math.Round(panel.Width * scale);
        var heightPx = (int)Math.Round(area.Height * panel.HeightRatio);
        var marginPx = (int)Math.Round(panel.EdgeMargin * scale);

        // 默认位置：贴右边缘 + 垂直居中；拖拽偏移在此基础上叠加
        _scale = scale;
        _defaultX = (int)area.Right - widthPx - marginPx;
        _defaultY = (int)area.Top + ((int)area.Height - heightPx) / 2;

        var x = _defaultX + (int)Math.Round(panel.DragOffsetX * scale);
        var y = _defaultY + (int)Math.Round(panel.DragOffsetY * scale);

        Height = heightPx / scale;

        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, widthPx, heightPx,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);

        var actual = new Native.RECT();
        Native.GetWindowRect(hwnd, ref actual);
        Log.Write($"panel pos: scale={scale:0.00} area=({area.Left},{area.Top},{area.Right},{area.Bottom}) " +
                  $"default=({_defaultX},{_defaultY}) offset=({panel.DragOffsetX:0},{panel.DragOffsetY:0}) " +
                  $"target=({x},{y},{widthPx},{heightPx}) " +
                  $"actual=({actual.Left},{actual.Top},{actual.Right},{actual.Bottom})");
    }

    // ---------- 拖拽标题栏 ----------

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            e.Handled = true;
            ResetPosition();
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (!Native.GetCursorPos(out _dragCursorStart) || !Native.GetWindowRect(hwnd, ref _dragWindowStart))
            return;

        _dragging = true;
        TitleBar.CaptureMouse();
        if (!TitleBar.IsMouseCaptured) Log.Write("titlebar drag: mouse capture FAILED");
        e.Handled = true;
    }

    private void TitleBar_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_dragging) return;
        if (!Native.GetCursorPos(out var cursor)) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        var x = _dragWindowStart.Left + (cursor.X - _dragCursorStart.X);
        var y = _dragWindowStart.Top + (cursor.Y - _dragCursorStart.Y);

        // 拖拽全程不激活面板，避免夺走目标窗口的焦点
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
    }

    private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;

        _dragging = false;
        TitleBar.ReleaseMouseCapture();
        SaveDragOffset();
        e.Handled = true;
    }

    private void SaveDragOffset()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var rect = new Native.RECT();
        if (!Native.GetWindowRect(hwnd, ref rect)) return;

        var panel = _settings.Current.Panel;
        panel.DragOffsetX = (rect.Left - _defaultX) / _scale;
        panel.DragOffsetY = (rect.Top - _defaultY) / _scale;
        _settings.Save();

        Log.Write($"panel dragged: offset=({panel.DragOffsetX:0},{panel.DragOffsetY:0})");
    }

    private void ResetPosition()
    {
        var panel = _settings.Current.Panel;
        panel.DragOffsetX = 0;
        panel.DragOffsetY = 0;
        _settings.Save();

        PositionWindow(new WindowInteropHelper(this).Handle);
        Log.Write("panel position reset to default");
    }

    // ---------- 列表与搜索 ----------

    private void RebuildRows()
    {
        var query = SearchBox.Text.Trim();
        _rows.Clear();

        var index = 1;
        foreach (var item in _library.Sorted())
        {
            if (!Matches(item, query)) continue;
            _rows.Add(new RowItem(item, index++));
        }

        ItemList.ItemsSource = null;
        ItemList.ItemsSource = _rows;
        ItemList.SelectedIndex = _rows.Count > 0 ? 0 : -1;
        EmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool Matches(PromptItem item, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;

        if (Contains(item.Title, query) || Contains(item.Description, query) ||
            Contains(item.Content, query) || Contains(item.Group, query))
            return true;

        foreach (var tag in item.Tags)
        {
            if (Contains(tag, query)) return true;
        }

        // 模糊匹配：关键字字符按顺序出现在标题中
        return IsSubsequence(query.ToLowerInvariant(), item.Title.ToLowerInvariant());
    }

    private static bool Contains(string? source, string query) =>
        !string.IsNullOrEmpty(source) &&
        source.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static bool IsSubsequence(string query, string target)
    {
        if (query.Length == 0) return true;
        var qi = 0;
        foreach (var c in target)
        {
            if (c == query[qi] && ++qi == query.Length) return true;
        }
        return false;
    }

    private void SearchBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RebuildRows();
    }

    private void SearchBox_PreviewMouseDown(object sender, MouseButtonEventArgs e) => EnterKeyboardMode();

    private void EnterKeyboardMode()
    {
        if (_keyboardMode) return;
        _keyboardMode = true;

        var hwnd = new WindowInteropHelper(this).Handle;
        FocusRestorer.BringToFront(hwnd);

        SearchBox.Focus();
        Keyboard.Focus(SearchBox);

        SearchPlaceholder.Text = "输入关键字过滤";
        HintText.Text = "↑↓ 选择 · Enter 粘贴 · 1-9 直选 · Esc 关闭";
        Log.Write("panel -> keyboard mode");
    }

    // ---------- 鼠标交互 ----------

    private void ItemList_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (ItemList.ContainerFromElement(e.OriginalSource as DependencyObject) is ListBoxItem container)
            ItemList.SelectedItem = container.DataContext;
    }

    private void ItemList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemList.ContainerFromElement(e.OriginalSource as DependencyObject) is ListBoxItem container &&
            container.DataContext is RowItem row)
        {
            e.Handled = true;
            Paste(row.Item);
        }
    }

    private void ManageButton_Click(object sender, RoutedEventArgs e)
    {
        HidePanel();
        _openManage();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        HidePanel();
        _openSettings();
    }

    private void OnGlobalPointerDown(System.Drawing.Point point)
    {
        if (!IsVisible) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        var rect = new Native.RECT();
        if (!Native.GetWindowRect(hwnd, ref rect)) return;

        if (point.X < rect.Left || point.X > rect.Right || point.Y < rect.Top || point.Y > rect.Bottom)
            Dispatcher.BeginInvoke(new Action(HidePanel));
    }

    // ---------- 键盘交互（仅键盘模式） ----------

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (_keyboardMode)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    // 键盘模式下面板已夺走焦点，关闭前必须把焦点还给目标窗口，
                    // 否则用户回到原程序时光标已经不在输入框里。
                    HidePanel();
                    if (_snapshot is { IsValid: true })
                        FocusRestorer.Restore(_snapshot.Hwnd);
                    break;
                case Key.Enter:
                    e.Handled = true;
                    PasteSelected();
                    break;
                case Key.Up:
                    e.Handled = true;
                    MoveSelection(-1);
                    break;
                case Key.Down:
                    e.Handled = true;
                    MoveSelection(1);
                    break;
                default:
                    // 数字键直选只在搜索框为空时生效，避免和输入冲突
                    if (string.IsNullOrEmpty(SearchBox.Text) &&
                        e.Key >= Key.D1 && e.Key <= Key.D9)
                    {
                        var index = e.Key - Key.D1;
                        if (index < _rows.Count)
                        {
                            e.Handled = true;
                            Paste(_rows[index].Item);
                        }
                    }
                    break;
            }
        }

        base.OnPreviewKeyDown(e);
    }

    private void MoveSelection(int delta)
    {
        if (_rows.Count == 0) return;

        var index = ItemList.SelectedIndex;
        index = index < 0 ? 0 : Math.Clamp(index + delta, 0, _rows.Count - 1);
        ItemList.SelectedIndex = index;
        ItemList.ScrollIntoView(ItemList.SelectedItem);
    }

    private void PasteSelected()
    {
        if (ItemList.SelectedItem is RowItem row) Paste(row.Item);
    }

    // ---------- 粘贴 ----------

    private async void Paste(PromptItem item)
    {
        if (_snapshot == null || !_snapshot.IsValid)
        {
            _notify("未检测到目标窗口");
            HidePanel();
            return;
        }

        var text = RenderContent(item.Content, out var selectionMissing);
        if (selectionMissing)
            _notify("{selection} 暂不可用（读取选区已停用），已按空内容处理");

        var snapshot = _snapshot;
        var wasKeyboardMode = _keyboardMode;

        HidePanel();

        // 键盘模式下焦点已被面板夺走，需要先还给目标窗口
        if (wasKeyboardMode)
        {
            if (!FocusRestorer.Restore(snapshot.Hwnd))
            {
                _notify("无法回到目标窗口，已取消写入");
                return;
            }
            await Task.Delay(100);
        }

        // 注入放到后台 STA 线程，UI 线程不等它
        var result = await _inject.InjectAsync(snapshot, text);
        if (!result.Success)
        {
            _notify(result.Error ?? "写入失败");
            return;
        }

        item.UseCount++;
        item.LastUsedAt = DateTime.Now;
        _library.Save(backup: false);
    }

    private string RenderContent(string content, out bool selectionMissing)
    {
        var selection = _snapshot?.Selection ?? string.Empty;
        selectionMissing = content.Contains("{selection}", StringComparison.OrdinalIgnoreCase) &&
                           string.IsNullOrEmpty(selection);

        var text = content
            .Replace("{selection}", selection, StringComparison.OrdinalIgnoreCase)
            .Replace("{clipboard}", ClipboardGuard.SafeGetText(), StringComparison.OrdinalIgnoreCase);

        text = Regex.Replace(text, @"\{date(?::([^}]+))?\}", match =>
        {
            var format = match.Groups[1].Success ? match.Groups[1].Value : "yyyy-MM-dd";
            try { return DateTime.Now.ToString(format); }
            catch { return DateTime.Now.ToString("yyyy-MM-dd"); }
        });

        return text;
    }
}
