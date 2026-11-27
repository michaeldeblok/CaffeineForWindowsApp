param(
    [string]$Configuration = 'Release',
    [string]$Output = 'dist'
)

$ErrorActionPreference = 'Stop'
$version = (Get-Content .\CaffeineForWindowsApp.csproj | Select-String '<Version>').ToString()
$version = ($version -replace '.*<Version>', '' -replace '</Version>.*', '').Trim()
$package = "CaffeineForWindowsApp-$version"

dotnet build .\CaffeineForWindowsApp.csproj -c $Configuration
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$bin = Join-Path $PSScriptRoot "bin\$Configuration\net48"
if (-not (Test-Path (Join-Path $bin 'CaffeineForWindowsApp.exe'))) {
    throw "Build output missing at $bin"
}

$stage = Join-Path $Output $package
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Copy-Item (Join-Path $bin 'CaffeineForWindowsApp.exe') $stage
Copy-Item .\install.ps1 $stage
Copy-Item .\README.md $stage

$zip = Join-Path $Output "$package.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$stage\*" -DestinationPath $zip
Write-Host "Packaged $zip"
