// アプリの更新を、配布と同じ1ファイルの exe で、差し替えから起動し直しまで通す（2〜4分。うち発行が2回）。
// 1ファイルの exe は、まだ使っていないアセンブリを、使うときに exe のファイルから読む（exe の中の位置で）。動いている exe を差し替えたあとに
// 初めて使うものがあると、新しい exe の同じ位置を読んで失敗する。中の位置がずれるのは、中の dll の大きさが変わったとき（版の数字だけを
// 変えたビルドではずれない）。そこで tools/check/AppSwapHarness を、前の版（1.0.0）と、dll を大きくした新しい版（9.9.9）の2回発行し、
// 位置がずれていることを確かめてから、前の版の exe で本物の AppUpdater と UpdateDialog を動かす（画面の外に、見えないように開く）。
// ユーザーの設定・ログ（%LOCALAPPDATA%\HsrLoreOverlay）には触れない。アプリ本体の exe は起動しない。書き出しは %TEMP%\hsr-lore-appswapcheck。
// 使い方: dotnet run --project tools/check/AppSwapCheck [-- <dotnet publish に足すオプション>]
//   取得済みのパッケージだけで発行するには: dotnet run --project tools/check/AppSwapCheck -- --source $env:USERPROFILE\.nuget\packages
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

Console.OutputEncoding = Encoding.UTF8;
var root = Path.Combine(Path.GetTempPath(), "hsr-lore-appswapcheck");
if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
Directory.CreateDirectory(root);
Console.WriteLine($"書き出し先: {root}");

const string ExeName = "HsrLoreOverlay.exe";
const string NewVersion = "9.9.9";
string[] distFiles = [ExeName, "LICENSE.txt", "THIRD-PARTY-NOTICES.txt"];
var failures = 0;
var count = 0;

// ---- 前の版と新しい版を発行する ----

var harness = Path.GetFullPath(Path.Combine(SourceDir(), "..", "AppSwapHarness", "AppSwapHarness.csproj"));
var oldExe = PublishHarness("old", "1.0.0", pad: false);
var newExe = PublishHarness("new", NewVersion, pad: true);

Case("新しい版の exe は、中のアセンブリの位置が前の版とずれている（ずれていないと、この試しは意味がない）", () =>
{
    var a = BundleEntries(oldExe);
    var b = BundleEntries(newExe);
    const string probe = "System.Diagnostics.Process.dll";
    Expect(a.ContainsKey(probe) && b.ContainsKey(probe), $"{probe} が exe の中にない");
    var moved = a.Count(kv => b.TryGetValue(kv.Key, out var v) && v.Offset != kv.Value.Offset);
    Expect(a[probe].Offset != b[probe].Offset, $"{probe} の位置が同じ（{a[probe].Offset}）");
    return $"{probe}: {a[probe].Offset:N0} → {b[probe].Offset:N0}。位置が変わったもの {moved} / {a.Count}";
});

// ---- 場面 ----

Case("差し替えて新しい版を起動し、閉じて終わる（前の版は Main から戻って終わる）", () =>
{
    var (work, app, source) = Scenario("start");
    var (exit, report) = Run(work, app, source, "start");
    Expect(!report.ContainsKey("fatal"), $"予期しないエラー: {report.GetValueOrDefault("fatal")}");
    Expect(!report.ContainsKey("timeout"), $"止まった: {report.GetValueOrDefault("timeout")}");
    Expect(report.GetValueOrDefault("result") == "OK", $"ダイアログの結果が {report.GetValueOrDefault("result")}（OK のはず）");
    Expect(exit == 0, $"前の版の終了コードが {exit}");
    // 新しい版は前の版が終わったあとも動いている。started.txt は書き終えてから名前を付けるので、できていれば読んでよい
    var started = Path.Combine(work, "started.txt");
    Expect(WaitFor(() => File.Exists(started), TimeSpan.FromSeconds(15)), "新しい版が起動していない");
    var startedArgs = File.ReadAllLines(started);
    string[] expected = ["start", work, source, "--after-update"];
    Expect(startedArgs.SequenceEqual(expected), $"新しい版の起動オプションが違う: {string.Join(" ", startedArgs)}");
    Expect(File.ReadAllBytes(Path.Combine(app, ExeName)).AsSpan().SequenceEqual(File.ReadAllBytes(newExe)), "exe が新しい版になっていない");
    foreach (var name in distFiles) Expect(File.Exists(Path.Combine(app, name + ".old")), $"{name}.old がない（新しい版が起動したときに消すもの）");
    Expect(File.ReadAllText(Path.Combine(app, "LICENSE.txt")) == "new LICENSE.txt", "LICENSE.txt が新しいものになっていない");
    var log = File.ReadAllText(Path.Combine(work, "error.log"));
    Expect(log.Contains($"アプリを {NewVersion} に更新し、起動し直します。"), "ログに「更新し、起動し直します」がない");
    return $"新しい版が起動した（起動オプションを引き継ぎ、{startedArgs[^1]} を付けた）。.old は3つ";
});

