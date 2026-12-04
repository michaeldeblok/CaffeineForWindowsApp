param(
    [string]$Configuration = 'Release',
    [string]$Output = 'dist'
)

$ErrorActionPreference = 'Stop'
[xml]$csproj = Get-Content .\CaffeineForWindowsApp.csproj
$pg = $csproj.Project.PropertyGroup
$version = $pg.Version.Trim()
$fileVersion = $pg.FileVersion.Trim()
$product = $pg.Product.Trim()
$company = $pg.Company.Trim()
$description = $pg.Description.Trim()
$package = "CaffeineForWindowsApp-$version"

$bin = Join-Path $PSScriptRoot "bin\$Configuration\net48"
$outExe = Join-Path $bin 'CaffeineForWindowsApp.exe'

$hasDotnetSdk = $false
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $sdks = (& dotnet --list-sdks 2>$null)
    if ($LASTEXITCODE -eq 0 -and ($sdks | Measure-Object).Count -gt 0) {
        $hasDotnetSdk = $true
    }
}

if ($hasDotnetSdk) {
    dotnet build .\CaffeineForWindowsApp.csproj -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} else {
    $cscCandidates = @(
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
        'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    )
    $csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $csc) {
        throw 'No .NET SDK and no csc.exe compiler found.'
    }

    Write-Host "No .NET SDK detected; compiling net48 binary with $csc"
    New-Item -ItemType Directory -Path $bin -Force | Out-Null
    $objDir = Join-Path $PSScriptRoot "obj\$Configuration\net48"
    New-Item -ItemType Directory -Path $objDir -Force | Out-Null

    $asmInfoPath = Join-Path $objDir 'AssemblyInfo.g.cs'
    $asmInfo = @"
using System.Reflection;
using System.Runtime.Versioning;
[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("CaffeineForWindowsApp")]
[assembly: AssemblyProduct("$product")]
[assembly: AssemblyCompany("$company")]
[assembly: AssemblyDescription("$description")]
[assembly: AssemblyVersion("$fileVersion")]
[assembly: AssemblyFileVersion("$fileVersion")]
[assembly: AssemblyInformationalVersion("$version")]
"@
    Set-Content -Path $asmInfoPath -Value $asmInfo -Encoding UTF8

    $sources = Get-ChildItem -Path $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
    $fwRefDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
    $isRoslyn = $csc -like '*Roslyn*'

    $argsList = @(
        '/nologo',
        '/target:winexe',
        '/platform:anycpu',
        '/utf8output',
        "/out:$outExe",
        "/win32icon:$(Join-Path $PSScriptRoot 'Resources\caffeine.ico')",
        "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')",
        "/resource:$(Join-Path $PSScriptRoot 'Resources\caffeine.ico'),CaffeineForWindowsApp.Resources.caffeine.ico",
        "/reference:$fwRefDir\mscorlib.dll",
        "/reference:$fwRefDir\System.dll",
        "/reference:$fwRefDir\System.Core.dll",
        "/reference:$fwRefDir\System.Drawing.dll",
        "/reference:$fwRefDir\System.Windows.Forms.dll"
    )
    if ($Configuration -eq 'Release') {
        $argsList += '/optimize+'
    } else {
        $argsList += '/debug+'
    }
    if ($isRoslyn) {
        $argsList += @('/langversion:7.3', '/deterministic', '/nostdlib+', '/noconfig')
    }
    $argsList += $asmInfoPath
    $argsList += $sources

    & $csc @argsList
    if ($LASTEXITCODE -ne 0) { throw "csc.exe build failed (exit $LASTEXITCODE)." }
}

if (-not (Test-Path $outExe)) {
    throw "Build output missing at $bin"
}

$stage = Join-Path $Output $package
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Copy-Item $outExe $stage
Copy-Item .\CaffeineForWindowsApp.ini $stage
Copy-Item .\install.ps1 $stage
Copy-Item .\README.md $stage

$zip = Join-Path $Output "$package.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$stage\*" -DestinationPath $zip
Write-Host "Packaged $zip"
