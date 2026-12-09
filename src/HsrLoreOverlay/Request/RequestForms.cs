namespace HsrLoreOverlay.Request;

/// <summary>
/// 用語DBの自動更新の状態（申請の画面に渡す）。アプリを起動したときに自動更新がオンでなければ申請できない（古い用語DBのままだと、段階の選択肢がフォームと合わなくなるため）。
/// 古い DB では段階の題名がフォームの選択肢と合わず、段階の欄が空で開くことがあるため。
/// 起動時にオンなら、その起動で最新の DB を取りに行っている（あとでオフにしても、その起動中は申請できる）。
/// </summary>
internal enum DbUpdateMode
{
    /// <summary>起動したときに、設定の「用語DBを自動で更新する」がオンだった。</summary>
    Auto,
    /// <summary>起動したときも今もオフ。</summary>
    Off,
    /// <summary>起動したときはオフで、あとから設定でオンにした（起動し直すまで DB は替わらない）。</summary>
    RestartNeeded,
    /// <summary>--db で用語DBを指定している（自動更新しない。確認用）。</summary>
    DbOption,
}

/// <summary>
/// 用語の申請の送り先（申請ページの場所と、欄の番号）。値はここ1か所にまとめる。
/// 欄の id と見出しは、用語DBの側と共通。
/// </summary>
internal static class RequestForms
{
    /// <summary>
    /// アプリからの申請の送り先（Google フォームだけ。アカウントなしで送れ、選択肢の欄にも事前入力できる）。
    /// いたずらの連投がひどければ GitHub に切り替える。GitHub にすると、Issue のフォーム（template=）ではなく、
    /// 本文を全部入れたふつうの Issue の画面を開く（Issue のフォームの選択肢の欄には、URL から中身が入らなかったため）。
    /// 利用者は送り先を選ばない。
    /// </summary>
    public const RequestDestination Destination = RequestDestination.Google;

    /// <summary>用語DBのリポジトリの、Issue を立てるページ（送り先を GitHub に切り替えたときに使う）。後ろに ?title=…&amp;body=… を付ける。</summary>
    public const string GitHubNewIssueUrl = "https://github.com/mumogit/hsr-lore-overlay-db/issues/new";

    /// <summary>
    /// Google フォームの id（事前入力の URL の https://docs.google.com/forms/d/e/&lt;ここ&gt;/viewform）。
    /// 2026-12-08 にメンテナが作り、公開した。空にすると申請を送れない（申請の画面に「準備中」と出す）。
    /// </summary>
    public const string GoogleFormId = "1FAIpQLSfkWIHduNFh_77BiqKNmApQemSKMbADkVZ3JXXib0AXpFh6mw";

    /// <summary>
    /// Google フォームの質問ごとの番号（事前入力の URL の entry.&lt;番号&gt;）。キーは欄の id。
    /// フォームの「事前入力した URL を取得」で決まる（2026-12-08 にフォームの実データで確かめた値）。「申請の種類」は request_type とする。
    /// 同意（consent）は事前入力しない（同意は利用者がフォームで自分で押す）。
    /// 番号が空の欄は、URL に入れない。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> GoogleEntries = new Dictionary<string, string>
    {
        ["request_type"] = "660259796",
        ["name"] = "2113988533",
        ["term_id"] = "10996446",
        ["progress"] = "1406115355",
        ["kind"] = "895032268",
        ["aliases"] = "1273076378",
        ["first_stage"] = "225938060",
        ["description"] = "804199618",
        ["stage"] = "291384575",
        ["current_text"] = "895176258",
        ["new_text"] = "338318048",
        ["reason"] = "520061719",
        ["target"] = "37244643",
        ["which"] = "556985765",
        ["current_stage"] = "1273868782",
        ["correct_stage"] = "1259229907",
        ["where"] = "1190540955",
        // 気になる点の報告（2026-12-09 にフォームに足した。空にすると報告だけ送れない）
        ["seen_stage"] = "957251789",
        ["concern"] = "328222320",
        ["detail"] = "1548899193",
        ["note"] = "1244676885",
        ["versions"] = "418238933",
    };

    /// <summary>Google フォームの送り先が使えるか（フォームの id と、申請の種類・名前の番号があるか）。</summary>
    public static bool GoogleReady =>
        GoogleFormId.Length > 0 && GoogleEntries["request_type"].Length > 0 && GoogleEntries["name"].Length > 0;

    /// <summary>今の送り先に申請を送れるか（false のあいだは、申請の画面の「申請」を押せない）。</summary>
    public static bool Ready => Destination == RequestDestination.GitHub || GoogleReady;

    /// <summary>
    /// 気になる点の報告を送れるか。Google フォームでは、報告の質問（見ていた段階・気になった点）の番号が要る
    /// （番号がないと、フォームのその欄が空で開き、報告の欄のない申請になるため）。
    /// </summary>
    public static bool ReportReady => Destination == RequestDestination.GitHub
        || (GoogleReady && GoogleEntries["seen_stage"].Length > 0 && GoogleEntries["concern"].Length > 0);

    /// <summary>
    /// 申請ページの URL の長さの上限（文字数。超えたら今の本文を省き、それでも超えたら申請できない）。
    /// 2026-12-08 に試した値:
    /// GitHub（ふつうの Issue の画面。今は使っていない）は、ログインしていない人が開くとログインのページへ転送され、
    /// URL が約 4,600 字を超えると転送先から中身が消える。
    /// Google フォームは約 8,100 字を超えると 400 になる。どちらも余裕を見る。
    /// </summary>
    public static int MaxUrlLength(RequestDestination destination) =>
        destination == RequestDestination.GitHub ? 4400 : 7800;
}
