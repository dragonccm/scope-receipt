$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet'
$env:NUGET_PACKAGES = Join-Path $root '.nuget\packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'

$project = Join-Path $root 'tests\ScopeReceipt.Tests\ScopeReceipt.Tests.csproj'
$tempRoot = Join-Path $root '.tmp-tests'
& dotnet run --project $project -c Debug -- --temp-root $tempRoot
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
