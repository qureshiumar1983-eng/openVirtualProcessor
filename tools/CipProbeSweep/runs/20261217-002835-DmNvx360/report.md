# DmNvx360 join map (CIP probe sweep)

Generated 2026-12-17T03:21:18.2017192-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmNvx360` at IP ID 11, slot 1 |
| Processor | 192.168.2.168: RMC4 Cntrl Eng [v2.8006.00323 (Oct 30 2026), #9E822303] @E-c4426876961b |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 658 commands, 1273 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| HdmiIn[1] | ? |
| SourceTransmit | ? |
| HdmiIn[1].StreamCec | ? |
| Network | ? |
| XioRouting | ? |
| DmNaxRouting | ? |
| DmNaxRouting.DmNaxTransmit | ? |
| DmNaxRouting.DmNaxReceive | ? |
| UsbInput | ? |
| UsbInput.UsbHotKey | ? |
| PreviewImage | ? |
| PreviewImage.PreviewImages | ? |
| TestPatternGenerator | ? |
| ComPorts[1] | ? |
| TextProperties | ? |
| HdmiOut | ? |
| HdmiOut.AutomaticPowerSetting | ? |
| HdmiOut.BackgroundImage | ? |
| HdmiOut.VideoAttributes | ? |
| HdmiOut.StreamCec | ? |
| SourceReceive | ? |
| c04 | `HdmiIn[1]` |
| c01 | `SourceTransmit` |
| c0F | `Network` |
| x3E8 | `XioRouting` |
| c12 | `DmNaxRouting` |
| c12.c01 | `DmNaxRouting.DmNaxTransmit` |
| c12.c21 | `DmNaxRouting.DmNaxReceive` |
| c1E | `UsbInput` |
| c1E.c01 | `UsbInput.UsbHotKey` |
| x3EB | `PreviewImage` |
| x3EB.c02 | `PreviewImage.PreviewImages` |
| c0C | `TestPatternGenerator` |
| c08 | `ComPorts[1]` |
| c07 | `TextProperties` |
| c06 | `HdmiOut` |
| c06.c01 | `HdmiOut.AutomaticPowerSetting` |
| c06.c05 | `HdmiOut.BackgroundImage` |
| c02 | `SourceReceive` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Control.UsbMode` | a201 | analog | Local → 0; Remote → 1 |
| `Control.DeviceMode` | a1 | analog | Receiver → 0; Transmitter → 1 |
| `Control.AudioSource` | a61 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.DspSourceSelect` | a100 | analog | Auto → 0; HdmiIn → 1; Primary → 2 |
| `Control.DmNaxAudioSource` | a65 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.DanteAudioSource` | a63 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.AnalogAudioOutputVolume` | a101 | analog | 1009 → 1009; 7 → 7 |
| `Control.DanteAes67Name` | s102 | serial | s10-test → s10-test; s10-other → s10-other |
| `Control.VideoSource` | a51 | analog | Disable → 0; Hdmi1 → 1; Hdmi2 → 2; Stream → 3; Usbc1 → 11; Usbc2 → 12 |
| `Control.PointToPointMode` | a215 | analog | Automatic → 0; Disable → 1 |
| `Control.Name` | s101 | serial | s13-test → s13-test; s13-other → s13-other |
| `Control.FanControl` | a210 | analog | Auto → 0; AlwaysOn → 1 |
| `Control.AudioDelay` | a102 | analog | 1015 → 1015; 7 → 7 |
| `Control.EnableAutomaticInputRouting` | d51 | digital | call → true, false |
| `Control.ServerUrl` | s1 | serial | s20-test → s20-test; s20-other → s20-other |
| `Control.MulticastAddress` | s4 | serial | s22-test → s22-test; s22-other → s22-other |
| `Control.DisableAutomaticInputRouting` | d52 | digital | call → true, false |
| `Control.AudioMute` | d6 | digital | call → true, false |
| `Control.AudioUnmute` | d7 | digital | call → true, false |
| `Control.EnableAutomaticInitiation` | d10 | digital | call → true, false |
| `Control.EnableLeds` | d101 | digital | call → true, false |
| `Control.DisableLeds` | d102 | digital | call → true, false |
| `Control.DisableAutomaticInitiation` | d11 | digital | call → true, false |
| `Control.Start` | d1 | digital | call → true, false |
| `Control.Stop` | d2 | digital | call → true, false |
| `HdmiIn[1].HdcpCapability` | c04.a8 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiIn[1].Name` | c04.s1 | serial | s25-test → s25-test; s25-other → s25-other |
| `SourceTransmit.RtspPort` | c01.a1 | analog | 1033 → 1033; 7 → 7 |
| `SourceTransmit.TsPort` | c01.a4 | analog | 1035 → 1035; 7 → 7 |
| `SourceTransmit.StreamBitrate` | c01.a11 | analog | 1036 → 1036; 7 → 7 |
| `HdmiIn[1].StreamCec.Send` | c04.s2 | serial | s37-test → s37-test; s37-other → s37-other |
| `SourceTransmit.BitrateType` | c01.a105 | analog | ConstantBitrate → 0; ABR → 1; VBR → 2 |
| `SourceTransmit.StreamType` | c01.a104 | analog | PixelPerfectProcessing → 0; DmNvxD10D20Series → 1 |
| `SourceTransmit.MulticastTTL` | c01.a12 | analog | 1047 → 1047; 7 → 7 |
| `SourceTransmit.EnableStatistics` | c01.d1 | digital | call → true, false |
| `SourceTransmit.DisableStatistics` | c01.d2 | digital | call → true, false |
| `SourceTransmit.ResetStatistics` | c01.d3 | digital | call → true, false |
| `SourceTransmit.EnableAdaptiveBitrateMode` | c01.d151 | digital | call → true, false |
| `SourceTransmit.DisbleAdaptiveBitrateMode` | c01.d155 | digital | call → true, false |
| `Network.DiscoveryTtl` | c0F.a100 | analog | 1051 → 1051; 7 → 7 |
| `XioRouting.VideoOut` | x3E8.a51 | analog | 1052 → 1052; 7 → 7 |
| `XioRouting.AudioOut` | x3E8.a551 | analog | 1053 → 1053; 7 → 7 |
| `XioRouting.EnableNaxAudioFollowsVideo` | x3E8.d1151 | digital | call → true, false |
| `XioRouting.DisableNaxAudioFollowsVideo` | x3E8.d1155 | digital | call → true, false |
| `XioRouting.EnableUsbFollowsVideo` | x3E8.d1251 | digital | call → true, false |
| `XioRouting.DisableUsbFollowsVideo` | x3E8.d1255 | digital | call → true, false |
| `XioRouting.UsbOut` | x3E8.a1051 | analog | 1058 → 1058; 7 → 7 |
| `DmNaxRouting.SecondaryAudioMode` | c12.a100 | analog | Automatic → 0; Manual → 1; Disabled → 2 |
| `DmNaxRouting.PtpClockPriority` | c12.a105 | analog | 1121 → 1121; 7 → 7 |
| `DmNaxRouting.EnableSapForce` | c12.d5 | digital | call → true, false |
| `DmNaxRouting.DisableSapForce` | c12.d10 | digital | call → true, false |
| `DmNaxRouting.DmNaxTransmit.TxCompensation` | c12.c01.a100 | analog | 1123 → 1123; 7 → 7 |
| `DmNaxRouting.DmNaxTransmit.Port` | c12.c01.a105 | analog | 1124 → 1124; 7 → 7 |
| `DmNaxRouting.DmNaxTransmit.SessionName` | c12.c01.s205 | serial | s125-test → s125-test; s125-other → s125-other |
| `DmNaxRouting.DmNaxTransmit.MulticastAddress` | c12.c01.s215 | serial | s126-test → s126-test; s126-other → s126-other |
| `DmNaxRouting.DmNaxTransmit.EnableMute` | c12.c01.d40 | digital | call → true, false |
| `DmNaxRouting.DmNaxTransmit.DisableMute` | c12.c01.d45 | digital | call → true, false |
| `DmNaxRouting.DmNaxTransmit.EnableAutomaticInitiation` | c12.c01.d20 | digital | call → true, false |
| `DmNaxRouting.DmNaxTransmit.StartStream` | c12.c01.d30 | digital | call → true, false |
| `DmNaxRouting.DmNaxReceive.Port` | c12.c21.a105 | analog | 1127 → 1127; 7 → 7 |
| `DmNaxRouting.DmNaxTransmit.DisableAutomaticInitiation` | c12.c01.d25 | digital | call → true, false |
| `DmNaxRouting.DmNaxReceive.SessionName` | c12.c21.s205 | serial | s128-test → s128-test; s128-other → s128-other |
| `DmNaxRouting.DmNaxReceive.MulticastAddress` | c12.c21.s215 | serial | s129-test → s129-test; s129-other → s129-other |
| `DmNaxRouting.DmNaxTransmit.StopStream` | c12.c01.d35 | digital | call → true, false |
| `DmNaxRouting.DmNaxReceive.EnableAutomaticInitiation` | c12.c21.d20 | digital | call → true, false |
| `DmNaxRouting.DmNaxReceive.StartStream` | c12.c21.d30 | digital | call → true, false |
| `DmNaxRouting.DmNaxReceive.StopStream` | c12.c21.d35 | digital | call → true, false |
| `DmNaxRouting.DmNaxReceive.DisableAutomaticInitiation` | c12.c21.d25 | digital | call → true, false |
| `UsbInput.Mode` | c1E.a11 | analog | Local → 0; Remote → 1 |
| `UsbInput.TransportMode` | c1E.a15 | analog | Layer2 → 0; Layer3 → 1 |
| `UsbInput.HostSelection` | c1E.a13 | analog | UsbFollowsVideo → 0; UsbC1 → 1; UsbC2 → 2 |
| `UsbInput.RemoteDeviceIpAddr` | c1E.s25 | serial | s133-test → s133-test; s133-other → s133-other |
| `UsbInput.RemoteDeviceId` | c1E.s11 | serial | s134-test → s134-test; s134-other → s134-other |
| `UsbInput.AutomaticUsbPairingEnabled` | c1E.d5 | digital | call → true, false |
| `UsbInput.MultipleUsbDeviceEnabled` | c1E.d7 | digital | call → true, false |
| `UsbInput.AutomaticUsbPairingDisabled` | c1E.d6 | digital | call → true, false |
| `UsbInput.MultipleUsbDeviceDisabled` | c1E.d8 | digital | call → true, false |
| `UsbInput.Pair` | c1E.d11 | digital | call → true, false |
| `UsbInput.RemovePairing` | c1E.d12 | digital | call → true, false |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | c1E.c01.a105 | analog | ScrollLockScrollLock → 0; CtrlF1F1 → 1; CtrlF2F2 → 2; CtrlF3F3 → 3; CtrlTabTab → 4; CtrlArrowUpArrowUp → 5; CtrlArrowDownArrowDown → 6; CtrlArrowLeftArrowLeft → 7; CtrlArrowRightArrowRight → 8; CustomKeyStroke → 9 |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | c1E.c01.a110 | analog | EnterOrEscape → 0; CtrlF1 → 1; CtrlF2 → 2; CtrlF3 → 3; CtrlTab → 4; CtrlArrowUp → 5; CtrlArrowDown → 6; CtrlArrowLeft → 7; CtrlArrowRight → 8; CustomKeyStroke → 9; EnterWithoutEscape → 10; EscapeWithoutEnter → 11 |
| `UsbInput.UsbHotKey.EnableHotKey` | c1E.c01.d5 | digital | call → true, false |
| `PreviewImage.EnablePreviewImage` | x3EB.d101 | digital | call → true, false |
| `PreviewImage.DisablePreviewImage` | x3EB.d102 | digital | call → true, false |
| `PreviewImage.PreviewImages.BaseFileName` | x3EB.c02.s51 | serial | s139-test → s139-test; s139-other → s139-other |
| `UsbInput.UsbHotKey.DisableHotKey` | c1E.c01.d10 | digital | call → true, false |
| `TestPatternGenerator.TestPatternGenerator` | c0C.a200 | analog | Off → 0; SMPTEColorBars → 1; Black → 2; White → 3; VerticalLines → 4; Grid → 5; ColorBars → 6; GreyGradiant → 7; RGBGradient → 8; FrequencyAdjust → 9 |
| `TestPatternGenerator.TestPatternResolution` | c0C.a205 | analog | Resolution3840x2160p60RGB → 0; Resolution3840x2160p60Y420 → 1; Resolution3840x2160p30RGB → 2; Resolution1920x1080p60RGB → 3; Resolution720p60RGB → 4 |
| `ComPorts[1].RTS` | c08.d1 | digital | true → true; false → false |
| `ComPorts[1].BREAK` | c08.d13 | digital | true → true; false → false |
| `ComPorts[1].SendShortBreak` | c08.d3 | digital | call → true |
| `TextProperties.Text` | c07.s1 | serial | s156-test → s156-test; s156-other → s156-other |
| `TextProperties.Enable` | c07.d1 | digital | call → true, false |
| `TextProperties.Disable` | c07.d2 | digital | call → true, false |
| `HdmiOut.VideoTimeout` | c06.a21 | analog | 1168 → 1168; 7 → 7 |
| `HdmiOut.HdcpTransmitterMode` | c06.a61 | analog | AuthenticateToHighestLevel → 0; FollowInputRequirement → 1; AlwaysAuthenticate → 2; NeverAuthenticate → 3 |
| `HdmiOut.VideoWallMode` | c06.a151 | analog | 1170 → 1170; 7 → 7 |
| `HdmiOut.VerticalBezelCompensation` | c06.a153 | analog | 1171 → 1171; 7 → 7 |
| `HdmiOut.HorizontalBezelCompensation` | c06.a152 | analog | 1172 → 1172; 7 → 7 |
| `HdmiOut.Name` | c06.s1 | serial | s173-test → s173-test; s173-other → s173-other |
| `HdmiOut.Underscan` | c06.a11 | analog | 1175 → 1175; 7 → 7 |
| `HdmiOut.Resolution` | c06.a1 | analog | Auto → 0; EDIDPreferredHdmi → 0; EDIDPreferredDmLite → 1; Resolution640x480At60Hz → 1; Resolution480i → 2; Resolution480p → 3; Resolution5120x2880pAt25Hz → 120; Resolution5120x2880pAt30Hz → 121; None → 10000 |
| `HdmiOut.VideoOutputTimeoutEnable` | c06.d8 | digital | call → true, false |
| `HdmiOut.VideoOutputTimeoutDisable` | c06.d9 | digital | call → true, false |
| `HdmiOut.VideoOutputFreezeEnable` | c06.d25 | digital | call → true, false |
| `HdmiOut.DisplayBlankEnabled` | c06.d11 | digital | call → true, false |
| `HdmiOut.DisplayBlankDisabled` | c06.d12 | digital | call → true, false |
| `HdmiOut.VideoOutputFreezeDisable` | c06.d26 | digital | call → true, false |
| `HdmiOut.BlankEnabled` | c06.d11 | digital | call → true, false |
| `HdmiOut.BlankDisabled` | c06.d12 | digital | call → true, false |
| `HdmiOut.OutputEnable` | c06.d2 | digital | call → true, false |
| `HdmiOut.OutputDisable` | c06.d3 | digital | call → true, false |
| `HdmiOut.AutomaticPowerSetting.VideoStandbyTimeout` | c06.c01.a5 | analog | 1181 → 1181; 7 → 7 |
| `HdmiOut.AutomaticPowerSetting.EnableAutomaticPowerSetting` | c06.c01.d5 | digital | call → true, false |
| `HdmiOut.AutomaticPowerSetting.DisableAutomaticPowerSetting` | c06.c01.d10 | digital | call → true, false |
| `HdmiOut.AutomaticPowerSetting.EnableVideoStandby` | c06.c01.d15 | digital | call → true, false |
| `HdmiOut.AutomaticPowerSetting.DisableVideoStandby` | c06.c01.d20 | digital | call → true, false |
| `HdmiOut.BackgroundImage.RetrievalMode` | c06.c05.a101 | analog | LocalDevice → 0; RemoteServer → 1 |
| `HdmiOut.BackgroundImage.NoVideoTimeout` | c06.c05.a201 | analog | 1183 → 1183; 7 → 7 |
| `HdmiOut.BackgroundImage.ImageDisplayMode` | c06.c05.a301 | analog | MaintainAspectRatio → 0; Stretch → 1; OneToOne → 2 |
| `HdmiOut.BackgroundImage.Enable` | c06.c05.d101 | digital | call → true, false |
| `HdmiOut.BackgroundImage.Disable` | c06.c05.d102 | digital | call → true, false |
| `HdmiOut.VideoAttributes.MaximumColorDepth` | c06.a42 | analog | Undetermined → 0; EightBitMode → 8; TenBitMode → 10; TwelveBitMode → 12 |
| `HdmiOut.VideoAttributes.AspectRatioMode` | c06.a12 | analog | MaintainAspectRatio → 0; StretchToFit → 1; PixelMapping → 2; Zoom → 3 |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | c06.a52 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `HdmiOut.StreamCec.Send` | c06.s6 | serial | s188-test → s188-test; s188-other → s188-other |
| `SourceReceive.RtspPort` | c02.a1 | analog | 1189 → 1189; 7 → 7 |
| `SourceReceive.EnableStatistics` | c02.d1 | digital | call → true, false |
| `SourceReceive.DisableStatistics` | c02.d2 | digital | call → true, false |
| `SourceReceive.ResetStatistics` | c02.d3 | digital | call → true, false |

