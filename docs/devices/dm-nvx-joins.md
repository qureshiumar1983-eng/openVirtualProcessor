# DM-NVX join map (observed with the CIP device probe)

What a 4-series processor sent to, and accepted from, OpenVP's [CIP device probe](../../README.md#cip-device-probe) signed on in place of a DM-NVX. Everything here was observed on the wire or printed by a test program using the SDK's public API on 2026-12-16. Nothing is taken from Crestron documentation or assemblies.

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

### Component frames (not decoded by the probe)

Properties of the device's components (HDMI input and output, stream transmit and receive, network, USB, XiO routing, DM-NAX routing, test pattern, preview image, text overlay) arrive as frame types 0x05 and 0x12, with sub-packets the probe doesn't decode yet (0x20, 0x41 and 0x35). The probe logged each one as "unknown sub-packet". They are listed below as received. Observed regularities, with no further interpretation:

- **0x05 / sub-packet 0x20, analog form** (`08 20 cc 05 14 jj jj vv vv`): byte 3 is the same for every property of one component. The last two bytes equal the value set, big-endian (for example, 1026 → `0402`). Bytes 6–7 differ between properties of the same component.
- **0x05 / sub-packet 0x20, digital form** (`06 20 cc 03 00 jj hh`): each method call sends two frames that differ only in the last byte. It is `00` in the first frame and `80` in the second.
- **0x05 / sub-packet 0x41** (XioRouting and PreviewImage): bytes 3–6 are `000003E8` for XioRouting and `000003EB` for PreviewImage. The analog form ends in the value big-endian. The digital form again sends a pair that differs only in the top bit of the last byte (`04`/`84`, `00`/`80`).
- **0x12 / sub-packet 0x35** (serials): the string set in the program appears as ASCII at the end of the frame. Byte 4 holds the same component byte as byte 3 of the 0x20 frames (for example, `04` for HdmiIn[1].Name and `06` for HdmiOut.Name).

Component byte (byte 3) by component, as observed: `01` SourceTransmit, `02` SourceReceive, `04` HdmiIn[1], `06` HdmiOut, `07` TextProperties, `0C` TestPatternGenerator, `0F` Network, `12` DmNaxRouting, `1E` UsbInput.

