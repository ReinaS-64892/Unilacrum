# 自作 Humanoid で SDK 版と独自 Writer 版を比較する

Unity 6000.0.67f1、Windows x64、VRChat SDK Avatars 3.11.0-beta.3 で確認した。
**どちらの構成も、両方の Prefab をロードできた。** アバター内のコンポーネントの型、個数、取り付け先、同じ GameObject 上の並び順が一致した。
最小構成にも SDK 固有の型情報とシリアライズされた値が入っていた。ロード後は Descriptor のバージョン情報と PipelineManager の値に差があった。

## 再現手順

Windows Build Support のある上記 Unity Editor と .NET SDK を使い、リポジトリ直下で実行する。

```bash
# VRChat SDK の com.vrchat.base と com.vrchat.avatars が入ったディレクトリを指定する
VRC_PACKAGES=/path/to/Packages bash checks/AvatarUpload/verify.sh --compare
```

[HumanoidSample](../LocalAvatar/HumanoidSample.cs) が一時プロジェクトに 2 シーンを作る。
`basic` は自作の骨格、三角形のメッシュ、テクスチャとマテリアル 1 個、Animator、PipelineManager、VRCAvatarDescriptor を持つ。
`full` は同じアバターにギミックや追加マテリアルを設定する。外部のアバターや既存の Bundle を指定する引数はない。
ビルド先には固定のテスト用 ID を使う。ID の予約、アップロード、VRChat の起動は行わない。

