$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $PSScriptRoot
$testDir = Join-Path $projectDir 'dist\ui-tests'
New-Item -ItemType Directory -Force -Path $testDir | Out-Null
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testExe = Join-Path $testDir 'UiRegression.exe'
$compilerArgs = @('/nologo', '/target:exe', '/main:UiRegression', "/out:$testExe",
  "/resource:$(Join-Path $projectDir 'lib\releases.json'),releases.json",
  '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll',
  '/reference:System.IO.Compression.dll', '/reference:System.IO.Compression.FileSystem.dll',
  '/reference:System.Web.Extensions.dll', '/reference:System.Net.Http.dll',
  (Join-Path $PSScriptRoot 'McModMigrator.cs'), (Join-Path $PSScriptRoot 'MigrationCore.cs'),
  (Join-Path $PSScriptRoot 'DarkSelect.cs'), (Join-Path $PSScriptRoot 'UiRegression.cs'))
& $compiler @compilerArgs
if ($LASTEXITCODE -ne 0) { throw 'UI regression compilation failed' }
& $testExe
if ($LASTEXITCODE -ne 0) { throw 'UI regression tests failed' }
