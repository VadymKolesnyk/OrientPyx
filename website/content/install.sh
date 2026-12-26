#!/bin/bash
# Installs the latest OrientPyx on a Mac with one command (published with the documentation site):
#   curl -fsSL https://vadymkolesnyk.github.io/OrientPyx/install.sh | bash
# Takes the portable .app, not the .pkg: under sudo the package's postinstall would start the program as root. A file
# downloaded by curl has no quarantine mark, so Gatekeeper does not stop the unsigned program.
set -euo pipefail

# In a function, so a half-downloaded script does nothing.
main() {
  local apps="/Applications" arch="x64" sudo="" app new
  app="$apps/OrientPyx.app"

  if [[ "$(uname -s)" != "Darwin" ]]; then
    echo "Цей скрипт лише для macOS." >&2
    exit 1
  fi
  if pgrep -xq OrientPyx; then
    echo "OrientPyx зараз запущена. Закрийте її і виконайте команду ще раз." >&2
    exit 1
  fi
  # Not uname -m: a terminal running under Rosetta reports an Intel processor.
  if [[ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" == "1" ]]; then arch="arm64"; fi

  tmp="$(mktemp -d)"
  trap 'rm -rf "$tmp"' EXIT

  echo "Завантажую OrientPyx…"
  curl -fL --progress-bar -o "$tmp/app.zip" \
    "https://github.com/VadymKolesnyk/OrientPyx/releases/latest/download/OrientPyx-osx-$arch-Portable.zip"
  ditto -xk "$tmp/app.zip" "$tmp"
  new="$tmp/OrientPyx.app"
  [[ -x "$new/Contents/MacOS/OrientPyx" ]] || { echo "Завантажений архів пошкоджений." >&2; exit 1; }

  # A copy installed by the .pkg belongs to root.
  if [[ ! -w "$apps" || ( -e "$app" && ! -O "$app" ) ]]; then
    echo "Щоб записати програму в «Програми», потрібен пароль від Mac."
    sudo="sudo"
  fi
  $sudo rm -rf "$app"
  $sudo ditto "$new" "$app"
  # The user's own, so the program can update itself.
  if [[ -n "$sudo" ]]; then sudo chown -R "$(id -un)" "$app"; fi

  echo "Готово: $app"
  open "$app"
}

main
