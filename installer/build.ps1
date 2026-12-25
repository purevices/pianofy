# Makes the two files of a release in the release folder: Pianofy.msi and Pianofy.zip.
# Raise <Version> in src\Pianofy\Pianofy.csproj first, so Windows sees the new one as an update.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = "$root\release"
$app = "$out\Pianofy"
function Assert-Done($step) { if ($LASTEXITCODE) { throw "$step failed." } }

$grand = "$root\sounds\Grand piano.piano"
if (-not (Test-Path $grand)) {
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest https://github.com/purevices/pianofy/releases/download/pianos-1/Grand-piano.piano -OutFile $grand -UseBasicParsing
}
dotnet test "$root\tests\Pianofy.Tests" -c Release
Assert-Done 'Running the tests'
if (Test-Path $out) { Remove-Item $out -Recurse }

# Left-over files of another kind of build can end up in the app, and it then hangs when it opens.
foreach ($old in "$root\src\Pianofy\obj", "$root\src\Pianofy\bin") { if (Test-Path $old) { Remove-Item $old -Recurse } }
dotnet publish "$root\src\Pianofy" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -o $app
Assert-Done 'Building the app'
Copy-Item "$root\THIRD-PARTY.md" $app
[void](New-Item -ItemType Directory "$app\Licenses")
Copy-Item "$root\src\Pianofy\Fonts\*OFL.txt" "$app\Licenses"

# .NET is inside the app, so its licences come along.
$packs = (dotnet nuget locals global-packages --list) -replace '^[^:]*:\s*'
$net = Get-ChildItem "$packs\microsoft.netcore.app.runtime.win-x64" -Directory | Sort-Object { [version]$_.Name } | Select-Object -Last 1
Copy-Item "$($net.FullName)\LICENSE.TXT" "$app\Licenses\dotnet-LICENSE.txt"
Copy-Item "$($net.FullName)\THIRD-PARTY-NOTICES.TXT" "$app\Licenses\dotnet-THIRD-PARTY-NOTICES.txt"

# "1.2.0+fa44b77..." without the commit.
$version = (Get-Item "$app\Pianofy.exe").VersionInfo.ProductVersion.Split('+')[0]
dotnet build $PSScriptRoot -c Release "-p:AppFiles=$app" "-p:AppVersion=$version"
Assert-Done 'Building the installer'
Move-Item "$PSScriptRoot\bin\Release\en-us\Pianofy.msi" $out

& "$env:SystemRoot\System32\tar.exe" -a -c -f "$out\Pianofy.zip" -C $out Pianofy
Assert-Done 'Making the zip'
"Pianofy $version is ready in $out"
