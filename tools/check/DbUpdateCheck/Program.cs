// 用語DBの自動更新（アプリの DbUpdater）を、一時フォルダーとローカルの HTTP サーバーで試す（約30秒。うち20秒は時間切れの確認）。
// ユーザーの画面にも、ユーザーの設定・取得済みのDB・ログ（%LOCALAPPDATA%\HsrLoreOverlay）にも触れない。書き出しは %TEMP%\hsr-lore-dbupdatecheck。
// 使い方: dotnet run --project tools/check/DbUpdateCheck
// テスト用のDBは、exe に埋め込んだ用語DBの db_version を書き換えて作る。
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;

Console.OutputEncoding = Encoding.UTF8;
var root = Path.Combine(Path.GetTempPath(), "hsr-lore-dbupdatecheck");
if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
Directory.CreateDirectory(root);
ErrorLog.FilePath = Path.Combine(root, "error.log");

string bundledJson;
using (var stream = typeof(TermDb).Assembly.GetManifestResourceStream("HsrLoreOverlay.Data.ja.json")!)
using (var reader = new StreamReader(stream))
{
    bundledJson = reader.ReadToEnd();
}
var current = TermDb.PeekBundledVersion() ?? throw new InvalidOperationException("埋め込みのDBの版を読めません");
var older = Shift(current, -1);
var newer = Shift(current, +1);
var newest = Shift(current, +2);
Console.WriteLine($"埋め込みのDB: {current}（テスト用: 古い {older}、新しい {newer}、もっと新しい {newest}）");
Console.WriteLine($"書き出し先: {root}");
Console.WriteLine();

using var server = new TestServer();
var failures = 0;
var count = 0;

// ---- フォルダーから取得 ----

Case("新しい版を取得して置く（次の起動でもそれを使う）", dir =>
{
    var (src, db) = Dirs(dir);
    var bytes = Publish(src, newer);
    var r = DbUpdater.Run(src, current, db);
    Expect(r.Status == DbUpdateStatus.Updated, $"Updated のはずが {r.Status}: {r.Message}");
    Expect(r.Db is { Source: DbSource.Downloaded } d && d.Version == newer, "取得したDBの版か読み込み元が違う");
    Expect(File.ReadAllBytes(Path.Combine(db, DbUpdater.FileName)).AsSpan().SequenceEqual(bytes), "置いたファイルの中身が配信と違う");
    ExpectNoTemp(db);
    var startup = DbUpdater.LoadForStartup(db);
    Expect(startup.Source == DbSource.Downloaded && startup.Version == newer, $"起動時のDBが {startup.Source} {startup.Version}");
    return r.Message;
});

Case("同じ版なら取らない（DB本体は読みに行かない）", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, current, writeDb: false);
    var r = DbUpdater.Run(src, current, db);
    Expect(r.Status == DbUpdateStatus.UpToDate, $"UpToDate のはずが {r.Status}: {r.Message}");
    Expect(!Directory.Exists(db), "DBの置き場所ができている");
    return r.Message;
});

Case("配信の版が古ければ取らない", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, older, writeDb: false);
    var r = DbUpdater.Run(src, current, db);
    Expect(r.Status == DbUpdateStatus.UpToDate, $"UpToDate のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("取得済みのDBより新しい版が出たら置き換える", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, newer);
    Expect(DbUpdater.Run(src, current, db).Status == DbUpdateStatus.Updated, "1回目の取得に失敗");
    var src2 = Path.Combine(dir, "release2");
    Publish(src2, newest);
    var r = DbUpdater.Run(src2, newer, db);
    Expect(r.Status == DbUpdateStatus.Updated, $"Updated のはずが {r.Status}: {r.Message}");
    Expect(DbUpdater.LoadForStartup(db).Version == newest, "起動時のDBが新しい版になっていない");
    return r.Message;
});

