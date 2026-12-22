# Phase 7 — 独自 AssetBundle 出力の基盤

対象は Unity 6000.0.67f1、StandaloneLinux64 と StandaloneWindows64。
このライブラリは Unity に依存しない。現時点で Prefab からロード可能な Bundle を作れるのは
[Editor 経路](../../editor/BundleBuilder.cs)のみ。

## 公開資料と採用範囲

- [Unity 6 の AssetBundle 概要](https://docs.unity3d.com/6000.0/Documentation/Manual/AssetBundlesIntro.html)
  に沿って、オブジェクトを保持する SerializedFile と外側のアーカイブを分ける。
  初期対象は単一 Prefab、単一 SerializedFile。外部リソースストリームは対象外。
- [Unity 6 の圧縮形式](https://docs.unity3d.com/6000.0/Documentation/Manual/assetbundles-compression-format.html)
  に合わせ、非圧縮と 128 KiB 単位の LZ4 を選択できるようにした。
- [UnityFS の非公式な公開形式記述](https://reverseengineering.wiki/index.php/Format%3AUnity_asset_bundle_%28UnityFS%29)
  を参考に、ビッグエンディアンのヘッダー、ブロック表、ディレクトリ、データ部の順で書き出す。
  フォーマット版 8、16 バイト境界、非圧縮の表、ゼロのハッシュ欄、ノードフラグ 4 は
  実験上の選択であり、対象 Editor での受理は未確認。
- [ContentBuildInterface.WriteSerializedFile](https://docs.unity3d.com/ja/current/ScriptReference/Build.Content.ContentBuildInterface.WriteSerializedFile.html)
  は公式資料で内部用とされており、使用しない。

## 現在の出力と検証

1. PrefabPlan は SceneDocument.Validate の親優先順で GameObject と Transform を採番する。
   0 は参照なし、1 は Bundle 用に予約する。Mesh と Material は種類別に初出時に採番し、
   同じリソースへの参照を再利用する。ID はこの計画内だけで有効。
   複数ルート、汎用コンポーネント、外部描画参照、未展開 Prefab、シーン設定を拒否する。
2. リポジトリ直下で `bash checks/test-bundle.sh Win64` または `bash checks/test-bundle.sh Linux64`
   を実行すると、一時ディレクトリの *.plan.json に採番結果が残る。
   compatibility.json は Unity 製の出力を比較する。採番結果はまだビルドに使わない。
3. 内部の UnityFsWriter は、将来のエンコーダーが生成する単一のデータ領域を受け取る。
   全ブロックをメモリに保持するため小規模な実験向け。圧縮で縮まないブロックはそのまま格納する。
   `dotnet test tests` は自作のダミーデータで境界・出力長・入力エラーを確認する。
   Bundle の読み戻しや解析は行わない。

## Phase 8 に必要な検証

今回確認した公式資料だけでは、SerializedFile の型表、オブジェクト表、型ごとのフィールド配置、
参照形式、プラットフォーム値を確定できていない。各項目の公開仕様と対象バージョンへの適用可否を確認する。
最初の対象を Root の GameObject、Transform、AssetBundle のアセット登録情報に限定し、
非圧縮の自作出力を IFixtureBuilder に接続する。Unity Editor の標準 API でロードして
source と Unity 製の双方に一致した場合に限り、その対象の互換性を確認済みとする。
