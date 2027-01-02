<p align="center">
  <img src="Screenshots/banner.jpg" alt="Cinecore Player">
</p>

<h1 align="center">Your films, your music, your screen.</h1>

<p align="center">
  <b>A free home-cinema player for Windows and macOS.</b><br>
  madVR, MPC Video Renderer or mpv · a TMDb library · Jellyfin, Emby and DLNA/Plex · a bit-perfect music engine with Automix · your phone as the remote
</p>

<p align="center">
  <a href="https://github.com/CinecorePlayer/CinecorePlayer/releases/tag/beta-v0.4.3-Avalonia-Windows"><img src="https://img.shields.io/badge/Windows-Beta%204.3%20(0.4.3)-0078D6?style=for-the-badge&logo=windows&logoColor=white" alt="Windows Beta 4.3"></a>
  <a href="https://github.com/CinecorePlayer/CinecorePlayer/releases/tag/beta-v0.1.4-Avalonia-MacOs"><img src="https://img.shields.io/badge/macOS-Beta%201.4%20(0.1.4)-000000?style=for-the-badge&logo=apple&logoColor=white" alt="macOS Beta 1.4"></a>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-blue.svg" alt="License: PolyForm Noncommercial 1.0.0"></a>
  <a href="#-known-limitations"><img src="https://img.shields.io/badge/status-beta-orange" alt="Status: beta"></a>
  <a href="#-system-integration"><img src="https://img.shields.io/badge/languages-English%20%7C%20Italian%20%7C%20Spanish-4C9EEB" alt="Languages"></a>
  <a href="https://github.com/CinecorePlayer/CinecorePlayer/releases"><img src="https://img.shields.io/github/downloads-pre/CinecorePlayer/CinecorePlayer/total.svg" alt="Downloads"></a>
  <a href="https://github.com/CinecorePlayer/CinecorePlayer"><img src="https://img.shields.io/github/stars/CinecorePlayer/CinecorePlayer?style=flat&logo=github" alt="Stars"></a>
</p>

<p align="center">
  <img src="Screenshots/home.webp" alt="Home: rotating hero, Continue watching and Recently added">
</p>

| 🎥 **Reference picture** | 🎵 **A real music engine** | 🛋️ **Made for the sofa** |
|---|---|---|
| Pick madVR, MPC Video Renderer or mpv per film. Presets tune themselves to your GPU. Refresh rate, HDR and 3D are handled for you. | Exclusive or bit-perfect output, EQ, gapless, and an Automix that mixes on the beat, in key and without cutting voices. | Full-screen Spotlight, DVD menus, room lights that dim, and a phone remote with nothing to install. |

**Free. No ads, no account, no telemetry.** Built in C# / .NET 9 with one Avalonia interface on both systems. Source-available, non-commercial ([license](#-license)).

> **Status: beta.** Everything below works in everyday use, but it needs more testing on other GPUs, displays, audio devices and networks, and parts of the interface may still change.

### 🆕 New on Windows: Beta 4.3 (hotfix)

- **Lyrics in time with the music** with one click: no Python setup by hand (about 600 MB, downloaded only if you ask).
- **Info panel** redesigned: shorter, with tabs and the video bitrate of the last two minutes. Video and audio bitrates are now read without gaps, so they no longer jump.
- **Live HDR/SDR analysis** keeps 24 measurements per second on the test PC, with values that stay in place and a colour diagram for the whole film.
- **madVR *Automatic* preset** now measures your own graphics card and adjusts from the films you watch.

Also new in Beta 4.2:

- **Blu-ray menus** (HDMV), and protected Blu-rays through MakeMKV or your own `KEYDB.cfg` (experimental).
- **Video Picture in Picture** with every engine.
- **Audio sync** redesigned: two waves that move with the film, or an automatic search that handles different speeds and cuts.
- **RGB channels** in the HDR/SDR analysis, live and over the whole film.
- **Phone remote:** new queue, *Resume* in the library and live charts of the computer status.
- **Photos:** new viewer and editor, with 12 drawing tools; `.heic` and `.tif` files.
- **Watch together** (experimental): the same film in sync in two homes.

### 🆕 New on the Mac: Beta 1.4

- The news of Windows Beta 4.3: redesigned **Info panel** with bitrate graph, **audio enhancement** for music, new **photo** viewer and editor, new **manual mix** and **audio synchroniser**, RGB channels in the HDR/SDR analysis.
- **Video Picture in Picture** with every engine, and a new horizontal music **mini player**, both animated.
- **Watch together** (experimental): the same film in sync in two homes.
- **Lyrics in time with the music** with one click: no Python setup by hand.
- With madVR, moving the window to another display no longer makes the film jump ahead.

