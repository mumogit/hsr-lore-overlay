using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using HsrLoreOverlay.Db;

namespace HsrLoreOverlay.App;

// app-manifest-v1.json の形（アプリのリリースに zip と一緒に添付する。tools/publish.ps1 が作る）
internal sealed record AppManifest(int SchemaVersion, string Version, string? NotesUrl, IReadOnlyDictionary<string, AppManifestFile> Files);
internal sealed record AppManifestFile(string Name, long Size, string Sha256);

internal enum AppUpdateStatus
{
    /// <summary>新しい版がある</summary>
    Available,
    /// <summary>新しい版はなかった</summary>
    UpToDate,
    /// <summary>確かめられなかった（何も出さない）</summary>
    Failed,
}

/// <param name="Manifest">新しい版の manifest（Available のときだけ）。</param>
internal sealed record AppUpdateCheck(AppUpdateStatus Status, string Message, AppManifest? Manifest = null);

/// <summary>
/// アプリ本体の更新。
/// 起動時に1回だけ配信元の app-manifest-v1.json を見て、今の版より新しければ知らせる（Check）。
/// 開拓者が「更新して再起動」を押したら、zip を取得して確かめ（Download）、決まった3つのファイルを取り出し（Extract）、
/// 動いている exe を .old に名前を変えて差し替え（Install）、新しい exe を --after-update で起動する（InstallAndStart）。今のものは終わる。
/// 新しい exe は起動したときに .old と取得に使ったフォルダーを消す（CleanUp）。
/// <para>
/// 配布の exe は1ファイルにまとめてあり、まだ使っていないアセンブリは、使うときに exe のファイルから読む（exe の中の位置で）。
/// 差し替えたあとは exe の場所に新しい版があるので、それまで使っていないアセンブリを読むと失敗する（FileNotFoundException）。
/// そのため、差し替えのあとに動くコードは短くし、使うものは差し替えの前に読み込んでおく。差し替えのあとに何かが失敗したら、
/// まず元に戻す（元の exe が同じ場所に戻れば、まだ読もうとしていないアセンブリは、また読めるようになる。
/// 一度読み損ねたアセンブリは、ランタイムが失敗を覚えているので、そのプロセスでは読めないまま）。
/// </para>
/// </summary>
internal static class AppUpdater
{
    /// <summary>本番の取得先（アプリのリポジトリの最新のリリース。プレリリースは入らない）。</summary>
    public const string DefaultSource = "https://github.com/mumogit/hsr-lore-overlay/releases/latest/download/";

    /// <summary>手で入れるときに開くページ（更新に失敗したとき）。</summary>
    public const string ReleasesUrl = "https://github.com/mumogit/hsr-lore-overlay/releases/latest";

    public const string ManifestName = "app-manifest-v1.json";
    public const int SupportedSchemaVersion = 1;

    /// <summary>manifest の files のうち、このアプリが取るもの。</summary>
    public const string Platform = "win-x64";

    public const string ExeName = "HsrLoreOverlay.exe";

    /// <summary>zip から取り出して差し替えるファイル（ほかのものは取り出さない）。</summary>
    public static readonly string[] DistFiles = [ExeName, "LICENSE.txt", "THIRD-PARTY-NOTICES.txt"];

    /// <summary>差し替える前のファイルに付ける名前（新しい版が起動したときに消す）。</summary>
    public const string OldSuffix = ".old";

    /// <summary>新しい版を確かめるまでの時間の上限（manifest だけ）。</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>zip を取り終えるまでの時間の上限（遅い回線でも取れるように長めにする。取り消しはいつでもできる）。</summary>
    public static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(15);

    private const long MaxManifestBytes = 64 * 1024;
    private const long MaxZipBytes = 512L * 1024 * 1024;
    private const long MaxExtractedBytes = 1024L * 1024 * 1024;

