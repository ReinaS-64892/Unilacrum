<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# MonoScript.m_PropertiesHash の再現調査

Unity 6000.0.67f1 の Win64 / Linux64 向け出力では、**型名を先頭に置き、Player の型ツリーを
続けて、一度だけ MD4 を計算する**と再現できた。以下は自作データの実測から得た式。
`||` はバイト列の連結を表す。

```text
I = UTF8(m_ClassName) || UTF8(m_Namespace) || UTF8(m_AssemblyName)
D = node[0] || node[1] || ... || node[N-1]

ClassID 114 の scriptID          = MD4(I)
ClassID 114 の型ハッシュ         = MD4(I || D)
MonoScript.m_PropertiesHash     = MD4(I || D)
```

最後の 2 箇所には同じ 16 バイトを書く。ClassID 115 は MonoScript 自身の型であり、
その型ハッシュは別に計算する。値はすべてファイル上のバイト順で表記した。

| 検証対象 | scriptID 一致 | 型ハッシュ一致 | 比較方法 |
|---|---:|---:|---|
| 自作スクリプト、最初の 6 出力 | 24/24 | 24/24 | Unity 出力の 114 と 115 を照合 |
| 自作スクリプト、追加の 5 出力 | 29/29 | 29/29 | 同上。型ツリー省略版も含む |
| SDK 3.11.0-beta.3 の 24 型 | 24/24 | 24/24 | 既存の自作 Humanoid 等での観測値と照合 |

