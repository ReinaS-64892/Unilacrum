# SPDX-License-Identifier: AGPL-3.0-or-later
cmake_minimum_required(VERSION 3.20)
project(unilacrum_ufbx LANGUAGES C)

add_library(unilacrum_ufbx SHARED bridge.c skin.c tangents.c
    "${UFBX_SOURCE}/ufbx.c" "${MIKKTSPACE_SOURCE}/mikktspace.c")
target_include_directories(unilacrum_ufbx PRIVATE "${UFBX_SOURCE}" "${MIKKTSPACE_SOURCE}")
target_compile_features(unilacrum_ufbx PRIVATE c_std_11)
