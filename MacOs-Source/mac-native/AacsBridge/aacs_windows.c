// libaacs.dll "ponte" per la libbluray di LAV (madVR / MPC-VR sotto Wine): stesse funzioni di libaacs, ma la
// decifratura la fa il Mac (cinecoreaacs.so nello stesso processo) con MakeMKV o con libaacs e il KEYDB.cfg, come MPV.
// Niente aacs_init / aacs_open_device: cosi' libbluray usa aacs_open2 con il percorso del disco.
// CINECORE_AACS_UNIXLIB = percorso NT di cinecoreaacs.so (impostato dall'app).
#include "bridge_win.h"

typedef struct {
    uint64_t handle;
    uint8_t disc_id[20];
    int has_disc_id;
    int mkbv;
    int has_vid, has_mk;
    uint8_t vid[16], mk[16];
} Aacs;

EXPORT void *aacs_open2(const char *path, const char *keyfile_path, int *error_code)
{
    (void)keyfile_path;
    int dummy;
    if (!error_code) error_code = &dummy;
    *error_code = -1;   // AACS_ERROR_CORRUPTED_DISC
    if (!open_unixlib()) return NULL;
    char *unix_name = unix_path(path);
    if (!unix_name) { fprintf(stderr, "cinecore-aacs: percorso non convertito: %s\n", path ? path : "(null)"); return NULL; }
    AacsUnixOpen args;
    memset(&args, 0, sizeof(args));
    args.path = (uint64_t)(uintptr_t)unix_name;
    unix_call(AACS_UNIX_OPEN, &args);
    HeapFree(GetProcessHeap(), 0, unix_name);
    *error_code = args.error;
    if (!args.handle) return NULL;
    Aacs *a = calloc(1, sizeof(Aacs));
    if (!a) { AacsUnixClose c = {args.handle}; unix_call(AACS_UNIX_CLOSE, &c); return NULL; }
    a->handle = args.handle;
    a->mkbv = args.mkbv;
    a->has_disc_id = args.has_disc_id;
    memcpy(a->disc_id, args.disc_id, 20);
    a->has_vid = args.has_vid;
    a->has_mk = args.has_mk;
    memcpy(a->vid, args.vid, 16);
    memcpy(a->mk, args.mk, 16);
    *error_code = 0;
    return a;
}

EXPORT void *aacs_open(const char *path, const char *keyfile_path)
{
    int error = 0;
    return aacs_open2(path, keyfile_path, &error);
}

EXPORT void aacs_close(void *aacs)
{
    Aacs *a = aacs;
    if (!a) return;
    AacsUnixClose c = {a->handle};
    unix_call(AACS_UNIX_CLOSE, &c);
    free(a);
}

EXPORT int aacs_decrypt_unit(void *aacs, uint8_t *buf)
{
    Aacs *a = aacs;
    if (!a || !buf) return 0;
    AacsUnixDecrypt d = {a->handle, (uint64_t)(uintptr_t)buf, 0, 0};
    unix_call(AACS_UNIX_DECRYPT, &d);
    return d.ok;
}

EXPORT void aacs_select_title(void *aacs, uint32_t title)
{
    Aacs *a = aacs;
    if (!a) return;
    AacsUnixTitle t = {a->handle, title, 0};
    unix_call(AACS_UNIX_SELECT_TITLE, &t);
}

EXPORT int aacs_get_mkb_version(void *aacs) { return aacs ? ((Aacs *)aacs)->mkbv : 0; }
EXPORT const uint8_t *aacs_get_disc_id(void *aacs) { return aacs && ((Aacs *)aacs)->has_disc_id ? ((Aacs *)aacs)->disc_id : NULL; }
// VID e MK: libbluray li passa al BD+. Gli altri servono solo a BD-J: non disponibili attraverso il ponte.
EXPORT const uint8_t *aacs_get_vid(void *aacs) { return aacs && ((Aacs *)aacs)->has_vid ? ((Aacs *)aacs)->vid : NULL; }
EXPORT const uint8_t *aacs_get_pmsn(void *aacs) { (void)aacs; return NULL; }
EXPORT const uint8_t *aacs_get_mk(void *aacs) { return aacs && ((Aacs *)aacs)->has_mk ? ((Aacs *)aacs)->mk : NULL; }
EXPORT const uint8_t *aacs_get_device_binding_id(void *aacs) { (void)aacs; return NULL; }
EXPORT const uint8_t *aacs_get_device_nonce(void *aacs) { (void)aacs; return NULL; }
EXPORT const uint8_t *aacs_get_content_cert_id(void *aacs) { (void)aacs; return NULL; }
EXPORT const uint8_t *aacs_get_bdj_root_cert_hash(void *aacs) { (void)aacs; return NULL; }
EXPORT uint32_t aacs_get_bus_encryption(void *aacs) { (void)aacs; return 0; }
EXPORT int aacs_decrypt_bus(void *aacs, uint8_t *buf) { (void)aacs; (void)buf; return 0; }
EXPORT void aacs_get_version(int *major, int *minor, int *micro) { if (major) *major = 0; if (minor) *minor = 11; if (micro) *micro = 1; }
