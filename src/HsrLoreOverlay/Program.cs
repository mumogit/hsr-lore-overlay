using System.Drawing.Imaging;
using System.Text;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Ocr;
using HsrLoreOverlay.Ui;

namespace HsrLoreOverlay;

internal static class Program
{
    private const string Usage = """
        使い方: HsrLoreOverlay [オプション]

        通常はオプションなしで起動します（通知領域に常駐し、Alt+D で呼び出します）。
        次のオプションは動作確認用です。

        --db <ファイル>
            用語DBのJSON（既定: 自動更新で取得したもの。それより exe に埋め込んだもののほうが
            新しいときや、取得していないときは、埋め込んだもの）。指定したときは自動更新しない
        --db-update-url <URL またはフォルダー>
            用語DBの自動更新の取得先を変える。その中の manifest-v1.json と DB本体を読む
        --app-update-url <URL またはフォルダー>
            アプリの新しい版の取得先を変える。その中の app-manifest-v1.json と zip を読む
        --startup
            Windows の起動時に開始したときに付く（設定の「Windows の起動時に開始する」が Run に書く）。
            ネタバレの注意と起動時の通知を出さない。すでに起動していれば、何も聞かずに終わる
        --progress <段階id>
            進行度を一時的に変える（設定は保存しない）
        --image <画像>
            画面の代わりに画像を使う。起動するとすぐ開く
        --render <出力.png>
            --image の画像を読み取り、オーバーレイを画像に書き出して終了する（起動時のネタバレの注意は出さない）
        --select <用語id>
            --render のとき、この用語の解説パネルを開いた状態で書き出す
        --ui-scale <倍率>
            --render のとき、表示の大きさを変える（例: 1.5。設定は保存しない）
        --drag <x,y,幅,高さ>
            --render のとき、画像のこの範囲（画像の座標）をドラッグで囲んで離した状態を書き出す。
            囲んでいる途中の画面は <出力>-drag.png に書き出す
        """;

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => ReportFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportFatal(e.ExceptionObject as Exception);

