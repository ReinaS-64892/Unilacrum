# SPDX-License-Identifier: AGPL-3.0-or-later
"""Export a source-only, relocatable copy of the optional Unity Editor package."""
from pathlib import Path
import json
import os
import subprocess
import zipfile

root = Path(__file__).resolve().parents[1]
package = Path("packages/io.github.reinas-64892.unilacrum.unity")
metadata = json.loads((root / package / "package.json").read_text())
output = Path(os.environ.get("UNILACRUM_DIST", root / "dist"))
output.mkdir(parents=True, exist_ok=True)
archive = output / f'{metadata["name"]}-{metadata["version"]}.zip'

# Never traverse local Unity projects, caches, build products or SDK packages.
tracked = subprocess.check_output(["git", "ls-files", "-z"], cwd=root).decode().split("\0")
exception = "AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt"
files = {"LICENSE.md": Path("LICENSE"), exception: Path(exception)}
for name in tracked:
    path = Path(name)
    if path.is_relative_to(package) and path.suffix in {".asmdef", ".cs", ".csproj", ".json", ".md", ".meta", ".shader"}:
        files[path.relative_to(package).as_posix()] = path
    elif (path.parent.as_posix() in {"src/Unilacrum.Exchange", "src/Unilacrum", "src/Unilacrum.AssetBundle", "unity"}
          and path.suffix in {".cs", ".csproj", ".targets"} or name == "editor/SerializedObjectCapture.cs"
          or name in {"schemas/behaviour.proto", "schemas/scene.proto", "schemas/yaml.proto"}
          or path.match("checks/LocalAvatar/*Capture.cs")):
        files["Source~/" + name] = path

with zipfile.ZipFile(archive, "w") as stream:
    for name, path in sorted(files.items()):
        source = root / path
        if source.is_symlink():
            raise ValueError(f"Expected a source file at {path}")
        content = source.read_bytes()
        if (name.startswith("Editor/") and path.suffix in {".cs", ".shader"} or name == "Tools~/VerifyUpload.cs"):
            if content.splitlines()[:1] != [b"// SPDX-License-Identifier: AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception"]:
                raise ValueError(f"Missing Unity linking permission on {path}")
        entry = zipfile.ZipInfo(f'{metadata["name"]}/{name}')
        entry.external_attr = 0o100644 << 16
        stream.writestr(entry, content, compress_type=zipfile.ZIP_DEFLATED)
print(archive)
