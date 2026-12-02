#requires -Version 7.4
# The caller supplies a published host and a PostgreSQL installation on Windows.
[CmdletBinding()]
param(
    [string]$PostgresBin,
    [ValidateRange(1,65535)][int]$Port = 5080,
    [ValidateRange(1,65535)][int]$DatabasePort = 55438
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$profileDir = Join-Path $root '.local/personal'
$appDir = Join-Path $profileDir 'app'
$dll = Join-Path $appDir 'Life.dll'
if (!(Test-Path -LiteralPath $dll)) { throw 'Build the web client and publish src/Host to .local/personal/app first.' }
if (!$PostgresBin) {
    $portable = Join-Path $profileDir 'postgres/bin'
    $PostgresBin = if (Test-Path -LiteralPath "$portable/pg_ctl.exe") { $portable } else { Split-Path (Get-Command pg_ctl.exe).Source }
}
$bin = (Resolve-Path -LiteralPath $PostgresBin).Path
$cluster = Join-Path $profileDir 'cluster'
$keys = Join-Path $profileDir 'keys'
$secretDir = Join-Path $profileDir 'secrets'
$null = New-Item -ItemType Directory -Force -Path $secretDir,$keys
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
& icacls.exe $profileDir /inheritance:r /grant:r "*${sid}:(OI)(CI)F" '*S-1-5-18:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE) { throw 'Could not restrict the private data directory.' }
function Ensure-Secret([string]$Path) {
    if (!(Test-Path -LiteralPath $Path)) {
        $bytes = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        $file = [IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
        try { $file.Write([Text.Encoding]::ASCII.GetBytes([Convert]::ToHexString($bytes))) } finally { $file.Dispose() }
    }
}
$dbPassword = Join-Path $secretDir 'database-password'
$ownerPassword = Join-Path $secretDir 'owner-password'
Ensure-Secret $dbPassword
Ensure-Secret $ownerPassword
if (!(Test-Path -LiteralPath (Join-Path $cluster 'PG_VERSION'))) {
    & "$bin/initdb.exe" -D $cluster -U life --auth=scram-sha-256 --encoding=UTF8 --locale=C "--pwfile=$dbPassword"
    if ($LASTEXITCODE) { throw 'Database initialization failed.' }
}
& "$bin/pg_ctl.exe" status -D $cluster *> $null
if ($LASTEXITCODE -eq 3) {
    $null = Start-Process "$bin/postgres.exe" -ArgumentList "-D `"$cluster`" -h 127.0.0.1 -p $DatabasePort" -WindowStyle Hidden -RedirectStandardOutput "$profileDir/postgres.out.log" -RedirectStandardError "$profileDir/postgres.err.log" -PassThru
    for ($i=0; $i -lt 50; $i++) {
        & "$bin/pg_ctl.exe" status -D $cluster *> $null
        if ($LASTEXITCODE -eq 0 -and ([string](Get-Content -LiteralPath (Join-Path $cluster 'postmaster.pid') -ErrorAction SilentlyContinue | Select-Object -Last 1)).Trim() -eq 'ready') { break }
        Start-Sleep -Milliseconds 200
    }
}
if ($LASTEXITCODE) { throw 'Could not start the personal PostgreSQL cluster.' }
$serverInfo = Get-Content -LiteralPath (Join-Path $cluster 'postmaster.pid')
if ($serverInfo.Count -lt 8 -or [int]$serverInfo[3] -ne $DatabasePort -or $serverInfo[7].Trim() -ne 'ready') { throw 'The personal database is not ready on the selected port.' }
$base = "http://127.0.0.1:$Port"
$pidFile = Join-Path $profileDir 'host.pid'
if (Test-Path -LiteralPath $pidFile) {
    $previous = Get-Process -Id ([int][IO.File]::ReadAllText($pidFile)) -ErrorAction SilentlyContinue
    if ($previous -and $previous.ProcessName -eq 'dotnet' -and (Invoke-WebRequest "$base/health/ready" -TimeoutSec 5).StatusCode -eq 200) {
        Write-Output "Personal journal ready at $base/#connect-garmin"
        return
    }
}
if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $Port) { throw 'The selected application port is already in use.' }
$settings = @{
    ConnectionStrings__Database = "Host=127.0.0.1;Port=$DatabasePort;Database=postgres;Username=life;Password=$([IO.File]::ReadAllText($dbPassword).Trim())"
    OWNER_PASSWORD = [IO.File]::ReadAllText($ownerPassword).Trim()
    ASPNETCORE_URLS = $base
    LOCAL_HTTP = 'true'
    KEY_DIRECTORY = $keys
    LIFE_ZONE = 'Europe/Amsterdam'
    Logging__LogLevel__Microsoft = 'Warning'
}
$hostProcess = Start-Process (Get-Command dotnet.exe).Source -ArgumentList "`"$dll`"" -WorkingDirectory $appDir -Environment $settings -WindowStyle Hidden -RedirectStandardOutput "$profileDir/app.out.log" -RedirectStandardError "$profileDir/app.err.log" -PassThru
[IO.File]::WriteAllText($pidFile,[string]$hostProcess.Id)
for ($i=0; $i -lt 30; $i++) {
    if($hostProcess.HasExited) { throw "The host exited. Check $profileDir/app.err.log." }
    try {
        $null=Invoke-WebRequest "$base/health/ready" -TimeoutSec 2
        Write-Output "Personal journal ready at $base/#connect-garmin"
        Write-Output "Owner password file: $ownerPassword"
        return
    } catch { Start-Sleep -Milliseconds 400 }
}
throw 'The journal has not reported ready.'
