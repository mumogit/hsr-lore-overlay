using System.ComponentModel;
using System.Diagnostics;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Request;

namespace HsrLoreOverlay.Ui;

/// <summary>
/// 用語の申請の画面。用語の追加（A）、解説の直し（B）、段階の直し（C）、気になる点の報告（D）。
/// 「申請」を押すと、中身を入れた申請ページ（Google フォーム。送り先は RequestForms.Destination）を既定のブラウザで開く。
/// アプリはどこにも送らない。送信と、CC BY-SA 4.0 への同意は、利用者がそのページで行う。
/// ネタバレ対策: 本文は進行度までの段階のものだけを出し、選べる段階も進行度まで。
/// 申請するときだけ作り、閉じたら捨てる（待機中には何も残さない）。
/// </summary>
internal sealed class RequestDialog : ThemedDialog
{
    private readonly TermDb _db;
    private readonly int _progress;
    private readonly DbTerm? _term;
    private readonly string _name;
    /// <summary>解説パネルで表示していた段階（用語の Stages の番号。なければ -1）。</summary>
    private readonly int _shownStage;
    private RequestKind _kind;
    private readonly DbUpdateMode _dbUpdate;

    /// <summary>直したあとの本文を利用者が書き換えたか（書き換えていなければ、段階を変えたときに今の本文を入れ直す）。</summary>
    private bool _newTextEdited;
    private bool _settingNewText;

    // 見出しの下
    private readonly Label _nameLabel, _nameValue, _progressLabel, _progressValue;
    private readonly ThemedButton? _reportTab, _editTab, _stageTab;

    /// <summary>解説パネルで見ていた段階（用語DBの段階の番号。進行度より先のこともある）。</summary>
    private readonly int _seenStage;

    // A. 追加
    private readonly Label _kindLabel, _aliasesLabel, _aliasesHint, _firstStageLabel, _descriptionLabel, _descriptionCount;
    private readonly ThemedComboBox _kindBox, _firstStage;
    private readonly TextField _aliases, _description;

    // B. 解説
    private readonly Label _stageLabel, _currentLabel, _currentHint, _newLabel, _newCount, _reasonLabel, _reasonHint;
    private readonly ThemedComboBox _stage;
    private readonly TextField _current, _newText, _reason;

    // C. 段階
    private readonly Label _targetLabel, _whichLabel, _whichHint, _currentStageLabel, _correctStageLabel, _whereLabel;
    private readonly ThemedButton[] _targets;
    private readonly TextField _which, _where;
    private readonly ThemedComboBox _currentStage, _correctStage;

    // D. 報告
    private readonly Label _seenLabel, _seenValue, _concernLabel, _detailLabel, _detailCount;
    private readonly ThemedButton[] _concerns;
    private readonly TextField _detail;

    // どの形にもある
    private readonly Label _noteLabel, _noteHint, _guide, _status;
    private readonly TextField _note;
    private readonly ThemedButton _cancel, _submit;

    private readonly List<Control> _addControls = [], _editControls = [], _stageControls = [], _reportControls = [];
    private Font? _fieldFont;

