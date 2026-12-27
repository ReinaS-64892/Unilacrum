<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# 自作 Humanoid で SDK 版と独自 Writer 版を比較する

Unity 6000.0.67f1、Windows x64、VRChat SDK Avatars 3.11.0-beta.3 で確認した。
**どちらの構成も、両方の Prefab をロードできた。** アバター内のコンポーネントの型、個数、取り付け先、同じ GameObject 上の並び順が一致した。
[SerializedObject](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/SerializedObject.html) で比較したスクリプトのプロパティは、
基本 Humanoid で 524 項目、フル構成で 2,222 項目が一致した。Unity がシリアライズできる型全般や、ファイルのバイト単位の一致を保証する検査ではない。

## 通常の Writer 出力での Publish 後の確認

2026 年 12 月 27 日、`abc8d91` の PathID と CAB 名の変更を含む Writer 版について、利用者から次の 3 構成で VRChat のサーバー側のチェックを通過したとの報告があった。

- GameObject が 1 個で、メッシュと材質を持たない構成
- メッシュと材質 1 件を含む構成
- 通常使用しているアバター

いずれも Unity 再ビルドを挟まず、Unilacrum の Writer が生成したファイルを使用した。圧縮には従来の C# 版 LZMA エンコーダーを使用している。
同じビルドの Prefab 名と PathID を反映し、さらに CAB 名を Bundle 名から計算するようにした段階で通過を確認した。
サーバーがどの項目を判定したかは不明。以下の自作データによる自動テストには、アカウント操作や実際の送信は含まれない。

## GameObject 1 個での比較

```bash
VRC_PACKAGES=/path/to/Packages bash checks/AvatarUpload/verify.sh --minimal
```

[MinimalSample](MinimalSample.cs) は空のシーンに GameObject を 1 個作り、Transform、Animator、VRCAvatarDescriptor、PipelineManager だけを持たせる。
Animator の Avatar は未設定で、子、メッシュ、材質、シェーダーの追加はない。
配布用 ZIP を導入し、通常出力と Unity 再ビルド 2 方式を順に試す。
各回の SDK Build と Writer 出力をロードし、コンポーネントの型と順序、Avatar の未設定、Blueprint ID、スクリプトの各項目を比較する。再ビルド時はその出力にも同じ検査を行う。
アカウント操作と送信は模擬し、最後に ID 未設定のままメニューから通常出力の読み込み検査だけを実行する。

自作データの通常出力と SDK 版で、スクリプト 497 項目、型テーブルの 7 型、オブジェクト 8 件、プリロード 7 件、メタデータ 29,981 バイトが一致した。
[PathID と CAB 名の計算](../../src/Unilacrum.AssetBundle/PathID.md)を適用後、同一ビルドの SDK 版と Writer 版に Unity の `RecompressAssetBundleAsync` と `UncompressedRuntime` を適用し、ファイル全体を比較する。名前や ID の差を取り除く処理は行わない。
配布用 ZIP で実行した例では、最小構成で 33,075 バイト、基本 Humanoid で 159,163 バイトすべてが一致した。
この長さには UnityFS のヘッダーとブロック表を含む。ビルドごとに変わる名前と PathID の影響で、サイズや配置は変わりうる。
回帰テストは長さを固定せず、同一ビルドの 2 ファイルの全バイトを比較する。

さらに GameObject 1 個、基本 Humanoid、フル構成について、SDK 版と Writer 版の自作ファイル計 6 件で非圧縮データの CRC32 を別途計算した。
その値を指定した `AssetBundle.LoadFromFile`、[`RecompressAssetBundleAsync`](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetBundle.RecompressAssetBundleAsync.html) による LZ4 への再圧縮、同じ CRC での再ロードは全件成功した。再圧縮の前後で各構成のスクリプト項目はすべて一致した。この直接比較と CRC の計算は使い捨ての自作サンプルに限定し、通常のパッケージや検査スクリプトには含めていない。

### 7-Zip で圧縮したファイル全体の比較

Unity 6000.0.67f1 と 7-Zip 26.06 で、同一ビルドの SDK 出力と `capture.ulac` から独自に生成した Writer 出力を比較した。
本文は LZMA1（辞書 512 KiB、Fast Bytes 64、終端あり）、ブロック表は LZ4HC レベル 12 を使用した。
以下は自作データでの一例。サイズにはヘッダー、ブロック表、パディングも含む。

| 構成 | SDK 版 | Writer 版 | 全バイトの一致 |
| --- | ---: | ---: | --- |
| GameObject 1 個 | 4,469 B | 4,469 B | 一致 |
| 基本 Humanoid | 16,887 B | 16,887 B | 一致 |
| フル構成 | 47,647 B | 47,601 B | 不一致 |

