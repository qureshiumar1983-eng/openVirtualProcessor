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
  5. Writes a run folder: joinmap.json (the result), report.md (generated from it) and raw\ (everything recorded).

  Needs PuTTY's plink, pscp and psftp on PATH, OpenVP running with the Labs feature "cip-device-probe" available,
  and the processor reachable over SSH and plain CIP (41794). The login is asked for at start and is not stored.
  The slot's program is replaced. Use a test processor, not a live system.

.EXAMPLE
  .\Invoke-CipProbeSweep.ps1 -Processor 192.168.2.168 -Class DmNvx360 -IpId 11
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
  [ValidateSet('commands', 'feedback')][string[]]$Phases = @('commands', 'feedback'),
  [int[]]$Digital = @(1..120 + 200..220),
  [int[]]$Analog = @(1..120 + 200..220),
  [int[]]$Serial = @(1..120),
  [int]$Limit = 0,
  [string[]]$Components,
  [int]$Passes = 3,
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
  [IO.File]::WriteAllText($cfg, "class=$Class`nipid=$IpId`n")
  $listing = Sftp @("cd $dir", 'ls')
  $old = @($listing | ForEach-Object { ($_ -split '\s+')[-1] } | Where-Object { $_ -match '\.(cpz|lpz)$' -and $_ -ne 'ProbeTestProgram.cpz' })
  $cmds = @("put `"$cfg`" /user/probe-sweep.txt", "cd $dir") + ($old | ForEach-Object { "rm `"$_`"" }) + @("put `"$cpz`" ProbeTestProgram.cpz")
  Sftp $cmds | Out-File (Join-Path $raw 'sftp.txt')
  Remove-Item $cfg
  if ($old) { Say ("removed old programs from ${dir}: " + ($old -join ', ')) }
  Say "progload -p:$Slot"
  Rmc "progload -p:$Slot" | Out-File (Join-Path $raw 'progload.txt')
  $deadline = (Get-Date).AddSeconds(150); $info = ''
  do { Start-Sleep 5; $info = (Rmc 'psinfo') -join ' ' } until ($info -match 'registered=True' -or (Get-Date) -gt $deadline)
  if ($info -notmatch 'registered=True') { Rmc 'err' | Out-File (Join-Path $raw 'err.txt'); throw "the test program did not register the device: $info (see raw\err.txt)" }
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
  throw 'the probe did not register: see raw\ (probe logs, ipt.txt, err.txt)'
}
$ipt = Rmc "ipt -p:$Slot"; $ipt | Out-File (Join-Path $raw 'ipt.txt')

$script:cursor = (Api GET "$api`?since=0&max=1" $null).last
function ProbeSince { $r = Api GET "$api`?since=$($script:cursor)&max=5000" $null; $script:cursor = $r.last; , @($r.records | Where-Object { $_ }) }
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

