param([Parameter(Mandatory=$true)][string]$Version)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$published = Join-Path $repo 'src\ExternalDrivePanel\bin\publish-latest'
$release = Join-Path $repo "dist\releases\$Version"
$exe = Get-Item -LiteralPath (Join-Path $published 'ExternalDrivePanel.exe')
if ($exe.VersionInfo.FileVersion -ne "$Version.0" -or ($exe.VersionInfo.ProductVersion -split '\+', 2)[0] -ne $Version) { throw 'Executable version mismatch.' }
$binary = [IO.BinaryReader]::new([IO.File]::OpenRead($exe.FullName))
try {
    $binary.BaseStream.Position = 0x3c
    $pe = $binary.ReadInt32()
    $binary.BaseStream.Position = $pe
    if ($binary.ReadUInt32() -ne 0x4550 -or $binary.ReadUInt16() -ne 0x8664) { throw 'Application is not a Windows AMD64 executable.' }
} finally { $binary.Dispose() }
$files = @(Get-ChildItem -LiteralPath $published -Recurse -File)
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($published, $file.FullName)
    if ($relative -notmatch '^(ExternalDrivePanel\.exe|README\.txt|LICENSE\.txt|THIRD-PARTY-NOTICES\.txt|D3DCompiler_47_cor3\.dll|PenImc_cor3\.dll|PresentationNative_cor3\.dll|vcruntime140_cor3\.dll|wpfgfx_cor3\.dll|licenses[\\/][^\\/]+)$') { throw "Unexpected package content: $relative" }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = Join-Path $release "ExternalDrivePanel-$Version-full.nupkg"
$zip = [IO.Compression.ZipFile]::OpenRead($package)
try {
    $spec = @($zip.Entries | Where-Object FullName -like '*.nuspec')
    if ($spec.Count -ne 1) { throw 'Package identity missing.' }
    $reader = [IO.StreamReader]::new($spec[0].Open())
    try { [xml]$manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($manifest.package.metadata.id -ne 'ExternalDrivePanel' -or $manifest.package.metadata.version -ne $Version) { throw 'Package identity/version mismatch.' }
    if (@($zip.Entries | Where-Object { $_.FullName -match '(?i)(Smoke|\.pdb$|\.xlsx$|config\.json$|\.cs$|\.log$|inline-icon|publish-development)' }).Count -gt 0) { throw 'Development/test/user data leaked into package.' }
    if (@($zip.Entries | Where-Object FullName -eq 'lib/app/ExternalDrivePanel.exe').Count -ne 1) { throw 'Packaged application executable missing.' }
    $stream = ($zip.Entries | Where-Object FullName -eq 'lib/app/ExternalDrivePanel.exe').Open()
    try {
        $sha = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
        if ($sha -ine (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash) { throw 'Packaged executable differs from the validated published executable.' }
    } finally { $stream.Dispose() }
} finally { $zip.Dispose() }
$feed = Get-Content -LiteralPath (Join-Path $release 'releases.win.json') -Raw | ConvertFrom-Json
$asset = @($feed.Assets | Where-Object { $_.Version -eq $Version -and $_.Type -eq 'Full' })
if ($asset.Count -ne 1 -or $asset[0].FileName -ne [IO.Path]::GetFileName($package) -or $asset[0].Size -ne (Get-Item -LiteralPath $package).Length) { throw 'Feed package version/name/size mismatch.' }
if ((Get-FileHash -LiteralPath $package -Algorithm SHA1).Hash -ine $asset[0].SHA1) { throw 'Velopack SHA1 package hash mismatch.' }
foreach ($line in Get-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt')) {
    if ($line -notmatch '^([a-f0-9]{64})  ([^\\/]+)$') { throw 'Malformed SHA256SUMS.' }
    if ((Get-FileHash -LiteralPath (Join-Path $release $Matches[2]) -Algorithm SHA256).Hash -ine $Matches[1]) { throw 'Release SHA256 mismatch.' }
}
$signature = (Get-AuthenticodeSignature -LiteralPath $exe.FullName).Status
if ($signature -ne 'NotSigned' -and $signature -ne 'Valid') { throw "Unexpected signature status: $signature" }
Write-Host "PASS package: Windows x64 single-file $Version; unchanged ExternalDrivePanel identity; executable/feed/nuspec versions; bounded content allowlist; SHA1/SHA256; signature policy=$signature."
