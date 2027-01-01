# SPDX-License-Identifier: AGPL-3.0-or-later
cmake_minimum_required(VERSION 3.22.1)
project(UnilacrumMetal LANGUAGES C CXX)

# Build glslang against the same optimizer and headers as the standalone tool.
set(SPIRV-Headers_SOURCE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/SPIRV-Headers")
set(SPIRV_SKIP_TESTS ON CACHE BOOL "")
set(SPIRV_WERROR OFF CACHE BOOL "")
set(GLSLANG_TESTS OFF CACHE BOOL "")
set(GLSLANG_ENABLE_INSTALL OFF CACHE BOOL "")
set(ENABLE_HLSL ON CACHE BOOL "")
set(ENABLE_OPT ON CACHE BOOL "")
set(SPIRV_CROSS_ENABLE_TESTS OFF CACHE BOOL "")
set(SPIRV_CROSS_SKIP_INSTALL ON CACHE BOOL "")
add_subdirectory(SPIRV-Tools EXCLUDE_FROM_ALL)
add_subdirectory(glslang EXCLUDE_FROM_ALL)
add_subdirectory(SPIRV-Cross EXCLUDE_FROM_ALL)

add_custom_target(metal-tools ALL DEPENDS glslang-standalone spirv-opt spirv-cross)
install(TARGETS glslang-standalone spirv-opt spirv-cross RUNTIME DESTINATION .)
