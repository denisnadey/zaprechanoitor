<#
  End-to-end test of Запрещатороинатор on a real Windows machine (GitHub Actions windows runner).
  Installs the real installer, blocks test programs and checks that they and their child
  processes really cannot reach the network, while other programs still can.
  Must run elevated. Usage:
    ./run.ps1 -Setup out\Zapretoinator-Setup.exe -Probe publish-tests\NetProbe.exe -OutDir test-results
#>
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Probe,
    [string] $OutDir = "test-results",
    [string] $RemoteIp = "1.1.1.1",
    [int] $RemotePort = 443,
    [string] $RemoteHost = "github.com",
    [string] $DnsServer = "8.8.8.8"
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$OutputEncoding = [Text.Encoding]::UTF8
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$results = [System.Collections.Generic.List[object]]::new()
$InstallDir = Join-Path $env:ProgramFiles 'Zapretoinator'
$Ctl = Join-Path $InstallDir 'zapretctl.exe'
$Root = 'C:\zt'

function Step([string] $Name, [scriptblock] $Body) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        & $Body
        $results.Add([pscustomobject]@{ Test = $Name; Result = 'PASS'; Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 1); Detail = '' })
        Write-Host "PASS  $Name" -ForegroundColor Green
    } catch {
        $results.Add([pscustomobject]@{ Test = $Name; Result = 'FAIL'; Seconds = [math]::Round($sw.Elapsed.TotalSeconds, 1); Detail = "$($_.Exception.Message)" })
        Write-Host "FAIL  $Name :: $($_.Exception.Message)" -ForegroundColor Red
    }
}

function Assert([bool] $Cond, [string] $Msg) { if (-not $Cond) { throw $Msg } }

function Run-Probe([string] $Exe, [string[]] $ProbeArgs) {
    $out = & $Exe @ProbeArgs 2>&1 | Out-String
    $code = $LASTEXITCODE
    Write-Host "    $([IO.Path]::GetFileName($Exe)) $($ProbeArgs -join ' ') -> $code  $($out.Trim() -replace '\s+', ' ')"
    return $code
}

function Can-Connect([string] $Exe) { (Run-Probe $Exe @('tcp', $RemoteIp, "$RemotePort", '4000')) -eq 0 }

function Ctl([string[]] $CtlArgs) {
    $out = & $Ctl @CtlArgs 2>&1 | Out-String
    $code = $LASTEXITCODE
    try { $json = $out | ConvertFrom-Json } catch { throw "zapretctl $($CtlArgs -join ' ') returned non-JSON: $out" }
    $json | Add-Member -NotePropertyName exitCode -NotePropertyValue $code -Force
    return $json
}

function Get-App([string] $ExePath) {
    $list = Ctl @('list')
    return $list.apps | Where-Object { $_.exePath -ieq $ExePath } | Select-Object -First 1
}

# ---------------------------------------------------------------- test programs
Remove-Item -Recurse -Force $Root -ErrorAction SilentlyContinue
$App      = "$Root\AppA\app.exe"            # the program the user blocks
$SameDir  = "$Root\AppA\bin\updater.exe"     # helper inside the program folder
$Outside  = "$Root\Other\outside.exe"        # child started from another folder
$Grand    = "$Root\Grand\grand.exe"          # grandchild through cmd.exe
$Control  = "$Root\Control\control.exe"      # unrelated program, must keep internet
$Late     = "$Root\Late\late.exe"            # already running before it is blocked
$Holder   = "$Root\Holder\holder.exe"        # keeps an open connection
$Indie    = "$Root\Indie\indie.exe"          # a separate program with its own Start menu shortcut
$FastProbes = 1..3 | ForEach-Object { "$Root\FastP$_\fast.exe" }   # .NET children that connect at once
$FastCurls  = 1..3 | ForEach-Object { "$Root\FastC$_\curl.exe" }   # native children that connect within milliseconds
foreach ($p in @($App, $SameDir, $Outside, $Grand, $Control, $Late, $Holder, $Indie) + $FastProbes) {
    New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
    Copy-Item $Probe $p
}
foreach ($p in $FastCurls) {
    New-Item -ItemType Directory -Force -Path (Split-Path $p) | Out-Null
    Copy-Item "$env:windir\System32\curl.exe" $p
}
$IndieLnk = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Zapret Indie Test.lnk"
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut($IndieLnk); $lnk.TargetPath = $Indie; $lnk.Save()