    /// <param name="progress">進行度（段階の番号）。0 以上。</param>
    /// <param name="dbUpdate">用語DBの自動更新の状態。自動更新していなければ「申請」を押せない。</param>
    public RequestDialog(TermDb db, int progress, RequestStart start, DbUpdateMode dbUpdate)
        : base(start.Kind switch
        {
            RequestKind.Add => "用語の追加を申請",
            RequestKind.Report => "解説について報告",
            _ => "解説の直しを申請",
        })
    {
        _db = db;
        _progress = Math.Clamp(progress, 0, db.Stages.Count - 1);
        _term = start.Term;
        _name = start.Name.Trim();
        _shownStage = start.ShownStage;
        _kind = start.Kind;
        _dbUpdate = dbUpdate;

        _nameLabel = AddLabel("用語の名前", Theme.SubText);
        _nameValue = AddLabel(_name, Theme.Gold);
        _progressLabel = AddLabel("進行度", Theme.SubText);
        _progressValue = AddLabel($"{_db.Stages[_progress].Label}まで", Theme.Text);

        if (_term is not null)
        {
            _reportTab = Tab("気になる点", RequestKind.Report);
            _editTab = Tab("解説の直し", RequestKind.Edit);
            _stageTab = Tab("段階の直し", RequestKind.Stage);
        }

        // ---------------------------------------------------------------- A. 追加
        _kindLabel = AddLabel("種類", Theme.Text, _addControls);
        _kindBox = AddCombo(_addControls);
        foreach (var k in TermRequest.Kinds) _kindBox.Items.Add(new Choice(k, k));
        _kindBox.SelectValue("分からない");

        _aliasesLabel = AddLabel("別名", Theme.Text, _addControls);
        _aliasesHint = AddLabel("1行に1つ", Theme.SubText, _addControls);
        _aliases = AddField(multiline: true, _addControls);

        _firstStageLabel = AddLabel("初めて出る段階", Theme.Text, _addControls);
        _firstStage = AddCombo(_addControls);
        _firstStage.Items.Add(new Choice("分からない", -1));
        AddStageChoices(_firstStage, 0);
        _firstStage.SelectValue(_progress);

        _descriptionLabel = AddLabel("説明", Theme.Text, _addControls);
        _descriptionCount = AddLabel("", Theme.SubText, _addControls);
        _description = AddField(multiline: true, _addControls);
        _description.TextChanged += (_, _) => UpdateState();

        // ---------------------------------------------------------------- B. 解説
        var firstVisible = Math.Min(_term?.FirstAppears ?? 0, _progress);
        _stageLabel = AddLabel("直す段階", Theme.Text, _editControls);
        _stage = AddCombo(_editControls);
        AddStageChoices(_stage, firstVisible, markText: true);
        _stage.SelectedIndexChanged += (_, _) => OnStageChanged();

        _currentLabel = AddLabel("今の本文", Theme.Text, _editControls);
        _currentHint = AddLabel("", Theme.SubText, _editControls);
        _current = AddField(multiline: true, _editControls);
        _current.ReadOnly = true;

        _newLabel = AddLabel("直したあとの本文", Theme.Text, _editControls);
        _newCount = AddLabel("", Theme.SubText, _editControls);
        _newText = AddField(multiline: true, _editControls);
        _newText.TextChanged += (_, _) =>
        {
            if (!_settingNewText) _newTextEdited = true;
            UpdateState();
        };

        _reasonLabel = AddLabel("直す理由", Theme.Text, _editControls);
        _reasonHint = AddLabel("名前・別名・本名の誤りも、ここに", Theme.SubText, _editControls);
        _reason = AddField(multiline: true, _editControls);

        // ---------------------------------------------------------------- C. 段階
        _targetLabel = AddLabel("直すもの", Theme.Text, _stageControls);
        _targets = TermRequest.Targets.Select(t =>
        {
            var button = new ThemedButton { Text = t, Tag = t };
            button.Click += (_, _) => SelectTarget(t);
            Controls.Add(button);
            _stageControls.Add(button);
            return button;
        }).ToArray();

        _whichLabel = AddLabel("どれを", Theme.Text, _stageControls);
        _whichHint = AddLabel("", Theme.SubText, _stageControls);
        _which = AddField(multiline: false, _stageControls);
        _which.MaxLength = 100;
        _which.TextChanged += (_, _) => OnWhichChanged();

        _currentStageLabel = AddLabel("今の段階", Theme.Text, _stageControls);
        _currentStage = AddCombo(_stageControls);
        _currentStage.Items.Add(new Choice("（指定しない）", -1));
        AddStageChoices(_currentStage, firstVisible);

        _correctStageLabel = AddLabel("正しい段階", Theme.Text, _stageControls);
        _correctStage = AddCombo(_stageControls);
        _correctStage.Items.Add(new Choice("（選んでください）", -1));
        AddStageChoices(_correctStage, 0);
        _correctStage.SelectedIndex = 0;
        _correctStage.SelectedIndexChanged += (_, _) => UpdateState();

        _whereLabel = AddLabel("どこで出たか", Theme.Text, _stageControls);
        _where = AddField(multiline: false, _stageControls);
        _where.Cue = "節の名前など";
        _where.MaxLength = 100;

        // ---------------------------------------------------------------- D. 報告
        _seenStage = SeenStage();
        _seenLabel = AddLabel("見ていた段階", Theme.Text, _reportControls);
        _seenValue = AddLabel(TermRequest.StageChoice(_db.Stages, _seenStage), Theme.Text, _reportControls);

        _concernLabel = AddLabel("気になった点", Theme.Text, _reportControls);
        _concerns = TermRequest.Concerns.Select(c =>
        {
            var button = new ThemedButton { Text = c, Tag = c };
            button.Click += (_, _) => SelectConcern(c);
            Controls.Add(button);
            _reportControls.Add(button);
            return button;
        }).ToArray();

        _detailLabel = AddLabel("くわしく", Theme.Text, _reportControls);
        _detailCount = AddLabel("", Theme.SubText, _reportControls);
        _detail = AddField(multiline: true, _reportControls);
        _detail.TextChanged += (_, _) => UpdateState();

        // ---------------------------------------------------------------- どの形にもある
        _noteLabel = AddLabel("メモ・出典", Theme.Text);
        _noteHint = AddLabel("どこで見たか、ほかに伝えたいこと", Theme.SubText);
        _note = AddField(multiline: true, null);

        _guide = AddLabel(GuideText(), Theme.SubText);

        _status = AddLabel("", Theme.SubText);
        _cancel = new ThemedButton { Text = "キャンセル", DialogResult = DialogResult.Cancel };
        _submit = new ThemedButton { Text = "申請", Kind = ButtonKind.Primary };
        _submit.Click += (_, _) => Submit();
        Controls.Add(_cancel);
        Controls.Add(_submit);
        CancelButton = _cancel;

        // URL の長さに関わる欄は、変わるたびに申請できるかを見直す
        foreach (var f in new[] { _aliases, _reason, _note, _which, _where }) f.TextChanged += (_, _) => UpdateState();

        // 初めの値
        _stage.SelectValue(DefaultStage());
        OnStageChanged();
        SelectTarget(TermRequest.Targets[0]);
        SetKind(_kind);
        ActiveControl = _kind switch
        {
            RequestKind.Add => _description.Box,
            RequestKind.Edit => _newText.Box,
            RequestKind.Report => _detail.Box,
            _ => NeedsWhich ? _which.Box : _correctStage,
        };
    }

