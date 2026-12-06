[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$StagingDirectory = (Join-Path $PSScriptRoot '..\artifacts\revival\multiplayer-0.1.0'),
    [string]$PatchedGame = (Join-Path $PSScriptRoot '..\artifacts\upstream\0.0.60\files\Magicka.exe')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$revivalRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts\revival')).TrimEnd('\') + '\'
$stage = [IO.Path]::GetFullPath($StagingDirectory).TrimEnd('\')
if (-not $stage.StartsWith($revivalRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Local transformed game binaries must stay in a new directory under ignored artifacts/revival/.'
}
if (Test-Path -LiteralPath $stage) { throw 'Choose a new staging directory; existing artifacts are not overwritten.' }

# A textual prefix alone would allow an existing junction to redirect binary output.
$ancestor = $stage
while ($ancestor -and $ancestor.Length -ge $projectRoot.Length) {
    if (Test-Path -LiteralPath $ancestor) {
        $item = Get-Item -LiteralPath $ancestor -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw ('Staging through a junction or symbolic link is not supported: ' + $ancestor)
        }
    }
    if ($ancestor -eq $projectRoot) { break }
    $ancestor = [IO.Path]::GetDirectoryName($ancestor)
}

$base = [IO.Path]::GetFullPath($PatchedGame)
$runtime = Join-Path $projectRoot 'src\Magicka.Revival.Runtime\bin\Release\net35\Magicka.Revival.Runtime.dll'
$patcher = Join-Path $projectRoot 'tools\Magicka.Revival.Patcher\bin\Release\net8.0\Magicka.Revival.Patcher.dll'
foreach ($required in @($base, $runtime, $patcher)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) {
        throw ('Build or download prerequisite missing: ' + $required)
    }
}
$baseHash = 'f9457611b5407f40a21548c979c7856d8bc4ef43c9fddcf5c4570494029e347d'
if ((Get-FileHash -LiteralPath $base -Algorithm SHA256).Hash -ne $baseHash) {
    throw 'Expected the pinned, unmodified Community Patch 0.0.60 executable.'
}
$runtimeHash = (Get-FileHash -LiteralPath $runtime -Algorithm SHA256).Hash.ToLowerInvariant()
if (-not $PSCmdlet.ShouldProcess($stage, 'Prepare a local experimental Revival patch without installing or launching it')) { return }

[IO.Directory]::CreateDirectory($stage) | Out-Null
$stagedRuntime = Join-Path $stage 'Magicka.Revival.Runtime.dll'
Copy-Item -LiteralPath $runtime -Destination $stagedRuntime
if ((Get-FileHash -LiteralPath $stagedRuntime -Algorithm SHA256).Hash -ne $runtimeHash) {
    throw 'Runtime copy differs from the preflight payload; staging retained for diagnosis.'
}
$output = Join-Path $stage 'Magicka.exe'
& dotnet $patcher $base $stagedRuntime $output
if ($LASTEXITCODE -ne 0) { throw 'Static executable transformation failed; staging retained for diagnosis.' }
if ((Get-FileHash -LiteralPath $base -Algorithm SHA256).Hash -ne $baseHash -or
    (Get-FileHash -LiteralPath $runtime -Algorithm SHA256).Hash -ne $runtimeHash -or
    (Get-FileHash -LiteralPath $stagedRuntime -Algorithm SHA256).Hash -ne $runtimeHash) {
    throw 'An input or staged runtime changed during preparation; no manifest was written.'
}

$reportFile = Join-Path $stage 'Magicka.exe.patch-report.json'
$report = Get-Content -LiteralPath $reportFile -Raw | ConvertFrom-Json
if ($report.InputSha256 -ne $baseHash -or $report.RuntimeSha256 -ne $runtimeHash -or
    $report.OutputSha256 -ne (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash -or
    $report.GameplayValidated -ne $false) {
    throw 'Transformation report does not match the staged payload; no manifest was written.'
}
$entries = @()
foreach ($relative in @('Magicka.exe', 'Magicka.Revival.Runtime.dll', 'Magicka.exe.patch-report.json')) {
    $file = Get-Item -LiteralPath (Join-Path $stage $relative)
    $entries += [pscustomobject][ordered]@{
        path = $relative
        sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        length = $file.Length
    }
}
$manifest = [ordered]@{
    schemaVersion = 1
    kind = 'Magicka.Revival.Experimental'
    version = '0.1.0'
    basePatchVersion = '0.0.60'
    baseExeSha256 = $baseHash
    experimental = $true
    gameplayValidated = $false
    onlineGameplayValidated = $false
    installed = $false
    gameStarted = $false
    redistribution = 'Source and authored tools only; do not redistribute the transformed game executable.'
    files = $entries
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $stage 'manifest.json') -Encoding utf8
Write-Output ('Staged local experimental Revival patch: ' + $stage)
Write-Output 'Not installed. No game was launched. Do not redistribute the transformed game executable.'
