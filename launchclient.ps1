<#
.SYNOPSIS
  Runs the GalMud reference client (desktop or command-line) for development and testing.

.DESCRIPTION
  Default: build and open a desktop client for the Development server. Several clients may run at once
  (one player can have several consoles). Start the server first with .\launchserver.ps1, using the same
  -Environment. -Url overrides the environment's address.

  Development and Test servers have built-in test users TestUser1 to TestUser10 (Server/README.md).
  -As TestUserN logs the client on as one of them; -Run adds commands to send once connected.
  -View opens the desktop client on one view (command, navigation, cartography, tactical, engineering, operations, options).
  -Wait keeps galmud-cli connected that many seconds after its commands, so live feeds fill the windows.

.EXAMPLE
  .\launchclient.ps1                                   # open a desktop client (Development server)
  .\launchclient.ps1 -Environment Test                 # ...connected to the Test server
  .\launchclient.ps1 -Layout .\my-layout.lua           # with another layout
  .\launchclient.ps1 -As TestUser1 -Run SCAN           # desktop client logged on as TestUser1, then scanning
  .\launchclient.ps1 -As TestUser1 -View navigation    # a desktop client showing the Navigation view
  .\launchclient.ps1 -As TestUser1 -Cli WHERE, SCAN    # run commands through galmud-cli and print the results
  .\launchclient.ps1 -As TestUser1 -Wait 3 -Cli COURSE # ...and keep listening to feeds for 3 s first
  .\launchclient.ps1 -As TestUser1 -Cli LIST, --pick, 'channel1:2:Warp to > 0 m'  # pick from a right-click menu
  .\launchclient.ps1 -Cli 'LOGON <name> <password>', WHERE
  .\launchclient.ps1 -Status                           # list running desktop clients
  .\launchclient.ps1 -Stop                             # close every desktop client started from this repo
#>
[CmdletBinding(DefaultParameterSetName = 'Desktop')]
param(
    [Parameter(ParameterSetName = 'Cli', Mandatory)][string[]]$Cli,
    [Parameter(ParameterSetName = 'Status')][switch]$Status,
    [Parameter(ParameterSetName = 'Stop')][switch]$Stop,
    [ValidateSet('Development', 'Test')][string]$Environment = 'Development',
    [Parameter(ParameterSetName = 'Desktop')][Parameter(ParameterSetName = 'Cli')][string]$Url,
    [Parameter(ParameterSetName = 'Desktop')][Parameter(ParameterSetName = 'Cli')][string]$Layout,
    [Parameter(ParameterSetName = 'Desktop')][Parameter(ParameterSetName = 'Cli')]
    [ValidatePattern('^TestUser([1-9]|10)$')][string]$As,
    [Parameter(ParameterSetName = 'Desktop')][string[]]$Run = @(),
    [Parameter(ParameterSetName = 'Desktop')]
    [ValidateSet('command', 'navigation', 'cartography', 'tactical', 'engineering', 'operations', 'options')][string]$View,
    [Parameter(ParameterSetName = 'Cli')][ValidateRange(0, 3600)][double]$Wait = 0
)

$ErrorActionPreference = 'Stop'
$Repo = $PSScriptRoot
$AppProject = Join-Path $Repo 'Client\GalMud.Client'
$CliProject = Join-Path $Repo 'Client\GalMud.Client.Cli'

# Server ports per environment; keep in step with launchserver.ps1.
$ServerPorts = @{ Development = 5200; Test = 5201 }
if (-not $Url) { $Url = "ws://127.0.0.1:$($ServerPorts[$Environment])/ws" }

function Write-Step([string]$Text) { Write-Host "== $Text" -ForegroundColor Cyan }

function Get-ClientProcesses {
    # Only desktop clients built from this repo.
    $binDir = Join-Path $AppProject 'bin'
    Get-CimInstance Win32_Process -Filter "Name='GalMud.exe'" |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($binDir, [StringComparison]::OrdinalIgnoreCase) }
}

