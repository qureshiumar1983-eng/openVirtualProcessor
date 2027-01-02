# UcEngineFlexZoom join map (CIP probe sweep)

Generated 2027-01-01T06:26:24.4750065-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `UcEngineFlexZoom` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 70 commands, 85 feedback observations |


## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `ExtenderUcEngineZoomSystemReservedSigs.AutoFrameOff` | d17350 | digital | call → true, false |
| `ExtenderUcEngineZoomSystemReservedSigs.AutoFrameOn` | d17351 | digital | call → true, false |
| `ExtenderUcEngineZoomSystemReserved4Sigs.CaptureScreenShot` | d27360 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorMode` | a27704 | analog | 1001 → 1001; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeed` | a27705 | analog | 1002 → 1002; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomMode` | a27706 | analog | 1003 → 1003; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingEnableAnalog` | a27810 | analog | 1004 → 1004; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingSensitivityAnalog` | a27811 | analog | 1005 → 1005; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingFrameSizeAnalog` | a27812 | analog | 1006 → 1006; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.ImageMode` | a27701 | analog | 1007 → 1007; 7 → 7 |
| `ExtenderUcEngineFlexZoomReservedSigs.JabraAutoFocusIntelligent` | d27781 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.JabraAutoFocusVirtualDirector` | d27782 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeLimited` | d27784 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeFull` | d27785 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeAuto` | d27786 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedSlowest` | d27788 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedSlow` | d27789 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedMedium` | d27790 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedFast` | d27791 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedFastest` | d27792 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PanelOccupancyOccupied` | d27793 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PanelOccupancyVacant` | d27794 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.SensorOccupancyOccupied` | d27795 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.SensorOccupancyVacant` | d27796 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.OccupancyStatusOccupied` | d27797 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.OccupancyStatusVacant` | d27798 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingDisable` | d27800 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingEnableGroupFraming` | d27801 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingEnableTalkerFraming` | d27802 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingLowSensitivity` | d27803 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingMediumSensitivity` | d27804 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingHighSensitivity` | d27805 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingTightMargin` | d27806 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingMediumMargin` | d27807 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingWideMargin` | d27808 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.OccupancySensorConnected` | d27809 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.OccupancySensorDisconnected` | d27810 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.EnableTeamsImageMode` | d27727 | digital | call → true, false |
| `ExtenderUcEngineFlexZoomReservedSigs.ImageModeZoom` | d27728 | digital | call → true, false |
| `ExtenderSystem2ReservedSigs.OccupancySensorIpAddress` | s33075 | serial | s8-test → s8-test; s8-other → s8-other |
| `ExtenderSystem2ReservedSigs.EnterStandby` | d17941 | digital | call → true, false |
| `ExtenderSystem2ReservedSigs.ExitStandby` | d17982 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.EnableLogitechSync` | d27738 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.DisableLogitechSync` | d27739 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.EnableLogitechRightSight` | d27741 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.DisableLogitechRightSight` | d27742 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.UpdateLogitechFirmware` | d27744 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraPreset` | a18519 | analog | 1009 → 1009; 7 → 7 |
| `ExtenderMeetingRoomReservedSigs.CameraPreset0` | d18539 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraPreset1` | d18540 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraPreset2` | d18541 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraPreset3` | d18542 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraPreset4` | d18543 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraLeft` | d18549 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraRight` | d18550 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraUp` | d18551 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraDown` | d18552 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraZoomIn` | d18553 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraZoomOut` | d18554 | digital | call → true, false |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

