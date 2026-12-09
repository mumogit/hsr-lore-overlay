namespace HsrLoreOverlay.App;

/// <summary>ホットキーの組み合わせ（RegisterHotKey の修飾キーと仮想キー）。</summary>
internal readonly record struct Hotkey(uint Modifiers, Keys Key, string Text)
{
    public const uint ModAlt = 0x1, ModControl = 0x2, ModShift = 0x4, ModWin = 0x8, ModNoRepeat = 0x4000;

    /// <summary>"Alt+D"、"Ctrl+Shift+F1" のような文字列を読む。</summary>
    public static bool TryParse(string text, out Hotkey hotkey)
    {
        hotkey = default;
        uint mods = 0;
        var key = Keys.None;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "alt": mods |= ModAlt; break;
                case "ctrl" or "control": mods |= ModControl; break;
                case "shift": mods |= ModShift; break;
                case "win": mods |= ModWin; break;
                default:
                    if (key != Keys.None) return false;
                    if (part.Length == 1 && char.IsAsciiDigit(part[0])) key = Keys.D0 + (part[0] - '0');
                    else if (part.All(char.IsAsciiDigit) || !Enum.TryParse(part, ignoreCase: true, out key)) return false;
                    break;
            }
        }
        if (key is Keys.None or Keys.Alt or Keys.Control or Keys.Shift) return false;
        hotkey = new Hotkey(mods, key, text);
        return true;
    }
}

/// <summary>グローバルホットキーを受け取るための、画面に出ないウィンドウ。</summary>
internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    private const int HotkeyId = 1;
    private bool _registered;

    public event EventHandler? Pressed;

    public HotkeyWindow()
    {
        CreateHandle(new CreateParams { Parent = NativeMethods.HWND_MESSAGE });
    }

    public bool Register(Hotkey hotkey)
    {
        Unregister();
        _registered = NativeMethods.RegisterHotKey(Handle, HotkeyId, hotkey.Modifiers | Hotkey.ModNoRepeat, (uint)hotkey.Key);
        return _registered;
    }

    public void Unregister()
    {
        if (_registered) NativeMethods.UnregisterHotKey(Handle, HotkeyId);
        _registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam == HotkeyId) Pressed?.Invoke(this, EventArgs.Empty);
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}
