# DeviceGen: from a sweep to a device OpenVP can run

1. Sweep the device (`tools/CipProbeSweep`). The run folder holds `joinmap.json` and `raw/feedback.json`.
2. `python3 tools/DeviceGen/make-map.py <run folder> src/OpenVP.SimplSharp/DeviceMaps/<Class>.map` condenses it: which join carries each property, and which event the program gets for it.
3. `tools/DeviceGen/regen.sh` writes `src/OpenVP.SimplSharp/MappedDevices.g.cs`: the classes a compiled program uses, for every device with a map.
4. `tools/regen-facades.sh`, then build and run the tests.

A model that wasn't swept can use a sibling's map: `derive-map.py`. Its map says so in the first line. After a new sweep of the sibling, run it again:

```
derive-map.py HdMd8x84kzE.map HdMd8x44kzE HdMd8x44kzE.map --outputs 4
derive-map.py DmRmc4kzScalerC.map DmRmcScalerC DmRmcScalerC.map --drop '^(HdmiIn|RelayPorts)\b'
```

## Where things come from

| What | Source |
|---|---|
| Which join a property uses, and the numbers sent | Observed on a real processor |
| Event numbers | Observed. A few that no sweep caught are listed in `make-map.py` (`SETTLED`, `NAMED`) with where they come from |
| Class, property and enum names, types and enum numbers | The public metadata of Crestron's SDK package. No code is read or copied |

## Good to know

- With `-Sample` a sweep tests the first ports and the last of a set. The ports between are filled in only if the last one is exactly where the first two predict.
- A simulated device only echoes: a setting is answered on its matching feedback. It doesn't play the hardware (an AirMedia with no presenter, an amplifier with no signal). Set those joins in the IP table.
- A real unit that signs on at the IP ID takes over from the simulation.
- The Flex systems (Teams, Zoom) are not simulated: they stay offline until a real one connects.
- AM-3200 and AM-3100: the processor raised event 277 (IP address) for the host name too, where the SDK names 278. The maps keep what was observed.
