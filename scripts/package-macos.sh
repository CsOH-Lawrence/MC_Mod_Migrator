#!/bin/bash
set -euo pipefail

# Run this script on macOS. It produces a drag-to-install DMG; players do not
# need Node.js. Apple Silicon uses arm64, Intel uses x64.
ARCH="${1:-}"
if [[ -z "$ARCH" ]]; then ARCH="arm64"; fi
case "$ARCH" in arm64|x64) ;; *) echo "Usage: $0 [arm64|x64]"; exit 64;; esac

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="$ROOT/dist"
APP_NAME="MC Mod Migrator"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

download_with_retry() {
  local target="$1"
  local url="$2"
  local attempt
  for attempt in 1 2 3 4 5; do
    if curl --fail --location --silent --show-error -o "$target" "$url"; then
      return 0
    fi
    rm -f "$target"
    echo "Download attempt $attempt failed; retrying..."
    sleep $((attempt * 2))
  done
  return 1
}

release_json="$TMP/electron-release.json"
for attempt in 1 2 3 4 5; do
  if curl --fail --location --silent --show-error -H 'User-Agent: MC-Mod-Migrator-Packager' -o "$release_json" https://api.github.com/repos/electron/electron/releases/latest; then
    break
  fi
  rm -f "$release_json"
  if [[ "$attempt" == 5 ]]; then exit 1; fi
  echo "Release metadata download failed; retrying..."
  sleep $((attempt * 2))
done
archive_url="$(grep -oE 'https://[^" ]+electron-v[^" ]+-darwin-'"$ARCH"'\.zip' "$release_json" | head -n 1)"
if [[ -z "$archive_url" ]]; then
  echo "Could not find Electron runtime for darwin/$ARCH."
  exit 1
fi

archive="$TMP/electron.zip"
download_with_retry "$archive" "$archive_url"
unzip -q "$archive" -d "$TMP/runtime"
SOURCE_APP="$(find "$TMP/runtime" -maxdepth 2 -type d -name Electron.app -print -quit)"
if [[ -z "$SOURCE_APP" ]]; then
  echo "Electron.app was not present in the archive."
  exit 1
fi

APP="$TMP/$APP_NAME.app"
cp -R "$SOURCE_APP" "$APP"
mv "$APP/Contents/MacOS/Electron" "$APP/Contents/MacOS/$APP_NAME"
PLIST="$APP/Contents/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleDisplayName $APP_NAME" "$PLIST"
/usr/libexec/PlistBuddy -c "Set :CFBundleName $APP_NAME" "$PLIST"
/usr/libexec/PlistBuddy -c "Set :CFBundleExecutable $APP_NAME" "$PLIST"
app_version="$(node -p "require(process.argv[1]).version" "$ROOT/package.json")"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $app_version" "$PLIST"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion $app_version" "$PLIST"

APP_ROOT="$APP/Contents/Resources/app"
mkdir -p "$APP_ROOT"
cp "$ROOT/server.js" "$ROOT/electron-main.js" "$ROOT/package.json" "$ROOT/Background.jpg" "$APP_ROOT/"
cp -R "$ROOT/web" "$APP_ROOT/web"
cp -R "$ROOT/lib" "$APP_ROOT/lib"

# The Electron distribution signature no longer covers the renamed/repacked app.
# Ad-hoc signing preserves Mach-O integrity on Apple Silicon without a developer certificate.
codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict "$APP"
if [[ "$ARCH" == "$(uname -m)" ]]; then
  # Exercise the packaged Electron runtime and backend from the actual app bundle.
  ELECTRON_RUN_AS_NODE=1 "$APP/Contents/MacOS/$APP_NAME" -e '
    const backend = require(process.argv[1] + "/server.js");
    backend.ready.then(async base => {
      const page = await fetch(base);
      const versions = await (await fetch(new URL("api/versions", base))).json();
      if (!page.ok || !(await page.text()).includes("versionCombo") || !versions.versions.length) throw Error("Invalid packaged UI or version list");
      console.log("Packaged backend and version picker OK (" + versions.versions.length + " releases)");
      process.exit(0);
    }).catch(e => { console.error(e); process.exit(1) });
  ' "$APP_ROOT"
fi

STAGE="$TMP/dmg"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
mkdir -p "$OUT"
DMG="$OUT/$APP_NAME-macos-$ARCH.dmg"
rm -f "$DMG"
hdiutil create -volname "$APP_NAME" -srcfolder "$STAGE" -ov -format UDZO "$DMG"
echo "Created: $DMG"
echo "Sign and notarize the app before public distribution to avoid Gatekeeper warnings."
