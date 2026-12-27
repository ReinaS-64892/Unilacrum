<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# Unilacrum Unity

Unity Editor の **Tools → Unilacrum** にスクリプトの型情報を出力するメニューを追加します。
VRChat SDK Base と Avatars が両方ある場合は、別の Editor アセンブリでアバターのビルドとアップロードも有効になります。

Unilacrum のライセンスは AGPL-3.0-or-later です。ソースに `WITH AdditionRef-Unilacrum-Unity-VRCSDK-exception` と明記された部分にはリンク例外が適用されます。
キャプチャでは `Unilacrum.Exchange` と `Unilacrum.Unity.Runtime` を使用します。シーンの protobuf データをファイルで受け渡し、`Unilacrum.dll` と `Unilacrum.AssetBundle.dll` は別プロセスの Writer が使用します。リンク例外は Writer 全体には適用されません。
配布 ZIP に `LICENSE.md` と `AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt` を収録しています。Git 作業ツリーではリポジトリ直下の [LICENSE](../../LICENSE) と[リンク例外](../../AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt)を参照してください。

## 導入

旧パッケージ `io.github.reinas-64892.unilacrum.bindings` を使っている場合は、Unity を閉じてリンクまたはパッケージを置き換えてください。既存のメニュー、アセンブリ名、スクリプトの GUID は維持しています。

Git 作業ツリーから使う場合は、リポジトリ直下で次を実行します。

```bash
pkg=io.github.reinas-64892.unilacrum.unity
ln -s "$PWD/packages/$pkg" "/path/to/UnityProject/Packages/$pkg"
```

Unity Package Manager の **Install package from disk** でこのフォルダーの `package.json` を選ぶ方法もあります。作業ツリー外にコピーする場合は、リポジトリ直下で `python3 packaging/pack-editor.py` を実行し、`dist` の ZIP をプロジェクトの `Packages` 直下に展開します。ZIP はビルドに必要な Unilacrum のソースを `Source~` に含みます。Git 内のフォルダーだけを直接コピーした場合には、Unity を起動する前に環境変数 `UNILACRUM_ROOT` にリポジトリの絶対パスを指定してください。

## 選択したアバターをビルドする

