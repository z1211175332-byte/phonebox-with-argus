param(
    [switch]$NoRestore,
    [switch]$IncludeAndroid
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

node scripts/generate-contract.mjs --check
if ($LASTEXITCODE -ne 0) { throw 'Generated contract files are stale.' }

$project = 'agent/PhoneBox.Agent/PhoneBox.Agent.csproj'
if (-not $NoRestore) { dotnet restore $project -r win-x64 --nologo }
if ($LASTEXITCODE -ne 0) { throw 'dotnet restore failed.' }
dotnet publish $project -c Release -r win-x64 --self-contained false --no-restore -o dist/agent --nologo
if ($LASTEXITCODE -ne 0) { throw 'Windows agent publish failed.' }

if ($IncludeAndroid) {
    Push-Location android
    try {
        .\gradlew.bat assembleDebug
        if ($LASTEXITCODE -ne 0) { throw 'Android assembleDebug failed. Install Android SDK 35 and JDK 17+ first.' }
        Copy-Item app/build/outputs/apk/debug/app-debug.apk ../dist/PhoneBox-debug.apk
    } finally { Pop-Location }
}

Write-Host "Agent published to $root/dist/agent"
