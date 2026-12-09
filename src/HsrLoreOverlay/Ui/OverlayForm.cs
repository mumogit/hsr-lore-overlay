using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Ocr;
using HsrLoreOverlay.Request;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 取り込んだ画面を静止画として全面に表示し、その上に用語のハイライトと解説パネルを重ねるウィンドウ。
/// ゲームには一切触れず、閉じるまでゲームに操作は通らない。
/// </summary>
internal sealed class OverlayForm : Form, IMessageFilter
{
    private readonly Bitmap _view;     // 表示用の静止画（少し暗くしたもの。ウィンドウと同じ大きさ）
    private readonly float _scale;     // 元画像 → ウィンドウの倍率（実際の画面取り込みなら1）
    private readonly PointF _offset;
    private readonly TermPanel _panel;
    private readonly ContextMenuStrip _menu;
    private readonly Settings _settings;
    private readonly TermDb _db;
    private readonly bool _renderMode;

    private static double[] UiScalePresets => Settings.UiScalePresets;

    /// <summary>ハイライトを一時的に隠している（Ctrl+H かメニュー。このオーバーレイを閉じるまで）。</summary>
    private bool _highlightsHidden;
    private ToolStripMenuItem? _hideItem;

    /// <summary>使い方の説明のカード（出しているときだけ）。</summary>
    private HelpCard? _help;

    /// <summary>最近見た用語が変わった（閉じるときに設定を保存する）。</summary>
    private bool _recentChanged;

    private IReadOnlyList<Highlight> _highlights = [];
    private Rectangle[] _rects = [];   // ハイライトの表示位置（ウィンドウ座標）
    private int _hover = -1;
    private string? _selectedTermId;

    // 読み取った行と単語（ドラッグで囲んだ所の文字を集める。このウィンドウを閉じたら捨てる）
    private IReadOnlyList<IReadOnlyList<OcrLine>> _lines = [];
    private Point? _dragStart;         // ハイライトのない所で左ボタンを押した位置
    private bool _dragging;            // 押してから一定の距離を動いた（クリックではなくドラッグ）
    private Rectangle _dragRect;       // 囲んでいる四角（ウィンドウ座標）

    private string _summary = "";      // 読み取りの結果の案内（囲んだ所に文字がなかったあと、戻す）
    private string _status = "画面を読み取っています…";
    private bool _statusIsError;
    private Rectangle _statusRect;
    private Font? _statusFont;

    public event EventHandler? CloseRequested;

    /// <summary>メニューで「設定…」が選ばれた。</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>メニューで「進行度の設定…」が選ばれた。</summary>
    public event EventHandler? ProgressRequested;

    /// <summary>メニューで「アプリを終了」が選ばれた。</summary>
    public event EventHandler? ExitRequested;

    /// <summary>解説パネルで、用語の申請が選ばれた（呼び出し側はこのウィンドウを閉じて、申請の画面を開く）。</summary>
    public event Action<RequestStart>? RequestRequested;

    /// <summary>
    /// 「進行度を…まで進めますか？」で進め、設定に保存した。引数は段階の番号（呼び出し側は、次にオーバーレイを開くときの進行度をこれにする）。
    /// </summary>
    public event Action<int>? ProgressAdvanced;

    /// <param name="capture">取り込んだ画像。コンストラクターの中で表示用にコピーするので、後で破棄してよい。</param>
    /// <param name="renderMode">動作確認用に画像へ書き出すモード（最前面にしない、非アクティブでも閉じない）。</param>
    public OverlayForm(Bitmap capture, Rectangle bounds, TermDb db, int progress, Settings settings, bool renderMode = false)
    {
        _renderMode = renderMode;
        _settings = settings;
        _db = db;
        Text = AppInfo.DisplayName;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
        ShowInTaskbar = false;
        TopMost = !renderMode;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);

