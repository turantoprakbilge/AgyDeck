#!/usr/bin/env bash
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
BIN_DIR="$HOME/.local/bin"
APP_DIR="$HOME/.local/share/applications"
ICON_DIR="$HOME/.local/share/icons/hicolor/512x512/apps"

mkdir -p "$BIN_DIR" "$APP_DIR" "$ICON_DIR"
chmod +x "$SCRIPT_DIR/agydeck.py"
cp -f "$REPO_DIR/agydeck-512.png" "$ICON_DIR/agydeck.png"

cat > "$BIN_DIR/agydeck" <<EOF
#!/usr/bin/env bash
export PATH="\$HOME/.local/bin:\$PATH"
if [ -n "\${DISPLAY:-}" ]; then
  export GDK_BACKEND=x11
fi
exec /usr/bin/python3 "$SCRIPT_DIR/agydeck.py" "\$@"
EOF
chmod +x "$BIN_DIR/agydeck"

cat > "$APP_DIR/agydeck.desktop" <<EOF
[Desktop Entry]
Type=Application
Version=1.0
Name=AgyDeck
Comment=Floating desk companion & quick task deck for Google Antigravity
Exec=$BIN_DIR/agydeck %U
Icon=agydeck
Terminal=false
Categories=Development;
StartupWMClass=agydeck.py
EOF

update-desktop-database "$APP_DIR" 2>/dev/null || true
echo "Installed AgyDeck launcher to $BIN_DIR/agydeck and $APP_DIR/agydeck.desktop"
