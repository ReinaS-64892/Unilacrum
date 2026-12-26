# Unilacrum Unity

Unity Editor の **Tools → Unilacrum** にスクリプトの型情報を出力するメニューを追加します。
VRChat SDK Base と Avatars が両方ある場合は、別の Editor アセンブリでアバターのビルドとアップロードも有効になります。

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
- この機能ではローカルの C# コードと SDK のビルドフックが動きます。信頼できるプロジェクトとパッケージを使用してください。

1. Hierarchy で有効な VRCAvatarDescriptor が付いたアバターのルートを **1 個** 選びます。
2. **Tools → Unilacrum → Build and Upload Selected Avatar...** を開きます。実行前に選択を変更した場合は、対象を選び直してメニューを開き直します。
3. **ビルドと検査のみ** で、ID の予約や送信をせずに別の Unity Editor での検査まで実行できます。Blueprint ID が未設定なら、検査用の一時 ID は Prefab 名だけに使い、PipelineManager の ID は空のまま検査します。検査後に一時出力を削除します。
4. 送信するときは VRChat SDK にログインし、**ビルドしてアップロード…** を選びます。新規作成では名前と説明を入力し、PNG または JPEG のサムネイルを選びます。画像は中央を 4:3 に切り抜き、800 × 600 の PNG に変換します。
5. 読み込み検査後に、送信先の名前、ID、公開範囲、サイズを確認します。送信には最終確認と SDK が求める権利確認が必要です。

新規作成では、事前の確認後に名前と説明を VRChat に送り、非公開の ID を予約します。所有者と非公開の予約状態を確認してから、シーンの PipelineManager に ID を設定します。必要に応じてシーンを保存してください。設定後にビルドや検査を中止しても ID は残り、次回の実行で再利用します。PipelineManager がない場合は検査だけの実行でもコンポーネントを追加します。

すでに公開されているアバターを更新すると、**公開状態を維持したまま Windows 版を更新**します。既存の画像、説明、タグは変更しません。送信後に SDK の応答または再取得で Windows 版の更新を確認します。送信中の中断や応答エラーがあった場合は、再試行の前に SDK で反映状況を確認してください。

## 検査と対応範囲

- [VRChat SDK の公開 API](https://creators.vrchat.com/sdk/public-sdk-api/) の `Build` に合わせて、前処理後の複製をキャプチャします。通常の SDK 操作ではキャプチャは無効です。SDK が生成した Bundle は開かず、送信もしません。
- Descriptor や PhysBone は Unity の `SerializedObject` を使い、`[SerializeField]` 付きの private フィールドや Inspector で非表示の設定も保存します。一時 Prefab のインポート時に同じ複製を再確認し、SDK が後から設定したアニメーション一覧、制約の実行順、PipelineManager の `fallbackStatus` も反映します。通知がなければ警告を出し、前処理時点の値を使います。
- `capture.ulac` から独自 Writer が `upload.vrca` を作成します。スクリプトのアセンブリ名は `.dll` の有無を含めてキャプチャ時の表記を保ちます。Unity Editor の既定のビルドに合わせ、本文を LZMA、ブロック表を LZ4HC で圧縮します。PipelineManager に記録した Blueprint ID が指定した送信先と異なる場合は出力を中止します。Local Test 用のマーカーを含めません。PC の[ダウンロードと非圧縮サイズの上限](https://creators.vrchat.com/avatars/avatar-size-limits/)を確認します。
- 同じ Unity Editor を別プロセスで起動し、今回生成したファイルを標準 API で読み込みます。Prefab、ID、Descriptor、Animator、リグ、メッシュ、欠損スクリプトとアンロードを確認します。起動失敗、タイムアウト、クラッシュ、読み込みエラー、検査完了記録の欠落で送信を中止します。検査には SDK のインポート時間と追加のメモリが必要です。
- 送信には `UpdateAvatarBundle` または `CreateNewAvatar` を使用します。送信前に所有者や公開範囲、版、対象 ID、Windows 版の変更を再確認し、変更があれば停止します。既存の SDK の Build & Publish や Local Test の出力先は置き換えません。
- 取り込みは独自 Writer の対応範囲に限ります。任意のユーザースクリプトや `[SerializeReference]` のオブジェクトグラフには対応していません。画像は長辺 1024 ピクセルまで、シェーダーはプロジェクト内の対応する Forward 系と lilToon が対象です。検査は読み込みまでです。サーバーの受理、VRChat での外観、ギミックの動作は別途確認してください。
- 一時ファイルはプロジェクトの `Temp/Unilacrum-*` に作成します。クラッシュや強制終了で残った場合は非公開データとして扱ってください。再起動時にアップロードが再開されることはありません。
