# DmRmc4kzScalerC join map (CIP probe sweep)

Generated 2027-01-01T23:29:35.3700247-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmRmc4kzScalerC` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 284 commands, 456 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c06 | `HdmiIn` |
| c04 | `DmInput` |
| c03 | `Scaler` |
| c01 | `ComPorts[1]` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Device.AudioVideoSource` | a3 | analog | NoSource → 0; Auto → 0; DM → 1; HDMI → 2 |
| `HdmiIn.SourcePriority` | c06.a312 | analog | Off → 0; High → 1; Low → 2; NA → 10 |
| `HdmiIn.HdcpCapability` | c06.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `DmInput.SourcePriority` | a311 | analog | Off → 0; High → 1; Low → 2; NA → 10 |
| `DmInput.HdcpCapability` | c04.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `AudioOutput.Volume` | a589 | analog | 1011 → 1011; 7 → 7 |
| `AudioOutput.AudioOutState` | d118 | digital | true → true; false → false |
| `RelayPorts[1].State` | d110 | digital | true → true; false → false |
| `RelayPorts[1].Open` | d110 | digital | call → false |
| `RelayPorts[1].Close` | d110 | digital | call → true |
| `RelayPorts[2].State` | d160 | digital | true → true; false → false |
| `RelayPorts[2].Open` | d160 | digital | call → false |
| `RelayPorts[2].Close` | d160 | digital | call → true |
| `HdmiOutput.Enabled` | d482 | digital | true → true; false → false |
| `HdmiOutput.Disabled` | d483 | digital | true → true; false → false |
| `HdmiOutput.AudioMute` | d552 | digital | true → true; false → false |
| `HdmiOutput.ColorSpaceMode` | a519 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `HdmiOutput.HdcpTransmitterMode` | a529 | analog | FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `HdmiOutput.BlankEnabled` | d484 | digital | call → true, false |
| `HdmiOutput.BlankDisabled` | d485 | digital | call → true, false |
| `Scaler.UserFreezeEnable` | c03.d518 | digital | true → true; false → false |
| `Scaler.UserFreezeDisable` | c03.d519 | digital | true → true; false → false |
| `Scaler.UnderscanMode` | c03.a494 | analog | None → 0; ModeOne → 1; ModeTwo → 2; ModeThree → 3 |
| `Scaler.DisplayMode` | c03.a495 | analog | Maintain → 0; Stretch → 1; OneToOne → 2; Zoom → 3; None → 10000 |
| `Scaler.WallMode` | c03.a496 | analog | Disabled → 0; Mode11 → 11; Mode12 → 12; Mode13 → 13; Mode14 → 14; Mode21 → 21; Mode74 → 74; Mode75 → 75; Mode76 → 76 |
| `Scaler.WallModeRaw` | c03.a496 | analog | 1029 → 1029; 7 → 7 |
| `Scaler.Resolution` | c03.a500 | analog | EDIDPreferred → 0; EDIDPreferredDmLite → 0; EDIDPreferredDmEssentials → 0; EDIDPreferredHdmi → 1; Res640x480PC → 1; Res720x480iNTSC → 2; Res1920x1080pAt30HzNTSC → 65; Res1920x1080pAt25HzPAL → 66; None → 10000 |
| `Scaler.ScalingMode` | c03.a502 | analog | Disable → 0; Enable → 1; MatchContent → 2 |
| `Scaler.HorizontalBezelCompensation` | c03.a522 | analog | 1032 → 1032; 7 → 7 |
| `Scaler.VerticalBezelCompensation` | c03.a523 | analog | 1033 → 1033; 7 → 7 |
| `Scaler.StandbyTimeout` | c03.a520 | analog | AlwaysOn → 0; FiveSeconds → 1; TenSeconds → 2; FifteenSeconds → 3; ThirtySeconds → 4; SixtySeconds → 5; NinetySeconds → 6; None → 10000 |
| `Scaler.ColorSpaceMode` | c03.a577 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `Scaler.MaximumColorDepth` | c03.a578 | analog | Undetermined → 0; EightBitMode → 8; TenBitMode → 10; TwelveBitMode → 12 |
| `ComPorts[1].RTS` | c01.d1 | digital | true → true; false → false |
| `ComPorts[1].BREAK` | c01.d13 | digital | true → true; false → false |
| `ComPorts[1].SendShortBreak` | c01.d3 | digital | call → true |
| `HdmiIn.StreamCec.Send` | c06.s281 | serial | s52-test → s52-test; s52-other → s52-other |
| `DmInput.StreamCec.Send` | c04.s281 | serial | s56-test → s56-test; s56-other → s56-other |
| `DmInput.VideoControls.OverscanMode` | c04.a429 | analog | None → 0; ModeOne → 1; ModeTwo → 2; ModeThree → 3 |
| `HdmiOutput.StreamCec.Send` | s284 | serial | s67-test → s67-test; s67-other → s67-other |

