<#
.SYNOPSIS
  Live check (INC-018): WARPTO AT 0m to every celestial body of a home system, flown on a running server.
.DESCRIPTION
  Logs on as a built-in test user, goes to red alert so orders engage at once, and warps AT 0m to each body in
  turn (station, moon, planet, Gate A, Gate B, star, planet), waiting for a cool EX charge when none is ready.
  Each leg must: be accepted, jump (seen in H-Space, or covering the distance faster than any sub-light speed),
  drop out at rest within 1 m of the reply's drop-out point, 9 to 11 ship diameters clear of the body's safe
  radius (INC-017), and keep station there for 10 s with collision avoidance quiet. Takes about 10 minutes,
  mostly waiting for 180 s charge cooldowns. Leaves the ship stopped at green alert.
  Only for the Development or Test environment: the test password is public, so the URL must be on this machine.
  Start a server first: .\launchserver.ps1 -Environment Test -Background
.EXAMPLE
  .\tests\live\warp-tour.ps1                 # Test environment (port 5201), as TestUser1
.OUTPUTS
  A log under Reports\live\; exit code 0 if every leg passed, 1 otherwise.
#>
param([string]$Url = 'ws://127.0.0.1:5201/ws', [string]$User = 'TestUser1', [string]$Password = 'galmud-test',
      [string]$Out = (Join-Path $PSScriptRoot "..\..\Reports\live\warp-tour-$(Get-Date -Format yyyyMMddTHHmmss).log"))
$ErrorActionPreference = 'Stop'
if (([Uri]$Url).Host -notin '127.0.0.1', 'localhost', '::1') { throw "Live checks use the public test password: run them only against a server on this machine, not $Url." }
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$inv = [Globalization.CultureInfo]::InvariantCulture
function Log([string]$t) { $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $t; Add-Content $Out $line; Write-Output $line }
Set-Content $Out ''

$ws = New-Object Net.WebSockets.ClientWebSocket
$ws.ConnectAsync([Uri]$Url, [Threading.CancellationToken]::None).Wait()
$buf = New-Object byte[] 1048576
function Receive-One {
    $ms = New-Object IO.MemoryStream
    do {
        $r = $ws.ReceiveAsync([ArraySegment[byte]]::new($buf), [Threading.CancellationToken]::None).Result
        $ms.Write($buf, 0, $r.Count)
    } while (-not $r.EndOfMessage)
    [Text.Encoding]::UTF8.GetString($ms.ToArray()) | ConvertFrom-Json
}
$script:feeds = @()   # pushed channel entries that arrived while waiting for a reply
function Send-Cmd([string]$c) {
    $b = [Text.Encoding]::UTF8.GetBytes($c)
    $ws.SendAsync([ArraySegment[byte]]::new($b), 'Text', $true, [Threading.CancellationToken]::None).Wait()
    while ($true) { $m = Receive-One; if ($m.PSObject.Properties.Name -contains 'cmd') { return $m } else { $script:feeds += $m } }
}
function Dist($a, $b) { [Math]::Sqrt(([double]$a[0]-$b[0])*([double]$a[0]-$b[0]) + ([double]$a[1]-$b[1])*([double]$a[1]-$b[1]) + ([double]$a[2]-$b[2])*([double]$a[2]-$b[2])) }

$r = Send-Cmd "LOGON $User $Password"; if (-not $r.ok) { throw "logon failed: $($r.error.code)" }
Log "Logged on as $User, ship $($r.ship.id)"
$null = Send-Cmd 'ALERT RED'
$null = Send-Cmd 'SUBSCRIBE CH1'
$ch1 = $null
foreach ($m in $script:feeds) { if ($m.channel -eq 'ch1') { $ch1 = $m.data } }   # channel entries (ADR 006)
while (-not $ch1) { $m = Receive-One; if ($m.channel -eq 'ch1') { $ch1 = $m.data } }
$null = Send-Cmd 'UNSUBSCRIBE CH1'
$bodies = @{}
foreach ($o in $ch1.objects) { if ($o.radiusKm) { $bodies[$o.name] = $o } }
Log ("Bodies: " + (($bodies.Keys | Sort-Object) -join ', '))

