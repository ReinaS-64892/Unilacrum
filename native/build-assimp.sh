#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")"
if [[ ! -f assimp/CMakeLists.txt ]]; then
    echo "Run git submodule update --init -- native/assimp from the repository root." >&2
    exit 1
fi

# The bundled zlib redefines fdopen on Darwin, breaking the SDK's stdio.h.
# Keep minizip bundled so the CLI does not depend on a Homebrew installation.
bundled_zlib=ON
if [[ $OSTYPE == darwin* ]]; then
    bundled_zlib=OFF
fi

# Match the formats accepted by ModelImporter and FbxModel.
configure=(-S assimp -B obj/assimp)
if [[ -n ${ULAC_WINDOWS_ARCH:-} ]]; then
    configure+=(-A "$ULAC_WINDOWS_ARCH")
elif [[ -n ${ULAC_MACOS_ARCH:-} ]]; then
    configure+=("-DCMAKE_OSX_ARCHITECTURES=$ULAC_MACOS_ARCH")
fi
cmake "${configure[@]}" -DCMAKE_BUILD_TYPE=Release \
    -DBUILD_SHARED_LIBS=ON -DASSIMP_BUILD_TESTS=OFF -DASSIMP_WARNINGS_AS_ERRORS=OFF \
    -DASSIMP_BUILD_ZLIB="$bundled_zlib" -DASSIMP_BUILD_MINIZIP=ON -DASSIMP_NO_EXPORT=ON \
    -DASSIMP_BUILD_ALL_IMPORTERS_BY_DEFAULT=OFF \
    -DASSIMP_BUILD_FBX_IMPORTER=ON -DASSIMP_BUILD_OBJ_IMPORTER=ON \
    -DASSIMP_BUILD_COLLADA_IMPORTER=ON
cmake --build obj/assimp --config Release --target assimp --parallel "${JOBS:-4}"

mkdir -p bin/assimp
case "$OSTYPE" in
    linux*) cp -L obj/assimp/bin/libassimp.so bin/assimp/ ;;
    darwin*) cp -L obj/assimp/bin/libassimp.dylib bin/assimp/ ;;
    msys*|cygwin*) cp obj/assimp/bin/Release/assimp*.dll bin/assimp/assimp.dll ;;
    *) echo "Unsupported host: $OSTYPE" >&2; exit 1 ;;
esac
cp assimp/LICENSE bin/assimp/assimp-LICENSE
cp assimp/contrib/zlib/LICENSE bin/assimp/zlib-LICENSE
cp assimp/contrib/pugixml/LICENSE.md bin/assimp/pugixml-LICENSE
cp assimp/contrib/utf8cpp/doc/LICENSE bin/assimp/utf8cpp-LICENSE
cp assimp/contrib/rapidjson/license.txt bin/assimp/rapidjson-LICENSE
cp assimp/contrib/earcut-hpp/LICENSE bin/assimp/earcut-LICENSE
