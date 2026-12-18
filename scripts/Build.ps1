param([Parameter(Mandatory)][string]$GamePath)
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
. "$PSScriptRoot\Game.ps1"
$game = Get-DinnGameFolder $GamePath
$managed = "$game\ObraDinn_Data\Managed"
Set-Location -LiteralPath $root
New-Item -ItemType Directory -Force -Path "$root\bin","$root\build" | Out-Null
$sdk = dotnet --list-sdks | Where-Object { $_ -match '^8\.' } | Select-Object -Last 1
if ($sdk -notmatch '^(\S+) \[(.+)\]$') { throw 'Install the .NET SDK 8.' }
$csc = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
$fx = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
if (!(Test-Path -LiteralPath "$fx\mscorlib.dll")) { throw 'Install the .NET Framework 4.8 targeting pack.' }
$kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$fxc = (Get-ChildItem "$kits\*\x64\fxc.exe" -File | Sort-Object FullName | Select-Object -Last 1).FullName
if (!$fxc) { throw 'Install the Windows SDK with fxc.exe.' }
$xr=& "$root\scripts\Dependencies.ps1" -Root $root
foreach ($platform in 'Win32','x64') {
    $target = if ($platform -eq 'Win32') {'DinnVRNative'} else {'DinnVRHost'}
    & cmake -S . -B "build\$platform" -G 'Visual Studio 17 2022' -A $platform "-DOPENXR_SDK_SOURCE=$xr"
    if ($LASTEXITCODE) {throw 'Native configuration failed'}
    & cmake --build "build\$platform" --config Release --target $target --parallel 4
    if ($LASTEXITCODE) {throw "Native compilation failed for $target"}
}

$refs = 'mscorlib','System','System.Core','Assembly-CSharp','UnityEngine','UnityEngine.CoreModule',
    'UnityEngine.InputModule','UnityEngine.ImageConversionModule','UnityEngine.PhysicsModule','UnityEngine.AudioModule',
    'UnityEngine.UIModule','UnityEngine.UI','Rewired_Core' | ForEach-Object { "/reference:$managed\$_.dll" }
$sources = Get-ChildItem -LiteralPath src -File -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName
& dotnet $csc /nologo /noconfig /nostdlib+ /target:library /langversion:7.3 /optimize+ /deterministic+ /out:bin\DinnVR.dll $refs $sources
if ($LASTEXITCODE) {throw 'Managed driver build failed'}

& $fxc /nologo /T vs_4_0 /E main /O3 /Qstrip_reflect /Qstrip_debug /Fo build\Ocean.cso src\OceanVR.hlsl
if ($LASTEXITCODE) {throw 'Ocean vertex shader compilation failed'}
& $fxc /nologo /T ps_4_0 /E main /O3 /Qstrip_reflect /Qstrip_debug /Fo build\Dots.cso src\DitherVR.hlsl
if ($LASTEXITCODE) {throw 'Dither pixel shader compilation failed'}
& $fxc /nologo /T ps_4_0 /E main /O3 /Qstrip_reflect /Qstrip_debug /D DIFFUSION=1 /Fo build\Diffuse.cso src\DitherVR.hlsl
if ($LASTEXITCODE) {throw 'Dither diffusion variant compilation failed'}
$framework = 'mscorlib','System','System.Core' | ForEach-Object { "/reference:$fx\$_.dll" }
$shaders = 'Ocean','Dots','Diffuse' | ForEach-Object { "/resource:build\$_.cso,$_.cso" }
& dotnet $csc /nologo /noconfig /nostdlib+ /target:exe /optimize+ /deterministic+ /out:bin\DinnVRSetup.exe $framework $shaders /reference:bin\Mono.Cecil.dll scripts\Weave.cs scripts\ShaderPatch.cs
if ($LASTEXITCODE) {throw 'Setup tool build failed'}
Write-Host 'Build complete. Run Launch Obra Dinn VR.cmd or create a release with scripts\Package.ps1.'
