# DmMd8x8Cpu3 join map (CIP probe sweep)

Generated 2027-01-02T07:14:02.4459388-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmMd8x8Cpu3` at IP ID 11, slot 1 |
| Cards | Dmc4kzHd:1, Dmc4kzC:2, Dmc4kzCoHdSingle:1, Dmc4kzHdoSingle:2 |
| Tested | The first 2 and the last of each set of inputs, outputs or ports |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 554 commands, 1125 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c01.c01 | `InputCard[1].HdmiInput` |
| c02.c01 | `InputCard[2].DmInput` |
| c22.c01 | `OutputCard[2].Card1` |
| c22.c02 | `OutputCard[2].Card2` |
| c21.c01 | `OutputCard[1].Card1.DmOutput` |
| c21.c02 | `OutputCard[1].Card2.DmOutput` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Device.AudioEnter` | d40 | digital | true → true; false → false |
| `Device.EnableAudioBreakaway` | d41 | digital | true → true; false → false |
| `Device.SystemId` | a84 | analog | 1003 → 1003; 7 → 7 |
| `Device.FrontPanelPassword` | a67 | analog | 1004 → 1004; 7 → 7 |
| `Device.EnableUSBBreakaway` | d61 | digital | true → true; false → false |
| `Device.USBEnter` | d60 | digital | true → true; false → false |
| `Device.VideoEnter` | d20 | digital | true → true; false → false |
| `Device.FrontPanelLockOn` | d81 | digital | call → true, false |
| `Device.FrontPanelLockOff` | d82 | digital | call → true, false |
| `Device.SaveSettings` | d71 | digital | call → true, false |
| `Device.ApplySystemId` | d120 | digital | call → true, false |
| `Inputs[1].Name` | s1 | serial | s10-test → s10-test; s10-other → s10-other |
| `Inputs[2].Name` | s2 | serial | s11-test → s11-test; s11-other → s11-other |
| `Inputs[8].Name` | s8 | serial | s12-test → s12-test; s12-other → s12-other |
| `Outputs[1].Name` | s21 | serial | s13-test → s13-test; s13-other → s13-other |
| `Outputs[2].Name` | s22 | serial | s15-test → s15-test; s15-other → s15-other |
| `Outputs[8].Name` | s28 | serial | s17-test → s17-test; s17-other → s17-other |
| `InputCard[1].HdmiInput.HdcpReceiveCapability` | c01.c01.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `InputCard[1].HdmiOutput.HdcpTransmitterMode` | c01.c01.a529 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `InputCard[1].UsbPort.Message` | c01.c01.s30 | serial | s25-test → s25-test; s25-other → s25-other |
| `InputCard[1].Audio.Volume` | c01.c01.a589 | analog | 1026 → 1026; 7 → 7 |
| `InputCard[2].DmInput.HdcpReceiveCapability` | c02.c01.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `InputCard[2].HdmiOutput.HdcpTransmitterMode` | c02.c01.a529 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `InputCard[2].Audio.Volume` | c02.c01.a589 | analog | 1029 → 1029; 7 → 7 |
| `OutputCard[2].Card1.OverscanMode` | c22.c01.a429 | analog | None → 0; ModeOne → 1; ModeTwo → 2; ModeThree → 3 |
| `OutputCard[2].Card2.OverscanMode` | c22.c02.a429 | analog | None → 0; ModeOne → 1; ModeTwo → 2; ModeThree → 3 |
| `InputCard[1].HdmiInput.StreamCec.Send` | c01.c01.s281 | serial | s36-test → s36-test; s36-other → s36-other |
| `InputCard[1].HdmiOutput.StreamCec.Send` | c01.c01.s284 | serial | s41-test → s41-test; s41-other → s41-other |
| `InputCard[2].DmInput.StreamCec.Send` | c02.c01.s281 | serial | s43-test → s43-test; s43-other → s43-other |
| `InputCard[2].HdmiOutput.StreamCec.Send` | c02.c01.s284 | serial | s47-test → s47-test; s47-other → s47-other |
| `OutputCard[1].Card1.DmOutput.HdcpTransmitterMode` | c21.c01.a529 | analog | FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `OutputCard[1].Card1.DmOutput.OutputEnable` | c21.c01.d482 | digital | call → true, false |
| `OutputCard[1].Card1.DmOutput.OutputDisable` | c21.c01.d483 | digital | call → true, false |
| `OutputCard[1].Card1.HdmiOutput.ColorSpaceMode` | c21.c01.a719 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `OutputCard[1].Card1.HdmiOutput.HdcpTransmitterMode` | c21.c01.a729 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `OutputCard[1].Card1.HdmiOutput.OutputEnable` | c21.c01.d682 | digital | call → true, false |
| `OutputCard[1].Card1.HdmiOutput.OutputDisable` | c21.c01.d683 | digital | call → true, false |
| `OutputCard[1].Card2.DmOutput.HdcpTransmitterMode` | c21.c02.a529 | analog | FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `OutputCard[1].Card2.DmOutput.OutputEnable` | c21.c02.d482 | digital | call → true, false |
| `OutputCard[1].Card2.DmOutput.OutputDisable` | c21.c02.d483 | digital | call → true, false |
| `OutputCard[2].Card1.Audio.Volume` | c22.c01.a589 | analog | 1054 → 1054; 7 → 7 |
| `OutputCard[2].Card1.HdmiOutput.HdcpTransmitterMode` | c22.c01.a529 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `OutputCard[2].Card1.HdmiOutput.OutputEnable` | c22.c01.d482 | digital | call → true, false |
| `OutputCard[2].Card1.HdmiOutput.OutputDisable` | c22.c01.d483 | digital | call → true, false |
| `OutputCard[2].Card1.HdmiOutput.BlankEnabled` | c22.c01.d484 | digital | call → true, false |
| `OutputCard[2].Card1.HdmiOutput.BlankDisabled` | c22.c01.d485 | digital | call → true, false |
| `OutputCard[2].Card1.Scaler.UserFreezeEnable` | c22.c01.d518 | digital | true → true; false → false |
| `OutputCard[2].Card1.Scaler.UserFreezeDisable` | c22.c01.d519 | digital | true → true; false → false |
| `OutputCard[2].Card1.Scaler.UnderscanMode` | c22.c01.a494 | analog | None → 0; ModeOne → 1; ModeTwo → 2; ModeThree → 3 |
| `OutputCard[2].Card1.Scaler.DisplayMode` | c22.c01.a495 | analog | Maintain → 0; Stretch → 1; OneToOne → 2; Zoom → 3; None → 10000 |
| `OutputCard[2].Card1.Scaler.WallMode` | c22.c01.a496 | analog | Disabled → 0; Mode11 → 11; Mode12 → 12; Mode13 → 13; Mode14 → 14; Mode21 → 21; Mode74 → 74; Mode75 → 75; Mode76 → 76 |
| `OutputCard[2].Card1.Scaler.WallModeRaw` | c22.c01.a496 | analog | 1062 → 1062; 7 → 7 |
| `OutputCard[2].Card1.Scaler.Resolution` | c22.c01.a500 | analog | EDIDPreferred → 0; EDIDPreferredDmLite → 0; EDIDPreferredDmEssentials → 0; EDIDPreferredHdmi → 1; Res640x480PC → 1; Res720x480iNTSC → 2; Res1920x1080pAt30HzNTSC → 65; Res1920x1080pAt25HzPAL → 66; None → 10000 |
| `OutputCard[2].Card1.Scaler.ScalingMode` | c22.c01.a502 | analog | Disable → 0; Enable → 1; MatchContent → 2 |
| `OutputCard[2].Card1.Scaler.HorizontalBezelCompensation` | c22.c01.a522 | analog | 1065 → 1065; 7 → 7 |
| `OutputCard[2].Card1.Scaler.VerticalBezelCompensation` | c22.c01.a523 | analog | 1066 → 1066; 7 → 7 |
| `OutputCard[2].Card1.Scaler.StandbyTimeout` | c22.c01.a520 | analog | AlwaysOn → 0; FiveSeconds → 1; TenSeconds → 2; FifteenSeconds → 3; ThirtySeconds → 4; SixtySeconds → 5; NinetySeconds → 6; None → 10000 |
| `OutputCard[2].Card1.Scaler.ColorSpaceMode` | c22.c01.a577 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `OutputCard[2].Card1.Scaler.MaximumColorDepth` | c22.c01.a578 | analog | Undetermined → 0; EightBitMode → 8; TenBitMode → 10; TwelveBitMode → 12 |
| `OutputCard[2].Card2.Audio.Volume` | c22.c02.a589 | analog | 1073 → 1073; 7 → 7 |
| `OutputCard[2].Card2.HdmiOutput.HdcpTransmitterMode` | c22.c02.a529 | analog | Auto → 0; FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `OutputCard[2].Card2.HdmiOutput.OutputEnable` | c22.c02.d482 | digital | call → true, false |
| `OutputCard[2].Card2.HdmiOutput.OutputDisable` | c22.c02.d483 | digital | call → true, false |
| `OutputCard[2].Card2.HdmiOutput.BlankEnabled` | c22.c02.d484 | digital | call → true, false |
| `OutputCard[2].Card2.HdmiOutput.BlankDisabled` | c22.c02.d485 | digital | call → true, false |
| `OutputCard[2].Card2.Scaler.UserFreezeEnable` | c22.c02.d518 | digital | true → true; false → false |
| `OutputCard[2].Card2.Scaler.UserFreezeDisable` | c22.c02.d519 | digital | true → true; false → false |
| `OutputCard[2].Card2.Scaler.UnderscanMode` | c22.c02.a494 | analog | None → 0; ModeOne → 1; ModeTwo → 2; ModeThree → 3 |
| `OutputCard[2].Card2.Scaler.DisplayMode` | c22.c02.a495 | analog | Maintain → 0; Stretch → 1; OneToOne → 2; Zoom → 3; None → 10000 |
| `OutputCard[2].Card2.Scaler.WallMode` | c22.c02.a496 | analog | Disabled → 0; Mode11 → 11; Mode12 → 12; Mode13 → 13; Mode14 → 14; Mode21 → 21; Mode74 → 74; Mode75 → 75; Mode76 → 76 |
| `OutputCard[2].Card2.Scaler.WallModeRaw` | c22.c02.a496 | analog | 1081 → 1081; 7 → 7 |
| `OutputCard[2].Card2.Scaler.Resolution` | c22.c02.a500 | analog | EDIDPreferred → 0; EDIDPreferredDmLite → 0; EDIDPreferredDmEssentials → 0; EDIDPreferredHdmi → 1; Res640x480PC → 1; Res720x480iNTSC → 2; Res1920x1080pAt30HzNTSC → 65; Res1920x1080pAt25HzPAL → 66; None → 10000 |
| `OutputCard[2].Card2.Scaler.ScalingMode` | c22.c02.a502 | analog | Disable → 0; Enable → 1; MatchContent → 2 |
| `OutputCard[2].Card2.Scaler.HorizontalBezelCompensation` | c22.c02.a522 | analog | 1084 → 1084; 7 → 7 |
| `OutputCard[2].Card2.Scaler.VerticalBezelCompensation` | c22.c02.a523 | analog | 1085 → 1085; 7 → 7 |
| `OutputCard[2].Card2.Scaler.StandbyTimeout` | c22.c02.a520 | analog | AlwaysOn → 0; FiveSeconds → 1; TenSeconds → 2; FifteenSeconds → 3; ThirtySeconds → 4; SixtySeconds → 5; NinetySeconds → 6; None → 10000 |
| `OutputCard[2].Card2.Scaler.ColorSpaceMode` | c22.c02.a577 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `OutputCard[2].Card2.Scaler.MaximumColorDepth` | c22.c02.a578 | analog | Undetermined → 0; EightBitMode → 8; TenBitMode → 10; TwelveBitMode → 12 |
| `OutputCard[1].Card1.DmOutput.StreamCec.Send` | c21.c01.s284 | serial | s92-test → s92-test; s92-other → s92-other |
| `OutputCard[1].Card1.HdmiOutput.StreamCec.Send` | c21.c01.s384 | serial | s93-test → s93-test; s93-other → s93-other |
| `OutputCard[1].Card2.DmOutput.StreamCec.Send` | c21.c02.s284 | serial | s94-test → s94-test; s94-other → s94-other |
| `OutputCard[2].Card1.HdmiOutput.StreamCec.Send` | c22.c01.s284 | serial | s95-test → s95-test; s95-other → s95-other |
| `OutputCard[2].Card2.HdmiOutput.StreamCec.Send` | c22.c02.s284 | serial | s96-test → s96-test; s96-other → s96-other |
| `Inputs[1].USBRoutedTo` | a68 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[2].USBRoutedTo` | a69 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[3].USBRoutedTo` | a70 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[4].USBRoutedTo` | a71 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[5].USBRoutedTo` | a72 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[6].USBRoutedTo` | a73 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[7].USBRoutedTo` | a74 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Inputs[8].USBRoutedTo` | a75 | analog | Outputs[1] → 17; Outputs[2] → 18; Outputs[8] → 24; none → 0 |
| `Outputs[1].VideoOut` | a11 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[1].AudioOut` | a31 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[1].USBRoutedTo` | a51 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[2].VideoOut` | a12 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[2].AudioOut` | a32 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[2].USBRoutedTo` | a52 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[3].VideoOut` | a13 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[3].AudioOut` | a33 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[3].USBRoutedTo` | a53 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[4].VideoOut` | a14 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[4].AudioOut` | a34 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[4].USBRoutedTo` | a54 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[5].VideoOut` | a15 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[5].AudioOut` | a35 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[5].USBRoutedTo` | a55 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[6].VideoOut` | a16 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[6].AudioOut` | a36 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[6].USBRoutedTo` | a56 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[7].VideoOut` | a17 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[7].AudioOut` | a37 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[7].USBRoutedTo` | a57 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[8].VideoOut` | a18 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[8].AudioOut` | a38 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |
| `Outputs[8].USBRoutedTo` | a58 | analog | Inputs[1] → 1; Inputs[2] → 2; Inputs[8] → 8; none → 0 |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

- `InputCard[1].Description`
- `InputCard[2].Description`
- `Outputs[1].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `Outputs[2].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `Outputs[8].AudioOutSource`: This property is NOT supported on control systems other than DMPS3-4K-200-C, DMPS3-4K-250-C, DMPS3-4K-300-C, and DMPS3-4K-350-C.
- `InputCard[1].HdmiInput.Priority`: Attempt to read UShortValue of NullSig
- `InputCard[1].HdmiInput.HdcpSupportedLevel`
- `InputCard[1].HdmiInput.HdmiAudioMode`
- `InputCard[1].HdmiInput.HdcpSupportOn`
- `InputCard[1].HdmiInput.HdcpSupportOff`
- `InputCard[1].UsbPort.Control`: Attempt to set StringValue of NullSig
- `InputCard[2].DmInput.HdcpSupportOn`
- `InputCard[2].DmInput.HdcpSupportOff`
- `OutputCard[1].Card1.Description`
- `OutputCard[1].Card2.Description`
- `OutputCard[2].Card1.Description`
- `OutputCard[2].Card2.Description`
- `InputCard[1].HdmiInput.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `InputCard[1].HdmiInput.VideoAttributes.MaximumColorDepth`
- `InputCard[1].HdmiInput.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `InputCard[1].HdmiInput.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-MD8x8-CPU3 IP-ID-11 Input 1 Card DMC-4KZ-HD: Hdmi Stream
- `InputCard[2].DmInput.Audio.AudioCompensation`: Attempt to set UShortValue of NullSig
- `InputCard[2].DmInput.VideoAttributes.MaximumColorDepth`
- `InputCard[2].DmInput.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `InputCard[2].DmInput.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-MD8x8-CPU3 IP-ID-11 Input 2 Card DMC-4KZ-C: DM Stream
- `OutputCard[1].Card1.DmOutput.ColorSpaceMode`
- `OutputCard[1].Card1.DmOutput.ForceHdcpEnable`
- `OutputCard[1].Card1.DmOutput.ForceHdcpDisable`
- `OutputCard[1].Card1.HdmiOutput.BlankEnabled`
- `OutputCard[1].Card1.HdmiOutput.BlankDisabled`
- `OutputCard[1].Card1.HdmiOutput.ForceHdcpEnable`
- `OutputCard[1].Card1.HdmiOutput.ForceHdcpDisable`
- `OutputCard[1].Card2.DmOutput.ColorSpaceMode`
- `OutputCard[1].Card2.DmOutput.ForceHdcpEnable`
- `OutputCard[1].Card2.DmOutput.ForceHdcpDisable`
- `OutputCard[2].Card1.HdmiOutput.ColorSpaceMode`
- `OutputCard[2].Card1.HdmiOutput.ForceHdcpEnable`
- `OutputCard[2].Card1.HdmiOutput.ForceHdcpDisable`
- `OutputCard[2].Card1.Scaler.BezelCompensation`: Attempt to set UShortValue of NullSig
- `OutputCard[2].Card1.Scaler.HdrCapabilityMode`: Attempt to set UShortValue of NullSig
- `OutputCard[2].Card1.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-MD8x8-CPU3 IP-ID-11 Output 3 Card DMC-4K-HDO
- `OutputCard[2].Card2.HdmiOutput.ColorSpaceMode`
- `OutputCard[2].Card2.HdmiOutput.ForceHdcpEnable`
- `OutputCard[2].Card2.HdmiOutput.ForceHdcpDisable`
- `OutputCard[2].Card2.Scaler.BezelCompensation`: Attempt to set UShortValue of NullSig
- `OutputCard[2].Card2.Scaler.HdrCapabilityMode`: Attempt to set UShortValue of NullSig
- `OutputCard[2].Card2.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-MD8x8-CPU3 IP-ID-11 Output 4 Card DMC-4K-HDO

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `Inputs[1].VideoDetectedFeedback` |
| d2 | digital | `Inputs[2].VideoDetectedFeedback` |
| d3 | digital | `Inputs[3].VideoDetectedFeedback` |
| d4 | digital | `Inputs[4].VideoDetectedFeedback` |
| d5 | digital | `Inputs[5].VideoDetectedFeedback` |
| d6 | digital | `Inputs[6].VideoDetectedFeedback` |
| d7 | digital | `Inputs[7].VideoDetectedFeedback` |
| d8 | digital | `Inputs[8].VideoDetectedFeedback` |
| d41 | digital | `Device.EnableAudioBreakawayFeedback` |
| d61 | digital | `Device.EnableUSBBreakawayFeedback` |
| d71 | digital | `Device.SavingSettingsFeedback` |
| d81 | digital | `Device.FrontPanelLockOnFeedback` |
| d82 | digital | `Device.FrontPanelLockOffFeedback` |
| d120 | digital | `Device.SystemIdBusy` |
| d201 | digital | `Outputs[1].EndpointOnlineFeedback` |
| d202 | digital | `Outputs[2].EndpointOnlineFeedback` |
| d203 | digital | `Outputs[3].EndpointOnlineFeedback` |
| d204 | digital | `Outputs[4].EndpointOnlineFeedback` |
| d205 | digital | `Outputs[5].EndpointOnlineFeedback` |
| d206 | digital | `Outputs[6].EndpointOnlineFeedback` |
| d207 | digital | `Outputs[7].EndpointOnlineFeedback` |
| d208 | digital | `Outputs[8].EndpointOnlineFeedback` |
| a11 | analog | `Outputs[1].VideoOutFeedback` |
| a12 | analog | `Outputs[2].VideoOutFeedback` |
| a13 | analog | `Outputs[3].VideoOutFeedback` |
| a14 | analog | `Outputs[4].VideoOutFeedback` |
| a15 | analog | `Outputs[5].VideoOutFeedback` |
| a16 | analog | `Outputs[6].VideoOutFeedback` |
| a17 | analog | `Outputs[7].VideoOutFeedback` |
| a18 | analog | `Outputs[8].VideoOutFeedback` |
| a31 | analog | `Outputs[1].AudioOutFeedback` |
| a32 | analog | `Outputs[2].AudioOutFeedback` |
| a33 | analog | `Outputs[3].AudioOutFeedback` |
| a34 | analog | `Outputs[4].AudioOutFeedback` |
| a35 | analog | `Outputs[5].AudioOutFeedback` |
| a36 | analog | `Outputs[6].AudioOutFeedback` |
| a37 | analog | `Outputs[7].AudioOutFeedback` |
| a38 | analog | `Outputs[8].AudioOutFeedback` |
| a51 | analog | `Outputs[1].USBRoutedToFeedback` |
| a52 | analog | `Outputs[2].USBRoutedToFeedback` |
| a53 | analog | `Outputs[3].USBRoutedToFeedback` |
| a54 | analog | `Outputs[4].USBRoutedToFeedback` |
| a55 | analog | `Outputs[5].USBRoutedToFeedback` |
| a56 | analog | `Outputs[6].USBRoutedToFeedback` |
| a57 | analog | `Outputs[7].USBRoutedToFeedback` |
| a58 | analog | `Outputs[8].USBRoutedToFeedback` |
| a67 | analog | `Device.FrontPanelPasswordFeedback` |
| a68 | analog | `Inputs[1].USBRoutedToFeedback` |
| a69 | analog | `Inputs[2].USBRoutedToFeedback` |
| a70 | analog | `Inputs[3].USBRoutedToFeedback` |
| a71 | analog | `Inputs[4].USBRoutedToFeedback` |
| a72 | analog | `Inputs[5].USBRoutedToFeedback` |
| a73 | analog | `Inputs[6].USBRoutedToFeedback` |
| a74 | analog | `Inputs[7].USBRoutedToFeedback` |
| a75 | analog | `Inputs[8].USBRoutedToFeedback` |
| a84 | analog | `Device.SystemIdFeedback` |
| s1 | serial | `Inputs[1].NameFeedback` |
| s2 | serial | `Inputs[2].NameFeedback` |
| s3 | serial | `Inputs[3].NameFeedback` |
| s4 | serial | `Inputs[4].NameFeedback` |
| s5 | serial | `Inputs[5].NameFeedback` |
| s6 | serial | `Inputs[6].NameFeedback` |
| s7 | serial | `Inputs[7].NameFeedback` |
| s8 | serial | `Inputs[8].NameFeedback` |
| s21 | serial | `Outputs[1].NameFeedback` |
| s22 | serial | `Outputs[2].NameFeedback` |
| s23 | serial | `Outputs[3].NameFeedback` |
| s24 | serial | `Outputs[4].NameFeedback` |
| s25 | serial | `Outputs[5].NameFeedback` |
| s26 | serial | `Outputs[6].NameFeedback` |
| s27 | serial | `Outputs[7].NameFeedback` |
| s28 | serial | `Outputs[8].NameFeedback` |
| c01.c01.d1 | digital | `InputCard[1].OnlineFeedback`, `Inputs[1].OnlineFeedback` |
| c01.c01.d2 | digital | `InputCard[1].PresentFeedback`, `Inputs[1].PresentFeedback` |
| c01.c01.d109 | digital | `InputCard[1].UsbPort.DeviceDetectedFeedback` |
| c01.c01.d404 | digital | `InputCard[1].HdmiInput.SyncDetectedFeedback` |
| c01.c01.d405 | digital | `InputCard[1].HdmiInput.VideoAttributes.InterlacedFeedback` |
| c01.c01.d406 | digital | `InputCard[1].HdmiInput.VideoAttributes.HdcpActiveFeedback` |
| c01.c01.d478 | digital | `InputCard[1].HdmiOutput.HotplugDetectedFeedback` |
| c01.c01.d481 | digital | `InputCard[1].HdmiOutput.DisabledByHdcpFeedback` |
| c01.c01.d507 | digital | `InputCard[1].HdmiOutput.BlankedByHdcp2xFeedback` |
| c01.c01.d591 | digital | `InputCard[1].HdmiInput.StreamCec.ErrorFeedback` |
| c01.c01.d592 | digital | `InputCard[1].HdmiOutput.StreamCec.ErrorFeedback` |
| c01.c01.a92 | analog | `OutputCard[2].Card2.Scaler.DisplayMode`, `OutputCard[2].Card2.Scaler.Resolution`, `OutputCard[2].Card2.Scaler.StandbyTimeout` |
| c01.c01.a402 | analog | `InputCard[1].HdmiInput.VideoAttributes.HorizontalResolutionFeedback` |
| c01.c01.a403 | analog | `InputCard[1].HdmiInput.VideoAttributes.VerticalResolutionFeedback` |
| c01.c01.a404 | analog | `InputCard[1].HdmiInput.VideoAttributes.FramesPerSecondFeedback` |
| c01.c01.a405 | analog | `InputCard[1].HdmiInput.VideoAttributes.AspectRatioFeedback` |
| c01.c01.a410 | analog | `InputCard[1].HdmiInput.VideoAttributes.DeepColorFeedback` |
| c01.c01.a411 | analog | `InputCard[1].HdmiInput.VideoAttributes.HdcpStateFeedback` |
| c01.c01.a430 | analog | `InputCard[1].HdmiInput.VideoAttributes.Stream3DStatusFeedback` |
| c01.c01.a468 | analog | `InputCard[1].HdmiInput.HdcpReceiveCapability` |
| c01.c01.a529 | analog | `InputCard[1].HdmiOutput.HdcpTransmitterModeFeedback` |
| c01.c01.a589 | analog | `InputCard[1].Audio.VolumeFeedback` |
| c01.c01.s30 | serial | `InputCard[1].UsbPort.MessageFeedback` |
| c01.c01.s43 | serial | `InputCard[1].HdmiInput.EdidNameFeedback` |
| c01.c01.s243 | serial | `InputCard[1].HdmiOutput.ConnectedDevice.Manufacturer` |
| c01.c01.s244 | serial | `InputCard[1].HdmiOutput.ConnectedDevice.Name` |
| c01.c01.s245 | serial | `InputCard[1].HdmiOutput.ConnectedDevice.PreferredTiming` |
| c01.c01.s246 | serial | `InputCard[1].HdmiOutput.ConnectedDevice.SerialNumber` |
| c01.c01.s282 | serial | `InputCard[1].HdmiInput.StreamCec.Received` |
| c01.c01.s285 | serial | `InputCard[1].HdmiOutput.StreamCec.Received` |
| c02.c01.d1 | digital | `Inputs[2].OnlineFeedback` |
| c02.c01.d2 | digital | `InputCard[2].PresentFeedback`, `Inputs[2].PresentFeedback` |
| c02.c01.d404 | digital | `InputCard[2].DmInput.SyncDetectedFeedback` |
| c02.c01.d405 | digital | `InputCard[2].DmInput.VideoAttributes.InterlacedFeedback` |
| c02.c01.d406 | digital | `InputCard[2].DmInput.VideoAttributes.HdcpActiveFeedback` |
| c02.c01.d478 | digital | `InputCard[2].HdmiOutput.HotplugDetectedFeedback` |
| c02.c01.d481 | digital | `InputCard[2].HdmiOutput.DisabledByHdcpFeedback` |
| c02.c01.d591 | digital | `InputCard[2].DmInput.StreamCec.ErrorFeedback` |
| c02.c01.d592 | digital | `InputCard[2].HdmiOutput.StreamCec.ErrorFeedback` |
| c02.c01.a402 | analog | `InputCard[2].DmInput.VideoAttributes.HorizontalResolutionFeedback` |
| c02.c01.a403 | analog | `InputCard[2].DmInput.VideoAttributes.VerticalResolutionFeedback` |
| c02.c01.a404 | analog | `InputCard[2].DmInput.VideoAttributes.FramesPerSecondFeedback` |
| c02.c01.a405 | analog | `InputCard[2].DmInput.VideoAttributes.AspectRatioFeedback` |
| c02.c01.a410 | analog | `InputCard[2].DmInput.VideoAttributes.DeepColorFeedback` |
| c02.c01.a411 | analog | `InputCard[2].DmInput.VideoAttributes.HdcpStateFeedback` |
| c02.c01.a414 | analog | `InputCard[2].DmInput.VideoAttributes.MaximumSupportedHdcpKeysFeedback` |
| c02.c01.a430 | analog | `InputCard[2].DmInput.VideoAttributes.Stream3DStatusFeedback` |
| c02.c01.a468 | analog | `InputCard[2].DmInput.HdcpReceiveCapability` |
| c02.c01.a529 | analog | `InputCard[2].HdmiOutput.HdcpTransmitterModeFeedback` |
| c02.c01.a589 | analog | `InputCard[2].Audio.VolumeFeedback` |
| c02.c01.s243 | serial | `InputCard[2].HdmiOutput.ConnectedDevice.Manufacturer` |
| c02.c01.s244 | serial | `InputCard[2].HdmiOutput.ConnectedDevice.Name` |
| c02.c01.s245 | serial | `InputCard[2].HdmiOutput.ConnectedDevice.PreferredTiming` |
| c02.c01.s246 | serial | `InputCard[2].HdmiOutput.ConnectedDevice.SerialNumber` |
| c02.c01.s282 | serial | `InputCard[2].DmInput.StreamCec.Received` |
| c02.c01.s285 | serial | `InputCard[2].HdmiOutput.StreamCec.Received` |
| c21.c01.d1 | digital | `Outputs[1].OnlineFeedback`, `Outputs[2].OnlineFeedback`, `OutputCard[1].Card1.OnlineFeedback`, `OutputCard[1].Card2.OnlineFeedback` |
| c21.c01.d2 | digital | `Outputs[1].PresentFeedback`, `Outputs[2].PresentFeedback`, `OutputCard[1].Card1.PresentFeedback`, `OutputCard[1].Card2.PresentFeedback` |
| c21.c01.d481 | digital | `OutputCard[1].Card1.DmOutput.DisabledByHdcpFeedback` |
| c21.c01.d482 | digital | `OutputCard[1].Card1.DmOutput.OutputEnabledFeedback` |
| c21.c01.d483 | digital | `OutputCard[1].Card1.DmOutput.OutputDisabledFeedback` |
| c21.c01.d592 | digital | `OutputCard[1].Card1.DmOutput.StreamCec.ErrorFeedback` |
| c21.c01.d678 | digital | `OutputCard[1].Card1.HdmiOutput.HotplugDetectedFeedback` |
| c21.c01.d682 | digital | `OutputCard[1].Card1.HdmiOutput.OutputEnabledFeedback` |
| c21.c01.d683 | digital | `OutputCard[1].Card1.HdmiOutput.OutputDisabledFeedback` |
| c21.c01.d792 | digital | `OutputCard[1].Card1.HdmiOutput.StreamCec.ErrorFeedback` |
| c21.c01.a430 | analog | `OutputCard[1].Card1.Stream3DStatusFeedback` |
| c21.c01.a478 | analog | `OutputCard[1].Card1.DmOutput.DeepColorModeFeedback` |
| c21.c01.a529 | analog | `OutputCard[1].Card1.DmOutput.HdcpTransmitterModeFeedback` |
| c21.c01.a678 | analog | `OutputCard[1].Card1.HdmiOutput.DeepColorModeFeedback` |
| c21.c01.a719 | analog | `OutputCard[1].Card1.HdmiOutput.ColorSpaceModeFeedback` |
| c21.c01.a729 | analog | `OutputCard[1].Card1.HdmiOutput.HdcpTransmitterModeFeedback` |
| c21.c01.s243 | serial | `OutputCard[1].Card1.DmOutput.ConnectedDevice.Manufacturer` |
| c21.c01.s244 | serial | `OutputCard[1].Card1.DmOutput.ConnectedDevice.Name` |
| c21.c01.s245 | serial | `OutputCard[1].Card1.DmOutput.ConnectedDevice.PreferredTiming` |
| c21.c01.s246 | serial | `OutputCard[1].Card1.DmOutput.ConnectedDevice.SerialNumber` |
| c21.c01.s285 | serial | `OutputCard[1].Card1.DmOutput.StreamCec.Received` |
| c21.c01.s343 | serial | `OutputCard[1].Card1.HdmiOutput.ConnectedDevice.Manufacturer` |
| c21.c01.s344 | serial | `OutputCard[1].Card1.HdmiOutput.ConnectedDevice.Name` |
| c21.c01.s345 | serial | `OutputCard[1].Card1.HdmiOutput.ConnectedDevice.PreferredTiming` |
| c21.c01.s346 | serial | `OutputCard[1].Card1.HdmiOutput.ConnectedDevice.SerialNumber` |
| c21.c01.s385 | serial | `OutputCard[1].Card1.HdmiOutput.StreamCec.Received` |
| c21.c02.d481 | digital | `OutputCard[1].Card2.DmOutput.DisabledByHdcpFeedback` |
| c21.c02.d482 | digital | `OutputCard[1].Card2.DmOutput.OutputEnabledFeedback` |
| c21.c02.d483 | digital | `OutputCard[1].Card2.DmOutput.OutputDisabledFeedback` |
| c21.c02.d592 | digital | `OutputCard[1].Card2.DmOutput.StreamCec.ErrorFeedback` |
| c21.c02.a430 | analog | `OutputCard[1].Card2.Stream3DStatusFeedback` |
| c21.c02.a478 | analog | `OutputCard[1].Card2.DmOutput.DeepColorModeFeedback` |
| c21.c02.a529 | analog | `OutputCard[1].Card2.DmOutput.HdcpTransmitterModeFeedback` |
| c21.c02.s243 | serial | `OutputCard[1].Card2.DmOutput.ConnectedDevice.Manufacturer` |
| c21.c02.s244 | serial | `OutputCard[1].Card2.DmOutput.ConnectedDevice.Name` |
| c21.c02.s245 | serial | `OutputCard[1].Card2.DmOutput.ConnectedDevice.PreferredTiming` |
| c21.c02.s246 | serial | `OutputCard[1].Card2.DmOutput.ConnectedDevice.SerialNumber` |
| c21.c02.s285 | serial | `OutputCard[1].Card2.DmOutput.StreamCec.Received` |
| c22.c01.d1 | digital | `Outputs[3].OnlineFeedback`, `Outputs[4].OnlineFeedback`, `OutputCard[2].Card1.OnlineFeedback`, `OutputCard[2].Card2.OnlineFeedback` |
| c22.c01.d2 | digital | `Outputs[3].PresentFeedback`, `Outputs[4].PresentFeedback`, `OutputCard[2].Card1.PresentFeedback` |
| c22.c01.d481 | digital | `OutputCard[2].Card1.HdmiOutput.DisabledByHdcpFeedback` |
| c22.c01.d482 | digital | `OutputCard[2].Card1.HdmiOutput.OutputEnabledFeedback` |
| c22.c01.d483 | digital | `OutputCard[2].Card1.HdmiOutput.OutputDisabledFeedback` |
| c22.c01.d484 | digital | `OutputCard[2].Card1.HdmiOutput.BlankEnabledFeedback` |
| c22.c01.d485 | digital | `OutputCard[2].Card1.HdmiOutput.BlankDisabledFeedback` |
| c22.c01.d518 | digital | `OutputCard[2].Card1.Scaler.UserFreezeEnabledFeedback` |
| c22.c01.d519 | digital | `OutputCard[2].Card1.Scaler.UserFreezeDisabledFeedback` |
| c22.c01.d592 | digital | `OutputCard[2].Card1.HdmiOutput.StreamCec.ErrorFeedback` |
| c22.c01.a429 | analog | `OutputCard[2].Card1.OverscanModeFeedback` |
| c22.c01.a478 | analog | `OutputCard[2].Card1.HdmiOutput.DeepColorModeFeedback` |
| c22.c01.a491 | analog | `OutputCard[2].Card1.VideoAttributes.HorizontalResolutionFeedback` |
| c22.c01.a492 | analog | `OutputCard[2].Card1.VideoAttributes.VerticalResolutionFeedback` |
| c22.c01.a493 | analog | `OutputCard[2].Card1.VideoAttributes.FramesPerSecondFeedback` |
| c22.c01.a494 | analog | `OutputCard[2].Card1.Scaler.UnderscanModeFeedback` |
| c22.c01.a495 | analog | `OutputCard[2].Card1.Scaler.DisplayModeFeedback` |
| c22.c01.a496 | analog | `OutputCard[2].Card1.Scaler.WallModeFeedback`, `OutputCard[2].Card1.Scaler.WallModeRawFeedback` |
| c22.c01.a500 | analog | `OutputCard[2].Card1.Scaler.ResolutionFeedback` |
| c22.c01.a502 | analog | `OutputCard[2].Card1.Scaler.ScalingModeFeedback` |
| c22.c01.a515 | analog | `OutputCard[2].Card1.VideoAttributes.AspectRatioFeedback` |
| c22.c01.a520 | analog | `OutputCard[2].Card1.Scaler.StandbyTimeoutFeedback` |
| c22.c01.a522 | analog | `OutputCard[2].Card1.Scaler.HorizontalBezelCompensationFeedback` |
| c22.c01.a523 | analog | `OutputCard[2].Card1.Scaler.VerticalBezelCompensationFeedback` |
| c22.c01.a529 | analog | `OutputCard[2].Card1.HdmiOutput.HdcpTransmitterModeFeedback` |
| c22.c01.a559 | analog | `OutputCard[2].Card1.HdmiOutput.AudioFormatFeedback` |
| c22.c01.a560 | analog | `OutputCard[2].Card1.HdmiOutput.AudioChannelsFeedback` |
| c22.c01.a561 | analog | `OutputCard[2].Card1.HdmiOutput.AudioSamplingFrequencyFeedback` |
| c22.c01.a576 | analog | `OutputCard[2].Card1.Scaler.ColorDepthModeFeedback` |
| c22.c01.a577 | analog | `OutputCard[2].Card1.Scaler.ColorSpaceModeFeedback` |
| c22.c01.a578 | analog | `OutputCard[2].Card1.Scaler.MaximumColorDepthFeedback` |
| c22.c01.a589 | analog | `OutputCard[2].Card1.Audio.VolumeFeedback` |
| c22.c01.s243 | serial | `OutputCard[2].Card1.HdmiOutput.ConnectedDevice.Manufacturer` |
| c22.c01.s244 | serial | `OutputCard[2].Card1.HdmiOutput.ConnectedDevice.Name` |
| c22.c01.s245 | serial | `OutputCard[2].Card1.HdmiOutput.ConnectedDevice.PreferredTiming` |
| c22.c01.s246 | serial | `OutputCard[2].Card1.HdmiOutput.ConnectedDevice.SerialNumber` |
| c22.c01.s285 | serial | `OutputCard[2].Card1.HdmiOutput.StreamCec.Received` |
| c22.c02.d481 | digital | `OutputCard[2].Card2.HdmiOutput.DisabledByHdcpFeedback` |
| c22.c02.d482 | digital | `OutputCard[2].Card2.HdmiOutput.OutputEnabledFeedback` |
| c22.c02.d483 | digital | `OutputCard[2].Card2.HdmiOutput.OutputDisabledFeedback` |
| c22.c02.d484 | digital | `OutputCard[2].Card2.HdmiOutput.BlankEnabledFeedback` |
| c22.c02.d485 | digital | `OutputCard[2].Card2.HdmiOutput.BlankDisabledFeedback` |
| c22.c02.d518 | digital | `OutputCard[2].Card2.Scaler.UserFreezeEnabledFeedback` |
| c22.c02.d519 | digital | `OutputCard[2].Card2.Scaler.UserFreezeDisabledFeedback` |
| c22.c02.d592 | digital | `OutputCard[2].Card2.HdmiOutput.StreamCec.ErrorFeedback` |
| c22.c02.a429 | analog | `OutputCard[2].Card2.OverscanModeFeedback` |
| c22.c02.a478 | analog | `OutputCard[2].Card2.HdmiOutput.DeepColorModeFeedback` |
| c22.c02.a491 | analog | `OutputCard[2].Card2.VideoAttributes.HorizontalResolutionFeedback` |
| c22.c02.a492 | analog | `OutputCard[2].Card2.VideoAttributes.VerticalResolutionFeedback` |
| c22.c02.a493 | analog | `OutputCard[2].Card2.VideoAttributes.FramesPerSecondFeedback` |
| c22.c02.a494 | analog | `OutputCard[2].Card2.Scaler.UnderscanModeFeedback` |
| c22.c02.a495 | analog | `OutputCard[2].Card2.Scaler.DisplayModeFeedback` |
| c22.c02.a496 | analog | `OutputCard[2].Card2.Scaler.WallModeFeedback`, `OutputCard[2].Card2.Scaler.WallModeRawFeedback` |
| c22.c02.a500 | analog | `OutputCard[2].Card2.Scaler.ResolutionFeedback` |
| c22.c02.a502 | analog | `OutputCard[2].Card2.Scaler.ScalingModeFeedback` |
| c22.c02.a515 | analog | `OutputCard[2].Card2.VideoAttributes.AspectRatioFeedback` |
| c22.c02.a520 | analog | `OutputCard[2].Card2.Scaler.StandbyTimeoutFeedback` |
| c22.c02.a522 | analog | `OutputCard[2].Card2.Scaler.HorizontalBezelCompensationFeedback` |
| c22.c02.a523 | analog | `OutputCard[2].Card2.Scaler.VerticalBezelCompensationFeedback` |
| c22.c02.a529 | analog | `OutputCard[2].Card2.HdmiOutput.HdcpTransmitterModeFeedback` |
| c22.c02.a559 | analog | `OutputCard[2].Card2.HdmiOutput.AudioFormatFeedback` |
| c22.c02.a560 | analog | `OutputCard[2].Card2.HdmiOutput.AudioChannelsFeedback` |
| c22.c02.a561 | analog | `OutputCard[2].Card2.HdmiOutput.AudioSamplingFrequencyFeedback` |
| c22.c02.a576 | analog | `OutputCard[2].Card2.Scaler.ColorDepthModeFeedback` |
| c22.c02.a577 | analog | `OutputCard[2].Card2.Scaler.ColorSpaceModeFeedback` |
| c22.c02.a578 | analog | `OutputCard[2].Card2.Scaler.MaximumColorDepthFeedback` |
| c22.c02.a589 | analog | `OutputCard[2].Card2.Audio.VolumeFeedback` |
| c22.c02.s243 | serial | `OutputCard[2].Card2.HdmiOutput.ConnectedDevice.Manufacturer` |
| c22.c02.s244 | serial | `OutputCard[2].Card2.HdmiOutput.ConnectedDevice.Name` |
| c22.c02.s245 | serial | `OutputCard[2].Card2.HdmiOutput.ConnectedDevice.PreferredTiming` |
| c22.c02.s246 | serial | `OutputCard[2].Card2.HdmiOutput.ConnectedDevice.SerialNumber` |
| c22.c02.s285 | serial | `OutputCard[2].Card2.HdmiOutput.StreamCec.Received` |

