<#
.SYNOPSIS
  Maps a Crestron device's joins with OpenVP's CIP device probe, unattended.

.DESCRIPTION
  1. Builds ProbeTestProgram and loads it into a slot on a 4-series processor (SFTP + progload over SSH), declaring
     one device of -Class at -IpId.
  2. Starts an OpenVP CIP device probe that signs on to the processor at that IP ID (long sign-on, then short if refused).
  3. Command sweep: sets every property and calls every method the test program lists, and records the joins the
     processor sends the probe.
  4. Feedback sweep: sends feedback joins from the probe and records which property changed in the program.
  5. Routes, for a switcher: sends input numbers on the route joins and records which output reads which input.
  6. Writes a run folder: joinmap.json (the result), report.md (generated from it) and raw\ (everything recorded).

  Needs PuTTY's plink, pscp and psftp on PATH, OpenVP running with the Labs feature "cip-device-probe" available,
  and the processor reachable over SSH and plain CIP (41794). The login is asked for at start and is not stored.
  The slot's program is replaced. Use a test processor, not a live system.

.EXAMPLE
  .\Invoke-CipProbeSweep.ps1 -Processor 192.168.2.168 -Class DmNvx360 -IpId 11

.EXAMPLE
  .\Invoke-CipProbeSweep.ps1 -Processor 192.168.2.168 -Class DmMd8x8Cpu3 -Cards Dmc4kzHd:1,Dmc4kzCoHdSingle:1 -Depth 4 -Sample 2
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$Processor,
  [string]$Class = 'DmNvx360',
  [string]$IpId = '11',
  [int]$Slot = 1,
  [pscredential]$Credential,
  [string]$HostKey,
  [string]$OpenVp = 'http://localhost:8080',
  [string]$ApiKey,
  [ValidateSet('auto', 'long', 'short')][string]$SignOn = 'auto',
  [ValidateSet('commands', 'feedback', 'routes')][string[]]$Phases = @('commands', 'feedback', 'routes'),
  [int[]]$Digital = @(1..120 + 200..220),
  [int[]]$Analog = @(1..120 + 200..220),
  [int[]]$Serial = @(1..120),
  [int]$Limit = 0,
  [string[]]$Components,
  [int]$Passes = 3,
  [string[]]$Cards,       # cards for a DM switcher, class:slot
  [string]$IrFile,        # a Crestron .ir driver on this PC, to test IR ports with
  [ValidateRange(1, 6)][int]$Depth = 3,
  [int]$Sample = 0,        # of a collection (HdmiInputs[1..8]) test only the first this many and the last; 0 = all
  [switch]$CheckOnly,     # stop once the device has signed on and listed what it has: check.json
  [string]$Skip = 'Reboot|Dispose|Register|Restore|Factory|Device\.Description$|Device\.EndpointName$',
  [switch]$SkipBuild,
  [switch]$SkipLoad,
  [switch]$KeepProbe,
  [string]$OutDir
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$started = Get-Date
if (-not $OutDir) { $OutDir = Join-Path $here ('runs\' + $started.ToString('yyyyMMdd-HHmmss') + '-' + ($Class -replace '^.*\.', '')) }
$raw = Join-Path $OutDir 'raw'
New-Item -ItemType Directory -Force $raw | Out-Null
$sessionLog = Join-Path $raw 'session.txt'
function Say([string]$m) { $line = (Get-Date).ToString('HH:mm:ss') + ' ' + $m; Write-Host $line; Add-Content -Path $sessionLog -Value $line -Encoding UTF8 }
function Save([string]$name, $obj) { [IO.File]::WriteAllText((Join-Path $raw $name), (ConvertTo-Json -InputObject $obj -Depth 10), (New-Object Text.UTF8Encoding $false)) }

foreach ($t in 'plink', 'pscp', 'psftp') { if (-not (Get-Command $t -ErrorAction SilentlyContinue)) { throw "$t (PuTTY) is not on PATH" } }
if (-not $Credential) { $Credential = Get-Credential -Message "SSH login for $Processor" }
$user = $Credential.UserName
$pw = $Credential.GetNetworkCredential().Password

# ---- SSH ------------------------------------------------------------------------------------------------------------
if (-not $HostKey) {
  $probeOut = (cmd /c "echo n| plink -ssh -l $user -pw `"$pw`" $Processor exit 2>&1") -join "`n"
  if ($probeOut -notmatch '(SHA256:[A-Za-z0-9+/=]+)') { throw "Could not read the SSH host key of $Processor`n$probeOut" }
  $HostKey = $matches[1]
  $ok = Read-Host "Host key of $Processor is $HostKey. Trust it for this run? (y/n)"
  if ($ok -ne 'y') { throw 'Host key not trusted' }
}
function Rmc([string]$command) {
  $ErrorActionPreference = 'Continue'   # PS 5.1 turns a native tool's stderr into errors
  $o = & plink -batch -ssh -hostkey $HostKey -l $user -pw $pw $Processor $command 2>&1 | ForEach-Object { "$_".TrimEnd() }
  @($o | Where-Object { $_ -and $_ -notmatch 'SHELL Connection|^\S+>$' })
}
function Sftp([string[]]$lines) {
  $ErrorActionPreference = 'Continue'
  $b = [IO.Path]::GetTempFileName()
  [IO.File]::WriteAllLines($b, $lines)
  try { & psftp -batch -be -hostkey $HostKey -l $user -pw $pw -b $b $Processor 2>&1 | ForEach-Object { "$_" } } finally { Remove-Item $b }
}

$ver = Rmc 'ver'
$verLine = @($ver | Where-Object { $_ -match 'Cntrl Eng|\[v\d' })[0]
Say "processor: $verLine"

# ---- build and load -------------------------------------------------------------------------------------------------
$proj = Join-Path $here 'ProbeTestProgram'
$cpz = Join-Path $proj 'bin\Release\net472\ProbeTestProgram.cpz'
if (-not $SkipBuild) {
  Say 'building ProbeTestProgram'
  $ErrorActionPreference = 'Continue'; $b = & dotnet build $proj -c Release -nologo -v q 2>&1
  if ($LASTEXITCODE -ne 0) { $b | Out-File (Join-Path $raw 'build.txt'); throw 'build failed: see raw\build.txt' }; $ErrorActionPreference = 'Stop'
}
$dir = '/program{0:D2}' -f $Slot
if (-not $SkipLoad) {
  if (-not (Test-Path $cpz)) { throw "no $cpz" }
  $cfg = [IO.Path]::GetTempFileName()
  $cfgText = "class=$Class`nipid=$IpId`ndepth=$Depth`n"
  if ($Cards) { $cfgText += "cards=$($Cards -join ',')`n" }
  if ($IrFile) { $cfgText += "ir=/user/probe-sweep.ir`n" }
  [IO.File]::WriteAllText($cfg, $cfgText)
  $listing = Sftp @("cd $dir", 'ls')
  $old = @($listing | ForEach-Object { ($_ -split '\s+')[-1] } | Where-Object { $_ -match '\.(cpz|lpz)$' -and $_ -ne 'ProbeTestProgram.cpz' })
  $putIr = @(if ($IrFile) { "put `"$((Resolve-Path $IrFile).Path)`" /user/probe-sweep.ir" })
  $cmds = @("put `"$cfg`" /user/probe-sweep.txt") + $putIr + @("cd $dir") + ($old | ForEach-Object { "rm `"$_`"" }) + @("put `"$cpz`" ProbeTestProgram.cpz")
  Sftp $cmds | Out-File (Join-Path $raw 'sftp.txt')
  Remove-Item $cfg
  if ($old) { Say ("removed old programs from ${dir}: " + ($old -join ', ')) }
  Say "progload -p:$Slot"
  Rmc "progload -p:$Slot" | Out-File (Join-Path $raw 'progload.txt')
  $deadline = (Get-Date).AddSeconds(150); $info = ''
  # The class too: just after progload the program of the device before may still answer.
  $ready = "class=(\S+\.)?$([regex]::Escape(($Class -replace '^.*\.', ''))) ipid=\S+ registered=True"
  do { Start-Sleep 5; $info = (Rmc 'psinfo') -join ' ' } until ($info -match $ready -or (Get-Date) -gt $deadline)
  if ($info -notmatch $ready) { Rmc 'err' | Out-File (Join-Path $raw 'err.txt'); throw "the test program did not register the device: $info (see raw\err.txt)" }
}
$info = ((Rmc 'psinfo') -join ' ')
Say "program: $(($info -replace '.*=> ', ''))"

# ---- OpenVP probe ---------------------------------------------------------------------------------------------------
$headers = @{}; if ($ApiKey) { $headers['X-OpenVP-Key'] = $ApiKey }
function Api([string]$method, [string]$path, $body) {
  $p = @{ Method = $method; Uri = "$OpenVp$path"; Headers = $headers }
  if ($null -ne $body) { $p.ContentType = 'application/json'; $p.Body = (ConvertTo-Json -InputObject $body -Compress) }
  Invoke-RestMethod @p
}
$list = Api GET '/api/cip-probes' $null
if (-not $list.labsOn) { Say 'switching on Labs feature cip-device-probe'; $null = Api PUT '/api/labs/cip-device-probe' @{ enabled = $true } }
foreach ($p in @($list.probes)) { if ($p -and $p.host -eq $Processor -and $p.ipId -eq $IpId) { Say "removing earlier probe $($p.id)"; $null = Api DELETE "/api/cip-probes/$($p.id)" $null } }
$forms = if ($SignOn -eq 'auto') { @('long', 'short') } else { @($SignOn) }
$probe = $null; $signOnTried = @()
foreach ($f in $forms) {
  $probe = Api POST '/api/cip-probes' @{ host = $Processor; port = 41794; ipId = $IpId; signOn = $f; waitSeconds = 10 }
  $signOnTried += [ordered]@{ form = $f; state = $probe.state; connectResult = $probe.connectResult; ended = $probe.ended }
  Say "sign-on $f`: $($probe.state) ($($probe.connectResult))"
  if ($probe.state -eq 'registered') { break }
  $d = Api GET "/api/cip-probes/$($probe.id)" $null; $d.log | Out-File (Join-Path $raw "probe-$f-log.txt")
  $null = Api DELETE "/api/cip-probes/$($probe.id)" $null
}
$api = "/api/cip-probes/$($probe.id)"
if ($probe.state -ne 'registered') {
  Rmc "ipt -p:$Slot" | Out-File (Join-Path $raw 'ipt.txt'); Rmc 'err' | Out-File (Join-Path $raw 'err.txt')
  Save 'signon.json' $signOnTried
  throw "the processor did not accept the sign-on ($(@($signOnTried | ForEach-Object { "$($_.form): $($_.state) $($_.connectResult)" }) -join '; ')): see raw\ (probe logs, ipt.txt, err.txt)"
}
$ipt = Rmc "ipt -p:$Slot"; $ipt | Out-File (Join-Path $raw 'ipt.txt')

$script:cursor = (Api GET "$api`?since=0&max=1" $null).last
$script:probeState = 'registered'; $script:reconnects = 0; $script:lost = $false
function ProbeSince { $r = Api GET "$api`?since=$($script:cursor)&max=5000" $null; $script:cursor = $r.last; $script:probeState = $r.probe.state; , @($r.records | Where-Object { $_ }) }
# In hours of sweeping the connection to the processor can drop. Sign on again if it has; true if that was needed.
function EnsureProbe {
  $now = Api GET "$api`?since=$($script:cursor)&max=1" $null
  if ($now.probe.state -eq 'registered') { $script:probeState = 'registered'; return $false }
  Say "the probe's connection ended ($($now.probe.ended)): signing on again"
  try { $null = Api DELETE $api $null } catch { }
  for ($i = 0; $i -lt 20; $i++) {
    if ($i) { Start-Sleep 15 }
    try { $p = Api POST '/api/cip-probes' @{ host = $Processor; port = 41794; ipId = $IpId; signOn = $probe.signOn; waitSeconds = 10 } } catch { continue }
    if ($p.state -eq 'registered') {
      $script:api = "/api/cip-probes/$($p.id)"; $script:reconnects++; $script:probeState = 'registered'
      Start-Sleep 3; $script:cursor = (Api GET "$($script:api)`?since=0&max=5000" $null).last   # past what the processor sends a device that comes online
      return $true
    }
    try { $null = Api DELETE "/api/cip-probes/$($p.id)" $null } catch { }
  }
  throw 'the probe lost its connection and could not sign on again'
}
# Send a feedback join. If the connection had gone, sign on again, send it then, and set $script:lost: what was sent before it is forgotten.
function SendJoin($body, [string]$what) {
  try { $null = Api POST "$($script:api)/joins" $body }
  catch {
    $why = $_.Exception.Message
    if (EnsureProbe) { $script:lost = $true; $null = Api POST "$($script:api)/joins" $body } else { Say "  send $what failed: $why" }
  }
}
# Wait until the probe has had no new record for two polls (at least 0.8 s, at most 4 s), then return what arrived.
function ProbeSettle {
  $all = New-Object Collections.Generic.List[object]; $quiet = 0; $t0 = Get-Date
  do { Start-Sleep -Milliseconds 400; $n = ProbeSince; foreach ($x in $n) { $all.Add($x) }; if ($n.Count) { $quiet = 0 } else { $quiet++ } }
  until (($quiet -ge 2 -and ((Get-Date) - $t0).TotalMilliseconds -ge 800) -or ((Get-Date) - $t0).TotalSeconds -ge 4)
  , $all.ToArray()
}

# ---- console session (one SSH session for the whole sweep) ----------------------------------------------------------
$psi = New-Object Diagnostics.ProcessStartInfo (Get-Command plink).Source
$psi.Arguments = "-batch -ssh -t -hostkey $HostKey -l $user -pw `"$pw`" $Processor"
$psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false
$con = [Diagnostics.Process]::Start($psi)
$queue = New-Object 'Collections.Concurrent.ConcurrentQueue[string]'
$sub = Register-ObjectEvent $con OutputDataReceived -Action { if ($EventArgs.Data) { $Event.MessageData.Enqueue($EventArgs.Data) } } -MessageData $queue
$con.BeginOutputReadLine()
Start-Sleep 3
function Drain { $out = New-Object Collections.Generic.List[string]; $l = $null; while ($queue.TryDequeue([ref]$l)) { $out.Add($l.Trim()) }; $out.ToArray() }
function Send([string]$c) { $null = Drain; $con.StandardInput.WriteLine($c); $con.StandardInput.Flush() }
# Ask the program for its log lines after $script:logLast until no new line has come for one poll (at most 6 s).
$script:logLast = 0
function ProgramLogSettle([int]$firstWaitMs = 500, [int]$minMs = 0) {
  $got = New-Object Collections.Generic.List[string]; $t0 = Get-Date; $quiet = 0
  Start-Sleep -Milliseconds $firstWaitMs
  while ($true) {
    Send "pslog $($script:logLast)"; Start-Sleep -Milliseconds 350   # at most 20 lines a call: loop until quiet
    $new = 0
    foreach ($l in @(Drain)) {
      if ($l -notmatch '^LOG (\d+) [\d:.]+ (.*)$') { continue }
      $num = [int]$matches[1]; if ($num -le $script:logLast) { continue }   # replayed again, or left over from an earlier read
      $script:logLast = $num
      if ($matches[2] -match '^CMD pslog ') { continue }
      $got.Add($matches[2]); $new++
    }
    if ($new -eq 0) { $quiet++ } else { $quiet = 0 }
    $age = ((Get-Date) - $t0).TotalMilliseconds
    if (($quiet -ge $(if ($minMs -gt 0) { 2 } else { 1 }) -and $age -ge $minMs) -or $age -ge [math]::Max(6000, $minMs + 4000)) { break }
  }
  , $got.ToArray()
}
# Start after what the program logged before this run: ask where its log is now ("=> last=N") rather than read it all.
# The console may not take the first command yet: ask until it answers.
$script:logLast = -1
for ($try = 0; $try -lt 10 -and $script:logLast -lt 0; $try++) {
  Send 'pslog 2147483647'; Start-Sleep 2
  foreach ($l in @(Drain)) { if ($l -match '(?:^|\s)last=(\d+)\s*$') { $script:logLast = [int]$matches[1] } }
}
if ($script:logLast -lt 0) { throw 'the processor console did not answer pslog' }
Say "program log starts after line $($script:logLast)"

# Read one of the program's lists. The console may cut or drop lines, so ask again from the first line that is missing.
function ReadPages([string]$what) {
  $got = @{}; $total = -1; $stuck = 0
  while ($true) {
    $from = 0; while ($got.ContainsKey($from)) { $from++ }
    if ($total -ge 0 -and $from -ge $total) { break }
    $before = $got.Count; Send "pspage $what $from"
    for ($w = 0; $w -lt 12; $w++) {
      Start-Sleep -Milliseconds 250; $end = $false
      foreach ($l in @(Drain)) {
        if ($l -match "^ITEM $what (\d+) (.*)$") { $got[[int]$matches[1]] = $matches[2] }
        elseif ($l -match "pspage $what $from => total=(\d+)") { $total = [int]$matches[1]; $end = $true }
        elseif ($l -match "pspage $what $from failed: (.*)$") { throw "the test program can't list $what`: $($matches[1])" }
      }
      if ($end) { break }
    }
    if ($got.Count -eq $before -and $total -ne 0) { $stuck++; if ($stuck -ge 6) { throw "the processor console keeps dropping line $from of the program's $what list" } } else { $stuck = 0 }
  }
  for ($i = 0; $i -lt $total; $i++) { $got[$i] }
}

