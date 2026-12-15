using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json;
using PromptPanel.Models;

namespace PromptPanel.Services;

/// <summary>prompt 库读写（设计文档 §8）：JSON、原子写入、自动备份、回收站。</summary>
public sealed class LibraryStore
{
    private const int MaxBackups = 20;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public ObservableCollection<PromptItem> Items { get; } = new();

    public event EventHandler? Changed;

    public void Load()
    {
        AppPaths.EnsureDirectories();
        Items.Clear();

        if (!File.Exists(AppPaths.LibraryFile))
        {
            SeedDefaults();
            Save();
            return;
        }

        try
        {
            var json = File.ReadAllText(AppPaths.LibraryFile);
            var file = JsonSerializer.Deserialize<LibraryFile>(json, JsonOptions);
            if (file?.Items != null)
            {
                foreach (var item in file.Items)
                    Items.Add(item);
            }
        }
        catch (Exception ex)
        {
            Log.Write("library load failed: " + ex.Message);
        }

        if (Items.Count == 0)
        {
            SeedDefaults();
            Save();
        }
    }

    private void SeedDefaults()
    {
        Items.Add(new PromptItem
        {
            Title = "示例：润色这段话",
            Description = "把选中的文字改写得更简洁、书面化，保持原意",
            Group = "写作",
            Content = "请把下面这段文字改写得更简洁、书面化，保持原意：\n\n{selection}",
            Pinned = true,
            Order = 0
        });
        Items.Add(new PromptItem
        {
            Title = "示例：翻译成中文",
            Description = "只输出译文，不加任何解释",
            Group = "通用",
            Content = "请把下面的内容翻译成简体中文，只输出译文：\n\n{selection}",
            Order = 1
        });
    }

    public IEnumerable<PromptItem> Sorted() =>
        Items.OrderByDescending(i => i.Pinned).ThenBy(i => i.Order).ThenBy(i => i.Title);