FailCase("SHA-256 の不一致", "SHA-256", src => Publish(src, newer, m => m["files"]!["ja"]!["sha256"] = new string('0', 64)));
FailCase("大きさの不一致（ファイルが manifest より大きい）", "大きすぎ", src => Publish(src, newer, m => m["files"]!["ja"]!["size"] = (long)m["files"]!["ja"]!["size"]! - 1));
FailCase("大きさの不一致（ファイルが manifest より小さい）", "大きさが", src => Publish(src, newer, m => m["files"]!["ja"]!["size"] = (long)m["files"]!["ja"]!["size"]! + 1));
FailCase("壊れた JSON（大きさと SHA-256 は manifest と合っている）", "形式が正しくありません", src => Publish(src, newer, json: Json(newer)[..^40]));
FailCase("読み込みの検証に通らない（存在しない段階を参照）", "存在しない段階", src => Publish(src, newer, json: Json(newer, firstAppears: 9999)));
FailCase("DB本体の db_version が manifest と違う", "db_version", src => Publish(src, newer, json: Json(newest)));
FailCase("manifest がない（404 相当）", "manifest-v1.json がありません", _ => { });
FailCase("manifest が壊れている", "manifest-v1.json の形式", src => { Directory.CreateDirectory(src); File.WriteAllText(Path.Combine(src, DbUpdater.ManifestName), "{ \"schema_version\": 1, "); });
FailCase("manifest に必要な項目がない", "manifest-v1.json の形式", src => Publish(src, newer, m => m.Remove("files")));
FailCase("対応しない schema_version", "schema_version", src => Publish(src, newer, m => m["schema_version"] = 2));
FailCase("db_version の形が違う", "db_version の形", src => Publish(src, newer, m => m["db_version"] = "2099-01-01"));
FailCase("ja のファイルがない", "「ja」のファイルがありません", src => Publish(src, newer, m => m["files"] = new JsonObject { ["en"] = m["files"]!["ja"]!.DeepClone() }));
FailCase("ファイル名にフォルダーの区切りがある", "ファイル名", src => Publish(src, newer, m => m["files"]!["ja"]!["name"] = "..\\ja-v1.json"));

Case("失敗しても、取得済みのDBは残って使い続ける", dir =>
{
    var (src, db) = Dirs(dir);
    var bytes = Publish(src, newer);
    Expect(DbUpdater.Run(src, current, db).Status == DbUpdateStatus.Updated, "1回目の取得に失敗");
    var src2 = Path.Combine(dir, "release2");
    Publish(src2, newest, m => m["files"]!["ja"]!["sha256"] = new string('0', 64));
    var r = DbUpdater.Run(src2, newer, db);
    Expect(r.Status == DbUpdateStatus.Failed, $"Failed のはずが {r.Status}");
    Expect(File.ReadAllBytes(Path.Combine(db, DbUpdater.FileName)).AsSpan().SequenceEqual(bytes), "取得済みのDBが変わった");
    ExpectNoTemp(db);
    Expect(DbUpdater.LoadForStartup(db).Version == newer, "起動時のDBが取得済みの版ではない");
    return r.Message;
});

// ---- 起動時のDBの選び方 ----

Case("起動時: 取得済みのDBがなければ同梱", dir =>
{
    var (_, db) = Dirs(dir);
    var startup = DbUpdater.LoadForStartup(db);
    Expect(startup.Source == DbSource.Bundled && startup.Version == current, $"起動時のDBが {startup.Source} {startup.Version}");
    return $"{startup.Source} {startup.Version}";
});

Case("起動時: 取得済みのDBが壊れていたら、消して同梱に戻す", dir =>
{
    var (_, db) = Dirs(dir);
    Directory.CreateDirectory(db);
    var path = Path.Combine(db, DbUpdater.FileName);
    File.WriteAllText(path, Json(newer)[..^40]);
    var startup = DbUpdater.LoadForStartup(db);
    Expect(startup.Source == DbSource.Bundled, $"起動時のDBが {startup.Source}");
    Expect(!File.Exists(path), "壊れたファイルが消えていない");
    Expect(File.ReadAllText(ErrorLog.FilePath).Contains("取得済みの用語DBを読めなかった"), "ログに残っていない");
    return $"{startup.Source} {startup.Version}、壊れたファイルは消えた";
});

Case("起動時: 取得済みのDBが読み込みの検証に通らなければ、消して同梱に戻す", dir =>
{
    var (_, db) = Dirs(dir);
    Directory.CreateDirectory(db);
    var path = Path.Combine(db, DbUpdater.FileName);
    File.WriteAllText(path, Json(newer, firstAppears: 9999));
    var startup = DbUpdater.LoadForStartup(db);
    Expect(startup.Source == DbSource.Bundled && !File.Exists(path), $"起動時のDBが {startup.Source}、ファイルが残っている={File.Exists(path)}");
    return $"{startup.Source} {startup.Version}、ファイルは消えた";
});

Case("起動時: 取得済みのDBが同梱より古ければ同梱を使う（ファイルは残す）", dir =>
{
    var (_, db) = Dirs(dir);
    Directory.CreateDirectory(db);
    var path = Path.Combine(db, DbUpdater.FileName);
    File.WriteAllText(path, Json(older));
    var startup = DbUpdater.LoadForStartup(db);
    Expect(startup.Source == DbSource.Bundled && File.Exists(path), $"起動時のDBが {startup.Source}、ファイルがある={File.Exists(path)}");
    return $"{startup.Source} {startup.Version}";
});

