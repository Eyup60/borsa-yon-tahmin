# BorsaTahmin packaging for Windows (ALT-11). Produces a self-contained build that runs without .NET installed.
#
# Usage (from the repo root, PowerShell):
#   ./scripts/publish.ps1                      # default: win-x64
#   ./scripts/publish.ps1 -Rids win-x64,win-arm64 -Version 1.0.0
#
# Output (ignored by git): artifacts/BorsaTahmin-<rid>.zip
# Note: the app is not code-signed; Windows SmartScreen may warn. Click "More info" then "Run anyway".
param(
    [string[]]$Rids = @('win-x64'),
    [string]$Version = '0.1.0'
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src/BorsaTahmin.App/BorsaTahmin.App.csproj'
$Out = Join-Path $Root 'artifacts'
New-Item -ItemType Directory -Force -Path $Out | Out-Null

foreach ($Rid in $Rids) {
    Write-Host "==> $Rid ($Version)"
    $PublishDir = Join-Path $Out "publish/$Rid"
    if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }

    dotnet publish $Project -c Release -r $Rid --self-contained true "-p:Version=$Version" -o $PublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $Rid" }

    $Zip = Join-Path $Out "BorsaTahmin-$Rid.zip"
    if (Test-Path $Zip) { Remove-Item $Zip -Force }
    Compress-Archive -Path (Join-Path $PublishDir '*') -DestinationPath $Zip
}

Write-Host "Packages ready: $Out"
