// 設定まわりの画面を画面の外に開いて PNG に書き出す（ユーザーの画面には何も出さない）。
// 使い方: dotnet run --project tools/check/DialogShot -- <用語DBのJSON> <出力フォルダー>
// 例:     dotnet run --project tools/check/DialogShot -- tools/TestData/test-db.json $env:TEMP\hsr-lore-dialogshot
using System.Drawing.Imaging;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Request;
using HsrLoreOverlay.Ui;

if (args.Length != 2)
{
    Console.Error.WriteLine("使い方: DialogShot <用語DBのJSON> <出力フォルダー>");
    return 2;
}

// 出力をファイルや CI のログに流したときも、日本語が化けないようにする（ほかの確認用の道具と同じ）
Console.OutputEncoding = System.Text.Encoding.UTF8;
Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
// 例外が出たら、標準の例外のダイアログを（ユーザーの画面に）出さずに終わる
Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
Application.EnableVisualStyles();
Application.SetCompatibleTextRenderingDefault(false);

var db = TermDb.Load(args[0]);
var outDir = Path.GetFullPath(args[1]);
Directory.CreateDirectory(outDir);
var progress = Math.Min(10, db.Stages.Count - 1);
using var hotkeys = new HotkeyWindow(); // 登録はしない（設定画面の部品として渡すだけ）
var hotkey = new Hotkey(Hotkey.ModAlt, Keys.D, "Alt+D");
var failures = 0; // 位置の確かめで見つかった問題の数（1つでもあれば終了コード 1）
const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance; // 確かめるために private を呼ぶ

Shoot("progress.png", new ProgressDialog(db, progress));
Shoot("settings.png", new SettingsDialog(new Settings(), db, progress, hotkeys, hotkey));
// 用語DBの版の表示（アプリに同梱のDBを使っているとき。上の settings.png は --db で指定したとき）
Shoot("settings-bundled.png", new SettingsDialog(new Settings { AutoUpdateDb = false }, TermDb.LoadBundled(), 0, hotkeys, hotkey));
// 起動時にオフだった自動更新を、設定画面でオンにした直後（版の行の代わりに、起動し直す案内を出す）
Shoot("settings-restart.png", new SettingsDialog(new Settings { AutoUpdateDb = true }, TermDb.LoadBundled(), 0, hotkeys, hotkey, restartNoteWhenOn: true));
// 画面の小さいモニターで、作業領域に収まらないときの詰めた並べ方（区切りを狭め、補足の文を隠す）。
// 実際と同じく、いったんふつうに並べてから詰めて並べ直す（同じ大きさのフォントを作り直して描けなくなる誤りを、ここで見つける）
Shoot("settings-compact.png", new SettingsDialog(new Settings(), TermDb.LoadBundled(), 0, hotkeys, hotkey) { CompactOverride = true });
// 詰めない並べ方（画面の小さいモニターでも、ふつうの並べ方を見られるように）
Shoot("settings-full.png", new SettingsDialog(new Settings(), TermDb.LoadBundled(), 0, hotkeys, hotkey) { CompactOverride = false });
Console.WriteLine("  設定画面が収まる目安: 1080p・表示倍率 175%（タスクバー 48px）の作業領域は 論理 約 569px、150% は 約 672px。" +
                  "論理の高さがそれを超えると、詰めた並べ方になる");
Shoot("confirm.png", new MessageDialog("すでに起動しています", $"{AppInfo.DisplayName} は通知領域に常駐中です。\n終了しますか？",
                                       warning: false, center: true, "終了する", "そのまま使う", defaultCancel: true));
Shoot("startup-warning.png", StartupWarning.Create());
Shoot("error.png", new MessageDialog("ホットキーを登録できませんでした",
                                     "Alt + D は他のアプリが使っている可能性があります。\n通知領域のアイコンを右クリックして「設定…」から、別の組み合わせに変更してください。",
                                     warning: true, center: true, "閉じる", null, defaultCancel: false));
Shoot("toast.png", new Toast($"{AppInfo.DisplayNameUnofficial}を起動しました",
                             "Alt + D で呼び出せます。\n終了するときは、呼び出した画面の右上の ≡ か、通知領域のアイコンの右クリックから。", 60000));
