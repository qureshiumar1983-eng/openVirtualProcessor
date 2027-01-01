# CenOdtCPoe join map (CIP probe sweep)

Generated 2027-01-01T17:09:41.9794166-05:00 from `joinmap.json`. Observed on the wire by OpenVP's CIP device probe, or printed by ProbeTestProgram through the SDK's public API.

| | |
|---|---|
| Device class | `CenOdtCPoe` at IP ID 11, slot 1 |
| Processor | RMC4, v2.8006.00323 |
| Sign-on | long (Accepted); tried: long = registered |
| Tests | 52 commands, 119 feedback observations |

## Components

A component's joins travel inside a component sub-packet; the path is how the probe names it (cNN one-byte ID, xNNNN four-byte, nested with dots).

| Path | Component in the SDK |
|---|---|
| c01 | `Device` |

## Processor → device

| Property | Join | Type | Set in program → on the wire |
|---|---|---|---|
| `Device.RemoteTimeout` | a1 | analog | 1001 → 1001; 7 → 7 |
| `Device.InternalPhotoSensorMinimumChange` | a4 | analog | 1002 → 1002; 7 → 7 |
| `Device.DarkToBrightThreshold` | a11 | analog | 1003 → 1003; 7 → 7 |
| `Device.BrightToDarkThreshold` | a12 | analog | 1004 → 1004; 7 → 7 |
| `Device.PassiveInfraredSensorSensitivityInOccupiedState` | c01.a3 | analog | Low → 1; Medium → 2; High → 3 |
| `Device.PassiveInfraredSensorSensitivityInVacantState` | c01.a4 | analog | Low → 1; Medium → 2; High → 3 |
| `Device.UltrasonicSensorSensitivityInOccupiedState` | c01.a1 | analog | Low → 1; Medium → 2; High → 3; XLow → 4; TwoXLow → 5; ThreeXLow → 6 |
| `Device.UltrasonicSensorSensitivityInVacantState` | c01.a2 | analog | Low → 1; Medium → 2; High → 3; XLow → 4; TwoXLow → 5; ThreeXLow → 6 |
| `Device.ForceOccupied` | d6 | digital | call → true, false |
| `Device.ForceVacant` | d7 | digital | call → true, false |
| `Device.EnableRawStates` | d11 | digital | call → true, false |
| `Device.DisableRawStates` | d12 | digital | call → true, false |
| `Device.EnableLedFlash` | c01.d3 | digital | call → true, false |
| `Device.DisableLedFlash` | c01.d4 | digital | call → true, false |
| `Device.EnableShortTimeout` | c01.d5 | digital | call → true, false |
| `Device.DisableShortTimeout` | c01.d6 | digital | call → true, false |
| `Device.OrWhenVacated` | c01.d9 | digital | call → true, false |
| `Device.AndWhenVacated` | c01.d10 | digital | call → true, false |
| `Device.OrWhenOccupied` | c01.d11 | digital | call → true, false |
| `Device.AndWhenOccupied` | c01.d12 | digital | call → true, false |
| `Device.EnableUltrasonicSensorSideA` | c01.d13 | digital | call → true, false |
| `Device.DisableUltrasonicSensorSideA` | c01.d14 | digital | call → true, false |
| `Device.EnableUltrasonicSensorSideB` | c01.d15 | digital | call → true, false |
| `Device.DisableUltrasonicSensorSideB` | c01.d16 | digital | call → true, false |
| `Device.EnablePassiveInfraredSensor` | c01.d17 | digital | call → true, false |
| `Device.DisablePassiveInfraredSensor` | c01.d18 | digital | call → true, false |
| `Device.IdentityModeOn` | c01.d51 | digital | call → true, false |
| `Device.IdentityModeOff` | c01.d52 | digital | call → true, false |

### Frames the probe did not decode

(none)

### Set in the program, nothing on the wire

(none)

## Device → processor

| Join | Type | Property that changed in the program |
|---|---|---|
| d1 | digital | `Device.OccupancyDetectedFeedback` |
| d2 | digital | `Device.VacancyDetectedFeedback` |
| d3 | digital | `Device.GraceOccupancyDetectedFeedback` |
| d11 | digital | `Device.RawStatesEnabledFeedback` |
| d13 | digital | `Device.RawOccupancyDetectedFeedback` |
| d14 | digital | `Device.RawOccupancyDetectedByPassiveInfraredSensorFeedback` |
| d15 | digital | `Device.RawOccupancyDetectedByUltrasonicSensorFeedback` |
| d21 | digital | `Device.RoomIsBrightFeedback` |
| d22 | digital | `Device.RoomIsDarkFeedback` |
| a1 | analog | `Device.CurrentTimeoutFeedback` |
| a3 | analog | `Device.InternalPhotoSensorValueFeedback` |
| a4 | analog | `Device.InternalPhotoSensorMinimumChangeFeedback` |
| a11 | analog | `Device.DarkToBrightThresholdFeedback` |
| a12 | analog | `Device.BrightToDarkThresholdFeedback` |
| c01.d3 | digital | `Device.LedFlashEnabledFeedback` |
| c01.d5 | digital | `Device.ShortTimeoutEnabledFeedback` |
| c01.d9 | digital | `Device.OrWhenVacatedFeedback` |
| c01.d10 | digital | `Device.AndWhenVacatedFeedback` |
| c01.d11 | digital | `Device.OrWhenOccupiedFeedback` |
| c01.d12 | digital | `Device.AndWhenOccupiedFeedback` |
| c01.d13 | digital | `Device.UltrasonicSensorSideAEnabledFeedback` |
| c01.d15 | digital | `Device.UltrasonicSensorSideBEnabledFeedback` |
| c01.d17 | digital | `Device.PassiveInfraredSensorEnabledFeedback` |
| c01.d51 | digital | `Device.IdentityModeOnFeedback` |
| c01.a1 | analog | `Device.UltrasonicSensorSensitivityInOccupiedStateFeedback` |
| c01.a2 | analog | `Device.UltrasonicSensorSensitivityInVacantStateFeedback` |
| c01.a3 | analog | `Device.PassiveInfraredSensorSensitivityInOccupiedStateFeedback` |
| c01.a4 | analog | `Device.PassiveInfraredSensorSensitivityInVacantStateFeedback` |

Sent with no property change in the program:

- device digital: 4-10, 12, 16-20, 23-32; analog: 2, 5-10, 13-120, 200-220; serial: 1-120
- c01 digital: 1-2, 4, 6-8, 14, 16, 18-32, 49-50, 52-64; analog: 5-120; serial: 1-120

## Unknown frames not caused by a command

(none)
