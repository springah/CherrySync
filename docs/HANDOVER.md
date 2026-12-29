# Handover: CherrySync (formerly SilkSync) and adding Hollow Knight

Status on 2026-12-29: **released as v0.4** in the public repository `springah/CherrySync` (branch `main`, tag `v0.4`,
zip `CherrySync-0.4.zip` on the release; v0.3 was 2026-12-27). v0.1 was built on 2026-12-13 and v0.2 on 2026-12-14; the repository was made
public on 2026-12-27 as a fresh one, so those two releases show that date on GitHub. Both apps work on hardware with Hollow Knight, slot to slot. The version is set
in `switch/Makefile` (`APP_VERSION`, which also names the zip) and in the two assembly lines at the top of `pc/CherrySync.cs`.

New in v0.4 (2026-12-29): the PC window's title bar shows the version ("CherrySync v0.4", from the assembly version, `Program.Version`), and
**"Start with Windows" is back, as a Startup folder shortcut.** Owner's request,
now that the Switch can wake the PC: a tick box, without Windows Defender flagging it.

- `Startup` in `pc/CherrySync.cs` writes `CherrySync.lnk` (target = this exe, `--minimized`) into the user's Startup
  folder through the Windows shell (`IShellLinkW`), and deletes it when the box is cleared. On start, a shortcut that
  points at another path is pointed at this exe (`FollowExe`), so a moved folder keeps working. No registry Run entry:
  that is what Defender flagged in v0.1 (see the v0.2 note below), and `RemoveOldEntries` still deletes an old one.
- `--test-startup [on|off]` does what the box does and prints the state.
- Tested on the owner's PC with a throwaway copy of the build (not the installed app): the copy made the shortcut in
  the real Startup folder, Windows read it back correctly (target, `--minimized`, start-in folder), and it removed it
  again. **Whether Defender accepts it is NOT known:** during that test Defender's real-time protection turned out to
  be switched off on the PC (not by this work), so its silence proves nothing. v0.1's Run entry was flagged about 40
  seconds after it appeared, with protection on. Also not tested: a real restart with the box ticked, and other PCs.
  Do not add Defender exclusions and do not switch its protection off to get past it.

New in v0.3 (2026-12-27): **the Switch wakes a sleeping PC (Wake-on-LAN).** Owner's request: "just have it
run automagically", so there is no setting and no button.

- PC app: the HELLO reply ends with `mac=001A2B3C4D5E`, the hardware address of the network card that holds the address
  the Switch connected to (`Server.MacLine`; `--test-mac <pcAddress>` prints it). Each request from the Switch also
  restarts Windows' idle clock (`SetThreadExecutionState(ES_SYSTEM_REQUIRED)`), because a PC woken with nobody at it
  goes back to sleep after about two minutes.
- Switch app: `parseHello` reads the line, `rememberPc` writes it as the second line of `sdmc:/config/cherrysync/pc.txt`
  (the v0.2 app still reads that file; a v0.2 file has one line and means "no hardware address yet"). `findPc` sends
  the magic packet first when it has an address (`sendWake`: six FF bytes, the address sixteen times, UDP port 9, to
  255.255.255.255 and the subnet broadcast), then searches as before; if the broadcast and the last address both fail
  it shows "WAKING THE PC" and keeps trying for `WAKE_WAIT_S` (30) seconds (`waitForWake`; B stops it and skips the
  subnet scan). Switching games now goes through `refreshPc`, so it wakes the PC too.
- Tested: the packet byte for byte and the file in both formats, on Linux, with the real `main.c` against the preview
  stubs (a small harness, not kept in the repository); `--test-mac <the PC's address>` gives the card's address; the waking
  screen in the preview (`waking.bmp`). The owner's PC is ready for it (wired Realtek card, Wake on Magic Packet on,
  armed for wake, S3 sleep). On 2026-12-29 the owner reported that waking the PC from the Switch "works great".

New in v0.2 (2026-12-14):

