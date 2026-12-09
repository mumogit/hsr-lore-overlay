namespace HsrLoreOverlay.App;

/// <summary>
/// 設定とデータをまとめて消す（設定画面の「その他…」→「設定とデータを消す…」）。
/// 設定のフォルダー（%APPDATA%\HsrLoreOverlay）、用語DBとログのフォルダー（%LOCALAPPDATA%\HsrLoreOverlay）、
/// Windows の起動時に開始する設定（Run の値）を消す。exe を置いたフォルダーは消さない（開拓者が手で消す）。
/// 消したあとはログを書かない（書くとフォルダーができ直すため）。消せなかったものは戻り値で知らせる。
/// </summary>
internal static class DataCleaner
{
    /// <summary>本番で消すフォルダー。</summary>
    public static string[] DefaultDirs => [AppPaths.SettingsDir, AppPaths.LocalDir];

    /// <summary>消す。消せなかったもの（場所と理由）の一覧を返す（すべて消せたら空）。</summary>
    public static List<string> DeleteAll(IEnumerable<string> dirs)
    {
        var failures = new List<string>();
        if (StartupRegistration.Disable(log: false) is { } runError) failures.Add($"Windows の起動時に開始する設定: {runError.Message}");
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            Exception? last = null;
            // ログをほかのものが開いている瞬間などに当たったときのため、少し待って何度か試す
            for (var i = 0; i < 3; i++)
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                    last = null;
                    break;
                }
                catch (DirectoryNotFoundException)
                {
                    last = null;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    last = ex;
                    Thread.Sleep(200);
                }
            }
            if (last is not null) failures.Add($"{dir}: {last.Message}");
        }
        return failures;
    }
}
