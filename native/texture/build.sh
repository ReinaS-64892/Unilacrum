#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
cd "$(dirname "$0")"
cmake -S . -B obj -DCMAKE_BUILD_TYPE=Release "$@"
cmake --build obj --config Release --parallel "${CMAKE_BUILD_PARALLEL_LEVEL:-4}"
cmake --install obj --config Release --prefix "$PWD/bin"
