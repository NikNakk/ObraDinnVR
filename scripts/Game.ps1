# Shared by the build and the portable launcher.
function Get-DinnHash([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
        finally { $sha.Dispose() }
    } finally { $stream.Dispose() }
}

function Get-DinnGameFolder([string]$GamePath) {
    $selected = $GamePath.Trim().Trim('"')
    if ([string]::IsNullOrWhiteSpace($selected)) { throw 'Select the folder containing ObraDinn.exe.' }
    $item = Get-Item -LiteralPath $selected -ErrorAction Stop
    if (!$item.PSIsContainer -and $item.Name -eq 'ObraDinn.exe') { $item = $item.Directory }
    if (!$item.PSIsContainer) { throw 'Select the folder containing ObraDinn.exe.' }
    $hashes = @{
        'ObraDinn.exe'='26FBC9FFA777E169EF849770978DBC4690B5B4AA35B608FE4C79ADD56886BB77'
        'UnityPlayer.dll'='38416188511332DD0DF065B91AF4AEA5DF6C03DB8680BEB557FCAA0DEC20350A'
        'ObraDinn_Data\globalgamemanagers.assets'='DFF6FBF72AA00A0BBB2F1427A9F6C2D1F59EEA76788DD92F693581801CA0767E'
        'ObraDinn_Data\globalgamemanagers'='3C22581F79ABD306E264CFED603FD34835CC85ADEFEF050020FFFE43AC03272F'
        'ObraDinn_Data\Managed\Assembly-CSharp.dll'='66EA1565DA878EC3A06101458316D9AA3527EE3A010AB02864D5F92E0CDB5556'
    }
    foreach ($rel in $hashes.Keys) {
        $path = Join-Path $item.FullName $rel
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $rel. Select a complete game installation." }
        if ((Get-DinnHash $path) -ne $hashes[$rel]) {
            throw "Unsupported file $rel. This version requires the unmodified Windows 1.2.122 build described in README.md."
        }
    }
    return $item.FullName
}