# Turn what the program lists into tests. Routes come last, with audio and USB breakaway switched on first.
function NewTests([string[]]$entries) {
  $plain = New-Object Collections.Generic.List[object]; $routes = New-Object Collections.Generic.List[object]; $before = @()
  $last = @{}
  foreach ($e in $entries) { if ($e -match '^\S+\s+([^\s(]+)') { $x = $matches[1]; foreach ($m in [regex]::Matches($x, '\[(\d+)\]')) { $c = $x.Substring(0, $m.Index); $last[$c] = [math]::Max([int]$last[$c], [int]$m.Groups[1].Value) } } }
  function Wanted([string]$x) {
    if ($Sample -le 0) { return $true }
    foreach ($m in [regex]::Matches($x, '\[(\d+)\]')) { $c = $x.Substring(0, $m.Index); $n = [int]$m.Groups[1].Value; if ($c -notmatch 'Card$' -and $n -gt $Sample -and $n -ne $last[$c]) { return $false } }
    $true
  }
  function Pick($names) { $n = @($names); if ($n.Count -gt 12) { @(0..5) + @(($n.Count - 3)..($n.Count - 1)) } else { @(0..($n.Count - 1)) } }
  $i = 0
  foreach ($e in $entries) {
    if ($e -match '^set\s+(\S+) : route (.+)$') {
      $path = $matches[1]; $to = @($matches[2] -split '\|' | Where-Object { $_ -ne 'none' })
      if ($to.Count -gt 4) { $to = @($to[0], $to[1], $to[-1]) }
      foreach ($v in $to + @('none')) { $routes.Add(@{ path = $path; value = $v; console = "psset $path $v"; route = $true }) }
      continue
    }
    if ($e -match '^set\s+(Device\.Enable(Audio|USB)Breakaway) : digital$') { $before += @{ path = $matches[1]; value = 'true'; console = "psset $($matches[1]) true" } }
    if ($e -match '^call (\S+)\(\)$') { $path = $matches[1]; if ($path -notmatch $Skip -and (Wanted $path)) { $plain.Add(@{ path = $path; value = $null; console = "pscall $path" }) }; continue }
    if ($e -match '^ir\s+(\S+) : (.+)$') {
      $path = $matches[1]; if (-not (Wanted $path)) { continue }
      foreach ($c in @($matches[2] -split '\|' | Select-Object -First 4)) { $plain.Add(@{ path = "$path.PressAndRelease"; value = $c; console = "psir $path $c" }) }
      continue
    }
    if ($e -match '^args (\S+?)\((.*)\)$') {
      $path = $matches[1]; if ($path -match $Skip -or -not (Wanted $path)) { continue }
      $i++; $options = New-Object Collections.Generic.List[object]; $kinds = @()
      foreach ($a in ($matches[2] -split ', ')) {
        $kinds += ($a -split ' ')[0]
        $o = switch -regex ($a) {
          '^index$' { 1..4 | ForEach-Object { @{ send = "$_"; show = "$_" } } }
          '^analog$' { @{ send = "$(1000 + $i)"; show = "$(1000 + $i)" }; @{ send = '7'; show = '7' } }
          '^digital$' { @{ send = 'true'; show = 'true' }; @{ send = 'false'; show = 'false' } }
          '^serial$' { @{ send = "m$i-test"; show = "m$i-test" }; @{ send = "m$i-other"; show = "m$i-other" } }
          '^bytes$' { @{ send = 'up'; show = 'counting up' }; @{ send = 'down'; show = 'counting down' } }
          '^encoding$' { @{ send = 'ascii'; show = 'ASCII' } }
          '^enum (.+)' { $n = $matches[1] -split '\|'; foreach ($k in (Pick $n)) { @{ send = "#$k"; show = $n[$k] } } }
        }
        $options.Add(@($o))
      }
      # One argument changes at a time, the others hold their last option, or their first in a long list like a COM spec
      # (whose last options, RS-485 among them, many ports refuse).
      $done = @{}
      for ($p = 0; $p -lt $options.Count; $p++) {
        foreach ($o in $options[$p]) {
          $use = @(for ($q = 0; $q -lt $options.Count; $q++) { if ($q -eq $p) { $o } elseif ($options.Count -ge 5) { $options[$q][0] } else { $options[$q][-1] } })
          $send = @($use | ForEach-Object { $_.send }) -join ' '
          if ($done[$send]) { continue }; $done[$send] = $true
          $plain.Add(@{ path = "$path($($kinds -join ', '))"; value = (@($use | ForEach-Object { $_.show }) -join ', '); console = "psargs $path $send" })
        }
      }
      continue
    }
    if ($e -notmatch '^set\s+(\S+) : (.+)$') { continue }
    $path = $matches[1]; $kind = $matches[2]; if ($path -match $Skip -or -not (Wanted $path)) { continue }
    $i++
    $vals = switch -regex ($kind) {
      '^(serial|String)' { @("s$i-test", "s$i-other") }
      '^(analog|UInt16)' { @("$(1000 + $i)", '7') }
      '^(digital|Boolean)' { @('true', 'false') }
      '^enum (.+)' { $n = $matches[1] -split '\|'; foreach ($k in (Pick $n)) { $n[$k] } }
    }
    foreach ($v in $vals) { $plain.Add(@{ path = $path; value = $v; console = "psset $path $v" }) }
  }
  $all = New-Object Collections.Generic.List[object]
  foreach ($t in $plain) { $all.Add($t) }
  if ($routes.Count) { foreach ($t in $before) { $all.Add($t) }; foreach ($t in $routes) { $all.Add($t) } }
  , $all
}