    // ---------------------------------------------------------------- 部品

    private Label AddLabel(string text, Color color, List<Control>? group = null)
    {
        var label = CreateLabel(color);
        label.Text = text;
        Controls.Add(label);
        group?.Add(label);
        return label;
    }

    private TextField AddField(bool multiline, List<Control>? group)
    {
        var field = new TextField(multiline);
        Controls.Add(field);
        group?.Add(field);
        return field;
    }

    private ThemedComboBox AddCombo(List<Control> group)
    {
        var combo = new ThemedComboBox();
        Controls.Add(combo);
        group.Add(combo);
        return combo;
    }

    private ThemedButton Tab(string text, RequestKind kind)
    {
        var button = new ThemedButton { Text = text };
        button.Click += (_, _) => SetKind(kind);
        Controls.Add(button);
        return button;
    }

    /// <summary>段階の選択肢を、from から進行度まで足す（進行度より先は出さない）。markText なら解説のある段階に印を付ける。</summary>
    private void AddStageChoices(ThemedComboBox combo, int from, bool markText = false)
    {
        for (var i = Math.Max(0, from); i <= _progress; i++)
        {
            // フォームの選択肢と同じ文にする（ブラウザで開いたページと見比べられるように）
            var text = TermRequest.StageChoice(_db.Stages, i);
            if (markText && TermStageAt(i) is not null) text += "　・ 解説あり";
            combo.Items.Add(new Choice(text, i));
        }
    }

