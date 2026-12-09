using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 画面の右下に数秒だけ出る通知（Windows の通知の代わり）。フォーカスは奪わない。クリックで消える。
/// </summary>
internal sealed class Toast : Form
{
    private const int WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const int CS_DROPSHADOW = 0x20000;

    private readonly string _title;
    private readonly string _message;
    private readonly System.Windows.Forms.Timer _timer = new();
    private Font? _titleFont, _bodyFont;
    private Rectangle _titleRect, _messageRect;

    /// <summary>表示したあと、画面の右下に動かす（確認用に画面外へ描くときは false のまま）。</summary>
    private bool _placeBottomRight;

    public Toast(string title, string message, int milliseconds = 6000)
    {
        _title = title;
        _message = message;
        Text = AppInfo.DisplayName;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false; // 最前面は CreateParams で指定する（TopMost を使うとフォーカスを奪うことがある）
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Back;
        DoubleBuffered = true;
        Cursor = Cursors.Hand;

        _timer.Interval = milliseconds;
        _timer.Tick += (_, _) => Close();
    }

    /// <summary>主モニターの右下に出す。出した通知を返す（閉じると自分で捨てる）。</summary>
    public static Toast ShowBottomRight(string title, string message, int milliseconds = 6000)
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 800, 600);
        var toast = new Toast(title, message, milliseconds)
        {
            _placeBottomRight = true,
            Location = new Point(area.Right - 400, area.Bottom - 120), // DPI を主モニターに合わせるため、先にそのモニターに置く
        };
        toast.FormClosed += (_, _) => toast.Dispose();
        toast.Show();
        return toast;
    }

    /// <summary>消えるまでの時間を初めから数え直す（同じ通知を重ねて出さないため）。</summary>
    public void RestartTimer()
    {
        _timer.Stop();
        _timer.Start();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    private float S(float v) => v * DeviceDpi / 96f;
    private int Si(float v) => (int)Math.Round(S(v));

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _titleFont = Theme.Font(S(15));
        _bodyFont = Theme.Font(S(13));

        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
        var textLeft = Si(40);
        var textWidth = Si(330);
        var titleHeight = TextRenderer.MeasureText(_title, _titleFont, new Size(textWidth, 0), flags).Height;
        var messageHeight = TextRenderer.MeasureText(_message, _bodyFont, new Size(textWidth, 0), flags).Height;
        _titleRect = new Rectangle(textLeft, Si(16), textWidth, titleHeight);
        _messageRect = new Rectangle(textLeft, _titleRect.Bottom + Si(6), textWidth, messageHeight);
        ClientSize = new Size(textLeft + textWidth + Si(20), _messageRect.Bottom + Si(18));

        if (_placeBottomRight)
        {
            var area = Screen.FromControl(this).WorkingArea;
            Location = new Point(area.Right - Width - Si(16), area.Bottom - Height - Si(16));
        }
        _timer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        Theme.DrawFrame(g, ClientRectangle, Math.Max(3, Si(4)));
        Theme.DrawStar(g, new PointF(Si(23), _titleRect.Y + _titleFont!.Height / 2f), S(6.5f), Theme.Gold);
        TextRenderer.DrawText(g, _title, _titleFont, _titleRect, Theme.Gold, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        TextRenderer.DrawText(g, _message, _bodyFont, _messageRect, Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _titleFont?.Dispose();
            _bodyFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}
