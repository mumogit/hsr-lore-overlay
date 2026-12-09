using System.Text;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;

namespace HsrLoreOverlay.Request;

/// <summary>申請の形（用語DBの側の Issue のフォームと同じ4つ）。</summary>
internal enum RequestKind
{
    /// <summary>A. 追加（用語の追加・名前だけの追加）</summary>
    Add,
    /// <summary>B. 解説（解説の編集）</summary>
    Edit,
    /// <summary>C. 段階（段階の編集）</summary>
    Stage,
    /// <summary>D. 報告（気になる点の報告。直した本文は書かない）</summary>
    Report,
}

/// <summary>申請の送り先。</summary>
internal enum RequestDestination
{
    Google,
    GitHub,
}

/// <summary>
/// 申請の中身。欄の id と見出しは用語DBの側と共通。
/// アプリは申請ページの URL を作るだけで、どこにも送らない（送信は利用者がブラウザで押す）。
/// </summary>
internal sealed class TermRequest
{
    /// <summary>本文の長さの上限（説明・直したあとの本文）。</summary>
    public const int MaxTextLength = 300;

    /// <summary>「初めて出る段階」の「分からない」（フォームの選択肢と同じ文）。</summary>
    public const string UnknownStage = "分からない";

    /// <summary>「種類」の選択肢（フォームの選択肢と同じ文）。</summary>
    public static readonly string[] Kinds = ["人物・個体", "種族・生命体", "組織・勢力", "場所・天体", "概念・法則", "物品・装備", "出来事・歴史", "称号・役職", "その他", "分からない"];

    /// <summary>「直すもの」の選択肢（フォームの選択肢と同じ文）。</summary>
    public static readonly string[] Targets = ["解説の段階", "別名", "本名"];

    /// <summary>「気になった点」の選択肢（フォームの選択肢と同じ文）。</summary>
    public static readonly string[] Concerns = ["分かりにくい", "間違っていそう", "ネタバレだった", "リーク・未実装の情報かも", "用語にしなくてよい", "その他"];

    /// <summary>
    /// 欄の見出し（Issue の本文の `### 見出し`。用語DBの Actions がこの文で欄を探すので、一字も変えない）。
    /// 同意（consent）は入れない。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Headings = new Dictionary<string, string>
    {
        ["name"] = "用語の名前",
        ["term_id"] = "用語の id",
        ["progress"] = "進行度",
        ["kind"] = "種類",
        ["aliases"] = "別名",
        ["first_stage"] = "初めて出る段階",
        ["description"] = "説明",
        ["stage"] = "直す段階",
        ["current_text"] = "今の本文",
        ["new_text"] = "直したあとの本文",
        ["reason"] = "直す理由",
        ["target"] = "直すもの",
        ["which"] = "どれを",
        ["current_stage"] = "今の段階",
        ["correct_stage"] = "正しい段階",
        ["where"] = "どこで出たか",
        ["seen_stage"] = "見ていた段階",
        ["concern"] = "気になった点",
        ["detail"] = "くわしく",
        ["note"] = "メモ・出典",
        ["versions"] = "アプリと DB の版",
    };

    /// <summary>形ごとの欄の並び（用語DBの Issue のフォームと同じ順。同意を除く）。</summary>
    public static IReadOnlyList<string> FieldIds(RequestKind kind) => kind switch
    {
        RequestKind.Add => ["name", "progress", "kind", "aliases", "first_stage", "description", "note", "versions"],
        RequestKind.Edit => ["name", "term_id", "progress", "stage", "current_text", "new_text", "reason", "note", "versions"],
        RequestKind.Stage => ["name", "term_id", "progress", "target", "which", "current_stage", "correct_stage", "where", "note", "versions"],
        _ => ["name", "term_id", "progress", "seen_stage", "concern", "detail", "note", "versions"],
    };

    /// <summary>答えのない欄に入れる文（GitHub の Issue のフォームと同じ）。</summary>
    public const string NoResponse = "_No response_";

    public required RequestKind Kind { get; init; }
    public required string Name { get; init; }
    public string? TermId { get; init; }
    public required DbStage Progress { get; init; }
    /// <summary>用語DBの段階の並び全体（段階の選択肢の節の番号を、並び順から決めるため）。</summary>
    public required IReadOnlyList<DbStage> AllStages { get; init; }
    public required string Versions { get; init; }
    public string? Note { get; init; }

    // A. 追加
    public string? Category { get; init; }
    public string? Aliases { get; init; }
    /// <summary>初めて出る段階。null なら「分からない」。</summary>
    public DbStage? FirstStage { get; init; }
    public string? Description { get; init; }

    // B. 解説
    public DbStage? Stage { get; init; }
    public string? CurrentText { get; init; }
    public string? NewText { get; init; }
    public string? Reason { get; init; }

    // C. 段階
    public string? Target { get; init; }
    public string? Which { get; init; }
    public DbStage? CurrentStage { get; init; }
    public DbStage? CorrectStage { get; init; }
    public string? Where { get; init; }

