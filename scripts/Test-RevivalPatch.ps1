[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release',
    [switch]$SkipPinnedBinary,
    [string]$PatchedGame = (Join-Path $PSScriptRoot '..\artifacts\upstream\0.0.60\files\Magicka.exe')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testRoot = Join-Path $projectRoot 'tests'
$projects = @(Get-ChildItem -LiteralPath $testRoot -Recurse -Filter 'Magicka.Revival.*.csproj' | Sort-Object FullName)
if ($projects.Count -ne 3) { throw 'Expected the three standalone production test harnesses.' }
foreach ($testProject in $projects) {
    Write-Output ('Running standalone multiplayer checks: ' + $testProject.BaseName)
    $testArguments = @('run', '--project', $testProject.FullName, '--configuration', $Configuration, '--no-build', '--no-restore')
    if ($testProject.BaseName -eq 'Magicka.Revival.Patcher.Tests' -and -not $SkipPinnedBinary) {
        $runtime = Join-Path $projectRoot ('src\Magicka.Revival.Runtime\bin\' + $Configuration + '\net35\Magicka.Revival.Runtime.dll')
        $testArguments += @('--', [IO.Path]::GetFullPath($PatchedGame), $runtime)
    }
    & dotnet @testArguments
    if ($LASTEXITCODE -ne 0) { throw ('Standalone multiplayer checks failed: ' + $testProject.BaseName) }
}
Write-Output 'All standalone multiplayer checks passed. Magicka and Steam were not launched.'