フル構成の本文は圧縮前から SDK 版が 565,428 B、Writer 版が 565,524 B だった。
別の試行で圧縮処理だけを比較した。自作サンプル専用の一時ビルドで、Writer が圧縮直前に持つデータと CAB 名を
Unity の公開 API `ContentBuildInterface.ArchiveAndCompress` と `UnityFsWriter` の両方に渡した。
GameObject 1 個の 4,469 B、基本 Humanoid の 16,887 B、フル構成の 47,602 B がそれぞれ全バイト一致した。
この回のフル構成は SerializedFile 512,212 B と音声リソース 53,312 B を使った。
この比較で確認できるのは同じ入力から圧縮した結果の一致で、上表の SDK 版と Writer 版には圧縮前の差が残っている。

同じ方法で、単独の合成データと追加リソース付きの合成データ各 131 件、計 262 件でもファイル全体が一致した。最大の入力は 9,227,470 B。
先頭ファイルが 1 B と 4 B の試行は Unity が出力を作成できず、比較件数に含めていない。
[UnityFsWriterTests](../../tests/UnityFsWriterTests.cs) に、131,073 B の合成データと同じ内容のリソースを使った 2 通りの参照ハッシュを記録している。

`--minimal` と `--compare` は、Unity で非圧縮にした結果に続けて、圧縮済みの 2 ファイルの一致判定とバイト数を `ULAC_COMPRESSED_COMPARE` に記録する。
Unity 再ビルドを選んだ場合も比較対象は再ビルド前の Writer 出力。
7-Zip 導入済みの環境では、非圧縮で一致した組の圧縮後の差もテストの失敗として扱える。最小構成と基本 Humanoid は非圧縮での一致が常に必須で、フル構成は圧縮前の差を記録して検査を続ける。

```bash
VRC_PACKAGES=/path/to/Packages ULAC_REQUIRE_COMPRESSED_MATCH=1 bash checks/AvatarUpload/verify.sh --minimal
VRC_PACKAGES=/path/to/Packages ULAC_REQUIRE_COMPRESSED_MATCH=1 bash checks/AvatarUpload/verify.sh --compare
```

従来の C# 版を `ULAC_7ZIP=managed` で指定した最小構成では、非圧縮で 33,083 B が一致し、圧縮後に SDK 版 4,462 B と Writer 版 4,476 B の差を検出して検査が停止した。
通常の Writer は SDK 版のバイト列を参照しない。7-Zip の場所や従来の C# 版の指定は[圧縮設定](../../src/Unilacrum.AssetBundle/README.md)を参照。
この検査には VRChat への送信とサーバー側の判定は含まれない。

### LZMA の終端

上の CRC 検査に通ったファイルについて、同じ自作データの圧縮ストリームを liblzma でも検査した。UnityFS のブロック表から出力長を渡さずに、LZMA1 の終端を検出できるかを調べた。
SDK 版は 3 件ともストリームの終端に到達した。変更前の Writer 版は 3 件とも追加の入力を要求した。GameObject 1 個の試料では、宣言サイズ 32,948 バイトに対して 32,949 バイトが出力された。

Writer の LZMA エンコーダーで `EndMarker` を有効にした。プロパティは 5 バイト、辞書は 512 KiB、サイズは従来どおりブロック表に記録する。変更後は SDK 版、Writer 版とも全件で終端を検出し、出力長は各自の宣言サイズと一致し、未消費の圧縮データは 0 バイトだった。
[UnityFsWriterTests](../../tests/UnityFsWriterTests.cs) は単体の合成データで、出力長を指定せずに圧縮ストリーム全体を読めることを検査する。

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
[比較用コールバック](CompareBuild.cs) は、同じビルド中にキャプチャした抽象表現から Writer が出力したファイルと、
`OnSdkBuildSuccess` で通知された SDK の出力を比較する。通常のメニューからのビルドには、この比較用コードは入らない。

一時プロジェクトに `basic.json` と `full.json`、それぞれのキャプチャ `.ulac` を保存する。パスと差のある値は端末に表示される。
JSON には入力時、SDK の前処理コールバック、SDK 版のロード後、Writer 版のロード後の 4 段階を記録する。
両方とも [AssetBundle.LoadFromFile](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetBundle.LoadFromFile.html) を使い、
Prefab を読み込んで [UnloadAsync](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetBundle.UnloadAsync.html) の完了を待つ。
この環境では両方の `.vrca` で `GetCRCForAssetBundle` から検査用の値を得られず、`crcChecked` は false だった。

### 比較の範囲

[ScriptFields](ScriptFields.cs) はアバター階層内の MonoBehaviour と、参照する表情メニュー、サブメニュー、
パラメーターを列挙する。Inspector に非表示の項目、配列の長さ、要素、入れ子の構造も数える。
オブジェクト参照は階層パス、型、同じ GameObject 上の順番、またはアセットの型と共有関係で比較する。
アセットの中身をすべて再帰的に比較するものではない。Unity が管理する所有者やスクリプトへのリンクなどは除外し、
Blueprint ID はテスト用 ID との一致を別に検査する。JSON に出す差分はプロパティのパスだけに限定する。

