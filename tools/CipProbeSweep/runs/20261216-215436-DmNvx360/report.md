# DmNvx360 join map (CIP probe sweep)

Generated 2026-12-16T22:22:02.3018708-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmNvx360` at IP ID 11, slot 1 |
| Processor | 192.168.2.168: RMC4 Cntrl Eng [v2.8006.00323 (Oct 30 2026), #9E822303] @E-c4426876961b |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 658 commands, 804 feedback sends |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Control.UsbMode` | a201 | analog | Local → 0; Remote → 1 |
| `Control.DspSourceSelect` | a100 | analog | Auto → 0; HdmiIn → 1; Primary → 2 |
| `Control.DeviceMode` | a1 | analog | Receiver → 0; Transmitter → 1 |
| `Control.DanteAudioSource` | a63 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.AudioSource` | a61 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.DmNaxAudioSource` | a65 | analog | Automatic → 0; NoAudioSelected → 0; AudioFollowsVideo → 0; Input1 → 1; Input2 → 2; AnalogAudio → 3; Usbc1 → 11; Usbc2 → 12; eArc → 21 |
| `Control.FanControl` | a210 | analog | Auto → 0; AlwaysOn → 1 |
| `Control.AudioDelay` | a102 | analog | 1010 → 1010; 7 → 7 |
| `Control.VideoSource` | a51 | analog | Disable → 0; Hdmi1 → 1; Hdmi2 → 2; Stream → 3; Usbc1 → 11; Usbc2 → 12 |
| `Control.Name` | s101 | serial | s12-test → s12-test; s12-other → s12-other |
| `Control.AnalogAudioOutputVolume` | a101 | analog | 1013 → 1013; 7 → 7 |
| `Control.PointToPointMode` | a215 | analog | Automatic → 0; Disable → 1 |
| `Control.ServerUrl` | s1 | serial | s16-test → s16-test; s16-other → s16-other |
| `Control.DanteAes67Name` | s102 | serial | s19-test → s19-test; s19-other → s19-other |
| `Control.MulticastAddress` | s4 | serial | s20-test → s20-test; s20-other → s20-other |
| `Control.EnableAutomaticInputRouting` | d51 | digital | call → true, false |
| `Control.DisableAutomaticInputRouting` | d52 | digital | call → true, false |
| `Control.AudioMute` | d6 | digital | call → true, false |
| `Control.AudioUnmute` | d7 | digital | call → true, false |
| `Control.EnableAutomaticInitiation` | d10 | digital | call → true, false |
| `Control.DisableAutomaticInitiation` | d11 | digital | call → true, false |
| `Control.EnableLeds` | d101 | digital | call → true, false |
| `Control.Start` | d1 | digital | call → true, false |
| `Control.DisableLeds` | d102 | digital | call → true, false |
| `Control.Stop` | d2 | digital | call → true, false |

### Frames the probe did not decode

