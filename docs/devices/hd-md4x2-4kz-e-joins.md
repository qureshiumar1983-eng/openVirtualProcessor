# HdMd4x24kzE join map (CIP probe sweep)

Generated 2027-01-01T18:52:09.2712483-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `HdMd4x24kzE` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 381 commands, 407 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c02.c01.c02 | `AuxiliaryOutputs[1]` |
| c02.c02.c02 | `AuxiliaryOutputs[2]` |
| c03 | `Network` |
| c01.c01 | `HdmiInputs[1].HdmiInputPort` |
| c01.c02 | `HdmiInputs[2].HdmiInputPort` |
| c01.c03 | `HdmiInputs[3].HdmiInputPort` |
| c01.c04 | `HdmiInputs[4].HdmiInputPort` |
| c02.c01.c01 | `HdmiOutputs[1].HdmiOutputPort` |
| c02.c02.c01 | `HdmiOutputs[2].HdmiOutputPort` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Device.FollowOutputOn` | d15 | digital | call → true, false |
| `Device.FollowOutputOff` | d16 | digital | call → true, false |
| `Device.PriorityRouteOn` | d13 | digital | call → true, false |
| `Device.PriorityRouteOff` | d14 | digital | call → true, false |
| `Device.AutoRouteOn` | d11 | digital | call → true, false |
| `Device.AutoRouteOff` | d12 | digital | call → true, false |
| `Device.EnableFrontPanelLock` | d21 | digital | call → true, false |
| `Device.DisableFrontPanelLock` | d22 | digital | call → true, false |
| `Device.EnableFrontPanelLed` | d24 | digital | call → true, false |
| `Device.DisableFrontPanelLed` | d25 | digital | call → true, false |
| `Device.EnableUsbPort` | d26 | digital | call → true, false |
| `Device.DisableUsbPort` | d27 | digital | call → true, false |
| `Device.DownloadConfiguration` | d51 | digital | call → true, false |
| `Device.UploadConfiguration` | d52 | digital | call → true, false |
| `HdmiInputs[1].Name` | s1 | serial | s4-test → s4-test; s4-other → s4-other |
| `HdmiInputs[2].Name` | s2 | serial | s5-test → s5-test; s5-other → s5-other |
| `HdmiInputs[3].Name` | s3 | serial | s6-test → s6-test; s6-other → s6-other |
| `HdmiInputs[4].Name` | s4 | serial | s7-test → s7-test; s7-other → s7-other |
| `HdmiOutputs[1].Name` | s11 | serial | s8-test → s8-test; s8-other → s8-other |
| `HdmiOutputs[2].Name` | s12 | serial | s10-test → s10-test; s10-other → s10-other |
| `AuxiliaryOutputs[1].Volume` | c02.c01.c02.a11 | analog | 1013 → 1013; 7 → 7 |
| `AuxiliaryOutputs[1].Stereo` | c02.c01.c02.d11 | digital | call → true, false |
| `AuxiliaryOutputs[1].Mono` | c02.c01.c02.d12 | digital | call → true, false |
| `AuxiliaryOutputs[1].AudioMute` | c02.c01.c02.d1 | digital | call → true, false |
| `AuxiliaryOutputs[1].AudioUnmute` | c02.c01.c02.d2 | digital | call → true, false |
| `AuxiliaryOutputs[2].Volume` | c02.c02.c02.a11 | analog | 1017 → 1017; 7 → 7 |
| `AuxiliaryOutputs[2].Stereo` | c02.c02.c02.d11 | digital | call → true, false |
| `AuxiliaryOutputs[2].Mono` | c02.c02.c02.d12 | digital | call → true, false |
| `AuxiliaryOutputs[2].AudioMute` | c02.c02.c02.d1 | digital | call → true, false |
| `AuxiliaryOutputs[2].AudioUnmute` | c02.c02.c02.d2 | digital | call → true, false |
| `Network.HostName` | c03.s1 | serial | s20-test → s20-test; s20-other → s20-other |
| `Network.EnableDhcp` | c03.d1 | digital | call → true, false |
| `Network.DisableDhcp` | c03.d2 | digital | call → true, false |
| `HdmiInputs[1].HdmiInputPort.HdcpReceiveCapability` | c01.c01.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[1].HdmiInputPort.Priority` | c01.c01.a3 | analog | 1022 → 1022; 7 → 7 |
| `HdmiInputs[2].HdmiInputPort.HdcpReceiveCapability` | c01.c02.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[2].HdmiInputPort.Priority` | c01.c02.a3 | analog | 1026 → 1026; 7 → 7 |
| `HdmiInputs[3].HdmiInputPort.HdcpReceiveCapability` | c01.c03.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[3].HdmiInputPort.Priority` | c01.c03.a3 | analog | 1030 → 1030; 7 → 7 |
| `HdmiInputs[4].HdmiInputPort.HdcpReceiveCapability` | c01.c04.a1 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[4].HdmiInputPort.Priority` | c01.c04.a3 | analog | 1034 → 1034; 7 → 7 |
| `HdmiOutputs[1].HdmiOutputPort.HdcpTransmitterMode` | c02.c01.c01.a12 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3; NotSupported → 65535 |
| `HdmiOutputs[1].HdmiOutputPort.Mute` | c02.c01.c01.d11 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.Unmute` | c02.c01.c01.d12 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.EnableOutput` | c02.c01.c01.d13 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.DisableOutput` | c02.c01.c01.d14 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.EnableVideoBlank` | c02.c01.c01.d15 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.DisableVideoBlank` | c02.c01.c01.d16 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.DetectVacancy` | c02.c01.c01.d18 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.DetectOccupancy` | c02.c01.c01.d19 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.EnableAutomaticPowerSettings` | c02.c01.c01.d20 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.DisableAutomaticPowerSettings` | c02.c01.c01.d21 | digital | call → true, false |
| `HdmiOutputs[1].HdmiOutputPort.InputPriorities(bytes)` | c02.c01.c01.s5 | serial | counting up → 1,2,3,4; counting down → 4,3,2,1 |
| `HdmiOutputs[2].HdmiOutputPort.HdcpTransmitterMode` | c02.c02.c01.a12 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3; NotSupported → 65535 |
| `HdmiOutputs[2].HdmiOutputPort.Mute` | c02.c02.c01.d11 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.Unmute` | c02.c02.c01.d12 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.EnableOutput` | c02.c02.c01.d13 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.DisableOutput` | c02.c02.c01.d14 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.EnableVideoBlank` | c02.c02.c01.d15 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.DisableVideoBlank` | c02.c02.c01.d16 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.DetectVacancy` | c02.c02.c01.d18 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.DetectOccupancy` | c02.c02.c01.d19 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.EnableAutomaticPowerSettings` | c02.c02.c01.d20 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.DisableAutomaticPowerSettings` | c02.c02.c01.d21 | digital | call → true, false |
| `HdmiOutputs[2].HdmiOutputPort.InputPriorities(bytes)` | c02.c02.c01.s5 | serial | counting up → 1,2,3,4; counting down → 4,3,2,1 |
| `HdmiInputs[1].HdmiInputPort.StreamCec.Send` | c01.c01.s11 | serial | s41-test → s41-test; s41-other → s41-other |
| `HdmiInputs[2].HdmiInputPort.StreamCec.Send` | c01.c02.s11 | serial | s46-test → s46-test; s46-other → s46-other |
| `HdmiInputs[3].HdmiInputPort.StreamCec.Send` | c01.c03.s11 | serial | s51-test → s51-test; s51-other → s51-other |
| `HdmiInputs[4].HdmiInputPort.StreamCec.Send` | c01.c04.s11 | serial | s56-test → s56-test; s56-other → s56-other |
| `HdmiOutputs[1].HdmiOutputPort.StreamCec.Send` | c02.c01.c01.s11 | serial | s61-test → s61-test; s61-other → s61-other |
| `HdmiOutputs[2].HdmiOutputPort.StreamCec.Send` | c02.c02.c01.s11 | serial | s66-test → s66-test; s66-other → s66-other |
| `HdmiOutputs[1].VideoOut` | a1 | analog | HdmiInputs[1] → 1; HdmiInputs[2] → 2; HdmiInputs[3] → 3; HdmiInputs[4] → 4; none → 0 |
| `HdmiOutputs[2].VideoOut` | a2 | analog | HdmiInputs[1] → 1; HdmiInputs[2] → 2; HdmiInputs[3] → 3; HdmiInputs[4] → 4; none → 0 |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

- `Device.EnableUSBBreakaway`: Attempt to set BoolValue of NullSig
- `Device.USBEnter`: Attempt to set BoolValue of NullSig
- `Device.VideoEnter`: Attempt to set BoolValue of NullSig
- `HdmiOutputs[1].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `HdmiOutputs[2].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `AuxiliaryOutputs[1].Delay`: Attempt to set UShortValue of NullSig
- `AuxiliaryOutputs[1].AudioFollowsOutputOn`
- `AuxiliaryOutputs[1].AudioFollowsOutputOff`
- `AuxiliaryOutputs[1].RouteAudioToAuxiliary(enum)`
- `AuxiliaryOutputs[1].AudioFollowsOutputSelect(enum)`
- `AuxiliaryOutputs[2].Delay`: Attempt to set UShortValue of NullSig
- `AuxiliaryOutputs[2].AudioFollowsOutputOn`
- `AuxiliaryOutputs[2].AudioFollowsOutputOff`
- `AuxiliaryOutputs[2].RouteAudioToAuxiliary(enum)`
- `AuxiliaryOutputs[2].AudioFollowsOutputSelect(enum)`
- `HdmiInputs[1].HdmiInputPort.HdcpSupportedLevel`
- `HdmiInputs[1].HdmiInputPort.HdmiAudioMode`
- `HdmiInputs[1].HdmiInputPort.HdcpSupportOn`
- `HdmiInputs[1].HdmiInputPort.HdcpSupportOff`
- `HdmiInputs[2].HdmiInputPort.HdcpSupportedLevel`
- `HdmiInputs[2].HdmiInputPort.HdmiAudioMode`
- `HdmiInputs[2].HdmiInputPort.HdcpSupportOn`
- `HdmiInputs[2].HdmiInputPort.HdcpSupportOff`
- `HdmiInputs[3].HdmiInputPort.HdcpSupportedLevel`
- `HdmiInputs[3].HdmiInputPort.HdmiAudioMode`
- `HdmiInputs[3].HdmiInputPort.HdcpSupportOn`
- `HdmiInputs[3].HdmiInputPort.HdcpSupportOff`
- `HdmiInputs[4].HdmiInputPort.HdcpSupportedLevel`
- `HdmiInputs[4].HdmiInputPort.HdmiAudioMode`
- `HdmiInputs[4].HdmiInputPort.HdcpSupportOn`
- `HdmiInputs[4].HdmiInputPort.HdcpSupportOff`
- `HdmiInputs[1].HdmiInputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[1].HdmiInputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[1].HdmiInputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[1].HdmiInputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiInputs[2].HdmiInputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[2].HdmiInputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[2].HdmiInputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[2].HdmiInputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiInputs[3].HdmiInputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[3].HdmiInputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[3].HdmiInputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[3].HdmiInputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiInputs[4].HdmiInputPort.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `HdmiInputs[4].HdmiInputPort.VideoAttributes.MaximumColorDepth`
- `HdmiInputs[4].HdmiInputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[4].HdmiInputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.MaximumColorDepth`
- `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiOutputs[1].HdmiOutputPort.AudioOutput.Volume`: Attempt to set UShortValue of NullSig
- `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.MaximumColorDepth`
- `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for : Hdmi Stream
- `HdmiOutputs[2].HdmiOutputPort.AudioOutput.Volume`: Attempt to set UShortValue of NullSig

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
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
| a1 | analog | `HdmiOutputs[1].VideoOutFeedback` |
| a2 | analog | `HdmiOutputs[2].VideoOutFeedback` |
| a21 | analog | `Device.ConfigurationErrorFeedback` |
| s1 | serial | `HdmiInputs[1].NameFeedback` |
| s2 | serial | `HdmiInputs[2].NameFeedback` |
| s3 | serial | `HdmiInputs[3].NameFeedback` |
| s4 | serial | `HdmiInputs[4].NameFeedback` |
| s11 | serial | `HdmiOutputs[1].NameFeedback` |
| s12 | serial | `HdmiOutputs[2].NameFeedback` |
| s21 | serial | `Device.ModelNameFeedback` |
| s22 | serial | `Device.SerialNumberFeedback` |
| s23 | serial | `Device.FirmwareVersionFeedback` |
| c01.c01.d2 | digital | `HdmiInputs[1].HdmiInputPort.SyncDetectedFeedback` |
| c01.c01.d3 | digital | `HdmiInputs[1].HdmiInputPort.VideoAttributes.InterlacedFeedback` |
| c01.c01.d5 | digital | `HdmiInputs[1].HdmiInputPort.StreamCec.ErrorFeedback` |
| c01.c01.a1 | analog | `HdmiInputs[1].HdmiInputPort.HdcpReceiveCapability` |
| c01.c01.a3 | analog | `HdmiInputs[1].HdmiInputPort.Priority` |
| c01.c01.a11 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c01.a12 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c01.a13 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c01.a14 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c01.a21 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c01.a22 | analog | `HdmiInputs[1].HdmiInputPort.HdcpSupportedLevelFeedback` |
| c01.c01.a23 | analog | `HdmiInputs[1].HdmiInputPort.ContentStreamTypeFeedback` |
| c01.c01.a31 | analog | `HdmiInputs[1].HdmiInputPort.Audio.AudioFormatFeedback` |
| c01.c01.a32 | analog | `HdmiInputs[1].HdmiInputPort.Audio.AudioChannelsFeedback` |
| c01.c01.a33 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.DeepColorFeedback` |
| c01.c01.a34 | analog | `HdmiInputs[1].HdmiInputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c01.s1 | serial | `HdmiInputs[1].HdmiInputPort.EdidNameFeedback` |
| c01.c01.s12 | serial | `HdmiInputs[1].HdmiInputPort.StreamCec.Received` |
| c01.c02.d2 | digital | `HdmiInputs[2].HdmiInputPort.SyncDetectedFeedback` |
| c01.c02.d3 | digital | `HdmiInputs[2].HdmiInputPort.VideoAttributes.InterlacedFeedback` |
| c01.c02.d5 | digital | `HdmiInputs[2].HdmiInputPort.StreamCec.ErrorFeedback` |
| c01.c02.a1 | analog | `HdmiInputs[2].HdmiInputPort.HdcpReceiveCapability` |
| c01.c02.a3 | analog | `HdmiInputs[2].HdmiInputPort.Priority` |
| c01.c02.a11 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c02.a12 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c02.a13 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c02.a14 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c02.a21 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c02.a22 | analog | `HdmiInputs[2].HdmiInputPort.HdcpSupportedLevelFeedback` |
| c01.c02.a23 | analog | `HdmiInputs[2].HdmiInputPort.ContentStreamTypeFeedback` |
| c01.c02.a31 | analog | `HdmiInputs[2].HdmiInputPort.Audio.AudioFormatFeedback` |
| c01.c02.a32 | analog | `HdmiInputs[2].HdmiInputPort.Audio.AudioChannelsFeedback` |
| c01.c02.a33 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.DeepColorFeedback` |
| c01.c02.a34 | analog | `HdmiInputs[2].HdmiInputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c02.s1 | serial | `HdmiInputs[2].HdmiInputPort.EdidNameFeedback` |
| c01.c02.s12 | serial | `HdmiInputs[2].HdmiInputPort.StreamCec.Received` |
| c01.c03.d2 | digital | `HdmiInputs[3].HdmiInputPort.SyncDetectedFeedback` |
| c01.c03.d3 | digital | `HdmiInputs[3].HdmiInputPort.VideoAttributes.InterlacedFeedback` |
| c01.c03.d5 | digital | `HdmiInputs[3].HdmiInputPort.StreamCec.ErrorFeedback` |
| c01.c03.a1 | analog | `HdmiInputs[3].HdmiInputPort.HdcpReceiveCapability` |
| c01.c03.a3 | analog | `HdmiInputs[3].HdmiInputPort.Priority` |
| c01.c03.a11 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c03.a12 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c03.a13 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c03.a14 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.AspectRatioFeedback` |
| c01.c03.a21 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c03.a22 | analog | `HdmiInputs[3].HdmiInputPort.HdcpSupportedLevelFeedback` |
| c01.c03.a23 | analog | `HdmiInputs[3].HdmiInputPort.ContentStreamTypeFeedback` |
| c01.c03.a31 | analog | `HdmiInputs[3].HdmiInputPort.Audio.AudioFormatFeedback` |
| c01.c03.a32 | analog | `HdmiInputs[3].HdmiInputPort.Audio.AudioChannelsFeedback` |
| c01.c03.a33 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.DeepColorFeedback` |
| c01.c03.a34 | analog | `HdmiInputs[3].HdmiInputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c03.s1 | serial | `HdmiInputs[3].HdmiInputPort.EdidNameFeedback` |
| c01.c03.s12 | serial | `HdmiInputs[3].HdmiInputPort.StreamCec.Received` |
| c01.c04.d2 | digital | `HdmiInputs[4].HdmiInputPort.SyncDetectedFeedback` |
| c01.c04.d3 | digital | `HdmiInputs[4].HdmiInputPort.VideoAttributes.InterlacedFeedback` |
| c01.c04.d5 | digital | `HdmiInputs[4].HdmiInputPort.StreamCec.ErrorFeedback` |
| c01.c04.a1 | analog | `HdmiInputs[4].HdmiInputPort.HdcpReceiveCapability` |
| c01.c04.a3 | analog | `HdmiInputs[4].HdmiInputPort.Priority` |
| c01.c04.a11 | analog | `HdmiInputs[4].HdmiInputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c04.a12 | analog | `HdmiInputs[4].HdmiInputPort.VideoAttributes.VerticalResolutionFeedback` |
| c01.c04.a13 | analog | `HdmiInputs[4].HdmiInputPort.VideoAttributes.FramesPerSecondFeedback` |
| c01.c04.a21 | analog | `HdmiInputs[4].HdmiInputPort.VideoAttributes.HdcpStateFeedback` |
| c01.c04.a22 | analog | `HdmiInputs[4].HdmiInputPort.HdcpSupportedLevelFeedback` |
| c01.c04.a23 | analog | `HdmiInputs[4].HdmiInputPort.ContentStreamTypeFeedback` |
| c01.c04.a31 | analog | `HdmiInputs[4].HdmiInputPort.Audio.AudioFormatFeedback` |
| c01.c04.a32 | analog | `HdmiInputs[4].HdmiInputPort.Audio.AudioChannelsFeedback` |
| c01.c04.a33 | analog | `HdmiInputs[4].HdmiInputPort.VideoAttributes.DeepColorFeedback` |
| c01.c04.a34 | analog | `HdmiInputs[4].HdmiInputPort.VideoAttributes.ColorSpaceFeedback` |
| c01.c04.s1 | serial | `HdmiInputs[4].HdmiInputPort.EdidNameFeedback` |
| c01.c04.s12 | serial | `HdmiInputs[4].HdmiInputPort.StreamCec.Received` |
| c02.c01.c01.d1 | digital | `HdmiOutputs[1].HdmiOutputPort.HotplugDetectedFeedback` |
| c02.c01.c01.d2 | digital | `HdmiOutputs[1].HdmiOutputPort.DisabledByHdcpFeedback` |
| c02.c01.c01.d3 | digital | `HdmiOutputs[1].HdmiOutputPort.StreamCec.ErrorFeedback` |
| c02.c01.c01.d4 | digital | `HdmiOutputs[1].HdmiOutputPort.TransmittingFeedback` |
| c02.c01.c01.d5 | digital | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.InterlacedFeedback` |
| c02.c01.c01.d11 | digital | `HdmiOutputs[1].HdmiOutputPort.MuteFeedback` |
| c02.c01.c01.d12 | digital | `HdmiOutputs[1].HdmiOutputPort.UnmuteFeedback` |
| c02.c01.c01.d13 | digital | `HdmiOutputs[1].HdmiOutputPort.OutputEnabledFeedback` |
| c02.c01.c01.d14 | digital | `HdmiOutputs[1].HdmiOutputPort.OutputDisabledFeedback` |
| c02.c01.c01.d15 | digital | `HdmiOutputs[1].HdmiOutputPort.VideoBlankEnabledFeedback` |
| c02.c01.c01.d16 | digital | `HdmiOutputs[1].HdmiOutputPort.VideoBlankDisabledFeedback` |
| c02.c01.c01.d18 | digital | `HdmiOutputs[1].HdmiOutputPort.VacancyDetectedFeedback` |
| c02.c01.c01.d19 | digital | `HdmiOutputs[1].HdmiOutputPort.OccupancyDetectedFeedback` |
| c02.c01.c01.d20 | digital | `HdmiOutputs[1].HdmiOutputPort.AutomaticPowerSettingsEnabledFeedback` |
| c02.c01.c01.d21 | digital | `HdmiOutputs[1].HdmiOutputPort.AutomaticPowerSettingsDisabledFeedback` |
| c02.c01.c01.a12 | analog | `HdmiOutputs[1].HdmiOutputPort.HdcpTransmitterModeFeedback` |
| c02.c01.c01.a21 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c02.c01.c01.a22 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.VerticalResolutionFeedback` |
| c02.c01.c01.a23 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.FramesPerSecondFeedback` |
| c02.c01.c01.a24 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.AspectRatioFeedback` |
| c02.c01.c01.a25 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.HdcpStateFeedback` |
| c02.c01.c01.a27 | analog | `HdmiOutputs[1].HdmiOutputPort.AudioOutput.AudioFormatFeedback` |
| c02.c01.c01.a28 | analog | `HdmiOutputs[1].HdmiOutputPort.AudioOutput.AudioChannelsFeedback` |
| c02.c01.c01.a29 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.DeepColorFeedback` |
| c02.c01.c01.a30 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.MaximumColorDepthFeedback` |
| c02.c01.c01.a31 | analog | `HdmiOutputs[1].HdmiOutputPort.VideoAttributes.ColorSpaceFeedback` |
| c02.c01.c01.s1 | serial | `HdmiOutputs[1].HdmiOutputPort.ConnectedDevice.Manufacturer` |
| c02.c01.c01.s2 | serial | `HdmiOutputs[1].HdmiOutputPort.ConnectedDevice.Name` |
| c02.c01.c01.s3 | serial | `HdmiOutputs[1].HdmiOutputPort.ConnectedDevice.PreferredTiming` |
| c02.c01.c01.s4 | serial | `HdmiOutputs[1].HdmiOutputPort.ConnectedDevice.SerialNumber` |
| c02.c01.c01.s12 | serial | `HdmiOutputs[1].HdmiOutputPort.StreamCec.Received` |
| c02.c01.c02.d1 | digital | `AuxiliaryOutputs[1].AudioMuteFeedback` |
| c02.c01.c02.d2 | digital | `AuxiliaryOutputs[1].AudioUnmuteFeedback` |
| c02.c01.c02.d11 | digital | `AuxiliaryOutputs[1].StereoFeedback` |
| c02.c01.c02.d12 | digital | `AuxiliaryOutputs[1].MonoFeedback` |
| c02.c01.c02.a11 | analog | `AuxiliaryOutputs[1].VolumeFeedback` |
| c02.c02.c01.d1 | digital | `HdmiOutputs[2].HdmiOutputPort.HotplugDetectedFeedback` |
| c02.c02.c01.d2 | digital | `HdmiOutputs[2].HdmiOutputPort.DisabledByHdcpFeedback` |
| c02.c02.c01.d3 | digital | `HdmiOutputs[2].HdmiOutputPort.StreamCec.ErrorFeedback` |
| c02.c02.c01.d4 | digital | `HdmiOutputs[2].HdmiOutputPort.TransmittingFeedback` |
| c02.c02.c01.d5 | digital | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.InterlacedFeedback` |
| c02.c02.c01.d11 | digital | `HdmiOutputs[2].HdmiOutputPort.MuteFeedback` |
| c02.c02.c01.d12 | digital | `HdmiOutputs[2].HdmiOutputPort.UnmuteFeedback` |
| c02.c02.c01.d13 | digital | `HdmiOutputs[2].HdmiOutputPort.OutputEnabledFeedback` |
| c02.c02.c01.d14 | digital | `HdmiOutputs[2].HdmiOutputPort.OutputDisabledFeedback` |
| c02.c02.c01.d15 | digital | `HdmiOutputs[2].HdmiOutputPort.VideoBlankEnabledFeedback` |
| c02.c02.c01.d16 | digital | `HdmiOutputs[2].HdmiOutputPort.VideoBlankDisabledFeedback` |
| c02.c02.c01.d18 | digital | `HdmiOutputs[2].HdmiOutputPort.VacancyDetectedFeedback` |
| c02.c02.c01.d19 | digital | `HdmiOutputs[2].HdmiOutputPort.OccupancyDetectedFeedback` |
| c02.c02.c01.d20 | digital | `HdmiOutputs[2].HdmiOutputPort.AutomaticPowerSettingsEnabledFeedback` |
| c02.c02.c01.d21 | digital | `HdmiOutputs[2].HdmiOutputPort.AutomaticPowerSettingsDisabledFeedback` |
| c02.c02.c01.a12 | analog | `HdmiOutputs[2].HdmiOutputPort.HdcpTransmitterModeFeedback` |
| c02.c02.c01.a21 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.HorizontalResolutionFeedback` |
| c02.c02.c01.a22 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.VerticalResolutionFeedback` |
| c02.c02.c01.a23 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.FramesPerSecondFeedback` |
| c02.c02.c01.a24 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.AspectRatioFeedback` |
| c02.c02.c01.a25 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.HdcpStateFeedback` |
| c02.c02.c01.a27 | analog | `HdmiOutputs[2].HdmiOutputPort.AudioOutput.AudioFormatFeedback` |
| c02.c02.c01.a28 | analog | `HdmiOutputs[2].HdmiOutputPort.AudioOutput.AudioChannelsFeedback` |
| c02.c02.c01.a29 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.DeepColorFeedback` |
| c02.c02.c01.a30 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.MaximumColorDepthFeedback` |
| c02.c02.c01.a31 | analog | `HdmiOutputs[2].HdmiOutputPort.VideoAttributes.ColorSpaceFeedback` |
| c02.c02.c01.s1 | serial | `HdmiOutputs[2].HdmiOutputPort.ConnectedDevice.Manufacturer` |
| c02.c02.c01.s2 | serial | `HdmiOutputs[2].HdmiOutputPort.ConnectedDevice.Name` |
| c02.c02.c01.s3 | serial | `HdmiOutputs[2].HdmiOutputPort.ConnectedDevice.PreferredTiming` |
| c02.c02.c01.s4 | serial | `HdmiOutputs[2].HdmiOutputPort.ConnectedDevice.SerialNumber` |
| c02.c02.c01.s12 | serial | `HdmiOutputs[2].HdmiOutputPort.StreamCec.Received` |
| c02.c02.c02.d1 | digital | `AuxiliaryOutputs[2].AudioMuteFeedback` |
| c02.c02.c02.d2 | digital | `AuxiliaryOutputs[2].AudioUnmuteFeedback` |
| c02.c02.c02.d11 | digital | `AuxiliaryOutputs[2].StereoFeedback` |
| c02.c02.c02.d12 | digital | `AuxiliaryOutputs[2].MonoFeedback` |
| c02.c02.c02.a11 | analog | `AuxiliaryOutputs[2].VolumeFeedback` |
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
| a1 | 1: `HdmiOutputs[1].VideoOutFeedback` = HdmiInputs[1]; 2: `HdmiOutputs[1].VideoOutFeedback` = HdmiInputs[2]; 0: `HdmiOutputs[1].VideoOutFeedback` = none |
| a2 | 1: `HdmiOutputs[2].VideoOutFeedback` = HdmiInputs[1]; 2: `HdmiOutputs[2].VideoOutFeedback` = HdmiInputs[2]; 0: `HdmiOutputs[2].VideoOutFeedback` = none |

Sent with no property change in the program:

- device digital: 1-10, 17-20, 23, 28-32, 49-50, 53-64; analog: 3-20, 22-120, 200-220; serial: 5-10, 13-20, 24-120
- c02.c01.c02 digital: 3-10, 13-16; analog: 1-10, 12-120; serial: 1-120
- c02.c02.c02 digital: 3-10, 13-16; analog: 1-10, 12-120; serial: 1-120
- c03 digital: 3-16; analog: 1-120; serial: 8-120
- c01.c01 digital: 1, 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-120
- c01.c02 digital: 1, 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-120
- c01.c03 digital: 1, 4, 6-16; analog: 2, 4-10, 15-20, 24-30, 35-120; serial: 2-11, 13-120
- c01.c04 digital: 1, 4, 6-16; analog: 2, 4-10, 14-20, 24-30, 35-120; serial: 2-11, 13-120
- c02.c01.c01 digital: 6-10, 17, 22-32; analog: 1-11, 13-20, 26, 32-120; serial: 5-11, 13-120
- c02.c02.c01 digital: 6-10, 17, 22-32; analog: 1-11, 13-20, 26, 32-120; serial: 5-11, 13-120

## Unknown frames not caused by a command

(none)