- `sdkChangesAfterPreprocess` と `writerChangesAfterPreprocess` は前処理の時点から各出力までに変化した項目。
- `differentScriptProperties` は SDK 版と Writer 版をロードした結果の差。1 件以上ある場合はテストが失敗する。

ロード後の `SerializedObject` には、ファイル上で省略された値がスクリプトの既定値で現れる場合もある。
別の [Local Test 用の検査](../LocalAvatar/verify-humanoid.sh) は、生成した `.ulac` を読み戻し、
[元のスクリプトとの比較](../LocalAvatar/SerializedFieldSample.cs) で、17 個のコンポーネントについて
トップレベルの 319 フィールドの名前、型、並びを照合する。この数には `m_Enabled` と
`blueprintId` を含む。無効な機能にも既定値と異なる値や参照を設定して読み戻す。

## Unity で再ビルドする経路の検査

```bash
VRC_PACKAGES=/path/to/Packages bash checks/AvatarUpload/verify.sh --rebuild
VRC_PACKAGES=/path/to/Packages bash checks/AvatarUpload/verify.sh --generated
```

配布用 ZIP を新しいプロジェクトに導入し、自作のフル構成について以下の 2 経路を実行する。

| 経路 | 一時 Prefab から見たメッシュ・材質・リグ・テクスチャ |
|---|---|
| `UnityProject` | SDK の前処理後に記録したプロジェクトの原本 |
| `UnityLoaded` | 今回の Writer 出力を Unity でロードし、一時 Prefab 内で保持したオブジェクト |

[UploadSmoke](UploadSmoke.cs) はインポート中に参照先のパスを調べ、2 経路が意図したアセットを使っていることを検査する。
`--rebuild` では両経路とも Blueprint ID 未設定でのメニュー操作と、テスト用 ID に対する送信処理を実行する。
SDK の `Build`、Writer、Unity の再ビルド、別プロセスの Editor による検査は実際に実行し、アカウント操作と送信だけをテスト用の実装で置き換える。

模擬送信の直前に [CompareBuild](CompareBuild.cs) が同じジョブの `writer.vrca` と `upload.vrca` を再ロードする。
コンテナ名、階層、スクリプトの値と共有参照を比較し、[自作 Humanoid の動作検査](../LocalAvatar/VerifyHumanoid.cs) を両方に適用する。
スキン、ブレンドシェイプ、テクスチャの画素、材質の値と切り替え、表情メニュー、音声、物理挙動、パーティクル、ステーションを確認する。
検査終了時には一時 Prefab とメタファイルが残っていないことも確認する。`--failures` ではインポート直後にキャンセルして同じ後片付けと送信中止を確かめる。サーバー側の判定はこの検査の範囲外となる。

自作サンプルでは、Player 用のオブジェクトをすべてそのまま複製すると、シェーダーのデータと音声リソースを再ビルドできず、AnimatorController のクリップも欠落した。
そのため、保持方式でもシェーダーのコンパイルと音声のビルドにはプロジェクトの原本を使い、AnimatorController は原本のステートマシンにロードした材質を結び直す。
フル構成で材質は 4 件、Texture2D と RenderTexture はそれぞれ 1 件。アニメーションから参照する材質 3 件のうち 2 件が描画側と共有され、切り替えと復帰ができた。

`--generated` では [GeneratedSample](GeneratedSample.cs) が前処理中にメニュー、サブメニュー、パラメーター、マスク、ベースコントローラー、クリップ、材質、メッシュをメモリ上で生成する。
ベースのステートマシンと FX コントローラーには一時プロジェクト内にテスト用の原本を作り、異なる材質カーブを持つ 2 つのクリップを意図的に同名にする。SDK がビルドを終えた時点で生成物を破棄し、両方式とも一時 Prefab 内で参照を維持できることを確かめる。
同時に、どの頂点にもウェイトを持たないボーンを 1 本追加する。Writer 版と再ビルド版を開き、`m_BonesAABB` の当該ボーンの最小値 3 成分が正の無限大、最大値 3 成分が負の無限大であることを確認する。
読み取り不可の Texture2D を複製し、読み取り設定、寸法、ミップ数、色空間、サンプラーの一致も確認する。材質は描画順を継承するものと上書きするものの両方で `rawRenderQueue` を検査する。
[VerifierChecks](VerifierChecks.cs) は検査用 Editor の項目別比較に合成した差を渡し、継承時の描画順の差だけが警告になり、材質名、シェーダー名、上書き設定、Queue タグ、件数の違いは値をログに含めずに拒否されることを確認する。

## プリロードと本文の順序を合わせた後の比較

Unity 6000.0.67f1 と SDK 3.11.0-beta.3 の公開 `Build` で、上記の自作最小構成とフル構成を生成した。
一時プロジェクトで同じビルドから得たキャプチャを Writer に渡し、両者の配置を集計した。
以下は両方の出力で確認した規則。PathID 自体の採番が違うので、アセットや型が現れる順序はビルドごとに変わる。

