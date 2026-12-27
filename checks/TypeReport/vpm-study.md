<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# VPM 公開ソースでの条件コンパイル調査

TypeReport（65bfd47）で、同じソースに対するシンボルの有無が型抽出に与える影響を比較した。Unity 実機との一致率や特定の利用者のプロジェクトの構成を示す数値ではない。

| 公開パッケージ | 版 | 既定の型数 | 追加定義ありの型数 |
| --- | --- | ---: | ---: |
| [Modular Avatar](https://github.com/bdunderscore/modular-avatar) | 1.19.5 | 37 | 42 |
| [NDMF](https://github.com/bdunderscore/ndmf) | 1.15.3 | 16 | 16 |
| [Avatar Optimizer](https://github.com/anatawa12/AvatarOptimizer) | 1.9.25 | 27 | 30 |
| [TexTransTool](https://github.com/ReinaS-64892/TexTransTool) | 1.0.2 | 49 | 49 |
| [TexTransCore](https://github.com/ReinaS-64892/TexTransCore) | 0.2.0 | 0 | 0 |
| [VRCQuestTools](https://github.com/kurotu/VRCQuestTools) | 3.0.5 | 13 | 13 |

## 比較方法

各パッケージのライセンスを確認し、MIT の対象となる C# を使用した。空の Assets と Packages を持つ一時ディレクトリを作り、各 VPM 配布物の .cs、.asmdef、.asmref と対応する .meta を Packages/パッケージ名/ 以下に配置した。末尾が ~ のディレクトリと Unity ソースへの参照を含む Avatar Optimizer の MaxTextureSizeProcessor.cs は除外した。合計 1,438 個の .cs と 40 個の .asmdef を使用した。外部 DLL、VRChat SDK、Unity のバイナリは解析に使わず、パッケージのコードも実行していない。

```sh
dotnet run -c Release --project checks/TypeReport -- "$sample" "$out/default"
dotnet run -c Release --project checks/TypeReport -- "$sample" "$out/with-defines" \
  --define MA_VRCSDK3_AVATARS --define AAO_VRCSDK3_AVATARS
```

## 観測結果

- 具象 MonoBehaviour は 142 → 150 型、関連データ型は 99 → 116 型、保存候補は 483 → 534 フィールド。新たに抽出できた 8 型のうち MergePhysBone だけで 30 フィールドを占めた。
- 既存の型にも変化があった。ModularAvatarSyncParameterSequence.Parameters の型は UnityEngine.Object から VRCExpressionParameters に変わり、ModularAvatarMenuItem.Control は抽出結果から消えた。SDK がない条件での静的解析結果なので、実際に Unity が保存する内容は別途検証が必要。
- 型不明のフィールドは 5 → 9 件。定義を有効にして解析対象が広がると、依存先の不足も新たに現れる。
- 既定の UnknownBase 263 件について、一時的に型の宣言元を集計すると 247 件が Editor/ 配下だった。ディレクトリだけで一律に除外せず、実際にシーンから参照されたスクリプトへの影響を別集計したい。
- CLI の --define は全アセンブリに適用される。実プロジェクトで同等の条件を再現するには、導入済みのパッケージ名と版を調べ、asmdef ごとに versionDefines を評価してから defineConstraints と C# の条件分岐に反映する必要がある。

## 自動解決の検証

同じ 6 パッケージを使い、手動の --define を外して再計測した。VRChat SDK のソースや DLL は使っていない。検証用の別コピーに限り、次の内容を Packages/vpm-manifest.json に置いた。

```json
{
  "dependencies": { "com.vrchat.avatars": { "version": "^3.9.0" } },
  "locked": {
    "com.vrchat.avatars": { "version": "3.10.6", "dependencies": { "com.vrchat.base": "3.10.6" } },
    "com.vrchat.base": { "version": "3.10.6" }
  }
}
```

| 条件 | 具象 MonoBehaviour | 保存候補 | 関連データ型 |
| --- | ---: | ---: | ---: |
| 6 パッケージの実体のみ | 142 | 483 | 99 |
| 検証用の VPM ロックを追加 | 151 | 534 | 116 |

以前に手動指定で検出した 150 型の全フィールド定義が一致した。追加の 1 型は NDMF の Editor 用 ContextHolder。SDK 自体は参照していないため、フィールドの型不明は 9 件残った。Avatar Optimizer の 3.x という式は InvalidVersionExpression として記録された。

## VRChat SDK 3.10.6 の外部参照

[公式 VPM リポジトリ](https://vrchat.github.io/packages/index.json) の Base と Avatars の配布物を一時ディレクトリで SHA-256 照合した。既存の 6 パッケージに SDK の package.json、選択対象 DLL と .meta を加え、TypeReport の --scenes --vrchat-sdk で検証した。SDK のコードは実行せず、DLL や外部ソースは配布物やリポジトリに含めない。

- Editor 設定で 11 本の SDK DLL から 44 個の具象 MonoBehaviour を検出。MA の ModularAvatarMenuItem.Control を VRCExpressionsMenu.Control として解決し、内部の 9 フィールドを取得できた。
- MA の 3 型と VRCPhysBone、VRCPhysBoneCollider を含む自作 Prefab で、5 文書すべての YAML 往復に成功。後者 2 型は同一 DLL を参照する。検証用に任意の異なる fileID と明示的な m_EditorClassIdentifier を与えた。実プロジェクトの fileID との対応は別途確認が必要。
- SDK を参照しない C# アプリで .ulac を読み、Control.name を参照し、2 型の radius を変更して YAML 出力に反映できた。
- DLL だけの抽出では UniTask と Collections.Pooled が未解決だった。同梱の UniTask のソースの一部と asmdef を配置し、Dependencies/Managed を --dll-dir で追加すると、選択済み DLL での MissingPluginDependency は 0 件になった。Unity の API をすべて解決する検査ではなく、Roslyn の宣言診断や保存されていないフィールドの Missing は残る。
- 別途 checks/test-types.sh では SDK と同じ配置に自作の 2 型入り DLL を置き、Unity 6000.0.67f1 の公開 API で対応表を一括生成。対応表なしの NeedsBinding と、対応表を利用した型の特定、外部での編集と Unity への再読込を確認した。

## フィールド型の個別照合

MA 1.19.5、TexTransTool 1.0.2、Avatar Optimizer 1.9.25、VRChat SDK 3.10.6 の型情報と自作 Prefab で、同一入力を b7f701c と修正版で比較した。各コンポーネントを一つずつ配置し、配列は一要素とした。SDK の識別にはテスト用の fileID と明示的なクラス識別子を使った。

| 対象 | 変更前 | 修正後 |
|---|---|---|
| ModularAvatarBoneProxy.boneReference | UnknownType 1 | Matched 1 |
| MaterialModifier.OverrideProperties 内の PropertyType | UnknownType 1 | Matched 1 |
| VRCAvatarDescriptor.baseAnimationLayers 内の mask | UnknownType 1 | Matched 1 |
| AtlasTexture.AtlasSetting.TextureIndividualFineTuning 内の CompressionData.OverrideTextureFormat | UnknownType 1 | Matched 1 |
| AtlasTextureExperimentalFeature.TextureIndividualFineTuning 内の CompressionData.OverrideTextureFormat | UnknownType 1 | Matched 1 |
| TextureConfigurator.CompressionSetting.OverrideTextureFormat | UnknownType 1 | Matched 1 |
| MergePhysBone の各設定内の curve と curveX/Y/Z | UnknownField 15 | Matched 15 |

両方で7文書の往復が一致した。直下とネストの合計で Matched は 21 → 42、UnknownType は 6 → 0、UnknownField は 15 → 0。テストで省略した保存キーの Missing は 201 のまま。列挙型は整数として扱い、Unity のバージョンに依存する列挙値名は補完しない。AnimationCurve は参照型なので、C# の nullable 注釈があってもインラインのマッピングとして扱う。Unity 6000.0.67f1 での自作型の検証は `checks/test-types.sh` で行う。
