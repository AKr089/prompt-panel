using System.Runtime.InteropServices;
using System.Windows.Input;
using PromptPanel.Models;

namespace PromptPanel.Services;

/// <summary>全局热键注册（含启动自检）。</summary>
internal sealed class HotkeyService : IDisposable
{
    private const int HotkeyId = 0xA11;
    private IntPtr _hwnd;
    private bool _registered;

    public bool IsRegistered => _registered;
    public string Description { get; private set; } = string.Empty;

    public static uint ParseModifiers(HotkeyConfig config)
    {
        uint mods = Native.MOD_NOREPEAT;
        foreach (var m in config.Modifiers)
        {
            switch (m.Trim().ToLowerInvariant())
            {
                case "control" or "ctrl": mods |= Native.MOD_CONTROL; break;
                case "alt": mods |= Native.MOD_ALT; break;
                case "shift": mods |= Native.MOD_SHIFT; break;
                case "win" or "windows": mods |= Native.MOD_WIN; break;
            }
        }
        return mods;
    }

    public static uint ParseKey(HotkeyConfig config) => TryParseKey(config.Key, out var vk) ? vk : (uint)'P';

    /// <summary>键名 → 虚拟键码。支持 A-Z、0-9、F1-F24 及常用功能键。</summary>
    public static bool TryParseKey(string? name, out uint vk)
    {
        vk = 0;
        if (string.IsNullOrWhiteSpace(name)) return false;

        var key = name.Trim();
        if (key.Length == 1)
        {
            var c = char.ToUpperInvariant(key[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
        }

        return NamedKeys.TryGetValue(key, out vk);
    }

    /// <summary>
    /// 是否至少识别出一个真正的修饰键。
    /// 配置里写成 "Meta" 之类无法识别的名字会被 ParseModifiers 静默忽略，
    /// 此时注册出来的就是一个没有修饰键的单键，会抢占正常打字，必须判为无效。
    /// </summary>
    public static bool HasKnownModifier(HotkeyConfig config)
    {
        const uint all = Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_SHIFT | Native.MOD_WIN;
        return (ParseModifiers(config) & all) != 0;
    }

    /// <summary>配置是否可用于注册：至少一个可识别的修饰键 + 主键可识别。</summary>
    public static bool IsValid(HotkeyConfig config) =>
        config.Modifiers.Count > 0 && HasKnownModifier(config) && TryParseKey(config.Key, out _);

    /// <summary>把 WPF 的 Key 转为配置里使用的键名。</summary>
    public static string KeyToName(Key key)
    {
        if (key >= Key.A && key <= Key.Z) return key.ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((int)key - (int)Key.D0).ToString();
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return ((int)key - (int)Key.NumPad0).ToString();
        return key.ToString(); // F1-F24、Space、Tab、Up 等与 NamedKeys 的键名一致
    }

    private static readonly Dictionary<string, uint> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Back"] = 0x08, ["Tab"] = 0x09, ["Enter"] = 0x0D, ["Escape"] = 0x1B,
        ["Space"] = 0x20, ["PageUp"] = 0x21, ["PageDown"] = 0x22, ["End"] = 0x23,
        ["Home"] = 0x24, ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        ["Insert"] = 0x2D, ["Delete"] = 0x2E,
        ["OemSemicolon"] = 0xBA, ["OemPlus"] = 0xBB, ["OemComma"] = 0xBC, ["OemMinus"] = 0xBD,
        ["OemPeriod"] = 0xBE, ["OemQuestion"] = 0xBF, ["OemTilde"] = 0xC0,
        ["OemOpenBrackets"] = 0xDB, ["OemPipe"] = 0xDC, ["OemCloseBrackets"] = 0xDD,
        ["OemQuotes"] = 0xDE
    };

    static HotkeyService()
    {
        for (uint i = 1; i <= 24; i++) NamedKeys[$"F{i}"] = 0x6F + i; // F1 = 0x70
    }

    public static string Describe(HotkeyConfig config)
    {
        var parts = config.Modifiers.Select(m => m switch
        {
            var s when s.Equals("Control", StringComparison.OrdinalIgnoreCase) => "Ctrl",
            var s when s.Equals("Win", StringComparison.OrdinalIgnoreCase) => "Win",
            var s when s.Equals("Alt", StringComparison.OrdinalIgnoreCase) => "Alt",
            var s when s.Equals("Shift", StringComparison.OrdinalIgnoreCase) => "Shift",
            _ => m
        });

        // 单字符键统一大写显示，功能键保持原样（Space / F1 / PageUp）
        var keyName = config.Key.Length == 1 ? config.Key.ToUpperInvariant() : config.Key;
        return string.Join("+", parts) + "+" + keyName;
    }

    /// <summary>注册热键。失败时返回 false，并通过 error 输出 Win32 错误码（-1 表示配置本身无效）。</summary>
    public bool Register(IntPtr hwnd, HotkeyConfig config, out int error)
    {
        Unregister();
        _hwnd = hwnd;
        Description = Describe(config);

        if (!TryParseKey(config.Key, out var vk) || !HasKnownModifier(config))
        {
            error = -1;
            Log.Write($"hotkey FAILED: {Description} (invalid config)");
            return false;
        }

        var mods = ParseModifiers(config);
        _registered = Native.RegisterHotKey(hwnd, HotkeyId, mods, vk);
        error = _registered ? 0 : Marshal.GetLastWin32Error();
        Log.Write(_registered
            ? $"hotkey registered: {Description}"
            : $"hotkey FAILED: {Description} (win32 error {error})");
        return _registered;
    }

    public bool IsHotkeyMessage(IntPtr wParam) => wParam.ToInt64() == HotkeyId;

    public void Unregister()
    {
        if (_registered && _hwnd != IntPtr.Zero)
        {
            Native.UnregisterHotKey(_hwnd, HotkeyId);
            _registered = false;
        }
    }

    public void Dispose() => Unregister();
}