### Routes

An input number sent on the join, and the input the output then read.

| Join | Sent, then what the program read |
|---|---|
| a68 | 1: `Inputs[1].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[1].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[1].USBRoutedToFeedback` = none |
| a69 | 1: `Inputs[2].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[2].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[2].USBRoutedToFeedback` = none |
| a70 | 1: `Inputs[3].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[3].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[3].USBRoutedToFeedback` = none |
| a71 | 1: `Inputs[4].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[4].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[4].USBRoutedToFeedback` = none |
| a72 | 1: `Inputs[5].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[5].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[5].USBRoutedToFeedback` = none |
| a73 | 1: `Inputs[6].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[6].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[6].USBRoutedToFeedback` = none |
| a74 | 1: `Inputs[7].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[7].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[7].USBRoutedToFeedback` = none |
| a75 | 1: `Inputs[8].USBRoutedToFeedback` = Inputs[1]; 2: `Inputs[8].USBRoutedToFeedback` = Inputs[2]; 0: `Inputs[8].USBRoutedToFeedback` = none |
| a11 | 1: `Outputs[1].VideoOutFeedback` = Inputs[1]; 2: `Outputs[1].VideoOutFeedback` = Inputs[2]; 0: `Outputs[1].VideoOutFeedback` = none |
| a31 | 1: `Outputs[1].AudioOutFeedback` = Inputs[1]; 2: `Outputs[1].AudioOutFeedback` = Inputs[2]; 0: `Outputs[1].AudioOutFeedback` = none |
| a51 | 1: `Outputs[1].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[1].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[1].USBRoutedToFeedback` = none |
| a12 | 1: `Outputs[2].VideoOutFeedback` = Inputs[1]; 2: `Outputs[2].VideoOutFeedback` = Inputs[2]; 0: `Outputs[2].VideoOutFeedback` = none |
| a32 | 1: `Outputs[2].AudioOutFeedback` = Inputs[1]; 2: `Outputs[2].AudioOutFeedback` = Inputs[2]; 0: `Outputs[2].AudioOutFeedback` = none |
| a52 | 1: `Outputs[2].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[2].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[2].USBRoutedToFeedback` = none |
| a13 | 1: `Outputs[3].VideoOutFeedback` = Inputs[1]; 2: `Outputs[3].VideoOutFeedback` = Inputs[2]; 0: `Outputs[3].VideoOutFeedback` = none |
| a33 | 1: `Outputs[3].AudioOutFeedback` = Inputs[1]; 2: `Outputs[3].AudioOutFeedback` = Inputs[2]; 0: `Outputs[3].AudioOutFeedback` = none |
| a53 | 1: `Outputs[3].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[3].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[3].USBRoutedToFeedback` = none |
| a14 | 1: `Outputs[4].VideoOutFeedback` = Inputs[1]; 2: `Outputs[4].VideoOutFeedback` = Inputs[2]; 0: `Outputs[4].VideoOutFeedback` = none |
| a34 | 1: `Outputs[4].AudioOutFeedback` = Inputs[1]; 2: `Outputs[4].AudioOutFeedback` = Inputs[2]; 0: `Outputs[4].AudioOutFeedback` = none |
| a54 | 1: `Outputs[4].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[4].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[4].USBRoutedToFeedback` = none |
| a15 | 1: `Outputs[5].VideoOutFeedback` = Inputs[1]; 2: `Outputs[5].VideoOutFeedback` = Inputs[2]; 0: `Outputs[5].VideoOutFeedback` = none |
| a35 | 1: `Outputs[5].AudioOutFeedback` = Inputs[1]; 2: `Outputs[5].AudioOutFeedback` = Inputs[2]; 0: `Outputs[5].AudioOutFeedback` = none |
| a55 | 1: `Outputs[5].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[5].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[5].USBRoutedToFeedback` = none |
| a16 | 1: `Outputs[6].VideoOutFeedback` = Inputs[1]; 2: `Outputs[6].VideoOutFeedback` = Inputs[2]; 0: `Outputs[6].VideoOutFeedback` = none |
| a36 | 1: `Outputs[6].AudioOutFeedback` = Inputs[1]; 2: `Outputs[6].AudioOutFeedback` = Inputs[2]; 0: `Outputs[6].AudioOutFeedback` = none |
| a56 | 1: `Outputs[6].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[6].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[6].USBRoutedToFeedback` = none |
| a17 | 1: `Outputs[7].VideoOutFeedback` = Inputs[1]; 2: `Outputs[7].VideoOutFeedback` = Inputs[2]; 0: `Outputs[7].VideoOutFeedback` = none |
| a37 | 1: `Outputs[7].AudioOutFeedback` = Inputs[1]; 2: `Outputs[7].AudioOutFeedback` = Inputs[2]; 0: `Outputs[7].AudioOutFeedback` = none |
| a57 | 1: `Outputs[7].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[7].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[7].USBRoutedToFeedback` = none |
| a18 | 1: `Outputs[8].VideoOutFeedback` = Inputs[1]; 2: `Outputs[8].VideoOutFeedback` = Inputs[2]; 0: `Outputs[8].VideoOutFeedback` = none |
| a38 | 1: `Outputs[8].AudioOutFeedback` = Inputs[1]; 2: `Outputs[8].AudioOutFeedback` = Inputs[2]; 0: `Outputs[8].AudioOutFeedback` = none |
| a58 | 1: `Outputs[8].USBRoutedToFeedback` = Inputs[1]; 2: `Outputs[8].USBRoutedToFeedback` = Inputs[2]; 0: `Outputs[8].USBRoutedToFeedback` = none |