// ホットキーを押したとき、手前がゲームでなかったとき（設定の「崩壊：スターレイルの画面のときだけ反応する」がオン）
Shoot("toast-not-game.png", new Toast(TrayContext.NotGameTitle, TrayContext.NotGameMessage, 60000));
ShootMenu("menu.png");
// 使い方の説明（単独のダイアログ。通知領域のメニューから開くとき）
Shoot("help.png", new HelpDialog("Alt+D"));
// オーバーレイ（ゲームの画像は使わず、文字を描いた仮の画面で。ハイライトは描いた用語の位置に置く）
var overlayTerms = db.Terms.Where(t => t.FirstAppears <= progress && t.Stages.Count > 0).Take(4).ToList();
ShootOverlay("overlay.png", new Settings { HelpShown = true });
ShootOverlay("overlay-weak.png", new Settings { HelpShown = true, HighlightStrength = Settings.HighlightPresets[0] });
ShootOverlay("overlay-strong.png", new Settings { HelpShown = true, HighlightStrength = Settings.HighlightPresets[^1] });
ShootOverlay("overlay-hidden.png", new Settings { HelpShown = true }, o => o.ToggleHighlights());
// 外から案内の帯の前に1行を付けたとき（用語DBを更新したあとの知らせなど。文は仮）
ShootOverlay("overlay-notice.png", new Settings { HelpShown = true }, o => o.Notice = "用語DBを更新しました（用語が12件増えました）");
// 最初に開いたとき（使い方の説明のカードが中央に出る。renderMode では自動で出さないので、ここで出す）
ShootOverlay("overlay-help.png", new Settings { HelpShown = true }, o => o.ShowHelp());
ShootOverlay("overlay-help-150.png", new Settings { HelpShown = true, UiScale = 1.5 }, o => o.ShowHelp());
// 検索窓を開いたとき、入力が空なら最近見た用語（パネルは縦いっぱいにせず、行のぶんだけ）
var recentIds = db.Terms.Where(t => t.FirstAppears <= progress).Select(t => t.Id).Take(Settings.MaxRecentTerms).ToList();
ShootOverlay("overlay-recent.png", new Settings { HelpShown = true, RecentTermIds = recentIds }, o => o.ShowSearch());
ShootOverlay("overlay-recent-empty.png", new Settings { HelpShown = true }, o => o.ShowSearch());
// 用語の索引（章ごと・種類ごと）と、索引から開いた用語（「用語の索引に戻る」）
ShootOverlay("overlay-index.png", new Settings { HelpShown = true }, o => { o.Panel.OpenIndex(); CheckIndexBar(o, "overlay-index.png"); });
// 狭い条件の索引。DialogShot のウィンドウは開いたモニターの表示倍率で描かれるので、仮の画面の大きさを変えて、
// 画面の論理の大きさ（解像度 ÷（Windows の表示倍率 × 表示の大きさ））が同じになるようにする
var shotDpi = 96;
ShootOverlay(null, new Settings { HelpShown = true }, o => shotDpi = o.DeviceDpi, new Size(640, 360)); // オーバーレイと同じ所に開いて測る
Size Emulate(int width, int height, double windowsScale, double uiScale)
{
    var k = shotDpi / 96.0 / (windowsScale * uiScale);
    return new Size((int)Math.Round(width * k), (int)Math.Round(height * k));
}
// 1080p・Windows 150%・表示の大きさ 100% と、表示の大きさ 200%
ShootOverlay("overlay-index-1080p-150.png", new Settings { HelpShown = true }, o => { o.Panel.OpenIndex(); CheckIndexBar(o, "overlay-index-1080p-150.png"); }, Emulate(1920, 1080, 1.5, 1.0));
ShootOverlay("overlay-index-1080p-150-x200.png", new Settings { HelpShown = true }, o => { o.Panel.OpenIndex(); CheckIndexBar(o, "overlay-index-1080p-150-x200.png"); CheckStatusBand(o, "overlay-index-1080p-150-x200.png"); }, Emulate(1920, 1080, 1.5, 2.0));
// 狭い画面で、いちばん長い案内の帯（ハイライトを隠したとき・外からの1行つき）。折り返してパネルの左に収まる
const string LongNotice = "用語DBを更新しました（用語が12件増えました）";
ShootOverlay("overlay-status-1080p-150-x200.png", new Settings { HelpShown = true }, o => { o.Notice = LongNotice; o.ToggleHighlights(); CheckStatusBand(o, "overlay-status-1080p-150-x200.png"); }, Emulate(1920, 1080, 1.5, 2.0));
// 画像にはせず、解像度 3つ × Windows の表示倍率 4つ × 表示の大きさ 8つ で、切り替えのボタンが見えるかだけを確かめる
var indexChecks = 0;
foreach (var (w, h) in new[] { (1920, 1080), (2560, 1440), (3840, 2160) })
foreach (var windowsScale in new[] { 1.0, 1.25, 1.5, 1.75 })
foreach (var uiScale in Settings.UiScalePresets)
{
    var label = $"索引 {w}x{h}・Windows {windowsScale * 100:F0}%・表示の大きさ {uiScale * 100:F0}%";
    ShootOverlay(null, new Settings { HelpShown = true }, o =>
    {
        CheckStatusBand(o, label, quiet: true); // ふだんの帯
        o.Notice = LongNotice;
        o.ToggleHighlights();
        CheckStatusBand(o, label + "（隠したとき・外からの1行つき）", quiet: true); // いちばん長い帯
        o.Notice = null;
        o.ToggleHighlights();
        o.Panel.OpenIndex();
        CheckIndexBar(o, label, quiet: true);
    }, Emulate(w, h, windowsScale, uiScale));
    indexChecks++;
}
Console.WriteLine($"索引の切り替えのボタンと案内の帯: {indexChecks} 通りを確かめた（問題は下の合計に入る）");
ShootOverlay("overlay-index-category.png", new Settings { HelpShown = true }, o => { o.Panel.OpenIndex(); ClickButton(o, "種類ごと"); CheckIndexBar(o, "overlay-index-category.png"); });
ShootOverlay("overlay-index-term.png", new Settings { HelpShown = true }, o =>
{
    o.Panel.OpenIndex();
    Application.DoEvents();
    var list = Descendants(o.Panel).OfType<ListBox>().First(l => l.Visible);
    typeof(TermPanel).GetMethod("OpenIndexItem", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
        .Invoke(o.Panel, [list.SelectedIndex]);
});
// 一つ前の用語に戻る（「＜ 〇〇に戻る」）。関連の用語から移ったとき、戻る先の名前が長いとき（「…」で切る）、用語を見ていて索引を開いたとき。
// そのあと、履歴の動き（関連 → 戻る、索引 → 用語 → 関連 → 戻る2回、× で消える、Alt+←、20件まで など）を順に確かめる
List<DbTerm> RelatedOf(DbTerm term) =>
    term.Related.Select(db.Find).OfType<DbTerm>().Where(r => r.Id != term.Id && r.FirstAppears <= progress).ToList();
var backFrom = db.Terms.FirstOrDefault(t => t.FirstAppears <= progress && t.Stages.Count(s => s.From <= progress) >= 2 && RelatedOf(t).Count > 0)
               ?? db.Terms.FirstOrDefault(t => t.FirstAppears <= progress && t.Stages.Count > 0 && RelatedOf(t).Count > 0);
if (backFrom is null)
{
    Console.WriteLine("panel-back*.png・overlay-index-back.png: 関連の用語のある用語がDBにないので飛ばします");
}
else
{
    var backTo = RelatedOf(backFrom)[0];
    ShootPanel("panel-back.png", progress, backFrom, after: p => ClickLink(p, backTo.Name));
    ShootPanel("panel-back-long.png", progress, backFrom with { Name = string.Concat(Enumerable.Repeat(backFrom.Name, 80 / backFrom.Name.Length + 1)) }, after: p =>
    {
        ClickLink(p, backTo.Name);
        var text = BackText(p) ?? "";
        Expect("戻る: 長い名前は「…」で切り、「に戻る」は残す", text.EndsWith("…に戻る"), text);    });
    ShootOverlay("overlay-index-back.png", new Settings { HelpShown = true }, o =>
    {
        o.OpenTerm(backFrom);
        o.Panel.OpenIndex();
        Application.DoEvents();
        CheckIndexBar(o, "overlay-index-back.png");
    });
    ShootOverlay(null, new Settings { HelpShown = true }, o => CheckBackFlow(o, backFrom, backTo));
}
// 進行度より先の段階を開いたとき（「ネタバレを表示する」→「進行度を…まで進めますか？」）と、「進める」を押したあと
var advanceTerm = db.Terms.FirstOrDefault(t => t.Stages.Count >= 2 && t.Stages[1].From > t.Stages[0].From);
if (advanceTerm is null)
{
    Console.WriteLine("panel-advance*.png: 段階が2つあり、2つめが進行度より先になる用語がDBにないので飛ばします");
}
else
{
    var advanceProgress = Math.Max(advanceTerm.Stages[0].From, 0);
    ShootPanel("panel-advance.png", advanceProgress, advanceTerm, navigate: +1, reveal: true);
    ShootPanel("panel-advance-done.png", advanceProgress, advanceTerm, navigate: +1, reveal: true, after: p => ClickButton(p, "進める"));
    ShootPanel("panel-advance-once.png", advanceProgress, advanceTerm, navigate: +1, reveal: true, after: p => ClickButton(p, "今回だけ見る"));
    // ネタバレを解いた先の段階を見ていて別の用語に移り、戻ったとき（見ていた段階に戻り、解いたまま。進めるかは聞かない）
    var elsewhere = db.Terms.First(t => t.Id != advanceTerm.Id);
    ShootPanel("panel-back-spoiler.png", advanceProgress, advanceTerm, navigate: +1, reveal: true, after: p =>
    {
        var stage = StageText(p);
        Expect("戻る: 先の段階でネタバレを解くと、進めるかを聞く", HasButton(p, "進める"), stage ?? "（段階の表示なし）");
        p.ShowTerm(elsewhere);
        Application.DoEvents();
        ClickLink(p, BackText(p) ?? "（戻るのリンクなし）");
        Expect("戻る: 見ていた段階に戻る", StageText(p) == stage, $"{StageText(p)}（前は {stage}）");
        Expect("戻る: ネタバレは解いたまま", !HasButton(p, "ネタバレを表示する"), "ネタバレの確認が出ていない");
        Expect("戻る: 進めるかは聞かない", !HasButton(p, "進める"), "「進める」が出ていない");
    });
}
// 不具合の報告の Issue の雛形
Console.WriteLine($"不具合の報告の URL（{BugReport.Url(db).Length} 字）: {BugReport.Url(db)}\n  エンコードを戻したもの: {Uri.UnescapeDataString(BugReport.Url(db))}");
// アプリが入れる欄の id が、Issue のフォーム（.github/ISSUE_TEMPLATE/bug.yml）にあるか
var bugForm = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", ".github", "ISSUE_TEMPLATE", BugReport.Template);
if (!File.Exists(bugForm)) bugForm = Path.Combine(".github", "ISSUE_TEMPLATE", BugReport.Template);
if (File.Exists(bugForm))
{
    var formIds = File.ReadAllLines(bugForm).Select(l => l.Trim()).Where(l => l.StartsWith("id: ")).Select(l => l[4..].Trim()).ToHashSet();
    foreach (var (id, _) in BugReport.Fields(db))
    {
        var ok = formIds.Contains(id);
        if (!ok) failures++;
        Console.WriteLine($"{(ok ? "OK" : "NG")} 不具合の報告の欄 {id}: {(ok ? "bug.yml にある" : "bug.yml にない")}");
    }
}
else
{
    Console.WriteLine($"NG 不具合の報告のフォーム {BugReport.Template} が見つかりません");
    failures++;
}
// アプリの新しい版。見つけたあとのメニュー、聞くダイアログ（聞く・取得中・失敗）、右下の通知
ShootMenu("menu-update.png", "新しい版に更新（1.0.1）…");
// 通知領域のメニュー（使い方を足した。TrayContext と同じ並び）
using (var tray = new ContextMenuStrip())
{
    tray.Items.Add("表示（Alt + D）");
    tray.Items.Add("使い方");
    tray.Items.Add("設定…");
    tray.Items.Add("進行度の設定…");
    tray.Items.Add(new ToolStripSeparator());
    tray.Items.Add(new ToolStripMenuItem("終了") { ForeColor = Theme.Warning });
    ThemedMenu.Apply(tray);
    ShootStrip("menu-tray.png", tray, selected: 1);
}
// 設定画面の「その他…」のメニュー、設定とデータを消す前の確認と、消したあとの知らせ
using (var settingsForMenu = new SettingsDialog(new Settings(), db, progress, hotkeys, hotkey))
using (var more = settingsForMenu.CreateMoreMenu())
{
    ShootStrip("settings-more.png", more, selected: 3);
}
Shoot("delete-confirm.png", SettingsDialog.CreateDeleteConfirm());
Shoot("delete-done.png", new MessageDialog("設定とデータを消しました",
    @"アプリを終了します。exe を置いたフォルダー（C:\Tools\HsrLoreOverlay）は、手で消してください。", warning: false, center: false, "閉じる", null, defaultCancel: false));
// 用語DBを自動更新したあと（版の行に、進行度までの新しい用語の数）
var downloaded = TermDb.Load(args[0], DbSource.Downloaded);
var addedIds = downloaded.Terms.Where(t => t.FirstAppears <= progress).Take(3).Select(t => t.Id).ToList();
Shoot("settings-dbadded.png", new SettingsDialog(new Settings { DbAdded = new DbAddedTerms { From = "2026.12.01.0000", To = downloaded.Version, Ids = addedIds } },
                                                 downloaded, progress, hotkeys, hotkey));
var appManifest = new AppManifest(1, "1.0.1", "https://github.com/mumogit/hsr-lore-overlay/releases/tag/v1.0.1",
    new Dictionary<string, AppManifestFile> { [AppUpdater.Platform] = new("HsrLoreOverlay-1.0.1.zip", 49_600_000, new string('0', 64)) });
UpdateDialog NewUpdateDialog() => new(appManifest, "https://example.invalid/", outDir, outDir); // 取得はしない
Shoot("update.png", NewUpdateDialog());
Shoot("update-working.png", NewUpdateDialog(), form => ((UpdateDialog)form).ShowWorkingForShot(21_300_000, 49_600_000));
Shoot("update-failed.png", NewUpdateDialog(), form => ((UpdateDialog)form).ShowFailed("SHA-256 が app-manifest-v1.json と違います。"));
Shoot("toast-update-found.png", new Toast(string.Format(TrayContext.UpdateFoundTitle, "1.0.1"), TrayContext.UpdateFoundMessage, 60000));
Shoot("toast-updated.png", new Toast(string.Format(TrayContext.UpdatedTitle, AppInfo.Version), string.Format(TrayContext.UpdatedMessage, "Alt + D"), 60000));
ShootPanel("panel-spoiler.png", progress: 0, db.Terms.FirstOrDefault(t => t.Stages.Count >= 2), navigate: +1);
// 本名の欄（人物にはいつも欄を出し、中身は明かされた段階を表示しているときだけ。空欄と中身ありで高さを変えない）
var realNamed = db.Terms.FirstOrDefault(t => t.Category == "character" && t.RealName is not null);
if (realNamed is null)
{
    Console.WriteLine("panel-realname-*.png: 本名のある人物がDBにないので飛ばします");
}
else
{
    var realName = realNamed.RealName!;
    // 明かされたあと（進行度が本名の段階より後。開くと進行度までの最新の段階が出る）
    ShootPanel("panel-realname.png", progress, realNamed);
    // 明かされる前の段階を表示しているとき（＜で戻る）
    ShootPanel("panel-realname-before.png", progress, realNamed, navigate: -1);
    // 進行度より先の段階を開いて、ネタバレ警告を解除していないとき
    ShootPanel("panel-realname-spoiler.png", Math.Max(0, realName.From - 1), realNamed, navigate: +1);
    // そのあと「ネタバレを表示する」を押したとき
    ShootPanel("panel-realname-revealed.png", Math.Max(0, realName.From - 1), realNamed, navigate: +1, reveal: true);
    // 本名が長くて1行に収まらないとき（「…」で切る）
    ShootPanel("panel-realname-long.png", progress,
               realNamed with { RealName = realName with { Text = string.Concat(Enumerable.Repeat(realName.Text, 10)) } });
}
ShootPanel("panel-character.png", progress, db.Terms.FirstOrDefault(t => t.Category == "character" && t.RealName is null && t.FirstAppears <= progress));
// 用語の申請
var editable = db.Terms.FirstOrDefault(t => t.Stages.Count(s => s.From <= progress) >= 2) ?? db.Terms.First(t => t.FirstAppears <= progress);
Shoot("request-add.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Add, "新しい用語", null, -1), DbUpdateMode.Auto));
Shoot("request-edit.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Edit, editable.Name, editable, editable.Stages.Count - 1), DbUpdateMode.Auto));
Shoot("request-stage.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Stage, editable.Name, editable, 0), DbUpdateMode.Auto));
// 直すものを切り替えたとき。別名・本名では「どれを」を出し、解説の段階に戻すと隠す（並べ直しても崩れないか）
Shoot("request-stage-alias.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Stage, editable.Name, editable, 0), DbUpdateMode.Auto),
      form => ClickButton(form, "別名"));
Shoot("request-stage-back.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Stage, editable.Name, editable, 0), DbUpdateMode.Auto),
      form => { foreach (var target in new[] { "本名", "別名", "解説の段階" }) ClickButton(form, target); });
// 気になる点の報告（見ていた段階はアプリが入れる。Google フォームの番号が空のあいだは「準備中」と出て送れない）
Shoot("request-report.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Report, editable.Name, editable, editable.Stages.Count - 1), DbUpdateMode.Auto));
// 気になった点の6つの選択肢のうち、2行目のいちばん長いものを選んだとき（文が見切れず、選んだ印が付く）
Shoot("request-report-leak.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Report, editable.Name, editable, editable.Stages.Count - 1), DbUpdateMode.Auto),
      form => ClickButton(form, "リーク・未実装の情報かも"));
// 開いたあとにタブを切り替えたとき（並べ直しても描けるか）。段階の直し → 気になる点 → 解説の直し の順に押す
Shoot("request-tabs.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Edit, editable.Name, editable, 0), DbUpdateMode.Auto),
      form => { foreach (var tab in new[] { "段階の直し", "気になる点", "解説の直し" }) ClickButton(form, tab); });
// 起動したときに用語DBの自動更新がオフだったとき（「申請」を押せない）。今もオフ／あとからオンにした
Shoot("request-add-off.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Add, "新しい用語", null, -1), DbUpdateMode.Off));
Shoot("request-add-restart.png", new RequestDialog(db, progress, new RequestStart(RequestKind.Add, "新しい用語", null, -1), DbUpdateMode.RestartNeeded));
// 検索で見つからなかったとき（「見つかりませんでした」と「追加を申請」の行）と、似た語だけがあるとき
ShootSearch("panel-search-add.png", progress, "まだない用語");
ShootSearch("panel-search-partial.png", progress, editable.Name[..Math.Min(1, editable.Name.Length)]);
// いちばん長い名前の用語（検索の候補で、名前のあとの種類の表示名が収まるか。解説パネルは、表示名のいちばん長い「種族・生命体」にして描く）
var longest = db.Terms.Where(t => t.FirstAppears <= progress).MaxBy(t => t.Name.Length)!;
ShootSearch("panel-search-long.png", progress, longest.Name[..Math.Min(2, longest.Name.Length)]);
ShootPanel("panel-category-long.png", progress, longest with { Category = "species" });
// 追加を申請しようとした語が、もうあるとき（進行度より先の用語。解説を開いて「もうあります」と出す）
var future = db.Terms.FirstOrDefault(t => t.FirstAppears > 0 && t.Stages.Count > 0);
if (future is not null) ShootSearch("panel-request-exists.png", 0, future.Name, requestAdd: true);
// 進行度より先の段階で出る名前（本名など）に当たったとき（どの用語かは出さない）
var hiddenSurface = db.Terms.SelectMany(t => t.Surfaces.Where(s => s.From > Math.Max(0, t.FirstAppears)).Select(s => (t, s))).FirstOrDefault();
if (hiddenSurface.s is not null) ShootSearch("panel-request-hidden.png", hiddenSurface.t.FirstAppears, hiddenSurface.s.Text, requestAdd: true);
PrintUrlLengths(editable);
// 段階の選択肢の文（フォームの選択肢と一字ずつ突き合わせる用）
File.WriteAllLines(Path.Combine(outDir, "stage-choices.txt"),
    Enumerable.Range(0, db.Stages.Count).Select(i => TermRequest.StageChoice(db.Stages, i)).Prepend(TermRequest.UnknownStage));
Console.WriteLine($"stage-choices.txt: 段階の選択肢 {db.Stages.Count} 件と「{TermRequest.UnknownStage}」");
ShootPanel("panel-other.png", progress, db.Terms.FirstOrDefault(t => t.Category != "character" && t.Stages.Count >= 2 && t.FirstAppears <= progress));
Console.WriteLine($"書き出し先: {outDir}");
if (failures > 0) Console.WriteLine($"位置の確かめで {failures} 件の問題があります");
return failures > 0 ? 1 : 0;

void Save(Control control, string file)
{
    using var bmp = new Bitmap(control.Width, control.Height);
    control.DrawToBitmap(bmp, new Rectangle(Point.Empty, control.Size));
    bmp.Save(Path.Combine(outDir, file), ImageFormat.Png);
    Console.WriteLine($"{file}: {control.Width}x{control.Height} dpi={control.DeviceDpi}（論理 {control.Width * 96 / control.DeviceDpi}x{control.Height * 96 / control.DeviceDpi}）");
}

// file が null のときは画像にせず、beforeSave だけを行う
void Shoot(string? file, Form form, Action<Form>? beforeSave = null)
{
    form.StartPosition = FormStartPosition.Manual;
    form.Location = new Point(-20000, -20000);
    form.Opacity = 0; // ダイアログは開くと画面の中央に動くので、見えないようにしておく
    form.Shown += (_, _) =>
    {
        form.Location = new Point(-20000, -20000);
        Application.DoEvents();
        if (beforeSave is not null)
        {
            beforeSave(form);
            Application.DoEvents();
        }
        if (file is not null) Save(form, file);
        // Shown の中で閉じると、そのあとメッセージの処理が捨てたフォームにフォーカスを移そうとして例外になることがあるので、あとで閉じる
        form.BeginInvoke(form.Close);
    };
    Application.Run(form);
    form.Dispose();
}

// メニューは画面の外に出せないので、同じ描き方の部品を普通のウィンドウに縦に並べて描く（色と線の確認用。並び方は実物と少し違う）
// updateItem がないときは、オーバーレイの ≡ のメニューそのもの（OverlayForm.CreateMenu）。
// あるときは、新しい版を見つけたあとの通知領域のメニューの項目（金の文字）を確かめるための並び
void ShootMenu(string file, string? updateItem = null)
{
    using var overlay = new OverlayForm(new Bitmap(64, 64), new Rectangle(-20000, -20000, 640, 480), db, progress,
                                        new Settings { HelpShown = true }, renderMode: true);
    using var menu = updateItem is null ? overlay.CreateMenu() : new ContextMenuStrip();
    if (updateItem is not null)
    {
        menu.Items.Add("設定…");
        menu.Items.Add("進行度の設定…");
        var scale = new ToolStripMenuItem("表示の大きさ");
        scale.DropDownItems.Add(new ToolStripMenuItem("100%") { Checked = true });
        menu.Items.Add(scale);
        menu.Items.Add(new ToolStripMenuItem(updateItem) { ForeColor = Theme.Gold }); // TrayContext と同じ色
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("アプリを終了") { ForeColor = Theme.Warning });
        ThemedMenu.Apply(menu);
    }
    ShootStrip(file, menu, selected: 2); // 「表示の大きさ」を選んでいる状態
}

// メニューの部品を普通のウィンドウに縦に並べて描く。selected の項目を選んだ状態にする
void ShootStrip(string file, ContextMenuStrip menu, int selected)
{
    using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), FormBorderStyle = FormBorderStyle.None, BackColor = Color.Gray, Opacity = 0 };
    var strip = new ToolStrip
    {
        Renderer = menu.Renderer,
        LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow,
        GripStyle = ToolStripGripStyle.Hidden,
        Dock = DockStyle.None,
        AutoSize = true,
        Font = menu.Font,
        BackColor = menu.BackColor,
        ForeColor = menu.ForeColor,
        Padding = menu.Padding,
        Location = new Point(10, 10),
    };
    foreach (var item in menu.Items.Cast<ToolStripItem>().ToList()) strip.Items.Add(item);
    form.Controls.Add(strip);
    form.Shown += (_, _) =>
    {
        foreach (var item in strip.Items.Cast<ToolStripItem>()) { item.AutoSize = false; item.Width = 260; }
        strip.Items[selected].Select();
        form.ClientSize = new Size(strip.Width + 20, strip.Height + 20);
        Application.DoEvents();
        Save(form, file);
        form.Close();
    };
    Application.Run(form);
}

// オーバーレイ全体。仮の画面（夜空の色の地に、用語を含む文を描いたもの）と、描いた用語の位置のハイライト
// 索引の見出しの行（「章ごと」「種類ごと」）が、検索窓の行に隠れず、パネルの中に収まっているか。
// DrawToBitmap は重なった子の前後を正しく描かないので、画像では隠れて見えないことがある。位置で確かめる
void CheckIndexBar(OverlayForm overlay, string file, bool quiet = false)
{
    var panel = overlay.Panel;
    var header = panel.Controls.Cast<Control>().First(c => c.Dock == DockStyle.Top && c.Visible);
    foreach (var text in new[] { "章ごと", "種類ごと" })
    {
        var button = Descendants(panel).OfType<ThemedButton>().FirstOrDefault(b => b.Text == text);
        if (button is null || !button.Visible) { Console.WriteLine($"NG {file}: 「{text}」がない"); failures++; continue; }
        var r = panel.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
        var ok = r.Top >= header.Bottom && r.Left >= 0 && r.Right <= panel.ClientSize.Width && r.Bottom <= panel.ClientSize.Height && r.Width > 0;
        if (!ok) failures++;
        if (!ok || !quiet) Console.WriteLine($"{(ok ? "OK" : "NG")} {file}: 「{text}」 {r}（検索窓の行の下端 {header.Bottom}、パネルの幅 {panel.ClientSize.Width}）");
    }
}

// 案内の帯が、解説パネルの左の範囲に収まっているか（右の端がパネルの下に隠れないか）
void CheckStatusBand(OverlayForm overlay, string file, bool quiet = false)
{
    var r = overlay.StatusBounds;
    var area = overlay.ClientSize.Width - overlay.Panel.Width;
    var ok = r.Left >= 0 && r.Right <= area && r.Width > 0 && r.Bottom < overlay.ClientSize.Height;
    if (!ok) failures++;
    if (!ok || !quiet) Console.WriteLine($"{(ok ? "OK" : "NG")} {file}: 案内の帯 {r}（パネルの左の幅 {area}）");
}

void ShootOverlay(string? file, Settings settings, Action<OverlayForm>? action = null, Size? screen = null)
{
    var size = screen ?? new Size(3840, 2160); // 既定は 4K の画面（ウィンドウが開くモニターの表示倍率で、中身の大きさが決まる）
    var capture = new Bitmap(size.Width, size.Height);
    var highlights = new List<HsrLoreOverlay.Ocr.Highlight>();
    using (var g = Graphics.FromImage(capture))
    using (var back = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(Point.Empty, size), Color.FromArgb(46, 58, 86), Color.FromArgb(12, 14, 24), 90f))
    using (var font = new Font("Yu Gothic UI", 64, GraphicsUnit.Pixel))
    {
        g.FillRectangle(back, 0, 0, size.Width, size.Height);
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        var y = 1200;
        foreach (var term in overlayTerms)
        {
            var x = 360;
            foreach (var (text, isTerm) in new[] { ("ここに「", false), (term.Name, true), ("」についての文があります。", false) })
            {
                var textSize = TextRenderer.MeasureText(g, text, font, Size.Empty, flags);
                TextRenderer.DrawText(g, text, font, new Point(x, y), Color.FromArgb(235, 235, 240), flags);
                if (isTerm) highlights.Add(new HsrLoreOverlay.Ocr.Highlight(term, term.Name, term.Name.Length, new Rectangle(new Point(x, y), textSize)));
                x += textSize.Width;
            }
            y += 130;
        }
    }
    var form = new OverlayForm(capture, new Rectangle(new Point(-20000, -20000), size), db, progress, settings, renderMode: true);
    capture.Dispose(); // 表示用にコピーされる
    Shoot(file, form, f =>
    {
        var overlay = (OverlayForm)f;
        overlay.ShowOcrResult(new HsrLoreOverlay.Ocr.OcrRunResult(highlights, [], highlights.Count, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(120)));
        action?.Invoke(overlay);
    });
}

// 解説パネル。用語を開き、＜＞で navigate だけ段階を動かした状態。reveal なら「ネタバレを表示する」を押す。after はそのあとの操作
void ShootPanel(string file, int progress, DbTerm? term, int navigate = 0, bool reveal = false, Action<TermPanel>? after = null)
{
    if (term is null)
    {
        Console.WriteLine($"{file}: 当てはまる用語がDBにないので飛ばします");
        return;
    }
    using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), FormBorderStyle = FormBorderStyle.None, Opacity = 0, Size = new Size(800, 1200) };
    var panel = new TermPanel(db, progress, includeFuture: false) { Dock = DockStyle.Fill };
    form.Controls.Add(panel);
    form.Shown += (_, _) =>
    {
        panel.ApplyDpi(form.DeviceDpi, 1f, maxWidth: 2000);
        form.ClientSize = new Size(panel.Width, form.ClientSize.Height);
        panel.ShowTerm(term);
        if (navigate != 0) panel.Navigate(navigate);
        if (reveal)
        {
            Application.DoEvents();
            Descendants(panel).OfType<ThemedButton>().First(b => b.Text == "ネタバレを表示する").PerformClick();
        }
        Application.DoEvents();
        if (after is not null)
        {
            panel.ProgressAdvanceRequested += stage =>
            {
                Console.WriteLine($"{file}: 進行度を {db.Stages[stage].Id} に進めるところ");
                panel.SetProgress(stage); // オーバーレイが保存してから呼ぶもの
            };
            after(panel);
            Application.DoEvents();
        }
        Save(form, file);
        form.Close();
    };
    Application.Run(form);
}

