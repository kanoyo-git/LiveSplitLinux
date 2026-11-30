#!/usr/bin/env bash
# The release build, laid out like the original LiveSplit's zip: one program to start (LiveSplit, a self-contained
# single-file executable: no .NET install needed) and the Components folder beside it.
#   linux/scripts/publish-linux.sh [version]
#   -> linux/artifacts/release/LiveSplit/ and linux/artifacts/release/LiveSplit_<version>_linux-<arch>.tar.gz
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/../.." && pwd)"
VERSION="${1:-dev}"
DOTNET="${DOTNET:-$(command -v dotnet || echo "$HOME/.dotnet/dotnet")}"

case "$(uname -m)" in
    x86_64)  RID="linux-x64" ;;
    aarch64) RID="linux-arm64" ;;
    *)       echo "Unsupported architecture: $(uname -m)" >&2; exit 1 ;;
esac

OUT="$ROOT_DIR/linux/artifacts/release"
APP="$OUT/LiveSplit"
PUBLISH_BUILD="$ROOT_DIR/linux/artifacts/publish-build/"

# 1. Everything, as for development (native .so files, LiveSplit.Core, the components).
"$SCRIPT_DIR/build-linux.sh" Release

# 2. The program itself: self-contained, single file. Built into a folder of its own, so the development build
#    (framework-dependent) stays as it is. Native libraries stay beside it, not inside: they are then loaded from
#    there as they are, also when LiveSplit has cap_sys_ptrace (no extraction to a temporary folder).
rm -rf "$OUT" "$PUBLISH_BUILD"
mkdir -p "$APP"
echo "==> Publishing LiveSplit ($RID, self-contained single file)..."
"$DOTNET" publish "$ROOT_DIR/linux/src/LiveSplit.Linux.UI/LiveSplit.Linux.UI.csproj" -c Release -r "$RID" \
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false \
    -p:DebugType=none -p:LinuxBuildPath="$PUBLISH_BUILD" -o "$APP" -v minimal

# 3. The components (plugins, loaded from Components/ as in the original), without debug files and without the
#    native libraries of other platforms.
cp -r "$ROOT_DIR/linux/artifacts/build/release/Components" "$APP/Components"
find "$APP/Components" -name '*.pdb' -delete
find "$APP/Components/runtimes" -mindepth 1 -maxdepth 1 ! -name "$RID" -exec rm -rf {} + 2>/dev/null || true
find "$APP" -maxdepth 1 -name '*.pdb' -delete

cp "$ROOT_DIR/LICENSE" "$APP/LICENSE"

# 4. The archives: .tar.gz for people (a LiveSplit folder inside), .7z for HLSR's tool installer (the files at its
#    top level, as HLSR's LiveSplit archive has them; HLSR unpacks with 7za).
TARBALL="$OUT/LiveSplit_${VERSION}_${RID}.tar.gz"
tar -C "$OUT" -czf "$TARBALL" LiveSplit
SEVENZIP="$OUT/LiveSplit_${VERSION}_${RID}.7z"
SEVENZ_BIN="$(command -v 7z || command -v 7za || true)"
if [ -n "$SEVENZ_BIN" ]; then
    (cd "$APP" && "$SEVENZ_BIN" a -t7z -mx=9 -bd -bso0 "$SEVENZIP" .)
fi
echo ""
echo "==> Release ready:"
echo "    Folder:  $APP  (start: $APP/LiveSplit)"
echo "    Archive: $TARBALL ($(du -h "$TARBALL" | cut -f1))"
[ -f "$SEVENZIP" ] && echo "    For HLSR: $SEVENZIP ($(du -h "$SEVENZIP" | cut -f1))" || echo "    (no 7z/7za: the .7z for HLSR was not made)"
