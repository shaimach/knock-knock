$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = Join-Path $PSScriptRoot 'AntigravityHook.cs'
$out = Join-Path $PSScriptRoot 'KnockKnockAntigravityHook.exe'

& $csc /nologo /optimize+ /warnaserror+ /target:exe `
    /r:System.Runtime.Serialization.dll /r:System.Xml.dll `
    "/out:$out" $src
if ($LASTEXITCODE) { throw 'Could not compile KnockKnockAntigravityHook.exe.' }
Write-Output "Built $out"
