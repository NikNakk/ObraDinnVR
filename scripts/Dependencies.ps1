# Build-time downloads only. Reuse an existing verified download for offline rebuilds.
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$deps = "$Root\build\deps"
New-Item -ItemType Directory -Force -Path $deps | Out-Null
function Get-DinnArchive([string]$File, [string]$Url, [string]$Digest) {
    $path = Join-Path $deps $File
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $path
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $Digest) {
        throw "Unexpected SHA-256 for $path. Check the download before rebuilding."
    }
    return $path
}

$pin = '64f2b37c8c6da3d83c9b4d11865ba1fb752cb8ec'
$xr = Get-DinnArchive 'OpenXR-SDK-1.1.60.zip' "https://codeload.github.com/KhronosGroup/OpenXR-SDK/zip/$pin" '2F1B95799D0D70C8CFC7D1A477804F083B9AD90802AAF8E86ABE357627BF19E5'
$cecil = Get-DinnArchive 'mono.cecil.0.11.6.nupkg' 'https://api.nuget.org/v3-flatcontainer/mono.cecil/0.11.6/mono.cecil.0.11.6.nupkg' 'D2A23832AAA948BA9A01ACC42B5726E34C5F995958F1B30D45C0E7C70B3A72D5'
if (!(Test-Path -LiteralPath "$deps\OpenXR-SDK-$pin\CMakeLists.txt")) {
    [IO.Compression.ZipFile]::ExtractToDirectory($xr,$deps)
}
$zip = [IO.Compression.ZipFile]::OpenRead($cecil)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('lib/net40/Mono.Cecil.dll'),"$Root\bin\Mono.Cecil.dll",$true)
} finally { $zip.Dispose() }
return "$deps\OpenXR-SDK-$pin"
