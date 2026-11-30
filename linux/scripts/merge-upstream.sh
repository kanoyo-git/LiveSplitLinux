#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/../.." && pwd)"
UPSTREAM_URL="${UPSTREAM_URL:-https://github.com/LiveSplit/LiveSplit.git}"
UPSTREAM_BRANCH="${UPSTREAM_BRANCH:-master}"

cd "$ROOT_DIR"

if ! git remote get-url upstream >/dev/null 2>&1; then
    echo "==> Adding upstream remote: $UPSTREAM_URL"
    git remote add upstream "$UPSTREAM_URL"
fi

echo "==> Fetching upstream/$UPSTREAM_BRANCH..."
git fetch upstream "$UPSTREAM_BRANCH"

# The root README.md is the Linux port's own: an upstream change to it never replaces it (the "ours" merge driver,
# set up locally so no upstream file changes for it).
git config merge.ours.driver true
mkdir -p "$(git rev-parse --git-dir)/info"
ATTRS="$(git rev-parse --git-dir)/info/attributes"
grep -qx 'README.md merge=ours' "$ATTRS" 2>/dev/null || echo 'README.md merge=ours' >> "$ATTRS"

echo "==> Merging upstream/$UPSTREAM_BRANCH..."
git merge --no-edit "upstream/$UPSTREAM_BRANCH"

echo "==> Updating git submodules..."
git submodule update --init --recursive --jobs 8

echo "==> Done! Upstream files and submodules are as upstream has them (the root README.md stays the Linux one)."
echo "    Next: run ./linux/scripts/build-linux.sh (set REBUILD_NATIVE=1 if livesplit-core or asr-capi updated)."
