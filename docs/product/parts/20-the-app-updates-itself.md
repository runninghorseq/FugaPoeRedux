# Part 20: the app updates itself

### `self-update`: one click to the new version

**As** a player, **I want** the app to bring itself up to date, **so that** I do not have to find, download and replace a file after each release.

**Rules**
- **SU-1** At the start the app asks both the update server (`poeredux.fungamingvn.shop`, the releases in Cloudflare R2) and GitHub's `runninghorseq/FugaPoeRedux` for the newest release. The newer answer counts, and the server's when both have the same version. One answer is enough: once it is there, the other has 5 seconds. If the release is newer than the app, the "Update" button shows. Drafts and pre-releases do not count.
- **SU-2** The app installs only the file that `scripts/build-release.sh` makes: with that name, from the source that answered (the server's `/download/` or that project on GitHub), and with the SHA-256 that this source computed from the uploaded bytes. If both sources have the same version with different files, neither is installed. For anything else, the button opens the page of the release, as before.
- **SU-3** The download goes next to the program and is compared with the hash. A wrong one is deleted, and the program is not touched.
- **SU-4** Nothing is downloaded or changed before the player says yes. The question names the size, and says that choices and backups stay.
- **SU-5** The new program takes the name of the old one, so that shortcuts work. The old one is kept until the new one has started. If the new one cannot be put in place or started, the old one is put back. A virus scanner can hold the download for a moment, so the renames are tried for up to 10 seconds.
- **SU-6** It is not possible during an Apply or Restore. The choices and the window size are saved before the new program starts. Closing the window during a download is allowed and changes nothing.
- **SU-7** After a failure the app says why, still works, and opens the page of the release.
- **SU-8** The new program waits until the old one has closed. Without this, the rule of `one-window` would close both: the new one would show the old window and end.
- **SU-9** Everything that the old program still needs is loaded before the new one takes its name. The release is one file that reads its parts by its path, and there it would find those of another version.
- **SU-10** The app tells both sources its version, as `PoeRedux/1.2.6`, and nothing else. Version 1.2.5 says only `PoeRedux`. Its updater often fails and can crash, so the update server gives it the newest version without a file: its button opens the page of the release, and the player downloads the file there. If the server does not answer, 1.2.5 asks GitHub and can still fail.

**Accepted when** *given* version 1.2.6 on Windows and a published 1.2.7, *when* the player clicks Update and says yes, *then* 1.2.7 runs with the same choices, and the old file is gone. *Given* version 1.2.5, *when* the player clicks Update, *then* the page of the new release opens.

**Decided** by the owner on 2026-12-23: updates come from the fork and not from upstream, whose releases do not have its changes. On 2026-12-26: they come first from the project's own update server in R2 (`update-server/`), with GitHub as the fallback. On 2026-12-27: both are asked, because each release is published in both by hand. A release that was published only on GitHub was not offered as long as the server had an older one. Version 1.2.5 still works that way.

**Built** on 2026-12-23, and not yet tried with a real release. Know this:
- The first version with this feature must be downloaded by hand. The upstream app does not lead to the fork.
- The hash finds a damaged download. It does not protect against someone who can publish releases of the fork or of the update server: they decide what every player's app installs. Protect that GitHub account with two-factor login, and keep the server's admin token (`POEREDUX_UPDATE_TOKEN`) secret: whoever has it can publish a release.
- To take a release back, hide it in both places.
- If a new version starts but then crashes, the player has to download the version before by hand.
- Between two renames the program has no file under its own name. A power cut in that moment leaves only `PoeRedux.exe.old`.

**Relation.** `update-notes` can put the text of the release into the question of SU-4. `trusted-download` is about the first download.

### `update-server-check`: try the update server before players depend on it

**As** the owner, **I want** a release taken through a copy of the update server on every push, **so that** a change to it, or a release, does not leave players without updates.

**The problem.** The server decides what every player's app installs, and only `smoke.sh` tried it, by hand. The upload in `release.yml` would have run for the first time at a real release. Read and then seen on a copy on 2026-12-27: an upload with a wrong hash deleted the file that a draft already had, but the draft still listed it. Published like that, the app offered a version whose download did not exist.

**Rules**
- **UV-1** Only the admin token can change anything. A draft and its files look like missing ones to everybody else.
- **UV-2** An upload replaces a file only once it has arrived whole. One that fails leaves the file from before, and a release never lists a file that is not there.
- **UV-3** The draft that `release.yml` makes can be published with `admin.sh`. The app accepts its name, link and hash, gets the same bytes, and stops offering it when it is taken back. The highest version counts, not the last in the alphabet.

**Limit.** The copy runs with Cloudflare's own tool on one PC. The real bucket, the address and the secret are tried only by `smoke.sh` against the real server.
