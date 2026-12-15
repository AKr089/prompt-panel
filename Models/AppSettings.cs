using System.Text.Json.Serialization;

namespace PromptPanel.Models;

public enum InjectStrategy
{
    /// <summary>先试 UIA 插入，失败降级剪贴板，再降级键入。</summary>
    Auto,
    UiaInsert,
    ClipboardPaste,
    TypeUnicode
}

public sealed class HotkeyConfig
{
    /// <summary>
    /// 默认 Ctrl+Alt+P。原先的 Ctrl+Win+P 未被系统占用，但在部分机器上会被
    /// 远程控制 / 截图类软件抢占，因此改为兼容性更好的 Ctrl+Alt。
    /// </summary>
    public List<string> Modifiers { get; set; } = new() { "Control", "Alt" };
    public string Key { get; set; } = "P";
}

public sealed class PanelConfig
{
    public double Width { get; set; } = 360;
    public double HeightRatio { get; set; } = 0.6;
    public double EdgeMargin { get; set; } = 12;

    /// <summary>
    /// 拖拽后的位置偏移（逻辑像素，相对「贴右边缘 + 垂直居中」的默认位置）。
    /// 0,0 表示默认位置；双击面板标题栏可复位。
    /// </summary>
    public double DragOffsetX { get; set; } = 0;
    public double DragOffsetY { get; set; } = 0;

    /// <summary>
    /// 面板底色的不透明度（0.2 ~ 1.0）。
    /// 只作用于面板背景，文字保持不透明，调低后可以边看面板边看下面的内容。
    /// 1.0 为完全不透明。
    /// </summary>
    public double Opacity { get; set; } = 1.0;
}

public sealed class InjectConfig
{
    public bool RestoreClipboard { get; set; } = true;
    public int UiaTimeoutMs { get; set; } = 150;
}

public sealed class AppProfile
{
    public InjectStrategy Strategy { get; set; } = InjectStrategy.Auto;

    /// <summary>
    /// 粘贴后多久还原剪贴板（毫秒）。
    /// 浏览器富文本、远程桌面这类异步读剪贴板的目标，300ms 会来不及读就被还原，
    /// 表现为「粘贴了个空」。默认给到 900ms，VS Code / RDP 用 1500ms。
    /// </summary>
    public int RestoreDelayMs { get; set; } = 900;

    public int KeyDelayMs { get; set; } = 20;
}

public sealed class AppSettings
{
    public int Version { get; set; } = 2;
    public HotkeyConfig Hotkey { get; set; } = new();
    public PanelConfig Panel { get; set; } = new();
    public InjectConfig Inject { get; set; } = new();
    public Dictionary<string, AppProfile> AppProfiles { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AutoStart { get; set; } = false;
    public bool LogEnabled { get; set; } = true;

    /// <summary>主快捷键被占用并已降级过，之后不再重复弹气泡打扰。</summary>
    public bool HotkeyFallbackNotified { get; set; } = false;

    /// <summary>取目标程序的适配配置；未命中时返回 Auto 默认值。</summary>
    public AppProfile ResolveProfile(string processName)
    {
        if (!string.IsNullOrEmpty(processName) && AppProfiles.TryGetValue(processName, out var p))
            return p;
        return new AppProfile { Strategy = InjectStrategy.Auto };
    }

    public static Dictionary<string, AppProfile> CreateDefaultProfiles() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome.exe"] = new AppProfile { Strategy = InjectStrategy.Auto, RestoreDelayMs = 900 },
        ["msedge.exe"] = new AppProfile { Strategy = InjectStrategy.Auto, RestoreDelayMs = 900 },
        ["firefox.exe"] = new AppProfile { Strategy = InjectStrategy.Auto, RestoreDelayMs = 900 },
        ["WeChat.exe"] = new AppProfile { Strategy = InjectStrategy.ClipboardPaste, RestoreDelayMs = 900 },
        ["Weixin.exe"] = new AppProfile { Strategy = InjectStrategy.ClipboardPaste, RestoreDelayMs = 900 },
        // 微信 4.x 的实际进程名是 WeChatAppEx.exe，漏配会退回默认 Auto
        ["WeChatAppEx.exe"] = new AppProfile { Strategy = InjectStrategy.ClipboardPaste, RestoreDelayMs = 900 },
        ["WINWORD.EXE"] = new AppProfile { Strategy = InjectStrategy.ClipboardPaste, RestoreDelayMs = 900 },
        ["Code.exe"] = new AppProfile { Strategy = InjectStrategy.ClipboardPaste, RestoreDelayMs = 1500 },
        ["mstsc.exe"] = new AppProfile { Strategy = InjectStrategy.ClipboardPaste, RestoreDelayMs = 1500, KeyDelayMs = 20 }
    };
}
