# Wine in Cinecore Player

Cinecore Player contiene una versione ridotta di **MetalSharp Wine 6.0** (Wine 11.20, ARM64), libera sotto **LGPL 2.1 o successiva**
(testi in `share/licenses/wine` dentro `Resources/Engine/wine.tar.xz`, con quelli di tutte le librerie incluse).

- Sorgenti e pacchetto originale: https://github.com/metalsharp/MetalSharp-Wine (release v6.0)
- Le nostre modifiche: cartella `patch`, da applicare in ordine numerico
- La riduzione toglie soltanto file (programmi a 32 bit, giochi, Mono, GStreamer, altri motori grafici) e simboli di debug
- `d3dcompiler_47.dll` e' di Microsoft ed e' distribuita con il pacchetto originale; `libmetalirconverter.dylib` e
  `libdxbcconverter.dylib` vengono da Metal Shader Converter di Apple e servono solo a convertire shader

Wine si puo' sostituire con una propria versione in
`~/Library/Application Support/Cinecore/engine/Cinecore-Wine.app`.
