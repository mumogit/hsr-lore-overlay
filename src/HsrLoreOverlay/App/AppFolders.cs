using System.Diagnostics;

namespace HsrLoreOverlay.App;

/// <summary>
/// アプリのフォルダーをエクスプローラーで開く（設定画面の「その他…」）。
/// </summary>
internal static class AppFolders
{
    /// <summary>エラーログのフォルダー（%LOCALAPPDATA%\HsrLoreOverlay）を開く。</summary>
    public static void OpenLogFolder() => OpenFolder(AppPaths.LocalDir);

    /// <summary>設定のフォルダー（%APPDATA%\HsrLoreOverlay）を開く。</summary>
    public static void OpenSettingsFolder() => OpenFolder(AppPaths.SettingsDir);

    private static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        OpenUrl(dir);
    }

    private static void OpenUrl(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ErrorLog.Write($"開けませんでした（{target}）", ex);
        }
    }
}
