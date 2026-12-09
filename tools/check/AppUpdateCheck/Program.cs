// アプリの更新（AppUpdater）の確認・取得・差し替えを、一時フォルダーとローカルの HTTP サーバーで試す（約20秒。うち10秒は時間切れの確認）。
// ユーザーの画面にも、ユーザーの設定・取得済みのDB・ログ（%LOCALAPPDATA%\HsrLoreOverlay）にも触れない。書き出しは %TEMP%\hsr-lore-appupdatecheck。
// 使い方: dotnet run --project tools/check/AppUpdateCheck
// 配信する zip の中の exe には、アプリの dll（ファイルの版はアプリと同じ）を HsrLoreOverlay.exe の名前で入れる。
// 新しい版の起動は、AppUpdater.StartOverride で受け取るだけにする（実際には起動しない）。
// 1ファイルの exe で差し替えから起動し直しまでを通す試しは、tools/check/AppSwapCheck。
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using HsrLoreOverlay.App;

Console.OutputEncoding = Encoding.UTF8;
var root = Path.Combine(Path.GetTempPath(), "hsr-lore-appupdatecheck");
if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
Directory.CreateDirectory(root);
ErrorLog.FilePath = Path.Combine(root, "error.log");
// 起動してよいと決めた試しの外で、起動しようとしたら失敗にする
AppUpdater.StartOverride = _ => throw new InvalidOperationException("この試しでは新しい版を起動しないはず");

var appDll = typeof(AppUpdater).Assembly.Location;
var exeVersion = FileVersionInfo.GetVersionInfo(appDll).ProductVersion!.Split('+')[0];
Console.WriteLine($"配信する exe の版: {exeVersion}（アプリの dll を使う）");
Console.WriteLine($"書き出し先: {root}");
Console.WriteLine();

using var server = new TestServer();
var failures = 0;
var count = 0;

// ---- 版の比べ方 ----

Case("版の比べ方（正式版は同じ数の試験版より新しい）", _ =>
{
    (string A, string B, int Sign)[] table =
    [
        ("1.0.1", "1.0.0", 1), ("1.0.0", "1.0.1", -1), ("1.0.0", "1.0.0", 0),
        ("1.0.0", "1.0.0-rc1", 1), ("1.0.0-rc1", "1.0.0", -1), ("1.0.0-rc2", "1.0.0-rc1", 1),
        ("1.10.0", "1.9.0", 1), ("2.0.0", "1.99.99", 1), ("1.0.1-rc1", "1.0.0", 1),
    ];
    foreach (var (a, b, sign) in table)
    {
        var c = Math.Sign(AppUpdater.CompareVersions(a, b));
        Expect(c == sign, $"{a} と {b} の比べた結果が {c}（{sign} のはず）");
    }
    foreach (var bad in new[] { "v1.0.0", "1.0", "1.0.0.0", "", "1.0.0-", "1.0.0+abc" }) Expect(!AppUpdater.IsVersion(bad), $"「{bad}」を版として受け付けた");
    return $"{table.Length} 組と、形の違う {6} 件";
});

// ---- 新しい版があるか ----

Case("新しい版があれば知らせる（フォルダーから）", dir =>
{
    var src = Publish(Path.Combine(dir, "release"), exeVersion);
    var r = AppUpdater.Check(src, "0.9.0");
    Expect(r.Status == AppUpdateStatus.Available && r.Manifest?.Version == exeVersion, $"Available のはずが {r.Status}: {r.Message}");
    Expect(AppUpdater.SafeNotesUrl(r.Manifest!) is not null, "リリースノートの URL を受け付けない");
    return r.Message;
});

