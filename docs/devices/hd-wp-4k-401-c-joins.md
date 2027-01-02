# HdWp4k401C join map (CIP probe sweep)

Generated 2027-01-01T21:22:32.3441369-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `HdWp4k401C` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 497 commands, 441 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c09 | `ComPorts[1]` |
| c01 | `HdWpWindowLayout` |
| c03 | `Outputs` |
| c06 | `TextProperties` |
| c07 | `ImageProperties` |
| c03.c01 | `Outputs.HdmiOut` |
| c03.c02 | `Outputs.HDBTOut` |
| c02.c01 | `Inputs.HdmiIn[1]` |
| c02.c02 | `Inputs.HdmiIn[2]` |
| c02.c03 | `Inputs.HdmiIn[3]` |
| c02.c04 | `Inputs.HdmiIn[4]` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `ComPorts[1].RTS` | c09.d1 | digital | true → true; false → false |
| `ComPorts[1].BREAK` | c09.d13 | digital | true → true; false → false |
| `ComPorts[1].SendShortBreak` | c09.d3 | digital | call → true |
| `HdWpWindowLayout.Layout` | c01.a1 | analog | Automatic → 0; Fullscreen → 1; PictureInPicture → 2; SideBySide → 3; ThreeUp → 4; Quadview → 5; ThreeSmallOneLarge → 6 |
| `HdWpWindowLayout.AudioSource` | c01.a18 | analog | Auto → 0; Input1 → 1; Input2 → 2; Input3 → 3; Input4 → 4 |
| `HdWpWindowLayout.PipLocation` | c01.a21 | analog | UpperLeft → 0; CenterLeft → 1; LowerLeft → 2; UpperRight → 3; CenterRight → 4; LowerRight → 5; Custom → 65535 |
| `HdWpWindowLayout.PipLocationCustomX` | c01.a22 | analog | 1011 → 1011; 7 → 7 |
| `HdWpWindowLayout.PipLocationCustomY` | c01.a23 | analog | 1012 → 1012; 7 → 7 |
| `HdWpWindowLayout.PipWindowSize` | c01.a26 | analog | Small → 0; Medium → 1; Large → 2; Custom → 65535 |
| `HdWpWindowLayout.PipWindowCustomWidth` | c01.a27 | analog | 1014 → 1014; 7 → 7 |
| `HdWpWindowLayout.PipWindowCustomHeight` | c01.a28 | analog | 1015 → 1015; 7 → 7 |
| `HdWpWindowLayout.TitleLocation` | c01.a101 | analog | UpperLeft → 0; CenterLeft → 1; LowerLeft → 2; UpperRight → 3; CenterRight → 4; LowerRight → 5; Custom → 65535 |
| `HdWpWindowLayout.TitleFontSize` | c01.a102 | analog | Small → 0; Medium → 1; Large → 2; Custom → 65535 |
| `HdWpWindowLayout.TitleFontColor` | c01.a103 | analog | Custom → 0; White → 1; Yellow → 2; Cyan → 3; Green → 4; Magenta → 5; Red → 6; Blue → 7; Black → 8 |
| `HdWpWindowLayout.TitleBackgroundColor` | c01.a104 | analog | Custom → 0; White → 1; Yellow → 2; Cyan → 3; Green → 4; Magenta → 5; Red → 6; Blue → 7; Black → 8 |
| `HdWpWindowLayout.TitleFontColorTransparency` | c01.a105 | analog | 1020 → 1020; 7 → 7 |
| `HdWpWindowLayout.TitleBackgroundTransparency` | c01.a106 | analog | 1021 → 1021; 7 → 7 |
| `HdWpWindowLayout.TitleFontColorCustom` | c01.s1 | serial | s22-test → s22-test; s22-other → s22-other |
| `HdWpWindowLayout.TitleBackgroundCustomColor` | c01.s2 | serial | s23-test → s23-test; s23-other → s23-other |
| `HdWpWindowLayout.EnableTitles` | c01.d101 | digital | call → true, false |
| `HdWpWindowLayout.DisableTitles` | c01.d102 | digital | call → true, false |
| `HdWpWindowLayout.SetVideoSource(index, enum)` | c01.a11 | analog | 1, Input4 → 4 |
| `HdWpWindowLayout.SetVideoSource(index, enum)` | c01.a12 | analog | 2, Input4 → 4 |
| `HdWpWindowLayout.SetVideoSource(index, enum)` | c01.a13 | analog | 3, Input4 → 4 |
| `HdWpWindowLayout.SetVideoSource(index, enum)` | c01.a14 | analog | 4, Input4 → 4; 4, None → 0; 4, Input1 → 1; 4, Input2 → 2; 4, Input3 → 3 |
| `HdWpWindowLayout.SetAspectRatio(index, enum)` | c01.a31 | analog | 1, SixteenByTen → 4 |
| `HdWpWindowLayout.SetAspectRatio(index, enum)` | c01.a32 | analog | 2, SixteenByTen → 4 |
| `HdWpWindowLayout.SetAspectRatio(index, enum)` | c01.a33 | analog | 3, SixteenByTen → 4 |
| `HdWpWindowLayout.SetAspectRatio(index, enum)` | c01.a34 | analog | 4, SixteenByTen → 4; 4, Auto → 0; 4, Full → 1; 4, FourByThree → 2; 4, SixteenByNine → 3 |
| `Outputs.Resolution` | c03.a1 | analog | Auto → 0; EDIDPreferredHdmi → 0; EDIDPreferredDmLite → 1; Resolution640x480At60Hz → 1; Resolution480i → 2; Resolution480p → 3; Resolution5120x2880pAt25Hz → 120; Resolution5120x2880pAt30Hz → 121; None → 10000 |
| `Outputs.AnalogAudioOutputVolume` | c03.a15 | analog | 1027 → 1027; 7 → 7 |
| `Outputs.AnalogAudioOutputDelay` | c03.a16 | analog | 1028 → 1028; 7 → 7 |
| `Outputs.Underscan` | c03.a2 | analog | 1029 → 1029; 7 → 7 |
| `Outputs.AnalogAudioMute` | c03.d1 | digital | call → true, false |
| `Outputs.AnalogAudioUnmute` | c03.d2 | digital | call → true, false |
| `TextProperties.FontSize` | c06.a8 | analog | 1032 → 1032; 7 → 7 |
| `TextProperties.Text` | c06.s1 | serial | s34-test → s34-test; s34-other → s34-other |
| `TextProperties.FontColorStandard` | c06.a10 | analog | Custom → 0; White → 1; Yellow → 2; Cyan → 3; Green → 4; Magenta → 5; Red → 6; Blue → 7; Black → 8 |
| `TextProperties.BackgroundColorStandard` | c06.a11 | analog | Custom → 0; White → 1; Yellow → 2; Cyan → 3; Green → 4; Magenta → 5; Red → 6; Blue → 7; Black → 8 |
| `TextProperties.FontColorTransparency` | c06.a12 | analog | 1039 → 1039; 7 → 7 |
| `TextProperties.BackgroundTransparency` | c06.a13 | analog | 1040 → 1040; 7 → 7 |
| `TextProperties.FontColorCustom` | c06.s2 | serial | s41-test → s41-test; s41-other → s41-other |
| `TextProperties.BackgroundColorCustom` | c06.s3 | serial | s42-test → s42-test; s42-other → s42-other |
| `TextProperties.Location` | c06.a1 | analog | Custom → 0; UpperLeft → 1; CenterLeft → 2; LowerLeft → 3; UpperRight → 4; CenterRight → 5; LowerRight → 6; UpperCenter → 7; Center → 8; LowerCenter → 9 |
| `TextProperties.XPosition` | c06.a2 | analog | 1044 → 1044; 7 → 7 |
| `TextProperties.YPosition` | c06.a3 | analog | 1045 → 1045; 7 → 7 |
| `TextProperties.Transparency` | c06.a5 | analog | 1046 → 1046; 7 → 7 |
| `TextProperties.Enable` | c06.d1 | digital | call → true, false |
| `TextProperties.Disable` | c06.d2 | digital | call → true, false |
| `ImageProperties.Path` | c07.s1 | serial | s47-test → s47-test; s47-other → s47-other |
| `ImageProperties.Location` | c07.a1 | analog | Custom → 0; UpperLeft → 1; CenterLeft → 2; LowerLeft → 3; UpperRight → 4; CenterRight → 5; LowerRight → 6; UpperCenter → 7; Center → 8; LowerCenter → 9 |
| `ImageProperties.XPosition` | c07.a2 | analog | 1049 → 1049; 7 → 7 |
| `ImageProperties.YPosition` | c07.a3 | analog | 1050 → 1050; 7 → 7 |
| `ImageProperties.Transparency` | c07.a4 | analog | 1051 → 1051; 7 → 7 |
| `ImageProperties.EnableImageBlendColor` | c07.d3 | digital | call → true, false |
| `ImageProperties.DisableImageBlendColor` | c07.d4 | digital | call → true, false |
| `ImageProperties.Enable` | c07.d1 | digital | call → true, false |
| `ImageProperties.Disable` | c07.d2 | digital | call → true, false |
| `Outputs.HdmiOut.VideoTimeout` | c03.c01.a5 | analog | 1053 → 1053; 7 → 7 |
| `Outputs.HdmiOut.Name` | c03.c01.s1 | serial | s58-test → s58-test; s58-other → s58-other |
| `Outputs.HdmiOut.VideoOutputTimeoutEnable` | c03.c01.d9 | digital | call → true, false |
| `Outputs.HdmiOut.VideoOutputTimeoutDisable` | c03.c01.d10 | digital | call → true, false |
| `Outputs.HdmiOut.OutputEnable` | c03.c01.d3 | digital | call → true, false |
| `Outputs.HdmiOut.OutputDisable` | c03.c01.d4 | digital | call → true, false |
| `Outputs.HDBTOut.VideoTimeout` | c03.c02.a5 | analog | 1066 → 1066; 7 → 7 |
| `Outputs.HDBTOut.Name` | c03.c02.s1 | serial | s67-test → s67-test; s67-other → s67-other |
| `Outputs.HDBTOut.OutputEnable` | c03.c02.d3 | digital | call → true, false |
| `Outputs.HDBTOut.OutputDisable` | c03.c02.d4 | digital | call → true, false |
| `Outputs.HDBTOut.VideoOutputTimeoutEnable` | c03.c02.d9 | digital | call → true, false |
| `Outputs.HDBTOut.VideoOutputTimeoutDisable` | c03.c02.d10 | digital | call → true, false |
| `Inputs.HdmiIn[1].HdcpSupportedLevel` | c02.c01.a8 | analog | Unknown → 0; Hdcp1xSupport → 1; Hdcp2xSupport → 2 |
| `Inputs.HdmiIn[1].Name` | c02.c01.s1 | serial | s70-test → s70-test; s70-other → s70-other |
| `Inputs.HdmiIn[2].HdcpSupportedLevel` | c02.c02.a8 | analog | Unknown → 0; Hdcp1xSupport → 1; Hdcp2xSupport → 2 |
| `Inputs.HdmiIn[2].Name` | c02.c02.s1 | serial | s77-test → s77-test; s77-other → s77-other |
| `Inputs.HdmiIn[3].HdcpSupportedLevel` | c02.c03.a8 | analog | Unknown → 0; Hdcp1xSupport → 1; Hdcp2xSupport → 2 |
| `Inputs.HdmiIn[3].Name` | c02.c03.s1 | serial | s84-test → s84-test; s84-other → s84-other |
| `Inputs.HdmiIn[4].HdcpSupportedLevel` | c02.c04.a8 | analog | Unknown → 0; Hdcp1xSupport → 1; Hdcp2xSupport → 2 |
| `Inputs.HdmiIn[4].Name` | c02.c04.s1 | serial | s91-test → s91-test; s91-other → s91-other |
| `Outputs.HdmiOut.VideoAttributes.ColorSpaceMode` | c03.c01.a14 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `Outputs.HdmiOut.StreamCec.Send` | c03.c01.s6 | serial | s99-test → s99-test; s99-other → s99-other |
| `Outputs.HDBTOut.StreamCec.Send` | c03.c02.s6 | serial | s103-test → s103-test; s103-other → s103-other |
| `Inputs.HdmiIn[1].StreamCec.Send` | c02.c01.s101 | serial | s107-test → s107-test; s107-other → s107-other |
| `Inputs.HdmiIn[2].StreamCec.Send` | c02.c02.s101 | serial | s111-test → s111-test; s111-other → s111-other |
| `Inputs.HdmiIn[3].StreamCec.Send` | c02.c03.s101 | serial | s115-test → s115-test; s115-other → s115-other |
| `Inputs.HdmiIn[4].StreamCec.Send` | c02.c04.s101 | serial | s119-test → s119-test; s119-other → s119-other |