    /// <summary>直す用語の、段階 stageIndex から始まる解説（なければ null）。</summary>
    private DbTermStage? TermStageAt(int stageIndex) => _term?.Stages.FirstOrDefault(s => s.From == stageIndex);

    /// <summary>
    /// 初めに選んでおく「直す段階」。解説パネルで表示していた段階（進行度より先なら、進行度までの最新の段階）。
    /// </summary>
    private int DefaultStage()
    {
        if (_term is null) return _progress;
        var visible = _term.Stages.Where(s => s.From <= _progress).ToList();
        if (visible.Count == 0) return Math.Min(_term.FirstAppears, _progress);
        if (_shownStage >= 0 && _shownStage < _term.Stages.Count && _term.Stages[_shownStage].From <= _progress)
        {
            return _term.Stages[_shownStage].From;
        }
        return visible[^1].From;
    }

    /// <summary>
    /// 報告の「見ていた段階」（用語DBの段階の番号）。解説パネルで表示していた段階で、進行度より先でもそのまま入れる
    /// （ネタバレの報告では、どこを見ていたかが要るため）。解説がなければ初登場の段階。
    /// </summary>
    private int SeenStage()
    {
        if (_term is null) return _progress;
        if (_shownStage >= 0 && _shownStage < _term.Stages.Count) return _term.Stages[_shownStage].From;
        return Math.Clamp(_term.FirstAppears, 0, _db.Stages.Count - 1);
    }

    // ---------------------------------------------------------------- 切り替え

    private void SetKind(RequestKind kind)
    {
        if (_term is null) kind = RequestKind.Add;
        else if (kind == RequestKind.Add) kind = RequestKind.Edit;
        _kind = kind;
        foreach (var c in _addControls) c.Visible = kind == RequestKind.Add;
        foreach (var c in _editControls) c.Visible = kind == RequestKind.Edit;
        foreach (var c in _stageControls) c.Visible = kind == RequestKind.Stage;
        foreach (var c in _reportControls) c.Visible = kind == RequestKind.Report;
        UpdateWhichVisible();
        if (_reportTab is not null) _reportTab.Checked = kind == RequestKind.Report;
        if (_editTab is not null) _editTab.Checked = kind == RequestKind.Edit;
        if (_stageTab is not null) _stageTab.Checked = kind == RequestKind.Stage;
        UpdateState();
        if (IsHandleCreated) Relayout();
    }

    /// <summary>「申請」の上に出す案内（送り先は利用者が選ばない。RequestForms.Destination で決まる）。</summary>
    private static string GuideText() =>
        (RequestForms.Destination == RequestDestination.Google
            ? "「申請」を押すと、中身を入れた申請ページ（Google フォーム）がブラウザで開きます。アカウントなしで送れます。"
            : "「申請」を押すと、中身を入れた申請ページ（GitHub）がブラウザで開きます。GitHub のアカウントが要り、申請にアカウント名が載ります。")
        + "送信と、内容が CC BY-SA 4.0 で公開されることへの同意は、そのページで行います。"
        + "\n申請は公開されます（ネタバレを含むことがあります）。画像・名前・メールアドレスは送りません。";

    private void OnStageChanged()
    {
        if (_stage.SelectedValue2 is not int index) return;
        var text = TermStageAt(index)?.Text ?? "";
        _current.Text = text;
        _currentHint.Text = text.Length == 0 ? "この段階の解説はまだありません（新しく足す申請になります）" : "";
        if (!_newTextEdited)
        {
            _settingNewText = true;
            _newText.Text = text;
            _newText.Box.Select(text.Length, 0); // 全体を選んだ状態にしない（すぐ書き足せるように）
            _settingNewText = false;
        }
        UpdateState();
        if (IsHandleCreated) Relayout();
    }

