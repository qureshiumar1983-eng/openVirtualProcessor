# DmNaxAudIoCommercial join map (CIP probe sweep)

Generated 2027-01-02T03:22:03.2820512-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmNaxAudIoCommercial` at IP ID 11, slot 1 |
| Tested | The first 2 and the last of each set of inputs, outputs or ports |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 299 commands, 543 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c02.c01 | `Mixer[1]` |
| c02.c02 | `Mixer[2]` |
| c02.c04 | `Mixer[4]` |
| c06.c01 | `Zones[1]` |
| c06.c02 | `Zones[2]` |
| c06.c04 | `Zones[4]` |
| c07 | `Nax` |
| c03 | `Naming.Sources[1]` |
| c04 | `Sources.Sources[1]` |
| c07.c01.c01 | `Nax.Tx[1]` |
| c07.c02.c01 | `Nax.Rx[1]` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Mixer[1].SourceSetRoute(index)` | c02.c01.d1 | digital | 1 → true; 1 → false |
| `Mixer[1].SourceSetRoute(index)` | c02.c01.d3 | digital | 2 → true; 2 → false |
| `Mixer[1].SourceSetRoute(index)` | c02.c01.d5 | digital | 3 → true; 3 → false |
| `Mixer[1].SourceSetRoute(index)` | c02.c01.d7 | digital | 4 → true; 4 → false |
| `Mixer[1].SourceClearRoute(index)` | c02.c01.d2 | digital | 1 → true; 1 → false |
| `Mixer[1].SourceClearRoute(index)` | c02.c01.d4 | digital | 2 → true; 2 → false |
| `Mixer[1].SourceClearRoute(index)` | c02.c01.d6 | digital | 3 → true; 3 → false |
| `Mixer[1].SourceClearRoute(index)` | c02.c01.d8 | digital | 4 → true; 4 → false |
| `Mixer[2].SourceSetRoute(index)` | c02.c02.d1 | digital | 1 → true; 1 → false |
| `Mixer[2].SourceSetRoute(index)` | c02.c02.d3 | digital | 2 → true; 2 → false |
| `Mixer[2].SourceSetRoute(index)` | c02.c02.d5 | digital | 3 → true; 3 → false |
| `Mixer[2].SourceSetRoute(index)` | c02.c02.d7 | digital | 4 → true; 4 → false |
| `Mixer[2].SourceClearRoute(index)` | c02.c02.d2 | digital | 1 → true; 1 → false |
| `Mixer[2].SourceClearRoute(index)` | c02.c02.d4 | digital | 2 → true; 2 → false |
| `Mixer[2].SourceClearRoute(index)` | c02.c02.d6 | digital | 3 → true; 3 → false |
| `Mixer[2].SourceClearRoute(index)` | c02.c02.d8 | digital | 4 → true; 4 → false |
| `Mixer[4].SourceSetRoute(index)` | c02.c04.d1 | digital | 1 → true; 1 → false |
| `Mixer[4].SourceSetRoute(index)` | c02.c04.d3 | digital | 2 → true; 2 → false |
| `Mixer[4].SourceSetRoute(index)` | c02.c04.d5 | digital | 3 → true; 3 → false |
| `Mixer[4].SourceSetRoute(index)` | c02.c04.d7 | digital | 4 → true; 4 → false |
| `Mixer[4].SourceClearRoute(index)` | c02.c04.d2 | digital | 1 → true; 1 → false |
| `Mixer[4].SourceClearRoute(index)` | c02.c04.d4 | digital | 2 → true; 2 → false |
| `Mixer[4].SourceClearRoute(index)` | c02.c04.d6 | digital | 3 → true; 3 → false |
| `Mixer[4].SourceClearRoute(index)` | c02.c04.d8 | digital | 4 → true; 4 → false |
| `Zones[1].Volume` | c06.c01.a1 | analog | 1012 → 1012; 7 → 7 |
| `Zones[1].MinVolume` | c06.c01.a5 | analog | 1013 → 1013; 7 → 7 |
| `Zones[1].MaxVolume` | c06.c01.a6 | analog | 1014 → 1014; 7 → 7 |
| `Zones[1].StartupVolume` | c06.c01.a7 | analog | 1015 → 1015; 7 → 7 |
| `Zones[1].Bass` | c06.c01.a10 | analog | 1016 → 1016; 7 → 7 |
| `Zones[1].Treble` | c06.c01.a11 | analog | 1017 → 1017; 7 → 7 |
| `Zones[1].Balance` | c06.c01.a12 | analog | 1018 → 1018; 7 → 7 |
| `Zones[1].OutputBusVolumeOffset` | c06.c01.a17 | analog | 1022 → 1022; 7 → 7 |
| `Zones[1].MuteOn` | c06.c01.d4 | digital | call → true, false |
| `Zones[1].MuteOff` | c06.c01.d5 | digital | call → true, false |
| `Zones[1].MonoOn` | c06.c01.d6 | digital | call → true, false |
| `Zones[1].MonoOff` | c06.c01.d7 | digital | call → true, false |
| `Zones[1].LoudnessOn` | c06.c01.d8 | digital | call → true, false |
| `Zones[1].LoudnessOff` | c06.c01.d9 | digital | call → true, false |
| `Zones[2].Volume` | c06.c02.a1 | analog | 1030 → 1030; 7 → 7 |
| `Zones[2].MinVolume` | c06.c02.a5 | analog | 1031 → 1031; 7 → 7 |
| `Zones[2].MaxVolume` | c06.c02.a6 | analog | 1032 → 1032; 7 → 7 |
| `Zones[2].StartupVolume` | c06.c02.a7 | analog | 1033 → 1033; 7 → 7 |
| `Zones[2].Bass` | c06.c02.a10 | analog | 1034 → 1034; 7 → 7 |
| `Zones[2].Treble` | c06.c02.a11 | analog | 1035 → 1035; 7 → 7 |
| `Zones[2].Balance` | c06.c02.a12 | analog | 1036 → 1036; 7 → 7 |
| `Zones[2].OutputBusVolumeOffset` | c06.c02.a17 | analog | 1040 → 1040; 7 → 7 |
| `Zones[2].MuteOn` | c06.c02.d4 | digital | call → true, false |
| `Zones[2].MuteOff` | c06.c02.d5 | digital | call → true, false |
| `Zones[2].MonoOn` | c06.c02.d6 | digital | call → true, false |
| `Zones[2].MonoOff` | c06.c02.d7 | digital | call → true, false |
| `Zones[2].LoudnessOn` | c06.c02.d8 | digital | call → true, false |
| `Zones[2].LoudnessOff` | c06.c02.d9 | digital | call → true, false |
| `Zones[4].Volume` | c06.c04.a1 | analog | 1048 → 1048; 7 → 7 |
| `Zones[4].MinVolume` | c06.c04.a5 | analog | 1049 → 1049; 7 → 7 |
| `Zones[4].MaxVolume` | c06.c04.a6 | analog | 1050 → 1050; 7 → 7 |
| `Zones[4].StartupVolume` | c06.c04.a7 | analog | 1051 → 1051; 7 → 7 |
| `Zones[4].Bass` | c06.c04.a10 | analog | 1052 → 1052; 7 → 7 |
| `Zones[4].Treble` | c06.c04.a11 | analog | 1053 → 1053; 7 → 7 |
| `Zones[4].Balance` | c06.c04.a12 | analog | 1054 → 1054; 7 → 7 |
| `Zones[4].OutputBusVolumeOffset` | c06.c04.a17 | analog | 1058 → 1058; 7 → 7 |
| `Zones[4].MuteOn` | c06.c04.d4 | digital | call → true, false |
| `Zones[4].MuteOff` | c06.c04.d5 | digital | call → true, false |
| `Zones[4].MonoOn` | c06.c04.d6 | digital | call → true, false |
| `Zones[4].MonoOff` | c06.c04.d7 | digital | call → true, false |
| `Zones[4].LoudnessOn` | c06.c04.d8 | digital | call → true, false |
| `Zones[4].LoudnessOff` | c06.c04.d9 | digital | call → true, false |
| `Nax.PtpClockPriority` | c07.a105 | analog | 1061 → 1061; 7 → 7 |
| `Nax.SapForceEnable` | c07.d5 | digital | call → true, false |
| `Nax.SapForceDisable` | c07.d10 | digital | call → true, false |
| `Naming.Sources[1].Name` | c03.s1 | serial | s63-test → s63-test; s63-other → s63-other |
| `Naming.Sources[2].Name` | c03.s2 | serial | s64-test → s64-test; s64-other → s64-other |
| `Naming.Sources[4].Name` | c03.s4 | serial | s65-test → s65-test; s65-other → s65-other |
| `Naming.Zones[1].Name` | c03.s51 | serial | s66-test → s66-test; s66-other → s66-other |
| `Naming.Zones[2].Name` | c03.s52 | serial | s67-test → s67-test; s67-other → s67-other |
| `Naming.Zones[4].Name` | c03.s54 | serial | s68-test → s68-test; s68-other → s68-other |
| `Sources.Sources[1].Compensation` | c04.a1 | analog | 1069 → 1069; 7 → 7 |
| `Sources.Sources[1].MuteOn` | c04.d60 | digital | call → true, false |
| `Sources.Sources[1].MuteOff` | c04.d61 | digital | call → true, false |
| `Sources.Sources[2].Compensation` | c04.a2 | analog | 1070 → 1070; 7 → 7 |
| `Sources.Sources[2].MuteOn` | c04.d62 | digital | call → true, false |
| `Sources.Sources[2].MuteOff` | c04.d63 | digital | call → true, false |
| `Sources.Sources[4].Compensation` | c04.a4 | analog | 1071 → 1071; 7 → 7 |
| `Sources.Sources[4].MuteOn` | c04.d66 | digital | call → true, false |
| `Sources.Sources[4].MuteOff` | c04.d67 | digital | call → true, false |
| `Nax.Tx[1].Port` | c07.c01.c01.a105 | analog | 1072 → 1072; 7 → 7 |
| `Nax.Tx[1].SessionName` | c07.c01.c01.s205 | serial | s73-test → s73-test; s73-other → s73-other |
| `Nax.Tx[1].MulticastAddress` | c07.c01.c01.s215 | serial | s74-test → s74-test; s74-other → s74-other |
| `Nax.Tx[1].AutomaticInitiationEnable` | c07.c01.c01.d20 | digital | call → true, false |
| `Nax.Tx[1].AutomaticInitiationDisable` | c07.c01.c01.d25 | digital | call → true, false |
| `Nax.Tx[1].StartStream` | c07.c01.c01.d30 | digital | call → true, false |
| `Nax.Tx[1].StopStream` | c07.c01.c01.d35 | digital | call → true, false |
| `Nax.Rx[1].Port` | c07.c02.c01.a105 | analog | 1075 → 1075; 7 → 7 |
| `Nax.Rx[1].SessionName` | c07.c02.c01.s205 | serial | s76-test → s76-test; s76-other → s76-other |
| `Nax.Rx[1].MulticastAddress` | c07.c02.c01.s215 | serial | s77-test → s77-test; s77-other → s77-other |
| `Nax.Rx[1].AutomaticInitiationEnable` | c07.c02.c01.d20 | digital | call → true, false |
| `Nax.Rx[1].AutomaticInitiationDisable` | c07.c02.c01.d25 | digital | call → true, false |
| `Nax.Rx[1].StartStream` | c07.c02.c01.d30 | digital | call → true, false |
| `Nax.Rx[1].StopStream` | c07.c02.c01.d35 | digital | call → true, false |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

