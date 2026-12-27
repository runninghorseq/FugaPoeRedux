#!/usr/bin/env bash
# Runs the update server on this PC, with a bucket of its own, and takes a release through it: sh update-server/check.sh
# check.yml runs it on every push. It never asks the real server. The UV rules are in docs/product/parts.
set -euo pipefail
cd "$(dirname "$0")"
export WRANGLER_SEND_METRICS=false
port=8797 server=http://localhost:8797 tag=v0.0.2
exe="PoeRedux-$tag-win-x64.exe"
work=.wrangler/check
rm -rf "$work"
mkdir -p "$work/release"

# Only when the versions changed: it takes most of the time.
[ node_modules/.package-lock.json -nt package-lock.json ] || npm ci --no-audit --no-fund --loglevel=error
if curl -s -o /dev/null "$server/"; then echo "FAIL port $port is in use" >&2; exit 1; fi
# Without npx in between, so that this is the process to stop. Its token is not the one of .dev.vars.
printf 'ADMIN_TOKEN=local-check-token\n' > "$work/token"
node node_modules/wrangler/bin/wrangler.js dev --local --port "$port" --persist-to "$work/bucket" --env-file "$work/token" > "$work/log" 2>&1 &
running=$!
trap 'kill $running 2> /dev/null || true; wait $running 2> /dev/null || true' EXIT
fail() { echo "FAIL  $1" >&2; tail -20 "$work/log" >&2; exit 1; }
for _ in $(seq 120); do curl -s -o /dev/null "$server/" && break; kill -0 $running || fail "the server ended"; sleep 0.5; done

# Git Bash on Windows has no shasum, and macOS had no sha256sum for long.
sha() { if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi | cut -d' ' -f1; }

sh smoke.sh "$server" local-check-token # UV-1, UV-2

# A release as release.yml and the owner make it (UV-3).
export POEREDUX_UPDATE_TOKEN=local-check-token POEREDUX_UPDATE_SERVER=$server
head -c 24000000 /dev/urandom > "$work/release/$exe" # as large as the real one
sum=$(sha < "$work/release/$exe")
[ ${#sum} -eq 64 ] || fail "no SHA-256 of a file"
echo "$(echo "$sum" | tr 'a-f' 'A-F')  $exe" > "$work/release/$exe.sha256"
printf '## New & "quoted"\n\n- **Áp dụng**: <b>\n' > "$work/release/notes.md"
answer() { curl -sS "$@"; }
status() { curl -sS -o /dev/null -w '%{http_code}' "$1"; }

sh draft.sh "$server" "$tag" "$work/release" > /dev/null
[ "$(status "$server/v1/releases/latest")" = 404 ] || fail "players see a draft"
sh admin.sh list | jq -e --arg tag "$tag" '.[0].tag == $tag and .[0].draft' > /dev/null || fail "admin.sh does not list the draft"
sh admin.sh publish "$tag" > /dev/null
# What the app compares, and the only link it takes (SU-2).
answer "$server/v1/releases/latest" | jq -e --arg tag "$tag" --arg exe "$exe" --arg sum "$sum" --rawfile notes "$work/release/notes.md" '
  .tag_name == $tag and .prerelease == false and .body == $notes and (.assets | length) == 1 and .assets[0].name == $exe
  and .assets[0].size == 24000000 and .assets[0].digest == "sha256:" + $sum
  and .assets[0].browser_download_url == "https://poeredux.fungamingvn.shop/download/" + $tag + "/" + $exe' > /dev/null || fail "the app would not take this release: $(answer "$server/v1/releases/latest")"
[ "$(answer "$server/download/$tag/$exe" | sha)" = "$sum" ] || fail "the download is another file"
echo "ok        a draft of release.yml is published and can be installed"

# Uploading it again takes it back first. The next one is newer, also when its text sorts before the old one.
sh draft.sh "$server" "$tag" "$work/release" > /dev/null
[ "$(status "$server/v1/releases/latest")" = 404 ] || fail "a new draft of a published release is still offered"
sh admin.sh publish "$tag" > /dev/null
mv "$work/release/$exe" "$work/release/PoeRedux-v0.0.10-win-x64.exe"
sh admin.sh create v0.0.10 "$work/release/notes.md" > /dev/null # by hand, without release.yml
sh admin.sh upload v0.0.10 "$work/release/PoeRedux-v0.0.10-win-x64.exe" > /dev/null
[ "$(answer "$server/v1/releases/latest" | jq -r .tag_name)" = "$tag" ] || fail "a draft is the latest"
sh admin.sh publish v0.0.10 > /dev/null
[ "$(answer "$server/v1/releases/latest" | jq -r .tag_name)" = v0.0.10 ] || fail "v0.0.10 is not newer than v0.0.2"
answer "$server/v1/releases/latest" | jq -e --arg sum "$sum" --rawfile notes "$work/release/notes.md" '.body == $notes and .assets[0].digest == "sha256:" + $sum' > /dev/null || fail "admin.sh made another release: $(answer "$server/v1/releases/latest")"
sh admin.sh unpublish v0.0.10 > /dev/null
[ "$(answer "$server/v1/releases/latest" | jq -r .tag_name)" = "$tag" ] || fail "a release that was taken back is still offered"
sh admin.sh delete v0.0.10 > /dev/null
sh admin.sh delete "$tag" > /dev/null
[ "$(status "$server/download/$tag/$exe")" = 404 ] || fail "a deleted file is still there"
echo "ok        the newest published release is offered, and one can be taken back"