自作 53 件は同じ型の再ビルドを含む。異なる `(I, D)` は 20 組。
[検算用 C#](../../checks/MonoScriptHash.cs) はこの 20 組を宣言から組み立てて照合する。
リポジトリ直下で .NET 10 以降の SDK を使う。Unity、SDK の DLL、Bundle は不要。

```bash
dotnet run --file checks/MonoScriptHash.cs
```

## 型の識別情報 I

クラス名、名前空間、アセンブリ名の順に、大文字小文字を保って UTF-8 で書く。
区切りのピリオド、長さ、終端 NUL、BOM、パディングは挿入しない。空の名前空間は 0 バイト。
名前空間やアセンブリ名に元から含まれるピリオドはそのまま残す。

アセンブリ名には [Editor で取得した](../../editor/SerializedObjectCapture.cs)
`MonoScript.m_AssemblyName` を使う。同じ自作 `Example.Tools.PluginEntry` を同一ソースから
2 通りにビルドした。型ツリーの 13 ノードと文字列領域はバイト単位で一致した。

| 入力 | m_AssemblyName | scriptID | m_PropertiesHash |
|---|---|---|---|
| asmdef | Experiment.Plugin | 383d0fd69d5dd0903924e24f9c569362 | df37bd361be4ab552e1d5aeee005c0bf |
| プリコンパイル DLL | Experiment.Plugin.dll | feab6603f6f25b728f2d778cec3d1eb0 | 87aff88f65b77df7e151191205e56f80 |

## Player の構造 D

ClassID 114 のルートから親を先に、子を宣言順にたどる。各ノードの入力は次の順で連結する。
文字列の規則は I と同じ。数値はファイル上の格納幅にかかわらず、すべて **4 バイトのリトルエンディアン**。

```text
node = UTF8(type) || UTF8(name)
    || LE32(byteSize) || LE32(typeFlags) || LE32(version) || LE32(metaFlag & 0x4000)
```

- `byteSize = -1` は `ff ff ff ff`。整列指定は `0` または `0x4000` を書く。
- 通常のノードの `typeFlags` は 0、配列ノードは 1。
  `[SerializeReference]` の自作例では `managedReference` の 2 と `ManagedReferencesRegistry` の 4 も必要だった。
  この 2 ノードを 0 に置き換えると不一致になった。
- 文字列テーブルのオフセット、ノード数、深さ、インデックス、オブジェクトの値は加えない。
  参照、文字列、配列の子ノードも含めて、実際の Player 用の型名・フィールド名を使う。
- ScriptableObject も MonoBehaviour も、今回の共通部分は `MonoBehaviour Base`、
  `m_GameObject`、`m_Enabled`、`m_Script`、`m_Name` とその子を合わせた **12 ノード、362 バイト**。
  その後にスクリプト固有の各フィールドが続く。

### 例 — Lab.Alpha の public int value

I は `AlphaLabAssembly-CSharp` の 23 バイト。D の最後は `intvalue` の 8 バイトと
`LE32(4) || LE32(0) || LE32(1) || LE32(0)` の 16 バイト。合計 23 + 362 + 24 = 409 バイトを処理する。

| 入力 | MD4 の結果 |
|---|---|
| I | `a2815ffa72ceff9fc734883b19438803` |
| D | `37a2c497db641a1f4f93abbefc712518` |
| **I ∥ D** | **`e7823d5ed05046b96f5061d6c8f6c981`** |
| D ∥ I | `707a9bd89c89e7814320a31e2b213c92` |
| MD4(I) ∥ D | `76a282293cef5f1caac803c98fe06be4` |
| I ∥ MD4(D) | `22d9504102c284ae7c270f331da1e81d` |
| MD4(I) ∥ MD4(D) | `a3f9006140f90b633d498ca90c2513ad` |

初回の Alpha と Beta は 13 ノードもローカル文字列 24 バイトも完全に一致し、I が異なる。
一方、Alpha の `value` を `other` に改名すると I は変わらず D が変わる。
どちらの変更でも型ハッシュが変わった。

## 自作型での再現条件

Linux 上の Editor で、空のプロジェクトの Assets 直下に次の型をクラス名と同名のファイルで作る。

```csharp
namespace Lab
{
    public class Alpha : UnityEngine.ScriptableObject
    {
        public int value;
    }
}
```

Beta も同じフィールド、Gamma は float value、Delta は int other とする。
各回 ScriptableObject.CreateInstance で新しいインスタンスを作り、AssetDatabase.CreateAsset で
クラス名の .asset を保存する。4 パスを 1 個の AssetBundleBuild.assetNames に指定し、
BuildPipeline.BuildAssetBundles で UncompressedAssetBundle、StandaloneWindows64 に出力する。
3 回目以降は ForceRebuildAssetBundle も指定した。自作データのみの出力を互換検証用に比較した。
以下はファイル上の順の十六進数。各行の変更は同じ型の前回からの差で、記載のない変更は引き継ぐ。

| 回 | 型と変更 | m_PropertiesHash |
|---|---|---|
| 1 | Lab.Alpha | e7823d5ed05046b96f5061d6c8f6c981 |
| 1 | Lab.Beta | 79560811190a8f125da47ee7ca9b0c08 |
| 1 | Lab.Gamma | 329638f9890566aec721715ddb7b8189 |
| 1 | Lab.Delta | 30366fc49780d437407fb891da772f26 |
| 2 | Alpha の value を other に改名 | e405c60514e21a36135971520999f20f |
| 2 | Beta の int を float に変更 | 561700a0ccade8e9df359c9d01782dc5 |
| 2 | Gamma に初期値 42 と static int n を追加 | 変化なし |
| 2 | Delta の .cs.meta の GUID を変更 | 変化なし |
| 3 | Alpha の名前空間を Alt に変更 | e93c9d38b921147a219e9259b60266b3 |
| 3 | Beta に UNITY_EDITOR 限定の public int ed を追加 | 変化なし |
| 3 | Gamma の n を [SerializeField] private int に変更 | 6eedd886de88f7579f038084debaafee |
| 3 | Delta に初期値 123 を追加 | 変化なし |
| 4 | Delta を Assembly-CSharp から Custom.asmdef に移動 | abb32e0ffdae711f0e1738b2bdec2348 |
| 5 | Alt.Alpha を Alt.Omega に改名、スクリプト GUID を維持 | 47824a62229382fd05d75b14a5db4521 |
| 5 | Beta に初期値 99 を追加 | 変化なし |
| 5 | Delta の other を public から [SerializeField] private に変更 | 変化なし |

4 回目に StandaloneLinux64 も出力し、4 型とも Win64 と一致した。

### 追加の対照実験

別の自作プロジェクトで 7 型を Win64、Win64 + `DisableWriteTypeTree`、Linux64、
変更後の Win64 の 4 回ビルドした。最後に PluginEntry だけを DLL から asmdef に変更し、1 回ビルドした。
Win64 と Linux64 はそれぞれ Editor のアクティブなビルドターゲットも合わせた。
型ツリーを省略した出力では通常版と同じ D を使い、7 型すべてで通常版と同じ結果になった。

| 自作型 | 条件と結果 |
|---|---|
| Bare | 名前空間も固有フィールドも空。基底を ScriptableObject から MonoBehaviour に変えても一致 |
| 実験.道具.表示 | `int 高さ` を UTF-8 で再現。`FormerlySerializedAs` を追加しても不変 |
| Conditional | Win64 は `int windows`、Linux64 は `float linux` を含む。scriptID は同一で型ハッシュが変化。`HideInInspector` によるメタフラグのビット 0 の変化は影響なし |
| TableAsset | bool、文字列を含む構造のリスト、Vector3、GameObject 参照。リストを空にしても不変 |
| PluginEntry | 上記の拡張子の比較。DLL は自作クラスのみを含む |
| OrderSample | 継承した非公開のシリアライズ対象フィールドの後で `byte count` と `int[] samples` の順序を入れ替えると型ハッシュが変化 |
| ReferenceHost | `[SerializeReference]` の参照先にあるフィールドを int から string に変えても、所有者の 35 ノードと型ハッシュは不変 |

## Unilacrum への適用

[WriteMonoScript](PrefabBundleWriter.cs) が出力する `m_AssemblyName` を
[TypeTree.CreateScript](TypeTree.cs) に渡す。キャプチャに同じアセンブリの
`MonoScriptAssemblyName` があればその表記を使い、競合する表記は拒否する。
旧キャプチャに記録がない場合は `.dll` 付きのファイル名を使う。元の表記は復元できない。

I を入力した時点で MD4 の状態を複製し、複製を確定して `scriptID` を得る。
元の状態には型ツリー生成中の各ノードを続けて入力する。確定した `TypeHash` の同じ 16 バイトを
ClassID 114 の型表と ClassID 115 の `m_PropertiesHash` に書く。
Unity 標準型は従来どおり D だけをハッシュ化する。

- [SDK 24 型のテスト](../../tests/AvatarScriptMetadataTests.cs) では、ルートの 3 型、コンポーネント 13 型、
  再生用スクリプト 8 型の実測値を照合する。[自作 Humanoid の比較](../../checks/AvatarUpload/README.md) では
  同じビルドの SDK 出力と Writer 出力の MonoScript レコード全体も照合した。
- [自作型のテスト](../../tests/MonoScriptHashTests.cs) では上記 20 組を、共通文字列を使う場合と
  ローカル文字列だけを使う場合の両方で検証する。`[SerializeReference]` の検証は所有者の型宣言に限る。
  参照グラフの書き出しには対応しない。

### SDK に含まれない型の出力確認

Unity 6000.0.67f1 で自作の `実験.Sample.LocalSettings : MonoBehaviour` を Prefab に付けた。
[PipelineFields](AvatarScriptLayout.cs) と同名・同順の公開フィールド 6 個に
`[HideInInspector]` を付けた。型は順に bool、bool、string、int を基底とする列挙型、string、
int を基底とする列挙型。アセンブリを asmdef と自作 DLL の 2 通りに切り替えて
`BuildPipeline.BuildAssetBundles` でビルドした。

Writer には同じクラスを `AvatarProfile.Pipeline` に指定した。Win64、Linux64 の両方で
スクリプト識別子、型ハッシュ、MonoScript レコードの全バイトが Unity 出力と一致した。

| m_AssemblyName | scriptID | m_PropertiesHash | MonoScript の長さ |
|---|---|---|---:|
| Example.HashSample | 8a383543403450ea624af6f802116179 | 9981c26eca5be4b52e606b2aa10bfbd2 | 104 バイト |
| Example.HashSample.dll | 9708afcbcc9a113a20c05c18f4310532 | 2e6f4abd4de9a6b9265d544f8cb9c0b0 | 108 バイト |

### 適用範囲と公開資料

[UnityDataTools の形式資料](https://github.com/Unity-Technologies/UnityDataTools/blob/main/Documentation/command-serialized-file.md)
では識別子の材料をアセンブリ、名前空間、クラス名の順に記載している。
この並びをそのまま使うと初回 Alpha の scriptID は `f71c21236449cfa829715dd540f44a73` になり、
実測した順序と異なる。今回の結果は 6000.0.67f1 の対象出力に限る。
他の Unity 版、参照先の独立した型表、すべての管理参照形式への適用は未検証。

[UnityDataTools の例](https://github.com/Unity-Technologies/UnityDataTools/blob/main/Documentation/analyze-examples.md)
には出力上の Hash128 が示されている。今回 Editor の MonoScript.FromScriptableObject の結果を
SerializedObject で調べても FindProperty("m_PropertiesHash") は null だった。
[CalculatePlayerSerializationHashForType](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Build.Content.ContentBuildInterface.CalculatePlayerSerializationHashForType.html)
は Player の TypeDB と Editor の場合を区別するが、このフィールドとの一致は明記されていない。
[Unity の注意書き](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Build.Content.ContentBuildInterface.html)
で内部利用向けとされているため、今回の検証や Writer では使用していない。