Case("新しい版があれば知らせる（HTTP）", dir =>
{
    Publish(Path.Combine(dir, "release"), exeVersion);
    var r = AppUpdater.Check(Serve(dir), "0.9.0");
    Expect(r.Status == AppUpdateStatus.Available, $"Available のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("試験版から正式版へは知らせる（1.0.0-rc1 → 1.0.0）", dir =>
{
    var src = Publish(Path.Combine(dir, "release"), "1.0.0");
    var r = AppUpdater.Check(src, "1.0.0-rc1");
    Expect(r.Status == AppUpdateStatus.Available, $"Available のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("同じ版なら知らせない", dir =>
{
    var src = Publish(Path.Combine(dir, "release"), exeVersion);
    var r = AppUpdater.Check(src, exeVersion);
    Expect(r.Status == AppUpdateStatus.UpToDate, $"UpToDate のはずが {r.Status}: {r.Message}");
    return r.Message;
});

Case("配信のほうが古ければ知らせない", dir =>
{
    var src = Publish(Path.Combine(dir, "release"), "0.9.0");
    var r = AppUpdater.Check(src, exeVersion);
    Expect(r.Status == AppUpdateStatus.UpToDate, $"UpToDate のはずが {r.Status}: {r.Message}");
    return r.Message;
});

CheckFails("manifest がない（404。公開の前のリポジトリと同じ）", "404", dir => { Directory.CreateDirectory(Path.Combine(dir, "release")); return Serve(dir); });
CheckFails("manifest が JSON でない", "形式", dir => Publish(Path.Combine(dir, "release"), exeVersion, json: "<html>not found</html>"));
CheckFails("manifest に win-x64 がない", "win-x64", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["files"] = new JsonObject()));
CheckFails("schema_version が 2", "schema_version", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["schema_version"] = 2));
CheckFails("version の形が違う（v を付けた）", "version", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["version"] = "v9.0.0"));
CheckFails("ファイル名にフォルダーを含む", "ファイル名", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["files"]!["win-x64"]!["name"] = "../HsrLoreOverlay.zip"));
CheckFails("つながらない（ポートが閉じている）", "", _ => $"http://127.0.0.1:{TestServer.ClosedPort()}/");
Case("応答がないときは10秒で打ち切る", _ =>
{
    var sw = Stopwatch.StartNew();
    var r = AppUpdater.Check(server.Url("hang/"), "0.9.0");
    Expect(r.Status == AppUpdateStatus.Failed, $"Failed のはずが {r.Status}");
    Expect(sw.Elapsed < TimeSpan.FromSeconds(13), $"{sw.Elapsed.TotalSeconds:F1} 秒かかった");
    return $"{sw.Elapsed.TotalSeconds:F1} 秒: {r.Message}";
});

// ---- 取得して差し替える ----

Case("新しい版に渡す起動オプション（引き継いで --after-update を付ける。重ねない）", _ =>
{
    var a = AppUpdater.RestartArguments(["--db-update-url", "http://x/", "--after-update", "--app-update-url", "C:\\a b"]);
    string[] expected = ["--db-update-url", "http://x/", "--app-update-url", "C:\\a b", "--after-update"];
    Expect(a.SequenceEqual(expected), $"違う: {string.Join(" ", a)}");
    Expect(AppUpdater.RestartArguments([]).SequenceEqual(["--after-update"]), "オプションがないとき");
    return string.Join(" ", a);
});

Case("取得・確かめ・差し替え・起動（HTTP）。前の版は .old に残り、CleanUp で消える", dir =>
{
    var (app, update) = AppDirs(dir);
    Publish(Path.Combine(dir, "release"), exeVersion);
    var src = Serve(dir);
    var manifest = AppUpdater.Check(src, "0.9.0").Manifest ?? throw new Exception("manifest を読めない");
    var reported = new List<(long, long)>();
    var started = new List<ProcessStartInfo>();
    using (Starting(info =>
    {
        // 起動するときには、もう差し替わっている
        Expect(File.ReadAllBytes(Path.Combine(app, AppUpdater.ExeName)).AsSpan().SequenceEqual(File.ReadAllBytes(appDll)), "起動の前に差し替わっていない");
        started.Add(info);
        return null;
    }))
    {
        AppUpdater.Update(src, manifest, app, update, ["--db", "x.json", "--after-update"], (d, t) => reported.Add((d, t)), CancellationToken.None);
    }
    Expect(started.Count == 1, $"起動が {started.Count} 回");
    var s = started[0];
    Expect(s.FileName == Path.Combine(app, AppUpdater.ExeName) && s.WorkingDirectory == app && !s.UseShellExecute, $"起動のしかたが違う: {s.FileName}（{s.WorkingDirectory}）");
    Expect(s.ArgumentList.SequenceEqual(["--db", "x.json", "--after-update"]), $"起動オプションが違う: {string.Join(" ", s.ArgumentList)}");
    Expect(File.ReadAllBytes(Path.Combine(app, AppUpdater.ExeName)).AsSpan().SequenceEqual(File.ReadAllBytes(appDll)), "exe が新しいものになっていない");
    foreach (var name in AppUpdater.DistFiles)
    {
        Expect(File.ReadAllText(Path.Combine(app, name + AppUpdater.OldSuffix)) == $"old {name}", $"{name}.old が前のものでない");
    }
    Expect(File.ReadAllText(Path.Combine(app, "LICENSE.txt")) == "new LICENSE.txt", "LICENSE.txt が新しいものになっていない");
    Expect(File.Exists(Path.Combine(app, "settings.json")), "ほかのファイルが消えた");
    Expect(reported.Count >= 2 && reported[^1].Item1 == reported[^1].Item2, "進み具合が最後まで届いていない");
    Expect(!Directory.EnumerateFiles(update, "*.tmp", SearchOption.AllDirectories).Any(), "一時ファイルが残っている");
    AppUpdater.CleanUp(app, update);
    Expect(!Directory.EnumerateFiles(app, "*" + AppUpdater.OldSuffix).Any(), ".old が残っている");
    Expect(!Directory.Exists(update), "取得に使ったフォルダーが残っている");
    return $"進み具合の知らせ {reported.Count} 回、{manifest.Files[AppUpdater.Platform].Size:N0} バイト、起動オプション {string.Join(" ", s.ArgumentList)}";
});

