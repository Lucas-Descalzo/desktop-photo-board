# Desktop Photo Board

**Stick photos on your Windows desktop — like a corkboard, on the monitor you choose.**

Copy an image, click the desktop, press **Ctrl+V**: it appears right there, borderless, behind all your windows.
Drag it, resize it, stack as many as you like. Your layout is saved and comes back every time you plug the monitor in.

- 🪶 **Tiny:** a ~60 KB executable, ~35 MB of RAM, 0 % CPU when idle. Nothing to install (uses the .NET Framework 4.8 built into Windows).
- 🔒 **100 % local:** no accounts, no network, no telemetry.
- 🖼️ **Wallpaper untouched:** images are separate windows, not a modified wallpaper.
- 🖥️ **Multi-monitor aware:** built for a laptop + external monitor. The images live only on the monitor you pick, hide when it's unplugged and come back when it's reconnected.

> Interface language: Spanish (for now). · [Leer en español](README.es.md)

## Download

1. Grab the latest `DesktopPhotoBoard-vX.Y.Z.zip` from [Releases](../../releases).
2. Unzip it into a folder of your choice and run `DesktopPhotoBoard.exe`. An icon appears in the system tray.
3. Optional: tray icon → **Iniciar con Windows** (start with Windows). It starts the app when you sign in and adds a small scheduled task that reopens it every 15 minutes if it was ever closed (if it's already running, the extra copy exits instantly). Both are per-user and need no admin rights.

> **SmartScreen warning:** the executable isn't code-signed, so the first time Windows may show *"Windows protected your PC"*. Click **More info → Run anyway**. The release zip is built from this repository's source by [GitHub Actions](.github/workflows/build.yml).

Requires Windows 10 or 11.

## Usage

| Action | How |
|---|---|
| **Add (paste)** | Copy an image (browser, Snipping Tool, screenshot) **or an image file** in File Explorer → click an empty spot of the desktop on the chosen monitor → **Ctrl+V**. It appears under the mouse pointer. |
| **Add (files)** | Drop image files onto an existing photo, or tray icon → **Agregar imágenes…** |
| **Move** | Drag the photo |
| **Resize** | Drag a corner (invisible handles; the cursor changes) or use the **mouse wheel** over the photo. The aspect ratio is always kept. |
| **Photo menu** | Right-click a photo: bring to front · send to back · reset size (100 %) · **lock** · delete |

Tray icon menu: paste image · add images · choose **monitor** · start with Windows · open data folder · exit.

### Ctrl+V without getting in the way

On the desktop, Ctrl+V normally belongs to File Explorer (it pastes files). Desktop Photo Board takes it **only** when all of these are true:

- the desktop is the active window (the keyboard hook exists only while the desktop has focus; with any other app in front there is no hook installed at all),
- the mouse pointer is on the chosen monitor,
- you are not renaming a desktop icon,
- the clipboard holds an image or an image file.

Otherwise the key goes to Explorer as usual. To paste an image *file* onto the desktop as a file, use right-click → Paste.

## Where your data lives

Everything is stored in `%LOCALAPPDATA%\DesktopPhotoBoard\`:

| File | Content |
|---|---|
| `board.json` | chosen monitor + every photo: file, position, size, stacking order, lock |
| `board.json.bak` | previous version (automatic backup) |
| `images\` | copies of your photos, so deleting the originals doesn't break the board |
| `app.log` | diagnostic log (capped at ~1 MB) |

Positions are stored as **fractions of the monitor**, so the layout survives resolution changes. Saving is atomic: a crash or power cut can't corrupt it. To uninstall, untick *Start with Windows* (this also removes the scheduled task), exit, and delete the program folder and the data folder.

## How it works

The desktop stack in Windows looks like this:

```
Normal application windows
──────────────────────────────────  ← photos live here
Progman  (the desktop, always at the bottom)
  ├─ SHELLDLL_DefView  → desktop icons
  └─ WorkerW           → wallpaper
```

Every photo is its own small borderless **layered window** (per-pixel alpha), **owned by the desktop window**. Windows always keeps an owned window above its owner, and the desktop is the bottom-most window, so the photos sit just above the wallpaper and below every application. They also stay visible after *Win+D*. Because the photos are real windows, they get mouse input natively, with no global mouse hooks.

Many live-wallpaper tools embed into the `WorkerW` window instead. That relies on an undocumented message, changed in Windows 11 24H2, and lets the icon layer steal all mouse input. This project uses only documented Win32 APIs. The one assumption is the `Progman` class name, which hasn't changed since Windows 95.

Monitors are identified by their **EDID** (manufacturer + model) and device path through the Display Configuration API, not by the volatile `\\.\DISPLAYn` number. The laptop panel is recognized automatically because Windows reports it as an *internal* connection.

More detail (in Spanish): [docs/DISENO.md](docs/DISENO.md).

## Build from source

No SDK needed: the script uses the C# compiler that ships with Windows.

```powershell
.\build.ps1                     # → bin\DesktopPhotoBoard.exe
.\bin\DesktopPhotoBoard.exe --list   # list detected monitors
```

> **Developer gotcha:** if you launch the app from a terminal embedded in a packaged (MSIX) app, Windows may redirect its `%LOCALAPPDATA%` writes into that app's private package folder. The app then sees a different data folder than when Windows starts it, and its lifetime is tied to that app. Launch it from File Explorer or let *Start with Windows* run it.

Command-line options: `--monitor <EDID id | name | DISPLAYn>` forces a monitor. `--data <folder>` uses another data folder, which is handy for testing. Any image paths you pass are added at startup.

## Limitations

- Photos cover any desktop icons underneath them, like a real sticker.
- Dropping files onto the *empty* desktop isn't possible (Explorer owns that drop). Paste them, drop them onto another photo, or use the tray menu.
- Animated GIFs show their first frame.
- One board, on one monitor.

## License

[MIT](LICENSE)