    private void SelectTarget(string target)
    {
        foreach (var b in _targets) b.Checked = (string?)b.Tag == target;
        switch (Array.IndexOf(TermRequest.Targets, target))
        {
            case 0: // 解説の段階。「どれを」は隠す
                _which.Text = "";
                _currentStage.SelectValue(_stage.SelectedValue2 ?? -1);
                break;
            case 1: // 別名
                _whichHint.Text = "直す別名";
                _which.Text = "";
                _currentStage.SelectValue(-1);
                break;
            default: // 本名。明かされていない本名は出さない
                _whichHint.Text = "本名";
                var realName = _term?.RealName is { } r && r.From <= _progress ? r : null;
                _which.Text = realName?.Text ?? "";
                _currentStage.SelectValue(realName?.From ?? -1);
                break;
        }
        UpdateWhichVisible();
        UpdateState();
        if (IsHandleCreated) Relayout();
    }

    private void SelectConcern(string concern)
    {
        foreach (var b in _concerns) b.Checked = (string?)b.Tag == concern;
        UpdateState();
    }

    /// <summary>選んだ「気になった点」（選んでいなければ null）。</summary>
    private string? SelectedConcern => (string?)_concerns.FirstOrDefault(b => b.Checked)?.Tag;

    private string SelectedTarget => (string?)_targets.FirstOrDefault(b => b.Checked)?.Tag ?? TermRequest.Targets[0];

    /// <summary>「どれを」の欄が要るか（別名・本名のとき。解説の段階は、今の段階と正しい段階で足りる）。</summary>
    private bool NeedsWhich => SelectedTarget != TermRequest.Targets[0];

    private void UpdateWhichVisible()
    {
        var visible = _kind == RequestKind.Stage && NeedsWhich;
        _whichLabel.Visible = _whichHint.Visible = _which.Visible = visible;
    }

    /// <summary>別名を直すとき、入れた名前が進行度までに出る別名なら、今の段階を入れる。</summary>
    private void OnWhichChanged()
    {
        if (_term is null || SelectedTarget != TermRequest.Targets[1]) return;
        var key = TextKey(_which.Text);
        if (key.Length == 0) return;
        var limit = Math.Max(_progress, _term.FirstAppears);
        var surface = _term.Surfaces.FirstOrDefault(s => s.From <= limit && s.From <= _progress && TextKey(s.Text) == key);
        if (surface is not null) _currentStage.SelectValue(surface.From);
    }

    private static string TextKey(string s) => Ocr.TextNormalizer.ForMatching(s, loose: false).ToLowerInvariant();

    /// <summary>文字数の表示と、「申請」を押せるかを更新する。</summary>
    private void UpdateState()
    {
        _descriptionCount.Text = CountText(_description.Text) + "\n空でもかまいません";
        _descriptionCount.ForeColor = _description.Text.Trim().Length > TermRequest.MaxTextLength ? Theme.Warning : Theme.SubText;
        _newCount.Text = CountText(_newText.Text);
        _newCount.ForeColor = _newText.Text.Trim().Length > TermRequest.MaxTextLength ? Theme.Warning : Theme.SubText;
        _detailCount.Text = CountText(_detail.Text) + "\n空でもかまいません";
        _detailCount.ForeColor = _detail.Text.Trim().Length > TermRequest.MaxTextLength ? Theme.Warning : Theme.SubText;

        var problem = Problem();
        _status.Text = problem ?? "";
        // 字数を超えたときだけ注意の色にする（書く前から赤くしない）
        _status.ForeColor = problem is not null && (problem.Contains("字まで") || problem.Contains("長すぎ") || problem is NotReadyText or ReportNotReadyText or AutoUpdateOffText or RestartNeededText or DbOptionText)
            ? Theme.Warning
            : Theme.SubText;
        _submit.Enabled = problem is null;
    }

    private const string NotReadyText = "申請の受け付けは準備中です。";
    private const string ReportNotReadyText = "気になる点の報告の受け付けは準備中です。";
    private const string AutoUpdateOffText = "申請するには、設定の「用語DBを自動で更新する」をオンにして、アプリを起動し直してください。";
    private const string RestartNeededText = "自動更新をオンにしたあと、アプリを起動し直すと申請できます。";
    private const string DbOptionText = "--db で用語DBを指定しているときは申請できません。";

