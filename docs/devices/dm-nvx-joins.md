# DM-NVX join map (observed with the CIP device probe)

What a 4-series processor sent to, and accepted from, OpenVP's [CIP device probe](../../README.md#cip-device-probe) signed on in place of a DM-NVX. Everything here was observed on the wire or printed by a test program using the SDK's public API on 2026-12-16, and by the unattended [sweep tool](../../tools/CipProbeSweep/README.md) on 2026-12-17 (run `20261217-002835-DmNvx360`), which added the component joins. Nothing is taken from Crestron documentation or assemblies.

## Setup

| | |
|---|---|
| Device model | DM-NVX-360, declared in the program as `DmNvx360` (SDK class `Crestron.SimplSharpPro.DM.Streaming.DmNvx360`) at IP ID 11 (hex). |
| Device firmware | Not applicable: no NVX was connected. The probe was the device. |
| SDK | `Crestron.SimplSharp.SDK.Program` 2.21.237, .NET Framework 4.7.2, program slot 1. |
| Processor | RMC4, firmware 2.8006.00323 (Oct 30 2026). |
| Processor security | `ssl`: On, Self Signed (TLS 1.2 only). `authentication`: ON. The probe still connected over plain CIP on TCP 41794. |
| OpenVP | 0.2.0+52e9afb (main after PR #17), Labs feature `cip-device-probe`. |

## Sign-on

- **Long sign-on (0x01) worked on the first try.** The probe sent it after the processor's WhoAreYou. The processor answered with connect response `Accepted (0000001F)`.
- The short sign-on (0x0A) was not tried.
- `ipt -p:1` showed IP ID 11 as `ONLINE`. The program got `OnlineStatusChange DeviceOnLine=True` about 6 s after the sign-on.
- After sign-on the processor sent no joins and no other frames until the program changed a property. There was no initial state dump. The connection stayed registered for the whole test (13:13 to 14:05, 676 join and raw records).

## Processor → device (program sets a property)

Each row is one property set or method called in the program, and the join the probe decoded. Methods are sent as a digital pulse: true, then false straight away.

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `Control.ServerUrl` | s1 | serial | rtsp://192.168.2.200:554/live.sdp → "rtsp://192.168.2.200:554/live.sdp"; (empty) → "" |
| `Control.Start()` | d1 | digital | call → true, false (pulse) |
| `Control.Stop()` | d2 | digital | call → true, false (pulse) |
| `Control.DeviceMode` | a1 | analog | Transmitter → 1; Receiver → 0 |
| `Control.VideoSource` | a51 | analog | Hdmi1 → 1; Hdmi2 → 2; Stream → 3; Usbc1 → 11; Usbc2 → 12; Disable → 0 |
| `Control.AudioSource` | a61 | analog | Input1 → 1; Input2 → 2; AnalogAudio → 3; PrimaryStreamAudio → 4; SecondaryStreamAudio → 5; DanteAes67Audio → 6; Bts → 7; Usbc1 → 11; eArc → 21; Automatic → 0 |
| `Control.MulticastAddress` | s4 | serial | 239.1.2.3 → "239.1.2.3"; 239.8.8.8 → "239.8.8.8" |
| `Control.UsbMode` | a201 | analog | Local → 0; Remote → 1 |
| `Control.DspSourceSelect` | a100 | analog | Auto → 0; HdmiIn → 1; Primary → 2 |
| `Control.DanteAudioSource` | a63 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.DmNaxAudioSource` | a65 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.AnalogAudioOutputVolume` | a101 | analog | 1008 → 1008; 7 → 7 |
| `Control.FanControl` | a210 | analog | Auto → 0; AlwaysOn → 1 |
| `Control.AudioDelay` | a102 | analog | 1010 → 1010; 7 → 7 |
| `Control.DanteAes67Name` | s102 | serial | s11-test → "s11-test"; s11-other → "s11-other" |
| `Control.PointToPointMode` | a215 | analog | Automatic → 0; Disable → 1 |
| `Control.Name` | s101 | serial | s13-test → "s13-test"; s13-other → "s13-other" |
| `Control.EnableAutomaticInputRouting()` | d51 | digital | call → true, false (pulse) |
| `Control.DisableAutomaticInputRouting()` | d52 | digital | call → true, false (pulse) |
| `Control.AudioMute()` | d6 | digital | call → true, false (pulse) |
| `Control.AudioUnmute()` | d7 | digital | call → true, false (pulse) |
| `Control.EnableAutomaticInitiation()` | d10 | digital | call → true, false (pulse) |
| `Control.DisableAutomaticInitiation()` | d11 | digital | call → true, false (pulse) |
| `Control.EnableLeds()` | d101 | digital | call → true, false (pulse) |
| `Control.DisableLeds()` | d102 | digital | call → true, false (pulse) |

### Component joins

Every component of the device (HDMI input and output, stream transmit and receive, network, USB, XiO routing, DM-NAX routing, test pattern, preview image, text overlay, COM port) has its own join space. Its joins travel wrapped in a component sub-packet, which the probe now decodes. The forms seen on the wire:

- **0x05 frame, sub-packet 0x20**: `[len] 20 [id] [sub-packets]`. One-byte component ID, then ordinary digital (0x00) and analog (0x14) sub-packets, or another component sub-packet.
- **0x05 frame, sub-packet 0x41**: `[len] 41 [id: 4 bytes, big-endian] [sub-packets]`. Used for XioRouting (`000003E8`) and PreviewImage (`000003EB`).
- **0x12 frame, sub-packet 0x35**: `[len: 2 bytes] 35 [id] [sub-packets]`, with a 4-byte form 0x42. Serial joins (0x34) travel this way.
- Components nest. DmNaxRouting (`12`) holds DmNaxTransmit (`01`) and DmNaxReceive (`21`): `0B 20 12 08 20 01 05 14 00 63 04 63` is analog 100 = 1123 on DmNaxRouting.DmNaxTransmit.

The probe names a component join by its path, then the join: `c06.a21` is analog 21 of component `06`, and `x3E8.d1151` is digital 1151 of component `3E8` (the 4-byte form). The same names are accepted when sending feedback through REST (`component` field), MCP (`send_cip_probe_join`) and the probe page.

| Path | Component (SDK property of `DmNvx360`) |
|---|---|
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

Each row below is one component property set or method called in the program. Numeric values are test values picked by the sweep; the wire carried the same number.

#### Processor → device, by component

**c04**: `HdmiIn[1]`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `HdmiIn[1].HdcpCapability` | c04.a8 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiIn[1].Name` | c04.s1 | serial | s25-test → s25-test; s25-other → s25-other |
| `HdmiIn[1].StreamCec.Send` | c04.s2 | serial | s37-test → s37-test; s37-other → s37-other |

**c01**: `SourceTransmit`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `SourceTransmit.EnableStatistics()` | c01.d1 | digital | call → true, false (pulse) |
| `SourceTransmit.DisableStatistics()` | c01.d2 | digital | call → true, false (pulse) |
| `SourceTransmit.ResetStatistics()` | c01.d3 | digital | call → true, false (pulse) |
| `SourceTransmit.EnableAdaptiveBitrateMode()` | c01.d151 | digital | call → true, false (pulse) |
| `SourceTransmit.DisbleAdaptiveBitrateMode()` | c01.d155 | digital | call → true, false (pulse) |
| `SourceTransmit.RtspPort` | c01.a1 | analog | 1033 → 1033; 7 → 7 |
| `SourceTransmit.TsPort` | c01.a4 | analog | 1035 → 1035; 7 → 7 |
| `SourceTransmit.StreamBitrate` | c01.a11 | analog | 1036 → 1036; 7 → 7 |
| `SourceTransmit.MulticastTTL` | c01.a12 | analog | 1047 → 1047; 7 → 7 |
| `SourceTransmit.StreamType` | c01.a104 | analog | PixelPerfectProcessing → 0; DmNvxD10D20Series → 1 |
| `SourceTransmit.BitrateType` | c01.a105 | analog | ConstantBitrate → 0; ABR → 1; VBR → 2 |

**c0F**: `Network`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `Network.DiscoveryTtl` | c0F.a100 | analog | 1051 → 1051; 7 → 7 |

**x3E8**: `XioRouting`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `XioRouting.EnableNaxAudioFollowsVideo()` | x3E8.d1151 | digital | call → true, false (pulse) |
| `XioRouting.DisableNaxAudioFollowsVideo()` | x3E8.d1155 | digital | call → true, false (pulse) |
| `XioRouting.EnableUsbFollowsVideo()` | x3E8.d1251 | digital | call → true, false (pulse) |
| `XioRouting.DisableUsbFollowsVideo()` | x3E8.d1255 | digital | call → true, false (pulse) |
| `XioRouting.VideoOut` | x3E8.a51 | analog | 1052 → 1052; 7 → 7 |
| `XioRouting.AudioOut` | x3E8.a551 | analog | 1053 → 1053; 7 → 7 |
| `XioRouting.UsbOut` | x3E8.a1051 | analog | 1058 → 1058; 7 → 7 |

**c12**: `DmNaxRouting`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `DmNaxRouting.EnableSapForce()` | c12.d5 | digital | call → true, false (pulse) |
| `DmNaxRouting.DisableSapForce()` | c12.d10 | digital | call → true, false (pulse) |
| `DmNaxRouting.SecondaryAudioMode` | c12.a100 | analog | Automatic → 0; Manual → 1; Disabled → 2 |
| `DmNaxRouting.PtpClockPriority` | c12.a105 | analog | 1121 → 1121; 7 → 7 |

**c12.c01**: `DmNaxRouting.DmNaxTransmit`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `DmNaxRouting.DmNaxTransmit.EnableAutomaticInitiation()` | c12.c01.d20 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxTransmit.DisableAutomaticInitiation()` | c12.c01.d25 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxTransmit.StartStream()` | c12.c01.d30 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxTransmit.StopStream()` | c12.c01.d35 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxTransmit.EnableMute()` | c12.c01.d40 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxTransmit.DisableMute()` | c12.c01.d45 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxTransmit.TxCompensation` | c12.c01.a100 | analog | 1123 → 1123; 7 → 7 |
| `DmNaxRouting.DmNaxTransmit.Port` | c12.c01.a105 | analog | 1124 → 1124; 7 → 7 |
| `DmNaxRouting.DmNaxTransmit.SessionName` | c12.c01.s205 | serial | s125-test → s125-test; s125-other → s125-other |
| `DmNaxRouting.DmNaxTransmit.MulticastAddress` | c12.c01.s215 | serial | s126-test → s126-test; s126-other → s126-other |

**c12.c21**: `DmNaxRouting.DmNaxReceive`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `DmNaxRouting.DmNaxReceive.EnableAutomaticInitiation()` | c12.c21.d20 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxReceive.DisableAutomaticInitiation()` | c12.c21.d25 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxReceive.StartStream()` | c12.c21.d30 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxReceive.StopStream()` | c12.c21.d35 | digital | call → true, false (pulse) |
| `DmNaxRouting.DmNaxReceive.Port` | c12.c21.a105 | analog | 1127 → 1127; 7 → 7 |
| `DmNaxRouting.DmNaxReceive.SessionName` | c12.c21.s205 | serial | s128-test → s128-test; s128-other → s128-other |
| `DmNaxRouting.DmNaxReceive.MulticastAddress` | c12.c21.s215 | serial | s129-test → s129-test; s129-other → s129-other |

**c1E**: `UsbInput`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `UsbInput.AutomaticUsbPairingEnabled()` | c1E.d5 | digital | call → true, false (pulse) |
| `UsbInput.AutomaticUsbPairingDisabled()` | c1E.d6 | digital | call → true, false (pulse) |
| `UsbInput.MultipleUsbDeviceEnabled()` | c1E.d7 | digital | call → true, false (pulse) |
| `UsbInput.MultipleUsbDeviceDisabled()` | c1E.d8 | digital | call → true, false (pulse) |
| `UsbInput.Pair()` | c1E.d11 | digital | call → true, false (pulse) |
| `UsbInput.RemovePairing()` | c1E.d12 | digital | call → true, false (pulse) |
| `UsbInput.Mode` | c1E.a11 | analog | Local → 0; Remote → 1 |
| `UsbInput.HostSelection` | c1E.a13 | analog | UsbFollowsVideo → 0; UsbC1 → 1; UsbC2 → 2 |
| `UsbInput.TransportMode` | c1E.a15 | analog | Layer2 → 0; Layer3 → 1 |
| `UsbInput.RemoteDeviceId` | c1E.s11 | serial | s134-test → s134-test; s134-other → s134-other |
| `UsbInput.RemoteDeviceIpAddr` | c1E.s25 | serial | s133-test → s133-test; s133-other → s133-other |

**c1E.c01**: `UsbInput.UsbHotKey`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `UsbInput.UsbHotKey.EnableHotKey()` | c1E.c01.d5 | digital | call → true, false (pulse) |
| `UsbInput.UsbHotKey.DisableHotKey()` | c1E.c01.d10 | digital | call → true, false (pulse) |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | c1E.c01.a105 | analog | ScrollLockScrollLock → 0; CtrlF1F1 → 1; CtrlF2F2 → 2; CtrlF3F3 → 3; CtrlTabTab → 4; CtrlArrowUpArrowUp → 5; CtrlArrowDownArrowDown → 6; CtrlArrowLeftArrowLeft → 7; CtrlArrowRightArrowRight → 8; CustomKeyStroke → 9 |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | c1E.c01.a110 | analog | EnterOrEscape → 0; CtrlF1 → 1; CtrlF2 → 2; CtrlF3 → 3; CtrlTab → 4; CtrlArrowUp → 5; CtrlArrowDown → 6; CtrlArrowLeft → 7; CtrlArrowRight → 8; CustomKeyStroke → 9; EnterWithoutEscape → 10; EscapeWithoutEnter → 11 |

**x3EB**: `PreviewImage`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `PreviewImage.EnablePreviewImage()` | x3EB.d101 | digital | call → true, false (pulse) |
| `PreviewImage.DisablePreviewImage()` | x3EB.d102 | digital | call → true, false (pulse) |

**x3EB.c02**: `PreviewImage.PreviewImages`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `PreviewImage.PreviewImages.BaseFileName` | x3EB.c02.s51 | serial | s139-test → s139-test; s139-other → s139-other |

**c0C**: `TestPatternGenerator`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `TestPatternGenerator.TestPatternGenerator` | c0C.a200 | analog | Off → 0; SMPTEColorBars → 1; Black → 2; White → 3; VerticalLines → 4; Grid → 5; ColorBars → 6; GreyGradiant → 7; RGBGradient → 8; FrequencyAdjust → 9 |
| `TestPatternGenerator.TestPatternResolution` | c0C.a205 | analog | Resolution3840x2160p60RGB → 0; Resolution3840x2160p60Y420 → 1; Resolution3840x2160p30RGB → 2; Resolution1920x1080p60RGB → 3; Resolution720p60RGB → 4 |

**c08**: `ComPorts[1]`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `ComPorts[1].RTS` | c08.d1 | digital | true → true; false → false |
| `ComPorts[1].SendShortBreak()` | c08.d3 | digital | call → true, false (pulse) |
| `ComPorts[1].BREAK` | c08.d13 | digital | true → true; false → false |

**c07**: `TextProperties`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `TextProperties.Enable()` | c07.d1 | digital | call → true, false (pulse) |
| `TextProperties.Disable()` | c07.d2 | digital | call → true, false (pulse) |
| `TextProperties.Text` | c07.s1 | serial | s156-test → s156-test; s156-other → s156-other |

**c06**: `HdmiOut`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `HdmiOut.OutputEnable()` | c06.d2 | digital | call → true, false (pulse) |
| `HdmiOut.OutputDisable()` | c06.d3 | digital | call → true, false (pulse) |
| `HdmiOut.VideoOutputTimeoutEnable()` | c06.d8 | digital | call → true, false (pulse) |
| `HdmiOut.VideoOutputTimeoutDisable()` | c06.d9 | digital | call → true, false (pulse) |
| `HdmiOut.BlankEnabled()` | c06.d11 | digital | call → true, false (pulse) |
| `HdmiOut.DisplayBlankEnabled()` | c06.d11 | digital | call → true, false (pulse) |
| `HdmiOut.DisplayBlankDisabled()` | c06.d12 | digital | call → true, false (pulse) |
| `HdmiOut.BlankDisabled()` | c06.d12 | digital | call → true, false (pulse) |
| `HdmiOut.VideoOutputFreezeEnable()` | c06.d25 | digital | call → true, false (pulse) |
| `HdmiOut.VideoOutputFreezeDisable()` | c06.d26 | digital | call → true, false (pulse) |
| `HdmiOut.Resolution` | c06.a1 | analog | Auto → 0; EDIDPreferredHdmi → 0; EDIDPreferredDmLite → 1; Resolution640x480At60Hz → 1; Resolution480i → 2; Resolution480p → 3; Resolution5120x2880pAt25Hz → 120; Resolution5120x2880pAt30Hz → 121; None → 10000 |
| `HdmiOut.Underscan` | c06.a11 | analog | 1175 → 1175; 7 → 7 |
| `HdmiOut.VideoAttributes.AspectRatioMode` | c06.a12 | analog | MaintainAspectRatio → 0; StretchToFit → 1; PixelMapping → 2; Zoom → 3 |
| `HdmiOut.VideoTimeout` | c06.a21 | analog | 1168 → 1168; 7 → 7 |
| `HdmiOut.VideoAttributes.MaximumColorDepth` | c06.a42 | analog | Undetermined → 0; EightBitMode → 8; TenBitMode → 10; TwelveBitMode → 12 |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | c06.a52 | analog | Unknown → 0; Auto → 0; RGB → 1; YCbCr → 2; Y444 → 2; Y422 → 3; Y420 → 4; ForceRGBFullRange → 5; ForceRGBLimitedRange → 6 |
| `HdmiOut.HdcpTransmitterMode` | c06.a61 | analog | AuthenticateToHighestLevel → 0; FollowInputRequirement → 1; AlwaysAuthenticate → 2; NeverAuthenticate → 3 |
| `HdmiOut.VideoWallMode` | c06.a151 | analog | 1170 → 1170; 7 → 7 |
| `HdmiOut.HorizontalBezelCompensation` | c06.a152 | analog | 1172 → 1172; 7 → 7 |
| `HdmiOut.VerticalBezelCompensation` | c06.a153 | analog | 1171 → 1171; 7 → 7 |
| `HdmiOut.Name` | c06.s1 | serial | s173-test → s173-test; s173-other → s173-other |
| `HdmiOut.StreamCec.Send` | c06.s6 | serial | s188-test → s188-test; s188-other → s188-other |

**c06.c01**: `HdmiOut.AutomaticPowerSetting`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `HdmiOut.AutomaticPowerSetting.EnableAutomaticPowerSetting()` | c06.c01.d5 | digital | call → true, false (pulse) |
| `HdmiOut.AutomaticPowerSetting.DisableAutomaticPowerSetting()` | c06.c01.d10 | digital | call → true, false (pulse) |
| `HdmiOut.AutomaticPowerSetting.EnableVideoStandby()` | c06.c01.d15 | digital | call → true, false (pulse) |
| `HdmiOut.AutomaticPowerSetting.DisableVideoStandby()` | c06.c01.d20 | digital | call → true, false (pulse) |
| `HdmiOut.AutomaticPowerSetting.VideoStandbyTimeout` | c06.c01.a5 | analog | 1181 → 1181; 7 → 7 |

**c06.c05**: `HdmiOut.BackgroundImage`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `HdmiOut.BackgroundImage.Enable()` | c06.c05.d101 | digital | call → true, false (pulse) |
| `HdmiOut.BackgroundImage.Disable()` | c06.c05.d102 | digital | call → true, false (pulse) |
| `HdmiOut.BackgroundImage.RetrievalMode` | c06.c05.a101 | analog | LocalDevice → 0; RemoteServer → 1 |
| `HdmiOut.BackgroundImage.NoVideoTimeout` | c06.c05.a201 | analog | 1183 → 1183; 7 → 7 |
| `HdmiOut.BackgroundImage.ImageDisplayMode` | c06.c05.a301 | analog | MaintainAspectRatio → 0; Stretch → 1; OneToOne → 2 |

**c02**: `SourceReceive`

| Property (SDK) | Join | Type | Value set in program → value on the wire |
|---|---|---|---|
| `SourceReceive.EnableStatistics()` | c02.d1 | digital | call → true, false (pulse) |
| `SourceReceive.DisableStatistics()` | c02.d2 | digital | call → true, false (pulse) |
| `SourceReceive.ResetStatistics()` | c02.d3 | digital | call → true, false (pulse) |
| `SourceReceive.RtspPort` | c02.a1 | analog | 1189 → 1189; 7 → 7 |
### Set in the program, nothing on the wire

These properties and methods were set or called in the program, and the probe recorded no frame. For many of them the program reported that the SDK has no signal behind the property on this class ("Attempt to set … of NullSig"). `Device.EndpointName` refused: it is only available when the device is behind an XiO Director.

- `Control.Pause()`
- `Device.EndpointName`
- `Control.BtsAudioSource`
- `Control.eArcAudioSource`
- `Control.StreamingBuffer`
- `Control.StreamingTransportMode`
- `Control.SessionInitiation`
- `Control.UserName`
- `Control.Password`
- `HdmiIn[1].HdcpSupportedLevel`
- `HdmiIn[1].RtspFileName`
- `HdmiIn[1].RtspSessionName`
- `HdmiIn[1].MulticastTTL`
- `HdmiIn[1].EncryptionMode`
- `HdmiIn[1].HdcpSupportOn()`
- `HdmiIn[1].HdcpSupportOff()`
- `HdmiOut.HdcpMode`
- `HdmiOut.RtspFileName`
- `HdmiOut.RtspSessionName`
- `HdmiOut.MulticastTTL`
- `HdmiOut.EncryptionMode`
- `HdmiOut.ForceHdcpEnable()`
- `HdmiOut.ForceHdcpDisable()`
- `HdmiOut.HdcpSupportOn()`
- `HdmiOut.HdcpSupportOff()`
- `SourceTransmit.RtpVideoPort`
- `SourceTransmit.RtpAudioPort`
- `SourceTransmit.Volume`
- `SourceTransmit.Bass`
- `SourceTransmit.Treble`
- `SourceTransmit.Delay`
- `SourceTransmit.ScreenSelection`
- `SourceTransmit.RtspFileName`
- `SourceTransmit.RtspSessionName`
- `SourceTransmit.EncryptionMode`
- `SourceReceive.RtpVideoPort`
- `SourceReceive.RtpAudioPort`
- `SourceReceive.TsPort`
- `SourceReceive.StreamBitrate`
- `SourceReceive.Volume`
- `SourceReceive.Bass`
- `SourceReceive.Treble`
- `SourceReceive.Delay`
- `SourceReceive.StreamType`
- `SourceReceive.BitrateType`
- `SourceReceive.ScreenSelection`
- `SourceReceive.RtspFileName`
- `SourceReceive.RtspSessionName`
- `SourceReceive.MulticastTTL`
- `SourceReceive.EncryptionMode`
- `SourceReceive.EnableAdaptiveBitrateMode()`
- `SourceReceive.DisbleAdaptiveBitrateMode()`
- `XioRouting.OutputName`
- `XioRouting.EnableAutomaticRouting()`
- `XioRouting.DisableAutomaticRouting()`
- `DmNaxRouting.TsReferenceClockValue`
- `TextProperties.FontFace`
- `TextProperties.FontDecoration`
- `TextProperties.FontSize`
- `TextProperties.ScrollRate`
- `TextProperties.FontColor`
- `TextProperties.BackgroundColor`
- `TextProperties.FontColorStandard`
- `TextProperties.BackgroundColorStandard`
- `TextProperties.FontColorTransparency`
- `TextProperties.BackgroundTransparency`
- `TextProperties.FontColorCustom`
- `TextProperties.BackgroundColorCustom`
- `TextProperties.Location`
- `TextProperties.XPosition`
- `TextProperties.YPosition`
- `TextProperties.Transparency`
- `TextProperties.ScrollEnable()`
- `TextProperties.ScrollDisable()`
- `TextProperties.DropShadowEnable()`
- `TextProperties.DropShadowDisable()`

## Device → processor (probe sends feedback)

The probe sent each join with a distinctive value: digital true then false, analog 1000 + join number then 0, serial "fb" + join number then "". The table gives the property of `DmNvx360` that changed in the program. Every change below arrived as a `BaseEvent` on the device object. Analog values that are not members of the property's enum were passed to the program unchanged (for example, `DeviceModeFeedback` read 1001).

| Join | Type | Property that changed in the program | Observed |
|---|---|---|---|
| d1 | digital | `Control.StartFeedback` | true → property true; false → property false |
| d2 | digital | `Control.StopFeedback` | true → property true; false → property false |
| d4 | digital | `Control.DeviceReadyFeedback` | true → property true; false → property false |
| d5 | digital | `Control.ProcessingFeedback` | true → property true; false → property false |
| d6 | digital | `Control.AudioMutedFeedback` | true → property true; false → property false |
| d7 | digital | `Control.AudioUnmutedFeedback` | true → property true; false → property false |
| d10 | digital | `Control.EnableAutomaticInitiationFeedback` | true → property true; false → property false |
| d11 | digital | `Control.DisableAutomaticInitiationFeedback` | true → property true; false → property false |
| d12 | digital | `Control.RebootRequiredFeedback` | true → property true; false → property false |
| d51 | digital | `Control.EnableAutomaticInputRoutingFeedback` | true → property true; false → property false |
| d52 | digital | `Control.DisableAutomaticInputRoutingFeedback` | true → property true; false → property false |
| d101 | digital | `Control.EnableLedsFeedback` | true → property true; false → property false |
| d102 | digital | `Control.DisableLedsFeedback` | true → property true; false → property false |
| a1 | analog | `Control.DeviceModeFeedback` | 1001 → 1001; 0 → 0 |
| a10 | analog | `Control.StatusFeedback` | 1010 → 1010; 0 → 0 |
| a51 | analog | `Control.VideoSourceFeedback` | 1051 → 1051; 0 → 0 |
| a52 | analog | `Control.ActiveVideoSourceFeedback` | 1052 → 1052; 0 → 0 |
| a55 | analog | `Control.StillImageDetectionFeedback` | 1055 → 1055; 0 → 0 |
| a61 | analog | `Control.AudioSourceFeedback` | 1061 → 1061; 0 → 0 |
| a62 | analog | `Control.ActiveAudioSourceFeedback` | 1062 → 1062; 0 → 0 |
| a63 | analog | `Control.DanteAudioSourceFeedback` | 1063 → 1063; 0 → 0 |
| a64 | analog | `Control.ActiveDanteAudioSourceFeedback` | 1064 → 1064; 0 → 0 |
| a65 | analog | `Control.DmNaxAudioSourceFeedback` | 1065 → 1065; 0 → 0 |
| a66 | analog | `Control.ActiveDmNaxAudioSourceFeedback` | 1066 → 1066; 0 → 0 |
| a100 | analog | `Control.DspSourceSelectFeedback` | 1100 → 1100; 0 → 0 |
| a101 | analog | `Control.AnalogAudioOutputVolumeFeedback` | 1101 → 1101; 0 → 0 |
| a102 | analog | `Control.AudioDelayFeedback` | 1102 → 1102; 0 → 0 |
| a106 | analog | `HdmiOut.Resolution` | seen in the sweep run: a device join, not a component join |
| a201 | analog | `Control.UsbModeFeedback` | 1201 → 1201; 0 → 0 |
| a202 | analog | `Control.UsbStatusFeedback` | 1202 → 1202; 0 → 0 |
| a210 | analog | `Control.FanControlFeedback` | 1210 → 1210; 0 → 0 |
| a211 | analog | `Control.FanStatusFeedback` | 1211 → 1211; 0 → 0 |
| a215 | analog | `Control.PointToPointModeFeedback` | 1215 → 1215; 0 → 0 |
| a216 | analog | `Control.PointToPointStatusFeedback` | 1216 → 1216; 0 → 0 |
| s1 | serial | `Control.ServerUrlFeedback` | "fb1" → "fb1"; "" → "" |
| s2 | serial | `Control.StatusTextFeedback` | "fb2" → "fb2"; "" → "" |
| s4 | serial | `Control.MulticastAddressFeedback` | "fb4" → "fb4"; "" → "" |
| s50 | serial | `Control.ChassisSerialNumberFeedback` | seen in the sweep run |
| s51 | serial | `Control.CardSlotInfoFeedback` | seen in the sweep run |
| s101 | serial | `Control.NameFeedback` | "fb101" → "fb101"; "" → "" |
| s102 | serial | `Control.DanteAes67NameFeedback` | "fb102" → "fb102"; "" → "" |

Sent with no event and no property change in the program:

- digital: 3, 8–9, 13–50, 53–60, 100, 103–110, 200–220
- analog: 2–9, 11–20, 50, 53–54, 56–60, 67–70, 103–105, 107–110, 200, 203–209, 212–214, 217–220
- serial: 3, 5–20, 100, 103–110

Ranges tested: digital 1–60, 100–110 and 200–220; analog 1–20, 50–70, 100–110 and 200–220; serial 1–20 and 100–110. The sweep run then tested digital, analog and serial 1–120 on the device and on every component path, plus the join numbers seen in the command sweep and 40 beyond them.

### Component feedback

The sweep sent each component join and recorded which property of the component changed in the program. Digital joins were sent true then false. Analog and serial joins were cleared first, then sent a random tag (an analog number from 1000 up, or a serial "fb" + number), so a change could only come from that join. Analog and serial joins were sent three times, because the processor drops about 1 update in 50. A join missing from a table still may exist: its update may have been dropped all three times. Where one join drives two properties, both are listed. In a collapsed row, n is the index in the property name.

#### Device → processor, by component

**c04**: `HdmiIn[1]`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `HdmiIn[1].SyncDetectedFeedback` |
| d2 | digital | `HdmiIn[1].VideoAttributes.InterlacedFeedback` |
| d3 | digital | `HdmiIn[1].VideoAttributes.HdcpActiveFeedback` |
| d6 | digital | `HdmiIn[1].StreamCec.ErrorFeedback` |
| a1 | analog | `HdmiIn[1].VideoAttributes.HorizontalResolutionFeedback` |
| a2 | analog | `HdmiIn[1].VideoAttributes.VerticalResolutionFeedback` |
| a3 | analog | `HdmiIn[1].VideoAttributes.FramesPerSecondFeedback` |
| a4 | analog | `HdmiIn[1].VideoAttributes.AspectRatioFeedback` |
| a6 | analog | `HdmiIn[1].AudioChannelsFeedback` |
| a7 | analog | `HdmiIn[1].VideoAttributes.HdcpStateFeedback` |
| a8 | analog | `HdmiIn[1].HdcpCapabilityFeedback` |
| a9 | analog | `HdmiIn[1].VideoAttributes.Stream3DStatusFeedback` |
| a10 | analog | `HdmiIn[1].VideoAttributes.DeepColorFeedback` |
| a11 | analog | `HdmiIn[1].VideoAttributes.ColorSpaceFeedback` |
| s1 | serial | `HdmiIn[1].NameFeedback` |
| s3 | serial | `HdmiIn[1].StreamCec.Received` |

**c01**: `SourceTransmit`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `SourceTransmit.StatisticsEnableFeedback` |
| d2 | digital | `SourceTransmit.StatisticsDisableFeedback` |
| d151 | digital | `SourceTransmit.AdaptiveBitrateModeEnabledFeedback` |
| d155 | digital | `SourceTransmit.AdaptiveBitrateModeDisabledFeedback` |
| a1 | analog | `SourceTransmit.RtspPortFeedback` |
| a4 | analog | `SourceTransmit.TsPortFeedback` |
| a5 | analog | `SourceTransmit.VideoAttributes.HorizontalResolutionFeedback` |
| a6 | analog | `SourceTransmit.VideoAttributes.VerticalResolutionFeedback` |
| a7 | analog | `SourceTransmit.VideoAttributes.FramesPerSecondFeedback` |
| a8 | analog | `SourceTransmit.VideoAttributes.AspectRatioFeedback` |
| a9 | analog | `SourceTransmit.AudioFormatFeedback` |
| a10 | analog | `SourceTransmit.AudioChannelsFeedback` |
| a11 | analog | `SourceTransmit.StreamBitrateFeedback` |
| a12 | analog | `SourceTransmit.MulticastTTLFeedback` |
| a20 | analog | `SourceTransmit.ActiveStreamBitrateFeedback` |
| a104 | analog | `SourceTransmit.StreamTypeFeedback` |
| a105 | analog | `SourceTransmit.BitrateTypeFeedback` |
| s1 | serial | `SourceTransmit.StatisticsNumberOfVideoPacketsTransmittedFeedback` |
| s2 | serial | `SourceTransmit.StatisticsNumberOfVideoPacketsDroppedFeedback` |

**c0F**: `Network`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1–d4 | digital | `Network.LanLinkStatusFeedback[n]`, n = join − 0 |
| d10 | digital | `Network.EnableDhcpFeedback` |
| d11 | digital | `Network.DisableDhcpFeedback` |
| a100 | analog | `Network.DiscoveryTtlFeedback` |
| s1 | serial | `Network.HostNameFeedback` |
| s2 | serial | `Network.IpAddressFeedback` |
| s3 | serial | `Network.SubnetMaskFeedback` |
| s4 | serial | `Network.DefaultRouterFeedback` |
| s5 | serial | `Network.DomainNameFeedback` |
| s6 | serial | `Network.DomainNameServerFeedback[1]` |
| s7 | serial | `Network.DomainNameServerFeedback[2]` |
| s21 | serial | `Network.LldpPort[1].SystemNameFeedback` |
| s22 | serial | `Network.LldpPort[1].SystemNameDescriptionFeedback` |
| s23 | serial | `Network.LldpPort[1].PortNameFeedback` |
| s24 | serial | `Network.LldpPort[1].PortNameDescriptionFeedback` |
| s25 | serial | `Network.LldpPort[1].VlanNameFeedback` |
| s26 | serial | `Network.LldpPort[1].IpManagementAddressFeedback` |
| s41 | serial | `Network.LldpPort[2].SystemNameFeedback` |
| s42 | serial | `Network.LldpPort[2].SystemNameDescriptionFeedback` |
| s43 | serial | `Network.LldpPort[2].PortNameFeedback` |
| s44 | serial | `Network.LldpPort[2].PortNameDescriptionFeedback` |
| s45 | serial | `Network.LldpPort[2].VlanNameFeedback` |
| s46 | serial | `Network.LldpPort[2].IpManagementAddressFeedback` |
| s61 | serial | `Network.LldpPort[3].SystemNameFeedback` |
| s62 | serial | `Network.LldpPort[3].SystemNameDescriptionFeedback` |
| s63 | serial | `Network.LldpPort[3].PortNameFeedback` |
| s64 | serial | `Network.LldpPort[3].PortNameDescriptionFeedback` |
| s65 | serial | `Network.LldpPort[3].VlanNameFeedback` |
| s66 | serial | `Network.LldpPort[3].IpManagementAddressFeedback` |
| s81 | serial | `Network.LldpPort[4].SystemNameFeedback` |
| s82 | serial | `Network.LldpPort[4].SystemNameDescriptionFeedback` |
| s83 | serial | `Network.LldpPort[4].PortNameFeedback` |
| s84 | serial | `Network.LldpPort[4].PortNameDescriptionFeedback` |
| s85 | serial | `Network.LldpPort[4].VlanNameFeedback` |
| s86 | serial | `Network.LldpPort[4].IpManagementAddressFeedback` |

**x3E8**: `XioRouting`

| Join | Type | Property that changed in the program |
|---|---|---|
| d51–d114 | digital | `XioRouting.Input[n].VideoDetectedFeedback`, n = join − 50 |
| d1151 | digital | `XioRouting.AudioFollowsVideoFeedback`, `XioRouting.NaxAudioFollowsVideoEnabledFeedback` |
| d1155 | digital | `XioRouting.NaxAudioFollowsVideoDisabledFeedback` |
| d1251 | digital | `XioRouting.UsbFollowsVideoEnabledFeedback` |
| d1255 | digital | `XioRouting.UsbFollowsVideoDisabledFeedback` |
| a51 | analog | `XioRouting.VideoOutFeedback` |
| a551 | analog | `XioRouting.AudioOutFeedback` |
| a1051 | analog | `XioRouting.UsbOutFeedback` |
| s51–s64 | serial | `XioRouting.Input[n].NameFeedback`, `XioRouting.InputNameFeedbacks[n]`, n = join − 50 |
| s65 | serial | `XioRouting.InputNameFeedbacks[15]` |
| s66–s90 | serial | `XioRouting.Input[n].NameFeedback`, `XioRouting.InputNameFeedbacks[n]`, n = join − 50 |
| s91 | serial | `XioRouting.Input[41].NameFeedback` |
| s92 | serial | `XioRouting.Input[42].NameFeedback`, `XioRouting.InputNameFeedbacks[42]` |
| s93 | serial | `XioRouting.Input[43].NameFeedback`, `XioRouting.InputNameFeedbacks[43]` |
| s94 | serial | `XioRouting.Input[44].NameFeedback` |
| s95–s102 | serial | `XioRouting.Input[n].NameFeedback`, `XioRouting.InputNameFeedbacks[n]`, n = join − 50 |
| s103 | serial | `XioRouting.Input[53].NameFeedback` |
| s104–s114 | serial | `XioRouting.Input[n].NameFeedback`, `XioRouting.InputNameFeedbacks[n]`, n = join − 50 |

**c12**: `DmNaxRouting`

| Join | Type | Property that changed in the program |
|---|---|---|
| d5 | digital | `DmNaxRouting.SapForceEnabledFeedback` |
| d10 | digital | `DmNaxRouting.SapForceDiabledFeedback`, `DmNaxRouting.SapForceDisabledFeedback` |
| d21 | digital | `DmNaxRouting.PtpClockMasterFeedback` |
| d25 | digital | `DmNaxRouting.TxEnabledFeedback` |
| d30 | digital | `DmNaxRouting.RxEnabledFeedback` |
| a100 | analog | `DmNaxRouting.SecondaryAudioModeFeedback` |
| a105 | analog | `DmNaxRouting.PtpClockPriorityFeedback` |

**c12.c01**: `DmNaxRouting.DmNaxTransmit`

| Join | Type | Property that changed in the program |
|---|---|---|
| d20 | digital | `DmNaxRouting.DmNaxTransmit.AutomaticInitiationEnabledFeedback` |
| d25 | digital | `DmNaxRouting.DmNaxTransmit.AutomaticInitiationDisabledFeedback` |
| d40 | digital | `DmNaxRouting.DmNaxTransmit.MuteEnabledFeedback` |
| d45 | digital | `DmNaxRouting.DmNaxTransmit.MuteDisabledFeedback` |
| a100 | analog | `DmNaxRouting.DmNaxTransmit.TxCompensationFeedback` |
| a105 | analog | `DmNaxRouting.DmNaxTransmit.PortFeedback` |
| a110 | analog | `DmNaxRouting.DmNaxTransmit.EncodingSampleRateFeedback` |
| a115 | analog | `DmNaxRouting.DmNaxTransmit.EncodingFormatFeedback` |
| a120 | analog | `DmNaxRouting.DmNaxTransmit.BitrateFeedback` |
| a125 | analog | `DmNaxRouting.DmNaxTransmit.ChannelsFeedback` |
| a130 | analog | `DmNaxRouting.DmNaxTransmit.StreamStatusFeedback` |
| s205 | serial | `DmNaxRouting.DmNaxTransmit.SessionNameFeedback` |
| s210 | serial | `DmNaxRouting.DmNaxTransmit.SessionIdFeedback` |
| s215 | serial | `DmNaxRouting.DmNaxTransmit.MulticastAddressFeedback` |

**c12.c21**: `DmNaxRouting.DmNaxReceive`

| Join | Type | Property that changed in the program |
|---|---|---|
| d20 | digital | `DmNaxRouting.DmNaxReceive.AutomaticInitiationEnabledFeedback` |
| d25 | digital | `DmNaxRouting.DmNaxReceive.AutomaticInitiationDisabledFeedback` |
| a105 | analog | `DmNaxRouting.DmNaxReceive.PortFeedback` |
| a110 | analog | `DmNaxRouting.DmNaxReceive.EncodingSampleRateFeedback` |
| a115 | analog | `DmNaxRouting.DmNaxReceive.EncodingFormatFeedback` |
| a120 | analog | `DmNaxRouting.DmNaxReceive.BitrateFeedback` |
| a125 | analog | `DmNaxRouting.DmNaxReceive.ChannelsFeedback` |
| a130 | analog | `DmNaxRouting.DmNaxReceive.StreamStatusFeedback` |
| s205 | serial | `DmNaxRouting.DmNaxReceive.SessionNameFeedback` |
| s215 | serial | `DmNaxRouting.DmNaxReceive.MulticastAddressFeedback` |

**c1E**: `UsbInput`

| Join | Type | Property that changed in the program |
|---|---|---|
| d5 | digital | `UsbInput.AutomaticUsbPairingEnabledFeedback` |
| d6 | digital | `UsbInput.AutomaticUsbPairingDisabledFeedback` |
| d7 | digital | `UsbInput.MultipleUsbDeviceEnabledFeedback` |
| d8 | digital | `UsbInput.MultipleUsbDeviceDisabledFeedback` |
| d13–d19 | digital | `UsbInput.PairFeedback[n]`, n = join − 12 |
| a11 | analog | `UsbInput.ModeFeedback` |
| a12 | analog | `UsbInput.StatusFeedback` |
| a13 | analog | `UsbInput.HostSelectionFeedback` |
| a15 | analog | `UsbInput.TransportModeFeedback` |
| s11 | serial | `UsbInput.RemoteDeviceIdFeedback`, `UsbInput.RemoteDeviceIdFeedbacks[1]` |
| s12 | serial | `UsbInput.LocalDeviceIdFeedback` |
| s15–s20 | serial | `UsbInput.RemoteDeviceIdFeedbacks[n]`, n = join − 13 |
| s25 | serial | `UsbInput.RemoteDeviceIpAddrFeedback` |
| s26 | serial | `UsbInput.LocalDeviceIpAddrFeedback` |

**c1E.c01**: `UsbInput.UsbHotKey`

| Join | Type | Property that changed in the program |
|---|---|---|
| d5 | digital | `UsbInput.UsbHotKey.UsbHotKeyEnabledFeedback` |
| d10 | digital | `UsbInput.UsbHotKey.UsbHotKeyDisabledFeedback` |
| d20 | digital | `UsbInput.UsbHotKey.CaptureModeFeedback` |
| d25 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[1]` |
| d30 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[2]` |
| d35 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[3]` |
| d40 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[4]` |
| d45 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[5]` |
| d50 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[6]` |
| d55 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[7]` |
| d60 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[8]` |
| d65 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[9]` |
| d70 | digital | `UsbInput.UsbHotKey.KeyBoardShortcutFeedback[10]` |
| a105 | analog | `UsbInput.UsbHotKey.EnterCaptureModeKeyFeedback` |
| a110 | analog | `UsbInput.UsbHotKey.ExitCaptureModeKeyFeedback` |

**x3EB**: `PreviewImage`

| Join | Type | Property that changed in the program |
|---|---|---|
| d101 | digital | `PreviewImage.PreviewImageEnabledFeedback` |
| d102 | digital | `PreviewImage.PreviewImageDisabledFeedback` |

**x3EB.c02**: `PreviewImage.PreviewImages`

| Join | Type | Property that changed in the program |
|---|---|---|
| s51 | serial | `PreviewImage.PreviewImages.BaseFileNameFeedback` |

**c0C**: `TestPatternGenerator`

| Join | Type | Property that changed in the program |
|---|---|---|
| a200 | analog | `TestPatternGenerator.TestPatternGeneratorFeedback` |
| a205 | analog | `TestPatternGenerator.TestPatternResolutionFeedback` |

**c08**: `ComPorts[1]`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `ComPorts[1].CTS` |
| d103 | digital | `ComPorts[1].Present` |
| a102 | analog | `ComPorts[1].DataBits` |
| a104 | analog | `ComPorts[1].StopBits` |
| a105 | analog | `ComPorts[1].Protocol` |
| a106 | analog | `ComPorts[1].HwHandShake` |
| a107 | analog | `ComPorts[1].SwHandShake` |
| s1 | serial | `ComPorts[1].RcvdString` |

**c07**: `TextProperties`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `TextProperties.EnableFeedback` |
| d2 | digital | `TextProperties.DisableFeedback` |
| s1 | serial | `TextProperties.TextFeedback` |

**c06**: `HdmiOut`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `HdmiOut.HotplugDetectedFeedback` |
| d2 | digital | `HdmiOut.OutputEnabledFeedback` |
| d3 | digital | `HdmiOut.OutputDisabledFeedback` |
| d4 | digital | `HdmiOut.TransmittingFeedback` |
| d5 | digital | `HdmiOut.VideoAttributes.InterlacedFeedback` |
| d6 | digital | `HdmiOut.DisabledByHdcpFeedback` |
| d8 | digital | `HdmiOut.VideoOutputTimeoutEnabledFeedback` |
| d9 | digital | `HdmiOut.VideoOutputTimeoutDisabledFeedback` |
| d10 | digital | `HdmiOut.StreamCec.ErrorFeedback` |
| d11 | digital | `HdmiOut.BlankEnabledFeedback`, `HdmiOut.DisplayBlankEnabledFeedback` |
| d12 | digital | `HdmiOut.BlankDisabledFeedback`, `HdmiOut.DisplayBlankDisabledFeedback` |
| d25 | digital | `HdmiOut.VideoOutputFreezeEnabledFeedback` |
| d26 | digital | `HdmiOut.VideoOutputFreezeDisabledFeedback` |
| a1 | analog | `HdmiOut.ResolutionFeedback` |
| a11 | analog | `HdmiOut.UnderscanFeedback` |
| a12 | analog | `HdmiOut.VideoAttributes.AspectRatioModeFeedback` |
| a21 | analog | `HdmiOut.VideoTimeoutFeedback` |
| a31 | analog | `HdmiOut.VideoAttributes.HorizontalResolutionFeedback` |
| a32 | analog | `HdmiOut.VideoAttributes.VerticalResolutionFeedback` |
| a33 | analog | `HdmiOut.VideoAttributes.FramesPerSecondFeedback` |
| a34 | analog | `HdmiOut.VideoAttributes.AspectRatioFeedback` |
| a41 | analog | `HdmiOut.VideoAttributes.DeepColorFeedback` |
| a42 | analog | `HdmiOut.VideoAttributes.MaximumColorDepthFeedback` |
| a51 | analog | `HdmiOut.VideoAttributes.ColorSpaceFeedback` |
| a52 | analog | `HdmiOut.VideoAttributes.ColorSpaceModeFeedback` |
| a61 | analog | `HdmiOut.HdcpTransmitterModeFeedback` |
| a71 | analog | `HdmiOut.VideoAttributes.HdcpStateFeedback` |
| a81 | analog | `HdmiOut.AudioFormatFeedback` |
| a82 | analog | `HdmiOut.AudioChannelsFeedback` |
| a151 | analog | `HdmiOut.VideoWallModeFeedback` |
| a152 | analog | `HdmiOut.HorizontalBezelCompensationFeedback` |
| a153 | analog | `HdmiOut.VerticalBezelCompensationFeedback` |
| a170 | analog | `HdmiOut.HdrTypeFeedback` |
| s1 | serial | `HdmiOut.NameFeedback` |
| s2 | serial | `HdmiOut.ConnectedDevice.Manufacturer` |
| s3 | serial | `HdmiOut.ConnectedDevice.Name` |
| s4 | serial | `HdmiOut.ConnectedDevice.PreferredTiming` |
| s5 | serial | `HdmiOut.ConnectedDevice.SerialNumber` |
| s7 | serial | `HdmiOut.StreamCec.Received` |

**c06.c01**: `HdmiOut.AutomaticPowerSetting`

| Join | Type | Property that changed in the program |
|---|---|---|
| d5 | digital | `HdmiOut.AutomaticPowerSetting.AutomaticPowerSettingEnabledFeedback` |
| d10 | digital | `HdmiOut.AutomaticPowerSetting.AutomaticPowerSettingDisabledFeedback` |
| d15 | digital | `HdmiOut.AutomaticPowerSetting.VideoStandbyEnabledFeedback` |
| d20 | digital | `HdmiOut.AutomaticPowerSetting.VideoStandbyDisabledFeedback` |
| a5 | analog | `HdmiOut.AutomaticPowerSetting.VideoStandbyTimeoutFeedback` |

**c06.c05**: `HdmiOut.BackgroundImage`

| Join | Type | Property that changed in the program |
|---|---|---|
| d101 | digital | `HdmiOut.BackgroundImage.EnabledFeedback` |
| d102 | digital | `HdmiOut.BackgroundImage.DisabledFeedback` |
| a101 | analog | `HdmiOut.BackgroundImage.RetrievalModeFeedback` |
| a201 | analog | `HdmiOut.BackgroundImage.NoVideoTimeoutFeedback` |
| a301 | analog | `HdmiOut.BackgroundImage.ImageDisplayModeFeedback` |

**c02**: `SourceReceive`

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `SourceReceive.StatisticsEnableFeedback` |
| d2 | digital | `SourceReceive.StatisticsDisableFeedback` |
| a1 | analog | `SourceReceive.RtspPortFeedback` |
| a4 | analog | `SourceReceive.TsPortFeedback` |
| a5 | analog | `SourceReceive.VideoAttributes.HorizontalResolutionFeedback` |
| a6 | analog | `SourceReceive.VideoAttributes.VerticalResolutionFeedback` |
| a7 | analog | `SourceReceive.VideoAttributes.FramesPerSecondFeedback` |
| a8 | analog | `SourceReceive.VideoAttributes.AspectRatioFeedback` |
| a9 | analog | `SourceReceive.AudioFormatFeedback` |
| a10 | analog | `SourceReceive.AudioChannelsFeedback` |
| a11 | analog | `SourceReceive.StreamBitrateFeedback` |
| a20 | analog | `SourceReceive.ActiveStreamBitrateFeedback` |
| s1 | serial | `SourceReceive.StatisticsNumberOfVideoPacketsReceivedFeedback` |
| s2 | serial | `SourceReceive.StatisticsNumberOfVideoPacketsDroppedFeedback` |

## Used by OpenVP

OpenVP's SIMPL# shim (`src/OpenVP.SimplSharp/DmNvx.cs`) simulates DM-NVX endpoints on these joins, and a real NVX that signs on over CIP at the IP ID takes over from the simulation. It uses: s1 `ServerUrl`, s2 `StatusTextFeedback`, s4 `MulticastAddress`, s101 `Name`, a1 `DeviceMode`, a51/a52 `VideoSource` and `ActiveVideoSourceFeedback`, a61/a62 `AudioSource` and `ActiveAudioSourceFeedback`, d1/d2 `Start()`/`Stop()` and their feedback, d4 `DeviceReadyFeedback`, d6/d7 `AudioMute()`/`AudioUnmute()` and their feedback, and `c04.d1` `HdmiIn[1].SyncDetectedFeedback`.

**Not verified:** `HdmiIn[2]`'s component ID was never observed (the sweep only reached `HdmiIn[1]`, component `04`). OpenVP assumes `c05`, the next ID, so `c05.d1` is its sync. Check it against a real two-input NVX (DM-NVX-35x/36x/38x) before relying on it.

## Unknown frames

The probe recorded no unknown frame: nothing on connect, and none while idle. In the sweep run, 2 command frames stayed undecoded. Both are `ComPorts[1].TransmitString`, sent as sub-packet 0x12 in a 0x05 frame: `0B 12 00 73 31 34 35 2D 74 65 73 74` carried "s145-test". Byte 2 looks like the port and the rest is the text; the probe does not decode this form yet. The full record list (676 records) is in the probe's JSON export, kept with the test program outside the repo.