// 検索窓に文字を入れた状態の解説パネル
// requestAdd なら、最後の行（追加の申請）を押したことにする
void ShootSearch(string file, int progress, string query, bool requestAdd = false)
{
    using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), FormBorderStyle = FormBorderStyle.None, Opacity = 0, Size = new Size(800, 700) };
    var panel = new TermPanel(db, progress, includeFuture: false) { Dock = DockStyle.Fill };
    form.Controls.Add(panel);
    form.Shown += (_, _) =>
    {
        panel.ApplyDpi(form.DeviceDpi, 1f, maxWidth: 2000);
        form.ClientSize = new Size(panel.Width, form.ClientSize.Height);
        Descendants(panel).OfType<TextBox>().First().Text = query;
        if (requestAdd)
        {
            // 申請の画面は開かない（当たらなかったときは、その旨を出すだけ）
            panel.RequestRequested += start => Console.WriteLine($"{file}: 申請の画面を開くところ（{start.Kind} {start.Name}）");
            typeof(TermPanel).GetMethod("RequestAdd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(panel, [query]);
        }
        Application.DoEvents();
        Save(form, file);
        form.Close();
    };
    Application.Run(form);
}

// 申請ページの URL（本文300字を2つ入れたときの長さと、3つの形の例）。Google フォームの番号は RequestForms.cs のもの（空なら10桁の仮の番号）
void PrintUrlLengths(DbTerm term)
{
    var text300 = string.Concat(Enumerable.Repeat("星核ハンターの一員で、運命の奴隷と呼ばれる。", 20))[..TermRequest.MaxTextLength];
    var request = new TermRequest
    {
        Kind = RequestKind.Edit,
        Name = term.Name,
        TermId = term.Id,
        Progress = db.Stages[progress],
        AllStages = db.Stages,
        Versions = TermRequest.VersionsText(db),
        Stage = db.Stages[progress],
        CurrentText = text300,
        NewText = text300,
        Reason = "理由をひとこと書いたとき",
        Note = "メモをひとこと書いたとき",
    };
    var formId = RequestForms.GoogleReady ? RequestForms.GoogleFormId : "1FAIpQLS" + new string('x', 48);
    var entries = RequestForms.GoogleReady
        ? RequestForms.GoogleEntries
        : RequestForms.GoogleEntries.Keys.ToDictionary(id => id, _ => "1234567890");
    var google = request.BuildGoogleUrl(formId, entries);
    Console.WriteLine($"URL の長さ（本文300字×2）: Google {google.Length} 字（{(RequestForms.GoogleReady ? "RequestForms.cs の番号" : "10桁の仮の番号")}。上限 {RequestForms.MaxUrlLength(RequestDestination.Google)} 字、今の送り先: {RequestForms.Destination}、送れるか: {RequestForms.Ready}）");
    // GitHub に切り替えたとき（ふつうの Issue の画面に題と本文を入れる）
    var full = request.BuildUrl(RequestDestination.GitHub, omitCurrentText: false);
    var ok = request.TryBuildUrl(RequestDestination.GitHub, out var github, out var omitted);
    Console.WriteLine($"                          GitHub（切り替えたとき）{full.Length} 字 → {github.Length} 字（今の本文を省いたか: {omitted}、上限 {RequestForms.MaxUrlLength(RequestDestination.GitHub)} 字に収まるか: {ok}）");

    // 3つの形の例（アプリが「申請」で開く URL と、読みやすいようエンコードを戻したもの）
    var shown = term.Stages.LastOrDefault(s => s.From <= progress);
    var examples = new[]
    {
        new TermRequest { Kind = RequestKind.Add, Name = "まだない用語", Progress = db.Stages[progress], AllStages = db.Stages, Versions = TermRequest.VersionsText(db),
                          Category = "分からない", Aliases = "別名その1\n別名その2", Description = "説明の試し。", Note = "# 見出しに見える行" },
        new TermRequest { Kind = RequestKind.Edit, Name = term.Name, TermId = term.Id, Progress = db.Stages[progress], AllStages = db.Stages, Versions = TermRequest.VersionsText(db),
                          Stage = shown is null ? db.Stages[progress] : db.Stages[shown.From], CurrentText = shown?.Text,
                          NewText = "直したあとの本文の試し。", Reason = "直す理由の試し。", Note = "メモの試し。" },
        new TermRequest { Kind = RequestKind.Stage, Name = term.Name, TermId = term.Id, Progress = db.Stages[progress], AllStages = db.Stages, Versions = TermRequest.VersionsText(db),
                          Target = "解説の段階", Which = "解説の2つめ", CurrentStage = db.Stages[progress], CorrectStage = db.Stages[0],
                          Where = "どこで出たかの試し。" },
        new TermRequest { Kind = RequestKind.Stage, Name = term.Name, TermId = term.Id, Progress = db.Stages[progress], AllStages = db.Stages, Versions = TermRequest.VersionsText(db),
                          Target = "別名", Which = "別名の試し", CurrentStage = db.Stages[progress], CorrectStage = db.Stages[0] },
        new TermRequest { Kind = RequestKind.Report, Name = term.Name, TermId = term.Id, Progress = db.Stages[progress], AllStages = db.Stages, Versions = TermRequest.VersionsText(db),
                          SeenStage = shown is null ? db.Stages[progress] : db.Stages[shown.From], Concern = "ネタバレだった", Detail = "くわしくの試し。", Note = "メモの試し。" },
    };
    foreach (var example in examples)
    {
        if (!RequestForms.Ready) break;
        var built = example.TryBuildUrl(RequestForms.Destination, out var url, out var cut);
        Console.WriteLine($"{example.Kind} の URL（{url.Length} 字、収まるか: {built}、今の本文を省いたか: {cut}）:\n{url}\n  エンコードを戻したもの: {Uri.UnescapeDataString(url)}");
    }
    var add = examples[0];
    Console.WriteLine("GitHub に切り替えたときの Issue の本文（追加の例）:\n" + add.GitHubBody());
    Console.WriteLine("GitHub に切り替えたときの Issue の本文（段階の直し・解説の段階の例。どれをは空）:\n" + examples[2].GitHubBody());
    var report = examples[4];
    Console.WriteLine($"気になる点の報告: 題 {report.Title}、申請の種類 {report.GoogleRequestType}、送れるか: {RequestForms.ReportReady}");
    Console.WriteLine("GitHub に切り替えたときの Issue の本文（報告の例）:\n" + report.GitHubBody());
}