    private static string CountText(string text) => $"{text.Trim().Length} / {TermRequest.MaxTextLength} 字";

    /// <summary>申請できない理由（なければ null）。</summary>
    private string? Problem()
    {
        // 送り先の用意ができるまで（Google フォームの id と番号が空のあいだ）は送れない
        if (!RequestForms.Ready) return NotReadyText;
        if (_kind == RequestKind.Report && !RequestForms.ReportReady) return ReportNotReadyText;
        // 自動更新していない DB は古いことがあり、段階の題名がフォームの選択肢と合わない（段階の欄が空で開く）
        if (_dbUpdate == DbUpdateMode.Off) return AutoUpdateOffText;
        if (_dbUpdate == DbUpdateMode.RestartNeeded) return RestartNeededText;
        if (_dbUpdate == DbUpdateMode.DbOption) return DbOptionText;
        switch (_kind)
        {
            case RequestKind.Add:
                if (_description.Text.Trim().Length > TermRequest.MaxTextLength) return $"説明は{TermRequest.MaxTextLength}字までです。";
                break;
            case RequestKind.Edit:
                var after = _newText.Text.Trim();
                if (after.Length == 0) return "直したあとの本文を書いてください。";
                if (after.Length > TermRequest.MaxTextLength) return $"直したあとの本文は{TermRequest.MaxTextLength}字までです。";
                if (after == _current.Text.Trim()) return "本文が今のままです。直したあとの本文を書いてください。";
                break;
            case RequestKind.Stage:
                if (_correctStage.SelectedValue2 is not int correct || correct < 0) return "正しい段階を選んでください。";
                break;
            case RequestKind.Report:
                if (SelectedConcern is null) return "気になった点を選んでください。";
                if (_detail.Text.Trim().Length > TermRequest.MaxTextLength) return $"くわしくは{TermRequest.MaxTextLength}字までです。";
                break;
        }
        if (!BuildRequest().TryBuildUrl(RequestForms.Destination, out _, out _)) return "全体が長すぎます。メモ・理由・別名を短くしてください。";
        return null;
    }

    // ---------------------------------------------------------------- 並べる

