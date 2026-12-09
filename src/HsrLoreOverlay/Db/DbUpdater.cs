using System.Security.Cryptography;
using System.Text.Json;
using HsrLoreOverlay.App;

namespace HsrLoreOverlay.Db;

// manifest-v1.json の形（用語DBのリリースに添付される）
internal sealed record DbManifest(int SchemaVersion, string DbVersion, IReadOnlyDictionary<string, DbManifestFile> Files);
internal sealed record DbManifestFile(string Name, long Size, string Sha256);

internal enum DbUpdateStatus
{
    /// <summary>新しい版を取得して置いた</summary>
    Updated,
    /// <summary>新しい版はなかった</summary>
    UpToDate,
    /// <summary>失敗した（今のDBを使い続ける）</summary>
    Failed,
}

/// <param name="Db">取得した新しいDB（Updated のときだけ）。</param>
internal sealed record DbUpdateResult(DbUpdateStatus Status, string Message, TermDb? Db = null);

/// <summary>
/// 用語DBの自動更新。
/// 起動時に1回だけ、配信元の manifest-v1.json を見て、今のDBより新しい版があれば取得して検証し、
/// %LOCALAPPDATA%\HsrLoreOverlay\db\ に置く。失敗したら何も表示せず、ログに残して今のDBを使い続ける。
/// </summary>
internal static class DbUpdater
{
    /// <summary>本番の取得先（用語DBのリポジトリの最新のリリース）。manifest と DB本体をこの下から取る。</summary>
    public const string DefaultSource = "https://github.com/mumogit/hsr-lore-overlay-db/releases/latest/download/";

    public const string ManifestName = "manifest-v1.json";

    /// <summary>全体（manifest と DB本体）を取り終えるまでの時間の上限。</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private const string Language = "ja";
    private const long MaxManifestBytes = 64 * 1024;
    private const long MaxDbBytes = 64L * 1024 * 1024;

    /// <summary>取得したDBのファイル名（言語と形式の版ごと。例: ja-v1.json）。</summary>
    public static string FileName => $"{Language}-v{TermDb.SupportedSchemaVersion}.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// 起動時に使うDB。取得済みのDBが読めて、埋め込みのDBより新しければそちらを使う。
    /// 読めなければ、そのファイルを消して埋め込みのDBに戻す。
    /// </summary>
    public static TermDb LoadForStartup(string dbDir)
    {
        TermDb? bundled = null;
        var bundledVersion = TermDb.PeekBundledVersion() ?? (bundled = TermDb.LoadBundled()).Version;

        var path = Path.Combine(dbDir, FileName);
        if (File.Exists(path))
        {
            try
            {
                string? peeked;
                using (var stream = File.OpenRead(path)) peeked = TermDb.PeekVersion(stream);
                // 埋め込みのほうが新しい（アプリを更新した）ときは、読まずに埋め込みを使う
                if (peeked is null || string.CompareOrdinal(peeked, bundledVersion) > 0)
                {
                    var db = TermDb.Load(path, DbSource.Downloaded);
                    if (!TermDb.IsReleaseVersion(db.Version)) throw new InvalidDataException($"db_version の形が違います（{db.Version}）。");
                    if (string.CompareOrdinal(db.Version, bundledVersion) > 0) return db;
                }
            }
            catch (Exception ex)
            {
                // どんな失敗でも起動は止めない（取得済みのDBが原因で起動できなくなるのを防ぐ）
                ErrorLog.Write($"取得済みの用語DBを読めなかったので、消して同梱の用語DBを使います（{path}）: {ex.Message}");
                TryDelete(path);
            }
        }
        return bundled ?? TermDb.LoadBundled();
    }

    /// <summary>
    /// 新しい版があれば取得して検証し、dbDir に置く。例外は投げず、失敗はログに残す。呼んだスレッドで待つ（UIのスレッドでは呼ばない）。
    /// 取得は使い捨てのスレッドで行い、時間の上限を過ぎたら通信を打ち切る（タイマーのスレッドを残さないよう、スレッドの終わりを待つ時間で測る）。
    /// </summary>
    /// <param name="source">取得先。URL かフォルダー（その中の manifest-v1.json と DB本体を読む）。</param>
    /// <param name="currentVersion">今使っているDBの db_version。これより新しいときだけ取得する。</param>
    public static DbUpdateResult Run(string source, string currentVersion, string dbDir)
    {
        using var cancel = new CancellationTokenSource();
        DbUpdateResult? result = null;
        var worker = new Thread(() => result = RunCore(source, currentVersion, dbDir, cancel.Token))
        {
            IsBackground = true,
            Name = "用語DBの取得",
        };
        worker.Start();
        if (!worker.Join(Timeout))
        {
            cancel.Cancel();
            worker.Join();
        }
        return result!;
    }

    private static DbUpdateResult RunCore(string source, string currentVersion, string dbDir, CancellationToken cancel)
    {
        var deadline = Environment.TickCount64 + (long)Timeout.TotalMilliseconds;
        try
        {
            var manifest = ReadManifest(source, deadline, cancel);
            if (string.CompareOrdinal(manifest.DbVersion, currentVersion) <= 0)
            {
                return new(DbUpdateStatus.UpToDate, $"新しい版はありません（配信 {manifest.DbVersion}、使用中 {currentVersion}）。");
            }

            var file = manifest.Files[Language];
            var db = Download(source, file, manifest.DbVersion, dbDir, deadline, cancel);
            var message = $"用語DBを更新しました（{currentVersion} → {db.Version}）。次に呼び出したときから使います。";
            ErrorLog.Write(message);
            return new(DbUpdateStatus.Updated, message, db);
        }
        catch (Exception ex)
        {
            // どんな失敗でも、今のDBを使い続ける（次に確かめるのは次の起動時）
            var expected = ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException or JsonException or ArgumentException or OperationCanceledException;
            var reason = ex is OperationCanceledException ? "時間切れです。" : ex.Message;
            var message = $"用語DBの自動更新に失敗しました（取得先 {source}）: {reason}";
            ErrorLog.Write(message, expected ? null : ex);
            return new(DbUpdateStatus.Failed, message);
        }
    }

