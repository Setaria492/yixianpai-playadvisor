#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <strsafe.h>
#include <string.h>
#include <wchar.h>

#define EXPORT __declspec(dllexport)
#define CAP 32768
static WCHAR g_mod_dir[CAP], g_data_dir[CAP], host[CAP], cmd[CAP];
static char encoded[CAP * 4], response[CAP * 8 + 128];
static BOOL ready;
static HANDLE child, stop, toggle;
static DWORD child_pid;
// The SDK invokes all four exports on the game thread.
static char *reply(const char *text) {
    size_t n = (size_t)lstrlenA(text) + 1;
    char *p = HeapAlloc(GetProcessHeap(), 0, n);
    if (p) CopyMemory(p, text, n);
    return p;
}
EXPORT void yxmod_free(char *p) {
    if (p) HeapFree(GetProcessHeap(), 0, p);
}

// Read a JSON string in place. UTF-16 surrogate pairs remain paired.
static WCHAR *read_string(WCHAR **cursor) {
    WCHAR *p = *cursor, *start = ++p, *dst = start;
    while (*p && *p != L'"') {
        WCHAR c = *p++;
        if (c < 32) return NULL;
        if (c == L'\\') {
            c = *p++;
            if (c == L'u') {
                unsigned value = 0;
                for (int i=0; i<4; ++i) {
                    WCHAR x = *p++;
                    if (x >= L'0' && x <= L'9') value = value*16 + (x-L'0');
                    else if (x >= L'a' && x <= L'f') value = value*16 + 10 + (x-L'a');
                    else if (x >= L'A' && x <= L'F') value = value*16 + 10 + (x-L'A');
                    else return NULL;
                }
                if (!value) return NULL;
                c = (WCHAR)value;
            } else if (!c || !wcschr(L"\"\\/bfnrt", c)) return NULL;
        }
        *dst++ = c;
    }
    if (!*p) return NULL;
    *dst = 0;
    *cursor = p+1;
    return start;
}

static BOOL parse_mod_dir(const char *json) {
    int len = MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,json,-1,NULL,0);
    if (!len) return FALSE;
    WCHAR *buf = HeapAlloc(GetProcessHeap(),0,(SIZE_T)len * sizeof(WCHAR));
    if (!buf) return FALSE;
    BOOL ok = MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,json,-1,buf,len) != 0;
    int depth = 0;
    WCHAR *p = buf;
    while (ok && *p) {
        if (*p == L'"') {
            WCHAR *key = read_string(&p);
            if (!key) { ok = FALSE; break; }
            p += wcsspn(p,L" \t\r\n");
            if (depth == 1 && *p == L':' && !wcscmp(key,L"modDir")) {
                ++p;
                p += wcsspn(p,L" \t\r\n");
                if (*p == L'"') {
                    WCHAR *value = read_string(&p);
                    ok = value && SUCCEEDED(StringCchCopyW(g_mod_dir,CAP,value));
                }
                break;
            }
        } else {
            if (*p == L'{' || *p == L'[') ++depth;
            if (*p == L'}' || *p == L']') --depth;
            ++p;
        }
    }
    HeapFree(GetProcessHeap(),0,buf);
    return ok;
}

static BOOL resolve_dirs(const char *json) {
    g_mod_dir[0] = 0;
    if (json && *json && !parse_mod_dir(json)) return FALSE;
    if (!*g_mod_dir) {
        HMODULE dll;
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
            GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,(LPCWSTR)&child,&dll)) return FALSE;
        DWORD n = GetModuleFileNameW(dll,g_mod_dir,CAP);
        if (!n || n >= CAP) return FALSE;
        for (int i=0; i<2; i++) {
            WCHAR *slash = wcsrchr(g_mod_dir,L'\\');
            if (!slash) return FALSE;
            *slash = 0;
        }
    }
    DWORD len = GetEnvironmentVariableW(L"YXP_DAMAGE_DATA_DIR",g_data_dir,CAP);
    if (len >= CAP) return FALSE;
    if (!len) {
        PWSTR local = NULL;
        if (FAILED(SHGetKnownFolderPath(&FOLDERID_LocalAppData,0,NULL,&local))) return FALSE;
        HRESULT hr = StringCchPrintfW(g_data_dir,CAP,L"%ls\\YxDamageProbe",local);
        CoTaskMemFree(local);
        if (FAILED(hr)) return FALSE;
    }
    for (int i=0; i<2; ++i) {
        WCHAR *dir = i ? g_data_dir : g_mod_dir;
        size_t n = wcslen(dir);
        while (n > 3 && (dir[n-1] == L'\\' || dir[n-1] == L'/')) dir[--n] = 0;
        if (wcschr(dir,L'"')) return FALSE;
    }
    SHCreateDirectoryExW(NULL,g_data_dir,NULL);
    DWORD attrs = GetFileAttributesW(g_data_dir);
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) &&
        WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,g_data_dir,-1,encoded,sizeof(encoded),NULL,NULL);
}