Case("取得先に manifest-v1.json そのものを指定しても、その場所から読む", dir =>
{
    var (src, _) = Dirs(dir);
    Publish(src, newer);
    var normalized = DbUpdater.NormalizeSource(Path.Combine(src, DbUpdater.ManifestName));
    Expect(normalized == Path.GetFullPath(src), $"{normalized}");
    return normalized;
});

// ---- ローカルの HTTP サーバーから取得 ----

Case("HTTP: 新しい版を取得する", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, newer);
    server.Folders["/rel/"] = src;
    var r = DbUpdater.Run(server.Url("rel/"), current, db);
    Expect(r.Status == DbUpdateStatus.Updated && r.Db!.Version == newer, $"Updated のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("HTTP: manifest-v1.json の URL を直接指定しても取得できる", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, newer);
    server.Folders["/rel2/"] = src;
    var r = DbUpdater.Run(DbUpdater.NormalizeSource(server.Url("rel2/manifest-v1.json")), current, db);
    Expect(r.Status == DbUpdateStatus.Updated, $"Updated のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("HTTP: 同じ版なら取らない", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, current, writeDb: false);
    server.Folders["/same/"] = src;
    var r = DbUpdater.Run(server.Url("same/"), current, db);
    Expect(r.Status == DbUpdateStatus.UpToDate, $"UpToDate のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("HTTP: 404（manifest がない）", dir =>
{
    var (_, db) = Dirs(dir);
    var r = DbUpdater.Run(server.Url("missing/"), current, db);
    Expect(r.Status == DbUpdateStatus.Failed && r.Message.Contains("HTTP 404"), $"{r.Status}: {r.Message}");
    return r.Message;
});

Case("HTTP: DB本体が 404", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, newer, writeDb: false);
    server.Folders["/nodb/"] = src;
    var r = DbUpdater.Run(server.Url("nodb/"), current, db);
    Expect(r.Status == DbUpdateStatus.Failed && r.Message.Contains("HTTP 404"), $"{r.Status}: {r.Message}");
    ExpectNoTemp(db);
    return r.Message;
});

Case("HTTP: 接続できない（オフライン相当）", dir =>
{
    var (_, db) = Dirs(dir);
    var r = DbUpdater.Run($"http://127.0.0.1:{TestServer.ClosedPort()}/", current, db);
    Expect(r.Status == DbUpdateStatus.Failed, $"{r.Status}: {r.Message}");
    return r.Message;
});

Case("HTTP: 応答がない（全体で10秒の時間切れ）", dir =>
{
    var (_, db) = Dirs(dir);
    var sw = Stopwatch.StartNew();
    var r = DbUpdater.Run(server.Url("hang/"), current, db);
    sw.Stop();
    Expect(r.Status == DbUpdateStatus.Failed && r.Message.Contains("時間切れ"), $"{r.Status}: {r.Message}");
    Expect(sw.Elapsed.TotalSeconds is > 9 and < 12, $"{sw.Elapsed.TotalSeconds:F1} 秒かかった");
    return $"{r.Message}（{sw.Elapsed.TotalSeconds:F1} 秒）";
});

Case("HTTP: DB本体の途中で止まる（全体で10秒の時間切れ）", dir =>
{
    var (src, db) = Dirs(dir);
    Publish(src, newer);
    server.Folders["/slow/"] = src;
    var sw = Stopwatch.StartNew();
    var r = DbUpdater.Run(server.Url("slow/"), current, db);
    sw.Stop();
    Expect(r.Status == DbUpdateStatus.Failed && r.Message.Contains("時間切れ"), $"{r.Status}: {r.Message}");
    Expect(sw.Elapsed.TotalSeconds is > 9 and < 12, $"{sw.Elapsed.TotalSeconds:F1} 秒かかった");
    ExpectNoTemp(db);
    Expect(!File.Exists(Path.Combine(db, DbUpdater.FileName)), "途中までのファイルが置かれた");
    return $"{r.Message}（{sw.Elapsed.TotalSeconds:F1} 秒）";
});

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"すべて通りました（{count} 件）" : $"{failures} 件が通りませんでした（{count} 件中）");
return failures == 0 ? 0 : 1;

// ---- 道具 ----

void Case(string name, Func<string, string> body)
{
    count++;
    var dir = Path.Combine(root, $"{count:00}");
    Directory.CreateDirectory(dir);
    var sw = Stopwatch.StartNew();
    try
    {
        var detail = body(dir);
        Console.WriteLine($"OK  {name}（{sw.Elapsed.TotalSeconds:F1} 秒）");
        Console.WriteLine($"      {detail}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"NG  {name}（{sw.Elapsed.TotalSeconds:F1} 秒）");
        Console.WriteLine($"      {ex.Message}");
    }
}

// 取得に失敗し、何も置かず（一時ファイルも残さず）、ログに残すこと
void FailCase(string name, string messagePart, Action<string> prepare) => Case(name, dir =>
{
    var (src, db) = Dirs(dir);
    prepare(src);
    var logBefore = File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath).Length : 0;
    var r = DbUpdater.Run(src, current, db);
    Expect(r.Status == DbUpdateStatus.Failed, $"Failed のはずが {r.Status}: {r.Message}");
    Expect(r.Message.Contains(messagePart), $"理由に「{messagePart}」がない: {r.Message}");
    Expect(!File.Exists(Path.Combine(db, DbUpdater.FileName)), "DBが置かれた");
    ExpectNoTemp(db);
    Expect(File.ReadAllText(ErrorLog.FilePath).Length > logBefore, "ログに残っていない");
    return r.Message;
});

