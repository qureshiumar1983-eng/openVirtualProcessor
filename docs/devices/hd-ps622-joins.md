# HdPs622 join map (CIP probe sweep)

Generated 2027-01-01T16:54:19.2762473-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `HdPs622` at IP ID 11, slot 1 |
| Tested | The first 2 and the last of each set of inputs, outputs or ports |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 868 commands, 1731 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c02.c03.c01 | `AnalogAuxiliaryMixer[1]` |
| c02.c03.c02 | `AnalogAuxiliaryMixer[2]` |
| c03 | `Network` |
| c01.c07 | `DmLiteInputs[1].InputPort` |
| c01.c08 | `DmLiteInputs[2].InputPort` |
| c02.c01.c06 | `HdmiDmLiteOutputs[1].Mixer` |
| c02.c01 | `HdmiDmLiteOutputs[1].OutputPort` |
| c02.c01.c03 | `HdmiDmLiteOutputs[1].TextOverlay` |
| c02.c01.c04 | `HdmiDmLiteOutputs[1].BackgroundImage` |
| c02.c01.c05 | `HdmiDmLiteOutputs[1].ImageOverlay` |
| c02.c02.c06 | `HdmiDmLiteOutputs[2].Mixer` |
| c02.c02 | `HdmiDmLiteOutputs[2].OutputPort` |
| c02.c02.c03 | `HdmiDmLiteOutputs[2].TextOverlay` |
| c02.c02.c04 | `HdmiDmLiteOutputs[2].BackgroundImage` |
| c02.c02.c05 | `HdmiDmLiteOutputs[2].ImageOverlay` |
| c01.c01 | `HdmiInputs[1].InputPort` |
| c01.c02 | `HdmiInputs[2].InputPort` |
| c01.c06 | `HdmiInputs[6].InputPort` |
| c01.c09 | `Audio.MicrophoneLineChannels[1]` |
| c02.c01.c01 | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort` |
| c02.c01.c02 | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort` |
| c02.c01.c04.c01 | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage` |
| c02.c01.c04.c02 | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage` |
| c02.c01.c05.c01 | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage` |
| c02.c01.c05.c02 | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage` |
| c02.c02.c01 | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort` |
| c02.c02.c02 | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort` |
| c02.c02.c04.c01 | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage` |
| c02.c02.c04.c02 | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage` |
| c02.c02.c05.c01 | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage` |
| c02.c02.c05.c02 | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Device.EnableIsolateNetwork` | d2 | digital | call → true, false |
| `Device.DisableIsolateNetwork` | d3 | digital | call → true, false |
| `Device.AutoRouteOn` | d11 | digital | call → true, false |
| `Device.AutoRouteOff` | d12 | digital | call → true, false |
| `Device.PriorityRouteOn` | d13 | digital | call → true, false |
| `Device.PriorityRouteOff` | d14 | digital | call → true, false |
| `Device.FollowOutputOn` | d15 | digital | call → true, false |
| `Device.FollowOutputOff` | d16 | digital | call → true, false |
| `Device.EnableFrontPanelLock` | d21 | digital | call → true, false |
| `Device.DisableFrontPanelLock` | d22 | digital | call → true, false |
| `Device.EnableFrontPanelLed` | d24 | digital | call → true, false |
| `Device.DisableFrontPanelLed` | d25 | digital | call → true, false |
| `Device.EnableUsbPort` | d26 | digital | call → true, false |
| `Device.DisableUsbPort` | d27 | digital | call → true, false |
| `Device.DownloadConfiguration` | d51 | digital | call → true, false |
| `Device.UploadConfiguration` | d52 | digital | call → true, false |
| `DmLiteInputs[1].Name` | s7 | serial | s4-test → s4-test; s4-other → s4-other |
| `DmLiteInputs[2].Name` | s8 | serial | s5-test → s5-test; s5-other → s5-other |
| `HdmiDmLiteOutputs[1].Name` | s11 | serial | s6-test → s6-test; s6-other → s6-other |
| `HdmiDmLiteOutputs[2].Name` | s12 | serial | s8-test → s8-test; s8-other → s8-other |
| `HdmiInputs[1].Name` | s1 | serial | s10-test → s10-test; s10-other → s10-other |
| `HdmiInputs[2].Name` | s2 | serial | s11-test → s11-test; s11-other → s11-other |
| `HdmiInputs[6].Name` | s6 | serial | s12-test → s12-test; s12-other → s12-other |
| `AnalogAuxiliaryMixer[1].Volume` | c02.c03.c01.a11 | analog | 1013 → 1013; 7 → 7 |
| `AnalogAuxiliaryMixer[1].Delay` | c02.c03.c01.a12 | analog | 1014 → 1014; 7 → 7 |
| `AnalogAuxiliaryMixer[1].Stereo` | c02.c03.c01.d11 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].Mono` | c02.c03.c01.d12 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].Volume` | c02.c03.c02.a11 | analog | 1015 → 1015; 7 → 7 |
| `AnalogAuxiliaryMixer[2].Delay` | c02.c03.c02.a12 | analog | 1016 → 1016; 7 → 7 |
| `AnalogAuxiliaryMixer[2].Stereo` | c02.c03.c02.d11 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].Mono` | c02.c03.c02.d12 | digital | call → true, false |
| `Network.HostName` | c03.s1 | serial | s17-test → s17-test; s17-other → s17-other |
| `Network.EnableDhcp` | c03.d1 | digital | call → true, false |
| `Network.DisableDhcp` | c03.d2 | digital | call → true, false |
| `DmLiteInputs[1].InputPort.HdcpReceiveCapability` | c01.c07.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `DmLiteInputs[1].InputPort.Priority` | c01.c07.a3 | analog | 1019 → 1019; 7 → 7 |
| `DmLiteInputs[2].InputPort.HdcpReceiveCapability` | c01.c08.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `DmLiteInputs[2].InputPort.Priority` | c01.c08.a3 | analog | 1023 → 1023; 7 → 7 |
| `HdmiDmLiteOutputs[1].DmLiteOutput.Name` | s25 | serial | s26-test → s26-test; s26-other → s26-other |
| `HdmiDmLiteOutputs[1].Mixer.Volume` | c02.c01.c06.a11 | analog | 1028 → 1028; 7 → 7 |
| `HdmiDmLiteOutputs[1].Mixer.Delay` | c02.c01.c06.a12 | analog | 1029 → 1029; 7 → 7 |
| `HdmiDmLiteOutputs[1].Mixer.Stereo` | c02.c01.c06.d11 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.Mono` | c02.c01.c06.d12 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.Resolution` | c02.c01.a3 | analog | EDIDPreferred → 0; EDIDPreferredDmLite → 0; EDIDPreferredDmEssentials → 0; EDIDPreferredHdmi → 1; Res640x480PC → 1; Res720x480iNTSC → 2; Res1920x1080pAt30HzNTSC → 65; Res1920x1080pAt25HzPAL → 66; None → 10000 |
| `HdmiDmLiteOutputs[1].OutputPort.UnderScan` | c02.c01.a5 | analog | 1031 → 1031; 7 → 7 |
| `HdmiDmLiteOutputs[1].OutputPort.ScalerScalingMode` | c02.c01.a34 | analog | Disable → 0; Enable → 1; MatchContent → 2 |
| `HdmiDmLiteOutputs[1].OutputPort.EnableVideoBlank` | c02.c01.d15 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.DisableVideoBlanking` | c02.c01.d16 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.DetectVacancy` | c02.c01.d19 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.DetectOccupancy` | c02.c01.d20 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.EnableAudioMixing` | c02.c01.d21 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.DisableAudioMixing` | c02.c01.d22 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.MuteOn` | c02.c01.d23 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.MuteOff` | c02.c01.d24 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.InputPriorities(bytes)` | c02.c01.s6 | serial | counting up → 1,2,3,4,5,6,7,8; counting down → 8,7,6,5,4,3,2,1 |
| `HdmiDmLiteOutputs[1].HdmiOutput.Name` | s26 | serial | s34-test → s34-test; s34-other → s34-other |
| `HdmiDmLiteOutputs[1].TextOverlay.Text` | c02.c01.c03.s1 | serial | s36-test → s36-test; s36-other → s36-other |
| `HdmiDmLiteOutputs[1].TextOverlay.Location` | c02.c01.c03.a1 | analog | Custom → 0; UpperLeft → 1; CenterLeft → 2; LowerLeft → 3; UpperRight → 4; CenterRight → 5; LowerRight → 6; UpperCenter → 7; Center → 8; LowerCenter → 9 |
| `HdmiDmLiteOutputs[1].TextOverlay.XPosition` | c02.c01.c03.a2 | analog | 1038 → 1038; 7 → 7 |
| `HdmiDmLiteOutputs[1].TextOverlay.YPosition` | c02.c01.c03.a3 | analog | 1039 → 1039; 7 → 7 |
| `HdmiDmLiteOutputs[1].TextOverlay.Transparency` | c02.c01.c03.a4 | analog | 1040 → 1040; 7 → 7 |
| `HdmiDmLiteOutputs[1].TextOverlay.Enable` | c02.c01.c03.d1 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].BackgroundImage.RetrievalMode` | c02.c01.c03.d2 | digital | RemoteServer → true; RemoteServer → false |
| `HdmiDmLiteOutputs[1].BackgroundImage.RetrievalMode` | c02.c01.c04.a101 | analog | RemoteServer → 0; RemoteServer → 1 |
| `HdmiDmLiteOutputs[1].BackgroundImage.Enable` | c02.c01.c04.a201 | analog | (empty) → 1042 |
| `HdmiDmLiteOutputs[1].BackgroundImage.Disable` | c02.c01.c04.a201 | analog | (empty) → 7 |
| `HdmiDmLiteOutputs[1].BackgroundImage.Disable` | c02.c01.c04.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].BackgroundImage.Disable` | c02.c01.c04.d102 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].ImageOverlay.RetrievalMode` | c02.c01.c05.a101 | analog | LocalDevice → 0; RemoteServer → 1 |
| `HdmiDmLiteOutputs[1].ImageOverlay.Location` | c02.c01.c05.a201 | analog | Custom → 0; UpperLeft → 1; CenterLeft → 2; LowerLeft → 3; UpperRight → 4; CenterRight → 5; UpperCenter → 6; UpperCenter → 7; Center → 8; LowerCenter → 9 |
| `HdmiDmLiteOutputs[1].ImageOverlay.XPosition` | c02.c01.c05.a202 | analog | 1046 → 1046; 7 → 7 |
| `HdmiDmLiteOutputs[1].ImageOverlay.YPosition` | c02.c01.c05.a203 | analog | 1047 → 1047; 7 → 7 |
| `HdmiDmLiteOutputs[1].ImageOverlay.Transparency` | c02.c01.c05.a301 | analog | 1048 → 1048; 7 → 7 |
| `HdmiDmLiteOutputs[1].ImageOverlay.Enable` | c02.c01.c05.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].ImageOverlay.Disable` | c02.c01.c05.d102 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].DmLiteOutput.Name` | s27 | serial | s49-test → s49-test; s49-other → s49-other |
| `HdmiDmLiteOutputs[2].Mixer.Volume` | c02.c02.c06.a11 | analog | 1051 → 1051; 7 → 7 |
| `HdmiDmLiteOutputs[2].Mixer.Delay` | c02.c02.c06.a12 | analog | 1052 → 1052; 7 → 7 |
| `HdmiDmLiteOutputs[2].Mixer.Stereo` | c02.c02.c06.d11 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].Mixer.Mono` | c02.c02.c06.d12 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.Resolution` | c02.c02.a3 | analog | EDIDPreferred → 0; EDIDPreferredDmLite → 0; EDIDPreferredDmEssentials → 0; EDIDPreferredHdmi → 1; Res640x480PC → 1; Res720x480iNTSC → 2; Res1920x1080pAt30HzNTSC → 65; Res1920x1080pAt25HzPAL → 66; None → 10000 |
| `HdmiDmLiteOutputs[2].OutputPort.UnderScan` | c02.c02.a5 | analog | 1054 → 1054; 7 → 7 |
| `HdmiDmLiteOutputs[2].OutputPort.ScalerScalingMode` | c02.c02.a34 | analog | Enable → 0; Enable → 1; MatchContent → 2 |
| `HdmiDmLiteOutputs[2].OutputPort.EnableVideoBlank` | c02.c02.d15 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.DisableVideoBlanking` | c02.c02.d16 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.DetectVacancy` | c02.c02.d19 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.EnableAudioMixing` | c02.c02.d21 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.DisableAudioMixing` | c02.c02.d22 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.MuteOn` | c02.c02.d23 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.MuteOff` | c02.c02.d24 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].OutputPort.InputPriorities(bytes)` | c02.c02.s6 | serial | counting up → 1,2,3,4,5,6,7,8; counting down → 8,7,6,5,4,3,2,1 |
| `HdmiDmLiteOutputs[2].HdmiOutput.Name` | s28 | serial | s57-test → s57-test; s57-other → s57-other |
| `HdmiDmLiteOutputs[2].TextOverlay.Text` | c02.c02.c03.s1 | serial | s59-test → s59-test; s59-other → s59-other |
| `HdmiDmLiteOutputs[2].TextOverlay.Location` | c02.c02.c03.a1 | analog | Custom → 0; UpperLeft → 1; CenterLeft → 2; LowerLeft → 3; UpperRight → 4; CenterRight → 5; LowerRight → 6; UpperCenter → 7; Center → 8; LowerCenter → 9 |
| `HdmiDmLiteOutputs[2].TextOverlay.XPosition` | c02.c02.c03.a2 | analog | 1061 → 1061; 7 → 7 |
| `HdmiDmLiteOutputs[2].TextOverlay.YPosition` | c02.c02.c03.a3 | analog | 1062 → 1062; 7 → 7 |
| `HdmiDmLiteOutputs[2].TextOverlay.Transparency` | c02.c02.c03.a4 | analog | 1063 → 1063; 7 → 7 |
| `HdmiDmLiteOutputs[2].TextOverlay.Enable` | c02.c02.c03.d1 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].TextOverlay.Disable` | c02.c02.c03.d2 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].BackgroundImage.RetrievalMode` | c02.c02.c04.a101 | analog | LocalDevice → 0; RemoteServer → 1 |
| `HdmiDmLiteOutputs[2].BackgroundImage.NoVideoTimeout` | c02.c02.c04.a201 | analog | 1065 → 1065; 7 → 7 |
| `HdmiDmLiteOutputs[2].BackgroundImage.Enable` | c02.c02.c04.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].BackgroundImage.Disable` | c02.c02.c04.d102 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].ImageOverlay.RetrievalMode` | c02.c02.c05.a101 | analog | LocalDevice → 0; RemoteServer → 1 |
| `HdmiDmLiteOutputs[2].ImageOverlay.Location` | c02.c02.c05.a201 | analog | Custom → 0; UpperLeft → 1; CenterLeft → 2; LowerLeft → 3; UpperRight → 4; CenterRight → 5; LowerRight → 6; UpperCenter → 7; Center → 8; LowerCenter → 9 |
| `HdmiDmLiteOutputs[2].ImageOverlay.XPosition` | c02.c02.c05.a202 | analog | 1069 → 1069; 7 → 7 |
| `HdmiDmLiteOutputs[2].ImageOverlay.YPosition` | c02.c02.c05.a203 | analog | 1070 → 1070; 7 → 7 |
| `HdmiDmLiteOutputs[2].ImageOverlay.Transparency` | c02.c02.c05.a301 | analog | 1071 → 1071; 7 → 7 |
| `HdmiDmLiteOutputs[2].ImageOverlay.Enable` | c02.c02.c05.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].ImageOverlay.Disable` | c02.c02.c05.d102 | digital | call → true, false |
| `HdmiInputs[1].InputPort.HdcpReceiveCapability` | c01.c01.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[1].InputPort.Priority` | c01.c01.a3 | analog | 1073 → 1073; 7 → 7 |
| `HdmiInputs[2].InputPort.HdcpReceiveCapability` | c01.c02.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[2].InputPort.Priority` | c01.c02.a3 | analog | 1077 → 1077; 7 → 7 |
| `HdmiInputs[6].InputPort.HdcpReceiveCapability` | c01.c06.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[6].InputPort.Priority` | c01.c06.a3 | analog | 1081 → 1081; 7 → 7 |
| `Audio.MicrophoneLineChannels[1].MicrophoneGain` | c01.c09.a9 | analog | 1084 → 1084; 7 → 7 |
| `Audio.MicrophoneLineChannels[1].MicrophoneLineMode` | c01.c09.a11 | analog | Microphone → 0; Line → 1 |
| `Audio.MicrophoneLineChannels[1].Gain` | c01.c09.a1 | analog | 1086 → 1086; 7 → 7 |
| `Audio.MicrophoneLineChannels[1].EnablePhantomPower` | c01.c09.d3 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[1].DisablePhantomPower` | c01.c09.d4 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[1].MuteOn` | c01.c09.d21 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[1].MuteOff` | c01.c09.d22 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[2].MicrophoneGain` | c01.c09.a10 | analog | 1088 → 1088; 7 → 7 |
| `Audio.MicrophoneLineChannels[2].MicrophoneLineMode` | c01.c09.a12 | analog | Microphone → 0; Line → 1 |
| `Audio.MicrophoneLineChannels[2].Gain` | c01.c09.a2 | analog | 1090 → 1090; 7 → 7 |
| `Audio.MicrophoneLineChannels[2].EnablePhantomPower` | c01.c09.d7 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[2].DisablePhantomPower` | c01.c09.d8 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[2].MuteOn` | c01.c09.d23 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[2].MuteOff` | c01.c09.d24 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[8].Gain` | c01.c09.a8 | analog | 1094 → 1094; 7 → 7 |
| `Audio.MicrophoneLineChannels[8].MuteOn` | c01.c09.d35 | digital | call → true, false |
| `Audio.MicrophoneLineChannels[8].MuteOff` | c01.c09.d36 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].AuxiliaryMuteControl.MuteOn` | c02.c03.c01.d1 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].AuxiliaryMuteControl.MuteOff` | c02.c03.c01.d2 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[1].Volume` | c02.c03.c01.a1 | analog | 1096 → 1096; 7 → 7 |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[1].MuteOn` | c02.c03.c01.d31 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[1].MuteOff` | c02.c03.c01.d32 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[2].Volume` | c02.c03.c01.a2 | analog | 1097 → 1097; 7 → 7 |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[2].MuteOn` | c02.c03.c01.d33 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[2].MuteOff` | c02.c03.c01.d34 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[8].Volume` | c02.c03.c01.a8 | analog | 1098 → 1098; 7 → 7 |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[8].MuteOn` | c02.c03.c01.d45 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[8].MuteOff` | c02.c03.c01.d46 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[1].Volume` | c02.c03.c01.a9 | analog | 1099 → 1099; 7 → 7 |
| `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[1].MuteOn` | c02.c03.c01.d47 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[1].MuteOff` | c02.c03.c01.d48 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[2].Volume` | c02.c03.c01.a10 | analog | 1100 → 1100; 7 → 7 |
| `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[2].MuteOn` | c02.c03.c01.d49 | digital | call → true, false |
| `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[2].MuteOff` | c02.c03.c01.d50 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].AuxiliaryMuteControl.MuteOn` | c02.c03.c02.d1 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].AuxiliaryMuteControl.MuteOff` | c02.c03.c02.d2 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[1].Volume` | c02.c03.c02.a1 | analog | 1101 → 1101; 7 → 7 |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[1].MuteOn` | c02.c03.c02.d31 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[1].MuteOff` | c02.c03.c02.d32 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[2].Volume` | c02.c03.c02.a2 | analog | 1102 → 1102; 7 → 7 |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[2].MuteOn` | c02.c03.c02.d33 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[2].MuteOff` | c02.c03.c02.d34 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[8].Volume` | c02.c03.c02.a8 | analog | 1103 → 1103; 7 → 7 |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[8].MuteOn` | c02.c03.c02.d45 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[8].MuteOff` | c02.c03.c02.d46 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[1].Volume` | c02.c03.c02.a9 | analog | 1104 → 1104; 7 → 7 |
| `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[1].MuteOn` | c02.c03.c02.d47 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[1].MuteOff` | c02.c03.c02.d48 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[2].Volume` | c02.c03.c02.a10 | analog | 1105 → 1105; 7 → 7 |
| `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[2].MuteOn` | c02.c03.c02.d49 | digital | call → true, false |
| `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[2].MuteOff` | c02.c03.c02.d50 | digital | call → true, false |
| `DmLiteInputs[1].InputPort.StreamCec.Send` | c01.c07.s11 | serial | s106-test → s106-test; s106-other → s106-other |
| `DmLiteInputs[2].InputPort.StreamCec.Send` | c01.c08.s11 | serial | s111-test → s111-test; s111-other → s111-other |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.DmLiteMode` | c02.c01.c01.a2 | analog | DmLite → 0; HdBaseT → 1 |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.HdcpTransmitterMode` | c02.c01.c01.a12 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3; NotSupported → 65535 |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.EnableOutput` | c02.c01.c01.d13 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.DisableOutput` | c02.c01.c01.d14 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.EnableAutomaticPowerSettings` | c02.c01.c01.d18 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.DisableOutputAutomaticPowerSettings` | c02.c01.c01.d19 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[1].Volume` | c02.c01.c06.a1 | analog | 1118 → 1118; 7 → 7 |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[1].MuteOn` | c02.c01.c06.d31 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[1].MuteOff` | c02.c01.c06.d32 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[2].Volume` | c02.c01.c06.a2 | analog | 1119 → 1119; 7 → 7 |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[2].MuteOn` | c02.c01.c06.d33 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[2].MuteOff` | c02.c01.c06.d34 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[8].Volume` | c02.c01.c06.a8 | analog | 1120 → 1120; 7 → 7 |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[8].MuteOn` | c02.c01.c06.d45 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[8].MuteOff` | c02.c01.c06.d46 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.SourceMuteVolumeContorl[1].Volume` | c02.c01.c06.a9 | analog | 1121 → 1121; 7 → 7 |
| `HdmiDmLiteOutputs[1].Mixer.SourceMuteVolumeContorl[1].MuteOn` | c02.c01.c06.d47 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].Mixer.SourceMuteVolumeContorl[1].MuteOff` | c02.c01.c06.d48 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.MaximumColorDepth` | c02.c01.a30 | analog | Undetermined → 0; EightBitMode → 8; TenBitMode → 10; TwelveBitMode → 12 |
| `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.AspectRatioMode` | c02.c01.a4 | analog | MaintainAspectRatio → 0; StretchToFit → 1; PixelMapping → 2; Zoom → 3 |
| `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.ColorSpaceMode` | c02.c01.a33 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.HdcpTransmitterMode` | c02.c01.c02.a12 | analog | Auto → 0; FollowInput → 1; NeverAuthenticate → 2; NeverAuthenticate → 3 |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.EnableOutput` | c02.c01.c02.a12 | analog | (empty) → 65535 |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.EnableOutput` | c02.c01.c02.d13 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.DisableOutput` | c02.c01.c02.d14 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.EnableAutomaticPowerSettings` | c02.c01.c02.d18 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.DisableOutputAutomaticPowerSettings` | c02.c01.c02.d19 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImageByIndex` | c02.c01.c04.c01.a101 | analog | 1127 → 1127; 7 → 7 |
| `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImageByName` | c02.c01.c04.c01.s101 | serial | s128-test → s128-test; s128-other → s128-other |
| `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c01.c04.c01.d101 | digital | 1 → true; 1 → false |
| `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c01.c04.c01.d102 | digital | 2 → true; 2 → false |
| `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c01.c04.c01.d103 | digital | 3 → true; 3 → false |
| `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c01.c04.c01.d104 | digital | 4 → true; 4 → false |
| `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.RefreshRate` | c02.c01.c04.c02.a201 | analog | 1130 → 1130; 7 → 7 |
| `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.RemotePath` | c02.c01.c04.c02.s101 | serial | s131-test → s131-test; s131-other → s131-other |
| `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.Load` | c02.c01.c04.c02.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.EnableRefreshImage` | c02.c01.c04.c02.d201 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.DisableRefreshImage` | c02.c01.c04.c02.d202 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImageByIndex` | c02.c01.c05.c01.a101 | analog | 1132 → 1132; 7 → 7 |
| `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImageByName` | c02.c01.c05.c01.s101 | serial | s133-test → s133-test; s133-other → s133-other |
| `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c01.c05.c01.d101 | digital | 1 → true; 1 → false |
| `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c01.c05.c01.d102 | digital | 2 → true; 2 → false |
| `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c01.c05.c01.d103 | digital | 3 → true; 3 → false |
| `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c01.c05.c01.d104 | digital | 4 → true; 4 → false |
| `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.RefreshRate` | c02.c01.c05.c02.a201 | analog | 1135 → 1135; 7 → 7 |
| `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.RemotePath` | c02.c01.c05.c02.s101 | serial | s136-test → s136-test; s136-other → s136-other |
| `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.Load` | c02.c01.c05.c02.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.EnableRefreshImage` | c02.c01.c05.c02.d201 | digital | call → true, false |
| `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.DisableRefreshImage` | c02.c01.c05.c02.d202 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.DmLiteMode` | c02.c02.c01.a2 | analog | DmLite → 0; HdBaseT → 1 |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.HdcpTransmitterMode` | c02.c02.c01.a12 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3; NotSupported → 65535 |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.EnableOutput` | c02.c02.c01.d13 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.DisableOutput` | c02.c02.c01.d14 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.DisableOutputAutomaticPowerSettings` | c02.c02.c01.d18 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].Volume` | c02.c02.c01.d19 | digital | 1139 → true; 1139 → false |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].Volume` | c02.c02.c06.a1 | analog | 1139 → 1139 |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].MuteOn` | c02.c02.c06.a1 | analog | (empty) → 7 |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].MuteOn` | c02.c02.c06.d31 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].MuteOff` | c02.c02.c06.d32 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].Volume` | c02.c02.c06.a2 | analog | 1140 → 1140 |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].MuteOn` | c02.c02.c06.a2 | analog | (empty) → 7 |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].MuteOn` | c02.c02.c06.d33 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].Volume` | c02.c02.c06.d34 | digital | 1141 → true; 1141 → false |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].Volume` | c02.c02.c06.a8 | analog | 1141 → 1141 |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].MuteOn` | c02.c02.c06.a8 | analog | (empty) → 7 |
| `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].MuteOff` | c02.c02.c06.d45 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].Volume` | c02.c02.c06.d46 | digital | 7 → true; 7 → false |
| `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].Volume` | c02.c02.c06.a9 | analog | 7 → 1142; 7 → 7 |
| `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.MaximumColorDepth` | c02.c02.c06.d47 | digital | TwelveBitMode → true; TwelveBitMode → false |
| `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.MaximumColorDepth` | c02.c02.c06.d48 | digital | TwelveBitMode → true; TwelveBitMode → false |
| `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.MaximumColorDepth` | c02.c02.a30 | analog | TwelveBitMode → 0; TwelveBitMode → 8; TwelveBitMode → 10; TwelveBitMode → 12 |
| `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.ColorSpaceMode` | c02.c02.a4 | analog | Auto → 0; Auto → 1; Auto → 2; Auto → 3 |
| `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.ColorSpaceMode` | c02.c02.a33 | analog | Y420 → 0; Y420 → 1; Y420 → 2; Y420 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.HdcpTransmitterMode` | c02.c02.c02.a12 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.EnableOutput` | c02.c02.c02.a12 | analog | (empty) → 65535 |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.EnableOutput` | c02.c02.c02.d13 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.DisableOutput` | c02.c02.c02.d14 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.EnableAutomaticPowerSettings` | c02.c02.c02.d18 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.DisableOutputAutomaticPowerSettings` | c02.c02.c02.d19 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImageByIndex` | c02.c02.c04.c01.a101 | analog | 1148 → 1148; 7 → 7 |
| `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImageByName` | c02.c02.c04.c01.s101 | serial | s149-test → s149-test; s149-other → s149-other |
| `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c02.c04.c01.d101 | digital | 1 → true; 1 → false |
| `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c02.c04.c01.d102 | digital | 2 → true; 2 → false |
| `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c02.c04.c01.d103 | digital | 3 → true; 3 → false |
| `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImage(index)` | c02.c02.c04.c01.d104 | digital | 4 → true; 4 → false |
| `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.RefreshRate` | c02.c02.c04.c02.a201 | analog | 1151 → 1151; 7 → 7 |
| `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.RemotePath` | c02.c02.c04.c02.s101 | serial | s152-test → s152-test; s152-other → s152-other |
| `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.Load` | c02.c02.c04.c02.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.EnableRefreshImage` | c02.c02.c04.c02.d201 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.DisableRefreshImage` | c02.c02.c04.c02.d202 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImageByIndex` | c02.c02.c05.c01.a101 | analog | 1153 → 1153; 7 → 7 |
| `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImageByName` | c02.c02.c05.c01.s101 | serial | s154-test → s154-test; s154-other → s154-other |
| `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c02.c05.c01.d101 | digital | 1 → true; 1 → false |
| `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c02.c05.c01.d102 | digital | 2 → true; 2 → false |
| `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c02.c05.c01.d103 | digital | 3 → true; 3 → false |
| `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImage(index)` | c02.c02.c05.c01.d104 | digital | 4 → true; 4 → false |
| `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.RefreshRate` | c02.c02.c05.c02.a201 | analog | 1156 → 1156; 7 → 7 |
| `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.RemotePath` | c02.c02.c05.c02.s101 | serial | s157-test → s157-test; s157-other → s157-other |
| `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.Load` | c02.c02.c05.c02.d101 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.EnableRefreshImage` | c02.c02.c05.c02.d201 | digital | call → true, false |
| `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.DisableRefreshImage` | c02.c02.c05.c02.d202 | digital | call → true, false |
| `HdmiInputs[1].InputPort.StreamCec.Send` | c01.c01.s11 | serial | s158-test → s158-test; s158-other → s158-other |
| `HdmiInputs[2].InputPort.StreamCec.Send` | c01.c02.s11 | serial | s163-test → s163-test; s163-other → s163-other |
| `HdmiInputs[6].InputPort.StreamCec.Send` | c01.c06.s11 | serial | s168-test → s168-test; s168-other → s168-other |
| `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.StreamCec.Send` | c02.c01.c01.s11 | serial | s173-test → s173-test; s173-other → s173-other |
| `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.StreamCec.Send` | c02.c01.c02.s11 | serial | s175-test → s175-test; s175-other → s175-other |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.StreamCec.Send` | c02.c02.c01.s11 | serial | s177-test → s177-test |
| `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.VideoAttributes.ColorSpaceMode` | c02.c02.c01.s11 | serial | Unknown → s177-other |
| `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.StreamCec.Send` | c02.c02.c02.s11 | serial | s179-test → s179-test; s179-other → s179-other |
| `HdmiDmLiteOutputs[1].VideoOut` | a1 | analog | DmLiteInputs[1] → 7; DmLiteInputs[2] → 8; HdmiInputs[6] → 6; none → 0 |
| `HdmiDmLiteOutputs[2].VideoOut` | a2 | analog | DmLiteInputs[1] → 7; DmLiteInputs[2] → 8; HdmiInputs[6] → 6; none → 0 |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

- `Device.EnableUSBBreakaway`: Attempt to set BoolValue of NullSig
- `Device.USBEnter`: Attempt to set BoolValue of NullSig
- `Device.VideoEnter`: Attempt to set BoolValue of NullSig
- `HdmiDmLiteOutputs[1].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `HdmiDmLiteOutputs[2].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `DmLiteInputs[1].InputPort.HdcpSupportedLevel`
- `DmLiteInputs[1].InputPort.HdmiAudioMode`
- `DmLiteInputs[1].InputPort.HdcpSupportOn`
- `DmLiteInputs[1].InputPort.HdcpSupportOff`
- `DmLiteInputs[2].InputPort.HdcpSupportedLevel`
- `DmLiteInputs[2].InputPort.HdmiAudioMode`
- `DmLiteInputs[2].InputPort.HdcpSupportOn`
- `DmLiteInputs[2].InputPort.HdcpSupportOff`
- `HdmiDmLiteOutputs[1].DmLiteOutput.AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `HdmiDmLiteOutputs[1].OutputPort.EnableScaler`
- `HdmiDmLiteOutputs[1].OutputPort.DisableScaler`
- `HdmiDmLiteOutputs[1].HdmiOutput.AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `HdmiDmLiteOutputs[1].TextOverlay.Disable`
- `HdmiDmLiteOutputs[1].BackgroundImage.NoVideoTimeout`
- `HdmiDmLiteOutputs[1].BackgroundImage.ImageDisplayMode`
- `HdmiDmLiteOutputs[2].DmLiteOutput.AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `HdmiDmLiteOutputs[2].OutputPort.EnableScaler`
- `HdmiDmLiteOutputs[2].OutputPort.DisableScaler`
- `HdmiDmLiteOutputs[2].OutputPort.DetectOccupancy`
- `HdmiDmLiteOutputs[2].HdmiOutput.AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `HdmiDmLiteOutputs[2].BackgroundImage.ImageDisplayMode`
- `HdmiInputs[1].InputPort.HdcpSupportedLevel`
- `HdmiInputs[1].InputPort.HdmiAudioMode`
- `HdmiInputs[1].InputPort.HdcpSupportOn`
- `HdmiInputs[1].InputPort.HdcpSupportOff`
- `HdmiInputs[2].InputPort.HdcpSupportedLevel`
- `HdmiInputs[2].InputPort.HdmiAudioMode`
- `HdmiInputs[2].InputPort.HdcpSupportOn`
- `HdmiInputs[2].InputPort.HdcpSupportOff`
- `HdmiInputs[6].InputPort.HdcpSupportedLevel`
- `HdmiInputs[6].InputPort.HdmiAudioMode`
- `HdmiInputs[6].InputPort.HdcpSupportOn`
- `HdmiInputs[6].InputPort.HdcpSupportOff`
- `Audio.MicrophoneLineChannels[1].Name`
- `Audio.MicrophoneLineChannels[2].Name`
- `Audio.MicrophoneLineChannels[8].MicrophoneGain`: Attempt to set UShortValue of NullSig
- `Audio.MicrophoneLineChannels[8].MicrophoneLineMode`
- `Audio.MicrophoneLineChannels[8].Name`
- `Audio.MicrophoneLineChannels[8].EnablePhantomPower`: Attempt to set BoolValue of NullSig
- `Audio.MicrophoneLineChannels[8].DisablePhantomPower`: Attempt to set BoolValue of NullSig
- `DmLiteInputs[1].InputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `DmLiteInputs[1].InputPort.VideoAttributes.MaximumColorDepth`
- `DmLiteInputs[1].InputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `DmLiteInputs[1].InputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `DmLiteInputs[2].InputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `DmLiteInputs[2].InputPort.VideoAttributes.MaximumColorDepth`
- `DmLiteInputs[2].InputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `DmLiteInputs[2].InputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiDmLiteOutputs[1].OutputPort.AudioOutput.Volume`: Attempt to set UShortValue of NullSig
- `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.EnableAutomaticPowerSettings`
- `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].MuteOff`
- `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].MuteOn`
- `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].MuteOff`
- `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.AspectRatioMode`
- `HdmiDmLiteOutputs[2].OutputPort.AudioOutput.Volume`: Attempt to set UShortValue of NullSig
- `HdmiInputs[1].InputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[1].InputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[1].InputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[1].InputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiInputs[2].InputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[2].InputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[2].InputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[2].InputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiInputs[6].InputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[6].InputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[6].InputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[6].InputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : DmEssentials Stream
- `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d2 | digital | `Device.IsolateNetworkEnabledFeedback` |
| d3 | digital | `Device.IsolateNetworkDisabledFeedback` |
| d11 | digital | `Device.AutoRouteOnFeedback` |
| d12 | digital | `Device.AutoRouteOffFeedback` |
| d13 | digital | `Device.PriorityRouteOnFeedback` |
| d14 | digital | `Device.PriorityRouteOffFeedback` |
| d15 | digital | `Device.FollowOutputOnFeedback` |
| d16 | digital | `Device.FollowOutputOffFeedback` |
| d21 | digital | `Device.FrontPanelLockEnabledFeedback` |
| d22 | digital | `Device.FrontPanelLockDisabledFeedback` |
| d24 | digital | `Device.FrontPanelLedEnabledFeedback` |
| d25 | digital | `Device.FrontPanelLedDisabledFeedback` |
| d26 | digital | `Device.UsbPortEnabledFeedback` |
| d27 | digital | `Device.UsbPortDisabledFeedback` |
| d51 | digital | `Device.DownloadConfigurationFeedback` |
| d52 | digital | `Device.UploadConfigurationFeedback` |
| a1 | analog | `HdmiDmLiteOutputs[1].VideoOutFeedback` |
| a2 | analog | `HdmiDmLiteOutputs[2].VideoOutFeedback` |
| a21 | analog | `Device.ConfigurationErrorFeedback` |
| s1 | serial | `HdmiInputs[1].NameFeedback` |
| s2 | serial | `HdmiInputs[2].NameFeedback` |
| s3 | serial | `HdmiInputs[3].NameFeedback` |
| s4 | serial | `HdmiInputs[4].NameFeedback` |
| s5 | serial | `HdmiInputs[5].NameFeedback` |
| s6 | serial | `HdmiInputs[6].NameFeedback` |
| s7 | serial | `DmLiteInputs[1].NameFeedback` |
| s8 | serial | `DmLiteInputs[2].NameFeedback` |
| s11 | serial | `HdmiDmLiteOutputs[1].NameFeedback` |
| s12 | serial | `HdmiDmLiteOutputs[2].NameFeedback` |
| s21 | serial | `Device.ModelNameFeedback` |
| s22 | serial | `Device.SerialNumberFeedback` |
| s23 | serial | `Device.FirmwareVersionFeedback` |
| s25 | serial | `HdmiDmLiteOutputs[1].DmLiteOutput.NameFeedback` |
| s26 | serial | `HdmiDmLiteOutputs[1].HdmiOutput.NameFeedback` |
| s27 | serial | `HdmiDmLiteOutputs[2].DmLiteOutput.NameFeedback` |
| s28 | serial | `HdmiDmLiteOutputs[2].HdmiOutput.NameFeedback` |
| c01.c01.d2 | digital | `HdmiInputs[1].InputPort.SyncDetectedFeedback` |
| c01.c01.d3 | digital | `HdmiInputs[1].InputPort.VideoAttributes.InterlacedFeedback` |
| c01.c01.d5 | digital | `HdmiInputs[1].InputPort.StreamCec.ErrorFeedback` |
| c01.c01.a1 | analog | `HdmiInputs[1].InputPort.HdcpReceiveCapability` |
| c01.c01.a3 | analog | `HdmiInputs[1].InputPort.Priority` |
| c01.c01.a11 | analog | `HdmiInputs[1].InputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c01.a12 | analog | `HdmiInputs[1].InputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c01.a13 | analog | `HdmiInputs[1].InputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c01.a14 | analog | `HdmiInputs[1].InputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c01.a21 | analog | `HdmiInputs[1].InputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c01.a22 | analog | `HdmiInputs[1].InputPort.HdcpSupportedLevelFeedback` |
| c01.c01.a23 | analog | `HdmiInputs[1].InputPort.ContentStreamTypeFeedback` |
| c01.c01.a31 | analog | `HdmiInputs[1].InputPort.Audio.AudioFormatFeedback` |
| c01.c01.a32 | analog | `HdmiInputs[1].InputPort.Audio.AudioChannelsFeedback` |
| c01.c01.a33 | analog | `HdmiInputs[1].InputPort.VideoAttributes.DeepColorFeedback` |
| c01.c01.a34 | analog | `HdmiInputs[1].InputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c01.s1 | serial | `HdmiInputs[1].InputPort.EdidNameFeedback` |
| c01.c01.s12 | serial | `HdmiInputs[1].InputPort.StreamCec.Received` |
| c01.c02.d2 | digital | `HdmiInputs[2].InputPort.SyncDetectedFeedback` |
| c01.c02.d3 | digital | `HdmiInputs[2].InputPort.VideoAttributes.InterlacedFeedback` |
| c01.c02.d5 | digital | `HdmiInputs[2].InputPort.StreamCec.ErrorFeedback` |
| c01.c02.a1 | analog | `HdmiInputs[2].InputPort.HdcpReceiveCapability` |
| c01.c02.a3 | analog | `HdmiInputs[2].InputPort.Priority` |
| c01.c02.a11 | analog | `HdmiInputs[2].InputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c02.a12 | analog | `HdmiInputs[2].InputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c02.a13 | analog | `HdmiInputs[2].InputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c02.a14 | analog | `HdmiInputs[2].InputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c02.a21 | analog | `HdmiInputs[2].InputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c02.a22 | analog | `HdmiInputs[2].InputPort.HdcpSupportedLevelFeedback` |
| c01.c02.a23 | analog | `HdmiInputs[2].InputPort.ContentStreamTypeFeedback` |
| c01.c02.a31 | analog | `HdmiInputs[2].InputPort.Audio.AudioFormatFeedback` |
| c01.c02.a32 | analog | `HdmiInputs[2].InputPort.Audio.AudioChannelsFeedback` |
| c01.c02.a33 | analog | `HdmiInputs[2].InputPort.VideoAttributes.DeepColorFeedback` |
| c01.c02.a34 | analog | `HdmiInputs[2].InputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c02.s1 | serial | `HdmiInputs[2].InputPort.EdidNameFeedback` |
| c01.c02.s12 | serial | `HdmiInputs[2].InputPort.StreamCec.Received` |
| c01.c06.d2 | digital | `HdmiInputs[6].InputPort.SyncDetectedFeedback` |
| c01.c06.d3 | digital | `HdmiInputs[6].InputPort.VideoAttributes.InterlacedFeedback` |
| c01.c06.d5 | digital | `HdmiInputs[6].InputPort.StreamCec.ErrorFeedback` |
| c01.c06.a1 | analog | `HdmiInputs[6].InputPort.HdcpReceiveCapability` |
| c01.c06.a3 | analog | `HdmiInputs[6].InputPort.Priority` |
| c01.c06.a11 | analog | `HdmiInputs[6].InputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c06.a12 | analog | `HdmiInputs[6].InputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c06.a13 | analog | `HdmiInputs[6].InputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c06.a14 | analog | `HdmiInputs[6].InputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c06.a21 | analog | `HdmiInputs[6].InputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c06.a22 | analog | `HdmiInputs[6].InputPort.HdcpSupportedLevelFeedback` |
| c01.c06.a23 | analog | `HdmiInputs[6].InputPort.ContentStreamTypeFeedback` |
| c01.c06.a31 | analog | `HdmiInputs[6].InputPort.Audio.AudioFormatFeedback` |
| c01.c06.a32 | analog | `HdmiInputs[6].InputPort.Audio.AudioChannelsFeedback` |
| c01.c06.a33 | analog | `HdmiInputs[6].InputPort.VideoAttributes.DeepColorFeedback` |
| c01.c06.a34 | analog | `HdmiInputs[6].InputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c06.s1 | serial | `HdmiInputs[6].InputPort.EdidNameFeedback` |
| c01.c06.s12 | serial | `HdmiInputs[6].InputPort.StreamCec.Received` |
| c01.c07.d1 | digital | `DmLiteInputs[1].InputPort.RemoteTransmitterDetectedFeedback` |
| c01.c07.d2 | digital | `DmLiteInputs[1].InputPort.SyncDetectedFeedback` |
| c01.c07.d3 | digital | `DmLiteInputs[1].InputPort.VideoAttributes.InterlacedFeedback` |
| c01.c07.d5 | digital | `DmLiteInputs[1].InputPort.StreamCec.ErrorFeedback` |
| c01.c07.a1 | analog | `DmLiteInputs[1].InputPort.HdcpReceiveCapability` |
| c01.c07.a3 | analog | `DmLiteInputs[1].InputPort.Priority` |
| c01.c07.a11 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c07.a12 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c07.a13 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c07.a14 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c07.a21 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c07.a22 | analog | `DmLiteInputs[1].InputPort.HdcpSupportedLevelFeedback` |
| c01.c07.a23 | analog | `DmLiteInputs[1].InputPort.ContentStreamTypeFeedback` |
| c01.c07.a31 | analog | `DmLiteInputs[1].InputPort.Audio.AudioFormatFeedback` |
| c01.c07.a32 | analog | `DmLiteInputs[1].InputPort.Audio.AudioChannelsFeedback` |
| c01.c07.a33 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.DeepColorFeedback` |
| c01.c07.a34 | analog | `DmLiteInputs[1].InputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c07.s1 | serial | `DmLiteInputs[1].InputPort.EdidNameFeedback` |
| c01.c07.s12 | serial | `DmLiteInputs[1].InputPort.StreamCec.Received` |
| c01.c07.s21 | serial | `DmLiteInputs[1].InputPort.RemoteTransmitterModelFeedback` |
| c01.c07.s22 | serial | `DmLiteInputs[1].InputPort.RemoteTransmitterSerialNumberFeedback` |
| c01.c07.s23 | serial | `DmLiteInputs[1].InputPort.RemoteTransmitterFirmwareVersionFeedback` |
| c01.c08.d1 | digital | `DmLiteInputs[2].InputPort.RemoteTransmitterDetectedFeedback` |
| c01.c08.d2 | digital | `DmLiteInputs[2].InputPort.SyncDetectedFeedback` |
| c01.c08.d3 | digital | `DmLiteInputs[2].InputPort.VideoAttributes.InterlacedFeedback` |
| c01.c08.d5 | digital | `DmLiteInputs[2].InputPort.StreamCec.ErrorFeedback` |
| c01.c08.a1 | analog | `DmLiteInputs[2].InputPort.HdcpReceiveCapability` |
| c01.c08.a3 | analog | `DmLiteInputs[2].InputPort.Priority` |
| c01.c08.a11 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c08.a12 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c08.a13 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c08.a14 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c08.a21 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c08.a22 | analog | `DmLiteInputs[2].InputPort.HdcpSupportedLevelFeedback` |
| c01.c08.a23 | analog | `DmLiteInputs[2].InputPort.ContentStreamTypeFeedback` |
| c01.c08.a31 | analog | `DmLiteInputs[2].InputPort.Audio.AudioFormatFeedback` |
| c01.c08.a32 | analog | `DmLiteInputs[2].InputPort.Audio.AudioChannelsFeedback` |
| c01.c08.a33 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.DeepColorFeedback` |
| c01.c08.a34 | analog | `DmLiteInputs[2].InputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c08.s1 | serial | `DmLiteInputs[2].InputPort.EdidNameFeedback` |
| c01.c08.s12 | serial | `DmLiteInputs[2].InputPort.StreamCec.Received` |
| c01.c08.s21 | serial | `DmLiteInputs[2].InputPort.RemoteTransmitterModelFeedback` |
| c01.c08.s22 | serial | `DmLiteInputs[2].InputPort.RemoteTransmitterSerialNumberFeedback` |
| c01.c08.s23 | serial | `DmLiteInputs[2].InputPort.RemoteTransmitterFirmwareVersionFeedback` |
| c01.c09.d3 | digital | `Audio.MicrophoneLineChannels[1].PhantomPowerEnabledFeedback` |
| c01.c09.d4 | digital | `Audio.MicrophoneLineChannels[1].PhantomPowerDisabledFeedback` |
| c01.c09.d7 | digital | `Audio.MicrophoneLineChannels[2].PhantomPowerEnabledFeedback` |
| c01.c09.d8 | digital | `Audio.MicrophoneLineChannels[2].PhantomPowerDisabledFeedback` |
| c01.c09.d21 | digital | `Audio.MicrophoneLineChannels[1].MuteOnFeedBack` |
| c01.c09.d22 | digital | `Audio.MicrophoneLineChannels[1].MuteOffFeedBack` |
| c01.c09.d23 | digital | `Audio.MicrophoneLineChannels[2].MuteOnFeedBack` |
| c01.c09.d24 | digital | `Audio.MicrophoneLineChannels[2].MuteOffFeedBack` |
| c01.c09.d25 | digital | `Audio.MicrophoneLineChannels[3].MuteOnFeedBack` |
| c01.c09.d26 | digital | `Audio.MicrophoneLineChannels[3].MuteOffFeedBack` |
| c01.c09.d27 | digital | `Audio.MicrophoneLineChannels[4].MuteOnFeedBack` |
| c01.c09.d28 | digital | `Audio.MicrophoneLineChannels[4].MuteOffFeedBack` |
| c01.c09.d29 | digital | `Audio.MicrophoneLineChannels[5].MuteOnFeedBack` |
| c01.c09.d31 | digital | `Audio.MicrophoneLineChannels[6].MuteOnFeedBack` |
| c01.c09.d33 | digital | `Audio.MicrophoneLineChannels[7].MuteOnFeedBack` |
| c01.c09.d34 | digital | `Audio.MicrophoneLineChannels[7].MuteOffFeedBack` |
| c01.c09.d35 | digital | `Audio.MicrophoneLineChannels[8].MuteOnFeedBack` |
| c01.c09.d37 | digital | `Audio.MicrophoneLineChannels[1].MicrophoneLineClippingFeedback` |
| c01.c09.d38 | digital | `Audio.MicrophoneLineChannels[2].MicrophoneLineClippingFeedback` |
| c01.c09.d40 | digital | `Audio.MicrophoneLineChannels[4].MicrophoneLineClippingFeedback` |
| c01.c09.d41 | digital | `Audio.MicrophoneLineChannels[5].MicrophoneLineClippingFeedback` |
| c01.c09.d42 | digital | `Audio.MicrophoneLineChannels[6].MicrophoneLineClippingFeedback` |
| c01.c09.d43 | digital | `Audio.MicrophoneLineChannels[7].MicrophoneLineClippingFeedback` |
| c01.c09.d44 | digital | `Audio.MicrophoneLineChannels[8].MicrophoneLineClippingFeedback` |
| c01.c09.a1 | analog | `Audio.MicrophoneLineChannels[1].GainFeedBack` |
| c01.c09.a2 | analog | `Audio.MicrophoneLineChannels[2].GainFeedBack` |
| c01.c09.a3 | analog | `Audio.MicrophoneLineChannels[3].GainFeedBack` |
| c01.c09.a4 | analog | `Audio.MicrophoneLineChannels[4].GainFeedBack` |
| c01.c09.a5 | analog | `Audio.MicrophoneLineChannels[5].GainFeedBack` |
| c01.c09.a6 | analog | `Audio.MicrophoneLineChannels[6].GainFeedBack` |
| c01.c09.a7 | analog | `Audio.MicrophoneLineChannels[7].GainFeedBack` |
| c01.c09.a8 | analog | `Audio.MicrophoneLineChannels[8].GainFeedBack` |
| c01.c09.a9 | analog | `Audio.MicrophoneLineChannels[1].MicrophoneGainFeedback` |
| c01.c09.a10 | analog | `Audio.MicrophoneLineChannels[2].MicrophoneGainFeedback` |
| c01.c09.a11 | analog | `Audio.MicrophoneLineChannels[1].MicrophoneLineModeFeedback` |
| c01.c09.a12 | analog | `Audio.MicrophoneLineChannels[2].MicrophoneLineModeFeedback` |
| c02.c01.d5 | digital | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.InterlacedFeedback` |
| c02.c01.d15 | digital | `HdmiDmLiteOutputs[1].OutputPort.VideoBlankEnabledFeedback` |
| c02.c01.d16 | digital | `HdmiDmLiteOutputs[1].OutputPort.VideoBlankDisabledFeedback` |
| c02.c01.d19 | digital | `HdmiDmLiteOutputs[1].OutputPort.VacancyDetectedFeedback` |
| c02.c01.d20 | digital | `HdmiDmLiteOutputs[1].OutputPort.OccupancyDetectedFeedback` |
| c02.c01.d21 | digital | `HdmiDmLiteOutputs[1].OutputPort.AudioMixingOnFeedback` |
| c02.c01.d22 | digital | `HdmiDmLiteOutputs[1].OutputPort.AudioMixingOffFeedback` |
| c02.c01.d23 | digital | `HdmiDmLiteOutputs[1].OutputPort.MuteOnFeedback` |
| c02.c01.d24 | digital | `HdmiDmLiteOutputs[1].OutputPort.MuteOffFeedback` |
| c02.c01.a3 | analog | `HdmiDmLiteOutputs[1].OutputPort.ResolutionFeedback` |
| c02.c01.a4 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.AspectRatioModeFeedback` |
| c02.c01.a5 | analog | `HdmiDmLiteOutputs[1].OutputPort.UnderScanFeedback` |
| c02.c01.a21 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c02.c01.a22 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.VerticalResolutionFeedback` |
| c02.c01.a23 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.FramesPerSecondFeedback` |
| c02.c01.a24 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.AspectRatioFeedback` |
| c02.c01.a27 | analog | `HdmiDmLiteOutputs[1].OutputPort.AudioOutput.AudioFormatFeedback` |
| c02.c01.a28 | analog | `HdmiDmLiteOutputs[1].OutputPort.AudioOutput.AudioChannelsFeedback` |
| c02.c01.a29 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.DeepColorFeedback` |
| c02.c01.a30 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.MaximumColorDepthFeedback` |
| c02.c01.a31 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.ColorSpaceFeedback` |
| c02.c01.a33 | analog | `HdmiDmLiteOutputs[1].OutputPort.VideoAttributes.ColorSpaceModeFeedback` |
| c02.c01.a34 | analog | `HdmiDmLiteOutputs[1].OutputPort.ScalerScalingModeFeedback` |
| c02.c01.c01.d1 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.HotPlugDetectedFeedback` |
| c02.c01.c01.d2 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.DisabledByHdcpFeedback` |
| c02.c01.c01.d3 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.StreamCec.ErrorFeedback` |
| c02.c01.c01.d4 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.TransmittingFeedback` |
| c02.c01.c01.d13 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.OutputEnabledFeedback` |
| c02.c01.c01.d14 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.OutputDisabledFeedback` |
| c02.c01.c01.d17 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.RemoteReceiverDetectedFeedback` |
| c02.c01.c01.d18 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.AutomaticPowerSettingsEnabledFeedback` |
| c02.c01.c01.d19 | digital | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.AutomaticPowerSettingsDisabledFeedback` |
| c02.c01.c01.a2 | analog | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.DmLiteModeFeedback` |
| c02.c01.c01.a12 | analog | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.HdcpTransmitterModeFeedback` |
| c02.c01.c01.a25 | analog | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.VideoAttributes.HdcpStateFeedback` |
| c02.c01.c01.a26 | analog | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.SinkHdcpCapabilityFeedback` |
| c02.c01.c01.s1 | serial | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.Manufacturer` |
| c02.c01.c01.s2 | serial | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.Name` |
| c02.c01.c01.s3 | serial | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.PreferredTiming` |
| c02.c01.c01.s4 | serial | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.SerialNumber` |
| c02.c01.c01.s12 | serial | `HdmiDmLiteOutputs[1].DmLiteOutput.DmLiteOutputPort.StreamCec.Received` |
| c02.c01.c02.d1 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.HotPlugDetectedFeedback` |
| c02.c01.c02.d2 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.DisabledByHdcpFeedback` |
| c02.c01.c02.d3 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.StreamCec.ErrorFeedback` |
| c02.c01.c02.d4 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.TransmittingFeedback` |
| c02.c01.c02.d13 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.OutputEnabledFeedback` |
| c02.c01.c02.d14 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.OutputDisabledFeedback` |
| c02.c01.c02.d18 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.AutomaticPowerSettingsEnabledFeedback` |
| c02.c01.c02.d19 | digital | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.AutomaticPowerSettingsDisabledFeedback` |
| c02.c01.c02.a12 | analog | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.HdcpTransmitterModeFeedback` |
| c02.c01.c02.a25 | analog | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.VideoAttributes.HdcpStateFeedback` |
| c02.c01.c02.a26 | analog | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.SinkHdcpCapabilityFeedback` |
| c02.c01.c02.s1 | serial | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.ConnectedDevice.Manufacturer` |
| c02.c01.c02.s2 | serial | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.ConnectedDevice.Name` |
| c02.c01.c02.s3 | serial | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.ConnectedDevice.PreferredTiming` |
| c02.c01.c02.s4 | serial | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.ConnectedDevice.SerialNumber` |
| c02.c01.c02.s12 | serial | `HdmiDmLiteOutputs[1].HdmiOutput.HdmiOutputPort.StreamCec.Received` |
| c02.c01.c03.a1 | analog | `HdmiDmLiteOutputs[1].TextOverlay.LocationFeedback` |
| c02.c01.c03.a2 | analog | `HdmiDmLiteOutputs[1].TextOverlay.XPositionFeedback` |
| c02.c01.c03.a3 | analog | `HdmiDmLiteOutputs[1].TextOverlay.YPositionFeedback` |
| c02.c01.c03.a4 | analog | `HdmiDmLiteOutputs[1].TextOverlay.TransparencyFeedback` |
| c02.c01.c03.s1 | serial | `HdmiDmLiteOutputs[1].TextOverlay.TextFeedback` |
| c02.c01.c04.d101 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.EnabledFeedback` |
| c02.c01.c04.d102 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.DisabledFeedback` |
| c02.c01.c04.a18 | analog | `HdmiDmLiteOutputs[2].OutputPort.Resolution` |
| c02.c01.c04.a101 | analog | `HdmiDmLiteOutputs[1].BackgroundImage.RetrievalModeFeedback` |
| c02.c01.c04.a201 | analog | `HdmiDmLiteOutputs[1].BackgroundImage.NoVideoTimeoutFeedback` |
| c02.c01.c04.c01.d101 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[1]` |
| c02.c01.c04.c01.d102 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[2]` |
| c02.c01.c04.c01.d103 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[3]` |
| c02.c01.c04.c01.d104 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[4]` |
| c02.c01.c04.c01.d105 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[5]` |
| c02.c01.c04.c01.d106 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[6]` |
| c02.c01.c04.c01.d107 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[7]` |
| c02.c01.c04.c01.d108 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[8]` |
| c02.c01.c04.c01.d109 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[9]` |
| c02.c01.c04.c01.d110 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[10]` |
| c02.c01.c04.c01.d111 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[11]` |
| c02.c01.c04.c01.d112 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[12]` |
| c02.c01.c04.c01.d113 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[13]` |
| c02.c01.c04.c01.d114 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[14]` |
| c02.c01.c04.c01.d115 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[15]` |
| c02.c01.c04.c01.d116 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[16]` |
| c02.c01.c04.c01.d117 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[17]` |
| c02.c01.c04.c01.d118 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[18]` |
| c02.c01.c04.c01.d119 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[19]` |
| c02.c01.c04.c01.d120 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[20]` |
| c02.c01.c04.c01.a101 | analog | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImageByIndexFeedback` |
| c02.c01.c04.c01.a201 | analog | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ErrorCodeFeedback` |
| c02.c01.c04.c01.s101 | serial | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.SelectImageByNameFeedback` |
| c02.c01.c04.c01.s201 | serial | `HdmiDmLiteOutputs[1].BackgroundImage.LocalDriveImage.ErrorTextFeedback` |
| c02.c01.c04.c02.d201 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.RefreshImageEnabledFeedback` |
| c02.c01.c04.c02.d202 | digital | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.RefreshImageDisabledFeedback` |
| c02.c01.c04.c02.a101 | analog | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.ErrorCodeFeedback` |
| c02.c01.c04.c02.a201 | analog | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.RefreshRateFeedback` |
| c02.c01.c04.c02.s101 | serial | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.RemotePathFeedback` |
| c02.c01.c04.c02.s201 | serial | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.ErrorTextFeedback` |
| c02.c01.c04.c02.s301 | serial | `HdmiDmLiteOutputs[1].BackgroundImage.RemoteDriveImage.ErrorDetailFeedback` |
| c02.c01.c05.d101 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.EnableFeedback` |
| c02.c01.c05.d102 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.DisableFeedback` |
| c02.c01.c05.a101 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.RetrievalModeFeedback` |
| c02.c01.c05.a201 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.LocationFeedback` |
| c02.c01.c05.a202 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.XPositionFeedback` |
| c02.c01.c05.a203 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.YPositionFeedback` |
| c02.c01.c05.a301 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.TransparencyFeedback` |
| c02.c01.c05.c01.d101 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[1]` |
| c02.c01.c05.c01.d102 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[2]` |
| c02.c01.c05.c01.d103 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[3]` |
| c02.c01.c05.c01.d104 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[4]` |
| c02.c01.c05.c01.d105 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[5]` |
| c02.c01.c05.c01.d106 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[6]` |
| c02.c01.c05.c01.d107 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[7]` |
| c02.c01.c05.c01.d108 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[8]` |
| c02.c01.c05.c01.d109 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[9]` |
| c02.c01.c05.c01.d110 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[10]` |
| c02.c01.c05.c01.d111 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[11]` |
| c02.c01.c05.c01.d112 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[12]` |
| c02.c01.c05.c01.d113 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[13]` |
| c02.c01.c05.c01.d114 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[14]` |
| c02.c01.c05.c01.d115 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[15]` |
| c02.c01.c05.c01.d116 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[16]` |
| c02.c01.c05.c01.d117 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[17]` |
| c02.c01.c05.c01.d118 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[18]` |
| c02.c01.c05.c01.d119 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[19]` |
| c02.c01.c05.c01.d120 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[20]` |
| c02.c01.c05.c01.a101 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImageByIndexFeedback` |
| c02.c01.c05.c01.a201 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ErrorCodeFeedback` |
| c02.c01.c05.c01.s101 | serial | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.SelectImageByNameFeedback` |
| c02.c01.c05.c01.s201 | serial | `HdmiDmLiteOutputs[1].ImageOverlay.LocalDriveImage.ErrorTextFeedback` |
| c02.c01.c05.c02.d201 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.RefreshImageEnabledFeedback` |
| c02.c01.c05.c02.d202 | digital | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.RefreshImageDisabledFeedback` |
| c02.c01.c05.c02.a101 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.ErrorCodeFeedback` |
| c02.c01.c05.c02.a201 | analog | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.RefreshRateFeedback` |
| c02.c01.c05.c02.s101 | serial | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.RemotePathFeedback` |
| c02.c01.c05.c02.s201 | serial | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.ErrorTextFeedback` |
| c02.c01.c05.c02.s301 | serial | `HdmiDmLiteOutputs[1].ImageOverlay.RemoteDriveImage.ErrorDetailFeedback` |
| c02.c01.c06.d11 | digital | `HdmiDmLiteOutputs[1].Mixer.StereoFeedback` |
| c02.c01.c06.d12 | digital | `HdmiDmLiteOutputs[1].Mixer.MonoFeedback` |
| c02.c01.c06.d31 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[1].MuteOnFeedback` |
| c02.c01.c06.d32 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[1].MuteOffFeedback` |
| c02.c01.c06.d33 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[2].MuteOnFeedback` |
| c02.c01.c06.d34 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[2].MuteOffFeedback` |
| c02.c01.c06.d35 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[3].MuteOnFeedback` |
| c02.c01.c06.d36 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[3].MuteOffFeedback` |
| c02.c01.c06.d37 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[4].MuteOnFeedback` |
| c02.c01.c06.d38 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[4].MuteOffFeedback` |
| c02.c01.c06.d39 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[5].MuteOnFeedback` |
| c02.c01.c06.d40 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[5].MuteOffFeedback` |
| c02.c01.c06.d41 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[6].MuteOnFeedback` |
| c02.c01.c06.d42 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[6].MuteOffFeedback` |
| c02.c01.c06.d43 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[7].MuteOnFeedback` |
| c02.c01.c06.d44 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[7].MuteOffFeedback` |
| c02.c01.c06.d45 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[8].MuteOnFeedback` |
| c02.c01.c06.d46 | digital | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[8].MuteOffFeedback` |
| c02.c01.c06.d47 | digital | `HdmiDmLiteOutputs[1].Mixer.SourceMuteVolumeContorl[1].MuteOnFeedback` |
| c02.c01.c06.d48 | digital | `HdmiDmLiteOutputs[1].Mixer.SourceMuteVolumeContorl[1].MuteOffFeedback` |
| c02.c01.c06.d51 | digital | `HdmiDmLiteOutputs[1].Mixer.ClippingEnabledFeedback` |
| c02.c01.c06.a1 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[1].VolumeFeedback` |
| c02.c01.c06.a2 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[2].VolumeFeedback` |
| c02.c01.c06.a3 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[3].VolumeFeedback` |
| c02.c01.c06.a4 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[4].VolumeFeedback` |
| c02.c01.c06.a5 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[5].VolumeFeedback` |
| c02.c01.c06.a6 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[6].VolumeFeedback` |
| c02.c01.c06.a7 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[7].VolumeFeedback` |
| c02.c01.c06.a8 | analog | `HdmiDmLiteOutputs[1].Mixer.LineMuteVolumeControl[8].VolumeFeedback` |
| c02.c01.c06.a9 | analog | `HdmiDmLiteOutputs[1].Mixer.SourceMuteVolumeContorl[1].VolumeFeedback` |
| c02.c01.c06.a11 | analog | `HdmiDmLiteOutputs[1].Mixer.VolumeFeedback` |
| c02.c01.c06.a12 | analog | `HdmiDmLiteOutputs[1].Mixer.DelayFeedback` |
| c02.c02.d5 | digital | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.InterlacedFeedback` |
| c02.c02.d15 | digital | `HdmiDmLiteOutputs[2].OutputPort.VideoBlankEnabledFeedback` |
| c02.c02.d16 | digital | `HdmiDmLiteOutputs[2].OutputPort.VideoBlankDisabledFeedback` |
| c02.c02.d19 | digital | `HdmiDmLiteOutputs[2].OutputPort.VacancyDetectedFeedback` |
| c02.c02.d20 | digital | `HdmiDmLiteOutputs[2].OutputPort.OccupancyDetectedFeedback` |
| c02.c02.d21 | digital | `HdmiDmLiteOutputs[2].OutputPort.AudioMixingOnFeedback` |
| c02.c02.d22 | digital | `HdmiDmLiteOutputs[2].OutputPort.AudioMixingOffFeedback` |
| c02.c02.d23 | digital | `HdmiDmLiteOutputs[2].OutputPort.MuteOnFeedback` |
| c02.c02.d24 | digital | `HdmiDmLiteOutputs[2].OutputPort.MuteOffFeedback` |
| c02.c02.a3 | analog | `HdmiDmLiteOutputs[2].OutputPort.ResolutionFeedback` |
| c02.c02.a4 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.AspectRatioModeFeedback` |
| c02.c02.a5 | analog | `HdmiDmLiteOutputs[2].OutputPort.UnderScanFeedback` |
| c02.c02.a21 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c02.c02.a22 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.VerticalResolutionFeedback` |
| c02.c02.a23 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.FramesPerSecondFeedback` |
| c02.c02.a24 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.AspectRatioFeedback` |
| c02.c02.a27 | analog | `HdmiDmLiteOutputs[2].OutputPort.AudioOutput.AudioFormatFeedback` |
| c02.c02.a28 | analog | `HdmiDmLiteOutputs[2].OutputPort.AudioOutput.AudioChannelsFeedback` |
| c02.c02.a29 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.DeepColorFeedback` |
| c02.c02.a30 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.MaximumColorDepthFeedback` |
| c02.c02.a31 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.ColorSpaceFeedback` |
| c02.c02.a33 | analog | `HdmiDmLiteOutputs[2].OutputPort.VideoAttributes.ColorSpaceModeFeedback` |
| c02.c02.a34 | analog | `HdmiDmLiteOutputs[2].OutputPort.ScalerScalingModeFeedback` |
| c02.c02.c01.d1 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.HotPlugDetectedFeedback` |
| c02.c02.c01.d2 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.DisabledByHdcpFeedback` |
| c02.c02.c01.d3 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.StreamCec.ErrorFeedback` |
| c02.c02.c01.d4 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.TransmittingFeedback` |
| c02.c02.c01.d13 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.OutputEnabledFeedback` |
| c02.c02.c01.d14 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.OutputDisabledFeedback` |
| c02.c02.c01.d17 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.RemoteReceiverDetectedFeedback` |
| c02.c02.c01.d18 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.AutomaticPowerSettingsEnabledFeedback` |
| c02.c02.c01.d19 | digital | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.AutomaticPowerSettingsDisabledFeedback` |
| c02.c02.c01.a2 | analog | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.DmLiteModeFeedback` |
| c02.c02.c01.a12 | analog | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.HdcpTransmitterModeFeedback` |
| c02.c02.c01.a25 | analog | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.VideoAttributes.HdcpStateFeedback` |
| c02.c02.c01.a26 | analog | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.SinkHdcpCapabilityFeedback` |
| c02.c02.c01.s1 | serial | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.Manufacturer` |
| c02.c02.c01.s2 | serial | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.Name` |
| c02.c02.c01.s3 | serial | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.PreferredTiming` |
| c02.c02.c01.s4 | serial | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.ConnectedDevice.SerialNumber` |
| c02.c02.c01.s12 | serial | `HdmiDmLiteOutputs[2].DmLiteOutput.DmLiteOutputPort.StreamCec.Received` |
| c02.c02.c02.d1 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.HotPlugDetectedFeedback` |
| c02.c02.c02.d2 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.DisabledByHdcpFeedback` |
| c02.c02.c02.d3 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.StreamCec.ErrorFeedback` |
| c02.c02.c02.d4 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.TransmittingFeedback` |
| c02.c02.c02.d13 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.OutputEnabledFeedback` |
| c02.c02.c02.d14 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.OutputDisabledFeedback` |
| c02.c02.c02.d18 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.AutomaticPowerSettingsEnabledFeedback` |
| c02.c02.c02.d19 | digital | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.AutomaticPowerSettingsDisabledFeedback` |
| c02.c02.c02.a12 | analog | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.HdcpTransmitterModeFeedback` |
| c02.c02.c02.a25 | analog | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.VideoAttributes.HdcpStateFeedback` |
| c02.c02.c02.a26 | analog | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.SinkHdcpCapabilityFeedback` |
| c02.c02.c02.s1 | serial | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.ConnectedDevice.Manufacturer` |
| c02.c02.c02.s2 | serial | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.ConnectedDevice.Name` |
| c02.c02.c02.s3 | serial | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.ConnectedDevice.PreferredTiming` |
| c02.c02.c02.s4 | serial | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.ConnectedDevice.SerialNumber` |
| c02.c02.c02.s12 | serial | `HdmiDmLiteOutputs[2].HdmiOutput.HdmiOutputPort.StreamCec.Received` |
| c02.c02.c03.d1 | digital | `HdmiDmLiteOutputs[2].TextOverlay.EnableFeedback` |
| c02.c02.c03.a1 | analog | `HdmiDmLiteOutputs[2].TextOverlay.LocationFeedback` |
| c02.c02.c03.a2 | analog | `HdmiDmLiteOutputs[2].TextOverlay.XPositionFeedback` |
| c02.c02.c03.a3 | analog | `HdmiDmLiteOutputs[2].TextOverlay.YPositionFeedback` |
| c02.c02.c03.a4 | analog | `HdmiDmLiteOutputs[2].TextOverlay.TransparencyFeedback` |
| c02.c02.c03.s1 | serial | `HdmiDmLiteOutputs[2].TextOverlay.TextFeedback` |
| c02.c02.c04.d101 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.EnabledFeedback` |
| c02.c02.c04.d102 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.DisabledFeedback` |
| c02.c02.c04.a101 | analog | `HdmiDmLiteOutputs[2].BackgroundImage.RetrievalModeFeedback` |
| c02.c02.c04.a201 | analog | `HdmiDmLiteOutputs[2].BackgroundImage.NoVideoTimeoutFeedback` |
| c02.c02.c04.c01.d101 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[1]` |
| c02.c02.c04.c01.d102 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[2]` |
| c02.c02.c04.c01.d103 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[3]` |
| c02.c02.c04.c01.d104 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[4]` |
| c02.c02.c04.c01.d105 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[5]` |
| c02.c02.c04.c01.d106 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[6]` |
| c02.c02.c04.c01.d107 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[7]` |
| c02.c02.c04.c01.d108 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[8]` |
| c02.c02.c04.c01.d109 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[9]` |
| c02.c02.c04.c01.d110 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[10]` |
| c02.c02.c04.c01.d111 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[11]` |
| c02.c02.c04.c01.d112 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[12]` |
| c02.c02.c04.c01.d113 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[13]` |
| c02.c02.c04.c01.d114 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[14]` |
| c02.c02.c04.c01.d115 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[15]` |
| c02.c02.c04.c01.d116 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[16]` |
| c02.c02.c04.c01.d117 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[17]` |
| c02.c02.c04.c01.d118 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[18]` |
| c02.c02.c04.c01.d119 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[19]` |
| c02.c02.c04.c01.d120 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ImageSelectedFeedback[20]` |
| c02.c02.c04.c01.a101 | analog | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImageByIndexFeedback` |
| c02.c02.c04.c01.a201 | analog | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ErrorCodeFeedback` |
| c02.c02.c04.c01.s101 | serial | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.SelectImageByNameFeedback` |
| c02.c02.c04.c01.s201 | serial | `HdmiDmLiteOutputs[2].BackgroundImage.LocalDriveImage.ErrorTextFeedback` |
| c02.c02.c04.c02.d201 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.RefreshImageEnabledFeedback` |
| c02.c02.c04.c02.d202 | digital | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.RefreshImageDisabledFeedback` |
| c02.c02.c04.c02.a101 | analog | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.ErrorCodeFeedback` |
| c02.c02.c04.c02.a201 | analog | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.RefreshRateFeedback` |
| c02.c02.c04.c02.s101 | serial | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.RemotePathFeedback` |
| c02.c02.c04.c02.s201 | serial | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.ErrorTextFeedback` |
| c02.c02.c04.c02.s301 | serial | `HdmiDmLiteOutputs[2].BackgroundImage.RemoteDriveImage.ErrorDetailFeedback` |
| c02.c02.c05.d101 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.EnableFeedback` |
| c02.c02.c05.d102 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.DisableFeedback` |
| c02.c02.c05.a101 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.RetrievalModeFeedback` |
| c02.c02.c05.a201 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.LocationFeedback` |
| c02.c02.c05.a202 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.XPositionFeedback` |
| c02.c02.c05.a203 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.YPositionFeedback` |
| c02.c02.c05.a301 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.TransparencyFeedback` |
| c02.c02.c05.c01.d101 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[1]` |
| c02.c02.c05.c01.d102 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[2]` |
| c02.c02.c05.c01.d103 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[3]` |
| c02.c02.c05.c01.d104 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[4]` |
| c02.c02.c05.c01.d105 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[5]` |
| c02.c02.c05.c01.d106 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[6]` |
| c02.c02.c05.c01.d107 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[7]` |
| c02.c02.c05.c01.d108 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[8]` |
| c02.c02.c05.c01.d109 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[9]` |
| c02.c02.c05.c01.d110 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[10]` |
| c02.c02.c05.c01.d111 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[11]` |
| c02.c02.c05.c01.d112 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[12]` |
| c02.c02.c05.c01.d113 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[13]` |
| c02.c02.c05.c01.d114 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[14]` |
| c02.c02.c05.c01.d115 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[15]` |
| c02.c02.c05.c01.d116 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[16]` |
| c02.c02.c05.c01.d117 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[17]` |
| c02.c02.c05.c01.d118 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[18]` |
| c02.c02.c05.c01.d119 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[19]` |
| c02.c02.c05.c01.d120 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ImageSelectedFeedback[20]` |
| c02.c02.c05.c01.a101 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImageByIndexFeedback` |
| c02.c02.c05.c01.a201 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ErrorCodeFeedback` |
| c02.c02.c05.c01.s101 | serial | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.SelectImageByNameFeedback` |
| c02.c02.c05.c01.s201 | serial | `HdmiDmLiteOutputs[2].ImageOverlay.LocalDriveImage.ErrorTextFeedback` |
| c02.c02.c05.c02.d201 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.RefreshImageEnabledFeedback` |
| c02.c02.c05.c02.d202 | digital | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.RefreshImageDisabledFeedback` |
| c02.c02.c05.c02.a101 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.ErrorCodeFeedback` |
| c02.c02.c05.c02.a201 | analog | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.RefreshRateFeedback` |
| c02.c02.c05.c02.s101 | serial | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.RemotePathFeedback` |
| c02.c02.c05.c02.s201 | serial | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.ErrorTextFeedback` |
| c02.c02.c05.c02.s301 | serial | `HdmiDmLiteOutputs[2].ImageOverlay.RemoteDriveImage.ErrorDetailFeedback` |
| c02.c02.c06.d11 | digital | `HdmiDmLiteOutputs[2].Mixer.StereoFeedback` |
| c02.c02.c06.d12 | digital | `HdmiDmLiteOutputs[2].Mixer.MonoFeedback` |
| c02.c02.c06.d31 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].MuteOnFeedback` |
| c02.c02.c06.d32 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].MuteOffFeedback` |
| c02.c02.c06.d33 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].MuteOnFeedback` |
| c02.c02.c06.d34 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].MuteOffFeedback` |
| c02.c02.c06.d35 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[3].MuteOnFeedback` |
| c02.c02.c06.d36 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[3].MuteOffFeedback` |
| c02.c02.c06.d37 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[4].MuteOnFeedback` |
| c02.c02.c06.d38 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[4].MuteOffFeedback` |
| c02.c02.c06.d39 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[5].MuteOnFeedback` |
| c02.c02.c06.d40 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[5].MuteOffFeedback` |
| c02.c02.c06.d41 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[6].MuteOnFeedback` |
| c02.c02.c06.d42 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[6].MuteOffFeedback` |
| c02.c02.c06.d43 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[7].MuteOnFeedback` |
| c02.c02.c06.d44 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[7].MuteOffFeedback` |
| c02.c02.c06.d45 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].MuteOnFeedback` |
| c02.c02.c06.d46 | digital | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].MuteOffFeedback` |
| c02.c02.c06.d47 | digital | `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].MuteOnFeedback` |
| c02.c02.c06.d48 | digital | `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].MuteOffFeedback` |
| c02.c02.c06.d51 | digital | `HdmiDmLiteOutputs[2].Mixer.ClippingEnabledFeedback` |
| c02.c02.c06.a1 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[1].VolumeFeedback` |
| c02.c02.c06.a2 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[2].VolumeFeedback` |
| c02.c02.c06.a3 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[3].VolumeFeedback` |
| c02.c02.c06.a4 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[4].VolumeFeedback` |
| c02.c02.c06.a5 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[5].VolumeFeedback` |
| c02.c02.c06.a6 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[6].VolumeFeedback` |
| c02.c02.c06.a7 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[7].VolumeFeedback` |
| c02.c02.c06.a8 | analog | `HdmiDmLiteOutputs[2].Mixer.LineMuteVolumeControl[8].VolumeFeedback` |
| c02.c02.c06.a9 | analog | `HdmiDmLiteOutputs[2].Mixer.SourceMuteVolumeContorl[1].VolumeFeedback` |
| c02.c02.c06.a11 | analog | `HdmiDmLiteOutputs[2].Mixer.VolumeFeedback` |
| c02.c02.c06.a12 | analog | `HdmiDmLiteOutputs[2].Mixer.DelayFeedback` |
| c02.c03.c01.d1 | digital | `AnalogAuxiliaryMixer[1].AuxiliaryMuteControl.MuteOnFeedback` |
| c02.c03.c01.d2 | digital | `AnalogAuxiliaryMixer[1].AuxiliaryMuteControl.MuteOffFeedback` |
| c02.c03.c01.d11 | digital | `AnalogAuxiliaryMixer[1].StereoFeedback` |
| c02.c03.c01.d12 | digital | `AnalogAuxiliaryMixer[1].MonoFeedback` |
| c02.c03.c01.d31 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[1].MuteOnFeedback` |
| c02.c03.c01.d32 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[1].MuteOffFeedback` |
| c02.c03.c01.d33 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[2].MuteOnFeedback` |
| c02.c03.c01.d34 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[2].MuteOffFeedback` |
| c02.c03.c01.d35 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[3].MuteOnFeedback` |
| c02.c03.c01.d36 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[3].MuteOffFeedback` |
| c02.c03.c01.d37 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[4].MuteOnFeedback` |
| c02.c03.c01.d38 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[4].MuteOffFeedback` |
| c02.c03.c01.d39 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[5].MuteOnFeedback` |
| c02.c03.c01.d40 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[5].MuteOffFeedback` |
| c02.c03.c01.d41 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[6].MuteOnFeedback` |
| c02.c03.c01.d42 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[6].MuteOffFeedback` |
| c02.c03.c01.d43 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[7].MuteOnFeedback` |
| c02.c03.c01.d44 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[7].MuteOffFeedback` |
| c02.c03.c01.d45 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[8].MuteOnFeedback` |
| c02.c03.c01.d46 | digital | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[8].MuteOffFeedback` |
| c02.c03.c01.d47 | digital | `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[1].MuteOnFeedback` |
| c02.c03.c01.d48 | digital | `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[1].MuteOffFeedback` |
| c02.c03.c01.d49 | digital | `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[2].MuteOnFeedback` |
| c02.c03.c01.d50 | digital | `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[2].MuteOffFeedback` |
| c02.c03.c01.d51 | digital | `AnalogAuxiliaryMixer[1].ClippingEnabledFeedback` |
| c02.c03.c01.a1 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[1].VolumeFeedback` |
| c02.c03.c01.a2 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[2].VolumeFeedback` |
| c02.c03.c01.a3 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[3].VolumeFeedback` |
| c02.c03.c01.a4 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[4].VolumeFeedback` |
| c02.c03.c01.a5 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[5].VolumeFeedback` |
| c02.c03.c01.a6 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[6].VolumeFeedback` |
| c02.c03.c01.a7 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[7].VolumeFeedback` |
| c02.c03.c01.a8 | analog | `AnalogAuxiliaryMixer[1].LineMuteVolumeControl[8].VolumeFeedback` |
| c02.c03.c01.a9 | analog | `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[1].VolumeFeedback` |
| c02.c03.c01.a10 | analog | `AnalogAuxiliaryMixer[1].SourceMuteVolumeControl[2].VolumeFeedback` |
| c02.c03.c01.a11 | analog | `AnalogAuxiliaryMixer[1].VolumeFeedback` |
| c02.c03.c01.a12 | analog | `AnalogAuxiliaryMixer[1].DelayFeedback` |
| c02.c03.c02.d1 | digital | `AnalogAuxiliaryMixer[2].AuxiliaryMuteControl.MuteOnFeedback` |
| c02.c03.c02.d2 | digital | `AnalogAuxiliaryMixer[2].AuxiliaryMuteControl.MuteOffFeedback` |
| c02.c03.c02.d11 | digital | `AnalogAuxiliaryMixer[2].StereoFeedback` |
| c02.c03.c02.d12 | digital | `AnalogAuxiliaryMixer[2].MonoFeedback` |
| c02.c03.c02.d31 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[1].MuteOnFeedback` |
| c02.c03.c02.d32 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[1].MuteOffFeedback` |
| c02.c03.c02.d33 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[2].MuteOnFeedback` |
| c02.c03.c02.d34 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[2].MuteOffFeedback` |
| c02.c03.c02.d35 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[3].MuteOnFeedback` |
| c02.c03.c02.d36 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[3].MuteOffFeedback` |
| c02.c03.c02.d37 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[4].MuteOnFeedback` |
| c02.c03.c02.d38 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[4].MuteOffFeedback` |
| c02.c03.c02.d39 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[5].MuteOnFeedback` |
| c02.c03.c02.d40 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[5].MuteOffFeedback` |
| c02.c03.c02.d41 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[6].MuteOnFeedback` |
| c02.c03.c02.d42 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[6].MuteOffFeedback` |
| c02.c03.c02.d43 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[7].MuteOnFeedback` |
| c02.c03.c02.d44 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[7].MuteOffFeedback` |
| c02.c03.c02.d45 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[8].MuteOnFeedback` |
| c02.c03.c02.d46 | digital | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[8].MuteOffFeedback` |
| c02.c03.c02.d47 | digital | `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[1].MuteOnFeedback` |
| c02.c03.c02.d48 | digital | `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[1].MuteOffFeedback` |
| c02.c03.c02.d49 | digital | `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[2].MuteOnFeedback` |
| c02.c03.c02.d50 | digital | `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[2].MuteOffFeedback` |
| c02.c03.c02.d51 | digital | `AnalogAuxiliaryMixer[2].ClippingEnabledFeedback` |
| c02.c03.c02.a1 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[1].VolumeFeedback` |
| c02.c03.c02.a2 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[2].VolumeFeedback` |
| c02.c03.c02.a3 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[3].VolumeFeedback` |
| c02.c03.c02.a4 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[4].VolumeFeedback` |
| c02.c03.c02.a5 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[5].VolumeFeedback` |
| c02.c03.c02.a6 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[6].VolumeFeedback` |
| c02.c03.c02.a7 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[7].VolumeFeedback` |
| c02.c03.c02.a8 | analog | `AnalogAuxiliaryMixer[2].LineMuteVolumeControl[8].VolumeFeedback` |
| c02.c03.c02.a9 | analog | `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[1].VolumeFeedback` |
| c02.c03.c02.a10 | analog | `AnalogAuxiliaryMixer[2].SourceMuteVolumeControl[2].VolumeFeedback` |
| c02.c03.c02.a11 | analog | `AnalogAuxiliaryMixer[2].VolumeFeedback` |
| c02.c03.c02.a12 | analog | `AnalogAuxiliaryMixer[2].DelayFeedback` |
| c03.d1 | digital | `Network.EnableDhcpFeedback` |
| c03.d2 | digital | `Network.DisableDhcpFeedback` |
| c03.s1 | serial | `Network.HostNameFeedback` |
| c03.s2 | serial | `Network.IpAddressFeedback` |
| c03.s3 | serial | `Network.SubnetMaskFeedback` |
| c03.s4 | serial | `Network.DefaultRouterFeedback` |
| c03.s5 | serial | `Network.DomainNameFeedback` |
| c03.s6 | serial | `Network.DomainNameServerFeedback[1]` |
| c03.s7 | serial | `Network.DomainNameServerFeedback[2]` |