// 履歴の動きを、オーバーレイの上で順に確かめる。a は関連の用語に b を持つ用語（どちらも進行度まで）
void CheckBackFlow(OverlayForm o, DbTerm a, DbTerm b)
{
    var p = o.Panel;
    string? shown = null;
    p.TermShown += id => shown = id;
    var backToA = $"＜ {a.Name}に戻る";
    const string BackToIndex = "＜ 用語の索引に戻る";

    // 関連 → 戻る（見ていた段階に戻る）
    o.OpenTerm(a);
    Application.DoEvents();
    Expect("戻る: 初めに開いた用語には、戻るのリンクがない", BackText(p) is null && !p.CanGoBack, BackText(p) ?? "なし");
    if (a.Stages.Count(s => s.From <= progress) >= 2) p.Navigate(-1); // 開いたときと違う段階にしておく
    var stageA = StageText(p);
    ClickLink(p, b.Name);
    Expect("戻る: 関連の用語に移ると「＜ Aに戻る」", shown == b.Id && BackText(p) == backToA, $"{shown}・{BackText(p)}");
    ClickLink(p, BackText(p) ?? "");
    Expect("戻る: 戻ると前の用語の、見ていた段階", shown == a.Id && StageText(p) == stageA, $"{shown}・{StageText(p)}（前は {stageA}）");
    Expect("戻る: 戻る操作は履歴に積まない", BackText(p) is null && !p.CanGoBack, BackText(p) ?? "なし");

    // 同じ用語を開き直しても積まない
    o.OpenTerm(a);
    Application.DoEvents();
    Expect("戻る: 同じ用語を開き直しても積まない", !p.CanGoBack, BackText(p) ?? "なし");

    // ← は段階の切り替えのまま、Alt+← で戻る
    ClickLink(p, b.Name);
    PressKey(o, Keys.Left);
    Expect("戻る: ← では戻らない", shown == b.Id && p.CanGoBack, shown ?? "なし");
    PressKey(o, Keys.Alt | Keys.Left);
    Expect("戻る: Alt+← で戻る", shown == a.Id && !p.CanGoBack, shown ?? "なし");

    // 用語を見ていて索引を開く → 索引から用語 → 関連 → 戻る2回（索引の並べ方と選んでいた用語を保つ）→ もう1回戻る
    p.OpenIndex();
    Application.DoEvents();
    Expect("戻る: 用語を見ていて索引を開くと、見出しの上に「＜ Aに戻る」", IndexShown(p) && BackText(p) == backToA, BackText(p) ?? "なし");
    ClickButton(p, "種類ごと");
    OpenIndexRow(p, a);
    Expect("戻る: 索引から開くと「＜ 用語の索引に戻る」", shown == a.Id && BackText(p) == BackToIndex, $"{shown}・{BackText(p)}");
    ClickLink(p, b.Name);
    Expect("戻る: 索引 → A → 関連の B で「＜ Aに戻る」", shown == b.Id && BackText(p) == backToA, $"{shown}・{BackText(p)}");
    ClickLink(p, BackText(p) ?? "");
    Expect("戻る: 1回戻ると A で「＜ 用語の索引に戻る」", shown == a.Id && BackText(p) == BackToIndex, $"{shown}・{BackText(p)}");
    ClickLink(p, BackText(p) ?? "");
    var byCategory = Descendants(p).OfType<ThemedButton>().FirstOrDefault(x => x.Text == "種類ごと")?.Checked == true;
    Expect("戻る: 2回戻ると索引（種類ごと・A を選んだまま）", IndexShown(p) && shown is null && byCategory && SelectedIndexTerm(p) == a.Id,
           $"索引 {IndexShown(p)}・種類ごと {byCategory}・選んでいる {SelectedIndexTerm(p)}");
    Expect("戻る: 索引の見出しの上は「＜ Aに戻る」", BackText(p) == backToA, BackText(p) ?? "なし");
    ClickLink(p, BackText(p) ?? "");
    Expect("戻る: 索引から戻ると、索引を開く前の用語", shown == a.Id && !p.CanGoBack, shown ?? "なし");

    // × で検索窓だけに戻すと消える
    ClickLink(p, b.Name);
    ClickClose(p);
    Expect("戻る: × で履歴が消える", shown is null && !p.CanGoBack, shown ?? "なし");
    o.OpenTerm(b);
    Application.DoEvents();
    Expect("戻る: × のあとに開いた用語には、戻るのリンクがない", BackText(p) is null, BackText(p) ?? "なし");
    ClickClose(p);

    // 索引 → 画面のハイライトで用語を開く（索引は閉じる）→ 戻ると索引
    p.OpenIndex();
    Application.DoEvents();
    Expect("戻る: 何も開いていないときに開いた索引には、戻るのリンクがない", IndexShown(p) && BackText(p) is null, BackText(p) ?? "なし");
    o.OpenTerm(a); // ハイライトのクリックと同じ入口
    Application.DoEvents();
    Expect("戻る: 索引からハイライトで開くと「＜ 用語の索引に戻る」", shown == a.Id && BackText(p) == BackToIndex, BackText(p) ?? "なし");
    PressKey(o, Keys.Alt | Keys.Left);
    Expect("戻る: Alt+← で索引に戻る", IndexShown(p) && shown is null && !p.CanGoBack, $"索引 {IndexShown(p)}");
    ClickClose(p);

    // 検索から開く・追加の申請で「もうあります」となって開く
    o.OpenTerm(a);
    p.Search(b.Name);
    Application.DoEvents();
    var results = (ListBox)typeof(TermPanel).GetField("_results", Flags)!.GetValue(p)!;
    var row = results.Items.Cast<object>().ToList().FindIndex(r => TermOfRow(r)?.Id == b.Id);
    if (row >= 0) typeof(TermPanel).GetMethod("OpenResult", Flags)!.Invoke(p, [row]);
    Application.DoEvents();
    Expect("戻る: 検索から開くと「＜ Aに戻る」", shown == b.Id && BackText(p) == backToA, $"{shown}・{BackText(p)}");
    typeof(TermPanel).GetMethod("RequestAdd", Flags)!.Invoke(p, [a.Name]);
    Application.DoEvents();
    Expect("戻る: 追加の申請で「もうあります」となって開くと「＜ Bに戻る」", shown == a.Id && BackText(p) == $"＜ {b.Name}に戻る", $"{shown}・{BackText(p)}");
    ClickClose(p);

    // 20件まで（古いものから捨てる）
    var many = db.Terms.Take(25).ToList();
    foreach (var term in many) o.OpenTerm(term);
    Application.DoEvents();
    var backs = 0;
    while (p.CanGoBack && backs < 100)
    {
        p.GoBack();
        backs++;
    }
    Application.DoEvents();
    var expectedBacks = Math.Min(20, many.Count - 1);
    Expect("戻る: 履歴は20件まで", backs == expectedBacks && shown == many[many.Count - 1 - expectedBacks].Id, $"{many.Count} 件開いて {backs} 回戻れた");
    ClickClose(p);
}

