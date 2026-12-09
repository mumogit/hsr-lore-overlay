using System.Diagnostics;
using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// アプリの新しい版を入れるかを聞くダイアログ。
/// 「更新して再起動」で、取得・確かめ・差し替え・新しい版の起動（--after-update）を使い捨てのスレッドで行い（進み具合を出す。差し替えの前まで取り消せる）、
/// 終わったら DialogResult.OK で閉じる（呼んだ側がアプリを終える）。
/// 失敗したら、元のまま使えることと理由を出し、Releases のページを開けるようにする。
/// </summary>
internal sealed class UpdateDialog : ThemedDialog
{
    private enum State { Ask, Working, Failed }

    private readonly AppManifest _manifest;
    private readonly string _source, _appDir, _updateDir;
    private readonly Label _message, _note, _status;
    private readonly LinkLabel? _notes;
    private readonly ThemedButton _primary, _secondary;

    private State _state = State.Ask;
    private Thread? _worker;
    private CancellationTokenSource? _cancel;
    private bool _closeWhenStopped;
    private Rectangle _bar;
    private double _fraction;

    /// <param name="appDir">差し替える exe のあるフォルダー。</param>
    /// <param name="updateDir">取得したものを置くフォルダー。</param>
    public UpdateDialog(AppManifest manifest, string source, string appDir, string updateDir) : base("新しい版があります")
    {
        _manifest = manifest;
        _source = source;
        _appDir = appDir;
        _updateDir = updateDir;

        _message = CreateLabel(Theme.TextBright);
        _message.Text = $"{AppInfo.DisplayName} {manifest.Version} を入れられます。\n今の版: {AppInfo.Version}";
        Controls.Add(_message);

        if (AppUpdater.SafeNotesUrl(manifest) is { } url)
        {
            _notes = new LinkLabel
            {
                Text = "変わったことを見る（GitHub のリリースのページ）",
                AutoSize = true,
                BackColor = Theme.Back,
                LinkColor = Theme.Link,
                ActiveLinkColor = Theme.TextBright,
                VisitedLinkColor = Theme.Link,
                LinkBehavior = LinkBehavior.HoverUnderline,
                UseMnemonic = false,
            };
            _notes.LinkClicked += (_, _) => OpenUrl(url);
            Controls.Add(_notes);
        }

        _note = CreateLabel(Theme.SubText);
        _note.Text = $"「更新して再起動」を押すと、新しい版（{FormatSize(manifest.Files[AppUpdater.Platform].Size)}）をダウンロードして入れ替え、起動し直します。設定・進行度・用語DBはそのままです。";
        Controls.Add(_note);

        _status = CreateLabel(Theme.SubText);
        Controls.Add(_status);

        _primary = new ThemedButton { Text = "更新して再起動", Kind = ButtonKind.Primary };
        _primary.Click += (_, _) => OnPrimary();
        Controls.Add(_primary);
        _secondary = new ThemedButton { Text = "あとで", DialogResult = DialogResult.Cancel };
        _secondary.Click += (_, _) => OnSecondary();
        Controls.Add(_secondary);
        CancelButton = _secondary;
        AcceptButton = _primary;
        ActiveControl = _primary;
    }

    private static string FormatSize(long bytes) => $"約 {bytes / 1024.0 / 1024.0:F1} MB";