- `Zones[1].ChimeVolume`: Attempt to set UShortValue of NullSig
- `Zones[1].ZoneConfiguration`: Attempt to read UShortValue of NullSig
- `Zones[1].CastingName`: Attempt to set StringValue of NullSig
- `Zones[1].OutputBus`: Attempt to set UShortValue of NullSig
- `Zones[1].Source`: Set Method not found for 'Source'
- `Zones[1].ToneProfile`: Object reference not set to an instance of an object.
- `Zones[1].NightMode`: Object reference not set to an instance of an object.
- `Zones[1].EQSelection`: Object reference not set to an instance of an object.
- `Zones[1].DoorbellVolume`: Set Method not found for 'DoorbellVolume'
- `Zones[1].Name`: Set Method not found for 'Name'
- `Zones[1].DoNotDisturbOn`: Attempt to set BoolValue of NullSig
- `Zones[1].DoNotDisturbOff`: Attempt to set BoolValue of NullSig
- `Zones[1].DuckingOn`: Attempt to set BoolValue of NullSig
- `Zones[1].DuckingOff`: Attempt to set BoolValue of NullSig
- `Zones[1].ZoneAmplifierEnable`: Attempt to set BoolValue of NullSig
- `Zones[1].ZoneAmplifierDisable`: Attempt to set BoolValue of NullSig
- `Zones[1].AirPlayEnable`: Attempt to set BoolValue of NullSig
- `Zones[1].AirPlayDisable`: Attempt to set BoolValue of NullSig
- `Zones[1].EnableSpotifyConnect`: Attempt to set BoolValue of NullSig
- `Zones[1].DisableSpotifyConnect`: Attempt to set BoolValue of NullSig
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
- `Zones[2].ChimeVolume`: Attempt to set UShortValue of NullSig
- `Zones[2].ZoneConfiguration`: Attempt to read UShortValue of NullSig
- `Zones[2].CastingName`: Attempt to set StringValue of NullSig
- `Zones[2].OutputBus`: Attempt to set UShortValue of NullSig
- `Zones[2].Source`: Set Method not found for 'Source'
- `Zones[2].ToneProfile`: Object reference not set to an instance of an object.
- `Zones[2].NightMode`: Object reference not set to an instance of an object.
- `Zones[2].EQSelection`: Object reference not set to an instance of an object.
- `Zones[2].DoorbellVolume`: Set Method not found for 'DoorbellVolume'
- `Zones[2].Name`: Set Method not found for 'Name'
- `Zones[2].DoNotDisturbOn`: Attempt to set BoolValue of NullSig
- `Zones[2].DoNotDisturbOff`: Attempt to set BoolValue of NullSig
- `Zones[2].DuckingOn`: Attempt to set BoolValue of NullSig
- `Zones[2].DuckingOff`: Attempt to set BoolValue of NullSig
- `Zones[2].ZoneAmplifierEnable`: Attempt to set BoolValue of NullSig
- `Zones[2].ZoneAmplifierDisable`: Attempt to set BoolValue of NullSig
- `Zones[2].AirPlayEnable`: Attempt to set BoolValue of NullSig
- `Zones[2].AirPlayDisable`: Attempt to set BoolValue of NullSig
- `Zones[2].EnableSpotifyConnect`: Attempt to set BoolValue of NullSig
- `Zones[2].DisableSpotifyConnect`: Attempt to set BoolValue of NullSig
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
- `Zones[4].ChimeVolume`: Attempt to set UShortValue of NullSig
- `Zones[4].ZoneConfiguration`: Attempt to read UShortValue of NullSig
- `Zones[4].CastingName`: Attempt to set StringValue of NullSig
- `Zones[4].OutputBus`: Attempt to set UShortValue of NullSig
- `Zones[4].Source`: Set Method not found for 'Source'
- `Zones[4].ToneProfile`: Object reference not set to an instance of an object.
- `Zones[4].NightMode`: Object reference not set to an instance of an object.
- `Zones[4].EQSelection`: Object reference not set to an instance of an object.
- `Zones[4].DoorbellVolume`: Set Method not found for 'DoorbellVolume'
- `Zones[4].Name`: Set Method not found for 'Name'
- `Zones[4].DoNotDisturbOn`: Attempt to set BoolValue of NullSig
- `Zones[4].DoNotDisturbOff`: Attempt to set BoolValue of NullSig
- `Zones[4].DuckingOn`: Attempt to set BoolValue of NullSig
- `Zones[4].DuckingOff`: Attempt to set BoolValue of NullSig
- `Zones[4].ZoneAmplifierEnable`: Attempt to set BoolValue of NullSig
- `Zones[4].ZoneAmplifierDisable`: Attempt to set BoolValue of NullSig
- `Zones[4].AirPlayEnable`: Attempt to set BoolValue of NullSig
- `Zones[4].AirPlayDisable`: Attempt to set BoolValue of NullSig
- `Zones[4].EnableSpotifyConnect`: Attempt to set BoolValue of NullSig
- `Zones[4].DisableSpotifyConnect`: Attempt to set BoolValue of NullSig
- `Zones[4].LedFaultIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[4].LedFaultIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[4].LedPowerIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[4].LedPowerIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[4].LedSignalDetectIndicationEnabled`: Attempt to set BoolValue of NullSig
- `Zones[4].LedSignalDetectIndicationDisabled`: Attempt to set BoolValue of NullSig
- `Zones[4].CrestronDRCOn`: Object reference not set to an instance of an object.
- `Zones[4].CrestronDRCOff`: Object reference not set to an instance of an object.
- `Zones[4].DoorbellEnableOn`: Object reference not set to an instance of an object.
- `Zones[4].DoorbellEnableOff`: Object reference not set to an instance of an object.
- `Nax.TsReferenceClockValue`: Attempt to set StringValue of NullSig

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d18800 | digital | `ExtenderUpdateStatusReservedSigs.DeviceReadyPulse` |
| c02.c01.d1 | digital | `Mixer[1].SourceRoutedFeedback[1]` |
| c02.c01.d3 | digital | `Mixer[1].SourceRoutedFeedback[2]` |
| c02.c01.d5 | digital | `Mixer[1].SourceRoutedFeedback[3]` |
| c02.c01.d7 | digital | `Mixer[1].SourceRoutedFeedback[4]` |
| c02.c01.a1 | analog | `Mixer[1].SourceFeedback[1]` |
| c02.c01.a2 | analog | `Mixer[1].SourceFeedback[2]` |
| c02.c01.a3 | analog | `Mixer[1].SourceFeedback[3]` |
| c02.c01.a4 | analog | `Mixer[1].SourceFeedback[4]` |
| c02.c02.d1 | digital | `Mixer[2].SourceRoutedFeedback[1]` |
| c02.c02.d3 | digital | `Mixer[2].SourceRoutedFeedback[2]` |
| c02.c02.d5 | digital | `Mixer[2].SourceRoutedFeedback[3]` |
| c02.c02.d7 | digital | `Mixer[2].SourceRoutedFeedback[4]` |
| c02.c02.a1 | analog | `Mixer[2].SourceFeedback[1]` |
| c02.c02.a2 | analog | `Mixer[2].SourceFeedback[2]` |
| c02.c02.a3 | analog | `Mixer[2].SourceFeedback[3]` |
| c02.c02.a4 | analog | `Mixer[2].SourceFeedback[4]` |
| c02.c04.d1 | digital | `Mixer[4].SourceRoutedFeedback[1]` |
| c02.c04.d3 | digital | `Mixer[4].SourceRoutedFeedback[2]` |
| c02.c04.d5 | digital | `Mixer[4].SourceRoutedFeedback[3]` |
| c02.c04.d7 | digital | `Mixer[4].SourceRoutedFeedback[4]` |
| c02.c04.a1 | analog | `Mixer[4].SourceFeedback[1]` |
| c02.c04.a2 | analog | `Mixer[4].SourceFeedback[2]` |
| c02.c04.a3 | analog | `Mixer[4].SourceFeedback[3]` |
| c02.c04.a4 | analog | `Mixer[4].SourceFeedback[4]` |
| c03.s1 | serial | `Naming.Sources[1].NameFeedback` |
| c03.s2 | serial | `Naming.Sources[2].NameFeedback` |
| c03.s3 | serial | `Naming.Sources[3].NameFeedback` |
| c03.s4 | serial | `Naming.Sources[4].NameFeedback` |
| c03.s51 | serial | `Naming.Zones[1].NameFeedback` |
| c03.s52 | serial | `Naming.Zones[2].NameFeedback` |
| c03.s53 | serial | `Naming.Zones[3].NameFeedback` |
| c03.s54 | serial | `Naming.Zones[4].NameFeedback` |
| c04.d1 | digital | `Sources.Sources[1].SignalPresentFeedback` |
| c04.d2 | digital | `Sources.Sources[2].SignalPresentFeedback` |
| c04.d3 | digital | `Sources.Sources[3].SignalPresentFeedback` |
| c04.d4 | digital | `Sources.Sources[4].SignalPresentFeedback` |
| c04.d20 | digital | `Sources.Sources[1].ClippingDetectedFeedback` |
| c04.d21 | digital | `Sources.Sources[2].ClippingDetectedFeedback` |
| c04.d22 | digital | `Sources.Sources[3].ClippingDetectedFeedback` |
| c04.d23 | digital | `Sources.Sources[4].ClippingDetectedFeedback` |
| c04.d60 | digital | `Sources.Sources[1].MuteOnFeedback` |
| c04.d62 | digital | `Sources.Sources[2].MuteOnFeedback` |
| c04.d64 | digital | `Sources.Sources[3].MuteOnFeedback` |
| c04.d66 | digital | `Sources.Sources[4].MuteOnFeedback` |
| c04.a1 | analog | `Sources.Sources[1].CompensationFeedback` |
| c04.a2 | analog | `Sources.Sources[2].CompensationFeedback` |
| c04.a3 | analog | `Sources.Sources[3].CompensationFeedback` |
| c04.a4 | analog | `Sources.Sources[4].CompensationFeedback` |
| c06.c01.d4 | digital | `Zones[1].MuteOnFeedback` |
| c06.c01.d6 | digital | `Zones[1].MonoOnFeedback` |
| c06.c01.d8 | digital | `Zones[1].LoudnessOnFeedback` |
| c06.c01.d54 | digital | `Zones[1].ClippingFeedback` |
| c06.c01.d55 | digital | `Zones[1].SignalPresentFeedback` |
| c06.c01.a1 | analog | `Zones[1].VolumeFeedback` |
| c06.c01.a2 | analog | `Zones[1].VolumedBFeedback` |
| c06.c01.a5 | analog | `Zones[1].MinVolumeFeedback` |
| c06.c01.a6 | analog | `Zones[1].MaxVolumeFeedback` |
| c06.c01.a7 | analog | `Zones[1].StartupVolumeFeedback` |
| c06.c01.a10 | analog | `Zones[1].BassFeedback` |
| c06.c01.a11 | analog | `Zones[1].TrebleFeedback` |
| c06.c01.a12 | analog | `Zones[1].BalanceFeedback` |
| c06.c01.a17 | analog | `Zones[1].OutputBusVolumeOffsetFeedback` |
| c06.c02.d4 | digital | `Zones[2].MuteOnFeedback` |
| c06.c02.d6 | digital | `Zones[2].MonoOnFeedback` |
| c06.c02.d8 | digital | `Zones[2].LoudnessOnFeedback` |
| c06.c02.d54 | digital | `Zones[2].ClippingFeedback` |
| c06.c02.d55 | digital | `Zones[2].SignalPresentFeedback` |
| c06.c02.a1 | analog | `Zones[2].VolumeFeedback` |
| c06.c02.a2 | analog | `Zones[2].VolumedBFeedback` |
| c06.c02.a5 | analog | `Zones[2].MinVolumeFeedback` |
| c06.c02.a6 | analog | `Zones[2].MaxVolumeFeedback` |
| c06.c02.a7 | analog | `Zones[2].StartupVolumeFeedback` |
| c06.c02.a10 | analog | `Zones[2].BassFeedback` |
| c06.c02.a11 | analog | `Zones[2].TrebleFeedback` |
| c06.c02.a12 | analog | `Zones[2].BalanceFeedback` |
| c06.c02.a17 | analog | `Zones[2].OutputBusVolumeOffsetFeedback` |
| c06.c04.d4 | digital | `Zones[4].MuteOnFeedback` |
| c06.c04.d6 | digital | `Zones[4].MonoOnFeedback` |
| c06.c04.d8 | digital | `Zones[4].LoudnessOnFeedback` |
| c06.c04.d54 | digital | `Zones[4].ClippingFeedback` |
| c06.c04.d55 | digital | `Zones[4].SignalPresentFeedback` |
| c06.c04.a1 | analog | `Zones[4].VolumeFeedback` |
| c06.c04.a2 | analog | `Zones[4].VolumedBFeedback` |
| c06.c04.a5 | analog | `Zones[4].MinVolumeFeedback` |
| c06.c04.a6 | analog | `Zones[4].MaxVolumeFeedback` |
| c06.c04.a7 | analog | `Zones[4].StartupVolumeFeedback` |
| c06.c04.a10 | analog | `Zones[4].BassFeedback` |
| c06.c04.a11 | analog | `Zones[4].TrebleFeedback` |
| c06.c04.a12 | analog | `Zones[4].BalanceFeedback` |
| c06.c04.a17 | analog | `Zones[4].OutputBusVolumeOffsetFeedback` |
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
| c07.c02.c01.d20 | digital | `Nax.Rx[1].AutomaticInitiationEnabledFeedback` |
| c07.c02.c01.d25 | digital | `Nax.Rx[1].AutomaticInitiationDisabledFeedback` |
| c07.c02.c01.a105 | analog | `Nax.Rx[1].PortFeedback` |
| c07.c02.c01.a110 | analog | `Nax.Rx[1].EncodingSampleRateFeedback` |
| c07.c02.c01.a115 | analog | `Nax.Rx[1].EncodingFormatFeedback` |
| c07.c02.c01.a120 | analog | `Nax.Rx[1].BitRateFeedback` |
| c07.c02.c01.a125 | analog | `Nax.Rx[1].ChannelsFeedback` |
| c07.c02.c01.a130 | analog | `Nax.Rx[1].StreamStatusFeedback` |
| c07.c02.c01.s205 | serial | `Nax.Rx[1].SessionNameFeedback` |
| c07.c02.c01.s215 | serial | `Nax.Rx[1].MulticastAdddressFeedback` |

