using System.Text.Json;

namespace HsrLoreOverlay.Db;

// 配信用JSONの形（hsr-lore-overlay-db の docs/design.md 7章）。段階の参照は Stages の番号。
internal sealed record DbStage(string Id, string Chapter, string Arc, string Title, string Version)
{
    /// <summary>例: 第三章 ピノコニー『鳩たちの中の猫』</summary>
    public string Label => $"{Chapter} {Arc}『{Title}』";
}

internal sealed record DbSurface(string Text, int From, bool Ocr);
internal sealed record DbTermStage(int From, string Text);

/// <summary>本名（表示名と違う本当の名前。キャラクターだけ、任意）。From の段階から明かされる。照合と検索には Surfaces の方を使う。</summary>
internal sealed record DbRealName(string Text, int From);

internal sealed record DbTerm(
    string Id,
    string Category,
    string Name,
    IReadOnlyList<DbSurface> Surfaces,
    string Match,
    int FirstAppears,
    IReadOnlyList<DbTermStage> Stages,
    IReadOnlyList<string> Related,
    DbRealName? RealName = null);

internal sealed record DbFile(int SchemaVersion, string DbVersion, string Language, IReadOnlyList<DbStage> Stages, IReadOnlyList<DbTerm> Terms);

/// <summary>用語DBをどこから読んだか。</summary>
internal enum DbSource
{
    /// <summary>exe に埋め込んだもの</summary>
    Bundled,
    /// <summary>自動更新で取得したもの（%LOCALAPPDATA%\HsrLoreOverlay\db）</summary>
    Downloaded,
    /// <summary>--db で指定したもの</summary>
    File,
}

/// <summary>用語DB（言語別のJSON）。</summary>
internal sealed class TermDb
{
    public const int SupportedSchemaVersion = 1;

    private readonly Dictionary<string, DbTerm> _byId;
    private readonly Dictionary<string, int> _stageIndex;

    public string Version { get; }
    public string Language { get; }
    public DbSource Source { get; }
    public IReadOnlyList<DbStage> Stages { get; }
    public IReadOnlyList<DbTerm> Terms { get; }

    private TermDb(DbFile file, DbSource source)
    {
        Source = source;
        Version = file.DbVersion;
        Language = file.Language;
        Stages = file.Stages;
        Terms = file.Terms;
        _byId = file.Terms.ToDictionary(t => t.Id, StringComparer.Ordinal);
        _stageIndex = file.Stages.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
    }

    public DbTerm? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>段階の番号。見つからなければ -1。</summary>
    public int StageIndexOf(string? id) => id is not null && _stageIndex.TryGetValue(id, out var i) ? i : -1;

    /// <summary>exe に埋め込んだ用語DB（Data\ja.json）を読む。</summary>
    public static TermDb LoadBundled()
    {
        using var stream = typeof(TermDb).Assembly.GetManifestResourceStream(BundledResourceName)
                           ?? throw new InvalidDataException("exe に用語DBが埋め込まれていません。");
        return Load(stream, "同梱の用語DB", DbSource.Bundled);
    }

    /// <summary>ファイルの用語DBを読む（--db で指定したもの、自動更新で取得したもの）。</summary>
    public static TermDb Load(string path, DbSource source = DbSource.File)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"用語DBが見つかりません: {path}");
        using var stream = File.OpenRead(path);
        return Load(stream, path, source);
    }

    /// <summary>埋め込んだ用語DBの db_version だけを読む（読めなければ null）。</summary>
    public static string? PeekBundledVersion()
    {
        using var stream = typeof(TermDb).Assembly.GetManifestResourceStream(BundledResourceName);
        return stream is null ? null : PeekVersion(stream);
    }

    /// <summary>
    /// 先頭の部分から db_version だけを読む（全体を読み込まずに新旧を比べるため）。
    /// 先頭の 8 KB に見つからない・形式が違うときは null（そのときは全体を読む）。
    /// </summary>
    public static string? PeekVersion(Stream stream)
    {
        var buffer = new byte[8192];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var reader = new Utf8JsonReader(buffer.AsSpan(0, length), isFinalBlock: length < buffer.Length, state: default);
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isVersion = reader.ValueTextEquals("db_version"u8);
                if (!reader.Read()) return null;
                if (isVersion) return reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                if (!reader.TrySkip()) return null;
            }
        }
        catch (JsonException)
        {
            // 壊れていれば、全体を読むときに分かる
        }
        return null;
    }

    /// <summary>リリースの db_version の形（yyyy.MM.dd.HHmm、UTC、桁数は固定）か。この形どうしは文字列の大小で新旧を比べられる。</summary>
    public static bool IsReleaseVersion(string? version) =>
        version is { Length: 15 }
        && version.Select((c, i) => i is 4 or 7 or 10 ? c == '.' : char.IsAsciiDigit(c)).All(ok => ok);

    /// <summary>exe に埋め込んだ用語DBのリソース名（HsrLoreOverlay.csproj の LogicalName）。</summary>
    private const string BundledResourceName = "HsrLoreOverlay.Data.ja.json";

    private static TermDb Load(Stream stream, string source, DbSource kind)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
        };

        DbFile file;
        try
        {
            file = JsonSerializer.Deserialize<DbFile>(stream, options)
                   ?? throw new InvalidDataException("中身が空です。");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"用語DBの形式が正しくありません: {source}（{ex.Message}）", ex);
        }

        if (file.SchemaVersion != SupportedSchemaVersion)
        {
            throw new InvalidDataException($"用語DBの形式の版（{file.SchemaVersion}）に、このアプリは対応していません。アプリを更新してください。");
        }

        if (file.Stages.Count == 0) throw new InvalidDataException($"用語DBに段階がありません: {source}");

        // 段階の番号が範囲内か（壊れたファイルで落ちないように）
        bool InRange(int i) => i >= 0 && i < file.Stages.Count;
        foreach (var t in file.Terms)
        {
            if (!InRange(t.FirstAppears) || t.Surfaces.Any(s => !InRange(s.From)) || t.Stages.Any(s => !InRange(s.From))
                || (t.RealName is { } realName && !InRange(realName.From)))
            {
                throw new InvalidDataException($"用語DBの「{t.Id}」が存在しない段階を参照しています。");
            }
        }

        try
        {
            return new TermDb(file, kind);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"用語DBの段階か用語の id が重複しています: {source}", ex);
        }
    }

    /// <summary>用語の種類の表示名（9種類。用語DBの category と同じ内部名）。知らない値は「その他」。</summary>
    public static string CategoryLabel(string category) => category switch
    {
        "character" => "人物・個体",
        "species" => "種族・生命体",
        "faction" => "組織・勢力",
        "place" => "場所・天体",
        "concept" => "概念・法則",
        "item" => "物品・装備",
        "event" => "出来事・歴史",
        "title" => "称号・役職",
        // 2026-12-09 に分け直す前の種類（古い DB を読んだとき。星神は人物・個体に、運命は概念・法則に移った）
        "aeon" => "人物・個体",
        "path" => "概念・法則",
        _ => "その他",
    };
}
