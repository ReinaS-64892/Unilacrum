<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# 非公開 Unity プロジェクトの往復テスト

.NET 10 SDK でリポジトリ直下から実行する。Unity Editor は起動せず、対象プロジェクトのスクリプトも実行しない。検査中に元ファイルを書き換えると差分に含まれるため、変更を保存してから実行する。

```sh
dotnet run -c Release --project checks/ProjectRoundTrip -- run "/path/to/MyGame" "/path/to/new-results" --scenes
```

入力は Assets、Packages、ProjectSettings のあるプロジェクトのルート。出力には入力の外側にある未使用のディレクトリを指定する。非公開の作業領域にアーカイブと復元プロジェクトの両方が入る空きを確保する。自動アップロードやサーバー起動は行わない。

## 抽象モデルから全 YAML 文書を復元して検査する

```sh
dotnet run -c Release --project checks/ProjectRoundTrip -- run "/path/to/MyGame" "/path/to/model-results" --model
```

`--model` はプロジェクトの復元経路自体を変更する。`--scenes` は従来の復元に独立したシーン検査を追加する。両者は別々に実行する。

- Assets、Packages、ProjectSettings の .unity と .prefab は [SceneArchive](../../schemas/project.proto) 内の ScenePackage を経由する。GameObject の属性、Transform と RectTransform の位置・回転・スケール、親子関係、ルート順、コンポーネント順は読み戻した SceneDocument から生成する。参照先のメッシュやマテリアルはプロジェクト内の別エントリーとして保持する。
- 文書順、モデルに専用項目がないキー、UI 固有属性、タグ、元の浮動小数点表記などを補助データに残す。型付きの値は対応する箇所を空にして格納する。非標準の浮動小数点表記は同じ float 値の場合だけ再使用する。シーンの汎用コンポーネント、設定、PrefabInstance などは ScenePackage 内の文書から復元する。
- シーンに未接続の文書と、.asset、.mat、.meta、.yaml などは順序と重複キーを保持する汎用の [YAML 文書モデル](../../schemas/yaml.proto) を使う。専用の型モデルへの変換率と構造の一致率は別に評価する。拡張子の一覧にないファイルでも先頭が `%YAML` または `--- !u!` なら検査対象にする。
- 拡張子が .asset でも、128 MiB 以下で JSON のオブジェクトまたは配列としてファイル全体を読み取れる場合はバイト単位で保存する。LightingData.asset は、先頭に Unity YAML のヘッダーやコメントがなく最初の 4096 バイトに NUL を含む場合にバイナリ候補として同じ扱いにする。内部構造は解析しない。SHA-256 が一致した件数を `VerifiedByteAssets` の `JsonAsset` と `BinaryLightingData` に記録する。これらは ByteFiles の内数で、YAML 文書の構造一致数には含めない。
- YAML の解析やモデル化に失敗したファイルは未検証とし、原文での代替復元を行わない。バイナリ版 .asset など YAML と判定したファイルが未対応の場合も同様。FBX 等の非 YAML ファイルは従来どおりバイト単位で保存・照合する。復元結果をバックアップとして扱わない。
- `SceneModels` は格納したシーンと Prefab のファイル数。`SceneDocuments` は ScenePackage 経由の文書数。`GenericDocuments` は汎用モデルだけで格納した文書数で、`DetachedDocuments` はそのうち未接続の文書数。`MatchedDocuments` は `ComparedDocuments` のうち差分がない文書数。欠落・追加や未検証は比較済みの分母から外れるため、必ず Status、Changes、Incomplete も確認する。

信頼できる手元のプロジェクトアーカイブだけを使って再復元する場合は次のように実行する。復元先は新しい出力先の private/Restored。restore 単独では一致判定を行わない。

```sh
dotnet run -c Release --project checks/ProjectRoundTrip -- restore "/path/to/model-results/private/project.ulac" "/path/to/replay"
dotnet run -c Release --project checks/ProjectRoundTrip -- compare "/path/to/MyGame" "/path/to/replay/private/Restored" "/path/to/recheck"
```