### Frames the probe did not decode

| Property | Set | Frame | Hex |
|---|---|---|---|
| `ComPorts[1].TransmitString` | s145-test | 0x05 | `0B1200733134352D74657374` |
| `ComPorts[1].TransmitString` | s145-other | 0x05 | `0C1200733134352D6F74686572` |

### Set in the program, nothing on the wire

- `Control.BtsAudioSource`
- `Control.eArcAudioSource`
- `Control.StreamingBuffer`: Attempt to set UShortValue of NullSig
- `Control.StreamingTransportMode`: Attempt to read UShortValue of NullSig
- `Control.SessionInitiation`: Attempt to read UShortValue of NullSig
- `Control.UserName`: Attempt to set StringValue of NullSig
- `Control.Password`: Attempt to set StringValue of NullSig
- `Control.Pause`: Attempt to set BoolValue of NullSig
- `HdmiIn[1].HdcpSupportedLevel`
- `HdmiIn[1].RtspFileName`: Attempt to set StringValue of NullSig
- `HdmiIn[1].MulticastTTL`: Attempt to set UShortValue of NullSig
- `HdmiIn[1].EncryptionMode`: Attempt to set UShortValue of NullSig
- `HdmiIn[1].HdcpSupportOn`
- `HdmiIn[1].HdcpSupportOff`
- `HdmiIn[1].VideoAttributes.MaximumColorDepth`
- `HdmiIn[1].RtspSessionName`: Attempt to set StringValue of NullSig
- `HdmiIn[1].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiIn[1].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-NVX-360 IP-ID-11
- `SourceTransmit.RtpVideoPort`: Attempt to set UShortValue of NullSig
- `SourceTransmit.RtpAudioPort`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Volume`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Bass`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Treble`: Attempt to set UShortValue of NullSig
- `SourceTransmit.ScreenSelection`: Attempt to set UShortValue of NullSig
- `SourceTransmit.RtspFileName`: Attempt to set StringValue of NullSig
- `SourceTransmit.RtspSessionName`: Attempt to set StringValue of NullSig
- `SourceTransmit.Delay`: Attempt to set UShortValue of NullSig
- `SourceTransmit.EncryptionMode`: Attempt to set UShortValue of NullSig
- `SourceTransmit.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-NVX-360 IP-ID-11
- `XioRouting.DisableAutomaticRouting`
- `XioRouting.OutputName`: Attempt to set StringValue of NullSig
- `XioRouting.Input[3].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[1].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[2].Name`: Attempt to set StringValue of NullSig
- `XioRouting.EnableAutomaticRouting`
- `XioRouting.Input[4].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[6].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[7].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[8].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[9].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[5].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[10].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[11].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[13].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[12].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[14].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[15].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[16].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[17].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[18].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[19].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[20].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[22].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[23].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[24].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[21].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[25].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[26].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[27].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[28].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[29].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[30].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[31].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[32].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[33].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[34].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[35].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[36].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[37].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[38].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[39].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[40].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[41].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[42].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[43].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[44].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[45].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[47].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[46].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[48].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[50].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[49].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[51].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[52].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[55].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[54].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[56].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[57].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[58].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[59].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[61].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[60].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[53].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[62].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[63].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[64].Name`: Attempt to set StringValue of NullSig
- `DmNaxRouting.TsReferenceClockValue`: Attempt to set StringValue of NullSig
- `DmNaxRouting.DmNaxTransmit.DisableEncryption`: Attempt to set BoolValue of NullSig
- `DmNaxRouting.DmNaxTransmit.EnableEncryption`: Attempt to set BoolValue of NullSig
- `DmNaxRouting.DmNaxReceive.EnableEncryption`: Attempt to set BoolValue of NullSig
- `DmNaxRouting.DmNaxReceive.DisableEncryption`: Attempt to set BoolValue of NullSig
- `UsbInput.UsbHotKey.EnterCaptureModeCustomKey`: Invalid key stroke - specified, refer eKeyUsbScanCodeMap enum for valid key strokes.
- `UsbInput.UsbHotKey.ExitCaptureModeCustomKey`: Invalid key stroke - specified, refer eKeyUsbScanCodeMap enum for valid key strokes.
- `IROutputPorts[1].ThrowExceptionOnSendErrors`
- `IROutputPorts[1].UnloadIRDriver`: No IR Drivers Loaded
- `IROutputPorts[1].UnloadAllIRDrivers`
- `IROutputPorts[1].Release`
- `IROutputPorts[1].SendParametersToDevice`: IP-ID-11.Slot-09.Port-01 does not currently support sending of parameters
- `IROutputPorts[1].ParentDevice.SendParametersToDevice`: IP-ID-11.Slot-09 does not currently support sending of parameters
- `IROutputPorts[1].ParentDevice.ThrowExceptionOnSendErrors`
- `IROutputPorts[2].ThrowExceptionOnSendErrors`
- `IROutputPorts[2].UnloadAllIRDrivers`
- `IROutputPorts[2].UnloadIRDriver`: No IR Drivers Loaded
- `IROutputPorts[2].Release`
- `IROutputPorts[2].SendParametersToDevice`: IP-ID-11.Slot-09.Port-02 does not currently support sending of parameters
- `ComPorts[1].EnableFeedback`: Specified method is not supported.
- `ComPorts[1].ThrowExceptionOnSendErrors`
- `ComPorts[1].SendParametersToDevice`: IP-ID-11.Slot-08.COM-01 does not currently support sending of parameters
- `ComPorts[1].ParentDevice.ThrowExceptionOnSendErrors`
- `ComPorts[1].ParentDevice.SendParametersToDevice`: IP-ID-11.Slot-08 does not currently support sending of parameters
- `TextProperties.FontDecoration`: Attempt to set UShortValue of NullSig
- `TextProperties.FontFace`: Attempt to set UShortValue of NullSig
- `TextProperties.FontSize`: Attempt to set UShortValue of NullSig
- `TextProperties.ScrollRate`: Attempt to set UShortValue of NullSig
- `TextProperties.FontColor`: Attempt to set StringValue of NullSig
- `TextProperties.BackgroundColor`: Attempt to set StringValue of NullSig
- `TextProperties.FontColorStandard`: Attempt to read UShortValue of NullSig
- `TextProperties.BackgroundColorStandard`: Attempt to read UShortValue of NullSig
- `TextProperties.FontColorTransparency`: Attempt to set UShortValue of NullSig
- `TextProperties.BackgroundTransparency`: Attempt to set UShortValue of NullSig
- `TextProperties.BackgroundColorCustom`: Attempt to set StringValue of NullSig
- `TextProperties.FontColorCustom`: Attempt to set StringValue of NullSig
- `TextProperties.Location`: Attempt to read UShortValue of NullSig
- `TextProperties.YPosition`: Attempt to set UShortValue of NullSig
- `TextProperties.XPosition`: Attempt to set UShortValue of NullSig
- `TextProperties.Transparency`: Attempt to set UShortValue of NullSig
- `TextProperties.DropShadowEnable`
- `TextProperties.ScrollEnable`
- `TextProperties.ScrollDisable`
- `TextProperties.DropShadowDisable`
- `HdmiOut.HdcpMode`: Object reference not set to an instance of an object.
- `HdmiOut.RtspFileName`: Attempt to set StringValue of NullSig
- `HdmiOut.RtspSessionName`: Attempt to set StringValue of NullSig
- `HdmiOut.MulticastTTL`: Attempt to set UShortValue of NullSig
- `HdmiOut.EncryptionMode`: Attempt to set UShortValue of NullSig
- `HdmiOut.ForceHdcpEnable`
- `HdmiOut.ForceHdcpDisable`
- `HdmiOut.HdcpSupportOn`
- `HdmiOut.HdcpSupportOff`
- `SourceReceive.RtpAudioPort`: Attempt to set UShortValue of NullSig
- `SourceReceive.RtpVideoPort`: Attempt to set UShortValue of NullSig
- `SourceReceive.TsPort`: Attempt to set UShortValue of NullSig
- `SourceReceive.StreamBitrate`: Attempt to set UShortValue of NullSig
- `SourceReceive.Volume`: Attempt to set UShortValue of NullSig
- `SourceReceive.Bass`: Attempt to set UShortValue of NullSig
- `SourceReceive.Treble`: Attempt to set UShortValue of NullSig
- `SourceReceive.Delay`: Attempt to set UShortValue of NullSig
- `SourceReceive.StreamType`: Attempt to set UShortValue of NullSig
- `SourceReceive.BitrateType`: Attempt to set UShortValue of NullSig
- `SourceReceive.ScreenSelection`: Attempt to set UShortValue of NullSig
- `SourceReceive.RtspFileName`: Attempt to set StringValue of NullSig
- `SourceReceive.RtspSessionName`: Attempt to set StringValue of NullSig
- `SourceReceive.MulticastTTL`: Attempt to set UShortValue of NullSig
- `SourceReceive.EncryptionMode`: Attempt to set UShortValue of NullSig
- `SourceReceive.EnableAdaptiveBitrateMode`: Attempt to set BoolValue of NullSig
- `SourceReceive.DisbleAdaptiveBitrateMode`: Attempt to set BoolValue of NullSig
- `SourceReceive.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-NVX-360 IP-ID-11

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `Control.StartFeedback` |
| d2 | digital | `Control.StopFeedback` |
| d4 | digital | `Control.DeviceReadyFeedback` |
| d5 | digital | `Control.ProcessingFeedback` |
| d6 | digital | `Control.AudioMutedFeedback` |
| d7 | digital | `Control.AudioUnmutedFeedback` |
| d10 | digital | `Control.EnableAutomaticInitiationFeedback` |
| d11 | digital | `Control.DisableAutomaticInitiationFeedback` |
| d12 | digital | `Control.RebootRequiredFeedback` |
| d51 | digital | `Control.EnableAutomaticInputRoutingFeedback` |
| d52 | digital | `Control.DisableAutomaticInputRoutingFeedback` |
| d101 | digital | `Control.EnableLedsFeedback` |
| d102 | digital | `Control.DisableLedsFeedback` |
| a1 | analog | `Control.DeviceModeFeedback` |
| a10 | analog | `Control.StatusFeedback` |
| a51 | analog | `Control.VideoSourceFeedback` |
| a52 | analog | `Control.ActiveVideoSourceFeedback` |
| a55 | analog | `Control.StillImageDetectionFeedback` |
| a61 | analog | `Control.AudioSourceFeedback` |
| a62 | analog | `Control.ActiveAudioSourceFeedback` |
| a63 | analog | `Control.DanteAudioSourceFeedback` |
| a64 | analog | `Control.ActiveDanteAudioSourceFeedback` |
| a65 | analog | `Control.DmNaxAudioSourceFeedback` |
| a66 | analog | `Control.ActiveDmNaxAudioSourceFeedback` |
| a100 | analog | `Control.DspSourceSelectFeedback` |
| a101 | analog | `Control.AnalogAudioOutputVolumeFeedback` |
| a102 | analog | `Control.AudioDelayFeedback` |
| a106 | analog | `HdmiOut.Resolution` |
| a201 | analog | `Control.UsbModeFeedback` |
| a202 | analog | `Control.UsbStatusFeedback` |
| a210 | analog | `Control.FanControlFeedback` |
| a211 | analog | `Control.FanStatusFeedback` |
| a215 | analog | `Control.PointToPointModeFeedback` |
| a216 | analog | `Control.PointToPointStatusFeedback` |
| s1 | serial | `Control.ServerUrlFeedback` |
| s2 | serial | `Control.StatusTextFeedback` |
| s4 | serial | `Control.MulticastAddressFeedback` |
| s50 | serial | `Control.ChassisSerialNumberFeedback` |
| s51 | serial | `Control.CardSlotInfoFeedback` |
| s101 | serial | `Control.NameFeedback` |
| s102 | serial | `Control.DanteAes67NameFeedback` |
| c01.d1 | digital | `SourceTransmit.StatisticsEnableFeedback` |
| c01.d2 | digital | `SourceTransmit.StatisticsDisableFeedback` |
| c01.d151 | digital | `SourceTransmit.AdaptiveBitrateModeEnabledFeedback` |
| c01.d155 | digital | `SourceTransmit.AdaptiveBitrateModeDisabledFeedback` |
| c01.a1 | analog | `SourceTransmit.RtspPortFeedback` |
| c01.a4 | analog | `SourceTransmit.TsPortFeedback` |
| c01.a5 | analog | `SourceTransmit.VideoAttributes.HorizontalResolutionFeedback` |
| c01.a6 | analog | `SourceTransmit.VideoAttributes.VerticalResolutionFeedback` |
| c01.a7 | analog | `SourceTransmit.VideoAttributes.FramesPerSecondFeedback` |
| c01.a8 | analog | `SourceTransmit.VideoAttributes.AspectRatioFeedback` |
| c01.a9 | analog | `SourceTransmit.AudioFormatFeedback` |
| c01.a10 | analog | `SourceTransmit.AudioChannelsFeedback` |
| c01.a11 | analog | `SourceTransmit.StreamBitrateFeedback` |
| c01.a12 | analog | `SourceTransmit.MulticastTTLFeedback` |
| c01.a20 | analog | `SourceTransmit.ActiveStreamBitrateFeedback` |
| c01.a104 | analog | `SourceTransmit.StreamTypeFeedback` |
| c01.a105 | analog | `SourceTransmit.BitrateTypeFeedback` |
| c01.s1 | serial | `SourceTransmit.StatisticsNumberOfVideoPacketsTransmittedFeedback` |
| c01.s2 | serial | `SourceTransmit.StatisticsNumberOfVideoPacketsDroppedFeedback` |
| c02.d1 | digital | `SourceReceive.StatisticsEnableFeedback` |
| c02.d2 | digital | `SourceReceive.StatisticsDisableFeedback` |
| c02.a1 | analog | `SourceReceive.RtspPortFeedback` |
| c02.a4 | analog | `SourceReceive.TsPortFeedback` |
| c02.a5 | analog | `SourceReceive.VideoAttributes.HorizontalResolutionFeedback` |
| c02.a6 | analog | `SourceReceive.VideoAttributes.VerticalResolutionFeedback` |
| c02.a7 | analog | `SourceReceive.VideoAttributes.FramesPerSecondFeedback` |
| c02.a8 | analog | `SourceReceive.VideoAttributes.AspectRatioFeedback` |
| c02.a9 | analog | `SourceReceive.AudioFormatFeedback` |
| c02.a10 | analog | `SourceReceive.AudioChannelsFeedback` |
| c02.a11 | analog | `SourceReceive.StreamBitrateFeedback` |
| c02.a20 | analog | `SourceReceive.ActiveStreamBitrateFeedback` |
| c02.s1 | serial | `SourceReceive.StatisticsNumberOfVideoPacketsReceivedFeedback` |
| c02.s2 | serial | `SourceReceive.StatisticsNumberOfVideoPacketsDroppedFeedback` |
| c04.d1 | digital | `HdmiIn[1].SyncDetectedFeedback` |
| c04.d2 | digital | `HdmiIn[1].VideoAttributes.InterlacedFeedback` |
| c04.d3 | digital | `HdmiIn[1].VideoAttributes.HdcpActiveFeedback` |
| c04.d6 | digital | `HdmiIn[1].StreamCec.ErrorFeedback` |
| c04.a1 | analog | `HdmiIn[1].VideoAttributes.HorizontalResolutionFeedback` |
| c04.a2 | analog | `HdmiIn[1].VideoAttributes.VerticalResolutionFeedback` |
| c04.a3 | analog | `HdmiIn[1].VideoAttributes.FramesPerSecondFeedback` |
| c04.a4 | analog | `HdmiIn[1].VideoAttributes.AspectRatioFeedback` |
| c04.a6 | analog | `HdmiIn[1].AudioChannelsFeedback` |
| c04.a7 | analog | `HdmiIn[1].VideoAttributes.HdcpStateFeedback` |
| c04.a8 | analog | `HdmiIn[1].HdcpCapabilityFeedback` |
| c04.a9 | analog | `HdmiIn[1].VideoAttributes.Stream3DStatusFeedback` |
| c04.a10 | analog | `HdmiIn[1].VideoAttributes.DeepColorFeedback` |
| c04.a11 | analog | `HdmiIn[1].VideoAttributes.ColorSpaceFeedback` |
| c04.s1 | serial | `HdmiIn[1].NameFeedback` |
| c04.s3 | serial | `HdmiIn[1].StreamCec.Received` |
| c06.d1 | digital | `HdmiOut.HotplugDetectedFeedback` |
| c06.d2 | digital | `HdmiOut.OutputEnabledFeedback` |
| c06.d3 | digital | `HdmiOut.OutputDisabledFeedback` |
| c06.d4 | digital | `HdmiOut.TransmittingFeedback` |
| c06.d5 | digital | `HdmiOut.VideoAttributes.InterlacedFeedback` |
| c06.d6 | digital | `HdmiOut.DisabledByHdcpFeedback` |
| c06.d8 | digital | `HdmiOut.VideoOutputTimeoutEnabledFeedback` |
| c06.d9 | digital | `HdmiOut.VideoOutputTimeoutDisabledFeedback` |
| c06.d10 | digital | `HdmiOut.StreamCec.ErrorFeedback` |
| c06.d11 | digital | `HdmiOut.DisplayBlankEnabledFeedback`, `HdmiOut.BlankEnabledFeedback` |
| c06.d12 | digital | `HdmiOut.DisplayBlankDisabledFeedback`, `HdmiOut.BlankDisabledFeedback` |
| c06.d25 | digital | `HdmiOut.VideoOutputFreezeEnabledFeedback` |
| c06.d26 | digital | `HdmiOut.VideoOutputFreezeDisabledFeedback` |
| c06.a1 | analog | `HdmiOut.ResolutionFeedback` |
| c06.a11 | analog | `HdmiOut.UnderscanFeedback` |
| c06.a12 | analog | `HdmiOut.VideoAttributes.AspectRatioModeFeedback` |
| c06.a21 | analog | `HdmiOut.VideoTimeoutFeedback` |
| c06.a31 | analog | `HdmiOut.VideoAttributes.HorizontalResolutionFeedback` |
| c06.a32 | analog | `HdmiOut.VideoAttributes.VerticalResolutionFeedback` |
| c06.a33 | analog | `HdmiOut.VideoAttributes.FramesPerSecondFeedback` |
| c06.a34 | analog | `HdmiOut.VideoAttributes.AspectRatioFeedback` |
| c06.a41 | analog | `HdmiOut.VideoAttributes.DeepColorFeedback` |
| c06.a42 | analog | `HdmiOut.VideoAttributes.MaximumColorDepthFeedback` |
| c06.a51 | analog | `HdmiOut.VideoAttributes.ColorSpaceFeedback` |
| c06.a52 | analog | `HdmiOut.VideoAttributes.ColorSpaceModeFeedback` |
| c06.a61 | analog | `HdmiOut.HdcpTransmitterModeFeedback` |
| c06.a71 | analog | `HdmiOut.VideoAttributes.HdcpStateFeedback` |
| c06.a81 | analog | `HdmiOut.AudioFormatFeedback` |
| c06.a82 | analog | `HdmiOut.AudioChannelsFeedback` |
| c06.a151 | analog | `HdmiOut.VideoWallModeFeedback` |
| c06.a152 | analog | `HdmiOut.HorizontalBezelCompensationFeedback` |
| c06.a153 | analog | `HdmiOut.VerticalBezelCompensationFeedback` |
| c06.a170 | analog | `HdmiOut.HdrTypeFeedback` |
| c06.s1 | serial | `HdmiOut.NameFeedback` |
| c06.s2 | serial | `HdmiOut.ConnectedDevice.Manufacturer` |
| c06.s3 | serial | `HdmiOut.ConnectedDevice.Name` |
| c06.s4 | serial | `HdmiOut.ConnectedDevice.PreferredTiming` |
| c06.s5 | serial | `HdmiOut.ConnectedDevice.SerialNumber` |
| c06.s7 | serial | `HdmiOut.StreamCec.Received` |
| c06.c01.d5 | digital | `HdmiOut.AutomaticPowerSetting.AutomaticPowerSettingEnabledFeedback` |
| c06.c01.d10 | digital | `HdmiOut.AutomaticPowerSetting.AutomaticPowerSettingDisabledFeedback` |
| c06.c01.d15 | digital | `HdmiOut.AutomaticPowerSetting.VideoStandbyEnabledFeedback` |
| c06.c01.d20 | digital | `HdmiOut.AutomaticPowerSetting.VideoStandbyDisabledFeedback` |
| c06.c01.a5 | analog | `HdmiOut.AutomaticPowerSetting.VideoStandbyTimeoutFeedback` |
| c06.c05.d101 | digital | `HdmiOut.BackgroundImage.EnabledFeedback` |
| c06.c05.d102 | digital | `HdmiOut.BackgroundImage.DisabledFeedback` |
| c06.c05.a101 | analog | `HdmiOut.BackgroundImage.RetrievalModeFeedback` |
| c06.c05.a201 | analog | `HdmiOut.BackgroundImage.NoVideoTimeoutFeedback` |
| c06.c05.a301 | analog | `HdmiOut.BackgroundImage.ImageDisplayModeFeedback` |
| c07.d1 | digital | `TextProperties.EnableFeedback` |
| c07.d2 | digital | `TextProperties.DisableFeedback` |
| c07.s1 | serial | `TextProperties.TextFeedback` |
| c08.d1 | digital | `ComPorts[1].CTS` |
| c08.d103 | digital | `ComPorts[1].Present` |
| c08.a102 | analog | `ComPorts[1].DataBits` |
| c08.a104 | analog | `ComPorts[1].StopBits` |
| c08.a105 | analog | `ComPorts[1].Protocol` |
| c08.a106 | analog | `ComPorts[1].HwHandShake` |
| c08.a107 | analog | `ComPorts[1].SwHandShake` |
| c08.s1 | serial | `ComPorts[1].RcvdString` |
| c0C.a200 | analog | `TestPatternGenerator.TestPatternGeneratorFeedback` |
| c0C.a205 | analog | `TestPatternGenerator.TestPatternResolutionFeedback` |
| c0F.d1 | digital | `Network.LanLinkStatusFeedback[1]` |
| c0F.d2 | digital | `Network.LanLinkStatusFeedback[2]` |
| c0F.d3 | digital | `Network.LanLinkStatusFeedback[3]` |
| c0F.d4 | digital | `Network.LanLinkStatusFeedback[4]` |
| c0F.d10 | digital | `Network.EnableDhcpFeedback` |
| c0F.d11 | digital | `Network.DisableDhcpFeedback` |
| c0F.a100 | analog | `Network.DiscoveryTtlFeedback` |
| c0F.s1 | serial | `Network.HostNameFeedback` |
| c0F.s2 | serial | `Network.IpAddressFeedback` |
| c0F.s3 | serial | `Network.SubnetMaskFeedback` |
| c0F.s4 | serial | `Network.DefaultRouterFeedback` |
| c0F.s5 | serial | `Network.DomainNameFeedback` |
| c0F.s6 | serial | `Network.DomainNameServerFeedback[1]` |
| c0F.s7 | serial | `Network.DomainNameServerFeedback[2]` |
| c0F.s21 | serial | `Network.LldpPort[1].SystemNameFeedback` |
| c0F.s22 | serial | `Network.LldpPort[1].SystemNameDescriptionFeedback` |
| c0F.s23 | serial | `Network.LldpPort[1].PortNameFeedback` |
| c0F.s24 | serial | `Network.LldpPort[1].PortNameDescriptionFeedback` |
| c0F.s25 | serial | `Network.LldpPort[1].VlanNameFeedback` |
| c0F.s26 | serial | `Network.LldpPort[1].IpManagementAddressFeedback` |
| c0F.s41 | serial | `Network.LldpPort[2].SystemNameFeedback` |
| c0F.s42 | serial | `Network.LldpPort[2].SystemNameDescriptionFeedback` |
| c0F.s43 | serial | `Network.LldpPort[2].PortNameFeedback` |
| c0F.s44 | serial | `Network.LldpPort[2].PortNameDescriptionFeedback` |
| c0F.s45 | serial | `Network.LldpPort[2].VlanNameFeedback` |
| c0F.s46 | serial | `Network.LldpPort[2].IpManagementAddressFeedback` |
| c0F.s61 | serial | `Network.LldpPort[3].SystemNameFeedback` |
| c0F.s62 | serial | `Network.LldpPort[3].SystemNameDescriptionFeedback` |
| c0F.s63 | serial | `Network.LldpPort[3].PortNameFeedback` |
| c0F.s64 | serial | `Network.LldpPort[3].PortNameDescriptionFeedback` |
| c0F.s65 | serial | `Network.LldpPort[3].VlanNameFeedback` |
| c0F.s66 | serial | `Network.LldpPort[3].IpManagementAddressFeedback` |
| c0F.s81 | serial | `Network.LldpPort[4].SystemNameFeedback` |
| c0F.s82 | serial | `Network.LldpPort[4].SystemNameDescriptionFeedback` |
| c0F.s83 | serial | `Network.LldpPort[4].PortNameFeedback` |
| c0F.s84 | serial | `Network.LldpPort[4].PortNameDescriptionFeedback` |
| c0F.s85 | serial | `Network.LldpPort[4].VlanNameFeedback` |
| c0F.s86 | serial | `Network.LldpPort[4].IpManagementAddressFeedback` |
| c12.d5 | digital | `DmNaxRouting.SapForceEnabledFeedback` |
| c12.d10 | digital | `DmNaxRouting.SapForceDiabledFeedback`, `DmNaxRouting.SapForceDisabledFeedback` |
| c12.d21 | digital | `DmNaxRouting.PtpClockMasterFeedback` |
| c12.d25 | digital | `DmNaxRouting.TxEnabledFeedback` |
| c12.d30 | digital | `DmNaxRouting.RxEnabledFeedback` |
| c12.a100 | analog | `DmNaxRouting.SecondaryAudioModeFeedback` |
| c12.a105 | analog | `DmNaxRouting.PtpClockPriorityFeedback` |
| c12.c01.d20 | digital | `DmNaxRouting.DmNaxTransmit.AutomaticInitiationEnabledFeedback` |
| c12.c01.d25 | digital | `DmNaxRouting.DmNaxTransmit.AutomaticInitiationDisabledFeedback` |
| c12.c01.d40 | digital | `DmNaxRouting.DmNaxTransmit.MuteEnabledFeedback` |
| c12.c01.d45 | digital | `DmNaxRouting.DmNaxTransmit.MuteDisabledFeedback` |
| c12.c01.a100 | analog | `DmNaxRouting.DmNaxTransmit.TxCompensationFeedback` |
| c12.c01.a105 | analog | `DmNaxRouting.DmNaxTransmit.PortFeedback` |
| c12.c01.a110 | analog | `DmNaxRouting.DmNaxTransmit.EncodingSampleRateFeedback` |
| c12.c01.a115 | analog | `DmNaxRouting.DmNaxTransmit.EncodingFormatFeedback` |
| c12.c01.a120 | analog | `DmNaxRouting.DmNaxTransmit.BitrateFeedback` |
| c12.c01.a125 | analog | `DmNaxRouting.DmNaxTransmit.ChannelsFeedback` |
| c12.c01.a130 | analog | `DmNaxRouting.DmNaxTransmit.StreamStatusFeedback` |
| c12.c01.s205 | serial | `DmNaxRouting.DmNaxTransmit.SessionNameFeedback` |
| c12.c01.s210 | serial | `DmNaxRouting.DmNaxTransmit.SessionIdFeedback` |
| c12.c01.s215 | serial | `DmNaxRouting.DmNaxTransmit.MulticastAddressFeedback` |
| c12.c21.d20 | digital | `DmNaxRouting.DmNaxReceive.AutomaticInitiationEnabledFeedback` |
| c12.c21.d25 | digital | `DmNaxRouting.DmNaxReceive.AutomaticInitiationDisabledFeedback` |
| c12.c21.a105 | analog | `DmNaxRouting.DmNaxReceive.PortFeedback` |
| c12.c21.a110 | analog | `DmNaxRouting.DmNaxReceive.EncodingSampleRateFeedback` |
| c12.c21.a115 | analog | `DmNaxRouting.DmNaxReceive.EncodingFormatFeedback` |
| c12.c21.a120 | analog | `DmNaxRouting.DmNaxReceive.BitrateFeedback` |
| c12.c21.a125 | analog | `DmNaxRouting.DmNaxReceive.ChannelsFeedback` |
| c12.c21.a130 | analog | `DmNaxRouting.DmNaxReceive.StreamStatusFeedback` |
| c12.c21.s205 | serial | `DmNaxRouting.DmNaxReceive.SessionNameFeedback` |
| c12.c21.s215 | serial | `DmNaxRouting.DmNaxReceive.MulticastAddressFeedback` |
| c1E.d5 | digital | `UsbInput.AutomaticUsbPairingEnabledFeedback` |
| c1E.d6 | digital | `UsbInput.AutomaticUsbPairingDisabledFeedback` |
| c1E.d7 | digital | `UsbInput.MultipleUsbDeviceEnabledFeedback` |
| c1E.d8 | digital | `UsbInput.MultipleUsbDeviceDisabledFeedback` |
| c1E.d13 | digital | `UsbInput.PairFeedback[1]` |
| c1E.d14 | digital | `UsbInput.PairFeedback[2]` |
| c1E.d15 | digital | `UsbInput.PairFeedback[3]` |
| c1E.d16 | digital | `UsbInput.PairFeedback[4]` |
| c1E.d17 | digital | `UsbInput.PairFeedback[5]` |
| c1E.d18 | digital | `UsbInput.PairFeedback[6]` |
| c1E.d19 | digital | `UsbInput.PairFeedback[7]` |
| c1E.a11 | analog | `UsbInput.ModeFeedback` |
| c1E.a12 | analog | `UsbInput.StatusFeedback` |
| c1E.a13 | analog | `UsbInput.HostSelectionFeedback` |
| c1E.a15 | analog | `UsbInput.TransportModeFeedback` |
| c1E.s11 | serial | `UsbInput.RemoteDeviceIdFeedback`, `UsbInput.RemoteDeviceIdFeedbacks[1]` |
| c1E.s12 | serial | `UsbInput.LocalDeviceIdFeedback` |
| c1E.s15 | serial | `UsbInput.RemoteDeviceIdFeedbacks[2]` |
| c1E.s16 | serial | `UsbInput.RemoteDeviceIdFeedbacks[3]` |
| c1E.s17 | serial | `UsbInput.RemoteDeviceIdFeedbacks[4]` |
| c1E.s18 | serial | `UsbInput.RemoteDeviceIdFeedbacks[5]` |
| c1E.s19 | serial | `UsbInput.RemoteDeviceIdFeedbacks[6]` |
| c1E.s20 | serial | `UsbInput.RemoteDeviceIdFeedbacks[7]` |
| c1E.s25 | serial | `UsbInput.RemoteDeviceIpAddrFeedback` |
| c1E.s26 | serial | `UsbInput.LocalDeviceIpAddrFeedback` |
| c1E.c01.d5 | digital | `UsbInput.UsbHotKey.UsbHotKeyEnabledFeedback` |
| c1E.c01.d10 | digital | `UsbInput.UsbHotKey.UsbHotKeyDisabledFeedback` |
| c1E.c01.d20 | digital | `UsbInput.UsbHotKey.CaptureModeFeedback` |
| c1E.c01.d25 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[1]` |
| c1E.c01.d30 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[2]` |
| c1E.c01.d35 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[3]` |
| c1E.c01.d40 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[4]` |
| c1E.c01.d45 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[5]` |
| c1E.c01.d50 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[6]` |
| c1E.c01.d55 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[7]` |
| c1E.c01.d60 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[8]` |
| c1E.c01.d65 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[9]` |
| c1E.c01.d70 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[10]` |
| c1E.c01.a105 | analog | `UsbInput.UsbHotKey.EnterCaptureModeKeyFeedback` |
| c1E.c01.a110 | analog | `UsbInput.UsbHotKey.ExitCaptureModeKeyFeedback` |
| x3E8.d51 | digital | `XioRouting.Input[1].VideoDetectedFeedback` |
| x3E8.d52 | digital | `XioRouting.Input[2].VideoDetectedFeedback` |
| x3E8.d53 | digital | `XioRouting.Input[3].VideoDetectedFeedback` |
| x3E8.d54 | digital | `XioRouting.Input[4].VideoDetectedFeedback` |
| x3E8.d55 | digital | `XioRouting.Input[5].VideoDetectedFeedback` |
| x3E8.d56 | digital | `XioRouting.Input[6].VideoDetectedFeedback` |
| x3E8.d57 | digital | `XioRouting.Input[7].VideoDetectedFeedback` |
| x3E8.d58 | digital | `XioRouting.Input[8].VideoDetectedFeedback` |
| x3E8.d59 | digital | `XioRouting.Input[9].VideoDetectedFeedback` |
| x3E8.d60 | digital | `XioRouting.Input[10].VideoDetectedFeedback` |
| x3E8.d61 | digital | `XioRouting.Input[11].VideoDetectedFeedback` |
| x3E8.d62 | digital | `XioRouting.Input[12].VideoDetectedFeedback` |
| x3E8.d63 | digital | `XioRouting.Input[13].VideoDetectedFeedback` |
| x3E8.d64 | digital | `XioRouting.Input[14].VideoDetectedFeedback` |
| x3E8.d65 | digital | `XioRouting.Input[15].VideoDetectedFeedback` |
| x3E8.d66 | digital | `XioRouting.Input[16].VideoDetectedFeedback` |
| x3E8.d67 | digital | `XioRouting.Input[17].VideoDetectedFeedback` |
| x3E8.d68 | digital | `XioRouting.Input[18].VideoDetectedFeedback` |
| x3E8.d69 | digital | `XioRouting.Input[19].VideoDetectedFeedback` |
| x3E8.d70 | digital | `XioRouting.Input[20].VideoDetectedFeedback` |
| x3E8.d71 | digital | `XioRouting.Input[21].VideoDetectedFeedback` |
| x3E8.d72 | digital | `XioRouting.Input[22].VideoDetectedFeedback` |
| x3E8.d73 | digital | `XioRouting.Input[23].VideoDetectedFeedback` |
| x3E8.d74 | digital | `XioRouting.Input[24].VideoDetectedFeedback` |
| x3E8.d75 | digital | `XioRouting.Input[25].VideoDetectedFeedback` |
| x3E8.d76 | digital | `XioRouting.Input[26].VideoDetectedFeedback` |
| x3E8.d77 | digital | `XioRouting.Input[27].VideoDetectedFeedback` |
| x3E8.d78 | digital | `XioRouting.Input[28].VideoDetectedFeedback` |
| x3E8.d79 | digital | `XioRouting.Input[29].VideoDetectedFeedback` |
| x3E8.d80 | digital | `XioRouting.Input[30].VideoDetectedFeedback` |
| x3E8.d81 | digital | `XioRouting.Input[31].VideoDetectedFeedback` |
| x3E8.d82 | digital | `XioRouting.Input[32].VideoDetectedFeedback` |
| x3E8.d83 | digital | `XioRouting.Input[33].VideoDetectedFeedback` |
| x3E8.d84 | digital | `XioRouting.Input[34].VideoDetectedFeedback` |
| x3E8.d85 | digital | `XioRouting.Input[35].VideoDetectedFeedback` |
| x3E8.d86 | digital | `XioRouting.Input[36].VideoDetectedFeedback` |
| x3E8.d87 | digital | `XioRouting.Input[37].VideoDetectedFeedback` |
| x3E8.d88 | digital | `XioRouting.Input[38].VideoDetectedFeedback` |
| x3E8.d89 | digital | `XioRouting.Input[39].VideoDetectedFeedback` |
| x3E8.d90 | digital | `XioRouting.Input[40].VideoDetectedFeedback` |
| x3E8.d91 | digital | `XioRouting.Input[41].VideoDetectedFeedback` |
| x3E8.d92 | digital | `XioRouting.Input[42].VideoDetectedFeedback` |
| x3E8.d93 | digital | `XioRouting.Input[43].VideoDetectedFeedback` |
| x3E8.d94 | digital | `XioRouting.Input[44].VideoDetectedFeedback` |
| x3E8.d95 | digital | `XioRouting.Input[45].VideoDetectedFeedback` |
| x3E8.d96 | digital | `XioRouting.Input[46].VideoDetectedFeedback` |
| x3E8.d97 | digital | `XioRouting.Input[47].VideoDetectedFeedback` |
| x3E8.d98 | digital | `XioRouting.Input[48].VideoDetectedFeedback` |
| x3E8.d99 | digital | `XioRouting.Input[49].VideoDetectedFeedback` |
| x3E8.d100 | digital | `XioRouting.Input[50].VideoDetectedFeedback` |
| x3E8.d101 | digital | `XioRouting.Input[51].VideoDetectedFeedback` |
| x3E8.d102 | digital | `XioRouting.Input[52].VideoDetectedFeedback` |
| x3E8.d103 | digital | `XioRouting.Input[53].VideoDetectedFeedback` |
| x3E8.d104 | digital | `XioRouting.Input[54].VideoDetectedFeedback` |
| x3E8.d105 | digital | `XioRouting.Input[55].VideoDetectedFeedback` |
| x3E8.d106 | digital | `XioRouting.Input[56].VideoDetectedFeedback` |
| x3E8.d107 | digital | `XioRouting.Input[57].VideoDetectedFeedback` |
| x3E8.d108 | digital | `XioRouting.Input[58].VideoDetectedFeedback` |
| x3E8.d109 | digital | `XioRouting.Input[59].VideoDetectedFeedback` |
| x3E8.d110 | digital | `XioRouting.Input[60].VideoDetectedFeedback` |
| x3E8.d111 | digital | `XioRouting.Input[61].VideoDetectedFeedback` |
| x3E8.d112 | digital | `XioRouting.Input[62].VideoDetectedFeedback` |
| x3E8.d113 | digital | `XioRouting.Input[63].VideoDetectedFeedback` |
| x3E8.d114 | digital | `XioRouting.Input[64].VideoDetectedFeedback` |
| x3E8.d1151 | digital | `XioRouting.AudioFollowsVideoFeedback`, `XioRouting.NaxAudioFollowsVideoEnabledFeedback` |
| x3E8.d1155 | digital | `XioRouting.NaxAudioFollowsVideoDisabledFeedback` |
| x3E8.d1251 | digital | `XioRouting.UsbFollowsVideoEnabledFeedback` |
| x3E8.d1255 | digital | `XioRouting.UsbFollowsVideoDisabledFeedback` |
| x3E8.a51 | analog | `XioRouting.VideoOutFeedback` |
| x3E8.a551 | analog | `XioRouting.AudioOutFeedback` |
| x3E8.a1051 | analog | `XioRouting.UsbOutFeedback` |
| x3E8.s51 | serial | `XioRouting.Input[1].NameFeedback`, `XioRouting.InputNameFeedbacks[1]` |
| x3E8.s52 | serial | `XioRouting.InputNameFeedbacks[2]`, `XioRouting.Input[2].NameFeedback` |
| x3E8.s53 | serial | `XioRouting.InputNameFeedbacks[3]`, `XioRouting.Input[3].NameFeedback` |
| x3E8.s54 | serial | `XioRouting.InputNameFeedbacks[4]`, `XioRouting.Input[4].NameFeedback` |
| x3E8.s55 | serial | `XioRouting.InputNameFeedbacks[5]`, `XioRouting.Input[5].NameFeedback` |
| x3E8.s56 | serial | `XioRouting.InputNameFeedbacks[6]`, `XioRouting.Input[6].NameFeedback` |
| x3E8.s57 | serial | `XioRouting.InputNameFeedbacks[7]`, `XioRouting.Input[7].NameFeedback` |
| x3E8.s58 | serial | `XioRouting.InputNameFeedbacks[8]`, `XioRouting.Input[8].NameFeedback` |
| x3E8.s59 | serial | `XioRouting.InputNameFeedbacks[9]`, `XioRouting.Input[9].NameFeedback` |
| x3E8.s60 | serial | `XioRouting.InputNameFeedbacks[10]`, `XioRouting.Input[10].NameFeedback` |
| x3E8.s61 | serial | `XioRouting.InputNameFeedbacks[11]`, `XioRouting.Input[11].NameFeedback` |
| x3E8.s62 | serial | `XioRouting.InputNameFeedbacks[12]`, `XioRouting.Input[12].NameFeedback` |
| x3E8.s63 | serial | `XioRouting.InputNameFeedbacks[13]`, `XioRouting.Input[13].NameFeedback` |
| x3E8.s64 | serial | `XioRouting.InputNameFeedbacks[14]`, `XioRouting.Input[14].NameFeedback` |
| x3E8.s65 | serial | `XioRouting.InputNameFeedbacks[15]` |
| x3E8.s66 | serial | `XioRouting.InputNameFeedbacks[16]`, `XioRouting.Input[16].NameFeedback` |
| x3E8.s67 | serial | `XioRouting.InputNameFeedbacks[17]`, `XioRouting.Input[17].NameFeedback` |
| x3E8.s68 | serial | `XioRouting.Input[18].NameFeedback`, `XioRouting.InputNameFeedbacks[18]` |
| x3E8.s69 | serial | `XioRouting.InputNameFeedbacks[19]`, `XioRouting.Input[19].NameFeedback` |
| x3E8.s70 | serial | `XioRouting.InputNameFeedbacks[20]`, `XioRouting.Input[20].NameFeedback` |
| x3E8.s71 | serial | `XioRouting.InputNameFeedbacks[21]`, `XioRouting.Input[21].NameFeedback` |
| x3E8.s72 | serial | `XioRouting.InputNameFeedbacks[22]`, `XioRouting.Input[22].NameFeedback` |
| x3E8.s73 | serial | `XioRouting.Input[23].NameFeedback`, `XioRouting.InputNameFeedbacks[23]` |
| x3E8.s74 | serial | `XioRouting.InputNameFeedbacks[24]`, `XioRouting.Input[24].NameFeedback` |
| x3E8.s75 | serial | `XioRouting.InputNameFeedbacks[25]`, `XioRouting.Input[25].NameFeedback` |
| x3E8.s76 | serial | `XioRouting.InputNameFeedbacks[26]`, `XioRouting.Input[26].NameFeedback` |
| x3E8.s77 | serial | `XioRouting.InputNameFeedbacks[27]`, `XioRouting.Input[27].NameFeedback` |
| x3E8.s78 | serial | `XioRouting.InputNameFeedbacks[28]`, `XioRouting.Input[28].NameFeedback` |
| x3E8.s79 | serial | `XioRouting.Input[29].NameFeedback`, `XioRouting.InputNameFeedbacks[29]` |
| x3E8.s80 | serial | `XioRouting.InputNameFeedbacks[30]`, `XioRouting.Input[30].NameFeedback` |
| x3E8.s81 | serial | `XioRouting.InputNameFeedbacks[31]`, `XioRouting.Input[31].NameFeedback` |
| x3E8.s82 | serial | `XioRouting.InputNameFeedbacks[32]`, `XioRouting.Input[32].NameFeedback` |
| x3E8.s83 | serial | `XioRouting.Input[33].NameFeedback`, `XioRouting.InputNameFeedbacks[33]` |
| x3E8.s84 | serial | `XioRouting.InputNameFeedbacks[34]`, `XioRouting.Input[34].NameFeedback` |
| x3E8.s85 | serial | `XioRouting.InputNameFeedbacks[35]`, `XioRouting.Input[35].NameFeedback` |
| x3E8.s86 | serial | `XioRouting.InputNameFeedbacks[36]`, `XioRouting.Input[36].NameFeedback` |
| x3E8.s87 | serial | `XioRouting.InputNameFeedbacks[37]`, `XioRouting.Input[37].NameFeedback` |
| x3E8.s88 | serial | `XioRouting.InputNameFeedbacks[38]`, `XioRouting.Input[38].NameFeedback` |
| x3E8.s89 | serial | `XioRouting.InputNameFeedbacks[39]`, `XioRouting.Input[39].NameFeedback` |
| x3E8.s90 | serial | `XioRouting.InputNameFeedbacks[40]`, `XioRouting.Input[40].NameFeedback` |
| x3E8.s91 | serial | `XioRouting.Input[41].NameFeedback` |
| x3E8.s92 | serial | `XioRouting.Input[42].NameFeedback`, `XioRouting.InputNameFeedbacks[42]` |
| x3E8.s93 | serial | `XioRouting.Input[43].NameFeedback`, `XioRouting.InputNameFeedbacks[43]` |
| x3E8.s94 | serial | `XioRouting.Input[44].NameFeedback` |
| x3E8.s95 | serial | `XioRouting.InputNameFeedbacks[45]`, `XioRouting.Input[45].NameFeedback` |
| x3E8.s96 | serial | `XioRouting.InputNameFeedbacks[46]`, `XioRouting.Input[46].NameFeedback` |
| x3E8.s97 | serial | `XioRouting.InputNameFeedbacks[47]`, `XioRouting.Input[47].NameFeedback` |
| x3E8.s98 | serial | `XioRouting.InputNameFeedbacks[48]`, `XioRouting.Input[48].NameFeedback` |
| x3E8.s99 | serial | `XioRouting.InputNameFeedbacks[49]`, `XioRouting.Input[49].NameFeedback` |
| x3E8.s100 | serial | `XioRouting.InputNameFeedbacks[50]`, `XioRouting.Input[50].NameFeedback` |
| x3E8.s101 | serial | `XioRouting.InputNameFeedbacks[51]`, `XioRouting.Input[51].NameFeedback` |
| x3E8.s102 | serial | `XioRouting.InputNameFeedbacks[52]`, `XioRouting.Input[52].NameFeedback` |
| x3E8.s103 | serial | `XioRouting.Input[53].NameFeedback` |
| x3E8.s104 | serial | `XioRouting.InputNameFeedbacks[54]`, `XioRouting.Input[54].NameFeedback` |
| x3E8.s105 | serial | `XioRouting.InputNameFeedbacks[55]`, `XioRouting.Input[55].NameFeedback` |
| x3E8.s106 | serial | `XioRouting.Input[56].NameFeedback`, `XioRouting.InputNameFeedbacks[56]` |
| x3E8.s107 | serial | `XioRouting.InputNameFeedbacks[57]`, `XioRouting.Input[57].NameFeedback` |
| x3E8.s108 | serial | `XioRouting.InputNameFeedbacks[58]`, `XioRouting.Input[58].NameFeedback` |
| x3E8.s109 | serial | `XioRouting.InputNameFeedbacks[59]`, `XioRouting.Input[59].NameFeedback` |
| x3E8.s110 | serial | `XioRouting.InputNameFeedbacks[60]`, `XioRouting.Input[60].NameFeedback` |
| x3E8.s111 | serial | `XioRouting.InputNameFeedbacks[61]`, `XioRouting.Input[61].NameFeedback` |
| x3E8.s112 | serial | `XioRouting.Input[62].NameFeedback`, `XioRouting.InputNameFeedbacks[62]` |
| x3E8.s113 | serial | `XioRouting.InputNameFeedbacks[63]`, `XioRouting.Input[63].NameFeedback` |
| x3E8.s114 | serial | `XioRouting.InputNameFeedbacks[64]`, `XioRouting.Input[64].NameFeedback` |
| x3EB.d101 | digital | `PreviewImage.PreviewImageEnabledFeedback` |
| x3EB.d102 | digital | `PreviewImage.PreviewImageDisabledFeedback` |
| x3EB.c02.s51 | serial | `PreviewImage.PreviewImages.BaseFileNameFeedback` |

