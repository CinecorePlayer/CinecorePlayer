# Cinecore Player Beta 1.2 for macOS (0.1.2)

An update to Beta 1.1 for **Apple Silicon**: a smarter Automix, a manual mix editor that explains every choice, cleaner movie names, and the latest fixes from the Windows version.

## Install

Download `CinecorePlayer2026-Mac-0.1.2-arm64.dmg` below, open it and drag **CinecorePlayer2026** onto *Applications*. If an earlier beta is already installed, the built-in updater uses the `.zip` next to the `.dmg`. The madVR and MPC Video Renderer engine is unchanged: if it is already installed, nothing is downloaded again.

> [!IMPORTANT]
> macOS 13 or later on an Apple Silicon Mac (M1 or later). The app is not notarized by Apple: open it with right-click › *Open* the first time, or allow it in *System Settings › Privacy & Security*.

## New

### Music

- **Automix** never cuts when a tempo mix isn't safe (clashing vocals, distant keys): it loops the outgoing track (or the intro of the incoming one), uses a short soft overlap, or crossfades.
- **Half and double tempo** (140 and 70 BPM) are mixed in time, in Automix and in the manual mix.
- The incoming track's **level** is matched and then eased back to its own; the headroom follows how loud the two tracks really sound together.
- The **filter curves** no longer leave the incoming track's bass missing until the end of the transition; more echo and reverb techniques.
- **Sort the queue for mixing** looks for the best order across the whole queue.
- **Manual mix**:
  - **Auto shows the real Automix plan**, and every control has a line underneath explaining what the current choice does (in Auto, what Automix actually chose);
  - every option in the drop-down menus has its own description;
  - keys of the two tracks in words ("same key", "mix well", "distant keys", "uncertain key");
  - the loop drawn on the waveforms, **undo and redo**, no more tooltips or blue;
  - the editor opens immediately; analysis and covers arrive as soon as they are ready.
- Albums: a folder with tracks by several artists no longer becomes the album name of untagged tracks.

### Movies, photos and analysis

- **Movie names**: file names are cleaned better (year, release tags, dotted titles), with a TMDb safety net when the name is uncertain. Videos opened from the Finder get their title and backdrop while loading.
- **Photos opened from the Finder** come with the other photos in the same folder, in name order, starting from the chosen one.
- **HDR/SDR analysis**: when the film ends with the analysis open, it stays on the last frame, play starts again from the beginning, and closing the analysis closes the film.
- madVR / MPC Video Renderer and web videos get more time to open before giving up.

## Notes

- The madVR / MPC Video Renderer engine (Wine, VideoHost) is unchanged in this update.

## SHA-256

| File | SHA-256 |
|---|---|
| `CinecorePlayer2026-Mac-0.1.2-arm64.dmg` | `e942b8edd2c3ddf74da26191e7dfe10530a69170b64aed3f9367d10ad13864fc` |
| `CinecorePlayer-Mac-0.1.2-arm64.zip` | `9a66c8104501bd17263d29737081957902d956476e6f32e2559fa68ddb3451c2` |
