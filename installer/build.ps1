# Makes the two files of a release in the release folder: Pianofy.msi and Pianofy.zip.
# Raise <Version> in src\Pianofy\Pianofy.csproj first, so Windows sees the new one as an update.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = "$root\release"
$app = "$out\Pianofy"
function Assert-Done($step) { if ($LASTEXITCODE) { throw "$step failed." } }

if (-not (Test-Path "$root\sounds\*.sf2")) { throw 'The pianos are missing. Copy the .sf2 files from the last release into the sounds folder.' }
if (Test-Path $out) { Remove-Item $out -Recurse }

dotnet publish "$root\src\Pianofy" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o $app
Assert-Done 'Building the app'
Copy-Item "$root\THIRD-PARTY.md" $app
[void](New-Item -ItemType Directory "$app\Licenses")
Copy-Item "$root\src\Pianofy\Fonts\*OFL.txt" "$app\Licenses"

# "1.2.0+fa44b77..." without the commit.
$version = (Get-Item "$app\Pianofy.exe").VersionInfo.ProductVersion.Split('+')[0]
dotnet build $PSScriptRoot -c Release "-p:AppFiles=$app" "-p:AppVersion=$version"
Assert-Done 'Building the installer'
Move-Item "$PSScriptRoot\bin\Release\en-us\Pianofy.msi" $out

& "$env:SystemRoot\System32\tar.exe" -a -c -f "$out\Pianofy.zip" -C $out Pianofy
Assert-Done 'Making the zip'
"Pianofy $version is ready in $out"
