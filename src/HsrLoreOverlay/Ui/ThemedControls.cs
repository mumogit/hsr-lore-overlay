using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Ui;

internal enum ButtonKind
{
    Normal,
    /// <summary>決定など、いちばん押してほしいボタン。</summary>
    Primary,
    /// <summary>ネタバレの表示など、注意して押すボタン。</summary>
    Warning,
}

/// <summary>細い金の枠のボタン（Windows 標準のボタンの代わり）。</summary>
internal sealed class ThemedButton : Control, IButtonControl
{
    private bool _hover, _pressed;

    public ButtonKind Kind
    {
        get;
        set { field = value; Invalidate(); }
    }

    /// <summary>選択肢のボタンで、選ばれているもの（決定ボタンと同じ見た目にする）。</summary>
    public bool Checked
    {
        get;
        set { field = value; Invalidate(); }
    }

    public DialogResult DialogResult { get; set; }

    public ThemedButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        SetStyle(ControlStyles.StandardDoubleClick, false); // すばやく2回押したら2回押したことにする
        BackColor = Theme.Back;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        // 余白は文字の大きさに合わせる（DPI と表示の大きさの両方に付いてくる）
        var text = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new Size(text.Width + Font.Height * 3 / 2, text.Height + Font.Height / 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var strong = Kind == ButtonKind.Primary || Checked;
        Color back, border, text;
        if (!Enabled)
        {
            (back, border, text) = (Theme.ButtonBack, Theme.BorderInner, Theme.Future);
        }
        else if (Kind == ButtonKind.Warning)
        {
            back = _hover ? Theme.SpoilerBack : Theme.ButtonBack;
            border = _hover || Focused ? Theme.Warning : Theme.WarningBorder;
            text = Theme.Warning;
        }
        else
        {
            back = strong ? Theme.ButtonBackStrong : _hover ? Theme.Hover : Theme.ButtonBack;
            border = strong || Focused ? Theme.GoldBorder : _hover ? Theme.Ornament : Theme.Border;
            text = strong || _hover ? Theme.TextBright : Theme.ButtonText;
        }
        if (_pressed && Enabled) back = Theme.Back2;

        using (var brush = new SolidBrush(back)) g.FillRectangle(brush, ClientRectangle);
        using (var pen = new Pen(border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        if (Focused && ShowFocusCues && Enabled)
        {
            // キーボードで選んでいるときは、内側にもう1本線を引く
            using var inner = new Pen(Color.FromArgb(90, border));
            g.DrawRectangle(inner, 2, 2, Width - 5, Height - 5);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        if (DialogResult != DialogResult.None && FindForm() is { } form) form.DialogResult = DialogResult;
    }

    public void PerformClick()
    {
        if (CanSelect || Enabled) OnClick(EventArgs.Empty);
    }

    public void NotifyDefault(bool value) => Invalidate();

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData is Keys.Enter or Keys.Space && Focused)
        {
            PerformClick();
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space) e.Handled = true;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
}

/// <summary>オン・オフのスイッチ。</summary>
internal sealed class ToggleSwitch : Control
{
    private bool _hover;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.StandardClick, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        BackColor = Theme.Back;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var track = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Theme.RoundedRect(track, track.Height / 2))
        using (var back = new SolidBrush(Checked ? Theme.ButtonBackStrong : Theme.Back2))
        using (var pen = new Pen(Checked || Focused ? Theme.GoldBorder : _hover ? Theme.Ornament : Theme.Border))
        {
            g.FillPath(back, path);
            g.DrawPath(pen, path);
        }
        var pad = Math.Max(3, Height / 6);
        var knob = Height - 1 - pad * 2;
        var x = Checked ? Width - 1 - pad - knob : pad;
        using var brush = new SolidBrush(Checked ? Theme.Gold : Theme.Line);
        g.FillEllipse(brush, x, pad, knob, knob);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Focus();
        Checked = !Checked;
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Space && Focused)
        {
            Checked = !Checked;
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// <summary>
/// ホットキーの入力欄。クリック（または Enter / Space）してからキーを押すと、その組み合わせを読み取る。
/// 読み取り中は、いまのホットキーが横取りしないよう、呼び出し側で登録を外しておく（CapturingChanged）。
/// </summary>
internal sealed class HotkeyBox : Control
{
    private const int WM_SYSKEYUP = 0x0105, WM_SYSCHAR = 0x0106;
    private string _partial = "";

    /// <summary>読み取りを始めた（true）・やめた（false）。</summary>
    public event Action<bool>? CapturingChanged;

    /// <summary>組み合わせを読み取った。</summary>
    public event Action<Hotkey>? Picked;

    /// <summary>使えない組み合わせが押された。引数は理由。</summary>
    public event Action<string>? Rejected;

    public Hotkey Value
    {
        get;
        set { field = value; Invalidate(); }
    }

    public bool Capturing { get; private set; }

    /// <summary>入力欄の右に出す案内（読み取り中でないとき）。</summary>
    public string Hint { get; set; } = "クリックして変更";

    public Font? HintFont { get; set; }

    public HotkeyBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Back2;
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    /// <summary>"Ctrl+Shift+F1" を "Ctrl + Shift + F1" のように見やすくする。</summary>
    public static string Display(string text) => string.Join(" + ", text.Split('+', StringSplitOptions.TrimEntries));

    private void StartCapture()
    {
        if (Capturing) return;
        Capturing = true;
        _partial = "";
        Invalidate();
        CapturingChanged?.Invoke(true);
    }

    private void StopCapture()
    {
        if (!Capturing) return;
        Capturing = false;
        _partial = "";
        Invalidate();
        CapturingChanged?.Invoke(false);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button == MouseButtons.Left) StartCapture();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        StopCapture();
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        var mods = keyData & Keys.Modifiers;
        if (!Capturing)
        {
            if (keyData is Keys.Enter or Keys.Space)
            {
                StartCapture();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // 読み取り中は、Tab や Enter も含めてすべてのキーをここで受け取る
        if (key == Keys.Escape && mods == Keys.None)
        {
            StopCapture();
            return true;
        }
        if (key is Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin)
        {
            _partial = ModifierText(mods);
            Invalidate();
            return true;
        }
        if ((mods & (Keys.Control | Keys.Alt)) == 0)
        {
            Rejected?.Invoke("Ctrl か Alt と組み合わせてください（例: Alt + D、Ctrl + Shift + F1）");
            return true;
        }

        var text = string.Join("+", ModifierParts(mods).Append(KeyName(key)));
        if (!Hotkey.TryParse(text, out var hotkey))
        {
            Rejected?.Invoke("このキーはホットキーに使えません");
            return true;
        }
        StopCapture();
        Value = hotkey;
        Picked?.Invoke(hotkey);
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        // Alt を離したときにウィンドウのメニュー操作に入らないよう、読み取り中は Windows に渡さない
        if (Capturing && m.Msg is WM_SYSKEYUP or WM_SYSCHAR)
        {
            _partial = ModifierText(ModifierKeys);
            Invalidate();
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (!Capturing) return;
        _partial = ModifierText(ModifierKeys);
        Invalidate();
    }

    private static IEnumerable<string> ModifierParts(Keys mods)
    {
        if ((mods & Keys.Control) != 0) yield return "Ctrl";
        if ((mods & Keys.Alt) != 0) yield return "Alt";
        if ((mods & Keys.Shift) != 0) yield return "Shift";
    }

    private static string ModifierText(Keys mods)
    {
        var parts = ModifierParts(mods).ToList();
        return parts.Count == 0 ? "" : string.Join(" + ", parts) + " + …";
    }

    private static string KeyName(Keys key) => key switch
    {
        >= Keys.D0 and <= Keys.D9 => ((char)('0' + (key - Keys.D0))).ToString(),
        _ => key.ToString(),
    };

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Back2);
        var border = Capturing ? Theme.Gold : Focused ? Theme.Ornament : Theme.Border;
        using (var pen = new Pen(border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        var pad = LogicalToDeviceUnits(12);
        var rect = new Rectangle(pad, 0, Width - pad * 2, Height);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        if (Capturing)
        {
            var text = _partial.Length > 0 ? _partial : "新しい組み合わせのキーを押してください（Esc で取り消し）";
            TextRenderer.DrawText(g, text, _partial.Length > 0 ? Font : HintFont ?? Font, rect,
                                  _partial.Length > 0 ? Theme.TextBright : Theme.Gold, flags | TextFormatFlags.EndEllipsis);
            return;
        }
        var shown = Display(Value.Text ?? "");
        TextRenderer.DrawText(g, shown, Font, rect, Theme.TextBright, flags);
        var used = TextRenderer.MeasureText(g, shown, Font, Size.Empty, flags).Width + pad;
        if (rect.Width - used > 0)
        {
            TextRenderer.DrawText(g, Hint, HintFont ?? Font, new Rectangle(rect.X + used, 0, rect.Width - used, Height),
                                  Theme.SubText, flags | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        }
    }
}

/// <summary>1px の枠を描くパネル（検索窓の囲みなど）。中の入力欄にフォーカスがあると枠を明るくする。</summary>
internal sealed class FramePanel : Panel
{
    public FramePanel()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ContainsFocus ? Theme.Ornament : Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>飾り罫線だけを描くコントロール（解説の見出しの下など、レイアウトの中に置く用）。</summary>
internal sealed class OrnamentLine : Control
{
    public float LineScale { get; set; } = 1f;

    public OrnamentLine()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        Theme.DrawOrnamentLine(e.Graphics, 0, Width, Height / 2, LineScale);
    }
}

/// <summary>
/// 細い枠の入力欄（Windows 標準の枠の代わり）。中に枠のない TextBox を置く。
/// 複数行のときは縦のスクロールバーを暗い配色で出す。
/// </summary>
internal sealed class TextField : Panel
{
    private readonly TextBox _box;

    public new event EventHandler? TextChanged;

    public TextField(bool multiline)
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Back2;
        _box = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Back2,
            ForeColor = Theme.TextBright,
            Multiline = multiline,
            AcceptsReturn = multiline,
            ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None,
            WordWrap = true,
        };
        _box.TextChanged += (_, _) => TextChanged?.Invoke(this, EventArgs.Empty);
        _box.GotFocus += (_, _) => Invalidate();
        _box.LostFocus += (_, _) => Invalidate();
        _box.HandleCreated += (_, _) => NativeMethods.SetWindowTheme(_box.Handle, "DarkMode_Explorer", null);
        Controls.Add(_box);
    }

    /// <summary>中の入力欄（フォーカスを当てるときなど）。</summary>
    public TextBox Box => _box;

    public override string Text
    {
#pragma warning disable CS8765 // TextBox.Text は null を返さない
        get => _box.Text;
        set => _box.Text = value;
#pragma warning restore CS8765
    }

    public bool ReadOnly
    {
        get => _box.ReadOnly;
        set
        {
            _box.ReadOnly = value;
            _box.BackColor = Theme.Back2; // 読み取り専用でも地の色を変えない
            _box.ForeColor = value ? Theme.Text : Theme.TextBright;
            _box.TabStop = !value;
        }
    }

    public int MaxLength
    {
        get => _box.MaxLength;
        set => _box.MaxLength = value;
    }

    /// <summary>空のときに出す案内文。</summary>
    public string Cue
    {
        set
        {
            if (_box.IsHandleCreated) NativeMethods.SetCueBanner(_box, value);
            else _box.HandleCreated += (_, _) => NativeMethods.SetCueBanner(_box, value);
        }
    }

    protected override void OnFontChanged(EventArgs e)
    {
        // 中の入力欄に先に渡す（古いフォントのまま並べ直すと、捨てたフォントを使うことがある）
        _box.Font = Font;
        base.OnFontChanged(e);
    }

    /// <summary>1行の入力欄の高さ（文字の高さに上下の余白を足す）。</summary>
    public int SingleLineHeight => _box.PreferredHeight + Padding.Vertical;

    /// <summary>lines 行ぶんの高さ。</summary>
    public int HeightForLines(int lines) => Font.Height * lines + Padding.Vertical + 2;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(ContainsFocus && !ReadOnly ? Theme.Ornament : Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        _box.Focus();
    }
}

/// <summary>選択肢の1つ（表示する文と値）。</summary>
internal sealed record Choice(string Text, object? Value)
{
    public override string ToString() => Text;
}

/// <summary>
/// 一覧から選ぶプルダウン（Windows 標準の灰色の部分を、暗い地と細い枠で描き直す）。
/// 項目は Choice。押せない見出しの行は作らない（項目は全部選べる）。
/// </summary>
internal sealed class ThemedComboBox : ComboBox
{
    private const int WM_PAINT = 0x000F;
    private bool _hover;

    public ThemedComboBox()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Back2;
        ForeColor = Theme.TextBright;
        IntegralHeight = false;
        MaxDropDownItems = 14;
    }

    public object? SelectedValue2 => (SelectedItem as Choice)?.Value;

    /// <summary>値が value の項目を選ぶ（なければ何もしない）。</summary>
    public void SelectValue(object? value)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i] is Choice c && Equals(c.Value, value))
            {
                SelectedIndex = i;
                return;
            }
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.SetWindowTheme(Handle, "DarkMode_CFD", null); // 開いた一覧のスクロールバーを暗くする
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ItemHeight = Font.Height + Font.Height / 2;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
        var selected = !edit && (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? Theme.Hover : Theme.Back2)) e.Graphics.FillRectangle(back, e.Bounds);
        if (selected)
        {
            using var bar = new SolidBrush(Theme.Gold);
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y, Math.Max(2, Font.Height / 8), e.Bounds.Height);
        }
        var text = Items[e.Index]?.ToString() ?? "";
        var pad = Font.Height / 2;
        var rect = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pad * 2, e.Bounds.Height);
        var color = selected ? Theme.TextBright : Items[e.Index] is Choice { Value: null } ? Theme.SubText : edit ? Theme.TextBright : Theme.Text;
        TextRenderer.DrawText(e.Graphics, text, Font, rect, color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_PAINT || DroppedDown) return;
        // 標準の枠と▼の部分（灰色）を、暗い地と細い枠で描き直す
        using var g = Graphics.FromHwnd(Handle);
        var buttonWidth = Math.Max(SystemInformation.VerticalScrollBarWidth, Font.Height + Font.Height / 2);
        var button = new Rectangle(Width - buttonWidth - 1, 1, buttonWidth, Height - 2);
        using (var back = new SolidBrush(Theme.Back2)) g.FillRectangle(back, button);
        using (var pen = new Pen(Focused ? Theme.Ornament : _hover ? Theme.Ornament : Theme.Border))
        {
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
        // 下向きの山形
        var cx = button.X + button.Width / 2f;
        var cy = Height / 2f;
        var s = Font.Height / 5f;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var arrow = new Pen(Enabled ? Theme.SubText : Theme.Future, Math.Max(1f, Font.Height / 14f));
        g.DrawLines(arrow, [new PointF(cx - s, cy - s / 2), new PointF(cx, cy + s / 2), new PointF(cx + s, cy - s / 2)]);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}
