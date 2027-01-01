<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# モバイル向け AssetBundle の比較

Unity 6000.0.67f1 の Linux Editor と VRChat SDK Base・Avatars 3.11.0-beta.3 を使用した。
以下はこの版の自作データでの観測。実機描画、アップロード、クライアントのシェーダー選択は未検証。

## Unity の通常ビルド

使い捨ての Built-in プロジェクトで Cube の Mesh を複製して保存し、Collider を外した。
256 × 256 の RGBA 画像（R と A は x、G は y、B は 128）を PNG から既定設定で取り込み、
単一の Material のメインテクスチャに指定。各ターゲットをアクティブにして
`BuildPipeline.BuildAssetBundles` で Prefab 1 件を StrictMode、非圧縮で出力した。
SDK のシェーダーを試すときもこの比較では SDK の Editor 処理を実行していない。

| ターゲット | SerializedFile の値 | Graphics API | Shader.platforms | stageCounts | Texture2D 形式 | 9 mip のバイト数 |
| --- | ---: | --- | --- | --- | --- | ---: |
| Win64 | 19 | D3D11 | [4] | [2] | DXT5 (12) | 87,408 |
| Android 初期設定 | 13 | Vulkan, OpenGLES3 | [9, 18] | [1, 1] | ETC2_RGBA8 (47) | 87,408 |
| Android SDK 設定相当 | 13 | OpenGLES3 | [9] | [1] | ASTC_6x6 (50) | 40,096 |
| iOS | 9 | Metal | [14] | [2] | ASTC_6x6 (50) | 40,096 |

Android の 2 回目は SDK の EnvConfig に合わせて自動 API 選択を解除し、
OpenGLES3 のみに限定して androidBuildSubtarget を ASTC にした。
API の設定順と platforms の格納順を同一視できない。テクスチャのサイズは
ストリームに格納された画像データ分で、Bundle 全体の圧縮とは独立している。

- 自作の頂点・フラグメント各 1 関数のシェーダーと VRChat/Mobile/Toon Lit を全 4 条件で比較した。
  各 9 オブジェクト。ターゲット間でデコード後の値が変わった型は Shader と Texture2D。
  Mesh、MeshFilter、MeshRenderer、Material、GameObject、Transform、AssetBundle の各フィールドは一致した。
  自作シェーダーの Android 出力では progFragment の m_PlayerSubPrograms が空で、
  iOS と Win64 は頂点・フラグメントの両方にデータがあった。
- 初期設定の Android を除く 3 条件で Standard Lite、Toon Standard、Toon Standard (Outline) も確認した。
  全 17 本で Material は同じファイルの Shader 1 件を参照し、外部ファイル参照は 0 件。
  Toon Standard の 2 種は Material から Texture2D への参照が 2 件、他は 1 件。
  手動で設定した画像だけを列挙すると依存が欠ける。
- 各シェーダーごとにターゲット間で TypeTree のノードの型、名前、サイズ、メタフラグは一致した。
  この比較にはスキニング、アニメーション、SDK コンポーネントを含めていない。

## SDK パッケージを参照した場合

同じ入力で SDK Base と Avatars を Packages に加え、
`VRCBuildPipelineCallbacks.OnVRCSDKBuildRequested(VRCSDKRequestedBuildType.Avatar)`
を呼んでから Unity の通常ビルドを実行した。SDK の Avatar Builder を通した結果とは区別する。

Toon Lit では 3 ターゲットとも Material が指す Shader に加えて、そこから参照される
別の Shader が同梱された。さらに両 Shader から `Resources/unity_builtin_extra` への参照があった。
SDK のシェーダーだけを Assets に置く比較ではこの依存を再現できなかった。
Android では両 Shader の Pass が 0 件になった。iOS と Win64 では各 1 件残った。
SDK の StripAndroidAvatars が Android の Avatar 要求時にバリアントを除去する。
SDK の Avatar Builder はモバイルで別途 StripAllShaders も指定するため、この段階だけで
iOS のシェーダーコンパイラの要否は判断できない。

## SDK の Avatar Builder が生成した .vrca

使い捨てプロジェクトで [LocalAvatar の環境設定](../LocalAvatar/project.sh)を利用。
各ターゲットを -buildTarget で指定し、次の手順で比較した。

1. 空のシーンのルートに Animator、VRCAvatarDescriptor、PipelineManager を付け、
   共通のテスト用 Blueprint ID を指定した。Avatar は未設定。子に上記の Cube を置き、
   SDK パッケージから Shader.Find で VRChat/Mobile/Toon Lit を取得した。
2. 上記の PNG に Streaming Mip Maps を有効にして再インポートした。
   既定のままだと Win64 の SDK 検証でエラーになった。シーンとアセットを保存した。
3. VRCSdkControlPanel から IVRCSdkAvatarBuilderApi を取得し、Build(root) が正常終了して返した
   ファイルだけを比較した。Build & Test、ログイン、アップロードは行っていない。
   自作出力の TypeTree とオブジェクトのフィールド、参照関係を UnityPy 1.25.4 で集計した。
   SDK の DLL やソースを含めず、シェーダーのコードやバイナリは保存しない。

| 出力 | バイト数（1 回の例） | 画像 | Shader 数 | 合計 Pass 数 | platforms / stageCounts | GPU プログラム型 |
| --- | ---: | --- | ---: | ---: | --- | --- |
| Win64 | 62,044 | DXT5 | 4 | 8 | [4] / [2] | 15, 17 |
| Android | 16,494 | ASTC 6×6 | 4 | 0 | [9] / [1] | なし |
| iOS | 35,500 | ASTC 6×6 | 4 | 8 | [14] / [2] | 23, 24 |

