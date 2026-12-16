# Package by allowlist. Game data, generated files from the local game and
# development artifacts are never inputs to the distributable archive.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$version = '0.1.0'
$top = "ObraDinnVR-$version"
$name = "$top-Windows.zip"
$files = @(
    'Launch Obra Dinn VR.cmd', 'README.md', 'THIRD_PARTY.md',
    'scripts/Launch.ps1','scripts/Game.ps1',
    'bin/DinnVRNative.dll','bin/DinnVRHost.exe','bin/DinnVR.dll','bin/DinnVRSetup.exe','bin/Mono.Cecil.dll',
    'licenses/JsonCpp.txt','licenses/OpenXR-Apache-2.0.txt','licenses/OpenXR-MIT.txt','licenses/Mono.Cecil.txt'
)
$archive = Join-Path $dist $name
$stage = Join-Path $dist ($name+'.'+[guid]::NewGuid().ToString('N'))
$zip = [IO.Compression.ZipFile]::Open($stage,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($rel in $files) {
        $path = Join-Path $root $rel
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$path,"$top/$rel") | Out-Null
    }
} finally { $zip.Dispose() }
$zip = [IO.Compression.ZipFile]::OpenRead($stage)
try {
    if ($zip.Entries.Count -ne $files.Count) {throw 'Unexpected entry count'}
    foreach ($rel in $files) {
        $stream = $zip.GetEntry("$top/$rel").Open()
        try {
            $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
            if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $root $rel)).Hash) {throw "Archive mismatch for $rel"}
        } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }
Move-Item -LiteralPath $stage -Destination $archive -Force
$sum = (Get-FileHash -LiteralPath $archive).Hash.ToLowerInvariant()
"$sum  $name" | Set-Content -LiteralPath "$dist\SHA256SUMS.txt" -Encoding ASCII
Write-Host "$archive  $sum"