### Routes

An input number sent on the join, and the input the output then read.

| Join | Sent, then what the program read |
|---|---|
| a1 | 1: `HdmiDmLiteOutputs[1].VideoOutFeedback` = HdmiInputs[1]; 2: `HdmiDmLiteOutputs[1].VideoOutFeedback` = HdmiInputs[2]; 0: `HdmiDmLiteOutputs[1].VideoOutFeedback` = none |
| a2 | 1: `HdmiDmLiteOutputs[2].VideoOutFeedback` = HdmiInputs[1]; 2: `HdmiDmLiteOutputs[2].VideoOutFeedback` = HdmiInputs[2]; 0: `HdmiDmLiteOutputs[2].VideoOutFeedback` = none |

Sent with no property change in the program:

- device digital: 1, 4-10, 17-20, 23, 28-32, 49-50, 53-64; analog: 3-20, 22-120, 200-220; serial: 9-10, 13-20, 24, 29-120
- c02.c03.c01 digital: 3-10, 13-30, 52-64; analog: 13-120; serial: 1-120
- c02.c03.c02 digital: 3-10, 13-30, 52-64; analog: 13-120; serial: 1-120
- c03 digital: 3-16; analog: 1-120; serial: 8-120
- c01.c07 digital: 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-20, 24-120
- c01.c08 digital: 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-20, 24-120
- c02.c01.c06 digital: 1-10, 13-30, 49-50, 52-64; analog: 10, 13-120; serial: 1-120
- c02.c01 digital: 1-4, 6-14, 17-18, 25-32; analog: 1-2, 6-20, 25-26, 32, 35-120; serial: 1-120
- c02.c01.c03 digital: (none); analog: 5-120; serial: 2-120
- c02.c01.c04 digital: 97-100, 103-112; analog: 1-17, 19-100, 102-200, 202-241; serial: 1-241
- c02.c01.c05 digital: 97-100, 103-112; analog: 1-100, 102-200, 204-300, 302-341; serial: 1-341
- c02.c02.c06 digital: 1-10, 13-30, 49-50, 52-64; analog: 10, 13-120; serial: 1-120
- c02.c02 digital: 1-4, 6-14, 17-18, 25-32; analog: 1-2, 6-20, 25-26, 32, 35-120; serial: 1-120
- c02.c02.c03 digital: 2-16; analog: 5-120; serial: 2-120
- c02.c02.c04 digital: 97-100, 103-112; analog: 1-100, 102-200, 202-241; serial: 1-241
- c02.c02.c05 digital: 97-100, 103-112; analog: 1-100, 102-200, 204-300, 302-341; serial: 1-341
- c01.c01 digital: 1, 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-120
- c01.c02 digital: 1, 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-120
- c01.c06 digital: 1, 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-120
- c01.c09 digital: 1-2, 5-6, 9-20, 30, 32, 36, 39, 45-48; analog: 13-120; serial: 1-120
- c02.c01.c01 digital: 5-12, 15-16, 20-32; analog: 1, 3-11, 13-24, 27-120; serial: 5-11, 13-120
- c02.c01.c02 digital: 5-12, 15-17, 20-32; analog: 1-11, 13-24, 27-120; serial: 5-11, 13-120
- c02.c01.c04.c01 digital: 97-100, 121-128; analog: 1-100, 102-144; serial: 1-100, 102-144
- c02.c01.c04.c02 digital: 193-200, 203-208; analog: 1-100, 102-200, 202-242; serial: 1-100, 102-200, 202-242
- c02.c01.c05.c01 digital: 97-100, 121-128; analog: 1-100, 102-144; serial: 1-100, 102-144
- c02.c01.c05.c02 digital: 193-200, 203-208; analog: 1-100, 102-200, 202-242; serial: 1-100, 102-200, 202-242
- c02.c02.c01 digital: 5-12, 15-16, 20-32; analog: 1, 3-11, 13-24, 27-120; serial: 5-11, 13-120
- c02.c02.c02 digital: 5-12, 15-17, 20-32; analog: 1-11, 13-24, 27-120; serial: 5-11, 13-120
- c02.c02.c04.c01 digital: 97-100, 121-128; analog: 1-100, 102-144; serial: 1-100, 102-144
- c02.c02.c04.c02 digital: 193-200, 203-208; analog: 1-100, 102-200, 202-242; serial: 1-100, 102-200, 202-242
- c02.c02.c05.c01 digital: 97-100, 121-128; analog: 1-100, 102-144; serial: 1-100, 102-144
- c02.c02.c05.c02 digital: 193-200, 203-208; analog: 1-100, 102-200, 202-242; serial: 1-100, 102-200, 202-242

## Unknown frames not caused by a command

(none)
