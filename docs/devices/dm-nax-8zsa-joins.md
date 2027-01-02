# DmNax8Zsa join map (CIP probe sweep)

Generated 2027-01-01T05:59:33.1083381-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmNax8Zsa` at IP ID 11, slot 1 |
| Tested | The first 2 and the last of each set of inputs, outputs or ports |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 480 commands, 1275 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c06.c01 | `Zones[1]` |
| c06.c02 | `Zones[2]` |
| c06.c08 | `Zones[8]` |
| c07 | `Nax` |
| c05.c01.c01 | `Players.TransportControls[1]` |
| c05.c02.c01 | `Players.TransportControls[2]` |
| c05.c08.c01 | `Players.TransportControls[8]` |
| c09 | `Trigger.Triggers[1]` |
| c0A.c01 | `Chimes.Chimes[1]` |
| c03 | `Naming.Sources[1]` |
| c04 | `Sources.Sources[1]` |
| c07.c01.c01 | `Nax.Tx[1]` |
| c07.c01.c02 | `Nax.Tx[2]` |
| c07.c01.c18 | `Nax.Tx[24]` |
| c07.c02.c01 | `Nax.Rx[1]` |
| c07.c02.c02 | `Nax.Rx[2]` |
| c07.c02.c08 | `Nax.Rx[8]` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Zones[1].ChimeVolume` | c06.c01.a28 | analog | 1001 → 1001; 7 → 7 |
| `Zones[1].ZoneConfiguration` | c06.c01.a50 | analog | Standard → 0; Bridged → 1; Bridged2p1 → 2; BridgedSub2p1 → 3; BridgedMono → 4 |
| `Zones[1].CastingName` | c06.c01.s6 | serial | s3-test → s3-test; s3-other → s3-other |
| `Zones[1].OutputBus` | c06.c01.a40 | analog | 1004 → 1004; 7 → 7 |
| `Zones[1].Volume` | c06.c01.a1 | analog | 1006 → 1006; 7 → 7 |
| `Zones[1].MinVolume` | c06.c01.a5 | analog | 1007 → 1007; 7 → 7 |
| `Zones[1].MaxVolume` | c06.c01.a6 | analog | 1008 → 1008; 7 → 7 |
| `Zones[1].StartupVolume` | c06.c01.a7 | analog | 1009 → 1009; 7 → 7 |
| `Zones[1].Bass` | c06.c01.a10 | analog | 1010 → 1010; 7 → 7 |
| `Zones[1].Treble` | c06.c01.a11 | analog | 1011 → 1011; 7 → 7 |
| `Zones[1].Balance` | c06.c01.a12 | analog | 1012 → 1012; 7 → 7 |
| `Zones[1].ToneProfile` | c06.c01.a15 | analog | Off → 0; Classical → 1; Jazz → 2; Pop → 3; Rock → 4; SpokenWord → 5 |
| `Zones[1].NightMode` | c06.c01.a16 | analog | Off → 0; Low → 1; Medium → 2; High → 3 |
| `Zones[1].OutputBusVolumeOffset` | c06.c01.a17 | analog | 1016 → 1016; 7 → 7 |
| `Zones[1].DoNotDisturbOn` | c06.c01.d10 | digital | call → true, false |
| `Zones[1].DoNotDisturbOff` | c06.c01.d11 | digital | call → true, false |
| `Zones[1].DuckingOn` | c06.c01.d14 | digital | call → true, false |
| `Zones[1].DuckingOff` | c06.c01.d15 | digital | call → true, false |
| `Zones[1].ZoneAmplifierEnable` | c06.c01.d18 | digital | call → true, false |
| `Zones[1].ZoneAmplifierDisable` | c06.c01.d19 | digital | call → true, false |
| `Zones[1].AirPlayEnable` | c06.c01.d90 | digital | call → true, false |
| `Zones[1].AirPlayDisable` | c06.c01.d91 | digital | call → true, false |
| `Zones[1].EnableSpotifyConnect` | c06.c01.d100 | digital | call → true, false |
| `Zones[1].DisableSpotifyConnect` | c06.c01.d101 | digital | call → true, false |
| `Zones[1].MuteOn` | c06.c01.d4 | digital | call → true, false |
| `Zones[1].MuteOff` | c06.c01.d5 | digital | call → true, false |
| `Zones[1].MonoOn` | c06.c01.d6 | digital | call → true, false |
| `Zones[1].MonoOff` | c06.c01.d7 | digital | call → true, false |
| `Zones[1].LoudnessOn` | c06.c01.d8 | digital | call → true, false |
| `Zones[1].LoudnessOff` | c06.c01.d9 | digital | call → true, false |
| `Zones[2].ChimeVolume` | c06.c02.a28 | analog | 1019 → 1019; 7 → 7 |
| `Zones[2].ZoneConfiguration` | c06.c02.a50 | analog | Standard → 0; Bridged → 1; Bridged2p1 → 2; BridgedSub2p1 → 3; BridgedMono → 4 |
| `Zones[2].CastingName` | c06.c02.s6 | serial | s21-test → s21-test; s21-other → s21-other |
| `Zones[2].OutputBus` | c06.c02.a40 | analog | 1022 → 1022; 7 → 7 |
| `Zones[2].Volume` | c06.c02.a1 | analog | 1024 → 1024; 7 → 7 |
| `Zones[2].MinVolume` | c06.c02.a5 | analog | 1025 → 1025; 7 → 7 |
| `Zones[2].MaxVolume` | c06.c02.a6 | analog | 1026 → 1026; 7 → 7 |
| `Zones[2].StartupVolume` | c06.c02.a7 | analog | 1027 → 1027; 7 → 7 |
| `Zones[2].Bass` | c06.c02.a10 | analog | 1028 → 1028; 7 → 7 |
| `Zones[2].Treble` | c06.c02.a11 | analog | 1029 → 1029; 7 → 7 |
| `Zones[2].Balance` | c06.c02.a12 | analog | 1030 → 1030; 7 → 7 |
| `Zones[2].ToneProfile` | c06.c02.a15 | analog | Off → 0; Classical → 1; Jazz → 2; Pop → 3; Rock → 4; SpokenWord → 5 |
| `Zones[2].NightMode` | c06.c02.a16 | analog | Off → 0; Low → 1; Medium → 2; High → 3 |
| `Zones[2].OutputBusVolumeOffset` | c06.c02.a17 | analog | 1034 → 1034; 7 → 7 |
| `Zones[2].DoNotDisturbOn` | c06.c02.d10 | digital | call → true, false |
| `Zones[2].DoNotDisturbOff` | c06.c02.d11 | digital | call → true, false |
| `Zones[2].DuckingOn` | c06.c02.d14 | digital | call → true, false |
| `Zones[2].DuckingOff` | c06.c02.d15 | digital | call → true, false |
| `Zones[2].ZoneAmplifierEnable` | c06.c02.d18 | digital | call → true, false |
| `Zones[2].ZoneAmplifierDisable` | c06.c02.d19 | digital | call → true, false |
| `Zones[2].AirPlayEnable` | c06.c02.d90 | digital | call → true, false |
| `Zones[2].AirPlayDisable` | c06.c02.d91 | digital | call → true, false |
| `Zones[2].EnableSpotifyConnect` | c06.c02.d100 | digital | call → true, false |
| `Zones[2].DisableSpotifyConnect` | c06.c02.d101 | digital | call → true, false |
| `Zones[2].MuteOn` | c06.c02.d4 | digital | call → true, false |
| `Zones[2].MuteOff` | c06.c02.d5 | digital | call → true, false |
| `Zones[2].MonoOn` | c06.c02.d6 | digital | call → true, false |
| `Zones[2].MonoOff` | c06.c02.d7 | digital | call → true, false |
| `Zones[2].LoudnessOn` | c06.c02.d8 | digital | call → true, false |
| `Zones[2].LoudnessOff` | c06.c02.d9 | digital | call → true, false |
| `Zones[8].ChimeVolume` | c06.c08.a28 | analog | 1037 → 1037; 7 → 7 |
| `Zones[8].ZoneConfiguration` | c06.c08.a50 | analog | Standard → 0; Bridged → 1; Bridged2p1 → 2; BridgedSub2p1 → 3; BridgedMono → 4 |
| `Zones[8].CastingName` | c06.c08.s6 | serial | s39-test → s39-test; s39-other → s39-other |
| `Zones[8].OutputBus` | c06.c08.a40 | analog | 1040 → 1040; 7 → 7 |
| `Zones[8].Volume` | c06.c08.a1 | analog | 1042 → 1042; 7 → 7 |
| `Zones[8].MinVolume` | c06.c08.a5 | analog | 1043 → 1043; 7 → 7 |
| `Zones[8].MaxVolume` | c06.c08.a6 | analog | 1044 → 1044; 7 → 7 |
| `Zones[8].StartupVolume` | c06.c08.a7 | analog | 1045 → 1045; 7 → 7 |
| `Zones[8].Bass` | c06.c08.a10 | analog | 1046 → 1046; 7 → 7 |
| `Zones[8].Treble` | c06.c08.a11 | analog | 1047 → 1047; 7 → 7 |
| `Zones[8].Balance` | c06.c08.a12 | analog | 1048 → 1048; 7 → 7 |
| `Zones[8].ToneProfile` | c06.c08.a15 | analog | Off → 0; Classical → 1; Jazz → 2; Pop → 3; Rock → 4; SpokenWord → 5 |
| `Zones[8].NightMode` | c06.c08.a16 | analog | Off → 0; Low → 1; Medium → 2; High → 3 |
| `Zones[8].OutputBusVolumeOffset` | c06.c08.a17 | analog | 1052 → 1052; 7 → 7 |
| `Zones[8].DoNotDisturbOn` | c06.c08.d10 | digital | call → true, false |
| `Zones[8].DoNotDisturbOff` | c06.c08.d11 | digital | call → true, false |
| `Zones[8].DuckingOn` | c06.c08.d14 | digital | call → true, false |
| `Zones[8].DuckingOff` | c06.c08.d15 | digital | call → true, false |
| `Zones[8].ZoneAmplifierEnable` | c06.c08.d18 | digital | call → true, false |
| `Zones[8].ZoneAmplifierDisable` | c06.c08.d19 | digital | call → true, false |
| `Zones[8].AirPlayEnable` | c06.c08.d90 | digital | call → true, false |
| `Zones[8].AirPlayDisable` | c06.c08.d91 | digital | call → true, false |
| `Zones[8].EnableSpotifyConnect` | c06.c08.d100 | digital | call → true, false |
| `Zones[8].DisableSpotifyConnect` | c06.c08.d101 | digital | call → true, false |
| `Zones[8].MuteOn` | c06.c08.d4 | digital | call → true, false |
| `Zones[8].MuteOff` | c06.c08.d5 | digital | call → true, false |
| `Zones[8].MonoOn` | c06.c08.d6 | digital | call → true, false |
| `Zones[8].MonoOff` | c06.c08.d7 | digital | call → true, false |
| `Zones[8].LoudnessOn` | c06.c08.d8 | digital | call → true, false |
| `Zones[8].LoudnessOff` | c06.c08.d9 | digital | call → true, false |
| `Nax.PtpClockPriority` | c07.a105 | analog | 1070 → 1070; 7 → 7 |
| `Nax.SapForceEnable` | c07.d5 | digital | call → true, false |
| `Nax.SapForceDisable` | c07.d10 | digital | call → true, false |
| `Players.TransportControls[1].Rewind` | c05.c01.c01.d16 | digital | true → true; false → false |
| `Players.TransportControls[1].FastForward` | c05.c01.c01.d21 | digital | true → true; false → false |
| `Players.TransportControls[1].StreamProviderIsRoot` | c05.c01.c01.d191 | digital | true → true; false → false |
| `Players.TransportControls[1].IsAutoPlayDisabled` | c05.c01.c01.d216 | digital | true → true; false → false |
| `Players.TransportControls[1].StreamProvider` | c05.c01.c01.a1 | analog | 1076 → 1076; 7 → 7 |
| `Players.TransportControls[1].ShuffleMode` | c05.c01.c01.a21 | analog | Off → 0; Tracks → 1; Albums → 2 |
| `Players.TransportControls[1].RepeatMode` | c05.c01.c01.a22 | analog | Off → 0; Tracks → 1; All → 2 |
| `Players.TransportControls[1].Profile` | c05.c01.c01.a60 | analog | 1079 → 1079; 7 → 7 |
| `Players.TransportControls[1].SetGenericSource` | c05.c01.c01.s50 | serial | s80-test → s80-test; s80-other → s80-other |
| `Players.TransportControls[1].Crpc` | c05.c01.c01.s55 | serial | s81-test → s81-test; s81-other → s81-other |
| `Players.TransportControls[1].PresetSelect` | c05.c01.c01.a65 | analog | 1082 → 1082; 7 → 7 |
| `Players.TransportControls[1].ProfileForPresetSave` | c05.c01.c01.a70 | analog | 1083 → 1083; 7 → 7 |
| `Players.TransportControls[1].Play` | c05.c01.c01.d1 | digital | call → true, false |
| `Players.TransportControls[1].Pause` | c05.c01.c01.d6 | digital | call → true, false |
| `Players.TransportControls[1].Stop` | c05.c01.c01.d11 | digital | call → true, false |
| `Players.TransportControls[1].NextTrack` | c05.c01.c01.d26 | digital | call → true, false |
| `Players.TransportControls[1].PreviousTrack` | c05.c01.c01.d31 | digital | call → true, false |
| `Players.TransportControls[1].CategoryPlus` | c05.c01.c01.d36 | digital | call → true, false |
| `Players.TransportControls[1].CategoryMinus` | c05.c01.c01.d41 | digital | call → true, false |
| `Players.TransportControls[1].RatingPlus` | c05.c01.c01.d162 | digital | call → true, false |
| `Players.TransportControls[1].RatingMinus` | c05.c01.c01.d167 | digital | call → true, false |
| `Players.TransportControls[2].Rewind` | c05.c02.c01.d16 | digital | true → true; false → false |
| `Players.TransportControls[2].FastForward` | c05.c02.c01.d21 | digital | true → true; false → false |
| `Players.TransportControls[2].StreamProviderIsRoot` | c05.c02.c01.d191 | digital | true → true; false → false |
| `Players.TransportControls[2].IsAutoPlayDisabled` | c05.c02.c01.d216 | digital | true → true; false → false |
| `Players.TransportControls[2].StreamProvider` | c05.c02.c01.a1 | analog | 1088 → 1088; 7 → 7 |
| `Players.TransportControls[2].ShuffleMode` | c05.c02.c01.a21 | analog | Off → 0; Tracks → 1; Albums → 2 |
| `Players.TransportControls[2].RepeatMode` | c05.c02.c01.a22 | analog | Off → 0; Tracks → 1; All → 2 |
| `Players.TransportControls[2].Profile` | c05.c02.c01.a60 | analog | 1091 → 1091; 7 → 7 |
| `Players.TransportControls[2].SetGenericSource` | c05.c02.c01.s50 | serial | s92-test → s92-test; s92-other → s92-other |
| `Players.TransportControls[2].Crpc` | c05.c02.c01.s55 | serial | s93-test → s93-test; s93-other → s93-other |
| `Players.TransportControls[2].PresetSelect` | c05.c02.c01.a65 | analog | 1094 → 1094; 7 → 7 |
| `Players.TransportControls[2].ProfileForPresetSave` | c05.c02.c01.a70 | analog | 1095 → 1095; 7 → 7 |
| `Players.TransportControls[2].Play` | c05.c02.c01.d1 | digital | call → true, false |
| `Players.TransportControls[2].Pause` | c05.c02.c01.d6 | digital | call → true, false |
| `Players.TransportControls[2].Stop` | c05.c02.c01.d11 | digital | call → true, false |
| `Players.TransportControls[2].NextTrack` | c05.c02.c01.d26 | digital | call → true, false |
| `Players.TransportControls[2].PreviousTrack` | c05.c02.c01.d31 | digital | call → true, false |
| `Players.TransportControls[2].CategoryPlus` | c05.c02.c01.d36 | digital | call → true, false |
| `Players.TransportControls[2].CategoryMinus` | c05.c02.c01.d41 | digital | call → true, false |
| `Players.TransportControls[2].RatingPlus` | c05.c02.c01.d162 | digital | call → true, false |
| `Players.TransportControls[2].RatingMinus` | c05.c02.c01.d167 | digital | call → true, false |
| `Players.TransportControls[8].Rewind` | c05.c08.c01.d16 | digital | true → true; false → false |
| `Players.TransportControls[8].FastForward` | c05.c08.c01.d21 | digital | true → true; false → false |
| `Players.TransportControls[8].StreamProviderIsRoot` | c05.c08.c01.d191 | digital | true → true; false → false |
| `Players.TransportControls[8].IsAutoPlayDisabled` | c05.c08.c01.d216 | digital | true → true; false → false |
| `Players.TransportControls[8].StreamProvider` | c05.c08.c01.a1 | analog | 1100 → 1100; 7 → 7 |
| `Players.TransportControls[8].ShuffleMode` | c05.c08.c01.a21 | analog | Off → 0; Tracks → 1; Albums → 2 |
| `Players.TransportControls[8].RepeatMode` | c05.c08.c01.a22 | analog | Off → 0; Tracks → 1; All → 2 |
| `Players.TransportControls[8].Profile` | c05.c08.c01.a60 | analog | 1103 → 1103; 7 → 7 |
| `Players.TransportControls[8].SetGenericSource` | c05.c08.c01.s50 | serial | s104-test → s104-test; s104-other → s104-other |
| `Players.TransportControls[8].Crpc` | c05.c08.c01.s55 | serial | s105-test → s105-test; s105-other → s105-other |
| `Players.TransportControls[8].PresetSelect` | c05.c08.c01.a65 | analog | 1106 → 1106; 7 → 7 |
| `Players.TransportControls[8].ProfileForPresetSave` | c05.c08.c01.a70 | analog | 1107 → 1107; 7 → 7 |
| `Players.TransportControls[8].Play` | c05.c08.c01.d1 | digital | call → true, false |
| `Players.TransportControls[8].Pause` | c05.c08.c01.d6 | digital | call → true, false |
| `Players.TransportControls[8].Stop` | c05.c08.c01.d11 | digital | call → true, false |
| `Players.TransportControls[8].NextTrack` | c05.c08.c01.d26 | digital | call → true, false |
| `Players.TransportControls[8].PreviousTrack` | c05.c08.c01.d31 | digital | call → true, false |
| `Players.TransportControls[8].CategoryPlus` | c05.c08.c01.d36 | digital | call → true, false |
| `Players.TransportControls[8].CategoryMinus` | c05.c08.c01.d41 | digital | call → true, false |
| `Players.TransportControls[8].RatingPlus` | c05.c08.c01.d162 | digital | call → true, false |
| `Players.TransportControls[8].RatingMinus` | c05.c08.c01.d167 | digital | call → true, false |
| `Trigger.Triggers[1].OnDelay` | c09.a1 | analog | 1108 → 1108; 7 → 7 |
| `Trigger.Triggers[1].OffDelay` | c09.a10 | analog | 1109 → 1109; 7 → 7 |
| `Trigger.Triggers[2].OnDelay` | c09.a2 | analog | 1110 → 1110; 7 → 7 |
| `Trigger.Triggers[2].OffDelay` | c09.a11 | analog | 1111 → 1111; 7 → 7 |
| `Trigger.Triggers[4].OnDelay` | c09.a4 | analog | 1112 → 1112; 7 → 7 |
| `Trigger.Triggers[4].OffDelay` | c09.a13 | analog | 1113 → 1113; 7 → 7 |
| `Chimes.Chimes[1].ChimeZoneSelection` | c0A.c01.a240 | analog | 1114 → 1114; 7 → 7 |
| `Chimes.Chimes[1].Play` | c0A.c01.d1 | digital | call → true, false |
| `Chimes.Chimes[2].ChimeZoneSelection` | c0A.c01.a241 | analog | 1115 → 1115; 7 → 7 |
| `Chimes.Chimes[2].Play` | c0A.c01.d2 | digital | call → true, false |
| `Chimes.Chimes[40].ChimeZoneSelection` | c0A.c01.a279 | analog | 1116 → 1116; 7 → 7 |
| `Chimes.Chimes[40].Play` | c0A.c01.d40 | digital | call → true, false |
| `Naming.Sources[1].Name` | c03.s1 | serial | s117-test → s117-test; s117-other → s117-other |
| `Naming.Sources[2].Name` | c03.s2 | serial | s118-test → s118-test; s118-other → s118-other |
| `Naming.Sources[8].Name` | c03.s8 | serial | s119-test → s119-test; s119-other → s119-other |
| `Naming.Zones[1].Name` | c03.s51 | serial | s120-test → s120-test; s120-other → s120-other |
| `Naming.Zones[2].Name` | c03.s52 | serial | s121-test → s121-test; s121-other → s121-other |
| `Naming.Zones[8].Name` | c03.s58 | serial | s122-test → s122-test; s122-other → s122-other |
| `Sources.Sources[1].Compensation` | c04.a1 | analog | 1123 → 1123; 7 → 7 |
| `Sources.Sources[1].MuteOn` | c04.d60 | digital | call → true, false |
| `Sources.Sources[1].MuteOff` | c04.d61 | digital | call → true, false |
| `Sources.Sources[2].Compensation` | c04.a2 | analog | 1124 → 1124; 7 → 7 |
| `Sources.Sources[2].MuteOn` | c04.d62 | digital | call → true, false |
| `Sources.Sources[2].MuteOff` | c04.d63 | digital | call → true, false |
| `Sources.Sources[8].Compensation` | c04.a8 | analog | 1125 → 1125; 7 → 7 |
| `Sources.Sources[8].MuteOn` | c04.d74 | digital | call → true, false |
| `Sources.Sources[8].MuteOff` | c04.d75 | digital | call → true, false |
| `Nax.Tx[1].Port` | c07.c01.c01.a105 | analog | 1126 → 1126; 7 → 7 |
| `Nax.Tx[1].SessionName` | c07.c01.c01.s205 | serial | s127-test → s127-test; s127-other → s127-other |
| `Nax.Tx[1].MulticastAddress` | c07.c01.c01.s215 | serial | s128-test → s128-test; s128-other → s128-other |
| `Nax.Tx[1].AutomaticInitiationEnable` | c07.c01.c01.d20 | digital | call → true, false |
| `Nax.Tx[1].AutomaticInitiationDisable` | c07.c01.c01.d25 | digital | call → true, false |
| `Nax.Tx[1].StartStream` | c07.c01.c01.d30 | digital | call → true, false |
| `Nax.Tx[1].StopStream` | c07.c01.c01.d35 | digital | call → true, false |
| `Nax.Tx[2].Port` | c07.c01.c02.a105 | analog | 1129 → 1129; 7 → 7 |
| `Nax.Tx[2].SessionName` | c07.c01.c02.s205 | serial | s130-test → s130-test; s130-other → s130-other |
| `Nax.Tx[2].MulticastAddress` | c07.c01.c02.s215 | serial | s131-test → s131-test; s131-other → s131-other |
| `Nax.Tx[2].AutomaticInitiationEnable` | c07.c01.c02.d20 | digital | call → true, false |
| `Nax.Tx[2].AutomaticInitiationDisable` | c07.c01.c02.d25 | digital | call → true, false |
| `Nax.Tx[2].StartStream` | c07.c01.c02.d30 | digital | call → true, false |
| `Nax.Tx[2].StopStream` | c07.c01.c02.d35 | digital | call → true, false |
| `Nax.Tx[24].Port` | c07.c01.c18.a105 | analog | 1132 → 1132; 7 → 7 |
| `Nax.Tx[24].SessionName` | c07.c01.c18.s205 | serial | s133-test → s133-test; s133-other → s133-other |
| `Nax.Tx[24].MulticastAddress` | c07.c01.c18.s215 | serial | s134-test → s134-test; s134-other → s134-other |
| `Nax.Tx[24].AutomaticInitiationEnable` | c07.c01.c18.d20 | digital | call → true, false |
| `Nax.Tx[24].AutomaticInitiationDisable` | c07.c01.c18.d25 | digital | call → true, false |
| `Nax.Tx[24].StartStream` | c07.c01.c18.d30 | digital | call → true, false |
| `Nax.Tx[24].StopStream` | c07.c01.c18.d35 | digital | call → true, false |
| `Nax.Rx[1].Port` | c07.c02.c01.a105 | analog | 1135 → 1135; 7 → 7 |
| `Nax.Rx[1].SessionName` | c07.c02.c01.s205 | serial | s136-test → s136-test; s136-other → s136-other |
| `Nax.Rx[1].MulticastAddress` | c07.c02.c01.s215 | serial | s137-test → s137-test; s137-other → s137-other |
| `Nax.Rx[1].AutomaticInitiationEnable` | c07.c02.c01.d20 | digital | call → true, false |
| `Nax.Rx[1].AutomaticInitiationDisable` | c07.c02.c01.d25 | digital | call → true, false |
| `Nax.Rx[1].StartStream` | c07.c02.c01.d30 | digital | call → true, false |
| `Nax.Rx[1].StopStream` | c07.c02.c01.d35 | digital | call → true, false |
| `Nax.Rx[2].Port` | c07.c02.c02.a105 | analog | 1138 → 1138; 7 → 7 |
| `Nax.Rx[2].SessionName` | c07.c02.c02.s205 | serial | s139-test → s139-test; s139-other → s139-other |
| `Nax.Rx[2].MulticastAddress` | c07.c02.c02.s215 | serial | s140-test → s140-test; s140-other → s140-other |
| `Nax.Rx[2].AutomaticInitiationEnable` | c07.c02.c02.d20 | digital | call → true, false |
| `Nax.Rx[2].AutomaticInitiationDisable` | c07.c02.c02.d25 | digital | call → true, false |
| `Nax.Rx[2].StartStream` | c07.c02.c02.d30 | digital | call → true, false |
| `Nax.Rx[2].StopStream` | c07.c02.c02.d35 | digital | call → true, false |
| `Nax.Rx[8].Port` | c07.c02.c08.a105 | analog | 1141 → 1141; 7 → 7 |
| `Nax.Rx[8].SessionName` | c07.c02.c08.s205 | serial | s142-test → s142-test; s142-other → s142-other |
| `Nax.Rx[8].MulticastAddress` | c07.c02.c08.s215 | serial | s143-test → s143-test; s143-other → s143-other |
| `Nax.Rx[8].AutomaticInitiationEnable` | c07.c02.c08.d20 | digital | call → true, false |
| `Nax.Rx[8].AutomaticInitiationDisable` | c07.c02.c08.d25 | digital | call → true, false |
| `Nax.Rx[8].StartStream` | c07.c02.c08.d30 | digital | call → true, false |
| `Nax.Rx[8].StopStream` | c07.c02.c08.d35 | digital | call → true, false |

