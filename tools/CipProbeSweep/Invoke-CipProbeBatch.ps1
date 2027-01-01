<#
.SYNOPSIS
  Maps a list of Crestron devices one after another with Invoke-CipProbeSweep.ps1, unattended.

.DESCRIPTION
  1. Check: signs on as every device in devices.json and lists what it has. A device the processor refuses shows up here,
     in a minute or two, not in the middle of the night.
  2. Sweep: maps each device that passed. One that fails is noted, the rest go on, and the failed ones get one more try.

  Everything goes in one folder, runs\batch-<date>: batch.json (where it is), summary.md (to read) and a folder per device.
  -Continue picks up the newest batch where it stopped.

  The program in the slot is replaced. Use a test processor, not a live system.

.EXAMPLE
  .\Invoke-CipProbeBatch.ps1 -Processor 192.168.2.168 -CheckOnly

.EXAMPLE
  .\Invoke-CipProbeBatch.ps1 -Processor 192.168.2.168 -Continue -StopAt 07:00

.EXAMPLE
  .\Invoke-CipProbeBatch.ps1 -Processor 192.168.2.168 -Only Am3200,HdPs622
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$Processor,
  [string]$Devices,
  [string[]]$Only,          # classes from the list, by default all
  [switch]$CheckOnly,
  [switch]$Continue,        # go on with the newest batch folder
  [string]$StopAt,          # HH:mm: start no new device after this time
  [string]$IrFile,          # any Crestron .ir driver, for the devices with IR ports
  [string]$IpId = '11',
  [int]$Slot = 1,
  [pscredential]$Credential,
  [string]$HostKey,
  [string]$OpenVp = 'http://localhost:8080',
  [string]$ApiKey,
  [switch]$Yes,             # don't ask before replacing the slot's program
  [switch]$SkipBuild,
  [string]$OutDir
)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$sweep = Join-Path $here 'Invoke-CipProbeSweep.ps1'
$runs = Join-Path $here 'runs'
if (-not $Devices) { $Devices = Join-Path $here 'devices.json' }
$utf8 = New-Object Text.UTF8Encoding $false

