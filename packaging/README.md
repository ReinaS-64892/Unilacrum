# Unilacrum

Unity 用のシーン交換ライブラリ。参照版は Unity 6000.0.67f1。

1. 外部アプリで生成したファイルを拡張子 `.ulac.bytes` で Assets に配置する。
2. 空の GameObject に UnilacrumLoader を追加し、Package にその TextAsset を割り当てる。
3. 必要に応じて Solid Color Shader に Unlit/Color または URP の Unlit を指定し、再生する。

スクリプトからは Unilacrum.ScenePackage.Read と Unilacrum.Unity.UnityScene.Export を使う。
Animation モジュールが有効な Unity Editor では、FBX からインポート済みの Humanoid クリップを
`Unilacrum.Editor.HumanMotionImporter.Import(clip)` で姿勢サンプル付きの SceneAnimation に変換できる。
体、指を含む筋肉、手足の IK 目標が対象。既定では Unity が公開する Animator カーブのキーと接線も保持する。

パッケージは Google.Protobuf と System.Runtime.CompilerServices.Unsafe を含む。同じ DLL を他の場所に重複配置しないこと。
VPM は導入手段であり、VRChat のワールド内での Udon 実行には対応していない。

[ソースと使用例](https://github.com/ReinaS-64892/Unilacrum)