(string Src, string Db) Dirs(string dir) => (Path.Combine(dir, "release"), Path.Combine(dir, "db"));

static void Expect(bool ok, string what)
{
    if (!ok) throw new Exception(what);
}

static void ExpectNoTemp(string db) =>
    Expect(!Directory.Exists(db) || Directory.GetFiles(db, "*.tmp").Length == 0, "一時ファイルが残っている");

// 配信のフォルダーを作る（DB本体と、その大きさ・SHA-256 を書いた manifest）。DB本体の中身を返す
byte[] Publish(string folder, string version, Action<JsonObject>? editManifest = null, string? json = null, bool writeDb = true)
{
    Directory.CreateDirectory(folder);
    var bytes = Encoding.UTF8.GetBytes(json ?? Json(version));
    if (writeDb) File.WriteAllBytes(Path.Combine(folder, "ja-v1.json"), bytes);
    var manifest = new JsonObject
    {
        ["schema_version"] = 1,
        ["db_version"] = version,
        ["files"] = new JsonObject
        {
            ["ja"] = new JsonObject { ["name"] = "ja-v1.json", ["size"] = (long)bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
        },
    };
    editManifest?.Invoke(manifest);
    File.WriteAllText(Path.Combine(folder, DbUpdater.ManifestName), manifest.ToJsonString());
    return bytes;
}

// 埋め込みのDBの db_version を変えたもの（firstAppears を渡すと、最初の用語の初登場の段階を壊す）
string Json(string version, int? firstAppears = null)
{
    var node = JsonNode.Parse(bundledJson)!.AsObject();
    node["db_version"] = version;
    if (firstAppears is not null) node["terms"]![0]!["first_appears"] = firstAppears;
    return node.ToJsonString();
}

static string Shift(string version, int minutes) =>
    DateTime.ParseExact(version, "yyyy.MM.dd.HHmm", CultureInfo.InvariantCulture).AddMinutes(minutes).ToString("yyyy.MM.dd.HHmm", CultureInfo.InvariantCulture);

/// <summary>
/// 試験用の小さな HTTP サーバー（127.0.0.1 だけ）。Folders に登録した接頭辞のパスをフォルダーから返す。
/// /hang/ は応答しない。/slow/ の DB本体は、先頭だけ送って止まる。
/// </summary>
sealed class TestServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public Dictionary<string, string> Folders { get; } = [];

    public TestServer()
    {
        _listener.Start();
        new Thread(AcceptLoop) { IsBackground = true }.Start();
    }

    public string Url(string path) => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{path}";

    /// <summary>使われていないポート（接続できない URL を作るため）。</summary>
    public static int ClosedPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private void AcceptLoop()
    {
        try
        {
            while (true)
            {
                var client = _listener.AcceptTcpClient();
                new Thread(() => Handle(client)) { IsBackground = true }.Start();
            }
        }
        catch (SocketException)
        {
            // 止めた
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Handle(TcpClient client)
    {
        using var connection = client;
        try
        {
            var stream = client.GetStream();
            var request = new StringBuilder();
            var buffer = new byte[1];
            while (!request.ToString().EndsWith("\r\n\r\n") && stream.Read(buffer) == 1) request.Append((char)buffer[0]);
            var path = request.ToString().Split(' ')[1];

            if (path.StartsWith("/hang/"))
            {
                Thread.Sleep(15000);
                return;
            }
            var prefix = Folders.Keys.FirstOrDefault(path.StartsWith);
            var file = prefix is null ? null : Path.Combine(Folders[prefix], path[prefix.Length..]);
            if (file is null || !File.Exists(file))
            {
                stream.Write("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8);
                return;
            }
            var body = File.ReadAllBytes(file);
            stream.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            if (prefix == "/slow/" && file.EndsWith("ja-v1.json"))
            {
                stream.Write(body.AsSpan(0, 100));
                stream.Flush();
                Thread.Sleep(15000);
                return;
            }
            stream.Write(body);
        }
        catch (IOException)
        {
            // 相手が切った
        }
    }

    public void Dispose() => _listener.Stop();
}
