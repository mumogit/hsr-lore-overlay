using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Ocr;
using HsrLoreOverlay.Request;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 画面右側の解説パネル。検索窓、検索結果、用語の解説（段階の切り替えとネタバレ警告）を表示する。
/// 普段は右上の検索窓だけを出しておき（折りたたみ）、用語を開くか検索すると縦いっぱいに広がる。
/// </summary>
internal sealed class TermPanel : UserControl
{
    private const int MaxSearchResults = 50;

    private sealed record SearchItem(DbTerm Term, string? Alias);
    private sealed record SearchKey(DbTerm Term, string Text, string Key, string Exact);
    /// <summary>検索結果の最後に出す「「〇〇」の追加を申請」の行。</summary>
    private sealed record AddRequestItem(string Name);
    /// <summary>検索結果に出す、選べないお知らせの行（「見つかりませんでした」など）。</summary>
    private sealed record InfoItem(string Text);
    /// <summary>最近見た用語の一覧の最後に出す「用語の索引から探す」の行。</summary>
    private sealed record IndexEntryItem;
    /// <summary>索引の見出しの行（章、種類）。選べない。</summary>
    private sealed record HeaderItem(string Text);
    /// <summary>索引の用語の行。Detail は名前の右に小さく出す（章ごとなら種類、種類ごとなら章）。</summary>
    private sealed record IndexItem(DbTerm Term, string Detail);

    /// <summary>「戻る」で戻る先。一つ前に見ていた用語か、用語の索引。</summary>
    private abstract record BackEntry;
    /// <summary>用語と、そのとき見ていた段階（用語の Stages の番号）。</summary>
    private sealed record TermBack(DbTerm Term, int StageIndex) : BackEntry;
    /// <summary>用語の索引と、そのときの並べ方・選んでいた用語・一覧のいちばん上の行（戻ったときに同じ所を出す）。</summary>
    private sealed record IndexBack(bool ByCategory, string? SelectedId, int TopIndex) : BackEntry;

    /// <summary>追加を申請できる名前の長さの上限（文字数）。長い文は用語ではないとみなし、申請の行を出さない。</summary>
    private const int MaxRequestNameLength = 40;

    /// <summary>戻る先の履歴に残す数（超えたら古いものから捨てる）。</summary>
    private const int MaxHistory = 20;

    private readonly TermDb _db;
    private int _progress;
    private readonly bool _includeFuture;
    private List<SearchKey> _searchKeys;
    /// <summary>最近解説を開いた用語の id（設定のもの。新しい順）。</summary>
    private readonly IReadOnlyList<string> _recentIds;

    private readonly Panel _header;
    private readonly FramePanel _searchBox;
    private readonly Label _searchIcon;
    private readonly TextBox _search;
    private readonly Label _close;
    private readonly Label _menuButton;
    private readonly ToolTip _tips = new();
    private readonly ListBox _results;
    private readonly FlowLayoutPanel _content;
    private readonly Label _footer;

    /// <summary>ネタバレ警告を解除した（用語, 段階の番号）。オーバーレイを閉じるまで有効。</summary>
    private readonly HashSet<(string TermId, int StageIndex)> _revealed = [];

    /// <summary>進行度を進めるかを聞いた用語（同じ用語・同じオーバーレイでは2回聞かない）。</summary>
    private readonly HashSet<string> _askedAdvance = [];

    /// <summary>今出している「進行度を…まで進めますか？」（用語と、進める先の段階）。</summary>
    private (string TermId, int Stage)? _advanceOffer;

    /// <summary>検索窓が空のとき、最近見た用語を出す（検索窓をクリックしたか Ctrl+F で開いたとき。開いたときの自動のフォーカスでは出さない）。</summary>
    private bool _showRecent;

    /// <summary>用語の索引（開いているときだけ作り、閉じたら捨てる）。</summary>
    private Panel? _indexPanel;
    private ListBox? _indexList;
    private ThemedButton? _byChapter, _byCategory;
    private Label? _indexTitle;
    /// <summary>索引の見出しの上の「＜ 〇〇に戻る」（用語を見ていたときに索引を開いたときだけ出す）。</summary>
    private Panel? _indexBackRow;
    private LinkLabel? _indexBack;
    private bool _indexByCategory;

    /// <summary>
    /// 戻る先の履歴（古い順。最後が一つ前）。用語か索引から別の用語へ移るときに積み、戻ると1つ取り出す。
    /// オーバーレイを開いているあいだだけ持ち（パネルごと捨てられる）、× で検索窓だけに戻したときに消す。
    /// </summary>
    private readonly List<BackEntry> _history = [];

    private DbTerm? _term;
    private int _stageIndex;
    /// <summary>用語の上に出すお知らせ（追加を申請しようとした語がもうあったとき）。次に用語を開くと消える。</summary>
    private string? _notice;
    /// <summary>追加を申請しようとした語が、進行度より先の段階の名前として登録されていたときの、その語。</summary>
    private string? _hiddenName;
    /// <summary>ツールチップを付けた本名の欄（作り直すときにツールチップから外す）。</summary>
    private Label? _realNameTip;
    private int _dpi = 96;
    private float _uiScale = 1f;
    private Font? _fontSearch, _fontName, _fontBody, _fontSmall, _fontNav, _iconFont;

    /// <summary>広がった・折りたたまれた（呼び出し側で大きさを変える）。</summary>
    public event EventHandler? ExpandedChanged;

    /// <summary>表示中の用語が変わった（閉じたら null）。</summary>
    public event Action<string?>? TermShown;

    /// <summary>メニューのボタン（≡）が押された。引数はボタン（メニューを出す位置に使う）。</summary>
    public event Action<Control>? MenuRequested;

    /// <summary>用語の申請の画面を開くよう求められた（追加の申請、解説の直しの申請）。</summary>
    public event Action<RequestStart>? RequestRequested;

    /// <summary>「進行度を…まで進めますか？」で「進める」が押された。引数は段階の番号（呼び出し側で保存し、<see cref="SetProgress"/> を呼ぶ）。</summary>
    public event Action<int>? ProgressAdvanceRequested;

    public bool SearchFocused => _search.Focused;

    /// <summary>用語を開いているか検索中なら true。false のときは検索窓だけを出す。</summary>
    public bool Expanded { get; private set; }

    /// <summary>折りたたんだときの高さ（検索窓のぶん）。</summary>
    public int CollapsedHeight => _header.Height + 1;

    /// <summary>検索窓の下に、最近見た用語だけを出している（縦いっぱいには広げない）。</summary>
    public bool ShowingRecent { get; private set; }

    /// <summary>パネルの高さ（full は縦いっぱいのときの高さ）。</summary>
    public int DesiredHeight(int full) =>
        Expanded ? full
        : ShowingRecent ? Math.Min(full, CollapsedHeight + _results.Items.Count * _results.ItemHeight + Si(8))
        : CollapsedHeight;

    /// <summary>一つ前の用語か索引に戻れる（「＜ 〇〇に戻る」と Alt+←）。</summary>
    public bool CanGoBack => _history.Count > 0;

