# SPDX-License-Identifier: AGPL-3.0-or-later
cmake_minimum_required(VERSION 3.22)
project(UnilacrumTexture LANGUAGES C CXX)
include(FetchContent)
if(POLICY CMP0135)
    cmake_policy(SET CMP0135 NEW)
endif()
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)

# Only the CPU block routines are needed. Do not build DDS, WIC, D3D or CLI tools.
function(microsoft name revision digest)
    FetchContent_Declare(${name}
        URL https://codeload.github.com/microsoft/${name}/tar.gz/${revision}
        URL_HASH SHA256=${digest} SOURCE_SUBDIR unused)
    FetchContent_MakeAvailable(${name})
    string(TOLOWER "${name}" key)
    set(${name} "${${key}_SOURCE_DIR}" PARENT_SCOPE)
    install(FILES "${${key}_SOURCE_DIR}/LICENSE" DESTINATION . RENAME "${name}-LICENSE")
endfunction()
microsoft(DirectXTex ae4370c788f4cd52b347eba30912ab255cfc90ec
          df646ea75683b872e2bba536b55a93ea74e042d26ab587c87af74785a70ff3a4)
microsoft(DirectXMath 93e6399d6d15e1e57f80b5cea04d5a8eb892d693
          5df86719dff4f5c10418de4ed3b2e8a77e41ccf8aeab3f74d2810a45e0935df7)

set(bc "${DirectXTex}/DirectXTex")
add_library(unilacrum_texture SHARED texture.cpp
    "${bc}/BC.cpp" "${bc}/BC4BC5.cpp" "${bc}/BC6HBC7.cpp")
target_compile_features(unilacrum_texture PRIVATE cxx_std_17)
target_include_directories(unilacrum_texture PRIVATE "${bc}" "${DirectXMath}/Inc")
if(NOT WIN32)
    microsoft(DirectX-Headers 4f308ef5a88aa602c512e5a1bf47801db851d79c
              bd2eb7c9d0c4f5bf88dd9dc2bd317ad3e5ea663e95274cd6b3d05aaa190a491d)
    set(headers "${DirectX-Headers}/include")
    # DirectXMath uses the open source SAL header from the .NET runtime.
    set(runtime https://raw.githubusercontent.com/dotnet/runtime/60629d14374c56f1cb51819049ad1fa529307f8d)
    set(pal "${CMAKE_CURRENT_BINARY_DIR}/pal")
    file(DOWNLOAD "${runtime}/src/coreclr/pal/inc/rt/sal.h" "${pal}/sal.h"
        EXPECTED_HASH SHA256=e26ee611231a859b5a800eb2e1606e7ca03b8e3981d7c98cf1ca20c89b658b68 TLS_VERIFY ON)
    file(DOWNLOAD "${runtime}/LICENSE.TXT" "${pal}/dotnet-runtime-LICENSE"
        EXPECTED_HASH SHA256=cfc21f5e8bd655ae997eec916138b707b1d290b83272c02a95c9f821b8c87310 TLS_VERIFY ON)
    install(FILES "${pal}/dotnet-runtime-LICENSE" DESTINATION .)
    target_include_directories(unilacrum_texture PRIVATE "${headers}" "${headers}/wsl/stubs" "${pal}")
endif()

set(ASTCENC_CLI OFF CACHE BOOL "")
set(ASTCENC_WERROR OFF CACHE BOOL "")
set(ASTCENC_UNIVERSAL_BUILD OFF CACHE BOOL "")
if(CMAKE_SYSTEM_PROCESSOR MATCHES "^(AMD64|amd64|x86_64)$")
    set(isa sse2)
elseif(CMAKE_SYSTEM_PROCESSOR MATCHES "^(aarch64|arm64|ARM64)$")
    set(isa neon)
else()
    set(isa none)
endif()
string(TOUPPER "${isa}" backend)
set(ASTCENC_ISA_${backend} ON CACHE BOOL "")
FetchContent_Declare(astcenc
    URL https://codeload.github.com/ARM-software/astc-encoder/tar.gz/0affb51aaf0e0de3a8b038fa32487d59754a1eed
    URL_HASH SHA256=2dab18a2d89609d45b83b0395b5b0865358edcf65dba440ff7ebb2c74909a682)
FetchContent_MakeAvailable(astcenc)
target_link_libraries(unilacrum_texture PRIVATE astcenc-${isa}-static)
install(FILES "${astcenc_SOURCE_DIR}/LICENSE.txt" DESTINATION . RENAME astcenc-LICENSE)
install(TARGETS unilacrum_texture LIBRARY DESTINATION . RUNTIME DESTINATION .)
