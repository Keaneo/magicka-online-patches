[CmdletBinding()]
param([switch]$NoRestore, [ValidateSet('Debug','Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$buildArguments = @('build', (Join-Path $projectRoot 'Magicka.Revival.sln'), '--configuration', $Configuration, '--nologo')
if ($NoRestore) { $buildArguments += '--no-restore' }
& dotnet @buildArguments
if ($LASTEXITCODE -ne 0) { throw 'Standalone multiplayer patch build failed.' }