| Property | Set | Frame | Hex |
|---|---|---|---|
| `HdmiIn[1].HdcpCapability` | HdcpSupportOff | 0x05 | `082004051400070000` |
| `HdmiIn[1].HdcpCapability` | HdcpVersionUnknown | 0x05 | `082004051400070000` |
| `HdmiIn[1].HdcpCapability` | Hdcp2xSupport | 0x05 | `082004051400070001` |
| `HdmiIn[1].HdcpCapability` | HdcpAutoSupport | 0x05 | `082004051400070001` |
| `HdmiIn[1].HdcpCapability` | Hdcp1xSupport | 0x05 | `082004051400070002` |
| `HdmiIn[1].HdcpCapability` | Hdcp2_2Support | 0x05 | `082004051400070003` |
| `HdmiIn[1].Name` | s26-test | 0x12 | `00103504000C340000037332362D74657374` |
| `HdmiIn[1].Name` | s26-other | 0x12 | `00113504000D340000037332362D6F74686572` |
| `HdmiIn[1].StreamCec.Send` | s33-test | 0x12 | `00103504000C340001037333332D74657374` |
| `HdmiIn[1].StreamCec.Send` | s33-other | 0x12 | `00113504000D340001037333332D6F74686572` |
| `SourceTransmit.RtspPort` | 1035 | 0x05 | `08200105140000040B` |
| `SourceTransmit.RtspPort` | 7 | 0x05 | `082001051400000007` |
| `SourceTransmit.TsPort` | 1036 | 0x05 | `08200105140003040C` |
| `SourceTransmit.TsPort` | 7 | 0x05 | `082001051400030007` |
| `SourceTransmit.StreamBitrate` | 1039 | 0x05 | `0820010514000A040F` |
| `SourceTransmit.StreamBitrate` | 7 | 0x05 | `0820010514000A0007` |
| `SourceTransmit.StreamType` | PixelPerfectProcessing | 0x05 | `082001051400670000` |
| `SourceTransmit.StreamType` | DmNvxD10D20Series | 0x05 | `082001051400670001` |
| `SourceTransmit.BitrateType` | ConstantBitrate | 0x05 | `082001051400680000` |
| `SourceTransmit.BitrateType` | ABR | 0x05 | `082001051400680001` |
| `SourceTransmit.BitrateType` | VBR | 0x05 | `082001051400680002` |
| `SourceTransmit.MulticastTTL` | 1047 | 0x05 | `0820010514000B0417` |
| `SourceTransmit.MulticastTTL` | 7 | 0x05 | `0820010514000B0007` |
| `SourceTransmit.ResetStatistics` | (empty) | 0x05 | `06200103000200` |
| `SourceTransmit.ResetStatistics` | (empty) | 0x05 | `06200103000280` |
| `SourceTransmit.EnableAdaptiveBitrateMode` | (empty) | 0x05 | `06200103009600` |
| `SourceTransmit.EnableAdaptiveBitrateMode` | (empty) | 0x05 | `06200103009680` |
| `SourceTransmit.DisbleAdaptiveBitrateMode` | (empty) | 0x05 | `06200103009A00` |
| `SourceTransmit.DisbleAdaptiveBitrateMode` | (empty) | 0x05 | `06200103009A80` |
| `SourceTransmit.DisableStatistics` | (empty) | 0x05 | `06200103000100` |
| `SourceTransmit.DisableStatistics` | (empty) | 0x05 | `06200103000180` |
| `SourceTransmit.EnableStatistics` | (empty) | 0x05 | `06200103000000` |
| `SourceTransmit.EnableStatistics` | (empty) | 0x05 | `06200103000080` |
| `Network.DiscoveryTtl` | 1051 | 0x05 | `08200F05140063041B` |
| `Network.DiscoveryTtl` | 7 | 0x05 | `08200F051400630007` |
| `XioRouting.VideoOut` | 1052 | 0x05 | `0B41000003E805140032041C` |
| `XioRouting.VideoOut` | 7 | 0x05 | `0B41000003E8051400320007` |
| `XioRouting.UsbOut` | 1053 | 0x05 | `0B41000003E80514041A041D` |
| `XioRouting.UsbOut` | 7 | 0x05 | `0B41000003E80514041A0007` |
| `XioRouting.AudioOut` | 1055 | 0x05 | `0B41000003E805140226041F` |
| `XioRouting.AudioOut` | 7 | 0x05 | `0B41000003E8051402260007` |
| `XioRouting.EnableNaxAudioFollowsVideo` | (empty) | 0x05 | `0941000003E803007E04` |
| `XioRouting.EnableNaxAudioFollowsVideo` | (empty) | 0x05 | `0941000003E803007E84` |
| `XioRouting.DisableNaxAudioFollowsVideo` | (empty) | 0x05 | `0941000003E803008204` |
| `XioRouting.DisableNaxAudioFollowsVideo` | (empty) | 0x05 | `0941000003E803008284` |
| `XioRouting.EnableUsbFollowsVideo` | (empty) | 0x05 | `0941000003E80300E204` |
| `XioRouting.EnableUsbFollowsVideo` | (empty) | 0x05 | `0941000003E80300E284` |
| `XioRouting.DisableUsbFollowsVideo` | (empty) | 0x05 | `0941000003E80300E604` |
| `XioRouting.DisableUsbFollowsVideo` | (empty) | 0x05 | `0941000003E80300E684` |
| `DmNaxRouting.PtpClockPriority` | 1120 | 0x05 | `082012051400680460` |
| `DmNaxRouting.PtpClockPriority` | 7 | 0x05 | `082012051400680007` |
| `DmNaxRouting.SecondaryAudioMode` | Automatic | 0x05 | `082012051400630000` |
| `DmNaxRouting.SecondaryAudioMode` | Manual | 0x05 | `082012051400630001` |
| `DmNaxRouting.SecondaryAudioMode` | Disabled | 0x05 | `082012051400630002` |
| `DmNaxRouting.EnableSapForce` | (empty) | 0x05 | `06201203000400` |
| `DmNaxRouting.EnableSapForce` | (empty) | 0x05 | `06201203000480` |
| `DmNaxRouting.DisableSapForce` | (empty) | 0x05 | `06201203000900` |
| `DmNaxRouting.DisableSapForce` | (empty) | 0x05 | `06201203000980` |
| `DmNaxRouting.DmNaxTransmit.TxCompensation` | 1123 | 0x05 | `0B2012082001051400630463` |
| `DmNaxRouting.DmNaxTransmit.TxCompensation` | 7 | 0x05 | `0B2012082001051400630007` |
| `DmNaxRouting.DmNaxTransmit.Port` | 1124 | 0x05 | `0B2012082001051400680464` |
| `DmNaxRouting.DmNaxTransmit.Port` | 7 | 0x05 | `0B2012082001051400680007` |
| `DmNaxRouting.DmNaxTransmit.SessionName` | s125-test | 0x12 | `0015351200113501000D3400CC03733132352D74657374` |
| `DmNaxRouting.DmNaxTransmit.SessionName` | s125-other | 0x12 | `0016351200123501000E3400CC03733132352D6F74686572` |
| `DmNaxRouting.DmNaxTransmit.MulticastAddress` | s126-test | 0x12 | `0015351200113501000D3400D603733132362D74657374` |
| `DmNaxRouting.DmNaxTransmit.MulticastAddress` | s126-other | 0x12 | `0016351200123501000E3400D603733132362D6F74686572` |
| `DmNaxRouting.DmNaxTransmit.EnableMute` | (empty) | 0x05 | `09201206200103002700` |
| `DmNaxRouting.DmNaxTransmit.EnableMute` | (empty) | 0x05 | `09201206200103002780` |
| `DmNaxRouting.DmNaxTransmit.DisableMute` | (empty) | 0x05 | `09201206200103002C00` |
| `DmNaxRouting.DmNaxTransmit.DisableMute` | (empty) | 0x05 | `09201206200103002C80` |
| `DmNaxRouting.DmNaxTransmit.EnableAutomaticInitiation` | (empty) | 0x05 | `09201206200103001300` |
| `DmNaxRouting.DmNaxTransmit.EnableAutomaticInitiation` | (empty) | 0x05 | `09201206200103001380` |
| `DmNaxRouting.DmNaxTransmit.DisableAutomaticInitiation` | (empty) | 0x05 | `09201206200103001800` |
| `DmNaxRouting.DmNaxTransmit.DisableAutomaticInitiation` | (empty) | 0x05 | `09201206200103001880` |
| `DmNaxRouting.DmNaxTransmit.StartStream` | (empty) | 0x05 | `09201206200103001D00` |
| `DmNaxRouting.DmNaxTransmit.StartStream` | (empty) | 0x05 | `09201206200103001D80` |
| `DmNaxRouting.DmNaxTransmit.StopStream` | (empty) | 0x05 | `09201206200103002200` |
| `DmNaxRouting.DmNaxTransmit.StopStream` | (empty) | 0x05 | `09201206200103002280` |
| `DmNaxRouting.DmNaxReceive.Port` | 1127 | 0x05 | `0B2012082021051400680467` |
| `DmNaxRouting.DmNaxReceive.Port` | 7 | 0x05 | `0B2012082021051400680007` |
| `DmNaxRouting.DmNaxReceive.SessionName` | s128-test | 0x12 | `0015351200113521000D3400CC03733132382D74657374` |
| `DmNaxRouting.DmNaxReceive.SessionName` | s128-other | 0x12 | `0016351200123521000E3400CC03733132382D6F74686572` |
| `DmNaxRouting.DmNaxReceive.DisableAutomaticInitiation` | (empty) | 0x05 | `09201206202103001800` |
| `DmNaxRouting.DmNaxReceive.DisableAutomaticInitiation` | (empty) | 0x05 | `09201206202103001880` |
| `DmNaxRouting.DmNaxReceive.MulticastAddress` | s129-test | 0x12 | `0015351200113521000D3400D603733132392D74657374` |
| `DmNaxRouting.DmNaxReceive.MulticastAddress` | s129-other | 0x12 | `0016351200123521000E3400D603733132392D6F74686572` |
| `DmNaxRouting.DmNaxReceive.EnableAutomaticInitiation` | (empty) | 0x05 | `09201206202103001300` |
| `DmNaxRouting.DmNaxReceive.EnableAutomaticInitiation` | (empty) | 0x05 | `09201206202103001380` |
| `DmNaxRouting.DmNaxReceive.StartStream` | (empty) | 0x05 | `09201206202103001D00` |
| `DmNaxRouting.DmNaxReceive.StartStream` | (empty) | 0x05 | `09201206202103001D80` |
| `DmNaxRouting.DmNaxReceive.StopStream` | (empty) | 0x05 | `09201206202103002200` |
| `DmNaxRouting.DmNaxReceive.StopStream` | (empty) | 0x05 | `09201206202103002280` |
| `UsbInput.Mode` | Local | 0x05 | `08201E0514000A0000` |
| `UsbInput.Mode` | Remote | 0x05 | `08201E0514000A0001` |
| `UsbInput.TransportMode` | Layer2 | 0x05 | `08201E0514000E0000` |
| `UsbInput.TransportMode` | Layer3 | 0x05 | `08201E0514000E0001` |
| `UsbInput.RemoteDeviceId` | s132-test | 0x12 | `0011351E000D34000A03733133322D74657374` |
| `UsbInput.RemoteDeviceId` | s132-other | 0x12 | `0012351E000E34000A03733133322D6F74686572` |
| `UsbInput.RemoteDeviceIpAddr` | s133-test | 0x12 | `0011351E000D34001803733133332D74657374` |
| `UsbInput.RemoteDeviceIpAddr` | s133-other | 0x12 | `0012351E000E34001803733133332D6F74686572` |
| `UsbInput.HostSelection` | UsbFollowsVideo | 0x05 | `08201E0514000C0000` |
| `UsbInput.HostSelection` | UsbC1 | 0x05 | `08201E0514000C0001` |
| `UsbInput.HostSelection` | UsbC2 | 0x05 | `08201E0514000C0002` |
| `UsbInput.AutomaticUsbPairingEnabled` | (empty) | 0x05 | `06201E03000400` |
| `UsbInput.AutomaticUsbPairingEnabled` | (empty) | 0x05 | `06201E03000480` |
| `UsbInput.AutomaticUsbPairingDisabled` | (empty) | 0x05 | `06201E03000500` |
| `UsbInput.AutomaticUsbPairingDisabled` | (empty) | 0x05 | `06201E03000580` |
| `UsbInput.MultipleUsbDeviceEnabled` | (empty) | 0x05 | `06201E03000600` |
| `UsbInput.MultipleUsbDeviceEnabled` | (empty) | 0x05 | `06201E03000680` |
| `UsbInput.MultipleUsbDeviceDisabled` | (empty) | 0x05 | `06201E03000700` |
| `UsbInput.MultipleUsbDeviceDisabled` | (empty) | 0x05 | `06201E03000780` |
| `UsbInput.Pair` | (empty) | 0x05 | `06201E03000A00` |
| `UsbInput.Pair` | (empty) | 0x05 | `06201E03000A80` |
| `UsbInput.RemovePairing` | (empty) | 0x05 | `06201E03000B00` |
| `UsbInput.RemovePairing` | (empty) | 0x05 | `06201E03000B80` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | ScrollLockScrollLock | 0x05 | `0B201E082001051400680000` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlF1F1 | 0x05 | `0B201E082001051400680001` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlF2F2 | 0x05 | `0B201E082001051400680002` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlF3F3 | 0x05 | `0B201E082001051400680003` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlTabTab | 0x05 | `0B201E082001051400680004` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlArrowUpArrowUp | 0x05 | `0B201E082001051400680005` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlArrowDownArrowDown | 0x05 | `0B201E082001051400680006` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlArrowLeftArrowLeft | 0x05 | `0B201E082001051400680007` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CtrlArrowRightArrowRight | 0x05 | `0B201E082001051400680008` |
| `UsbInput.UsbHotKey.EnterCaptureModeKey` | CustomKeyStroke | 0x05 | `0B201E082001051400680009` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | EnterOrEscape | 0x05 | `0B201E0820010514006D0000` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlF1 | 0x05 | `0B201E0820010514006D0001` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlF2 | 0x05 | `0B201E0820010514006D0002` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlF3 | 0x05 | `0B201E0820010514006D0003` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlTab | 0x05 | `0B201E0820010514006D0004` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlArrowUp | 0x05 | `0B201E0820010514006D0005` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlArrowDown | 0x05 | `0B201E0820010514006D0006` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlArrowLeft | 0x05 | `0B201E0820010514006D0007` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CtrlArrowRight | 0x05 | `0B201E0820010514006D0008` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | CustomKeyStroke | 0x05 | `0B201E0820010514006D0009` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | EnterWithoutEscape | 0x05 | `0B201E0820010514006D000A` |
| `UsbInput.UsbHotKey.ExitCaptureModeKey` | EscapeWithoutEnter | 0x05 | `0B201E0820010514006D000B` |
| `UsbInput.UsbHotKey.EnableHotKey` | (empty) | 0x05 | `09201E06200103000400` |
| `UsbInput.UsbHotKey.EnableHotKey` | (empty) | 0x05 | `09201E06200103000480` |
| `UsbInput.UsbHotKey.DisableHotKey` | (empty) | 0x05 | `09201E06200103000900` |
| `UsbInput.UsbHotKey.DisableHotKey` | (empty) | 0x05 | `09201E06200103000980` |
| `PreviewImage.EnablePreviewImage` | (empty) | 0x05 | `0941000003EB03006400` |
| `PreviewImage.EnablePreviewImage` | (empty) | 0x05 | `0941000003EB03006480` |
| `PreviewImage.DisablePreviewImage` | (empty) | 0x05 | `0941000003EB03006500` |
| `PreviewImage.DisablePreviewImage` | (empty) | 0x05 | `0941000003EB03006580` |
| `PreviewImage.PreviewImages.BaseFileName` | s139-test | 0x12 | `001842000003EB00113502000D34003203733133392D74657374` |
| `PreviewImage.PreviewImages.BaseFileName` | s139-other | 0x12 | `001942000003EB00123502000E34003203733133392D6F74686572` |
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
| `ComPorts[1].TransmitString` | s145-test | 0x05 | `0E20080B1200733134352D74657374` |
| `ComPorts[1].TransmitString` | s145-other | 0x05 | `0F20080C1200733134352D6F74686572` |
| `ComPorts[1].RTS` | true | 0x05 | `06200803000000` |
| `ComPorts[1].RTS` | false | 0x05 | `06200803000080` |
| `ComPorts[1].BREAK` | true | 0x05 | `06200803000C00` |
| `ComPorts[1].BREAK` | false | 0x05 | `06200803000C80` |
| `ComPorts[1].SendShortBreak` | (empty) | 0x05 | `06200803000200` |
| `TextProperties.Text` | s155-test | 0x12 | `00113507000D34000003733135352D74657374` |
| `TextProperties.Text` | s155-other | 0x12 | `00123507000E34000003733135352D6F74686572` |
| `TextProperties.Enable` | (empty) | 0x05 | `06200703000000` |
| `TextProperties.Enable` | (empty) | 0x05 | `06200703000080` |
| `HdmiOut.VideoTimeout` | 1168 | 0x05 | `082006051400140490` |
| `HdmiOut.VideoTimeout` | 7 | 0x05 | `082006051400140007` |
| `TextProperties.Disable` | (empty) | 0x05 | `06200703000100` |
| `TextProperties.Disable` | (empty) | 0x05 | `06200703000180` |
| `HdmiOut.HdcpTransmitterMode` | AuthenticateToHighestLevel | 0x05 | `0820060514003C0000` |
| `HdmiOut.HdcpTransmitterMode` | FollowInputRequirement | 0x05 | `0820060514003C0001` |
| `HdmiOut.HdcpTransmitterMode` | AlwaysAuthenticate | 0x05 | `0820060514003C0002` |
| `HdmiOut.HdcpTransmitterMode` | NeverAuthenticate | 0x05 | `0820060514003C0003` |
| `HdmiOut.VideoWallMode` | 1170 | 0x05 | `082006051400960492` |
| `HdmiOut.VideoWallMode` | 7 | 0x05 | `082006051400960007` |
| `HdmiOut.HorizontalBezelCompensation` | 1171 | 0x05 | `082006051400970493` |
| `HdmiOut.HorizontalBezelCompensation` | 7 | 0x05 | `082006051400970007` |
| `HdmiOut.VerticalBezelCompensation` | 1172 | 0x05 | `082006051400980494` |
| `HdmiOut.VerticalBezelCompensation` | 7 | 0x05 | `082006051400980007` |
| `HdmiOut.Name` | s173-test | 0x12 | `00113506000D34000003733137332D74657374` |
| `HdmiOut.Name` | s173-other | 0x12 | `00123506000E34000003733137332D6F74686572` |
| `HdmiOut.Underscan` | 1175 | 0x05 | `0820060514000A0497` |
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
| `HdmiOut.VideoOutputTimeoutDisable` | (empty) | 0x05 | `06200603000800` |
| `HdmiOut.VideoOutputTimeoutDisable` | (empty) | 0x05 | `06200603000880` |
| `HdmiOut.VideoOutputFreezeEnable` | (empty) | 0x05 | `06200603001800` |
| `HdmiOut.VideoOutputFreezeEnable` | (empty) | 0x05 | `06200603001880` |
| `HdmiOut.VideoOutputFreezeDisable` | (empty) | 0x05 | `06200603001900` |
| `HdmiOut.VideoOutputFreezeDisable` | (empty) | 0x05 | `06200603001980` |
| `HdmiOut.DisplayBlankEnabled` | (empty) | 0x05 | `06200603000A00` |
| `HdmiOut.DisplayBlankEnabled` | (empty) | 0x05 | `06200603000A80` |
| `HdmiOut.DisplayBlankDisabled` | (empty) | 0x05 | `06200603000B00` |
| `HdmiOut.DisplayBlankDisabled` | (empty) | 0x05 | `06200603000B80` |
| `HdmiOut.BlankEnabled` | (empty) | 0x05 | `06200603000A00` |
| `HdmiOut.BlankEnabled` | (empty) | 0x05 | `06200603000A80` |
| `HdmiOut.BlankDisabled` | (empty) | 0x05 | `06200603000B00` |
| `HdmiOut.BlankDisabled` | (empty) | 0x05 | `06200603000B80` |
| `HdmiOut.OutputEnable` | (empty) | 0x05 | `06200603000100` |
| `HdmiOut.OutputEnable` | (empty) | 0x05 | `06200603000180` |
| `HdmiOut.OutputDisable` | (empty) | 0x05 | `06200603000200` |
| `HdmiOut.OutputDisable` | (empty) | 0x05 | `06200603000280` |
| `HdmiOut.VideoOutputTimeoutEnable` | (empty) | 0x05 | `06200603000700` |
| `HdmiOut.VideoOutputTimeoutEnable` | (empty) | 0x05 | `06200603000780` |
| `HdmiOut.AutomaticPowerSetting.VideoStandbyTimeout` | 1181 | 0x05 | `0B200608200105140004049D` |
| `HdmiOut.AutomaticPowerSetting.VideoStandbyTimeout` | 7 | 0x05 | `0B2006082001051400040007` |
| `HdmiOut.AutomaticPowerSetting.EnableAutomaticPowerSetting` | (empty) | 0x05 | `09200606200103000400` |
| `HdmiOut.AutomaticPowerSetting.EnableAutomaticPowerSetting` | (empty) | 0x05 | `09200606200103000480` |
| `HdmiOut.AutomaticPowerSetting.DisableAutomaticPowerSetting` | (empty) | 0x05 | `09200606200103000900` |
| `HdmiOut.AutomaticPowerSetting.DisableAutomaticPowerSetting` | (empty) | 0x05 | `09200606200103000980` |
| `HdmiOut.AutomaticPowerSetting.EnableVideoStandby` | (empty) | 0x05 | `09200606200103000E00` |
| `HdmiOut.AutomaticPowerSetting.EnableVideoStandby` | (empty) | 0x05 | `09200606200103000E80` |
| `HdmiOut.AutomaticPowerSetting.DisableVideoStandby` | (empty) | 0x05 | `09200606200103001300` |
| `HdmiOut.AutomaticPowerSetting.DisableVideoStandby` | (empty) | 0x05 | `09200606200103001380` |
| `HdmiOut.BackgroundImage.RetrievalMode` | LocalDevice | 0x05 | `0B2006082005051400640000` |
| `HdmiOut.BackgroundImage.RetrievalMode` | RemoteServer | 0x05 | `0B2006082005051400640001` |
| `HdmiOut.BackgroundImage.NoVideoTimeout` | 1183 | 0x05 | `0B2006082005051400C8049F` |
| `HdmiOut.BackgroundImage.NoVideoTimeout` | 7 | 0x05 | `0B2006082005051400C80007` |
| `HdmiOut.BackgroundImage.ImageDisplayMode` | MaintainAspectRatio | 0x05 | `0B20060820050514012C0000` |
| `HdmiOut.BackgroundImage.ImageDisplayMode` | Stretch | 0x05 | `0B20060820050514012C0001` |
| `HdmiOut.BackgroundImage.ImageDisplayMode` | OneToOne | 0x05 | `0B20060820050514012C0002` |
| `HdmiOut.BackgroundImage.Enable` | (empty) | 0x05 | `09200606200503006400` |
| `HdmiOut.BackgroundImage.Enable` | (empty) | 0x05 | `09200606200503006480` |
| `HdmiOut.BackgroundImage.Disable` | (empty) | 0x05 | `09200606200503006500` |
| `HdmiOut.BackgroundImage.Disable` | (empty) | 0x05 | `09200606200503006580` |
| `HdmiOut.VideoAttributes.MaximumColorDepth` | Undetermined | 0x05 | `082006051400290000` |
| `HdmiOut.VideoAttributes.MaximumColorDepth` | EightBitMode | 0x05 | `082006051400290008` |
| `HdmiOut.VideoAttributes.MaximumColorDepth` | TenBitMode | 0x05 | `08200605140029000A` |
| `HdmiOut.VideoAttributes.MaximumColorDepth` | TwelveBitMode | 0x05 | `08200605140029000C` |
| `HdmiOut.VideoAttributes.AspectRatioMode` | MaintainAspectRatio | 0x05 | `0820060514000B0000` |
| `HdmiOut.VideoAttributes.AspectRatioMode` | StretchToFit | 0x05 | `0820060514000B0001` |
| `HdmiOut.VideoAttributes.AspectRatioMode` | PixelMapping | 0x05 | `0820060514000B0002` |
| `HdmiOut.VideoAttributes.AspectRatioMode` | Zoom | 0x05 | `0820060514000B0003` |
| `HdmiOut.StreamCec.Send` | s187-test | 0x12 | `00113506000D34000503733138372D74657374` |
| `HdmiOut.StreamCec.Send` | s187-other | 0x12 | `00123506000E34000503733138372D6F74686572` |
| `SourceReceive.RtspPort` | 1188 | 0x05 | `0820020514000004A4` |
| `SourceReceive.RtspPort` | 7 | 0x05 | `082002051400000007` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | Unknown | 0x05 | `082006051400330000` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | Auto | 0x05 | `082006051400330000` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | RGB | 0x05 | `082006051400330001` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | YCbCr | 0x05 | `082006051400330002` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | Y444 | 0x05 | `082006051400330002` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | Y422 | 0x05 | `082006051400330003` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | Y420 | 0x05 | `082006051400330004` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | ForceRGBFullRange | 0x05 | `082006051400330005` |
| `HdmiOut.VideoAttributes.ColorSpaceMode` | ForceRGBLimitedRange | 0x05 | `082006051400330006` |
| `SourceReceive.DisableStatistics` | (empty) | 0x05 | `06200203000100` |
| `SourceReceive.DisableStatistics` | (empty) | 0x05 | `06200203000180` |
| `SourceReceive.EnableStatistics` | (empty) | 0x05 | `06200203000000` |
| `SourceReceive.EnableStatistics` | (empty) | 0x05 | `06200203000080` |
| `SourceReceive.ResetStatistics` | (empty) | 0x05 | `06200203000200` |
| `SourceReceive.ResetStatistics` | (empty) | 0x05 | `06200203000280` |