$commands = New-Object Collections.Generic.List[object]
$feedback = New-Object Collections.Generic.List[object]
try {
  # ---- command sweep ----------------------------------------------------------------------------------------------
  if ($Phases -contains 'commands') {
    Send 'pslist'; Start-Sleep 4
    $entries = @(Drain | Where-Object { $_ -match '^(set|call)\s' })
    $entries | Out-File (Join-Path $raw 'pslist.txt') -Encoding utf8
    $tests = New-Object Collections.Generic.List[object]
    $i = 0
    foreach ($e in $entries) {
      if ($e -match '^call (\S+)\(\)$') { if ($matches[1] -notmatch $Skip) { $tests.Add(@{ path = $matches[1]; value = $null; console = "pscall $($matches[1])" }) }; continue }
      if ($e -notmatch '^set\s+(\S+) : (.+)$') { continue }
      $path = $matches[1]; $kind = $matches[2]; if ($path -match $Skip) { continue }
      $i++
      $vals = switch -regex ($kind) {
        '^(serial|String)' { @("s$i-test", "s$i-other") }
        '^(analog|UInt16)' { @("$(1000 + $i)", '7') }
        '^(digital|Boolean)' { @('true', 'false') }
        '^enum (.+)' { $n = $matches[1] -split '\|'; if ($n.Count -gt 12) { $n[0..5] + $n[-3..-1] } else { $n } }
      }
      foreach ($v in $vals) { $tests.Add(@{ path = $path; value = $v; console = "psset $path $v" }) }
    }
    if ($Limit -gt 0 -and $tests.Count -gt $Limit) { $tests = $tests.GetRange(0, $Limit) }
    Say "command sweep: $($tests.Count) tests"
    $k = 0
    foreach ($t in $tests) {
      $null = ProbeSince
      Send $t.console
      $recs = ProbeSettle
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
    foreach ($cp in $compMax.Keys) { $top = [math]::Max(120, $compMax[$cp] + 40); $targets.Add([ordered]@{ component = $cp; digital = 1..$top; analog = 1..$top; serial = 1..$top }) }
    if ($Limit -gt 0) { $targets = @($targets | Select-Object -First 2 | ForEach-Object { [ordered]@{ component = $_.component; digital = 1..$Limit; analog = 1..$Limit; serial = 1..$Limit } }) }
    Say "feedback sweep: $($targets.Count) targets ($((@($targets | ForEach-Object { if ($_.component) { $_.component } else { 'device' } })) -join ', '))"

    # A new start each run: the processor forgets the values on reconnect but the program keeps them, so a value repeated from an earlier run changes nothing.
    $script:tagN = Get-Random -Minimum 0 -Maximum 9000
    function NextTag([string]$kind) { $script:tagN++; if ($kind -eq 'analog') { 1000 + $script:tagN } else { "fb$($script:tagN)" } }
    function SendBatch($comp, [string]$kind, $items) {
      foreach ($it in $items) {
        $b = @{ kind = $kind; join = $it.join; value = $it.value }; if ($comp) { $b.component = $comp }
        Start-Sleep -Milliseconds 20   # do not flood the processor
        try { $null = Api POST "$api/joins" $b } catch { Say "  send $comp $kind $($it.join) failed: $($_.Exception.Message)" }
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
          $null = Observe $c $kind $items
        }
      }
      $joins = @($t.digital); $size = 16
      for ($i = 0; $i -lt $joins.Count; $i += $size) {
        $batch = @($joins[$i..([math]::Min($i + $size, $joins.Count) - 1)])
        SendBatch $c 'digital' @($batch | ForEach-Object { @{ join = $_; value = $true } })
        $lines = ProgramLogSettle 500 2500
        SendBatch $c 'digital' @($batch | ForEach-Object { @{ join = $_; value = $false } })
        $null = ProgramLogSettle 300 2500
        if (-not @($lines | Where-Object { $_ -match ' -> true$' }).Count) { continue }
        foreach ($j in $batch) {
          $null = Observe $c 'digital' @(@{ join = $j; value = $true })
          SendBatch $c 'digital' @(@{ join = $j; value = $false }); $null = ProgramLogSettle 300 2500
        }
      }
      Say "  $(if ($c) { $c } else { 'device' }) done"
    }
    Save 'feedback.json' $feedback.ToArray()
  }
}
finally {
  try { Send 'bye'; Start-Sleep 1; if (-not $con.HasExited) { $con.Kill() } } catch { }
  Unregister-Event -SourceIdentifier $sub.Name -ErrorAction SilentlyContinue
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
$fbNone = @(foreach ($ck in $tested.Keys) {
  $o = [ordered]@{ component = $(if ($ck) { $ck } else { $null }) }
  foreach ($kind in 'digital', 'analog', 'serial') {
    $o[$kind] = @($tested[$ck][$kind].Keys | Where-Object { -not $fromDevice.Contains(($(if ($ck) { "$ck." } else { '' })) + "$($kind.Substring(0,1))$_") } | Sort-Object)
  }
  $o
})
# Which SDK component each CIP component path is, from the properties seen on it in both directions.
$compNames = [ordered]@{}
foreach ($t in $toDevice.Values) { if ($t.join -match '^(.+)\.[das]\d+$' -and $t.property -match '^(.+)\.[^.]+$') { $compNames[$matches[1]] = $null } }
foreach ($t in $toDevice.Values) { if ($t.join -match '^(.+)\.[das]\d+$') { $cp = $matches[1]; if ($t.property -match '^(.+)\.[^.]+$' -and -not $compNames[$cp]) { $compNames[$cp] = $matches[1] } } }
foreach ($fd in $fromDevice.Values) { if ($fd.component -and -not $compNames[$fd.component] -and $fd.properties[0] -match '^(.+)\.[^.]+$') { $compNames[$fd.component] = $matches[1] } }
$unknown = @($all | Where-Object { $_.direction -eq 'from-processor' -and -not $_.join -and -not $commandSeqs.ContainsKey([string]$_.seq) } | ForEach-Object { [ordered]@{ seq = $_.seq; time = $_.time; frame = $_.frameType; hex = $_.hex } })

$joinmap = [ordered]@{
  schema = 1
  generated = (Get-Date).ToString('o')
  device = [ordered]@{ class = $Class; ipId = $IpId; slot = $Slot }
  processor = [ordered]@{ address = $Processor; version = $verLine }
  openvp = $OpenVp
  signOn = [ordered]@{ used = $probe.signOn; connectResult = $probe.connectResult; tried = $signOnTried }
  tested = [ordered]@{ commands = $commands.Count; feedback = $feedback.Count; digital = $Digital; analog = $Analog; serial = $Serial }
  toDevice = @($toDevice.Values)
  toDeviceRaw = $toDeviceRaw.ToArray()
  toDeviceNone = $none
  components = $compNames
  fromDevice = @($fromDevice.Values | Sort-Object @{ e = { "$($_.component)" } }, @{ e = { switch ($_.kind) { 'digital' { 0 } 'analog' { 1 } default { 2 } } } }, @{ e = { $_.number } })
  fromDeviceNone = $fbNone
  unknownFrames = $unknown
}
$jm = Join-Path $OutDir 'joinmap.json'
[IO.File]::WriteAllText($jm, (ConvertTo-Json -InputObject $joinmap -Depth 10), (New-Object Text.UTF8Encoding $false))
& (Join-Path $here 'New-CipProbeReport.ps1') -JoinMap $jm
Say ("done in {0:N0} min: {1} to-device joins, {2} raw frames, {3} feedback joins, {4} unknown frames -> {5}" -f ((Get-Date) - $started).TotalMinutes, $joinmap.toDevice.Count, $toDeviceRaw.Count, $joinmap.fromDevice.Count, $unknown.Count, $OutDir)