- **PlayStation buttons in the Switch legend.** Every button hint shows the Switch button as a filled disc and the button in
  the same place on a PlayStation pad as an outline beside it (A = circle, B = cross, X = triangle, Y = square,
  L / R = L1 / R1, + = OPTIONS, - = SHARE). It is in `button()` in `switch/source/gfx.c`. The footer steps down when it has
  many hints: closer together, then smaller, and with all eight hints it leaves out OPTIONS and SHARE. Sentences that name a
  button ("press X") still use the Switch name only. Seen in the preview pictures; the build is on the owner's Switch.
- **Windows Defender and "Start with Windows".** On the owner's PC a start-up (Run) entry for the unsigned v0.1 exe was
  flagged as `Behavior:Win32/Persistence.A!ml`: Defender stopped the app, quarantined the exe and removed the entry; the
  owner restored it by hand. Owner's ruling: no auto-start. The fix is in the app, not in Defender: the "Start with
  Windows" tick box is gone, the app never writes a start-up entry, and on start it only removes one an older build made
  (`Startup.RemoveOldEntries` in `pc/CherrySync.cs`). Do not bring the entry back, and do not add Defender exclusions.

## Owner's rulings on 2026-12-13

- **Never replace whole saves.** A sync copies ONE slot into a slot the player picks (first empty slot preselected);
  replacing an occupied slot must be a deliberate pick, and it is backed up first. Other slots are never touched.
- No need to stay compatible with SilkSync 1.0.0. (It began as a private app for the owner; on 2026-12-27 the owner
  said the repository can be public.)
- 2026-12-13: **renamed to CherrySync** ("as it syncs Team Cherry games"). The GitHub repository and the folder on disk
  keep the name SilkSync. The network handshake word stays `SKSY`. On first start the Switch app moves
  `sd:/switch/SilkSync/backups` and the saved PC address to the new names and removes the old `SilkSync.nro`; the PC
  app removes a "Start with Windows" entry made under the old name (see the Defender note above).
- Look (owner, 2026-12-13: the wine background "doesnt work for me at all"; "team cherry themed pls, not game themed"):
  cherry red page, cream cards with dark ink, Noto Sans SemiBold headings; no threads, motes or watermark. Colours are
  named in one place per program: `switch/source/gfx.h` (the `T_*` / `C_*` block), `Theme` in `pc/CherrySync.cs`, and
  `Cherry` / `Cream` / `Background` in `art/make_art.cs`. Keep the three in step.
- Stat icons (owner: "redo the stat icons to match the team cherry theme"): flat cherry red with cream details, drawn by
  `StatIcon` in `art/make_art.cs`. Mask for both games; rosary + shard for Silksong, geo + essence for Hollow Knight
  (`moneyIcon` / `stat3Icon` in the Switch game table, `MoneyIcon` / `Stat3Icon` in the PC one).
