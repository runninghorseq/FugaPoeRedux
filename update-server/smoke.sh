#!/bin/sh
# Runs every endpoint once against a server, and leaves nothing behind.
#   sh smoke.sh [server] [token]     default: wrangler dev on :8787 with the token of .dev.vars
# Uses the tag v0.0.1, which no real release has.
set -eu

server=${1:-http://localhost:8787}
token=${2:-local-test-token}
tag=v0.0.1
file=$(mktemp)
trap 'rm -f "$file"' EXIT
printf 'not a real program' > "$file"
# Git Bash on Windows has no shasum, and macOS had no sha256sum for long.
sha() { if command -v sha256sum > /dev/null; then sha256sum; else shasum -a 256; fi | cut -d' ' -f1; }
hash=$(sha < "$file")
[ ${#hash} -eq 64 ] || { echo "FAIL      no SHA-256 of a file" >&2; exit 1; }
name="PoeRedux-$tag-win-x64.exe"
failed=0

# expect <status> <what> curl-arguments...
expect() {
  want=$1; what=$2; shift 2
  got=$(curl -sS -o /dev/null -w '%{http_code}' "$@")
  if [ "$got" = "$want" ]; then echo "ok    $got $what"; else echo "FAIL  $got (want $want) $what"; failed=1; fi
}
admin="Authorization: Bearer $token"
json='Content-Type: application/json'

expect 401 "creating needs the token"          -X PUT -H "$json" --data '{}' "$server/v1/releases/$tag"
expect 401 "a wrong token is refused"          -X PUT -H "Authorization: Bearer wrong" -H "$json" --data '{}' "$server/v1/releases/$tag"
expect 400 "a bad tag is refused"              -H "$admin" "$server/v1/releases/1.2"
expect 201 "create a draft"                    -X PUT -H "$admin" -H "$json" --data '{"notes":"- Test"}' "$server/v1/releases/$tag"
expect 404 "a draft is hidden from players"    "$server/v1/releases/$tag"
expect 200 "but not from the admin"            -H "$admin" "$server/v1/releases/$tag"
expect 409 "no publishing without a file"      -X PATCH -H "$admin" -H "$json" --data '{"draft":false}' "$server/v1/releases/$tag"
expect 422 "a file with a wrong hash is discarded" -X PUT -H "$admin" -H "X-Content-Sha256: $(printf '0%.0s' $(seq 64))" --data-binary "@$file" "$server/v1/releases/$tag/assets/$name"
expect 201 "upload the file"                   -X PUT -H "$admin" -H "X-Content-Sha256: $hash" --data-binary "@$file" "$server/v1/releases/$tag/assets/$name"
expect 422 "a wrong one does not replace it"   -X PUT -H "$admin" -H "X-Content-Sha256: $(printf '0%.0s' $(seq 64))" --data-binary "other bytes" "$server/v1/releases/$tag/assets/$name"
expect 201 "the same file again replaces it"   -X PUT -H "$admin" -H "X-Content-Sha256: $hash" --data-binary "@$file" "$server/v1/releases/$tag/assets/$name"
expect 422 "and a wrong one still does not"    -X PUT -H "$admin" -H "X-Content-Sha256: $(printf '0%.0s' $(seq 64))" --data-binary "other bytes" "$server/v1/releases/$tag/assets/$name"
expect 404 "a draft's file is hidden"          "$server/download/$tag/$name"
expect 200 "publish"                           -X PATCH -H "$admin" -H "$json" --data '{"draft":false}' "$server/v1/releases/$tag"
expect 409 "a published file cannot change"    -X PUT -H "$admin" --data-binary "@$file" "$server/v1/releases/$tag/assets/$name"
expect 200 "players see it"                    "$server/v1/releases/$tag"
expect 200 "and its page"                      "$server/releases/$tag"
for picture in $(curl -sS "$server/releases/$tag" | grep -o 'src="/images/[^"]*"' | cut -d'"' -f2); do
  expect 200 "with $picture"                   "$server$picture"
done

latest=$(curl -sS "$server/v1/releases/latest")
case "$latest" in
  *"\"digest\": \"sha256:$hash\""*) echo "ok        latest names the hash computed by the server" ;;
  *"\"tag_name\": \"$tag\""* | *'"error"'*) echo "FAIL      latest: $latest"; failed=1 ;;
  *) echo "ok        latest is a real release, not this one" ;; # on the real server
esac
# Version 1.2.5 gets the release without a file, and opens its page (SU-10).
latest=$(curl -sS -A PoeRedux "$server/v1/releases/latest")
case "$latest" in
  *'"tag_name": "v'*'"assets": []'*) echo "ok        version 1.2.5 gets no file to install" ;;
  *) echo "FAIL      latest for 1.2.5: $latest"; failed=1 ;;
esac
latest=$(curl -sS -A PoeRedux/1.2.6 "$server/v1/releases/latest")
case "$latest" in
  *'"digest": "sha256:'*) echo "ok        later versions get it" ;;
  *) echo "FAIL      latest for 1.2.6: $latest"; failed=1 ;;
esac
got=$(curl -sS "$server/download/$tag/$name" | sha)
if [ "$got" = "$hash" ]; then echo "ok        the download is the uploaded file"; else echo "FAIL      download hash $got"; failed=1; fi

expect 200 "unpublish"                         -X PATCH -H "$admin" -H "$json" --data '{"draft":true}' "$server/v1/releases/$tag"
expect 200 "delete the file of a draft"        -X DELETE -H "$admin" "$server/v1/releases/$tag/assets/$name"
expect 204 "delete the release"                -X DELETE -H "$admin" "$server/v1/releases/$tag"
expect 404 "it is gone"                        -H "$admin" "$server/v1/releases/$tag"

exit $failed
