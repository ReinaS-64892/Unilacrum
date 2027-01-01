<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# Unilacrum

外部の C# アプリと Unity の間でシーンやアセットを交換し、必要に応じて 利用者のアセット原本も原形のまま保管できるライブラリ。

## GitHub Actions の配布物

[CI](.github/workflows/ci.yml) は main への push、プルリクエスト、手動実行で動きます。実行結果の Artifacts から環境に合う `Unilacrum-CLI` を選び、ZIP 内の `.tar.gz` を展開してください。対象は Linux-x86_64、Linux-Arm64、Win-x86_64、Win-Arm64、Mac-x86_64、Mac-Arm64 です。Release 構成で ReadyToRun と Server GC を有効にし、.NET ランタイムを同梱しています。

展開した `cli/unilacrum-cli`（Windows では `cli/unilacrum-cli.exe`）を使います。サブモジュールからビルドした Assimp と ufbx も同梱しています。[CI のキャッシュ](.github/actions/importers/action.yml) は対象環境とライブラリごとに分け、固定したソースやビルドスクリプトが変わったときに更新します。

macOS 版はどちらも Apple Silicon ランナーでビルドします。Intel 版は CLI、Assimp、ufbx を x86_64 向けにクロスコンパイルし、Rosetta で YAML の往復変換と OBJ の読み込みをテストします。

## ライセンス

Unilacrum 自体のコード、ドキュメント、設定ファイル、サンプルは [AGPL-3.0-or-later](LICENSE) です。この指定は SPDX コメントを持たないファイルにも適用します。
Unity Editor や VRChat SDK と直接連携するソース、および Editor 側のアセンブリに直接組み込まれるソースのうち、`AGPL-3.0-or-later WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception` と明記されたファイルには、[リンク例外](AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt)が適用されます。

Unity Editor 側の依存関係は `Unilacrum.AvatarCapture → Unilacrum.Unity.Runtime → Unilacrum.Exchange` です。
[Exchange のプロジェクト](src/Unilacrum.Exchange/Unilacrum.Exchange.csproj)に列挙したシーンモデル、検証、パッケージ入出力と、3 つの protobuf スキーマから生成するコードを共有します。
外部ツール用の `Unilacrum.dll` は同じ型名を持つため、Unity プロジェクトには配置しないでください。旧版から手動で更新する場合は旧 DLL を取り除いてください。
シーン編集、スクリプトの型解決、YAML 変換、AssetBundle 出力は外部ツール側で行います。リンク例外はこれらのアセンブリ全体や Unity Player には及びません。

第三者のコンポーネントにはそれぞれのライセンスが適用されます。パッケージに同梱する依存ライブラリについては [Third Party Notices](packaging/ThirdPartyNotices.md) を参照してください。

## 外部 C# から Prefab を作る

`Unilacrum.Yaml` を参照し、Unity プロジェクトのルートを作業ディレクトリにする。次の例では既存の `Assets/Follow.cs` に `public Transform target` と `public BoxCollider hit` があり、隣に .meta があるものとする。

```csharp
using System.Numerics;
using Unilacrum;
using Unilacrum.Yaml;
var scene = new SceneDocument();
var rig = scene.CreateGameObject("Rig");
var tip = rig.CreateChild("Arm").CreateChild("Tip");
tip.LocalPosition = Vector3.UnitY;
var box = tip.AddBoxCollider(Vector3.One, isTrigger: true);
rig.AddScript("Assets/Follow.cs", ("target", tip.TransformReference), ("hit", box.Reference));
scene.SavePrefab("Assets/Rig.prefab");
```

`SceneNode` で GameObject と Transform をまとめて扱う。`rig.Find("Arm/Tip")` で子をたどり、`SetParent` でローカル座標を維持して親を変更できる。`GetComponent("BoxCollider")` は最初に一致する汎用コンポーネントを返す。これらは `SceneYaml.Import(file).Document` の通常ノードにも使える。未展開の PrefabInstance は検索対象外。

`CreateGameObject` と `CreateChild` は文書内で自動採番する。参照には `GameObjectReference`、`TransformReference`、コンポーネントの `Reference` を渡す。従来の `AddNode` に任意の文字列 ID を指定したノードでは GameObject と Transform の参照は作れない。`AddScript` は .meta の GUID を使い、フィールド名や型の実在は検証しない。

`SavePrefab` は新規の単一ファイルを作る。Unity がインポート時に .meta を生成する。メッシュやマテリアルの別ファイルも生成する場合や .unity の出力には `SceneYaml.Export` を使う。

## 開発方針

標準 I/O と公開仕様・公開 API の範囲で独自に実装する。Unity のソースコードやバイナリの複製・転用、Unity バイナリの直接的なリバースエンジニアリングは禁止する。詳細は [開発ルール](AGENTS.md) を参照。

## 非公開プロジェクトの往復テスト

```sh
dotnet run -c Release --project checks/ProjectRoundTrip -- run "/path/to/MyGame" "/path/to/new-results" --model
```

`--model` は SceneDocument と汎用 YAML 文書モデルを使い、原文なしで全 YAML 文書を往復検査する。型解析用の scripts.json が必要な場合は従来の `--scenes` を使う。[プロジェクト往復テストの手順と判定範囲](checks/ProjectRoundTrip/README.md) に従い、共通形式から新しいプロジェクトを生成し、ID の再採番を考慮して構造と参照先を比較する。解析用に共有するファイルは **share/report.json**。private/ には非公開アセット本体が含まれるため共有しない。

