<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# Phase 7・8 — 独自 AssetBundle 出力の基盤

対象は Unity 6000.0.67f1、StandaloneLinux64、StandaloneWindows64、Android、iOS。
このライブラリは Unity に依存しない。Transform 階層、静的メッシュ、スキニングや BlendShape を持つ Prefab を
SceneDocument から直接生成する。[Editor 経路](../../editor/BundleBuilder.cs)は比較用に維持する。

## モバイル出力

`PrefabBundleWriter.Write` のターゲットに `BundleTarget.Android` または `BundleTarget.iOS` を指定する。
SerializedFile のターゲット値は Android が 13、iOS が 9。
通常の Prefab は両端末で画像圧縮が有効になる。AvatarProfile を渡す場合は CompressTextures に従う。

- 自動設定の RGBA8 は ASTC 6×6。AvatarTexture の m_TextureFormat が 48〜53 の場合は
  4、5、6、8、10、12 の各正方形ブロックを使用する。旧形式 54〜59 も同じ順に変換する。
  その他の明示指定では RGBA8 をそのまま保持する。RGBAHalf は非圧縮のまま保持する。
- [ネイティブ版](../../native/texture/build.sh)の astcenc を使用する。各 mip を独立に圧縮し、
  端の部分ブロックも 16 バイトで格納する。BC3 の法線用チャンネル変換は行わない。
  Unity 6000.0.67f1 Editor で両端末向けの LZ4 Prefab を読み込み、256×256 の画像の
  ASTC 6×6、9 mip と先頭画素を確認した。端末での表示は未確認。
