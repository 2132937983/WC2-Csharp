param(
    [Parameter(Mandatory = $true)][string]$MapFile,
    [string]$SaveFile,
    [int]$Width = 1280,
    [int]$Height = 800
)
$ErrorActionPreference = 'Stop'
$mapPath = (Resolve-Path -LiteralPath $MapFile).Path
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$previewArgs = @('run', '--project', (Join-Path $repoRoot 'WC2/WC2.csproj'), '--',
    '--map-preview', $mapPath, '--width', "$Width", '--height', "$Height")
if ($SaveFile) { $previewArgs += @('--map-save', [IO.Path]::GetFullPath($SaveFile)) }
& dotnet @previewArgs
if ($LASTEXITCODE -ne 0) { throw "Map preview exited with code $LASTEXITCODE" }
