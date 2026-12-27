param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Knock Knock'),
    [string]$HooksPath = (Join-Path $env:USERPROFILE '.gemini\config\hooks.json')
)
$ErrorActionPreference = 'Stop'

$hookExeSrc = Join-Path $PSScriptRoot 'KnockKnockAntigravityHook.exe'
if (!(Test-Path -LiteralPath $hookExeSrc)) {
    & (Join-Path $PSScriptRoot 'build.ps1')
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$hookExeDest = Join-Path $InstallDir 'KnockKnockAntigravityHook.exe'
Copy-Item -LiteralPath $hookExeSrc -Destination $hookExeDest -Force

$hooksDir = Split-Path -Parent $HooksPath
New-Item -ItemType Directory -Force -Path $hooksDir | Out-Null

$root = [ordered]@{}
if (Test-Path -LiteralPath $HooksPath) {
    $raw = Get-Content -LiteralPath $HooksPath -Raw -Encoding UTF8
    if (![string]::IsNullOrWhiteSpace($raw)) {
        $parsed = $raw | ConvertFrom-Json
        foreach ($prop in $parsed.PSObject.Properties) {
            $root[$prop.Name] = $prop.Value
        }
    }
}

$cmd = '"' + $hookExeDest + '"'
$root['knock-knock'] = [ordered]@{
    PreToolUse = @(
        [ordered]@{
            matcher = 'ask_question'
            hooks = @(
                [ordered]@{
                    type = 'command'
                    command = $cmd
                    timeout = 5
                }
            )
        }
    )
    PostToolUse = @(
        [ordered]@{
            matcher = 'ask_question'
            hooks = @(
                [ordered]@{
                    type = 'command'
                    command = $cmd
                    timeout = 5
                }
            )
        }
    )
    PreInvocation = @(
        [ordered]@{
            type = 'command'
            command = $cmd
            timeout = 5
        }
    )
    Stop = @(
        [ordered]@{
            type = 'command'
            command = $cmd
            timeout = 5
        }
    )
}

$json = $root | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText($HooksPath, $json + "`n", (New-Object Text.UTF8Encoding($false)))

Write-Output "Installed hook binary: $hookExeDest"
Write-Output "Updated hooks config:  $HooksPath"