### Frames the probe did not decode

| Property | Set | Frame | Hex |
|---|---|---|---|
| `ComPorts[1].TransmitString` | s1-test | 0x05 | `09120073312D74657374` |
| `ComPorts[1].TransmitString` | s1-other | 0x05 | `0A120073312D6F74686572` |
| `ComPorts[1].Send(serial)` | m6-test | 0x05 | `0912006D362D74657374` |
| `ComPorts[1].Send(serial)` | m6-other | 0x05 | `0A12006D362D6F74686572` |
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

- `ComPorts[1].EnableFeedback`: Specified method is not supported.
- `ComPorts[1].ThrowExceptionOnSendErrors`
- `ComPorts[1].SendParametersToDevice`: IP-ID-11.Slot-09.COM-01 does not currently support sending of parameters
- `TextProperties.FontFace`: Attempt to set UShortValue of NullSig
- `TextProperties.FontDecoration`: Attempt to set UShortValue of NullSig
- `TextProperties.ScrollRate`: Attempt to set UShortValue of NullSig
- `TextProperties.FontColor`: Attempt to set StringValue of NullSig
- `TextProperties.BackgroundColor`: Attempt to set StringValue of NullSig
- `TextProperties.ScrollEnable`
- `TextProperties.ScrollDisable`
- `TextProperties.DropShadowEnable`
- `TextProperties.DropShadowDisable`
- `Outputs.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C+HdWp4k401COutputs
- `Outputs.HdmiOut.HdcpTransmitterMode`
- `Outputs.HdmiOut.VideoWallMode`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.HorizontalBezelCompensation`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.VerticalBezelCompensation`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.HdcpMode`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.Underscan`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.Resolution`: Attempt to read UShortValue of NullSig
- `Outputs.HdmiOut.RtspFileName`: Attempt to set StringValue of NullSig
- `Outputs.HdmiOut.RtspSessionName`: Attempt to set StringValue of NullSig
- `Outputs.HdmiOut.MulticastTTL`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.EncryptionMode`: Attempt to set UShortValue of NullSig
- `Outputs.HdmiOut.VideoOutputFreezeEnable`
- `Outputs.HdmiOut.VideoOutputFreezeDisable`
- `Outputs.HdmiOut.DisplayBlankEnabled`: Attempt to set BoolValue of NullSig
- `Outputs.HdmiOut.DisplayBlankDisabled`: Attempt to set BoolValue of NullSig
- `Outputs.HdmiOut.BlankEnabled`
- `Outputs.HdmiOut.BlankDisabled`
- `Outputs.HdmiOut.ForceHdcpEnable`
- `Outputs.HdmiOut.ForceHdcpDisable`
- `Outputs.HdmiOut.HdcpSupportOn`
- `Outputs.HdmiOut.HdcpSupportOff`
- `Outputs.HDBTOut.ForceHdcpEnable`
- `Outputs.HDBTOut.ForceHdcpDisable`
- `Inputs.HdmiIn[1].HdcpCapability`: Attempt to read UShortValue of NullSig
- `Inputs.HdmiIn[1].RtspFileName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[1].RtspSessionName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[1].MulticastTTL`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[1].EncryptionMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[1].HdcpSupportOn`
- `Inputs.HdmiIn[1].HdcpSupportOff`
- `Inputs.HdmiIn[2].HdcpCapability`: Attempt to read UShortValue of NullSig
- `Inputs.HdmiIn[2].RtspFileName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[2].RtspSessionName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[2].MulticastTTL`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[2].EncryptionMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[2].HdcpSupportOn`
- `Inputs.HdmiIn[2].HdcpSupportOff`
- `Inputs.HdmiIn[3].HdcpCapability`: Attempt to read UShortValue of NullSig
- `Inputs.HdmiIn[3].RtspFileName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[3].RtspSessionName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[3].MulticastTTL`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[3].EncryptionMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[3].HdcpSupportOn`
- `Inputs.HdmiIn[3].HdcpSupportOff`
- `Inputs.HdmiIn[4].HdcpCapability`: Attempt to read UShortValue of NullSig
- `Inputs.HdmiIn[4].RtspFileName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[4].RtspSessionName`: Attempt to set StringValue of NullSig
- `Inputs.HdmiIn[4].MulticastTTL`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[4].EncryptionMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[4].HdcpSupportOn`
- `Inputs.HdmiIn[4].HdcpSupportOff`
- `Outputs.HdmiOut.VideoAttributes.MaximumColorDepth`
- `Outputs.HdmiOut.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `Outputs.HDBTOut.VideoAttributes.MaximumColorDepth`
- `Outputs.HDBTOut.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `Outputs.HDBTOut.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for HD-WP-4K-401-C IP-ID-11 - DM Output
- `Inputs.HdmiIn[1].VideoAttributes.MaximumColorDepth`
- `Inputs.HdmiIn[1].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[1].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C+HdWp4k401CInputs
- `Inputs.HdmiIn[2].VideoAttributes.MaximumColorDepth`
- `Inputs.HdmiIn[2].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[2].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C+HdWp4k401CInputs
- `Inputs.HdmiIn[3].VideoAttributes.MaximumColorDepth`
- `Inputs.HdmiIn[3].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[3].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C+HdWp4k401CInputs
- `Inputs.HdmiIn[4].VideoAttributes.MaximumColorDepth`
- `Inputs.HdmiIn[4].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `Inputs.HdmiIn[4].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for Crestron.SimplSharpPro.DM.VideoWindowing.HdWp4k401C+HdWp4k401CInputs

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| c01.d101 | digital | `HdWpWindowLayout.TitlesEnabledFeedback` |
| c01.d102 | digital | `HdWpWindowLayout.TitlesDisabledFeedback` |
| c01.a1 | analog | `HdWpWindowLayout.LayoutFeedback` |
| c01.a11 | analog | `HdWpWindowLayout.VideoSourceFeedback[1]` |
| c01.a12 | analog | `HdWpWindowLayout.VideoSourceFeedback[2]` |
| c01.a13 | analog | `HdWpWindowLayout.VideoSourceFeedback[3]` |
| c01.a14 | analog | `HdWpWindowLayout.VideoSourceFeedback[4]` |
| c01.a18 | analog | `HdWpWindowLayout.AudioSourceFeedback` |
| c01.a21 | analog | `HdWpWindowLayout.PipLocationFeedback` |
| c01.a22 | analog | `HdWpWindowLayout.PipLocationCustomXFeedback` |
| c01.a23 | analog | `HdWpWindowLayout.PipLocationCustomYFeedback` |
| c01.a26 | analog | `HdWpWindowLayout.PipWindowSizeFeedback` |
| c01.a27 | analog | `HdWpWindowLayout.PipWindowCustomWidthFeedback` |
| c01.a28 | analog | `HdWpWindowLayout.PipWindowCustomHeightFeedback` |
| c01.a101 | analog | `HdWpWindowLayout.TitleLocationFeedback` |
| c01.a102 | analog | `HdWpWindowLayout.TitleFontSizeFeedback` |
| c01.a103 | analog | `HdWpWindowLayout.TitleFontColorFeedback` |
| c01.a104 | analog | `HdWpWindowLayout.TitleBackgroundColorFeedback` |
| c01.a105 | analog | `HdWpWindowLayout.TitleFontColorTransparencyFeedback` |
| c01.a106 | analog | `HdWpWindowLayout.TitleBackgroundTransparencyFeedback` |
| c01.s1 | serial | `HdWpWindowLayout.TitleFontColorCustomFeedback` |
| c01.s2 | serial | `HdWpWindowLayout.TitleBackgroundCustomColorFeedback` |
| c02.c01.d1 | digital | `Inputs.HdmiIn[1].SyncDetectedFeedback` |
| c02.c01.d2 | digital | `Inputs.HdmiIn[1].VideoAttributes.InterlacedFeedback` |
| c02.c01.d3 | digital | `Inputs.HdmiIn[1].VideoAttributes.HdcpActiveFeedback` |
| c02.c01.d6 | digital | `Inputs.HdmiIn[1].StreamCec.ErrorFeedback` |
| c02.c01.a1 | analog | `Inputs.HdmiIn[1].VideoAttributes.HorizontalResolutionFeedback` |
| c02.c01.a2 | analog | `Inputs.HdmiIn[1].VideoAttributes.VerticalResolutionFeedback` |
| c02.c01.a3 | analog | `Inputs.HdmiIn[1].VideoAttributes.FramesPerSecondFeedback` |
| c02.c01.a4 | analog | `Inputs.HdmiIn[1].VideoAttributes.AspectRatioFeedback` |
| c02.c01.a5 | analog | `Inputs.HdmiIn[1].AudioFormatFeedback` |
| c02.c01.a6 | analog | `Inputs.HdmiIn[1].AudioChannelsFeedback` |
| c02.c01.a7 | analog | `Inputs.HdmiIn[1].VideoAttributes.HdcpStateFeedback` |
| c02.c01.a8 | analog | `Inputs.HdmiIn[1].HdcpSupportedLevelFeedback` |
| c02.c01.a10 | analog | `Inputs.HdmiIn[1].VideoAttributes.DeepColorFeedback` |
| c02.c01.a11 | analog | `Inputs.HdmiIn[1].VideoAttributes.ColorSpaceFeedback` |
| c02.c01.s1 | serial | `Inputs.HdmiIn[1].NameFeedback` |
| c02.c01.s102 | serial | `Inputs.HdmiIn[1].StreamCec.Received` |
| c02.c02.d1 | digital | `Inputs.HdmiIn[2].SyncDetectedFeedback` |
| c02.c02.d2 | digital | `Inputs.HdmiIn[2].VideoAttributes.InterlacedFeedback` |
| c02.c02.d3 | digital | `Inputs.HdmiIn[2].VideoAttributes.HdcpActiveFeedback` |
| c02.c02.d6 | digital | `Inputs.HdmiIn[2].StreamCec.ErrorFeedback` |
| c02.c02.a1 | analog | `Inputs.HdmiIn[2].VideoAttributes.HorizontalResolutionFeedback` |
| c02.c02.a2 | analog | `Inputs.HdmiIn[2].VideoAttributes.VerticalResolutionFeedback` |
| c02.c02.a3 | analog | `Inputs.HdmiIn[2].VideoAttributes.FramesPerSecondFeedback` |
| c02.c02.a4 | analog | `Inputs.HdmiIn[2].VideoAttributes.AspectRatioFeedback` |
| c02.c02.a5 | analog | `Inputs.HdmiIn[2].AudioFormatFeedback` |
| c02.c02.a6 | analog | `Inputs.HdmiIn[2].AudioChannelsFeedback` |
| c02.c02.a7 | analog | `Inputs.HdmiIn[2].VideoAttributes.HdcpStateFeedback` |
| c02.c02.a8 | analog | `Inputs.HdmiIn[2].HdcpSupportedLevelFeedback` |
| c02.c02.a10 | analog | `Inputs.HdmiIn[2].VideoAttributes.DeepColorFeedback` |
| c02.c02.a11 | analog | `Inputs.HdmiIn[2].VideoAttributes.ColorSpaceFeedback` |
| c02.c02.s1 | serial | `Inputs.HdmiIn[2].NameFeedback` |
| c02.c02.s102 | serial | `Inputs.HdmiIn[2].StreamCec.Received` |
| c02.c03.d1 | digital | `Inputs.HdmiIn[3].SyncDetectedFeedback` |
| c02.c03.d2 | digital | `Inputs.HdmiIn[3].VideoAttributes.InterlacedFeedback` |
| c02.c03.d3 | digital | `Inputs.HdmiIn[3].VideoAttributes.HdcpActiveFeedback` |
| c02.c03.d6 | digital | `Inputs.HdmiIn[3].StreamCec.ErrorFeedback` |
| c02.c03.a1 | analog | `Inputs.HdmiIn[3].VideoAttributes.HorizontalResolutionFeedback` |
| c02.c03.a2 | analog | `Inputs.HdmiIn[3].VideoAttributes.VerticalResolutionFeedback` |
| c02.c03.a3 | analog | `Inputs.HdmiIn[3].VideoAttributes.FramesPerSecondFeedback` |
| c02.c03.a4 | analog | `Inputs.HdmiIn[3].VideoAttributes.AspectRatioFeedback` |
| c02.c03.a5 | analog | `Inputs.HdmiIn[3].AudioFormatFeedback` |
| c02.c03.a6 | analog | `Inputs.HdmiIn[3].AudioChannelsFeedback` |
| c02.c03.a7 | analog | `Inputs.HdmiIn[3].VideoAttributes.HdcpStateFeedback` |
| c02.c03.a8 | analog | `Inputs.HdmiIn[3].HdcpSupportedLevelFeedback` |
| c02.c03.a10 | analog | `Inputs.HdmiIn[3].VideoAttributes.DeepColorFeedback` |
| c02.c03.a11 | analog | `Inputs.HdmiIn[3].VideoAttributes.ColorSpaceFeedback` |
| c02.c03.s1 | serial | `Inputs.HdmiIn[3].NameFeedback` |
| c02.c03.s102 | serial | `Inputs.HdmiIn[3].StreamCec.Received` |
| c02.c04.d1 | digital | `Inputs.HdmiIn[4].SyncDetectedFeedback` |
| c02.c04.d2 | digital | `Inputs.HdmiIn[4].VideoAttributes.InterlacedFeedback` |
| c02.c04.d3 | digital | `Inputs.HdmiIn[4].VideoAttributes.HdcpActiveFeedback` |
| c02.c04.d6 | digital | `Inputs.HdmiIn[4].StreamCec.ErrorFeedback` |
| c02.c04.a1 | analog | `Inputs.HdmiIn[4].VideoAttributes.HorizontalResolutionFeedback` |
| c02.c04.a2 | analog | `Inputs.HdmiIn[4].VideoAttributes.VerticalResolutionFeedback` |
| c02.c04.a3 | analog | `Inputs.HdmiIn[4].VideoAttributes.FramesPerSecondFeedback` |
| c02.c04.a4 | analog | `Inputs.HdmiIn[4].VideoAttributes.AspectRatioFeedback` |
| c02.c04.a5 | analog | `Inputs.HdmiIn[4].AudioFormatFeedback` |
| c02.c04.a6 | analog | `Inputs.HdmiIn[4].AudioChannelsFeedback` |
| c02.c04.a7 | analog | `Inputs.HdmiIn[4].VideoAttributes.HdcpStateFeedback` |
| c02.c04.a8 | analog | `Inputs.HdmiIn[4].HdcpSupportedLevelFeedback` |
| c02.c04.a10 | analog | `Inputs.HdmiIn[4].VideoAttributes.DeepColorFeedback` |
| c02.c04.a11 | analog | `Inputs.HdmiIn[4].VideoAttributes.ColorSpaceFeedback` |
| c02.c04.s1 | serial | `Inputs.HdmiIn[4].NameFeedback` |
| c02.c04.s102 | serial | `Inputs.HdmiIn[4].StreamCec.Received` |
| c03.d1 | digital | `Outputs.AnalogAudioMuteFeedback` |
| c03.d2 | digital | `Outputs.AnalogAudioUnmuteFeedback` |
| c03.a1 | analog | `Outputs.ResolutionFeedback` |
| c03.a2 | analog | `Outputs.UnderscanFeedback` |
| c03.a4 | analog | `Outputs.VideoAttributes.HorizontalResolutionFeedback` |
| c03.a5 | analog | `Outputs.VideoAttributes.VerticalResolutionFeedback` |
| c03.a6 | analog | `Outputs.VideoAttributes.FramesPerSecondFeedback` |
| c03.a7 | analog | `Outputs.VideoAttributes.AspectRatioFeedback` |
| c03.a8 | analog | `Outputs.AudioFormatFeedback` |
| c03.a9 | analog | `Outputs.AudioChannelsFeedback` |
| c03.a15 | analog | `Outputs.AnalogAudioOutputVolumeFeedback` |
| c03.a16 | analog | `Outputs.AnalogAudioOutputDelayFeedback` |
| c03.c01.d1 | digital | `Outputs.HdmiOut.HotplugDetectedFeedback` |
| c03.c01.d2 | digital | `Outputs.HdmiOut.DisabledByHdcpFeedback` |
| c03.c01.d3 | digital | `Outputs.HdmiOut.OutputEnabledFeedback` |
| c03.c01.d4 | digital | `Outputs.HdmiOut.OutputDisabledFeedback` |
| c03.c01.d5 | digital | `Outputs.HdmiOut.TransmittingFeedback` |
| c03.c01.d6 | digital | `Outputs.HdmiOut.VideoAttributes.InterlacedFeedback` |
| c03.c01.d9 | digital | `Outputs.HdmiOut.VideoOutputTimeoutEnabledFeedback` |
| c03.c01.d10 | digital | `Outputs.HdmiOut.VideoOutputTimeoutDisabledFeedback` |
| c03.c01.d11 | digital | `Outputs.HdmiOut.StreamCec.ErrorFeedback` |
| c03.c01.a5 | analog | `Outputs.HdmiOut.VideoTimeoutFeedback` |
| c03.c01.a10 | analog | `Outputs.HdmiOut.VideoAttributes.HdcpStateFeedback` |
| c03.c01.a12 | analog | `Outputs.HdmiOut.VideoAttributes.DeepColorFeedback` |
| c03.c01.a13 | analog | `Outputs.HdmiOut.VideoAttributes.ColorSpaceFeedback` |
| c03.c01.a14 | analog | `Outputs.HdmiOut.VideoAttributes.ColorSpaceModeFeedback` |
| c03.c01.s1 | serial | `Outputs.HdmiOut.NameFeedback` |
| c03.c01.s2 | serial | `Outputs.HdmiOut.ConnectedDevice.Manufacturer` |
| c03.c01.s3 | serial | `Outputs.HdmiOut.ConnectedDevice.Name` |
| c03.c01.s4 | serial | `Outputs.HdmiOut.ConnectedDevice.PreferredTiming` |
| c03.c01.s5 | serial | `Outputs.HdmiOut.ConnectedDevice.SerialNumber` |
| c03.c01.s7 | serial | `Outputs.HdmiOut.StreamCec.Received` |
| c03.c02.d1 | digital | `Outputs.HDBTOut.HotplugDetectedFeedback` |
| c03.c02.d2 | digital | `Outputs.HDBTOut.DisabledByHdcpFeedback` |
| c03.c02.d3 | digital | `Outputs.HDBTOut.OutputEnabledFeedback` |
| c03.c02.d4 | digital | `Outputs.HDBTOut.OutputDisabledFeedback` |
| c03.c02.d5 | digital | `Outputs.HDBTOut.TransmittingFeedback` |
| c03.c02.d6 | digital | `Outputs.HDBTOut.VideoAttributes.InterlacedFeedback` |
| c03.c02.d9 | digital | `Outputs.HDBTOut.VideoOutputTimeoutEnabledFeedback` |
| c03.c02.d10 | digital | `Outputs.HDBTOut.VideoOutputTimeoutDisabledFeedback` |
| c03.c02.d11 | digital | `Outputs.HDBTOut.StreamCec.ErrorFeedback` |
| c03.c02.a5 | analog | `Outputs.HDBTOut.VideoTimeoutFeedback` |
| c03.c02.a10 | analog | `Outputs.HDBTOut.VideoAttributes.HdcpStateFeedback` |
| c03.c02.a12 | analog | `Outputs.HDBTOut.VideoAttributes.DeepColorFeedback` |
| c03.c02.a13 | analog | `Outputs.HDBTOut.VideoAttributes.ColorSpaceFeedback` |
| c03.c02.a14 | analog | `Outputs.HDBTOut.VideoAttributes.ColorSpaceModeFeedback` |
| c03.c02.s1 | serial | `Outputs.HDBTOut.NameFeedback` |
| c03.c02.s2 | serial | `Outputs.HDBTOut.ConnectedDevice.Manufacturer` |
| c03.c02.s3 | serial | `Outputs.HDBTOut.ConnectedDevice.Name` |
| c03.c02.s4 | serial | `Outputs.HDBTOut.ConnectedDevice.PreferredTiming` |
| c03.c02.s5 | serial | `Outputs.HDBTOut.ConnectedDevice.SerialNumber` |
| c03.c02.s7 | serial | `Outputs.HDBTOut.StreamCec.Received` |
| c06.d1 | digital | `TextProperties.EnableFeedback` |
| c06.d2 | digital | `TextProperties.DisableFeedback` |
| c06.a1 | analog | `TextProperties.LocationFeedback` |
| c06.a2 | analog | `TextProperties.XPositionFeedback` |
| c06.a3 | analog | `TextProperties.YPositionFeedback` |
| c06.a5 | analog | `TextProperties.TransparencyFeedback` |
| c06.a8 | analog | `TextProperties.FontSizeFeedback` |
| c06.a10 | analog | `TextProperties.FontColorStandardFeedback` |
| c06.a11 | analog | `TextProperties.BackgroundColorStandardFeedback` |
| c06.a12 | analog | `TextProperties.FontColorTransparencyFeedback` |
| c06.a13 | analog | `TextProperties.BackgroundTransparencyFeedback` |
| c06.s1 | serial | `TextProperties.TextFeedback` |
| c06.s2 | serial | `TextProperties.FontColorCustomFeedback` |
| c06.s3 | serial | `TextProperties.BackgroundColorCustomFeedback` |
| c07.d1 | digital | `ImageProperties.EnableFeedback` |
| c07.d2 | digital | `ImageProperties.DisableFeedback` |
| c07.d3 | digital | `ImageProperties.ImageBlendColorEnabledFeedback` |
| c07.d4 | digital | `ImageProperties.ImageBlendColorDisabledFeedback` |
| c07.a1 | analog | `ImageProperties.LocationFeedback` |
| c07.a2 | analog | `ImageProperties.XPositionFeedback` |
| c07.a3 | analog | `ImageProperties.YPositionFeedback` |
| c07.a4 | analog | `ImageProperties.TransparencyFeedback` |
| c07.s1 | serial | `ImageProperties.PathFeedback` |
| c07.s11 | serial | `ImageProperties.ImageBlendColorFeedback[1]` |
| c07.s12 | serial | `ImageProperties.ImageBlendColorFeedback[2]` |
| c07.s13 | serial | `ImageProperties.ImageBlendColorFeedback[3]` |
| c07.s14 | serial | `ImageProperties.ImageBlendColorFeedback[4]` |
| c09.d1 | digital | `ComPorts[1].CTS` |
| c09.d103 | digital | `ComPorts[1].Present` |
| c09.a102 | analog | `ComPorts[1].DataBits` |
| c09.a104 | analog | `ComPorts[1].StopBits` |
| c09.a105 | analog | `ComPorts[1].Protocol` |
| c09.a106 | analog | `ComPorts[1].HwHandShake` |
| c09.a107 | analog | `ComPorts[1].SwHandShake` |
| c09.s1 | serial | `ComPorts[1].RcvdString` |

Sent with no property change in the program:

- device digital: (none); analog: 1-120, 200-220; serial: 1-120
- c09 digital: 2-16, 97-102, 104-112; analog: 1-101, 103, 108-120; serial: 2-120
- c01 digital: 97-100, 103-112; analog: 2-10, 15-17, 19-20, 24-25, 29-100, 107-146; serial: 3-146
- c03 digital: 3-16; analog: 3, 10-14, 17-120; serial: 1-120
- c06 digital: 3-16; analog: 4, 6-7, 9, 14-120; serial: 4-120
- c07 digital: 5-16; analog: 5-120; serial: 2-10, 15-120
- c03.c01 digital: 7-8, 12-16; analog: 1-4, 6-9, 11, 15-120; serial: 6, 8-120
- c03.c02 digital: 7-8, 12-16; analog: 1-4, 6-9, 11, 15-120; serial: 6, 8-120
- c02.c01 digital: 4-5, 7-16; analog: 9, 12-141; serial: 2-101, 103-141
- c02.c02 digital: 4-5, 7-16; analog: 9, 12-141; serial: 2-101, 103-141
- c02.c03 digital: 4-5, 7-16; analog: 9, 12-141; serial: 2-101, 103-141
- c02.c04 digital: 4-5, 7-16; analog: 9, 12-141; serial: 2-101, 103-141

## Unknown frames not caused by a command

(none)
