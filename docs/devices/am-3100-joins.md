# Am3100 join map (CIP probe sweep)

Generated 2027-01-01T07:27:11.0334998-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `Am3100` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 180 commands, 423 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c05 | `HdmiOut` |
| c08 | `DisplayControl` |
| c09 | `AirMedia` |
| c09.c02 | `AirMedia.DisplayControl` |
| c09.c03 | `AirMedia.Administration` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `HdmiOut.HdcpMode` | c05.a15 | analog | Auto → 0; Reserved → 1; Unused → 2; Never → 3 |
| `HdmiOut.Underscan` | c05.a16 | analog | 1002 → 1002; 7 → 7 |
| `HdmiOut.Resolution` | c05.a1 | analog | Auto → 0; EDIDPreferredHdmi → 0; EDIDPreferredDmLite → 1; Resolution640x480At60Hz → 1; Resolution480i → 2; Resolution480p → 3; Resolution5120x2880pAt25Hz → 120; Resolution5120x2880pAt30Hz → 121; None → 10000 |
| `HdmiOut.OutputEnable` | c05.d7 | digital | call → true, false |
| `HdmiOut.OutputDisable` | c05.d8 | digital | call → true, false |
| `DisplayControl.VideoOut` | c08.a1 | analog | PinPointUxLandingPage → 0; AirMedia → 1; HDMI → 2; DM → 3; AirBoard → 4; NA → 5 |
| `DisplayControl.ActiveVideoOut` | c08.a2 | analog | PinPointUxLandingPage → 0; AirMedia → 1; HDMI → 2; DM → 3; AirBoard → 4; NA → 5 |
| `DisplayControl.DigitalSignageState` | c08.a3 | analog | On → 1; Off → 2; FullScreen → 3 |
| `DisplayControl.DigitalSignageUrl` | c08.s1 | serial | s11-test → s11-test; s11-other → s11-other |
| `DisplayControl.EnableAutomaticRouting` | c08.d1 | digital | call → true, false |
| `DisplayControl.EnableVideoOutFlexMode` | c08.d3 | digital | call → true, false |
| `DisplayControl.DisableVideoOutFlexMode` | c08.d4 | digital | call → true, false |
| `DisplayControl.DisableAutomaticRouting` | c08.d2 | digital | call → true, false |
| `AirMedia.CanvasOptions` | c09.a1122 | analog | AllSourceTypes → 0; NetworkSourceTypes → 1; NA → 2 |
| `AirMedia.SetMaximumNumberOfWindows` | c09.a1130 | analog | 1013 → 1013; 7 → 7 |
| `AirMedia.LoginCode` | c09.a4 | analog | 1014 → 1014; 7 → 7 |
| `AirMedia.CanvasEnable` | c09.d1120 | digital | call → true, false |
| `AirMedia.CanvasDisable` | c09.d1121 | digital | call → true, false |
| `AirMedia.AssignLanEnable` | c09.d1123 | digital | call → true, false |
| `AirMedia.AssignLanDisable` | c09.d1124 | digital | call → true, false |
| `AirMedia.AssignWlanEnable` | c09.d1125 | digital | call → true, false |
| `AirMedia.AssignWlanDisable` | c09.d1126 | digital | call → true, false |
| `AirMedia.ForceSecureLandingPageEnable` | c09.d1127 | digital | call → true, false |
| `AirMedia.ForceSecureLandingPageDisable` | c09.d1128 | digital | call → true, false |
| `AirMedia.ResetConnections` | c09.d4 | digital | call → true, false |
| `AirMedia.LoginCodeMode(enum)` | c09.a3 | analog | Disabled → 0; Random → 1; Fixed → 2 |
| `HdmiOut.StreamCec.Send` | c05.s1 | serial | s20-test → s20-test; s20-other → s20-other |
| `AirMedia.Control.ResetConnections` | c09.d4 | digital | call → true, false |
| `AirMedia.DisplayControl.DisplayConnectionOption` | c09.c02.a3 | analog | 1023 → 1023; 7 → 7 |
| `AirMedia.DisplayControl.ShowWiFiSsidOptions` | c09.c02.a75 | analog | NA → 0; ShowWlanValue → 1; ShowCustomValue → 2 |
| `AirMedia.DisplayControl.ShowWiFiKeyOptions` | c09.c02.a79 | analog | NA → 0; ShowWlanValue → 1; ShowCustomValue → 2 |
| `AirMedia.DisplayControl.ShowWiFiAddressOptions` | c09.c02.a83 | analog | NA → 0; ShowIpAddress → 1; ShowHostname → 2; ShowHostnameAndDomainName → 3; Custom → 4 |
| `AirMedia.DisplayControl.CustomURL` | c09.c02.s2 | serial | s28-test → s28-test; s28-other → s28-other |
| `AirMedia.DisplayControl.ShowWiFiSsidCustom` | c09.c02.s76 | serial | s29-test → s29-test; s29-other → s29-other |
| `AirMedia.DisplayControl.ShowWiFiKeyCustom` | c09.c02.s80 | serial | s30-test → s30-test; s30-other → s30-other |
| `AirMedia.DisplayControl.ShowWiFiAddressCustom` | c09.c02.s84 | serial | s31-test → s31-test; s31-other → s31-other |
| `AirMedia.DisplayControl.LoginCodeDisplayEnable` | c09.c02.d51 | digital | call → true, false |
| `AirMedia.DisplayControl.LoginCodeDisplayDisable` | c09.c02.d52 | digital | call → true, false |
| `AirMedia.DisplayControl.DisplayConnectionOptionEnable` | c09.c02.d61 | digital | call → true, false |
| `AirMedia.DisplayControl.DisplayConnectionOptionDisable` | c09.c02.d62 | digital | call → true, false |
| `AirMedia.DisplayControl.AirMediaConnectionOverlayEnabled` | c09.c02.d71 | digital | call → true, false |
| `AirMedia.DisplayControl.AirMediaConnectionOverlayDisabled` | c09.c02.d72 | digital | call → true, false |
| `AirMedia.DisplayControl.ShowWiFiSsidEnabled` | c09.c02.d73 | digital | call → true, false |
| `AirMedia.DisplayControl.ShowWiFiSsidDisabled` | c09.c02.d74 | digital | call → true, false |
| `AirMedia.DisplayControl.ShowWiFiKeyEnabled` | c09.c02.d77 | digital | call → true, false |
| `AirMedia.DisplayControl.ShowWiFiKeyDisabled` | c09.c02.d78 | digital | call → true, false |
| `AirMedia.DisplayControl.ShowWiFiAddressEnabled` | c09.c02.d81 | digital | call → true, false |
| `AirMedia.DisplayControl.ShowWiFiAddressDisabled` | c09.c02.d82 | digital | call → true, false |
| `AirMedia.Administration.WiFiDirectGroupOwner` | c09.c03.a28 | analog | NA → 0; AutonomousGroupOwner → 1; NegotiatedGroupOwner → 2 |
| `AirMedia.Administration.MiracastEnable` | c09.c03.d19 | digital | call → true, false |
| `AirMedia.Administration.MiracastDisable` | c09.c03.d20 | digital | call → true, false |
| `AirMedia.Administration.DefaultWindowsExperienceMiracast` | c09.c03.d21 | digital | call → true, false |
| `AirMedia.Administration.DefaultWindowsExperienceAirMedia` | c09.c03.d22 | digital | call → true, false |
| `AirMedia.Administration.WiFiDirectModeEnable` | c09.c03.d24 | digital | call → true, false |
| `AirMedia.Administration.WiFiDirectModeDisable` | c09.c03.d25 | digital | call → true, false |
| `AirMedia.Administration.InfrastructureModeEnable` | c09.c03.d26 | digital | call → true, false |
| `AirMedia.Administration.InfrastructureModeDisable` | c09.c03.d27 | digital | call → true, false |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

