# Unilacrum

外部の C# アプリと Unity の間でシーンやアセットを交換し、必要に応じて Unity のソースファイルも原形のまま保管できるライブラリ。

初期設計案。以下の API、拡張子、対応範囲は提案段階にある。

## 二つの使い方

| 用途 | 入力と出力 | 保証するもの |
| --- | --- | --- |
| 交換（Import / Export） | 外部データや Unity オブジェクト ↔ 共通シーンモデル ↔ 交換用 .ulac | 対応する値と参照関係。原本は不要 |
| 保管（Pack / Unpack） | YAML・FBX・.meta ↔ 保管用 .ulac | 未編集のファイルの相対パスと全バイト |

両方とも同じコンテナを使い、目録の種別で区別する。交換用データを保管用として復元しようとした場合は、原本がないことを明示して失敗する。保管用から交換用への変換は、対象形式に対応する Importer がある場合だけ行う。交換用データの変更は保管済み原本に波及しない。

**AssetBundle は出力専用とする。** 既存 Bundle の読み込み、解析、展開、変換、デシリアライズは実装しない。テストでも生成物をロードしない。入力は対応するソース形式に限定する。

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
var result = UnityScene.Export(scene, parentTransform, LossPolicy.Strict);
// 逆方向には生成したルート以下を取り込む。
var captured = UnityScene.Import(result.Root, LossPolicy.Strict, result.IdMap);
ScenePackage.Write(returnStream, captured.Document);
```

この例では Room の子として Lamp という名前の空の GameObject ができる。名前から Light コンポーネントを推測しない。初期版の出力先は実行中のシーンとし、Prefab や .unity ファイルへの永続化は別機能とする。

### 最小の共通モデル

- SceneDocument は複数のルートを許す。各 SceneNode は文書内で一意の文字列 ID、名前、親 ID、兄弟順、ローカル位置・回転・スケールを持つ。名前が同じでも ID で区別する。Unity の GUID や fileID は要求しない。
- 座標は左手系、Y 上、Z 前、距離はメートル。回転は単位クォータニオンの xyzw 順。異なる座標系からの変換は各アダプターが担当する。親を設定してからローカル値を適用する。
- ID 重複、親の欠落、循環、非有限値は生成前に拒否する。Strict では未対応の要素もエラーにし、AllowLoss では省略した項目と対象 ID を診断結果に残す。途中で失敗した場合は今回生成したオブジェクトだけを破棄する。
- Unity への出力結果は ID と生成オブジェクトの対応表を返す。再取り込み時に対応表を渡せば ID を再利用できる。対応表がない場合は新規採番し、階層と値の一致を保証範囲とする。
- 次の拡張は Mesh と Material。ノードから共有リソースを ID で参照し、まず三角形メッシュと単色マテリアルで可視化を検証する。FBX の原本保存と FBX からのメッシュ抽出は別々に対応する。

## 依存関係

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

保管用では原本を正とし、構文木は原本から再生成可能にする。初期版は読み取り専用。将来の編集 API は対象の字句だけを置換し、再解析に成功した時点で原本・構文木・ハッシュをまとめて更新する。最初の編集対象は単一行のスカラーに絞り、安全に表現できない変更はエラーにする。構文木だけからの全面再出力は後続課題とする。

形式のメジャーバージョンが未知なら拒否する。Protobuf のフィールド番号は再利用しない。展開前にパスの逸脱、重複、大小文字の衝突、リンク、サイズ上限を検査し、ハッシュを検証した一時出力だけを確定する。既存ファイルは上書きしない。

## Unity 固有の扱い

- 拡張子と内容を照合する。`.yaml` は通常の YAML も許容し、`.asset` と `.mat` は Unity のテキスト形式を対象にする。バイナリ版 `.asset` は初期対象外。FBX は初期版ではバイナリ FBX に限定する。
- [UnityYAML](https://docs.unity3d.com/6000.0/Documentation/Manual/UnityYAML.html) のディレクティブ、複数文書、`--- !u!21 &2100000` などのヘッダーを分離して扱う。汎用 YAML ライブラリの採否は実ファイルで検証する。未対応構文を黙って捨てない。
- [アセットのメタデータ](https://docs.unity3d.com/2022.3/Documentation/Manual/AssetMetadata.html)には GUID とインポート設定がある。アセットと親フォルダーの `.meta` も独立した原本として保存する。欠落時は pack で警告し、復元時に欠落分を勝手に生成しない。
- 参照は同一ファイル内の fileID と、外部の GUID + fileID を区別する。たとえば `.mat` が FBX 内のサブアセットを指す場合、GUID だけでは対象を特定できない。参照候補の抽出は診断用とし、文字列の一括置換はしない。

## 将来の AssetBundle 出力

Unity レスでの直接生成は対象外とする。将来は Unity 側の独立した Editor 拡張が、復元または永続化したアセットを入力に [BuildPipeline.BuildAssetBundles](https://docs.unity3d.com/ja/6000.0/ScriptReference/BuildPipeline.BuildAssetBundles.html) を呼ぶ構成を想定する。初期版には Editor 拡張も build コマンドも含めない。

## 開発順と受け入れテスト

1. **外部 C# での交換** — 原本なしで親子を作成し、メモリ上の Stream で往復する。ID、名前、兄弟順、ローカル変換を比較し、循環参照や破損入力を拒否する。Unity 未導入の環境でビルドとテストが通ることを確認する。
2. **Unity ラッパー** — 同じデータを指定した親の下に配置し、再取り込みする。親に回転とスケールがある場合もローカル値が維持されること、未対応要素の診断と失敗時の後始末を検証する。
3. **可視化** — 外部で生成した三角形を Unity に表示し、頂点、面の向き、色、共有参照を検証する。
4. **原本の往復と YAML 変換** — YAML、.mat、.asset、FBX、.meta のバイト一致を確認する。別途、対応する Unity YAML の型ごとに原本なしでの出力と再取り込みを検証する。
