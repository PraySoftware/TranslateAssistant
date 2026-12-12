#!/usr/bin/env bash
set -euo pipefail

tag=${1:?Pass a release tag}
rid=${2:?Pass a runtime identifier}
output=${3:?Pass an output directory}
[[ "$rid" = win-x64 || "$rid" = osx-arm64 || "$rid" = linux-x64 ]]
mkdir -p "$output"
output=$(cd "$output" && pwd)
[[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]
if [[ "${VERIFY_ONLY:-false}" != true ]]; then
  test "$(git rev-parse HEAD)" = "$(git rev-parse "$tag^{}")"
fi
version=${tag#v}
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
node_version=v24.22.3
node_url="https://nodejs.org/dist/$node_version"
curl --retry 3 -fsSLo "$work/SHASUMS256.txt" "$node_url/SHASUMS256.txt"
npm ci --prefix agent --omit=dev --ignore-scripts --no-audit --no-fund
verify_agent_runtime() {
  (cd "$1" && "$2" --input-type=module -e '
    import { createModels } from "@earendil-works/pi-ai";
    import { deepseekProvider } from "@earendil-works/pi-ai/providers/deepseek";
    const models = createModels();
    models.setProvider(deepseekProvider());
    if (!models.getModel("deepseek", "deepseek-flash")) process.exitCode = 1;
  ')
}
if [[ "$rid" = win-x64 ]]; then
  verify_agent_runtime agent node
fi
notices="$work/notices"
mkdir -p "$notices"
options=()
case "$rid" in
  win-x64) platform=win32; pdfium_archive=pdfium-win-x64.tgz; node_platform=win-x64 ;;
  osx-arm64) platform=macos; pdfium_archive=pdfium-mac-arm64.tgz; node_platform=darwin-arm64
    options=(-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false) ;;
  linux-x64) platform=linux; pdfium_archive=pdfium-linux-x64.tgz; node_platform=linux-x64 ;;
esac
for attempt in 1 2 3; do
  if gh release download 'chromium/8165' --repo bblanchon/pdfium-binaries --pattern "$pdfium_archive" --dir "$notices" --clobber; then
    break
  fi
  if [[ "$attempt" = 3 ]]; then exit 1; fi
  sleep "$((attempt * 3))"
done
gh api -H 'Accept: application/vnd.github.raw+json' 'repos/AvaloniaUI/Avalonia/contents/licence.md?ref=fee9c561ce036e8a3e8cee2397c75ca599b4790d' > "$notices/Avalonia-LICENSE.md"
gh api -H 'Accept: application/vnd.github.raw+json' repos/ericsink/SQLitePCL.raw/license > "$notices/SQLitePCLRaw-LICENSE.txt"
gh api -H 'Accept: application/vnd.github.raw+json' 'repos/dotnet/efcore/contents/LICENSE.txt?ref=v10.0.15' > "$notices/Microsoft.Data.Sqlite-LICENSE.txt"
out="$work/$rid"
dotnet publish src/TranslateAssistant.Desktop -c Release -r "$rid" --self-contained -p:Version="$version" -p:ContinuousIntegrationBuild=true ${options[@]+"${options[@]}"} -o "$out" --nologo
cp README.md LICENSE "$out/"
cache="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
package_dir() {
  python3 - "$cache" "$1" <<'PYTHON'
import json, pathlib, sys
with open("src/TranslateAssistant.Desktop/obj/project.assets.json", encoding="utf8") as assets:
    packages = json.load(assets)["libraries"]
package = next(lib["path"] for key, lib in packages.items() if key.split("/")[0].lower() == sys.argv[2].lower())
print(pathlib.Path(sys.argv[1]) / package)
PYTHON
}

if [ "$rid" = osx-arm64 ]; then
  test -x "$out/TranslateAssistant.Desktop"
  file "$out/TranslateAssistant.Desktop" | grep 'Mach-O.*arm64'
  file "$out/libpdfium.dylib" | grep 'Mach-O.*arm64'