| Property (SDK) | Value set | Frame | Hex |
|---|---|---|---|
| `HdmiIn[1].HdcpCapability` | HdcpSupportOff | 0x05 | `082004051400070000` |
| `HdmiIn[1].HdcpCapability` | HdcpVersionUnknown | 0x05 | `082004051400070000` |
| `HdmiIn[1].HdcpCapability` | Hdcp2xSupport | 0x05 | `082004051400070001` |
| `HdmiIn[1].HdcpCapability` | HdcpAutoSupport | 0x05 | `082004051400070001` |
| `HdmiIn[1].HdcpCapability` | Hdcp1xSupport | 0x05 | `082004051400070002` |
| `HdmiIn[1].HdcpCapability` | Hdcp2_2Support | 0x05 | `082004051400070003` |
| `HdmiIn[1].Name` | s21-test | 0x12 | `00103504000C340000037332312D74657374` |
| `HdmiIn[1].Name` | s21-other | 0x12 | `00113504000D340000037332312D6F74686572` |
| `HdmiOut.VideoTimeout` | 1026 | 0x05 | `082006051400140402` |
| `HdmiOut.VideoTimeout` | 7 | 0x05 | `082006051400140007` |
| `HdmiOut.HdcpTransmitterMode` | AuthenticateToHighestLevel | 0x05 | `0820060514003C0000` |
| `HdmiOut.HdcpTransmitterMode` | FollowInputRequirement | 0x05 | `0820060514003C0001` |
| `HdmiOut.HdcpTransmitterMode` | AlwaysAuthenticate | 0x05 | `0820060514003C0002` |
| `HdmiOut.HdcpTransmitterMode` | NeverAuthenticate | 0x05 | `0820060514003C0003` |
| `HdmiOut.VideoWallMode` | 1028 | 0x05 | `082006051400960404` |
| `HdmiOut.VideoWallMode` | 7 | 0x05 | `082006051400960007` |
| `HdmiOut.HorizontalBezelCompensation` | 1029 | 0x05 | `082006051400970405` |
| `HdmiOut.HorizontalBezelCompensation` | 7 | 0x05 | `082006051400970007` |
| `HdmiOut.VerticalBezelCompensation` | 1030 | 0x05 | `082006051400980406` |
| `HdmiOut.VerticalBezelCompensation` | 7 | 0x05 | `082006051400980007` |
| `HdmiOut.Name` | s31-test | 0x12 | `00103506000C340000037333312D74657374` |
| `HdmiOut.Name` | s31-other | 0x12 | `00113506000D340000037333312D6F74686572` |
| `HdmiOut.Underscan` | 1033 | 0x05 | `0820060514000A0409` |
| `HdmiOut.Underscan` | 7 | 0x05 | `0820060514000A0007` |
| `HdmiOut.Resolution` | Auto | 0x05 | `082006051400000000` |
| `HdmiOut.Resolution` | EDIDPreferredHdmi | 0x05 | `082006051400000000` |
| `HdmiOut.Resolution` | EDIDPreferredDmLite | 0x05 | `082006051400000001` |
| `HdmiOut.Resolution` | Resolution640x480At60Hz | 0x05 | `082006051400000001` |
| `HdmiOut.Resolution` | Resolution480i | 0x05 | `082006051400000002` |
| `HdmiOut.Resolution` | Resolution480p | 0x05 | `082006051400000003` |
| `HdmiOut.Resolution` | Resolution5120x2880pAt25Hz | 0x05 | `082006051400000078` |
| `HdmiOut.Resolution` | Resolution5120x2880pAt30Hz | 0x05 | `082006051400000079` |
| `HdmiOut.Resolution` | None | 0x05 | `082006051400002710` |
| `HdmiOut.VideoOutputTimeoutEnable()` | (call) | 0x05 | `06200603000700` |
| `HdmiOut.VideoOutputTimeoutEnable()` | (call) | 0x05 | `06200603000780` |
| `HdmiOut.VideoOutputTimeoutDisable()` | (call) | 0x05 | `06200603000800` |
| `HdmiOut.VideoOutputTimeoutDisable()` | (call) | 0x05 | `06200603000880` |
| `HdmiOut.VideoOutputFreezeEnable()` | (call) | 0x05 | `06200603001800` |
| `HdmiOut.VideoOutputFreezeEnable()` | (call) | 0x05 | `06200603001880` |
| `HdmiOut.VideoOutputFreezeDisable()` | (call) | 0x05 | `06200603001900` |
| `HdmiOut.VideoOutputFreezeDisable()` | (call) | 0x05 | `06200603001980` |
| `HdmiOut.DisplayBlankEnabled()` | (call) | 0x05 | `06200603000A00` |
| `HdmiOut.DisplayBlankEnabled()` | (call) | 0x05 | `06200603000A80` |
| `HdmiOut.DisplayBlankDisabled()` | (call) | 0x05 | `06200603000B00` |
| `HdmiOut.DisplayBlankDisabled()` | (call) | 0x05 | `06200603000B80` |
| `HdmiOut.BlankEnabled()` | (call) | 0x05 | `06200603000A00` |
| `HdmiOut.BlankEnabled()` | (call) | 0x05 | `06200603000A80` |
| `HdmiOut.BlankDisabled()` | (call) | 0x05 | `06200603000B00` |
| `HdmiOut.BlankDisabled()` | (call) | 0x05 | `06200603000B80` |
| `HdmiOut.OutputEnable()` | (call) | 0x05 | `06200603000100` |
| `HdmiOut.OutputEnable()` | (call) | 0x05 | `06200603000180` |
| `HdmiOut.OutputDisable()` | (call) | 0x05 | `06200603000200` |
| `HdmiOut.OutputDisable()` | (call) | 0x05 | `06200603000280` |
| `SourceTransmit.RtspPort` | 1039 | 0x05 | `08200105140000040F` |
| `SourceTransmit.RtspPort` | 7 | 0x05 | `082001051400000007` |
| `SourceTransmit.TsPort` | 1042 | 0x05 | `082001051400030412` |
| `SourceTransmit.TsPort` | 7 | 0x05 | `082001051400030007` |
| `SourceTransmit.StreamBitrate` | 1043 | 0x05 | `0820010514000A0413` |
| `SourceTransmit.StreamBitrate` | 7 | 0x05 | `0820010514000A0007` |
| `SourceTransmit.StreamType` | PixelPerfectProcessing | 0x05 | `082001051400670000` |
| `SourceTransmit.StreamType` | DmNvxD10D20Series | 0x05 | `082001051400670001` |
| `SourceTransmit.BitrateType` | ConstantBitrate | 0x05 | `082001051400680000` |
| `SourceTransmit.BitrateType` | ABR | 0x05 | `082001051400680001` |
| `SourceTransmit.BitrateType` | VBR | 0x05 | `082001051400680002` |
| `SourceTransmit.MulticastTTL` | 1053 | 0x05 | `0820010514000B041D` |
| `SourceTransmit.MulticastTTL` | 7 | 0x05 | `0820010514000B0007` |
| `SourceTransmit.EnableStatistics()` | (call) | 0x05 | `06200103000000` |
| `SourceTransmit.EnableStatistics()` | (call) | 0x05 | `06200103000080` |
| `SourceTransmit.DisableStatistics()` | (call) | 0x05 | `06200103000100` |
| `SourceTransmit.DisableStatistics()` | (call) | 0x05 | `06200103000180` |
| `SourceTransmit.ResetStatistics()` | (call) | 0x05 | `06200103000200` |
| `SourceTransmit.ResetStatistics()` | (call) | 0x05 | `06200103000280` |
| `SourceTransmit.EnableAdaptiveBitrateMode()` | (call) | 0x05 | `06200103009600` |
| `SourceTransmit.EnableAdaptiveBitrateMode()` | (call) | 0x05 | `06200103009680` |
| `SourceTransmit.DisbleAdaptiveBitrateMode()` | (call) | 0x05 | `06200103009A00` |
| `SourceTransmit.DisbleAdaptiveBitrateMode()` | (call) | 0x05 | `06200103009A80` |
| `SourceReceive.RtspPort` | 1055 | 0x05 | `08200205140000041F` |
| `SourceReceive.RtspPort` | 7 | 0x05 | `082002051400000007` |
| `SourceReceive.EnableStatistics()` | (call) | 0x05 | `06200203000000` |
| `SourceReceive.EnableStatistics()` | (call) | 0x05 | `06200203000080` |
| `SourceReceive.DisableStatistics()` | (call) | 0x05 | `06200203000100` |
| `SourceReceive.DisableStatistics()` | (call) | 0x05 | `06200203000180` |
| `SourceReceive.ResetStatistics()` | (call) | 0x05 | `06200203000200` |
| `SourceReceive.ResetStatistics()` | (call) | 0x05 | `06200203000280` |
| `Network.DiscoveryTtl` | 1071 | 0x05 | `08200F05140063042F` |
| `Network.DiscoveryTtl` | 7 | 0x05 | `08200F051400630007` |
| `UsbInput.Mode` | Local | 0x05 | `08201E0514000A0000` |
| `UsbInput.Mode` | Remote | 0x05 | `08201E0514000A0001` |
| `UsbInput.HostSelection` | UsbFollowsVideo | 0x05 | `08201E0514000C0000` |
| `UsbInput.HostSelection` | UsbC1 | 0x05 | `08201E0514000C0001` |
| `UsbInput.HostSelection` | UsbC2 | 0x05 | `08201E0514000C0002` |
| `UsbInput.TransportMode` | Layer2 | 0x05 | `08201E0514000E0000` |
| `UsbInput.TransportMode` | Layer3 | 0x05 | `08201E0514000E0001` |
| `UsbInput.RemoteDeviceId` | s75-test | 0x12 | `0010351E000C34000A037337352D74657374` |
| `UsbInput.RemoteDeviceId` | s75-other | 0x12 | `0011351E000D34000A037337352D6F74686572` |
| `UsbInput.RemoteDeviceIpAddr` | s76-test | 0x12 | `0010351E000C340018037337362D74657374` |
| `UsbInput.RemoteDeviceIpAddr` | s76-other | 0x12 | `0011351E000D340018037337362D6F74686572` |
| `UsbInput.AutomaticUsbPairingEnabled()` | (call) | 0x05 | `06201E03000400` |
| `UsbInput.AutomaticUsbPairingEnabled()` | (call) | 0x05 | `06201E03000480` |
| `UsbInput.AutomaticUsbPairingDisabled()` | (call) | 0x05 | `06201E03000500` |
| `UsbInput.AutomaticUsbPairingDisabled()` | (call) | 0x05 | `06201E03000580` |
| `UsbInput.MultipleUsbDeviceEnabled()` | (call) | 0x05 | `06201E03000600` |
| `UsbInput.MultipleUsbDeviceEnabled()` | (call) | 0x05 | `06201E03000680` |
| `UsbInput.MultipleUsbDeviceDisabled()` | (call) | 0x05 | `06201E03000700` |
| `UsbInput.MultipleUsbDeviceDisabled()` | (call) | 0x05 | `06201E03000780` |
| `UsbInput.Pair()` | (call) | 0x05 | `06201E03000A00` |
| `UsbInput.Pair()` | (call) | 0x05 | `06201E03000A80` |
| `UsbInput.RemovePairing()` | (call) | 0x05 | `06201E03000B00` |
| `UsbInput.RemovePairing()` | (call) | 0x05 | `06201E03000B80` |
| `XioRouting.VideoOut` | 1077 | 0x05 | `0B41000003E8051400320435` |
| `XioRouting.VideoOut` | 7 | 0x05 | `0B41000003E8051400320007` |
| `XioRouting.AudioOut` | 1078 | 0x05 | `0B41000003E8051402260436` |
| `XioRouting.AudioOut` | 7 | 0x05 | `0B41000003E8051402260007` |
| `XioRouting.UsbOut` | 1079 | 0x05 | `0B41000003E80514041A0437` |
| `XioRouting.UsbOut` | 7 | 0x05 | `0B41000003E80514041A0007` |
| `XioRouting.EnableNaxAudioFollowsVideo()` | (call) | 0x05 | `0941000003E803007E04` |
| `XioRouting.EnableNaxAudioFollowsVideo()` | (call) | 0x05 | `0941000003E803007E84` |
| `XioRouting.DisableNaxAudioFollowsVideo()` | (call) | 0x05 | `0941000003E803008204` |
| `XioRouting.DisableNaxAudioFollowsVideo()` | (call) | 0x05 | `0941000003E803008284` |
| `XioRouting.EnableUsbFollowsVideo()` | (call) | 0x05 | `0941000003E80300E204` |
| `XioRouting.EnableUsbFollowsVideo()` | (call) | 0x05 | `0941000003E80300E284` |
| `XioRouting.DisableUsbFollowsVideo()` | (call) | 0x05 | `0941000003E80300E604` |
| `XioRouting.DisableUsbFollowsVideo()` | (call) | 0x05 | `0941000003E80300E684` |
| `DmNaxRouting.SecondaryAudioMode` | Automatic | 0x05 | `082012051400630000` |
| `DmNaxRouting.SecondaryAudioMode` | Manual | 0x05 | `082012051400630001` |
| `DmNaxRouting.SecondaryAudioMode` | Disabled | 0x05 | `082012051400630002` |
| `DmNaxRouting.PtpClockPriority` | 1082 | 0x05 | `08201205140068043A` |
| `DmNaxRouting.PtpClockPriority` | 7 | 0x05 | `082012051400680007` |
| `DmNaxRouting.EnableSapForce()` | (call) | 0x05 | `06201203000400` |
| `DmNaxRouting.EnableSapForce()` | (call) | 0x05 | `06201203000480` |
| `DmNaxRouting.DisableSapForce()` | (call) | 0x05 | `06201203000900` |
| `DmNaxRouting.DisableSapForce()` | (call) | 0x05 | `06201203000980` |
| `TestPatternGenerator.TestPatternGenerator` | Off | 0x05 | `08200C051400C70000` |
| `TestPatternGenerator.TestPatternGenerator` | SMPTEColorBars | 0x05 | `08200C051400C70001` |
| `TestPatternGenerator.TestPatternGenerator` | Black | 0x05 | `08200C051400C70002` |
| `TestPatternGenerator.TestPatternGenerator` | White | 0x05 | `08200C051400C70003` |
| `TestPatternGenerator.TestPatternGenerator` | VerticalLines | 0x05 | `08200C051400C70004` |
| `TestPatternGenerator.TestPatternGenerator` | Grid | 0x05 | `08200C051400C70005` |
| `TestPatternGenerator.TestPatternGenerator` | ColorBars | 0x05 | `08200C051400C70006` |
| `TestPatternGenerator.TestPatternGenerator` | GreyGradiant | 0x05 | `08200C051400C70007` |
| `TestPatternGenerator.TestPatternGenerator` | RGBGradient | 0x05 | `08200C051400C70008` |
| `TestPatternGenerator.TestPatternGenerator` | FrequencyAdjust | 0x05 | `08200C051400C70009` |
| `TestPatternGenerator.TestPatternResolution` | Resolution3840x2160p60RGB | 0x05 | `08200C051400CC0000` |
| `TestPatternGenerator.TestPatternResolution` | Resolution3840x2160p60Y420 | 0x05 | `08200C051400CC0001` |
| `TestPatternGenerator.TestPatternResolution` | Resolution3840x2160p30RGB | 0x05 | `08200C051400CC0002` |
| `TestPatternGenerator.TestPatternResolution` | Resolution1920x1080p60RGB | 0x05 | `08200C051400CC0003` |
| `TestPatternGenerator.TestPatternResolution` | Resolution720p60RGB | 0x05 | `08200C051400CC0004` |
| `PreviewImage.EnablePreviewImage()` | (call) | 0x05 | `0941000003EB03006400` |
| `PreviewImage.EnablePreviewImage()` | (call) | 0x05 | `0941000003EB03006480` |
| `PreviewImage.DisablePreviewImage()` | (call) | 0x05 | `0941000003EB03006500` |
| `PreviewImage.DisablePreviewImage()` | (call) | 0x05 | `0941000003EB03006580` |
| `TextProperties.Text` | s90-test | 0x12 | `00103507000C340000037339302D74657374` |
| `TextProperties.Text` | s90-other | 0x12 | `00113507000D340000037339302D6F74686572` |
| `TextProperties.Enable()` | (call) | 0x05 | `06200703000000` |
| `TextProperties.Enable()` | (call) | 0x05 | `06200703000080` |
| `TextProperties.Disable()` | (call) | 0x05 | `06200703000100` |
| `TextProperties.Disable()` | (call) | 0x05 | `06200703000180` |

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
| a201 | analog | `Control.UsbModeFeedback` | 1201 → 1201; 0 → 0 |
| a202 | analog | `Control.UsbStatusFeedback` | 1202 → 1202; 0 → 0 |
| a210 | analog | `Control.FanControlFeedback` | 1210 → 1210; 0 → 0 |
| a211 | analog | `Control.FanStatusFeedback` | 1211 → 1211; 0 → 0 |
| a215 | analog | `Control.PointToPointModeFeedback` | 1215 → 1215; 0 → 0 |
| a216 | analog | `Control.PointToPointStatusFeedback` | 1216 → 1216; 0 → 0 |
| s1 | serial | `Control.ServerUrlFeedback` | "fb1" → "fb1"; "" → "" |
| s2 | serial | `Control.StatusTextFeedback` | "fb2" → "fb2"; "" → "" |
| s4 | serial | `Control.MulticastAddressFeedback` | "fb4" → "fb4"; "" → "" |
| s101 | serial | `Control.NameFeedback` | "fb101" → "fb101"; "" → "" |
| s102 | serial | `Control.DanteAes67NameFeedback` | "fb102" → "fb102"; "" → "" |

Sent with no event and no property change in the program:

- digital: 3, 8–9, 13–50, 53–60, 100, 103–110, 200–220
- analog: 2–9, 11–20, 50, 53–54, 56–60, 67–70, 103–110, 200, 203–209, 212–214, 217–220
- serial: 3, 5–20, 100, 103–110

Ranges tested: digital 1–60, 100–110 and 200–220; analog 1–20, 50–70, 100–110 and 200–220; serial 1–20 and 100–110. Component-level feedback (the 0x20/0x41/0x35 forms above) was not sent, because the probe only sends plain device joins.

## Unknown frames

The probe recorded no unknown frame outside the component frames above: nothing on connect, and none while idle. The full record list (676 records) is in the probe's JSON export, kept with the test program outside the repo.