# DmTx4kz302C join map (CIP probe sweep)

Generated 2027-01-01T22:22:42.5471008-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `DmTx4kz302C` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 175 commands, 419 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c04 | `DisplayPortInput` |
| c02 | `HdmiInputs[1]` |
| c03 | `HdmiInputs[2]` |
| c05 | `ComPorts[1]` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Device.VideoSource` | a3 | analog | Auto → 0; Hdmi1 → 1; Hdmi2 → 2; Vga → 3; DisplayPort → 3; AllDisabled → 4 |
| `DisplayPortInput.HdcpCapability` | c04.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `UsbPort.Control` | s81 | serial | s4-test → s4-test; s4-other → s4-other |
| `UsbPort.Message` | s30 | serial | s5-test → s5-test; s5-other → s5-other |
| `DmOutput.HdcpTransmitterMode` | a529 | analog | FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `HdmiOutput.HdcpTransmitterMode` | a729 | analog | FollowInput → 1; ForceHighest → 2; NeverAuthenticate → 3 |
| `HdmiInputs[1].HdcpCapability` | c02.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `HdmiInputs[2].HdcpCapability` | c03.a468 | analog | HdcpSupportOff → 0; HdcpVersionUnknown → 0; Hdcp2xSupport → 1; HdcpAutoSupport → 1; Hdcp1xSupport → 2; Hdcp2_2Support → 3 |
| `ComPorts[1].RTS` | c05.d1 | digital | true → true; false → false |
| `ComPorts[1].BREAK` | c05.d13 | digital | true → true; false → false |
| `ComPorts[1].SendShortBreak` | c05.d3 | digital | call → true |
| `DmOutput.StreamCec.Send` | s384 | serial | s27-test → s27-test; s27-other → s27-other |
| `HdmiOutput.StreamCec.Send` | s584 | serial | s28-test → s28-test; s28-other → s28-other |
| `HdmiInputs[1].StreamCec.Send` | c02.s281 | serial | s29-test → s29-test; s29-other → s29-other |
| `HdmiInputs[2].StreamCec.Send` | c03.s281 | serial | s33-test → s33-test; s33-other → s33-other |

### Frames the probe did not decode

| Property | Set | Frame | Hex |
|---|---|---|---|
| `ComPorts[1].TransmitString` | s16-test | 0x05 | `0A12007331362D74657374` |
| `ComPorts[1].TransmitString` | s16-other | 0x05 | `0B12007331362D6F74686572` |
| `ComPorts[1].Send(serial)` | m21-test | 0x05 | `0A12006D32312D74657374` |
| `ComPorts[1].Send(serial)` | m21-other | 0x05 | `0B12006D32312D6F74686572` |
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
| `IROutputPorts[1].SendSerialData(serial)` | m25-test | 0x05 | `0E1600030040006D32352D74657374` |
| `IROutputPorts[1].SendSerialData(serial)` | m25-other | 0x05 | `0F1600030040006D32352D6F74686572` |

### Set in the program, nothing on the wire

- `Device.AudioSource`: Attempt to read UShortValue of NullSig
- `DmOutput.DmPassThroughModeEnabled`: Attempt to set BoolValue of NullSig
- `DmOutput.DmPassThroughModeDisabled`: Attempt to set BoolValue of NullSig
- `HdmiInputs[1].OverscanMode`
- `HdmiInputs[1].SourcePriority`
- `HdmiInputs[1].HdcpSupportOn`
- `HdmiInputs[1].HdcpSupportOff`
- `HdmiInputs[2].OverscanMode`
- `HdmiInputs[2].SourcePriority`
- `HdmiInputs[2].HdcpSupportOn`
- `HdmiInputs[2].HdcpSupportOff`
- `ComPorts[1].EnableFeedback`: Specified method is not supported.
- `ComPorts[1].ThrowExceptionOnSendErrors`
- `ComPorts[1].SendParametersToDevice`: IP-ID-11.Slot-05.COM-01 does not currently support sending of parameters
- `IROutputPorts[1].ThrowExceptionOnSendErrors`
- `IROutputPorts[1].SetIRSerialSpec(enum, enum, enum, enum, encoding)`
- `IROutputPorts[1].Release`
- `IROutputPorts[1].SendParametersToDevice`: IP-ID-11.Slot-06.Port-01 does not currently support sending of parameters
- `DisplayPortInput.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-TX-4KZ-302-C IP-ID-11 - DisplayPort Input
- `HdmiInputs[1].VideoAttributes.MaximumColorDepth`
- `HdmiInputs[1].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[1].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-TX-4KZ-302-C IP-ID-11 - Hdmi Input
- `HdmiInputs[2].VideoAttributes.MaximumColorDepth`
- `HdmiInputs[2].VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiInputs[2].VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for DM-TX-4KZ-302-C IP-ID-11 - Hdmi Input

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d109 | digital | `UsbPort.DeviceDetectedFeedback` |
| d126 | digital | `UsbPort.HostDeviceDetectedFeedback` |
| d478 | digital | `DmOutput.HotplugDetectedFeedback` |
| d481 | digital | `DmOutput.DisabledByHdcpFeedback` |
| d681 | digital | `HdmiOutput.DisabledByHdcpFeedback` |
| d792 | digital | `DmOutput.StreamCec.ErrorFeedback` |
| d1192 | digital | `HdmiOutput.StreamCec.ErrorFeedback` |
| a3 | analog | `Device.VideoSourceFeedback` |
| a105 | analog | `UsbPort.DeviceCountFeedback` |
| a524 | analog | `DmOutput.ConnectedDevice.LipSyncFeedback` |
| a560 | analog | `DmOutput.AudioChannelsFeedback` |
| a724 | analog | `HdmiOutput.ConnectedDevice.LipSyncFeedback` |
| a760 | analog | `HdmiOutput.AudioChannelsFeedback` |
| s30 | serial | `UsbPort.MessageFeedback` |
| s43 | serial | `HdmiInputs[1].EdidNameFeedback` |
| s63 | serial | `Device.VgaInEdidNameFeedback` |
| s81 | serial | `UsbPort.ControlFeedback` |
| s243 | serial | `DmOutput.ConnectedDevice.Manufacturer` |
| s244 | serial | `DmOutput.ConnectedDevice.Name` |
| s245 | serial | `DmOutput.ConnectedDevice.PreferredTiming` |
| s246 | serial | `DmOutput.ConnectedDevice.SerialNumber` |
| s343 | serial | `HdmiOutput.ConnectedDevice.Manufacturer` |
| s344 | serial | `HdmiOutput.ConnectedDevice.Name` |
| s345 | serial | `HdmiOutput.ConnectedDevice.PreferredTiming` |
| s346 | serial | `HdmiOutput.ConnectedDevice.SerialNumber` |
| s385 | serial | `DmOutput.StreamCec.Received` |
| s585 | serial | `HdmiOutput.StreamCec.Received` |
| c02.d404 | digital | `HdmiInputs[1].SyncDetectedFeedback` |
| c02.d405 | digital | `HdmiInputs[1].VideoAttributes.InterlacedFeedback` |
| c02.d406 | digital | `HdmiInputs[1].VideoAttributes.HdcpActiveFeedback` |
| c02.d591 | digital | `HdmiInputs[1].StreamCec.ErrorFeedback` |
| c02.a402 | analog | `HdmiInputs[1].VideoAttributes.HorizontalResolutionFeedback` |
| c02.a403 | analog | `HdmiInputs[1].VideoAttributes.VerticalResolutionFeedback` |
| c02.a404 | analog | `HdmiInputs[1].VideoAttributes.FramesPerSecondFeedback` |
| c02.a405 | analog | `HdmiInputs[1].VideoAttributes.AspectRatioFeedback` |
| c02.a468 | analog | `HdmiInputs[1].HdcpCapabilityFeedback` |
| c02.a531 | analog | `HdmiInputs[1].AudioChannelsFeedback` |
| c02.s282 | serial | `HdmiInputs[1].StreamCec.Received` |
| c03.d404 | digital | `HdmiInputs[2].SyncDetectedFeedback` |
| c03.d405 | digital | `HdmiInputs[2].VideoAttributes.InterlacedFeedback` |
| c03.d406 | digital | `HdmiInputs[2].VideoAttributes.HdcpActiveFeedback` |
| c03.d591 | digital | `HdmiInputs[2].StreamCec.ErrorFeedback` |
| c03.a402 | analog | `HdmiInputs[2].VideoAttributes.HorizontalResolutionFeedback` |
| c03.a403 | analog | `HdmiInputs[2].VideoAttributes.VerticalResolutionFeedback` |
| c03.a404 | analog | `HdmiInputs[2].VideoAttributes.FramesPerSecondFeedback` |
| c03.a405 | analog | `HdmiInputs[2].VideoAttributes.AspectRatioFeedback` |
| c03.a468 | analog | `HdmiInputs[2].HdcpCapabilityFeedback` |
| c03.a531 | analog | `HdmiInputs[2].AudioChannelsFeedback` |
| c03.s282 | serial | `HdmiInputs[2].StreamCec.Received` |
| c04.d404 | digital | `DisplayPortInput.SyncDetectedFeedback` |
| c04.d405 | digital | `DisplayPortInput.VideoAttributes.InterlacedFeedback` |
| c04.d406 | digital | `DisplayPortInput.VideoAttributes.HdcpActiveFeedback` |
| c04.a402 | analog | `DisplayPortInput.VideoAttributes.HorizontalResolutionFeedback` |
| c04.a403 | analog | `DisplayPortInput.VideoAttributes.VerticalResolutionFeedback` |
| c04.a404 | analog | `DisplayPortInput.VideoAttributes.FramesPerSecondFeedback` |
| c04.a405 | analog | `DisplayPortInput.VideoAttributes.AspectRatioFeedback` |
| c04.a411 | analog | `DisplayPortInput.VideoAttributes.HdcpStateFeedback` |
| c04.a468 | analog | `DisplayPortInput.HdcpCapabilityFeedback` |
| c04.a531 | analog | `DisplayPortInput.AudioChannelsFeedback` |
| c05.d1 | digital | `ComPorts[1].CTS` |
| c05.d103 | digital | `ComPorts[1].Present` |
| c05.a102 | analog | `ComPorts[1].DataBits` |
| c05.a104 | analog | `ComPorts[1].StopBits` |
| c05.a105 | analog | `ComPorts[1].Protocol` |
| c05.a106 | analog | `ComPorts[1].HwHandShake` |
| c05.a107 | analog | `ComPorts[1].SwHandShake` |
| c05.s1 | serial | `ComPorts[1].RcvdString` |

Sent with no property change in the program:

- device digital: 97-108, 110-120, 200-206; analog: 1-2, 4-104, 106-120, 200-220, 402-405; serial: 1-29, 31-42, 44-62, 64-80, 82-120
- c04 digital: 401-403, 407-416; analog: 1-401, 406-410, 412-467, 469-508; serial: 1-508
- c02 digital: 401-403, 407-416, 497-508; analog: 1-401, 406-467, 469-508; serial: 1-281, 283-508
- c03 digital: 401-403, 407-416, 497-508; analog: 1-401, 406-467, 469-508; serial: 1-281, 283-508
- c05 digital: 2-16, 97-102, 104-112; analog: 1-101, 103, 108-120; serial: 2-120

## Unknown frames not caused by a command

(none)