PrepareFails("SHA-256 が違う", "SHA-256", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["files"]!["win-x64"]!["sha256"] = new string('0', 64)));
PrepareFails("大きさが manifest より小さい", "大きさ", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["files"]!["win-x64"]!["size"] = (long)m["files"]!["win-x64"]!["size"]! + 10));
PrepareFails("大きさが manifest より大きい", "大きさ", dir => Publish(Path.Combine(dir, "release"), exeVersion, m => m["files"]!["win-x64"]!["size"] = (long)m["files"]!["win-x64"]!["size"]! - 10));
PrepareFails("zip がない（404）", "404", dir => Publish(Path.Combine(dir, "release"), exeVersion, writeZip: false));
PrepareFails("取り出した exe の版が manifest と違う", "版", dir => Publish(Path.Combine(dir, "release"), "99.0.0"));
PrepareFails("zip に THIRD-PARTY-NOTICES.txt がない", "THIRD-PARTY-NOTICES.txt", dir => Publish(Path.Combine(dir, "release"), exeVersion, skipEntry: "THIRD-PARTY-NOTICES.txt"));
PrepareFails("zip の中でフォルダーを挟んでいる", "zip に", dir => Publish(Path.Combine(dir, "release"), exeVersion, entryPrefix: "HsrLoreOverlay/"));

Case("書き込めないフォルダーでは、取得する前に止める", dir =>
{
    var (app, update) = AppDirs(dir);
    var src = Publish(Path.Combine(dir, "release"), exeVersion);
    var manifest = AppUpdater.Check(src, "0.9.0").Manifest!;
    var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles, AccessControlType.Deny);
    var info = new DirectoryInfo(app);
    var acl = info.GetAccessControl();
    acl.AddAccessRule(rule);
    info.SetAccessControl(acl);
    try
    {
        var ex = Throws(() => AppUpdater.Prepare(src, manifest, app, update, null, CancellationToken.None));
        Expect(ex is UnauthorizedAccessException && ex.Message.Contains("書き込めません"), $"理由が違う: {ex.GetType().Name} {ex.Message}");
        Expect(!Directory.Exists(update), "取得してしまった");
        ExpectUntouched(app);
        return ex.Message;
    }
    finally
    {
        acl.RemoveAccessRule(rule);
        info.SetAccessControl(acl);
    }
});

