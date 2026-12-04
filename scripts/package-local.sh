#!/usr/bin/env bash
# Build reproducible FocusPlus release artifacts into ./dist.
#
#   bash scripts/package-local.sh
#
# Produces:
#   FocusPlus-windows-x64-setup.exe
#   FocusPlus-windows-x64.zip
#   FocusPlus-linux-x64.deb
#   FocusPlus-linux-x64.tar.gz
#   SHA256SUMS.txt
#
# Requires: dotnet 10 SDK, dpkg-deb, zip, tar, makensis, python3 + Pillow.
set -euo pipefail

ROOT=$(CDPATH= cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
DIST="$ROOT/dist"
VERSION="${VERSION:-1.1.1}"

DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
if [ ! -x "$DOTNET" ]; then
  DOTNET=$(command -v dotnet || true)
fi
if [ -z "$DOTNET" ] || [ ! -x "$DOTNET" ]; then
  echo "error: .NET SDK not found (set DOTNET=/path/to/dotnet)" >&2
  exit 1
fi

for tool in dpkg-deb zip makensis python3 sha256sum; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "error: required tool '$tool' is not installed" >&2
    exit 1
  fi
done

PUBLISH_FLAGS=(
  -c Release
  --self-contained true
  -p:DebugType=None
  -p:DebugSymbols=false
  -p:SatelliteResourceLanguages=en
)

case "$DIST" in
  "$ROOT"/dist) ;;
  *)
    echo "error: refusing to clean unexpected dist path: $DIST" >&2
    exit 1
    ;;
esac

WORK=$(mktemp -d "${TMPDIR:-/tmp}/focusplus-pkg.XXXXXX")
cleanup() { rm -rf "$WORK"; }
trap cleanup EXIT

echo "==> FocusPlus $VERSION — clean dist"
rm -rf "$DIST"
mkdir -p "$DIST"

echo "==> Generating icon assets"
python3 "$ROOT/packaging/icon/generate-icon.py"

echo "==> Verifying solution build (0 warnings expected)"
"$DOTNET" build "$ROOT/FocusPlus.slnx" -c Release --nologo

# ---------------------------------------------------------------------------
# Windows x64
# ---------------------------------------------------------------------------
WIN_PUB="$WORK/win-x64"
echo "==> Publishing win-x64 (self-contained)"
"$DOTNET" publish "$ROOT/src/FocusPlus.Desktop/FocusPlus.Desktop.csproj" \
  "${PUBLISH_FLAGS[@]}" -r win-x64 -o "$WIN_PUB" --nologo

if [ ! -f "$WIN_PUB/FocusPlus.exe" ]; then
  echo "error: win-x64 publish did not produce FocusPlus.exe" >&2
  exit 1
fi

VC_BUNDLED=1
echo "==> Bundling VC++ x64 runtime (best effort)"
if ! curl -fL --retry 3 --connect-timeout 20 --max-time 300 \
      -o "$WIN_PUB/VC_redist.x64.exe" \
      "https://aka.ms/vs/17/release/vc_redist.x64.exe"; then
  VC_BUNDLED=0
  rm -f "$WIN_PUB/VC_redist.x64.exe"
  echo "warning: could not download vc_redist.x64.exe; the installer will warn users who lack the runtime." >&2
fi

echo "==> Building Windows zip"
ZIP_STAGE="$WORK/zip"
mkdir -p "$ZIP_STAGE/FocusPlus"
cp -a "$WIN_PUB/." "$ZIP_STAGE/FocusPlus/"
( cd "$ZIP_STAGE" && zip -q -r -9 "$DIST/FocusPlus-windows-x64.zip" FocusPlus )

echo "==> Building NSIS installer"
makensis -V2 \
  -DVERSION="$VERSION" \
  -DSRCDIR="$WIN_PUB" \
  -DOUTFILE="$DIST/FocusPlus-windows-x64-setup.exe" \
  -DICONFILE="$ROOT/src/FocusPlus.Desktop/Assets/focusplus.ico" \
  "$ROOT/packaging/windows/FocusPlus.nsi"

