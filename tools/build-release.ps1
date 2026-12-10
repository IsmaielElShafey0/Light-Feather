# Builds Light Feather and its setup, and puts the release files in bin\:
#   LightFeather-<version>-Setup.exe   the setup: installs, updates and uninstalls Light Feather
#   LightFeather-<version>.zip         the app on its own (exe, README, LICENSE, CHANGELOG), to run from any folder
# Usage: powershell -ExecutionPolicy Bypass -File tools\build-release.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (Get-Process LightFeather, LightFeatherSetup -ErrorAction SilentlyContinue) {
    throw 'Close Light Feather and its setup first: the build replaces their files.'
}
$version = (Select-Xml -Path LightFeather.csproj -XPath '//Version').Node.InnerText
$setupVersion = (Select-Xml -Path setup\LightFeatherSetup.csproj -XPath '//Version').Node.InnerText
if ($version -ne $setupVersion) { throw "The app is $version but the setup is ${setupVersion}: set both <Version> elements." }

dotnet build LightFeather.csproj -c Release -nologo -v q
if ($LASTEXITCODE) { throw 'The app did not build.' }
# The setup carries bin\Release\LightFeather.exe, so it builds second.
dotnet build setup\LightFeatherSetup.csproj -c Release -nologo -v q
if ($LASTEXITCODE) { throw 'The setup did not build.' }
dotnet build-server shutdown | Out-Null

$setup = "bin\LightFeather-$version-Setup.exe"
$zip = "bin\LightFeather-$version.zip"
Copy-Item setup\bin\Release\LightFeatherSetup.exe $setup -Force
$stage = Join-Path ([IO.Path]::GetTempPath()) "LightFeather-$version-zip"
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $stage | Out-Null
Copy-Item bin\Release\LightFeather.exe, README.md, LICENSE.md, CHANGELOG.md $stage
Compress-Archive -Path "$stage\*" -DestinationPath $zip -Force
Remove-Item $stage -Recurse -Force

Get-Item $setup, $zip | ForEach-Object {
    '{0}  {1:N0} bytes  SHA-256 {2}' -f $_.Name, $_.Length, (Get-FileHash $_.FullName -Algorithm SHA256).Hash
}
