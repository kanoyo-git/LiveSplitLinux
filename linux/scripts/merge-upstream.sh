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

echo "==> Merging upstream/$UPSTREAM_BRANCH..."
git merge --no-edit "upstream/$UPSTREAM_BRANCH"

echo "==> Updating git submodules..."
git submodule update --init --recursive --jobs 8

echo "==> Done! All upstream files & submodules stay untouched by the linux/ port layer."
echo "    Next: run ./linux/scripts/build-linux.sh (set REBUILD_NATIVE=1 if livesplit-core or asr-capi updated)."