# ---------------------------------------------------------------- tests
Step 'Installer installs and starts the service' {
    $p = Start-Process -FilePath $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$OutDir\install.log" -Wait -PassThru
    Assert ($p.ExitCode -eq 0) "installer exit code $($p.ExitCode)"
    $deadline = (Get-Date).AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 500
        $st = Ctl @('status')
    } while (-not $st.ok -and (Get-Date) -lt $deadline)
    Assert ($st.ok) "service did not answer: $($st.error)"
    Assert ((Get-Service ZapretSvc).Status -eq 'Running') 'service not running'
    Write-Host "    service version $($st.version), etw=$($st.etwActive), dropEvents=$($st.dropEventsActive)"
}

Step 'Baseline: test programs reach the internet before blocking' {
    Assert (Can-Connect $App) 'app cannot connect before blocking (runner has no internet?)'
    Assert (Can-Connect $Control) 'control cannot connect'
    Assert ((Run-Probe $App @('udpdns', $DnsServer)) -eq 0) 'raw DNS over UDP fails before blocking'
}

Step 'Blocking a program adds WFP filters' {
    $r = Ctl @('add', $App, '--name', 'Тестовая программа')
    Assert ($r.ok) "add failed: $($r.error)"
    Assert ($r.app.effectivelyBlocked) 'not blocked after add'
    Assert ($r.app.folder -ieq "$Root\AppA") "unexpected scope folder $($r.app.folder)"
    $st = Ctl @('status')
    Assert ($st.filterCount -ge 8) "expected >= 8 filters (2 exes x 4 layers), got $($st.filterCount)"
}

Step 'Blocked program: TCP to an IP fails' {
    Assert (-not (Can-Connect $App)) 'app still connects'
}

Step 'Blocked program: TCP to a host name fails' {
    Assert ((Run-Probe $App @('tcp', $RemoteHost, '443', '4000')) -ne 0) 'app still connects by name'
}

Step 'Blocked program: raw UDP (DNS to 8.8.8.8) fails' {
    Assert ((Run-Probe $App @('udpdns', $DnsServer)) -ne 0) 'UDP still works'
}

Step 'Blocked program: loopback 127.0.0.1 still works' {
    Assert ((Run-Probe $App @('loopback')) -eq 0) 'loopback broken'
}

Step 'Other programs keep internet' {
    Assert (Can-Connect $Control) 'control lost internet'
}

Step 'Helper inside program folder is blocked' {
    Assert (-not (Can-Connect $SameDir)) 'updater in program folder still connects'
}

Step 'Child process from another folder is blocked' {
    $code = Run-Probe $App @('spawn', $Outside, 'delay', '2500', 'tcp', $RemoteIp, "$RemotePort", '4000')
    Assert ($code -ne 0) 'child from another folder reached the internet'
    $a = Get-App $App
    Assert ($a.helperCount -ge 1) "helper not recorded (helperCount=$($a.helperCount))"
}

Step 'Grandchild through cmd.exe is blocked' {
    $code = Run-Probe $App @('spawn', "$env:windir\System32\cmd.exe", '/c', "$Grand delay 2500 tcp $RemoteIp $RemotePort 4000")
    Assert ($code -ne 0) 'grandchild via cmd reached the internet'
    $a = Get-App $App
    Assert ($a.systemHelpersSeen -contains 'cmd.exe') 'cmd.exe not reported as system helper'
}

Step 'Fast children that connect immediately are blocked (process frozen until filter is in place)' {
    $leaks = @()
    foreach ($f in $FastProbes) {
        if ((Run-Probe $App @('spawn', $f, 'tcp', $RemoteIp, "$RemotePort", '4000')) -eq 0) { $leaks += $f }
    }
    foreach ($c in $FastCurls) {
        if ((Run-Probe $App @('spawn', $c, '-s', '-o', 'NUL', '-m', '4', "https://$RemoteIp")) -eq 0) { $leaks += $c }
    }
    Write-Host "    leaked: $($leaks.Count) of $($FastProbes.Count + $FastCurls.Count)"
    Assert ($leaks.Count -eq 0) "first connection slipped through for: $($leaks -join ', ')"
}

Step 'Separate program with its own Start menu shortcut is not swallowed' {
    Assert ((Run-Probe $App @('spawn', $Indie, 'tcp', $RemoteIp, "$RemotePort", '4000')) -eq 0) 'separate program opened by the blocked one lost internet'
    $a = Get-App $App
    Assert (@($a.independentSeen) -contains $Indie) "not reported as separate program: $($a.independentSeen -join ',')"
    Assert (Can-Connect $Indie) 'separate program blocked afterwards'
}