    protected override void LayoutContent()
    {
        var width = Si(440);
        var x = PadX;
        var y = ContentTop + Si(2);
        PlaceLabel(_message, BodyFont, x, y, width);
        y = _message.Bottom + Si(8);
        if (_notes is not null)
        {
            _notes.Font = SmallFont;
            _notes.Location = new Point(x, y);
            y += _notes.PreferredHeight + Si(10);
        }
        PlaceLabel(_note, SmallFont, x, y, width);
        y = _note.Bottom + Si(16);

        // 進み具合の帯と状態の文（取得中だけ帯を描く）
        _bar = _state == State.Working ? new Rectangle(x, y, width, Si(6)) : Rectangle.Empty;
        if (_state == State.Working) y += Si(6) + Si(8);
        _status.Visible = _status.Text.Length > 0;
        if (_status.Visible)
        {
            PlaceLabel(_status, SmallFont, x, y, width);
            y = _status.Bottom + Si(16);
        }
        else
        {
            y += Si(4);
        }

        _primary.Visible = _state != State.Working;
        List<ThemedButton> buttons = _primary.Visible ? [_primary, _secondary] : [_secondary];
        var sizes = buttons.Select(b => ButtonSize(b, Si(120))).ToList();
        var right = x + width;
        for (var i = buttons.Count - 1; i >= 0; i--)
        {
            buttons[i].Bounds = new Rectangle(new Point(right - sizes[i].Width, y), sizes[i]);
            right -= sizes[i].Width + Si(12);
        }
        ClientSize = new Size(width + PadX * 2, y + sizes[0].Height + Si(22));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_bar.IsEmpty) return;
        using var back = new SolidBrush(Theme.Border);
        e.Graphics.FillRectangle(back, _bar);
        using var fill = new SolidBrush(Theme.Gold);
        e.Graphics.FillRectangle(fill, _bar.X, _bar.Y, (int)(_bar.Width * Math.Clamp(_fraction, 0, 1)), _bar.Height);
    }

    private void OnPrimary()
    {
        if (_state == State.Failed)
        {
            OpenUrl(AppUpdater.ReleasesUrl);
            DialogResult = DialogResult.Cancel;
            return;
        }
        if (_state == State.Ask) Start();
    }

    private void OnSecondary()
    {
        if (_state != State.Working) return; // DialogResult.Cancel で閉じる
        _cancel?.Cancel();
        _status.Text = "取り消しています…";
        Relayout();
    }

    /// <summary>取得・確かめ・差し替えを使い捨てのスレッドで行う。</summary>
    private void Start()
    {
        SetState(State.Working, "ダウンロードの準備をしています…");
        _secondary.Text = "取り消す";
        _secondary.DialogResult = DialogResult.None; // 押しても閉じず、取り消してスレッドが終わってから閉じる
        AcceptButton = null;
        ActiveControl = _secondary;
        Relayout();

        _cancel = new CancellationTokenSource();
        var cancel = _cancel.Token;
        long shownMb = -1;
        // 起動したときのオプション（--db-update-url など）は引き継ぐ
        var arguments = AppUpdater.RestartArguments(Environment.GetCommandLineArgs().Skip(1));
        _worker = new Thread(() =>
        {
            Exception? error = null;
            try
            {
                // 差し替えと新しい版の起動まで、このスレッドで続けて行う（差し替えのあとに動くコードを短くするため）
                AppUpdater.Update(_source, _manifest, _appDir, _updateDir, arguments, (done, total) =>
                {
                    // 0.5 MB ごとに画面を更新する
                    var mb = done / (512 * 1024);
                    if (mb == shownMb && done != total) return;
                    shownMb = mb;
                    BeginInvokeSafe(() => ShowProgress(done, total));
                }, cancel);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            BeginInvokeSafe(() => OnWorkerDone(error));
        })
        {
            IsBackground = true,
            Name = "アプリの更新",
        };
        _worker.Start();
    }

    private void BeginInvokeSafe(Action action)
    {
        try
        {
            if (!IsDisposed) BeginInvoke(action);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // 閉じたあと
        }
    }

    private void ShowProgress(long done, long total)
    {
        if (_state != State.Working) return;
        _fraction = total > 0 ? (double)done / total : 0;
        _status.Text = done < total
            ? $"ダウンロード中… {done / 1024.0 / 1024.0:F1} / {total / 1024.0 / 1024.0:F1} MB"
            : "確かめて、入れ替えています…";
        Relayout();
    }

    /// <summary>
    /// 取得のスレッドが終わったとき。成功していれば、差し替えて新しい版を起動してある（前の版の終わりを待ってから常駐を始める）。
    /// 差し替えのあとにも呼ばれるので、まだ使っていないアセンブリを使わない。何が失敗しても、閉じられる状態にする。
    /// </summary>
    private void OnWorkerDone(Exception? error)
    {
        _worker = null; // 最初に（このあとで何が失敗しても、閉じたり取り消したりできるように）
        try
        {
            Finish(error);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("アプリの更新の後始末に失敗しました", ex);
            // 新しい版を起動したあとなら閉じて終わる（呼んだ側がアプリを終える）。そうでなければ、閉じて今の版のまま使う
            DialogResult = error is null ? DialogResult.OK : DialogResult.Cancel;
        }
    }

    // 別のメソッドにする: JIT のときの失敗（型を読めないなど）でも、上の try で受けられるように
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void Finish(Exception? error)
    {
        if (error is null)
        {
            ErrorLog.Write($"アプリを {_manifest.Version} に更新し、起動し直します。");
            DialogResult = DialogResult.OK;
            return;
        }
        if (error is OperationCanceledException || _closeWhenStopped)
        {
            if (error is not null and not OperationCanceledException) ErrorLog.Write($"アプリの更新に失敗しました: {AppUpdater.Reason(error)}", AppUpdater.IsExpected(error) ? null : error);
            AppUpdater.CleanUp(_appDir, _updateDir); // 取得の途中のものを残さない（.old は差し替えに失敗したときだけで、元に戻してある）
            DialogResult = DialogResult.Cancel;
            return;
        }
        ErrorLog.Write($"アプリの更新に失敗しました: {AppUpdater.Reason(error)}", AppUpdater.IsExpected(error) ? null : error);
        AppUpdater.CleanUp(_appDir, _updateDir);
        ShowFailed(AppUpdater.Reason(error));
    }

    /// <summary>失敗したことを出す（確認用の道具からも呼ぶ）。</summary>
    internal void ShowFailed(string reason)
    {
        SetState(State.Failed, $"更新できませんでした。今の版のまま使えます。\n{reason}");
        _status.ForeColor = Theme.Warning;
        _primary.Text = "Releases のページを開く";
        _secondary.Text = "閉じる";
        _secondary.DialogResult = DialogResult.Cancel;
        AcceptButton = _secondary;
        ActiveControl = _secondary;
        if (IsHandleCreated) Relayout();
    }

    /// <summary>確認用の道具: 「更新して再起動」を押したときと同じに始める。</summary>
    internal void StartForCheck() => Start();

    /// <summary>確認用の道具: 取得のスレッドが動いているか。</summary>
    internal bool IsWorkingForCheck => _worker is not null;

    /// <summary>確認用の道具: 状態の文。</summary>
    internal string StatusForCheck => _status.Text;

    /// <summary>確認用の道具: 取得中の画面にする（実際には取得しない）。</summary>
    internal void ShowWorkingForShot(long done, long total)
    {
        SetState(State.Working, "");
        _secondary.Text = "取り消す";
        ShowProgress(done, total);
    }

    private void SetState(State state, string status)
    {
        _state = state;
        _status.Text = status;
        _status.ForeColor = Theme.SubText;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 取得の途中では閉じない（取り消して、スレッドが終わってから閉じる）
        if (_worker is not null)
        {
            e.Cancel = true;
            _closeWhenStopped = true;
            _cancel?.Cancel();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancel?.Dispose();
        base.Dispose(disposing);
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ErrorLog.Write($"ページを開けませんでした（{url}）", ex);
        }
    }
}
