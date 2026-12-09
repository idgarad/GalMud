<#
.SYNOPSIS
  Runs the GalMud server for development and testing, with its database.

.DESCRIPTION
  Default: make sure Docker is running, create or start the environment's database container, stop any
  orphaned GalMud server of the same environment, then run the server in this terminal (Ctrl+C stops it).

  Each environment is isolated, so a Test server can run beside a Development one:

    Environment   Server                      Database container   Database port
    Development   ws://127.0.0.1:5200/ws      galmud-dev           127.0.0.1:55432
    Test          ws://127.0.0.1:5201/ws      galmud-test          127.0.0.1:55433

  Production is deliberately not offered: a production server needs a deployment design (TLS, hosting,
  secrets management) that does not exist yet.

  A database keeps its data in a Docker volume named after its container plus "-data". Its password is
  generated when the container is created and read back from the container each time; it is never
  written to the repo or to disk by this script.

.EXAMPLE
  .\launchserver.ps1                               # Development server in this terminal
  .\launchserver.ps1 -Environment Test -Background # Test server, hidden; log in Reports\logs\server-test.log
  .\launchserver.ps1 -Status                       # every environment
  .\launchserver.ps1 -Stop                         # stop the Development server (database keeps running)
  .\launchserver.ps1 -Stop -Database               # ...and its database container
  .\launchserver.ps1 -Environment Test -ResetDatabase  # delete the Test database and its data (asks first)
#>
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High', DefaultParameterSetName = 'Run')]
param(
    [ValidateSet('Development', 'Test')][string]$Environment = 'Development',
    [Parameter(ParameterSetName = 'Run')][switch]$Background,
    [Parameter(ParameterSetName = 'Status')][switch]$Status,
    [Parameter(ParameterSetName = 'Stop')][switch]$Stop,
    [Parameter(ParameterSetName = 'Stop')][switch]$Database,
    [Parameter(ParameterSetName = 'Reset')][switch]$ResetDatabase
)

$ErrorActionPreference = 'Stop'
$Repo = $PSScriptRoot
$ServerProject = Join-Path $Repo 'Server\GalMud.Server'
$DbImage = 'postgres:16-alpine'
$LogDir = Join-Path $Repo 'Reports\logs'

$Environments = [ordered]@{
    Development = @{ Short = 'dev';  ServerPort = 5200; DbContainer = 'galmud-dev';  DbPort = 55432 }
    Test        = @{ Short = 'test'; ServerPort = 5201; DbContainer = 'galmud-test'; DbPort = 55433 }
}

function Write-Step([string]$Text) { Write-Host "== $Text" -ForegroundColor Cyan }

function Invoke-Native {
    # Runs a native command and returns its output and exit code. Windows PowerShell 5.1 turns any stderr
    # output into a terminating error under $ErrorActionPreference = 'Stop', so relax it for the call.
    param([string]$Command, [string[]]$Arguments)
    $saved = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $Command @Arguments 2>&1 | ForEach-Object { "$_" }
        [pscustomobject]@{ Output = $output; ExitCode = $LASTEXITCODE }
    }
    finally {
        $ErrorActionPreference = $saved
    }
}

function Invoke-Docker {
    # Runs docker and returns its output; throws with docker's message on failure.
    $r = Invoke-Native docker $args
    if ($r.ExitCode -ne 0) { throw "docker $($args -join ' ') failed: $($r.Output -join ' ')" }
    $r.Output
}

function Test-Docker { (Invoke-Native docker @('info', '--format', '{{.ServerVersion}}')).ExitCode -eq 0 }

function Start-DockerIfNeeded {
    if (Test-Docker) { return }
    $desktop = Join-Path $env:ProgramFiles 'Docker\Docker\Docker Desktop.exe'
    if (-not (Test-Path $desktop)) { throw 'Docker is not running and Docker Desktop was not found. Start Docker, then rerun.' }
    Write-Step 'Starting Docker Desktop (up to 2 minutes)'
    Start-Process $desktop | Out-Null
    for ($i = 0; $i -lt 120; $i++) {
        Start-Sleep 1
        if (Test-Docker) { return }
    }
    throw 'Docker did not become ready within 2 minutes.'
}

function Get-DbState($cfg) {
    $r = Invoke-Native docker @('inspect', $cfg.DbContainer, '--format', '{{.State.Status}}')
    if ($r.ExitCode -ne 0) { return 'missing' }
    return "$($r.Output)".Trim()
}

