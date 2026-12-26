#!/usr/bin/env sh
# SPDX-License-Identifier: Apache-2.0
# Copyright 2026 buntatoes
#
# Build and install Osmium Engine (osmium CLI, osmium_player,
# osmium_agent_runner, osmium_editor, libosmium_core, shaders, and samples)
# into PREFIX (default: $HOME/.local), and register the desktop launcher or
# macOS .app bundle when osmium_editor is built.
#
# Remote usage:
#   curl -fsSL https://raw.githubusercontent.com/buntatoes/Osmium-Engine/main/scripts/install.sh | sh
# Local checkout usage:
#   ./scripts/install.sh --local [--prefix DIR] [--offline]

set -eu

REPO_URL="${OSMIUM_REPO:-https://github.com/buntatoes/Osmium-Engine.git}"
TARBALL_URL="${OSMIUM_TARBALL:-https://github.com/buntatoes/Osmium-Engine/archive/refs/heads/main.tar.gz}"
H_INSTALL_URL="https://h-lang.dev/install.sh"
PREFIX="${PREFIX:-$HOME/.local}"
LOCAL_MODE=0
OFFLINE=0
PREFIX_SET=0

while [ $# -gt 0 ]; do
  case "$1" in
    --user)
      if [ "$PREFIX_SET" -eq 0 ]; then
        PREFIX="$HOME/.local"
      fi
      ;;
    --prefix)
      if [ $# -lt 2 ]; then
        echo "osmium install: --prefix requires a directory argument" >&2
        exit 1
      fi
      shift
      PREFIX="$1"
      PREFIX_SET=1
      ;;
    --prefix=*)
      PREFIX="${1#--prefix=}"
      PREFIX_SET=1
      ;;
    --local)
      LOCAL_MODE=1
      ;;
    --offline)
      OFFLINE=1
      ;;
    -h|--help)
      echo "Usage: install.sh [--local] [--user] [--prefix DIR] [--offline]"
      echo "Installs osmium, osmium_player, osmium_agent_runner, osmium_editor, shaders, and samples."
      exit 0
      ;;
    *)
      echo "osmium install: unknown option '$1'" >&2
      exit 1
      ;;
  esac
  shift
done

UNAME_S="$(uname -s | tr '[:upper:]' '[:lower:]')"
case "$UNAME_S" in
  linux) OS="linux" ;;
  freebsd) OS="freebsd" ;;
  darwin) OS="darwin" ;;
  *)
    echo "osmium install: unsupported OS '$UNAME_S'" >&2
    exit 1
    ;;
esac

fetch_url() {
  url="$1"
  if command -v curl >/dev/null 2>&1; then
    curl -fsSL "$url"
  elif command -v fetch >/dev/null 2>&1; then
    fetch -qo - "$url"
  elif command -v wget >/dev/null 2>&1; then
    wget -qO- "$url"
  else
    echo "osmium install: curl, fetch, or wget is required." >&2
    return 1
  fi
}

export PATH="$PREFIX/bin:$HOME/.local/bin:$PATH"

if ! command -v hlc >/dev/null 2>&1; then
  if [ "$OFFLINE" -eq 1 ]; then
    echo "osmium install: 'hlc' not found in PATH (and --offline was set)." >&2
    exit 1
  fi
  echo "Installing H compiler (hlc)..."
  fetch_url "$H_INSTALL_URL" | sh
  export PATH="$HOME/.local/bin:$PATH"
  if ! command -v hlc >/dev/null 2>&1; then
    echo "osmium install: 'hlc' still not found after installing H." >&2
    exit 1
  fi
fi

if ! command -v cc >/dev/null 2>&1 && ! command -v clang >/dev/null 2>&1 && ! command -v gcc >/dev/null 2>&1; then
  echo "osmium install: a C linker (cc, clang, or gcc) is required." >&2
  exit 1
fi

TMP_DIR=""
cleanup() {
  if [ -n "$TMP_DIR" ] && [ -d "$TMP_DIR" ]; then
    rm -rf "$TMP_DIR"
  fi
}
trap cleanup EXIT INT TERM

