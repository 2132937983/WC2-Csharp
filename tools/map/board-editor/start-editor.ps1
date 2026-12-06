param(
  [ValidateRange(1024, 65535)]
  [int]$Port = 8765,
  [switch]$NoBrowser
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
$editorUrl = "http://127.0.0.1:$Port/tools/map/board-editor/"

function Test-EditorReady {
  try {
    $response = Invoke-WebRequest -Uri $editorUrl -UseBasicParsing -TimeoutSec 2
    return $response.StatusCode -eq 200 -and $response.Content.Contains('id="mapCanvas"')
  } catch {
    return $false
  }
}

if (Test-EditorReady) {
  Write-Host "Editor is already running: $editorUrl"
  if (-not $NoBrowser) { Start-Process $editorUrl }
  return
}

$pythonCommand = Get-Command python -CommandType Application -ErrorAction SilentlyContinue
$pythonArguments = @()
if (-not $pythonCommand) {
  $pythonCommand = Get-Command py -CommandType Application -ErrorAction SilentlyContinue
  $pythonArguments = @('-3')
}
if (-not $pythonCommand) {
  throw 'Python 3 was not found. Install Python and enable its PATH option.'
}

# Start-Process joins its argument list on Windows, so quote the directory.
$pythonArguments += @('-m', 'http.server', "$Port", '--bind', '127.0.0.1',
  '--directory', ('"' + $projectRoot + '"'))
$serverProcess = $null
$readKeyboard = $false
$previousControlCMode = $false
try {
  $serverProcess = Start-Process -FilePath $pythonCommand.Source -ArgumentList $pythonArguments `
    -WorkingDirectory $projectRoot -WindowStyle Hidden -PassThru
  $ready = $false
  for ($attempt = 0; $attempt -lt 30; $attempt++) {
    if ($serverProcess.HasExited) {
      throw "Server exited. Check Python and whether port $Port is occupied."
    }
    if (Test-EditorReady) { $ready = $true; break }
    Start-Sleep -Milliseconds 200
  }
  if (-not $ready) { throw "Server did not become ready: $editorUrl" }
  Write-Host "Editor: $editorUrl"
  Write-Host 'Keep this PowerShell window open. Press Ctrl+C to stop the server.'
  if (-not $NoBrowser) { Start-Process $editorUrl }
  if (-not [Console]::IsInputRedirected) {
    $previousControlCMode = [Console]::TreatControlCAsInput
    [Console]::TreatControlCAsInput = $true
    $readKeyboard = $true
  }
  while (-not $serverProcess.HasExited) {
    if ($readKeyboard -and [Console]::KeyAvailable) {
      $key = [Console]::ReadKey($true)
      if ($key.KeyChar -eq [char]3) { break }
    }
    Start-Sleep -Milliseconds 200
  }
} finally {
  if ($readKeyboard) { [Console]::TreatControlCAsInput = $previousControlCMode }
  if ($null -ne $serverProcess -and -not $serverProcess.HasExited) {
    Stop-Process -Id $serverProcess.Id -ErrorAction SilentlyContinue
  }
}
