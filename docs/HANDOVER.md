# Handover: adding Hollow Knight to SilkSync

Status on 2026-12-12: **scoping only. No code has been changed, built or run.**
This file is the whole handover; delete it once the work is done.

## Goal

SilkSync syncs the Hollow Knight: Silksong save between a modded Switch and Steam on PC.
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

- PC saves use the same AES key and BinaryFormatter wrapper as Silksong (`Crypt`, `pc/SilkSync.cs:34`), and Switch saves are plain JSON.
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

`pc/SilkSync.cs`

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
