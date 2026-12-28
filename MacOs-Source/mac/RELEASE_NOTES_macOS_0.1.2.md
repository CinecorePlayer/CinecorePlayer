# Cinecore Player Beta 1.2 for macOS (0.1.2)

A big update to Beta 1.1 for **Apple Silicon**: madVR and MPC Video Renderer now run on **CineMT**, Cinecore's own Direct3D engine for Metal, with a far smaller Windows engine; 3D works with every engine; Blu-rays have their menus; the music mini player is new and Automix is smarter.

Release date: 28 December 2026.

## Install

Download `CinecorePlayer2026-Mac-0.1.2-arm64.dmg` below, open it and drag **CinecorePlayer2026** onto *Applications*. If an earlier beta is already installed, the built-in updater uses the `.zip` next to the `.dmg`. At first launch the app updates the madVR and MPC Video Renderer engine by itself.

> [!IMPORTANT]
> Apple Silicon Mac (M1 or later) with **macOS 15 or later**. The app also opens on macOS 13 and 14, but it has not been tested there and madVR and MPC Video Renderer are not available: movies play with mpv. The app is not notarized by Apple: open it with right-click › *Open* the first time, or allow it in *System Settings › Privacy & Security*.

## New

### CineMT and a smaller engine

- **[CineMT](https://github.com/CinecorePlayer/CineMT)** replaces the previous graphics engine for madVR and MPC Video Renderer. madVR *Ultra* now needs **about half the GPU power** (table below).
- **Wine now comes inside the app**, reduced to the parts the player needs. The first launch downloads about 55 MB instead of 1.4 GB, and the engine takes about 0.6 GB on disk instead of 1.6 GB.
- **Faster engine setup**: creating the Windows environment no longer waits several minutes for nothing.

| 4K film, 24 fps, madVR *Ultra* | Previous engine | CineMT | GPU power |
|---|---|---|---|
| HDR, full screen | 9.0 W | **4.1 W** | **−54%** |
| HDR, window | 9.6 W | **5.3 W** | **−45%** |
| SDR, window | 8.1 W | **3.8 W** | **−53%** |

GPU power only, average of two runs each on a MacBook Air M4 at full power, same settings, no dropped frames with either engine. CPU use was also about 30–50% lower.

**In Low Power Mode** on the same Mac, full screen at 24 fps, madVR *Medium* on 4K HDR, madVR *High* on 4K SDR and MPC Video Renderer *High* on 4K HDR play with no dropped frames. madVR *High* and *Ultra* are still too heavy for 4K HDR: if *Automatic* picks *High* and the film stutters, choose *Medium*.

### 3D and image size

- **3D works with madVR too**, as with MPC Video Renderer and mpv: both eyes for a 3D TV or projector, or one eye in 2D.
- **Full-SBS and Full-TAB files** get the right shape by themselves instead of a thin strip. It can be turned off.
- MPC Video Renderer no longer crashes with 3D and cropped films.
- **Constant image height** and the IMAX expansion checked again and repaired.

### Discs

- **Blu-ray menus** (HDMV): buttons with keyboard, mouse and phone remote, main and pop-up menu, chapters, back to the menu at the end of the film.
- **Protected Blu-rays** also open with MakeMKV installed, with all three engines.
- **DVD**: going back near the end of the disc, or in a short title, no longer freezes the picture.

### Music

- **New mini player**: artwork, controls and queue on real glass. It can be resized, remembers size and position, and opens from full screen too.
- **Automix** never cuts when a tempo mix isn't safe (clashing vocals, distant keys): it loops the outgoing track (or the intro of the incoming one), uses a short soft overlap, or crossfades.
- **Half and double tempo** (140 and 70 BPM) are mixed in time, in Automix and in the manual mix.
- The incoming track's **level** is matched and then eased back to its own.
- **Sort the queue for mixing** looks for the best order across the whole queue.
- **Manual mix**: Auto shows the real Automix plan, every control explains what the current choice does, keys are given in words, the loop is drawn on the waveforms, and there are **undo and redo**.

### Movies, photos and files

- **YouTube**: videos that failed to open or played without sound now open properly.
- **Subtitles**: Chinese and Japanese characters no longer appear as empty boxes with mpv.
- **Files opened from the Finder**: whatever is open (settings, photo editor, manual mix, mini player), the new file closes it properly and gets its own controls.
- **Movie names**: file names are cleaned better, with a TMDb safety net when the name is uncertain.
- **Photos opened from the Finder** come with the other photos in the same folder, starting from the chosen one.
- **HDR/SDR analysis**: when the film ends with the analysis open, it stays on the last frame.
- No more truncated names in the top bar.

## Notes

- madVR, MPC Video Renderer, LAV Filters and XySubFilter are still downloaded from their authors' sites.
- madVR settings changed by hand return to Cinecore's defaults when the engine is updated.
- Blu-ray menus written in Java (BD-J) are not supported: those discs start straight on the film. Menus, AACS and UHD were checked with test discs, not with commercial ones.
- Some YouTube videos start after a wait as long as the advert YouTube would have shown.
- Licences and Wine patches are in the app, in `Contents/Resources/Licenses`.

## SHA-256

| File | SHA-256 |
|---|---|
| `CinecorePlayer2026-Mac-0.1.2-arm64.dmg` | `3665e925012dc012f3a51f430620da28f1ca22578d98ee48bbffbc96930e604f` |
| `CinecorePlayer-Mac-0.1.2-arm64.zip` | `8ce1c2774b28bbb65351e9218f78cf2f0bde908636bf06e9c968603bdde54303` |
