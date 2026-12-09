namespace HsrLoreOverlay.Ui;

/// <summary>
/// 起動時のネタバレの注意。起動するたびに出し、「次から表示しない」は付けない（使うたびに確かめてもらうため）。
/// 常駐を始める前に出すので、最初の起動では進行度の登録の前になる。確認用の --render の起動では出さない。
/// </summary>
internal static class StartupWarning
{
    public const string Title = "ネタバレの注意";

    public const string Message = "解説や検索の候補に、物語のネタバレが含まれることがあります。\n" +
                                  "進行度に合わせて隠していますが、完全には防げません。";

    /// <summary>ダイアログを作る。確認用の道具（tools/check/DialogShot）もこれを使う。</summary>
    public static MessageDialog Create() =>
        new(Title, Message, warning: true, center: true, okText: "使い始める", cancelText: "終了する", defaultCancel: false);

    /// <summary>
    /// 注意を出す。「使い始める」（Enter）なら true。「終了する」・Esc なら false で、アプリは常駐せずに終わる。
    /// </summary>
    /// <remarks>
    /// 待機中のメモリについて: フォーカスを持つウィンドウを出すと、Windows の文字入力の部品（textinputframework.dll など）が
    /// 読み込まれて残る（ワーキングセット 約 +6 MB、プライベート 約 +1.5〜2 MB）。注意がなければオーバーレイを初めて開いたときに
    /// 読み込まれるもので、それが起動時に早まる。別のスレッドで出しても残り、フォーカスを取らないウィンドウにしても一部は読み込まれた
    /// （2026-12-07 に測った）。
    /// </remarks>
    public static bool Confirm()
    {
        using var dialog = Create();
        return dialog.ShowDialog() == DialogResult.OK;
    }
}
