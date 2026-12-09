namespace HsrLoreOverlay.App;

/// <summary>
/// 画面に出すアプリの名前（要件定義の7章）。公式と誤認させないよう、名前だけが出るところでは「（非公式）」を添える。
/// 設定・ログの置き場所のフォルダー名（AppPaths.AppName）や exe のファイル名とは別のもの。そちらは変えると今の設定が読めなくなるので変えない。
/// exe のファイルの情報（製品名・説明）は HsrLoreOverlay.csproj に同じ名前を書いている。
/// </summary>
internal static class AppInfo
{
    public const string DisplayName = "HSR Lore Overlay";

    /// <summary>通知領域のアイコンの名前、起動の通知など、アプリの名前が単独で出るところで使う。</summary>
    public const string DisplayNameUnofficial = DisplayName + "（非公式）";

    /// <summary>アプリの版（例: 1.0.0）。用語の申請に添える。</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var assembly = typeof(AppInfo).Assembly;
        var info = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        // 「1.0.0+コミットのハッシュ」の + より後は省く
        var version = info?.Split('+')[0];
        return string.IsNullOrEmpty(version) ? assembly.GetName().Version?.ToString(3) ?? "?" : version;
    }
}