void Expect(string label, bool ok, string detail)
{
    if (!ok) failures++;
    Console.WriteLine($"{(ok ? "OK" : "NG")} {label}（{detail}）");
}

// 見えている「＜ 〇〇に戻る」の文（なければ null）
static string? BackText(Control parent) =>
    Descendants(parent).OfType<LinkLabel>().FirstOrDefault(l => l.Visible && l.Text.StartsWith("＜ "))?.Text;

// 見えている「段階 N / M」の文（なければ null）
static string? StageText(Control parent) =>
    Descendants(parent).OfType<Label>().FirstOrDefault(l => l.Visible && l.Text.StartsWith("段階 "))?.Text;

static bool HasButton(Control parent, string text) =>
    Descendants(parent).OfType<ThemedButton>().Any(b => b.Visible && b.Text == text);

static bool IndexShown(Control parent) =>
    Descendants(parent).OfType<Label>().Any(l => l.Visible && l.Text.StartsWith("用語の索引（"));

// 索引の一覧の行（private な record）の用語
static DbTerm? TermOfRow(object? row) => row?.GetType().GetProperty("Term")?.GetValue(row) as DbTerm;

static string? SelectedIndexTerm(Control parent) =>
    TermOfRow(Descendants(parent).OfType<ListBox>().FirstOrDefault(l => l.Visible)?.SelectedItem)?.Id;