function Get-DbPassword($cfg) {
    $envLines = Invoke-Docker inspect $cfg.DbContainer --format '{{range .Config.Env}}{{println .}}{{end}}'
    $line = $envLines | Where-Object { $_ -like 'POSTGRES_PASSWORD=*' } | Select-Object -First 1
    if (-not $line) { throw "Container $($cfg.DbContainer) has no POSTGRES_PASSWORD; reset it with -ResetDatabase." }
    return $line.Substring('POSTGRES_PASSWORD='.Length)
}

function Start-Database($cfg) {
    Start-DockerIfNeeded
    $state = Get-DbState $cfg
    $volume = "$($cfg.DbContainer)-data"
    if ($state -eq 'missing') {
        Write-Step "Creating database container $($cfg.DbContainer) (127.0.0.1:$($cfg.DbPort), volume $volume)"
        $password = [guid]::NewGuid().ToString('N')
        Invoke-Docker run -d --name $cfg.DbContainer --restart unless-stopped -v "${volume}:/var/lib/postgresql/data" `
            -e "POSTGRES_PASSWORD=$password" -e POSTGRES_DB=galmud -p "127.0.0.1:$($cfg.DbPort):5432" $DbImage | Out-Null
    }
    elseif ($state -ne 'running') {
        Write-Step "Starting database container $($cfg.DbContainer)"
        Invoke-Docker start $cfg.DbContainer | Out-Null
    }
    for ($i = 0; $i -lt 60; $i++) {
        if ((Invoke-Native docker @('exec', $cfg.DbContainer, 'pg_isready', '-U', 'postgres', '-d', 'galmud')).ExitCode -eq 0) { return }
        Start-Sleep 1
    }
    throw "Database container $($cfg.DbContainer) did not become ready within 60 seconds. See: docker logs $($cfg.DbContainer)"
}

function Get-ServerProcesses($cfg) {
    # Processes started from this repo for this environment: the server executable and the `dotnet run`
    # that launched it (both carry the environment's --urls), plus whatever repo server holds its port.
    $binDir = Join-Path $ServerProject 'bin'
    $urlArg = "*127.0.0.1:$($cfg.ServerPort)*"
    $listenerPids = @(Get-NetTCPConnection -LocalPort $cfg.ServerPort -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess)
    Get-CimInstance Win32_Process | Where-Object {
        $isServerExe = $_.Name -eq 'GalMud.Server.exe' -and $_.ExecutablePath -and
            $_.ExecutablePath.StartsWith($binDir, [StringComparison]::OrdinalIgnoreCase)
        $isDotnetRun = $_.Name -eq 'dotnet.exe' -and $_.CommandLine -and $_.CommandLine -like '* run *' -and
            $_.CommandLine -like "*$ServerProject*"
        ($isServerExe -or $isDotnetRun) -and ($_.CommandLine -like $urlArg -or $listenerPids -contains $_.ProcessId)
    }
}

function Stop-Servers($cfg) {
    $procs = @(Get-ServerProcesses $cfg)
    foreach ($p in $procs) {
        Write-Step "Stopping $($p.Name) (pid $($p.ProcessId))"
        Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
    }
    if ($procs.Count -gt 0) { Start-Sleep 1 }
    $listener = Get-NetTCPConnection -LocalPort $cfg.ServerPort -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($listener) {
        $owner = Get-Process -Id $listener.OwningProcess -ErrorAction SilentlyContinue
        throw "Port $($cfg.ServerPort) is still in use by $($owner.ProcessName) (pid $($listener.OwningProcess)), which this script did not start. Stop it yourself."
    }
}

function Show-Status {
    $docker = Test-Docker
    Write-Host ("Docker: " + $(if ($docker) { 'running' } else { 'not running' }))
    foreach ($name in $Environments.Keys) {
        $cfg = $Environments[$name]
        $db = if ($docker) { "$($cfg.DbContainer) $(Get-DbState $cfg)" } else { 'unknown' }
        $servers = @(Get-ServerProcesses $cfg | Where-Object { $_.Name -eq 'GalMud.Server.exe' })
        $listening = [bool](Get-NetTCPConnection -LocalPort $cfg.ServerPort -State Listen -ErrorAction SilentlyContinue)
        $server = if ($listening) { "listening on ws://127.0.0.1:$($cfg.ServerPort)/ws" } else { 'not running' }
        if ($servers.Count -gt 0) { $server += " (pid $(($servers | ForEach-Object { $_.ProcessId }) -join ', '))" }
        Write-Host ("{0,-12} server {1}; database {2}" -f $name, $server, $db)
    }
}

$cfg = $Environments[$Environment]

switch ($PSCmdlet.ParameterSetName) {
    'Status' { Show-Status; return }

    'Stop' {
        Stop-Servers $cfg
        if ($Database -and (Test-Docker) -and (Get-DbState $cfg) -eq 'running') {
            Write-Step "Stopping database container $($cfg.DbContainer) (data is kept)"
            Invoke-Docker stop $cfg.DbContainer | Out-Null
        }
        Show-Status
        return
    }

    'Reset' {
        Start-DockerIfNeeded
        $volume = "$($cfg.DbContainer)-data"
        if ($PSCmdlet.ShouldProcess("$($cfg.DbContainer) and volume $volume ($Environment)", 'Delete the database and all its data')) {
            Stop-Servers $cfg
            if ((Get-DbState $cfg) -ne 'missing') { Invoke-Docker rm -f $cfg.DbContainer | Out-Null }
            Invoke-Native docker @('volume', 'rm', $volume) | Out-Null
            Write-Step "Deleted $($cfg.DbContainer) and $volume. The next run creates a fresh $Environment database."
        }
        return
    }
}

# Run
Start-Database $cfg
Stop-Servers $cfg

$url = "http://127.0.0.1:$($cfg.ServerPort)"
$runArgs = @('run', '--no-launch-profile', '--project', $ServerProject, '--', '--urls', $url)

# Settings go only to the server process, through its environment; they are removed again afterwards.
$savedAspNetEnvironment = $env:ASPNETCORE_ENVIRONMENT
$env:ConnectionStrings__GalMud = "Host=127.0.0.1;Port=$($cfg.DbPort);Username=postgres;Password=$(Get-DbPassword $cfg);Database=galmud"
$env:ASPNETCORE_ENVIRONMENT = $Environment
# C# Dev Kit (VS Code) injects its own MSBuild targets into terminals; some SDKs cannot load them and they
# are not needed here. They are put back afterwards, so this terminal is left as it was.
$devKitVars = @{}
foreach ($name in 'CustomAfterMicrosoftCommonTargets', 'CustomAfterMicrosoftCommonCrossTargetingTargets', 'EnableProjectDataOnBuild') {
    $value = [Environment]::GetEnvironmentVariable($name)
    if ($null -ne $value) { $devKitVars[$name] = $value; Remove-Item "Env:$name" }
}

try {
    if ($Background) {
        New-Item -ItemType Directory -Force $LogDir | Out-Null
        $out = Join-Path $LogDir "server-$($cfg.Short).log"
        $err = Join-Path $LogDir "server-$($cfg.Short).err.log"
        Write-Step "Starting $Environment server in the background (log: $out)"
        $quoted = $runArgs | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
        $proc = Start-Process dotnet -ArgumentList $quoted -WindowStyle Hidden -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
        for ($i = 0; $i -lt 180; $i++) {
            if (Get-NetTCPConnection -LocalPort $cfg.ServerPort -State Listen -ErrorAction SilentlyContinue) {
                Write-Step "$Environment server listening on ws://127.0.0.1:$($cfg.ServerPort)/ws (dotnet pid $($proc.Id)). Stop it with: .\launchserver.ps1 -Environment $Environment -Stop"
                return
            }
            if ($proc.HasExited) { break }
            Start-Sleep 1
        }
        Get-Content $out, $err -Tail 20 -ErrorAction SilentlyContinue
        throw 'The server did not start listening. Its log is shown above.'
    }
    else {
        Write-Step "Starting $Environment server on ws://127.0.0.1:$($cfg.ServerPort)/ws (Ctrl+C stops it)"
        & dotnet @runArgs
    }
}
finally {
    Remove-Item Env:ConnectionStrings__GalMud -ErrorAction SilentlyContinue
    [Environment]::SetEnvironmentVariable('ASPNETCORE_ENVIRONMENT', $savedAspNetEnvironment)
    foreach ($name in $devKitVars.Keys) { [Environment]::SetEnvironmentVariable($name, $devKitVars[$name]) }
}
