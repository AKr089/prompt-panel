using System.Windows;
using PromptPanel.Services;

namespace PromptPanel.Views;

/// <summary>
/// 回收站窗口：支持单条 / 多选恢复、全部恢复、清空。
/// 之前的实现只能用 MessageBox 列出前 20 条并「全部恢复」，没法挑单条，也没法清空。
/// </summary>
public partial class TrashWindow : Window
{
    private readonly LibraryStore _library;
    private List<TrashEntry> _entries = new();

    public TrashWindow(LibraryStore library)
    {
        InitializeComponent();
        _library = library;
        Reload();
    }

    private void Reload()
    {
        _entries = _library.LoadTrashEntries().ToList();
        TrashList.ItemsSource = _entries;

        HeaderText.Text = _entries.Count == 0
            ? "回收站是空的。"
            : $"共 {_entries.Count} 项。按住 Ctrl / Shift 可多选。";

        var hasItems = _entries.Count > 0;
        RestoreButton.IsEnabled = hasItems;
        RestoreAllButton.IsEnabled = hasItems;
        ClearButton.IsEnabled = hasItems;
    }

    private void Restore_Click(object sender, RoutedEventArgs e) =>
        Restore(TrashList.SelectedItems.Cast<TrashEntry>());

    private void RestoreAll_Click(object sender, RoutedEventArgs e) => Restore(_entries);

    private void Restore(IEnumerable<TrashEntry> entries)
    {
        var list = entries.ToList();
        if (list.Count == 0)
        {
            StatusText.Text = "请先选中要恢复的条目。";
            return;
        }

        var restored = _library.RestoreFromTrash(list);
        Reload();

        StatusText.Text = restored == list.Count
            ? $"已恢复 {restored} 项。"
            : $"已恢复 {restored} 项，{list.Count - restored} 项因与库中条目 ID 重复被跳过（文件仍留在回收站）。";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_entries.Count == 0) return;

        var result = System.Windows.MessageBox.Show(
            $"确定清空回收站？{_entries.Count} 项将被永久删除，无法恢复。",
            "清空回收站", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (result != MessageBoxResult.OK) return;

        var removed = _library.ClearTrash();
        Reload();
        StatusText.Text = $"已永久删除 {removed} 项。";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
