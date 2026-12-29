<p align="center"><img src="docs/logo.png" width="180" alt="CherrySync logo"></p>

# CherrySync

Copy your Hollow Knight and Hollow Knight: Silksong saves between a modded Nintendo Switch and the Steam version on
your PC, over Wi-Fi, in either direction, achievements included.

By springah, based on [SilkSync](https://github.com/notrealryan/SilkSync) by notrealryan. CherrySync adds Hollow Knight,
slot-to-slot copying and a new look.

> **Unofficial fan project.** Not affiliated with or endorsed by Team Cherry, Nintendo or Valve.
> Hollow Knight and Hollow Knight: Silksong are trademarks of Team Cherry. You need your own copy of the game on both platforms.

| Main screen | Picking the slot |
|---|---|
| ![Both sides, four slots each](docs/switch-home.png) | ![Into which slot](docs/switch-pick.png) |

The pictures are drawn on a PC from the Switch app's own code, with made-up saves.

## What it does

- **One slot at a time.** A sync copies one save slot into a slot you pick on the other side. Empty slots are offered
  first, anything that is replaced is backed up first, and your other slots are never touched.
- **Both games**, four slots each. Press **B** on the Switch to change game.
- **Achievements both ways.** Switch achievements are unlocked on Steam and Steam's are added to the Switch save.
  None are removed.
- **Shows what is where:** completion, play time, area and stats for every slot, and which slot on the other side
  holds the same save.
- **Finds the PC by itself**, and wakes it if it is asleep (version 0.3 and later).
- **Backups on both sides** before every change. Any backed-up slot can be put into any slot.

**Status:** used on a real Switch and PC with Hollow Knight. Silksong saves have not been tested since the change to
slot-to-slot copying.

## You need

| Switch | PC |
|---|---|
| Custom firmware (such as Atmosphere) with the Homebrew Menu | Windows 10 or 11 |
| Hollow Knight or Silksong, played at least once | The same game on Steam, played at least once |
| The same local network as the PC | Steam running, for achievements |

## Install

Download the zip from the [latest release](https://github.com/springah/CherrySync/releases/latest).

1. **Switch:** copy the `switch` folder inside `Switch SD card` to the root of your SD card.
2. **PC:** put the `PC` folder anywhere and run `CherrySync.exe`. Allow it on your network when Windows asks
   (port 47810). It sits in the system tray; **Quit** ends it. It is portable: backups and the log stay in that folder.

The Switch app and the PC app must be from the same release.

## Use

Close the game on both sides first (on the Switch: Home, then X). Then open **CherrySync** from the Homebrew Menu.

| Button | Does |
|---|---|
| **A** | Copy a Switch slot to the PC |
| **Y** | Copy a PC slot to the Switch |
| **B** | Change game |
| **X** | Refresh, or search for the PC again |
| **-** | Type the PC's address yourself (it is shown in the PC window) |
| **L** | Backups |
| **R** | Switch user |
| **+** | Exit |

After **A** or **Y** you pick the save and the slot it goes into. One last screen says exactly what will happen before
anything is written. If Steam asks about a cloud conflict afterwards, choose the **local** save.

**Backups** are made before every sync on the side that receives the save: `sd:/switch/CherrySync/backups/` on the
Switch, the `backups` folder next to `CherrySync.exe` on the PC. The newest 30 per game are kept. To put one back,
press **L** on the Switch or click **Backups** on the PC.

**Waking the PC:** once the two have synced, the Switch remembers the PC and sends it a wake-up signal (Wake-on-LAN)
when it does not answer. The PC must be on a network cable with "Wake on Magic Packet" turned on for its network card,
and CherrySync must still be open on it: it wakes a sleeping PC, not one that was shut down.

## Good to know

- **Achievements are at your own risk.** They are unlocked through the library of
  [Steam Achievement Manager](https://github.com/gibbed/SteamAchievementManager). Only achievements your Switch save
  already has are unlocked.
- **No pairing.** Nothing leaves your local network, but any device on it that speaks the protocol can ask the PC app
  to sync. Run it on a network you trust.
- **"PC not found":** check that CherrySync is open on the PC, both are on the same network, and Windows Firewall
  allows it. A VPN on the PC can get in the way. Or press **-** and type the address.
- **Start with Windows** is a tick box in the PC window (version 0.4 and later). It puts a shortcut in your Startup folder,
  the same as making one by hand, and the app then starts in the tray. Untick it, or delete the shortcut, to stop.
- **Something went wrong?** The save that was replaced is in the backups. The PC log is `cherrysync.log` next to
  `CherrySync.exe`.

## Building

Windows, plus [devkitPro](https://devkitpro.org/wiki/Getting_Started) with `switch-dev` for the Switch app. The
repository folder must not contain spaces.

```powershell
.\build.ps1               # art, PC app, Switch app, and the release zip
.\build.ps1 -SkipSwitch   # PC app only
```

The Switch app is C with libnx (`switch/`), the PC app is one C# file for .NET Framework 4 (`pc/`), and every image is
drawn by code (`art/make_art.cs`). `sh switch/preview/preview.sh` draws the Switch screens on a PC without a console.
Developer notes are in [docs/HANDOVER.md](docs/HANDOVER.md).

## Credits

- [SilkSync](https://github.com/notrealryan/SilkSync) by notrealryan (MIT): the app CherrySync is built on
- [Steam Achievement Manager](https://github.com/gibbed/SteamAchievementManager) by gibbed (zlib license): `SAM.API.dll`
- [libnx](https://github.com/switchbrew/libnx) and [devkitPro](https://devkitpro.org)
- [Noto Sans](https://github.com/notofonts/latin-greek-cyrillic) (SIL Open Font License 1.1)
- [silkedit](https://github.com/akhoury6/silkedit): reference for which Silksong scenes belong to which area
- Hollow Knight and Hollow Knight: Silksong are by [Team Cherry](https://www.teamcherry.com.au)

Licence texts are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Built with AI assistance: developed together with Claude, Anthropic's AI assistant.

## License

[MIT](LICENSE). Copyright (c) 2026 springah, based on SilkSync by notrealryan (copyright (c) 2026 notrealryan).
