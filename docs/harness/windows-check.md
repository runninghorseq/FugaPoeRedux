# Windows check

One session on Windows with the release exe, on a **copy** of a game. It checks PoeRedux itself: the window, the taskbar, and whether Apply, Cancel and Restore do what they say. The game is not started. Whether the patches work in the game is the question of [play-check.md](play-check.md), which comes after this.

You can stop after any part, but always do "At the end". If something fails, write it down and go on, unless the step says to stop.

## Before you start

1. Get the exe: `./init.sh --publish` makes `artifacts/publish/out/PoeRedux.exe`. Write down its commit.
2. Close the game and PoeRedux. Copy the folder `%LOCALAPPDATA%\PoeRedux` to another place. It holds your choices and your backups.
3. **Restore the real game before you copy it.** Start the exe with the real game file. If it is patched, click **Restore original**. The status bar must say "Game files untouched". If it reports damaged or missing files, stop here and verify the game files in the launcher. A copy of a game that is still patched can take over the backup of the real one.
4. Close PoeRedux. Copy the whole folder of the game to a drive with enough room, such as `D:\PoE test`. Check that the copy is complete before you go on.
5. Start the exe, click **Change** and choose the game file in the copy: `Bundles2\_.index.bin`, or `Content.ggpk`. **From here to the end, the path at the top must be the one of the copy.** Look at it before each Apply.

## Part 1: the window

| For | Do | You must see |
|---|---|---|
| `wrong-game` | Look at the status bar after choosing the copy | "Game files untouched". With a patch on, **Apply** is on |
| `gold-style` | Click **EN** and **VI** at the top, and open a few patches in each | Nothing is cut or overlaps. In Vietnamese, all accents show, as in "Áp dụng" |
| `why-off` | Switch all patches off and hold the pointer on **Apply** | A text says why it is off |
| `undo-reset` | In Camera, change the zoom, click **Reset**, then **Undo reset** | The zoom you had chosen is back |
| `find-game` | Click the arrow beside **Change** | The installs on this PC, with the right launchers |

## Part 2: Apply and the taskbar

Click **Advanced** at the top, choose the preset **Balanced**, and switch on Effects and Particles too, so that the run takes a while.

| For | Do | You must see |
|---|---|---|
| `try-first` | Click **Try** and write down the numbers | "Apply would change …", and how much room the backup needs |
| `see-progress` | Click **Apply** and minimize the window at once. If it asks first because the backup is large, answer, then minimize | The button on the taskbar fills. At the end it flashes, without a sound |
| `see-progress` | Open the window | The flashing stops. The result has the same number of files as Try |
| `apply-restore` | Click **Apply** again | 0 files changed |
| `apply-restore` | Switch one patch off and click **Apply** | The result names files that were restored |
| `patch-filter` | Switch one patch on and another one off. Click **Not applied yet: 2** above the patches | The button came with the first switch. Only these two patches show, and **All on** or **All off** cannot be clicked in a column that has hidden patches |
| `patch-filter` | Switch one of them back. Then click **Not applied yet: 1** | The patch stays in view until you click. Then only the other one shows |
| `patch-filter` | Click **Apply** while the filter is still on | The number on **Apply** counts the hidden patches too. At the end all patches show again, and **Not applied yet** is gone |
| `backup-check` | In the menu **…**, click **Check the backup**, then **Stop**. Click it again and let it end | Stop answers at once. The second time, all originals are good. Write down how long it took |

## Part 3: stopping

Click **Restore original** first, so that each Apply has work to do. Keep the patches of part 2 on.

| For | Do | You must see |
|---|---|---|
| `cancel-apply` | Click **Apply**, then **Cancel** while it says "Checking" | Within 2 seconds: "Stopped. No game file was changed." |
| `cancel-apply` | Click **Apply** and close the window during the run. Answer **Stop and close** | It asks, stops and closes. At the next start the game is untouched |
| `one-window` | Click **Apply** and start the exe a second time | The open window comes to the front, no second one opens, and the run goes on |

## Part 4: errors

Click **Restore original** first.

| For | Do | You must see |
|---|---|---|
| `read-only-file-guard` | In the properties of the game file in the copy, set "Read-only". Click **Apply** | The file is named, and there is a button **Clear read-only and retry**. It works |
| `see-progress` | Only for a copy with `Bundles2`. Click **Restore original** and switch on only Camera. Run the first command below, click **Apply** and minimize the window at once | The button on the taskbar flashes and is red until you open the window. The status bar says that another program uses a file |
| `see-progress` | Run the second command, then click **Apply** | It works again |

The first command opens the bundles of the copy so that nothing else can read them. It changes nothing. Use the path of your copy, and keep the PowerShell window open:

```powershell
$held = Get-ChildItem 'D:\PoE test\Bundles2' -Recurse -Filter *.bundle.bin | ForEach-Object { [IO.File]::Open($_.FullName, 'Open', 'Read', 'None') }
```

The second one lets go of them. Closing the PowerShell window does the same:

