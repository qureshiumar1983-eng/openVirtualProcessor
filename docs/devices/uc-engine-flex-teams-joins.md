# UcEngineFlexTeams join map (CIP probe sweep)

Generated 2027-01-01T06:14:31.7981223-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `UcEngineFlexTeams` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 135 commands, 101 feedback observations |


## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicVolume` | a17347 | analog | 1001 → 1001; 7 → 7 |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerVolume` | a17348 | analog | 1002 → 1002; 7 → 7 |
| `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerVolume` | a17349 | analog | 1003 → 1003; 7 → 7 |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicVolumeUp` | d17372 | digital | true → true; false → false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicVolumeDown` | d17373 | digital | true → true; false → false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerVolumeUp` | d17377 | digital | true → true; false → false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerVolumeDown` | d17386 | digital | true → true; false → false |
| `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerVolumeUp` | d17390 | digital | true → true; false → false |
| `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerVolumeDown` | d17391 | digital | true → true; false → false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicMuteOn` | d17369 | digital | call → true, false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicMuteOff` | d17370 | digital | call → true, false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerMuteOn` | d17374 | digital | call → true, false |
| `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerMuteOff` | d17375 | digital | call → true, false |
| `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerMuteOn` | d17387 | digital | call → true, false |
| `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerMuteOff` | d17388 | digital | call → true, false |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationUsername` | s33027 | serial | s10-test → s10-test; s10-other → s10-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationExchangeUser` | s33028 | serial | s11-test → s11-test; s11-other → s11-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationDomain` | s33029 | serial | s12-test → s12-test; s12-other → s12-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationPassword` | s33030 | serial | s13-test → s13-test; s13-other → s13-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationDomainList` | s33032 | serial | s14-test → s14-test; s14-other → s14-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationRotatePassword` | s33033 | serial | s15-test → s15-test; s15-other → s15-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationAutoScreenShare` | s33034 | serial | s16-test → s16-test; s16-other → s16-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationHideMeetingNames` | s33035 | serial | s17-test → s17-test; s17-other → s17-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationDualScreenMode` | s33036 | serial | s18-test → s18-test; s18-other → s18-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationMicrophoneForConferencing` | s33037 | serial | s19-test → s19-test; s19-other → s19-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationSpeakerForConferencing` | s33038 | serial | s20-test → s20-test; s20-other → s20-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationDefaultSpeaker` | s33039 | serial | s21-test → s21-test; s21-other → s21-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationFeedbackEmailAddress` | s33040 | serial | s22-test → s22-test; s22-other → s22-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationFeedbackEnabled` | s33041 | serial | s23-test → s23-test; s23-other → s23-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationThemeName` | s33042 | serial | s24-test → s24-test; s24-other → s24-other |
| `ExtenderUcEngineTeamsSystemReservedSigs.AutoFrameOff` | d17350 | digital | call → true, false |
| `ExtenderUcEngineTeamsSystemReservedSigs.AutoFrameOn` | d17351 | digital | call → true, false |
| `ExtenderUcEngineTeamsSystem4ReservedSigs.CaptureScreenShot` | d27360 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyAutoZoomMode` | a27809 | analog | 1025 → 1025; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.PloycomTalkerTrackingFrameSize` | a27812 | analog | 1026 → 1026; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.MtrCoordinatedMeetings` | s27787 | serial | s27-test → s27-test; s27-other → s27-other |
| `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorMode` | a27704 | analog | 1028 → 1028; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeed` | a27705 | analog | 1029 → 1029; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomMode` | a27706 | analog | 1030 → 1030; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnableAnalog` | a27810 | analog | 1031 → 1031; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingSensitivityAnalog` | a27811 | analog | 1032 → 1032; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingFrameSizeAnalog` | a27812 | analog | 1033 → 1033; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.ImageMode` | a27701 | analog | 1034 → 1034; 7 → 7 |
| `ExtenderUcEngineFlexTeamsReservedSigs.GeniusFraming` | d27813 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.GalleryView` | d27814 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoFocus` | d27816 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnablePeopleFraming` | d27817 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyDirector` | d27820 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.JabraAutoFocusIntelligent` | d27781 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.JabraAutoFocusVirtualDirector` | d27782 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeLimited` | d27784 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeFull` | d27785 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeAuto` | d27786 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedSlowest` | d27788 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedSlow` | d27789 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedMedium` | d27790 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedFast` | d27791 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedFastest` | d27792 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PanelOccupancyOccupied` | d27793 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PanelOccupancyVacant` | d27794 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.SensorOccupancyOccupied` | d27795 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.SensorOccupancyVacant` | d27796 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.OccupancyStatusOccupied` | d27797 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.OccupancyStatusVacant` | d27798 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingDisable` | d27800 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnableGroupFraming` | d27801 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnableTalkerFraming` | d27802 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingLowSensitivity` | d27803 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingMediumSensitivity` | d27804 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingHighSensitivity` | d27805 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingTightMargin` | d27806 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingMediumMargin` | d27807 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingWideMargin` | d27808 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.OccupancySensorConnected` | d27809 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.OccupancySensorDisconnected` | d27810 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.EnableTeamsImageMode` | d27727 | digital | call → true, false |
| `ExtenderUcEngineFlexTeamsReservedSigs.ImageModeZoom` | d27728 | digital | call → true, false |
| `ExtenderSystem2ReservedSigs.EnterStandby` | d17941 | digital | call → true, false |
| `ExtenderSystem2ReservedSigs.ExitStandby` | d17982 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.EnableLogitechSync` | d27738 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.DisableLogitechSync` | d27739 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.EnableLogitechRightSight` | d27741 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.DisableLogitechRightSight` | d27742 | digital | call → true, false |
| `ExtenderUcEngineLogitechSyncSigs.UpdateLogitechFirmware` | d27744 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.CameraPreset` | a18519 | analog | 1036 → 1036; 7 → 7 |
| `ExtenderMeetingRoomReservedSigs.ShowProject` | d18503 | digital | call → true, false |
| `ExtenderMeetingRoomReservedSigs.HideProject` | d18504 | digital | call → true, false |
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

