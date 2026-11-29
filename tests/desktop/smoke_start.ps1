$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$env:DOTNET_ROOT = Join-Path $projectRoot 'lab/stage1/.tools/dotnet'
$applicationExe = Join-Path $projectRoot 'src/TruckRadio.Desktop/bin/Release/net10.0-windows/TruckRadio.Desktop.exe'
$smokeProcess = Start-Process -FilePath $applicationExe -ArgumentList @('--root', ('"' + $projectRoot + '"'), '--smoke') -WorkingDirectory $projectRoot -WindowStyle Hidden -PassThru
try {
    if (-not $smokeProcess.WaitForExit(15000)) { throw 'GUI process did not exit normally' }
    if ($smokeProcess.ExitCode -ne 0) { throw 'GUI process returned a failure exit code' }
    $resultPath = Join-Path $projectRoot 'lab/stage4c/startup-smoke.json'
    $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
    if (-not $result.passed -or $result.processId -ne $smokeProcess.Id) { throw 'Own-process smoke evidence missing or invalid' }
    Write-Output 'PASS GUI apphost startup and normal window close'
} finally {
    $smokeProcess.Refresh()
    if (-not $smokeProcess.HasExited) { Stop-Process -Id $smokeProcess.Id -Force }
    $smokeProcess.Dispose()
}