$commands = New-Object Collections.Generic.List[object]
$feedback = New-Object Collections.Generic.List[object]
$routeSeen = New-Object Collections.Generic.List[object]
$notes = @(); $entries = @(); $numbers = @()
try {
  $notes = @(ReadPages 'notes'); $notes | Out-File (Join-Path $raw 'notes.txt') -Encoding utf8
  $entries = @(ReadPages 'list'); $entries | Out-File (Join-Path $raw 'pslist.txt') -Encoding utf8
  $numbers = @(ReadPages 'numbers'); $numbers | Out-File (Join-Path $raw 'numbers.txt') -Encoding utf8
  $tests = NewTests $entries
  Say "the program lists $($entries.Count) things to set or call: $($tests.Count) tests"
  foreach ($n in $notes) { if ($n -match 'failed|Failure|no such class|ignored') { Say "  note: $n" } }
  if ($CheckOnly) { $Phases = @() }
  # ---- command sweep ----------------------------------------------------------------------------------------------
  if ($Phases -contains 'commands') {
    if ($Limit -gt 0 -and $tests.Count -gt $Limit) { $tests = $tests.GetRange(0, $Limit) }
    Say "command sweep: $($tests.Count) tests"
    $k = 0
    foreach ($t in $tests) {
      for ($again = 0; $again -lt 3; $again++) {
        $null = ProbeSince
        if ($script:probeState -ne 'registered') { $null = EnsureProbe }
        Send $t.console
        $recs = ProbeSettle
        if ($script:probeState -eq 'registered') { break }   # else it ended during this test: do the test again
      }
      if ($t.route -and -not @($recs | Where-Object { $_.join }).Count) { Send 'psenter'; $recs = @($recs) + @(ProbeSettle) }   # a switcher that waits for its enter
      $said = @(Drain | Where-Object { $_ -match 'PSWEEP CMD' } | ForEach-Object { $_ -replace '^.*PSWEEP CMD \S+ ', '' })
      $commands.Add([ordered]@{ path = $t.path; value = $t.value; console = $t.console; said = $said; records = @($recs | ForEach-Object { [ordered]@{ seq = $_.seq; dir = $_.direction; frame = $_.frameType; join = $_.join; kind = $_.kind; value = $_.value; hex = $_.hex } }) })
      $k++; if ($k % 25 -eq 0) { Say "  $k/$($tests.Count)" }
    }
    Save 'commands.json' $commands.ToArray()
    $null = ProgramLogSettle 300 4000   # let late events from the last commands drain
  }

  # ---- feedback sweep ---------------------------------------------------------------------------------------------
  # Targets: the device's own joins, then every component the command sweep saw (or -Components). Analog and serial joins
  # go in batches, each join with a value that names it (analog 1000 + join, serial fb<join>), and a change in the program
  # is matched to its join by that value. Digitals go 16 at a time; only a batch that changed something is tried one by one.
  if ($Phases -contains 'feedback') {
    $targets = New-Object Collections.Generic.List[object]
    $targets.Add([ordered]@{ component = $null; digital = $Digital; analog = $Analog; serial = $Serial })
    $compMax = [ordered]@{}
    foreach ($c in $commands) { foreach ($x in $c.records) { if ($x.join -match '^(.+)\.[das](\d+)$') { $compMax[$matches[1]] = [math]::Max([int]$compMax[$matches[1]], [int]$matches[2]) } } }
    if ($Components) { $compMax = [ordered]@{}; foreach ($cp in $Components) { $compMax[$cp] = 0 } }
    # The SDK says which number each feedback sig has. Those beyond the ranges above (reserved joins) are sent too: on the
    # component the command sweep found for that part, or on the device itself.
    $partOf = @{}
    foreach ($c in $commands) { if ($c.path -match '^(.+)\.[^.]+$') { $part = $matches[1]; foreach ($x in $c.records) { if ($x.join) { $partOf[$part] = $(if ($x.join -match '^(.+)\.[das]\d+$') { $matches[1] } else { '' }) } } } }
    $extra = @{}
    foreach ($n in $numbers) {
      if ($n -notmatch '^(\S+)\.[^.\s]+ (digital|analog|serial) (\d+)$') { continue }
      $key = "$($partOf[$matches[1]])"; if (-not $extra[$key]) { $extra[$key] = @{ digital = @(); analog = @(); serial = @() } }
      $extra[$key][$matches[2]] += [int]$matches[3]
    }
    foreach ($cp in $compMax.Keys) { $top = [math]::Max(120, $compMax[$cp] + 40); $targets.Add([ordered]@{ component = $cp; digital = 1..$top; analog = 1..$top; serial = 1..$top }) }
    foreach ($t in $targets) { $x = $extra["$($t.component)"]; if ($x) { foreach ($kind in 'digital', 'analog', 'serial') { $t[$kind] = @(@($t[$kind]) + $x[$kind] | Sort-Object -Unique) } } }
    if ($Limit -gt 0) { $targets = @($targets | Select-Object -First 2 | ForEach-Object { [ordered]@{ component = $_.component; digital = 1..$Limit; analog = 1..$Limit; serial = 1..$Limit } }) }
    Say "feedback sweep: $($targets.Count) targets ($((@($targets | ForEach-Object { if ($_.component) { $_.component } else { 'device' } })) -join ', '))"

    # A new start each run: the processor forgets the values on reconnect but the program keeps them, so a value repeated from an earlier run changes nothing.
    $script:tagN = Get-Random -Minimum 0 -Maximum 9000
    function NextTag([string]$kind) { $script:tagN++; if ($kind -eq 'analog') { 1000 + $script:tagN } else { "fb$($script:tagN)" } }
    function SendBatch($comp, [string]$kind, $items) {
      foreach ($it in $items) {
        $b = @{ kind = $kind; join = $it.join; value = $it.value }; if ($comp) { $b.component = $comp }
        Start-Sleep -Milliseconds 20   # do not flood the processor
        SendJoin $b "$comp $kind $($it.join)"
      }
    }
    function Observe($comp, [string]$kind, $items) {
      # Clear each join first, so a tag that happens to equal the value already held still shows as a change.
      if ($kind -ne 'digital') { SendBatch $comp $kind @($items | ForEach-Object { @{ join = $_.join; value = $(if ($kind -eq 'analog') { 0 } else { '' }) } }); Start-Sleep -Milliseconds 1500 }   # a clear and a tag back to back: the program sometimes sees only the clear
      SendBatch $comp $kind $items
      $lines = ProgramLogSettle 500 2500
      $feedback.Add([ordered]@{ component = $comp; kind = $kind; sent = @($items); printed = $lines })
      $lines
    }
    foreach ($t in $targets) {
      $c = $t.component
      # The processor now and then drops a component update (about one in eight in tests), so analog and serial go three times,
      # each with new tags; a join counts if any pass changed a property.
      foreach ($kind in @('analog', 'serial') * $Passes) {
        $joins = @($t[$kind]); $size = 40
        for ($i = 0; $i -lt $joins.Count; $i += $size) {
          $items = @($joins[$i..([math]::Min($i + $size, $joins.Count) - 1)] | ForEach-Object { @{ join = $_; value = (NextTag $kind) } })
          do { $script:lost = $false; $null = Observe $c $kind $items } while ($script:lost)
        }
      }
      $joins = @($t.digital); $size = 16
      for ($i = 0; $i -lt $joins.Count; $i += $size) {
        $batch = @($joins[$i..([math]::Min($i + $size, $joins.Count) - 1)])
        do {
          $script:lost = $false
          SendBatch $c 'digital' @($batch | ForEach-Object { @{ join = $_; value = $true } })
          $lines = ProgramLogSettle 500 2500
        } while ($script:lost)
        SendBatch $c 'digital' @($batch | ForEach-Object { @{ join = $_; value = $false } })
        $null = ProgramLogSettle 300 2500
        if (-not @($lines | Where-Object { $_ -match ' -> true$' }).Count) { continue }
        foreach ($j in $batch) {
          do { $script:lost = $false; $null = Observe $c 'digital' @(@{ join = $j; value = $true }) } while ($script:lost)
          SendBatch $c 'digital' @(@{ join = $j; value = $false }); $null = ProgramLogSettle 300 2500
        }
      }
      Say "  $(if ($c) { $c } else { 'device' }) done"
    }
    Save 'feedback.json' $feedback.ToArray()
  }

  # ---- routes -----------------------------------------------------------------------------------------------------
  # A route feedback reads as an input only when the join holds a real input number, so the tags above never show it.
  $routeProps = @($entries | ForEach-Object { if ($_ -match '^set\s+(\S+) : route ') { "$($matches[1])Feedback" } })
  if ($Phases -contains 'routes' -and $routeProps.Count) {
    $routeHit = @{}
    function SendRoute($comp, [int]$join, [int]$value) {
      $b = @{ kind = 'analog'; join = $join; value = $value }; if ($comp) { $b.component = $comp }
      SendJoin $b "$comp a$join"
    }
    function RouteChanges($lines) { foreach ($l in $lines) { if ($l -match '^\s*(\S+): .* -> (.*)$' -and $routeProps -contains $matches[1]) { [ordered]@{ property = $matches[1]; reads = $matches[2] } } } }
    function TryRoute($comp, [int]$join, [switch]$quick) {
      $values = New-Object Collections.Generic.List[object]
      foreach ($v in 1, 2, 0) {
        for ($again = 0; $again -lt 2; $again++) {   # the processor drops an update now and then
          SendRoute $comp $join $v
          $log = ProgramLogSettle 500 2000; $ch = @(RouteChanges $log); $told = @($log | Where-Object { $_ -match '^EVENT (?!poll)' } | ForEach-Object { "$_" })
          if ($ch.Count) { foreach ($c in $ch) { $values.Add([ordered]@{ sent = $v; property = $c.property; reads = $c.reads; events = $told }); $routeHit[$c.property] = $true }; break }
        }
        if ($quick -and $v -eq 1 -and -not $values.Count) { SendRoute $comp $join 0; break }
      }
      if ($values.Count) { $routeSeen.Add([ordered]@{ join = $(if ($comp) { "$comp." } else { '' }) + "a$join"; component = $comp; number = $join; values = $values.ToArray() }) }
    }
    # Feedback usually comes back on the join the route went out on.
    $routePaths = @{}; foreach ($p in $routeProps) { $routePaths[($p -replace 'Feedback$', '')] = $true }
    $tried = @{}
    foreach ($c in $commands) {
      if (-not $routePaths[$c.path]) { continue }
      foreach ($x in $c.records) {
        if ($x.join -notmatch '^(?:(.+)\.)?a(\d+)$' -or $tried[$x.join]) { continue }
        $tried[$x.join] = $true; TryRoute $matches[1] ([int]$matches[2])
      }
    }
    $left = @($routeProps | Where-Object { -not $routeHit[$_] })
    Say "routes: $($routeSeen.Count) joins carry route feedback, $($left.Count) of $($routeProps.Count) outputs' feedback not found on them"
    if ($left.Count -and $Limit -eq 0) {
      # Look for the rest: input 1 on 40 joins at a time, then one by one in a batch that changed something.
      $places = @($null) + @($commands | ForEach-Object { $_.records } | ForEach-Object { if ($_.join -match '^(.+)\.[das]\d+$') { $matches[1] } } | Select-Object -Unique)
      foreach ($comp in $places) {
        $known = @($routeSeen | Where-Object { "$($_.component)" -eq "$comp" } | ForEach-Object { $_.number })
        $joins = @(1..220 | Where-Object { $known -notcontains $_ })
        for ($i = 0; $i -lt $joins.Count; $i += 40) {
          $batch = @($joins[$i..([math]::Min($i + 40, $joins.Count) - 1)])
          foreach ($j in $batch) { SendRoute $comp $j 0; Start-Sleep -Milliseconds 20 }; $null = ProgramLogSettle 300 1500
          foreach ($j in $batch) { SendRoute $comp $j 1; Start-Sleep -Milliseconds 20 }
          $new = @(RouteChanges (ProgramLogSettle 500 2500) | Where-Object { $left -contains $_.property })
          foreach ($j in $batch) { SendRoute $comp $j 0; Start-Sleep -Milliseconds 20 }; $null = ProgramLogSettle 300 1500
          if ($new.Count) { foreach ($j in $batch) { TryRoute $comp $j -quick; if (-not @($new | Where-Object { -not $routeHit[$_.property] }).Count) { break } } }
        }
        $left = @($routeProps | Where-Object { -not $routeHit[$_] }); if (-not $left.Count) { break }
      }
      Say "  after looking on every join: $($left.Count) not found"
    }
    Save 'routes.json' $routeSeen.ToArray()
  }
}
finally {
  try { Send 'bye'; Start-Sleep 1; if (-not $con.HasExited) { $con.Kill() } } catch { }
  Unregister-Event -SourceIdentifier $sub.Name -ErrorAction SilentlyContinue
}

