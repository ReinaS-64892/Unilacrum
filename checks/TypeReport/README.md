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

## 外部プラグインの指定と照合

`private/matches.json` の `PluginNotSelected` を確認し、解析権限がある外部のマネージド DLL だけをプロジェクト相対パスで指定する。依存先も必要なら `--dll` を繰り返す。Unity 本体や付属ライブラリは指定しない。DLL の自動探索による読み込み、IL 解析、対象コードの実行は行わない。

```sh
dotnet run -c Release --project checks/TypeReport -- \
  "/path/to/MyGame" "/path/to/type-results-with-plugins" \
  --scripts "/path/to/new-results/private/scripts.json" \
  --dll "Assets/Plugins/DemoPlugin.dll" \
  --bindings "/path/to/bindings.json" \
  --platform Editor --editor-target Android
```

`--bindings` は任意。同一 DLL に複数のスクリプトがある場合も GUID と fileID の組で識別する。必要なら信頼できるプロジェクトの作業コピーに [ScriptBindings.cs](../TypeFixtures/ScriptBindings.cs) を `Assets/Editor/` 以下に置く。Unity の Project ウィンドウで対象の外部 DLL や C# ファイルを選択し、**Tools → Unilacrum → Export selected script bindings** からプロジェクト外に保存する。この操作では Unity がプロジェクトのコードを実行し得る。生成した JSON は非公開とする。

- `SourceFile` は GUID、fileID 11500000、ファイル名に合う一意のソース型。`Binding` は対応表のアセンブリ名と完全修飾型名も一致したもの。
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

- [Unity のシリアライズ規則](https://docs.unity3d.com/6000.0/Documentation/Manual/script-serialization-rules.html) と [SerializeReference](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SerializeReference.html) を基に、基底型の非公開フィールド、属性、配列、List、Unity オブジェクト参照などを判定する。管理参照は宣言型を記録する。実際の保存値や派生インスタンスの復元、.proto 生成は対象外。
- `Assets` と実体のある `Packages` 配下のソースを対象とし、`Packages/com.unity.*`、リンク、`Library/PackageCache` は除外する。`Unity` または `Microsoft.Unity` で始まるアセンブリも除外する。
- [asmdef](https://docs.unity3d.com/6000.0/Documentation/Manual/assembly-definition-file-format.html) と asmref の名前・GUID 参照、プラットフォーム制約、defineConstraints などを考慮する。Unity の全コンパイル条件の再現には未対応。
- Unity 型の解決には独自に記述した最小限の宣言を使う。未対応の API や依存不足で Roslyn の宣言診断（CS0246 など）が出る場合がある。基底型が不明なクラスは `UnknownBase`、型が不明な保存候補は `UnknownFieldType` として記録する。終了コード 0 はレポート生成成功を示す。結果が部分的な場合もある。

## 検証

`dotnet test Unilacrum.slnx -c Release` で自作ソースとテスト DLL を検証する。Unity 6000.0.67f1 がある Linux 環境では `bash checks/test-types.sh` で一時プロジェクトを作成し、公開 API で取得したフィールド名とスクリプトの識別情報を照合する。必要に応じて `UnityData` に Editor/Data のパスを指定する。