    protected override void LayoutContent()
    {
        // 入力欄のフォントは、大きさが変わったときだけ、隠れている欄も含めて全部替えてから古いものを捨てる
        if (Theme.NeedsFont(_fieldFont, S(14)))
        {
            var old = _fieldFont;
            _fieldFont = Theme.Font(S(14));
            foreach (var c in Controls.OfType<Control>().Where(c => c is TextField or ThemedComboBox)) c.Font = _fieldFont;
            old?.Dispose();
        }

        var labelWidth = Si(150);
        var gap = Si(16);
        var fieldWidth = Si(430);
        var width = labelWidth + gap + fieldWidth;
        var x = PadX;
        var fx = x + labelWidth + gap;
        var y = ContentTop;
        var rowGap = Si(12);

        // 用語の名前と進行度
        void InfoRow(Label label, Label value, Font font)
        {
            PlaceLabel(label, SmallFont, x, y, labelWidth);
            PlaceLabel(value, font, fx, y, fieldWidth);
            var h = Math.Max(label.Height, value.Height);
            label.Top = y + (h - label.Height) / 2;
            value.Top = y + (h - value.Height) / 2;
            y += h + Si(6);
        }
        InfoRow(_nameLabel, _nameValue, BodyFont);
        InfoRow(_progressLabel, _progressValue, SmallFont);

        if (_reportTab is not null && _editTab is not null && _stageTab is not null)
        {
            y += Si(8);
            var tabWidth = (width - Si(4) * 2) / 3;
            foreach (var (tab, i) in new[] { (_reportTab, 0), (_editTab, 1), (_stageTab, 2) })
            {
                tab.Font = BodyFont;
                tab.Bounds = new Rectangle(x + i * (tabWidth + Si(4)), y, tabWidth, Si(34));
            }
            y += Si(34);
        }

        y += Si(14);
        Separators.Add(y);
        y += Si(14) + 1;

        // 左に見出し（と補足）、右に入力欄
        void Row(Label label, Label? hint, Control field, int fieldHeight)
        {
            PlaceLabel(label, SmallFont, x, y + Si(4), labelWidth);
            if (hint is not null) PlaceLabel(hint, SmallFont, x, label.Bottom + Si(2), labelWidth);
            field.Font = _fieldFont;
            field.Bounds = new Rectangle(fx, y, fieldWidth, fieldHeight);
            if (field is TextField tf) tf.Padding = new Padding(Si(8), Si(5), Si(4), Si(5));
            var bottom = Math.Max(field.Bottom, hint?.Bottom ?? label.Bottom);
            y = bottom + rowGap;
        }

        int Lines(TextField f, int lines)
        {
            f.Font = _fieldFont;
            f.Padding = new Padding(Si(8), Si(5), Si(4), Si(5));
            return f.HeightForLines(lines);
        }

        int SingleLine(TextField f)
        {
            f.Font = _fieldFont;
            f.Padding = new Padding(Si(8), Si(6), Si(8), Si(6));
            return f.SingleLineHeight;
        }

        int ComboHeight(ThemedComboBox c)
        {
            c.Font = _fieldFont;
            return c.Height;
        }

        switch (_kind)
        {
            case RequestKind.Add:
                Row(_kindLabel, null, _kindBox, ComboHeight(_kindBox));
                Row(_aliasesLabel, _aliasesHint, _aliases, Lines(_aliases, 2));
                Row(_firstStageLabel, null, _firstStage, ComboHeight(_firstStage));
                Row(_descriptionLabel, _descriptionCount, _description, Lines(_description, 5));
                break;
            case RequestKind.Edit:
                Row(_stageLabel, null, _stage, ComboHeight(_stage));
                Row(_currentLabel, _currentHint, _current, Lines(_current, 4));
                Row(_newLabel, _newCount, _newText, Lines(_newText, 5));
                Row(_reasonLabel, _reasonHint, _reason, Lines(_reason, 2));
                break;
            case RequestKind.Stage:
                PlaceLabel(_targetLabel, SmallFont, x, y + Si(6), labelWidth);
                var targetWidth = (fieldWidth - Si(4) * (_targets.Length - 1)) / _targets.Length;
                for (var i = 0; i < _targets.Length; i++)
                {
                    _targets[i].Font = SmallFont;
                    _targets[i].Bounds = new Rectangle(fx + i * (targetWidth + Si(4)), y, targetWidth, Si(32));
                }
                y += Si(32) + rowGap;
                if (NeedsWhich) Row(_whichLabel, _whichHint, _which, SingleLine(_which));
                Row(_currentStageLabel, null, _currentStage, ComboHeight(_currentStage));
                Row(_correctStageLabel, null, _correctStage, ComboHeight(_correctStage));
                Row(_whereLabel, null, _where, SingleLine(_where));
                break;
            case RequestKind.Report:
                // 見ていた段階はアプリが入れる（変えられない）
                PlaceLabel(_seenLabel, SmallFont, x, y, labelWidth);
                PlaceLabel(_seenValue, SmallFont, fx, y, fieldWidth);
                y = Math.Max(_seenLabel.Bottom, _seenValue.Bottom) + rowGap;
                PlaceLabel(_concernLabel, SmallFont, x, y + Si(6), labelWidth);
                // 文の幅に合わせて1行に入るだけ並べ、入らなければ次の行へ送る。行ごとに欄の幅いっぱいに広げる（選択肢は6つで、ふつうは3つずつ2行）
                var concernGap = Si(4);
                var concernWidths = _concerns.Select(b =>
                {
                    b.Font = SmallFont;
                    return Math.Min(fieldWidth, TextRenderer.MeasureText(b.Text, SmallFont).Width + Si(24));
                }).ToArray();
                for (var start = 0; start < _concerns.Length;)
                {
                    var end = start;
                    var used = concernWidths[start];
                    while (end + 1 < _concerns.Length && used + concernGap + concernWidths[end + 1] <= fieldWidth)
                    {
                        end++;
                        used += concernGap + concernWidths[end];
                    }
                    var extra = (fieldWidth - used) / (end - start + 1);
                    var bx = fx;
                    for (var i = start; i <= end; i++)
                    {
                        var w = i == end ? fx + fieldWidth - bx : concernWidths[i] + extra; // 最後のボタンで右端をそろえる
                        _concerns[i].Bounds = new Rectangle(bx, y, w, Si(32));
                        bx += w + concernGap;
                    }
                    y += Si(32) + concernGap;
                    start = end + 1;
                }
                y += rowGap - concernGap;
                Row(_detailLabel, _detailCount, _detail, Lines(_detail, 4));
                break;
        }
        Row(_noteLabel, _noteHint, _note, Lines(_note, 2));

        y += Si(2);
        Separators.Add(y);
        y += Si(14) + 1;

        // 案内（送り先と同意）
        PlaceLabel(_guide, SmallFont, x, y, width);
        y = _guide.Bottom + Si(18);

        // 下の段
        var cancel = ButtonSize(_cancel, Si(120));
        var submit = ButtonSize(_submit, Si(120));
        _submit.Bounds = new Rectangle(new Point(x + width - submit.Width, y), submit);
        _cancel.Bounds = new Rectangle(new Point(_submit.Left - Si(12) - cancel.Width, y), cancel);
        PlaceLabel(_status, SmallFont, x, y, _cancel.Left - Si(16) - x);
        _status.Top = y + Math.Max(0, (submit.Height - _status.Height) / 2);
        ClientSize = new Size(width + PadX * 2, Math.Max(_submit.Bottom, _status.Bottom) + Si(22));
    }

