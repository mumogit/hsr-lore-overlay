// 設定まわり（Windows の起動時に開始する設定、設定とデータを消す、増えた用語の数え方）を試す（数秒）。
// ユーザーの画面にも、ユーザーの設定・取得済みのDB・ログにも触れない。書き出しは %TEMP%\hsr-lore-settingscheck。
// Run（HKCU\Software\Microsoft\Windows\CurrentVersion\Run）には、アプリの値（HsrLoreOverlay）とは別の名前で書き、終わったら消す。
// 使い方: dotnet run --project tools/check/SettingsCheck
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HsrLoreOverlay.App;
using HsrLoreOverlay.Db;
using Microsoft.Win32;

Console.OutputEncoding = Encoding.UTF8;
var root = Path.Combine(Path.GetTempPath(), "hsr-lore-settingscheck");
if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
Directory.CreateDirectory(root);
ErrorLog.FilePath = Path.Combine(root, "error.log");
StartupRegistration.ValueName = $"HsrLoreOverlay-SettingsCheck-{Environment.ProcessId}";
var testDb = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "TestData", "test-db.json"));
Console.WriteLine($"Run に書く名前: {StartupRegistration.ValueName}（終わったら消す）");
Console.WriteLine($"書き出し先: {root}");
Console.WriteLine();