    /// <param name="recentIds">最近解説を開いた用語の id（新しい順）。検索窓が空のときに出す。</param>
    public TermPanel(TermDb db, int progress, bool includeFuture, IReadOnlyList<string>? recentIds = null)
    {
        _db = db;
        _progress = progress;
        _includeFuture = includeFuture;
        _recentIds = recentIds ?? [];
        _searchKeys = BuildSearchKeys();

        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Padding = new Padding(1, 0, 0, 0); // 左端の境界線のぶん

        _search = new TextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Back2,
            ForeColor = Theme.TextBright,
        };
        // オーバーレイを開くと検索窓にフォーカスが入る（すぐ入力できる）ので、フォーカス中も消えない案内文にする
        _search.HandleCreated += (_, _) => NativeMethods.SetCueBanner(_search, "用語を検索（Ctrl+F）");
        _search.TextChanged += (_, _) =>
        {
            if (_search.TextLength > 0) _showRecent = true; // 打った文字を消して空に戻したら、最近見た用語を出す
            UpdateSearch();
        };
        _search.KeyDown += OnSearchKeyDown;
        _search.MouseDown += (_, _) => ShowRecent();

        // 虫めがねのアイコン（Windows 10/11 標準のアイコンフォント）
        _searchIcon = new Label
        {
            Dock = DockStyle.Left,
            Text = "\uE721",
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.SubText,
            BackColor = Theme.Back2,
            UseMnemonic = false,
        };
        _searchIcon.Click += (_, _) => FocusSearch();

        // 検索窓の囲み（細い金の枠。入力中は明るくする）
        _searchBox = new FramePanel { Dock = DockStyle.Fill, BackColor = Theme.Back2 };
        _searchBox.Controls.Add(_search);
        _searchBox.Controls.Add(_searchIcon);
        _search.GotFocus += (_, _) => _searchBox.Invalidate();
        _search.LostFocus += (_, _) => _searchBox.Invalidate();

        _close = IconButton("\uE711", "閉じる（検索窓だけに戻す）");
        _close.Click += (_, _) => CloseTerm();

        // メニュー（設定・進行度・表示の大きさ・終了）。検索窓の右端に常に出す
        _menuButton = IconButton("\uE700", "メニュー（設定・進行度・用語の索引・使い方など）");
        _menuButton.Click += (_, _) => MenuRequested?.Invoke(_menuButton);

        // ドッキングは後から追加したものが先に配置される（右端から ≡、×）
        _header = new Panel { Dock = DockStyle.Top };
        _header.Controls.Add(_searchBox);
        _header.Controls.Add(_close);
        _header.Controls.Add(_menuButton);

