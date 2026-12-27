<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# MonoBehaviour の型解析

.NET 10 SDK でリポジトリのルートから実行する。出力先にはプロジェクト外の未作成ディレクトリを指定する。

```sh
dotnet run -c Release --project checks/TypeReport -- \
  "/path/to/MyGame" "/path/to/type-results" \
  --scripts "/path/to/new-results/private/scripts.json"
```

`--scripts` は [ProjectRoundTrip](../ProjectRoundTrip/README.md) の `--scenes` で同じプロジェクトから生成したローカル対応表。省略しても型一覧は生成される。プロジェクトのビルドや Unity の起動は行わない。

| 出力 | 内容 |
| --- | --- |
| `share/report.json` | 共有用。型・フィールドの集計、診断コード別の件数、スクリプトの匿名番号と照合結果 |
| `private/schema.json` | ローカル専用。型名、継承関係、保存候補、旧名、列挙値、GUID、パス、診断箇所 |
| `private/matches.json` | ローカル専用。匿名番号ごとのパス、解決できたアセンブリ名と型名 |

**共有するのは `share/report.json` のみ。** コード、バイナリ、GUID、fileID、固有の型名やフィールド名は出力しない。匿名番号は元の往復テストのレポートと突き合わせられる。

## シーンと Prefab の実データを照合する

```sh
dotnet run -c Release --project checks/TypeReport -- \
  "/path/to/MyGame" "/path/to/type-results-scenes" --scenes \
  --scripts "/path/to/new-results/private/scripts.json"
```

`--scenes` を指定すると Assets 以下の .unity と .prefab を対象に、YAML の取り込み、スキーマ結合、ScenePackage の保存と再読込、YAML 再出力を順に行う。元の非 stripped な classID 114 文書と書き出した文書を fileID ごとに比較する。フィールドの値、順序、未知キー、参照も比較対象。シーン全体の構造や再採番の検査には ProjectRoundTrip を使う。

- `private/scenes/F*.ulac` に往復比較できたシーンを保存する。型を解決できないコンポーネントも汎用のまま残る。元の .meta の GUID があれば保持する。同じプロジェクトに別アセットとして戻すときは元の GUID を重複させないこと。
- `private/scene-checks.json` にシーン番号と元パス、失敗工程、フィールドの診断例（最大 1,000 件）を保存する。シーン番号は今回の検査内でのみ有効。**private/ には非公開アセットの内容が含まれる。**
- `private/unknown-fields.json` は UnknownType と UnknownField の全件を、匿名番号・コンポーネント・所有型・保存キー・宣言型・状態・YAML の形状・ネスト有無ごとに集計する。配列の添字は区別しない。値は記録しないが型名と保存キーが含まれるためローカル専用。対応する宣言がなければ Type は null になる。
- `share/report.json` の SceneChecks に件数を保存する。Files と VerifiedFiles は入力数と往復成功数、VerifiedDocuments は比較に成功した文書数。Failures は工程別の失敗数。Totals と ByScript はパッケージ再読込後の実体数と照合結果で、以降の工程で失敗したものも含む。`--scripts` の匿名 ID に結び付かない実体は Unmapped にまとめる。
- Instances は実体数、Resolved はスキーマが結び付いた実体数。Fields は型解決済みの直下フィールドの延べ数、NestedFields は構造体やクラスの内部フィールドの延べ数。リストの要素も個別に数える。フィールドの一致率と YAML の往復成功率は独立している。

| 判定 | 意味 |
| --- | --- |
| Matched / FormerName | 現名または旧名で一致し、値の表現が宣言に対応する |
| Missing / UnknownField | 宣言に対応する保存キーがない、または保存キーに対応する宣言がない |
| Ambiguous | 同名の重複、旧名の競合などで一意に対応付けられない |
| UnknownType / TypeMismatch | 型が不明、または値の形状やスカラーの変換が宣言と合わない |
| Packed | int と byte 以外の数値配列などの一括表記候補。スカラーをそのまま保持し、個別の値は未検証 |

### 共通ライブラリでの利用

`new ScriptIndex(analysis, bindings).Bind(scene)` で使用中のスクリプトだけに型定義を付ける。対応は GUID と fileID の組で行い、追加済みの定義は維持する。外部からは `RegisterBehaviourSchema` で独自定義も登録できる。型定義を含む [scene.proto](../../schemas/scene.proto) 1.6 では、各インスタンスの値を従来のコンポーネント文書に一度だけ保持する。PrefabInstance に追加したコンポーネントも対象。元の Prefab を展開したり、オーバーライドを適用したりはしない。