        string? dbPath = null, dbUpdateUrl = null, appUpdateUrl = null, progressId = null, image = null, render = null, select = null;
        var afterUpdate = false;
        var atWindowsStartup = false;
        double? uiScale = null;
        Rectangle? drag = null;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{arg} の値がありません");
                switch (arg)
                {
                    case "--db": dbPath = Value(); break;
                    case "--db-update-url": dbUpdateUrl = DbUpdater.NormalizeSource(Value()); break;
                    case "--app-update-url": appUpdateUrl = DbUpdater.NormalizeSource(Value(), AppUpdater.ManifestName); break;
                    case AfterUpdateOption: afterUpdate = true; break; // 更新のあと、前の版が付ける（使い方には載せない）
                    case StartupRegistration.Option: atWindowsStartup = true; break;
                    case "--progress": progressId = Value(); break;
                    case "--image": image = Value(); break;
                    case "--render": render = Value(); break;
                    case "--select": select = Value(); break;
                    case "--ui-scale":
                        var text = Value();
                        uiScale = double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)
                                  && v >= Settings.MinUiScale && v <= Settings.MaxUiScale
                            ? v
                            : throw new ArgumentException($"--ui-scale は {Settings.MinUiScale}〜{Settings.MaxUiScale} の数で指定してください: {text}");
                        break;
                    case "--drag":
                        var parts = Value().Split(',');
                        drag = parts.Length == 4 && parts.All(p => int.TryParse(p, out _)) && int.Parse(parts[2]) > 0 && int.Parse(parts[3]) > 0
                            ? new Rectangle(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]), int.Parse(parts[3]))
                            : throw new ArgumentException($"--drag は x,y,幅,高さ の4つの整数で指定してください: {string.Join(',', parts)}");
                        break;
                    case "-h" or "--help":
                        MessageDialog.Show("使い方", Usage, center: false);
                        return 0;
                    default: throw new ArgumentException($"知らないオプションです: {arg}");
                }
            }
            if (render is not null && image is null) throw new ArgumentException("--render には --image が必要です");
            if (uiScale is not null && render is null) throw new ArgumentException("--ui-scale は --render と一緒に使います");
            if (drag is not null && render is null) throw new ArgumentException("--drag は --render と一緒に使います");
        }
        catch (ArgumentException ex)
        {
            MessageDialog.Show("起動オプションの誤り", $"{ex.Message}\n\n{Usage}", warning: true, center: false);
            return 2;
        }

        TermDb db;
        try
        {
            db = dbPath is null ? DbUpdater.LoadForStartup(AppPaths.DbDir) : TermDb.Load(dbPath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageDialog.Show("用語DBを読めませんでした", ex.Message, warning: true);
            return 1;
        }

        var settings = Settings.Load();
        if (uiScale is not null) settings.UiScale = uiScale.Value; // --render のときだけ（保存しない）
        var progress = db.StageIndexOf(progressId ?? settings.ProgressStageId);
        if (progressId is not null && progress < 0)
        {
            MessageDialog.Show("起動オプションの誤り", $"段階「{progressId}」は用語DBにありません。", warning: true);
            return 2;
        }

        if (render is not null) return RenderToFile(db, settings, Math.Max(progress, 0), image!, render, select, drag);

        // 更新のあとは、前の版が終わるのを少し待つ
        using var instance = SingleInstance.TryAcquire(afterUpdate ? TimeSpan.FromSeconds(15) : TimeSpan.Zero);
        if (instance is null)
        {
            if (atWindowsStartup) return 0; // サインインのときにすでに起動していた。何も聞かない
            var exit = MessageDialog.Confirm("すでに起動しています",
                $"{AppInfo.DisplayName} は通知領域に常駐中です。\n終了しますか？", "終了する", "そのまま使う");
            if (exit && !SingleInstance.RequestExit())
            {
                MessageDialog.Show("終了できませんでした", "通知領域のアイコンを右クリックして「終了」を選んでください。", warning: true);
            }
            return 0;
        }

        // 起動するたびに、ネタバレの注意を出す（最初の起動では進行度の登録の前）。「終了する」なら常駐しない。
        // 更新のあとの起動では出さない（直前に前の版で見ているため）
        // Windows の起動時に開始したときも出さない（サインインのたびに聞かれないように）
        if (afterUpdate) AppUpdater.CleanUp(Path.GetDirectoryName(Environment.ProcessPath)!, AppUpdater.UpdateDir, attempts: 10);
        else if (!atWindowsStartup && !StartupWarning.Confirm()) return 0;

        // Windows の起動時に開始する設定がオンなら、Run のパスを今の exe に合わせる（フォルダーを動かしたとき）
        if (AppUpdater.IsInstalledExe) StartupRegistration.Refresh(Environment.ProcessPath!);

        // --db を指定したときは自動更新しない（設定で止めているかは、確かめる直前に見る）
        var dbUpdateSource = dbPath is null ? dbUpdateUrl ?? DbUpdater.DefaultSource : null;
        // アプリの更新は、配布用の exe で動かしているときだけ（dotnet run やビルドの出力では、差し替える exe がない）
        var appUpdateSource = AppUpdater.IsInstalledExe ? appUpdateUrl ?? AppUpdater.DefaultSource : null;
        var tray = new TrayContext(settings, db, progress, image, dbUpdateSource, appUpdateSource, afterUpdate, atWindowsStartup);
        instance.OnExitRequested(tray.ExitThread);
        Application.Run(tray);
        return 0;
    }

    /// <summary>
    /// 動作確認用: 画像を読み取ってオーバーレイを描き、PNGに書き出す。
    /// 読み取り結果は同じ名前の .txt にも書く。ウィンドウは画面外に開く。
    /// </summary>
    private static int RenderToFile(TermDb db, Settings settings, int progress, string imagePath, string outPath, string? selectId, Rectangle? drag)
    {
        var exitCode = 1;
        using var capture = ScreenCapture.LoadImage(imagePath);
        var bounds = new Rectangle(-capture.Width * 2 - 1000, -capture.Height * 2 - 1000, capture.Width, capture.Height);
        using var form = new OverlayForm(capture, bounds, db, progress, settings, renderMode: true);
        var ocr = new OcrService("ja");

        form.Shown += async (_, _) =>
        {
            try
            {
                var result = await ocr.RunAsync(capture, TermMatcher.BuildIndex(db, progress));
                form.ShowOcrResult(result);
                if (selectId is not null)
                {
                    form.OpenTerm(db.Find(selectId) ?? throw new ArgumentException($"用語「{selectId}」は用語DBにありません"));
                }
                string? dragText = null;
                if (drag is { } rect)
                {
                    form.BeginDragForRender(rect);
                    Application.DoEvents();
                    var dragPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath))!, Path.GetFileNameWithoutExtension(outPath) + "-drag.png");
                    Save(form, dragPath);
                    dragText = form.EndDragForRender();
                }
                Application.DoEvents();
                Save(form, outPath);

                var report = new StringBuilder();
                report.AppendLine($"画像: {imagePath}（{capture.Width}x{capture.Height}）");
                report.AppendLine($"進行度: {db.Stages[progress].Label}まで");
                report.AppendLine($"時間: 前処理 {result.PrepareTime.TotalMilliseconds:F0} ms, OCR {result.OcrTime.TotalMilliseconds:F0} ms, 合計 {result.TotalTime.TotalMilliseconds:F0} ms（{result.LineCount} 行）");
                if (drag is not null) report.AppendLine($"囲んだ文字: {(dragText is { Length: > 0 } ? dragText : "（なし）")}");
                report.AppendLine($"一致: {result.Highlights.Count} 箇所");
                foreach (var h in result.Highlights)
                {
                    report.AppendLine($"  {h.Term.Name}" + (h.SurfaceText != h.Term.Name ? $"（{h.SurfaceText}）" : "") + $" @ {h.Box.X},{h.Box.Y},{h.Box.Width}x{h.Box.Height}");
                }
                File.WriteAllText(Path.ChangeExtension(outPath, ".txt"), report.ToString(), new UTF8Encoding(false));
                Console.Out.Write(report);
                exitCode = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                File.WriteAllText(Path.ChangeExtension(outPath, ".txt"), ex.ToString(), new UTF8Encoding(false));
            }
            finally
            {
                form.Close();
            }
        };

        Application.Run(form);
        return exitCode;

        static void Save(Form form, string path)
        {
            using var bmp = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
            bmp.Save(path, ImageFormat.Png);
        }
    }

    /// <summary>更新のあと、前の版が新しい版を起動するときに付けるオプション。</summary>
    internal const string AfterUpdateOption = "--after-update";

    private static void ReportFatal(Exception? ex)
    {
        ErrorLog.Write("予期しないエラー", ex);
        var message = $"{ErrorLog.Summary(ex)}\n\n詳細: {ErrorLog.FilePath}";
        try
        {
            // 自前のダイアログは、画面の処理をするスレッド（STA）でだけ出す。それ以外や、出せなかったときは標準のものにする
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                MessageDialog.Show("予期しないエラーが発生しました", message, warning: true, center: false);
                return;
            }
        }
        catch (Exception)
        {
            // 下の標準のダイアログで知らせる
        }
        MessageBox.Show($"予期しないエラーが発生しました。\n{message}", AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
