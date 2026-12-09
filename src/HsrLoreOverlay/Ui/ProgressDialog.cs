using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;

namespace HsrLoreOverlay.Ui;

/// <summary>進行度（クリア済みの最新の開拓クエスト）を選ぶダイアログ。章ごとに見出しを付けた一覧から選ぶ。</summary>
internal sealed class ProgressDialog : ThemedDialog
{
    private readonly Label _description;
    private readonly StageList _stages;
    private readonly Label? _hint;
    private readonly ThemedButton _ok;
    private readonly ThemedButton _cancel;

    public int SelectedStageIndex => _stages.SelectedStageIndex;

    /// <param name="showHint">あとから変更できる場所の案内を出す（設定画面から開くときは不要）。</param>
    public ProgressDialog(TermDb db, int current, bool showHint = true) : base("進行度の設定")
    {
        _description = CreateLabel(Theme.SubText, ContentAlignment.TopCenter);
        _description.Text = "クリア済みの開拓クエストのうち、いちばん新しいものを選んでください。\n" +
                            "解説はこの段階までの内容で開きます。これより先は、ネタバレの確認を挟んで表示します。";
        Controls.Add(_description);

        _stages = new StageList(db.Stages, current >= 0 && current < db.Stages.Count ? current : 0);
        _stages.ItemActivated += (_, _) => _ok!.PerformClick();
        Controls.Add(_stages);

        if (showHint)
        {
            _hint = CreateLabel(Theme.SubText, ContentAlignment.TopCenter);
            _hint.Text = "あとから ≡ や通知領域のメニューの「設定…」で変更できます。";
            Controls.Add(_hint);
        }

        _cancel = new ThemedButton { Text = "キャンセル", DialogResult = DialogResult.Cancel };
        _ok = new ThemedButton { Text = "決定", DialogResult = DialogResult.OK, Kind = ButtonKind.Primary };
        Controls.Add(_cancel);
        Controls.Add(_ok);
        AcceptButton = _ok;
        CancelButton = _cancel;
        ActiveControl = _stages;
    }

    protected override void LayoutContent()
    {
        var area = Screen.FromControl(this).WorkingArea;
        _stages.ApplyDpi(S(1), BodyFont, SmallFont);

        // 一覧の幅は、いちばん長い段階の名前を実際に測って決める。画面の幅の9割まで
        var limit = (int)(area.Width * 0.9) - PadX * 2;
        var width = Math.Min(Math.Max(_stages.PreferredWidth, Si(460)), limit);

        var y = ContentTop;
        PlaceLabel(_description, SmallFont, PadX, y, width, center: true);
        y = _description.Bottom + Si(14);

        Separators.Add(y);
        y += Si(4);
        var listHeight = Math.Min(_stages.TotalHeight, Math.Max(Si(240), (int)(area.Height * 0.5)));
        _stages.Bounds = new Rectangle(PadX, y, width, listHeight);
        y = _stages.Bottom + Si(4);
        Separators.Add(y);
        y += Si(12);

        if (_hint is not null)
        {
            PlaceLabel(_hint, SmallFont, PadX, y, width, center: true);
            y = _hint.Bottom + Si(16);
        }
        else
        {
            y += Si(6);
        }

        var cancel = ButtonSize(_cancel, Si(120));
        var ok = ButtonSize(_ok, Si(120));
        var gap = Si(12);
        var clientWidth = width + PadX * 2;
        var x = (clientWidth - cancel.Width - ok.Width - gap) / 2;
        _cancel.Bounds = new Rectangle(new Point(x, y), cancel);
        _ok.Bounds = new Rectangle(new Point(x + cancel.Width + gap, y), ok);
        ClientSize = new Size(clientWidth, y + ok.Height + Si(22));
        _stages.EnsureSelectedVisible();
    }

    /// <summary>
    /// 段階の一覧。章（と舞台）が変わるところに見出しを入れる。
    /// 選んでいる段階は左端に金の線、それより先の段階は薄く表示する。
    /// </summary>
    private sealed class StageList : ScrollableControl
    {
        private sealed record Row(bool IsHeader, string Text, string Version, int StageIndex);

        private readonly List<Row> _rows = [];
        private int[] _tops = [];
        private int _rowHeight, _headerHeight;
        private float _scale = 1f;
        private Font? _font, _headerFont;
        private int _hover = -1;

        public event EventHandler? ItemActivated;

        public int SelectedStageIndex { get; private set; }

        public int TotalHeight { get; private set; }

        /// <summary>いちばん長い行が収まる幅（スクロールバー込み）。</summary>
        public int PreferredWidth { get; private set; }

        public StageList(IReadOnlyList<DbStage> stages, int selected)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Back;
            AutoScroll = true;
            TabStop = true;
            SelectedStageIndex = selected;

            string? group = null;
            for (var i = 0; i < stages.Count; i++)
            {
                var s = stages[i];
                var g = $"{s.Chapter}　{s.Arc}";
                if (g != group) _rows.Add(new Row(true, g, "", -1));
                group = g;
                _rows.Add(new Row(false, s.Title, $"Ver.{s.Version}", i));
            }
        }

