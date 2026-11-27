# Run with PowerShell from any directory.
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$solution = Join-Path $project 'Rainy75.slnx'
$nugetConfig = Join-Path $project 'NuGet.Config'
$app = Join-Path $project 'src/Rainy75.App/Rainy75.App.csproj'
$toolDirectory = Join-Path $project '.tools'
$localDotnet = Join-Path $toolDirectory 'dotnet/dotnet.exe'
$ReleaseVersion = ([xml](Get-Content -LiteralPath $app -Raw)).Project.PropertyGroup.Version
$publishDirectory = Join-Path $project "release/win-x64-$ReleaseVersion"

$dotnet = $localDotnet
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) {
    $installedDotnet = Get-Command 'dotnet.exe' -ErrorAction SilentlyContinue
    if ($null -eq $installedDotnet) {
        throw 'Install the .NET SDK specified in global.json or place it under .tools/dotnet.'
    }

    $dotnet = $installedDotnet.Source
}

function Invoke-Dotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)

    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed (exit $LASTEXITCODE)."
    }
}

$tempDirectory = Join-Path $toolDirectory 'temp'
$null = [IO.Directory]::CreateDirectory($tempDirectory)
$environment = @{
    APPDATA = (Join-Path $toolDirectory 'roaming')
    LOCALAPPDATA = (Join-Path $toolDirectory 'local')
    TEMP = $tempDirectory
    TMP = $tempDirectory
    DOTNET_CLI_HOME = (Join-Path $toolDirectory 'cli')
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    DOTNET_NOLOGO = '1'
    DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
    NUGET_PACKAGES = (Join-Path $toolDirectory 'packages')
    NUGET_HTTP_CACHE_PATH = (Join-Path $toolDirectory 'nuget-http')
    NUGET_SCRATCH = (Join-Path $toolDirectory 'nuget-scratch')
}

$savedEnvironment = @{}
Push-Location -LiteralPath $project
try {
    foreach ($name in $environment.Keys) {
        $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        [Environment]::SetEnvironmentVariable($name, $environment[$name], 'Process')
    }

    Invoke-Dotnet -Arguments @('--version')
    Invoke-Dotnet -Arguments @('restore', $solution, '--configfile', $nugetConfig, '--disable-build-servers', '-m:1')
    Invoke-Dotnet -Arguments @('build', $solution, '--configuration', 'Release', '--no-restore',
        '--disable-build-servers', '-m:1')
    Invoke-Dotnet -Arguments @('test', $solution, '--configuration', 'Release', '--no-build', '--disable-build-servers', '-m:1')
    Invoke-Dotnet -Arguments @('restore', $app, '--runtime', 'win-x64', '-p:SelfContained=true',
        '--configfile', $nugetConfig, '--disable-build-servers', '-m:1')
    Invoke-Dotnet -Arguments @('publish', $app, '--configuration', 'Release', '--runtime', 'win-x64',
        '--self-contained', 'true', '--output', $publishDirectory, '--no-restore', '--disable-build-servers', '-m:1')

    Write-Host "Published: $publishDirectory"
}
finally {
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process')
    }
    Pop-Location
}
