#!/usr/bin/env bash
# Builds the Rust cdylib and generates UniFFI C# bindings for apps/windows/Scrova.Core.
# Run inside the project dev shell: `direnv exec . scripts/build-windows-bindings.sh [--debug] [--target <triple>]`.
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root"

profile=release
cargo_profile=(--release)
target=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --debug)
      profile=debug
      cargo_profile=()
      shift
      ;;
    --target)
      if [[ $# -lt 2 ]]; then
        echo "--target requires a Rust target triple" >&2
        exit 1
      fi
      target="$2"
      shift 2
      ;;
    *)
      echo "unknown argument: $1" >&2
      echo "usage: $0 [--debug] [--target <triple>]" >&2
      exit 1
      ;;
  esac
done

bindgen_repo="https://github.com/NordSecurity/uniffi-bindgen-cs"
# Shared with build-windows-bindings.ps1 so both pin the same generator.
bindgen_tag="$(tr -d '[:space:]' < "$root/scripts/uniffi-bindgen-cs-version.txt")"
tools_dir="$root/target/tools"
bindgen="$tools_dir/bin/uniffi-bindgen-cs"
stamp="$tools_dir/.uniffi-bindgen-cs-tag"

# Pin uniffi-bindgen-cs locally under target/tools so developers do not need a
# global install and every build uses the UniFFI 0.32-compatible generator.
if [[ ! -x "$bindgen" || "$(cat "$stamp" 2>/dev/null || true)" != "$bindgen_tag" ]]; then
  mkdir -p "$tools_dir"
  # Pass the workspace cargo config so macOS inside the Nix devShell links with
  # Xcode's /usr/bin/clang instead of a Nix cc wrapper.
  cargo install \
    --config "$root/.cargo/config.toml" \
    --git "$bindgen_repo" \
    --tag "$bindgen_tag" \
    --locked \
    --force \
    --root "$tools_dir" \
    uniffi-bindgen-cs
  printf '%s\n' "$bindgen_tag" > "$stamp"
fi

# macOS /bin/bash 3.2 treats an empty array as unset under `set -u`, so expand it only when set.
build_args=(-p scrova-ffi --lib ${cargo_profile[@]+"${cargo_profile[@]}"})
if [[ -n "$target" ]]; then
  build_args+=(--target "$target")
fi
cargo build "${build_args[@]}"

if [[ -n "$target" ]]; then
  lib_dir="$root/target/$target/$profile"
else
  lib_dir="$root/target/$profile"
fi

case "${target:-$(uname -s)}" in
  *windows*|MINGW*|MSYS*|CYGWIN*) lib_name="scrova_ffi.dll" ;;
  *darwin*|Darwin) lib_name="libscrova_ffi.dylib" ;;
  *) lib_name="libscrova_ffi.so" ;;
esac

lib_path="$lib_dir/$lib_name"
if [[ ! -f "$lib_path" ]]; then
  echo "missing $lib_path" >&2
  exit 1
fi

out="$root/apps/windows/Scrova.Core/Generated"
# The script owns this directory; clearing it prevents stale C# files from
# surviving a rename or partial previous build.
rm -rf "$out"
mkdir -p "$out"

# Library mode reads the UniFFI metadata embedded in the cdylib.
# --no-format avoids invoking `dotnet format` outside a project context.
"$bindgen" --library --no-format --out-dir "$out" "$lib_path"

for expected in scrova_core.cs scrova_ffi.cs; do
  if [[ ! -f "$out/$expected" ]]; then
    echo "expected C# binding was not generated: $out/$expected" >&2
    exit 1
  fi
done