| 検査項目 | 最小構成 | フル構成 |
|---|---:|---:|
| ローカルプリロード表の符号付き PathID 昇順 | 57 件 | 235 件 |
| オブジェクト表の符号付き PathID 昇順 | 58 件 | 236 件 |
| スクリプト表の符号付き PathID 昇順 | 2 件 | 20 件 |
| 本文の初出順に並んだ型 | 13 型 | 45 型 |
| SerializedFile メタデータ長 | 137,865 バイト | 401,037 バイト |
| 最終レコード後の余白 | 0 バイト | 0 バイト |

本文は MonoScript とその他の 2 グループに分かれ、グループ内では符号付き PathID 昇順。全レコードが 16 バイト境界から始まる。
クラス ID 114 の各レコードで、型表からスクリプト表を引いた参照先と本文の `m_Script` が一致した。

### PCM16 の末尾とリソースの順序

上記とは別に自作のモノラルとステレオ各 16 クリップを作り、Unity でビルドした。
4,096 ～ 4,129 フレームの 32 例で、PCM16 の後ろに 8 フレーム分のゼロを確保し、
さらに 32 バイト境界までゼロで埋めると全件の領域長に一致した。この余白は再生時間に含めない。
音声リソースの並びも AudioClip の本文の順に合わせた。フル構成の SDK 版と Writer 版で
モノラル 33,952 バイト、ステレオ 19,360 バイト、計 53,312 バイトとなり、ロード後のフレーム数は合計 21,708 だった。

### 変更前に確認した配置の差

コミット `48d9292` の自作データを使い、同じビルドで得た 2 出力の配置を集計した。通常の `--compare` はこのバイナリ集計を行わない。

| 観測項目 | SDK | Writer |
|---|---|---|
| 最小構成 57 件、フル構成 235 件のプリロード表 | 符号付き PathID 昇順 | Writer の割り当て順 |
| オブジェクト本文の配置 | MonoScript を先頭にまとめ、各グループで符号付き PathID 昇順 | Writer の書き込み順で、先頭は AssetBundle |
| 本文の開始位置 | 全件 16 バイト境界 | 全件 16 バイト境界 |
| 最終レコード後の余白（最小／フル、バイト） | 0 / 0 | 0 / 12 |
| ローカルファイル名 | UUID 形式の名前に `.vrca` | `upload.vrca` |

両方の出力で、Bundle 内の Prefab パスと Bundle 名は同じ命名規則に従っていた。
ローカルファイル名の差がサーバー処理に影響するかは未確認。再ビルド実験ではどちらも `upload.vrca` を使う。

## MonoScript のハッシュ計算を導入した後の Build 比較

Unity 6000.0.67f1、SDK 3.11.0-beta.3、Win64 で自作 Humanoid を再ビルドした。
[Writer が計算した値](../../src/Unilacrum.AssetBundle/MonoScriptHash.md)を検証するため、
比較用の一時プロジェクトで同じビルドの SDK 出力と Writer 出力を保存した。
型表と MonoScript をスクリプト参照で対応付け、アセンブリ名、名前空間、クラス名で両出力を照合した。
このバイナリ比較は通常の `--compare` には含めていない。

| 構成 | scriptID | ClassID 114 の型ハッシュ | m_PropertiesHash | MonoScript 全バイト | ロード後のスクリプトプロパティ |
|---|---:|---:|---:|---:|---:|
| 最小構成 | 2 / 2 | 2 / 2 | 2 / 2 | 2 / 2 | 524 / 524 |
| フル構成 | 20 / 20 | 20 / 20 | 20 / 20 | 20 / 20 | 2,222 / 2,222 |

両構成とも Unity 上でロードできた。アップロードとサーバー側の検証は行っていない。

## アバターの PathID と TypeTree 共通文字列の変更後

Unity 6000.0.67f1、SDK 3.11.0-beta.3、Win64 で自作 Humanoid の `Build` を再実行した。
型識別子とハッシュで型を対応付け、同じ位置のノードから確認した
[共通文字列 61 種のオフセット](../../src/Unilacrum.AssetBundle/TypeTreeStrings.cs) を使用した。
同じキャプチャから最終版の Writer で再出力し、SDK 版と照合した。

| 検査項目 | 最小構成 | フル構成 |
|---|---:|---:|
| TypeTree のノード列と文字列表がバイト単位で一致 | 13 / 13 型 | 45 / 45 型 |
| SerializedFile メタデータ長（両者共通、バイト） | 137,865 | 401,037 |
| 負の PathID 件数（SDK / Writer） | 29 / 29 | 124 / 123 |
| Unity ロード後に一致したスクリプトプロパティ | 524 / 524 | 2,222 / 2,222 |

両構成で全レコードの PathID は符号付き昇順、AssetBundle 本体の ID は 1。
Writer の採番規則は独自で、個々の ID と負数の件数の一致は保証しない。
Unity での再ロード後、コンポーネントの個数と階層も一致した。
この集計は一時プロジェクトで行い、サーバー検証は行っていない。

## スクリプト識別子と Shader の修正後、PathID と共通文字列の変更前の Build 比較

