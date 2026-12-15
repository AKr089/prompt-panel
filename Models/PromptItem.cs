using System.Text.Json.Serialization;

namespace PromptPanel.Models;

public sealed class PromptItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = string.Empty;

    /// <summary>唤起面板时显示在标题下方的说明文字，无字数限制。</summary>
    public string Description { get; set; } = string.Empty;

    public string Content { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public bool Pinned { get; set; }
    public int Order { get; set; }
    public int UseCount { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public PromptItem Clone() => new()
    {
        Id = Id,
        Title = Title,
        Description = Description,
        Content = Content,
        Group = Group,
        Tags = new List<string>(Tags),
        Pinned = Pinned,
        Order = Order,
        UseCount = UseCount,
        LastUsedAt = LastUsedAt,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt
    };
}

/// <summary>面板列表里的一行：条目 + 序号（1-9 可直选）。</summary>
public sealed class RowItem
{
    public PromptItem Item { get; }
    public string IndexText { get; }
    public string Title => Item.Title;
    public string Description => Item.Description ?? string.Empty;
    public string Group => Item.Group;
    public string Content => Item.Content;

    public RowItem(PromptItem item, int index)
    {
        Item = item;
        IndexText = index <= 9 ? index.ToString() : string.Empty;
    }
}

public sealed class LibraryFile
{
    public int Version { get; set; } = 1;
    public List<PromptItem> Items { get; set; } = new();
}
