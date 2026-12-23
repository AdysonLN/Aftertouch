# Measures what the overlay costs the thread that draws it, as it runs in the game: on the .NET that XIVLauncher brings,
# with code fully optimized from the start (as it is for a plugin that can be unloaded).
#   .\bench\Run.ps1                                         Aftertouch alone
#   .\bench\Run.ps1 -Slappy D:\path\to\SlappyGrabby\source  next to Slappy's own renderer
#   .\bench\Run.ps1 -Warp                                   on software Direct3D, whose driver has no command lists
param([string]$Slappy = '', [switch]$Warp, [int]$Runs = 3)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'Aftertouch.Bench'
$build = @('build', $project, '-c', 'Release', '--nologo', '-v', 'q')
if ($Slappy) { $build += "-p:Slappy=$Slappy" }
dotnet @build
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$runtime = Join-Path $env:APPDATA 'XIVLauncher\runtime'
$was = $env:DOTNET_ROOT, $env:DOTNET_TieredCompilation
try {
    if (Test-Path $runtime) { $env:DOTNET_ROOT = $runtime }
    $env:DOTNET_TieredCompilation = '0'
    $exe = Join-Path $project 'bin\Release\net10.0-windows\Aftertouch.Bench.exe'
    $more = @(if ($Warp) { '--warp' })
    & $exe --about @more
    for ($i = 0; $i -lt $Runs; $i++) {
        if ($Slappy) { & $exe Slappy @more }
        & $exe Aftertouch @more
    }
} finally { $env:DOTNET_ROOT, $env:DOTNET_TieredCompilation = $was }
