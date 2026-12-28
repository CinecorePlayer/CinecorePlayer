# Cinecore Player per macOS: codice sorgente

App nativa per Mac con Apple Silicon: film, serie, musica, foto, dischi e server di rete, con madVR, MPC Video Renderer o mpv e un motore audio proprio per la musica.

Versione: **Beta 1.3 (0.1.3)**. Tutte le funzioni sono in [`FUNZIONALITA.md`](FUNZIONALITA.md), i componenti di terze parti in [`THIRD-PARTY-CREDITS.md`](THIRD-PARTY-CREDITS.md).

| | |
|---|---|
| Sistema | macOS 15 o successivo (Liquid Glass da macOS 26); provato su macOS 27 |
| Processore | Apple Silicon |
| Interfaccia | .NET 9 e Avalonia 11.3 (Skia), con il vetro vero di macOS |
| Video nativo | libmpv 0.42 con Vulkan su MoltenVK, decodifica VideoToolbox |
| madVR e MPC Video Renderer | LAV Filters e XySubFilter in un Wine ARM64 alleggerito; Direct3D 9 e 11 su Metal con [CineMT](https://github.com/CinecorePlayer/CineMT) |
| Musica | FFmpeg, catena DSP in doppia precisione, CoreAudio (condiviso, esclusivo o bit-perfect) |
| Tempo e tonalità | Rubber Band 4, libKeyFinder |

## Cartelle

| Cartella | Contenuto |
|---|---|
| `mac-native/CinecoreMac` | l'app |
| `mac-native/VideoHost` | il processo dei renderer, che gira in Wine |
| `mac-native/VideoToolboxBridge`, `AacsBridge` | decodifica VideoToolbox e Blu-ray protetti per i programmi in Wine |
| `mac-native/KeyFinder`, `VoiceDetect` | tonalità e voce dei brani, per l'Automix |
| `Audio`, `AudioVideoSync`, `Engines`, `Utilities` | codice condiviso con la versione Windows |
| `IntroOutroDetector` | rilevamento di sigle e titoli di coda |
| `mac` | script di compilazione, patch di mpv, FFmpeg, libass e Wine, pacchetto DMG |

## Compilare

Servono .NET 9, gli Xcode Command Line Tools e Homebrew:

```bash
brew install ffmpeg mpv molten-vk rubberband libdvdnav libdvdread libdvdcss libaacs libkeyfinder meson ninja pkgconf rustup
dotnet build mac-native/CinecoreMac/CinecoreMac.csproj -c Release
```

L'app completa:

```bash
bash mac/build-cinemt.sh          # CineMT, dalla sua release pubblica
bash mac/build-ffmpeg-dtsx.sh     # facoltativo: canali alti del DTS:X
bash mac/build-native-app.sh      # dist/CinecorePlayer2026.app
bash mac/make-mac-release.sh      # DMG e zip in dist/releases
```

- `build-native-app.sh` compila da sé libmpv e libass con le nostre patch la prima volta. Le librerie di Homebrew compilate per un macOS più nuovo vengono sostituite, nel pacchetto, dalle stesse versioni per macOS 15 (`mac/fetch-portable-libs.py`).
- Il motore di madVR e MPC Video Renderer si prepara con `mac/build-runtime.sh`, partendo da MetalSharp Wine 6.0 con le patch di `mac/wine-patches` e dai filtri, e poi con `mac/build-engine-overlay.sh`. Senza, l'app usa mpv.
- Le chiavi dell'applicazione per Trakt e Last.fm non sono nel sorgente: vedi `mac-native/CinecoreMac/SecretVault.BuiltIn.cs`.

## Licenza

Il codice originale di Cinecore è distribuito secondo la [PolyForm Noncommercial License 1.0.0](LICENSE).