`SceneDocument.MonoBehaviours` の要素は Component、Script、Assembly、TypeName、Fields を公開する。旧名で保存された値は現在の名前で検索でき、編集後も保存キーを維持する。`Value.Scalar` は宣言と同じ CLR 型で読み書きし、列挙値は long と EnumName で扱う。`NumericValue` は System.Numerics の Vector2/3/4、Quaternion、RGBA 順の Vector4 に対応。ほかの Unity 固有型は主にマッピング形状を検査する。シーケンス表記の配列とリストは Items から辿る。YAML の 16 進スカラー表記の int と byte のコレクションは PackedValues で配列のコピーを取得し、変更した配列を再代入して保存する。インラインの構造は Fields、参照は ObjectReference から辿れる。SerializeReference は ManagedReferenceId と RefIds の ManagedEntry から参照し、循環する値を再帰展開しない。未知の値には Raw でアクセスできる。

```sh
dotnet run -c Release --project src/Unilacrum.Cli -- \
  scene-to-yaml "/path/to/edited.ulac" "/path/to/export/Edited.prefab"
```

## VRChat SDK の型情報を使う

SDK の解析権限があるプロジェクトでは、次のコマンドでローカルの SDK を選択できる。通常の TypeReport は外部 DLL を開かない。

```sh
dotnet run -c Release --project checks/TypeReport -- \
  "/path/to/MyGame" "/path/to/results-sdk" \
  --scenes --vrchat-sdk --scripts "/path/to/new-results/private/scripts.json"
```

`--vrchat-sdk` は Packages 直下の package.json の name が com.vrchat.base、com.vrchat.avatars、com.vrchat.worlds のいずれかであるパッケージを対象にする。物理フォルダ名は任意。Runtime/VRCSDK/Plugins 直下にある [対象 DLL 一覧](../../src/Unilacrum.Analysis/PluginSelection.cs) のメタデータを参照する。VRCCore は Editor とプレイヤーで選択を切り替える。SDK の取得やインストールは行わない。古い配置や一覧にない外部 DLL は `--dll` で個別指定できる。