### Frames the probe did not decode

| Property | Set | Frame | Hex |
|---|---|---|---|
| `IROutputPorts[1].SendSerialData(serial)` | m41-test | 0x05 | `0E1600030040006D34312D74657374` |
| `IROutputPorts[1].SendSerialData(serial)` | m41-other | 0x05 | `0F1600030040006D34312D6F74686572` |
| `IROutputPorts[2].SendSerialData(serial)` | m44-test | 0x05 | `0E1601030040006D34342D74657374` |
| `IROutputPorts[2].SendSerialData(serial)` | m44-other | 0x05 | `0F1601030040006D34342D6F74686572` |
| `ComPorts[1].TransmitString` | s45-test | 0x05 | `0A12007334352D74657374` |
| `ComPorts[1].TransmitString` | s45-other | 0x05 | `0B12007334352D6F74686572` |
| `ComPorts[1].Send(serial)` | m50-test | 0x05 | `0A12006D35302D74657374` |
| `ComPorts[1].Send(serial)` | m50-other | 0x05 | `0B12006D35302D6F74686572` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800000400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate600, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800001400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate1200, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800002400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate1800, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800080400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate2400, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800003400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate3600, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800081400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate38400, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800007400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate57600, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800085400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate115200, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800086400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits8, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800020400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityEven, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800008400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityOdd, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800018400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityMark, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800010400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits2, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800040400000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeRTS, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800000440000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeCTS, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800000420000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeRTSCTS, ComspecSoftwareHandshakeNone, true | 0x05 | `0712800000460000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeXON, true | 0x05 | `0712800000580000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeXONT, true | 0x05 | `0712800000480000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeXONR, true | 0x05 | `0712800000500000` |
| `ComPorts[1].SetComPortSpec(enum, enum, enum, enum, enum, enum, enum, digital)` | ComspecBaudRate300, ComspecDataBits7, ComspecParityNone, ComspecStopBits1, ComspecProtocolRS232, ComspecHardwareHandshakeNone, ComspecSoftwareHandshakeNone, false | 0x05 | `0712800000000000` |

### Set in the program, nothing on the wire

- `HdmiIn.OverscanMode`
- `HdmiIn.HdcpSupportOn`
- `HdmiIn.HdcpSupportOff`
- `DmInput.DmInputType`
- `DmInput.EdidMetadata`: Attempt to set StringValue of NullSig
- `DmInput.EdidName`: Attempt to set StringValue of NullSig
- `DmInput.Name`: Attempt to set StringValue of NullSig
- `DmInput.EnableEthernetOverHdbt`: Attempt to set BoolValue of NullSig
- `DmInput.DisableEthernetOverHdbt`: Attempt to set BoolValue of NullSig
- `RelayPorts[1].ThrowExceptionOnSendErrors`
- `RelayPorts[1].SendParametersToDevice`: IP-ID-11.Port-01 does not currently support sending of parameters
- `RelayPorts[2].ThrowExceptionOnSendErrors`
- `RelayPorts[2].SendParametersToDevice`: IP-ID-11.Port-02 does not currently support sending of parameters
- `UsbPort.Control`: Attempt to set StringValue of NullSig
- `UsbPort.Message`: Attempt to set StringValue of NullSig
- `Scaler.BezelCompensation`: Attempt to set UShortValue of NullSig
- `Scaler.HdrCapabilityMode`: Attempt to set UShortValue of NullSig
- `IROutputPorts[1].ThrowExceptionOnSendErrors`
- `IROutputPorts[1].SetIRSerialSpec(enum, enum, enum, enum, encoding)`
- `IROutputPorts[1].Release`
- `IROutputPorts[1].SendParametersToDevice`: IP-ID-11.Slot-02.Port-01 does not currently support sending of parameters
- `IROutputPorts[2].ThrowExceptionOnSendErrors`
- `IROutputPorts[2].SetIRSerialSpec(enum, enum, enum, enum, encoding)`
- `IROutputPorts[2].Release`
- `IROutputPorts[2].SendParametersToDevice`: IP-ID-11.Slot-02.Port-02 does not currently support sending of parameters
- `ComPorts[1].EnableFeedback`: Specified method is not supported.
- `ComPorts[1].ThrowExceptionOnSendErrors`
- `ComPorts[1].SendParametersToDevice`: IP-ID-11.Slot-01.COM-01 does not currently support sending of parameters
- `HdmiIn.VideoAttributes.MaximumColorDepth`
- `HdmiIn.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiIn.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-RMC-4KZ-SCALER-C IP-ID-11 - Hdmi Input
- `DmInput.VideoAttributes.MaximumColorDepth`
- `DmInput.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `DmInput.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-RMC-4KZ-SCALER-C IP-ID-11 - DM Input
- `DmInput.VideoControls.Brightness`: Attempt to set UShortValue of NullSig
- `DmInput.VideoControls.Contrast`: Attempt to set UShortValue of NullSig
- `DmInput.VideoControls.Red`: Attempt to set UShortValue of NullSig
- `DmInput.VideoControls.Green`: Attempt to set UShortValue of NullSig
- `DmInput.VideoControls.Blue`: Attempt to set UShortValue of NullSig
- `DmInput.VideoControls.NoiseReduction`

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d110 | digital | `RelayPorts[1].State` |
| d118 | digital | `AudioOutput.AudioOutStateFeedback` |
| d478 | digital | `HdmiOutput.HotplugDetectedFeedback` |
| d481 | digital | `HdmiOutput.DisabledByHdcpFeedback` |
| d482 | digital | `HdmiOutput.EnabledFeedback` |
| d483 | digital | `HdmiOutput.DisabledFeedback` |
| d484 | digital | `HdmiOutput.BlankEnabledFeedback` |
| d485 | digital | `HdmiOutput.BlankDisabledFeedback` |
| d507 | digital | `HdmiOutput.BlankedByHdcp2xFeedback` |
| d552 | digital | `HdmiOutput.AudioMuteFeedback` |
| d592 | digital | `HdmiOutput.StreamCec.ErrorFeedback` |
| a3 | analog | `Device.AudioVideoSourceFeedback` |
| a43 | analog | `Device.SelectedSourceFeedback` |
| a491 | analog | `HdmiOutput.HorizontalResolutionFeedback` |
| a492 | analog | `HdmiOutput.VerticalResolutionFeedback` |
| a493 | analog | `HdmiOutput.FramesPerSecondFeedback` |
| a589 | analog | `AudioOutput.VolumeFeedback` |
| s43 | serial | `DmInput.EdidNameFeedback` |
| s53 | serial | `HdmiIn.EdidNameFeedback` |
| s243 | serial | `HdmiOutput.ConnectedDevice.Manufacturer` |
| s244 | serial | `HdmiOutput.ConnectedDevice.Name` |
| s245 | serial | `HdmiOutput.ConnectedDevice.PreferredTiming` |
| s246 | serial | `HdmiOutput.ConnectedDevice.SerialNumber` |
| s285 | serial | `HdmiOutput.StreamCec.Received` |
| c01.d1 | digital | `ComPorts[1].CTS` |
| c01.d103 | digital | `ComPorts[1].Present` |
| c01.a102 | analog | `ComPorts[1].DataBits` |
| c01.a104 | analog | `ComPorts[1].StopBits` |
| c01.a105 | analog | `ComPorts[1].Protocol` |
| c01.a106 | analog | `ComPorts[1].HwHandShake` |
| c01.a107 | analog | `ComPorts[1].SwHandShake` |
| c01.s1 | serial | `ComPorts[1].RcvdString` |
| c03.d518 | digital | `Scaler.UserFreezeEnabledFeedback` |
| c03.d519 | digital | `Scaler.UserFreezeDisabledFeedback` |
| c03.a494 | analog | `Scaler.UnderscanModeFeedback` |
| c03.a495 | analog | `Scaler.DisplayModeFeedback` |
| c03.a496 | analog | `Scaler.WallModeFeedback`, `Scaler.WallModeRawFeedback` |
| c03.a500 | analog | `Scaler.ResolutionFeedback` |
| c03.a502 | analog | `Scaler.ScalingModeFeedback` |
| c03.a520 | analog | `Scaler.StandbyTimeoutFeedback` |
| c03.a522 | analog | `Scaler.HorizontalBezelCompensationFeedback` |
| c03.a523 | analog | `Scaler.VerticalBezelCompensationFeedback` |
| c03.a576 | analog | `Scaler.ColorDepthModeFeedback` |
| c03.a577 | analog | `Scaler.ColorSpaceModeFeedback` |
| c03.a578 | analog | `Scaler.MaximumColorDepthFeedback` |
| c04.d404 | digital | `DmInput.SyncDetectedFeedback` |
| c04.d405 | digital | `DmInput.VideoAttributes.InterlacedFeedback` |
| c04.d406 | digital | `DmInput.VideoAttributes.HdcpActiveFeedback` |
| c04.d591 | digital | `DmInput.StreamCec.ErrorFeedback` |
| c04.a402 | analog | `DmInput.VideoAttributes.HorizontalResolutionFeedback` |
| c04.a403 | analog | `DmInput.VideoAttributes.VerticalResolutionFeedback` |
| c04.a404 | analog | `DmInput.VideoAttributes.FramesPerSecondFeedback` |
| c04.a405 | analog | `DmInput.VideoAttributes.AspectRatioFeedback` |
| c04.a410 | analog | `DmInput.VideoAttributes.DeepColorFeedback` |
| c04.a411 | analog | `DmInput.VideoAttributes.HdcpStateFeedback` |
| c04.a429 | analog | `DmInput.VideoControls.OverscanModeFeedback` |
| c04.a430 | analog | `DmInput.VideoAttributes.Stream3DStatusFeedback` |
| c04.a468 | analog | `DmInput.HdcpCapabilityFeedback` |
| c04.a471 | analog | `DmInput.VideoAttributes.ColorSpaceModeFeedback` |
| c04.a531 | analog | `DmInput.AudioChannelsFeedback` |
| c04.s282 | serial | `DmInput.StreamCec.Received` |
| c06.d404 | digital | `HdmiIn.SyncDetectedFeedback` |
| c06.d405 | digital | `HdmiIn.VideoAttributes.InterlacedFeedback` |
| c06.d406 | digital | `HdmiIn.VideoAttributes.HdcpActiveFeedback` |
| c06.d591 | digital | `HdmiIn.StreamCec.ErrorFeedback` |
| c06.a312 | analog | `HdmiIn.SourcePriorityFeedback` |
| c06.a402 | analog | `HdmiIn.VideoAttributes.HorizontalResolutionFeedback` |
| c06.a403 | analog | `HdmiIn.VideoAttributes.VerticalResolutionFeedback` |
| c06.a404 | analog | `HdmiIn.VideoAttributes.FramesPerSecondFeedback` |
| c06.a405 | analog | `HdmiIn.VideoAttributes.AspectRatioFeedback` |
| c06.a410 | analog | `HdmiIn.VideoAttributes.DeepColorFeedback` |
| c06.a468 | analog | `HdmiIn.HdcpCapabilityFeedback` |
| c06.a471 | analog | `HdmiIn.VideoAttributes.ColorSpaceModeFeedback` |
| c06.s282 | serial | `HdmiIn.StreamCec.Received` |

Sent with no property change in the program:

- device digital: 97-109, 111-117, 119-120, 200-220, 405-406; analog: 1-2, 4-42, 44-120, 200-220, 402-405; serial: 1-42, 44-52, 54-120
- c06 digital: 401-403, 407-416, 497-508; analog: 1-311, 313-401, 406-409, 411-467, 469-470, 472-508; serial: 1-281, 283-508
- c04 digital: 401-403, 407-416, 497-508; analog: 1-401, 406-409, 412-428, 431-467, 469-470, 472-508; serial: 1-281, 283-508
- c03 digital: 513-517, 520-528; analog: 1-493, 497-499, 501, 503-519, 521, 524-575, 579-618; serial: 1-618
- c01 digital: 2-16, 97-102, 104-112; analog: 1-101, 103, 108-120; serial: 2-120

## Unknown frames not caused by a command

(none)