- `AvatarBundleWriter.Write(output, scene, profile, target)` は Android / iOS の最小構成に対応する。
  iOS は VRChat/Mobile の Toon Lit と Diffuse に試験対応する。SDK の宣言と依存関係を確認し、
  [Prefabs の変換処理](../Unilacrum.Prefabs/ShaderLabCompiler.Metal.cs) で SDK の CGPROGRAM から
  ForwardBase を 1 Pass 出力する。[サブモジュールからビルドした変換ツール](../../native/metal/README.md) と
  ビルトインの CGIncludes が必要。Diffuse は SDK の Surface Shader 関数に入口を補う。
  組み込みのフォールバック 2 件は Mobile/Diffuse のプログラムを共有する。
  `ULAC_TEST_METAL="$PWD/native/metal/bin/host" dotnet test tests --filter FullyQualifiedName~MetalShaderTests` で
  自作 HLSL の変換を検証する。macOS では xcrun で iOS 向けのコンパイルも行う。
  影、追加ライト、キーワード別のバリアントは含まない。実機の表示は未検証。
  Android ではさらに VRChat/Mobile の Toon Standard、Toon Lit、Diffuse、MatCap Lit、Bumped Diffuse、Standard Lite を使った
  メッシュに対応する。Prefabs が SDK 宣言から生成した Pass なしの Shader と全フォールバックを必要とする。
  組み込みの Legacy Shaders/Diffuse と VertexLit は依存先としてのみ扱う。
  3 引数の呼び出しは従来どおり Win64。Android Local Test には別途
  `LocalAvatarWriter.WriteCompiled` に Android を指定し、出力名を `.android.vrca` で終える。
  iOS の Local Test は未対応。Win64 の AvatarPacking、D3D11 シェーダーは
  モバイル出力に使用できない。[SDK 出力の比較](../../checks/MobileBundle/README.md)を参照。
  [Android のサイズ制限](https://creators.vrchat.com/avatars/avatar-size-limits/)に合わせ、
  Android アバターの上限を圧縮後 10 MiB、展開時 40 MiB とした。
  iOS では既存の Writer の上限（200 / 500 MiB）を維持している。SDK の受理条件は未検証。

## 公開資料と採用範囲

- [Unity 6 の AssetBundle 概要](https://docs.unity3d.com/6000.0/Documentation/Manual/AssetBundlesIntro.html)
  に沿って、オブジェクトを保持する SerializedFile と外側のアーカイブを分ける。
  対象は単一 Prefab、単一 SerializedFile。音声がある場合は同じアーカイブに音声用のリソースも格納する。
- [Unity 6 の圧縮形式](https://docs.unity3d.com/6000.0/Documentation/Manual/assetbundles-compression-format.html)
  に合わせ、非圧縮、128 KiB 単位の LZ4、一括圧縮の LZMA に対応する。
  アップロード用の Writer は `BundleCompression.LzmaAuto`、Local Test 用は既定で `BundleCompression.LzmaFast` を使う。
  SerializedFile と音声用リソースを連続した 1 ブロックとして LZMA で圧縮し、ブロック表には LZ4HC を使う。
  自作データで確認した Unity 6000.0.67f1 の既定設定に合わせ、辞書サイズは 512 KiB とした。
  ライブラリの `BundleCompression.Lz4HC` はデータとブロック表の両方を高圧縮モードで圧縮し、
  元より小さくなる場合にのみ圧縮結果を採用する。
- [UnityFS の非公式な公開形式記述](https://reverseengineering.wiki/index.php/Format%3AUnity_asset_bundle_%28UnityFS%29)
  を参考に、ビッグエンディアンのヘッダー、ブロック表、ディレクトリ、データ部の順で書き出す。
  フォーマット版 8、16 バイト境界、非圧縮の表、ゼロのハッシュ欄、ノードフラグ 4 は
  最小構成で対象 Editor が受理した設定。
- [ContentBuildInterface.WriteSerializedFile](https://docs.unity3d.com/ja/current/ScriptReference/Build.Content.ContentBuildInterface.WriteSerializedFile.html)
  は公式資料で内部用とされており、使用しない。

## LZMA の圧縮設定

| `BundleCompression` | 本文 | ブロック表 |
| --- | --- | --- |
| `Lzma` | 従来の C# 版 LZMA SDK | LZ4HC レベル 9 |
| `Lzma7Zip` | インストール済みの 7-Zip が必須 | LZ4HC レベル 12 |
| `LzmaAuto` | 7-Zip が見つかれば `Lzma7Zip`、なければ `Lzma` | 選択した方式に従う |
| `LzmaFast` | 7-Zip の速度優先設定（レベル 1、fast bytes 32）、なければ `Lzma` | 7-Zip 使用時はレベル 12 |
| `LzmaParallel` | 7-Zip の従来の圧縮設定で 2 スレッドを指定、なければ `Lzma` | 7-Zip 使用時はレベル 12 |

Local Test 用 Writer は `ULAC_LOCAL_LZMA` で設定を選べる。
`none`（既定）は UnityFS のブロック表と本文を非圧縮で書き出す。ファイルサイズが増えるため空き容量に注意する。
Windows 向けの非圧縮 Local Test では、複数コアが使える場合にメッシュ、アニメーションクリップ、
コンパイル済みシェーダーのレコードを最大 6 並列で生成する。型と PathID の割り当て、最終的な出力順は直列時と同じ。
全テクスチャが RGBA8 のまま出力できる場合は、ミップチェーンをシーンから出力先へ直接書き込む。
`fast` は `LzmaFast`、`compact` は `LzmaParallel`、`classic` は従来の `LzmaAuto`。
`fast` と `compact` は 7-Zip に `-mmt=2` を渡す。実際の並列度は圧縮方式による。
`fast` ではファイルが大きくなることがある。アップロード用の設定は変わらない。

Local Test のシェーダープログラムは UnityFS の圧縮とは独立した LZ4 ブロックを使う。
`ULAC_LOCAL_SHADER=literal`（既定）は一致探索を省き、LZ4 のリテラルだけで元のバイト列を格納する。
`ULAC_LOCAL_SHADER=cache` はプログラムの内容をキーに LZ4HC の結果をキャッシュする。
保存先はユーザーキャッシュの `Unilacrum/shader-lz4`。破損時は再圧縮する。
`classic` は毎回 LZ4HC で圧縮する。`cache` でも `ULAC_SHADER_CACHE=0` の場合は毎回圧縮する。

Windows は Program Files と Program Files (x86) の `7-Zip/7z.exe`、それ以外は
`/usr/bin/7zz`、`/usr/bin/7z`、`/opt/homebrew/bin/7zz`、`/usr/local/bin/7zz`、`/usr/local/bin/7z` を順に確認する。
任意の場所にある場合は `ULAC_7ZIP` に信頼できる実行ファイルの絶対パスを指定する。
`ULAC_7ZIP=managed` で自動検出を無効にできる。明示したパスが無効な場合や圧縮に失敗した場合は中止する。
`Lzma` はこの環境変数の影響を受けない。

[SevenZipLzma](SevenZipLzma.cs) は今回生成した本文を標準入力に送り、ZIP の LZMA 方式で圧縮する。
辞書 512 KiB、Fast Bytes 64、シングルスレッドを指定し、標準出力からプロパティ 5 バイトと終端付き LZMA1 ストリームだけを使う。
ZIP のヘッダーや日時は UnityFS に入らない。中間 ZIP はディスクに書き込まない。
[7-Zip のライセンス](https://www.7-zip.org/license.txt)は主に LGPL 2.1 以降で、一部に BSD 条項や unRAR の制限がある。
7-Zip 本体のコードや実行ファイルは同梱しない。

同じビルドで圧縮前のデータが一致した場合の[比較結果と検査手順](../../checks/AvatarUpload/README.md)を参照。

## 現在の出力と検証

1. PrefabPlan は SceneDocument.Validate の親優先順で GameObject と Transform を採番する。
   0 は参照なし、1 は Bundle 用に予約する。Mesh と Material は種類別に初出時に採番し、
   同じリソースへの参照を再利用する。ID はこの計画内だけで有効。
   アバター出力では計画内の ID を符号付き 64 ビットの非連番 PathID に変換する。
   SDK の一時 Prefab と同じビルドの識別子を確認できた場合は、[ファイル内の識別子と CAB 名の計算](PathID.md)を使う。
   未確認のオブジェクトには従来の安定した ID を割り当てる。予約値や他の ID と衝突した場合は中止する。
   オブジェクト表、スクリプト表、ローカル参照に同じ変換を適用し、外部参照と 0、1 は維持する。
   オブジェクト表、スクリプト表、プリロード表のローカル参照は符号付き PathID 昇順にする。
   本文は MonoScript を先頭にまとめて各グループを同じ順に並べ、各レコードを 16 バイト境界から始める。
   型表は本文での初出順に並べ、型番号とスクリプト番号をそれぞれの表に合わせて付け直す。
   TypeTree は[自作サンプルで確認した共通文字列](../../checks/AvatarUpload/README.md)を参照し、
   未確認の文字列は各型のローカル文字列表に格納する。
   パーティクル、表情メニュー、アニメーションだけが参照するリソースも事前読み込みに含め、
   全 ID と出力レコードの対応を検査する。
   複数ルート、汎用コンポーネント、外部描画参照、未展開 Prefab、シーン設定を拒否する。
2. リポジトリ直下で `bash checks/test-bundle.sh Win64` または `bash checks/test-bundle.sh Linux64`
   を実行すると、一時ディレクトリの *.plan.json に採番結果が残る。
   compatibility.json の unilacrum-none / unilacrum-lz4 / unilacrum-lzma が独自出力を含む比較。
3. PrefabBundleWriter は SerializedFile v22 の型表、オブジェクト表、AssetBundle、GameObject、
   Transform、MeshFilter、MeshRenderer、MeshCollider、SkinnedMeshRenderer、Mesh、Material、Texture2D、Camera、Light を生成する。型名・フィールド名は各 TypeTree 内で管理する。
   UnityFsWriter は SerializedFile と、必要に応じて音声用の `.resource` を格納する。
   全ブロックをメモリに保持するため小規模な実験向け。
   LZ4 と LZ4HC では圧縮で縮まないブロックをそのまま格納する。

## 形式確認と制約

空の一時プロジェクトで自作 Root と Room を Unity Editor でビルドし、出力側の配置を確認した。
非公開アセット、VRCSDK、既存の配布 Bundle は使用していない。読み込みや解析を行うライブラリは提供しない。
型ツリーを省いた出力は Editor が拒否したため、使用するクラスの型ツリーを独自に組み立てる。
Unity 標準クラスの型ハッシュは型名、項目名、サイズ、配列指定、バージョン、整列指定から計算する。
[Unity の形式資料](https://github.com/Unity-Technologies/UnityDataTools/blob/main/Documentation/command-serialized-file.md)
にある Unity 6.0 の型識別用 MD4 を使う。アーカイブ識別子は生成ごとに変わる。
[TypeTreeTests](../../tests/TypeTreeTests.cs) は自作サンプルで確認した型識別子を期待値として使う。
シリアライズ対象のルート名は英数字・ハイフン・アンダースコアに限定する。

通常の Prefab の静的な三角形メッシュは頂点データをファイル内に格納し、法線、接線、頂点色、UV0〜7 を
単一の Float32 ストリームにまとめる。サブメッシュごとにインデックス範囲と境界ボックスを記録する。
FBX インポートで生成した MeshCollider は非凸・非トリガー、既定の物理マテリアルと
クッキング設定で出力し、MeshFilter と Mesh を共有する。Physics モジュールを有効にした
Unity Editor で読み込み、両サブメッシュに対するレイの交点と法線を確認する。
通常の単色マテリアルは組み込みリソースの Unlit/Color を外部参照する。
拡散画像付きの不透明な材質には組み込み Standard を参照し、RGBA32 の全ミップを Texture2D に格納する。
対象は材質ごとに DiffuseColor 1枚で、UV0 の拡縮とオフセットを _MainTex に設定する。
外部マテリアルと `SceneDocument.Animations` からのクリップ生成には対応しない。

子 Animator は自身のノードに `Animator.avatar` を保持し、`AvatarComponent.*` の
`m_Avatar` にそのノード ID を指定する。リグなしの参照は空にする。
子の Humanoid には `HumanoidRigBuilder.BuildForAnimator` で子を起点とした骨のパスを使う。

ルートの Generic / Humanoid Avatar は、`AvatarProfile` を指定し、`Animator.avatar` のスナップショットを
保存したシーンから生成できる。Win64 Local Test 用の Humanoid では
[`HumanoidRigBuilder.Build(scene)`](HumanoidRigBuilder.cs) が HumanDescription、
FBX の既定姿勢、Transform 階層からスナップショットを作る。
既にビルド済みの Avatar は `SerializedObjectCapture.CaptureAvatar` で取得する方法もある。
Writer は対応表と骨の順序を照合する。リグ変更時はスナップショットも再生成する。
出力には Animator、Avatar、MonoScript とスクリプト別の MonoBehaviour を含める。
VRCAvatarDescriptor と PipelineManager は [プレイヤーのフィールド定義](AvatarScriptLayout.cs) と
[キャプチャした値](AvatarDescriptorWriter.cs) を組み合わせて本体と型ツリーを生成する。
空の配列でも要素の型とメンバーを保持する。Descriptor はキャプチャ値を優先し、不足する項目には
自作 Beacon で確認した SDK 3.11.0-beta.3 の既定値を使う。視点の既定値はプロファイルで指定する。
Unity 6000.0.67f1 の Win64 向け Beacon では、SDK 出力と型ツリーの 642 ノードが一致し、
本体 1,668 バイトの差は GameObject と MonoScript の参照 ID に限られた。

スクリプトの型は [TypeTree.CreateScript](TypeTree.cs) で、クラス名・名前空間・出力するアセンブリ名を
この順に UTF-8 で連結し、MD4 で `scriptID` を求める。同じ入力に Player 用の型ツリーの各ノードを続けて
計算した値を、ClassID 114 の型ハッシュと `MonoScript.m_PropertiesHash` の両方に使う。
アセンブリ名はキャプチャの `MonoScriptAssemblyName` を優先し、記録がない場合は
`.dll` 付きのファイル名を使う。SDK の版や型ごとの固定値には依存しない。

[計算方法と検証条件](MonoScriptHash.md) に対応する
[自作データのテスト](../../tests/MonoScriptHashTests.cs) と
[SDK 24 型のテスト](../../tests/AvatarScriptMetadataTests.cs) がある。
[検算例](../../checks/MonoScriptHash.cs) は Writer から独立して実行できる。

以前の部分的なキャプチャで `AvatarPlayback` に入っていたレイヤーと表情の設定も利用できる。未知のフィールドや重複はエラーになる。
Humanoid の
[Playable Layers](https://creators.vrchat.com/avatars/playable-layers/) は通常 5 層と特殊 3 層を持つ。
カスタム指定のない層は SDK の既定値を使う。
スクリプト本体は含めない。任意のスクリプトの復元は対象外。
PipelineManager はキャプチャの有無にかかわらず固有の 6 項目と型ツリーの 24 ノードを出力する。
`fallbackStatus` がない場合、Generic には Beacon で確認した 2 を、それ以外には
SDK の前処理時点の 0 を使う。キャプチャ済みの値は 0 も含めて保持する。
Local Test はテスト用マーカーを付け、キャプチャした `blueprintId` を PipelineManager と
Prefab 名に使う。ID が未設定のときは Prefab 名にだけ一時 ID を使う。
[Unity パッケージ](../../packages/io.github.reinas-64892.unilacrum.unity/README.md) の
`AvatarProfile.ForUpload` は送信先 ID を引数で受け取り、テスト用マーカーを付けない。
Writer はキャプチャした ID が送信先と異なる場合に出力を拒否する。以前のキャプチャで
`blueprintId` 自体がない場合だけ、送信先の ID を補う。ID 未設定で検査だけを行う場合は
一時 ID を Prefab 名に使い、PipelineManager にはキャプチャした空文字を保つ。

[AvatarPlayback](../Unilacrum.Prefabs/AvatarPlayback.cs) は単体の Prefab と参照先の Unity YAML を
読み、[AvatarScriptBuilder](AvatarScriptBuilder.cs) で SDK の設定を出力側と共通のフィールド定義に変換する。
この経路では Unity Editor を起動しない。`avatar-geometry --humanoid --playback` の使い方と制限は
[Local Test の手順](../../README.md#physbone-とアニメーションを取り込む)を参照。
SDK のビルド中に [AvatarPlaybackCapture](../../checks/LocalAvatar/AvatarPlaybackCapture.cs) で
処理済みの Animator と Descriptor を記録する場合も、同じルートのスナップショットを使う。
[PlaybackPlan](PlaybackPlan.cs) がこれらのアセットを採番する。
同じクリップを複数の状態に割り当てた場合も、共有先の AnimationClip は 1 個になる。
コントローラーのクリップ参照表では、重複も含めて取り込み時の順番を維持する。

| ルートのキー | 出力 |
| --- | --- |
| `AvatarDescriptor` | 口形、目線、顔トラッキング、Playable Layers、表情メニューとパラメーターへの参照、アニメーション一覧など |
| `PipelineManager` | SDK のビルド時の設定と Blueprint ID。アップロード時は別途指定した送信先と照合 |
| `GameObject.components` | ルートと、描画用コンポーネントが他の設定と混在するノードでの取り付け順。Local Test のマーカーは末尾に追加 |
| `Animator.settings` | 更新とカリングのモード、ルートモーション、無効化時の状態保持など 11 項目 |
| `AvatarMesh.*` | 頂点属性ごとのストリーム番号と成分数、ボーン境界、ブレンドシェイプの法線と接線の有無、メッシュの使用・保持設定。組み込みの基本形状 6 種は `defaultResourceId` だけを保存 |
| `AvatarTexture.*` | 変換前の Texture2D または Cubemap の読み取り可否、W 軸の繰り返し、ミップマップ制限グループやストリーミングの設定 |
| `AvatarMaterial.*`、`AvatarMaterialSettings.*` | 材質名、描画順、GI、インスタンシング、画像未設定のスロットの UV 等。後者は AvatarDiffuse 用 |
| `AvatarPlayback` | Animator のコントローラー |
| `AvatarController.*` | [状態、遷移、条件、パラメーターの初期値](ControllerWriter.cs)と [Blend Tree](BlendTreeWriter.cs) |
| `AvatarMask.*` | Humanoid の部位と Transform パスの有効指定。コントローラー内のマスクはレイヤーに書き込み、Descriptor が参照するものには独立したレコードも作る |
| `AvatarClip.*` | [数値カーブとマテリアルスロットの切り替え](AnimationWriter.cs) |
| `AvatarBehaviour.*`、`AvatarExpressions.*` | [対応する SDK の状態制御と表情設定](PlaybackScripts.cs)、アセット名 |
| `AvatarAudio.*` | [AudioClip と PCM16 のリソース](AudioWriter.cs) |

どの頂点にもウェイトを持たないボーンでは、Unity が `Mesh.m_BonesAABB` に空の境界を記録することがある。
このとき最小値の 3 軸がすべて正の無限大、最大値の 3 軸がすべて負の無限大なら、その組を保持する。
ウェイトのあるボーンの非有限値、片側だけの無限大、NaN は該当するフィールドと配列位置を示して拒否する。

数値キーは時刻、値、入出力の傾きをリトルエンディアンの単精度浮動小数点で保持する。
Transform は .anim または `SerializedObject` から取得した同期後のキーを使い、各軸を 1 個のバインディングにまとめる。
1 軸だけを編集した場合も残りの軸の値を保持する。重み付きカーブでは、各キーの時刻を保ち、
キー間のフレーム境界で公開 API を使って補間値を求める。クリップのバインディング順と、
指を含む Humanoid の筋肉カーブから取得した開始時と終了時の値の差を反映する。
再生区間の端点がキー列の両端と異なる場合は `AnimationCurve.Evaluate` の値を `range` に保存する。
ストリーム形式のカーブではこの値を開始・終了表と、21 部位の移動自由度を表す `m_TDoFArray` に使う。
全キーの先頭値からの差と入出力の傾きの大きさが 1e-6 以下なら定数として扱う。複数軸ではベクトルの長さで判定する。
無限大の傾きを持つステップ補間は、値が同じでも時刻とキーを記録する。
フレーム数と先頭時刻には、切り出し前のキー列全体の範囲を使う。
`motionSettings` には開始・終了時のルート姿勢、足の初期姿勢と手足の相対変換を
カーブから求めて保存する。平均速度と平均角速度には `AnimationClip` の公開プロパティを使う。
`humanMotion` も保存し、Humanoid のルートと手足の相対回転にはゼロの符号まで反映する。
この項目のない旧キャプチャでは、手足・筋肉・移動自由度のバインディングから判定する。
キーがないクリップはストリームの終端フレームも書かない。
`m_StartAtOrigin` と `m_UseHighQualityCurve` は値を取得できる場合に保存し、
ない場合は自作例で確認した true を使う。
`m_UseHighQualityCurve` が false のとき、十分な密度でキーが並ぶカーブを
[フレームごとのサンプル](AnimationSampling.cs) に変換する。ステップ補間や
1 フレームより 0.5 ミリ秒を超えて短い区間のあるカーブ、キーがまばらなカーブはストリームに残す。
同じ Transform の各軸は同じ形式で出力する。サンプルに変換した場合は、
再生区間の端点を隣接フレームから線形補間し、ルートや手足の姿勢、筋肉と移動量の差にも反映する。
全チャンネルを単精度で記録するとシーンの容量上限を超える場合は、ストリーム形式を使う。
マテリアルキーは補間せず、時刻ごとに参照先を切り替える。最後のキーから 1 フレーム後を
そのカーブの終端とし、数値カーブも含めた全体の記録範囲を決める。マテリアルに固有の画像とシェーダーも収録する。
通常の `SceneDocument.Animations` や汎用コンポーネントから SDK の設定を推測する機能はない。
取り込み手順と対象外の機能は [Local Test の手順](../../README.md#playable-layers-と表情メニュー) を参照。

各メッシュのノードには `Renderer.settings` として描画レイヤー、ソート順、影、
プローブの参照先など 25 項目を記録する。有効状態と材質スロットにはノードの編集結果を使う。
`SkinnedMeshRenderer.settings` にはボーンを持たない場合のルート参照、
シリアライズされた境界ボックスと再計算フラグ、重み配列を記録する。
末尾のゼロが省略された配列は短いまま出力し、シーンで重みを編集した場合は必要な長さに戻す。
頂点データは記録したストリームごとに分け、開始位置を 16 バイト境界にそろえる。
ボーンの重みと番号には、現在のウェイトを格納できる場合にキャプチャした成分数を使う。
`stripUnusedMeshComponents` が有効で、コンパイル時の頂点入力が分かる場合は、
メッシュを共有する各 Renderer とアニメーションで切り替わる材質のいずれにも不要な属性を省く。
材質の切り替え先はアニメーションの階層パスで照合する。同じパスを持つ Renderer が
複数ある場合はすべてに適用し、パスを解決できない場合は全メッシュで必要な属性を残す。
パーティクルから参照するメッシュにはこの省略を適用しない。
成分は Float32、ボーン番号は UInt32 に変換するため、元の圧縮形式まで保持するものではない。
追加設定を持たない以前のキャプチャでは既定の配置と設定を使う。
マテリアルのテクスチャ枠は、現在のシェーダーに宣言があるものを未割り当て分も含めて保存する。
アバターの `AvatarTexture.<ID>` の型が `Cubemap` の場合は、同じ ID の SceneTexture を
幅が高さの2倍で各辺が2の累乗の正距円筒図法の画像として扱う。
高さを1面の辺長として、+X、−X、+Y、−Y、+Z、−Z の順に各面を生成する。
各面には元画像の各ミップを投影し、1×1 までを格納する。出力はクラス ID 89 の Cubemap で、
RGBA32、PC 用ブロック圧縮、モバイル用 ASTC LDR に対応する。反射用の畳み込みや面境界の補正は行わない。

リニアの Texture2D と Cubemap では、`AvatarTexture.<id>` の `rgbaHalf`（bytes）に、
RGBA32 と同じ寸法・ミップ順の半精度浮動小数点データ（リトルエンディアン）を指定できる。
この場合は RGBA32 の代わりにこの値から各面を生成し、圧縮設定にかかわらず RGBAHalf（17）で出力する。

通常の Texture2D の画像データは変換後の寸法とミップ数で RGBA32 として格納する。
変換前の形式やサイズに依存する圧縮データやプラットフォーム用の付加情報は転用しない。

通常の Prefab でも `SceneNode.Constraints` と `SceneNode.LookAt` は
[Unity の標準制約](NativeConstraints.cs)に変換できる。位置、回転、スケール、親、エイム、注視の
6 種類を Win64 と Linux64 で確認した。Prefab 段階で基準位置を確認し、複製後に参照先、
重み、軸や各ソースのオフセットを検査する。Editor 上のロック状態は出力しない。

Local Test 用の [AvatarDynamicsCapture](../../checks/LocalAvatar/AvatarDynamicsCapture.cs) は
SDK のビルドコールバックで対象を先にすべて採番し、所有ノードに `AvatarComponent.*` として保存する。
[ComponentPlan](ComponentPlan.cs) はスクリプトの型ごとに MonoScript を共有し、コンポーネントごとに
独立したオブジェクト ID を割り当てる。同じ GameObject に複数の Collider が付いていても区別できる。
[PlayerField](PlayerField.cs) は空配列の要素型や参照先の型も検査し、同じ定義から型ツリーと本体を書き出す。

- [SDK の設定](AvatarDynamicsLayout.cs) は PhysBone、Collider、Contact、HeadChop と
  [VRChat の 6 種類の制約](https://creators.vrchat.com/common-components/constraints/) を扱う。
  PhysBone の表示設定、VRCAvatarDescriptor の身体のコライダー設定とネットワーク ID も保持する。
- [VRCStation](ComponentLayout.cs) は乗降位置をノード ID で、AnimatorController を
  [アニメーションの共有表](PlaybackPlan.cs) で参照する。Station 専用のコントローラーも収録する。
- Rigidbody、SpringJoint、BoxCollider、SphereCollider、CapsuleCollider は個別に採番する。Joint から接続先の Rigidbody を参照し、
  破断しない設定の正の無限大を保持する。Cloth は頂点の制約係数、衝突インデックス、仮想粒子、球とカプセルのコライダー参照を保持する。
- Unity の制約が参照する外部アセットの Transform は `AvatarConstraintSource.*` に保存する。
  [ConstraintAnchor](ConstraintAnchor.cs) は参照先とその祖先をプリロード対象に含める。
  通常の Prefab が Transform のみで構成されるときは子を含む階層を記録し、
  アバターの複製時にも元の座標系を共有する。親が欠けた場合や循環する場合は出力を拒否する。
- [Camera と Light](CameraLightTree.cs) はプレイヤー用の設定を保持する。
  [2D RenderTexture](RenderTargetAsset.cs) は `AvatarRenderTexture.*` で管理し、
  カメラの描画先と `AvatarMaterial.*` の `renderTargets` が同じオブジェクトを参照できる。
  マテリアルにはシェーダープロパティ名と UV の拡縮・オフセットを記録する。
- [パーティクル](ParticleLayout.cs) は ParticleSystem と Renderer を個別に出力し、
  カスタムデータの色とベクトルのラベルはスナップショットに残し、Player の出力から除く。
  `MinMaxCurve` は両カーブを記録し、出力時には Curve で上限、TwoCurves で両方のキーを使う。
  定数を使うモードではキーを出力しない。
  `MinMaxGradient` は色と両グラデーションを記録する。Gradient と RandomColor では上限を、
  TwoGradients では両方を使う。使わないグラデーションは出力時に両端が不透明な白の既定値に戻す。
  粒子専用のマテリアル・メッシュ・画像も採番する。スキンを放出元にする場合は対象の
  SkinnedMeshRenderer を直接参照する。粒子とスキンが同じメッシュを参照していて、
  変形の割り当てが一意なら Mesh も共有する。サブエミッターは別の ParticleSystem を参照する。
- [音声](AudioWriter.cs) は AudioSource と VRCSpatialAudioSource の設定を保持する。
  `VRCAnimatorPlayAudio` の再生設定、音源へのパス、クリップの順序と空の参照も保持する。
  AudioSource と同じクリップを参照する場合は AudioClip を共有する。モノラルとステレオのインターリーブ PCM16 を
  クリップの本文と同じ順に配置し、アーカイブ内の開始位置と長さを記録する。
  再生フレームの後に 8 フレーム分のゼロを追加してから 32 バイト境界に揃える。

Win64 の Beacon では、ルートの `Unilacrum/Beacon` スナップショットに保存した自作の
[Beacon.shader](../../checks/LocalAvatar/Beacon.shader) の頂点・フラグメントプログラムを
単一の Shader として書き出す。初回のコンパイルには
[ShaderData.Pass.CompileVariant](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/ShaderData.Pass.CompileVariant.html)
を使う。Beacon は単色のマテリアル 1 個に対応する。自作の `Unilacrum/AvatarDiffuse` は
複数のマテリアルと、各材質の UV0、拡散画像、色を扱う。
[compile-diffuse.sh](../../checks/LocalAvatar/compile-diffuse.sh) は MinGW-w64 と Wine で
自作の HLSL をコンパイルし、Unity Editor を使わずにこのシェーダー用の .ulac を生成する。

Win64 の Local Test では、ルートに `AvatarMaterial.<材質 ID>` と `AvatarShader.<番号>` の
スナップショットを持たせると、マテリアルごとに参照先の Shader を選べる。画像は
`SceneTextureBinding.Property` に実際のプロパティ名を記録し、同じ画像の参照を共有する。
サブメッシュ数とマテリアル数が異なる場合は、対応するノードの `Renderer.materials` から
追加の描画と空スロットを含めて順番を復元する。

[LocalShaderCapture](../../checks/LocalAvatar/LocalShaderCapture.cs) がプロパティ、タグ、
GUID、キーワード名とフラグ、ステージごとのマスクを取得する。
`UsePass` は参照先の名前付きパスも収録されるときにリンクを残し、
参照先がない場合は取得済みの描画設定とプログラムを使う。Writer はコンパイル時の
[定数バッファー](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/ShaderData.ConstantBufferInfo.html)、
テクスチャ、頂点属性の情報から各パスのバインド表を作る。コンパイル済みのプログラムはそのまま書き込む。
[バリアントごとの統計](D3D11ProgramInfo.cs)には、キャプチャに含まれる DXBC の
[Direct3D 命令形式](https://github.com/microsoft/DirectX-Headers/blob/main/include/directx/D3D12TokenizedProgramFormat.hpp)
から集計した演算、テクスチャアクセス、制御フロー、一時レジスターの数を使う。
頂点入力は ISGN のセマンティクスとキャプチャの属性が一対一で対応するときだけ宣言順に並べ直す。
非対応の命令は集計対象外で、全シェーダーでの統計値の一致は保証しない。
DXBC の命令列を読み取れない場合は従来のゼロ値とキャプチャの属性順を使う。
対象は D3D11 の頂点・フラグメントと任意のジオメトリステージ。
キーワードのマスクに応じて `STEREO_INSTANCING_ON` と `UNITY_SINGLE_PASS_STEREO`、
ShadowCaster ではさらに `SHADOWS_DEPTH` と `SHADOWS_CUBE` を組み合わせる。
コンパイラーが返す頂点属性、定数バッファーとテクスチャの表が最初のプログラムと異なる場合、
異なる表をバリアントに保存する。メッシュから属性を省くときには全バリアントの頂点入力を考慮する。
[バインド表](D3D11Bindings.cs) は、全プログラムが共有する定数とスロットを別々に判定する。
同じ名前のバッファーでスロットだけが変わる場合も、共通の定数はステージにまとめる。
各プログラムには実際のバッファーの順序とサイズ、固有の定数とリソースの割り当てを記録する。
1 ステージあたり最大 128 通りを扱い、マテリアルの `m_ValidKeywords` を初期状態として保存する。
バリアント表を持たない以前のキャプチャでは 1 プログラムを使う。
定数バッファーはコンパイラーが返す順に割り当てる。単独のサンプラーは `inlineSamplers` の
スロットと状態を使う。Point・Linear・Trilinear と全軸 Repeat・Clamp の組み合わせに対応する。この表がない従来のキャプチャでは、検証した lilToon の
宣言順（trilinear repeat、linear clamp）を前提に、画像に対応しないスロットを補う。
任意のシェーダーのバインド表を推定する機能はない。

静的な Camera と Light は同一ノードにも配置できる。FBX から取り込んだ投影方式やレンズ設定、
ライトの種類、色、強度、範囲、外側の照射角、影の指定を反映する。
面光源の寸法は固定値を使い、内側の照射角は外角を超えないように制限する。

変形を持つノードでは Mesh を個別に採番し、SkinnedMeshRenderer から Mesh と各ボーンの
Transform を参照する。静的メッシュの共有表は `PrefabPlan.Meshes`、ノードごとの参照先は
`NodeReferences.Mesh` で確認できる。バインドポーズは行列を転置して出力する。
4本を超えるウェイトは可変長配列を追加し、上位4本だけの頂点チャンネルも生成する。
BlendShape は名前と同名内での出現順でチャンネルを区別し、位置・法線・接線のいずれかが変化する頂点を記録する。
境界は実行時に再計算する設定を使い、ボーンは明示的に参照する。最適化された Avatar 用の
パスハッシュによるボーン再解決には対応しない。

Root、Pivot、Hierarchy、Room と、ufbx 経由の Stand、Colored、Multi、ColliderMulti、
Textured、Cam、SimpleCam、Lamp、LampLimits、Deformed、Weights、VisibilityOnlySkin、VisibilityOnlyShape、
Joined、DifferentSkin、DifferentShape、Converge、Diverge、LaterSplit、EarlySplit、NormalSplit、Inbetween、
ShapeFallback、ShapeWeights、SharedName の非圧縮・LZ4 を Linux Editor の公開 API で読み込み、両ターゲットについて
元の抽象表現、インポート済み Prefab、Unity 製の出力と比較した。これらの比較用 Prefab は Editor でのみ確認した。

別途、[Beacon の Local Test](../../README.md#vrchat-pc-アバターの-local-test実験版) では
Win64 向けの LZ4HC 出力を VRChat でロードし、SDK 版と同じ青緑の八面体が表示されることを確認した。
このサンプルは外部の組み込みシェーダー参照を使わず、専用の Shader を Bundle 内に持つ。
