// Blu-ray protetti con madVR / MPC-VR: decifratura fatta dal Mac DENTRO il processo di Wine (caricata da libaacs.dll
// con NtQueryVirtualMemory(MemoryWineLoadUnixLibByName), come cinecorevt.so). Le librerie sono le stesse di MPV:
// CINECORE_AACS_PROVIDERS = percorsi separati da ':' in ordine di prova (libmmbd di MakeMKV, poi libaacs con il
// KEYDB.cfg dell'utente). Se la prima non apre il disco si passa alla seguente, come fa l'app con MPV.
// BD+ (libbdplus.dll): CINECORE_BDPLUS_PROVIDERS, oggi solo la libmmbd di MakeMKV (fa BD+ senza file di configurazione).
#include <dlfcn.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "aacs_bridge.h"

typedef unsigned int NTSTATUS;
typedef NTSTATUS (*unixlib_entry_t)(void *args);

typedef struct {
    void *aacs;
    int (*decrypt_unit)(void *, uint8_t *);
    void (*select_title)(void *, uint32_t);
    void (*close)(void *);
} Session;

static NTSTATUS aacs_unix_open(void *args)
{
    AacsUnixOpen *p = args;
    p->handle = 0;
    p->error = -1;
    p->provider = -1;
    const char *path = (const char *)(uintptr_t)p->path;
    const char *list = getenv("CINECORE_AACS_PROVIDERS");
    if (!path || !list || !*list) {
        fprintf(stderr, "cinecore-aacs: nessuna libreria (CINECORE_AACS_PROVIDERS)\n");
        return 0;
    }
    char *copy = strdup(list), *save = NULL;
    int index = 0;
    for (char *lib = strtok_r(copy, ":", &save); lib; lib = strtok_r(NULL, ":", &save), index++) {
        // Le librerie restano caricate: libmmbd tiene aperto il suo makemkvcon.
        void *h = dlopen(lib, RTLD_NOW | RTLD_LOCAL);
        if (!h) { fprintf(stderr, "cinecore-aacs: %s non caricata: %s\n", lib, dlerror()); continue; }
        void *(*open2)(const char *, const char *, int *) = (void *(*)(const char *, const char *, int *))dlsym(h, "aacs_open2");
        int (*decrypt)(void *, uint8_t *) = (int (*)(void *, uint8_t *))dlsym(h, "aacs_decrypt_unit");
        void (*close_fn)(void *) = (void (*)(void *))dlsym(h, "aacs_close");
        if (!open2 || !decrypt || !close_fn) { fprintf(stderr, "cinecore-aacs: %s senza le funzioni di libaacs\n", lib); continue; }
        int error = 0;
        void *aacs = open2(path, NULL, &error);
        if (!aacs || error) {
            fprintf(stderr, "cinecore-aacs: %s non apre il disco (errore %d)\n", lib, error);
            if (aacs) close_fn(aacs);
            p->error = error ? error : -1;
            continue;
        }
        Session *s = calloc(1, sizeof(Session));
        if (!s) { close_fn(aacs); break; }
        s->aacs = aacs;
        s->decrypt_unit = decrypt;
        s->select_title = (void (*)(void *, uint32_t))dlsym(h, "aacs_select_title");
        s->close = close_fn;
        int (*mkbv)(void *) = (int (*)(void *))dlsym(h, "aacs_get_mkb_version");
        const uint8_t *(*disc_id)(void *) = (const uint8_t *(*)(void *))dlsym(h, "aacs_get_disc_id");
        p->mkbv = mkbv ? mkbv(aacs) : 0;
        const uint8_t *id = disc_id ? disc_id(aacs) : NULL;
        p->has_disc_id = id != NULL;
        if (id) memcpy(p->disc_id, id, 20);
        const uint8_t *(*get_vid)(void *) = (const uint8_t *(*)(void *))dlsym(h, "aacs_get_vid");
        const uint8_t *(*get_mk)(void *) = (const uint8_t *(*)(void *))dlsym(h, "aacs_get_mk");
        const uint8_t *vid = get_vid ? get_vid(aacs) : NULL, *mk = get_mk ? get_mk(aacs) : NULL;
        if ((p->has_vid = vid != NULL)) memcpy(p->vid, vid, 16);
        if ((p->has_mk = mk != NULL)) memcpy(p->mk, mk, 16);
        p->handle = (uint64_t)(uintptr_t)s;
        p->error = 0;
        p->provider = index;
        fprintf(stderr, "cinecore-aacs: disco aperto con %s\n", lib);
        break;
    }
    free(copy);
    return 0;
}

