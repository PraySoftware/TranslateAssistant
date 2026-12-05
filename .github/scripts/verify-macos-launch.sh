#!/usr/bin/env bash
set -euo pipefail

app=$(cd "${1:?Pass the extracted app}" && pwd -P)
exe="$app/Contents/MacOS/TranslateAssistant.Desktop"
work=$(mktemp -d)
pid=""
cleanup() {
  if [[ -n "$pid" ]]; then
    kill "$pid" 2>/dev/null || true
  fi
  rm -rf "$work"
}
trap cleanup EXIT

: > "$work/stdout"
: > "$work/stderr"
open -g -n --stdout "$work/stdout" --stderr "$work/stderr" "$app"
for _ in $(seq 1 20); do
  pid=$(ps -axo pid=,command= | awk -v exe="$exe" '$2 == exe { print $1; exit }')
  if [[ -n "$pid" ]]; then
    break
  fi
  sleep 1
done
if [[ -n "$pid" ]]; then
  sleep 5
  if kill -0 "$pid" 2>/dev/null; then
    echo "LaunchServices started the app from the published ZIP (PID $pid)."
    exit 0
  fi
fi
echo "The packaged app did not stay running after LaunchServices opened it." >&2
cat "$work/stdout" "$work/stderr" >&2
exit 1
