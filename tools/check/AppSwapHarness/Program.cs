// 1ファイルの exe での差し替えの試しの、動かされる側（tools/check/AppSwapCheck が発行して使う。単独では使わない）。
// 使い方: AppSwapHarness.exe <場面> <作業フォルダー> <配信のフォルダー>
//   前の版の役: 本物の AppUpdater と UpdateDialog（画面の外に、見えないように開く）で、取得から差し替え・新しい版の起動までを行い、
//              起きたことを <作業フォルダー>\report.txt に「名前=値」で書く。ログは <作業フォルダー>\error.log
//   新しい版の役（--after-update が付いたとき）: 起動されたことと起動オプションを <作業フォルダー>\started.txt に書いて終わる
// 場面:
//   start       ふつうに更新する（差し替えて、新しい版を起動して閉じる）
//   start-fails 差し替えたあと、新しい版の起動の代わりに、まだ使っていないアセンブリ（System.Xml）を読む。
//               1ファイルの exe では読めずに FileNotFoundException になる。元に戻し、失敗を出し、閉じられることを見る。
//               元に戻したあとは、まだ使っていない別のアセンブリ（System.Web.HttpUtility）を読めることも見る
using System.ComponentModel;
using System.Runtime.CompilerServices;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Ui;

internal static class Harness
{
    private static string _work = "";

    private static void Report(string name, object? value) =>
        File.AppendAllText(Path.Combine(_work, "report.txt"), $"{name}={value?.ToString()?.ReplaceLineEndings(" / ")}{Environment.NewLine}");

    [STAThread]
    private static int Main(string[] args)
    {
        var scenario = args[0];
        _work = args[1];
        var source = args[2];
        if (args.Contains(HsrLoreOverlay.Program.AfterUpdateOption))
        {
            // AppSwapCheck は started.txt ができたらすぐに読む。書いている途中で読まれないように、別の名前で書き終えてから名前を変える
            var started = Path.Combine(_work, "started.txt");
            File.WriteAllLines(started + ".tmp", args);
            File.Move(started + ".tmp", started);
            return 0;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // アプリの Program.ReportFatal の代わり（画面には出さず、記録する）
        Application.ThreadException += (_, e) =>
        {
            ErrorLog.Write("予期しないエラー", e.Exception);
            Report("fatal", $"{e.Exception.GetType().FullName}: {ErrorLog.Summary(e.Exception)}");
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report("fatal", e.ExceptionObject);

        ErrorLog.FilePath = Path.Combine(_work, "error.log");
        var appDir = Path.GetDirectoryName(Environment.ProcessPath)!;
        Report("scenario", scenario);

        var check = AppUpdater.Check(source, "1.0.0");
        Report("check", check.Status);
        if (check.Manifest is null)
        {
            Report("check-message", check.Message);
            return 2;
        }

        // Main では System.Diagnostics.Process の型を使わない（JIT のときに読み込んでしまい、試しにならない）
        if (scenario == "start-fails") SetUpStartFails();

        using var dialog = new UpdateDialog(check.Manifest, source, appDir, Path.Combine(_work, "update")) { Opacity = 0, ShowInTaskbar = false };
        dialog.Shown += (_, _) =>
        {
            dialog.Location = new Point(-20000, -20000);
            dialog.StartForCheck();
        };

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var failedSeen = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        timer.Tick += (_, _) =>
        {
            if (!failedSeen && !dialog.IsWorkingForCheck && dialog.StatusForCheck.StartsWith("更新できませんでした"))
            {
                failedSeen = true;
                Report("failed-shown", dialog.StatusForCheck);
                // 元に戻したので、まだ使っていないアセンブリはまた読めるはず（読み損ねた System.Xml は、このプロセスでは読めないまま。
                // ランタイムが失敗を覚えているため。そこで、別のアセンブリで見る）
                try
                {
                    UseAnotherUnusedAssembly();
                    Report("load-after-rollback", "OK");
                }
                catch (Exception ex)
                {
                    Report("load-after-rollback", ErrorLog.Summary(ex));
                }
                dialog.DialogResult = DialogResult.Cancel; // 「閉じる」と同じ
                return;
            }
            if (watch.Elapsed > TimeSpan.FromSeconds(60))
            {
                // 止まった。閉じられないことがあるので、記録して終わる
                Report("timeout", $"worker={(dialog.IsWorkingForCheck ? "残っている" : "なし")} status={dialog.StatusForCheck}");
                Environment.Exit(4);
            }
        };
        timer.Start();
        var result = dialog.ShowDialog();
        timer.Stop();
        Report("result", result);
        Report("worker-after-close", dialog.IsWorkingForCheck ? "残っている" : "なし");
        return 0; // Main から戻って終わる道も、差し替えたあとに通す
    }

    // 差し替えたあとに初めて使う型（アプリでは使わない System.Xml）。別のメソッドにして、呼んだときに JIT させる
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseUnusedAssembly() => new System.Xml.XmlDocument().LoadXml("<a/>");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetUpStartFails() => AppUpdater.StartOverride = _ => StartWithUnusedAssembly();

    // 元に戻したあとに初めて使う型（アプリでは使わない System.Web.HttpUtility）
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseAnotherUnusedAssembly() => System.Web.HttpUtility.HtmlEncode("<a>");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static System.Diagnostics.Process? StartWithUnusedAssembly()
    {
        UseUnusedAssembly(); // 1ファイルの exe で差し替えたあとなら、ここで FileNotFoundException
        throw new Win32Exception(193, "System.Xml を読めてしまいました（exe の中の位置がずれていない）");
    }
}
