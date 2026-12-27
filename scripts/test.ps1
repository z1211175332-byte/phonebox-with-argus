$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

node scripts/generate-contract.mjs --check
if ($LASTEXITCODE -ne 0) { throw 'Contract generation check failed.' }
node --test tests/web/nav.test.mjs
if ($LASTEXITCODE -ne 0) { throw 'Node tests failed.' }
dotnet test agent/PhoneBox.Agent.Tests/PhoneBox.Agent.Tests.csproj --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet tests failed.' }
