#!/usr/bin/env bash
set -euo pipefail
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet_root="${DOTNET_ROOT:-${HOME}/.dotnet}"
export DOTNET_ROOT="$dotnet_root"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
case "${1:-check}" in
  check)
    (
      cd "$repo_root"
      uname -a
      cat /etc/os-release
      df -h "$repo_root"
      dotnet --info
      dotnet nuget list source
      git status --short --branch
      git ls-remote origin HEAD
    )
    ;;
  restore)
    (cd "$repo_root" && dotnet restore FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true)
    ;;
  build)
    (cd "$repo_root" && dotnet build FavGCalSchedulerClone.sln --configuration Release -p:EnableWindowsTargeting=true --no-restore)
    ;;
  test|core-test)
    (
      cd "$repo_root"
      artifacts_directory="$(mktemp -d)"
      trap 'rm -rf "$artifacts_directory"' EXIT
      mkdir -p "$artifacts_directory/tmp" "$artifacts_directory/vstest"
      TMPDIR="$artifacts_directory/tmp" VSTEST_ARTIFACTS_DIRECTORY="$artifacts_directory/vstest" dotnet test FavGCalSchedulerClone.Core.Tests/FavGCalSchedulerClone.Core.Tests.csproj --configuration Release
    )
    ;;
  windows-test)
    (cd "$repo_root" && dotnet test FavGCalSchedulerClone.sln --configuration Release -p:EnableWindowsTargeting=true)
    ;;
  *) echo "usage: $0 {check|restore|build|test|core-test|windows-test}" >&2; exit 2 ;;
esac