function Invoke-Build([string]$Project) {
    # C# Dev Kit (VS Code) injects MSBuild targets into terminals that some SDKs cannot load; clear them for this build only.
    $saved = @{}
    foreach ($name in 'CustomAfterMicrosoftCommonTargets', 'CustomAfterMicrosoftCommonCrossTargetingTargets', 'EnableProjectDataOnBuild') {
        $value = [Environment]::GetEnvironmentVariable($name)
        if ($null -ne $value) { $saved[$name] = $value; Remove-Item "Env:$name" }
    }
    try {
        # Windows PowerShell 5.1 treats stderr from a native command as an error under 'Stop'; relax it for the build.
        $ErrorActionPreference = 'Continue'
        $output = & dotnet build $Project -v quiet -nologo 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        if ($code -ne 0) { $output | Write-Host; throw "Build failed: $Project" }
    }
    finally {
        foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    }
}

function Find-Output([string]$Project, [string]$FileName) {
    # The newest build output, whatever target framework the SDK used.
    $file = Get-ChildItem (Join-Path $Project 'bin\Debug') -Recurse -Filter $FileName -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $file) { throw "Could not find $FileName under $Project\bin\Debug after building." }
    $file.FullName
}

function Test-ServerListening {
    $uri = [uri]$Url
    if ($uri.Host -notin '127.0.0.1', 'localhost') { return $true }
    return [bool](Get-NetTCPConnection -LocalPort $uri.Port -State Listen -ErrorAction SilentlyContinue)
}

function Get-TestUserPassword {
    # The shared test-user password, from the server's settings for this environment.
    $settings = Join-Path $Repo "Server\GalMud.Server\appsettings.$Environment.json"
    $password = (Get-Content $settings -Raw | ConvertFrom-Json).GalMud.TestUsers.Password
    if (-not $password) { throw "No GalMud.TestUsers.Password in $settings." }
    $password
}

# Commands to send once connected: the test-user logon first, then -Run (desktop) or -Cli.
$startup = @()
if ($As) { $startup += "LOGON $As $(Get-TestUserPassword)" }

$extraArgs = @('--url', $Url)
if ($Layout) { $extraArgs += @('--layout', (Resolve-Path $Layout).Path) }

switch ($PSCmdlet.ParameterSetName) {
    'Status' {
        $procs = @(Get-ClientProcesses)
        if ($procs.Count -eq 0) { Write-Host 'Desktop clients: none running' }
        foreach ($p in $procs) { Write-Host "Desktop client: pid $($p.ProcessId)" }
        return
    }

    'Stop' {
        $procs = @(Get-ClientProcesses)
        if ($procs.Count -eq 0) { Write-Host 'Desktop clients: none running' }
        foreach ($p in $procs) {
            Write-Step "Closing desktop client (pid $($p.ProcessId))"
            $proc = Get-Process -Id $p.ProcessId -ErrorAction SilentlyContinue
            if ($proc -and $proc.CloseMainWindow() -and $proc.WaitForExit(5000)) { continue }
            Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue
        }
        return
    }

    'Cli' {
        if (-not (Test-ServerListening)) { Write-Warning "Nothing is listening at $Url. Start the server with .\launchserver.ps1." }
        Invoke-Build $CliProject
        $exe = Find-Output $CliProject 'galmud-cli.exe'
        # Windows PowerShell 5.1 treats a native command's stderr as an error under 'Stop'.
        $ErrorActionPreference = 'Continue'
        $waitArgs = @()
        if ($Wait -gt 0) { $waitArgs = @('--wait', $Wait.ToString([Globalization.CultureInfo]::InvariantCulture)) }
        & $exe @extraArgs @waitArgs @($startup + $Cli)
        exit $LASTEXITCODE
    }

    'Desktop' {
        if (-not (Test-ServerListening)) { Write-Warning "Nothing is listening at $Url. The client will open but not connect. Start the server with .\launchserver.ps1." }
        Write-Step 'Building the desktop client'
        Invoke-Build $AppProject
        $exe = Find-Output $AppProject 'GalMud.exe'
        foreach ($command in $startup + $Run) { $extraArgs += @('--run', $command) }
        if ($View) { $extraArgs += @('--view', $View) }
        # Start-Process joins arguments with spaces, so quote each one (paths and commands contain spaces).
        $quoted = $extraArgs | ForEach-Object { '"' + ($_ -replace '"', '\"') + '"' }
        $proc = Start-Process $exe -ArgumentList $quoted -PassThru
        Write-Step "Desktop client started (pid $($proc.Id)). Close it with its window, or: .\launchclient.ps1 -Stop"
    }
}
