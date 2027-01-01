<!-- SPDX-License-Identifier: AGPL-3.0-or-later -->

# iOS 用のシェーダー変換ツール

Unilacrum のルートで実行する。Git、Bash、CMake 3.22.1 以降、Ninja、Python 3、C/C++ コンパイラを使う。

```sh
git submodule update --init --jobs 4 -- native/metal
bash native/metal/build.sh
ULAC_TEST_METAL="$PWD/native/metal/bin/host" dotnet test tests -c Release --filter FullyQualifiedName~MetalShaderTests
```

4 件のサブモジュールは Khronos の `vulkan-sdk-1.4.341.0` に合わせて固定した。
更新時には glslang の `known_good.json` で SPIRV-Tools と SPIRV-Headers のコミットを確認する。
SPIRV-Headers はビルド時に参照する。glslang にも同じ SPIRV-Tools を静的リンクする。

`build.sh` は標準出力にツールのディレクトリを返す。並列数は `JOBS` で指定する。
ホスト用の出力は `bin/host/`、配布用は第 1 引数に指定した RID に応じて `bin/<RID>/` に置く。
Linux 用は同じ CPU のホスト、macOS 用は Xcode のツールチェイン、Windows 用は Linux の MinGW で作る。
`licenses/` に各ライセンスと Git リビジョンを保存する。

MofuRun の配布版はこのディレクトリを丸ごと実行ファイル横の `metal/` に収録する。
必要なファイルは `glslang`、`spirv-opt`、`spirv-cross`（Windows では .exe）。
SDK のソースは利用者のプロジェクトから読む。変換ツールを PATH から探索しない。