[シンボリックリンクの扱い](checks/ProjectRoundTrip/README.md#シンボリックリンクを扱う) は `--links ignore`（既定）、`--links preserve`（リンクを再作成）、`--links follow`（実体を収録）から選べる。プロジェクト外の参照先には `--link-root DIR` を指定する。

## MonoBehaviour の型解析

### アセンブリ別にコンポーネント型を生成する

.NET 10 の生成ツールから `Unilacrum.Analysis` を参照する。次の例はローカルの Modular Avatar を解析し、解決できたスクリプトごとにScriptComponent 派生型を作る。出力先には空のディレクトリを指定する。

```csharp
using Unilacrum.Analysis;

var analysis = MonoBehaviourAnalyzer.AnalyzeProject(projectPath);
var index = new ScriptIndex(analysis);
var files = index.GenerateAssemblyExtensions("nadena.dev.modular-avatar.core");
Directory.CreateDirectory(outputDir);
foreach (var (name, generated) in files)
{
    File.WriteAllText(Path.Combine(outputDir, name + ".g.cs"), generated.Source);
    foreach (var field in generated.UnsupportedFields)
        Console.Error.WriteLine($"{name}.{field}");
}
```

生成した .g.cs は `Unilacrum` を参照する別のクラスライブラリに入れられる。利用側では `using Unilacrum.Generated;` を指定し、例えば `root.AddComponent<ModularAvatarBoneProxy>()` で追加する。対象バージョンに合わせて再生成する。生成物にはスクリプトの GUID、型名やフィールド名が含まれるため公開範囲に注意する。

例えば自作スクリプト Lamp に int count と Transform target がある場合は次のように操作する。

```csharp
var lamp = root.AddComponent<Lamp>();
lamp.count = 3;
lamp.target = root.CreateChild("Target");
var first = root.GetComponent<Lamp>();
```

`GetComponent<T>()` は GUID と fileID が一致する最初のコンポーネントを返す。該当しなければ null。各取得結果は同じ保存データを読み書きする。未設定のプロパティは null で、スカラーに null を代入するとフィールドを削除する。オブジェクト参照に null を代入すると明示的な空参照になる。外部アセット参照の取得には `lamp.Component.Properties` を使う。

AAO や TTT も `analysis.Components` の Assembly で選択する。VRCSDK は `new AnalysisOptions { IncludeVrchatSdk = true }` を解析の第2引数に渡し、`new ScriptIndex(analysis, bindings)` に公開 API で取得した `ScriptBinding` の列を指定する。DLL 内の型は GUID と fileID の対応が必要。未解決の型は生成されない。短い型名が重複する場合は `index.GenerateExtension(guid, fileId, alias)` で別名を指定する。

対応するプロパティは bool、整数、浮動小数、文字列、列挙型、Transform と GameObject への SceneNode 参照。未設定のフィールドは出力しない。配列、List、独自の入れ子型、SerializeReference などは UnsupportedFields に残る。スクリプトの初期化処理は実行しない。

[TypeReport の使い方](checks/TypeReport/README.md) に従い、Roslyn で C# と指定した外部 DLL のメタデータから継承関係や保存対象フィールドを抽出する。往復テストと同じ匿名番号でスクリプト参照を照合できる。解析ライブラリは .NET 10 専用で、Unity 向けパッケージの依存には含めない。

VRChat SDK を導入済みの場合、[TypeReport の --vrchat-sdk](checks/TypeReport/README.md#vrchat-sdk-の型情報を使う) で SDK の型情報を参照できる。対応表の出力には [Editor 専用パッケージを Packages にリンク](checks/TypeReport/README.md#対応表の出力ツールを導入する) できる。一般の外部 DLL は `--dll` と依存先の `--dll-dir` で選択する。

### 型付き MonoBehaviour の取り込み

`TypeReport` に `--scenes` を付けると、Assets の .unity と .prefab を検査し、照合に成功したファイルを `private/scenes/` に出力する。[型定義](schemas/behaviour.proto) を含む .ulac は、Unity や Roslyn がない環境でも共通ライブラリだけで編集できる。

```csharp
using Unilacrum;
using Unilacrum.Analysis;
using Unilacrum.Yaml;

var index = new ScriptIndex(MonoBehaviourAnalyzer.AnalyzeProject(projectPath));
using var input = File.OpenRead(prefabPath);
var scene = SceneYaml.Import(UnityYamlFile.Read(input)).Document;
index.Bind(scene); // 同じプロジェクト内の各シーンに再利用できる
using var output = File.Open(packagePath, FileMode.CreateNew);
ScenePackage.Write(output, scene);
```

読み込み側では型とフィールドを指定して値を変更できる。次の例は Example.Lamp に float 型の power がある場合。

```csharp
using var input = File.OpenRead(packagePath);
var scene = ScenePackage.Read(input);
foreach (var lamp in scene.MonoBehaviours.Where(b => b.TypeName == "Example.Lamp"))
{
    var field = lamp["power"];
    if (field.Value?.Scalar is float power)
        field.Value.Scalar = power * 2f;
}
using var edited = File.Open(editedPath, FileMode.CreateNew);
ScenePackage.Write(edited, scene);
```

[外部 C# からの編集例](checks/BehaviourEdit/Program.cs) と [フィールド照合レポート](checks/TypeReport/README.md) も参照。

## 既存 Unity プロジェクトの互換性テスト

[実行手順と判定基準](checks/README.md) に従い、信頼できるプロジェクトの一時コピーを Unity で開いて階層の往復を比較する。結果は [Markdown](checks/example-report.md) と JSON で出力する。

## Unity YAML ⇄ SceneDocument

テキスト形式の .prefab と .unity を、共通シーンモデルの .ulac と相互変換する。変換には .NET 10 SDK を使う。Unity Editor の起動や Unity 側へのパッケージ導入は不要。

```sh
# 外部 C# サンプルから四面体を含む Prefab を生成
dotnet run --project samples -- room.ulac
dotnet run --project src/Unilacrum.Cli -- scene-to-yaml room.ulac Room.prefab

# Prefab を取り込み、別のシーンとして出力
dotnet run --project src/Unilacrum.Cli -- yaml-to-scene Room.prefab copy.ulac
dotnet run --project src/Unilacrum.Cli -- scene-to-yaml copy.ulac Room.unity
```

出力先には既存のディレクトリにある新規ファイル名を指定する。主ファイル、共有メッシュの .asset、マテリアルの .mat、各 .meta を同じディレクトリに作成する。Unity プロジェクトへ移すときは一式をまとめて Assets 以下に置く。Prefab のルートは 1 つに限定される。Unity は Prefab のルート名にファイル名を使うため、ルート名と同名のファイルを推奨する。

### C# API

```csharp
using Unilacrum;
using Unilacrum.Yaml;

var scene = new SceneDocument();
scene.AddNode("root", "Room");
scene.AddNode("lamp", "Lamp", "root");

var files = SceneYaml.Export(scene, "Room.prefab");
var syntax = files[0].Content!;
var imported = SceneYaml.Import(syntax, new ReferenceIndex(files));
SceneDocument restored = imported.Document;
```

- Export は先頭に主ファイル、以降にリソースを持つ UnityAsset 一覧を返す。Content と Metadata が各ファイルの構文モデル。既存プロジェクトを読む場合は UnityProject.Scan の結果を Import に渡せる。CLI では MeshFilter があれば Assets 以下を検索し、プロジェクト外では入力と同じディレクトリだけを検索する。
- 名前、親子関係、兄弟順、ローカル位置・回転・スケールを変換する。SceneRoots がない旧形式は m_RootOrder と文書順を使う。親子リンクの矛盾や循環は拒否する。ノード ID は `unity:<GameObject fileID>:<Transform fileID>` とし、再出力時に可能な限り両 ID を再利用する。任意の外部 ID は再採番する。
- リソースは GUID と fileID の組で識別する。圧縮なしの三角形サブメッシュ（位置・任意の法線・接線・頂点色・UV0〜7 を単一ストリームに隙間なく並べた float32、16/32 ビットのインデックス）と Built-in の Unlit/Color（不透明 RGB）を対象とする。出力では新しい GUID を割り当て、同じリソースを参照するノード間の共有を維持する。外部から元アセットへの参照は書き換えない。
- 未接続文書などの省略を許す場合は CLI の `--allow-loss` または Import の `allowLoss: true` を指定し、標準エラーまたは Diagnostics を確認する。

### 描画リソースの参照とシーン設定

`SceneYaml.Import` は単純なメッシュと単色マテリアルを変換できる場合、従来どおり頂点と色を収録する。この変換では個別のレンダラー設定は対象外。外部モデル、未解決の参照、サブメッシュ数と異なるマテリアル数、無効な MeshRenderer、単独の MeshFilter などは参照形式で扱い、元のコンポーネント文書と全フィールドを保存する。どちらの形式でも `--allow-loss` は不要。

- `SceneNode.LinkedRendering` は参照形式の描画情報を返す。Mesh と Materials から GUID・fileID・type を読み取れる。空きスロットは IsNull で判定し、重複と順序を維持する。Filter と Renderer の Properties で個別の値を編集できる。`SceneImport.LinkedRenderers` はノード ID 別の採用理由を返す。
- `ReferenceIndex.Resolve(asset, reference)` で参照先と解決状況を確認できる。参照形式の .ulac に外部メッシュやマテリアルの実体は含まれない。移行先には元の参照と対応するアセットと .meta が必要。FBX 内のサブアセットやシェーダーの実行結果は YAML だけでは確認できない。
- `SceneDocument.Settings` は OcclusionCullingSettings、RenderSettings、LightmapSettings、NavMeshSettings を元の fileID と文書順で保持する。型固有のフィールド、外部アセット参照、シーン内の太陽光参照などを構造化して保存する。ベイク済みデータそのものの再生成は行わない。

```csharp
using System.Linq;
using Unilacrum;
using Unilacrum.Yaml;

var imported = SceneYaml.Import(syntax, index);
var scene = imported.Document;
var settings = scene.Settings.Single(s => s.Kind == SceneSettingKind.RenderSettings);
settings.Properties["m_FogDensity"].Scalar = "0.03";
var output = SceneYaml.Export(scene, "Room.unity");
```

Prefab にシーン全体の設定は格納できない。設定付きのシーンから階層だけを出力するときは明示的に `SceneYaml.Export(scene, "Root.prefab", omitSettings: true)` または次のコマンドを使う。元の .ulac は変更されない。

```sh
dotnet run --project src/Unilacrum.Cli -- scene-to-yaml room.ulac Root.prefab --omit-settings
```

Unity Runtime の直接配置では `UnityScene.Export(scene, parent, shader, writeStaticFlags, resolve)` の最後に `Func<ResourceReference, UnityEngine.Object>` を渡すと、参照形式の MeshFilter と MeshRenderer に既存リソースを割り当てられる。共有メッシュ、マテリアルの各スロット、有効状態を反映する。返されたリソースは呼び出し側が管理する。解決失敗時は生成したオブジェクトを破棄する。その他のレンダラー設定やシーン全体の設定の適用には .unity を経由する。直接配置でシーン全体の設定を受け取った場合は生成前に拒否する。

### PrefabInstance・Nested Prefab・Variant

`SceneYaml.Import` は接続先のアセットをロードせずに参照と差分を `SceneDocument.PrefabInstances` に保持する。元 Prefab の内容は出力先の Unity が解決する。Variant は元 Prefab を指すインスタンスがルートになるため、`Nodes` が空でも有効な場合がある。

| API | 内容 |
| --- | --- |
| FileId / SourceGuid / Source | インスタンス ID と参照先の GUID・fileID・type |
| ParentFileId / HierarchyLink / SiblingIndex | 親 Transform、階層の参照 ID、明示された兄弟位置（0 始まり） |
| Overrides | target、propertyPath、value、objectReference を含む変更の列。配列要素のパスも保持 |
| AddedComponents / RemovedComponents | 追加位置と参照、削除対象 |
| AddedGameObjects / RemovedGameObjects | 子の追加位置と参照、削除対象 |
| ComponentDocuments / Stripped | 追加されたコンポーネントと、元オブジェクトを参照する stripped 文書のコピー |

通常のローカル GameObject は `Nodes` に残る。元 Prefab 内の親に追加したノードでは、`ParentId` は空で `PrefabParentFileId` が親の stripped Transform を指す。通常のノードとインスタンスの間でローカル ID の衝突、親の欠落、循環を検査する。外部 GUID の実在やプロパティパスの適用可否は Unity で確認する。

```csharp
using Unilacrum;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;

// 例の GUID、元の GameObject と Transform の fileID は参照先に合わせる。
var scene = new SceneDocument();
var guid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
var rename = Mapping(("target", Reference(20, guid)), ("propertyPath", Text("m_Name")),
    ("value", Text("Lamp")), ("objectReference", Reference(0)));
var instance = scene.AddPrefabInstance(100, guid, rename);
instance.Overrides.First()["value"].Scalar = "Lamp 2";
var files = SceneYaml.Export(scene, "Room.unity");

var container = new SceneDocument();
container.AddNode("unity:1:2", "Container");
container.AddNestedPrefab(100, guid, sourceRootTransform: 21,
    localRootTransform: 101, parentTransform: 2, siblingIndex: 0);
var nested = SceneYaml.Export(container, "Container.prefab");
```

参照元と参照先を別プロジェクトへ一緒に移す場合は各ファイルの取込時に `--preserve-guid` を付ける。隣の .meta の GUID を `SceneDocument.AssetGuid` に収録し、出力する .meta に再利用する。既定では新しい GUID を発行する。同一プロジェクト内で同じ GUID のコピーを併存させない。元のインポーター設定や依存するスクリプトはこのオプションの対象外。

```sh
dotnet run --project src/Unilacrum.Cli -- yaml-to-scene Assets/Lamp.prefab lamp.ulac --preserve-guid
dotnet run --project src/Unilacrum.Cli -- scene-to-yaml lamp.ulac OtherProject/Assets/Lamp.prefab
```

`bash checks/test-prefab.sh` は Unity で作った元 Prefab、Variant、入れ子の Prefab、Scene を別プロジェクトへ往復し、接続先、子とコンポーネントの追加・削除、兄弟順、値とオブジェクト参照を確認する。Unity で完全に展開した後の参照も検査する。対応範囲を限定した階層の展開には次の `PrefabResolver` を使う。`UnityScene.Export` はインスタンスを黙って省略しないよう生成前に拒否するため、Prefab の接続維持には `SceneYaml.Export` を使う。

### モデルの取り込み先とバックエンドを選ぶ

`Unilacrum.Prefabs.ModelImporter` は入力形式に対応する最初のバックエンドを使う。
明示指定した場合はそのバックエンドだけを使い、失敗しても別の実装で読み直さない。

| バックエンド | 形式 | 検証範囲 |
| --- | --- | --- |
| assimp（既定） | FBX、OBJ、Collada (.dae) | 静的 FBX の Unity 比較、単体の OBJ・DAE の三角形と面の向きの .NET テスト |
| ufbx（任意） | FBX、OBJ | OBJ のグループ、UV、マテリアルスロット、FBX の静的モデル、スキン、バインドポーズ、ボーンウェイト、BlendShape、Transform・シェイプ・Humanoid のアニメーション |

```csharp
var importer = new Unilacrum.Prefabs.ModelImporter();
var model = importer.Import("Character.fbx", "ufbx");
```

追加実装は `IModelImportBackend` を実装し、`new ModelImporter(first, second)` に登録順で渡す。
ufbx は OBJ の `g` をルートの子に変換し、グループ名がない面は `default` にまとめる。`usemtl` の名前で ModelImporter の外部マテリアル指定を解決する。
OBJ と DAE は自己完結したファイルを想定し、外部の MTL・画像ファイルは解決しない。

ソースから実行する場合、初回とサブモジュールの更新後に次の準備を行う。AssimpNetter 6.0.6 は C# バインディングに使い、ネイティブライブラリは CMake と C++ コンパイラで Assimp v6.0.6 からビルドする。FBX・OBJ・Collada のインポーターを有効にし、生成したライブラリとライセンスを .NET のビルド・配布先へコピーする。

```sh
git -c core.autocrlf=false submodule update --init -- native/assimp native/ufbx/upstream native/ufbx/MikkTSpace
bash native/build-assimp.sh
```

```sh
dotnet run --project src/Unilacrum.Cli -- model-to-scene Triangle.obj Triangle.ulac
dotnet run --project src/Unilacrum.Cli -- model-to-scene Triangle.dae Other.ulac --backend assimp

# Linux で任意の ufbx バックエンドをビルドして使う
bash native/ufbx/build.sh
LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" \
  dotnet run --project src/Unilacrum.Cli -- model-to-scene Character.fbx Character.ulac --backend ufbx
```

ビルドスクリプトは [ufbx v0.25.0](https://github.com/ufbx/ufbx/tree/v0.25.0) と
[MikkTSpace](https://github.com/mmikk/MikkTSpace/tree/3e895b49d05ea07e4c2133156cfa94369e19e409)
のサブモジュール内のソースを SHA-256 で照合し、ローカルでコンパイルする。
別のチェックアウトを使う場合は `UFBX_SOURCE` に ufbx.c、ufbx.h、LICENSE のあるディレクトリを、
`MIKKTSPACE_SOURCE` に mikktspace.c、mikktspace.h のあるディレクトリを絶対パスで指定する。
配布用のライセンス表記は生成先の ufbx-LICENSE と mikktspace-LICENSE にある。

`SceneNode.Deformation` はボーンのノード ID、バインド姿勢、頂点ごとの影響と
シェイプの各フレームを保持する。UnityScene.Export は SkinnedMeshRenderer を構築し、
全ノードの作成後にボーンを接続する。ランタイム出力では `Mesh.SetBoneWeights` を使い、
頂点あたり最大255本までの影響を渡す。描画時のスキニング品質は Unity の設定に従う。
ufbx は FBX の `SkinningType` が `Linear`、`Rigid`、`DualQuaternion`、`Blend` の場合に、
各クラスターのバインド姿勢とボーンウェイトを取り込む。Unity 6000.0.67f1 で自作 FBX と
再出力したモデルの関節を移動・回転し、`SkinnedMeshRenderer.BakeMesh` の頂点位置を照合した。
FBX 固有の二重四元数による変形や、線形変形との混合率 `BlendWeights` は再現しない。
同じメッシュに複数のスキンが接続されている場合は、最初に接続されたスキンのボーンと
ウェイトを使う。後続のスキンだけが影響する頂点も、先頭のスキンの未割当頂点として扱う。
ufbx は標準設定で上位4本を保持し、`.meta` の `skinWeightsMode: 1` では
`maxBonesPerVertex` と `minBoneWeight` を適用する。2本目以降の下限は自作 FBX で観測した
0.001 と指定値の大きい方を使う。残したウェイトは合計1に正規化し、未割当の頂点は先頭のボーンに割り当てる。
負のウェイトは除外する。0 の割り当てだけが残る場合は、最初に割り当てられたボーンの重みを 1 にする。
`optimizeBones: 0` では FBX の骨格ノードを宣言順に保持し、クラスターのない補助ボーンの
バインドポーズには単位行列を使う。既定の設定では接続されたクラスターの順序を使う。
骨格が複数の枝に分かれている場合、ルートボーンは対象ボーンを最も多く含む部分木から推定する。
スキンにクラスターが一つも接続されていない場合、頂点ウェイトは生成しない。
この場合も `optimizeBones: 0` で骨格ノードがあればボーンとバインドポーズを保持する。
`SetDeformation` にボーンだけを渡す場合は `SceneSkinnedRenderer` を明示する。
変形を失う YAML 出力と独自 Bundle 出力は明示的に拒否する。

`bash checks/test-fbx.sh ufbx` は自作 FBX の直接インポートと .ulac の Unity 再出力を
比較する。2ボーンと1シェイプの三角形で、ボーン名・ルート・行列・影響・フレームの重み・
位置、法線、接線の差分を許容誤差 0.0001 で検証する。
6ボーンの自作モデルでは、標準設定とカスタム設定で影響数・ボーン名・ウェイトを比較し、
各ボーンを移動した後の `SkinnedMeshRenderer.BakeMesh` の頂点位置も照合する。

ufbx は .meta の externalObjects で名前が一致する UnityEngine:Material を
`SceneMaterial.External` として保持する。参照先の .mat は開かず、GUID、fileID、type を
そのまま YAML に渡す。UnityScene.Export の resolve には該当する Material を返す関数を渡す。
借用した Material は ExportResult の破棄後も残る。独自 Bundle 出力は外部参照を解決できないため拒否する。

ファイルテクスチャは `SceneMaterial.Textures` に接続先プロパティ、テクスチャ ID、
ファイル名、UV セット、UV 変換行列、軸ごとのクランプ指定、埋め込みの有無を記録する。
`UVToTexture` は ufbx の UV 変換行列を保持する。Unity ラッパーと独自 Bundle は
`MaterialUVTransform` を使用し、FBX の Scaling と Translation の XY をそのまま
Standard のテクスチャの拡縮とオフセットに渡す。回転とピボットはこの設定に含めない。
両行列が異なるときだけ .ulac 1.43 の追加フィールドを使う。旧形式では両者は同じ行列になる。
回転やせん断を含む旧形式の行列から元の拡縮とオフセットを得るには FBX を再インポートする。
FBX の .meta で `materials.materialImportMode: 0` を指定すると、Assimp と ufbx は
サブメッシュを維持し、各スロットで同じ白いマテリアルを共有する。
ufbx の Lambert マテリアルでは、旧方式の 1 は拡散色をそのまま使い、2（既定）は
`DiffuseFactor` を掛ける。拡散色を省いた場合は各成分 0.8、係数の省略時は 1 とする。
透明度は `TransparencyFactor` が 0 または 1 のときに `TransparentColor` の赤成分を参照し、
この値も 1 なら不透明として扱う。2 では明示された `Opacity` が優先される。
自作 FBX の色とアルファを Unity 6000.0.67f1 で比較した。拡散係数によって RGB が 1 を超える場合も
値を保持する。

`scene.AddMaterial` は各成分が 0〜1 の RGB を受け取る。
`scene.AddHdrMaterial("bright", new Vector3(2, 0.5f, 0.25f))` は有限かつ非負の RGB を受け取る。
不透明度はどちらも 0〜1 に制限する。1 を超える成分がある場合は .ulac 1.39 以上で保存し、
従来の 0〜1 の範囲であれば HDR 登録によるバージョンの引き上げは行わない。

ufbx は Phong や光沢指定のある Lambert の Smoothness を `SceneMaterial.Smoothness` に保持する。
通常方式では `sqrt(Shininess / 100)` を使い、1 を超える値も保持する。
`ShininessExponent` だけの指定、光沢指定のない Phong、旧方式では 0 になる。
負の Shininess から生じる非有限値は拒否する。
`scene.AddStandardMaterial("surface", Vector3.One, 0.7f)` で光沢を明示できる。
Unity ラッパーと独自 Bundle では Built-in Standard の `_Glossiness` に渡す。
光沢を保持したマテリアルの YAML 出力には未対応。

ufbx の通常方式では Lambert の `EmissiveColor` に `EmissiveFactor`（既定 1）を掛け、
係数をアルファとする RGBA を `SceneMaterial.EmissionColor` に保存する。旧方式では省く。
`scene.AddHdrMaterial("glow", Vector3.One, new Vector4(2.4f, .75f, .3f, 3))` でも登録できる。
発光色は省略とゼロを区別し、各成分は有限かつ非負とする。発光色のアルファは透明度に影響しない。
Built-in Standard では既定で発光 RGB が非ゼロの場合に `_EMISSION` と RealtimeEmissive を設定する。
発光マップ付き FBX では発光色を白にし、`SceneMaterial.EmissionMode` で発光の有無と方式を保持する。
通常方式は係数 0 で Disabled、それ以外は Realtime、旧方式は Baked になる。
Disabled でも発光マップは保持する。発光色の YAML 出力には未対応。

ufbx は `DiffuseColor`、`EmissiveColor`、`NormalMap`、`Bump` の各プロパティに
複数のファイルテクスチャが直接接続されている場合、最初の接続を保持する。
同じプロパティにファイルと `LayeredTexture` が混在する場合は、接続順にかかわらず
直接接続されたファイルを優先する。画像のない空のレイヤーは無視する。
通常方式と旧方式の両方で、接続順を反転した自作 FBX の画像と UV 設定を照合した。

`LayeredTexture` では先頭に接続されたファイルテクスチャを使い、画像名、UV 変換、
タイリングとオフセットを保持する。Unity 6000.0.67f1 の Built-in Standard で拡散、発光、
NormalMap、Bump の割り当てを検証した。複数画像の合成や各層の混合率は保持しない。

ufbx は FBX の `NormalMap` と `Bump` を Built-in Standard の `_BumpMap` に割り当てる。
両方ある場合、通常方式では Bump、旧方式では NormalMap の接続を保持する。
`SceneMaterial.NormalScale` は通常方式では BumpFactor（既定 1、ゼロや負の値も可）、
旧方式では 1 になる。強度がゼロでも `_NORMALMAP` は有効になる。
自作の RGBA32 画像で接続と UV 変換を検証した。高さ画像からの法線生成や
プラットフォーム別の法線マップ変換は行わない。

ufbx の `model-to-scene` は画像を自動で開かない。参照にディレクトリ名は含めず、
`Embedded` は元の FBX への埋め込みを表す。拡散マップがある場合、通常方式では白を掛け、旧方式では拡散色を保持する。

画像を .ulac に含めるには `scene.AddTexture(binding.Id, "Grid", width, height, rgba32)` を使う。
RGBA32 の各ミップを大きい順に、各段は下の行から格納する。色空間、フィルター、軸別のラップ設定も
`scene.Textures` に保存する。画像のラップ設定と FBX 側のクランプ指定は個別に保持する。
Unity では `UnityScene.CaptureTexture(scene, binding.Id, readableTexture)` で全ミップを取り込める。
`GetPixels32` を使うため HDR の精度や圧縮データは保持しない。

`UnityScene.Export(scene, null, Shader.Find("Standard"))` は収録した拡散・発光・法線の各画像を ID ごとに共有し、
`ExportResult.Dispose()` で解放する。`bindTexture` を渡すとホスト側の割り当てを優先する。
Opacity は色のアルファに渡す。Built-in Standard の Transparent モードは
`SceneMaterial.IsTransparent` で表す。Opacity が 1 未満の場合のほか、
`scene.AddStandardMaterial("glass", Vector3.One, 0, forceTransparent: true)` でも有効になる。
ufbx は `TransparentColor` に画像が接続されている場合、アルファが 1 でも透過描画を有効にする。
この画像や、Unity の Standard に割り当てられない Phong の鏡面色、反射色、環境色、
ディスプレイスメントなどの画像は、マテリアルのテクスチャ参照に含めない。
描画キューは 3000、ブレンド係数は One と OneMinusSrcAlpha、
深度書き込みは無効。URP やカスタムシェーダーの透過設定は呼び出し側で行う。
テクスチャや不透明度の YAML 出力は未対応。

ufbx は FBX の各 AnimationStack をファイルのフレームレートで評価し、
ノードのローカル位置・回転・スケール、BlendShape の重み、Renderer の表示カーブを
`SceneDocument.Animations` に保存する。対象のキーがないスタックは省略し、
値が一定でもキーがあれば取り込む。.meta の `importAnimation: 0` または
`animationType: 0` で取り込みを無効化できる。サンプルの合計は最大 16 MiB。

`animations.clipAnimations` がある場合は指定順にテイクを選び、絶対フレーム番号
`firstFrame` と `lastFrame` で切り出す。名前、元のテイク名、開始時刻、
長さ、フレームレート、`loopTime` を保持する。テイク開始前の区間も評価し、
末尾を超えた部分は切り詰める。キーのあるテイクで長さゼロまたは範囲外の区間を
指定すると、イベントがなければ 1 秒の空クリップになる。テイクを一意に特定できない場合はエラーにする。
`LoopTime`、`LoopPose`、`CycleOffset` は再生用の設定。
`clip.PlaybackTime(elapsed)` は再生開始からの秒数をクリップ内の時刻と符号付き周回数に変換する。
ループ無効時は範囲の端で止まり、開始位相とループ補正を適用しない。

ufbx は先頭のアニメーションスタックが単一レイヤーの場合、時刻 0 の姿勢をノードの初期値に使う。
再生時には、位置とスケールのキーがない軸にモデルの値を使い、回転にはカーブノードの既定値を使う。
複数ノードが共有するカーブと複数レイヤーの合成には、この軸ごとの補正を適用しない。

`SceneAnimation.Events` はクリップ開始からの秒数順に、関数名、文字列・整数・浮動小数点の引数、
オブジェクト参照、受信側の必須指定を保持する。同時刻の順序は `.meta` に従う。
ufbx は `clipAnimations[].events[].time` を、指定した元のフレーム範囲に対する割合として
秒に変換する。負の時刻も保持する。最後のイベントが切り出したカーブの末尾を超えた場合は
クリップを延長し、最後の姿勢を保つ。長さゼロの切り出しではイベントの時刻もゼロになる。
キーのないテイクではイベントだけを指定してもクリップは生成されない。

`result.CreateAnimationEvents(clip)` は Unity の `AnimationEvent[]` に変換する。
参照引数には `UnityScene.Export` の `resolve` コールバックで Unity オブジェクトを渡す。
解決できない場合は変換時に例外を送出する。参照先は呼び出し元が所有する。
変換や `SampleAnimation` による姿勢の評価でイベントは発火しない。

`SceneAnimation.AnimatorCurves` には `.meta` の `clipAnimations[].curves` に指定した
ルート Animator のパラメーター名とカーブを保持する。
`animations.importAnimatedCustomProperties: 1` の場合、ufbx は FBX ノードのユーザー定義の
数値プロパティからもルート Animator のカーブを生成する。同名のカーブを個別に保存し、
数値プロパティだけのテイクも取り込む。bool、int、文字列、ベクトル、階層区切りの
`|` を含むプロパティ名は対象外。クリップの範囲でサンプリングし、圧縮を有効にした場合は
直線部分の中間キーを省略する。任意の曲線で Unity と同じキー数になることは保証しない。

.meta のカーブについて、ufbx は指定区間の長さ（最低 1 フレーム）で
正規化時刻を秒に、左右の接線を秒あたりの傾きに変換する。最終キーがテイク末尾を越える場合も
その時刻までクリップを延長する。FBX 自体にアニメーションキーがない場合はクリップを作らない。

`UnityScene.CreateAnimatorCurve(curve).Evaluate(seconds)` で Unity の補間結果を取得できる。
重み付き接線、ステップ補間、区間外のループ・往復・端点固定に対応する。
編集用の `tangentMode` は抽象表現に保持し、ランタイムの復元には傾きと重みを使う。
`SampleAnimation` は Animator Controller のパラメーターを書き換えない。

`SceneAnimation.Mask` はマスクのモード、Humanoid の 13 部位の有効状態、
Transform の相対パスと重み、外部マスクへの参照を保持する。ufbx は
`.meta` の `transformMask` が空なら全 Transform を対象とし、項目があれば
重みが正のパスだけを大文字小文字を区別して取り込む。重みで動きを縮小せず、
BlendShape のカーブも残す。マスクで全カーブが消えた場合もクリップを保持し、
イベントがなければ長さは 1 秒になる。
`UnityScene.CreateAvatarMask(clip.Mask)` で生成したマスクは呼び出し元で破棄する。
`CopyFromOther` でもクリップに保存済みのパスと部位設定を使用する。Unity 6000.0.67f1 で
参照先と保存済みの設定が異なる自作 FBX を使い、参照情報、カーブ、再生時の姿勢を照合した。
Editor の `AnimationCurveImporter.Import` と `HumanMotionImporter.Import` もクリップ設定から
マスクを取得する。公開 API で取得した Transform の有効状態は重み 0 または 1 として保存する。
外部マスク本体の再読み込みは行わない。Humanoid の姿勢計算では、ボーンとその親の
Transform を先に評価し、体・指・手足の IK にそれぞれの部位マスクを適用する。

Unity では `UnityScene.Export` の戻り値を使い、
`result.SampleAnimation(result.Animations[0], 0.25)` で先頭クリップの開始から
0.25 秒後の姿勢を反映できる。フレーム間では回転に球面線形補間、傾きを持つプロパティには3次エルミート補間、他の値に線形補間を使う。
検証では 1 秒・30 fps の自作 FBX を Unity が直接読み込んだ AnimationClip と
0、0.25、0.5、0.75、1 秒で比較する。さらに開始が 1 秒のテイクを分割し、
前後が範囲外にかかる区間の姿勢、シェイプの重み、空クリップの長さを比較する。

`SceneAnimation.Properties` はライトの強度、RGB、外側の照射角、範囲と、
物理カメラの焦点距離、フォーカス距離、センサー寸法、レンズシフトのサンプルを保持する。
各色と各軸は独立したトラックで、キーのない成分は再生時に上書きしない。
Unity 6000.0 の `AnimationClip.SampleAnimation` に合わせて、カメラの
`m_NearClip` と `m_FarClip` は元の単位でカーブを保存し、再生時はクリップ面を変更しない。
センサー寸法だけを変えた場合、Unity のクリップ再生では `fieldOfView` の取得値が
初期値のまま残るが、公開プロパティ経由で復元すると更新される。テストではこの差を
`FBX_FOV_CACHE` として個別に記録し、投影行列の全要素を照合する。

ufbx は FBX のマテリアルの色と不透明度、標準設定では発光色も
`SceneAnimation.Properties` に保存する。`PropertyTrack.MaterialSlot` は対象ノードの
`MaterialIds` 内の位置を示す。マテリアル以外のカーブでは −1 になる。
`SampleAnimation` は共有マテリアルを維持し、MeshRenderer の MaterialPropertyBlock に
`_Color` と `_EmissionColor` を適用する。同一成分に複数のカーブがある場合は最後の値が残る。
標準設定の透明度カーブでは値だけを反転し、傾きは透明度のまま保持する。
Unity 6000.0.67f1 ではスキニングされたモデルでもカーブが MeshRenderer に結び付いたため、
そのカーブは保存し、SkinnedMeshRenderer の再生時には適用しない。

非物理カメラでは焦点距離指定と水平・垂直画角指定の透視投影を垂直画角に変換する。
平行投影では画角と FBX の注視点までの距離からサイズを計算する。Unity 6000.0 の
自作モデルでの観測に合わせ、アニメーションにはモデルのスケール適用前の距離を使う。
`PropertyTrack.Frames` と `Slopes` はキーのフレーム番号と秒あたりの傾きで、
両方が空の場合は従来通り全フレームの値を線形補間する。
投影カーブでは `animationCompression: 0` で全キーを残す。それ以外では
`animationPositionError`（既定 0.5%）を使い、フレームと中間点で誤差を比較してキーを削減する。
計算量を抑えるため、1 区間の探索は最大 128 フレームとする。
傾きは隣接サンプルから近似する。急な接線の変化、長いテイク、センサー寸法の同時変化、
水平・垂直画角を独立に指定するモードについては互換性を保証しない。

Generic リグの `SceneAnimation.Motion` は、モデルのルート ID と次の 2 種類の
Animator カーブを元のローカル Transform とは別に保持する。どちらも任意で、両方を指定できる。

| プロパティ | ufbx が読む設定 | Unity の対応カーブ |
| --- | --- | --- |
| `Motion.Root` | 生成する Avatar の `humanDescription.rootMotionBoneName`（ボーン名） | `RootT` と `RootQ` |
| `Motion.Node` | `animations.motionNodeName`（ルートからの相対パス） | `MotionT` と `MotionQ` |

各トラックの `NodeId` で移動元を参照し、`clip.Sample(track, seconds)` で位置と回転を取得する。
位置は親のスケールを含めてモデル空間へ変換する。`RootQ` はテイク先頭からの相対回転で、
`MotionQ` はモデル空間の回転。モーションのスケールは常に 1 とする。
Unity 側の `SampleAnimation` は `Root` があれば水平移動、クリップ開始からの高さの変化と
向きを反映する。`Node` もある場合はその位置と回転をルートに適用する。
`Node` 単独ではルートを移動しない。検証は自作 FBX の全区間と途中からの切り出しで行う。

`SceneAnimation.RootSettings` は向き・高さ・水平位置の Bake Into Pose と
Based Upon Original、回転オフセット（度）、高さオフセットを保持する。
既定では `KeepOriginalPositionY` だけが有効。Generic の `Root` 単独では
Bake Into Pose の対象軸をクリップ先頭の値に固定し、Original を選んだ軸は
先頭を基準に移動量と回転を求め、最後にオフセットを加える。
`Motion.Node` が同時にあるときはその位置と回転を直接使う。
どの指定でも元のモーションカーブは保持する。

### 加算アニメーションの参照姿勢

ufbx は `hasAdditiveReferencePose` が有効なクリップの `additiveReferencePoseFrame` を
`SceneAnimation.AdditiveReference.Frame` に保持する。小数フレームも指定できる。
参照フレームが指定した切り出し範囲内（両端を含む）なら `Source` はクリップ自身になる。
範囲外なら元のテイクを参照する。同じテイクのプレビューはパッケージ内で共有し、
`SceneDocument.Animations` のクリップ数には含めない。プレビューもサンプル容量の上限に含む。

`Time` は Unity Editor が返す参照時刻で、プレビューの場合は絶対秒、クリップ自身の場合は
開始からの秒数になる。`SampleTime` は保存した `Source` の開始からの秒数。
Unity では `result.SampleAdditiveReference(clip)` で明示された参照姿勢を復元できる。

`clip.SampleAdditive(track, seconds, basis, weight)` は基準値に 1 本のトラックの差分を加える。
対象はローカル Transform、BlendShape、数値プロパティで、重みは 0 から 1。
参照指定がなければ先頭のサンプルを使う。時刻はクリップ内の秒数で、ループ補正や
ルート移動の分離は行わない。Generic の自作モデルで Unity の `AnimationLayerMixerPlayable`
による加算結果と位置・回転・スケール・BlendShape・ライトを照合している。

Editor から切り出しクリップをまとめて取り込むときは、同じテイクを参照するクリップを
`AnimationCurveImporter.ImportAll` に一緒に渡す。Humanoid の姿勢も保存する場合は
`HumanMotionImporter.ImportAll(clips)` を使う。どちらも同じプレビューを一度だけ取り込み、
各クリップが参照するフレームを個別に保持する。既存の ufbx 変換結果に
`AnimationCurveImporter.Attach` でカーブを追加すると、共有プレビューのカーブも更新される。

```csharp
// clips はプレビューを除いたインポート済み AnimationClip の配列。
var slices = AnimationCurveImporter.ImportAll(clips);
foreach (var slice in slices) scene.AddAnimation(slice);

// 外部の参照クリップを使う場合は CreateAll でプレビューも受け取る。
var restored = AnimationClipExporter.CreateAll(slices, out var previews);
```

復元したクリップとプレビューはどちらも呼び出し側が所有する。アセット化する場合は
プレビューも保存し、使用後に破棄する場合は両方の配列の各要素を破棄する。
検証では開始時刻を 1 秒ずらしたテイク、範囲外と小数の参照フレームを含む
36 クリップで、2 通りの取り込み経路から復元した加算レイヤーを重み 0、0.5、1 で照合する。
Humanoid では `HumanMotionImporter.Import` が参照元の姿勢も取り込む。
`clip.AdditiveReference.Source.SampleHumanPose(clip.AdditiveReference.SampleTime)` で
基準姿勢を取得できる。クリップ内外の 2 ケースで参照時刻と筋肉値を照合した。

### Generic のループ再生

Unity ラッパーには時刻指定の方法が 2 つある。

- `result.SampleAnimation(clip, seconds)` は `AnimationClip.SampleAnimation` と同様に
  クリップの開始・終了時刻で止まる。ループの指定は適用しない。
- `result.SamplePlayback(clip, elapsed)` は `AnimationClipPlayable` 単体での再生を想定し、
  エクスポート時のルート姿勢からの経過秒数でシークする。負の時刻や複数周の移動にも対応する。
  `CycleOffset` の単位は周。Loop Pose が有効ならルート移動を分離してから、
  開始姿勢と終了姿勢の差をローカル Transform、BlendShape、ライトなどに配分する。
  ルートの移動量は各周の位置と回転を合成して求める。イベントの発火は行わない。

モーションのフレーム間は隣接するキーから位置と四元数成分の傾きを近似し、
3 次補間後に回転を正規化する。前後のキーが揃わない端の区間は位置を線形補間し、回転を球面線形補間する。
Unity のキー削減後の複雑な軌道、Animator Controller の遷移やレイヤー合成には未対応。

Unity Editor では、インポート済みの AnimationClip から公開 API で取得できる数値カーブを、
同じ長さの既存クリップに追加して保存できる。

```csharp
Unilacrum.Editor.AnimationCurveImporter.Attach(scene, index, clip);
ScenePackage.Write(output, scene);
```

`scene.Animations[index].ImportedCurves` はルートからのパス、コンポーネント型名、
プロパティ名、離散フラグ、キーの時刻、値、左右の接線と重み、ラップ設定を保持する。
`binding.Curve.Evaluate(seconds)` でクリップ先頭からの秒数を指定して個別に評価できる。
`Attach` は `Legacy`、`WrapMode`、`LocalBounds` も更新し、既存の再生用トラック、イベント、Loop Time は保持する。
Editor で取得した `AnimationClip.localBounds` は `SceneAnimation.LocalBounds` に中心と各軸の半径を保存し、
クリップの再生成時に復元する。ufbx は Legacy のクリップ境界を、動くメッシュと
スキニング後の頂点から推定する。BlendShape の変位は加算しない。
各フレームの頂点を囲む範囲を求め、Animation コンポーネントのローカル空間に変換する。
SkinnedMeshRenderer の境界は別に計算し、静止時の BlendShape を含む境界に加えて、
各クリップでスキニングした頂点をルートボーンのローカル空間で囲む。
大きなメッシュや長いクリップでは処理量に応じてサンプルを間引くため、途中の極値を逃す場合がある。
圧縮やフレーム末尾の丸めによっても差が生じる。
`HasImportedCurves` は数値カーブが 0 本だった場合にも取得済みかを示す。

ufbx は `animationType: 1` を Legacy として記録する。テイク全体では
`animations.animationWrapMode`、分割したクリップでは各 `wrapMode` を使用する。
Legacy の `SamplePlayback` は Loop で繰り返し、PingPong で往復し、それ以外では範囲外の時刻を端に固定する。

`SceneNode.LegacyPlayer` に各 Animation の有無、カリング設定、クリップの順序を記録する。
`Clips` は `SceneDocument.Animations` の添字で、先頭が既定クリップ。空のプレイヤーも保持する。
`legacyGenerateAnimations: 0` ではスキニングを外し、BlendShape は MeshFilter の Mesh に保持する。
モード 1〜3 でボーンを持つメッシュが 1 個の場合、SkinnedMeshRenderer をルートボーンに
配置し、元のメッシュノードに個別の Animation を残す。移動先に通常の MeshFilter がある場合は
そのメッシュを `SceneNode.RetainedMeshFilterId` に保持する。ボーンを持つメッシュが複数ある場合は
骨格やメッシュを共有していても各ノードにレンダラーを残し、個別にルートボーンを指定する。
`legacyGenerateAnimations: 2` では、同名でも対象ノードごとに別のクリップになる。
この場合、Editor でカーブを取得するときは、各ノードに対応する `Animation.GetClip` で元のクリップを選ぶ。
カーブ取得後のシーンからは次の手順で各プレイヤーに割り当てられる。

```csharp
using var result = UnityScene.Export(scene);
var clips = AnimationClipExporter.CreateAll(scene.Animations, out var previews);
result.BindLegacyClips(clips);
```

`UnityScene.Export` はプレイヤーを作成し、`BindLegacyClips` はシーンの順序で渡されたクリップを設定する。
生成したクリップとプレビューは呼び出し側が管理する。単一のプレイヤーには
`UnityScene.AttachLegacyAnimation(root, clips)` も使える。

**インポート済みの数値カーブから AnimationClip を作る**

Unity Editor で FBX のサブアセットを指定すると、モデル階層がなくてもクリップを保存できる。
`AnimationCurveImporter.Import` は数値カーブ、イベント、ループとルートの設定をまとめて読み取る。
`AnimationClipExporter.Create` は保存した `ImportedCurves` を使って編集可能なクリップを生成する。
`ImportedCurves` が未取得でも、`HumanMotionImporter.Import` が保存した `HumanMotion.SourceCurves` から
ルートの Animator カーブを復元できる。部位マスクで除外されたカーブは生成しない。
外部の加算参照クリップを含む場合は `CreateAll` を使う。

```csharp
// using Unilacrum.Editor;
var animation = AnimationCurveImporter.Import(clip);
scene.AddAnimation(animation);
ScenePackage.Write(output, scene);

// 読み込み側。アセット参照を含むイベントがある場合は第 2 引数に解決関数を渡す。
var restored = ScenePackage.Read(input).Animations[index];
var rebuilt = AnimationClipExporter.Create(restored);
AssetDatabase.CreateAsset(rebuilt, AssetDatabase.GenerateUniqueAssetPath("Assets/Restored.anim"));
```

イベントのオブジェクト引数は永続アセットの GUID と fileID で保持する。参照が解決できない場合は
例外になる。クリップをアセットに保存しない場合は使用後に呼び出し側で破棄する。
Transform、GameObject、Animator、MeshRenderer、SkinnedMeshRenderer、ライト、カメラ、
Unity の標準制約の数値カーブに対応する。CLI のサンプル列だけからのクリップ生成、
オブジェクト参照カーブ、FBX 本体の元の接線の復元には未対応。
`SceneDocument.Animations` を含むシーンの YAML 出力と独自 Bundle 出力はデータの欠落を防ぐため拒否する。
Local Test 用の AnimatorController とクリップは別途、SDK ビルド中にルートのスナップショットに記録する。

複数の頂点カラー層がある場合、ufbx は Unity の Mesh 用に先頭の層を使う。
各成分は 0〜1 に収めて 8 ビットに丸め、アルファを含む丸め後の値で頂点の統合を判定する。
検証の `FBX_NUMERIC` は測定した差がゼロの件数、ゼロを超え許容範囲に収まった件数、
最大差と許容値を表示する。回転角は度単位で比較する。要素数の差には許容値を適用しない。

大規模モデルでは、次のようにコマンド末尾に `--large-scene` を付けると、
ZIP 展開後の scene.pb 上限を 128 MiB にできる。読み込み側の `scene-to-yaml` と
`scene-to-bundle` にも同じオプションがある。対応する出力機能の範囲は変わらない。
メモリ消費はこのサイズを超えることがあるため、信頼できるモデルで使う。

```sh
LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" \
  dotnet run --project src/Unilacrum.Cli -- model-to-scene Character.fbx Character.ulac --backend ufbx --large-scene
```

```csharp
ScenePackage.Write(output, scene, ScenePackage.LargeSceneLimit);
var restored = ScenePackage.Read(input, ScenePackage.LargeSceneLimit);
```

ufbx は BlendShape チャンネルの名前が空の場合に最初の形状の名前を使う。
初期ウェイトには明示的な `DeformPercent` プロパティを使い、同名の単独フィールドだけの場合は 0 とする。
同じメッシュに同名のチャンネルがある場合、`SceneBlendFrame.NameOccurrence` に同名内での出現順を 0 から記録する。
同じチャンネルの各フレームは同じ番号を持つ。独自 Bundle は同名のまま各チャンネルを保持する。
Unity の名前検索は先頭のチャンネルを返す。`Mesh.AddBlendShapeFrame` では同名の別チャンネルを
作り分けられないため、`UnityScene.Export` は同名チャンネルがある場合にエラーを返す。
`SceneAnimation.BlendShapes` は同名のカーブも保持する。`BlendShapeTrack.NameOccurrence` は
キーのないチャンネルも含めた元の出現順を表す。再生用の `EffectiveBlendShapes` は
同じノード・名前の中で最後に出現するキー付きチャンネルを選ぶ。
Unity 6000.0 の自作 FBX では、このカーブが先頭の同名チャンネルに適用され、他の同名チャンネルは初期値を保った。
両方にキーがある場合、接続順を逆にした場合、片方だけにキーがある場合を `AnimationClip.SampleAnimation` と照合する。

BlendShape の位置・法線・接線差分は、各チャンネルで 64 頂点以上かつ半数以上が
ゼロなら、非ゼロの頂点番号と値を保存する。微小な非ゼロ値は丸めない。指定のないチャンネルと
全頂点の差分がゼロのチャンネルは区別する。読み込み時も頂点番号から値を引ける。

ufbx は既定で同じ位置・接線の符号・頂点色の候補から、法線と接線それぞれの方向の内積が 0.99884766 以上、
各 UV の距離が 0.001 以下の頂点を共有する。自作 FBX で観測した近似値を用い、
既に保持した頂点との比較で判定する。異なる制御点の統合では、取り込み設定で絞り込み、正規化した
ボーンとウェイトの列、全 BlendShape フレームの位置差分、取り込む場合は法線差分も比較する。
これらは完全一致を条件とし、疎な差分の省略はゼロとみなす。
ufbx バックエンドでは `normalImportMode: 1` の指定時と、Import 指定で FBX に法線がない場合に、
接線の生成前に法線を再計算する。`normalCalculationMode` の 0・1 は等重み、2 は面積、
3 はコーナー角、4（既定）は面積とコーナー角で重み付けする。
`normalSmoothingSource` で平滑化グループ優先、グループのみ、角度指定、平滑化なしを選べる。
角度指定では位置が一致する共有辺の両側で面法線を比較し、`normalSmoothAngle`（既定 60 度）
以内の辺でつながるコーナーをまとめる。旧方式の 0 は同じ位置のコーナーを個別に角度で比較する。
自作 FBX の二面・三面で、共有辺を介した平滑化と頂点だけで接する場合を検証した。
四角形では対角線の外積から面法線を求め、元の四辺を使って平滑化とコーナー角の計算を行う。
平面から一角が浮いた四角形に三角形が接する場合を、法線計算の全 5 方式で検証した。
一辺を三面・四面が共有する場合、角度指定では逆向きの辺を出現順に組み合わせてから角度を判定する。
法線計算には FBX の面順を使い、描画用の三角形はマテリアルの初出順にまとめる。
二つのマテリアルを交互に割り当てた自作 FBX で、法線、接線、スロットごとの三角形と色を照合した。
Assimp と ufbx は、FBX のメッシュノード名に `_LOD0`、`_LOD1` などの連続した番号がある場合、
モデルのルートに `SceneNode.Lods` を設定する。異なる名前のメッシュも同じ番号なら同一段階にまとめる。
対象は 0 から 7 までで、0 から始まらない場合、欠番がある場合、1 段だけの場合はグループを作らない。
`SceneLod.RendererIds` はレンダラーを持つノードの ID、
`ScreenRelativeTransitionHeight` は画面の高さに対する切り替え比率を表す。
.meta の meshes.lODScreenPercentages の要素数が段数に一致する場合は指定の比率を使い、
一致しない場合は全段に既定値を使う。
`SetLods` で段階を置き換え、空の配列で解除できる。

`UnityScene.Export` はレンダラーの作成後に LODGroup を構築し、表示範囲を再計算する。
0〜1 を外れる有限の比率も .ulac に保存し、Unity 出力時に 0〜1 に制限する。
Unity 6000.0.67f1 が 7 段以上の FBX に設定する末尾の 0.01 は直前の値より大きく、
`LODGroup.SetLODs` では設定できない。この場合も .ulac には元の比率を保存し、
Unity 出力時だけ直前の値より 1 段階小さい float に調整する。
Unity 6000.0.67f1 では、自作 FBX のルートまたは子に `LodGroup` 属性を設定しても、
名前に段階番号がない場合はグループが作られず、属性の距離とパーセント指定も切り替え比率に反映されなかった。
`_LOD 1` や `_LOD+1` も認識し、同じ段階のレンダラーは名前で並べ替える前の FBX 階層を深さ優先でたどった順に保存する。
LOD を含むシーンの YAML 出力と独自 AssetBundle 出力は未対応。

ufbx は FBX の静的な Visibility と Visibility Inheritance を評価し、
MeshRenderer の表示状態を `SceneNode.RendererEnabled` として保持する。
GameObject の `Active` は変更しない。Unity 6000.0 の自作モデルとの比較に合わせて、
`importVisibility: 0` の場合と SkinnedMeshRenderer では既定の有効状態を使う。
アニメーションでは MeshRenderer と SkinnedMeshRenderer の両方について、
`SceneAnimation.Visibility` に浮動小数点のサンプルを保存する。
自身のキーは次のキーまで値を保持し、継承時は親のカーブを評価する。
再生時はフレーム間を線形補間し、値が 0 のときだけ Renderer を無効にする。
`importVisibility: 0` では表示カーブも省略する。Assimp の Visibility 取り込みは未対応。
自作 FBX の検証では Unity の `Renderer.m_Enabled` と各フレームで比較し、
絶対差 0.0001 以下の数値差は件数と最大値を記録する。切り替え前後の表示状態は完全一致を求める。
フレーム境界にないキーの丸めや複数レイヤーでの合成は互換性を保証しない。
Unity 出力ではどちらの Renderer にも明示した表示状態を反映できる。
静的メッシュの YAML 出力には `m_Enabled` を書き、無効な Renderer の YAML 再取り込みでは
従来通りリンクされたコンポーネントとして保持する。

### メッシュの名前・読み取り設定とライトマップ UV

`SceneMesh.Name` はリソース ID と独立した表示名。共有メッシュでは階層を並べ替える前に
最初にその形状を使うノードの名前を採用する。従来のパッケージでは ID を表示名として扱う。
FBX の `animations.isReadable` を `SceneMesh.IsReadable` に反映し、Unity 出力では
コライダーやスキニングの準備後に CPU 側のコピーを解放する。パッケージの頂点データは保持する。
`meshes.indexFormat: 2` は小さいメッシュでも 32 ビットを使う。
頂点数が 65535 を超えた場合も 32 ビットを使う。16 ビットを強制してメッシュを分割する処理は未対応。

`generateSecondaryUV: 1` を指定すると、ufbx と Assimp は同一平面上で隣り合う面をまとめ、
投影後の領域を共通の縮尺で並べて UV1 を生成する。元の UV1 があれば置き換える。
ufbx では分離した頂点のスキンウェイトと BlendShape の差分も複製する。
島の分け方と配置は Unity と異なり、Unity が焼き込んだライトマップの再利用には適さない。
圧縮後の座標や既存のライトマップに対応する UV が必要な場合は、Editor でインポート済みの Mesh を取り込む。

```csharp
// scene 内の既存ノードに新しいメッシュを割り当てる。サブメッシュに対応するマテリアルは別途設定する。
node.MeshId = UnityScene.CaptureMesh(scene, meshId, mesh).Id;
// SkinnedMeshRenderer の場合。nodeIds は元の Transform から scene のノード ID への対応表。
UnityScene.CaptureDeformation(node, renderer, t => nodeIds[t]);
```

`CaptureMesh` は位置、法線、接線、色、2 次元 UV0〜7、三角形と四角形のサブメッシュを保持する。
`SceneDeformation.Renderer` は `Mesh.bounds` と `SkinnedMeshRenderer.localBounds` を別々に保持し、
スキニング品質、画面外更新、スキンのモーションベクトル設定も保存する。
ufbx は各 BlendShape フレームの変位を含め、ボーンごとに影響する頂点の境界をルート座標系で合成する。
スケールの一軸がゼロのボーンとその子孫にはゼロのバインド行列を使う。
ルートボーンの変換を反転できない場合は、スケールがゼロの軸を除いて境界を計算する。
`CaptureDeformation` には同じ Mesh を使うレンダラーを渡す。Read/Write が無効な場合は
Editor の非再生時に取得する。インポート設定やアセット本体は変更しない。

ufbx は UV セットが 8 個を超える場合もメッシュを取り込み、先頭 8 個を UV0〜7 に保持する。
10 個の異なる UV セットを持つ自作 FBX で Unity 6000.0.67f1 の各チャンネルと照合した。
FBX の `swapUVChannels: 1` では、Assimp と ufbx のどちらも UV0 と UV1 が両方あれば交換し、
交換後の UV0 を接線計算に使う。UV2 以降は変更しない。
UV0 を持つ既定設定（`tangentImportMode: 3`）では頂点統合の前に MikkTSpace で各コーナーの接線を計算し、
向きや符号が分かれる箇所で頂点を分割する。四角形は接線計算には元の面を渡し、
既定では入力順の 1 番目と 3 番目の頂点を結んで三角形に分割する。
ufbx では点と線、頂点位置が重なる三角形を除外し、位置が異なる一直線上の三角形は残す。
面が残らない場合も、頂点数とインデックス数が 0 のメッシュを保持してレンダラーを復元する。
ufbx で `keepQuads: 1` を指定すると、マテリアルと面の種類の組み合わせを初出順にサブメッシュに分ける。
`SceneMesh.QuadSubMeshes` に四角形のサブメッシュ番号を保存し、`UnityScene.Export` で
三角形 ABC、ACD の組から四角形 ABCD を復元する。YAML と独自 Bundle では三角形のまま出力する。
五角形以上は座標の幅が最大の軸で両端の頂点を選び、それらを結ぶ直線から最も遠い頂点とで三角形を作る。
その三角形の法線から投影軸を選び、座標順に両端から三角形を切り出す。
凹んだ角が投影軸に沿って局所的な極値をとる場合は、隣の座標にある頂点と結んで面を二分してから分割を試みる。
すべての三角形の向きを揃えて分割できない面には ufbx の分割処理を使う。
複雑な凹面や非平面などでは Unity の分割結果と異なる場合がある。
.meta の `weldVertices: 0` では異なる制御点を統合しない。同じ制御点のコーナーは
UV や法線、接線などが上記の条件を満たせば頂点を共有する。
Unity と頂点数や頂点順序が異なる場合がある。
`blendShapeNormalImportMode: 0` では FBX の制御点ごとに指定された法線差分を基底法線に加え、正規化する。
このモードで法線差分がない場合や各成分の絶対値がすべて 0.000001 以下の場合は、
移動した頂点では、変形後の面の隣り合う二辺から法線を求め、必要に応じて頂点を分割する。
四角形では描画用の対角線を除き、その頂点に接する元の二辺を使う。
この境界は Unity 6000.0 の自作 FBX で確認した。
`legacyComputeAllNormalsFromSmoothingGroupsWhenMeshHasBlendShapes: 1` の場合は、
シェイプを持つメッシュで基底法線のインポート設定を優先する。Import 指定で FBX に
法線があり平滑化グループがない場合、表情を変えても元の法線と接線を維持する。
平滑化グループがある場合は基底とシェイプの両方を面ごとの等重みで計算する。
ByPolygon ではグループのビットが重なる面を滑らかにつなぐ。
明示的な計算モードでは、移動した頂点を含む面と平滑化グループを共有する頂点で
法線を再計算する。UV 境界をまたぐ場合にも元のグループを使い、
角度は基底、面積は変形後の面から求める。
四角形では分割後の二つの三角形の外積を足し、四隅すべてに同じ面法線を加算する。
UV0 と MikkTSpace を使う場合はフレームごとに接線差分も計算する。
各コーナーの元の接線に差分を加えた方向で頂点の共有を判定する。
変形後の向きが離れて頂点を分割するときは、分割先にその面の基底接線を割り当て、
スキンと各フレームの値を引き継ぐ。頂点の共有中も、代表のコーナーと異なる法線・接線差分を
一時的に保持する。後続のチャンネルやフレームで頂点が分かれたら、先に処理したフレームでも
分割先のコーナーの差分を使う。浮動小数点の丸めによって境界付近で分割結果が変わる場合がある。
旧方式が無効な場合、`blendShapeNormalImportMode: 2` では位置差分だけを保持し、`importBlendShapes: 0` では
シェイプとそのアニメーションを省く。非平面の多角形や平滑化の境界では
Unity と法線・接線・頂点の共有関係が異なる場合がある。複雑な平滑化の完全な再現は未対応。

Humanoid（`animationType: 3`、`avatarSetup: 1`）では、`.meta` の
`humanDescription.human` と `skeleton` が両方ある場合、ルートの
`SceneNode.HumanoidAvatar` にボーン対応、関節制限、基準姿勢、ねじり、
伸縮、足幅、移動自由度を保持する。`UnityScene.Export` は
`AvatarBuilder.BuildHumanAvatar` で Avatar を構築し、Animator に設定する。
自作の T ポーズと A ポーズの骨格で、元の Transform、Avatar の基準姿勢、同じ筋肉値を適用した姿勢を Unity と照合する。
ボーン対応または基準姿勢を省略した場合、左右の腕・脚が標準の親子関係を持つ
T ポーズと A ポーズ向けに自動割り当てを試みる。Hips から共通の接頭辞を求め、
`Character:LeftUpperArm` や `UpperArm.L` などを元の名前のまま対応付ける。
背骨は Hips から頭と両上腕へ向かう共通の経路から選ぶ。連番のボーン名でも
Spine、Chest、UpperChest を推定し、割り当てなかった中間ボーンも骨格に保持する。
共通部分が 2 段のときは首までの長さの比から Chest の有無を近似し、3〜11 段では
Unity 6000.0 の等間隔の自作骨格で観測した位置を使う。不均等な骨格や比率の境界付近では
結果が異なる場合がある。12 段以上は自動推定の対象外で、明示マッピングは利用できる。
Hips の上に中間ノードがある場合も、親の移動・回転・一様スケールを考慮して
基準姿勢の腰の位置と向きを求める。自動割り当てでは Hips から Head への方向を
親の回転の有無で比較し、親の回転を含めた方が直立に近ければ腰の回転を維持する。
それ以外では腰で親の回転を打ち消す。前傾姿勢などでは誤判定することがある。
腕の傾きは関節間の方向から求め、上腕、前腕の順に
基準姿勢を補正する。補正量は Unity 6000.0 の自作骨格での観測に基づく近似で、
元の Transform 階層と明示された基準姿勢は変更しない。
手首直下の指は、名前と補正後の付け根の位置から片手ごとに最大 5 本まで推定する。
各指の先頭 3 関節までを対応付け、末端ノードは基準姿勢の補正に使う。
中指の付け根への方向を基準に、親指は斜めに、ほかの指は手の延長方向に補正する。
手のひらの向きや指の分岐、手首から伸びる装備用の階層によっては誤認する場合がある。
自作モデルで観測した股関節からつま先までの垂直距離の 3% を足元の余白として
腰の基準位置を補正する。Unity が自動生成した基準姿勢のルート名に付ける
`(Clone)` は比較時に取り除く。独自の命名、極端な腕の向きや
複雑な軸・スケールでは Unity と異なる場合がある。推定できない場合は Avatar を生成しない。
Prefab YAML への Humanoid Avatar の書き出しには対応していない。
Win64 Local Test では、後述の `avatar-geometry --humanoid` で
HumanDescription から AssetBundle 用の Avatar を生成できる。

**Humanoid のルートモーションを含めて再生する**

Unity Editor で、対象クリップと有効な Humanoid Avatar を持つ Animator を指定する。
`ImportPlayback` は一時的な Transform 階層で単一の AnimationClipPlayable を評価する。
各フレームで開始地点からの移動量を `humanScale` で正規化し、回転とともに
`HumanMotion.RootMotion` に記録する。身体の姿勢と筋肉値は移動後のルートを基準に保存する。

```csharp
// Editor で取り込み、必要に応じて .ulac に保存する。
var animation = Unilacrum.Editor.HumanMotionImporter.ImportPlayback(clip, animator);
scene.AddAnimation(animation);

// 実行時は再生開始時のワールド座標を一度だけ記録する。
var root = target.Roots.Single().transform;
var origin = new UnityEngine.Pose(root.position, root.rotation);
// シーク時には同じ origin を渡す。
HumanMotion.ApplyPlayback(target, targetScene.Roots.Single().Id, animation, elapsed, origin);
```

`SampleHumanRoot(seconds)` は 1 周内の移動と回転を返す。フレーム間は位置を線形補間し、
回転を球面線形補間する。`ApplyPlayback` は再生先の体格に合わせて移動量を調整し、
ループ時は負の時刻を含めて周回ごとの移動と旋回を合成する。体格の違いによって腰の位置に微差が出る。
イベントを保持し、姿勢の計測中には発火させない。IK 目標と元のカーブは生成しない。数値カーブを併せて残すには
`AnimationCurveImporter.Attach` を使う。CLI 単体での Humanoid ルート移動の推定は未対応。

**Unity Editor でインポート済みの Humanoid クリップから姿勢を取り込む**

Animation モジュールが有効なプロジェクトでは、配布パッケージの
`Unilacrum.Editor.HumanMotionImporter` を Editor スクリプトから利用できる。
FBX のサブアセットとして Unity が生成した `AnimationClip` を渡す。
元のリグやシーンを生成せず、公開 API で見える Animator カーブを直接評価する。

```csharp
// clip は対象の AnimationClip。新規のシーンに姿勢とイベントを追加する例。
var scene = new SceneDocument();
scene.AddNode("rig", "Rig");
scene.AddAnimation(Unilacrum.Editor.HumanMotionImporter.Import(clip));
ScenePackage.Write(output, scene);

// 既存の FBX 変換結果に追加する場合。対象クリップの長さを合わせておく。
var motion = Unilacrum.Editor.HumanMotionImporter.Read(clip, existing.Animations[index]);
existing.SetHumanMotion(index, motion);
```

`Import` はクリップ名、長さ、フレームレート、ループ・ルートの設定、イベントと姿勢を取り込む。
`Read` は既存クリップの時刻列に合わせ、端数のある最終フレームも含める。
指のカーブ名（例 `LeftHand.Index.1 Stretched`）は筋肉名（`Left Index 1 Stretched`）に対応付ける。
カーブのない筋肉はゼロ。部位マスクで除外されたルートや手足の IK 目標のカーブは追加しない。
姿勢サンプルでは省略された組を位置ゼロ・単位回転で表し、IK 目標が全てない場合は空配列にする。
位置と回転の 7 成分の一部だけが欠けた組はエラーになる。
既定では Unity が公開するルート Animator のカーブを `HumanMotion.SourceCurves` に残す。
キーの時刻と値、左右の接線と重み、ラップ設定を保持する。圧縮済みの場合は圧縮後のキーが対象。
`SampleHumanPose` はフレーム間で保存したカーブを評価する。浮動小数点演算や重み付き接線の
計算により Unity と微差が生じる場合がある。容量を抑えるには `preserveCurves: false` で
姿勢サンプルだけを保存し、フレーム間は位置・筋肉を線形補間、回転を球面線形補間する。
`Import` は Transform や BlendShape などの数値カーブも含む場合、クリップの全数値カーブを
`ImportedCurves` に保存する。加算参照用のプレビューも同様に扱う。ルートの Animator カーブは
同じクリップ内の `HumanMotion.SourceCurves` とキーを共有する。同名でも別のカーブを
割り当てた場合は独立して保存する。`preserveCurves: false` では
どちらのカーブも保存しない。
`Read` は姿勢データだけを返す。メッシュや階層を含む既存の FBX 変換結果に
`SetHumanMotion` で姿勢を追加し、全数値カーブも必要な場合は `AnimationCurveImporter.Attach` を使う。

**FBX のローカル Transform を Humanoid アニメーションに変換する**

`model-to-scene --backend ufbx` と `UfbxBackend.Import` は、Humanoid のボーン対応と
基準姿勢を解決できる場合に、Transform アニメーションから `SceneAnimation.HumanMotion`
を生成する。Unity のインストールは不要。元のローカル Transform と姿勢サンプルを両方
`.ulac` に保存する。長さゼロの切り出しには全身の姿勢を追加しない。

```csharp
var model = new UfbxBackend().Import("Motion.fbx");
var clip = model.Animations.First(a => a.HumanMotion != null);
var pose = clip.SampleHumanPose(clip.Duration / 2);
var muscles = clip.HumanMotion.MuscleNames.Zip(pose.Muscles);
```

[変換処理](src/Unilacrum.Prefabs/FbxHumanMotion.cs) は Avatar の生成と同じ基準姿勢、
関節軸、可動域、身体各部の質量を使う。体の位置は基準姿勢の重心の高さで正規化し、
手首と足裏の IK 目標は体を基準に表す。筋肉名は `HumanTrait.MuscleName` の順で 95 個。
未割り当ての筋肉はゼロ、可動域を超えた値もそのまま保持する。
フレーム間の評価にはサンプルを補間する。肘・膝の曲げ面や手足のひねりは近似で、
ボーンの移動自由度（TDoF）カーブと再生時のルート変位の推定には対応していない。

AnimatorController から参照する場合は、体の位置と回転 7 本、IK 28 本、筋肉 95 本のうち、
マスクで有効なものを Animator のカーブに変換する。再生先のボーン名や階層は元のモデルと
異なってよい。Transform マスクで明示した装飾品の動きと BlendShape は個別に保持する。

**Humanoid の姿勢を体格の異なるリグに適用する**

Unity ラッパーで `HumanPoseHandler` を使ってローカル Transform から姿勢を再計算することもできる。
変換済みの `HumanMotion` をそのまま使う場合は、次の例の `Capture` と `SetHumanMotion` を省略できる。

```csharp
// scene と targetScene はそれぞれ Humanoid Avatar を持つ単一ルートの SceneDocument。
using (var source = UnityScene.Export(scene))
{
    var root = scene.Roots.Single().Id;
    var motion = HumanMotion.Capture(source, root, scene.Animations[0]);
    scene.SetHumanMotion(0, motion);
}
ScenePackage.Write(output, scene);
using var target = UnityScene.Export(targetScene);
HumanMotion.Apply(target, targetScene.Roots.Single().Id, scene.Animations[0], 0.5);
```

`Capture` はクリップの各フレームでボーンの姿勢を評価し、終了時に元の Transform を復元する。
`SetHumanMotion` は指定したクリップを置き換え、元のローカルカーブも保持する。
`Apply` は保存した名前を対象の筋肉に対応付け、対象 Avatar の体格と関節制限を使う。
省略された筋肉の入力はゼロ。手足の IK は自動適用しない。

`Capture` は Animator のアニメーションストリームから手首・足首の軸を求める。
ストリームを開けない場合は `includeGoals: false` を指定すると体と筋肉だけを保存できる。
`pose.GetGoal(HumanGoal.LeftFoot)` は体を基準にした位置と回転を返す。位置は
`humanScale` で正規化されている。ワールド座標の Animator IK 目標に変換するには
`HumanMotion.GetIKGoal(pose, HumanGoal.LeftFoot, animator.humanScale)` を使う。
体の位置と向きは保存時の値を使うため、再生先でルートを移動した場合はその分の変換が必要になる。

検証では自作 FBX の上半身、脚、手首・足首の動きと初期角度を変え、
Unity が生成した RootT・RootQ、筋肉、手足の位置・回転カーブを各フレームで照合する。
体と筋肉を脚の長い Avatar に適用した姿勢も比較する。足接地の補正や Animator 全体の再生結果は対象外。

Humanoid で外部 Avatar を指定した場合（`avatarSetup: 2`）は、
`SceneNode.HumanoidAvatarSource` に GUID・fileID・type を保持する。
対象の `.meta` にボーン対応と基準姿勢が揃っていれば、
`CopiedHumanDescription` に関節制限や伸縮などの設定も保存する。
参照先のファイルは開かず、復元先に Avatar や Animator を追加しない。
参照だけの場合も `.ulac` には保存できるが、骨格情報を省略した自作 `.meta` は
Unity 6000.0 でリグエラーになった。ufbx での姿勢変換には、コピーされたボーン対応と
基準姿勢を FBX 内の階層で解決できる必要がある。

Generic リグでモデルから Avatar を生成する指定
（`animationType: 2`、`avatarSetup: 1`）の場合、クリップの取り込み設定とは独立に
ルートの `SceneNode.GenericAvatar` に名前、`humanDescription.rootMotionBoneName`、
Animator のカリング設定を記録する。Assimp では静的モデルが対象。
`UnityScene.Export` は Animation モジュールの `AvatarBuilder.BuildGenericAvatar` を使い、
復元した階層から Avatar を生成して Animator に設定する。ルートモーション用のボーン名が
ある場合は `applyRootMotion` を有効にする。生成した Avatar は ExportResult が破棄する。
Prefab YAML と独自 AssetBundle への Generic Avatar 出力は未対応でエラーになる。

Generic または Humanoid のローカル Avatar で `animations.optimizeGameObjects: 1` が指定されると、
`SceneNode.OptimizedHierarchyPaths` に `extraExposedTransformPaths` が入る。
空のリストは追加公開なしで最適化し、`null` は元の階層を維持する。シーンデータには最適化前の骨格も残る。
公開パスは入力のまま保存し、復元時は末尾の名前を大文字・小文字を区別して照合する。
同名のボーンが複数ある場合の選択は一致を保証しない。

- `UnityScene.Export` は Avatar の生成後に `AnimatorUtility.OptimizeTransformHierarchy` を実行する。
  `IdMap` からは最適化で消えたオブジェクトを除く。公開 API で構築したメッシュの変形に必要なボーンは
  明示的な参照を維持するため、元の FBX より多くの Transform が残る場合がある。
- ボーン編集や `SampleAnimation`、`SamplePlayback` によるローカル座標の直接操作には、
  階層を省略しない `UnityScene.ExportExpanded(scene)` を使う。
- Unity Editor で最適化済みの FBX から骨の対応を取得する場合は、モデルを複製し、
  複製に `AnimatorUtility.DeoptimizeTransformHierarchy` を適用してから `CaptureMesh` と
  `CaptureDeformation` を呼ぶ。取得後は複製を破棄する。

Generic の外部 Avatar 指定（`avatarSetup: 2`）では、`.meta` の
`lastHumanDescriptionAvatarSource` の GUID・fileID・type を
`SceneNode.GenericAvatarSource` に保持する。これはインポート時の依存関係で、
Unity 6000.0 の自作 FBX と同様に復元先に Avatar や Animator を追加しない。
参照先 FBX の読み込みや、その骨格に基づくアニメーションの再計算は行わない。
この参照は `.ulac` に保存し、Prefab YAML や AssetBundle には出力しない。

ufbx は .meta の `animations.importConstraints: 1` が指定されたとき、
FBX の位置・回転・スケール・親・エイム制約を `SceneNode.Constraints` に取り込む。
`importAnimation: 0` でも制約の設定は取り込む。各制約は有効状態、重み、対象軸、初期値、
オフセット、順序付きの参照先ノード ID と個別の重みを保持する。
`UnityScene.Export` は全ノード作成後に PositionConstraint、RotationConstraint、ScaleConstraint を復元する。
ParentConstraint は位置と回転の対象軸と初期値を別々に持ち、参照先ごとに位置と回転のオフセットを保存する。
AimConstraint は照準方向、上方向、ワールド空間の上方向とその決定方法、参照ノードを保持する。
制約全体と参照先ごとの重み、位置・回転・スケールのオフセット、エイム制約の照準方向・上方向・
ワールド空間の上方向は `PropertyTrack` でアニメーションを保持する。`ConstraintIndex` はノード内の制約、
`SourceIndex` はその制約の参照先を指定する。該当しないインデックスは −1。
親制約の回転オフセットはアニメーション時にラジアンから度に変換し、変換後の角度を補間する。
独自 Bundle 出力はアニメーションを含まない制約設定とノード参照に対応する。制約付きモデルの YAML 出力は未対応。

ufbx は静的なカメラを `SceneNode.Camera` に取り込み、`UnityScene.Export` で復元する。
透視・平行投影、クリップ面、垂直画角、平行投影サイズ、物理カメラの有効状態、
焦点距離、センサー寸法、レンズシフト、フォーカス距離、ゲートフィットを保持する。
焦点距離指定のカメラでは `importPhysicalCameras: 0` で物理カメラを無効にしても
レンズ情報を保持する。平行投影サイズは FBX のカメラ位置と注視点の距離と画角から求める。
クリップ面の距離が負の場合、近面は 0.3、遠面は 1000 を初期値とする。
モデルの縮尺を適用後、透視投影の近面は 0.01 以上、両面の間隔は 0.01 以上、
フォーカス距離は 0.1 以上に補正する。垂直画角は 0.00001〜179 度に収める。
平行投影サイズは画角の補正前に計算し、負の値も保持する。
非物理カメラでは焦点距離が 0 以下でも元の値を保持する。
ローカル回転には Y 軸の −90 度回転を合成する。独自 Bundle は静的な Camera を出力する。
カメラの `LookAtProperty` は `SceneNode.LookAt` に注視先のノード ID を保持し、
`UnityScene.Export` で単一ソース、重み 1 の `LookAtConstraint` に復元する。
`UpVectorProperty` がある場合は上方向を決めるノード ID、ない場合は初期ロール角を保存する。
ロール角のアニメーションは `AnimatedProperty.LookAtRoll` に取り込む。
独自 Bundle 出力は `SceneLookAt` から注視対象、上方向の参照、ロール角を復元する。カメラまたは注視制約を含むシーンの YAML 出力は未対応。

ufbx は静的なライトを `SceneNode.Light` に取り込み、`UnityScene.Export` で復元する。
Unity 6000.0 との比較に基づき、FBX の Point、Directional、Spot、Area、Volume を
それぞれ Point、Directional、Spot、Rectangle、Directional に変換する。
RGB、強度、範囲、外側の照射角、ハードシャドウの有無を保持し、ローカル回転に X 軸の
90 度回転を合成する。カメラとライトはノードの `DefaultAttributeIndex` が指す属性を使う。
番号はメッシュを含む属性の接続順で 0 から数える。既定の属性がメッシュならその形状を使い、
それ以外の場合は最初に接続されたメッシュを使う。ライトやカメラとメッシュは共存できる。
Assimp の静的 FBX 取り込みでは、マテリアル別に分割された同名のメッシュをまとめて扱うため、
同名の別形状を区別できない。異なる形状に同名を使う場合は ufbx を利用する。
番号が未指定、負、範囲外の場合はカメラやライトを付けず、元の回転を保つ。
アニメーションのプロパティも選択した属性から読み取り、非選択の属性にしかキーがない場合は
クリップを作成しない。
静的なライトでは負の強度は 0、範囲が 0 以下なら 10 とする。`OuterAngle` の省略時は 45 度、
0 以下なら 30 度、正なら 1〜179 度に制限する。自作 FBX での Unity の取り込み結果に合わせ、
`SceneLight.InnerSpotAngle` は 21.80208 度と外角の小さい方を使う。
`InnerAngle` を直接反映する処理と面光源の寸法指定には未対応。
独自 Bundle は静的な Light を出力する。ライト付きシーンの YAML 出力はエラーにする。

Assimp と ufbx は、ModelImporter の `meshes` で `importCameras: 0` または
`importLights: 0` を指定すると、該当するコンポーネントを省いてノードと階層を保持する。
Assimp は取り込みが有効なカメラやライトを含む入力をエラーにする。

### 静的 FBX からメッシュと色を .ulac に取り込む（実験版）

```sh
dotnet run -c Release --project src/Unilacrum.Cli -- fbx-to-scene Model.fbx Model.ulac
dotnet run -c Release --project src/Unilacrum.Cli -- scene-to-yaml Model.ulac Model.prefab
```

C# では `Unilacrum.Prefabs.FbxModel.ImportStatic("Model.fbx")` が SceneDocument を返す。
Unity 未導入の環境でも使える。入力は静的モデル。隣に .meta があれば
globalScale、useFileScale、preserveHierarchy、sortHierarchyByName、法線・接線の無効化設定を参照する。
FBX の同名ノードは既定で兄弟ごとに解決し、既存の名前を避けて末尾の重複から連番を付ける。
.meta の nodeNameCollisionStrategy が 0 の場合は階層全体で名前を区別する。
sortHierarchyByName が有効な場合、連番を付けた後に Z2、Z10 のような自然順に並べる。
変換後の .ulac は元の FBX を参照せず、Prefab 出力時に .asset と .mat を生成する。

Assimp と ufbx は FBX の CoordAxis、UpAxis、FrontAxis と各符号を読み、
既定では最上位モデルの位置と回転を Unity の座標系に変換する。複数ルートを束ねる親には
変換を適用しない。子のローカル変換やメッシュには従来の X 反転と単位変換を使う。
ufbx はアニメーションの最上位ノードにも同じ軸変換を適用する。

`meshes.addColliders: 1` の場合、Assimp と ufbx は静的メッシュの
`SceneNode.MeshCollider` を有効にする。複数マテリアルでも MeshFilter と同じ
メッシュを参照する MeshCollider を 1 個だけ生成する。ufbx はボーンのない
BlendShape 付きメッシュにも追加し、変形前のメッシュを参照する。ボーン付きの
SkinnedMeshRenderer と別の MeshFilter が同じノードにある場合は MeshFilter 側にのみ追加する。
Unity での復元には Physics モジュールが必要。Prefab YAML の往復では fileID を保持する。
独自の AssetBundle でも同じメッシュ参照を保持する。衝突判定用の
事前計算データは含めず、Unity がインスタンス生成時に利用できる頂点とインデックスを保持する。

`meshes.bakeAxisConversion: 1` を指定した場合は、各ノードの位置・回転・スケールと
頂点・法線・接線に軸変換を焼き込み、必要に応じて三角形の頂点順と接線の符号を反転する。
ufbx はバインドポーズ、BlendShape の差分、アニメーションの各姿勢も同じ座標系に変換する。
`checks/test-fbx.sh` は両設定で軸順と符号の全 48 通りと複数ルートを比較する。
ufbx では Z-up のスキン付きアニメーションも再生し、変形後の頂点をワールド座標で照合する。

| Unity の取り込み結果 | 抽象表現での扱い |
| --- | --- |
| 階層・名前・ローカル変換 | SceneNode に収録。軸と単位を変換する |
| 三角形・頂点位置 | SceneMesh に収録。既定では X 軸の反転と同時に面の頂点順を反転する |
| 法線・接線・頂点色・UV0〜7 | Normals、Tangents、Colors、GetUVs(channel)。接線の W は従法線の向き |
| 複数のサブメッシュ | SubMeshIndexCounts にインデックス数、MaterialIds に対応するマテリアルを順に収録 |
| 単色マテリアル | SceneMaterial.BaseColor に不透明な拡散色を収録。既定色は白、YAML 出力は Unlit/Color |
| 元の FBX の Mesh と外部 .mat の参照 | 下記の flatten-prefab 経路で GUID・fileID を維持する |
| 3次元 UV、テクスチャ、スキン、BlendShape、アニメーション | 静的取り込みの対象外 |
| Shader 固有の設定、物理ベースの材質、インポーター全設定 | 復元しない |

不足する法線は面から、接線は UV と法線から補う。UV がない場合は法線に直交する方向を使う。
複雑な面の分割、法線の平滑化、ピボット、接線生成が Unity と常に一致する保証はない。
`bash checks/test-fbx.sh` は自作の ASCII・バイナリ FBX と色付き三角形、2マテリアル・8 UV セットのモデルで、Unity が直接インポートした
モデルと .ulac 経由で生成した Prefab の階層、変換、面の向き、頂点属性、拡散色を比較する。
独自 AssetBundle 出力では静的メッシュと、ボーンまたは BlendShape を持つメッシュを扱える。制約は下記の Phase 7・8 を参照。

### FBX と Variant を通常 Prefab に展開する（実験版）

`Unilacrum.Prefabs` は .NET 10 と AssimpNetter を使う。変換時に Unity のインストールや事前の ID 対応表は不要。入力の FBX と Prefab には対応する `.meta` が必要。

```sh
dotnet run -c Release --project src/Unilacrum.Cli -- fbx-ids /path/to/MyGame/Assets/Model.fbx
dotnet run -c Release --project src/Unilacrum.Cli -- flatten-prefab /path/to/MyGame Assets/Container.prefab /path/to/MyGame/Assets/Flat.prefab
```

C# では `new PrefabResolver(projectPath).Flatten("Assets/Container.prefab")` で `UnityYamlFile` を取得する。Assets と Packages の実ファイルを索引化し、リンクは辿らない。元の Prefab を再帰的に展開し、配置ごとに ID とローカル参照を変換する。CLI は新規の .prefab だけを作成する。メッシュは元の FBX、外部マテリアルは元の .mat を参照し続けるので、参照先と .meta を残す。Unity では出力ファイル名がルート名になる。

- Unity 6000.0.67f1 の `fileIdsGeneration: 2` で観測した規則を使用。GameObject は `Type:GameObject->//RootNode/root/Arm0`、Transform は `Type:Transform->//RootNode/root/Arm/Transform0`、Mesh は `Type:Mesh->Body0` のような文字列を UTF-8 で XXH64（seed 0）に渡し、符号付き 64 bit で扱う。配置ごとの ID は `(sourceId ^ instanceId) & long.MaxValue`。他のバージョンや設定での互換性は未確認。
- 対象は静的モデル、既定マテリアル、通常の Transform。スカラーと既存配列の要素、外部参照の設定・置換・解除に対応。スキニング、アニメーション、FBX 固有のマテリアル、コンポーネントや子の追加・削除、配列サイズ変更は対象外。依存先の欠落・重複・循環や未対応の変更を検出すると停止する。軸変換、ピボット、描画設定を含む全インポート結果の一致は保証しない。
- `bash checks/test-fbx.sh` は一時プロジェクトに自作 ASCII・バイナリ FBX を生成し、Unity の公開 API で観測した fileID と照合する。バイナリ FBX から作った 2 段の Variant を同じ親に 2 回配置し、片方だけマテリアルを変更する。展開結果を Unity に再インポートし、通常 Prefab であること、階層、順序、型、ID、ローカル変換、メッシュとマテリアル参照を比較する。既定の Editor は Linux の `~/Unity/Hub/Editor/6000.0.67f1/Editor`。別の環境では `UnityData` に Editor/Data のパスを指定する。

### アバターの YAML インポートキャッシュ

`Unilacrum.Prefabs` の `AvatarPrefab.Import` は既定でアバターの YAML 読み込み結果を保存する。
[YamlAssetCache](src/Unilacrum.Prefabs/YamlAssetCache.cs) は原本の SHA-256 と実装のバージョンを照合し、
読み込みごとに独立したデータを返す。通常の `UnityYamlFile.Read` や YAML 原文の往復処理には影響しない。

| ディレクトリ | 保存する内容 |
| --- | --- |
| `documents` | コントローラー、クリップ、マテリアルなどの解析済み YAML 文書。原文のバイト列と位置情報は含まない |
| `prefabs` | 外部の Prefab や FBX を展開する前の Manifest と Scene |
| `clips` | `.anim` の AnimationClip スナップショット。fileID も照合する |

コントローラーから到達する独立したファイルを並列に読み、登録と参照解決は元の順序で行う。
クリップの登録キーとプロジェクト内のパスは毎回設定する。マテリアルは元の参照順で解決し、並べ替え後のトラックに割り当てる。
スクリプトの解決結果と加算参照ポーズの参照先クリップの内容を照合し、変更時には YAML の解析結果から再変換する。

Linux では `$XDG_CACHE_HOME/Unilacrum/yaml/v1`（未設定・相対パスなら `~/.cache/Unilacrum/yaml/v1`）、
macOS では `~/Library/Caches/Unilacrum/yaml/v1`、Windows では `%LOCALAPPDATA%\Unilacrum\yaml\v1` を使う。
キャッシュには入力アセット由来のデータが含まれる。共有や配布には注意する。
`ULAC_YAML_CACHE=0` で読み書きを無効化できる。自動削除は行わない。ビルド停止中に削除すれば次回再生成する。

### Prefab のインポーターを登録する

`Unilacrum.Importers` の [IPrefabImporter](src/Unilacrum.Importers/IPrefabImporter.cs) を実装し、信頼できるインスタンスを `PrefabResolver` に渡す。プロジェクトからコードや DLL を自動ロードする機能はない。拡張子はドットを含めて指定し、大文字小文字を区別しない。`.prefab` と `.fbx` は組み込み専用。登録した形式は PrefabInstance の参照先として展開する。同一の `Flatten` 呼び出しでは同じ原本を一度だけ読み、各配置のコピーに上書きを適用する。

```csharp
using Unilacrum;
using Unilacrum.Importers;
using Unilacrum.Prefabs;
using Unilacrum.Yaml;

var resolver = new PrefabResolver(projectPath, new LayersImporter());
var scene = SceneYaml.Import(resolver.Flatten("Assets/Container.prefab")).Document;

sealed class LayersImporter : IPrefabImporter
{
    public IReadOnlyCollection<string> Extensions => new[] { ".layers" };

    public void Import(PrefabImportContext context, Stream destination)
    {
        var template = new SceneDocument { AssetGuid = context.AssetGuid };
        var ids = context.AddRoot("Canvas", "Paint");
        template.AddNode(ids.SceneId, "Paint");
        foreach (string name in File.ReadLines(context.SourcePath))
            template.AddNode(ids.AddChild(name).SceneId, name, ids.SceneId);
        ScenePackage.Write(destination, template, ScenePackage.AvatarSceneLimit);
    }
}
```

入力パスは絶対パス。出力は元の GUID を保持したルート 1 個の展開済み `.ulac` で、ストリームは呼び出し元が閉じる。サブアセットは元の GUID と fileID の外部参照で表す。直接インポートする場合は `new PrefabImporters(importer).Import(sourcePath, assetGuid)` で SceneDocument を取得できる。

ScriptedImporter の階層には原本ごとの [PrefabImportContext](src/Unilacrum.Importers/PrefabImportContext.cs) を使う。`AddRoot` に `AddObjectToAsset` の識別子とルート名を渡し、子は `AddChild`、通常のコンポーネントは `AddComponent`、MonoBehaviour は完全修飾型名で `AddBehaviour` を呼ぶ。ScriptableObject は `AddScriptableObject` に登録時の識別子を渡す。重複は同じ型とキーの出現順で区別するため、原本の順序を保つ。ハッシュ化と配置先での ID 変換は FBX と共通で、モデル専用の階層キーは `ModelIds` が扱う。独自の ID テーブルを使う形式では実装側で明示 ID を指定できる。

FBX では [FbxObjectIds.Read(modelPath)](src/Unilacrum.Prefabs/FbxObjectIds.cs) が `.meta` の `internalIDToNameTable`、`fileIDToRecycleName`、アニメーションクリップの `internalID` の順に保存済みの参照を調べる。保存済みの ID がない GameObject や Transform は `//RootNode/root` を基準にしたパスから生成する。メッシュは名前、クリップは名前と同名クリップの出現順を使う。

`ModelImporter` のある FBX では、クリップが 1 つだけでも保存済み ID または生成した ID と照合する。単体の `.anim` と同じ `7400000` を使えるのは、その ID がクリップに割り当てられている場合に限る。GUID だけの簡易メタデータでは従来どおり、単一クリップに限って `7400000` でも参照できる。

### GameObject の属性

`SceneNode` で次の属性を読み書きできる。YAML や旧バージョンの .ulac に項目がなければ既定値を使う。

| C# | Unity YAML | 既定値 | 意味 |
| --- | --- | --- | --- |
| Active | m_IsActive | true | 親の状態に依存しない activeSelf |
| Tag | m_TagString | Untagged | タグ名。Unity で使用するカスタムタグは移行先プロジェクトにも登録する |
| Layer | m_Layer | 0 | 0〜31 のレイヤー番号 |
| StaticFlags | m_StaticEditorFlags | 0 | uint の全32ビット。符号付きで表記されたマスクも読める |

```csharp
var node = scene.AddNode("sign", "Sign");
node.Active = false;
node.Tag = "Player";
node.Layer = 5;
node.StaticFlags = 6u;
var prefab = SceneYaml.Export(scene, "Sign.prefab");
```

YAML 経由では全属性を Unity なしで往復できる。Unity ラッパーの [GameObject.isStatic](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/GameObject-isStatic.html) からは個々のビットを区別できない。Editor 上で直接 GameObject を変換するときは、呼び出し側の Editor 専用コードから [GameObjectUtility](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/GameObjectUtility.GetStaticEditorFlags.html) の読み書きを渡せる。

```csharp
var captured = UnityScene.Import(roots, LossPolicy.Strict, null,
    obj => unchecked((uint)UnityEditor.GameObjectUtility.GetStaticEditorFlags(obj)));
using var placed = UnityScene.Export(captured.Document, parent, null,
    (obj, mask) => UnityEditor.GameObjectUtility.SetStaticEditorFlags(
        obj, unchecked((UnityEditor.StaticEditorFlags)mask)));
```

読み書き処理を渡さない場合、非ゼロの StaticFlags を持つ対象は Strict 取込と直接生成で拒否する。AllowLoss 取込では省略を診断に記録する。共通ライブラリと Unity Runtime に UnityEditor への参照はない。

### 未知のコンポーネントを扱う

`SceneYaml.Import` は GameObject の m_Component に接続された未知の型を既定で `SceneNode.Components` に格納する。スクリプトや DLL のロードは不要。型名、ClassID、符号付き fileID、プロパティの順序、重複キー、配列、タグ、スカラー値、参照を保持する。Transform と型付きの描画要素は従来のプロパティに格納し、元の並びを `SourceComponentOrder` に残す。新規コンポーネントは末尾に追加する。

```csharp
using Unilacrum;
using Unilacrum.Yaml;
using static Unilacrum.ComponentValue;

var scene = new SceneDocument();
var node = scene.AddNode("root", "Probe");
var script = node.AddComponent(114, -5, "MonoBehaviour",
    ("m_Script", Reference(11500000, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")),
    ("m_Enabled", Text("1")),
    ("label", Text("光")),
    ("samples", Sequence(Text("1"), Text("2"))));

script.Properties["samples"][1].Scalar = "42";
var files = SceneYaml.Export(scene, "Probe.prefab");
var restored = SceneYaml.Import(files[0].Content!).Document;
var guid = restored.Nodes[0].Components[0].ScriptReference!["guid"].Scalar;
```

- 例の GUID は出力先プロジェクトのスクリプトに合わせる。汎用プロパティの外部参照は元の GUID と fileID を維持する。参照先アセットの複製や、別 GUID への自動付け替えは行わない。実際に Unity で読み込むには対応するスクリプトと依存アセットが必要。
- `ComponentValue.Mapping` で入れ子のフィールド、`Reference(fileId)` でローカル参照を作れる。重複キーは `Values(name)` で列挙する。`ToDocument()` は独立した protobuf 文書を返す。追加時に m_GameObject は自動で設定され、外部 ID のノードでは出力時に実際の所有者 ID が入る。重複 ID や矛盾する所有者は検証時に拒否する。
- 交換用 .ulac はフィールドの構造を保持する。コメントや表記を含む原文の保存には下記の .pb 変換を使う。Unity Runtime の `UnityScene.Export` は直接配置に対応しない汎用コンポーネントを含むシーンを生成前に拒否する。ファイル経由では `SceneYaml.Export` を使う。
- `bash checks/test-scene-yaml.sh` で、Unity が作成した Prefab の自作スクリプト2件を .ulac 経由で .unity に変換し、Unity で相互参照や配列の値を検証できる。

## Unity YAML ⇄ Protobuf

Unity を起動せずに .NET 10 SDK で 1 ファイルずつ変換できる。入力は UTF-8 のテキスト形式、出力は新規ファイルに限定する。元の GUID を移行する場合は対応する .meta も同じ手順で変換する。

```sh
dotnet run --project src/Unilacrum.Cli -- yaml-to-pb Color.mat Color.pb
dotnet run --project src/Unilacrum.Cli -- pb-to-yaml Color.pb Restored.mat
```

- 通常は構文木、UTF-8 原文、原文の SHA-256 を収録する。未編集の復元では改行、BOM、コメント、未知フィールド、末尾の空白も維持する。ハッシュは原文の破損検出用で、構文木の編集は許容する。
- `yaml-to-pb Color.mat Color.tree.pb --structured` は構文木だけを収録する。復元コマンドは共通。原文がない場合や構造を変更した場合は再生成するため、コメントや空白、引用形式の一致は保証しない。
- [.proto 定義](schemas/yaml.proto) の YamlFile v1.0 は汎用の YAML 文書を表す。既存のシーン交換用 .ulac とは独立しており、GameObject などの型解釈は不要。複数文書、Unity の classID・fileID・stripped、重複キー、フロー形式、スカラーの値とスタイルを保持する。Nodes は先行順で、Mapping はキーと値の組数、Sequence は要素数を示す。原文を含めるときは各ノードに UTF-8 バイト範囲が付く。

### C# からの利用

```csharp
using Unilacrum.Yaml;

// Stream は呼び出し側で管理する。
YamlProtobuf.Encode(yamlInput, protobufOutput, includeSource: true);
YamlProtobuf.Decode(protobufInput, yamlOutput);
```

生成されたメッセージを編集する場合は、次のように構文木から YAML を取り出せる。

```csharp
using System.Linq;
using Unilacrum.Yaml;

var file = UnityYamlFile.Parse("--- !u!21 &2100000\nMaterial:\n  m_Name: Red # name\n");
var message = YamlProtobuf.ToMessage(file);
var nodes = message.Documents[0].Nodes;
nodes.Single(n => n.Scalar == "Red").Scalar = "Blue";
var edited = YamlProtobuf.FromMessage(message);
Console.WriteLine(edited.Source);
```

原文付きの単純なスカラー編集では、原文を再解析して対象の字句だけを置換する。ブロックスカラー、タグ付きの値、空欄などは文書全体の再生成に切り替える。生成した YAML は再解析し、文書ヘッダー、ノード構造と値を検証する。編集後の原文とバイト範囲を更新したメッセージは `YamlProtobuf.ToMessage(edited)` で作成できる。処理はファイル全体をメモリに保持する。

## Unity YAML と GUID・fileID の参照管理

[Unilacrum.Yaml](src/Unilacrum.Yaml) は .NET Standard 2.1 の解析・変換ライブラリ。Unity の起動やスクリプト実行を伴わず、プロジェクトの Assets 以下を検査できる。

```sh
dotnet run -c Release --project checks/YamlReport -- /path/to/MyGame /tmp/refs.json
```

出力先は新規ファイルを指定する。JSON の Assets に GUID・文書一覧、References に参照元ファイル・行・プロパティパス・対象・状態、Diagnostics に解析エラーや重複 GUID などを記録する。64 ビットの fileID は JSON では精度を保つため十進文字列にする。終了コード 1 は診断または未解決・不正な参照候補がある場合。プロジェクト外の Packages 参照も MissingGuid になり得る。

```csharp
using Unilacrum.Yaml;

var index = UnityProject.Scan(projectPath);
foreach (var r in index.References)
    Console.WriteLine($"{r.Source.Path} {r.PropertyPath} → {r.Target?.Path} {r.FileId} ({r.Status})");

// 指定した Material オブジェクトをどこから使っているかを調べる。
var uses = index.Incoming("Assets/Color.mat", 2100000L);
```

単一ファイルは UnityYamlFile.Read(stream) または Parse(text) で読み込む。Documents から classID、符号付き fileID、stripped、Root を取得できる。構文木は順序と重複キーを維持する。原文は Source、字句は Raw(node)、UTF-8 のバイト範囲は Utf8Range(node) で取得する。範囲は先頭の BOM を含む原文に対して計算する。一般 YAML のアンカーとエイリアス、128 階層を超える入れ子には未対応。

| 状態 | 判定 |
| --- | --- |
| Resolved | 対象ファイルの文書まで特定。GUID 省略または全ゼロは同一アセット内で検索 |
| Null | fileID が 0 |
| BuiltIn | テストで確認した Unity の組み込み GUID 2 種。内部オブジェクトは未検査 |
| AssetOnly | .meta でアセットを特定したが、FBX など文書表がなく内部 ID は未検証 |
| MissingGuid / AmbiguousGuid | GUID に一致するアセットがない、または複数存在 |
| MissingFileId | 対象の文書表に該当 ID がない |
| Invalid | ID の形式やキーの重複などが不正 |

対象は .unity、.prefab、.mat、テキスト版 .asset などと .meta。fileID を持ち、他のキーが guid と type に限られるマッピングを参照候補として扱う。参照スキャンの範囲には独自型との完全な識別やインポート時に生成される ID の検証は含まない。スキャンは構文木と原文をメモリに保持する。

## 実装状況と動かし方

最初の実装は名前、親子関係、兄弟順、ローカル位置・回転・スケールの交換と、三角形メッシュ・単色マテリアルの Unity への出力に対応する。共通モデルとパッケージ処理は現在 1 つの .NET Standard 2.1 ライブラリに収録。Unity 側は任意の別 DLL で、UnityEditor 参照はない。YAML と Protobuf の相互変換・参照管理は独立ライブラリで提供する。テスト用のプロジェクト復元は構造比較を目的とする。プロジェクト単位の完全な原本保管、FBX 内部の変換は今後の設計案。

.NET 10 SDK でリポジトリ直下から実行する。サンプルは新規ファイルにだけ書き込む。引数を省くとメモリ内で往復する。

```sh
git submodule update --init -- native/assimp
bash native/build-assimp.sh
dotnet test
dotnet run --project samples -- room.ulac
```

[Unity 6000.0.67f1](https://unity.com/releases/editor/whats-new/6000.0.67f1) を参照版とする。Linux の Unity Hub 標準配置を想定した任意の検証手順は次の通り。

```sh
dotnet build unity -c Release
bash samples/check-mono.sh
```

別の版では UnityVersion 環境変数を指定する。配置が異なる場合はビルド時に `-p:UnityManaged=.../Data/Managed/UnityEngine`、検証スクリプトには UnityData 環境変数で Editor/Data を指定する。スクリプトはビルド先の依存 DLL と Unity 付属 Mono を使用し、シーンデータの往復を検査する。GameObject 操作は Play Mode での検証が別途必要。

### UPM・VPM パッケージを生成する

.NET 10 SDK と参照用の Unity を用意する。標準配置以外では UnityManaged 環境変数に Unity の `Data/Managed/UnityEngine` ディレクトリを指定する。

```sh
dotnet run --project packaging -c Release
```

[package.json](packaging/package.json) の名前とバージョンを使用し、既定では `dist/` に出力する。出力先は環境変数 UNILACRUM_DIST で変更できる。

| 出力 | 導入方法 |
| --- | --- |
| `io.github.reinas-64892.unilacrum-0.1.0.tgz` | Unity Package Manager の Install package from tarball で選択 |
| `io.github.reinas-64892.unilacrum-0.1.0.zip` | VPM 配布用。直下に package.json を含む |

**同一プロジェクトでは導入方法を一つだけ選ぶ。** 手動導入した DLL や UnilacrumLoader.cs との重複に注意する。Unilacrum.Exchange、Unity ラッパー、Google.Protobuf、System.Runtime.CompilerServices.Unsafe、ローダーを同梱する。Unity の DLL は同梱しない。VPM は配布手段であり、VRChat の Udon での実行には対応していない。

### ALCOM の User Packages に追加する

1. ZIP を保管用のフォルダーに展開する。
2. ALCOM の User Packages で追加を選び、`package.json` が直下にある展開先フォルダーを指定する。
3. 対象プロジェクトのパッケージ管理画面から Unilacrum を追加する。登録後も展開先は残しておく。

パッケージ生成は ZIP と UPM 用の .tgz の出力まで。サーバーやリポジトリ登録は不要。

`bash checks/check-packages.sh` は Python 3、vrc-get、Unity を使い、アーカイブの内容、UPM とローカル User Package からの導入、ローダーと形状の動作を検証する。テスト用の登録は一時環境に限定する。

### Unity に四面体を表示する

1. 上のコマンドで [外部 C# サンプル](samples/Exchange.cs) を実行する。
2. UPM または VPM でパッケージを導入する。
3. 生成したファイルを `room.ulac.bytes` という名前で Assets に置く。原点の空の GameObject に UnilacrumLoader を追加し、Package 欄にその TextAsset を割り当てる。
4. カメラを (0, 0, -8)、回転を (0, 0, 0) にして再生する。原点の左右に同じメッシュと色を使う四面体が 1 個ずつ配置される。

Built-in では不透明色に Unlit/Color、光沢付き・透過色・発光色に Standard、URP では Universal Render Pipeline/Unlit を自動検索する。ビルド時のシェーダー除去を避けるには Solid Color Shader 欄に対応するシェーダーを明示する。色の設定先は `_BaseColor` または `_Color`。生成物を取り除くときは ExportResult.Dispose() をメインスレッドで呼ぶ。ローダーは破棄時に自動で呼び出す。

```csharp
var scene = new SceneDocument();
var node = scene.AddNode("face", "Triangle");
node.MeshId = scene.AddMesh("tri",
    new[] { Vector3.Zero, Vector3.UnitY, Vector3.UnitX },
    new[] { 0, 1, 2 }).Id;
node.MaterialId = scene.AddMaterial("red", new Vector3(1, 0, 0)).Id;
ScenePackage.Write(outputStream, scene);
```

頂点は System.Numerics.Vector3、三角形のインデックスは表から見て時計回り、色は有限かつ非負の不透明 RGB。法線は Unity 側で再計算する。埋め込み形式では 1 ノードに 1 組のメッシュとマテリアルを指定する。テクスチャや複数サブメッシュの埋め込み、Unity からのメッシュ・マテリアルの逆変換は未対応。UnityScene.Import の Strict はこれらのコンポーネントを拒否し、AllowLoss は診断付きで省略する。

`bash checks/check-unity.sh` で一時プロジェクトを作り、外部アプリから Unity までをバッチ検証できる。Linux では Unity の起動に必要な共有ライブラリ（libxml2.so.2 等）が必要。テストはシーン上の形状、面の向き、色、配置、共有参照、破棄を確認する。画面描画は行わない。

### SerializedObject の補足データ

`SceneNode.AddSnapshot` で、通常のシーン項目に収まらないデータを名前付きの
`ObjectSnapshot` として保存できる。このデータを含むシーンは最低 1.70。
`MonoScriptAssemblyName` を保存する場合は最低 1.71。型の照合に使う `AssemblyName` は DLL のファイル名を保持し、
`MonoScriptAssemblyName` には Unity が `m_AssemblyName` に記録した表記を保存する。
数値の符号と精度、文字列、真偽値、バイト列、子の並び順、空配列の要素型を維持する。
読み戻したデータは `node.Snapshots[key]` から取得できる。解釈は対応する出力処理に任せる。

[SerializedObjectCapture](editor/SerializedObjectCapture.cs) を Unity の Editor フォルダーに置くと、
公開 API で選択したフィールドを記録できる。参照先は呼び出し側が用意する安定したキーで表す。
空参照には空文字列を使い、解決できない参照と managed reference はエラーにする。
参照先を再帰的にたどることはない。

`CaptureScript` は MonoBehaviour と ScriptableObject を対象に、[SerializedProperty.Next](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SerializedProperty.Next.html)
で Inspector に非表示のフィールドも列挙する。Unity がシリアライズする [SerializeField](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SerializeField.html)
付きの private フィールド、継承元のフィールド、入れ子の構造や配列も対象になる。
所有者やスクリプトへのリンクなど Unity 固有のヘッダーは分け、`m_Enabled` と ScriptableObject の `m_Name` は残す。
[自作スクリプトのテスト](checks/LocalAvatar/SerializedFieldSample.cs) では `[NonSerialized]` と属性のない private フィールドが
含まれないことも確認する。これは明示的に取得したスクリプトの補助データで、通常の `UnityScene.Import` が
全コンポーネントを自動収録するわけではない。各出力先で利用できる範囲は対応する Writer による。

### 互換性の契約

- [scene.proto](schemas/scene.proto) は変形データと MeshCollider を同じノードに持つ場合に最低 1.69、スキンと別の MeshFilter を同じノードに保持する場合に最低 1.68、MeshFilter に BlendShape を残す場合に最低 1.67、ゼロ以外のクリップ境界を含む場合に最低 1.66、数値カーブと Humanoid の元カーブでキーを共有する場合に最低 1.65、Humanoid の元カーブでルートまたは一部の IK 目標を省略した場合に最低 1.64、ボーンを持つウェイトなしのレンダラーを含む場合に最低 1.63、Animator の階層最適化を含む場合に最低 1.62、ノードごとの Legacy プレイヤーを含む場合に最低 1.61、Legacy、既定以外のクリップのラップ設定、取得済みの空のカーブ一覧を含む場合に最低 1.60、スキン付きレンダラーの境界と描画設定を含む場合に最低 1.59、メッシュの独立した表示名、CPU コピーの解放または明示的な 32 ビット指定を含む場合に最低 1.58、左右反転または足元基準の高さ設定を含む場合に最低 1.57、Humanoid のルートモーションを含む場合に最低 1.56、インポート後の数値カーブを含む場合に最低 1.55、空メッシュを含む場合に最低 1.54、四角形サブメッシュを含む場合に最低 1.53、マテリアルのアニメーションを含む場合に最低 1.52、制約のアニメーションを含む場合に最低 1.51、親制約またはエイム制約を含む場合に最低 1.50、位置・回転・スケール制約を含む場合に最低 1.49、注視制約を含む場合に最低 1.48、負の平行投影サイズまたは 0 以下の焦点距離を含む場合に最低 1.47、LOD グループを含む場合に最低 1.46、不透明度 1 で透過描画を指定した場合に最低 1.45、法線マップ強度を明示した場合に最低 1.44、マテリアル用の拡縮とオフセットを別に保存する場合に最低 1.43、光沢を明示した場合に最低 1.42、発光モードを明示した場合に最低 1.41、発光色を含む場合に最低 1.40、1 を超えるマテリアルの RGB 成分を含む場合に最低 1.39、同名の2番目以降の BlendShape にアニメーションがある場合に最低 1.38、同名の別 BlendShape チャンネルを含む場合に最低 1.37、画像を含む場合に最低 1.36、Humanoid の元カーブまたは Default・Once ラップを含む場合に最低 1.35、Humanoid の IK 目標を含む場合に最低 1.34、筋肉サンプルを含む場合に最低 1.33、加算参照姿勢を含む場合に最低 1.32、Loop Pose が有効または Cycle Offset が非ゼロの場合に最低 1.31、既定値と異なるルート設定を含む場合に最低 1.30、モーションカーブを含む場合に最低 1.29、Animator カスタムカーブを含む場合に最低 1.28、クリップのマスクを含む場合に最低 1.27、アニメーションイベントを含む場合に最低 1.26、外部 Humanoid Avatar 参照を含む場合に最低 1.25、Humanoid Avatar を含む場合に最低 1.24、Generic Avatar の外部参照を含む場合に最低 1.23、Generic Avatar を生成する場合に最低 1.22、埋め込みメッシュの MeshCollider またはその fileID を含む場合に最低 1.21、投影カーブまたは傾き付きキーを含む場合に最低 1.20、カメラ・ライトのプロパティアニメーションを含む場合に最低 1.19、埋め込みカメラを含む場合に最低 1.18、埋め込みライトを含む場合に最低 1.17、表示アニメーションを含む場合に最低 1.16、埋め込みメッシュの Renderer を無効にする場合に最低 1.15、元テイク名またはループ指定を含む場合に最低 1.14、疎な BlendShape 差分を含む場合に最低 1.13、テクスチャ参照または不透明度を含む場合に最低 1.12、外部マテリアルを含む場合に最低 1.11、アニメーションを含む場合に最低 1.10、ボーンや BlendShape を含む場合に最低 1.9、複数サブメッシュや追加 UV を含む場合に最低 1.8、法線・接線・頂点色・UV0 のいずれかを含む場合に最低 1.7、MonoBehaviour の型定義を含む場合に最低 1.6、シーン設定を含む場合に最低 1.5、PrefabInstance または AssetGuid を含む場合に最低 1.4、既定値と異なる GameObject 属性を含む場合に最低 1.3、汎用コンポーネントまたは元のコンポーネント配置を含む場合に最低 1.2 を使う。リソース付きの 1.1、階層のみの 1.0 も読み書きできる。1.2 は [yaml.proto](schemas/yaml.proto) の Document を再利用する。SourceUnityVersion は任意の出所情報で、読込可否を決めない。過去の Unity YAML の変換は別途対応する。
- 同じメジャー内では追加項目を任意とし、既存の番号、型、意味、既定値を維持する。削除した番号と名前は reserved にする。未知のメジャーは拒否する。
- 同じ SceneDocument の Read → 編集 → Write では新しいマイナー番号と未知の Protobuf フィールドを保持する。Unity オブジェクトを経由して新規文書を構築する場合は既知の対応項目だけを扱う。
- 現行の交換用 ZIP は manifest.pb（最大 64 KiB）と scene.pb（既定の上限 16 MiB）の 2 件に限定する。追加エントリーは拒否する。読み書き後もストリームは呼び出し側が管理する。

## 二つの使い方

| 用途 | 入力と出力 | 保証するもの |
| --- | --- | --- |
| 交換（Import / Export） | 外部データや Unity オブジェクト ↔ 共通シーンモデル ↔ 交換用 .ulac | 対応する値と参照関係。原本は不要 |
| 保管（Pack / Unpack） | YAML・FBX・.meta ↔ 保管用 .ulac | 未編集のファイルの相対パスと全バイト |

両方とも同じコンテナを使い、目録の種別で区別する。交換用データを保管用として復元しようとした場合は、原本がないことを明示して失敗する。保管用から交換用への変換は、対象形式に対応する Importer がある場合だけ行う。交換用データの変更は保管済み原本に波及しない。

**AssetBundle は出力専用とする。** 入力は対応するソース形式に限定し、既存 Bundle を読み込み、展開、変換する機能は提供しない。
互換性の検証には [開発ルール](AGENTS.md) の例外を適用する。自作の出力は Unity Editor の公開 API でロードできる。
自作データを Unity Editor や VRCSDK の公開 API でビルドした結果は、互換出力の仕様確認に限りバイナリを比較できる。
非公開アセットを含む場合は、扱う権限のあるローカルの原本から自らビルドしたものだけを対象に、差の集計に必要な最小限の情報を調べる。
記録と報告は件数などに限定し、内容や設定値は残さない。インターネットから取得した Bundle、VRChat などのキャッシュ、
出所や権限が不明なもの、SDK の DLL やソースコードを収録した Bundle は対象外とし、アセットの抽出や復元は行わない。

## 交換 API

Import は外部表現から共通モデルを作り、Export は共通モデルから出力先の表現を作る。パッケージの読み書きは Read / Write と呼び分ける。アプリはモデルを直接構築してもよく、同じプロセス内で受け渡す場合はファイルを介さなくてよい。

```csharp
// 外部の C# アプリ。Unity プロジェクトも元の YAML も不要。
var scene = new SceneDocument();
var root = scene.AddNode(id: "room", name: "Room");
var lamp = scene.AddNode(id: "lamp", name: "Lamp", parentId: root.Id);
lamp.LocalPosition = new Vector3(1, 2, 0); // System.Numerics
ScenePackage.Write(outputStream, scene);
```

```csharp
// Unity 側のアプリ。配置先は呼び出し側が選ぶ。
var scene = ScenePackage.Read(inputStream);
var result = UnityScene.Export(scene, parentTransform);
// 逆方向には生成したルート以下を取り込む。
var captured = UnityScene.Import(result.Roots, LossPolicy.Strict, result.IdMap);
ScenePackage.Write(returnStream, captured.Document);
```

この例では Room の子として Lamp という名前の空の GameObject ができる。名前から Light コンポーネントを推測しない。初期版の出力先は実行中のシーンとし、Prefab や .unity ファイルへの永続化は別機能とする。

### 最小の共通モデル

- SceneDocument は複数のルートを許す。各 SceneNode は文書内で一意の文字列 ID、名前、親 ID、兄弟順、ローカル位置・回転・スケールを持つ。名前が同じでも ID で区別する。Unity の GUID や fileID は要求しない。
- 座標は左手系、Y 上、Z 前、距離はメートル。回転は単位クォータニオンの xyzw 順。異なる座標系からの変換は各アダプターが担当する。親を設定してからローカル値を適用する。
- ID 重複、親の欠落、循環、非有限値は生成前に拒否する。Strict では未対応の要素もエラーにし、AllowLoss では省略した項目と対象 ID を診断結果に残す。途中で失敗した場合は今回生成したオブジェクトだけを破棄する。
- Unity への出力結果は ID と生成オブジェクトの対応表を返す。再取り込み時に対応表を渡せば ID を再利用できる。対応表がない場合は新規採番し、階層と値の一致を保証範囲とする。
- Mesh と Material は文書内の ID で共有する。FBX の原本保存と FBX からのメッシュ抽出は別々に対応する。

## 将来のモジュール構成

| モジュール | 責務 |
| --- | --- |
| Unilacrum.Core | 共通モデル、検証、変換時の診断。純粋な C# |
| Unilacrum.Package | Core と Protobuf 間の変換、Stream 入出力、コンテナ検証 |
| Unilacrum.Yaml | Unity YAML の構文解析、対応型の共通モデルへの変換と出力 |
| Unilacrum.Archive | 原本と .meta の収集、保管、復元 |
| Unilacrum.Cli | ライブラリを使う任意のフロントエンド |
| Unilacrum.Unity.Runtime | UnityEngine と Core の間で階層や値を変換する任意のラッパー |

本体は UnityEngine と UnityEditor を参照せず、Editor の起動やインストール先の探索も行わない。Unity 側の利用者は Package で読み書きし、Runtime に共通モデルを渡す。Runtime は UnityEditor、YAML パーサー、原本保管機能に依存しない。Unity オブジェクトの操作はメインスレッドで行う。

## 原本保管の成功条件

- Unity Editor のない環境で pack と unpack が動作する。未編集なら相対パスと全ファイルの SHA-256 が一致する。比較は Unity が再インポートする前に行う。
- YAML の内容を Unity の型定義なしで参照できる。編集対応後は、変更した値が再解析後にも反映され、未知のフィールドや他の参照が残る。
- FBX は元の FBX に戻す。FBX 内部のメッシュやアニメーションの解析は初期範囲外とする。

## パッケージ形式案

ZIP64 対応のコンテナに Protocol Buffers の目録と用途別のデータを格納する。大きな FBX はストリームで処理し、同一内容は一度だけ格納する。

```text
manifest.pb                 形式バージョン、種別、任意の作成元情報、エントリー一覧
scene.pb                    交換用の SceneDocument（原本への参照は不要）
blobs/<sha256>              原本のバイト列
documents/<sha256>.pb       対応する YAML の構文木
```

| データ | 主な項目 |
| --- | --- |
| FileEntry | Assets/ 起点のパス、種別、原本ハッシュ、サイズ、任意の構文木ハッシュ |
| YamlFile | 原本ハッシュ、順序付き Document 一覧 |
| Document | タグ、Unity classID、ローカル fileID、stripped フラグ、ルート Node。Unity 固有項目は省略可能 |
| Node | oneof で Scalar、Sequence、Mapping を表す。原本中のバイト範囲も保持 |
| Mapping | キーと値の組の順序付きリスト。重複キーも維持 |
| Scalar | 元の字句、引用形式。数値や真偽値への変換は呼び出し側が明示する |

保管用 .ulac への統合は今後の計画。単体の .pb では構文木からの再生成と原文の復元を実装済み。

形式のメジャーバージョンが未知なら拒否する。Protobuf のフィールド番号は再利用しない。展開前にパスの逸脱、重複、大小文字の衝突、リンク、サイズ上限を検査し、ハッシュを検証した一時出力だけを確定する。既存ファイルは上書きしない。

## Unity 固有の扱い

- 拡張子と内容を照合する。`.yaml` は通常の YAML も許容し、`.asset` と `.mat` は Unity のテキスト形式を対象にする。バイナリ版 `.asset` は初期対象外。FBX は初期版ではバイナリ FBX に限定する。
- [UnityYAML](https://docs.unity3d.com/6000.0/Documentation/Manual/UnityYAML.html) のディレクティブ、複数文書、`--- !u!21 &2100000` などのヘッダーを分離して扱う。原文の範囲を保持する構文解析は YamlDotNet のイベントを使う。Prefab や依存アセットのインポートでは UTF-8 を VYaml で読み、ブロックスカラーなどの未対応構文は YamlDotNet で読み直す。未対応構文を黙って捨てない。
- [アセットのメタデータ](https://docs.unity3d.com/2022.3/Documentation/Manual/AssetMetadata.html)には GUID とインポート設定がある。アセットと親フォルダーの `.meta` も独立した原本として保存する。欠落時は pack で警告し、復元時に欠落分を勝手に生成しない。
- 参照は同一ファイル内の fileID と、外部の GUID + fileID を区別する。たとえば `.mat` が FBX 内のサブアセットを指す場合、GUID だけでは対象を特定できない。参照候補の抽出は診断用とし、文字列の一括置換はしない。

## Phase 5 — AssetBundle 出力

単一の Prefab を Unity Editor の `BuildPipeline.BuildAssetBundles` でビルドする。
共通ライブラリと Runtime に UnityEditor 依存はない。

### 任意の Prefab をバッチでビルドする

対象プロジェクトの Assets/Editor に editor/BundleBuilder.cs を配置し、
Prefab と依存アセットを Assets 以下に用意する。AssetBundle モジュールと対象プラットフォームのサポートが必要。

```sh
"$HOME/Unity/Hub/Editor/6000.0.67f1/Editor/Unity" -batchmode -nographics -quit \
  -projectPath "$project" -buildTarget Linux64 \
  -executeMethod Unilacrum.Editor.BundleBuilder.Run \
  -ulacAsset Assets/Room.prefab -ulacBundle room \
  -ulacOutput "$PWD/Bundles" -ulacCompression lz4
```

圧縮は `lz4`、`lzma`、`none` から選ぶ。Bundle 名には英小文字、数字、ハイフン、アンダースコアを使い、先頭は英数字にする。
出力先には Bundle と異なる名前の新規ディレクトリを指定する。
成功時には Bundle、Unity のマニフェスト、対象・圧縮方式・サイズなどを記録した report.json が生成される。

## Phase 6 — AssetBundle 互換性検証

```sh
bash checks/test-bundle.sh
bash checks/test-bundle.sh Win64
```

Linux Editor の一時プロジェクトで、既定の Linux64 または Win64 を対象に自作の SceneDocument から期待値と Prefab を別々に作る。
Unity Editor がロードしたオブジェクトを公開 API で観測し、次のスナップショットを全組み合わせで比較する。

- `source` は SceneDocument の期待値（ファイル名は `*.expected.json`）
- `import` はインポート済み Prefab
- `unity-lz4`、`unity-lzma`、`unity-none` は Unity が生成した LZ4、LZMA、非圧縮 Bundle のロード結果
- `unilacrum-lz4`、`unilacrum-lzma`、`unilacrum-none` は .NET で .ulac から直接生成した Bundle のロード結果

Root、位置・回転・スケール・レイヤー・有効状態を変えた Pivot、同名の兄弟とタグ付きの子を含む
Hierarchy、共有 Mesh・Material を持つ Room で8種類を各28組比較する。
合計112組のうち72組が独自出力を含む。

自作の静的な階層と描画リソースを ufbx 経由で取り込む場合は次のように実行する。

```sh
bash checks/test-bundle.sh Linux64 ufbx
bash checks/test-bundle.sh Win64 ufbx
```

この場合は Unity Editor の FBX インポート結果（`unity-fbx`）を加えた9種類を
Stand で36組比較する。FBX と Prefab の比較ではアセットのパスを
出力先の `Assets/Stand.prefab` に揃える。位置・回転・非一様スケール、親子と兄弟順、
日本語の子名を確認する。この FBX はメッシュやアニメーションを含まない。

さらに頂点色付きの Colored、2つのサブメッシュと8組の UV を持つ Multi、
同じ FBX で `addColliders` を有効にした ColliderMulti を各28組比較する。
ここまでの232組のうち147組が独自出力を含む。Renderer の有効状態、マテリアルスロット順、サブメッシュごとの
インデックス数、法線、接線、頂点色、UV を照合する。別途 Unity の直接 FBX インポート結果と
各 Bundle の三角形をスロットごとに照合し、頂点の巡回シフトだけを許して面の向きと各頂点の属性、
マテリアルの色を比較する。ColliderMulti では MeshCollider の設定と Mesh の共有を検証し、
インスタンスの両方の三角形にレイを当て、交点と法線を確認する。この照合の許容値は 1e-4 で、結果は editor.log の `FBX_NUMERIC bundle-` 行に記録する。

変形の検証では Deformed、Weights、NoCluster0、NoCluster2、AuxBone2、ExtraBone10、
VisibilityOnlySkin、VisibilityOnlyShape、Joined、DifferentSkin、DifferentShape、
Converge、Diverge、LaterSplit、EarlySplit、NormalSplit、Inbetween、ShapeFallback、ShapeWeights、SharedName を各28組比較する。
Joined、DifferentSkin、DifferentShape は、同じ位置の別の制御点を統合する場合と、ウェイトまたはシェイプ差分が異なるため分離する場合を扱う。
Converge と Diverge では変形によって接線の向きが近づく場合と離れる場合の基底接線も比較する。
LaterSplit と EarlySplit は頂点の分割を伴う変形の順序を入れ替えて接線差分を確認し、
NormalSplit では接線を無効にして法線差分を確認する。Inbetween は1チャンネルに重み 50、100 の2フレームを持つ。
ShapeFallback、ShapeWeights、SharedName は名前の補完、初期ウェイト、異なるデフォーマーにある同名のチャンネルを照合する。
NoCluster0 と NoCluster2 はウェイトなしのボーンとシェイプの有無、AuxBone2 と ExtraBone10 は
未使用ボーンとクラスターのないボーンを含む場合の対応を確認する。
この20例では Unity が直接取り込んだ FBX を基準に、そこから Editor で作った Prefab、
その Unity 製 Bundle 2種と、ufbx → .ulac 経由の独自 Bundle 2種を比較する。
対象はボーンとルートの対応、バインドポーズ、頂点ごとのウェイト、BlendShape のフレームと
位置・法線・接線差分、`BakeMesh` で得た変形後の頂点。各ボーンを動かし、シェイプがある場合は
各チャンネルの重みを 0、25、50、75、100 と変える。複数ある場合は全チャンネルを同時に 50 にした場合も照合する。
材質や画面の描画結果はこの20例の比較に含まない。
Textured では自作の 2×2 画像を使い、同じ8通りで画素の並び、色空間、サンプラー設定、UV 変換と拡散色を照合する。
Cam と SimpleCam は物理カメラの取り込み設定を切り替え、各5台の投影とレンズ設定を比較する。
Lamp と LampLimits では各5灯の種類、色、強度、単位、範囲、内外の照射角、影、面の寸法を比較する。各例で階層、姿勢と
属性が未指定のノードも照合する。付随するメッシュの形状と材質はこの4例の比較に含めない。
ufbx 指定時は全体で1,576組、うち1,011組が独自出力を含む。

静的モデルの階層は兄弟順を保つ深さ優先順で記録する。メッシュとマテリアルは初出順に採番し、
同じ内容のリソースでも共有が失われると差分になる。属性・コンポーネント順・三角形インデックスは完全一致、
座標・頂点・色などの浮動小数点値は絶対誤差 1e-5 以内、回転は四元数の符号反転を許容する。
-nographics で Bundle のシェーダーが _Color を公開しない場合は、マテリアルの複製に
Editor の同名シェーダーを指定して保存色を確認する。描画結果や任意のスクリプトの値は検証しない。

表示された一時ディレクトリに各スナップショット、editor.log、Bundles 以下の出力と
`compatibility.json` が残る。差分があると終了コードは非ゼロになり、
`comparisons[].differences` で対象フィールドと期待値・実測値を確認できる。
浮動小数点の比較ごとに完全一致数を `exactFloats`、許容誤差内の非ゼロ差の件数を
`withinTolerance`、その最大値と該当箇所を `maxAcceptedError` と `maxAcceptedPath` に記録する。
回転の比較では四元数の符号を合わせてから数える。ビルドやロード時の例外は `error` に記録する。

## Phase 7・8 — Unity 非依存の最小 AssetBundle 生成

[Unilacrum.AssetBundle](src/Unilacrum.AssetBundle/README.md) で、Transform 階層と
静的メッシュ（MeshCollider は任意）、SkinnedMeshRenderer を持つ Prefab を Unity 6000.0.67f1 向けに出力できる。Unity のインストールは生成時には不要。

```csharp
using Unilacrum;
using Unilacrum.AssetBundle;

var scene = new SceneDocument();
scene.CreateGameObject("Root");
using var output = File.Open("root.bundle", FileMode.CreateNew, FileAccess.Write);
PrefabBundleWriter.Write(output, scene, "root", BundleTarget.StandaloneWindows64, BundleCompression.Lz4);
```

既存の .ulac からは CLI で新規ファイルを作れる。圧縮省略時は非圧縮。
入力例には上記の結合テスト用一時ディレクトリに生成される Root.ulac、Pivot.ulac、Hierarchy.ulac、Room.ulac が使える。

```sh
dotnet run --project src/Unilacrum.Cli -- scene-to-bundle Root.ulac root.bundle Win64 lzma
dotnet run --project src/Unilacrum.Cli -- scene-to-bundle Root.ulac root7z.bundle Win64 lzma7zip
dotnet run --project src/Unilacrum.Cli -- scene-to-bundle Pivot.ulac pivot.bundle Linux64 none
bash native/texture/build.sh
dotnet run --project src/Unilacrum.Cli -- scene-to-bundle Room.ulac android.bundle Android lz4
dotnet run --project src/Unilacrum.Cli -- scene-to-bundle Room.ulac iphone.bundle iOS lz4
```

`lzma` は C# 版を使う。`lzma7zip` はインストール済みの 7-Zip が必要で、見つからなければ処理を中止する。
自動検出の対象外の場所にある場合は `ULAC_7ZIP` に実行ファイルの絶対パスを指定する。

CLI は出力ファイルの拡張子を除いた名前を小文字化して Bundle 名に使う。
使用できるのは英数字とハイフン、アンダースコアで、先頭は英数字。
アセットのパスはルート名から決まり、Root なら `Assets/Root.prefab` でロードできる。
タグは Untagged、Respawn、Finish、MainCamera、Player、GameController に対応。
メッシュは三角形、法線、接線、頂点色、UV0〜7、複数サブメッシュに対応する。
不透明な単色には組み込み Unlit/Color、光沢・透過色・発光色・拡散画像付きには Standard を参照する。
画像は収録済みの RGBA32 を各材質の拡散・発光・法線マップに各 1 枚指定できる。UV0 の拡縮とオフセットに対応する。
スキニングと BlendShape はノード別のメッシュに格納する。4本を超えるボーンのウェイトは
可変長の16ビット正規化形式にも保存する。1頂点につき最大255本までで、量子化誤差が生じうる。
位置・回転・スケール・親・エイム・注視の各制約を同じ Prefab 内の Transform を参照する形で出力する。
外部マテリアル、UV の回転・せん断、`SceneDocument.Animations`、静的フラグは未対応。
Avatar を含む場合は下記の Local Test 用 Writer を使う。

## 開発順と受け入れテスト（計画）

1. **外部 C# での交換** — 原本なしで親子を作成し、メモリ上の Stream で往復する。ID、名前、兄弟順、ローカル変換を比較し、循環参照や破損入力を拒否する。Unity 未導入の環境でビルドとテストが通ることを確認する。
2. **Unity ラッパー** — 同じデータを指定した親の下に配置し、再取り込みする。親に回転とスケールがある場合もローカル値が維持されること、未対応要素の診断と失敗時の後始末を検証する。
3. **可視化** — 外部で生成した三角形を Unity に表示し、頂点、面の向き、色、共有参照を検証する。
4. **原本の往復と YAML 変換** — YAML、.mat、.asset、FBX、.meta のバイト一致を確認する。別途、対応する Unity YAML の型ごとに原本なしでの出力と再取り込みを検証する。

### PC アバターの書き出し

`AvatarBundleWriter.Write(stream, scene, profile)` で、プレイヤー用に変換済みの
SceneDocument を空のシーク可能なストリームに書き出せます。Unity パッケージの Writer
もこの処理を使います。割り当て済みの宛先を別に指定する `AvatarProfile.ForUpload` と、
PipelineManager の ID を空にしたシーンに一時的なコンテナ名を付ける
`AvatarProfile.ForAnonymousCheck` に対応します。ID の不一致はエラーになります。
書き出し後は元のルート名に戻ります。失敗した出力は破棄してください。
SDK の検査、所有権の確認、アップロードは実行しません。

パッケージの Writer は、手元で生成した `capture.ulac` の読み込みに限り
`ExtendedAvatarSceneLimit`（1,024 MiB）を使います。バンドル本体には引き続き
展開時 500 MiB、圧縮時 200 MiB の上限を適用します。

### アバター用のテクスチャ圧縮

SceneDocument と `.ulac` には、編集可能な RGBA8 のミップ列を保持します。
`AvatarProfile.ForUpload` と `ForAnonymousCheck` はバンドル生成時に
`CompressTextures` を既定で有効にします。Local Test は既定で RGBA32 のままです。
`ULAC_LOCAL_TEXTURES=bc` を指定すると Local Test でも同じブロック圧縮を使えます。
UnityFS 全体の圧縮とは独立した設定です。展開時の容量判定には圧縮後のテクスチャサイズが使われます。

PC 向けに BC1・2・3・4・5・7 の指定を扱います。自動選択時は全ミップが不透明なら BC1、
それ以外は BC3 を使います。取り込み時に通常の RGB 法線と記録された画像だけを
BC3 のエンコード前に DXT5nm に変換します。変換済みのキャプチャでは再配置しません。
基底レベルの縦横が 4 の倍数にならない画像、明示的な非圧縮指定、未対応の形式は RGBA32 のままです。
格納形式はルートの `AvatarTexture.<id>` にある `m_TextureFormat` で指定します。
Local Test では大きな画像の圧縮結果をユーザーキャッシュ配下の
`Unilacrum/texture-blocks` に保存します。`ULAC_TEXTURE_CACHE=0` で無効化できます。

任意のネイティブ版は CMake 3.22 以上と C++17 のコンパイラでビルドできます。
次のコマンドを .NET のビルド前にリポジトリ直下で実行します。

```sh
bash native/texture/build.sh
dotnet test tests -c Release --filter FullyQualifiedName~TextureBlockTests
```

[DirectXTex](https://github.com/microsoft/DirectXTex) の CPU 版と
[Arm astcenc](https://github.com/ARM-software/astc-encoder) を依存元とし、
[CMakeLists.txt](native/texture/CMakeLists.txt) でソースのリビジョンと SHA-256 を固定しています。
ビルド後のライブラリとライセンスは `native/texture/bin` に出力します。
別の場所でビルドしたときは MSBuild プロパティ `UnilacrumTexturePath` で出力ディレクトリを指定できます。
ライブラリがない環境では [BCnEncoder.Net](https://github.com/Nominom/BCnEncoder.NET)
2.3.0（MIT または Unlicense）で BC 圧縮します。
`TextureBlockEncoder.Encode` の ASTC LDR（4・5・6・8・10・12 角）はネイティブ版専用で、
PC 向け Writer は ASTC を選びません。Android と iOS の通常の Prefab 出力では
RGBA8 の自動設定に ASTC 6×6 を使います。画像を含む場合は先に上記のネイティブ版をビルドしてください。
[モバイル向けの出力範囲](src/Unilacrum.AssetBundle/README.md)も参照してください。

## Unity Editor から VRChat PC アバターをビルドして送信する（実験版）

[Unilacrum Unity の導入手順と制限](packages/io.github.reinas-64892.unilacrum.unity/README.md)。
アバターのルートを Hierarchy で 1 個選び、**Tools → Unilacrum → Build and Upload Selected Avatar...** を開く。
**ビルドと検査のみ** なら ID の予約や送信をせずに試せる。対象は Unity 6000.0.67f1 の Windows x64。

```bash
# リポジトリ直下で実行する。旧 bindings パッケージとの二重導入は避ける。
pkg=io.github.reinas-64892.unilacrum.unity
ln -s "$PWD/packages/$pkg" "/path/to/UnityProject/Packages/$pkg"
```

SDK の公開 `Build` で処理したアバターを取り込み、独自 Writer の出力を別の Unity Editor で検査する。
アップロードと Local Test の Writer は [7-Zip](https://www.7-zip.org/) を自動検出し、見つからない場合は従来の C# 版で圧縮する。
常に C# 版を使う場合は起動前に `ULAC_7ZIP=managed` を設定する。[圧縮設定](src/Unilacrum.AssetBundle/README.md)も参照。
**検査・送信する出力** から、今回生成した Bundle を読み込み、Unity で再ビルドする切り分けも選べる。
メッシュや材質等は、同じビルドの原本を参照する方式と、ロードした値を保持する方式がある。
送信先を確認した後、検査済みのファイルを SDK の公開 API に渡す。初回は事前に非公開 ID を予約する。
独立したコピーが必要な場合は `python3 packaging/pack-editor.py` でソース入り ZIP を作成する。
自作 Humanoid を使う `VRC_PACKAGES=/path/to/Packages bash checks/AvatarUpload/verify.sh` は
アカウント操作をテスト用に置き換えるため、実際の予約やアップロードは行わない。
`--rebuild` を付けると配布用 ZIP から両方の再ビルド方式を試し、ID 未設定の検査と模擬送信を確認する。
`--generated` では SDK 前処理で生成したメニュー、コントローラー、材質、未使用ボーンのあるメッシュを SDK のビルド直後に破棄し、両方式で再ビルドと再生を検査する。
`--minimal` では GameObject 1 個、`--compare` では基本 Humanoid とフル構成について、
同じビルドから得た SDK 版と独自 Writer 版を Unity Editor でロードする。
GameObject 1 個と基本 Humanoid は Unity で非圧縮にそろえたファイル全体の一致も検査する。
`ULAC_REQUIRE_COMPRESSED_MATCH=1` を設定すると、非圧縮で一致した組について圧縮後も全バイトの一致が必須になる。
[PathID と CAB 名の計算](src/Unilacrum.AssetBundle/PathID.md)、[比較結果と Publish 後の確認](checks/AvatarUpload/README.md)も参照。
ローカルのロード検査では VRChat サーバーでの合否は判定できない。
`--failures` を付けると配布用 ZIP を一時プロジェクトに展開し、検査用 Editor が完了記録を残さない場合、
記録後に異常終了する場合、一時 Prefab のインポート直後にキャンセルした場合に送信処理に進まないことを確認する。
`bash checks/AvatarUpload/verify.sh --no-sdk` は SDK のない空のプロジェクトで既存の型情報出力機能だけが有効になることを確認する。

## VRChat PC アバターの Local Test（実験版）

自作の Generic アバター UnilacrumBeacon は青緑の八面体で、視点はローカル座標 (0, 1.4, 0.2)。
VRChat の Local Test で SDK 版と独自 Writer 版の両方をロードし、同じ見た目で表示されることを確認した。
検証環境は Linux、Unity 6000.0.67f1、Windows Build Support、.NET SDK 11（Writer は net10.0）。
Unity の場所は `UnityData` で指定できる。既定は `~/Unity/Hub/Editor/6000.0.67f1/Editor/Data`。
アップロードやクライアントの起動は行わない。

### 独自 Writer で UnilacrumBeaconDirect を生成する

```bash
# 初回だけ Unity Editor で .ulac を準備する。VRChat SDK は不要。
bash checks/LocalAvatar/prepare-beacon.sh
# 以降は .NET だけで .ulac から .vrca を再生成できる。
bash checks/LocalAvatar/write-beacon.sh
```

1. `prepare-beacon.sh` が一時プロジェクトで Beacon を作成する。公開 API で Generic Avatar の
   シリアライズ項目と、自作の [Beacon.shader](checks/LocalAvatar/Beacon.shader) をコンパイルした
   頂点・フラグメントプログラムを取得し、モデルと一緒に `dist/local-avatar/BeaconRig.ulac` に保存する。
2. `write-beacon.sh` がこの .ulac と [local-test.json](checks/LocalAvatar/local-test.json) の
   コンポーネント参照・視点を使い、Win64 向けの LZMA Bundle を新規作成する。
   成功時に `dist/local-avatar/Avatars/UnilacrumBeaconDirect.vrca` だけを置き換える。
   Bundle 内部の識別子は毎回変わる。SDK 版の .vrca は入力に使わない。

別の場所で試す場合は `prepare-beacon.sh OUTPUT.ulac` と
`write-beacon.sh INPUT.ulac OUTPUT_DIRECTORY` を使う。対象は Direct3D 11 の単色マテリアルと
Generic リグを持つこのサンプル。SDK でビルドした Humanoid には後述の `write-avatar.sh` を使う。

#### Steam / Proton の Local Test に配置する

```bash
# 初回だけ。既存の Avatars 全体を Avatars.before-unilacrum に退避する。
bash checks/LocalAvatar/link-local.sh
```

下記の Steam 標準パスの `Avatars` を `dist/local-avatar/Avatars/` へのシンボリックリンクにする。
既存の SDK 版も並べる場合は、退避先から必要な .vrca を `install.sh` で配置する。
リンクを使わずに独自版を一度だけ配置するには `bash checks/LocalAvatar/install.sh --direct` を使う。
VRChat の SDK Test Avatars から `UnilacrumBeaconDirect` を選択し、Apply で表示を確認する。
[起動オプション](https://docs.vrchat.com/docs/launch-options) の `--watch-avatars` を使う場合も、
更新が反映されなければ対象を選び直す。

#### SDK を参照して生成結果を検査する

```bash
VRC_PACKAGES=/path/to/UnityProject/Packages bash checks/LocalAvatar/verify-beacon.sh
```

次節と同じ SDK と Python 3 を使う。新しい一時ディレクトリで上記の生成をやり直し、
自作の出力だけを Unity Editor の公開 API でロードする。Local Test 用コンポーネント、視点、
Animator、メッシュ、シェーダーと色が正しければ `BEACON_DIRECT_OK` を出力する。
VRChat が参照するディレクトリや表示中のアバターは更新しない。

### SDK で比較用の UnilacrumBeacon をビルドする

Python 3 と、ローカルの VRChat SDK Base・Avatars（検証版 3.11.0-beta.3）を使う。
`VRC_PACKAGES` には `com.vrchat.base` と `com.vrchat.avatars` があるディレクトリを指定する。

```bash
export VRC_PACKAGES=/path/to/UnityProject/Packages
bash checks/LocalAvatar/build.sh --sample
# 自分の .ulac を指定する場合
bash checks/LocalAvatar/build.sh /path/to/avatar.ulac
```

毎回、新しい一時プロジェクトから SDK を参照し、公開 API `BuildAndTest` で Win64 向けにビルドする。
`UNILACRUM_LOCAL_OK` に続くパスが SDK の出力で、一時プロジェクトの
`data/VRChat/VRChat/Avatars/` にある。ログは `editor.log`。一時プロジェクトは数 GB を使う。
必要な .ulac と .vrca を保管後、一時プロジェクトは削除できる。

入力は単一ルートで、ルートに有効な Avatar があり、表示可能な Renderer を持つ自己完結したモデル。
`UnityScene.Export` で復元し、PipelineManager と VRCAvatarDescriptor を追加する。
視点はサンプルと同じ固定値。AnimationClip、既存の SDK コンポーネント、
外部リソース参照やカスタムシェーダーの復元は対象外。
`--sample` は UnilacrumBeacon を .ulac に保存して読み戻す。
この場合だけ生成直後の .vrca を Unity Editor の公開 API でロードし、
Avatar・視点・メッシュ・マテリアル・PipelineManager を検査する。
成功すると `UNILACRUM_BEACON_VERIFIED` が記録される。

Steam の標準 Proton 環境に配置する例。第1引数に SDK の出力パス、第2引数に実際に使っている
既存の Avatars ディレクトリを指定する。同名ファイルは上書きしない。
引数を省略すると手元の `dist/local-avatar/UnilacrumBeacon.vrca` を下記の Steam 標準パスに配置する。

```bash
bash checks/LocalAvatar/install.sh /path/to/UnilacrumBeacon.vrca \
  "$HOME/.local/share/Steam/steamapps/compatdata/438100/pfx/drive_c/users/steamuser/AppData/LocalLow/VRChat/VRChat/Avatars"
```

実機では [Local Avatar Testing](https://creators.vrchat.com/avatars/#local-avatar-testing)
に従い、SDK Test Avatars から選択して、鏡で青緑の八面体と視点位置を確認する。

### Unity Editor を使わずに単体のアバターを Local Test に出力する（実験版）

Linux で .NET、C コンパイラー、MinGW-w64 の `x86_64-w64-mingw32-gcc` と Wine を用意する。
ルートに AvatarDescriptor と、Humanoid の FBX を参照する Animator がある Prefab が対象。
次のコマンドは原本からリグと描画用シェーダーを作り、VRCTestMarker を含む Win64 版を出力する。
既存の .ulac、Unity Editor、SDK の実行は不要。非公開データはリポジトリ外に保存する。

```bash
bash native/ufbx/build.sh
stage=$(mktemp -d)
bash checks/LocalAvatar/write-prefab.sh \
  /path/to/Project/Assets /path/to/Project/Assets/Avatar.prefab "$stage/AvatarPlayback.vrca" --playback
bash checks/LocalAvatar/install.sh "$stage/AvatarPlayback.vrca" /path/to/VRChat/Avatars
```

`--playback` で PhysBone、コントローラー、表情メニューも取り込む。
形状、Humanoid リグ、視点、口形だけを試す場合はこのオプションを省略する。
AnimatorState と BlendTree の Motion は [AvatarPlayback](src/Unilacrum.Prefabs/AvatarPlayback.ClipReferences.cs) が GUID、fileID と参照の `type` で解決する。単体の `.anim` は `type: 2`、FBX 内のクリップは `type: 3` を使う。モデルのインポート結果をメッシュとクリップで共有し、同じクリップを使う複数のステートは 1 つの再生用スナップショットを参照する。

`AvatarPrefab.Import` は既定で未解決の Motion をエラーとする。`includePlayback: true` と一緒に `onUnresolvedMotion` を渡すと、fileID `7400000` の外部クリップに限り、アセットの欠落と参照形式の不一致を区別して通知し、該当する Motion を空にする。通知には元のステートまたは BlendTree と参照先の両方の GUID・fileID を含む。FBX の読み込み失敗や内部 ID の解決失敗は引き続きエラーとなる。[再生テスト](tests/AvatarMotionTests.cs) で、同じクリップを異なる形式で参照する場合も検証している。

出力ファイルと配置先に同名の既存ファイルがある場合は上書きしない。
中間ファイルは一時ディレクトリで生成し、終了時に削除する。
既定では自作の `AvatarDiffuse.shader` の HLSL を隔離した Wine 環境の `D3DCompile` でコンパイルし、
定数バッファーのサイズと配置、テクスチャとサンプラーの割り当てを検査する。
色とメイン画像を使う簡易表示で、元のシェーダー固有の効果は含まない。

#### lilToon を含む Win64 Local Test

`--liltoon` でマテリアルが参照するシェーダーの場所から lilToon のヘッダーとライセンスを取得する。パッケージ内の構成を保てば、`Assets` と `Packages` のどちらにも配置できる。
Prefab の読み込みではアセットやヘッダーのシンボリックリンクもたどる。プロジェクト外のリンク先も含めて信頼できる入力を指定する。
非表示名や末尾の `~` などはプロジェクト内で見える名前で判定する。`Packages/manifest.json` がある場合は、`Packages` 直下の `package.json` を持つディレクトリを探索する。
Linux で Python 3.8 以上、Wine、x86_64-w64-mingw32-gcc、curl、tar と
単体の x64 D3DCompiler 47 が必要。リポジトリのルートで実行する。

```bash
export ULAC_D3DCOMPILER=/absolute/path/to/d3dcompiler_47.dll
stage=$(mktemp -d)
bash checks/LocalAvatar/write-prefab.sh \
  /path/to/Project/Assets /path/to/Project/Assets/Avatar.prefab \
  "$stage/AvatarLilToon.vrca" --playback --liltoon
bash checks/LocalAvatar/install.sh "$stage/AvatarLilToon.vrca" /path/to/VRChat/Avatars
```

DLL は winetricks のキャッシュも利用できる。`ULAC_D3DCOMPILER` が未指定で
キャッシュがない場合、`ULAC_FETCH_D3DCOMPILER=1` で Mozilla fxc2 から取得し SHA-256 を照合する。
[Unity Built-in Shaders 6000.0](https://github.com/chsxf/unity-built-in-shaders/tree/6000.0)
の固定リビジョンを取得し、SHA-256 を照合して CGIncludes を使う。
展開済みの `Shaders/CGIncludes` と `license.txt` を含むディレクトリを
`ULAC_BUILTIN_SHADERS` に絶対パスで指定することもできる。
中間の .ulac と出力の .vrca にはそれぞれ隣に `.licenses.txt` が必要。
Unity Built-in Shaders と lilToon のライセンス文に加え、パッケージにある場合は
lilToon の `Third Party Notices.md` と VRC Light Volumes のライセンス文も収録する。
install.sh は表記を一緒に配置する。コンパイラ DLL は収録しない。

D3D11 の初回コンパイルでは、利用可能な CPU 数を上限に最大 8 ワーカーを使う。
`ULAC_SHADER_WORKERS=1` で逐次実行できる（指定範囲は 1〜64）。
次回以降は頂点・フラグメント両方の DXBC とリフレクション情報を組単位で再利用する。
ジョブの HLSL、ステージした共通ヘッダー、コンパイラ DLL、Compile.c の内容からキーを作る。
全件ヒット時は MinGW と Wine の起動を省く。ライセンス表記は毎回組み立てる。

キャッシュはユーザー別の次のディレクトリに置く。OS ごとに保存先を選ぶが、
付属の Wine によるコンパイル手順は Linux 用。

| OS | 保存先 |
| --- | --- |
| Linux など | `$XDG_CACHE_HOME/Unilacrum/d3d11`（未設定・相対パスなら `~/.cache/Unilacrum/d3d11`） |
| macOS | `~/Library/Caches/Unilacrum/d3d11` |
| Windows | `%LOCALAPPDATA%\Unilacrum\d3d11` |

`v1` はコンパイル結果、`inputs` はスクリプトが取得した固定ハッシュの依存ファイル。
自動削除は行わない。再生成する場合はビルド停止中に該当ディレクトリを削除できる。
`ULAC_SHADER_CACHE=0` ではどちらも読み書きしない。
`python3 -B checks/LocalAvatar/LilToon/test_shader_cache.py` でキャッシュの単体テストを実行できる。

lilToon 2.4.1 の Built-in Render Pipeline 向け。共通の `ShaderLabCompiler` が
`Pass`、`UsePass`、`GrabPass` を宣言順に読み、描画に使わない `LightMode=Never` は省く。
lilToon のパッケージでは共有ヘッダーとライセンスをステージし、共有パスの GUID と画像の使用状況を保持する。
マテリアルの色、数値、画像と UV、
描画順、ShaderLab の Properties と UsePass を取り込む。画像は最長辺 1024 の RGBA8 で、
メタデータに応じてミップマップを生成する。対象は通常、カットアウト、透過系の対応パスと
FakeShadow。輪郭、ForwardBase、ForwardAdd、ShadowCaster とステレオ用の
D3D11 バリアントを生成する。ForwardBase では宣言に応じて頂点ライトとスクリーンスペースの影を組み合わせる。
ForwardAdd は平行光源、点光源、スポットライトと平行・点光源の Cookie に対応する。
追加光源の影は `multi_compile_fwdadd_fullshadows` などで指定されたパスだけに含める。
通常の lilToon では、同じシェーダーを使うマテリアルに割り当てられた画像を集計し、
発光マップや MatCap などの読み取りに必要な `LIL_FEATURE_*` をコンパイル時に定義する。
Multi 系では第1発光の `_EMISSION` を宣言しているパスにオン・オフ両方のプログラムを収録する。
その他のローカルキーワードはマテリアルに保存された状態でコンパイルする。
`#pragma hull` と `#pragma domain` がそろったパスは D3D11 のテッセレーション用に両方のプログラムを出力する。

明示的に有効化した独自シェーダーの読み込みでは、対応する頂点・フラグメントと Surface の各パスで
`shader_feature` と `multi_compile` の選択肢を宣言順に扱う。照明とステレオを掛け合わせる前に
最大4通りまで展開し、収まらないグループは保存済みの値に固定する。
`skip_variants` で除外した候補は展開前に取り除き、全候補が消えたグループだけをキーワードなしで扱う。
必須の選択肢に有効な保存値がない場合は残った候補の先頭を使う。明示的なパスでは `#pragma geometry` にも対応する。エントリー名を `geom` に置き換える場合、同名の識別子が既にあるパスは対象外。
同じディレクトリの .shader に直接宣言されたパスを `UsePass` で参照できる。
Shader 名とパス名がそれぞれ一意な場合に限り、参照先の共有コード、描画設定、キーワードを取り込む。
索引の上限は512ファイル、合計32 MiB。リンクは除外し、ベイク用の `UsePass "…/META"` は省く。
ジオメトリステージを宣言したパスでは `#pragma require geometry` を受け付ける。
共有ヘッダーの無効な分岐に SRP パッケージの参照があっても読み込まない。SRP 参照が有効ならコンパイルは失敗する。
マテリアルの保存済みキーワードから `dynamic_branch` の真偽値を決める。実行中の切り替えには対応しない。
シェーダーのディレクトリとその配下の `.cginc`、`.hlsl` を、各ファイルからの相対パスで展開する。
親ディレクトリへの移動、リンク、循環参照は受け付けない。
明示的な ShadowCaster で `skip_variants` が深度とキューブの両方を除外する場合はそのパスを省く。
Standard の Surface では法線を書き換えない場合に主光源、距離減衰、頂点ライト、環境光、影と加算パスを生成する。
`noforwardadd`、`noshadow`、`noambient`、`fullforwardshadows` を反映する。
`addshadow` は頂点変更に対応し、独自の clip や discard を必要とする場合は対象外。

Fur、FurCutout、FurTwoPass、MultiFur では表面と影に加え、毛束用のジオメトリシェーダーを
コンパイルする。FurOnly は UsePass で参照する毛束用のパスを出力する。

ビルドツールから明示的に選べる簡易表示もある。
`PreviewParticleMaterial` はメイン画像、UV、頂点色、色とブレンド状態を用いた
非ライティングのパスを同じコンパイルに加える。`PreviewSurfaceMaterial` は
メッシュの `_MainTex` と `_Color` を使い、これらが未設定のときは
`_BaseMap` と `_BaseColor` も参照する。描画順、タグや保存済みの設定から
不透明、カットアウト、透過のパスを選ぶ。独自シェーダーのコードはコンパイルせず、
ライティングや独自の効果は再現しない。
通常の lilToon 読み込みではシェーダーを自動で置き換えない。

#### 形状とリグの入力を .ulac に保存する

Linux で ufbx をビルドし、プロジェクトの Assets ディレクトリと単体の prefab を指定する。
出力先には未作成のファイルを指定する。非公開データはリポジトリ外に保存する。

```bash
bash native/ufbx/build.sh
export LD_LIBRARY_PATH="$PWD/native/ufbx/bin${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
dotnet run --project src/Unilacrum.Cli -- avatar-geometry \
  /path/to/Project/Assets /path/to/Project/Assets/Avatar.prefab /tmp/avatar.ulac
```

メッシュを単独で参照する場合は `UfbxBackend.ImportMeshSource(file)` を使える。
モデルの階層と変形、サブメッシュ順を保持し、マテリアルと画像の差し替えを解決しない。
中間シーンの各スロットは検証用に共通の白いマテリアルを参照する。ビルド時には
参照元の Renderer が指定したマテリアルを使う。クリップやリグが必要な場合は
通常の `Import(file)` を使う。

`AvatarPrefab.Import(assets, prefab)` は YAML の階層を基準に、.meta の GUID と
FBX のメッシュ名から計算した fileID で参照を解決する。スキンのボーン配列、ルート、
BlendShape の初期値、ローカル境界、表示状態、マテリアルスロットと FBX のリグを取り込む。
外部 .mat から基本色とメイン画像の UV 変換を読み、画像は長辺最大 1024 の RGBA にする。
既定ではルート上の視点・口形フィールドを持つコンポーネントから AvatarDescriptor の一部を取り込む。
`OmittedScripts` は丸ごと省略した MonoBehaviour の件数。Local Test 用に新しく作る
PipelineManager も原本にあればこの件数に含まれる。Blueprint ID は引き継がない。
NDMF 処理、独自シェーダー、TextureImporter 設定は再現しない。PrefabInstance や
静的レンダラーを含む構成は対象外。読み戻しには `ScenePackage.AvatarSceneLimit` を使う。

既定の出力にはキャプチャ用 Local Test Writer が必要とする `Animator.avatar` のスナップショットと
コンパイル済みシェーダーが含まれない。そのまま `write-avatar.sh` には渡せない。

#### Humanoid リグを生成する（実験版）

`--humanoid` を指定すると、FBX の HumanDescription と Prefab の Transform 階層から
`HumanoidRigBuilder.Build(scene)` が `Animator.avatar` を生成する。
人体の関節間に挟まる補助ボーンは、筋肉軸を持たないノードとして保持する。
モデルの骨格は親を先に深さ優先順で並べ、
Prefab 側に同じパスが存在する必要がある。ルートの改名は許容する。
曖昧な同名の兄弟、必須ボーンの欠落、パスの衝突はエラーになる。
最適化で補助ノードを取り除いた後は、元の階層を別に保持した呼び出し元が
`HumanoidRigBuilder.Build(model, editedDescription)` で編集後の記述を照合できる。
最適化済みのシーンにノードを追加する必要はない。
FBX の既定姿勢は `SceneHumanoidAvatar.DefaultPose` に保存し、Prefab の Transform の変更と
HumanDescription の T ポーズをそれぞれ独立に保持する。既定姿勢または FBX の追加ルート・
スケール・親名の設定を保存するシーンは最低 1.72。既定姿勢を持たない .ulac は
シーンの Transform を使う。

```bash
umask 077
stage=$(mktemp -d)
dotnet run -c Release --project src/Unilacrum.Cli -- avatar-geometry \
  /path/to/Project/Assets /path/to/Project/Assets/Avatar.prefab "$stage/human.ulac" --humanoid
bash checks/LocalAvatar/compile-diffuse.sh "$stage/AvatarShader.ulac"
dotnet run -c Release --project checks/LocalAvatar/Writer -- \
  --humanoid "$stage/AvatarShader.ulac" "$stage/human.ulac" \
  checks/LocalAvatar/local-test.json "$stage/AvatarHumanoid.vrca"
bash checks/LocalAvatar/install.sh "$stage/AvatarHumanoid.vrca" /path/to/VRChat/Avatars
```

Animator に割り当てる Avatar は、全骨格と人体骨格の相互参照、左右の指の対応、
関節ごとの回転軸と可動域、人体の重心・向き・スケールを含む。
T ポーズでの関節の向きを親と関節自身の座標系に変換し、筋肉値ゼロの姿勢との差を補正する。
既定の可動域、体重配分などは自作骨格での観測に基づく近似。
ルートモーション用の追加骨格は生成しない。
実機ではロードに加えて、頭・腕・脚の向き、指の曲がり方、身長と接地位置を確認する。

検証用の `bash checks/HumanoidRig/verify.sh` は Unity Editor の公開 API を使う。
自作骨格 6 種について、自作の AssetBundle の Avatar と `AvatarBuilder.BuildHumanAvatar` の
Avatar に `HumanPoseHandler` で中立姿勢、各筋肉の正負、複合姿勢を適用し、
全ボーンの位置と角度を比較する。`--diffuse` を付けると Wine でコンパイルした
シェーダーとスキン、色、画像、UV の読み込みも検査する。ヘッドレス検証では D3D11 の画面描画は確認しない。

#### PhysBone とアニメーションを取り込む

上記の `avatar-geometry` に `--humanoid --playback` を指定すると、リグと再生用のデータを
同じ .ulac に保存する。.NET からは `AvatarPrefab.Import(assets, prefab, includePlayback: true)`
で再生用のデータを取り込み、必要に応じて `HumanoidRigBuilder.Build` でリグを追加する。
プロジェクトの Assets と隣接する Packages から .meta を引き、SDK の型を識別する。
SDK の DLL を読み込んだり、バンドルに収録したりする処理はない。

| 入力 | 取り込む内容 |
| --- | --- |
| VRCPhysBone、VRCPhysBoneCollider | ルート、除外ボーン、力・半径・角度などのカーブ、制限、つかみ、コライダーの相互参照、有効状態 |
| Animator、AvatarDescriptor、VRCStation | Animator の設定、Playable Layers、コントローラーとマスクへの参照、口形、目線、表情メニューとパラメーター |
| .controller、.mask、.asset | レイヤー、パラメーター、入れ子のステートマシン、遷移条件、BlendTree、AvatarMask、SDK のステート動作、サブメニューとアイコン |
| .anim | Humanoid の筋肉・ルート・IK、Transform、BlendShape、表示と PhysBone の切り替え、マテリアルスロット、加算アニメーションの参照ポーズ |
| FBX 内のクリップ（ufbx） | Humanoid の筋肉・ルート・IK、Transform、BlendShape、表示、マスクと加算アニメーションの参照ポーズ |

同じ GameObject に付いた複数のコライダーを区別し、PhysBone のネットワーク ID は
既存の割り当てを保って所有 GameObject ごとに不足分を補う。コントローラーは各レイヤーから
参照されるステートをたどる。複数のステートや BlendTree から使うクリップは 1 個だけ保存する。
古い .anim にバインディングの一覧がなくても、筋肉名などのプロパティから再生先を決める。
同期レイヤー、AnimatorOverrideController、Legacy 形式、イベント、
圧縮回転カーブ、未対応のステート動作は対象外。

検証用の `VRC_PACKAGES=/path/to/Project/Packages bash checks/AvatarPlayback/verify.sh` は、
一時プロジェクトで自作のテスト用 Prefab とコントローラーを作成する。テスト用の骨格と
三角形メッシュを使って YAML から .ulac を経由し、Local Test と同じ Writer で書き出す。
Unity Editor の公開 API でこの自作バンドルを読み込み、PhysBone とコライダーの対応、
パラメーターによる有効状態・表情・材質の変更、マスク、SDK のステート動作、
元のコントローラーと同じ入力でのステート遷移と姿勢を検査する。
VRChat の Local Test でも単体の Humanoid アバターで揺れ物とアニメーションの動作を確認した。

#### 形状確認用の Local Test 版

ルートに AvatarDescriptor があり、自作の `AvatarDiffuse.shader` をコンパイル済みの
`AvatarShader.ulac` が手元にある場合は、以下の手順で Win64 版を生成できる。
上記の `compile-diffuse.sh` で作ったファイルと、Unity Editor を使う
`checks/LocalAvatar/prepare-avatar-shader.sh` で作ったファイルのどちらも使える。

```bash
umask 077
stage=$(mktemp -d)
dotnet run -c Release --project checks/LocalAvatar/Writer -- \
  --geometry /path/to/AvatarShader.ulac /tmp/avatar.ulac \
  checks/LocalAvatar/local-test.json "$stage/AvatarDiffuse.vrca"
bash checks/LocalAvatar/install.sh "$stage/AvatarDiffuse.vrca" /path/to/VRChat/Avatars
```

出力時だけ Animator の Avatar を外し、スキン用のボーン、ウェイトと BlendShape を保持する。
元の .ulac は変更しない。VRCTestMarker を付け、シェーダーを同梱する。
Local Test の Beacon 比較では組み込みシェーダー参照の版だけが展開に失敗した。
この方法で確認できるのは形状と基本色・メイン画像で、Humanoid の追従や元のシェーダーの再現は対象外。

### SDK のビルド中にアバターを .ulac に保存し、独自 Writer で Local Test に出力する

[CaptureAvatar.cs](checks/LocalAvatar/CaptureAvatar.cs) は SDK の公開コールバック
`IVRCSDKPreprocessAvatarCallback` でビルド対象の GameObject を取り込む。
`BuildAndTest` 成功後、音声データの読み込みを待って `pending.ulac` を書き、`built.ulac` に改名する。
SDK が生成した .vrca は読み込まない。

#### SDK プロジェクトの準備

権限のあるアセットの作業用コピーに SDK と Unilacrum の Unity ラッパーを導入する。
`Assets/Editor` に次のファイルを配置する。

- [SerializedObjectCapture.cs](editor/SerializedObjectCapture.cs)
- [CaptureAvatar.cs](checks/LocalAvatar/CaptureAvatar.cs)
- [AvatarCapture.cs](checks/LocalAvatar/AvatarCapture.cs)
- [LocalShaderCapture.cs](checks/LocalAvatar/LocalShaderCapture.cs)
- [AvatarDynamicsCapture.cs](checks/LocalAvatar/AvatarDynamicsCapture.cs)
- [AvatarAudioCapture.cs](checks/LocalAvatar/AvatarAudioCapture.cs)
- [AvatarPlaybackCapture.cs](checks/LocalAvatar/AvatarPlaybackCapture.cs)
- [AvatarControllerCapture.cs](checks/LocalAvatar/AvatarControllerCapture.cs)
- [AvatarAnimationCapture.cs](checks/LocalAvatar/AvatarAnimationCapture.cs)
- [AnimationSampling.cs](src/Unilacrum.AssetBundle/AnimationSampling.cs)

パーティクルを含む場合は [AvatarParticles.shader](packages/io.github.reinas-64892.unilacrum.unity/Editor/VRChat/AvatarParticles.shader) を
`Assets/AvatarParticles.shader` に配置する。検証には Unity 6000.0.67f1 と VRChat SDK
3.11.0-beta.3 を使用した。古い `.ulac` に存在しないコンポーネントを追加するには、
上記ファイルの更新後に SDK のビルドからやり直す。
前処理でレイヤーやマテリアルを生成するパッケージも作業用コピーに導入する。
`ULAC_MISSING_SCRIPTS` が出た場合は、元のシーンに未解決のコンポーネントがある。
SDK ビルドが成功しても、そのコンポーネントが生成するはずのアニメーションは含まれないことがある。

**lilToon を使う場合**は、作業用コピーに手元の lilToon を導入し、Unity 起動時に
`ULAC_SHADER_PROFILE=lilToon` を指定する。次は Linux での実行例。

```bash
umask 077
export ULAC_SCENE=Assets/Avatar.unity
export ULAC_SHADER_PROFILE=lilToon
XDG_DATA_HOME="$(mktemp -d)" "$HOME/Unity/Hub/Editor/6000.0.67f1/Editor/Unity" \
    -batchmode -buildTarget Win64 -projectPath /path/to/working-copy -executeMethod CaptureAvatar.Run
```

ビルド対象の Material を調べ、使用中のパスを Unity の
[CompileVariant](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/ShaderData.Pass.CompileVariant.html)
でコンパイルする。`UsePass` の参照先、ブレンド、ステンシル、描画順、色・数値、MatCap や
マスクを含む Texture2D と UV の拡縮・オフセットも保存する。lilToon 本体はリポジトリに含めない。

Unity 6000.0.67f1、lilToon 2.4.1 の通常・透過・輪郭線・FakeShadow を組み合わせた
Humanoid で、従来の各パス 1 バリアントの出力を VRChat の Local Test にロードし、歩行と外観を確認した。
対象は Win64 / D3D11 の ForwardBase、ForwardAdd、ShadowCaster で、ファーのジオメトリシェーダーも収録する。
現在はステージのキーワードに応じてステレオとシャドウの組み合わせも取得する。
自作サンプルでは 1 ステージにつき最大 6 バリアントをファイル上で照合した。
各バリアントが使う頂点属性、定数バッファー、テクスチャの違いも記録する。
Writer は同じステージで共有できる項目をまとめ、それ以外を各バリアントの設定として出力する。
実機でのステレオ描画の切り替えは未検証。全ライト種別、任意のローカルキーワード、
任意のシェーダーの混在には対応していない。

手元で使用権のある `Assets/` 以下の独自 `.shader` も対象にする場合は
`ULAC_SHADER_PROFILE=project` を指定する。名前付き GrabPass、Standard Unlit 系の
カットアウトにも対応する。Forward 描画を対象とし、Deferred パスは収録しない。
ShadowCaster は `SHADOWS_DEPTH` と `UNITY_PASS_SHADOWCASTER` を明示してコンパイルする。
必要なステージがコンパイルできない場合は取り込みを中止する。
マテリアルに割り当てた 2D RenderTexture はカメラの描画先と共有できる。
生成したアバター用の `scene.pb` は展開時 256 MiB まで。通常の ScenePackage の既定値は 16 MiB。
非圧縮の画像とミップを含むビルド中間データには、読み書きの両方で `ScenePackage.ExtendedAvatarSceneLimit`（1 GiB）を明示できる。Local Avatar の Writer は `--compiled` の場合にこの上限を使う。読み込み時は ZIP のエントリーから直接 Protobuf を解析し、展開サイズを照合する。

**単純な色・拡散画像で試す場合**は `ULAC_SHADER_PROFILE` を設定せず、最初に別の
一時プロジェクトで自作シェーダーをコンパイルし、SDK プロジェクト直下に配置する。

```bash
bash checks/LocalAvatar/prepare-avatar-shader.sh /path/to/working-copy/AvatarShader.ulac
```

この場合も上と同じ `CaptureAvatar.Run` でビルドする。
入力には `ULAC_SCENE` と `ULAC_PREFAB` のどちらか一方を指定する。
シーンを使う場合は有効な VRCAvatarDescriptor が 1 個あるシーンのパスを指定する。
Prefab を使う場合は上の例の `export ULAC_SCENE=...` を
`export ULAC_PREFAB="Assets/Example/Avatar Full.prefab"` に変更する。
空のシーンに Prefab を 1 個配置して同じ SDK ビルドを実行し、そのシーンは保存しない。
非同期処理の終了時に自動で閉じるため `-quit` は付けない。出力先はプロジェクト直下。
既存の同名 .ulac があると開始しない。SDK のテスト出力先を分離するには、
Linux では一時ディレクトリを `XDG_DATA_HOME` に指定する。

階層、メッシュ、スキニング、ブレンドシェイプ、サブメッシュ数を超えるマテリアルスロット、
ビルド済みの Generic / Humanoid Avatar、視点、口形と自動歩行の設定を保存する。
画像は長辺を最大 1024 ピクセルに縮小する。元の画像の名前、読み取り可否、サンプラーと
ミップマップの設定を記録する。読み取り可能な小さい RGBA32 画像以外は
取り込みに描画デバイスが必要。VRCAvatarDescriptor には視線、顔トラッキング、ポートレート、
バージョン、レイヤーと表情への参照を含め、機能を無効にしたままの設定も保存する。
PipelineManager は `blueprintId` を含む固有の 6 項目を記録する。Local Test でもキャプチャした
ID を PipelineManager と Prefab 名に使う。古い `.ulac` などで ID がない場合は
PipelineManager の ID を空にし、Prefab 名にだけ一時 ID を使う。

SDK が一時 Prefab をインポートするときに、最初に処理した複製のスクリプトを再取得する。
前処理後に SDK が設定する `animationHashSet`、`fallbackStatus`、制約の実行順もここで更新される。
インポート通知がない場合は警告を出し、前処理時点の値を使う。以前の `.ulac` で省略された値を
取り込むには、キャプチャ用スクリプトを更新して SDK のビルドからやり直す。

#### Playable Layers と表情メニュー

SDK の前処理後に Animator と VRCAvatarDescriptor が参照するコントローラーを取得する。
Humanoid の Base、Additive、Gesture、Action、FX と、Sitting、T-Pose、IK Pose について、
既定指定かカスタム指定かを保ち、コントローラーと AvatarMask の参照を保存する。
カスタム指定がない場合は従来どおり SDK の既定レイヤーを使う。

- AnimatorController のパラメーターと初期値、レイヤー、入れ子のステートマシン、遷移条件、
  Any State、Entry、Exit、1D・2D・Direct の Blend Tree、モーション時間のパラメーターに対応する。
- AnimationClip は Humanoid の筋肉、Transform、表示切り替え、表情、マテリアルの数値、
  音量、PhysBone やパーティクルの設定などを数値カーブで保持する。
  重み付き接線のあるカーブは Unity でクリップのフレームレートに合わせて再サンプリングする。
  `m_UseHighQualityCurve` がオフのときはキーの間隔に応じてフレームごとの値を記録し、
  クリップを切り出した位置のルート姿勢や筋肉の変化量にも同じサンプルを使う。
  加算参照クリップから指定時刻の値を取得し、参照側にない Animator や BlendShape のチャンネルは 0 とする。
- Renderer のマテリアルスロットを切り替えるキーは時刻と参照先を保持する。
  初期状態では使わないマテリアルと画像も収録し、同じマテリアルを複数のキーで共有できる。
- 表情メニュー、サブメニュー、アイコン、Expression Parameters と、
  トラッキング・レイヤーの制御、Locomotion Control、Parameter Driver、Temporary Pose Space を保持する。

同期レイヤー、AnimatorOverrideController、Legacy、アニメーションイベント、
マテリアル以外のオブジェクト切り替え、任意の StateMachineBehaviour には対応していない。

#### 音声

AudioSource の音源、音量、ピッチ、ループ、自動再生、距離減衰カーブと
VRCSpatialAudioSource のゲイン、距離、半径などを取得する。
取り込み時の AudioClip は `Decompress On Load` のモノラルまたはステレオを使う。
バックグラウンド読み込みにも対応する。読み込めたサンプルを PCM16 に変換し、
複数の AudioSource が同じクリップを参照する場合は一度だけ収録する。
圧縮データのままの取り込み、Streaming、Ambisonic、AudioMixerGroup への接続には対応していない。

#### SDK ビルド中に取得するコンポーネントと参照

SDK のコールバックで非アクティブな子も取得し、各ノードの `AvatarComponent.*` に保存する。
Unity の制約がすでに VRC 形式に変換されていれば、変換後の型と設定を保存する。

| 対象 | 保存する設定の例 |
| --- | --- |
| Camera | 有効状態、投影、画角、クリップ面、描画範囲、背景色、カリングマスク、出力先 |
| Light | 種類、色、強度、照射角、影、カリングマスク、Cookie |
| VRCStation | 着席と移動の設定、乗降位置、専用または共有の AnimatorController |
| Rigidbody / SpringJoint / BoxCollider | 質量、重心、慣性、接続先、アンカー、ばね、減衰、破断条件、衝突設定と形状 |
| ParticleSystem / ParticleSystemRenderer | 放出量、バースト、カーブ、グラデーション、テクスチャシート、放出元のスキン、サブエミッター、マテリアル、頂点ストリーム |
| VRCPhysBone / VRCPhysBoneCollider | 対象ボーン、除外ボーン、力と制限のカーブ、衝突相手と判定形状、操作の許可設定 |
| Unity / VRC の制約 | Position、Rotation、Scale、Parent、Aim、LookAt の参照先、重み、オフセット、対象軸 |
| VRCContactSender / VRCContactReceiver | 判定形状、対象、タグ、受信パラメーター |
| VRCHeadChop / VRCAvatarDescriptor | 頭部の対象ボーン、身体のコライダー設定、アバター内のネットワーク ID と GameObject の対応 |

`ULAC_SHADER_PROFILE=lilToon` では通常のマテリアルに加え、検証した Standard Unlit 系の粒子用設定を
自作の D3D11 パスで描画する。頂点色、画像、通常のアルファブレンド、発光色とカメラ距離によるフェードを使う。
元のシェーダーとの画素単位の一致、ソフトパーティクル、歪み、フレーム補間には対応していない。
単純な拡散画像の構成では粒子にも AvatarDiffuse を使う。

Unity の制約が別の Prefab アセット上の Transform を参照する場合、参照先とその祖先を
アバター階層の外に収録する。Transform だけで構成された通常の Prefab は子も含めて階層を保持する。
同じ参照先を使う制約はこの Transform を共有する。
これにより、アバターを動かしてもワールド固定の基準が動かない。

2D RenderTexture は寸法、カラー・深度形式、アンチエイリアス、サンプラーなどの設定を保持し、
実行時に描画する。取り込み時の映像は保存しない。マテリアルとの接続には
`ULAC_SHADER_PROFILE=project` または `lilToon` を使う。Sprite、Force Field、PhysicsMaterial、
ArticulationBody など未対応の参照を含む場合はエラーになる。

#### Unity Editor を起動せずに再ビルドする

```bash
bash checks/LocalAvatar/write-avatar.sh /path/to/working-copy/built.ulac dist/local-avatar/Avatars
```

この工程は .NET だけで実行できる。Win64 向けに新しい識別子で圧縮し、成功時のみ
`UnilacrumAvatarDirect.vrca` を置き換える。上記のリンクを設定した場合は SDK Test Avatars
から `UnilacrumAvatarDirect` を選ぶ。非公開データを含む .ulac と .vrca は共有・コミットしない。
Writer はコンポーネント数のほか、レイヤー、状態、クリップ、数値カーブ、
マテリアル切り替えのカーブとキー、メニュー、音源などの件数を表示する。
`ExternalTransforms` は祖先を含む外部 Transform 数、`ExternalParentSources` は
ParentConstraint から外部への参照数を表す。`RenderTextures` は描画先の数、
`ShadowCasters` は取得したシェーダーの ShadowCaster パス数を表す。
Local Test ではログの `CacheComponents` の ParticleSystems と AudioSources を照合する。
さらに、歩行、表情メニュー、ギミックの音、AFK への移行と解除での見た目を実機で確認する。

自作の Humanoid でこの経路を検査するには次を実行する。

```bash
export VRC_PACKAGES=/path/to/UnityProject/Packages
bash checks/LocalAvatar/verify-humanoid.sh
bash checks/LocalAvatar/verify-humanoid.sh --shaders
```

一時プロジェクトに骨格とスキン付き三角形を作成し、SDK ビルド、.ulac への保存、
独自 Writer での出力まで実行する。その場で作った独自出力だけを Unity Editor の公開 API で開き、
ボーン、視点、口形、既定とカスタムのレイヤー、変形、追加マテリアルと画像を確認して `HUMANOID_DIRECT_OK` を出す。
`ULAC_PRIVATE_FIELDS_OK` は非公開のシリアライズ対象フィールド、
`ULAC_SCRIPT_FIELDS_OK` は SDK の設定、`ULAC_PLAYER_FIELDS_OK` は Animator、Renderer、Mesh、
Material、コントローラーとシェーダーの追加設定を Writer に渡す前に検査した結果。
`HUMANOID_SERIALIZED_SETTINGS_OK` は再ロード後にも非既定の設定と参照先を確認した結果。
[自作 AssetBundle のバイナリ比較](checks/AvatarUpload/README.md#assetbundle-のバイナリ比較) には
TypeTree とレコード単位の一致件数、残る差をまとめた。
`HUMANOID_MOTION_OK` は元のコントローラーと独自出力に同じ入力を与え、遷移先、位置と腕の角度を比較した結果。
`HUMANOID_EXPRESSIONS_OK` はサブメニュー、アイコンとパラメーターを検査した結果。
`HUMANOID_PLAYBACK_OK` は FX の状態とモーション時間に応じた表示、表情、音量、PhysBone と放出の変化、
`HUMANOID_MATERIAL_SWAP_OK` は 2 スロットのマテリアル切り替えと復帰を確認した結果。
`HUMANOID_AUDIO_OK` は自作のモノラルとステレオの全サンプル、共有参照、距離減衰と空間音響設定を確認した結果。
`HUMANOID_DYNAMICS_OK` は同じ GameObject 上の 2 個の Collider、PhysBone とそのネットワーク ID、
非アクティブな受信側を含む Contact、HeadChop と頭部のコライダー設定、
VRC の全 6 制約と 17 番目のソースまでを確認した結果。
`HUMANOID_ANCHORS_OK` はアバター外で共有する ParentConstraint の参照先と位置、
`HUMANOID_PHYSICS_OK` は SpringJoint の接続先、ばね、破断条件と BoxCollider、
`HUMANOID_STATIONS_OK` は 2 個の Station の乗降位置と共有コントローラーを検査し、
着席用アニメーションを 0.5 秒再生して座標を確認した結果。
`HUMANOID_MONITOR_OK` は Camera、Light、Cookie と RenderTexture の設定を検査する。
`--shaders` ではカメラの出力先とマテリアルの入力が同じ RenderTexture を参照することも検査する。
`HUMANOID_PARTICLES_OK` はスキンを放出元にした粒子を 0.5 秒シミュレートし、
放出数、サイズと透明度の変化、サブエミッター、共有リソースを検査した結果。
`--shaders` は自作の Humanoid を Prefab として保存してから取り込む。
自作の [AvatarLayers.shader](checks/LocalAvatar/AvatarLayers.shader) を使い、
lilToon をインストールせずに同じパス取得処理を通す。粒子を含む 3 個の Shader で画像を共有し、
マスクの UV、描画順、ブレンド、ジオメトリステージ、ステンシル、名前付き GrabPass、
ShadowCaster と `UsePass` の参照先が正しければ
`HUMANOID_SHADERS_OK` も出す。どちらの検査も実機の Local Test は更新しない。
