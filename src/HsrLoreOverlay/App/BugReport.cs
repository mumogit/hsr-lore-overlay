using System.ComponentModel;
using System.Diagnostics;
using HsrLoreOverlay.Db;
using HsrLoreOverlay.Ui;

namespace HsrLoreOverlay.App;

/// <summary>
/// 不具合の報告。アプリのリポジトリの不具合の報告の Issue のフォーム（.github/ISSUE_TEMPLATE/bug.yml）を、題と版の情報を入れて既定のブラウザで開く。
/// 入口はオーバーレイの ≡ のメニュー。設定画面からも同じものを呼ぶ（<see cref="Open"/>）。
/// 送るのは版の情報だけで、画像・名前・メールアドレスは入れない。リポジトリを公開するまでは 404 になる。
/// </summary>
internal static class BugReport
{
    /// <summary>アプリのリポジトリの、Issue を立てるページ。後ろに ?template=…&amp;title=…&amp;（欄の id）=… を付ける。</summary>
    public const string NewIssueUrl = "https://github.com/mumogit/hsr-lore-overlay/issues/new";

    /// <summary>不具合の報告の Issue のフォーム（.github/ISSUE_TEMPLATE/bug.yml）。</summary>
    public const string Template = "bug.yml";

    public const string Title = "不具合: ";

    /// <summary>
    /// フォームの欄に入れる中身（欄の id と値）。id は bug.yml と同じにする。
    /// 起きたこと・手順・期待した動きは開拓者が書く（手順の「1. 2. 3.」はフォームの既定の値）。
    /// スクリーンショットを添付しない注意は、フォームの最初に書いてある。
    /// </summary>
    public static IReadOnlyList<(string Id, string Value)> Fields(TermDb db) =>
    [
        ("app_version", AppInfo.Version),
        ("db_version", $"{db.Version}（{SourceText(db.Source)}）"),
        ("windows", WindowsVersion()),
    ];

    /// <summary>フォームを開く URL（題と版の情報を入れたもの）。</summary>
    public static string Url(TermDb db) =>
        $"{NewIssueUrl}?template={Template}&title={Uri.EscapeDataString(Title)}"
        + string.Concat(Fields(db).Select(f => $"&{f.Id}={Uri.EscapeDataString(f.Value)}"));

    /// <summary>
    /// 雛形を入れた Issue のページを既定のブラウザで開く。開けなければ URL をクリップボードに写して知らせる。
    /// オーバーレイから呼ぶときは、ブラウザが前に出てオーバーレイは閉じる。
    /// </summary>
    public static void Open(TermDb db)
    {
        var url = Url(db);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ErrorLog.Write("不具合の報告のページを開けませんでした", ex);
            var copied = false;
            try
            {
                Clipboard.SetText(url);
                copied = true;
            }
            catch (Exception clip) when (clip is System.Runtime.InteropServices.ExternalException or ThreadStateException)
            {
                ErrorLog.Write("不具合の報告のページの URL をクリップボードに写せませんでした", clip);
            }
            MessageDialog.Show("ブラウザを開けませんでした",
                copied ? "報告のページの URL をクリップボードに写しました。\nブラウザのアドレス欄に貼り付けて開いてください。" : ex.Message,
                warning: true);
        }
    }

    private static string SourceText(DbSource source) => source switch
    {
        DbSource.Bundled => "同梱",
        DbSource.Downloaded => "自動更新で取得",
        _ => "ファイルを指定",
    };

    /// <summary>例: Windows 11（10.0.26100）。ビルド番号 22000 からが Windows 11。</summary>
    private static string WindowsVersion()
    {
        var v = Environment.OSVersion.Version;
        var name = v.Major == 10 && v.Build >= 22000 ? "Windows 11" : v.Major == 10 ? "Windows 10" : "Windows";
        var bits = Environment.Is64BitOperatingSystem ? "64ビット" : "32ビット";
        return $"{name}（{v.Major}.{v.Minor}.{v.Build}、{bits}）";
    }
}