        // 画像をウィンドウの大きさに合わせて配置し、少し暗くした表示用の静止画を作る
        _scale = Math.Min((float)bounds.Width / capture.Width, (float)bounds.Height / capture.Height);
        if (capture.Size == bounds.Size) _scale = 1f;
        _offset = new PointF((bounds.Width - capture.Width * _scale) / 2, (bounds.Height - capture.Height * _scale) / 2);

        _view = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(_view))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = _scale == 1f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.DrawImage(capture,
                new RectangleF(_offset.X, _offset.Y, capture.Width * _scale, capture.Height * _scale),
                new RectangleF(0, 0, capture.Width, capture.Height), GraphicsUnit.Pixel);
            using var dim = new SolidBrush(Theme.Dim);
            g.FillRectangle(dim, 0, 0, bounds.Width, bounds.Height);
        }

        // 解説パネルは右上に常に置く（普段は検索窓だけ。用語を開くか検索すると縦いっぱいに広がる）
        _panel = new TermPanel(db, progress, settings.SearchIncludesFutureTerms, settings.RecentTermIds) { Anchor = AnchorStyles.Top | AnchorStyles.Right };
        _panel.ExpandedChanged += (_, _) => LayoutPanel();
        _panel.TermShown += id =>
        {
            _selectedTermId = id;
            if (id is not null)
            {
                ActiveControl = null; // ← → で段階を移動できるよう、検索窓からフォーカスを外す
                if (_settings.AddRecentTerm(id)) _recentChanged = true;
            }
            Invalidate();
        };
        _panel.RequestRequested += start => BeginInvoke(() => RequestRequested?.Invoke(start));
        _panel.ProgressAdvanceRequested += AdvanceProgress;
        Controls.Add(_panel);

        // 検索窓の右の ≡ から開くメニュー。呼び出し側はこのウィンドウを閉じるので、クリックの処理が終わってから伝える
        _menu = CreateMenu();
        _panel.MenuRequested += button =>
            _menu.Show(button, new Point(button.Width, button.Height), ToolStripDropDownDirection.BelowLeft);

        // 最初に開いたときに1回だけ、使い方の説明を出す（確認用の書き出しでは出さない）
        if (!renderMode && !settings.HelpShown)
        {
            ShowHelp();
            settings.HelpShown = true;
            settings.TrySave();
        }
    }

    /// <summary>≡ のメニュー（DialogShot も同じものを描く）。</summary>
    internal ContextMenuStrip CreateMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("設定…", null, (_, _) => BeginInvoke(() => SettingsRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add("進行度の設定…", null, (_, _) => BeginInvoke(() => ProgressRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(CreateUiScaleMenu());
        menu.Items.Add(CreateHighlightMenu());
        _hideItem = new ToolStripMenuItem("ハイライトを隠す（Ctrl+H）", null, (_, _) => ToggleHighlights());
        menu.Items.Add(_hideItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("用語の索引", null, (_, _) => BeginInvoke(_panel.OpenIndex));
        menu.Items.Add("使い方", null, (_, _) => BeginInvoke(ShowHelp));
        menu.Items.Add("不具合を報告…", null, (_, _) => BeginInvoke(() => BugReport.Open(_db))); // ブラウザが前に出て、オーバーレイは閉じる
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("アプリを終了", null, (_, _) => BeginInvoke(() => ExitRequested?.Invoke(this, EventArgs.Empty))) { ForeColor = Theme.Warning });
        menu.Opening += (_, _) => _hideItem.Checked = _highlightsHidden;
        ThemedMenu.Apply(menu);
        return menu;
    }

    /// <summary>ハイライトの濃さ（控えめ・標準・強め）。表示の大きさと同じく、選ぶとすぐ設定に保存する。</summary>
    private ToolStripMenuItem CreateHighlightMenu()
    {
        var menu = new ToolStripMenuItem("ハイライトの濃さ");
        string[] names = ["控えめ", "標準", "強め"];
        for (var i = 0; i < Settings.HighlightPresets.Length; i++)
        {
            var preset = Settings.HighlightPresets[i];
            menu.DropDownItems.Add(new ToolStripMenuItem(names[i], null, (_, _) => SetHighlightStrength(preset)) { Tag = preset });
        }
        menu.DropDownOpening += (_, _) =>
        {
            foreach (var item in menu.DropDownItems.OfType<ToolStripMenuItem>())
            {
                if (item.Tag is double preset) item.Checked = Math.Abs(preset - _settings.HighlightStrength) < 0.001;
            }
        };
        return menu;
    }

    private void SetHighlightStrength(double value)
    {
        var before = _settings.HighlightStrength;
        _settings.HighlightStrength = value;
        if (_settings.HighlightStrength == before) return;
        if (_highlightsHidden) ToggleHighlights(); // 濃さを選んだら、見えるようにする
        Invalidate();
        if (!_renderMode) _settings.TrySave();
    }

    /// <summary>ハイライトを隠す・戻す（Ctrl+H、メニュー、隠しているときの案内の帯）。</summary>
    internal void ToggleHighlights()
    {
        _highlightsHidden = !_highlightsHidden;
        if (_highlightsHidden && _hover >= 0) _hover = -1;
        Invalidate();
    }

    /// <summary>使い方の説明のカードを、静止画の中央に出す（オーバーレイの中に描く。別のウィンドウにするとオーバーレイが閉じるため）。</summary>
    internal void ShowHelp()
    {
        if (_help is null)
        {
            _help = new HelpCard(_settings.Hotkey);
            _help.CloseRequested += (_, _) => BeginInvoke(CloseHelp);
            Controls.Add(_help);
            if (IsHandleCreated) LayoutHelp();
        }
        _help.BringToFront();
        ActiveControl = _help.CloseButton; // Enter でも閉じられる
    }

    /// <summary>カードを、解説パネルの左の中央に置く（収まらなければ画面の中央）。</summary>
    private void LayoutHelp() =>
        _help?.ApplyScale(S(1), new Rectangle(0, 0, ClientSize.Width - _panel.Width, ClientSize.Height), ClientSize);

    private void CloseHelp()
    {
        if (_help is null) return;
        var help = _help;
        _help = null;
        Controls.Remove(help);
        help.Dispose();
        _panel.FocusSearchBox();
        Invalidate();
    }

    /// <summary>「進行度を…まで進めますか？」で進めた。設定に保存し、このオーバーレイの検索・索引・解説も新しい進行度にする。</summary>
    private void AdvanceProgress(int stage)
    {
        _settings.ProgressStageId = _db.Stages[stage].Id;
        var error = _renderMode ? null : _settings.TrySave();
        _panel.SetProgress(stage);
        ProgressAdvanced?.Invoke(stage);
        _status = error is null
            ? $"進行度を「{_db.Stages[stage].Label}」まで進めました ・ Esc 閉じる"
            : "進行度を保存できませんでした（この画面を閉じるまでは進めたまま） ・ Esc 閉じる";
        _statusIsError = error is not null;
        Invalidate();
    }

    private ToolStripMenuItem CreateUiScaleMenu()
    {
        var menu = new ToolStripMenuItem("表示の大きさ");
        foreach (var preset in UiScalePresets)
        {
            menu.DropDownItems.Add(new ToolStripMenuItem($"{preset * 100:F0}%", null, (_, _) => SetUiScale(preset)) { Tag = preset });
        }
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(new ToolStripMenuItem("Ctrl＋＋ / Ctrl＋－ / Ctrl＋0 でも変えられます") { Enabled = false });
        menu.DropDownOpening += (_, _) =>
        {
            foreach (var item in menu.DropDownItems.OfType<ToolStripMenuItem>())
            {
                if (item.Tag is double preset) item.Checked = Math.Abs(preset - _settings.UiScale) < 0.001;
            }
        };
        return menu;
    }

    /// <summary>表示の大きさ（Windowsの表示倍率 × 設定の ui_scale）。</summary>
    private float UiScale => (float)_settings.UiScale;

    private float S(float v) => v * DeviceDpi / 96f * UiScale;
    private int Si(float v) => (int)Math.Round(S(v));

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpi();
        if (!_renderMode) Application.AddMessageFilter(this);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        e.Cancel = true; // ウィンドウはモニター全体のまま。中身の大きさだけ変える
        base.OnDpiChanged(e);
        ApplyDpi();
    }

    private void ApplyDpi()
    {
        _statusFont?.Dispose();
        _statusFont = Theme.Font(S(15));
        _panel.ApplyDpi(DeviceDpi, UiScale, maxWidth: ClientSize.Width * 3 / 5);
        LayoutHelp();
        LayoutPanel();
        _rects = _highlights.Select(h => ToView(h.Box)).ToArray();
        Invalidate();
    }

    /// <summary>表示の大きさを変えて、設定に保存する。</summary>
    private void SetUiScale(double value)
    {
        var before = _settings.UiScale;
        _settings.UiScale = value;
        if (_settings.UiScale == before) return;
        ApplyDpi();
        if (!_renderMode) _settings.TrySave(); // 失敗してもエラーログに書くだけ（表示中の画面を邪魔しない）
    }

    /// <summary>表示の大きさを、選択肢の1つ上（direction &gt; 0）か1つ下に変える。</summary>
    private void StepUiScale(int direction)
    {
        var current = _settings.UiScale;
        SetUiScale(direction > 0
            ? UiScalePresets.FirstOrDefault(p => p > current + 0.001, UiScalePresets[^1])
            : UiScalePresets.LastOrDefault(p => p < current - 0.001, UiScalePresets[0]));
    }

    // ---------------------------------------------------------------- 外からの操作

    public void ShowOcrResult(OcrRunResult result)
    {
        _highlights = result.Highlights;
        _lines = result.Lines;
        _rects = _highlights.Select(h => ToView(h.Box)).ToArray();
        _hover = -1;
        var termCount = _highlights.Select(h => h.Term.Id).Distinct().Count();
        _summary = (termCount > 0
                       ? $"用語 {termCount} 件　クリックで解説 ・ ドラッグで囲んで検索 ・ Esc 閉じる"
                       : "用語は見つかりませんでした　ドラッグで囲むか、右上の検索窓から探せます ・ Esc 閉じる")
                   + $"　（{result.TotalTime.TotalMilliseconds:F0} ms）";
        _status = _summary;
        _statusIsError = false;
        Invalidate();
    }

    public void ShowOcrError(string message)
    {
        _status = message + "　Esc 閉じる";
        _statusIsError = true;
        Invalidate();
    }

    public void OpenTerm(DbTerm term) => _panel.ShowTerm(term);

    public void ShowSearch() => _panel.FocusSearch();

    /// <summary>確認用（DialogShot）: 解説パネル。</summary>
    internal TermPanel Panel => _panel;

    /// <summary>パネルを右上に置く。普段は検索窓の高さだけ、用語を開くか検索中・索引は縦いっぱい、最近見た用語はその行のぶんだけ。</summary>
    private void LayoutPanel()
    {
        var w = _panel.Width;
        var h = _panel.DesiredHeight(ClientSize.Height);
        _panel.Bounds = new Rectangle(ClientSize.Width - w, 0, w, h);
        Invalidate(); // パネルが縮んだあとの画面を描き直す
    }

    private Rectangle ToView(Rectangle box) => Rectangle.Inflate(ToViewExact(box), Si(3), Si(3));

    private Rectangle ToViewExact(Rectangle box) =>
        Rectangle.Round(new RectangleF(box.X * _scale + _offset.X, box.Y * _scale + _offset.Y, box.Width * _scale, box.Height * _scale));

    /// <summary>ウィンドウ座標の四角を、元画像の座標にする（<see cref="ToViewExact"/> の逆）。</summary>
    private Rectangle ToImage(Rectangle view) =>
        Rectangle.Round(new RectangleF((view.X - _offset.X) / _scale, (view.Y - _offset.Y) / _scale, view.Width / _scale, view.Height / _scale));

    // ---------------------------------------------------------------- 描画

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;

        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(_view, clip, clip, GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;

        for (var i = 0; i < _rects.Length && !_highlightsHidden; i++)
        {
            if (_rects[i].IntersectsWith(clip)) DrawHighlight(g, i);
        }
        if (_dragging) DrawDragRect(g);
        DrawStatus(g);
    }

    /// <summary>ドラッグで囲んでいる四角（金の点線）。</summary>
    private void DrawDragRect(Graphics g)
    {
        using var fill = new SolidBrush(Theme.SelectionFill);
        using var pen = new Pen(Theme.Gold, Si(2)) { DashStyle = DashStyle.Dot, Alignment = PenAlignment.Inset };
        g.FillRectangle(fill, _dragRect);
        g.DrawRectangle(pen, _dragRect);
    }

    private void DrawHighlight(Graphics g, int i)
    {
        var rect = _rects[i];
        var selected = _highlights[i].Term.Id == _selectedTermId;
        // 濃さ（設定）は塗りと枠の濃さに掛ける。開いている用語の枠は、いつも同じ濃さで見せる
        var strength = _settings.HighlightStrength;
        using var fill = new SolidBrush(Theme.WithStrength(i == _hover ? Theme.HighlightHoverFill : Theme.HighlightFill, strength));
        var width = selected ? Si(3) : strength < 0.8 ? Math.Max(1, Si(1.5f)) : strength > 1.2 ? Si(3) : Si(2);
        using var pen = new Pen(selected ? Theme.SelectedBorder : Theme.WithStrength(Theme.HighlightBorder, strength), width)
        {
            Alignment = PenAlignment.Inset,
        };
        g.FillRectangle(fill, rect);
        g.DrawRectangle(pen, rect);
    }

    /// <summary>ハイライトを隠しているときの案内の帯の文。</summary>
    internal const string HiddenStatus = "ハイライトを隠しています　Ctrl+H か、ここをクリックで戻す ・ Esc 閉じる";

    /// <summary>
    /// 外から案内の帯の前に付ける1行（例: 用語DBを更新したあとの「用語DBを更新しました（…）」）。
    /// オーバーレイを開いているあいだ付け続ける。エラーの文には付けない。null か空で外す。
    /// </summary>
    public string? Notice
    {
        get => _notice;
        set
        {
            _notice = value;
            Invalidate();
        }
    }

    private string? _notice;

    private string StatusText
    {
        get
        {
            if (_statusIsError) return _status;
            var text = _highlightsHidden ? HiddenStatus : _status;
            return string.IsNullOrEmpty(_notice) ? text : _notice + " ・ " + text;
        }
    }

    private const TextFormatFlags StatusFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter;

    /// <summary>
    /// 案内の帯の位置と大きさ。解説パネルの左の範囲の中央に置き、入らなければ折り返す
    /// （狭い画面や大きい表示でも、帯の右の端がパネルの下に隠れない）。
    /// </summary>
    private Rectangle LayoutStatus(Graphics g, string status)
    {
        var areaWidth = ClientSize.Width - _panel.Width; // パネルの左側（パネルが広がっても動かない）
        var margin = Si(12);
        var padX = Si(20);
        var padY = Si(9);
        var maxText = Math.Max(Si(60), areaWidth - margin * 2 - padX * 2);
        var size = TextRenderer.MeasureText(g, status, _statusFont, new Size(maxText, 0), StatusFlags);
        size.Width = Math.Min(size.Width, maxText);
        var x = Math.Max(margin, (areaWidth - size.Width) / 2 - padX);
        return new Rectangle(x, Si(18), size.Width + padX * 2, size.Height + padY * 2);
    }

    /// <summary>今の案内の帯の位置（確認の道具から、隠れていないかを確かめる）。</summary>
    internal Rectangle StatusBounds
    {
        get
        {
            using var g = CreateGraphics();
            return LayoutStatus(g, StatusText);
        }
    }

    private void DrawStatus(Graphics g)
    {
        var status = StatusText;
        _statusRect = LayoutStatus(g, status);
        // 角の丸みは1行のときの高さで決める（折り返して高くなっても、丸みは変えない）
        var radius = Math.Min(_statusRect.Height, TextRenderer.MeasureText(g, "あ", _statusFont, Size.Empty, StatusFlags).Height + Si(9) * 2) / 2;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = Theme.RoundedRect(_statusRect, radius))
        using (var back = new SolidBrush(Theme.StatusBack))
        using (var border = new Pen(_statusIsError ? Theme.Warning : Theme.Border))
        {
            g.FillPath(back, path);
            g.DrawPath(border, path);
        }
        g.SmoothingMode = SmoothingMode.None;
        var text = Rectangle.Inflate(_statusRect, -Si(20), -Si(9));
        TextRenderer.DrawText(g, status, _statusFont, text, _statusIsError ? Theme.Warning : Theme.Text, StatusFlags);
    }

    // ---------------------------------------------------------------- マウス・キーボード

    private int HitTest(Point p)
    {
        if (_highlightsHidden) return -1; // 隠しているあいだは押せない（どこでもドラッグで囲める）
        // 重なっていれば小さい方（内側）を優先する
        var hit = -1;
        for (var i = 0; i < _rects.Length; i++)
        {
            if (!_rects[i].Contains(p)) continue;
            if (hit < 0 || Area(_rects[i]) < Area(_rects[hit])) hit = i;
        }
        return hit;

        static long Area(Rectangle r) => (long)r.Width * r.Height;
    }

    private void SetDragRect(Rectangle rect)
    {
        var pad = Si(3);
        if (_dragRect != Rectangle.Empty) Invalidate(Rectangle.Inflate(_dragRect, pad, pad));
        _dragRect = rect;
        if (_dragRect != Rectangle.Empty) Invalidate(Rectangle.Inflate(_dragRect, pad, pad));
    }

    private void CancelDrag()
    {
        _dragStart = null;
        if (!_dragging) return;
        _dragging = false;
        SetDragRect(Rectangle.Empty);
        Cursor = Cursors.Default;
    }

    /// <summary>
    /// 囲んだ所の文字を検索窓に入れる（あとは検索の流れ: 候補、「追加を申請」、DB との照らし合わせ）。
    /// 送るのは文字だけで、画像は使わない。返り値は入れた文字（なければ空）。
    /// </summary>
    private string SearchSelection()
    {
        var text = TextSelection.Collect(_lines, ToImage(_dragRect));
        CancelDrag();
        if (text.Length == 0)
        {
            _status = "囲んだ所に文字を読み取れませんでした　別の所を囲むか、右上の検索窓から探せます ・ Esc 閉じる";
        }
        else
        {
            _status = _summary;
            _panel.Search(text);
        }
        Invalidate(); // 案内の帯の幅が変わる
        return text;
    }

    /// <summary>確認用（--render --drag）: 画像の rect（元画像の座標）を囲んでいる途中の状態にする。</summary>
    internal void BeginDragForRender(Rectangle imageRect)
    {
        _dragging = true;
        SetDragRect(Rectangle.Intersect(ClientRectangle, ToViewExact(imageRect)));
    }

    /// <summary>確認用（--render --drag）: 囲んでいる四角を離したことにする。返り値は検索窓に入れた文字。</summary>
    internal string EndDragForRender() => SearchSelection();

    /// <summary>押してからこれだけ動いたら、クリックではなくドラッグとみなす。</summary>
    private int DragThreshold => Math.Max(SystemInformation.DragSize.Width, Si(8));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        _panel.HideRecent(); // 静止画を押したら、検索窓の下の最近見た用語を閉じる
        // ハイライトと案内の帯の上は、今までどおりクリックだけ。読み取りが終わるまでは囲めない
        if (e.Button == MouseButtons.Left && _lines.Count > 0 && HitTest(e.Location) < 0 && !_statusRect.Contains(e.Location))
        {
            _dragStart = e.Location;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragStart is { } start && e.Button == MouseButtons.Left)
        {
            if (!_dragging && Math.Max(Math.Abs(e.X - start.X), Math.Abs(e.Y - start.Y)) >= DragThreshold) _dragging = true;
            if (_dragging)
            {
                SetDragRect(Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(
                    Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y))));
                Cursor = Cursors.Cross;
                return;
            }
        }
        var hit = HitTest(e.Location);
        if (hit != _hover)
        {
            if (_hover >= 0) Invalidate(_rects[_hover]);
            _hover = hit;
            if (_hover >= 0) Invalidate(_rects[_hover]);
        }
        Cursor = hit >= 0 || _statusRect.Contains(e.Location) ? Cursors.Hand : Cursors.Default;
    }

    // WinForms では、左ボタンを離すと OnMouseClick → OnMouseUp → マウスのキャプチャーを外す の順に来る
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        if (_dragging) SearchSelection();
        else CancelDrag();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) CancelDrag(); // ボタンを離す前に、別のウィンドウに移ったときなど
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || _dragging) return; // ドラッグを離したときはクリックにしない
        var hit = HitTest(e.Location);
        if (hit >= 0) OpenTerm(_highlights[hit].Term);
        else if (_statusRect.Contains(e.Location))
        {
            if (_highlightsHidden) ToggleHighlights();
            else ShowSearch();
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape when _dragging:
                CancelDrag(); // 囲むのをやめる（オーバーレイは閉じない）
                return true;
            case Keys.Escape when _help is not null:
                CloseHelp(); // 使い方の説明だけを閉じる
                return true;
            case Keys.Control | Keys.H:
                ToggleHighlights();
                return true;
            case Keys.Escape:
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return true;
            case Keys.Control | Keys.F:
                ShowSearch();
                return true;
            // 表示の大きさ（JISキーボードの「＋」は「;」のキー）
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Shift | Keys.Oemplus:
            case Keys.Control | Keys.Add:
                StepUiScale(+1);
                return true;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Subtract:
                StepUiScale(-1);
                return true;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0:
                SetUiScale(1.0);
                return true;
            // 一つ前の用語か索引に戻る（ブラウザと同じキー。← → は段階の切り替えのまま）。
            // 戻ると索引の一覧を捨てることがあるので、フォーカスのある一覧のキーの処理が終わってから戻る
            case Keys.Alt | Keys.Left when _panel.CanGoBack:
                BeginInvoke(_panel.GoBack);
                return true;
            case Keys.Left when _panel.Expanded && !_panel.SearchFocused:
                _panel.Navigate(-1);
                return true;
            case Keys.Right when _panel.Expanded && !_panel.SearchFocused:
                _panel.Navigate(+1);
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        // 最近見た用語は、開くたびではなく閉じるときにまとめて保存する（失敗してもエラーログに書くだけ）
        if (_recentChanged && !_renderMode) _settings.TrySave();
        _recentChanged = false;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        // 別のウィンドウに切り替えたら閉じる（最前面に残り続けないように）
        if (!_renderMode) CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>ホイールを、フォーカスではなくマウスの下にあるコントロールに送る（解説のスクロール用）。</summary>
    public bool PreFilterMessage(ref Message m)
    {
        if (m.Msg != NativeMethods.WM_MOUSEWHEEL) return false;
        var target = NativeMethods.WindowFromPoint(Cursor.Position);
        if (target == IntPtr.Zero || target == m.HWnd) return false;
        if (FromHandle(target) is not { } control || control.FindForm() != this) return false;
        NativeMethods.SendMessage(target, m.Msg, m.WParam, m.LParam);
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Application.RemoveMessageFilter(this);
            _view.Dispose();
            _statusFont?.Dispose();
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