- `ExtenderSystem2ReservedSigs.OccupancySensorIpAddress`: Object reference not set to an instance of an object.

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d17350 | digital | `ExtenderUcEngineTeamsSystemReservedSigs.AutoFrameOffFeedback` |
| d17351 | digital | `ExtenderUcEngineTeamsSystemReservedSigs.AutoFrameOnFeedback` |
| d17369 | digital | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicMuteOnFeedback` |
| d17370 | digital | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicMuteOffFeedback` |
| d17374 | digital | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerMuteOnFeedback` |
| d17375 | digital | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerMuteOffFeedback` |
| d17387 | digital | `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerMuteOnFeedback` |
| d17388 | digital | `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerMuteOffFeedback` |
| d17941 | digital | `ExtenderSystem2ReservedSigs.EnterStandbyFeedback` |
| d17982 | digital | `ExtenderSystem2ReservedSigs.ExitStandbyFeedback` |
| d18503 | digital | `ExtenderMeetingRoomReservedSigs.ShowProjectFeedback` |
| d18504 | digital | `ExtenderMeetingRoomReservedSigs.HideProjectFeedback` |
| d18539 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset0Feedback` |
| d18540 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset1Feedback` |
| d18541 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset2Feedback` |
| d18542 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset3Feedback` |
| d18543 | digital | `ExtenderMeetingRoomReservedSigs.CameraPreset4Feedback` |
| d27727 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.TeamsImageModeEnabledFeedback` |
| d27728 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.ImageModeZoomFeedback` |
| d27729 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyCameraConnectedFeedback` |
| d27738 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechSyncEnabledFeedback` |
| d27739 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechSyncDisabledFeedback` |
| d27741 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechRightSightEnabledFeedback` |
| d27742 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechRightSightDisabledFeedback` |
| d27744 | digital | `ExtenderUcEngineLogitechSyncSigs.LogitechFirmwareUpdatedFeedback` |
| d27764 | digital | `ExtenderUcEngineTeamsSystem4ReservedSigs.MtrApplicationExchangeSignedInFeedback` |
| d27765 | digital | `ExtenderUcEngineTeamsSystem4ReservedSigs.MtrApplicationSignedInFeedback` |
| d27766 | digital | `ExtenderUcEngineTeamsSystem4ReservedSigs.MtrApplicationTeamsSignedInFeedback` |
| d27767 | digital | `ExtenderUcEngineTeamsSystem4ReservedSigs.MtrApplicationInMeetingFeedback` |
| d27774 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.CameraConnectedFeedback` |
| d27775 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.ZoomNightlyRebootFeedback` |
| d27781 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.JabraAutoFocusIntelligentFeedback` |
| d27782 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.JabraAutoFocusVirtualDirectorFeedback` |
| d27784 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeLimitedFeedback` |
| d27785 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeFullFeedback` |
| d27786 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeAutoFeedback` |
| d27788 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedSlowestFeedback` |
| d27789 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedSlowFeedback` |
| d27790 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedMediumFeedback` |
| d27791 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedFastFeedback` |
| d27792 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedFastestFeedback` |
| d27793 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PanelOccupancyOccupiedFeedback` |
| d27794 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PanelOccupancyVacantFeedback` |
| d27795 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.SensorOccupancyOccupiedFeedback` |
| d27796 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.SensorOccupancyVacantFeedback` |
| d27797 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.OccupancyStatusOccupiedFeedback` |
| d27798 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.OccupancyStatusVacantFeedback` |
| d27800 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingDisabledFeedback` |
| d27801 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnableGroupFramingFeedback` |
| d27802 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnableTalkerFramingFeedback` |
| d27803 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingLowSensitivityFeedback` |
| d27804 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingMediumSensitivityFeedback` |
| d27805 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingHighSensitivityFeedback` |
| d27806 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingTightMarginFeedback` |
| d27807 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingMediumMarginFeedback` |
| d27808 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingWideMarginFeedback` |
| d27809 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.OccupancySensorConnectedFeedback` |
| d27810 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.OccupancySensorDisconnectedFeedback` |
| d27813 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.GeniusFramingFeedback` |
| d27814 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.GalleryViewFeedback` |
| d27816 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.AutoFocusFeedback` |
| d27817 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnablePeopleFramingFeedback` |
| d27820 | digital | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyDirectorFeedback` |
| a17347 | analog | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicVolumeFeedback` |
| a17348 | analog | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerVolumeFeedback` |
| a17349 | analog | `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerVolumeFeedback` |
| a18519 | analog | `ExtenderMeetingRoomReservedSigs.CameraPresetFeedback` |
| a27701 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.ImageModeFeedback` |
| a27702 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyRoomOccupantCountFeedback` |
| a27704 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.CaptureColorModeFeedback` |
| a27705 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomSpeedFeedback` |
| a27706 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.AutoZoomModeFeedback` |
| a27809 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyAutoZoomModeFeedback` |
| a27810 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingEnableAnalogFeedback` |
| a27811 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingSensitivityAnalogFeedback` |
| a27812 | analog | `ExtenderUcEngineFlexTeamsReservedSigs.PloycomTalkerTrackingFrameSizeFeedback`, `ExtenderUcEngineFlexTeamsReservedSigs.PolycomTalkerTrackingFrameSizeAnalogFeedback` |
| s17300 | serial | `ExtenderEthernetReservedSigs.IpAddressFeedback` |
| s17309 | serial | `ExtenderEthernetReservedSigs.MacAddressFeedback` |
| s20029 | serial | `ExtenderUcEngineTeamsSystem4ReservedSigs.SoundbarFirmwareVersionFeedback` |
| s20031 | serial | `ExtenderUcEngineTeamsSystem4ReservedSigs.CaptureHardwareNameFeedback` |
| s20032 | serial | `ExtenderUcEngineTeamsSystem4ReservedSigs.CaptureHardwareFirmwareFeedback` |
| s20306 | serial | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceMicNameFeedback` |
| s20307 | serial | `ExtenderUcEngineTeamsAudioReservedSigs.ConferenceSpeakerNameFeedback` |
| s20308 | serial | `ExtenderUcEngineTeamsAudioReservedSigs.DefaultSpeakerNameFeedback` |
| s27702 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrConfMicrophoneStatusFeedback` |
| s27703 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrConfSpeakerStatusFeedback` |
| s27704 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrDefaultSpeakerStatusFeedback` |
| s27705 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrCameraStatusFeedback` |
| s27706 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrOnFrontRoomDisplayStatusFeedback` |
| s27707 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrMotionSensorStatusFeedback` |
| s27708 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrHdmiIngestStatusFeedback` |
| s27709 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrContentCameraStatusFeedback` |
| s27710 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.SoftwareBuildFeedback` |
| s27711 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.ProvisioningVersionFeedback` |
| s27712 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.WindowsBuildFeedback` |
| s27713 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlySerialNumberFeedback` |
| s27714 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlySoftwareVersionFeedback` |
| s27715 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyCameraVersionFeedback` |
| s27716 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.HuddlyUpgradeStatusFeedback` |
| s27722 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.CameraNameFeedback` |
| s27724 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.CameraFirmwareVersionFeedback` |
| s27726 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.LogitechSyncVersionFeedback` |
| s27787 | serial | `ExtenderUcEngineFlexTeamsReservedSigs.MtrCoordinatedMeetingsFeedback` |
| s32785 | serial | `ExtenderUcEngineTeamsSystemReservedSigs.ProjectNameFeedback` |
| s33022 | serial | `ExtenderUcEngineTeamsSystemReservedSigs.ProjectDateFeedback` |
| s33026 | serial | `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationVersionFeedback` |
| s33049 | serial | `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationStateFeedback` |
| s33050 | serial | `ExtenderUcEngineTeamsSystemReservedSigs.MtrApplicationVersionStateFeedback` |
| s33075 | serial | `ExtenderSystem2ReservedSigs.OccupancySensorIpAddressFeedback` |
| s33076 | serial | `ExtenderUcEngineTeamsSystemReservedSigs.PartnerApplicationVersionFeedback` |
| s33093 | serial | `ExtenderSystem2ReservedSigs.TouchScreenAutoBrightnessFeedback` |
| s33094 | serial | `ExtenderSystem2ReservedSigs.AttachedCameraListFeedback` |

Sent with no property change in the program:

- device digital: 208-220, 33094; analog: 1-120, 200-220; serial: 1-120

## Unknown frames not caused by a command

(none)
