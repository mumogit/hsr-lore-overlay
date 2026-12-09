using System.Drawing.Drawing2D;
using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 使い方の説明の中身。キーの形・光った文字・囲む四角・≡ を自前の線と図形で描き、その右に短い説明を置く。
/// ゲームの画像は使わない。オーバーレイの中のカード（<see cref="HelpCard"/>）と、単独のダイアログ（<see cref="HelpDialog"/>）で使う。
/// </summary>
internal sealed class HelpView : Control
{
    private enum Figure { Keys, Highlight, Drag, Menu }

    private sealed record Row(Figure Figure, string Keys, string Text);

    private Row[] _rows = [];
    private float _scale = 1f;
    private Font? _body, _key, _small, _glyph;

    public HelpView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Back;
        HotkeyText = "Alt+D";
    }

    /// <summary>呼び出しのホットキー（設定のもの。例: "Alt+D"）。</summary>
    public string HotkeyText
    {
        get;
        set
        {
            field = value;
            _rows =
            [
                new(Figure.Keys, value, "画面を取り込みます。もう一度押すと閉じます。"),
                new(Figure.Highlight, "", "光った文字をクリックすると、解説が出ます。"),
                new(Figure.Keys, "Ctrl+F", "用語を検索します。"),
                new(Figure.Drag, "", "光っていない所をドラッグで囲むと、その文字で検索します。見つからなければ、追加を申請できます。"),
                new(Figure.Menu, "", "設定・進行度・用語の索引・不具合の報告など。"),
                new(Figure.Keys, "Esc", "閉じます。"),
            ];
            Invalidate();
        }
    }

    /// <summary>下に添える一言（なければ出さない）。</summary>
    // 2行目: Windows 11 は新しいアプリのアイコンを「^」（隠れているインジケーター）の中に入れるので、見つけ方を添える
    public string? Note { get; set; } = "この説明は、≡ のメニューの「使い方」からいつでも開けます。\n"
                                       + "通知領域のアイコン（見えないときはタスクバーの右の「^」の中）からも、設定や終了ができます。";

    private int Si(float v) => (int)Math.Round(v * _scale);

    /// <summary>大きさの倍率（DPI と表示の大きさ）を決め、フォントを作り直す。</summary>
    public void ApplyScale(float scale)
    {
        _scale = scale;
        if (!Theme.NeedsFont(_body, Si(14))) return;
        foreach (var f in new[] { _body, _key, _small, _glyph }) f?.Dispose();
        _body = Theme.Font(Si(14));
        _key = Theme.Font(Si(12.5f));
        _small = Theme.Font(Si(12.5f));
        _glyph = new Font("Segoe MDL2 Assets", Si(13), FontStyle.Regular, GraphicsUnit.Pixel);
        Invalidate();
    }

    private int IconColumn => Si(130);
    private int RowGap => Si(14);

    /// <summary>幅 width のときの高さ。</summary>
    public int HeightFor(int width)
    {
        if (_body is null) ApplyScale(_scale);
        var textWidth = Math.Max(Si(40), width - IconColumn);
        var y = 0;
        foreach (var row in _rows)
        {
            y += RowHeight(row, textWidth) + RowGap;
        }
        if (Note is not null) y += Si(6) + TextRenderer.MeasureText(Note, _small, new Size(width, 0), Flags).Height;
        else y -= RowGap;
        return y;
    }

    private const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

    private int IconHeight => Si(28);

    private int RowHeight(Row row, int textWidth) =>
        Math.Max(IconHeight, TextRenderer.MeasureText(row.Text, _body, new Size(textWidth, 0), Flags).Height);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_body is null) ApplyScale(_scale);
        var g = e.Graphics;
        var textWidth = Math.Max(Si(40), Width - IconColumn);
        var y = 0;
        foreach (var row in _rows)
        {
            var height = RowHeight(row, textWidth);
            // 図は行の上に置き、1行の説明は図の高さの中央にそろえる
            DrawIcon(g, row, new Rectangle(0, y, IconColumn - Si(14), IconHeight));
            var textHeight = TextRenderer.MeasureText(row.Text, _body, new Size(textWidth, 0), Flags).Height;
            var textTop = textHeight >= IconHeight ? y : y + (IconHeight - textHeight) / 2;
            TextRenderer.DrawText(g, row.Text, _body, new Rectangle(IconColumn, textTop, textWidth, height), Theme.Text, Flags);
            y += height + RowGap;
        }
        if (Note is not null)
        {
            Theme.DrawDots(g, 0, Width, y - RowGap / 2, _scale);
            TextRenderer.DrawText(g, Note, _small, new Rectangle(0, y + Si(6), Width, Height), Theme.SubText, Flags);
        }
    }

    private void DrawIcon(Graphics g, Row row, Rectangle r)
    {
        switch (row.Figure)
        {
            case Figure.Keys:
                DrawKeys(g, row.Keys, r);
                break;
            case Figure.Highlight:
            {
                // 静止画の上のハイライトと同じ色の四角に「用語」
                var box = new Rectangle(r.X, r.Y, Si(64), r.Height);
                using (var fill = new SolidBrush(Theme.HighlightFill)) g.FillRectangle(fill, box);
                using (var pen = new Pen(Theme.HighlightBorder, Math.Max(1, Si(2))) { Alignment = PenAlignment.Inset }) g.DrawRectangle(pen, box);
                TextRenderer.DrawText(g, "用語", _key, box, Theme.TextBright, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                DrawPointer(g, new Point(box.Right - Si(10), box.Bottom - Si(8)));
                break;
            }
            case Figure.Drag:
            {
                // ドラッグで囲んでいる四角（金の点線）
                var box = new Rectangle(r.X, r.Y, Si(96), r.Height);
                using (var fill = new SolidBrush(Theme.SelectionFill)) g.FillRectangle(fill, box);
                using (var pen = new Pen(Theme.Gold, Math.Max(1, Si(2))) { DashStyle = DashStyle.Dot, Alignment = PenAlignment.Inset }) g.DrawRectangle(pen, box);
                TextRenderer.DrawText(g, "文字", _key, box, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                DrawPointer(g, new Point(box.Right - Si(4), box.Bottom - Si(4)));
                break;
            }
            case Figure.Menu:
                DrawCap(g, "", _glyph!, r.X, r);
                break;
        }
    }

    /// <summary>「Alt」「+」「D」のように、キーごとに枠を描く。</summary>
    private void DrawKeys(Graphics g, string keys, Rectangle r)
    {
        var x = r.X;
        var parts = keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
            {
                var plus = TextRenderer.MeasureText("+", _key, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, "+", _key, new Rectangle(x + Si(3), r.Y, plus.Width, r.Height), Theme.SubText,
                                      TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                x += plus.Width + Si(6);
            }
            x = DrawCap(g, parts[i], _key!, x, r);
        }
    }

    /// <summary>キーの形（角の丸い四角）。返り値は右端。</summary>
    private int DrawCap(Graphics g, string text, Font font, int x, Rectangle r)
    {
        var size = TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        var cap = new Rectangle(x, r.Y, Math.Max(r.Height, size.Width + Si(16)), r.Height);
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.RoundedRect(cap, Si(5)))
        using (var back = new SolidBrush(Theme.Back2))
        using (var pen = new Pen(Theme.Ornament))
        {
            g.FillPath(back, path);
            g.DrawPath(pen, path);
        }
        // 下の縁を少し厚く見せる（キーらしく）
        using (var shade = new Pen(Theme.Border, Math.Max(1, Si(2))))
        {
            g.DrawLine(shade, cap.X + Si(4), cap.Bottom - Si(1), cap.Right - Si(4), cap.Bottom - Si(1));
        }
        g.SmoothingMode = smoothing;
        TextRenderer.DrawText(g, text, font, cap, Theme.TextBright,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        return cap.Right;
    }

    /// <summary>マウスの矢印（先を tip に置く）。</summary>
    private void DrawPointer(Graphics g, Point tip)
    {
        var s = _scale;
        PointF P(float x, float y) => new(tip.X + x * s, tip.Y + y * s);
        var points = new[] { P(0, 0), P(0, 15), P(4, 11.5f), P(7, 17.5f), P(9.5f, 16.5f), P(6.5f, 10.5f), P(11.5f, 10.5f) };
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(Theme.TextBright)) g.FillPolygon(fill, points);
        using (var pen = new Pen(Theme.Back, Math.Max(1f, s))) g.DrawPolygon(pen, points);
        g.SmoothingMode = smoothing;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in new[] { _body, _key, _small, _glyph }) f?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// オーバーレイの中に出す、使い方の説明のカード。オーバーレイは別のウィンドウに切り替えると閉じるので、ダイアログではなく中に描く。
/// 「閉じる」か Esc（呼び出し側）で閉じる。
/// </summary>
internal sealed class HelpCard : Panel
{
    private readonly HelpView _view = new();
    private readonly ThemedButton _close = new() { Text = "閉じる", Kind = ButtonKind.Primary };
    private float _scale = 1f;
    private Font? _titleFont, _buttonFont;

    public event EventHandler? CloseRequested;

    public HelpCard(string hotkeyText)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Back;
        _view.HotkeyText = hotkeyText;
        _close.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        Controls.Add(_view);
        Controls.Add(_close);
    }

    public ThemedButton CloseButton => _close;

    private int Si(float v) => (int)Math.Round(v * _scale);

    /// <summary>
    /// 大きさを決め、area（親のクライアント座標）の中央に置く。area に収まらなければ、親全体の中央に置き、
    /// それでも高さが収まらなければ小さくする（小さい画面で表示を大きくしたとき）。
    /// </summary>
    public void ApplyScale(float scale, Rectangle area, Size parent)
    {
        var s = scale;
        LayoutCard(s, parent.Width);
        while (Height > parent.Height - (int)(24 * s) && s > scale * 0.5f)
        {
            s *= 0.9f;
            LayoutCard(s, parent.Width);
        }
        var place = Width <= area.Width && Height <= area.Height ? area : new Rectangle(Point.Empty, parent);
        Location = new Point(place.X + (place.Width - Width) / 2, place.Y + Math.Max(0, (place.Height - Height) / 2));
    }

    private void LayoutCard(float scale, int parentWidth)
    {
        _scale = scale;
        if (Theme.NeedsFont(_titleFont, Si(18)))
        {
            _titleFont?.Dispose();
            _titleFont = Theme.Font(Si(18));
            var old = _buttonFont;
            _buttonFont = Theme.Font(Si(14));
            _close.Font = _buttonFont;
            old?.Dispose();
        }
        _view.ApplyScale(scale);
        var pad = Si(28);
        var width = Math.Min(Si(560), parentWidth - Si(24));
        var inner = width - pad * 2;
        var top = Si(20) + _titleFont!.Height + Si(30);
        var viewHeight = _view.HeightFor(inner);
        _view.Bounds = new Rectangle(pad, top, inner, viewHeight);
        var button = _close.GetPreferredSize(Size.Empty);
        button = new Size(Math.Max(button.Width, Si(120)), Math.Max(button.Height, Si(34)));
        _close.Bounds = new Rectangle((width - button.Width) / 2, _view.Bottom + Si(24), button.Width, button.Height);
        Size = new Size(width, _close.Bottom + Si(22));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        Theme.DrawFrame(g, ClientRectangle, Math.Max(3, Si(4)));
        var titleTop = Si(20);
        TextRenderer.DrawText(g, "使い方", _titleFont, new Rectangle(0, titleTop, Width, _titleFont!.Height), Theme.Gold,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        Theme.DrawOrnamentLine(g, Si(28), Width - Si(28), titleTop + _titleFont.Height + Si(10), _scale);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont?.Dispose();
            _buttonFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// 使い方の説明の単独のダイアログ（通知領域のメニューなど、オーバーレイの外から開くとき）。
/// </summary>
internal sealed class HelpDialog : ThemedDialog
{
    private readonly HelpView _view = new() { Note = null };
    private readonly ThemedButton _close = new() { Text = "閉じる", Kind = ButtonKind.Primary, DialogResult = DialogResult.OK };

    internal HelpDialog(string hotkeyText) : base("使い方")
    {
        _view.HotkeyText = hotkeyText;
        Controls.Add(_view);
        Controls.Add(_close);
        AcceptButton = _close;
        ActiveControl = _close;
    }

    /// <summary>使い方の説明を開く（閉じるまで待つ）。hotkeyText は設定のホットキー（例: "Alt+D"）。</summary>
    public static void ShowHelp(string hotkeyText)
    {
        using var dialog = new HelpDialog(hotkeyText);
        dialog.ShowDialog();
    }

    /// <summary>
    /// まだ一度も出していなければ、使い方の説明を開き、出したことを設定に保存する。出したら true。
    /// （今はオーバーレイを最初に開いたときに中のカードで出す。オーバーレイの外で最初に出したいときに使う）
    /// </summary>
    public static bool ShowFirstTime(Settings settings, string hotkeyText)
    {
        if (settings.HelpShown) return false;
        settings.HelpShown = true;
        settings.TrySave();
        ShowHelp(hotkeyText);
        return true;
    }

    protected override void LayoutContent()
    {
        _view.ApplyScale(DeviceDpi / 96f);
        var width = Si(500);
        _view.Bounds = new Rectangle(PadX, ContentTop + Si(4), width, _view.HeightFor(width));
        var button = ButtonSize(_close, Si(120));
        _close.Bounds = new Rectangle(PadX + (width - button.Width) / 2, _view.Bottom + Si(26), button.Width, button.Height);
        ClientSize = new Size(width + PadX * 2, _close.Bottom + Si(22));
    }
}