# ---- what could stop it later, checked now --------------------------------------------------------------------------
foreach ($t in 'plink', 'pscp', 'psftp') { if (-not (Get-Command $t -ErrorAction SilentlyContinue)) { throw "$t (PuTTY) is not on PATH" } }
$stop = $null
if ($StopAt) { $stop = [datetime]::ParseExact($StopAt, 'HH:mm', [Globalization.CultureInfo]::InvariantCulture); if ($stop -le (Get-Date)) { $stop = $stop.AddDays(1) } }
if ($IrFile) { $IrFile = (Resolve-Path $IrFile).Path }
$headers = @{}; if ($ApiKey) { $headers['X-OpenVP-Key'] = $ApiKey }
try { $null = Invoke-RestMethod -Uri "$OpenVp/api/cip-probes" -Headers $headers } catch { throw "OpenVP doesn't answer at $OpenVp ($($_.Exception.Message)). Start it, or give its address with -OpenVp." }
$parsed = Get-Content $Devices -Raw -Encoding UTF8 | ConvertFrom-Json   # its own line: Windows PowerShell passes a JSON array on as one object
$list = @($parsed | ForEach-Object { $_ })
if ($Only) {
  $missing = @($Only | Where-Object { @($list | ForEach-Object { $_.class }) -notcontains $_ })
  if ($missing.Count) { throw "not in $Devices`: $($missing -join ', ')" }
  $list = @($list | Where-Object { $Only -contains $_.class })
}
if (-not $Yes) {
  $ok = Read-Host "This replaces the program in slot $Slot of $Processor. Go on? (y/n)"
  if ($ok -ne 'y') { return }
}
if (-not $Credential) { $Credential = Get-Credential -Message "SSH login for $Processor" }
$user = $Credential.UserName; $pw = $Credential.GetNetworkCredential().Password
if (-not $HostKey) {
  $said = (cmd /c "echo n| plink -ssh -l $user -pw `"$pw`" $Processor exit 2>&1") -join "`n"
  if ($said -notmatch '(SHA256:[A-Za-z0-9+/=]+)') { throw "Could not read the SSH host key of $Processor`n$said" }
  $HostKey = $matches[1]
  $ok = Read-Host "Host key of $Processor is $HostKey. Trust it for this batch? (y/n)"
  if ($ok -ne 'y') { throw 'Host key not trusted' }
}
function ProcessorAnswers {
  $ErrorActionPreference = 'Continue'
  $o = (& plink -batch -ssh -hostkey $HostKey -l $user -pw $pw $Processor ver 2>&1 | ForEach-Object { "$_" }) -join ' '
  $o -match 'Cntrl Eng|\[v\d'
}
if (-not (ProcessorAnswers)) { throw "$Processor doesn't answer over SSH, or the login is wrong" }

# ---- folder and state -----------------------------------------------------------------------------------------------
if (-not $OutDir) {
  if ($Continue) {
    $newest = @(Get-ChildItem $runs -Directory -Filter 'batch-*' -ErrorAction SilentlyContinue | Sort-Object Name)[-1]
    if (-not $newest) { throw 'there is no earlier batch to continue' }
    $OutDir = $newest.FullName
  } else { $OutDir = Join-Path $runs ('batch-' + (Get-Date).ToString('yyyyMMdd-HHmmss')) }
}
New-Item -ItemType Directory -Force $OutDir | Out-Null
$stateFile = Join-Path $OutDir 'batch.json'
$state = [ordered]@{}
if (Test-Path $stateFile) {
  $old = Get-Content $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json
  foreach ($p in $old.PSObject.Properties) { $h = [ordered]@{}; foreach ($q in $p.Value.PSObject.Properties) { $h[$q.Name] = $q.Value }; $state[$p.Name] = $h }
}
foreach ($d in $list) { if (-not $state.Contains($d.class)) { $state[$d.class] = [ordered]@{ name = $d.name; check = 'not run'; tests = 0; checkError = ''; sweep = 'not run'; minutes = 0; toDevice = 0; fromDevice = 0; routes = 0; sweepError = ''; folder = '' } } }

function Say([string]$m) { $line = (Get-Date).ToString('HH:mm:ss') + ' ' + $m; Write-Host $line -ForegroundColor Cyan; Add-Content -Path (Join-Path $OutDir 'batch.log') -Value $line -Encoding UTF8 }
# A run whose probe lost its connection, made before the sweep could sign on again, looks done but is not: map it again.
foreach ($k in @($state.Keys)) {
  $s = $state[$k]; if ($s.sweep -ne 'done') { continue }
  $log = Join-Path (Join-Path (Join-Path $OutDir $s.folder) 'raw') 'session.txt'
  if ((Test-Path $log) -and (Select-String -Path $log -Pattern '(409) Conflict' -SimpleMatch -Quiet)) { $s.sweep = 'failed'; $s.sweepError = 'the probe lost its connection part way' }
}
function SaveState {
  [IO.File]::WriteAllText($stateFile, (ConvertTo-Json -InputObject $state -Depth 5), $utf8)
  $l = New-Object Collections.Generic.List[string]
  $l.Add('# CIP probe batch'); $l.Add(''); $l.Add("Processor $Processor, slot $Slot. Updated $((Get-Date).ToString('yyyy-MM-dd HH:mm'))."); $l.Add('')
  $l.Add('| Device | Class | Sign-on check | Sweep | Minutes | Joins to device | Joins from device | Route joins | Result |'); $l.Add('|---|---|---|---|---|---|---|---|---|')
  foreach ($k in $state.Keys) {
    $s = $state[$k]; $why = "$($s.checkError)$($s.sweepError)" -replace '\s+', ' ' -replace '\|', '\|'
    $where = if ($s.sweep -eq 'done') { "[report]($($s.folder)/report.md)" } else { $why }
    $l.Add("| $($s.name) | ``$k`` | $($s.check)$(if ($s.check -eq 'ok') { ", $($s.tests) tests" }) | $($s.sweep) | $($s.minutes) | $($s.toDevice) | $($s.fromDevice) | $($s.routes) | $where |")
  }
  [IO.File]::WriteAllText((Join-Path $OutDir 'summary.md'), (($l -join "`n") + "`n"), $utf8)
}
SaveState

function SweepArgs($d, [string]$folder) {
  $a = @{ Processor = $Processor; Class = $d.class; IpId = $IpId; Slot = $Slot; Credential = $Credential; HostKey = $HostKey; OpenVp = $OpenVp; SkipBuild = $true; OutDir = $folder }
  if ($ApiKey) { $a.ApiKey = $ApiKey }
  if ($d.depth) { $a.Depth = [int]$d.depth }
  if ($d.sample) { $a.Sample = [int]$d.sample }
  if ($d.cards) { $a.Cards = [string[]]@($d.cards) }
  if ($d.ir -and $IrFile) { $a.IrFile = $IrFile }
  $a
}
# After a failure: is it this device, or is the processor gone? Give it ten minutes to come back.
function WaitForProcessor {
  for ($i = 0; $i -lt 20; $i++) { if (ProcessorAnswers) { return $true }; if ($i -eq 0) { Say "  $Processor doesn't answer: waiting up to 10 minutes" }; Start-Sleep 30 }
  $false
}
function TimeIsUp { $stop -and (Get-Date) -ge $stop }

# Windows would otherwise sleep in the middle of the night. This lasts until this window closes or the batch ends.
$awake = $null
if ($env:OS -eq 'Windows_NT') {
  try { $awake = Add-Type -Name Power -Namespace OpenVpSweep -PassThru -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);'; $null = $awake::SetThreadExecutionState([uint32]2147483649) }
  catch { Say "could not keep Windows awake: $($_.Exception.Message)" }
}

$gone = $false
try {
  if (-not $SkipBuild) {
    Say 'building ProbeTestProgram'
    $ErrorActionPreference = 'Continue'; $b = & dotnet build (Join-Path $here 'ProbeTestProgram') -c Release -nologo -v q 2>&1; $code = $LASTEXITCODE; $ErrorActionPreference = 'Stop'
    if ($code -ne 0) { $b | Out-File (Join-Path $OutDir 'build.txt'); throw "build failed: see $(Join-Path $OutDir 'build.txt')" }
  }

  # ---- check ----------------------------------------------------------------------------------------------------------
  $todo = @($list | Where-Object { $state[$_.class].check -ne 'ok' })
  if ($todo.Count) { Say "checking $($todo.Count) devices" }
  foreach ($d in $todo) {
    if (TimeIsUp) { Say "it is past ${StopAt}: stopping"; break }
    $s = $state[$d.class]; Say "check $($d.name) ($($d.class))"
    $folder = "check-$($d.class)"; $s.checkError = ''
    try {
      $a = SweepArgs $d (Join-Path $OutDir $folder); & $sweep @a -CheckOnly
      $c = Get-Content (Join-Path (Join-Path $OutDir $folder) 'check.json') -Raw -Encoding UTF8 | ConvertFrom-Json
      $s.tests = $c.tests; $s.check = $(if ($c.tests -gt 0) { 'ok' } else { 'nothing to test' })
    } catch { $s.check = 'failed'; $s.checkError = $_.Exception.Message; Say "  failed: $($s.checkError)" }
    SaveState
    if ($s.check -eq 'failed' -and -not (WaitForProcessor)) { $s.check = 'not run'; SaveState; $gone = $true; break }
  }
  $good = @($list | Where-Object { $state[$_.class].check -eq 'ok' })
  Say "$($good.Count) of $($list.Count) devices signed on"

  # ---- sweep ----------------------------------------------------------------------------------------------------------
  if (-not $CheckOnly -and -not $gone) {
    foreach ($round in 1, 2) {
      $todo = @($good | Where-Object { $state[$_.class].sweep -ne 'done' })
      if (-not $todo.Count) { break }
      if ($round -eq 2) { Say "trying the $($todo.Count) that failed once more" }
      foreach ($d in $todo) {
        if (TimeIsUp) { break }
        $s = $state[$d.class]; $t0 = Get-Date
        $folder = "$($d.class)-$($t0.ToString('yyyyMMdd-HHmmss'))"
        Say "sweep $($d.name) ($($d.class)), about $($s.tests) command tests"
        $s.sweep = 'running'; $s.sweepError = ''; $s.folder = $folder; SaveState
        try {
          $a = SweepArgs $d (Join-Path $OutDir $folder); & $sweep @a
          $m = Get-Content (Join-Path (Join-Path $OutDir $folder) 'joinmap.json') -Raw -Encoding UTF8 | ConvertFrom-Json
          $s.toDevice = @($m.toDevice | Where-Object { $_ }).Count; $s.fromDevice = @($m.fromDevice | Where-Object { $_ }).Count; $s.routes = @($m.fromDeviceRoutes | Where-Object { $_ }).Count
          $s.sweep = 'done'
        } catch { $s.sweep = 'failed'; $s.sweepError = $_.Exception.Message; Say "  failed: $($s.sweepError)" }
        $s.minutes = [math]::Round(((Get-Date) - $t0).TotalMinutes); SaveState
        if ($s.sweep -eq 'failed' -and -not (WaitForProcessor)) { $gone = $true; break }
      }
      if ($gone -or (TimeIsUp)) { break }
    }
    if (TimeIsUp) { Say "it is past ${StopAt}: stopping here" }
  }
}
finally {
  SaveState
  if ($awake) { $null = $awake::SetThreadExecutionState([uint32]2147483648) }
}
if ($gone) { Say "$Processor stopped answering. Bring it back and run this again with -Continue." }
$left = @($list | Where-Object { $state[$_.class].check -eq 'ok' -and $state[$_.class].sweep -ne 'done' }).Count
Say "$(@($list | Where-Object { $state[$_.class].sweep -eq 'done' }).Count) mapped, $left left to map. Read $(Join-Path $OutDir 'summary.md')"
if ($left) { Say 'To go on: the same command with -Continue' }
