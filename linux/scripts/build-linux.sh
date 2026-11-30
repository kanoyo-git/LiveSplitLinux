#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/../.." && pwd)"
CONFIG="${1:-Release}"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"

if [ ! -x "$DOTNET" ]; then
    echo "Error: .NET 10 SDK not found. Install dotnet-sdk or run dotnet-install.sh --channel 10.0" >&2
    exit 1
fi

ARCH="$(uname -m)"
case "$ARCH" in
    x86_64)  RID="linux-x64" ;;
    aarch64) RID="linux-arm64" ;;
    *)       echo "Unsupported architecture: $ARCH" >&2; exit 1 ;;
esac

if [ ! -f "$ROOT_DIR/linux/native/$RID/liblivesplit_core.so" ] || [ ! -f "$ROOT_DIR/linux/native/$RID/libasr_capi.so" ] || [ "${REBUILD_NATIVE:-0}" = "1" ]; then
    "$SCRIPT_DIR/build-native-libs.sh"
fi

echo "==> Building LiveSplit.Linux.slnx ($CONFIG)..."
"$DOTNET" build "$ROOT_DIR/LiveSplit.Linux.slnx" -c "$CONFIG" -v minimal

OUT_DIR="$ROOT_DIR/linux/artifacts/build/${CONFIG,,}"
echo ""
echo "==> Build succeeded!"
echo "    Binary:     $OUT_DIR/LiveSplit"
echo "    Components: $OUT_DIR/Components/"
echo ""
echo "Run with:"
echo "    $OUT_DIR/LiveSplit"