Sent with no property change in the program:

- device digital: 3, 8-9, 13-16, 49-50, 53-64, 97-100, 103-112; analog: 2-9, 11-50, 53-54, 56-60, 67-99, 103-105, 107-120, 200, 203-209, 212-214, 217-220; serial: 3, 5-49, 52-100, 103-120
- c04 digital: 4-5, 7-16; analog: 5, 12-120; serial: 2, 4-120
- c01 digital: 3-16, 145-150, 152-154, 156-160; analog: 2-3, 13-19, 21-103, 106-195; serial: 3-195
- c0F digital: 5-9, 12-16; analog: 1-99, 101-140; serial: 8-20, 27-40, 47-60, 67-80, 87-140
- x3E8 digital: 49-50, 115-128, 1137-1150, 1152-1154, 1156-1168, 1249-1250, 1252-1254, 1256-1264; analog: 1-50, 52-550, 552-1050, 1052-1295; serial: 1-50, 115-1295
- c12 digital: 1-4, 6-9, 11-20, 22-24, 26-29, 31-32; analog: 1-99, 101-104, 106-145; serial: 1-145
- c12.c01 digital: 17-19, 21-24, 26-39, 41-44, 46-48; analog: 1-99, 101-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-209, 211-214, 216-255
- c12.c21 digital: 17-19, 21-24, 26-32; analog: 1-104, 106-109, 111-114, 116-119, 121-124, 126-129, 131-255; serial: 1-204, 206-214, 216-255
- c1E digital: 1-4, 9-12, 20-32; analog: 1-10, 14, 16-120; serial: 1-10, 13-14, 21-24, 27-120
- c1E.c01 digital: 1-4, 6-9, 11-19, 21-24, 26-29, 31-34, 36-39, 41-44, 46-49, 51-54, 56-59, 61-64, 66-69, 71-80; analog: 1-104, 106-109, 111-150; serial: 1-150
- x3EB digital: 97-100, 103-112; analog: 1-142; serial: 1-142
- x3EB.c02 digital: (none); analog: 1-120; serial: 1-50, 52-120
- c0C digital: (none); analog: 1-199, 201-204, 206-245; serial: 1-245
- c08 digital: 2-16, 97-102, 104-112; analog: 1-101, 103, 108-120; serial: 2-120
- c07 digital: 3-16; analog: 1-120; serial: 2-120
- c06 digital: 7, 13-24, 27-32; analog: 2-10, 13-20, 22-30, 35-40, 43-50, 53-60, 62-70, 72-80, 83-150, 154-169, 171-193; serial: 6, 8-193
- c06.c01 digital: 1-4, 6-9, 11-14, 16-19, 21-32; analog: 1-4, 6-120; serial: 1-120
- c06.c05 digital: 97-100, 103-112; analog: 1-100, 102-200, 202-300, 302-341; serial: 1-341
- c02 digital: 3-16; analog: 2-3, 12-19, 21-120; serial: 3-120

## Unknown frames not caused by a command

(none)