2026-12-26、コミット `6dfcc35` で上記の自作 Humanoid 2 構成を再ビルドした。
Unity 6000.0.67f1、SDK 3.11.0-beta.3、Win64 の公開 API の `Build` を使用した。
比較用の一時プロジェクトで `CompareBuild` のロード直前に同じビルドの SDK 出力と
Writer 出力を保存し、互換性確認用に集計した。通常の `--compare` はこの集計を行わない。
アップロードやサーバー検証は行っていない。

両構成で UnityFS 形式 8、フラグ `0x243`、ブロック情報の先頭 16 バイトはゼロ、
データは単一の LZMA ブロック（`0x41`）で一致した。SerializedFile のターゲットは
両者とも 19 で、TypeTree を含む。CAB 名、型とオブジェクトの格納順、
ローカル ID の割り当ては異なる。Writer の ID は 1 からの連番で、SDK 版には負の ID もある。

| 検査項目 | 最小構成 | フル構成 |
|---|---:|---:|
| 型識別子・ハッシュが対応した型 | 13 / 13 | 45 / 45 |
| 型から参照する MonoScript のレコードが一致 | 2 / 2 | 20 / 20 |
| TypeTree ノード数（両者共通） | 3,960 | 11,403 |
| Writer の TypeTree 文字列表の増分（バイト） | 1,633 | 6,129 |
| 対応したレコード | 58 / 58 | 236 / 236 |
| 照合した非 null のローカル参照（重複を含む） | 167 | 737 |
| 参照 ID と生成名の接尾辞を除いた差（プリロード順を含む） | 1 件 | 6 件 |

SDK 版の TypeTree は共通文字列を参照し、Writer は型ごとに文字列を格納する。
文字列オフセット以外のノード情報は一致した。共通文字列については、同じオフセットに
Writer の同じ文字列が対応することを確認した。ロード後のスクリプトプロパティの差は両構成で 0 件。

Prefab ルートからローカル参照を順にたどり、型と参照先が一対一に対応することを確認した。
両構成で AssetBundle のプリロード表は参照先と出現回数が一致し、順序が異なった。
フル構成では次の差も残った。

- AnimatorController 3 件で `m_TOS` の順序が異なり、キーと値の組は一致した。
  うち 1 件で `m_Controller` が SDK 版 2,772 バイト、Writer 版 2,864 バイト、
  `m_ControllerSize` の値がそれぞれ 5,205 と 5,301 だった。
- AudioClip 2 件で `m_Resource` の参照パスと長さが異なり、後続クリップの開始位置も異なった。
  FSB5 の各領域は SDK 版が 19,360 と 33,952 バイト、Writer 版が 19,328 と 33,920 バイト。
  各 36 バイトのサンプルヘッダーは一致し、末尾のゼロは SDK 版が各 32 バイト多かった。
  音声波形の一致は判定していない。

## 固定値を使っていた時点の SDK スクリプトの識別子と型ハッシュ

Unity 6000.0.67f1、SDK 3.11.0-beta.3、Win64 で自作 Humanoid の BuildAndTest を行い、
同じビルドのキャプチャに当時の対応表を適用した出力を SDK 版と直接比較した。
アセンブリ名、名前空間、クラス名で型を対応付けた。現在は [回帰テスト](../../tests/AvatarScriptMetadataTests.cs) で
実測値と計算結果を照合する。

| 構成 | スクリプト識別子 | 型ハッシュ | `m_PropertiesHash` | MonoScript 全バイト |
|---|---:|---:|---:|---:|
| フル構成 | 21 / 21 | 21 / 21 | 21 / 21 | 21 / 21 |
| 状態制御を 3 型追加 | 24 / 24 | 24 / 24 | 24 / 24 | 24 / 24 |

追加検証では別の自作プロジェクトで `VRCPlayableLayerControl`、
`VRCAnimatorTemporaryPoseSpace`、`VRCAvatarParameterDriver` を状態に追加した。
以下の修正前の集計には MonoScript の差が含まれる。

## Shader と Material のバイナリ比較

Unity 6000.0.67f1、SDK 3.11.0-beta.3、Win64 の自作 Humanoid で
`bash checks/LocalAvatar/verify-humanoid.sh --shaders` を実行し、同一ビルドの
キャプチャから Writer の出力を作り直した。SDK と Writer の Shader 3 件は、
修正前からプログラム本体が一致していた。圧縮前の差は命令統計と一時レジスター数、
パーティクルの頂点入力順に限られた。

| 修正後の比較項目 | 一致件数 |
|---|---:|
| Shader の圧縮ブロックと圧縮長 | 3 / 3 |
| Shader レコード全体 | 2 / 3 |
| Shader の参照 ID を除く全バイト | 3 / 3 |
| Material の参照 ID を除く全バイト | 4 / 4 |

