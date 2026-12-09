using System.Diagnostics;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 設定画面。変更はその場で反映して保存する（OK・キャンセルはない）。
/// ホットキーは、押した組み合わせをすぐに登録し直す。登録できなければ元に戻す。
/// </summary>
internal sealed class SettingsDialog : ThemedDialog
{
    private readonly Settings _settings;
    private readonly bool _restartNoteWhenOn;
    private readonly TermDb _db;
    private readonly HotkeyWindow _hotkeys;

    private readonly Label _hotkeyLabel, _hotkeyMessage;
    private readonly HotkeyBox _hotkeyBox;
    private readonly Label _gameOnlyTitle, _gameOnlyDescription;
    private readonly ToggleSwitch _gameOnly;
    private readonly Label _scaleLabel, _scaleHint;
    private readonly ThemedButton[] _scaleButtons;
    private readonly Label _progressLabel, _progressText;
    private readonly ThemedButton _progressButton;
    private readonly Label _futureTitle, _futureDescription;
    private readonly ToggleSwitch _future;
    private readonly Label _autoUpdateTitle, _autoUpdateDescription, _dbVersion;
    private readonly ToggleSwitch _autoUpdate;
    private readonly Label _appUpdateTitle, _appUpdateDescription, _appVersion;
    private readonly ToggleSwitch _appUpdate;
    private readonly Label _startupTitle, _startupDescription;
    private readonly ToggleSwitch _startup;
    private readonly LinkLabel _report, _more;
    private readonly ThemedButton _close;
    private Font? _hotkeyFont;

    /// <summary>Run に書く exe（配布用の exe で動かしていないときは null で、Windows の起動時に開始する設定を変えられない）。</summary>
    private readonly string? _startupExe;

    /// <summary>スイッチを元に戻している最中（CheckedChanged で書き込まない）。</summary>
    private bool _revertingStartup;

    /// <summary>「設定とデータを消す…」で消した（呼んだ側が知らせて、アプリを終える）。</summary>
    public bool DataDeleted { get; private set; }

    /// <summary>設定とデータを消したときに、消せなかったもの。</summary>
    public IReadOnlyList<string> DeleteFailures { get; private set; } = [];

    /// <summary>
    /// 詰めて並べる（画面の小さいモニターで、設定画面が作業領域に収まらないとき）。
    /// 区切りの間隔を狭め、補足の文（表示の大きさのキー操作、切り替えの説明）を隠す。
    /// </summary>
    private bool _compact;

    /// <summary>
    /// 確認用: 詰めるかを画面の大きさで決めず、この値にする（null なら画面の大きさで決める）。
    /// true のときも、画面に収まらなかったときと同じく、いったんふつうに並べてから詰めて並べ直す。
    /// </summary>
    internal bool? CompactOverride { get; set; }

    /// <summary>詰めて並べたか（確認用）。</summary>
    internal bool IsCompact => _compact;

    /// <summary>いま登録しているホットキー。</summary>
    public Hotkey Hotkey { get; private set; }

    /// <summary>いまの進行度（段階の番号）。</summary>
    public int Progress { get; private set; }

