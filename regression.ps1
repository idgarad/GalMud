<#
.SYNOPSIS
  Runs the regression suite and writes a report (INC-020).

.DESCRIPTION
  Runs the server and client test suites (dotnet test, TRX results) and, with -Live, every live check in
  tests\live\ against a Test server on this machine. Then it writes a Markdown report: the commit tested,
  each suite's totals, every failure with its message, command coverage from the tests' [Covers] marks
  (INC-018), and each live check's result.

  Everything goes to Reports\regression\<timestamp>\: report.md, the TRX files, the dotnet output and the
  live-check logs. Reports\ is not tracked by git.

  The suites need Docker (the server tests start their own PostgreSQL container). The default build is
  Release, because a server started from this checkout locks the Debug output.

  -Live uses the Test environment only. If a Test server is already running it is used and left running.
  Otherwise one is started, and afterwards it is stopped, along with its database container if this script
  started that too. The live checks use the public test password, and they move TestUser1's ship.

.EXAMPLE
  .\regression.ps1                          # both suites, about 2 minutes
  .\regression.ps1 -Live                    # ...and the live checks on a Test server, about 12 minutes more
  .\regression.ps1 -Filter "FullyQualifiedName~Inc018"   # only some tests (dotnet test --filter)

.OUTPUTS
  The report's path. Exit code 0 if everything run passed, 1 otherwise.
#>
[CmdletBinding()]
param(
    [switch]$Live,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$Filter
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$stamp = Get-Date -Format 'yyyyMMddTHHmmss'
$dir = Join-Path $root "Reports\regression\$stamp"
New-Item -ItemType Directory -Force $dir | Out-Null
$started = Get-Date

function Say([string]$t) { Write-Host "== $t" }

function Invoke-Launcher([string]$Log, [hashtable]$Options) {
    # launchserver.ps1 runs in this process: a child PowerShell whose output is piped would never finish,
    # because the background server it starts inherits the pipe. The launcher throws on failure.
    try { & (Join-Path $root 'launchserver.ps1') @Options *>&1 | ForEach-Object { "$_" } | Set-Content -Encoding utf8 $Log; return $true }
    catch { Add-Content -Encoding utf8 $Log "FAILED: $($_.Exception.Message)"; return $false }
}

function Invoke-Logged([string]$Log, [string]$Exe, [string[]]$Arguments) {
    # Native output, stderr included, goes to a file; returns the tool's exit code. In PowerShell 5.1 stderr
    # lines arrive as error records, so they must not stop the script.
    $ErrorActionPreference = 'Continue'
    & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } | Set-Content -Encoding utf8 $Log
    return $LASTEXITCODE
}

# ---------------------------------------------------------------- what is being tested

$commit = (& git -C $root rev-parse --short HEAD 2>$null)
$branch = (& git -C $root rev-parse --abbrev-ref HEAD 2>$null)
$dirty = @(& git -C $root status --porcelain 2>$null).Count
$dotnet = (& dotnet --version 2>$null)

$dockerUp = $false
try { & docker info --format '{{.ServerVersion}}' *> $null; $dockerUp = ($LASTEXITCODE -eq 0) } catch { $dockerUp = $false }

# ---------------------------------------------------------------- suites

$suites = @(
    [pscustomobject]@{ Name = 'Server'; Project = 'Server\GalMud.Server.Tests'; NeedsDocker = $true },
    [pscustomobject]@{ Name = 'Client'; Project = 'Client\GalMud.Client.Tests'; NeedsDocker = $false }
)
$suiteResults = @()
$failures = @()
$outcomeByTest = @{}

