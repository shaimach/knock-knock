param([string]$ScreenshotDir)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'KnockKnock.exe'
if (!(Test-Path -LiteralPath $exe)) { throw "Build KnockKnock.exe first using .\build.ps1" }

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
public static class E2EWin32 {
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    public static void EnableDpi() {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch { }
        SetProcessDPIAware();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string title);

    public static IntPtr FindByTitle(string title) { return FindWindow(null, title); }

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hwnd, int index);
}
'@

[E2EWin32]::EnableDpi()

function Wait-ForWindow([string]$title, [bool]$expectVisible, [int]$timeoutMs = 5000) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        $hwnd = [E2EWin32]::FindByTitle($title)
        $vis = ($hwnd -ne [IntPtr]::Zero) -and [E2EWin32]::IsWindowVisible($hwnd)
        if ($vis -eq $expectVisible) { return $hwnd }
        Start-Sleep -Milliseconds 100
    }
    throw "Timed out waiting for window '$title' visible=$expectVisible"
}

function Capture-Window([IntPtr]$hwnd, [string]$outFile) {
    $rect = New-Object E2EWin32+RECT
    if (![E2EWin32]::GetWindowRect($hwnd, [ref]$rect)) { throw "GetWindowRect failed" }
    $w = $rect.Right - $rect.Left
    $h = $rect.Bottom - $rect.Top
    $bmp = New-Object Drawing.Bitmap($w, $h)
    $g = [Drawing.Graphics]::FromImage($bmp)
    try {
        $g.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object Drawing.Size($w, $h)))
        $edge = $bmp.GetPixel(2, 2)
        if ($edge.R -gt 45 -or $edge.G -gt 45 -or $edge.B -gt 45) {
            throw "Captured window edge is not dark border (got R=$($edge.R) G=$($edge.G) B=$($edge.B) at $($rect.Left),$($rect.Top) ${w}x${h}) - window may be obscured or mispositioned!"
        }
        $bg = $bmp.GetPixel($w - 14, $h - 14)
        if ($bg.R -lt 220) {
            throw "Captured window interior is not orange/yellow pulse (got R=$($bg.R) G=$($bg.G) B=$($bg.B))!"
        }
        if ($ScreenshotDir) {
            New-Item -ItemType Directory -Force -Path $ScreenshotDir | Out-Null
            $bmp.Save($outFile, [Drawing.Imaging.ImageFormat]::Png)
        }
    } finally {
        $g.Dispose()
        $bmp.Dispose()
    }
}

function Invoke-Cli([string[]]$cliArgs) {
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    $psi.Arguments = ($cliArgs | ForEach-Object {
        if ($_ -match '\s') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ }
    }) -join ' '
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $p = [Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEnd()
    $stderr = $p.StandardError.ReadToEnd()
    $p.WaitForExit(10000) | Out-Null
    if ($p.ExitCode -ne 0) { throw "CLI failed ($($p.ExitCode)): $stderr" }
    return $stdout
}

