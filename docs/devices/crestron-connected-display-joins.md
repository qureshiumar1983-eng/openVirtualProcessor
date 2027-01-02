# CrestronConnectedDisplayV2 join map (CIP probe sweep)

Generated 2027-01-01T17:44:32.7050686-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `CrestronConnectedDisplayV2` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 72 commands, 243 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c01 | `Power` |
| c03 | `Audio` |
| c04 | `Messaging` |
| c06 | `DeviceInformation` |
| c02.c01 | `Video.Source` |
| c02.c02 | `Video.ImageControl` |
| c02.c03 | `Video.ImageConfiguration` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Power.PowerOn` | c01.d1 | digital | call → true, false |
| `Power.PowerOff` | c01.d2 | digital | call → true, false |
| `Audio.VolumeUp` | c03.d1 | digital | true → true; false → false |
| `Audio.VolumeDown` | c03.d2 | digital | true → true; false → false |
| `Audio.Volume` | c03.a1 | analog | 1003 → 1003; 7 → 7 |
| `Audio.MuteOn` | c03.d3 | digital | call → true, false |
| `Audio.MuteOff` | c03.d4 | digital | call → true, false |
| `Audio.MuteToggle` | c03.d5 | digital | call → true, false |
| `Messaging.EmergencyAlertCode` | c04.a1 | analog | None → 0; General → 1; Building → 2; Environmental → 3; Fire → 4; Medical → 5; Police → 6; Safety → 7; Weather → 8 |
| `Messaging.HelpMessage` | c04.s1 | serial | s5-test → s5-test; s5-other → s5-other |
| `Messaging.EmergencyMessage` | c04.s3 | serial | s6-test → s6-test; s6-other → s6-other |
| `DeviceInformation.ProjectorName` | c06.s1 | serial | s7-test → s7-test; s7-other → s7-other |
| `DeviceInformation.AssignedToName` | c06.s2 | serial | s8-test → s8-test; s8-other → s8-other |
| `DeviceInformation.Location` | c06.s3 | serial | s9-test → s9-test; s9-other → s9-other |
| `DeviceInformation.ProjectorPosition` | c06.s4 | serial | s10-test → s10-test; s10-other → s10-other |
| `DeviceInformation.RoomName` | c06.s5 | serial | s11-test → s11-test; s11-other → s11-other |
| `Video.Source.SourceSelect` | c02.c01.a2 | analog | 1012 → 1012; 7 → 7 |
| `Video.ImageControl.ImageMuteOn` | c02.c02.d2 | digital | call → true, false |
| `Video.ImageControl.ImageMuteOff` | c02.c02.d3 | digital | call → true, false |
| `Video.ImageControl.FreezeOn` | c02.c02.d5 | digital | call → true, false |
| `Video.ImageControl.FreezeOff` | c02.c02.d6 | digital | call → true, false |
| `Video.ImageControl.AvMuteOn` | c02.c02.d8 | digital | call → true, false |
| `Video.ImageControl.AvMuteOff` | c02.c02.d9 | digital | call → true, false |
| `Video.ImageConfiguration.ColorPlus` | c02.c03.d1 | digital | true → true; false → false |
| `Video.ImageConfiguration.ColorMinus` | c02.c03.d2 | digital | true → true; false → false |
| `Video.ImageConfiguration.BrightnessPlus` | c02.c03.d3 | digital | true → true; false → false |
| `Video.ImageConfiguration.BrightnessMinus` | c02.c03.d4 | digital | true → true; false → false |
| `Video.ImageConfiguration.ContrastPlus` | c02.c03.d5 | digital | true → true; false → false |
| `Video.ImageConfiguration.ContrastMinus` | c02.c03.d6 | digital | true → true; false → false |
| `Video.ImageConfiguration.SharpnessPlus` | c02.c03.d7 | digital | true → true; false → false |
| `Video.ImageConfiguration.SharpnessMinus` | c02.c03.d8 | digital | true → true; false → false |
| `Video.ImageConfiguration.BacklightPlus` | c02.c03.d10 | digital | true → true; false → false |
| `Video.ImageConfiguration.BacklightMinus` | c02.c03.d11 | digital | true → true; false → false |
| `Video.ImageConfiguration.ColorLevel` | c02.c03.a1 | analog | 1023 → 1023; 7 → 7 |
| `Video.ImageConfiguration.BrightnessLevel` | c02.c03.a2 | analog | 1024 → 1024; 7 → 7 |
| `Video.ImageConfiguration.ContrastLevel` | c02.c03.a3 | analog | 1025 → 1025; 7 → 7 |
| `Video.ImageConfiguration.SharpnessLevel` | c02.c03.a4 | analog | 1026 → 1026; 7 → 7 |
| `Video.ImageConfiguration.BacklightLevel` | c02.c03.a5 | analog | 1027 → 1027; 7 → 7 |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

(none)

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| c01.d1 | digital | `Power.PowerOnFeedback` |
| c01.d2 | digital | `Power.PowerOffFeedback` |
| c02.c01.a1 | analog | `Video.Source.SourceCountFeedback` |
| c02.c01.a2 | analog | `Video.Source.SourceSelectFeedback` |
| c02.c01.s1 | serial | `Video.Source.CurrentSourceFeedback` |
| c02.c01.s10 | serial | `Video.Source.SourceTypeFeedback[1]` |
| c02.c01.s11 | serial | `Video.Source.SourceTypeFeedback[2]` |
| c02.c01.s12 | serial | `Video.Source.SourceTypeFeedback[3]` |
| c02.c01.s13 | serial | `Video.Source.SourceTypeFeedback[4]` |
| c02.c01.s14 | serial | `Video.Source.SourceTypeFeedback[5]` |
| c02.c01.s15 | serial | `Video.Source.SourceTypeFeedback[6]` |
| c02.c01.s16 | serial | `Video.Source.SourceTypeFeedback[7]` |
| c02.c01.s17 | serial | `Video.Source.SourceTypeFeedback[8]` |
| c02.c01.s18 | serial | `Video.Source.SourceTypeFeedback[9]` |
| c02.c01.s19 | serial | `Video.Source.SourceTypeFeedback[10]` |
| c02.c01.s20 | serial | `Video.Source.SourceTypeFeedback[11]` |
| c02.c01.s21 | serial | `Video.Source.SourceTypeFeedback[12]` |
| c02.c01.s22 | serial | `Video.Source.SourceTypeFeedback[13]` |
| c02.c01.s23 | serial | `Video.Source.SourceTypeFeedback[14]` |
| c02.c01.s24 | serial | `Video.Source.SourceTypeFeedback[15]` |
| c02.c01.s25 | serial | `Video.Source.SourceTypeFeedback[16]` |
| c02.c01.s26 | serial | `Video.Source.SourceTypeFeedback[17]` |
| c02.c01.s27 | serial | `Video.Source.SourceTypeFeedback[18]` |
| c02.c01.s28 | serial | `Video.Source.SourceTypeFeedback[19]` |
| c02.c01.s29 | serial | `Video.Source.SourceTypeFeedback[20]` |
| c02.c02.d1 | digital | `Video.ImageControl.ImageMuteSupportedFeedback` |
| c02.c02.d2 | digital | `Video.ImageControl.ImageMuteOnFeedback` |
| c02.c02.d3 | digital | `Video.ImageControl.ImageMuteOffFeedback` |
| c02.c02.d4 | digital | `Video.ImageControl.FreezeSupportedFeedback` |
| c02.c02.d5 | digital | `Video.ImageControl.FreezeOnFeedback` |
| c02.c02.d6 | digital | `Video.ImageControl.FreezeOffFeedback` |
| c02.c02.d7 | digital | `Video.ImageControl.AvMuteSupportedFeedback` |
| c02.c02.d8 | digital | `Video.ImageControl.AvMuteOnFeedback` |
| c02.c02.d9 | digital | `Video.ImageControl.AvMuteOffFeedback` |
| c02.c03.d9 | digital | `Video.ImageConfiguration.BacklightSupportedFeedback` |
| c02.c03.a1 | analog | `Video.ImageConfiguration.ColorLevelFeedback` |
| c02.c03.a2 | analog | `Video.ImageConfiguration.BrightnessLevelFeedback` |
| c02.c03.a3 | analog | `Video.ImageConfiguration.ContrastLevelFeedback` |
| c02.c03.a4 | analog | `Video.ImageConfiguration.SharpnessLevelFeedback` |
| c02.c03.a5 | analog | `Video.ImageConfiguration.BacklightLevelFeedback` |
| c03.d3 | digital | `Audio.MuteOnFeedback` |
| c03.d4 | digital | `Audio.MuteOffFeedback` |
| c03.a1 | analog | `Audio.VolumeFeedback` |
| c04.d1 | digital | `Messaging.EmergencySupportedMessageFeedback` |
| c04.a1 | analog | `Messaging.EmergencyAlertCodeReceivedFeedback` |
| c04.s1 | serial | `Messaging.HelpMessageReceivedFeedback` |
| c04.s3 | serial | `Messaging.EmergencyMessageReceivedFeedback` |
| c06.d1 | digital | `DeviceInformation.UpdateAvailableFeedback` |
| c06.a1 | analog | `DeviceInformation.TemperatureFeedback` |
| c06.s1 | serial | `DeviceInformation.ProjectorNameFeedback` |
| c06.s2 | serial | `DeviceInformation.AssignedToNameFeedback` |
| c06.s3 | serial | `DeviceInformation.LocationFeedback` |
| c06.s4 | serial | `DeviceInformation.ProjectorPositionFeedback` |
| c06.s5 | serial | `DeviceInformation.RoomNameFeedback` |
| c06.s10 | serial | `DeviceInformation.StatusMessageFeedback` |
| c06.s15 | serial | `DeviceInformation.FirmwareVersionFeedback` |
| c06.s16 | serial | `DeviceInformation.CrestronVersionFeedback` |
| c06.s25 | serial | `DeviceInformation.DeviceIdStringFeedback` |
| c06.s26 | serial | `DeviceInformation.ResolutionFeedback` |
| c06.s27 | serial | `DeviceInformation.PresetModeFeedback` |

Sent with no property change in the program:

- device digital: (none); analog: 1-120, 200-220; serial: 1-120
- c01 digital: 3-16; analog: 1-120; serial: 1-120
- c03 digital: 1-2, 5-16; analog: 2-120; serial: 1-120
- c04 digital: 2-16; analog: 2-120; serial: 2, 4-120
- c06 digital: 2-16; analog: 2-120; serial: 6-9, 11-14, 17-24, 28-120
- c02.c01 digital: (none); analog: 3-120; serial: 2-9, 30-120
- c02.c02 digital: 10-16; analog: 1-120; serial: 1-120
- c02.c03 digital: 1-8, 10-16; analog: 6-120; serial: 1-120

## Unknown frames not caused by a command

(none)
