<#
.SYNOPSIS
  Starts everything for manual testing on Windows: container stack + migrations (dev-up.ps1), core-api
  and admin-web. Synthetic data only. Logs in .run\. Stop with scripts\dev-stop.ps1.
  Needs: Docker Desktop running (WSL2) and Windows Smart App Control turned off (it blocks locally built .NET code).
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

& (Join-Path $PSScriptRoot 'dev-stop.ps1') | Out-Null
& (Join-Path $PSScriptRoot 'dev-up.ps1')

$cfg = @{}
Get-Content (Join-Path $root '.env') | Where-Object { $_ -match '^[A-Z_]+=' } | ForEach-Object { $k, $v = $_ -split '=', 2; $cfg[$k] = $v }

$run = Join-Path $root '.run'
$apiEnv = @{
    ASPNETCORE_ENVIRONMENT = 'Development'
    ASPNETCORE_URLS = 'http://localhost:5080'
    Database__ConnectionString = "Host=localhost;Port=5433;Database=healthos;Username=hos_app;Password=$($cfg['HOS_APP_PASSWORD'])"
    Authentication__Oidc__ClientSecret = $cfg['HOS_BFF_CLIENT_SECRET']
    Authentication__Oidc__PublicOrigin = 'http://localhost:5173'
    # Testing: username + password is enough for every action (set HOS_DEV_REQUIRE_MFA=true in .env to test with one-time codes).
    Subscriptions__SimulatedPayments = 'true'
    Authentication__SecondFactorRequired = $(if ($cfg['HOS_DEV_REQUIRE_MFA']) { $cfg['HOS_DEV_REQUIRE_MFA'] } else { 'false' })
    Ai__ServiceUrl = 'http://localhost:5090'
    Ai__ContextSigningKey = $cfg['HEALTHOS_AI_CONTEXT_SIGNING_KEY']
}
foreach ($k in $apiEnv.Keys) { Set-Item "Env:$k" $apiEnv[$k] }
$api = Start-Process -FilePath 'dotnet' -ArgumentList (Join-Path $run 'core-api\HealthOS.CoreApi.dll') -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $run 'core-api.log') -RedirectStandardError (Join-Path $run 'core-api.err.log')
foreach ($k in $apiEnv.Keys) { Remove-Item "Env:$k" -ErrorAction SilentlyContinue }
Set-Content (Join-Path $run 'core-api.pid') $api.Id

# AI service (fake provider: deterministic, sends nothing anywhere). Optional: without uv the assistant shows source passages only.
if (Get-Command uv -ErrorAction SilentlyContinue) {
    $env:HEALTHOS_AI_CONTEXT_SIGNING_KEY = $cfg['HEALTHOS_AI_CONTEXT_SIGNING_KEY']
    $aiSvc = Start-Process -FilePath 'uv' -ArgumentList 'run', '--directory', (Join-Path $root 'services\ai-service'), '--no-sync', 'python', '-m', 'uvicorn', 'healthos_ai.main:app', '--port', '5090' `
        -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $run 'ai-service.log') -RedirectStandardError (Join-Path $run 'ai-service.err.log')
    Remove-Item Env:HEALTHOS_AI_CONTEXT_SIGNING_KEY -ErrorAction SilentlyContinue
    Set-Content (Join-Path $run 'ai-service.pid') $aiSvc.Id
} else {
    Write-Host 'uv not found: the AI service is not started (the assistant will show source passages only).'
}

$web = Start-Process -FilePath 'cmd.exe' -ArgumentList '/c', 'pnpm --filter @healthos/admin-web dev' -WindowStyle Hidden -PassThru `
    -RedirectStandardOutput (Join-Path $run 'admin-web.log') -RedirectStandardError (Join-Path $run 'admin-web.err.log')
Set-Content (Join-Path $run 'admin-web.pid') $web.Id

function Wait-Url([string]$url) {
    for ($i = 0; $i -lt 60; $i++) {
        try { Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 3 | Out-Null; return $true } catch { Start-Sleep -Seconds 2 }
    }
    return $false
}
if (-not (Wait-Url 'http://localhost:5080/health/ready')) {
    Get-Content (Join-Path $run 'core-api.err.log') -Tail 5 -ErrorAction SilentlyContinue
    throw 'core-api did not become ready (see .run\core-api.log). If it says "Application Control policy has blocked this file", Smart App Control is still on.'
}
if (-not (Wait-Url 'http://localhost:5173/')) { throw 'admin-web did not start (see .run\admin-web.log).' }

# Authenticator apps want the TOTP key in base32; Keycloak uses the raw text secret.
function ConvertTo-Base32([byte[]]$bytes) {
    $alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'; $bits = ''; $out = ''
    foreach ($b in $bytes) { $bits += [Convert]::ToString($b, 2).PadLeft(8, '0') }
    for ($i = 0; $i -lt $bits.Length; $i += 5) { $out += $alphabet[[Convert]::ToInt32($bits.Substring($i, [Math]::Min(5, $bits.Length - $i)).PadRight(5, '0'), 2)] }
    return $out
}
$totpKey = ConvertTo-Base32 ([Text.Encoding]::UTF8.GetBytes($cfg['HOS_DEV_TOTP_SECRET']))

Write-Host ''
Write-Host 'HealthOS is running (synthetic data only).' -ForegroundColor Green
Write-Host ''
Write-Host '  Open:      http://localhost:5173'
Write-Host '  Sign in:   synthetic.admin  (password + one-time code: MFA)'
Write-Host '             synthetic.user   (password only)'
Write-Host "  Password:  $($cfg['HOS_DEV_USER_PASSWORD'])"
Write-Host "  One-time codes for synthetic.admin: add this setup key in an authenticator app (time-based):  $totpKey"
Write-Host ''
Write-Host '  Become platform operator (after signing in once as synthetic.admin):'
Write-Host '             .\scripts\grant-operator.ps1 synthetic.admin@example.invalid   then sign out and in again'
Write-Host '  Stop:      .\scripts\dev-stop.ps1   (add -All to stop the database and Keycloak too)'
