#!/usr/bin/env bash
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
import hashlib, json, pathlib, sys, tarfile, zipfile
work = pathlib.Path(sys.argv[1])
dist = work / "dist"
listing = json.loads((dist / "index.json").read_text())
package, info = next(iter(listing["packages"].items()))
version, metadata = next(iter(info["versions"].items()))
archive = dist / metadata["url"].split("/")[-1]
assert hashlib.sha256(archive.read_bytes()).hexdigest() == metadata["zipSHA256"]
tgz = archive.with_suffix(".tgz")
with tarfile.open(tgz) as tar, zipfile.ZipFile(archive) as zip:
    manifest = json.loads(zip.read("package.json"))
    assert (manifest["name"], manifest["version"]) == (package, version)
    assert set(tar.getnames()) == {"package/" + name for name in zip.namelist()}
    for name in zip.namelist():
        assert tar.extractfile("package/" + name).read() == zip.read(name)
        assert not name.startswith(("Runtime/UnityEngine", "Runtime/UnityEditor"))
(work / "id").write_text(package)
(work / "manifest.json").write_text(json.dumps({"dependencies": {package: "file:" + str(tgz)}}))
PY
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
            python3 -m http.server 8765 --bind 127.0.0.1 --directory "$work/dist" &
            server=$!
            trap 'kill "$server" 2>/dev/null || true' EXIT
            sleep 1
            kill -0 "$server"
            vrc-get repo add http://127.0.0.1:8765/index.json --no-update
            vrc-get install --project "$p" --no-update --yes "$(cat "$work/id")"
        )
    fi
    UPM_CACHE_ROOT="$p/upm" XDG_CACHE_HOME="$p/cache" \
        "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
        -logFile "$p/editor.log" -executeMethod UnitySmoke.Run
    grep -F "UNILACRUM_SMOKE_OK $version" "$p/editor.log"
done
