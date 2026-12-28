// Interfaccia fra libaacs.dll / libbdplus.dll (ponti, Windows, sotto Wine accanto a VideoHost.exe) e cinecoreaacs.so (macOS, nello
// stesso processo di Wine). Solo tipi a dimensione fissa: la stessa struttura e' vista da x86-64 (Windows) e arm64.
#ifndef CINECORE_AACS_BRIDGE_H
#define CINECORE_AACS_BRIDGE_H
#include <stdint.h>

enum {
    AACS_UNIX_OPEN, AACS_UNIX_DECRYPT, AACS_UNIX_SELECT_TITLE, AACS_UNIX_CLOSE,
    BDPLUS_UNIX_INIT, BDPLUS_UNIX_FREE, BDPLUS_UNIX_CALL,
};

// BD+ (libbdplus.dll): una chiamata generica, i puntatori (contesto, flusso, memoria) sono indirizzi dello stesso processo.
enum { BDPLUS_SET_MK, BDPLUS_MMAP, BDPLUS_START, BDPLUS_EVENT, BDPLUS_M2TS, BDPLUS_SEEK, BDPLUS_FIXUP, BDPLUS_M2TS_CLOSE, BDPLUS_SET_TITLE };

typedef struct {
    uint64_t path;           // percorso Unix del disco (UTF-8)
    uint64_t handle;         // uscita: sessione (0 = fallita)
    int32_t error;           // uscita: codice di errore di libaacs (0 = ok)
    int32_t mkbv;            // uscita: versione MKB
    int32_t has_disc_id;
    int32_t provider;        // uscita: indice della libreria usata in CINECORE_AACS_PROVIDERS
    uint8_t disc_id[20];
    uint32_t reserved;
    int32_t has_vid, has_mk; // VID e MK servono a libbluray per avviare il BD+
    uint8_t vid[16], mk[16];
} AacsUnixOpen;

typedef struct {
    uint64_t handle;
    uint64_t buf;            // unita' allineata da 6144 byte, decifrata sul posto
    int32_t ok;
    int32_t reserved;
} AacsUnixDecrypt;

typedef struct {
    uint64_t handle;
    uint32_t title;
    int32_t reserved;
} AacsUnixTitle;

typedef struct {
    uint64_t handle;
} AacsUnixClose;

typedef struct {
    uint64_t path;           // percorso Unix della radice del disco
    uint64_t vid;            // 16 byte o 0
    uint64_t handle;         // uscita: contesto BD+ (0 = fallito)
    int32_t gen, date;       // uscita: generazione e data del codice BD+
} BdplusUnixInit;

typedef struct {
    int32_t op;              // BDPLUS_SET_MK ...
    int32_t a;               // id regione / evento / clip / lunghezza
    uint64_t target;         // contesto o flusso
    uint64_t ptr;            // memoria (mk, registri, buffer)
    uint64_t pos;            // posizione / parametri dell'evento (p1 | p2 << 32)
    uint64_t result;         // uscita: valore restituito
} BdplusUnixCall;

#endif