    // D. 報告
    /// <summary>解説パネルで見ていた段階（進行度より先のこともある。ネタバレの報告で、どこを見ていたかを必ず入れる）。</summary>
    public DbStage? SeenStage { get; init; }
    /// <summary>気になった点（Concerns のどれか）。</summary>
    public string? Concern { get; init; }
    public string? Detail { get; init; }

    /// <summary>「アプリと DB の版」の欄の中身。例: アプリ 1.0.0 / DB 2026.12.08.0932</summary>
    public static string VersionsText(TermDb db) => $"アプリ {AppInfo.Version} / DB {db.Version}";

    /// <summary>
    /// 段階の選択肢の文（id・章の名前・Ver. は入れない）。
    /// プルダウンに事前入力するので、Google フォームと用語DBの側の Issue のフォーム（stages.yaml から作る）と一字も違えない。
    /// - 第〇章の段階: 「{舞台} 第{n}節「{題名}」」。n は同じ章の中での並び順（例: 二相楽園 第4節「生者、彼岸へ渡りて」）
    /// - 幕間: 「{舞台} 幕間{n}「{題名}」」。n は同じ舞台の幕間の中での並び順（例: 仙舟「羅浮」 幕間1「狐斎志異」）
    /// - 序章・終焉クエストなど: 「{舞台} {章}「{題名}」」（例: ピノコニー 終焉クエスト「記憶は夢のプロローグ」）
    /// </summary>
    /// <param name="stages">用語DBの段階の並び全体。</param>
    /// <param name="index">段階の番号。</param>
    public static string StageChoice(IReadOnlyList<DbStage> stages, int index)
    {
        var stage = stages[index];
        if (IsNumberedChapter(stage.Chapter))
        {
            var n = Enumerable.Range(0, index + 1).Count(i => stages[i].Chapter == stage.Chapter);
            return $"{stage.Arc} 第{n}節「{stage.Title}」";
        }
        if (stage.Chapter == InterludeChapter)
        {
            var n = Enumerable.Range(0, index + 1).Count(i => stages[i].Chapter == InterludeChapter && stages[i].Arc == stage.Arc);
            return $"{stage.Arc} 幕間{n}「{stage.Title}」";
        }
        return $"{stage.Arc} {stage.Chapter}「{stage.Title}」";
    }

    private const string InterludeChapter = "幕間";

    /// <summary>「第一章」「第五章」のような章か（「第」で始まり「章」で終わる。用語DBの側と同じ決まり）。</summary>
    private static bool IsNumberedChapter(string chapter) => chapter.Length > 2 && chapter[0] == '第' && chapter[^1] == '章';

    /// <summary>この申請の段階の選択肢の文（段階は AllStages の中のもの）。</summary>
    private string StageChoice(DbStage stage)
    {
        for (var i = 0; i < AllStages.Count; i++)
        {
            if (AllStages[i].Id == stage.Id) return StageChoice(AllStages, i);
        }
        throw new ArgumentException($"段階「{stage.Id}」は用語DBにありません。", nameof(stage));
    }

    /// <summary>Issue の題（用語の名前だけ。ネタバレを題に出さないため）。</summary>
    public string Title => Kind switch
    {
        RequestKind.Add => $"[追加] {Name}",
        RequestKind.Edit => $"[解説] {Name}",
        RequestKind.Stage => $"[段階] {Name}",
        _ => $"[報告] {Name}",
    };

    /// <summary>Google フォームの「申請の種類」の選択肢の文。</summary>
    public string GoogleRequestType => Kind switch
    {
        RequestKind.Add => "用語の追加（名前だけでも可）",
        RequestKind.Edit => "解説の直し",
        RequestKind.Stage => "段階の直し",
        _ => "気になる点の報告",
    };

    /// <summary>欄の id と中身（空の欄は入れない）。omitCurrentText なら今の本文を省く（URL が長すぎるとき）。</summary>
    public List<(string Id, string Value)> Fields(bool omitCurrentText = false)
    {
        var fields = new List<(string, string)>();
        void Add(string id, string? value)
        {
            value = value?.Trim();
            if (!string.IsNullOrEmpty(value)) fields.Add((id, value));
        }

        Add("name", Name);
        if (Kind != RequestKind.Add) Add("term_id", TermId);
        Add("progress", StageChoice(Progress));
        switch (Kind)
        {
            case RequestKind.Add:
                Add("kind", Category);
                Add("aliases", Aliases);
                Add("first_stage", FirstStage is null ? UnknownStage : StageChoice(FirstStage));
                Add("description", Description);
                break;
            case RequestKind.Edit:
                Add("stage", Stage is null ? null : StageChoice(Stage));
                Add("current_text", omitCurrentText && !string.IsNullOrEmpty(CurrentText)
                    ? "（URL が長くなるため省きました。用語の id と直す段階から引けます）"
                    : CurrentText);
                Add("new_text", NewText);
                Add("reason", Reason);
                break;
            case RequestKind.Stage:
                Add("target", Target);
                if (Target != Targets[0]) Add("which", Which); // 解説の段階では使わない（空のまま）
                Add("current_stage", CurrentStage is null ? null : StageChoice(CurrentStage));
                Add("correct_stage", CorrectStage is null ? null : StageChoice(CorrectStage));
                Add("where", Where);
                break;
            case RequestKind.Report:
                Add("seen_stage", SeenStage is null ? null : StageChoice(SeenStage));
                Add("concern", Concern);
                Add("detail", Detail);
                break;
        }
        Add("note", Note);
        Add("versions", Versions);
        return fields;
    }