SDK Base の Collections.Pooled が未解決なら、実際の配置に合わせて `--dll-dir "Packages/com.vrchat.base/Runtime/VRCSDK/Dependencies/Managed"` を追加する。フォルダが存在する場合だけ指定する。UniTask などプロジェクトに asmdef とソースがある依存先も利用できる。[SDK 3.10.6 での検証内容](vpm-study.md#vrchat-sdk-3106-の外部参照) も参照。

型情報には二つの用途がある。

1. MA の MenuItem.Control など、C# から参照する SDK の型を解決する。この用途には対応表は不要。
2. DLL に入っている MonoBehaviour 本体を特定する。同じ DLL の各型は同じ GUID を共有する。`--scenes` では Assets の .unity と .prefab の `m_EditorClassIdentifier` が `Assembly::Namespace.Type` 形式で、GUID、fileID の組に対して一意かつ DLL の型と合う場合に ClassIdentifier として照合する。空欄や矛盾があれば推測しない。

**NeedsBinding が残る場合**は、[Editor パッケージ](#対応表の出力ツールを導入する) を導入し、Unity の **Tools → Unilacrum → Export VRChat SDK bindings** で対応表を一括保存する。選択操作は不要。上のコマンドで新しい出力先を指定し、`--bindings "/path/to/bindings.json"` を加える。[Unity の公開 API](https://docs.unity3d.com/ja/6000.0/ScriptReference/AssetDatabase.TryGetGUIDAndLocalFileIdentifier.html) で得た対応表を優先する。プロジェクトを開くとそのコードが実行され得る。対応表はローカル専用で、SDK やプロジェクトを更新したら作り直す。

ファイル名とクラス名が異なる `.cs` も、fileID が 11500000 でファイル名に一致する候補がない場合は、同じ形式の `m_EditorClassIdentifier` で照合する。識別子が空欄なら下記の単一候補の規則を使う。それでも解決できない場合は Unity で対象の `.cs` を選択し、**Tools → Unilacrum → Export selected script bindings** で別の JSON に保存する。Unity が型を取得できないスクリプトは出力されない。

SDK 用と選択分の対応表は同じコマンドに `--bindings sdk.json --bindings selected.json` と指定できる。同一の対応は一つにまとめ、同じ GUID と fileID に異なる型があれば `Ambiguous` とする。

C# で直接使う場合は `new AnalysisOptions { IncludeVrchatSdk = true }` を AnalyzeProject に渡す。DLL への参照元を含む型定義は `ScriptIndex.Bind` でシーンへ格納できる。共通ライブラリや Unity ラッパーに SDK 依存は追加されない。

### 対応表の出力ツールを導入する

Unity を閉じ、信頼できるプロジェクトの作業コピーに [Unilacrum Unity](../../packages/io.github.reinas-64892.unilacrum.unity) をリンクする。以前コピーした `Assets/Editor/ScriptBindings.cs` があれば、メニューの重複を避けるため先に Unity 上で削除しておく。

```bash
cd ~/Unilacrum
project="/path/to/UnityProject"
pkg=io.github.reinas-64892.unilacrum.unity
ln -s "$PWD/packages/$pkg" "$project/Packages/$pkg"
```

Unity で開き直すと **Tools → Unilacrum** に出力メニューが現れる。`manifest.json` の編集やランタイムの導入は不要。リンク先はそのまま残し、出力した JSON はプロジェクト外に保管する。

ProjectRoundTrip でこのパッケージを含めるには、上記の変数を使って `--links follow --link-root "$PWD/packages/$pkg"` を付ける。リンク自体を復元するなら `follow` を `preserve` に替える。[リンクの扱い](../ProjectRoundTrip/README.md#シンボリックリンクを扱う) を参照。

## 外部プラグインの指定と照合

`private/matches.json` の `PluginNotSelected` を確認し、解析権限がある外部のマネージド DLL だけをプロジェクト相対パスで指定する。依存先も必要なら `--dll` を繰り返す。Unity 本体や付属ライブラリは指定しない。IL 解析、対象コードの実行は行わない。

```sh
dotnet run -c Release --project checks/TypeReport -- \
  "/path/to/MyGame" "/path/to/type-results-with-plugins" \
  --scripts "/path/to/new-results/private/scripts.json" \
  --dll "Assets/Plugins/DemoPlugin.dll" \
  --dll-dir "Assets/Plugins/Dependencies" \
  --bindings "/path/to/bindings.json" \
  --platform Editor --editor-target Android
```

`--dll-dir` は依存 DLL の探索先を追加する。繰り返し指定でき、各フォルダ直下のファイルだけが候補となる。選択済み DLL の参照名から必要な依存先を再帰的に辿り、ファイル名とアセンブリ名を照合する。複数候補は自動選択しない。名前が一致しない配置は `--dll` で明示する。版の互換性の保証や任意のディレクトリへの探索は行わない。asmdef の overrideReferences、precompiledReferences も適用する。

`private/schema.json` の Plugins には実パス（プロジェクト相対）、アセンブリ名、版、選択理由、参照名と未解決名を記録する。共有用には PluginCount、PluginSources と診断件数を追加する。

| 診断 | 意味 |
| --- | --- |
| VrchatSdkNotFound | 対象パッケージ内に対応する DLL がない |
| AmbiguousSdkPlugin / AmbiguousPluginDependency | 同名の候補が複数ある |
| MissingPluginDependency | 選択済みの DLL や有効なソースアセンブリだけでは外部参照を満たせない |
| InvalidPluginMetadata / PluginIdentityMismatch | 自動選択した候補がマネージド DLL として読めない、または参照名と一致しない |

`--bindings` は任意。同一 DLL に複数のスクリプトがある場合も GUID と fileID の組で識別する。[Editor パッケージ](#対応表の出力ツールを導入する) を導入する。Unity の Project ウィンドウで対象の外部 DLL や C# ファイルを選択し、**Tools → Unilacrum → Export selected script bindings** からプロジェクト外に保存する。この操作では Unity がプロジェクトのコードを実行し得る。生成した JSON は非公開とする。

- `SourceFile` は GUID、fileID 11500000、ファイル名に合う一意のソース型。`Binding` は対応表のアセンブリ名と完全修飾型名も一致したもの。
- `UniqueSourceCandidate` は [Unity 6 のファイル名と型の規則](https://docs.unity3d.com/6000.0/Documentation/Manual/naming-scripts.html) に基づく静的判定。GUID と fileID 11500000 に合うソースで、ファイル名が異なり、対応表や識別子がなく、有効なトップレベルの型宣言が具象・非ジェネリックの MonoBehaviour 一つなら採用する。間接継承も含む。入れ子の enum などは数えない。通常クラスの併存、partial、ファイルローカル型、複数の名前空間宣言、無効な分岐内の名前空間宣言、構文診断がある場合はこの判定を控える。DLL には適用しない。
- `NeedsBinding` は対応表が必要。`Ambiguous` は候補が複数。`MissingBindingTarget` は対応表の型を検出できなかったもの。`NoType` は GUID に合う型がないもの。

## パッケージと条件コンパイル

解析時にローカルのプロジェクト設定を自動で読み取る。VPM リポジトリへの問い合わせ、パッケージのインストール、外部パスの参照、プロジェクトの変更は行わない。

- 版の優先順位は `Packages/*/package.json`、`Packages/vpm-manifest.json` の locked、`Packages/packages-lock.json` の dependencies、VPM・UPM マニフェストの直接指定の固定版。固定版だけから推定したものは `Manifest` として識別する。ロックや配置済みの版と相違がある場合は診断を確認する。
- パッケージの dependencies と vpmDependencies、ロックされた間接依存も照合する。要求範囲だけでは導入済みとみなさない。ロックに Git URL や file 指定しかない場合は存在のみを認識する。未導入のオプションパッケージへの条件は無効になる。
- asmdef の [versionDefines の式](https://docs.unity3d.com/2021.1/Documentation/Manual/ScriptCompilationAssemblyDefinitionFiles.html) をアセンブリごとに評価してから、defineConstraints と C# の #if に適用する。asmref も参照先の条件を使う。空文字は存在、`1.2.0` は下限を含む最小版、`[1.2.0]` は一致、`[1.2.0,2.0.0)` は上限を含まない範囲。プレリリースと片側だけの範囲にも対応する。
- `ProjectSettings/ProjectVersion.txt` から Unity の版と主要な UNITY_*_OR_NEWER を取得する。`ProjectSettings/ProjectSettings.asset` から対象の scriptingDefineSymbols を読み込む。既定は Editor でビルド対象グループを Standalone と仮定する。`--editor-target Android` は Editor 内の Android 向け、`--platform Android` はプレイヤー向けの解析に使う。ホスト OS やスクリプティングバックエンド固有の条件など、プロジェクトだけでは確定できないシンボルは `--define` で全アセンブリに追加できる。
- `private/schema.json` の Environment に解決した版と出典、依存関係、共通シンボル、各アセンブリの有効状態と追加シンボルを保存する。共有用には件数だけを追加する。VersionDefineCount は無効なアセンブリも含めて成立したシンボルをアセンブリごとに数える。

| 診断 | 確認箇所 |
| --- | --- |
| UnresolvedPackage | 依存先の版を裏付ける配置済みパッケージやロックがあるか |
| PackageRequirementMismatch / PackageLockMismatch | 要求範囲と解決版、またはロックと配置済みの版が一致するか |
| UnknownPackageVersion / AmbiguousPackageVersion | 版が取得できるか、同名パッケージの版が競合していないか |
| InvalidVersionExpression | asmdef の式が範囲記法に従っているか。ワイルドカードは評価しない |

[公開 VPM パッケージを使った比較結果](vpm-study.md)

## 解析範囲

`Unilacrum.Analysis.MonoBehaviourAnalyzer.AnalyzeProject` が `Components`、参照された `DataTypes`、`Issues` を返す。`ScriptIndex.Resolve` でスクリプト参照を照合できる。

- [Unity のシリアライズ規則](https://docs.unity3d.com/6000.0/Documentation/Manual/script-serialization-rules.html) と [SerializeReference](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SerializeReference.html) を基に、基底型の非公開フィールド、属性、配列、List、Unity オブジェクト参照などを判定する。管理参照は宣言型を記録する。ユーザーのクラスのインスタンス化や型ごとの .proto 生成は行わない。
- `Assets` と実体のある `Packages` 配下のソースを対象とし、`Packages/com.unity.*`、リンク、`Library/PackageCache` は除外する。`Unity` または `Microsoft.Unity` で始まるアセンブリも除外する。
- [asmdef](https://docs.unity3d.com/6000.0/Documentation/Manual/assembly-definition-file-format.html) と asmref の名前・GUID 参照、プラットフォーム制約、defineConstraints などを考慮する。Unity の全コンパイル条件の再現には未対応。
- Unity 型の解決には独自に記述した最小限の宣言を使う。未対応の API や依存不足で Roslyn の宣言診断（CS0246 など）が出る場合がある。基底型が不明なクラスは `UnknownBase`、型が不明な保存候補は `UnknownFieldType` として記録する。終了コード 0 はレポート生成成功を示す。結果が部分的な場合もある。

## 検証

`dotnet test Unilacrum.slnx -c Release` で自作ソースとテスト DLL を検証する。Unity 6000.0.67f1 がある Linux 環境では `bash checks/test-types.sh` で一時プロジェクトを作成し、公開 API で取得したフィールド名とスクリプトの識別情報を照合する。さらに外部 C# から編集した値と参照先を Unity で再確認する。必要に応じて `UnityData` に Editor/Data のパスを指定する。

`bash checks/test-script-names.sh` は自作の .cs ファイルを一時プロジェクトに配置し、公開 API の MonoScript.GetClass() の結果を observed.tsv に記録する。TypeReport には GUID、fileID、パスのみを渡し、解決したアセンブリと完全修飾型名を照合する。`UnityVersion` で別のインストール済みバージョンを指定できる。6000.0.67f1 での観測を基準とし、複数クラスで名前一致がない場合や単独の partial などでは Unity が型を返しても静的判定を保留する。アタッチ可否は検証対象に含めない。
