using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PromptPanel.Models;
using PromptPanel.Services;

namespace PromptPanel.Views;

/// <summary>独立管理窗口：prompt 的新增 / 修改 / 删除 / 排序 / 导入导出（设计文档 §9）。</summary>
public partial class ManageWindow : Window
{
    private const string AllGroups = "全部";

    private readonly LibraryStore _library;
    private readonly List<PromptItem> _visible = new();
    private string _currentGroup = AllGroups;
    private PromptItem? _current;
    private bool _suppressSelection;

    public ManageWindow(LibraryStore library)
    {
        InitializeComponent();
        _library = library;
        LoadGroups();
        RefreshItems();

        // 关闭窗口前也要处理未保存的修改
        Closing += (_, e) =>
        {
            if (!ConfirmDiscard()) e.Cancel = true;
        };
    }

    // ---------- 列表 ----------

    private void LoadGroups()
    {
        var groups = new List<string> { AllGroups };
        groups.AddRange(_library.Items
            .Select(i => string.IsNullOrWhiteSpace(i.Group) ? "未分组" : i.Group)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g));

        _suppressSelection = true;
        GroupList.ItemsSource = groups;
        GroupList.SelectedItem = groups.Contains(_currentGroup) ? _currentGroup : AllGroups;
        _suppressSelection = false;
    }

    private void RefreshItems()
    {
        _visible.Clear();
        foreach (var item in _library.Sorted())
        {
            var group = string.IsNullOrWhiteSpace(item.Group) ? "未分组" : item.Group;
            if (_currentGroup != AllGroups &&
                !string.Equals(group, _currentGroup, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!MatchesQuery(item)) continue;
            _visible.Add(item);
        }

        var previous = _current;
        _suppressSelection = true;
        ItemList.ItemsSource = null;
        ItemList.ItemsSource = _visible;
        ItemList.SelectedItem = previous != null && _visible.Contains(previous) ? previous : null;
        _suppressSelection = false;

        // 被搜索 / 分组过滤掉的当前条目不清空编辑区，否则打字搜索会把没保存的修改抹掉
        if (previous == null) ClearEditor();
    }

    private bool MatchesQuery(PromptItem item)
    {
        var query = SearchBox?.Text.Trim() ?? string.Empty;
        if (query.Length == 0) return true;

        if (Contains(item.Title, query) || Contains(item.Description, query) ||
            Contains(item.Content, query) || Contains(item.Group, query))
            return true;

        return item.Tags.Any(t => Contains(t, query));
    }

    private static bool Contains(string? source, string query) =>
        !string.IsNullOrEmpty(source) &&
        source.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RefreshItems();
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;

        var group = GroupList.SelectedItem as string ?? AllGroups;
        if (!string.Equals(group, _currentGroup, StringComparison.Ordinal) && !ConfirmDiscard())
        {
            // 取消切换：把分组选中项退回原来的
            _suppressSelection = true;
            GroupList.SelectedItem = _currentGroup;
            _suppressSelection = false;
            return;
        }

        _currentGroup = group;
        RefreshItems();
    }

    private void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;

        var selected = ItemList.SelectedItem as PromptItem;
        if (ReferenceEquals(selected, _current)) return; // 同一条目：不重载编辑区，避免抹掉未保存的修改

        if (!ConfirmDiscard())
        {
            // 取消切换：把列表选中项退回原条目
            _suppressSelection = true;
            ItemList.SelectedItem = _current;
            _suppressSelection = false;
            return;
        }

        _current = selected;
        LoadEditor();
    }

    private void LoadEditor()
    {
        if (_current == null)
        {
            ClearEditor();
            return;
        }

        TitleBox.Text = _current.Title;
        DescBox.Text = _current.Description ?? string.Empty;
        GroupBox.Text = _current.Group;
        TagsBox.Text = string.Join(", ", _current.Tags);
        ContentBox.Text = _current.Content;
        PinButton.Content = _current.Pinned ? "取消置顶" : "置顶";
        StatusText.Text = $"已用 {_current.UseCount} 次";
    }

    private void ClearEditor()
    {
        _current = null;
        TitleBox.Text = string.Empty;
        DescBox.Text = string.Empty;
        GroupBox.Text = string.Empty;
        TagsBox.Text = string.Empty;
        ContentBox.Text = string.Empty;
        PinButton.Content = "置顶";
        StatusText.Text = string.Empty;
    }

    // ---------- 未保存修改保护 ----------

    private static List<string> ParseTags(string text) => text
        .Split(',', '，')
        .Select(t => t.Trim())
        .Where(t => t.Length > 0)
        .ToList();

    private bool IsDirty()
    {
        if (_current == null) return false;

        return !string.Equals(TitleBox.Text.Trim(), _current.Title, StringComparison.Ordinal)
            || !string.Equals(DescBox.Text.Trim(), _current.Description ?? string.Empty, StringComparison.Ordinal)
            || !string.Equals(GroupBox.Text.Trim(), _current.Group, StringComparison.Ordinal)
            || !string.Equals(ContentBox.Text, _current.Content, StringComparison.Ordinal)
            || !ParseTags(TagsBox.Text).SequenceEqual(_current.Tags, StringComparer.Ordinal);
    }

    /// <summary>
    /// 编辑区有未保存修改时先问一句。返回 true 表示可以继续（已保存或用户选择放弃）。
    /// </summary>
    private bool ConfirmDiscard()
    {
        if (!IsDirty()) return true;

        var result = System.Windows.MessageBox.Show(
            $"「{_current!.Title}」有未保存的修改。{Environment.NewLine}{Environment.NewLine}" +
            "是：保存后继续　否：放弃修改　取消：留在当前条目",
            "未保存的修改", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        switch (result)
        {
            case MessageBoxResult.Yes:
                return SaveCurrent();
            case MessageBoxResult.No:
                return true;
            default:
                return false;
        }
    }

    // ---------- 操作 ----------

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;

        var item = new PromptItem
        {
            Title = "新 prompt",
            Group = _currentGroup == AllGroups ? string.Empty : _currentGroup
        };

        _library.Add(item);
        LoadGroups();
        _current = item;
        RefreshItems();

        _suppressSelection = true;
        ItemList.SelectedItem = item;
        _suppressSelection = false;

        _current = item;
        LoadEditor();
        TitleBox.Focus();
        TitleBox.SelectAll();
        StatusText.Text = "已新增，编辑后点保存";
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveCurrent();

    private bool SaveCurrent()
    {
        if (_current == null)
        {
            StatusText.Text = "请先选中或新增一个 prompt";
            return false;
        }

        if (string.IsNullOrWhiteSpace(TitleBox.Text))
        {
            StatusText.Text = "标题不能为空";
            return false;
        }

        _current.Title = TitleBox.Text.Trim();
        _current.Description = DescBox.Text.Trim();
        _current.Group = GroupBox.Text.Trim();
        _current.Content = ContentBox.Text;
        _current.Tags = ParseTags(TagsBox.Text);

        _library.Update(_current);
        LoadGroups();
        RefreshItems();
        StatusText.Text = "已保存";
        return true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;

        var dirtyNote = IsDirty() ? "（当前未保存的修改会一并丢弃）" : string.Empty;
        var result = System.Windows.MessageBox.Show(
            $"确定删除「{_current.Title}」？{dirtyNote}删除后会进入回收站，可从回收站恢复。",
            "删除 prompt", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (result != MessageBoxResult.OK) return;

        _library.Delete(_current);
        _current = null;
        LoadGroups();
        RefreshItems();
        StatusText.Text = "已删除（可在回收站恢复）";
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => Move(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int delta)
    {
        if (_current == null) return;
        _library.Move(_current, delta, _visible);
        RefreshItems();

        _suppressSelection = true;
        ItemList.SelectedItem = _current;
        _suppressSelection = false;
    }

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _current.Pinned = !_current.Pinned;
        _library.Update(_current);
        RefreshItems();

        _suppressSelection = true;
        ItemList.SelectedItem = _current;
        _suppressSelection = false;

        PinButton.Content = _current.Pinned ? "取消置顶" : "置顶";
    }

    /// <summary>打开回收站窗口：支持单条 / 多选恢复与清空。</summary>
    private void Trash_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;

        var dialog = new TrashWindow(_library) { Owner = this };
        dialog.ShowDialog();

        LoadGroups();
        RefreshItems();
        StatusText.Text = "已关闭回收站";
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "JSON 文件 (*.json)|*.json",
            Title = "导入 prompt 库"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            var added = _library.Import(dialog.FileName, replace: false);
            LoadGroups();
            RefreshItems();
            StatusText.Text = $"已导入 {added} 项（相同 ID 的条目会跳过）";
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("导入失败：" + ex.Message, "导入", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 从文件夹批量导入 .txt / .md：文件名 → 标题，文件内容 → 内容，其余留空。
    /// 重名标题会跳过，不覆盖已有条目。
    /// </summary>
    private void ImportFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;

        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择要导入的文件夹（读取其中的 .txt / .md 文件）",
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;

        try
        {
            var recursive = RecursiveBox.IsChecked == true;
            var result = _library.ImportFolder(dialog.SelectedPath, recursive);

            LoadGroups();
            RefreshItems();

            var parts = new List<string> { $"已导入 {result.Added} 项" };
            if (result.Duplicate > 0) parts.Add($"跳过 {result.Duplicate} 项重名");
            if (result.Empty > 0) parts.Add($"跳过 {result.Empty} 个空文件");
            if (result.Failed > 0) parts.Add($"{result.Failed} 个文件读取失败");

            StatusText.Text = string.Join("，", parts) + "（文件名 → 标题，内容 → 内容，其余留空）";
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("导入文件夹失败：" + ex.Message,
                "导入文件夹", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON 文件 (*.json)|*.json",
            FileName = $"prompt-library-{DateTime.Now:yyyyMMdd}.json",
            Title = "导出 prompt 库"
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            _library.Export(dialog.FileName);
            StatusText.Text = "已导出到 " + dialog.FileName;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show("导出失败：" + ex.Message, "导出", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