if ($CheckOnly) {
  $null = Api DELETE $api $null
  $check = [ordered]@{ class = $Class; ipId = $IpId; signOn = $probe.signOn; connectResult = $probe.connectResult; listed = $entries.Count; tests = $tests.Count; routes = @($entries | Where-Object { $_ -match ' : route ' }).Count; sigs = $numbers.Count; notes = $notes }
  [IO.File]::WriteAllText((Join-Path $OutDir 'check.json'), (ConvertTo-Json -InputObject $check -Depth 5), (New-Object Text.UTF8Encoding $false))
  Say "check: signed on, $($entries.Count) things to set or call, $($tests.Count) tests"
  return
}

# ---- export ---------------------------------------------------------------------------------------------------------
$all = New-Object Collections.Generic.List[object]; $since = 0
do { $r = Api GET "$api`?since=$since&max=5000" $null; foreach ($x in @($r.records | Where-Object { $_ })) { $all.Add($x) }; $since = $r.last } while (@($r.records).Count -ge 5000)
Save 'probe-export.json' ([ordered]@{ exported = (Get-Date).ToString('o'); probe = $r.probe; commandJoins = $r.commandJoins; log = $r.log; records = $all.ToArray() })
if (-not $KeepProbe) { $null = Api DELETE $api $null; Say 'probe removed' }