EXPORT char *yxmod_init(const char *json) {
    ready = resolve_dirs(json);
    return reply(ready ? "{\"ok\":true}" : "{\"ok\":false,\"error\":\"invalid overlay paths\"}");
}

static char *success(BOOL running) {
    StringCchPrintfA(response,sizeof(response),"{\"ok\":true,\"%s\":true,\"dataDir\":\"",
                     running ? "already_running" : "launched");
    char *dst = response + strlen(response);
    for (const char *p=encoded; *p; ++p) {
        if (*p == '\\' || *p == '"') *dst++ = '\\';
        *dst++ = *p;
    }
    *dst++ = '"'; *dst++ = '}'; *dst = 0;
    return reply(response);
}

static void release_child(void) {
    if (child) CloseHandle(child);
    if (stop) CloseHandle(stop);
    if (toggle) CloseHandle(toggle);
    child = stop = toggle = NULL;
    child_pid = 0;
}

EXPORT char *overlay_open(const char *json) {
    BOOL english = json && strcmp(json, "{\"english\":true}") == 0;
    if (child && WaitForSingleObject(child, 0) == WAIT_OBJECT_0) release_child();
    if (!ready) return reply("{\"ok\":false,\"error\":\"overlay not initialized\"}");
    if (child) return success(TRUE);
    WCHAR event_name[96], toggle_name[96];
    DWORD parent = GetCurrentProcessId();
    if (FAILED(StringCchPrintfW(host,CAP,L"%ls\\native\\DamageWindow.exe",g_mod_dir)) ||
        FAILED(StringCchPrintfW(cmd,CAP,L"\"%ls\" --mod-dir \"%ls\" --data-dir \"%ls\" --parent-pid %lu%ls",
                                host,g_mod_dir,g_data_dir,parent,english ? L" --english" : L"")))
        return reply("{\"ok\":false,\"error\":\"command too long\"}");
    STARTUPINFOW si = {0};
    PROCESS_INFORMATION pi = {0};
    si.cb = sizeof(si);
    if (!CreateProcessW(host,cmd,NULL,NULL,FALSE,CREATE_SUSPENDED,NULL,g_mod_dir,&si,&pi))
        return reply("{\"ok\":false,\"error\":\"CreateProcessW failed\"}");
    child = pi.hProcess;
    child_pid = pi.dwProcessId;
    StringCchPrintfW(event_name, 96, L"Local\\YxDamageProbeStop-%lu-%lu", parent, child_pid);
    StringCchPrintfW(toggle_name, 96, L"Local\\YxDamageProbeToggle-%lu-%lu", parent, child_pid);
    stop = CreateEventW(NULL, TRUE, FALSE, event_name);
    toggle = CreateEventW(NULL, FALSE, FALSE, toggle_name);
    // Publish both events before the host can attempt to open them.
    BOOL started = stop && toggle && ResumeThread(pi.hThread) != (DWORD)-1;
    CloseHandle(pi.hThread);
    if (!started) {
        TerminateProcess(child, 1);
        release_child();
        return reply("{\"ok\":false,\"error\":\"Could not start overlay with stop event\"}");
    }
    return success(FALSE);
}

EXPORT char *overlay_toggle(const char *json) {
    if (child && WaitForSingleObject(child, 0) == WAIT_OBJECT_0) release_child();
    if (child && toggle) {
        SetEvent(toggle);
        return reply("{\"ok\":true,\"toggled\":true}");
    }
    return overlay_open(json);
}

// Wait outside the game thread. A stalled GUI must not orphan its HTTP server.
typedef struct { HANDLE process, event; HMODULE module; } ClosingChild;

static DWORD WINAPI reap_child(void *arg) {
    ClosingChild *closing = arg;
    if (WaitForSingleObject(closing->process, 10000) == WAIT_TIMEOUT)
        TerminateProcess(closing->process, 1);
    CloseHandle(closing->process);
    CloseHandle(closing->event);
    HMODULE module = closing->module;
    HeapFree(GetProcessHeap(), 0, closing);
    FreeLibraryAndExitThread(module, 0);
}

EXPORT char *overlay_close(const char *json) {
    (void)json;
    if (child && WaitForSingleObject(child, 0) == WAIT_TIMEOUT) {
        // Keep the signalled event alive even if the host is still initializing.
        SetEvent(stop);
        ClosingChild *closing = HeapAlloc(GetProcessHeap(), 0, sizeof(ClosingChild));
        if (closing) {
            closing->process = child;
            closing->event = stop;
            // Mod unload must not unmap the worker while it is waiting.
            HANDLE worker = NULL;
            if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, (LPCWSTR)&child, &closing->module)) {
                worker = CreateThread(NULL, 0, reap_child, closing, 0, NULL);
                if (!worker) FreeLibrary(closing->module);
            }
            if (worker) {
                CloseHandle(worker);
                child = stop = NULL;  // worker owns both handles
            } else HeapFree(GetProcessHeap(), 0, closing);
        }
        if (child) TerminateProcess(child, 1);
    }
    release_child();
    return reply("{\"ok\":true}");
}

