using System.Security;
using Microsoft.Win32;

namespace HsrLoreOverlay.App;

/// <summary>
/// Windows の起動時に開始する設定（2026-12-09 に足した。既定はオフ）。
/// HKCU の Run に、exe のパスを --startup 付きで書く。設定の正は Run の値そのもの（settings.json には持たない）。
/// --startup で起動したときは、起動時のネタバレの注意と起動時の通知を出さない。
/// </summary>
internal static class StartupRegistration
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Run に書く値の名前（確認用の道具は、ユーザーの値に触れないよう差し替える）。</summary>
    public static string ValueName { get; set; } = AppPaths.AppName;

    /// <summary>Windows の起動時に開始したときに付ける起動オプション。</summary>
    public const string Option = "--startup";

    /// <summary>Run に書く文（exe のパスを引用符で囲み、--startup を付ける）。</summary>
    public static string CommandFor(string exePath) => $"\"{exePath}\" {Option}";

    /// <summary>Run に書いてある値（なければ null。読めなければ null でログに残す）。</summary>
    public static string? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            ErrorLog.Write("Windows の起動時に開始する設定を読めませんでした", ex);
            return null;
        }
    }

    public static bool IsEnabled => Read() is not null;

    /// <summary>Run に書く（オン）。失敗したらログに書いて例外を返す（成功したら null）。</summary>
    public static Exception? Enable(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            key.SetValue(ValueName, CommandFor(exePath), RegistryValueKind.String);
            return null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            ErrorLog.Write("Windows の起動時に開始する設定を書けませんでした", ex);
            return ex;
        }
    }

    /// <summary>Run から消す（オフ）。もともとなければ何もしない。失敗したら例外を返す（成功したら null）。log が false ならログにも書かない（設定とデータを消したあと）。</summary>
    public static Exception? Disable(bool log = true)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return null;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            if (log) ErrorLog.Write("Windows の起動時に開始する設定を消せませんでした", ex);
            return ex;
        }
    }

    /// <summary>
    /// オンのとき、Run のパスが今の exe と違えば書き直す（フォルダーを動かしたとき）。起動のたびに1回だけ呼ぶ。
    /// 書き直したら true。
    /// </summary>
    public static bool Refresh(string exePath)
    {
        var current = Read();
        var expected = CommandFor(exePath);
        if (current is null || string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)) return false;
        if (Enable(exePath) is not null) return false;
        ErrorLog.Write($"Windows の起動時に開始する設定を、今の exe に書き直しました（前: {current}）");
        return true;
    }

    private static bool IsExpected(Exception ex) => ex is SecurityException or UnauthorizedAccessException or IOException;
}
