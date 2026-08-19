$ErrorActionPreference = 'Stop'

$projectDirectory = Split-Path -Parent $PSScriptRoot
$outputDirectory = Join-Path $projectDirectory 'publish'

dotnet publish $projectDirectory -c Release -r win-x64 --self-contained true -o $outputDirectory

Write-Host ''
Write-Host "Application publiée dans : $outputDirectory" -ForegroundColor Green
