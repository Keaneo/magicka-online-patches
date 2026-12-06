[CmdletBinding()]
param([string]$Destination = (Join-Path $PSScriptRoot '..\artifacts\upstream\0.0.60'))
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$version = '0.0.60'
$archiveHash = '154b58f201106772d4a39feb537ad55ba64c1f280982b1d6b428bd57f56d7771'
$uri = 'https://github.com/Alexander-Aue-Johr/magicka-patch/releases/download/0.0.60/magicka-community-patch-0.0.60-files-only.zip'
$destinationPath = [IO.Path]::GetFullPath($Destination)
[IO.Directory]::CreateDirectory($destinationPath) | Out-Null
$archive = Join-Path $destinationPath 'magicka-community-patch-0.0.60-files-only.zip'
if (-not (Test-Path -LiteralPath $archive)) {
    $partial = $archive + '.partial'
    Invoke-WebRequest -Uri $uri -OutFile $partial -TimeoutSec 60
    if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $archiveHash) {
        throw 'Downloaded patch archive does not match the pinned GitHub release digest.'
    }
    Move-Item -LiteralPath $partial -Destination $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $archiveHash) {
    throw 'Existing archive does not match the pinned release digest.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$filesPath = Join-Path $destinationPath 'files'
[IO.Directory]::CreateDirectory($filesPath) | Out-Null
$filesRoot = [IO.Path]::GetFullPath($filesPath).TrimEnd('\') + '\'
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
$manifestFiles = @()
try {
    if ($zip.Entries.Count -gt 100) { throw 'Unexpectedly large patch entry count.' }
    $totalLength = 0L
    foreach ($entry in $zip.Entries) {
        $relative = $entry.FullName.Replace('/', '\')
        if ([string]::IsNullOrWhiteSpace($relative) -or $relative.Contains(':') -or
            [IO.Path]::IsPathRooted($relative) -or ($relative.Split('\') -contains '..')) {
            throw ('Unsafe archive path: ' + $entry.FullName)
        }
        $target = [IO.Path]::GetFullPath((Join-Path $filesPath $relative))
        if (-not $target.StartsWith($filesRoot, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Archive entry escaped staging directory.'
        }
        $totalLength += $entry.Length
        if ($totalLength -gt 30MB) { throw 'Unexpected uncompressed patch size.' }
        if ($entry.Name.Length -eq 0) {
            [IO.Directory]::CreateDirectory($target) | Out-Null
            continue
        }
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        $inputStream = $entry.Open()
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $expectedHash = [BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace('-', '').ToLowerInvariant() }
            finally { $sha.Dispose() }
        } finally { $inputStream.Dispose() }
        if (Test-Path -LiteralPath $target) {
            if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $expectedHash) {
                throw ('Existing staged file differs: ' + $relative)
            }
        } else {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
        }
        $manifestFiles += [pscustomobject][ordered]@{ path = $relative.Replace('\', '/'); sha256 = $expectedHash; length = $entry.Length }
    }
} finally { $zip.Dispose() }
$manifest = [ordered]@{
    schemaVersion = 1
    patchVersion = $version
    sourceUrl = $uri
    sourceArchiveSha256 = $archiveHash
    files = $manifestFiles
}
$manifestPath = Join-Path $destinationPath 'payload-manifest.json'
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Output ('Verified patch archive SHA-256: ' + $archiveHash)
Write-Output ('Payload manifest: ' + $manifestPath)
$manifestFiles | Format-Table path,length,sha256 -AutoSize