# ---- analyse --------------------------------------------------------------------------------------------------------
$commandSeqs = @{}
foreach ($c in $commands) { foreach ($x in $c.records) { $commandSeqs[[string]$x.seq] = $true } }
$toDevice = [ordered]@{}; $toDeviceRaw = New-Object Collections.Generic.List[object]; $seenPaths = [ordered]@{}
foreach ($c in $commands) {
  $seenPaths[$c.path] = $seenPaths[$c.path] -or ($c.records.Count -gt 0)
  foreach ($x in $c.records) {
    if ($x.dir -ne 'from-processor') { continue }
    if ($x.join) {
      $key = "$($c.path)|$($x.join)"
      if (-not $toDevice.Contains($key)) { $toDevice[$key] = [ordered]@{ property = $c.path; join = $x.join; component = $(if ($x.join -match '^(.+)\.[das]\d+$') { $matches[1] } else { $null }); kind = ([string]$x.kind).ToLower(); values = New-Object Collections.Generic.List[object] } }
      $toDevice[$key].values.Add([ordered]@{ set = $c.value; wire = $x.value })
    } else { $toDeviceRaw.Add([ordered]@{ property = $c.path; set = $c.value; frame = $x.frame; hex = $x.hex }) }
  }
}
$failed = @{}
foreach ($c in $commands) { foreach ($s in $c.said) { if ($s -match 'failed: (.*)$') { $failed[$c.path] = $matches[1] } } }
$none = @($seenPaths.Keys | Where-Object { -not $seenPaths[$_] } | ForEach-Object { [ordered]@{ property = $_; note = $failed[$_] } })

