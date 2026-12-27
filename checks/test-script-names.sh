#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")/.."
version=${UnityVersion:-6000.0.67f1}
data=${UnityData:-"$HOME/Unity/Hub/Editor/$version/Editor/Data"}
work=$(mktemp -d "${TMPDIR:-/tmp}/ulac-names.XXXXXXXX")
echo "Script names ($version) $work"
p="$work/project"
mkdir -p "$p"/{Assets/Editor,Packages,ProjectSettings}
printf 'm_EditorVersion: %s\n' "$version" > "$p/ProjectSettings/ProjectVersion.txt"
echo '{"dependencies":{}}' > "$p/Packages/manifest.json"
cat > "$p/Assets/Editor/ScriptProbe.cs" <<'CS'
using UnityEditor;
using System.IO;
public static class ScriptProbe
{
    public static void Dump()
    {
        using (var output = File.CreateText("observed.tsv"))
        foreach (var path in Directory.GetFiles("Assets", "*.cs"))
        {
            var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long id))
                throw new System.Exception(path);
            var type = script.GetClass();
            output.WriteLine($"{path}\t{guid}\t{id}\t{type?.Assembly.GetName().Name}\t{type?.FullName}");
        }
    }
}
CS
cd "$p/Assets"
echo 'public abstract class Parent : UnityEngine.MonoBehaviour {}' > Parent.cs
echo 'namespace Demo { internal class Child : Parent {} }' > Other.cs
echo "class Outer : Parent { public enum Option { On, Off } }" > Container.cs
echo 'class Plain {} class Real : Parent {}' > Plain.cs
echo 'class Helper {} class Solo : Parent {}' > Mixed.cs
echo 'class A : Parent {} class B : Parent {}' > Two.cs
echo 'class Pick : Parent {} class Second : Parent {}' > Pick.cs
echo 'partial class Split : Parent {}' > Split.cs
echo 'partial class Split {}' > Piece.cs
echo 'partial class Single : Parent {}' > Part.cs
echo 'class Generic<T> : Parent {}' > Generic.cs
echo 'namespace X { class Many : Parent {} } namespace Y { class Extra {} }' > Many.cs
printf 'namespace X { class Guard : Parent {} }\n#if NEVER\nnamespace Y { class Unused {} }\n#endif\n' > Guard.cs
echo 'class Data : UnityEngine.ScriptableObject {}' > AssetFile.cs
cd - >/dev/null
UPM_CACHE_ROOT="$work/upm" XDG_CACHE_HOME="$work/cache" \
    "$data/../Unity" -batchmode -nographics -quit -projectPath "$p" \
    -logFile "$work/editor.log" -executeMethod ScriptProbe.Dump
cut -f1,3- "$p/observed.tsv" | sort
python3 - "$p" <<'PY'
import json, pathlib, sys
p = pathlib.Path(sys.argv[1])
scripts = {}
for i, line in enumerate((p / "observed.tsv").read_text().splitlines()):
    path, guid, file_id, _, _ = line.split("\t")
    scripts[f"S{i:06}"] = dict(Path=path, Guid=guid, FileId=int(file_id))
(p / "scripts.json").write_text(json.dumps(scripts))
PY
dotnet run -c Release --project checks/TypeReport -- "$p" "$work/results" --scripts "$p/scripts.json"
python3 - "$p" "$work/results/private/matches.json" <<'PY'
import json, pathlib, sys
p = pathlib.Path(sys.argv[1])
observed = {}
for line in (p / "observed.tsv").read_text().splitlines():
    path, _, _, assembly, name = line.split("\t")
    observed[path] = (assembly, name)
matches = json.loads(pathlib.Path(sys.argv[2]).read_text())
resolved = set()
for match in matches:
    path = match["Path"]
    if match["Name"] is None:
        continue
    assert (match["Assembly"], match["Name"]) == observed[path], (match, observed[path])
    resolved.add(path)
    expected = "UniqueSourceCandidate" if path in ("Assets/Other.cs", "Assets/Container.cs") else "SourceFile"
    assert match["Status"] == expected, match
assert resolved == {"Assets/" + name + ".cs" for name in ("Other", "Container", "Pick", "Split", "Many", "Guard")}, resolved
print("All static MonoBehaviour matches agree with MonoScript.GetClass().")
PY