// 索引の一覧から、その用語の行を開く（一覧のクリックと同じ処理）
static void OpenIndexRow(TermPanel panel, DbTerm term)
{
    var list = Descendants(panel).OfType<ListBox>().First(l => l.Visible);
    var row = list.Items.Cast<object>().ToList().FindIndex(r => TermOfRow(r)?.Id == term.Id);
    list.SelectedIndex = row;
    typeof(TermPanel).GetMethod("OpenIndexItem", Flags)!.Invoke(panel, [row]);
    Application.DoEvents();
}

// 見えているリンクを押す（押したあとの切り替えは BeginInvoke なので、処理を回す）
static void ClickLink(Control parent, string text)
{
    var link = Descendants(parent).OfType<LinkLabel>().FirstOrDefault(l => l.Visible && l.Text == text)
               ?? throw new InvalidOperationException($"リンク「{text}」が見えていません");
    typeof(LinkLabel).GetMethod("OnLinkClicked", Flags)!.Invoke(link, [new LinkLabelLinkClickedEventArgs(link.Links[0])]);
    Application.DoEvents();
}

// 解説パネルの × を押す
static void ClickClose(TermPanel panel)
{
    var close = Descendants(panel).OfType<Label>().First(l => l.Text == "");
    typeof(Control).GetMethod("OnClick", Flags)!.Invoke(close, [EventArgs.Empty]);
    Application.DoEvents();
}

// オーバーレイにキーを押したことにする（ProcessCmdKey に渡す）
static void PressKey(OverlayForm overlay, Keys keys)
{
    typeof(OverlayForm).GetMethod("ProcessCmdKey", Flags)!.Invoke(overlay, [new Message(), keys]);
    Application.DoEvents();
}

// 画面の中の、その文字のボタンを押す
static void ClickButton(Control parent, string text) =>
    Descendants(parent).OfType<ThemedButton>().First(b => b.Text == text).PerformClick();

static IEnumerable<Control> Descendants(Control parent) =>
    parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
