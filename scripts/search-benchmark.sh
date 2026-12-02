#!/usr/bin/env bash
set -euo pipefail
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet_root="${DOTNET_ROOT:-${HOME}/.dotnet}"
export DOTNET_ROOT="$dotnet_root"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
cd "$repo_root"
dotnet run --project FavGCalSchedulerClone.SearchBenchmarks/FavGCalSchedulerClone.SearchBenchmarks.csproj --configuration Release -- "$@"
