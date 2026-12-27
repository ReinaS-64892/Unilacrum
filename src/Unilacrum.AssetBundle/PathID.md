<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# アバターの PathID と CAB 名

Unity 6000.0.67f1 で Windows x64 向けにビルドした、非シーン・非 Variant の自作データで確認した規則。
この版の観測結果であり、他のビルド方式やバージョンへの適用は未確認。

## 入力と照合

[AvatarPackingCapture](../../packages/io.github.reinas-64892.unilacrum.unity/Tools~/Capture/AvatarPackingCapture.cs) は
SDK の前処理で複製したオブジェクトと、同じビルドで一時 Prefab に保存されたオブジェクトを対応させる。
元シーンと一時 Prefab のローカル ID は異なりうる。階層順、子の数、ルート以外の名前、コンポーネントの型と順序を照合し、階層が変わった場合は対応を採用しない。
材質などの永続アセットと MonoScript は元の参照から直接識別できる。
値のキャプチャ元は従来どおり SDK の前処理後の複製とその参照先。

対象はユーザーが指定した Blueprint ID と一致するビルドに限る。一時 Prefab のパス、GUID、Bundle 名、対象プラットフォームをビルドレポートと照合する。
[ObjectIdentifier](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Build.Content.ObjectIdentifier.html)
から計算した ID が同じファイルの [PackedAssetInfo.id](https://docs.unity3d.com/6000.0/Documentation/ScriptReference/Build.Reporting.PackedAssetInfo-id.html) に存在する場合だけ、その ID を使用する。
SDK の出力 Bundle は通常のビルド中に読み込まない。識別子を確認できない場合と匿名検査には独自の採番を使う。

## ファイル内の識別子

[AvatarPathIds.Calculate](AvatarPathIds.cs) は次の 44 バイトの MD4 の先頭 8 バイトを、リトルエンディアンの符号付き 64 ビット整数として読む。

| オフセット | 長さ | 値 |
| ---: | ---: | --- |
| 0 | 32 | GUID の小文字 16 進 ASCII 表記。ハイフンなし |
| 32 | 4 | fileType をリトルエンディアンで記録 |
| 36 | 8 | localIdentifierInFile を符号付きリトルエンディアンで記録 |

区切りや終端を含めない。fileType とオブジェクトのクラス ID は別の値。
計画内の連番は維持し、ローカル参照、オブジェクト表、スクリプト表、プリロードに同じ対応表を使う。
参照なしの 0、Bundle 自身の 1、外部ファイルへの参照は変換しない。
[単体テスト](../../tests/AvatarPathIdTests.cs) は自作 TextAsset、Prefab、Mesh の例と、負のローカル ID、参照先、衝突を検査する。

## ファイル名

アップロード用の Bundle 名は、末尾の 10 桁と `.prefab.unity3d` を含む小文字のファイル名。
[UnityFsWriter.ArchiveId](UnityFsWriter.cs) はこの名前を UTF-8 で符号化し、MD4 の 16 バイトを順に小文字の 16 進文字列にする。
先頭に `CAB-` を付けた名前は音声の `.resource` 参照にも使用する。これらのハッシュはファイル形式上の識別子であり、認証には使用しない。

## 同一ビルドの自作データでの比較

[検証手順](../../checks/AvatarUpload/README.md) の入力だけを対象に、SDK と Writer の両方で型と PathID が一致した数を調べた。件数に Bundle 自身を含む。

| 構成 | 型と PathID の一致 | オブジェクト本文の完全一致 |
| --- | ---: | ---: |
| GameObject 1 個 | 8 / 8 | 8 / 8 |
| 基本 Humanoid | 58 / 58 | 58 / 58 |
| フル構成 | 236 / 236 | 233 / 236 |

フル構成の差は AnimatorController 3 件。別領域の音声は PCM が一致し、2 個の FSB5 ヘッダーに差があった。
この直接比較は使い捨ての自作入力だけで実施した。[利用者による Publish 後の確認](../../checks/AvatarUpload/README.md)は別途記録した。