static NTSTATUS aacs_unix_decrypt(void *args)
{
    AacsUnixDecrypt *p = args;
    Session *s = (Session *)(uintptr_t)p->handle;
    p->ok = s && s->decrypt_unit(s->aacs, (uint8_t *)(uintptr_t)p->buf);
    return 0;
}

static NTSTATUS aacs_unix_select_title(void *args)
{
    AacsUnixTitle *p = args;
    Session *s = (Session *)(uintptr_t)p->handle;
    if (s && s->select_title) s->select_title(s->aacs, p->title);
    return 0;
}

static NTSTATUS aacs_unix_close(void *args)
{
    AacsUnixClose *p = args;
    Session *s = (Session *)(uintptr_t)p->handle;
    if (s) { s->close(s->aacs); free(s); }
    return 0;
}

// ---- BD+ ----
typedef struct {
    void *ctx;
    void (*free_fn)(void *);
    void (*set_mk)(void *, const uint8_t *);
    void (*mmap)(void *, uint32_t, void *);
    void (*start)(void *);
    int32_t (*event)(void *, uint32_t, uint32_t, uint32_t);
    void *(*m2ts)(void *, uint32_t);
    int32_t (*seek)(void *, uint64_t);
    int32_t (*fixup)(void *, int, uint8_t *);
    int32_t (*m2ts_close)(void *);
    int32_t (*set_title)(void *, uint32_t);
} Bdplus;

static NTSTATUS bdplus_unix_init(void *args)
{
    BdplusUnixInit *p = args;
    p->handle = 0;
    const char *path = (const char *)(uintptr_t)p->path;
    const char *list = getenv("CINECORE_BDPLUS_PROVIDERS");
    if (!path || !list || !*list) { fprintf(stderr, "cinecore-bdplus: nessuna libreria (CINECORE_BDPLUS_PROVIDERS)\n"); return 0; }
    char *copy = strdup(list), *save = NULL;
    for (char *lib = strtok_r(copy, ":", &save); lib; lib = strtok_r(NULL, ":", &save)) {
        void *h = dlopen(lib, RTLD_NOW | RTLD_LOCAL);
        if (!h) { fprintf(stderr, "cinecore-bdplus: %s non caricata: %s\n", lib, dlerror()); continue; }
        void *(*init)(const char *, const char *, const uint8_t *) = (void *(*)(const char *, const char *, const uint8_t *))dlsym(h, "bdplus_init");
        Bdplus b = {0};
        b.free_fn = (void (*)(void *))dlsym(h, "bdplus_free");
        b.set_mk = (void (*)(void *, const uint8_t *))dlsym(h, "bdplus_set_mk");
        b.mmap = (void (*)(void *, uint32_t, void *))dlsym(h, "bdplus_mmap");
        b.start = (void (*)(void *))dlsym(h, "bdplus_start");
        b.event = (int32_t (*)(void *, uint32_t, uint32_t, uint32_t))dlsym(h, "bdplus_event");
        b.m2ts = (void *(*)(void *, uint32_t))dlsym(h, "bdplus_m2ts");
        b.seek = (int32_t (*)(void *, uint64_t))dlsym(h, "bdplus_seek");
        b.fixup = (int32_t (*)(void *, int, uint8_t *))dlsym(h, "bdplus_fixup");
        b.m2ts_close = (int32_t (*)(void *))dlsym(h, "bdplus_m2ts_close");
        b.set_title = (int32_t (*)(void *, uint32_t))dlsym(h, "bdplus_set_title");
        int32_t (*gen)(void *) = (int32_t (*)(void *))dlsym(h, "bdplus_get_code_gen");
        int32_t (*date)(void *) = (int32_t (*)(void *))dlsym(h, "bdplus_get_code_date");
        if (!init || !b.free_fn || !b.seek || !b.fixup) { fprintf(stderr, "cinecore-bdplus: %s senza le funzioni di libbdplus\n", lib); continue; }
        b.ctx = init(path, NULL, (const uint8_t *)(uintptr_t)p->vid);
        if (!b.ctx) { fprintf(stderr, "cinecore-bdplus: %s non apre il disco\n", lib); continue; }
        Bdplus *s = malloc(sizeof(Bdplus));
        if (!s) { b.free_fn(b.ctx); break; }
        *s = b;
        p->gen = gen ? gen(b.ctx) : 0;
        p->date = date ? date(b.ctx) : 0;
        p->handle = (uint64_t)(uintptr_t)s;
        fprintf(stderr, "cinecore-bdplus: BD+ con %s (generazione %d)\n", lib, p->gen);
        break;
    }
    free(copy);
    return 0;
}

