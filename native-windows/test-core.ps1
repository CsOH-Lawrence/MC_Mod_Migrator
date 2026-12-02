param([switch]$SyntheticOnly)
$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $PSScriptRoot
$testDir = Join-Path $projectDir 'dist\fixture-audit\after-fix'
New-Item -ItemType Directory -Force -Path $testDir | Out-Null
$testExe = Join-Path $testDir 'CoreRegression.exe'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /target:exe /main:CoreRegression "/out:$testExe" /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll /reference:System.Web.Extensions.dll /reference:System.Net.Http.dll (Join-Path $PSScriptRoot 'MigrationCore.cs') (Join-Path $PSScriptRoot 'CoreRegression.cs')
if ($LASTEXITCODE -ne 0) { throw 'Core regression compilation failed' }
if ($SyntheticOnly) { & $testExe $projectDir --synthetic-only } else { & $testExe $projectDir }
if ($LASTEXITCODE -ne 0) { throw 'Core regression failed' }
