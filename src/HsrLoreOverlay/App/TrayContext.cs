using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Ocr;
using HsrLoreOverlay.Request;
using HsrLoreOverlay.Ui;

namespace HsrLoreOverlay.App;

/// <summary>
/// 常駐部分。通知領域のアイコンとホットキーだけを持って待機し、
/// ホットキーが押されたら画面を取り込んでオーバーレイを開く。
/// </summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly Settings _settings;
    private TermDb _db;

    /// <summary>自動更新で取得した新しいDB。オーバーレイやダイアログを開いていないときに _db と替える。</summary>
    private TermDb? _pendingDb;
    private readonly OcrService _ocr = new("ja");
    private readonly NotifyIcon _tray;
    private readonly Icon _icon;
    private readonly HotkeyWindow _hotkeys = new();
    private readonly string? _debugImage;
    private readonly ToolStripMenuItem _showItem;

    /// <summary>通知領域のメニューの「新しい版に更新（…）」。新しい版を見つけるまでは隠す。</summary>
    private readonly ToolStripMenuItem _updateItem;

    /// <summary>アプリの新しい版の取得先（配布用の exe でないときは null で、確かめない）。</summary>
    private readonly string? _appUpdateSource;

    /// <summary>見つけたアプリの新しい版（起動のあとに確かめて、あったとき）。</summary>
    private AppManifest? _appUpdate;

    private OverlayForm? _overlay;

    /// <summary>ゲームの画面でないときの通知（出ているあいだ。何度押しても重ねない）。</summary>
    private Toast? _notGameToast;

    /// <summary>--db で用語DBを指定した（自動更新しない）。</summary>
    private readonly bool _dbSpecified;

    /// <summary>起動したときに、設定の「用語DBを自動で更新する」がオンだった（申請できるかと、設定画面の再起動の案内に使う）。</summary>
    private readonly bool _autoUpdateAtStartup;
    private int _progress;
    private Hotkey _hotkey;

    /// <summary>設定や進行度のダイアログを開いている（その間はホットキーでオーバーレイを開かない）。</summary>
    private bool _dialogOpen;

    /// <param name="dbUpdateSource">用語DBの自動更新の取得先（--db を指定したときは null で、自動更新しない）。</param>
    /// <param name="appUpdateSource">アプリの新しい版の取得先（配布用の exe でないときは null で、確かめない）。</param>
    /// <param name="afterUpdate">アプリを更新したあとの起動（起動時の通知の代わりに、更新したことを知らせる）。</param>
    /// <param name="atWindowsStartup">Windows の起動時に開始した（--startup。起動時の通知を出さない）。</param>
    public TrayContext(Settings settings, TermDb db, int progress, string? debugImage, string? dbUpdateSource, string? appUpdateSource = null,
                       bool afterUpdate = false, bool atWindowsStartup = false)
    {
        _appUpdateSource = appUpdateSource;
        _settings = settings;
        _db = db;
        _progress = progress;
        _debugImage = debugImage;
        _dbSpecified = dbUpdateSource is null;
        _autoUpdateAtStartup = settings.AutoUpdateDb;

        _icon = CreateIcon(SystemInformation.SmallIconSize.Width);
        var menu = new ContextMenuStrip();
        _showItem = new ToolStripMenuItem("表示", null, async (_, _) =>
        {
            await Task.Delay(300); // メニューが消えてから取り込む
            OpenOverlay();
        });
        menu.Items.Add(_showItem);
        menu.Items.Add("使い方", null, (_, _) => ShowHelp());
        menu.Items.Add("設定…", null, (_, _) => AskSettings());
        menu.Items.Add("進行度の設定…", null, (_, _) => AskProgress());
        _updateItem = new ToolStripMenuItem("", null, (_, _) => AskAppUpdate()) { Visible = false, ForeColor = Theme.Gold };
        menu.Items.Add(_updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("終了", null, (_, _) => ExitThread()) { ForeColor = Theme.Warning });
        ThemedMenu.Apply(menu);

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = AppInfo.DisplayNameUnofficial,
            ContextMenuStrip = menu,
            Visible = true,
        };

        _hotkeys.Pressed += (_, _) => ToggleOverlay();
        var hotkeyText = _settings.Hotkey;
        if (!Hotkey.TryParse(hotkeyText, out _hotkey))
        {
            ShowError("ホットキーを読めませんでした", $"設定のホットキー「{hotkeyText}」を読めなかったので、Alt+D を使います。");
            Hotkey.TryParse("Alt+D", out _hotkey);
        }
        UpdateShowItem();
        if (!_hotkeys.Register(_hotkey))
        {
            ShowError("ホットキーを登録できませんでした",
                      $"{HotkeyBox.Display(_hotkey.Text)} は他のアプリが使っている可能性があります。\n" +
                      "通知領域のアイコンを右クリックして「設定…」から、別の組み合わせに変更してください。");
        }

        if (_progress < 0) AskProgress();
        if (afterUpdate)
        {
            Toast.ShowBottomRight(string.Format(UpdatedTitle, AppInfo.Version), string.Format(UpdatedMessage, HotkeyBox.Display(_hotkey.Text)));
        }
        else if (!atWindowsStartup) // Windows の起動時は、通知を出さずに常駐する
        {
            Toast.ShowBottomRight($"{AppInfo.DisplayNameUnofficial}を起動しました",
                $"{HotkeyBox.Display(_hotkey.Text)} で呼び出せます。\n終了するときは、呼び出した画面の右上の ≡ か、通知領域のアイコンの右クリックから。");
        }

        if (_debugImage is not null) OpenOverlay();
        StartBackgroundChecks(dbUpdateSource, appUpdateSource);
    }

    internal const string UpdatedTitle = "{0} に更新しました";
    internal const string UpdatedMessage = "設定・進行度・用語DBはそのままです。\n{0} で呼び出せます。";
    internal const string UpdateFoundTitle = "新しい版 {0} があります";
    internal const string UpdateFoundMessage = "通知領域のアイコンを右クリックして「新しい版に更新」から更新できます。";

    /// <summary>起動してから用語DBとアプリの新しい版を確かめるまでの時間。</summary>
    private static readonly TimeSpan DbUpdateDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 起動して数秒後に1回だけ、用語DBの新しい版を確かめて取得し、続けてアプリの新しい版を確かめる。
    /// 待機中に常駐するスレッドやタイマーを残さないよう、使い捨てのスレッド1つで順に行い、終わったらスレッドごと消える。
    /// </summary>
    private void StartBackgroundChecks(string? dbSource, string? appSource)
    {
        if (dbSource is null && appSource is null) return;
        var context = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var currentVersion = _db.Version;
        var thread = new Thread(() =>
        {
            Thread.Sleep(DbUpdateDelay);
            DbUpdateResult? dbResult = null;
            AppUpdateCheck? appResult = null;
            // 設定は、確かめる直前に見る（起動直後に設定で止めたとき）
            if (dbSource is not null && _settings.AutoUpdateDb) dbResult = DbUpdater.Run(dbSource, currentVersion, AppPaths.DbDir);
            if (appSource is not null)
            {
                // 前の更新の残りがあれば消す（ふつうは、更新のあとの起動で消している）
                AppUpdater.CleanUp(Path.GetDirectoryName(Environment.ProcessPath)!, AppUpdater.UpdateDir);
                if (_settings.CheckAppUpdate) appResult = AppUpdater.Check(appSource, AppInfo.Version);
            }
            if (dbResult is null && appResult is not { Status: AppUpdateStatus.Available }) return;
            try
            {
                context.Post(_ =>
                {
                    if (dbResult is not null) OnDbUpdated(dbResult);
                    if (appResult?.Manifest is { } manifest) OnAppUpdateFound(manifest);
                }, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // 終了したあと。取得したDBは次の起動から使う
            }
        })
        {
            IsBackground = true,
            Name = "起動のあとの確認",
            Priority = ThreadPriority.BelowNormal,
        };
        thread.Start();
    }

    /// <summary>
    /// アプリの新しい版を見つけたとき。ふだんは更新するかを聞く。ゲームが手前のとき、オーバーレイやダイアログを開いているときは、
    /// フォーカスを奪わないよう右下の通知だけにする。どちらでも、通知領域のメニューからいつでも更新できる。
    /// </summary>
    private void OnAppUpdateFound(AppManifest manifest)
    {
        _appUpdate = manifest;
        _updateItem.Text = $"新しい版に更新（{manifest.Version}）…";
        _updateItem.Visible = true;
        if (_overlay is null && !_dialogOpen && !GameWindow.IsForegroundGame()) AskAppUpdate();
        else Toast.ShowBottomRight(string.Format(UpdateFoundTitle, manifest.Version), UpdateFoundMessage, milliseconds: 8000);
    }

    /// <summary>更新するかを聞き、「更新して再起動」なら取得して差し替え、新しい版を起動して終わる。</summary>
    private void AskAppUpdate()
    {
        if (_dialogOpen || _appUpdate is null || _appUpdateSource is null) return;
        CloseOverlay();
        _dialogOpen = true;
        bool restarted;
        try
        {
            using var dialog = new UpdateDialog(_appUpdate, _appUpdateSource, Path.GetDirectoryName(Environment.ProcessPath)!, AppUpdater.UpdateDir);
            restarted = dialog.ShowDialog() == DialogResult.OK;
        }
        finally
        {
            _dialogOpen = false;
        }
        if (restarted) ExitThread(); // 新しい版は、このプロセスが終わるのを待ってから常駐を始める
        else ReleaseMemory(); // 取り消したとき、取得に使ったバッファを返す
    }

    private void OnDbUpdated(DbUpdateResult result)
    {
        if (result.Db is not null)
        {
            // 増えた用語を覚えておく（次に開いたオーバーレイの案内の帯と、設定画面の版の行に出す）
            _settings.DbAdded = DbAddedTerms.Between(_db, result.Db);
            _settings.TrySave();
            _pendingDb = result.Db;
            if (_overlay is null && !_dialogOpen) ApplyPendingDb();
        }
        // ここでは GC を強制しない。取得で使う管理メモリはわずかで、強制した GC のほうが待機中のメモリを増やす
        // （2026-12-07 の計測で、プライベートメモリが約 1.7 MB 増えた）
    }

    /// <summary>取得した新しいDBに替える（オーバーレイやダイアログを開いていないときだけ）。進行度は段階の id で引き継ぐ。</summary>
    private void ApplyPendingDb()
    {
        if (_pendingDb is not { } next) return;
        _pendingDb = null;
        if (_progress >= 0 && _progress < _db.Stages.Count)
        {
            var stageId = _db.Stages[_progress].Id;
            _progress = next.StageIndexOf(stageId);
            if (_progress < 0) ErrorLog.Write($"新しい用語DBに、進行度の段階「{stageId}」がありません。進行度を聞き直します。");
        }
        _db = next;
    }

    private void UpdateShowItem() => _showItem.Text = $"表示（{HotkeyBox.Display(_hotkey.Text)}）";

    private void ToggleOverlay()
    {
        if (_dialogOpen) return;
        if (_overlay is not null) CloseOverlay(); // 閉じるときは判定しない（手前はオーバーレイ自身）
        else if (IsGameOrNotChecked()) OpenOverlay();
        else ShowNotGameToast();
    }

    /// <summary>
    /// 取り込んでよいか（設定の「崩壊：スターレイルの画面のときだけ反応する」）。オフのときと、試すための起動オプション（--image）では見ない。
    /// </summary>
    private bool IsGameOrNotChecked() => !_settings.HotkeyOnlyInGame || _debugImage is not null || GameWindow.IsForegroundGame();

    private void ShowNotGameToast()
    {
        if (_notGameToast is { IsDisposed: false } shown)
        {
            shown.RestartTimer();
            return;
        }
        var toast = Toast.ShowBottomRight(NotGameTitle, NotGameMessage, milliseconds: 4000);
        toast.FormClosed += (_, _) => _notGameToast = null;
        _notGameToast = toast;
    }

    internal const string NotGameTitle = "崩壊：スターレイルの画面のときだけ反応します";
    internal const string NotGameMessage = "ほかの画面でも使うときは、設定で変えられます。";

    private async void OpenOverlay()
    {
        if (_overlay is not null) return;
        ApplyPendingDb();
        if (_progress < 0)
        {
            AskProgress(); // 新しいDBに進行度の段階がなかったとき
            return;
        }

        Bitmap capture;
        Rectangle bounds;
        try
        {
            if (_debugImage is not null)
            {
                capture = ScreenCapture.LoadImage(_debugImage);
                bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(Point.Empty, capture.Size);
            }
            else
            {
                (capture, bounds) = ScreenCapture.CaptureForegroundMonitor();
            }
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ErrorLog.Write("画面の取り込みに失敗", ex);
            ShowError("画面を取り込めませんでした", ex.Message);
            return;
        }

        var overlay = new OverlayForm(capture, bounds, _db, _progress, _settings);
        overlay.Notice = TakeDbAddedNotice(); // 自動更新で増えた用語（1回だけ）
        overlay.CloseRequested += (_, _) => CloseOverlay();
        overlay.SettingsRequested += (_, _) => AskSettings();
        overlay.ProgressRequested += (_, _) => AskProgress();
        overlay.ExitRequested += (_, _) => ExitThread();
        overlay.RequestRequested += OpenRequest;
        overlay.ProgressAdvanced += stage => _progress = stage; // 「進行度を…まで進めますか？」で進めた（settings.json への保存はオーバーレイが済ませている）
        _overlay = overlay;
        overlay.Show();
        overlay.Activate();
        NativeMethods.SetForegroundWindow(overlay.Handle);

        try
        {
            var result = await _ocr.RunAsync(capture, TermMatcher.BuildIndex(_db, _progress));
            if (!overlay.IsDisposed) overlay.ShowOcrResult(result);
        }
        catch (OcrUnavailableException ex)
        {
            if (!overlay.IsDisposed) overlay.ShowOcrError(ex.Message);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("OCRに失敗", ex);
            if (!overlay.IsDisposed) overlay.ShowOcrError($"読み取りに失敗しました（{ex.Message}）");
        }
        finally
        {
            capture.Dispose();
        }
    }

    /// <summary>
    /// 用語DBが自動更新で新しくなってから初めて開くオーバーレイなら、案内の帯に出す文を返す（1回だけ）。
    /// 数えるのは進行度までの用語だけ（ネタバレを避けるため）。
    /// </summary>
    private string? TakeDbAddedNotice()
    {
        if (_settings.DbAdded is not { Shown: false } added || added.CountFor(_db, _progress) is not { } count) return null;
        added.Shown = true;
        _settings.TrySave();
        return count > 0 ? $"用語DBを更新しました（用語が {count} 件増えました）" : "用語DBを更新しました";
    }

    private void CloseOverlay()
    {
        var overlay = _overlay;
        _overlay = null;
        if (overlay is null) return;
        overlay.Close();
        overlay.Dispose();
        ReleaseMemory(); // 画面サイズの大きなバッファをすぐに返す
    }

    /// <summary>待機中のメモリを小さく保つため、使い終わった大きなバッファをすぐに返す。</summary>
    private static void ReleaseMemory()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private void AskProgress()
    {
        if (_dialogOpen) return;
        CloseOverlay();
        ApplyPendingDb();
        _dialogOpen = true;
        try
        {
            using var dialog = new ProgressDialog(_db, _progress);
            if (dialog.ShowDialog() != DialogResult.OK)
            {
                // 初回にキャンセルされたら、いちばん手前の段階として扱う（保存はしない）
                if (_progress < 0) _progress = 0;
                return;
            }

            _progress = dialog.SelectedStageIndex;
            _settings.ProgressStageId = _db.Stages[_progress].Id;
            if (_settings.TrySave() is { } error) ShowError("設定を保存できませんでした", error.Message);
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void AskSettings()
    {
        if (_dialogOpen) return;
        CloseOverlay();
        ApplyPendingDb();
        _dialogOpen = true;
        try
        {
            // 起動時にオフだった自動更新をオンにしたら、起動し直すよう案内する（--db のときは自動更新しないので出さない）
            // Windows の起動時に開始する設定は、配布用の exe のときだけ変えられる（Run に書く exe がない）
            using var dialog = new SettingsDialog(_settings, _db, _progress, _hotkeys, _hotkey, restartNoteWhenOn: !_dbSpecified && !_autoUpdateAtStartup,
                                                  startupExe: AppUpdater.IsInstalledExe ? Environment.ProcessPath : null);
            dialog.ShowDialog();
            _hotkey = dialog.Hotkey;
            _progress = dialog.Progress;
            UpdateShowItem();
            if (dialog.DataDeleted)
            {
                // 設定とデータを消した。もう保存もログも書かずに終える
                var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? "";
                MessageDialog.Show(dialog.DeleteFailures.Count == 0 ? "設定とデータを消しました" : "一部を消せませんでした",
                    (dialog.DeleteFailures.Count == 0 ? "" : "消せなかったもの:\n" + string.Join("\n", dialog.DeleteFailures) + "\n\n") +
                    $"アプリを終了します。exe を置いたフォルダー（{exeDir}）は、手で消してください。",
                    warning: dialog.DeleteFailures.Count > 0, center: false);
                ExitThread();
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    /// <summary>使い方の説明を開く（通知領域のメニューから）。</summary>
    private void ShowHelp()
    {
        if (_dialogOpen) return;
        CloseOverlay();
        _dialogOpen = true;
        try
        {
            HelpDialog.ShowHelp(_hotkey.Text);
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    /// <summary>
    /// 用語の申請の画面を開く（オーバーレイは閉じる）。新しいDBはまだ替えない（申請は、表示していたDBの用語と進行度で作る）。
    /// </summary>
    private void OpenRequest(RequestStart start)
    {
        if (_dialogOpen || _progress < 0) return;
        CloseOverlay();
        _dialogOpen = true;
        try
        {
            // 申請できるのは、起動したときに自動更新がオンだったときだけ（古い用語DBのままだと、段階の選択肢がフォームと合わなくなるため）
            var dbUpdate = _dbSpecified ? DbUpdateMode.DbOption
                : _autoUpdateAtStartup ? DbUpdateMode.Auto
                : _settings.AutoUpdateDb ? DbUpdateMode.RestartNeeded
                : DbUpdateMode.Off;
            using var dialog = new RequestDialog(_db, _progress, start, dbUpdate);
            dialog.ShowDialog();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private static void ShowError(string title, string message) => MessageDialog.Show(title, message, warning: true);

    /// <summary>通知領域のアイコン（画像ファイルを同梱しないよう、起動時に描く）。</summary>
    private static Icon CreateIcon(int size)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var back = new SolidBrush(Theme.Gold);
            g.FillEllipse(back, 0, 0, size - 1, size - 1);
            using var font = new Font(Theme.FontFamily, size * 0.62f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var text = new SolidBrush(Theme.Back);
            g.DrawString("用", font, text, new RectangleF(0, 0, size, size + size * 0.06f), format);
        }
        var handle = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    protected override void ExitThreadCore()
    {
        CloseOverlay();
        _notGameToast?.Close();
        _hotkeys.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _icon.Dispose();
        base.ExitThreadCore();
    }
}