$fromDevice = [ordered]@{}; $tested = [ordered]@{}
# Analog and serial tags are unique for the whole run, so a change printed late (in a later observation) still finds its join.
$tags = @{}
foreach ($f in $feedback) { if ($f.kind -ne 'digital') { foreach ($s in $f.sent) { $tags["$($s.value)"] = @{ component = $f.component; kind = $f.kind; join = $s.join } } } }
function AddHit($comp, $kind, $join, $p) {
  $jn = $(if ($comp) { "$comp." } else { '' }) + "$($kind.Substring(0,1))$join"
  if (-not $fromDevice.Contains($jn)) { $fromDevice[$jn] = [pscustomobject][ordered]@{ join = $jn; component = $comp; kind = $kind; number = [int]$join; properties = New-Object Collections.Generic.List[string] } }
  if (-not $fromDevice[$jn].properties.Contains($p)) { $fromDevice[$jn].properties.Add($p) }
}
foreach ($f in $feedback) {
  $ck = if ($f.component) { $f.component } else { '' }
  if (-not $tested.Contains($ck)) { $tested[$ck] = [ordered]@{ digital = @{}; analog = @{}; serial = @{} } }
  foreach ($s in $f.sent) { $tested[$ck][$f.kind][[int]$s.join] = $true }
  foreach ($l in $f.printed) {
    if ($l -notmatch '^\s*(\S+): (.*) -> (.*)$') { continue }
    $p = $matches[1]; $new = $matches[3]
    if ($f.kind -eq 'digital') { if ($new -eq 'true') { foreach ($s in @($f.sent | Where-Object { $_.value })) { AddHit $f.component 'digital' $s.join $p } }; continue }
    $v = if ($new -match '^"(fb\d+)"$') { $matches[1] } elseif ($new -match '\((\d+)\)$') { $matches[1] } else { $new }
    if ($tags.ContainsKey($v)) { $t = $tags[$v]; AddHit $t.component $t.kind $t.join $p }
  }
}
foreach ($rt in $routeSeen) {
  $ck = "$($rt.component)"; if (-not $tested.Contains($ck)) { $tested[$ck] = [ordered]@{ digital = @{}; analog = @{}; serial = @{} } }
  $tested[$ck]['analog'][[int]$rt.number] = $true
  foreach ($v in $rt.values) { AddHit $rt.component 'analog' $rt.number $v.property }
}
$fbNone = @(foreach ($ck in $tested.Keys) {
  $o = [ordered]@{ component = $(if ($ck) { $ck } else { $null }) }
  foreach ($kind in 'digital', 'analog', 'serial') {
    $o[$kind] = @($tested[$ck][$kind].Keys | Where-Object { -not $fromDevice.Contains(($(if ($ck) { "$ck." } else { '' })) + "$($kind.Substring(0,1))$_") } | Sort-Object)
  }
  $o
})
# Which SDK component each CIP component path is, from the properties seen on it in both directions.
$compNames = [ordered]@{}
foreach ($t in $toDevice.Values) { if ($t.join -match '^(.+)\.[das]\d+$') { $cp = $matches[1]; if ($t.property -match '^(.+)\.[^.]+$' -and -not $compNames[$cp]) { $compNames[$cp] = $matches[1] } } }
foreach ($fd in $fromDevice.Values) { if ($fd.component -and -not $compNames[$fd.component] -and $fd.properties[0] -match '^(.+)\.[^.]+$') { $compNames[$fd.component] = $matches[1] } }
$unknown = @($all | Where-Object { $_.direction -eq 'from-processor' -and -not $_.join -and -not $commandSeqs.ContainsKey([string]$_.seq) } | ForEach-Object { [ordered]@{ seq = $_.seq; time = $_.time; frame = $_.frameType; hex = $_.hex } })