各参照先の型と名前の組が一意で対応することを確認し、ローカル参照の `m_PathID` だけを除いた。
Shader の参照は依存先 1 件、Material の参照は Shader とテクスチャの計 9 件。
Material は修正前も同じ結果だった。実機での描画はこの比較の対象外。

## SDK スクリプトの識別子と Shader を修正する前のバイナリ比較

自作サンプルで SDK の出力と同じビルド中のキャプチャから生成した Writer の出力を比較した。
下表は Unity 6000.0.67f1、SDK 3.11.0-beta.3、Win64 のファイル上の値。
`BuildAndTest` の行には `bash checks/LocalAvatar/verify-humanoid.sh --shaders` の
自作 Prefab とシェーダーを使った。
`--compare` が出すロード後の JSON とは別に、互換出力の検証用に一時的に集計した。
このリポジトリには読み込み用のコードも検体も含めていない。

| 構成 | 一致した TypeTree | ノード総数 | 差のある MonoBehaviour | 差のある全レコード |
|---|---:|---:|---:|---:|
| 最小構成の Build | 13 / 13 | 3,960 | 0 / 2 | 4 / 58 |
| フル構成の Build | 45 / 45 | 11,403 | 0 / 23 | 29 / 236 |
| フル構成の BuildAndTest | 46 / 46 | 11,415 | 0 / 24 | 30 / 238 |

TypeTree は各ノードの型名、フィールド名、深さ、バージョン、サイズ、インデックス、
型フラグ、メタフラグ、参照型ハッシュを比較した。型テーブルの識別子は別に集計した。
レコードの比較では毎回変わる Prefab 名の接尾辞を除き、ローカル参照を型、所有者、
同じ型の取り付け順とアセットの対応で突き合わせた。`blueprintId` は値を比較した。
MonoBehaviour にはコントローラーの状態制御や表情アセットも含む。Local Test にはマーカーが 1 個増える。

全レコードをバイト単位でも照合した。下表では、同一 Bundle 内の参照を示す `PPtr` の
`m_PathID` が両方で対応するオブジェクトを指すと確認できた場合に限り、その ID の差を除いた。
右端の列はさらにルート GameObject 名の接尾辞を除いた件数で、上のフィールド比較と一致する。

| 構成 | 全レコード | 生バイトに差あり | 参照 ID の差を除外 | 接尾辞の差も除外 |
|---|---:|---:|---:|---:|
| 最小構成の Build | 58 | 55 | 5 | 4 |
| フル構成の Build | 236 | 223 | 30 | 29 |
| フル構成の BuildAndTest | 238 | 225 | 31 | 30 |

MonoBehaviour は 3 構成の延べ 49 件すべてで参照 ID に差があり、それ以外はパディングも含めて一致した。
フル構成の AnimationClip は Build と BuildAndTest の各 10 件すべてで、参照 ID を除いた全バイトが一致した。

VRCAvatarDescriptor は 3 構成とも 642 ノードが一致した。レコードの長さは最小構成で
両方 2,076 バイト、フル構成では Build と BuildAndTest のいずれも両方 2,300 バイトだった。
参照先を対応付けた後のフィールドに差はなかった。

フル構成の BuildAndTest で残った差は以下のとおり。

| 型 | 件数 | 差のある内容 |
|---|---:|---|
| MonoScript | 21 | `m_PropertiesHash`。型テーブルのスクリプト識別子とレイアウト識別子も 21 型で異なる。標準 25 型のレイアウト識別子は一致 |
| Shader | 3 | プログラムと付随情報をまとめた圧縮ブロックとその圧縮長 |
| AnimatorController | 3 | `m_TOS` の並び順。キーと値の組は一致。うち 1 個では 2D Blend Tree の近傍表、計算結果と `m_ControllerSize` も異なる |
| AudioClip | 2 | `m_Resource` の格納先、位置と長さ |
| AssetBundle | 1 | プリロード表の並び順。参照先の集合は一致 |

この件数はレコード単位で、別ストリームの音声や圧縮後のファイル全体の一致、実機での動作を判定しない。
自作の `AvatarLayers` の ShadowCaster では、点光源のときだけ法線、定数とマスク画像を使う。
頂点とフラグメントの共通パラメーター表 2 件と、各 6 バリアントのパラメーター領域 12 件は
SDK 版と Writer 版で一致した。Shader レコード全体には圧縮ブロックの差が残る。
別に自作したシェーダー 8 種でも、共有する定数、配列、スロットの変更や
追加のサンプラーを含めて共通の表 16 件とバリアント別のパラメーター領域 32 件が一致した。

AnimationClip は別に自作した 4,041 本について、Unity でビルドしたレコードと
キャプチャから Writer が作ったレコードが、浮動小数点のゼロの符号も含めて全バイト一致した。
重み付き接線、軸ごとに異なるキー時刻、ステップ補間、定数、フレーム単位の記録、
再生区間を切り出したルートと手足の姿勢、マテリアル切り替えの最終フレームを含む。

