#!/usr/bin/env bash
# Builds the e_sqlite3 native library for linux-loongarch64.
#
# The official "SQLite" NuGet package ships prebuilt natives for every runtime identifier
# v2rayN publishes except linux-loongarch64, so that one target is built here from the
# upstream amalgamation with the same feature set as the shipped binaries.
#
# Usage:
#   ./scripts/package-sqlite-loongarch64.sh <destination-directory>
#
# The library is written to <destination-directory>/libe_sqlite3.so, which is where the app
# (and a self-contained publish) looks for it.
#
# Environment:
#   SQLITE_LOONGARCH64_SO          use this prebuilt library instead of compiling
#   SQLITE_VERSION                 SQLite version to build (default 3.54.1)
#   SQLITE_YEAR                    release year of that version (default 2026)
#   SQLITE_AMALGAMATION_URL        override the download URL
#   SQLITE_LOONGARCH64_MAX_GLIBC   highest glibc symbol version the result may reference
#                                  (default 2.39, matching the package dependency)
#   SQLITE_BUILD_DIR               working/cache directory (default: temporary)
set -euo pipefail

SQLITE_VERSION="${SQLITE_VERSION:-3.54.1}"
SQLITE_YEAR="${SQLITE_YEAR:-2026}"
SQLITE_LOONGARCH64_MAX_GLIBC="${SQLITE_LOONGARCH64_MAX_GLIBC:-2.39}"

DEST_DIR="${1:-}"
[[ -n "$DEST_DIR" ]] || { echo "usage: $0 <destination-directory>" >&2; exit 2; }

die() { echo "[x] $*" >&2; exit 1; }

# 3.54.1 -> 3540100, 3.46.1 -> 3460100 (the SQLite source id scheme).
amalgamation_id() {
  local major minor patch
  IFS=. read -r major minor patch <<<"$1"
  printf '%d%02d%02d00' "$major" "$minor" "${patch:-0}"
}

pick_cc() {
  if [[ "$(uname -m)" == "loongarch64" ]]; then
    command -v gcc >/dev/null 2>&1 || return 1
    echo gcc
    return 0
  fi
  local candidate
  for candidate in loongarch64-linux-gnu-gcc loongarch64-linux-gnu-gcc-14 loongarch64-linux-gnu-gcc-13; do
    if command -v "$candidate" >/dev/null 2>&1; then
      echo "$candidate"
      return 0
    fi
  done
  return 1
}

max_glibc_version() {
  grep -aoE 'GLIBC_[0-9]+(\.[0-9]+)+' "$1" 2>/dev/null \
    | sed 's/^GLIBC_//' | sort -Vu | tail -n1 || true
}

# e_machine lives at offset 0x12 and is little-endian; 258 (0x0102) is EM_LOONGARCH.
elf_machine_ok() {
  local machine
  machine="$(od -An -tx1 -j18 -N2 "$1" | tr -d ' \n')"
  [[ "$machine" == "0201" ]]
}

build_sqlite() {
  local cc id build_dir url archive src so

  cc="$(pick_cc)" || die "no loongarch64 C compiler found (install gcc-14-loongarch64-linux-gnu + libc6-dev-loong64-cross, or run on a loongarch64 host)"

  id="$(amalgamation_id "$SQLITE_VERSION")"
  build_dir="${SQLITE_BUILD_DIR:-$(mktemp -d)}"
  mkdir -p "$build_dir"

  archive="$build_dir/sqlite-amalgamation-$id.zip"
  src="$build_dir/sqlite3.c"
  so="$build_dir/libe_sqlite3.so"

  if [[ ! -f "$src" ]]; then
    url="${SQLITE_AMALGAMATION_URL:-https://sqlite.org/${SQLITE_YEAR}/sqlite-amalgamation-${id}.zip}"
    echo "[+] Downloading $url" >&2
    curl -fL --retry 3 -o "$archive" "$url" || die "download failed: $url"
    unzip -o -q "$archive" "sqlite-amalgamation-$id/sqlite3.c" -d "$build_dir" \
      || die "unexpected archive layout in $archive"
    mv "$build_dir/sqlite-amalgamation-$id/sqlite3.c" "$src"
  fi

  # Only the resulting path may go to stdout; everything else is progress output.
  echo "[+] Compiling libe_sqlite3.so with $cc (SQLite $SQLITE_VERSION)" >&2
  # Feature set mirrors the prebuilt binaries in the "SQLite" package so that behaviour
  # does not change between architectures.
  "$cc" -O2 -fPIC -shared -Wl,--as-needed -Wl,-soname,libe_sqlite3.so \
    -DSQLITE_ENABLE_FTS5 \
    -DSQLITE_ENABLE_RTREE \
    -DSQLITE_ENABLE_COLUMN_METADATA \
    -DSQLITE_ENABLE_MATH_FUNCTIONS \
    -DSQLITE_THREADSAFE=1 \
    -DSQLITE_DEFAULT_FOREIGN_KEYS=1 \
    -DSQLITE_DEFAULT_WAL_SYNCHRONOUS=1 \
    -DSQLITE_DQS=0 \
    -o "$so" "$src" -pthread -lm

  printf '%s\n' "$so"
}

mkdir -p "$DEST_DIR"
dest="$DEST_DIR/libe_sqlite3.so"

if [[ -n "${SQLITE_LOONGARCH64_SO:-}" ]]; then
  [[ -f "$SQLITE_LOONGARCH64_SO" ]] || die "SQLITE_LOONGARCH64_SO does not exist: $SQLITE_LOONGARCH64_SO"
  echo "[+] Using prebuilt library: $SQLITE_LOONGARCH64_SO"
  cp -f "$SQLITE_LOONGARCH64_SO" "$dest"
else
  so="$(build_sqlite)"
  cp -f "$so" "$dest"
fi

chmod 0644 "$dest"

elf_machine_ok "$dest" || die "not a loongarch64 ELF: $dest"

max_glibc="$(max_glibc_version "$dest")"
if [[ -n "$max_glibc" ]]; then
  highest="$(printf '%s\n%s\n' "$max_glibc" "$SQLITE_LOONGARCH64_MAX_GLIBC" | sort -V | tail -n1)"
  echo "[i] $dest requires at most glibc $max_glibc (declared limit $SQLITE_LOONGARCH64_MAX_GLIBC)"
  [[ "$highest" == "$SQLITE_LOONGARCH64_MAX_GLIBC" ]] \
    || die "libe_sqlite3.so requires glibc $max_glibc but the package declares $SQLITE_LOONGARCH64_MAX_GLIBC; raise the limit or build against an older glibc"
else
  echo "[i] $dest has no glibc symbol requirements"
fi

echo "[OK] Staged $(du -h "$dest" | cut -f1) -> $dest"
