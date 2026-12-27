# SPDX-License-Identifier: AGPL-3.0-or-later
from collections import Counter
from pathlib import Path
import json, subprocess, sys

project, cli = Path(sys.argv[1]), sys.argv[2]
observed = [line.split("\t") for line in (project / "observed.tsv").read_text().splitlines()]
total = 0
for f in sorted((project / "Assets").glob("*.fbx")):
    expected = Counter((path, kind, int(number)) for asset, path, kind, number in observed
                       if asset == "Assets/" + f.name)
    actual = json.loads(subprocess.check_output(["dotnet", cli, "fbx-ids", f]))
    actual = Counter((o["Path"], o["Type"], o["FileId"]) for o in actual)
    assert actual == expected and len(actual) > 2, (f.name, expected-actual, actual-expected)
    total += len(actual)
print("FBX object identities verified:", total)