    public void Save(bool backup = true)
    {
        AppPaths.EnsureDirectories();
        try
        {
            if (backup) BackupCurrent();
            var file = new LibraryFile { Items = Items.ToList() };
            var json = JsonSerializer.Serialize(file, JsonOptions);
            var temp = AppPaths.LibraryFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, AppPaths.LibraryFile, true);
            Log.Write($"library saved ({Items.Count} items)");
        }
        catch (Exception ex)
        {
            Log.Write("library save failed: " + ex.Message);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void BackupCurrent()
    {
        try
        {
            if (!File.Exists(AppPaths.LibraryFile)) return;
            var name = $"library-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            File.Copy(AppPaths.LibraryFile, Path.Combine(AppPaths.BackupDir, name), true);

            var old = new DirectoryInfo(AppPaths.BackupDir)
                .GetFiles("library-*.json")
                .OrderByDescending(f => f.CreationTime)
                .Skip(MaxBackups);
            foreach (var f in old)
            {
                try { f.Delete(); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            Log.Write("backup failed: " + ex.Message);
        }
    }

    public void Add(PromptItem item)
    {
        item.Order = Items.Count == 0 ? 0 : Items.Max(i => i.Order) + 1;
        Items.Add(item);
        Save();
    }

    public void Update(PromptItem item)
    {
        item.UpdatedAt = DateTime.Now;
        Save();
    }

    /// <summary>软删除：移入 trash 目录，可从管理窗口恢复。</summary>
    public void Delete(PromptItem item)
    {
        try
        {
            var path = Path.Combine(AppPaths.TrashDir, $"item-{DateTime.Now:yyyyMMdd-HHmmss}-{item.Id}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(item, JsonOptions));
        }
        catch (Exception ex)
        {
            Log.Write("trash write failed: " + ex.Message);
        }

        Items.Remove(item);
        Save();
    }

    /// <summary>读取回收站条目（连同磁盘上的文件路径，便于单条恢复 / 清空）。</summary>
    public IReadOnlyList<TrashEntry> LoadTrashEntries()
    {
        var list = new List<TrashEntry>();
        try
        {
            foreach (var file in Directory.GetFiles(AppPaths.TrashDir, "item-*.json"))
            {
                try
                {
                    var item = JsonSerializer.Deserialize<PromptItem>(File.ReadAllText(file), JsonOptions);
                    if (item != null) list.Add(new TrashEntry(item, file));
                }
                catch { /* 单个文件损坏不影响其余条目 */ }
            }
        }
        catch { /* ignore */ }
        return list.OrderByDescending(e => e.Item.UpdatedAt).ToList();
    }

    /// <summary>
    /// 把选中的回收站条目恢复回库。
    /// 与库中已有条目 ID 相同的会被跳过（保留回收站文件，避免静默丢数据）。
    /// </summary>
    public int RestoreFromTrash(IEnumerable<TrashEntry> entries)
    {
        var existing = new HashSet<string>(Items.Select(i => i.Id));
        var restored = 0;

        foreach (var entry in entries)
        {
            if (existing.Contains(entry.Item.Id)) continue;

            entry.Item.Order = Items.Count == 0 ? 0 : Items.Max(i => i.Order) + 1;
            Items.Add(entry.Item);
            existing.Add(entry.Item.Id);

            try { File.Delete(entry.Path); } catch { /* ignore */ }
            restored++;
        }

        if (restored > 0) Save();
        return restored;
    }

    /// <summary>清空回收站，返回删除的文件数。</summary>
    public int ClearTrash()
    {
        var removed = 0;
        try
        {
            foreach (var file in Directory.GetFiles(AppPaths.TrashDir, "item-*.json"))
            {
                try { File.Delete(file); removed++; } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
        return removed;
    }

    /// <summary>在给定序列内上移/下移一项，并重新归一化 Order。</summary>
    public void Move(PromptItem item, int delta, IReadOnlyList<PromptItem> scope)
    {
        // 先归一化：两条 Order 相同时交换等于没换，排序按钮会「没反应」
        NormalizeOrder();

        var index = -1;
        for (var i = 0; i < scope.Count; i++)
        {
            if (ReferenceEquals(scope[i], item)) { index = i; break; }
        }

        var target = index + delta;
        if (index < 0 || target < 0 || target >= scope.Count) return;

        var other = scope[target];

        // 不允许跨越「置顶 / 未置顶」边界，置顶状态需单独切换
        if (item.Pinned != other.Pinned) return;

        (item.Order, other.Order) = (other.Order, item.Order);
        Save();
    }

    public void NormalizeOrder()
    {
        var index = 0;
        foreach (var item in Sorted())
            item.Order = index++;
    }

    public void Export(string path)
    {
        var file = new LibraryFile { Items = Items.ToList() };
        File.WriteAllText(path, JsonSerializer.Serialize(file, JsonOptions));
        Log.Write("library exported: " + path);
    }

    public int Import(string path, bool replace)
    {
        var file = JsonSerializer.Deserialize<LibraryFile>(File.ReadAllText(path), JsonOptions);
        if (file?.Items == null) return 0;

        if (replace) Items.Clear();

        var added = 0;
        var existing = new HashSet<string>(Items.Select(i => i.Id));
        foreach (var item in file.Items)
        {
            if (existing.Contains(item.Id)) continue;
            item.Order = Items.Count == 0 ? 0 : Items.Max(i => i.Order) + 1;
            Items.Add(item);
            added++;
        }

        Save();
        return added;
    }

    /// <summary>
    /// 从文件夹批量导入：文件名（去掉扩展名）→ 标题，文件内容 → 内容，其余字段留空。
    /// 只读 .txt / .md；标题与已有条目或本次已导入的条目重名时跳过，不覆盖。
    /// </summary>
    public FolderImportResult ImportFolder(string directory, bool recursive)
    {
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("文件夹不存在：" + directory);

        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".txt", ".md" };
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

        var files = Directory.EnumerateFiles(directory, "*", option)
            .Where(f => extensions.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var titles = new HashSet<string>(
            Items.Where(i => !string.IsNullOrWhiteSpace(i.Title)).Select(i => i.Title),
            StringComparer.OrdinalIgnoreCase);

        var nextOrder = Items.Count == 0 ? 0 : Items.Max(i => i.Order) + 1;
        int added = 0, duplicate = 0, empty = 0, failed = 0;

        foreach (var file in files)
        {
            var title = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(title))
            {
                failed++;
                continue;
            }

            if (titles.Contains(title))
            {
                duplicate++;
                continue;
            }

            string content;
            try
            {
                content = ReadTextWithFallback(file);
            }
            catch (Exception ex)
            {
                Log.Write($"folder import: read failed {file}: {ex.Message}");
                failed++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(content))
            {
                empty++;
                continue;
            }

            Items.Add(new PromptItem
            {
                Title = title,
                Content = content,
                Order = nextOrder++
            });

            titles.Add(title);
            added++;
        }

        if (added > 0) Save();
        Log.Write($"folder import: {directory} recursive={recursive} added={added} " +
                  $"duplicate={duplicate} empty={empty} failed={failed}");

        return new FolderImportResult(added, duplicate, empty, failed);
    }

    /// <summary>
    /// 读文本文件并尽量猜对编码：先按 UTF-8 严格解码，失败则退回 GB18030
    /// （国内常见的 txt / md 编码），再失败才用容错解码。
    /// </summary>
    private static string ReadTextWithFallback(string path)
    {
        var bytes = File.ReadAllBytes(path);

        // 有 BOM 时交给框架按 BOM 识别
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return File.ReadAllText(path);

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 不是合法 UTF-8，当作 GB18030 / GBK 处理
        }

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding("gb18030").GetString(bytes);
        }
        catch (Exception ex)
        {
            Log.Write("folder import: gb18030 unavailable, fallback to utf8: " + ex.Message);
            return new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(bytes);
        }
    }
}

/// <summary>文件夹导入结果统计。</summary>
public sealed record FolderImportResult(int Added, int Duplicate, int Empty, int Failed);

/// <summary>回收站条目：内容 + 磁盘文件路径。</summary>
public sealed record TrashEntry(PromptItem Item, string Path);