# ---------------------------------------------------------------------------
# Linux x64
# ---------------------------------------------------------------------------
LINUX_PUB="$WORK/linux-x64"
echo "==> Publishing linux-x64 (self-contained)"
"$DOTNET" publish "$ROOT/src/FocusPlus.Desktop/FocusPlus.Desktop.csproj" \
  "${PUBLISH_FLAGS[@]}" -r linux-x64 -o "$LINUX_PUB" --nologo

if [ ! -f "$LINUX_PUB/FocusPlus" ]; then
  echo "error: linux-x64 publish did not produce FocusPlus" >&2
  exit 1
fi
find "$LINUX_PUB" -name '*.pdb' -delete

echo "==> Building .deb"
DEB="$WORK/deb"
mkdir -p "$DEB/DEBIAN" \
         "$DEB/opt/focusplus" \
         "$DEB/usr/bin" \
         "$DEB/usr/share/applications" \
         "$DEB/usr/share/icons/hicolor/256x256/apps"
cp -a "$LINUX_PUB/." "$DEB/opt/focusplus/"

cat > "$DEB/usr/bin/focusplus" <<'WRAPPER'
#!/bin/sh
exec /opt/focusplus/FocusPlus "$@"
WRAPPER
chmod 0755 "$DEB/usr/bin/focusplus"

install -m 0644 "$ROOT/packaging/linux/focusplus.desktop" \
  "$DEB/usr/share/applications/focusplus.desktop"
install -m 0644 "$ROOT/packaging/icon/focusplus-256.png" \
  "$DEB/usr/share/icons/hicolor/256x256/apps/focusplus.png"

INSTALLED_SIZE=$(du -sk "$DEB" | cut -f1)
sed "s/@INSTALLED_SIZE@/$INSTALLED_SIZE/" \
  "$ROOT/packaging/linux/control.in" > "$DEB/DEBIAN/control"
chmod 0644 "$DEB/DEBIAN/control"

dpkg-deb --build --root-owner-group "$DEB" "$DIST/FocusPlus-linux-x64.deb" >/dev/null

echo "==> Building Linux tarball"
TAR="$WORK/tar"
mkdir -p "$TAR/FocusPlus"
cp -a "$LINUX_PUB/." "$TAR/FocusPlus/"
install -m 0755 "$ROOT/packaging/linux/install.sh" "$TAR/FocusPlus/install.sh"
install -m 0644 "$ROOT/packaging/icon/focusplus-256.png" "$TAR/FocusPlus/focusplus.png"
tar -czf "$DIST/FocusPlus-linux-x64.tar.gz" -C "$TAR" FocusPlus

# ---------------------------------------------------------------------------
# Layout assertion — both archives must expose a single FocusPlus/ root
# ---------------------------------------------------------------------------
echo "==> Verifying archive layout"
ZIP_ROOT=$(unzip -Z1 "$DIST/FocusPlus-windows-x64.zip" | head -1 || true)
case "$ZIP_ROOT" in
  FocusPlus|FocusPlus/*) ;;
  *)
    echo "error: Windows zip root is not FocusPlus/: '$ZIP_ROOT'" >&2
    exit 1
    ;;
esac
TAR_ROOT=$(tar tzf "$DIST/FocusPlus-linux-x64.tar.gz" | head -1 || true)
case "$TAR_ROOT" in
  FocusPlus/) ;;
  *)
    echo "error: Linux tarball does not start with FocusPlus/: '$TAR_ROOT'" >&2
    exit 1
    ;;
esac
echo "    zip root: $ZIP_ROOT"
echo "    tar root: $TAR_ROOT"

# ---------------------------------------------------------------------------
# Checksums
# ---------------------------------------------------------------------------
echo "==> Writing checksums"
(
  cd "$DIST"
  sha256sum \
    FocusPlus-windows-x64-setup.exe \
    FocusPlus-windows-x64.zip \
    FocusPlus-linux-x64.deb \
    FocusPlus-linux-x64.tar.gz > SHA256SUMS.txt
)

echo
echo "==> Artifacts in $DIST"
ls -lh "$DIST"
echo
cat "$DIST/SHA256SUMS.txt"
echo
if [ "$VC_BUNDLED" -eq 0 ]; then
  echo "NOTE: VC_redist.x64.exe was NOT bundled. Windows users without the"
  echo "      Microsoft Visual C++ 2015-2022 x64 runtime must install:"
  echo "      https://aka.ms/vs/17/release/vc_redist.x64.exe"
fi