    /// <param name="restartNoteWhenOn">
    /// 自動更新をオンにしたら、版の行の代わりに起動し直す案内を出す（起動時にオフだったとき。起動し直すまで DB は替わらず、申請もできない）。
    /// </param>
    /// <param name="startupExe">Windows の起動時に開始するときに Run に書く exe（配布用の exe でないときは null）。</param>
    public SettingsDialog(Settings settings, TermDb db, int progress, HotkeyWindow hotkeys, Hotkey hotkey, bool restartNoteWhenOn = false, string? startupExe = null) : base("設定")
    {
        _settings = settings;
        _startupExe = startupExe;
        _restartNoteWhenOn = restartNoteWhenOn;
        _db = db;
        _hotkeys = hotkeys;
        Hotkey = hotkey;
        Progress = progress;

        // ホットキー
        _hotkeyLabel = AddLabel("呼び出しのホットキー", Theme.SubText);
        _hotkeyBox = new HotkeyBox { Value = hotkey, Hint = "クリックして変更" };
        _hotkeyBox.CapturingChanged += capturing =>
        {
            // 読み取り中は、いまのホットキーを外しておく（押しても入力欄に届かず、オーバーレイが開いてしまうため）
            if (capturing) _hotkeys.Unregister();
            else _hotkeys.Register(Hotkey);
            if (capturing) ShowHotkeyMessage(HotkeyGuide, Theme.SubText);
        };
        _hotkeyBox.Rejected += reason => ShowHotkeyMessage(reason, Theme.Warning);
        _hotkeyBox.Picked += ChangeHotkey;
        Controls.Add(_hotkeyBox);
        _hotkeyMessage = AddLabel(HotkeyGuide, Theme.SubText);

        // ゲームの画面のときだけ反応する
        _gameOnlyTitle = AddLabel("崩壊：スターレイルの画面のときだけ反応する", Theme.Text);
        _gameOnlyDescription = AddLabel("オフにすると、どの画面でも取り込めます。", Theme.SubText);
        _gameOnly = new ToggleSwitch { Checked = settings.HotkeyOnlyInGame };
        _gameOnly.CheckedChanged += (_, _) =>
        {
            _settings.HotkeyOnlyInGame = _gameOnly.Checked;
            Save();
        };
        _gameOnlyTitle.Click += (_, _) => _gameOnly.Checked = !_gameOnly.Checked;
        Controls.Add(_gameOnly);

        // 表示の大きさ
        _scaleLabel = AddLabel("表示の大きさ（呼び出した画面の文字とパネル）", Theme.SubText);
        _scaleButtons = Settings.UiScalePresets.Select(preset =>
        {
            var button = new ThemedButton { Text = $"{preset * 100:F0}%", Tag = preset };
            button.Click += (_, _) => ChangeUiScale(preset);
            Controls.Add(button);
            return button;
        }).ToArray();
        _scaleHint = AddLabel("呼び出した画面で Ctrl＋＋ / Ctrl＋－ / Ctrl＋0 でも変えられます。", Theme.SubText);
        UpdateScaleButtons();

        // 進行度
        _progressLabel = AddLabel("進行度（クリア済みの最新の開拓クエスト）", Theme.SubText);
        _progressText = AddLabel(ProgressText(), Theme.TextBright);
        _progressButton = new ThemedButton { Text = "変更…" };
        _progressButton.Click += (_, _) => ChangeProgress();
        Controls.Add(_progressButton);

        // 未到達の用語
        _futureTitle = AddLabel("検索で、まだ到達していない用語も出す", Theme.Text);
        _futureDescription = AddLabel("検索の候補と関連用語に出します。\n解説は、ネタバレの確認のあとに表示します。", Theme.SubText);
        _future = new ToggleSwitch { Checked = settings.SearchIncludesFutureTerms };
        _future.CheckedChanged += (_, _) =>
        {
            _settings.SearchIncludesFutureTerms = _future.Checked;
            Save();
        };
        _futureTitle.Click += (_, _) => _future.Checked = !_future.Checked;
        Controls.Add(_future);

        // 用語DBの自動更新
        _autoUpdateTitle = AddLabel("用語DBを自動で更新する", Theme.Text);
        _autoUpdateDescription = AddLabel("起動したときに新しい版を確かめ、次に呼び出したときから使います。", Theme.SubText);
        _autoUpdate = new ToggleSwitch { Checked = settings.AutoUpdateDb };
        _autoUpdate.CheckedChanged += (_, _) =>
        {
            _settings.AutoUpdateDb = _autoUpdate.Checked;
            Save();
            UpdateDbVersion();
        };
        _autoUpdateTitle.Click += (_, _) => _autoUpdate.Checked = !_autoUpdate.Checked;
        Controls.Add(_autoUpdate);
        _dbVersion = AddLabel("", Theme.SubText);
        UpdateDbVersion();

        // アプリの新しい版の確認（用語DBの自動更新とは別）
        _appUpdateTitle = AddLabel("アプリの新しい版を確かめる", Theme.Text);
        _appUpdateDescription = AddLabel("起動したときに確かめ、新しい版があれば更新するかを聞きます。", Theme.SubText);
        _appUpdate = new ToggleSwitch { Checked = settings.CheckAppUpdate };
        _appUpdate.CheckedChanged += (_, _) =>
        {
            _settings.CheckAppUpdate = _appUpdate.Checked;
            Save();
        };
        _appUpdateTitle.Click += (_, _) => _appUpdate.Checked = !_appUpdate.Checked;
        Controls.Add(_appUpdate);

        // Windows の起動時に開始する（既定はオフ。正は Run の値）
        _startupTitle = AddLabel("Windows の起動時に開始する", Theme.Text);
        _startupDescription = AddLabel("サインインしたときに常駐を始めます。ネタバレの注意と起動の通知は出しません。", Theme.SubText);
        _startup = new ToggleSwitch { Checked = StartupRegistration.IsEnabled };
        _startup.CheckedChanged += (_, _) => ChangeStartup();
        _startupTitle.Click += (_, _) => _startup.Checked = !_startup.Checked;
        Controls.Add(_startup);

        // 下の段: 不具合を報告、その他の操作（フォルダーを開く、設定とデータを消す）
        _report = CreateLink("不具合を報告");
        _report.LinkClicked += (_, _) => BugReport.Open(_db);
        _more = CreateLink("その他…");
        _more.LinkClicked += (_, _) => ShowMoreMenu();
        // アプリの版。下の段（リンクの横）に置き、設定画面の高さを変えない
        _appVersion = AddLabel($"アプリの版: {AppInfo.Version}", Theme.SubText);

        _close = new ThemedButton { Text = "閉じる", DialogResult = DialogResult.Cancel, Kind = ButtonKind.Primary };
        Controls.Add(_close);
        CancelButton = _close;
        AcceptButton = _close;
        ActiveControl = _close;
    }