SCRIPT_ROOT=""
if [ -f "$0" ]; then
  SCRIPT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
  CAND="$(CDPATH= cd -- "$SCRIPT_DIR/.." && pwd)"
  if [ -f "$CAND/native/h_engine/engine.hln" ] && [ -f "$CAND/tools/osmium_cli/main.hln" ]; then
    SCRIPT_ROOT="$CAND"
  fi
fi

if [ "$LOCAL_MODE" -eq 1 ]; then
  if [ -n "$SCRIPT_ROOT" ]; then
    SRC_DIR="$SCRIPT_ROOT"
  elif [ -f "$PWD/native/h_engine/engine.hln" ] && [ -f "$PWD/tools/osmium_cli/main.hln" ]; then
    SRC_DIR="$PWD"
  else
    echo "osmium install: --local specified, but Osmium Engine source tree was not found." >&2
    exit 1
  fi
elif [ -n "$SCRIPT_ROOT" ]; then
  SRC_DIR="$SCRIPT_ROOT"
else
  if [ "$OFFLINE" -eq 1 ]; then
    echo "osmium install: cannot download source when --offline is set (use --local inside a checkout)." >&2
    exit 1
  fi
  TMP_DIR="$(mktemp -d)"
  if command -v git >/dev/null 2>&1; then
    echo "Cloning Osmium Engine from $REPO_URL..."
    git clone --depth 1 "$REPO_URL" "$TMP_DIR/Osmium-Engine"
    SRC_DIR="$TMP_DIR/Osmium-Engine"
  else
    echo "Downloading Osmium Engine source archive..."
    fetch_url "$TARBALL_URL" | tar -xz -C "$TMP_DIR"
    SRC_DIR="$TMP_DIR/Osmium-Engine-main"
  fi
fi

if [ "$OFFLINE" -eq 0 ] && command -v hlpkg >/dev/null 2>&1 && [ -f "$SRC_DIR/tools/osmium_editor/h.lock" ]; then
  (cd "$SRC_DIR/tools/osmium_editor" && hlpkg sync --locked >/dev/null 2>&1 || hlpkg sync >/dev/null 2>&1 || true)
fi

HLLIBS_DIR="${HLLIBS_DIR:-}"
if [ -z "$HLLIBS_DIR" ] || [ ! -d "$HLLIBS_DIR/hlgui/src" ]; then
  if [ -d "$(dirname -- "$SRC_DIR")/hllibs/hlgui/src" ]; then
    HLLIBS_DIR="$(CDPATH= cd -- "$(dirname -- "$SRC_DIR")/hllibs" && pwd)"
  else
    CACHE_ROOT="${XDG_CACHE_HOME:-$HOME/.cache}/h/pkg"
    if [ -d "$CACHE_ROOT" ]; then
      for cand in "$CACHE_ROOT"/hllibs-*; do
        if [ -d "$cand/hlgui/src" ] && [ -d "$cand/hlgraphics/src" ] && [ -d "$cand/hlwin/src" ]; then
          HLLIBS_DIR="$cand"
          break
        fi
      done
    fi
  fi
fi

echo "Building Osmium CLI..."
mkdir -p "$SRC_DIR/build/bin"
hlc build -O2 -I "$SRC_DIR/tools/osmium_cli" "$SRC_DIR/tools/osmium_cli/main.hln" -o "$SRC_DIR/build/bin/osmium"

BUILD_FLAGS=""
if [ "$OFFLINE" -eq 1 ] && [ -z "$HLLIBS_DIR" ]; then
  echo "note: hllibs cache not found in --offline mode — skipping osmium_editor build"
  BUILD_FLAGS="--skip-editor"
fi

echo "Building Osmium Engine runtime and tools..."
(
  cd "$SRC_DIR"
  OSMIUM_OFFLINE="$OFFLINE" HLLIBS_DIR="$HLLIBS_DIR" "$SRC_DIR/build/bin/osmium" build $BUILD_FLAGS
)

SHARE_DIR="$PREFIX/share/osmium-engine"
INST_BIN_DIR="$SHARE_DIR/bin"
mkdir -p "$PREFIX/bin" "$INST_BIN_DIR"

