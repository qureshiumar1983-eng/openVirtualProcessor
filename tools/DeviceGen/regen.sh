#!/usr/bin/env bash
# Regenerate MappedDevices.g.cs for every device that has a map. Needs the .NET SDK; the Crestron SDK comes from NuGet.
set -euo pipefail
cd "$(dirname "$0")/../.."
out=src/OpenVP.SimplSharp/MappedDevices.g.cs; tmp=$(mktemp -d)
dotnet build tools/CipProbeSweep/ProbeTestProgram -c Release -v q --nologo >/dev/null
bin=tools/CipProbeSweep/ProbeTestProgram/bin/Release/net472
ref=$(ls -d "${NUGET_PACKAGES:-$HOME/.nuget/packages}"/microsoft.netframework.referenceassemblies.net472/*/build/.NETFramework/v4.7.2 | tail -1)
dotnet build src/OpenVP.SimplSharp -c Release -o "$tmp/shim" -p:WithoutMappedDevices=true -v q --nologo >/dev/null
dotnet run --project tools/DeviceGen -v q -- "$ref;$ref/Facades;$bin" "$tmp/shim/OpenVP.SimplSharp.dll" "$out" $(ls src/OpenVP.SimplSharp/DeviceMaps/*.map | xargs -n1 basename | sed 's/\.map$//')