別途、状態に `VRCPlayableLayerControl`、`VRCAnimatorTemporaryPoseSpace`、
`VRCAvatarParameterDriver` を追加した自作例でも全 49 型の TypeTree が一致し、
27 件の MonoBehaviour に差がなかった。

またフル構成の BuildAndTest に、`GameObject.CreatePrimitive` で指定できる 6 種のメッシュを
使う子と、そのうち 1 種を共有するパーティクルを設定した。両方で全 48 型の TypeTree と
外部ファイル参照が一致し、差があるレコードは 262 件中 30 件だった。追加した基本形状は
外部参照だけを保存し、Unity の公開 API で同じメッシュを参照することも確認した。

## PipelineManager のバイナリ比較

SDK 3.11.0-beta.3 で自作した最小構成、フル構成、Local Test 用のフル構成について、
同じビルドで取得した `.ulac` から出力した結果を SDK 版と比較した。
3 件とも TypeTree の 24 ノードが一致した。各 100 バイトの本体では
GameObject と MonoScript の参照 ID だけが異なり、`blueprintId` を含む固有の 68 バイトは一致した。
`fallbackStatus` は順に 3、1、1 だった。この比較時点では型テーブルのレイアウト識別子に差があった。

SDK を使わずに準備する Generic の Beacon も 24 ノードが一致した。
こちらは元の `.ulac` に PipelineManager がないため、独自出力の `blueprintId` は空になる。
SDK 版の ID は長さ 41 バイトで、整列分を含めて本体に 44 バイトの差がある。

## 標準型と圧縮方式の修正前に SDK と比較した結果

| 確認項目 | 最小構成 | フル構成 |
|---|---:|---:|
| アバター内の Transform | 23 | 72 |
| コンポーネントの種類と総数（Transform を含む） | 5 種、27 個 | 27 種、106 個 |
| 欠損スクリプト | 0 | 0 |
| 有効な Humanoid、リップシンク用メッシュ参照 | 両方正常 | 両方正常 |
| 基本レイヤーと特殊レイヤーの数 | 5、3 | 5、3 |
| ネットワーク ID 数 | 0 | 1 |
| 制約が参照する外部の Transform | 0 | ルートと子の 2 個 |
| スクリプトと表情アセットのプロパティの差 | 0 / 524 | 0 / 2,222 |
| Local Test 用マーカー | なし | なし |

フル構成では PhysBone、Contact、VRC の制約 6 種、Unity の ParentConstraint、パーティクル、Station、
Rigidbody、SpringJoint、BoxCollider、Camera、Light、AudioSource がロードされた。
前処理で PhysBone のある `Dynamics` に割り当てられたネットワーク ID は、割り当て先も値も両方の出力で一致した。
カメラから RenderTexture への参照、音声 2 クリップのフレーム数、カスタムレイヤーのコントローラーとマスクの有無も一致した。
フル構成では、スキンとパーティクルが同じ Mesh を参照し、外部の制約も同じ `FixedFrame` と子の `Pivot` を共有する。
描画や再生結果はこのテストの判定に含めない。

| 設定 | 前処理の時点 | SDK 版と Writer 版のロード後 |
|---|---|---|
| Descriptor の `unityVersion` | `6000.0.67f1` | 同じ |
| Descriptor の `sdkVersion` | `3.11.0-beta.3` | 同じ |
| PipelineManager の `assetBundleUnityVersion` | 空文字列 | 空文字列 |
| PipelineManager の `fallbackStatus` | 両方 0 | 最小 3、フル 1 |
| Descriptor の `animationHashSet` | 両方 0 件 | 最小 0 件、フル 5 件 |
| VRC 制約の `cachedExecutionGroupIndex` | フルの 6 件で 0 | 6 件とも −1 |

[キャプチャ](../LocalAvatar/AvatarCapture.cs) は、SDK の前処理時点で複製上のコンポーネントと参照先を記録する。
Unity の [OnPostprocessAllAssets](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetPostprocessor.OnPostprocessAllAssets.html)
で Prefab のインポートが通知されたときに同じ複製のスクリプトをもう一度取得する。
SDK が前処理後に設定した値もこれで反映される。元シーンの `fallbackStatus` は両構成ともビルド後も 0 のままだった。
前処理時点からの変化は最小 1 項目、フル 23 項目で、両出力で一致した。

### Writer が出力するフィールド

| 型 | 今回の固有フィールド数 | Writer の型ツリーの行数 |
|---|---:|---:|
| VRCAvatarDescriptor | 49 | 642 |
| PipelineManager | 6 | 24 |
| VRCPhysBone | 60 | 312 |

固有フィールド数に共通の `m_GameObject`、`m_Enabled`、`m_Script`、`m_Name` は含めない。
この 4 項目を含めると、VRCAvatarDescriptor は 53 項目、PipelineManager は 10 項目になる。
PipelineManager は `blueprintId` を含む固有の 6 項目を `.ulac` に記録し、
アップロード用の出力では明示した送信先 ID と照合する。Local Test でも ID はキャプチャ値を使う。
ID を割り当てずに検査するときは、Prefab 名にだけ一時 ID を使い、空の `blueprintId` を保持する。
[出力レイアウト](../../src/Unilacrum.AssetBundle/AvatarScriptLayout.cs) と
[テスト](../../tests/AvatarSerializationTests.cs) では、空配列でも要素の定義を保持する。
この比較で使用した SDK の `MonoScript` には `.dll` 付きのアセンブリ名を記録した。
値や行数が一致しても、型テーブルの識別子や全メタデータの一致は保証しない。

