param(
    [switch]$KeepWork
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root

$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet'
$env:NUGET_PACKAGES = Join-Path $root '.nuget\packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_NOLOGO = '1'

function Write-Utf8NoBom {
    param([string]$Path, [string]$Content)
    $directory = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Path $directory | Out-Null
    }
    $encoding = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Content, $encoding)
}

function Invoke-Checked {
    param([string]$FilePath, [string[]]$Arguments)
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$FilePath exited with $LASTEXITCODE (arguments: $($Arguments -join ' '))"
    }
}

$project = Join-Path $root 'src\ScopeReceipt\ScopeReceipt.csproj'
Invoke-Checked dotnet @('build', $project, '-c', 'Release', '--nologo', '-v:minimal')
$cliDll = Join-Path $root 'src\ScopeReceipt\bin\Release\net11.0\ScopeReceipt.dll'
if (-not (Test-Path -LiteralPath $cliDll)) {
    throw "Release CLI not found at $cliDll"
}

$work = Join-Path $root '.work'
$demoRepo = Join-Path $work 'demo-repo'
if (Test-Path -LiteralPath $work) {
    Remove-Item -LiteralPath $work -Recurse -Force
}
New-Item -ItemType Directory -Path $demoRepo | Out-Null

$succeeded = $false
try {
    Invoke-Checked git @('-C', $demoRepo, 'init', '-q')
    Invoke-Checked git @('-C', $demoRepo, 'config', 'user.name', 'ScopeReceipt Demo')
    Invoke-Checked git @('-C', $demoRepo, 'config', 'user.email', 'demo@example.invalid')
    Invoke-Checked git @('-C', $demoRepo, 'config', 'commit.gpgsign', 'false')
    Invoke-Checked git @('-C', $demoRepo, 'config', 'core.autocrlf', 'false')

    $config = @'
{
  "task": "Add a friendly Goodbye method to Greeting",
  "allowedPaths": ["src/**", "tests/**"],
  "checks": [
    { "name": "diff-check", "command": ["git", "diff", "--check"], "timeoutSeconds": 30 },
    {
      "name": "greeting-smoke",
      "command": ["powershell", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", "tests/smoke.ps1"],
      "timeoutSeconds": 30
    }
  ]
}
'@
    $initialSource = @'
namespace Demo;

public static class Greeting
{
    public static string Hello(string name) => $"Hello, {name}!";
}
'@
    $smoke = @'
$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath 'src/Greeting.cs' -Raw
if ($source -notmatch 'Goodbye') {
    throw 'Greeting.Goodbye has not been implemented yet.'
}
Write-Output 'smoke: Hello and Goodbye methods verified'
exit 0
'@
    Write-Utf8NoBom (Join-Path $demoRepo '.scopereceipt.json') ($config.Replace("`r`n", "`n"))
    Write-Utf8NoBom (Join-Path $demoRepo 'src\Greeting.cs') ($initialSource.Replace("`r`n", "`n"))
    Write-Utf8NoBom (Join-Path $demoRepo 'tests\smoke.ps1') ($smoke.Replace("`r`n", "`n"))
    Write-Utf8NoBom (Join-Path $demoRepo 'README.md') "# ScopeReceipt demo repository`n"
    Invoke-Checked git @('-C', $demoRepo, 'add', '-A')
    Invoke-Checked git @('-C', $demoRepo, 'commit', '-q', '-m', 'initial greeting')

    $implementedSource = @'
namespace Demo;

public static class Greeting
{
    public static string Hello(string name) => $"Hello, {name}!";

    public static string Goodbye(string name) => $"Goodbye, {name}!";
}
'@
    Write-Utf8NoBom (Join-Path $demoRepo 'src\Greeting.cs') ($implementedSource.Replace("`r`n", "`n"))

    Invoke-Checked dotnet @($cliDll, 'run', '--repo', $demoRepo, '--config', '.scopereceipt.json', '--output-dir', 'artifacts/scopereceipt')

    $receiptDir = Join-Path $demoRepo 'artifacts\scopereceipt'
    $receiptJson = Join-Path $receiptDir 'receipt.json'
    $receiptMarkdown = Join-Path $receiptDir 'receipt.md'
    Invoke-Checked dotnet @($cliDll, 'verify', '--repo', $demoRepo, '--receipt', $receiptJson)

    $demoOut = Join-Path $root 'demo'
    if (-not (Test-Path -LiteralPath $demoOut)) {
        New-Item -ItemType Directory -Path $demoOut | Out-Null
    }
    Copy-Item -LiteralPath $receiptJson -Destination (Join-Path $demoOut 'receipt.json') -Force
    Copy-Item -LiteralPath $receiptMarkdown -Destination (Join-Path $demoOut 'receipt.md') -Force
    $succeeded = $true
}
finally {
    if ($succeeded -and -not $KeepWork -and (Test-Path -LiteralPath $work)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}

Write-Output "Demo artifacts copied to: $root\demo"