elif [ "$rid" = win-x64 ]; then
  mkdir -p "$out/licenses/ANGLE"
  cp "$(package_dir avalonia.angle.windows.natives)/LICENSE" "$out/licenses/ANGLE/"
  file "$out/TranslateAssistant.Desktop.exe" | grep 'PE32+.*x86-64'
  file "$out/pdfium.dll" | grep 'PE32+.*x86-64'
else
  test -x "$out/TranslateAssistant.Desktop"
  file "$out/TranslateAssistant.Desktop" | grep 'ELF 64-bit.*x86-64'
  file "$out/libpdfium.so" | grep 'ELF 64-bit.*x86-64'
fi
mkdir -p "$out/licenses/"{.NET,SkiaSharp,HarfBuzzSharp,PDFium}
runtime_dir=$(python3 - "$cache/microsoft.netcore.app.runtime.$rid" <<'PYTHON'
import sys
from pathlib import Path

root = Path(sys.argv[1])
print(max(root.iterdir(), key=lambda version: tuple(int(part) for part in version.name.split("."))))
PYTHON
)
cp "$runtime_dir/"{LICENSE.TXT,THIRD-PARTY-NOTICES.TXT} "$out/licenses/.NET/"
cp "$(package_dir skiasharp.nativeassets.$platform)/"{LICENSE.txt,THIRD-PARTY-NOTICES.txt} "$out/licenses/SkiaSharp/"
cp "$(package_dir harfbuzzsharp.nativeassets.$platform)/"{LICENSE.txt,THIRD-PARTY-NOTICES.txt} "$out/licenses/HarfBuzzSharp/"
cp "$notices/"*.{md,txt} "$out/licenses/"
tar -xzf "$notices/$pdfium_archive" -C "$out/licenses/PDFium" LICENSE licenses
test -s "$out/ocr/surya_worker.py"
cmp ocr/surya_worker.py "$out/ocr/surya_worker.py"
cmp ocr/worker.py "$out/ocr/worker.py"
cmp ocr/requirements.txt "$out/ocr/requirements.txt"
cmp ocr/surya_model_cache.py "$out/ocr/surya_model_cache.py"
test -s "$out/ocr/worker.py"
test -s "$out/notices/dictionary-data.md"
mkdir -p "$out/agent"
cp agent/*.mjs agent/package*.json "$out/agent/"
cp -a agent/node_modules "$out/agent/"
node_target=node-$node_version-$node_platform
if [ "$rid" = win-x64 ]; then
  node_package="$node_target.zip"
else
  node_package="$node_target.tar.xz"
fi
curl --retry 3 -fsSLo "$work/$node_package" "$node_url/$node_package"
(cd "$work" && awk -v file="$node_package" '$2 == file { print }' SHASUMS256.txt | shasum -a 256 -c -)
if [ "$rid" = win-x64 ]; then
  unzip -q "$work/$node_package" -d "$work"
  cp "$work/$node_target/node.exe" "$out/agent/"
  file "$out/agent/node.exe" | grep 'PE32+.*x86-64'
else
  tar -xJf "$work/$node_package" -C "$work"
  cp "$work/$node_target/bin/node" "$out/agent/"
  chmod +x "$out/agent/node"
  if [[ "$rid" = osx-arm64 ]]; then
    file "$out/agent/node" | grep 'Mach-O.*arm64'
  else
    file "$out/agent/node" | grep 'ELF 64-bit.*x86-64'
    verify_agent_runtime "$out/agent" ./node
  fi
fi
cp "$work/$node_target/LICENSE" "$out/agent/NODE-LICENSE.txt"
test -s "$out/agent/node_modules/@earendil-works/pi-agent-core/package.json"
zip="$output/TranslateAssistant-$tag-$rid.zip"
if [[ "$rid" = osx-arm64 ]]; then
  bash .github/scripts/package-macos.sh "$out" "$zip" "$version" "$output/mac-signing-mode.txt"
else
  (cd "$out" && zip -q -r "$zip" .)
  unzip -tq "$zip"
  if [[ "$rid" = linux-x64 ]]; then
    xvfb-run -a python3 .github/scripts/verify-linux-launch.py "$zip"
  fi
fi