## シンボリックリンクを扱う

`run` と `compare` の末尾に `--links` を指定する。ファイルとディレクトリの両方に適用する。入力プロジェクト自体と出力先には実ディレクトリを使う。

| 指定 | アーカイブと復元 | 比較対象 |
|---|---|---|
| `--links ignore`（既定） | リンクを除外し、従来どおり Excluded として未検証にする | リンク以外 |
| `--links preserve` | リンク先の情報を保管し、通常ファイルの復元後にシンボリックリンクを作る | リンクの有無と正規化した参照先 |
| `--links follow` | リンク先を元のリンク位置に実ファイル・実ディレクトリとして格納する | 展開した内容。YAML は構造、その他は SHA-256 |

```sh
dotnet run -c Release --project checks/ProjectRoundTrip -- run "$project" "$HOME/results-follow" --model \
  --links follow --link-root "$HOME/Unilacrum/packages/io.github.reinas-64892.unilacrum.unity"
dotnet run -c Release --project checks/ProjectRoundTrip -- run "$project" "$HOME/results-preserve" --model \
  --links preserve --link-root "$HOME/Unilacrum/packages/io.github.reinas-64892.unilacrum.unity"
```

- プロジェクト外を指す場合は必要な実ディレクトリを `--link-root DIR` で個別に許可する。複数指定可能。許可範囲外は LinkOutside として未検証にする。実行中にリンクを変更しない。信頼できるプロジェクトとアーカイブで使用する。
- preserve は内部の絶対リンクを復元先に合わせて相対化する。外部リンクは絶対パスにして保持するため、単独の `restore` にも該当する `--link-root` が必要。リンク先そのものは検査せず、切れたリンクや循環も保持できる。復元後に外部リンクを通じて編集すると外部の実体に反映される。OS によってリンクの作成権限が必要になる。
- follow は単独の `restore` 時に元のリンク先を必要としない。同じ実体への別名は別々に格納するため、容量の増加や .meta の GUID 重複に注意する。循環と64段以上の連鎖は LinkCycle、存在しない参照先は LinkMissing として扱う。リンク先の途中にあるリンクも検査する。どちらの方式でも `alias/../file` のように途中の名前の後で親に戻る経路は LinkPath として見送る。先頭の `../` は使える。
- `--scenes --links follow` の追加検査は実体化後の復元先を走査する。preserve の追加検査はリンク先を辿らない。共有レポートの LinkMode は選択した方式、IgnoredLinks・PreservedLinks・FollowedLinks は元側での処理数、VerifiedLinks はリンク先の一致件数。リンク先の実名・パスは共有レポートに含めない。

## 共有するもの

**解析を依頼するときは share/report.json だけでよい。** 読みやすい一覧は share/report.md にも出力する。共有先には件数、工程、ファイル種別、実行内の匿名番号、文書番号、行、構造上の位置、固定の分類と説明だけを記録する。実際のパス、オブジェクト名、独自キー、値、GUID、fileID、ファイルハッシュ、バイナリ、ソース、例外原文、スタックトレース、Unity ログは載せない。件数や位置などのメタデータは残る。

**private/ は暗号化されていない。元のプロジェクトと同等に扱い、共有・コミットしない。** コンソールログや従来の check-project.sh の出力も共有対象外。

| 出力 | 用途 |
| --- | --- |
| private/project.ulac | 復元に使ったプロジェクト用アーカイブ。スクリプト、バイナリ、設定などを含む |
| private/Restored/ | アーカイブだけから作成した Unity プロジェクト |
| private/files.json | 匿名番号と実際の相対パスの対応表 |
| private/scripts.json | --scenes 指定時、スクリプトの匿名番号と GUID・fileID・解決できたパスの対応表 |
| private/issues.jsonl | 差分・失敗を全件記録。1行1件で files.json の番号に対応 |
| private/issues.json | ローカル調査用の詳細一覧（最大 10,000 件） |
| private/scenes/ | --scenes 指定時、対象ごとの SceneDocument 用 .ulac |

## 仕組みと判定範囲

