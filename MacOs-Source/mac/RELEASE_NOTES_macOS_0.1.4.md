# Cinecore Player Beta 1.4 for macOS (0.1.4)

Brings the news of Cinecore Player for Windows 4.3 to **Apple Silicon** Macs.

## Install

Download `CinecorePlayer2026-Mac-0.1.4-arm64.dmg` below, open it and drag **CinecorePlayer2026** onto *Applications*. If an earlier beta is already installed, the built-in updater uses the `.zip` next to the `.dmg`.

> [!IMPORTANT]
> Apple Silicon Mac (M1 or later) with **macOS 15 or later**. The app also opens on macOS 13 and 14, but it has not been tested there and madVR and MPC Video Renderer are not available: movies play with mpv. The app is not notarized by Apple: open it with right-click › *Open* the first time, or allow it in *System Settings › Privacy & Security*.

## New

- **Picture in Picture** (⌘P or the Video menu), with mpv, madVR and MPC Video Renderer, with an animated transition.
- **Mini player** for music with a new horizontal layout and an animated transition.
- **Info panel** redone: Video, Audio, Renderer and File tabs, a bitrate graph and much more accurate live bitrate.
- **Watch together**: watch the same film with a friend, with an invitation code. Not yet tried between two homes.
- **Audio enhancement** for music: dialogue, night mode, bass and brilliance.
- **Photos**: new viewer and editor, drawing tools, histogram; selection with ⌘-click and ⇧-click.
- **Manual mix** and **audio synchroniser** redesigned.
- **HDR/SDR analysis** with RGB channels and simpler charts.
- The audio track you pick is remembered for each film.
- **Lyrics in time with the music, no manual setup:** one click in *Settings › Updates* (or from the notice shown on the first song whose lyrics have no timing) downloads Python, faster-whisper and the speech model, about 600 MB, once.

## Fixed and changed

- Automix rules updated to those of Windows 4.3 (tracks are analysed again).
- Only artists that exist are listed in the music library.
- Remote control: redesigned settings, equalizer graph and play queue.
- A large delay on an external audio track now works with madVR and MPC Video Renderer too.
- With madVR, moving the window to another display no longer makes the film jump ahead.
- Light theme: fixed unreadable buttons in the photo editor and text in the audio synchroniser.

## SHA-256

| File | SHA-256 |
|---|---|
| `CinecorePlayer2026-Mac-0.1.4-arm64.dmg` | `d2c973028786cc64b77f5b798e68726e66a93eac1e640c35287b5b2f7f4e63ee` |
| `CinecorePlayer-Mac-0.1.4-arm64.zip` | `0be455fe7b8664bd4f3bb9d10abaa74bf36b537454c84f8cf87358e624951149` |
