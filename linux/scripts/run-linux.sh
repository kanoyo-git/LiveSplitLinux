#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/../.." && pwd)"

if [ -z "${DOTNET_ROOT:-}" ] && [ -d "$HOME/.dotnet" ]; then
    export DOTNET_ROOT="$HOME/.dotnet"
fi

BIN_REL="$ROOT_DIR/linux/artifacts/build/release/LiveSplit"
BIN_DBG="$ROOT_DIR/linux/artifacts/build/debug/LiveSplit"

if [ -x "$BIN_REL" ]; then
    exec "$BIN_REL" "$@"
elif [ -x "$BIN_DBG" ]; then
    exec "$BIN_DBG" "$@"
else
    echo "LiveSplit Linux binary not found. Building first..."
    "$SCRIPT_DIR/build-linux.sh" Release
    exec "$BIN_REL" "$@"
fi