$diameter = 0.1; $safeExtra = 0.05 + 0.2   # tutorial hull: collision radius 0.05 km; CAS margin 0.2 km
$tour = 'Home I-a Orbital', 'Home I-a', 'Home I', 'Gate A', 'Gate B', 'Home', 'Home I'
$results = @()
foreach ($name in $tour) {
    $b = $bodies[$name]
    $c = Send-Cmd 'COURSE'
    if ($c.exCharges.ready -lt 1) {
        $wait = [Math]::Ceiling([double]$c.exCharges.nextReadyInS) + 1
        Log "No cool EX charge: waiting $wait s"
        $until = (Get-Date).AddSeconds($wait)
        while ((Get-Date) -lt $until) { Start-Sleep -Seconds 5; $null = Send-Cmd 'COURSE' }
    }
    $cas0 = (Send-Cmd 'COURSE').cas.warnings
    $start = (Send-Cmd 'WHERE').fix.km
    $w = Send-Cmd "WARPTO $($b.id) AT 0m"
    if (-not $w.ok) { Log "$name : WARPTO refused: $($w.error.code) $($w.error.message)"; $results += [pscustomobject]@{ Body = $name; Result = "REFUSED $($w.error.code)" }; continue }
    $point = $w.order.km
    Log ("$name ($($b.id)): WARPTO AT 0m {0}, {1:N1} km away; nav: {2}" -f $w.status, (Dist $point $start), ($w.messages -join ' | '))
    $t0 = Get-Date; $sawTransit = $false; $c = $null
    while (((Get-Date) - $t0).TotalSeconds -lt 300) {
        Start-Sleep -Milliseconds 500
        $c = Send-Cmd 'COURSE'
        if ($c.phase -eq 'in_transit' -or ($c.warp -and $c.warp.phase -eq 'in_transit')) { $sawTransit = $true }
        if ($c.phase -eq 'arrived') { break }
    }
    $secs = ((Get-Date) - $t0).TotalSeconds
    $at = (Send-Cmd 'WHERE').fix.km
    $offPoint = (Dist $at $point) * 1000
    $clear = ((Dist $at $b.km) - ([double]$b.radiusKm + $safeExtra)) / $diameter
    $casFlight = $c.cas.warnings - $cas0
    Start-Sleep -Seconds 10
    $c2 = Send-Cmd 'COURSE'
    $at2 = (Send-Cmd 'WHERE').fix.km
    # A short transit can last less than one poll: covering the distance faster than any sub-light speed
    # (three times the tutorial hull's 300 m/s with OVERRIDE) also proves the jump.
    $jumped = $sawTransit -or ((Dist $point $start) / [Math]::Max($secs, 0.001) -gt 0.9)
    $ok = $c.phase -eq 'arrived' -and $jumped -and $offPoint -le 1 -and $clear -ge 9 -and $clear -le 11 -and [double]$c.speedMs -lt 0.001 `
          -and $c2.cas.warnings -eq $c.cas.warnings -and (Dist $at2 $point) * 1000 -le 1
    $line = '{0}: {1} in {2:N0} s; jumped {3}; {4:N3} m from drop-out point; {5:N2} diameters clear of the safe radius; speed {6:N3} m/s; CAS in flight {7}, after 10 s {8}; charges left {9}' -f `
        $name, $c.phase, $secs, $jumped, $offPoint, $clear, [double]$c.speedMs, $casFlight, ($c2.cas.warnings - $c.cas.warnings), $c2.exCharges.ready
    Log ($(if ($ok) { 'PASS ' } else { 'FAIL ' }) + $line)
    $results += [pscustomobject]@{ Body = $name; Result = $(if ($ok) { 'PASS' } else { 'FAIL' }); Seconds = [int]$secs; ClearDiameters = [Math]::Round($clear, 2); CasInFlight = $casFlight }
}
$null = Send-Cmd 'ALL STOP'
$null = Send-Cmd 'ALERT GREEN'
Log ''
$results | Format-Table -AutoSize | Out-String | ForEach-Object { Log $_ }
$ws.CloseAsync('NormalClosure', 'done', [Threading.CancellationToken]::None).Wait()
if ($results | Where-Object Result -ne 'PASS') { exit 1 }
