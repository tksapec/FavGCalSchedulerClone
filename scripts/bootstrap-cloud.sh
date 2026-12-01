#!/usr/bin/env bash
set -euo pipefail
sdk_version="${DOTNET_SDK_VERSION:-10.0.404}"
dotnet_root="${DOTNET_ROOT:-${HOME}/.dotnet}"
if [[ -x "$dotnet_root/dotnet" ]] && "$dotnet_root/dotnet" --list-sdks | awk '{print $1}' | grep -Fxq "$sdk_version"; then
  echo ".NET SDK $sdk_version already installed at $dotnet_root"
  exit 0
fi
installer="$(mktemp)"
trap 'rm -f "$installer"' EXIT
curl --fail --location --silent --show-error https://dot.net/v1/dotnet-install.sh -o "$installer"
bash "$installer" --version "$sdk_version" --install-dir "$dotnet_root" --no-path
