#!/usr/bin/env bash
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
dotnet run -c Release --project "$repo/checks/ProjectReport" -- "$repo" "$@"