- `HdmiOut.RtspFileName`: Attempt to set StringValue of NullSig
- `HdmiOut.RtspSessionName`: Attempt to set StringValue of NullSig
- `HdmiOut.MulticastTTL`: Attempt to set UShortValue of NullSig
- `HdmiOut.EncryptionMode`: Attempt to set UShortValue of NullSig
- `HdmiOut.DisplayBlankEnabled`: Attempt to set BoolValue of NullSig
- `HdmiOut.DisplayBlankDisabled`: Attempt to set BoolValue of NullSig
- `HdmiOut.BlankEnabled`
- `HdmiOut.BlankDisabled`
- `HdmiOut.ForceHdcpEnable`
- `HdmiOut.ForceHdcpDisable`
- `HdmiOut.HdcpSupportOn`
- `HdmiOut.HdcpSupportOff`
- `AirMedia.AdapterIndex`: Set Method not found for 'AdapterIndex'
- `HdmiOut.VideoAttributes.MaximumColorDepth`
- `HdmiOut.VideoAttributes.AspectRatioMode`: Attempt to set UShortValue of NullSig
- `HdmiOut.VideoAttributes.ColorSpaceMode`: ColorSpaceMode property is not supported for AM-3100 IP-ID-11
- `AirMedia.Control.LayoutControlPassword`: Attempt to set StringValue of NullSig
- `AirMedia.Control.WebServerEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.WebServerDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.RemoteViewEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.RemoteViewDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.SNMPEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.SNMPDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.CIPEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.CIPDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.CrestronServicesEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.CrestronServicesDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.CrestronUpdateEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.CrestronUpdateDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.LayoutControlEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.LayoutControlDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.AdministrationPagesEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.AdministrationPagesDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.DeviceMirroringUserDisconnect`: Attempt to set BoolValue of NullSig
- `AirMedia.Control.DeviceMirroringServiceEnable`: Object reference not set to an instance of an object.
- `AirMedia.Control.DeviceMirroringServiceDisable`: Object reference not set to an instance of an object.
- `AirMedia.Control.ModeratorEnable`: Attempt to set BoolValue of NullSig
- `AirMedia.Control.ModeratorDisable`: Attempt to set BoolValue of NullSig
- `AirMedia.Control.ApplyLayoutControlWebPagePassword`
- `AirMedia.Control.LayoutControlWebpageEnable`
- `AirMedia.Control.LayoutControlWebpageDisable`
- `AirMedia.DisplayControl.DisplayTimeout`: Attempt to set UShortValue of NullSig
- `AirMedia.DisplayControl.ImageURL`: Attempt to set StringValue of NullSig
- `AirMedia.DisplayControl.ShowOSD`
- `AirMedia.DisplayControl.GetImage`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.IPAddressDisplayEnable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.IPAddressDisplayDisable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.AddressDisplayEnable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.AddressDisplayDisable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.DomainNameDisplayEnable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.DomainNameDisplayDisable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.DisplayCustomUrlEnable`: Attempt to set BoolValue of NullSig
- `AirMedia.DisplayControl.DisplayCustomUrlDisable`: Attempt to set BoolValue of NullSig

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| c05.d1 | digital | `HdmiOut.SyncDetectedFeedback` |
| c05.d2 | digital | `HdmiOut.VideoAttributes.InterlacedFeedback` |
| c05.d3 | digital | `HdmiOut.StreamCec.ErrorFeedback` |
| c05.d4 | digital | `HdmiOut.DisabledByHdcpFeedback` |
| c05.d7 | digital | `HdmiOut.OutputEnabledFeedback` |
| c05.d8 | digital | `HdmiOut.OutputDisabledFeedback` |
| c05.a1 | analog | `HdmiOut.ResolutionFeedback` |
| c05.a2 | analog | `HdmiOut.VideoAttributes.HorizontalResolutionFeedback` |
| c05.a3 | analog | `HdmiOut.VideoAttributes.VerticalResolutionFeedback` |
| c05.a4 | analog | `HdmiOut.VideoAttributes.FramesPerSecondFeedback` |
| c05.a5 | analog | `HdmiOut.VideoAttributes.AspectRatioFeedback` |
| c05.a6 | analog | `HdmiOut.AudioFormatFeedback` |
| c05.a7 | analog | `HdmiOut.AudioChannelsFeedback` |
| c05.a15 | analog | `HdmiOut.HdcpModeFeedback` |
| c05.a16 | analog | `HdmiOut.UnderscanFeedback` |
| c05.s2 | serial | `HdmiOut.StreamCec.Received` |
| c05.s3 | serial | `HdmiOut.ConnectedDevice.Manufacturer` |
| c05.s4 | serial | `HdmiOut.ConnectedDevice.Name` |
| c05.s5 | serial | `HdmiOut.ConnectedDevice.PreferredTiming` |
| c05.s6 | serial | `HdmiOut.ConnectedDevice.SerialNumber` |
| c08.d1 | digital | `DisplayControl.EnableAutomaticRoutingFeedback` |
| c08.d2 | digital | `DisplayControl.DisableAutomaticRoutingFeedback` |
| c08.d3 | digital | `DisplayControl.VideoOutFlexModeEnabledFeedback` |
| c08.d4 | digital | `DisplayControl.VideoOutFlexModeDisabledFeedback` |
| c08.a1 | analog | `DisplayControl.VideoOutFeedback` |
| c08.a2 | analog | `DisplayControl.ActiveVideoOutFeedback` |
| c08.a3 | analog | `DisplayControl.DigitalSignageStateFeedback` |
| c08.s1 | serial | `DisplayControl.DigitalSignageUrlFeedback` |
| c09.d102 | digital | `AirMedia.RebootRequiredFeedback` |
| c09.d1120 | digital | `AirMedia.CanvasEnabledFeedback` |
| c09.d1121 | digital | `AirMedia.CanvasDisabledFeedback` |
| c09.d1123 | digital | `AirMedia.AssignLanEnabledFeedback` |
| c09.d1124 | digital | `AirMedia.AssignLanDisabledFeedback` |
| c09.d1125 | digital | `AirMedia.AssignWlanEnabledFeedback` |
| c09.d1126 | digital | `AirMedia.AssignWlanDisabledFeedback` |
| c09.d1127 | digital | `AirMedia.ForceSecureLandingPageEnabledFeedback` |
| c09.d1128 | digital | `AirMedia.ForceSecureLandingPageDisabledFeedback` |
| c09.a1 | analog | `AirMedia.StatusFeedback` |
| c09.a2 | analog | `AirMedia.NumberOfUsersConnectedFeedback` |
| c09.a3 | analog | `AirMedia.LoginCodeModeFeedback` |
| c09.a4 | analog | `AirMedia.LoginCodeFeedback` |
| c09.a1002 | analog | `AirMedia.ErrorFeedback` |
| c09.a1122 | analog | `AirMedia.CanvasOptionsFeedback` |
| c09.a1129 | analog | `AirMedia.NumberOfUsersPresentingFeedback` |
| c09.a1130 | analog | `AirMedia.SetMaximumNumberOfWindowsFeedback` |
| c09.s1 | serial | `AirMedia.ConnectionAddressFeedback` |
| c09.s1005 | serial | `AirMedia.LoginCodeTextFeedback` |
| c09.s1101 | serial | `AirMedia.IpAddressFeedback`, `AirMedia.HostNameFeedback` |
| c09.c02.d51 | digital | `AirMedia.DisplayControl.LoginCodeDisplayEnableFeedback` |
| c09.c02.d52 | digital | `AirMedia.DisplayControl.LoginCodeDisplayDisableFeedback` |
| c09.c02.d61 | digital | `AirMedia.DisplayControl.DisplayConnectionOptionEnabledFeedback` |
| c09.c02.d62 | digital | `AirMedia.DisplayControl.DisplayConnectionOptionDisabledFeedback` |
| c09.c02.d71 | digital | `AirMedia.DisplayControl.AirMediaConnectionOverlayEnabledFeedback` |
| c09.c02.d72 | digital | `AirMedia.DisplayControl.AirMediaConnectionOverlayDisabledFeedback` |
| c09.c02.d73 | digital | `AirMedia.DisplayControl.ShowWiFiSsidEnabledFeedback` |
| c09.c02.d74 | digital | `AirMedia.DisplayControl.ShowWiFiSsidDisabledFeedback` |
| c09.c02.d77 | digital | `AirMedia.DisplayControl.ShowWiFiKeyEnabledFeedback` |
| c09.c02.d78 | digital | `AirMedia.DisplayControl.ShowWiFiKeyDisabledFeedback` |
| c09.c02.d81 | digital | `AirMedia.DisplayControl.ShowWiFiAddressEnabledFeedback` |
| c09.c02.d82 | digital | `AirMedia.DisplayControl.ShowWiFiAddressDisabledFeedback` |
| c09.c02.a2 | analog | `AirMedia.DisplayControl.ImageErrorFeedback` |
| c09.c02.a3 | analog | `AirMedia.DisplayControl.DisplayConnectionOptionFeedback` |
| c09.c02.a79 | analog | `AirMedia.DisplayControl.ShowWiFiKeyOptionsFeedback` |
| c09.c02.a83 | analog | `AirMedia.DisplayControl.ShowWiFiAddressOptionsFeedback` |
| c09.c02.s2 | serial | `AirMedia.DisplayControl.CustomURLFeedback` |
| c09.c02.s76 | serial | `AirMedia.DisplayControl.ShowWiFiSsidCustomFeedback` |
| c09.c02.s80 | serial | `AirMedia.DisplayControl.ShowWiFiKeyCustomFeedback` |
| c09.c02.s84 | serial | `AirMedia.DisplayControl.ShowWiFiAddressCustomFeedback` |
| c09.c03.d19 | digital | `AirMedia.Administration.MiracastEnabledFeedback` |
| c09.c03.d20 | digital | `AirMedia.Administration.MiracastDisabledFeedback` |
| c09.c03.d21 | digital | `AirMedia.Administration.DefaultWindowsExperienceMiracastFeedback` |
| c09.c03.d22 | digital | `AirMedia.Administration.DefaultWindowsExperienceAirMediaFeedback` |
| c09.c03.d23 | digital | `AirMedia.Administration.WiFiDongleStatusConnectedFeedback` |
| c09.c03.d24 | digital | `AirMedia.Administration.WiFiDirectModeEnabledFeedback` |
| c09.c03.d25 | digital | `AirMedia.Administration.WiFiDirectModeDisabledFeedback` |
| c09.c03.d26 | digital | `AirMedia.Administration.InfrastructureModeEnabledFeedback` |
| c09.c03.d27 | digital | `AirMedia.Administration.InfrastructureModeDisabledFeedback` |
| c09.c03.a28 | analog | `AirMedia.Administration.WiFiDirectGroupOwnerFeedback` |

Sent with no property change in the program:

- device digital: (none); analog: 1-120, 200-220; serial: 1-120
- c05 digital: 5-6, 9-16; analog: 8-14, 17-120; serial: 1, 7-120
- c08 digital: 5-16; analog: 4-120; serial: 2-120
- c09 digital: 97-101, 103-112, 1105-1119, 1122, 1129-1136; analog: 5-1001, 1003-1121, 1123-1128, 1131-1170; serial: 2-1004, 1006-1100, 1102-1170
- c09.c02 digital: 49-50, 53-60, 63-70, 75-76, 79-80, 83-96; analog: 1, 4-78, 80-82, 84-124; serial: 1, 3-75, 77-79, 81-83, 85-124
- c09.c03 digital: 17-18, 28-32; analog: 1-27, 29-120; serial: 1-120

## Unknown frames not caused by a command

(none)