1. Assets、Packages、ProjectSettings のファイルと空フォルダーを列挙する。Library、Temp、Logs、ユーザー設定、ルート直下の独自ファイル、プロジェクト外の依存パッケージは既定では収録しない。リンクは上記の指定に従う。UnityEngine/UnityEditor で始まる DLL、.assetbundle、.bundle、.unity3d は除外して未検証扱いにする。
2. [project.proto](../../schemas/project.proto) の目録と各ペイロードを ZIP に格納する。Unity YAML と .meta は原文なしの [yaml.proto](../../schemas/yaml.proto) から再生成する。FBX、画像、C#、JSON などはストリームで保管し、復元後に SHA-256 でバイト比較する。通常モードと --scenes では YAML の解析・再生成に失敗した場合、バイナリ版 .asset、128 MiB 超の YAML は原本を保管し、構造は未検証とする。プロジェクト用 .ulac は ScenePackage.Read の入力には使えない。
3. アーカイブを閉じて開き直し、サイズとハッシュを確認しながら別のディレクトリに展開する。原本と再生成物のファイル構成、文書クラス、stripped、マッピングのキー・値・順序、配列順、タグ、スカラー値を比較する。コメント、引用形式、空白、改行などの表記差は比較しない。浮動小数点などの文字列表記の違いは検出する。
4. GUID は .meta の対応パス、fileID は該当ファイルの文書位置に置き換えて参照先を比較する。ID だけの一貫した再採番は許容し、別の対象への付け替えは検出する。重複 GUID は未検証扱い。組み込み・外部パッケージ・FBX 内のサブアセットなど、対応先を証明できない ID は元の値で比較する。独自の ID 文字列や YAML 以外に埋め込まれた ID の置換には対応しない。文書順の変更は差分になり得る。元からある参照切れの修復は行わない。
5. 任意の --scenes は追加のモデル検査。Assets 内の .unity と .prefab について、SceneDocument → .ulac → Unity YAML → SceneDocument を検査する。階層、兄弟順、Active・Tag・Layer・StaticFlags、ローカル変換、頂点、三角形、単色マテリアル、共有関係を比較する。汎用コンポーネントは元の YAML 文書から再取込後までフィールドと参照を比較する。シーン設定4種は元文書と再取込後の順序・識別子・全フィールドを照合する。プロジェクト復元には全フィールドを保持する YAML の構文木を使う。追加検査は Assets の解析結果をメモリに保持するため、大規模プロジェクトではまず --scenes を省いた実行も可能。

判定はソース構造の維持を対象とする。Unity でのコンパイル、見た目、実行時の完全な一致は保証しない。復元先で Unity を開く場合、信頼できるプロジェクトだけを使用する。

## 調査方法