Case("差し替えたあとの思わぬ失敗（まだ使っていないアセンブリを読む）でも、元に戻して失敗を出し、ログに残し、閉じられる", () =>
{
    var (work, app, source) = Scenario("start-fails");
    var (exit, report) = Run(work, app, source, "start-fails");
    Expect(!report.ContainsKey("fatal"), $"予期しないエラー: {report.GetValueOrDefault("fatal")}");
    Expect(!report.ContainsKey("timeout"), $"止まった: {report.GetValueOrDefault("timeout")}");
    var shown = report.GetValueOrDefault("failed-shown") ?? "";
    Expect(shown.Contains("FileNotFoundException"), $"失敗の表示に FileNotFoundException がない（位置がずれていない？）: {shown}");
    Expect(report.GetValueOrDefault("load-after-rollback") == "OK", $"元に戻したあとも読めない: {report.GetValueOrDefault("load-after-rollback")}");
    Expect(report.GetValueOrDefault("result") == "Cancel", $"ダイアログの結果が {report.GetValueOrDefault("result")}（閉じる = Cancel のはず）");
    Expect(report.GetValueOrDefault("worker-after-close") == "なし", "取得のスレッドが残っている");
    Expect(exit == 0, $"前の版の終了コードが {exit}");
    Expect(!File.Exists(Path.Combine(work, "started.txt")), "新しい版が起動した");
    Expect(File.ReadAllBytes(Path.Combine(app, ExeName)).AsSpan().SequenceEqual(File.ReadAllBytes(oldExe)), "exe が前の版に戻っていない");
    foreach (var name in distFiles) Expect(!File.Exists(Path.Combine(app, name + ".old")), $"{name}.old が残っている");
    Expect(File.ReadAllText(Path.Combine(app, "LICENSE.txt")) == "old LICENSE.txt", "LICENSE.txt が前のものに戻っていない");
    Expect(!Directory.Exists(Path.Combine(work, "update")), "取得に使ったフォルダーが残っている");
    var log = File.ReadAllText(Path.Combine(work, "error.log"));
    Expect(log.Contains("アプリの更新に失敗しました") && log.Contains("FileNotFoundException"), "ログに失敗と理由（FileNotFoundException）がない");
    return shown;
});

Console.WriteLine();
Console.WriteLine(failures == 0 ? $"すべて合格（{count} 件）" : $"不合格 {failures} 件（{count} 件中）");
return failures == 0 ? 0 : 1;

// ---------------------------------------------------------------- 道具