cp "$SRC_DIR/build/bin/osmium" "$INST_BIN_DIR/osmium"
cp "$SRC_DIR/build/bin/osmium_player" "$INST_BIN_DIR/osmium_player"
cp "$SRC_DIR/build/bin/osmium_agent_runner" "$INST_BIN_DIR/osmium_agent_runner"
chmod 755 "$INST_BIN_DIR/osmium" "$INST_BIN_DIR/osmium_player" "$INST_BIN_DIR/osmium_agent_runner"

if [ -f "$SRC_DIR/build/bin/libosmium_core.so" ]; then
  cp "$SRC_DIR/build/bin/libosmium_core.so" "$INST_BIN_DIR/libosmium_core.so"
  chmod 755 "$INST_BIN_DIR/libosmium_core.so"
elif [ -f "$SRC_DIR/build/bin/libosmium_core.dylib" ]; then
  cp "$SRC_DIR/build/bin/libosmium_core.dylib" "$INST_BIN_DIR/libosmium_core.dylib"
  chmod 755 "$INST_BIN_DIR/libosmium_core.dylib"
fi

if [ -f "$SRC_DIR/build/bin/libosmium_jolt.so" ]; then
  cp "$SRC_DIR/build/bin/libosmium_jolt.so" "$INST_BIN_DIR/libosmium_jolt.so"
  chmod 755 "$INST_BIN_DIR/libosmium_jolt.so"
elif [ -f "$SRC_DIR/build/bin/libosmium_jolt.dylib" ]; then
  cp "$SRC_DIR/build/bin/libosmium_jolt.dylib" "$INST_BIN_DIR/libosmium_jolt.dylib"
  chmod 755 "$INST_BIN_DIR/libosmium_jolt.dylib"
fi

HAS_EDITOR=0
if [ -f "$SRC_DIR/build/bin/osmium_editor" ]; then
  cp "$SRC_DIR/build/bin/osmium_editor" "$INST_BIN_DIR/osmium_editor"
  chmod 755 "$INST_BIN_DIR/osmium_editor"
  HAS_EDITOR=1
fi

ln -sfn "../share/osmium-engine/bin/osmium" "$PREFIX/bin/osmium"
ln -sfn "../share/osmium-engine/bin/osmium_player" "$PREFIX/bin/osmium_player"
ln -sfn "../share/osmium-engine/bin/osmium_agent_runner" "$PREFIX/bin/osmium_agent_runner"
if [ "$HAS_EDITOR" -eq 1 ]; then
  ln -sfn "../share/osmium-engine/bin/osmium_editor" "$PREFIX/bin/osmium_editor"
fi

if [ -d "$SRC_DIR/build/bin/shaders" ]; then
  rm -rf "$INST_BIN_DIR/shaders"
  cp -R "$SRC_DIR/build/bin/shaders" "$INST_BIN_DIR/shaders"
elif [ -d "$SRC_DIR/build/shaders" ]; then
  rm -rf "$INST_BIN_DIR/shaders"
  cp -R "$SRC_DIR/build/shaders" "$INST_BIN_DIR/shaders"
fi

if [ -d "$SRC_DIR/samples" ]; then
  rm -rf "$SHARE_DIR/samples"
  cp -R "$SRC_DIR/samples" "$SHARE_DIR/samples"
  rm -rf "$SHARE_DIR/samples/sandbox_2d/scripts/bin" "$SHARE_DIR/samples/sandbox_2d/scripts/obj" \
         "$SHARE_DIR/samples/open_world_sandbox/scripts/bin" "$SHARE_DIR/samples/open_world_sandbox/scripts/obj"
fi

if [ -f "$SRC_DIR/assets/osmium-logo.png" ]; then
  mkdir -p "$SHARE_DIR/assets"
  cp "$SRC_DIR/assets/osmium-logo.png" "$SHARE_DIR/assets/osmium-logo.png"
fi

if [ -f "$SRC_DIR/LICENSE" ]; then
  cp "$SRC_DIR/LICENSE" "$SHARE_DIR/LICENSE"
