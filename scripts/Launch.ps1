param(
    [string]$GamePath,
    [ValidateRange(40,125)][int]$Percent = 100,
    [switch]$StageOnly
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\Game.ps1"
$root = Split-Path -Parent $PSScriptRoot
$run = Join-Path $root 'run'
$bin = Join-Path $root 'bin'
$stamp = 'ObraDinnVR-0.1.0'
if (Get-Process ObraDinnVR -ErrorAction SilentlyContinue) { throw 'Close the running VR game first.' }

foreach ($file in 'DinnVRSetup.exe','DinnVR.dll','DinnVRHost.exe','DinnVRNative.dll','Mono.Cecil.dll') {
    if (!(Test-Path -LiteralPath "$bin\$file" -PathType Leaf)) {
        throw "Missing bin\$file. Extract the Windows ZIP from Releases or build the source first."
    }
}

function Confirm-DinnCopy([string]$Path) {
    $expected = @{
        'ObraDinnVR.exe'='26FBC9FFA777E169EF849770978DBC4690B5B4AA35B608FE4C79ADD56886BB77'
        'UnityPlayer.dll'='38416188511332DD0DF065B91AF4AEA5DF6C03DB8680BEB557FCAA0DEC20350A'
        'ObraDinnVR_Data\globalgamemanagers'='4233A677DF47DBB51AC3F4E77CC00DE47D47A25AF6FDFD6DE1ED0EC3AE6D13BB'
        'ObraDinnVR_Data\globalgamemanagers.assets'='2BEF315D798E27170A1D473F459639F9BA3DDEDE658EFA9A4B4DC174E3F4718F'
        'ObraDinnVR_Data\Managed\Assembly-CSharp.dll'='FAE7F9DD195201A30B73326B8CC552A3B9CABB0A69048722DE088ED548111E44'
    }
    foreach ($rel in 'DinnVRNative.dll','DinnVRHost.exe','ObraDinnVR_Data\Managed\DinnVR.dll') {
        $leaf = Split-Path -Leaf $rel
        $expected[$rel] = Get-DinnHash "$bin\$leaf"
    }
    foreach ($rel in $expected.Keys) {
        $installed = Join-Path $Path $rel
        if (!(Test-Path -LiteralPath $installed -PathType Leaf) -or
            (Get-DinnHash $installed) -ne $expected[$rel]) {
            throw "Unexpected VR file $rel. With the game closed, rename the run folder and launch again. Keep your saves folder."
        }
    }
}

if (Test-Path -LiteralPath "$run\ready.txt") {
    if ((Get-Content -LiteralPath "$run\ready.txt" -First 1) -ne $stamp) {
        throw 'A different installation uses this folder. Extract the release to a fresh folder.'
    }
    Confirm-DinnCopy $run
} else {
    if (Test-Path -LiteralPath $run) { throw 'The run folder already exists. Extract to a fresh folder or rename the old run folder.' }
    if ([string]::IsNullOrWhiteSpace($GamePath)) {
        Write-Host 'Select your unmodified Windows game. Setup needs about 2.1 GB for a separate VR copy.'
        $GamePath = Read-Host 'Paste the path to the folder containing ObraDinn.exe (or drag the EXE here)'
    }
    $game = Get-DinnGameFolder $GamePath
    if (($root+'\').StartsWith($game.TrimEnd('\')+'\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Extract the mod to a writable folder outside the game installation.'
    }
    $stage = Join-Path $root ('run-setup-' + [Guid]::NewGuid().ToString('N'))
    $private = "$stage\ObraDinnVR_Data"
    New-Item -ItemType Directory -Path $stage | Out-Null
    Write-Host 'Copying the game for VR...'
    Copy-Item -LiteralPath "$game\ObraDinn.exe" -Destination "$stage\ObraDinnVR.exe"
    Copy-Item -LiteralPath "$game\UnityPlayer.dll","$bin\DinnVRNative.dll","$bin\DinnVRHost.exe" -Destination $stage
    Copy-Item -LiteralPath "$game\ObraDinn_Data" -Destination $private -Recurse -Force
    Copy-Item -LiteralPath "$bin\DinnVR.dll" -Destination "$private\Managed" -Force
    foreach ($rel in 'globalgamemanagers','app.info','Managed\Assembly-CSharp.dll','globalgamemanagers.assets') {
        (Get-Item -LiteralPath "$private\$rel").IsReadOnly = $false
    }

    # The equal-length product name gives the copy its own Unity preferences.
    $settings = "$private\globalgamemanagers"
    $bytes = [IO.File]::ReadAllBytes($settings)
    $ascii = [Text.Encoding]::ASCII
    if ($ascii.GetString($bytes,4144,8) -ne 'ObraDinn') {throw 'Unexpected Unity player settings'}
    $ascii.GetBytes('ObraVR01').CopyTo($bytes,4144)
    [IO.File]::WriteAllBytes($settings,$bytes)
    [IO.File]::WriteAllText("$private\app.info",("3909"+[char]10+"ObraVR01"),$ascii)

    & "$bin\DinnVRSetup.exe" "$game\ObraDinn_Data\Managed\Assembly-CSharp.dll" "$bin\DinnVR.dll" "$private\Managed\Assembly-CSharp.dll" "$game\ObraDinn_Data\globalgamemanagers.assets" "$private\globalgamemanagers.assets"
    if ($LASTEXITCODE) {throw 'Setup failed. Check the game version and the .NET Framework 4.8 runtime.'}
    Confirm-DinnCopy $stage
    Set-Content -LiteralPath "$stage\ready.txt" -Value $stamp -Encoding ASCII
    Rename-Item -LiteralPath $stage -NewName 'run'
}

$play = Join-Path $root 'saves\play'
if (!(Test-Path -LiteralPath $play)) {
    New-Item -ItemType Directory -Path $play -Force | Out-Null
    $saves = "$env:USERPROFILE\AppData\LocalLow\3909\ObraDinn"
    if (Test-Path -LiteralPath $saves) {
        Get-ChildItem -LiteralPath $saves -Filter 'ObraDinnSave-P*.txt' -File | Copy-Item -Destination $play
    }
}
New-Item -ItemType Directory -Force -Path "$root\logs" | Out-Null
if ($StageOnly) {Write-Host 'Verified Obra Dinn VR. Ready to launch.'; return}
$env:DINNVR_PERCENT = "$Percent"
$env:DINNVR_TEST = '0'
$env:DINNVR_HARDWARE_CHECK = '0'
$argsList = '-force-d3d11 -screen-fullscreen 0 -screen-width 1280 -screen-height 720 -logFile "' + $root + '\logs\Unity.log" freefps log'
$process = Start-Process -FilePath "$run\ObraDinnVR.exe" -WorkingDirectory $run -ArgumentList $argsList -WindowStyle Normal -PassThru
Write-Host "Obra Dinn VR started as $($process.Id) at $Percent% per eye."