var failures = 0;
var count = 0;
try
{
    // ---- Windows の起動時に開始する ----

    Case("オンにすると、exe のパスを --startup 付きで書く", _ =>
    {
        Expect(!StartupRegistration.IsEnabled, "はじめからオンになっている");
        Expect(StartupRegistration.Enable(@"C:\Apps\HSR Lore\HsrLoreOverlay.exe") is null, "書けない");
        var value = ReadRaw();
        Expect(value == "\"C:\\Apps\\HSR Lore\\HsrLoreOverlay.exe\" --startup", $"書いた値が違う: {value}");
        Expect(StartupRegistration.IsEnabled, "オンと読めない");
        return value!;
    });

    Case("同じ exe なら書き直さない。別の場所の exe なら書き直す", _ =>
    {
        Expect(!StartupRegistration.Refresh(@"C:\Apps\HSR Lore\HsrLoreOverlay.exe"), "同じなのに書き直した");
        Expect(StartupRegistration.Refresh(@"D:\Moved\HsrLoreOverlay.exe"), "動かしたのに書き直さない");
        var value = ReadRaw();
        Expect(value == "\"D:\\Moved\\HsrLoreOverlay.exe\" --startup", $"書き直した値が違う: {value}");
        return value!;
    });

    Case("オフにすると消す。オフのときは書き直さない", _ =>
    {
        Expect(StartupRegistration.Disable() is null, "消せない");
        Expect(ReadRaw() is null && !StartupRegistration.IsEnabled, "残っている");
        Expect(StartupRegistration.Disable() is null, "ないものを消して失敗した");
        Expect(!StartupRegistration.Refresh(@"D:\Moved\HsrLoreOverlay.exe") && ReadRaw() is null, "オフなのに書いた");
        return "消えた";
    });

    // ---- 設定とデータを消す ----

    Case("設定とデータのフォルダーと Run の値を消す", dir =>
    {
        var settings = Path.Combine(dir, "Roaming", "HsrLoreOverlay");
        var local = Path.Combine(dir, "Local", "HsrLoreOverlay");
        Directory.CreateDirectory(settings);
        Directory.CreateDirectory(Path.Combine(local, "db"));
        File.WriteAllText(Path.Combine(settings, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(local, "error.log"), "log");
        File.WriteAllText(Path.Combine(local, "db", "ja-v1.json"), "{}");
        var exeDir = Path.Combine(dir, "app");
        Directory.CreateDirectory(exeDir);
        File.WriteAllText(Path.Combine(exeDir, "HsrLoreOverlay.exe"), "exe");
        StartupRegistration.Enable(Path.Combine(exeDir, "HsrLoreOverlay.exe"));
        var logBefore = File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath).Length : 0;
        var result = DataCleaner.DeleteAll([settings, local, Path.Combine(dir, "nothing-here")]);
        Expect(result.Count == 0, $"消せなかったものがある: {string.Join(" / ", result)}");
        Expect(!Directory.Exists(settings) && !Directory.Exists(local), "フォルダーが残っている");
        Expect(ReadRaw() is null, "Run の値が残っている");
        Expect(File.Exists(Path.Combine(exeDir, "HsrLoreOverlay.exe")), "exe のフォルダーまで消した");
        Expect((File.Exists(ErrorLog.FilePath) ? File.ReadAllText(ErrorLog.FilePath).Length : 0) == logBefore, "消したあとにログを書いた");
        return "2つのフォルダーと Run の値が消え、exe は残った";
    });

    Case("開いたままのファイルがあれば、消せなかったものとして知らせる", dir =>
    {
        var local = Path.Combine(dir, "Local", "HsrLoreOverlay");
        Directory.CreateDirectory(local);
        var log = Path.Combine(local, "error.log");
        File.WriteAllText(log, "log");
        List<string> result;
        using (new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = DataCleaner.DeleteAll([local]);
        }
        Expect(result.Count == 1 && result[0].StartsWith(local), $"知らせが違う: {string.Join(" / ", result)}");
        return result[0];
    });

    // ---- 増えた用語 ----

    Case("前の版にない用語を覚え、進行度までの数だけ数える", dir =>
    {
        var after = TermDb.Load(testDb, DbSource.Downloaded);
        var node = JsonNode.Parse(File.ReadAllText(testDb))!.AsObject();
        node["db_version"] = "2026.01.01.0000";
        var terms = node["terms"]!.AsArray();
        // 初登場が最初の段階の用語を2つと、後の段階の用語を1つ消したものを、前の版にする
        var removed = new List<string>();
        foreach (var pick in new Func<JsonNode, bool>[] { t => (int)t!["first_appears"]! == 0, t => (int)t!["first_appears"]! == 0, t => (int)t!["first_appears"]! > 0 })
        {
            var t = terms.First(x => pick(x!) && !removed.Contains((string)x!["id"]!))!;
            removed.Add((string)t["id"]!);
            terms.Remove(t);
        }
        var beforePath = Path.Combine(dir, "before.json");
        File.WriteAllText(beforePath, node.ToJsonString());
        var before = TermDb.Load(beforePath);

        var added = DbAddedTerms.Between(before, after);
        Expect(added.From == "2026.01.01.0000" && added.To == after.Version && !added.Shown, "版か Shown が違う");
        Expect(added.Ids.Order().SequenceEqual(removed.Order()), $"覚えた id が違う: {string.Join(",", added.Ids)}");
        Expect(added.CountFor(after, 0) == 2, $"最初の段階までで {added.CountFor(after, 0)} 件（2 件のはず）");
        Expect(added.CountFor(after, after.Stages.Count - 1) == 3, $"最後の段階までで {added.CountFor(after, after.Stages.Count - 1)} 件（3 件のはず）");
        Expect(added.CountFor(before, 0) is null, "違う版で数えた");
        return $"増えた {added.Ids.Count} 件（最初の段階までに出るのは 2 件）";
    });

    Case("settings.json に db_added として書き、読み戻せる", _ =>
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };
        var settings = new Settings { DbAdded = new DbAddedTerms { From = "a", To = "b", Ids = ["t1", "t2"], Shown = true } };
        var json = JsonSerializer.Serialize(settings, options);
        var node = JsonNode.Parse(json)!;
        Expect(node["db_added"]?["ids"]?.AsArray().Count == 2 && (bool)node["db_added"]!["shown"]!, $"形が違う: {json}");
        var back = JsonSerializer.Deserialize<Settings>(json, options)!;
        Expect(back.DbAdded is { From: "a", To: "b", Shown: true } d && d.Ids.SequenceEqual(["t1", "t2"]), "読み戻せない");
        var old = JsonSerializer.Deserialize<Settings>("{\"hotkey\":\"Alt+D\"}", options)!;
        Expect(old.DbAdded is null, "前の形の settings.json で db_added が空にならない");
        return node["db_added"]!.ToJsonString();
    });
}
finally
{
    StartupRegistration.Disable();
    Console.WriteLine();
    Console.WriteLine(ReadRaw() is null ? "Run の試しの値は消しました" : "Run の試しの値が残っています。手で消してください");
}

Console.WriteLine(failures == 0 ? $"すべて合格（{count} 件）" : $"不合格 {failures} 件（{count} 件中）");
return failures == 0 ? 0 : 1;

string? ReadRaw()
{
    using var key = Registry.CurrentUser.OpenSubKey(StartupRegistration.RunKey);
    return key?.GetValue(StartupRegistration.ValueName) as string;
}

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

static void Expect(bool ok, string what)
{
    if (!ok) throw new Exception(what);
}
