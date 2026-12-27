#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
mono="$data/MonoBleedingEdge"
dotnet build unity -c Release -p:UnityManaged="$data/Managed/UnityEngine"
out=unity/bin/Release/netstandard2.1
"$mono/bin/mono" "$mono/lib/mono/4.5/mcs.exe" \
    -r:"$mono/lib/mono/4.5/Facades/netstandard.dll" -r:System.Numerics \
    -r:"$out/Unilacrum.Exchange.dll" -out:"$out/Exchange.exe" samples/Exchange.cs
"$mono/bin/mono" "$out/Exchange.exe"
