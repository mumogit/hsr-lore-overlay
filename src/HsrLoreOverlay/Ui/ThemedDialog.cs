using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 枠のないダイアログの土台。細い金の二重枠、中央の見出し、見出しの下の飾り罫線を描く。
/// 見出しのあたりをドラッグすると動かせる。Esc で閉じる。
/// 大きさは表示中のモニターのDPIで決める（派生クラスの LayoutContent で並べ、ClientSize を決める）。
/// </summary>
internal abstract class ThemedDialog : Form
{
    private const int WM_NCHITTEST = 0x0084, HTCLIENT = 1, HTCAPTION = 2;
    private const int CS_DROPSHADOW = 0x20000;

    private readonly string _title;
    private Font? _titleFont, _bodyFont, _smallFont;
    private readonly Icon? _icon = AppIcon.LoadWindowIcon();

    /// <summary>点線の区切りを引く高さ（LayoutContent で入れる）。</summary>
    protected List<int> Separators { get; } = [];

    /// <param name="title">見出し（タスクバーには「見出し - HSR Lore Overlay」と出す）。</param>
    protected ThemedDialog(string title)
    {
        _title = title;
        Text = $"{title} - {AppInfo.DisplayName}";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        MinimizeBox = false;
        MaximizeBox = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        // タスクバーのボタンに、WinForms の既定のアイコンでなく、アプリのアイコンを出す
        if (_icon is not null) Icon = _icon;
    }

    /// <summary>見出しの色（エラーのときは Theme.Warning にする）。</summary>
    protected Color TitleColor { get; set; } = Theme.Gold;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected float S(float v) => v * DeviceDpi / 96f;
    protected int Si(float v) => (int)Math.Round(S(v));

    protected Font TitleFont => _titleFont!;
    protected Font BodyFont => _bodyFont!;
    protected Font SmallFont => _smallFont!;

    /// <summary>左右の余白。</summary>
    protected int PadX => Si(26);

    /// <summary>見出しと飾り罫線の下、中身を置き始める高さ。</summary>
    protected int ContentTop => TitleTop + TitleFont.Height + Si(30);

    private int TitleTop => Si(20);
    private int OrnamentY => TitleTop + TitleFont.Height + Si(10);

    /// <summary>中身を並べて ClientSize を決める（フォントは作り直したあと）。</summary>
    protected abstract void LayoutContent();

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Relayout();
        CenterOnScreen();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Activate();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Relayout();
    }

    /// <summary>
    /// 中身を並べ直す（中身の文が変わったときにも呼ぶ）。フォントは、DPI が変わって大きさが変わったときだけ作り直す
    /// （同じ大きさで作り直すと、部品が古いフォントを使い続けて、捨てたあとに描けなくなる。Theme.NeedsFont）。
    /// </summary>
    protected void Relayout()
    {
        if (Theme.NeedsFont(_bodyFont, S(14)))
        {
            var old = new[] { _titleFont, _bodyFont, _smallFont };
            _titleFont = Theme.Font(S(18));
            _bodyFont = Theme.Font(S(14));
            _smallFont = Theme.Font(S(12.5f));
            Font = _bodyFont;
            foreach (var f in old) f?.Dispose(); // 新しいフォントに替えてから捨てる（中身の部品には LayoutContent で入れ直す）
        }
        Separators.Clear();
        SuspendLayout();
        LayoutContent();
        ResumeLayout();
        Invalidate();
    }

    /// <summary>親のダイアログがあればその中央、なければマウスのあるモニターの中央に置く。</summary>
    private void CenterOnScreen()
    {
        var area = Owner is { } owner ? owner.Bounds : Screen.FromPoint(Cursor.Position).WorkingArea;
        var screen = Screen.FromRectangle(area).WorkingArea;
        var x = Math.Clamp(area.X + (area.Width - Width) / 2, screen.X, Math.Max(screen.X, screen.Right - Width));
        var y = Math.Clamp(area.Y + (area.Height - Height) / 2, screen.Y, Math.Max(screen.Y, screen.Bottom - Height));
        Location = new Point(x, y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        Theme.DrawFrame(g, ClientRectangle, Math.Max(3, Si(4)));
        TextRenderer.DrawText(g, _title, TitleFont, new Rectangle(PadX, TitleTop, ClientSize.Width - PadX * 2, TitleFont.Height),
            TitleColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        Theme.DrawOrnamentLine(g, PadX, ClientSize.Width - PadX, OrnamentY, S(1));
        foreach (var y in Separators) Theme.DrawDots(g, PadX, ClientSize.Width - PadX, y, S(1));
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        // 見出しのあたりをつかんで動かせるようにする
        if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT)
        {
            var p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
            if (p.Y < ContentTop - Si(8)) m.Result = HTCAPTION;
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape && CancelButton is null)
        {
            DialogResult = DialogResult.Cancel;
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    /// <summary>折り返す文章のラベル。</summary>
    protected Label CreateLabel(Color color, ContentAlignment align = ContentAlignment.TopLeft) => new()
    {
        AutoSize = true,
        ForeColor = color,
        BackColor = Theme.Back,
        UseMnemonic = false,
        TextAlign = align,
    };

    /// <summary>ラベルの幅を最大 width に収めて置く（折り返したあとの大きさにする）。center なら左右中央に寄せる。</summary>
    protected static void PlaceLabel(Label label, Font font, int x, int y, int width, bool center = false)
    {
        label.Font = font;
        label.MaximumSize = new Size(width, 0);
        label.Size = label.GetPreferredSize(new Size(width, 0));
        label.Location = new Point(center ? x + (width - label.Width) / 2 : x, y);
    }

    /// <summary>ボタンの大きさ（文字の幅に合わせ、最小幅を守る）。</summary>
    protected Size ButtonSize(ThemedButton button, int minWidth)
    {
        button.Font = BodyFont;
        var preferred = button.GetPreferredSize(Size.Empty);
        return new Size(Math.Max(preferred.Width, minWidth), Math.Max(preferred.Height, Si(34)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in new[] { _titleFont, _bodyFont, _smallFont }) f?.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) _icon?.Dispose(); // ウィンドウを閉じてから捨てる
    }
}
