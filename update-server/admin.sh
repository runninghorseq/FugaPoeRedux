#!/bin/sh
# Manage releases on the PoeRedux update server.
#
#   POEREDUX_UPDATE_TOKEN=... ./admin.sh <command> ...
#
#   list                              every release, drafts too
#   show <tag>                        one release
#   create <tag> [notes.md]           a draft, with the notes of the file
#   upload <tag> <file>               adds a file to a draft (its name is the file's name)
#   publish <tag>                     the app offers it from now on
#   unpublish <tag>                   back to a draft: the app stops offering it
#   notes <tag> <notes.md>            replaces the notes
#   delete-file <tag> <name>          removes a file from a draft
#   delete <tag>                      removes the release and its files
#
# POEREDUX_UPDATE_SERVER changes the server (default https://poeredux.fungamingvn.shop).
set -eu

server=${POEREDUX_UPDATE_SERVER:-https://poeredux.fungamingvn.shop}
: "${POEREDUX_UPDATE_TOKEN:?set POEREDUX_UPDATE_TOKEN to the admin token}"
auth="Authorization: Bearer $POEREDUX_UPDATE_TOKEN"

call() { curl --fail-with-body -sS -H "$auth" "$@"; echo; }
# Git Bash on Windows has no shasum, and macOS had no sha256sum for long.
sha() { if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi | cut -d' ' -f1; }
body() { # name notes-file -> JSON, without jq
  python3 -c 'import json,sys; print(json.dumps({k: v for k, v in [("name", sys.argv[1]), ("notes", open(sys.argv[2], encoding="utf-8").read() if sys.argv[2] else None)] if v is not None}))' "$1" "${2:-}"
}

command=${1:-}
[ $# -gt 0 ] && shift
case "$command" in
  list) call "$server/v1/releases" ;;
  show) call "$server/v1/releases/$1" ;;
  create) call -X PUT -H 'Content-Type: application/json' --data "$(body "$1" "${2:-}")" "$server/v1/releases/$1" ;;
  notes) call -X PATCH -H 'Content-Type: application/json' --data "$(body "$1" "$2")" "$server/v1/releases/$1" ;;
  upload)
    hash=$(sha < "$2")
    call -X PUT -H 'Content-Type: application/octet-stream' -H "X-Content-Sha256: $hash" \
      --data-binary "@$2" "$server/v1/releases/$1/assets/$(basename "$2")" ;;
  publish) call -X PATCH -H 'Content-Type: application/json' --data '{"draft":false}' "$server/v1/releases/$1" ;;
  unpublish) call -X PATCH -H 'Content-Type: application/json' --data '{"draft":true}' "$server/v1/releases/$1" ;;
  delete-file) call -X DELETE "$server/v1/releases/$1/assets/$2" ;;
  delete) call -X DELETE "$server/v1/releases/$1" ;;
  *) sed -n '2,17p' "$0"; exit 2 ;;
esac
