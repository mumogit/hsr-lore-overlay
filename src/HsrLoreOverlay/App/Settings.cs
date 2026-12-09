using System.Text.Json;

namespace HsrLoreOverlay.App;

internal static class AppPaths
{
    public const string AppName = "HsrLoreOverlay";

    /// <summary>設定（%APPDATA%\HsrLoreOverlay）</summary>
    public static string SettingsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppName);

    /// <summary>ログなど（%LOCALAPPDATA%\HsrLoreOverlay）</summary>
    public static string LocalDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    public static string SettingsFile => Path.Combine(SettingsDir, "settings.json");

    /// <summary>自動更新で取得した用語DB（%LOCALAPPDATA%\HsrLoreOverlay\db）</summary>
    public static string DbDir => Path.Combine(LocalDir, "db");
}

/// <summary>ユーザー設定（settings.json）。</summary>
internal sealed class Settings
{
    /// <summary>クリア済みの最新の段階（用語DBの stages の id）。未設定なら初回に聞く。</summary>
    public string? ProgressStageId { get; set; }

    /// <summary>呼び出しのホットキー（例: "Alt+D"、"Ctrl+Shift+F1"）。</summary>
    public string Hotkey { get; set; } = "Alt+D";

    /// <summary>手前が崩壊：スターレイルのウィンドウのときだけ、ホットキーで取り込む（既定はオン）。</summary>
    public bool HotkeyOnlyInGame { get; set; } = true;

    /// <summary>進行度より後に初登場する用語も、検索候補や関連用語に出す。</summary>
    public bool SearchIncludesFutureTerms { get; set; }

    /// <summary>起動したときに、新しい版の用語DBを確かめて取得する。</summary>
    public bool AutoUpdateDb { get; set; } = true;

    /// <summary>起動したときに、アプリの新しい版を確かめる（用語DBの自動更新とは別。既定はオン）。</summary>
    public bool CheckAppUpdate { get; set; } = true;

    /// <summary>
    /// 自動更新で用語DBが新しくなったときに増えた用語。次に開いたオーバーレイの案内の帯に1回だけ出し、
    /// 設定画面の版の行にも出す。数えるのは、出すときの進行度までの用語だけ（ネタバレを避けるため、id を全部持っておく）。
    /// </summary>
    public DbAddedTerms? DbAdded { get; set; }

    public const double MinUiScale = 0.5;
    public const double MaxUiScale = 3.0;

    /// <summary>メニュー・設定画面・キー操作で選べる表示の大きさ。</summary>
    public static readonly double[] UiScalePresets = [0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0];

    /// <summary>オーバーレイの文字やパネルの大きさ（1 = Windowsの表示倍率どおり）。</summary>
    public double UiScale
    {
        get;
        set => field = double.IsFinite(value) ? Math.Clamp(value, MinUiScale, MaxUiScale) : 1.0;
    } = 1.0;

    /// <summary>メニューで選べるハイライトの濃さ（控えめ・標準・強め）。</summary>
    public static readonly double[] HighlightPresets = [0.5, 1.0, 1.6];

    /// <summary>ハイライトの濃さ（1 = 標準。塗りと枠の濃さに掛ける）。</summary>
    public double HighlightStrength
    {
        get;
        set => field = double.IsFinite(value) ? Math.Clamp(value, HighlightPresets[0], HighlightPresets[^1]) : 1.0;
    } = 1.0;

    /// <summary>使い方の説明を、最初に1回出し終えた。</summary>
    public bool HelpShown { get; set; }

    /// <summary>最近解説を開いた用語の id（新しい順、<see cref="MaxRecentTerms"/> 件まで）。検索窓が空のときに出す。</summary>
    public List<string> RecentTermIds
    {
        get;
        set => field = value ?? [];
    } = [];

    public const int MaxRecentTerms = 5;

    /// <summary>最近見た用語の先頭に id を入れる（同じ id は前のものを消す）。変わったら true。</summary>
    public bool AddRecentTerm(string id)
    {
        if (RecentTermIds.Count > 0 && RecentTermIds[0] == id) return false;
        RecentTermIds.Remove(id);
        RecentTermIds.Insert(0, id);
        if (RecentTermIds.Count > MaxRecentTerms) RecentTermIds.RemoveRange(MaxRecentTerms, RecentTermIds.Count - MaxRecentTerms);
        return true;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new Settings();
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write("設定ファイルを読めなかったので、既定の設定を使います", ex);
        }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(AppPaths.SettingsDir);
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>保存する。失敗したらエラーログに書き、その例外を返す（成功したら null）。</summary>
    public Exception? TrySave()
    {
        try
        {
            Save();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write("設定の保存に失敗", ex);
            return ex;
        }
    }
}

/// <summary>用語DBの自動更新で増えた用語（settings.json の db_added）。</summary>
internal sealed class DbAddedTerms
{
    /// <summary>前の版の db_version。</summary>
    public string From { get; set; } = "";

    /// <summary>新しい版の db_version（この版を使っているときだけ出す）。</summary>
    public string To { get; set; } = "";

    /// <summary>新しい版で増えた用語の id。</summary>
    public List<string> Ids { get; set; } = [];

    /// <summary>オーバーレイの案内の帯に出した。</summary>
    public bool Shown { get; set; }

    /// <summary>前の版と新しい版を比べて作る（新しい版にあって、前の版にない id）。</summary>
    public static DbAddedTerms Between(Db.TermDb before, Db.TermDb after)
    {
        var old = before.Terms.Select(t => t.Id).ToHashSet();
        return new() { From = before.Version, To = after.Version, Ids = after.Terms.Where(t => !old.Contains(t.Id)).Select(t => t.Id).ToList() };
    }

    /// <summary>db がこの新しい版のとき、進行度までに初登場する増えた用語の数。違う版なら null。</summary>
    public int? CountFor(Db.TermDb db, int progress)
    {
        if (db.Version != To) return null;
        var ids = Ids.ToHashSet();
        return db.Terms.Count(t => ids.Contains(t.Id) && t.FirstAppears <= progress);
    }
}

internal static class ErrorLog
{
    /// <summary>ログの場所（確認用の道具は、ユーザーのログに書かないよう差し替える）。</summary>
    public static string FilePath { get; set; } = Path.Combine(AppPaths.LocalDir, "error.log");

    public static void Write(string message, Exception? ex = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}{ex}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // ログが書けなくても動作は続ける
        }
    }

    /// <summary>
    /// 画面に出す失敗の要約。ふだんは Message。Message が空の例外（アセンブリを読めなかったときなど）は、型の名前と、読めなかったファイルの名前。
    /// </summary>
    public static string Summary(Exception? ex) => ex switch
    {
        null => "",
        _ when !string.IsNullOrWhiteSpace(ex.Message) => ex.Message,
        FileNotFoundException { FileName: { Length: > 0 } file } => $"{ex.GetType().Name}: {file}",
        _ => ex.GetType().Name,
    };
}
