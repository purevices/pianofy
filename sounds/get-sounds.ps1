# Downloads the three pianos that come ready to play. They are too big for GitHub: about 75 MB, 190 MB unpacked.
# The other four are converted from the recordings named in CREDITS.txt by tools/MakePianos.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$sounds = @{
    'Classic grand piano' = 'https://freepats.zenvoid.org/Piano/YDP-GrandPiano/YDP-GrandPiano-SF2-20160804.tar.bz2'
    'Living room piano'   = 'https://freepats.zenvoid.org/Piano/UprightPianoKW/UprightPianoKW-SF2-20220221.7z'
    'Honky-tonk piano'    = 'https://github.com/freepats/old-piano-FB/releases/download/2020-04-01/PianoFB-small-SF2-20200401.7z'
}
foreach ($name in $sounds.Keys) {
    $file = Join-Path $PSScriptRoot "$name.sf2"
    if (Test-Path $file) { continue }
    $temp = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())
    New-Item -ItemType Directory "$temp\files" | Out-Null
    try {
        Invoke-WebRequest $sounds[$name] -OutFile "$temp\archive" -UseBasicParsing
        & "$env:SystemRoot\System32\tar.exe" -xf "$temp\archive" -C "$temp\files"
        if ($LASTEXITCODE) { throw "Couldn't unpack $name" }
        Get-ChildItem "$temp\files" -Recurse -Filter *.sf2 | Select-Object -First 1 | Move-Item -Destination $file
        "Got $name"
    }
    finally { Remove-Item $temp -Recurse -Force }
}
