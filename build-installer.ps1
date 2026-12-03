$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $iscc)) { throw "Inno Setup 6 is missing. Get it from https://jrsoftware.org/isdl.php" }

if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish DeskManager\DeskManager.csproj -c Release -o publish --nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

$version = (Get-Item publish\DeskManager.exe).VersionInfo.FileVersion -replace '\.0$'
& $iscc /Q "/DVersion=$version" DeskManager-Installer.iss
if ($LASTEXITCODE -ne 0) { throw "Creating the installer failed" }

Write-Host "Created DeskManager-Setup.exe $version"