Case("差し替えの途中で失敗したら元に戻す（ファイルを開いたままにする）", dir =>
{
    var (app, update) = AppDirs(dir);
    var src = Publish(Path.Combine(dir, "release"), exeVersion);
    var manifest = AppUpdater.Check(src, "0.9.0").Manifest!;
    Exception ex;
    // 3つめのファイルを、ほかから名前を変えられないように開いておく
    using (new FileStream(Path.Combine(app, "THIRD-PARTY-NOTICES.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        ex = Throws(() => AppUpdater.Update(src, manifest, app, update, ["--after-update"], null, CancellationToken.None));
    }
    Expect(ex is IOException && ex.Message.Contains("差し替えられません"), $"理由が違う: {ex.GetType().Name} {ex.Message}");
    ExpectUntouched(app);
    AppUpdater.CleanUp(app, update);
    Expect(!Directory.Exists(update), "取得に使ったフォルダーが残っている");
    return ex.Message;
});

Case("取得の途中で取り消せる", dir =>
{
    var (app, update) = AppDirs(dir);
    Publish(Path.Combine(dir, "release"), exeVersion);
    server.Folders["/slow/"] = Path.Combine(dir, "release");
    var src = server.Url("slow/");
    var manifest = AppUpdater.Check(src, "0.9.0").Manifest!;
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
    var sw = Stopwatch.StartNew();
    var ex = Throws(() => AppUpdater.Prepare(src, manifest, app, update, null, cancel.Token));
    Expect(ex is OperationCanceledException, $"OperationCanceledException のはずが {ex.GetType().Name}: {ex.Message}");
    Expect(sw.Elapsed < TimeSpan.FromSeconds(5), $"{sw.Elapsed.TotalSeconds:F1} 秒かかった");
    Expect(!Directory.EnumerateFiles(update, "*", SearchOption.AllDirectories).Any(), "取得の途中のファイルが残っている");
    ExpectUntouched(app);
    return $"{sw.Elapsed.TotalSeconds:F1} 秒で止まった";
});

StartFails("新しい版を起動できなければ元に戻す", new Win32Exception(193), "起動できません");
// 差し替えたあとに、まだ使っていないアセンブリを読もうとしたとき（1ファイルの exe では、Message が空の FileNotFoundException になる）
StartFails("起動の思わぬ失敗（Message が空の FileNotFoundException）でも元に戻す", new FileNotFoundException("", "System.Example, Version=10.0.0.0"),
           "FileNotFoundException: System.Example");

Case("Message が空の例外の要約（画面に出す文）", _ =>
{
    var a = ErrorLog.Summary(new FileNotFoundException("", "System.Diagnostics.Process, Version=10.0.0.0"));
    Expect(a == "FileNotFoundException: System.Diagnostics.Process, Version=10.0.0.0", $"違う: {a}");
    Expect(ErrorLog.Summary(new IOException("理由")) == "理由", "Message があるときは Message");
    Expect(ErrorLog.Summary(null) == "", "null のとき");
    Expect(AppUpdater.Reason(new FileNotFoundException("", "X")) == "FileNotFoundException: X", "Reason でも同じ");
    return a;
});

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"すべて合格（{count} 件）" : $"不合格 {failures} 件（{count} 件中）");
return failures == 0 ? 0 : 1;

// ---------------------------------------------------------------- 道具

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

// 確かめに失敗して、何も出さずにログに残すこと
void CheckFails(string name, string messagePart, Func<string, string> prepare) => Case(name, dir =>
{
    var src = prepare(dir);
    var logBefore = File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath).Length : 0;
    var r = AppUpdater.Check(src, "0.9.0");
    Expect(r.Status == AppUpdateStatus.Failed && r.Manifest is null, $"Failed のはずが {r.Status}: {r.Message}");
    Expect(r.Message.Contains(messagePart), $"理由に「{messagePart}」がない: {r.Message}");
    Expect(File.ReadAllText(ErrorLog.FilePath).Length > logBefore, "ログに残っていない");
    return r.Message;
});

// 取得か取り出しに失敗して、アプリのフォルダーに手を付けず、取得の途中のものを残さないこと
void PrepareFails(string name, string messagePart, Func<string, string> prepare) => Case(name, dir =>
{
    var (app, update) = AppDirs(dir);
    prepare(dir);
    var src = Serve(dir);
    var r = AppUpdater.Check(src, "0.9.0");
    var manifest = r.Manifest ?? throw new Exception($"manifest を読めない: {r.Message}");
    var ex = Throws(() => AppUpdater.Prepare(src, manifest, app, update, null, CancellationToken.None));
    Expect(ex is InvalidDataException or IOException, $"失敗の種類が違う: {ex.GetType().Name} {ex.Message}");
    Expect(ex.Message.Contains(messagePart), $"理由に「{messagePart}」がない: {ex.Message}");
    Expect(!Directory.EnumerateFiles(update, "*.tmp", SearchOption.AllDirectories).Any(), "一時ファイルが残っている");
    ExpectUntouched(app);
    AppUpdater.CleanUp(app, update);
    Expect(!Directory.Exists(update), "取得に使ったフォルダーが残っている");
    return ex.Message;
});