foreach ($s in $suites) {
    $r = [ordered]@{ Name = $s.Name; Result = 'NOT RUN'; Total = 0; Passed = 0; Failed = 0; Skipped = 0; Seconds = 0; Note = '' }
    if ($s.NeedsDocker -and -not $dockerUp) {
        $r.Result = 'BLOCKED'; $r.Note = 'Docker is not running'
        $suiteResults += [pscustomobject]$r; Say "$($s.Name) suite: BLOCKED (Docker is not running)"; continue
    }
    Say "$($s.Name) suite ($Configuration)..."
    $trx = "$($s.Name.ToLower()).trx"
    $log = Join-Path $dir "$($s.Name.ToLower())-dotnet.log"
    $testArgs = @('test', (Join-Path $root $s.Project), '-c', $Configuration, '-nologo',
              '--logger', "trx;LogFileName=$trx", '--results-directory', $dir)
    if ($Filter) { $testArgs += @('--filter', $Filter) }
    $t0 = Get-Date
    $exit = Invoke-Logged $log 'dotnet' $testArgs
    $r.Seconds = [int]((Get-Date) - $t0).TotalSeconds

    $trxPath = Join-Path $dir $trx
    if (-not (Test-Path $trxPath)) {
        $r.Result = if ($exit -eq 0) { 'NOT RUN' } else { 'FAIL' }
        $r.Note = if ($exit -eq 0) { 'no tests matched' } else { "dotnet test exited $exit without results (build failure?); see $(Split-Path $log -Leaf)" }
        $suiteResults += [pscustomobject]$r; Say "$($s.Name) suite: $($r.Result) ($($r.Note))"; continue
    }
    [xml]$x = Get-Content $trxPath -Raw
    $c = $x.TestRun.ResultSummary.Counters
    $r.Total = [int]$c.total; $r.Passed = [int]$c.passed; $r.Failed = [int]$c.failed
    $r.Skipped = [int]$c.total - [int]$c.executed
    foreach ($u in @($x.TestRun.Results.UnitTestResult | Where-Object { $_ -and $_.testName })) {
        $outcomeByTest[$u.testName] = $u.outcome
        if ($u.outcome -eq 'Failed') {
            $msg = "$($u.Output.ErrorInfo.Message)".Trim()
            $failures += [pscustomobject]@{ Suite = $s.Name; Test = $u.testName; Message = $msg }
        }
    }
    $r.Result = if ($exit -eq 0 -and $r.Failed -eq 0) { 'PASS' } else { 'FAIL' }
    if ($r.Total -eq 0) { $r.Result = 'NOT RUN'; $r.Note = 'no tests matched' }
    $suiteResults += [pscustomobject]$r
    Say "$($s.Name) suite: $($r.Result), $($r.Passed) of $($r.Total) passed"
}

# ---------------------------------------------------------------- command coverage from [Covers] marks