    private const string HotkeyGuide = "Ctrl か Alt と、ほかのキーを組み合わせます。";

    private Label AddLabel(string text, Color color)
    {
        var label = CreateLabel(color);
        label.Text = text;
        Controls.Add(label);
        return label;
    }

    private LinkLabel CreateLink(string text)
    {
        var link = new LinkLabel
        {
            Text = text,
            AutoSize = true,
            BackColor = Theme.Back,
            LinkColor = Theme.SubText,
            ActiveLinkColor = Theme.TextBright,
            VisitedLinkColor = Theme.SubText,
            LinkBehavior = LinkBehavior.HoverUnderline,
            UseMnemonic = false,
        };
        Controls.Add(link);
        return link;
    }

    private const string RestartNote = "アプリを起動し直すと、用語DBを更新します。";

    /// <summary>
    /// 版の行。起動し直す案内を出すときは、版の代わりに出す（行を増やさず、画面の小さいモニターでも高さを変えない）。
    /// </summary>
    private void UpdateDbVersion()
    {
        var restart = _restartNoteWhenOn && _autoUpdate.Checked;
        _dbVersion.Text = restart ? RestartNote : DbVersionText();
        _dbVersion.ForeColor = restart ? Theme.Gold : Theme.SubText;
    }

    private string DbVersionText() => _db.Source switch
    {
        DbSource.Bundled => $"使用中の版: {_db.Version}（同梱）",
        // 前の版から増えた用語（進行度までのものだけ数える。1行に収める）
        DbSource.Downloaded when _settings.DbAdded?.CountFor(_db, Progress) is > 0 and var added => $"使用中の版: {_db.Version}（自動更新で取得。新しい用語 {added} 件）",
        DbSource.Downloaded => $"使用中の版: {_db.Version}（自動更新で取得）",
        _ => $"使用中の版: {_db.Version}（--db で指定。自動更新しません）",
    };

    private string ProgressText() =>
        Progress >= 0 && Progress < _db.Stages.Count ? $"Ver.{_db.Stages[Progress].Version}　{_db.Stages[Progress].Label}" : "未設定";

    protected override void LayoutContent()
    {
        _compact = false;
        LayoutRows();
        if (CompactOverride ?? ClientSize.Height > AvailableHeight())
        {
            _compact = true;
            Separators.Clear();
            LayoutRows();
        }
    }

    /// <summary>設定画面を置くモニターの作業領域の高さ（余白を除く）。</summary>
    private int AvailableHeight()
    {
        var screen = Visible ? Screen.FromControl(this) : Screen.FromPoint(Cursor.Position);
        return screen.WorkingArea.Height - Si(8);
    }