- Writer の対象は **Unity 6000.0.67f1、Windows x64、D3D11** です。Windows Build Support と VRChat SDK Base / Avatars 3.11.0-beta.1 以降が必要です。
- Unity から `dotnet` を起動できるように .NET 10 以上の SDK を PATH に通します。初回は NuGet の依存関係を取得します。ライブラリを手動で Assets に入れる必要はありません。
- Writer はインストール済みの [7-Zip](https://www.7-zip.org/) を優先します。Windows は Program Files の `7-Zip/7z.exe`、Linux は `/usr/bin/7zz` や `/usr/bin/7z` などを確認します。任意の場所にインストールした場合は、Unity 起動前に環境変数 `ULAC_7ZIP` に信頼できる実行ファイルの絶対パスを指定してください。
- 7-Zip が見つからない場合や `ULAC_7ZIP=managed` を設定した場合は、従来の C# 版で圧縮します。指定したパスが無効な場合や圧縮に失敗した場合は、検査・送信を中止します。パッケージに 7-Zip 本体は含みません。
- この機能ではローカルの C# コードと SDK のビルドフックが動きます。信頼できるプロジェクトとパッケージを使用してください。

1. Hierarchy で有効な VRCAvatarDescriptor が付いたアバターのルートを **1 個** 選びます。
2. **Tools → Unilacrum → Build and Upload Selected Avatar...** を開きます。実行前に選択を変更した場合は、対象を選び直してメニューを開き直します。
3. **検査・送信する出力** を選びます。**ビルドと検査のみ** で、ID の予約や送信をせずに別の Unity Editor での検査まで実行できます。Blueprint ID が未設定なら、検査用の一時 ID は Prefab 名だけに使い、PipelineManager の ID は空のまま検査します。検査後に一時出力を削除します。
4. 送信するときは VRChat SDK にログインし、**ビルドしてアップロード…** を選びます。新規作成では名前と説明を入力し、PNG または JPEG のサムネイルを選びます。画像は中央を 4:3 に切り抜き、800 × 600 の PNG に変換します。
5. 読み込み検査後に、送信先の名前、ID、公開範囲、サイズを確認します。送信には最終確認と SDK が求める権利確認が必要です。

新規作成では、事前の確認後に名前と説明を VRChat に送り、非公開の ID を予約します。所有者と非公開の予約状態を確認してから、シーンの PipelineManager に ID を設定します。必要に応じてシーンを保存してください。設定後にビルドや検査を中止しても ID は残り、次回の実行で再利用します。PipelineManager がない場合は検査だけの実行でもコンポーネントを追加します。

すでに公開されているアバターを更新すると、**公開状態を維持したまま Windows 版を更新**します。既存の画像、説明、タグは変更しません。送信後に SDK の応答または再取得で Windows 版の更新を確認します。送信中の中断や応答エラーがあった場合は、再試行の前に SDK で反映状況を確認してください。

### GameObject 1 個で切り分ける

子のない GameObject に **Animator、VRCAvatarDescriptor、PipelineManager** を追加し、Animator の **Avatar** 欄を空にします。Transform を含めて 4 コンポーネントの状態で、同じビルドメニューを使用します。メッシュや代替リグは追加されません。まず **ビルドと検査のみ** でローカルの結果を確認できます。

元のオブジェクトと SDK の前処理後の複製がともにこの構成の場合だけ、リグとメッシュを省略できます。検査用 Editor でも 1 オブジェクトと 4 コンポーネントの構成を確認します。通常のアバターには有効なリグとメッシュが必要です。

## Unity の再ビルドで切り分ける

メニューを開くたびに通常の出力に戻ります。検査だけの場合も、アップロードする場合も同じ選択肢を使います。最終確認画面で出力の種類とサイズを確認できます。

| 検査・送信する出力 | 階層とアセットの扱い |
|---|---|
| Unilacrum の出力をそのまま使用 | 通常の動作です。Writer が生成したファイルを検査します。 |
| Unity で再ビルド（原本を参照） | 今回の Writer 出力からロードした階層に、SDK 前処理後の同じアバターが参照していたプロジェクトのアセットを結び直します。 |
| Unity で再ビルド（ロードしたメッシュ・材質を保持） | ロードしたメッシュ、材質、テクスチャ、リグ、マスク、表情メニューとパラメーターを一時 Prefab 内で共有します。材質の設定や頂点を手動で変換する処理はありません。 |

保持するのは **Writer の出力をロードした時点の値** です。最初のキャプチャでのテクスチャ縮小などはどの方式でも行われます。Unity が再シリアライズするため、出力のバイト列は変わります。
原本を参照する方式では、SDK の前処理で生成されたメニュー、パラメーター、メッシュ、材質などは前処理後の値を確保し、一時 Prefab 内で共有します。
両方式とも、前処理で生成された AnimatorController は SDK のビルドが終わる前に編集用のステートマシンごと確保します。前処理中だけ有効なファイルにも対応します。
保持方式でアニメーションが材質を切り替える場合は、クリップ表と各キーの参照位置を照合してロード済みの材質を結び直します。
参照が一致しない場合や、複製するコントローラーのグラフが 1 件あたり 4,096 オブジェクトを超える場合は停止します。
シェーダーのソース、音声、外部の参照先、スクリプトの型にはプロジェクトの原本が必要です。
このとき Unity が `AnimatorState` や `AnimatorStateTransition` などの編集専用オブジェクトを Bundle から除外したという警告を出すことがあります。自作サンプルでは再ロード後に Animator の遷移と材質の切り替えを確認しています。

再ビルドでは [AssetBundle.LoadFromFile](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/AssetBundle.LoadFromFile.html) と [BuildPipeline.BuildAssetBundles](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/BuildPipeline.BuildAssetBundles.html) を使います。対象は実行中のジョブが生成したファイルに限ります。
元の Bundle をアンロードしてから、同じ Prefab 名、内部パス、Bundle 名で Windows x64 用にビルドします。出力ファイルの大きさと Unity の BuildReport にある各アセットおよびヘッダーの合計サイズを確認します。
別の Editor で再ビルド前後の両方を開き、階層、コンポーネントの並び、メッシュ、材質スロット、アニメーションなどを照合します。保持方式ではメッシュ、材質、テクスチャについて、依存先の件数と名前、頂点数、シェーダー名、画像寸法なども比較します。
読み取り不可の Texture2D は、読み取り設定やミップ数を保ったまま一時 Prefab 内に複製します。材質は明示した描画順と、シェーダーから継承する設定の両方を維持します。
描画デバイスのない検査用 Editor では、描画順を継承する材質について、最初の SubShader の `Queue` タグも照合します。保存した設定とタグが一致し、実行時の描画順だけが異なった場合は警告と件数を表示します。タグや材質の上書き値が変わった場合は検査を中止します。
不一致の診断には項目名と件数を表示します。アセット名や設定値は診断に含みません。
原本が失われた場合や再ビルド、検査に失敗した場合は送信を中止します。どの方式でも SDK に渡すファイル名は `upload.vrca` です。サーバー側の判定やクライアント上の表示は、アップロード後に別途確認してください。

## 検査と対応範囲

- [VRChat SDK の公開 API](https://creators.vrchat.com/sdk/public-sdk-api/) の `Build` に合わせて、前処理後の複製をキャプチャします。通常の SDK 操作ではキャプチャは無効です。SDK が生成した Bundle は開かず、送信もしません。
- Descriptor や PhysBone は Unity の `SerializedObject` を使い、`[SerializeField]` 付きの private フィールドや Inspector で非表示の設定も保存します。一時 Prefab のインポート時に同じ複製を再確認し、SDK が後から設定したアニメーション一覧、制約の実行順、PipelineManager の `fallbackStatus` も反映します。通知がなければ警告を出し、前処理時点の値を使います。
- Blueprint ID がある場合、同じ SDK ビルド中の一時 Prefab とビルドレポートを照合し、Prefab 名とオブジェクトの識別子を取得します。`ULAC_PACKING` は取得件数を示します。Writer は公開 API の識別子から PathID を計算し、レポートで確認できないオブジェクトには独自の ID を割り当てます。送信先は引き続きユーザーが確認した ID に限定します。
- `capture.ulac` から独自 Writer が `upload.vrca` を作成します。スクリプトのアセンブリ名は `.dll` の有無を含めてキャプチャ時の表記を保ちます。Unity Editor の既定のビルドに合わせ、本文を LZMA、ブロック表を LZ4HC で圧縮します。PipelineManager に記録した Blueprint ID が指定した送信先と異なる場合は出力を中止します。Local Test 用のマーカーを含めません。PC の[ダウンロードと非圧縮サイズの上限](https://creators.vrchat.com/avatars/avatar-size-limits/)を確認します。
- 同じ Unity Editor を別プロセスで起動し、今回生成したファイルを標準 API で読み込みます。Prefab、ID、Descriptor、Animator、リグ、メッシュ、欠損スクリプトとアンロードを確認します。起動失敗、タイムアウト、クラッシュ、読み込みエラー、検査完了記録の欠落で送信を中止します。検査には SDK のインポート時間と追加のメモリが必要です。
- 送信には `UpdateAvatarBundle` または `CreateNewAvatar` を使用します。送信前に所有者や公開範囲、版、対象 ID、Windows 版の変更を再確認し、変更があれば停止します。既存の SDK の Build & Publish や Local Test の出力先は置き換えません。
- 取り込みは独自 Writer の対応範囲に限ります。任意のユーザースクリプトや `[SerializeReference]` のオブジェクトグラフには対応していません。画像は長辺 1024 ピクセルまで、シェーダーはプロジェクト内の対応する Forward 系と lilToon が対象です。検査は読み込みまでです。サーバーの受理、VRChat での外観、ギミックの動作は別途確認してください。
- 一時出力はプロジェクトの `Temp/Unilacrum-*` に作成します。再ビルド時のみ、`Assets/prefab-id-v1_*.ulacverify` という空のファイルを同期インポートして一時 Prefab を作り、処理後にメタファイルと一緒に削除します。メッシュや材質などを個別ファイルには保存しません。クラッシュや強制終了で残ったファイルは非公開データとして扱ってください。再起動時にアップロードが再開されることはありません。