void Case(string name, Func<string> body)
{
    count++;
    var sw = Stopwatch.StartNew();
    try
    {
        var detail = body();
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

static void Expect(bool ok, string what)
{
    if (!ok) throw new Exception(what);
}

static bool WaitFor(Func<bool> condition, TimeSpan limit)
{
    var sw = Stopwatch.StartNew();
    while (!condition())
    {
        if (sw.Elapsed > limit) return false;
        Thread.Sleep(200);
    }
    return true;
}

static string SourceDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

// AppSwapHarness を1ファイルの exe に発行する。exe の場所を返す
string PublishHarness(string name, string version, bool pad)
{
    var output = Path.Combine(root, "publish-" + name);
    var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
    var start = new ProcessStartInfo(dotnet) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in new[] { "publish", harness, "-o", output, "-nologo", $"-p:SwapCheckVersion={version}", $"-p:SwapCheckPad={(pad ? "true" : "false")}" }) start.ArgumentList.Add(arg);
    foreach (var arg in args) start.ArgumentList.Add(arg);
    Console.WriteLine($"発行: {name}（{version}{(pad ? "、dll を大きくする" : "")}）…");
    var sw = Stopwatch.StartNew();
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    if (process.ExitCode != 0)
    {
        Console.WriteLine(stdout.Result);
        Console.WriteLine(stderr.Result);
        throw new Exception($"発行に失敗しました（{name}、終了コード {process.ExitCode}）");
    }
    var exe = Path.Combine(output, "AppSwapHarness.exe");
    Console.WriteLine($"      {sw.Elapsed.TotalSeconds:F0} 秒、{new FileInfo(exe).Length / 1024.0 / 1024.0:F1} MB");
    return exe;
}

// 前の版のフォルダー（app）と、新しい版の配信のフォルダー（source）を作る
(string Work, string App, string Source) Scenario(string name)
{
    var work = Path.Combine(root, name);
    var app = Path.Combine(work, "app");
    var source = Path.Combine(work, "source");
    Directory.CreateDirectory(app);
    Directory.CreateDirectory(source);
    File.Copy(oldExe, Path.Combine(app, ExeName));
    foreach (var file in distFiles.Skip(1)) File.WriteAllText(Path.Combine(app, file), $"old {file}");

    var zipName = $"HsrLoreOverlay-{NewVersion}.zip";
    var zipPath = Path.Combine(source, zipName);
    using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    {
        zip.CreateEntryFromFile(newExe, ExeName, CompressionLevel.Fastest);
        foreach (var file in distFiles.Skip(1))
        {
            using var w = new StreamWriter(zip.CreateEntry(file).Open());
            w.Write($"new {file}");
        }
    }
    var bytes = File.ReadAllBytes(zipPath);
    var manifest = new JsonObject
    {
        ["schema_version"] = 1,
        ["version"] = NewVersion,
        ["notes_url"] = $"https://github.com/mumogit/hsr-lore-overlay/releases/tag/v{NewVersion}",
        ["files"] = new JsonObject
        {
            ["win-x64"] = new JsonObject { ["name"] = zipName, ["size"] = (long)bytes.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
        },
    };
    File.WriteAllText(Path.Combine(source, "app-manifest-v1.json"), manifest.ToJsonString());
    return (work, app, source);
}

// 前の版の exe を動かし、終わるのを待って、report.txt を読む
static (int Exit, Dictionary<string, string> Report) Run(string work, string app, string source, string scenario)
{
    var start = new ProcessStartInfo(Path.Combine(app, ExeName)) { UseShellExecute = false, WorkingDirectory = app };
    foreach (var arg in new[] { scenario, work, source }) start.ArgumentList.Add(arg);
    // 1ファイルの exe が中のネイティブDLLを展開する先を、%TEMP%\.net（アプリと同じ名前のフォルダー）でなく、作業フォルダーの中にする。
    // 新しい版の役の exe にも引き継がれる
    start.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(work, "extract");
    using var process = Process.Start(start)!;
    if (!process.WaitForExit(TimeSpan.FromSeconds(120)))
    {
        process.Kill();
        throw new Exception("前の版が2分たっても終わらない");
    }
    var report = new Dictionary<string, string>();
    var path = Path.Combine(work, "report.txt");
    if (File.Exists(path))
    {
        foreach (var line in File.ReadAllLines(path))
        {
            var i = line.IndexOf('=');
            if (i > 0) report[line[..i]] = line[(i + 1)..];
        }
    }
    return (process.ExitCode, report);
}

// 1ファイルの exe の中のファイルの一覧（名前 → 位置と大きさ）。exe の中の目印のすぐ前に、一覧の位置が書いてある
static Dictionary<string, (long Offset, long Size)> BundleEntries(string exe)
{
    var bytes = File.ReadAllBytes(exe);
    // 目印（".net core bundle" の SHA-256）
    byte[] signature =
    [
        0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
        0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
    ];
    var at = bytes.AsSpan().IndexOf(signature);
    if (at < 8) throw new InvalidDataException($"1ファイルの exe ではありません: {exe}");
    using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
    reader.BaseStream.Position = BitConverter.ToInt64(bytes, at - 8);
    var major = reader.ReadUInt32();
    reader.ReadUInt32();
    var fileCount = reader.ReadInt32();
    reader.ReadString(); // bundle id
    if (major >= 2)
    {
        for (var i = 0; i < 4; i++) reader.ReadInt64(); // deps.json と runtimeconfig.json の位置と大きさ
        reader.ReadUInt64(); // flags
    }
    var entries = new Dictionary<string, (long, long)>();
    for (var i = 0; i < fileCount; i++)
    {
        var offset = reader.ReadInt64();
        var size = reader.ReadInt64();
        if (major >= 6) reader.ReadInt64(); // 圧縮したときの大きさ
        reader.ReadByte(); // 種類
        entries[reader.ReadString()] = (offset, size);
    }
    return entries;
}
