<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# Unilacrum 互換性検証

**partial**　Unity 6000.0.67f1 → 6000.0.67f1

比較対象は名前、階層、兄弟順、Active・Tag・Layer・StaticFlags、ローカル位置・回転・スケール。partial は省略あり、unityOnly は Unity 読込のみ、skipped は対象外。

unityOnly 1 / skipped 1 / matched 1 / partial 2

|ファイル|結果|ノード|省略数|詳細・最初の省略|
|---|---|---:|---:|---|
|Assets/Color.mat|unityOnly|0|0|UnityEngine.Material|
|Assets/Editor/ReportFixture.cs|skipped|0|0|Outside round-trip scope|
|Assets/Hierarchy.unity|matched|2|0||
|Assets/Linked.prefab|partial|2|2|/0: unsupported component UnityEngine.MeshFilter|
|Assets/Partial.prefab|partial|2|1|/0: unsupported component UnityEngine.MeshFilter|
