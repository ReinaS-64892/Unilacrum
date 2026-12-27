<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# Unity プロジェクト互換性レポート

Linux、.NET 10 SDK、起動可能な Unity Editor とライセンスを使う。リポジトリのルートで実行する。第 1 パスは Assets、Packages、ProjectSettings を含むプロジェクトのルート、第 2 パスはその外にある新規出力先。

```bash
bash checks/check-project.sh --trusted /path/to/MyGame /tmp/MyGame-report-6000
```

**信頼できるプロジェクトだけに使用する。** Unity はパッケージを解決し、プロジェクトの Editor スクリプトやプラグインを実行し得る。一時コピーはセキュリティ上の隔離環境ではない。ログにはローカルパスなどが含まれる場合がある。

## 比較手順

1. Assets、Packages、ProjectSettings を一時ディレクトリにコピーする。Library や Temp は持ち込まない。リンクは拒否し、.bundle、.assetbundle、.unity3d は除外する。外部の相対パスに依存するローカルパッケージや競合する DLL には未対応。
2. テスト用の [ProjectProbe.cs](ProjectProbe.cs) を一時コピーの Editor フォルダーに配置する。製品 DLL は UnityEditor に依存しない。元のプロジェクトは Unity で開かない。
3. 実際の Unity で Assets 以下の .unity、.prefab、.fbx を開き、UnityScene.Import → .ulac メモリ往復 → UnityScene.Export の前後を比較する。名前、親子関係、兄弟順、activeSelf、タグ、レイヤー、StaticEditorFlags のビット列、位置とスケールの差（各ベクトルの距離 0.00001 以下）、回転差（0.05 度以下）を検査する。省略の /0/1 は先頭ルートの 2 番目の子を示す。
4. .mat と .asset は Unity の公開 API によるロードを確認する。その他のファイルは対象外として記録する。.meta はインポート用に保持する。プロジェクトの全機能、レンダリング、メッシュ・マテリアルの逆変換、YAML のバイト一致は検査しない。
5. 一時コピーを削除し、report.md、report.json、Unity 起動時の editor.log を出力先に残す。起動前のエラーではログは生成されない。

## 判定

| ファイル単位の結果 | 意味 |
| --- | --- |
| matched | 比較範囲内で一致 |
| partial | 比較値は一致したが未対応要素を省略。全件の詳細は JSON の losses を参照 |
| failed | 個別の読込・変換失敗または値の不一致 |
| unityOnly | Unity でのロードのみ成功 |
| skipped | 比較対象外 |

終了コード 0 は比較できた対象があり、failed と partial がない場合。1 は failed、partial、または比較対象なし（untested）。2 は起動・コンパイル・入力などの検証基盤のエラー。unityOnly と skipped は一致件数に含めない。コンソールの全メッセージの分類は行わないため、インポート警告などは editor.log で確認する。

## バージョン別の検証

標準では 6000.0.67f1 を使う。別の版では UnityVersion を、標準配置以外では UnityData も指定し、出力先を分けて繰り返す。元の版、指定版、実行版は JSON に記録される。古い Editor で新しいプロジェクトを開けない場合は実行失敗として残る。

```bash
UnityVersion=6000.0.67f1 UnityData="$HOME/Unity/Hub/Editor/6000.0.67f1/Editor/Data" \
  bash checks/check-project.sh --trusted /path/to/MyGame /tmp/MyGame-second-run
```

## 検証基盤の回帰テスト

`bash checks/test-report.sh` は Unity でテスト専用のプロジェクトを作成し、上記コマンドの判定、実行版、元の 3 ディレクトリのファイル一覧と SHA-256 の不変性を確認する。[実行結果の例](example-report.md) では意図的に MeshFilter を含めて partial を検証している。

同じテストで [YamlReport](YamlReport) も実行する。Unity が作成した Linked.prefab 内の MeshRenderer と、その参照先 Color.mat の GUID・fileID を公開 API で取得し、[検証スクリプト](verify-yaml.py) が YAML 単独の結果と比較する。Python 3 が必要。作業ディレクトリの yaml.json と project/ids.txt で照合結果を追跡できる。

## YAML ⇄ Protobuf の再インポート検証

`bash checks/test-yaml.sh` は一時プロジェクトに Unity の公開 API でシーン、Prefab、Material、三角形の Mesh アセットを作成する。対応する .meta を含めて CLI で通常の往復を行い、cmp で原本との一致を確認する。別途、原文なしの .pb から復元したファイルだけを新規プロジェクトに入れ、シーンの親子関係、頂点、Prefab の MeshRenderer と Material の GUID・fileID および参照の一致を検証する。成功時は UNILACRUM_YAML_OK と実行版を表示する。

## Unity YAML と SceneDocument の相互変換

`bash checks/test-scene-yaml.sh` で Unity が作成したシーンとメッシュ付き Prefab を .ulac に取り込み、順に Prefab とシーンとして新規プロジェクトに出力する。外部 C# サンプルの .ulac → Prefab → .ulac → シーンも検証する。Unity 側のパッケージは不要。公開 API で階層・ローカル変換・三角形・マテリアル・リソース共有を確認し、成功時に UNILACRUM_SCENE_YAML_OK と実行版を表示する。
