#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'
$target = Join-Path $env:ProgramFiles 'ThinkSystemFans'
$exe = Join-Path $target 'ThinkSystemFans.exe'
if (!(Test-Path -LiteralPath (Join-Path $source 'ThinkSystemFans.exe'))) { throw 'Publish to dist first.' }
if (Get-Service -Name ThinkSystemFans -ErrorAction SilentlyContinue) { throw 'Service already installed.' }
if (Get-Process -Name ThinkSystemFans -ErrorAction SilentlyContinue) { throw 'Exit ThinkSystem Fans before installing.' }
if (Test-Path -LiteralPath $target) { throw 'Installation folder already exists. Inspect it before reinstalling.' }
$files = & "$PSScriptRoot/Get-AppFiles.ps1" -Source $source
New-Item -ItemType Directory -Path $target | Out-Null
foreach ($file in $files) {
    $destination = Join-Path $target $file.FullName.Substring($source.Length + 1)
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $destination
}
$settings = Join-Path $env:LOCALAPPDATA 'ThinkSystemFans\adaptive.json'
if (Test-Path -LiteralPath $settings -PathType Leaf) {
    $policy = Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
    $policy | Select-Object -Property PollSeconds, WatchdogSeconds, HistoryDays |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $target 'monitor.json') -Encoding UTF8
}
New-Service -Name ThinkSystemFans -DisplayName 'ThinkSystem Fans Monitor' -BinaryPathName ('"{0}" --service' -f $exe) -StartupType Automatic -Description 'Read-only local IPMI temperature and fan monitoring.'
Start-Service -Name ThinkSystemFans
Write-Output "Monitor installed. Open the dashboard with & '$exe' --client"
