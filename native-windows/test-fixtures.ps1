param(
  [string]$SourceFolder,
  [string]$OutputFolder,
  [string]$TargetVersion = '',
  [string]$Loader = ''
)
$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $PSScriptRoot
$testDir = Join-Path $projectDir 'dist\fixture-audit'
New-Item -ItemType Directory -Force -Path $testDir | Out-Null
$testExe = Join-Path $testDir 'FixtureAudit.exe'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$compilerArgs = @('/nologo', '/target:exe', '/main:FixtureAudit', "/out:$testExe",
  '/reference:System.IO.Compression.dll', '/reference:System.IO.Compression.FileSystem.dll',
  '/reference:System.Web.Extensions.dll', '/reference:System.Net.Http.dll',
  (Join-Path $PSScriptRoot 'MigrationCore.cs'), (Join-Path $PSScriptRoot 'FixtureAudit.cs'))
& $compiler @compilerArgs
if ($LASTEXITCODE -ne 0) { throw 'Fixture audit compilation failed' }
& $testExe $SourceFolder $OutputFolder $TargetVersion $Loader
if ($LASTEXITCODE -ne 0) { throw 'Fixture audit failed' }
