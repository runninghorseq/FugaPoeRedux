#!/bin/sh
# Puts what scripts/build-release.sh made on the update server, as a draft:
#   POEREDUX_UPDATE_TOKEN=... sh draft.sh <server> <tag> <folder>
# release.yml runs it for a tag, and check.sh on every push. The server computes the hash itself; the header makes it
# refuse any other file.
set -eu
[ $# = 3 ] || { echo "Usage: draft.sh <server> <tag> <folder>" >&2; exit 2; }
: "${POEREDUX_UPDATE_TOKEN:?set POEREDUX_UPDATE_TOKEN to the admin token}"
release="$1/v1/releases/$2"
tag=$2
cd "$3"
exe="PoeRedux-$tag-win-x64.exe"
hash=$(cut -d' ' -f1 "$exe.sha256" | tr 'A-F' 'a-f')
put() { curl --fail-with-body -sS -X PUT -H "Authorization: Bearer $POEREDUX_UPDATE_TOKEN" "$@"; echo; }

jq -n --arg name "$tag" --rawfile notes notes.md '{name: $name, notes: $notes, draft: true}' |
  put -H "Content-Type: application/json" --data-binary @- "$release"
put -H "Content-Type: application/octet-stream" -H "X-Content-Sha256: $hash" --data-binary "@$exe" "$release/assets/$exe"
