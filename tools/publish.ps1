<#
.SYNOPSIS
  配布用の exe を作る。release\ に HsrLoreOverlay.exe とライセンスの表示（LICENSE.txt、THIRD-PARTY-NOTICES.txt）と、
  その3つをまとめた配布用の zip（HsrLoreOverlay-<版>.zip）と、アプリの更新の確認に使う app-manifest-v1.json を出力する。

.DESCRIPTION
  .NET ランタイムと用語DBを含めた exe 1つなので、そのまま配れて、ダブルクリックで起動する。
  使う PC に何もインストールしなくてよい。配るときは、exe と2つのテキストをまとめた zip を配る（GitHub Releases に載せる）。
  zip の版は HsrLoreOverlay.csproj の Version から取る。最後に zip の大きさと SHA-256 を表示する。
  リリースには、zip と app-manifest-v1.json の2つを添付する（アプリは起動したときに、最新のリリースの
  app-manifest-v1.json を見て新しい版を知る）。
  LICENSE.txt はアプリ本体の MIT License（リポジトリの LICENSE）。
  THIRD-PARTY-NOTICES.txt は、exe に含まれるほかの作品の表示（用語DBの CC BY-SA 4.0、.NET ランタイムの MIT License と、
  ランタイムが使っている第三者のソフトウェアの表示）。.NET の表示は、発行に使ったランタイムのパッケージ（NuGet のキャッシュ）から取る。
  どちらも UTF-8・CRLF（メモ帳で読める）。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\publish.ps1
#>
param(
    # 出力先（既定: リポジトリ直下の release フォルダー）
    [string]$Output = (Join-Path $PSScriptRoot '..\release')
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repo 'src\HsrLoreOverlay\HsrLoreOverlay.csproj'

# dotnet が PATH にない環境では、標準のインストール先を使う
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw '.NET SDK が見つかりません。.NET 10 SDK をインストールしてください。' }

# 前回の出力が残らないように消してから作る
if (Test-Path $Output) { Remove-Item -Recurse -Force $Output }

& $dotnet publish $project -p:PublishProfile=win-x64 -o $Output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish に失敗しました（終了コード $LASTEXITCODE）" }

# ---- ライセンスの表示 ----

$Output = (Resolve-Path $Output).Path # 下の [IO.File] は PowerShell の今のフォルダーを使わないので、絶対パスにしておく

# テキストを読む（改行は CRLF にそろえる）
function Read-TextFile([string]$path) {
    ([IO.File]::ReadAllText($path, [Text.Encoding]::UTF8)) -replace "`r?`n", "`r`n"
}

# UTF-8（BOM 付き）・CRLF で書く
function Write-TextFile([string]$path, [string]$text) {
    $text = ($text -replace "`r?`n", "`r`n").TrimEnd() + "`r`n"
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding $true))
}