    private void LayoutRows()
    {
        var width = Si(480);
        var x = PadX;
        var y = ContentTop;
        var labelGap = Si(7);
        var sectionGap = Si(_compact ? 9 : 16);
        var toggle = new Size(Si(44), Si(24));
        var textWidth = width - toggle.Width - Si(20);
        foreach (var hint in new[] { _scaleHint, _gameOnlyDescription, _futureDescription, _autoUpdateDescription, _appUpdateDescription, _startupDescription }) hint.Visible = !_compact;

        // 説明つきの切り替えの段（詰めるときは説明を隠す）。後ろに続けて置く行（版の行）があれば、それも左に並べる
        void ToggleRow(Label title, Label description, ToggleSwitch toggleSwitch, Label? after = null)
        {
            PlaceLabel(title, BodyFont, x, y, textWidth);
            var bottom = title.Bottom;
            if (!_compact)
            {
                PlaceLabel(description, SmallFont, x, bottom + Si(3), textWidth);
                bottom = description.Bottom;
            }
            if (after is not null)
            {
                PlaceLabel(after, SmallFont, x, bottom + (_compact ? Si(3) : 0), textWidth);
                bottom = after.Bottom;
            }
            toggleSwitch.Bounds = new Rectangle(new Point(x + width - toggle.Width, y + (bottom - y - toggle.Height) / 2), toggle);
            y = bottom;
        }

        void Section()
        {
            y += sectionGap;
            Separators.Add(y);
            y += sectionGap + 1;
        }

        // ホットキー（詰めるときは、見出しを入力欄の左に並べて1行に収める）
        // 大きさが変わったときだけ作り直す（詰めて並べ直すときなど、同じ大きさで作り直すと古いフォントが残って描けなくなる）
        if (Theme.NeedsFont(_hotkeyFont, S(15)))
        {
            var oldFont = _hotkeyFont;
            _hotkeyBox.Font = _hotkeyFont = Theme.Font(S(15));
            oldFont?.Dispose();
        }
        _hotkeyBox.HintFont = SmallFont;
        if (_compact)
        {
            PlaceLabel(_hotkeyLabel, SmallFont, x, y, width);
            var boxLeft = _hotkeyLabel.Right + Si(14);
            _hotkeyLabel.Top = y + (Si(38) - _hotkeyLabel.Height) / 2;
            _hotkeyBox.Bounds = new Rectangle(boxLeft, y, x + width - boxLeft, Si(38));
        }
        else
        {
            PlaceLabel(_hotkeyLabel, SmallFont, x, y, width);
            y = _hotkeyLabel.Bottom + labelGap;
            _hotkeyBox.Bounds = new Rectangle(x, y, width, Si(38));
        }
        y = _hotkeyBox.Bottom + Si(5);
        PlaceLabel(_hotkeyMessage, SmallFont, x, y, width);
        y = _hotkeyMessage.Bottom + Si(_compact ? 8 : 12);
        ToggleRow(_gameOnlyTitle, _gameOnlyDescription, _gameOnly);
        Section();

        // 表示の大きさ
        PlaceLabel(_scaleLabel, SmallFont, x, y, width);
        y = _scaleLabel.Bottom + labelGap;
        var gap = Si(4);
        var buttonWidth = (width - gap * (_scaleButtons.Length - 1)) / _scaleButtons.Length;
        for (var i = 0; i < _scaleButtons.Length; i++)
        {
            _scaleButtons[i].Font = SmallFont;
            _scaleButtons[i].Bounds = new Rectangle(x + i * (buttonWidth + gap), y, buttonWidth, Si(32));
        }
        y += Si(32);
        if (!_compact)
        {
            y += Si(7);
            PlaceLabel(_scaleHint, SmallFont, x, y, width);
            y = _scaleHint.Bottom;
        }
        Section();

        // 進行度
        PlaceLabel(_progressLabel, SmallFont, x, y, width);
        y = _progressLabel.Bottom + labelGap;
        var progressButton = ButtonSize(_progressButton, Si(96));
        PlaceLabel(_progressText, BodyFont, x, y, width - progressButton.Width - Si(16));
        var rowHeight = Math.Max(_progressText.Height, progressButton.Height);
        _progressText.Top = y + (rowHeight - _progressText.Height) / 2;
        _progressButton.Bounds = new Rectangle(new Point(x + width - progressButton.Width, y + (rowHeight - progressButton.Height) / 2), progressButton);
        y += rowHeight;
        Section();

        // 未到達の用語
        ToggleRow(_futureTitle, _futureDescription, _future);
        Section();

        // 用語DBの自動更新（版は説明の次の行に置き、上の段と同じ高さにする。詰めるときも版の行は残す）
        ToggleRow(_autoUpdateTitle, _autoUpdateDescription, _autoUpdate, _dbVersion);
        Section();

        // アプリの新しい版の確認と、Windows の起動時に開始する（どちらも起動のときのこと。詰めるときは区切りを挟まない）
        ToggleRow(_appUpdateTitle, _appUpdateDescription, _appUpdate, null);
        if (_compact) y += Si(8);
        else Section();
        ToggleRow(_startupTitle, _startupDescription, _startup, null);
        Section();

        // 下の段
        var close = ButtonSize(_close, Si(120));
        _close.Bounds = new Rectangle(new Point(x + width - close.Width, y), close);
        var linkLeft = x;
        foreach (var link in new[] { _report, _more })
        {
            link.Font = SmallFont;
            link.Location = new Point(linkLeft, y + (close.Height - link.PreferredHeight) / 2);
            linkLeft = link.Left + link.PreferredWidth + Si(18);
        }
        var versionLeft = linkLeft + Si(2);
        PlaceLabel(_appVersion, SmallFont, versionLeft, y, Math.Max(Si(40), _close.Left - Si(12) - versionLeft));
        _appVersion.Top = y + (close.Height - _appVersion.Height) / 2;
        ClientSize = new Size(width + PadX * 2, _close.Bottom + Si(22));
    }