fi
if [ -f "$SRC_DIR/THIRD_PARTY_LICENSES.md" ]; then
  cp "$SRC_DIR/THIRD_PARTY_LICENSES.md" "$SHARE_DIR/THIRD_PARTY_LICENSES.md"
fi

LAUNCHER_MSG=""
if [ "$HAS_EDITOR" -eq 1 ]; then
  if [ "$OS" = "darwin" ]; then
    case "$PREFIX" in
      /opt/*|/usr/local*|/Applications/*)
        if [ -d /Applications ] && [ -w /Applications ]; then
          APP_BUNDLE="/Applications/Osmium Editor.app"
        else
          APP_BUNDLE="$HOME/Applications/Osmium Editor.app"
        fi
        ;;
      *)
        APP_BUNDLE="$HOME/Applications/Osmium Editor.app"
        ;;
    esac

    mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"
    cat > "$APP_BUNDLE/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>Osmium Editor</string>
  <key>CFBundleDisplayName</key>
  <string>Osmium Editor</string>
  <key>CFBundleIdentifier</key>
  <string>io.github.buntatoes.osmium-editor</string>
  <key>CFBundleVersion</key>
  <string>0.2.0</string>
  <key>CFBundleShortVersionString</key>
  <string>0.2.0</string>
  <key>CFBundleExecutable</key>
  <string>osmium_editor</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.developer-tools</string>
  <key>NSHighResolutionCapable</key>
  <true/>
</dict>
</plist>
EOF
    cat > "$APP_BUNDLE/Contents/MacOS/osmium_editor" <<EOF
#!/bin/sh
exec "${PREFIX}/bin/osmium_editor" "\$@"
EOF
    chmod 755 "$APP_BUNDLE/Contents/MacOS/osmium_editor"
    if [ -f "$SRC_DIR/assets/osmium-logo.png" ]; then
      cp "$SRC_DIR/assets/osmium-logo.png" "$APP_BUNDLE/Contents/Resources/osmium-logo.png"
    fi
    LAUNCHER_MSG="App bundle installed at $APP_BUNDLE"
  else
    USER_DATA_DIR="${XDG_DATA_HOME:-$HOME/.local/share}"
    USER_APPS_DIR="$USER_DATA_DIR/applications"
    USER_ICON_ROOT="$USER_DATA_DIR/icons/hicolor"
    USER_ICONS_DIR="$USER_ICON_ROOT/512x512/apps"
    mkdir -p "$USER_APPS_DIR" "$USER_ICONS_DIR"

    if [ -f "$SRC_DIR/assets/osmium-logo.png" ]; then
      cp "$SRC_DIR/assets/osmium-logo.png" "$USER_ICONS_DIR/osmium-engine.png"
    fi

    DESKTOP_CONTENT="[Desktop Entry]
Version=1.0
Type=Application
Name=Osmium Editor
GenericName=2D and 3D Game Scene Editor
Comment=2D and 3D scene editor for Osmium Engine
TryExec=${PREFIX}/bin/osmium_editor
Exec=${PREFIX}/bin/osmium_editor
Icon=osmium-engine
Terminal=false
Categories=Development;IDE;Graphics;
Keywords=osmium;game;engine;editor;3d;2d;vulkan;
StartupWMClass=osmium_editor
StartupNotify=true
"
    printf '%s' "$DESKTOP_CONTENT" > "$USER_APPS_DIR/osmium-editor.desktop"

    if command -v update-desktop-database >/dev/null 2>&1; then
      update-desktop-database "$USER_APPS_DIR" >/dev/null 2>&1 || true
    fi
    if command -v gtk-update-icon-cache >/dev/null 2>&1; then
      gtk-update-icon-cache -f -t "$USER_ICON_ROOT" >/dev/null 2>&1 || true
    fi
    LAUNCHER_MSG="Desktop launcher registered at $USER_APPS_DIR/osmium-editor.desktop"
  fi
fi

echo "Installed Osmium Engine binaries to $PREFIX/bin"
echo "Installed runtime data and samples to $SHARE_DIR"
if [ -n "$LAUNCHER_MSG" ]; then
  echo "$LAUNCHER_MSG"
fi
