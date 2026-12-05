#!/usr/bin/env bash
set -euo pipefail

publish=${1:?Published .NET files required}
zip=${2:?Output ZIP path required}
version=${3:?Version required}
mode_path=${4:?Signing mode output path required}
[[ $(uname -sm) = "Darwin arm64" ]]
work=$(mktemp -d)
keychain=""
cleanup() {
  if [[ -n "$keychain" ]]; then
    security delete-keychain "$keychain" || true
  fi
  rm -rf "$work"
}
trap cleanup EXIT

app="$work/TranslateAssistant.app"
contents="$app/Contents"
mkdir -p "$contents/"{MacOS,Resources,Helpers}
cp packaging/macos/Info.plist "$contents/Info.plist"
cp src/TranslateAssistant.Desktop/Assets/AppIcon.icns "$contents/Resources/"
/usr/libexec/PlistBuddy -c "Add :CFBundleShortVersionString string $version" "$contents/Info.plist"
/usr/libexec/PlistBuddy -c "Add :CFBundleVersion string $version" "$contents/Info.plist"
plutil -lint "$contents/Info.plist"

mv "$publish/agent/node" "$contents/Helpers/node"
# Keep the executable and its native runtime dependencies together for .NET probing.
for item in "$publish"/*; do
  case "$(basename "$item")" in
    TranslateAssistant.Desktop|*.dylib) mv "$item" "$contents/MacOS/" ;;
    *.pdb) ;; # Debug symbols are not needed at runtime.
    *) mv "$item" "$contents/Resources/" ;;
  esac
done
exe="$contents/MacOS/TranslateAssistant.Desktop"
node="$contents/Helpers/node"
test -x "$exe"
test -x "$node"
for native in "$exe" "$node" "$contents/MacOS/libpdfium.dylib"; do
  lipo "$native" -verify_arch arm64
done

mode=adhoc
identity=-
options=(--timestamp=none)
credentials=(MACOS_CERTIFICATE MACOS_CERTIFICATE_PASSWORD MACOS_NOTARY_KEY MACOS_NOTARY_KEY_ID MACOS_NOTARY_ISSUER)
configured=0
for name in "${credentials[@]}"; do
  if [[ -n "${!name:-}" ]]; then
    configured=$((configured + 1))
  fi
done
if (( configured > 0 )); then
  if [[ "$configured" != "${#credentials[@]}" ]]; then
    echo "Set all macOS signing and notarization secrets, or leave all unset for an ad hoc bundle." >&2
    exit 1
  fi
  mode=notarized
  umask 077
  printf '%s' "$MACOS_CERTIFICATE" | base64 -D > "$work/developer-id.p12"
  printf '%s' "$MACOS_NOTARY_KEY" | base64 -D > "$work/notary.p8"
  keychain="$work/build.keychain-db"
  password=$(openssl rand -hex 24)
  security create-keychain -p "$password" "$keychain"
  security set-keychain-settings -lut 3600 "$keychain"
  security unlock-keychain -p "$password" "$keychain"
  security import "$work/developer-id.p12" -k "$keychain" -P "$MACOS_CERTIFICATE_PASSWORD" -T /usr/bin/codesign
  security set-key-partition-list -S apple-tool:,apple: -s -k "$password" "$keychain"
  identity=$(security find-identity -v -p codesigning "$keychain" | awk '/"Developer ID Application:/{print $2}')
  if ! [[ "$identity" =~ ^[[:xdigit:]]{40}$ ]]; then
    echo "Expected one valid Developer ID Application certificate." >&2
    exit 1
  fi
  options=(--timestamp --options runtime --keychain "$keychain")
  umask 022
fi

# Sign nested binaries before sealing the app, preserving V8 and .NET JIT access.
while IFS= read -r -d '' item; do
  if [[ "$item" != "$exe" ]] && file -b "$item" | grep -q 'Mach-O'; then
    extra=()
    if [[ "$item" = "$node" ]]; then
      extra=(--entitlements packaging/macos/Jit.entitlements)
    fi
    codesign --force --sign "$identity" "${options[@]}" ${extra[@]+"${extra[@]}"} "$item"
  fi
done < <(find "$contents" -type f -print0)
codesign --force --sign "$identity" "${options[@]}" --entitlements packaging/macos/Jit.entitlements "$app"
codesign --verify --deep --strict --verbose=2 "$app"

if [[ "$mode" = notarized ]]; then
  ditto -c -k --keepParent "$app" "$work/notarize.zip"
  if ! xcrun notarytool submit "$work/notarize.zip" --key "$work/notary.p8" \
    --key-id "$MACOS_NOTARY_KEY_ID" --issuer "$MACOS_NOTARY_ISSUER" --wait --output-format json > "$work/notary.json"; then
    cat "$work/notary.json"
    exit 1
  fi
  cat "$work/notary.json"
  jq -e '.status == "Accepted"' "$work/notary.json" > /dev/null
  xcrun stapler staple "$app"
  xcrun stapler validate "$app"
fi

ditto -c -k --sequesterRsrc --keepParent "$app" "$zip"
unzip -tq "$zip"
ditto -x -k "$zip" "$work/extracted"
app="$work/extracted/TranslateAssistant.app"
codesign --verify --deep --strict --verbose=2 "$app"
if [[ "$mode" = notarized ]]; then
  xcrun stapler validate "$app"
  spctl --assess --type execute --verbose=4 "$app"
fi
printf '%s\n' "$mode" > "$mode_path"

# Exercise the packaged Node/SDK and launch the exact app extracted above via LaunchServices.
resources="$app/Contents/Resources"
test -s "$resources/ocr/worker.py"
test -s "$resources/ocr/surya_worker.py"
(cd "$resources/agent" && "$app/Contents/Helpers/node" --input-type=module -e '
  import { createModels } from "@earendil-works/pi-ai";
  import { deepseekProvider } from "@earendil-works/pi-ai/providers/deepseek";
  const models = createModels();
  models.setProvider(deepseekProvider());
  if (!models.getModel("deepseek", "deepseek-flash")) process.exitCode = 1;
')
bash .github/scripts/verify-macos-launch.sh "$app"