Sent with no property change in the program:

- device digital: 208-220; analog: 1-120, 200-220; serial: 1-120
- c02.c01 digital: 2, 4, 6, 8-16; analog: 5-120; serial: 1-120
- c02.c02 digital: 2, 4, 6, 8-16; analog: 5-120; serial: 1-120
- c02.c04 digital: 2, 4, 6, 8-16; analog: 5-120; serial: 1-120
- c06.c01 digital: 1-3, 5, 7, 9-16, 49-53, 56-64; analog: 3-4, 8-9, 13-16, 18-120; serial: 1-120
- c06.c02 digital: 1-3, 5, 7, 9-16, 49-53, 56-64; analog: 3-4, 8-9, 13-16, 18-120; serial: 1-120
- c06.c04 digital: 1-3, 5, 7, 9-16, 49-53, 56-64; analog: 3-4, 8-9, 13-16, 18-120; serial: 1-120
- c07 digital: 1-4, 6-9, 11-16; analog: 1-104, 106-145; serial: 1-145
- c03 digital: (none); analog: 1-120; serial: 5-50, 55-120
- c04 digital: 5-19, 24-32, 49-59, 61, 63, 65, 67-80; analog: 5-120; serial: 1-120
- c07.c01.c01 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-209, 211-214, 216-255
- c07.c02.c01 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-214, 216-255

## Unknown frames not caused by a command

(none)
