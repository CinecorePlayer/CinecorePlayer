# Cinecore Player Beta 1.3 for macOS (0.1.3) — Hotfix

**This is a hotfix** for Beta 1.2 on **Apple Silicon**: the *Automatic* madVR preset now adapts to your own Mac, and search covers the whole library.

Release date: 28 December 2026.

## Install

Download `CinecorePlayer2026-Mac-0.1.3-arm64.dmg` below, open it and drag **CinecorePlayer2026** onto *Applications*. If an earlier beta is already installed, the built-in updater uses the `.zip` next to the `.dmg`.

> [!IMPORTANT]
> Apple Silicon Mac (M1 or later) with **macOS 15 or later**. The app also opens on macOS 13 and 14, but it has not been tested there and madVR and MPC Video Renderer are not available: movies play with mpv. The app is not notarized by Apple: open it with right-click › *Open* the first time, or allow it in *System Settings › Privacy & Security*.

## Fixed

### Automatic preset (madVR)

- **Stutter in Low Power Mode with 4K HDR films**: *Automatic* chose the level for the window the film opened in, so it could pick *High* and drop frames in full screen. It now always chooses for the full screen and counts the extra work of HDR.
- **Calibrated on your Mac, not on ours**: a quarter-second GPU test before the first few films gives the starting point, instead of a guess from the chip name.
- **Learns from the films you watch**: it samples GPU use and dropped frames during playback, and moves the level up or down. After 30 minutes of samples over at least three films the calibration becomes final. Low Power Mode and full power are calibrated separately, and so are films that are scaled down and scaled up. The samples stay on your Mac.
- **Steps down by itself**: if the chosen level keeps dropping frames, *Automatic* moves to a lighter one and resumes from the same point. This also covers Macs that slow down when they get hot.

Checked on a MacBook Air M4, on a 2940 × 1912 screen, with no dropped frames in short test runs:

| Film | Low Power Mode | Full power |
|---|---|---|
| 4K HDR, 24 fps | *Medium* | *Ultra* |
| 4K SDR, 24 fps | *High* | *Ultra* |
| 1080p, 24 fps (low bitrate) | Lanczos | NGU Anti-Alias high |
| 4K, 60 fps | not tested | *High* |

### Search

- **Searches Movies, TV Series, Music and Videos together**, not just movies. In Photos, Favourites and Diary it filters the page you are on.
- **Finds directors, actors and folder names** too, besides title, artist, album, year and genre. Also in Spotlight.
- **Accents no longer matter**: "kieslowski" finds Kieślowski.
- **Jellyfin**: directors and actors are now read from the server. This was checked with a simulated server only.
- The *Also in: Music…* row was hidden under the top bar; it is now visible above the covers.

## Notes

- Other Mac models have not been tried: the calibration is there for them, and the `[preset] automatico: …` and `[calibrazione] …` log lines help if a level looks wrong.
- 4K at 60 fps is still too heavy for madVR in Low Power Mode: use mpv.
- Local films are found by director or actor once the app has downloaded their details.
- Everything else is as in [Beta 1.2](https://github.com/CinecorePlayer/CinecorePlayer/releases/tag/beta-v0.1.2-Avalonia-MacOs).

## SHA-256

| File | SHA-256 |
|---|---|
| `CinecorePlayer2026-Mac-0.1.3-arm64.dmg` | `7449b4936a5c982ef38a88bcca6ff64e963e416dfdb0f9dc547fd3c425732c54` |
| `CinecorePlayer-Mac-0.1.3-arm64.zip` | `e6f1ab724f18e2399bab48114bc986954e06eedadbcb94c57ea479d7c146ddba` |
