# Pandora Mini

A small, see-through Pandora player for Windows 11, in the spirit of Hermes on the Mac.
It's about the size of Apple Music's mini-player and stays signed in.

![layout](docs/player.png)

## Features
- 380×124 window with a Windows 11 acrylic (frosted glass) background, rounded corners, dark mode
- Station name, album art, title, artist and album, progress bar, 👎 / ↻ replay / ⏯ / ⏭ / 👍
- 🕘 Recently played (last 20 songs): click one to play it again, right-click to rate it or open it on Pandora.
  Replays reuse the song's Pandora link, which expires after a while, so older songs may not replay
- Click the album art (or ⋯ → Stations) to switch stations
- ⋯ menu: I'm tired of this song, Keep on top, Play when the app starts, Start with Windows, Sign out, Quit
- Signs in again by itself when Pandora's session expires; the password is saved in Windows Credential Manager
- Windows media overlay, lock screen controls and keyboard media keys (play/pause, next)
- Notification-area icon: left click shows or hides the player, right click for play/next/quit.
  The ✕ on the player hides it; music keeps playing
- Drag anywhere to move it. Mouse wheel or ↑/↓ changes volume, Space plays or pauses, → skips, Esc hides

## Limits
- Stations only. Pandora's on-demand features (search any song, playlists, My Collection) aren't in this API.
- Uses Pandora's unofficial JSON API (the same one pianobar, pydora and Hermes use), so Pandora could change it.

## Build
Requires the .NET 10 SDK on Windows 10 2004 or later (acrylic needs Windows 11 22H2+).

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

`publish\PandoraMini.exe` is portable: no install, no admin. It needs the .NET 10 Desktop Runtime.
Settings and a small log live in `%APPDATA%\PandoraMini`.

Developer switches: `--selftest` (checks the API handshake with a fake login; the log should say code 1002),
`--preview --snapshot <file.png> [--login] [--hover]` (renders the layout to a PNG).

`tools\make-icon.ps1` regenerates `assets\app.ico`.