    private void ShowHotkeyMessage(string text, Color color)
    {
        _hotkeyMessage.Text = text;
        _hotkeyMessage.ForeColor = color;
    }

    private void ChangeHotkey(Hotkey picked)
    {
        if (string.Equals(picked.Text, Hotkey.Text, StringComparison.OrdinalIgnoreCase))
        {
            _hotkeyBox.Value = Hotkey;
            return;
        }
        if (_hotkeys.Register(picked))
        {
            Hotkey = picked;
            _settings.Hotkey = picked.Text;
            Save();
            ShowHotkeyMessage($"{HotkeyBox.Display(picked.Text)} で呼び出せるようになりました。", Theme.Gold);
        }
        else
        {
            _hotkeys.Register(Hotkey);
            _hotkeyBox.Value = Hotkey;
            ShowHotkeyMessage($"{HotkeyBox.Display(picked.Text)} は他のアプリが使っているため、登録できませんでした。", Theme.Warning);
        }
    }

    private void ChangeUiScale(double value)
    {
        _settings.UiScale = value;
        Save();
        UpdateScaleButtons();
    }

    private void UpdateScaleButtons()
    {
        foreach (var b in _scaleButtons) b.Checked = b.Tag is double p && Math.Abs(p - _settings.UiScale) < 0.001;
    }

    private void ChangeProgress()
    {
        using var dialog = new ProgressDialog(_db, Progress, showHint: false);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Progress = dialog.SelectedStageIndex;
        _settings.ProgressStageId = _db.Stages[Progress].Id;
        Save();
        _progressText.Text = ProgressText();
        UpdateDbVersion(); // 新しい用語の数は、進行度までのものを数える
        Relayout();
    }

    private void Save()
    {
        if (_settings.TrySave() is { } error)
        {
            MessageDialog.Show("設定を保存できませんでした", error.Message, warning: true);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hotkeyFont?.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Windows の起動時に開始する設定を変える（Run に書く・消す）。できなければスイッチを元に戻す。</summary>
    private void ChangeStartup()
    {
        if (_revertingStartup) return;
        Exception? error;
        if (_startupExe is null) error = new InvalidOperationException("配布用の exe（HsrLoreOverlay.exe）で起動したときに使えます。");
        else error = _startup.Checked ? StartupRegistration.Enable(_startupExe) : StartupRegistration.Disable();
        if (error is null) return;
        _revertingStartup = true;
        _startup.Checked = !_startup.Checked;
        _revertingStartup = false;
        MessageDialog.Show("起動時に開始する設定を変えられませんでした", error.Message, warning: true);
    }

    /// <summary>「その他…」のメニュー（フォルダーを開く、設定とデータを消す）。</summary>
    private void ShowMoreMenu()
    {
        var menu = CreateMoreMenu();
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_more, new Point(0, _more.Height));
    }

    /// <summary>「その他…」のメニューを作る（確認用の道具からも使う）。</summary>
    internal ContextMenuStrip CreateMoreMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("ログのフォルダーを開く", null, (_, _) => AppFolders.OpenLogFolder());
        menu.Items.Add("設定のフォルダーを開く", null, (_, _) => AppFolders.OpenSettingsFolder());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("設定とデータを消す…", null, (_, _) => BeginInvoke(DeleteData)) { ForeColor = Theme.Warning });
        ThemedMenu.Apply(menu);
        return menu;
    }

    /// <summary>消す前の確認（確認用の道具からも使う）。</summary>
    internal static MessageDialog CreateDeleteConfirm() => new("設定とデータを消す",
        "次のものを消して、アプリを終了します。元に戻せません。\n\n" +
        $"・設定（{AppPaths.SettingsDir}）\n" +
        $"・取得した用語DBとログ（{AppPaths.LocalDir}）\n" +
        "・Windows の起動時に開始する設定\n\n" +
        "exe を置いたフォルダーは消しません。",
        warning: true, center: false, "消して終了する", "やめる", defaultCancel: true);

    /// <summary>確かめてから、設定とデータを消して閉じる（呼んだ側がアプリを終える）。</summary>
    private void DeleteData()
    {
        using (var confirm = CreateDeleteConfirm())
        {
            if (confirm.ShowDialog(this) != DialogResult.OK) return;
        }
        DeleteFailures = DataCleaner.DeleteAll(DataCleaner.DefaultDirs);
        DataDeleted = true;
        DialogResult = DialogResult.Cancel;
    }
}