Also new in Beta 1.2 and hotfix 1.3:

- **Beta 1.3 hotfix:** the *Automatic* madVR preset calibrates itself on your Mac and no longer picks a level that stutters in Low Power Mode; search covers Movies, TV Series, Music and Videos, including directors and actors.
- **[CineMT](https://github.com/CinecorePlayer/CineMT)**, Cinecore's own Direct3D engine for Metal, now runs madVR and MPC Video Renderer, and madVR *Ultra* needs **about half the GPU power** (table below).
- **A far smaller Windows engine:** about 55 MB to download instead of 1.4 GB, about 0.6 GB on disk instead of 1.6 GB.
- **3D with every engine, madVR included:** both eyes for a 3D TV or projector, or one eye in 2D. Full-SBS and Full-TAB files get the right shape by themselves.
- **Blu-ray menus** (HDMV), like on a disc player.
- **A new music mini player** on real glass, and a smarter **Automix** with an editor that explains every choice.

#### ⚡ CineMT vs the previous engine

| 4K film, 24 fps, madVR *Ultra* | Previous engine | CineMT | GPU power |
|---|---|---|---|
| HDR, full screen | 9.0 W | **4.1 W** | **−54%** |
| HDR, window | 9.6 W | **5.3 W** | **−45%** |
| SDR, window | 8.1 W | **3.8 W** | **−53%** |

<sub>GPU power only, average of two runs each on a MacBook Air M4 at full power, same settings, no dropped frames with either engine. CPU use was also about 30–50% lower.</sub>

**In Low Power Mode** on the same Mac, full screen, these play with no dropped frames: madVR *Medium* on 4K HDR, madVR *High* on 4K SDR, and MPC Video Renderer *High* on 4K HDR, all at 24 fps. Heavier settings still drop frames: see [Known limitations](#-known-limitations).

---

## Contents

- [Download](#-download)
- [Requirements](#-requirements)
- [Features](#-features)
  - [Video](#-video) · [Audio & subtitles](#-audio--subtitles) · [Music](#-music) · [Library & network](#-library--network) · [Remote & home cinema](#-remote--home-cinema) · [Photos](#-photos) · [System integration](#-system-integration) · [On the Mac](#-on-the-mac)
- [Windows vs macOS](#-windows-vs-macos)
- [Known limitations](#-known-limitations)
- [Privacy & keys](#-privacy--keys)
- [How it works](#-how-it-works)
- [Building from source](#-building-from-source)
- [Bug reports](#-bug-reports--feedback)
- [Security](#-security)
- [License](#-license)

---

## 📥 Download

All builds are on the [Releases page](https://github.com/CinecorePlayer/CinecorePlayer/releases).

### Windows — Beta 4.3 (0.4.3)

Download `CinecorePlayer2026-Beta4.3-Windows-Setup.exe` from the release tagged `beta-v0.4.3-Avalonia-Windows` and run it. What's new is in the release notes.

- Includes the .NET runtime, libmpv, FFmpeg, yt-dlp, madVR, MPC Video Renderer, XySubFilter, libaacs and Rubber Band: nothing else to install first.
- Optional components, selectable one by one: LAV Filters, MPC Audio Decoder, MPC Audio Renderer (with their original installers).
- Installs over a previous version; uninstalling also unregisters the filters.
- Administrator approval is needed for Program Files and filter registration. Some bundled third-party installers are unsigned.
- Updates itself from GitHub, verifying the SHA-256 before installing (Beta 3 and later; older betas need one manual install).

### macOS — Beta 1.4 (0.1.4)

Download `CinecorePlayer2026-Mac-0.1.4-arm64.dmg` from the release tagged `beta-v0.1.4-Avalonia-MacOs` and move **Cinecore Player** to *Applications*. What's new is in the release notes. Each file has its SHA-256 in the release notes and in a `.sha256` file next to it; `CinecorePlayer-Mac-0.1.4-arm64.zip` is the same app, used by the built-in updater.

- **Not notarized:** the first time, right-click › *Open*, or allow it in *System Settings › Privacy & Security*.
- Everything for mpv, music, photos, streaming and discs is inside the app.
- **madVR / MPC Video Renderer:** CineMT and a reduced Wine for ARM64 are already inside the app. The renderers and their filters (madVR, MPC Video Renderer, LAV Filters, XySubFilter) are downloaded from their authors' sites, about 55 MB, every file checked against a SHA-256 built into the app. Without them, everything plays with mpv.
- Updates itself from GitHub Releases, with SHA-256 check.

---

## 🖥️ Requirements

| | Windows | macOS |
|---|---|---|
| System | Windows 10 2004 or later / Windows 11, x64 | **macOS 15 Sequoia or later**, **Apple Silicon** (M1+). The app also opens on macOS 13 and 14, untested and with mpv only. Intel Macs not supported |
| Runtime | Included | Included |
| Disk | — | About 0.5 GB, plus 0.6 GB for the madVR / MPC-VR engine |
| Metadata | Your own free TMDb key | Your own free TMDb key |
| Protected Blu-rays | MakeMKV or your own `KEYDB.cfg` | MakeMKV or your own `KEYDB.cfg` |
| Lyrics sync (optional) | One click: Python, faster-whisper and model are downloaded by the app | One click: Python, faster-whisper and model are downloaded by the app |

Advanced video features depend on the renderer, the GPU and the display.

---

## ✨ Features

### 🎥 Video

**Three engines, chosen per film:**

| Engine | Best for |
|---|---|
| **madVR** | Maximum quality: NGU/Jinc scaling, HDR tone mapping and profiles, 3DLUT |
| **MPC Video Renderer** | Light and modern; stable in power-saving mode. On Windows: **RTX Video Super Resolution** and **RTX Video HDR** (NVIDIA RTX) |
| **mpv** | Universal, fastest to open, lowest power; used for YouTube and network streams |

Each engine has its own settings pages inside Cinecore (madVR, including *Performance* with the DXVA and 3DLUT trade-offs, MPC-VR, LAV, XySubFilter, mpv), so you never need the original control panels.

- **Renderer presets** (right-click › *Video › Presets*):
  - **Automatic** (default): picks the renderer settings for each film from the GPU, the file's resolution, bitrate and codec, the frame rate, the size on screen and Low Power Mode, and shows in grey what it chose. **madVR, Windows and macOS:** it is calibrated on your own computer, with a short GPU test and then samples from the films you watch, and steps down by itself if frames are dropped
  - **Custom**: your own automations, e.g. *"film is 4K and the PC is on battery → madVR: High"*
  - Ready-made **Low, Medium, High, Ultra** and **DVD & low quality** for madVR, MPC-VR and mpv; picking one restarts the film from the same point and never touches your saved Settings
- **No dropped frames during playback** on the test PCs (madVR on Windows can drop a few in the first half second); if madVR keeps dropping frames on a GPU that's too weak, the player offers to switch to mpv or MPC-VR — the engine never changes on its own
- **Formats:** MKV, MP4, M2TS, TS, MOV, AVI, WMV, WebM and everything LAV and mpv read; YouTube and other sites through yt-dlp, with a resolution limit from 144p to 8K
- **Refresh-rate switching** before the film starts, with exact rational rates (23.976 stays 23.976), also on projectors and external displays; restored on exit
- **HDR:** passthrough (EDR on Mac displays), HDR→SDR with shaders or a 3DLUT, madVR HDR profiles
- **3D:** Side-by-Side / Top-Bottom detected automatically; keep both eyes for a 3D projector or show one, or stretch the film across two screens, one eye each (`Shift+F`). **On macOS** with all three engines, and Full-SBS / Full-TAB files are brought to the right shape automatically (can be turned off)
- **Image sizing:** constant height, constant area or custom; real aspect ratio measured live (IMAX scenes expand), crop to 4:3 … 2.76
- **Discs:** DVD with real menus on every engine (also from the phone remote), Blu-ray / ISO with the disc's own HDMV menus, audio CDs; *Resume / Start over* like a disc player; the inserted disc shows up in the library. **On macOS** you can also skip the DVD menus and go straight to the film
- **Controls:** timeline with frame previews and chapters, *Go to* a precise time (macOS), full right-click menu, fast scan ×0.5–×4, frame step (`,` `.`), volume above 100% (+12 dB) with per-film memory
- **Skip Intro / Next episode,** detected offline by comparing audio fingerprints across a season's episodes
- **Stream quality switch** for YouTube, DLNA and Jellyfin, reloaded in place from the same point
- **Cast during the film:** photos and characters, without leaving it
- **Renderer statistics** on screen (`Ctrl+J`), for all three engines
- **On macOS:** choose which screen films open on, and the languages for audio and subtitles used when any film or disc opens, with every engine
- **Info panel:** plot, bitrate of the last two minutes, and tabs for video, audio, renderer and file (also YouTube and DLNA)
- **HDR analysis:** declared metadata (mastering, MaxCLL/MaxFALL, Dolby Vision, HDR10+), full-film measurement (peak/average nits, percentiles, Rec.709/P3/BT.2020 gamut), live scopes at 24 measurements/s on Windows (waveform, vectorscope, CIE 1931, false colour, RGB parade); also the three RGB channels over the whole film; export to HTML, PNG, CSV, JSON

<table>
<tr>
<td width="50%" align="center"><img src="Screenshots/dvd-menu.webp" alt="A DVD playing with its own original menu (The LEGO Movie 2)"><br><sub>A DVD playing with its own original menu (The LEGO Movie 2)</sub></td>
<td width="50%" align="center"><img src="Screenshots/youtube.webp" alt="YouTube inside the player, with trailers and quality selection"><br><sub>YouTube inside the player, with trailers and quality selection</sub></td>
</tr>
<tr>
<td width="50%" align="center"><img src="Screenshots/hdr-analyzer.webp" alt="HDR analysis: live waveform of a Dolby Vision / HDR10 4K film, all values in one row"><br><sub>HDR analysis: live waveform of a Dolby Vision / HDR10 4K film, all values in one row</sub></td>
<td width="50%" align="center"><img src="Screenshots/hdr-rgb.webp" alt="HDR analysis: the three RGB channels over the whole film"><br><sub>HDR analysis: the three RGB channels over the whole film</sub></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="Screenshots/audio-sync.webp" alt="Audio sync: the two tracks as waves; drag one or let Cinecore find the delay"><br><sub>Audio sync: the two tracks as waves; drag one or let Cinecore find the delay</sub></td>
</tr>
</table>

### 🔊 Audio & subtitles

- **Bitstream** chosen track by track (details per platform in [Windows vs macOS](#-windows-vs-macos)); output device or *Auto / Force PCM* can change mid-film without restarting the video. On Windows, **MPC Audio Renderer** is used when installed, with automatic bitstreaming
- **Audio delay** on the fly (`Ctrl ±`), saved per film; fixed or **curved** delay for rips that drift
- **Automatic alignment** of an external audio track (e.g. a dub from another source), with 24 / 23.976 / 25 fps speed conversion
- **macOS spatial audio for headphones and Mac speakers:** 5.1 and 7.1 film tracks go through Apple's spatializer instead of being downmixed to stereo. Supported AirPods can use head tracking. Works with all three video engines; madVR and MPC-VR send audio through native mpv. DTS:X is rendered in 7.1.4, and TrueHD Atmos objects are positioned in 7.1.4. This applies to headphone and Mac-speaker playback; audio through an AV receiver is unchanged.
- **Network AV receiver control:** Denon/Marantz, Yamaha MusicCast, Onkyo/Integra/Pioneer, NAD, Anthem, UPnP. Hard-coded safety rules: reads the volume before each change, max +3 dB per step, ceiling at −20 dB, a film can only *lower* the volume at start
- The audio track you pick is remembered for each film
- **Subtitles:** internal and external, forced-only, full ASS/SSA through XySubFilter; text style and position; search and download (OpenSubtitles, Subdl, YIFY, Addic7ed; 34 languages); **automatic re-timing** by listening to the film's audio

### 🎵 Music

The **Cinecore Audio Engine**: FFmpeg decoding, double-precision DSP, output through WASAPI (Windows) or Core Audio (Mac), shared, **exclusive or bit-perfect**.

- **DSP:** 10/31-band or parametric EQ with a graph editor, ReplayGain (track/album), crossfeed, stereo width, balance, mono, loudness compensation / dynamic AutoEQ, true-peak limiter; *audio enhancement* (dialogue, night mode, bass, brilliance)
- **Gapless** (also in exclusive mode) and **crossfade** (3/6/10 s, skipped between tracks of the same album); on macOS also silence skipping between tracks
- **Automix:** beat grids, phrase boundaries, key and vocal activity pick the cue points and the transition; tempo matched with Rubber Band without changing pitch, then eased back. A **Crossfade only** style, and no club effects (echo, tape stop) on soundtracks, piano and music that isn't for dancing. *Sort queue for mix* by tempo, key and energy. **On macOS (0.1.2)** half and double tempo are mixed in time, and when a tempo mix isn't safe it loops, overlaps softly or crossfades instead of cutting
- **Manual mix editor:** both waveforms with beat markers, cue points, tempo and effects; **draw the volume, filter and effect curves by hand**; the incoming track follows the outgoing tempo so beats stay locked. A saved transition is reused every time those two tracks play in that order. **On macOS (0.1.2)** it shows the real Automix plan and explains every choice, with undo and redo
- **Radio:** when the queue ends, it continues with similar tracks from *your* library — offline, no external service
- **Lyrics:** LRCLIB, Genius, lyrics.ovh; unsynced lyrics aligned to the vocals with faster-whisper (the app installs what it needs with one click, about 600 MB). If Genius asks for a check, *Tools › Genius: verify connection…* opens a window for it, and it stays valid across restarts
- **Library:** rotating artist banner, Continue listening, artist photos and covers (Spotify, TIDAL, Deezer), `.wpl` playlists, audio CDs via MusicBrainz
- **Meters:** spectrum, spectrogram, waveform, LUFS, stereo, levels and VU with PEAK/CLIP; true peak measured over the whole track, with steadier readouts. On macOS also dynamics, goniometer and phase correlation
- Full-screen track view, editable queue with history and drag to reorder, **mini player** with artwork, controls and queue (on real glass on the Mac), Last.fm and ListenBrainz scrobbling (queued offline)

<table>
<tr>
<td width="50%" align="center"><img src="Screenshots/music.webp" alt="Music home: artist banner, Continue listening and albums"><br><sub>Music home: artist banner, Continue listening and albums</sub></td>
<td width="50%" align="center"><img src="Screenshots/album.webp" alt="Album page with track list and suggestions (Clair Obscur: Expedition 33 OST)"><br><sub>Album page with track list and suggestions (Clair Obscur: Expedition 33 OST)</sub></td>
</tr>
<tr>
<td width="50%" align="center"><img src="Screenshots/audio-engine.webp" alt="Cinecore Audio Engine settings: exclusive output, bit perfect and the 10-band equalizer"><br><sub>Cinecore Audio Engine settings: exclusive output, bit perfect and the 10-band equalizer</sub></td>
<td width="50%" align="center"><img src="Screenshots/music-meters.webp" alt="Full-screen track view with the live spectrum and loudness meters (LUFS, true peak, PLR)"><br><sub>Full-screen track view with the live spectrum and loudness meters (LUFS, true peak, PLR)</sub></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="Screenshots/mix-editor.webp" alt="Mix editor: two songs, one transition"><br><sub>Mix editor: two songs, one transition</sub></td>
</tr>
</table>

### 📚 Library & network

- **Sections:** Home (rotating hero), Movies, TV Series, Music, Photos, Videos, Playlists, Network, Favourites, Diary; global search
- **TMDb metadata** in the app's language (English, Italian, Spanish): posters, backdrops, plots, cast, episodes; changing language updates titles and plots without losing covers or manual fixes; manual *Fix title and cover*
- **Continue watching,** your own **playlists** (video, music, photos or mixed), *Hide from library*, and a **Diary** of what you watched
- **On macOS:** new files appear by themselves in folders on the Mac's own disks, Favourites are split into movies, series, albums, tracks, videos and photos, and a first-launch guide sets everything up
- **Title pages:** overview, file technical details, reviews and ratings (TMDb, IMDb, Letterboxd, Metacritic), cast
- **Filters and collections** by genre, year, decade, director, artist, folder; quick picks (Lossless, Atmos, Rated)
- **Library report:** duplicates, low bitrate, inconsistent HDR metadata, broken files
- **Spotlight:** full-screen discovery view, usable from the remote; **Cinema Mode** pre-film screen with optional demo clip; on macOS also a pause screen with the film's artwork
- **Network sources** found on the LAN by themselves or added by address: native **Jellyfin** (incl. Quick Connect) and **Emby** clients with server-side transcoding and synced progress; DLNA/UPnP (Plex included); network and rclone drives handled gently
- **Trakt:** personal recommendations (*Mark as watched*, *Not interested*), history and ratings sync

<table>
<tr>
<td width="50%" align="center"><img src="Screenshots/movies.webp" alt="Movies: the full poster grid of the library"><br><sub>Movies: the full poster grid of the library</sub></td>
<td width="50%" align="center"><img src="Screenshots/spotlight.webp" alt="Spotlight: full-screen discovery view, usable from the remote"><br><sub>Spotlight: full-screen discovery view, usable from the remote</sub></td>
</tr>
<tr>
<td width="50%" align="center"><img src="Screenshots/title-page.webp" alt="Title page: plot, director, cast and recommendations (The Royal Tenenbaums)"><br><sub>Title page: plot, director, cast and recommendations (The Royal Tenenbaums)</sub></td>
<td width="50%" align="center"><img src="Screenshots/series.webp" alt="TV series page with seasons and episodes (Cyberpunk: Edgerunners)"><br><sub>TV series page with seasons and episodes (Cyberpunk: Edgerunners)</sub></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="Screenshots/network.webp" alt="Network: your Jellyfin / Emby / DLNA servers and the ones found on the LAN"><br><sub>Network: your Jellyfin / Emby / DLNA servers and the ones found on the LAN</sub></td>
</tr>
</table>

### 📱 Remote & home cinema

- **Phone remote** served by the player as a web page — no app to install. Pair with a QR code and PIN, and save it to the phone's Home screen
- Playback, scan, chapters, volume, D-pad (also DVD menus), keyboard, tracks, library, queue and playlists
- **Trackpad mode** with inertial two-finger scrolling
- **Player settings from the phone** — the same catalogue as the desktop settings
- **This computer:** live CPU, memory, GPU, disks, network, battery
- **WLED** room lights that dim during the film
- **Home automations:** HTTP (GET/POST) or MQTT on start, pause, resume, stop and end credits (e.g. Home Assistant). Events follow the session, so lights don't flicker between songs

<p align="center">
  <img src="Screenshots/remote.webp" alt="The phone remote: controls, library with Resume, and computer status"><br>
  <sub>The phone remote: controls, library with Resume, and computer status. No app to install</sub>
</p>

### 🖼️ Photos

Viewer with filmstrip, zoom, rotation, mirror, favourites, Info panel (camera, exposure, place in Maps) and slideshow; editor with adjustments, filters, crop and drawing — it always saves a copy, never changes the original. Share, copy, open with, print, set as desktop picture, move to Trash / Recycle Bin.

<p align="center">
  <img src="Screenshots/photos.webp" alt="Photo viewer with histogram, information and filmstrip"><br>
  <sub>Photo viewer with histogram, information and filmstrip</sub><br><br>
  <img src="Screenshots/photo-edit.webp" alt="Photo editor: 12 drawing tools with thickness, opacity and colour"><br>
  <sub>Photo editor: 12 drawing tools with thickness, opacity and colour</sub>
</p>

### 🧩 System integration

- Light, dark or system theme, accent colour (picker with typed or pasted hex code); **English, Italian, Spanish**, translated down to menus and track names
- Media keys and system *Now Playing* / SMTC, Share sheet, *Open with* (files open straight away, without the startup screen), drag and drop, single instance
- **Updates** of the app from GitHub and of third-party components, with a page showing the installed versions; optional start with the computer
- **Power saving:** in Low Power Mode / Battery Saver the player offers a lighter renderer than madVR for the session (or *Don't show again*) — it never switches on its own; with a preset active, the presets handle it
- **Picture in Picture** (`⌘P` on the Mac) with all three engines, and **Watch together** (experimental): the same film in sync in two homes
- **Light on resources:** about 2.4% CPU at idle on Windows; the interface only redraws what changes
- **Shortcuts:** `Space` play/pause · `←` `→` ±10 s · `,` `.` frame step · `↑` `↓` volume · `F` fullscreen · `Shift+F` across two screens · `PgUp` `PgDn` chapters · `M` mute or DVD menu · `Z` sizing · `Ctrl ±` audio delay · `Ctrl+J` statistics · `O` open file · `S` back to library · `Esc` back

**The complete list, with what differs between Windows and macOS, is in [`features.md`](features.md).**

<p align="center">
  <img src="Screenshots/settings.webp" alt="Settings: player, video engines and components in one place"><br>
  <sub>Settings: player, video engines and components in one place</sub>
</p>

### 🍎 On the Mac

<p align="center">
  <img src="Screenshots/mac-home.webp" alt="Home on macOS"><br>
  <sub>Home on macOS: the same interface, with the library on the Mac</sub>
</p>

<table>
<tr>
<td width="50%" align="center"><img src="Screenshots/mac-player.webp" alt="A film playing with mpv, with the player controls"><br><sub>A film playing with mpv, with the player controls</sub></td>
<td width="50%" align="center"><img src="Screenshots/mac-spotlight.webp" alt="Spotlight: full-screen discovery view"><br><sub>Spotlight: full-screen discovery view</sub></td>
</tr>
<tr>
<td width="50%" align="center"><img src="Screenshots/mac-movies.webp" alt="Movies: the poster grid"><br><sub>Movies: the poster grid</sub></td>
<td width="50%" align="center"><img src="Screenshots/mac-title-page.webp" alt="Title page: plot, director, cast and recommendations"><br><sub>Title page: plot, director, cast and recommendations</sub></td>
</tr>
<tr>
<td width="50%" align="center"><img src="Screenshots/mac-music.webp" alt="Music home: artist banner, Continue listening and albums"><br><sub>Music home: artist banner, Continue listening and albums</sub></td>
<td width="50%" align="center"><img src="Screenshots/mac-album.webp" alt="Album page with track list and suggestions"><br><sub>Album page with track list and suggestions</sub></td>
</tr>
<tr>
<td width="50%" align="center"><img src="Screenshots/mac-lyrics.webp" alt="Full-screen track view with synced lyrics"><br><sub>Full-screen track view with synced lyrics</sub></td>
<td width="50%" align="center"><img src="Screenshots/mac-music-meters.webp" alt="Full-screen track view with the live spectrum and loudness meters"><br><sub>Full-screen track view with the live spectrum and loudness meters</sub></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="Screenshots/mac-settings.webp" alt="Settings on macOS: startup, library and playback"><br><sub>Settings on macOS: startup, library and playback</sub></td>
</tr>
</table>

---

## ⚖️ Windows vs macOS

Same interface; these are the main differences. Smaller ones are marked in [`features.md`](features.md).

| | Windows | macOS |
|---|---|---|
| mpv | Native, NVDEC on NVIDIA | Native, VideoToolbox decoding |
| madVR / MPC-VR | Native (DirectShow) | On **CineMT** (Direct3D on Metal) and a reduced Wine for ARM64, presented at the display's vsync |
| RTX Video Super Resolution / HDR | ✅ (MPC-VR, NVIDIA RTX) | ❌ |
| Blu-ray menus | ✅ HDMV (BD-J not yet) | ✅ HDMV (BD-J not yet) |
| Bitstream: Dolby Digital / DD+ (Atmos), DTS core | ✅ | ✅ |
| Bitstream: TrueHD, DTS-HD MA, DTS:X | ✅ | TrueHD only with an HDMI adapter carrying HBR; DTS-HD MA / DTS:X decoded to multichannel PCM |
| Music output | WASAPI shared / exclusive | Core Audio shared / exclusive (hog mode) |
| Picture in Picture | Video and music | Video and music |
| Watch together | ✅ Experimental | ✅ Experimental |
| Glass | Windows acrylic / DWM (also live in the music bar, Photos and menus) | **Liquid Glass** on macOS 26+, real blur on earlier versions |
| Remote address | Also a `….local` name, no port needed | IP + port 9234 |

---

## ⚠️ Known limitations

**Both platforms**
- Decryption of protected Blu-rays never tested on a commercial disc; UHD needs MakeMKV
- HDR analysis is an estimate from sampled frames; Dolby Vision profile 5 can't be measured
- Automix and audio alignment are new and can miss on difficult tracks; receiver control verified on a Marantz only
- Jellyfin tested with 10.11, Emby with 4.10; DLNA depends on the server
- Subtitles, ratings, metadata and lyrics depend on third-party services
- Lyrics sync needs a separate download of about 600 MB, started from the app

**Windows**
- Blu-ray: BD-J (Java) menus are not supported. Menus, AACS and UHD were checked with test discs, not with commercial ones
- madVR takes about 7-10 seconds to open a film
- *Watch together* has not been tried between two different homes yet; some routers may block the connection
- A 4K YouTube video still takes 20–25 s to open (about half is yt-dlp)
- With madVR the screen can go black for a moment while the renderer initialises
- The *Automatic* preset is tuned on a small set of measurements (RTX 3080): on very different GPUs it may be too cautious or too heavy. Use *Custom* or pick a preset by hand, and please share the `[preset] automatico: …` log lines

**macOS**
- *Watch together* has not been tried between two different homes yet
- The *Automatic* preset calibrates itself on each Mac, but has only been tried on an M4 MacBook Air. During the first films the level may be too cautious or too heavy; if it stays wrong, please share the `[preset] automatico: …` and `[calibrazione] …` log lines
- Apple Silicon only; not notarized (ad-hoc signed). Tested on macOS 27; the libraries are built for macOS 15, but the earlier systems have not been tried
- madVR / MPC-VR under Wine use more energy than mpv
- In Low Power Mode, madVR *High* and *Ultra* drop frames on 4K 16:9 HDR films (about 3–4 and 12 per second on an M4 MacBook Air): *Automatic* picks *Medium* there. 4K at 60 fps is too heavy for madVR in this mode: use mpv
- Blu-ray: BD-J (Java) menus are not supported, those discs start straight on the film. Menus, AACS and UHD were checked with test discs made for the purpose, not with commercial ones
- YouTube: when a video starts with an advert, the player has to wait as long as the advert before YouTube lets it open
- Live HDR scopes reach about 13–15 measurements/s instead of 24
- The remote's trackpad needs the Accessibility permission, which macOS may ask for again after an update

---

## 🔒 Privacy & keys

- **No telemetry.** Outgoing connections only go to services you use (metadata, subtitles, lyrics, YouTube, Trakt, Last.fm, updates).
- **Your keys** (TMDb, OpenSubtitles, Subdl, Spotify, TIDAL) and accounts (Trakt, Last.fm, ListenBrainz, Jellyfin, Emby) are typed once in the settings and stored **encrypted** (Windows DPAPI; an encrypted local store on the Mac). Never in clear text, never in logs.
- Only the application's own Trakt and Last.fm registrations are built in; they are not in the public source.
- Subtitle search sends only titles and public IDs, never file names or paths.
- The remote only accepts paired devices; wrong PINs are throttled.

| Data | Windows | macOS |
|---|---|---|
| Settings, library, playlists | `%APPDATA%\Cinecore` | `~/Library/Application Support/Cinecore` (settings), `~/Library/Application Support/CinecorePlayer2025` (library, playlists, history) |
| Cache and logs | `%LOCALAPPDATA%\Cinecore` | `~/Library/Application Support/Cinecore` (cache), `~/Library/Logs/Cinecore` (logs) |
| Windows engine | — | `…/Cinecore/engine` |

---

## 🔧 How it works

- **One codebase, two systems.** The app lives in `mac-native/CinecoreMac`; the Windows project compiles the same sources with `CINECORE_WINDOWS` and swaps a few `Platform/*.Win.cs` files (windows, audio output, secrets, refresh rate, media keys).
- **Video in its own window, under the UI.** madVR and MPC-VR keep their own window and Direct3D; the transparent Avalonia window sits on top with HUD and menus, so opening a menu never makes the film stutter.
- **VideoHost**, a separate process, builds the DirectShow graph (LAV → madVR / MPC-VR + XySubFilter) and takes text commands on stdin. A renderer crash never takes the player down — and it is the same program that runs under Wine on the Mac. On Windows a film starts with madVR in about 5.5 s, and renderer settings are written only when they change.
- **On the Mac,** VideoHost runs in a reduced Wine 11 for ARM64 with FEX: only the files the renderers need, inside the app. Decoding goes through a VideoToolbox bridge (≈70% CPU vs 227% in software), Direct3D 9 and 11 are translated to Metal by **[CineMT](https://github.com/CinecorePlayer/CineMT)**, and a patched winemac keeps the video window under the interface and in step with the display.
- **Hand-drawn UI** on Avalonia/SkiaSharp, with an in-frame glass blur; pages redraw only when something changes (hover, playback, data); ReadyToRun compilation on Windows to avoid JIT stutter.

---

## 🛠️ Building from source

Requires the **.NET 9 SDK**.

**Windows**

```powershell
cd win-native/CinecoreWin
dotnet build                      # VideoHost and IntroOutroDetector build alongside
dotnet publish -c Release         # ReadyToRun; copies third-parties into the package
```

Installer: **Inno Setup**, then `installer/Build-Installer-Avalonia.ps1`. Version and file name come from `<Version>` and `<InformationalVersion>` in `CinecoreWin.csproj`.

**macOS (Apple Silicon)**

```bash
cd MacOs-Source
dotnet build mac-native/CinecoreMac/CinecoreMac.csproj -c Release
bash mac/build-cinemt.sh          # CineMT, from its public release
bash mac/build-native-app.sh      # .app with libmpv, FFmpeg and native libraries, ad-hoc signed
bash mac/make-mac-release.sh      # DMG + update zip, .sha256 files, SHA-256 in the release notes
```

The Mac build also needs the Homebrew libraries listed in [`MacOs-Source/README.md`](MacOs-Source/README.md).

The application keys for Trakt and Last.fm are not in the repository: add your own in `SecretVault.Keys.cs`.

---

## 🧪 Bug reports & feedback

Open an [Issue](https://github.com/CinecorePlayer/CinecorePlayer/issues). For playback problems, please include:

- Windows / macOS version (and Mac model)
- GPU and renderer, and the active preset (shown in grey in *Video › Presets*)
- Audio output mode (shared, exclusive, bitstream) and device
- File format and resolution
- Exact steps to reproduce
- The latest `app-*.log` (Windows: `%LOCALAPPDATA%\Cinecore\Logs`; macOS: `~/Library/Logs/Cinecore`)

Remove personal paths, tokens and credentials from logs before posting.

---

## 🛡️ Security

Please **don't** report vulnerabilities in public issues. Use the repository's *Security › Report a vulnerability* page; see [`SECURITY.md`](SECURITY.md) for supported versions, scope and response times.

---

## 📄 License

Cinecore Player's original code is released under the **[PolyForm Noncommercial 1.0.0](LICENSE)** license: you may use, study and modify it for non-commercial purposes; commercial use is not permitted. It is source-available, not OSI open source.

Third-party components keep their own licenses: FFmpeg, libmpv and MPC Video Renderer (GPL); libaacs, libbdplus, Wine and CineMT (LGPL); Lucide icons (ISC); Inter (SIL OFL). See [`THIRD-PARTY-CREDITS.md`](THIRD-PARTY-CREDITS.md).

---

If you like Cinecore Player, a ⭐ on the repository helps others find it.

