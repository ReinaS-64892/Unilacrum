#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")"
target=${1:-host}
flags=(-DCMAKE_BUILD_TYPE=Release)
suffix=
install_flags=(--config Release)
case "$target" in
    host) [[ $OSTYPE != msys* && $OSTYPE != cygwin* ]] || suffix=.exe ;;
    linux-x64|linux-arm64) ;; # native runners
    osx-x64) flags+=(-DCMAKE_OSX_ARCHITECTURES=x86_64) ;;
    osx-arm64) flags+=(-DCMAKE_OSX_ARCHITECTURES=arm64) ;;
    win-x64|win-arm64)
        suffix=.exe
        install_flags+=(--strip)
        triplet=x86_64-w64-mingw32
        if [[ $target == win-arm64 ]]; then triplet=aarch64-w64-mingw32; fi
        flags+=(-DCMAKE_SYSTEM_NAME=Windows "-DCMAKE_C_COMPILER=$triplet-gcc"
            "-DCMAKE_CXX_COMPILER=$triplet-g++" "-DCMAKE_RC_COMPILER=$triplet-windres"
            -DCMAKE_EXE_LINKER_FLAGS=-static)
        ;;
    *) echo "Unsupported Metal tools target: $target" >&2; exit 1 ;;
esac
projects=(glslang SPIRV-Tools SPIRV-Headers SPIRV-Cross)
for project in "${projects[@]}"; do
    if [[ ! -f $project/CMakeLists.txt ]]; then
        echo "Run git submodule update --init -- native/metal in Unilacrum." >&2
        exit 1
    fi
done
build="$PWD/obj/$target"
out="$PWD/bin/$target"
mkdir -p "$build" "$out"
if command -v flock >/dev/null; then
    exec 9>"$build/build.lock"
    flock 9
fi
# A package cache hit must not need the native toolchain. Invalidate source builds
# together when any gitlink or the build recipe changes.
key=$(git hash-object build.sh CMakeLists.txt
    for project in "${projects[@]}"; do git -C "$project" rev-parse HEAD; done)
notices=true
for project in "${projects[@]}"; do
    if [[ ! -s $out/licenses/$project/revision ]]; then notices=false; fi
done
if [[ -f $build/installed && $(<"$build/installed") == "$key" &&
      -x $out/glslang$suffix && -x $out/spirv-opt$suffix && -x $out/spirv-cross$suffix &&
      $notices == true ]]; then
    printf '%s\n' "$out"
    exit 0
fi
{
    cmake -S . -B "$build" -G Ninja "${flags[@]}"
    cmake --build "$build" --target metal-tools --parallel "${JOBS:-4}"
    cmake --install "$build" --prefix "$out" "${install_flags[@]}"
    for tool in glslang spirv-opt spirv-cross; do test -s "$out/$tool$suffix"; done
    for project in "${projects[@]}"; do
        dest="$out/licenses/$project"
        mkdir -p "$dest"
        if [[ $project == glslang ]]; then cp "$project/LICENSE.txt" "$dest/"; else cp "$project/LICENSE" "$dest/"; fi
        if [[ -d $project/LICENSES ]]; then cp -R "$project/LICENSES" "$dest/"; fi
        git -C "$project" rev-parse HEAD > "$dest/revision"
    done
    printf '%s\n' "$key" > "$build/installed"
} >&2
printf '%s\n' "$out"
