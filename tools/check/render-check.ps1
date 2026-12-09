<#
.SYNOPSIS
  OCR とハイライトの確認。スクリーンショットをすべて --render で読み取り、正解の一覧と比べる。

.DESCRIPTION
  -ScreenShots のフォルダーの *.png（正解は同じ名前の .expected.txt。写っている用語の名前を1行に1つ）を、
  テスト用のDB（tools\TestData\test-db.json）と進行度 luofu-3 で読み取る。「<名前>_undim.png」があれば、そちら（暗くなっていない画像）を使う。
  スクリーンショットには UID とプレイヤー名が写るので、リポジトリには入れていない。自分のゲームの画面で撮った画像と正解のファイルを
  1つのフォルダーに入れて渡す（docs/test-plan.md の2章）。-ScreenShots を省くと、元のチェックアウト（git worktree から実行しても）の
  tools の下にある、git 管理外の ScreenShot フォルダーを探す。
  スクリーンショットには UID などが写るので、書き出す画像はリポジトリの外（既定: %TEMP%\hsr-lore-render）に置く。
  結果は docs/test-plan.md の「合格の基準」と比べる。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\check\render-check.ps1 -Exe <ビルドした HsrLoreOverlay.exe> -ScreenShots <画像と正解のフォルダー>
#>
param(
    # 確かめる exe（ビルドの出力先の HsrLoreOverlay.exe）
    [Parameter(Mandatory)][string]$Exe,
    # 書き出し先（r1.png と r1.txt …）
    [string]$Out = (Join-Path $env:TEMP 'hsr-lore-render'),
    # スクリーンショットと正解のフォルダー（既定: 元のチェックアウトの tools の下の、git 管理外の ScreenShot フォルダー）
    [string]$ScreenShots
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Exe = (Resolve-Path $Exe).Path
if (-not $ScreenShots) {
    $main = (git -C $repo worktree list --porcelain | Select-String '^worktree ' | Select-Object -First 1).ToString().Substring(9)
    $found = Get-ChildItem (Join-Path $main 'tools') -Directory -Depth 1 -Filter 'ScreenShot' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $found) { throw 'スクリーンショットのフォルダーがありません。自分で撮った画像と正解のファイル（.expected.txt）のフォルダーを -ScreenShots で渡してください（docs/test-plan.md の2章）。' }
    $ScreenShots = $found.FullName
}
if (-not (Test-Path $ScreenShots)) { throw "スクリーンショットのフォルダーがありません: $ScreenShots" }
$db = Join-Path $repo 'tools\TestData\test-db.json'
New-Item -ItemType Directory -Force $Out | Out-Null

$sumExpected = 0; $sumFound = 0; $sumExtra = 0; $i = 0
$files = Get-ChildItem $ScreenShots -Filter *.png | Where-Object { $_.BaseName -notlike '*_undim' } | Sort-Object Name
foreach ($f in $files) {
    $i++
    $img = $f.FullName
    $undim = Join-Path $f.DirectoryName ($f.BaseName + '_undim.png')
    if (Test-Path $undim) { $img = $undim }
    $expectedFile = [IO.Path]::ChangeExtension($img, '.expected.txt')
    if (-not (Test-Path $expectedFile)) { Write-Host "r${i} $($f.BaseName): 正解の一覧（.expected.txt）がないので飛ばします"; continue }

    $png = Join-Path $Out "r$i.png"
    $txt = [IO.Path]::ChangeExtension($png, '.txt')
    if (Test-Path $txt) { Remove-Item $txt }
    # 画面を持つアプリは、出力をパイプでつなぐと終わるまで待つ
    & $Exe --db $db --progress luofu-3 --image $img --render $png | Out-Null
    if (-not (Test-Path $txt)) { Write-Host "r${i} $($f.BaseName): 読み取りの結果がありません（終了コード $LASTEXITCODE）"; continue }

    $report = @(Get-Content -Encoding UTF8 $txt)
    $expected = @(Get-Content -Encoding UTF8 $expectedFile | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    $hits = @($report | Where-Object { $_ -match ' @ ' } | ForEach-Object { $_.Trim() -replace ' @ .*$', '' })
    $found = @($hits | ForEach-Object { $_ -replace '（.*?）$', '' } | Sort-Object -Unique)
    $miss = @($expected | Where-Object { $found -notcontains $_ })
    $extra = @($found | Where-Object { $expected -notcontains $_ })
    $time = if ($report.Count -gt 2) { $report[2] } else { $report -join ' ' }

    $sumExpected += $expected.Count; $sumFound += $expected.Count - $miss.Count; $sumExtra += $extra.Count
    Write-Host ("r{0} {1}: {2}/{3}  ハイライト {4} 箇所  {5}" -f $i, $f.BaseName, ($expected.Count - $miss.Count), $expected.Count, $hits.Count, $time)
    if ($miss.Count -gt 0) { Write-Host "   取りこぼし: $($miss -join ' ')" }
    if ($extra.Count -gt 0) { Write-Host "   正解にない検出: $($extra -join ' ')" }
}
Write-Host ''
Write-Host ("合計: {0}/{1} 検出、正解にない検出 {2} 件（書き出し先: {3}）" -f $sumFound, $sumExpected, $sumExtra, $Out)
