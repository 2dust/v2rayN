#!/usr/bin/env bash
# Builds Xray with the Whisper mask: the pinned release of XTLS/Xray-core, the
# files of this folder, and a small patch that makes room for them.
#
#   build.sh test                 run the tests; with sudo where there is one: a server of
#                                 Echo needs root
#   build.sh test-windows OUT     build the test of Echo on Windows into OUT
#   build.sh linux/amd64 OUT      build the program for a platform into OUT
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
ref=v26.12.22
commit=cb0b20ee851d
src=${XRAY_SRC:-$here/.build/Xray-core}
platform=${1:?test, or a platform such as linux/amd64}
if [[ $platform != test ]]; then
  # Before any cd: the folder is relative to the caller's.
  out=$(mkdir -p "${2:?output folder}" && cd "$2" && pwd)
fi

if [[ ! -d $src ]]; then
  git clone -q --depth 1 --branch "$ref" https://github.com/XTLS/Xray-core "$src"
fi
head=$(git -C "$src" rev-parse HEAD)
[[ $head == "$commit"* ]] || { echo "$src is at $head, not at $commit ($ref)" >&2; exit 1; }
git -C "$src" checkout -q -- .
rm -rf "$src/common/whisper" "$src/transport/internet/finalmask/whisper"
cp -r "$here/whisper" "$src/common/whisper"
cp -r "$here/mask" "$src/transport/internet/finalmask/whisper"
git -C "$src" apply "$here/xray.patch"
cd "$src"

if [[ $platform == test ]]; then
  go vet ./common/whisper ./transport/internet/finalmask/whisper ./infra/conf
  root=()
  if [[ $(id -u) != 0 ]] && sudo -n true 2> /dev/null; then
    root=(-exec "sudo -n -E")
  fi
  go test -race -count=1 "${root[@]}" ./common/whisper
  # Without the race detector: Xray's own Vision code has a race, which it
  # reports for Vision over plain TCP as well.
  go test -count=1 "${root[@]}" ./transport/internet/finalmask/whisper ./transport/internet ./infra/conf
  exit
fi

if [[ $platform == test-windows ]]; then
  GOOS=windows go vet ./common/whisper
  GOOS=windows CGO_ENABLED=0 go test -c -o "$out/whisper-test.exe" ./common/whisper
  exit
fi

export GOOS=${platform%/*} GOARCH=${platform#*/} CGO_ENABLED=0
name=xray
[[ $GOOS == windows ]] && name=xray.exe
# The same flags as the official release; the build name tells the two apart.
go build -o "$out/$name" -trimpath -buildvcs=false -gcflags="all=-l=4" \
  -ldflags="-X github.com/xtls/xray-core/core.build=whisper-${head:0:7} -s -w -buildid=" ./main
cp LICENSE "$out/LICENSE"
echo "$out/$name"
