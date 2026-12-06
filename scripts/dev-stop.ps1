<#
.SYNOPSIS
  Stops core-api and admin-web started by dev-start.ps1. -All also stops the container stack (data kept).
#>
param([switch]$All)
$root = Split-Path -Parent $PSScriptRoot
$run = Join-Path $root '.run'
foreach ($app in 'core-api', 'admin-web', 'ai-service') {
    $pidFile = Join-Path $run "$app.pid"
    if (Test-Path $pidFile) {
        $id = [int](Get-Content $pidFile)
        # /T stops the whole process tree (pnpm → node/vite).
        taskkill /PID $id /T /F *> $null
        Remove-Item $pidFile -ErrorAction SilentlyContinue
    }
}
if ($All) {
    docker compose --env-file (Join-Path $root '.env') -f (Join-Path $root 'deploy/local/compose.yaml') down
}
Write-Host 'Stopped.'