// 差し替えたあとの起動に失敗して、元に戻し、理由を書いた IOException を投げること
void StartFails(string name, Exception failure, string messagePart) => Case(name, dir =>
{
    var (app, update) = AppDirs(dir);
    var src = Publish(Path.Combine(dir, "release"), exeVersion);
    var manifest = AppUpdater.Check(src, "0.9.0").Manifest!;
    var extracted = AppUpdater.Prepare(src, manifest, app, update, null, CancellationToken.None);
    Exception ex;
    using (Starting(_ => throw failure)) ex = Throws(() => AppUpdater.InstallAndStart(extracted, app, ["--after-update"]));
    Expect(ex is IOException && ex.InnerException == failure, $"失敗の種類が違う: {ex.GetType().Name} {ex.Message}");
    Expect(ex.Message.Contains(messagePart) && ex.Message.Contains("今の版のまま"), $"理由に「{messagePart}」がない: {ex.Message}");
    Expect(AppUpdater.IsExpected(ex), "想定した失敗として扱われない");
    ExpectUntouched(app);
    return ex.Message;
});

// この中だけ、新しい版の起動の代わりに start を呼ぶ
IDisposable Starting(Func<ProcessStartInfo, Process?> start)
{
    var before = AppUpdater.StartOverride;
    AppUpdater.StartOverride = start;
    return new Restore(() => AppUpdater.StartOverride = before);
}

// アプリのフォルダー（前の版の3つのファイルと、ほかのファイル）と、取得に使うフォルダー
(string App, string Update) AppDirs(string dir)
{
    var app = Path.Combine(dir, "app");
    Directory.CreateDirectory(app);
    foreach (var name in AppUpdater.DistFiles) File.WriteAllText(Path.Combine(app, name), $"old {name}");
    File.WriteAllText(Path.Combine(app, "settings.json"), "{}");
    return (app, Path.Combine(dir, "update"));
}

static void ExpectUntouched(string app)
{
    foreach (var name in AppUpdater.DistFiles)
    {
        Expect(File.ReadAllText(Path.Combine(app, name)) == $"old {name}", $"{name} が前のものでない");
        Expect(!File.Exists(Path.Combine(app, name + AppUpdater.OldSuffix)), $"{name}.old が残っている");
    }
    Expect(Directory.GetFiles(app).Length == AppUpdater.DistFiles.Length + 1, "アプリのフォルダーにファイルが増えた");
}

static Exception Throws(Action action)
{
    try
    {
        action();
    }
    catch (Exception ex)
    {
        return ex;
    }
    throw new Exception("失敗するはずが成功した");
}

static void Expect(bool ok, string what)
{
    if (!ok) throw new Exception(what);
}

// dir\release を HTTP で配る URL
string Serve(string dir)
{
    var prefix = $"/{Path.GetFileName(dir)}/";
    server.Folders[prefix] = Path.Combine(dir, "release");
    return server.Url(prefix.TrimStart('/'));
}

// 配信のフォルダーを作る（zip と app-manifest-v1.json）。フォルダーを返す
string Publish(string folder, string version, Action<JsonObject>? editManifest = null, string? json = null, bool writeZip = true,
               string? skipEntry = null, string entryPrefix = "")
{
    Directory.CreateDirectory(folder);
    var zipName = $"HsrLoreOverlay-{version}.zip";
    var zipPath = Path.Combine(folder, zipName);
    using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    {
        foreach (var name in AppUpdater.DistFiles)
        {
            if (name == skipEntry) continue;
            if (name == AppUpdater.ExeName) zip.CreateEntryFromFile(appDll, entryPrefix + name);
            else
            {
                using var w = new StreamWriter(zip.CreateEntry(entryPrefix + name).Open());
                w.Write($"new {name}");
            }
        }
    }
    var bytes = File.ReadAllBytes(zipPath);
    if (!writeZip) File.Delete(zipPath);
    var manifest = new JsonObject
    {
        ["schema_version"] = 1,
        ["version"] = version,
        ["notes_url"] = $"https://github.com/mumogit/hsr-lore-overlay/releases/tag/v{version}",
        ["files"] = new JsonObject
        {
            ["win-x64"] = new JsonObject { ["name"] = zipName, ["size"] = (long)bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
        },
    };
    editManifest?.Invoke(manifest);
    File.WriteAllText(Path.Combine(folder, AppUpdater.ManifestName), json ?? manifest.ToJsonString());
    return folder;
}

sealed class Restore(Action action) : IDisposable
{
    public void Dispose() => action();
}

/// <summary>
/// 試験用の小さな HTTP サーバー（127.0.0.1 だけ）。Folders に登録した接頭辞のパスをフォルダーから返す。
/// /hang/ は応答しない。/slow/ の zip は、先頭だけ送って止まる。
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
            stream.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            if (prefix == "/slow/" && file.EndsWith(".zip"))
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