$coverage = @{}
foreach ($file in Get-ChildItem (Join-Path $root 'Server\GalMud.Server.Tests') -Filter *.cs) {
    $ns = 'GalMud.Server.Tests'; $cls = $null; $pending = @()
    foreach ($line in Get-Content $file.FullName) {
        if ($line -match '^\s*namespace\s+([\w.]+)') { $ns = $Matches[1] }
        if ($line -match '\bclass\s+(\w+)') { $cls = $Matches[1] }
        if ($line -match '\[Covers\("([^"]+)"(.*)\)\]') {
            $codes = @([regex]::Matches($Matches[2], '"([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
            $pending += [pscustomobject]@{ Command = $Matches[1]; Codes = $codes }
            continue
        }
        if ($pending.Count -gt 0 -and $line -match '^\s*public\s+(?:async\s+)?[\w<>\[\],\s]+?\s(\w+)\s*\(') {
            $test = "$ns.$cls.$($Matches[1])"
            foreach ($p in $pending) {
                if (-not $coverage.ContainsKey($p.Command)) { $coverage[$p.Command] = @{ Tests = @(); Codes = @() } }
                $coverage[$p.Command].Tests += $test
                $coverage[$p.Command].Codes += $p.Codes
            }
            $pending = @()
        }
    }
}

# ---------------------------------------------------------------- live checks

$liveResults = @()
if ($Live) {
    $liveDir = Join-Path $dir 'live'
    New-Item -ItemType Directory -Force $liveDir | Out-Null
    $serverWasUp = $false
    try { $tcp = New-Object Net.Sockets.TcpClient; $tcp.Connect('127.0.0.1', 5201); $serverWasUp = $tcp.Connected; $tcp.Close() } catch { $serverWasUp = $false }
    $dbWasUp = $false
    if ($dockerUp) { $dbWasUp = ((& docker inspect -f '{{.State.Running}}' galmud-test 2>$null) -eq 'true') }

    if (-not $dockerUp) {
        $liveResults += [pscustomobject]@{ Check = '(all)'; Result = 'BLOCKED'; Seconds = 0; Log = ''; Tail = @('Docker is not running.') }
    }
    else {
        $serverOk = $serverWasUp
        if (-not $serverWasUp) {
            Say 'Starting a Test server for the live checks...'
            $serverOk = Invoke-Launcher (Join-Path $liveDir 'launchserver-start.log') @{ Environment = 'Test'; Background = $true }
            if (-not $serverOk) { $liveResults += [pscustomobject]@{ Check = '(all)'; Result = 'BLOCKED'; Seconds = 0; Log = 'live/launchserver-start.log'; Tail = @('The Test server did not start; see its log.') } }
        }
        else { Say 'Using the Test server already running on port 5201 (it will be left running).' }

        if ($serverOk) {
            foreach ($script in Get-ChildItem (Join-Path $root 'tests\live') -Filter *.ps1 | Sort-Object Name) {
                Say "Live check $($script.Name)..."
                $name = [IO.Path]::GetFileNameWithoutExtension($script.Name)
                $out = Join-Path $liveDir "$name.log"
                $console = Join-Path $liveDir "$name-console.log"
                $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script.FullName)
                if ((Get-Command $script.FullName).Parameters.ContainsKey('Out')) { $a += @('-Out', $out) }
                $t0 = Get-Date
                $exit = Invoke-Logged $console 'powershell.exe' $a
                $tail = @(Get-Content $console -Tail 15 -ErrorAction SilentlyContinue)
                $liveResults += [pscustomobject]@{
                    Check = $script.Name; Result = $(if ($exit -eq 0) { 'PASS' } else { 'FAIL' })
                    Seconds = [int]((Get-Date) - $t0).TotalSeconds
                    Log = $(if (Test-Path $out) { "live/$name.log" } else { "live/$name-console.log" }); Tail = $tail
                }
                Say "Live check $($script.Name): $($liveResults[-1].Result)"
            }
        }

        if (-not $serverWasUp) {
            $stop = @{ Environment = 'Test'; Stop = $true }
            if (-not $dbWasUp) { $stop.Database = $true }
            Say 'Stopping the Test server this script started...'
            Invoke-Launcher (Join-Path $liveDir 'launchserver-stop.log') $stop | Out-Null
        }
    }
}

# ---------------------------------------------------------------- report

$allResults = @($suiteResults | ForEach-Object Result) + @($liveResults | ForEach-Object Result)
$overall = if ($allResults -contains 'FAIL') { 'FAIL' }
           elseif ($allResults -contains 'BLOCKED') { 'BLOCKED' }
           elseif ($allResults -contains 'PASS') { 'PASS' }
           else { 'NOT RUN' }

$md = New-Object Text.StringBuilder
function W([string]$t = '') { [void]$md.AppendLine($t) }
function Cell([string]$t) { ($t -replace '\|', '\|' -replace '\r?\n', ' ').Trim() }

W "# Regression report: $overall"
W
W "- **Run:** $($started.ToString('yyyy-MM-dd HH:mm:ss')), $([int]((Get-Date) - $started).TotalSeconds) s"
$dirtyNote = ''
if ($dirty) { $dirtyNote = ", plus $dirty uncommitted change(s), so this run is not of a commit alone" }
$filterNote = 'none (every test)'
if ($Filter) { $filterNote = '`' + $Filter + '`' }
W "- **Commit:** $commit on $branch$dirtyNote"
W "- **Build:** $Configuration, .NET SDK $dotnet"
W "- **Filter:** $filterNote"
W "- **Live checks:** $(if ($Live) { 'run on the Test server' } else { 'NOT RUN (use -Live)' })"
W
W '## Suites'
W
W '| Suite | Result | Passed | Failed | Skipped | Total | Seconds | Note |'
W '|---|---|---|---|---|---|---|---|'
foreach ($r in $suiteResults) { W "| $($r.Name) | $($r.Result) | $($r.Passed) | $($r.Failed) | $($r.Skipped) | $($r.Total) | $($r.Seconds) | $(Cell $r.Note) |" }
W
W '## Failures'
W
if ($failures.Count -eq 0) { W 'None.' }
foreach ($f in $failures) {
    W "### $($f.Suite): $($f.Test)"
    W
    W '```'
    W (($f.Message -split '\r?\n' | Select-Object -First 20) -join "`n")
    W '```'
    W
}
W
W '## Command coverage'
W
W 'From the `[Covers]` marks (INC-018). Guard T95 fails if a command or a documented error has no mark. A command passes when every test that covers it passed in this run.'
W
W '| Command | Result | Errors covered | Tests |'
W '|---|---|---|---|'
foreach ($cmd in ($coverage.Keys | Sort-Object)) {
    $tests = @($coverage[$cmd].Tests | Sort-Object -Unique)
    $outs = @($tests | ForEach-Object { if ($outcomeByTest.ContainsKey($_)) { $outcomeByTest[$_] } else { 'NotRun' } })
    $res = if ($outs -contains 'Failed') { 'FAIL' } elseif (@($outs | Where-Object { $_ -ne 'Passed' }).Count -eq 0) { 'PASS' } else { 'NOT RUN' }
    $codes = @($coverage[$cmd].Codes | Sort-Object -Unique)
    W "| $cmd | $res | $(if ($codes.Count) { $codes -join ', ' } else { '-' }) | $(($tests | ForEach-Object { $_.Split('.')[-1] }) -join ', ') |"
}
W
W '## Live checks'
W
if (-not $Live) { W 'NOT RUN. Run with `-Live` to fly them on a Test server.' }
elseif ($liveResults.Count -eq 0) { W 'No scripts in tests/live/.' }
else {
    W '| Check | Result | Seconds | Log |'
    W '|---|---|---|---|'
    foreach ($l in $liveResults) { W "| $($l.Check) | $($l.Result) | $($l.Seconds) | $($l.Log) |" }
    foreach ($l in $liveResults) {
        W
        W "### $($l.Check)"
        W
        W '```'
        W ($l.Tail -join "`n")
        W '```'
    }
}

$report = Join-Path $dir 'report.md'
[IO.File]::WriteAllText($report, $md.ToString(), (New-Object Text.UTF8Encoding($false)))
Say "Regression: $overall. Report: $report"
Write-Output $report
if ($overall -eq 'PASS') { exit 0 } else { exit 1 }
