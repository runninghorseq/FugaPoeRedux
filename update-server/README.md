# PoeRedux update server

A Cloudflare Worker at `https://poeredux.fungamingvn.shop` that keeps the releases of PoeRedux in the R2 bucket `poeredux-releases`. The app asks it and GitHub for the newest release, takes the newer answer, and prefers this server when both have the same version (SU-1 in [part 20](../docs/product/parts/20-the-app-updates-itself.md)).

It runs in the Cloudflare account of the `fungamingvn.shop` zone, so it has its own name there.

## API

Reading is open to everyone and shows only published releases. Everything else needs `Authorization: Bearer <admin token>`, and with it reading shows drafts too.

| Method and path | What it does |
|---|---|
| `GET /v1/releases/latest` | The newest published release that is not a pre-release, **in the shape of GitHub's API** (`tag_name`, `body`, `assets[].digest`, `assets[].browser_download_url`). This is what the app reads. Version 1.2.5, which calls itself only `PoeRedux`, gets no `assets`, because its updater is broken (SU-10). |
| `GET /v1/releases` | Every release, newest first. |
| `GET /v1/releases/<tag>` | One release. |
| `PUT /v1/releases/<tag>` | Creates or replaces a release: `{"name", "notes", "draft", "prerelease"}`, all optional. A new one is a draft. Its files are kept. |
| `PATCH /v1/releases/<tag>` | Changes only the fields it names. `{"draft": false}` publishes; it needs a file first. |
| `DELETE /v1/releases/<tag>` | Removes the release and its files. |
| `PUT /v1/releases/<tag>/assets/<name>` | Stores the body as a file of a draft. The server computes its SHA-256; an `X-Content-Sha256` header, if sent, must match. At most 200 MB. |
| `DELETE /v1/releases/<tag>/assets/<name>` | Removes a file from a draft. |
| `GET /download/<tag>/<name>` | The file. |
| `GET /images/<name>.png` | A picture of the app from `public/images`, for the page below. They are deployed with the Worker; `PICTURES` in `src/index.js` lists them. |
| `GET /releases/<tag>` | A page for a person, with the files, their SHA-256, pictures of the app and the notes. The app opens it when it cannot install. |

A tag looks like `v1.2.5`. The files of a published release never change: set `draft` to `true` first, which also hides the release from the app, unless it is published on GitHub too.

## Releasing

`release.yml` creates the draft and uploads the exe with `draft.sh` when the repository has the secret `POEREDUX_UPDATE_TOKEN`. Then, after checking the draft:

```sh
export POEREDUX_UPDATE_TOKEN=...   # the admin token
./admin.sh list
./admin.sh publish v1.2.5
```

Before 1.2.6 is published anywhere, deploy a server that has SU-10. Then `curl -s -A PoeRedux https://poeredux.fungamingvn.shop/v1/releases/latest` must show `"assets": []`.

`./admin.sh` with no command lists the others: `create`, `upload`, `notes`, `unpublish`, `delete-file` and `delete`, for doing it by hand.

## Changing the server

```sh
bash check.sh                     # local, with a bucket of its own: smoke.sh, then a release from draft to taken back
npx wrangler deploy
sh smoke.sh https://poeredux.fungamingvn.shop "$POEREDUX_UPDATE_TOKEN"
```

`check.yml` runs `check.sh` on every push, so it must pass before a deploy. `smoke.sh` asks every endpoint once and leaves nothing behind. It uses the tag `v0.0.1`, which no real release has. The admin token is the secret `ADMIN_TOKEN` (`npx wrangler secret put ADMIN_TOKEN`); whoever has it decides what every player's app installs, so it lives only there and in the repository secret.
