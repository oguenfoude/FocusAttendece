#!/bin/sh
# FocusPlus portable tarball installer — no sudo, installs under ~/.local.
#
#   tar -xzf FocusPlus-linux-x64.tar.gz
#   ./install.sh
#
# Removes nothing outside ~/.local/opt/focusplus and the launcher files it owns.
set -eu

SELF_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
PREFIX="$HOME/.local"
DEST="$PREFIX/opt/focusplus"
BIN_DIR="$PREFIX/bin"
APP_DIR="$PREFIX/share/applications"
ICON_DIR="$PREFIX/share/icons/hicolor/256x256/apps"

if [ ! -f "$SELF_DIR/FocusPlus" ]; then
  echo "error: FocusPlus binary not found next to install.sh ($SELF_DIR)" >&2
  exit 1
fi

mkdir -p "$DEST" "$BIN_DIR" "$APP_DIR" "$ICON_DIR"

# Copy the application payload, excluding the installer helpers.
find "$SELF_DIR" -mindepth 1 -maxdepth 1 \
  ! -name install.sh ! -name focusplus.desktop ! -name focusplus.png \
  -exec cp -R {} "$DEST/" \;
chmod +x "$DEST/FocusPlus"

cp "$SELF_DIR/focusplus.png" "$ICON_DIR/focusplus.png"

cat > "$BIN_DIR/focusplus" <<EOF
#!/bin/sh
exec "$DEST/FocusPlus" "\$@"
EOF
chmod +x "$BIN_DIR/focusplus"

cat > "$APP_DIR/focusplus.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=FocusPlus
GenericName=Attendance System
Comment=Biometric attendance for OPGI M'Sila
Exec=$DEST/FocusPlus
TryExec=$DEST/FocusPlus
Icon=focusplus
Terminal=false
Categories=Office;Utility;
StartupNotify=true
StartupWMClass=FocusPlus
EOF
chmod 644 "$APP_DIR/focusplus.desktop"

if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database "$APP_DIR" >/dev/null 2>&1 || true
fi

echo "FocusPlus installed to $DEST"
echo "Launcher: $BIN_DIR/focusplus"
case ":$PATH:" in
  *":$BIN_DIR:"*) ;;
  *)
    echo
    echo "note: $BIN_DIR is not on your PATH."
    echo "      Add this to your shell profile:"
    echo "        export PATH=\"\$HOME/.local/bin:\$PATH\""
    ;;
esac
