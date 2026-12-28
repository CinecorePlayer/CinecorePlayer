// libbdplus.dll "ponte" per la libbluray di LAV (madVR / MPC-VR sotto Wine): il BD+ lo fa il Mac (cinecoreaacs.so)
// con la libmmbd di MakeMKV, come MPV. Due scelte necessarie:
// - bdplus_get_code_date(NULL) non restituisce 0: altrimenti libbluray ci prende per libmmbd e cerca anche l'AACS in
//   una libmmbd.dll (che non c'e'), saltando il ponte libaacs.dll;
// - niente bdplus_set_fopen ne' bdplus_psr: i file li legge il Mac dalla radice del disco e le funzioni di Windows non
//   si possono chiamare dal lato Mac.
#include "bridge_win.h"

typedef struct { uint64_t handle; int32_t gen, date; } Bdplus;
typedef struct { uint64_t handle, stream; } BdplusStream;

static uint64_t call(int op, uint64_t target, int a, uint64_t ptr, uint64_t pos)
{
    BdplusUnixCall c = {op, a, target, ptr, pos, (uint64_t)-1};
    unix_call(BDPLUS_UNIX_CALL, &c);
    return c.result;
}

EXPORT void *bdplus_init(const char *path, const char *config_path, const uint8_t *vid)
{
    (void)config_path;
    if (!path || !open_unixlib()) return NULL;
    char *unix_name = unix_path(path);
    if (!unix_name) { fprintf(stderr, "cinecore-bdplus: percorso non convertito: %s\n", path); return NULL; }
    BdplusUnixInit args;
    memset(&args, 0, sizeof(args));
    args.path = (uint64_t)(uintptr_t)unix_name;
    args.vid = (uint64_t)(uintptr_t)vid;
    unix_call(BDPLUS_UNIX_INIT, &args);
    HeapFree(GetProcessHeap(), 0, unix_name);
    if (!args.handle) return NULL;
    Bdplus *b = calloc(1, sizeof(Bdplus));
    if (!b) { unix_call(BDPLUS_UNIX_FREE, &args); return NULL; }
    b->handle = args.handle;
    b->gen = args.gen;
    b->date = args.date;
    return b;
}

EXPORT void bdplus_free(void *p)
{
    Bdplus *b = p;
    if (!b) return;
    BdplusUnixInit args;
    memset(&args, 0, sizeof(args));
    args.handle = b->handle;
    unix_call(BDPLUS_UNIX_FREE, &args);
    free(b);
}

EXPORT int32_t bdplus_get_code_gen(void *p) { return p ? ((Bdplus *)p)->gen : 0; }
EXPORT int32_t bdplus_get_code_date(void *p) { return p ? ((Bdplus *)p)->date : 1; }
EXPORT void bdplus_set_mk(void *p, const uint8_t *mk) { if (p) call(BDPLUS_SET_MK, ((Bdplus *)p)->handle, 0, (uint64_t)(uintptr_t)mk, 0); }
EXPORT void bdplus_mmap(void *p, uint32_t region, void *mem) { if (p) call(BDPLUS_MMAP, ((Bdplus *)p)->handle, (int)region, (uint64_t)(uintptr_t)mem, 0); }
EXPORT void bdplus_start(void *p) { if (p) call(BDPLUS_START, ((Bdplus *)p)->handle, 0, 0, 0); }
EXPORT int32_t bdplus_event(void *p, uint32_t event, uint32_t p1, uint32_t p2)
{
    return p ? (int32_t)call(BDPLUS_EVENT, ((Bdplus *)p)->handle, (int)event, 0, (uint64_t)p1 | ((uint64_t)p2 << 32)) : -1;
}
EXPORT int32_t bdplus_set_title(void *p, uint32_t title) { return p ? (int32_t)call(BDPLUS_SET_TITLE, ((Bdplus *)p)->handle, (int)title, 0, 0) : -1; }

EXPORT void *bdplus_m2ts(void *p, uint32_t clip)
{
    Bdplus *b = p;
    if (!b) return NULL;
    uint64_t st = call(BDPLUS_M2TS, b->handle, (int)clip, 0, 0);
    if (!st || st == (uint64_t)-1) return NULL;
    BdplusStream *s = calloc(1, sizeof(BdplusStream));
    if (!s) { call(BDPLUS_M2TS_CLOSE, st, 0, b->handle, 0); return NULL; }
    s->handle = b->handle;
    s->stream = st;
    return s;
}

EXPORT int32_t bdplus_seek(void *p, uint64_t pos)
{
    BdplusStream *s = p;
    return s ? (int32_t)call(BDPLUS_SEEK, s->stream, 0, s->handle, pos) : -1;
}

EXPORT int32_t bdplus_fixup(void *p, int len, uint8_t *buf)
{
    BdplusStream *s = p;
    return s ? (int32_t)call(BDPLUS_FIXUP, s->stream, len, s->handle, (uint64_t)(uintptr_t)buf) : -1;
}

EXPORT int32_t bdplus_m2ts_close(void *p)
{
    BdplusStream *s = p;
    if (!s) return -1;
    int32_t r = (int32_t)call(BDPLUS_M2TS_CLOSE, s->stream, 0, s->handle, 0);
    free(s);
    return r;
}