Step 'A helper can be released and stays released' {
    $r = Ctl @('releasehelper', $App, $Outside)
    Assert ($r.ok) "release failed: $($r.error)"
    Assert (@($r.app.helpers) -notcontains $Outside) 'helper still listed'
    Assert (Can-Connect $Outside) 'released helper still blocked'
    Assert ((Run-Probe $App @('spawn', $Outside, 'tcp', $RemoteIp, "$RemotePort", '4000')) -eq 0) 'released helper blocked again when started by the program'
}

Step 'Unrelated copy of the same probe in another folder is not affected' {
    Assert (Can-Connect $Control) 'control lost internet after child tracking'
}

Step 'Already running program loses internet when blocked' {
    $log = "$OutDir\late.log"
    Remove-Item $log -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $Late -ArgumentList 'loop', $RemoteIp, "$RemotePort", $log, '30' -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 4
    $r = Ctl @('add', $Late, '--kill')
    Assert ($r.ok) "add failed: $($r.error)"
    Assert ($r.app.runningProcesses -ge 1) "running process not detected (runningProcesses=$($r.app.runningProcesses))"
    Start-Sleep -Seconds 5
    $lines = Get-Content $log
    $okBefore = @($lines | Select-Object -First 2 | Where-Object { $_ -match 'OK' }).Count
    Assert ($okBefore -gt 0) "no successful attempts before block: $($lines -join ' | ')"
    $tail = @($lines | Select-Object -Last 4)
    $okAfter = @($tail | Where-Object { $_ -match 'OK' }).Count
    Assert ($okAfter -eq 0) "still connecting after block: $($tail -join ' | ')"
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
}

Step 'Open connections are cut ("Оборвать сейчас")' {
    $ready = "$OutDir\holder.ready"
    Remove-Item $ready -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $Holder -ArgumentList 'hold', $RemoteIp, "$RemotePort", $ready, '60' -PassThru -WindowStyle Hidden
    $deadline = (Get-Date).AddSeconds(15)
    while (-not (Test-Path $ready) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 300 }
    Assert (Test-Path $ready) 'holder could not connect'
    $before = @(Get-NetTCPConnection -OwningProcess $p.Id -State Established -ErrorAction SilentlyContinue).Count
    Assert ($before -ge 1) 'no established connection to cut'
    $r = Ctl @('add', $Holder, '--kill')
    Assert ($r.ok) "add failed: $($r.error)"
    Start-Sleep -Seconds 2
    $after = @(Get-NetTCPConnection -OwningProcess $p.Id -State Established -ErrorAction SilentlyContinue | Where-Object { $_.RemoteAddress -ne '127.0.0.1' }).Count
    Assert ($after -eq 0) "connection still established after kill ($after)"
    Write-Host "    killed=$($r.killed), established before=$before after=$after"
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
}

Step 'Counter of stopped attempts grows' {
    Start-Sleep -Seconds 4
    $a = Get-App $App
    $st = Ctl @('status')
    Write-Host "    blockedAttempts=$($a.blockedAttempts) netEvents=$($st.netEvents) netDrops=$($st.netDrops) foreignDrops=$($st.foreignDrops) types=[$($st.netEventTypes)]"
    Assert ($a.blockedAttempts -gt 0) 'counter is zero'
}

Step 'Temporary allow ("на 10 минут") lifts and restores the block' {
    $r = Ctl @('allow', $App, '12')
    Assert ($r.ok) "allow failed: $($r.error)"
    Assert (Can-Connect $App) 'app still blocked during temporary allow'
    Start-Sleep -Seconds 15
    Assert (-not (Can-Connect $App)) 'block did not come back after the allow expired'
}

Step 'Toggle off and on' {
    $r = Ctl @('unblock', $App)
    Assert ($r.ok -and -not $r.app.effectivelyBlocked) 'unblock failed'
    Assert (Can-Connect $App) 'app blocked after unblock'
    $r = Ctl @('block', $App)
    Assert ($r.ok -and $r.app.effectivelyBlocked) 'block failed'
    Assert (-not (Can-Connect $App)) 'app connects after re-block'
}

Step 'Block keeps working while the service is stopped (persistent filters)' {
    Stop-Service ZapretSvc -Force
    try {
        Start-Sleep -Seconds 2
        Assert (-not (Can-Connect $App)) 'app connects while service stopped'
        Assert (-not (Can-Connect $FastProbes[1])) 'child exe connects while service stopped'
    } finally {
        Start-Service ZapretSvc
    }
    $deadline = (Get-Date).AddSeconds(30)
    do { Start-Sleep -Milliseconds 500; $st = Ctl @('status') } while (-not $st.ok -and (Get-Date) -lt $deadline)
    Assert ($st.ok) 'service did not come back'
    Assert (-not (Can-Connect $App)) 'app connects after service restart'
    Assert (Can-Connect $Control) 'control lost internet after restart'
}

