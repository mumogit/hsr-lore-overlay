<#
.SYNOPSIS
  待機中の軽さの確認。exe を起動して待機中のメモリと CPU を測り、終了の合図（二重起動のときと同じ仕組み）で終わらせる。

.DESCRIPTION
  起動すると、本物と同じように起動時のネタバレの注意が出る。これは「使い始める」を押して（Enter を送って）閉じる
  （画面に一瞬出る）。そのあと通知領域に常駐し、ホットキーを登録し、画面の右下に起動時の通知が出る。
  アプリがすでに起動していると二重起動の確認が出てしまうので、そのときは測らずに止まる。
  注意を閉じてから、起動時の通知が消えるまで待ち（既定は10秒）、5秒間の CPU 時間を測る。
  起動の5秒後に用語DBの自動更新を1回確かめるので、既定の待ち時間で、確かめたあとの値になる。
  -Arguments に --startup（Windows の起動時に開始したときの起動）を入れたときは、ネタバレの注意も起動時の通知も出ないので、
  注意を待たずに、起動の処理が終わってから同じ時間だけ待って測る。
  結果は docs/test-plan.md の「合格の基準」と比べる。

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tools\check\measure-idle.ps1 -Exe release\HsrLoreOverlay.exe

.EXAMPLE
  # 用語DBの取得先を変えて測る（取得したDBは %LOCALAPPDATA%\HsrLoreOverlay\db に置かれる）
  powershell -ExecutionPolicy Bypass -File tools\check\measure-idle.ps1 -Exe release\HsrLoreOverlay.exe -Arguments '--db-update-url <フォルダー>'
#>
param(
    [Parameter(Mandatory)][string]$Exe,
    # 起動してから測り始めるまでの秒数（起動時の通知が消えるのを待つ）
    [int]$WaitSeconds = 10,
    # exe に渡すオプション（1つの文字列で。例: '--db-update-url <フォルダー>'。空白を含むパスは "" で囲む）
    [string]$Arguments = ''
)

$ErrorActionPreference = 'Stop'
if (Get-Process -Name HsrLoreOverlay -ErrorAction SilentlyContinue) {
    throw 'hsr-lore-overlay がすでに起動しています。終了してから測ってください（測らずに止めました）。'
}

$sw = [Diagnostics.Stopwatch]::StartNew()
if ($Arguments) { $p = Start-Process -FilePath (Resolve-Path $Exe).Path -ArgumentList $Arguments -PassThru }
else { $p = Start-Process -FilePath (Resolve-Path $Exe).Path -PassThru }
# 終了の合図用のイベントができる（= 起動処理が終わった）まで待つ
$ev = $null
while ($sw.Elapsed.TotalSeconds -lt 20) {
    try { $ev = [Threading.EventWaitHandle]::OpenExisting('Local\HsrLoreOverlay.Exit'); break } catch { }
    Start-Sleep -Milliseconds 50
}
$ready = $sw.Elapsed.TotalMilliseconds
if (-not $ev) {
    # 起動オプションの誤りなどで、ダイアログが出たまま止まっている。画面に残さないよう止める
    Stop-Process -Id $p.Id -Force
    throw '20秒たっても起動が終わらなかったので止めました（ダイアログが出ていた可能性があります）。'
}

# 起動時のネタバレの注意（src/HsrLoreOverlay/Ui/StartupWarning.cs）が出るのを待ち、Enter を送って「使い始める」を押す
Add-Type -Namespace MeasureIdle -Name Win32 -MemberDefinition '[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);'
$warningTitle = 'ネタバレの注意 - *'
function Find-Warning {
    $p.Refresh()
    if ($p.MainWindowHandle -ne [IntPtr]::Zero -and $p.MainWindowTitle -like $warningTitle) { $p.MainWindowHandle } else { [IntPtr]::Zero }
}
# --startup のときは注意が出ない（Windows の起動時に開始したとき）。待たずに測る
$atStartup = $Arguments -match '(^|\s)--startup(\s|$)'
$warning = [IntPtr]::Zero
while (-not $atStartup -and $sw.Elapsed.TotalSeconds -lt 20 -and -not $p.HasExited) {
    $warning = Find-Warning
    if ($warning -ne [IntPtr]::Zero) { break }
    Start-Sleep -Milliseconds 50
}
$warned = $sw.Elapsed.TotalMilliseconds
if ($atStartup) {
    Start-Sleep -Seconds 1 # 出るならこのあいだに出る
    if ((Find-Warning) -ne [IntPtr]::Zero) { Stop-Process -Id $p.Id -Force; throw '--startup なのにネタバレの注意が出たので止めました。' }
}
elseif ($warning -eq [IntPtr]::Zero) {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    throw '起動時のネタバレの注意が出なかったので止めました。'
}
if (-not $atStartup) {
    Start-Sleep -Milliseconds 300 # 出た直後のキーを取りこぼさないように
    [void][MeasureIdle.Win32]::PostMessage($warning, 0x0100, [IntPtr]0x0D, [IntPtr]1) # WM_KEYDOWN, VK_RETURN
    $closeWatch = [Diagnostics.Stopwatch]::StartNew()
    while ((Find-Warning) -ne [IntPtr]::Zero -and $closeWatch.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 50 }
    if ((Find-Warning) -ne [IntPtr]::Zero) {
        Stop-Process -Id $p.Id -Force
        throw '起動時のネタバレの注意を閉じられなかったので止めました。'
    }
}

Start-Sleep -Seconds $WaitSeconds
$p.Refresh()
$cpu1 = $p.TotalProcessorTime.TotalMilliseconds
Start-Sleep -Seconds 5
$p.Refresh()
$cpu2 = $p.TotalProcessorTime.TotalMilliseconds
"{0}: 起動 {1:F0} ms（注意が出るまで {6:F0} ms）, ワーキングセット {2:F1} MB, プライベート {3:F1} MB, CPU {4:F0} ms/5秒, スレッド {5}" -f (Split-Path $Exe -Leaf), $ready, ($p.WorkingSet64 / 1MB), ($p.PrivateMemorySize64 / 1MB), ($cpu2 - $cpu1), $p.Threads.Count, $warned

if ($ev) { [void]$ev.Set(); $ev.Dispose() }
if (-not $p.WaitForExit(10000)) { '終了しなかったので止めます'; Stop-Process -Id $p.Id -Force }
else { '終了コード {0}' -f $p.ExitCode }
