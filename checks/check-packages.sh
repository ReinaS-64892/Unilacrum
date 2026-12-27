#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
# Test the built archives without modifying the user's VPM repository list.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-packages.XXXXXXXX")
echo "Package test projects: $work"
export UnityManaged="$data/Managed/UnityEngine"
export UNILACRUM_DIST="$work/dist"
dotnet run --project packaging -c Release
dotnet run --project samples -c Release -- "$work/room.ulac"
python3 - "$work" <<'PY'
import json, pathlib, sys, tarfile, zipfile
work = pathlib.Path(sys.argv[1])
dist = work / "dist"
archive, = dist.glob("*.zip")
assert set(dist.iterdir()) == {archive, archive.with_suffix(".tgz")}
tgz = archive.with_suffix(".tgz")
with tarfile.open(tgz) as tar, zipfile.ZipFile(archive) as zip:
    manifest = json.loads(zip.read("package.json"))
    package = manifest["name"]
    assert archive.stem == package + "-" + manifest["version"]
    assert {n for n in zip.namelist() if n.endswith(".dll")} == {
        "Runtime/" + dll + ".dll" for dll in ("Unilacrum.Exchange", "Unilacrum.Unity.Runtime",
                                            "Google.Protobuf", "System.Runtime.CompilerServices.Unsafe")}
    for name in zip.namelist():
        if name.endswith((".cs", ".proto")):
            assert zip.read(name).splitlines()[0] == b"// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception", name
    zip.extractall(work / "user-package")
    assert set(tar.getnames()) == {"package/" + name for name in zip.namelist()}
    for name in zip.namelist():
        assert tar.extractfile("package/" + name).read() == zip.read(name)
        assert not name.startswith(("Runtime/UnityEngine", "Runtime/UnityEditor"))
(work / "id").write_text(package)
(work / "manifest.json").write_text(json.dumps({"dependencies": {package: "file:" + str(tgz)}}))
PY
dotnet build "$work/user-package/Source~/unity" -c Release --artifacts-path "$work/rebuilt"
for mode in upm vpm; do
    p="$work/$mode"
    mkdir -p "$p"/{Assets,Packages,ProjectSettings}
    cp checks/UnitySmoke.cs "$p/Assets/"
    cp "$work/room.ulac" "$p/"
    printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
    if [[ $mode == upm ]]; then
        cp "$work/manifest.json" "$p/Packages/"
    else
        echo '{"dependencies":{}}' > "$p/Packages/manifest.json"
        (
            export HOME="$work" XDG_CONFIG_HOME="$work/config" XDG_DATA_HOME="$work/data" XDG_CACHE_HOME="$work/cache"
            vrc-get user-package add "$work/user-package"
            vrc-get install --project "$p" --offline --yes "$(cat "$work/id")"
        )
    fi
    UPM_CACHE_ROOT="$p/upm" XDG_CACHE_HOME="$p/cache" \
        "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
        -logFile "$p/editor.log" -executeMethod UnitySmoke.Run
    grep -F "UNILACRUM_SMOKE_OK $version" "$p/editor.log"
done
