<#
.SYNOPSIS
  Makes an already signed-in user a platform operator (local development only).
.EXAMPLE
  .\scripts\grant-operator.ps1 synthetic.admin@example.invalid
#>
param([Parameter(Mandatory)][string]$Email)
$root = Split-Path -Parent $PSScriptRoot
$cfg = @{}
Get-Content (Join-Path $root '.env') | Where-Object { $_ -match '^[A-Z_]+=' } | ForEach-Object { $k, $v = $_ -split '=', 2; $cfg[$k] = $v }

$env:Database__ConnectionString = "Host=localhost;Port=5433;Database=healthos;Username=hos_app;Password=$($cfg['HOS_APP_PASSWORD'])"
try {
    dotnet (Join-Path $root '.run/core-api/HealthOS.CoreApi.dll') platform grant-operator $Email
    if ($LASTEXITCODE -eq 0) { Write-Host 'Done. Sign out and sign in again.' }
    elseif ($LASTEXITCODE -eq 1) { Write-Host 'No user with that email has signed in yet. Sign in once, then retry.' }
    else { Write-Host "The command failed (exit code $LASTEXITCODE); see the error above." }
} finally {
    Remove-Item Env:Database__ConnectionString -ErrorAction SilentlyContinue
}
