# Pandora Mini

A small, see-through Pandora player for Windows 11, in the spirit of Hermes on the Mac.
It's about the size of Apple Music's mini-player, sits in the notification area, and stays signed in.

<p>
  <img src="docs/player.png" width="380" alt="Player">
  &nbsp;
  <img src="docs/history.png" width="380" alt="Player with Recently played open">
</p>

<sub>Layout renders with placeholder album art. On screen the background is Windows 11 frosted glass.</sub>

## Features

**Player**
- 380×124 window: frosted-glass (acrylic) background, rounded corners, dark mode
- Station name, album art, song title, artist and album, progress with elapsed and remaining time
- 👎 thumbs down (skips) · ↻ start the song over · ⏯ play/pause · ⏭ next · 👍 thumbs up (turns blue when liked)

**Recently played** (🕘)
- Last 20 songs with album art; liked songs are marked
- Opens below the player, or above it when the player is near the bottom of the screen
- Click a song to play it again; when it ends the station carries on
- Right-click a song: Play again, Thumbs up, Thumbs down, Open on Pandora
- Replays reuse the song's Pandora link, which expires after a while, so older songs may not replay

**Stations and settings**
- Click the album art for your stations (or ⋯ → Stations)
- ⋯ menu: I'm tired of this song, Keep on top, Play when the app starts, Start with Windows, Sign out, Quit
- 📌 on hover keeps the player on top of other windows

**Stays out of the way**
- Signs in again by itself when Pandora's session expires; the password is kept in Windows Credential Manager
- Windows media overlay, lock screen controls, and keyboard media keys (play/pause, next)
- Notification-area icon: left click shows or hides the player, right click for play/next/quit
- The ✕ hides the player and the music keeps playing; Quit is in the ⋯ menu and the tray menu
- Remembers its position, volume, last station and settings
- Only one copy runs; starting it again brings the player back

**Mouse and keyboard**

| Action | How |
|---|---|
| Move | drag anywhere |
| Volume | mouse wheel, or ↑ / ↓ |
| Play / pause | Space or the media key |
| Next song | → or the media key |
| Hide | Esc or ✕ |

## Limits
- Stations only. Pandora's on-demand features (search any song, playlists, My Collection) aren't in this API.
- Uses Pandora's unofficial JSON API (the same one pianobar, pydora and Hermes use), so Pandora could change it.

## Install
`publish\PandoraMini.exe` is portable: no installer, no admin rights. It needs the
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (already present wherever the .NET 10 SDK is).
Settings and a small log live in `%APPDATA%\PandoraMini`.

## Build
Requires the .NET 10 SDK on Windows 10 2004 or later (the frosted background needs Windows 11 22H2+).

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

If the player is running, quit it first (⋯ → Quit), or the exe can't be replaced.

### Project layout
| Path | What |
|---|---|
| `src/Pandora/PandoraClient.cs` | Pandora JSON API: login, stations, playlists, feedback; auto re-login |
| `src/PlayerService.cs` | Playback queue, history, replay, Windows media controls |
| `src/MainWindow.xaml(.cs)` | The player, Recently played and sign-in views |
| `src/TrayIcon.cs` | Notification-area icon |
| `src/Support.cs` | Settings, log, Credential Manager, Start with Windows, acrylic backdrop |
| `tools/make-icon.ps1` | Regenerates `assets/app.ico` |

### Developer switches
- `--selftest` checks the API handshake with a fake login; the log should say code 1002.
- `--preview --snapshot <file.png> [--history] [--login] [--hover]` renders a layout to a PNG with placeholder data
  (used for the pictures above).

## License
[MIT](LICENSE). Not affiliated with or endorsed by Pandora Media.
