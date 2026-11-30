#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/../.." && pwd)"
ARCH="$(uname -m)"

case "$ARCH" in
    x86_64)  RID="linux-x64" ;;
    aarch64) RID="linux-arm64" ;;
    *)       echo "Unsupported architecture: $ARCH" >&2; exit 1 ;;
esac

OUT_DIR="$ROOT_DIR/linux/native/$RID"
TARGET_BASE="$ROOT_DIR/linux/artifacts/rust-target"
mkdir -p "$OUT_DIR" "$TARGET_BASE"

echo "==> Building liblivesplit_core.so ($RID)..."
cargo rustc \
    --manifest-path "$ROOT_DIR/lib/livesplit-core/Cargo.toml" \
    --release \
    -p livesplit-core-capi \
    --crate-type cdylib \
    --no-default-features \
    --features "parsing,image-shrinking" \
    --target-dir "$TARGET_BASE/livesplit-core"

cp "$TARGET_BASE/livesplit-core/release/liblivesplit_core.so" "$OUT_DIR/liblivesplit_core.so"
echo "    -> $OUT_DIR/liblivesplit_core.so"

echo "==> Building libasr_capi.so ($RID)..."
cargo build \
    --manifest-path "$ROOT_DIR/components/LiveSplit.AutoSplittingRuntime/src/asr-capi/Cargo.toml" \
    --release \
    --target-dir "$TARGET_BASE/asr-capi"

cp "$TARGET_BASE/asr-capi/release/libasr_capi.so" "$OUT_DIR/libasr_capi.so"
echo "    -> $OUT_DIR/libasr_capi.so"

echo "==> Done building native libraries."
