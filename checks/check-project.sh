#!/usr/bin/env bash
# SPDX-License-Identifier: AGPL-3.0-or-later
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
dotnet run -c Release --project "$repo/checks/ProjectReport" -- "$repo" "$@"