    private static DbManifest ReadManifest(string source, long deadline, CancellationToken cancel)
    {
        DbManifest? manifest;
        using (var stream = Open(source, ManifestName, deadline, cancel))
        using (var buffer = new MemoryStream())
        {
            CopyLimited(stream, buffer, MaxManifestBytes, null);
            buffer.Position = 0;
            try
            {
                manifest = JsonSerializer.Deserialize<DbManifest>(buffer, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{ManifestName} の形式が正しくありません（{ex.Message}）。", ex);
            }
        }

        if (manifest is null) throw new InvalidDataException($"{ManifestName} が空です。");
        if (manifest.SchemaVersion != TermDb.SupportedSchemaVersion)
        {
            throw new InvalidDataException($"{ManifestName} の schema_version（{manifest.SchemaVersion}）に、このアプリは対応していません。");
        }
        if (!TermDb.IsReleaseVersion(manifest.DbVersion)) throw new InvalidDataException($"{ManifestName} の db_version の形が違います（{manifest.DbVersion}）。");
        if (!manifest.Files.TryGetValue(Language, out var file)) throw new InvalidDataException($"{ManifestName} に「{Language}」のファイルがありません。");
        if (!IsPlainFileName(file.Name)) throw new InvalidDataException($"{ManifestName} のファイル名が正しくありません（{file.Name}）。");
        if (file.Size <= 0 || file.Size > MaxDbBytes) throw new InvalidDataException($"{ManifestName} の大きさが正しくありません（{file.Size}）。");
        if (file.Sha256.Length != 64 || !file.Sha256.All(char.IsAsciiHexDigit)) throw new InvalidDataException($"{ManifestName} の sha256 の形が違います。");
        return manifest;
    }

    /// <summary>DB本体を一時ファイルに取り、大きさ・SHA-256・読み込みを確かめてから置き換える。</summary>
    private static TermDb Download(string source, DbManifestFile file, string dbVersion, string dbDir, long deadline, CancellationToken cancel)
    {
        Directory.CreateDirectory(dbDir);
        var target = Path.Combine(dbDir, FileName);
        var temp = target + ".tmp";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length;
            using (var input = Open(source, file.Name, deadline, cancel))
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0))
            {
                length = CopyLimited(input, output, file.Size, hash);
            }
            if (length != file.Size) throw new InvalidDataException($"大きさが {ManifestName} と違います（{length} バイト、manifest は {file.Size} バイト）。");
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"SHA-256 が {ManifestName} と違います。");

            cancel.ThrowIfCancellationRequested();
            var db = TermDb.Load(temp, DbSource.Downloaded);
            if (db.Version != dbVersion) throw new InvalidDataException($"DB本体の db_version（{db.Version}）が {ManifestName}（{dbVersion}）と違います。");
            if (db.Language != Language) throw new InvalidDataException($"DB本体の言語（{db.Language}）が「{Language}」ではありません。");

            cancel.ThrowIfCancellationRequested(); // 打ち切ったあとには置かない
            File.Move(temp, target, overwrite: true);
            return db;
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>取得先から name を開く。URL なら HTTP の GET、フォルダーならその中のファイル（アプリの更新の確認でも使う）。</summary>
    internal static Stream Open(string source, string name, long deadline, CancellationToken cancel)
    {
        if (IsUrl(source))
        {
            var baseUri = new Uri(source.EndsWith('/') ? source : source + "/");
            var uri = new Uri(baseUri, name);
            var response = new WinHttpGet(uri, deadline, cancel);
            if (response.StatusCode == 200) return response;
            response.Dispose();
            throw new IOException($"{name} を取得できませんでした（HTTP {response.StatusCode}）。");
        }

        var path = Path.Combine(source, name);
        if (!File.Exists(path)) throw new FileNotFoundException($"{name} がありません（{source}）。");
        return File.OpenRead(path);
    }

    /// <summary>input を output に写す。limit を超えたら止める。写した大きさを返す。</summary>
    internal static long CopyLimited(Stream input, Stream output, long limit, IncrementalHash? hash)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            total += read;
            if (total > limit) throw new InvalidDataException($"ファイルが大きすぎます（{limit} バイトを超えました）。");
            output.Write(buffer, 0, read);
            hash?.AppendData(buffer, 0, read);
        }
        return total;
    }

    public static bool IsUrl(string source) =>
        source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    /// <summary>取得先の指定を整える。manifest-v1.json そのものを指していたら、それがある場所にする。</summary>
    public static string NormalizeSource(string source, string manifestName = ManifestName)
    {
        if (IsUrl(source))
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out _)) throw new ArgumentException($"URL の形が正しくありません: {source}");
            return source.EndsWith("/" + manifestName, StringComparison.OrdinalIgnoreCase) ? source[..^manifestName.Length] : source;
        }
        var full = Path.GetFullPath(source);
        return string.Equals(Path.GetFileName(full), manifestName, StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(full)! : full;
    }

    /// <summary>フォルダーの区切りや「..」を含まない、ふつうのファイル名か（manifest の name をそのまま URL やパスにつなぐため）。</summary>
    internal static bool IsPlainFileName(string name) =>
        name.Length is > 0 and <= 100 && name[0] != '.' && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write($"ファイルを消せませんでした（{path}）: {ex.Message}");
        }
    }
}