Sent with no property change in the program:

- device digital: 9-16, 33-40, 42-60, 62-70, 72-80, 83-96, 113-119, 200, 209-220, 405-406; analog: 1-10, 19-30, 39-50, 59-66, 76-83, 85-120, 200-220, 402-405, 414, 491-493, 515, 760-761; serial: 9-20, 29-120, 243-246, 343-346
- c01.c01 digital: 3-16, 97-108, 110-112, 401-403, 407-416, 465-477, 479-480, 482-506, 508-512, 577-590; analog: 1-91, 93-401, 406-409, 412-429, 431-467, 469-528, 530-588, 590-629; serial: 1-29, 31-42, 44-242, 247-281, 283-284, 286-629
- c02.c01 digital: 3-16, 401-403, 407-416, 465-477, 479-480, 482-496, 577-590; analog: 1-401, 406-409, 412-413, 415-429, 431-467, 469-528, 530-588, 590-629; serial: 1-242, 247-281, 283-284, 286-629
- c22.c01 digital: 3-16, 486-496, 513-517, 520-528, 577-591; analog: 1-428, 430-477, 479-490, 497-499, 501, 503-514, 516-519, 521, 524-528, 530-558, 562-575, 579-588, 590-629; serial: 1-242, 247-284, 286-629
- c22.c02 digital: 486-496, 513-517, 520-528, 577-591; analog: 1-428, 430-477, 479-490, 497-499, 501, 503-514, 516-519, 521, 524-528, 530-558, 562-575, 579-588, 590-629; serial: 1-242, 247-284, 286-629
- c21.c01 digital: 3-16, 484-496, 577-591, 673-677, 679-681, 684-688, 769; analog: 1-429, 431-477, 479-528, 530-677, 679-718, 720-728, 730-769; serial: 1-242, 247-284, 286-342, 347-384, 386-769
- c21.c02 digital: 484-496, 561-569; analog: 1-429, 431-477, 479-528, 530-569; serial: 1-242, 247-284, 286-569

## Unknown frames not caused by a command

(none)