$alertsDir = Join-Path ([IO.Path]::GetTempPath()) ("kk-e2e-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $alertsDir | Out-Null
$bridgePort = 47691
$bridgeToken = "e2e-test-token-" + [guid]::NewGuid().ToString('N')
$bridgeHeaders = @{ Authorization = "Bearer $bridgeToken" }
$bridgeBase = "http://127.0.0.1:$bridgePort"
$daemon = $null
try {
    $fgBefore = [E2EWin32]::GetForegroundWindow()
    $daemon = Start-Process -FilePath $exe -ArgumentList @('--dir', $alertsDir, '--bridge-port', $bridgePort.ToString(), '--bridge-token', $bridgeToken) -PassThru
    Start-Sleep -Milliseconds 700

    # 1. Push a Codex alert via CLI and confirm the live daemon displays it without stealing focus
    Invoke-Cli @('set', '--dir', $alertsDir, '--id', 'codex', '--source', 'codex',
        '--title', 'Codex needs your permission', '--detail', '2 approvals pending',
        '--action', 'Open Codex', '--priority', '10') | Out-Null
    $hwnd1 = Wait-ForWindow 'Codex needs your permission' $true
    if ([E2EWin32]::GetForegroundWindow() -ne $fgBefore) {
        throw "Live KnockKnock daemon stole keyboard focus!"
    }
    $exStyle = [E2EWin32]::GetWindowLong($hwnd1, -20)
    if (($exStyle -band 0x08000000) -eq 0 -or ($exStyle -band 0x00000008) -eq 0) {
        throw "Live window missing WS_EX_NOACTIVATE or WS_EX_TOPMOST (0x$($exStyle.ToString('X')))"
    }
    Capture-Window $hwnd1 $(if ($ScreenshotDir) { Join-Path $ScreenshotDir 'e2e-live-single.png' } else { '' })

    # 2. Push a second alert (Antigravity) and confirm window updates to 2 alerts
    Invoke-Cli @('set', '--dir', $alertsDir, '--id', 'antigravity-demo', '--source', 'antigravity',
        '--title', 'Antigravity has a message', '--detail', 'Turn finished',
        '--action', 'Open Antigravity', '--priority', '5') | Out-Null
    $hwnd2 = Wait-ForWindow 'Knock Knock (2 alerts)' $true
    Start-Sleep -Milliseconds 400
    Capture-Window $hwnd2 $(if ($ScreenshotDir) { Join-Path $ScreenshotDir 'e2e-live-multi.png' } else { '' })

    # 3. Verify CLI list returns both
    $json = Invoke-Cli @('list', '--dir', $alertsDir)
    $items = $json | ConvertFrom-Json
    if ($items.Count -ne 2) { throw "Expected 2 alerts from CLI list, got $($items.Count)" }

    # 4. Push an alert tied to a short-lived ownerPid and verify auto-pruning after process exits
    $helper = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c exit 0' -WindowStyle Hidden -PassThru
    $helper.WaitForExit()
    Invoke-Cli @('set', '--dir', $alertsDir, '--id', 'dead-owner', '--title', 'Should disappear',
        '--owner-pid', $helper.Id.ToString()) | Out-Null
    Start-Sleep -Milliseconds 800
    $itemsAfter = (Invoke-Cli @('list', '--dir', $alertsDir)) | ConvertFrom-Json
    if (($itemsAfter | Where-Object { $_.id -eq 'dead-owner' })) {
        throw "Orphaned ownerPid alert was not automatically pruned"
    }

    # 5. Clear codex alert -> back to single Antigravity alert
    Invoke-Cli @('clear', '--dir', $alertsDir, '--id', 'codex') | Out-Null
    Wait-ForWindow 'Antigravity has a message' $true | Out-Null

    # 6. Clear all -> window hides
    Invoke-Cli @('clear', '--dir', $alertsDir, '--all') | Out-Null
    Wait-ForWindow 'Antigravity has a message' $false | Out-Null

    # 7. Verify live loopback HTTP bridge (deferred cancel + immediate push + clear)
    $health = Invoke-RestMethod -Uri "$bridgeBase/health" -Method Get
    if ($health.status -ne 'ok') { throw "Bridge health check failed" }

    $deferredBody = '{"id":"remote-defer","source":"bridge-e2e","title":"Deferred should cancel","delayMs":4000,"priority":9}'
    Invoke-RestMethod -Uri "$bridgeBase/alerts/remote-defer" -Method Put -Headers $bridgeHeaders -ContentType 'application/json' -Body $deferredBody | Out-Null
    Start-Sleep -Milliseconds 300
    if ([E2EWin32]::FindByTitle('Deferred should cancel') -ne [IntPtr]::Zero) {
        throw "Deferred alert appeared prematurely before delayMs elapsed"
    }
    Invoke-RestMethod -Uri "$bridgeBase/alerts/remote-defer" -Method Delete -Headers $bridgeHeaders | Out-Null

    $remoteBody = '{"id":"remote-live","source":"bridge-e2e","title":"Remote build finished","detail":"mach-0","actionLabel":"Open Terminal","priority":6}'
    Invoke-RestMethod -Uri "$bridgeBase/alerts/remote-live" -Method Put -Headers $bridgeHeaders -ContentType 'application/json' -Body $remoteBody | Out-Null
    Wait-ForWindow 'Remote build finished' $true | Out-Null
    Invoke-RestMethod -Uri "$bridgeBase/alerts/remote-live" -Method Delete -Headers $bridgeHeaders | Out-Null
    Wait-ForWindow 'Remote build finished' $false | Out-Null

    Write-Output "E2E passed: live daemon, CLI set/list/clear, multi-alert, focus preservation, ownerPid pruning, deferred alerts, and loopback HTTP bridge verified."
} finally {
    if ($daemon -and !$daemon.HasExited) {
        Stop-Process -Id $daemon.Id -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $alertsDir) {
        Remove-Item -LiteralPath $alertsDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
