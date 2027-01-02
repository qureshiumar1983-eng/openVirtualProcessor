<#
.SYNOPSIS
  Writes report.md next to a joinmap.json made by Invoke-CipProbeSweep.ps1. Safe to re-run.
#>
param([Parameter(Mandatory)][string]$JoinMap)
$ErrorActionPreference = 'Stop'
$m = Get-Content $JoinMap -Raw -Encoding UTF8 | ConvertFrom-Json
$arrow = [string][char]0x2192
$sb = New-Object Text.StringBuilder
function L([string]$s = '') { [void]$sb.AppendLine($s) }
function Ranges($nums) {
  $n = @($nums | Sort-Object -Unique); if (-not $n.Count) { return '(none)' }
  $out = @(); $a = $n[0]; $b = $n[0]
  foreach ($x in @($n[1..($n.Count)]) + @($null)) { if ($null -ne $x -and $x -eq $b + 1) { $b = $x } else { $out += $(if ($a -eq $b) { "$a" } else { "$a-$b" }); if ($null -ne $x) { $a = $x; $b = $x } } }
  $out -join ', '
}
function Cell($v) { if ($null -eq $v -or "$v" -eq '') { '(empty)' } else { ("$v" -replace '\|', '\|') } }

L "# $($m.device.class) join map (CIP probe sweep)"
L
L "Generated $($m.generated) from ``joinmap.json``. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API."
L
L '| | |'; L '|---|---|'
L "| Device class | ``$($m.device.class)`` at IP ID $($m.device.ipId), slot $($m.device.slot) |"
if (@($m.device.cards | Where-Object { $_ }).Count) { L "| Cards | $(@($m.device.cards) -join ', ') |" }
if ($m.device.sample) { L "| Tested | The first $($m.device.sample) and the last of each set of inputs, outputs or ports |" }
# The model and firmware only: the full text has the processor's serial number and MAC address.
$pv = [regex]::Match([string]$m.processor.version, '^(\S+).*?\[(v[\d.]+)')
L "| Processor | $($pv.Groups[1].Value), $($pv.Groups[2].Value) |"
L "| Sign-on | $($m.signOn.used) ($($m.signOn.connectResult)); tried: $((@($m.signOn.tried) | ForEach-Object { "$($_.form) = $($_.state)" }) -join ', ') |"
L "| Tests | $($m.tested.commands) commands, $($m.tested.feedback) feedback observations |"
L
if ($m.components -and @($m.components.PSObject.Properties).Count) {
  L '## Components'
  L
  L 'A component''s joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).'
  L
  L '| Path | Component in the SDK |'; L '|---|---|'
  foreach ($p in $m.components.PSObject.Properties) { L "| $($p.Name) | $(if ($p.Value) { [string][char]96 + $p.Value + [string][char]96 } else { '?' }) |" }
}
L
L "## Processor $arrow device"
L
L "| Property | Join | Type | Set in program $arrow on the wire |"; L '|---|---|---|---|'
foreach ($t in @($m.toDevice)) {
  $vals = @($t.values | ForEach-Object { "$(Cell $_.set) $arrow $(Cell $_.wire)" } | Select-Object -Unique)
  if ($t.kind -eq 'digital' -and -not @($t.values | Where-Object { $_.set })) { $vals = @("call $arrow " + ((@($t.values | ForEach-Object { "$($_.wire)".ToLower() }) | Select-Object -Unique) -join ', ')) }
  L "| ``$($t.property)`` | $($t.join) | $($t.kind) | $($vals -join '; ') |"
}
L
L '### Frames the probe did not decode'
L
if (@($m.toDeviceRaw).Count) { L '| Property | Set | Frame | Hex |'; L '|---|---|---|---|'; foreach ($r in @($m.toDeviceRaw)) { L "| ``$($r.property)`` | $(Cell $r.set) | 0x$($r.frame) | ``$($r.hex)`` |" } } else { L '(none)' }
L
L '### Set in the program, nothing on the wire'
L
if (-not @($m.toDeviceNone).Count) { L '(none)' }
foreach ($n in @($m.toDeviceNone)) { L ("- ``$($n.property)``" + $(if ($n.note) { ": $($n.note)" } else { '' })) }
L
L "## Device $arrow processor"
L
L "| Join | Type | Property that changed in the program |"; L '|---|---|---|'
$tick = [string][char]96
foreach ($f in @($m.fromDevice)) { $props = (@($f.properties) | ForEach-Object { $tick + $_ + $tick }) -join ', '; L "| $($f.join) | $($f.kind) | $props |" }
L
if (@($m.fromDeviceRoutes | Where-Object { $_ }).Count) {
  L '### Routes'
  L
  L 'An input number sent on the join, and the input the output then read.'
  L
  L '| Join | Sent, then what the program read |'; L '|---|---|'
  foreach ($f in @($m.fromDeviceRoutes)) { L "| $($f.join) | $((@($f.values) | ForEach-Object { "$($_.sent): $tick$($_.property)$tick = $($_.reads)" }) -join '; ') |" }
  L
}
L 'Sent with no property change in the program:'
L
foreach ($n in @($m.fromDeviceNone)) {
  $who = if ($n.component) { $n.component } else { 'device' }
  L "- $who digital: $(Ranges $n.digital); analog: $(Ranges $n.analog); serial: $(Ranges $n.serial)"
}
L
L '## Unknown frames not caused by a command'
L
if (@($m.unknownFrames).Count) { L '| Seq | Frame | Hex |'; L '|---|---|---|'; foreach ($u in @($m.unknownFrames)) { L "| $($u.seq) | 0x$($u.frame) | ``$($u.hex)`` |" } } else { L '(none)' }
$out = Join-Path (Split-Path -Parent $JoinMap) 'report.md'
[IO.File]::WriteAllText($out, $sb.ToString().Replace("`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
Write-Host "report: $out"
