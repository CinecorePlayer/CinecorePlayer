// Parte comune dei ponti Windows (libaacs.dll, libbdplus.dll): carica cinecoreaacs.so nel processo di Wine
// (CINECORE_AACS_UNIXLIB = percorso NT) e converte i percorsi Windows in percorsi Unix.
#ifndef CINECORE_BRIDGE_WIN_H
#define CINECORE_BRIDGE_WIN_H
#include <windows.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "aacs_bridge.h"

#define EXPORT __declspec(dllexport)

typedef LONG (WINAPI *QueryVirtualMemoryFn)(HANDLE, PVOID, ULONG, PVOID, SIZE_T, SIZE_T *);
typedef LONG (WINAPI *UnixDispatcherFn)(UINT64, unsigned int, void *);
typedef char *(CDECL *UnixNameFn)(LPCWSTR);

static UINT64 unix_funcs;
static UnixDispatcherFn *unix_dispatcher;
static SRWLOCK open_lock = SRWLOCK_INIT;

static int open_unixlib_locked(void)
{
    if (unix_funcs) return 1;
    wchar_t path[MAX_PATH * 2];
    DWORD length = GetEnvironmentVariableW(L"CINECORE_AACS_UNIXLIB", path, sizeof(path) / sizeof(*path));
    if (!length || length >= sizeof(path) / sizeof(*path)) { fprintf(stderr, "cinecore-aacs: CINECORE_AACS_UNIXLIB mancante\n"); return 0; }
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    QueryVirtualMemoryFn query = ntdll ? (QueryVirtualMemoryFn)(void (*)(void))GetProcAddress(ntdll, "NtQueryVirtualMemory") : NULL;
    UnixDispatcherFn *dispatcher = ntdll ? (UnixDispatcherFn *)GetProcAddress(ntdll, "__wine_unix_call_dispatcher") : NULL;
    if (!query || !dispatcher || !*dispatcher) return 0;
    struct { USHORT length, maximum; ULONG pad; wchar_t *buffer; } name = {
        (USHORT)(length * sizeof(wchar_t)), (USHORT)((length + 1) * sizeof(wchar_t)), 0, path};
    UINT64 result[2] = {0, 0};
    LONG status = query(GetCurrentProcess(), &name, 1002 /* MemoryWineLoadUnixLibByName */, result, sizeof(result), NULL);
    if (status || !result[1]) {
        fprintf(stderr, "cinecore-aacs: libreria nativa non caricata (0x%lx)\n", (unsigned long)status);
        return 0;
    }
    unix_dispatcher = dispatcher;
    unix_funcs = result[1];
    return 1;
}

static int open_unixlib(void)
{
    AcquireSRWLockExclusive(&open_lock);
    int ready = open_unixlib_locked();
    ReleaseSRWLockExclusive(&open_lock);
    return ready;
}

static void unix_call(unsigned int code, void *args) { (*unix_dispatcher)(unix_funcs, code, args); }

// Percorso Windows (UTF-8, es. Z:\Volumes\DISCO\) -> percorso Unix, con wine_get_unix_file_name di Wine.
static char *unix_path(const char *path)
{
    static UnixNameFn to_unix;
    if (!to_unix) to_unix = (UnixNameFn)(void (*)(void))GetProcAddress(GetModuleHandleW(L"kernel32.dll"), "wine_get_unix_file_name");
    if (!to_unix || !path) return NULL;
    int n = MultiByteToWideChar(CP_UTF8, 0, path, -1, NULL, 0);
    if (n <= 0) return NULL;
    wchar_t *wide = malloc((size_t)n * sizeof(wchar_t));
    if (!wide) return NULL;
    MultiByteToWideChar(CP_UTF8, 0, path, -1, wide, n);
    char *result = to_unix(wide);   // memoria di HeapAlloc(GetProcessHeap())
    free(wide);
    return result;
}

#endif