- 終了コード 0 は matched、1 は差分あり、2 は未検証・失敗あり。差分と未検証が同時にある場合は終了コード 2 で、Status は different。ProjectChanges と ProjectIncomplete がプロジェクト全体の結果。SceneChanges と SceneIncomplete は追加検査の結果。
- Counts は全件の分類別集計。Examples は Breakdown の分類ごとに順に選んだ合計最大 500 件。1 ファイルに複数の問題があれば工程ごとに記録する。File は private/files.json の番号。Document と LineBefore / LineAfter は 1 始まり、0 は該当なし。Position の .kN は N 番目のキー、.vN は値、[N] は配列要素（すべて 0 始まり）。一部の標準 Unity フィールドだけ固定名を表示する。
- DocumentMissing / DocumentAdded は文書、FieldMissing / FieldAdded はキー、ItemMissing / ItemAdded は配列要素の欠落・追加。キーの変更は旧キーの欠落と新キーの追加になる。配列の増減位置は一致する先頭部分から推定するため、複数箇所を同時に編集した場合は後続の値差分も出ることがある。ComponentOrder と HierarchyOrder は同じローカル参照集合の順序変更。件数差や位置別の参照変更も別途数える。
- ReferenceTarget は参照先不一致、Value はスカラー差分、Content は同じ長さでのバイト差分、Length は長さの違い。parse、render、restore などの工程がある場合は最初にその失敗を確認する。構文の検証失敗と復元失敗は区別する。
- FormatVersion 2 の Breakdown は工程・分類・ファイル種別・ClassID・エラー番号（.NET の HResult）別の全件集計。DirectoryHotspots は親ディレクトリ番号と分類別の上位 100 組。SuppressedDuplicates は同じ対象の除外や解析失敗を重複計上せずに済んだ件数。
- run では格納時の目録と比較し、元側の追加・消失は SourceAdded・SourceRemoved として再検査対象にする。バイト比較で復元側だけが格納時のハッシュと一致すれば SourceChanged。YAML 構文木の比較では元側の変更を特定できない。
- --scenes の ImportOutcomes はファイル単位の取込結果。Classes は ClassID ごとの文書数（Seen）、該当ファイル数（Files）、文書単位の省略数（Omitted）、取込失敗ファイルに含まれる文書数（ImportFailed）。属性の差分は Counts に記録する。省略ゼロでも全フィールドの対応を保証しない。
- VerifiedSettings はシーン設定の種類ごとの往復一致数。SettingCount と SettingData は件数や文書内容の差分。VerifiedLinkedRenderers は参照形式で保持した MeshFilter・MeshRenderer の文書と接続順が一致したノード数。単独のコンポーネントも含む。VerifiedGeneric と重複するため合算しない。
- RenderingLinkReasons は参照形式を使用した理由。RenderingReferenceStatus は一致したノードのメッシュと各マテリアルの参照先を元プロジェクトの Assets 内で調べた結果。Null は空、BuiltIn は組み込み、Resolved は文書まで特定、AssetOnly はアセットまで特定、MissingGuid・AmbiguousGuid・MissingFileId は特定できない参照を示す。Packages のみにある参照は MissingGuid になり得る。元からの参照切れもそのまま保持した場合は構造比較で一致するため、参照先の有無はこの集計で別に確認する。
- VerifiedNonDefaultAttributes は --scenes で取込後と再出力・再取込後のノード ID と属性値が一致した件数。既定値以外（無効、Untagged 以外、レイヤー 0 以外、静的フラグ非ゼロ）を属性別に数える。値自体は出力しない。取込が中断したファイルは含めない。
- Classes と Scripts の VerifiedGeneric は、汎用コンポーネントの往復一致を確認した文書数。所有ノードとコンポーネント順、ClassID、fileID、タグ、キーと値、配列順、参照を照合する。表記や空白は比較しない。ComponentOrder は所有者・個数・順序の差分、ComponentData は文書内容の差分。型付きの Transform や、取込が中断したファイルの文書は VerifiedGeneric に含めない。
- VerifiedPrefabInstances は参照・変更・追加コンポーネント・stripped 文書と兄弟位置が往復一致したインスタンス数。VerifiedOverrides はその中の m_Modifications 要素数、VerifiedStripped は一致した stripped 文書数。追加ノードの親は PrefabParentFileId を別途照合する。外部アセットの中身や実行時の反映結果までは検証しない。InvalidWithPrefab はインスタンスを含むファイルの構造検査失敗、PrefabLink・PrefabData・PrefabCount は復元後のリンク・文書・個数の差分を示す。
- Scripts は ClassID 114 の m_Script を GUID と fileID の組でまとめる。番号は実行ごとに割り当て、参照情報の欠落・形式不正は Unknown に合算する。Kind は .meta の場所と対応する拡張子から推定する。PackageSource は Packages 以下の .cs に対応するメタ情報を示す。ソースや IL の解析、ライセンス判定は行わない。
- 復元先を変更した後などは、出力先を変えて次のコマンドで再比較できる。

```sh
dotnet run -c Release --project checks/ProjectRoundTrip -- compare "/path/to/MyGame" "/path/to/new-results/private/Restored" "/path/to/another-result"
```

合成データでの回帰テストは `python3 checks/test-project-roundtrip.py`。実際の Unity での復元確認は `bash checks/test-yaml.sh`。いずれもテスト専用データを使用する。