        _results = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Back,
            ForeColor = Theme.Text,
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            Visible = false,
        };
        _results.DrawItem += OnDrawResult;
        _results.MouseClick += (_, e) =>
        {
            var i = _results.IndexFromPoint(e.Location);
            if (i >= 0) OpenResult(i);
        };
        _results.HandleCreated += (_, _) => NativeMethods.SetWindowTheme(_results.Handle, "DarkMode_Explorer", null);

        _content = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.Back,
        };
        _content.HandleCreated += (_, _) => NativeMethods.SetWindowTheme(_content.Handle, "DarkMode_Explorer", null);

        _footer = new Label
        {
            Dock = DockStyle.Bottom,
            ForeColor = Theme.SubText,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false,
            AutoEllipsis = true,
        };
        _footer.Paint += (_, e) => Theme.DrawDots(e.Graphics, Si(12), _footer.Width - Si(12), 0, S(1));
        _footer.Text = FooterText;

        // ドッキングは後から追加したものが先に配置される（ヘッダー → フッター → 本文）
        Controls.Add(_content);
        Controls.Add(_results);
        Controls.Add(_footer);
        Controls.Add(_header);
        UpdateState();
    }

    private float S(float v) => v * _dpi / 96f * _uiScale;
    private int Si(float v) => (int)Math.Round(S(v));

    /// <summary>アイコンだけのボタン（×、≡）。マウスが乗ると金色にする。</summary>
    private Label IconButton(string glyph, string tip)
    {
        var label = new Label
        {
            Dock = DockStyle.Right,
            Text = glyph,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.SubText,
            UseMnemonic = false,
            Cursor = Cursors.Hand,
        };
        label.MouseEnter += (_, _) => label.ForeColor = Theme.Gold;
        label.MouseLeave += (_, _) => label.ForeColor = Theme.SubText;
        _tips.SetToolTip(label, tip);
        return label;
    }

    /// <summary>
    /// モニターのDPIと表示の大きさ（設定の ui_scale）に合わせて、フォントと大きさを決め直す。
    /// 幅は maxWidth を超えないようにする（小さい画面で表示を大きくしたとき用）。
    /// </summary>
    public void ApplyDpi(int dpi, float uiScale, int maxWidth)
    {
        _dpi = dpi;
        _uiScale = uiScale;
        // 大きさが変わったときだけ作り直す（同じ大きさで作り直すと、検索窓などが古いフォントを使い続けて、捨てたあとに描けなくなる）
        if (Theme.NeedsFont(_fontBody, S(16)))
        {
            foreach (var f in new[] { _fontSearch, _fontName, _fontBody, _fontSmall, _fontNav }) f?.Dispose();
            _fontSearch = Theme.Font(S(16));
            _fontName = Theme.Font(S(26), FontStyle.Bold);
            _fontBody = Theme.Font(S(16));
            _fontSmall = Theme.Font(S(13));
            _fontNav = Theme.Font(S(15));
        }

        Width = Math.Min(Si(460), maxWidth);
        _search.Font = _fontSearch;
        if (Theme.NeedsFont(_iconFont, S(16)))
        {
            _iconFont?.Dispose();
            _iconFont = new Font("Segoe MDL2 Assets", S(16), FontStyle.Regular, GraphicsUnit.Pixel);
        }
        _searchIcon.Font = _iconFont;
        _searchIcon.Width = Si(36);
        _close.Font = _iconFont;
        _close.Width = Si(38);
        _menuButton.Font = _iconFont;
        _menuButton.Width = Si(40);

        // 枠のない入力欄は上に詰めて置かれるので、上下の余白で枠の中央に来るようにする
        var textHeight = _search.PreferredHeight;
        var boxHeight = textHeight + Si(16);
        var top = (boxHeight - textHeight) / 2;
        _searchBox.Padding = new Padding(1, top, Si(10), boxHeight - textHeight - top);
        _header.Padding = new Padding(Si(14), Si(14), Si(6), Si(10));
        _header.Height = boxHeight + _header.Padding.Vertical;
        _results.Font = _fontBody;
        _results.ItemHeight = Si(36);
        _content.Padding = new Padding(Si(18), Si(4), Si(10), Si(18));
        _footer.Font = _fontSmall;
        _footer.Height = Si(34);
        _footer.Padding = new Padding(Si(16), 0, Si(12), 0);
        LayoutIndex();
        Rebuild();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawLine(pen, 0, 0, 0, Height);
        if (!Expanded) e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }

    /// <summary>用語を開いているか検索中かに合わせて、表示する部分と広がり方を決める。</summary>
    private void UpdateState()
    {
        var searching = _search.TextLength > 0 && TextNormalizer.ForSearch(_search.Text).Length > 0;
        var indexing = _indexPanel is not null && !searching && _term is null;
        var recent = _showRecent && _search.TextLength == 0 && _term is null && !indexing;
        var expanded = searching || _term is not null || indexing;
        if (recent && !ShowingRecent) FillRecent();
        _results.Visible = searching || recent;
        _content.Visible = !searching && _term is not null;
        if (_indexPanel is not null) _indexPanel.Visible = indexing;
        _footer.Visible = expanded;
        _close.Visible = expanded || recent;
        if (expanded == Expanded && recent == ShowingRecent) return;
        Expanded = expanded;
        ShowingRecent = recent;
        ExpandedChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    /// <summary>用語・検索・索引を閉じて、検索窓だけに戻す（戻る先の履歴も消す）。</summary>
    private void CloseTerm()
    {
        _term = null;
        _notice = null;
        _showRecent = false;
        _history.Clear();
        CloseIndex();
        _search.Clear();
        Rebuild();
        UpdateState();
        TermShown?.Invoke(null);
    }

    /// <summary>検索窓にフォーカスを移す（Ctrl+F など）。空なら最近見た用語を出す。</summary>
    public void FocusSearch()
    {
        _search.Focus();
        _search.SelectAll();
        ShowRecent();
    }

    /// <summary>検索窓にフォーカスを戻す（最近見た用語は出さない。使い方の説明を閉じたあと）。</summary>
    public void FocusSearchBox() => _search.Focus();

    /// <summary>検索窓が空で、用語も索引も開いていなければ、最近見た用語を出す。</summary>
    private void ShowRecent()
    {
        _showRecent = true;
        UpdateState();
    }

    /// <summary>最近見た用語の一覧を閉じる（静止画をクリックしたときなど）。</summary>
    public void HideRecent()
    {
        if (!_showRecent) return;
        _showRecent = false;
        UpdateState();
    }

    /// <summary>検索結果の欄に、最近見た用語（進行度より先のものは出さない）と「用語の索引から探す」を入れる。</summary>
    private void FillRecent()
    {
        var terms = _recentIds.Select(_db.Find).OfType<DbTerm>().Where(IsVisibleInLists).Take(Settings.MaxRecentTerms).ToList();
        _results.BeginUpdate();
        _results.Items.Clear();
        _results.Items.Add(new HeaderItem("最近見た用語"));
        if (terms.Count == 0) _results.Items.Add(new InfoItem("まだありません"));
        foreach (var term in terms) _results.Items.Add(new SearchItem(term, null));
        _results.Items.Add(new IndexEntryItem());
        _results.SelectedIndex = -1; // 何も打っていないので、Enter で勝手に開かない（↓ で選べる）
        _results.EndUpdate();
    }

    /// <summary>進行度を変える（「進行度を…まで進めますか？」で進めたとき）。検索・索引・本文を作り直す。</summary>
    public void SetProgress(int progress)
    {
        if (progress == _progress) return;
        _progress = progress;
        _advanceOffer = null;
        _searchKeys = BuildSearchKeys();
        _footer.Text = FooterText;
        if (_indexList is not null) FillIndex();
        if (_search.TextLength > 0) UpdateSearch();
        else if (ShowingRecent) FillRecent();
        Rebuild();
    }

    private string FooterText => _progress >= 0 ? $"進行度: {_db.Stages[_progress].Label}まで" : "進行度: 未設定";

    /// <summary>
    /// 検索窓に文字を入れて検索する（静止画をドラッグで囲んだ文字）。検索窓に打ったときと同じ動きになる。
    /// フォーカスを検索窓に移し、カーソルを最後に置く（OCR の読み違いをそのまま直せるように）。
    /// </summary>
    public void Search(string text)
    {
        _search.Text = text;
        _search.Focus();
        _search.Select(_search.TextLength, 0);
    }

    // ---------------------------------------------------------------- 用語の表示

    /// <summary>
    /// 用語を開く（ハイライト・検索・最近見た用語・索引・関連の用語・追加の申請で「もうあります」のとき）。
    /// 見ていた用語か索引は戻る先の履歴に積み、「＜ 〇〇に戻る」で戻れるようにする。同じ用語を開き直したときは積まない。
    /// </summary>
    public void ShowTerm(DbTerm term) => ShowTerm(term, notice: null);

    private void ShowTerm(DbTerm term, string? notice)
    {
        if (_term?.Id != term.Id) PushHistory();
        CloseIndex(); // 索引は履歴に積んだので捨てる（戻るときに作り直す）
        // 進行度までに読める最新の段階から開く。まだ読める段階がなければ最初の段階（ネタバレ警告つき）
        var stageIndex = 0;
        for (var i = 0; i < term.Stages.Count; i++)
        {
            if (term.Stages[i].From <= _progress) stageIndex = i;
        }
        ShowPage(term, stageIndex, notice);
    }

    /// <summary>用語の解説を、指定した段階で出す（開くときと、戻るとき）。</summary>
    private void ShowPage(DbTerm term, int stageIndex, string? notice)
    {
        if (_term?.Id != term.Id) _advanceOffer = null;
        _term = term;
        _stageIndex = stageIndex;
        _notice = notice;
        _showRecent = false;
        if (_search.TextLength > 0) _search.Clear(); // 検索結果を閉じて本文を出す
        Rebuild();
        UpdateState();
        TermShown?.Invoke(term.Id);
    }

    /// <summary>見ている用語か索引を、戻る先の履歴に積む（何も開いていなければ積まない）。MaxHistory を超えたら古いものから捨てる。</summary>
    private void PushHistory()
    {
        BackEntry? entry = _term is not null ? new TermBack(_term, _stageIndex)
            : _indexList is not null ? new IndexBack(_indexByCategory, (_indexList.SelectedItem as IndexItem)?.Term.Id, _indexList.TopIndex)
            : null;
        if (entry is null) return;
        _history.Add(entry);
        if (_history.Count > MaxHistory) _history.RemoveAt(0);
    }

    /// <summary>
    /// 一つ前の用語か索引に戻る（「＜ 〇〇に戻る」、Alt+←）。用語はそのとき見ていた段階で出し、
    /// 「進行度を…まで進めますか？」は出さない（ネタバレの解除は、オーバーレイを閉じるまで覚えている）。戻る操作は履歴に積まない。
    /// </summary>
    public void GoBack()
    {
        if (_history.Count == 0) return;
        var entry = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        _advanceOffer = null;
        switch (entry)
        {
            case TermBack back:
                CloseIndex();
                ShowPage(back.Term, Math.Clamp(back.StageIndex, 0, Math.Max(0, back.Term.Stages.Count - 1)), notice: null);
                break;
            case IndexBack back:
                OpenIndex(back);
                break;
        }
    }

    /// <summary>
    /// 「＜ 〇〇に戻る」の文とツールチップを、一つ前の履歴に合わせる。
    /// 用語の名前が長くて maxWidth に収まらなければ、名前を「…」で切る（「に戻る」は残す）。
    /// </summary>
    private void SetBackLink(LinkLabel link, int maxWidth)
    {
        if (_history[^1] is not TermBack back)
        {
            link.Text = "＜ 用語の索引に戻る";
            _tips.SetToolTip(link, "用語の索引に戻ります（Alt+←）");
            return;
        }
        var name = back.Term.Name;
        link.Text = $"＜ {name}に戻る";
        if (link.PreferredWidth > maxWidth)
        {
            // 収まるいちばん長い名前の頭を探す（サロゲートペアや結合文字を分けないよう、文字の単位で数える）
            var info = new System.Globalization.StringInfo(name);
            string Cut(int n) => $"＜ {(n > 0 ? info.SubstringByTextElements(0, n) : "")}…に戻る";
            int lo = 0, hi = info.LengthInTextElements - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                link.Text = Cut(mid);
                if (link.PreferredWidth <= maxWidth) lo = mid;
                else hi = mid - 1;
            }
            link.Text = Cut(lo);
        }
        _tips.SetToolTip(link, $"「{name}」に戻ります（Alt+←）");
    }

    public void Navigate(int delta)
    {
        if (_term is null) return;
        var next = Math.Clamp(_stageIndex + delta, 0, Math.Max(0, _term.Stages.Count - 1));
        if (next == _stageIndex) return;
        _stageIndex = next;
        Rebuild();
    }

    private bool IsVisibleInLists(DbTerm term) => _includeFuture || term.FirstAppears <= _progress;

    private int ContentWidth =>
        Width - Padding.Horizontal - _content.Padding.Horizontal - SystemInformation.GetVerticalScrollBarWidthForDpi(_dpi) - 2;

    /// <summary>表示中の用語の本文を作り直す。</summary>
    private void Rebuild()
    {
        _content.SuspendLayout();
        if (_realNameTip is not null)
        {
            _tips.SetToolTip(_realNameTip, null);
            _realNameTip = null;
        }
        foreach (Control c in _content.Controls)
        {
            _tips.SetToolTip(c, null);
            foreach (Control child in c.Controls) _tips.SetToolTip(child, null); // 申請のリンクは横に並べる枠の中
        }
        while (_content.Controls.Count > 0) _content.Controls[0].Dispose();

        if (_term is null)
        {
            AddLabel("画面のハイライトをクリックするか、用語を検索してください。", _fontBody, Theme.SubText, Si(12));
            _content.ResumeLayout();
            return;
        }

        var term = _term;
        if (_history.Count > 0)
        {
            var back = RequestLink("", "");
            back.Margin = new Padding(0, Si(8), 0, 0);
            back.LinkClicked += (_, _) => BeginInvoke(GoBack);
            _content.Controls.Add(back);
            // 幅は入れてから測る（表示倍率の違うモニターでは、入れたときに文字の大きさが変わることがある）
            SetBackLink(back, ContentWidth);
        }
        if (_notice is not null) AddLabel(_notice, _fontSmall, Theme.Link, Si(10));
        AddLabel(term.Name, _fontName, Theme.Gold, Si(6));
        if (term.Category == "character") AddRealName(term);
        AddLabel($"{TermDb.CategoryLabel(term.Category)} ・ 初登場: {_db.Stages[term.FirstAppears].Label}", _fontSmall, Theme.SubText, Si(2));
        _content.Controls.Add(new OrnamentLine
        {
            LineScale = S(1),
            BackColor = Theme.Back,
            Size = new Size(ContentWidth, Si(14)),
            Margin = new Padding(0, Si(10), 0, 0),
        });

        Control? latest = null;
        if (term.Stages.Count == 0)
        {
            AddLabel("解説はまだありません。", _fontBody, Theme.SubText, Si(14));
        }
        else
        {
            _content.Controls.Add(BuildNavigation(term));

            for (var i = 0; i <= _stageIndex; i++)
            {
                var stageText = term.Stages[i];
                var stage = _db.Stages[stageText.From];
                var isLatest = i == _stageIndex;
                var header = AddLabel($"{stage.Label}まで ・ Ver.{stage.Version}", _fontSmall,
                                      isLatest ? Theme.Gold : Theme.SubText, Si(14));
                if (isLatest) latest = header;

                if (stageText.From > _progress && !_revealed.Contains((term.Id, i)))
                {
                    _content.Controls.Add(BuildSpoilerWarning(term));
                    break; // 警告より後の段階は出さない
                }
                AddLabel(stageText.Text, _fontBody, isLatest ? Theme.Text : Theme.OldText, Si(4));
            }

            if (_advanceOffer is { } offer && offer.TermId == term.Id && offer.Stage > _progress)
            {
                _content.Controls.Add(BuildAdvanceOffer(offer.Stage));
            }
        }

        var related = term.Related.Select(_db.Find).OfType<DbTerm>().Where(IsVisibleInLists).ToList();
        if (related.Count > 0)
        {
            AddLabel("関連", _fontSmall, Theme.SubText, Si(22));
            var links = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, Si(4), 0, 0),
            };
            foreach (var r in related)
            {
                var link = new LinkLabel
                {
                    Text = r.Name,
                    AutoSize = true,
                    Font = _fontBody,
                    LinkColor = Theme.Link,
                    ActiveLinkColor = Theme.TextBright,
                    VisitedLinkColor = Theme.Link,
                    LinkBehavior = LinkBehavior.HoverUnderline,
                    UseMnemonic = false,
                    Margin = new Padding(0, 0, Si(16), Si(6)),
                };
                // クリック中のコントロールを作り直すと例外になるので、処理が終わってから切り替える
                link.LinkClicked += (_, _) => BeginInvoke(() => ShowTerm(r));
                links.Controls.Add(link);
            }
            _content.Controls.Add(links);
        }

        // 解説の直しの申請と、気になる点の報告（進行度までに出る用語だけ。先の用語は、進行度を上げてから申請する）
        if (term.FirstAppears <= _progress)
        {
            var requests = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                MaximumSize = new Size(ContentWidth, 0),
                Margin = new Padding(0, Si(26), 0, 0),
            };
            var edit = RequestLink("この解説の直しを申請", "解説の誤りや抜け、段階の誤りを申請します（ブラウザで申請ページを開きます）");
            edit.LinkClicked += (_, _) => BeginInvoke(() =>
                RequestRequested?.Invoke(new RequestStart(RequestKind.Edit, term.Name, term, _stageIndex)));
            var report = RequestLink("この解説について報告", "分かりにくい・間違っていそう・ネタバレだった・リークかも・用語にしなくてよい、などを知らせます（直した本文は要りません）");
            report.LinkClicked += (_, _) => BeginInvoke(() =>
                RequestRequested?.Invoke(new RequestStart(RequestKind.Report, term.Name, term, LastShownStage(term))));
            requests.Controls.Add(edit);
            requests.Controls.Add(report);
            _content.Controls.Add(requests);
        }

        _content.ResumeLayout();
        if (latest is not null) _content.ScrollControlIntoView(latest);
    }

    /// <summary>解説の下の、枠のない申請のリンク。</summary>
    private LinkLabel RequestLink(string text, string tip)
    {
        var link = new LinkLabel
        {
            Text = text,
            AutoSize = true,
            Font = _fontSmall,
            LinkColor = Theme.SubText,
            ActiveLinkColor = Theme.TextBright,
            VisitedLinkColor = Theme.SubText,
            LinkBehavior = LinkBehavior.HoverUnderline,
            UseMnemonic = false,
            Margin = new Padding(0, 0, Si(20), Si(4)),
        };
        _tips.SetToolTip(link, tip);
        return link;
    }

    /// <summary>
    /// 本文まで出ている、いちばん後の段階（用語の Stages の番号）。ネタバレの警告で止まっていれば、その前の段階。
    /// 本文が1つも出ていなければ -1（報告の「見ていた段階」は初登場の段階になる）。
    /// </summary>
    private int LastShownStage(DbTerm term)
    {
        var shown = -1;
        for (var i = 0; i <= _stageIndex && i < term.Stages.Count; i++)
        {
            if (term.Stages[i].From > _progress && !_revealed.Contains((term.Id, i))) break;
            shown = i;
        }
        return shown;
    }

    private Label AddLabel(string text, Font? font, Color color, int top)
    {
        var label = new Label
        {
            Text = text,
            Font = font,
            ForeColor = color,
            AutoSize = true,
            UseMnemonic = false,
            MaximumSize = new Size(ContentWidth, 0),
            Margin = new Padding(0, top, 0, 0),
        };
        _content.Controls.Add(label);
        return label;
    }

    /// <summary>
    /// 人物の「本名」の欄。人物にはいつも出し、本名は明かされた段階を表示しているときだけ書く（それ以外は見出しだけ）。
    /// 欄のあるなしや高さで、本名のある人物だと分からないように、いつも1行にする（長ければ「…」で切り、全体はツールチップで出す）。
    /// </summary>
    private void AddRealName(DbTerm term)
    {
        var text = RevealedRealName(term) is { } name ? $"本名　{name}" : "本名";
        var label = new Label
        {
            Text = text,
            Font = _fontSmall,
            ForeColor = Theme.SubText,
            AutoEllipsis = true,
            UseMnemonic = false,
            Margin = new Padding(0, Si(2), 0, 0),
        };
        label.Size = new Size(ContentWidth, label.PreferredHeight);
        if (label.PreferredWidth > label.Width)
        {
            _tips.SetToolTip(label, text);
            _realNameTip = label;
        }
        _content.Controls.Add(label);
    }

    /// <summary>
    /// 表示している段階で明かされている本名。なければ null。
    /// 表示している段階（＜＞で選んだ段階）の番号が本名の from 以上のときだけ。
    /// 進行度より先の段階は、ネタバレ警告を解除するまで本文と同じく出さない。解説の段階がない用語は、進行度で決める。
    /// </summary>
    private string? RevealedRealName(DbTerm term)
    {
        if (term.RealName is not { } realName) return null;
        if (term.Stages.Count == 0) return realName.From <= _progress ? realName.Text : null;
        for (var i = 0; i <= _stageIndex; i++)
        {
            if (term.Stages[i].From > _progress && !_revealed.Contains((term.Id, i))) return null;
        }
        return realName.From <= term.Stages[_stageIndex].From ? realName.Text : null;
    }

    private Control BuildNavigation(DbTerm term)
    {
        var count = term.Stages.Count;
        var beyond = term.Stages[_stageIndex].From > _progress;

        var row = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Size = new Size(ContentWidth, Si(40)),
            Margin = new Padding(0, Si(14), 0, 0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Si(48)));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Si(48)));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        row.Controls.Add(NavButton("＜", _stageIndex > 0, -1), 0, 0);
        row.Controls.Add(new Label
        {
            Text = $"段階 {_stageIndex + 1} / {count}" + (beyond ? " ・ 進行度より先" : ""),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = _fontNav,
            ForeColor = beyond ? Theme.Warning : Theme.Text,
            UseMnemonic = false,
            Margin = new Padding(0),
        }, 1, 0);
        row.Controls.Add(NavButton("＞", _stageIndex < count - 1, +1), 2, 0);
        return row;
    }

    private ThemedButton NavButton(string text, bool enabled, int delta)
    {
        var button = new ThemedButton
        {
            Text = text,
            Enabled = enabled,
            Dock = DockStyle.Fill,
            Font = _fontNav,
            Margin = new Padding(0),
            TabStop = false,
        };
        button.Click += (_, _) => BeginInvoke(() => Navigate(delta));
        return button;
    }

    private Control BuildSpoilerWarning(DbTerm term)
    {
        var width = ContentWidth;
        var box = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            MinimumSize = new Size(width, 0),
            MaximumSize = new Size(width, 0),
            BackColor = Theme.SpoilerBack,
            Padding = new Padding(Si(14)),
            Margin = new Padding(0, Si(6), 0, 0),
        };
        box.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.WarningBorder);
            e.Graphics.DrawRectangle(pen, 0, 0, box.Width - 1, box.Height - 1);
        };
        var progressLabel = _progress >= 0 ? $"{_db.Stages[_progress].Label}まで" : "未設定";
        box.Controls.Add(new Label
        {
            Text = $"ここから先は、登録した進行度（{progressLabel}）より後の情報です。ネタバレを含みます。",
            AutoSize = true,
            MaximumSize = new Size(width - Si(28), 0),
            Font = _fontBody,
            ForeColor = Theme.Text,
            UseMnemonic = false,
        });
        var reveal = new ThemedButton
        {
            Text = "ネタバレを表示する",
            Kind = ButtonKind.Warning,
            Font = _fontBody,
            BackColor = Theme.SpoilerBack,
            Margin = new Padding(0, Si(12), 0, 0),
        };
        reveal.Size = reveal.GetPreferredSize(Size.Empty);
        reveal.Click += (_, _) => BeginInvoke(() =>
        {
            for (var k = 0; k <= _stageIndex; k++) _revealed.Add((term.Id, k));
            // 進行度より先の段階を開いたら、進行度を進めるかを1回だけ聞く（同じ用語・同じオーバーレイでは聞かない）
            var stage = term.Stages[_stageIndex].From;
            if (stage > _progress && _askedAdvance.Add(term.Id)) _advanceOffer = (term.Id, stage);
            Rebuild();
        });
        box.Controls.Add(reveal);
        return box;
    }

    /// <summary>「進行度を『…』まで進めますか？」（ネタバレの警告を解いて、進行度より先の段階を開いたとき）。</summary>
    private Control BuildAdvanceOffer(int stage)
    {
        var width = ContentWidth;
        var box = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            MinimumSize = new Size(width, 0),
            MaximumSize = new Size(width, 0),
            BackColor = Theme.Back2,
            Padding = new Padding(Si(14), Si(12), Si(14), Si(12)),
            Margin = new Padding(0, Si(14), 0, 0),
        };
        box.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, box.Width - 1, box.Height - 1);
        };
        box.Controls.Add(new Label
        {
            Text = $"進行度を「{_db.Stages[stage].Label}」まで進めますか？",
            AutoSize = true,
            MaximumSize = new Size(width - Si(28), 0),
            Font = _fontBody,
            ForeColor = Theme.Text,
            BackColor = Theme.Back2,
            UseMnemonic = false,
        });
        box.SetFlowBreak(box.Controls[0], true);

        var advance = new ThemedButton { Text = "進める", Kind = ButtonKind.Primary, Font = _fontBody, BackColor = Theme.Back2, Margin = new Padding(0, Si(12), Si(10), 0) };
        advance.Size = advance.GetPreferredSize(Size.Empty);
        advance.Click += (_, _) => BeginInvoke(() =>
        {
            _advanceOffer = null;
            ProgressAdvanceRequested?.Invoke(stage);
        });
        var once = new ThemedButton { Text = "今回だけ見る", Font = _fontBody, BackColor = Theme.Back2, Margin = new Padding(0, Si(12), 0, 0) };
        once.Size = once.GetPreferredSize(Size.Empty);
        once.Click += (_, _) => BeginInvoke(() =>
        {
            _advanceOffer = null;
            Rebuild();
        });
        box.Controls.Add(advance);
        box.Controls.Add(once);
        return box;
    }

    // ---------------------------------------------------------------- 検索

    private List<SearchKey> BuildSearchKeys()
    {
        var keys = new List<SearchKey>();
        foreach (var term in _db.Terms)
        {
            var limit = Math.Max(_progress, term.FirstAppears);
            foreach (var surface in term.Surfaces.Where(s => s.From <= limit))
            {
                keys.Add(new SearchKey(term, surface.Text, TextNormalizer.ForSearch(surface.Text), ExactKey(surface.Text)));
            }
        }
        return keys;
    }

    /// <summary>同じ語かを比べるための形（ゆるい照合はせず、全角・半角、空白と記号、英字の大小だけをそろえる）。</summary>
    private static string ExactKey(string s) => TextNormalizer.ForMatching(s, loose: false).ToLowerInvariant();

    private void UpdateSearch()
    {
        var query = TextNormalizer.ForSearch(_search.Text);
        if (query.Length == 0)
        {
            UpdateState();
            return;
        }

        // 前方一致を先に、短い表記を先に。用語ごとに一番よい表記だけを残す
        var items = _searchKeys
            .Where(k => IsVisibleInLists(k.Term))
            .Select(k => (k.Term, k.Text, Index: k.Key.IndexOf(query, StringComparison.Ordinal), k.Key.Length))
            .Where(x => x.Index >= 0)
            .OrderBy(x => x.Index == 0 ? 0 : 1)
            .ThenBy(x => x.Length)
            .DistinctBy(x => x.Term.Id)
            .Take(MaxSearchResults)
            .Select(x => new SearchItem(x.Term, x.Text == x.Term.Name ? null : x.Text))
            .ToArray();

        // 同じ語が一覧になければ、最後に追加の申請の行を出す
        var name = _search.Text.Trim();
        var exact = ExactKey(name);
        var known = _searchKeys.Any(k => k.Exact == exact && IsVisibleInLists(k.Term));
        _results.BeginUpdate();
        _results.Items.Clear();
        if (items.Length == 0) _results.Items.Add(new InfoItem("見つかりませんでした"));
        _results.Items.AddRange(items);
        // 1文字で候補があるときは、打っている途中とみなして出さない
        if (!known && exact.Length > 0 && name.Length <= MaxRequestNameLength && (items.Length == 0 || exact.Length >= 2))
        {
            _results.Items.Add(_hiddenName == name
                ? new InfoItem("この名前は、進行度より先の段階で登録されています")
                : new AddRequestItem(name));
        }
        _results.SelectedIndex = FirstSelectable(0, +1);
        _results.EndUpdate();
        UpdateState();
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_results.Visible || _results.Items.Count == 0) return;
        switch (e.KeyCode)
        {
            case Keys.Down:
                if (FirstSelectable(_results.SelectedIndex + 1, +1) is var down and >= 0) _results.SelectedIndex = down;
                e.Handled = true;
                break;
            case Keys.Up:
                if (FirstSelectable(_results.SelectedIndex - 1, -1) is var up and >= 0) _results.SelectedIndex = up;
                e.Handled = true;
                break;
            case Keys.Enter:
                if (_results.SelectedIndex >= 0) OpenResult(_results.SelectedIndex);
                e.Handled = e.SuppressKeyPress = true;
                break;
        }
    }

    /// <summary>from から step の向きに見て、最初に選べる行（お知らせ・見出しの行でない行）。なければ -1。</summary>
    private int FirstSelectable(int from, int step) => FirstSelectable(_results, from, step);

    private static int FirstSelectable(ListBox list, int from, int step)
    {
        for (var i = from; i >= 0 && i < list.Items.Count; i += step)
        {
            if (list.Items[i] is not (InfoItem or HeaderItem)) return i;
        }
        return -1;
    }

    private void OpenResult(int index)
    {
        switch (_results.Items[index])
        {
            case SearchItem item:
                ShowTerm(item.Term);
                break;
            case AddRequestItem add:
                RequestAdd(add.Name);
                break;
            case IndexEntryItem:
                OpenIndex();
                break;
        }
    }

    // ---------------------------------------------------------------- 用語の索引

    /// <summary>
    /// 用語の索引を開く（≡ のメニュー、最近見た用語の下の行から）。進行度までの用語を、章（初登場の段階）ごとか種類ごとに並べる。
    /// 進行度より先の用語は、設定の「先の用語も検索に出す」がオンのときだけ出す（検索と同じ決まり）。開いているあいだだけ一覧を作る。
    /// 用語を見ていたときは、その用語を戻る先の履歴に積む（見出しの上の「＜ 〇〇に戻る」で戻れる）。
    /// </summary>
    public void OpenIndex() => OpenIndex(restore: null);

    /// <param name="restore">戻ってきたときの索引の状態（並べ方・選んでいた用語・いちばん上の行）。null なら、ふつうに開く。</param>
    private void OpenIndex(IndexBack? restore)
    {
        if (_indexPanel is null && restore is null) PushHistory();
        _term = null;
        _notice = null;
        _showRecent = false;
        if (_search.TextLength > 0) _search.Clear();
        if (restore is not null) _indexByCategory = restore.ByCategory;
        if (_indexPanel is null)
        {
            _indexList = new ListBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Back,
                ForeColor = Theme.Text,
                DrawMode = DrawMode.OwnerDrawFixed,
                IntegralHeight = false,
            };
            _indexList.DrawItem += OnDrawIndex;
            // 用語を開くと索引を捨てるので、一覧のクリックやキーの処理が終わってから開く
            _indexList.MouseClick += (_, e) =>
            {
                var i = _indexList.IndexFromPoint(e.Location);
                if (i >= 0) BeginInvoke(() => OpenIndexItem(i));
            };
            _indexList.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                var i = _indexList.SelectedIndex;
                if (i >= 0) BeginInvoke(() => OpenIndexItem(i));
                e.Handled = e.SuppressKeyPress = true;
            };
            _indexList.HandleCreated += (_, _) => NativeMethods.SetWindowTheme(_indexList.Handle, "DarkMode_Explorer", null);

            // 見出しは残りの幅に入るだけ（狭いときは「…」で切る。切り替えのボタンは右に先に置くので、いつも見える）
            _indexTitle = new Label { AutoSize = false, AutoEllipsis = true, ForeColor = Theme.Gold, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
            _byChapter = new ThemedButton { Text = "章ごと", TabStop = false };
            _byCategory = new ThemedButton { Text = "種類ごと", TabStop = false };
            _byChapter.Click += (_, _) => SetIndexOrder(byCategory: false);
            _byCategory.Click += (_, _) => SetIndexOrder(byCategory: true);
            var bar = new Panel { Dock = DockStyle.Top };
            bar.Controls.Add(_indexTitle);
            bar.Controls.Add(_byChapter);
            bar.Controls.Add(_byCategory);
            bar.Paint += (_, e) => Theme.DrawDots(e.Graphics, Si(12), bar.Width - Si(12), bar.Height - 1, S(1));

            // 見出しの上の「＜ 〇〇に戻る」（解説の本文のいちばん上のものと同じ形。戻る先がなければ行ごと隠す）
            _indexBack = RequestLink("", "");
            _indexBack.LinkClicked += (_, _) => BeginInvoke(GoBack);
            _indexBackRow = new Panel { Dock = DockStyle.Top, Visible = false };
            _indexBackRow.Controls.Add(_indexBack);

            // ドッキングは後から追加したものが先に配置される（上から 戻るの行、見出しの行、残りが一覧）
            _indexPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Back };
            _indexPanel.Controls.Add(_indexList);
            _indexPanel.Controls.Add(bar);
            _indexPanel.Controls.Add(_indexBackRow);
            Controls.Add(_indexPanel);
            // ドッキングは子の並びの後ろから順に配置される。いちばん前に置いて最後に配置し、ヘッダーとフッターの残りを埋める
            // （後ろに置くと先に全体を埋め、見出しの行の「章ごと」「種類ごと」が検索窓の行の下に隠れる）
            _indexPanel.BringToFront();
            LayoutIndex();
            FillIndex();
        }
        else if (restore is not null)
        {
            FillIndex();
        }
        if (restore is not null)
        {
            // 戻ってきたときは、選んでいた用語と一覧の位置を元に戻す
            var row = restore.SelectedId is null ? -1
                : _indexList!.Items.Cast<object>().ToList().FindIndex(r => r is IndexItem item && item.Term.Id == restore.SelectedId);
            if (row >= 0) _indexList!.SelectedIndex = row;
            _indexList!.TopIndex = Math.Clamp(restore.TopIndex, 0, Math.Max(0, _indexList.Items.Count - 1));
        }
        UpdateIndexBack();
        Rebuild();
        UpdateState();
        TermShown?.Invoke(null);
        _indexList!.Focus(); // ↑↓ と Enter で選べるように
    }

    /// <summary>索引を閉じて捨てる。</summary>
    private void CloseIndex()
    {
        if (_indexPanel is null) return;
        var panel = _indexPanel;
        if (_indexBack is not null) _tips.SetToolTip(_indexBack, null);
        _indexPanel = null;
        _indexList = null;
        _indexTitle = null;
        _byChapter = _byCategory = null;
        _indexBackRow = null;
        _indexBack = null;
        Controls.Remove(panel);
        panel.Dispose();
    }

    /// <summary>索引の見出しの上の「＜ 〇〇に戻る」を、今の履歴に合わせる（戻る先がなければ行ごと隠す）。</summary>
    private void UpdateIndexBack()
    {
        if (_indexBackRow is null || _indexBack is null) return;
        _indexBackRow.Visible = _history.Count > 0;
        if (_history.Count == 0) return;
        SetBackLink(_indexBack, Width - Padding.Horizontal - _indexBackRow.Padding.Horizontal);
        _indexBackRow.Height = _indexBackRow.Padding.Vertical + _indexBack.Height;
    }

    private void SetIndexOrder(bool byCategory)
    {
        if (_indexByCategory == byCategory) return;
        _indexByCategory = byCategory;
        FillIndex();
    }

    /// <summary>索引の見出しと切り替えのボタンの大きさ（DPI と表示の大きさに合わせる）。</summary>
    private void LayoutIndex()
    {
        if (_indexPanel is null) return;
        var bar = _indexTitle!.Parent!;
        bar.Height = Si(46);
        bar.Padding = new Padding(Si(16), Si(6), Si(10), Si(8));
        _indexList!.Font = _fontBody;
        _indexList.ItemHeight = Si(34);
        // ドッキングは後から追加したものが先に配置される（右端から 種類ごと、章ごと、残りが見出し）
        foreach (var button in new[] { _byChapter!, _byCategory! })
        {
            button.Font = _fontSmall;
            button.Width = button.GetPreferredSize(Size.Empty).Width;
            button.Dock = DockStyle.Right;
        }
        _indexTitle.Font = _fontNav;
        _indexTitle.Dock = DockStyle.Fill;
        // 戻るの行は、解説の本文のいちばん上のリンクと同じ左の位置・上の余白にする
        _indexBackRow!.Padding = new Padding(Si(18), Si(12), Si(10), Si(2));
        _indexBack!.Font = _fontSmall;
        _indexBack.Location = new Point(_indexBackRow.Padding.Left, _indexBackRow.Padding.Top);
        UpdateIndexBack();
    }

    /// <summary>索引の行を作り直す（並べ方を変えたとき、進行度を変えたとき）。</summary>
    private void FillIndex()
    {
        if (_indexList is null) return;
        var compare = StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("ja-JP"), ignoreCase: true);
        var terms = _db.Terms.Where(IsVisibleInLists).ToList();
        var rows = new List<object>();
        if (_indexByCategory)
        {
            foreach (var group in terms.GroupBy(t => TermDb.CategoryLabel(t.Category))
                                       .OrderBy(g => CategoryLabelOrder.IndexOf(g.Key) is var i and >= 0 ? i : CategoryLabelOrder.Count))
            {
                rows.Add(new HeaderItem($"{group.Key}（{group.Count()}）"));
                rows.AddRange(group.OrderBy(SortKey, compare).Select(t =>
                    new IndexItem(t, $"{_db.Stages[t.FirstAppears].Chapter} {_db.Stages[t.FirstAppears].Arc}")));
            }
        }
        else
        {
            foreach (var group in terms.GroupBy(t => t.FirstAppears).OrderBy(g => g.Key))
            {
                var future = group.Key > _progress ? "・進行度より先" : "";
                rows.Add(new HeaderItem($"{_db.Stages[group.Key].Label}（{group.Count()}{future}）"));
                rows.AddRange(group.OrderBy(SortKey, compare).Select(t => new IndexItem(t, TermDb.CategoryLabel(t.Category))));
            }
        }
        _indexList.BeginUpdate();
        _indexList.Items.Clear();
        if (rows.Count == 0) _indexList.Items.Add(new InfoItem("進行度までの用語はまだありません"));
        _indexList.Items.AddRange(rows.ToArray());
        _indexList.SelectedIndex = FirstSelectable(_indexList, 0, +1);
        _indexList.TopIndex = 0;
        _indexList.EndUpdate();
        _indexTitle!.Text = $"用語の索引（{terms.Count}）";
        _byChapter!.Checked = !_indexByCategory;
        _byCategory!.Checked = _indexByCategory;
    }

    /// <summary>索引の名前の並びに使う形（運命の名前のかぎ括弧は除いて並べる）。</summary>
    private static string SortKey(DbTerm term) => term.Name.Trim('「', '」');

    /// <summary>種類の並び（用語DBで決めている種類の順）。</summary>
    private static readonly List<string> CategoryOrder =
        ["character", "species", "faction", "place", "concept", "item", "event", "title", "other"];

    private static readonly List<string> CategoryLabelOrder = CategoryOrder.Select(TermDb.CategoryLabel).ToList();

    private void OpenIndexItem(int index)
    {
        if (_indexList is { } list && index < list.Items.Count && list.Items[index] is IndexItem item) ShowTerm(item.Term);
    }

    private void OnDrawIndex(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _indexList is null) return;
        var row = _indexList.Items[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0 && row is IndexItem;
        using (var back = new SolidBrush(selected ? Theme.Hover : Theme.Back))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        switch (row)
        {
            case HeaderItem header:
            {
                var rect = new Rectangle(e.Bounds.X + Si(12), e.Bounds.Y + Si(4), e.Bounds.Width - Si(20), e.Bounds.Height - Si(4));
                TextRenderer.DrawText(e.Graphics, header.Text, _fontSmall, rect, Theme.Gold, flags);
                Theme.DrawDots(e.Graphics, e.Bounds.X + Si(12), e.Bounds.Right - Si(8), e.Bounds.Bottom - 1, S(1));
                break;
            }
            case IndexItem item:
            {
                if (selected)
                {
                    using var bar = new SolidBrush(Theme.Gold);
                    e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y, Math.Max(2, Si(2)), e.Bounds.Height);
                }
                var x = e.Bounds.X + Si(24);
                var nameRect = new Rectangle(x, e.Bounds.Y, e.Bounds.Width - Si(32), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, item.Term.Name, _fontBody, nameRect, selected ? Theme.TextBright : Theme.Text, flags);
                var nameWidth = TextRenderer.MeasureText(e.Graphics, item.Term.Name, _fontBody, Size.Empty, flags & ~TextFormatFlags.EndEllipsis).Width; // 「…」の指定があると幅を正しく測れない
                var detailRect = new Rectangle(x + nameWidth + Si(10), e.Bounds.Y, Math.Max(0, nameRect.Right - x - nameWidth - Si(10)), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, item.Detail, _fontSmall, detailRect, Theme.SubText, flags);
                break;
            }
            case InfoItem info:
                TextRenderer.DrawText(e.Graphics, info.Text, _fontSmall,
                    new Rectangle(e.Bounds.X + Si(16), e.Bounds.Y, e.Bounds.Width - Si(24), e.Bounds.Height), Theme.SubText, flags);
                break;
        }
    }

    /// <summary>
    /// 追加の申請を始める。送る前に、用語DBの名前・別名と照らす（進行度より先の用語も含む）。
    /// もうある語ならその解説を開く（進行度より先の用語は、いつものネタバレの確認つき）。
    /// 進行度より先の段階で出る別名（本名など）に当たったときは、どの用語かを出さずに、登録済みとだけ伝える。
    /// </summary>
    private void RequestAdd(string name)
    {
        var key = ExactKey(name);
        DbTerm? visible = null;
        var hidden = false;
        foreach (var term in _db.Terms)
        {
            var limit = Math.Max(_progress, term.FirstAppears);
            foreach (var surface in term.Surfaces)
            {
                if (ExactKey(surface.Text) != key) continue;
                if (surface.From <= limit) visible ??= term;
                else hidden = true;
            }
        }

        if (visible is not null)
        {
            ShowTerm(visible, visible.FirstAppears <= _progress
                ? $"「{name}」はもうあります。直しの申請は、下の「この解説の直しを申請」から。"
                : $"「{name}」はもうあります（進行度より先の用語です）。");
            return;
        }
        if (hidden)
        {
            _hiddenName = name;
            UpdateSearch();
            return;
        }
        RequestRequested?.Invoke(new RequestStart(RequestKind.Add, name, null, -1));
    }

    private void OnDrawResult(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        var row = _results.Items[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0 && row is not (InfoItem or HeaderItem);
        if (row is not SearchItem item)
        {
            DrawOtherRow(e, row, selected);
            return;
        }
        using (var back = new SolidBrush(selected ? Theme.Hover : Theme.Back))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }
        if (selected)
        {
            using var bar = new SolidBrush(Theme.Gold);
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y, Math.Max(2, Si(2)), e.Bounds.Height);
        }

        var x = e.Bounds.X + Si(16);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var nameRect = new Rectangle(x, e.Bounds.Y, e.Bounds.Width - Si(24), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, item.Term.Name, _fontBody, nameRect, selected ? Theme.TextBright : Theme.Text, flags);

        var nameWidth = TextRenderer.MeasureText(e.Graphics, item.Term.Name, _fontBody, Size.Empty, flags).Width;
        var detail = (item.Alias is null ? "" : $"（{item.Alias}）") + "  " + TermDb.CategoryLabel(item.Term.Category);
        var detailRect = new Rectangle(x + nameWidth + Si(6), e.Bounds.Y, Math.Max(0, nameRect.Right - x - nameWidth - Si(6)), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, detail, _fontSmall, detailRect, Theme.SubText, flags | TextFormatFlags.EndEllipsis);
    }

    /// <summary>お知らせの行と、追加の申請の行を描く。</summary>
    private void DrawOtherRow(DrawItemEventArgs e, object row, bool selected)
    {
        using (var back = new SolidBrush(selected ? Theme.Hover : Theme.Back))
        {
            e.Graphics.FillRectangle(back, e.Bounds);
        }
        if (selected)
        {
            using var bar = new SolidBrush(Theme.Gold);
            e.Graphics.FillRectangle(bar, e.Bounds.X, e.Bounds.Y, Math.Max(2, Si(2)), e.Bounds.Height);
        }
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        var rect = new Rectangle(e.Bounds.X + Si(16), e.Bounds.Y, e.Bounds.Width - Si(24), e.Bounds.Height);
        if (row is AddRequestItem add)
        {
            // 「＋ 「〇〇」の追加を申請」。名前が長ければ名前を「…」で切る
            TextRenderer.DrawText(e.Graphics, $"＋　「{add.Name}」の追加を申請", _fontBody, rect, selected ? Theme.TextBright : Theme.Link, flags);
        }
        else if (row is IndexEntryItem)
        {
            TextRenderer.DrawText(e.Graphics, "≡　用語の索引から探す", _fontBody, rect, selected ? Theme.TextBright : Theme.Link, flags);
        }
        else if (row is HeaderItem header)
        {
            TextRenderer.DrawText(e.Graphics, header.Text, _fontSmall, rect, Theme.Gold, flags);
        }
        else if (row is InfoItem info)
        {
            TextRenderer.DrawText(e.Graphics, info.Text, _fontSmall, rect, Theme.SubText, flags);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var f in new[] { _fontSearch, _fontName, _fontBody, _fontSmall, _fontNav, _iconFont }) f?.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