### Set in the program, nothing on the wire

- `Control.BtsAudioSource`
- `Control.eArcAudioSource`
- `Control.StreamingBuffer`: Attempt to set UShortValue of NullSig
- `Control.SessionInitiation`: Attempt to read UShortValue of NullSig
- `Control.Password`: Attempt to set StringValue of NullSig
- `Control.StreamingTransportMode`: Attempt to read UShortValue of NullSig
- `Control.UserName`: Attempt to set StringValue of NullSig
- `HdmiIn[1].HdcpSupportedLevel`
- `Control.Pause`: Attempt to set BoolValue of NullSig
- `HdmiIn[1].RtspFileName`: Attempt to set StringValue of NullSig
- `HdmiIn[1].RtspSessionName`: Attempt to set StringValue of NullSig
- `HdmiIn[1].MulticastTTL`: Attempt to set UShortValue of NullSig
- `HdmiIn[1].EncryptionMode`: Attempt to set UShortValue of NullSig
- `HdmiIn[1].HdcpSupportOn`
- `HdmiIn[1].HdcpSupportOff`
- `HdmiIn[1].VideoAttributes.MaximumColorDepth`
- `HdmiIn[1].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiIn[1].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-NVX-360 IP-ID-11
- `SourceTransmit.RtpVideoPort`: Attempt to set UShortValue of NullSig
- `SourceTransmit.RtpAudioPort`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Volume`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Bass`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Treble`: Attempt to set UShortValue of NullSig
- `SourceTransmit.Delay`: Attempt to set UShortValue of NullSig
- `SourceTransmit.ScreenSelection`: Attempt to set UShortValue of NullSig
- `SourceTransmit.RtspSessionName`: Attempt to set StringValue of NullSig
- `SourceTransmit.RtspFileName`: Attempt to set StringValue of NullSig
- `SourceTransmit.EncryptionMode`: Attempt to set UShortValue of NullSig
- `SourceTransmit.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-NVX-360 IP-ID-11
- `XioRouting.OutputName`: Attempt to set StringValue of NullSig
- `XioRouting.EnableAutomaticRouting`
- `XioRouting.DisableAutomaticRouting`
- `XioRouting.Input[1].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[4].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[5].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[3].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[6].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[2].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[7].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[8].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[11].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[9].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[10].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[12].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[13].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[14].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[15].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[16].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[17].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[18].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[19].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[20].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[21].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[22].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[23].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[24].Name`: Attempt to set StringValue of NullSig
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
- `XioRouting.Input[38].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[40].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[37].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[41].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[42].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[36].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[39].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[43].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[46].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[44].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[45].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[47].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[51].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[50].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[52].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[53].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[54].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[48].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[55].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[49].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[56].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[57].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[58].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[59].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[60].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[61].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[63].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[62].Name`: Attempt to set StringValue of NullSig
- `XioRouting.Input[64].Name`: Attempt to set StringValue of NullSig
- `DmNaxRouting.TsReferenceClockValue`: Attempt to set StringValue of NullSig
- `DmNaxRouting.DmNaxTransmit.EnableEncryption`: Attempt to set BoolValue of NullSig
- `DmNaxRouting.DmNaxTransmit.DisableEncryption`: Attempt to set BoolValue of NullSig
- `DmNaxRouting.DmNaxReceive.EnableEncryption`: Attempt to set BoolValue of NullSig
- `DmNaxRouting.DmNaxReceive.DisableEncryption`: Attempt to set BoolValue of NullSig
- `UsbInput.UsbHotKey.ExitCaptureModeCustomKey`: Invalid key stroke - specified, refer eKeyUsbScanCodeMap enum for valid key strokes.
- `UsbInput.UsbHotKey.EnterCaptureModeCustomKey`: Invalid key stroke - specified, refer eKeyUsbScanCodeMap enum for valid key strokes.
- `IROutputPorts[1].ThrowExceptionOnSendErrors`
- `IROutputPorts[1].UnloadIRDriver`: No IR Drivers Loaded
- `IROutputPorts[1].UnloadAllIRDrivers`
- `IROutputPorts[1].Release`
- `IROutputPorts[1].ParentDevice.ThrowExceptionOnSendErrors`
- `IROutputPorts[1].SendParametersToDevice`: IP-ID-11.Slot-09.Port-01 does not currently support sending of parameters
- `IROutputPorts[1].ParentDevice.SendParametersToDevice`: IP-ID-11.Slot-09 does not currently support sending of parameters
- `IROutputPorts[2].ThrowExceptionOnSendErrors`
- `IROutputPorts[2].UnloadIRDriver`: No IR Drivers Loaded
- `IROutputPorts[2].UnloadAllIRDrivers`
- `IROutputPorts[2].Release`
- `IROutputPorts[2].SendParametersToDevice`: IP-ID-11.Slot-09.Port-02 does not currently support sending of parameters
- `ComPorts[1].EnableFeedback`: Specified method is not supported.
- `ComPorts[1].ThrowExceptionOnSendErrors`
- `ComPorts[1].SendParametersToDevice`: IP-ID-11.Slot-08.COM-01 does not currently support sending of parameters
- `ComPorts[1].ParentDevice.ThrowExceptionOnSendErrors`
- `ComPorts[1].ParentDevice.SendParametersToDevice`: IP-ID-11.Slot-08 does not currently support sending of parameters
- `TextProperties.FontFace`: Attempt to set UShortValue of NullSig
- `TextProperties.FontDecoration`: Attempt to set UShortValue of NullSig
- `TextProperties.FontSize`: Attempt to set UShortValue of NullSig
- `TextProperties.ScrollRate`: Attempt to set UShortValue of NullSig
- `TextProperties.FontColorStandard`: Attempt to read UShortValue of NullSig
- `TextProperties.BackgroundColorStandard`: Attempt to read UShortValue of NullSig
- `TextProperties.BackgroundColor`: Attempt to set StringValue of NullSig
- `TextProperties.FontColorTransparency`: Attempt to set UShortValue of NullSig
- `TextProperties.BackgroundTransparency`: Attempt to set UShortValue of NullSig
- `TextProperties.FontColorCustom`: Attempt to set StringValue of NullSig
- `TextProperties.BackgroundColorCustom`: Attempt to set StringValue of NullSig
- `TextProperties.FontColor`: Attempt to set StringValue of NullSig
- `TextProperties.XPosition`: Attempt to set UShortValue of NullSig
- `TextProperties.Location`: Attempt to read UShortValue of NullSig
- `TextProperties.Transparency`: Attempt to set UShortValue of NullSig
- `TextProperties.ScrollEnable`
- `TextProperties.YPosition`: Attempt to set UShortValue of NullSig
- `TextProperties.ScrollDisable`
- `TextProperties.DropShadowEnable`
- `TextProperties.DropShadowDisable`
- `HdmiOut.HdcpMode`: Object reference not set to an instance of an object.
- `HdmiOut.RtspFileName`: Attempt to set StringValue of NullSig
- `HdmiOut.MulticastTTL`: Attempt to set UShortValue of NullSig
- `HdmiOut.RtspSessionName`: Attempt to set StringValue of NullSig
- `HdmiOut.EncryptionMode`: Attempt to set UShortValue of NullSig
- `HdmiOut.ForceHdcpEnable`
- `HdmiOut.ForceHdcpDisable`
- `HdmiOut.HdcpSupportOff`
- `HdmiOut.HdcpSupportOn`
- `SourceReceive.RtpVideoPort`: Attempt to set UShortValue of NullSig
- `SourceReceive.TsPort`: Attempt to set UShortValue of NullSig
- `SourceReceive.RtpAudioPort`: Attempt to set UShortValue of NullSig
- `SourceReceive.Volume`: Attempt to set UShortValue of NullSig
- `SourceReceive.StreamBitrate`: Attempt to set UShortValue of NullSig
- `SourceReceive.Bass`: Attempt to set UShortValue of NullSig
- `SourceReceive.Treble`: Attempt to set UShortValue of NullSig
- `SourceReceive.StreamType`: Attempt to set UShortValue of NullSig
- `SourceReceive.Delay`: Attempt to set UShortValue of NullSig
- `SourceReceive.BitrateType`: Attempt to set UShortValue of NullSig
- `SourceReceive.ScreenSelection`: Attempt to set UShortValue of NullSig
- `SourceReceive.RtspSessionName`: Attempt to set StringValue of NullSig
- `SourceReceive.EncryptionMode`: Attempt to set UShortValue of NullSig
- `SourceReceive.MulticastTTL`: Attempt to set UShortValue of NullSig
- `SourceReceive.DisbleAdaptiveBitrateMode`: Attempt to set BoolValue of NullSig
- `SourceReceive.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-NVX-360 IP-ID-11
- `SourceReceive.EnableAdaptiveBitrateMode`: Attempt to set BoolValue of NullSig
- `SourceReceive.RtspFileName`: Attempt to set StringValue of NullSig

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

Sent with no property change in the program:

- digital: 3, 8-9, 13-50, 53-100, 103-120, 200-220
- analog: 2-9, 11-50, 53-54, 56-60, 67-99, 103-120, 200, 203-209, 212-214, 217-220
- serial: 3, 5-49, 52-100, 103-120

## Unknown frames not caused by a command

(none)
