<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# Unilacrum

Unity Editor の再生モード用のシーン交換ライブラリ。Unity Player ビルドは対象外です。参照版は Unity 6000.0.67f1。

1. 外部アプリで生成したファイルを拡張子 `.ulac.bytes` で Assets に配置する。
2. 空の GameObject に UnilacrumLoader を追加し、Package にその TextAsset を割り当てる。
3. 必要に応じて Solid Color Shader に Unlit/Color または URP の Unlit を指定し、再生する。

スクリプトからは Unilacrum.ScenePackage.Read と Unilacrum.Unity.UnityScene.Export を使う。

階層最適化を指定したモデルを `UnityScene.Export` で復元すると、スキンの変形に必要なボーンは
Unity のインポート結果より多く残る場合がある。すべてのボーンを直接操作する場合は
`UnityScene.ExportExpanded(scene)` を使う。最適化済みの FBX のスキンを取得するときは、
モデルの複製に `AnimatorUtility.DeoptimizeTransformHierarchy` を適用してから取得する。

インポート済みのメッシュは `UnityScene.CaptureMesh(scene, meshId, mesh)` で保存できる。
スキンや BlendShape がある場合は同じメッシュを使うレンダラーを指定し、
`UnityScene.CaptureDeformation(node, renderer, t => nodeIds[t])` で骨と頂点の対応、メッシュとレンダラーの境界、スキニング品質、画面外更新、スキンのモーションベクトル設定を保存する。
Read/Write が無効なメッシュは Editor の非再生時に取り込む。

Animation モジュールが有効な Unity Editor では、FBX からインポート済みの Humanoid クリップを
`Unilacrum.Editor.HumanMotionImporter.Import(clip)` で姿勢サンプル付きの SceneAnimation に変換できる。
体、指を含む筋肉、手足の IK 目標が対象。既定では Unity が公開する Animator カーブのキーと接線も保持する。

ルート移動を含む姿勢の保存には `Unilacrum.Editor.HumanMotionImporter.ImportPlayback(clip, animator)` を使う。
再生時は `Unilacrum.Unity.HumanMotion.ApplyPlayback(target, rootId, animation, elapsed, origin)` に
開始時のワールド座標と回転を表す固定の `UnityEngine.Pose` を渡す。イベントは保存し、IK 目標は含まない。

Unity が FBX から生成したクリップの数値カーブを保存する場合は、
`Unilacrum.Editor.AnimationCurveImporter.Attach(scene, index, clip)` で同じ長さのクリップに追加する。
`scene.Animations[index].ImportedCurves` にパス、型名、プロパティ名と各キーを保持する。

カーブ、イベント、ループ・ルート設定をまとめて取り込むには
`Unilacrum.Editor.AnimationCurveImporter.Import(clip)` を使う。
`Unilacrum.Editor.AnimationClipExporter.Create(animation)` はそのデータから編集可能なクリップを生成する。
イベントにオブジェクト参照がある場合は、第 2 引数に GUID と fileID からアセットを解決する関数を渡す。
外部の加算参照姿勢がある場合は `AnimationCurveImporter.ImportAll(clips)` でまとめて取り込み、
`AnimationClipExporter.CreateAll(animations, out var previews)` で共有プレビューも復元する。
ノード別の Legacy プレイヤーは `UnityScene.Export` で作成される。
戻り値の `BindLegacyClips(clips)` にシーンと同じ順序でクリップを渡すと、各ノードの既定クリップと再生対象を復元する。
単一のプレイヤーの場合は `UnityScene.AttachLegacyAnimation(root, clips)` で復元したモデルに
`Animation` を追加できる。クリップをインポート順に渡すと、先頭が既定の再生対象になる。
生成したクリップとプレビューは呼び出し側でアセットに保存するか、使用後に破棄する。

パッケージは Google.Protobuf と System.Runtime.CompilerServices.Unsafe を含む。同じ DLL を他の場所に重複配置しないこと。
VPM は導入手段であり、VRChat のワールド内での Udon 実行には対応していない。

Unilacrum のライセンスは [AGPL-3.0-or-later](LICENSE.md) です。ソースで指定された Unity Editor 連携部分には[リンク例外](AdditionRef-Unilacrum-Unity-VRCSDK-exception.txt)が適用されます。依存ライブラリのライセンスは [Third Party Notices](Third%20Party%20Notices.md) を参照してください。

同梱の Unilacrum DLL に対応するソースとビルド設定は `Source~/` にあります。
パッケージのルートで `dotnet build Source~/unity -c Release -p:UnityManaged="/path/to/Editor/Data/Managed/UnityEngine"` を実行すると再ビルドできます。
Unity のインストール先に合わせてパスを変更してください。旧版の `Unilacrum.dll` とは併用できません。

[ソースと使用例](https://github.com/ReinaS-64892/Unilacrum)
