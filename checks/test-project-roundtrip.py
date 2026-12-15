"""Run locally on synthetic project data. Never requires a private project."""
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile

repo = Path(__file__).resolve().parent.parent
project = repo / "checks/ProjectRoundTrip"
subprocess.run(["dotnet", "build", str(project), "-c", "Release"], check=True)
tool = ["dotnet", str(project / "bin/Release/net10.0/ProjectRoundTrip.dll")]


def run(expected, *args):
    result = subprocess.run([*tool, *args], capture_output=True)
    assert result.returncode == expected, (result.stdout, result.stderr)
    share = (args[-2] if args[-1] == "--scenes" else args[-1]) / "share"
    for data in [result.stdout, result.stderr, *(p.read_bytes() for p in share.iterdir())]:
        for secret in [b"SECRET", str(work).encode(), guid.encode(), b"12345678912345678",
                       b"TopSecret", b"U0VDUkVU", b"536563726574", b"c" * 32, b"11500000"]:
            assert secret not in data, secret
    return json.loads((share / "report.json").read_text())


def write(path, text):
    path.write_text(text, encoding="utf-8")


with tempfile.TemporaryDirectory() as temp:
    work = Path(temp)
    src = work / "SECRET-Project"
    for folder in ["Assets/Empty", "ProjectSettings", "Packages"]:
        (src / folder).mkdir(parents=True)
    write(src / "ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.0.67f1")
    write(src / "Packages/manifest.json", '{"dependencies":{}}')
    guid = "a" * 32
    original = src / "Assets"
    write(original / "SECRET.asset.meta", "fileFormatVersion: 2\nguid: " + guid +
          "\nNativeFormatImporter:\n  mainObjectFileID: 12345678912345678\n")
    write(original / "SECRET.asset", """--- !u!114 &12345678912345678
MonoBehaviour:
  m_Name: TopSecret
  SECRET: 536563726574
  m_Children: [{fileID: -2}]
--- !u!114 &-2
MonoBehaviour:
  m_Name: Other
""")
    write(original / "SECRET.prefab", "--- !u!1 &9\nGameObject:\n  m_Mesh: {fileID: 12345678912345678, guid: "
          + guid + ", type: 2}\n")
    (original / "SECRET.fbx").write_bytes(b"SECRET\0binary")
    out = work / "out"
    result = run(0, "run", src, out)
    assert result["Status"] == "matched" and result["YamlFiles"] == 3
    with zipfile.ZipFile(out / "private/project.ulac") as archive:
        assert "project.pb" in archive.namelist()
    dest = out / "private/Restored"
    assets = dest / "Assets"
    assert (assets / "Empty").is_dir()
    assert (assets / "SECRET.fbx").read_bytes() == b"SECRET\0binary"
    for path in [assets / "SECRET.asset", assets / "SECRET.asset.meta", assets / "SECRET.prefab"]:
        write(path, path.read_text().replace(guid, "b" * 32).replace("12345678912345678", "42").replace("-2", "-7"))
    result = run(0, "compare", src, dest, work / "ids")
    assert result["RemappedIds"] >= 4
    prefab = assets / "SECRET.prefab"
    write(prefab, prefab.read_text().replace("fileID: 42", "fileID: -7"))
    asset = assets / "SECRET.asset"
    write(asset, asset.read_text().replace("TopSecret", "SECRET-other").replace("536563726574", "U0VDUkVU"))
    (assets / "SECRET.fbx").write_bytes(b"SECRET\0other!")
    (assets / "Empty").rmdir()
    write(assets / "SECRET.txt", "SECRET")
    result = run(1, "compare", src, dest, work / "differences")
    assert result["Counts"] == {"ReferenceTarget": 1, "Value": 2, "Content": 1, "Missing": 1, "Extra": 1}, result
    assert any("m_Name" in x["Position"] for x in result["Examples"])
    write(original / "SECRET.prefab", """--- !u!1 &1
GameObject:
  m_Name: SECRET
  m_Component:
  - component: {fileID: 2}
--- !u!4 &2
Transform:
  m_GameObject: {fileID: 1}
  m_LocalPosition: {x: 1, y: 2, z: 3}
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_Father: {fileID: 0}
  m_Children: []
""")
    scene_run = work / "scene-run"
    result = run(0, "run", src, scene_run, "--scenes")
    assert result["Scenes"] == 1 and result["SceneChanges"] == 0
    assert len(list((scene_run / "private/scenes").glob("*.ulac"))) == 1
    large = shutil.copytree(src, work / "large")
    for i in range(505):
        write(large / "Assets" / f"SECRET{i}.assetbundle", "SECRET")
    write(large / "Packages/SECRET.cs", "// SECRET")
    write(large / "Packages/SECRET.cs.meta", "fileFormatVersion: 2\nguid: " + "c" * 32 + "\n")
    prefab = large / "Assets/SECRET.prefab"
    components = "".join(f"  - component: {{fileID: {i}}}\n" for i in range(3, 6))
    scene = prefab.read_text().replace("--- !u!4", components + "  m_Layer: 3\n  m_TagString: SECRET\n  m_IsActive: 0\n  m_StaticEditorFlags: 2147483650\n--- !u!4")
    for i, file_id in enumerate([11500000, 11500000, 11500001], 3):
        scene += (f"--- !u!114 &{i}\nMonoBehaviour:\n  m_GameObject: {{fileID: 1}}\n"
                  f"  m_Script: {{fileID: {file_id}, guid: {'c' * 32}, type: 3}}\n")
    write(prefab, scene)
    write(large / "Assets/Broken.prefab", "--- !u!1001 &6\nPrefabInstance: {}\n")
    write(large / "Assets/Nested.prefab", """--- !u!1001 &6
PrefabInstance:
  m_Modification:
    m_TransformParent: {fileID: 0}
    m_Modifications:
    - target: {fileID: 1, guid: cccccccccccccccccccccccccccccccc, type: 3}
      propertyPath: SECRET
      value: SECRET
      objectReference: {fileID: 0}
  m_SourcePrefab: {fileID: 100100000, guid: cccccccccccccccccccccccccccccccc, type: 3}
--- !u!4 &9 stripped
Transform:
  m_CorrespondingSourceObject: {fileID: 2, guid: cccccccccccccccccccccccccccccccc, type: 3}
  m_PrefabInstance: {fileID: 6}
""")
    result = run(2, "run", large, work / "many", "--scenes")
    assert result["FormatVersion"] == 2
    assert result["Counts"]["Excluded"] == result["SuppressedDuplicates"] == 505
    assert len(result["Examples"]) == 500
    assert "InvalidWithPrefab" in {x["Code"] for x in result["Examples"]}
    assert result["Counts"] == {"Excluded": 505, "InvalidWithPrefab": 1}
    assert result["Classes"]["114"] == dict(Seen=3, Files=1, Omitted=0, ImportFailed=0, VerifiedGeneric=3)
    assert result["SceneChanges"] == 0 and "Component" not in result["Counts"]
    assert [s["Counts"]["VerifiedGeneric"] for s in result["Scripts"]] == [2, 1]
    assert result["VerifiedNonDefaultAttributes"] == dict(Active=1, Layer=1, Tag=1, StaticFlags=1)
    assert result["Classes"]["1001"]["ImportFailed"] == 1
    assert result["ImportOutcomes"] == dict(Imported=2, InvalidWithPrefab=1)
    assert result["VerifiedPrefabInstances"] == result["VerifiedStripped"] == result["VerifiedOverrides"] == 1
    assert [s["Counts"]["Seen"] for s in result["Scripts"]] == [2, 1]
    assert all(s["Kind"] == "PackageSource" for s in result["Scripts"])
    mapping = json.loads((work / "many/private/scripts.json").read_text())
    assert {m["FileId"] for m in mapping.values()} == {11500000, 11500001}
    assert result["DirectoryHotspots"][0]["Count"] == 505
    assert sum(g["Count"] for g in result["Breakdown"]) == result["Incomplete"]
    write(original / "no-header.asset", "SECRET: value")
    (original / "binary.asset").write_bytes(b"SECRET\0")
    write(original / "bad.asset", "SECRET: [bad")
    write(original / "SECRET.assetbundle", "SECRET")
    result = run(2, "run", src, work / "bad")
    assert result["Counts"]["MissingHeader"] == result["Counts"]["NulInPrefix"] == 1
    assert result["Status"] == "incomplete" and "Excluded" in result["Counts"]
    assert (work / "bad/private/Restored/Assets/bad.asset").read_text() == "SECRET: [bad"
    assert not (work / "bad/private/Restored/Assets/SECRET.assetbundle").exists()
    assert subprocess.run([*tool, "run", src, src / "new"]).returncode == 2
    assert not (src / "new").exists()
    print("Project archive, ID remap, reference target, differences, partial coverage and privacy checks passed.")
