param(
    [string]$Version = "0.1.0",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

Write-Host "[Package] Building AutoSmeltInBag ($Configuration)..."
& dotnet build -c $Configuration -p:PluginDeployDir=""
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$dllPath = Join-Path $repoRoot "bin\$Configuration\AutoSmeltInBag.dll"
if (-not (Test-Path $dllPath)) {
    throw "Built DLL not found at $dllPath"
}

$distDir = Join-Path $repoRoot "dist"
$stageDir = Join-Path $distDir "stage_thunderstore"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $stageDir "plugins") -Force | Out-Null

Copy-Item (Join-Path $repoRoot "thunderstore\manifest.json") $stageDir
Copy-Item (Join-Path $repoRoot "thunderstore\icon.png") $stageDir
Copy-Item (Join-Path $repoRoot "README.md") $stageDir
Copy-Item (Join-Path $repoRoot "CHANGELOG.md") $stageDir
Copy-Item $dllPath (Join-Path $stageDir "plugins\AutoSmeltInBag.dll")

$zipPath = Join-Path $distDir "AutoSmeltInBag-v$Version-Release.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }

Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
Remove-Item $stageDir -Recurse -Force

Write-Host "[Package] Created distributable archive: $zipPath"