static NTSTATUS bdplus_unix_free(void *args)
{
    Bdplus *s = (Bdplus *)(uintptr_t)((BdplusUnixInit *)args)->handle;
    if (s) { s->free_fn(s->ctx); free(s); }
    return 0;
}

// "target" e' il contesto (Bdplus*) per le chiamate sul disco, il flusso restituito da bdplus_m2ts per seek/fixup/close;
// per queste ultime "a" non serve, ma serve il contesto per trovare le funzioni: ptr = Bdplus*.
static NTSTATUS bdplus_unix_call(void *args)
{
    BdplusUnixCall *p = args;
    Bdplus *s = (Bdplus *)(uintptr_t)(p->op == BDPLUS_SEEK || p->op == BDPLUS_FIXUP || p->op == BDPLUS_M2TS_CLOSE ? p->ptr : p->target);
    void *st = (void *)(uintptr_t)p->target;
    void *mem = (void *)(uintptr_t)p->ptr;
    p->result = (uint64_t)-1;
    if (!s) return 0;
    switch (p->op) {
    case BDPLUS_SET_MK: if (s->set_mk) s->set_mk(s->ctx, mem); p->result = 0; break;
    case BDPLUS_MMAP: if (s->mmap) s->mmap(s->ctx, (uint32_t)p->a, mem); p->result = 0; break;
    case BDPLUS_START: if (s->start) s->start(s->ctx); p->result = 0; break;
    case BDPLUS_EVENT: if (s->event) p->result = (uint64_t)(int64_t)s->event(s->ctx, (uint32_t)p->a, (uint32_t)p->pos, (uint32_t)(p->pos >> 32)); break;
    case BDPLUS_M2TS: p->result = s->m2ts ? (uint64_t)(uintptr_t)s->m2ts(s->ctx, (uint32_t)p->a) : 0; break;
    case BDPLUS_SET_TITLE: if (s->set_title) p->result = (uint64_t)(int64_t)s->set_title(s->ctx, (uint32_t)p->a); break;
    case BDPLUS_SEEK: p->result = (uint64_t)(int64_t)s->seek(st, p->pos); break;
    case BDPLUS_FIXUP: p->result = (uint64_t)(int64_t)s->fixup(st, p->a, (uint8_t *)(uintptr_t)p->pos); break;
    case BDPLUS_M2TS_CLOSE: if (s->m2ts_close) p->result = (uint64_t)(int64_t)s->m2ts_close(st); break;
    }
    return 0;
}

__attribute__((visibility("default"))) const unixlib_entry_t __wine_unix_call_funcs[] =
{
    [AACS_UNIX_OPEN] = aacs_unix_open,
    [AACS_UNIX_DECRYPT] = aacs_unix_decrypt,
    [AACS_UNIX_SELECT_TITLE] = aacs_unix_select_title,
    [AACS_UNIX_CLOSE] = aacs_unix_close,
    [BDPLUS_UNIX_INIT] = bdplus_unix_init,
    [BDPLUS_UNIX_FREE] = bdplus_unix_free,
    [BDPLUS_UNIX_CALL] = bdplus_unix_call,
};
