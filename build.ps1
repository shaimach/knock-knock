param([switch]$Test, [switch]$WindowTest, [string]$ScreenshotDir)
$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $PSScriptRoot 'KnockKnock.exe'
$sources = @('AlertModel.cs', 'BridgeServer.cs', 'WindowActivator.cs', 'IndicatorForm.cs', 'Program.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$options = @(
    '/nologo',
    '/optimize+',
    '/warnaserror+',
    '/r:System.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll',
    '/r:System.Runtime.Serialization.dll',
    '/r:System.Xml.dll'
)
$iconPath = Join-Path $PSScriptRoot 'KnockKnock.ico'
if (Test-Path -LiteralPath $iconPath) {
    $options += '/win32icon:' + $iconPath
}

if (!$Test -and !$WindowTest) {
    & $csc @options /target:winexe "/out:$out" @sources
    if ($LASTEXITCODE) { throw 'Could not compile KnockKnock.exe.' }
    Write-Output "Built $out"
}

if ($Test -or $WindowTest) {
    $temp = Join-Path ([IO.Path]::GetTempPath()) ("KnockKnockTests-" + [guid]::NewGuid() + '.exe')
    try {
        & $csc @options /target:exe /main:KnockKnock.Tests "/out:$temp" @sources (Join-Path $PSScriptRoot 'tests\Tests.cs')
        if ($LASTEXITCODE) { throw 'Could not compile tests.' }
        $testArgs = @()
        if ($WindowTest) { $testArgs += '--window' }
        if ($ScreenshotDir) { $testArgs += @('--screenshots', $ScreenshotDir) }
        & $temp @testArgs
        if ($LASTEXITCODE) { throw 'Tests failed.' }
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
}
