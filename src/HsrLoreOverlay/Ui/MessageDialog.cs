namespace HsrLoreOverlay.Ui;

/// <summary>お知らせ・確認・エラーのダイアログ（Windows 標準の MessageBox の代わり）。</summary>
internal sealed class MessageDialog : ThemedDialog
{
    private readonly Label _message;
    private readonly bool _center;
    private readonly ThemedButton _ok;
    private readonly ThemedButton? _cancel;

    /// <remarks>ふだんは Show / Confirm を使う。確認用の道具（tools/check/DialogShot）は直接作る。</remarks>
    internal MessageDialog(string title, string message, bool warning, bool center, string okText, string? cancelText, bool defaultCancel)
        : base(title)
    {
        _center = center;
        if (warning) TitleColor = Theme.Warning;

        _message = CreateLabel(Theme.Text, center ? ContentAlignment.TopCenter : ContentAlignment.TopLeft);
        _message.Text = message;
        Controls.Add(_message);

        _ok = new ThemedButton { Text = okText, DialogResult = DialogResult.OK };
        Controls.Add(_ok);
        if (cancelText is not null)
        {
            _cancel = new ThemedButton { Text = cancelText, DialogResult = DialogResult.Cancel };
            Controls.Add(_cancel);
            CancelButton = _cancel;
        }

        // 既定のボタン（Enter で押される・強調する）
        var primary = defaultCancel && _cancel is not null ? _cancel : _ok;
        primary.Kind = ButtonKind.Primary;
        AcceptButton = primary;
        ActiveControl = primary;
    }

    /// <summary>お知らせ・エラーを出す。</summary>
    /// <param name="center">短い文なら中央ぞろえ。長い文や一覧は false（左ぞろえ）。</param>
    public static void Show(string title, string message, bool warning = false, bool center = true)
    {
        using var dialog = new MessageDialog(title, message, warning, center, "閉じる", null, false);
        dialog.ShowDialog();
    }

    /// <summary>確認する。yesText が押されたら true。</summary>
    public static bool Confirm(string title, string message, string yesText, string noText, bool defaultNo = true)
    {
        using var dialog = new MessageDialog(title, message, false, true, yesText, noText, defaultNo);
        return dialog.ShowDialog() == DialogResult.OK;
    }

    protected override void LayoutContent()
    {
        // 文の幅に合わせる（狭すぎず、広すぎず）
        var flags = TextFormatFlags.NoPrefix;
        var natural = TextRenderer.MeasureText(_message.Text, BodyFont, Size.Empty, flags).Width;
        var width = Math.Clamp(natural + Si(4), Si(340), Si(560));

        var y = ContentTop + Si(4);
        PlaceLabel(_message, BodyFont, PadX, y, width, _center);
        y = _message.Bottom + Si(26);

        // 並び: [終了する] [そのまま使う] のように、確認の答え（ok）を左、取り消し（cancel）を右に置く
        List<ThemedButton> buttons = _cancel is null ? [_ok] : [_ok, _cancel];
        var sizes = buttons.Select(b => ButtonSize(b, Si(120))).ToList();
        var gap = Si(12);
        var total = sizes.Sum(s => s.Width) + gap * (sizes.Count - 1);
        var clientWidth = width + PadX * 2;
        var x = (clientWidth - total) / 2;
        for (var i = 0; i < buttons.Count; i++)
        {
            buttons[i].Bounds = new Rectangle(new Point(x, y), sizes[i]);
            x += sizes[i].Width + gap;
        }
        ClientSize = new Size(clientWidth, y + sizes[0].Height + Si(22));
    }
}