        public void ApplyDpi(float scale, Font font, Font headerFont)
        {
            _scale = scale;
            _font = font;
            _headerFont = headerFont;
            _rowHeight = (int)Math.Round(34 * scale);
            _headerHeight = (int)Math.Round(36 * scale);
            _tops = new int[_rows.Count];
            var y = 0;
            for (var i = 0; i < _rows.Count; i++)
            {
                _tops[i] = y;
                y += _rows[i].IsHeader ? _headerHeight : _rowHeight;
            }
            TotalHeight = y + (int)Math.Round(6 * scale);
            AutoScrollMinSize = new Size(0, TotalHeight);

            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            var longest = _rows.Where(r => !r.IsHeader).Select(r => TextRenderer.MeasureText(r.Text, font, Size.Empty, flags).Width).DefaultIfEmpty(0).Max();
            var longestHeader = _rows.Where(r => r.IsHeader).Select(r => TextRenderer.MeasureText(r.Text, headerFont, Size.Empty, flags).Width).DefaultIfEmpty(0).Max();
            PreferredWidth = Math.Max(longest + (int)(110 * scale), longestHeader + (int)(50 * scale))
                             + SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);
            Invalidate();
        }

        private int Pad => (int)Math.Round(16 * _scale);

        private int RowAt(Point p)
        {
            var y = p.Y - AutoScrollPosition.Y;
            for (var i = 0; i < _rows.Count; i++)
            {
                var h = _rows[i].IsHeader ? _headerHeight : _rowHeight;
                if (y >= _tops[i] && y < _tops[i] + h) return i;
            }
            return -1;
        }

        private int RowOfStage(int stageIndex) => _rows.FindIndex(r => r.StageIndex == stageIndex);

        public void EnsureSelectedVisible()
        {
            var row = RowOfStage(SelectedStageIndex);
            if (row < 0 || _tops.Length == 0) return;
            var top = _tops[row];
            var bottom = top + _rowHeight;
            if (row > 0 && _rows[row - 1].IsHeader) top = _tops[row - 1]; // 見出しも一緒に見えるように
            var view = -AutoScrollPosition.Y;
            if (top >= view && bottom <= view + ClientSize.Height) return;
            // 見えていなければ、選んでいる行が真ん中あたりに来るようにする
            AutoScrollPosition = new Point(0, Math.Max(0, _tops[row] - (ClientSize.Height - _rowHeight) / 2));
        }

        private void Select(int stageIndex)
        {
            var count = _rows.Count(r => !r.IsHeader);
            stageIndex = Math.Clamp(stageIndex, 0, count - 1);
            if (stageIndex == SelectedStageIndex) return;
            SelectedStageIndex = stageIndex;
            EnsureSelectedVisible();
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.SetWindowTheme(Handle, "DarkMode_Explorer", null);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            if (_font is null || _headerFont is null) return;
            var offset = AutoScrollPosition.Y;
            var width = ClientSize.Width;
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                var h = row.IsHeader ? _headerHeight : _rowHeight;
                var rect = new Rectangle(0, _tops[i] + offset, width, h);
                if (rect.Bottom < e.ClipRectangle.Top || rect.Top > e.ClipRectangle.Bottom) continue;

                if (row.IsHeader)
                {
                    var textRect = new Rectangle(Pad + (int)(16 * _scale), rect.Y + (int)(6 * _scale), width - Pad * 2, h - (int)(6 * _scale));
                    Theme.DrawStar(g, new PointF(Pad + 5 * _scale, textRect.Y + textRect.Height / 2f), 5 * _scale, Theme.Gold);
                    TextRenderer.DrawText(g, row.Text, _headerFont, textRect, Theme.Gold, flags);
                    continue;
                }

                var selected = row.StageIndex == SelectedStageIndex;
                var future = row.StageIndex > SelectedStageIndex;
                if (selected || i == _hover)
                {
                    using var back = new SolidBrush(selected ? Theme.Hover : Theme.Back2);
                    g.FillRectangle(back, rect);
                }
                if (selected)
                {
                    using var bar = new SolidBrush(Theme.Gold);
                    g.FillRectangle(bar, 0, rect.Y, Math.Max(2, (int)Math.Round(2 * _scale)), rect.Height);
                    if (Focused && ShowFocusCues)
                    {
                        using var pen = new Pen(Theme.Border);
                        g.DrawRectangle(pen, 0, rect.Y, width - 1, rect.Height - 1);
                    }
                }
                var color = selected ? Theme.TextBright : future ? Theme.Future : Theme.Text;
                var versionWidth = (int)(70 * _scale);
                TextRenderer.DrawText(g, row.Text, _font, new Rectangle(Pad + (int)(16 * _scale), rect.Y, width - Pad * 2 - (int)(16 * _scale) - versionWidth, h), color, flags);
                TextRenderer.DrawText(g, row.Version, _headerFont, new Rectangle(width - Pad - versionWidth, rect.Y, versionWidth, h),
                                      future ? Theme.Future : Theme.SubText, flags | TextFormatFlags.Right);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var row = RowAt(e.Location);
            if (row >= 0 && _rows[row].IsHeader) row = -1;
            if (row == _hover) return;
            _hover = row;
            Cursor = row >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hover = -1;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            var row = RowAt(e.Location);
            if (row >= 0 && !_rows[row].IsHeader) Select(_rows[row].StageIndex);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            var row = RowAt(e.Location);
            if (row >= 0 && !_rows[row].IsHeader) ItemActivated?.Invoke(this, EventArgs.Empty);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            var page = Math.Max(1, ClientSize.Height / Math.Max(1, _rowHeight) - 1);
            switch (e.KeyCode)
            {
                case Keys.Up: Select(SelectedStageIndex - 1); break;
                case Keys.Down: Select(SelectedStageIndex + 1); break;
                case Keys.PageUp: Select(SelectedStageIndex - page); break;
                case Keys.PageDown: Select(SelectedStageIndex + page); break;
                case Keys.Home: Select(0); break;
                case Keys.End: Select(int.MaxValue); break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }
}