```powershell
$held | ForEach-Object { $_.Close() }
```

With a `Content.ggpk` the error comes before you can minimize the window: write "not looked at".

## Part 5: two monitors

Only with a second monitor. Without one, write "not looked at". This part needs no Apply.

In the display settings of Windows, set the main monitor to 150 percent and the other one to 100. Write down what they were. Start PoeRedux again after each change of the scaling.

"Close and open" means: wait two seconds, close PoeRedux and start it again. "The same place" also means the same size, and that the whole title bar can be reached.

| For | Do | You must see |
|---|---|---|
| `window-position-remember` | Move the window to the other monitor, close and open. Do the same on the main one | It opens in the same place on the same monitor |
| `window-position-remember` | Move it close to the edge between the two monitors, close and open. Try both sides | The same place, neither larger nor smaller |
| `window-position-remember` | Maximize it on the other monitor, close and open. Then click the button that makes it smaller again | It opens maximized on that monitor, and gets its earlier size back there |
| `window-position-remember` | Minimize it, and close it with a right click on its button on the taskbar. Open it | It opens in the place it had before, not minimized |
| `window-position-remember` | Move it to the other monitor, close and open. Unplug that monitor while PoeRedux is open and move nothing. Close it, plug the monitor in and open | It opens on the other monitor again |
| `window-position-remember` | Close it there, unplug the monitor and open | It opens in the middle of the main monitor, and fits on it |
| `window-position-remember` | Set the main monitor to 100 percent and the other one to 150. Do the first three lines again | The same as before |

At the end of this part, set the scaling back to what it was.

## Part 6: two Windows accounts

Only with a second Windows account on this PC. Without one, write "not looked at", or make a local one in the settings of Windows for this. Both accounts use the **same copy of the game**: copy nothing again.

Both accounts must reach the files, so nothing may be on the desktop or in the documents of one of them. Make a folder such as `D:\PoE check` beside the copy of the game, and put the exe there. Close PoeRedux before you change the account.

**In the second account, PoeRedux may fill in the real game by itself.** Click **Change** and choose the copy before anything else.

| For | Account | Do | You must see |
|---|---|---|---|
| `backup-to-go` | First | Click **Restore original** if it is on. Click **All on** in each column, then **Apply**. In the menu **…**, click **Save a copy of the backup…** and save it in `D:\PoE check` | Windows asks where to save, and suggests a name with the game and the date. "Copy saved, with … originals." Write down how long saving took and how large the file is |
| `patched-elsewhere` | Second | Start the exe, choose the game file in the copy, and switch on a patch | "This game is patched, but its backup is not in this Windows account." **Apply** and **Restore original** are off, and there is a button **Use a copy…** |
| `backup-to-go` | Second | Click **Use a copy…** and close the dialog without choosing a file. Click it again and choose the copy | The first time nothing changes. The second time: "The backup is here again. Restore original works now". Write down how long it took |
| `backup-to-go` | Second | Click **Restore original** | "Restored … files", with none damaged or still patched. Write down the number: it must be the number of originals in the copy |
| `patched-elsewhere` | First | Start the exe and look at the path. Click **Restore original** | Before the click it still says that files are patched: this account does not know yet that the other one restored. After it: "The patches are out of the game" |

If the second account is not allowed to write to the copy of the game, write down what the status bar says. Then click **Restore original** in the first account.

After this part, the first step of "At the end" is done. If you made the second account only for this, you can remove it in the settings of Windows once the game is restored.

## At the end

1. Look once more that the path is the one of the copy, and click **Restore original**. The status bar must say that the files were restored, and none is damaged or still patched.
2. Click **Change** and choose the real game file again. It must say "Game files untouched".
3. Close PoeRedux and delete the copy of the game. Do not delete it while it is patched: its backup would stay behind.
4. To get your choices back, copy only `settings.json` from the folder you kept. Never copy the backups back.

## The result

Send this, with **seen**, **failed** or **not looked at** on each line, and what you saw for a failure:

```
Commit of the exe:
Windows version, scaling of the screen:
Game, Steam, Epic or standalone, index or Content.ggpk:
Date:
1 wrong-game, gold-style, why-off, undo-reset, find-game:
2 try-first:
2 see-progress (fills, flashes, stops):
2 apply-restore (0 files, one patch off):
2 patch-filter (two patches, one back, Apply):
2 backup-check, and how long:
3 cancel-apply (Cancel, close):
3 one-window:
4 read-only-file-guard:
4 see-progress (red):
5 window-position-remember, main 150 (moved, edge, maximized, minimized):
5 window-position-remember, unplugged (while open, before opening):
5 window-position-remember, main 100:
6 patched-elsewhere (second account, first one at the end):
6 backup-to-go (save, use, restore):
6 backup-to-go: originals, size of the file, time to save, time to use:
Restore at the end:
```

Whoever enters it: put date, Windows version, commit, kind of install and what was seen into `evidence` in the file of the feature in `docs/features`, and take out of `open` what is done. A feature is `passing` only when everything its `verify` names was seen.