- Opens on Hollow Knight by default (owner's request): `DEFAULT_GAME` on the Switch; the PC lists Hollow Knight first
  when it has saves.
- Author (owner's wording): `springah` in the short fields (Homebrew Menu entry, exe Company); "springah, based on SilkSync
  by notrealryan" everywhere longer. The original copyright line stays in `LICENSE`.
- Logo: an original "cherry sync!" mark drawn in code by `art/make_art.cs` (cream hand-lettering and a cherry carrying
  the sync arrows). Red square or disc for the icons (cherry alone under 64 px); a cream wordmark (`wordmark.rgba`,
  `pc/wordmark.png`) is the header of both apps. No borrowed artwork is used; `art/logo_custom.*` (gitignored) can
  still override the icon if present. Cinzel and EB Garamond were removed from `assets/fonts` (no longer used).

## Slot-to-slot copy (done in both sources on 2026-12-13)

- Protocol: commands 11-16 only. Payload starts with the game ID; 12, 13, 15 and 16 add two bytes, the slot to copy
  from and the slot to copy into. The PC refuses the old replace-all commands 2, 3, 5 and 6.
- PC: `Sync.Remap` keeps the one slot (and its restore points) under the new slot number and sets `profileID` in the
  save to that number (`Convert2.SetProfileId`; every other byte unchanged). The Backups window lists one row per saved
  slot and has an "into slot" choice. Test modes take `--slots from:to`.
- Switch (`main.c`): game table, B switches game (when both have a save), A / Y ask which save and into which slot
  (`pickSource`, `pickDest`, `confirmText`), backups are one row per slot, SD backups are remapped locally
  (`buildFromSdBackup`, `withProfileId`).
- **Switch app state: builds with devkitPro (installed at `C:\devkitPro` on 2026-12-13) and was copied to the Switch, but has not been run yet.**
- Tested on the PC with real saves: Switch slot 1 into PC slot 3 and PC slot 2 into Switch slot 4 leave the other
  slots byte-identical; copying back gives the original file; hello / list / pull work over the network on loopback.
- Not tested: restore points when the slot changes (Silksong only; their inner `profileID` is not rewritten), a real
  Steam unlock, everything on the Switch.
- First real run on hardware, 2026-12-13 (owner: "that all seems to work"): Switch slot 1 into PC slot 3 with three Steam
  achievements unlocked, then PC slot 1 into Switch slot 2; PC slots 1 and 2 stayed byte-identical.
- After that run: the save hash now leaves out `profileID`, so a copy in another slot counts as the same save
  (PC `Convert2.Fnv`, Switch `fnv64`). Both apps must be updated together; the `.nro` with this change is built but
  **not yet on the Switch**. `build.ps1` got `-SkipRelease` and refuses to wipe a release folder that holds backups.
- Screens, later on 2026-12-13 (owner: showing only two slots "is a bit lame"; wants a Quit button on the PC; no Open log
  button): both sides list all four slots, empty ones included. Switch cards tag each save with its twin on the other
  side ("= PC SLOT 3") or "ONLY ON SWITCH"; backups say where the save is now ("Now in Switch slot 1 and PC slot 3").
  PC main window: four rows for one game, a "Show <other game>" button when both have saves, buttons Backups / Hide to
  tray / Quit.
- Looking at the screens without hardware: `sh switch/preview/preview.sh` (WSL, gcc) compiles the real `main.c` and
  `gfx.c` against `switch/preview/stub/switch.h` and writes BMP pictures of the Switch screens with made-up saves;
  `CherrySync.exe --test-shot out.png [backups]` saves a picture of the PC window. Its look matched a real capture.
- Still to do:
  a first run of the updated `.nro` (copied to the Switch after the hash change) is owed.
- The owner's portable copy is `Desktop\CherrySync` (exe, `SAM.API.dll`, `backups`, log, and the matching `.nro` in
  `For the Switch SD card`). Refresh it by hand after a build; never run the app from `release\`.
- The refusal of the old commands 2, 3, 5 and 6 was tested on loopback on 2026-12-13.

## Done earlier on 2026-12-13 (PC app, `.\build.ps1 -SkipSwitch`)

- `Game` table in `pc/CherrySync.cs` (Silksong = ID 0, Hollow Knight = ID 1); save folder, process names, Steam app ID,
  stats, area table and backup folder are per game. Hollow Knight backups go to `backups\Hollow Knight\`.
- Protocol: commands 11-16 are commands 1-6 with a one-byte game ID first; 1-6 still mean Silksong.
- Hollow Knight area comes from `mapZone` through the new `art/areas_hk.txt` (number to name; the names are from
  memory of the game's `MapZone` enum, four of them checked against real saves).
- Achievements: see the dump notes below (switched on for Hollow Knight).
- New `--test-slots`, and `--game hk` for the `--test-*` modes.
- Tested on the owner's PC with real Hollow Knight 1.5.12620 saves: PC to Switch format and back gives byte-identical
  files. **Not tested:** Silksong (not installed on that PC), anything over the network, the two windows by eye.
- Still Silksong-only in the PC window: the subtitle, and the stat icons (Hollow Knight shows geo and essence under
  the rosary and shard icons).

Verified on that PC: same AES key and wrapper; `user1.dat` to `user4.dat`; no Steam-ID subfolder; process is
`hollow_knight.exe` (1.5.12620); the `playerData` keys listed below, except that `currentArea` does exist (as a number);
PC `shared.dat` holds achievements as `{"Key":"SOUL_MASTER_DEFEAT","Value":"1"}` pairs, the same scheme as Silksong on PC.

Switch save dump (JKSV, 2026-12-13, kept outside the repository) settles the open questions:

- Files are `user1.dat` (plain JSON, same keys as PC) and `shared.dat` (plain JSON). No restore points, nothing else.
  JKSV adds its own `.nx_save_meta.bin` to the zip; that is not part of the save.
- Achievements are in the Switch `shared.dat` as `HollowKnight.Achievement.X.IsAchieved` = `1`, exactly Silksong's scheme,
  and the names match Steam's. So `Game.Achievements` is now **true** for Hollow Knight and the existing code is reused.
- Tested with the dump: Switch to PC format and back is byte-identical; `--steam 367520 list` reads Steam's list.
  **Not tested:** a real unlock on Steam, and adding achievements to the Switch file (the Switch already had all of Steam's).

## Goal

CherrySync syncs the Hollow Knight: Silksong save between a modded Switch and Steam on PC.
Add the original Hollow Knight, so one Switch app and one PC app handle both games.

## Proposed approach (not yet confirmed by the owner)

1. One app for both games, driven by a small per-game profile table. Not a fork.
2. Save sync first. Achievements for Hollow Knight follow once a real Switch save dump shows where they live.
3. Steel Soul / Godseeker mode unlocks are out of scope for the first version.

## Facts

Checked on the web during scoping:

- Hollow Knight Switch title ID is `0100633007D48000` (Nintendo eShop URLs use it). The Switch 2 Edition is a separate product.
- PC save folder is `%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight\` (Hollow Knight wiki).
- People routinely move saves both ways with a browser save editor in "Switch mode", so the formats convert cleanly.
- A GBAtemp guide reports that a PC save moved to the Switch unlocks its achievements there as soon as the save is entered.
  If true, Hollow Knight may need little or no achievement merging on the Switch side.
- Prior art: `ArixAR/hollow-sync` on GitHub covers both games, manually through JKSV. Worth a look for file layout.

From memory, **not verified against a real save** — check each before relying on it:

- PC saves use the same AES key and BinaryFormatter wrapper as Silksong (`Crypt`, `pc/CherrySync.cs:34`), and Switch saves are plain JSON.
- Slots are `user1.dat` to `user4.dat` on both platforms.
- The PC folder has **no** Steam-ID subfolder (Silksong has one).
- The PC folder also holds `user1.dat.bak*` and `user1_<version>.dat` files. The existing `UserFile` regex already ignores them.
- Steam app ID is `367520`.
- PC process name is `hollow_knight` on older builds and `Hollow Knight` on 1.5+. Check for both.
- Hollow Knight has no restore points.
- `playerData` keys: `completionPercentage` (up to 112), `playTime` (seconds), `maxHealth`, `geo`, `dreamOrbs` (essence),
  `version`, `respawnScene`, `mapZone` (an integer enum), `permadeathMode` (Steel Soul).
  There is no `ShellShards` and no `currentArea`.
- On PC, Steel Soul and Godseeker unlocks are in the registry (Unity PlayerPrefs), not the save folder.

Unknown:

- Where the Switch version stores its achievement list and mode unlocks. Silksong's Switch keys are
  `HollowKnight.Achievement.X.IsAchieved` in `shared.dat`, which hints at the same scheme, but nothing confirms it.
- Whether a PC 1.5.x save loads on the current Switch build. Switch to PC is expected to be fine.

## First step on the PC

Dump the Hollow Knight save from the Switch with JKSV or Checkpoint, ideally with a few achievements earned, and list the files.
That settles the file layout, the JSON keys above and the achievements question before any code is written.
Compare it with the PC folder and with the registry key `HKCU\Software\Team Cherry\Hollow Knight`.

## Where the game-specific code is

`pc/CherrySync.cs`

| Line | What | Change |
|---|---|---|
| 75 | `Convert2.CheckJson` | Fine as is (`"playerData"` exists in both games); reword the error |
| 94 | `Convert2.Read` | Per-game stat keys; third stat becomes essence; area from `respawnScene` |
| 136 | `Areas` | Load one table per game |
| 160 | `Achievements` | Silksong only until the dump is in |
| 194 | `SteamAch.AppId` | Per game |
| 296 | `Sync.UserFile`, `RestoreFile` | Skip restore points for Hollow Knight |
| 316 | `Sync.FindPcSaveDir` | Hollow Knight: the folder itself, no numeric subfolder |
| 322 | `Sync.GameRunning` | Per-game process names |
| 346 | `Sync.Hello` | Report slots per game |
| 362, 403, 426 | `Push`, `PcAsSwitch`, `PullFrom` | Take a game; strings say "Silksong" |
| 469 | `Backups` | Per-game backup folder; existing backups stay Silksong |
| 561 | `Server.Handle` | Read the game ID from each request |
| 657, 747 | `MainForm`, `BackupsForm` | Second save card or a game toggle; about ten strings |

`switch/source/main.c`

| Line | What | Change |
|---|---|---|
| 23 | `SILKSONG_TID` | Table of games |
| 26–31 | Commands | Add a game ID to requests |
| 32 | `BACKUP_ROOT` | Per-game folder |
| 77 | `Slot` struct | `shards` becomes a generic third stat |
| 111, 126 | `loadAreas`, `areaName` | One table per game |
| 174–224 | `drawStats`, `drawCard`, `drawScreen` | Icons and strings per game; show the current game |
| 279, 290 | `mountSave`, `findUsers` | Use the current game's title ID; find users for each game |
| 423 | `slotFromJson` | Per-game keys |
| 450 | `silksongRunning` | Compare against the current game's title ID |
| 498 | `parseHello` | Slots per game |
| 675 | `buildFromSdBackup` | Restore points only for Silksong |
| 925 | `main` | ZL/ZR (unused today) switches game; hide a game that has no save |

Other files: `art/areas.txt` needs a Hollow Knight sibling (the `Prefix*` format suits scene names such as
`Crossroads_*`, `Fungus1_*`, `Deepnest_*`); `art/make_art.cs` needs a geo and an essence icon;
`build.ps1` must embed and copy the new table and icons; `README.md` and `docs/QUICKSTART.txt` need updating.

## Protocol change

Today every request is `magic, command, length, payload` and nothing names the game. Simplest change that keeps
an old Switch app working against a new PC app: keep commands 1–6 meaning Silksong and add 11–16 with a one-byte
game ID at the start of the payload. Both apps ship in one zip, so dropping compatibility is also acceptable.

## Suggested order

1. Save dump and fact check (above).
2. Game table and `FindPcSaveDir` on the PC; prove conversion with the existing `--test-push` and `--test-pull`
   modes against the dumped save. No Switch needed for this step.
3. Protocol and per-game backups on both sides.
4. Switch app: title table, game switch, stats, areas.
5. PC window, art, docs.
6. Achievements, depending on what the dump shows.

Rough size: 300–450 changed lines across the two source files, plus the area table and art.

## Build and test

- `.\build.ps1` builds everything; `.\build.ps1 -SkipSwitch` builds the PC app only. Needs Windows, and devkitPro
  with `switch-dev` for the Switch app. The repository path must not contain spaces.
- Test on hardware, with both games closed: Switch to PC, PC to Switch, backup restore on each side, a profile
  with only one of the two games, and a Steel Soul save.
- Confirm Silksong still syncs exactly as before, including restore points and achievements.