各シーンにつき [SDK の公開 API](https://creators.vrchat.com/sdk/public-sdk-api/) で `Build` を 1 回実行する。
[比較用コールバック](CompareBuild.cs) は、同じビルドの前処理でキャプチャした抽象表現から Writer が出力したファイルと、
`OnSdkBuildSuccess` で通知された SDK の出力を比較する。通常のメニューからのビルドには、この比較用コードは入らない。

一時プロジェクトに `basic.json` と `full.json`、それぞれのキャプチャ `.ulac` を保存する。パスと差のある値は端末に表示される。
JSON には入力時、キャプチャ直前の SDK コールバック、SDK 版のロード後、Writer 版のロード後の 4 段階を記録する。
両方とも [AssetBundle.LoadFromFile](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetBundle.LoadFromFile.html) を使い、
Prefab を読み込んで [UnloadAsync](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetBundle.UnloadAsync.html) の完了を待つ。
この環境では両方の `.vrca` で `GetCRCForAssetBundle` から検査用の値を得られず、`crcChecked` は false だった。

## Editor でロードした結果

| 確認項目 | 最小構成 | フル構成 |
|---|---:|---:|
| アバター内の Transform | 23 | 72 |
| コンポーネントの種類と総数（Transform を含む） | 5 種、27 個 | 27 種、106 個 |
| 欠損スクリプト | 0 | 0 |
| 有効な Humanoid、リップシンク用メッシュ参照 | 両方正常 | 両方正常 |
| 基本レイヤーと特殊レイヤーの数 | 5、3 | 5、3 |
| ネットワーク ID 数 | 0 | 1 |
| Local Test 用マーカー | なし | なし |

フル構成では PhysBone、Contact、VRC の制約 6 種、Unity の ParentConstraint、パーティクル、Station、
Rigidbody、SpringJoint、BoxCollider、Camera、Light、AudioSource がロードされた。
前処理で PhysBone のある `Dynamics` に割り当てられたネットワーク ID は、割り当て先も値も両方の出力で一致した。
カメラから RenderTexture への参照、音声 2 クリップのフレーム数、カスタムレイヤーのコントローラーとマスクの有無も一致した。
描画や再生結果はこのテストの判定に含めない。

| 項目 | SDK 版 | Writer 版 |
|---|---|---|
| Descriptor の `unityVersion` | `6000.0.67f1` | 空 |
| Descriptor の `sdkVersion` | `3.11.0-beta.3` | 空 |
| PipelineManager の `assetBundleUnityVersion` | 空 | `6000.0.67f1` |
| PipelineManager の `fallbackStatus` | 最小 3、フル 1 | 両方 0 |
| 外部制約の参照先ツリー（フル） | ルートと子の 2 個 | ルート 1 個 |
| 体とパーティクルのメッシュ（フル） | 同じ Mesh を参照 | 別々の Mesh を参照 |

- Descriptor のバージョンは SDK の前処理時点で既に入っていた。[キャプチャ](../LocalAvatar/AvatarCapture.cs) の対象から外れており、[Writer](../../src/Unilacrum.AssetBundle/AvatarDescriptorWriter.cs) が空文字を書く。
- `fallbackStatus` はキャプチャ時点では両構成とも 0 だった。SDK 完成版の値は構成によって異なる。現行の抽象表現は PipelineManager の型だけを記録する。[Writer](../../src/Unilacrum.AssetBundle/PrefabBundleWriter.cs) は送信先 ID と Unity バージョンを書く。
- [外部参照のキャプチャ](../LocalAvatar/AvatarDynamicsCapture.cs) は姿勢に必要な参照先と祖先を残す。このサンプルでは未参照の子が省かれる。[メッシュの割り当て](../../src/Unilacrum.AssetBundle/PrefabPlan.cs) は、スキニング用の変形情報を持つメッシュとパーティクルから参照されるメッシュを分ける。

## 出力形式の差

以下は、この比較用に生成した自作データに限った個別の計測値。SDK 版は Unity Editor が出力したファイルの構造を確認し、
Writer 版は同じ `.ulac` から再出力する際のレコードと圧縮前のサイズを計測した。
`--compare` は公開 API で検証できる範囲を繰り返す。ファイル形式を解析するコードは含めていない。
ロード後の `SerializedObject` には、ファイル上で省略されたフィールドも SDK 側の初期値で現れ得る。

| 項目 | 最小 SDK | 最小 Writer | フル SDK | フル Writer |
|---|---:|---:|---:|---:|
| ファイルサイズの一例（バイト） | 16,792 | 34,498 | 46,707 | 97,088 |
| 圧縮前の SerializedFile（バイト） | 159,028 | 148,320 | 509,744 | 520,096 |
| 音声用リソース（バイト） | 0 | 0 | 53,312 | 53,248 |
| 全オブジェクト数 | 58 | 58 | 236 | 235 |
| プリロード対象 | 57 | 57 | 235 | 234 |
| 型数（スクリプトを含む） | 13 | 13 | 45 | 45 |
| MonoScript 数 | 2 | 2 | 20 | 20 |
| MonoBehaviour レコード数（メニュー等のアセットを含む） | 2 | 2 | 23 | 23 |

どちらも UnityFS 8、SerializedFile 22、Windows x64、TypeTree あり、外部ファイル参照 0、Prefab 1 個。
ルート名とコンテナパスはどちらもテスト用 ID と毎回変わる 10 桁の数値を使う。
本文は SDK 版が LZMA、Writer 版が LZ4HC で、圧縮後のバイト数はビルドごとにも変わる。
フル構成の圧縮前の合計は 563,056 バイトと 573,344 バイトで、差は約 1.8%。
[Unity の圧縮形式](https://docs.unity3d.com/6000.0/Documentation/Manual/assetbundles-compression-format.html)も参照。

### 型とフィールド

- **Unity 標準型**のレイアウト識別子は最小構成で 11/11、フル構成で 22/25 が一致した。
  フル構成では `ParticleSystem` の `CustomDataModule` 配下に 40 行の差があり、`ParticleSystemRenderer` と `ParentConstraint` にはフィールドのアライメント指定の差があった。
- **SDK スクリプト**は、アセンブリ名から拡張子を除くとアセンブリ名・名前空間・クラス名の組が全件一致した。
  `MonoScript.m_AssemblyName` は SDK 版で `.dll` 付き、Writer 版で拡張子なし。
  型テーブル上のスクリプト識別子とレイアウト識別子は、最小 2 型、フル 20 型の全件で異なった。
  同じフル構成を SDK で再ビルドした場合には 45 型の識別子は変化しなかった。
- **VRCAvatarDescriptor** の TypeTree は SDK 版が両構成とも 642 行、Writer 版が最小 337 行、フル 345 行。
  カメラ位置、視線、表情トラッキング、アニメーション設定などに省略がある。
- **PipelineManager** の固有フィールドは SDK 版で 6 個、Writer 版で 2 個。
  `launchedFromSDKPipeline`、`completedSDKPipeline`、`contentType`、`fallbackStatus` が Writer 版にない。
  ロード後の最初の 2 項目はいずれも false、`contentType` は 0 で一致した。
- **VRCPhysBone** は SDK 版に Inspector の折りたたみ状態やギズモ表示など 11 項目が多かった。

最小構成ではパーティクルと制約を外しても SDK 固有の 2 型の差が残る。両型の互換性を検証する際は、
前処理で取得できるバージョン情報と、その後に変わる値を区別する必要がある。
今回の差だけから VRChat がどの項目を検査したかは判断できない。
[VRChat のサーバー側のセキュリティチェック](https://help.vrchat.com/hc/en-us/articles/31264259544211-My-avatar-is-showing-Security-Checks-Failed)の合否はこのテストの対象外。
