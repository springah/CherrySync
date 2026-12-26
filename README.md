<p align="center"><img src="docs/logo.png" width="180" alt="CherrySync logo"></p>

# CherrySync

**Copy your Hollow Knight and Hollow Knight: Silksong saves between a modded Nintendo Switch and the Steam version on your PC, over Wi-Fi, in either direction, achievements included.**

Play on the Switch, press a button, keep playing on the PC (and back again). No SD-card shuffling, no manual save conversion.

> **Unofficial fan project.** Not affiliated with or endorsed by Team Cherry, Nintendo or Valve.
> Hollow Knight and Hollow Knight: Silksong are trademarks of Team Cherry. You need your own copy of the game on both platforms.

By springah, based on [SilkSync](https://github.com/notrealryan/SilkSync) by notrealryan. CherrySync is a private, renamed and extended version of it.

## What it does

- **Slot to slot, never whole saves.** A sync copies ONE save slot into a slot you pick on the other side. The first empty
  slot is offered first; replacing a slot is always a deliberate pick, and whatever is replaced is backed up first.
  Your other slots are never touched.
- **Both games.** Hollow Knight and Silksong, each with its four slots. Press **B** on the Switch to change game.
- **Finds the PC by itself** on your local network.
- **Converts automatically** between the Switch save format and the Steam (PC) format, and checks every converted file
  by converting it back and comparing it with the original before anything is written.
- **Achievements both ways.** Achievements earned on the Switch are unlocked on Steam, and Steam's are added to the
  Switch save. None are ever removed.
- **Shows what is where.** All four slots on each side, with completion, exact play time, area, masks and currency.
  Each save is tagged with the slot that holds the same save on the other side ("= PC SLOT 3"), or "ONLY ON SWITCH" /
  "ONLY ON PC" when it has no copy there.
- **Backups before every change**, on both sides. Any backed-up slot can be put into any slot on the Switch or the PC.

## Screens

These are drawn on a PC from the real Switch code, with made-up saves (see "Looking at the screens without a Switch").

| Main screen | Picking the slot |
|---|---|
| ![Both sides, four slots each](docs/switch-home.png) | ![Into which slot](docs/switch-pick.png) |

![Backups screen](docs/switch-backups.png)

## Requirements

| Switch | PC |
|---|---|
| Custom firmware (e.g. Atmosphere) with the Homebrew Menu | Windows 10 or 11 |
| Hollow Knight and / or Silksong, played at least once | The same game on **Steam**, played at least once |
| Connected to the same network as the PC | Steam running (for achievements) |

Both devices must be on the **same local network**. A VPN on the PC can get in the way.

## Install

1. Build it (see below); the result is `release\CherrySync-x.y.z.zip`.
2. **Switch:** copy the `switch` folder from `Switch SD card` to the root of your SD card
   (you get `sd:/switch/CherrySync/CherrySync.nro`).
3. **PC:** put the `PC` folder anywhere you like and run `CherrySync.exe`. It is portable: its backups and its log
   stay in that folder.
   - When Windows asks, **allow CherrySync on your network**. It listens on port **47810** (TCP and UDP) for the Switch.
   - It lives in the system tray. Closing the window hides it; **Quit** ends it.
   - It does not start with Windows. Start it when you want to sync. (It used to offer that, but Windows Defender
     treats a start-up entry for an unsigned program as malware behaviour and quarantines the exe.)
   - **A sleeping PC is woken by the Switch.** After the two have talked once, the Switch app remembers the PC's
     network card. When the PC does not answer, it sends that card a wake-up signal (Wake-on-LAN) and waits up to
     30 seconds; press **B** to stop waiting. Nothing to set up in CherrySync, but the PC has to allow it: a wired
     network connection, "Wake on Magic Packet" turned on for the network card (Device Manager, the card, Advanced
     and Power Management), and usually Wake-on-LAN turned on in the PC's BIOS. It wakes a PC that is asleep with
     CherrySync still open; it does not start CherrySync on a PC that was shut down or restarted.

The Switch app and the PC app must be from the same build.

## Use

**Close the game on both sides before syncing** (on the Switch: Home, then X).

On the Switch, open **CherrySync** from the Homebrew Menu. It finds the PC and shows both sides, four slots each.

| Button | Does |
|---|---|
| **A** | Copy a Switch slot to the PC |
| **Y** | Copy a PC slot to the Switch |
| **B** | Change game (shown when both games have a save on the console) |
| **X** | Refresh / search for the PC again |
| **-** | Type the PC's address yourself (shown in the PC window) |
| **L** | Backups |
| **R** | Switch user (if several profiles have a save) |
| **+** | Exit |

After **A** or **Y** you pick which save to copy (when there is more than one), then the slot it goes into. The list
marks each slot EMPTY, SAME SAVE or REPLACE, and one last screen says exactly what will happen before anything is written.

After copying a save to the PC, if Steam asks about a **cloud conflict** when you start the game, choose the **local** save.

### Backups

A backup is made automatically before every sync, on the side that receives the save:

- **Switch:** `sd:/switch/CherrySync/backups/` (Hollow Knight's in `backups/Hollow Knight/`)
- **PC:** the `backups` folder next to `CherrySync.exe` (or `%LOCALAPPDATA%\CherrySync\backups` if that folder isn't writable)

The newest 30 are kept for each game on each side. Each row is one saved slot, and says where that save is now
("Now in Switch slot 1 and PC slot 3"). To use one:

- **On the Switch:** press **L**, pick a row, then **A** (put it on the Switch) or **Y** (put it on the PC), and pick the slot.
- **On the PC:** click **Backups**, pick a row and the slot it goes into, then **Put on this PC**.

**Delete all backups** asks first; on the PC they go to the Recycle Bin, on the Switch they are deleted for good.

## Achievements: please read

Steam achievements are unlocked through **Steam Achievement Manager**'s library (`SAM.API.dll`), the same way the SAM tool does it.
It only ever unlocks achievements that your Switch save has already earned, and it never removes any.
Changing achievements on your Steam account this way is **at your own risk**.

## Troubleshooting

- **"PC not found":** make sure CherrySync is running on the PC, both are on the same network, and Windows Firewall
  allows CherrySync (Windows Security, Firewall, Allow an app). Turn off a VPN on the PC, or press **-** on the Switch
  and type the address shown in the PC window.
- **The PC stays asleep:** the Switch only knows which PC to wake after one sync with this version of both apps.
  Check the PC's side as described under Install, and that the PC is on a cable, not Wi-Fi.
- **"Close the game first":** the save is only complete once the game is closed.
- **"SilkSync on the Switch is an older version":** the Switch has the original SilkSync, which replaced whole saves.
  Put the matching `CherrySync.nro` on the SD card.
- **Achievements skipped:** Steam must be running and signed in to the account that owns the game.
- Something went wrong? The save that was replaced is in the backups (see above). The PC log is `cherrysync.log`
  next to `CherrySync.exe`.

## How it works

- The Switch app (C, libnx) reads the game's save, keeps backups on the SD card, and talks to the PC over TCP/UDP port 47810.
  It finds the PC with a broadcast, falling back to the last address used and then a scan of the local network.
  The PC's reply includes the hardware address of the network card the Switch reached; the Switch keeps it next to
  the PC's address and broadcasts a Wake-on-LAN magic packet (UDP port 9) to it when the PC does not answer.
- The PC app (C#, .NET Framework 4) converts between formats: Switch saves are plain JSON, Steam saves are the same JSON
  encrypted with the games' fixed save key (the same one every Hollow Knight save editor uses). A copy into another slot
  gets that slot's number written into the save; every other byte stays as it was.
- Every request names the game and, when a save moves, the slot it comes from and the slot it goes into.
- Nothing leaves your local network. There are no accounts, servers, telemetry or API keys. There is also no pairing:
  any device on your network that speaks the protocol can ask the PC app to sync, so run it on a network you trust.

## Building from source

Requirements: Windows, and for the Switch app [devkitPro](https://devkitpro.org/wiki/Getting_Started) with `switch-dev`.

```powershell
.\build.ps1               # art, PC app, Switch app, and release\CherrySync-x.y.z.zip
.\build.ps1 -SkipSwitch   # PC app only
.\build.ps1 -SkipRelease  # build, but leave the release folder and zip alone
```

The repository folder must not contain spaces (devkitPro's `make` can't handle them).
All images and the Switch font sheets are generated from code by `art/make_art.cs`.

| Folder | What |
|---|---|
| `switch/` | Switch homebrew app (`source/main.c`, `source/gfx.c`) |
| `switch/preview/` | Draws the Switch screens into pictures on a PC |
| `pc/` | PC companion app (`CherrySync.cs`) |
| `art/` | Logo / background / font-sheet generator and the area tables |
| `assets/fonts/` | Fonts (SIL Open Font License) |
| `docs/HANDOVER.md` | Where the work stands and why things are the way they are |

### Looking at the screens without a Switch

- **Switch:** `sh switch/preview/preview.sh` (Linux or WSL, needs gcc; run `.\build.ps1` once first). It compiles the real
  `main.c` and `gfx.c` against a stand-in for the console's library and writes pictures of the screens, with made-up saves,
  to `switch/preview/out`.
- **PC:** `CherrySync.exe --test-shot out.png` saves a picture of the main window (`... out.png backups` for the Backups window).

## Credits

- [SilkSync](https://github.com/notrealryan/SilkSync) by notrealryan (MIT), which CherrySync is built on
- [Steam Achievement Manager](https://github.com/gibbed/SteamAchievementManager) by gibbed (zlib license): `SAM.API.dll`
- [libnx](https://github.com/switchbrew/libnx) and [devkitPro](https://devkitpro.org)
- Fonts: [Noto Sans](https://github.com/notofonts/latin-greek-cyrillic) (SIL OFL 1.1)
- [silkedit](https://github.com/akhoury6/silkedit), used as a reference for which Silksong scenes belong to which area

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## AI disclosure

CherrySync, like SilkSync before it, was built with AI assistance: it was developed together with **Claude** (Anthropic's AI
assistant), and tested on a real modded Switch and the Steam version of Hollow Knight.

## License

[MIT](LICENSE). Copyright (c) 2026 springah, based on SilkSync by notrealryan (copyright (c) 2026 notrealryan).