- `ExtenderMeetingRoomReservedSigs.ShowProject`: Sig Number 18503 out of range Specified for IP-ID-11
- `ExtenderMeetingRoomReservedSigs.HideProject`: Sig Number 18504 out of range Specified for IP-ID-11

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d17350 | digital | `ExtenderUcEngineZoomSystemReservedSigs.AutoFrameOffFeedback` |
| d17351 | digital | `ExtenderUcEngineZoomSystemReservedSigs.AutoFrameOnFeedback` |
| d17941 | digital | `ExtenderSystem2ReservedSigs.EnterStandbyFeedback` |
| d17982 | digital | `ExtenderSystem2ReservedSigs.ExitStandbyFeedback` |
| d18503 | digital | `ExtenderMeetingRoomReservedSigs.ShowProjectFeedback` |
| d18504 | digital | `ExtenderMeetingRoomReservedSigs.HideProjectFeedback` |
| d18539 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset0Feedback` |
| d18540 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset1Feedback` |
| d18541 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset2Feedback` |
| d18542 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset3Feedback` |
| d18543 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset4Feedback` |
| d27727 | digital | `ExtenderUcEngineFlexZoomReservedSigs.TeamsImageModeEnabledFeedback` |
| d27728 | digital | `ExtenderUcEngineFlexZoomReservedSigs.ImageModeZoomFeedback` |
| d27729 | digital | `ExtenderUcEngineFlexZoomReservedSigs.HuddlyCameraConnectedFeedback` |
| d27738 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechSyncEnabledFeedback` |
| d27739 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechSyncDisabledFeedback` |
| d27741 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechRightSightEnabledFeedback` |
| d27742 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechRightSightDisabledFeedback` |
| d27744 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechFirmwareUpdatedFeedback` |
| d27774 | digital | `ExtenderUcEngineFlexZoomReservedSigs.CameraConnectedFeedback` |
| d27775 | digital | `ExtenderUcEngineFlexZoomReservedSigs.ZoomNightlyRebootFeedback` |
| d27781 | digital | `ExtenderUcEngineFlexZoomReservedSigs.JabraAutoFocusIntelligentFeedback` |
| d27782 | digital | `ExtenderUcEngineFlexZoomReservedSigs.JabraAutoFocusVirtualDirectorFeedback` |
| d27784 | digital | `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeLimitedFeedback` |
| d27785 | digital | `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeFullFeedback` |
| d27786 | digital | `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeAutoFeedback` |
| d27788 | digital | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedSlowestFeedback` |
| d27789 | digital | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedSlowFeedback` |
| d27790 | digital | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedMediumFeedback` |
| d27791 | digital | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedFastFeedback` |
| d27792 | digital | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedFastestFeedback` |
| d27793 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PanelOccupancyOccupiedFeedback` |
| d27794 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PanelOccupancyVacantFeedback` |
| d27795 | digital | `ExtenderUcEngineFlexZoomReservedSigs.SensorOccupancyOccupiedFeedback` |
| d27796 | digital | `ExtenderUcEngineFlexZoomReservedSigs.SensorOccupancyVacantFeedback` |
| d27797 | digital | `ExtenderUcEngineFlexZoomReservedSigs.OccupancyStatusOccupiedFeedback` |
| d27798 | digital | `ExtenderUcEngineFlexZoomReservedSigs.OccupancyStatusVacantFeedback` |
| d27800 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingDisabledFeedback` |
| d27801 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingEnableGroupFramingFeedback` |
| d27802 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingEnableTalkerFramingFeedback` |
| d27803 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingLowSensitivityFeedback` |
| d27804 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingMediumSensitivityFeedback` |
| d27805 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingHighSensitivityFeedback` |
| d27806 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingTightMarginFeedback` |
| d27807 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingMediumMarginFeedback` |
| d27808 | digital | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingWideMarginFeedback` |
| d27809 | digital | `ExtenderUcEngineFlexZoomReservedSigs.OccupancySensorConnectedFeedback` |
| d27810 | digital | `ExtenderUcEngineFlexZoomReservedSigs.OccupancySensorDisconnectedFeedback` |
| a18519 | analog | `ExtenderMeetingRoomReservedSigs.CameraPresetFeedback` |
| a27701 | analog | `ExtenderUcEngineFlexZoomReservedSigs.ImageModeFeedback` |
| a27702 | analog | `ExtenderUcEngineFlexZoomReservedSigs.HuddlyRoomOccupantCountFeedback` |
| a27704 | analog | `ExtenderUcEngineFlexZoomReservedSigs.CaptureColorModeFeedback` |
| a27705 | analog | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomSpeedFeedback` |
| a27706 | analog | `ExtenderUcEngineFlexZoomReservedSigs.AutoZoomModeFeedback` |
| a27810 | analog | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingEnableAnalogFeedback` |
| a27811 | analog | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingSensitivityAnalogFeedback` |
| a27812 | analog | `ExtenderUcEngineFlexZoomReservedSigs.PolycomTalkerTrackingFrameSizeAnalogFeedback` |
| s17300 | serial | `ExtenderEthernetReservedSigs.IpAddressFeedback` |
| s17309 | serial | `ExtenderEthernetReservedSigs.MacAddressFeedback` |
| s20029 | serial | `ExtenderUcEngineZoomSystemReserved4Sigs.SoundbarFirmwareVersionFeedback` |
| s20031 | serial | `ExtenderUcEngineZoomSystemReserved4Sigs.CaptureHardwareNameFeedback` |
| s20032 | serial | `ExtenderUcEngineZoomSystemReserved4Sigs.CaptureHardwareFirmwareFeedback` |
| s27710 | serial | `ExtenderUcEngineFlexZoomReservedSigs.SoftwareBuildFeedback` |
| s27711 | serial | `ExtenderUcEngineFlexZoomReservedSigs.ProvisioningVersionFeedback` |
| s27712 | serial | `ExtenderUcEngineFlexZoomReservedSigs.WindowsBuildFeedback` |
| s27713 | serial | `ExtenderUcEngineFlexZoomReservedSigs.HuddlySerialNumberFeedback` |
| s27714 | serial | `ExtenderUcEngineFlexZoomReservedSigs.HuddlySoftwareVersionFeedback` |
| s27715 | serial | `ExtenderUcEngineFlexZoomReservedSigs.HuddlyCameraVersionFeedback` |
| s27716 | serial | `ExtenderUcEngineFlexZoomReservedSigs.HuddlyUpgradeStatusFeedback` |
| s27722 | serial | `ExtenderUcEngineFlexZoomReservedSigs.CameraNameFeedback` |
| s27724 | serial | `ExtenderUcEngineFlexZoomReservedSigs.CameraFirmwareVersionFeedback` |
| s27726 | serial | `ExtenderUcEngineFlexZoomReservedSigs.LogitechSyncVersionFeedback` |
| s32785 | serial | `ExtenderUcEngineZoomSystemReservedSigs.ProjectNameFeedback` |
| s33022 | serial | `ExtenderUcEngineZoomSystemReservedSigs.ProjectDateFeedback` |
| s33075 | serial | `ExtenderSystem2ReservedSigs.OccupancySensorIpAddressFeedback` |
| s33076 | serial | `ExtenderUcEngineZoomSystemReservedSigs.PartnerApplicationVersionFeedback` |

Sent with no property change in the program:

- device digital: 208-220; analog: 1-120, 200-220; serial: 1-120

## Unknown frames not caused by a command

(none)