    private static readonly Regex VersionPattern = new(@"^(\d{1,5})\.(\d{1,5})\.(\d{1,5})(?:-([0-9A-Za-z.]{1,40}))?$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>
    /// このプロセスが、自分を差し替えられる形（配布用の1ファイルの exe）で動いているか。
    /// dotnet run やビルドの出力（bin の中）から動かしているときは false で、更新を確かめない。
    /// </summary>
#pragma warning disable IL3000 // 1ファイルの exe では Location が空になる。それで見分ける
    public static bool IsInstalledExe =>
        string.IsNullOrEmpty(typeof(AppUpdater).Assembly.Location)
        && string.Equals(Path.GetFileName(Environment.ProcessPath), ExeName, StringComparison.OrdinalIgnoreCase);
#pragma warning restore IL3000

    /// <summary>取得したものを置く場所（%LOCALAPPDATA%\HsrLoreOverlay\update）。</summary>
    public static string UpdateDir => Path.Combine(AppPaths.LocalDir, "update");

    // ---------------------------------------------------------------- 確かめる

    /// <summary>
    /// 新しい版があるかを確かめる。例外は投げず、失敗はログに残す。呼んだスレッドで待つ（UIのスレッドでは呼ばない）。
    /// 用語DBの自動更新と同じく、使い捨てのスレッドで行い、時間の上限を過ぎたら通信を打ち切る。
    /// </summary>
    public static AppUpdateCheck Check(string source, string currentVersion)
    {
        using var cancel = new CancellationTokenSource();
        AppUpdateCheck? result = null;
        var worker = new Thread(() => result = CheckCore(source, currentVersion, cancel.Token))
        {
            IsBackground = true,
            Name = "アプリの新しい版の確認",
        };
        worker.Start();
        if (!worker.Join(CheckTimeout))
        {
            cancel.Cancel();
            worker.Join();
        }
        return result!;
    }

    private static AppUpdateCheck CheckCore(string source, string currentVersion, CancellationToken cancel)
    {
        var deadline = Environment.TickCount64 + (long)CheckTimeout.TotalMilliseconds;
        try
        {
            var manifest = ReadManifest(source, deadline, cancel);
            if (!IsVersion(currentVersion) || CompareVersions(manifest.Version, currentVersion) <= 0)
            {
                return new(AppUpdateStatus.UpToDate, $"新しい版はありません（配信 {manifest.Version}、使用中 {currentVersion}）。");
            }
            var message = $"アプリの新しい版があります（{currentVersion} → {manifest.Version}）。";
            ErrorLog.Write(message);
            return new(AppUpdateStatus.Available, message, manifest);
        }
        catch (Exception ex)
        {
            // どんな失敗でも何も出さない（公開の前は、アプリのリポジトリが非公開で 404 になる）。次に確かめるのは次の起動時
            var message = $"アプリの新しい版を確かめられませんでした（取得先 {source}）: {Reason(ex)}";
            ErrorLog.Write(message, IsExpected(ex) ? null : ex);
            return new(AppUpdateStatus.Failed, message);
        }
    }

    private static AppManifest ReadManifest(string source, long deadline, CancellationToken cancel)
    {
        AppManifest? manifest;
        using (var stream = DbUpdater.Open(source, ManifestName, deadline, cancel))
        using (var buffer = new MemoryStream())
        {
            DbUpdater.CopyLimited(stream, buffer, MaxManifestBytes, null);
            buffer.Position = 0;
            try
            {
                manifest = JsonSerializer.Deserialize<AppManifest>(buffer, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{ManifestName} の形式が正しくありません（{ex.Message}）。", ex);
            }
        }

        if (manifest is null) throw new InvalidDataException($"{ManifestName} が空です。");
        if (manifest.SchemaVersion != SupportedSchemaVersion)
        {
            throw new InvalidDataException($"{ManifestName} の schema_version（{manifest.SchemaVersion}）に、このアプリは対応していません。");
        }
        if (!IsVersion(manifest.Version)) throw new InvalidDataException($"{ManifestName} の version の形が違います（{manifest.Version}）。");
        if (!manifest.Files.TryGetValue(Platform, out var file)) throw new InvalidDataException($"{ManifestName} に「{Platform}」のファイルがありません。");
        if (!DbUpdater.IsPlainFileName(file.Name) || !file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"{ManifestName} のファイル名が正しくありません（{file.Name}）。");
        }
        if (file.Size <= 0 || file.Size > MaxZipBytes) throw new InvalidDataException($"{ManifestName} の大きさが正しくありません（{file.Size}）。");
        if (file.Sha256.Length != 64 || !file.Sha256.All(char.IsAsciiHexDigit)) throw new InvalidDataException($"{ManifestName} の sha256 の形が違います。");
        return manifest;
    }

    /// <summary>リリースノートのページ（https のときだけ。ほかの形は開かない）。</summary>
    public static string? SafeNotesUrl(AppManifest manifest) =>
        manifest.NotesUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri.AbsoluteUri : null;

    // ---------------------------------------------------------------- 版

    /// <summary>「1.0.0」「1.0.1-rc1」の形か。</summary>
    public static bool IsVersion(string version) => VersionPattern.IsMatch(version);

    /// <summary>
    /// 版を比べる（a が新しければ正）。数の3つを順に比べ、同じなら、試験版（-rc1 など）より正式版を新しいとする。
    /// 試験版どうしは文字列で比べる。
    /// </summary>
    public static int CompareVersions(string a, string b)
    {
        var ma = VersionPattern.Match(a);
        var mb = VersionPattern.Match(b);
        if (!ma.Success || !mb.Success) throw new ArgumentException($"版の形が違います（{a}、{b}）。");
        for (var i = 1; i <= 3; i++)
        {
            var c = int.Parse(ma.Groups[i].Value).CompareTo(int.Parse(mb.Groups[i].Value));
            if (c != 0) return c;
        }
        var pa = ma.Groups[4].Success ? ma.Groups[4].Value : null;
        var pb = mb.Groups[4].Success ? mb.Groups[4].Value : null;
        if (pa == pb) return 0;
        if (pa is null) return 1;
        if (pb is null) return -1;
        return string.CompareOrdinal(pa, pb);
    }

    // ---------------------------------------------------------------- 入れる

    /// <summary>
    /// 新しい版を取得して確かめ、取り出し、appDir の exe を差し替えて、新しい版を起動する（呼んだスレッドで。UIのスレッドでは呼ばない）。
    /// 失敗したら、差し替えたものを元に戻して、理由を書いた例外を投げる（取り消したときは OperationCanceledException）。
    /// 戻ったら、新しい版は起動している（今のものは終わるだけ）。取り消せるのは差し替えの前まで。
    /// </summary>
    /// <param name="arguments">新しい版に渡す起動オプション（RestartArguments で作る）。</param>
    /// <param name="progress">取得した大きさと全体の大きさ（バイト）。取得のスレッドから呼ぶ。</param>
    public static void Update(string source, AppManifest manifest, string appDir, string updateDir, IReadOnlyList<string> arguments,
                              Action<long, long>? progress, CancellationToken cancel)
    {
        var extracted = Prepare(source, manifest, appDir, updateDir, progress, cancel);
        cancel.ThrowIfCancellationRequested();
        InstallAndStart(extracted, appDir, arguments);
    }

    /// <summary>
    /// 新しい版を取得して確かめ、取り出す（appDir には手を付けない）。取り出したフォルダーを返す。
    /// </summary>
    public static string Prepare(string source, AppManifest manifest, string appDir, string updateDir, Action<long, long>? progress, CancellationToken cancel)
    {
        EnsureWritable(appDir);
        var zip = Download(source, manifest, updateDir, progress, cancel);
        cancel.ThrowIfCancellationRequested();
        return Extract(zip, updateDir, manifest.Version);
    }

    /// <summary>
    /// 新しい版に渡す起動オプション。起動したときのオプション（--db-update-url など）を引き継ぎ、--after-update を付ける。
    /// </summary>
    /// <param name="current">今の起動オプション（exe の名前は含めない）。</param>
    public static List<string> RestartArguments(IEnumerable<string> current) =>
        [.. current.Where(a => a != Program.AfterUpdateOption), Program.AfterUpdateOption];

    /// <summary>確認用の道具: 新しい版を実際には起動せず、代わりにこれを呼ぶ（起動の失敗も試す）。</summary>
    internal static Func<ProcessStartInfo, Process?>? StartOverride { get; set; }

    /// <summary>
    /// 取り出したファイルで appDir のものを差し替え、新しい版を起動する。起動に失敗したら（思わぬ失敗も）、元に戻して IOException を投げる。
    /// 差し替えのあとに初めて使うアセンブリを作らないよう、起動に使うもの（ProcessStartInfo、Process）は差し替えの前に作っておく。
    /// </summary>
    public static void InstallAndStart(string newDir, string appDir, IReadOnlyList<string> arguments)
    {
        // ここで System.Diagnostics.Process を読み込む（差し替えの前に）
        var start = new ProcessStartInfo(Path.Combine(appDir, ExeName)) { UseShellExecute = false, WorkingDirectory = appDir };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        var launch = StartOverride ?? Process.Start;

        Install(newDir, appDir);
        try
        {
            launch(start)?.Dispose();
        }
        catch (Exception ex)
        {
            RollBack(appDir); // 最初に戻す（このあとのログや画面が、まだ使っていないものを読めるように）
            throw new IOException($"新しい版を起動できませんでした（{ErrorLog.Summary(ex)}）。今の版のまま使えます。", ex);
        }
    }

    /// <summary>exe の置き場所に書き込めるか（書き込めなければ、取得の前に止める）。</summary>
    public static void EnsureWritable(string appDir)
    {
        var probe = Path.Combine(appDir, $".hsr-lore-overlay-write-test-{Environment.ProcessId}.tmp");
        try
        {
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException($"アプリを置いているフォルダーに書き込めません（{appDir}）。", ex);
        }
    }

    /// <summary>zip を updateDir に取得し、大きさと SHA-256 を確かめる。取得した zip の場所を返す。</summary>
    public static string Download(string source, AppManifest manifest, string updateDir, Action<long, long>? progress, CancellationToken cancel)
    {
        var file = manifest.Files[Platform];
        Directory.CreateDirectory(updateDir);
        var target = Path.Combine(updateDir, file.Name);
        var temp = target + ".tmp";
        var deadline = Environment.TickCount64 + (long)DownloadTimeout.TotalMilliseconds;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            using (var input = DbUpdater.Open(source, file.Name, deadline, cancel))
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0))
            {
                var buffer = new byte[64 * 1024];
                int read;
                progress?.Invoke(0, file.Size);
                while ((read = input.Read(buffer)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    total += read;
                    if (total > file.Size) throw new InvalidDataException($"大きさが {ManifestName} と違います（{file.Size} バイトを超えました）。");
                    output.Write(buffer, 0, read);
                    hash.AppendData(buffer, 0, read);
                    progress?.Invoke(total, file.Size);
                }
            }
            if (total != file.Size) throw new InvalidDataException($"大きさが {ManifestName} と違います（{total} バイト、manifest は {file.Size} バイト）。");
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (!string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"SHA-256 が {ManifestName} と違います。");
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (TimeoutException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel); // 取り消したときに WinHTTP が時間切れとして返すもの
        }
        finally
        {
            DbUpdater.TryDelete(temp);
        }
    }

    /// <summary>
    /// zip から決まった3つのファイルだけを updateDir\new に取り出す。exe のファイルの版が manifest の版と同じかも確かめる。
    /// 取り出したフォルダーを返す。
    /// </summary>
    public static string Extract(string zipPath, string updateDir, string expectedVersion)
    {
        var dir = Path.Combine(updateDir, "new");
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var name in DistFiles)
            {
                // zip の直下にあるものだけを使う（フォルダーを挟んだもの、名前に区切りを含むものは使わない）
                var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName, name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException($"zip に {name} がありません。");
                if (entry.Length <= 0 || entry.Length > MaxExtractedBytes) throw new InvalidDataException($"zip の中の {name} の大きさが正しくありません（{entry.Length}）。");
                entry.ExtractToFile(Path.Combine(dir, name), overwrite: true);
            }
        }

        var exe = Path.Combine(dir, ExeName);
        var actual = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
        if (actual != expectedVersion) throw new InvalidDataException($"取り出した exe の版（{actual ?? "なし"}）が {ManifestName} の版（{expectedVersion}）と違います。");
        return dir;
    }

    /// <summary>
    /// 取り出したファイルで appDir のものを差し替える。今のファイルは .old に名前を変える（動いている exe も名前は変えられる）。
    /// 途中で失敗したら元に戻して投げる。
    /// </summary>
    public static void Install(string newDir, string appDir)
    {
        foreach (var name in DistFiles)
        {
            if (!File.Exists(Path.Combine(newDir, name))) throw new InvalidDataException($"取り出したファイルに {name} がありません。");
        }
        try
        {
            foreach (var name in DistFiles)
            {
                var path = Path.Combine(appDir, name);
                var old = path + OldSuffix;
                if (File.Exists(old)) File.Delete(old); // 前の更新の残り
                if (File.Exists(path)) File.Move(path, old);
                File.Move(Path.Combine(newDir, name), path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RollBack(appDir);
            throw new IOException($"ファイルを差し替えられませんでした（{ex.Message}）。今の版のまま使えます。", ex);
        }
    }

    /// <summary>差し替えたものを元に戻す（.old があるものだけ）。新しい exe を起動できなかったときにも使う。</summary>
    public static void RollBack(string appDir)
    {
        foreach (var name in DistFiles)
        {
            var path = Path.Combine(appDir, name);
            var old = path + OldSuffix;
            if (!File.Exists(old)) continue;
            try
            {
                if (File.Exists(path)) File.Delete(path);
                File.Move(old, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ErrorLog.Write($"更新を元に戻せませんでした（{path}）: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 前の更新の残り（appDir の .old と、取得に使ったフォルダー）を消す。新しい版が起動したときと、ふだんの起動のあとに呼ぶ。
    /// 前の版がまだ終わりきっていないと .old を消せないので、少し待ちながら何度か試す。
    /// </summary>
    public static void CleanUp(string appDir, string updateDir, int attempts = 1)
    {
        foreach (var name in DistFiles)
        {
            var old = Path.Combine(appDir, name + OldSuffix);
            for (var i = 0; i < attempts && File.Exists(old); i++)
            {
                try
                {
                    File.Delete(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (i == attempts - 1) ErrorLog.Write($"前の版のファイルを消せませんでした（{old}）: {ex.Message}");
                    else Thread.Sleep(500);
                }
            }
        }
        try
        {
            if (Directory.Exists(updateDir)) Directory.Delete(updateDir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write($"更新に使ったフォルダーを消せませんでした（{updateDir}）: {ex.Message}");
        }
    }

    /// <summary>失敗の理由を短く（画面とログに出す）。</summary>
    public static string Reason(Exception ex) => ex is OperationCanceledException ? "時間切れか、取り消しました。" : ErrorLog.Summary(ex);

    public static bool IsExpected(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException or JsonException or ArgumentException or OperationCanceledException;
}