比較した項目では、ビルドごとに変わる名前やパスを除くとファイルサイズに差が残った。
今回の出力は最小構成で SDK 版 16,962 バイトと Writer 版 37,188 バイト、
フル構成で 46,192 バイトと 100,769 バイトだった。圧縮方式も異なるため、ファイルサイズはフィールド数の指標にはならない。

## 標準型と圧縮方式の修正後の検証

Unity 6000.0.67f1 の SDK を含まないプロジェクトで、自作 Prefab を Win64 と Linux64 向けにビルドした。
[レイアウト識別子のテスト](../../tests/TypeTreeTests.cs)に次の 8 型を追加した。
両ターゲットで GameObject、Transform、AssetBundle を含む 11 型の識別子が一致した。

- `ParticleSystem` は 3,848 行、`ParticleSystemRenderer` は 104 行。カスタムデータのラベル 10 個はキャプチャに残し、Player 向けの 40 行を削除した。
- Parent、Position、Rotation、Scale、Aim の各制約では、軸ごとに連続したフラグを書き、`m_Active` の後で境界を揃える。LookAt も同時に検証した。

アップロード用と Local Test 用の Writer は、本文に LZMA、ブロック表に LZ4HC を使う。
`checks/test-bundle.sh` の非圧縮、LZ4、LZMA を含む比較は両ターゲットで各 112 組が一致した。
別の自作データで、パーティクルの色・ベクトル・バースト・頂点ストリームと音声の先頭・末尾の値も Editor で読み戻した。

`MonoScript.m_AssemblyName` は [キャプチャ時](../../editor/SerializedObjectCapture.cs)の表記を保存する。
公開 API で自作スクリプトを読み戻した結果は両ターゲットで次のとおり。

| スクリプトの由来 | Unity Editor | 独自 Writer |
|---|---|---|
| 通常の C# ファイル | `Assembly-CSharp` | `Assembly-CSharp` |
| asmdef | `Local.Assembly` | `Local.Assembly` |
| ビルド済みプラグイン | `Local.Plugin.dll` | `Local.Plugin.dll` |

この検証に SDK は含まれない。SDK を含むフル構成の再計測は上の「AssetBundle のバイナリ比較」に示した。

## 参考資料　修正前の出力形式

以下は **変更前の `878cc67` 時点** で生成した自作データに限った個別の計測値。
当時のフル構成には今回追加した非既定値の目線や顔トラッキングの設定がない。SDK 版は Unity Editor が出力したファイルの構造を確認し、
Writer 版は同じ `.ulac` から再出力する際のレコードと圧縮前のサイズを計測した。
`--compare` は公開 API で検証できる範囲を繰り返す。ファイル形式を解析するコードは含めていない。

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

### 修正前に見つかった差

- **Unity 標準型**のレイアウト識別子は最小構成で 11/11、フル構成で 22/25 が一致した。
  フル構成では `ParticleSystem` の `CustomDataModule` 配下に 40 行の差があり、`ParticleSystemRenderer` と `ParentConstraint` にはフィールドのアライメント指定の差があった。
- **SDK スクリプト**は、アセンブリ名から拡張子を除くとアセンブリ名・名前空間・クラス名の組が全件一致した。
  `MonoScript.m_AssemblyName` は SDK 版で `.dll` 付き、Writer 版で拡張子なし。
  型テーブル上のスクリプト識別子とレイアウト識別子は、最小 2 型、フル 20 型の全件で異なった。
  同じフル構成を SDK で再ビルドした場合には 45 型の識別子は変化しなかった。
- **VRCAvatarDescriptor** の TypeTree は SDK 版が両構成とも 642 行、Writer 版が最小 337 行、フル 345 行。
  カメラ位置、視線、表情トラッキング、アニメーション設定などを省略していた。
- **PipelineManager** の固有フィールドは SDK 版で 6 個、Writer 版で 2 個。
  `launchedFromSDKPipeline`、`completedSDKPipeline`、`contentType`、`fallbackStatus` を Writer 版で省略していた。
  ロード後の最初の 2 項目はいずれも false、`contentType` は 0 で一致した。
- **VRCPhysBone** は SDK 版に Inspector の折りたたみ状態やギズモ表示など 11 項目が多かった。

## 検証の限界

今回の検査から VRChat がどの項目を検査したかは判断できない。
[VRChat のサーバー側のセキュリティチェック](https://help.vrchat.com/hc/en-us/articles/31264259544211-My-avatar-is-showing-Security-Checks-Failed)の合否はこのテストの対象外。