3 本とも 19 オブジェクト、外部ファイル参照 0 件。TypeTree の上記比較項目と
Mesh、Material のフィールドは一致した。ビルドごとに Bundle 名や一部の参照 ID は異なる。
Material が直接参照する Shader から残り 3 件を参照し、4 件の間に計 6 本の依存があった。
Android は全 Shader で Pass 0 件、compressedBlob が各 5 バイトでもプロパティ定義と参照が残った。
iOS では各 Shader に Metal の頂点・フラグメントプログラムが残った。
この観測だけでは iOS クライアントが実際にどのプログラムを使うかは分からない。

## Writer への影響

- PrefabPlan の BundleTarget、AvatarBundleWriter の Win64 固定、PrefabBundleWriter の検査と
  ターゲット番号を併せて変更する。Unity 連携側も AvatarBuilder、AvatarRebuild、BuildWorkspace、
  VerifyUpload に Win64 前提がある。PC 用の検証結果をモバイルに流用しない。
- TexturePacking は BC 系を選び、未対応形式は非圧縮に戻る。両端末で共通の ASTC と mip ごとの
  ブロック数、Streaming Mip Maps、個別の importer 上書きを先に検証する。
- AvatarShaderWriter.WriteShaderPrograms はプラットフォーム 4 固定。
  CapturedShaderWriter.ShaderDependencies は Fallback と UsePass を辿るが、
  今回の Android では Pass が消えても依存が残る。元の SDK アセットから先に依存と
  プロパティを解決し、プログラムを持たない Shader として出力できるか検証する。
  最初の比較対象は Toon Lit とし、他の SDK シェーダーや SDK の別バージョンは個別に確認する。
- iOS は Toon Lit と Diffuse の SDK ソースから glslang と SPIRV-Cross で MSL を生成する。SDK 版の全バリアントは未対応。

## iOS の Writer 出力の確認

Linux 版 Unity 6000.0.67f1 と SDK 3.11.0-beta.3 で作った自作 Prefab に
Mobile/Toon Lit と Mobile/Diffuse を割り当て、MofuRun 経由で iOS 向けに出力した。
同じ Editor の iOS ターゲットで AssetBundle.LoadFromFile を使い、両材質の Shader 名、
1 Pass、_MainTex の ASTC 6×6、幅 16、5 mip、スケール (2, 3) を確認した。
Toon Lit 単体では EditorUtility.CollectDependencies で 4 個の Shader を確認した。
実機描画とアップロードは未検証。

## Android の Writer 出力の確認

Unity 6000.0.67f1（Linux Editor）と SDK 3.11.0-beta.3 で、自作メッシュに
VRChat/Mobile の Toon Lit、Diffuse、MatCap Lit、Bumped Diffuse を割り当てた。
SDK の Avatar Builder と MofuRun の `--avatar-check --build-target android` で出力し、
それぞれを AssetBundle.LoadFromFile で読み込んで次の一致を確認した。

- 4 材質の Shader 名とテクスチャスロット。共通の _MainTex に加えて MatCap Lit は _MatCap、
  Bumped Diffuse は _BumpMap を持つ。_MainTex は ASTC 6×6、幅 16、5 mip、スケール (1, 1)。
- EditorUtility.CollectDependencies で得た Shader は組み込みの 2 件を含めて 6 件。
  プロパティ数は各 Mobile が 1 または 2、Legacy Shaders/Diffuse が 2、VertexLit が 5。
  キーワード数は VertexLit が 12、ほかは各 25。
- Editor 上の 4 材質の Shader.passCount はいずれも 3。保存時の Pass 数とは区別する。

画像を割り当てたのは _MainTex のみ。実機での描画とアップロードは未確認。

### Standard Lite

同じ環境で Standard Lite の材質を SDK の Avatar Builder と MofuRun で個別に出力した。
自作の 16×16 PNG をメイン、メタリック、発光、ディテールアルベドの 4 スロットに割り当てた。
ベース色、発光色、滑らかさは既定値から変更した。

- 自作出力の比較で、Shader のプロパティ宣言 23 件、キーワード 33 件とフラグ、依存数 3、
  Pass 数 0 が一致した。Material の色 2 件、数値 13 件、画像スロット 8 件の割り当て有無と
  スケール・オフセット、有効キーワード 5 件も一致した。
- Editor で両方の .vrca を読み込み、色、滑らかさ、キーワードと画像の割り当てを確認した。
  4 スロットとも ASTC 6×6。法線画像、実機描画、アップロードは未確認。

## Android の Local Test

SDK 3.11.0-beta.3 の BuildAndTest が自作 Humanoid を転送するときの ADB 引数を
テスト用の代替コマンドで記録した。転送先は Google Play 版の
`files/Avatars/<名前>.android.vrca`。SDK は push の後にメディアスキャンと sync を要求した。
端末での手動転送では push だけで一覧に反映された。通常の `.vrca` でプレビューが表示されても
プラットフォーム非対応と表示された同じファイルを、別名の `.android.vrca` で利用できた。

Android 用の試作 Writer と SDK の両方に VRCTestMarker があり、Descriptor の設定も一致した。
SDK は未割り当て時に一時 ID を生成し、PipelineManager と Prefab 名の両方に使った。
Writer は Local Test 用に新しい ID を生成し、SDK の検証結果に依存する fallbackStatus は推定しない。
SDK で確認した Humanoid は胸、首、左右の肩を補った後にリグ検証が通った。