    // ---------------------------------------------------------------- 申請

    /// <summary>画面の中身から申請を作る。</summary>
    internal TermRequest BuildRequest()
    {
        DbStage? Stage(ThemedComboBox combo) => combo.SelectedValue2 is int i && i >= 0 ? _db.Stages[i] : null;
        return new TermRequest
        {
            Kind = _kind,
            Name = _name,
            TermId = _term?.Id,
            Progress = _db.Stages[_progress],
            AllStages = _db.Stages,
            Versions = TermRequest.VersionsText(_db),
            Note = _note.Text,
            Category = _kind == RequestKind.Add ? _kindBox.SelectedValue2 as string : null,
            Aliases = _aliases.Text,
            FirstStage = Stage(_firstStage),
            Description = _description.Text,
            Stage = Stage(_stage),
            CurrentText = _current.Text,
            NewText = _newText.Text,
            Reason = _reason.Text,
            Target = SelectedTarget,
            Which = NeedsWhich ? _which.Text : null,
            CurrentStage = Stage(_currentStage),
            CorrectStage = Stage(_correctStage),
            Where = _where.Text,
            SeenStage = _db.Stages[_seenStage],
            Concern = SelectedConcern,
            Detail = _detail.Text,
        };
    }

    private void Submit()
    {
        UpdateState();
        if (!_submit.Enabled) return;
        if (!BuildRequest().TryBuildUrl(RequestForms.Destination, out var url, out _)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ErrorLog.Write("申請ページを開けませんでした", ex);
            var copied = false;
            try
            {
                Clipboard.SetText(url);
                copied = true;
            }
            catch (Exception clip) when (clip is System.Runtime.InteropServices.ExternalException or ThreadStateException)
            {
                ErrorLog.Write("申請ページの URL をクリップボードに写せませんでした", clip);
            }
            MessageDialog.Show("ブラウザを開けませんでした",
                copied ? "申請ページの URL をクリップボードに写しました。\nブラウザのアドレス欄に貼り付けて開いてください。" : ex.Message,
                warning: true);
            return;
        }
        DialogResult = DialogResult.OK;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _fieldFont?.Dispose();
        base.Dispose(disposing);
    }
}