Step 'Windows programs are refused with a friendly message' {
    $r = Ctl @('add', "$env:windir\System32\curl.exe")
    Assert (-not $r.ok) 'system exe was accepted'
    Assert ($r.errorCode -eq 'PartOfWindows') "unexpected code $($r.errorCode)"
    Assert ($r.error -like '*Windows*') "no explanation: $($r.error)"
}

Step 'Zapretoinator refuses to block itself' {
    $r = Ctl @('add', $Ctl)
    Assert (-not $r.ok -and $r.errorCode -eq 'Zapretoinator') "unexpected answer $($r | ConvertTo-Json -Compress)"
}

Step 'UI renders all screens' {
    $shots = "$OutDir\screenshots"
    New-Item -ItemType Directory -Force -Path $shots | Out-Null
    $p = Start-Process -FilePath "$InstallDir\Zapret.App.exe" -ArgumentList '--render', $shots -PassThru -Wait
    if (Test-Path "$shots\render-error.txt") { throw (Get-Content "$shots\render-error.txt" -Raw) }
    Assert ($p.ExitCode -eq 0) "render exit code $($p.ExitCode)"
    foreach ($f in '1-main.png', '2-main-empty.png', '3-picker.png', '4-running.png', '5-refuse.png', '7-helpers.png') {
        Assert (Test-Path "$shots\$f") "missing $f"
    }
}

Step 'UI starts, talks to the service and shows real cards' {
    $p = Start-Process -FilePath "$InstallDir\Zapret.App.exe" -PassThru
    Start-Sleep -Seconds 8
    Assert (-not $p.HasExited) 'UI exited'
    $p.Refresh()
    Assert ($p.MainWindowTitle -like '*Запрещатор*') "unexpected window title '$($p.MainWindowTitle)'"
    try {
        Add-Type -AssemblyName System.Windows.Forms, System.Drawing
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
        $bmp.Save("$OutDir\screenshots\6-live-desktop.png")
    } catch { Write-Host "    (desktop screenshot unavailable: $($_.Exception.Message))" }
    Stop-Process -Id $p.Id -Force
}

Step 'Release all gives internet back' {
    $r = Ctl @('unblockall')
    Assert ($r.ok) 'unblockall failed'
    Assert (Can-Connect $App) 'app still blocked'
    Assert (Can-Connect $FastProbes[1]) 'child exe still blocked'
}

Step 'Uninstaller removes every block' {
    $r = Ctl @('block', $App)
    Assert (-not (Can-Connect $App)) 'precondition: app should be blocked'
    $uninst = Get-ChildItem $InstallDir -Filter 'unins*.exe' | Select-Object -First 1
    $p = Start-Process -FilePath $uninst.FullName -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$OutDir\uninstall.log" -Wait -PassThru
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-Path $uninst.FullName) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Start-Sleep -Seconds 2
    if (Test-Path "$OutDir\uninstall.log") { Get-Content "$OutDir\uninstall.log" | Select-String 'exec|cleanup|error' | ForEach-Object { Write-Host "    uninstall: $_" } }
    Assert ($null -eq (Get-Service ZapretSvc -ErrorAction SilentlyContinue)) 'service still registered'
    Assert (Can-Connect $App) 'app still blocked after uninstall'
}

Remove-Item $IndieLnk -ErrorAction SilentlyContinue

# ---------------------------------------------------------------- report
Copy-Item "$env:ProgramData\Zapretoinator\service.log" "$OutDir\service.log" -ErrorAction SilentlyContinue
if (Test-Path "$OutDir\service.log") { Write-Host "---- service.log (tail) ----"; Get-Content "$OutDir\service.log" -Tail 60 | Write-Host }
$results | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
$passed = @($results | Where-Object Result -eq 'PASS').Count
$md = @("## Интеграционные тесты Запрещатороинатора", "", "Пройдено: $passed из $($results.Count)", "", "| Тест | Итог | Сек | Подробности |", "|---|---|---|---|")
$md += $results | ForEach-Object { "| $($_.Test) | $($_.Result) | $($_.Seconds) | $($_.Detail -replace '\|', '/') |" }
$md -join "`n" | Set-Content -Encoding utf8 "$OutDir\results.md"
$results | ConvertTo-Json | Set-Content -Encoding utf8 "$OutDir\results.json"
if ($env:GITHUB_STEP_SUMMARY) { $md -join "`n" | Add-Content -Encoding utf8 $env:GITHUB_STEP_SUMMARY }
if ($passed -ne $results.Count) { exit 1 }
exit 0
