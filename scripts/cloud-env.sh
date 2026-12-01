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
    uname -a
    cat /etc/os-release
    df -h "$repo_root"
    dotnet --info
    dotnet nuget list source
    git -C "$repo_root" status --short --branch
    git -C "$repo_root" ls-remote origin HEAD
    ;;
  restore)
    dotnet restore "$repo_root/FavGCalSchedulerClone.sln" -p:EnableWindowsTargeting=true
    ;;
  build)
    dotnet build "$repo_root/FavGCalSchedulerClone.sln" -p:EnableWindowsTargeting=true --no-restore
    ;;
  test)
    dotnet test "$repo_root/FavGCalSchedulerClone.sln" -p:EnableWindowsTargeting=true --no-restore
    ;;
  core-test)
    (
      cd "$repo_root/FavGCalSchedulerClone.Core.Tests"
      artifacts_directory="$(mktemp -d)"
      trap 'rm -rf "$artifacts_directory"' EXIT
      VSTEST_ARTIFACTS_DIRECTORY="$artifacts_directory" dotnet test FavGCalSchedulerClone.Core.Tests.csproj
    )
    ;;
  *) echo "usage: $0 {check|restore|build|test|core-test}" >&2; exit 2 ;;
esac