$joinmap = [ordered]@{
  schema = 1
  generated = (Get-Date).ToString('o')
  device = [ordered]@{ class = $Class; ipId = $IpId; slot = $Slot; cards = @($Cards | Where-Object { $_ }); depth = $Depth; sample = $Sample }
  processor = [ordered]@{ address = $Processor; version = $verLine }
  openvp = $OpenVp
  signOn = [ordered]@{ used = $probe.signOn; connectResult = $probe.connectResult; tried = $signOnTried }
  tested = [ordered]@{ commands = $commands.Count; feedback = $feedback.Count; digital = $Digital; analog = $Analog; serial = $Serial }
  toDevice = @($toDevice.Values)
  toDeviceRaw = $toDeviceRaw.ToArray()
  toDeviceNone = $none
  components = $compNames
  fromDevice = @($fromDevice.Values | Sort-Object @{ e = { "$($_.component)" } }, @{ e = { switch ($_.kind) { 'digital' { 0 } 'analog' { 1 } default { 2 } } } }, @{ e = { $_.number } })
  reconnects = $script:reconnects
  fromDeviceRoutes = $routeSeen.ToArray()
  fromDeviceNone = $fbNone
  unknownFrames = $unknown
}
$jm = Join-Path $OutDir 'joinmap.json'
[IO.File]::WriteAllText($jm, (ConvertTo-Json -InputObject $joinmap -Depth 10), (New-Object Text.UTF8Encoding $false))
& (Join-Path $here 'New-CipProbeReport.ps1') -JoinMap $jm
Say ("done in {0:N0} min: {1} to-device joins, {2} raw frames, {3} feedback joins, {4} unknown frames -> {5}" -f ((Get-Date) - $started).TotalMinutes, $joinmap.toDevice.Count, $toDeviceRaw.Count, $joinmap.fromDevice.Count, $unknown.Count, $OutDir)
