[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $env:USERPROFILE 'Downloads')
)

$ErrorActionPreference = 'Stop'

$repositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$projectPath = Join-Path $repositoryRoot 'src\HyperFetch.UI\HyperFetch.UI.csproj'
$publishPath = Join-Path $repositoryRoot 'artifacts\installer-publish'
$setupPath = Join-Path $PSScriptRoot 'X-Save.iss'

$compiler = (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue).Source
if (-not $compiler) {
    $compilerCandidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        'E:\Inno Setup 6\ISCC.exe'
    )
    $compiler = $compilerCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}

if (-not $compiler) {
    throw 'Inno Setup 6 compiler (ISCC.exe) was not found.'
}

New-Item -ItemType Directory -Force -Path $publishPath, $OutputDirectory | Out-Null

Push-Location $repositoryRoot
try {
    & dotnet publish $projectPath `
        --configuration Release `
        --runtime win-x64 `
        --self-contained false `
        --output $publishPath
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

if (-not (Test-Path (Join-Path $publishPath 'HyperFetch.UI.exe'))) {
    throw "Published application was not found in $publishPath."
}

& $compiler $setupPath "/O$OutputDirectory"
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed with exit code $LASTEXITCODE."
}

$installerPath = Join-Path $OutputDirectory 'X-Save-Setup-1.1.0.exe'
if (-not (Test-Path $installerPath)) {
    throw "Inno Setup did not create $installerPath."
}

Write-Output "Installer created: $installerPath"