### Frames the probe did not decode

| Property | Set | Frame | Hex |
|---|---|---|---|
| `VersiPorts[1].SetVersiportConfiguration(enum)` | DigitalInput | 0x05 | `03170000` |
| `VersiPorts[1].SetVersiportConfiguration(enum)` | DigitalOutput | 0x05 | `03170001` |
| `VersiPorts[1].SetVersiportConfiguration(enum)` | AnalogInput | 0x05 | `03170002` |
| `VersiPorts[2].SetVersiportConfiguration(enum)` | DigitalInput | 0x05 | `03170100` |
| `VersiPorts[2].SetVersiportConfiguration(enum)` | DigitalOutput | 0x05 | `03170101` |
| `VersiPorts[2].SetVersiportConfiguration(enum)` | AnalogInput | 0x05 | `03170102` |
| `VersiPorts[4].SetVersiportConfiguration(enum)` | DigitalInput | 0x05 | `03170300` |
| `VersiPorts[4].SetVersiportConfiguration(enum)` | DigitalOutput | 0x05 | `03170301` |
| `VersiPorts[4].SetVersiportConfiguration(enum)` | AnalogInput | 0x05 | `03170302` |

### Set in the program, nothing on the wire

- `Zones[1].Source`: Set Method not found for 'Source'
- `Zones[1].EQSelection`: Object reference not set to an instance of an object.
- `Zones[1].DoorbellVolume`: Set Method not found for 'DoorbellVolume'
- `Zones[1].Name`: Set Method not found for 'Name'
- `Zones[1].LedFaultIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[1].LedFaultIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[1].LedPowerIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[1].LedPowerIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[1].LedSignalDetectIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[1].LedSignalDetectIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[1].CrestronDRCOn`: Object reference not set to an instance of an object.
- `Zones[1].CrestronDRCOff`: Object reference not set to an instance of an object.
- `Zones[1].DoorbellEnableOn`: Object reference not set to an instance of an object.
- `Zones[1].DoorbellEnableOff`: Object reference not set to an instance of an object.
- `Zones[2].Source`: Set Method not found for 'Source'
- `Zones[2].EQSelection`: Object reference not set to an instance of an object.
- `Zones[2].DoorbellVolume`: Set Method not found for 'DoorbellVolume'
- `Zones[2].Name`: Set Method not found for 'Name'
- `Zones[2].LedFaultIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[2].LedFaultIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[2].LedPowerIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[2].LedPowerIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[2].LedSignalDetectIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[2].LedSignalDetectIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[2].CrestronDRCOn`: Object reference not set to an instance of an object.
- `Zones[2].CrestronDRCOff`: Object reference not set to an instance of an object.
- `Zones[2].DoorbellEnableOn`: Object reference not set to an instance of an object.
- `Zones[2].DoorbellEnableOff`: Object reference not set to an instance of an object.
- `Zones[8].Source`: Set Method not found for 'Source'
- `Zones[8].EQSelection`: Object reference not set to an instance of an object.
- `Zones[8].DoorbellVolume`: Set Method not found for 'DoorbellVolume'
- `Zones[8].Name`: Set Method not found for 'Name'
- `Zones[8].LedFaultIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[8].LedFaultIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[8].LedPowerIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[8].LedPowerIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[8].LedSignalDetectIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[8].LedSignalDetectIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[8].CrestronDRCOn`: Object reference not set to an instance of an object.
- `Zones[8].CrestronDRCOff`: Object reference not set to an instance of an object.
- `Zones[8].DoorbellEnableOn`: Object reference not set to an instance of an object.
- `Zones[8].DoorbellEnableOff`: Object reference not set to an instance of an object.
- `VersiPorts[1].DisablePullUpResistor`: Specified method is not supported.
- `VersiPorts[1].DigitalOut`: Versiport configuration does not support Digital Outputs
- `VersiPorts[1].AnalogMinChange`: Versiport configuration does not support Analog Inputs
- `VersiPorts[1].ThrowExceptionOnSendErrors`
- `VersiPorts[1].SendParametersToDevice`: IP-ID-11.Slot-08.Port-01 does not currently support sending of parameters
- `VersiPorts[2].DisablePullUpResistor`: Specified method is not supported.
- `VersiPorts[2].DigitalOut`: Versiport configuration does not support Digital Outputs
- `VersiPorts[2].AnalogMinChange`: Versiport configuration does not support Analog Inputs
- `VersiPorts[2].ThrowExceptionOnSendErrors`
- `VersiPorts[2].SendParametersToDevice`: IP-ID-11.Slot-08.Port-02 does not currently support sending of parameters
- `VersiPorts[4].DisablePullUpResistor`: Specified method is not supported.
- `VersiPorts[4].DigitalOut`: Versiport configuration does not support Digital Outputs
- `VersiPorts[4].AnalogMinChange`: Versiport configuration does not support Analog Inputs
- `VersiPorts[4].ThrowExceptionOnSendErrors`
- `VersiPorts[4].SendParametersToDevice`: IP-ID-11.Slot-08.Port-04 does not currently support sending of parameters
- `Nax.TsReferenceClockValue`: Attempt to set StringValue of NullSig

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d18800 | digital | `ExtenderUpdateStatusReservedSigs.DeviceReadyPulse` |
| c03.s1 | serial | `Naming.Sources[1].NameFeedback` |
| c03.s2 | serial | `Naming.Sources[2].NameFeedback` |
| c03.s3 | serial | `Naming.Sources[3].NameFeedback` |
| c03.s4 | serial | `Naming.Sources[4].NameFeedback` |
| c03.s5 | serial | `Naming.Sources[5].NameFeedback` |
| c03.s6 | serial | `Naming.Sources[6].NameFeedback` |
| c03.s7 | serial | `Naming.Sources[7].NameFeedback` |
| c03.s8 | serial | `Naming.Sources[8].NameFeedback` |
| c03.s51 | serial | `Naming.Zones[1].NameFeedback` |
| c03.s52 | serial | `Naming.Zones[2].NameFeedback` |
| c03.s53 | serial | `Naming.Zones[3].NameFeedback` |
| c03.s54 | serial | `Naming.Zones[4].NameFeedback` |
| c03.s55 | serial | `Naming.Zones[5].NameFeedback` |
| c03.s56 | serial | `Naming.Zones[6].NameFeedback` |
| c03.s57 | serial | `Naming.Zones[7].NameFeedback` |
| c03.s58 | serial | `Naming.Zones[8].NameFeedback` |
| c04.d1 | digital | `Sources.Sources[1].SignalPresentFeedback` |
| c04.d2 | digital | `Sources.Sources[2].SignalPresentFeedback` |
| c04.d3 | digital | `Sources.Sources[3].SignalPresentFeedback` |
| c04.d4 | digital | `Sources.Sources[4].SignalPresentFeedback` |
| c04.d5 | digital | `Sources.Sources[5].SignalPresentFeedback` |
| c04.d6 | digital | `Sources.Sources[6].SignalPresentFeedback` |
| c04.d7 | digital | `Sources.Sources[7].SignalPresentFeedback` |
| c04.d8 | digital | `Sources.Sources[8].SignalPresentFeedback` |
| c04.d20 | digital | `Sources.Sources[1].ClippingDetectedFeedback` |
| c04.d21 | digital | `Sources.Sources[2].ClippingDetectedFeedback` |
| c04.d22 | digital | `Sources.Sources[3].ClippingDetectedFeedback` |
| c04.d23 | digital | `Sources.Sources[4].ClippingDetectedFeedback` |
| c04.d24 | digital | `Sources.Sources[5].ClippingDetectedFeedback` |
| c04.d25 | digital | `Sources.Sources[6].ClippingDetectedFeedback` |
| c04.d26 | digital | `Sources.Sources[7].ClippingDetectedFeedback` |
| c04.d27 | digital | `Sources.Sources[8].ClippingDetectedFeedback` |
| c04.d60 | digital | `Sources.Sources[1].MuteOnFeedback` |
| c04.d62 | digital | `Sources.Sources[2].MuteOnFeedback` |
| c04.d64 | digital | `Sources.Sources[3].MuteOnFeedback` |
| c04.d66 | digital | `Sources.Sources[4].MuteOnFeedback` |
| c04.d68 | digital | `Sources.Sources[5].MuteOnFeedback` |
| c04.d70 | digital | `Sources.Sources[6].MuteOnFeedback` |
| c04.d72 | digital | `Sources.Sources[7].MuteOnFeedback` |
| c04.d74 | digital | `Sources.Sources[8].MuteOnFeedback` |
| c04.a1 | analog | `Sources.Sources[1].CompensationFeedback` |
| c04.a2 | analog | `Sources.Sources[2].CompensationFeedback` |
| c04.a3 | analog | `Sources.Sources[3].CompensationFeedback` |
| c04.a4 | analog | `Sources.Sources[4].CompensationFeedback` |
| c04.a5 | analog | `Sources.Sources[5].CompensationFeedback` |
| c04.a6 | analog | `Sources.Sources[6].CompensationFeedback` |
| c04.a7 | analog | `Sources.Sources[7].CompensationFeedback` |
| c04.a8 | analog | `Sources.Sources[8].CompensationFeedback` |
| c05.c01.c01.d1 | digital | `Players.TransportControls[1].PlayFeedback` |
| c05.c01.c01.d6 | digital | `Players.TransportControls[1].PauseFeedback` |
| c05.c01.c01.d11 | digital | `Players.TransportControls[1].StopFeedback` |
| c05.c01.c01.d16 | digital | `Players.TransportControls[1].RewindFeedback` |
| c05.c01.c01.d21 | digital | `Players.TransportControls[1].FastForwardFeedback` |
| c05.c01.c01.d190 | digital | `Players.TransportControls[1].BusyFeedback` |
| c05.c01.c01.d191 | digital | `Players.TransportControls[1].StreamProviderIsRootFeedback` |
| c05.c01.c01.d215 | digital | `Players.TransportControls[1].StreamAboutToFinishFeedback` |
| c05.c01.c01.d216 | digital | `Players.TransportControls[1].IsAutoPlayDisabledFeedback` |
| c05.c01.c01.a1 | analog | `Players.TransportControls[1].StreamProviderFeedback` |
| c05.c01.c01.a4 | analog | `Players.TransportControls[1].StreamProviderBitMask1Feedback` |
| c05.c01.c01.a13 | analog | `Players.TransportControls[1].RatingSystemFeedback` |
| c05.c01.c01.a14 | analog | `Players.TransportControls[1].RatingFeedback` |
| c05.c01.c01.a21 | analog | `Players.TransportControls[1].ShuffleModeFeedback` |
| c05.c01.c01.a22 | analog | `Players.TransportControls[1].RepeatModeFeedback` |
| c05.c01.c01.a28 | analog | `Players.TransportControls[1].RewindModeFeedback` |
| c05.c01.c01.a29 | analog | `Players.TransportControls[1].FastForwardModeFeedback` |
| c05.c01.c01.a37 | analog | `Players.TransportControls[1].TrackSecondsFeedback` |
| c05.c01.c01.a45 | analog | `Players.TransportControls[1].SongNumberFeedback` |
| c05.c01.c01.a46 | analog | `Players.TransportControls[1].SongCountFeedback` |
| c05.c01.c01.a60 | analog | `Players.TransportControls[1].ProfileFeedback` |
| c05.c01.c01.a75 | analog | `Players.TransportControls[1].GenericSourceResultCodeFeedback` |
| c05.c01.c01.s1 | serial | `Players.TransportControls[1].TitleFeedback` |
| c05.c01.c01.s2 | serial | `Players.TransportControls[1].ArtistFeedback` |
| c05.c01.c01.s3 | serial | `Players.TransportControls[1].AlbumFeedback` |
| c05.c01.c01.s4 | serial | `Players.TransportControls[1].GenreFeedback` |
| c05.c01.c01.s5 | serial | `Players.TransportControls[1].ComposerFeedback` |
| c05.c01.c01.s20 | serial | `Players.TransportControls[1].MetaDataLineFeedbacks[1]` |
| c05.c01.c01.s21 | serial | `Players.TransportControls[1].MetaDataLineFeedbacks[2]` |
| c05.c01.c01.s22 | serial | `Players.TransportControls[1].MetaDataLineFeedbacks[3]` |
| c05.c01.c01.s23 | serial | `Players.TransportControls[1].MetaDataLineFeedbacks[4]` |
| c05.c01.c01.s24 | serial | `Players.TransportControls[1].MetaDataLineFeedbacks[5]` |
| c05.c01.c01.s30 | serial | `Players.TransportControls[1].ArtWorkUrlFeedback` |
| c05.c01.c01.s50 | serial | `Players.TransportControls[1].SetGenericSourceFeedback` |
| c05.c01.c01.s55 | serial | `Players.TransportControls[1].CrpcFeedback` |
| c05.c01.c01.s56 | serial | `Players.TransportControls[1].DirectConnectInfoFeedback` |
| c05.c01.c01.s71 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[1]` |
| c05.c01.c01.s72 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[2]` |
| c05.c01.c01.s73 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[3]` |
| c05.c01.c01.s74 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[4]` |
| c05.c01.c01.s75 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[5]` |
| c05.c01.c01.s76 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[6]` |
| c05.c01.c01.s77 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[7]` |
| c05.c01.c01.s78 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[8]` |
| c05.c01.c01.s79 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[9]` |
| c05.c01.c01.s80 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[10]` |
| c05.c01.c01.s81 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[11]` |
| c05.c01.c01.s82 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[12]` |
| c05.c01.c01.s83 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[13]` |
| c05.c01.c01.s84 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[14]` |
| c05.c01.c01.s85 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[15]` |
| c05.c01.c01.s86 | serial | `Players.TransportControls[1].StreamProviderNameFeedbacks[16]` |
| c05.c01.c01.s140 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[1]` |
| c05.c01.c01.s141 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[2]` |
| c05.c01.c01.s142 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[3]` |
| c05.c01.c01.s143 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[4]` |
| c05.c01.c01.s144 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[5]` |
| c05.c01.c01.s145 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[6]` |
| c05.c01.c01.s146 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[7]` |
| c05.c01.c01.s147 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[8]` |
| c05.c01.c01.s148 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[9]` |
| c05.c01.c01.s149 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[10]` |
| c05.c01.c01.s150 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[11]` |
| c05.c01.c01.s151 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[12]` |
| c05.c01.c01.s152 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[13]` |
| c05.c01.c01.s153 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[14]` |
| c05.c01.c01.s154 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[15]` |
| c05.c01.c01.s155 | serial | `Players.TransportControls[1].StreamProviderIconUrlFeedbacks[16]` |
| c05.c02.c01.d1 | digital | `Players.TransportControls[2].PlayFeedback` |
| c05.c02.c01.d6 | digital | `Players.TransportControls[2].PauseFeedback` |
| c05.c02.c01.d11 | digital | `Players.TransportControls[2].StopFeedback` |
| c05.c02.c01.d16 | digital | `Players.TransportControls[2].RewindFeedback` |
| c05.c02.c01.d21 | digital | `Players.TransportControls[2].FastForwardFeedback` |
| c05.c02.c01.d190 | digital | `Players.TransportControls[2].BusyFeedback` |
| c05.c02.c01.d191 | digital | `Players.TransportControls[2].StreamProviderIsRootFeedback` |
| c05.c02.c01.d215 | digital | `Players.TransportControls[2].StreamAboutToFinishFeedback` |
| c05.c02.c01.d216 | digital | `Players.TransportControls[2].IsAutoPlayDisabledFeedback` |
| c05.c02.c01.a1 | analog | `Players.TransportControls[2].StreamProviderFeedback` |
| c05.c02.c01.a13 | analog | `Players.TransportControls[2].RatingSystemFeedback` |
| c05.c02.c01.a14 | analog | `Players.TransportControls[2].RatingFeedback` |
| c05.c02.c01.a21 | analog | `Players.TransportControls[2].ShuffleModeFeedback` |
| c05.c02.c01.a22 | analog | `Players.TransportControls[2].RepeatModeFeedback` |
| c05.c02.c01.a28 | analog | `Players.TransportControls[2].RewindModeFeedback` |
| c05.c02.c01.a29 | analog | `Players.TransportControls[2].FastForwardModeFeedback` |
| c05.c02.c01.a37 | analog | `Players.TransportControls[2].TrackSecondsFeedback` |
| c05.c02.c01.a45 | analog | `Players.TransportControls[2].SongNumberFeedback` |
| c05.c02.c01.a46 | analog | `Players.TransportControls[2].SongCountFeedback` |
| c05.c02.c01.a60 | analog | `Players.TransportControls[2].ProfileFeedback` |
| c05.c02.c01.a75 | analog | `Players.TransportControls[2].GenericSourceResultCodeFeedback` |
| c05.c02.c01.s1 | serial | `Players.TransportControls[2].TitleFeedback` |
| c05.c02.c01.s2 | serial | `Players.TransportControls[2].ArtistFeedback` |
| c05.c02.c01.s3 | serial | `Players.TransportControls[2].AlbumFeedback` |
| c05.c02.c01.s4 | serial | `Players.TransportControls[2].GenreFeedback` |
| c05.c02.c01.s5 | serial | `Players.TransportControls[2].ComposerFeedback` |
| c05.c02.c01.s20 | serial | `Players.TransportControls[2].MetaDataLineFeedbacks[1]` |
| c05.c02.c01.s21 | serial | `Players.TransportControls[2].MetaDataLineFeedbacks[2]` |
| c05.c02.c01.s22 | serial | `Players.TransportControls[2].MetaDataLineFeedbacks[3]` |
| c05.c02.c01.s23 | serial | `Players.TransportControls[2].MetaDataLineFeedbacks[4]` |
| c05.c02.c01.s24 | serial | `Players.TransportControls[2].MetaDataLineFeedbacks[5]` |
| c05.c02.c01.s30 | serial | `Players.TransportControls[2].ArtWorkUrlFeedback` |
| c05.c02.c01.s50 | serial | `Players.TransportControls[2].SetGenericSourceFeedback` |
| c05.c02.c01.s55 | serial | `Players.TransportControls[2].CrpcFeedback` |
| c05.c02.c01.s56 | serial | `Players.TransportControls[2].DirectConnectInfoFeedback` |
| c05.c02.c01.s71 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[1]` |
| c05.c02.c01.s72 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[2]` |
| c05.c02.c01.s73 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[3]` |
| c05.c02.c01.s74 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[4]` |
| c05.c02.c01.s75 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[5]` |
| c05.c02.c01.s76 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[6]` |
| c05.c02.c01.s77 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[7]` |
| c05.c02.c01.s78 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[8]` |
| c05.c02.c01.s79 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[9]` |
| c05.c02.c01.s80 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[10]` |
| c05.c02.c01.s81 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[11]` |
| c05.c02.c01.s82 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[12]` |
| c05.c02.c01.s83 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[13]` |
| c05.c02.c01.s84 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[14]` |
| c05.c02.c01.s85 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[15]` |
| c05.c02.c01.s86 | serial | `Players.TransportControls[2].StreamProviderNameFeedbacks[16]` |
| c05.c02.c01.s140 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[1]` |
| c05.c02.c01.s141 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[2]` |
| c05.c02.c01.s142 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[3]` |
| c05.c02.c01.s143 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[4]` |
| c05.c02.c01.s144 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[5]` |
| c05.c02.c01.s145 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[6]` |
| c05.c02.c01.s146 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[7]` |
| c05.c02.c01.s147 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[8]` |
| c05.c02.c01.s148 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[9]` |
| c05.c02.c01.s149 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[10]` |
| c05.c02.c01.s150 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[11]` |
| c05.c02.c01.s151 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[12]` |
| c05.c02.c01.s152 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[13]` |
| c05.c02.c01.s153 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[14]` |
| c05.c02.c01.s154 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[15]` |
| c05.c02.c01.s155 | serial | `Players.TransportControls[2].StreamProviderIconUrlFeedbacks[16]` |
| c05.c08.c01.d1 | digital | `Players.TransportControls[8].PlayFeedback` |
| c05.c08.c01.d6 | digital | `Players.TransportControls[8].PauseFeedback` |
| c05.c08.c01.d11 | digital | `Players.TransportControls[8].StopFeedback` |
| c05.c08.c01.d16 | digital | `Players.TransportControls[8].RewindFeedback` |
| c05.c08.c01.d21 | digital | `Players.TransportControls[8].FastForwardFeedback` |
| c05.c08.c01.d190 | digital | `Players.TransportControls[8].BusyFeedback` |
| c05.c08.c01.d191 | digital | `Players.TransportControls[8].StreamProviderIsRootFeedback` |
| c05.c08.c01.d215 | digital | `Players.TransportControls[8].StreamAboutToFinishFeedback` |
| c05.c08.c01.d216 | digital | `Players.TransportControls[8].IsAutoPlayDisabledFeedback` |
| c05.c08.c01.a1 | analog | `Players.TransportControls[8].StreamProviderFeedback` |
| c05.c08.c01.a4 | analog | `Players.TransportControls[8].StreamProviderBitMask1Feedback` |
| c05.c08.c01.a13 | analog | `Players.TransportControls[8].RatingSystemFeedback` |
| c05.c08.c01.a14 | analog | `Players.TransportControls[8].RatingFeedback` |
| c05.c08.c01.a21 | analog | `Players.TransportControls[8].ShuffleModeFeedback` |
| c05.c08.c01.a22 | analog | `Players.TransportControls[8].RepeatModeFeedback` |
| c05.c08.c01.a28 | analog | `Players.TransportControls[8].RewindModeFeedback` |
| c05.c08.c01.a29 | analog | `Players.TransportControls[8].FastForwardModeFeedback` |
| c05.c08.c01.a37 | analog | `Players.TransportControls[8].TrackSecondsFeedback` |
| c05.c08.c01.a45 | analog | `Players.TransportControls[8].SongNumberFeedback` |
| c05.c08.c01.a46 | analog | `Players.TransportControls[8].SongCountFeedback` |
| c05.c08.c01.a60 | analog | `Players.TransportControls[8].ProfileFeedback` |
| c05.c08.c01.a75 | analog | `Players.TransportControls[8].GenericSourceResultCodeFeedback` |
| c05.c08.c01.s1 | serial | `Players.TransportControls[8].TitleFeedback` |
| c05.c08.c01.s2 | serial | `Players.TransportControls[8].ArtistFeedback` |
| c05.c08.c01.s3 | serial | `Players.TransportControls[8].AlbumFeedback` |
| c05.c08.c01.s4 | serial | `Players.TransportControls[8].GenreFeedback` |
| c05.c08.c01.s5 | serial | `Players.TransportControls[8].ComposerFeedback` |
| c05.c08.c01.s20 | serial | `Players.TransportControls[8].MetaDataLineFeedbacks[1]` |
| c05.c08.c01.s21 | serial | `Players.TransportControls[8].MetaDataLineFeedbacks[2]` |
| c05.c08.c01.s22 | serial | `Players.TransportControls[8].MetaDataLineFeedbacks[3]` |
| c05.c08.c01.s23 | serial | `Players.TransportControls[8].MetaDataLineFeedbacks[4]` |
| c05.c08.c01.s24 | serial | `Players.TransportControls[8].MetaDataLineFeedbacks[5]` |
| c05.c08.c01.s30 | serial | `Players.TransportControls[8].ArtWorkUrlFeedback` |
| c05.c08.c01.s50 | serial | `Players.TransportControls[8].SetGenericSourceFeedback` |
| c05.c08.c01.s55 | serial | `Players.TransportControls[8].CrpcFeedback` |
| c05.c08.c01.s56 | serial | `Players.TransportControls[8].DirectConnectInfoFeedback` |
| c05.c08.c01.s71 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[1]` |
| c05.c08.c01.s72 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[2]` |
| c05.c08.c01.s73 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[3]` |
| c05.c08.c01.s74 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[4]` |
| c05.c08.c01.s75 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[5]` |
| c05.c08.c01.s76 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[6]` |
| c05.c08.c01.s77 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[7]` |
| c05.c08.c01.s78 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[8]` |
| c05.c08.c01.s79 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[9]` |
| c05.c08.c01.s80 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[10]` |
| c05.c08.c01.s81 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[11]` |
| c05.c08.c01.s82 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[12]` |
| c05.c08.c01.s84 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[14]` |
| c05.c08.c01.s85 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[15]` |
| c05.c08.c01.s86 | serial | `Players.TransportControls[8].StreamProviderNameFeedbacks[16]` |
| c05.c08.c01.s140 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[1]` |
| c05.c08.c01.s141 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[2]` |
| c05.c08.c01.s142 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[3]` |
| c05.c08.c01.s143 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[4]` |
| c05.c08.c01.s144 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[5]` |
| c05.c08.c01.s145 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[6]` |
| c05.c08.c01.s146 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[7]` |
| c05.c08.c01.s147 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[8]` |
| c05.c08.c01.s148 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[9]` |
| c05.c08.c01.s149 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[10]` |
| c05.c08.c01.s150 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[11]` |
| c05.c08.c01.s151 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[12]` |
| c05.c08.c01.s152 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[13]` |
| c05.c08.c01.s153 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[14]` |
| c05.c08.c01.s154 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[15]` |
| c05.c08.c01.s155 | serial | `Players.TransportControls[8].StreamProviderIconUrlFeedbacks[16]` |
| c06.c01.d4 | digital | `Zones[1].MuteOnFeedback` |
| c06.c01.d6 | digital | `Zones[1].MonoOnFeedback` |
| c06.c01.d8 | digital | `Zones[1].LoudnessOnFeedback` |
| c06.c01.d10 | digital | `Zones[1].DoNotDisturbOnFeedback` |
| c06.c01.d14 | digital | `Zones[1].DuckingOnFeedback` |
| c06.c01.d18 | digital | `Zones[1].ZoneAmplifierEnabledFeedback` |
| c06.c01.d50 | digital | `Zones[1].OverTemperatureFaultFeedback` |
| c06.c01.d51 | digital | `Zones[1].DcOffsetFaultFeedback` |
| c06.c01.d52 | digital | `Zones[1].OverCurrentFaultFeedback` |
| c06.c01.d53 | digital | `Zones[1].OverOrUnderVoltageFaultFeedback` |
| c06.c01.d54 | digital | `Zones[1].ClippingFeedback` |
| c06.c01.d55 | digital | `Zones[1].SignalPresentFeedback` |
| c06.c01.d60 | digital | `Zones[1].ZoneContainedInBusFeedback` |
| c06.c01.d62 | digital | `Zones[1].ZoneIsIndependentFeedback` |
| c06.c01.d90 | digital | `Zones[1].AirPlayEnabledFeedback` |
| c06.c01.d100 | digital | `Zones[1].SpotifyConnectEnabledFeedback` |
| c06.c01.d110 | digital | `Zones[1].CastingIsActiveFeedback` |
| c06.c01.a1 | analog | `Zones[1].VolumeFeedback` |
| c06.c01.a2 | analog | `Zones[1].VolumedBFeedback` |
| c06.c01.a5 | analog | `Zones[1].MinVolumeFeedback` |
| c06.c01.a6 | analog | `Zones[1].MaxVolumeFeedback` |
| c06.c01.a7 | analog | `Zones[1].StartupVolumeFeedback` |
| c06.c01.a10 | analog | `Zones[1].BassFeedback` |
| c06.c01.a11 | analog | `Zones[1].TrebleFeedback` |
| c06.c01.a12 | analog | `Zones[1].BalanceFeedback` |
| c06.c01.a15 | analog | `Zones[1].ToneProfileFeedback` |
| c06.c01.a16 | analog | `Zones[1].NightModeFeedback` |
| c06.c01.a17 | analog | `Zones[1].OutputBusVolumeOffsetFeedback` |
| c06.c01.a28 | analog | `Zones[1].ChimeVolumeFeedback` |
| c06.c01.a40 | analog | `Zones[1].OutputBusFeedback` |
| c06.c01.a50 | analog | `Zones[1].ZoneConfigurationFeedback` |
| c06.c01.a51 | analog | `Zones[1].ZoneConfigurationSupportLevelFeedback` |
| c06.c01.s6 | serial | `Zones[1].CastingNameFeedback` |
| c06.c02.d4 | digital | `Zones[2].MuteOnFeedback` |
| c06.c02.d6 | digital | `Zones[2].MonoOnFeedback` |
| c06.c02.d8 | digital | `Zones[2].LoudnessOnFeedback` |
| c06.c02.d10 | digital | `Zones[2].DoNotDisturbOnFeedback` |
| c06.c02.d14 | digital | `Zones[2].DuckingOnFeedback` |
| c06.c02.d18 | digital | `Zones[2].ZoneAmplifierEnabledFeedback` |
| c06.c02.d50 | digital | `Zones[2].OverTemperatureFaultFeedback` |
| c06.c02.d51 | digital | `Zones[2].DcOffsetFaultFeedback` |
| c06.c02.d52 | digital | `Zones[2].OverCurrentFaultFeedback` |
| c06.c02.d53 | digital | `Zones[2].OverOrUnderVoltageFaultFeedback` |
| c06.c02.d54 | digital | `Zones[2].ClippingFeedback` |
| c06.c02.d55 | digital | `Zones[2].SignalPresentFeedback` |
| c06.c02.d60 | digital | `Zones[2].ZoneContainedInBusFeedback` |
| c06.c02.d62 | digital | `Zones[2].ZoneIsIndependentFeedback` |
| c06.c02.d90 | digital | `Zones[2].AirPlayEnabledFeedback` |
| c06.c02.d100 | digital | `Zones[2].SpotifyConnectEnabledFeedback` |
| c06.c02.d110 | digital | `Zones[2].CastingIsActiveFeedback` |
| c06.c02.a1 | analog | `Zones[2].VolumeFeedback` |
| c06.c02.a5 | analog | `Zones[2].MinVolumeFeedback` |
| c06.c02.a6 | analog | `Zones[2].MaxVolumeFeedback` |
| c06.c02.a7 | analog | `Zones[2].StartupVolumeFeedback` |
| c06.c02.a10 | analog | `Zones[2].BassFeedback` |
| c06.c02.a11 | analog | `Zones[2].TrebleFeedback` |
| c06.c02.a12 | analog | `Zones[2].BalanceFeedback` |
| c06.c02.a15 | analog | `Zones[2].ToneProfileFeedback` |
| c06.c02.a16 | analog | `Zones[2].NightModeFeedback` |
| c06.c02.a17 | analog | `Zones[2].OutputBusVolumeOffsetFeedback` |
| c06.c02.a28 | analog | `Zones[2].ChimeVolumeFeedback` |
| c06.c02.a40 | analog | `Zones[2].OutputBusFeedback` |
| c06.c02.a50 | analog | `Zones[2].ZoneConfigurationFeedback` |
| c06.c02.a51 | analog | `Zones[2].ZoneConfigurationSupportLevelFeedback` |
| c06.c02.s6 | serial | `Zones[2].CastingNameFeedback` |
| c06.c08.d4 | digital | `Zones[8].MuteOnFeedback` |
| c06.c08.d6 | digital | `Zones[8].MonoOnFeedback` |
| c06.c08.d8 | digital | `Zones[8].LoudnessOnFeedback` |
| c06.c08.d10 | digital | `Zones[8].DoNotDisturbOnFeedback` |
| c06.c08.d14 | digital | `Zones[8].DuckingOnFeedback` |
| c06.c08.d18 | digital | `Zones[8].ZoneAmplifierEnabledFeedback` |
| c06.c08.d50 | digital | `Zones[8].OverTemperatureFaultFeedback` |
| c06.c08.d51 | digital | `Zones[8].DcOffsetFaultFeedback` |
| c06.c08.d52 | digital | `Zones[8].OverCurrentFaultFeedback` |
| c06.c08.d53 | digital | `Zones[8].OverOrUnderVoltageFaultFeedback` |
| c06.c08.d54 | digital | `Zones[8].ClippingFeedback` |
| c06.c08.d55 | digital | `Zones[8].SignalPresentFeedback` |
| c06.c08.d60 | digital | `Zones[8].ZoneContainedInBusFeedback` |
| c06.c08.d62 | digital | `Zones[8].ZoneIsIndependentFeedback` |
| c06.c08.d90 | digital | `Zones[8].AirPlayEnabledFeedback` |
| c06.c08.d100 | digital | `Zones[8].SpotifyConnectEnabledFeedback` |
| c06.c08.d110 | digital | `Zones[8].CastingIsActiveFeedback` |
| c06.c08.a1 | analog | `Zones[8].VolumeFeedback` |
| c06.c08.a2 | analog | `Zones[8].VolumedBFeedback` |
| c06.c08.a5 | analog | `Zones[8].MinVolumeFeedback` |
| c06.c08.a6 | analog | `Zones[8].MaxVolumeFeedback` |
| c06.c08.a7 | analog | `Zones[8].StartupVolumeFeedback` |
| c06.c08.a10 | analog | `Zones[8].BassFeedback` |
| c06.c08.a11 | analog | `Zones[8].TrebleFeedback` |
| c06.c08.a12 | analog | `Zones[8].BalanceFeedback` |
| c06.c08.a15 | analog | `Zones[8].ToneProfileFeedback` |
| c06.c08.a16 | analog | `Zones[8].NightModeFeedback` |
| c06.c08.a17 | analog | `Zones[8].OutputBusVolumeOffsetFeedback` |
| c06.c08.a28 | analog | `Zones[8].ChimeVolumeFeedback` |
| c06.c08.a40 | analog | `Zones[8].OutputBusFeedback` |
| c06.c08.a50 | analog | `Zones[8].ZoneConfigurationFeedback` |
| c06.c08.a51 | analog | `Zones[8].ZoneConfigurationSupportLevelFeedback` |
| c06.c08.s6 | serial | `Zones[8].CastingNameFeedback` |
| c07.d5 | digital | `Nax.SapForceEnabledFeedback` |
| c07.d10 | digital | `Nax.SapForceDisabledFeedback` |
| c07.a105 | analog | `Nax.PtpClockPriorityFeedback` |
| c07.s210 | serial | `Nax.TsReferenceClockValueFeedback` |
| c07.c01.c01.d20 | digital | `Nax.Tx[1].AutomaticInitiationEnabledFeedback` |
| c07.c01.c01.d25 | digital | `Nax.Tx[1].AutomaticInitiationDisabledFeedback` |
| c07.c01.c01.a105 | analog | `Nax.Tx[1].PortFeedback` |
| c07.c01.c01.a110 | analog | `Nax.Tx[1].EncodingSampleRateFeedback` |
| c07.c01.c01.a115 | analog | `Nax.Tx[1].EncodingFormatFeedback` |
| c07.c01.c01.a120 | analog | `Nax.Tx[1].BitRateFeedback` |
| c07.c01.c01.a125 | analog | `Nax.Tx[1].ChannelsFeedback` |
| c07.c01.c01.a130 | analog | `Nax.Tx[1].StreamStatusFeedback` |
| c07.c01.c01.s205 | serial | `Nax.Tx[1].SessionNameFeedback` |
| c07.c01.c01.s210 | serial | `Nax.Tx[1].SessionIdFeedback` |
| c07.c01.c01.s215 | serial | `Nax.Tx[1].MulticastAdddressFeedback` |
| c07.c01.c02.d20 | digital | `Nax.Tx[2].AutomaticInitiationEnabledFeedback` |
| c07.c01.c02.d25 | digital | `Nax.Tx[2].AutomaticInitiationDisabledFeedback` |
| c07.c01.c02.a105 | analog | `Nax.Tx[2].PortFeedback` |
| c07.c01.c02.a110 | analog | `Nax.Tx[2].EncodingSampleRateFeedback` |
| c07.c01.c02.a115 | analog | `Nax.Tx[2].EncodingFormatFeedback` |
| c07.c01.c02.a120 | analog | `Nax.Tx[2].BitRateFeedback` |
| c07.c01.c02.a125 | analog | `Nax.Tx[2].ChannelsFeedback` |
| c07.c01.c02.a130 | analog | `Nax.Tx[2].StreamStatusFeedback` |
| c07.c01.c02.s205 | serial | `Nax.Tx[2].SessionNameFeedback` |
| c07.c01.c02.s210 | serial | `Nax.Tx[2].SessionIdFeedback` |
| c07.c01.c02.s215 | serial | `Nax.Tx[2].MulticastAdddressFeedback` |
| c07.c01.c18.d20 | digital | `Nax.Tx[24].AutomaticInitiationEnabledFeedback` |
| c07.c01.c18.d25 | digital | `Nax.Tx[24].AutomaticInitiationDisabledFeedback` |
| c07.c01.c18.a105 | analog | `Nax.Tx[24].PortFeedback` |
| c07.c01.c18.a110 | analog | `Nax.Tx[24].EncodingSampleRateFeedback` |
| c07.c01.c18.a115 | analog | `Nax.Tx[24].EncodingFormatFeedback` |
| c07.c01.c18.a120 | analog | `Nax.Tx[24].BitRateFeedback` |
| c07.c01.c18.a125 | analog | `Nax.Tx[24].ChannelsFeedback` |
| c07.c01.c18.a130 | analog | `Nax.Tx[24].StreamStatusFeedback` |
| c07.c01.c18.s205 | serial | `Nax.Tx[24].SessionNameFeedback` |
| c07.c01.c18.s210 | serial | `Nax.Tx[24].SessionIdFeedback` |
| c07.c01.c18.s215 | serial | `Nax.Tx[24].MulticastAdddressFeedback` |
| c07.c02.c01.d20 | digital | `Nax.Rx[1].AutomaticInitiationEnabledFeedback` |
| c07.c02.c01.d25 | digital | `Nax.Rx[1].AutomaticInitiationDisabledFeedback` |
| c07.c02.c01.a110 | analog | `Nax.Rx[1].EncodingSampleRateFeedback` |
| c07.c02.c01.a115 | analog | `Nax.Rx[1].EncodingFormatFeedback` |
| c07.c02.c01.a120 | analog | `Nax.Rx[1].BitRateFeedback` |
| c07.c02.c01.a125 | analog | `Nax.Rx[1].ChannelsFeedback` |
| c07.c02.c01.a130 | analog | `Nax.Rx[1].StreamStatusFeedback` |
| c07.c02.c01.s205 | serial | `Nax.Rx[1].SessionNameFeedback` |
| c07.c02.c01.s215 | serial | `Nax.Rx[1].MulticastAdddressFeedback` |
| c07.c02.c02.d20 | digital | `Nax.Rx[2].AutomaticInitiationEnabledFeedback` |
| c07.c02.c02.d25 | digital | `Nax.Rx[2].AutomaticInitiationDisabledFeedback` |
| c07.c02.c02.a105 | analog | `Nax.Rx[2].PortFeedback` |
| c07.c02.c02.a110 | analog | `Nax.Rx[2].EncodingSampleRateFeedback` |
| c07.c02.c02.a115 | analog | `Nax.Rx[2].EncodingFormatFeedback` |
| c07.c02.c02.a120 | analog | `Nax.Rx[2].BitRateFeedback` |
| c07.c02.c02.a125 | analog | `Nax.Rx[2].ChannelsFeedback` |
| c07.c02.c02.a130 | analog | `Nax.Rx[2].StreamStatusFeedback` |
| c07.c02.c02.s205 | serial | `Nax.Rx[2].SessionNameFeedback` |
| c07.c02.c02.s215 | serial | `Nax.Rx[2].MulticastAdddressFeedback` |
| c07.c02.c08.d20 | digital | `Nax.Rx[8].AutomaticInitiationEnabledFeedback` |
| c07.c02.c08.d25 | digital | `Nax.Rx[8].AutomaticInitiationDisabledFeedback` |
| c07.c02.c08.a105 | analog | `Nax.Rx[8].PortFeedback` |
| c07.c02.c08.a110 | analog | `Nax.Rx[8].EncodingSampleRateFeedback` |
| c07.c02.c08.a115 | analog | `Nax.Rx[8].EncodingFormatFeedback` |
| c07.c02.c08.a120 | analog | `Nax.Rx[8].BitRateFeedback` |
| c07.c02.c08.a125 | analog | `Nax.Rx[8].ChannelsFeedback` |
| c07.c02.c08.a130 | analog | `Nax.Rx[8].StreamStatusFeedback` |
| c07.c02.c08.s205 | serial | `Nax.Rx[8].SessionNameFeedback` |
| c07.c02.c08.s215 | serial | `Nax.Rx[8].MulticastAdddressFeedback` |
| c09.a1 | analog | `Trigger.Triggers[1].OnDelayFeedback` |
| c09.a2 | analog | `Trigger.Triggers[2].OnDelayFeedback` |
| c09.a3 | analog | `Trigger.Triggers[3].OnDelayFeedback` |
| c09.a4 | analog | `Trigger.Triggers[4].OnDelayFeedback` |
| c09.a11 | analog | `Trigger.Triggers[2].OffDelayFeedback` |
| c09.a12 | analog | `Trigger.Triggers[3].OffDelayFeedback` |
| c09.a13 | analog | `Trigger.Triggers[4].OffDelayFeedback` |
| c0A.c01.d1 | digital | `Chimes.Chimes[1].PlayingFeedback` |
| c0A.c01.d2 | digital | `Chimes.Chimes[2].PlayingFeedback` |
| c0A.c01.d3 | digital | `Chimes.Chimes[3].PlayingFeedback` |
| c0A.c01.d4 | digital | `Chimes.Chimes[4].PlayingFeedback` |
| c0A.c01.d5 | digital | `Chimes.Chimes[5].PlayingFeedback` |
| c0A.c01.d6 | digital | `Chimes.Chimes[6].PlayingFeedback` |
| c0A.c01.d7 | digital | `Chimes.Chimes[7].PlayingFeedback` |
| c0A.c01.d8 | digital | `Chimes.Chimes[8].PlayingFeedback` |
| c0A.c01.d9 | digital | `Chimes.Chimes[9].PlayingFeedback` |
| c0A.c01.d10 | digital | `Chimes.Chimes[10].PlayingFeedback` |
| c0A.c01.d11 | digital | `Chimes.Chimes[11].PlayingFeedback` |
| c0A.c01.d12 | digital | `Chimes.Chimes[12].PlayingFeedback` |
| c0A.c01.d13 | digital | `Chimes.Chimes[13].PlayingFeedback` |
| c0A.c01.d14 | digital | `Chimes.Chimes[14].PlayingFeedback` |
| c0A.c01.d15 | digital | `Chimes.Chimes[15].PlayingFeedback` |
| c0A.c01.d16 | digital | `Chimes.Chimes[16].PlayingFeedback` |
| c0A.c01.d17 | digital | `Chimes.Chimes[17].PlayingFeedback` |
| c0A.c01.d18 | digital | `Chimes.Chimes[18].PlayingFeedback` |
| c0A.c01.d19 | digital | `Chimes.Chimes[19].PlayingFeedback` |
| c0A.c01.d20 | digital | `Chimes.Chimes[20].PlayingFeedback` |
| c0A.c01.d21 | digital | `Chimes.Chimes[21].PlayingFeedback` |
| c0A.c01.d22 | digital | `Chimes.Chimes[22].PlayingFeedback` |
| c0A.c01.d23 | digital | `Chimes.Chimes[23].PlayingFeedback` |
| c0A.c01.d24 | digital | `Chimes.Chimes[24].PlayingFeedback` |
| c0A.c01.d25 | digital | `Chimes.Chimes[25].PlayingFeedback` |
| c0A.c01.d26 | digital | `Chimes.Chimes[26].PlayingFeedback` |
| c0A.c01.d27 | digital | `Chimes.Chimes[27].PlayingFeedback` |
| c0A.c01.d28 | digital | `Chimes.Chimes[28].PlayingFeedback` |
| c0A.c01.d29 | digital | `Chimes.Chimes[29].PlayingFeedback` |
| c0A.c01.d30 | digital | `Chimes.Chimes[30].PlayingFeedback` |
| c0A.c01.d31 | digital | `Chimes.Chimes[31].PlayingFeedback` |
| c0A.c01.d32 | digital | `Chimes.Chimes[32].PlayingFeedback` |
| c0A.c01.d33 | digital | `Chimes.Chimes[33].PlayingFeedback` |
| c0A.c01.d34 | digital | `Chimes.Chimes[34].PlayingFeedback` |
| c0A.c01.d35 | digital | `Chimes.Chimes[35].PlayingFeedback` |
| c0A.c01.d36 | digital | `Chimes.Chimes[36].PlayingFeedback` |
| c0A.c01.d37 | digital | `Chimes.Chimes[37].PlayingFeedback` |
| c0A.c01.d38 | digital | `Chimes.Chimes[38].PlayingFeedback` |
| c0A.c01.d39 | digital | `Chimes.Chimes[39].PlayingFeedback` |
| c0A.c01.d40 | digital | `Chimes.Chimes[40].PlayingFeedback` |
| c0A.c01.a240 | analog | `Chimes.Chimes[1].ChimeZoneSelectionFeedback` |
| c0A.c01.a241 | analog | `Chimes.Chimes[2].ChimeZoneSelectionFeedback` |
| c0A.c01.a242 | analog | `Chimes.Chimes[3].ChimeZoneSelectionFeedback` |
| c0A.c01.a243 | analog | `Chimes.Chimes[4].ChimeZoneSelectionFeedback` |
| c0A.c01.a244 | analog | `Chimes.Chimes[5].ChimeZoneSelectionFeedback` |
| c0A.c01.a245 | analog | `Chimes.Chimes[6].ChimeZoneSelectionFeedback` |
| c0A.c01.a246 | analog | `Chimes.Chimes[7].ChimeZoneSelectionFeedback` |
| c0A.c01.a247 | analog | `Chimes.Chimes[8].ChimeZoneSelectionFeedback` |
| c0A.c01.a248 | analog | `Chimes.Chimes[9].ChimeZoneSelectionFeedback` |
| c0A.c01.a249 | analog | `Chimes.Chimes[10].ChimeZoneSelectionFeedback` |
| c0A.c01.a250 | analog | `Chimes.Chimes[11].ChimeZoneSelectionFeedback` |
| c0A.c01.a251 | analog | `Chimes.Chimes[12].ChimeZoneSelectionFeedback` |
| c0A.c01.a252 | analog | `Chimes.Chimes[13].ChimeZoneSelectionFeedback` |
| c0A.c01.a253 | analog | `Chimes.Chimes[14].ChimeZoneSelectionFeedback` |
| c0A.c01.a254 | analog | `Chimes.Chimes[15].ChimeZoneSelectionFeedback` |
| c0A.c01.a255 | analog | `Chimes.Chimes[16].ChimeZoneSelectionFeedback` |
| c0A.c01.a256 | analog | `Chimes.Chimes[17].ChimeZoneSelectionFeedback` |
| c0A.c01.a257 | analog | `Chimes.Chimes[18].ChimeZoneSelectionFeedback` |
| c0A.c01.a258 | analog | `Chimes.Chimes[19].ChimeZoneSelectionFeedback` |
| c0A.c01.a259 | analog | `Chimes.Chimes[20].ChimeZoneSelectionFeedback` |
| c0A.c01.a260 | analog | `Chimes.Chimes[21].ChimeZoneSelectionFeedback` |
| c0A.c01.a261 | analog | `Chimes.Chimes[22].ChimeZoneSelectionFeedback` |
| c0A.c01.a262 | analog | `Chimes.Chimes[23].ChimeZoneSelectionFeedback` |
| c0A.c01.a263 | analog | `Chimes.Chimes[24].ChimeZoneSelectionFeedback` |
| c0A.c01.a264 | analog | `Chimes.Chimes[25].ChimeZoneSelectionFeedback` |
| c0A.c01.a265 | analog | `Chimes.Chimes[26].ChimeZoneSelectionFeedback` |
| c0A.c01.a266 | analog | `Chimes.Chimes[27].ChimeZoneSelectionFeedback` |
| c0A.c01.a267 | analog | `Chimes.Chimes[28].ChimeZoneSelectionFeedback` |
| c0A.c01.a268 | analog | `Chimes.Chimes[29].ChimeZoneSelectionFeedback` |
| c0A.c01.a269 | analog | `Chimes.Chimes[30].ChimeZoneSelectionFeedback` |
| c0A.c01.a270 | analog | `Chimes.Chimes[31].ChimeZoneSelectionFeedback` |
| c0A.c01.a271 | analog | `Chimes.Chimes[32].ChimeZoneSelectionFeedback` |
| c0A.c01.a272 | analog | `Chimes.Chimes[33].ChimeZoneSelectionFeedback` |
| c0A.c01.a273 | analog | `Chimes.Chimes[34].ChimeZoneSelectionFeedback` |
| c0A.c01.a274 | analog | `Chimes.Chimes[35].ChimeZoneSelectionFeedback` |
| c0A.c01.a276 | analog | `Chimes.Chimes[37].ChimeZoneSelectionFeedback` |
| c0A.c01.a277 | analog | `Chimes.Chimes[38].ChimeZoneSelectionFeedback` |
| c0A.c01.a278 | analog | `Chimes.Chimes[39].ChimeZoneSelectionFeedback` |
| c0A.c01.a279 | analog | `Chimes.Chimes[40].ChimeZoneSelectionFeedback` |
| c0A.c01.s1 | serial | `Chimes.Chimes[1].NameFeedback` |
| c0A.c01.s2 | serial | `Chimes.Chimes[2].NameFeedback` |
| c0A.c01.s3 | serial | `Chimes.Chimes[3].NameFeedback` |
| c0A.c01.s4 | serial | `Chimes.Chimes[4].NameFeedback` |
| c0A.c01.s5 | serial | `Chimes.Chimes[5].NameFeedback` |
| c0A.c01.s6 | serial | `Chimes.Chimes[6].NameFeedback` |
| c0A.c01.s7 | serial | `Chimes.Chimes[7].NameFeedback` |
| c0A.c01.s8 | serial | `Chimes.Chimes[8].NameFeedback` |
| c0A.c01.s9 | serial | `Chimes.Chimes[9].NameFeedback` |
| c0A.c01.s10 | serial | `Chimes.Chimes[10].NameFeedback` |
| c0A.c01.s11 | serial | `Chimes.Chimes[11].NameFeedback` |
| c0A.c01.s12 | serial | `Chimes.Chimes[12].NameFeedback` |
| c0A.c01.s13 | serial | `Chimes.Chimes[13].NameFeedback` |
| c0A.c01.s14 | serial | `Chimes.Chimes[14].NameFeedback` |
| c0A.c01.s15 | serial | `Chimes.Chimes[15].NameFeedback` |
| c0A.c01.s16 | serial | `Chimes.Chimes[16].NameFeedback` |
| c0A.c01.s17 | serial | `Chimes.Chimes[17].NameFeedback` |
| c0A.c01.s18 | serial | `Chimes.Chimes[18].NameFeedback` |
| c0A.c01.s19 | serial | `Chimes.Chimes[19].NameFeedback` |
| c0A.c01.s20 | serial | `Chimes.Chimes[20].NameFeedback` |
| c0A.c01.s22 | serial | `Chimes.Chimes[22].NameFeedback` |
| c0A.c01.s23 | serial | `Chimes.Chimes[23].NameFeedback` |
| c0A.c01.s24 | serial | `Chimes.Chimes[24].NameFeedback` |
| c0A.c01.s25 | serial | `Chimes.Chimes[25].NameFeedback` |
| c0A.c01.s26 | serial | `Chimes.Chimes[26].NameFeedback` |
| c0A.c01.s27 | serial | `Chimes.Chimes[27].NameFeedback` |
| c0A.c01.s28 | serial | `Chimes.Chimes[28].NameFeedback` |
| c0A.c01.s29 | serial | `Chimes.Chimes[29].NameFeedback` |
| c0A.c01.s30 | serial | `Chimes.Chimes[30].NameFeedback` |
| c0A.c01.s31 | serial | `Chimes.Chimes[31].NameFeedback` |
| c0A.c01.s32 | serial | `Chimes.Chimes[32].NameFeedback` |
| c0A.c01.s33 | serial | `Chimes.Chimes[33].NameFeedback` |
| c0A.c01.s34 | serial | `Chimes.Chimes[34].NameFeedback` |
| c0A.c01.s35 | serial | `Chimes.Chimes[35].NameFeedback` |
| c0A.c01.s36 | serial | `Chimes.Chimes[36].NameFeedback` |
| c0A.c01.s37 | serial | `Chimes.Chimes[37].NameFeedback` |
| c0A.c01.s38 | serial | `Chimes.Chimes[38].NameFeedback` |
| c0A.c01.s39 | serial | `Chimes.Chimes[39].NameFeedback` |
| c0A.c01.s40 | serial | `Chimes.Chimes[40].NameFeedback` |

Sent with no property change in the program:

- device digital: 206-220; analog: 1-120, 125, 200-220, 242-278; serial: 1-120, 205, 210, 215
- c06.c01 digital: 1-3, 5, 7, 9, 11-13, 15-17, 19-32, 49, 56-59, 61, 63-64, 81-89, 91-99, 101-109, 111-112; analog: 3-4, 8-9, 13-14, 18-27, 29-39, 41-49, 52-141; serial: 1-5, 7-141
- c06.c02 digital: 1-3, 5, 7, 9, 11-13, 15-17, 19-32, 49, 56-59, 61, 63-64, 81-89, 91-99, 101-109, 111-112; analog: 2-4, 8-9, 13-14, 18-27, 29-39, 41-49, 52-141; serial: 1-5, 7-141
- c06.c08 digital: 1-3, 5, 7, 9, 11-13, 15-17, 19-32, 49, 56-59, 61, 63-64, 81-89, 91-99, 101-109, 111-112; analog: 3-4, 8-9, 13-14, 18-27, 29-39, 41-49, 52-141; serial: 1-5, 7-141
- c07 digital: 1-4, 6-9, 11-16; analog: 1-104, 106-145; serial: 1-145
- c05.c01.c01 digital: 2-5, 7-10, 12-15, 17-20, 22-32, 177-189, 192, 209-214, 217-224; analog: 2-3, 5-12, 15-20, 23-27, 30-36, 38-44, 47-59, 61-74, 76-256; serial: 6-19, 25-29, 31-49, 51-54, 57-70, 87-139, 156-256
- c05.c02.c01 digital: 2-5, 7-10, 12-15, 17-20, 22-32, 177-189, 192, 209-214, 217-224; analog: 2-12, 15-20, 23-27, 30-36, 38-44, 47-59, 61-74, 76-256; serial: 6-19, 25-29, 31-49, 51-54, 57-70, 87-139, 156-256
- c05.c08.c01 digital: 2-5, 7-10, 12-15, 17-20, 22-32, 177-189, 192, 209-214, 217-224; analog: 2-3, 5-12, 15-20, 23-27, 30-36, 38-44, 47-59, 61-74, 76-256; serial: 6-19, 25-29, 31-49, 51-54, 57-70, 83, 87-139, 156-256
- c09 digital: (none); analog: 5-10, 14-120; serial: 1-120
- c0A.c01 digital: 41-48; analog: 1-239, 275, 280-319; serial: 21, 41-319
- c03 digital: (none); analog: 1-120; serial: 9-50, 59-120
- c04 digital: 9-19, 28-32, 49-59, 61, 63, 65, 67, 69, 71, 73, 75-80; analog: 9-120; serial: 1-120
- c07.c01.c01 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-209, 211-214, 216-255
- c07.c01.c02 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-209, 211-214, 216-255
- c07.c01.c18 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-209, 211-214, 216-255
- c07.c02.c01 digital: 17-19, 21-24, 26-32; analog: 1-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-214, 216-255
- c07.c02.c02 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-214, 216-255
- c07.c02.c08 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-214, 216-255

## Unknown frames not caused by a command

(none)