# 発行に使ったランタイムのパッケージ（版と、NuGet のキャッシュの中の場所）。直前の dotnet publish の復元の結果から読む
$assetsFile = Join-Path $repo 'src\HsrLoreOverlay\obj\project.assets.json'
$assets = [IO.File]::ReadAllText($assetsFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
$packages = @($assets.packageFolders.PSObject.Properties.Name)[0]
$downloads = @($assets.project.frameworks.PSObject.Properties | ForEach-Object { $_.Value.downloadDependencies })
function Get-RuntimePack([string]$name) {
    $dep = $downloads | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (-not $dep -or $dep.version -notmatch '^\[([^,\]]+)') { throw "発行に使った $name の版が分かりません（$assetsFile）" }
    $version = $Matches[1]
    $dir = Join-Path $packages "$($name.ToLowerInvariant())\$version"
    if (-not (Test-Path $dir)) { throw "$name $version が NuGet のキャッシュにありません: $dir" }
    $license = Get-ChildItem $dir -File | Where-Object { $_.Name -match '^LICENSE(\.txt)?$' } | Select-Object -First 1
    if (-not $license) { throw "$name $version に LICENSE がありません: $dir" }
    [pscustomobject]@{ Name = $name; Version = $version; Dir = $dir; License = (Read-TextFile $license.FullName) }
}
$netcore = Get-RuntimePack 'Microsoft.NETCore.App.Runtime.win-x64'
$desktop = Get-RuntimePack 'Microsoft.WindowsDesktop.App.Runtime.win-x64'
$netNotices = Join-Path $netcore.Dir 'THIRD-PARTY-NOTICES.TXT'
if (-not (Test-Path $netNotices)) { throw "$($netcore.Name) $($netcore.Version) に THIRD-PARTY-NOTICES.TXT がありません: $($netcore.Dir)" }

# 同梱の用語DBの版
$dbJson = [IO.File]::ReadAllText((Join-Path $repo 'src\HsrLoreOverlay\Data\ja.json'), [Text.Encoding]::UTF8)
$dbVersion = if ($dbJson -match '"db_version"\s*:\s*"([^"]+)"') { $Matches[1] } else { '不明' }

# アプリ本体の MIT License
Write-TextFile (Join-Path $Output 'LICENSE.txt') (Read-TextFile (Join-Path $repo 'LICENSE'))

# ほかの作品の表示。2つのランタイムの MIT License は同じ文なので1回だけ載せる（違っていれば両方載せる）
$rule = '=' * 64
$sameLicense = ($netcore.License.Trim() -replace '\s+', ' ') -eq ($desktop.License.Trim() -replace '\s+', ' ')
$runtimeLicense = if ($sameLicense) {
    "どちらも次の MIT License で提供されています。`r`n`r`n$($netcore.License.Trim())"
} else {
    "それぞれ次のライセンスで提供されています。`r`n`r`n[Microsoft.NETCore.App]`r`n`r`n$($netcore.License.Trim())`r`n`r`n[Microsoft.WindowsDesktop.App]`r`n`r`n$($desktop.License.Trim())"
}
$notices = @"
HSR Lore Overlay（非公式）に含まれる、ほかの作品のライセンスの表示です。
アプリ本体のライセンスは LICENSE.txt にあります。

$rule
1. 用語DB
$rule

exe に埋め込んでいる用語DB（版 $dbVersion）と、自動更新で取得する用語DB（用語と解説の文章など）は、
次のライセンスで提供されています。用語DBのリポジトリが出力したファイルを、手を加えずに使っています。

  作品: hsr-lore-overlay-db（HSR Lore Overlay の用語DB）
  作者: mumo と hsr-lore-overlay-db の貢献者
  出典: https://github.com/mumogit/hsr-lore-overlay-db
  ライセンス: クリエイティブ・コモンズ 表示 - 継承 4.0 国際（CC BY-SA 4.0）
    https://creativecommons.org/licenses/by-sa/4.0/deed.ja

この CC BY-SA 4.0 は、用語DBの解説の文章などに対するものです。
『崩壊：スターレイル』のゲームの名称・用語・キャラクター名などの権利は COGNOSPHERE に帰属し、
このライセンスには含まれません。

$rule
2. .NET ランタイム
$rule

この exe には、.NET ランタイム（Microsoft.NETCore.App $($netcore.Version)）と、
Windows デスクトップのランタイム（Microsoft.WindowsDesktop.App $($desktop.Version)）が含まれています。
$runtimeLicense

$rule
3. .NET ランタイムが使っている第三者のソフトウェア
$rule

.NET ランタイムのパッケージ（$($netcore.Name) $($netcore.Version)）の THIRD-PARTY-NOTICES.TXT をそのまま載せています。

$(Read-TextFile $netNotices)
"@
Write-TextFile (Join-Path $Output 'THIRD-PARTY-NOTICES.txt') $notices

# ---- 配布用の zip ----

# アプリの版（csproj の Version）
$csproj = New-Object Xml.XmlDocument
$csproj.Load($project)
$versionNode = $csproj.SelectSingleNode('/Project/PropertyGroup/Version')
if (-not $versionNode -or -not $versionNode.InnerText.Trim()) { throw "アプリの版（Version）が $project にありません" }
$appVersion = $versionNode.InnerText.Trim()

# exe と2つのテキストを、フォルダーを挟まずに zip の直下に入れる（展開すると、zip と同じ名前のフォルダーに3つが並ぶ）
$distFiles = 'HsrLoreOverlay.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt'
$zipPath = Join-Path $Output "HsrLoreOverlay-$appVersion.zip"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $distFiles) {
        $path = Join-Path $Output $name
        if (-not (Test-Path $path)) { throw "$name がありません: $path" }
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $path, $name, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally {
    $zip.Dispose()
}

function Format-Size([long]$bytes) {
    if ($bytes -ge 1MB) { "$([math]::Round($bytes / 1MB, 1)) MB" } else { "$([math]::Round($bytes / 1KB, 1)) KB" }
}

Write-Host ''
Get-ChildItem $Output | ForEach-Object { Write-Host "$($_.FullName)（$(Format-Size $_.Length)）" }

$zipFile = Get-Item $zipPath
$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()

# ---- アプリの更新の確認に使う manifest ----
# アプリは起動したときに、最新のリリースのこのファイルを見て、今の版より新しければ更新するかを聞く。
# 形は src/HsrLoreOverlay/App/AppUpdater.cs の AppManifest（項目名は小文字とアンダースコア）。UTF-8（BOM なし）で書く
$manifest = [ordered]@{
    schema_version = 1
    version = $appVersion
    notes_url = "https://github.com/mumogit/hsr-lore-overlay/releases/tag/v$appVersion"
    files = [ordered]@{
        'win-x64' = [ordered]@{ name = $zipFile.Name; size = $zipFile.Length; sha256 = $hash }
    }
}
$manifestPath = Join-Path $Output 'app-manifest-v1.json'
[IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding $false))

Write-Host ''
Write-Host "配布用の zip: $($zipFile.Name)"
Write-Host "  大きさ: $(Format-Size $zipFile.Length)（$($zipFile.Length.ToString('N0')) バイト）"
Write-Host "  SHA-256: $hash"
Write-Host "更新の確認に使う manifest: app-manifest-v1.json（版 $appVersion。リリースに zip と一緒に添付する）"