    /// <summary>
    /// 中身を入れた申請ページの URL。長すぎるときは今の本文を省いて作り直す（omitted が true になる）。
    /// それでも上限を超えるときは false（申請の画面で、メモなどを短くしてもらう）。
    /// </summary>
    public bool TryBuildUrl(RequestDestination destination, out string url, out bool omitted)
    {
        var max = RequestForms.MaxUrlLength(destination);
        omitted = false;
        url = BuildUrl(destination, omitCurrentText: false);
        if (url.Length > max && Kind == RequestKind.Edit && !string.IsNullOrEmpty(CurrentText))
        {
            url = BuildUrl(destination, omitCurrentText: true);
            omitted = true;
        }
        return url.Length <= max;
    }

    /// <summary>中身を入れた申請ページの URL（長さは見ない）。</summary>
    internal string BuildUrl(RequestDestination destination, bool omitCurrentText)
    {
        if (destination == RequestDestination.Google)
        {
            if (!RequestForms.GoogleReady) throw new InvalidOperationException("Google フォームの送り先が設定されていません。");
            return BuildGoogleUrl(RequestForms.GoogleFormId, RequestForms.GoogleEntries, omitCurrentText);
        }
        // GitHub: Issue のフォームは選択肢の欄に URL から中身が入らないので、ふつうの Issue の画面に題と本文を入れて開く
        var sb = new StringBuilder(RequestForms.GitHubNewIssueUrl).Append('?');
        sb.Append("title=").Append(Uri.EscapeDataString(Title));
        Append(sb, "body", GitHubBody(omitCurrentText));
        return sb.ToString();
    }

    /// <summary>
    /// GitHub の Issue の本文。Issue のフォームから出る本文と同じ形（`### 見出し`、空行、答え）にし、
    /// 答えのない欄は `_No response_` にする。用語DBの Actions は、入口を気にせずこの形を読む。
    /// </summary>
    internal string GitHubBody(bool omitCurrentText = false)
    {
        var values = Fields(omitCurrentText).ToDictionary(f => f.Id, f => f.Value);
        var parts = FieldIds(Kind).Select(id =>
            $"### {Headings[id]}\n\n{(values.TryGetValue(id, out var v) ? Neutralize(v) : NoResponse)}");
        return string.Join("\n\n", parts);
    }

    /// <summary>行頭の # を全角にする（答えの中の行が、欄の見出しに見えないように。Apps Script と同じ考え方）。</summary>
    private static string Neutralize(string value) =>
        string.Join("\n", value.Replace("\r\n", "\n").Split('\n').Select(line => line.StartsWith('#') ? "＃" + line[1..] : line));

    /// <summary>Google フォームの事前入力の URL（フォームの id と欄の番号を渡す形。確認用の道具からも使う）。</summary>
    internal string BuildGoogleUrl(string formId, IReadOnlyDictionary<string, string> entries, bool omitCurrentText = false)
    {
        var sb = new StringBuilder();
        sb.Append("https://docs.google.com/forms/d/e/").Append(formId).Append("/viewform?usp=pp_url");
        AppendEntry(sb, entries, "request_type", GoogleRequestType);
        foreach (var (id, value) in Fields(omitCurrentText)) AppendEntry(sb, entries, id, value);
        return sb.ToString();
    }

    private static void AppendEntry(StringBuilder sb, IReadOnlyDictionary<string, string> entries, string id, string value)
    {
        if (entries.TryGetValue(id, out var entry) && entry.Length > 0) Append(sb, "entry." + entry, value);
    }

    private static void Append(StringBuilder sb, string key, string value)
    {
        // 改行は CRLF にそろえず LF のまま送る（フォームはどちらも受け付ける）
        sb.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value.Replace("\r\n", "\n")));
    }
}

/// <summary>
/// 申請の画面を開くときの手がかり（解説パネルから渡す）。
/// </summary>
/// <param name="Name">用語の名前（追加なら検索窓に入れた文字）。</param>
/// <param name="Term">直す用語（追加なら null）。</param>
/// <param name="ShownStage">解説パネルで表示していた段階の番号（用語の Stages の番号。なければ -1）。</param>
internal sealed record RequestStart(RequestKind Kind, string Name, DbTerm? Term, int ShownStage);
